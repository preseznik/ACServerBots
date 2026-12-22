"""Evaluate the same unseen starts against identical Classic opponents."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import random

from scenarios import scenario
from worker import Worker, options, duel


def cases(count, holdout):
    # All pairings share grid, pace, gaps, opponent, and simulation seed.
    rng = random.Random(827493 if holdout else 17355)
    seeds = random.Random(41977 if holdout else 1879)
    for exercise in ("attack", "defend"):
        for i in range(count):
            selected = "catch" if exercise == "attack" and i % 4 == 0 else exercise
            spec = scenario(rng, seeds.randrange(2**31), selected)
            for ag in (0.5, 1.0):
                yield exercise, dict(spec, Aggression=[ag, ag])
    for ag in (0.5, 1.0):
        yield "grid", duel(grid=True, steps=3500, aggression=[ag, ag])


def evaluate(args, index, tasks):
    rows = []
    with Worker(args.server, args.fixture, args.output, index) as sim:
        for role, spec in tasks:
            if args.rival:
                spec = dict(spec, Opponent="model", Rival=str(args.rival.resolve()))
            for driver in args.drivers:
                if driver in ("classic", "script", "embedded"):
                    trial = dict(spec, Driver=driver)
                else:
                    trial = dict(spec, Driver="model", Model=str(Path(driver).resolve()))
                f = sim.reset(trial)
                if not f.done:
                    raise RuntimeError("Expected a complete scenario")
                rows.append(dict(role=role, scenario=spec, driver=driver, steps=int(f.steps), metres=f.metres,
                                 contacts=int(f.contacts), passes=int(f.passes), defences=int(f.defences),
                                 squeezes=int(f.squeezes), recoveries=int(f.recoveries), attacks=int(f.attacks),
                                 challenges=int(f.challenges), commitments=int(f.commitments), gap=f.gap,
                                 offroad=int(f.offroad)))
    return rows


def summary(rows, drivers):
    for role in ("attack", "defend", "grid"):
        for ag in (0.5, 1.0):
            for driver in drivers:
                sample = [r for r in rows if r["role"] == role and
                          r["scenario"]["Aggression"][0] == ag and r["driver"] == driver]
                if not sample:
                    continue
                wins = "defences" if role == "defend" else "passes"
                attempts = "challenges" if role == "defend" else "attacks"
                success = sum(r[wins] > 0 for r in sample)
                eligible = sum(r[attempts] > 0 for r in sample)
                print(role, ag, Path(driver).name, f"{success}/{len(sample)} ({eligible} contested)",
                      *(f"{k}={sum(r[k] for r in sample)}" for k in
                        ("contacts", "squeezes", "recoveries", "offroad", "commitments")))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options(parser)
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--count", type=int, default=100, help="Pairs per role and aggression")
    parser.add_argument("--holdout", action="store_true", help="Final test split. Never tune against it.")
    parser.add_argument("--pace-run", type=Path, help="Classic two-car telemetry directory for another car and circuit")
    parser.add_argument("--series", type=int, help="Independent start sequence for --pace-run (default 0)")
    parser.add_argument("--drivers", nargs="+", default=["classic", "embedded"])
    parser.add_argument("--rival", type=Path, help="Optional frozen unseen opponent")
    args = parser.parse_args()
    if args.pace_run:
        from transfer import calibrate, rolling_cases
        profile = calibrate(args.fixture, args.pace_run)
        tasks = list(rolling_cases(profile, args.count, args.holdout, args.series or 0))
    else:
        if args.series is not None:
            parser.error("--series needs --pace-run")
        tasks = list(cases(args.count, args.holdout))
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        batches = [pool.submit(evaluate, args, i, tasks[i::args.workers]) for i in range(args.workers)]
        rows = [r for batch in batches for r in batch.result()]
    output = args.output / ("held-out.json" if args.holdout else "development.json")
    output.write_text(json.dumps(rows, indent=2))
    summary(rows, args.drivers)


if __name__ == "__main__":
    main()
