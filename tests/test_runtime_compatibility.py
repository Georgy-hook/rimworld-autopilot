"""Offline launch and installation boundaries for the supported 1.6 runtime."""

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
from laya_gui import app, setup_app


class RuntimeCompatibilityTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.addCleanup(mock.patch.stopall)
        self.steam = self.root / "Steam"
        self.game = self.steam / "steamapps/common/RimWorld"
        mock.patch.object(installation, "_registry_paths", return_value=([self.steam], [])).start()
        mock.patch.dict(os.environ, {"ProgramFiles": str(self.root / "unused"),
                                     "ProgramFiles(x86)": str(self.root / "unused32")}).start()

    def legacy(self, path):
        (path / "Data/Core").mkdir(parents=True, exist_ok=True)
        (path / "Version.txt").write_text("1.6.4871 rev591\n", encoding="utf-8-sig")
        (path / installation.GAME_EXE).touch()
        (path / "UnityPlayer.dll").touch()
        managed = path / installation.MANAGED_ASSEMBLY
        managed.parent.mkdir(parents=True, exist_ok=True)
        managed.touch()
        return path

    def modern(self, path):
        (path / "Data/Core").mkdir(parents=True, exist_ok=True)
        (path / "Version.txt").write_text("1.7.5028 rev893\n", encoding="ascii")
        (path / "RimWorld.exe").touch()
        (path / "Assembly-CSharp.dll").touch()
        (path / "RimWorld.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {"tfm": "net10.0"}}))
        return path

    def test_discovery_only_incompatible_then_secondary_supported_then_missing(self):
        self.modern(self.game)
        with self.assertRaisesRegex(installation.UnsupportedGameError, r"1\.7\.5028 rev893"):
            installation.discover_game_paths()
        self.assertEqual(setup_app._default_rimworld(), self.game)
        secondary = self.root / "second"
        nested = self.legacy(secondary / "steamapps/common/RimWorld")
        (self.steam / "steamapps/libraryfolders.vdf").write_text(
            f'"LibraryFolders" {{ "1" {{ "path" "{secondary.as_posix()}" }} }}', encoding="utf-8")
        self.assertEqual(installation.discover_game_paths(str(self.game)), [nested])
        self.assertEqual(setup_app._default_rimworld(str(self.game)), nested)
        self.assertEqual(installation.require_game_path(), nested)
        # A bound selection is never silently substituted at the launch boundary.
        with self.assertRaises(installation.UnsupportedGameError):
            installation.require_game_path(str(self.game))
        shutil.rmtree(self.game)
        shutil.rmtree(nested)
        self.assertEqual(installation.discover_game_paths(), [])
        self.assertIsNone(setup_app._default_rimworld())
        with self.assertRaisesRegex(ValueError, "not found"):
            installation.require_game_path()

    def test_conflicting_or_unreadable_metadata_never_validates(self):
        path = self.legacy(self.game)
        self.assertEqual(installation.validate_game_path(path / installation.GAME_EXE), path)
        version = path / "Version.txt"
        for invalid in (b"1.7.5028 rev893", b"1.60.123", b"junk 1.6.4871", b"\xff", b"1.6.4871\n" + b" " * 150):
            with self.subTest(content=invalid[:10]):
                version.write_bytes(invalid)
                with self.assertRaises(installation.UnsupportedGameError):
                    installation.validate_game_path(path)
        version.unlink()
        with self.assertRaises(installation.UnsupportedGameError):
            installation.validate_game_path(path)
        self.legacy(path)
        (path / installation.MANAGED_ASSEMBLY).unlink()
        with self.assertRaises(installation.UnsupportedGameError):
            installation.validate_game_path(path)
        self.legacy(path)
        (path / "UnityPlayer.dll").unlink()
        with self.assertRaisesRegex(installation.UnsupportedGameError, r"missing UnityPlayer\.dll"):
            installation.validate_game_path(path)
        self.legacy(path)
        for marker in ("RimWorld.exe", "Assembly-CSharp.dll", "RimWorld.runtimeconfig.json"):
            with self.subTest(marker=marker):
                (path / marker).touch()
                with self.assertRaises(installation.UnsupportedGameError):
                    installation.validate_game_path(path / installation.GAME_EXE)
                (path / marker).unlink()
        self.modern(path)
        with self.assertRaises(installation.UnsupportedGameError):
            installation.validate_game_path(path / "RimWorld.exe")

    def test_setup_and_mod_worker_refuse_changed_selection_before_writes(self):
        self.legacy(self.game)
        selected = setup_app._default_rimworld()
        self.modern(self.game)  # Update in place; old executable deliberately retained.
        window = SimpleNamespace(rimworld_var=mock.Mock(), _emit=mock.Mock(), _run=mock.Mock(),
                                 t=lambda key: setup_app.SETUP_TEXT["en"][key], _find_python=mock.Mock())
        window.rimworld_var.get.return_value = str(selected)
        with mock.patch.object(setup_app.messagebox, "showerror") as notice:
            setup_app.SetupWindow._begin(window)
        self.assertIn("1.7.5028", notice.call_args.args[1])
        window._find_python.assert_not_called()
        application = self.root / "app"
        setup_app.SetupWindow._install(window, self.root / "inert", selected, application, "cpu", False)
        window._run.assert_not_called()
        self.assertEqual(window._emit.call_args.args[0], "error")
        self.assertFalse(application.exists())
        source = self.root / "source"
        for rel in ("About/About.xml", "1.6/Assemblies/RIMAPI.dll", *installation.MOD_DEPENDENCIES.values()):
            dest = source / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.touch()
        with self.assertRaises(installation.UnsupportedGameError):
            installation.install_mod(source, selected, self.root / "backup")
        self.assertFalse((selected / "Mods").exists())
        self.assertFalse((self.root / "backup").exists())

    def test_control_buttons_recheck_after_update_before_stop_spawn_or_ack(self):
        self.legacy(self.game)
        # Explicit application button methods, no Tk mainloop, process, or network.
        center = SimpleNamespace(config_data={"rimworld_path": str(self.game), "api_url": "unused"},
                                 footer=mock.Mock(), game_chip=mock.Mock(), preferences={}, language="en",
                                 refresh_views=mock.Mock(), after=lambda _delay, fn: fn())
        app.ControlCenter._configure_run_paths(center)
        with mock.patch.object(app, "start_director", return_value=23) as director, \
                mock.patch.object(app, "launch_observer", return_value=24) as observer, \
                mock.patch.object(app, "stop_director") as stop, \
                mock.patch.object(app.messagebox, "showerror") as notice, \
                mock.patch.object(app, "read_director_health", return_value={"state": "unresponsive", "pid": 10}), \
                mock.patch.object(app, "request_json", return_value={"success": True, "data": {}}) as transport, \
                mock.patch.object(app.laya_preferences, "save_preferences") as preferences:
            app.ControlCenter.start_laya(center)
            director.assert_called_once()
            stop.assert_called_once()
            director.reset_mock()
            stop.reset_mock()
            self.modern(self.game)
            app.ControlCenter.start_laya(center)
            self.assertIn("1.7.5028", notice.call_args.args[1])
            app.ControlCenter.start_stream_observer(center)
            app.ControlCenter._auto_start_observer(center)
            app.ControlCenter.set_speed(center, 0)
            center.game_online = True
            center.active_game_tick = 456
            center.active_map_key = "previous"
            app.ControlCenter._probe_game(center)
            self.assertFalse(center.game_online)
            self.assertIsNone(center.active_game_tick)
            self.assertIsNone(center.active_map_key)
            self.assertIn("1.7.5028", center.footer.configure.call_args.kwargs["text"])
            stop.assert_not_called()
            director.assert_not_called()
            observer.assert_not_called()
            transport.assert_not_called()
            preferences.assert_not_called()
            center._capture_preferences = mock.Mock()
            center.overlay_enabled_var = mock.Mock()
            center.overlay_enabled_var.get.return_value = False
            app.ControlCenter.save_overlay_settings(center)
            preferences.assert_called_once()  # Local setting only, no in-game announcement.
            transport.assert_not_called()

    @unittest.skipUnless(os.name == "nt", "Windows launch script")
    def test_powershell_launch_gate_with_inert_script_instead_of_worker(self):
        # Even the unfixed script can only run the harmless sentinel inside this fixture.
        package = self.root / "package"
        package.mkdir()
        source = Path(installation.__file__).parent
        launcher = package / "Start-Autonomous.ps1"
        shutil.copyfile(source / launcher.name, launcher)
        shutil.copyfile(source / "rimworld_installation.py", package / "rimworld_installation.py")
        shutil.copyfile(source / "rimworld_port17.py", package / "rimworld_port17.py")
        sentinel = package / "launch-boundary"
        (package / "colony_director.py").write_text(
            'from pathlib import Path\nPath(__file__).with_name("launch-boundary").touch()\n', encoding="utf-8")
        (package / "rimworld-autopilot.json").write_text(json.dumps({
            "rimworld_path": str(self.game), "python_exe": sys.executable,
        }), encoding="ascii")
        args = ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                "-File", str(launcher), "-StartNow"]
        env = {**os.environ, "LOCALAPPDATA": str(self.root / "data"), "PYTHONDONTWRITEBYTECODE": "1"}
        self.modern(self.game)
        blocked = subprocess.run(args, env=env, capture_output=True, timeout=20)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn(b"1.7.5028", blocked.stderr)
        self.assertFalse(sentinel.exists())
        self.assertFalse((self.root / "data").exists())
        shutil.rmtree(self.game)
        self.legacy(self.game)
        accepted = subprocess.run(args, env=env, capture_output=True, timeout=20)
        self.assertEqual(accepted.returncode, 0, accepted.stderr)
        self.assertTrue(sentinel.is_file())


if __name__ == "__main__":
    unittest.main()
