"""Build the Linux x64 preview on Linux or Windows with Python 3.11+ and the repository SDKs."""
import argparse
import hashlib
import json
import subprocess
import tarfile
import tempfile
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
DEDICATED = ROOT / "AssettoServer.RaceControl.Dedicated"
VERSION = ElementTree.parse(ROOT / "Release/Release.props").findtext(".//RaceControlReleaseVersion")
NAME = f"RaceControl-Dedicated-{VERSION}-preview-linux-x64"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def files(directory):
    for path in sorted(directory.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"Unexpected symlink: {path}")
        if path.is_file():
            yield path.relative_to(directory).as_posix(), path


def publish(project, directory, executable):
    subprocess.run(["dotnet", "publish", str(project), "-c", "Release", "-r", "linux-x64",
                    "--self-contained", "true", "-p:PublishSingleFile=false", "-p:ExternalFpsAssets=true",
                    "-p:DebugType=None", "-p:DebugSymbols=false", "-o", str(directory)], cwd=ROOT, check=True)
    with (directory / executable).open("rb") as stream:
        header = stream.read(20)
        if header[:5] != b"\x7fELF\x02" or header[18:20] != b"\x3e\x00":
            raise ValueError(f"Expected Linux x64 executable: {executable}")
    for name, path in files(directory):
        if name not in (executable, "createdump", "steam_appid.txt", "wwwroot/README.txt") and path.suffix not in (".dll", ".so", ".json"):
            raise ValueError(f"Unexpected publish output: {name}")


def package(stage, output):
    publish(DEDICATED, stage / "host", "RaceControl.Dedicated")
    server = stage / "server"
    publish(ROOT / "AssettoServer", server, "AssettoServer")
    # Release builds also validate the actual binary with --capabilities-json at staging time.
    manifest = dict(product="preseznik/ACServerBots", version=VERSION, controlProtocol=1,
                    racePhysics=1, learnedRacecraft=1, modes=["Racing"])
    (server / "race-control-server.json").write_text(json.dumps(manifest), encoding="utf-8")
    hashes = {name: digest(path) for name, path in files(server)}
    (server / "payload-sha256.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")
    for path in [ROOT / "LICENSE", ROOT / "THIRD_PARTY_NOTICES.md", DEDICATED / "README.md",
                 DEDICATED / "Linux/install.sh", DEDICATED / "Linux/race-control.service",
                 DEDICATED / "Linux/update.py", DEDICATED / "Linux/race-control-update.timer",
                 DEDICATED / "Linux/race-control-update.service"]:
        (stage / path.name).write_bytes(path.read_bytes().replace(b"\r\n", b"\n"))
    with (stage / "SHA256SUMS").open("w", encoding="utf-8", newline="\n") as checks:
        for name, path in files(stage):
            if name != "SHA256SUMS":
                checks.write(f"{digest(path)}  {name}\n")

    dest = output / (NAME + ".tar.gz")
    archive = stage.parent / dest.name
    with tarfile.open(archive, "w:gz", compresslevel=5) as tar:
        for name, path in files(stage):
            info = tar.gettarinfo(str(path), NAME + "/" + name)
            info.uid = info.gid = 0
            info.uname = info.gname = "root"
            info.mode = 0o755 if name in ("host/RaceControl.Dedicated", "server/AssettoServer",
                                         "install.sh") or name.endswith("/createdump") else 0o644
            with path.open("rb") as stream:
                tar.addfile(info, stream)
    checksum = digest(archive)
    archive.replace(dest)
    dest.with_suffix(".gz.sha256").write_text(f"{checksum}  {dest.name}\n", encoding="ascii", newline="\n")
    print(dest, dest.stat().st_size, checksum)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    target = parser.parse_args().output.resolve()
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target) as temp:
        package(Path(temp) / NAME, target)
