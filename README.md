# FlyEnvDotnet

FlyEnv 的 .NET / C# 重写实现：一套本地开发环境的**模块生命周期管理 + 站点管理 + 桌面界面**，
覆盖 nginx / PHP / MySQL / phpMyAdmin 等模块的安装、启停、版本切换、运行态对账与站点配置。

设计参考上游 [xpf0000/FlyEnv](https://github.com/xpf0000/FlyEnv)，本项目为独立 C# 实现；
本地用于比对的源码副本放在 `demo/`（已忽略，不进版本库）。

## 界面预览

以下截图由 [tools/FlyEnv.Ui.Shots](tools/FlyEnv.Ui.Shots) 无头 Skia 渲染生成，与 CI 逐像素比对的视觉基线同源（`--check` 全绿）：

| 主界面（启动分组） | 模块管理（nginx 五页签） |
| :---: | :---: |
| <img src="docs/screenshots/main-window.png" width="440"> | <img src="docs/screenshots/main-window-module.png" width="440"> |

| 运行中的服务 | 服务总览（分类卡片） |
| :---: | :---: |
| <img src="docs/screenshots/main-window-running.png" width="440"> | <img src="docs/screenshots/service-overview.png" width="440"> |

| 站点管理（编辑/预览） | phpMyAdmin 集成页签 |
| :---: | :---: |
| <img src="docs/screenshots/module-sites.png" width="440"> | <img src="docs/screenshots/main-window-mysql-pma.png" width="440"> |

| 设置（路径/语言/主题） | 自定义模块管理 |
| :---: | :---: |
| <img src="docs/screenshots/main-window-settings.png" width="440"> | <img src="docs/screenshots/main-window-customer-manager.png" width="440"> |

| AI 助手（Ollama 对话） | 定时任务 |
| :---: | :---: |
| <img src="docs/screenshots/ai-chat.png" width="440"> | <img src="docs/screenshots/cron.png" width="440"> |

| 执行终端（回放输出） | 深色主题 |
| :---: | :---: |
| <img src="docs/screenshots/terminal-window.png" width="440"> | <img src="docs/screenshots/main-window.dark.png" width="440"> |

## 环境要求

- **.NET 10 SDK**（`net10.0`，`LangVersion=preview`；见 `Directory.Build.props`）
- Windows 为主要验证平台；Linux 构建/测试为 CI 探索性腿（`continue-on-error`）
- CLI 与桌面端均可运行；服务进程必须在**纯 ASCII 路径**下安装（nginx for Windows 对中文路径会解析失败）

## 快速开始

```bash
dotnet restore FlyEnv.slnx
dotnet build FlyEnv.slnx
dotnet test FlyEnv.slnx
```

运行桌面端与 CLI：

```bash
dotnet run --project src/FlyEnv.Hosts.Desktop
dotnet run --project src/FlyEnv.Cli -- --help
dotnet run --project src/FlyEnv.Cli -- --runpath <运行目录> pkg list
dotnet run --project src/FlyEnv.Cli -- --runpath <运行目录> service start nginx 1.28.3
```

`--runpath` 指定运行目录（模块包、日志、下载、PID 文件、站点配置都在这里）。
**路径必须是纯 ASCII**——这是 nginx Windows 版的实际限制，程序会提前拦截并给出提示。

## 工程结构

| 目录 | 职责 |
| :--- | :--- |
| `src/FlyEnv.Core` | 领域契约、值对象、错误模型（不依赖上层） |
| `src/FlyEnv.Application` | 生命周期编排、站点协调、监控/看门狗、包管理、定时任务 |
| `src/FlyEnv.Infrastructure` | 下载/解压、命令执行、平台探测、配置渲染、持久化 |
| `src/FlyEnv.Modules` | 各模块的 `PlatformProfile.json` 与环境贡献表 |
| `src/FlyEnv.Hosts.*` | 桌面 / CLI / Server / ModuleHost / Helper 入口 |
| `src/FlyEnv.Ui` | Avalonia 视图与 ViewModel（无 Avalonia 依赖的 VM 可单测） |
| `src/FlyEnv.SourceGenerators` | 编译期红线检查与元数据生成 |
| `tests/` | 5 个测试工程 + 1 个回声子进程夹具 |
| `tools/FlyEnv.Ui.Shots` | 无头截图门禁与端到端流程验证工具 |
| `docs/` | 架构设计、开发文档、编程规范、阶段拆分与审计报告 |

依赖方向：`Core → Application → Infrastructure → Hosts.*`，UI 只依赖应用层的契约与 VM。

## 质量门禁

- **编译期**：`TreatWarningsAsErrors`、`AnalysisLevel=latest`、`EnforceCodeStyleInBuild`；
  自定义 Roslyn 分析器拦截 `.Result/.Wait`、P/Invoke 误用等红线（`FLY1001` / `FLY-RED-1..4`）。
- **行为契约**：xUnit + FluentAssertions，核心/应用/基础设施/契约/UI 五个测试工程。
  少数 `EnvironmentZeroPollution` 契约测试依赖 `reg.exe` 读取注册表，在禁用该程序的沙箱里会失败（环境限制）。
- **视觉基线**：37 张无头 Skia 截图，逐像素比对：

  ```bash
  dotnet run --project tools/FlyEnv.Ui.Shots -- out/screenshots --check
  ```

- **CI**：`.github/workflows/ci.yml`（Windows 阻塞 + Linux 探索）；
  `.github/workflows/nonfunctional.yml`（非功能审计：性能/线程调度/安全/效率/并发/GC/本地多实例并发，
  输出量化指标见 [`docs/非功能审计.md`](docs/非功能审计.md)）；
  `.github/workflows/release.yml`（tag 触发：Windows / Linux / macOS 发布包 + GitHub Release）。

## 端到端验证工具

两个模式都在**同一进程**里串起安装 / 启停 / 建站 / 断言，因为服务是子进程，工具退出后整棵树会被回收。
两者都只调用界面按钮所绑定的命令（或同一协调器入口），产出 Markdown 报告到 `out/`（已忽略）。

```bash
# UI 全流程：nginx → php → mysql → phpMyAdmin，再加静态 / PHP / 伪静态 / 反代 / HTTPS 五种站点形态
dotnet run --project tools/FlyEnv.Ui.Shots -- out/screenshots --flow

# 其他线路：真崩溃 → 看门狗自愈、运行态对账、php.ini/扩展/shim、mysql.exe 建库写读、nginx 版本切换
dotnet run --project tools/FlyEnv.Ui.Shots -- out/screenshots --lines
```

工具默认使用系统盘根下的 `flyenv-ui-shots` 作为运行根目录（纯 ASCII），避免中文路径导致 nginx 启动失败。

## 许可证

[MIT](LICENSE)。本项目是参考上游 FlyEnv 设计后的独立 C# 实现；上游许可证情况不明，
本仓库的授权范围仅以这里的 MIT 声明为准。

## 文档入口

- 架构总览：`docs/FlyEnv-DotNet-架构设计方案.md`
- 开发文档：`docs/FlyEnvDotnet-开发文档.md`
- 编码约定：`docs/FlyEnvDotnet-编程规范.md`
- 阶段与进度：`docs/FlyEnvDotnet-开发阶段拆分.md`、`docs/FlyEnvDotnet-对比审计-完成进度.md`
