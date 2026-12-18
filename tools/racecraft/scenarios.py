"""Scenario generation is independent of the C# personality seed. Distances are in metres."""
import random

from worker import duel

# Approximate solo speeds at 50 m intervals measured on the server's Magione spline.
# Start below this envelope so a reset does not put a car past its braking point.
PACE = (44, 46, 48, 42, 27, 17, 25, 32, 37, 32, 18, 23, 32, 37, 38, 23,
        16, 20, 19, 23, 32, 37, 40, 42, 45, 47, 49, 50, 52, 53, 54, 54,
        42, 26, 23, 26, 32, 30, 31, 24, 24, 26, 21, 19, 24, 29, 35, 39, 42, 44)
EXERCISES = ("solo", "catch", "attack", "defend", "overlap", "start", "race")


def speed(distance):
    at = (distance % 2456) / 50
    i = int(at)
    if i == len(PACE) - 1:
        return PACE[i] + (PACE[0] - PACE[i]) * (at - i) * 50 / 6
    return PACE[i] + (PACE[i + 1] - PACE[i]) * (at - i)


def scenario(rng: random.Random, seed, exercise, aggression=None):
    a = rng.choice((0.5, 1.0, rng.random(), rng.random())) if aggression is None else aggression
    skill = rng.uniform(0.75, 1) if rng.random() < 0.5 else 1.0
    if exercise == "solo":
        pos = rng.uniform(0, 2456)
        return duel(ego=0, seed=seed, steps=850, origin=pos, speeds=[0.89 * speed(pos)],
                    offsets=[rng.uniform(-0.45, 0.45)], skills=[skill], aggression=[a])
    if exercise in ("start", "race"):
        count = rng.choice((2, 4, 6, 8, 8)) if exercise == "race" else rng.choice((4, 6, 8, 8))
        skills = [rng.uniform(0.65, 1) for _ in range(count)]
        skills[0] = rng.choice((0.25, 0.70, 0.9, 1))
        ego = rng.randrange(count)
        skills[ego] = skill
        return duel(ego=ego, grid=True, seed=seed, steps=600 if exercise == "start" else 3500,
                    skills=skills, aggression=[a if i == ego else rng.random() for i in range(count)])

    # Mix straight entries, interrupted short runs, a hairpin and the final corner exit.
    low, high = rng.choice(((970, 1300), (600, 670), (2250, 2420), (1070, 1480),
                            (278, 365), (1680, 1920), (50, 145), (810, 985)))
    pos = rng.uniform(low, high)
    gap = rng.uniform(10, 26)
    lateral = rng.uniform(-0.6, 0.6)
    if exercise == "catch":
        gap = rng.uniform(26, 48)
    if exercise == "overlap":
        pos = rng.choice((rng.uniform(1000, 1430), rng.uniform(2250, 2300), rng.uniform(575, 630)))
        gap = rng.uniform(2.5, 6)
        lateral = rng.uniform(3.0, 3.8) * (1 if pos >= 1000 and pos < 1500 else -1)
    elif exercise != "catch" and rng.random() < 0.4:
        lateral = rng.choice((-1, 1)) * rng.uniform(1, 2.8)
    ego = 0 if exercise == "defend" or (exercise == "overlap" and rng.random() < 0.5) else 1
    lead_skill = rng.uniform(0.2 if exercise == "catch" else 0.55, 0.94)
    chase_skill = rng.uniform(0.93, 1)
    leader = speed(pos) * rng.uniform(0.67, 0.92)
    challenger = min(speed(pos - gap) * 0.97, leader + rng.uniform(1, 8))
    return duel(ego=ego, seed=seed, origin=pos, gap=gap, steps=310 if exercise == "catch" else 235,
                skills=[lead_skill, chase_skill], speeds=[leader, challenger],
                offsets=[rng.uniform(-0.5, 0.5), lateral],
                aggression=[a if i == ego else rng.uniform(0.35, 1) for i in range(2)])


def curriculum(rng, fraction):
    # Revisit early tasks throughout. Long races cost about ten times as many steps per reset.
    weights = (0.03, 0.18, 0.36, 0.26, 0.13, 0.03, 0.01)
    count = 1 + sum(fraction >= threshold for threshold in (0.025, 0.09, 0.19, 0.30, 0.42, 0.57))
    return rng.choices(EXERCISES[:count], weights[:count])[0]
