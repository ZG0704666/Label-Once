# Scripts

Single entry point for setup, build, test and release tasks.

| Script | Purpose |
| --- | --- |
| `install.ps1` / `setup.ps1` | Create the Conda environment, install dependencies and the project .NET SDK, copy local weights. |
| `build.ps1` | Build the PyInstaller backend and publish the WPF app to `dist/TrainStudio-WPF`. |
| `build.cmd` | Double-click wrapper for `build.ps1`. |
| `start.ps1` | Build and launch the WPF app from `src/desktop`. |
| `test.ps1` | Run Python tests and the headless .NET geometry tests. |
| `test-desktop.ps1` | Run the interactive WPF acceptance harness. |
| `prepare_models.ps1` | Copy weights from the installed AI component (or `dist/ai-components/ai-weights.zip`) into `runtime/weights`. |
| `package_ai_components.py` | Create optional AI runtime/weights release assets. |
| `lock_environment.py` | Regenerate `requirements.lock.txt`. |
| `checks/` | Lock sync, release gate, SAM/GPU and packaging checks. |
| `acceptance/` | Frozen-release and progressive acceptance scripts. |

Generated files go to `build/` and `dist/`; local runtime assets go to `runtime/`.
