"""Prepare just the two ordinary 1.7 mod configuration files, without writing the profile."""

from __future__ import annotations

import os
import stat
from pathlib import Path
from xml.etree import ElementTree as ET

import rimworld_port17 as port


def _load(path: Path, tag: str) -> tuple[ET.Element, bytes | None]:
    if not os.path.lexists(path):
        return ET.Element(tag), None
    info = port._plain(path)
    if not stat.S_ISREG(info.st_mode) or info.st_size > 256 * 1024:
        raise ValueError(f"Unexpected profile file: {path.name}.")
    with path.open("rb") as stream:
        raw = stream.read(256 * 1024 + 1)
    if len(raw) != info.st_size:
        raise ValueError(f"The profile changed while reading {path.name}.")
    try:
        parser = ET.XMLParser(target=ET.TreeBuilder(insert_comments=True, insert_pis=True))
        root = ET.fromstring(raw, parser=parser)
    except ET.ParseError as exc:
        raise ValueError(f"Invalid {path.name}; the original was not changed.") from exc
    if root.tag != tag:
        raise ValueError(f"Unexpected {path.name}; the original was not changed.")
    return root, raw


def _node(parent: ET.Element, key: str) -> ET.Element:
    items = parent.findall(key)
    if len(items) > 1:
        raise ValueError(f"Ambiguous existing profile setting: {key}. No live settings were changed.")
    return items[0] if items else ET.SubElement(parent, key)


def _serialize(root: ET.Element) -> bytes:
    ET.indent(root)
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def _mods(path: Path) -> bytes:
    root, original = _load(path, "ModsConfigData")
    active = _node(root, "activeMods")
    items = [child for child in active if isinstance(child.tag, str)]
    ids = tuple((child.text or "").strip().lower() for child in items)
    if any(child.tag != "li" for child in items) or any(package not in port.ACTIVE_IDS for package in ids):
        raise ValueError("Extra active mods/DLC detected. Keep the current profile or explicitly choose the supported loadout in-game.")
    version = _node(root, "version")
    if original is not None and ids == port.ACTIVE_IDS and version.text == port.VERSION:
        return original
    if ids != port.ACTIVE_IDS:
        for child in items:
            active.remove(child)
        for package in port.ACTIVE_IDS:
            ET.SubElement(active, "li").text = package
    version.text = port.VERSION
    if root.find("knownExpansions") is None:
        known = ET.SubElement(root, "knownExpansions")
        for package in port.ACTIVE_IDS[2:-1]:
            ET.SubElement(known, "li").text = package
    return _serialize(root)


def _settings(path: Path) -> bytes:
    root, original = _load(path, "SettingsBlock")
    values = _node(root, "ModSettings")
    cls = "RIMAPI.RIMAPI_Settings"
    if values.get("Class", cls) != cls:
        raise ValueError("Unexpected RIMAPI settings type; the original was not changed.")
    changed = values.get("Class") != cls
    values.set("Class", cls)
    for key, value in (("serverIP", "127.0.0.1"), ("serverPort", "8765"), ("enableCaching", "False")):
        item = _node(values, key)
        already_set = item.text == value
        if key == "enableCaching":
            already_set = (item.text or "").lower() == "false"
        if not already_set:
            item.text = value
            changed = True
    return original if original is not None and not changed else _serialize(root)


def desired_files(profile: Path) -> dict[str, bytes]:
    """Compute the proposed XML by reading only the two relevant profile files."""
    config = profile / "Config"
    for folder in (profile, config):
        if os.path.lexists(folder) and not stat.S_ISDIR(port._plain(folder).st_mode):
            raise ValueError("Unexpected ordinary profile directory.")
    return {
        "ModsConfig.xml": _mods(config / "ModsConfig.xml"),
        "Mod_RIMAPI_RIMAPI_Mod.xml": _settings(config / "Mod_RIMAPI_RIMAPI_Mod.xml"),
    }


def propose(profile: Path, destination: Path) -> None:
    """Put the proposals in a new staging directory, not in the profile."""
    files = desired_files(profile)
    destination.mkdir()
    for name, data in files.items():
        with (destination / name).open("xb") as out:
            out.write(data)
