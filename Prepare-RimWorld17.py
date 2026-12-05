"""Prepare verified mod folders and proposed XML in a NEW directory; never install them."""
from __future__ import annotations

import argparse
import hashlib
import os
import shutil
import tempfile
import zipfile
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree as ET

import rimworld_port17 as port
from rimworld_installation import preparation_game


RIMAPI_ZIP = "b09c6373d012712e0435909ec228240a7d3745c0ff779fefeff8268194a2873b"
HARMONY_ZIP = "11915764d4546c487a897b014aff5669feaaa2dcb5d7ea917c46fc2a38d30d69"
HARMONY_FILES = frozenset((
    "1.7/Assemblies/0Harmony.dll", "1.7/Assemblies/HarmonyMod.dll", "1.7/Assemblies/HarmonyMod.RuntimeIL.dll",
    "About/About.xml", "About/Manifest.xml", "About/ModIcon.png", "About/Preview.png", "About/PublishedFileId.txt",
    "LICENSE", "LoadFolders.xml",
))


def unpack(archive: Path, target: Path, digest: str, prefix: str, allow: frozenset[str] | None = None) -> None:
    # Hash and read the same open file. Never extract the whole official Harmony ZIP.
    with archive.open("rb") as source:
        h = hashlib.sha256()
        for block in iter(lambda: source.read(1024 * 1024), b""):
            h.update(block)
        if h.hexdigest() != digest:
            raise ValueError(f"Wrong archive SHA-256 for {target.name}. Obtain the exact release ZIP in the guide.")
        source.seek(0)
        with zipfile.ZipFile(source) as z:
            for info in z.infolist():
                if info.is_dir():
                    continue
                member = info.filename
                if not member.startswith(prefix):
                    raise ValueError("Unexpected archive layout.")
                rel = member[len(prefix):]
                parts = PurePosixPath(rel).parts
                if not parts or rel != "/".join(parts) or ".." in parts or ":" in rel or "\\" in rel or rel.startswith("/"):
                    raise ValueError("Unexpected archive member path.")
                if allow is not None and rel not in allow:
                    continue
                out = target.joinpath(*parts)
                out.parent.mkdir(parents=True, exist_ok=True)
                with z.open(info) as src, out.open("xb") as dst:
                    shutil.copyfileobj(src, dst)
    port._package_ok(target, *port.PACKAGES[target.name])


def xml_source(file: Path, tag: str) -> ET.Element:
    if not file.exists():
        return ET.Element(tag)
    root = port._xml(file)
    if root.tag != tag:
        raise ValueError(f"Unexpected {file.name}; original file was not changed.")
    return root


def node(parent: ET.Element, key: str) -> ET.Element:
    items = parent.findall(key)
    if len(items) > 1:
        raise ValueError(f"Ambiguous existing profile setting: {key}. No live settings were changed.")
    return items[0] if items else ET.SubElement(parent, key)


def propose(profile: Path, destination: Path) -> None:
    config = profile / "Config"
    mods = xml_source(config / "ModsConfig.xml", "ModsConfigData")
    active = node(mods, "activeMods")
    if any(li.tag != "li" or (li.text or "").strip().lower() not in port.ACTIVE_IDS for li in active):
        raise ValueError("Extra active mods/DLC detected. Keep your backup; choose the supported loadout yourself before retrying.")
    for li in list(active):
        active.remove(li)
    for package in port.ACTIVE_IDS:
        ET.SubElement(active, "li").text = package
    node(mods, "version").text = port.VERSION
    if mods.find("knownExpansions") is None:
        known = ET.SubElement(mods, "knownExpansions")
        for package in port.ACTIVE_IDS[2:-1]:
            ET.SubElement(known, "li").text = package
    settings = xml_source(config / "Mod_RIMAPI_RIMAPI_Mod.xml", "SettingsBlock")
    values = node(settings, "ModSettings")
    if values.get("Class", "RIMAPI.RIMAPI_Settings") != "RIMAPI.RIMAPI_Settings":
        raise ValueError("Unexpected RIMAPI settings type; original file was not changed.")
    values.set("Class", "RIMAPI.RIMAPI_Settings")
    for key, value in (("serverIP", "127.0.0.1"), ("serverPort", "8765"), ("enableCaching", "False")):
        node(values, key).text = value
    destination.mkdir()
    for name, root in (("ModsConfig.xml", mods), ("Mod_RIMAPI_RIMAPI_Mod.xml", settings)):
        ET.indent(root)
        with (destination / name).open("xb") as out:
            ET.ElementTree(root).write(out, encoding="utf-8", xml_declaration=True)


def prepare(game: Path, rimapi: Path, harmony: Path, output: Path) -> Path:
    root = preparation_game(game)
    profile = port._profile()
    out = output.expanduser().absolute()
    if out.parent == out or out.exists() or out.resolve() != out or out.is_symlink() or not out.parent.is_dir():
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
        print("Review Proposed-Config, back up the existing folders/files, then follow SETUP-RIMWORLD17.md.")
    except (OSError, ValueError, zipfile.BadZipFile) as exc:
        parser.exit(1, f"{exc}\n")
