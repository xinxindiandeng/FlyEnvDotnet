# FlyEnv.NET 开发文档

> 版本：v1.4
> 日期：2026-08-13
> 依据：[FlyEnv-DotNet-架构设计方案.md](./FlyEnv-DotNet-架构设计方案.md)（v0.8）
> 范围：模块级开发手册——每个模块的**功能、关键变量、关键方法、模块边界**，以及程序设计原则的落地约束
> 配套：[FlyEnvDotnet-开发阶段拆分.md](./FlyEnvDotnet-开发阶段拆分.md)（v2.1）

---

## 修订说明

**v1.3 → v1.4（本次，傻瓜式完成度细化）**：对照《FlyEnv-架构分析报告》原版功能面差距分析，将「要点级」升级为「照着写即可」的规格：
1. **M1 重写**：模块实现五步法模板（M1.0）+ Nginx/MySQL 完整规格示例（M1.1/M1.2）+ 十二类模块实现清单（版本源 app 名 / 版本探测命令与正则 / 启动与探活要点，M1.3）+ 工具型模块规格（Cron/静态 HTTP/系统代理/FTP，M1.4）。
2. **X3 补 MCP 18+1 工具规格表**：逐工具参数/行为/返回/权限级（R 只读 / W 写需授权）。
3. **X4 补工具箱 40+ 规格清单**：按类给出工具与 P12 复用实现方式。
4. **A15 补站点全流程**：创建→hosts→SSL(MkCert)→配置生成→reload→删除，含反向代理与 Cloudflare Tunnel。
5. **新增 X8**（Cron 表达式模块）与工具型模块支撑。
6. 剩余待细化（下一轮）：UI 模块视图逐模块映射清单、MCP 审计 UI、终端控件交互规格。

**v1.2 → v1.3**：对齐架构 v0.8——增加 S0–S3 沙箱等级、SandboxPolicy 编译、平台能力报告、Broker、fail-closed 和越权测试；Manifest 权限字段是请求元数据，不构成跨平台沙箱。

**v1.1 → v1.2**：软件包链路（IPackageSource/OneEnvSource/包标识）、路径配置（paths.logs/downloads/modules）、A16 重定义为软件包管理、开发顺序调整（阶段拆分 v2.1：P0 框架/Spike → P1 下载程序 → P2 软件交付 → P3 服务使用 → …）。

---

## 〇、文档说明

### 0.1 符号与约定

| 记号 | 含义 |
| :--- | :--- |
| `C1.2` | 模块编号：层（C=Core / A=Application / I=Infrastructure / M=Modules / X=扩展生态 / H=Hosts）+ 序号 |
| 【变量】 | 模块公开/关键状态，标注线程安全要求（`无锁`=不可变快照、`锁`=需锁、`登记制`=受 BackgroundTaskRegistry 约束） |
| 【方法】 | 公共/关键方法签名；`async` 表示异步；`(ct)` 表示携带 CancellationToken |
| 【边界】 | 依赖方向、不变量、职责边界、错误行为 |
| 🔒 | 设计原则落地点（见 §1.3 原则编号 P1–P11） |

### 0.2 依赖规则（全局硬约束）

```
Hosts（H） → Application（A） → Core（C）
        ↘      Infrastructure（I） ↗
Modules（M） → Core 契约（C1/C2） + Infrastructure（I1/I11）
X（协议/SDK/MCP/UI/Cli） → Core + Ipc
```
- **依赖方向唯一**：任何模块不得反向引用上层；Core 不得依赖任何具体实现。
- **端口/适配器**：Core 只定义接口（Port），Infrastructure 实现（Adapter），Application 经 DI 装配。
- **源码生成器唯一事实源**：模块注册、i18n key、JSON 上下文、Analyzer 红线均来自 `X7`，禁止手写重复清单。

---

## 一、总体开发模型

### 1.1 分层与模块编号

| 层 | 前缀 | 模块 |
| :--- | :--- | :--- |
| 领域层 | C | C1 模块契约 / C2 扩展契约 / C3 快照模型 / C4 监控模型 / C5 错误模型 / C6 并发契约 / C7 领域事件 / C8 平台抽象 / C9 领域值对象 |
| 应用层（微内核） | A | A1 进程编排 / A2 IPC 路由 / A3 生命周期协调 / A4 快照中心 / A5 事件总线 / A6 注册表 / A7 监控编排 / A8 更新编排 / A9 日志审计崩溃 / A10 模块宿主管理 / A11 运行态追踪与对账 / A12 看门狗 / A13 管控策略 / A14 后台任务登记 / A15 站点管理 / A16 下载管理 / A17 语言协调 / A18 托盘与启动组 |
| 基础设施层 | I | I1 命令执行 / I2 终端 PTY / I3 平台适配 / I4 安全 / I5 环境 / I6 监控采集 / I7 韧性 / I8 并发实现 / I9 IPC 传输 / I10 存储 / I11 网络与压缩 |
| 模块层 | M | M0 模块开发模板 / M1 官方模块分类 |
| 扩展生态 | X | X1 IPC 协议包 / X2 扩展 SDK / X3 MCP / X4 UI / X5 Web / X6 CLI / X7 源码生成器与 Analyzer |
| 宿主 | H | H1 桌面宿主 / H2 服务器宿主 / H3 模块宿主 / H4 特权 Helper / H5 Android 宿主（预留） |

### 1.2 程序设计原则 → 落地约束（🔒 编号贯穿全文）

| 编号 | 原则 | 落地约束（本工程强制执行） |
| :--- | :--- | :--- |
| P1 | 单一职责 | 每个模块一个职责主题（名称即职责）；模块节明确「不做什么」 |
| P2 | 开闭原则 | 一切可变行为经扩展点（§C2）或配置 Schema，禁止改核心加分支 |
| P3 | 里氏替换 | 模块实现必须满足 `IModule` 契约测试；契约测试随 SDK 发布 |
| P4 | 接口隔离 | 贡献接口细分为 `IUi/IMcpTool/IConfigSchema/IHealthProbe/IEnvironment`，禁止聚合大接口 |
| P5 | 依赖倒置 | Core 零依赖；Application 依赖 Core；Infrastructure 实现 Core 端口 |
| P6 | 组合优于继承 | 模块用 `ServiceModuleBase` 组合基础设施，不用深继承链（≤2 层） |
| P7 | 单一事实源 | 注册/元数据/i18n key 由 `X7` 源生成，杜绝手写重复清单 |
| P8 | 不可变快照 | 配置/环境状态一律不可变快照 + CAS 替换，读无锁（§A4） |
| P9 | 显式失败 | 每个外部交互声明重试/降级/对账路径（见架构 §11.7 降级链） |
| P10 | 结构化并发 | 禁裸线程/fire-and-forget；竞态仲裁走 A3 单飞；后台任务登记 A14 |
| P11 | 最少知识 | 模块只经「注册表+事件+快照」协作，禁止直接持有兄弟模块实例 |

### 1.3 横切约定（所有模块遵守）

| 横切面 | 约定 |
| :--- | :--- |
| 错误 | 业务异常转 `OperationResult`；基础设施异常挂 `ErrorEnvelope`；禁止跨模块裸抛第三方异常（§C5） |
| 取消 | 一切异步公共方法携带 `CancellationToken`；禁吞 `OperationCanceledException` |
| 日志 | 经 `ILogger` 结构化输出；敏感值过脱敏过滤器 |
| 审计 | 特权/MCP 写/Watchdog 动作/扩展装卸 必须写审计流（§A9） |
| 快照广播 | 状态变更事件携带版本号，消费方按版本去重（§A4/A5） |

---

## 二、领域层模块（FlyEnv.Core）——零依赖

### C1 模块契约

**功能**：定义模块/服务/安装/数据库四类契约与强类型标识，供 Worker 模块、MCP 元数据、UI 目录共用。

【变量】
- `ModuleFlag`：`readonly record struct`，源生成官方模块及扩展标识（初始目标 86+，数量不得作为架构完成度替代）
- `ModuleCategory`：枚举（16 类，对应架构 §9.5 分类）
- 契约接口为纯抽象，无状态

【方法】
```csharp
public interface IModule {
    ModuleFlag Flag { get; }
    IReadOnlyList<PlatformId> SupportedPlatforms { get; }   // 对应 PlatformProfile
    IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version);
    IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version);
}
public interface IServiceModule : IModule {
    IAsyncEnumerable<OperationEvent> StartAsync(SoftInstalled version, StartContext ctx, CancellationToken ct);
    IAsyncEnumerable<OperationEvent> StopAsync(SoftInstalled version, CancellationToken ct);
}
public interface IInstallableModule : IModule {
    IAsyncEnumerable<OnlineVersionItem> FetchOnlineVersionsAsync(CancellationToken ct);
    IAsyncEnumerable<OperationEvent> InstallAsync(string version, CancellationToken ct);
}
public interface IDatabaseModule : IServiceModule { DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v); }
```

【边界】
- 依赖：无（BclOnly）；🔒P5/P1
- 不变量：`ModuleFlag` 唯一且不可变；接口方法不得同步阻塞
- 职责边界：**不包含**任何平台 API、文件访问、进程操作
- 错误行为：`GetConfigFiles/GetLogFiles` 只返回路径不读内容（供 MCP 按需读）

### C2 扩展契约

**功能**：外置扩展贡献面（模块/MCP 工具/配置 Schema/UI/探活/环境/下载源/主题/语言包）与 Manifest 模型。

【变量】
- `ExtensionManifest`（record）：id/version/engine/requires/dependencies/capabilities/platforms/permissions/contributes
- `TrustLevel`：official / community / local

【方法】
```csharp
public interface IMcpToolContribution { IEnumerable<McpToolSpec> GetTools(); }
public interface IConfigSchemaContribution { IEnumerable<ConfigSchema> GetSchemas(); }
public interface IUiContribution { UiContributionDescriptor Describe(); }  // declarative-page | web-panel
public interface IHealthProbe { Task<ProbeResult> ProbeAsync(SoftInstalled v, ProbeOptions o, CancellationToken ct); }
public interface IEnvironmentContribution { IEnumerable<EnvDiff> GetEnvDiffs(PlatformId p); }

// —— 软件包下载源（v1.1 新增，替代旧 IDownloadSource）——
public interface IPackageSource {
    string SourceId { get; }                                  // "builtin.one-env" | "custom.<name>"
    Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery q, CancellationToken ct);
    Uri? ResolveUrl(PackageIdentity id);                      // 返回 null = 交由上层源（failover）
}
public enum PackageSourceKind { Api, UrlTemplate, ManifestFile, LocalDir } // 自定义源形态
```

> **内置源（对接原版接口，P0 即固化）**：`OneEnvSource` 复刻原版 `Base._fetchOnlineVersion`——POST `https://api.one-env.com/api/version/fetch`，请求体 `{ app, os: 'win'|'mac'|'linux', arch: 'x86'|'arm' }`，响应 `data: OnlineVersionItem[]`（每项 `{ url, version, mVersion }`）。若官方接口不可用/为扩展预留，`FetchVersionsAsync` 返回空并触发自定义源。

> **自定义源（扩展点，配置驱动）**：扩展可通过 `IPackageSource` 贡献；亦支持纯配置声明：
> ```json
> { "sources": {
>     "mysql": { "kind": "UrlTemplate",
>                "template": "https://mirror.example.com/{app}/{os}/{arch}/{version}/mysql-{version}-{os}{arch}.zip",
>                "versions": ["8.0.40", "8.4.5"] } } }
> ```
> 模板标识占位符：`{app}` `{os}` `{arch}` `{libc}` `{version}`——标识由 `PackageIdentity` 提供（见 C9）。

【边界】
- 🔒P4（细粒度接口）/P2
- 不变量：扩展永不进入核心进程地址空间；默认一扩展一 ModuleHost 进程；只有通过故障注入、资源上限和 AOT/JIT 基准门禁的官方扩展才允许共享进程；`dependencies` 握手时解析（缺失拒绝加载）
- 职责边界：Manifest 解析归 I3 安全（签名）与 A10（握手）协同，Core 只持模型
- 错误行为：权限不足的能力自动摘除（重握手）；`permissions` 仅表示请求/策略输入，不承诺跨平台 OS 沙箱

### C3 快照模型（LayeredSnapshot 基元）

**功能**：配置与环境共用的「分层不可变快照」基元。

【变量】
- `SnapshotLayer`（`IReadOnlyDictionary<string,string>`，仅存 diff）
- `SnapshotHandle`（不可变 + `Version` 号，CAS 载体）

【方法】
```csharp
public sealed class LayeredSnapshot {
    public static LayeredSnapshot Compose(IReadOnlyList<SnapshotLayer> layers, IReadOnlyDictionary<string,string>? mergeOverrides);
    public SnapshotHandle Current { get; }                    // 无锁读
    public bool TryPublish(SnapshotHandle next);              // CAS：CompareExchange
    public SnapshotChangeSet Diff(SnapshotHandle old, SnapshotHandle next); // 仅热更 key 生效
}
public sealed record SnapshotChangeSet(long Version, IReadOnlyDictionary<string,string> Applied, IReadOnlyList<string> RequiresRestart);
```

【边界】
- 🔒P8；读无锁（不可变），写 CAS，禁止内部可变字段
- 不变量：任一 `SnapshotHandle` 一经发布不可变
- 职责边界：**不**定义业务 key 语义（由 A4 注册 Schema）；**不**触碰文件系统（经 I10）
- 错误行为：单层损坏跳过该层 + 告警，退回上层（架构 §11.7）

### C4 监控模型

**功能**：探活/健康状态/Watchdog 策略/告警事件的结构化定义。

【变量】
- `ProbeLevel`：Process / Port / Protocol（L1/L2/L3）
- `WatchdogPolicy`：enabled/maxRestarts/restartWindowSec/backoffMs/autoRestartOnHang/memoryLimitMB/notify

【方法】
```csharp
public sealed record ProbeResult(ProbeLevel Level, bool Ok, string? Detail, TimeSpan Latency);
public enum ServiceHealth { Unknown, Healthy, Degraded, Failed }
public sealed record ServiceMetrics(long RssBytes, double CpuPercent, long Handles, DateTimeOffset SampledAt);
public sealed record AlertEvent(string Id, string Source, string Severity, string Code, string Message, DateTimeOffset At);
```

【边界】
- 🔒P1（只建模，不采集——采集在 I6/A7）
- 不变量：`ProbeResult` 幂等可重试；`WatchdogPolicy` 校验（maxRestarts ≥ 0）
- 职责边界：不包含定时逻辑、不包含进程 API

### C5 错误模型

**功能**：异常分层与统一错误码。

【变量】
- `ErrorCode`：`{域}.{模块}.{编号}`（如 `MODULE.NGINX.1001`）
- `ErrorEnvelope`：code/message/retryable/details/stackTrace?（stack 仅开发模式）

【方法】
```csharp
public abstract class FlyEnvException : Exception { public ErrorCode Code { get; } public bool Retryable { get; } }
public sealed class DomainException : FlyEnvException { }        // 转 OperationResult，不抛
public sealed class InfrastructureException : FlyEnvException { } // 挂原始异常，走重试策略
public static class Errors {
    public static ErrorEnvelope ToEnvelope(FlyEnvException e, bool includeStack);
    public static OperationResult<T> Ok<T>(T value);
    public static OperationResult<T> Fail<T>(ErrorCode code, string message);
}
```

【边界】
- 🔒P9；禁止跨进程裸抛第三方异常（I9 序列化前统一转换）
- 不变量：`retryable=true` 仅限幂等命令；错误码全局唯一（源生成校验）
- 职责边界：不包含文案（i18n 映射在 X4/UI 侧）

### C6 并发契约

**功能**：后台任务登记、操作上下文（trace id）、KeyedLock 接口。

【变量】
- `OperationContext`（AsyncLocal）：traceId/操作名/来源主体（UI/MCP/扩展/Watchdog/定时）

【方法】
```csharp
public interface IBackgroundTaskRegistry {
    Task RunTrackedAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct);
    ValueTask CancelAllAsync(); Task WaitAllAsync(TimeSpan timeout);
}
public interface IKeyedLock {
    ValueTask<IDisposable> AcquireAsync(string key, CancellationToken ct); // 模块级单飞
}
```

【边界】
- 🔒P10；Analyzer（X7）强制：未登记 Task / `.Result` / 裸 `Thread` 编译报错
- 不变量：`OperationContext` 随 AsyncLocal 沿调用链传播，跨进程经 I9 传递

### C7 领域事件

**功能**：进程内/跨进程事件负载定义。

【变量】
- 事件类型：`ServiceStatusChanged` / `ConfigChanged(Version)` / `EnvSnapshotChanged(Version)` / `ExtensionStateChanged` / `ServiceAlerted(AlertEvent)` / `OperationProgress`

【方法】
```csharp
public interface IEventSink<T> { ValueTask PublishAsync(T e, CancellationToken ct); }
public interface IEventSubscription<T> { IDisposable Subscribe(IEventHandler<T> h); } // Channel 有界背压
```

【边界】
- 🔒P11（模块间只经事件协作）；事件负载必须可序列化（跨进程转发）
- 不变量：`ConfigChanged/EnvSnapshotChanged` 必须携带版本号

### C8 平台抽象

**功能**：平台标识与能力探测。

【变量】
- `PlatformId`：Windows / Linux / macOS / Docker / Android
- `PlatformCapabilities`：Tray/Hosts/SystemService/ScheduledTask/PrivilegedPort/PTY

【方法】
```csharp
public interface IPlatformInfo {
    PlatformId Current { get; } PlatformCapabilities Capabilities { get; }
    string LibcVariant { get; }                    // glibc | musl（§18.2 决策依据）
    bool IsRunningInContainer { get; }
}
```

【边界】
- 🔒P5；实现仅在 I3（每 RID 一份）
- 不变量：能力探测结果启动时缓存，会话内不变

### C9 领域值对象

**功能**：站点/执行/更新/环境的纯值对象。

【变量】
- `Site`（record）：name/alias/root/type/phpVersion/ssl(useSsl/autoSsl/cert/key)/ports/rewrite/reverseProxy[]
- `SoftInstalled`：version/bin/path/enabled
- `OnlineVersionItem`（**对齐原版接口**）：url/version/mVersion（可选 sha256/arch/libcVariants——由源补充）
- **`PackageIdentity`（v1.1 新增）**：`(app, os, arch, libc, version)` 五元组——下载地址与软件包的唯一标识；URL 模板占位符的取值来源
- **`PackageQuery`**：app/os/arch/libc（查版本列表用的标识）
- **`PackageSpec`**：identity + { url, sha256, zipPath, extractDir, bin, state: downloading|downloaded|installed }（对应原版 row 对象：appDir/zip/bin/downloaded/installed/name/url/version/mVersion）
- `UpdateRing`：stable/beta/nightly；`RollbackPoint`：版本+时间+原因
- `FileRef`：name/path/exists（MCP 用）

【方法】
- 均为 record，含 `With*` 复制方法；无行为方法（贫血模型 + 领域服务在 A 层）

【边界】
- 🔒P1/P8；所有值对象不可变；JSON 序列化上下文由 X7 生成

---

## 三、应用层模块（FlyEnv.Application）——微内核

> 共同边界（所有 A 模块）：不直接触碰文件系统/进程/网络（经 I 层）；不持有兄弟模块实例（经 A6 注册表 + A5 事件）；公共方法异步且携带 ct。

### A1 进程编排（ProcessOrchestrator）

**功能**：ModuleHost / Helper 的拉起、心跳、回收、孤儿治理、限额。

【变量】
- `HostRegistry`（登记制）：hostId → { process, engine, trust, heartbeatAt, metrics }
- 配置：`modulehost.pool.*`（minSize/maxSize/idleTimeoutMs/memoryLimitMB）、`modulehost.supervisor.*`（heartbeatMs/restartPolicy/drainingTimeoutMs）

【方法】
```csharp
HostId SpawnModuleHost(ModuleHostSpec spec, EnvironmentSnapshot env, CancellationToken ct); // spec: engine/trust/entry
Task DrainAsync(HostId id, TimeSpan timeout);            // 拒新任务→等在途→退出
Task ForceKillTreeAsync(HostId id);                      // Job Object / PDEATHSIG 兜底
void RegisterHeartbeat(HostId id, HeartbeatFrame frame); // 心跳捎带指标（复用 A5 事件给 A7）
Task CleanupOrphansAsync();                              // 启动清扫：命令行指纹复用或终止
```

【边界】
- 🔒P1/P10；依赖：C6/A14（登记后台任务）、I3（进程 API）、C8
- 不变量：一个 ModuleHost 至多对应一个 Job Object；孤儿回收不触碰「有意驻留」的托管服务
- 职责边界：**不**执行模块命令（A10 负责路由）；**不**判定健康（A7/A12）
- 错误行为：心跳超时 → 死亡检测 → 按 restartPolicy 重启或终止；重启计入 Watchdog 配额

### A2 IPC 路由（IpcRouter）

**功能**：命名管道/UDS 传输管理、消息路由、协议版本协商、连接鉴权。

【变量】
- `ProtocolVersion`（协商结果，per-connection）
- `ConnectionTable`（锁）：connId → { peerIdentity, capabilities, trust }

【方法】
```csharp
Task<IpcConnection> AcceptAsync();                       // 服务端：ACL+对等校验(§I4)
Task<InvocationResult> CallAsync<T>(HostId target, string op, T arg, CancellationToken ct);
IAsyncEnumerable<T> StreamAsync<T>(HostId target, string op, ...);   // 日志/进度流
Task BroadcastAsync<T>(string op, T payload, IReadOnlySet<HostId>? scope); // 事件/快照广播
```

【边界】
- 🔒P5/P2（协议版本化，向后兼容）；依赖：C5（错误帧）、I9（传输实现）
- 不变量：协议 schema 独立仓库、破坏变更升主版本、旧协议适配层保留一个主版本周期
- 职责边界：只做路由与鉴权，不解释业务消息
- 错误行为：对等校验失败拒绝连接；握手版本不兼容 → 明确错误码 `IPC.HANDSHAKE.*`

### A3 生命周期协调（LifecycleCoordinator）

**功能**：服务启停的**唯一仲裁入口**——UI/MCP/托盘/定时/Watchdog 五来源全部经此，模块级单飞。

【变量】
- `ModuleQueues`（KeyedLock per ModuleFlag）：串行化同模块操作
- `OperationLedger`（登记制）：进行中操作（来源主体/快照/阶段，供崩溃恢复）

【方法】
```csharp
Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct);
Task<OperationResult> StopAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct);
Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct);
bool IsBusy(ModuleFlag flag); IReadOnlyList<OperationSnapshot> ActiveOperations(); // 诊断
```

【边界】
- 🔒P10/P11；依赖：C1/C6/A14；执行转发 A10 → I1
- 不变量：同模块并发启停被单飞拒绝/排队；状态变更发布 `ServiceStatusChanged`（带来源）
- 职责边界：**不**包含重试策略（I7）；**不**直接 spawn 进程
- 错误行为：非幂等操作失败不自动重试，上报真实状态

### A4 快照中心（SnapshotCenter）

**功能**：配置（§架构7）+ 环境（§架构8）的统一快照服务——LayeredSnapshot 的两个实例。

【变量】
- `ConfigSnapshot` / `EnvSnapshot`（SnapshotHandle，无锁读）
- `SchemaRegistry`：key → ConfigSchema（含 locked 标记，§A13）
- `ShimState`：module → { currentVersion, targetPath }（指向文件）

【方法】
```csharp
T Get<T>(string key);                                    // 快照反序列化（X7 JSON 上下文）
Task<ConfigChangeSet> UpdateAsync(string layer, IReadOnlyDictionary<string,string> changes, CancellationToken ct);
                                                          // Validate→Diff→Apply(CAS)→Broadcast→Persist(I10)→Rollback
EnvironmentSnapshot ComposeEnv(ProjectContext? project); // L1..L5 五层（架构 §8.2）
Task SwitchModuleVersionAsync(ModuleFlag flag, string version, CancellationToken ct); // CAS+shim 原子替换+广播
string ResolveEffectivePath(string command);             // 环境诊断：解析链
```

【边界】
- 🔒P8/P2；依赖：C3/C7/I10/I5（shim）
- 不变量：读无锁；发布必须 CAS；广播事件携带版本号（消费方去重）
- 职责边界：**不**解释业务 key；**不**直接写文件（I10）
- 错误行为：Schema 失败回退上一快照；单层损坏跳过该层（§11.7）

### A5 事件总线（EventBus）

**功能**：有界 Channel 广播（进程内），跨进程转发经 A2。

【变量】
- `ChannelRegistry`：eventType → BoundedChannel（capacity 默认 4096，策略 DropOldest/Wait 按事件类型配置）
- 配置：`eventbus.*.capacity / .overflowPolicy`

【方法】
```csharp
Task PublishAsync<T>(T e, CancellationToken ct);
IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler, string? keyPrefix = null); // 按 key 前缀订阅
```

【边界】
- 🔒P11/P10；不变量：不阻塞发布方（背压策略可配）；高频状态事件 coalesce 由 A7 负责
- 职责边界：只做分发，不解释事件语义

### A6 注册表（Registry）

**功能**：模块/扩展/工具/配置 Schema/UI 目录的单一注册中心。

【变量】
- `ModuleCatalog`（锁）：flag → ModuleDescriptor（实现/分类/平台/探活/环境贡献/MCP 元数据）
- `ExtensionCatalog`：extensionId → ExtensionInstance（trust/engine/能力集）
- `UiCatalog`：route → viewModel（源生成 + 扩展动态）

【方法】
```csharp
ModuleDescriptor? ResolveModule(ModuleFlag flag, PlatformId p);   // 平台过滤 + 开关过滤
bool TryRegisterExtension(ExtensionInstance ext); void UnregisterExtension(string id); // 权限撤销联动
IReadOnlyList<ModuleFlag> LifecycleFlags(); IReadOnlyList<ModuleFlag> QueryableFlags(); // MCP 元数据单一来源
```

【边界】
- 🔒P7（源生成 + 扩展注册，单一事实源）/P11
- 不变量：同 flag 不允许重复注册（构建期源生成冲突即失败）
- 职责边界：只登记，不执行；卸载动作归 A10（draining）

### A7 监控编排（MonitoringOrchestrator）

**功能**：指标调度聚合、告警路由、诊断数据面。

【变量】
- `ProbePlans`（登记制）：仅对运行中服务建计划（频率 L1 5s/L2 15s/L3 60s，配置化）
- `MetricsRing`：最近 6h 环形缓冲（I6 写入，本模块聚合）
- `AlertSink`：告警事件 → A5 广播 + 审计

【方法】
```csharp
Task ScheduleProbesAsync(IEnumerable<RunningService> services, CancellationToken ct); // PeriodicTimer 驱动
Task<ServiceHealth> AggregateHealthAsync(ModuleFlag flag);      // 三层探活合并判定
Task<DiagnosticsReport> BuildReportAsync(CancellationToken ct); // 诊断中心数据面
```

【边界】
- 🔒P1；依赖：C4/A5/I6；探活执行在 ModuleHost（A10 路由），Host 只聚合
- 不变量：采集超周期自动降频；服务未运行零开销
- 职责边界：**不**做处置（A12）；**不**持久化（可选历史在 I10）

### A8 更新编排（UpdateOrchestrator）

**功能**：L0–L4 分级更新调度、通道、灰度、回滚点。

【变量】
- `ReleaseChannel`（stable/beta/nightly）、`RollbackStore`（最近 2 个版本包）
- 配置：`updates.channel / rolloutPercentage`

【方法】
```csharp
Task ApplyL0Async(ConfigChangeSet cs, CancellationToken ct);       // 快照热更（经 A4）
Task ApplyL1Async(AssetPackage pkg, CancellationToken ct);         // 语言包/主题/声明式模块原子替换
Task ApplyL2L3Async(ExtensionPackage pkg, CancellationToken ct);   // draining 滚动替换
Task ApplyL4Async(CorePackage pkg, CancellationToken ct);          // Velopack 安装→无损重启
Task RollbackAsync(UpdateRing ring, CancellationToken ct);
```

【边界】
- 🔒P2/P9；依赖：A10/A4/I7（重试）/I10（包存储）
- 不变量：L2/L3 失败保留旧实例并自动回滚；更新期间配置快照冻结（draining）
- 职责边界：**不**负责下载（A16）；**不**校验签名（I3）

### A9 日志/审计/崩溃（Logger、Audit、CrashReporter）

**功能**：结构化日志、审计流、minidump 采集与上报提示。

【变量】
- `AuditLog`：JSONL 滚动（含主体/时间/结果/脱敏）
- `CrashDir`：minidump + 环境清单（版本/OS/活动操作列表）

【方法】
```csharp
void Info/Warn/Error(string message, object? context);        // 经 ILogger + 脱敏过滤器
Task RecordAuditAsync(AuditEntry e, CancellationToken ct);    // 特权/MCP写/Watchdog/扩展装卸/配置热更/凭据访问
IQueryable<AuditEntry> QueryAudit(AuditFilter f);             // 诊断中心审计查看页
void CaptureCrash(Exception e, string context);               // 三层兜底调用
```

【边界】
- 🔒P9；依赖：C5/I10（存储）
- 不变量：日志不含凭据明文（脱敏过滤器先行）；审计不可静默丢失（Wait 背压）
- 职责边界：**不**决定告警（A7）；**不**处置崩溃后的重启（A1）

### A10 模块宿主管理（ModuleHostManager）

**功能**：官方模块包与外置扩展的统一宿主管理——发现、握手、装卸、路由执行。

【变量】
- `HostSessions`（登记制）：hostId → { manifest, trust, capabilities, protocolVersion, envVersion }
- `EngineLoaders`：engine → IHostLauncher（dotnet-aot/dotnet-jit/script/declarative 四种）

【方法】
```csharp
Task<HostId> LoadExtensionAsync(ExtensionManifest manifest, TrustLevel trust, CancellationToken ct);
                                                 // 扫描→签名校验(I3)→权限审查→拉起(A1)→握手(协议+依赖解析)
Task UnloadAsync(HostId id, bool revokePermissions, CancellationToken ct); // draining + 注册表摘除
Task<InvocationResult> ExecuteAsync(ModuleFlag flag, string op, object[] args, IProgress<string>? log, ct);
```

【边界】
- 🔒P2/P6（引擎加载器组合式）；依赖：A1/A2/A6/C2/I3（签名）
- 不变量：扩展永不进核心地址空间；握手时 `dependencies` 解析失败拒绝加载
- 职责边界：**不**做业务命令（M 层）；**不**判定健康（A7）
- 错误行为：连续失败熔断（I7）→ 禁用并通知

### A11 运行态追踪与对账（ServiceRuntimeTracker + Reconciler）

**功能**：PID/端口权威状态；启动对账引擎。

【变量】
- `RuntimeState`（ConcurrentDictionary + 版本号）：flag/version → { pid, ports, startedAt, health }
- `RegistrationJournal`（SQLite）：上次会话登记快照

【方法】
```csharp
Task AdoptAsync(ModuleFlag flag, string version, PidInfo pid, CancellationToken ct); // 启动登记
Task<RuntimeState> SnapshotAsync(CancellationToken ct);
Task<ReconcileReport> ReconcileAsync(CancellationToken ct);
   // 登记的 PID 是否存活？端口被谁占用？PID 文件与实际一致？shim 指向有效？数据目录完整？
```

【边界】
- 🔒P9（真实状态在 OS，应用状态只是缓存）；依赖：C1/C7/I10
- 不变量：状态写入以 Worker/ModuleHost 上报为准，UI 不做权威
- 职责边界：**不**触发重启（A12）；**不**扫描进程（I1）

### A12 看门狗（WatchdogService）

**功能**：服务异常判定与分级处置，动作经 A3 仲裁。

【变量】
- `PolicyMap`：module → WatchdogPolicy（配置化 `watchdog.<module>.*`）
- `FailureLedger`：连续失败计数 / 重启配额（窗口 10min，≤3 次）

【方法】
```csharp
Task OnProbeFailedAsync(ModuleFlag flag, ProbeResult r, CancellationToken ct); // 连续 N 次才判定
Task OnProcessExitedAsync(ModuleFlag flag, ExitInfo info, CancellationToken ct); // 崩溃/退出
Task<WatchdogDecision> DecideAsync(ModuleFlag flag, FailureKind kind, CancellationToken ct);
   // 处置：自动重启(退避) | 仅告警 | 标记 failed(超限) | 禁自动重启(数据损坏迹象)
```

【边界】
- 🔒P9/P10（动作必走 A3 单飞，防「自动重启撞上手动停止」）；依赖：A3/A7/A9/C4
- 不变量：数据库类默认 `autoRestartOnHang=false`（防二次损坏）；重启后事件广播 UI
- 职责边界：**不**直接 spawn 进程；**不**探活（A7）

### A13 管控策略（PolicyManager）

**功能**：安全「可控」面——策略锁定/权限撤销/Kill Switch/MCP 授权管理/主体×操作矩阵。

【变量】
- `LockedKeys`（系统层配置标记）：locked key 禁止用户/项目层覆盖
- `GrantTable`：subject（扩展/MCP 客户端）→ 授权操作集
- `KillSwitchState`：禁用的扩展集合（系统层持久化）

【方法】
```csharp
bool IsAllowed(OperationSubject subject, SensitiveOp op);   // 主体×操作矩阵裁决
Task RevokePermissionsAsync(string extensionId, IEnumerable<string> perms, CancellationToken ct); // 触发重握手
Task SetKillSwitchAsync(string? extensionId, bool disabled, CancellationToken ct);
Task RegisterMcpClientAsync(McpClientId id, McpScope scope, CancellationToken ct);
Task RevokeMcpClientAsync(McpClientId id, CancellationToken ct);
```

【边界】
- 🔒P9/P2；依赖：A4（locked 配置）/A10（吊销联动）/A9（审计）
- 不变量：矩阵默认「拒绝」；吊销/禁用状态入系统层配置，重启后仍生效
- 职责边界：只裁决与登记，**不**执行操作

### A14 后台任务登记（BackgroundTaskRegistry）

**功能**：进程内全部后台任务登记/取消/等待/超时强退（实现 C6 契约）。

【变量】
- `TrackedTasks`（登记制）：name → { task, operationContext, startedAt }

【方法】
```csharp
Task RunTrackedAsync(string name, Func<CancellationToken,Task> work, ct); // 实现 C6
ValueTask CancelAllAsync(); Task WaitAllAsync(TimeSpan timeout); // 关停流程：CancelAll→AwaitAll(5s)→强退
```

【边界】
- 🔒P10；Analyzer（X7）强制登记
- 不变量：关停时未完成项记录到日志后继续；不允许未登记后台任务存活

### A15 站点管理（SiteManager）

**功能**：站点 CRUD、hosts 写入（幂等+备份）、Web 服务器配置重载。

【变量】
- `Sites`（无锁快照列表，C9 Site）
- `HostsJournal`：写入前后备份

【方法】
```csharp
// 实现见 src/FlyEnv.Application/Sites/{ISiteAdmin,SiteCoordinator}.cs（UI 与 CLI 共用同一管理面）
Task<OperationResult> CreateSiteAsync(SiteSpec site, CancellationToken ct, bool skipHosts = false);
Task<OperationResult> UpdateSiteAsync(string originalName, Func<SiteSpec, SiteSpec> mutate, CancellationToken ct, bool skipHosts = false);
Task<OperationResult> DeleteSiteAsync(string name, CancellationToken ct);
IReadOnlyList<SiteSpec> ListSites();  SiteSpec? FindSite(string name);
```

> **为什么 Update 的参数是「拿旧定义的回调」而不是「一整份新 SiteSpec」**：`SiteSpec` 有十几项
> （别名/SSL/PHP 版本/重写/反代/Tunnel），传整份会让"只想改端口"变成"把表单上没有的字段全部清空"。
> UI 与 CLI 都只回填用户真正给出的字段（`current => current with { Port = 8081 }`），其余原样保留。

【边界】
- 🔒P1/P9；依赖：A3（reload 经生命周期）/I4（路径守卫）/Helper
- 不变量：hosts 写入幂等、写前备份、解析失败一键还原（§架构9.4）
- 职责边界：**不**生成模块配置内容（M 层）；**不**直接改 hosts（I3/Helper）

**站点全流程规格（v1.2 补齐，傻瓜式步骤）**

```
CreateSiteAsync(spec)
 ⓪ 输入归一（SiteAddressParser，**取锁之前**）：用户会直接从地址栏粘 `http://demo.test:8080/`，
    协议头/路径/userinfo 丢掉；域名里写明的端口**优先于**入参端口字段。
    锁键必须用归一后的域名——否则 `demo.test:8080` 与 `demo.test` 会各拿一把锁、同时写同一个 conf
    （两把锁保护同一个文件 = 没有锁）。归一规则见 FLY1607：只有"确实出现过协议头"时斜杠才是分隔符，
    `a/b` 一律如实报「域名无效」，不静默截断成 `a`。
 ① 校验：root 真实路径（I4 PathGuard）；别名/域名合法；端口无冲突（I1 端口探测）；
    **同名拒绝**（`app.site.exists`）——本工程 conf 按域名命名，同名不同端口无从落地
    （上游按 host.id 命名所以只拒绝「同名+同端口」；要改字段走 UpdateSiteAsync）。
 ② hosts 写入（Helper，幂等+备份）：<ip>  <domain> [alias...]（ipv6 可选）。
    整行都是回环名（localhost / *.localhost / 127.0.0.1 / ::1）时**跳过写入**（写进去只会污染 hosts）；
    真实写入/移除后刷一次 DNS 缓存（`ipconfig /flushdns`，best-effort：找不到命令/被拦/超时都不抛）。
 ③ SSL：useSsl=true → MkCert（M1 工具模块）：签发 {domain}.pem + {domain}.key →
    存 Site.ssl.cert/key（路径）；autoSsl=true → 首次启动时自动签发
 ④ 配置生成（M 层）：按 Web 服务器（nginx/apache/caddy…）渲染站点 conf 段：
    server_name/root/php-fpm 转发/reverseProxy 规则（path → upstream URL）/ssl 证书路径/
    rewrite include/**站点日志**（`access_log` → `{vhost}/logs/{域名}.log`，
    `error_log` → `{域名}.error.log`；**日志目录由本步先 CreateDirectory**，FLY1608）/
    `.git`·`.env` 拦截与 `.well-known` 放行、静态资源 expires。
    建站时还会按根目录特征**自动填伪静态**（WordPress 三目录齐 / vendor/laravel / vendor/yiisoft /
    thinkphp），用户已填则是原样保留、一个字不改。
 ⑤ 生效：经 A3 → **整重启** Web 服务器模块。为什么不是 reload：Windows 版 nginx 的
    `-s reload` 在新 worker 起不来时仍返回 0（error.log 只有 `worker process … exited with code 5`），
    "命令成功"与"配置生效"不是一回事（2026-12-03 实测改端口后站点仍在旧端口，FLY1605）。
    实测判据：改端口后 `netstat` 出现新端口；改域名后 `curl -H "Host: 新域名"` 返回 200 且旧域名回落默认页。
 ⑥ 登记 Sites 快照（CAS）+ 事件广播（A5）+ 审计（A9）
```

**更新站点（改名/改端口/改根目录）的执行顺序**（`SiteCoordinator.UpdateSiteAsync`）：
```
① 校验新定义（域名/端口冲突；端口查重要排除"自己"——改名+改端口不能自己撞自己）
② 先写**新** hosts 行 → ③ 按需重签证书 → ④ 渲染**新** conf/rewrite
⑤ nginx -t；失败 → 回滚（把旧 conf/rewrite 文本写回、删新 hosts 行、还原证书引用），**不留半截状态**
⑥ 成功后删旧 conf/rewrite/证书/hosts 行 → ⑦ 整重启生效 → ⑧ 持久化（改名先 Remove 旧键）→ 广播 → 审计
```

- **反向代理规则**（`ReverseProxyRule`）：`pathPrefix → upstreamUrl`（如 `/api → http://127.0.0.1:3000`）——Web 服务器层生成 `location /api { proxy_pass … }`；`projectPort` 字段支持「项目服务端口直连」模式。
- **Cloudflare Tunnel**（关联 Cloudflared 模块）：站点 → tunnel 配置段生成（域名 ↔ 本地站点 URL）→ `cloudflared tunnel run` 作为托管进程（A3）→ 隧道状态并入站点详情。
- **删除站点**：hosts 还原（备份比对）→ 站点 conf/rewrite/include **+ 站点日志文件**（`.log`/`.error.log`）移除 → 整重启 → Sites 快照移除。日志必须一起删：留着的话同名重建会把上一轮的错误混进新站点日志，排查时看到的是"上一个站点的历史"。

### A16 软件包管理（PackageManager，原 DownloadManager 重定义）

**功能**：**软件包生命周期管理**——版本源解析 → 版本列表 → 下载 → 校验 → 解压 → 包登记。对齐原版「先下载软件包、后做服务使用」的开发顺序；服务运行态判断不属于本模块职责（由服务层 A3 负责）。

【变量】
- `SourceRegistry`：module → IPackageSource（内置 OneEnvSource + 自定义源，见 C2/I11）
- `PackageIndex`（SQLite）：PackageIdentity → { zipPath, extractDir, state: downloading|downloaded|installed, sha256, url }
- `DownloadSemaphore`（默认并发 3，配置化）；`ResumeState`（断点续传：url → 字节/临时文件）
- 路径配置（§I3）：`paths.downloads`（默认 `<运行目录>/downloads`）、`paths.modules`（默认 `<运行目录>/modules`）、`paths.logs`（默认 `<运行目录>/logs`）

【方法】
```csharp
// ① 版本源
Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(ModuleFlag flag, CancellationToken ct);
   // 按 ModuleHost 平台查包标识(PackageQuery) → SourceRegistry 解析 → 合并去重（同 version 取首个）
// ② 下载
IAsyncEnumerable<DownloadProgress> DownloadAsync(OnlineVersionItem item, CancellationToken ct);
   // 解析真实 URL（自定义源可覆盖）→ 流式下载到 paths.downloads → SHA256 校验(I4) → 镜像 failover → 断点续传
// ③ 解压
Task<PackageSpec> ExtractAsync(PackageIdentity id, CancellationToken ct);
   // 解压到 paths.modules/<app>/<version>/（I11 防 zip-slip）
// ④ 登记
PackageSpec? ResolveInstalled(ModuleFlag flag, string version);
Task<PackageSpec> RegisterAsync(PackageSpec spec, CancellationToken ct); // 写入 PackageIndex
IReadOnlyList<PackageSpec> ListPackages(ModuleFlag? flag);              // 包管理界面数据面
```

【边界】
- 🔒P9/P2（下载源可扩展）；依赖：C2（IPackageSource）/I11（HTTP+解压）/I4（校验）/I3（路径）
- 不变量：下载完成必须先过校验再交付；可取消（清理临时文件）
- 职责边界：只做"包"（下载/解压/登记），**不**启动服务（A3）；**不**校验服务可用性（A7）

### A17 语言协调（LanguageCoordinator）

**功能**：i18n 切换、语言包热更（L1）、广播全部 ModuleHost。

【变量】
- `LocalePack`（无锁快照）：locale → key → 文案（源生成 key 校验）

【方法】
```csharp
Task ChangeLocaleAsync(string locale, CancellationToken ct);   // 更新快照→UI 刷新→广播(A2)
Task InstallLocalePackAsync(AssetPackage pkg, CancellationToken ct); // L1 热更
string T(ErrorCode code);                                      // 错误码→文案
```

【边界】
- 🔒P7（key 源生成，编译期校验缺失）

### A18 托盘与启动组（TrayService / StartupGroupService）

**功能**：托盘命令路由（对应架构 §4.2）；启动组批量启停（部分失败聚合）。

【方法】
```csharp
Task HandleTrayActionAsync(TrayAction action, ModuleFlag? flag, CancellationToken ct); // 全部转发 A3
Task<BatchReport> RunStartupGroupAsync(string groupId, CancellationToken ct); // 单模块串行/模块间限流并发
```

【边界】
- 🔒P11（托盘只转发，不做业务）；批量部分失败聚合不中断（§架构11.6）

---

## 四、基础设施层模块（FlyEnv.Infrastructure）

> 共同边界：全部实现 Core 端口（P5）；平台差异按 RID 条件编译（`Xxx.Windows.cs/.Linux.cs/.macOS.cs`，§架构18）；P/Invoke 一律 CsWin32/LibraryImport 源生成。

### I1 命令执行（CommandExecutor / ProcessManager）

**功能**：外部命令启动与流式输出；跨平台进程搜索/查杀；进程树隔离。

【变量】
- `CommandQueue`（执行节流）、`TreeRegistry`（Job Object/进程组句柄）

【方法】
```csharp
Task<CommandResult> RunAsync(CommandSpec spec, IProgress<string>? stdout, CancellationToken ct);
   // spec: FileName+ArgumentList（禁 shell 拼接）+ Environment 注入 + 工作目录 + 超时
Task<ProcessTree> SpawnTreeAsync(CommandSpec spec, CancellationToken ct);  // setsid/Job 事前隔离
Task KillTreeAsync(ProcessTree tree, GraceMode mode, CancellationToken ct); // 优雅→强杀→整树
IReadOnlyList<ProcessInfo> SearchProcesses(ProcessFilter f);  // 名称/端口/命令行指纹
```

【边界】
- 🔒P5；Windows 用 .NET 10 Process Group（进程组资源记账）；端口<1024 需 Helper（H4）
- 不变量：禁用 `cmd /c` 字符串拼接（Analyzer 红线）；命令模板渲染必经转义层（I4 PathGuard 协同）
- 职责边界：**不**解析业务结果（M 层）

### I2 终端 PTY

**功能**：ConPTY（Win）/ forkpty（Unix）会话。

【方法】
```csharp
Task<PtySession> OpenAsync(PtyOptions o, EnvironmentSnapshot env, CancellationToken ct);
   // 注入环境快照；进程组随会话回收（§架构12.5）
```

【边界】
- 依赖：C8/I3；会话关闭整组回收，不残留孤儿

### I3 平台适配（Platform / PathProvider / Elevation）

**功能**：平台探测、路径规范、特权执行适配。

【变量】
- `Paths`：配置目录（系统/用户/项目层）、数据目录、扩展目录、tmp 目录
- **运行时三大路径（v1.1 新增，全部可配置，默认在运行目录下）**：
  - `paths.logs` → 默认 `<运行目录>/logs`（应用/服务日志）
  - `paths.downloads` → 默认 `<运行目录>/downloads`（软件包下载缓存，对应原版 `Cache`）
  - `paths.modules` → 默认 `<运行目录>/modules`（软件包解压安装目录，对应原版 `AppDir`）
  - `运行目录`：默认 = 可执行文件所在目录；可用 `--runpath <dir>` / 环境变量 `FLYENV_RUNPATH` 覆盖
- `ElevationBackend`：helper / uac / pkexec / osascript（自动降级链）

【方法】
```csharp
PlatformId Detect(); string ResolveAppPath(string logical);  // 解符号链接 + 允许根目录校验
Task WriteSystemFileAsync(SystemFile target, string content, CancellationToken ct); // hosts/系统配置→Helper
string LogsDir(); string DownloadsDir(); string ModulesDir();  // 读配置层 → 兜底默认运行目录
```

【边界】
- 🔒P5；每 RID 一个实现文件；路径一律经规范化（MAX_PATH 感知）

### I4 安全（CredentialVault / PipeAuthenticator / DownloadVerifier / PathGuard）

**功能**：凭据库、连接鉴权、下载校验、路径守卫。

【变量】
- `VaultEntries`：key → 密文引用（DPAPI/Keychain/libsecret）
- `DownloadManifest`：官方版本清单（签名）

【方法】
```csharp
byte[] ReadSecret(string refKey); void WriteSecret(string refKey, byte[] data); // 用后 ZeroMemory
Task WriteSecretAsync...; bool VerifyPeer(IpcConnection c);   // 进程映像路径 + Authenticode / SO_PEERCRED
bool VerifyDownload(OnlineVersionItem item, string file);     // SHA256 + 签名清单
string GuardPath(string requested, string allowedRoot);       // 解符号链接 + 防穿越
string SanitizeTemplate(string template, IReadOnlyDictionary<string,string> vars); // 命令模板转义
```

【边界】
- 🔒P9；凭据引用入配置、密文永不明文落盘；审计脱敏先行
- 不变量：Helper 会话一次性令牌；扩展特权一律经 H4 代理

### I5 环境（EnvironmentSnapshotComposer / ShimManager / ShellHookEmitter / ProjectEnvResolver）

**功能**：五层快照合成；shim 生成与原子切换；shell hook 生成；项目 .flyenv 解析。

【变量】
- `ShimDir`（~/.flyenv/shims）、`CurrentPointers`：module → target（指向文件）

【方法】
```csharp
EnvironmentSnapshot Compose(SnapshotLayer l1, ..., SnapshotLayer l5); // 合并 + PATH 分段有序合并
Task WriteShimAsync(string command, string target, CancellationToken ct);  // 原子(tmp+rename)
Task SwitchShimAsync(string command, string target, CancellationToken ct); // 版本切换核心动作
string EmitHook(string shell);   // bash/zsh/fish/pwsh cd 钩子
ProjectContext? ResolveProject(string dir); // 向上查找 .flyenv
```

【边界】
- 🔒P8（快照不可变）/P9；shim 指向读取校验在安装根内（§架构10.4 防篡改）
- 不变量：系统 PATH 零修改（一次性 shim PATH 除外）；CI 零污染契约测试

### I6 监控采集（ProcTreeMetricsCollector / PortProbe / LogTailWatcher / RingBufferMetricsStore）

**功能**：进程树资源记账、端口/协议探活、日志 tail 模式、指标环形缓冲。

【方法】
```csharp
Task<ServiceMetrics> CollectTreeAsync(int rootPid, CancellationToken ct); // Job Object 记账 / /proc 递归
Task<ProbeResult> ProbePortAsync(int port, int timeoutMs, CancellationToken ct);
IAsyncEnumerable<string> TailAsync(string logFile, long offset, CancellationToken ct); // 错误模式匹配
void Append(Sample s); IReadOnlyList<Sample> Slice(TimeSpan lookback); // 环形缓冲
```

【边界】
- 🔒P1；采集频率分级可配；LogTailWatcher 背压 DropOldest；不落盘（历史可选在 I10）

### I7 韧性（RetryPolicy / CircuitBreaker / Reconciler 实现）

**功能**：指数退避重试、熔断器、对账引擎实现。

【方法】
```csharp
Task<T> WithRetryAsync<T>(Func<ct,Task<T>> f, RetryOptions o, ct);   // 幂等命令专用
CircuitState Breaker(CircuitConfig c); // Closed→Open→HalfOpen；扩展/下载源熔断
Task<ReconcileReport> ReconcileAsync(RuntimeState registered, ct);    // 实现 A11 契约
```

【边界】
- 🔒P9；不变量：非幂等命令拒绝进入重试；熔断计数窗口化

### I8 并发实现（KeyedLock / GlobalFileLock）

**功能**：模块级异步锁、跨进程文件锁（hosts/PATH/端口分配）。

【方法】
```csharp
ValueTask<IDisposable> AcquireAsync(string key, ct); // SemaphoreSlim per key（实现 C6）
ValueTask<IDisposable> AcquireGlobalAsync(string resource, ct); // 命名 Mutex/flock
```

【边界】
- 🔒P10；禁 `lock` 跨 await；锁顺序约定文档化

### I9 IPC 传输（PipeServer / PipeClient / WorkerProtocol）

**功能**：命名管道/UDS 传输、MessagePack 长度前缀帧、协议编解码（实现 A2 端口）。

【方法】
```csharp
Task<IMessageStream> AcceptAsync(IpcEndpoint ep, ct);   // 服务端；连接鉴权回调(I4)
ValueTask SendAsync(IMessageStream s, ProtocolMessage m, ct); // log/success/error/hello/capability
Task<ProtocolMessage> ReceiveAsync(IMessageStream s, ct);
```

【边界】
- 🔒P2（协议版本化）；消息帧最大长度配置化（防内存炸弹）；UDS 0700

### I10 存储（JsonConfigStore / SqliteStateStore）

**功能**：分层 JSON 配置原子读写 + Schema 迁移；SQLite 状态（版本缓存/指标历史/回滚点/审计）。

【方法】
```csharp
Task WriteAtomicAsync(string path, string json, ct); // tmp+rename+.bak
Task<string> ReadWithFallbackAsync(string path, ct); // 损坏→.bak→默认值（不阻塞启动）
Task MigrateAsync(long from, long to, ct);           // schemaVersion 迁移器
```

【边界】
- 🔒P9（损坏自愈）；所有写原子化；迁移前备份

### I11 网络与压缩（Downloader / PortProbe 传输 / LocalDnsServer / ArchiveService）

**功能**：HTTP 下载（TLS 1.3/代理）、端口探测传输、内置 DNS、zip/tar/7z。

【方法】
```csharp
Task<Stream> DownloadAsync(Uri url, Range range, ct);          // 断点续传传输层
Task<ProbeResult> TcpProbeAsync(string host, int port, int ms, ct);
Task StartDnsServerAsync(DnsOptions o, ct); Task StopDnsServerAsync();
Task ExtractAsync(string archive, string dest, ct);            // 安全解压（防 zip-slip，PathGuard 协同）
```

【边界】
- 🔒P9；解压路径逐项校验（防穿越）；下载代理可配置

---

## 五、模块层（FlyEnv.Modules）

### M0 模块开发模板（所有官方模块遵守）

**功能**：模块标准骨架——继承、注册、元数据、契约测试。

【方法/约定】
```csharp
[ServiceModule(ModuleFlags.Nginx, Category = WebServer, Platforms = All,
               McpLifecycle = true, McpQueryable = true)]
public sealed partial class NginxModule : ServiceModuleBase   // 组合基础设施（P6），≤2 层继承
{
    protected override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled v); // 只返回路径
    protected override IAsyncEnumerable<OperationEvent> StartCoreAsync(StartContext ctx, ct);
    // 使用 ctx.PlatformProfile（声明式差异）读取平台参数——模块逻辑零平台分支（§架构18.2）
    // 使用 ctx.Env（快照）、ctx.Logger、ctx.HelperProxy（特权）
}
// 配套：PlatformProfile JSON（同目录）+ 契约测试 XxxModuleContractTests（随 SDK 模板生成）
```

**软件包流程（v1.1 明确，对齐原版 installSoft）**：模块**不**自行实现下载——版本获取与安装统一走 A16 软件包管理：
1. `FetchVersionsAsync`（A16 → C2 源）→ 返回 `OnlineVersionItem[]`（url/version/mVersion，来自内置 OneEnvSource 或自定义源）
2. `DownloadAsync`（A16 → I11 → I4 校验）→ 落 `paths.downloads`
3. `ExtractAsync`（A16 → I11 防 zip-slip）→ 解压 `paths.modules/<app>/<version>/`
4. `PackageSpec.Bin` 定位（PlatformProfile `binLayout` 规则）→ 登记 PackageIndex

【边界】
- 🔒P3（契约测试强制）/P6/P7（特性驱动三端元数据单一来源）
- 不变量：模块**不**直接触碰 I 层具体类，只用基类注入的 `ModuleContext`（P5）
- 错误行为：所有输出经 `OperationEvent`（log/error/success 三态）

### M1 官方模块实现规格（v1.2 傻瓜式）

> 目标：**照着本节约不思考**——每个官方模块按「五步法模板」填表即可完成。模块实现 = ① 声明元数据 + ② PlatformProfile JSON + ③ 版本探测规则 + ④ 启动/停止模板 + ⑤ 配置/日志/探活声明。

#### M1.0 模块实现五步法（所有官方模块统一流程）

| 步 | 动作 | 产物 | 傻瓜式要点 |
| :--- | :--- | :--- | :--- |
| ① | 声明模块 | `[ServiceModule]` 特性 + 类继承 `ServiceModuleBase` | 照抄 M1.1 骨架，改 ModuleFlag/分类 |
| ② | 写 PlatformProfile | `<模块>/PlatformProfile.json` | 每平台**必填**：包源(app 名/urlTemplate/libc)、binLayout、startTemplate、stopMode、探活；契约测试强校验 |
| ③ | 版本探测 | `DetectVersionCommand` + `VersionRegex` | 用官方 `--version` 类命令 + 正则提取；样例见 M1.1 表 |
| ④ | 启动/停止 | `StartCoreAsync/StopCoreAsync`（组合 `ServiceModuleBase`） | 启动 = 模板渲染（ctx.PlatformProfile）+ 注入环境（ctx.Env）+ spawn（I1，挂 Job）；停止 = stopMode 映射（signal/admin-command/service-control） |
| ⑤ | 配套声明 | `GetConfigFiles/GetLogFiles` + `IHealthProbe` + `IEnvironmentContribution` | 路径只声明不读内容；探活 L3 协议级；环境注入 PATH 段 |

**模块开发验收**（契约测试自动生成，五步全绿即完成）：元数据三端一致（X7）→ PlatformProfile 全平台完整 → 安装流程（源→下载→校验→解压→bin 定位）→ 版本探测正则命中 → 启动后端口/PID 登记 → 探活可达 → 停止整树无残留。

#### M1.1 示例 A：Nginx（Web 服务器类，完整规格）

**PlatformProfile（节选）**
```json
{
  "module": "nginx", "shared": { "defaultPort": 80, "defaultSslPort": 443 },
  "platforms": {
    "windows": { "package": { "app": "nginx" },
      "binLayout": "{root}/nginx.exe",
      "startTemplate": "nginx.exe -p {root} -c {conf}/nginx.conf",
      "stopMode": "signal:nginx -s quit", "healthProbe": { "kind": "http", "path": "/", "port": "{port}" } },
    "linux":   { "package": { "app": "nginx" },
      "binLayout": "{root}/sbin/nginx",
      "startTemplate": "nginx -p {root} -c {conf}/nginx.conf",
      "stopMode": "signal:SIGTERM", "privileges": ["port<1024 需 setcap 或 Helper 授权"] },
    "macos":   { "package": { "app": "nginx" }, "binLayout": "{root}/sbin/nginx",
      "startTemplate": "nginx -p {root} -c {conf}/nginx.conf", "stopMode": "signal:SIGTERM" }
  }
}
```

**版本探测**：`nginx -v`（stderr 输出）→ 正则 `nginx/(\d+\.\d+\.\d+)` → version。**配置生成**：站点映射（A15 下发站点列表）→ 渲染 `conf/nginx.conf` + `conf/sites/*.conf`（每站点一文件）→ `nginx -t` 校验 → reload（`nginx -s reload`，经 A3）。

**启动检查**：spawn 后轮询端口 80（L2）+ HTTP GET /（L3）。

#### M1.2 示例 B：MySQL（数据库类，完整规格）

**PlatformProfile（节选）**
```json
{
  "module": "mysql", "shared": { "defaultPort": 3306 },
  "platforms": {
    "windows": { "package": { "app": "mysql", "libc": null },
      "binLayout": "{root}/bin/mysqld.exe",
      "startTemplate": "mysqld --defaults-file={conf}/my.cnf --console",
      "stopMode": "admin-command:mysqladmin -u root shutdown", "dataDirDefault": "{root}/data" },
    "linux":   { "package": { "app": "mysql", "libcVariants": ["glibc"] },
      "binLayout": "{root}/bin/mysqld",
      "startTemplate": "mysqld --defaults-file={conf}/my.cnf",
      "stopMode": "admin-command:mysqladmin -u root shutdown", "dataDirDefault": "{root}/data" },
    "macos":   { "package": { "app": "mysql" }, "binLayout": "{root}/bin/mysqld", "startTemplate": "mysqld --defaults-file={conf}/my.cnf", "stopMode": "admin-command:mysqladmin -u root shutdown" }
  }
}
```

**首次初始化（傻瓜式步骤）**：`dataDir` 不存在 → `mysqld --initialize-insecure --datadir={data}`（生成无密码 root）→ 写 `my.cnf`（port/socket/dataDir/pidFile）→ 启动 → 设 root 密码（`ALTER USER`，凭据入 I4 Vault）。**版本探测**：`mysqld --version` → `mysqld  Ver (\d+\.\d+\.\d+)`。**探活**：`IHealthProbe` = mysql-ping（MySqlConnector 探测 `SELECT 1`）。**连接信息**：`IDatabaseModule.GetConnectionInfo` → host/port/socket/user/password(Vault 引用)/config/log/data 路径。

#### M1.3 十二类模块实现清单（每类：版本源 app 名 / 版本探测 / 启动与探活要点）

| 类 | 模块 | 版本源 app（OneEnv） | 版本探测命令（正则） | 启动/探活要点 |
| :--- | :--- | :--- | :--- | :--- |
| Web 服务器 | Nginx（规格见 M1.1） | nginx | `nginx -v` → `nginx/(\d+\.\d+\.\d+)` | reload 式配置；HTTP 探活 |
| | Apache | apache | `httpd -v` → `/Apache/(\d+\.\d+\.\d+)` | `httpd -t` 校验；`apachectl graceful` |
| | Caddy | caddy | `caddy version` | Caddyfile 生成；/health 探活 |
| | Tomcat | tomcat | `catalina.sh version` | 8080 HTTP；`catalina stop` |
| | FrankenPHP | frankenphp | `frankenphp version` | 单二进制 PHP 服务器；HTTP |
| 数据库 | MySQL（规格见 M1.2） | mysql | `mysqld --version` | initialize-insecure → 设密码 → ping |
| | MariaDB | mariadb | `mariadbd --version` | 同 MySQL（连接信息独立） |
| | PostgreSQL | postgresql | `postgres --version` | `initdb` → `pg_ctl start`；`pg_isready` 探活 |
| | MongoDB | mongodb | `mongod --version` | `--dbpath` 数据目录；hello 命令探活 |
| | ClickHouse | clickhouse | `clickhouse server --version` | 9000 端口；HTTP /ping |
| | Neo4j | neo4j | `neo4j version` | 7474 HTTP；admin 命令停止 |
| | Qdrant | qdrant | `qdrant --version` | 6333 REST /healthz |
| 缓存/队列 | Redis | redis | `redis-server --version` | `PING` 探活；`SHUTDOWN` 停止 |
| | Memcached | memcached | `memcached -h` → `-V` | TCP 探活；无优雅停机信号 |
| | RabbitMQ | rabbitmq | `rabbitmqctl version` | AMQP 握手探活；`rabbitmqctl stop` |
| 语言运行时 | PHP | php | `php -v` → `PHP (\d+\.\d+\.\d+)` | PATH 段注入；`php -m` 扩展检查 |
| | Node | node | `node -v` → `v(\d+\.\d+\.\d+)` | npm 随包；`node --version` |
| | Python | python | `python --version` | pip 随包；venv 支持 |
| | Java/JDK | java | `java -version`（stderr） | JAVA_HOME 注入；`-XshowSettings` |
| | Go/Rust/Bun/Deno/Zig/Perl/Erlang/DotNet/Flutter | golang/rust/bun/deno/zig/perl/erlang/dotnet/flutter | 各 `--version` 变体 | 均语言运行时：只注入环境，无常驻服务（`IInstallableModule` 即可） |
| PHP 工具链 | Composer | composer | `composer --version` | 依赖 PHP；`composer` PATH 注入 |
| | RoadRunner/SwooleCli | roadrunner/swoole-cli | `--version` | 工具型 |
| 搜索存储 | Elasticsearch | elasticsearch | `elasticsearch --version` | 9200 HTTP /_cluster/health |
| | MeiliSearch | meilisearch | `meilisearch --version` | 7700 GET /health |
| | Typesense/ZincSearch | typesense/zincsearch | `--version` | 各自健康端点 |
| | Minio/RustFS | minio/rustfs | `minio --version` | 9000 S3 探活 |
| 服务治理 | Consul/Etcd/Rnacos | consul/etcd/rnacos | `--version` | 工具/守护混合型 |
| | Temporal/TemporalCli | temporal/temporal-cli | `temporal --version` | 7233 gRPC 探活 |
| AI 编码 | ClaudeCode/Codex/OpenCode/Kimi/Antigravity/CopilotCli | 各 app 名 | 各自 `--version` | 工具型：安装+登录+环境注入（OAuth 经 I4） |
| 网络隧道 | Cloudflared/CloudflareTunnel | cloudflared | `cloudflared --version` | 隧道注册（A15 关联站点） |
| | DNS（内置） | — | — | `IServiceModule`（I11 LocalDnsServer 承载），端口 53，Helper 授权 |
| 工具 | Git | git | `git --version` | 工具型 |
| | MkCert | mkcert | `mkcert -version` | 本地 CA + 证书签发（Helper 信任安装）→ A15 SSL 使用 |
| | Cron | — | — | Cron 表达式解析（复用 BCL？无——用 `CronExpression` 模块，见 X8）+ 平台调度（I3） |
| | Host | — | — | 非服务模块，A15 支撑（hosts 读写） |
| | Tool（工具箱） | — | — | 见 X4 工具箱规格 |
| 自定义 | ModuleCustomer | — | — | declarative engine 解释执行，零代码 |

#### M1.4 工具型模块规格（Cron / 静态 HTTP / 系统代理 / FTP，v1.2 新增）

| 工具 | 规格要点 |
| :--- | :--- |
| **Cron** | ① 表达式解析器（五/六段、`*/` `,` `-` `?` 支持；对照原版 `CronExpression.ts` 17KB 能力）；② 调度执行器（`PeriodicTimer` 逐秒扫描匹配）；③ 平台注册：Windows 任务计划 / systemd timer / crontab（I3）；④ 作用域：全局 + 站点级 |
| **静态 HTTP 服务器** | 目录选择 → Kestrel 单端口（`CreateSlimBuilder`，AOT 兼容）→ 目录列表页 + 上传（可选）→ 端口冲突检测 |
| **系统代理检测** | 读系统代理（Windows 注册表 / GNOME / macOS 网络配置）→ 提示应用内代理（对应原版 systemProxy） |
| **FTP 服务器** | `IServiceModule`：端口 21 + 被动端口段；用户目录映射；停止=会话断开+进程退出（无成熟库 → 自研协议层，P12 已排查） |
| **端口/进程工具** | PortKill：端口→进程→整树终止（I1）；进程列表/搜索（I1）——UI 规格见 X4 |

---

## 六、扩展生态模块（X）

### X1 IPC 协议包（FlyEnv.Ipc）

独立发布、供第三方扩展引用：协议 schema、MessagePack 契约（`ExecRequest/ExecLog/ExecSuccess/ExecError/ProtocolHello/CapabilityAdvertise/InitSnapshot`）、帧编解码。版本化，采用有限兼容窗口、明确废弃期和适配层；不承诺永久向后兼容（§A2）。

### X2 扩展 SDK（FlyEnv.Extension.Sdk）

`flyenv-ext` 模板 + 基类（`ExtensionBase`）+ Manifest 生成器 + 协议客户端 + 契约测试套件。目标：第三方 30 分钟内产出可运行扩展（P0 验收项）。

### X3 MCP Server（FlyEnv.Mcp）

官方 `ModelContextProtocol` SDK；工具集（复刻原版 18 工具 + 健康只读候选）；`[McpServerTool]` 方法注册；权限分级 + 速率限制 + 审计（经 A13/A9）；扩展工具贡献经 A10 汇总。P0 必须完成 SDK 的 AOT/JIT、stdio/HTTP、取消、错误和凭据裁剪 Spike；未通过时独立 JIT 进程，不得污染 UI Host。

【关键变量】`ToolRegistry`（锁）、`RateLimiter`（per-client 令牌桶）、`ClientAuthTable`（A13 同步）
【关键方法】
```csharp
Task StartAsync(McpTransport t, ct); Task StopAsync(ct);
Task<CallToolResult> CallToolAsync(string name, JsonElement args, McpClientId client, ct); // 写工具过 A13 裁决
```

【边界】默认绑 127.0.0.1 + Bearer；写工具默认关闭；AOT 兜底独立 JIT 进程

**MCP 工具规格表（v1.2 补齐，18 个复刻原版 + 1 健康候选）**：每个工具 = 参数 → 行为 → 返回 → 权限级（R=只读默认开放 / W=写默认关闭需授权）。

| # | 工具 | 参数 | 行为 | 权限 |
| :--- | :--- | :--- | :--- | :--- |
| 1 | `list_services` | — | 枚举全部模块：已安装版本清单 + 运行态 | R |
| 2 | `service_status` | module | 单模块已安装版本与运行态（只读） | R |
| 3 | `list_sites` | — | 站点列表（域名/root/类型/PHP/SSL/端口） | R |
| 4 | `get_database_connection_info` | module[, version] | 连接事实：host/port/socket/凭据(裁剪)/config/log/data 路径 | R（凭据字段按授权裁剪） |
| 5 | `resolve_site_runtime` | site | root/运行时/PHP 选择/Web 服务器偏好 | R |
| 6 | `get_service_exec_info` | module[, version] | bin/path/phpBin/phpConfig/config+log 文件/执行提示 | R |
| 7 | `resolve_site_urls` | site | 别名/偏好 URL/SSL 入口/反代声明 | R |
| 8 | `get_managed_file_map` | scope(site\|service), … | env/config/log/cert/runtime/data 分组路径 | R |
| 9 | `list_log_files` | module[, version] | {name,path,exists} 列表（仅路径） | R |
| 10 | `list_config_files` | module[, version] | {name,path,exists} 列表（仅路径） | R |
| 11 | `list_online_versions` | module | 可下载版本（A16 源）——安装前必查 | R |
| 12 | `start_service` | module[, version] | 启动已安装服务（经 A3 单飞仲裁） | W |
| 13 | `stop_service` | module[, version] | 停止服务（经 A3） | W |
| 14 | `restart_service` | module[, version] | 重启服务（经 A3） | W |
| 15 | `create_site` | name/root/alias/phpVersion/ssl… | 建站点（A15：hosts+配置生成+reload） | W |
| 16 | `update_site` | name + 部分字段 | 增量更新站点（只改提供字段） | W |
| 17 | `delete_site` | name | 删站点（hosts 还原） | W |
| 18 | `install_service` | module, version | 下载+校验+解压+登记（A16，不自动启动） | W |
| 19 | `get_service_health`（候选） | module | 健康矩阵数据（A7 数据面，P5 注册） | R |

**工具注册**：`[McpServerTool]` 方法 → 元数据来自 A6 单一事实源（模块特性驱动）；写工具统一过 A13 裁决 + A9 审计；所有调用带客户端 ID（速率限制 per-client）。

### X4 UI（FlyEnv.Ui，Avalonia MVVM）

视图/ViewModel 双源注册（源生成 + 扩展动态三模式：声明式页面/通用控件/Web 面板）；设置页 Schema 自动生成；诊断中心；ViewModel 异常隔离。

【关键变量】`ModuleViewCatalog`（路由表）、`SettingsPageDescriptor`（Schema→控件）、`DiagnosticsViewModel`
【关键方法】`RegisterModuleView(ModuleFlag, Type vm)`（源生成）/`RegisterDeclarativePage(UiContributionDescriptor)`（扩展）
【边界】🔒P5（ViewModel 只依赖 Application 服务接口）；禁反射绑定（x:CompileBindings）

**模块页页签：「未安装只留服务管理 / 包管理」**（2026-12-03，`Views/ModuleView.cs` + `ViewModels/ModuleInstallProbe.cs`）

| 项 | 规则 |
| :--- | :--- |
| 判据 | 看**磁盘**：`<runpath>/modules/<flag>/<version>/` 是否存在（不是看包索引 —— 决定"页签里有没有内容"的本来就是文件） |
| 隐藏哪些 | `RequiresInstall=true`：配置、错误日志、访问日志，以及全部扩展页签（站点 / 扩展 / PHP 扩展 / phpMyAdmin） |
| 何时补上 | 订阅 `PackageEvent.Kind == "installed"` → marshal 回 UI 线程 `RefreshInstallState()` 重建页签条，不必切走页面 |
| 失败策略 | 探测异常（`IOException`/`UnauthorizedAccessException`）或宿主没给 `modulesDir` → **按已安装处理（fail-open）**：藏掉入口又不解释，用户只会以为功能没了 |
| 像素证据 | `tools/FlyEnv.Ui.Shots` 的 `module-not-installed.png`（php 故意不建安装目录）；其 app 工作区每轮**先清空** `modules/` 再按需创建，否则上轮残留会让用例自欺（FLY1606） |

**站点管理页可编辑**（2026-12-03）：列表行尾新增「编辑」，点开后复用顶部表单（主按钮变「保存修改」，出现「取消」）。
保存走 `ISiteAdmin.UpdateSiteAsync`，只提交表单上的四项（域名/根目录/类型/端口），其余字段从**定义**（不是行数据）原样保留；
改名成功后编辑锚点跟着新名字走。像素证据：`module-sites.png`。

**工具箱工具规格清单（v1.2 补齐，对应原版 40+ 工具；实现方式按 P12 复用优先）**

| 类 | 工具 | 实现方式（P12 复用） |
| :--- | :--- | :--- |
| 编码/转换 | Base64 字符串/文件转换、URL 编解码、HTML 转义、JSON 格式化/转换、时间戳↔日期 | BCL `Convert/HttpUtility/System.Text.Json`；UI 复用 Avalonia 控件 |
| 密码/加密 | 哈希（MD5/SHA1/SHA256）、RSA 密钥生成、AES 加解密、Token 生成 | `System.Security.Cryptography`（AOT 兼容） |
| Web | WebSocket/SSE 测试、请求计时（HTTP 调试）、HTTP 状态码速查 | `ClientWebSocket`/`HttpClient`（.NET 10 WebSocketStream） |
| 开发 | 正则测试/速查、Diff 对比、代码格式化（JSON/C#/SQL）、代码库速查、Git 速查表、PHP 混淆 | `[GeneratedRegex]`；Diff 用既有库（P12 ①–③ 排查）；其余展示型 |
| 网络 | 端口查杀 PortKill、进程查杀、系统环境查看、MIME 类型速查、WiFi 二维码 | I1 进程/端口；`MimeTypes`（已引入依赖）；QR 用既有库 |
| 数学/测量 | Chmod 计算器、文件信息（大小/哈希）、图片压缩、BOM 清理 | BCL + SharpCompress/既有图像库 |
| 其他 | Cron 表达式解析（对照 X8）、JWT 编解码、Keycode 速查、QR 生成 | JWT 用既有库或自研（P12 排查）；Cron 复用 X8 |
| 自定义 | 用户自定义工具（对应原版 Custom 类） | declarative/script 扩展 |

**每个工具 = 一个 ViewModel + 视图**，经 `AppToolStore` 等价机制注册（源生成目录）；工具与模块解耦，独立于服务生命周期。

### X5 Web（FlyEnv.Web，Docker WASM）

复用 X4 ViewModel；Blazor WASM 或轻量 SPA 静态资源内嵌 Server Host；经 HTTP+SignalR 调 H2。

### X6 CLI（FlyEnv.Cli）

`flyenv exec / env / shell hook / doctor / ext install|uninstall`；环境快照消费（§架构8.3 通道④）；`doctor` = 环境诊断 + 对账报告输出。

**已实现并实测的命令面**（2026-12-03）：

| 命令 | 关键参数 | 说明 |
| :--- | :--- | :--- |
| `site list` / `site create` / `site delete` | `--name --root --type --php --port --alias --skip-hosts` | 站点 CRUD，走 `ISiteAdmin`（与 UI 同一管理面） |
| `site update`（别名 `up`） | 同上，**给哪个改哪个**（未给字段保持不变） | 改端口/域名/根目录/类型；`--name` 为改名（整体搬迁 conf/证书/hosts 行） |
| `paths`（别名 `dirs`/`dir`） | — | 只读列出 runpath 各目录占用、`.part` 数量、**下载目录当前生效值与来源** |
| `pkg install <app> <version>` | 全局 `--downloads <dir>` | 安装包 zip 落在生效下载目录，解压到 `modules/<app>/<version>` |

全局参数 `--downloads`（环境变量 `FLYENV_DOWNLOADS`）优先级与语义见《目录与清理契约》§1。

### X7 源码生成器与 Analyzer（FlyEnv.SourceGenerators）

【生成的产物】
1. 模块注册表（替代 BaseManager if-else 链）
2. 模块特性 → MCP 元数据 / UI 目录 / 探活声明（单一事实源）
3. i18n 强类型 key
4. STJ 序列化上下文
5. ModuleFlag 常量

【Analyzer 红线（编译错误级）】
- 禁 `.Result/.Wait()/GetAwaiter().GetResult()`
- 禁裸 `Thread`、未登记 `Task.Run`
- 禁 `Assembly.Load` / `Reflection.Emit` / Newtonsoft
- 禁 `cmd /c` + 字符串拼接执行
- 禁未 `[JsonSerializable]` 的序列化路径
- 禁配置 key 硬编码（应经 X7 生成的强类型访问器）

### X8 Cron 表达式与工具型模块支撑（v1.4 新增）

**功能**：Cron 表达式解析/求值 + 平台调度适配的公共支撑（M1.4 的 Cron 与工具箱 Cron 解析器共用，P7 单一事实源）。

【关键方法】
```csharp
public sealed partial class CronExpression {          // 不可变值对象
    public static CronExpression Parse(string expr);  // 5/6 段：分 时 日 月 周[ 秒]
    public bool Matches(DateTimeOffset at);           // 支持 * / , - ? L W（对应原版 CronExpression.ts）
    public DateTimeOffset Next(DateTimeOffset from);  // 求下一次命中（调度用）
}
public interface ISchedulerBackend {                  // I3 实现：任务计划/systemd timer/crontab
    Task RegisterAsync(CronJob job, CancellationToken ct);
    Task UnregisterAsync(CronJob job, CancellationToken ct);
}
```

【边界】纯解析/求值无 IO（Core 层，AOT 安全）；调度注册经 I3（平台差异收敛）；全局 + 站点级作用域由 `CronJob` 携带 scope。

---

## 七、沙箱开发规范（对应架构 §10.10）

### S1 沙箱对象和模块

新增以下模块，禁止把沙箱逻辑散落到各扩展：

| 模块 | 职责 |
| :--- | :--- |
| `SandboxPolicy` | 不可变策略：文件、网络、进程、IPC、设备、资源、过期时间 |
| `SandboxPolicyCompiler` | Manifest 请求 + 信任级别 + 用户/企业策略 + 平台能力 → 最终策略 |
| `SandboxCapabilityReport` | 每项能力标记 `Enforced/BestEffort/Unavailable` |
| `ISandboxLauncher` | 按平台策略创建令牌、目录、Job/cgroup/namespace/AppContainer 等并拉起进程 |
| `SandboxBroker` | 只提供包、配置、日志、网络、受控进程等窄接口 |
| `SandboxViolationHandler` | 记录违规、断 IPC、整树终止、证据保留、熔断 |
| `SandboxAuditStore` | 记录策略版本、授权主体、违规和资源峰值 |

Core 只放 `SandboxPolicy`、`CapabilityRequest`、`SandboxLevel`、`SandboxCapabilityReport` 等模型；平台 API 只能出现在 Infrastructure 的 `Sandbox.Windows.cs`、`Sandbox.Linux.cs`、`Sandbox.macOS.cs` 中。

### S2 Manifest 到沙箱的实现顺序

1. 解析并验证 Manifest：id、版本、签名、依赖、能力声明和权限请求。
2. 使用 `PathGuard` 把所有路径解析为真实绝对路径，禁止符号链接逃逸和通配符扩权。
3. 由 PolicyManager 计算默认拒绝策略；Manifest 不能自行授予权限。
4. 调用平台适配器生成 `SandboxCapabilityReport`。
5. S2 需要的能力必须全部为 `Enforced`；否则拒绝加载或让用户明确选择受信模式。
6. 创建独立目录：`extensionRoot`、`dataRoot`、`tempRoot`、`logRoot`；禁止共享可写目录。
7. 创建独立 IPC endpoint，只开放握手、事件和声明能力；禁止原始 Host/Helper/CredentialVault 通道。
8. 启动进程树并施加资源限制；登记 `sandboxId`、策略版本、令牌、根 PID 和能力报告。
9. 握手时让扩展回报策略摘要；摘要不一致立即终止。
10. 越权、超时、崩溃或策略撤销时，先断 IPC，再杀整树，最后保留审计证据。

### S3 平台执行要求

| 平台 | 代码必须完成的能力 | 失败处理 |
| :--- | :--- | :--- |
| Windows | Job Object、Restricted Token、ACL；S2 使用 AppContainer/LPAC（可用时） | S2 能力不可强制执行则拒绝，不得静默降级 |
| Linux | 独立 uid、setsid、cgroup v2；S2 使用 namespace、seccomp、Landlock/AppArmor | 缺少必需内核能力则拒绝 S2 |
| macOS | 独立进程、ACL、资源限制；S2 使用 App Sandbox entitlement + XPC/受控 helper | 不能把普通子进程称为 App Sandbox |
| Docker | 非 root、只读根、drop capabilities、no-new-privileges、cgroup、seccomp | 运行时拒绝不安全容器配置 |
| Android | 应用 UID、应用目录、平台权限和白名单 | 仅允许应用内功能，不加载桌面 process 扩展 |

### S4 Broker 接口规则

```csharp
public interface ISandboxBroker
{
    Task<OperationResult<IReadOnlyList<PackageInfo>>> ListPackagesAsync(
        SandboxRequest request, CancellationToken ct);
    Task<OperationResult<ConfigView>> ReadConfigAsync(
        SandboxRequest request, ConfigKey key, CancellationToken ct);
    Task<OperationResult<NetworkResponse>> FetchAllowedAsync(
        SandboxRequest request, Uri uri, CancellationToken ct);
}
```

- `SandboxRequest` 必须包含 extensionId、sandboxId、policyVersion、traceId。
- Broker 每次重新验证策略，不信任扩展缓存的授权。
- 不返回密码、Token、原始文件句柄、Process 对象或任意宿主引用。
- 网络请求必须匹配域名白名单；默认拒绝 IP 直连、重定向越权和监听端口。
- Helper 请求必须使用固定命令枚举和逐参数校验，不能传 shell 字符串。

### S5 沙箱测试最小集合

每个沙箱实现必须有以下测试：

1. 读取核心配置、凭据目录和其他扩展目录：拒绝。
2. 写入安装目录、核心目录和系统 PATH：拒绝。
3. 访问未授权域名、IP、监听端口：拒绝。
4. 创建未授权子进程、注入其他进程、访问原始 IPC：拒绝。
5. 调用 Helper/CredentialVault：拒绝并审计。
6. 超过内存、CPU、PID、磁盘和 wall time：终止整树并熔断。
7. 伪造 sandboxId、policyVersion、IPC 对等身份：拒绝。
8. 删除/替换授权目录的符号链接：PathGuard 拒绝逃逸。
9. 杀死沙箱后：进程、临时文件、IPC endpoint 和令牌均清理。
10. 平台缺少能力时：S2 加载失败，结果明确显示 `Unavailable`，不能显示为已沙箱运行。

## 八、宿主模块（H）

### H1 桌面宿主（FlyEnv.Hosts.Desktop）

入口职责：单实例锁 → 启动微内核装配（DI：I 层实现绑定 A 层接口）→ 语言初始化 → 窗口/托盘 → Reconciler 对账 → 关停流程（§架构12.6）。

【边界】只做装配与生命周期，不含业务；AOT 强制；体积 ≤60MB

### H2 服务器宿主（FlyEnv.Hosts.Server）

Docker 无头模式：ASP.NET Core Slim；REST + SignalR 暴露 A 层；内嵌 X5 静态资源；同容器多进程（Server + ModuleHost）。

【边界】隐藏托盘/hosts/系统定时任务（平台能力过滤 §C8）；AOT 镜像 ≤80MB

### H3 模块宿主（FlyEnv.Hosts.ModuleHost）

引擎入口：`flyenv-mh --engine <e> --manifest <path>`；实现宿主侧协议（握手/心跳/能力注册/命令分发）；declarative 引擎由内核解释器执行（低运行时开销，可不 spawn）。默认一扩展一进程；共享进程必须通过架构 v0.7 规定的故障注入、资源上限和兼容性门禁。

【边界】不包含任何模块业务；心跳帧捎带指标（I6）

### H4 特权 Helper（FlyEnv.Helper）

AOT 微二进制（≤5MB）；白名单强类型 API（WriteHosts/RegisterScheduledTask/InstallTrustedCert/BindPort/WriteShimPath）；一次性令牌 + 对等校验；无网络栈无配置读取。

【关键方法】
```csharp
Task<int> RunAsync(string[] args, ct); // 命令名 + 参数 JSON → 校验 → 执行 → 结果
```

【边界】命令白名单冻结于核心；扩展特权仅经 `IPrivilegedTask` 声明式提交（§架构13）

### H5 Android 宿主（预留）

 Avalonia Mobile；模块白名单（语言运行时/工具箱/编辑器）；仅应用内环境通道。Android Native AOT/Mono AOT、权限和存储方案均为实验性 Spike，不得作为当前交付承诺。

---

## 八、关键交互时序（实现顺序依据）

1. **服务启停**：UI/A10 → A3（单飞仲裁）→ A10 → ModuleHost → I1 spawn（挂 Job）→ A11 登记 → A7 建探活计划 → A5 广播 `ServiceStatusChanged`
2. **扩展加载**：A10 扫描目录 → I4 签名校验 → 权限审查（A13 裁决）→ A1 拉起 → 握手（A2 协议 + A10 依赖解析）→ A6 注册 → 广播
3. **版本切换**：A4（CAS 新快照）→ I5（shim 原子替换）→ 广播 EnvSnapshotChanged → 各 ModuleHost 刷新；在跑服务不受影响
4. **Watchdog 处置**：A7 探活失败 N 次 → 事件 → A12 判定 → 经 A3 仲裁 → A10/A1 重启 → 审计（A9）
5. **滚动更新（L2/L3）**：A8 下载校验（A16+I4）→ 拉起新实例 → 握手 → 旧实例 draining → 切换 → 回滚点记录

---

*本开发文档为模块级落地手册；模块实现前请先核对对应架构章节与 M0 模板。*

---

## 九、从零开始的可执行开发流程

本节是“照着做即可”的主流程。任何开发任务都必须按以下顺序完成，不允许跳过契约、测试或验收。

### 9.1 第一次开发：机器准备

| 项目 | 要求 |
| :--- | :--- |
| 操作系统 | Windows 11 x64、Ubuntu 22.04+ x64、macOS 14+ arm64；三平台分别验证 |
| SDK | .NET 10 SDK；执行 `dotnet --info`，确认 SDK 主版本为 10 |
| 工具 | Git、PowerShell 7、Node.js 20+（仅前端工具）、Docker Desktop（容器阶段） |
| IDE | Visual Studio 2026 / Rider / VS Code，启用 EditorConfig 和 analyzers |
| 网络 | 能访问 NuGet；下载测试需允许 `api.one-env.com` 或配置镜像 |
| 权限 | 普通用户开发；只有 Helper 契约测试需要管理员/root 测试机 |

首次命令：

```bash
dotnet --info
dotnet workload list
dotnet restore
dotnet build -c Debug
dotnet test -c Debug
```

如果仓库尚未有 `.sln`，先执行“阶段拆分 P0 的仓库初始化步骤”，不要直接创建业务模块。

### 9.2 项目目录必须保持一致

```text
src/
  FlyEnv.Core/                 # C1-C9，禁止引用具体实现
  FlyEnv.Application/          # A1-A18，用例编排
  FlyEnv.Infrastructure/       # I1-I11，平台和外部系统适配
  FlyEnv.Modules/              # M0/M1，官方模块
  FlyEnv.Ipc/                  # X1，跨进程协议
  FlyEnv.Extension.Sdk/        # X2，第三方扩展 SDK
  FlyEnv.Mcp/                  # X3，MCP Server
  FlyEnv.Ui/                   # X4，Avalonia UI
  FlyEnv.Web/                  # X5，Server/WASM 前端
  FlyEnv.Cli/                  # X6，命令行
  FlyEnv.SourceGenerators/     # X7，生成器和 Analyzer
  FlyEnv.Hosts.Desktop/        # H1
  FlyEnv.Hosts.Server/         # H2
  FlyEnv.Hosts.ModuleHost/     # H3
  FlyEnv.Helper/               # H4
  tests/
    FlyEnv.Core.Tests/
    FlyEnv.Application.Tests/
    FlyEnv.Infrastructure.Tests/
    FlyEnv.ContractTests/
    FlyEnv.IntegrationTests/
    FlyEnv.ChaosTests/
    FlyEnv.Ui.Tests/
  assets/shared/                # 语言、主题、Schema、声明式模块
  assets/platform/<rid>/        # 平台专属资产
  scripts/                      # 构建、基准、审计脚本
```

禁止在 `Core`、`Application` 中直接使用 `File`、`Process`、`HttpClient`、平台 P/Invoke。发现此类代码时，移动到 Infrastructure，并在 Core/Application 中定义接口。

### 9.3 每个任务的固定工作卡

开发者领取任务后，必须创建以下工作卡（可写在 issue 或 `docs/work-items/`）：

```text
任务编号：P?-A?/I?/M?/X?/H?-编号
目标：一句话说明用户可观察结果
架构依据：架构文档章节
输入：命令参数、配置、快照、事件
输出：返回值、事件、持久化变化、日志/审计
失败：错误码、是否重试、降级路径、回滚动作
并发：锁键、单飞键、取消和超时
权限：普通权限/Helper 权限/用户确认
测试：单元、契约、集成、故障注入
验收：可复制的命令和预期结果
```

没有填写“失败、并发、权限、测试、验收”的任务，不得合并。

### 9.4 实现顺序：先契约，再适配器，最后 UI

每个功能严格使用以下 8 步：

1. 在 `FlyEnv.Core` 定义 record、enum、错误码和接口。
2. 在 Core 添加纯内存单元测试，验证不变量。
3. 在 `FlyEnv.Infrastructure` 实现接口，禁止把第三方异常直接向上抛出。
4. 在 `FlyEnv.Application` 编排用例、取消、超时、重试和事件。
5. 在 ModuleHost/Helper 中接入跨进程协议或特权代理。
6. 添加契约测试，确保官方模块和扩展实现行为一致。
7. 最后在 UI/CLI/MCP 暴露入口，入口只调用 Application，不写业务逻辑。
8. 执行 `dotnet test`、AOT 发布、故障测试和文档验收命令。

### 9.5 统一返回、日志和错误规则

```csharp
public sealed record OperationResult<T>(
    bool Succeeded, T? Value, ErrorEnvelope? Error);

public sealed record OperationProgress(
    string OperationId, string Stage, int? Percent, string Message);
```

- 用户可预期的业务失败返回 `OperationResult.Fail`。
- 外部系统故障转换为 `InfrastructureException`，附 `ErrorCode`、`Retryable` 和脱敏详情。
- 每次操作生成 `traceId` 和 `operationId`；所有日志、审计、IPC 消息必须携带二者。
- 日志禁止记录密码、Token、完整连接串、下载签名私钥和 Authorization header。
- 重试只允许用于幂等操作；安装、删除、启停必须先有幂等检查。

### 9.6 统一测试命令

```bash
dotnet format --verify-no-changes
dotnet build -c Release -warnaserror
dotnet test -c Release --collect:"XPlat Code Coverage"
dotnet publish src/FlyEnv.Hosts.Desktop -c Release -r win-x64
dotnet publish src/FlyEnv.Hosts.Desktop -c Release -r linux-x64
dotnet publish src/FlyEnv.Hosts.Desktop -c Release -r osx-arm64
```

CI 还必须执行：AOT/Trim analyzer、协议兼容检查、包内容审计、SBOM/签名检查、环境零污染测试和至少一轮 ModuleHost/服务进程 Chaos 测试。

## 十、标准实现模板

### 10.1 服务模块最小模板

```csharp
[ServiceModule(ModuleFlags.Nginx, Category = ModuleCategory.WebServer)]
public sealed partial class NginxModule : ServiceModuleBase
{
    public override ModuleFlag Flag => ModuleFlags.Nginx;

    public override async IAsyncEnumerable<OperationEvent> StartCoreAsync(
        StartContext context,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var command = context.PlatformProfile.StartCommand.Render(
            context.Version, context.Env, context.Config);
        var tree = await context.Executor.SpawnTreeAsync(command, ct);
        yield return OperationEvent.Success(tree.RootPid);
    }

    public override Task<StopResult> StopCoreAsync(
        StopContext context, CancellationToken ct)
        => context.Executor.StopTreeAsync(context.Runtime.ProcessTree, ct);
}
```

实现规则：

- 模块只读 `StartContext`，不能直接 new `ProcessStartInfo`。
- 命令只能使用 `FileName + ArgumentList`，禁止 shell 字符串拼接。
- 启动成功必须登记 PID/进程树/端口；失败必须清理已启动的部分。
- 每个服务必须提供 `PlatformProfile`、配置文件清单、日志文件清单、探活声明和契约测试。

### 10.2 PackageSource 实现模板

```csharp
public sealed class OneEnvSource(HttpClient http) : IPackageSource
{
    public string SourceId => "builtin.one-env";

    public async Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(
        PackageQuery query, CancellationToken ct)
    {
        var request = new { app = query.App, os = query.Os, arch = query.Arch };
        using var response = await http.PostAsJsonAsync(
            "https://api.one-env.com/api/version/fetch", request, ct);
        if (!response.IsSuccessStatusCode) return [];
        var result = await response.Content.ReadFromJsonAsync<OnlineVersionResponse>(ct);
        return result?.Data ?? [];
    }
}
```

必须额外实现：超时、代理、HTTP 状态映射、JSON 字段缺失、空列表降级、自定义源 failover、SHA256/签名校验和 URL 模板转义。任何下载源都不能自行决定安装目录。

### 10.3 Application 用例模板

```csharp
public sealed class StartServiceUseCase(
    IKeyedLock locks,
    IModuleRegistry modules,
    IRuntimeTracker tracker,
    IEventBus events)
{
    public async Task<OperationResult<RuntimeState>> ExecuteAsync(
        ModuleFlag flag, VersionId version, OperationContext op, CancellationToken ct)
    {
        await using var gate = await locks.AcquireAsync($"service:{flag}", ct);
        var module = modules.GetService(flag);
        var state = await module.StartAsync(version, op, ct);
        await tracker.RegisterAsync(state, ct);
        await events.PublishAsync(new ServiceStatusChanged(state), ct);
        return OperationResult.Ok(state);
    }
}
```

所有 UI、CLI、托盘、MCP、Watchdog 入口都必须调用同一个用例；禁止各入口复制启停逻辑。

### 10.4 新增官方模块的逐项清单

1. 创建 `src/FlyEnv.Modules/<ModuleName>/`。
2. 添加 `[ServiceModule]` 或 `[ToolModule]` 特性。
3. 添加 `PlatformProfile.json`，列出平台、架构、libc、可执行文件、启动参数、停止方式、探活方式。
4. 实现包查询、安装后 bin 定位、配置/日志文件清单。
5. 如为服务，实现启动、停止、重启、reload、健康探活和环境贡献。
6. 添加契约测试：安装、重复安装、版本共存、启动、停止、崩溃恢复、路径安全。
7. 添加 i18n key、MCP 元数据和 UI 描述；不手写重复注册表。
8. 在 Windows/Linux/macOS 可用矩阵中标注状态。
9. 运行模块专属测试和三平台最小集成测试。
10. 更新模块覆盖清单；未通过测试的模块不得计入 80+ 完成数。

### 10.5 上游有、但不是「模块」的组件（phpMyAdmin 型，2026-12-03 新增）

上游 FlyEnv 把 phpMyAdmin 做成 **MySQL 工具栏上的一键建站**，它没有独立进程、没有启停、不进模块侧栏。
本项目对齐时的落法：

1. **不建模块**、不加 `[ServiceModule]`；它是一次「下载 + 解压 + 建站」的组合动作。
2. 补一个范围极小的 `IPackageSource`（`PhpMyAdminSource`）：OneEnv 聚合源对 `app=phpmyadmin` 直接返回 400，
   故只能从官方发布页正则取版本、按语义版本降序、限条数（24），URL 走官方 CDN。
3. **必须做范围隔离**：内置源桶会对**所有**模块的 `FetchVersionsAsync` 调用一遍，源内部要按
   `query.App.Name` 短路，否则装 nginx 时也会多打一次 phpMyAdmin 的请求（`PhpMyAdminSourceTests` 锁住这条）。
4. 站点必须带 PHP：`SiteSpec.PhpVersion` 非空 → `NginxConfRenderer` 内联 `fastcgi_pass 127.0.0.1:9000`。
   **CLI 必须能传 `--php <version>`**，否则命令行侧根本造不出 phpMyAdmin 站点。
5. hosts 写入需要管理员权限，非提权场景要能 `--skip-hosts` 跳过，并在文案里如实说明「域名需自行解析」。

### 10.6 外部二进制的路径与时序铁律（2026-12-03 实测，对应规范 §19）

跑通 nginx → php → mysql → phpMyAdmin 全链路时踩到的三条，写在这里省下次的时间：

| 约束 | 实测证据 | 落点 |
| :--- | :--- | :--- |
| MySQL **不能**装在含非 ASCII 字符的路径下 | 在 `G:\学习demo\…` 下 `mysqld` 把自身路径截断，`basedir` 落到盘根：`Can't find error-message file 'G:\share\english\errmsg.sys'`；同一份 bin+share 复制到 `C:\flyenv-ascii` 立即成功 | `MysqlStartPreparer` 前置判断，命中即如实失败并提示改 `--runpath` |
| `my.ini` 不写绝对路径、不带 BOM、不写 `init-file` | 绝对路径 → datadir/basedir 被误解析；BOM → `Found option without preceding group`；`init-file` 写进 ini → `--initialize` 阶段就去找还不存在的 bootstrap 文件 | `MysqlConfigBootstrapper` + `PlatformProfile.startArguments` |
| **退出码不能当成功判据** | 选项解析失败时 `mysqld --initialize` 仍 exit=0，于是「初始化成功」→ 启动时报 `Table 'mysql.user' doesn't exist` | 判据改为 `data/mysql/` 是否成形 |
| nginx 主配置的 vhost `include` 随 runpath 变，注入必须收敛为一行 | 换 runpath 后主配置出现两行 include，同时加载两处站点，旧目录删除后 `nginx -t` 红 | `NginxBaseConfig.EnsureVhostInclude` 先删同形状旧行 |

## 十一、常见错误与处理

| 现象 | 不要这样做 | 正确处理 |
| :--- | :--- | :--- |
| 服务启动两次 | 在 UI 再写一套锁 | 所有入口进入 A3，同一 module key 单飞 |
| ModuleHost 崩溃 | 扫描进程名全量杀进程 | 依据 hostId/进程树/签名校验定向回收并对账 |
| 下载失败 | 无限重试或换未校验镜像 | 按错误类型有限重试，熔断，签名/SHA256 校验后才安装 |
| 配置损坏 | 删除全部配置 | 回退 `.bak`/默认层，保留损坏文件并审计 |
| PATH 污染 | 修改 Machine PATH 或 profile | 使用 EnvironmentSnapshot；外部终端只用 shim/hook |
| 权限不足 | 让 UI 进程常驻管理员 | 通过 Helper 白名单 API，逐次令牌和审计 |
| AOT 报警 | 加 `DynamicDependency` 掩盖全部报警 | 找到反射来源，改源生成/显式注册；必要时隔离到 JIT 进程 |
| UI 卡顿 | 在 ViewModel 同步等待进程 | 异步调用 Application，进度经事件/Channel 更新 |
| 磁盘莫名变大 | 猜哪个目录能删 | 跑 `flyenv paths` 看「占用 + 可否清理」，按 `docs/目录与清理契约.md` 判断 |
| 测试把 %TEMP% 塞满 | 只建目录不删（本批实测累积 835 个） | 建临时目录的测试类实现 `IDisposable`，在 `Dispose` 里删自己建的东西 |

## 十二、合并前检查单

- [ ] 代码所在层正确，依赖方向没有反转。
- [ ] 新增接口有错误码、取消、超时、幂等和契约测试。
- [ ] 所有后台任务登记到 A14，没有裸 `Task.Run`/fire-and-forget。
- [ ] 进程启动使用进程树隔离，退出有回收验证。
- [ ] 文件路径经过 PathGuard，下载和解压防穿越。
- [ ] 特权操作经过 Helper，审计已写入。
- [ ] 配置/环境变更使用不可变快照和版本广播。
- [ ] UI/CLI/MCP 共用 Application 用例。
- [ ] 三平台或明确平台矩阵测试完成。
- [ ] `dotnet format`、Release build、测试、AOT 发布和 SBOM 检查通过。
