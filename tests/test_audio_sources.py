"""Original audio is portable, explicitly approved, and never silently downloaded."""
import copy
import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from test_engine import engine as e
import audio_sources as sources
import import_assets


class AudioSources(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.file = self.root / 'creator soundtrack.wav'
        e.run([e.tool('ffmpeg'), '-y', '-v', 'error', '-f', 'lavfi', '-i',
               'sine=frequency=440:sample_rate=48000', '-t', '2', self.file])
        self.project = dict(id='original-audio-test', name='Audio test', sourceType='youtube', source='',
            youtubeURL='https://youtu.be/abcdefghijk', duration=2, hasAudio=True, transcript=[], summary='',
            cues=[], exports=[], exportMediaInfo={}, thumbnails=[])
        e.save(self.root, self.project)
        self.core = SimpleNamespace(**vars(e))

    def args(self, command='import-original-audio', **changes):
        return SimpleNamespace(**(dict(command=command, input=self.file, project=self.root, output=None,
            replace_existing=False, allow_audio_mismatch=False, soundtrack_source=None,
            playback_audio_source=None, transcription_audio_source=None) | changes))

    def execute(self, command='import-original-audio', **changes):
        sources.execute(self.args(command, **changes), self.root, self.project, self.core)

    def test_timing_boundary_and_unknown(self):
        for duration in (1.9, 2, 2.1):
            self.assertEqual(sources.timing(duration, 2)['status'], 'matched')
        for duration in (1.8999, 2.1001):
            self.assertEqual(sources.timing(duration, 2)['status'], 'mismatch')
        for duration in (None, 0, float('nan'), float('inf')):
            self.assertEqual(sources.timing(2, duration)['status'], 'unverified')

    def test_import_warning_formats_durations_with_milliseconds(self):
        warning = sources.warning(sources.timing(3723.456, 3722))
        self.assertIn('Audio duration: 1 hour, 2 minutes, 3 seconds, 456 milliseconds', warning)
        self.assertIn('Video duration: 1 hour, 2 minutes, 2 seconds', warning)
        self.assertIn('Difference: 1 second, 456 milliseconds', warning)
        self.assertIn('Audio duration: 2 seconds', sources.warning(sources.timing(2, None)))

    def test_inspection_does_not_mutate_project_or_import(self):
        before = (self.root / 'project.json').read_bytes()
        self.execute('inspect-original-audio', output=self.root/'inspection.json')
        self.assertEqual((self.root/'project.json').read_bytes(), before)
        self.assertFalse((self.root/'imports').exists())
        self.assertEqual(json.loads((self.root/'inspection.json').read_text())['status'], 'matched')

    def test_import_preserves_filename_and_independent_defaults(self):
        self.execute()
        asset = self.project['originalAudio']
        self.assertEqual(asset['sourceName'], self.file.name)
        self.assertTrue((self.root/asset['path']).is_file())
        self.assertFalse(Path(asset['path']).is_absolute())
        self.assertEqual(self.project['audioSources'], sources.DEFAULTS)
        self.assertEqual(sources.fingerprint(self.file), asset['sha256'])
        loaded = json.loads((self.root/'project.json').read_text())
        self.assertEqual(loaded['originalAudio'], asset)

    def test_mismatch_blocks_then_explicit_approval_and_later_revalidation(self):
        self.project['duration'] = 3
        before = copy.deepcopy(self.project)
        with self.assertRaisesRegex(ValueError, 'confirmation'):
            self.execute()
        self.assertEqual(self.project, before)
        self.assertFalse((self.root/'imports').exists())
        self.execute(allow_audio_mismatch=True)
        self.assertFalse(sources.needs_confirmation(self.project['originalAudio'], 3))
        self.assertTrue(sources.needs_confirmation(self.project['originalAudio'], 4))
        self.project['duration'] = 4
        with self.assertRaisesRegex(ValueError, 'confirmation'):
            sources.original_path(self.root, self.project, self.core)
        self.execute('confirm-original-audio', input=None, allow_audio_mismatch=True)
        self.assertTrue(sources.original_path(self.root, self.project, self.core).is_file())

    def test_unknown_duration_requires_confirmation_then_checks_known_length(self):
        self.project['duration'] = 0
        with self.assertRaisesRegex(ValueError, 'could not be verified'):
            self.execute()
        self.execute(allow_audio_mismatch=True)
        asset = self.project['originalAudio']
        self.assertIsNone(asset['confirmedVideoDuration'])
        self.assertFalse(sources.needs_confirmation(asset, 0))
        self.assertFalse(sources.needs_confirmation(asset, 2))
        self.assertTrue(sources.needs_confirmation(asset, 5))

    def test_corrupt_audio_cannot_be_overridden_and_keeps_existing_asset(self):
        self.execute()
        before = copy.deepcopy(self.project)
        broken = self.root/'broken.mp3'; broken.write_bytes(b'not audio')
        with self.assertRaises(ValueError):
            self.execute(input=broken, replace_existing=True, allow_audio_mismatch=True)
        self.assertEqual(self.project, before)
        self.assertEqual(len(list((self.root/'imports').iterdir())), 1)

    def test_failure_to_commit_rolls_back_copied_file(self):
        with patch.object(self.core, 'save', side_effect=OSError('disk full')):
            with self.assertRaisesRegex(OSError, 'disk full'):
                self.execute()
        self.assertNotIn('originalAudio', self.project)
        self.assertFalse(list((self.root/'imports').iterdir()))

    def test_removal_keeps_external_file_and_resets_all_choices(self):
        self.execute(playback_audio_source='imported', transcription_audio_source='imported')
        self.execute('remove-original-audio', input=None)
        self.assertTrue(self.file.is_file())
        self.assertNotIn('originalAudio', self.project)
        self.assertEqual(self.project['audioSources'], sources.DEFAULTS)

    def test_changed_or_missing_copy_does_not_fall_back_to_youtube(self):
        self.execute()
        path = self.root/self.project['originalAudio']['path']
        path.write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError, 'has changed'):
            sources.original_path(self.root, self.project, self.core)
        path.unlink()
        with self.assertRaisesRegex(ValueError, 'missing'):
            sources.original_path(self.root, self.project, self.core)

    def test_regeneration_and_cleanup_keep_imported_soundtrack(self):
        self.execute()
        asset = copy.deepcopy(self.project['originalAudio'])
        e.clear_generated(self.root, self.project)
        e.cleanup_project_storage(self.root, self.project)
        self.assertEqual(self.project['originalAudio'], asset)
        self.assertTrue((self.root/asset['path']).is_file())

    def test_full_transcription_routes_audio_and_records_actual_source(self):
        self.execute(transcription_audio_source='imported')
        client = Mock()
        with patch.object(e, 'client_and_model', return_value=(client, 'gemini-test-transcribe')) as model, \
             patch.object(e.gemini_adapter, 'transcribe_audio', return_value=[dict(start=0, end=1, text='नमस्ते Hello')]) as transcribe, \
             patch.object(e.gemini_adapter, 'video_interaction', side_effect=AssertionError('must use audio')):
            e._ai_video_once(self.root, self.project, 'transcribe')
        model.assert_called_once()
        self.assertEqual(model.call_args.args[0], 'transcript')
        transcribe.assert_called_once()
        self.assertEqual(self.project['transcriptAudioSource']['sourceName'], self.file.name)
        self.assertEqual(self.project['transcript'][0]['text'], 'नमस्ते Hello')
        client.close.assert_called_once()

    def test_range_transcription_uses_audio_and_cleans_up_upload(self):
        self.execute(transcription_audio_source='imported')
        client = Mock()
        uploaded = SimpleNamespace(uri='files/test-audio', mime_type='audio/wav', name='test-audio')
        with patch.object(e, 'client_and_model', return_value=(client, 'general-model')), \
             patch.object(e.gemini_adapter, 'ready_file', return_value=uploaded), \
             patch.object(e.gemini_adapter, 'audio_interaction', return_value=json.dumps(dict(transcript=[dict(start=0, end=1, text='Hello')]))), \
             patch.object(e.gemini_adapter, 'video_interaction', side_effect=AssertionError('must use audio')):
            e.reanalyze_transcript_segment(self.root, self.project, dict(start=0, end=1, text=''))
        client.files.delete.assert_called_once_with(name='test-audio')
        self.assertEqual(self.project['transcriptAudioSource']['origin'], 'imported')

    def test_source_preferences_do_not_rewrite_existing_results(self):
        self.execute()
        self.project['transcript'] = [dict(start=0, end=1, text='Existing')]
        self.project['transcriptAudioSource'] = dict(origin='youtube')
        self.project['exportAudioSources'] = {'old.mp3': dict(origin='youtube')}
        before = copy.deepcopy(self.project)
        self.execute('set-audio-sources', input=None, transcription_audio_source='imported')
        for field in ('transcript', 'transcriptAudioSource', 'exportAudioSources'):
            self.assertEqual(self.project[field], before[field])

    def test_confirmation_is_bound_to_reviewed_file_and_video_timing(self):
        for changes in (dict(expected_audio_sha256='a different file'), dict(expected_video_duration=9)):
            with self.subTest(changes=changes), self.assertRaisesRegex(ValueError, 'changed during review'):
                self.execute(allow_audio_mismatch=True, **changes)
            self.assertNotIn('originalAudio', self.project)

    def test_mixed_transcript_sources_are_not_relabelled_as_one_file(self):
        imported = dict(origin='imported', sourceName=self.file.name, sha256='a')
        rows = [dict(text='YouTube row'), dict(text='File row', transcriptionAudioSource=imported)]
        self.assertEqual(sources.transcript_source_summary(rows)['origin'], 'mixed')
        self.assertEqual(sources.transcript_source_summary(rows[1:]), imported)

    def test_audio_with_cover_art_is_usable(self):
        cover = self.root/'cover.png'
        e.run([e.tool('ffmpeg'), '-y', '-v', 'error', '-f', 'lavfi', '-i', 'color=c=blue:s=16x16', '-frames:v', '1', '-update', '1', cover])
        audio = self.root/'soundtrack with art.mp3'
        e.run([e.tool('ffmpeg'), '-y', '-v', 'error', '-i', self.file, '-i', cover, '-map', '0:a:0',
               '-map', '1:v:0', '-c:a', 'libmp3lame', '-c:v', 'copy', '-disposition:v', 'attached_pic', audio])
        self.execute(input=audio)
        self.assertEqual(self.project['originalAudio']['sourceName'], audio.name)

if __name__ == '__main__':
    unittest.main()
