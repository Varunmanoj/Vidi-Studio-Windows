"""Exercise the real release guard with isolated fake credentials and nested packages."""
import http.client
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
GUARD = ROOT / "script/youtube_release.py"
KEY = "AIza" + "Z" * 35
PAYLOAD = json.dumps({"apiKey": KEY})


def archive(entries):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as package:
        for name, data in entries.items():
            package.writestr(name, data)
    return buffer.getvalue()


class YouTubePublisherTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.source = self.folder / "private config.json"
        self.source.write_text(json.dumps({"apiKey": " " + KEY + " ", "clientSecret": "must-stay-private"}))

    def guard(self, *args, ok=True):
        result = subprocess.run([sys.executable, str(GUARD), *args], cwd=self.folder,
            env={**os.environ, "VIDISTUDIO_YOUTUBE_CONFIG": str(self.source)},
            capture_output=True, text=True)
        output = result.stdout + result.stderr
        for secret in (KEY, "must-stay-private"):
            self.assertNotIn(secret, output)
        self.assertEqual(ok, result.returncode == 0, output)

    def test_missing_broken_or_blank_source_blocks_release(self):
        self.source.unlink()
        self.guard(ok=False)
        for value in ("{", "null", "[]", "{}", '{"apiKey":" "}', '{"apiKey":1}', '{"apiKey":"YOUR_API_KEY"}'):
            with self.subTest(value=value):
                self.source.write_text(value)
                self.guard(ok=False)

    def test_bundle_strips_unrelated_fields_and_rejects_stale_config(self):
        target = self.folder / "youtube-config.json"
        self.guard("--prepare", str(target))
        self.assertEqual(json.loads(target.read_text()), {"apiKey": KEY})
        self.guard("--verify", str(target))
        target.write_text(PAYLOAD.replace("Z", "Y"))
        self.guard("--verify", str(target), ok=False)
        self.guard("--verify", str(self.source), ok=False)

    def test_store_and_direct_check_the_application_inside_the_archive(self):
        for arch in ("x64", "arm64"):
            for suffix in (".zip", ".msixupload"):
                path = self.folder / (arch + suffix)
                for config in (None, "", '{"apiKey":""}', PAYLOAD):
                    with self.subTest(arch=arch, suffix=suffix, configured=config == PAYLOAD):
                        app = archive({} if config is None else {"youtube-config.json": config})
                        entries = {}
                        if suffix == ".zip":
                            entries["Dependencies\\" + arch + "\\runtime.msix"] = archive({"youtube-config.json": PAYLOAD})
                        entries["Vidi Studio Windows_" + arch + ".msix"] = app
                        path.write_bytes(archive(entries))
                        self.guard("--verify", str(path), ok=config == PAYLOAD)

    def test_mac_application_must_contain_the_matching_sanitized_resource(self):
        path = self.folder / "VidiStudio.zip"
        for config in (None, '{"apiKey":""}', self.source.read_text(), PAYLOAD):
            contents = {"youtube-config.json": PAYLOAD}
            if config is not None:
                contents["VidiStudio.app/Contents/Resources/youtube-config.json"] = config
            path.write_bytes(archive(contents))
            self.guard("--verify", str(path), ok=config == PAYLOAD)

    def test_release_paths_run_checks(self):
        if (ROOT / "VidiStudio.xcodeproj").exists():
            for path, token in [("xcode_bundle_engine.sh", "--prepare"), ("build_and_run.sh", "--verify"), ("package.sh", "--verify")]:
                script = (ROOT / "script" / path).read_text()
                self.assertIn("youtube_release.py", script)
                self.assertIn(token, script)
        else:
            project = (ROOT / "Vidi Studio Windows/Vidi Studio Windows.csproj").read_text()
            self.assertIn("youtube_release.py", project)
            self.assertNotIn('Include="youtube-config.json"', project)
            build = (ROOT / "script/build-windows.ps1").read_text()
            self.assertIn("'msixupload'", build)
            self.assertIn("--verify $artifact.FullName", build)
            self.assertIn("msix_key(package)", (ROOT / "script/verify-windows-package.py").read_text())
            self.assertIn("youtube_release.py') --verify", (ROOT / "script/package-release.ps1").read_text())


class PublishedPackageTests(unittest.TestCase):
    @unittest.skipUnless(os.getenv("VIDISTUDIO_TEST_YOUTUBE_PACKAGES"), "requires built packages and internet access")
    def test_fetch_public_details_from_each_package(self):
        """Live release smoke. Use the packaged key with no user credentials or redirect following."""
        from script.youtube_release import artifact_key, source_key

        video = "aqz-KE-bpKQ"
        expected = source_key()
        for filename in os.environ["VIDISTUDIO_TEST_YOUTUBE_PACKAGES"].split(os.pathsep):
            path = Path(filename)
            with self.subTest(package=path.name):
                key = artifact_key(path)
                self.assertTrue(key == expected, "The packaged key differs from the publisher input.")
                connection = http.client.HTTPSConnection("www.googleapis.com", timeout=25)
                try:
                    connection.request("GET", "/youtube/v3/videos?part=snippet,contentDetails,status,statistics&id=" + video,
                                       headers={"X-Goog-Api-Key": key})
                    response = connection.getresponse()
                    self.assertEqual(response.status, 200, "YouTube metadata request failed.")
                    item, = json.load(response)["items"]
                    self.assertEqual(item["id"], video)
                    self.assertEqual(item["status"]["privacyStatus"], "public")
                    self.assertTrue(item["snippet"]["title"] and item["contentDetails"]["duration"])
                finally:
                    connection.close()
