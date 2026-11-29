"""Publish portable archives from the repository root."""

import argparse
import hashlib
from pathlib import Path
import shutil
import stat
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
TARGETS = ("win-x64", "linux-x64", "linux-arm64")
WORKER = ROOT / "src" / "SteamAutoReplyBot" / "SteamAutoReplyBot.csproj"
DESKTOP = ROOT / "src" / "SteamAutoReplyBot.Desktop" / "SteamAutoReplyBot.Desktop.csproj"


def publish(dotnet, project, runtime, output):
    subprocess.run(
        [dotnet, "publish", str(project), "-c", "Release", "-r", runtime,
         "--self-contained", "-o", str(output), "-p:RestorePackagesWithLockFile=false",
         "-p:NuGetLockFilePath=" + str(output.parent / ("publish-" + project.stem + ".lock.json"))],
        check=True, cwd=ROOT,
    )


def package(dotnet, runtime, version, destination):
    name = f"Steam-Auto-Reply-Bot-{version}-{runtime}"
    archive = destination / f"{name}.zip"
    with tempfile.TemporaryDirectory(prefix="steam-reply-publish-") as temporary:
        stage = Path(temporary) / "release"
        if runtime == "win-x64":
            publish(dotnet, DESKTOP, runtime, stage)
            publish(dotnet, WORKER, runtime, stage / "worker")
        else:
            publish(dotnet, WORKER, runtime, stage)

        for filename in ("README.md", "CHANGELOG.md", "LICENSE", "NOTICE"):
            shutil.copyfile(ROOT / filename, stage / filename)
        (stage / "docs").mkdir()
        shutil.copyfile(ROOT / "docs" / "TUTORIAL.md", stage / "docs" / "TUTORIAL.md")
        shutil.copytree(ROOT / "docs" / "screenshots", stage / "docs" / "screenshots")
        shutil.copytree(ROOT / "docs" / "licenses", stage / "licenses")
        sdk_root = Path(dotnet).resolve().parent
        for filename in ("LICENSE.txt", "ThirdPartyNotices.txt"):
            notice = sdk_root / filename
            if notice.is_file():
                shutil.copyfile(notice, stage / "licenses" / ("dotnet-" + filename))

        pending = destination / (archive.name + ".tmp")
        try:
            with zipfile.ZipFile(pending, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as output:
                for path in sorted(stage.rglob("*")):
                    if not path.is_file() or path.suffix == ".pdb":
                        continue
                    entry = zipfile.ZipInfo.from_file(path, path.relative_to(stage).as_posix())
                    if runtime.startswith("linux"):
                        entry.create_system = 3
                        mode = 0o755 if path.relative_to(stage).as_posix() == "SteamAutoReplyBot" else 0o644
                        entry.external_attr = (stat.S_IFREG | mode) << 16
                    output.writestr(entry, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
            pending.replace(archive)
        finally:
            pending.unlink(missing_ok=True)

    with archive.open("rb") as file:
        digest = hashlib.file_digest(file, "sha256").hexdigest()
    archive.with_name(archive.name + ".sha256").write_text(f"{digest}  {archive.name}\n", encoding="utf-8")
    print(f"Packaged {archive}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--runtime", action="append", choices=TARGETS)
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    destination = ROOT / "artifacts" / "releases"
    destination.mkdir(parents=True, exist_ok=True)
    dotnet = shutil.which(args.dotnet)
    if dotnet is None:
        parser.error("Install the .NET 10 SDK or supply its executable with --dotnet.")
    for runtime in args.runtime or TARGETS:
        package(dotnet, runtime, version, destination)


if __name__ == "__main__":
    main()
