"""Package the published Windows app and the reproducible source project."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import zipfile

ROOT = Path(__file__).resolve().parents[1]
VERSION = '0.2.20'
RELEASE = ROOT / 'release'
RUNTIME_PROFILES = {'user-data', 'test-data'}
MANIFEST = Path('docs/manifest.json')
BUNDLE_ENTRIES = ('Cocoa.Desktop.exe', 'runtime', 'docs')


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def read_report(path):
    return json.loads(path.read_text(encoding='utf-8'))


def passed_checks(name, report):
    checks = report['checks']
    if not checks or not all(check['pass'] for check in checks):
        raise RuntimeError(f'The {name} checks must pass before packaging.')
    return len(checks)


def release_tests(qa, menu_only, frontend_only):
    if frontend_only:
        smoke = read_report(qa / 'frontend-smoke.json')
        if smoke.get('scope') != 'frontend' or not smoke['ok']:
            raise RuntimeError('Run the settings UI checks before packaging.')
        return {'scope': 'frontend', 'frontend_checks_passed': passed_checks('settings UI', smoke)}

    native = read_report(qa / 'windows-final/windows-integration.json')
    if menu_only:
        if native.get('scope') != 'menu':
            raise RuntimeError('Run the focused menu checks before packaging.')
        return {'scope': 'menu', 'menu_checks_passed': passed_checks('menu', native)}
    core = read_report(qa / 'core-tests.json')
    smoke = read_report(qa / 'release-smoke.json')
    if native.get('scope') != 'full' or not smoke['ok']:
        raise RuntimeError('Run the full Windows and release smoke checks before packaging.')
    passed_checks('release smoke', smoke)
    return {
        'core_checks_passed': passed_checks('core', core),
        'windows_checks_passed': passed_checks('Windows', native),
        'release_smoke_passed': True,
    }


def write_zip(destination, paths, base, prefix, level):
    with zipfile.ZipFile(destination, 'w', zipfile.ZIP_DEFLATED, compresslevel=level) as archive:
        for path in paths:
            archive.write(path, Path(prefix) / path.relative_to(base))


def write_runtime(destination, app, files):
    if destination.suffix == '.zip':
        write_zip(destination, files, app, app.name, level=9)
        return

    # Windows tar reads Unicode paths directly and can write solid LZMA2 archives.
    subprocess.run([
        'tar.exe', '-c', '--format', '7zip', '--options', '7zip:compression=lzma2,7zip:compression-level=9',
        *(f'--exclude={name}' for name in sorted(RUNTIME_PROFILES)), '--exclude=*.pdb',
        '-f', str(destination), *(f'{app.name}/{name}' for name in BUNDLE_ENTRIES),
    ], cwd=app.parent, check=True)


def verify_runtime(archive_path, app, manifest, staging):
    extracted = staging / 'extracted'
    extracted.mkdir()
    if archive_path.suffix == '.zip':
        with zipfile.ZipFile(archive_path) as archive:
            archive.extractall(extracted)
    else:
        subprocess.run(['tar.exe', '-xf', str(archive_path), '-C', str(extracted)], check=True)

    expected = {f"{app.name}/{entry['path']}": entry['sha256'] for entry in manifest['files']}
    expected[f'{app.name}/{MANIFEST.as_posix()}'] = digest(app / MANIFEST)
    files = {path.relative_to(extracted).as_posix(): path for path in extracted.rglob('*') if path.is_file()}
    if files.keys() != expected.keys():
        raise RuntimeError('The archive file list differs from the release manifest.')
    for name, sha256 in expected.items():
        if digest(files[name]) != sha256:
            raise RuntimeError(f'The archive content differs from the release manifest: {name}')
    return len(files)


def write_source(destination, qa, menu_only, frontend_only):
    excluded = {'bin', 'obj', '__pycache__', 'rig', *RUNTIME_PROFILES}
    paths = [ROOT / name for name in ('README.md', '.gitignore', 'global.json', 'Cocoa.RabbitHouse.slnx')]
    for name in ('src', 'tests', 'assets/sprites', 'assets/ladders', 'assets/outfit-previews', 'assets/source',
                 'artwork', 'magic-circle', 'config', 'scripts', 'docs'):
        paths.extend(path for path in (ROOT / name).rglob('*')
                     if path.is_file() and not excluded.intersection(path.relative_to(ROOT).parts))
    paths.extend(ROOT / name for name in ('assets/cocoa.ico', 'assets/reference/app-icon.png', 'assets/reference/portrait.png'))
    if not menu_only:
        reports = ('frontend-smoke.json',) if frontend_only else ('core-tests.json', 'release-smoke.json')
        paths.extend(qa / name for name in reports)
        for name in ('asset-comparison.json', 'render-comparison.json', 'memory-comparison.json'):
            if (qa / name).is_file():
                paths.append(qa / name)
        paths.extend(qa.parent / name for name in ('asset-cleanup.json', 'asset-summary.json')
                     if (qa.parent / name).is_file())
    report_folders = ('settings-frontend',) if frontend_only else ('windows-final', 'settings-release', 'wardrobe')
    for name in report_folders:
        paths.extend(path for path in (qa / name).glob('*.json') if path.name != 'backdrop-stage.json')
    write_zip(destination, sorted(set(paths)), ROOT, 'Cocoa-Source', level=6)
    with zipfile.ZipFile(destination) as archive:
        bad_file = archive.testzip()
        if bad_file:
            raise RuntimeError(f'Source archive verification failed: {bad_file}')
        return len(archive.infolist())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    scope = parser.add_mutually_exclusive_group()
    scope.add_argument('--menu-only', action='store_true', help='Package a release verified with the focused menu suite')
    scope.add_argument('--frontend-only', action='store_true', help='Package a release verified with the settings UI suite')
    parser.add_argument('--zip', action='store_true', help='Use ZIP for the offline runtime instead of 7z')
    parser.add_argument('--shared-dotnet', action='store_true', help='Package the build that uses a shared .NET runtime')
    args = parser.parse_args()

    app = RELEASE / f'RabbitHouse-Cocoa-v{VERSION}'
    qa = ROOT / 'artifacts/qa' / f'v{VERSION}'
    runtime_name = f'心爱桌宠_v{VERSION}_Windows_x64'
    if args.shared_dotnet:
        app = app.with_name(app.name + '-shared-dotnet')
        qa /= 'shared-dotnet'
        runtime_name += '_共享NET'
    runtime = RELEASE / (runtime_name + ('.zip' if args.zip or args.shared_dotnet else '.7z'))
    published = app / 'runtime'
    if not (app / 'Cocoa.Desktop.exe').is_file() or not (published / 'Cocoa.Desktop.deps.json').is_file():
        raise RuntimeError(f'Build the release first: {app}')
    if args.shared_dotnet == (published / 'coreclr.dll').is_file():
        raise RuntimeError('The published directory does not match the selected .NET deployment mode.')

    tests = release_tests(qa, args.menu_only, args.frontend_only)
    shutil.copyfile(ROOT / 'README.md', app / 'docs/使用说明.md')
    shutil.copyfile(ROOT / 'docs/TESTING.md', app / 'docs/验证与限制.md')
    manifest_path = app / MANIFEST
    payload = [
        path for path in sorted(app.rglob('*')) if path.is_file() and path != manifest_path
        and path.relative_to(app).parts[0] in BUNDLE_ENTRIES and path.suffix.lower() != '.pdb'
        and not RUNTIME_PROFILES.intersection(path.relative_to(app).parts)
    ]
    animations = read_report(published / 'config/animations.json')
    sprites = published / 'assets/sprites'
    required_sheets = {frame['sheet'] for frame in animations['frames'].values()}
    outfit_sprites = sprites / 'outfits'
    outfits = ['rabbit-house']
    if outfit_sprites.is_dir():
        outfits.extend(folder.name for folder in sorted(outfit_sprites.iterdir()) if folder.is_dir()
                       and all((folder / sheet).is_file() for sheet in required_sheets))
    manifest = {
        'version': VERSION,
        'platform': 'Windows x64',
        'dotnet': 'shared' if args.shared_dotnet else 'self-contained',
        'frames': len(animations['frames']),
        'clips': len(animations['clips']),
        'outfits': outfits,
        'tests': tests,
        'files': [
            {'path': path.relative_to(app).as_posix(), 'bytes': path.stat().st_size, 'sha256': digest(path)}
            for path in payload
        ],
    }
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    with TemporaryDirectory(prefix='.package-', dir=RELEASE) as temp:
        staging = Path(temp)
        staged_runtime = staging / runtime.name
        write_runtime(staged_runtime, app, [*payload, manifest_path])
        archive_counts = {runtime: verify_runtime(staged_runtime, app, manifest, staging)}
        if not args.shared_dotnet:
            source = RELEASE / f'心爱桌宠_v{VERSION}_源码.zip'
            archive_counts[source] = write_source(staging / source.name, qa, args.menu_only, args.frontend_only)

        archives = []
        for path, entries in archive_counts.items():
            staged_archive = staging / path.name
            archives.append({
                'path': str(path), 'entries': entries, 'bytes': staged_archive.stat().st_size,
                'sha256': digest(staged_archive), 'integrity': 'passed',
            })
            staged_archive.replace(path)
    (qa / 'package-validation.json').write_text(json.dumps({'ok': True, 'archives': archives},
                                                           ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(archives, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()

