# FlyEnv.NET 对比审计：与 demo（Vue3 原版）完成进度

> 审计基线：2026-11-30　｜　对照对象：`demo/FlyEnv`（Vue3 原版）与 `src/`（.NET/Avalonia 版）
> 方法：demo 组件目录逐一盘点（Module.ts / Index.vue / aside.vue 三件套）与 .NET `[ServiceModule]` 注册表、Ui 页面清单做归一化（忽略连字符/大小写）比对。
> **2026-11-30 执行更新**：按本报告建议落地了「i18n 批量补语言（2→8）」与「设置分区补齐（开机自启/自动启动服务）」；主题项经复核发现已实现（审计误报），已修正下表。**同日晚些时候**：代码字体（codeFont/codeFontSize）落地，配置/日志/审计文本框统一切换为可配等宽字体且保存即时生效；剩余设置分区逐项裁决（见 3.4）。**再后**：AutoHide（启动隐藏到托盘）落地，closeToTray 由"只存不生效"改为真正生效，并修掉导致"窗口关了进程还在"的关停死锁（见 3.4）。**再后**：自定义模块基础批次落地（`customer-modules.json` + 运行时扩展注册 + 三页签页 + 一次性执行/服务 PID 启停，见 3.6.1）；同时更正 `/setup` 行——demo 的 `/setup` 就是设置页，不存在"首次运行向导"缺口。**最后（本批）**：自定义模块**图形化增删改**落地——新增全局页「自定义模块」，保存后即时生效（落盘 → 注册表注销/注册 → 页面表同步 → 侧栏重建），并补齐运行期注销契约（官方模块受保护不可注销）。**2026-12-01 续**：配置/日志图形化编辑（AvaloniaEdit）+ 内嵌终端 + headless 截图链路；**再续**：内嵌终端的 stdin **端到端**闭环——自托管回声夹具 `tests/FlyEnv.EchoFixture` 让"写进去的字节真的被进程读到并回显"可断言，并以注入式反证确认用例不是空转。**第四批**：主窗口纳入截图链路（组合根装配抽成 `DesktopComposition` 单一事实源），并据截图修掉 5 个真实缺陷（侧栏被全局菜单挤到只剩 5 行、工具栏 36px 让位浪费、`端口 {0}` 原样露出、状态栏"运行中"重复、启动组顺序不确定），见 3.6.4。**第五批**：视觉回归从"人眼看图"升级为**像素基线门禁**——18 张截图（浅色 11 / 深色 4 / 窄窗 2）与入库基线逐像素比对，`tools/ui-visual-gate.sh` 一条命令判红绿；建立基线的前提（两次独立运行逐像素一致）先被证伪两次才成立，深色形态一次照出 3 处主题色快照遗漏、窄窗形态照出侧栏比例失衡，均见 3.6.5。**第六批**：清偿第五批留下的 badge 遗留项——把"深色偏色"量化成 2.0:1 / 2.7:1，改为底/字成对定义（5.3–6.2:1）并新增 FLY1502 与单测兜底，同时新增「徽章族」两态截图（20 张门禁）；`isSudo` 只出方案未改码（见 [FlyEnvDotnet-IsSudo提权修复方案.md](./FlyEnvDotnet-IsSudo提权修复方案.md)），并更正 3.6.1「执行项上显示标记」的不实表述。详见 3.6.6。**第七批**：`isSudo` 按评审结论（S1+S2+S3 / 方案 B 一次性自身 helper）**真实落地**——UAC 提权执行、`--elevated-run` 启动分流、token 三重校验、UAC 取消/超时/启动失败分类、「以管理员身份重启」降级入口、`AuditCategory.Privilege` 审计留痕；截图基线 20 → **22** 张（浅色 13 / 深色 7 / 窄窗 2，新增 isSudo 三态徽章形态），并以注入式反证逐条确认探针会红，见 3.6.7；同时发现并修掉一条"永远不会红"的语言包门禁（`StringCatalog.Get` 回退掩盖漏 key）。UAC 真实弹窗仍是**人工验收项**。**第八批（2026-12-02）**：撤掉第七批留下的两条「未做」——诊断页补「运行权限」三态、28 个包的 sudo 文案从英文占位改为真本地化（每包 386 → 390 key）；同时把诊断页纳入截图基线，第一张图就照出「暂无告警」从来没被画出来（空 ListBox 白底遮挡 + 列表隐藏后 Grid 塌陷），并发现截图内容曾依赖源文件行尾；基线 22 → **24** 张，见 3.6.7(7)。

## 一、结论速览

| 维度 | demo（Vue3） | .NET 版现状 | 完成度 |
|---|---|---|---|
| 服务模块 | 71 个完整模块（三件套） | 68 个（59 个与 demo 对齐 + 8 个 .NET 新增 + 1 个示例） | **83%**（59/71） |
| 模块侧栏运行态 | AsideSetup + ModuleTab | ModuleRuntimeStore + ModuleItem + 导航页缓存（架构重构已收敛） | ✅ 已对齐 |
| 模块页页签 | Index.vue 自组合（配置/日志组件） | 通用 5 页签（服务/包/配置/错误日志/访问日志）+ 扩展位 | ✅ 等价 |
| 全局页 | ServiceManager/Conf(设置)/AppLog/About/VersionManager 等 | 总览/设置/日志中心/软件更新/关于 + 诊断/审计（.NET 独有）+ 启动组 | ✅ ~90% |
| i18n | **31 个语言包** | **31 个**（与 demo 语言清单一致，数据驱动已就绪） | **100%**（31/31） |
| 设置分区 | Setup 组件 **22 个分区** | 对应 14 区（语言/主题/关闭即托盘/启动隐藏/AutoHide/开机自启/自动启动服务/代理/模块显隐/自动检查更新/UI字体/代码字体/许可证/部分 UI 配置）+ 启动组/诊断/审计/日志页签；剩余 7 区已逐项裁决不迁移/暂缓 | **~75%** |
| 托盘 | 独立 tray 进程页 | TrayIconController（显示/全部启动/退出） | ✅ 基础等价 |
| 设置页路由 `/setup` | 有（**即设置页**，非独立向导） | SettingsView（形态对应） | ✅ 非缺口（原「首次运行向导」判定为审计误报，2026-11-30 复核） |
| 自定义模块 CustomerModule | 有 | **图形化增删改已落地**（`global:customer-modules` 管理页 + 保存即时生效 + 侧栏重建）；运行面三页签 + 一次性执行/服务 PID 启停 | **~90%** |
| 自定义模块管理页 | 有（Host 页内增删改） | 有（全局页：列表 + 编辑器 + 执行项行编辑 + 二次确认删除） | ✅ 形态对应 |
| 终端执行 XTermExecDialog | 有 | 有（`TerminalWindow` + `TerminalSessionFactory`；stdin 保持可写、输出逐行实时、可停止；**stdin 端到端由真实子进程夹具验证**） | ✅ 形态对应（2026-12-01） |
| 配置/日志编辑（EditorConfig） | 有（CodeMirror 类编辑器） | 有（TKCode.Arc CodeEditor：行号 + JSON/INI/XML/YAML 高亮 + 脏标记 + 保存/还原 + 原子写 + `.bak`） | ✅ 形态对应（2026-12-01，2026-12-06 换 CodeEditor） |
| AI 助手组件 | 有（Ollama 对话 + 提示词 + 引导修复 Task） | 有（`global:ai-chat` 页：流式对话/提示词模板/会话持久化；Task 未迁移） | **~70%**（核心面，2026-12-01） |
| 定时任务 Cron | 有（任务表 + cron 调度 + 系统计划任务列表） | 有（`global:cron` 页：表达式解析/轮询调度/输出落盘/立即执行） | **~75%**（核心面，2026-12-01；系统计划任务列表未迁移） |
| **后端深度**（.NET 独有） | — | 看门狗/三层探活监控/审计/快照 CAS/更新编排 L0-L4/站点+证书+vhost/隧道 cloudflared/shim（`php -v`）/PID 对账/IPC 多宿主 | ⭐ demo 无此层 |
| **界面视觉核验** | 浏览器里看得见 | `tools/FlyEnv.Ui.Shots`：**24 张真实渲染 PNG**（浅色 14 / 深色 8 / 窄窗 2，含徽章族、isSudo 徽章两态与诊断页两态，Headless+Skia），并与入库基线逐像素比对——有差异即判红（`tools/ui-visual-gate.sh`） | ✅ 门禁化（2026-12-02 第八批扩至诊断页） |

## 二、模块覆盖明细（核心差距）

### 2.1 已对齐：27 个（含别名归一）

`apache nginx caddy frankenphp tomcat php mysql mariadb mongodb postgresql clickhouse qdrant elasticsearch meilisearch typesense memcached redis rabbitmq mailpit ollama pureftpd(=pure-ftpd) minio node java bun deno rust dotnet golang ruby python git consul etcd`

### 2.2 demo 有而 .NET 未移植：剩余 ~12 个（全部为管理面/依附型）

> **2026-11-30 移植五批**：①数据/语言类 6（etcd/typesense/qdrant/bun/deno/rust）；②perl/zig/erlang/zincsearch/neo4j；③flutter/gradle/swoole-cli/rustfs；④CLI 型 8（mkcert + AI 助手 7）；⑤**服务型 9**：cloudflared(网络)/cliproxyapi+n8n(AI)/httpserver(WebServer)/roadrunner(语言)/temporal+temporalcli(治理)/ftpsrv(FTP)/numa(DNS)——单二进制服务全部对齐 InstallableModuleBase 管线。

**剩余（全部需新形态，不宜套简单模块管线）**：
- **mcp**：MCP 服务器管理面（配置型 UI，非安装服务）
- **startupgroup / tools / dns**：宿主管理界面（startupgroup/hosts 已以全局页/站点协调器形态存在）
- ~~**cron**~~ ✅ **2026-12-01 已落地为全局页**（`global:cron`：cron 表达式解析 + 轮询调度 + 输出落盘，见 3.6.4；demo 的「系统计划任务」列表未迁移）
- **cloudflaretunnel**：cloudflared 的隧道配置 UI（数据面已由 TunnelCoordinator 承载）
- **phppm**：PHP-FPM 进程管理（依附 php 模块的子服务）
- **openclaw**：AI 交互面板（UI 形态）
- **hosts**：hosts 文件编辑器（已由 SiteCoordinator 承载）

> 精确口径：71 − 59 = **12 个**（与上面列名的 9 项差额为两批对齐判定的边缘组件，如 demo Host/CustomerModule 宿主页）。

**结论：凡"可安装 + 可探测版本 + 可启停"形态的 demo 模块已 100% 对齐**；剩余均为宿主管理面、依附型子服务或 UI 面板，应按各自形态设计推进，不属于模块移植范畴。

> 部分能力已以**非模块形态**存在：`cloudflared`/`cloudflare-tunnel` → TunnelCoordinator（站点隧道托管）；`hosts` → SiteCoordinator（hosts 文件 + 证书 + vhost）；`startupgroup` → 全局启动组页；`cron` → 全局定时任务页（2026-12-01）。按模块形态移植仍有 41 个缺口。

### 2.3 .NET 独有（demo 无对应模块形态）：8 + 1

`adguardhome composer docker emqx frpc frps nacos solr` + `sample-declarative`（声明式示例）

## 三、功能面对照

### 3.1 模块运行态（已对齐，2026-11-29 重构完成）

demo 每模块 `aside.vue`（开关/版本/组操作）+ `Module.ts` 声明 → .NET `ModuleRuntimeStore`（唯一启停所有者）+ `ModuleItem`（侧栏）+ `NavigationService` LRU 缓存（切页不丢状态）。启停实现点 5→1，显示名/IsService/Order 单一事实源 + 契约测试锁定。

### 3.2 模块页

demo `Index.vue` 自组合页签 → .NET 通用 5 页签（`TabService/TabPackages/TabConfig/TabErrorLog/TabAccessLog`）+ 扩展位机制（`ext:site` 站点管理、`ext:php-ext` PHP 扩展）。demo 的 Conf 组件（148 行通用配置编辑器）能力对应 .NET TabConfig。

### 3.3 全局页对照

| demo | .NET | 状态 |
|---|---|---|
| ServiceManager | ServiceOverviewPage | ✅ |
| Conf（设置） | SettingsPage | ⚠️ 分区见 3.4 |
| AppLog / Log | LogCenterPage | ✅ |
| VersionManager | UpdatePage（A8 更新编排，超出 demo） | ✅ 超集 |
| About | AboutPage | ✅ |
| StartupGroup（模块形态） | StartupGroupPage（全局页形态） | ✅ 形态不同 |
| — | DiagnosticsPage / AuditPage | ⭐ .NET 独有 |

### 3.4 设置分区差距（demo Setup 22 区 vs .NET）

demo 22 区：AI / About / AppFont / AutoHide / AutoLanch / AutoStartService / AutoUpdate / BrewSrc / CodeFont / EditorConfig / ForceStart / LangSet / Licenses / MacPortsSrc / ModuleShowHide / ProxySet / RestPassword / Theme / Tool / TrayStyle / UIConfig / WindowsElevationMethod。

**.NET 已对应 14 区**：LangSet（语言下拉 + 持久化）、Theme（浅色/深色/跟随系统）、AutoLanch（写 HKCU Run 键）、AutoStartService（启动执行全部启动）、AutoUpdate（开关 + 启动链路，检查后端为占位）、ProxySet（开关 + host:port）、ModuleShowHide（hiddenModules + 侧栏实时同步）、AppFont（uiFont）、**CodeFont（2026-11-30 落地）**、**AutoHide（2026-11-30 落地）**、About/Licenses（关于页）、UIConfig（部分）、ForceStart（按幂等边界有意不迁移）、以及 .NET 独有的启动组/诊断/审计/日志中心页签。

**AutoHide 落地细节（2026-11-30）**：新增 `autoHide` 设置键与勾选项（8 语言包同步，i18n 241→243 key）。启动时 `App` 不再把窗口挂到 `ClassicDesktopStyleApplicationLifetime.MainWindow`，生命周期因此不会自动 `Show()`（避免"先显示再隐藏"的窗口闪现），托盘「显示主界面」仍可随时 `Show()` 出来。同时把桌面生命周期改为 `ShutdownMode.OnExplicitShutdown`：窗口关闭不再隐式结束进程，改由 `MainWindow` 走完"停服 → 关闭窗口 → 显式 `Shutdown()`"后退出；`desktop.Exit` 统一 `Dispose()` 主窗口（此前该 `Dispose` 从未被调用）。`closeToTray` 从"只存不生效"改为真正生效：`true` 关闭缩托盘、`false` 关闭即停服退出。

**顺带修掉的退出死锁（真实 bug，非本轮引入）**：`IpcRouter.DisposeAsync` 结尾的裸 `await Task.Yield()` 会捕获**已停止的 Avalonia Dispatcher 同步上下文**，而 `Program` 在主线程用 `GetResult()` 同步等待关停 → 续体永远排不上，表现为"窗口关了、进程还在"。修复：路由关停改为同步完成的 `ValueTask`（本就无异步工作），并在 `Program` 关停期间临时摘掉环境同步上下文，使关停链路等价于全程 `ConfigureAwait(false)`。实测关闭窗口后进程 <250ms 内退出，日志依次输出「生命周期退出 → 关停组合根 → 关停完成」。


**CodeFont 落地细节（2026-11-30）**：新增 `codeFont` + `codeFontSize` 两个设置键；Ui 层新增 `CodeFontManager`，以 App.Resources 的 `CodeFontFamily`/`CodeFontSize` 为单一事实源，`App.axaml` 新增 `TextBox.code` 样式；配置/日志/审计/设置页配置编辑器四处硬编码 `Consolas` 改为 `Classes="code"`，保存设置即时生效（不再需要重启）。顺带修掉设置页 `AutoCheckUpdates` 勾选框重复渲染的问题。

**剩余 9 区经复核，裁决如下**（不再计入"待补齐"）：

| demo 分区 | 裁决 | 依据 |
|---|---|---|
| AutoHide | **已落地（2026-11-30）** | 启动不挂 `MainWindow` → 生命周期不自动 Show，托盘常驻；关闭/退出语义改 `OnExplicitShutdown` 并显式 Shutdown（详见上方落地细节） |
| EditorConfig | 部分 | 字体族/字号沿用应用设置，深浅色随应用主题切换；Monaco 的 theme/lineHeight 细项未做（CodeEditor 令牌由 Arc 主题统一管理） |
| BrewSrc / MacPortsSrc | 不迁移 | macOS 包源（Homebrew/MacPorts），Windows 版无对应 |
| RestPassword | 不迁移 | demo 是 FlyEnvHelper 本地 Web 服务的访问密码；.NET 版无该 helper 进程 |
| TrayStyle | 不迁移 | Linux 桌面托盘弹出菜单样式（modern 在部分桌面异常时切 classic）；.NET 用 Avalonia `NativeMenu`，渲染由平台决定，无等价可调项 |
| WindowsElevationMethod | 不迁移 | 在 UAC 直提与 helper 常驻两种提权模型间切换；.NET 版无 helper 常驻提权进程，且引入会改变启动链 |
| Tool | 未评估 | demo 为第三方工具/源管理入口，需先确认 .NET 版是否已有等价能力，暂不计入完成度 |
| AI | **已落地（2026-12-01）** | demo 的 AI 分区（API 地址 / 模型选择 / 重置）已并入独立 AI 助手页的连接设置区（见 3.6.3）；不属设置分区计数 |

### 3.5 i18n（原最大单项差距，已大幅收窄）

demo：31 个语言包（ar/az/bg/bn/cs/da/de/el/en/es/fi/fr/hr/hu/id/it/ja/ko/nl/no/pl/pt/pt-br/ro/ru/sv/tr/uk/vi/zh/zh-hant）。
.NET：**31 个**（zh-CN、zh-Hant、en-US、ja-JP、ko-KR、de-DE、fr-FR、es-ES、ru-RU、pt-BR、it-IT、pt-PT、nl-NL、pl-PL、tr-TR、uk-UA、id-ID、vi-VN、sv-SE、da-DK、nb-NO、cs-CZ、ro-RO、fi-FI、hu-HU、el-GR、bg-BG、hr-HR、ar-SA、az-AZ、bn-BD，各 **467** key 全量对齐；2026-12-07 第九批把 28 个包残留的英文占位（侧栏搜索/空结果、站点 SSL、下载目录等 44 项）全部真本地化，并清掉界面里最后一处硬编码中文；同日后置审计 N-1 修复新增 `ui.notify.dismiss`，N-2 交互面再补 31 个 `app.*` key（cron 预设/校验、AI 模板名、通知标题/正文），各包 436→467），管线数据驱动（内嵌 JSON + culture 注册），**补语言只需加 JSON 文件 + 一行注册**，无代码改动。

### 3.6 demo 有而 .NET 无的 UI 能力

- ~~`/setup` 首次运行向导~~（2026-11-30 复核：demo `/setup` 即设置页路由，Setup/Index.vue 为分区集合，.NET SettingsView 已形态对应——非缺口）
- ~~`CustomerModule` 用户自定义模块~~（2026-11-30 两批落地：① 定义持久化 + `RegisterExtension` 运行时注册 + 自定义页三页签 + 一次性执行/服务启停；② **图形化增删改管理页 + 保存即时生效**；剩 `isSudo` 提权提示与侧栏互斥联动）
- `XTermExecDialog` 内嵌终端执行 —— ✅ 2026-12-01 已落地（见 3.6.2）
- `AI` 助手组件 —— ✅ 2026-12-01 已落地**核心面**（Ollama 流式对话 + 提示词模板 + 会话持久化，见 3.6.3）；demo 的 macOS 专属引导修复 Task 未迁移
- `Feedback` 反馈、`FloatBtn` 浮动按钮、`AppDrawer` 应用抽屉、`Capturer`
- `FlyEnvHelper` / `LanguageProjects`（demo 的辅助进程/项目语言页）

### 3.6.1 自定义模块（2026-11-30 基础批次）

demo 的 `CustomerModule` 是**用户运行时声明**的模块（三件套 + 执行项 + 配置/日志路径 + PID），与官方模块的编译期三件套不同源。.NET 版对接方式：

| 关注点 | 实现 | 说明 |
|---|---|---|
| 定义来源 | `customer-modules.json`（运行目录根，带 `version`） | 与 `settings.json` 同目录；缺失=空集，损坏=空集+告警（fail-closed） |
| 注册 | `IModuleRegistry.RegisterExtension` | 既有扩展口，**不碰 X7 源生成**，官方模块单一事实源（P7/FLY701）不受影响 |
| 标识校验 | `CustomerModuleRules.IsValidId`（kebab-case，≤64） | 标识会进页面 Id/分组键/日志名，必须强校验（防注入） |
| 页面 | `CustomerModulePage`（执行项/配置/日志三页签） | `PageRegistrar` 按 `ModuleDescriptor.IsCustomer` 分支，不走通用模块页（无包/无档案） |
| 一次性执行 | `ICommandExecutor.RunAsync` | 命令字符串先切分（支持引号），**经 ArgumentList 不经 shell**（FLY-RED-4）；需要管道/重定向请用 `CommandType=File` |
| 服务启停 | `SpawnTreeAsync` / `KillTreeAsync` | 复用既有执行器（P12 复用优先），未另建进程管理平行实现；PID 记内存 + 可选 `pidPath` 落盘 |
| 生命周期 | 描述符 `IsService=false`；`LifecycleFlags()/QueryableFlags()` 排除 `IsCustomer` | 自定义模块无 `PlatformProfile`，不进「全部启动」与 MCP 查询面 |
| **图形化编辑（2026-11-30 第二批）** | `CustomerModuleManagerViewModel` + `global:customer-modules` 全局页 | 新建/编辑/删除；模块级与执行项级配置/日志路径都可用「名称\|路径」多行文本编辑（执行项级用折叠区），编辑保存不会清空 JSON 手写字段 |
| **保存即时生效** | 校验 → 原子写盘 → 注销旧注册 → 注册新描述符 → 页面表同步 → 侧栏重建 | 顺序不可倒：磁盘是跨会话事实源，落盘失败则不动运行时；改名会同时清掉旧 id 的注册与页面 |
| **运行期注销契约** | `IModuleRegistry.TryUnregisterExtension` / `IPageRegistry.Unregister` | 官方模块（构造期注入的 X7 结果）受保护不可注销，避免侧栏与可装配集合漂移 |
| 删除防误触 | 二次点击确认 | 第一次点击只提示目标，切换选中即清除待确认态（无弹窗依赖，可单测） |

**仍缺（如实标注）**：`isSudo` 提权交互（**更正 2026-12-01：此前记为"并在执行项上显示标记"，实测运行页无任何标记**——全库 `IsSudo` 命中仅 Core 定义、`CustomerExecItemViewModel` 的只读属性与管理页 CheckBox；修复方案见 [FlyEnvDotnet-IsSudo提权修复方案.md](./FlyEnvDotnet-IsSudo提权修复方案.md)，待评审）、侧栏对"互斥模式下哪个执行项在跑"的联动展示（互斥本身在 `CustomerModuleRuntime.StartServiceAsync` 已生效：启动前先停同模块其他项）、执行项路径的存在性校验（当前只校验非空）、AI 助手面板。

### 3.6.2 配置图形化编辑 + 内嵌终端 + 截图链路（2026-12-01 第三批）

三个此前标注为缺口的 UI 能力在本批一起收口。

**(1) 配置/日志图形化编辑（E-1）**

| 关注点 | 实现 | 为什么这样做 |
|---|---|---|
| 编辑器 | `TKCode.Arc.Editor.Controls` **1.3.3-preview.11**（Avalonia 12.2.1） | 2026-12-06 按"基于 CodeEditor"的要求替换 AvaloniaEdit：Monaco 架构（piece tree、多光标、撤销、89 种语言 Monarch 高亮）；因该控件要求 Avalonia ≥12.2，全库同步升级到 12.2.1 |
| 数据面 | `Application/TextFiles/ConfigTextFile`（纯逻辑，可单测） | 读：BOM/编码/行尾识别 + 4 MiB 上限；写：按原编码与行尾还原、先写 `.tmp` 再原子替换、替换前留一份 `.bak` |
| **保真** | 写回不改变字节布局 | 否则"用 UTF-8 覆盖 GBK 配置"或"把 CRLF 全改成 LF"会在用户不知情时改坏文件 |
| 非 UTF-8 保护 | `HadInvalidBytes` → 只读 + 警示 | 按 UTF-8 读已丢字符，再写回等于把丢字符固化；宁可只读也不许写坏 |
| 脏标记 | `IsDirty` 忽略行尾差异比较 | `\r\n` ↔ `\n` 不算改动，避免"没动却亮着未保存" |
| 保存 | 校验可写 → 原子写 → 刷新快照与元信息 → 清脏标记 | 磁盘是事实源；外部并发修改只提示不阻断（用户已明确按保存，以编辑器内容为准） |
| 语法 | `ConfigTextFile.ToLanguageId`：json/ini/xml/yaml 原样，脚本→shell，其余/日志→plaintext | CodeEditor 的 languageId 即 Monaco 语言 id；映射集中在一处，未知语法宁可纯文本，**用错的高亮比没有更糟** |

**(2) 内嵌终端（对齐 `XTermExecDialog`）**

| 关注点 | 实现 | 说明 |
|---|---|---|
| 进程宿主 | `Infrastructure/Execution/IInteractiveProcessHost` + `InteractiveProcessHost` | stdin 保持打开、stdout/stderr 逐行回调；`BeginOutputReadLine` 而非 `ReadToEnd`（否则退化成批处理） |
| 安全约束 | 复用 `CustomerCommandLine.Split` → `ArgumentList` | 与一次性执行**同一套切分**，杜绝"终端能跑、按钮跑不了"的不一致；仍不经 shell（FLY-RED-4） |
| 会话层 | `Application/Terminal/TerminalSessionFactory` | 启动失败转成携带 `Error` 的空会话（终端显示错误行，而不是把异常抛给 UI） |
| UI | `TerminalWindow` + `TerminalViewModel` | 打开即启动、回车发送、输出上限 20 万字符（按行边界裁剪）、退出码入状态行 |
| 写入容错 | 进程不读 stdin / 已退出 → 静默丢弃 | 用户多按一次回车不该让终端崩 |
| **stdin 端到端** | `tests/FlyEnv.EchoFixture`（自托管回声子进程，约 10 行） | 逐行读 stdin → 回显 `echo:<行>`；`exit`/EOF 以 0 退出。两层各一条真实进程用例（见下） |

**(3) 截图链路（把"视觉未确认"变成可复现证据）**

`tools/FlyEnv.Ui.Shots`：`Avalonia.Headless`（`UseHeadlessDrawing=false`）+ `Avalonia.Skia` 真绘制，一条命令产出 PNG（当时 4 张：执行项/配置/日志/终端；**2026-12-01 第四批扩到 11 张并纳入主窗口**，见 3.6.4）。
本批据此**实测确认**：三页签布局、按钮列对齐、JSON 高亮与行号、元信息行（`181 B · utf-8 · LF · Json`）、终端回声与逐行输出顺序——全部正常，无错位/裁切。

**踩坑（值得记住）**：
- 截图里"执行/终端按钮整排消失"不是布局 bug，而是 `IsVisible` 绑定的 `CanRun`/`HasTerminal` 在工具里未注入依赖 → **截图工具必须注入与线上同构的依赖**，否则截的是"空壳态"。
- `CaptureRenderedFrame` 前必须 `DrainJobs()` + `ForceRenderTimerTick()`：headless 下布局/绘制挂在渲染定时器上，不推进就会截到"文本已更新但界面未重排"的中间态（终端只显示 1/4 行就是这么来的）。
- `TerminalWindow.Opened` 已负责启动，工具里再手动 `StartCommand` 会导致输出重复一遍。

**stdin 端到端闭环（2026-12-01 补）**：此前的诚实标注是"只验证到写进了进程对象"，本批补上真闭环。

| 层 | 用例 | 断言什么 |
|---|---|---|
| Infrastructure | `InteractiveProcessHostTests.WriteLine_reaches_child_stdin_and_is_echoed_in_order` | 两轮写入（ASCII + UTF-8 中文）都被子进程读到并**按序**回显，回显恰好两行（不多不少 → 无重复投递、无丢行），`exit` 后退出码 0 |
| Application | `TerminalSessionTests.Start_end_to_end_with_real_process_echoes_input` | 命令行字符串经 `CustomerCommandLine.Split` → 真实进程 → `Send` 回显 → 正常退出，整链无替身 |

夹具设计要点（改动即破坏契约）：`tests/FlyEnv.EchoFixture` 是独立 Exe 项目，逐行读 stdin 回显 `echo:<行>`，显式 `Flush()`（重定向管道不 Flush 会攒到 4 KiB 才出去），`exit`/EOF 均以 0 退出。测试项目用 `ProjectReference` + `ReferenceOutputAssembly=false` + `OutputItemType=Content` 拿到 apphost 与 dll —— 只借构建顺序与文件复制，不引用夹具代码。

**注入式反证（已执行）**：把 `InteractiveProcessHost.WriteLine` 改为丢弃输入后，端到端用例在 30s 超时处失败；恢复后通过。⇒ 该用例确实依赖真实 stdin 回显，不是空转。

**踩坑**：`ReferenceOutputAssembly=false` 单独用会把 apphost `.exe` 复制过来、**却漏掉 `.dll`**，运行时直接报 "The application to execute does not exist"。必须再加 `OutputItemType="Content"` 才会把主输出一起带上。

**本批仍缺（如实标注）**：编辑器暂不支持 YAML/脚本高亮与查找替换面板；`TerminalViewModel` 尚未接真实进程（其输入/输出/裁剪语义由替身覆盖，真实进程链路由上述两层用例闭环）。

### 3.6.4 主窗口纳入截图链路 + 截图驱动的视觉缺陷修复（2026-12-01 第四批）

上一批的诚实标注是「截图只覆盖自定义模块页与终端窗口，主窗口需要整套 ShellContext，未纳入」。本批把它补上，并据此**修掉了 5 个此前无人发现的真实缺陷**——这些缺陷都不是编译/测试能发现的。

**(1) 先解决"同一份装配"问题（架构增量）**

`Program.Main` 里那段 130 行的 VM 树 + `ShellContext` + `PageRegistrar` 装配，抽成 `Hosts.Desktop/DesktopComposition.Build(...)`，由宿主与截图工具**共用**：

| 取舍 | 理由 |
|---|---|
| 抽成静态工厂而非在工具里重拼 | 工具里手拼 18 项依赖，截出来的就不是线上界面；上一批"按钮整排消失"的假象正是这么来的 |
| 工具直接引用 Hosts.Desktop（Exe） | 只为拿到组合根与同一份装配；不 `StartAsync`（不抢单实例/不起 IPC/不拉 ModuleHost），RunPath 指向临时目录 |
| `MainWindow` 新增 `Navigate(pageId)` | 截图要切页；与其在工具里再造一条"设置 Content"的旁路，不如暴露与侧栏同一个入口（托盘深链也能用） |

**(2) 截图暴露并修复的 5 个缺陷**

| # | 缺陷（截图所见） | 根因 | 修复 |
|---|---|---|---|
| 1 | 侧栏 71 个模块**只显示 5 行**，模块区被压到 ~130px | `SidebarRegion` 用 `DockPanel` 把全局菜单 Dock 在 Bottom，它先按内容高度（12 项 ≈330px）吃掉整块 | 改 `Grid`：模块区 `*`、全局菜单 `Auto` + `MaxHeight=250`（≈侧栏 40%）自行滚动，加 1px 分隔线 |
| 2 | 侧栏顶部**空出 36px** | `TopToolbarControl` 的 `Margin.Top=36` 是照搬 demo 给 macOS 交通灯让位——.NET 版红黄绿在独立标题栏里，这里纯浪费 | 改 6px，模块列表多出两行 |
| 3 | 模块页信息行显示 **`端口 {0}`** | 标签列直接绑了内联格式串 `ui.service.ports`（该键是带占位符的模板，只该给转换器用） | 标签改用名词键 `ui.overview.col.ports` |
| 4 | 状态栏同一行出现**两次"运行中"**（`运行中: ○` + `71 模块 · 0 运行中`） | 色点旁的文案与右侧摘要语义重复，`○` 与色点也重复 | 去掉重复文案，语义移到色点 tooltip |
| 5 | **启动组模块顺序每次启动都不同**（同一配置一轮一个样） | `LifecycleFlags()/QueryableFlags()` 直接遍历 `ConcurrentDictionary.Values` | 注册表内排序：分类 → 组内 Order → 标识名（与侧栏分组同规则），全部消费方受益 |

顺带修的观感问题：启动组列表原为固定 `MaxHeight=320`（680px 窗口里只用一半，且最后一行被拦腰截断）→ 改 Grid 吃满、按钮沉底；自定义模块管理页右栏在未开编辑器时是**整片空白** → 补居中占位提示。

**(3) 验证**

- 编译 0 警告 0 错误；`dotnet test`：Core 38 / Ui 429 / Infrastructure 91 / Application 271 **全绿**（Application +2：注册表顺序确定性 ×2）；ContractTests 296 通过、3 失败均为环境所致（`reg.exe` 被沙箱程序黑名单拦截 ×2、离线安装用例仍访问网络 ×1），与本次改动无关。
- 截图 11 张（主窗口 + 模块页 + 设置页 + 管理页 + 自定义模块页 + 三页签 + 终端 + AI + cron），逐张人工核验：布局无错位、按钮列对齐、状态栏与启动组顺序修复生效。

**仍缺（如实标注）**：截图不含深色主题与窄窗口（<1080）两种形态；侧栏 12 个全局入口在 680px 高窗口下需滚动（模块优先，权衡取舍）；设置页首个页签在 headless 渲染时带一圈焦点框（疑似 focus adorner 的渲染产物，未在真机复现，未处理）。

### 3.6.3 AI 助手（2026-12-01 落地）

demo 的 AI 组件（`render/components/AI`，约 4000 行）是「Ollama 对话 + 提示词模板 + 引导修复 Task」三件套。本批移植**核心面**，Task 部分未迁移（理由见下）。

| 层 | 文件 | 职责 |
|---|---|---|
| Application | `Ai/AiChatModels.cs` | 文档模型（会话/消息/提示词）+ 内置模板 + 上限常量 |
| Application | `AiChatStore.cs` | `ai-chats.json` 读写 + **归一化**（地址规范化、会话倒序/上限、消息裁剪、空 id 补 GUID、提示词同名去重）+ 原子写（`.tmp` → 替换，旧文件留 `.bak`） |
| Application | `Ai/OllamaClient.cs` | `GET /api/tags` 模型列表；`POST /api/chat` **流式 NDJSON**（逐行解析 `message.content`/`thinking`，`done:true` 收尾；`error` 字段与 HTTP 非 2xx 统一抛 `OllamaException`；非 JSON 心跳行忽略）。手写 JSON 请求体（`Utf8JsonWriter`），无反射序列化 |
| Ui | `ViewModels/AiChatViewModel.cs` | 会话增删切换、发送/停止、模型拉取、提示词应用/存模板/删模板、落盘（信号量串行） |
| Ui | `Views/AiChatView.axaml` | 左会话列表 / 中气泡对话（用户右、助手左）+ 输入（Ctrl+Enter 发送）/ 右连接设置与提示词模板；code-behind 跟随流式自动滚底 |
| Ui | `Pages/Global/AiChatPage.cs` | 全局页 `global:ai-chat`（Order 12，🤖） |

**关键设计决策**：
- **失败消息不进上下文**：`Error` 非空的 assistant 消息在构造请求体时被过滤，且助手占位消息在**取完上下文之后**才追加（否则会把空 assistant 消息发给模型）。
- **HttpClient 超时设为无限**：流式生成可能持续数分钟，超时由「停止」按钮的 `CancellationToken` 控制（`Program.cs` 构造 `new HttpClient { Timeout = Timeout.InfiniteTimeSpan }`）。
- **VM 不引 Avalonia 类型**：气泡左右对齐用字符串属性 `BubbleAlign`（"Left"/"Right"）绑定，滚动与自动跟随留在 code-behind。
- **未迁移 Task 引导流程**（15 个 `Task/*.ts`：Homebrew/MacPorts 安装、brew php7 问题、Nginx/Apache/MySQL 启动失败向导）—— 它们与 macOS 包管理器强绑定，Windows 版无对应物；等价的排障能力已由「诊断中心 + 审计 + 日志中心」承载。

**验证**：`AiChatStoreTests`（11 例：归一化 5 + 加载/损坏/往返/原子写 4 + …）、`OllamaClientTests`（9 例：列表解析/排序/非 2xx/坏 JSON/流式增量/请求体构造/error 字段/心跳行忽略/模型名校验）、`AiChatViewModelTests`（13 例：加载还原/新建/发送流式/失败隔离/未选模型/刷新模型/提示词规则/删除/清空）。截图链路新增 `ai-chat.png`（预置一段 502 排障对话）。

### 3.6.5 视觉回归门禁：截图基线 + 深色/窄窗形态（2026-12-01 第五批）

第四批的结论是「下一步最该补的不是功能，而是视觉回归的常态化」——11 张图靠人眼看，抓不到"改 A 弄坏 B"。本批把它做成门禁。

**(1) 工具从"产图"升级为"产图 + 比对"**

- `FrameDiff`：`Bitmap.CopyPixels` 读原始像素 → 逐像素比对（单通道容差 3）→ 差异像素数/占比/包围盒/**框内密度** → 写差异图（原图压暗、差异标红、包围盒描黄）。零第三方图像库（未引 ImageSharp/SkiaSharp），差异图用 `WriteableBitmap` 落盘。
- 形态扩到 **18 张**：浅色 11（原有）+ 深色 4（主窗口 / 模块页 / 设置页 / 配置编辑器）+ 窄窗 2（760×520，`MinWidth` 720 附近，最挤的状态）。
- 三档用法：默认（基线存在即比对）/ `--update`（重写基线并清理幽灵基线）/ `--check`（强制比对，缺基线即红）；`--self-test` 比对器自证。
- 门禁脚本 `tools/ui-visual-gate.sh`：PATH 与 TMP/TEMP 自愈（纯 shell 内建，不依赖 `dirname`），仓库根按脚本位置推导。
- 基线入库 `tools/FlyEnv.Ui.Shots/baseline/`（18 张 ≈ 776 KB，跟着源码走）。

**(2) 让基线成立的两件事（关键：先证明"两次运行逐像素一致"，否则基线永远是红的）**

| 不确定性来源 | 现象 | 修法 |
|---|---|---|
| 随机临时目录（`flyenv-shots-<Guid>`） | 界面会显示配置文件的**绝对路径**（模块页副标题 / 设置页运行目录 / AI 页会话文件），每次运行文字都不同 → 18 张里 10 张红，差异全是"一行 257px 宽" | 工作区目录名固定 |
| `Path.GetTempPath()` 的**字符串形态** | 固定目录名后仍红：脚本导出的 TEMP 是 `/g/...`、手动是 `G:/...`，两种写法都被渲染进图（差异框从 257px 变成 441px） | 工作区钉到 `C:\flyenv-ui-shots\`（与 TEMP/PWD 无关，不可写时退 LocalAppData） |
| 状态行 `HH:mm:ss` | 日志页签每次时间不同 | `CustomerModuleViewModel` 加可注入时钟（默认系统时间），截图工具注入固定时刻 |

验证方式：手动 `--update` 建基线 → 用**门禁脚本**（不同 cwd、不同 TEMP 写法）跑 check → 18 张 0 差异。

**(3) 先证明门禁会红，再相信它是绿的**

- `--self-test` 5 项判据：相同图 0 差异 / 10×10 改动检出 100 像素且包围盒落在改动处 / 容差内噪声不报红但 `MaxChannelDelta` 如实记录 / 尺寸变化必红 / 差异图能落盘并被重新解码。
- 真实回归注入：把 `TopToolbarControl` 顶栏 `Margin.Top` 6→9，门禁红 **11/18**，差异区 `(4,47)-(277,403)`、框内密度 **10%**（细条纹=位移），独立窗口 4 张仍 PASS；回滚后 18/18 PASS。
- 新增"框内密度"列的意义：同样是大包围盒，位移/文字变化是低密度（10%），整块变色或元素消失是高密度（50%+）——避免"框大就是问题大"的误读。

**(4) 深色形态一次照出 3 处真缺陷（浅色与单测都照不到）**

| 缺陷 | 深浅对比下的表现 | 根因 | 修法 |
|---|---|---|---|
| 侧栏模块名"深底深字" | 深色下模块名几乎不可读；**选中行（背景也变深）完全隐形** | `ModuleItemControl._name.Foreground` 是构造期快照，`UiThemeScope` 回调里漏了它 | 回调补 `_name.Foreground = UiTheme.TextPrimary`；订阅挪到子控件构造之后（回调要改它们，早订阅只有空引用风险） |
| 分组标题 / 分隔线同类问题 | 「命令工具」「AI 编码」对比过低；全局菜单选中底色仍是浅色值 | `SidebarRegion` 的 Scope 只刷了 `Background` | 回调补标题前景 + 分隔线画刷 + 重算全局菜单选中态（主题切换不触发导航） |
| 空态占位文字 | 深色下占位文案偏暗 | `PlaceholderControl` 无任何主题刷新 | 改用 `DynamicResource Brush.TextPrimary/Secondary`（零订阅、无需 Dispose） |

修复的影响面由门禁精确报出：**浅色 14 张全绿、深色 4 张仅侧栏区域变化**（`(19,103)-(260,403)`，密度 4%）——这正是门禁该有的判读力。

**(5) 窄窗形态照出 1 处布局缺陷**

全局菜单 `MaxHeight=250` 是硬数字：在 520 高的窗口里吃掉近一半，模块区只剩 3 行、**「AI 编码」整组落在可视区外**——越需要模块列表的窄窗口，模块列表越少。改为 Grid `Auto,3*,2*`（模块/全局按 3:2 分），两段各自可滚；窄窗口模块区从 153px 提到 ~250px，宽窗口下全局项反而放得更多。

**验证**
- 门禁 18/18 PASS；`--self-test` 5/5；红→绿闭环各跑一次。
- 全量 **1127** 测试：Core 38 / Ui **430**（+1：状态行时间戳来自注入时钟）/ Infra 91 / Application 271 / Contract 298 中 296 过、2 失败——均为「环境零污染」用例要读注册表（`reg.exe` 被沙箱黑名单拦截），与代码无关。
- 0 警告 0 错误。

**仍缺（如实）**
- 基线绑定渲染环境：换机器 / 换字体 / 升 Avalonia 版本必然整套红，需重新 `--update`（同一机器跨进程已证实 0 差异）。
- 覆盖 18 个关键形态，不是 71 模块 × 全部页签；hover / 焦点 / 禁用态未覆盖。
- 像素判据不理解语义：文案改一个字的**预期**改动也会红，需人工判断后 `--update`（这是设计取舍，不是缺陷）。
- badge 类控件（`PackageStateBadge` / `SourceBadge` / `ServiceStatusLight`）仍是构造期快照色，深色下可能偏色，本轮未修。→ **2026-12-01 第六批已修，见 3.6.6**。

### 3.6.6 徽章类控件的深色可读性修复 + isSudo 提权方案（2026-12-01 第六批）

第五批把"badge 仍是构造期快照色、深色下可能偏色"如实列进了遗留项。本批把它做完，并为 `isSudo` 出了方案。

**(1) 先把"偏色"变成数字，再改**

| 徽章 | 原实现 | 对比度（白字压在同色底上） |
|---|---|---|
| 已下载（`Success`） | 浅色 `#2EA043` / 深色 `#3ECF8E` + 恒白字 | 浅色 **3.37:1** / 深色 **2.00:1** |
| 来源（`Info`） | 浅色 `#2D76C8` / 深色 `#4D9FFF` + 恒白字 | 浅色 4.63:1 / 深色 **2.72:1** |

根因不是"色号选错"，而是**同一个色号被当成两种用途**：`Light/DarkSuccess` 是"深底上可见的文字/图标色"，深色下为可见性被调亮；再把它当底色压白字，必然掉到 2:1（AA 小字要求 4.5:1）。

**(2) 修法：底与字成对定义（新规则 FLY1502）**

| 主题 | 底色 | 文字色 | 实测 |
|---|---|---|---|
| 浅色 | 加深实色底 `#1F7A33` / `#2D76C8` | 白 | 5.40 / 4.63 |
| 深色 | 主色压暗 22% 混背景 `#264A41` / `#293F5A` | 主色提亮 35% `#82E0B6` / `#8BC1FF` | 6.21 / 5.72（叠在 Surface 上 5.83 / 5.30） |

资源键 `Brush.BadgeSuccessBackground/Text`、`Brush.BadgeInfoBackground/Text`；三个控件一律 `DynamicResource`（零订阅、切主题自动跟随）。

**(3) 两个附带修正（都属"名存实亡"）**

- `PackageStateBadgeControl` 同时把 `Text` 绑定到 `State` **又**在属性变化时赋值 → 两个来源抢同一属性（枚举名会与本地化文案打架）。改为文案只在 `ApplyState` 决定。
- `ServiceStatusLightControl` 把 `State` 直接绑到 `TextBlock`，生产上 `State` 多为 null 所以看不见，一旦有值就露出英文枚举名（`Running`），并与调用方紧随其后的状态摘要重复。改为**只画圆点**，文案归调用方。

**(4) 先证明会红**

- 单测 `ThemeBadgeContrastTests`（WCAG 公式，两态各跑一次）：把深色底改回 `#3ECF8E` → `dark: True` 一条**红**，浅色仍绿；回滚后 432 全绿。
- 像素门禁：新增「徽章族」形态（浅色 + 深色，同一窗口实例切主题各截一张）。注入旧配色 → 仅 `badges.dark.png` 红，差异区 `(16,42)-(61,59) 46×18`、密度 **100%**（整块变色），其余 19 张 PASS；回滚后 20/20 PASS。
- 同一实例切主题再截，直接证明"不重建窗口也能正确变色"——若退回构造期快照，浅色图会保留深色配色。

**(5) 顺带清掉的第三处非确定性：cron 的「下次执行」**

本批最后一次跑门禁时 `cron.png` 突然红了（`(480,169)-(486,177)` 7×9，42 像素）——不是代码改动，而是「清理临时文件」行的下次执行从 `00:00` 漂到了 `00:30`：`*/30 * * * *` 的下次时刻是按**真实当前时间**算的，跨过半小时刻度基线就失效。`CronService` 本就支持注入时钟（构造参数 `clock`），只是截图工具没传。补上后固定为 `12-01 10:00`（冻结时刻 09:30 之后的第一个刻度），连跑两次 20/20 PASS。

> 这与 3.6.5 踩的两个坑同源：**凡是"渲染进界面的时间/路径"，都必须在工具侧钉死**，否则门禁会以随机间隔报假红，最后逼着人去调阈值。

**(6) isSudo**

只出方案，未改代码：[FlyEnvDotnet-IsSudo提权修复方案.md](./FlyEnvDotnet-IsSudo提权修复方案.md)。核心结论：现状是"只存不用且**界面无任何标记**"（更正 3.6.1 的表述）；推荐"一次性自身 helper（请求/结果文件协议，不经 shell）"而非 demo 的 bat 方案，分 S1 检测+提示 / S2 提权执行 / S3 降级三阶段。

> 评审结论为 **S1+S2+S3 / 方案 B**，已于同日的第七批落地，见 3.6.7。

### 3.6.7 isSudo 提权真实落地（2026-12-01 第七批）

上一批出的方案在本批按评审结论落地：**范围 S1+S2+S3**、**形态 B（一次性自身 helper）**。详细落地表在 [FlyEnvDotnet-IsSudo提权修复方案.md](./FlyEnvDotnet-IsSudo提权修复方案.md) §十一，这里只记**结论与偏差**。

**(1) 从"只存不用"到真实提权**

| 层次 | 落地内容 |
|---|---|
| 协议（Infrastructure） | `request.json` / `result.json` 原子落盘（`.tmp` → `Move(overwrite)`），`schema:1`；`request.json` 显式携带 `workingDirectory` 与 env 白名单（提权进程不继承主进程环境，相对路径命令才不会莫名失败） |
| helper 宿主（Infrastructure） | `ElevatedCommandHost.RunAsync(workDir, token)`：**token 三重校验**（工作目录 token 文件 == 请求体 == 命令行，常量时间比较）；输出截断 64 KiB；超时按 `ProcessTreeHelper.KillTreeAsync` 杀树 |
| 执行侧（Application） | `WindowsElevationService`：`Verb=runas` + `UseShellExecute=true`（与 `ArgumentList` 互斥，故命令行只含**自生成**的路径 + 32 位 hex token）；`NativeErrorCode == 1223` → `Canceled`；轮询结果文件 100ms，截止 = 软超时 120s + helper 宽限 20s |
| 启动分流（Hosts.Desktop） | `--elevated-run <dir> --token <hex>` 在 Serilog / Avalonia / 单实例**之前**返回——正常启动链一行没动，这是"不引入常驻 helper"裁决能被满足的关键 |
| 执行分支（Application） | isSudo 三分支：`Elevated` → 直接执行（不白弹 UAC）／`NotElevated` → 走提权通道／`Unsupported` → `ExitCode=-1` + 可读原因。**任何情况都不静默降级为普通权限执行** |
| 降级入口（Ui） | 「以管理员身份重启」只在 `NotElevated` + 有 isSudo 项时可见；新实例走 `--pipe flyenv.desktop.elevated-<guid>` **独立管道**，否则单实例互斥会把它转发回旧实例（等于没重启） |

**(2) 两个"看起来是细节、其实是坑"的点**

- **分层**：`WindowsElevationService` 第一版写在 Infrastructure → 立即编译失败（Infrastructure 不引用 Application，而 `IElevationService` 在 Application）。实现移到 `Application/Execution/`，协议与 helper 宿主留 Infrastructure。
- **PID 归属**：提权启服务时，PID 是 helper 回传的**孙进程**，主进程与它没有父子关系（helper 早已退出）。所以 spawn **刻意不加 Job Object**（加了会被连带杀掉），停服仍走既有「PID + `taskkill /T /F`」。

**(3) 审计留痕（A9 六类之一，本批补上）**

`CustomerModuleRuntime` 注入 `IAuditSink`，提权执行/spawn 各写一条 `AuditCategory.Privilege`（含命令、退出码、是否被 UAC 取消）。**只记提权路径**——普通执行也记会把审计淹成流水账；审计写盘失败不让命令失败（`Audit_failure_does_not_fail_the_command`）。

**(4) 先证明会红（三处注入，全部已回退）**

| 注入 | 预期 | 实测 |
|---|---|---|
| `Runtime` 分支改成 `Elevated` 也走提权（模拟"每次都弹 UAC"） | `Already_elevated_does_not_prompt_again` 红 | ✅ 红，回退后绿 |
| `ElevatedCommandHost.TokenMatches` → `return true` | `Token_mismatch_refuses_to_execute` 红 | ✅ 红，回退后绿 |
| 移除 `RunElevatedAsync` 后的审计调用 | `Elevated_run_writes_privilege_audit` 红 | ✅ 红，回退后绿 |
| `DarkBadgeWarningBg` 改成浅色（徽章偏色） | **仅**新增的 `customer-module-sudo.dark.png` 红 | ✅ 1/22 红，`(90,126)-(210,206) 121×81`、3750 px；回退后 22/22 PASS（当批基线 22 张） |

**(5) 顺带发现：一条"永远不会红"的门禁**

写语言包 key 覆盖测试时先按现有写法写（`StringCatalog.Get(key, culture) != key`），随后**故意从 `da-DK.json` 删掉一个 key，测试仍然绿**——因为 `StringCatalog.Get` 未命中会**回退 zh-CN**（不是回吐 key），所以那条断言对"漏 key"结构上不可能失败。已改为**直接读内嵌 JSON 本身**判 key 是否存在；同一处顺手把上一批的同类断言（`AllPacks_CoverNewSettingKeys`）一起改掉。删 key → 红（`da-DK.json 缺少 key：ui.customer.sudoFieldHint`），恢复 → 绿。

> 这是本项目第二次踩「探针假绿」：**判据必须能照到缺陷发生的那一层**。`StringCatalog` 是"解析后的视图"，语言包才是事实源；拿视图判事实源，等价于没判。

**(6) 本批未做（如实登记，不当作已完成）**

| 项 | 状态 | 原因 |
|---|---|---|
| UAC 真实弹窗（点是/否） | ⚠️ **人工项** | 需要真机交互；沙箱里 `runas` 被安全策略拦截。已在方案 §11.5 写成三步验收清单 |
| 诊断页显示提权状态 | ✅ 第八批已补 | `DiagnosticsViewModel` 注入 `Func<ElevationStatus>`，工具条显示「运行权限」三态；`diagnostics` 浅/深进基线 |
| 28 个语言包的 sudo 文案 | ✅ 第八批已补 | 28 个包全部真本地化（不再英文占位），并新增 4 个诊断页 key —— 每包 386 → **390 key**；判据从"有 key"升级为"与 en-US 不同" |

**(7) 第八批（2026-12-02）收尾：撤掉 §(6) 的两条「未做」，并撞见两个真缺陷**

| 项 | 结果 |
|---|---|
| 诊断页「运行权限」 | 三态文案（已提权 / 标准用户·执行时会确认 / 平台不支持），与执行项徽章共用 `CustomerRuntime.ElevationStatus`；6 条单测（三态互不相同、刷新跟随事实源、构造期即有值、漏注入兜底） |
| i18n 真本地化 | 28 个包 × 6 个 sudo key 逐条翻译；新增 4 个 diag key × 31 包；`SudoAndDiagTexts_AreLocalized_NotEnglishPlaceholders` 锁死"不得等于英文" |
| 缺陷 A：诊断页「暂无告警」从没画出来 | 空 `ListBox` 白底盖住占位 + 列表隐藏后 Grid 塌成 0 高。改为 `HasAlerts` 控制列表可见性 + Grid `MinHeight`；反证：改回常显 → 门禁 2/24 红（`976×100`、密度 100%、各 97,368 px） |
| 缺陷 B：截图内容曾依赖源文件行尾 | 原始字符串字面量保留源码行尾，python 文本模式改写把 `Program.cs` 从 LF 变 CRLF → 编辑器状态栏 `181 B·LF` → `191 B·CRLF`，门禁误红。修法：写盘前 `Replace("\r\n","\n")` |

**(8) 第九批（2026-12-07）：i18n 收尾到 435 key，占位清零，硬编码清零**

| 项 | 结果 |
|---|---|
| key 对齐 | 31 个包 × **435** key 完全一致（此前 28 个包各缺 35 key、zh-Hant 缺 3 个）；缺口来自页面新增文案未回填语言包 |
| 英文占位清偿 | 28 个包的 44 项（侧栏搜索/空结果、站点 SSL、下载目录、PMA 页头等）从英文占位改为真翻译；`NewUiTexts_AreLocalized_NotEnglishPlaceholders` 以"与 en-US 不同"锁定（印尼语 `ui.site.btn.edit` = "Edit" 属正常同形，白名单排除） |
| 硬编码中文 | `AboutView.axaml` 许可清单尾行、`PageRegistrar`/`SiteExtensionPage` 页签标题、"zip 安装包"文件过滤器、确认框默认按钮、"取消"按钮 → 全部改走 `UiStrings` 新 key；新增 `ui.btn.ok`/`ui.btn.cancel` |
| 门禁补强 | `LocalizationContractTests` 新增：全包 key 集合与 zh-CN 等价且无空值、占位符集合逐 key 相等（防 `{0}` 漂移）、新增文案批次"非英文占位" |
| 验证 | Release `-warnaserror` 0 警告 0 错误；1597 个测试全绿；`--smoke` 37/37；`--check` 37/37 与基线匹配 |

**现存唯一的 i18n 遗留**：非英文包仍句子式译文，未做母语者校对（机器翻译级），但不影响契约测试与界面展示。

**(9) 2026-12-07：审计 N-1 修复——本地通知接上界面横幅**

| 项 | 结果 |
|---|---|
| 缺陷 | `UserNotified` 只广播、无 UI 订阅：安装完成/失败、服务暂停/恢复在 GUI 中永远不可见（复审 N-1，P1） |
| 修复 | `ShellViewModel` 订阅事件（经注入的 `uiPost` 回 UI 线程）+ 横幅状态；新增 `NotificationBannerControl`（四级别独立配色条、标题/正文、× 收起）；`MainShell` 右上角悬浮宿主，`HasNotification` 控制可见性；`MainWindow` 8s 自动收起（新通知重置计时）；`Dispose` 退订 |
| 测试 | 级别 Theory（Info/Success/Warning/Error）、注入派发器不越线程、Dispose 退订、重复 Dispose 幂等；Ui 测试 575→**581** |
| 像素证据 | 新增 `main-window-notification.png`（走真实 EventBus → Dispatcher → 绘制，不直接调 ShowNotification）；37 张旧基线**零像素差异**，基线 38 张 |
| i18n | 新增 `ui.notify.dismiss`（31 包各 **436** key，契约测试覆盖） |
| 验证 | Release `-warnaserror` 0 警告 0 错误；**1603** 个测试全绿；`--smoke` 38/38；`--check` 38/38 与基线匹配 |

**(10) 2026-12-07：审计 N-3/N-5 修复——依赖锁定与语言映射测试**

| 项 | 结果 |
|---|---|
| N-3 锁文件 | `Directory.Build.props` 开 `RestorePackagesWithLockFile`，21 个工程生成 `packages.lock.json`（无绝对路径）；`ci.yml` 两腿 + `store-sweep.yml` 还原改 `--locked-mode`，本地 `dotnet restore --locked-mode` 通过 |
| N-5 语言映射 | `ConfigTextFileTests` 新增 11 条 Theory 锁死 `ToLanguageId`（json/ini/xml/yaml→原名、script→shell、log/plain/未知/空/null→plaintext、大小写不敏感） |
| 验证 | Release `-warnaserror` 0 警告 0 错误；**1614** 个测试全绿（Application 373→384）；`--smoke` 38/38；`--check` 38/38 |

**(11) 2026-12-07：审计 N-2 交互面 / N-4 升级 / N-6 裁决**

| 项 | 结果 |
|---|---|
| N-2 交互面 i18n | 31 个语言包各补 **31 个 `app.*` key**（cron 8 预设名 + 12 校验 + AI 3 模板名 + 通知 4 标题 + 4 正文），各包 436→**467**；`CronExpression.Presets`、`AiChatDefaults.BuiltinPrompts`、`PackageManager`/`LifecycleCoordinator.Pause` 通知标题改走 `StringCatalog`；新增契约用例验证 `Get(culture)` 真取译文 |
| N-2 未做 | `ApplicationStrings` 其余 49 条长诊断（启动/站点/隧道/更新失败详情）按策略②后置：避免 49×30 条技术长句机翻；状态栏错误详情可能仍为中文 |
| N-4 依赖升级 | Serilog 4.4.2、Console sink 6.1.2、CommunityToolkit.Mvvm 8.4.2、Test.Sdk 18.12.0、xunit 2.9.3、Roslyn 5.12.0；锁文件同步，无 API 断裂；FluentAssertions 仍 6.12（Xceed 许可） |
| N-6 分层 | 维持现状，触发条件写死为「开始做 Web/MCP 宿主」时再抽 Core 端口 |
| 验证 | Release `-warnaserror` 0 警告 0 错误；**1619** 个测试全绿（Ui 581→586）；`--smoke` 38/38；`--check` 38/38；`dotnet restore --locked-mode` 通过 |

### 3.7 .NET 独有（demo 不具备的后端纵深）

看门狗（策略矩阵/内存阈值/自动重启）、三层探活监控（L1-L3 协议探针）、审计留痕与查询、快照 CAS 与 L0-L4 更新编排（配置热更/资产替换/滚动更新/核心更新）、站点协调器（hosts+证书+nginx -t+vhost）、隧道协调器（cloudflared 单飞）、shim 注入（语言 CLI 直用）、PID 持久化与启动对账、IPC 多宿主与心跳、离线包安装链路。这些在 demo 中均无对应物（demo 依托 Electron 主进程）。

## 四、完成度量化与建议优先级

**量化**：模块形态 59/71 ≈ **83%**（2026-11-30 五批移植 +32：可安装/可探测/可启停形态的模块 100% 对齐）；全局页 ≈ **92%**（形态等价 + 2 个独有 + 自定义模块管理页）；设置分区 ≈ **75%**（22 区中 14 区已对应，7 区裁决不迁移/暂缓；AutoHide 2026-11-30 落地，closeToTray 真正生效；**EditorConfig 2026-12-01 已落地**）；**自定义模块 ≈ 98%**（四批落地：定义持久化/运行时注册/三页签运行面/图形化增删改/**配置与日志图形化编辑 + 内嵌终端（stdin 端到端已验证）+ isSudo 真实提权（第七批，含降级重启与 Privilege 审计）**；剩 UAC 人工验收与侧栏互斥联动）；i18n ≈ **100%**（31/31，**467** key 全对齐且不再有英文占位——2026-12-07 第九批清偿、N-1/N-2 交互面补齐，见 3.6.7(8)(9)(11)）；**AI 助手 ≈ demo 核心面**（流式对话/提示词模板/会话持久化，2026-12-01 落地；macOS 专属引导修复 Task 未迁移，见 3.6.3）；运行态/导航/启停架构 ≈ **100%**（经 2026-11-29~30 重构已超越 demo 的单点收敛）；后端纵深为 **demo 的超集**。

**若以“补齐 demo 体验”为目标，建议顺序（2026-11-30 执行状态）**：
1. ~~**i18n 批量补语言**~~ ✅ 已完成：新增 zh-Hant/ja-JP/ko-KR/de-DE/fr-FR/es-ES 六包；2026-12-01 第二批新增 ru-RU/pt-BR/it-IT，第三批一次性补齐其余 17 包，现与 demo 语言清单一致 **31/31（100%）**，全部 key 对齐（2026-12-07 第九批后为 **467** key）、占位符零偏差，由契约测试锁定。剩余工作仅为母语者校对措辞（第八批已把 28 个包的 sudo 文案从英文占位改成真本地化，第九批再把其余 44 项英文占位与全部硬编码中文清掉，仍需母语者过一遍）；
2. **设置分区补齐**：✅ 已收口（14/22 对应，7 区逐项裁决不迁移/暂缓，见 3.4 表；AutoHide 2026-11-30 落地并修复退出死锁）；**EditorConfig 已于 2026-12-01 落地、2026-12-06 换成 TKCode.Arc CodeEditor**（见 3.6.2）；
3. **~~`/setup` 首次运行向导~~** ⚠️ 审计误报更正：demo `/setup` 路由即设置页（Setup/Index.vue = 各分区集合），.NET SettingsView 已形态对应，非独立向导；
4. **按 demo `asideIndex` 高频模块补移植**（etcd/qdrant/typesense 等数据类，或 bun/deno/perl/rust 等语言类——每个仅需模块类 + profile 2 个文件 + 测试一行，X7 管线已就绪）；
5. ~~**CustomerModule**~~ ✅ 三批已落地（定义面 + 运行面 + 图形化增删改 + **配置编辑与内嵌终端**，2026-12-01，见 3.6.1/3.6.2）；~~**AI 助手**~~ ✅ 核心面已落地（2026-12-01，见 3.6.3）；剩余 `Feedback`/`FloatBtn`/`AppDrawer`/`Capturer` 等低频 UI 组件，以及自定义模块的提权交互与侧栏互斥联动；

**若以“.NET 版自身路线图（A 系列开发文档）”为目标**，模块数量不是当前矛盾——架构收敛已完成，缺的是数据面（语言包/设置项）与产品面（向导/自定义模块）。

---

## 五、2026-12-01 第四批补充结论

界面这一层此前一直缺"可信证据"：所有 UI 结论都建立在"XAML 编译通过 + 单测过"上，而布局正确性恰恰是编译与单测都照不到的。本批把主窗口拉进截图链路后，**一张图就暴露了 5 个真缺陷**（其中侧栏只剩 5 行、启动组顺序随机两条足以让日常使用明显别扭）。

由此得到的判断：

1. **下一步最该补的不是功能，而是"视觉回归的常态化"**——截图链路已能一条命令产出 11 张图，缺的是把它们与基线做像素比对（发现"改 A 弄坏 B"这类回归），以及补深色主题与窄窗口两个形态。
2. **模块移植仍是最容易的增量**（每个 2 个文件 + 1 行测试），但边际价值已经不高：可安装/可探测/可启停形态 100% 对齐，剩下的 12 项是管理面/依附型，各自需要独立形态设计。
3. **真正的产品短板**集中在两处：`isSudo` 提权交互（Windows 上 UAC 是刚需，目前只记录字段）与跨页面的一致性打磨（本批修的多数属此类）。

---

## 六、2026-12-01 第五批补充结论

1. **视觉回归的门槛不在"能不能截图"，在"确定性"**。两次运行不一致，基线就永远是红的——而调高阈值只会把真回归一起放过。本批两个不确定性（随机临时目录、`TEMP` 的字符串形态）都不是渲染问题，而是**工具把环境变量原样渲染进了界面**；这类问题只有"先自证两次运行逐像素一致，再建基线"才会暴露，先建基线再比对只会得到 10 张红图，然后归咎于"渲染不稳定"。
2. **深色形态的性价比极高**：一次就照出 3 处主题色快照遗漏，其中"选中行模块名完全隐形"属功能性缺陷而非配色偏好。三者根因统一为「构造期快照 `UiTheme.X`，主题切换时不刷新」，可以直接写成规范条款（见 `FlyEnvDotnet-编程规范.md`）——凡是命令式控件，语义色要么走 `DynamicResource`，要么纳入 `UiThemeScope` 回调，不允许只在构造时赋值。
3. **固定像素值在响应式布局里迟早出问题**：上一批"全局菜单封顶 250"的取舍只在 1080×680 成立，到 760×520 就把模块列表压到 3 行。比例分配（3:2）才随窗口变化——这条同样适用于后续任何"两段式"面板。
4. **门禁的报告要比门禁本身更可读**：光说"红 11 张"没用，能给出「差异区域 + 框内密度 + 差异图」才能让人 30 秒内判断是"位移/文字变了"还是"整块没了"，也才知道该修哪里。

---

## 七、2026-12-01 第六批补充结论

1. **"偏色"要先变成数字再动手**。同一个词，肉眼只能说"看着有点糊"，量化后是 2.0:1 / 2.7:1（AA 小字要 4.5:1），改完是 5.3–6.2:1——有了前后数字，才谈得上"修好了"，也才能让 `ThemeBadgeContrastTests` 接手兜底，而不是等到下次换色再靠人眼回查。
2. **语义色不能一码两用**。`DarkSuccess` 是"深底上可见的文字/图标色"，为可见性被调亮；把它当底色压白字，矛盾是结构性的，换任何色号都只是把 1.8:1 变成 2.2:1。所以徽章必须成对定义底色与文字色（FLY1502）——**一个色号只承担一种职责**，这条比任何具体色值都重要。
3. **截图形态要覆盖"数据为空的页面照不到的东西"**。徽章只在有本地包索引、有运行态时才出现，真实页面截图撞不到；把控件族单独摆出来成一张"族样本"，才能把这类"条件渲染"的组件纳入门禁。同一窗口切主题各截一张，还顺带证明了"不重建也能变色"——一句代码注释说不清的事，两张图说清了。
4. **先出方案也是交付**。`isSudo` 涉及 UAC 交互（CI 不可自动化）、进程模型选择（是否引入提权子进程）、以及既有架构裁决（不引入常驻 Helper），这三件事都不该在"顺手实现"的批次里顺手决定；把现状核实（含**更正文档里不成立的表述**）、三种选型的取舍、验收判据写清，比先写一半代码更有价值。

---

## 八、2026-12-01 第七批补充结论

1. **"勾了没用"最伤的不是功能缺失，是失败无声**。修复前 isSudo 的真实后果是：用户勾上、执行、看到 `[exit 5]`，然后无从判断是权限、路径还是命令写错。所以这一批的验收判据里，"不支持提权时给出可读原因**且普通执行器调用次数为 0**"比"能提权成功"更重要——后者要 UAC，前者才是每天都会走到的路径。
2. **不引入常驻 helper 的裁决能被满足，靠的是"启动分流"而不是"另起一套进程"**。`--elevated-run` 在 Serilog/Avalonia/单实例之前就返回，正常启动链一行没改；helper 复用同一个 exe，也就不存在"多一个要打包/签名的二进制"。这是方案 B 唯一能同时满足"真提权"和"不改启动链"的形态。
3. **提权路径的每个"省事"都会变成隐蔽缺陷**：spawn 加 Job Object 省事 → 提权服务被连带杀掉；新实例复用同一管道省事 → 单实例互斥把它转发回旧实例，等于没重启；重启后不退出旧实例省事 → 两套运行态互相矛盾。三处都已在代码注释里写明"为什么不能省"。
4. **探针假绿是本项目最该防的缺陷类型**（这是第二次）。语言包 key 覆盖测试写成 `Get(...) != key` 时，删掉一个 key 仍然绿——因为回退链把"缺失"翻译成了"中文"。**判据必须落在缺陷发生的那一层**：要判语言包，就读语言包，别读解析后的视图。同理，本批三处代码注入（UAC 分支、token 校验、审计调用）都是先证明"改坏了会红"，才相信绿是真的。

## 九、2026-12-02 第八批补充结论（收尾）

1. **"没进基线的东西"约等于"没有验证过"**。诊断页此前从未进截图基线，第一次纳入就照出它最核心的空态——「暂无告警」**从来没被画出来过**。逐层拆解是两个缺陷叠加：空 `ListBox` 的白底把占位压住，列表隐藏后父 `Grid` 又塌成 0 高把占位裁掉。三次肉眼评审都没发现，因为"一块空白"看起来太像"设计成留白"。
2. **"布局有 bounds" 不等于 "画出来了"**。探针给出 `IsVisible=True`、`Bounds=(448,37,81,26)`、`Foreground=Red`，而整块区域零非背景像素——若只查属性，会得出"好的"结论。**判"用户能不能看见"只能数像素**：这次用 40 行手写 PNG 解码（无 PIL 依赖）逐行统计非背景像素，才把"不可见"钉成事实。
3. **i18n 的判据要能区分"有 key"和"翻过"**。上一批的诚实登记（28 个包英文占位）这次补齐，并把测试从"key 存在"升级为"与 en-US 文案不同"——前者只能保证界面不吐 key，后者才保证用户读得懂。删/占位 → 红，恢复 → 绿。
4. **源码行尾是会渗进 UI 的隐性输入**。C# 原始字符串字面量保留源码行尾，一次 python 文本模式改写（Windows 下 `\n`→`\r\n`）就让截图里的编辑器状态栏从 `181 B·LF` 变成 `191 B·CRLF`，门禁红了而"代码逻辑一行没动"。**凡是会渲染进界面的字符串，其来源必须是可归一化的**——截图工具现在写盘前统一 LF。
5. **顺手核对"判据的失败方式"比补充功能更值钱**：本批第二次撞到"假绿"的近亲——`dotnet test --no-build` 在构建失败时照样跑旧二进制，测试全绿而代码根本没编译进去。现在的纪律是：**先看 BUILD=0，再看测试结果**。
