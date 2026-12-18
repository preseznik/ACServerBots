"""Maskable PPO trainer. Only the frozen actor is needed by Race Control."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import random
import struct
import time

import gymnasium as gym
import numpy as np
from sb3_contrib import MaskablePPO
from stable_baselines3.common.callbacks import BaseCallback
from stable_baselines3.common.vec_env import DummyVecEnv
import torch

from scenarios import curriculum, scenario
from worker import Frame, Worker, options

BITS = 1 << np.arange(24, dtype=np.int32)


def export(policy, path, parity=False):
    net = policy.mlp_extractor.policy_net
    layers = (net[0], net[2], policy.action_net)
    if [(l.in_features, l.out_features) for l in layers] != [(40, 64), (64, 64), (64, 24)]:
        raise ValueError("Unexpected racecraft network")
    body = b"".join(p.detach().cpu().numpy().astype("<f4").tobytes()
                    for layer in layers for p in (layer.weight, layer.bias))
    data = struct.pack("<4sIII", b"ARC1", 40, 64, 24) + body + hashlib.sha256(body).digest()
    path.write_bytes(data)
    if parity:
        with torch.no_grad():
            x = torch.linspace(-1, 1, 40, device=policy.device)
            scores = layers[-1](net(x)).cpu().tolist()
        path.with_suffix(".json").write_text(json.dumps({
            "sha256": hashlib.sha256(data).hexdigest(), "logits": scores}, indent=2) + "\n")


def reward(prev: Frame, cur: Frame, action):
    # The independent physics scorer owns positional credits, including invalidation
    # after contact, cutting the course, recovery or a teleport by either participant.
    progress = cur.metres - prev.metres
    contact = cur.contacts - prev.contacts
    passes = cur.passes - prev.passes
    defence = cur.defences - prev.defences
    squeeze = cur.squeezes - prev.squeezes
    recovery = cur.recoveries - prev.recoveries
    steer = abs(cur.steering - prev.steering)
    cost = 18 * contact + 8 * squeeze + 24 * recovery + 0.45 * min(cur.boundary_error, 3)
    cost += 0.18 * steer
    if prev.mask != 1:
        # Speed left unused with a clear path, unnecessary lifts and lane changes.
        target_speed = prev.observation[6] * 75
        gap = prev.observation[20]
        target = min(target_speed, prev.speed + 0.4)
        cost += 0.09 * max(0, target - cur.speed) if gap > 0.3 else 0
        if action % 3 and target_speed > prev.speed + 0.5 and gap > 0.3:
            cost += 0.025 * (action % 3)
        if action // 3 in (1, 2):
            cost += 0.12
        # A speculative reservation can force the other bot to lift. Charge for
        # each commitment, especially if the chosen side narrows before overlap.
        if action // 3 in (3, 4):
            preview_width = 10 * prev.observation[17 if action // 3 == 3 else 18]
            cost += 0.35 + 0.45 * max(0, 4 - preview_width)
            if prev.observation[21] <= 0:
                cost += 0.3 + gap
        if action // 3 == 7 and prev.observation[30] == 0:
            cost += 0.06
    return 0.045 * progress + 24 * passes + 10 * defence - cost


class RaceEnv(gym.Env):
    observation_space = gym.spaces.Box(-np.inf, np.inf, (40,), dtype=np.float32)
    action_space = gym.spaces.Discrete(24)

    def __init__(self, args, index):
        self.worker = Worker(args.server, args.fixture, args.output, index)
        self.rng = random.Random(args.seed + 7919 * index)
        self.physics = random.Random(args.seed ^ (index + 7013))
        self.fraction = 0
        self.rivals = []
        self.pending = False
        self.stats = Counter()

    def reset(self, *, seed=None, options=None):
        super().reset(seed=seed)
        exercise = curriculum(self.rng, self.fraction)
        spec = scenario(self.rng, self.physics.randrange(2**31), exercise)
        if self.rivals and exercise != "solo" and self.rng.random() < 0.35:
            # Mix strong historical opponents with a frozen copy of the current rollout policy.
            rival = self.rivals[-1] if self.rng.random() < 0.5 else self.rng.choice(self.rivals)
            spec.update(Opponent="model", Rival=str(rival.resolve()))
        self.frame = self.worker.reset(spec)
        self.stats[exercise] += 1
        return np.asarray(self.frame.observation, dtype=np.float32), {}

    def action_masks(self):
        return (self.frame.mask & BITS) != 0

    def send(self, action):
        self.worker.send(bytes((int(action),)))
        self.pending = True

    def step(self, action):
        if not self.pending:
            self.send(action)
        self.pending = False
        last = self.frame
        f = self.frame = self.worker.read()
        if last.mask != 1:
            self.stats["active"] += 1
        for key in ("contacts", "passes", "defences", "squeezes", "recoveries"):
            self.stats[key] += int(getattr(f, key) - getattr(last, key))
        return (np.asarray(f.observation, dtype=np.float32), reward(last, f, int(action)), f.done, False, {})

    def close(self):
        self.worker.close()


class ParallelRaces(DummyVecEnv):
    # Fan out over independent C# processes before collecting their next observations.
    def step_async(self, actions):
        super().step_async(actions)
        for env, action in zip(self.envs, actions):
            env.send(action)


class Snapshots(BaseCallback):
    def __init__(self, args):
        super().__init__()
        self.args = args
        self.start = time.monotonic()
        self.next_log = 0
        self.next_save = 0
        self.paths = []

    def _on_step(self):
        return True

    def _on_rollout_end(self):
        fraction = self.num_timesteps / self.args.steps
        elapsed = time.monotonic() - self.start
        self.training_env.set_attr("fraction", min(1, fraction))
        if self.num_timesteps >= self.next_log or fraction >= 1:
            stats = sum(self.training_env.get_attr("stats"), Counter())
            record = dict(steps=self.num_timesteps, seconds=round(elapsed, 2),
                          steps_per_second=round(self.num_timesteps / elapsed), **stats)
            print(json.dumps(record), flush=True)
            with (self.args.output / "history.jsonl").open("a") as out:
                print(json.dumps(record), file=out)
            self.next_log += 20000
        if self.num_timesteps >= self.next_save:
            if self.num_timesteps % 250000 == 0:
                self.model.save(self.args.output / "resume.zip")
            dest = self.args.output / f"snapshot-{self.num_timesteps:08d}.bin"
            export(self.model.policy, dest, parity=True)
            self.paths.append(dest)
            if fraction >= 0.30:
                self.training_env.set_attr("rivals", self.paths)
            self.next_save += 50000


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options(parser)
    parser.add_argument("--steps", type=int, default=1_000_000)
    parser.add_argument("--workers", type=int, default=8)
    parser.add_argument("--seed", type=int, default=7713)
    parser.add_argument("--device", choices=["cpu", "cuda"], default="cpu")
    parser.add_argument("--resume", type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    if (args.output / "history.jsonl").exists():
        parser.error("Choose an empty output directory for each training run")
    torch.set_num_threads(1)
    cfg = dict(vars(args), torch=torch.__version__)
    if args.device == "cuda":
        cfg["gpu"] = torch.cuda.get_device_name()
    print(json.dumps(cfg, default=str), flush=True)
    (args.output / "run.json").write_text(json.dumps(cfg, default=str, indent=2))
    env = ParallelRaces([lambda i=i: RaceEnv(args, i) for i in range(args.workers)])
    try:
        if args.resume:
            model = MaskablePPO.load(args.resume, env=env, device=args.device)
        else:
            model = MaskablePPO("MlpPolicy", env, n_steps=250, batch_size=250, n_epochs=4,
                                policy_kwargs=dict(net_arch=[64, 64], activation_fn=torch.nn.Tanh),
                                learning_rate=lambda remaining: 0.0001 + 0.0004 * remaining,
                                gamma=0.995, gae_lambda=0.985,
                                ent_coef=0.005, seed=args.seed, device=args.device)
        model.learn(args.steps, callback=Snapshots(args))
        model.save(args.output / "ppo.zip")
        export(model.policy, args.output / "actor.bin", parity=True)
    finally:
        env.close()


if __name__ == "__main__":
    main()
