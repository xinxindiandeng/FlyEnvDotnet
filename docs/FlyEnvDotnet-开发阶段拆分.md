# FlyEnv.NET 开发阶段拆分（v2.2）

> 版本：v2.2
> 日期：2026-08-13
> 依据：[FlyEnvDotnet-开发文档.md](./FlyEnvDotnet-开发文档.md)（v1.2）；架构基准：[FlyEnv-DotNet-架构设计方案.md](./FlyEnv-DotNet-架构设计方案.md)（v0.7）
> 变更要点：**按「先框架 → 再下载程序 → 再软件交付 → 最后服务使用」重排开发顺序**；增加架构 v0.8 的 S1/S2 沙箱、平台能力门禁、默认扩展进程隔离、MCP/AOT 门禁和完整功能交付条件；下载地址内置复用原版 `api.one-env.com` 接口 + 支持自定义源与模板标识；日志/下载/解压路径可配置（默认运行目录）。

---

## 〇、需求优先级标定（本次四项要求）

| 需求 | 内容 | 优先级 | 落地阶段 |
| :--- | :--- | :--- | :--- |
| R1 | 下载地址：内置复用原版接口（`api.one-env.com/api/version/fetch`，`{app,os,arch}`→`[{url,version,mVersion}]`）；支持自定义下载地址（配置/扩展）；**支持标识**（`{app}{os}{arch}{libc}{version}` 模板占位 + PackageIdentity） | Must | P1（P0 预留接口） |
| R2 | 开发顺序：基础框架（无服务）→ 下载程序 → 现有服务软件 → 服务使用开发 | **结构约束** | P0→P3 |
| R3 | 日志/下载/解压路径可配置，默认运行目录（`paths.logs/downloads/modules`） | Must | P0（框架期即含） |
| R4 | 依据上述要求做优先级标定 | 本文档 | — |

**阶段总优先级**（MoSCoW，P0 最高）：

| 优先级 | 阶段 |
| :--- | :--- |
| **Must（必须）** | P0 基础框架与 Spike、P1 下载程序、P2 服务软件交付、P3 服务使用开发 |
| **Should（应该）** | P4 监控自愈、P5 热更新、P6 AI 与 MCP |
| **Could（可以）** | P7 打磨与 Android（Android 仍为实验性路线） |

---

## 〇.1 阶段总览（v2.1 新顺序）

| 阶段 | 名称 | 核心模块 | 里程碑（可演示） | 优先级 | 周期 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| P0 | 基础框架（**不含服务**） | C1–C9、A1/A2/A4–A6/A9/A14、I1/I3/I8–I10、X1/X7、H1/H3/H4、X4 最小 UI、MCP/AOT Spike、**S1/S2 沙箱 Spike** | 三平台最小包 → 路径配置生效 → 扩展骨架加载（无服务执行）→ 沙箱拒绝越权 | Must | 7–10 周 |
| P1 | 下载程序（软件包管理） | A16、C2（IPackageSource）、C9（PackageIdentity）、I11、I4、X4 包管理页、X6 CLI 包命令、**SandboxPolicy 接入** | 版本列表（OneEnv 内置源）→ 下载 → 校验 → 解压 → 包登记；自定义源模板生效；扩展下载权限受策略限制 | Must | 4–5 周 |
| P2 | 现有服务软件交付 | M1（先软件包）、X2、I3（libc/平台陷阱）、I5（环境注入声明） | 架构目标范围内的官方模块包（初始 30+，最终覆盖 80+ 清单）分批交付、多版本共存、包目录可查 | Must | 滚动 8–12 周 |
| P3 | 服务使用开发 | A3、A10、A15、A11、A16↔A3 联动、M1（启动模板/探活声明） | 服务启停/版本切换/站点 hosts/SSL；「先装软件后使用」闭环 | Must | 5–7 周 |
| P4 | 监控自愈 | A7、A12、C4、I6、X4 诊断中心 | 诊断中心 + Watchdog 自动重启 | Should | 2–3 周 |
| P5 | 热更新 | A8、A10、I7 | L0–L4 全链路（含回滚/灰度） | Should | 2–3 周 |
| P6 | AI 与 MCP | X3、A13、A9、M1-AI、SandboxBroker | MCP 18 工具 + 管控审计 + AOT/JIT 兜底；MCP 工具和扩展 Broker 经过沙箱策略 | Should | 4–5 周 |
| P7 | 打磨与 Android | X4、H5、I3 | 工具箱、Chaos 全量、Android 实验性 Spike | Could | 滚动 |

**主依赖顺序**：P0 → P1 → P2 → P3 → P4 → P5 → P6 → P7。P0 只冻结最小协议候选，不冻结完整扩展生态协议；P0 退出前须完成 UI/AOT、IPC、ModuleHost 隔离、MCP SDK、S1/S2 沙箱和三平台最小发布 Spike。P1 结束为**软件包契约（PackageIdentity/源接口）冻结点**——之后只增量演进。

---

## P0 基础框架（不含服务）

### 目标

搭建可运行框架：微内核 + 进程/配置/事件/注册骨架 + **路径配置** + 模块宿主骨架（可加载扩展、可查版本，**不执行任何服务启停**）。软件包契约接口预留（实现留 P1）。

### 功能清单

| 模块 | 交付 | 优先级 |
| :--- | :--- | :--- |
| C1–C9 | 领域契约全套；`PackageIdentity/PackageQuery/OnlineVersionItem` 模型（对齐原版 `{url,version,mVersion}`）；**不实现** IPackageSource（P1） | Must |
| A1 | ModuleHost/Helper 拉起、心跳、孤儿治理、启动清扫 | Must |
| A2 | IPC 路由、协议协商、连接鉴权钩子 | Must |
| A4 | SnapshotCenter：LayeredSnapshot + 配置 Schema + 热更管道最小实现 | Must |
| A5/A6/A14 | 事件总线、注册表（源生成）、后台任务登记 + 关停流程 | Must |
| A9 | 日志/审计/崩溃采集（错误码体系） | Must |
| **I3** | **运行时三大路径配置：`paths.logs/downloads/modules`，默认 `<运行目录>/logs|downloads|modules`；`--runpath`/`FLYENV_RUNPATH` 覆盖；路径规范化（MAX_PATH 感知）** | **Must（R3）** |
| I1 | CommandExecutor + 进程树隔离 + 进程搜索/查杀（**框架期仅框架，不接服务**） | Must |
| I8–I10 | KeyedLock/全局锁、IPC 传输、原子存储 | Must |
| X1/X7 | 协议包候选 v1、源生成器 + Analyzer 红线 | Must |
| H1/H3/H4 | 桌面宿主装配、ModuleHost 入口（四引擎骨架）、默认一扩展一进程隔离、Helper 白名单最小集 | Must |
| X4/X3 | 最小 Avalonia UI 与 MCP SDK AOT/JIT Spike（stdio/HTTP、取消、错误、鉴权） | Must（架构 v0.7 门禁） |
| S1/S2 | SandboxPolicy、平台能力报告、Windows/Linux/macOS S1；S2 完成能力探测与拒绝越权测试 | Must（架构 v0.8 门禁） |
| C2 | IPackageSource 接口定义 + Manifest `sources` 字段模型（**仅接口与模型，无实现**） | Should |
| M0 | 模块模板（**不含**下载/启停实现，仅注册与元数据） | Should |

### 边界（本阶段明确不做）

- ❌ **服务启停**（A3 生命周期、A10 执行路由、任何 StartAsync 调用）——P3
- ❌ **下载/解压/登记实现**（A16 业务、I11 下载、I4 校验）——P1
- ❌ 站点/hosts（A15）、监控业务（A7/A12）、热更新（A8）
- ✅ 例外：MCP 仅做 SDK/传输/AOT Spike，不交付 18 个工具
- ❌ 任何官方模块业务逻辑（M1 批量）——P2
- ✅ 例外：进程管理 I1 提供「查询/查杀」基础能力（供框架调试与诊断），**不**用于服务生命周期

### 验收清单

1. 三平台（win-x64/linux-x64/osx-arm64）最小桌面包完成发布/启动/升级/崩溃恢复 Spike；AOT 结果按架构 v0.7 基线记录，未验证前不视为全量产品承诺。
2. **路径配置（R3）**：默认在运行目录生成 `logs/downloads/modules`；修改 `paths.*` 配置后热更生效（新会话使用新路径）；`--runpath` 覆盖生效。
3. Analyzer 红线生效（.Result/裸线程/Assembly.Load 提交即 CI 失败）。
4. ModuleHost 骨架：可拉起/心跳/回收；声明式扩展可加载注册（**不执行任何服务操作**）。
5. 手工 kill ModuleHost → 仅扩展实例按策略重建；启动清扫回收残留（Chaos 用例）；验证一扩展一进程不会扩大故障半径。
6. 关停流程无孤儿（CancelAll→AwaitAll→draining→核对）。
7. 错误码体系：领域/基础设施错误按 C5 分层呈现。
8. `PackageIdentity` 模型序列化往返正确（X7 JSON 上下文）。
9. 配置损坏自愈：写坏 config.json → 启动回退 .bak/默认值不阻塞。
10. Helper 白名单最小集：越权命令被拒、令牌过期被拒。
11. 沙箱测试：扩展读取核心配置/凭据、访问未授权网络、创建未授权子进程、调用 Helper、资源超限均被拒绝或终止；平台缺少 S2 能力时必须 fail-closed。

### 完成定义（DoD）

协议最小候选和 S1/S2 沙箱 Spike 通过，**路径配置（R3）全链路可用**；CI 门禁全套跑通；P0 里程碑演示（三平台最小包 + 路径 + 扩展骨架 + 沙箱拒绝越权）通过；仅满足以上条件后，才冻结扩展协议 v1。

---

## P1 下载程序（软件包管理）

### 目标

**软件包下载程序**全通：内置源（复用原版接口）+ 自定义源/URL 模板（含标识）+ 下载/校验/解压/登记 + 包管理界面。

### 功能清单

| 模块 | 交付 | 优先级 |
| :--- | :--- | :--- |
| C2 | `IPackageSource` 实现注册 + `PackageSourceKind`（Api/UrlTemplate/ManifestFile/LocalDir） | Must |
| **内置源** | **`OneEnvSource`：POST `https://api.one-env.com/api/version/fetch`，体 `{app, os, arch}`，解析 `data: [{url, version, mVersion}]`（复刻原版 `_fetchOnlineVersion`）；带代理/超时/降级返回空** | **Must（R1）** |
| **自定义源** | 配置声明 `sources.<module>.{kind,template,versions,...}`；`{app}{os}{arch}{libc}{version}` **模板标识**替换；扩展 `IPackageSource` 贡献 | **Must（R1）** |
| C9 | `PackageSpec`（identity/url/zipPath/extractDir/bin/state）全字段落地 | Must |
| A16 | 版本列表合并去重 → 下载（断点续传/镜像 failover）→ SHA256 校验 → 解压 → 登记 PackageIndex | Must（R1） |
| I11 | HTTP 下载传输（TLS 1.3/代理/限速）、安全解压（防 zip-slip） | Must |
| I4 | DownloadVerifier（SHA256 + 签名清单） | Must |
| I3 | `DownloadsDir()/ModulesDir()/LogsDir()` 接入 A16/A9 | Must |
| X4 | 软件包管理页：版本列表（来源标识）、下载进度、已下载/已安装状态、自定义源配置 UI | Must |
| X6 | CLI：`flyenv pkg list / fetch / install / remove / source` | Should |
| X2 | SDK 暴露 `IPackageSource` 模板 | Could |

### 边界

- ❌ 服务启停（P3）——包管理页的「安装」仅到「包已就绪」为止
- ❌ 官方模块批量（M1 实现）——P2
- ❌ 站点/环境切换（P3）

### 验收清单

1. **内置源（R1）**：对 MySQL/PHP/Node 等 5 个 app 调用 OneEnvSource 返回正确版本列表（url/version/mVersion 与接口一致）。
2. **自定义源（R1）**：配置 `UrlTemplate` 后列表与下载使用自定义地址；`{os}/{arch}/{version}` 等标识替换正确（断言 URL）。
3. **标识（R1）**：同一 app 不同 os/arch 请求体区分正确（win-x86/linux-x86/linux-arm/mac-x86/mac-arm）。
4. 下载中断 → 断点续传；断网 → 镜像 failover；SHA256 不符 → 拒绝并清理。
5. 解压 zip-slip：恶意条目被拦截（契约测试）。
6. 路径（R3）：包下载到 `paths.downloads`、解压到 `paths.modules/<app>/<version>/`；改配置后新包走新路径。
7. 包管理页：列表/进度/状态实时刷新；自定义源配置后立即生效。
8. CLI 包命令全通（list/fetch/install/remove/source）。
9. **软件包契约冻结点**：PackageIdentity/源接口 API 冻结（P1 后只增量）。

### DoD

R1（内置+自定义+标识）与 R3 在下载场景全验收；软件包契约冻结；包管理页可日常使用。

---

## P2 现有服务软件交付

### 目标

基于 P1 下载程序，把**现有服务软件**（官方 30+ 模块的软件包）全部交付到 `paths.modules`：下载安装齐备、多版本共存、包目录可查。**此阶段只交付软件，不做服务使用**。

### 功能清单

| 模块 | 交付 | 优先级 |
| :--- | :--- | :--- |
| M1 | 官方软件包定义批量：每模块 PlatformProfile（包源 urlTemplate/libc 变体/binLayout）+ `IInstallableModule` 安装契约（委托 A16） | Must |
| X2 | 扩展仓库（索引 JSON + 签名包 + 镜像）上线（供扩展/自定义软件源） | Should |
| I3 | glibc/musl 探测 + libcVariants 匹配；macOS quarantine 处理；Defender 首扫提示 | Must |
| I5 | 软件包环境注入声明（`IEnvironmentContribution` 数据登记，**生效留 P3**） | Should |
| C9 | PackageSpec.Bin 定位规则（PlatformProfile `binLayout`） | Must |
| A11 | 包目录对账（Reconciler 扩展：`paths.modules` 扫描 → 修正 PackageIndex） | Should |

### 边界

- ❌ **服务启停/版本切换/环境注入生效**（P3）——此阶段「启用版本」仅是包登记
- ❌ 站点、hosts、SSL（P3）
- ❌ 监控探活（P4）

### 验收清单

1. 初始批次 30+ 官方软件包三平台下载安装完成，`PackageIndex` 可查；最终必须覆盖架构目标的 80+ 模块清单，未覆盖模块不得宣称“全部功能完成”。
2. 多版本共存：同 app 3 个版本并存，目录结构 `modules/<app>/<version>/` 规范。
3. glibc/musl：Alpine 容器选择 musl 变体或明确报错（R2 软件先行的平台保障）。
4. macOS 软件包解压后 quarantine 属性已清除。
5. 包目录对账：手动删除/新增包目录 → 启动对账修正 PackageIndex。
6. 扩展仓库：索引/签名/镜像校验通过。
7. 每模块契约测试全绿（安装流程契约：源→下载→校验→解压→bin 定位）。

### DoD

初始批次软件包就绪于 `paths.modules`；「软件先行」达成。架构目标的 80+ 模块覆盖率作为滚动指标单独跟踪，不能用初始 30+ 批次替代全部功能完成。

---

## P3 服务使用开发

### 目标

基于已交付的软件包做**服务使用**开发：服务生命周期（启停/重启/版本切换）、站点与 hosts/SSL、环境注入生效、服务模板。完成「安装 → 配置 → 运行 → 站点 → 反代 → 调试」闭环。

### 功能清单

| 模块 | 交付 | 优先级 |
| :--- | :--- | :--- |
| A3 | 服务启停/重启/版本切换单飞仲裁（UI/MCP/托盘/定时/Watchdog 五来源入口） | Must |
| A10 | 执行路由：ModuleHost 执行 `StartCoreAsync/StopCoreAsync` | Must |
| M1 | 各模块 `StartCoreAsync`（启动命令模板+PlatformProfile）、`GetConfigFiles/GetLogFiles`、`IHealthProbe` 声明 | Must |
| A15 | 站点 CRUD、hosts 幂等写+备份、Web 服务器 reload | Must |
| I5 | 环境注入生效：模块 PATH 段/私有变量汇入 `EnvSnapshot` L3 层 | Must |
| A4 | 服务版本切换（快照 CAS + shim 指向原子替换 + 广播） | Must |
| A11 | 服务运行态登记 + 启动对账（PID/端口） | Must |
| A16↔A3 | 包 → 服务联动：`PackageSpec` 就绪即允许启用服务 | Must |
| X4 | 服务管理页（启停按钮/状态/日志/配置入口） | Must |

### 边界

- ❌ 监控/自愈（P4）——探活声明就位但 Watchdog 未激活
- ❌ 热更新（P5）、MCP（P6）
- ❌ 新软件包能力：本阶段只使用 P2 已交付软件（新包需回 P1/P2 流程）

### 验收清单

1. 服务启停：Nginx/MySQL/PHP-FPM 三平台启停成功、状态广播一致、PID/端口登记正确。
2. 版本切换（R2 服务使用核心）：PHP 8.2↔8.3 切换 ≤200ms，在跑服务不受影响；`php -v`（应用内与 shim）返回正确版本。
3. 并发仲裁：同服务五来源并发启停被 A3 单飞（无双重启动）。
4. 环境注入生效：服务子进程拿到模块 PATH 段/私有变量（断言子进程环境）。
5. 站点：`demo.test` 创建→hosts 写入（备份）→ 可访问 → 修改 → 删除还原。
6. 停止整树无残留（mysqld_safe→mysqld 场景，Job/进程组验证）。
7. 启动对账：重启应用后托管服务状态恢复正确。
8. 服务日志/配置入口可用（LogsDir 路径，R3）。
9. 包→服务联动：仅「已安装」包可启用服务；包缺失时报明确错误码。

### DoD

「安装→配置→运行→站点→反代」闭环可日常使用；服务契约（StartCoreAsync/探活声明）冻结。

---

## P4 监控自愈

> 监控模型/采集器可以在 P0 建立最小接口，但业务监控与 Watchdog 在 P4 激活。内容包括 A7、A12、I6、X4 诊断中心；kill 服务自动重启 ≤3 次退避、数据库类僵死仅告警、端口被抢联动 PortKill、内存超限 draining。优先级 **Should**。

### 验收清单（摘要）
探活开销 <1% CPU；kill MySQL 自动重启+退避+failed 上限；僵死模拟按策略处置；Watchdog 与手动操作竞态由 A3 仲裁；诊断中心渲染健康矩阵/内存曲线/告警流/审计查询；降级链演练（L3→L2→L1）。

---

## P5 热更新

> 内容同 v1.0 P4（L0–L4 分级、draining 滚动、灰度、回滚）。**P5 起复用 P1 的包管理基础设施**：L2/L3 扩展/官方包更新走 A16 下载 + 校验 → A8 编排滚动。优先级 **Should**。

### 验收清单（摘要）
L0 配置秒级热更；L1 资产原子替换；L2/L3 滚动无中断、失败自动回滚；灰度 10% 分桶；L4 核心无损重启（托管服务零中断）；更新中断恢复一致性。

---

## P6 AI 与 MCP

> 内容包括 X3 MCP 18 工具、A13 管控面、MCP 客户端授权/吊销/速率/审计、扩展工具贡献。P0 的 SDK Spike 若失败，P6 必须采用独立 JIT 进程。优先级 **Should**。

### 验收清单（摘要）
18 工具对 Claude Code/Codex 实测可用；写工具默认关闭显式授权；客户端吊销即时生效；凭据裁剪；MCP 与 UI 启停状态一致（同一 A3）；MCP Server AOT 或独立 JIT 兜底。

---

## P7 打磨与 Android

> 内容包括 Docker 无头 H2/X5、工具箱 40+、Chaos 全量、性能预算回归、差分更新、Android 宿主 H5。Android 仅作为实验性 Spike，不阻塞桌面/Docker 发布。优先级 **Could**。

### 验收清单（摘要）
镜像 <80MB 且过冗余审计；WASM 前端可操作；性能预算全达标；Chaos 全矩阵；差分更新；Android 实验性宿主。

---

## 附 A：跨阶段横切基线（P0 立规，全程维护）

| 横切 | 基线 |
| :--- | :--- |
| 错误码 | 全局唯一注册（X7 校验），i18n 映射同步 |
| 审计 | 特权/MCP 写/Watchdog/扩展装卸/配置热更/凭据访问六类事件 |
| 日志 | 结构化 + 脱敏；路径走 `paths.logs`（R3） |
| 契约测试 | Helper 白名单 / 扩展协议 / 模块接口 / 环境零污染 / PlatformProfile / **软件包流程（源→下载→校验→解压→bin 定位）** 六类 |
| 性能基准 | §架构4.4 预算 CI 采集，只升不降 |

## 附 B：R1–R4 需求追踪

| 需求 | 阶段 | 验收条目 |
| :--- | :--- | :--- |
| R1 下载源（内置+自定义+标识） | P1 | 验收 1–3 |
| R2 开发顺序 | P0–P3 | 各阶段边界（P0 无服务 / P1 下载 / P2 软件交付 / P3 服务使用） |
| R3 路径配置（默认运行目录） | P0（框架）| P0 验收 2；P1 验收 6 |
| R4 优先级标定 | 本文档 §〇 | MoSCoW 总览表 |

---

## 附 C：架构 v0.7 能力覆盖审计

| 架构能力 | 对应阶段 | 覆盖结论 | 必须补充的验收 |
| :--- | :--- | :--- | :--- |
| 微内核、快照、事件、IPC、进程/孤儿治理 | P0 | 有覆盖 | 三平台最小包、崩溃恢复、背压和孤儿 Chaos |
| 动态扩展与依赖解析 | P0 骨架、P6 生态 | 部分覆盖 | 默认一扩展一进程；签名、依赖、撤销、draining |
| Native AOT 核心面 | P0 Spike、全阶段门禁 | 待验证 | UI、MessagePack、SQLite、Avalonia、MCP 依赖逐项发布验证 |
| 软件包与 80+ 官方模块 | P1/P2 | 分批覆盖 | 30+ 只是初始批次；最终需 80+ 模块覆盖率清单 |
| 服务启停、版本切换、环境快照 | P3 | 有覆盖 | Shim 原子切换、应用内/外部终端、系统环境零污染 |
| 站点、hosts、SSL、反向代理 | P3 | 有覆盖 | Helper 授权、备份回滚、跨平台差异 |
| 监控、探活、Watchdog、自愈 | P4 | 有覆盖 | 三层探活、误判、退避、数据库默认仅告警、资源预算 |
| L0–L4 热更新、灰度、回滚 | P5 | 有覆盖 | 更新中断恢复、托管服务无损、扩展签名和回滚点 |
| MCP 18 工具与管控面 | P0 Spike、P6 | 部分覆盖 | SDK AOT/JIT 结果、鉴权/吊销/限速/审计、写工具默认关闭 |
| Docker Server/WASM | P7 | 后置覆盖 | 多架构镜像、包体/冗余审计、无托盘/hosts 能力过滤 |
| Android | P7 | 实验性预留 | UI、存储、权限、Native/Mono AOT Spike；不作为桌面完成条件 |
| i18n 25+、工具箱 40+、CLI | P1/P3/P7 | 分散覆盖 | 独立交付清单、语言包热更、CLI 与 UI 状态一致 |

### 审计结论

两份开发文档的总体顺序“基础框架 → 软件包 → 软件交付 → 服务使用”是合理的，能够支撑架构方案落地；但原版本不能直接证明可实现全部架构功能，原因是 P0 过早冻结协议、P2 的 30+ 模块范围小于架构目标、MCP/AOT/Android 未设置验证门禁，且部分高级功能只写了阶段标题没有完整 DoD。

本 v2.1 修订后，结论为：**可以进入 P0 实施，但只能在 P0 退出条件通过后确认架构可行；不能在 P3 完成时宣称架构全部实现。** 完整实现仍取决于 P2 的 80+ 模块覆盖、P4/P5/P6/P7 的专项验收，以及架构 v0.7 的性能和安全约束全部通过。

---

## 附 D：逐阶段执行剧本

以下每个阶段都按“准备 → 开发 → 验证 → 演示 → 退出”执行。阶段负责人必须保存命令输出、测试报告、包清单和已知问题；没有退出证据，阶段状态只能是“进行中”。

### D.1 P0 基础框架：先把骨架跑起来

**准备**

1. 创建解决方案、项目和测试项目，按开发文档 §9.2 建目录。
2. 配置 `Directory.Build.props`：Nullable、TreatWarningsAsErrors、AOT analyzer、Central Package Management。
3. 配置 CI：Debug build、Release build、单元测试、格式检查。
4. 创建最小桌面窗口、最小 ModuleHost、最小 Helper；先不接任何真实服务。

**开发顺序**

1. C5 错误模型 → C6 并发契约 → C7 事件 → C3 快照 → C1/C2 模块扩展契约 → C8/C9 值对象。
2. I10 原子存储 → I8 锁 → I9 IPC → I1 进程树 → I3 路径/平台 → I4 最小鉴权。
3. A14 后台任务 → A5 事件总线 → A4 快照中心 → A2 IPC 路由 → A1 进程编排。
4. H3 ModuleHost → H4 Helper → H1 Desktop → X4 最小 UI → X7 生成器。
5. 最后做 MCP SDK Spike：记录 SDK 版本、目标框架、AOT 发布结果、内存、启动时间、stdio/HTTP 和取消行为。

**P0 退出门禁**

- 三平台最小程序能启动、退出、升级和从崩溃中恢复。
- kill 一个 ModuleHost 只影响该扩展；孤儿进程、临时文件和 IPC 连接均被清理。
- 配置损坏可回退；快照 CAS、事件版本去重和取消测试通过。
- Helper 越权、过期令牌、错误参数均拒绝并审计。
- AOT Spike 未通过的组件必须记录为 JIT 隔离项，不能带着“全量 AOT”进入 P1。
- S1 沙箱：每个扩展独立工作目录、Job/cgroup 资源限制、IPC ACL 和整树回收通过。
- S2 Spike：Windows/Linux/macOS 能力报告完成；读取核心配置、凭据、其他扩展目录、未授权网络、Helper 和未授权子进程的测试均拒绝；缺少强制能力时返回 `Unavailable` 并 fail-closed。

### D.2 P1 软件包：先完成一个完整闭环

先只选 Nginx、PHP、MySQL 三个代表包，完成源→下载→校验→解压→登记→删除→恢复，再扩展其他包。

每个包必须验证：

1. `PackageIdentity` 对 app/os/arch/libc/version 唯一。
2. OneEnv API、UrlTemplate、ManifestFile、LocalDir 四类源的行为一致。
3. 网络超时、代理、断点、镜像切换、空列表、重复下载均有结果定义。
4. SHA256/签名缺失或不匹配时不得进入 modules 目录。
5. 解压每个条目经过 PathGuard；失败时删除临时目录，不删除其他已安装版本。
6. 安装过程可恢复：重启后从状态机继续或安全回滚。
7. 扩展发起下载时必须经过 `SandboxPolicy`/`PackageBroker`；扩展不能自行选择核心安装目录、访问其他扩展目录或绕过签名校验。

**P1 退出门禁**：三个代表包全流程测试通过；五种 OS/arch 组合请求体正确；包管理 UI、CLI 和 Application 状态一致；源契约冻结并生成版本兼容报告。

### D.3 P2 软件交付：按批次扩展，不复制代码

采用批次而不是一次实现全部模块：

| 批次 | 代表模块 | 目的 |
| :--- | :--- | :--- |
| B1 | Nginx、PHP、MySQL、Redis | 验证常见服务/运行时 |
| B2 | PostgreSQL、MariaDB、MongoDB、RabbitMQ | 验证数据库/队列 |
| B3 | Node、Python、Java、Go、.NET | 验证环境贡献和多版本 |
| B4 | Apache、Caddy、Tomcat、MinIO、Elasticsearch | 验证配置模板和复杂目录 |
| B5 | Neo4j、Qdrant、ClickHouse、Consul 等 | 验证长尾/平台差异 |
| B6 | 其余官方模块至 80+ 清单 | 完成架构目标覆盖 |

每批次完成后运行：包源契约、bin 定位、版本共存、平台矩阵、签名校验和目录对账。禁止复制模块代码解决平台差异；差异进入 PlatformProfile 或 Infrastructure 适配器。

### D.4 P3 服务使用：一个服务先跑通再批量

先完成 Nginx，再完成 MySQL，再完成 PHP-FPM，最后批量扩展。

单服务完整路径：安装包 → 生成配置 → 解析环境快照 → 申请端口/权限 → 拉起进程树 → 登记 PID/端口 → 日志 tail → 手动停止 → 对账恢复。

每个服务必须分别测试：重复启动、启动超时、端口被占用、子进程脱离、停止超时、应用重启、版本切换和配置损坏。P3 只建立探活声明，不启用自动 Watchdog；Watchdog 统一在 P4 验收。

### D.5 P4 监控自愈：先只读，再自动操作

1. 第一步只采集进程、端口、协议和日志指标，不自动重启。
2. 第二步打开告警和诊断中心，确认误报率、CPU/内存预算和背压。
3. 第三步仅对 Nginx/Redis 打开自动重启；数据库默认仅告警。
4. 第四步注入 kill、hang、端口抢占、日志洪流和内存超限，验证退避、熔断、上限和审计。

### D.6 P5 热更新：更新宿主，不直接碰服务数据

按 L0→L1→L2/L3→L4 顺序实施。每一级都必须有下载校验、临时目录、current 指针、回滚点、更新中断恢复和审计记录。升级 ModuleHost 时先拉新实例并握手成功，再让旧实例 draining；服务数据目录不得被更新器覆盖。

### D.7 P6 MCP：权限默认关闭

先实现只读 `list/get/health/metrics`，再实现启停等写操作。每个工具必须登记：参数 Schema、读写等级、所需权限、超时、速率限制、审计事件和错误码。没有客户端授权或策略允许时，写工具必须返回明确拒绝，不得执行。MCP 扩展工具只能调用 `SandboxBroker`，不得获得原始 Helper、CredentialVault 或 Host IPC。

### D.8 P7 发布与 Android：不阻塞主线

Docker 先完成 Server Host、模块进程、健康检查、数据卷和多架构镜像；WASM 只复用已稳定的 Application API。Android 先做 UI、存储、权限、包体和环境通道 Spike；Native/Mono AOT 未验证前，不得承诺 Android 正式支持。

## 附 E：阶段状态模板

```text
阶段：P?
负责人：
开始/计划结束：
代码提交范围：
已完成模块：
未完成模块：
测试命令与报告：
性能结果（p50/p95/p99）：
安全/权限结果：
故障注入结果：
已知风险与降级：
退出门禁：通过 / 不通过
证据链接：
```

---

*阶段拆分 v2.1 完毕；每阶段验收清单即 DoD 附录，P0 退出条件通过后再冻结扩展协议并进入批量实现。*
