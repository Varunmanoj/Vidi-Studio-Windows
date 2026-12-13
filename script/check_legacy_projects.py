"""Exercise projects written by tagged desktop engines. No provider calls or credentials.

Run with the Python dependencies and FFmpeg available. Use --engine to run the
current packaged binary, --tags for a subset, --output to keep the small projects
for a follow-up on another OS. History is read only from local Git tags.
"""
from __future__ import annotations

import argparse
import copy
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def run(command, env, *, cwd=ROOT):
    job = subprocess.run(command, cwd=cwd, env=env, capture_output=True, timeout=120)
    if job.returncode:
        raise RuntimeError(job.stderr.decode(errors="replace")[-800:] or job.stdout.decode(errors="replace")[-450:])
    return job.stdout


def check(project, engine, env):
    manifest = project / "project.json"
    load = lambda: json.loads(manifest.read_bytes())
    before = load()
    run([*engine, "rename-project", "--project", project, "--name", project.parent.name + " upgraded"], env)
    saved = load()
    assert (project / saved["source"]).is_file()
    for key in ["id", "transcript", "summary", "cues", "selectedLanguage", "activeResultIDs", "exports"]:
        assert saved.get(key) == before.get(key), (key, "changed during upgrade")
    for old, new in zip(before["languageResults"], saved["languageResults"], strict=True):
        for key in ["id", "version", "payload", "sourceResultIDs", "state", "origin", "language"]:
            assert old.get(key) == new.get(key), (key, "version changed")
        for channel, info in old.get("aiProcessing", {}).items():
            assert all(new["aiProcessing"][channel][k] == v for k, v in info.items()), "stored label lost"
    run([*engine, "rename-project", "--project", project, "--name", project.parent.name + " reopened"], env)
    assert load()["languageResults"] == saved["languageResults"], "unstable upgraded data"
    run([*engine, "export-subtitles", "--project", project, "--content", "transcript", "--format", "txt"], env)
    exported = load()["exports"][-1]
    assert "Blue" in (project / exported).read_text(encoding="utf-8"), "missing exported caption"
    edited = copy.deepcopy(saved["transcript"])
    edited[0]["text"] += " Edited."
    entry = project.parent / "edit.json"
    entry.write_text(json.dumps(dict(transcript=edited, cues=saved["cues"])), encoding="utf-8")
    run([*engine, "save-segments", "--project", project, "--input", entry], env)
    assert load()["transcript"][0]["text"] == edited[0]["text"]
    run([*engine, "undo-transcript", "--project", project], env)
    assert load()["transcript"][0]["text"] == before["transcript"][0]["text"]
    run([*engine, "redo-transcript", "--project", project], env)
    assert load()["transcript"][0]["text"] == edited[0]["text"]


def create(tag, folder, source, scratch, env):
    archive = scratch / "old.tar"
    run(["git", "archive", "--format=tar", "-o", archive, tag, "engine"], env)
    with tarfile.open(archive) as data:
        data.extractall(scratch, filter="data")
    binary = [sys.executable, scratch / "engine/vidistudio_engine.py"]
    folder.mkdir(parents=True)
    run([*binary, "import-video", "--video", source, "--library", folder], env)
    project = next(folder.glob("*/project.json")).parent
    entry = scratch / "data.json"
    rows = dict(transcript=[dict(id="old-line", start=0.1, end=1.2, text="Blue screen.", origin="manual")],
                cues=[dict(id="old-description", start=1.6, end=3.7, text="Blue fills the frame.", origin="manual")])
    entry.write_text(json.dumps(rows), encoding="utf-8")
    run([*binary, "save-segments", "--project", project, "--input", entry], env)
    entry.write_text(json.dumps({"summary": "The screen is blue."}), encoding="utf-8")
    run([*binary, "save-summary", "--project", project, "--input", entry], env)
    return project


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tags", nargs="+")
    parser.add_argument("--engine", type=Path)
    parser.add_argument("--output", type=Path, help="New directory for projects created by the earlier versions")
    parser.add_argument("--replay", type=Path, help="Read earlier projects created by this script and test copies")
    args = parser.parse_args()
    engine = [args.engine.resolve()] if args.engine else [sys.executable, ROOT / "engine/vidistudio_engine.py"]
    with tempfile.TemporaryDirectory(prefix="vidi-compat-") as folder:
        temp = Path(folder)
        config = temp / "settings.json"
        config.write_text("{}", encoding="utf-8")
        env = {k: v for k, v in os.environ.items() if not k.upper().endswith(("KEY", "TOKEN", "SECRET"))
               and not k.startswith("VIDISTUDIO_")}
        env.update(VIDISTUDIO_CONFIG=str(config), PYTHONDONTWRITEBYTECODE="1", PYTHONUTF8="1")
        import shutil
        if args.replay:
            tests = args.replay.resolve()
            tags = args.tags or sorted(p.name for p in tests.glob("v1.0.*") if p.is_dir())
        else:
            tests = args.output.resolve() if args.output else temp / "earlier"
            tests.mkdir(parents=True)
            tags = args.tags or run(["git", "tag", "-l", "v1.0.*"], env).decode().splitlines()
            source = temp / "screen.mp4"
            run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=blue:size=320x180:rate=24",
                 "-f", "lavfi", "-i", "anullsrc=sample_rate=24000", "-t", "4", "-c:v", "libx264",
                 "-c:a", "aac", source], env)
        if not tags:
            raise SystemExit("No tagged release projects to test")
        for tag in tags:
            if not re.fullmatch(r"v1\.0\.\d+", tag):
                raise ValueError("Unexpected release tag")
            if not args.replay:
                with tempfile.TemporaryDirectory(dir=temp) as work:
                    create(tag, tests / tag, source, Path(work), env)
            prior = next((tests / tag).glob("*/project.json")).parent
            if prior.is_symlink() or prior.parent.is_symlink():
                raise ValueError("Expected a project folder generated by this script")
            original = (prior / "project.json").read_bytes()
            project = temp / "upgraded" / tag / prior.name
            shutil.copytree(prior, project)
            check(project, engine, env)
            assert (prior / "project.json").read_bytes() == original
            print("PASS", tag, "reopen, preserve, export, edit, undo, redo", flush=True)


if __name__ == "__main__":
    main()
