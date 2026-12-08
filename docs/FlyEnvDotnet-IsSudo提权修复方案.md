# FlyEnv.NET `isSudo` 提权修复方案

> 版本：v1.2（2026-12-02）
> 状态：**S1 + S2 + S3 全部落地**（范围与形态由评审拍板为「S1+S2+S3」/「方案 B 一次性自身 helper」）；唯一未验项是 §11.5 的 UAC 人工弹窗；落地实录见 §十一
> 范围：自定义模块执行项 `isSudo` 字段从「只存不用」到「真实提权执行」
> 关联：[FlyEnv-DotNet-架构设计方案.md](./FlyEnv-DotNet-架构设计方案.md) §15 特权机制 / §11.3 降级链；[FlyEnvDotnet-对比审计-完成进度.md](./FlyEnvDotnet-对比审计-完成进度.md) 3.6 节

> ⚠️ 本文 §一 ~ §十 是**方案原文（v1.0）**，保留以便回溯「当时为什么这么定」。
> 各阶段的实际落地结果、偏差、以及**没做到的部分**，一律以 §十一 为准——两者冲突时看 §十一。

---

## 一、现状核实（2026-12-01 逐项 grep 实测，不是转述文档）

| 事实 | 证据 | 结论 |
| --- | --- | --- |
| 字段存在且可编辑 | `CustomerModuleDefinition.cs:53`、`CustomerModulesView.axaml:123`（管理页 CheckBox） | ✅ 数据链路通 |
| 落盘 / 读盘正常 | `CustomerModuleStore` JSON 往返 | ✅ |
| **执行时完全不生效** | `CustomerModuleRuntime.TryBuildRequest` 只用 `CommandType/Command/CommandFile`，从不读 `IsSudo` | ❌ 核心缺口 |
| **运行页没有任何提权标记** | 全库 grep `IsSudo` 命中仅 Core 定义、`CustomerExecItemViewModel.cs:62`（暴露属性）、管理页 CheckBox | ❌ 与审计文档 137 行「在执行项上显示标记」**不一致**（文档夸大了现状，本文一并更正） |
| **全库零提权代码** | grep `runas` / `Verb=` / `WindowsPrincipal` / `manifest` 均无命中（无 `requireAdministrator` 清单） | ❌ 从零开始 |
| 执行统一走 `ICommandExecutor` | `CommandExecutionService`：`ProcessStartInfo` + `ArgumentList`，禁 shell（FLY-RED-4） | ✅ 有清晰接入点 |
| 杀树按 PID + `taskkill /T /F` | `ProcessTreeHelper.cs:26` | ✅ 不依赖父子关系存活 |

**用户可见后果**：勾了「需要管理员权限」的模块，运行起来静默失败——回显里只有一行 `[exit 5]` 或 `Access is denied`，用户不知道是权限问题，也不知道该怎么做。

---

## 二、demo（Vue3 原版）怎么做的

`demo/FlyEnv/src/shared/Sudo.ts`（sudo-prompt 的自研移植）：

1. 临时目录建 `command.bat`：`cd /d "<cwd>"` + `set ENV=...` + 用户命令；
2. 建 `execute.bat`：`call command.bat > stdout 2> stderr`，再把 `%ERRORLEVEL%` 写进 `status`（先写 `.tmp` 再 `move`，避免读到半截文件）；
3. `PowerShell Start-Process -Verb runAs -FilePath execute.bat -WindowStyle hidden` 弹 UAC；
4. **轮询**三个文件都出现（最长 120 × 1s）；
5. 读文件得 stdout/stderr/exit code；`1223` → `elevation_uac_cancelled`。

调用点 `demo/FlyEnv/src/fork/util/ServiceStart.ts:344`：`if (version.isSudo) → execPromiseSudo([shell,'-lc',inlineScript])`。

**可借鉴的三点**（与平台无关，直接吸收）：
- 输出用**文件**回传，不用管道——提权进程由 ShellExecute 启动，拿不到它的 stdio 句柄；
- 结果文件**先写 tmp 再 rename**，否则主进程会读到半截；
- 错误要**分类**（取消 / 启动失败 / 等待超时），不能一律 `exit -1`。

**不该照搬的两点**：
- 生成 `.bat` 等于把命令交给 `cmd` 解析（引号/`^`/`&` 转义坑多，且与 FLY-RED-4「不拼 shell」相悖）；
- 固定 1s × 120 的轮询对短命令太慢、对长命令不够准。

---

## 三、目标与非目标

**目标（验收即以此为准）**
1. 勾了 `isSudo` 的一次性执行项，在非管理员启动的 FlyEnv 里点「执行」，弹 UAC → 同意后**真正以管理员身份**执行，且**回显 stdout/stderr 与真实 exit code**。
2. 受管服务项同理，且**启动后能停**（主进程拿得到 PID 并按 PID 杀树）。
3. 已是管理员运行时不弹 UAC（直接执行）。
4. 用户点「否」/UAC 被策略禁用 → 明确、可读、可行动的提示（不是 `[exit -1]`）。
5. 未勾 `isSudo` 的项**行为零变化**（不许因为引入提权把普通执行也变慢/变复杂）。

**非目标（本期明确不做）**
- Linux/macOS 提权（pkexec/osascript）。本期在这些平台返回「不支持」的明确错误，不留半吊子实现。
- 常驻 helper 服务（架构 §15 的 Helper 白名单代理）：需要安装/签名/自更新，属于独立工程，且审计文档已裁决「不引入常驻提权进程，会改变启动链」。本方案是**一次性提权子进程**，不改启动链。
- 「记住该模块总是管理员运行」（免重复 UAC）：Windows 只能靠计划任务/服务绕开，超出本期。

---

## 四、方案对比

| | A：对齐 demo（生成 .bat + runas 启动 bat） | **B：一次性自身 helper（推荐）** | C：常驻 Helper 服务（架构 §15 完整形态） |
| --- | --- | --- | --- |
| 一次性执行拿输出 | ✅ 文件重定向 | ✅ helper 捕获后写结果文件 | ✅ 管道 |
| 命令行是否经 shell | ❌ 是（`cmd` 解析，转义风险） | ✅ 否（helper 内 `ArgumentList`） | ✅ 否 |
| 服务场景拿 PID | ⚠️ 需从 bat 里 `start /b` 再猜 PID | ✅ helper 直接返回 PID | ✅ |
| 新增入口 | 无 | `--elevated-run <request.json>`（**Avalonia 初始化前分流**，不影响正常启动链） | 独立 exe + 安装 |
| 与 FLY-RED-4 冲突 | 冲突（要写转义逻辑并长期维护） | 无冲突 | 无冲突 |
| 工作量 | 小 | 中 | 大（安装/签名/升级/卸载） |
| 风险 | 转义漏洞、UTF-8 代码页、杀软对 bat 敏感 | 自身 exe 需可定位（`Environment.ProcessPath`）；双进程生命周期 | 运维成本、残留 |

**推荐 B**，理由按权重：
1. **不需要 shell**：命令仍是「可执行文件 + 参数数组」，与现有 `CommandRequest` 同构，安全边界不退化（这是本项目最硬的红线之一）；
2. **一次做对**：一次性执行与服务启动共用同一条链路，不存在「服务能提权、执行不能」的半截状态；
3. **不动启动链**：helper 只在带 `--elevated-run` 参数时进入，正常启动路径一行不改（回应审计文档「引入会改变启动链」的顾虑）。

**B 的代价（如实）**：多一个进程模型、多一套「请求/结果」文件协议、多一类需要手工验证的失败路径（UAC 交互无法在 CI 自动点「是」）。

---

## 五、推荐方案（B）设计

### 5.1 分层与文件

| 层 | 新增/修改 | 内容 |
| --- | --- | --- |
| Core | 新增 `ElevationStatus`（枚举：`Elevated` / `NotElevated` / `NotSupported`） | 纯值，无 IO |
| Application | 新增 `IElevationService` | `Status`、`RunElevatedAsync(CommandRequest, ct)`、`SpawnElevatedAsync(CommandRequest, ct)` |
| Application | 改 `CustomerModuleRuntime` | `IsSudo && !已提权` → 走 `IElevationService`；否则走现有 `ICommandExecutor`（未勾选路径零变化） |
| Infrastructure | 新增 `WindowsElevationService` | 写请求文件 → `runas` 启自身 → 等结果文件 → 映射错误码 |
| Infrastructure | 新增 `ElevatedCommandHost` | helper 侧：读请求 → 执行（`ArgumentList` 或 spawn）→ 写结果 |
| Hosts.Desktop | 改 `Program.cs` | `--elevated-run` **在最前**分流（早于 Serilog 装配/Avalonia/单实例检查），执行完 `return` |
| Ui | 改 `CustomerModuleView` / `CustomerExecItemViewModel` | 行内「管理员」徽标（复用 `BadgeWarning` 语义）+ 点执行时的提权确认/失败提示 |
| Ui | 改 `CustomerModuleManagerViewModel` | 勾 `isSudo` 时给出说明文案（「执行时将弹出 UAC」），避免用户以为会自动免密 |

### 5.2 协议（关键：不拼 shell）

```
%LOCALAPPDATA%\FlyEnv\elevation\<token>\
  request.json    { fileName, arguments[], workingDirectory, mode: "run"|"spawn", outputPath }
  stdout.txt      （helper 写）
  stderr.txt      （helper 写）
  result.json     { exitCode, pid, startedAtUtc, error }   ← 先写 .tmp 再 rename
```

- `token` = 128bit 随机（`RandomNumberGenerator`），目录名即凭证；helper 校验目录 owner 为当前用户且 token 匹配，否则拒绝（防同机其他用户投递）。
- helper 从不接收命令行字符串，只读 `request.json` 的 `arguments[]` → `ProcessStartInfo.ArgumentList`，与主进程执行路径**同一份**构建逻辑（复用 `CustomerCommandLine.Split` 的产物，不重复实现）。
- 请求文件含用户命令内容 → 目录 ACL 收紧到「当前用户 + Administrators」，执行后立即删除（失败也删）。

### 5.3 两态分支

| 场景 | 主进程行为 |
| --- | --- |
| `IsSudo=false` | 完全走现有 `ICommandExecutor`（**不改一行**） |
| `IsSudo=true` 且**已是管理员** | 直接走 `ICommandExecutor`，不弹 UAC（否则每次执行都白弹一次） |
| `IsSudo=true` 且非管理员（Windows） | `runas` 启 helper → 等 `result.json` → 回填 `CommandResult` |
| `IsSudo=true` 且非 Windows | 返回 `CommandResult{ExitCode=-1, StandardError=提权暂不支持当前平台}` |
| UAC 被用户取消 | `Win32Exception.NativeErrorCode == 1223` → `StandardError =「已取消提权」`（本地化），**不当作程序错误** |
| helper 超时（默认 120s，可配） | 杀 helper，报「等待提权执行超时」 |

### 5.4 服务场景的 PID 归属（最容易翻车的点）

helper 用 `SpawnTreeAsync` 起子进程后**立即把 PID 写进结果文件并退出**。子进程不会随 helper 退出而死亡（当前实现不绑 Job Object），因此：

- ✅ 主进程拿到 PID → 现有 `taskkill /T /F` 杀树有效（按 PID，不依赖父子存活）；
- ⚠️ helper 退出后子进程短暂「无父」，若主进程此刻崩溃，靠既有 `PidPath` 落盘 + Reconciler 对账兜底；
- ⚠️ **不能**给 helper 加 Job Object（`KILL_ON_JOB_CLOSE`）——那会在 helper 退出时把服务一起杀掉。

### 5.5 安全边界（提权通道必须答的问题）

| 威胁 | 处置 |
| --- | --- |
| 同机低权用户伪造请求文件 → 让管理员替他执行命令 | 目录 ACL + owner 校验 + 128bit token + 一次性（执行后删除） |
| 请求文件被替换（TOCTOU） | 写入后 `FileShare.None` 打开校验内容哈希，helper 只认哈希匹配的请求 |
| 提权命令无痕 | 强制进审计流（`AuditPage`）：请求者、命令、mode、exit code、是否用户取消 |
| 提权进程继承主进程环境变量（含凭据） | helper 只传白名单 env（`request.json` 显式列出），不继承全部 |
| 杀软误报「程序自己提权自己」 | 文档标注已知风险；不做免杀对抗（不混淆、不加壳） |

---

## 六、分阶段落地（每阶段独立可验收，失败可停在上一阶段）

### S1：检测 + 提示（无提权，先让「勾了没用」变成「看得见」）
- `IElevationService.Status`（Windows：`WindowsPrincipal.IsInRole(Administrator)`，其余平台 `NotSupported`）。
- 运行页执行项行内加徽标：`IsSudo` → 「管理员」；非管理员时提示语为「执行将请求提权」。
- 执行前预检：非管理员 + `IsSudo` + 平台不支持 → 直接给出可读原因，不再静默失败。
- **验收**：勾选项在界面上有标记；截图基线新增一态（`customer-module-sudo`）；单测覆盖「非管理员 + IsSudo → 预期提示文案」。

### S2：提权执行（核心）
- `WindowsElevationService` + `ElevatedCommandHost` + `Program.cs` 分流 + 结果文件协议。
- 一次性执行与服务启动两条路径都接上；UAC 取消/超时/启动失败三类错误分类。
- **验收**：
  - 单测（不需要 UAC）：请求/结果序列化往返、token 不匹配拒绝、ACL 校验、错误码 1223 映射、结果文件半截（`.tmp` 未 rename）不误读；
  - 双进程集成测试（**不提权**跑同一 helper 代码，注入 `NoElevate` 测试开关）：输出回传、exit code、服务 PID 回传；
  - 真机手验（CI 不可覆盖，**如实标注为人工项**）：UAC 点「是」/「否」两条路径各一次。

### S3：打磨与降级
- UAC 不可用（组策略禁用 / 标准用户账户）→ 提示「请以管理员身份重启应用」+「以管理员重启」按钮（`runas` 启自身，复用同一启动参数）。
- 审计流接入 + 诊断页显示提权状态。
- i18n：新增 key（预计 8 个）× 8 语言包。

---

## 七、验收判据（可执行，不靠肉眼）

| 判据 | 手段 | 备注 |
| --- | --- | --- |
| 未勾 `isSudo` 的路径零行为变化 | 现有 `CustomerModuleRuntime` 测试全绿 + 新增「IsSudo=false 不调 IElevationService」断言 | 防「顺手把普通路径也改了」 |
| 已是管理员不弹 UAC | 单测：`Status=Elevated` 时 `IElevationService.RunElevatedAsync` **未被调用** | 注入式反证 |
| 提权失败有可读原因 | 参数化单测：1223 / 启动失败 / 超时 → 三种不同文案 | |
| 输出与 exit code 真实 | 双进程集成（NoElevate 模式）：跑 `cmd /c echo hi & exit 3` → 断言 stdout 含 `hi`、ExitCode=3 | 不用「看起来对」 |
| 界面有提权标记 | 截图基线新增形态 | 像素门禁 |
| UAC 真实弹窗 | 真机手验 | ⚠️ **无法自动化**，如实标注 |

---

## 八、风险与已知限制

| 风险 | 影响 | 处置 |
| --- | --- | --- |
| 自身 exe 定位 | 单文件/AOT 下 `Environment.ProcessPath` 可用，但若将来改为应用商店分发（不可自启 exe）会失效 | 启动时探测，失败降级为 S3 的「以管理员重启」 |
| 杀软对「自提权」敏感 | 可能误报/拦截 | 文档标注；不绕过安全软件 |
| UAC 交互不可测 | CI 永远只能测到「请求构造 + 结果解析」 | 真机手验清单化，版本更新时复跑 |
| helper 与主进程版本不一致（升级瞬间） | 请求/结果 schema 漂移 | `request.json` 带 `schema: 1`，helper 不认即报错退出 |
| 提权进程工作目录/环境不同 | 相对路径命令失败 | `request.json` 显式携带 `workingDirectory` 与 env 白名单；不回退到「继承主进程」 |
| 用户以为「勾了就免密码」 | 预期落差 | 管理页勾选时就写清「执行时弹出 UAC」 |

---

## 九、待决策（评审时需要拍板）

1. **范围**：只做 S1（检测+提示+以管理员重启），还是 S1+S2（真正单条命令提权）？
2. **实现形态**：B（自身 helper，推荐）还是 A（对齐 demo 的 bat 方案，工作量小但引入 shell 解析）？
3. **跨平台**：本期 Windows only（Linux/macOS 明确报不支持），还是同步做 pkexec/osascript？

---

## 十、与既有文档的一致性修订

- 审计文档 137 行「`isSudo` … 在执行项上显示标记」**不成立**：运行页当前无任何标记，本方案 S1 才补上。评审通过后一并更正该行。
- 审计文档 101 行「不迁移 WindowsElevationMethod（无 helper 常驻提权进程，引入会改变启动链）」：本方案 B 是**一次性**提权子进程，不改正常启动链（仅 `--elevated-run` 分流），与「不引入常驻 helper」的裁决不冲突。

---

## 十一、落地记录（v1.1，2026-12-01 实测）

评审结论：**范围 = S1+S2+S3**；**形态 = B（一次性自身 helper）**。以下按阶段记录「计划 → 实际」。

### 11.1 S1 检测 + 提示（✅ 全部落地）

| 计划项 | 实际 | 证据 |
| --- | --- | --- |
| `IElevationService.Status` | 落地，`WindowsElevationService` 用 `WindowsPrincipal.IsInRole` 并**缓存**（进程生命周期内不变）；非 Windows 落 `UnsupportedElevationService` | `src/FlyEnv.Application/Execution/IElevationService.cs` |
| 执行项行内徽标 | 落地，**三态**：`Elevated`→「管理员」/ `NotElevated`→「管理员 · 执行时确认」/ 其余→「需管理员 · 当前平台不支持」 | `CustomerExecItemViewModel.SudoText`、`CustomerModuleView.axaml` |
| 执行前预检 | 落地：不支持 → 直接返回 `ExitCode=-1` + 可读原因；**不在 isSudo=true 时静默降级**（单测 `Unsupported_platform_reports_readable_error` 断言普通执行器调用次数为 0） | `CustomerModuleRuntime.RunOnceAsync` |
| 截图基线新增一态 | 落地：`customer-module-sudo`（浅色）+ `customer-module-sudo.dark`，基线总数 20 → **22** | `tools/FlyEnv.Ui.Shots/Program.cs` |

### 11.2 S2 提权执行（✅ 全部落地）

| 计划项 | 实际 | 证据 |
| --- | --- | --- |
| `ElevatedCommandHost` + 协议 | 落地：`request.json` / `result.json`（`.tmp` → `Move(overwrite)` 原子落盘），`schema:1` 不认即退出 | `src/FlyEnv.Infrastructure/Elevation/ElevationProtocol.cs`、`ElevatedCommandHost.cs` |
| `Program.cs` 分流 | 落地：`--elevated-run <dir> --token <hex>` 在 Serilog/Avalonia/单实例**之前**返回，正常启动链零改动 | `src/FlyEnv.Hosts.Desktop/Program.cs` |
| token 三重校验 | 落地：工作目录内 token 文件 == 请求体 token == 命令行 token，常量时间比较 | `ElevatedCommandHost.TokenMatches` + 单测 `Token_mismatch_refuses_to_execute` |
| 一次性执行 / 服务启动两条路径 | 落地：`RunElevatedAsync` / `SpawnElevatedAsync`（spawn **刻意不加 Job Object**——提权子进程必须比主进程活得久） | `WindowsElevationService`、`CustomerModuleRuntime.StartProcessAsync` |
| UAC 取消 / 超时 / 启动失败分类 | 落地：`Win32Exception.NativeErrorCode == 1223` → `Canceled`；软超时 120s + helper 宽限 20s；启动失败走 `launchFailed` | 同上 |

**分层纠正（计划里没预见的坑）**：`WindowsElevationService` 一开始写在 Infrastructure，编译立刻炸——Infrastructure 不引用 Application，而 `IElevationService` 在 Application。**实现被移到 `src/FlyEnv.Application/Execution/`**，协议与 helper 宿主留在 Infrastructure（两边都能用）。

### 11.3 S3 打磨与降级（⚠️ 部分落地，逐条如实标注）

| 计划项 | 状态 | 说明 |
| --- | --- | --- |
| 降级入口「以管理员身份重启」 | ✅ | `TryRestartElevated()` 以 `--pipe flyenv.desktop.elevated-<guid>` 拉起**独立管道**的新实例；入口仅 `NotElevated` + 存在 isSudo 项时可见。**2026-12-07 补**：管理页编辑器勾选「需要管理员权限」后就地出现同一入口（`CustomerModuleManagerViewModel.CanRestartElevated`），不必先保存再去模块页找按钮；截图 `customer-manager-sudo`（浅/深）进基线 |
| 单实例互斥随管道名派生 | ✅（2026-12-07 修复） | 此前互斥名固定为 `Global\FlyEnv.Desktop`：提权重启即使换了管道，新实例仍会被旧实例挡回，而旧实例随后 `Shutdown()`——用户看到的是「点重启，应用直接消失」。现默认管道保留原名，非默认管道派生 `Global\FlyEnv.Desktop.<pipe>`（`DesktopBootstrapper.Runtime.cs:116`） |
| 重启后退出旧实例 | ✅ | `CustomerModulePage.ExitForElevatedRestart()` → `desktop.Shutdown()`。**不跑「全部停止」**：换身份不是退出语义，运行中的服务由新实例按 PID 接管；无桌面生命周期时只记一行 stderr，**绝不 `Environment.Exit`**（会连带杀宿主进程） |
| 审计流接入 | ✅ | `CustomerModuleRuntime` 新增 `IAuditSink` 注入，提权执行/提权 spawn 各写一条 `AuditCategory.Privilege`（动作 `RunElevated`/`SpawnElevated`，含命令、退出码、是否被 UAC 取消）。**只记提权路径**，普通执行不记（否则审计被高频噪声淹没）。审计写盘失败不让命令失败（单测 `Audit_failure_does_not_fail_the_command`） |
| 诊断页显示提权状态 | ✅ | `DiagnosticsViewModel` 第 5 个 ctor 参数 `Func<ElevationStatus>?`（绑 `CustomerRuntime.ElevationStatus`，与执行项徽章同一事实源）；工具条新增「运行权限：管理员（已提权）/ 标准用户 · 提权项执行时会请求确认 / 标准用户 · 当前平台不支持提权」。构造期即赋值，首屏与截图不依赖"点过刷新"。截图 `diagnostics`（浅/深）进基线 |
| i18n | ✅ | 6 个 sudo key × 31 个包**全部真本地化**（此前 28 个是英文占位）；同时新增 4 个诊断页 key，31/31 覆盖，每包 386 → **390 key**。判据从"有 key"升级为"与 en-US 文案不同"，由 `SudoAndDiagTexts_AreLocalized_NotEnglishPlaceholders` 锁定（删/占位即红） |

### 11.4 判据达成情况（对应 §七）

| 判据 | 结果 |
| --- | --- |
| 未勾 `isSudo` 零行为变化 | ✅ `Non_sudo_item_never_touches_elevation` + `Plain_run_writes_no_audit` |
| 已是管理员不弹 UAC | ✅ `Already_elevated_does_not_prompt_again`（注入式反证：把分支改成「Elevated 也走提权」→ 该用例确实变红，已回退） |
| 提权失败有可读原因 | ✅ 不支持 / 取消 / 超时 / 启动失败各有独立文案 key |
| 输出与 exit code 真实 | ✅ `ElevationProtocolTests`：真跑 `cmd /c echo` 断言 stdout 与退出码透传 |
| 界面有提权标记 | ✅ 像素门禁：把 `DarkBadgeWarningBg` 改成浅色注入 → **仅** `customer-module-sudo.dark.png` 变红（3750 px，(90,126)-(210,206)）（当批基线 22 张；第八批并入诊断页后为 24 张），回退后全绿 |
| UAC 真实弹窗 | ⚠️ **人工项，未验**：需要真机点「是」「否」各一次（见 11.5） |

### 11.5 仍需人工完成的一步（无法自动化）

1. 以**标准用户**（非管理员）启动应用，打开任一 isSudo 执行项，点「执行」→ UAC 弹窗点**是** → 回显出现命令真实输出。
2. 同一步骤，UAC 点**否** → 回显出现「已取消（未获得管理员权限）」，**不是**权限拒绝的原始报错。
3. 组策略禁用 UAC 提升（或标准用户被拒）→ 头部出现「以管理员身份重启」→ 点击 → 新实例为管理员、旧实例退出、运行中的服务在新实例里显示为接管态。

> 这三步在 CI 与本机沙箱都跑不了（弹窗需要真实交互、`runas` 被安全策略拦截），故列为**交付前人工验收清单**，不冒充「已验证」。

### 11.6 收尾时「顺手撞见」的两个缺陷（都不是计划里的，但都由这次收尾的截图暴露）

**① 诊断页「暂无告警」从来没被画出来过。**
诊断页此前不在截图基线里。这次为了给「运行权限」一行留证据，把整页纳入门禁，第一张图就看出告警区是一块**空白白条**。逐层拆解后是两个问题叠加：

| 层 | 缺陷 | 证据 |
| --- | --- | --- |
| 结构 | `ListBox` 常显：空列表会画一整条 `Surface` 白底，把叠在上面的占位文字压住 | 占位控件 `IsVisible=True`、bounds `(448,37,81,26)`，但整块区域**零非背景像素** |
| 布局 | 列表隐藏后父 `Grid` 塌成 0 高，占位被裁掉 | 修结构后仍不可见；给 `Grid` 补 `MinHeight="100"` 后文字出现在 y=354..367 |

修法：列表按 `HasAlerts` 显示（VM 属性，不是 code-behind 赋值——顺便可单测），`Grid` 补最小高度。
反证：把列表改回常显 → 门禁 **2/24 红**，`diagnostics(.dark).png` 各 97,368 px、`976×100` 区域密度 100%；回退后 24/24 PASS。

**② 截图内容曾依赖源文件行尾。**
演示配置是 C# **原始字符串字面量**，它保留源码的行尾。我用 python 文本模式改 `Program.cs`（Windows 下 `open(..., "w")` 会把 `\n` 翻成 `\r\n`），于是编辑器状态栏从 `181 B · LF` 变成 `191 B · CRLF`，门禁报 `customer-module-config` 红——**代码逻辑一行没动**。
修法：截图工具写盘前统一 `Replace("\r\n", "\n")`；截图内容不再取决于"谁用什么工具改过源码"。

> 结论：**门禁的价值不在"它绿了"，而在"它红过，且红得指向真缺陷"**。这两个缺陷都是肉眼评审三次都没发现、被像素基线一眼揪出来的。
