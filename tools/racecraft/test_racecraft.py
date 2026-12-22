import json
import random
import struct
import tempfile
import unittest
from importlib.util import find_spec
from pathlib import Path

from evaluate import cases
from races import extend_finish_window, jobs, valid_finish
from report import compare, paired
from scenarios import EXERCISES, PACE, curriculum, scenario, speed
from worker import FRAME, Frame


@unittest.skipUnless(find_spec("numpy"), "Requires the training environment")
class DefenceTests(unittest.TestCase):
    def test_reflection_swaps_geometry_threats_and_move_history(self):
        import numpy as np
        from defence import mirror
        x = np.arange(40, dtype=float)[None, :]
        y = mirror(x)
        np.testing.assert_array_equal(mirror(y), x)
        np.testing.assert_array_equal(y[0, [9, 10, 15, 26, 28, 29, 37, 38]], [10, 9, -15, -26, -29, -28, 38, 37])

    def test_training_preserves_the_other_moves_and_ignores_masked_sides(self):
        import numpy as np
        from defence import fit, read_actor
        actor = Path(__file__).with_name("magione-v1.bin")
        x = np.zeros((1, 40))
        with self.assertRaises(ValueError):
            fit(actor, x, np.array([[np.nan, np.nan]]))
        _, _, _, original = read_actor(actor)
        result = fit(actor, x, np.array([[1., np.nan]]))
        weights = np.frombuffer(result[16:-32], dtype="<f4")
        np.testing.assert_array_equal(weights[:-24*65], original[:-24*65])
        for before, after in ((original[-24*65:-24], weights[-24*65:-24]), (original[-24:], weights[-24:])):
            changes = np.any(before.reshape(24, -1) != after.reshape(24, -1), axis=1)
            np.testing.assert_array_equal(np.flatnonzero(changes), np.arange(15, 21))


@unittest.skipUnless(find_spec("numpy"), "Requires the training environment")
class TransferTests(unittest.TestCase):
    def test_pace_matches_the_staged_layout_and_wraps_at_the_finish(self):
        from transfer import calibrate
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / "presets/race-control"
            cfg.mkdir(parents=True)
            (cfg / "extra_cfg.yml").write_text("    StartSplinePointId: 0\n")
            (cfg / "server_cfg.ini").write_text("TRACK=test\nCONFIG_TRACK=gp\nCARS=cup\n")
            ai = root / "content/tracks/test/gp/ai"
            ai.mkdir(parents=True)
            points = [(0, 0, 0), (15, 0, 0), (15, 0, 15), (0, 0, 15)]
            data = struct.pack("<4i", 7, 4, 0, 0) + b"".join(struct.pack("<5f", *p, 0, 0) for p in points)
            detail = struct.pack("<18f", *([0] * 5 + [3, 5] + [0] * 11))
            (ai / "fast_lane.ai").write_bytes(data + struct.pack("<i", 4) + detail * 4)
            score = dict(track="test", layout="gp", driverModel="Classic", botCount=2, status="completed",
                         updateHz=60, fidelity="Balanced",
                         results=[dict(model="cup", numLaps=3, hasCompletedLastLap=True, isDnf=False)] * 2)
            (root / "summary.json").write_text(json.dumps(score))
            cars = [dict(position=p, splinePoint=i, speedMetersPerSecond=20 + i, groundedWheels=4,
                         recoveries=0, lap=1, lateralOffsetMeters=0) for i, p in enumerate(points)]
            (root / "samples.jsonl").write_text(json.dumps(dict(bots=cars)))
            length, pace, clamp = calibrate(root, root)
            self.assertEqual(length, 60)
            self.assertEqual(pace(0), 21.5)
            self.assertEqual(pace(-4), pace(56))
            self.assertAlmostEqual(clamp(59, -4), -1.6)
            cars[0]["recoveries"] = 1
            (root / "samples.jsonl").write_text(json.dumps(dict(bots=cars)))
            with self.assertRaisesRegex(ValueError, "coverage"):
                calibrate(root, root)
            (ai / "fast_lane.ai").write_bytes(data[:6])
            with self.assertRaisesRegex(ValueError, "header"):
                calibrate(root, root)
            (root / "summary.json").write_text(json.dumps(dict(score, layout="short")))
            with self.assertRaisesRegex(ValueError, "CONFIG_TRACK"):
                calibrate(root, root)

    def test_rolling_cases_share_starts_but_keep_the_splits_independent(self):
        from transfer import rolling_cases
        profile = (7000, lambda pos: 40, lambda pos, offset: offset)
        starts = list(rolling_cases(profile, 5, True, 2))
        self.assertEqual(len(starts), 20)
        for (role, normal), (other, maximum) in zip(starts[::2], starts[1::2]):
            self.assertEqual(role, other)
            self.assertEqual(normal["Aggression"], [.5, .5])
            self.assertEqual(dict(normal, Aggression=[1, 1]), maximum)
        seeds = {s["Seed"] for _, s in starts}
        for held, series in ((False, 2), (True, 3)):
            self.assertFalse(seeds & {s["Seed"] for _, s in rolling_cases(profile, 5, held, series)})


class ScenarioTests(unittest.TestCase):
    def test_speeds_interpolate_across_the_short_final_segment(self):
        for metre in range(-50, 2500):
            self.assertTrue(min(PACE) <= speed(metre) <= max(PACE))
            self.assertAlmostEqual(speed(metre), speed(metre + 2456))
        self.assertAlmostEqual(speed(2455.99), speed(-0.01))

    def test_personality_seed_does_not_change_scenario(self):
        for exercise in EXERCISES:
            one = scenario(random.Random(715), 512, exercise)
            two = scenario(random.Random(715), 991, exercise)
            self.assertNotEqual(one.pop("Seed"), two.pop("Seed"))
            self.assertEqual(one, two)
            self.assertTrue(1 <= len(one["Skills"]) <= 8)
            self.assertTrue(0 <= one["Ego"] < len(one["Skills"]))
            self.assertEqual(len(one["Skills"]), len(one["Aggression"]))

    def test_curriculum_and_splits(self):
        rng = random.Random(44)
        self.assertEqual({curriculum(rng, 0) for _ in range(25)}, {"solo"})
        self.assertEqual({curriculum(rng, 1) for _ in range(3000)}, set(EXERCISES))
        dev, test = [{s["Seed"] for role, s in cases(300, held) if role != "grid"}
                     for held in (False, True)]
        self.assertFalse(dev & test)
        self.assertEqual(len(test), 600)

    def test_full_action_mask_roundtrips_as_float32(self):
        data = [0] * 58
        data[40] = (1 << 24) - 1
        data[41] = 1
        data[45] = 2
        data[57] = 3
        frame = Frame.decode(FRAME.pack(*data))
        self.assertEqual((frame.mask, frame.done, frame.passes, frame.offroad), (data[40], True, 2, 3))
        for invalid in (0, 0.5, 1 << 24):
            data[40] = invalid
            with self.assertRaises(ValueError):
                Frame.decode(FRAME.pack(*data))

    def test_pairing_rejects_missing_or_repeated_cases(self):
        trial = dict(driver="classic", seed=5)
        for sample in ([trial], [trial, trial]):
            with self.assertRaises(ValueError):
                paired(sample, ("classic", "embedded"), lambda r: r["seed"], 1)

    def test_transfer_finish_window_allows_slow_leaders(self):
        config = "[SERVER]\nRACE_OVER_TIME=60\n[RACE]\nLAPS=3\n"
        self.assertEqual(extend_finish_window(config), config.replace("60", "900"))
        longer = config.replace("60", "1200")
        self.assertEqual(extend_finish_window(longer), longer)
        for invalid in ("", config + config):
            with self.assertRaises(ValueError):
                extend_finish_window(invalid)

    def test_lapped_car_must_finish_after_the_winner_in_a_transfer_race(self):
        car = dict(hasCompletedLastLap=True, isDnf=False, numLaps=3, totalTime=302800, bestLap=100017)
        lapped = dict(car, numLaps=2, totalTime=406050, bestLap=198167)
        grid = [car] * 7
        self.assertTrue(valid_finish(grid + [car], transfer=False))
        self.assertFalse(valid_finish(grid + [lapped], transfer=False))
        self.assertTrue(valid_finish(grid + [lapped], transfer=True))
        self.assertFalse(valid_finish([lapped] * 8, transfer=True))
        self.assertFalse(valid_finish(grid, transfer=True))
        for bad in [dict(totalTime=302799), dict(isDnf=True), dict(hasCompletedLastLap=False),
                    dict(numLaps=0), dict(numLaps=4), dict(bestLap=0)]:
            with self.subTest(bad=bad):
                self.assertFalse(valid_finish(grid + [dict(lapped, **bad)], transfer=True))

    def test_supplemental_grids_keep_initial_pairs_and_add_unique_fields(self):
        baseline = list(jobs(30, True))
        combined = list(jobs(30, True, 20))
        self.assertEqual(combined[:len(baseline)], baseline)
        additional = combined[len(baseline):]
        self.assertEqual(len(additional), 20 * 2 * 2)
        self.assertEqual(len({tuple(t[4]) for t in additional}), 20)
        self.assertFalse({t[0] for t in baseline} & {t[0] for t in additional})
        for i in range(0, len(additional), 2):
            classic, learned = additional[i:i + 2]
            self.assertEqual((classic[0], classic[2:]), (learned[0], learned[2:]))

    def test_acceptance_counts_all_starts_and_checks_each_aggression_separately(self):
        duels = [dict(driver=driver, role=role, scenario=spec, recoveries=0, contacts=1, defences=1,
                      passes=int(driver == "embedded" and (i // 2) % 10 == 0))
                 for i, (role, spec) in enumerate(cases(100, False)) for driver in ("classic", "embedded")]
        grids = [dict(seed=seed, driver=name, skill=skill, aggression=ag, levels=levels,
                      incidents=5 if name == "Classic" else 4, km=55, recoveries=0, anomalies=0,
                      best=[89000] * 8, frames=500, decisions=4000, p99=1999, passes=2,
                      attacks=8, defences=0, challenges=0, squeezes=0, contacts=12.5)
                 for seed, name, skill, ag, levels in jobs(30, False)]
        report, failures = compare(duels, grids)
        self.assertFalse(failures)
        self.assertIn("Physical incidents in the duels | 200 | 200", report)
        self.assertIn("Only successful attacker in a paired duel | 0 | 10", report)
        self.assertIn("Median best lap at 75% without overrides | 89.000 s | 89.000 s", report)
        self.assertIn("Mean legacy contact episodes per 100 vehicle-km | 12.500 | 12.500", report)
        self.assertIn("Full-race clean passes per attack | 60/240 (25.00%)", report)
        self.assertIn("Full-race legal holds per challenge | n/a | n/a", report)
        duels[1]["passes"] = 0
        grids[3]["p99"] = 2000
        for row in grids:
            if (row["driver"] == "LearnedRacecraft" and row["aggression"] == 0.5
                    and row["skill"] == 1 and row["levels"] == [-1] * 8):
                row["best"] = [93000] * 8
        self.assertEqual(compare(duels, grids)[1], [
            (0.5, "Clean passes"), (0.5, "Median best lap at 100% without overrides"),
            (1.0, "Worst race p99 for the grid")])


if __name__ == "__main__":
    unittest.main()
