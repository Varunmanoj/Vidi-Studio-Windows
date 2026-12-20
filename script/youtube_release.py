"""Prepare and check publisher YouTube metadata access. Never print credentials."""
import argparse
import json
import os
import re
import sys
import zipfile
from pathlib import Path

RESOURCE = "youtube-config.json"
MAC_RESOURCE = "VidiStudio.app/Contents/Resources/" + RESOURCE


class ConfigurationError(ValueError):
    pass


def read_key(data, *, packaged=False):
    try:
        config = json.loads(data.decode("utf-8-sig"))
    except (UnicodeError, json.JSONDecodeError):
        raise ConfigurationError("Invalid YouTube configuration JSON.") from None
    key = config.get("apiKey") if isinstance(config, dict) else None
    if not isinstance(key, str) or not re.fullmatch(r"AIza[A-Za-z0-9_-]{35}", key.strip()):
        raise ConfigurationError("Missing or malformed publisher YouTube Data API key.")
    if packaged and (set(config) != {"apiKey"} or key != key.strip()):
        raise ConfigurationError("Package must contain only a clean YouTube apiKey.")
    return key.strip()


def source_key(debug=False):
    override = os.environ.get("VIDISTUDIO_YOUTUBE_CONFIG")
    source = Path(override) if override else Path(__file__).resolve().parents[1] / "Config/youtube-release.json"
    if debug and not override and not source.exists():
        return ""
    if not source.is_file():
        raise ConfigurationError("Provide Config/youtube-release.json or set VIDISTUDIO_YOUTUBE_CONFIG to its path.")
    return read_key(source.read_bytes())


def msix_key(package):
    if package.namelist().count(RESOURCE) != 1:
        raise ConfigurationError("Expected one youtube-config.json in the MSIX root.")
    return read_key(package.read(RESOURCE), packaged=True)


def artifact_key(path):
    if path.suffix.lower() == ".json":
        return read_key(path.read_bytes(), packaged=True)
    with zipfile.ZipFile(path) as archive:
        if path.suffix.lower() == ".msix":
            return msix_key(archive)
        if path.suffix.lower() == ".zip" and MAC_RESOURCE in archive.namelist():
            if archive.namelist().count(MAC_RESOURCE) != 1:
                raise ConfigurationError("Duplicate Mac YouTube configuration.")
            return read_key(archive.read(MAC_RESOURCE), packaged=True)
        # Direct ZIPs include runtime dependencies. Inspect the app, never the first dependency.
        apps = [name for name in archive.namelist() if name.lower().endswith(".msix")
                and "/" not in name and "\\" not in name]
        if len(apps) != 1:
            raise ConfigurationError("Expected exactly one top-level app MSIX.")
        with archive.open(apps[0]) as inner, zipfile.ZipFile(inner) as app:
            return msix_key(app)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--prepare", type=Path, help="Write the sanitized app resource")
    action.add_argument("--verify", type=Path, help="Check the app resource, MSIX, Store upload or direct ZIP")
    parser.add_argument("--debug", action="store_true", help="Allow an unconfigured local debug build")
    args = parser.parse_args()
    expected = source_key(debug=args.debug and not args.verify)
    if args.prepare:
        args.prepare.write_text(json.dumps({"apiKey": expected}), encoding="utf-8")
    if args.verify and artifact_key(args.verify) != expected:
        raise ConfigurationError("Packaged YouTube key differs from the publisher configuration.")


if __name__ == "__main__":
    try:
        main()
    except ConfigurationError as error:
        sys.exit("YouTube configuration check failed. " + str(error))
    except (OSError, zipfile.BadZipFile, RuntimeError, EOFError):
        sys.exit("Could not read or write YouTube configuration or package.")
