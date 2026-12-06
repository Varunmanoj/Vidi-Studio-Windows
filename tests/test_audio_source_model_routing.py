"""Configured source models must reach full and range Gemini requests."""
import contextlib
import copy
import json
import os
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from test_engine import engine as e


class AudioSourceModelRouting(unittest.TestCase):
    def setUp(self):
        folder = self.enterContext(tempfile.TemporaryDirectory())
        settings = Path(folder) / 'config.json'
        settings.write_text(json.dumps({
            'aiProvider': 'developer',
            'outputLanguages': {'transcript': 'auto'},
            'models': {
                'transcript': 'local-transcribe',
                'local_video': 'local-video',
                'audio_descriptions': 'local-descriptions',
                'summary': 'local-summary',
                'youtube_transcript': 'youtube-video',
                'youtube_imported_transcript': 'imported-transcribe',
                'youtube_imported_audio': 'imported-understanding',
                'youtube_audio_descriptions': 'youtube-descriptions',
                'youtube_summary': 'youtube-summary',
            },
        }), encoding='utf-8')
        self.enterContext(patch.dict(os.environ, {
            'VIDISTUDIO_CONFIG': str(settings),
            'VIDISTUDIO_API_KEY': 'fixture',
            'VIDISTUDIO_MANAGED_AI_MODEL': '',
            'VIDISTUDIO_OUTPUT_LANGUAGE': '',
        }))
        self.cfg = e.config()
        self.cfg['prompts']['audio_descriptions']['system_instruction'] = 'DESCRIPTION TASK INSTRUCTIONS'
        self.client = Mock()
        self.enterContext(patch.object(e, 'config', return_value=self.cfg))
        self.personal_client = self.enterContext(patch.object(e, 'gemini_client', return_value=self.client))

    def project(self, source='youtube', audio='youtube'):
        return dict(sourceType=source, source='video.mp4', youtubeURL='https://youtu.be/abcdefghijk',
                    duration=5, hasAudio=True, transcript=[], transcriptGenerated=True, summary='A scene.', cues=[],
                    audioSources=dict(transcription=audio, playback='youtube', export='youtube'),
                    originalAudio=dict(sourceName='sound.wav', path='imports/sound.wav', sha256='test'))

    def test_source_matrix_and_legacy_projects(self):
        cases = (
            ('local', 'youtube', 'local-transcribe', 'local-descriptions', 'local-summary'),
            ('local', 'imported', 'local-transcribe', 'local-descriptions', 'local-summary'),
            ('youtube', 'youtube', 'youtube-video', 'youtube-descriptions', 'youtube-summary'),
            ('youtube', 'imported', 'imported-transcribe', 'youtube-descriptions', 'youtube-summary'),
        )
        for source, audio, transcript, descriptions, summary in cases:
            project = self.project(source, audio)
            before = copy.deepcopy(project)
            for kind, expected in [('transcribe', transcript),
                                   ('generate-ad-cues', descriptions),
                                   ('generate-summary', summary)]:
                with self.subTest(source=source, audio=audio, kind=kind):
                    self.assertEqual(e.client_and_model(kind, project)[1], expected)
            self.assertEqual(project, before)
        legacy = self.project()
        legacy.pop('audioSources')
        self.cfg['models'].pop('youtube_audio_descriptions')
        self.assertEqual(e.client_and_model('transcribe', legacy)[1], 'youtube-video')
        self.assertEqual(e.client_and_model('audio_descriptions', legacy)[1], 'youtube-video')

    def test_playback_and_export_do_not_select_analysis_model(self):
        project = self.project()
        project['audioSources'].update(playback='imported', export='imported')
        self.assertEqual(e.client_and_model('audio_descriptions', project)[1], 'youtube-descriptions')
        self.assertEqual(e.client_and_model('transcript', project)[1], 'youtube-video')

    def test_full_and_range_descriptions_keep_visual_input_and_task_prompts(self):
        cases = (('local', 'youtube', 'local-descriptions', 'files/video'),
                 ('youtube', 'youtube', 'youtube-descriptions', 'https://youtu.be/abcdefghijk'),
                 ('youtube', 'imported', 'youtube-descriptions', 'https://youtu.be/abcdefghijk'))
        for source, audio, expected_model, expected_uri in cases:
            for ranged in (False, True):
                with self.subTest(source=source, audio=audio, ranged=ranged), tempfile.TemporaryDirectory() as folder:
                    project = self.project(source, audio)
                    response = json.dumps(dict(audioDescriptions=[dict(start=1, end=2, text='She waves.')]))
                    with (
                        patch.object(e.gemini_adapter, 'video_interaction', return_value=response) as call,
                        patch.object(e, 'reusable_video', return_value=Mock(uri='files/video', mime_type='video/mp4')),
                        patch.object(e, 'ensure_supported_local_video'),
                        patch.object(e, 'emit'),
                    ):
                        if ranged:
                            e.reanalyze_segment(Path(folder), project, dict(start=1, end=2, text=''))
                        else:
                            e._ai_video_once(Path(folder), project, 'generate-ad-cues')
                    call.assert_called_once()
                    self.assertEqual(call.call_args.args[1:3], (expected_model, expected_uri))
                    self.assertIn('DESCRIPTION TASK INSTRUCTIONS', call.call_args.args[5])
                    self.assertIn('She waves.', project['cues'][0]['text'])

    def test_full_transcription_passes_selected_model_to_correct_adapter(self):
        cases = (('youtube', 'auto', 'youtube-video'),
                 ('imported', 'auto', 'imported-transcribe'),
                 ('imported', 'hi', 'imported-understanding'))
        rows = [dict(start=0, end=1, text='Hello')]
        for audio, language, expected_model in cases:
            with self.subTest(audio=audio, language=language), tempfile.TemporaryDirectory() as folder:
                self.cfg['outputLanguages']['transcript'] = language
                project = self.project(audio=audio)
                with (
                    patch.object(e.audio_sources, 'transcribe', return_value=rows) as audio_call,
                    patch.object(e.gemini_adapter, 'video_interaction', return_value=json.dumps(dict(transcript=rows))) as video_call,
                    patch.object(e, 'emit'),
                ):
                    e._ai_video_once(Path(folder), project, 'transcribe')
                if audio == 'imported':
                    audio_call.assert_called_once()
                    self.assertEqual(audio_call.call_args.args[3], expected_model)
                    video_call.assert_not_called()
                else:
                    video_call.assert_called_once()
                    self.assertEqual(video_call.call_args.args[1:3], (expected_model, project['youtubeURL']))
                    audio_call.assert_not_called()

    def test_range_transcription_uses_the_configured_model_for_each_source(self):
        cases = (('local', 'youtube', 'local-video', 'files/video'),
                 ('youtube', 'youtube', 'youtube-video', 'https://youtu.be/abcdefghijk'),
                 ('youtube', 'imported', 'imported-understanding', 'files/audio'))
        audio_file = SimpleNamespace(uri='files/audio', mime_type='audio/wav')
        video_file = SimpleNamespace(uri='files/video', mime_type='video/mp4')
        response = json.dumps(dict(transcript=[dict(start=1, end=2, text='Hello')]))
        for source, audio, expected_model, expected_uri in cases:
            with self.subTest(source=source, audio=audio), tempfile.TemporaryDirectory() as folder:
                project = self.project(source, audio)
                with (
                    patch.object(e.audio_sources, 'upload_range', return_value=contextlib.nullcontext(audio_file)) as upload,
                    patch.object(e, 'reusable_video', return_value=video_file),
                    patch.object(e.gemini_adapter, 'audio_interaction', return_value=response) as audio_call,
                    patch.object(e.gemini_adapter, 'video_interaction', return_value=response) as video_call,
                    patch.object(e, 'emit'),
                ):
                    e.reanalyze_transcript_segment(Path(folder), project, dict(start=1, end=2, text=''))
                if audio == 'imported':
                    upload.assert_called_once()
                    audio_call.assert_called_once()
                    self.assertEqual(audio_call.call_args.args[1:3], (expected_model, expected_uri))
                    video_call.assert_not_called()
                else:
                    upload.assert_not_called()
                    video_call.assert_called_once()
                    self.assertEqual(video_call.call_args.args[1:3], (expected_model, expected_uri))
                    audio_call.assert_not_called()

    def test_youtube_video_transcription_rejects_missing_or_specialized_models(self):
        for model in ('', 'gemini-3.5-transcribe', 'gemini-flash-tts'):
            with self.subTest(model=model):
                self.cfg['models']['youtube_transcript'] = model
                with self.assertRaisesRegex(ValueError, 'Choose a .*model'):
                    e.client_and_model('transcript', self.project())
        self.personal_client.assert_not_called()


if __name__ == '__main__':
    unittest.main()
