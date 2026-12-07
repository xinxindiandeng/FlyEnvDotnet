# FlyEnv.NET 工程质量审计报告

> 审计日期：2026-12-02　｜　审计对象：`src/`（12 个生产工程，32,688 行 C#，358 个文件）
> 审计方式：**读码 + 编译 + 全量测试 + 关键缺陷实测复现**（非静态扫一遍就下结论）
> 与既有文档的关系：本文是**工程质量审计**，与 `FlyEnvDotnet-对比审计-完成进度.md`（功能对齐度）互补，不重复其结论。

---

## 0. 审计基线（实测，非引用）

| 项 | 结果 | 说明 |
|---|---|---|
| 构建 | ✅ `dotnet build -c Release` 全绿 | `TreatWarningsAsErrors=true` + `AnalysisLevel=latest` + 自定义 Analyzer 全开 |
| 测试 | ⚠️ **1152 例 / 3 失败** | Core 38、Ui 438、Infra 97、Application 281、Contract 298 |
| 失败归因 | 2 例为环境（沙箱拦 `reg.exe`），**1 例为真实竞态** | 见 §3.3 F-3 |
| 测试/源码比 | 19,539 行测试 : 32,688 行源码 ≈ **0.6 : 1** | 高于多数桌面工具项目 |
| Release 产物 | **110 MB**（framework-dependent，未裁剪） | 见 §3.7 |
| 并发原语 | `lock` 28 处、`ConcurrentDictionary` 28 处、`volatile` **0** 处 | 见 §3.3 |
| 进程操作 | 25 处 `Process` 相关、`Thread.Sleep` 0、`GC.Collect` 0 | 见 §3.4 |
| CI | ❌ 无 workflow（`.github` 仅一份 instructions） | 见 §3.1 F-6 |

---

## 1. 结论速览

| 维度 | 评级 | 一句话结论 |
|---|---|---|
| 工程质量 | **良好** | 分层清晰、契约测试扎实、自定义 Analyzer 兜红线；**缺 CI 门禁**，规约靠自觉 |
| 代码规范 | **良好** | 命名/文件作用域/下划线字段一致，0 个 TODO/FIXME、0 个 `#pragma warning disable`；有 1 个模板残留 |
| 线程安全 | **一般** | 无 `lock(this)`、无同步阻塞滥用；但**任务登记表有竞态**、跨线程标志位无 `volatile`、一处死代码锁含线程亲和缺陷 |
| 进程安全 | **一般** | 参数数组全程不经 shell、树杀/对账齐备；**批量执行路径存在 P0 级管道背压死锁**、两处 `Process` 未释放 |
| 效率 | **一般** | 无忙等、无 `Thread.Sleep` 轮询；**终端输出 O(n²) 字符串复制**、日志页每 2s 全文件重读 |
| 性能 | **一般** | 无实测基准；启动串行加载 59 份档案、UI 线程有同步大文件 IO |
| 内存占用 | **良好** | 环形缓冲/有界通道/LRU 页面缓存设计到位；日志无轮转是主要隐患 |
| 资源大小 | **需改进** | 110 MB 未裁剪产物，无 `PublishTrimmed`/单文件配置 |
| 稳定性 | **良好** | 原子写 + `.bak` 回退、单实例、孤儿对账、全局异常捕获齐全；**hosts 写入非原子**是最大风险点 |
| 安全 | **一般** | zip-slip 拦截、ECDSA 签名、令牌三重校验、常量时间比较做得好；**站点名未校验 → 路径穿越 + 配置注入** |
| 运行速度 | **待测量** | 无启动耗时/首帧耗时基准，无法给出可信数字（本文不臆造） |

---

## 2. P0 缺陷：批量命令执行会"假超时并杀掉正常进程"

**同一根因，两处实现：**
- `src/FlyEnv.Infrastructure/Execution/CommandExecutionService.cs:58`（等待）→ `:75`（读取）
- `src/FlyEnv.Infrastructure/Elevation/ElevatedCommandHost.cs:140`（等待）→ `:150`（读取）

### 现象
`RedirectStandardOutput = true` 之后，代码**先 `WaitForExitAsync` 等进程退出，退出后才 `ReadToEndAsync` 读流**。
子进程输出一旦超过操作系统管道缓冲（Windows 匿名管道默认 **4 KiB**），写入端阻塞，进程永远不退出；
父进程在等一个永远不会退出的进程 → 直到软超时（默认 30s）触发树杀。

代码注释写的是"退出后读取已缓冲输出（避免死锁）"——**恰好相反，这才是经典死锁写法**。

### 实测证据（本机复现，同一模式的最小程序）

| 子进程输出量 | 结果 |
|---|---|
| ~2 KB | 正常退出 24 ms |
| ~4 KB | 正常退出 21 ms |
| **~8 KB** | **卡住（3s 未退出）** |
| ~32 KB | 卡住 |
| ~64 KB | 卡住 |
| ~128 KB | 卡住（超时后才读到 104,448 字符） |

即：**阈值就在 4–8 KB 之间**（实测 ~6.5 KB 开始阻塞）。

### 影响
| 调用方 | 场景 | 后果 |
|---|---|---|
| `CustomerModuleRuntime.cs:93` | 用户自定义模块执行 `npm install` / `composer install` / `pip install` | 30s 被杀，报 `TimedOut=true`，用户以为命令失败 |
| `CronService.cs:329` | 定时任务输出超过 6 KB | 300s 软超时后被杀，日志只留半截 |
| `WebServerGateway.cs:78` | `nginx -t`（输出小） | 侥幸不触发，属运气而非设计 |
| `LifecycleCoordinator.Operations.cs:71` | 启停脚本 | 视脚本啰嗦程度随机失败 |

这条缺陷的恶劣之处：**输出少的命令一切正常，输出多的命令必挂**——本地手工点几下测不出来，只有真实装包/编译时才炸。

### 修法（二选一，推荐 A）
**A. 并发读 + 等待（标准解）**
```csharp
var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
var stderrTask = process.StandardError.ReadToEndAsync(ct);
await process.WaitForExitAsync(linked.Token);
var stdout = await stdoutTask;
var stderr = await stderrTask;
```
**B. 事件式**：`BeginOutputReadLine()` + `StringBuilder` 累积（与 `InteractiveProcessHost` 同款，已在该文件验证可行）。

⚠️ 修完必须补一条**回归测试**：启动一个输出 ≥256 KB 的子进程，断言 `TimedOut == false` 且输出完整。现有 1152 例测试**全部覆盖不到这条路径**——这是测试盲区，比缺陷本身更值得记一笔。

---

## 3. 分维度详述

### 3.1 工程质量

**做得好的**
- 分层严格：`Core`（契约）→ `Application`（编排）→ `Infrastructure`（实现）→ `Hosts.*`（组合根），业务层不感知平台细节。
- **自定义 Roslyn Analyzer**（`FlyEnvAnalyzer.cs`）把红线编译期报错：`.Result/.Wait()`、裸 `Thread`、未登记 `Task.Run`、`Activator.CreateInstance`、`DllImport`、`Newtonsoft`、`Process.Start("字符串")`。这是本项目最有价值的基础设施之一。
- 契约测试 298 例，且文档记录过"探针假绿"事故（语言包测试曾对漏 key 结构性不可能失败）——说明团队知道测试要"能红"。

**问题**

**F-6（P1）无 CI 门禁。** `.github/` 只有 `copilot-instructions.md`，没有任何 workflow。
`TreatWarningsAsErrors`、`EnforceCodeStyleInBuild`、Analyzer 全靠本地 `dotnet build` 才生效；任何人 push 一个带 `.Result` 的提交，远端不会红。
> 建议：一条最小 workflow（restore → build -warnaserror → test）即可，成本半小时，收益是全部既有规约从"约定"变"强制"。

**F-7（P2）`src/FlyEnv.Infrastructure/Class1.cs` 是模板残留**（空的 `public class Class1 {}`），应删除。

**F-8（P2）Analyzer 规则过宽，未来会误伤。** `AnalyzeMemberAccess` 里 `name is "Result" or "Wait"` 对**任何成员访问**报错——只要某个类型有名为 `Result` 的属性（如 `CommandResult.Result`、第三方 DTO），编译直接失败。同理 `name is "CreateInstance" or "CreateInstance"` 是重复条件（笔误）。
> 建议：加语义判定（`ctx.SemanticModel.GetSymbolInfo` 判是否 `Task`/`ValueTask` 成员），或至少把规则降级为 Warning 并配 `#pragma` 例外。

### 3.2 代码规范

| 检查项 | 结果 |
|---|---|
| TODO / FIXME / HACK / XXX | **0** |
| `#pragma warning disable` | **0** |
| 注释掉的死代码 | 1 处 |
| 空 `catch {}` | 4 处（均有注释说明，属"关停不抛"合理场景） |
| `async void` | **1 处**（见 F-9） |
| 命名约定 | `.editorconfig` 定义 `_camelCase` 私有字段 / `I` 前缀接口，全库一致 |
| 文件作用域 namespace | 全库一致使用 |
| 可变 static 字段 | 0（静态集合均 `readonly` + 只读接口暴露） |

整体规范度高于同类项目。仅 `Class1.cs` 与 1 处 `async void` 需要处理。

**F-9（P2）`TopToolbarControl.cs:89` `private async void OnGroupDoClick` 无 try/catch。**
`AsyncRelayCommand.ExecuteAsync` 会把异常抛回调用方；Avalonia 的 UI 线程未处理异常会**终止进程**。
> 修法：包 try/catch 落日志（与 `NavigationService.Navigate` 的降级风格一致）。

### 3.3 线程安全

**做得好的**：28 处 `lock` 全部锁私有对象（`_gate` / `_buffer` / `st`），无 `lock(this)`、无锁公共类型；`KeyedLock` 用 `SemaphoreSlim` 且明确"不跨 await 持锁"；`Interlocked.CompareExchange` 做 `TickAsync` 防重入。

**F-1（P1）`BackgroundTaskRegistry.cs:31-43` 登记竞态 → 条目永久泄漏。**
```csharp
var task = Task.Run(async () => { try { await work(...); } finally { _tasks.TryRemove(id, out _); } });
_tasks[id] = (task, cts);   // ← 在 Task.Run 之后才写入
```
若 `work` 极快完成（同步返回/立即取消），`finally` 的 `TryRemove` 先于 `_tasks[id] = ...` 执行 → 这条**已完成的记录永远不会被移除**，`ActiveCount` 单调上涨，`CancellationTokenSource` 也不释放。
`EventBus.Subscribe` 每个订阅都走这里，长跑进程（托盘常驻）会缓慢累积。
> 修法：先占位再启动——
> ```csharp
> var tcs = new TaskCompletionSource(); _tasks[id] = (tcs.Task, cts);
> var task = Task.Run(...); // finally 里 TryRemove + cts.Dispose()
> ```

**F-3（P2，已由测试暴露）`CronViewModel` 无 Dispatcher 时在后台线程改可观察状态。**
失败用例：`CronViewModelTests.ClearOutput_clears_panel`（本次唯一非环境失败）。
`OnTaskCompleted` 在 `_ui is null` 时**直接同步调用 `RefreshRows()`**，而该方法会写 `Output`（`[ObservableProperty]`）。
测试里 `ClearOutput` 与该后台续体并发，`RefreshRows` 抢先读到未删除的日志文件 → 清空后又冒出内容。
生产环境 `_ui != null` 走 `Post`，被串行化，因此**当前不表现为用户可见缺陷**；但"null 就同步改状态"是个随时会被复用的危险回退分支。
> 修法：`_ui is null` 时也不直接改状态（改为只更新非 UI 模型，或加 `lock` + 版本号丢弃过期刷新）。

**F-10（P2）跨线程标志位全部无 `volatile`。** 全库 `volatile` 使用数 = 0。
典型：`InteractiveProcessHost.Session._pid`（UI 线程写、`OnExited` 工作线程读）、`_disposed`（`Dispose` 与回调线程竞争）。
x64 上实际不会出错（强内存模型 + 引用/对齐 int 读原子），但这是**未定义行为级别**的写法，换 ARM64（Windows on ARM、Apple Silicon）风险上升。
> 修法：这类标志改 `Volatile.Read/Write` 或 `Interlocked`，成本极低。

**F-11（P2）`KeyedLock` 的信号量字典无回收。** 键为动态字符串时（如 `"site:" + name`），站点删除后 `SemaphoreSlim` 永久留在 `_byFlag` 里。键域有界（模块 flag + 站点名）时无害，但契约没有约束键域。
> 修法：引用计数归零时移除，或在接口文档写明"键必须来自有界集合"。

**F-12（P2）`GlobalFileLock.cs` 是完全未被引用的死代码，且内含真实缺陷。**
全库 `new GlobalFileLock` = 0 次。若将来接线，会踩两个坑：
1. **Windows `Mutex` 有线程亲和性**——`AcquireAsync` 返回 `Task.FromResult`，`await` 后续体极可能换线程，`Dispose` 里的 `ReleaseMutex()` 会抛 `ApplicationException`；
2. **`ct` 参数被完全忽略**，`WaitOne(Timeout.Infinite)` 还会**同步阻塞**（名为 Async 实为阻塞）。
> 修法：删除（当前无人用），或改 `SemaphoreSlim`/文件锁并尊重 `ct`。

### 3.4 进程安全

**做得好的**
- **全程 `ArgumentList`，不经 shell**：`CommandExecutionService`、`InteractiveProcessHost`、`ElevatedCommandHost`、`ProcessTreeHelper` 一致；Analyzer 还拦截 `Process.Start("字符串")` 重载。
- 超时即**树杀**（`taskkill /T /F` / `pkill -P` + `Kill(entireProcessTree)`），不是只杀根。
- 孤儿治理：`SpawnTreeAsync` 返回 PID → `RuntimeReconciler` 对账。
- 终端交互用 `BeginOutputReadLine`（逐行实时），与批量路径的写法形成鲜明对比——**说明团队知道正确写法，只是批量路径写错了**。

**F-2（P2）`CommandExecutionService.SpawnTreeAsync:118` 的 `Process` 从不释放。**
```csharp
var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
if (!process.Start()) throw ...;
await Task.Yield();
return process.Id;   // process 未 Dispose
```
每次拉起服务泄漏一个 `Process` 对象及其 OS 句柄，直到 GC 终结器兜底。服务反复启停时句柄数抖动。

**F-13（P2）`ProcessTreeHelper.SearchProcesses:96` 的 `Process.GetProcesses()` 结果未逐个 `Dispose`。**
一次调用返回数百个 `Process` 对象，每个持有句柄；方法名暗示可被诊断页反复调用。
> 修法：`foreach` 内 `using var p = ...`（注意 `GetProcesses()` 返回数组本身不持有句柄，元素才持有）。

**F-14（P3）提权通道存在 TOCTOU 窗口。** `ElevatedCommandHost` 读取 `request.json` 后才执行；`workDir` 位于用户可写的 `%LOCALAPPDATA%`。
同机同用户攻击者若能在"主进程写请求"与"helper 读请求"之间替换文件，可让管理员权限执行任意命令。令牌三重校验挡住了"外部进程直接投递"，但挡不住"同用户改写已存在的请求文件"。
> 缓解（成本低）：请求文件写完后设为只读/加文件锁，helper 读前校验文件哈希与大小；或把 workDir 建在 `%PROGRAMDATA%` 下由管理员 ACL 保护。当前威胁模型下可接受，但值得记录。

### 3.5 效率与性能

**做得好的**：0 处 `Thread.Sleep`、0 处 `GC.Collect`、0 处忙等；全部轮询用 `PeriodicTimer`；事件总线每订阅者独立有界通道（DropOldest）避免慢消费者拖垮发布方；日志 tail 用 `FileShare.ReadWrite | Delete` 正确处理并发写。

**F-4（P1）`TerminalViewModel.AppendLine:184-203` 是 O(n²)。**
每来一行输出就 `_buffer.ToString()` 全量复制一次赋给 `Output`，上限 200,000 字符。
一个每秒 500 行的进程（`npm install`、`tail -f` 类）→ 每秒复制 500 × 200 KB ≈ **100 MB/s 的字符串分配**，Gen2 压力与 UI 线程卡顿都会出现。
> 修法：节流合并（如 100 ms 批量刷新一次 `Output`），或改用增量 `TextPresenter`/`TextBox` 追加而非整串替换。

**F-5（P1）`GlobalLogViewModel.Tail:149-153` 每 2 秒整文件读入。**
```csharp
var all = File.ReadAllLines(path);   // 全文件
return all.Length <= lines ? all : all[^lines..];
```
由 `GlobalLogView.axaml.cs:37` 的 `DispatcherTimer(2s)` 触发，且 `Refresh` 经 `Dispatcher.UIThread.Post` **跑在 UI 线程**。
配合"日志无轮转"（见 F-15），`app.log` 涨到 50 MB 时，用户只要停留在日志页，每 2 秒就在 UI 线程读 50 MB、分配上百万字符串 → 界面周期性卡死。
> 修法：只读文件尾部（`FileStream.Seek(-N, End)`），或复用 `LogTailWatcher` 的增量 offset 思路。

**F-16（P2）`PackageManagerViewModel:115` 在 UI 线程同步 `File.Copy` 复制安装包。**
注释写"zip 体量可控"——但 `mysql`/`nginx`/`postgres` 包普遍 100 MB+，同步复制会冻结界面数秒。
> 修法：`await` 异步复制并给进度。

**F-17（P3）`PlatformProfileIndex.LoadAsync:41` 串行加载 59 份档案。** 每份 <2 KB，总耗时约 10 ms 量级，不构成问题；但若将来档案变大，可并行化。

### 3.6 内存占用

**设计到位的**：`RingBufferMetricsStore` 固定 360 条；`Channel` 全部有界（EventBus 4096、tail 256）；`NavigationService` LRU 上限 8 页并真正 `Dispose`；AI 会话归一化裁剪（`MaxSessions` / `MaxMessagesPerSession`）；`Process` 输出截断 64 KiB。

**F-15（P1）`app.log` 无轮转 + 无大小上限。**
`LoggingBootstrapper.AppLogFileSink.Emit` 对**每条日志**执行一次 `File.AppendAllText`（开文件→写→关文件），且从不轮转。
两个后果叠加：
1. 磁盘：长期运行后 `app.log` 无限增长（每 1s 的 watchdog/monitor 只要打日志就持续写）；
2. 内存/CPU：与 F-5 联动，日志页每 2s 全量读入。
> 修法：按大小轮转（如 10 MB × 5 份），或改用 `Serilog.Sinks.File` 的 `rollingInterval` + `fileSizeLimitBytes`（当前刻意零依赖，可保留零依赖但自己实现 size check）。

**F-18（P2）`AiChatViewModel` 会话切换时整段重渲染。** 563 行，最大单文件；未见分页/虚拟化证据（`ItemsControl` 直绑）。长会话（数百条消息）切换会一次性构造全部气泡控件。属可接受的 P2，建议确认是否用了 `VirtualizingStackPanel`。

### 3.7 资源大小

**F-19（P2）110 MB 未裁剪产物，无发布配置。**
`Directory.Build.props` 只设了 `IsAotCompatible`（那是**分析器开关**，不是 AOT 发布）；`FlyEnv.Hosts.Desktop.csproj` 无 `PublishTrimmed` / `PublishSingleFile` / `SelfContained` / `InvariantGlobalization`。
产物里同时含 `Avalonia.Win32` / `Avalonia.X11`(FreeDesktop) / `Avalonia.Native`(macOS) / `Avalonia.Vulkan` / `Avalonia.Metal` / `Avalonia.OpenGL` **全平台后端**。
> 建议：
> - 按 RID 发布（`-r win-x64`）后全平台后端会被裁掉一部分；
> - 试 `PublishTrimmed=true`（Avalonia 11 已基本支持，需实测回归）；
> - `InvariantGlobalization=true` 可省约 30 MB 的 ICU，但**本项目有 31 个语言包**，不可开。
> 注意：`FlyEnv.Helper` 与 `FlyEnv.Hosts.ModuleHost` 已开 `PublishAot=true`，方向正确。

### 3.8 稳定性

**做得好的**（这部分是项目最强项）：
- `AtomicFileStore`：tmp → 备份 `.bak` → `File.Move(overwrite)`；损坏回退 `.bak` 再回退默认，**不阻塞启动**。
- `ConfigTextFile` 保留原编码/BOM/行尾，原子替换。
- 单实例锁 + `--pipe` 参数区分提权重启。
- `RuntimeReconciler` 孤儿清扫、`WatchdogOrchestrator` 退避重启 + 手动停止竞态防护（`PendingRestartAt = null`）。
- 全局 `UnhandledException` + `UnobservedTaskException` 落 Serilog。
- 关停顺序有注释论证（先停 cron 再关组合根、临时摘 `SynchronizationContext` 防死锁）——这类细节通常只有踩过坑才写得出来。

**F-20（P1）`HostsFileService.WriteAllLinesAsync:130` 写系统 hosts 不是原子操作。**
```csharp
=> await File.WriteAllLinesAsync(_hostsPath, lines, ct);
```
`WriteAllLinesAsync` 内部是**先截断再写**。若在截断后、写完前崩溃/断电/被杀，系统 hosts 变空或半截 → **全机域名解析异常**，且这不是本应用范围内的故障。
对一个"整机级"文件，这是不可接受的写方式，而项目对 `settings.json` 这种低风险文件反而做了原子写——**风险与防护倒挂**。
> 修法：写 `hosts.tmp` → `File.Replace(tmp, hosts, hosts.bak)`（保留 ACL 用 `File.Replace` 而非 `Move`）。

**F-21（P2）`HostsFileService.RemoveSiteAsync:56-70` 会删除托管块之外的用户行。**
类注释与 `AddSiteAsync` 都强调"块外内容永不触碰"，但删除逻辑是：
```csharp
var removed = lines.Where(l => !IsComment(l) && l.Split(' ').Skip(1).Contains(domain)).ToHashSet();
var updated = lines.Where(l => !removed.Contains(l)).ToArray();
```
——只要**任意位置**有非注释行含该域名就会被删，包括用户手工添加的、其它工具写入的行。这与文档承诺不符，属行为缺陷。

**F-22（P2）`LogTailWatcher.PumpOnceAsync` 每 tick 只读 64 KiB。**
日志增长快于 64 KiB/s 时 offset 永远追不上，告警窗口的数据持续滞后（不丢，但延迟无上界）。对"日志激增"这个用途影响有限，建议注释写明该上限，或循环读到 EOF。

### 3.9 安全性

**做得好的**
- **zip-slip 拦截**（`SafeZipExtractor:44`）：`GetFullPath` 后强制 `StartsWith(prefix)`，fail-closed 抛异常。
- **包签名校验**（`DownloadVerifier`）：ECDSA P-256 + 规范化载荷（路径排序 + `\0` 分隔，确定性），fail-closed。
- **提权令牌三重比对 + 常量时间比较**（`ElevatedCommandHost.TokenMatches` / `FixedEquals`）——防计时侧信道，这个细节多数项目会漏。
- **IPC 鉴权**：桌面端实际注入 `TokenIpcAuth`（`DesktopBootstrapper.cs:100`），不是默认的 `AllowAllIpcAuth`。
- **模板转义**（`SanitizeTemplate`）：白名单字符剔除。
- **审计脱敏**：`[GeneratedRegex]` 遮蔽 password/token/secret/apikey。

**F-23（P1）站点名几乎未校验 → 路径穿越 + 配置/hosts 注入。**
校验只有两行（`SiteCoordinator.cs:57`）：
```csharp
if (string.IsNullOrWhiteSpace(site.Name) || site.Name.Contains(' '))
    return Fail(...);
```
但 `site.Name` 直接被用于：
1. **文件路径**（`SiteCoordinator.cs:184-187`）：
   `Path.Combine(_vhostRoot, "nginx", name + ".conf")`
   名字取 `../../../../Users/x/evil` → **写到 vhost 目录之外**（证书/私钥路径同理）；
2. **nginx 指令拼接**（`NginxConfRenderer.cs:52/113`）：
   `server_name {site.Name}` —— 名字含 `\n` + `;` 可注入任意 nginx 指令（如 `root /;`、`include`）；
3. **hosts 行拼接**（`HostsFileService.BuildEntry`）：
   `$"127.0.0.1 {domain}"` —— 名字含 `\n` 可注入额外 hosts 行（把任意域名指向任意 IP）。
`Contains(' ')` 挡不住 `\n`、`..`、`;`、`{`。
> 修法：一处集中校验（域名白名单正则 `^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$`），并在 `VhostConfPath`/`BuildEntry` 前再断言一次（纵深防御）。项目里已有 `SanitizeTemplate` 与 `PathGuard` 注释，但**校验没有真正落地**。

**F-24（P2）`SafeZipExtractor` 无 zip-bomb 防护。** 只校验路径，不校验解压后总大小/压缩比。恶意包可把磁盘写满（且解压在用户目录）。建议加上限（如解压后 ≤ 2 GB 且压缩比 ≤ 200:1）。

**F-25（P3）`IpcRouter.StreamAsync` 用无界通道。** 消费端慢时内存可无限增长；`CallAsync` 的 `Task.Delay(CallTimeout, ct)` 未释放（轻微计时器泄漏）。

### 3.10 运行速度

**必须诚实说明：本项没有基准数据，不臆造结论。** 项目内无 startup benchmark、无首帧耗时记录、无 `BenchmarkDotNet` 工程。

从代码可判断的**结构性事实**：
1. 启动路径是**串行**的：单实例锁 → 装配（含 59 份 profile 串行 `await` 读盘）→ IPC 监听 → 对账 → UI。总量小（profile 合计 <120 KB），预期在 10–50 ms 量级，不是瓶颈。
2. **JIT 首启成本**：Desktop 未开 AOT/R2R，首次启动需 JIT 整个 Avalonia + 业务代码。这是**首启慢于二次启动**的主因，也是产物 110 MB 之外的另一处"体积换速度"取舍。
3. **UI 线程同步 IO**（F-16 复制安装包、F-5 日志页全量读）会表现为"点击后卡一下"，属可感知延迟而非启动问题。

> 建议（若要做性能工程）：加一条 `--startup-trace` 探针，记录 `[t0] 进程启动 / [t1] 组合根就绪 / [t2] 窗口可见`，跑 10 次取中位数。没有这三个数，"启动优化"就是猜。

---

## 4. 修复优先级清单

| 编号 | 优先级 | 位置 | 问题 | 预估工作量 |
|---|---|---|---|---|
| F-0 | **P0** | `CommandExecutionService.cs:58/75`、`ElevatedCommandHost.cs:140/150` | 管道背压死锁 → 输出 >6 KB 的命令必假超时 | 0.5 天 + 回归测试 |
| F-20 | **P1** | `HostsFileService.cs:130` | hosts 非原子写，崩溃即整机 DNS 故障 | 0.5 天 |
| F-23 | **P1** | `SiteCoordinator.cs:57/184`、`NginxConfRenderer.cs:52` | 站点名未校验 → 路径穿越 + 注入 | 0.5 天 |
| F-1 | **P1** | `BackgroundTaskRegistry.cs:31-43` | 登记竞态导致条目泄漏 | 1 小时 |
| F-4 | **P1** | `TerminalViewModel.cs:184-203` | 终端输出 O(n²) 复制 | 0.5 天 |
| F-5 | **P1** | `GlobalLogViewModel.cs:149` | 日志页 2s 全文件读（UI 线程） | 2 小时 |
| F-15 | **P1** | `LoggingBootstrapper.AppLogFileSink` | app.log 无轮转 | 2 小时 |
| F-6 | **P1** | `.github/workflows/` | 无 CI 门禁 | 0.5 小时 |
| F-21 | P2 | `HostsFileService.cs:56-70` | 删除越界（违反"块外不触碰"承诺） | 2 小时 |
| F-9 | P2 | `TopToolbarControl.cs:89` | `async void` 无 catch → 可崩进程 | 10 分钟 |
| F-2/F-13 | P2 | `CommandExecutionService.cs:118`、`ProcessTreeHelper.cs:96` | `Process` 未释放 | 20 分钟 |
| F-10 | P2 | 多处 | 跨线程标志无 `volatile` | 1 小时 |
| F-3 | P2 | `CronViewModel.OnTaskCompleted` | 无 Dispatcher 时后台改状态 | 1 小时 |
| F-12 | P2 | `GlobalFileLock.cs` | 死代码 + 线程亲和缺陷 | 删除即可 |
| F-7 | P2 | `Class1.cs` | 模板残留 | 1 分钟 |
| F-19 | P2 | `Directory.Build.props` / Desktop csproj | 110 MB 未裁剪 | 1 天（含回归） |
| F-8 | P2 | `FlyEnvAnalyzer.cs:96-108` | 规则过宽会误伤 | 2 小时 |
| F-16/F-18/F-22/F-24/F-25 | P3 | 见正文 | 体验/边界加固 | 按需 |

---

## 5. 值得肯定的设计（不要只盯问题）

1. **自定义 Analyzer 把架构约束变成编译错误**——比写在文档里的"规范"有效一个数量级。
2. **参数数组全程不经 shell**，且 Analyzer 兜底拦截字符串重载，攻击面收敛得很好。
3. **原子写 + `.bak` 回退 + 损坏不阻塞启动**的持久化范式，在 settings/config/chat/site 全线一致。
4. **`NavigationService` 的 LRU + 真 Dispose**，切页保状态又不泄漏——很多 Avalonia 项目这里会漏。
5. **事件总线"每订阅者独立有界通道"**，慢消费者只丢自己的事件，不拖垮发布方。
6. **提权令牌三重比对 + 常量时间比较**，安全细节到位。
7. **测试文化**：1152 例、契约测试 298 例，且文档记录了"故意改坏验证测试会红"的反证过程——这是真的在防假绿。
8. **注释写"为什么"而非"是什么"**：`Program.cs` 里关于 Avalonia 生命周期、`Dispatcher` 已停泵的死锁论证，是踩过坑才写得出的。

---

## 6. 审计局限（必须说明）

- **未做运行时剖析**：内存/CPU 曲线、GC 压力、启动耗时尚无数据，相关结论均标注为"结构性推断"。
- **未做模糊测试/渗透测试**：安全结论基于读码，F-23/F-24 是读出来的，未实际构造利用。
- **未覆盖 `demo/` 与 `tools/`**：审计范围仅 `src/` 生产代码（测试与工具仅在基线统计中出现）。
- **2 例测试失败归因于沙箱**（`reg.exe` 被黑名单拦截），在放开环境应复跑确认。
- **并发缺陷未做压测复现**：F-1（登记竞态）为代码推理，未写并发压力用例证伪；建议修复时顺手补一条 1000 次快速完成的用例。

---

## 7. 修复记录（2026-12-02，同日落地）

> 基线变化：测试 **1152 → 1219**（+67），失败 **3 → 2**（仅剩沙箱拦 `reg.exe` 的环境性失败）。
> Release 构建：**0 警告 0 错误**。截图门禁：**22 张像素级全部 PASS**（UI 改动未改变渲染）。
> **2026-12-02 晚（第八批 isSudo 收尾）后**：测试 **1219 → 1227**（+8），基线 **22 → 24 张**（新增诊断页浅/深），全量重跑仍为 0 警告 0 错误、2 例环境性失败（沙箱拦 `reg.exe`）。本报告 §0 的基线数字以此为准。

| 编号 | 问题 | 处置 | 验证方式 |
|---|---|---|---|
| **F-0** | 批量命令执行管道背压死锁（两处） | `CommandExecutionService`/`ElevatedCommandHost` 改为**读流与等待并行**，且读流为**有上限读**（留 64 KiB、其余读出丢弃——只解决死锁不解决内存会引入新问题）；取消路径观察读任务异常 | 新增 5 例（stdout/stderr/双流各 500KB + 约 2MB 断言恰好 64 KiB + 超时仍生效）；**注入式反证**：退回旧写法后 3 例全红（各 30s 超时） |
| **F-20** | hosts 非原子写 | 临时文件 + `File.Replace(…, backup: null)`（绝不覆盖 `.flyenv.bak`） | 10 例（含还原仍精确、原子替换后内容完整） |
| **F-23** | 站点名未校验 → 路径穿越/注入 | 新增 `Core.Sites.SiteNameValidator`（主机名 + 文件名双约束）；`CreateSite`/三个路径 helper/`NginxConfRenderer` 四处断言 | 27 例校验用例 + 6 例协调器拒绝（含 `../`、换行、`;`、`a/b`）+ 3 例渲染器抛错 |
| **F-1** | 任务登记竞态 → 条目泄漏 | 先占位再启动；已取消分支自行清理；CTS 在任务结束时释放；`CancelAll` 容忍已释放 | 6 例；**注入式反证**：旧顺序 1000 次登记泄漏 **4** 条 |
| **F-21** | 删除站点越界删块外行 | 只删托管标记块内、且词元匹配域名的行；无块返回 false | 3 例（块外同名行保留、无块不动作、别名变更只留一行） |
| **F-4** | 终端输出 O(n²) | `Output` 整串发布合并为**每批一次**；超限裁剪改为"裁到半量 + 行边界"，把搬移摊薄 | 原 8 例（含 30 万字符裁剪）保持绿 |
| **F-5** | 日志页每 2s 全文件读 | `Tail` 改为**文件尾部 256 KiB 窗口**，开销与文件总大小无关 | 新增 3 例（5 万行文件只取末 200 行、空文件、中段起始丢半行） |
| **F-15** | app.log 无轮转 | 单份 10 MiB、保留 5 份；历史份命名 `app.log.N`（不被 `*.log` 匹配） | 新增 4 例（轮转顺移、份数上限、单份模式截断、不可写静默降级） |
| **F-9** | `async void` 无 catch（可崩进程） | 包 try/catch 落日志 | 构建 + 截图门禁 |
| **F-2/F-13** | `Process` 未释放（两处） | 改 `using`；`SpawnTreeAsync` 顺带去掉了无用的 `EnableRaisingEvents` | 构建 + 既有进程测试 |
| **F-10** | 跨线程标志无 `volatile` | `InteractiveProcessHost._pid/_disposed` 改 `Volatile.Read/Write` | 构建 + 终端测试 |
| **F-3** | Cron 在无 Dispatcher 时后台改 UI 状态 | 去掉 `SynchronizationContext` 缓存，改为**注入调度器**；组合根传 `Dispatcher.UIThread.Post`，单测/无头不自动刷新 | 原先失败的 `ClearOutput_clears_panel` 转绿（UI 测试 441 例全绿） |
| **F-12** | `GlobalFileLock` 死代码 + 线程亲和缺陷 | 改为**独占文件句柄**（跨进程、不绑线程、可取消、进程退出自动释放） | 新增 5 例（含"从另一线程释放"——Mutex 方案在此必抛） |
| **F-7** | `Class1.cs` 模板残留 | 删除 | 构建 |
| **F-8** | Analyzer 规则过宽（任意 `.Result` 报错） | 改为按语义类型判定（仅 `System.Threading.Tasks.Task/ValueTask`）；清掉重复条件 | 全量构建仍绿（说明既有代码无漏网） |
| **F-16** | UI 线程同步复制安装包 | 改 `FileStream.CopyToAsync` | 构建 + 包管理测试 |
| **F-6** | 无 CI 门禁 | 新增 `.github/workflows/ci.yml`：Windows 腿**阻塞**（restore → `build -warnaserror` → test）；Linux 腿 `continue-on-error`（探索性） | YAML 结构已校验；**尚未推送远端，未在 runner 上实跑** |

### 收尾验证（最后一次代码改动之后重跑，全部为实测输出）

| 项目 | 结果 |
|---|---|
| `dotnet build FlyEnv.slnx -c Release -warnaserror` | **已成功生成，0 警告 0 错误**（3.2 s） |
| `FlyEnv.Core.Tests` | 65 / 65 通过 |
| `FlyEnv.Application.Tests` | 298 / 298 通过 |
| `FlyEnv.Infrastructure.Tests` | 117 / 117 通过 |
| `FlyEnv.Ui.Tests` | 441 / 441 通过 |
| `FlyEnv.ContractTests` | 296 / 298 通过（2 例失败＝沙箱拦 `reg.exe`，非代码缺陷） |
| **合计** | **1217 通过 / 2 失败 / 1219 总计** |
| `FlyEnv.Ui.Shots --check` | **22 张全部匹配基线**（差异像素 0） |

### CI 门禁的两个取舍（说明理由，避免后来者误解）

1. **Linux 腿不阻塞主线**。代码层面跨平台（平台差异统一走 `IPlatformInfo`/`RuntimeInformation`），但 hosts 写入、UAC 提权、`reg.exe` 摘要这些路径**只在 Windows 上被真实执行过**。把未验证的平台设成阻塞门禁，结果是一上手就常红——常红的门禁等于没有门禁。故 Linux 腿先挂 `continue-on-error`，等 Linux 分支被真实跑通（含 shim 生成、无 UAC 时的降级）后再转阻塞。
2. **截图门禁没进 CI**。22 张基线是在本机（Windows 11 + 本机字体/DPI）生成的，runner 的 Windows Server 镜像字体栈不同，直接搬上去极可能全红。正确做法是**先在 runner 上生成基线**再启用，否则门禁第一天就失去可信度。当前截图门禁仍作为**本地/发版前**回归手段使用。

### 未在本轮处理（有意保留）

- **F-19 资源大小（110 MB）**：裁剪/单文件发布需要逐页回归（Avalonia 裁剪对 XAML 反射敏感），建议单独一批做，并复用 22 张截图门禁作为回归证据。
- **F-14 提权 TOCTOU**：属威胁模型内的低危项，缓解方案（请求文件加锁/换 `%PROGRAMDATA%`）会改动提权协议，需与 `isSudo` 方案文档一起评审。
- **F-24 zip-bomb 上限、F-25 IPC 无界流**：均为 P3 加固项，未改动。
- **F-17/F-18**：无实测收益（profile 合计 <120 KB；AI 会话已有条数上限），留待有基准数据后再定。

---

## 8. 复审（2026-12-07）：编辑器替换与 i18n 收尾之后

> 范围：`src/` 12 个生产工程 + `tests/`；方式：读码 + Release 严格构建 + 全量测试 + 截图门禁 + 定向 grep。
> 基线：**485 个 .cs / 43,331 行**（上轮 358 / 32,688），测试 **267 个文件 / 29,438 行**（测试:源码 ≈ 0.68:1）。
> 实测：Release `-warnaserror` **0 警告 0 错误**；测试 **1597/1597**（Core 65、Ui 575、Infra 261、Application 373、Flow 21、Contract 302）；`--smoke` 37/37；`--check` 37/37。
> 当日修复后复测（N-1/N-3/N-5/N-2 交互面/N-4）：测试 **1619/1619**（Ui 586、Application 384）；`--smoke` **38/38**；`--check` **38/38**。
> 依赖：`dotnet list package --vulnerable --include-transitive` **21 个工程全部无已知漏洞**。

### 8.1 旧缺陷无回归（逐项复核）

| 旧项 | 复核证据 |
|---|---|
| F-0 管道背压死锁 | `CommandExecutionService`/`ElevatedCommandHost` 仍是「读流与等待并行 + 有上限读」，回归用例在册 |
| F-1 任务登记竞态 | `BackgroundTaskRegistry` 仍是「先占位再 Task.Run」，已取消分支自清理 |
| F-20 hosts 非原子写 | `HostsFileService.WriteAllLinesAsync` 仍走临时文件 + `File.Replace` |
| F-23 站点名注入 | `SiteNameValidator` 在协调器 4 处 + 渲染器断言，覆盖别名 |
| F-4/F-5/F-15 | 终端批量刷新、日志尾部 256 KiB 窗口、app.log 10 MiB×5 轮转均在位 |
| F-6 CI 门禁 | `ci.yml`（Windows 阻塞 / Linux 探索）+ `store-sweep.yml`（手动/每周） |
| 规范 | TODO/FIXME **0**、`#pragma warning disable` **0**、`async void` **0**、`#nullable disable` **0**、`lock(this)` **0** |

空 `catch {}` 由 4 处增至 16 处，但全部集中在**清理路径**（Unix 权限位还原、临时文件删除、事件退订、已释放 CTS），无一处吞业务异常，判为合理。

### 8.2 本轮新发现

**N-1（P1，已修复 2026-12-07）本地通知通道没有 UI 消费端。**
`UserNotifier` 会广播 `UserNotified` 并落 JSONL，`DesktopBootstrapper.cs:169` 注释写「事件给 UI 弹提示」；但全库 `Subscribe<UserNotified>` 只出现在 FlowTests，UI/Desktop 无任何订阅，托盘也不弹系统通知。结果：**安装完成/失败、服务暂停/恢复在 GUI 中永远不可见**（CLI `pause` 是独立进程，事件也不会跨进程到达桌面端）。
测试只断言了「事件已发出」，没断言「用户能看到」——又一处「探针照不到用户层」。
修法：`ShellViewModel` 订阅并在状态栏/横幅展示（补一条「发布 → 界面出现文案」的组件级测试）；若确认不做，则删除误导注释与空转事件，避免下次审计再被骗。

> **修复记录（2026-12-07）**：`ShellViewModel` 订阅 `UserNotified`（注入 `Action<Action>? uiPost` 延迟解析 Dispatcher，保持 VM 无 Avalonia 依赖），四级别状态 + `DismissCommand`；新增 `NotificationBannerControl` 悬浮于内容区右上角（`HasNotification` 控制可见性），窗口 8s 自动收起、`Dispose` 退订。证据：3 条组件测试（级别 Theory / 派发器不越线程 / 退订幂等）、发布 → `HasNotification` → 横幅的单元链路，以及 `main-window-notification.png` 像素基线——该图由**真实 EventBus 发布**触发（非直接调 ShowNotification），37 张旧基线零差异。`ui.notify.dismiss` 31 包补齐（436 key）。

**N-2（P2，部分修复 2026-12-07）i18n 只覆盖 UI 壳，应用层用户可见文案仍是中文。**
`UiStrings` 的 435 个 `ui.*` key 已 31 语言齐平，但：
- `ModuleItem.cs:147` 把 `OperationResult.Error.Message` 直接写进状态栏，其来源是 `ApplicationStrings` 的 53 个中文 key（启动失败、站点/hosts、隧道、更新、PMA 等，全是用户会看到的错误）；
- 定时任务预设名 `CronExpression.cs:224-231`（8 条）被 `CronView.axaml:78` 直接绑定，非中文界面仍显示中文；
- `CronStrings` 12 条校验错误拼进已本地化的前缀后仍是中文；
- `AiChatDefaults` 的 3 个提示词模板名/内容为中文（非中文用户看到的模板名与 AI 回复语言也是中文）；
- `CliStrings` 85 条（控制台专用）亦为中文。
影响：非中文用户「界面是母语、报错和选项是中文」。修法（二选一）：① 把这 ~83 个用户可见 key 纳入 `Lang/*.json`（另加契约测试，约 83×30 条翻译）；② 明确策略「诊断型错误保持中文，UI 只显示本地化通用语 + 详情进日志」，并改掉「i18n 就绪」的过强表述。当前我倾向前者中的交互面（cron 预设/校验、AI 模板名、通知）先做，诊断长文案后置。

> **修复记录（交互面已做，2026-12-07）**：31 个语言包各新增 **31 个 `app.*` key**（8 个 cron 预设名、12 条 cron 校验、3 个 AI 模板名、4 个通知标题、4 条通知正文），各包 436→**467**；`CronExpression.Presets`、`AiChatDefaults.BuiltinPrompts`、`PackageManager`/`LifecycleCoordinator.Pause` 的通知标题全部改走 `StringCatalog`，不再有中文字面量；新增契约用例证明 `Get(culture)` 真取到译文（ja/ru/bn）。**未做**：`ApplicationStrings` 其余 49 条长诊断（启动/停止/网站/隧道/更新失败详情）——这些是排障正文，交由下一批按策略②评估「本地化通用语 + 详情进日志」，避免 49×30 条技术长句的机翻质量风险。注入到界面状态栏的 `OperationResult.Error.Message` 因此仍可能是中文（已有 `code` 字段可另译）。

**N-3（P2，已修复 2026-12-07）依赖可复现性：无 NuGet 锁文件。**
中央版本管理只钉了直接依赖，传递依赖每次还原都可能漂移（本次审计的 `--outdated` 也暴露了多个可升版本）。建议 `RestorePackagesWithLockFile=true` + CI `dotnet restore --locked-mode`，把「今天能构建」变成「随时能复现」。

> **修复记录**：`Directory.Build.props` 开 `RestorePackagesWithLockFile`，21 个工程各生成 `packages.lock.json`（无绝对路径，可跨机复用）；`ci.yml` 两腿与 `store-sweep.yml` 的还原均加 `--locked-mode`，本地实测通过。

**N-4（P3，已修复 2026-12-07）版本升级清单（按风险排序）。**
Serilog 4.0.2→4.4.2、Serilog.Sinks.Console 6.0.0→6.1.2、CommunityToolkit.Mvvm 8.3.2→8.4.2、Microsoft.NET.Test.Sdk 17.11.1→18.12.0、xunit 2.9.2→2.9.3、Microsoft.CodeAnalysis.CSharp 4.8→5.12（源生成器）。
**刻意不动**：FluentAssertions 6.12→8.x 涉及 Xceed 商业许可，保持 6.12 正确；xunit.runner.visualstudio 4.0.2 属 xunit v3 线，不是直接升级项。

> **修复记录**：清单六项全部升级（含 Roslyn 5.12 源生成器），锁文件同步；Release 严格构建 0 警告，全量测试通过——无 API 断裂。

**N-5（P3，已修复 2026-12-07）编辑器语言映射无测试。**
`ConfigTextFile.ToLanguageId`（json/ini/xml/yaml/script→shell，其余 plaintext）是替换 CodeEditor 后新增的接缝，只有截图冒烟证明「页面能渲染」，没有断言「高亮语言选对了」。5 条参数化用例即可锁死。

> **修复记录**：`ConfigTextFileTests` 新增 11 条 Theory（四类映射、大小写、log/plain/未知/空/null 回退 plaintext）。

**N-6（P3，观察，维持）跨层引用。**
`FlyEnv.Application` 有 34 个文件 `using FlyEnv.Infrastructure.*`，与架构文档 4.3 的分层图（Infrastructure 在 Application 之下）方向相反。当前是「应用层直接编排具体实现」的务实取舍，不影响正确性；但若准备做 Web/MCP 端，建议先收敛到 Core 端口。

> **裁决（2026-12-07）**：本轮不改。收敛需要为每个具体实现抽 Core 端口（34 文件连锁改动），收益只在「第二宿主」出现时兑现；触发条件写死为「开始做 Web/MCP 宿主」。在那之前以架构文档记录事实为准，不制造空壳端口。

### 8.3 评级更新

工程质量、代码规范、线程安全、进程安全、稳定性、安全均维持原评级（旧 P0/P1 已修复且无回归）；**性能**因 F-4/F-5/F-15/F-16 落地上调为「良好」；**i18n**：UI 壳 **100%（31×467）**，应用层交互面（cron 预设/校验、AI 模板名、通知标题/正文）**已本地化**，长诊断文案（`ApplicationStrings` 其余 49 条）待策略裁决。

### 8.4 仍未测（诚实声明）

- 无运行时剖析：启动耗时、RSS、GC 压力仍无数据，本文不臆造。
- 无模糊/渗透测试；F-14 提权 TOCTOU 仍在威胁模型内保留。
- Linux 仍为探索性 CI 腿，未做人工验收。
- 截图像素基线仅本机可信；runner 上只跑「非空白」冒烟。
