"""Run paired three-lap simulations with the server's standard opponent selection."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import random
import re
import statistics
import subprocess
import tempfile

from worker import options, stage


def extend_finish_window(config):
    # A 25% leader can finish more than a minute behind the winner on long tracks.
    # The next session must not start while the simulator is waiting for that car.
    text, count = re.subn(r"(?m)^RACE_OVER_TIME=(\d+)$",
                          lambda m: f"RACE_OVER_TIME={max(900, int(m[1]))}", config)
    if count != 1:
        raise ValueError("Expected one RACE_OVER_TIME in the staged server_cfg.ini")
    return text


def jobs(count, holdout, extra_shuffled=0):
    # Alternate ordinary grids, a slower leader, and shuffled skill overrides.
    rng = random.Random(93579 if holdout else 71339)
    for i in range(count + 3 * extra_shuffled):
        skill = (0.75, 1.0)[i % 2]
        seed = rng.randrange(1, 2**30)
        levels = [-1] * 8
        if i % 3 == 1:
            levels[0] = rng.choice((0.25, 0.5, 0.65))
        elif i % 3 == 2:
            levels = [round(rng.uniform(skill - 0.20, min(1.0, skill + 0.15)), 2) for _ in levels]
        # A fixed equal-skill field can produce identical laps across seeds. Add
        # further distinct fields without changing the original paired sample.
        if i >= count and i % 3 != 2:
            continue
        for aggression in (0.5, 1.0):
            for driver in ("Classic", "LearnedRacecraft"):
                yield seed, driver, skill, aggression, levels


def valid_finish(results, *, transfer):
    if len(results) != 8 or any(r["isDnf"] or not r["hasCompletedLastLap"] or r["bestLap"] <= 0
                                or not 1 <= r["numLaps"] <= 3 for r in results):
        return False
    if all(r["numLaps"] == 3 for r in results):
        return True
    # In a lap-limited race the server classifies a lapped car at its first
    # crossing after the winner. Keep its actual distance, contacts and resets.
    winner = min((r["totalTime"] for r in results if r["numLaps"] == 3), default=0)
    return transfer and winner > 0 and all(r["totalTime"] >= winner for r in results)


def run(args, tasks, sample_ms=500):
    rows = []
    with tempfile.TemporaryDirectory(dir=args.output) as work:
        root = Path(work)
        stage(args.fixture, root)
        cfg = root / "presets" / "race-control"
        yaml = (cfg / "extra_cfg.yml").read_text(encoding="utf-8-sig")
        entries = (cfg / "entry_list.ini").read_text(encoding="utf-8-sig")
        models = re.findall(r"^MODEL=(.+)$", entries, re.MULTILINE)
        if (entries.count("AI=fixed") != 8 or len(models) != 8 or len(set(models)) != 1
                or entries.count("AI_DIFFICULTY=") != 8 or entries.count("AI_AGGRESSION=-1") != 8
                or "Fidelity: Balanced" not in yaml or "UpdateHz: 60" not in yaml
                or not all(yaml.count(f"\n    {key}: ") == 1 for key in
                           ("Difficulty", "Aggression", "AggressionVariancePercent"))):
            raise ValueError("Stage eight identical cars at Balanced 60 Hz with Test-RaceBotsMatrix.ps1")
        env = os.environ.copy()
        env.pop("ASRC_TRAINING", None)
        minutes, wall_seconds = 12, 180
        if args.transfer:
            # Three laps of the Nordschleife exceed the Magione time budget.
            minutes, wall_seconds = 55, 480
            server_cfg = cfg / "server_cfg.ini"
            server_cfg.write_text(extend_finish_window(server_cfg.read_text(encoding="utf-8-sig")), encoding="utf-8")
        yaml = re.sub(r"(?m)^    DriverModel: .*\n", "", yaml)
        for seed, driver, skill, aggression, levels in tasks:
            path = args.output.resolve() / f"{seed}-{skill}-{aggression}-{driver}"
            path.mkdir()
            config = re.sub(r"(?m)^    Difficulty: .*$", f"    Difficulty: {skill:.2f}", yaml)
            config = re.sub(r"(?m)^    Aggression: .*$", f"    Aggression: {aggression:.2f}", config)
            if aggression == 1:
                # Test maximum aggression on every car, without the default per-slot spread.
                config = re.sub(r"(?m)^    AggressionVariancePercent: .*$", "    AggressionVariancePercent: 0", config)
            config = config.replace("  Race:\n", f"  Race:\n    DriverModel: {driver}\n")
            (cfg / "extra_cfg.yml").write_text(config, encoding="utf-8")
            values = iter(levels)
            text = re.sub(r"(?m)^AI_DIFFICULTY=.*$", lambda _: f"AI_DIFFICULTY={next(values)}", entries)
            (cfg / "entry_list.ini").write_text(text, encoding="utf-8")
            with (path / "simulator.log").open("wb") as log:
                subprocess.run([str(args.server.resolve()), "--simulate-race", "--preset", "race-control",
                                "--simulation-output", str(path), "--simulation-seed", str(seed),
                                "--simulation-max-minutes", str(minutes), "--simulation-max-wall-seconds", str(wall_seconds),
                                "--simulation-sample-ms", str(sample_ms)], cwd=root, stdout=log, stderr=subprocess.STDOUT,
                               env=env,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=wall_seconds + 40, check=True)
            data = json.loads((path / "summary.json").read_text())
            with (path / "events.jsonl").open(encoding="utf-8-sig") as events:
                if any(json.loads(line)["type"] == "session_changed" for line in events):
                    raise RuntimeError(f"More than one session recorded in {path}")
            results = data["results"]
            if (data["driverModel"] != driver or data["status"] != "completed"
                    or data["updateHz"] != 60 or data["fidelity"] != "Balanced"
                    or not valid_finish(results, transfer=args.transfer)
                    or data.get("driverFailure") or bool(data["modelDecisions"]) != (driver != "Classic")):
                raise RuntimeError(f"Invalid event or model fallback in {path}")
            score = data["racecraft"]
            row = dict(seed=seed, driver=driver, skill=skill, aggression=aggression, levels=levels,
                       incidents=score["incidents"], km=sum(x["meters"] for x in score["drivers"].values()) / 1000,
                       passes=score["cleanPasses"], attacks=score["attacks"], defences=score["legalDefences"],
                       challenges=score["challenges"], squeezes=score["squeezes"],
                       best=[r["bestLap"] for r in results], lapped=sum(r["numLaps"] < 3 for r in results),
                       contacts=data["contactEpisodesPer100VehicleKilometers"],
                       recoveries=data["physics"]["totalRecoveries"] + score["fieldRecoveries"],
                       anomalies=data["anomalyCount"],
                       frames=data["modelFrames"], decisions=data["modelDecisions"], actions=data["modelActions"],
                       p99=data["modelP99Microseconds"])
            print(seed, driver, skill, aggression, row["incidents"], row["passes"],
                  statistics.median(row["best"]), row["p99"], flush=True)
            rows.append(row)
    return rows


def summary(rows):
    for ag in (0.5, 1.0):
        for driver in ("Classic", "LearnedRacecraft"):
            group = [r for r in rows if r["aggression"] == ag and r["driver"] == driver]
            totals = {k: sum(row[k] for row in group) for k in ("incidents", "km", "passes", "attacks",
                      "defences", "challenges", "squeezes", "recoveries", "anomalies", "decisions", "frames")}
            for skill in (0.75, 1.0):
                laps = [t for row in group if row["skill"] == skill for t in row["best"]]
                if laps:
                    totals[f"median-{skill}"] = statistics.median(laps)
            print(driver, ag, len(group), json.dumps(dict(totals, per100km=100 * totals["incidents"] / totals["km"],
                  p99=max(row["p99"] for row in group))))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    options(parser)
    parser.add_argument("--workers", type=int, default=3)
    parser.add_argument("--pairs", type=int, default=30, help="Paired grids per aggression level")
    parser.add_argument("--extra-shuffled", type=int, default=0, help="Additional paired grids with per-car overrides")
    parser.add_argument("--sample-ms", type=int, default=500, help="Match the interval for legacy telemetry comparisons")
    parser.add_argument("--holdout", action="store_true")
    parser.add_argument("--transfer", action="store_true",
                        help="Extend time limits for longer circuits and accept classified lapped finishers")
    args = parser.parse_args()
    if any((p / "portable.json").exists() for p in args.server.resolve().parents):
        parser.error("Use a regular release build outside a portable launcher folder")
    args.output.mkdir(parents=True, exist_ok=True)
    tests = list(jobs(args.pairs, args.holdout, args.extra_shuffled))
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        batches = [pool.submit(run, args, tests[i::args.workers], args.sample_ms) for i in range(args.workers)]
        data = [r for batch in batches for r in batch.result()]
    (args.output / ("held-out.json" if args.holdout else "races.json")).write_text(json.dumps(data, indent=2))
    summary(data)
