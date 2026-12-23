"""Verify optional AI assets locally and, with --remote, byte-for-byte on ModelScope."""
import argparse
import hashlib
import json
import re
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def mirror_url(repo, revision, path):
    if not re.fullmatch(r'[A-Za-z0-9_-][A-Za-z0-9_.-]*/[A-Za-z0-9_-][A-Za-z0-9_.-]*', repo):
        raise ValueError('ModelScope 仓库格式必须为 owner/name')
    if any(part in ('', '.', '..') for part in path.split('/')) or path.startswith('/') or '\\' in path or ':' in path:
        raise ValueError('无效的 ModelScope 文件路径')
    query = urllib.parse.urlencode(dict(Revision=revision, FilePath=path))
    return f'https://www.modelscope.cn/api/v1/models/{repo}/repo?{query}'


def verify_stream(stream, asset, aggregate=None):
    digest = hashlib.sha256()
    size = 0
    while True:
        chunk = stream.read(1024 * 1024)
        if not chunk:
            break
        size += len(chunk)
        if size > asset['size']:
            raise ValueError(f"文件大小超限：{asset['asset']}")
        digest.update(chunk)
        if aggregate is not None:
            aggregate.update(chunk)
    if size != asset['size'] or digest.hexdigest().lower() != asset['sha256'].lower():
        raise ValueError(f"文件大小或 SHA-256 不一致：{asset['asset']}")


def check(assets_dir, remote=False):
    folder = Path(assets_dir).resolve()
    manifest = json.loads((folder/'ai-runtime-manifest.json').read_text(encoding='utf-8-sig'))
    repo = manifest.get('modelScopeRepo')
    if not repo:
        raise ValueError('清单未配置 modelScopeRepo；请先重新打包或补齐镜像元数据')
    verified = []
    for component in (manifest['runtime'], manifest.get('weights')):
        if component is None:
            continue
        parts = component.get('parts') or [component]
        local_digest = hashlib.sha256()
        local_size = 0
        remote_digest = hashlib.sha256()
        remote_size = 0
        for asset in parts:
            name = asset['asset']
            if Path(name).name != name or '/' in name or '\\' in name or ':' in name:
                raise ValueError('无效的组件文件名')
            with (folder/name).open('rb') as stream:
                verify_stream(stream, asset, local_digest if len(parts) > 1 else None)
            if len(parts) > 1:
                local_size += asset['size']
            url = mirror_url(repo, manifest.get('modelScopeRevision', 'master'), asset['modelScopePath'])
            if remote:
                request = urllib.request.Request(url, headers={'User-Agent': 'LabelOnce-release-check/1'})
                with urllib.request.urlopen(request, timeout=60) as stream:
                    verify_stream(stream, asset, remote_digest if len(parts) > 1 else None)
                if len(parts) > 1:
                    remote_size += asset['size']
            verified.append(name)
        if len(parts) > 1:
            if local_size != component['size'] or local_digest.hexdigest().lower() != component['sha256'].lower():
                raise ValueError(f"本地分片拼接后的大小或 SHA-256 不一致：{component['asset']}")
            if remote and (remote_size != component['size'] or remote_digest.hexdigest().lower() != component['sha256'].lower()):
                raise ValueError(f"远端分片拼接后的大小或 SHA-256 不一致：{component['asset']}")
    return verified


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assets', type=Path, default=ROOT / 'dist' / 'ai-components')
    parser.add_argument('--remote', action='store_true', help='下载所有镜像资产并校验；会消耗约 3 GB 流量')
    args = parser.parse_args()
    for name in check(args.assets, args.remote):
        print(f'PASS {name}')


if __name__ == '__main__':
    main()
