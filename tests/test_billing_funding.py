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
        config = {
            'aiProvider': 'vidi',
            'managedSelections': {'analysis.gemini.youtube_summary': 'gemini-3.5-flash-lite'},
            'models': {'youtube_summary': 'personal-model'},
        }
        project = {'sourceType': 'youtube'}
        with tempfile.TemporaryDirectory() as folder:
            settings = Path(folder) / 'config.json'
            settings.write_text(json.dumps(config), encoding='utf-8')
            env = {
                'VIDISTUDIO_CONFIG': str(settings),
                'VIDISTUDIO_API_KEY': 'fixture',
                'VIDISTUDIO_MANAGED_AI_MODEL': 'gemini-3.1-flash-lite',
                'VIDISTUDIO_MANAGED_AI_MODELS': json.dumps(['gemini-3.1-flash-lite', 'gemini-3.5-flash-lite']),
            }
            with patch.dict(os.environ, env), patch.object(engine, 'gemini_client', return_value='personal') as personal:
                client, model = engine.client_and_model('summary', project)
                self.assertIsInstance(client, billing_account.ManagedAnalysis)
                self.assertEqual(model, 'gemini-3.5-flash-lite')
                personal.assert_not_called()

                config['aiProvider'] = 'developer'
                settings.write_text(json.dumps(config), encoding='utf-8')
                self.assertEqual(engine.client_and_model('summary', project), ('personal', 'personal-model'))
                personal.assert_called_once_with()

    def test_vidi_speech_replaces_saved_general_model_without_changing_video_model(self):
        env = {'VIDISTUDIO_MANAGED_AI_MODEL': 'gemini-3.1-flash-lite', 'VIDISTUDIO_MANAGED_AI_PROVIDER': 'gemini',
               'VIDISTUDIO_MANAGED_AI_MODELS': '["gemini-3.1-flash-lite","gemini-4-hydrogen"]',
               'VIDISTUDIO_MANAGED_TRANSCRIPTION_MODELS': '["gemini-3.5-transcribe"]'}
        config = {'aiProvider': 'vidi', 'managedSelections': {
            'analysis.gemini.transcript': 'gemini-4-hydrogen', 'analysis.gemini.local_video': 'gemini-4-hydrogen'}}
        with patch.dict(os.environ, env), patch.object(engine, 'config', return_value=config):
            project = {'sourceType': 'local'}
            self.assertEqual(engine.client_and_model('transcript', project)[1], 'gemini-3.5-transcribe')
            self.assertEqual(engine.client_and_model('local_video', project)[1], 'gemini-4-hydrogen')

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

    def test_managed_local_video_quotes_the_path_and_full_duration(self):
        client = billing_account.ManagedAnalysis('gemini', 'fixture-model', 'summary',
                                                {'sourceType': 'local', 'duration': 1300.25}, lambda *args, **kwargs: None)
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / 'video.mp4'
            with source.open('wb') as stream:
                stream.truncate(9 * 1024 * 1024)
            pending = Path(folder) / 'request'
            with patch.object(billing_account, 'approved_result', return_value=(b'summary', pending, 10)) as quote:
                result = client.create(model='fixture-model', input=[
                    {'type': 'video', 'uri': 'vidi-local:' + str(source)},
                    {'type': 'text', 'text': 'Summarize this video.'}
                ])
            payload = quote.call_args.args[1]
            self.assertEqual((payload['size'], payload['seconds'], payload['filesMime']),
                             (9 * 1024 * 1024, 1301, 'video/mp4'))
            self.assertEqual(quote.call_args.args[3], source)
            self.assertEqual(result.output_text, 'summary')

    def test_managed_upload_resumes_at_provider_offset(self):
        url = ('https://generativelanguage.googleapis.com/upload/v1beta/files'
               '?upload_id=fixture&upload_protocol=resumable')
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / 'video.mp4'
            source.write_bytes(b'uploadedremaining')
            with patch.object(billing_account, 'post', side_effect=[{'url': url}, {}]) as account, \
                    patch.object(billing_account.httpx, 'Client') as client:
                provider = client.return_value.__enter__.return_value
                provider.post.side_effect = [
                    billing_account.httpx.Response(200, headers={
                        'x-goog-upload-status': 'active', 'x-goog-upload-size-received': '8'}),
                    billing_account.httpx.Response(200, headers={'x-goog-upload-status': 'final'}),
                ]
                billing_account.upload_video('job', source, {'size': source.stat().st_size}, 'account-token')
                self.assertEqual(provider.post.call_args.kwargs, {
                    'content': b'remaining',
                    'headers': {'X-Goog-Upload-Offset': '8', 'X-Goog-Upload-Command': 'upload, finalize'},
                })
                self.assertEqual(account.call_args.args[1], {'action': 'finishMediaUpload', 'id': 'job'})

    def test_managed_upload_surfaces_project_storage_and_rate_errors_before_analysis(self):
        url = 'https://generativelanguage.googleapis.com/upload/v1beta/files?upload_id=fixture'
        active = billing_account.httpx.Response(200, headers={'x-goog-upload-status': 'active'})
        exhausted = billing_account.httpx.Response(400, json={'error': {
            'status': 'FAILED_PRECONDITION', 'message': 'Project file storage limit exceeded',
        }})
        throttled = billing_account.httpx.Response(429, content='Temporary rate limit')
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / 'video.mp4'
            source.write_bytes(b'video')
            for responses, message in (([exhausted], 'shared 20 GB'),
                                       ([active, exhausted], 'shared 20 GB'),
                                       ([active, throttled], 'temporarily declined')):
                with self.subTest(message=message, responses=len(responses)), \
                        patch.object(billing_account, 'post', return_value={'url': url}) as account, \
                        patch.object(billing_account.httpx, 'Client') as client:
                    provider = client.return_value.__enter__.return_value
                    provider.post.side_effect = responses
                    with self.assertRaisesRegex(ValueError, message):
                        billing_account.upload_video('job', source, {'size': source.stat().st_size}, 'account-token')
                    account.assert_called_once_with(billing_account.API, {'action': 'beginMediaUpload', 'id': 'job'}, 'account-token')
                    self.assertEqual(provider.post.call_count, len(responses))

    def test_large_video_fails_before_quote_when_previous_service_is_live(self):
        with patch.object(billing_account, 'refresh', return_value={'id_token': 'fixture'}), \
                patch.object(billing_account, 'post', side_effect=ValueError('Unknown account action.')) as account:
            with self.assertRaisesRegex(ValueError, 'Large video uploads'):
                billing_account.approved_result('project', {'size': 9 * 1024 * 1024}, None, Path('fixture.mp4'))
        account.assert_called_once_with(billing_account.API, {'action': 'uploadCapabilities'}, 'fixture')
