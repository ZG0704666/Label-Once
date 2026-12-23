# 代码地图（DeepWiki 对齐）

本页把 [DeepWiki 的仓库导读](https://deepwiki.com/ZG0704666/Label-Once) 按主题映射到当前仓库的源码、脚本和本地文档。DeepWiki 是理解代码结构的入口，**行为以当前源码为准**；路径已按本仓库的 `src/` 布局更新。

---

## 1. 总览与入口

| DeepWiki 主题 | 主要代码 | 本地文档 |
| --- | --- | --- |
| Overview | `README.md`、`docs/README.md` | [文档中心](./README.md) |
| Getting Started & Environment Setup | `scripts/setup.ps1`、`scripts/prepare_models.ps1`、`requirements*.txt` | [快速开始](./01-getting-started.md) |
| Entrypoints and Process Topology | `src/python/backend/backend_launch.py`、`src/python/studio/bridge.py`、`src/python/studio/processes.py`、`src/python/studio/worker.py` | [架构总览](./02-architecture.md) |
| Contributing and Project Governance | `docs/contributing.md`、`AGENTS.md`、`.github/workflows/ci.yml` | [参与贡献](./contributing.md) |

`backend_launch.py` 是唯一的冻结入口，支持：

- `--bridge`：启动 JSONL 桥接服务；
- `--worker <task.json>`：执行单个后台任务；
- `-m <module>` / `<script.py>`：兼容 DDP 与脚本执行；
- 无参数：默认启动桥接服务。

---

## 2. Python Studio 后端

| DeepWiki 主题 | 主要代码 | 本地文档 |
| --- | --- | --- |
| Domain Model & Project Storage | `src/python/studio/domain.py`、`dataset.py`、`review.py` | [项目目录与数据格式](./03-project-layout-and-formats.md) |
| Service Layer and JSONL Bridge | `src/python/studio/service.py`、`bridge.py` | [桥接协议](./09-bridge-protocol.md) |
| Task Execution & Worker Processes | `src/python/studio/processes.py`、`worker.py` | [架构总览](./02-architecture.md) |
| Segmentation and Interactive SAM | `src/python/studio/segmentation.py`、`interactive_sam.py` | [图像标注与复核](./04-annotation-workflow.md) |
| Video Tracking and Frame Sampling | `src/python/studio/tracking.py`、`tracking_backfill.py`、`video_sampling.py` | [视频工作流](./05-video-workflow.md) |
| Datasets, Review and Merge | `src/python/studio/dataset.py`、`review.py`、`merge.py` | [数据集工作流](./06-dataset-workflow.md)、[多数据集整合](./DATASET_MERGE.md) |
| Training, Evaluation, Export and Release Gate | `src/python/studio/worker.py`、`service.py`、`scripts/checks/check_release_gate.py` | [训练、评估与导出](./07-training-evaluation-export.md)、[发布门禁](./08-release-gate.md) |

### 进程与任务目录

- 桥接进程只做 RPC 分发与轻量业务操作，不导入 torch/ultralytics；
- `ProcessManager` 为每个任务启动独立 worker，任务目录包含 `task.json`、`events.jsonl`、`process.log`、`cancel`、`control.json` 和结果文件；
- worker 通过 `events.jsonl` 与 stdout 上报进度，监督线程增量读取并转发给桌面端。

---

## 3. WPF 桌面端

| DeepWiki 主题 | 主要代码 | 本地文档 |
| --- | --- | --- |
| LabelOnce.Core: Viewport and Annotation Model | `src/desktop/LabelOnce.Core/Viewport.cs`、`Annotation.cs` | [WPF 桌面端](./10-desktop-client.md) |
| WPF UI: Windows, Controls and ViewModels | `src/desktop/LabelOnce.Desktop/` | [WPF 桌面端](./10-desktop-client.md) |
| BridgeClient: Talking to the Python Backend | `src/desktop/LabelOnce.Desktop/Services/BridgeClient.cs` | [桥接协议](./09-bridge-protocol.md)、[WPF 桌面端](./10-desktop-client.md) |
| Desktop Project Configuration & Packaging | `src/desktop/*.csproj`、`global.json`、`packaging/` | [构建、打包与 CI](./11-build-release-ci.md) |

`BridgeClient` 的源码模式会向上查找 `src/python/backend/backend_launch.py`，并把工作目录设为 `src/python`；成品模式优先使用发布目录的 `backend/backend.exe`。

---

## 4. 构建、打包与发布

| DeepWiki 主题 | 主要文件 | 本地文档 |
| --- | --- | --- |
| PyInstaller Spec and Runtime Hooks | `packaging/pyinstaller/Backend.spec`、`runtime_hooks/rth_torch.py` | [构建、打包与 CI](./11-build-release-ci.md) |
| Build Scripts and Manifests | `scripts/build.ps1`、`scripts/package_ai_components.py` | [构建、打包与 CI](./11-build-release-ci.md) |
| CI/CD Pipeline | `.github/workflows/ci.yml` | [构建、打包与 CI](./11-build-release-ci.md) |

构建输出约定：

- 中间产物：`build/backend/`、`build/backend-ai/`、`build/wpf-stage/`；
- 最终交付：`dist/TrainStudio-WPF/`、`dist/ai-components/`；
- 本地权重：`runtime/weights/models/`、`runtime/weights/sam/`（忽略提交）。

---

## 5. 测试与验收

| DeepWiki 主题 | 主要文件 | 本地文档 |
| --- | --- | --- |
| Python Test Suite | `src/python/tests/` | [测试与验收](./12-testing.md) |
| .NET Tests and WPF Harness | `src/desktop/LabelOnce.Core.Tests/`、`src/desktop/LabelOnce.Desktop.Tests/`、`LayoutChecks` | [测试与验收](./12-testing.md) |
| Acceptance and Check Scripts | `scripts/checks/`、`scripts/acceptance/` | [测试与验收](./12-testing.md)、[WPF 成品验收](./WPF_ACCEPTANCE.md) |
| Glossary | `docs/14-glossary.md` | [术语表](./14-glossary.md) |

---

## 6. 维护建议

1. 新增模块时，先更新本页的“主题 → 代码 → 文档”映射；
2. 修改协议、任务类型或目录约定时，同步更新 [桥接协议](./09-bridge-protocol.md) 和 [架构总览](./02-architecture.md)；
3. DeepWiki 的页面标题可作为导航参考，但命令、路径和行为必须以当前源码与测试为准。
