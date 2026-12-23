# Packaging

Build and installer configuration for Label Once.

- `pyinstaller/Backend.spec`: lightweight/full backend profiles. Set `LABELONCE_BUILD_PROFILE=full` for the AI runtime.
- `pyinstaller/runtime_hooks/rth_torch.py`: torch/CUDA DLL search-path fix for the frozen full backend.
- `windows/`: reserved for installer assets such as Inno Setup scripts.

Build from the repository root:

```powershell
./scripts/build.ps1
./scripts/build.ps1 -IncludeAiRuntime -Version vX.Y.Z
```

Outputs:

- `build/backend/`, `build/backend-ai/`: PyInstaller intermediates;
- `dist/TrainStudio-WPF/`: shippable lightweight desktop package;
- `dist/ai-components/`: optional AI runtime/weights release assets.
