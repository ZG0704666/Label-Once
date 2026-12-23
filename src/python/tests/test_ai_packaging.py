import hashlib
import importlib.util
import json
import zipfile
from pathlib import Path

import pytest

_spec = importlib.util.spec_from_file_location('package_ai_components', Path(__file__).parents[3]/'scripts/package_ai_components.py')
_module = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_module)
package = _module.package
_mirror_spec = importlib.util.spec_from_file_location('check_ai_mirror', Path(__file__).parents[3]/'scripts/checks/check_ai_mirror.py')
_mirror = importlib.util.module_from_spec(_mirror_spec)
_mirror_spec.loader.exec_module(_mirror)


def test_optional_ai_assets_have_verifiable_sizes_hashes_and_layout(tmp_path):
    runtime = tmp_path/'runtime'
    runtime.mkdir()
    (runtime/'backend.exe').write_bytes(b'fake-backend')
    (runtime/'build-profile.txt').write_text('full', encoding='ascii')
    sam = tmp_path/'sam'
    sam.mkdir()
    (sam/'sam2_t.pt').write_bytes(b'fake-weights')
    output = tmp_path/'assets'
    manifest = package(runtime, output, 'v1.0.0', [sam])
    assert json.loads((output/'ai-runtime-manifest.json').read_text()) == manifest
    for key in ('runtime', 'weights'):
        entry = manifest[key]
        path = output/entry['asset']
        assert path.stat().st_size == entry['size']
        assert hashlib.sha256(path.read_bytes()).hexdigest() == entry['sha256']
        with zipfile.ZipFile(path) as archive:
            assert sum(p.file_size for p in archive.infolist()) == entry['unpackedSize']
            assert ('backend/backend.exe' if key == 'runtime' else 'sam/sam2_t.pt') in archive.namelist()


def test_rejects_lightweight_backend_and_invalid_release_version(tmp_path):
    (tmp_path/'backend.exe').write_bytes(b'fake')
    (tmp_path/'build-profile.txt').write_text('lightweight')
    with pytest.raises(ValueError, match='full AI'):
        package(tmp_path, tmp_path.parent/'unused-output', 'v1.0.0')
    with pytest.raises(ValueError, match='版本'):
        package(tmp_path, tmp_path.parent/'unused-output', '../../oops')


def test_splits_large_release_asset_below_upload_limit(tmp_path, monkeypatch):
    runtime = tmp_path/'runtime'
    runtime.mkdir()
    (runtime/'backend.exe').write_bytes(b'x'*4096)
    (runtime/'build-profile.txt').write_text('full', encoding='ascii')
    monkeypatch.setattr(_module, 'MAX_RELEASE_ASSET_SIZE', 128)
    output = tmp_path/'assets'
    manifest = package(runtime, output, 'v2.0.0', weights=[])
    asset = manifest['runtime']
    assert asset['parts'] and all(part['size'] <= 128 for part in asset['parts'])
    whole = b''.join((output/part['asset']).read_bytes() for part in asset['parts'])
    assert hashlib.sha256(whole).hexdigest() == asset['sha256']
    with zipfile.ZipFile(__import__('io').BytesIO(whole)) as archive:
        assert 'backend/backend.exe' in archive.namelist()
    assert not (output/asset['asset']).exists()


def test_modelscope_repo_adds_versioned_paths_for_runtime_weights_and_parts(tmp_path, monkeypatch):
    runtime = tmp_path/'runtime'
    runtime.mkdir()
    (runtime/'backend.exe').write_bytes(b'x'*4096)
    (runtime/'build-profile.txt').write_text('full', encoding='ascii')
    sam = tmp_path/'sam'
    sam.mkdir()
    (sam/'sam2_t.pt').write_bytes(b'weights')
    monkeypatch.setattr(_module, 'MAX_RELEASE_ASSET_SIZE', 128)
    output = tmp_path/'assets'
    manifest = package(runtime, output, 'v2.1.0', [sam], 'owner/labelonce-ai')
    assert manifest['modelScopeRepo'] == 'owner/labelonce-ai'
    assert manifest['modelScopeRevision'] == 'master'
    assert manifest['runtime']['modelScopePath'] == 'releases/v2.1.0/ai-runtime-win-x64.zip'
    assert all(part['modelScopePath'] == f"releases/v2.1.0/{part['asset']}" for part in manifest['runtime']['parts'])
    assert manifest['weights']['modelScopePath'] == 'releases/v2.1.0/ai-weights.zip'


def test_rejects_invalid_modelscope_repo(tmp_path):
    runtime = tmp_path/'runtime'
    runtime.mkdir()
    (runtime/'backend.exe').write_bytes(b'fake')
    (runtime/'build-profile.txt').write_text('full', encoding='ascii')
    with pytest.raises(ValueError, match='owner/name'):
        package(runtime, tmp_path/'out', 'v1.0.0', modelscope_repo='../unsafe')
    with pytest.raises(ValueError, match='owner/name'):
        package(runtime, tmp_path/'out-2', 'v1.0.0', modelscope_repo='owner/..')


def test_mirror_checker_verifies_local_split_assets_and_paths(tmp_path):
    folder = tmp_path/'mirror-assets'
    folder.mkdir()
    first, second = b'first-', b'second'
    (folder/'runtime.zip.001').write_bytes(first)
    (folder/'runtime.zip.002').write_bytes(second)
    parts = [
        {'asset': 'runtime.zip.001', 'size': len(first), 'sha256': hashlib.sha256(first).hexdigest(), 'modelScopePath': 'releases/v1.0.0/runtime.zip.001'},
        {'asset': 'runtime.zip.002', 'size': len(second), 'sha256': hashlib.sha256(second).hexdigest(), 'modelScopePath': 'releases/v1.0.0/runtime.zip.002'},
    ]
    manifest = {
        'modelScopeRepo': 'owner/labelonce-ai', 'modelScopeRevision': 'master',
        'runtime': {'asset': 'runtime.zip', 'size': len(first+second), 'sha256': hashlib.sha256(first+second).hexdigest(), 'parts': parts},
        'weights': None,
    }
    (folder/'ai-runtime-manifest.json').write_text(json.dumps(manifest), encoding='utf-8')
    assert _mirror.check(folder) == ['runtime.zip.001', 'runtime.zip.002']
    assert 'FilePath=releases%2Fv1.0.0%2Fruntime.zip.001' in _mirror.mirror_url('owner/labelonce-ai', 'master', parts[0]['modelScopePath'])
    (folder/'runtime.zip.001').write_bytes(b'bad')
    with pytest.raises(ValueError, match='SHA-256'):
        _mirror.check(folder)
