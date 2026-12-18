"""Refit only the six defence scores from matched replays in the training worker."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
from pathlib import Path
import random
import struct

import numpy as np

from scenarios import speed
from worker import Worker, duel, options

LEFT, RIGHT = 15, 18  # Manoeuvre x three braking options
HEADER = struct.pack("<4sIII", b"ARC1", 40, 64, 24)


def read_actor(path):
    data = path.read_bytes()
    body = data[16:-32]
    if data[:16] != HEADER or hashlib.sha256(body).digest() != data[-32:]:
        raise ValueError("Invalid ARC1 actor")
    weights = np.frombuffer(body, dtype="<f4").copy()
    if not np.isfinite(weights).all():
        raise ValueError("Non-finite weights")
    w1, b1, w2, b2, head, bias = np.split(weights, np.cumsum([40 * 64, 64, 64 * 64, 64, 24 * 64]))

    def hidden(x):
        return np.tanh(np.tanh(x @ w1.reshape(64, 40).T + b1) @ w2.reshape(64, 64).T + b2)

    return hidden, head.reshape(24, 64), bias.reshape(24), weights


def starts(count, seed, actor):
    rng = random.Random(seed)
    for _ in range(count):
        # Sample both sides of the leader at straight entries and corner exits.
        pos = rng.uniform(*rng.choice(((1000, 1130), (1080, 1350), (1230, 1350), (2255, 2430),
                                      (12, 90), (250, 348), (430, 490), (650, 850), (1500, 2130))))
        v = speed(pos) * rng.uniform(.68, .94)
        gap = rng.uniform(14, 32)
        side = rng.choice((-1, 1)) * rng.uniform(.05, 3.8)
        spec = duel(ego=0, steps=182, seed=rng.randrange(2**30), origin=pos, speeds=[v, v + rng.uniform(.25, 7)],
                    offsets=[rng.uniform(-.6, .6), side], skills=[rng.uniform(.64, 1), rng.uniform(.91, 1)],
                    gap=gap, aggression=[rng.choice([.5, 1.0, rng.random()]), rng.uniform(.4, 1)],
                    opponent=rng.choice(["classic", "model"]))
        if spec["Opponent"] == "model":
            spec["Rival"] = str(actor.resolve())
        yield spec


def replay(worker, spec, choose):
    frame = worker.reset(spec)
    prefix = []
    while not frame.mask & ((1 << LEFT) | (1 << RIGHT)):
        if frame.done or frame.steps >= 55:
            return None
        prefix.append(choose(frame))
        frame = worker.step(prefix[-1])

    # The same starting state plays out once per legal option. Prevent a second
    # defensive decision from changing what "hold line" means in this comparison.
    scores = []
    for move in (0, LEFT, RIGHT):
        if not frame.mask & (1 << move):
            scores.append(np.nan)
            continue
        if move:
            check = worker.reset(spec)
            for action in prefix:
                check = worker.step(action)
            if check.mask != frame.mask or check.observation != frame.observation:
                raise RuntimeError("Defence replay diverged before the decision")
        end = worker.step(move)
        while not end.done:
            action = choose(end)
            end = worker.step(0 if LEFT <= action < RIGHT + 3 else action)
        scores.append(10 * (end.defences > 0) + .045 * end.metres - 18 * end.incidents
                      - 8 * end.squeezes - 24 * end.recoveries - 4 * (end.offroad > 0))
    return frame.observation, np.array(scores[1:]) - scores[0]


def mirror(x):
    y = x.copy()
    # Reflect signed motion, bends and opponents. Swap widths and last move.
    for i in (4, 5, 11, 15, 19, 22, 26):
        y[:, i] *= -1
    for i in (9, 13, 17, 33, 35, 37):
        y[:, i:i+2] = x[:, [i+1, i]]
    y[:, 28:30] = -x[:, [29, 28]]
    return y


def fit(actor, observations, gains):
    hidden, head, bias, weights = read_actor(actor)
    features = hidden(np.vstack([observations, mirror(observations)]))
    features = np.column_stack([features, np.ones(len(features))])
    targets = np.vstack([gains, gains[:, ::-1]])
    for start, target in zip((LEFT, RIGHT), targets.T):
        # Ridge regression on the frozen PPO features. Never treat a masked
        # action as a loss. Preserve the brake ranking of the normal racing line.
        valid = np.isfinite(target)
        if not valid.any():
            raise ValueError("No legal defence examples")
        x = features[valid]
        delta = np.linalg.solve(x.T @ x + 25 * np.eye(x.shape[1]), x.T @ target[valid])
        head[start:start+3] = head[:3] + delta[:-1]
        bias[start:start+3] = bias[:3] + delta[-1]
    body = weights.tobytes()
    return HEADER + body + hashlib.sha256(body).digest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options(parser)
    parser.add_argument("--actor", type=Path, required=True, help="Frozen PPO snapshot")
    parser.add_argument("--count", type=int, default=5400)
    parser.add_argument("--workers", type=int, default=5)
    parser.add_argument("--seed", type=int, default=238489)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    specs = list(starts(args.count, args.seed, args.actor))
    hidden, head, bias, _ = read_actor(args.actor)

    def choose(frame):
        if frame.mask == 1:
            return 0
        scores = hidden(np.asarray(frame.observation, dtype=np.float32)) @ head.T + bias
        return max((i for i in range(24) if frame.mask & (1 << i)), key=scores.__getitem__)

    def collect(i):
        with Worker(args.server, args.fixture, args.output, i) as worker:
            return [(j, replay(worker, specs[j], choose)) for j in range(i, args.count, args.workers)]

    with ThreadPoolExecutor(args.workers) as pool:
        rows = sorted(pair for part in pool.map(collect, range(args.workers)) for pair in part if pair[1])
    if not rows:
        raise ValueError("No defence decisions reached")
    x, gains = map(np.asarray, zip(*(row for _, row in rows)))
    np.savez_compressed(args.output / "decisions.npz", observations=x, gains=gains)
    model = fit(args.actor, x, gains)
    (args.output / "magione-v2.bin").write_bytes(model)
    print(f"{len(rows)}/{len(specs)} matched decisions, SHA-256 {hashlib.sha256(model).hexdigest()}")


if __name__ == "__main__":
    main()
