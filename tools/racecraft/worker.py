"""Private binary pipe to a RacecraftTraining build. Uses disposable copies of a staged grid."""
import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
from typing import NamedTuple

FRAME = struct.Struct("<58f")
RESET = bytes([254])
QUIT = bytes([255])


class Frame(NamedTuple):
    """Same field order as TrainingWorker.RunEpisode. Counters are cumulative."""
    observation: tuple
    mask: int
    done: bool
    steps: float
    metres: float
    contacts: float
    passes: float
    defences: float
    squeezes: float
    recoveries: float
    speed: float
    steering: float
    boundary_error: float
    attacks: float
    challenges: float
    incidents: float
    commitments: float
    gap: float
    offroad: float

    @classmethod
    def decode(cls, data):
        frame = FRAME.unpack(data)
        if not (1 <= frame[40] <= 0xffffff and frame[40].is_integer() and frame[41] in (0, 1)):
            raise ValueError(f"Unexpected worker output {data[:80]!r}")
        return cls(frame[:40], int(frame[40]), bool(frame[41]), *frame[42:])


def options(parser: argparse.ArgumentParser):
    parser.add_argument("--server", required=True, type=Path, help="Developer AssettoServer.exe")
    parser.add_argument("--fixture", required=True, type=Path, help="Staged eight-bot grid root")
    parser.add_argument("--output", type=Path, required=True)


def stage(fixture, dest):
    for directory in ("cfg", "content", "presets"):
        shutil.copytree(fixture / directory, dest / directory)
    for directory in ("plugins", "wwwroot"):
        (dest / directory).mkdir()


def duel(driver="external", *, steps=350, seed=10, grid=False, ego=1,
         origin=1200, gap=19, offsets=(0, 0), speeds=(25, 30),
         skills=(0.9, 1), aggression=(0.5, 0.5), opponent="classic"):
    return dict(Steps=steps, Seed=seed, Grid=grid, Ego=ego, Origin=origin,
                Gaps=[0, -gap], Offsets=offsets, Speeds=speeds, Skills=skills,
                Aggression=aggression, Driver=driver, Opponent=opponent)


class Worker:
    def __init__(self, server, fixture, output, index=0):
        if any((p / "portable.json").exists() for p in server.resolve().parents):
            raise ValueError("Use the development build outside a portable launcher folder")
        output.mkdir(exist_ok=True, parents=True)
        self.temp = tempfile.TemporaryDirectory(dir=output)
        self.root = Path(self.temp.name)
        stage(fixture, self.root)
        self.log = output / f"worker-{index}.log"
        self.first = True
        self.process = None
        with self.log.open("wb") as error:
            self.process = subprocess.Popen(
                [str(server.resolve()), "--simulate-race", "--preset", "race-control",
                 "--simulation-output", "simulation"],
                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=error, cwd=self.root,
                env={**os.environ, "ASRC_TRAINING": "1"},
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))

    def send(self, data):
        self.process.stdin.write(data)
        self.process.stdin.flush()

    def start(self, scenario):
        payload = json.dumps(scenario, allow_nan=False).encode()
        self.send((b"" if self.first else RESET) + struct.pack("<H", len(payload)) + payload)
        self.first = False

    def read(self):
        data = self.process.stdout.read(FRAME.size)
        if len(data) != FRAME.size:
            raise RuntimeError(f"Worker exited. See {self.log}")
        return Frame.decode(data)

    def reset(self, scenario):
        self.start(scenario)
        return self.read()

    def step(self, action):
        self.send(bytes((action,)))
        return self.read()

    def close(self):
        p = self.process
        try:
            if p and p.poll() is None:
                if not self.first:
                    self.send(QUIT)
                p.stdin.close()
                p.wait(timeout=10)
        except (BrokenPipeError, OSError, subprocess.TimeoutExpired):
            if p and p.poll() is None:
                p.kill()
                p.wait()
        finally:
            if p:
                p.stdin.close()
                p.stdout.close()
            self.temp.cleanup()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    options(parser)
    args = parser.parse_args()
    with Worker(**vars(args)) as worker:
        # A rolling reset starts with the suspension settling. No tactical move
        # is legal until the wheels have registered, then the neighbour owns its lane.
        f = worker.reset(duel(steps=50, gap=3, offsets=(0, 3.4), speeds=(37, 37)))
        while f.steps < 8 and f.mask == 1:
            f = worker.step(0)
        if not f.observation[30] or f.mask & ~((7 << 21) | 7):
            raise RuntimeError("The side-by-side mask allowed a lane change")
        for grid in (False, True):
            results = {}
            for name in ("classic", "script", "external"):
                s = duel(name, steps=3500 if grid else 350, grid=grid)
                f = worker.reset(s)
                while not f.done:
                    f = worker.step(next(a for a in (9, 12, 15, 18, 0) if f.mask & (1 << a)))
                results[name] = f
                print(grid, name, f"clean passes={f.passes:g} contacts={f.contacts:g} gap={f.gap:.2f}", flush=True)
            if results["script"] != results["external"]:
                raise RuntimeError("Python and C# scripted policies diverged")
            if grid and (not results["script"].passes or results["script"].contacts):
                raise RuntimeError("The scripted driver did not complete a clean three-lap pass")
            if results["classic"] != worker.reset(dict(s, Driver="classic")):
                raise RuntimeError("An episode leaked into the next reset")

        # A scripted challenger against Classic misses the two-learned-car regression.
        for aggression in (0.5, 1.0):
            trial = duel("embedded", ego=1, grid=True, seed=7, steps=3500, opponent="embedded",
                         skills=[0.90, 1.0], aggression=[aggression] * 2)
            end = worker.reset(trial)
            if (not end.done or end.steps >= trial["Steps"] or not end.passes or end.gap > -16
                    or end.incidents or end.recoveries or end.squeezes or end.offroad):
                raise RuntimeError(f"Learned 90/100 duel failed at {aggression:.0%} aggression: {end}")
            print(f"Learned 100% passed 90% cleanly at {aggression:.0%} aggression")

            # A slower car returns from the left before the braking zone.
            trial = duel("embedded", opponent="embedded", steps=80, seed=7, origin=700, gap=10,
                         offsets=(-3.5, 0), speeds=(32, 34), aggression=[aggression] * 2)
            end = worker.reset(trial)
            if not end.done or end.incidents or end.recoveries or end.squeezes or end.offroad:
                raise RuntimeError(f"Unsafe return to line at {aggression:.0%} aggression: {end}")

        # A STOP from the countdown holds the car before the first suspension update.
        # The next row must leave the straight launch line to clear that car.
        for front in (0, 1):
            s = duel("embedded", ego=front + 2, grid=True, seed=119, steps=180,
                     skills=[0.9] * 8, aggression=[0.5] * 8, opponent="embedded")
            baseline = worker.reset(s)
            held = worker.reset(dict(s, Stopped=front))
            if held.incidents or held.recoveries or not held.commitments or held.metres < 100:
                raise RuntimeError(f"Failed to clear stopped slot {front}: {held}")
            if worker.reset(s) != baseline:
                raise RuntimeError("STOP persisted after a grid reset")
            print(f"Stopped slot {front} cleared without contact in the eight-car start")
