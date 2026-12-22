"""Generate matched rolling duels from a staged Kunos circuit and a Classic pace run."""
from collections import defaultdict
import json
import random
import re
import struct

import numpy as np

from worker import duel


def calibrate(fixture, run):
    preset = fixture / "presets" / "race-control"
    config = (preset / "server_cfg.ini").read_text(encoding="utf-8-sig")
    yaml = (preset / "extra_cfg.yml").read_text(encoding="utf-8-sig")
    if not re.search(r"(?m)^    StartSplinePointId: 0\s*$", yaml):
        raise ValueError("Rolling starts require a circuit starting at spline point zero")
    score = json.loads((run / "summary.json").read_text(encoding="utf-8-sig"))
    cars = {r["model"] for r in score["results"]}
    if (score["driverModel"] != "Classic" or score["status"] != "completed" or score["botCount"] != 2
            or score["updateHz"] != 60 or score["fidelity"] != "Balanced"
            or len(score["results"]) != 2 or len(cars) != 1
            or any(r["numLaps"] != 3 or not r["hasCompletedLastLap"] or r["isDnf"] for r in score["results"])):
        raise ValueError("Use a completed two-car, three-lap Classic pace run at Balanced 60 Hz")
    track, layout = score["track"], score["layout"]
    for key, value in (("CARS", cars.pop()), ("TRACK", track), ("CONFIG_TRACK", layout)):
        if f"{key}={value}" not in config.splitlines():
            raise ValueError(f"{key} differs between the fixture and the pace run")

    # Kunos v7 stores five 32-bit words per point, then a count and 18 floats per detail.
    path = fixture / "content" / "tracks" / track / layout / "ai" / "fast_lane.ai"
    data = path.read_bytes()
    if len(data) < 16:
        raise ValueError("Missing fast_lane.ai header")
    version, n = struct.unpack_from("<ii", data)
    if version != 7 or n < 3 or len(data) < 20 + 92 * n or struct.unpack_from("<i", data, 16 + 20 * n)[0] != n:
        raise ValueError("Expected a complete v7 fast_lane.ai with road widths")
    points = np.frombuffer(data, "<f4", n * 5, 16).reshape(n, 5)[:, :3].astype(float)
    detail = np.frombuffer(data, "<f4", n * 18, 20 + n * 20).reshape(n, 18)
    widths = detail[:, 5:7].min(axis=1)
    edges = np.roll(points, -1, axis=0) - points
    sizes = np.linalg.norm(edges, axis=1)
    progress = np.concatenate(([0.], np.cumsum(sizes)))
    length = float(progress[-1])
    if not np.isfinite(length) or length <= 0 or not np.isfinite(widths).all() or not 1 < np.median(widths) < 15:
        raise ValueError("Invalid circuit length or road widths")

    # Both policies see identical starts. Ignore the launch lap, cars off line and any recovered car.
    bins = defaultdict(list)
    with (run / "samples.jsonl").open(encoding="utf-8-sig") as samples:
        for line in samples:
            for car in json.loads(line)["bots"]:
                if (car["lap"] not in (1, 2) or car["groundedWheels"] < 4 or car["recoveries"]
                        or abs(car["lateralOffsetMeters"]) > 0.8):
                    continue
                k = car["splinePoint"]
                if not 0 <= k < n:
                    raise ValueError("Pace run references a missing spline point")
                offset = np.dot(np.array(car["position"]) - points[k], edges[k]) / max(1e-8, sizes[k])
                distance = progress[k] + max(0, min(offset, sizes[k]))
                bins[int(distance / 15)].append(car["speedMetersPerSecond"])
    sections = sorted(bins)
    centres = [15 * k + 7.5 for k in sections]
    speeds = [float(np.quantile(bins[k], .95)) for k in sections]
    if len(centres) <= .8 * length / 15 or not np.isfinite(speeds).all() or min(speeds) <= 4:
        raise ValueError("Insufficient flying lap coverage. Record a clean pace run with 100 ms samples.")

    def speed(x):
        return float(np.interp(x, centres, speeds, period=length))

    def clamp(x, value):
        k = max(0, int(np.searchsorted(progress, x % length)) - 1)
        available = max(0., float(min(widths[(k + a) % n] for a in range(-2, 4))) - 1.4)
        return min(available, max(-available, value))

    return length, speed, clamp


def rolling_cases(profile, count, holdout, series):
    length, speed, clamp = profile
    rng = random.Random((0xABC021 if holdout else 123324) + 100 * series)
    seeds = random.Random((0xDCE69B if holdout else 8522) + 100 * series)
    for role in ("attack", "defend"):
        for i in range(count):
            catch = role == "attack" and i % 4 == 0
            pos = rng.uniform(0, length)
            gap = rng.uniform(26, 48) if catch else rng.uniform(10, 26)
            lateral = rng.uniform(-.6, .6)
            if not catch and rng.random() < .4:
                lateral = rng.choice((-1, 1)) * rng.uniform(1, 2.8)
            skills = [rng.uniform(.2 if catch else .55, .94), rng.uniform(.93, 1)]
            lead = speed(pos) * rng.uniform(.67, .92)
            chase = min(speed(pos - gap) * .97, lead + rng.uniform(1, 8))
            offsets = [clamp(pos, rng.uniform(-.5, .5)), clamp(pos - gap, lateral)]
            spec = duel(ego=0 if role == "defend" else 1, seed=seeds.randrange(2**31), origin=pos, gap=gap,
                        steps=310 if catch else 235, skills=skills, speeds=[lead, chase], offsets=offsets)
            for ag in (.5, 1.):
                yield role, dict(spec, Aggression=[ag, ag])
