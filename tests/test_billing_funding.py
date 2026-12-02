import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'engine'))
import billing_account
import elevenlabs_tts
import sarvam_tts
import vidistudio_engine as engine


class FundingTests(unittest.TestCase):
    def test_personal_sarvam_failure_never_requests_managed_credits(self):
        with patch.dict(os.environ, {'VIDISTUDIO_MANAGED_SARVAM':'1','VIDISTUDIO_SARVAM_API_KEY':'fixture'}), patch.object(billing_account,'managed_audio') as managed:
            def rejected(**kwargs):
                raise RuntimeError('Personal key rejected')
            with self.assertRaisesRegex(RuntimeError,'Personal key rejected'):
                sarvam_tts.synthesize(Path('output.wav'),'sample',{},None,None,lambda *a,**k:None,rejected)
            managed.assert_not_called()

    def test_personal_elevenlabs_failure_never_requests_managed_credits(self):
        with patch.dict(os.environ, {'VIDISTUDIO_MANAGED_ELEVENLABS':'1','VIDISTUDIO_ELEVENLABS_API_KEY':'fixture'}), patch.object(billing_account,'managed_audio') as managed:
            with patch.object(elevenlabs_tts,'parameters',side_effect=elevenlabs_tts.ElevenLabsError('Personal configuration rejected')), self.assertRaises(elevenlabs_tts.ElevenLabsError):
                elevenlabs_tts.synthesize(Path('output.wav'),'sample',{},None,None,lambda *a,**k:None)
            managed.assert_not_called()

    def test_each_selected_provider_can_quote_without_a_personal_key(self):
        for provider, function in [('sarvam',sarvam_tts.synthesize),('elevenlabs',elevenlabs_tts.synthesize)]:
            with self.subTest(provider=provider), patch.dict(os.environ,{f'VIDISTUDIO_MANAGED_{provider.upper()}':'1', f'VIDISTUDIO_{provider.upper()}_API_KEY':''}), patch.object(billing_account,'managed_audio') as managed:
                function(Path('output.wav'),'approved text',{'managedSegmentId':'segment-a'},None,None,None)
                self.assertEqual(managed.call_args.args[1],'approved text')
                self.assertEqual(managed.call_args.args[2]['segmentId'],'segment-a')

    def test_vidi_analysis_uses_saved_youtube_model_even_with_a_personal_key(self):
        env = {'VIDISTUDIO_MANAGED_AI_MODEL': 'gemini-3.1-flash-lite', 'VIDISTUDIO_MANAGED_AI_PROVIDER': 'gemini',
               'VIDISTUDIO_MANAGED_AI_MODELS': '["gemini-3.1-flash-lite","gemini-3.5-flash-lite"]'}
        config = {'aiProvider': 'vidi', 'apiKey': 'fixture',
                  'managedSelections': {'analysis.gemini.youtube_summary': 'gemini-3.5-flash-lite'}}
        with patch.dict(os.environ, env), patch.object(engine, 'config', return_value=config):
            client, model = engine.client_and_model('summary', {'sourceType': 'youtube'})
            self.assertIsInstance(client, billing_account.ManagedAnalysis)
            self.assertEqual(model, 'gemini-3.5-flash-lite')
            config['aiProvider'] = 'developer'
            config['models'] = {'youtube_summary': 'personal-model'}
            with patch.object(engine, 'gemini_client', return_value='personal'):
                self.assertEqual(engine.client_and_model('summary', {'sourceType': 'youtube'}), ('personal', 'personal-model'))

    def test_vidi_narration_with_personal_key_does_not_fall_back_when_unfunded(self):
        session = {'ttsMode': 'vidi', 'managedSelections': {'narration.provider': 'elevenlabs'}}
        with tempfile.TemporaryDirectory() as tmp:
            settings = Path(tmp) / 'config.json'
            settings.write_text(json.dumps(session))
            project = {'duration': 10, 'transcript': [], 'cues': [{'id': 'first', 'start': 1, 'end': 4, 'text': 'A door opens.'}]}
            with patch.dict(os.environ, {'VIDISTUDIO_CONFIG': str(settings), 'VIDISTUDIO_MANAGED_NARRATION': '',
                                         'VIDISTUDIO_ELEVENLABS_API_KEY': 'fixture'}), patch.object(elevenlabs_tts, 'synthesize') as direct:
                self.assertEqual(engine.narration_engine(engine.config()), 'elevenlabs')
                with self.assertRaisesRegex(ValueError, 'selected Vidi Account voice provider is unavailable'):
                    engine.synthesize(Path(tmp), project)
                direct.assert_not_called()

    def test_youtube_frame_quote_uses_three_seconds_from_selected_time(self):
        client = billing_account.ManagedAnalysis('gemini', 'fixture-model', 'screen_text',
                                                {'sourceType': 'youtube', 'duration': 115}, lambda *args, **kwargs: None)
        with tempfile.TemporaryDirectory() as folder:
            pending = Path(folder) / 'request'
            with patch.object(billing_account, 'approved_result', return_value=(b'{"screenText":""}', pending, 1000)) as quote:
                result = client.create(model='fixture-model', input=[
                    {'type': 'video', 'uri': 'https://www.youtube.com/watch?v=jNQXAC9IVRw',
                     'processing': {'start_offset': '70s', 'end_offset': '73s'}},
                    {'type': 'text', 'text': 'Read the visible text.'}
                ])
                payload = quote.call_args.args[1]
                self.assertEqual((payload['videoId'], payload['clipStartMs'], payload['seconds']), ('jNQXAC9IVRw', 70000, 3))
                self.assertEqual(result.output_text, '{"screenText":""}')
