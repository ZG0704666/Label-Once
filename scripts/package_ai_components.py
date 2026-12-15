"""Create optional GitHub Release assets (no publishing or network access)."""
import argparse
import hashlib
import json
import re
import zipfile
from pathlib import Path

MAX_RELEASE_ASSET_SIZE = 1900000000


def archive(folder, target, prefix=''):
    unpacked = 0
    with zipfile.ZipFile(target, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=1, allowZip64=True) as output:
        for path in sorted(folder.rglob('*')):
            if not path.is_file():
                continue
            if path.is_symlink():
                raise ValueError(f'不支持符号链接：{path}')
            output.write(path, (Path(prefix)/path.relative_to(folder)).as_posix())
            unpacked += path.stat().st_size
    return descriptor(target, unpacked)


def descriptor(path, unpacked, split_threshold=None):
    split_threshold = split_threshold or MAX_RELEASE_ASSET_SIZE
    sha = hashlib.sha256()
    with path.open('rb') as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b''):
            sha.update(chunk)
    result = dict(asset=path.name, sha256=sha.hexdigest(), size=path.stat().st_size, unpackedSize=unpacked)
    if result['size'] > split_threshold:
        parts = []
        with path.open('rb') as source:
            index = 1
            while True:
                part = path.with_name(f'{path.name}.{index:03d}')
                written = 0
                with part.open('wb') as output:
                    while written < split_threshold:
                        chunk = source.read(min(1024 * 1024, split_threshold - written))
                        if not chunk:
                            break
                        output.write(chunk)
                        written += len(chunk)
                if written == 0:
                    part.unlink(missing_ok=True)
                    break
                part_descriptor = descriptor(part, 0, split_threshold)
                parts.append(dict(asset=part.name, sha256=part_descriptor['sha256'], size=part_descriptor['size']))
                index += 1
        result['parts'] = parts
        path.unlink()
    return result


def package(runtime, destination, version, weights=()):
    if not re.fullmatch(r'v[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?', version):
        raise ValueError('版本必须为 vX.Y.Z（可带预发布后缀），并与 GitHub Release 标签一致')
    runtime, destination = Path(runtime).resolve(), Path(destination).resolve()
    if runtime == destination or runtime in destination.parents:
        raise ValueError('输出目录不能位于运行时目录内')
    if not (runtime/'backend.exe').is_file():
        raise ValueError('运行时缺少 backend.exe')
    if not (runtime/'build-profile.txt').is_file() or (runtime/'build-profile.txt').read_text(encoding='ascii').strip() != 'full':
        raise ValueError('必须使用 full AI 后端；先以 LABELONCE_BUILD_PROFILE=full 运行 PyInstaller Backend.spec')
    destination.mkdir(parents=True, exist_ok=True)
    runtime_asset = archive(runtime, destination/'ai-runtime-win-x64.zip', 'backend')
    manifest = dict(schema=1, version=version, runtime=runtime_asset, weights=None)
    files = [(Path(folder).name, file) for folder in weights for file in sorted(Path(folder).glob('*.pt'))]
    if files:
        target = destination/'ai-weights.zip'
        with zipfile.ZipFile(target, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=1, allowZip64=True) as output:
            for name, file in files:
                if name not in ('sam', 'models'):
                    raise ValueError('权重目录名称必须为 sam 或 models')
                output.write(file, (Path(name)/file.name).as_posix())
        manifest['weights'] = descriptor(target, sum(f.stat().st_size for _, f in files))
    (destination/'ai-runtime-manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    checksums = []
    for asset in (runtime_asset, manifest['weights']):
        if asset:
            if asset.get('parts'):
                checksums.extend(f'{part["sha256"]}  {part["asset"]}' for part in asset['parts'])
            else:
                checksums.append(f'{asset["sha256"]}  {asset["asset"]}')
    (destination/'SHA256SUMS').write_text('\n'.join(checksums)+'\n', encoding='ascii')
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, default=Path('dist/backend-ai'))
    parser.add_argument('--output', type=Path, default=Path('dist/ai-components'))
    parser.add_argument('--version', required=True)
    parser.add_argument('--weights', type=Path, nargs='*', default=[Path('sam'), Path('models')])
    args = parser.parse_args()
    print(json.dumps(package(args.runtime, args.output, args.version, args.weights), ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
