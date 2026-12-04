# FlyEnv 项目架构分析报告

> 分析对象：`demo/FlyEnv`（FlyEnv v4.18.0）
> 生成时间：2026-08-13
> 仓库：https://github.com/xpf0000/FlyEnv

---

## 一、项目概览

FlyEnv 是一款 **All-In-One 全栈本地开发环境管理工具**，基于 Electron + Vue 3 构建，支持 Windows / macOS / Linux 三平台。它的核心理念是 **「无 Docker 的原生进程管理」**——直接在操作系统上安装并运行 PHP、Node.js、Python、Java、.NET、各类 Web 服务器、数据库、队列、AI 编码工具等，而非在容器内运行。

### 核心定位

| 维度 | 说明 |
| :--- | :--- |
| **产品形态** | 跨平台桌面应用（Electron） |
| **核心能力** | 运行时/服务安装、版本切换、服务启停、本地站点、反向代理、SSL、定时任务、AI 编码 CLI 管理、MCP Server |
| **技术栈** | Electron 39 + Vue 3 + TypeScript + Vite + esbuild + Pinia + Element Plus |
| **差异化** | 内置 FlyEnv MCP Server，把本地环境暴露给 AI 编码客户端；版本按项目自动切换 |
| **许可证** | MIT（README 标注 BSD 3-Clause） |
| **作者** | Pengfei Xu |

### 支持的模块总览（按需安装，全部支持多版本共存）

- **AI 编码 & MCP**：FlyEnv MCP Server、Claude Code、Codex、OpenCode、Kimi、Antigravity CLI、GitHub Copilot CLI
- **AI 集成 & 自动化**：Hermes Agent、OpenClaw、n8n、Ollama、CLIProxyAPI
- **容器**：Podman
- **网络隧道**：Cloudflared、Cloudflare Tunnel
- **Web 服务器**：FrankenPHP、Apache、Nginx、Caddy、Tomcat
- **数据库**：MySQL、MariaDB、PostgreSQL、MongoDB、Qdrant、ClickHouse、Neo4j
- **邮件服务器**：Mailpit
- **编程语言 & 运行时**：.NET、Flutter、PHP（Composer/PHP-CLI/PHP-FPM/RoadRunner/Swoole CLI）、Go、Node.js、Python、Java（Maven/Gradle/SDKMAN）、Erlang、Ruby、Rust（Rustup）、Bun、Deno、Zig、Perl
- **缓存 & 消息队列**：Redis、Memcached、RabbitMQ
- **服务治理**：Consul、Etcd、R-Nacos、Temporal、Temporal CLI
- **搜索引擎**：Elasticsearch、Meilisearch、Typesense、ZincSearch
- **对象存储**：RustFS、Minio
- **自动化 & 调度**：Cron Jobs
- **工具集**：Git、MkCert、DNS Server、FTP Server、静态 HTTP Server、Numa
- **自定义模块**：用户可自建服务模块或常用命令模块

---

## 二、技术栈

### 核心技术

| 层 | 技术 | 版本 |
| :--- | :--- | :--- |
| 桌面框架 | Electron | 39.8.x |
| 前端框架 | Vue 3（Composition API） | 3.5.x |
| 语言 | TypeScript | 5.8.x |
| 构建工具 | Vite + esbuild | 6.4 / 0.28 |
| 状态管理 | Pinia | 3.x |
| UI 组件库 | Element Plus | 2.11.x |
| 样式 | Tailwind CSS + SCSS | 3.4.x |
| 国际化 | Vue I18n | 11.x |
| 代码编辑器 | Monaco Editor | 0.55.x |
| 终端 | node-pty + xterm.js | 1.2 / 5.5 |
| MCP 协议 | @modelcontextprotocol/sdk | 1.29.0 |
| HTTP 客户端 | Axios / undici | - |
| 进程管理 | child_process、node-pty | - |
| 文件操作 | fs-extra、7zip-min、compressing、tar | - |
| 打包 | electron-builder | 26.x |

### 关键依赖说明

- **node-pty**：终端 PTY 模拟，支撑内置终端。
- **@modelcontextprotocol/sdk**：实现内置 FlyEnv MCP Server，桥接 AI 客户端。
- **electron-store**：配置持久化。
- **electron-updater**：自动更新。
- **sharp**：图像处理。
- **ftp-srv / dns2**：内置 FTP 服务器 / DNS 服务器。
- **mysql2**：数据库连接探活。
- **shiki / markdown-it**：Markdown 渲染与语法高亮（文档/工具箱）。

---

## 三、整体架构

FlyEnv 遵循 **Electron 多进程架构**，并扩展出一个独立的 **Fork 异步进程**用于执行所有重量级命令，避免阻塞主线程。整体分为 **6 大部分**：

```
┌─────────────────────────────────────────────────────────────┐
│                        FlyEnv 桌面应用                        │
│                                                              │
│  ┌──────────────┐   IPC    ┌──────────────┐  parentPort     │
│  │  Main 进程    │◄────────►│  Renderer 进程 │◄──────────────►│
│  │ (src/main)   │          │ (src/render)  │                │
│  │              │          │  Vue 3 UI     │                │
│  │ • 窗口/托盘/菜单│          │ • 92 个组件模块 │                │
│  │ • IPC 调度     │          │ • Pinia Store │                │
│  │ • MCP Server  │          │ • 路由/工具箱   │                │
│  │ • 配置管理     │          └──────────────┘                │
│  │ • Fork 管理    │                                           │
│  └──────┬───────┘                                           │
│         │ fork(child_process)                                │
│         ▼                                                    │
│  ┌──────────────┐    ┌──────────────────────────────┐        │
│  │  Fork 进程    │    │  Go Helper (src/helper-go)    │        │
│  │ (src/fork)   │    │  特权操作二进制（Windows admin）│        │
│  │ • 86 个服务模块│    └──────────────────────────────┘        │
│  │ • 命令分发     │                                           │
│  └──────────────┘                                           │
│                                                              │
│  ┌──────────────────────────────────────────────────────┐    │
│  │  Shared (src/shared)  —— 三进程共享的工具与类型        │    │
│  │  ForkPromise / Process / Sudo / EnvSync / MCP 类型 ...│    │
│  └──────────────────────────────────────────────────────┘    │
│                                                              │
│  ┌──────────────────────────────────────────────────────┐    │
│  │  Lang (src/lang)  —— 25+ 语言的 i18n 资源与运行时      │    │
│  └──────────────────────────────────────────────────────┘    │
└─────────────────────────────────────────────────────────────┘
```

### 进程职责划分

| 进程 | 目录 | 职责 |
| :--- | :--- | :--- |
| **Main（主进程）** | `src/main` | 命令中继站；窗口/托盘/菜单管理；IPC 调度；MCP Server；配置持久化；Fork 进程管理 |
| **Fork（异步进程）** | `src/fork` | 执行所有重量级命令（启停服务、下载安装、版本枚举、进程查杀）；86 个服务模块 |
| **Renderer（渲染进程）** | `src/render` | Vue 3 UI；92 个组件模块；Pinia 状态；路由；工具箱 |
| **Go Helper** | `src/helper-go` | Go 编写的特权二进制，处理需要 root/admin 的平台操作 |
| **Shared** | `src/shared` | 三进程共享的工具函数、类型定义、协议 |
| **Lang** | `src/lang` | 国际化资源与运行时（25+ 语言） |

---

## 四、Main 进程（`src/main`）

主进程是应用的中枢，负责调度而非执行重量级逻辑。入口 `src/main/index.ts` → `Launcher.ts` → `Application.ts`。

### 4.1 启动流程

```
index.ts
  ├─ 设置 userData 路径（便携版/旧版 PhpWebStudy 兼容）
  ├─ global.__static = 资源路径
  └─ new Launcher()
        ├─ makeSingleInstance()  ← 单实例锁，二开实例聚焦窗口
        └─ init()
              ├─ ExceptionHandler 异常处理
              ├─ 命令行开关（disable-gpu-sandbox / high-dpi-support）
              └─ handleAppEvents()
                    ├─ handleDiagnosticEvents()  ← child-process-gone 诊断
                    ├─ handelAppReady()          ← app ready → new Application().init()
                    └─ handleAppWillQuit()       ← before-quit → application.stop()
```

### 4.2 Application 主控制器（`Application.ts`）

`Application` 类是主进程的核心，聚合了所有管理器：

| 管理器 | 文件 | 职责 |
| :--- | :--- | :--- |
| `WindowManager` | `ui/WindowManager.ts` | BrowserWindow 创建与管理（主窗口/托盘窗口/截屏窗口） |
| `TrayManager` | `ui/TrayManager.ts` | 系统托盘（modern/classic 两种风格） |
| `MenuManager` | `ui/MenuManager.ts` | 应用菜单 |
| `ConfigManager` | `core/ConfigManager.ts` | 配置持久化（electron-store） |
| `ForkManager` | `core/ForkManager.ts` | Fork 进程管理（创建、通信、空闲生命周期） |
| `IPCHandler` | `core/IPCHandler.ts` | IPC 命令注册与分发（30KB，最大的单文件） |
| `ServerManager` | `core/ServerManager.ts` | 全局 Server 状态、代理设置 |
| `LanguageRepository` / `LanguageCoordinator` | `core/Language*.ts` | i18n 资源加载与运行时切换 |
| `MCPConfigManager` / `MCPBridgeManager` / `MCPRuntime` | `core/MCP*.ts` | MCP Server 配置、桥接、懒加载运行时 |
| `ServiceProcessManager` | `core/ServiceProcess.ts` | 服务运行态管理（PID/端口） |
| `ServiceVersionManager` | `core/ServiceVersionManager.ts` | 服务版本管理与 MCP 通知中转 |
| `ScreenManager` | `core/ScreenManager.ts` | 屏幕管理（截屏窗口定位） |
| `AppHelper` | `core/AppHelper.ts` | FlyEnv Helper（特权辅助程序）状态管理 |
| `AppNodeFnManager` | `core/AppNodeFn.ts` | Node 侧功能集合（主题监听、shell 等） |

### 4.3 关键子系统

#### IPC 调度（`core/IPCHandler.ts`）
- 基于 Electron `ipcMain`，封装命令式 IPC（`handleCommand`）。
- 依赖注入式构造，接收所有管理器引用，支持运行时 `updateDependencies` 更新。
- 处理：应用生命周期、窗口操作、托盘命令、Fork 通信、MCP 通知转发、Helper 状态、语言切换、字体权限等。

#### Fork 管理（`core/ForkManager.ts` + `ForkItem.ts` + `ForkIdleLifecycle.ts` + `ForkWorkerPolicy.ts`）
- 通过 `utilityProcess` / `child_process.fork` 创建 Fork 进程执行 `fork.mjs`。
- **空闲生命周期管理**：Fork 进程可空闲回收，按策略（`ForkWorkerPolicy`）决定保留或销毁，控制内存占用。
- 通过 `parentPort` 双向通信，转发结果给 Renderer。

#### 懒加载运行时（`core/lazy/OptionalRuntimes.ts`）
按需加载的运行时，避免启动时全量加载：
- `capturerRuntime` — 截屏
- `httpServerRuntime` — 内置静态 HTTP 服务器
- `nodePtyRuntime` — 终端 PTY
- `oauthRuntime` — OAuth 流程
- `siteSuckerRuntime` — 站点抓取
- `mcpAuditRuntime` — MCP 审计
- `MCPServer` — MCP Server（首次手动/自动启动时才 import 实现）

#### MCP Server（`core/MCPServer.ts` + `MCPTools.ts` + `MCPContextResolver.ts` + `mcpToolMetadata.ts`）
FlyEnv 4.16+ 的核心差异化能力：内置 MCP Server，把本地环境暴露给 AI 编码客户端。

**暴露的 MCP 工具（18 个）：**

| 工具 | 作用 |
| :--- | :--- |
| `listServices` | 列出所有模块及已安装版本与运行态 |
| `serviceStatus` | 查询单个模块的已安装版本与运行态（只读） |
| `listSites` | 列出本地开发站点（域名、根路径、类型、PHP 版本、SSL） |
| `getDatabaseConnectionInfo` | 返回数据库/缓存连接信息（host/port/socket/凭据/配置/日志路径） |
| `resolveSiteRuntime` | 解析站点的运行时事实（根路径、运行时、Web 服务器、PHP 选择） |
| `getServiceExecInfo` | 返回模块版本的可执行文件与运行时事实 |
| `resolveSiteUrls` | 返回站点规范 URL 集（别名、SSL 入口、反向代理） |
| `getManagedFileMap` | 返回站点/模块的受管文件路径（env/config/log/cert/runtime/data） |
| `listLogFiles` | 列出模块已知日志文件（仅路径） |
| `listConfigFiles` | 列出模块已知配置文件（仅路径） |
| `listOnlineVersions` | 列出可安装模块的可下载版本 |
| `startService` | 启动已安装的长运行服务（不下载安装） |
| `stopService` | 停止运行中的长运行服务 |
| `restartService` | 重启长运行服务 |
| `createSite` | 创建本地开发站点 |
| `updateSite` | 更新现有站点字段 |
| `deleteSite` | 删除站点 |
| `installService` | 下载并安装指定版本（不自动启动） |

**模块元数据分类（`mcpToolMetadata.ts`）：**
- `MCP_LIFECYCLE_FLAGS` — 支持启停生命周期管理的服务（nginx、mysql、php、redis 等 33 个）
- `MCP_QUERYABLE_FLAGS` — 可只读查询的版本管理模块（含运行时/工具链）
- `MCP_DATABASE_FLAGS` — 数据库/缓存模块（mysql、mariadb、postgresql、clickhouse、redis、mongodb、memcached）
- `MCP_INSTALLABLE_FLAGS` — 可安装模块

### 4.4 UI 层（`src/main/ui`）

| 文件 | 职责 |
| :--- | :--- |
| `WindowManager.ts` | 多窗口管理（index/tray/capturer），窗口状态持久化 |
| `TrayManager.ts` | 系统托盘（modern 窗口式 / classic 原生菜单式） |
| `MenuManager.ts` | 应用菜单构建与状态更新 |
| `PageOptions.ts` | 窗口页面选项 |
| `SiteSucker/` | 站点抓取窗口管理 |

### 4.5 工具函数（`src/main/utils`）

- `AppResourcePath.ts` / `AppRuntimePath.ts` — 资源与运行时路径解析
- `ServerPath.ts` / `RunPath.ts` — 服务目录与运行路径
- `CheckBrew.ts` — Homebrew/MacPorts 检测
- `NginxConf.ts` — Nginx 配置工具
- `menu.ts` — 菜单构建辅助

---

## 五、Fork 进程（`src/fork`）

Fork 进程是**所有重量级命令的执行者**，独立于主线程运行，避免 UI 卡顿。

### 5.1 入口与通信（`index.ts`）

```
parentPort (Electron utilityProcess)
  ├─ 兼容层：把 parentPort.postMessage 包装成 process.send
  ├─ 消息分发：
  │   ├─ EnvSyncClient      ← 环境同步缓存
  │   ├─ StopProcessListClient ← 停止进程列表缓存
  │   ├─ BinVersionCacheClient ← 二进制版本缓存
  │   ├─ ForkLanguageService   ← 语言切换
  │   └─ process.emit('message') → BaseManager.exec()
  └─ init 消息（携带 Server 全局状态）→ BaseManager.init()
```

### 5.2 命令分发器（`BaseManager.ts`）

`BaseManager` 是 Fork 进程的命令调度核心：
- 接收命令数组 `[ipcCommandKey, module, fn, ...args]`。
- **按需懒加载**：每个模块首次被调用时才 `import()`，加载后缓存到实例属性。
- **平台分流**：PHP、Node、Tool 模块按 `isWindows()` 加载 `.win` 变体。
- 执行结果通过 `ForkPromise` 回传（成功 `ProcessSendSuccess`、失败 `ProcessSendError`、日志 `ProcessSendLog`）。
- 每次执行后打印内存占用（RSS/heap/external），用于监控。

### 5.3 服务模块基类（`module/Base/index.ts`）

所有服务模块继承 `Base`，核心契约：

| 方法 | 说明 |
| :--- | :--- |
| `exec(fnName, ...args)` | 方法分发器，按名称调用实例方法，返回 `ForkPromise` |
| `_startServer(version, ...args)` | 启动服务（子类实现） |
| `_stopService(version)` | 停止服务（子类实现） |
| `_linkVersion(version)` | Homebrew 版本 link |
| `fetchAllOnlineVersion()` | 获取可下载版本列表 |
| `installSoft()` | 下载安装 |
| `getConfigFiles(version)` | 返回配置文件清单（供 MCP read_config） |
| `getLogFiles(version)` | 返回日志文件清单（供 MCP read_log） |
| `listConfigFiles(version)` / `listLogFiles(version)` | 带存在性标记的文件清单 |

### 5.4 Fork 工具层（`src/fork/util`）

| 文件 | 职责 |
| :--- | :--- |
| `Version.ts` | 版本解析与比较（15KB，核心） |
| `ServiceStart.ts` / `ServiceStart.win.ts` | 服务启动通用逻辑（含平台变体） |
| `PowerShell.ts` | PowerShell 执行封装 |
| `PATH.win.ts` | Windows PATH 管理（8KB） |
| `AiCli.ts` | AI CLI 安装通用逻辑 |
| `BinVersionCache.ts` | 二进制版本缓存 |
| `Zip.ts` | 解压工具 |
| `Dir.ts` / `BomCleanTask.ts` | 目录与 BOM 清理 |
| `PythonShim.ts` | Python shim |

### 5.5 服务模块清单（86 个）

`src/fork/module/` 下共 86 个模块目录，覆盖 README 列出的全部支持软件。每个模块导出一个继承 `Base` 的单例。代表性模块：

| 类别 | 模块示例 |
| :--- | :--- |
| Web 服务器 | Nginx、Apache、Caddy、Tomcat、FrankenPHP |
| 数据库 | Mysql、Mariadb、Postgresql、Mongodb、ClickHouse、Neo4j、Qdrant |
| 缓存/队列 | Redis、Memcached、RabbitMQ |
| 语言运行时 | Php（+Php.win）、Node（+Node.win）、Python、Java、GoLang、Ruby、Rust、Bun、Deno、Zig、Perl、Erlang、DotNet、Flutter |
| PHP 工具链 | Composer、RoadRunner、SwooleCli |
| Java 工具链 | Maven、Gradle、Sdkman |
| 搜索引擎 | Elasticsearch、MeiliSearch、Typesense、ZincSearch |
| 服务治理 | Consul、ETCD、Rnacos、Temporal、TemporalCli |
| 对象存储 | Minio、RustFS |
| 网络/隧道 | Cloudflared、CloudflareTunnel、DNS |
| AI 编码 | ClaudeCode、Codex、OpenCode、Kimi、Antigravity、CopilotCli |
| AI 集成 | Ai、Ollama、Hermes、N8N、OpenClaw、CliProxyAPI |
| 工具 | Tool（+Tool.win）、Git、MkCert、Cron、Host、Image、Version |
| 包管理 | Brew、MacPorts |
| 自定义 | ModuleCustomer、Project、LanguageProject、App、Code、Numa、FTPSrv、PureFtpd、Podman |

---

## 六、Renderer 进程（`src/render`）

Vue 3 单页应用，UI 主体。

### 6.1 入口与初始化（`main.ts`）

```
main.ts
  ├─ window.Server = reactive({})
  ├─ IPC.on('APP-Ready-To-Show') ← 等待主进程就绪信号
  │     ├─ Object.assign(window.Server, res) ← 注入全局 Server 状态
  │     ├─ GlobalIPCOn.init() ← 全局 IPC 监听
  │     ├─ AppStore().initConfig() ← 加载持久化配置
  │     ├─ RendererLanguage.initialize() ← i18n 初始化
  │     ├─ ThemeInit() ← 主题初始化
  │     ├─ synchronizeHostsAtStartup() ← 启动时同步 hosts
  │     ├─ appRoot.mount('#app') ← 挂载 Vue 应用
  │     └─ 各 Store 初始化（SiteSucker/AppTool/Setup/AppLog/Capturer）
  └─ GlobalIPCOn.init()
```

### 6.2 根组件（`App.vue`）

- 布局：`<TitleBar /> <VueSvg /> <router-view /> <FloatButton />`
- 启动时为所有平台可见模块创建 `Module` 实例并注册到 `brewStore`。
- 调用各模块 `fetchInstalled()` 收集已安装版本。
- 代理检测：首次启动检测系统代理并提示使用。

### 6.3 路由（`router/index.ts`）

基于 `createWebHashHistory`，路由由 `AppModules` 动态生成：

```
/ → Main.vue（redirect → /startup-group）
  ├─ /setup
  ├─ /customer-module
  └─ /{typeFlag}  ← 每个 AppModule 一个路由
```

### 6.4 模块注册机制（`core/App.ts`）

```typescript
const modules = import.meta.glob('@/components/*/Module.ts', { eager: true })
// 自动收集所有组件目录下的 Module.ts，按 asideIndex 排序
```

**每个 UI 模块的标准结构**（`src/render/components/<Module>/`）：
- `Module.ts` — 模块定义（类型、标签、图标、aside 组件、index 组件、排序、是否服务）
- `Index.vue` — 主视图
- `aside.vue` — 侧边栏组件
- 其他业务组件

### 6.5 模块类型系统（`core/type.ts`）

#### 模块类型枚举（`AppModuleTypeEnum`）
16 个分类：console、site、aiCoding、ai、containerRuntime、networkTunnel、webServer、language、dataBaseServer、cacheAndQueue、serviceGovernance、emailServer、dnsServer、ftpServer、searchEngine、objectStorage、other。

#### 模块枚举（`AppModuleEnum`）
73 个具体模块标识符，从 `startup-group` 到 `mcp`。

#### 模块配置类型（`AppModuleItem`）
定义每个模块的：类型、标签、图标、aside 组件、asideIndex、index 组件、isService、isTray、isOnlyRunOne、platform。

### 6.6 渲染层核心类（`src/render/core/`）

| 文件 | 职责 |
| :--- | :--- |
| `Module/Module.ts` | 渲染层模块基类：管理已安装/brew/port/static/sdkman 版本列表，启停单飞（single-flight）控制 |
| `Module/ModuleInstalledItem.ts` | 已安装版本项（封装 start/stop/restart） |
| `Module/ModuleHomebrewItem.ts` | Homebrew 版本项 |
| `Module/ModuleMacportsItem.ts` | MacPorts 版本项 |
| `Module/ModuleStaticItem.ts` | 静态下载版本项 |
| `Module/ModuleSdkmanItem.ts` | SDKMAN 版本项 |
| `ModuleCustomer.ts` | 自定义模块（用户自建命令/服务） |
| `ASide.ts` | 侧边栏逻辑（导航、服务运行态、分组操作） |
| `Base.ts` | UI 基础设施（Loading/Message/Confirm/Dialog） |
| `App.ts` | AppModules 自动收集 |
| `LanguageProjectRunner.ts` | 语言项目运行器 |
| `LanguageService.ts` | 渲染层语言服务 |
| `ModuleVisibility.ts` | 模块显隐控制 |

### 6.7 状态管理（`src/render/store/`）

| Store | 职责 |
| :--- | :--- |
| `app.ts` | 全局配置（server/setup/hosts）、版本初始化、更新检查、配置持久化 |
| `brew.ts` | 各模块的 `Module` 实例注册表（版本库、启停状态） |
| `helper.ts` | Helper 状态 |
| `searchHistory.ts` | 搜索历史 |
| `module/EditorConfig.ts` | 编辑器配置 |

### 6.8 工具函数（`src/render/util/`）

- `IPC.ts` — IPC 通信封装（Promise 式）
- `NodeFn.ts` — Node API 封装（shell、app、dialog）
- `XTerm.ts` / `XTermExec.ts` — 终端封装
- `Editor.ts` — Monaco 编辑器封装
- `Brew.ts` — Homebrew/Port/SDKMAN 信息查询
- `Host.ts` — hosts 文件操作
- `MCP.ts` / `mcpServiceStatus.ts` — MCP 状态
- `Theme.ts` — 主题切换
- `Storage.ts` — localForage 封装
- `Version.ts` — 版本工具
- `GlobalIPCOn.ts` — 全局 IPC 监听注册

### 6.9 UI 组件模块（92 个，`src/render/components/`）

与 fork 模块一一对应，外加 UI 专属组件：

| 类别 | 组件 |
| :--- | :--- |
| 服务模块 | Apache、Nginx、Caddy、Mysql、MariaDB、PostgreSql、MongoDB、Redis、Memcached、RabbitMQ、Tomcat、MailPit、ClickHouse、Neo4j、Qdrant 等 |
| 语言运行时 | PHP、PHPFPM、Nodejs、Python、Java、GoLang、Ruby、Rust、Bun、Deno、Zig、Perl、Erlang、DotNet、Flutter |
| PHP 工具链 | Composer、RoadRunner、SwooleCli、FrankenPHP |
| 搜索/存储 | Elasticsearch、MeiliSearch、Typesense、ZincSearch、Minio、Rustfs |
| 服务治理 | Consul、Etcd、Rnacos、Temporal、TemporalCli |
| AI 编码 | ClaudeCode、Codex、OpenCode、Kimi、Antigravity、CopilotCli |
| AI 集成 | AI、Ollama、Hermes、N8N、OpenClaw、CliProxyAPI |
| 网络/隧道 | Cloudflared、CloudflareTunnel、DNS、FTP、FTPSRV、HttpServe |
| 工具集 | Tools（内含 40+ 子工具：JWT、DiffCompare、RegexTester、PortKill、SSLMake、WebSocketSSE 等） |
| 系统 | Setup、About、AppLog、Feedback、FlyEnvHelper、VersionManager、ServiceManager、StartupGroup、CustomerModule、Native、Conf、Log、Host、Cron、Git、MkCert、Podman、Numa、MCP |
| 通用 | AppDrawer、FloatBtn、VueSvgIcon、XRadioGroup、XTermExecDialog、YbBaseDialog |

### 6.10 工具箱（`components/Tools/`）

内置 40+ 开发者工具：Base64 文件/字符串转换、BOM 清理、截屏、Chmod 计算器、代码库、Cron 解析、Diff 对比、加密、HTML 转义、文件信息、Git 速查、哈希、HTTP 状态码、图片压缩、JSON、JWT、键码信息、Markdown 预览、MIME 类型、PHP 混淆、端口查杀、进程查杀、二维码、正则速查/测试、请求计时、RSA 密钥生成、站点抓取、SSL 生成、系统环境、时间戳、Token 生成、URL 编解码、URL 解析、WebSocket/SSE、WiFi 二维码。

---

## 七、Shared 共享层（`src/shared`）

三进程共享的工具与类型，是架构的粘合剂：

| 文件 | 职责 |
| :--- | :--- |
| `ForkPromise.ts` | 带 onLog 回调的 Promise（Fork 通信基础） |
| `Process.ts` / `Process.win.ts` | 进程查杀（ProcessSearch/ProcessKill） |
| `Sudo.ts` / `Sudo-Raw.js` | 特权执行（macOS osascript / Linux sudo） |
| `child-process.ts` | child_process 封装（execPromiseWithEnv） |
| `EnvSync.ts` / `EnvSyncLocal.ts` / `EnvSyncProtocol.ts` | 环境变量同步协议（Fork ↔ Main 缓存） |
| `StopProcessList.ts` | 停止进程列表共享 |
| `BinVersionCache.ts` | 二进制版本缓存 |
| `utils.ts` | 平台检测（isMacOS/isWindows/isLinux） |
| `app.d.ts` | 核心类型定义（SoftInstalled、OnlineVersionItem 等） |
| `WindowsHelper*.ts` | Windows Helper 状态/身份/回退 |
| `WindowsTerminal.ts` | Windows 终端 |
| `CronExpression.ts` | Cron 表达式解析（18KB） |
| `installProxyEnv.ts` | 代理环境变量构建 |
| `network.ts` | 网络工具 |
| `mcp*.ts` | MCP 客户端配置/上下文/资源策略/工具目录 |
| `Gvm.ts` | Go 版本管理 |
| `LanguageProtocol.ts` / `LanguageProjectRunner.ts` | 语言协议与项目运行 |
| `TaskQueue.ts` | 任务队列 |

---

## 八、Go Helper（`src/helper-go`）

Go 编写的特权辅助二进制，处理需要 root/admin 权限的平台操作：

| 文件 | 职责 |
| :--- | :--- |
| `main.go` | 主入口（40KB，核心逻辑） |
| `main_test.go` | 测试 |
| `module/` | 子模块 |
| `contract/` | 契约定义（与 TS 侧的接口约定） |
| `utils/` | 工具函数 |
| `build*.sh` / `build-win.ps1` | 跨平台构建脚本 |
| `winres/` | Windows 资源文件 |

> 原 `src/helper`（Node 版）已废弃，仅保留 Go 版本。

---

## 九、国际化（`src/lang`）

- **支持语言**：25+ 种（ar/az/bg/bn/cs/da/de/el/en/es/fi/fr/hr/hu/id/it/ja/ko/nl/no/pl/pt/pt-br/ro/ru/sv/tr/uk/vi/zh/zh-hant）
- **运行时架构**：`runtime.ts` 提供运行时切换，`render.ts` 适配渲染进程，`index.ts` 统一导出，`catalog.ts` 目录管理。
- **加载机制**：主进程 `LanguageRepository` 从内置资源 + 自定义目录加载，`LanguageCoordinator` 协调切换并广播给 Renderer 与所有 Fork。
- **资源格式**：每个语言一个目录，每个模块一个 JSON 文件。

---

## 十、构建系统

### 10.1 构建脚本

| 命令 | 作用 |
| :--- | :--- |
| `yarn dev` | 开发模式：清理 → 构建 dev-runner → Vite dev server → 监听 main/fork 变化重启 |
| `yarn build` | 生产构建（平台特定） |
| `yarn build:win` | Windows 本地构建 |
| `yarn build:mac` | macOS arm64 本地构建 |
| `yarn build:language-assets` | 构建 i18n 资源 |
| `yarn postinstall` | patch-package + electron-builder install-app-deps |

### 10.2 构建工具链

| 进程 | 工具 | 入口 | 输出 |
| :--- | :--- | :--- | :--- |
| Main | esbuild | `src/main/index.ts`（dev: `index.dev.ts`） | `dist/electron/main.mjs` |
| Fork | esbuild | `src/fork/index.ts` | `dist/electron/fork.mjs` |
| Renderer | Vite | `src/render/index.html` | `dist/renderer/` |
| Go Helper | go build | `src/helper-go/main.go` | 平台二进制 |
| 打包 | electron-builder | `configs/electron-builder*.ts` | .dmg/.exe/.deb/.rpm |

### 10.3 Vite 配置（`configs/vite.config.ts`）

- **多入口**：main（主窗口）、tray（托盘窗口）、capturer（截屏窗口）
- **路径别名**：`@` → `src/render/`、`@shared` → `src/shared/`、`@lang` → `src/lang/`
- **插件**：Vue、Vue JSX、Monaco Editor、WASM

### 10.4 测试

项目配置了大量集成测试脚本（`scripts/*-test.ts`，通过 `tsx` 运行），覆盖：
- 服务生命周期（ClickHouse/MongoDB/Neo4j/PostgreSQL/Redis/RabbitMQ/Qdrant）
- 模块生命周期单飞控制
- Fork 空闲生命周期
- 主进程懒加载运行时
- 语言资源/运行时/仓库/协调器
- Windows Helper 安装/签名/Cron
- 启动分组/hosts 同步
- 环境同步协调器

> 注：无自动化单元测试框架，测试以 `tsx scripts/*.ts` 形式手动运行。

---

## 十一、关键架构模式

### 11.1 ForkPromise 通信模式
Fork 进程的所有操作返回 `ForkPromise`（扩展 Promise），支持 `on(log)` 回调实时回传日志，`then` 回传结果，`catch` 回传错误。这是 Main ↔ Fork 的统一通信契约。

### 11.2 懒加载与按需 import
- Fork 模块：首次调用才 `import()`，避免全量加载 86 个模块。
- Main 运行时：`OptionalRuntimes` 按需加载 Capturer/HttpServer/NodePTY/OAuth/SiteSucker/MCPServer。
- 渲染层路由：`normalizeRouteComponent` 支持异步组件。

### 11.3 单飞控制（Single-Flight）
`Module.startSingleFlight()` 确保互斥服务（`isOnlyRunOne`）的启动操作幂等，重复触发返回同一个 Promise。

### 11.4 模块边界与操作所有权
项目在 `AGENTS.md` 中明确定义了模块边界规则：
- **UI 状态**仅属于挂载的 Vue 组件。
- **共享领域状态**属于 Pinia 或既有模块 Store；新模块默认用模块本地类 + `reactiveBind`。
- **长运行渲染操作**属于模块本地单例 Controller（可跨页面存活、上报进度、管理外部进程）。
- **Fork 模块**拥有子进程、PID/端口状态；渲染态不是进程存活的真实来源。
- **新模块约束**：不写入 `config.setup`（用 `StorageSetAsync`）、不新建 Pinia Store、复用 `ModuleInstalledItem` 生命周期。

### 11.5 进程隔离与特权提升
- 重量级命令隔离在 Fork 进程，主线程不阻塞。
- 特权操作通过 Go Helper（Windows admin）或 Sudo（macOS/Linux）提升。
- Windows 提供两种提权方式：`helper`（Go 二进制）与 `uac`（系统 UAC），失败自动回退。

### 11.6 全局状态响应式同步
`global.Server` 是 Vue `reactive` 对象，变更后 debounce 广播给 Renderer，实现跨进程响应式状态同步。

---

## 十二、目录结构总览

```
FlyEnv/
├── src/
│   ├── main/                    # 主进程
│   │   ├── index.ts             # 入口
│   │   ├── Launcher.ts          # 启动器（单实例、事件）
│   │   ├── Application.ts       # 主控制器（聚合所有 Manager）
│   │   ├── core/                # 核心子系统（38 个文件）
│   │   │   ├── IPCHandler.ts    # IPC 调度（30KB）
│   │   │   ├── MCP*.ts          # MCP Server 全套（7 个文件）
│   │   │   ├── Fork*.ts         # Fork 管理（4 个文件）
│   │   │   ├── Service*.ts      # 服务进程/版本管理
│   │   │   ├── Language*.ts     # i18n 仓库与协调
│   │   │   ├── lazy/            # 懒加载运行时
│   │   │   └── ...              # 其他核心
│   │   ├── ui/                  # 窗口/托盘/菜单
│   │   ├── utils/               # 工具函数
│   │   ├── menus/               # 菜单定义
│   │   └── configs/             # 页面配置
│   ├── fork/                    # Fork 异步进程
│   │   ├── index.ts             # 入口（通信兼容层）
│   │   ├── BaseManager.ts       # 命令分发器（19KB）
│   │   ├── Fn.ts                # 通信函数
│   │   ├── Helper.ts            # Helper 状态
│   │   ├── module/              # 86 个服务模块
│   │   │   ├── Base/index.ts    # 模块基类
│   │   │   ├── Nginx/           # 示例模块
│   │   │   └── ...              # 其他 85 个
│   │   └── util/                # Fork 工具层
│   ├── render/                  # 渲染进程（Vue 3）
│   │   ├── main.ts              # 入口
│   │   ├── App.vue              # 根组件
│   │   ├── core/                # 核心类与类型
│   │   │   ├── type.ts          # 模块类型枚举
│   │   │   ├── App.ts           # AppModules 自动收集
│   │   │   ├── Module/          # 渲染层模块基类与版本项
│   │   │   └── ...
│   │   ├── store/               # Pinia Store
│   │   ├── router/              # 路由
│   │   ├── components/          # 92 个 UI 组件模块
│   │   ├── util/                # 工具函数
│   │   └── style/               # 全局样式
│   ├── shared/                  # 三进程共享层
│   ├── helper-go/               # Go Helper 二进制源码
│   ├── lang/                    # i18n 资源（25+ 语言）
│   └── types/                   # 类型定义
├── configs/                     # 构建配置（esbuild/vite/electron-builder）
├── scripts/                     # 构建脚本与测试脚本
├── build/                       # 构建资源（图标/二进制）
├── static/                      # 静态资源
├── docs/                        # 文档
├── patches/                     # patch-package 补丁
├── package.json
├── tsconfig.json
├── eslint.config.mjs
└── yarn.lock
```

---

## 十三、架构特点总结

### 优势

1. **进程隔离彻底**：重量级命令全部在 Fork 进程执行，主进程只做调度，UI 永不卡顿。
2. **模块化程度极高**：86 个 Fork 模块 + 92 个 UI 模块，新增模块有标准化套路（type.ts 注册 + fork 模块 + UI 三件套 + i18n）。
3. **懒加载全面**：Fork 模块、Main 运行时、渲染路由均按需加载，控制内存占用。
4. **AI 原生**：内置 MCP Server 是核心差异化，18 个工具让 AI 客户端直接操作本地环境。
5. **跨平台一致**：平台差异通过 `.win` 变体与 Go Helper 统一抽象。
6. **响应式全局状态**：`global.Server` reactive + debounce 广播，跨进程状态同步优雅。

### 挑战

1. **BaseManager 分发器冗长**：86 个 `if-else` 分支，可考虑改为 Map 注册表。
2. **无自动化测试框架**：测试以脚本形式手动运行，CI 覆盖依赖人工触发。
3. **模块数量庞大**：86+ 模块的维护成本高，模块边界规则（AGENTS.md）是对此的应对。
4. **平台变体分散**：`Php.win`、`Node.win`、`Tool.win`、`ServiceStart.win`、`Process.win`、`PATH.win` 等需与主版本同步维护。

---

## 十四、关键文件索引

| 文件 | 大小 | 重要性 | 说明 |
| :--- | :--- | :--- | :--- |
| `src/main/core/IPCHandler.ts` | 30KB | ★★★ | IPC 调度中枢 |
| `src/main/core/MCPServer.ts` | 28KB | ★★★ | MCP Server 实现 |
| `src/main/core/MCPContextResolver.ts` | 27KB | ★★★ | MCP 上下文解析 |
| `src/main/core/MCPTools.ts` | 26KB | ★★★ | MCP 工具实现 |
| `src/fork/BaseManager.ts` | 19KB | ★★★ | Fork 命令分发器 |
| `src/main/Application.ts` | 19KB | ★★★ | 主控制器 |
| `src/shared/Sudo.ts` | 26KB | ★★ | 特权执行 |
| `src/shared/WindowsHelperFallback.ts` | 30KB | ★★ | Windows Helper 回退 |
| `src/fork/module/Base/index.ts` | 17KB | ★★★ | 服务模块基类 |
| `src/render/core/Module/Module.ts` | 15KB | ★★★ | 渲染层模块基类 |
| `src/render/core/type.ts` | 4KB | ★★★ | 模块类型系统 |
| `src/main/core/mcpToolMetadata.ts` | 9KB | ★★ | MCP 工具元数据 |

---

*本报告基于 FlyEnv v4.18.0 源码静态分析生成。*
