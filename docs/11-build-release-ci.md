# 构建、打包与 CI

本文说明如何构建 Qt 版/后端/WPF 成品、PyInstaller 配置要点，以及 GitHub Actions 流水线的结构与本次 CI 修复。

---

## 1. 构建脚本一览

| 脚本 | 作用 |
| --- | --- |
| `scripts/install.ps1` | 安装 Python/Conda 环境、依赖、.NET SDK、模型权重 |
| `scripts/setup.ps1` | 安装的实际实现 |
| `scripts/build.ps1` | 打包后端 + 发布 WPF 到 `dist/TrainStudio-WPF` |
| `scripts/start.ps1` | 编译并启动 WPF（可传项目路径） |
| `scripts/test.ps1` | Python 测试 + Core 几何测试 |
| `scripts/prepare_models.ps1` | 把权重复制到 `runtime/weights`（默认取已安装的 AI 组件目录，其次 `dist/ai-components/ai-weights.zip`） |
| `scripts/lock_environment.py` | 重新生成 `requirements.lock.txt` |

---

## 2. WPF 成品构建

```powershell
./scripts/build.ps1
```

默认流程构建轻量离线标注版：

1. 用 packaging/pyinstaller/Backend.spec 以 lightweight 配置构建 Python 后端，排除 Torch、Ultralytics、TensorRT、OpenVINO、ONNX Runtime 和 CUDA；
2. self-contained 发布 WPF 到隔离暂存目录；
3. 把 build/backend/* 复制到成品 backend/，不复制本机权重；
4. 生成文件清单并统计最终目录字节数，默认不得超过十进制 5,000,000,000 字节；
5. 全部成功后才切换成品目录，构建日志保存在 build/logs/。

如通过双击启动构建，请使用 scripts/build.cmd；成功和失败后均等待按键，并保留原始退出码。直接运行 build.ps1 时默认等待 Enter；自动化使用 -NoPause。build.ps1 保存为 UTF-8 BOM，兼容 Windows PowerShell 5.1；不要移除 BOM。日志位于 build/logs/。
产物入口：`dist/TrainStudio-WPF/LabelOnce.exe`。

可用 -SkipBackend 跳过后端打包（要求已有后端的 profile 与当前配置一致）。-IncludeAiRuntime -Version vX.Y.Z 构建独立 AI 后端到 build/backend-ai，并在 dist/ai-components 生成可选 Release 资产，不进入轻量主包。资产包括运行时分片 ZIP、可选权重 ZIP、SHA-256 清单与 ai-runtime-manifest.json；上传到同标签 GitHub Release 后供桌面端下载。

> 分发时复制整个 dist/TrainStudio-WPF/，保留 backend/ 与运行库；不要只复制 EXE。轻量主包支持离线手工标注；SAM、训练与评测可在设置页按需安装 AI 运行时与权重。

### 2.1 AI 下载源：方案 C（已确认）

主安装包/下载包限制为十进制 5 GB；CUDA 运行时与模型权重按需下载。YOLO11n 和 SAM2.1 Tiny 使用逐文件来源与固定 SHA-256：国内默认 ModelScope，失败时分别回退到 Ultralytics GitHub Release 与 Meta 官方文件。用户选择 GitHub 时直接走对应上游文件。镜像传输不作为信任依据，文件必须匹配清单中的大小和 SHA-256。

模型来源与哈希清单如下：

| 安装路径 | 国内优先源 | 官方回退源 | 大小 / SHA-256 |
| --- | --- | --- | --- |
| `runtime/weights/sam/sam2.1_t.pt` | [ModelScope KyanChen/sam2.1-hiera-tiny](https://www.modelscope.cn/models/KyanChen/sam2.1-hiera-tiny) | [Meta SAM 2.1 Tiny](https://dl.fbaipublicfiles.com/segment_anything_2/092824/sam2.1_hiera_tiny.pt) | 156,008,466 B / `7402E0D864FA82708A20FBD15BC84245C2F26DFF0EB43A4B5B93452DEB34BE69` |
| `runtime/weights/models/yolo11n.pt` | [ModelScope yolo_master/YOLO11](https://www.modelscope.cn/models/yolo_master/YOLO11) | [Ultralytics YOLO11n v8.3.0](https://github.com/ultralytics/assets/releases/download/v8.3.0/yolo11n.pt) | 5,613,764 B / `0EBBC80D4A7680D14987A577CD21342B65ECFD94632BD9A8DA63AE6417644EE1` |

SAM2.1 Tiny 的 ModelScope 文件 SHA-256 与 Meta 官方文件相同；YOLO11n 的 ModelScope 文件与 Ultralytics 官方 v8.3.0 文件相同。SAM2.1 权重按 `sam2.1_t.pt` 命名安装，使 Ultralytics 选择 SAM2.1 配置。模型许可分别遵循 [SAM 2 Apache-2.0](https://github.com/facebookresearch/sam2/blob/main/LICENSE) 与 [Ultralytics AGPL-3.0](https://github.com/ultralytics/ultralytics/blob/main/LICENSE)。

自定义 CUDA 推理/训练运行时不是公开模型权重，没有可替代它的第三方上游包。运行时清单默认先从 ModelScope 的 ZG0704666/label-once-ai-runtime 主分支读取，请求失败、超时或清单无效时回退 GitHub Latest Release。用户显式选择 GitHub 时，运行时资产按 GitHub、ModelScope 顺序尝试；默认选择 ModelScope 时按 ModelScope、GitHub 顺序尝试。只有清单配置了 ModelScope 仓库和路径才会尝试镜像，镜像缺失、不可用或大小/SHA-256 校验失败时切换来源。清单限制为 1 MiB，每个来源请求最多等待 15 秒。仅在清单里生成 modelScopePath 不代表镜像资产已发布。

CUDA 运行时镜像仓库为 `ZG0704666/label-once-ai-runtime`。v1.0.1 的两个运行时分片和可选权重包已上传到 `releases/v1.0.1/`，字节级大小和 SHA-256 远端校验通过；之后发现该版冻结后端启动时缺少 Torch Python 源码，因此 **v1.0.1 不能作为可用 AI 运行时发布**。修复版应使用新版本目录，禁止覆盖已存在的 `releases/v1.0.1/`。仓库包含项目 `LICENSE` 和说明各组件许可的 README；由于文件是多许可组合，仓库元数据不声明一个覆盖全部文件的单一许可证。

传输校验通过不代表运行时已通过启动验收。旧完整运行时发现 Torch 启动时缺少 Python 源码的问题；最新 `packaging/pyinstaller/Backend.spec` 已保留这些源码。必须重新构建并以新版本（例如 v1.0.2）发布，不能只更新桌面端或覆盖 v1.0.1。先验收新后端，再打包、上传版本目录、远端逐文件校验，最后更新 ModelScope 根目录清单。GitHub Tag/Release 尚未发布时回退源可能返回 404，这不影响从已验证的 ModelScope 资产安装，也不阻塞源码 PR。

镜像上传完成不等于桌面端已能下载：最新桌面端会从 ModelScope 获取根目录清单，但运行时镜像只有在清单声明对应仓库与路径、且文件已上传时才会命中；GitHub Release 清单作为请求失败时的回退。v1.0.2 修复版资产尚未上传，上传前 ModelScope 根目录清单应继续保留可用版本；GitHub Tag/Release 未创建时 GitHub 回退返回 404 是预期现象。发布版本与镜像资产版本应保持一致。scripts/build.ps1 -IncludeAiRuntime -Version vX.Y.Z 默认把新运行时镜像路径指向该仓库；也可以用 -ModelScopeRepo 或 LABELONCE_MODELSCOPE_REPO 覆盖。发布前应再次运行远端校验。

离线安装仍接受 `ai-runtime-manifest.json`、运行时 ZIP 分片和可选权重 ZIP。离线包中的文件在解压前校验 SHA-256；更新线上下载清单时，同一版本资产不可覆盖，模型文件内容变化时须更新固定校验值。

下载器最多并发两个发布分片，每个源最多尝试三次，遇到 401/403/404 不重复等待；60 秒无数据触发重试。桌面端请求会发送 `LabelOnce/1.0` User-Agent，避免 ModelScope CDN 将无标识的 .NET 请求按 UA 访问策略拒绝。支持 HTTP Range 续传，服务器忽略 Range 时安全从头下载。以版本和 SHA-256 标识缓存，失败/取消后保留有效文件；重新安装时校验后复用。源站切换仍按相同清单校验，安装成功后才删除所用缓存。用户可在设置中指定 AI 组件目录；空间预检按目标磁盘、缓存缺口、暂存包与解压空间估算。原 AI 运行时在新后端自检成功前保持可用。

下载进度占总流程的 75%，校验占 5%，解压占 14%，自检和启用占 6%；显示来源、总字节数、速度及预计剩余时间。速度受网络影响，不能承诺固定提速倍数。

桌面端会以轻量项目摘要打开项目，再通过 JSONL v1 的 `images.list` 分页读取素材状态；不传 `include_images=false` 的旧客户端仍可使用原有完整快照响应。

---

## 3. PyInstaller 配置

### 3.1 packaging/pyinstaller/Backend.spec（轻量与完整 AI 两种配置）

Both profiles share the same headless entry point. The default lightweight profile packages the JSONL bridge, image/video utilities and offline annotation dependencies. It excludes Torch, Ultralytics, TensorRT, OpenVINO, ONNX Runtime and CUDA, and writes build-profile.txt as lightweight.

The full core profile collects Ultralytics submodules, Torch and packaging/pyinstaller/runtime_hooks/rth_torch.py for SAM2, YOLO inference/training/evaluation and TorchScript export. Torch Python sources are retained in the frozen full profile because recent Torch distributed configuration performs an `inspect.getsource` call during startup; without those sources the AI backend exits before the JSONL bridge can answer `hello`. TensorRT, OpenVINO and ONNX exporters are excluded from the first-run runtime to keep the optional CUDA download under 5 GB. The profile writes build-profile.txt as full. The build script sends it to build/backend-ai; scripts/package_ai_components.py creates the core runtime and optional model-weight archives, SHA-256 manifest and release parts. Runtime archives are split into assets below 1.9 GB for GitHub Release upload.

Both profiles force the modern System32 VS2022 CRT into the bundle. This prevents the stale Conda CRT copies from causing torch c10.dll initialization failures. console=True preserves stdin/stdout protocol pipes while the WPF process starts the backend hidden.

### 3.2 `packaging/pyinstaller/runtime_hooks/rth_torch.py`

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
| `python-lint` | `windows-latest` | 总是 | 锁文件同步、`ruff check .`、`mypy src/python/studio` |
| `dotnet-build` | `windows-latest` | 总是 | `dotnet restore/build src/desktop/LabelOnce.sln -c Release` |
| `dotnet-test` | `windows-latest` | 总是 | `dotnet test src/desktop/LabelOnce.Core.Tests/LabelOnce.Core.Tests.csproj -c Release` |
| `package-windows` | `windows-latest` | tag 或手动 | 发布 self-contained WPF 并上传 artifact（**仅 WPF 构建冒烟**；可分发的完整成品由 `scripts/build.ps1` 在具备 labelonce 环境的机器上产出） |

`package-windows` 依赖前四个作业；PR 只跑测试与构建，不打正式包。

Tag 流程的 `release-publish` 只创建 **Draft Release**；其中 `LabelOnce-wpf-win-x64.zip` 仍是 WPF 冒烟产物，不能作为完整桌面软件分发。发布者需移除该冒烟附件，上传本地验收通过的轻量主包（整个 `dist/TrainStudio-WPF/` 的 ZIP，含 `backend/backend.exe`），以及匹配版本的 AI 清单、分片和校验文件，确认后再手动发布。AI 运行时单独按需下载，不并入主包。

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
FAILED src/python/tests/test_training_pipeline.py::test_training_parameters_reach_model_train
FAILED src/python/tests/test_training_pipeline.py::test_resume_uses_the_checkpoint_and_keeps_the_original_dataset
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

1. `src/python/tests/test_training_pipeline.py` 改为通过 `sys.modules` 注入假模块：

```python
def install_fake_ultralytics(monkeypatch):
    monkeypatch.setitem(sys.modules, 'ultralytics', SimpleNamespace(YOLO=FakeYOLO))
    FakeYOLO.captured = None
```

这样 `Worker.train()` 里的 `from ultralytics import YOLO` 会拿到替身，不会触发 torch 导入。

2. CI 安装步骤移除 `ultralytics==8.4.161`，只安装测试真正需要的轻量依赖。

3. 保留 `packaging/pyinstaller/Backend.spec` 中的 System32 CRT 强制收集逻辑，解决**成品后端**在用户机器上同样可能遇到的 torch DLL 问题。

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
- [ ] 主包不含 AI 运行时或权重；可选组件的下载、哈希校验和启用通过验收；
- [ ] `LabelOnce.exe` 目录包含全部运行库（self-contained）；
- [ ] `docs/` 随包分发；
- [ ] 桌面发布版本、AI 清单版本、镜像目录与 GitHub Tag/Release 一致；依赖与 `requirements.lock.txt` 一致；
- [ ] Tag 自动创建的 Draft Release 已替换为包含后端的完整轻量主包；
- [ ] 在干净 Windows 机器上做一次启动 + 打开项目 + 保存标注的冒烟测试；
- [ ] TensorRT engine 在目标机器重新导出（如使用）。

---

## 7. 相关文档

- [快速开始](./01-getting-started.md)
- [测试与验收](./12-testing.md)
- [WPF 成品验收](./WPF_ACCEPTANCE.md)
- [故障排查](./13-troubleshooting.md)
