# demo 模块对照清单（与 Vue3 原版的对齐口径）

> 建立日期：2026-12-07　｜　上游基线：`FlyEnvDotnet-对比审计-完成进度.md`（2026-11-30 首次盘点）
> 本文解决一个具体问题：**「与 demo 对齐了多少」这个数字，换人换机能不能复算。**

---

## 0. 先说清楚一个前提

`demo/` 在 `.gitignore` 第 34 行（上游副本自带 `.git`，不能作为源码提交），
而 2026-12-07 复审时本地 `demo/FlyEnv` **是空的**。

结论：**「71 项 / 59 项对齐 / 剩余 12 项」这套口径，当前无法从仓库复现**，
只能信 2026-11-30 的盘点记录。本清单的作用是把那次的**判定结果**固化下来，
并写清重建方法——下次要复算时，按 §4 做一遍即可，不必再靠记忆。

---

## 1. 判定规则（什么才算「对齐」）

一个 demo 模块算「已对齐」，必须同时满足三级证据，缺一级就只能记为「部分」：

| 级别 | 要求 | 证据形态 |
|---|---|---|
| L1 可安装 | 商店能取到包、能解压、能落到 `modules/<flag>/<version>/` | 商店遍历 PASS / 契约测试 |
| L2 可探测 | 版本探测有正则、binLayout 与包内实际布局一致 | `PlatformProfile.json` + 遍历日志 |
| L3 可启停 | 声明的端口真的在 listen，跨过观察窗口仍存活 | 遍历日志 `Passed` / FlowTests |

只有 L1 而没 L3 的，记为「部分」——「进程在但端口没起」不算对齐。

---

## 2. 剩余 12 项（结论快照，未在 2026-12-07 复核）

口径：**71 − 59 = 12**，其中 **8 项管理面/依附型 + 4 项低频 UI 组件**。
`FlyEnvHelper` / `LanguageProjects` 不在这 12 项内（它们没有对应进程与数据模型，属"不迁移"）。

### 2.1 管理面与依附型（8 项）

| demo 项 | 性质 | 判定 | 说明 |
|---|---|---|---|
| mcp | MCP 服务器管理面（配置型 UI） | **未做** | 无对应页面 |
| startupgroup | 宿主管理界面 | **已覆盖** | 以全局页 `global:startup-group` 承载 |
| tools | 第三方工具/源管理入口 | 未评估 | 入口语义待定 |
| dns | DNS 管理面板 | **部分** | `numa`、`adguardhome` 以模块形态存在，无统一面板 |
| cloudflaretunnel | 隧道配置 UI | **部分** | 数据面 `TunnelCoordinator` 已在，UI 未做 |
| phppm | PHP-FPM 子服务管理 | **未做** | 依附 php 模块 |
| openclaw | AI 交互面板 | **未做** | 与现有 AI 助手功能重叠，需先裁决是否合并 |
| hosts | hosts 文件编辑器 | **已覆盖** | 由 `SiteCoordinator` 承载（原子写 + 托管块） |

### 2.2 低频 UI 组件（4 项）

| demo 项 | 判定 | 说明 |
|---|---|---|
| Feedback | 未做 | 反馈入口 |
| FloatBtn | 未做 | 悬浮按钮 |
| AppDrawer | 未做 | 抽屉容器 |
| Capturer | 未做 | 截图/抓取 |

> 这 4 项在模块目录盘点里也占位，所以计入 71；但它们不是"功能缺口"，
> 移植的边际收益接近零——需要时按组件补，不必进模块管线。

### 2.3 明确不迁移（不计入 12）

| demo 项 | 理由 |
|---|---|
| FlyEnvHelper | 本版无独立 helper 进程（提权走 `--elevated-run` 自身 helper） |
| LanguageProjects | 无对应项目语言数据模型 |

---

## 3. 本仓库现有模块（2026-12-07 实测 70 个）

按分类汇总，明细由 `python tools/facts.py` 输出（本文不复制逐项清单，避免又一次漂移）：

| 分类 | 数量 |
|---|---|
| Language | 17 |
| DataBaseServer | 7 |
| AiCoding | 6 |
| WebServer / ServiceGovernance / SearchEngine | 5 + 5 + 5 |
| Ai | 4 |
| NetworkTunnel / Console / CacheAndQueue / Other | 3 + 3 + 3 + 3 |
| DnsServer / ContainerRuntime / FtpServer / ObjectStorage | 2 + 2 + 2 + 2 |
| EmailServer | 1 |
| **合计** | **70**（服务型 41 + 工具型 29） |

其中 **AiCoding 一类（claudecode / codex / copilotcli / opencode / kimi / antigravity）
是 demo 没有的 .NET 版新增**——这也是「68 → 70」这个数字漂移的来源：
旧文档的 68 是这批 AI 编码 CLI 落地之前的数。

---

## 4. 如何重新复算（下次审计照做）

1. 克隆上游原版到 `demo/FlyEnv`（保持自带 `.git`，不要提交）：
   `git clone <上游仓库> demo/FlyEnv`
2. 按模块目录取三件套：`Module.ts`（元数据）、`Index.vue`（页面）、`aside.vue`（侧栏项）。
3. 归一化后与本仓库比对：忽略连字符/大小写，`[ServiceModule("flag")]` 对 `Module.ts` 的 key。
4. 对每个「demo 有、本仓库无」的项，按 §1 判级并更新 §2 的表。
5. 把新的结论写回本文件，并在 `FlyEnvDotnet-完成度复审-*.md` 里引用**本文件**，不要重复粘贴。

---

## 5. 为什么不做成自动比对

自动比对需要 demo 源码常驻，而它自带 `.git`（不能入库）、体积远大于本项目、
且上游随时可能变。把「判定」固化成人工清单 + 可重跑步骤，成本更低、结论更稳。
真正该自动化的是**本仓库侧的计数**（`tools/facts.py`），那部分已经做了。
