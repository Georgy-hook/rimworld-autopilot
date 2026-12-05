"""Build from an immutable commit; inspect the installer without executing any setup."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

from release_inputs import LEGACY, MOD17, exact_mod, selected, write_snapshot

CONTROL = 'RimWorld-Autopilot.exe'
ASSISTANT = 'RimWorld-Autopilot-Setup.exe'


def digest(path: Path) -> str:
    value = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            value.update(block)
    return value.hexdigest()


def manifest(root: Path) -> dict[str, str]:
    return {p.relative_to(root).as_posix(): digest(p) for p in sorted(root.rglob('*')) if p.is_file()}


def execute(args: list[str], cwd: Path, env: dict[str, str], log, *, text: bool = False) -> str:
    print(subprocess.list2cmdline(args), file=log, flush=True)
    proc = subprocess.run(args, cwd=cwd, env=env, stdout=subprocess.PIPE if text else log,
                          stderr=log, encoding='utf-8' if text else None, errors='replace' if text else None,
                          timeout=900, check=True)
    if text:
        print(proc.stdout, file=log, flush=True)
        return proc.stdout
    return ''


def compare(a: dict[str, str], b: dict[str, str], label: str) -> None:
    wrong = [key for key in sorted(a.keys() | b.keys()) if a.get(key) != b.get(key)]
    if wrong:
        raise ValueError(label + ' mismatch: ' + ', '.join(wrong[:12]))


def mark(label: str) -> None:
    print(label, flush=True)
    monitor = shutil.which('aicore-monitor') if os.environ.get('RELEASE_BUILD_MONITOR') == '1' else None
    if monitor:
        # Fixed labels only; batch helpers must run through the command processor on Windows.
        subprocess.run(['cmd', '/d', '/c', 'aicore-monitor', 'status', label], check=False)


def safe_environment(work: Path) -> dict[str, str]:
    system = ('SystemRoot', 'WINDIR', 'SystemDrive', 'COMSPEC', 'PATH', 'PATHEXT',
              'ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432', 'ProgramData',
              'PROCESSOR_ARCHITECTURE', 'NUMBER_OF_PROCESSORS')
    env = {k: os.environ[k] for k in system if k in os.environ}
    env.update(HOME=str(work / 'home'), USERPROFILE=str(work / 'home'),
               LOCALAPPDATA=str(work / 'home/Local'), APPDATA=str(work / 'home/Roaming'),
               TMP=str(work / 'tmp'), TEMP=str(work / 'tmp'), PYTHONNOUSERSITE='1',
               PYTHONIOENCODING='utf-8', PYTHONUTF8='1', PYTHONDONTWRITEBYTECODE='1',
               PYTHONHASHSEED='0', PYINSTALLER_CONFIG_DIR=str(work / 'pyi-cache'),
               PIP_CONFIG_FILE=os.devnull, PIP_NO_INDEX='1', PIP_DISABLE_PIP_VERSION_CHECK='1')
    for key in ('HOME', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'PYINSTALLER_CONFIG_DIR'):
        Path(env[key]).mkdir(parents=True, exist_ok=True)
    return env


def build_gui(source: Path, work: Path, version: str, py: str, env: dict[str, str], log) -> None:
    assets = source / 'assets/gui'
    icon = assets / 'autopilot.ico'
    execute([py, '-I', '-B', str(source / 'tools/validate_gui_assets.py'), str(assets)], source, env, log)
    execute([py, '-I', '-B', '-c', "from PIL import Image; import sys; Image.open(sys.argv[1]).convert('RGBA').save(sys.argv[2],sizes=[(i,i) for i in (16,24,32,48,64,128,256)])", str(assets / 'autopilot-emblem.png'), str(icon)], source, env, log)
    for label, entry, flags in ((CONTROL[:-4], 'autopilot_control.py', []),
                                (ASSISTANT[:-4], 'autopilot_setup.py', ['--uac-admin'])):
        mark('Compile frozen GUI ' + label)
        common = ['--noconfirm', '--clean', '--onefile', '--windowed', '--noupx', '--paths', str(source),
                  '--distpath', str(source / 'dist'), '--workpath', str(work / 'pyi'),
                  '--specpath', str(work / 'specs'), '--name', label, '--icon', str(icon),
                  '--add-data', str(source / 'VERSION') + ';.']
        for png in sorted(assets.glob('*.png')):
            common.extend(['--add-data', str(png) + ';assets/gui'])
        execute([py, '-I', '-B', '-m', 'PyInstaller', *common, *flags, str(source / entry)], source, env, log)


def zip_source(source: Path, files: dict[str, str], output: Path) -> None:
    with zipfile.ZipFile(output, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name, expected in sorted(files.items()):
            path = source / name
            if name in {CONTROL, ASSISTANT}:
                path = source / 'dist' / name
            elif not selected(name):
                raise ValueError('Non-allowlisted source file: ' + name)
            if digest(path) != expected:
                raise ValueError('Source changed after snapshot: ' + name)
            info = zipfile.ZipInfo(name, (2000, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            info.create_system = 3
            with path.open('rb') as src, archive.open(info, 'w') as dest:
                shutil.copyfileobj(src, dest, length=1024 * 1024)
    with zipfile.ZipFile(output) as verify:
        checked = {name: hashlib.sha256(verify.read(name)).hexdigest() for name in verify.namelist()}
        if len(checked) != len(verify.infolist()):
            raise ValueError('Duplicate ZIP entry')
        compare(files, checked, 'Source ZIP')


def verify_payload(payload: Path, files: dict[str, str], mod17: dict[str, str], runtime_names: set[str]) -> dict[str, str]:
    packed = manifest(payload)
    actual_mod = {p[len(MOD17):]: h for p, h in packed.items() if p.startswith(MOD17)}
    compare(mod17, actual_mod, 'Installed 1.7 mod')
    roots = {p for p in packed if '/' not in p}
    required_setup = {CONTROL, ASSISTANT, 'Prepare-RimWorld17.py', 'SETUP-RIMWORLD17.md', 'rimworld_port17.py',
                      'rimworld17_install.py', 'rimworld17_transaction.py', 'rimworld17_packages.py', 'rimworld17_profile.py'}
    if roots != runtime_names or not required_setup <= roots:
        raise ValueError('Installed root disagrees with accepted runtime file list: ' + ', '.join(sorted(roots ^ runtime_names)))
    for name, value in packed.items():
        if name in roots or name.startswith(MOD17):
            if files.get(name) != value:
                raise ValueError('Runtime file absent from frozen inputs: ' + name)
        elif name.startswith(LEGACY):
            rel = name[len(LEGACY):]
            permitted = rel == 'LICENSE' or rel.startswith(('About/', 'Languages/', 'Libraries/')) or rel in {'1.6/Assemblies/RIMAPI.dll', '1.6/Assemblies/Newtonsoft.Json.dll'}
            original = files.get(name)
            if rel == '1.6/Assemblies/Newtonsoft.Json.dll' and original is None:
                original = files.get(LEGACY + 'Libraries/Newtonsoft.Json.dll')
            if not permitted or original != value:
                raise ValueError('Unexpected legacy mod payload: ' + name)
        else:
            raise ValueError('Unexpected installer subdirectory: ' + name)
    return packed


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, required=True)
    parser.add_argument('--commit', required=True, help='Full 40-hex frozen release commit')
    parser.add_argument('--work', type=Path, required=True, help='Private work parent, outside checkout')
    parser.add_argument('--out', type=Path, required=True, help='New or empty release-asset directory')
    parser.add_argument('--iscc', type=Path, required=True)
    parser.add_argument('--inspector', type=Path, required=True, help='InnoUnp with 6.7 data support')
    args = parser.parse_args()
    repo = args.repo.resolve(strict=True)
    iscc = str(args.iscc.resolve(strict=True))
    inspector = str(args.inspector.resolve(strict=True))
    out = args.out.resolve()
    private = args.work.resolve()
    if private.is_relative_to(repo) or private == out or out.is_relative_to(private) or private.is_relative_to(out):
        raise ValueError('Keep private build work distinct from public checkout and outputs')
    if out.exists() and any(out.iterdir()):
        raise ValueError('Refusing to overwrite nonempty output directory')
    private.mkdir(exist_ok=True, parents=True)
    work = Path(tempfile.mkdtemp(prefix='windows-release-', dir=private))
    env = safe_environment(work)
    source = work / 'source'
    stage = work / 'ready'
    stage.mkdir()
    py = sys.executable
    print('Private build evidence: ' + str(work), flush=True)
    with (work / 'build.log').open('x', encoding='utf-8') as log:
        mark('Validate immutable public source snapshot and exact 31-file mod')
        files = write_snapshot(repo, args.commit, source)
        mod17 = exact_mod(files, source)
        version = (source / 'VERSION').read_text(encoding='utf-8-sig').strip()
        if not re.fullmatch(r'\d+\.\d+\.\d+', version):
            raise ValueError('Invalid VERSION')
        execute([py, '-I', '-B', '-c', "import PyInstaller,PIL,sys; assert (3,10)<=sys.version_info[:2]<=(3,12) and (PyInstaller.__version__,PIL.__version__)==('6.22.3','12.3.0')"], work, env, log)
        build_gui(source, work, version, py, env, log)
        for name in (CONTROL, ASSISTANT):
            files[name] = digest(source / 'dist' / name)
        mark('Assemble and hash-check allowlisted ZIP and runtime-only installer payload')
        zip_source(source, files, stage / f'rimworld-autopilot-{version}.zip')
        name = 'RimWorld-Autopilot-' + version
        payload = source / 'dist' / (name + '-install')
        execute([py, '-s', '-B', str(source / 'install_payload.py'), str(source), str(payload)], source, env, log)
        names = execute([py, '-s', '-B', '-c', 'import json,install_payload; print(json.dumps(list(install_payload.RUNTIME_FILES)))'], source, env, log, text=True)
        notices = 'WINDOWS-RUNTIME-LICENSES.txt'
        shutil.copyfile(source / notices, payload / notices)
        expected = verify_payload(payload, files, mod17, set(json.loads(names)) | {notices})
        mark('Compile versioned Inno installer from isolated verified payload')
        setup = stage / (name + '-Setup.exe')
        execute([iscc, '/DAppVersion=' + version, '/O' + str(stage), str(source / 'installer/RimWorld-Autopilot.iss')], source, env, log)
        mark('Statically extract installer and compare every file with staged payload')
        unpacked = work / 'extracted'
        unpacked.mkdir()
        execute([inspector, '-x', '-a', '-b', '-q', '-y', '-u', '-d' + str(unpacked), str(setup)], work, env, log)
        recovered = unpacked / '{app}'
        compare(expected, manifest(recovered), 'Extracted installer payload')
        setup_imports = ('rimworld_port17', 'rimworld17_packages', 'rimworld17_profile',
                         'rimworld17_transaction', 'rimworld17_install')
        import_check = ('from importlib import import_module\n'
                        'from pathlib import Path\n'
                        f'for name in {setup_imports!r}:\n'
                        '    assert Path(import_module(name).__file__).resolve().parent == Path.cwd()')
        execute([py, '-s', '-B', '-c', import_check],
                recovered, env, log)
        unexpected = set(p.name for p in unpacked.iterdir()) - {'{app}', 'install_script.iss'}
        if unexpected:
            raise ValueError('Unexpected extracted destinations: ' + ', '.join(sorted(unexpected)))
        alias = stage / 'RimWorld-Autopilot-Installer.exe'
        shutil.copyfile(setup, alias)
        if digest(setup) != digest(alias):
            raise ValueError('Installer aliases differ')
        hashes = manifest(stage)
        proof = dict(commit=args.commit, version=version, sourceArchiveMembers=len(files),
                     extractedPayloadSHA256=expected, sourceAndGUIHashes=files, assetSHA256=hashes)
        (work / 'build-proof.json').write_text(json.dumps(proof, indent=2) + '\n', encoding='utf-8')
        out.mkdir(parents=True, exist_ok=True)
        for name, expected_hash in hashes.items():
            shutil.copyfile(stage / name, out / name)
            if digest(out / name) != expected_hash:
                raise ValueError('Release copy mismatch')
        print(json.dumps(dict(version=version, sourceFiles=len(files), extractedFiles=len(expected), assets=hashes)), flush=True)


if __name__ == '__main__':
    main()
