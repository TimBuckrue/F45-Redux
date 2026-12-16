"""The players' zip (tools\\package.py): made from build\\ and the repository, installed with RETUBED's own mod manager
(release\\modman.py in F45_RECOMP, see _env.py) into a temporary data folder, as the Mods page does. It must install,
show the right name, version, and author, not be marked "made for H3VR", and hold only our own files."""
import json
import os
import shutil
import sys
import tempfile
import time
import unittest
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _env  # noqa: E402

sys.path.insert(0, os.path.join(_env.ROOT, "tools"))
import package  # noqa: E402

BUILD = os.path.join(_env.ROOT, "build")
HAVE_BUILD = os.path.isfile(os.path.join(BUILD, "release", package.DLL)) and os.path.isfile(os.path.join(BUILD, package.BUNDLE))


@unittest.skipUnless(HAVE_BUILD, "build the release DLL (tools\\build.py --release) and the shader bundle first")
class PackageTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="f45_pkg_")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def make(self):
        return package.make(os.path.join(self.tmp, "dist"))

    def test_contents(self):
        path = self.make()
        ver = package.version()
        self.assertEqual(os.path.basename(path), f"H3VR2-F45_Redux-{ver}.zip")
        with zipfile.ZipFile(path) as z:
            names = z.namelist()
            man = json.loads(z.read("manifest.json"))
        self.assertEqual(man["name"], "F45-Redux")
        self.assertEqual(man["version_number"], ver)
        self.assertNotIn("website_url", man)
        self.assertIn("F45Redux.dll", names)
        self.assertIn("f45redux_shaders.bundle", names)
        self.assertIn("README.md", names)
        self.assertIn("tools/extract_f45.py", names)
        self.assertFalse([n for n in names if "friendly" in n.lower()], names)
        self.assertIn("tools/f45x/source.py", names)
        for n in names:
            low = n.lower()
            self.assertFalse(low.startswith(("cache/", "notes/", "build/", "src/", "test/")) or "/cache/" in low, n)
            self.assertFalse(low.endswith((".pyc", ".f45t", ".f45c", ".bin", ".wav", ".png", ".jpg", ".cs", ".rsp")), n)
            self.assertNotIn("__pycache__", n)
            self.assertNotIn("tests/", n)
        self.assertNotIn("tools/package.py", names)
        self.assertNotIn("tools/install.py", names)
        self.assertNotIn("tools/build.py", names)
        # the built-in hand poses are inside the DLL (resources poses/<name>.json), not files of their own in the zip
        self.assertFalse([n for n in names if n.lower().startswith("poses/") or n.lower().endswith(".json") and n != "manifest.json"], names)
        with open(os.path.join(BUILD, "release", package.DLL), "rb") as f:
            dll = f.read()
        for p in sorted(os.listdir(os.path.join(_env.ROOT, "poses"))):
            if p.endswith(".json"):
                self.assertIn(("poses/" + p).encode(), dll, p)

    def test_reproducible(self):
        a = self.make()
        with open(a, "rb") as f:
            first = f.read()
        time.sleep(1.1)
        b = self.make()
        with open(b, "rb") as f:
            self.assertEqual(f.read(), first)

    def test_refuses_a_dll_older_than_the_sources(self):
        dll = os.path.join(BUILD, "release", package.DLL)
        st = os.stat(dll)
        try:
            os.utime(dll, (st.st_atime, st.st_mtime - 10 ** 6))
            with self.assertRaises(SystemExit) as e:
                self.make()
            self.assertIn("older than", str(e.exception))
        finally:
            os.utime(dll, ns=(st.st_atime_ns, st.st_mtime_ns))

    @unittest.skipUnless(_env.recomp(), "set F45_RECOMP to RETUBED's source (the folder with release\\modman.py)")
    def test_installs_with_retubeds_mod_manager(self):
        sys.path.insert(0, os.path.join(_env.recomp(), "release"))
        import modman
        path = self.make()
        # the zip's name is Author-Name-Version: the name has no hyphen of its own, so it parses as H3VR2, F45_Redux
        m = modman.THUNDERSTORE_NAME.match(os.path.splitext(os.path.basename(path))[0])
        self.assertTrue(m, path)
        self.assertEqual((m.group("author"), m.group("name"), m.group("version")), ("H3VR2", "F45_Redux", package.version()))
        dll = modman.read_dll(os.path.join(BUILD, "release", package.DLL))
        self.assertFalse(dll["first_game"], "the DLL refers to the FistVR namespace")
        self.assertEqual(dll["company"], "TimBuckrue")
        data = os.path.join(self.tmp, "recompdata")
        bep = os.path.join(data, "mods", "BepInEx")
        for sub in ("core", "plugins", "patchers", "config"):
            os.makedirs(os.path.join(bep, sub))
        # a copy installed by hand (install.py), with the same plugin GUID: the zip replaces it
        old = os.path.join(bep, "plugins", "F45Redux")
        os.makedirs(old)
        shutil.copyfile(os.path.join(BUILD, "release", package.DLL), os.path.join(old, package.DLL))
        r = modman.install(data, path)
        self.assertTrue(r["ok"], r)
        self.assertFalse(os.path.exists(old), "the hand-installed copy should be replaced")
        rows = [x for x in modman.list_mods(data) if x["kind"] == "bepinex"]
        self.assertEqual(len(rows), 1, rows)
        row = rows[0]
        self.assertEqual(row["name"], "F45-Redux")
        self.assertEqual(row["version"], package.version())
        self.assertEqual(row.get("author"), "TimBuckrue")
        self.assertEqual(row["problems"], [], row)            # not "made for H3VR", nothing else wrong
        self.assertNotIn("H3VR", row["state"])
        self.assertTrue(row["enabled"])
        folder = os.path.join(bep, "plugins", "H3VR2-F45-Redux")
        for n in (package.DLL, package.BUNDLE, "README.md", "manifest.json", os.path.join("tools", "extract_f45.py")):
            self.assertTrue(os.path.isfile(os.path.join(folder, n)), n)
        # the extractor in the installed copy writes where the plugin looks
        from f45x import source as SRC
        self.assertEqual(os.path.normcase(SRC.default_cache(os.path.join(folder, "tools"))),
                         os.path.normcase(os.path.join(bep, "cache", "F45Redux")))
        # installed again (an update): replaced in place, said as a reinstall
        r = modman.install(data, path)
        self.assertTrue(r["ok"], r)
        self.assertTrue(os.path.isdir(folder))
        self.assertIn("F45-Redux", " ".join(r["lines"]))
        self.assertNotIn("F45 Redux", " ".join(r["lines"]))
        print("\n  " + " | ".join(r["lines"]) + f"\n  row: {row['name']} {row['version']} by {row['author']}, "
              f"{row['file_count']} files, problems {row['problems']}")


if __name__ == "__main__":
    unittest.main()
