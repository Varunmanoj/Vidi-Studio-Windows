import base64
import json
import math
import shutil
import struct
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from test_engine import engine

import openai_voice
import provider_policy


class OpenAIVoiceDescriptionTests(unittest.TestCase):
    def test_only_the_leading_label_is_removed(self):
        for original, expected in (
            ("Text: Welcome.", "Welcome."),
            ("  TEXT:\nनमस्ते।", "नमस्ते।"),
            ("Text: Text: On the door", "Text: On the door"),
            ("She highlights Text: part one.", "She highlights Text: part one."),
            ("Text:", "Text:"),
            ("Text: …", "Text: …"),
            ("Text boxes light up.", "Text boxes light up."),
        ):
            with self.subTest(original=original):
                self.assertEqual(openai_voice.description_narration_text(original), expected)


class OpenAIVoiceTuningTests(unittest.TestCase):
    def test_source_specific_tuning_and_legacy_signatures(self):
        base = {"ttsMode": "openai", "openAIVoice": "marin", "openAISpeechModel": "gpt-realtime-2.1-mini"}
        legacy = "openai|marin|gpt-realtime-2.1-mini"
        self.assertEqual(engine.narration_signature(base), legacy)
        local = base | {"openAISpeechRate": 120, "openAISpeechPitch": 110, "openAISpeechVolume": 50}
        self.assertEqual(engine.narration_signature(local), legacy + "|120|110|50")
        youtube = {"sourceType": "youtube"}
        for overrides in ({"ttsMode": "openai"}, {"ttsMode": "openai", "openAISpeechRate": 80}):
            cfg = provider_policy.speech_settings(local | {"youtubeNarration": overrides}, youtube)
            self.assertEqual(provider_policy.openai_tuning(cfg), (overrides.get("openAISpeechRate", 100), 100, 100))
        invalid = {"openAISpeechRate": 160, "openAISpeechPitch": "110", "openAISpeechVolume": True}
        self.assertEqual(provider_policy.openai_tuning(invalid), (100, 100, 100))
        self.assertEqual(engine.narration_signature(base | invalid), legacy)


@unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "Requires FFmpeg and FFprobe")
class OpenAIVoiceFitTests(unittest.TestCase):
    def test_existing_description_is_spoken_without_label_and_saved_as_current(self):
        cfg = {"ttsMode": "openai", "openAIVoice": "marin", "openAISpeechModel": "gpt-realtime-2.1-mini"}
        original = "Text: Welcome to the course."
        cases = (
            (provider_policy.GEMINI, "Welcome to the course.", True),
            (provider_policy.OPENAI, "Welcome to the course.", True),
            (provider_policy.OPENAI, "Welcome to class.", False),
        )
        for analysis_provider, transcript, should_succeed in cases:
            with self.subTest(analysis_provider=analysis_provider, transcript=transcript), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                cue = dict(id="1", text=original, start=0, end=2)
                project = dict(id="local", sourceType="upload", videoAnalysisProvider=analysis_provider,
                               duration=3, transcript=[], cues=[cue])
                with (
                    patch.object(engine, "config", return_value=cfg),
                    patch.object(engine, "emit"),
                    patch.object(openai_voice.openai_adapter, "key", return_value="test-key"),
                    patch.object(openai_voice.openai_adapter, "preflight", return_value=cfg["openAISpeechModel"]),
                    patch.object(openai_voice, "connect") as connect,
                ):
                    connection = connect.return_value.__enter__.return_value
                    connection.recv.side_effect = [
                        json.dumps({"type": "session.updated"}),
                        json.dumps({"type": "response.output_audio.delta",
                                    "delta": base64.b64encode(b"\x00\x10" * 12000).decode("ascii")}),
                        json.dumps({"type": "response.output_audio_transcript.done", "transcript": transcript}),
                        json.dumps({"type": "response.done", "response": {"status": "completed"}}),
                    ]
                    if should_succeed:
                        engine.synthesize(root, project, changed=True)
                    else:
                        with self.assertRaisesRegex(ValueError, "OpenAI read different words"):
                            engine.synthesize(root, project, changed=True)
                    response = json.loads(connection.send.call_args_list[1].args[0])
                self.assertEqual(response["response"]["input"][0]["content"][0]["text"], "Welcome to the course.")
                saved = json.loads((root / "project.json").read_text(encoding="utf-8"))["cues"][0]
                self.assertEqual(saved["text"], original)
                if should_succeed:
                    self.assertEqual(saved["audioText"], original)
                    self.assertTrue(engine.narration_audio_is_usable(root, saved))
                else:
                    self.assertNotIn("audio", saved)
                    self.assertIn("OpenAI read different words", saved["audioError"])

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

    def test_pitch_and_volume_keep_duration_and_compose_with_fit(self):
        def pcm(path):
            decoded = subprocess.check_output(
                [engine.tool("ffmpeg"), "-v", "error", "-i", path,
                 "-f", "s16le", "-ar", "24000", "-ac", "1", "-"])
            return [sample for (sample,) in struct.iter_unpack("<h", decoded)][2400:-2400]

        def tone_stats(path):
            samples = pcm(path)
            crossings = sum(a < 0 <= b for a, b in zip(samples, samples[1:]))
            return crossings * 24000 / len(samples), math.sqrt(sum(x*x for x in samples) / len(samples))

        with tempfile.TemporaryDirectory() as folder:
            raw, tuned, fitted = (Path(folder) / name for name in ("source.wav", "preview.wav", "segment.mp3"))
            subprocess.run([engine.tool("ffmpeg"), "-v", "error", "-f", "lavfi", "-i",
                            "sine=frequency=480:sample_rate=24000:duration=1.38", raw], check=True)
            original_pitch, original_rms = tone_stats(raw)
            openai_voice.encode_narration(raw, tuned, engine, pitch=1.10, volume=0.50)
            self.assertAlmostEqual(float(engine.probe(tuned)["format"]["duration"]), 1.38, delta=0.06)
            openai_voice.encode_narration(raw, fitted, engine, 1.12, pitch=1.10, volume=0.50)
            self.assertLessEqual(float(engine.probe(fitted)["format"]["duration"]), 1.12)
            for path in (tuned, fitted):
                pitch, rms = tone_stats(path)
                self.assertAlmostEqual(pitch, original_pitch * 1.10, delta=6)
                self.assertAlmostEqual(rms, original_rms * 0.50, delta=150)
