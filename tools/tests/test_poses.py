"""The built-in hand poses (poses\\*.json): every file passes tools\\build.py's check, the six expected are there, and the
check refuses what the plugin would refuse (a bad name, bad JSON, another format, no hand, an unknown bone, a rotation
that is not unit length)."""
import json
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _env  # noqa: E402

sys.path.insert(0, os.path.join(_env.ROOT, "tools"))
import build  # noqa: E402

EXPECTED = {"ClayPotLarge_Body", "ClayPotSmall_Body", "ClayPotLarge_Rim", "ClayPotSmall_Rim", "TacticalFlashlight_Grip", "KlashLight_Grip"}


class PosesTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="f45_poses_")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def test_the_built_in_poses(self):
        files = {os.path.splitext(n)[0] for n in os.listdir(build.POSES) if n.endswith(".json")}
        self.assertEqual(files, EXPECTED)
        for n in sorted(files):
            p = os.path.join(build.POSES, n + ".json")
            self.assertIsNone(build.check_pose(p), n)
            with open(p, encoding="utf-8") as f:
                d = json.load(f)
            self.assertNotIn("notes", d, n)
            self.assertEqual(d["format"], 1, n)
        # the rims' files have the left hand only (the plugin mirrors the right across the grab point's local z plane)
        for n in ("ClayPotLarge_Rim", "ClayPotSmall_Rim"):
            with open(os.path.join(build.POSES, n + ".json"), encoding="utf-8") as f:
                d = json.load(f)
            self.assertIn("left", d, n)
            self.assertNotIn("right", d, n)
        self.assertEqual([r for _, r in build.poses()], sorted("poses/" + n + ".json" for n in EXPECTED))

    def bad(self, name, data):
        p = os.path.join(self.tmp, name)
        with open(p, "w", encoding="utf-8") as f:
            f.write(data if isinstance(data, str) else json.dumps(data))
        return build.check_pose(p)

    def test_refused(self):
        hand = {"hold": {"position": [0, 0, 0], "rotation": [0, 0, 0, 1]}, "bones": {"IndexProximal": {"rotation": [0, 0, 0, 1]}}}
        self.assertIsNone(self.bad("X_Grip.json", {"format": 1, "right": hand}))
        self.assertIn("name", self.bad("X_RimGrip.json", {"format": 1, "right": hand}))
        self.assertIn("JSON", self.bad("X_Grip.json", "{not json"))
        self.assertIn("format", self.bad("X_Grip.json", {"format": 2, "right": hand}))
        self.assertIn("neither", self.bad("X_Grip.json", {"format": 1}))
        self.assertIn("Pinky", self.bad("X_Grip.json", {"format": 1, "left": dict(hand, bones={"Pinky": {"rotation": [0, 0, 0, 1]}})}))
        self.assertIn("unit", self.bad("X_Grip.json", {"format": 1, "right": dict(hand, hold={"position": [0, 0, 0], "rotation": [0, 0, 0, 1.2]})}))
        self.assertIn("hold", self.bad("X_Body.json", {"format": 1, "right": {"bones": {}}}))
        self.assertIn("wrist", self.bad("X_Grip.json", {"format": 1, "right": dict(hand, bones={"Wrist": {"rotation": [0, 0, 0, 1]}})}))
        self.assertIn("m away", self.bad("X_Grip.json", {"format": 1, "right": dict(hand, hold={"position": [0, 0, 3], "rotation": [0, 0, 0, 1]})}))


if __name__ == "__main__":
    unittest.main()
