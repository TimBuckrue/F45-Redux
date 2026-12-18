"""The extractor as the plugin runs it: on RETUBED's own Python (F45_PYTHON or F45_RETUBED, see _env.py), with the
plugin's arguments (-E -s -u -X utf8 ... --progress --no-previews). Its imports, the "@@F45" lines for H3VR not
found, the lock, and stopping with the game. With H3VR installed, the last test starts a real conversion and checks
that it stops within seconds of its parent process."""
import ctypes
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _env  # noqa: E402

TOOLS = os.path.join(_env.ROOT, "tools")
SCRIPT = os.path.join(TOOLS, "extract_f45.py")


@unittest.skipUnless(_env.python(), "set F45_PYTHON or F45_RETUBED (see _env.py)")
class ExtractorTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="f45_extract_")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.out = os.path.join(self.tmp, "cache", "F45Redux.new-1")

    def run_x(self, *args, timeout=120):
        cmd = [_env.python(), "-E", "-s", "-B", "-u", "-X", "utf8", SCRIPT, "--out", self.out, "--progress", "--no-previews"] + list(args)
        r = subprocess.run(cmd, capture_output=True, encoding="utf-8", errors="replace", timeout=timeout, cwd=TOOLS)
        lines = r.stdout.splitlines()
        return r.returncode, [ln[6:] for ln in lines if ln.startswith("@@F45 ")], r.stdout + r.stderr

    def test_every_module_imports_on_retubeds_python(self):
        code = ("import sys, pkgutil, importlib; sys.path.insert(0, sys.argv[1]); import f45x; "
                "names = [m.name for m in pkgutil.iter_modules(f45x.__path__)]; "
                "[importlib.import_module('f45x.' + n) for n in names if n != 'crunch_worker']; "
                "import texture2ddecoder, etcpak, UnityPy, PIL; print('imported', len(names))")
        r = subprocess.run([_env.python(), "-E", "-s", "-c", code, TOOLS], capture_output=True, encoding="utf-8", errors="replace")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("imported", r.stdout)

    def test_h3vr_not_found(self):
        code, said, text = self.run_x("--no-lock", "--no-steam")
        self.assertEqual(code, 2, text)
        self.assertEqual(said[0], "say Looking for H3VR.")
        self.assertTrue(said[-1].startswith("fail H3VR was not found"), said)

    def test_wrong_folder_in_the_settings(self):
        code, said, text = self.run_x("--no-lock", "--no-steam", "--h3vr", os.path.join(self.tmp, "not H3VR"))
        self.assertEqual(code, 2, text)
        self.assertTrue(any("is not an H3VR install" in s for s in said), said)

    def test_the_game_holds_the_lock(self):
        os.makedirs(os.path.dirname(self.out), exist_ok=True)
        k = ctypes.windll.kernel32
        k.CreateFileW.restype = ctypes.c_void_p
        h = k.CreateFileW(self.out + ".lock", 0xC0000000, 0, None, 4, 0x80, None)   # unshared, as FileShare.None
        self.assertNotEqual(h, ctypes.c_void_p(-1).value)
        try:
            code, said, text = self.run_x("--no-steam")
        finally:
            k.CloseHandle(ctypes.c_void_p(h))
        self.assertEqual(code, 7, text)
        self.assertTrue(said[-1].startswith("fail another program"), said)

    def test_stops_with_the_game(self):
        sys.path.insert(0, TOOLS)
        from f45x import source as SRC
        install, _ = SRC.find_install(None, log=lambda m: None)
        if not install:
            self.skipTest("H3VR is not installed here")
        parent = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(4)"])
        t0 = time.time()
        code, said, text = self.run_x("--no-lock", "--parent-pid", str(parent.pid), timeout=60)
        parent.wait()
        self.assertEqual(code, 5, text)
        self.assertLess(time.time() - t0, 20, "it should stop within seconds of the game")
        self.assertTrue(any(s.startswith("stage ") for s in said), said)
        # 4.3.1: each stage is also a counted step, for the Hub's tile
        self.assertIn("step 1 10 checking H3VR's files", said)


if __name__ == "__main__":
    unittest.main()
