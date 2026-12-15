"""Finding H3VR (tools\\f45x\\source.py): made-up registry values, Steam libraries on several "drives" (folders in a
temporary directory), libraryfolders.vdf in both formats, appmanifest_450540.acf with its installdir, missing pieces."""
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tools"))
from f45x import source as SRC  # noqa: E402

HKCU = SRC.REGISTRY[0]
HKLM = SRC.REGISTRY[1]


def vdf_path(p):
    return p.replace("\\", "\\\\")


class FindTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="f45_find_")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.lines = []
        self.reg = {}

    # ---- the made-up PC
    def drive(self, letter):
        d = os.path.join(self.tmp, letter + "_drive")
        os.makedirs(d, exist_ok=True)
        return d

    def registry(self, key, value):
        return self.reg.get((key, value))

    def steam(self, root, libraries=(), old_format=False, apps=None):
        os.makedirs(os.path.join(root, "steamapps"), exist_ok=True)
        if old_format:
            body = "".join(f'\t"{i + 1}"\t\t"{vdf_path(p)}"\n' for i, p in enumerate(libraries))
            text = f'"LibraryFolders"\n{{\n\t"TimeNextStatsReport"\t\t"1"\n{body}}}\n'
        else:
            body = ""
            for i, p in enumerate([root] + list(libraries)):
                a = "".join(f'\t\t\t"{x}"\t\t"123"\n' for x in (apps or {}).get(p, ()))
                body += f'\t"{i}"\n\t{{\n\t\t"path"\t\t"{vdf_path(p)}"\n\t\t"label"\t\t""\n\t\t"apps"\n\t\t{{\n{a}\t\t}}\n\t}}\n'
            text = f'"libraryfolders"\n{{\n{body}}}\n'
        with open(os.path.join(root, "steamapps", "libraryfolders.vdf"), "w", encoding="utf-8") as f:
            f.write(text)

    def h3vr(self, lib, installdir="H3VR", acf=True, complete=True):
        d = os.path.join(lib, "steamapps", "common", installdir)
        os.makedirs(os.path.join(d, "h3vr_Data"), exist_ok=True)
        for n in SRC.NEEDED if complete else SRC.NEEDED[:1]:
            open(os.path.join(d, "h3vr_Data", n), "wb").close()
        if acf:
            with open(os.path.join(lib, "steamapps", "appmanifest_450540.acf"), "w", encoding="utf-8") as f:
                f.write(f'"AppState"\n{{\n\t"appid"\t\t"450540"\n\t"name"\t\t"Hot Dogs, Horseshoes & Hand Grenades"\n'
                        f'\t"buildid"\t\t"25002541"\n\t"installdir"\t\t"{installdir}"\n}}\n')
        return d

    def find(self, override=None, default=None, steam=True):
        return SRC.find_install(override, registry=self.registry, log=self.lines.append, steam=steam,
                                default_steam=default or os.path.join(self.tmp, "no_default_steam"))

    def assertFound(self, got, want):
        self.assertIsNotNone(got[0], "\n".join(self.lines) + "\n" + str(got[1]))
        self.assertEqual(os.path.normcase(os.path.normpath(got[0])), os.path.normcase(os.path.normpath(want)))

    # ---- the cases
    def test_app_id_is_h3vrs(self):
        self.assertEqual(SRC.H3VR_APPID, "450540")

    def test_steam_library_on_another_drive_from_hkcu(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        lib_e = self.drive("E")
        self.reg[HKCU] = steam.replace("\\", "/")              # Steam writes it with forward slashes
        self.steam(steam, [lib_e, d])
        want = self.h3vr(d)
        self.assertFound(self.find(), want)
        self.assertTrue(any("The registry says Steam is in" in x for x in self.lines))
        self.assertTrue(any("app manifest" in x for x in self.lines))

    def test_hklm_when_hkcu_is_missing(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        self.reg[HKLM] = steam
        self.steam(steam, [d])
        want = self.h3vr(d)
        self.assertFound(self.find(), want)

    def test_installdir_other_than_h3vr(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("F")
        self.reg[HKCU] = steam
        self.steam(steam, [d])
        want = self.h3vr(d, installdir="Hot Dogs Custom")
        self.assertFound(self.find(), want)

    def test_library_listing_the_app_is_searched_first(self):
        steam, d, e = os.path.join(self.drive("C"), "Steam"), self.drive("D"), self.drive("E")
        self.reg[HKCU] = steam
        self.steam(steam, [d, e], apps={e: ["450540"]})
        self.h3vr(d, complete=False)                            # a broken leftover on D
        want = self.h3vr(e)
        self.assertFound(self.find(), want)

    def test_old_vdf_format(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("G")
        self.reg[HKCU] = steam
        self.steam(steam, [d], old_format=True)
        want = self.h3vr(d)
        self.assertFound(self.find(), want)

    def test_no_app_manifest_but_the_standard_folder(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        self.reg[HKCU] = steam
        self.steam(steam, [d])
        want = self.h3vr(d, acf=False)
        self.assertFound(self.find(), want)

    def test_unplugged_library_is_skipped(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        gone = os.path.join(self.tmp, "Z_drive_unplugged")
        self.reg[HKCU] = steam
        self.steam(steam, [gone, d])
        want = self.h3vr(d)
        self.assertFound(self.find(), want)
        self.assertTrue(any("is not there" in x for x in self.lines))

    def test_no_registry_falls_back_to_the_standard_folder(self):
        steam = os.path.join(self.drive("C"), "Program Files (x86)", "Steam")
        self.steam(steam)
        want = self.h3vr(steam)
        self.assertFound(self.find(default=steam), want)
        self.assertTrue(any("does not say where Steam is" in x for x in self.lines))
        self.assertTrue(any("standard folder" in x for x in self.lines))

    def test_registry_names_a_missing_folder(self):
        self.reg[HKCU] = os.path.join(self.tmp, "deleted", "Steam")
        got = self.find()
        self.assertIsNone(got[0])
        self.assertTrue(any("does not exist" in x for x in self.lines))
        self.assertIn("Steam was not found", got[1])

    def test_no_library_list(self):
        steam = os.path.join(self.drive("C"), "Steam")
        os.makedirs(steam)
        self.reg[HKCU] = steam
        want = self.h3vr(steam)
        self.assertFound(self.find(), want)
        self.assertTrue(any("library list is not in" in x for x in self.lines))

    def test_incomplete_install_is_not_taken(self):
        steam = os.path.join(self.drive("C"), "Steam")
        self.reg[HKCU] = steam
        self.steam(steam)
        self.h3vr(steam, complete=False)
        got = self.find()
        self.assertIsNone(got[0])
        self.assertTrue(any("not a complete H3VR install" in x for x in self.lines))
        self.assertIn("not in any of Steam's libraries", got[1])

    def test_not_installed_anywhere(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        self.reg[HKCU] = steam
        self.steam(steam, [d])
        got = self.find()
        self.assertIsNone(got[0])
        self.assertIn(os.path.join(d, "steamapps", "common", "H3VR"), got[1])

    def test_setting_wins(self):
        steam, d = os.path.join(self.drive("C"), "Steam"), self.drive("D")
        self.reg[HKCU] = steam
        self.steam(steam)
        self.h3vr(steam)
        mine = self.h3vr(d, installdir="My H3VR", acf=False)
        self.assertFound(self.find(override=mine), mine)
        self.assertFound(self.find(override='"' + os.path.join(mine, "h3vr_Data") + '"'), mine)
        self.assertFound(self.find(override=os.path.join(mine, "h3vr.exe")), mine)

    def test_wrong_setting_falls_back_to_steam(self):
        steam = os.path.join(self.drive("C"), "Steam")
        self.reg[HKCU] = steam
        self.steam(steam)
        want = self.h3vr(steam)
        self.assertFound(self.find(override=os.path.join(self.tmp, "wrong")), want)
        self.assertTrue(any("is not an H3VR install" in x and "Looking in Steam instead" in x for x in self.lines))

    def test_wrong_setting_without_steam(self):
        got = self.find(override=os.path.join(self.tmp, "wrong"), steam=False)
        self.assertIsNone(got[0])

    def test_vdf_parser(self):
        v = SRC.parse_vdf('"a"\n{\n "Path" "D:\\\\Steam \\"Lib\\""\n "b" { "c" "1" }\n}\n')
        self.assertEqual(v, {"a": {"path": 'D:\\Steam "Lib"', "b": {"c": "1"}}})
        self.assertEqual(SRC.parse_vdf('"a" { "b" "1" '), {"a": {"b": "1"}})     # cut short: what was read
        self.assertEqual(SRC.parse_vdf(""), {})


if __name__ == "__main__":
    unittest.main()
