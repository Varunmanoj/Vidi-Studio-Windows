"""Exercise the request sent by the Windows export dialog through the real CLI."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


class OriginalVideoExport(unittest.TestCase):
    @unittest.skipUnless(shutil.which("ffmpeg"), "FFmpeg is required to generate the input")
    def test_direct_and_batch_preserve_the_original(self):
        packaged = os.environ.get("VIDISTUDIO_TEST_ENGINE")
        engine = [packaged] if packaged else [sys.executable, str(Path(__file__).resolve().parents[1] / "engine/vidistudio_engine.py")]
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "Test film.mov"
            subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                            "testsrc2=size=96x64:rate=10", "-f", "lavfi", "-i", "sine=frequency=400",
                            "-t", "1", "-c:v", "libx264", "-c:a", "aac", "-metadata", "title=Preserve me",
                            str(source)], check=True)
            digest = hashlib.sha256(source.read_bytes()).digest()
            config = root / "config.json"
            config.write_text("{}", encoding="utf-8")

            def cli(*args, success=True):
                run = subprocess.run(engine + list(map(str, args)), capture_output=True, text=True,
                                     encoding="utf-8", timeout=60, env=os.environ | {"VIDISTUDIO_CONFIG": str(config)})
                self.assertEqual(run.returncode == 0, success, run.stdout + run.stderr)
                return run.stdout

            library = root / "library"
            cli("import-video", "--video", source, "--library", library)
            project = next(library.iterdir())
            options = ["--project", project, "--captions", "none", "--content", "transcript"]
            cli("export-original-video", *options)
            report = lambda: json.loads((project / "project.json").read_text(encoding="utf-8"))
            exported = project / report()["exports"][0]
            self.assertEqual(exported.suffix, ".mov")
            self.assertEqual(hashlib.sha256(exported.read_bytes()).digest(), digest)
            self.assertIn("already exists", cli("export-original-video", *options, success=False))
            jobs = root / "jobs.json"
            job = {"command": "export-original-video", "language": "auto", "resultIDs": {},
                   "options": {"captions": "none", "content": "transcript"}}
            jobs.write_text(json.dumps({"jobs": [job]}), encoding="utf-8")
            cli("export-batch", "--input", jobs, "--project", project)
            batch_export = project / report()["exports"][-1]
            self.assertNotEqual(batch_export, exported)
            self.assertEqual(batch_export.suffix, ".mov")
            self.assertEqual(hashlib.sha256(batch_export.read_bytes()).digest(), digest)
            batch_export.write_bytes(b"Keep the existing export")
            cli("export-batch", "--input", jobs, "--project", project)
            self.assertEqual(batch_export.read_bytes(), b"Keep the existing export")
            job["replaceExisting"] = True
            jobs.write_text(json.dumps({"jobs": [job]}), encoding="utf-8")
            cli("export-batch", "--input", jobs, "--project", project)
            self.assertEqual(hashlib.sha256(exported.read_bytes()).digest(), digest)
            self.assertEqual(hashlib.sha256(batch_export.read_bytes()).digest(), digest)
            self.assertEqual(len(report()["exports"]), 2)
            self.assertFalse(list(exported.parent.glob(".*.generating-*")))
