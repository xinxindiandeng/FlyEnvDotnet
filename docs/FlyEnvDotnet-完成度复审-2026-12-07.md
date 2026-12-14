# FlyEnv.NET 完成度复审（2026-12-07）

> 审计对象：`G:\学习demo\CSharpDemo\FlyEnvDotnet`（分支 `ci`，HEAD `8cba51a`）
> 审计方式：**实测优先**——构建、全量测试、模块/页面/语言包/基线计数、CI 运行结果、工作区差异，全部现跑现取；文档只作为线索，不作为证据。
> 与既有文档的关系：`FlyEnvDotnet-对比审计-完成进度.md` 记「与 demo 的对齐过程」，`FlyEnvDotnet-工程质量审计-2026-12-02.md` 记「代码质量缺陷与修复」。本文是**第三份、独立复核**：只回答两个问题——**做到什么程度了**、**还差什么**，并把上一轮文档里已经过时的数字纠正过来。

---

## 0. 实测基线（全部为本次现跑结果）

| 项 | 实测值 | 取证方式 |
|---|---|---|
| Release 构建 | **0 警告 0 错误**（6.45 s） | `dotnet build FlyEnv.slnx -c Release -warnaserror` |
| 全量测试 | **1619 例：1617 通过 / 2 失败** | `dotnet test -c Release --no-build` |
| 失败归因 | 2 例均为**沙箱**拦 `reg.exe`（`EnvironmentZeroPollution`），非代码缺陷 | 失败堆栈 |
| 分项 | Core 65 / Application 384 / Infrastructure 261 / Ui 586 / Flow 21 / Contract 302 | 同上 |
| 源码规模 | **414 个 `.cs` / 42,700 行**（排除 `bin/`、`obj/` 构建产物） | `python tools/facts.py` |
| 测试规模 | **219 个 `.cs` / 28,990 行**（测试:源码 ≈ **0.68 : 1**） | 同上 |
| 模块数 | **70 个**（41 服务型 + 29 工具型），16 个分类，69 份 `PlatformProfile.json` | 扫描 `[ServiceModule]` |
| 页面数 | **15 个注册**（11 全局 + 1 模块模板 + 3 扩展） | `PageRegistrar.cs` |
| i18n | **31 个语言包 × 467 key，全部相等**（无一包缺 key） | `Lang/*.json` 逐包计数 |
| 应用层文案 | 代码注册 **60** 个 `app.*`，其中 **仅 11 个**进了语言包，**49 个未本地化** | `ApplicationStrings.cs` × `zh-CN.json` 差集 |
| 截图基线 | **40 张 PNG** | `tools/FlyEnv.Ui.Shots/baseline/` |
| CI | HEAD `8cba51a` **两条腿全绿**（Windows 阻塞含渲染冒烟；Linux 探索腿也绿） | GitHub Actions API |
| 工作区 | **83 项未提交**（59 改 + 24 新增） | `git status --porcelain` |
| 规范红线 | `TODO/FIXME/HACK/NotImplementedException` **0 处** | 全库 grep |

> 与上轮文档的差异（**本文以实测为准**）：
> - 模块数文档写 **68**，实测 **70**（新增了 AI 编码 CLI 一类，见 §2.1）。
> - i18n key 数文档里 **435 / 436 / 467** 三个数字并存，实测 **467**（435 是第九批前、436 是 N-1 后）。
> - 截图基线文档速览表仍写 **24 张**，实测 **38 张**（本轮新增提权管理页浅/深 2 张后为 **40 张**）。
>
> **2026-12-14 追加（当前事实，`python tools/facts.py` 实测）**：语言包仍 31 个，key 已增至 **469**（全包一致）；`ApplicationStrings` 注册 **63** 条 `app.*`，进语言包 **11** 条、未本地化 **52** 条；源码 **422** 个 `.cs` / **45,617** 行，测试 **268** 个 `.cs` / **38,830** 行（比例 0.85:1）；模块 70（41 服务 + 29 工具）、档案 69、注册页 15、截图基线 40、规范红线 0。Release 构建 0 警告 0 错误；全量测试 0 失败（Core 91 / Application 667 / Infrastructure 309 / Ui 649 / Flow 26 / Contract 302 = **2044** 通过；E2E 21 通过 / 48 跳过）。失败文案策略②已落地 `FailureText` + 守卫测试（见 §5 P2-2）。

---

## 1. 结论速览

| 维度 | 完成度 | 状态 | 依据 |
|---|---|---|---|
| **可安装 / 可探测 / 可启停 形态的模块** | **100%** | ✅ 已对齐 | 69 个走 `InstallableModuleBase`（7 个兼实现 `IDatabaseModule`）+ 1 个声明式示例，档案齐备 |
| 模块总量（对 demo 71 项口径） | **83%（59/71）** | ⚠️ 口径不可复现 | 剩余 12 项 = 8 管理面 + 4 低频组件（§3） |
| 全局页与导航 | **~92%** | ✅ | 11 个全局页 + 模块页模板 + 3 个扩展页 |
| 设置分区（对 demo 22 区） | **~75%** | ✅ 已裁决 | 14 区对应，7 区判定不迁移/暂缓 |
| 自定义模块（CustomerModule） | **~98%** | ✅ | 定义面 + 运行面 + 图形化增删改 + 提权执行 |
| AI 助手 | **~70%** | ✅ 核心面 | 流式对话/模板/持久化；demo 的 macOS 引导 Task 未迁移 |
| 定时任务 Cron | **~75%** | ✅ 核心面 | 解析/调度/落盘/立即执行；系统计划任务列表未迁移 |
| UI 壳 i18n | **100%（31×467）** | ✅ | 契约测试锁死 key 集合与占位符 |
| 应用层 i18n（报错/诊断） | **~18%（11/60）** | ⚠️ 已知缺口 | 49 条长诊断仍为中文（§5 P2-2） |
| 后端纵深（.NET 独有） | **超集** | ⭐ | 看门狗/探活/审计/快照/更新编排/站点/隧道/shim/IPC 全部在位 |
| 工程质量 | **良好** | ✅ | 2044 测试全绿（另 E2E 21 通过 / 48 跳过）、CI 双绿、0 警告、0 TODO、锁文件 |
| 发布工程 | **~75%** | ✅ 可交付 | RID 自包含发布 + 体积门禁 + 安装器 + 签名链路；未验项=签名证书与安装器真机安装（§5 P2-4） |
| **综合（对 demo 的产品面）** | **≈ 85%** | — | 缺的是管理面面板 + 人工验收，不是核心能力 |
| **综合（工程可交付度）** | **≈ 90%** | — | 缺发布工程与人工验收两项 |

一句话结论：**核心功能已经"能日常用"，剩下的差距集中在三处——管理面 UI 面板（12 项）、应用层文案本地化（49 条）、发布工程（体积/签名）。另有一项流程问题比功能更急：83 项已完成的修复还没提交。**

---

## 2. 功能面完成度

### 2.1 模块层：70 个，69 个同构 + 1 个声明式示例

按 `[ServiceModule]` 特性实测统计（不是文档引用）：

| 分类 | 数量 | 模块 |
|---|---|---|
| Language（语言/运行时） | 17 | node java python php go rust bun deno perl zig erlang flutter gradle dotnet ruby swoole-cli roadrunner |
| DataBaseServer | 7 | mysql mariadb postgresql mongodb clickhouse neo4j qdrant |
| AiCoding（AI 编码 CLI） | 6 | claudecode codex copilotcli opencode kimi antigravity |
| WebServer | 5 | nginx apache caddy frankenphp httpserver |
| ServiceGovernance | 5 | consul etcd temporal temporalcli nacos |
| SearchEngine | 5 | elasticsearch meilisearch typesense zincsearch solr |
| Ai | 4 | ollama n8n cliproxyapi hermes |
| NetworkTunnel | 3 | cloudflared frpc frps |
| Console | 3 | git composer mkcert |
| CacheAndQueue | 3 | redis memcached rabbitmq |
| Other | 3 | emqx tomcat + 声明式示例 |
| DnsServer / ContainerRuntime / FtpServer / ObjectStorage | 2+2+2+2 | adguardhome numa / docker podman / pureftpd ftpsrv / minio rustfs |
| EmailServer | 1 | mailpit |

**关键判据**：41 个服务型 + 29 个工具型（`IsService=false`，无参调用只打印用法）。
工具型不进「服务总览」「启动组」，但**安装功能完整**——这是上一轮修正过的语义，实测代码一致。

每个**可安装**模块 = 1 个模块类 + 1 份 `PlatformProfile.json`（声明 win/linux/macos 三平台 binLayout、端口、启停模板；69 份档案对应 69 个可安装模块，声明式示例无档案），
新增模块的成本仍是「2 个文件 + 1 行测试」，X7 源生成管线没有退化。

### 2.2 页面与导航：15 个注册页

- **全局页 11**：服务总览、AI 助手、定时任务、自定义模块管理、启动组、设置、诊断、审计、日志中心、软件更新、关于。
- **模块页模板 1**：`module:<flag>`，通用 5 页签（服务/包/配置/错误日志/访问日志）。
- **扩展页 3**：`ext:site`（站点管理）、`ext:php-ext`（PHP 扩展）、`ext:phpmyadmin`。

### 2.3 关键功能组件状态（逐项实测）

| 能力 | 状态 | 证据 |
|---|---|---|
| 自定义模块增删改 | ✅ | `global:customer-modules` + 保存即时生效（落盘→注册→页面表→侧栏） |
| 配置/日志图形化编辑 | ✅ | TKCode.Arc CodeEditor（Monaco 架构），保留原编码/行尾/`.bak` |
| 内嵌终端 | ✅ | stdin 端到端由真实子进程夹具验证（`EchoFixture`） |
| isSudo 提权 | ✅ 代码完成（含勾选即重启入口）/ ⚠️ 人工验收缺 | `--elevated-run` 分流、token 三重校验、审计留痕 |
| 本地通知横幅 | ✅（**未提交**） | `UserNotified` → `ShellViewModel` → `NotificationBannerControl` |
| 视觉回归门禁 | ✅ | 40 张基线，`--smoke` 守空白、`--check` 守像素 |
| 商店全量遍历 | ✅ 12-07 重跑，证据入库 / ⚠️ 大体积未全覆 | `sweep --small/--large` + JSONL；21/56 通过，5 失败均为网络（`docs/evidence/2026-12-07-store-sweep/`） |

### 2.4 设置、托盘、CLI

- **设置**：语言/主题/关闭即托盘/启动隐藏/开机自启/自动启动服务/代理/模块显隐/自动检查更新/UI 字体/代码字体/许可证/UIConfig/ForceStart 取舍。
- **托盘**：显示主界面 / 全部启动 / 退出；`AutoHide` + `closeToTray` 已真实生效（含退出死锁修复）。
- **CLI**：`start/stop`、`site`（建站/改站/别名/SSL/隧道）、`path`、`privilege`、`sweep`、`pkg`——共 **6 组**子命令面，85 条控制台文案（中文，见 §5 P2-2）。

### 2.5 i18n：UI 壳 100%，应用层 18%

| 层 | key 数 | 本地化 |
|---|---|---|
| UI 壳（`ui.*`） | 467 × 31 包 | ✅ 100%，契约测试锁 key 集合/占位符/非英文占位 |
| 应用层交互面（cron 预设/校验、AI 模板、通知标题正文） | 语言包内共 31 条 `app.*`（其中 11 条来自 `ApplicationStrings`） | ✅ |
| 应用层长诊断（`app.ipc.*`/`app.orchestration.*` 等） | **49 条未进包** | ❌ 中文 |

结论：**界面语言可以切换，报错语言不能**。这是当前最容易被用户感知的"半成品感"来源。

### 2.6 视觉门禁：40 张

浅色/深色/窄窗三形态，覆盖主窗口、模块页、设置页、自定义模块三页签、终端、AI、Cron、诊断、审计、徽章族、isSudo 三态、通知横幅。
门禁本身有自证（`--self-test` 比对器、`--smoke-self-test` 空白判定），并在 CI 上**只跑冒烟不跑像素**——理由充分（runner 字体栈不同），但代价是**像素回归只能在开发机守**。

---

## 3. 与 demo 的差距（12 个 = 8 管理面 + 4 低频组件）

> ⚠️ **口径不可复现**：`demo/` 在 `.gitignore` 里（第 34 行），且本地目录当前为**空**（0 个文件）。
> 下面的清单来自上一轮审计记录，**本次无法逐项复核**；判定规则与重建方法见
> `docs/demo-模块对照清单.md`。
> 口径：71 − 59 = **12**，其中 8 项管理面/依附型 + 4 项低频 UI 组件。
> `FlyEnvHelper` / `LanguageProjects` **不计入**这 12 项（无对应进程与数据模型，属明确不迁移）。

| 项 | 性质 | 现状 |
|---|---|---|
| mcp | MCP 服务器管理面（配置型 UI） | 未做 |
| startupgroup | 宿主管理界面 | 已以全局页形态存在（`global:startup-group`） |
| tools | 第三方工具/源管理入口 | 未评估 |
| dns | DNS 管理面板 | 部分（numa/adguardhome 以模块形态存在） |
| cloudflaretunnel | 隧道配置 UI | 数据面已有（`TunnelCoordinator`），UI 未做 |
| phppm | PHP-FPM 子服务管理 | 未做（依附 php 模块） |
| openclaw | AI 交互面板 | 未做（与 AI 助手功能重叠，需先裁决） |
| hosts | hosts 文件编辑器 | 已由 `SiteCoordinator` 承载 |
| Feedback / FloatBtn / AppDrawer / Capturer | 低频 UI 组件 | 未做 |

**判断**：这 12 项里，**没有一项属于"核心工作流缺失"**——装服务、起停、建站、看日志、改配置、定时任务、AI 对话都已闭环。剩余是"管理面板"与"演示性组件"。

---

## 4. 工程质量现状

**做得好的（本轮复核仍成立）**

1. 自定义 Roslyn Analyzer 把架构红线编译期报错（`.Result`/裸 `Thread`/未登记 `Task.Run`/字符串 `Process.Start`）。
2. 参数数组全程不经 shell；超时即树杀；孤儿 PID 对账。
3. 原子写 + `.bak` 回退贯穿 settings/config/chat/site/hosts。
4. 事件总线每订阅者独立有界通道；页面缓存 LRU + 真 `Dispose`。
5. 契约测试 302 例，且专门防"探针假绿"（语言包测试曾对漏 key 结构性不可能失败，已改读 JSON 本身）。
6. **CI 真的会红，也真的被修到绿**：本轮 5 次连续失败（构建/冒烟）→ 定位 → 修复 → `8cba51a` 双绿，不是靠放宽门禁过关。

**本轮新发现（详见 §5）**

- 83 项改动未提交（流程风险，P1）。
- 三处文档数字漂移（口径风险，P1）。
- demo 副本未入库（可复现性风险，P2）。
- 49 条应用层文案未本地化（体验缺口，P2）。
- 商店遍历有未复测项（质量证据缺口，P2）。
- 产物未按 RID 裁剪（578 MB 含 17 平台原生库，发布工程缺口，P2）。

---

## 5. 本轮发现的问题

### P1-1　83 项已完成改动没有提交，远端"绿"不等于本地"绿"

- **证据**：`git status --porcelain` = 83 项（59 改 + 24 新增）；HEAD `8cba51a` 的 CI 双绿，但**通知横幅、31 包 i18n 补齐、21 份 `packages.lock.json`、依赖升级**全部只存在于工作区。
- **影响**：CI 绿给人"这批都验过了"的错觉；一旦机器故障或误 `checkout`，这批工作直接消失。这也是本轮审计最该先处理的事——**它比任何功能缺口都更接近"不可挽回"**。
- **建议**：按逻辑拆 4 个提交（通知横幅 / i18n 交互面 / 锁文件+依赖升级 / 文档），推上去让 CI 对**真实代码**绿一次。

### P1-2　三处文档数字漂移，会误导下一轮审计

| 项 | 文档写 | 实测 |
|---|---|---|
| 模块数 | 68 | **70** |
| i18n key | 435 / 436 / 467 并存 | **467** |
| 截图基线 | 速览表 24 张 | **40 张** |

- **影响**：完成度百分比直接建立在这些数字上；下一轮审计要么重复核对，要么继承错误。
- **建议**：把「模块数 / 页面数 / key 数 / 基线数」做成一条脚本（4 条 grep/统计），写进 CI 或 pre-commit，文档只引用脚本输出。

### P2-1　demo 参考副本未入库，对比口径不可复现

- **证据**：`.gitignore:34 demo/`；本地 `demo/FlyEnv` 为空。
- **影响**：71 项对照、剩余 12 项清单，换人换机都无法复核；"83%"这个数字只能信文档。
- **建议**：把对照结论落成 `docs/demo-模块对照清单.md`（模块名 + 三件套路径 + 判定 + 日期），demo 本身不入库（它自带 `.git`）。

### P2-2　应用层长诊断文案（策略②已落地，剩余页面逐步收口）—— 2026-12-14 更新

- **原证据**：`ApplicationStrings` 注册 60 个 `app.*`，语言包只覆盖 11 个，差集 49 条（`app.ipc.*`、`app.orchestration.*`、站点/隧道/更新失败详情）。
- **影响**：非中文用户"界面是母语、报错是中文"。
- **现状（2026-12-14）**：策略②已按 `docs/失败文案口径-2026-12-07.md` 落地——`src/FlyEnv.Ui/ViewModels/FailureText.cs` 统一把 `OperationResult` 的 `code` 映射为本地化前缀（状态栏只显示通用语 + 代码），原始详情进悬停/日志；守卫测试 `tests/FlyEnv.Ui.Tests/FailureTextTests.cs` 禁止 ViewModel 再直接读取 `Error?.Message`。已覆盖模块卡片、包管理、服务管理、phpMyAdmin、站点管理/创建/删除/更新。`ApplicationStrings` 现注册 **63** 条，未进语言包 **52** 条——按策略②它们只作为日志/悬停详情，不再要求逐条翻译；但 AI 助手、终端、Cron、审计、设置、全局日志、PHP 扩展、更新、自定义模块等页面仍有少量 `ex.Message` 直接进状态栏/报告，属后续收口项。

### P2-3　商店遍历有未复测项 —— 2026-12-07 已重跑收口

- **12-06 证据**：small 批 14/22 通过、3 缺陷（`ruby` 加密包、`apache`/`nginx` StartFailed）；large 批 `neo4j` StartFailed；`elasticsearch` ProbeFailed。
- **2026-12-07 重跑**（证据入库：`docs/evidence/2026-12-07-store-sweep/`，含 JSONL 与失败归类）：56 个有版本目标中 **21 通过**、5 InstallFailed、26 NoVersion、4 SkippedManual，退出码 1（门禁语义正确）。
- **历史缺陷复测**：`apache`/`nginx` **PASS**（启动链修复生效）；`bun`/`zincsearch`/`memcached` **PASS**（binLayout 已正确）；`ruby` **PASS**（工具型安装解压，非崩溃）。`neo4j` 档案修复无法验证——本网络 `dist.neo4j.org` 返回 CloudFront **403**（区域封锁），包拿不到。
- **5 个 InstallFailed 全部是网络，不是模块缺陷**：`golang`(go.dev 超时)、`gradle`(307 跳 GitHub 且镜像不覆盖跳转)、`neo4j`(CDN 403)、`python`(python.org ~4 KB/s)、`tomcat`(dlcdn ~330 B/s)。单条探测与测速记录见证据 README §3；同轮 GitHub 托管的包经 `ghfast.top` 均通过可作对照。
- **遍历顺带发现的两个工具缺口**（已在代码里处置/记录）：① JSONL 带 UTF-8 BOM（`json.loads` 报错），`WriteJsonl` 已改无 BOM，并已重建后实测（`bom=False`）；② 镜像只改写原始 GitHub 地址，**无法覆盖"官方地址 307/302 跳到 GitHub"**（`gradle` 即此类）——**2026-12-14 已实现**：直连失败后逐跳解析重定向（禁用自动跳转、到达 GitHub 即停），对最终 GitHub 地址追加镜像候选，单测 `DownloadMirrorTests` 覆盖；未做真网复测。
- **大体积补测**：`temporal` 1.32.2 **PASS**（生成配置→启动→7233/7243 探活→优雅停止，186 s；12-06 StartFailed 的 binLayout 修复确认）；`elasticsearch`（643 MB）第 671 s 被 `artifacts.elastic.co` 强制断连（~30–95 KB/s），包未拿到 → `startupGraceSeconds` 修复**仍无法验证**。
- **遍历顺带发现的第三个工具缺口**：`--only-large` 会静默排除体积探测失败（`?`）的模块（`temporal` 首跑得到"1 个目标 → 0 批"、退出 0）——**2026-12-14 已修**：`--only-large` 下体积未知目标按保守策略进入串行批次（普通遍历仍按小包并发，保住 `--only-small` 覆盖率），计划输出同步标为“大(串行)”，单测 `SweepPlannerTests.Plan_OnlyLarge_IncludesUnknownSizeSerially` 覆盖。

### P2-4　发布工程：RID 发布已落地，签名/安装器同日补齐

- **原实测**：`src/FlyEnv.Hosts.Desktop/bin/Release/net10.0` 共 **578 MB**，其中 **552 MB 是 `runtimes/` 下 17 个平台的原生库**；pdb 占 304 MB。
- **已落地**：`tools/publish.py`（RID 自包含 + 补齐 AOT 宿主 + 剥原生 pdb + 体积门禁，120.6 MB）；CI `package` 腿；锁文件快照/还原。详见 `docs/发布工程-2026-12-07.md`。
- **2026-12-07 补**：`installer/FlyEnv.iss` + `tools/installer.py`（Inno Setup，默认按用户安装）；`tools/sign.py`（Authenticode，证书只从 Secret/环境变量进入，无证书默认跳过、`--require` 硬失败）；CI 增装 Inno、产 `installer-win-x64` 产物、按 Secret 条件签名。
- **仍未做**：`PublishTrimmed`（Avalonia 反射绑定 + 截图回归约束，见发布工程 §四）、自动更新下载安装。
- **验证边界**：本机无 Inno Setup 且当前网络无法访问 GitHub release → 安装包编译留给 CI 验证；签名无真实证书 → 仅验证了脚本各分支与 signtool 探测。安装器真机安装/UAC 属人工验收（与 P3-1 同清单）。

### P2-5　锁文件与 AOT 项目不兼容：`--locked-mode` 只能用于 Windows 腿

- **现象**：Linux 腿还原失败，注解给出 `NU1004: runtime identifiers have changed: linux-x64 vs lock file's win-x64`（涉及 `FlyEnv.Helper`、`FlyEnv.Hosts.ModuleHost`）。
- **根因**：这两个工程开了 `PublishAot`，SDK 据此把 `RuntimeIdentifier` 推断成**当前平台**，锁文件因此记的是 `win-x64`；换到 Linux 就成了不一致。**不是配置错误，是锁文件与 AOT 的固有不兼容**——NuGet 没有"一份锁文件覆盖多 RID"的机制。
- **处置**：Windows 腿保留 `--locked-mode`（权威、阻塞）；Linux 腿改普通还原并在 `ci.yml` 写明原因；**不**把两个 AOT 项目摘出锁文件（它们最怕依赖漂移）。
- **影响**：Linux 侧的依赖可复现性不成立。要成立，得按 RID 分别锁，或改用不推断 RID 的构建配置——都属发布工程范畴（P2-4），一起做。

### P3-1　UAC 真实弹窗未人工验收

沙箱拦 `runas`，只能真机点"是/否"。**2026-12-07 补**：管理页勾选「需要管理员权限」即就地显示「以管理员身份重启」，窗口级测试覆盖了可见性三态与"调用一次即退出"契约；同时修掉了会让重启退化成"应用直接消失"的固定互斥名问题（互斥名改为随管道名派生）。真实 UAC 弹窗与安装后行为仍属**待执行**验收，不是待开发。

### P3-2　Linux 腿虽绿但未人工验收
CI 的 Linux 腿是 `continue-on-error`（探索性），hosts 写入、shim 生成、无 UAC 降级都没被真人跑过。当前把它当阻塞门禁会一上手就红——**维持现状是对的**。

---

## 6. 建议的下一步顺序

| 序 | 动作 | 理由 | 成本 |
|---|---|---|---|
| 1 | **提交并推送现有 83 项**（拆 4 个逻辑提交） | 未提交的完成度等于 0，且随时可能丢 | 1 小时 |
| 2 | 用脚本固化四个计数（模块/页面/key/基线）并写进 CI | 让下一轮审计不必再人工核对 | 1 小时 |
| 3 | 落一份 `docs/demo-模块对照清单.md` | 恢复对比口径的可复现性 | 2 小时 |
| 4 | ~~跑 `sweep --small` 收口 P2-3，JSONL 入库~~ | 已完成（2026-12-07，证据见 `docs/evidence/2026-12-07-store-sweep/`） | — |
| 5 | 裁决 49 条长诊断策略并落地 | 消除"界面母语、报错中文" | 1 天 |
| 6 | 发布工程：RID 发布 + 裁剪 + 签名 | 决定"能不能发出去" | 1–2 天 |
| 7 | UAC 与 Linux 人工验收清单执行 | 两项只能在真机做 | 半天 |

**不建议现在做的**：继续移植模块（边际价值已很低）、抽 Core 端口（触发条件是"做 Web/MCP 宿主"）、补低频 UI 组件（Feedback/FloatBtn 等）。

---

## 7. 审计局限（必须声明）

1. **未做运行时剖析**：启动耗时、RSS、GC 压力仍无数据，本文不给"快/慢"结论。
2. **Contract 2 例失败为环境所致**：沙箱拦 `reg.exe`，放开环境应复跑确认（历史一致）。
3. **demo 副本缺失**：§3 的 12 项清单来自文档，本次无法逐项复核。
4. **未做渗透测试**：安全结论沿用上一轮读码结论（F-23 站点名注入已修、F-14 提权 TOCTOU 保留）。
5. **遍历数据的边界**：12-06 的小批缺陷已由 2026-12-07 重跑复测（证据入库，21/56 通过）；但失败项中有 5 个是本机网络（GitHub/go.dev/python.org/neo4j CDN 不可达或限速）而非产品缺陷，且大体积模块只补测了 `elasticsearch`。故"所有模块都能装能起"仍不成立，只能说"可达的包都通过、不可达的包无法判定"。

---

## 8. 执行记录（2026-12-07 当日落地）

审计当天的建议 1–3 已执行；第 6 项（发布工程）同日补齐；第 4 项 sweep 与第 7 项人工验收见 §9：

| 动作 | 结果 |
|---|---|
| **提交并推送 83 项待提交改动**（拆 5 笔：i18n 交互面 / 通知横幅 / 锁文件+依赖升级 / 语言映射测试 / 文档） | 工作区清零，远端 CI 对**真实代码**跑绿（Windows 阻塞腿） |
| **`tools/facts.py` + CI 事实表步骤** | 模块/页面/语言包/基线/规模/红线一条命令复算，写进 step summary；顺手纠正本文初稿被 `bin/obj` 污染的规模数字 |
| **`docs/demo-模块对照清单.md`** | 固化「71 − 59 = 12（8 管理面 + 4 低频组件）」口径、三级判定规则与重建步骤 |
| **Linux 腿 NU1004 定位与处置** | 锁文件与 AOT 的 RID 冲突（新增 P2-5），Linux 腿改普通还原并注释原因 |
| **发布工程（P2-4）** | `tools/publish.py`：RID 自包含 + 补齐 AOT 宿主 + 剥原生 pdb，578 → 120.6 MB，体积/完整性门禁；CI `package` 腿 |
| **安装器 + 签名链路（P2-4 收尾）** | `installer/FlyEnv.iss` + `tools/installer.py`（默认按用户安装）；`tools/sign.py`（证书只从 Secret/环境变量进入）；CI 条件签名 + `installer-win-x64` 产物 |
| **UAC「勾选即重启」（P3-1 的可执行部分）** | 管理页编辑器勾选 isSudo 即显示「以管理员身份重启」；修复固定互斥名导致的"重启后应用直接消失"；截图 `customer-manager-sudo` 浅/深进基线 |
| **Linux 两条时间敏感 flaky** | 配置自动加载改为"后发起者胜出"+可等待落定；流程测试把"暂停后立即断言"改为有上限的条件等待（30s） |
| **商店遍历重跑（P2-3 收口）** | 56 个目标 **21 通过 / 5 InstallFailed / 26 NoVersion / 4 SkippedManual**；5 个失败经独立探测确认全是网络（go.dev、GitHub、python.org、dlcdn.apache.org、neo4j CDN），非模块缺陷；`apache`/`nginx`/`bun`/`zincsearch`/`memcached`/`ruby` 复测 PASS；`temporal` 大体积单独复测 **PASS**（StartFailed 修复确认）；`elasticsearch` 被上游 CDN 断连，未能验证；JSONL 与归类入库 `docs/evidence/2026-12-07-store-sweep/`；顺带修 `WriteJsonl` 的 UTF-8 BOM |
| 仍待做 | 失败文案策略②剩余页面收口（AI/终端/Cron/审计/设置/全局日志/PHP 扩展/更新/自定义模块仍有 `ex.Message` 直出）、签名证书/安装器真机安装、UAC 与 Linux 人工验收、`elasticsearch` 在可达网络下复测、其余大体积模块（java/mongodb/ollama 等）遍历、重定向镜像/`--only-large` 真网复测 |

> 顺带澄清 P2-3 的现状：12-05 那次 sweep 报出的 `apache`/`bun`/`golang`/`zincsearch`/`cliproxyapi`/`memcached`
> 「可执行文件不存在」，其 `binLayout` 现在都已改成包内真实布局（如 `{root}/Apache24/bin/httpd.exe`、
> `{root}/go/bin/go.exe`、`{root}/bun-windows-x64/bun.exe`），tar.xz/7z/单文件包也已支持。
> **结论从"有缺陷"下调为"证据待刷新"**——需要一次新的遍历来确认，而不是继续按旧日志当缺陷。

---

## 附：复现本文全部数字

```bash
# 构建 + 测试
dotnet build FlyEnv.slnx -c Release -warnaserror
dotnet test  FlyEnv.slnx -c Release --no-build

# 模块 / 页面 / 语言包 / 基线 / 规模 / 规范红线 —— 一条命令
python tools/facts.py          # Markdown 表格
python tools/facts.py --json   # 机器可读（CI 与后续脚本消费）

# CI
# https://api.github.com/repos/xinxindiandeng/FlyEnvDotnet/actions/runs?per_page=1
```

> `tools/facts.py` 是本轮补的：上一版附录让读者自己 grep 五条命令，而 grep 的口径
> 很容易出错——本文初稿的「486 个 .cs / 43,562 行」就是把 `bin/`、`obj/` 里的生成文件
> 也数了进去，排除构建产物后实为 **414 / 42,700**。计数一旦写死在文档里就必然漂移，
> 所以把它做成脚本，CI 每次构建都跑一遍。
