import contextlib
import json
import os
import struct
import subprocess
import sys
import tempfile
import unittest
from copy import deepcopy
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

from test_engine import engine, ENGINE


class ExportFormats(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='vidistudio-format-test-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        (self.root/'source').mkdir()
        (self.root/'audio-description').mkdir()
        engine.run([engine.tool('ffmpeg'), '-y', '-v', 'error', '-f', 'lavfi',
                    '-i', 'testsrc2=size=192x108:rate=24', '-f', 'lavfi',
                    '-i', 'sine=frequency=440:sample_rate=48000', '-t', '2',
                    '-c:v', 'libx264', '-c:a', 'aac', self.root/'source/video.mp4'])
        engine.run([engine.tool('ffmpeg'), '-y', '-v', 'error', '-f', 'lavfi',
                    '-i', 'sine=frequency=880:sample_rate=48000', '-t', '0.3',
                    self.root/'audio-description/narration.wav'])
        self.project = dict(name='Format Demo', sourceType='upload', source='source/video.mp4',
                            duration=2, width=192, height=108, hasAudio=True,
                            transcript=[dict(id='t', start=.2, end=.5, text='Hello.')],
                            cues=[dict(id='ad', start=1, end=1.5, text='A shape moves.',
                                       audioText='A shape moves.', audio='audio-description/narration.wav')],
                            exports=[])

    def test_delayed_source_audio_keeps_its_position_and_silent_tail(self):
        # The soundtrack begins after the first frame and finishes before the last.
        # Narration must stay on the video clock, independent of that delay.
        engine.run([engine.tool('ffmpeg'), '-y', '-v', 'error', '-f', 'lavfi',
                    '-i', 'testsrc2=size=192x108:rate=24:duration=2', '-itsoffset', '0.6',
                    '-f', 'lavfi', '-i', 'sine=frequency=440:sample_rate=48000:duration=0.25',
                    '-c:v', 'libx264', '-c:a', 'aac', self.root/self.project['source']])

        def check_track(path, index, described):
            samples = subprocess.check_output([engine.tool('ffmpeg'), '-v', 'error', '-i', path,
                                               '-map', f'0:a:{index}', '-ac', '1', '-ar', '8000',
                                               '-f', 's16le', '-'])
            pcm = [abs(sample) for sample, in struct.iter_unpack('<h', samples)]
            self.assertAlmostEqual(len(pcm) / 8000, 2, delta=.06)
            self.assertLess(max(pcm[:4000]), 100)  # before the original tone
            self.assertGreater(max(pcm[5200:6400]), 500)  # source at 0.65–0.8 s
            self.assertEqual(max(pcm[8400:10000]) > 500, described)  # AD at 1.05–1.25 s
            self.assertLess(max(pcm[12000:]), 100)

        for described in (False, True):
            with self.subTest(described=described):
                engine.export_program_audio(self.root, self.project, described=described)
                check_track(self.root/self.project['exports'][-1], 0, described)
        engine.export(self.root, self.project, selectable=True, captions='closed')
        movie = self.root/self.project['exports'][-1]
        check_track(movie, 0, False)
        check_track(movie, 1, True)

        # Selected tracks go through a separate muxer, including original-only audio.
        for fmt in ('m4a', 'mka'):
            with self.subTest(selected=fmt):
                plan = engine.multitrack_exports.validate(
                    self.root, self.project, dict(media='audio', format=fmt, original=True), engine)
                with patch.object(engine, 'save'):
                    engine.multitrack_exports.execute(self.root, self.project, plan, engine)
                check_track(self.root/self.project['exports'][-1], 0, False)

        # Imported narration can also be combined with this same delayed source.
        imported = 'audio-description/imported.wav'
        engine.run([engine.tool('ffmpeg'), '-v', 'error', '-i', self.root/'audio-description/narration.wav',
                    '-af', 'adelay=1000:all=1,apad', '-t', '2', self.root/imported])
        self.project['importedAudioDescription'] = dict(mode='narration', path=imported, duration=2)
        args = SimpleNamespace(audio_only=False, audio_presentation='selectable', media_format='mov',
                               captions='none', content='transcript', replace_existing=False)
        engine.import_assets.combine_audio(args, self.root, self.project, engine)
        movie = self.root/self.project['exports'][-1]
        check_track(movie, 0, False)
        check_track(movie, 1, True)

    def test_local_audio_choices_encode_each_selected_format_and_replace_safely(self):
        for format in engine.AUDIO_EXPORT_FORMATS:
            for choice in ('original', 'described', 'narration'):
                with self.subTest(format=format, choice=choice):
                    if choice == 'narration':
                        engine.export(self.root, self.project, audio_only=True, media_format=format)
                    else:
                        engine.export_program_audio(self.root, self.project, described=choice == 'described', media_format=format)
                    path = self.root/self.project['exports'][-1]
                    self.assertEqual(path.suffix, '.' + format)
                    engine.validate_audio_export(path, 2, format)
        self.assertEqual(len(self.project['exports']), 9)
        output = self.root/'exports/auto/Format Demo - Original Video Audio.wav'
        before = output.read_bytes()
        with self.assertRaisesRegex(ValueError, 'Confirm replacement'):
            engine.export_program_audio(self.root, self.project, media_format='wav')
        with patch.object(engine, 'run', side_effect=ValueError('encoder failed')):
            with self.assertRaisesRegex(ValueError, 'encoder failed'):
                engine.export_program_audio(self.root, self.project, media_format='wav', replace_existing=True)
        self.assertEqual(output.read_bytes(), before)
        self.assertFalse(list((self.root/'exports').rglob('.*generating*')))

    def test_video_containers_preserve_selectable_tracks_and_open_caption_modes(self):
        for format in engine.VIDEO_EXPORT_FORMATS:
            for captions in ('none', 'closed', 'dual-closed', 'open'):
                with self.subTest(format=format, captions=captions):
                    engine.export(self.root, self.project, selectable=True, captions=captions, media_format=format)
                    path = self.root/self.project['exports'][-1]
                    self.assertEqual(path.suffix, '.' + format)
                    engine.validate_closed_audio_description_export(path, 2, captions)
                    if captions != 'open':
                        engine.validate_video_stream_copy(self.root/self.project['source'], path)
                    info = engine.probe(path)
                    self.assertIn('matroska' if format == 'mkv' else 'mov', info['format']['format_name'])
            engine.export(self.root, self.project, captions='dual-closed', media_format=format)
            engine.validate_captioned_video(self.root/self.project['exports'][-1], 2, 'dual-closed')
            engine.export_captioned_video(self.root, self.project, dual_closed=True, media_format=format)
            engine.validate_captioned_video(self.root/self.project['exports'][-1], 2, 'dual-closed')
            engine.export_captioned_video(self.root, self.project, open_captions=True, media_format=format)
            engine.validate_captioned_video(self.root/self.project['exports'][-1], 2, 'open')
        self.assertEqual(len(self.project['exports']), 28)

    def test_cli_selected_formats_reach_packaged_dispatch_and_reject_wrong_category(self):
        (self.root/'project.json').write_text(json.dumps(self.project))
        config = self.root/'settings.json'
        config.write_text('{}')
        env = os.environ | {'VIDISTUDIO_CONFIG': str(config)}
        prefix = ([os.environ['VIDISTUDIO_TEST_ENGINE']] if os.environ.get('VIDISTUDIO_TEST_ENGINE')
                  else [sys.executable, str(ENGINE)])
        for command, format, caption_args in (
            ('export-closed-audio-description-video', 'mkv', ['--captions', 'dual-closed']),
            ('export-open-audio-description-video', 'mp4', ['--captions', 'closed']),
            ('export-dual-closed-caption-video', 'mov', []),
            ('export-open-caption-video', 'm4v', []),
            ('export-audio', 'wav', []),
            ('export-original-audio', 'm4a', []),
            ('export-described-audio', 'mp3', []),
        ):
            with self.subTest(command=command, format=format):
                result = subprocess.run([*prefix, command, '--project', str(self.root),
                                         '--media-format', format, '--content', 'transcript', *caption_args],
                                        capture_output=True, text=True, env=env)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                project = json.loads((self.root/'project.json').read_text())
                self.assertTrue(project['exports'][-1].endswith('.' + format))
        for command, format in (('export-audio', 'mkv'), ('export-closed-caption-video', 'wav')):
            result = subprocess.run([*prefix, command, '--project', str(self.root), '--media-format', format],
                                    capture_output=True, text=True, env=env)
            self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
            self.assertIn('supported export format', result.stdout)


if __name__ == '__main__':
    unittest.main()
