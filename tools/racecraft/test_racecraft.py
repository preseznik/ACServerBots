import random
import unittest
from importlib.util import find_spec
from pathlib import Path

from evaluate import cases
from races import jobs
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
