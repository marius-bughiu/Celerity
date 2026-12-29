"""Exercise the built core runner through dry runs only. Pass the Release DLL as the argument."""
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


def weights(log):
    return {name: int(s) for name, s in re.findall(r"(\w+) \((\d+) s\)", log)}


class ShardTests(unittest.TestCase):
    def temp_file(self):
        with tempfile.NamedTemporaryFile(delete=False) as file:
            path = Path(file.name)
        self.addCleanup(path.unlink)
        return path

    def dry_run(self, *args, output=None):
        output = output or self.temp_file()
        log = subprocess.check_output([
            "dotnet", runner, "--ci", "--shard-dry-run", "--shard-classes-out", output, *args
        ], text=True)
        return output.read_text().splitlines(), log

    def test_partition(self):
        core, log = self.dry_run()
        self.assertEqual(len(core), len(set(core)))
        costs = weights(log)
        self.assertEqual(list(costs), core)
        ordered = sorted(core, key=costs.get, reverse=True)
        for total in (1, 2, 7, 14):
            with self.subTest(total=total):
                slices = [self.dry_run("--shard", str(total), str(i))[0] for i in range(total)]
                self.assertCountEqual([name for shard in slices for name in shard], core)
                self.assertEqual(self.dry_run("--shard", str(total), "0")[0], slices[0])

                # Check both stable tie breaks and that loads use the same weights as the sort.
                expected = [[] for _ in range(total)]
                loads = [0] * total
                for name in ordered:
                    i = loads.index(min(loads))
                    expected[i].append(name)
                    loads[i] += costs[name]
                self.assertEqual(slices, expected)
        self.assertEqual(self.dry_run("--shard", str(len(core) + 1), str(len(core)))[0], [])

    def test_weights_and_fallback(self):
        ordered, log = self.dry_run("--shard", "1", "0")
        # Eight slow cases should be placed before thirty cheap ones.
        self.assertLess(ordered.index("HnswIndexBenchmark"), ordered.index("TimerWheelBenchmark"))
        cases = {name: int(n) for name, n in re.findall(r"(\w+) \((\d+)\)", log)}
        costs = weights(log)
        self.assertGreater(costs["HnswIndexBenchmark"], cases["HnswIndexBenchmark"] * 40)
        self.assertLess(costs["TimerWheelBenchmark"], cases["TimerWheelBenchmark"] * 40)
        self.assertEqual(costs["CelerityDictionaryBenchmark"], cases["CelerityDictionaryBenchmark"] * 40)

    def test_replay(self):
        source = self.temp_file()
        names, _ = self.dry_run("--shard", "14", "3", output=source)
        self.assertEqual(self.dry_run("--shard-classes", source)[0], names)
        source.write_text(" TimerWheelBenchmark \n\nAbsentBenchmark\nHnswIndexBenchmark\nTimerWheelBenchmark\n")
        replay, log = self.dry_run("--shard-classes", source, "--shard", "14", "3")
        self.assertEqual(replay, ["TimerWheelBenchmark", "HnswIndexBenchmark"])
        self.assertIn("AbsentBenchmark", log)
        self.assertIn("2 class(es), 38 case(s)", log)
        minutes, seconds = divmod(sum(weights(log).values()), 60)
        self.assertIn(f"Estimated shard weight {minutes} min {seconds} s", log)
        source.write_text("")
        self.assertEqual(self.dry_run("--shard-classes", source)[0], [])


if __name__ == "__main__":
    if len(sys.argv) < 2 or not Path(sys.argv[1]).is_file():
        sys.exit(f"Usage: python3 {sys.argv[0]} <path to Celerity.Benchmarks.dll>")
    runner = sys.argv.pop(1)
    unittest.main()
