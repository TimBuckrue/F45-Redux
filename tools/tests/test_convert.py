"""The first start outside the game (ConvertTest.cs): the plugin's own cache, process, and relay code runs the bundled
extractor on RETUBED's Python into a made-up BepInEx folder and prints what the log would get. Needs F45_RETUBED (and
F45_PYTHON for another release's Python). The full conversion (about 80 s, about 860 MB in a temporary folder) runs
only with F45_FULL=1 and H3VR installed."""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _env  # noqa: E402

SCRIPT = os.path.join(_env.ROOT, "tools", "extract_f45.py")
SOURCES = ("CacheStore.cs", "Converter.cs", "ProgressRelay.cs", "CacheModel.cs", "Rename.cs", "TileText.cs")


@unittest.skipUnless(_env.retubed() and _env.python(), "set F45_RETUBED (see _env.py)")
class ConvertTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp(prefix="f45_convert_")
        cls.dotnet, cls.dll, cls.env = _env.compile_cs(os.path.join(_env.HERE, "ConvertTest.cs"), SOURCES,
                                                       os.path.join(cls.tmp, "bin"))

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.tmp, True)

    def bepinex(self, name):
        b = os.path.join(self.tmp, name, "BepInEx")
        os.makedirs(os.path.join(b, "core"))
        os.makedirs(os.path.join(b, "plugins"))
        return b

    def run_first_start(self, bep, *args, timeout=60):
        r = subprocess.run([self.dotnet, self.dll, _env.python(), SCRIPT, bep] + list(args), capture_output=True,
                           encoding="utf-8", errors="replace", env=self.env, timeout=timeout)
        print("\n" + r.stdout)
        return r

    def test_h3vr_not_found(self):
        bep = self.bepinex("notfound")
        r = self.run_first_start(bep, "--no-steam", "--expect", "2")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("F45-Redux needs H3VR installed from Steam. It was not found.", r.stdout)
        self.assertEqual(r.stdout.count("[Error"), 1)
        self.assertFalse(os.path.isdir(os.path.join(bep, "cache", "F45Redux")))
        self.assertEqual([n for n in os.listdir(os.path.join(bep, "cache")) if ".new-" in n], [])

    def test_wrong_folder_in_the_settings(self):
        bep = self.bepinex("wrong")
        r = self.run_first_start(bep, "--h3vr", os.path.join(self.tmp, "Not H3VR"), "--no-steam", "--expect", "2")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("is not an H3VR install", r.stdout)
        self.assertIn("Set its folder in the mod's settings", r.stdout)

    def test_cache_of_the_old_name_is_moved_not_converted(self):
        bep = self.bepinex("renamed")
        old = os.path.join(bep, "cache", "Friendly45Range")                   # 4.0 and 4.1: the mod's old name
        os.makedirs(old)
        with open(os.path.join(old, "manifest.json"), "w") as f:
            json.dump({"format": 8, "extractor": "2.11.1", "complete": True, "total_bytes": 0, "files": {}}, f)
        with open(old + ".extract_log.txt", "w") as f:
            f.write("an old failure")
        open(old + ".lock", "w").close()
        r = self.run_first_start(bep)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("Moved the converted levels from " + old, r.stdout)
        self.assertIn("the cache is good", r.stdout)
        new = os.path.join(bep, "cache", "F45Redux")
        self.assertTrue(os.path.isfile(os.path.join(new, "manifest.json")))
        self.assertTrue(os.path.isfile(new + ".extract_log.txt"))
        self.assertFalse(os.path.exists(old) or os.path.exists(old + ".lock") or os.path.exists(old + ".extract_log.txt"))

    def test_cache_of_4_2_is_converted_again(self):
        # 4.3 (cache format 8, extractor 2.11.0: H3VR's flashlights): a 4.2 cache counts as old and is made again, once
        bep = self.bepinex("from42")
        cache = os.path.join(bep, "cache", "F45Redux")
        os.makedirs(cache)
        with open(os.path.join(cache, "manifest.json"), "w") as f:
            json.dump({"format": 7, "extractor": "2.10.0", "complete": True, "total_bytes": 0, "files": {}}, f)
        r = self.run_first_start(bep, "--no-steam", "--expect", "2")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("older version of the mod", r.stdout)
        self.assertNotIn("the cache is good", r.stdout)

    def test_cache_of_2_11_0_is_converted_again(self):
        # 2.11.1: a format 8 cache of 2.11.0 has the trees' wind mask clamped to 0 or 1, so it is made again, once
        bep = self.bepinex("from2110")
        cache = os.path.join(bep, "cache", "F45Redux")
        os.makedirs(cache)
        with open(os.path.join(cache, "manifest.json"), "w") as f:
            json.dump({"format": 8, "extractor": "2.11.0", "complete": True, "total_bytes": 0, "files": {}}, f)
        r = self.run_first_start(bep, "--no-steam", "--expect", "2")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("older version of the mod", r.stdout)
        self.assertNotIn("the cache is good", r.stdout)

    @unittest.skipUnless(os.environ.get("F45_FULL") == "1", "set F45_FULL=1 for the full conversion (about 80 s)")
    def test_full_first_start_over_an_old_cache(self):
        bep = self.bepinex("full")
        old = os.path.join(bep, "plugins", "Friendly45Range", "cache")        # a 3.x cache, made by an older extractor
        os.makedirs(old)
        with open(os.path.join(old, "manifest.json"), "w") as f:
            json.dump({"format": 6, "extractor": "2.7.0", "complete": True, "files": {}}, f)
        r = self.run_first_start(bep, timeout=900)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("Moved the converted levels", r.stdout)
        self.assertIn("older version of the mod", r.stdout)
        self.assertIn("F45-Redux is ready.", r.stdout)
        self.assertIn("no leftovers", r.stdout)
        progress = [ln for ln in r.stdout.splitlines() if "Converting the levels:" in ln]
        self.assertTrue(10 <= len(progress) <= 60, len(progress))
        # 4.3.1: the Hub's tile counts steps (never back, under 1 until done) and the textures' items
        tiles = [ln[6:].rsplit(" | ", 1) for ln in r.stdout.splitlines() if ln.startswith("tile: ")]
        steps = [int(t.split(" ")[1]) for t, _ in tiles if t.startswith("Step ")]
        done = [float(f) for _, f in tiles]
        self.assertTrue(len(steps) >= 8 and steps == sorted(steps) and steps[-1] == 10, tiles)
        self.assertTrue(done == sorted(done) and max(done) < 1, tiles)
        self.assertTrue(any(t.startswith("Step 9 of 10, textures ") and t.endswith("%") for t, _ in tiles), tiles)
        r = self.run_first_start(bep)                                        # the next start: instant
        self.assertIn("the cache is good", r.stdout)


if __name__ == "__main__":
    unittest.main()
