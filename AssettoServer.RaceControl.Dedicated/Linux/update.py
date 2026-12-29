#!/usr/bin/python3 -I
"""Opt-in updater for a managed Race Control systemd installation."""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import time
import urllib.request

BASE = Path("/opt/race-control")
STATE = Path("/var/lib/race-control/runtime")
UNIT = "race-control.service"
REPO = "preseznik/ACServerBots"
LIVE = STATE / "Instances/Current/race-control-live/state.json"


def system(*args):
    return subprocess.check_output(["systemctl", *args, UNIT], text=True, timeout=120).strip()


def version(build):
    return json.loads((build / "server/race-control-server.json").read_text())["version"]


def latest():
    with urllib.request.urlopen(f"https://api.github.com/repos/{REPO}/releases/latest", timeout=30) as response:
        release = json.load(response)
    tag = release["tag_name"]
    if release["draft"] or release["prerelease"] or not re.fullmatch(r"race-control-v[0-9]+\.[0-9]+\.[0-9]+", tag):
        raise ValueError("Expected a stable Race Control release")
    v = tag.removeprefix("race-control-v")
    name = f"RaceControl-Dedicated-{v}-preview-linux-x64.tar.gz"
    asset, = [a for a in release["assets"] if a["name"] == name]
    url = f"https://github.com/{REPO}/releases/download/{tag}/{name}"
    if asset["browser_download_url"] != url or not re.fullmatch("sha256:[a-f0-9]{64}", asset["digest"]):
        raise ValueError("Unexpected Linux release metadata")
    return v, url, asset["digest"][7:]


def download(folder, v, url, digest):
    archive = folder / "package.tar.gz"
    with urllib.request.urlopen(url, timeout=120) as response, archive.open("xb") as output:
        shutil.copyfileobj(response, output)
    with archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
            raise ValueError("Release digest mismatch")
    root = f"RaceControl-Dedicated-{v}-preview-linux-x64"
    with tarfile.open(archive, "r:gz") as tar:
        for member in tar:
            parts = Path(member.name).parts
            if not member.isfile() or not parts or parts[0] != root or ".." in parts:
                raise ValueError("Invalid archive entry")
            target = folder / member.name
            target.parent.mkdir(parents=True, exist_ok=True)
            with tar.extractfile(member) as source, target.open("xb") as output:
                shutil.copyfileobj(source, output)
            target.chmod(0o755 if member.mode & 0o111 else 0o644)
    if version(folder / root) != v:
        raise ValueError("Unexpected server version")
    verify(folder / root)
    return folder / root


def verify(build):
    subprocess.run(["sha256sum", "--strict", "--quiet", "-c", "SHA256SUMS"], cwd=build, check=True)


def running():
    return system("show", "-p", "ActiveState", "--value") == "active"


def idle():
    if not LIVE.is_file() or time.time() - LIVE.stat().st_mtime > 10:
        return False
    state = json.loads(LIVE.read_bytes())
    if not state["serverRunning"] or any(car["isConnected"] for car in state["cars"]):
        return False
    # Internet events without boot approval require an operator to resume them.
    event = STATE / "active-event.json"
    if not event.exists():
        initial = json.loads(Path("/etc/race-control/event.json").read_bytes().decode("utf-8-sig"))
        return initial.get("Network", {}).get("Hosting", "Lan") in (0, "Lan")
    selection = json.loads(event.read_bytes())
    return selection["AutoStart"] or selection["Preset"]["Network"].get("Hosting", "Lan") in (0, "Lan")


def activate(build):
    verify(build)
    link = BASE / ".switch"
    link.unlink(missing_ok=True)
    link.symlink_to(build)
    link.replace(BASE / "current")
    shutil.copyfile(build / UNIT, Path("/etc/systemd/system") / UNIT)
    subprocess.run(["systemctl", "daemon-reload"], check=True)


def start():
    if system("show", "-p", "ActiveState", "--value") == "failed":
        system("reset-failed")
    started = time.time()
    system("start")
    for _ in range(90):
        time.sleep(1)
        if running() and LIVE.exists() and LIVE.stat().st_mtime >= started:
            state = json.loads(LIVE.read_bytes())
            if state["serverRunning"]:
                invocation = system("show", "-p", "InvocationID", "--value")
                log = subprocess.check_output(["journalctl", "--no-pager", "-o", "cat",
                    "_SYSTEMD_INVOCATION_ID=" + invocation], text=True, errors="replace")
                if "Web GUI listening at " in log:
                    return
    raise RuntimeError("The dashboard and live game did not become ready")


def switch(old, new, rollback):
    verify(old)
    active = running()
    if not active and not rollback:
        print("Deferred. Service stopped during download.")
        return
    if active and not idle():
        print("Deferred. Wait for an idle race with automatic startup, or stop the service first.")
        return
    if active:
        system("stop")
    try:
        if rollback:
            activate(new)
        else:
            subprocess.run([new / "install.sh", "--upgrade"], check=True)
        if active:
            start()
    except Exception:
        print("Upgrade failed. Restoring previous build.")
        system("stop")
        activate(old)
        if active:
            start()
        raise
    print("Selected Race Control", version(BASE / "current"))


def main():
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--update", action="store_true")
    mode.add_argument("--rollback", action="store_true")
    args = parser.parse_args()
    old = (BASE / "current").resolve(strict=True)
    if args.rollback:
        previous = (BASE / "previous").resolve(strict=True)
        if previous.parent != BASE or not previous.name.startswith("build."):
            raise ValueError("Unexpected previous build")
        switch(old, previous, True)
        return
    v, url, digest = latest()
    print("Installed", version(old), "Latest", v)
    if args.check or tuple(map(int, v.split("."))) <= tuple(map(int, version(old).split("."))):
        return
    if not running() or not idle():
        print("Deferred. Host is stopped, busy or requires manual confirmation.")
        return
    with tempfile.TemporaryDirectory(dir=BASE) as folder:
        switch(old, download(Path(folder), v, url, digest), False)


if __name__ == "__main__":
    if os.geteuid() != 0:
        raise SystemExit("Run as root.")
    os.umask(0o077)
    with open("/run/race-control-update.lock", "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        main()
