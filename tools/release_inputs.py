"""Select public source from immutable Git blobs, not arbitrary working-tree files."""
from __future__ import annotations

import hashlib
import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import subprocess

ROOT_FILES = {
    'VERSION', 'LICENSE', 'README.md', 'GUI.md', 'RELEASE_NOTES.md', 'ARCHITECTURE.md',
    'CONTRIBUTING.md', 'SECURITY.md', 'CUSTOM-RIMAPI.md', 'THIRD_PARTY_NOTICES.md',
    'RIMAPI_UPSTREAM_COMMIT', 'Build-GUI.ps1', 'Install.ps1', 'Start-Autonomous.ps1',
    'Start-Preview.ps1', 'Prepare-RimWorld17.py', 'SETUP-RIMWORLD17.md',
    'requirements.txt', 'requirements-build.txt', 'laya-control.example.json', 'WINDOWS-RUNTIME-LICENSES.txt',
    'app_version.py', 'rimworld_installation.py', 'rimworld_laya.py', 'rimworld_port17.py', 'install_payload.py',
    'rimworld17_packages.py', 'rimworld17_profile.py', 'rimworld17_install.py', 'rimworld17_transaction.py',
    'stream_observer.py', 'autopilot_control.py', 'autopilot_setup.py',
}
TOOLS = {
    'tools/validate_gui_assets.py', 'tools/build_windows_release.py', 'tools/release_inputs.py',
    'tools/release-rimapi17.sha256', 'tools/check_model_runtime.py',
    'tools/audit_api_contracts.py', 'installer/RimWorld-Autopilot.iss',
}
DENIED_DIRS = {'tests', 'fixtures', 'logs', 'saves', 'profiles', 'playtests', 'audits',
               'artifacts', '__pycache__', 'bin', 'obj', 'dist', 'build', 'native_combat_lab'}
DENIED_EXTS = {'.rws', '.jsonl', '.log', '.pdb', '.mdb', '.pyc', '.bak', '.zip', '.nupkg'}
MOD17 = 'vendor/RIMAPI-1.7/'
LEGACY = 'vendor/RIMAPI/'


def safe_path(name: str) -> bool:
    path = PurePosixPath(name)
    win = PureWindowsPath(name)
    return (bool(name) and not win.is_absolute() and not win.drive and not win.root
            and ':' not in name and '\\' not in name and path.as_posix() == name
            and all(part not in {'.', '..'} and part == part.rstrip(' .')
                    and (not part.startswith('.') or (part == '.info.meta' and path.name == part
                                                      and name.startswith((MOD17 + 'Source/', LEGACY + 'Source/'))))
                    and not PureWindowsPath(part).is_reserved()
                    for part in path.parts))


def selected(name: str) -> bool:
    if not safe_path(name):
        return False
    path = PurePosixPath(name)
    if any(part.lower() in DENIED_DIRS for part in path.parts) or path.suffix.lower() in DENIED_EXTS:
        return False
    if name in ROOT_FILES or name in TOOLS:
        return True
    if re.fullmatch(r'(?:colony|laya)_[a-z0-9_]+\.py', name):
        return True
    if re.fullmatch(r'laya_gui/[a-zA-Z0-9_]+\.py', name):
        return True
    if re.fullmatch(r'assets/gui/[a-z0-9-]+\.png', name):
        return True
    if name in {'docs/RELEASING.md', 'docs/STREAM_OBSERVER.md', 'docs/SETUP-RIMWORLD17.md'}:
        return True
    if name.startswith((MOD17, LEGACY)):
        relative = name.split('/', 2)[2]
        if relative.startswith('Source/'):
            return path.name == '.info.meta' or path.suffix.lower() in {'.cs', '.csproj', '.sln', '.resx', '.xml', '.props', '.targets'}
        if relative in {'BUILD.txt', 'LICENSE', 'UPSTREAM-README.md', 'Libraries/Newtonsoft.Json.dll', 'Libraries/Newtonsoft.Json.LICENSE.md'}:
            return True
        if relative.startswith('About/'):
            return path.suffix.lower() in {'.xml', '.png'}
        if relative.startswith('Languages/'):
            return path.suffix.lower() == '.xml'
        if relative.startswith('ThirdParty/'):
            return path.suffix.lower() in {'.txt', '.md'}
        if name.startswith(MOD17):
            return bool(re.fullmatch(r'1\.7/Assemblies/[A-Za-z.]+\.dll', relative))
        return relative in {'1.6/Assemblies/RIMAPI.dll', '1.6/Assemblies/Newtonsoft.Json.dll'}
    return False


def write_snapshot(repo: Path, commit: str, dest: Path) -> dict[str, str]:
    if not re.fullmatch('[0-9a-fA-F]{40}', commit):
        raise ValueError('Pass a full frozen Git commit, not a branch')
    cmd = ['git', '--no-optional-locks', '--no-replace-objects', '-C', str(repo)]
    env = dict(os.environ, GIT_OPTIONAL_LOCKS='0', GIT_TERMINAL_PROMPT='0', GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=os.devnull)
    identity = subprocess.check_output([*cmd, 'rev-parse', '--verify', commit + '^{commit}'], env=env, text=True).strip()
    if identity != commit.lower():
        raise ValueError('Frozen commit verification failed')
    rows = subprocess.check_output([*cmd, 'ls-tree', '-rz', commit], env=env).split(b'\0')
    dest.mkdir(parents=True, exist_ok=False)
    hashes: dict[str, str] = {}
    seen: set[str] = set()
    local = os.environ.get('USERPROFILE', '')
    forbidden = {s.encode('utf-8').lower() for s in (local, local.replace('\\', '/'), local.replace('\\', '\\\\')) if len(local) > 5}
    with subprocess.Popen([*cmd, 'cat-file', '--batch'], stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env) as proc:
        assert proc.stdin is not None and proc.stdout is not None
        for row in filter(None, rows):
            meta, raw = row.split(b'\t', 1)
            mode, kind, oid = meta.split(b' ')
            name = raw.decode('utf-8')
            if not selected(name):
                continue
            if mode not in {b'100644', b'100755'} or kind != b'blob' or name.casefold() in seen:
                raise ValueError('Unsupported release file mode or duplicate: ' + name)
            seen.add(name.casefold())
            proc.stdin.write(oid + b'\n')
            proc.stdin.flush()
            got, kind, size = proc.stdout.readline().strip().split(b' ')
            if got != oid or kind != b'blob' or int(size) > 64 * 1024 * 1024:
                raise ValueError('Unexpected source object: ' + name)
            data = proc.stdout.read(int(size))
            if proc.stdout.read(1) != b'\n' or hashlib.sha1(b'blob ' + size + b'\0' + data).hexdigest().encode() != oid:
                raise ValueError('Git object integrity failure: ' + name)
            if any(marker in data.lower() for marker in forbidden):
                raise ValueError('Machine-specific build path in tracked file: ' + name)
            out = dest / name
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_bytes(data)
            hashes[name] = hashlib.sha256(data).hexdigest()
        proc.stdin.close()
        if proc.wait(timeout=10):
            raise RuntimeError('Cannot read frozen Git blobs')
    return hashes


def exact_mod(files: dict[str, str], root: Path) -> dict[str, str]:
    lines = (root / 'tools/release-rimapi17.sha256').read_text(encoding='utf-8-sig').splitlines()
    expected: dict[str, str] = {}
    for line in lines:
        value, rel = line.split('  ', 1)
        if not safe_path(rel) or not re.fullmatch('[0-9a-f]{64}', value) or rel in expected:
            raise ValueError('Invalid 1.7 runtime manifest')
        expected[rel] = value
    if len(expected) != 31 or expected.get('1.7/Assemblies/RIMAPI.dll') != '45ca12e32fa9f683b506cf660352cc4b26d2514c9bed7b6e9d2d4957708ebb1e':
        raise ValueError('Incorrect RimWorld 1.7 production manifest')
    for name, value in expected.items():
        if files.get(MOD17 + name) != value:
            raise ValueError('1.7 runtime does not match verified release: ' + name)
    allowed_sources = ('Source/', 'Libraries/')
    unknown = [k for k in files if k.startswith(MOD17) and k[len(MOD17):] not in expected
               and not k[len(MOD17):].startswith(allowed_sources) and k[len(MOD17):] not in {'BUILD.txt', 'UPSTREAM-README.md'}]
    if unknown or MOD17 + 'Source/RIMAPI/RimApi.csproj' not in files:
        raise ValueError('Unexpected or incomplete 1.7 source/runtime tree: ' + ', '.join(unknown[:10]))
    return expected
