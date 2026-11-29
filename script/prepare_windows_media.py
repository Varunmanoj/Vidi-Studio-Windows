"""Stage the pinned shared FFmpeg build at build time, including its private DLLs."""
import argparse
import hashlib
import xml.etree.ElementTree as ET
import shutil
import tempfile
import urllib.request
import zipfile
from pathlib import Path


MANIFEST = ET.parse(Path(__file__).with_name("windows-ffmpeg.props"))
FILES = {item.attrib["Include"].rsplit("\\", 1)[-1]: item.attrib["Sha256"]
         for item in MANIFEST.findall(".//VidiFFmpegFile")}


def matches(path, digest):
    if not path.is_file():
        return False
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest() == digest


def stage(destination, source=None):
    destination.mkdir(parents=True, exist_ok=True)
    files = FILES
    unexpected = {item.name for item in destination.iterdir()} - files.keys()
    if unexpected:
        raise ValueError(f"Unexpected files in generated FFmpeg directory {destination}: {sorted(unexpected)}")
    if source is None and all(matches(destination / name, digest) for name, digest in files.items()):
        return
    with tempfile.TemporaryDirectory(dir=destination.parent) as scratch:
        work = Path(scratch)
        if source is None:
            source = work / "ffmpeg.zip"
            with urllib.request.urlopen(MANIFEST.findtext(".//FFmpegArchiveUrl"), timeout=120) as response, source.open("wb") as archive:
                shutil.copyfileobj(response, archive)
        if source.is_dir():
            for name in files:
                shutil.copyfile(source / name, work / name)
        else:
            if not matches(source, MANIFEST.findtext(".//FFmpegArchiveSHA256")):
                raise ValueError(f"FFmpeg archive checksum mismatch: {source}")
            with zipfile.ZipFile(source) as archive:
                for name in files:
                    with archive.open(f"{MANIFEST.findtext('.//FFmpegArchiveDirectory')}/{name}") as member, (work / name).open("wb") as target:
                        shutil.copyfileobj(member, target)
        for name, digest in files.items():
            if not matches(work / name, digest):
                raise ValueError(f"FFmpeg binary checksum mismatch: {name}")
        for name, digest in files.items():
            if not matches(destination / name, digest):
                (work / name).replace(destination / name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, help="Verified release ZIP or its extracted bin directory")
    options = parser.parse_args()
    stage(Path(__file__).resolve().parents[1] / "runtime/ffmpeg", options.source)
