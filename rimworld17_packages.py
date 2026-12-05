"""Acquire the two pinned Windows 1.7 mods in private staging, never in the game."""

from __future__ import annotations

import hashlib
import http.client
import os
import shutil
import stat
import tempfile
import time
import zipfile
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from typing import Callable, Iterable
from urllib.error import URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener

import rimworld_port17 as port


Progress = Callable[[str], None]
RIMAPI_ZIP = "b09c6373d012712e0435909ec228240a7d3745c0ff779fefeff8268194a2873b"
HARMONY_ZIP = "11915764d4546c487a897b014aff5669feaaa2dcb5d7ea917c46fc2a38d30d69"
HARMONY_FILES = frozenset((
    "1.7/Assemblies/0Harmony.dll", "1.7/Assemblies/HarmonyMod.dll", "1.7/Assemblies/HarmonyMod.RuntimeIL.dll",
    "About/About.xml", "About/Manifest.xml", "About/ModIcon.png", "About/Preview.png", "About/PublishedFileId.txt",
    "LICENSE", "LoadFolders.xml",
))


@dataclass(frozen=True)
class ReleaseArchive:
    url: str
    size: int
    sha256: str
    prefix: str
    members: frozenset[str] | None = None


ARCHIVES = {
    "RIMAPI": ReleaseArchive(
        "https://github.com/Georgy-hook/rimworld-autopilot/releases/download/v0.0.9/"
        "RIMAPI-Autopilot-1.12.0.1-RW1.7.zip", 1_734_370, RIMAPI_ZIP, "RIMAPI/",
    ),
    "Harmony": ReleaseArchive(
        "https://github.com/pardeike/HarmonyRimWorld/releases/download/v3.0.4.0/HarmonyMod.zip",
        2_831_128, HARMONY_ZIP, "HarmonyMod/", HARMONY_FILES,
    ),
}
_RELEASE_HOSTS = {"github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com",
                  "github-releases.githubusercontent.com"}
_BLOCK = 128 * 1024


def _release_url(url: str) -> None:
    parts = urlsplit(url)
    if (parts.scheme != "https" or parts.hostname not in _RELEASE_HOSTS or parts.port not in (None, 443)
            or parts.username is not None or parts.password is not None or parts.fragment):
        raise ValueError("The download did not resolve to a trusted HTTPS GitHub release host.")


class _ReleaseRedirect(HTTPRedirectHandler):
    max_redirections = 4

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        _release_url(newurl)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def _download(name: str, archive: Path) -> None:
    spec = ARCHIVES[name]
    _release_url(spec.url)
    request = Request(spec.url, headers={"User-Agent": "RimWorld-Autopilot-Setup", "Accept": "application/octet-stream"})
    digest = hashlib.sha256()
    count = 0
    deadline = time.monotonic() + 90
    try:
        with build_opener(_ReleaseRedirect()).open(request, timeout=20) as response:
            _release_url(response.geturl())
            size = response.headers.get("Content-Length")
            if response.status != 200 or (size is not None and int(size) != spec.size):
                raise ValueError(f"Unexpected HTTP response or archive size for {name}.")
            with archive.open("xb") as out:
                while True:
                    if time.monotonic() > deadline:
                        raise TimeoutError("release download deadline exceeded")
                    block = response.read1(_BLOCK)
                    if not block:
                        break
                    count += len(block)
                    if count > spec.size:
                        raise ValueError(f"Downloaded {name} archive exceeds the pinned size.")
                    digest.update(block)
                    out.write(block)
    except (OSError, URLError, http.client.HTTPException):
        # Do not include a temporary signed redirect URL in installation logs.
        raise OSError(f"Could not download {name} from its GitHub release. Check your connection and retry.") from None
    if count != spec.size or digest.hexdigest() != spec.sha256:
        raise ValueError(f"Downloaded {name} archive failed its size or SHA-256 check.")


def unpack(archive: Path, target: Path, digest: str, prefix: str, allow: frozenset[str] | None = None) -> None:
    """Hash and unpack the same open file; native package verification is independent of the ZIP hash."""
    if os.path.lexists(target) or target.name not in ARCHIVES:
        raise ValueError("Mod staging requires a new package directory.")
    spec = ARCHIVES[target.name]
    if (digest, prefix, allow) != (spec.sha256, spec.prefix, spec.members):
        raise ValueError("Unrecognized release archive.")
    with archive.open("rb") as source:
        if os.fstat(source.fileno()).st_size != spec.size:
            raise ValueError(f"Wrong archive size or SHA-256 for {target.name}.")
        h = hashlib.sha256()
        for block in iter(lambda: source.read(_BLOCK), b""):
            h.update(block)
        if h.hexdigest() != digest:
            raise ValueError(f"Wrong archive SHA-256 for {target.name}.")
        source.seek(0)
        with zipfile.ZipFile(source) as z:
            entries = z.infolist()
            if len(entries) > 128:
                raise ValueError("Unexpected number of archive entries.")
            for info in entries:
                if info.is_dir():
                    continue
                member = info.filename
                if not member.startswith(prefix):
                    raise ValueError("Unexpected archive layout.")
                rel = member[len(prefix):]
                parts = PurePosixPath(rel).parts
                if (not parts or rel != "/".join(parts) or ".." in parts or ":" in rel
                        or "\\" in rel or rel.startswith("/")):
                    raise ValueError("Unexpected archive member path.")
                if allow is not None and rel not in allow:
                    continue
                out = target.joinpath(*parts)
                out.parent.mkdir(parents=True, exist_ok=True)
                with z.open(info) as src, out.open("xb") as dst:
                    shutil.copyfileobj(src, dst, length=_BLOCK)
    port._package_ok(target, *port.PACKAGES[target.name])


def bundled_files(source: Path) -> list[Path]:
    """Return only files from the verified 31-member RIMAPI runtime, never its source tree."""
    port._plain(source)
    files = [Path("LICENSE")]
    dirs = [Path(part) for part in ("1.7", "About", "Languages", "ThirdParty")]
    seen = 0
    while dirs:
        folder = dirs.pop()
        if not stat.S_ISDIR(port._plain(source / folder).st_mode):
            raise ValueError("Incomplete bundled RIMAPI directory.")
        for path in (source / folder).iterdir():
            seen += 1
            if seen > 128:
                raise ValueError("Unexpected bundled RIMAPI files.")
            rel = path.relative_to(source)
            if stat.S_ISDIR(port._plain(path).st_mode):
                dirs.append(rel)
            else:
                files.append(rel)
    files.sort(key=Path.as_posix)
    records = "".join(f"{rel.as_posix()}\0{port._sha(source / rel)}\n" for rel in files)
    if (len(files), hashlib.sha256(records.encode()).hexdigest()) != port.PACKAGES["RIMAPI"]:
        raise ValueError("Invalid bundled RIMAPI 1.12.0.1 runtime.")
    return files


def _copy_bundled(source: Path, target: Path) -> bool:
    try:
        files = bundled_files(source)
    except (OSError, ValueError):
        return False
    for rel in files:
        dest = target / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        with (source / rel).open("rb") as src, dest.open("xb") as dst:
            shutil.copyfileobj(src, dst, length=_BLOCK)
    port._package_ok(target, *port.PACKAGES["RIMAPI"])
    return True


def stage_packages(destination: Path, names: Iterable[str], *, bundled: Path | None = None,
                   progress: Progress | None = None) -> None:
    """Prepare all requested packages before returning any of them to the installer."""
    requested = tuple(names)
    if set(requested) - ARCHIVES.keys() or len(set(requested)) != len(requested):
        raise ValueError("Unknown or duplicate mod requested.")
    if (destination.absolute() != destination.resolve(strict=True)
            or not stat.S_ISDIR(port._plain(destination).st_mode) or any(destination.iterdir())):
        raise ValueError("An empty, unlinked private staging directory is required.")
    if not requested:
        return
    notify = progress or (lambda _message: None)
    with tempfile.TemporaryDirectory(prefix="acquire-", dir=destination) as folder:
        private = Path(folder)
        for name in requested:
            target = private / name
            if name == "RIMAPI" and bundled is not None and _copy_bundled(bundled, target):
                notify("RIMAPI 1.12.0.1: verified bundled mod")
                continue
            spec = ARCHIVES[name]
            archive = private / (name + ".zip")
            notify(f"{name}: GitHub → SHA-256")
            _download(name, archive)
            unpack(archive, target, spec.sha256, spec.prefix, spec.members)
        moved = []
        try:
            for name in requested:
                (private / name).rename(destination / name)
                moved.append(name)
        except OSError:
            for name in reversed(moved):
                (destination / name).rename(private / name)
            raise
