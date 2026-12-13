import io
import json
import os
import tempfile
import unittest
import wave
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch, Mock
from test_engine import engine

class VoicePreview(unittest.TestCase):
    def setUp(self):
        # A catalog refresh may persist a plan. Never write the developer's settings.
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        env = patch.dict(os.environ, {'VIDISTUDIO_CONFIG': str(Path(directory.name) / 'config.json')})
        env.start()
        self.addCleanup(env.stop)

    def test_project_source_selects_its_model_and_narration_signature(self):
        defaults = engine.provider_policy.DEFAULTS
        policy = defaults['vertexModelPolicy']['preferred']
        stages = ('summary', 'screen_text', 'text_rewrite')
        models = {stage: policy['multimodal'][0] for stage in stages}
        models.update({'youtube_' + stage: policy['multimodal'][1] for stage in stages})
        models.update(transcript=policy['transcription'][0], youtube_transcript=policy['multimodal'][1],
                      tts_audio=policy['narration'][0], youtube_tts_audio=policy['narration'][1])
        cfg = defaults | {'models': models, 'ttsMode': 'gemini', 'geminiVoice': 'Kore'}
        for source, prefix in (('local', ''), ('youtube', 'youtube_')):
            project = {'sourceType': source}
            for stage in (*stages, 'transcript', 'tts_audio'):
                with self.subTest(stage=stage, source=source):
                    key = engine.project_model_stage(cfg, stage, project)
                    self.assertEqual(engine.provider_policy.gemini_model(cfg, key), models[prefix + stage])
            self.assertEqual(engine.narration_signature(cfg, project), 'gemini|Kore|' + models[prefix + 'tts_audio'])

    def test_youtube_transcription_rejects_speech_only_models(self):
        defaults = engine.provider_policy.DEFAULTS
        current = defaults['vertexModelPolicy']['preferred']
        for model in (current['transcription'][0], current['narration'][0], 'gemini-3.5-transcribe'):
            cfg = defaults | {'models': {'youtube_transcript': model}}
            with self.subTest(model=model), patch.object(engine, 'config', return_value=cfg), patch.object(engine, 'gemini_client') as client:
                with self.assertRaisesRegex(ValueError, 'Choose a video model'):
                    engine.client_and_model('youtube_transcript')
                client.assert_not_called()

    def test_model_catalog_excludes_retired_models_even_if_still_listed(self):
        client = Mock()
        client.models.list.return_value = [
            SimpleNamespace(name='models/gemini-3.8-flash', display_name='Gemini 3.8 Flash', supported_actions=['generateContent', 'countTokens']),
            SimpleNamespace(name='models/gemini-3.8-flash-lite-tts', display_name='Gemini 3.8 Flash-Lite TTS', supported_actions=['generateContent']),
            SimpleNamespace(name='models/gemini-2.5-flash-preview-tts', display_name='Gemini 2.5 Flash TTS', supported_actions=['generateContent']),
            SimpleNamespace(name='models/gemini-embedding-001', display_name='Gemini Embedding', supported_actions=['embedContent']),
            SimpleNamespace(name='models/imagen-4.0-generate-001', display_name='Imagen 4', supported_actions=['predict']),
        ]
        output = io.StringIO()
        with patch.object(engine, 'gemini_client', return_value=client), patch.object(engine, 'config', return_value={'apiKey':'test-key'}), redirect_stdout(output):
            engine.list_models()
        event = json.loads(output.getvalue())
        self.assertNotIn('gemini-2.5-flash-preview-tts', [model['name'] for model in event['models']])
        self.assertEqual([model['name'] for model in event['models']], [
            'gemini-3.8-flash',
            'gemini-3.8-flash-lite-tts',
        ])
        client.close.assert_called_once()

    def test_preview_uses_tts_model_and_voice_without_project(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / 'sample.wav'
            client = Mock()
            client.models.generate_content.return_value = SimpleNamespace(candidates=[SimpleNamespace(content=SimpleNamespace(parts=[SimpleNamespace(inline_data=SimpleNamespace(data=b'\0\0' * 2400))]))])
            cfg = {'ttsMode':'gemini', 'geminiVoice':'Kore', 'prompts':{'tts_audio':{'user_prompt':'Speak: {text}'}}}
            with patch.object(engine, 'config', return_value=cfg), patch.object(engine, 'client_and_model', return_value=(client, 'configured-tts-model')):
                engine.preview_tts(output, 'Sample narration')
            call = client.models.generate_content.call_args.kwargs
            self.assertEqual(call['model'], 'configured-tts-model')
            self.assertEqual(call['contents'], 'Speak: Sample narration')
            self.assertEqual(call['config'].speech_config.voice_config.prebuilt_voice_config.voice_name, 'Kore')
            client.close.assert_called_once()
            with wave.open(str(output)) as audio:
                self.assertEqual(audio.getframerate(), 24000)
                self.assertEqual(audio.getnframes(), 2400)
            self.assertFalse((Path(directory)/'project.json').exists())

    def test_gemini_38_reads_verbatim_text_and_preserves_complete_wav(self):
        source = io.BytesIO()
        with wave.open(source, 'wb') as audio:
            audio.setnchannels(1)
            audio.setsampwidth(2)
            audio.setframerate(24000)
            audio.writeframes(b'\0\0' * 2400)
        cfg = {'geminiVoice':'Kore', 'prompts':{'tts_audio':{'user_prompt':'Read clearly and naturally: {text}'}}}
        for model in ('gemini-3.8-flash-tts', 'gemini-3.8-flash-lite-tts'):
            with self.subTest(model=model), tempfile.TemporaryDirectory() as directory:
                output = Path(directory) / 'sample.wav'
                client = Mock()
                client.models.generate_content.return_value = SimpleNamespace(candidates=[SimpleNamespace(content=SimpleNamespace(parts=[SimpleNamespace(inline_data=SimpleNamespace(data=source.getvalue(), mime_type='audio/wav'))]))])
                with patch.object(engine, 'config', return_value=cfg), patch.object(engine, 'client_and_model', return_value=(client, model)):
                    engine.gemini_speech(output, 'A woman types.', {})
                self.assertEqual(client.models.generate_content.call_args.kwargs['contents'], 'A woman types.')
                self.assertEqual(output.read_bytes(), source.getvalue())
                with wave.open(str(output)) as audio:
                    self.assertEqual(audio.getnframes(), 2400)

    def test_malformed_wav_is_not_wrapped_as_raw_audio(self):
        client = Mock()
        client.models.generate_content.return_value = SimpleNamespace(candidates=[SimpleNamespace(content=SimpleNamespace(parts=[SimpleNamespace(inline_data=SimpleNamespace(data=b'RIFFbad', mime_type='audio/wav'))]))])
        cfg = {'prompts':{'tts_audio':{'user_prompt':'{text}'}}}
        with tempfile.TemporaryDirectory() as directory, patch.object(engine, 'config', return_value=cfg), patch.object(engine, 'client_and_model', return_value=(client, 'gemini-3.8-flash-tts')):
            output = Path(directory) / 'sample.wav'
            with self.assertRaisesRegex(ValueError, 'invalid WAV'):
                engine.gemini_speech(output, 'Test', {})
            self.assertFalse(output.exists())

    def test_missing_audio_reports_actionable_failure_and_closes_client(self):
        client = Mock()
        client.models.generate_content.return_value = SimpleNamespace(candidates=[])
        cfg = {'prompts':{'tts_audio':{'user_prompt':'{text}'}}}
        with patch.object(engine, 'config', return_value=cfg), patch.object(engine, 'client_and_model', return_value=(client, 'tts')):
            with self.assertRaisesRegex(ValueError, 'no audio'):
                engine.gemini_speech(Path('/tmp/not-created-preview.wav'), 'Test', {})
        client.close.assert_called_once()

    def test_preview_requires_bounded_text(self):
        for value in ['', 'x'*501]:
            with self.assertRaises(ValueError): engine.preview_tts(Path('/tmp/not-created-preview.wav'), value)
