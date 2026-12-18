import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]


class ExportParityChecker(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        workspace = Path(os.environ.get('VIDISTUDIO_DESKTOP_WORKSPACE', ROOT.parent))
        cls.mac = workspace / 'VidiStudio Mac'
        if not (cls.mac / 'engine/youtube_playback.py').is_file():
            raise unittest.SkipTest('Export parity requires the Mac checkout.')

    def check_fixture(self, mutate=False):
        with tempfile.TemporaryDirectory() as folder:
            fixture = Path(folder)
            (fixture / 'script').mkdir()
            (fixture / 'engine').mkdir()
            checker = fixture / 'script/check-mac-export-parity.py'
            shutil.copy2(ROOT / 'script/check-mac-export-parity.py', checker)
            for name in ('vidistudio_engine.py', 'youtube_playback.py', 'process_control.py', 'audio_sources.py', 'language_results.py', 'multitrack_exports.py'):
                shutil.copy2(ROOT / 'engine' / name, fixture / 'engine' / name)
            if mutate == 'tracks':
                tracks = fixture / 'engine/multitrack_exports.py'
                tracks.write_text(tracks.read_text().replace("'Original Audio'", "'Original Sound'"))
            elif mutate:
                downloader = fixture / 'engine/youtube_playback.py'
                source = downloader.read_text(encoding='utf-8')
                self.assertIn('asset is None', source)
                downloader.write_text(source.replace('asset is None', 'asset is not None'), encoding='utf-8')
            return subprocess.run([sys.executable, str(checker), '--mac-root', str(self.mac)],
                                  capture_output=True, text=True)

    def test_shared_export_source_checks_pass(self):
        result = self.check_fixture()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('shared export/progress functions', result.stdout)

    def test_changed_attachment_check_is_rejected(self):
        result = self.check_fixture(mutate=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Export parity needs review: engine/youtube_playback.py', result.stdout + result.stderr)

    def test_multitrack_engine_drift_is_rejected(self):
        result = self.check_fixture(mutate='tracks')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('multitrack_exports.py', result.stdout + result.stderr)
