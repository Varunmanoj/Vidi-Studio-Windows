"""Desktop AI retirement keeps developer API keys and legacy local projects usable."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'engine'))
import vidistudio_engine as engine


class ApiOnlyDesktopTests(unittest.TestCase):
    def test_saved_retired_provider_falls_back_without_oauth(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'settings.json'
            saved = {'aiProvider': 'vertex', 'vertexConnected': True,
                     'models': {'summary': 'custom-summary'}, 'ttsMode': 'piper'}
            path.write_text(json.dumps(saved))
            with patch.dict(os.environ, VIDISTUDIO_CONFIG=str(path),
                            VIDISTUDIO_USE_GOOGLE_CLOUD_ANALYSIS='1'):
                config = engine.config()
            self.assertEqual(config['aiProvider'], 'developer')
            self.assertFalse(config['vertexConnected'])
            self.assertEqual(config['models']['summary'], 'custom-summary')
            self.assertEqual(config['ttsMode'], 'piper')
            self.assertEqual(json.loads(path.read_text()), saved)

    def test_old_cloud_metadata_does_not_require_a_remote_source(self):
        old = {'sourceType': 'cloud', 'cloudVideo': {'bucket': 'old', 'object': 'video.mp4'},
               'source': 'source/video.mp4'}
        with tempfile.TemporaryDirectory() as directory:
            self.assertEqual(engine.analysis_source(Path(directory), old),
                             Path(directory).resolve() / 'source/video.mp4')
            self.assertEqual(engine.project_model_stage({'models': {}}, 'summary', old), 'summary')

    def test_retired_commands_and_oauth_arguments_are_not_shipped(self):
        configured = os.environ.get('VIDISTUDIO_TEST_ENGINE')
        command = [configured] if configured else [sys.executable, str(ROOT / 'engine/vidistudio_engine.py')]
        result = subprocess.run(command + ['--help'], text=True, capture_output=True, check=True)
        for new in ('gemini-files', 'import-youtube', 'update-youtube-metadata', 'import-transcript'):
            self.assertIn(new, result.stdout)
        for retired in ('vertex-connect', 'vertex-adopt-google-signin', 'vertex-disconnect',
                        'vertex-check', 'cloud-browse', 'cloud-import', 'cloud-create',
                        'cloud-delete-project-video', '--open-private-youtube', '--caption-provenance'):
            self.assertNotIn(retired, result.stdout)
