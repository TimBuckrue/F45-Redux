"""The plugin's cache handling, progress relay, and old-name migration (src\\CacheStore.cs, src\\ProgressRelay.cs,
src\\Rename.cs), compiled with SetupTest.cs on RETUBED's compiler and run on its .NET, outside the game. Needs
F45_RETUBED (see _env.py)."""
import os
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _env  # noqa: E402


@unittest.skipUnless(_env.retubed(), "set F45_RETUBED to a RETUBED folder that has been set up once")
class SetupTest(unittest.TestCase):
    def test_cache_store_and_relay(self):
        tmp = tempfile.mkdtemp(prefix="f45_setup_")
        self.addCleanup(shutil.rmtree, tmp, True)
        dotnet, dll, env = _env.compile_cs(os.path.join(_env.HERE, "SetupTest.cs"),
                                           ("CacheStore.cs", "ProgressRelay.cs", "Converter.cs", "CacheModel.cs", "Rename.cs", "TileText.cs"), tmp)
        t = subprocess.run([dotnet, dll, os.path.join(tmp, "scratch")], capture_output=True, encoding="utf-8",
                           errors="replace", env=env)
        print(t.stdout)
        self.assertEqual(t.returncode, 0, t.stdout + t.stderr)
        self.assertIn("0 failed", t.stdout)


if __name__ == "__main__":
    unittest.main()
