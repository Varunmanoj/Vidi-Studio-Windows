"""Inspect an unsigned or signed MSIX without installing it."""
import argparse
import hashlib
import json
import struct
import re
import urllib.parse
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

from prepare_windows_media import FILES as FFMPEG_FILES
from youtube_release import ConfigurationError, msix_key

parser = argparse.ArgumentParser()
parser.add_argument("package")
parser.add_argument("--platform", choices=["arm64", "x64"], required=True)
parser.add_argument("--release", action="store_true", help="Require a self-contained frozen engine and bundled media tools")
parser.add_argument("--speech-publish", type=Path, help="Compare packaged files with the self-contained speech publish output")
args = parser.parse_args()
with zipfile.ZipFile(args.package) as package:
    if args.release:
        try:
            msix_key(package)
        except ConfigurationError as error:
            raise SystemExit(str(error)) from None
    names = {urllib.parse.unquote(name).replace("\\", "/"): name for name in package.namelist()}
    def read(name):
        if name not in names:
            raise SystemExit("Missing packaged file: " + name)
        return package.read(names[name])
    manifest = ET.fromstring(read("AppxManifest.xml"))
    ns = {"p": "http://schemas.microsoft.com/appx/manifest/foundation/windows10"}
    identity = manifest.find("p:Identity", ns)
    assert identity.attrib["ProcessorArchitecture"] == args.platform, "Wrong MSIX architecture"
    families = manifest.findall("p:Dependencies/p:TargetDeviceFamily", ns)
    minimum = {"arm64": "10.0.22000.0", "x64": "10.0.17763.0"}[args.platform]
    assert len(families) == 1 and families[0].attrib["Name"] == "Windows.Desktop", "Expected only the Desktop OS contract"
    assert families[0].attrib["MinVersion"] == minimum, "Wrong minimum Windows version for this CPU"
    dependency_root = Path(args.package).parent / 'Dependencies'
    for dependency in dependency_root.rglob('*') if dependency_root.exists() else []:
        if dependency.suffix.lower() not in ('.msix', '.appx'):
            continue
        with zipfile.ZipFile(dependency) as runtime:
            runtime_manifest = ET.fromstring(runtime.read('AppxManifest.xml'))
        for family in runtime_manifest.findall('p:Dependencies/p:TargetDeviceFamily', ns):
            required = tuple(map(int, family.attrib['MinVersion'].split('.')))
            assert required <= tuple(map(int, minimum.split('.'))), f'{dependency.name} exceeds the advertised Windows minimum'
    app = manifest.find("p:Applications/p:Application", ns)
    expected = {"arm64": 0xaa64, "x64": 0x8664}[args.platform]
    def machine(name):
        data = read(name)
        assert data[:2] == b"MZ", name + " is not a PE executable"
        offset = struct.unpack_from("<I", data, 0x3c)[0]
        assert data[offset:offset+4] == b"PE\0\0", "Invalid PE header"
        return struct.unpack_from("<H", data, offset+4)[0]
    assert machine(app.attrib["Executable"]) == expected, "Wrong UI architecture"
    speech = "VidiStudio.SpeechHost" if "VidiStudio.SpeechHost.exe" in names else "speech/VidiStudio.SpeechHost"
    assert machine(speech + ".exe") == expected, "Wrong speech helper architecture"
    assert machine("VidiStudio.ShellExtension.dll") == expected, "Wrong shell extension architecture"
    for file in ["Assets/sarvam-voices.json", "engine/sarvam_tts.py", "engine/sarvam-voices.json", speech + ".runtimeconfig.json", "engine/vidistudio_engine.py", "engine/windows_speech.py", "engine/mov_accessibility.py", "engine/youtube_playback.py", "engine/process_control.py", "engine/ai-defaults.json", "Assets/youtube.html", "Assets/piper-voices.json", "Assets/Sounds/descend.wav", "Assets/Sounds/Boink3.wav", "Assets/Sounds/ascend.wav", "Assets/Sounds/Buzzer1.wav", "piper/piper.exe", "piper/onnxruntime.dll", "piper/espeak-ng-data/en_dict"]:
        read(file)
    read("engine/youtube_audio.py")
    read("Assets/FFmpeg-GPLv3.txt")
    read("engine-bin/licenses/THIRD-PARTY-LICENSES.txt")
    read("engine-bin/licenses/Piper-MIT.txt")
    modern_ns = {
        "com": "http://schemas.microsoft.com/appx/manifest/com/windows10",
        "desktop4": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/4",
        "desktop5": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5",
    }
    com_class = manifest.find(".//com:Extension[@Category='windows.comServer']//com:Class", modern_ns)
    assert com_class is not None, "Modern context menu COM server is not registered"
    assert com_class.attrib.get("Path") == "VidiStudio.ShellExtension.dll", "Wrong context menu DLL path"
    context_verb = manifest.find(".//desktop4:Extension[@Category='windows.fileExplorerContextMenus']//desktop5:Verb", modern_ns)
    assert context_verb is not None, "Modern File Explorer context menu is not registered"
    assert context_verb.attrib.get("Clsid") == com_class.attrib.get("Id"), "Context menu CLSID mismatch"
    # Piper is published only as a Windows x64 build, so it runs natively on x64 and through
    # Windows 11 ARM64 x64 emulation.
    assert machine("piper/piper.exe") == 0x8664, "The bundled Piper engine must be the Windows x64 build"
    if args.release:
        assert speech == "VidiStudio.SpeechHost" and not any(n.startswith("speech/") for n in names), "Duplicate or misplaced speech runtime"
        for dll in ("hostfxr.dll", "hostpolicy.dll", "coreclr.dll"):
            assert [n for n in names if n.rsplit("/", 1)[-1].lower() == dll] == [dll], f"Expected one packaged {dll}"
            assert machine(dll) == expected, f"Wrong runtime architecture for {dll}"
        app_name = Path(app.attrib["Executable"]).stem
        def frameworks(program):
            return json.loads(read(program + ".runtimeconfig.json"))["runtimeOptions"]["includedFrameworks"]
        assert frameworks(speech) == frameworks(app_name), "Mismatch between app and speech runtime versions"
        deps = json.loads(read(speech + ".deps.json"))
        target = deps["targets"][deps["runtimeTarget"]["name"]]
        for library in target.values():
            for group in ("runtime", "native"):
                for filename in library.get(group, {}):
                    assert filename in names, f"Missing speech dependency {filename}"
        if args.speech_publish:
            assert (args.speech_publish / (speech + ".exe")).is_file(), "Missing speech publish output"
            for source in args.speech_publish.rglob("*"):
                if source.is_file() and source.suffix.lower() != ".pdb":
                    name = source.relative_to(args.speech_publish).as_posix()
                    with source.open("rb") as original:
                        assert hashlib.sha256(read(name)).digest() == hashlib.file_digest(original, "sha256").digest(), f"Speech publish differs at {name}"
        read("engine-bin/vidistudio-engine.exe")
        for filename, digest in FFMPEG_FILES.items():
            assert hashlib.sha256(read("engine-bin/media/" + filename)).hexdigest() == digest, f"Missing or mismatched shared FFmpeg component {filename}"
    if "engine-bin/vidistudio-engine.exe" in names:
        engine_machine = machine("engine-bin/vidistudio-engine.exe")
        assert engine_machine in (expected, 0x8664), "Engine is incompatible with target"
        read("engine-bin/_internal/ai-defaults.json")
        read("engine-bin/_internal/sarvam-voices.json")
        assert any(name.startswith("engine-bin/_internal/sarvamai-") and name.endswith(".dist-info/METADATA") for name in names), "Missing Sarvam SDK metadata"
        assert machine("engine-bin/media/deno.exe") in (expected, 0x8664), "YouTube JavaScript runtime is incompatible with the target"
        assert any(name.startswith("engine-bin/_internal/yt_dlp_ejs/") and name.endswith(".js") for name in names), "Missing bundled YouTube JavaScript components"
        assert any(name.startswith("engine-bin/") and re.search(r"/python3\d+\.dll$", name) for name in names), "Missing bundled Python runtime"
        print("Bundled engine PE machine:", hex(engine_machine))
    print("PASS:", args.platform, "MSIX manifest, executable architectures, speech host, engine, and player assets")
