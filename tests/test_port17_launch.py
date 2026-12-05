"""Read-only port admission through the actual public control center and setup."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

import rimworld_installation as installation
import rimworld_port17 as port
from laya_gui import app, setup_app


class Port17LaunchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.game = root / "steamapps/common/RimWorld"
        self.profile = root / "ordinary profile"
        self.config = self.profile / "Config"
        self.config.mkdir(parents=True)
        self.url = "http://localhost:8765"
        self.settings = self.config / "Mod_RIMAPI_RIMAPI_Mod.xml"
        self.settings.write_text('<SettingsBlock><ModSettings Class="RIMAPI.RIMAPI_Settings">'
                                 '<serverIP>127.0.0.1</serverIP><serverPort>8765</serverPort>'
                                 '<enableCaching>False</enableCaching></ModSettings></SettingsBlock>')
        active = "".join(f"<li>{name}</li>" for name in port.ACTIVE_IDS)
        self.mods = self.config / "ModsConfig.xml"
        self.mods.write_text(f"<ModsConfigData><version>{port.VERSION}</version>"
                             f"<activeMods>{active}</activeMods></ModsConfigData>")
        (self.game / "Data/Core").mkdir(parents=True)
        for directory, package in zip(("Core", "Royalty", "Ideology", "Biotech", "Anomaly"), port.ACTIVE_IDS[1:-1]):
            about = self.game / "Data" / directory / "About/About.xml"
            about.parent.mkdir(parents=True)
            about.write_text(f"<ModMetaData><packageId>{package}</packageId></ModMetaData>")
        (self.game / "Version.txt").write_text(port.VERSION, encoding="ascii")
        core_pins = {}
        for name in installation.CORE17:
            path = self.game / name
            if not path.exists():
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"fixture core defs")
            core_pins[name] = hashlib.sha256(path.read_bytes()).hexdigest()
        # Synthetic file bodies; independent package records (not bypassing the hashing/selection logic).
        game_pins = {}
        for name in port.GAME_FILES:
            data = ("game:" + name).encode()
            (self.game / name).write_bytes(data)
            game_pins[name] = hashlib.sha256(data).hexdigest()
        packages = {}
        for name, files in {
            "RIMAPI": ("RIMAPI.dll", "Caching.dll", "IpMatcher.dll", "Newtonsoft.Json.dll", "RegexMatcher.dll",
                       "Timestamps.dll", "UrlMatcher.dll", "WatsonWebserver.dll"),
            "Harmony": ("0Harmony.dll", "HarmonyMod.dll", "HarmonyMod.RuntimeIL.dll"),
        }.items():
            records = []
            names = ["About/About.xml", "About/Manifest.xml", *("1.7/Assemblies/" + f for f in files)]
            if name == "Harmony":
                names.append("LoadFolders.xml")
            for rel in sorted(names):
                path = self.game / "Mods" / name / rel
                path.parent.mkdir(parents=True, exist_ok=True)
                data = (name + rel).encode()
                path.write_bytes(data)
                records.append(rel + "\0" + hashlib.sha256(data).hexdigest() + "\n")
            packages[name] = (len(names), hashlib.sha256("".join(records).encode()).hexdigest())
        for patcher in (mock.patch.dict(installation.CORE17, core_pins, clear=True),
                        mock.patch.dict(port.GAME_FILES, game_pins, clear=True),
                        mock.patch.dict(port.PACKAGES, packages, clear=True),
                        mock.patch.object(port, "_profile", return_value=self.profile),
                        mock.patch.object(installation, "_registry_paths", return_value=([root], [])),
                        mock.patch.dict(os.environ, {"ProgramFiles": str(root / "nil"), "ProgramFiles(x86)": str(root / "nil")})):
            patcher.start()
            self.addCleanup(patcher.stop)

    def check(self, *, running=False):
        return installation.require_launch_path(str(self.game), api_url=self.url, running=running)

    def test_exact_modern_selection_does_not_change_legacy_admission(self):
        self.assertEqual(self.check(), self.game)
        self.assertEqual(installation.require_launch_path(str(self.game / "RimWorld.exe")), self.game)
        self.assertEqual(installation.require_launch_path(), self.game)
        for sel in (str(self.game), str(self.game / "RimWorld.exe"), ""):
            with self.assertRaises(installation.UnsupportedGameError):
                installation.require_game_path(sel)
        for wrong in (self.game / "RimWorldWin64.exe", self.game / "RimWorld.dll", self.game / "Mods"):
            with self.assertRaises(ValueError):
                installation.require_launch_path(str(wrong))
        (self.game / "Version.txt").write_text("1.7.5028 rev894", encoding="ascii")
        with self.assertRaisesRegex(installation.UnsupportedGameError, "rev894"):
            self.check()

    def test_corruption_missing_dependency_or_extra_loader_fails_even_with_same_size_and_timestamp(self):
        for rel in ("RimWorld.exe", "Assembly-CSharp.dll", "RimWorld.runtimeconfig.json",
                    "Mods/RIMAPI/1.7/Assemblies/RIMAPI.dll", "Mods/RIMAPI/1.7/Assemblies/UrlMatcher.dll",
                    "Mods/Harmony/1.7/Assemblies/HarmonyMod.RuntimeIL.dll", "Mods/Harmony/LoadFolders.xml"):
            with self.subTest(rel=rel):
                file = self.game / rel
                data, original = file.read_bytes(), file.stat()
                file.write_bytes(bytes([data[0] ^ 1]) + data[1:])
                os.utime(file, ns=(original.st_atime_ns, original.st_mtime_ns))
                with self.assertRaises(installation.UnsupportedGameError):
                    self.check()
                file.write_bytes(data)
        foreign = self.game / "Mods/RIMAPI/LoadFolders.xml"
        foreign.touch()
        with self.assertRaises(installation.UnsupportedGameError):
            self.check()
        foreign.unlink()
        (self.game / "Mods/RIMAPI/1.7/Assemblies/WatsonWebserver.dll").unlink()
        with self.assertRaises(installation.UnsupportedGameError):
            self.check()

    def test_profile_and_url_must_represent_the_verified_ordinary_loadout(self):
        for file, before, after in ((self.mods, "brrainz.harmony", "other.harmony"),
                                    (self.mods, "redeyedev.rimapi", "redeyedev.rimapi.preview"),
                                    (self.mods, "1.7.5028", "1.6.4871"),
                                    (self.settings, "8765", "38717"), (self.settings, "127.0.0.1", "0.0.0.0"),
                                    (self.settings, "False", "True")):
            original = file.read_text()
            with self.subTest(field=before):
                file.write_text(original.replace(before, after))
                with self.assertRaises(installation.UnsupportedGameError):
                    self.check()
                file.write_text(original)
        for url in ("https://localhost:8765", "http://example.invalid:8765", "http://localhost:8765/api",
                    "http://localhost:8765?x=1", "http://user@localhost:8765", "http://localhost"):
            with self.subTest(url=url), self.assertRaises(installation.UnsupportedGameError):
                installation.require_launch_path(str(self.game), api_url=url)
        self.settings.write_text("bad xml")
        with self.assertRaisesRegex(installation.UnsupportedGameError, "profile XML"):
            self.check()

    def test_listener_owner_and_selected_profile_are_binding_without_http(self):
        exe = self.game / "RimWorld.exe"
        with mock.patch.object(port, "_listeners", return_value=[("127.0.0.1", 123)]) as table, \
                mock.patch.object(port, "_process_identity", return_value=(exe, [])) as identity:
            self.assertEqual(self.check(running=True), self.game)
            identity.assert_called_once_with(123)
            identity.return_value = (exe, [f"-savedatafolder={self.profile}"])
            self.assertEqual(self.check(running=True), self.game)
            for owner, args in ((exe.with_name("RimWorldWin64.exe"), []),
                                (exe.parent.parent / "clone/RimWorld.exe", []),
                                (exe, [f"-saveDataFolder={self.profile.parent / 'other'}"]),
                                (exe, ["-savedatafolder", str(self.profile)])):
                identity.return_value = (owner, args)
                with self.assertRaises(installation.UnsupportedGameError):
                    self.check(running=True)
            identity.reset_mock()
            for listeners in ([], [("0.0.0.0", 123)], [("127.0.0.1", 123), ("::1", 456)]):
                table.return_value = listeners
                with self.assertRaises(installation.UnsupportedGameError):
                    self.check(running=True)
            identity.assert_not_called()

    def test_duplicate_workshop_or_renamed_mod_cannot_shadow_verified_folders(self):
        for root in (self.game / "Mods/renamed-backup", self.game.parents[1] / "workshop/content/294100/123"):
            about = root / "About/About.xml"
            about.parent.mkdir(parents=True)
            about.write_text("<ModMetaData><packageId>RedEyeDev.RIMAPI</packageId></ModMetaData>")
            with self.assertRaisesRegex(installation.UnsupportedGameError, "Duplicate active mod ID"):
                self.check()
            about.unlink()
        self.assertEqual(self.check(), self.game)

    def test_actual_control_center_starts_only_with_verified_owner_and_blocks_legacy_setup(self):
        center = SimpleNamespace(config_data={"rimworld_path": str(self.game), "api_url": self.url},
                                 footer=mock.Mock(), language="en", preferences={}, refresh_views=mock.Mock())
        app.ControlCenter._configure_run_paths(center)
        with mock.patch.object(app, "read_director_health", return_value={"state": "stopped"}), \
                mock.patch.object(port, "_listeners", return_value=[("127.0.0.1", 15)]), \
                mock.patch.object(port, "_process_identity", return_value=(self.game / "RimWorld.exe", [])) as owner, \
                mock.patch.object(app, "start_director", return_value=27) as director, \
                mock.patch.object(app, "launch_observer", return_value=28) as observer, \
                mock.patch.object(app, "request_json", return_value={"success": True}) as transport, \
                mock.patch.object(app.messagebox, "showerror") as error:
            app.ControlCenter.start_laya(center)
            director.assert_called_once()
            app.ControlCenter._auto_start_observer(center)
            observer.assert_called_once()
            app.ControlCenter.set_speed(center, 0)
            transport.assert_called_once()
            owner.return_value = (self.game.parent / "other/RimWorld.exe", [])
            app.ControlCenter.start_laya(center)
            app.ControlCenter._auto_start_observer(center)
            app.ControlCenter.set_speed(center, 0)
            director.assert_called_once()
            observer.assert_called_once()
            transport.assert_called_once()
            error.assert_called()
            helper = self.game.parent / "RimWorld-Autopilot-Setup.exe"
            helper.touch()
            with mock.patch.object(app, "BASE_DIR", helper.parent), \
                    mock.patch.object(app.os, "startfile", create=True) as elevated, mock.patch.object(app.subprocess, "Popen") as spawn:
                for selection in (str(self.game), "", str(self.game / "removed")):
                    center.config_data["rimworld_path"] = selection
                    app.ControlCenter.open_setup(center)
                elevated.assert_not_called()
                spawn.assert_not_called()

    def test_setup_selection_never_allows_installing_legacy_payload_on_the_verified_port(self):
        self.assertEqual(self.check(), self.game)
        application = self.game.parent / "application"
        application.mkdir()
        window = SimpleNamespace(_run=mock.Mock(), _emit=mock.Mock(),
                                 t=lambda key:setup_app.SETUP_TEXT["en"][key])
        with mock.patch.object(setup_app, "_source_root", return_value=application), \
                mock.patch.object(setup_app, "install_mod") as writer, \
                mock.patch.object(setup_app, "prepare_mod_directory") as writable:
            setup_app.SetupWindow._install(window, Path("inert"), self.game, application, "cpu", False)
            writable.assert_not_called()
            writer.assert_not_called()
            self.assertEqual(window._emit.call_args.args[0], "done")
            config = json.loads((application / "rimworld-autopilot.json").read_text(encoding="utf-8"))
            self.assertEqual(config["api_url"], "http://127.0.0.1:8765")
            self.assertEqual(config["rimworld_path"], str(self.game))
            (self.game / "Data/Anomaly/About/About.xml").unlink()
            window._run.reset_mock()
            setup_app.SetupWindow._install(window, Path("inert"), self.game, application, "cpu", False)
            window._run.assert_not_called()
            self.assertEqual(window._emit.call_args.args[0], "error")

    def test_frozen_installer_handoff_and_modern_config_paths(self):
        base = self.game.parent / "installed app"
        base.mkdir()
        local = self.game.parent / "original local data"
        data = local / setup_app.PRODUCT_NAME
        application_config = base / "rimworld-autopilot.json"
        old = '{"api_url":"http://localhost:9999", "logs_dir":"keep", "device":"auto"}'
        application_config.write_text(old)
        setup_window = SimpleNamespace(original_sid="player", _emit=mock.Mock(), _run=mock.Mock(),
                                       t=lambda key: setup_app.SETUP_TEXT["en"][key])
        with mock.patch.dict(os.environ, {"LOCALAPPDATA": str(local)}), \
                mock.patch.object(app.sys, "frozen", True, create=True), \
                mock.patch.object(app, "windows_user_sid", return_value="player"), \
                mock.patch.object(setup_app, "windows_user_sid", return_value="player"), \
                mock.patch.object(app, "BASE_DIR", base), mock.patch.object(app, "DATA_DIR", data), \
                mock.patch.object(setup_app, "_source_root", return_value=base), \
                mock.patch.object(setup_app, "install_mod") as legacy, \
                mock.patch.object(app.sys, "argv", ["current.exe", "--configure-install"]), \
                mock.patch.object(app.os, "startfile", create=True) as elevate, \
                mock.patch.object(app, "ControlCenter") as create_panel:
            app.run()
            create_panel.assert_not_called()
            elevate.assert_called_once_with(app.sys.executable, "runas", subprocess.list2cmdline([
                "--public-setup", "--installed-dir", str(base), "--user-data-dir", str(data),
                "--original-user-sid", "player"]), str(base))
            with mock.patch.object(app.sys, "argv", ["current.exe", "--public-setup"]), \
                    mock.patch.object(setup_app, "run") as configure:
                app.run()
                configure.assert_called_once_with()
            for wrong in (None, self.game.parent / "different account"):
                setup_app.SetupWindow._install(setup_window, Path("inert"), self.game, base, "cpu", False, wrong)
                self.assertEqual(setup_window._emit.call_args.args[0], "error")
            setup_window._run.assert_not_called()
            setup_app.SetupWindow._install(setup_window, Path("inert"), self.game, base, "cpu", False, data)
            self.assertEqual(setup_window._emit.call_args.args[0], "done")
            config = json.loads((data / "rimworld-autopilot.json").read_text(encoding="utf-8"))
            self.assertEqual((config["api_url"], config["logs_dir"]), (installation.PUBLIC_API, "keep"))
            self.assertEqual(application_config.read_text(), old)
            legacy.assert_not_called()

    def test_late_mod_drift_does_not_persist_success(self):
        base = self.game.parent / "application"
        base.mkdir()
        config = base / "rimworld-autopilot.json"
        config.write_text('{"custom": 77}')

        def mock_model(command, cwd):
            if "download-model" in command:
                self.mods.write_text(self.mods.read_text().replace("redeyedev.rimapi", "different.mod"))

        setup_window = SimpleNamespace(_emit=mock.Mock(), _run=mock_model, t=lambda key: setup_app.SETUP_TEXT["en"][key])
        with mock.patch.object(setup_app, "_source_root", return_value=base), mock.patch.object(setup_app, "install_mod") as writer:
            setup_app.SetupWindow._install(setup_window, Path("inert"), self.game, base, "cpu", False)
            self.assertEqual(setup_window._emit.call_args.args[0], "error")
            self.assertEqual(config.read_text(), '{"custom": 77}')
            writer.assert_not_called()

    def test_fresh_gui_decline_then_apply_exact_reviewed_plan_before_packages(self):
        # An isolated stand-in for the transaction service; real selectors, GUI, config and readback.
        base = self.game.parent / "application"
        base.mkdir()
        vendor = base / "vendor/RIMAPI-1.7"
        vendor.mkdir(parents=True)
        installed = self.game / "Mods/RIMAPI"
        staged = base / "test-input"
        installed.rename(staged)
        self.assertEqual(installation.setup_target(self.game, preinstall=True).mode, "1.7")
        self.assertEqual(setup_app._default_rimworld(), self.game)
        with self.assertRaises(installation.UnsupportedGameError):
            installation.setup_target(self.game)
        with self.assertRaises(installation.UnsupportedGameError):
            self.check()
        changes = ["Mods/RIMAPI"]
        service = SimpleNamespace(inspect_mods=mock.Mock(return_value={"game": str(self.game), "changes": changes,
                                  "token": "reviewed", "ready": False}), install_mods=mock.Mock())
        events = []
        window = SimpleNamespace(rimworld_var=mock.Mock(), install_var=mock.Mock(), user_data_dir=None, original_sid=None,
                                 device_code="cpu", shortcut_var=mock.Mock(), status=mock.Mock(), game_help=mock.Mock(),
                                 progress=mock.Mock(), install_button=mock.Mock(), _find_python=mock.Mock(return_value=Path("python.exe")),
                                 _install=mock.Mock(), _run=lambda *_: events.append("dependency"),
                                 _emit=lambda kind, value: events.append((kind, value)), t=lambda key: setup_app.SETUP_TEXT["en"][key])
        window.rimworld_var.get.return_value = str(self.game)
        window.install_var.get.return_value = str(base)
        window.shortcut_var.get.return_value = False
        with mock.patch.dict(sys.modules, {"rimworld17_install": service}), mock.patch.object(setup_app, "_source_root", return_value=base), \
                mock.patch.object(setup_app.messagebox, "askyesno", return_value=False) as question, \
                mock.patch.object(setup_app.threading, "Thread") as worker:
            setup_app.SetupWindow._refresh_game_help(window)
            service.inspect_mods.assert_not_called()
            setup_app.SetupWindow._begin(window)
            service.inspect_mods.assert_called_once_with(self.game)
            arguments = question.call_args.args[1]
            for important in (*changes, "Close RimWorld", "RIMAPI 1.12.0.1", "Harmony 3.0.4.0", "mod-backups"):
                self.assertIn(important, arguments)
            self.assertEqual(question.call_args.kwargs["default"], "no")
            window._find_python.assert_not_called()
            worker.assert_not_called()
            service.install_mods.assert_not_called()
            self.assertFalse(installed.exists())
            self.assertFalse((base / "mod-backups").exists())
            question.return_value = True
            setup_app.SetupWindow._begin(window)
            approved = worker.call_args.kwargs["args"]
            self.assertEqual(approved[-2:], ("reviewed", "1.7"))
            service.install_mods.assert_not_called()  # The UI thread never writes.

            def commit(game, *, expected_token, backup_root, bundled, progress):
                self.assertEqual((game, expected_token, backup_root, bundled), (self.game, "reviewed", base / "mod-backups", vendor))
                progress("verified acquisition")
                self.assertNotIn("dependency", events)
                staged.rename(installed)
                return {"ready": True, "backup": str(backup_root / "session"), "changed": changes}

            service.install_mods.side_effect = ValueError("Plan changed; review again.")
            setup_app.SetupWindow._install(window, *approved)
            self.assertIn("Plan changed", events[-1][1])
            self.assertNotIn("dependency", events)
            self.assertFalse((base / "rimworld-autopilot.json").exists())
            service.install_mods.side_effect = commit
            setup_app.SetupWindow._install(window, *approved)
            self.assertEqual(events[-1][0], "done")
            self.assertIn(str(base / "mod-backups/session"), events[-1][1])
            self.assertIn(("status", "verified acquisition"), events)
            self.assertEqual(json.loads((base / "rimworld-autopilot.json").read_text())["api_url"], installation.PUBLIC_API)
            # Strictly ready on repeat: no mod dialog or transaction.
            service.inspect_mods.return_value.update(changes=[], ready=True)
            question.reset_mock()
            service.install_mods.reset_mock()
            setup_app.SetupWindow._begin(window)
            question.assert_not_called()
            setup_app.SetupWindow._install(window, *worker.call_args.kwargs["args"])
            service.install_mods.assert_not_called()
            self.assertEqual(events[-1][0], "done")

    def test_foreign_sid_cannot_inspect_or_consume_token_even_with_same_data_dir(self):
        base = self.game.parent / "app"
        base.mkdir()
        local = self.game.parent / "local"
        data = local / setup_app.PRODUCT_NAME
        window = SimpleNamespace(original_sid="non-admin player", user_data_dir=data, rimworld_var=mock.Mock(), install_var=mock.Mock(),
                                 _find_python=mock.Mock(), _run=mock.Mock(), _emit=mock.Mock(), t=lambda key:setup_app.SETUP_TEXT["en"][key])
        window.rimworld_var.get.return_value = str(self.game)
        window.install_var.get.return_value = str(base)
        with mock.patch.dict(os.environ, {"LOCALAPPDATA": str(local)}), mock.patch.object(sys, "frozen", True, create=True), \
                mock.patch.object(setup_app, "_source_root", return_value=base), mock.patch.object(setup_app, "windows_user_sid", return_value="other user"), \
                mock.patch.object(setup_app, "mod_setup_plan") as preview, mock.patch.object(setup_app, "apply_mod_setup") as change, \
                mock.patch.object(setup_app.messagebox, "showerror") as error:
            setup_app.SetupWindow._begin(window)
            self.assertIn("Windows user", error.call_args.args[1])
            preview.assert_not_called()
            setup_app.SetupWindow._install(window, Path("inert"), self.game, base, "cpu", False, data, "reviewed", "1.7")
            self.assertEqual(window._emit.call_args.args[0], "error")
            change.assert_not_called()
            window._run.assert_not_called()
            self.assertFalse(data.exists())

    @unittest.skipUnless(os.name == "nt", "Windows source setup")
    def test_source_powershell_previews_refuses_then_installs_and_skips_ready_mods(self):
        # Actual PowerShell, actual Python CLI, real initial/final game checks. The wrapper only supplies
        # synthetic pins and a temporary ordinary profile to the subprocess; the transaction is a stub.
        package = self.game.parent / "источник с пробелами"
        package.mkdir()
        original = Path(installation.__file__).parent
        for name in ("Install.ps1", "rimworld_port17.py", "VERSION"):
            shutil.copyfile(original / name, package / name)
        shutil.copyfile(original / "rimworld_installation.py", package / "fixture_selector.py")
        (package / "inputs.json").write_text(json.dumps({"core": installation.CORE17, "engine": port.GAME_FILES,
                                                        "packages": port.PACKAGES, "profile": str(self.profile)}))
        (package / "rimworld_installation.py").write_text('''import json
from pathlib import Path
import fixture_selector
import rimworld_port17 as port
inputs = json.loads(Path(__file__).with_name("inputs.json").read_text())
fixture_selector.CORE17 = inputs["core"]
port.GAME_FILES = inputs["engine"]
port.PACKAGES = inputs["packages"]
port._profile = lambda: Path(inputs["profile"])
if __name__ == "__main__":
    fixture_selector.main()
''')
        (package / "rimworld17_install.py").write_text('''from pathlib import Path
base = Path(__file__).parent

def inspect_mods(game):
    ready = (game / "Mods/RIMAPI").is_dir()
    return {"game": str(game), "ready": ready, "changes": [] if ready else ["Mods/RIMAPI"], "token": "fixture-plan"}

def install_mods(game, *, expected_token, backup_root, bundled, progress):
    assert expected_token == "fixture-plan" and backup_root == base / "mod-backups" and bundled is None
    if (base / "drift").exists():
        raise ValueError("Plan changed after approval")
    progress("Staging packages: {not json}")
    (base / "staged").rename(game / "Mods/RIMAPI")
    (base / "committed-once").open("x").close()
    return {"ready": True, "backup": str(backup_root / "test-backup"), "changed": ["Mods/RIMAPI"]}
''')
        (package / "requirements.txt").touch()
        (package / "laya_runtime.py").write_text('from pathlib import Path\nPath(__file__).with_suffix(".called").touch()')
        shim = package / "offline"
        shim.mkdir()
        (shim / "pip.py").write_text('from pathlib import Path\nPath(__file__).with_suffix(".called").touch()')
        env = dict(os.environ, PYTHONPATH=str(shim), PIP_NO_INDEX="1", PYTHONDONTWRITEBYTECODE="1")
        env["PATH"] = str(Path(sys.executable).parent) + os.pathsep + env["PATH"]
        installed = self.game / "Mods/RIMAPI"
        installed.rename(package / "staged")
        args = ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                str(package / "Install.ps1"), "-RimWorldPath", str(self.game)]

        def run(*switches):
            return subprocess.run([*args, *switches], cwd=package, env=env, stdin=subprocess.DEVNULL,
                                  capture_output=True, timeout=35)

        declined = run()
        self.assertNotEqual(declined.returncode, 0)
        self.assertIn(b"-InstallMods", declined.stderr)
        self.assertIn(b"Mods/RIMAPI", declined.stdout)
        self.assertFalse((package / ".venv").exists())
        self.assertFalse(installed.exists())
        self.assertFalse((package / "mod-backups").exists())
        (package / "drift").touch()
        blocked = run("-InstallMods")
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn(b"Plan changed after approval", blocked.stderr)
        self.assertFalse((package / ".venv").exists())
        self.assertFalse(installed.exists())
        (package / "drift").unlink()
        subprocess.run([sys.executable, "-B", "-m", "venv", "--without-pip", str(package / ".venv")], check=True)
        accepted = run("-InstallMods")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)
        self.assertIn(b"test-backup", accepted.stdout)
        self.assertIn(b"{not json}", accepted.stdout)
        self.assertTrue(installed.is_dir())
        self.assertTrue((shim / "pip.called").exists())
        config = json.loads((package / "rimworld-autopilot.json").read_text(encoding="utf-8"))
        self.assertEqual(config["api_url"], installation.PUBLIC_API)
        repeat = run()
        self.assertEqual(repeat.returncode, 0, repeat.stderr)
        self.assertIn(b"Skipping mod acquisition", repeat.stdout)
        self.assertNotIn(b"{not json}", repeat.stdout)

    def test_success_only_ack_is_not_connected_and_real_envelope_is(self):
        center = SimpleNamespace(config_data={"api_url": self.url, "rimworld_path": str(self.game)},
                                 after=mock.Mock(), language="en")
        with mock.patch.object(port, "_listeners", return_value=[("127.0.0.1", 17)]), \
                mock.patch.object(port, "_process_identity", return_value=(self.game / "RimWorld.exe", [])), \
                mock.patch.object(app, "request_json", return_value={"success": True}) as http:
            app.ControlCenter._probe_game(center)
            self.assertFalse(center.game_online)
            self.assertIsNone(center.active_game_tick)
            self.assertEqual(http.call_count, 1)
            state = {"success": True, "data": {"game_tick": 76, "map_count": 1, "is_paused": True, "program_state": "Playing"}}
            maps = {"success": True, "data": [{"is_player_home": True, "seed": "test", "tile_id": 2, "id": 3}]}
            http.side_effect = [state, maps]
            app.ControlCenter._probe_game(center)
            self.assertTrue(center.game_online)
            self.assertEqual((center.active_game_tick, center.active_map_key), (76, "test:2:3"))
            http.side_effect = [state, {"success": True}]
            app.ControlCenter._probe_game(center)
            self.assertFalse(center.game_online)
            self.assertIsNone(center.active_game_tick)

    def test_wrong_core_or_matching_nonpublic_port_still_refused(self):
        previous = self.settings.read_text()
        self.settings.write_text(previous.replace("8765", "8766"))
        with self.assertRaisesRegex(installation.UnsupportedGameError, "8765"):
            installation.require_launch_path(str(self.game), api_url="http://127.0.0.1:8766")
        self.settings.write_text(previous)
        (self.game / next(key for key in installation.CORE17 if "/Defs/" in key)).write_bytes(b"other")
        with self.assertRaisesRegex(installation.UnsupportedGameError, "Unverified Core"):
            installation.setup_target(self.game)

    def test_legacy_mods_junction_cannot_redirect_writes_to_the_verified_port(self):
        legacy = self.game.parent / "separate legacy"
        managed = legacy / installation.MANAGED_ASSEMBLY
        managed.parent.mkdir(parents=True)
        managed.touch()
        (legacy / "Data/Core").mkdir(parents=True)
        (legacy / "UnityPlayer.dll").touch()
        (legacy / installation.GAME_EXE).touch()
        (legacy / "Version.txt").write_text("1.6.4871 rev591", encoding="ascii")
        link = legacy / "Mods"
        if os.name == "nt":
            subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J", str(link), str(self.game / "Mods")],
                           capture_output=True, check=True, timeout=5)
        else:
            link.symlink_to(self.game / "Mods", target_is_directory=True)
        try:
            with mock.patch.object(installation.tempfile, "TemporaryFile") as write_probe:
                with self.assertRaisesRegex(ValueError, "linked"):
                    installation.prepare_mod_directory(legacy)
                write_probe.assert_not_called()
            self.assertEqual(self.check(), self.game)
        finally:
            if os.name == "nt":
                link.rmdir()
            else:
                link.unlink()


if __name__ == "__main__":
    unittest.main()
