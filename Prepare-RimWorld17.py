"""Optional offline preparation for 1.7, using the same checks as the graphical setup."""
from __future__ import annotations

import argparse
import os
import tempfile
import zipfile
from pathlib import Path

import rimworld_port17 as port
from rimworld17_packages import HARMONY_FILES, HARMONY_ZIP, RIMAPI_ZIP, unpack
from rimworld17_profile import propose
from rimworld_installation import preparation_game


def prepare(game: Path, rimapi: Path, harmony: Path, output: Path) -> Path:
    root = preparation_game(game)
    profile = port._profile()
    out = output.expanduser().absolute()
    if out.parent == out or os.path.lexists(out) or out.resolve() != out or not out.parent.is_dir():
        raise ValueError("Choose a NEW staging folder under an existing directory. Existing folders and links are not reused.")
    for protected in (root, profile.resolve()):
        if out == protected or protected in out.parents or out in protected.parents:
            raise ValueError("The staging folder must be outside the game and the ordinary profile.")
    with tempfile.TemporaryDirectory(prefix=".rimworld17-", dir=out.parent) as temporary:
        stage = Path(temporary) / "prepared"
        stage.mkdir()
        unpack(rimapi, stage / "Mods/RIMAPI", RIMAPI_ZIP, "RIMAPI/")
        unpack(harmony, stage / "Mods/Harmony", HARMONY_ZIP, "HarmonyMod/", HARMONY_FILES)
        propose(profile, stage / "Proposed-Config")
        if os.path.lexists(out):
            raise FileExistsError(out)
        stage.rename(out)
    return out


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", required=True, type=Path)
    parser.add_argument("--rimapi-zip", required=True, type=Path)
    parser.add_argument("--harmony-zip", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    try:
        print(f"Prepared, NOT installed: {prepare(args.game, args.rimapi_zip, args.harmony_zip, args.output)}")
        print(f"Ordinary profile: {port._profile()}")
        print("Nothing has been written to the game. See SETUP-RIMWORLD17.md for installation or rollback.")
    except (OSError, ValueError, zipfile.BadZipFile) as exc:
        parser.exit(1, f"{exc}\n")
