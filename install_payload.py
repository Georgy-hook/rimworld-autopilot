"""Copy only the files needed by an installed RimWorld Autopilot."""

from __future__ import annotations

import argparse
import hashlib
import shutil
from pathlib import Path
import rimworld_port17
from rimworld_installation import MOD_DEPENDENCIES, copy_mod_dependencies


RUNTIME_FILES = (
    "VERSION",
    "app_version.py",
    "RimWorld-Autopilot.exe",
    "RimWorld-Autopilot-Setup.exe",
    "rimworld_installation.py",
    "rimworld_port17.py",
    "Prepare-RimWorld17.py",
    "SETUP-RIMWORLD17.md",
    "colony_architect.py",
    "colony_actions.py",
    "colony_capabilities.py",
    "colony_decision_context.py",
    "colony_manufacturing.py",
    "colony_modules.py",
    "colony_reasoning.py",
    "colony_retry.py",
    "colony_labor.py",
    "colony_storage.py",
    "colony_stewardship.py",
    "colony_mining.py",
    "colony_outcomes.py",
    "colony_plan.py",
    "colony_production.py",
    "colony_society.py",
    "colony_progression.py",
    "colony_specialists.py",
    "colony_sustenance.py",
    "colony_husbandry.py",
    "colony_resilience.py",
    "colony_medical_recovery.py",
    "colony_fire_safety.py",
    "colony_mental_safety.py",
    "colony_downed_combat.py",
    "colony_wildlife.py",
    "colony_inspirations.py",
    "colony_affordances.py",
    "colony_sessions.py",
    "colony_shipbuilding.py",
    "colony_combat.py",
    "colony_combat_continuation.py",
    "colony_director.py",
    "colony_events.py",
    "colony_quests.py",
    "colony_growth.py",
    "colony_expeditions.py",
    "colony_professions.py",
    "colony_strategy.py",
    "laya_decisions.py",
    "laya_runtime.py",
    "laya_preferences.py",
    "rimworld_laya.py",
    "stream_observer.py",
    "requirements.txt",
    "LICENSE",
    "THIRD_PARTY_NOTICES.md",
)

MOD_FILES = (
    "LICENSE",
    "1.6/Assemblies/RIMAPI.dll",
)
MOD_FOLDERS = ("About", "Languages", "Libraries")


def modern_payload_files(source: Path) -> list[Path]:
    """Select runtime-only content; do not ship source/build trees in the application payload."""
    paths = [Path("LICENSE")]
    for folder in ("1.7", "About", "Languages", "ThirdParty"):
        paths.extend(p.relative_to(source) for p in (source / folder).rglob("*") if p.is_file())
    files = sorted(paths, key=Path.as_posix)
    records = "".join(f"{path.as_posix()}\0{rimworld_port17._sha(source / path)}\n" for path in files)
    if (len(files), hashlib.sha256(records.encode()).hexdigest()) != rimworld_port17.PACKAGES["RIMAPI"]:
        raise ValueError("Invalid RIMAPI 1.12.0.1 runtime in vendor/RIMAPI-1.7; no files installed.")
    return files


def copy_install_payload(source: Path, destination: Path) -> None:
    """Install the GUI, Python director, dependencies list, and playable mod.

    Source releases keep documentation and build sources; the installed app does
    not need them. Existing user configuration and virtual environments in the
    destination are deliberately left untouched.
    """
    source = source.resolve()
    destination = destination.resolve()
    if source == destination:
        return
    for name in RUNTIME_FILES:
        candidate = source / name
        if name.endswith(".exe") and not candidate.is_file():
            candidate = source / "dist" / name
        if not candidate.is_file():
            raise FileNotFoundError(candidate)
    mod = source / "vendor" / "RIMAPI"
    for name in (*MOD_FILES, *MOD_DEPENDENCIES.values()):
        if not (mod / name).is_file():
            raise FileNotFoundError(mod / name)
    for name in MOD_FOLDERS:
        if not (mod / name).is_dir():
            raise FileNotFoundError(mod / name)

    modern = source / "vendor/RIMAPI-1.7"
    modern_files = modern_payload_files(modern)

    destination.mkdir(parents=True, exist_ok=True)
    for name in modern_files:
        target = destination / "vendor/RIMAPI-1.7" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(modern / name, target)
    for name in RUNTIME_FILES:
        candidate = source / name
        if name.endswith(".exe") and not candidate.is_file():
            candidate = source / "dist" / name
        shutil.copy2(candidate, destination / name)
    destination_mod = destination / "vendor" / "RIMAPI"
    for name in MOD_FILES:
        target = destination_mod / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(mod / name, target)
    for name in MOD_FOLDERS:
        shutil.copytree(mod / name, destination_mod / name, dirs_exist_ok=True)
    copy_mod_dependencies(mod, destination_mod)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    arguments = parser.parse_args()
    copy_install_payload(arguments.source, arguments.destination)
