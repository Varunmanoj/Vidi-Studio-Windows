"""Exercise local OpenAI media boundaries without contacting a provider."""
from copy import deepcopy
import io
import json
from pathlib import Path
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import wave

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import openai_adapter as adapter
import openai_media as media
import vidistudio_engine as engine


class LocalAudioTests(unittest.TestCase):
    def test_late_audio_starts_at_its_video_time_and_silent_tail_is_not_sent(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "offset.mp4"
            engine.run([engine.tool("ffmpeg"), "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                        "color=c=blue:s=160x120:d=12", "-itsoffset", "1", "-f", "lavfi", "-i",
                        "sine=frequency=440:duration=2", "-c:v", "libx264", "-c:a", "aac", source])
            video = media.Video(Path(folder), {"sourceType": "upload", "source": source.name, "duration": 12}, engine)
            client = Mock()
            client.transcribe.return_value = "A tone."
            client.respond.return_value = json.dumps(dict(coverage="aligned", transcript=[
                dict(start=1, end=3, lastUnit=2, additionalSpeech=None, speaker="")]))
            with patch.object(media, "CHUNK", 5):
                rows = media.transcript(video, client, "", "", "auto")
            self.assertEqual([r["text"] for r in rows], ["A tone."])
            client.transcribe.assert_called_once()
            client.respond.assert_called_once()
            raw = client.transcribe.call_args.args[0]
            self.assertEqual(client.respond.call_args.kwargs["audio"], raw)
            with wave.open(io.BytesIO(raw)) as wav:
                self.assertEqual(wav.getnframes(), 5 * media.AUDIO_RATE)
                samples = struct.iter_unpack("<h", wav.readframes(wav.getnframes()))
                first = next(n for n, (value,) in enumerate(samples) if abs(value) > 100)
                self.assertAlmostEqual(first / media.AUDIO_RATE, 1, delta=.05)
            # A video read that starts mid-stream remains relative to the requested interval.
            with wave.open(io.BytesIO(media._audio(engine, source, .5, 2))) as wav:
                samples = struct.iter_unpack("<h", wav.readframes(wav.getnframes()))
                first = next(n for n, (value,) in enumerate(samples) if abs(value) > 100)
                self.assertAlmostEqual(first / media.AUDIO_RATE, .5, delta=.05)

    def test_silence_is_skipped_without_losing_the_next_interval(self):
        def wav(value):
            buffer = io.BytesIO()
            with wave.open(buffer, "wb") as clip:
                clip.setparams((1, 2, media.AUDIO_RATE, 0, "NONE", ""))
                clip.writeframes(struct.pack("<h", value) * (2 * media.AUDIO_RATE))
            return buffer.getvalue()
        video = SimpleNamespace(has_audio=True, core=None, source=None, left=3, right=7)
        client = Mock()
        client.transcribe.return_value = "Hello."
        client.respond.return_value = json.dumps(dict(coverage="aligned", transcript=[
            dict(start=5, end=6, lastUnit=1, additionalSpeech=None, speaker="")]))
        with patch.object(media, "CHUNK", 2), patch.object(media, "_audio", side_effect=[wav(0), wav(1)]):
            rows = media.transcript(video, client, "", "", "auto")
        self.assertEqual(rows[0]["start"], 5)
        client.transcribe.assert_called_once_with(wav(1))

    def test_alignment_preserves_words_and_rejects_lost_repeated_or_overlapping_units(self):
        def align(rows):
            client = Mock()
            client.respond.return_value = json.dumps(dict(coverage="aligned", transcript=rows))
            return media.align(client, "", "", b"audio", "First. Second.", 0, 5, "auto", {"row1"})
        first = dict(id="row1", start=0, end=1, lastUnit=1, additionalSpeech=None, speaker="")
        last = dict(id=None, start=2, end=4, lastUnit=2, additionalSpeech=None, speaker="")
        extra = dict(id=None, start=1, end=2, lastUnit=None, additionalSpeech="More.", speaker="")
        rows = align([first, extra, last])
        self.assertEqual([r["text"] for r in rows], ["First.", "More.", "Second."])
        self.assertTrue(rows[1]["_recoveredSpeech"])
        for invalid in ([first], [first, first], [first, dict(last, start=.5)], [dict(first, id="unknown"), last]):
            with self.subTest(rows=invalid), self.assertRaises(ValueError):
                align(invalid)


class LocalResponsesTests(unittest.TestCase):
    def test_local_media_reads_are_bounded_and_must_inspect_the_project_video(self):
        video = Mock(frames_read=1)
        video.instructions.return_value = "Read the sample."
        video.answer.return_value = dict(type="video_read_call_output", call_id="1", output={})
        cfg = dict(localAIProvider="openai", openAIReasoning="low", openAIDetail="low")
        with patch.object(adapter, "preflight", return_value="test-model"):
            client = adapter.Client(cfg, "audio_descriptions", dict(sourceType="upload"), Mock())
        read = dict(type="video_read_call", call_id="1", execution="client", video_id=adapter.MEDIA_ID)
        done = dict(type="message", role="assistant", content=[dict(type="output_text", text="Result")])
        def run(*items):
            replies = iter(items)
            def send(route, **kwargs):
                self.assertEqual(route, "responses")
                payload = deepcopy(kwargs["json"])
                self.assertFalse(payload["store"])
                if len(payload["input"]) > 1:
                    self.assertEqual(payload["input"][1:], [read, video.answer.return_value])
                return dict(status="completed", output=[next(replies)])
            with patch.object(adapter, "request", side_effect=send):
                return client.respond("Describe", video=video)
        self.assertEqual(run(read, done), "Result")
        video.answer.assert_called_once_with(read)
        for sequence in ((dict(read, video_id="other"),), (read, read), (dict(read, execution="server"),)):
            video.reset_mock()
            with self.subTest(sequence=sequence), self.assertRaises(adapter.OpenAIError):
                run(*sequence)
            self.assertLessEqual(video.answer.call_count, len(sequence) - 1)
        video.frames_read = 0
        with self.assertRaisesRegex(adapter.OpenAIError, "did not inspect"):
            run(done)
