"""Check paired held-out results. A passing report still needs a two-client LAN test."""
import argparse
from collections import defaultdict
import json
from pathlib import Path
from statistics import mean, median


def paired(rows, expected, key, minimum):
    pairs = defaultdict(dict)
    for row in rows:
        k = key(row)
        name = row["driver"]
        if name in pairs[k]:
            raise ValueError(f"Duplicate {name} case")
        pairs[k][name] = row
    if len(pairs) < minimum or any(set(p) != set(expected) for p in pairs.values()):
        raise ValueError(f"Need at least {minimum} complete pairs of {expected}")
    return [[p[driver] for p in pairs.values()] for driver in expected]


def total(rows, key):
    return sum(row[key] for row in rows)


def compare(duels, races):
    lines = ["# Held-out racecraft results", ""]
    failures = []
    for ag in (0.5, 1.0):
        lines.extend([f"## {ag:.0%} aggression", "",
                      "| Measure | Classic | Learned | Target | Result |",
                      "| --- | ---: | ---: | --- | --- |"])

        def check(name, values, goal, passed):
            if not passed:
                failures.append((ag, name))
            lines.append(f"| {name} | {values[0]} | {values[1]} | {goal} | {'Pass' if passed else 'Fail'} |")

        duel_contacts = [0, 0]
        unique_wins = []
        for role, metric in (("attack", "passes"), ("defend", "defences")):
            groups = paired((r for r in duels if r["role"] == role and r["scenario"]["Aggression"][0] == ag),
                            ("classic", "embedded"), lambda r: json.dumps(r["scenario"], sort_keys=True), 100)
            n = len(groups[0])
            wins = [sum(r[metric] > 0 for r in g) for g in groups]
            attack = role == "attack"
            wins_alone = [sum(a[metric] > 0 and not b[metric] for a, b in zip(groups[i], groups[1 - i]))
                          for i in range(2)]
            unique_wins.append(("Only successful attacker" if attack else "Only successful defender", wins_alone))
            check("Clean passes" if attack else "Legal defences",
                  [f"{w}/{n} ({w/n:.2%})" for w in wins], "+10 percentage points" if attack else "No decrease",
                  (wins[1] - wins[0]) * 10 >= (n if attack else 0))
            check(f"Recoveries in {role} scenarios", [total(g, "recoveries") for g in groups],
                  "No increase", total(groups[1], "recoveries") <= total(groups[0], "recoveries"))
            for i, group in enumerate(groups):
                duel_contacts[i] += total(group, "contacts")

        grids = paired((r for r in races if r["aggression"] == ag), ("Classic", "LearnedRacecraft"),
                       lambda r: (r["seed"], r["skill"], tuple(r["levels"])), 30)
        km = [total(g, "km") for g in grids]
        incidents = [total(g, "incidents") for g in grids]
        rates = [100 * n / d for n, d in zip(incidents, km)]
        check("Physical incidents per 100 vehicle-km", [f"{rate:.3f}" for rate in rates],
              "At least 20% fewer", rates[0] > 0 and rates[1] <= 0.8 * rates[0])
        for skill in (0.75, 1.0):
            times = [median(t for r in g if r["skill"] == skill for t in r["best"]) for g in grids]
            check(f"Median best lap at {skill:.0%} nominal skill", [f"{t / 1000:.3f} s" for t in times],
                  "Within 2%", abs(times[1] - times[0]) <= 0.02 * times[0])
            # Separate the grids with no individual overrides from the slow-leader
            # and shuffled grids, where the global skill is only a default.
            times = [median(t for r in g if r["skill"] == skill and set(r["levels"]) == {-1}
                            for t in r["best"]) for g in grids]
            check(f"Median best lap at {skill:.0%} without overrides", [f"{t / 1000:.3f} s" for t in times],
                  "Within 2%", abs(times[1] - times[0]) <= 0.02 * times[0])
        for metric in ("recoveries", "anomalies"):
            counts = [total(g, metric) for g in grids]
            check(f"Race {metric}", counts, "No increase", counts[1] <= counts[0])
        worst = max(r["p99"] for r in grids[1])
        check("Worst race p99 for the grid", ["n/a", f"{worst / 1000:.3f} ms"], "Under 2 ms",
              0 < worst < 2000 and all(r["frames"] and r["decisions"] for r in grids[1]))
        lines.extend(["", f"Across {len(grids[0])} pairs of three-lap races, Classic recorded "
                      f"{incidents[0]} incidents in {km[0]:.1f} vehicle-km and Learned recorded "
                      f"{incidents[1]} in {km[1]:.1f} vehicle-km. Clean full-race passes totalled "
                      f"{total(grids[0], 'passes')} and {total(grids[1], 'passes')} respectively.", ""])
        # Both sides of a battle change policy in a full grid. Show these outcomes
        # separately from the paired duels against a fixed opponent.
        lines.extend(["| Additional observations | Classic | Learned |", "| --- | ---: | ---: |",
                      f"| Physical incidents in the duels | {duel_contacts[0]} | {duel_contacts[1]} |"])
        lapped = [sum(r.get("lapped", 0) for r in group) for group in grids]
        if any(lapped):
            lines.append(f"| Classified lapped finishers | {lapped[0]} | {lapped[1]} |")
        for label, wins in unique_wins:
            lines.append(f"| {label} in a paired duel | {wins[0]} | {wins[1]} |")
        legacy = [mean(r["contacts"] for r in group) for group in grids]
        lines.append(f"| Mean legacy contact episodes per 100 vehicle-km | {legacy[0]:.3f} | {legacy[1]:.3f} |")
        for name, wins, attempts in (("clean passes per attack", "passes", "attacks"),
                                     ("legal holds per challenge", "defences", "challenges")):
            values = []
            for group in grids:
                num, den = total(group, wins), total(group, attempts)
                values.append(f"{num}/{den} ({num/den:.2%})" if den else "n/a")
            lines.append(f"| Full-race {name} | {values[0]} | {values[1]} |")
        lines.extend([f"| Full-race squeeze flags | {total(grids[0], 'squeezes')} | {total(grids[1], 'squeezes')} |", "",
                      "In full races the challenger and defender both switch policies. "
                      "The duels keep the opponent fixed and count every assigned start. "
                      "The legacy counter includes speculative physics callbacks before vehicles touch.", ""])
        if grids[1][0].get("actions"):
            actions = [sum(r["actions"][i] for r in grids[1]) for i in range(24)]
            moves = [sum(actions[i:i + 3]) for i in range(0, 24, 3)]
            lines.extend([f"Across {sum(actions):,} tactical decisions the model started "
                          f"{moves[3]} left and {moves[4]} right attacks, and selected a defensive line "
                          f"{moves[5]} times to the left and {moves[6]} times to the right. "
                          "A legal defence can also come from holding the current line.", ""])
    lines.append("Each assigned duel can earn at most one success.")
    lines.append("This report covers simulation only. Two real clients and six bots are required for live acceptance.")
    return "\n".join(lines) + "\n", failures


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--duels", type=Path, required=True)
    parser.add_argument("--races", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report, failed = compare(*(json.loads((root / "held-out.json").read_text()) for root in (args.duels, args.races)))
    print(report)
    args.output.write_text(report, encoding="utf-8")
    if failed:
        raise SystemExit(f"Unmet targets: {failed}")
