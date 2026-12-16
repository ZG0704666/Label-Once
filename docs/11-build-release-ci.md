# 构建、打包与 CI

本文说明如何构建 Qt 版/后端/WPF 成品、PyInstaller 配置要点，以及 GitHub Actions 流水线的结构与本次 CI 修复。

---

## 1. 构建脚本一览

| 脚本 | 作用 |
| --- | --- |
| `scripts/install.ps1` | 安装 Python/Conda 环境、依赖、.NET SDK、模型权重 |
| `desktop/scripts/setup.ps1` | 安装的实际实现 |
| `desktop/scripts/build.ps1` | 打包后端 + 发布 WPF 到 `Release/TrainStudio-WPF` |
| `desktop/scripts/start.ps1` | 编译并启动 WPF（可传项目路径） |
| `desktop/scripts/test.ps1` | Python 测试 + Core 几何测试 |
| `scripts/prepare_models.ps1` | 从配套成品目录复制 `.pt` 权重 |
| `scripts/lock_environment.py` | 重新生成 `requirements.lock.txt` |

---

## 2. WPF 成品构建

```powershell
./desktop/scripts/build.ps1
```

默认流程构建轻量离线标注版：

1. 用 Backend.spec 以 lightweight 配置构建 Python 后端，排除 Torch、Ultralytics、TensorRT、OpenVINO、ONNX Runtime 和 CUDA；
2. self-contained 发布 WPF 到隔离暂存目录；
3. 把 dist/backend/* 复制到成品 backend/，不复制本机权重；
4. 生成文件清单并统计最终目录字节数，默认不得超过十进制 5,000,000,000 字节；
5. 全部成功后才切换成品目录，构建日志保存在 logs/build/。

如通过双击启动构建，请使用 desktop/scripts/build.cmd；成功和失败后均等待按键，并保留原始退出码。直接运行 build.ps1 时默认等待 Enter；自动化使用 -NoPause。build.ps1 保存为 UTF-8 BOM，兼容 Windows PowerShell 5.1；不要移除 BOM。日志位于 logs/build/。
产物入口：`Release/TrainStudio-WPF/LabelOnce.exe`。

可用 -SkipBackend 跳过后端打包（要求已有后端的 profile 与当前配置一致）。-IncludeAiRuntime -Version vX.Y.Z 构建独立 AI 后端到 dist/backend-ai，并在 dist/ai-components 生成可选 Release 资产，不进入轻量主包。资产包括运行时分片 ZIP、可选权重 ZIP、SHA-256 清单与 ai-runtime-manifest.json；上传到同标签 GitHub Release 后供桌面端下载。

> 分发时复制整个 Release/TrainStudio-WPF/，保留 backend/ 与运行库；不要只复制 EXE。轻量主包支持离线手工标注；SAM、训练与评测可在设置页按需安装 AI 运行时与权重。

### 2.1 AI 下载源：方案 C（已确认）

主安装包/下载包限制为十进制 5 GB；CUDA 运行时和 SAM/YOLO 权重作为可选组件独立下载。ModelScope 是两类组件的默认下载源；GitHub Release 保留发布版本、清单、SHA-256 和相同资产。设置可切换 GitHub，也支持本地离线清单。

桌面端会先从公开仓库 `ZG0704666/labelonce-ai` 的 `master/ai-runtime-manifest.json` 读取清单，清单不可用时回退 GitHub Release。组件下载仍按用户选定的来源执行；选择 ModelScope 时，镜像文件失败或清单未配置镜像路径会回退 GitHub。模型仓库的清单放在根目录，版本资产放在 `releases/<版本>/`；同一版本的资产路径不可覆盖。

发布步骤：

1. 在 `ZG0704666` 账户下创建公开模型仓库 `labelonce-ai`；发布环境登录，禁止把令牌写进源码、清单或日志。仓库未创建或资产未上传时，客户端会回退 GitHub。
2. 打包时传入 `-IncludeAiRuntime -Version v1.0.1 -ModelScopeRepo ZG0704666/labelonce-ai -NoPause`，或设置环境变量 `LABELONCE_MODELSCOPE_REPO`。分片与权重路径固定为 `releases/v1.0.1/文件名`，同一版本的文件不得替换；内容变化必须发布新版本。
3. 执行 python scripts/checks/check_ai_mirror.py --assets dist/ai-components，校验本地资产。使用 ModelScope 官方 Hub SDK 或网页上传 dist/ai-components 的全部文件到仓库 releases/vX.Y.Z/。发布工具环境与应用运行环境分离，不把上传 SDK 加入主包依赖。上传方案参考 [ModelScope Hub SDK](https://github.com/modelscope/modelscope)。
4. 执行 python scripts/checks/check_ai_mirror.py --assets dist/ai-components --remote，完整下载镜像并核对字节数和 SHA-256；不能只凭 HEAD 200 判断上传成功。
5. 把打包生成的 `ai-runtime-manifest.json` 上传到 ModelScope 仓库根目录，并上传全部资产到版本目录。用 `--remote` 校验镜像通过后，再把同一批资产、清单和 `SHA256SUMS` 上传到同标签 GitHub Release，最后发布 Release。清单 schema 仍为 1，镜像字段可选，旧客户端继续用 GitHub。

下载器最多并发两个发布分片，每个源最多尝试三次，遇到 401/403/404 不重复等待；60 秒无数据触发重试。支持 HTTP Range 续传，服务器忽略 Range 时安全从头下载。以版本和 SHA-256 标识缓存，失败/取消后保留有效分片；重新安装时校验后复用。源站切换仍按相同清单校验，安装成功后才删除所用缓存。用户可在设置中指定 AI 组件目录；空间预检按目标磁盘、缓存缺口、暂存包与解压空间估算。原 AI 运行时在新后端自检成功前保持可用。

下载进度占总流程的 75%，校验占 5%，解压占 14%，自检和启用占 6%；显示来源、总字节数、速度及预计剩余时间。速度受网络影响，不能承诺固定提速倍数。

---

## 3. PyInstaller 配置

### 3.1 Backend.spec（轻量与完整 AI 两种配置）

Both profiles share the same headless entry point. The default lightweight profile packages the JSONL bridge, image/video utilities and offline annotation dependencies. It excludes Torch, Ultralytics, TensorRT, OpenVINO, ONNX Runtime and CUDA, and writes build-profile.txt as lightweight.

The full core profile collects Ultralytics submodules, Torch and scripts/rth_torch.py for SAM2, YOLO inference/training/evaluation and TorchScript export. TensorRT, OpenVINO and ONNX exporters are excluded from the first-run runtime to keep the optional CUDA download under 5 GB. The profile writes build-profile.txt as full. The build script sends it to dist/backend-ai; scripts/package_ai_components.py creates the core runtime and optional model-weight archives, SHA-256 manifest and release parts. Runtime archives are split into assets below 1.9 GB for GitHub Release upload.

Both profiles force the modern System32 VS2022 CRT into the bundle. This prevents the stale Conda CRT copies from causing torch c10.dll initialization failures. console=True preserves stdin/stdout protocol pipes while the WPF process starts the backend hidden.

### 3.2 `scripts/rth_torch.py`

运行时钩子用于修正 torch 的 DLL 搜索路径（尤其是 CUDA/cuDNN 依赖），确保冻结环境能找到随包分发的库。

---

## 4. GitHub Actions 流水线

工作流：`.github/workflows/ci.yml`，名称 `Label Once CI/CD`。

### 4.1 触发条件

- push 到 `main`；
- push 标签 `v*.*.*`；
- pull request 到 `main`；
- 手动 `workflow_dispatch`。

权限：`contents: read`。

### 4.2 作业

| 作业 | Runner | 条件 | 内容 |
| --- | --- | --- | --- |
| `python-tests` | `windows-latest` | 总是 | Python 3.10 + 轻量测试依赖 + `pytest -q` |
| `dotnet-build` | `windows-latest` | 总是 | `dotnet restore/build LabelOnce.sln -c Release` |
| `package-windows` | `windows-latest` | tag 或手动 | 发布 self-contained WPF 并上传 artifact（**仅 WPF 构建冒烟**；可分发的完整成品由 `desktop/scripts/build.ps1` 在具备 labelonce 环境的机器上产出） |

`package-windows` 依赖前两个作业；PR 只跑测试与构建，不打正式包。

### 4.3 Python 测试环境

```yaml
- name: Install test dependencies
  run: |
    python -m pip install --upgrade pip
    python -m pip install pytest numpy opencv-python Pillow PyYAML

- name: Run Python tests
  run: python -m pytest -q
```

**不再安装 ultralytics/torch**。原因见下一节。

---

## 5. 本次 CI 修复：torch DLL 初始化失败

### 5.1 现象

`Label Once CI/CD / Python tests (push)` 持续失败，摘要：

```text
2 failed, 86 passed, 1 skipped
FAILED tests/test_training_pipeline.py::test_training_parameters_reach_model_train
FAILED tests/test_training_pipeline.py::test_resume_uses_the_checkpoint_and_keeps_the_original_dataset
OSError: [WinError 1114] A dynamic link library (DLL) initialization routine failed.
Error loading "...\site-packages\torch\lib\c10.dll" or one of its dependencies.
```

失败发生在 `import ultralytics` 时，由 ultralytics 间接导入 torch，torch 在 Windows runner 上加载 `c10.dll` 失败。

### 5.2 根因

- 测试本身不需要真实模型：它们用 `FakeYOLO` 替身记录 `train()` 参数；
- 但测试使用了 `import ultralytics` + `monkeypatch.setattr`，强制加载真实包；
- CI 安装 `ultralytics==8.4.161` 会拉取 torch（当时解析到 2.14.1），其 `c10.dll` 在当前 Windows 环境初始化失败；
- 因此失败与业务逻辑无关，而是“测试不必要地依赖重型 ML 运行时”。

### 5.3 修复

1. `tests/test_training_pipeline.py` 改为通过 `sys.modules` 注入假模块：

```python
def install_fake_ultralytics(monkeypatch):
    monkeypatch.setitem(sys.modules, 'ultralytics', SimpleNamespace(YOLO=FakeYOLO))
    FakeYOLO.captured = None
```

这样 `Worker.train()` 里的 `from ultralytics import YOLO` 会拿到替身，不会触发 torch 导入。

2. CI 安装步骤移除 `ultralytics==8.4.161`，只安装测试真正需要的轻量依赖。

3. 保留 `Backend.spec` 中的 System32 CRT 强制收集逻辑，解决**成品后端**在用户机器上同样可能遇到的 torch DLL 问题。

### 5.4 验证

在 Python 3.10 环境、**卸载 ultralytics/torch 后**执行：

```text
88 passed, 1 skipped
```

CI 的 Python 测试作业不再依赖 GPU、模型权重或 torch，运行时间也显著缩短。

### 5.5 注意

- 本地开发若需要真实训练/推理，仍按 `scripts/install.ps1` 安装完整依赖；
- 不要为了“让测试导入真实库”而重新把 ultralytics 加回 CI；
- 若未来测试确实需要真实模型，应单独建一个带缓存的 GPU/ML 作业，而不是拖慢主测试作业。

---

## 6. 发布产物检查清单

- [ ] `LabelOnce.exe` 能启动，`backend/backend.exe` 存在；
- [ ] `models/`、`sam/` 含所需权重；
- [ ] `LabelOnce.exe` 目录包含全部运行库（self-contained）；
- [ ] `docs/` 随包分发；
- [ ] 版本号/标签与 `requirements.lock.txt` 一致；
- [ ] 在干净 Windows 机器上做一次启动 + 打开项目 + 保存标注的冒烟测试；
- [ ] TensorRT engine 在目标机器重新导出（如使用）。

---

## 7. 相关文档

- [快速开始](./01-getting-started.md)
- [测试与验收](./12-testing.md)
- [WPF 成品验收](./WPF_ACCEPTANCE.md)
- [故障排查](./13-troubleshooting.md)
