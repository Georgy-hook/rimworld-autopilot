"""Read-only admission for one verified Windows game + ordinary RIMAPI port.

These are release pins, not configurable paths to trust or instructions to install.
The 1.6 installer must never call this module to authorize a write into Mods.
"""

from __future__ import annotations

import ctypes
import hashlib
import os
import socket
import stat
import struct
from pathlib import Path
from urllib.parse import urlsplit
from xml.etree import ElementTree as ET


VERSION = "1.7.5028 rev893"
GAME_EXE = "RimWorld.exe"
# Release-1.7 candidate 4, official Harmony for RimWorld v3.0.4.0, rev893 player.
GAME_FILES = {
    GAME_EXE: "c8048feb4f3e83c7272655a412239ec9a3a582fd8520cf45bd26745f08de7c79",
    "RimWorld.dll": "4432738c21a09a891802885336bc196e10ae23c8500984506a95731861fe1515",
    "Assembly-CSharp.dll": "2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919",
    "RimWorld.runtimeconfig.json": "d619166d276857a7fddfbf2dcf3ed2d6fee126f7d80d20e57e2dca00e1789bf2",
}
# SHA-256 of sorted UTF-8 "relative/path\0lowercase-file-sha256\n" records.
# Includes all DLLs, About and LoadFolders metadata. Extra files are not ignored.
PACKAGES = {
    "RIMAPI": (31, "e189cb2174ec1ce8cb18a7f6114ae5ccf5b6fc9564f60c15e9adcddd6dc5f052"),
    "Harmony": (10, "29b9281e39f68fbed3dbd9493a7960ccd45d288ddc1b501ba944040f406b6050"),
}
ACTIVE_IDS = ("brrainz.harmony", "ludeon.rimworld", "ludeon.rimworld.royalty", "ludeon.rimworld.ideology",
              "ludeon.rimworld.biotech", "ludeon.rimworld.anomaly", "redeyedev.rimapi")


def _check(ok: bool, reason: str) -> None:
    if not ok:
        raise ValueError(reason)


def _plain(path: Path) -> os.stat_result:
    info = path.lstat()
    linked = stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
    _check(not linked, f"Linked path is not a verified port file: {path.name}")
    return info


def _sha(path: Path) -> str:
    info = _plain(path)
    _check(stat.S_ISREG(info.st_mode) and info.st_size <= 32 * 1024 * 1024, f"Unexpected file: {path.name}")
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def _package_ok(root: Path, count: int, digest: str) -> None:
    """Reject links, missing, substituted or additional mod contents (including load redirects)."""
    _plain(root)
    files: dict[str, str] = {}
    dirs = [root]
    seen = 0
    while dirs:
        for path in dirs.pop().iterdir():
            seen += 1
            _check(seen <= 128, f"Unexpected files in Mods/{root.name}")
            if stat.S_ISDIR(_plain(path).st_mode):
                dirs.append(path)
            else:
                _check(len(files) < count, f"Extra files in Mods/{root.name}")
                files[path.relative_to(root).as_posix()] = _sha(path)
    manifest = "".join(f"{rel}\0{sha}\n" for rel, sha in sorted(files.items()))
    _check(len(files) == count and hashlib.sha256(manifest.encode()).hexdigest() == digest,
           f"Mods/{root.name} is incomplete or changed. Use the verified RIMAPI 1.12.0.1 + Harmony 3.0.4.0 packages.")


def _profile() -> Path:
    # Use Windows' LocalAppDataLow known folder (not Store Python's redirected LOCALAPPDATA).
    import uuid
    from ctypes import wintypes as wt

    _check(os.name == "nt", "The verified port requires Windows.")
    guid = ctypes.create_string_buffer(uuid.UUID("A520A1A4-1780-4FF6-BD18-167343C5AF16").bytes_le)
    result = wt.LPWSTR()
    shell = ctypes.WinDLL("shell32")
    rc = shell.SHGetKnownFolderPath(ctypes.byref(guid), 0, None, ctypes.byref(result))
    _check(rc == 0 and bool(result.value), "Cannot locate the active Windows RimWorld profile.")
    try:
        return Path(result.value) / "Ludeon Studios/RimWorld by Ludeon Studios"
    finally:
        ctypes.windll.ole32.CoTaskMemFree(ctypes.cast(result, ctypes.c_void_p))


def _xml(path: Path) -> ET.Element:
    _check(_plain(path).st_size <= 256 * 1024, f"Unexpected profile file size: {path.name}")
    try:
        with path.open("rb") as stream:
            return ET.fromstring(stream.read(256 * 1024 + 1))
    except ET.ParseError as exc:
        raise ValueError(f"Invalid profile XML: {path.name}") from exc


def _profile_port(profile: Path, api_url: str) -> int:
    config = profile / "Config"
    _plain(profile)
    _plain(config)
    mods = _xml(config / "ModsConfig.xml")
    ids = tuple((item.text or "").strip().lower() for item in mods.findall("activeMods/li"))
    _check(mods.tag == "ModsConfigData" and mods.findtext("version") == VERSION and ids == ACTIVE_IDS,
           "The ordinary profile must enable the verified Harmony, Core/DLC and RIMAPI in the tested order.")
    settings = _xml(config / "Mod_RIMAPI_RIMAPI_Mod.xml")
    mod = settings.find("ModSettings")
    _check(settings.tag == "SettingsBlock" and mod is not None and mod.get("Class") == "RIMAPI.RIMAPI_Settings",
           "The ordinary profile has no RIMAPI settings.")
    _check(isinstance(api_url, str), "Select the local RIMAPI server URL.")
    url = urlsplit(api_url)
    _check(url.scheme == "http" and url.hostname in {"localhost", "127.0.0.1"} and url.port is not None
           and url.username is None and url.password is None and url.path in ("", "/") and not url.query and not url.fragment,
           "Use the local http://127.0.0.1:<RIMAPI-port> server URL.")
    _check(mod.findtext("serverIP") == "127.0.0.1" and mod.findtext("serverPort") == str(url.port)
           and (mod.findtext("enableCaching") or "").lower() == "false" and url.port > 0,
           "The profile must bind RIMAPI to 127.0.0.1 at the panel's port with caching disabled.")
    return url.port


def _reject_shadow_mods(root: Path) -> None:
    # The game selects by package ID, not directory name. An extra local or
    # subscribed copy with the same ID makes an on-disk package pin ambiguous.
    mods = root / "Mods"
    bases = [mods]
    if root.parent.name.casefold() == "common" and root.parent.parent.name.casefold() == "steamapps":
        bases.append(root.parent.parent / "workshop/content/294100")
    for base in bases:
        if not base.is_dir():
            continue
        for entry in base.iterdir():
            if base == mods and entry.name in PACKAGES:
                continue
            about = entry / "About/About.xml"
            if about.is_file():
                package = (_xml(about).findtext("packageId") or "").strip().lower()
                _check(package not in ACTIVE_IDS, f"Duplicate active mod ID {package}; selection is ambiguous.")


def _listeners(port: int) -> list[tuple[str, int]]:
    """Read OS listener ownership without probing the port or shelling out to tasklist."""
    u32 = ctypes.c_uint32
    table = ctypes.WinDLL("iphlpapi").GetExtendedTcpTable
    table.argtypes = [ctypes.c_void_p, ctypes.POINTER(u32), ctypes.c_int, u32, ctypes.c_int, u32]
    table.restype = u32
    result = []
    for family, row in ((socket.AF_INET, struct.Struct("=I4sI4sII")),
                        (socket.AF_INET6, struct.Struct("=16sII16sIIII"))):
        size = u32()
        raw = None
        for _ in range(3):
            rc = table(raw, ctypes.byref(size), 0, family, 3, 0)  # TCP_TABLE_OWNER_PID_LISTENER
            if rc == 0 and raw is not None:
                break
            _check(rc == 122 and 4 <= size.value <= 16 * 1024 * 1024, "Cannot verify local TCP listener owners.")
            raw = ctypes.create_string_buffer(size.value)
        else:
            raise ValueError("The local TCP listener table changed; retry.")
        n = u32.from_buffer(raw).value
        _check(4 + n * row.size <= len(raw), "Invalid local TCP listener table.")
        for index in range(n):
            fields = row.unpack_from(raw, 4 + index * row.size)
            if socket.ntohs(fields[2] & 0xffff) == port:
                address = fields[1] if family == socket.AF_INET else fields[0]
                result.append((socket.inet_ntop(family, address), fields[-1]))
    return result


def _process_identity(pid: int) -> tuple[Path, list[str]]:
    """Read the current listener owner's image and arguments, query-only handle."""
    from ctypes import wintypes as wt

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    kernel.OpenProcess.restype = wt.HANDLE
    kernel.QueryFullProcessImageNameW.argtypes = [wt.HANDLE, wt.DWORD, wt.LPWSTR, ctypes.POINTER(wt.DWORD)]
    kernel.CloseHandle.argtypes = [wt.HANDLE]
    handle = kernel.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
    _check(bool(handle), "Cannot verify the local listener process.")
    try:
        # With no -savedatafolder, the game uses its own Windows user's LocalLow.
        # Matching the image/arguments alone would admit another user's profile.
        security = ctypes.WinDLL("advapi32")
        security.OpenProcessToken.argtypes = [wt.HANDLE, wt.DWORD, ctypes.POINTER(wt.HANDLE)]
        security.GetTokenInformation.argtypes = [wt.HANDLE, wt.DWORD, ctypes.c_void_p, wt.DWORD, ctypes.POINTER(wt.DWORD)]
        security.EqualSid.argtypes = [ctypes.c_void_p, ctypes.c_void_p]

        def token_user(process):
            token = wt.HANDLE()
            _check(security.OpenProcessToken(process, 8, ctypes.byref(token)), "Cannot verify the game profile owner.")
            try:
                user = ctypes.create_string_buffer(512)  # TOKEN_USER holds SID_AND_ATTRIBUTES + the bounded SID.
                used = wt.DWORD()
                _check(security.GetTokenInformation(token, 1, user, len(user), ctypes.byref(used)), "Cannot verify process user.")
                return user
            finally:
                kernel.CloseHandle(token)

        current, selected = token_user(wt.HANDLE(-1)), token_user(handle)
        _check(security.EqualSid(ctypes.c_void_p.from_buffer(current), ctypes.c_void_p.from_buffer(selected)),
               "The running game belongs to a different Windows profile.")
        name = ctypes.create_unicode_buffer(32768)
        size = wt.DWORD(len(name))
        _check(kernel.QueryFullProcessImageNameW(handle, 0, name, ctypes.byref(size)), "Cannot verify the game executable path.")
        query = ctypes.WinDLL("ntdll").NtQueryInformationProcess
        query.argtypes = [wt.HANDLE, wt.ULONG, ctypes.c_void_p, wt.ULONG, ctypes.POINTER(wt.ULONG)]
        query.restype = wt.LONG
        command = ctypes.create_string_buffer(131072)
        used = wt.ULONG()
        _check(query(handle, 60, command, len(command), ctypes.byref(used)) == 0, "Cannot verify the active game profile.")

        class UnicodeString(ctypes.Structure):
            _fields_ = [("length", wt.USHORT), ("maximum", wt.USHORT), ("data", ctypes.c_void_p)]

        text = UnicodeString.from_buffer(command)
        start = ctypes.addressof(command)
        _check(text.data and start <= text.data and text.data + text.length <= start + used.value,
               "Invalid game command-line metadata.")
        shell = ctypes.WinDLL("shell32")
        shell.CommandLineToArgvW.argtypes = [wt.LPCWSTR, ctypes.POINTER(ctypes.c_int)]
        shell.CommandLineToArgvW.restype = ctypes.POINTER(wt.LPWSTR)
        argc = ctypes.c_int()
        argv = shell.CommandLineToArgvW(ctypes.wstring_at(text.data, text.length // 2), ctypes.byref(argc))
        _check(bool(argv) and argc.value > 0, "Cannot identify the game profile arguments.")
        try:
            return Path(name.value), [argv[j] for j in range(1, argc.value)]
        finally:
            kernel.LocalFree.argtypes = [ctypes.c_void_p]
            kernel.LocalFree(argv)
    finally:
        kernel.CloseHandle(handle)


def _running(executable: Path, profile: Path, port: int) -> None:
    listeners = _listeners(port)
    _check(len(listeners) == 1 and listeners[0][0] == "127.0.0.1",
           "Start the selected RimWorld.exe with its ordinary profile and loopback RIMAPI listener first.")
    actual, arguments = _process_identity(listeners[0][1])
    _check(actual.resolve() == executable.resolve(), "A different executable owns the RIMAPI port.")
    overrides = [arg for arg in arguments if arg.lower().lstrip("-/").startswith("savedatafolder")]
    if overrides:
        arg = overrides[0]
        key, _, folder = arg.partition("=")
        _check(len(overrides) == 1 and key.lower() == "-savedatafolder" and folder and Path(folder).is_absolute()
               and Path(folder).resolve() == profile.resolve(), "The running game uses a different save-data profile.")


def validate(root: Path, api_url: str, *, running: bool = False) -> Path:
    """Validate the 1.7 read/launch branch only. Never prepare or install anything."""
    marker = ".laya-rimworld17-install.json"
    profile = _profile()

    def require_finished() -> None:
        for folder in (root, profile):
            _check(not os.path.lexists(folder / marker),
                   f"Incomplete or active 1.7 mod installation. Check the backup recorded in {folder / marker}.")

    require_finished()
    result = _validate_installed(root, api_url, running=running)
    require_finished()
    return result


def _validate_installed(root: Path, api_url: str, *, running: bool = False) -> Path:
    """Read game, mod and profile bytes, also usable during setup's own final readback."""
    _check((root / "Data/Core").is_dir() and not any((root / marker).exists() for marker in
           ("RimWorldWin64.exe", "UnityPlayer.dll", "RimWorldWin64_Data")), "Missing Core or mixed Unity/1.7 layout.")
    for name, digest in GAME_FILES.items():
        _check(_sha(root / name) == digest, f"Unverified game file for {VERSION}: {name}")
    mods = root / "Mods"
    _plain(mods)
    for name, (count, digest) in PACKAGES.items():
        _package_ok(mods / name, count, digest)
    _reject_shadow_mods(root)
    profile = _profile()
    port = _profile_port(profile, api_url)
    if running:
        _running(root / GAME_EXE, profile, port)
    return root
