# Runtime assets

Local-only weight cache for **source-mode development and acceptance**. Everything here is ignored except this README.

- `weights/models/`: YOLO weights such as `yolo11n.pt`.
- `weights/sam/`: SAM/SAM2 weights such as `sam2_t.pt`.

Source mode resolves weights from here: `src/python/studio/config.py` reads `runtime/weights/{models,sam}/*.pt` when the backend is not frozen, and the desktop model pickers plus `scripts/checks/*` and `scripts/acceptance/*` expect those paths.

End users do **not** need this folder. The shipped app downloads the AI runtime and weights from ModelScope (GitHub fallback) into `%LOCALAPPDATA%\LabelOnce\components\<version>\`.

Populate it with `scripts/prepare_models.ps1`:

```powershell
# From an installed AI component directory (contains models/ and sam/)
./scripts/prepare_models.ps1 -ModelSource "$env:LOCALAPPDATA\LabelOnce\components\v1.0.1"

# Or from any folder that holds models/*.pt and sam/*.pt
./scripts/prepare_models.ps1 -ModelSource "D:\LabelOnce\weights"
```

Shippable releases are produced under `dist/`; never commit weights or runtime binaries.
