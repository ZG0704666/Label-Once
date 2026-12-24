# 快速开始

本文覆盖 Label Once 的环境要求、依赖安装、模型权重准备，以及源码/成品两种启动方式。更完整的架构说明见 [架构总览](./02-architecture.md)。

---

## 1. 环境要求

| 组件 | 要求 | 说明 |
| --- | --- | --- |
| 操作系统 | Windows 10 / 11 x64 | 桌面端为 WPF，后端脚本使用 PowerShell |
| Python | 3.10 x64 | `pyproject.toml` 限定 `>=3.10,<3.11` |
| .NET SDK | 10.0.x | `global.json` 锁定 10.0.403，`rollForward: latestFeature` |
| GPU | 可选 | NVIDIA GPU + 对应驱动；CPU 可完成标注、抽帧和部分推理 |
| 磁盘 | 建议充足 | 模型权重、视频帧、数据集版本会占用较大空间 |

> 生产依赖以 `requirements.lock.txt` 为准；`requirements.txt` 是高层依赖清单，不含完整传递依赖。

---

## 2. 安装（推荐脚本）

仓库提供了一套从零准备环境的 PowerShell 脚本：

```powershell
# 仓库根目录
./scripts/install.ps1
```

`scripts/install.ps1` 会转调 `scripts/setup.ps1`，主要步骤：

1. 通过 Conda 创建名为 `labelonce` 的 Python 3.10 环境；
2. 从 PyTorch cu128 源安装 `torch==2.11.0`、`torchvision==0.26.0`；
3. 安装 `requirements.lock.txt` 中的锁定依赖（PyPI + NVIDIA/PyTorch 额外索引）；
4. 执行 `pip check` 验证依赖一致性；
5. 在 `.tools/dotnet` 安装项目专用 .NET SDK，不修改系统 `PATH`；
6. 调用 `scripts/prepare_models.ps1` 把权重复制到 `runtime/weights`（找不到来源时只警告，不影响安装；成品用户由“AI 组件”在线下载）。

如果已经有可用的 Python 3.10 环境，也可以手动安装：

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
python -m pip install torch==2.11.0 torchvision==0.26.0 --index-url https://download.pytorch.org/whl/cu128
python -m pip install -r requirements.lock.txt
python -m pip check
```

### 只跑 Python 测试的最小依赖

测试通过 `sys.modules` 注入假的 `ultralytics` 模块，因此**不需要安装 torch/ultralytics**：

```powershell
python -m pip install pytest numpy opencv-python Pillow PyYAML
python -m pytest -q
```

这也是 CI 使用的依赖集合，详见 [构建、打包与 CI](./11-build-release-ci.md) 和 [测试与验收](./12-testing.md)。

---

## 3. 模型权重

权重不进入 Git。**成品用户不需要本节**：桌面端“设置 → AI 组件”会把运行时和 SAM/YOLO 权重从 ModelScope（GitHub 回退）下载到 `%LOCALAPPDATA%\LabelOnce\components\<版本>\`。

本节只针对**源码模式**：后端未打包时从 `runtime/weights/{models,sam}/*.pt` 读取权重（`src/python/studio/config.py`），桌面端的模型下拉框和 `scripts/checks/*`、`scripts/acceptance/*` 也都依赖这些路径。`runtime/` 仅保留 `README.md`，权重由 `.gitignore` 忽略。

```powershell
# 默认顺序：已安装的 AI 组件目录 -> dist/ai-components/ai-weights.zip
./scripts/prepare_models.ps1

# 显式指定来源（目录需含 models\ 与 sam\，也可以直接给 ai-weights.zip）
./scripts/prepare_models.ps1 -ModelSource "$env:LOCALAPPDATA\LabelOnce\components\v1.0.1"
./scripts/prepare_models.ps1 -ModelSource "D:\LabelOnce\dist\ai-components\ai-weights.zip"
```

脚本把来源下的 `models/*.pt` 和 `sam/*.pt` 复制到 `runtime/weights/` 对应子目录。注意轻量主包 `dist/TrainStudio-WPF` 不含权重，不能作为来源。常见权重：

- YOLO 检测/分割权重：`yolo11n.pt`、自定义训练产物；
- SAM/SAM2 权重：用于交互式分割或视频跟踪；
- 训练产生的 `best.pt` 会复制到项目的 `Model/<run>.pt`，不会写入仓库根目录。

> TensorRT `.engine` 与 GPU、驱动和 TensorRT 运行时强绑定；跨机器分发时优先携带 `.pt` 或 ONNX，在目标机器重新导出。

---

## 4. 启动方式

### 4.1 源码启动后端桥接

桌面端会自动拉起后端；如需手动调试后端：

```powershell
cd src/python
python -m studio.bridge
```

运行时入口在 `src/python/backend/backend_launch.py`，详见 [架构总览](./02-architecture.md)。

### 4.2 源码启动 WPF 桌面端（当前主界面）

```powershell
# 编译并启动；可选传入项目目录
./scripts/start.ps1
./scripts/start.ps1 -Project "D:\data\我的项目"
```

脚本会执行 `dotnet build src/desktop/LabelOnce.sln -c Release`，然后启动：

```text
src/desktop/LabelOnce.Desktop/bin/Release/net10.0-windows/win-x64/LabelOnce.exe
```

WPF 启动时会通过 `BridgeClient` 拉起 Python 后端：

- 优先使用 `LABELONCE_BACKEND` 指向的 `backend.exe`；
- 否则使用发布目录下的 `backend/backend.exe --bridge`；
- 开发环境下回退到 `python -m studio.bridge`，Python 解释器可用 `LABELONCE_PYTHON` 指定。

### 4.3 运行已构建的成品

```text
dist/TrainStudio-WPF/LabelOnce.exe
```

分发时必须复制**整个目录**，保留 backend/ 和全部运行库；轻量主包不含 AI 运行时或权重。构建方法见 [构建、打包与 CI](./11-build-release-ci.md)。

### 4.4 首次安装 AI 组件

手工标注、素材管理和视频抽帧可直接离线使用。要使用 SAM、视频追踪或模型训练/评测，进入“设置 → AI 组件”：

1. 默认来源为 ModelScope：运行时清单从魔搭获取，失败或超时时回退 GitHub；清单中配置的运行时镜像资产也优先从魔搭下载，失败或校验不通过时回退 GitHub。选择 GitHub 会让运行时优先从 GitHub 获取，再回退已配置的魔搭镜像。SAM2.1 Tiny 与 YOLO11n 权重失败时回退对应官方源。初次安装前可选择 AI 组件存储目录，再点击“保存设置”。
2. 组件装到“设置 → 组件存储位置”，默认 `%LOCALAPPDATA%\LabelOnce\components\<版本>\`，内含 `backend/`、`models/`、`sam/`；同目录下的 `active.json` 记录当前启用的版本，`.downloads/` 是下载缓存。桌面端安装完成后直接从该版本目录拉起 `backend.exe`。
3. 点击“下载并安装 AI”即可安装运行时与 SAM/YOLO 权重；离线导入仍可单独选择是否包含权重。
4. 下载期间查看总进度、字节数、速度和预计剩余时间；模型文件分别验证 SHA-256，取消或网络中断后再次下载会续传或复用已校验的数据。
5. 运行时资产按清单中的大小和 SHA-256 校验，解压和后端自检成功后才启用；失败不会替换原 AI 运行时。清单限制为 1 MiB，每个来源请求最多等待 15 秒。

离线安装：把 ai-runtime-manifest.json、清单中列出的所有运行时分片及所选权重 ZIP 放在同一文件夹，点击“导入离线组件”选择清单，并可取消勾选“同时下载 SAM / YOLO 模型权重”只装运行时。

不装权重、或想换自己的权重时，不需要往 `runtime/` 里放文件：在训练页“浏览权重”或标注页“选择 SAM2 权重”直接选本地 `.pt`/`.onnx`/`.engine` 即可。这类选择只把路径登记到当前下拉框，**不会复制文件**；项目内 `Model/` 下的权重（例如训练产物）会自动出现在列表中。

---

## 5. 第一个项目

1. 启动桌面端，选择“打开或新建项目”，指定一个空目录或已有项目目录；
2. 在“管理类别”中建立类别名称（顺序即类别 ID，后续只建议追加）；
3. 导入图片或视频；
4. 在标注页绘框或使用 SAM 辅助分割；
5. 按 `F` 或点击“完成（F）”保存并完成当前图片，自动进入下一张待完成图；空页面即确认无目标（负样本），保存不等于复核；
6. 进入训练页创建数据集版本、配置参数并开始训练；
7. 训练完成后评估、跑发布门禁、导出模型。

完整流程见 [从标注到训练：端到端流程](./ANNOTATION_TO_TRAINING.md)。

---

## 6. 目录速览

```text
Label Once/
├── src/desktop/            # .NET 10 WPF 桌面端与几何/测试项目
├── src/python/             # Python 源码
│   ├── studio/             # Python 后端：领域模型、服务、任务、视觉流水线
│   ├── backend/            # 冻结后端 / worker 启动入口
│   └── tests/              # Python 测试
├── scripts/                # 安装、构建、模型准备、验收与门禁脚本
│   ├── checks/             # check_*.py 校验脚本（lock 同步、发布门禁、GPU 验证等）
│   └── acceptance/         # acceptance_*、manifest、probe 验收与打包清单脚本
├── docs/                   # 文档中心（本目录）
├── assets/                 # 品牌与演示资产
├── packaging/              # PyInstaller spec、runtime hook 与安装配置
├── runtime/                # 本地运行时资产（权重等，忽略提交）
├── build/                  # 中间产物、日志与验收证据（忽略提交）
└── dist/                   # 最终可交付产物（忽略提交）
```

---

## 7. 下一步

- 想了解界面操作与快捷键：[WPF 桌面端](./10-desktop-client.md)
- 想理解后端如何被调用：[桥接协议](./09-bridge-protocol.md)
- 启动失败或测试失败：[故障排查](./13-troubleshooting.md)
