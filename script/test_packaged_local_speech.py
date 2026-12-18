"""Exercise a Windows package's engine, speech runtime and installed offline voices."""
import argparse
import array
import json
import os
import subprocess
import tempfile
from pathlib import Path


def check(app, model, *, debug=False):
    # Release shares the app runtime. Debug keeps its self-contained host in speech/.
    runtime = app / "speech" if debug else app
    host = runtime / "VidiStudio.SpeechHost.exe"
    engine = app / "engine-bin/vidistudio-engine.exe"
    ffmpeg = engine.parent / "media/ffmpeg.exe"
    with tempfile.TemporaryDirectory() as directory:
        work = Path(directory)
        config = work / "settings.json"
        environment = os.environ | {
            "VIDISTUDIO_CONFIG": str(config),
            "VIDISTUDIO_SPEECH_HOST": str(host),
            "VIDISTUDIO_PIPER_PATH": str(app / "piper/piper.exe"),
            "VIDISTUDIO_PIPER_VOICES": str(model.parent),
            "DOTNET_MULTILEVEL_LOOKUP": "0",
            "DOTNET_ROOT": str(work / "missing-dotnet"),
            "PATH": os.pathsep.join([os.environ["SystemRoot"] + r"\System32", os.environ["SystemRoot"]]),
        }
        for mode in ("windows-core", "sapi5", "piper"):
            settings = {"ttsMode": mode}
            if mode == "piper":
                settings["piperVoice"] = model.stem
            else:
                trace = work / (mode + "-host.txt")
                result = subprocess.run([host], input=json.dumps({"engine": mode, "command": "voices"}),
                                        text=True, encoding="utf-8", capture_output=True, check=True, timeout=60,
                                        env=environment | {"COREHOST_TRACE": "1", "COREHOST_TRACEFILE": str(trace)})
                lines = trace.read_text(encoding="utf-8-sig", errors="replace").lower()
                if str(runtime / "coreclr.dll").lower() not in lines:
                    raise RuntimeError(f"{mode} host trace did not resolve CoreCLR from the bundled runtime")
                voices = json.loads(result.stdout)
                if not voices:
                    raise RuntimeError(f"No installed {mode} voice available for offline validation")
                voice = next((item for item in voices if item["IsDefault"]), voices[0])
                settings["systemVoice"] = voice["Id"]
            config.write_text(json.dumps(settings), encoding="utf-8")
            for command in ("preview-tts", "synthesize-speech"):
                output = work / (mode + "-" + command + ".wav")
                result = subprocess.run([engine, command, "--output", output, "--text", "This is a local narration test."],
                                        cwd=work, env=environment, capture_output=True, timeout=120)
                if result.returncode:
                    raise RuntimeError(f"{mode} {command}: {(result.stdout + result.stderr).decode('utf-8', 'replace')}")
                audio = subprocess.run([ffmpeg, "-v", "error", "-i", output, "-ac", "1", "-ar", "16000",
                                        "-f", "s16le", "pipe:1"], env=environment, capture_output=True, check=True).stdout
                samples = array.array("h", audio)
                if len(samples) < 3200 or max(map(abs, samples)) < 128:
                    raise RuntimeError(f"{mode} {command} produced silent or too-short output")
                print(f"PASS {mode} {command}: {len(samples) / 16000:.2f} seconds", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path, help="Root of the installed or unpacked Windows package")
    parser.add_argument("model", type=Path, help="Already downloaded Piper .onnx with adjacent .onnx.json")
    parser.add_argument("--debug", action="store_true", help="Check the self-contained Debug speech host")
    args = parser.parse_args()
    check(args.app.resolve(), args.model.resolve(), debug=args.debug)
