import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

from test_engine import engine

import openai_voice


@unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "Requires FFmpeg and FFprobe")
class OpenAIVoiceFitTests(unittest.TestCase):
    def test_fit_verified_audio_within_the_segment_without_truncating(self):
        with tempfile.TemporaryDirectory() as folder:
            raw = Path(folder) / "narration.wav"
            subprocess.run(
                [engine.tool("ffmpeg"), "-v", "error", "-f", "lavfi", "-i",
                 "sine=frequency=480:sample_rate=24000:duration=1.38", raw],
                check=True,
            )
            original = raw.read_bytes()
            for label, limit in (("preview", None), ("fits", 1.12), ("too-short", 0.6)):
                with self.subTest(label=label):
                    output = Path(folder) / f"{label}.mp3"
                    openai_voice.encode_narration(raw, output, engine, limit)
                    duration = float(engine.probe(output)["format"]["duration"])
                    if label == "fits":
                        self.assertLessEqual(duration, limit)
                        self.assertGreater(duration, 1.38 / openai_voice.MAX_NARRATION_TEMPO)
                    else:
                        self.assertAlmostEqual(duration, 1.38, delta=0.075)
                    self.assertEqual(raw.read_bytes(), original)
