# FlyEnv .NET 10 复刻版 — 架构设计方案

> 版本：v0.8（沙箱设计修订稿）
> 日期：2026-08-13
> 参考文档：[FlyEnv-架构分析报告.md](./FlyEnv-架构分析报告.md)
> 目标平台：Windows / Linux / macOS / Docker（后期扩展 Android）

---

## 修订说明

**v0.7 → v0.8（本次）**：补充正式扩展沙箱与执行隔离设计（§10.10），增加 S0–S3 等级、SandboxPolicy、平台能力报告、Broker、fail-closed、越权测试和 P0/P1 门禁。此前版本只有进程隔离、资源限制和权限声明，不足以称为沙箱。

**v0.6 → v0.7**：将“符合性审查”改为带前置验证条件的评审结论，修正平台/AOT表述、扩展权限模型、ModuleHost故障隔离、性能预算和实施门禁：
1. **可行性边界**：Avalonia、MCP SDK、Native AOT、Android 均改为“需 Spike 验证”的决策，不再把生态支持等同于项目可交付性。
2. **故障隔离**：ModuleHost 默认一扩展一进程；只有通过故障注入与资源基准的官方模块才允许合并进程，避免“统一宿主”扩大故障半径。
3. **安全模型**：Manifest 只是声明，不是授权；社区/本地脚本不能依靠进程内权限字段实现沙箱，必须显式信任或放入受限执行环境。
4. **性能验收**：预算增加硬件/平台基线、冷启动测量口径和 P0 Spike 门禁，未验证指标标记为目标而非承诺。
5. **实施节奏**：P0/P1 增加架构退出条件，先验证 IPC、AOT、UI、MCP 和进程治理，再批量迁移 86 个模块。

**v0.5 → v0.6**：对照「简单 / 稳定 / 高效 / 安全可控 / 动态拓展」五项目标做正式符合性审查（结论见 §二十九），落实优化：
1. **简单**：Worker 与 Extension Host 合并为统一 **ModuleHost**（一种宿主进程 × 四种引擎），进程类型 5→4；配置中心与环境中心合并为 **SnapshotCenter**（共用 LayeredSnapshot 基元）；微内核子系统归并为 3 组 8 个。
2. **稳定**：新增「降级链总表」（§11.7）——每个关键能力的故障都有预定义降级路径，入契约测试逐条演练；持久化损坏不阻塞启动。
3. **高效**：新增「性能预算」（§4.4）——启动/内存/IPC 延迟/版本切换/探活开销/包体积的全局量化验收标准，接入 CI 基准。
4. **安全可控**：新增「管控面」（§10.9）——策略锁定、权限撤销、扩展 Kill Switch、MCP 客户端授权管理、操作主体×操作矩阵。
5. **动态拓展**：Manifest 新增 `dependencies`（模块/扩展依赖与版本范围、握手时解析、卸载保护）（§9.2）。

**v0.4 → v0.5**：平台抽象与差异模型（§十八，PlatformProfile）；编译分发零冗余（§二十四，资产四分法 + 冗余审计）。
**v0.3 → v0.4**：虚拟环境变量系统（§八）；可观测性与服务自愈（§十三）。
**v0.2 → v0.3**：安全设计（§十）；异常与恢复（§十一）；并发模型与孤儿治理（§十二）。
**v0.1 → v0.2**：微内核（§五）；配置体系（§七）；扩展体系（§九）；热更新 L0–L4（§二十）；D3 决策反转；AOT 双轨制。

---

## 一、设计目标与原则

### 1.1 目标

使用 **.NET 10（LTS，支持至 2028-11）** 完整复刻 FlyEnv 的全部能力：

- 按需安装/管理 80+ 运行时与服务模块（多版本共存、按项目切换）
- 本地站点管理（域名、SSL、反向代理、Cloudflare Tunnel）
- 服务生命周期管理（启停、重启、状态追踪、日志/配置查看）
- AI 编码 CLI 管理与内置 MCP Server
- 工具箱（40+）、定时任务、端口/进程管理、终端
- 跨平台：Windows / Linux / macOS / Docker，后期扩展 Android

### 1.2 硬性约束

| 约束 | 说明 |
| :--- | :--- |
| **Native AOT 优先** | 核心面默认 `PublishAot=true`；扩展进程允许 JIT（§18 双轨制） |
| **微内核** | 核心代码占比 < 15%，API 冻结，季度级发布 |
| **可配置化** | 一切可变行为配置驱动，禁止硬编码进核心 |
| **动态拓展** | 模块/工具/MCP 工具/UI 页面可在不重编译核心的前提下新增 |
| **热更新** | 配置与资产零重启；扩展滚动替换；核心无损重启 |
| **安全默认** | 最小权限、默认拒绝、下载必校验、特权必代理、凭据不明文落盘（§10） |
| **异常可恢复** | 单点异常不拖垮宿主；崩溃后可对账恢复（§11） |
| **零孤儿** | 退出/崩溃后不留失控进程、线程、临时文件（托管服务属有意驻留除外）（§12） |
| **系统环境零污染** | 版本切换/服务运行不修改系统环境变量与 PATH（一次性 shim PATH 除外，可完整回滚）（§8） |
| **服务可观测可自愈** | 所有托管服务具备健康探活与资源监控；异常有明确分级处置策略（§13） |
| **分发零冗余** | 每个平台包只含该平台必需文件；共享资产单份；包内容清单 CI 审计（§24） |
| **跨平台单一代码库 / Docker 可部署 / Android 可扩展** | 平台差异收敛到适配层与 PlatformProfile（§18） |

### 1.3 设计原则

1. **微内核优先**：核心只做编排与基础设施；一切业务能力都是扩展。
2. **可配置化优于代码化**：行为差异先进配置项，其次声明式描述，最后才写代码。
3. **动态性在进程边界解决**：AOT 下无法 `Assembly.Load`，动态拓展走进程外扩展 + 版本化 IPC 协议。
4. **热更新按变更频率分级**：变更越频繁的层，更新成本越低。
5. **源码生成器替代反射**：核心面 JSON/MVVM/P-Invoke/注册/DI 全部源生成。
6. **长运行操作所有权归属 Controller**：操作生命周期归属单例 Controller，可跨进程重启续传。
7. **失败是常态**：每个外部交互都假定会失败，设计重试/降级/熔断/对账路径。
8. **并发只走结构化通道**：禁裸线程与 fire-and-forget；竞态场景显式登记。
9. **环境即快照**：环境变量是不可变分层快照（§8），系统环境只读基线，永不回写。
10. **真实状态在 OS**：进程/端口/文件是权威；应用状态只是可重建的缓存。
11. **平台差异显式声明**：架构差异只存在于适配层（partial class 按 RID 条件编译）；服务差异只存在于模块 PlatformProfile（声明式）。产物零死代码、零冗余资产（§18/§24）。

---

## 二、技术选型决策

### 2.1 UI 框架：Avalonia UI + MVVM（CommunityToolkit.Mvvm）

当前首选为 Avalonia UI + MVVM；它能覆盖桌面目标，但“Android 支持”和“Native AOT 可交付”仍需以本项目 Spike 验证，不能仅凭框架宣称作为架构前提。MAUI 不作为 Linux 桌面方案。MVVM 源生成器只能减少反射，不能自动保证所有控件/第三方库 AOT 兼容。

### 2.2 核心库选型

| 领域 | 选型 | AOT | 说明 |
| :--- | :--- | :--- | :--- |
| 运行时 / 语言 | .NET 10 / C# 14 | — | LTS |
| DI / MVVM / JSON | MEDI / CommunityToolkit.Mvvm / System.Text.Json 源生成 | ✅ | — |
| 内部 IPC | 命名管道/UDS + MessagePack 长度前缀帧 | ✅ | 协议版本化（§14） |
| 配置 | 自研 ConfigCenter（分层 + 热更管道） | ✅ | §7 |
| **环境管理** | **自研 EnvironmentSnapshot + Shim 转发器** | ✅ | §8 |
| 日志 / 存储 | Serilog / Sqlite + JSON 文件 | ✅ | — |
| 凭据存储 | DPAPI / Keychain / libsecret（CredentialVault） | ✅ | §10.6 |
| 压缩 / 数据库探测 | SharpCompress / MySqlConnector·Npgsql·StackExchange.Redis | ✅ | — |
| 进程/终端 | Process + ConPTY/forkpty（CsWin32） | ✅ | .NET 10 Process Group 治进程树 |
| **指标采集** | **System.Diagnostics.Metrics / EventCounters + /proc·Job Object 记账** | ✅ | §13 |
| 权限提升 | Helper + UAC/pkexec/osascript | ✅ | §15 |
| MCP Server | 官方 `ModelContextProtocol` C# SDK | ⚠️ | 必须先完成 AOT/JIT Spike；默认可独立 JIT 进程运行（§16） |
| 自动更新 | Velopack | ✅ | 双通道（§19） |
| i18n / 编辑器 / 图表 | JSON+源生成 / TKCode.Arc CodeEditor / LiveCharts2 | ✅ | — |

### 2.3 AOT 红线（核心面）

❌ 运行时程序集加载｜❌ Newtonsoft.Json｜❌ 动态代理 DI / Reflection.Emit｜❌ 反射绑定｜❌ `dynamic` 深度使用｜❌ 裸 `Thread` 与非受控 fire-and-forget

---

## 三、.NET 10 独有特性的利用清单

| 特性 | 应用 |
| :--- | :--- |
| **NativeAOT 改进** | 核心面目标为 AOT；依赖、UI、MCP 和诊断能力须通过发布基线后才能纳入强制范围 |
| **Windows Process Group** | 服务/ModuleHost 进程树隔离与整树终止（§12）；**进程组资源记账**（§13） |
| **WebSocketStream / JSON PipeReader** | WebSocket 测试工具 / 大日志流式解析 |
| **TLS 1.3 macOS** | 三平台一致 HTTPS（供应链安全基础） |
| **C# 14 `field` / 扩展成员 / Span 转换** | 可选用于 ViewModel/解析；不得作为跨版本兼容性或性能承诺 |
| **file-based apps** | 脚本扩展宿主选项 |
| **容器镜像原生发布** | Server Host chiseled 镜像 |
| **`System.Diagnostics.Metrics` 增强** | 进程自身指标（内存/GC/句柄/队列深度）标准采集 |
| **官方 MCP C# SDK** | MCP Server |
| **`IsAotCompatible` / MTP** | CI 门禁 / 测试基建 |

---

## 四、总体架构

### 4.1 架构总览（微内核 + 统一模块宿主 + 信任边界 + 监控面）

```
┌──────────────────────────── FlyEnv.NET 运行时拓扑 ───────────────────────────────┐
│                                                                                  │
│  ┌────────────────── UI Host 进程（AOT）───────────────────┐                     │
│  │  Avalonia UI │ 托盘 │ MCP Server │ 更新器 │ 诊断面板      │                     │
│  │  ┌───────────── 微内核 Microkernel ─────────────────┐   │                     │
│  │  │ 进程编排│IPC路由│快照中心│事件总线│注册表          │   │  ← 信任域 T0      │
│  │  │ 更新协调│监控编排│日志/审计/崩溃采集                │   │                     │
│  │  └─────────────────────────────────────────────────┘   │                     │
│  └──┬───────────────────────────────────┬──────────────┘                     │
│     │ 命名管道/UDS                       │  (ACL+对等校验+令牌)                  │
│     ▼                                   ▼                                      │
│  ┌───────────────────────────┐    ┌──────────┐                                 │
│  │ ModuleHost 进程池（统一）   │    │ Helper   │ ← 信任域 T1（官方签名）           │
│  │ 一种进程 · 四种引擎：        │    │ (AOT<5MB)│                                 │
│  │ dotnet-aot（官方模块包）     │    │ 白名单API│                                 │
│  │ dotnet-jit/script/         │    │ 冻结     │                                 │
│  │ declarative（外置扩展）      │    └──────────┘                                 │
│  │ T1 官方/T2 社区/T3 本地     │                                                 │
│  │ 池化·draining·滚动热替换    │                                                 │
│  └────────────┬──────────────┘                                                 │
│       │ 监控：三层探活 + 进程树资源 + 日志模式                                       │
│       ▼                                                                          │
│  ┌─────────────────────────────────────────┐                                     │
│  │ 托管服务进程树（Nginx/MySQL/...）有意驻留  │                                     │
│  └─────────────────────────────────────────┘                                     │
│  ════════ Docker：Server Host（ASP.NET Core Slim + AOT 镜像）════                  │
└──────────────────────────────────────────────────────────────────────────────────┘
```

> **v0.6 简化（目标 1·简单）**：Worker 与 Extension Host 合并为统一的 **ModuleHost**——一种宿主进程，`engine` 字段（`dotnet-aot` / `dotnet-jit` / `script` / `declarative`）决定拉起方式与信任域。官方 86 模块包 = `dotnet-aot` 引擎的 ModuleHost；外置扩展 = 其他引擎的 ModuleHost。进程类型由 5 种收敛为 **4 种**（UI Host / ModuleHost / Helper / Server Host），编排、心跳、draining、限额、监控全部一套代码路径。

### 4.2 与 FlyEnv 原版的映射

| FlyEnv（Electron） | FlyEnv.NET | 变化 |
| :--- | :--- | :--- |
| Main 进程 | UI Host 内微内核 | 消除 Main↔Renderer IPC |
| Fork 进程 | ModuleHost 池（dotnet-aot 引擎，官方模块包 + Watchdog） | +滚动热替换 +**服务监控**；v0.6 与扩展宿主统一 |
| shell-env / 版本切换 | EnvironmentSnapshot + Shim/Shell Hook（§8） | **系统化为环境中心** |
| 固定模块集 | ModuleHost 池（jit/script/declarative 引擎，外置扩展） | 动态拓展 |
| helper-go | flyenv-helper（C# AOT） | 技术栈统一 |
| electron-store | ConfigCenter（分层 + 热更） | 可配置化 |
| electron-updater | Velopack + L0–L4 | 分级热更 |
| BaseManager 打印 memoryUsage | 正式指标采集 + 诊断面板（§13） | **升级为可观测体系** |

### 4.3 解决方案分层

```
Hosts（入口）     Desktop / Server / Android / ModuleHost / Helper
Presentation     FlyEnv.Ui（Avalonia）/ FlyEnv.Web（WASM）/ FlyEnv.Mcp
Application      用例编排、生命周期协调、快照中心（配置/环境）、监控编排、更新协调
Domain           FlyEnv.Core：领域模型、模块契约、扩展契约（Port）
Infrastructure   进程执行、平台适配、IPC、下载器、存储、凭据库、指标采集器
```

### 4.4 性能预算（目标 3·高效——基线目标，Spike 后冻结）

以下预算只对明确的基线环境生效：Release、冷启动前无进程缓存、NVMe SSD、8 核/16GB、Windows 11 x64；Linux/macOS 另建同等级基线。P0 必须提交可重复的测量工具、样本数、p50/p95/p99 和原始结果。未完成基线前，表中数值是目标，不是对所有机器的产品承诺。

| 指标 | 预算 | 验证方式 |
| :--- | :--- | :--- |
| UI Host 冷启动（到首屏可交互） | ≤ 1.5s（AOT 单文件） | CI 启动计时基准 |
| UI Host 常驻内存（RSS） | ≤ 300MB | 诊断面板 + 基准 |
| ModuleHost 拉起就绪 | ≤ 300ms（aot 引擎）/ ≤ 1s（jit 引擎） | 基准测试 |
| 空闲内存基线（0 个 ModuleHost） | ≤ 350MB 总占用 | 池 minSize=0，空闲回收 |
| IPC 单次调用延迟（本地管道） | p99 ≤ 5ms | 协议基准 |
| 版本切换（快照替换 + shim 改写 + 广播） | ≤ 200ms | 基准测试 |
| 探活开销 | 单服务 L1 检查 < 1ms；30 个运行服务总开销 < 1% CPU | 采集降频保护（§12.4） |
| 服务日志转发吞吐 | ≥ 50MB/s 不丢帧（展示通道可丢旧帧） | 背压测试 |
| 安装包体积 | 桌面 ≤ 90MB；Server 镜像 ≤ 80MB | 冗余审计（§24.4） |
| Helper 二进制 | ≤ 5MB | 构建门禁 |

---

## 五、微内核与稳定性模型

### 5.1 核心范围（冻结面，< 15% 代码量）

**v0.6 简化（目标 1·简单）**：子系统归并为 **3 组 8 个**；配置中心与环境中心合并为统一的 **`SnapshotCenter`**——配置（§7）与环境（§8）本就是同一「分层不可变快照 + CAS 替换 + 版本化广播」模式的两个实例，合并后共用 `LayeredSnapshot` 基元（层合并引擎、校验管道、广播器各一份代码），Schema 仍各自注册。

| 组 | 子系统 | 职责 | 承诺 |
| :--- | :--- | :--- | :--- |
| **运行时组** | `ProcessOrchestrator` | ModuleHost/Helper 拉起、心跳、回收、孤儿回收 | API 冻结 |
| | `IpcRouter` | 管道/UDS 传输、路由、协议协商、连接鉴权 | 协议采用有限兼容窗口与明确废弃期 |
| | `LifecycleCoordinator` | 启停编排、单飞、并发仲裁 | API 冻结 |
| **状态组** | `SnapshotCenter` | **LayeredSnapshot 基元**：配置分层 + 环境分层、Schema 校验、热更管道、变更广播 | API 冻结 |
| | `EventBus` | Channel 广播，有界背压 | API 冻结 |
| | `Registry` | 模块/扩展/工具/Schema 统一注册 | API 冻结 |
| **治理组** | `MonitoringOrchestrator` | 监控调度、指标聚合、告警路由（§13） | API 冻结 |
| | `UpdateOrchestrator` | L0–L4 更新调度与回滚 | API 冻结 |
| | `Logger` / `Audit` / `CrashReporter` | 日志、审计、崩溃采集 | API 冻结 |

核心**不包含**：具体模块逻辑、具体 UI 页面、下载源清单、版本解析规则、探活协议实现（模块侧 `IHealthProbe`）、配置/命令模板。

### 5.2 扩展点清单

`IModule`｜`IMcpToolContribution`｜`IConfigSchemaContribution`｜`IUiContribution`｜`IDownloadSource`｜`IPrivilegedTask`｜`IThemeContribution`｜`ILocalePack`｜**`IHealthProbe`（新：服务探活）**｜**`IEnvironmentContribution`（新：模块注入环境变量/PATH 段）**

### 5.3 核心 API 版本化

semver 范围协商；只增量演进；破坏变更升主版本 + 旧协议适配层保留一个周期；CI ApiCompat 检查。

### 5.4 稳定性保障

崩溃隔离｜看门狗｜契约测试｜资源限额（Job Object/cgroup）｜灰度回滚｜核心双评审季度发布｜启动对账（§12.5）。

---

## 六、核心层详细设计

### 6.1 FlyEnv.Core（领域层，零依赖）

```
├── Modules/       IModule / IServiceModule / IInstallableModule / IDatabaseModule / ModuleFlag
├── Extensions/    ExtensionManifest / IUiContribution / IMcpToolContribution / IHealthProbe（新）
├── Environment/   （新）EnvironmentSnapshot / EnvironmentLayer / IEnvironmentContribution
├── Config/        ConfigLayer / ConfigSchema / ConfigChangeSet / FeatureFlags
├── Monitoring/    （新）HealthStatus / ProbeResult / ServiceMetrics / WatchdogPolicy / AlertEvent
├── Sites/         Site / SiteAlias / SslConfig / ReverseProxyRule
├── Execution/     ICommandExecutor / IElevatedExecutor / IProcessManager / OperationResult
├── Errors/        ErrorEnvelope / ErrorCode / 异常层次（§11.1）
├── Updates/       UpdateRing / ReleaseChannel / RollbackPoint
├── Concurrency/   IBackgroundTaskRegistry / OperationContext（trace id）
├── Events/        ServiceStatusChanged / ConfigChanged / EnvSnapshotChanged（新）/ ServiceAlerted（新）
└── Platform/      IPlatformInfo / PlatformId
```

### 6.2 FlyEnv.Application（应用层）

| 应用服务 | 职责 |
| :--- | :--- |
| `ModuleLifecycleCoordinator` | 启停编排、单飞、跨来源并发仲裁（UI/MCP/托盘/定时任务/**Watchdog** 同一入口） |
| `ModuleHostManager`（统一，v0.6） | **ModuleHost 池统一管理**：官方模块包与外置扩展同一套发现、握手、装卸、池化、draining、熔断、滚动更新、死亡检测；`engine` 字段分发拉起方式 |
| `SnapshotCenter`（合并，v0.6） | 配置快照（§7）+ 环境快照（§8）共用 LayeredSnapshot 基元：分层叠加、Schema 校验、热更管道、特性开关、shim 指向管理、变更广播、不可变快照无锁读 |
| `MonitoringService` | 自身指标 + 服务健康采集调度、告警事件路由、诊断数据面（§13） |
| `WatchdogService` | 服务异常判定与分级处置（重启/退避/告警），全部经 LifecycleCoordinator 仲裁（§13.4） |
| `ServiceRuntimeTracker` | PID/端口权威状态（ModuleHost 侧）；启动对账 |
| `BackgroundTaskRegistry` | 后台任务登记、取消、等待、超时强退 |
| `SnapshotSyncCoordinator` | 快照（配置/环境）同步到各 ModuleHost（版本化广播落地） |
| `SiteManager` / `DownloadManager` / `UpdateOrchestrator` / `LanguageCoordinator` / `TrayService` / `StartupGroupService` / `PolicyManager`（v0.6 新增，§10.9） | 既有职责 / 管控面策略执行 |

### 6.3 FlyEnv.Infrastructure（基础设施层）

既有结构（Execution/Platform/Net/Store/Ipc/Compression/Extensions/Config/Updates/Security/Resilience/Concurrency），新增：

```
├── Environment/
│   ├── EnvironmentSnapshotComposer.cs   # 五层合并引擎（§8.2）
│   ├── ShimManager.cs                   # shim 生成/指向原子切换（§8.3）
│   ├── ShellHookEmitter.cs              # bash/zsh/fish/pwsh hook 脚本生成（§8.3）
│   └── ProjectEnvResolver.cs            # .flyenv 项目环境解析
├── Monitoring/
│   ├── ProcTreeMetricsCollector.cs      # Job Object / /proc / proc_pidinfo 记账
│   ├── PortProbe.cs / ProtocolProbe.cs  # L2/L3 探活传输
│   ├── LogTailWatcher.cs                # 日志 tail + 错误模式匹配
│   └── RingBufferMetricsStore.cs        # 指标环形缓冲
└── ...
```

---

## 七、配置体系（可配置化）

### 7.1 四层叠加

内置默认 → 系统级（/etc 或 ProgramData）→ 用户级（~/.config 或 AppData）→ 项目级（.flyenv）。逐层深合并，每层独立文件、独立监听。

### 7.2 Schema 注册表

核心与扩展均可注册配置 Schema（key/类型/默认值/校验/是否热更/UI 元数据）；设置页自动生成；未知 key 告警不拒绝。

### 7.3 特性开关

模块可见性、实验功能、平台能力全走开关；容器/Android 自动裁剪；UI/托盘/MCP 清单实时响应。

### 7.4 热更新管道

```
FileSystemWatcher（debounce）→ Load & Merge → Schema Validate
→ Diff（仅热更 key 生效）→ Apply（不可变快照 CAS 替换）
→ Broadcast（按 key 前缀订阅）→ Persist（tmp+rename 原子写）→ 失败 Rollback
```

并发安全：读 = 无锁快照；写 = 版本号 CAS；事件携带配置版本号去重（§12.3）。

### 7.5 行为模板配置化

下载镜像源、ModuleHost 池策略、启动命令模板（必经转义层 §10.4）、代理、更新通道、**监控频率与阈值（`monitoring.*`）、Watchdog 策略（`watchdog.*`）** 全部配置化。

---

## 八、虚拟环境变量系统

### 8.1 设计目标

1. **系统环境零污染**：版本切换、服务运行、模块装卸**不修改**系统环境变量/PATH（注册表、/etc/profile、~/.bashrc 等一律不碰）。
2. **应用全链路可用**：应用启动的服务、应用内终端、ModuleHost 进程、用户外部终端，都能拿到正确的版本环境。
3. **按项目自动切换**：`cd` 进入项目目录即切换到 `.flyenv` 指定的版本（对应原版核心体验）。
4. **可完整回滚**：唯一的一次性系统改动（shim 目录入 PATH）可无损移除。

### 8.2 EnvironmentSnapshot：五层不可变快照

```
L1 SystemBaseline     系统环境（启动时只读捕获，永不回写）
 ▼ 叠加（每层只存 diff）
L2 GlobalVirtualEnv   FlyEnv 全局：FLYENV_HOME、FLYENV_VERSION、shims 目录段
L3 ModuleVersionEnv   各模块当前启用版本注入：PATH 段、JAVA_HOME、GOROOT、PHP_INI_SCAN_DIR…
L4 ProjectEnv         项目级 .flyenv 覆盖（进入项目时生效）
L5 ServiceLaunchEnv   单服务启动的模块私有变量（仅该服务进程）
                        ↓ 合并
        EnvironmentSnapshot（不可变 Dictionary + 版本号，CAS 替换，无锁读）
```

- 每层是 `IReadOnlyDictionary<string,string>` diff；合成器按优先级深合并（PATH 类变量做**分段有序合并**：虚拟段前置，保证版本工具优先于系统同名工具）。
- 快照不可变 + 版本号；任何变更生成新快照 CAS 替换，读侧零锁（沿用 §7 配置模式）。
- 快照可序列化——经 IPC 随 init/广播传给各 ModuleHost（SnapshotSyncCoordinator 落地）。

### 8.3 四条消费通道

| 通道 | 机制 | 场景 |
| :--- | :--- | :--- |
| **① 子进程注入** | ModuleHost/服务启动时 `ProcessStartInfo.Environment` 全量替换为 L1+L2+L3(+L5) 合并结果 | 应用内调用：服务启动、Composer/npm 等命令执行——与系统环境天然隔离 |
| **② 应用内终端** | PTY 会话创建时注入当前快照（+L4 若终端 cwd 在项目内） | 内置终端开箱即用 |
| **③ 外部终端（Shim + Shell Hook）** | 见下 | 用户自己的终端里 `php -v` 返回正确版本 |
| **④ CLI** | `flyenv exec [--project <dir>] -- <cmd>` 用合成快照执行；`flyenv env` 导出快照 | 脚本/CI 集成 |

**③ 的两种模式**：

- **Shim 目录（主模式，volta/fnm 同构）**：`~/.flyenv/shims/` 下为每个受管可执行名生成 shim（Windows 用微型 .cmd/.exe 转发器；Unix 用 shell 脚本），shim 读取「当前指向文件」转发到实际版本二进制。用户 PATH **一次性**加入 shims 目录（安装时，经 Helper 写 HKCU\Environment 或提示用户写入 shell profile）——此后**版本切换只原子改写指向文件，系统 PATH 永不再动**。
- **Shell Hook（可选增强，对应原版自动切换体验）**：`eval "$(flyenv shell hook bash|zsh|fish|pwsh)"` 注入 cd 钩子，进入含 `.flyenv` 的目录时动态调整**当前 shell 会话**的 PATH（会话级，不持久化），离开时还原。

### 8.4 版本切换流程（原子 + 广播）

```
用户/项目触发切换（PHP 8.2 → 8.3）
  → EnvironmentCenter 计算新 L3 diff → 合成新快照 → CAS 替换（版本号+1）
  → ShimManager 原子改写 shim 指向（tmp+rename）
  → 广播 EnvSnapshotChanged（携带版本号）→ UI / 各 ModuleHost 刷新本地缓存
  → 运行中的服务进程不受影响（其环境在启动时已固化）；下次启动用新快照
```

### 8.5 冲突检测与环境诊断

- **同名工具检测**：系统 PATH 已有 php/node 时，UI 提示虚拟段优先，并展示实际解析路径（`which/where` 对照）。
- **环境诊断工具**：展示任一命令的完整解析链（来自哪一层、最终指向哪个二进制），环境类工单的一键排障入口。
- **隔离契约测试（CI 强制）**：执行版本切换/服务启停后，断言系统 PATH、注册表 Environment 键、shell profile 文件**零变化**（shim 一次性写入除外）。

### 8.6 平台差异

| 平台 | 一次性改动 | 备注 |
| :--- | :--- | :--- |
| Windows | shims 入用户 PATH（HKCU\Environment + WM_SETTINGCHANGE，一次） | shim 用 .cmd 转发器；不碰 Machine 级 PATH |
| Linux/macOS | 提示用户加一行 `export PATH=~/.flyenv/shims:$PATH`（或自动写入并标注区块，可整段移除） | shell hook 支持 bash/zsh/fish |
| Docker | 容器内直接 ENV 注入，无需 shim | 镜像内环境天然隔离 |
| Android | 仅应用内通道（①②④） | 无系统终端场景 |

---

## 九、扩展体系（动态拓展）

### 9.1 一种扩展协议 · 四种载体（v0.6 表述简化）

**所有扩展实现同一份版本化协议，区别只在拉起方式（`engine`）**；但“统一编排”不等于“默认共享进程”。对内核而言只有一种扩展协议，故障隔离仍由进程策略决定。

| engine | 载体 | 适用 | 动态性 |
| :--- | :--- | :--- | :--- |
| `declarative` | 纯 JSON（内核内置解释器，低运行时开销） | 自定义服务/命令模块（对应 ModuleCustomer） | 放入即生效 |
| `script` | Python/Node/JS 脚本（系统运行时承载） | 工具箱工具 | 替换即生效 |
| `dotnet-aot` | AOT 编译 exe（**官方模块包形态**） | 官方模块、性能敏感扩展 | 进程级滚动替换；是否合并进程须通过门禁 |
| `dotnet-jit` / `process` | JIT .NET exe / 任意语言 exe | 社区复杂模块、第三方重型模块 | 进程级滚动替换 |

扩展永不进入核心进程地址空间——AOT 核心零妥协，任意语言可写扩展。**默认路径极简**：长尾需求优先 declarative（零代码）；复杂扩展默认一扩展一 ModuleHost 进程，官方扩展只有在通过崩溃隔离、资源上限和故障注入门禁后才允许共享进程。

### 9.2 Extension Manifest

```json
{
  "id": "flyenv.ext.neo4j", "version": "2.1.0", "engine": "dotnet-jit",
  "requires": "host >=1.0 <2.0",
  "dependencies": { "modules": ["java >=17"], "extensions": ["flyenv.ext.runtime-java >=1.2"] },
  "capabilities": ["module", "mcp-tools", "config-schema", "ui", "health-probe", "env"],
  "platforms": ["windows", "linux", "macos"],
  "permissions": { "fs": ["install", "config"], "network": true, "elevated": ["port-bind"] },
  "contributes": { "modules": [...], "configSchema": [...], "ui": [...] }
}
```

（`health-probe` / `env`：扩展可提供探活实现与环境注入声明；**`dependencies`（v0.6 新增）**：声明对模块/其他扩展的依赖与版本范围——握手时依赖解析，缺失则拒绝加载并给出「一键安装依赖」入口；卸载扩展时检查被依赖关系，防止破坏依赖方。Manifest 的 `permissions` 仅是请求/元数据，不构成沙箱或自动授权；社区、local、script/process 扩展要么经过用户明确授权并视为受信代码，要么由平台级受限执行环境承载。当前版本不宣称跨平台强沙箱。）

### 9.3 发现、握手与生命周期

扫描 → Manifest 校验 + 签名验证 → 权限审查 → 拉起 → 握手（协议协商 + 能力注册 + Schema 注入）→ 即时可用 → 心跳监督；卸载 = draining；连续失败熔断（§11.3）。

### 9.4 权限与信任模型

| 级别 | 默认权限 | 用户干预 |
| :--- | :--- | :--- |
| official | 仅授予经过签名策略允许的能力 | 首次展示权限清单；策略可撤销 |
| community | 默认不加载高风险能力；普通扩展仍按受信代码处理 | 安装时确认；每次特权操作再确认 |
| local | declarative 可受限；script/process 默认视为不受信代码 | 每次加载确认；不承诺 OS 级沙箱 |

特权永远经 Helper 白名单代理（§15）。

### 9.5 内置扩展包（官方 86 模块）

官方模块以**内置扩展包**形式随 dotnet-aot 引擎 ModuleHost 静态链接分发，独立版本号与更新通道（L3 滚动热替换）；源生成器编译期注册——模块特性同时驱动 UI 目录 / ModuleHost 注册 / MCP 元数据 / **探活与环境贡献声明**（单一事实源）。

### 9.6 UI 贡献的 AOT 约束与三种动态模式

声明式页面（内核渲染，约 80% 场景）｜通用控件组合（日志/终端/编辑器/版本卡/**监控面板**）｜Web 面板（扩展自带 HTTP，WebView 嵌入，CSP 限制 §10.7）。

---

## 十、安全设计

### 10.1 威胁模型与信任边界

**保护资产**：主机完整性（hosts/PATH/服务注册）、数据库凭据与数据、站点源码、扩展供应链、MCP 指令通道、**环境变量基线（防篡改 PATH 劫持）**。

**信任域**：T0 核心（UI Host/Helper）→ T1 官方（官方模块包 ModuleHost）→ T2/T3 社区/本地扩展 ModuleHost → 外部输入（配置模板、站点名、AI 客户端、下载二进制）。

**STRIDE 要点**：仿冒（管道劫持→对等校验）、篡改（下载包→签名；**PATH→只读基线**）、抵赖（审计）、信息泄露（凭据→Vault）、拒绝服务（扩展失控→限额熔断）、提权（→Helper 白名单代理）。

### 10.2 最小权限与默认拒绝

主程序不常驻 root/admin；扩展默认零权限分级授予；MCP 写工具默认关闭；`security.allowUnsignedExtensions` 默认 false。

### 10.3 供应链安全

模块二进制强制 SHA256 + 签名版本清单（TLS 1.3 获取）；扩展/更新包签名验证；CI 可复现构建 + SBOM；依赖锁定（CPM + lock）；GitHub Actions 公开构建。

### 10.4 注入与路径防护

- 命令注入：外部命令一律 `ProcessStartInfo.ArgumentList`；启动命令模板经专用转义层渲染；`.flyenv` 用户脚本明确标记为「用户自有代码」。
- 路径遍历：`PathGuard` 解符号链接后校验落在允许根目录内。
- hosts：幂等写 + 写前备份 + Helper 白名单校验。
- 配置/指向文件：原子写（tmp+rename）+ `.bak` 备份可还原。
- **shim 目录完整性**：shim 指向文件写入走原子替换；读取时校验指向路径仍在模块安装根内（防恶意改写 shim 指向任意二进制）。

### 10.5 IPC 安全

管道 ACL（仅当前用户）/ UDS `0700`；**连接对等校验**（Windows 进程映像路径 + Authenticode；Unix `SO_PEERCRED`）；Helper 一次性令牌 + 白名单参数强校验；MCP HTTP 默认 `127.0.0.1` + Bearer 令牌。

### 10.6 凭据管理

CredentialVault（DPAPI/Keychain/libsecret）；配置文件只存引用 key；内存凭据用后 `ZeroMemory`；日志/审计脱敏过滤；MCP 凭据响应按授权裁剪。

### 10.7 WebView 与扩展 Web 面板

仅 `http://127.0.0.1:*` 来源；CSP `default-src 'self'`；禁导航跳出；主 UI 不加载远程网页。

### 10.8 审计

统一审计流（JSONL）：特权操作、MCP 写操作、扩展装卸/更新、配置热更、凭据访问、**Watchdog 自动处置动作**——含操作主体/时间/结果。审计提供**查询接口与诊断中心内的审计查看页**（可按主体/时间/操作类型过滤），不止落盘。

### 10.9 管控面（安全「可控」增强，v0.6）

「可控」= 用户/管理员能显式约束系统行为，且约束可撤销、可审计。由 `PolicyManager` 统一执行：

| 管控能力 | 机制 |
| :--- | :--- |
| **策略锁定** | 系统级配置层（/etc 或 ProgramData）可将任意 key 标记为 `locked`——用户层/项目层不得覆盖（企业场景：锁定更新通道、禁用未签名扩展、禁远程 MCP） |
| **权限撤销** | 已授予扩展的权限（fs/network/elevated）可随时单独回收；回收即触发该扩展重握手，权限不足的能力自动摘除（模块下线/MCP 工具移除） |
| **扩展 Kill Switch** | 一键禁用全部外置扩展（T2/T3）或按扩展 ID 禁用；禁用状态入系统层配置，重启后仍生效 |
| **MCP 客户端授权管理** | 已连接/已授权客户端清单（客户端 ID、授权范围、时间），可单个吊销令牌；HTTP 传输可整体禁用 |
| **操作主体 × 操作矩阵** | 明确四类主体（本机用户 / 系统层管理员策略 / 扩展 / AI 客户端）对敏感操作（特权、安装、站点写、配置锁、服务启停）的默认允许集——矩阵本身入文档并入契约测试 |

管控动作全部走审计流；策略变更同样经热更管道（§7.4）即时生效。

---

### 10.10 扩展沙箱与执行隔离（v0.8 新增）

#### 10.10.1 现状结论与目标

v0.7 已有进程边界、Job/cgroup 资源治理、Helper 白名单、IPC 鉴权和默认拒绝，但这些能力**不等于完整沙箱**：一扩展一进程只能降低崩溃影响，Manifest 的 `permissions` 也只是请求和策略输入，不能限制文件、网络、进程、设备或凭据访问。

v0.8 增加“策略编译器 + 沙箱启动器 + 受控 Broker”正式沙箱层。目标是：不受信扩展默认不能访问核心数据、凭据、其他扩展目录、宿主 IPC、任意网络和特权 API；平台无法强制执行时必须拒绝加载，或明确降级为受信模式并二次确认，禁止静默降级。

#### 10.10.2 沙箱等级

| 等级 | 名称 | 适用对象 | 强制能力 | 默认行为 |
| :--- | :--- | :--- | :--- | :--- |
| S0 | 核心受信 | UI Host、Helper | 核心最小权限；Helper 白名单 | 仅官方核心代码 |
| S1 | 受限 ModuleHost | 官方模块、可信 JIT 扩展 | 独立进程、进程树/资源限额、独立工作目录、IPC ACL | 官方默认 |
| S2 | 强沙箱扩展 | community/local 的 declarative/script/process | S1 + OS 文件/网络/进程隔离，仅授予策略目录和域名 | 默认推荐 |
| S3 | 容器沙箱 | 高风险脚本、第三方工具、Docker Server 扩展 | 独立容器/用户命名空间、只读根、非 root、资源/网络策略 | 用户主动开启 |

`dotnet-aot` 官方模块至少运行在 S1；`script`、`process`、未签名扩展默认要求 S2。平台不支持 S2 时，不能以“permissions 已审查”冒充安全隔离。

#### 10.10.3 沙箱策略模型

Manifest 只声明请求；PolicyManager 根据签名、信任级别、用户授权、系统策略和平台能力生成不可变 `SandboxPolicy`：

```json
{
  "extensionId": "flyenv.ext.example", "level": "S2",
  "filesystem": { "readOnly": ["<extensionRoot>", "<moduleInstallRoot>"], "readWrite": ["<extensionDataRoot>", "<tempRoot>"], "deny": ["<credentialRoot>", "<coreConfigRoot>", "<otherExtensionRoots>"] },
  "network": { "mode": "allowlist", "domains": ["api.example.com"], "listen": false },
  "process": { "spawn": false, "childPolicy": "deny" },
  "ipc": { "allow": ["handshake", "events", "declaredCapabilities"], "deny": ["helper", "rawHost", "credentialVault"] },
  "resources": { "memoryMb": 256, "cpuPercent": 50, "pids": 64, "diskMb": 512, "wallTimeSec": 300 }
}
```

规则：路径必须规范化并解析符号链接；网络默认 deny；扩展不能直接调用 Helper、CredentialVault、原始 IPC、hosts、系统 PATH 或系统服务；能力变更必须重建策略并重启沙箱；策略编译失败、能力不足或状态未知时 fail-closed；每个沙箱独立拥有可写数据目录、临时目录和日志配额。

#### 10.10.4 受控 Broker

扩展只通过窄接口 Broker 获取核心协助：`PackageBroker`、`ConfigBroker`、`LogBroker`、`NetworkBroker`、`ProcessBroker`。每个请求携带扩展 ID、策略版本、traceId、超时和取消令牌；Broker 不信任扩展传来的权限声明，重新校验授权；不得返回原始凭据、任意文件句柄或宿主对象；所有拒绝、超限、策略变更和调用均审计。Helper 是唯一特权 Broker，禁止任意命令透传。

#### 10.10.5 平台实现基线

| 平台 | S1 强制基线 | S2 强沙箱基线 | S3 兜底 | 明确限制 |
| :--- | :--- | :--- | :--- | :--- |
| Windows | 独立用户进程 + Job Object + Restricted Token + ACL | AppContainer/LPAC（可用时）+ 显式文件/网络能力 | Windows Sandbox/容器 | 仅 Job Object 不算沙箱 |
| Linux | 独立 uid、setsid、cgroup v2、进程/文件配额 | user/mount/pid/network namespace + seccomp + Landlock/AppArmor | rootless OCI 容器 | 仅 chroot/setsid/cgroup 不算沙箱 |
| macOS | 独立进程、POSIX ACL、资源限制 | App Sandbox entitlements + XPC/受控 helper | 虚拟机或容器 | 任意子进程不自动继承 App Sandbox |
| Docker | 非 root、只读根、drop capabilities、no-new-privileges、cgroup | seccomp、网络/文件白名单、独立 volume | 编排平台隔离 | 容器不自动等于完全安全边界 |
| Android | 应用 UID、沙箱目录、平台权限 | Android 应用沙箱 + 白名单组件 | 系统容器 | 不支持桌面扩展模型 |

平台适配器必须返回 `SandboxCapabilityReport`，逐项标识 `Enforced`、`BestEffort` 或 `Unavailable`。S2 只接受 `Enforced`；否则只能进入显式“受信模式”。

实现参考：Windows 使用 AppContainer/Restricted Token/Job Object；Linux 使用 cgroup v2、namespace、seccomp、Landlock/AppArmor；macOS 使用 App Sandbox entitlement 与 XPC/受控 helper。各平台官方能力和限制以 [Windows AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer)、[Windows Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)、[macOS App Sandbox](https://developer.apple.com/documentation/security/app-sandbox) 及目标 Linux 发行版文档为准；其中 Windows 新版 `CreateProcessInSandbox` API 仍属于实验性能力，不能作为唯一产品依赖。

#### 10.10.6 生命周期和验收

```text
发现 → 签名/哈希校验 → Manifest 校验 → 依赖解析
→ PolicyManager 生成策略 → 平台能力检查 → 创建目录/令牌/IPC
→ 启动沙箱 → 握手（策略摘要+协议+能力）→ 运行监控
→ 越权/超时/崩溃 → 断 IPC → 杀整树 → 保留证据 → 熔断
→ 卸载：撤销令牌 → draining → 删除临时目录 → 保留审计
```

P0 必须完成 Windows/Linux/macOS 的 S1 最小实现和 S2 Spike；P1 前冻结平台能力清单。测试必须验证：读取核心配置、其他扩展目录、凭据、任意外联、监听端口、创建子进程、访问 Helper、资源超限、IPC 伪造和沙箱逃逸均被拒绝或终止。S2/S3 未完成前，不得宣传“安全沙箱”“完全隔离”。

---

## 十一、异常与恢复设计

### 11.1 异常分层模型

| 层 | 类型 | 处理 |
| :--- | :--- | :--- |
| 领域异常 | `DomainException`（可预期业务规则） | 转 `OperationResult` 返回，不抛 |
| 基础设施异常 | `InfrastructureException`（IO/网络/权限/超时） | 挂错误码，按策略重试 |
| 跨进程异常 | ErrorEnvelope 回传 | Host 还原类型化错误，熔断计数 |
| 系统级异常 | OOM / AccessViolation | 进程级熔断：转储 → 退出 → 看门狗/对账 |

跨进程统一 `ErrorEnvelope { code, message, retryable, details, stackTrace? }`（stack 仅开发模式）；核心边界不裸抛第三方异常。

### 11.2 统一错误码

`{域}.{模块}.{编号}`：`MODULE.NGINX.1001 端口被占用`、`IPC.WORKER.2003 握手超时`、`WATCHDOG.4001 探活连续失败`。映射 i18n；UI 三段式（错误码 + 人话 + 建议动作）。

### 11.3 重试、熔断与降级

| 场景 | 策略 |
| :--- | :--- |
| 下载 | 指数退避 + 抖动（≤3 次）→ 镜像 failover → 断点续传；可取消 |
| ModuleHost 调用 | 幂等可重试；非幂等（start/stop）不重试只上报真实状态 |
| 扩展连续失败 | 5 次/60s 熔断禁用 → 定时半开试探 |
| Helper 不可用 | 降级 UAC/pkexec/osascript |
| **探活失败** | 连续 N 次失败才判定异常（防抖动误判），进入 Watchdog 处置（§13.4） |

### 11.4 崩溃处理与恢复

三层兜底（UnhandledException / UnobservedTaskException / UI 线程边界）；minidump + 环境清单本地保存、可选上报；重启后 Reconciler 对账恢复（§12.5）；ViewModel 异常隔离为错误占位页。

### 11.5 取消模型

CancellationToken 全链路（UI→Application→IPC→ModuleHost→子进程树）；页面销毁不取消 Controller；禁吞 `OperationCanceledException`（Analyzer 强制）。

### 11.6 批量操作部分失败

启动组批量启停：单模块队列串行、模块间并发限流；聚合报告（成功 N/失败 M + 逐项错误码），不中断整批。

### 11.7 降级链总表（稳定性的显性化，v0.6）

每个关键能力的故障都有**预定义的下一棒**，杜绝「异常后无路可走」；全表入契约测试逐条演练：

| 能力 | 正常路径 | 降级链 |
| :--- | :--- | :--- |
| 特权操作 | Helper 白名单 | → UAC/pkexec/osascript 单次提权 → 明确报错 + 指引 |
| MCP Server | AOT 内嵌 | → 独立 JIT 进程 → 禁用并提示（不影响主程序） |
| 服务探活 | L3 协议探活 | → L2 端口可达 → L1 进程存活（模块未实现探活时自动降级） |
| 扩展运行 | 正常 ModuleHost | → 熔断禁用（连续失败）→ 功能从 UI/注册表摘除，其余扩展不受影响 |
| 下载安装 | 官方源 | → 镜像源 failover → 断点续传重试 → 报错 + 手动导入本地包入口 |
| 配置文件 | 正常加载 | → Schema 校验失败回退上一快照 → 文件损坏回退 .bak → 重置默认值（**任何持久化损坏不阻塞启动**） |
| 环境快照 | 合成成功 | → 单层损坏跳过该层 + 告警 → 退回系统基线（服务仍可用系统环境启动） |
| Watchdog 重启 | 窗口内自动重启 | → 超上限标记 failed + 通知 → 等待人工，不再自动动作 |
| 热更新 | 新版本滚动替换 | → 握手失败销毁新实例 → 自动回滚上一版本包 |
| UI 模块页 | 正常渲染 | → ViewModel 异常隔离为错误占位页 → 其余页面不受影响 |

---

## 十二、并发模型与孤儿治理

### 12.1 并发模型总纲

进程间真并发；进程内结构化并发——禁裸 Thread、禁 fire-and-forget，后台工作全部登记 `BackgroundTaskRegistry`。异步流用 `IAsyncEnumerable` + `Channel<T>`；定时轮询用 `PeriodicTimer`。

### 12.2 并发原语选型

| 需求 | 选型 | 禁止 |
| :--- | :--- | :--- |
| 模块级单飞 | `KeyedLock`（SemaphoreSlim per ModuleFlag） | 裸 `lock` 跨 await |
| 批量扫描/启停 | `Parallel.ForEachAsync` 限流 | 无限并发 WhenAll |
| 日志/事件流 | `BoundedChannel`（§12.4 背压） | 无界队列 |
| 配置/环境快照读 | 不可变快照 + CAS（无锁读） | RWLock 复杂化 |
| 跨进程资源（hosts/PATH/端口） | 命名 Mutex / flock | 仅靠进程内锁 |
| 定时任务（含**监控采集**） | `PeriodicTimer` | Timer 回调重入 |
| 异步上下文 | `AsyncLocal<OperationContext>` | 静态可变字段 |

死锁防护：禁 `.Result`/`.Wait()`（Analyzer 报错级）；锁顺序约定；异步锁 `WaitAsync(ct)`。

### 12.3 竞态场景清单

| 竞态 | 仲裁 |
| :--- | :--- |
| 同一服务并发启停（UI/MCP/托盘/定时/**Watchdog** 五来源） | LifecycleCoordinator 单飞，唯一入口 |
| 版本切换中收到 start | 模块命令队列串行化 |
| hosts 并发写 | 全局文件锁 + 幂等写 + 写前比对 |
| 配置保存 vs 热更监听 | 版本号 CAS + 事件版本去重 |
| **环境快照切换 vs 服务启动** | 启动读取启动时刻快照版本并固化；切换不影响在跑进程（§8.4） |
| ModuleHost 滚动替换中任务到达 | 注册表原子切换 + draining |
| 扩展更新 vs 扩展调用 | 版本快照绑定 |

### 12.4 背压

日志流 `BoundedChannel`（默认 4096）：日志展示 DropOldest / 审计 Wait；状态变更事件 coalesce；下载全局信号量限流；**监控采集有界缓冲 + 采集超周期自动降频**（修复原版 ProcessSendLog 无背压隐患的同类问题）。

### 12.5 孤儿治理（三级）

| 级别 | 对象 | 机制 |
| :--- | :--- | :--- |
| 进程级 | ModuleHost 孤儿 | Job Object `KILL_ON_JOB_CLOSE`（.NET 10 Process Group）/ `PR_SET_PDEATHSIG` + 双向心跳自杀 + 启动清扫（命令行指纹复用或终止） |
| | 服务子进程树 | 启动即挂 Job Object / setsid 进程组，停止=整树终止（事前隔离，优于原版事后找 PID） |
| | PTY 会话 | 进程组随终端关闭整组回收 |
| 线程级 | 无主任务 | BackgroundTaskRegistry 登记制；关闭 CancelAll→AwaitAll(5s)→强退；Analyzer 禁未登记 Task |
| | 下载中退出 | 断点续传持久化，或协作取消 + 临时文件清理 |
| 文件级 | tmp 孤儿 | 按日分目录 + 启动清理过期项 |

**启动对账（Reconciler）**：登记 PID 是否存活？端口被谁占用？PID 文件与实际进程一致？**shim 指向是否有效**？数据目录完整？→ 修正状态、标记异常、清理失效登记。

### 12.6 确定性关停

关闸 → CancelAll → AwaitAll(5s) → ModuleHost draining（超时强杀，Job Object 兜底）→ Helper 令牌吊销 → 状态原子落盘 → 退出；托管服务按 `setup.stopServicesOnExit` 策略保留或停止。

---

## 十三、可观测性与服务自愈

### 13.1 两级监控模型

| 级 | 对象 | 指标 | 采集方式 |
| :--- | :--- | :--- | :--- |
| **应用自身** | UI Host / ModuleHost / Helper | RSS、GC heap、句柄数、线程数、IPC 延迟、任务队列深度、下载速率 | `System.Diagnostics.Metrics`/EventCounters；ModuleHost **心跳帧捎带指标**（复用既有通道，零额外连接） |
| **托管服务** | Nginx/MySQL/Redis/… 各服务进程树 | 存活态、端口、协议探活、CPU/RSS（进程树合计）、日志错误率 | 见 §13.2 三层探活 + §13.3 资源记账 |

### 13.2 服务健康三层探活

```
L1 进程存活：PID/进程组是否存在（开销≈0，默认 5s）
L2 端口可达：TCP connect 登记端口（默认 15s）
L3 协议探活：模块实现 IHealthProbe —— HTTP GET /status、MySQL ping、Redis PING、
             pg_isready、Mongo hello（默认 60s，未实现探活的模块自动降级为 L1+L2）
```

- 探活频率/超时/失败阈值全部配置化（`monitoring.probe.*`）。
- 连续 N 次失败才判定异常（防抖动误判）；服务未运行/未启用时**零采集开销**（只对运行中服务建探活计划）。
- 探活执行在 ModuleHost 侧（贴近服务进程），结果经心跳上报 Host 聚合。

### 13.3 资源监控

- **进程树记账**：Windows Job Object 直接提供树级 CPU/内存计数（与 §12.5 孤儿治理共用同一 Job）；Linux 读 `/proc/<pid>/stat|status` 递归子进程；macOS `proc_pidinfo`。
- **日志异常检测**：`LogTailWatcher` tail 各模块错误日志，按模块声明的错误模式（正则集，模块元数据贡献）匹配计数，频率突增产生告警事件。
- **应用自身内存**：Host 诊断面板展示各进程内存曲线（LiveCharts2）；ModuleHost 超阈值（`modulehost.pool.memoryLimitMB`）→ 告警 + **draining 重启该进程**（复用 §20 滚动替换机制，任务无损迁移）。

### 13.4 服务异常处理策略矩阵（Watchdog）

| 异常 | 判定 | 处置（默认，per 模块可配） |
| :--- | :--- | :--- |
| **崩溃退出** | PID 消失/进程组空 | 自动重启：≤3 次 / 10min 窗口 + 指数退避；超限标记 `failed` + 系统通知 + 审计 |
| **僵死无响应** | L3 探活连续失败 | 优雅 stop → 超时强杀进程树 → 重启（数据库类默认改为仅告警，防数据损坏，需用户确认重启） |
| **端口被抢** | 启动绑定失败 | 不重启；告警 + 冲突诊断（占用进程识别，联动 PortKill 工具） |
| **内存膨胀** | RSS 超 `watchdog.*.memoryLimitMB` | 默认仅告警；可选自动重启策略 |
| **日志错误激增** | 错误模式频率突增 | 告警事件 + 日志定位入口 |
| **数据损坏迹象** | 启动失败 + 日志模式匹配 | **禁止自动重启**（防二次损坏）；通知 + 建议动作（备份/修复指引） |
| **磁盘不足** | 数据目录所在卷低于阈值 | 启动前预检拦截 + 告警 |

- 策略声明：`watchdog.<module>.{ enabled, maxRestarts, restartWindowSec, backoffMs, autoRestartOnHang, memoryLimitMB, notify }`。
- **仲裁纪律**：Watchdog 的启停动作**必须经 LifecycleCoordinator 单飞入口**（§12.3）——与用户手动操作、MCP 调用互斥，杜绝「自动重启撞上手动停止」。
- 全部处置动作入审计（§10.8），状态变更经事件总线实时推 UI 角标/托盘/系统通知。

### 13.5 监控数据面

- 指标环形缓冲（内存，默认最近 6h/分钟级粒度）+ 可选 SQLite 落盘历史（`monitoring.history.enabled`）。
- UI **诊断中心**：各进程内存/句柄曲线、服务健康矩阵（探活状态灯）、告警事件流、环境诊断（§8.5）——一个页面完成自助排障。
- MCP 扩展只读工具（候选）：`get_service_health`、`get_process_metrics`——让 AI 客户端也能诊断服务状态（沿用只读默认开放策略）。

---

## 十四、进程模型与 IPC 设计

**进程类型收敛为 4 种（v0.6；进程策略不等于共享进程）**：

| 进程 | 编译 | 职责 | 更新 | 死亡治理 |
| :--- | :--- | :--- | :--- | :--- |
| UI Host `FlyEnv` | Native AOT | UI、微内核、MCP、托盘 | L4 | 转储 + 对账恢复 |
| ModuleHost `flyenv-mh` | AOT（官方包）或 JIT/脚本（扩展） | 全部模块执行 + 探活执行；`engine` 决定拉起方式；默认一扩展一进程 | L2/L3 滚动 | Job/PDEATHSIG + 心跳（捎带指标）+ 熔断；共享进程须通过门禁 |
| Helper `flyenv-helper` | Native AOT <5MB | 特权白名单 | L4 | 令牌吊销即拒服务 |
| Server `flyenv-server` | Native AOT 镜像 | Docker 无头 | 镜像替换 | 容器编排负责 |

IPC：管道/UDS + MessagePack 长度前缀帧；ForkPromise 三态 + `ProtocolHello` + `CapabilityAdvertise`；管道 ACL + 对等签名校验 + Helper 令牌（§10.5）；协议 schema 独立仓库，采用“有限兼容窗口 + 明确废弃期”，不承诺永久兼容。池策略配置化（统一 `modulehost.pool.*` / `modulehost.supervisor.*`，v0.6 由 worker/extension 两套配置合并为一套）。

---

## 十五、特权 Helper 设计

AOT 微二进制（<5MB）、白名单冻结、一次性令牌 + 对等校验、UAC/pkexec/osascript 降级。扩展特权需求仅经 `IPrivilegedTask` 声明式任务提交，逐参数校验；每类特权操作首次需用户授权 + 审计；Helper 无网络栈、无配置读取、无动态加载。白名单涵盖：hosts 写入、定时任务注册、端口授权、证书信任、**shim PATH 一次性写入**（§8.3）。

---

## 十六、MCP Server 设计

官方 `ModelContextProtocol` C# SDK（stdio + HTTP/SSE）；复刻原版 18 工具 + 健康监控只读候选（§13.5）；扩展可贡献工具（沿用信任模型）。HTTP 默认 `127.0.0.1` + Bearer；写工具默认关闭、开启需显式授权；速率限制；凭据裁剪；写操作入审计。P0 必须验证 SDK 的 AOT、传输、取消和错误语义；未通过则 MCP 独立 JIT 进程，不能让 SDK 反向污染 UI Host。

---

## 十七、UI 层设计（Avalonia MVVM）

结构沿用 v0.3。要点：模块视图双源注册；设置页 Schema 自动生成；ViewModel 异常隔离；高频状态合并一帧刷新；**诊断中心页**（§13.5：进程内存曲线、服务健康矩阵、告警流、环境诊断）。映射：Composition API→`[ObservableProperty]`；Pinia→Application 单例；vue-router→编译期路由+扩展动态注册；Element Plus→FluentAvalonia/Semi；Monaco→TKCode.Arc CodeEditor；xterm.js+node-pty→自研终端+ConPTY/UnixPTY。

---

## 十八、平台抽象与差异模型

### 18.1 架构级共享与差异边界

**跨平台完全相同（共享，零条件编译）**：

| 面 | 内容 |
| :--- | :--- |
| 微内核 | 进程编排、IPC 路由、配置中心、环境中心、事件总线、注册表、监控编排、更新协调 |
| 协议与契约 | IPC 协议 schema、扩展协议、MCP 工具、错误码、EnvironmentSnapshot 模型 |
| 模块业务主体 | 版本解析、配置生成（nginx.conf/Caddyfile）、生命周期编排、探活编排 |
| UI | Avalonia 单代码库（View/ViewModel/主题/诊断中心） |
| 扩展体系 | Manifest、四种形态、信任模型 |

**平台差异（仅存在于两处，编译期按 RID 裁剪）**：

| 差异点 | Windows | Linux | macOS | Docker | Android |
| :--- | :--- | :--- | :--- | :--- | :--- |
| 进程管理 | CsWin32 + **Process Group**/Job Object | /proc + kill + 进程组 | proc_pidinfo + killpg | 同 Linux | 受限（仅应用内） |
| 特权机制 | Helper(Admin)/UAC | Helper(setuid)/pkexec | launchd/osascript | 容器内直执 | 无 |
| 定时任务 | 任务计划（COM） | crontab/systemd timer | crontab/launchd | 进程内调度器 | 进程内调度器 |
| 服务驻留 | Windows Service（可选） | systemd unit | launchd plist | 容器主进程 | 前台服务 |
| 停止信号 | GenerateConsoleCtrlEvent/taskkill /T | SIGTERM/SIGKILL | 同 Linux | SIGTERM | — |
| PTY | ConPTY | forkpty | forkpty | forkpty | — |
| 路径规范 | `\`、驱动器、MAX_PATH 长路径处理 | XDG 目录 | ~/Library/Application Support | 镜像内固定 | 应用私有目录 |
| 托盘/通知 | 完整 | AppIndicator 差异 | 完整 | 无 | 无托盘 |
| 环境一次性写入 | HKCU\Environment + WM_SETTINGCHANGE | shell profile 标注区块 | 同 Linux | ENV 注入替代 shim | 仅应用内通道 |
| 凭据库 | DPAPI | libsecret | Keychain | 文件密钥（卷挂载） | Keystore |

**差异表达机制**：接口定义在 Core（如 `IProcessManager`），实现按 `Xxx.Windows.cs / Xxx.Linux.cs / Xxx.macOS.cs` 文件命名约定 + csproj 按 `RuntimeIdentifier` 条件包含——**编译产物只含当前平台实现，无死代码、无运行时 `if (isWindows())` 分支蔓延**（原版 `isWindows()` 散落各处的问题在此根治）。DI 注册同样条件编译：`AddPlatformServices()` 每 RID 一个实现文件。

### 18.2 服务模块的平台差异模型（PlatformProfile）

原版用散落的 `.win` 变体文件（Php.win/Node.win/ServiceStart.win 等）表达平台差异——维护时两处易漂移。本设计将**服务级平台差异收敛为每个模块一份声明式 PlatformProfile**（JSON，经源生成器编入官方模块包；外置扩展随 Manifest 携带）：

```json
{
  "module": "mysql",
  "shared": { "defaultPort": 3306, "healthProbe": { "kind": "mysql-ping" } },
  "platforms": {
    "windows": {
      "package": { "urlTemplate": "https://.../mysql-{ver}-winx64.zip", "sha256Source": "signed-manifest" },
      "binLayout": "bin/mysqld.exe",
      "startTemplate": "mysqld --defaults-file={conf} --console",
      "stopMode": "admin-command",         
      "serviceHost": "process | windows-service",
      "dataDirDefault": "{install}/data",
      "env": { "extraPathSegments": ["bin"] },
      "notes": ["Defender 首次扫描慢启动", "named-pipe 可选"]
    },
    "linux": {
      "package": { "urlTemplate": "https://.../mysql-{ver}-linux-glibc2.28-{arch}.tar.xz", "libcVariants": ["glibc", "musl"] },
      "stopMode": "signal:SIGTERM",
      "serviceHost": "process | systemd",
      "privileges": ["port<1024 需 setcap（仅当端口<1024）"]
    },
    "macos": { "package": { "arch": ["x64", "arm64"] }, "serviceHost": "process | launchd" }
  }
}
```

**差异维度清单**（每个模块 × 每个平台必须完整声明，否则契约测试不通过）：

| 维度 | 说明 |
| :--- | :--- |
| 包获取 | urlTemplate（含 arch/libc 变体）、校验方式、镜像覆盖点 |
| 二进制布局 | 可执行名（`.exe` 后缀）、bin 目录结构、版本号探测命令 |
| 启动/停止 | 命令模板、stopMode（signal / admin-command / service-control） |
| 信号语义 | 平台信号映射表（SIGTERM→ConsoleCtrlEvent 等） |
| 服务驻留 | process / windows-service / systemd / launchd 可选集 |
| 路径默认 | 数据目录、配置目录、日志目录、PID 文件 |
| 权限需求 | 端口<1024、setuid、目录授权 |
| 环境注入 | 模块 PATH 段与私有变量（汇入 §8 L3 层） |
| 探活参数 | 探活类型与端口的平台差异 |
| 平台陷阱 | notes：Defender 扫描、quarantine 属性、glibc/musl 等 |

**平台特有陷阱的架构级对策**：
- **Windows**：MAX_PATH → 长路径感知清单 + 路径规范化；Defender 首扫慢 → 启动超时自适应；无 Unix 信号 → ConsoleCtrlEvent 优雅停机包装。
- **Linux**：**glibc vs musl**（Alpine 容器）→ 安装前 libc 探测，匹配 `libcVariants`；无匹配变体时明确报错而非装错包。
- **macOS**：quarantine 属性 → 解压后统一 `xattr -dr com.apple.quarantine`（对应原版 fix-flyenv-helper 的逻辑内建到安装管线）；universal2 → 优先 arm64/x64 分包，可选 lipo 合并；本地域名 → /etc/resolver（Helper 代写）。
- **Docker**：无 systemd → `serviceHost` 强制 process；libc 由基础镜像决定（chiseled Ubuntu=glibc / Alpine=musl）。
- **Android**：模块白名单，`serviceHost` 仅 process。

模块主体代码只读 `CurrentProfile`（按运行时平台解析出的单份 profile）——**模块逻辑零平台分支**。

### 18.3 平台能力矩阵（模块可见性）

模块/扩展按 `platforms` 元数据自动过滤；容器模式隐藏托盘/hosts/系统定时任务；Android 白名单（语言运行时、工具箱、编辑器类）。Docker：Server Host（Slim + AOT <80MB）+ WASM 复用 ViewModel；ModuleHost 与 Server 同容器多进程；Helper 退化容器内直执。

---

## 十九、Native AOT 适配策略（双轨制）

| 组件 | 轨道 |
| :--- | :--- |
| UI Host / Helper / Server / ModuleHost（dotnet-aot 引擎，官方模块包） | AOT 强制（CI IL2026/IL3050 零警告） |
| ModuleHost（dotnet-jit / process 引擎，外置扩展） | JIT 允许（可选 AOT） |
| 脚本/声明式扩展 | 无编译 |
| MCP Server | 争取 AOT，备选 JIT 进程 |
| Android | 后期专项路线；AOT/Mono 方案须以 Spike 结果为准 |

体积：Helper ≤5MB；ModuleHost（官方包）≤40MB；UI Host ≤60MB；Server 镜像 ≤80MB（并入 §4.4 性能预算统一验收）。

---

## 二十、热更新模型

| 级别 | 对象 | 机制 | 感知 |
| :--- | :--- | :--- | :--- |
| L0 | 配置/**监控与 Watchdog 策略** | 热更管道 | 无感 |
| L1 | 资产（语言包/主题/声明式模块/下载源/**探活模式**） | 原子替换 + 广播 | 无感 |
| L2/L3 | ModuleHost（外置扩展 / 官方模块包） | draining 滚动替换 | 无感 |
| L4 | 核心 | Velopack + 无损重启 | 窗口秒级重开 |

核心洞察：托管服务独立驻留，重启天然无损；Reconciler 对账即恢复。灰度分桶 + 自动回滚。

---

## 二十一、数据持久化设计

| 数据 | 存储 | 说明 |
| :--- | :--- | :--- |
| 分层配置 | 4 个 JSON 文件 | 原子写 + Schema 迁移 |
| 凭据 | CredentialVault | 配置只存引用 |
| 版本缓存/回滚点/**指标历史** | SQLite `state.db` | 指标默认仅内存环形缓冲 |
| 站点/hosts | JSON + 系统 hosts | 幂等写 + 备份 |
| **环境快照/shim 指向** | JSON + shim 目录 | 原子替换（§8.4） |
| 扩展包 | 版本化目录 + current 标记 | L2/L3 |
| 审计/崩溃转储 | 滚动 JSONL / 崩溃目录 | 脱敏 |

兼容迁移：检测旧 PhpWebStudy/FlyEnv 配置目录则沿用。

---

## 二十二、i18n 设计

沿用原版 JSON 资源（25+ 语言）；源生成强类型访问器；语言包 L1 热更；切换广播全部 ModuleHost；错误码 → 文案映射。

---

## 二十三、解决方案结构

```
FlyEnv.NET/
├── FlyEnv.slnx / Directory.Build.props / Directory.Packages.props（CPM + lock）
├── src/
│   ├── FlyEnv.Core/                  # 契约：模块/扩展/环境/监控/配置/错误/并发/事件
│   ├── FlyEnv.Application/           # 微内核 + 应用服务（含 EnvironmentCenter/Monitoring/Watchdog）
│   ├── FlyEnv.Infrastructure/        # 平台适配/IPC/Security/Resilience/Concurrency/Environment/Monitoring
│   ├── FlyEnv.Modules/               # 官方 86 模块（内置扩展包，含探活实现）
│   ├── FlyEnv.Ipc/                   # 版本化协议契约
│   ├── FlyEnv.Extension.Sdk/         # 扩展 SDK（Manifest/协议客户端/基类/IHealthProbe 助手）
│   ├── FlyEnv.Mcp/                   # MCP Server
│   ├── FlyEnv.Ui/                    # Avalonia UI（声明式渲染器/WebView/诊断中心）
│   ├── FlyEnv.Web/                   # Docker WASM 前端
│   ├── FlyEnv.Cli/                   # flyenv CLI（exec/env/shell hook/doctor）
│   ├── FlyEnv.Hosts.Desktop / .Server / ModuleHost / Helper
│   └── FlyEnv.SourceGenerators/      # 注册表/i18n/JSON 上下文/Analyzer
├── extensions/                       # 外置扩展示例
├── assets/
│   ├── shared/                       # 平台无关资产：lang/ themes/ schemas/ declarative-modules/ platform-profiles/
│   └── platform/<rid>/               # 平台资产（win-x64/ linux-x64/ ...）：shim 模板、脚本、预置工具
├── tests/  （Unit / Contract / Integration / E2E / HotUpdate / Chaos / **环境隔离契约** / **PlatformProfile 契约**）
└── build/  （packaging + ci + SBOM + 冗余审计规则）
```

---

## 二十四、编译、分发与 CI/CD

### 24.1 RID 编译矩阵

| 目标 | RID | 产物 |
| :--- | :--- | :--- |
| Windows 桌面 | win-x64 / win-arm64 | MSI + Portable zip |
| Linux 桌面 | linux-x64 / linux-arm64 | DEB / RPM / AppImage |
| macOS 桌面 | osx-x64 / osx-arm64 | DMG（签名+公证），可选 universal2（lipo 合并） |
| 容器 | linux-x64 / linux-arm64 | OCI 镜像（多架构 manifest） |
| Android（后期） | android-arm64 | APK/AAB；具体 AOT 方案以专项 Spike 结果为准 |

每个 RID 独立 `dotnet publish`（Native AOT 本身即 per-RID 编译）：

```bash
dotnet publish src/FlyEnv.Hosts.Desktop -r win-x64 -c Release     # 桌面 AOT
dotnet publish src/FlyEnv.Hosts.Server  -t:PublishContainer       # Docker 镜像
```

### 24.2 资产四分法（零冗余的核心机制）

| 类别 | 内容 | 打包策略 |
| :--- | :--- | :--- |
| **① 核心二进制** | 各 Host/ModuleHost/Helper 的 AOT 产物 + 原生依赖（Skia 等） | **per-RID 产出**，天然只含当前平台 |
| **② 共享资产** | i18n JSON、主题、图标、协议 schema、声明式模块、PlatformProfile | **平台无关，单份**；源目录 `assets/shared/`，每个包原样包含同一份（CI 校验跨包哈希一致） |
| **③ 平台资产** | helper 二进制、shim 模板、ConPTY 依赖、各平台脚本（build-win.ps1/build.sh）、Windows 签名工具 | 源目录约定 `assets/platform/<rid>/`；构建**只拷贝当前 RID 目录**——Windows 包绝不含 `.so`/`.dylib`，Linux 包绝不含 `.exe`/`.dll` 原生依赖 |
| **④ 按需下载资产** | 模块二进制（Nginx/MySQL/PHP…）、大型工具链 | **不进安装包**——FlyEnv 的核心模式即在线安装；安装包因此天然小 |

csproj 侧实现：条件 ItemGroup 按 `$(RuntimeIdentifier)` 包含 `assets/platform/$(RuntimeIdentifier)/**`；共享资产无条件包含一次。**禁止** `assets/platform/**` 全量通配（Analyzer/CI 双重拦截）。

### 24.3 标准包布局（所有平台一致）

```
FlyEnv/
├── flyenv(.exe)              # ① UI Host（per-RID AOT 单文件）
├── flyenv-mh                  # ① ModuleHost（官方模块包，dotnet-aot 引擎）
├── flyenv-helper             # ① 特权 Helper
├── flyenv-cli                # ① CLI
├── lib/                      # ① 原生依赖（SDK 自动按 RID 裁剪）
├── shared/                   # ② 平台无关资产（lang/ themes/ schemas/ declarative-modules/ platform-profiles/）
├── platform/                 # ③ 仅当前平台内容（shim 模板、脚本、预置工具）
│   └── tools/                #   预置精简工具（mkcert 等，仅当前 RID 版本）
└── manifest.json             # 包内容清单（文件名+大小+SHA256，供审计与差分）
```

**预置工具决策**（D22）：mkcert、7z 等小型高频工具按 RID 精简预置（每平台仅一份对应当前 RID 的二进制）；大型/低频工具走按需下载。

### 24.4 包内容冗余审计（CI 强制门禁）

每次构建产出 `manifest.json`，CI 执行规则校验，**任一失败即构建失败**：

| 规则 | 示例 |
| :--- | :--- |
| 平台异物检测 | win 包禁含 `*.so`/`*.dylib`；linux 包禁含 `*.exe`/`*.sys`；osx 包禁含 ELF |
| 目录完整性 | `platform/` 下只允许当前 RID 内容；`assets/platform/<其他rid>` 不出现 |
| 体积阈值 | 各包体积上限（如 Windows MSI < 90MB），超阈值告警→失败 |
| 共享资产一致性 | 各平台包内 `shared/**` 的哈希必须与共享源一致（防重复构建漂移） |
| 重复文件检测 | 包内同哈希文件去重校验（硬链接/单副本） |
| 按需资产泄漏 | 模块二进制（mysqld/nginx 等）不得出现在安装包 |

### 24.5 更新包优化

- **差分更新**：Velopack delta 包（只含变更文件），L4 核心更新下载量最小化。
- **扩展包独立分发**：官方模块包（dotnet-aot ModuleHost 二进制）与官方扩展走扩展通道，不随核心包重复发布。
- manifest.json 支撑增量校验：客户端按哈希只拉取差异文件。

### 24.6 容器镜像分层（零冗余镜像）

```
layer 1: chiseled Ubuntu 基础镜像（glibc，无 shell 极简）
layer 2: shared/ 资产层（平台无关，多架构镜像间复用同一 blob）
layer 3: flyenv-server + flyenv-mh（per-arch AOT 产物）
```
- 多架构 manifest（amd64/arm64）共享 layer 2，registry 去重。
- 目标 <80MB；镜像内容同样过冗余审计（禁含构建工具链、docs、调试符号）。

### 24.7 发布通道与 CI 门禁

双通道：核心（季度级）+ 扩展（随时、灰度）。
CI 门禁：AOT 零警告、ApiCompat、协议契约、Helper 白名单契约、热更演练、并发 Analyzer 零告警、环境零污染契约测试、**包内容冗余审计（§24.4）**、SBOM + 签名。

---

## 二十五、测试策略

| 层 | 框架 | 覆盖 |
| :--- | :--- | :--- |
| 单元 | xUnit + MTP | 领域逻辑、配置/环境合并、Cron、版本解析、错误码 |
| 契约 | xUnit | Helper 白名单、扩展协议、模块接口、MCP、**环境零污染断言** |
| 集成 | Testcontainers | 真实服务生命周期 + **探活/Watchdog 处置** |
| UI | Avalonia.Headless | ViewModel、诊断中心 |
| 热更演练 | 进程编排测试 | L2/L3 滚动、回滚 |
| 故障注入（Chaos） | 自研 | 杀 ModuleHost 验孤儿回收；**杀服务进程验自动重启与退避上限；日志洪流验背压；模拟僵死验探活判定** |
| 快照 | Verify | 配置生成物、shim 生成物 |

---

## 二十六、实施路线图

| 阶段 | 目标 | 交付 |
| :--- | :--- | :--- |
| **P0 微内核**（4-6 周） | 内核冻结面可跑 | 微内核十件套、扩展协议 v1、Extension SDK、声明式运行时、并发基建 + Reconciler、CI+AOT+Analyzer 门禁、Demo（Nginx + 1 声明式扩展端到端） |
| **P1 核心体验**（6-8 周） | 桌面三平台可用 | Avalonia 框架、声明式页面、站点/hosts/SSL、配置热更、**环境中心（shim + 子进程注入）**、i18n、CredentialVault、崩溃转储 |
| **P2 模块批量**（滚动） | 官方扩展包 80% | 批量实现 + 扩展仓库通道 + **各模块 IHealthProbe** |
| **P3 监控自愈**（2-3 周） | 可观测可用 | 指标采集、三层探活、Watchdog 策略矩阵、诊断中心 |
| **P4 热更新**（2-3 周） | L0–L4 全通 | 更新编排、滚动替换、灰度回滚 |
| **P5 AI 与 MCP**（3-4 周） | AI 工作流 | MCP + 扩展工具 + 审计 + 健康工具 |
| **P6 Docker → 打磨 → Android** | 发布就绪 | Server Host、WASM、Shell Hook、工具箱、Chaos 演练、移动端 |

---

## 二十七、风险与权衡

| 风险 | 等级 | 缓解 |
| :--- | :--- | :--- |
| 扩展协议设计失误（冻结面） | 高 | P0 用 3 个真实扩展验证后冻结；协议版本化 |
| 并发缺陷（竞态/死锁/孤儿） | 高 | 结构化并发 + 竞态清单 + Chaos + Analyzer 红线 |
| 扩展安全 / 供应链篡改 | 中 | 信任模型 + 白名单 + 签名 + SBOM |
| **Watchdog 误重启**（探活误判/数据损坏场景） | 中 | 连续 N 次才判定；数据库类默认仅告警；策略 per 模块可配；全量审计 |
| **shim 兼容性**（极端终端/代理软件拦截） | 中 | shim 仅纯转发无依赖；shell hook 为可选增强；环境诊断工具兜底排障 |
| MCP C# SDK AOT 兼容性 | 中 | P0 spike；备选 JIT 进程 |
| 终端控件成熟度 | 中 | 社区评估→自研→WebView+xterm.js 兜底 |
| 热更新状态一致性 | 中 | 回滚点 + draining 配置快照冻结 |
| 86 模块工作量 | 高 | 声明式覆盖长尾；核心 30 手写 |
| 监控采集开销 | 低 | 仅运行中服务建计划；频率分级可配；超周期降频 |
| **平台差异遗漏**（某模块在某平台行为未定义） | 中 | PlatformProfile 契约测试：每模块 × 每目标平台必须完整声明，否则禁止注册（§18.2） |
| **musl/glibc 变体选错**（Alpine 容器装错包） | 中 | 安装前 libc 探测 + `libcVariants` 匹配；无匹配明确报错（§18.2） |
| **包内冗余回流**（后续版本误引入跨平台文件） | 低 | CI 包内容冗余审计门禁（§24.4），规则失败即构建失败 |

---

## 二十八、相对原版的架构改进点

1. 消除 Main↔Renderer IPC。2. if-else 分发链→源生成注册表。3. 字符串标识→强类型 ModuleFlag。4. MCP 元数据单一事实源。5. 手写脚本→测试金字塔+Chaos。6. Go Helper→C# AOT Helper。7. 固定模块集→微内核+四种扩展形态。8. 全量保存配置→四层叠加+热更管道。9. 整包更新→L0–L4 分级热更。10. 静态 UI→声明式页面/Web 面板。11. 威胁模型+凭据 Vault+供应链签名。12. 异常分层+错误码+熔断+对账恢复。13. 事前进程组隔离替代事后找 PID。14. 背压 Channel。15. 结构化并发+确定性关停。
16. **shell 脚本散落的环境逻辑 → EnvironmentSnapshot 五层快照 + shim/hook 双通道，系统零污染有 CI 契约保证**（v0.4）。
17. **执行后打印内存的习惯 → 正式两级监控 + Watchdog 自愈策略矩阵 + 诊断中心**（v0.4）。
18. **`.win` 变体散落表达平台差异 → PlatformProfile 声明式差异模型 + 按 RID 编译期裁剪，模块逻辑零平台分支**（v0.5）。
19. **全量打包 → 资产四分法 + 标准包布局 + 包内容冗余审计 + 差分更新**（v0.5）。
20. **Worker/Extension 双进程模型 → 统一 ModuleHost（一种进程 × 四种引擎），进程类型 5→4**（v0.6）。
21. **配置/环境两套分层机制 → SnapshotCenter 共用 LayeredSnapshot 基元**（v0.6）。

---

## 二十九、架构目标符合性审查（v0.7）

对照五项目标的逐条审查结论：

### 目标 1：架构需要简单 —— ⚠️ 方向符合，待 P0 验证

| 审查项 | 结论与依据 |
| :--- | :--- |
| 进程模型 | 4 种进程类别（UI Host / ModuleHost / Helper / Server Host）；ModuleHost 统一编排，但默认一扩展一进程，避免共享宿主扩大故障半径（§9/§14） |
| 核心概念数 | 微内核（3 组 8 子系统）+ ModuleHost + Helper + 快照 + 扩展协议 + 更新分级——核心心智概念 6 个（§5.1） |
| 模式复用 | 配置与环境共用 LayeredSnapshot；滚动替换复用于扩展更新/内存超限重启/热更新；单飞仲裁统一入口 |
| 默认路径 | declarative 扩展零代码覆盖长尾；只有复杂模块写进程扩展（§9.1） |

### 目标 2：架构需要稳定 —— ⚠️ 设计覆盖充分，待故障注入验证

| 审查项 | 结论与依据 |
| :--- | :--- |
| 核心稳定性 | 微内核冻结面 <15% 代码量、API 版本化、季度发布、ApiCompat 门禁（§5） |
| 故障隔离 | 进程边界隔离 + 崩溃转储 + 启动对账（§11.4/§12.5） |
| 降级完备性 | **降级链总表**（§11.7）：10 类关键能力全部有预定义降级路径，契约测试逐条演练 |
| 数据稳定 | 原子写 + 备份 + 损坏回退默认值，持久化损坏不阻塞启动（§11.7 配置文件行） |

### 目标 3：架构需要高效 —— ⚠️ 有预算目标，尚未证明

| 审查项 | 结论与依据 |
| :--- | :--- |
| 量化预算 | **性能预算表**（§4.4）：冷启动 ≤1.5s、常驻 ≤300MB、IPC p99 ≤5ms、版本切换 ≤200ms 等；需在指定硬件/平台基线完成 Spike 后冻结并纳入 CI |
| 零浪费 | 池化 + 空闲回收（minSize=0）；探活仅对运行中服务；懒加载全面；背压防洪流（§12.4） |
| 分发效率 | 资产四分法零冗余包 + 差分更新（§24） |

### 目标 4：架构需要安全可控 —— ⚠️ 沙箱设计已补充，仍需平台 Spike 验证

| 审查项 | 结论与依据 |
| :--- | :--- |
| 安全 | 威胁模型/信任域、最小权限、供应链签名、凭据 Vault、IPC 对等校验（§10.1–10.7）；S0–S3 沙箱、策略编译、Broker 和 fail-closed（§10.10）已设计，但平台强制能力仍需验证 |
| 可控 | **管控面**（§10.9）：策略锁定、权限撤销、扩展 Kill Switch、MCP 客户端授权与吊销、主体×操作矩阵 |
| 可审计 | 统一审计流 + 查询接口与审计查看页（§10.8） |

### 目标 5：架构需要支持动态拓展 —— ⚠️ 协议方向符合，生态闭环待验证

| 审查项 | 结论与依据 |
| :--- | :--- |
| 拓展形态 | 一种协议四种载体；declarative 低运行时开销（具体开销以基准为准）（§9.1） |
| 拓展生命周期 | 发现→签名校验→握手（版本+依赖解析）→热装卸→滚动替换（§9.3/§20） |
| 依赖管理 | Manifest `dependencies` + 卸载保护（§9.2，v0.6 新增） |
| 拓展面 | 模块/MCP 工具/配置 Schema/UI 页面/下载源/探活/环境注入/主题/语言包（§5.2） |

---

## 附：待 Review 确认的决策点

| # | 决策点 | 建议 | 状态 |
| :--- | :--- | :--- | :--- |
| D1 | UI 框架 | Avalonia UI；先完成三桌面 AOT/控件/终端 Spike | 待 P0 验证 |
| D2 | IPC 协议 | MessagePack 帧 + 版本协商；兼容窗口与 schema 演进策略先落地 | 待 P0 验证 |
| ~~D3~~ | 模块打包 | 微内核 + 内置扩展包 + 外置扩展 | 已反转（v0.2） |
| D4–D8 | MCP 兜底 / Docker 前端 / Velopack / 终端自研 / Helper 白名单 | 维持 | 维持 |
| D9–D12 | 扩展形态 / 信任模型 / UI 动态化 / 核心冻结范围 | v0.2 新增 | 待确认 |
| D13–D16 | 凭据 Vault / 孤儿治理 / 背压策略 / 退出服务策略 | v0.3 新增 | 待确认 |
| **D17** | 外部终端环境方案 | **shim 目录（主）+ shell hook（可选增强）** | **新增，待确认** |
| **D18** | 服务异常默认策略 | 崩溃自动重启≤3 次；数据库僵死默认仅告警 | **新增，待确认** |
| **D19** | 探活分级与默认频率 | L1 5s / L2 15s / L3 60s，连续 3 次失败判定 | **新增，待确认** |
| **D20** | 监控数据留存 | 内存环形缓冲 6h，SQLite 历史可选开启 | 新增（v0.4） |
| **D21** | 平台差异表达 | 适配层 partial class 按 RID 条件编译 + 服务级 PlatformProfile 声明式 | 新增（v0.5） |
| **D22** | 预置工具策略 | 小型高频工具（mkcert/7z）按 RID 精简预置；大型/低频按需下载 | 新增（v0.5） |
| **D23** | 更新包形态 | Velopack 差分包 + manifest.json 增量校验 | 新增（v0.5） |
| **D24** | 进程模型收敛 | **统一 ModuleHost 编排**（engine 四种）；默认一扩展一进程，共享进程需通过门禁 | **新增，待确认（v0.7）** |
| **D25** | 性能预算 | §4.4 预算值（启动 ≤1.5s / 常驻 ≤300MB / IPC p99 ≤5ms 等），先按基线 Spike 验证 | **新增，待确认（v0.7）** |
| **D26** | 管控面范围 | 策略锁定/权限撤销/Kill Switch/MCP 授权管理（§10.9）；Manifest 不等于沙箱 | **新增，待确认（v0.7）** |
| **D27** | 沙箱等级与平台策略 | S0–S3；默认 S1/S2；平台能力不足时 fail-closed；Broker 代替扩展直接访问核心能力（§10.10） | **新增，待 P0/P1 Spike 确认（v0.8）** |

### v0.7 评审结论与 P0 退出条件

本方案**需要改进，已完成本轮修订**。可以进入 P0，但不建议直接批量迁移模块。P0 结束必须同时满足：

1. 在 Windows/Linux/macOS 各完成一个最小 Avalonia 桌面包的发布、启动、升级和崩溃恢复验证。
2. 用一个 AOT ModuleHost、一个 JIT 扩展、一个 declarative 扩展完成 IPC 握手、取消、超时、背压、崩溃和孤儿回收演练。
3. 完成 MCP SDK AOT/JIT 双轨 Spike，并固定传输、鉴权、取消和错误模型。
4. 以基线硬件测出冷启动、常驻内存、IPC p99、日志吞吐；若预算不达标，必须在 P1 前调整模型或预算，不能把失败指标继续标记为“符合”。
5. 对 community/local/script/process 扩展明确“受信代码”产品提示；在未实现 OS 级沙箱前，不得宣传 `permissions` 提供安全隔离。

---

*本文档为架构设计评审稿（v0.7），已完成本轮方案修订；通过 P0 退出条件后再冻结实现细节。*
