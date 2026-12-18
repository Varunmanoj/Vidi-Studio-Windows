"""Run the Windows project's actual reader on local folders with no UI or provider requests."""
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from portable_models import APP, stage

if len(sys.argv) < 2:
    raise SystemExit("Pass one or more project folders containing project.json")
with tempfile.TemporaryDirectory(prefix="vidi-project-reader-") as temp:
    directory = Path(temp)
    stage(directory)
    shutil.copyfile(APP / "Services/SharedYouTubeLink.cs", directory / "SharedYouTubeLink.cs")
    for source in ["SegmentFilter.cs", "SegmentRangeFilter.cs", "ProjectVideoInformation.cs"]:
        shutil.copyfile(APP / "Models" / source, directory / source)
    shutil.copyfile(APP.parent / "tests/project_history_reader.cs", directory / "Reader.cs")
    project = directory / "Reader.csproj"
    project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                       '<TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable>'
                       '</PropertyGroup></Project>', encoding="utf-8")
    subprocess.run(["dotnet", "run", "--project", project, "--",
                    *(Path(f).resolve() for f in sys.argv[1:])], check=True)
