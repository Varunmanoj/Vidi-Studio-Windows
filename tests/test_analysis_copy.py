"""Exercise smaller AI copies with real local video, including previous project formats."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'engine'))
import vidistudio_engine as engine


class AnalysisCopyTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        source = tempfile.TemporaryDirectory()
        cls.addClassCleanup(source.cleanup)
        cls.original = Path(source.name).resolve() / 'original.mp4'
        subprocess.run([engine.tool('ffmpeg'), '-nostdin', '-v', 'error',
                        '-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=24:duration=2',
                        '-f', 'lavfi', '-i', 'sine=frequency=540:duration=2',
                        '-c:v', 'libx264', '-preset', 'ultrafast', '-crf', '10',
                        '-c:a', 'aac', str(cls.original)], check=True)
        cls.original_bytes = cls.original.read_bytes()

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.work = Path(self.tmp.name).resolve()
        self.library = self.work / 'library'
        config = self.work / 'config.json'
        config.write_text('{}')
        self.enterContext(patch.dict(os.environ, {'VIDISTUDIO_CONFIG': str(config)}))

    def tearDown(self):
        self.assertEqual(self.original.read_bytes(), self.original_bytes)

    def command(self, *args):
        with patch.object(sys, 'argv', ['engine', *map(str, args)]):
            engine.main()

    def result(self):
        manifest, = self.library.glob('*/project.json')
        return manifest.parent, json.loads(manifest.read_text(encoding='utf-8'))

    def imported(self, reduce=True):
        args = ['import-video', '--library', self.library, '--video', self.original]
        if reduce:
            args.append('--smaller-ai-copy')
        self.command(*args)
        root, project = self.result()
        self.assertEqual((root / project['source']).read_bytes(), self.original_bytes)
        if reduce:
            copy = engine.analysis_source(root, project)
            self.assertEqual(copy, root / project['analysisCopy']['path'])
            self.assertLess(copy.stat().st_size, len(self.original_bytes))
        return root, project

    def test_openai_original_import_keeps_gemini_limit_and_requires_verification(self):
        # Exercise the real local import and probe without a multi-GB test fixture or any network calls.
        args = ['import-video', '--library', self.library, '--video', self.original]
        with patch.object(engine, 'MAX_LOCAL_VIDEO_SIZE_BYTES', len(self.original_bytes) - 1):
            with self.assertRaisesRegex(ValueError, 'up to 2 GB'):
                self.command(*args)
            with self.assertRaisesRegex(ValueError, 'Verify the OpenAI'):
                self.command(*args, '--openai-original')
            with self.assertRaisesRegex(ValueError, 'original local video'):
                self.command(*args, '--openai-original', '--smaller-ai-copy')
            self.assertFalse(self.library.exists())
            Path(os.environ['VIDISTUDIO_CONFIG']).write_text(json.dumps({'openAIKeyValid': True}))
            with patch.dict(os.environ, VIDISTUDIO_OPENAI_API_KEY=''):
                self.command(*args, '--openai-original')
            root, project = self.result()
            self.assertFalse(project.get('analysisCopy'))
            self.assertEqual(project['videoAnalysisProvider'], 'openai')
            self.assertFalse(project['transcript'] or project['summary'] or project['cues'])
            self.assertNotIn('hasProcessed', project)
            source = engine.analysis_source(root, project)
            self.assertEqual(source.read_bytes(), self.original_bytes)
            # Local metadata refresh must work even without a Gemini-sized copy.
            with patch.object(engine, 'thumbnails', wraps=engine.thumbnails) as refresh:
                self.command('prepare-video', '--project', root)
                refresh.assert_called_once()
            _, refreshed = self.result()
            self.assertTrue(refreshed['thumbnails'])
            self.assertEqual(refreshed['videoAnalysisProvider'], 'openai')
            self.assertEqual(source.read_bytes(), self.original_bytes)
            with self.assertRaisesRegex(ValueError, 'up to 2 GB'):
                engine.ensure_supported_local_video(source)

    def test_project_provider_round_trip_preserves_history_and_global_settings(self):
        root, project = self.imported(reduce=False)
        manifest = root / 'project.json'
        config = Path(os.environ['VIDISTUDIO_CONFIG'])
        cfg = dict(localAIProvider='openai', openAIKeyValid=True,
                   localProviderOverrides={'summary': 'gemini-developer', 'screen_text': 'gemini-developer'})
        config.write_text(json.dumps(cfg))
        route = engine.provider_policy.provider
        self.assertNotIn('videoAnalysisProvider', project)
        self.assertEqual(route({}, 'summary', project), 'gemini-developer')
        self.assertEqual(route(cfg, 'transcribe', project), 'openai')
        self.assertEqual(route(cfg, 'summary', project), 'gemini-developer')
        for value in ('openai', 'gemini-developer', 'default'):
            self.command('set-video-provider', '--project', root, '--project-provider', value)
            saved = json.loads(manifest.read_text())
            self.assertEqual(saved.get('videoAnalysisProvider', 'default'), value)
            for task in ('transcribe', 'generate-summary', 'generate-ad-cues', 'reanalyze-segment',
                         'reanalyze-transcript-segment', 'local_video'):
                self.assertEqual(route(cfg, task, saved), value if value != 'default' else route(cfg, task, project))
            self.assertEqual(route(cfg, 'screen_text', saved), 'gemini-developer')
            self.assertEqual(route(cfg, 'text_rewrite', saved), 'openai')
            self.assertEqual(json.loads(config.read_text()), cfg)
            saved.pop('videoAnalysisProvider', None)
            self.assertEqual(saved, project)
        youtube = dict(project, sourceType='youtube', videoAnalysisProvider='openai')
        manifest.write_text(json.dumps(youtube))
        with self.assertRaisesRegex(ValueError, 'local video'):
            self.command('set-video-provider', '--project', root, '--project-provider', 'openai')
        self.assertEqual(route(cfg, 'transcribe', youtube), 'gemini-developer')
        self.assertEqual(json.loads(manifest.read_text()), youtube)

    def test_openai_reads_original_and_gemini_reuses_saved_copy_after_switch(self):
        root, project = self.imported()
        original = root / project['source']
        reduced = root / project['analysisCopy']['path']
        saved_copy = reduced.read_bytes()
        Path(os.environ['VIDISTUDIO_CONFIG']).write_text(json.dumps({'openAIKeyValid': True}))
        self.command('set-copy-playback', '--project', root, '--playback-copy', 'ai')
        self.command('set-video-provider', '--project', root, '--project-provider', 'openai')
        _, project = self.result()
        self.assertTrue(project['useAnalysisCopy'])
        for left, right in [(0, None), (0.5, 1.5)]:
            with self.subTest(left=left, right=right):
                video = engine.openai_media.Video(root, project, engine, left, right)
                self.assertEqual(video.source, original)
                data = video.read(dict(start_seconds=0, end_seconds=1, modalities=['frames', 'audio'], frames=dict(fps=1)))
                self.assertTrue(data['frames'][0]['image_url'].startswith('data:image/jpeg;base64,'))
                self.assertTrue(data['audio']['audio_url'].startswith('data:audio/wav;base64,'))
        self.command('set-video-provider', '--project', root, '--project-provider', 'gemini-developer')
        _, project = self.result()
        self.assertTrue(project['useAnalysisCopy'])
        self.assertEqual(reduced.read_bytes(), saved_copy)
        # Stop at the Files API boundary without uploading or fabricating a remote reply.
        def before_upload(client, path, progress):
            self.assertEqual(path, reduced)
            raise engine.ProcessingCancelled('stop before upload')
        with patch.object(engine.gemini_adapter, 'ready_file', before_upload), self.assertRaises(engine.ProcessingCancelled):
            engine.reusable_video(root, project, None)
        self.assertNotIn('geminiVideo', project)
        self.assertEqual(self.result()[1], project)

    def test_mixed_tasks_ignore_preview_and_openai_requires_original(self):
        root, project = self.imported()
        reduced = root / project['analysisCopy']['path']
        original = root / project['source']
        self.assertNotIn('videoAnalysisProvider', project)
        self.assertEqual(engine.openai_media.Video(root, project, engine).source, original)
        self.assertEqual(engine.analysis_source(root, project), reduced)
        original.rename(root / 'unavailable.mp4')
        with self.assertRaisesRegex(ValueError, 'original video'):
            engine.openai_media.Video(root, project, engine)
        self.assertTrue(reduced.is_file())
        self.assertEqual(self.result()[1], project)

    def test_legacy_cloud_metadata_remains_readable_without_a_remote_request(self):
        root, project = self.imported()
        ref = dict(project='origin', bucket='source', object='large.mp4', generation='7', ownership='referenced')
        project.update(sourceType='cloud', cloudVideo=ref, originalCloudVideo=ref)
        engine.save(root, project)
        stored = (root / 'project.json').read_bytes()
        self.assertEqual(engine.analysis_source(root, project), root / project['analysisCopy']['path'])
        with self.assertRaisesRegex(ValueError, 'local project'):
            engine.openai_media.Video(root, project, engine)
        self.assertEqual((root / 'project.json').read_bytes(), stored)
        self.assertEqual(self.result()[1]['originalCloudVideo'], ref)

    def test_failed_commit_discards_staging_without_publishing_a_partial_project(self):
        rename = Path.rename
        def fail_publish(path, target):
            if path.parent.name.startswith('.import-') and path.name == 'project':
                self.assertEqual(list(self.library.glob('*/project.json')), [])
                self.assertTrue((path / 'project.json').is_file())
                raise OSError('Failed to publish')
            return rename(path, target)
        with patch.object(Path, 'rename', fail_publish), self.assertRaisesRegex(OSError, 'Failed to publish'):
            self.imported()
        self.assertEqual(list(self.library.iterdir()), [])

    def test_cancelled_conversion_discards_local_project(self):
        with patch.object(engine, 'check_copy_cancellation', side_effect=engine.ProcessingCancelled('cancelled')), \
                self.assertRaises(engine.ProcessingCancelled):
            self.imported()
        self.assertEqual(list(self.library.iterdir()), [])

    def test_local_project_can_create_its_first_ai_copy_and_keep_saved_results(self):
        root, before = self.imported(reduce=False)
        before['transcript'] = [{'id': 't', 'start': 0, 'end': 1, 'text': 'Original transcript'}]
        before['geminiVideo'] = {'fingerprint': 'old'}
        engine.save(root, before)
        self.command('regenerate-ai-copy', '--project', root)
        _, after = self.result()
        self.assertTrue(engine.analysis_source(root, after).is_file())
        self.assertNotEqual(after['source'], after['analysisCopy']['path'])
        self.assertEqual(after['transcript'], before['transcript'])
        self.assertEqual(after['source'], before['source'])
        self.assertNotIn('geminiVideo', after)
        self.assertFalse(after.get('useAnalysisCopy'))

    def test_failed_save_keeps_prior_local_copy_and_legacy_provenance(self):
        root, project = self.imported()
        project['originalCloudVideo'] = dict(bucket='previous', generation='4')
        engine.save(root, project)
        previous = engine.analysis_source(root, project)
        saved = (root/'project.json').read_bytes()
        with patch.object(engine, 'save', side_effect=OSError('save failed')), self.assertRaisesRegex(OSError, 'save failed'):
            self.command('regenerate-ai-copy', '--project', root)
        self.assertEqual((root/'project.json').read_bytes(), saved)
        self.assertEqual(list((root/'analysis').glob('*.mp4')), [previous])

    def test_regeneration_validates_and_saves_before_retiring_managed_copies(self):
        root, before = self.imported()
        old = engine.analysis_source(root, before)
        orphan = root / 'analysis/ai-000000000000.mp4'
        orphan.write_bytes(old.read_bytes())
        unrelated = root / 'analysis/user-video.mp4'
        unrelated.write_bytes(b'user file')
        unlink = Path.unlink
        def check_committed(path, *args, **kwargs):
            if path in (old, orphan):
                fresh = engine.analysis_source(root, self.result()[1])
                self.assertNotIn(fresh, (old, orphan))
                self.assertTrue(fresh.is_file())
            return unlink(path, *args, **kwargs)
        with patch.object(Path, 'unlink', check_committed):
            self.command('regenerate-ai-copy', '--project', root)
        self.assertFalse(old.exists())
        self.assertFalse(orphan.exists())
        self.assertTrue(unrelated.exists())
        self.assertEqual((root / before['source']).read_bytes(), self.original_bytes)

    def test_locked_previous_copy_rolls_back_replacement(self):
        root, before = self.imported()
        old = engine.analysis_source(root, before)
        unlink = Path.unlink
        def locked(path, *args, **kwargs):
            if path == old:
                raise PermissionError('copy is open')
            return unlink(path, *args, **kwargs)
        with patch.object(Path, 'unlink', locked), self.assertRaisesRegex(engine.import_assets.ImportIssue, 'Close any player'):
            self.command('regenerate-ai-copy', '--project', root)
        self.assertEqual(self.result()[1], before)
        self.assertEqual(list((root/'analysis').glob('*.mp4')), [old])
