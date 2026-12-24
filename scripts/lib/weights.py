"""Locate local weights for source-mode checks and acceptance runs.

The packaged weights asset ships ``sam/sam2_t.pt`` while the individual ModelScope
download writes ``sam/sam2.1_t.pt``; both names are accepted here so the scripts keep
working whichever route populated ``runtime/weights``.
"""
from pathlib import Path

SAM_NAMES = ('sam2_t.pt', 'sam2.1_t.pt')
YOLO_NAMES = ('yolo11n.pt', 'yolov8n.pt')


def _pick(folder, names, pattern):
    folder = Path(folder)
    if not folder.is_dir():
        return None
    for name in names:
        path = folder/name
        if path.is_file():
            return str(path)
    matches = sorted(folder.glob(pattern))
    return str(matches[0]) if matches else None


def sam_weight(root):
    """SAM/SAM2 weight under ``<root>/runtime/weights/sam``; raises with a fix hint."""
    path = _pick(Path(root)/'runtime/weights/sam', SAM_NAMES, 'sam*.pt')
    if path is None:
        raise FileNotFoundError('缺少 SAM 权重：请先安装 AI 组件并运行 scripts/prepare_models.ps1')
    return path


def yolo_weight(root):
    """YOLO weight under ``<root>/runtime/weights/models``; raises with a fix hint."""
    path = _pick(Path(root)/'runtime/weights/models', YOLO_NAMES, '*.pt')
    if path is None:
        raise FileNotFoundError('缺少 YOLO 权重：请先安装 AI 组件并运行 scripts/prepare_models.ps1')
    return path


def sam_from(paths):
    """Pick the SAM weight out of a ``hello`` payload's ``sam_models`` list."""
    paths = [str(p) for p in paths or ()]
    for name in SAM_NAMES:
        for path in paths:
            if Path(path).name == name:
                return path
    if paths:
        return paths[0]
    raise FileNotFoundError('后端未报告任何 SAM 权重：请先安装 AI 组件')
