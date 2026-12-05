"""Offline staging/upgrade tests; optional release inputs are read, never modified."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import zipfile

import rimworld_installation as installation
import rimworld_port17 as port

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("prepare_rimworld17", ROOT / "Prepare-RimWorld17.py")
prepare = importlib.util.module_from_spec(spec)
spec.loader.exec_module(prepare)
INPUTS = ("RIMWORLD17_TEST_GAME", "RIMWORLD17_TEST_RIMAPI_ZIP", "RIMWORLD17_TEST_HARMONY_ZIP")


def snapshot(folder):
    return {f.relative_to(folder).as_posix(): hashlib.sha256(f.read_bytes()).hexdigest()
            for f in folder.rglob("*") if f.is_file()}


class PreparationTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.game = self.root / "Игры/RimWorld"
        self.profile = self.root / "Player/RimWorld profile"
        self.stage = self.root / "Prepared"
        self.game.mkdir(parents=True)
        patch = mock.patch.object(port, "_profile", return_value=self.profile)
        patch.start()
        self.addCleanup(patch.stop)

    def test_proposed_profile_never_disables_an_extra_mod_or_discards_unknown_settings(self):
        config = self.profile / "Config"
        config.mkdir(parents=True)
        settings = config / "Mod_RIMAPI_RIMAPI_Mod.xml"
        settings.write_text('<SettingsBlock><ModSettings Class="RIMAPI.RIMAPI_Settings"><custom>keep</custom>'
                            '<serverPort>9000</serverPort></ModSettings></SettingsBlock>')
        mods = config / "ModsConfig.xml"
        mods.write_text('<ModsConfigData><activeMods><li>private.other</li></activeMods></ModsConfigData>')
        before = snapshot(config)
        with self.assertRaisesRegex(ValueError, "Extra active"):
            prepare.propose(self.profile, self.stage)
        self.assertEqual(snapshot(config), before)
        self.assertFalse(self.stage.exists())
        mods.write_text('<ModsConfigData><activeMods/><untouched>yes</untouched></ModsConfigData>')
        before = snapshot(config)
        prepare.propose(self.profile, self.stage)
        self.assertEqual(snapshot(config), before)
        self.assertEqual(port._xml(self.stage / mods.name).findtext("untouched"), "yes")
        values = port._xml(self.stage / settings.name).find("ModSettings")
        self.assertEqual(values.findtext("custom"), "keep")
        self.assertEqual(values.findtext("serverPort"), "8765")

    def test_archive_mismatch_before_extracting_any_member(self):
        archive = self.root / "wrong.zip"
        with zipfile.ZipFile(archive, "w") as stream:
            stream.writestr("RIMAPI/file", b"substitution")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            prepare.unpack(archive, self.stage / "RIMAPI", prepare.RIMAPI_ZIP, "RIMAPI/")
        self.assertFalse(self.stage.exists())

    @unittest.skipUnless(all(os.environ.get(key) for key in INPUTS), "provide optional read-only release inputs")
    def test_exact_public_archives_fresh_upgrade_and_source_powershell(self):
        original, rimapi, harmony = (Path(os.environ[key]) for key in INPUTS)
        names = [*port.GAME_FILES, *installation.CORE17, "Version.txt"]
        names += [f"Data/{folder}/About/About.xml" for folder in ("Core", "Royalty", "Ideology", "Biotech", "Anomaly")]
        for name in names:
            target = self.game / name
            target.parent.mkdir(exist_ok=True, parents=True)
            shutil.copyfile(original / name, target)
        # Fresh, not a copied developer profile. Nothing here starts the engine.
        original_game = snapshot(self.game)
        with self.assertRaises(installation.UnsupportedGameError):
            installation.setup_target(self.game)
        prepare.prepare(self.game, rimapi, harmony, self.stage)
        self.assertEqual(original_game, snapshot(self.game))
        self.assertFalse(self.profile.exists())
        with self.assertRaisesRegex(ValueError, "NEW staging"):
            prepare.prepare(self.game, rimapi, harmony, self.stage)
        self.assertEqual(set(snapshot(self.stage / "Mods/Harmony")), prepare.HARMONY_FILES)
        self.assertEqual(len(snapshot(self.stage / "Mods/RIMAPI")), 31)
        self.assertEqual(snapshot(self.stage / "Mods/RIMAPI")["1.7/Assemblies/RIMAPI.dll"],
                         "45ca12e32fa9f683b506cf660352cc4b26d2514c9bed7b6e9d2d4957708ebb1e")
        # The documented, explicit placement. No real Mods or Config is a destination.
        shutil.copytree(self.stage / "Mods", self.game / "Mods")
        shutil.copytree(self.stage / "Proposed-Config", self.profile / "Config")
        before_game = snapshot(self.game)
        before_profile = snapshot(self.profile)
        self.assertEqual(installation.setup_target(self.game / "RimWorld.exe").mode, "1.7")
        with self.assertRaises(installation.UnsupportedGameError):
            installation.require_game_path(str(self.game))
        self.run_source_installer()
        self.assertEqual(before_game, snapshot(self.game))
        self.assertEqual(before_profile, snapshot(self.profile))
        (self.game / "Data/ForeignDLC").mkdir()
        with self.assertRaisesRegex(installation.UnsupportedGameError, "other installed DLC"):
            installation.setup_target(self.game)

    def run_source_installer(self):
        # The actual PS and its selection/configuration helper are exercised twice. A tiny pip/model
        # stub replaces the expensive/offline actions. Only the test game/profile copies are visible.
        package = self.root / "source app"
        package.mkdir()
        for name in ("Install.ps1", "rimworld_installation.py", "rimworld_port17.py", "VERSION",
                     *(module.name for module in ROOT.glob("rimworld17_*.py"))):
            shutil.copyfile(ROOT / name, package / name)
        (package / "requirements.txt").touch()
        (package / "laya_runtime.py").write_text('from pathlib import Path\nPath(__file__).with_suffix(".called").touch()')
        shim = self.root / "offline"
        shim.mkdir()
        (shim / "pip.py").write_text('from pathlib import Path\nPath(__file__).with_suffix(".called").touch()')
        (shim / "sitecustomize.py").write_text('import os,sys\nfrom pathlib import Path\nsys.path.insert(0, os.environ["FIXTURE_APP"])\n'
                                                'import rimworld_port17 as p\np._profile = lambda: Path(os.environ["FIXTURE_PROFILE"])\n'
                                                'import rimworld_installation as ri\nri._registry_paths = lambda: ([], [])\n')
        env = dict(os.environ, PYTHONPATH=str(shim), PIP_NO_INDEX="1", FIXTURE_APP=str(package),
                   FIXTURE_PROFILE=str(self.profile), PYTHONDONTWRITEBYTECODE="1")
        env.update({"ProgramFiles": str(self.root / "unused"), "ProgramFiles(x86)": str(self.root / "unused32")})
        subprocess.run([sys.executable, "-B", "-m", "venv", "--without-pip", str(package / ".venv")], check=True)
        config = package / "rimworld-autopilot.json"
        previous = '{"device":"cpu","api_url":"http://localhost:9000","interval":23,"custom":"preserve"}'
        config.write_text(previous)
        command = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(package / "Install.ps1"),
                   "-RimWorldPath", str(self.game)]
        for n in range(2):
            result = subprocess.run(command, cwd=package, env=env, capture_output=True, timeout=30)
            self.assertEqual(result.returncode, 0, (result.stderr + result.stdout).decode(errors="replace"))
            self.assertEqual(len(list(package.glob("*.bak"))), 1)
        self.assertEqual(next(package.glob("*.bak")).read_text(), previous)
        self.assertTrue((shim / "pip.called").exists())
        self.assertTrue((package / "laya_runtime.called").exists())
        final = json.loads(config.read_text(encoding="utf-8"))
        self.assertEqual((final["device"], final["custom"], final["interval"]), ("cpu", "preserve", 23))
        self.assertEqual(final["api_url"], installation.PUBLIC_API)
        self.assertEqual(final["rimworld_path"], str(self.game))


if __name__ == "__main__":
    unittest.main()
