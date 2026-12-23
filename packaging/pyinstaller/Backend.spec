# Qt is intentionally excluded from the production backend.
import os
import sys
from pathlib import Path
from PyInstaller.utils.hooks import collect_data_files, collect_submodules, collect_dynamic_libs

# The spec lives in packaging/pyinstaller/; the source package is src/python/.
_spec = globals().get('SPEC')
ROOT_DIR = Path(_spec).resolve().parents[2] if _spec else Path.cwd().resolve()
PYTHON_ROOT = ROOT_DIR / 'src' / 'python'
_full = os.environ.get('LABELONCE_BUILD_PROFILE', 'lightweight').lower() == 'full'
hiddenimports = ['studio.bridge', 'studio.worker']
datas = []
binaries = []
runtime_hooks = []
excludes = ['pytest', 'notebook', 'IPython', 'PySide6', 'PyQt6', 'PyQt5', 'tkinter', 'tensorflow', 'jax']
# The release gate runs inside the frozen worker; keep the script available there.
_gate_script = ROOT_DIR / 'scripts' / 'checks' / 'check_release_gate.py'
if _gate_script.is_file():
    datas.append((str(_gate_script), 'scripts/checks'))
if _full:
    # Core AI runtime covers SAM2, YOLO inference/training/evaluation and TorchScript.
    # TensorRT, OpenVINO and ONNX exporters are separate optional accelerators so a
    # first-run CUDA runtime download remains within the 5 GB delivery budget.
    hiddenimports += collect_submodules('ultralytics') + ['torchvision', 'torch.distributed.run']
    datas += collect_data_files('ultralytics')
    runtime_hooks.append(str(ROOT_DIR / 'packaging' / 'pyinstaller' / 'runtime_hooks' / 'rth_torch.py'))
    excludes += ['tensorrt', 'tensorrt_bindings', 'tensorrt_libs', 'onnxruntime', 'onnxslim', 'openvino']
else:
    # Main installer stays usable for offline image annotation. Heavy AI support
    # ships as an optional runtime component and is installed separately.
    excludes += ['torch', 'torchvision', 'ultralytics', 'tensorrt', 'tensorrt_libs',
        'onnxruntime', 'onnxslim', 'openvino', 'cuda', 'triton']

# Conda keeps these stdlib dependencies outside DLLs; they must also be present
# when the frozen app runs on a machine without Conda in PATH.
for _dll in ('LIBBZ2.dll', 'libexpat.dll', 'libssl-3-x64.dll', 'ffi.dll'):
    _path = os.path.join(sys.prefix, 'Library', 'bin', _dll)
    if os.path.isfile(_path):
        binaries.append((_path, '.'))

# Torch distributed configuration inspects Python source during frozen startup.
module_collection_mode = {'torch': 'pyz+py'} if _full else {}
a = Analysis([str(PYTHON_ROOT / 'backend' / 'backend_launch.py')], pathex=[str(PYTHON_ROOT)], hiddenimports=hiddenimports,
    datas=datas, binaries=binaries, runtime_hooks=runtime_hooks, excludes=excludes,
    module_collection_mode=module_collection_mode)
pyz = PYZ(a.pure)
# Force the modern VS2022 CRT from System32 into the bundle. PyInstaller otherwise
# picks the stale conda-env-root copies (msvcp140 14.16 / vcruntime140_1 14.27),
# which fail to load torch's c10.dll (WinError 1114).
import os as _os
_CRT_NAMES = {'msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll'}
_system32 = _os.path.join(_os.environ.get('WINDIR', r'C:\Windows'), 'System32')
a.binaries = [(n, p, t) for (n, p, t) in a.binaries
              if _os.path.basename(n).lower() not in _CRT_NAMES]
for _n in sorted(_CRT_NAMES):
    _src = _os.path.join(_system32, _n)
    if _os.path.isfile(_src):
        a.binaries.append((_n, _src, 'BINARY'))
# Console subsystem preserves stdin/stdout; WPF uses CREATE_NO_WINDOW + redirected pipes.
exe = EXE(pyz, a.scripts, exclude_binaries=True, name='backend', console=True, debug=False)
_bundle = 'backend-ai' if _full else 'backend'
coll = COLLECT(exe, a.binaries, a.datas, name=_bundle)
with open(os.path.join(DISTPATH, _bundle, 'build-profile.txt'), 'w', encoding='ascii') as _profile:
    _profile.write('full' if _full else 'lightweight')
