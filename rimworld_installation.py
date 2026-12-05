"""Locate a user's RimWorld installation and install its local mod safely."""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import stat
import subprocess
import tempfile
from datetime import datetime
from dataclasses import dataclass
from pathlib import Path
from uuid import uuid4
from xml.etree import ElementTree as ET

import rimworld_port17


GAME_EXE = "RimWorldWin64.exe"
MANAGED_ASSEMBLY = "RimWorldWin64_Data/Managed/Assembly-CSharp.dll"
STEAM_APP_ID = "294100"
MOD_DEPENDENCIES = {"1.6/Assemblies/Newtonsoft.Json.dll": "Libraries/Newtonsoft.Json.dll"}
PUBLIC_API = "http://127.0.0.1:8765"
SETUP_GUIDE = "SETUP-RIMWORLD17.md"
CORE17 = {
    "Data/Core/About/About.xml": "62c5b721f0a562075a0109ba558af22791d2b20b7a5e677592c1e7c138a21336",
    "Data/Core/Defs/Misc/GameSetupStepDefs/GameSetupSteps.xml": "6ecdeb888ac5f502bf3668136c44a1d9c96163d2bc3e98fcbf4fc28932ea6651",
}


class UnsupportedGameError(ValueError):
    """An identifiable installation is ineligible for the requested operation."""

    def __init__(self, path: Path, version: str, layout: str, *, launch: bool = False):
        self.path = path
        self.version = version or "?"
        self.layout = layout
        advice = (f"Check the selected game, installed mods and ordinary profile. See {SETUP_GUIDE}."
                  if launch else "This legacy installer supports only Windows 1.6 Unity. "
                  "Do not install its bundled mod over the separate verified 1.7 port.")
        super().__init__(f"Unsupported RimWorld installation: {path} ({self.version}; {layout}). {advice}")


def _game_version(path: Path) -> str:
    # Do not interpolate arbitrary file contents into a diagnostic. Missing,
    # damaged or unrelated metadata must never be interpreted as version 1.6.
    try:
        with (path / "Version.txt").open("rb") as handle:
            data = handle.read(129)
        if len(data) > 128:
            return ""
        text = data.decode("utf-8-sig").strip()
    except (OSError, UnicodeError):
        return ""
    return text if re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?: rev[0-9]+)?", text) else ""


def normalize_game_path(value: str | os.PathLike[str]) -> Path:
    text = os.fspath(value).strip().strip('"')
    if not text:
        raise ValueError("Choose the RimWorld folder.")
    path = Path(os.path.expandvars(text)).expanduser().resolve()
    return path.parent if path.name.casefold() == GAME_EXE.casefold() else path


def validate_game_path(value: str | os.PathLike[str]) -> Path:
    path = normalize_game_path(value)
    # Never accept the newer executable as an alias for the Unity player.
    if path.name.casefold() == "rimworld.exe" and path.is_file():
        raise UnsupportedGameError(path.parent, _game_version(path.parent), "RimWorld.exe")
    core = (path / "Data/Core").is_dir()
    legacy = (path / GAME_EXE).is_file()
    if not core:
        raise ValueError(f"RimWorld Data/Core was not found in: {path}")
    version = _game_version(path)
    for marker in ("RimWorld.runtimeconfig.json", "RimWorld.exe", "Assembly-CSharp.dll"):
        if (path / marker).is_file():
            raise UnsupportedGameError(path, version, marker)
    if not legacy and not version:
        raise ValueError(f"RimWorld game files were not found in: {path}")
    if not version.startswith("1.6."):
        raise UnsupportedGameError(path, version, "Version.txt")
    for required in (GAME_EXE, "UnityPlayer.dll", MANAGED_ASSEMBLY):
        if not (path / required).is_file():
            raise UnsupportedGameError(path, version, f"missing {required}")
    return path


def _read_keyvalues(path: Path) -> dict:
    """Read Steam's quoted KeyValues, including escaped Windows backslashes."""
    try:
        source = path.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeError):
        return {}
    tokens = []
    for token in re.finditer(r'//[^\n]*|"((?:\\.|[^"\\])*)"|([{}])', source):
        if token.group(1) is not None:
            tokens.append(re.sub(r'\\([\\"])', r'\1', token.group(1)))
        elif token.group(2):
            tokens.append(token.group(2))
    root: dict = {}
    stack = [root]
    index = 0
    while index < len(tokens):
        key = tokens[index]
        if key == "}":
            if len(stack) == 1:
                return {}
            stack.pop()
            index += 1
            continue
        if key == "{" or index + 1 >= len(tokens) or tokens[index + 1] == "}":
            return {}
        value = tokens[index + 1]
        if value == "{":
            child: dict = {}
            stack[-1][key.casefold()] = child
            stack.append(child)
        else:
            stack[-1][key.casefold()] = value
        index += 2
    return root if len(stack) == 1 else {}


def _registry_paths() -> tuple[list[Path], list[Path]]:
    steam, games = [], []
    try:
        import winreg
    except ImportError:
        return steam, games
    locations = (
        (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", ("SteamPath", "InstallPath"), steam),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", ("InstallPath", "SteamPath"), steam),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 294100", ("InstallLocation",), games),
    )
    for hive, key, names, destination in locations:
        for view in (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY):
            try:
                with winreg.OpenKey(hive, key, 0, winreg.KEY_READ | view) as handle:
                    for name in names:
                        try:
                            value = winreg.QueryValueEx(handle, name)[0]
                            if isinstance(value, str) and value.strip():
                                destination.append(Path(os.path.expandvars(value)))
                        except OSError:
                            pass
            except OSError:
                pass
    return steam, games


def discover_game_paths(saved_path: str = "", *, steam_roots=None, game_roots=None, validator=validate_game_path) -> list[Path]:
    """Check known metadata only; never crawl drives or accept missing games."""
    registry_steam, registry_games = _registry_paths() if steam_roots is None or game_roots is None else ([], [])
    roots = list(registry_steam if steam_roots is None else steam_roots)
    roots += [Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Steam",
              Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Steam"]
    candidates = ([saved_path] if saved_path else []) + list(registry_games if game_roots is None else game_roots)
    libraries = []
    for root in roots:
        libraries.append(Path(root))
        for relative in ("steamapps/libraryfolders.vdf", "config/libraryfolders.vdf"):
            folders = _read_keyvalues(Path(root) / relative).get("libraryfolders", {})
            if not isinstance(folders, dict):
                continue
            for key, entry in folders.items():
                if key.isdecimal():
                    value = entry.get("path") if isinstance(entry, dict) else entry
                    if isinstance(value, str) and value.strip():
                        libraries.append(Path(value))
    for library in libraries:
        common = library / "steamapps" / "common"
        manifest = _read_keyvalues(library / "steamapps" / f"appmanifest_{STEAM_APP_ID}.acf").get("appstate", {})
        if isinstance(manifest, dict) and manifest.get("appid") == STEAM_APP_ID:
            folder = manifest.get("installdir")
            if isinstance(folder, str) and folder and Path(folder).name == folder and folder not in {".", ".."}:
                candidates.append(common / folder)
        candidates.append(common / "RimWorld")
    found, seen = [], set()
    unsupported = None
    for candidate in candidates:
        try:
            path = validator(candidate)
        except UnsupportedGameError as exc:
            if unsupported is None:
                unsupported = exc
            continue
        except (ValueError, OSError, RuntimeError):
            continue
        key = str(path).casefold()
        if key not in seen:
            seen.add(key)
            found.append(path)
    if not found and unsupported is not None:
        raise unsupported
    return found


def require_game_path(selected: str = "") -> Path:
    """An explicit selection is binding; only an unset selection uses discovery."""
    if selected:
        if not isinstance(selected, (str, os.PathLike)):
            raise ValueError("Choose a valid Windows 1.6 game folder in Setup.")
        return validate_game_path(selected)
    paths = discover_game_paths()
    if not paths:
        raise ValueError("RimWorld was not found. Choose its Windows 1.6 folder in Setup or pass -RimWorldPath.")
    return paths[0]


def require_launch_path(selected: str = "", *, api_url: str = "http://127.0.0.1:8765", running: bool = False) -> Path:
    """Read-only admission. Never substitute a different game for an explicit selection."""
    def validate(candidate, *, live: bool = False):
        if not isinstance(candidate, (str, os.PathLike)):
            raise ValueError("Choose the RimWorld folder or its real executable.")
        text = os.fspath(candidate).strip().strip('"')
        given = Path(os.path.expandvars(text)).expanduser()
        exe = given.name.casefold()
        if exe in {GAME_EXE.casefold(), rimworld_port17.GAME_EXE.casefold()} and not given.is_file():
            raise ValueError(f"Selected game executable was not found: {given}")
        root = given.parent.resolve() if exe == rimworld_port17.GAME_EXE.casefold() else normalize_game_path(candidate)
        version = _game_version(root)
        if version == rimworld_port17.VERSION:
            try:
                if api_url not in (PUBLIC_API, PUBLIC_API + "/", "http://localhost:8765", "http://localhost:8765/"):
                    raise ValueError(f"Use the verified local RIMAPI endpoint: {PUBLIC_API}.")
                _content17(root)
                return rimworld_port17.validate(root, api_url, running=live)
            except (OSError, ValueError) as exc:
                raise UnsupportedGameError(root, version, str(exc), launch=True) from exc
        if (root / rimworld_port17.GAME_EXE).is_file() or (root / "RimWorld.runtimeconfig.json").is_file():
            raise UnsupportedGameError(root, version, f"only the verified {rimworld_port17.VERSION} port is admitted", launch=True)
        return validate_game_path(candidate)

    if selected:
        return validate(selected, live=running)
    found = discover_game_paths(validator=validate)
    if not found:
        raise ValueError("No supported RimWorld installation found. Select its actual folder.")
    # Select by installation first. A stopped game or foreign listener is not
    # permission to try a different library for the same configured API URL.
    return validate(found[0], live=True) if running else found[0]


def _content17(root: Path) -> None:
    # A profile template is not evidence that the game actually contains the content.
    folders = ("Core", "Royalty", "Ideology", "Biotech", "Anomaly")
    data = root / "Data"
    rimworld_port17._plain(data)
    if {p.name.casefold() for p in data.iterdir() if p.is_dir()} != {name.casefold() for name in folders}:
        raise ValueError("This setup requires exactly Core, Royalty, Ideology, Biotech and Anomaly; no other installed DLC is verified.")
    for folder, expected in zip(folders, rimworld_port17.ACTIVE_IDS[1:-1]):
        try:
            rimworld_port17._plain(data / folder)
            rimworld_port17._plain(data / folder / "About")
            about = rimworld_port17._xml(data / folder / "About/About.xml")
        except (OSError, ValueError, ET.ParseError) as exc:
            raise ValueError(f"Missing or unreadable installed content: {folder}.") from exc
        if (about.findtext("packageId") or "").strip().lower() != expected:
            raise ValueError(f"Unexpected installed content ID in Data/{folder}.")
    for name, digest in CORE17.items():
        if rimworld_port17._sha(root / name) != digest:
            raise ValueError(f"Unverified Core data: {name}")


def preparation_game(value: str | os.PathLike[str]) -> Path:
    """Read-only eligibility before assembling files; no installed mod/profile required."""
    root = Path(os.path.expandvars(os.fspath(value).strip().strip('"'))).expanduser().resolve()
    if root.name.casefold() == rimworld_port17.GAME_EXE.casefold() and root.is_file():
        root = root.parent
    if _game_version(root) != rimworld_port17.VERSION or any((root / marker).exists() for marker in
           (GAME_EXE, "UnityPlayer.dll", "RimWorldWin64_Data")):
        raise ValueError(f"Select a clean Windows RimWorld {rimworld_port17.VERSION} directory.")
    for name, digest in rimworld_port17.GAME_FILES.items():
        if rimworld_port17._sha(root / name) != digest:
            raise ValueError(f"Unverified file in the selected game: {name}")
    _content17(root)
    return root


@dataclass(frozen=True)
class SetupTarget:
    game: Path
    mode: str


def setup_target(selected: str | os.PathLike[str] = "", *, preinstall: bool = False) -> SetupTarget:
    """Normally require a ready installation. Preinstall admits the exact game for inspection only."""
    def check(value):
        if preinstall:
            given = Path(os.path.expandvars(os.fspath(value).strip().strip('"'))).expanduser()
            if given.name.casefold() in {GAME_EXE.casefold(), rimworld_port17.GAME_EXE.casefold()}:
                if not given.is_file():
                    raise ValueError(f"Selected game executable was not found: {given}")
                root = given.parent.resolve()
            else:
                root = given.resolve()
            if _game_version(root) == rimworld_port17.VERSION:
                try:
                    if given.absolute() != given.resolve():
                        raise ValueError("Choose the actual game path, not a linked or redirected selection.")
                    return SetupTarget(preparation_game(root), "1.7")
                except (OSError, ValueError) as exc:
                    raise UnsupportedGameError(root, rimworld_port17.VERSION, str(exc), launch=True) from exc
        root = require_launch_path(value, api_url=PUBLIC_API)
        if _game_version(root) == rimworld_port17.VERSION:
            return SetupTarget(root, "1.7")
        return SetupTarget(validate_game_path(root), "1.6")

    if selected:
        return check(selected)
    paths = discover_game_paths(validator=lambda candidate: check(candidate).game)
    if not paths:
        raise ValueError("RimWorld was not found. Select the installed game folder.")
    return check(paths[0])


def windows_user_sid() -> str:
    """Bind elevated setup to the original user even when account data paths are redirected."""
    whoami = Path(os.environ["SystemRoot"]) / "System32/whoami.exe"
    try:
        result = subprocess.check_output([str(whoami), "/user", "/fo", "csv", "/nh"], timeout=5,
                                         stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    except (OSError, subprocess.SubprocessError) as exc:
        raise ValueError("Cannot verify the Windows user for setup.") from exc
    match = re.search(rb',"(S-1-[0-9]+(?:-[0-9]+)+)"\s*$', result)
    if not match:
        raise ValueError("Cannot verify the Windows user for setup.")
    return match.group(1).decode("ascii")


def mod_setup_plan(target: SetupTarget) -> dict:
    """No acquisition or target writes. The ordinary 1.6 flow has no 1.7 transaction."""
    if target.mode == "1.6":
        return {"game": str(target.game), "ready": True, "changes": [], "token": None}
    from rimworld17_install import inspect_mods

    plan = inspect_mods(target.game)
    changes = plan["changes"]
    allowed = {"Mods/RIMAPI", "Mods/Harmony", "Config/ModsConfig.xml", "Config/Mod_RIMAPI_RIMAPI_Mod.xml"}
    if (Path(plan["game"]) != target.game or not isinstance(changes, list) or not set(changes) <= allowed
            or len(set(changes)) != len(changes) or type(plan["ready"]) is not bool or plan["ready"] != (not changes)
            or not isinstance(plan["token"], str) or not plan["token"]):
        raise ValueError("Invalid 1.7 change plan. No installation was authorized.")
    return plan


def apply_mod_setup(target: SetupTarget, token: str, application: Path, data: Path, *, progress=None) -> dict:
    """Apply only the reviewed token. Never rediscover another game or refresh consent."""
    if target.mode != "1.7" or not token:
        raise ValueError("An explicit confirmation for this specific 1.7 change plan is required.")
    validate_setup_locations(target, application, data)
    backups = data / "mod-backups"
    validate_setup_locations(target, application, backups)
    from rimworld17_install import install_mods

    vendor = application / "vendor/RIMAPI-1.7"
    result = install_mods(target.game, expected_token=token, backup_root=backups,
                          bundled=vendor if vendor.is_dir() else None, progress=progress)
    if result.get("ready") is not True:
        raise ValueError("The 1.7 mod transaction did not report a ready installation.")
    return result


def setup_config(install_dir: Path, config_path: Path, target: SetupTarget, device: str) -> None:
    """Preserve unrelated options; refuse broken JSON and back up an existing file before changing it."""
    validate_setup_locations(target, install_dir, config_path.parent)
    for source in (config_path, install_dir / "rimworld-autopilot.json", install_dir / "laya-control.json"):
        if source.is_file():
            old = json.loads(source.read_text(encoding="utf-8-sig"))
            if not isinstance(old, dict):
                raise ValueError(f"Invalid settings in {source.name}; your file was not replaced.")
            break
    else:
        old = {}
    result = dict(old, python_exe=str(install_dir / ".venv/Scripts/python.exe"),
                  director_script=str(install_dir / "colony_director.py"), device=device,
                  rimworld_path=str(target.game), api_url=PUBLIC_API if target.mode == "1.7" else old.get("api_url") or PUBLIC_API)
    if config_path.is_file() and result == old:
        return
    config_path.parent.mkdir(parents=True, exist_ok=True)
    if config_path.exists():
        shutil.copy2(config_path, config_path.with_name(f"{config_path.name}.{uuid4().hex[:12]}.bak"))
    name = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=config_path.parent, delete=False) as handle:
            name = handle.name
            json.dump(result, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
        Path(name).replace(config_path)
    finally:
        if name:
            Path(name).unlink(missing_ok=True)


def validate_setup_locations(target: SetupTarget, application: Path, data: Path) -> None:
    protected = [target.game]
    if target.mode == "1.7":
        protected.append(rimworld_port17._profile().resolve())
    for path in (application.resolve(), data.resolve()):
        if path.parent == path or any(p == path or p in path.parents or path in p.parents for p in protected):
            raise ValueError("Choose an application/configuration directory separate from the game and its save profile.")
    if target.mode == "1.7":
        for item in (".venv", "model-device.json"):
            path = application.resolve() / item
            if path.resolve() != path or path.is_symlink():
                raise ValueError(f"Refusing to configure a linked {item}.")


def validate_application_path(destination: Path, source: Path, game: Path) -> Path:
    destination, source, game = destination.resolve(), source.resolve(), game.resolve()
    if (destination.parent == destination or destination == game or destination in game.parents or game in destination.parents
            or destination in source.parents or source in destination.parents):
        raise ValueError("Choose a separate application folder, outside RimWorld and the source package.")
    return destination


def prepare_mod_directory(game: Path) -> Path:
    game = validate_game_path(game)
    mods = game / "Mods"
    # A genuine 1.6 executable must not authorize a write through a Mods
    # junction into a different installation (including the verified 1.7 port).
    if (mods.resolve() != mods or mods.is_symlink() or
            (mods.exists() and getattr(mods.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)):
        raise ValueError("The selected game's Mods folder is linked; refusing to write through it.")
    mods.mkdir(parents=True, exist_ok=True)
    # Fail before downloading packages/model when this location is not writable.
    with tempfile.TemporaryFile(dir=mods):
        pass
    target = mods / "RIMAPI"
    if target.resolve() != target or target.is_symlink():
        raise ValueError("The RIMAPI target points outside the selected Mods folder.")
    return mods


def copy_mod_dependencies(source: Path, destination: Path) -> None:
    """RimWorld loads assemblies from the version folder, not Libraries."""
    for target_name, source_name in MOD_DEPENDENCIES.items():
        dependency = source / source_name
        if not dependency.is_file():
            raise FileNotFoundError(dependency)
        target = destination / target_name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(dependency, target)


def install_mod(source: Path, game: Path, backup_root: Path) -> Path:
    """Stage first; keep old mods outside Mods to avoid duplicate package IDs."""
    source = source.resolve()
    for relative in ("About/About.xml", "1.6/Assemblies/RIMAPI.dll", *MOD_DEPENDENCIES.values()):
        if not (source / relative).is_file():
            raise FileNotFoundError(source / relative)
    mods = prepare_mod_directory(game)
    target = mods / "RIMAPI"
    stage = mods / f".RIMAPI-install-{uuid4().hex}"
    backup_root = backup_root.resolve()
    if backup_root == mods or mods in backup_root.parents:
        raise ValueError("Mod backups must stay outside RimWorld's Mods folder.")
    backup = backup_root / f"RIMAPI-{datetime.now():%Y%m%d-%H%M%S}-{uuid4().hex[:8]}"
    moved = False
    try:
        shutil.copytree(source, stage)
        copy_mod_dependencies(source, stage)
        if target.exists():
            backup_root.mkdir(parents=True, exist_ok=True)
            shutil.move(str(target), str(backup))
            moved = True
        stage.replace(target)
    except Exception:
        if moved and not target.exists():
            shutil.move(str(backup), str(target))
        raise
    finally:
        if stage.exists() and stage.resolve().parent == mods:
            shutil.rmtree(stage)
    return target


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--validate", default="")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--launch-check", action="store_true", help="Read-only admission for the control center")
    modes.add_argument("--setup-check", action="store_true", help="Validate a prepared game, without installing anything")
    modes.add_argument("--setup-plan", action="store_true", help="Read-only setup preview, including a fresh 1.7 game")
    modes.add_argument("--apply-setup-mods", action="store_true", help="Apply a specifically confirmed 1.7 mod plan")
    parser.add_argument("--plan-token", help="Token from the exact preview that was confirmed")
    modes.add_argument("--configure-source", type=Path, metavar="DIR", help="Save source-mode application settings (no game writes)")
    parser.add_argument("--running", action="store_true", help="Also verify the 1.7 listener and its owning game/profile")
    parser.add_argument("--api-url", default="http://127.0.0.1:8765")
    modes.add_argument("--install-mod", type=Path)
    parser.add_argument("--expected-mode", choices=("1.6", "1.7"))
    parser.add_argument("--application-dir", type=Path, help="Preflight the source application destination as well")
    parser.add_argument("--device", choices=("auto", "cpu", "cuda"), default="auto")
    parser.add_argument("--game", type=Path)
    parser.add_argument("--backup-root", type=Path)
    args = parser.parse_args()
    try:
        if (args.running and not args.launch_check) or (args.install_mod and args.launch_check):
            parser.error("--running requires --launch-check, which cannot be combined with installation")
        if args.launch_check:
            print(require_launch_path(args.validate, api_url=args.api_url, running=args.running))
            raise SystemExit(0)
        if args.setup_plan or args.apply_setup_mods:
            if args.apply_setup_mods and not (args.validate and args.application_dir and args.plan_token):
                parser.error("--apply-setup-mods requires --validate, --application-dir and --plan-token")
            target = setup_target(args.validate, preinstall=True)
            if args.application_dir:
                validate_setup_locations(target, args.application_dir, args.application_dir)
            if args.setup_plan:
                plan = mod_setup_plan(target)
                print(json.dumps(dict(plan, path=str(target.game), mode=target.mode), ensure_ascii=True))
            else:
                result = apply_mod_setup(target, args.plan_token, args.application_dir, args.application_dir,
                                         progress=lambda text: print(text, flush=True))
                if result["backup"]:
                    print(f"Backup: {result['backup']}", flush=True)
                if setup_target(target.game) != target:
                    raise ValueError("The selected game changed during installation.")
            raise SystemExit(0)
        if args.setup_check or args.configure_source:
            target = setup_target(args.validate)
            if args.application_dir:
                validate_setup_locations(target, args.application_dir, args.application_dir)
            if args.expected_mode and args.expected_mode != target.mode:
                raise ValueError("The game changed during setup; configuration was not saved.")
            if args.configure_source:
                source = args.configure_source.resolve()
                validate_application_path(source, source, target.game)
                setup_config(source, source / "rimworld-autopilot.json", target, args.device)
            print(json.dumps({"path": str(target.game), "mode": target.mode}, ensure_ascii=True))
            raise SystemExit(0)
        if args.install_mod:
            if not args.game or not args.backup_root:
                parser.error("--install-mod requires --game and --backup-root")
            print(install_mod(args.install_mod, args.game, args.backup_root))
            raise SystemExit(0)
        print(require_game_path(args.validate))
    except (ValueError, OSError, RuntimeError, ImportError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
