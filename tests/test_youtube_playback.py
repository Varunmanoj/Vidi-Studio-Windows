import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
ENGINE = [os.environ['VIDISTUDIO_TEST_ENGINE']] if os.environ.get('VIDISTUDIO_TEST_ENGINE') else [
    sys.executable, str(ROOT / 'engine' / 'vidistudio_engine.py')
]
URL = 'https://www.youtube.com/watch?v=dQw4w9WgXcQ'


@unittest.skipUnless(shutil.which('ffmpeg') and shutil.which('ffprobe'), 'FFmpeg and FFprobe are required')
class YouTubePlayback(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.project = self.directory / 'project'
        self.project.mkdir()
        self.original = self.directory / 'original.mp4'
        self.make_media('-f', 'lavfi', '-i', 'color=c=blue:s=160x96:r=24',
                               '-f', 'lavfi', '-i', 'sine=frequency=220:sample_rate=48000',
                               '-t', '4', '-c:v', 'libx264', '-c:a', 'aac', self.original)
        audio = self.project / 'audio-description' / 'voice.wav'
        audio.parent.mkdir()
        self.make_media('-f', 'lavfi', '-i', 'sine=frequency=660:sample_rate=48000',
                               '-t', '0.5', audio)
        self.manifest = self.project / 'project.json'
        self.write(dict(id='private-playback-fixture', name='Private video', schemaVersion=3,
                        source='', sourceType='youtube', youtubeURL=URL, duration=4.0, hasAudio=False,
                        youtubeMetadata=dict(visibility='private', channelID='fixture-channel'),
                        youtubePrivateChannelID='fixture-channel', exports=[], thumbnails=[],
                        transcript=[dict(id='t1', start=0, end=1, text='Hello.')],
                        cues=[dict(id='ad1', start=2, end=3, text='Blue screen.', audio=audio.relative_to(self.project).as_posix(),
                                   audioText='Blue screen.', audioStart=2, audioEnd=3, audioDuration=.5)],
                        summary='A screen appears.', status='Ready'))

    def make_media(self, *args):
        subprocess.run(['ffmpeg', '-y', '-v', 'error', *map(str, args)], check=True, capture_output=True)

    def write(self, manifest):
        self.manifest.write_text(json.dumps(manifest), encoding='utf-8')

    def read(self):
        return json.loads(self.manifest.read_text(encoding='utf-8'))

    def run_engine(self, command, *args, error=None):
        completed = subprocess.run([*ENGINE, command, '--project', str(self.project), *map(str, args)],
                                   capture_output=True, text=True, encoding='utf-8', timeout=90)
        details = completed.stdout + completed.stderr
        if error:
            self.assertNotEqual(completed.returncode, 0, details)
            self.assertIn(error, details)
        else:
            self.assertEqual(completed.returncode, 0, details)
        return completed

    def assert_video_export(self, path, audio_tracks):
        media = subprocess.check_output(['ffprobe', '-v', 'error', '-show_streams', '-show_format', '-of', 'json', str(path)])
        info = json.loads(media)
        kinds = [s['codec_type'] for s in info['streams']]
        self.assertEqual(kinds.count('video'), 1)
        self.assertEqual(kinds.count('audio'), audio_tracks)
        self.assertAlmostEqual(float(info['format']['duration']), 4, delta=.06)

    def test_private_video_analysis_is_blocked_before_either_provider_can_run(self):
        settings = self.project / 'settings.json'
        saved = self.manifest.read_bytes()
        for provider in ('developer', 'vertex'):
            settings.write_text(json.dumps({'aiProvider': provider, 'vertexAuth': 'signin'}), encoding='utf-8')
            for command in ('analyze', 'transcribe', 'generate-summary', 'generate-ad-cues',
                            'reanalyze-transcript-segment', 'reanalyze-segment', 'capture-frame'):
                with self.subTest(provider=provider, command=command):
                    result = subprocess.run([*ENGINE, command, '--project', str(self.project)],
                                            env=os.environ | {'VIDISTUDIO_CONFIG': str(settings)},
                                            capture_output=True, text=True, timeout=45)
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn('Private YouTube video analysis is not supported.', result.stdout)
                    self.assertEqual(self.manifest.read_bytes(), saved)

    def test_url_only_exports_captions_and_narration_without_using_old_cache(self):
        cache = self.project / 'youtube-audio' / 'dQw4w9WgXcQ'
        cache.mkdir(parents=True)
        (cache / 'soundtrack.m4a').write_bytes(b'legacy')
        (cache / 'soundtrack.json').write_text('{}')
        unrelated = cache / 'notes.txt'
        unrelated.write_text('keep')
        for fmt in ('srt', 'vtt'):
            self.run_engine('export-subtitles', '--format', fmt, '--content', 'transcript')
            self.assertIn('Hello.', (self.project / self.read()['exports'][-1]).read_text(encoding='utf-8'))
        self.assertEqual(unrelated.read_text(), 'keep')
        self.assertEqual((cache / 'soundtrack.m4a').read_bytes(), b'legacy')
        self.run_engine('export-audio', '--media-format', 'wav')
        before = self.read()['exports']
        self.assert_audio_export(before[-1], 'pcm_s24le')
        for command in ('export-original-audio', 'export-described-audio'):
            self.run_engine(command, error='Import original audio or attach a matching local playback video with sound')
        for command in ('export-final-video', 'export-original-video', 'export-hls', 'combine-imported-audio'):
            self.run_engine(command, error='Attach a local playback video')
        for content, fmt in [('summary', 'md'), ('transcript', 'json')]:
            self.run_engine('export-subtitles', '--format', fmt, '--content', content, error='SRT or WebVTT')
        request = self.directory / 'batch.json'
        request.write_text(json.dumps(dict(jobs=[
            dict(command='export-subtitles', language='auto', resultIDs={'transcript': self.read()['activeResultIDs']['auto']['transcript']},
                 options=dict(format='vtt', content='transcript')),
            dict(command='export-selected-tracks', trackPlan=dict(media='audio', format='m4a'))
        ])))
        self.run_engine('export-batch', '--input', request, error='Attach a local playback video')
        self.assertEqual(self.read()['exports'], before)

    def test_public_link_exports_a_cached_soundtrack_and_merges_narration(self):
        project = self.read()
        project.pop('youtubePrivateChannelID')
        project['youtubeMetadata']['visibility'] = 'public'
        self.write(project)
        cache = self.project / 'youtube-audio' / URL.rsplit('=', 1)[-1]
        cache.mkdir(parents=True)
        soundtrack = cache / 'soundtrack.m4a'
        self.make_media('-i', self.original, '-vn', '-c:a', 'copy', soundtrack)
        (cache / 'soundtrack.json').write_text(json.dumps(dict(
            youtubeURL=URL, path=soundtrack.name, sha256=hashlib.sha256(soundtrack.read_bytes()).hexdigest()
        )))
        for command, codec in (('export-original-audio', 'pcm_s24le'), ('export-described-audio', 'pcm_s24le')):
            result = self.run_engine(command, '--media-format', 'wav')
            self.assertIn('Using saved YouTube audio', result.stdout)
            updated = self.read()
            relative = updated['exports'][-1]
            self.assert_audio_export(relative, codec)
            self.assertEqual(updated['exportAudioSources'][relative], dict(origin='youtube', youtubeURL=URL))
            self.assertEqual(updated['sourceType'], 'youtube')
        self.assertTrue(soundtrack.is_file())
        self.run_engine('clear-youtube-data')
        self.assertFalse(soundtrack.exists())
        self.assertTrue(all((self.project / export).is_file() for export in self.read()['exports']))

    def assert_audio_export(self, relative, codec):
        output = self.project / relative
        details = json.loads(subprocess.check_output([
            'ffprobe', '-v', 'error', '-show_streams', '-show_format', '-of', 'json', str(output)
        ]))
        self.assertEqual([(stream['codec_type'], stream['codec_name']) for stream in details['streams']],
                         [('audio', codec)])
        self.assertAlmostEqual(float(details['format']['duration']), 4.0, delta=.08)
        return output

    def test_link_project_exports_original_and_mixes_from_imported_audio(self):
        import array
        import math

        source = self.directory / 'creator-soundtrack.wav'
        self.make_media('-f', 'lavfi', '-i', 'sine=frequency=220:sample_rate=48000',
                        '-t', '3.75', source)
        self.run_engine('import-original-audio', '--input', source, '--allow-audio-mismatch')
        saved = self.read()
        for choice, codec, fmt in [
            ('export-original-audio', 'pcm_s24le', 'wav'),
            ('export-described-audio', 'pcm_s24le', 'wav'),
            ('export-audio', 'aac', 'm4a'),
        ]:
            self.run_engine(choice, '--media-format', fmt)
            output = self.assert_audio_export(self.read()['exports'][-1], codec)
            if choice == 'export-described-audio':
                pcm = subprocess.check_output([
                    'ffmpeg', '-v', 'error', '-ss', '2.1', '-i', str(output), '-t', '0.2',
                    '-f', 's16le', '-ac', '1', '-ar', '48000', '-'
                ])
                samples = array.array('h', pcm)
                for freq in (220, 660):
                    signal = sum(value * math.sin(2 * math.pi * freq * i / 48000)
                                 for i, value in enumerate(samples)) / len(samples)
                    self.assertGreater(abs(signal), 120, f'{freq} Hz missing from merged audio')
        current = self.read()
        paths = set(current['exports'])
        request = self.directory / 'audio-batch.json'
        request.write_text(json.dumps({'jobs': [
            {'command': 'export-described-audio', 'language': 'auto',
             'resultIDs': {'descriptions': current['activeResultIDs']['auto']['descriptions']},
             'options': {'media_format': 'mp3'}}
        ]}), encoding='utf-8')
        self.run_engine('export-batch', '--input', request)
        batch_output, = set(self.read()['exports']) - paths
        self.assert_audio_export(batch_output, 'mp3')
        self.run_engine('export-original-video', error='Attach a local playback video')
        updated = self.read()
        self.assertEqual(updated['sourceType'], 'youtube')
        self.assertEqual(updated['originalAudio'], saved['originalAudio'])
        self.assertNotIn('youtubePlaybackVideo', updated)
        self.assertFalse((self.project / 'youtube-audio').exists())

    def test_saved_full_mix_does_not_depend_on_a_missing_original_attachment(self):
        audio = self.directory / 'full-mix.wav'
        self.make_media('-i', self.original, '-vn', audio)
        self.run_engine('import-original-audio', '--input', audio)
        self.run_engine('import-ad-audio', '--input', audio, '--audio-mode', 'fullMix')
        original = self.read()['originalAudio']
        (self.project / original['path']).unlink()
        self.run_engine('combine-imported-audio', '--audio-only', '--media-format', 'm4a')
        self.assert_audio_export(self.read()['exports'][-1], 'aac')
        self.assertEqual(self.read()['originalAudio'], original)

    def test_attach_export_and_delete(self):
        result = self.run_engine('attach-youtube-playback', '--video', self.original)
        events = [json.loads(line) for line in result.stdout.splitlines()]
        progress = [event['contentTransferProgress'] for event in events if 'contentTransferProgress' in event]
        self.assertEqual((progress[0], progress[-1]), (0, 1))
        self.assertEqual(progress, sorted(progress))
        asset = self.read()['youtubePlaybackVideo']
        copied = self.project / asset['path']
        thumbnail = self.project / asset['thumbnail']
        self.assertEqual(copied.read_bytes(), self.original.read_bytes())
        self.assertTrue(thumbnail.read_bytes().startswith(b'\xff\xd8'))
        self.run_engine('attach-youtube-playback', '--video', self.original, error='Confirm replacement')
        self.run_engine('select-youtube-player', '--name', 'youtube', error='requires an accessible YouTube video')
        self.run_engine('export-open-audio-description-video', '--media-format', 'mp4')
        project = self.read()
        self.assertTrue(project['exports'])
        described = self.project / project['exports'][0]
        self.assert_video_export(described, 1)
        desc_id = project['activeResultIDs']['auto']['descriptions']
        request = self.directory / 'request.json'
        request.write_text(json.dumps(dict(jobs=[dict(command='export-selected-tracks',
            trackPlan=dict(media='video', format='mkv', original=True, audioMode='selectable',
                           audio=[dict(language='auto', resultID=desc_id)]))])), encoding='utf-8')
        self.run_engine('export-batch', '--input', request)
        project = self.read()
        selected = self.project / project['exports'][-1]
        self.assert_video_export(selected, 2)
        self.assertEqual((project['sourceType'], project['source'], project['youtubeURL'], project['duration']),
                         ('youtube', '', URL, 4))
        request.write_text(json.dumps(dict(components=['youtubePlaybackVideo'], resultIDs=[], exportPaths=[],
                                          playbackVideoPath=asset['path'])), encoding='utf-8')
        preview = self.directory / 'preview.json'
        self.run_engine('preview-delete-results', '--input', request, '--output', preview)
        self.assertEqual(set(json.loads(preview.read_text())['files']), {asset['path'], asset['thumbnail']})
        self.run_engine('delete-results', '--input', request)
        project = self.read()
        self.assertNotIn('youtubePlaybackVideo', project)
        self.assertTrue(self.original.exists() and selected.exists() and described.exists())
        self.assertFalse(copied.exists() or thumbnail.exists())
        self.assertEqual(project['youtubeURL'], URL)
        self.assertEqual(project['activeResultIDs']['auto']['descriptions'], desc_id)
        self.run_engine('export-open-audio-description-video', error='Attach a local playback video')

    def test_wrong_duration_and_local_project(self):
        path = self.directory / 'short.mp4'
        self.make_media('-i', self.original, '-t', '3', '-c', 'copy', path)
        self.run_engine('attach-youtube-playback', '--video', self.original)
        saved = self.manifest.read_bytes()
        failure = self.run_engine('attach-youtube-playback', '--video', path, '--replace-existing',
                                  error='Playback video duration does not match.')
        self.assertIn('YouTube duration: 4 seconds', failure.stdout)
        self.assertIn('Local video duration: 3 seconds', failure.stdout)
        self.assertEqual(self.manifest.read_bytes(), saved)
        decision = json.loads(failure.stdout.splitlines()[-1])['importIssue']
        self.assertRegex(decision['token'], r'^[0-9a-f]{64}$')
        self.run_engine('attach-youtube-playback', '--video', path, '--replace-existing',
                        '--accept-import-warning', decision['token'])
        project = self.read()
        asset = project['youtubePlaybackVideo']
        self.assertEqual((project['duration'], asset['timingAcceptedFor']), (4, 4))
        self.assertEqual((self.project / asset['path']).read_bytes(), path.read_bytes())
        self.run_engine('export-open-audio-description-video', '--media-format', 'mp4')
        self.run_engine('remove-youtube-playback')
        project = self.read()
        project['sourceType'] = 'local'
        self.write(project)
        self.run_engine('attach-youtube-playback', '--video', self.original, error='available for YouTube projects')
        self.assertNotIn('youtubePlaybackVideo', self.read())

    def test_replacement_keeps_only_the_confirmed_copy_and_thumbnail(self):
        replacement = self.directory / 'replacement.mp4'
        self.make_media('-f', 'lavfi', '-i', 'color=c=red:s=160x96:r=24',
                        '-t', '4', '-c:v', 'libx264', replacement)
        self.run_engine('attach-youtube-playback', '--video', self.original)
        first = self.read()['youtubePlaybackVideo']
        original_paths = {first['path'], first['thumbnail']}
        saved = self.manifest.read_bytes()
        self.run_engine('attach-youtube-playback', '--video', replacement, error='Confirm replacement')
        self.assertEqual(self.manifest.read_bytes(), saved)
        self.assertTrue(all((self.project / path).is_file() for path in original_paths))

        self.run_engine('attach-youtube-playback', '--video', replacement, '--replace-existing')
        current = self.read()['youtubePlaybackVideo']
        self.assertEqual(current['sourceName'], replacement.name)
        self.assertEqual((self.project / current['path']).read_bytes(), replacement.read_bytes())
        self.assertEqual(
            {path.relative_to(self.project).as_posix() for path in (self.project / 'playback').iterdir()},
            {current['path'], current['thumbnail']},
        )
        self.assertTrue(self.original.is_file() and replacement.is_file())

    def test_audio_exports_use_copy_without_overwriting_saved_audio_preferences(self):
        project = self.read()
        preferences = {'export': 'imported', 'playback': 'imported', 'transcription': 'imported'}
        project['audioSources'] = preferences
        self.write(project)
        self.run_engine('attach-youtube-playback', '--video', self.original)
        audio = self.directory / 'soundtrack.wav'
        self.make_media('-i', self.original, '-vn', audio)
        self.run_engine('inspect-original-audio', '--input', audio, error='Remove the local playback video')
        self.run_engine('export-original-audio', '--media-format', 'wav')
        self.run_engine('export-described-audio', '--media-format', 'm4a')
        exported = self.read()
        self.assertEqual(exported['audioSources'], preferences)
        self.assertEqual(exported['youtubeURL'], URL)
        for path in exported['exports']:
            data = subprocess.check_output(['ffprobe', '-v', 'error', '-show_streams', '-of', 'json', str(self.project / path)])
            self.assertEqual([s['codec_type'] for s in json.loads(data)['streams']], ['audio'])
        self.assertEqual(len(exported['exports']), 2)
        self.run_engine('remove-youtube-playback')
        self.run_engine('inspect-original-audio', '--input', audio)
        self.assertEqual(self.read()['audioSources'], preferences)

    def test_choose_what_to_delete_can_remove_original_audio_independently(self):
        audio = self.directory / 'original.wav'
        self.make_media('-i', self.original, '-vn', audio)
        self.run_engine('import-original-audio', '--input', audio)
        self.run_engine('set-audio-sources', '--playback-audio-source', 'imported', '--transcription-audio-source', 'imported')
        initial = self.read()
        path = initial['originalAudio']['path']
        before = self.project / path
        request = self.directory / 'delete.json'
        preview = self.directory / 'preview.json'
        selection = dict(components=['originalAudio'], resultIDs=[], exportPaths=[])
        request.write_text(json.dumps(dict(selection, originalAudioPath='imports/replaced.wav')), encoding='utf-8')
        self.run_engine('delete-results', '--input', request, error='The original audio changed.')
        self.assertTrue(before.is_file())

        request.write_text(json.dumps(dict(selection, originalAudioPath=path)), encoding='utf-8')
        self.run_engine('preview-delete-results', '--input', request, '--output', preview)
        self.assertEqual(json.loads(preview.read_text())['files'], [path])
        self.assertTrue(before.is_file())
        self.run_engine('delete-results', '--input', request)
        final = self.read()
        self.assertNotIn('originalAudio', final)
        self.assertEqual(final['audioSources'], dict(export='youtube', playback='youtube', transcription='youtube'))
        self.assertEqual(final['activeResultIDs'], initial['activeResultIDs'])
        self.assertEqual(final['youtubeURL'], URL)
        self.assertFalse(before.exists())
        self.assertTrue(audio.is_file())

    def test_video_and_original_audio_require_explicit_removal_before_switching(self):
        audio = self.directory / 'original.wav'
        self.make_media('-i', self.original, '-vn', audio)
        self.run_engine('import-original-audio', '--input', audio)
        imported = self.read()['originalAudio']
        audio_copy = self.project / imported['path']
        self.run_engine('attach-youtube-playback', '--video', self.original, '--replace-existing',
                        error='Remove the original audio file')
        self.assertEqual(self.read()['originalAudio'], imported)
        self.assertTrue(audio_copy.is_file())

        self.run_engine('remove-original-audio')
        self.assertNotIn('originalAudio', self.read())
        self.assertFalse(audio_copy.exists())
        self.assertTrue(audio.is_file())
        self.run_engine('attach-youtube-playback', '--video', self.original)
        attached = self.read()['youtubePlaybackVideo']
        self.run_engine('import-original-audio', '--input', audio, '--replace-existing',
                        error='Remove the local playback video')
        self.assertEqual(self.read()['youtubePlaybackVideo'], attached)
        self.assertNotIn('originalAudio', self.read())

        # A retained attachment still blocks import when its file is missing.
        (self.project / attached['path']).unlink()
        self.run_engine('inspect-original-audio', '--input', audio, error='Remove the local playback video')
        self.run_engine('remove-youtube-playback')
        self.run_engine('import-original-audio', '--input', audio)
        self.assertIn('originalAudio', self.read())

    def test_public_and_unlisted_attach_export_and_remove(self):
        for visibility in ('public', 'unlisted'):
            with self.subTest(visibility=visibility):
                project = self.read()
                project.pop('youtubePrivateChannelID', None)
                project['youtubeMetadata']['visibility'] = visibility
                self.write(project)
                self.run_engine('attach-youtube-playback', '--video', self.original)
                saved = self.read()
                copy = self.project / saved['youtubePlaybackVideo']['path']
                self.assertEqual(copy.read_bytes(), self.original.read_bytes())
                self.run_engine('select-youtube-player', '--name', 'youtube')
                self.assertIs(self.read()['youtubePlaybackVideo']['useYouTubePlayer'], True)
                self.run_engine('export-closed-audio-description-video', '--media-format', 'mov', '--replace-existing')
                current = self.read()
                self.assert_video_export(self.project / current['exports'][-1], 2)
                self.assertEqual((current['sourceType'], current['source'], current['youtubeURL']), ('youtube', '', URL))
                self.assertEqual(current['youtubeMetadata']['visibility'], visibility)
                self.assertIs(current['youtubePlaybackVideo']['useYouTubePlayer'], True)
                self.run_engine('select-youtube-player', '--name', 'local')
                self.assertIs(self.read()['youtubePlaybackVideo']['useYouTubePlayer'], False)
                self.run_engine('remove-youtube-playback')
                self.assertFalse(copy.exists())
                self.assertTrue(self.original.exists())
                self.assertNotIn('youtubePlaybackVideo', self.read())
