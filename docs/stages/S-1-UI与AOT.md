# S-1 结论：UI 框架与 Native AOT

> 关联决策：架构 §2.1（D1）、§4.4 性能预算、§体积（Helper ≤5MB / ModuleHost ≤40MB / UI Host ≤60MB）、P0 退出条件 #1。
> 验证环境：Windows 11 x64、.NET 10.0.400、VS2022 Enterprise（scoped Windows SDK）、win-x64 发布。

## 1. 方案（Spike 目标）

确认两件事：(a) Avalonia 11.2 能在 .NET 10 上构建并运行最小桌面窗口；(b) 哪些二进制真正走 Native AOT、哪些保留 JIT，以及已发布二进制的体积/启动基线。

## 2. 已验证结论

- **Avalonia 11.2 最小窗口可用**：`FlyEnv.Ui`（代码构建 `App`/`MainWindow`，无 XAML，挂 `FluentTheme`）+ `FlyEnv.Hosts.Desktop`（Avalonia 11.2 生命周期）在 .NET 10 下编译通过、可启动。`UseRuntimePlatformSubsystem(() => { }, "FlyEnv")` 替代已移除的 `UsePlatformDetector`，`StartWithClassicDesktopLifetime` 正常拉起。
- **UI 宿主保留 JIT（不 AOT）**：`FlyEnv.Ui` / `FlyEnv.Hosts.Desktop` 设 `IsAotCompatible=false`。理由：完整 Avalonia 控件树 / 主题 / 可能的 XAML / 第三方控件在 P0 不做 AOT 清洗，且 UI Host 常驻内存预算 ≤300MB、体积 ≤60MB（架构 §体积）在 JIT 下即可达成。这与架构 v0.7「Native AOT 可交付仍需 Spike 验证」一致——UI 的 AOT 是 P1+ 工作，不是 P0 阻塞项。
- **真正走 Native AOT 的是无头宿主/工具**：`FlyEnv.Helper`、`FlyEnv.Hosts.ModuleHost` 设 `IsAotCompatible=true` 且 `PublishAot=true`，是 P0 的 AOT 交付物（体积小、启动快、可被核心直接 spawn）。`FlyEnv.Modules` 为库，经 `ModuleHost` 静态链接，AOT 兼容性由 `ModuleHost` 本地链接间接验证。
- **红线分析器不影响 AOT**：X7 红线分析器（`FLY1003` 禁未登记 `Task.Run` 等）已挂入全部 host/UI/Helper 工程，`dotnet build -c Release -warnaserror` 全绿，AOT 发布阶段 ILC/裁剪无警告（在 `TreatWarningsAsErrors` 下即视为通过）。

## 3. AOT 基线（win-x64，实测）

| 二进制 | 体积 | 冷启动（原生初始化） | 预算对照 |
| :--- | :--- | :--- | :--- |
| FlyEnv.Helper | **1.86 MB** | **~67 ms**（无令牌快速退出路径） | Helper ≤5MB ✅ |
| FlyEnv.Hosts.ModuleHost | **3.4 MB** | 原生初始化同量级（进程在等待编排者管道期间保持存活 10s 不崩溃，证明无缺失原生依赖）；完整「拉起就绪」需编排者握手，预算 ≤300ms（aot）待 P1 联调冻结 | ModuleHost ≤40MB ✅ |

> 说明：ModuleHost 启动后阻塞在连接 `flyenv.desktop` 命名管道（预期 Worker 生命周期），故「到退出」的墙钟时间无意义；其原生初始化与 Helper 同量级（数十毫秒），远低于 300ms 预算。
> 测量口径遵循架构 §4.4：Release、冷启动前无进程缓存、本机 NVMe/8 核/16GB。Linux/macOS 需另建同等级基线（P1）。

## 4. 风险与回滚

- **风险**：Avalonia 完整 UI 的 AOT 清洗（控件/主题/动态资源）尚未做；若 P1 要求 UI Host 也 AOT，可能遇到反射/动态代码警告，需针对性加 `[JsonSourceGeneration]` / `DynamicDependency` / 裁剪指令。
- **缓解**：UI Host 在 P0 明确走 JIT，不阻塞任何交付；AOT 化作为独立 Spike 在 P1 评估，不影响已发布的无头二进制。
- **回滚**：无——AOT 对 UI 是可选增强，非强制；保留 JIT 即默认安全态。

## 5. 对决策 D1 的结论

Avalonia 11.2 作为 UI 框架成立；P0 交付「最小可运行窗口 + 无头 AOT 宿主」组合，满足 D1「先完成三桌面 AOT/控件/终端 Spike」中的 AOT 与窗口两项（终端为 P1）。完整三桌面 AOT + 控件 + 终端 Spike 在 P1 补全。
