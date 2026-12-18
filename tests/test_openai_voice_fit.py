import math
import shutil
import struct
import subprocess
import tempfile
import unittest
from pathlib import Path

from unittest.mock import patch

if __package__:
    from .test_engine import engine
else:
    from test_engine import engine

import openai_voice
import provider_policy


class OpenAIVoiceTuningTests(unittest.TestCase):
    def test_only_segment_too_long_uses_shared_report_and_preserves_the_previous_clip(self):
        # A timing miss is reviewable even when no other segments succeeded.
        for mode in ("gemini", "openai"):
            with self.subTest(mode=mode), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                saved = root / "original.mp3"
                saved.write_bytes(b"previous recording")
                cue = dict(id="first", start=1, end=2, text="The gate opens.", audio=saved.name)
                project = dict(duration=4, transcript=[], cues=[cue])
                cfg = dict(ttsMode=mode, openAIVoice="marin", openAISpeechModel="gpt-realtime-2.1-mini")
                with (patch.object(engine, "config", return_value=cfg),
                      patch.object(engine.openai_adapter, "preflight"),
                      patch.object(engine.openai_voice, "synthesize") as speak,
                      patch.object(engine, "gemini_speech") as gemini,
                      patch.object(engine, "probe", return_value={"format": {"duration": 1.8}}),
                      patch.object(engine, "save"), patch.object(engine, "emit") as emit):
                    engine.synthesize(root, project, segment=cue["id"])
                self.assertEqual((speak if mode == "openai" else gemini).call_args.args[1], cue["text"])
                report = emit.call_args.kwargs
                self.assertEqual(report["narrationGenerated"], 0)
                self.assertEqual(report["narrationFailures"][0]["reason"], engine.narration_fit_error_message(1, 1.8, 1))
                self.assertEqual(project["cues"][0]["audio"], saved.name)
                self.assertEqual(saved.read_bytes(), b"previous recording")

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
