"""Read-only inspection and explicitly approved installation of the pinned Windows 1.7 mods."""
from __future__ import annotations

from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path

import rimworld_installation as game_setup
import rimworld_port17 as port
import rimworld17_transaction as tx


# SHA-256 of the exact previously deployed ordinary 1.6 package manifests, not just the DLL or About ID.
LEGACY = {
    "Harmony": frozenset({(14, "7cf76ea8350217748111c897ae953d3799a1aaaf368b48d88e659c6bb4756f36")}),
    "RIMAPI": frozenset({
        (20, "15490ff5fe83691c6701e3966114c9af8ad0702a0f272f8d52eb9ea11fb5cc4c"),
        (20, "39a6907cb8a926fc326f0961e053e491cddb4d8e027b4e48383267882c9ec0c0"),  # public 0.0.8
        (20, "55535e92a88c4d1131ad91abd9d4e177310fb79cb8ccc23a89480dcf5ea8f0ac"),  # public 0.0.9
    }),
}
MODS = ("Harmony", "RIMAPI")
XML = ("ModsConfig.xml", "Mod_RIMAPI_RIMAPI_Mod.xml")


def _steam_libraries(root: Path):
    # Steam can keep the selected game and an app's Workshop content in different libraries.
    steam, _ = game_setup._registry_paths()
    known = {Path(os.environ[k]) / "Steam" for k in ("ProgramFiles", "ProgramFiles(x86)") if k in os.environ}
    if root.parent.name.casefold() == "common" and root.parents[1].name.casefold() == "steamapps":
        known.add(root.parents[2])
    known.update(steam)
    libraries = set(known)
    for directory in known:
        for rel in ("steamapps/libraryfolders.vdf", "config/libraryfolders.vdf"):
            path = tx.plain(directory / rel)
            if not path.exists():
                continue
            folders = game_setup._read_keyvalues(path).get("libraryfolders")
            tx.require(isinstance(folders, dict), "Cannot verify registered Steam Workshop libraries.")
            for key, item in folders.items():
                if key.isdecimal():
                    text = item.get("path") if isinstance(item, dict) else item
                    tx.require(isinstance(text, str) and text.strip(), "Invalid Steam library location.")
                    libraries.add(tx.plain(Path(text)))
    return sorted(libraries)


def _reject_conflicts(game: Path) -> None:
    bases = [game / "Mods", *(library / "steamapps/workshop/content/294100" for library in _steam_libraries(game))]
    for base in bases:
        if not tx.plain(base).exists():
            continue
        tx.require(base.is_dir(), "Expected an ordinary mod library directory.")
        for entry in base.iterdir():
            tx.plain(entry)
            if base == bases[0] and entry.name in MODS:
                continue
            if not entry.is_dir():
                continue
            about = tx.plain(entry / "About/About.xml")
            if not about.exists():
                continue
            fields = port._xml(about).findall("packageId")
            tx.require(len(fields) <= 1, "Ambiguous package ID in a mod library.")
            if fields and (fields[0].text or "").strip().casefold() in port.ACTIVE_IDS:
                raise ValueError("Duplicate active mod ID in local Mods or Steam Workshop; resolve it before setup.")


def _package_identities(record: dict) -> tuple[int, str]:
    files = record["files"]
    payload = "".join(f"{rel}\0{value}\n" for rel, value in sorted(files.items()))
    return len(files), hashlib.sha256(payload.encode()).hexdigest()


@dataclass
class _Plan:
    game: Path
    profile: Path
    targets: dict[str, Path]
    before: dict[str, dict | None]
    desired_xml: dict[str, str]
    changes: list[str]
    token: str

    def public(self) -> dict:
        return {"game": str(self.game), "changes": list(self.changes), "token": self.token, "ready": not self.changes}


def _plan(game: Path, owned_markers=(), created=None) -> _Plan:
    import rimworld17_profile as profile_io

    supplied = tx.plain(Path(game))
    root = supplied.parent if supplied.name.casefold() == port.GAME_EXE.casefold() and supplied.is_file() else supplied
    # Validate path ancestry before the legacy selector resolves anything.
    for name in ("Version.txt", *port.GAME_FILES, *game_setup.CORE17):
        tx.plain(root / name)
    for dlc in ("Core", "Royalty", "Ideology", "Biotech", "Anomaly"):
        tx.plain(root / "Data" / dlc / "About/About.xml")
    tx.require(game_setup.preparation_game(root) == root, "The game selection was redirected.")
    profile = tx.plain(port._profile())
    tx.separate(root, profile)
    for parent in (root, profile):
        marker = tx.plain(parent / tx.MARK)
        if os.path.lexists(marker) and marker not in owned_markers:
            raise ValueError(f"Incomplete or active 1.7 installation. Inspect {marker} and its recorded backup before retrying.")
    _reject_conflicts(root)
    targets = {f"Mods/{name}": root / "Mods" / name for name in MODS}
    targets.update({f"Config/{name}": profile / "Config" / name for name in XML})
    for path in targets.values():
        tx.plain(path)
    changes = []
    before = {}
    for name in MODS:
        key = f"Mods/{name}"
        state = tx.snapshot(targets[key])
        before[key] = state
        if state is not None:
            tx.require(state["type"] == "directory", f"Mods/{name} is not a mod directory.")
            ident = _package_identities(state)
            if ident == port.PACKAGES[name]:
                port._package_ok(targets[key], *port.PACKAGES[name])
                continue
            dirs = {p.as_posix() for rel in state["files"] for p in Path(rel).parents if p != Path(".")}
            if (ident not in LEGACY[name] or dirs != set(state["dirs"])) and (state["files"] or state["dirs"]):
                raise ValueError(f"Unrecognized or modified Mods/{name}. Setup will not replace it; back it up and resolve it yourself.")
        changes.append(key)
    desired = {}
    rendered = profile_io.desired_files(profile)
    tx.require(set(rendered) == set(XML), "Unexpected profile proposal.")
    for name in XML:
        key = f"Config/{name}"
        old = tx.snapshot(targets[key], xml=True)
        before[key] = old
        want = hashlib.sha256(rendered[name]).hexdigest()
        desired[key] = want
        if old is None or old["sha256"] != want:
            changes.append(key)
    parents = [root, root / "Mods", profile, profile / "Config", *targets.values()]
    identity = {str(path): tx.identity(path) for path in parents}
    for path, file_id in (created or {}).items():
        tx.require(file_id == tx.identity(path), "A newly created live folder was replaced during staging.")
        if path in parents:
            identity[str(path)] = None  # Recheck the original token, accounting only for our own mkdirs.
    body = [str(root), str(profile), port.VERSION, port.GAME_FILES, port.PACKAGES, before, desired, changes, identity]
    token = hashlib.sha256(json.dumps(body, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    return _Plan(root, profile, targets, before, desired, changes, token)


def inspect_mods(game: Path) -> dict:
    """No network, temp files, mkdir, restore, or mutation. An incomplete transaction is never ready."""
    return _plan(game).public()


def _readback(plan: _Plan) -> None:
    # Only the transaction that owns the on-disk markers can call this branch. Public
    # admission rejects those markers even if every final target already exists.
    _reject_conflicts(plan.game)
    tx.require(game_setup.preparation_game(plan.game) == plan.game
               and port._validate_installed(plan.game, game_setup.PUBLIC_API) == plan.game
               and tx.plain(port._profile()) == plan.profile,
               "Final setup target or selected profile differs from the approved plan.")
    tx.require(port._profile_port(plan.profile, game_setup.PUBLIC_API) == 8765, "Final RIMAPI loopback settings differ.")


def _notify(progress, message: str) -> None:
    if progress is not None:
        progress(message)


def install_mods(game: Path, *, expected_token: str, backup_root: Path, bundled: Path | None = None, progress=None) -> dict:
    """Consume an affirmative plan token. Stale/cancelled/unrecognized inputs cannot authorize a write."""
    from rimworld17_packages import stage_packages
    from rimworld17_profile import propose

    plan = _plan(game)
    tx.require(isinstance(expected_token, str) and plan.token == expected_token, "Installation plan changed; review a new plan.")
    if not plan.changes:
        result = game_setup.setup_target(plan.game)
        tx.require(result.game == plan.game and result.mode == "1.7" and tx.plain(port._profile()) == plan.profile,
                   "The already-installed target or selected profile changed.")
        return {"ready": True, "backup": None, "changed": []}
    backup = tx.plain(Path(backup_root))
    temp = tx.temp_root()
    protected = [plan.game, plan.profile, *(lib / "steamapps" for lib in _steam_libraries(plan.game))]
    if bundled is not None:
        bundled = tx.plain(Path(bundled))
        protected.append(bundled)
    for path in protected:
        tx.separate(backup, path)
        tx.require(not temp.is_relative_to(path), "The private staging directory must be outside the game, profile and packages.")
    tx.require(backup != backup.parent and not temp.is_relative_to(backup), "Choose a dedicated backup folder outside the temporary staging root.")
    if backup.exists():
        tx.require(backup.is_dir(), "The backup root is not a directory.")
    tx.ensure_idle()
    with tx.mutexes(plan.game, plan.profile), tx.pin_dirs(temp):
        tx.require(_plan(game).token == expected_token, "Installation plan changed before staging.")
        _notify(progress, "Preparing verified 1.7 mods and private configuration proposals...")
        with tx.private_stage(temp) as stage:
            proposed = stage / "Config"
            packages = stage / "Mods"
            mods = [name for name in MODS if f"Mods/{name}" in plan.changes]
            if mods:
                stage_packages(packages, mods, bundled=bundled, progress=progress)
            tx.require({p.name for p in packages.iterdir()} == set(mods), "Unexpected acquired package set.")
            verified = {}
            for name in mods:
                state = tx.snapshot(packages / name)
                tx.require(state is not None and state["type"] == "directory" and _package_identities(state) == port.PACKAGES[name],
                           f"Acquired {name} does not match the pinned package.")
                verified[f"Mods/{name}"] = state
                port._package_ok(packages / name, *port.PACKAGES[name])
            propose(plan.profile, proposed)
            tx.require({p.name for p in proposed.iterdir()} == set(XML), "Unexpected proposed profile files.")
            for key, desired_hash in plan.desired_xml.items():
                state = tx.snapshot(stage / key, xml=True)
                tx.require(state is not None and state["sha256"] == desired_hash, "Proposed XML or ordinary profile changed; review a new plan.")
                if key in plan.changes:
                    verified[key] = state
            tx.require(port._profile_port(stage, game_setup.PUBLIC_API) == 8765, "Proposed profile did not pass 1.7 admission.")
            _notify(progress, "Verified inputs. Checking the approved plan again before backup and installation...")
            tx.ensure_idle()
            tx.require(_plan(game).token == expected_token, "Installation plan changed; no live changes made.")
            location = tx.commit(plan, stage, backup, lambda *args: _plan(game, *args), _readback, verified)
    return {"ready": True, "backup": str(location), "changed": list(plan.changes)}
