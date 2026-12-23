# Runtime assets

Local-only runtime assets used for development and acceptance. Everything here is ignored except this README.

- `weights/models/`: YOLO weights such as `yolo11n.pt`.
- `weights/sam/`: SAM/SAM2 weights such as `sam2_t.pt`.
- `ai/`: optional cached or offline AI runtime components.
- `train/`: legacy local training artifacts, if present.

Populate the weights with:

```powershell
./scripts/prepare_models.ps1 -ModelSource "D:\LabelOnce\dist\TrainStudio-WPF"
```

Shippable releases are produced under `dist/`; never commit weights or runtime binaries.
