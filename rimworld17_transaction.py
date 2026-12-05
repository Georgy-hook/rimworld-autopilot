"""Windows filesystem and transaction guards for the four ordinary RimWorld 1.7 targets."""
from __future__ import annotations

from contextlib import ExitStack, contextmanager
import ctypes
from ctypes import wintypes as wt
from datetime import datetime, timezone
from functools import lru_cache
import hashlib
import json
import os
from pathlib import Path
import stat
import tempfile
import uuid


MARK = ".laya-rimworld17-install.json"
REPARSE = stat.FILE_ATTRIBUTE_REPARSE_POINT
INVALID = wt.HANDLE(-1).value
_reserved = getattr(os.path, "isreserved", None) or (lambda part: Path(part).is_reserved())


def require(condition, reason: str) -> None:
    if not condition:
        raise ValueError(reason)


def plain(path: Path) -> Path:
    """Check the spelling and every existing component before resolve can erase a junction."""
    path = Path(path)
    require(os.name == "nt" and path.is_absolute() and len(path.drive) == 2 and path.drive[1] == ":",
            f"Select an absolute, local Windows drive path: {path}")
    parts = path.parts[1:]
    for part in parts:
        require(part not in (".", "..") and not part.endswith((".", " ")) and not _reserved(part)
                and not any(c in '<>:"|?*' or ord(c) < 32 for c in part), f"Unsupported path component: {part}")
    for node in (*reversed(path.parents), path):
        try:
            info = node.lstat()
        except FileNotFoundError:
            break
        require(not (info.st_file_attributes & REPARSE) and not stat.S_ISLNK(info.st_mode),
                f"Linked or redirected path is not supported: {node}")
        if node != path:
            require(stat.S_ISDIR(info.st_mode), f"Expected a plain directory: {node}")
    require(path.resolve(strict=False) == path, f"Noncanonical or redirected path: {path}")
    return path


def separate(left: Path, right: Path) -> None:
    require(not left.is_relative_to(right) and not right.is_relative_to(left),
            "The game, profile and dedicated backup/staging locations must not overlap.")


def identity(path: Path):
    try:
        info = plain(path).lstat()
    except FileNotFoundError:
        return None
    return (info.st_dev, info.st_ino)


def temp_root() -> Path:
    # tempfile.gettempdir() may first probe an unvalidated environment directory by writing into it.
    value = os.environ.get("TEMP") or os.environ.get("TMP")
    require(bool(value), "Cannot locate a private Windows temporary directory.")
    folder = plain(Path(value))
    require(folder.is_dir(), "The Windows temporary directory does not exist.")
    return folder


@lru_cache(maxsize=1)
def _kernel():
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.CloseHandle.argtypes = [wt.HANDLE]
    api.CloseHandle.restype = wt.BOOL
    return api


def _win_error(action: str):
    code = ctypes.get_last_error()
    return OSError(code, f"{action}: {ctypes.FormatError(code).strip()}")


def _process_names():
    class Process(ctypes.Structure):
        _fields_ = [("size", wt.DWORD), ("usage", wt.DWORD), ("pid", wt.DWORD),
                    ("heap", ctypes.c_size_t), ("module", wt.DWORD), ("threads", wt.DWORD),
                    ("parent", wt.DWORD), ("priority", wt.LONG), ("flags", wt.DWORD),
                    ("image", wt.WCHAR * 260)]

    api = _kernel()
    api.CreateToolhelp32Snapshot.argtypes = [wt.DWORD, wt.DWORD]
    api.CreateToolhelp32Snapshot.restype = wt.HANDLE
    for func in (api.Process32FirstW, api.Process32NextW):
        func.argtypes = [wt.HANDLE, ctypes.POINTER(Process)]
        func.restype = wt.BOOL
    handle = api.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS, read-only across sessions
    if handle in (None, INVALID):
        raise _win_error("Cannot verify whether RimWorld is closed")
    names = []
    try:
        row = Process()
        row.size = ctypes.sizeof(row)
        if not api.Process32FirstW(handle, ctypes.byref(row)):
            raise _win_error("Cannot enumerate game processes")
        while True:
            names.append(row.image)
            if not api.Process32NextW(handle, ctypes.byref(row)):
                if ctypes.get_last_error() != 18:  # ERROR_NO_MORE_FILES
                    raise _win_error("Incomplete process inventory")
                return names
    finally:
        api.CloseHandle(handle)


def ensure_idle() -> None:
    require(not any(name.casefold() in {"rimworld.exe", "rimworldwin64.exe"} for name in _process_names()),
            "Close RimWorld (including RimWorldWin64.exe) before installing mods. Setup does not stop the game.")


@contextmanager
def mutexes(*roots):
    """Serialize *both* shared resources independently, even for two different selected games."""
    api = _kernel()
    api.CreateMutexW.argtypes = [ctypes.c_void_p, wt.BOOL, wt.LPCWSTR]
    api.CreateMutexW.restype = wt.HANDLE
    with ExitStack() as stack:
        for root in sorted(set(roots)):
            tag = hashlib.sha256(str(root).casefold().encode()).hexdigest()
            ctypes.set_last_error(0)
            handle = api.CreateMutexW(None, False, "Global\\Laya.RimWorld17." + tag)
            code = ctypes.get_last_error()
            if not handle:
                raise _win_error("Could not acquire the installer lock")
            stack.callback(api.CloseHandle, handle)
            require(code != 183, "Another RimWorld mod installation is in progress. Wait for it to finish.")
        yield


@contextmanager
def pin_dirs(*folders):
    """Hold Windows directory handles without share-delete during dependent operations."""
    api = _kernel()
    api.CreateFileW.argtypes = [wt.LPCWSTR, wt.DWORD, wt.DWORD, ctypes.c_void_p, wt.DWORD, wt.DWORD, wt.HANDLE]
    api.CreateFileW.restype = wt.HANDLE
    with ExitStack() as stack:
        seen = set()
        for folder in folders:
            for node in (*reversed(folder.parents), folder):
                if node in seen:
                    continue
                plain(node)
                if not node.exists():
                    break
                require(node.is_dir(), f"Expected a directory: {node}")
                # OPEN_REPARSE_POINT + BACKUP_SEMANTICS: inspect the directory itself, not a redirect.
                # Do not share write/delete access to the directory itself while a child is being written.
                handle = api.CreateFileW(str(node), 0x80, 1, None, 3, 0x02200000, None)
                if handle in (None, INVALID):
                    raise _win_error(f"Cannot protect directory {node}")
                stack.callback(api.CloseHandle, handle)
                plain(node)
                seen.add(node)
        yield


def _digest(path: Path, limit: int) -> str:
    info = plain(path).lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_size <= limit,
            f"Unexpected, linked or oversized managed file: {path}")
    h = hashlib.sha256()
    total = 0
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            total += len(block)
            require(total <= limit, f"Managed file grew during inspection: {path.name}")
            h.update(block)
        after = os.fstat(stream.fileno())
    require(total == info.st_size == after.st_size and info.st_mtime_ns == after.st_mtime_ns
            and (info.st_dev, info.st_ino) == identity(path), f"File changed during inspection: {path}")
    return h.hexdigest()


def _zone(path: Path, *, directory=False):
    """Stock downloaded Windows files may carry Mark-of-the-Web. Bind and preserve it; reject other ADS."""
    class Stream(ctypes.Structure):
        _fields_ = [("size", ctypes.c_longlong), ("name", wt.WCHAR * 296)]

    api = _kernel()
    api.FindFirstStreamW.argtypes = [wt.LPCWSTR, ctypes.c_int, ctypes.c_void_p, wt.DWORD]
    api.FindFirstStreamW.restype = wt.HANDLE
    api.FindNextStreamW.argtypes = [wt.HANDLE, ctypes.c_void_p]
    api.FindClose.argtypes = [wt.HANDLE]
    row = Stream()
    handle = api.FindFirstStreamW(str(path), 0, ctypes.byref(row), 0)
    if handle in (None, INVALID):
        if ctypes.get_last_error() in (1, 38, 50):  # No stream, or filesystem has no named streams.
            return None
        raise _win_error(f"Cannot verify named streams of {path.name}")
    zone = None
    try:
        while True:
            if row.name.casefold() != "::$data":
                require(not directory and row.name.casefold() == ":zone.identifier:$data" and 0 <= row.size <= 65536,
                        f"Unrecognized named stream on {path}; this is not an ordinary managed target.")
                with open(str(path) + ":Zone.Identifier", "rb") as stream:
                    data = stream.read(65537)
                require(len(data) == row.size, "Mark-of-the-Web changed during inspection.")
                zone = hashlib.sha256(data).hexdigest()
            if not api.FindNextStreamW(handle, ctypes.byref(row)):
                if ctypes.get_last_error() != 38:
                    raise _win_error("Incomplete stream inventory")
                return zone
    finally:
        api.FindClose(handle)


def snapshot(path: Path, *, xml=False):
    """Bounded, content-addressed description; directory layout includes empty directories."""
    path = plain(path)
    if not os.path.lexists(path):
        return None
    if xml or not path.is_dir():
        record = {"type": "file", "sha256": _digest(path, 256 * 1024 if xml else 32 * 1024 * 1024)}
        zone = _zone(path)
        if zone is not None:
            record["zone_identifier"] = zone
        return record
    files = {}
    dirs = []
    zones = {}
    queue = [path]
    while queue:
        folder = queue.pop()
        _zone(folder, directory=True)
        for item in folder.iterdir():
            require(len(files) + len(dirs) < 128, f"Unexpected contents of {path.name}; no replacement authorized.")
            rel = item.relative_to(path).as_posix()
            if stat.S_ISDIR(plain(item).lstat().st_mode):
                dirs.append(rel)
                queue.append(item)
            else:
                files[rel] = _digest(item, 32 * 1024 * 1024)
                zone = _zone(item)
                if zone is not None:
                    zones[rel] = zone
    record = {"type": "directory", "dirs": sorted(dirs), "files": files}
    if zones:
        record["zone_identifiers"] = zones
    return record


def _new_dir(path: Path) -> None:
    with pin_dirs(path.parent):
        plain(path).mkdir()  # exclusive; never adopt a coincident path
        plain(path)


@contextmanager
def private_stage(temp: Path):
    with pin_dirs(temp), tempfile.TemporaryDirectory(prefix=".laya-rw17-", dir=temp) as work:
        stage = plain(Path(work))
        with pin_dirs(stage):
            _new_dir(stage / "Mods")
            with pin_dirs(stage / "Mods"):
                yield stage


def _mkdirs(path: Path, created: list[Path], ids=None) -> None:
    if plain(path).exists():
        require(path.is_dir(), f"Expected a directory: {path}")
        return
    _mkdirs(path.parent, created, ids)
    _new_dir(path)
    created.append(path)
    if ids is not None:
        ids[path] = identity(path)


def _write(path: Path, data: str) -> None:
    with pin_dirs(path.parent), plain(path).open("xb") as stream:
        stream.write(data.encode("utf-8"))
        stream.flush()
        os.fsync(stream.fileno())


def _copy_file(source: Path, destination: Path) -> None:
    # CopyFileW, unlike a Python byte-stream copy, also preserves NTFS alternate data streams.
    api = _kernel()
    api.CopyFileW.argtypes = [wt.LPCWSTR, wt.LPCWSTR, wt.BOOL]
    api.CopyFileW.restype = wt.BOOL
    with pin_dirs(source.parent, destination.parent):
        if not api.CopyFileW(str(plain(source)), str(plain(destination)), True):
            raise _win_error(f"Cannot copy {source.name} to the verified staging/backup location")


def _clone(source: Path, dest: Path, state: dict) -> None:
    require(snapshot(source) == state, f"Source changed before copying {source.name}.")
    with ExitStack() as partial:
        if state["type"] == "file":
            _copy_file(source, dest)
            partial.callback(_unlink_scratch, dest)
        else:
            _new_dir(dest)
            partial.callback(_rmdir, dest)
            for rel in sorted(state["dirs"], key=lambda r: len(Path(r).parts)):
                _new_dir(dest / rel)
                partial.callback(_rmdir, dest / rel)
            for rel in state["files"]:
                _copy_file(source / rel, dest / rel)
                partial.callback(_unlink_scratch, dest / rel)
        require(snapshot(dest) == state, f"Copied bytes failed verification: {source.name}.")
        partial.pop_all()


def _rename(source: Path, dest: Path) -> None:
    with pin_dirs(source.parent, dest.parent):
        plain(source)
        require(not os.path.lexists(plain(dest)), f"A destination appeared unexpectedly: {dest}")
        source.rename(dest)  # Win32 rename fails rather than replacing an existing destination


def _unlink_scratch(path: Path) -> None:
    with pin_dirs(path.parent):
        item = plain(path).lstat()
        require(stat.S_ISREG(item.st_mode) and item.st_nlink == 1, "Refusing to unlink a replaced scratch file.")
        if item.st_file_attributes & stat.FILE_ATTRIBUTE_READONLY:
            # Only our verified private copy/retired file. This clears the DOS flag; never edit ACLs.
            path.chmod(stat.S_IWRITE)
        path.unlink()


def _rmdir(path: Path) -> None:
    with pin_dirs(path.parent):
        plain(path).rmdir()


def _remove(path: Path, state: dict) -> None:
    require(snapshot(path) == state, f"Refusing to remove changed transaction content: {path}")
    if state["type"] == "file":
        _unlink_scratch(path)
        return
    for rel in state["files"]:
        _unlink_scratch(path / rel)
    for rel in sorted(state["dirs"], key=lambda r: len(Path(r).parts), reverse=True):
        _rmdir(path / rel)
    _rmdir(path)


def _check_retirable(path: Path, state: dict) -> None:
    """A directory rename can succeed even when one of its children cannot yet be removed."""
    api = _kernel()
    paths = [path]
    if state["type"] == "directory":
        paths.extend(path / rel for rel in (*state["dirs"], *state["files"]))
    for item in paths:
        # Request DELETE access but do not set any disposition or alter the file. A program
        # holding a descendant without share-delete must cause rollback *before* cleanup.
        handle = api.CreateFileW(str(plain(item)), 0x10000, 7, None, 3, 0x02200000, None)
        if handle in (None, INVALID):
            raise _win_error(f"Original file is locked or cannot be retired: {item.name}")
        api.CloseHandle(handle)


MANUAL = """RimWorld 1.7 mod setup: retained backup and manual undo
Close both RimWorld and Setup. See manifest.json for the exact game/profile, changed targets,
previous directories and SHA-256 values. Do not copy over a profile that has subsequently changed.
For each listed target, save its current contents elsewhere. Restore only its matching original/
entry to its exact recorded live path; a null 'before' means that target must instead be absent.
Verify the restored file hashes and directory listing before removing this transaction's marker(s)
and private work folder(s), listed in the manifest. Remove previously absent parent directories
only if empty. Do not modify other mods, settings, saves or Prefs.xml. If in doubt, keep the backup
and markers and ask for assistance. Never use another transaction's backup or delete its marker.
"""


def commit(plan, stage: Path, backup_root: Path, replan, readback, verified: dict) -> Path:
    changed = plan.changes
    parents = {key: plan.game if key.startswith("Mods/") else plan.profile for key in changed}
    roots = list(dict.fromkeys(parents.values()))
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    tag = f"{stamp}-{uuid.uuid4().hex[:12]}"
    backup = backup_root / ("RimWorld-1.7-" + tag)
    scratch = {root: root / (".laya-rw17-" + tag) for root in roots}
    markers = {root: root / MARK for root in roots}
    flags = json.dumps({"backup": str(backup), "transaction": tag}, indent=2)
    after = {key: snapshot(stage / key) for key in changed}
    require(after == verified and all(after.values()), "Staged content changed after verification. No live changes made.")
    live_dirs = {parent for key in changed for parent in plan.targets[key].parents if not plain(parent).exists()}
    doc = {"format": 1, "transaction": tag, "game": str(plan.game), "profile": str(plan.profile),
           "approved_plan": plan.token, "markers": [str(m) for m in markers.values()],
           "work": [str(w) for w in scratch.values()], "previously_absent_directories": sorted(map(str, live_dirs)),
           "targets": {k: {"live": str(plan.targets[k]), "before": plan.before[k], "installed": after[k]} for k in changed}}
    created = []
    created_ids = {}
    owned_markers = []
    work_dirs = []
    copied = {}
    moved = []
    installed = []

    def slot(key, folder):
        return scratch[parents[key]] / folder / plan.targets[key].name

    def cleanup():
        # Refuse deletion if someone placed unrelated files in a work folder or replaced a marker.
        for key, (where, state) in copied.items():
            if os.path.lexists(where):
                _remove(where, state)
        for directory in reversed(work_dirs):
            _rmdir(directory)
        for marker in reversed(owned_markers):
            with pin_dirs(marker.parent):
                require(plain(marker).read_bytes() == flags.encode(), f"Changed installation marker: {marker}")
                marker.unlink()

    with pin_dirs(backup_root, *roots, *(p.parent for p in plan.targets.values())), ExitStack() as guards:
        require(replan().token == plan.token, "Installation plan changed; no live changes made.")
        ensure_idle()
        _mkdirs(backup_root, [])
        _new_dir(backup)
        guards.enter_context(pin_dirs(backup))
        original = backup / "original"
        _new_dir(original)
        for key in changed:
            state = plan.before[key]
            if state is not None:
                path = original / key
                _mkdirs(path.parent, [])
                _clone(plan.targets[key], path, state)
        _write(backup / "manifest.json", json.dumps(doc, ensure_ascii=False, indent=2, sort_keys=True))
        _write(backup / "RESTORE.txt", MANUAL)
        require(replan().token == plan.token, f"Installation plan changed; no live changes. Backup: {backup}")
        ensure_idle()
        try:
            for root in roots:
                _mkdirs(root, created, created_ids)
                _write(markers[root], flags)
                owned_markers.append(markers[root])
                for directory in (scratch[root], scratch[root] / "incoming", scratch[root] / "previous"):
                    _new_dir(directory)
                    work_dirs.append(directory)
            for key in changed:
                _mkdirs(plan.targets[key].parent, created, created_ids)
                source = slot(key, "incoming")
                _clone(stage / key, source, after[key])
                copied["new:" + key] = (source, after[key])
            current = replan(owned_markers, created_ids)
            require(current.token == plan.token, "Installation plan changed at commit; refusing replacement.")
            for key in changed:
                ensure_idle()
                target = plan.targets[key]
                old = plan.before[key]
                require(snapshot(target) == old, f"Live target changed at commit: {key}.")
                if old is not None:
                    dest = slot(key, "previous")
                    _rename(target, dest)
                    moved.append(key)
                    copied["old:" + key] = (dest, old)
                    require(snapshot(dest) == old, f"Target changed during commit: {key}.")
                _rename(slot(key, "incoming"), target)
                installed.append(key)
                require(snapshot(target) == after[key], f"Installed content did not verify: {key}.")
            for key in moved:
                _check_retirable(slot(key, "previous"), plan.before[key])
            readback(plan)
            for key, path in plan.targets.items():
                require(snapshot(path) == after.get(key, plan.before[key]), f"Target changed at final readback: {key}.")
            ensure_idle()
            _write(backup / "VERIFIED.txt", "Installation passed exact game, package, DLC and ordinary loopback profile readback.\n")
        except BaseException as failure:
            try:
                for key in reversed(installed):
                    target = plan.targets[key]
                    require(snapshot(target) == after[key], f"Changed live target; cannot automatically undo {key}.")
                    _rename(target, slot(key, "incoming"))
                for key in reversed(moved):
                    previous = slot(key, "previous")
                    require(snapshot(previous) == plan.before[key], f"Original changed while undoing {key}.")
                    _rename(previous, plan.targets[key])
                cleanup()
                for directory in reversed(created):
                    _rmdir(directory)  # never recursively remove an ordinary profile or Mods directory
                _write(backup / "ROLLED-BACK.txt", "Setup stopped. Its committed replacements, if any, were undone.\n")
            except BaseException as recovery:
                raise RuntimeError(f"Installation stopped ({failure}); manual recovery required ({recovery}). Backup: {backup}") from failure
            raise RuntimeError(f"Installation stopped; replacements undone. {failure} Backup: {backup}") from failure
        try:
            cleanup()
            _write(backup / "COMPLETE.txt", "Installation and transaction cleanup complete. Keep this folder for manual undo.\n")
        except BaseException as exc:
            raise RuntimeError(f"Installed bytes verified, but cleanup did not complete ({exc}). Inspect backup: {backup}") from exc
    return backup
