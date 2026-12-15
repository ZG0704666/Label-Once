import hashlib
import importlib.util
import json
import zipfile
from pathlib import Path

import pytest

_spec = importlib.util.spec_from_file_location('package_ai_components', Path(__file__).parents[1]/'scripts/package_ai_components.py')
_module = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_module)
package = _module.package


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
