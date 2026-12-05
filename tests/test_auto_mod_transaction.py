"""No game, network, shell process lookup or normal profile: exercise the real Windows file transaction."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock

import rimworld17_install as install
import rimworld17_packages as packages
import rimworld17_transaction as tx
import rimworld_installation as base
import rimworld_port17 as port


def sha(data):
    return hashlib.sha256(data).hexdigest()


def put(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def tree(path):
    if not path.exists():
        return None
    return {p.relative_to(path).as_posix(): None if p.is_dir() else p.read_bytes() for p in path.rglob("*")}


def pin(records):
    return len(records), sha("".join(f"{name}\0{sha(data)}\n" for name, data in sorted(records.items())).encode())


@unittest.skipUnless(os.name == "nt", "The ordinary 1.7 transaction is Windows-only")
class AutoModTransactionTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.game = self.root / "lib/steamapps/common/RimWorld"
        self.profile = self.root / "LocalLow/Ludeon Studios/RimWorld by Ludeon Studios"
        self.config = self.profile / "Config"
        self.backup_root = self.root / "backup"
        self.temp = self.root / "private temp"
        self.temp.mkdir()
        self.mods = self.game / "Mods"
        put(self.game / "Version.txt", port.VERSION.encode())
        for folder, package in zip(("Core", "Royalty", "Ideology", "Biotech", "Anomaly"), port.ACTIVE_IDS[1:-1]):
            put(self.game / "Data" / folder / "About/About.xml",
                f"<ModMetaData><packageId>{package}</packageId></ModMetaData>".encode())
        for rel in base.CORE17:
            path = self.game / rel
            if not path.exists():
                put(path, b"fixture core")
        game_pins = {}
        for name in port.GAME_FILES:
            data = name.encode()
            put(self.game / name, data)
            game_pins[name] = sha(data)
        self.new = {name: {"About/About.xml": f"<ModMetaData><packageId>{package}</packageId></ModMetaData>".encode(),
                           f"1.7/Assemblies/{name}.dll": ("new " + name).encode()}
                    for name, package in (("Harmony", port.ACTIVE_IDS[0]), ("RIMAPI", port.ACTIVE_IDS[-1]))}
        self.old = {name: {"About/About.xml": self.new[name]["About/About.xml"],
                           f"1.6/Assemblies/{name}.dll": ("old " + name).encode()} for name in self.new}
        self.patch(mock.patch.dict(base.CORE17, {k: sha((self.game / k).read_bytes()) for k in base.CORE17}, clear=True))
        self.patch(mock.patch.dict(port.GAME_FILES, game_pins, clear=True))
        self.patch(mock.patch.dict(port.PACKAGES, {k: pin(v) for k, v in self.new.items()}, clear=True))
        self.patch(mock.patch.dict(install.LEGACY, {k: {pin(v)} for k, v in self.old.items()}, clear=True))
        self.patch(mock.patch.object(port, "_profile", return_value=self.profile))
        self.patch(mock.patch.object(base, "_registry_paths", return_value=([self.root / "Steam"], [])))
        self.patch(mock.patch.dict(os.environ, {"TEMP": str(self.temp), "TMP": str(self.temp),
                                               "ProgramFiles": str(self.root / "programs"),
                                               "ProgramFiles(x86)": str(self.root / "programs")}))
        self.images = self.patch(mock.patch.object(tx, "_process_names", return_value=[]))
        self.stage = self.patch(mock.patch.object(packages, "stage_packages", side_effect=self.acquire))

    def patch(self, patcher):
        result = patcher.start()
        self.addCleanup(patcher.stop)
        return result

    def acquire(self, destination, names, *, bundled=None, progress=None):
        self.assertTrue(destination.is_relative_to(self.temp))
        self.assertEqual(list(destination.iterdir()), [])
        for name in names:
            for rel, data in self.new[name].items():
                put(destination / name / rel, data)

    def install(self, plan=None, **extra):
        if plan is None:
            plan = install.inspect_mods(self.game)
        return install.install_mods(self.game, expected_token=plan["token"], backup_root=self.backup_root, **extra)

    def upgrade(self):
        for name, files in self.old.items():
            for rel, data in files.items():
                put(self.mods / name / rel, data)
        put(self.config / "ModsConfig.xml", b'<ModsConfigData><activeMods><li>ludeon.rimworld</li></activeMods>'
            b'<extension key="keep">preserve</extension></ModsConfigData>')

    def test_fresh_missing_profile_dated_backup_undo_noop_and_progress(self):
        initial = tree(self.game)
        plan = install.inspect_mods(self.game / port.GAME_EXE)
        self.assertEqual(plan["changes"], ["Mods/Harmony", "Mods/RIMAPI", *["Config/" + f for f in install.XML]])
        self.assertEqual(tree(self.game), initial)
        self.assertFalse(self.profile.exists())
        self.assertFalse(self.backup_root.exists())
        notices = []
        result = self.install(plan, progress=notices.append)
        self.assertTrue(result["ready"])
        self.assertEqual(result["changed"], plan["changes"])
        backup = Path(result["backup"])
        self.assertEqual(backup.parent, self.backup_root)
        self.assertRegex(backup.name, r"^RimWorld-1\.7-\d{8}T\d+Z-")
        doc = json.loads((backup / "manifest.json").read_bytes())
        self.assertTrue(all(row["before"] is None for row in doc["targets"].values()))
        self.assertIn(str(self.profile), doc["previously_absent_directories"])
        self.assertTrue((backup / "RESTORE.txt").is_file())
        self.assertTrue((backup / "COMPLETE.txt").is_file())
        self.assertTrue(notices)
        self.assertEqual(base.setup_target(self.game).mode, "1.7")
        self.assertEqual(install.inspect_mods(self.game)["changes"], [])
        before = tree(self.root)
        with mock.patch.object(base, "setup_target", wraps=base.setup_target) as verify:
            self.assertEqual(self.install(), {"ready": True, "backup": None, "changed": []})
            verify.assert_called_once()
        self.assertEqual(tree(self.root), before)
        self.stage.assert_called_once()

    def test_upgrade_only_requested_targets_preserve_unrelated_and_ready_xml_bytes(self):
        self.upgrade()
        for rel in ("Saves/test.rws", "Config/Prefs.xml", "Config/KeyPrefs.xml"):
            put(self.profile / rel, b"never change")
        put(self.mods / "Unrelated/notes", b"unrelated")
        shutil.rmtree(self.mods / "Harmony")
        for rel, data in self.new["Harmony"].items():
            put(self.mods / "Harmony" / rel, data)
        original = tree(self.mods / "RIMAPI")
        put(self.config / install.XML[1], b'<SettingsBlock><!-- keep exact --><ModSettings Class="RIMAPI.RIMAPI_Settings">'
            b'<serverIP>127.0.0.1</serverIP><serverPort>8765</serverPort><enableCaching>false</enableCaching>'
            b'<other>old</other></ModSettings></SettingsBlock>\r\n')
        ready_xml = (self.config / install.XML[1]).read_bytes()
        xml_old = (self.config / install.XML[0]).read_bytes()
        result = self.install()
        self.assertEqual(result["changed"], ["Mods/RIMAPI", "Config/ModsConfig.xml"])
        self.assertEqual(self.stage.call_args.args[1], ["RIMAPI"])
        backup = Path(result["backup"])
        self.assertEqual(tree(backup / "original/Mods/RIMAPI"), original)
        self.assertEqual((backup / "original/Config" / install.XML[0]).read_bytes(), xml_old)
        self.assertFalse((backup / "original/Config" / install.XML[1]).exists())
        self.assertIn(b'<extension key="keep">preserve</extension>', (self.config / install.XML[0]).read_bytes())
        self.assertEqual((self.config / install.XML[1]).read_bytes(), ready_xml)
        self.assertEqual((self.mods / "Unrelated/notes").read_bytes(), b"unrelated")
        for rel in ("Saves/test.rws", "Config/Prefs.xml", "Config/KeyPrefs.xml"):
            self.assertEqual((self.profile / rel).read_bytes(), b"never change")

    def test_tampered_acquisition_or_cancel_before_commit_writes_no_live_or_backup(self):
        initial = tree(self.game)
        self.stage.side_effect = lambda d, names, **kw: [put(d / n / "bad", b"bad") for n in names]
        with self.assertRaisesRegex(ValueError, "pinned"):
            self.install()
        self.stage.side_effect = self.acquire
        with self.assertRaisesRegex(ValueError, "cancelled"):
            self.install(progress=mock.Mock(side_effect=ValueError("cancelled")))
        self.assertEqual(tree(self.game), initial)
        self.assertFalse(self.profile.exists())
        self.assertFalse(self.backup_root.exists())
        self.assertEqual(list(self.temp.iterdir()), [])

    def test_running_either_exe_without_listener_and_competing_mutex(self):
        plan = install.inspect_mods(self.game)
        for name in ("RIMWORLD.EXE", "RimWorldWin64.exe"):
            self.images.return_value = [name]
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "Close RimWorld"):
                self.install(plan)
        self.images.return_value = []
        with tx.mutexes(self.profile), self.assertRaisesRegex(ValueError, "in progress"):
            self.install(plan)
        self.stage.assert_not_called()
        self.assertFalse(self.backup_root.exists())

    def test_acquisition_race_uses_last_moment_plan_and_preserves_the_external_change(self):
        self.upgrade()
        old_mods = tree(self.mods)
        def change(destination, names, **kwargs):
            self.acquire(destination, names, **kwargs)
            put(self.config / install.XML[0], b"<ModsConfigData><new>external change</new></ModsConfigData>")
        self.stage.side_effect = change
        with self.assertRaisesRegex(ValueError, "changed"):
            self.install()
        self.assertEqual(tree(self.mods), old_mods)
        self.assertIn(b"external change", (self.config / install.XML[0]).read_bytes())
        self.assertFalse(self.backup_root.exists())

    def test_locked_target_after_first_rename_rolls_back_all_prior_replacements(self):
        self.upgrade()
        initial_game, initial_profile = tree(self.game), tree(self.profile)
        locked = self.config / install.XML[0]
        # On Windows this normal open lacks FILE_SHARE_DELETE: the previous mods have been
        # installed, but the real XML rename fails with a sharing violation.
        with locked.open("rb"), self.assertRaisesRegex(RuntimeError, "undone"):
            self.install()
        self.assertEqual(tree(self.game), initial_game)
        self.assertEqual(tree(self.profile), initial_profile)
        backup, = self.backup_root.iterdir()
        self.assertTrue((backup / "ROLLED-BACK.txt").is_file())
        self.assertEqual(tree(backup / "original/Mods/Harmony"), tree(self.mods / "Harmony"))

    def test_failed_final_readback_undoes_new_targets_and_new_parents(self):
        before = tree(self.game)
        with mock.patch.object(port, "_validate_installed", side_effect=ValueError("forced readback rejection")), \
                self.assertRaisesRegex(RuntimeError, "readback rejection"):
            self.install()
        self.assertEqual(tree(self.game), before)
        self.assertFalse(self.profile.parent.parent.exists())
        backup, = self.backup_root.iterdir()
        self.assertTrue((backup / "ROLLED-BACK.txt").is_file())
        self.assertFalse((backup / "VERIFIED.txt").exists())

    def test_last_incoming_copy_rechecks_all_four_targets_and_does_not_overwrite_external_xml(self):
        self.upgrade()
        unchanged = tree(self.mods)
        raced = self.config / install.XML[0]
        external = b"<ModsConfigData><external>keep</external></ModsConfigData>"
        clone = tx._clone

        def edit_after_copy(source, dest, state):
            clone(source, dest, state)
            if dest.parent.name == "incoming" and dest.name == install.XML[1]:
                raced.write_bytes(external)

        with mock.patch.object(tx, "_clone", side_effect=edit_after_copy), self.assertRaisesRegex(RuntimeError, "changed at commit"):
            self.install()
        self.assertEqual(tree(self.mods), unchanged)
        self.assertEqual(raced.read_bytes(), external)
        self.assertFalse((self.game / tx.MARK).exists())
        self.assertFalse((self.profile / tx.MARK).exists())

    def test_completed_looking_but_marked_game_is_not_admitted_to_public_launch_or_setup(self):
        self.install()
        for root in (self.profile, self.game):
            marker = root / tx.MARK
            put(marker, b'{"backup":"interrupted"}')
            with self.subTest(root=root), self.assertRaisesRegex(ValueError, "Incomplete or active"):
                base.setup_target(self.game)
            with self.assertRaisesRegex(ValueError, "Incomplete or active"):
                base.require_launch_path(str(self.game))
            with self.assertRaisesRegex(ValueError, "Incomplete or active"):
                install.inspect_mods(self.game)
            marker.unlink()

    def test_mark_of_the_web_is_backed_up_but_an_unknown_named_stream_is_never_replaced(self):
        self.upgrade()
        dll = self.mods / "RIMAPI/1.6/Assemblies/RIMAPI.dll"
        data = b"[ZoneTransfer]\r\nZoneId=3\r\n"
        try:
            Path(str(dll) + ":Zone.Identifier").write_bytes(data)
        except OSError:
            self.skipTest("The private test filesystem does not support NTFS streams")
        unknown = Path(str(dll) + ":not-an-ordinary-stream")
        unknown.write_bytes(b"keep")
        with self.assertRaisesRegex(ValueError, "Unrecognized named stream"):
            install.inspect_mods(self.game)
        self.assertFalse(self.backup_root.exists())
        unknown.unlink()
        backup = Path(self.install()["backup"])
        saved = backup / "original/Mods/RIMAPI/1.6/Assemblies/RIMAPI.dll"
        self.assertEqual(Path(str(saved) + ":Zone.Identifier").read_bytes(), data)
        doc = json.loads((backup / "manifest.json").read_bytes())
        self.assertEqual(doc["targets"]["Mods/RIMAPI"]["before"]["zone_identifiers"]["1.6/Assemblies/RIMAPI.dll"], sha(data))

    def test_refuse_modified_unknown_directory_extra_active_and_unverified_dlc(self):
        self.upgrade()
        file = self.mods / "Harmony/1.6/Assemblies/Harmony.dll"
        orig = file.read_bytes()
        file.write_bytes(b"foreign")
        with self.assertRaisesRegex(ValueError, "Unrecognized"):
            install.inspect_mods(self.game)
        file.write_bytes(orig)
        put(self.config / install.XML[0], b"<ModsConfigData><activeMods><li>other.mod</li></activeMods></ModsConfigData>")
        with self.assertRaisesRegex(ValueError, "Extra active"):
            install.inspect_mods(self.game)
        put(self.game / "Data/Odyssey/About/About.xml", b"<ModMetaData/>")
        with self.assertRaisesRegex(ValueError, "DLC"):
            install.inspect_mods(self.game)
        self.stage.assert_not_called()
        self.assertFalse(self.backup_root.exists())

    def test_duplicate_in_another_registered_workshop_or_local_mod_is_refused(self):
        other = self.root / "another library"
        vdf = ('"libraryfolders" { "0" { "path" "' + str(other).replace('\\', '\\\\') + '" } }').encode()
        put(self.root / "Steam/steamapps/libraryfolders.vdf", vdf)
        for folder in (other / "steamapps/workshop/content/294100/123", self.mods / "renamed"):
            p = folder / "About/About.xml"
            put(p, self.new["Harmony"]["About/About.xml"])
            with self.subTest(folder=folder), self.assertRaisesRegex(ValueError, "Duplicate active mod ID"):
                install.inspect_mods(self.game)
            p.unlink()
        self.assertFalse(self.backup_root.exists())

    def test_backup_stage_junctions_unsafe_overlap_hardlink_and_stale_marker_refused(self):
        self.upgrade()
        plan = install.inspect_mods(self.game)
        original_backup = self.backup_root
        for unsafe in (self.game, self.profile / "Saves", self.root, self.game / "Mods" / ".." / "Backup"):
            self.backup_root = unsafe
            with self.subTest(unsafe=unsafe), self.assertRaises(ValueError):
                self.install(plan)
        self.backup_root = original_backup
        external = self.root / "external"
        external.mkdir()
        linked = self.root / "alias"
        # Directory junctions work without Developer Mode or elevation.
        subprocess.run([os.environ["COMSPEC"], "/d", "/c", "mklink", "/J", str(linked), str(external)],
                       check=True, capture_output=True)
        self.addCleanup(lambda: linked.rmdir() if os.path.lexists(linked) else None)
        self.backup_root = linked / "backups"
        with self.assertRaisesRegex(ValueError, "redirected"):
            self.install(plan)
        self.backup_root = original_backup
        with mock.patch.dict(os.environ, {"TEMP": str(linked)}), self.assertRaisesRegex(ValueError, "redirected"):
            self.install(plan)
        self.assertEqual(list(external.iterdir()), [])
        test_file = self.mods / "RIMAPI/1.6/Assemblies/RIMAPI.dll"
        os.link(test_file, external / "hard")
        with self.assertRaisesRegex(ValueError, "linked"):
            install.inspect_mods(self.game)
        (external / "hard").unlink()
        put(self.game / tx.MARK, b'{"backup":"previous incomplete installation"}')
        with self.assertRaisesRegex(ValueError, "Incomplete or active"):
            install.inspect_mods(self.game)
        self.stage.assert_not_called()
        self.assertFalse(self.backup_root.exists())
