# FlyEnv.NET 编程规范

> 版本：v1.6
> 日期：2026-12-02
> 依据：[FlyEnvDotnet-开发文档.md](./FlyEnvDotnet-开发文档.md)（v1.1，程序设计原则 P1–P12）、[FlyEnv-DotNet-架构设计方案.md](./FlyEnv-DotNet-架构设计方案.md)（v0.6）
> 强制等级：**MUST**（硬性，CI 门禁失败即拒绝合并）/ **SHOULD**（强烈建议）/ **MAY**（可选）
> 核心硬指标：**注释率 ≥ 50%**（§4）；**单个类 ≤ 400 行**（§5）；**方法 ≤ 80 行**（§5）；**复用优先**（§17）；**UI 改动须过视觉门禁**（§18）；**门禁判据须落在事实源且先证会红**（§14 / FLY1503）；**条件渲染元素须有像素证据**（§18 / FLY1505）

---

## 修订说明（v1.5 → v1.6）

新增三条，全部来自 2026-12-02 第八批的实测：

- **FLY1504（§18）渲染字符串不得依赖源文件行尾**。C# 原始字符串字面量保留源码行尾；一次 python 文本模式改写把 `Program.cs` 从 LF 变 CRLF，截图里的编辑器状态栏就从 `181 B·LF` 变成 `191 B·CRLF`，门禁红了而"代码一行没动"。夹具写盘前统一 `Replace("\r\n","\n")`。
- **FLY1505（§18）条件渲染元素必须有像素证据**。诊断页「暂无告警」`IsVisible=true`、`Bounds=(448,37,81,26)`、`Foreground=Red`，而整块区域**零非背景像素**（空 `ListBox` 白底遮挡 + 列表隐藏后父 `Grid` 塌成 0 高）。判"用户看得见"只能数像素，不能查属性。
- **FLY1506（§14）判绿前必须先确认构建成功**。`dotnet build` 失败后仍用 `--no-build` 跑测试，会跑旧 DLL 并得到"全绿"（实测注入式改动编译不过，测试却 6/6 通过）。

## 修订说明（v1.4 → v1.5）

新增 **FLY1503**：**门禁判据必须落在缺陷发生的那一层**。来源是一次实测——语言包 key 覆盖测试写成 `StringCatalog.Get(key, culture) != key`，故意从 `da-DK.json` 删掉一个 key，测试**仍然绿**：`Get` 未命中会回退 zh-CN，断言拿到的是合法中文文案而不是 key，所以它对"漏 key"结构上不可能失败。改为直接读内嵌 JSON 后立刻变红。同时把「新增/修改门禁后先注入一次缺陷证明它会红」定为 MUST——**假绿比没有门禁更危险**，因为它会让人放弃人工复核。

## 修订说明（v1.3 → v1.4）

新增 **FLY1502**：承载文字的徽章/标签，**底色与文字色必须成对定义**，禁止拿语义色当底再压白字。实测深色下 `Success #3ECF8E` 上的白字只有 **2.0:1**、`Info #4D9FFF` 上 **2.7:1**（AA 小字要求 4.5:1）——而深色语义色本来就是"为在深底上可见"调亮的，矛盾来自把同一个色号当两种用途。改为成对取色后 5.3–6.2:1，并由 `ThemeBadgeContrastTests` 在两种主题下各核算一次（不靠肉眼）。

## 修订说明（v1.2 → v1.3）

新增 **§十八「界面主题色与视觉回归」** 与 **FLY1501**：命令式控件的语义色不得只在构造期快照（否则切主题后深色底上留下深灰字，实测会让侧栏选中行的模块名完全隐形）；同时把「UI 改动跑 `tools/ui-visual-gate.sh`、基线随代码提交」定为 MUST，并把"两段式面板用比例而非固定像素"定为 SHOULD。来源见 `FlyEnvDotnet-对比审计-完成进度.md` §3.6.5。

---

## 修订说明（v1.1 → v1.2）

新增 **P13 不过度设计**、**P14 直接实现** 两条 MUST，并强化 P6：**组合高于继承**，禁止为"以后可能复用"预建抽象。落地口径见 §2.1。

## 修订说明（v1.0 → v1.1）

新增 **P12 复用优先（Reuse First）** 原则与 §十七「复用优先」章节：任何能力实现前**必须先查找是否已有**——查找顺序：.NET BCL 内置能力 → 已引入的 NuGet 依赖 → FlyEnv 工程内部既有实现 → 生态成熟库（满足 AOT/安全/性能约束）→ 最后才允许自研。配套 FLY1201（与 BCL/既有能力等价的手写实现告警）、FLY1202（跨模块重复实现检测，Review 级）。

---

## 一、目的与适用范围

### 1.1 目的

- 保证 40+ 模块、多人协作下代码可读、可维护、可评审。
- 把架构层的程序设计原则（P1–P11）与 AOT/并发/安全约束翻译为**可执行、可自动检查**的规则。
- 用**量化硬指标**（注释率、类行数、圈复杂度）驱动代码质量，避免流于口号。

### 1.2 适用范围

- 覆盖 `FlyEnv.Core / Application / Infrastructure / Modules / Ipc / Extension.Sdk / Mcp / Ui / Web / Cli / Hosts` 全部 C# 源码。
- **不适用（豁免）**：`obj/`、`bin/`、生成代码（`*.g.cs`、源生成器产物、`*.Designer.cs`）、`extensions/` 第三方示例、`docs/`。
- XAML / JSON / 脚本文件遵循各自子规范（§4.7）。

### 1.3 与既有文档的关系

| 文档 | 关系 |
| :--- | :--- |
| 架构设计方案 v0.6 | 本规范的「为什么」——所有规则可回溯到架构章节 |
| 开发文档 v1.1 | 本规范的「模块语境」——模块边界、变量/方法约定以开发文档为准 |
| 开发阶段拆分 v2.0 | 规范的强制执行随各阶段验收清单落地 |

---

## 二、程序设计原则落地（P1–P12 → 规则映射）

| 原则 | 强制规则（MUST） | 对应 FLY 规则 |
| :--- | :--- | :--- |
| P1 单一职责 | 一个类型只做一件事；类型名即职责（§5 行数限制是 SRP 的量化抓手） | FLY101/FLY102 |
| P2 开闭原则 | 新行为走扩展点（`IPackageSource` 等 C2 贡献接口）或配置 Schema；**禁止**修改核心加 `if` 分支 | FLY201 |
| P3 里氏替换 | 每个模块实现必须通过契约测试；实现不得抛出契约未声明的异常类型 | FLY301 |
| P4 接口隔离 | 接口按用途细分（`IUi/IMcpTool/IConfigSchema/IHealthProbe/IEnvironment/IPackageSource`）；**禁止**聚合「上帝接口」（>5 成员且职责不同即拆分） | FLY401 |
| P5 依赖倒置 | Core 项目**禁止**引用任何其他 FlyEnv 项目或第三方库；Application 只依赖 Core；依赖一律构造器注入 | FLY501/FLY502（ProjectReference 校验） |
| P6 组合优于继承 | 继承深度 ≤ 2（仅保留现有模块基类）；**新能力一律用组合/委托**；禁止为复用新造基类或模板方法链 | FLY601 |
| P7 单一事实源 | 模块注册/元数据/i18n key/JSON 上下文一律由源生成器（X7）生成；**禁止**手写平行清单 | FLY701 |
| P8 不可变快照 | 配置/环境状态类型只读（`record`/`init`/只读集合）；公开可变集合必须深拷贝或只读视图 | FLY801 |
| P9 显式失败 | 每个外部交互（进程/网络/文件/特权）必须有失败路径（重试/降级/对账），**禁止**空 catch | FLY901 |
| P10 结构化并发 | 禁 `.Result`/裸 `Thread`/未登记 `Task.Run`；取消令牌全链路 | FLY1001–FLY1003 |
| P11 最少知识 | 模块间只经 `Registry + EventBus + Snapshot` 协作；**禁止**直接持有兄弟服务实例 | FLY1101 |
| P12 复用优先 | 实现任何能力前先查找已有：BCL → 已引入依赖 → 工程内部 → 生态库 → 才允许自研（§17） | FLY1201/FLY1202 |
| P13 不过度设计 | 没有当前调用方就不建抽象；新增接口须 ≥2 个实现或 ≥2 个调用方；不预建配置项/扩展点/基类 | FLY1301 |
| P14 直接实现 | 同一能力只保留一条最短调用链；禁止为"以后可能"加中间层、包装器、事件转发或双写 | FLY1401 |

### 2.1 三条硬约束（评审先问）

1. **不过度设计（YAGNI）**：先问"现在有谁调用"。没有调用方的扩展点、只有一个实现的接口、只有一个值的配置项，一律不写。一次性逻辑不抽工具类。
2. **组合高于继承**：新能力通过构造注入、委托、函数参数组合；继承只用于现有 `ServiceModuleBase/InstallableModuleBase` 这类已存在的深度 ≤2 结构，不再新增基类，不用模板方法堆流程。
3. **直接实现（KISS）**：从入口到结果走最短路径。同一件事只允许一个实现、一个数据源、一条事件链；不允许"先包一层以后好换"的包装器，也不允许同一状态在两处各算一遍。

评审三问（任一答"否"即退回）：现在有调用方吗？能否用已有能力组合而不新建类型？删掉这层后功能还成立吗？

---

## 三、代码组织与命名规范

### 3.1 项目与命名空间（MUST）

```
FlyEnv.Core                → 命名空间 FlyEnv.Core[.Sub]
FlyEnv.Application         → FlyEnv.Application[.Sub]
FlyEnv.Infrastructure      → FlyEnv.Infrastructure.<子域>   // Execution/Platform/Security/Ipc/...
FlyEnv.Modules             → FlyEnv.Modules.<模块名>         // 如 FlyEnv.Modules.Nginx
FlyEnv.Ui                  → FlyEnv.Ui.Views / .ViewModels / .Controls
FlyEnv.Hosts.*             → FlyEnv.Hosts.Desktop / .Server / .ModuleHost / .Helper
```

- 命名空间与目录结构一一对应；一个文件一个公共类型，文件名 = 类型名（`.Windows.cs` 等平台后缀除外，§10）。

### 3.2 命名规则（MUST）

| 对象 | 规范 | 示例 |
| :--- | :--- | :--- |
| 类型/方法/属性/事件/常量 | PascalCase | `PackageManager`、`FetchVersionsAsync` |
| 接口 | `I` 前缀 + PascalCase | `IPackageSource` |
| 私有字段 | `_camelCase` | `_packageIndex` |
| 局部变量/参数 | camelCase | `item`、`cancellationToken` |
| 命名空间 | PascalCase 点分 | `FlyEnv.Infrastructure.Security` |
| 异步方法 | `Async` 后缀 | `DownloadAsync` |
| 取消参数 | 命名 `ct`，末位参数 | `(…, CancellationToken ct)` |
| 泛型参数 | 单大写字母或 `T`+名词 | `T`、`TKey` |

**领域术语统一（避免同义反复）**：`ModuleFlag`（模块标识）、`Snapshot`（快照）、`PackageIdentity`（包标识）、`Source`（下载源）、`Host`（宿主进程）、`Probe`（探活）、`Watchdog`（看门狗）——写代码/注释/提交信息必须用术语表内词汇，禁止混用（如 `downloader/app/software` 混指）。

**禁止**：缩写（`pkg`→`package`；`cfg`→`config`；`db`→`database`，惯例词 `id/url/os/arch/http/ip` 除外）、匈牙利命名、`_` 前缀公共成员、双关语类型名。

### 3.3 文件组织（MUST）

- 平台差异实现：`Xxx.Windows.cs / Xxx.Linux.cs / Xxx.macOS.cs`（同一 partial class，RID 条件编译，§10）。
- 大型模块目录内：`index` 命名禁用（改为 `XxxModule.cs`）；配套 `PlatformProfile.json` 与模块同目录。

---

## 四、注释规范（核心硬指标：注释率 ≥ 50%）

### 4.1 注释率统计算法（MUST 口径，全工程一致）

```
注释率 = 注释行数 / (注释行数 + 代码行数) × 100% ≥ 50%
```

| 口径项 | 定义 |
| :--- | :--- |
| 代码行 | 含类型/方法/语句的非空、非注释行（含 `{` `}` 单独成行） |
| 注释行 | 以 `//`、`///`、`/*` 开头或以块注释内容开始的行；文件头；`region` 说明行 |
| 不计入 | 空行、仅含 `{`/`}` 的空括号行（即「代码行」口径已排除空行，括号行计代码行） |
| 统计单元 | 按文件 → 项目 → 解决方案聚合；**生成代码与 `obj/bin` 豁免**（§1.2） |
| 工具 | CI 用 Roslyn 精确统计（`SyntaxTrivia`：行注释/块注释/XML doc 各计一行）；本地用 §4.6 近似脚本自查 |

> 说明：50% 为全工程目标；**新文件自提交起即须达标**（CI 对 PR 变更文件单独统计），存量文件在所属阶段验收前达标。

### 4.2 注释分类与质量等级（MUST 质量，SHOULD 数量）

| 等级 | 类型 | 要求 |
| :--- | :--- | :--- |
| L1 契约注释 | 公共/受保护成员 XML doc | **MUST 全量**：`<summary>` 必填；`<param>/<returns>/<exception>` 视需要；一句话讲「做什么」，不重复签名 |
| L2 意图注释 | 方法级块注释（`// 目的…`） | 复杂方法（>20 行）**MUST** 有意图注释：前置条件、步骤、终态 |
| L3 决策注释 | 关键决策点 | **MUST** 记录「为什么」（权衡、备选、失败路径）；格式：`// 决策：… 备选：… 依据：…` |
| L4 实现注释 | 算法/非显然逻辑行 | **SHOULD**：解释「怎么做」与不变量 |
| L5 标记 | `// TODO:` `// FIXME:` `// HACK:` | **MAY**，但必须含理由与责任人；禁止遗留超过一个迭代 |

### 4.3 禁止的注释（MUST）

- ❌ 废话注释（重复代码本身）：`// 定义变量 i` `// 循环`。
- ❌ 注释掉的死代码（需要时用版本控制找回）。
- ❌ 无信息量的 `//TODO`（无理由）。
- ❌ 过时注释（改代码必须同步改注释——CI 抽查 + Review 守门）。
- ❌ 用注释替代重构（「这里很复杂别动」→ 应拆分，§5）。

### 4.4 达标路径（如何稳定达到 50%）

注释率不是「写完再补」的指标，而是**伴随开发**的产物：

1. **公共 API 全量 XML doc**（L1）：40+ 模块的公开契约本来就该写——通常贡献 15–25%。
2. **模块/类头注释**：每类开头写职责、关键变量表、不变量（对齐开发文档【变量】【边界】）。
3. **方法意图注释**（L2）：复杂方法（下载/解压/对账/仲裁）分段注释——贡献大头。
4. **决策注释**（L3）：架构里所有「为什么不」「备选」「降级路径」写进代码——同时满足 P9/P2。
5. **不变量注释**：锁顺序、快照不可变、单飞条件等并发/状态不变量（P8/P10）。
6. 示例（达标样例，节选自 A16 软件包管理）：

```csharp
/// <summary>
/// 版本源解析：按当前平台标识(PackageQuery)询问 SourceRegistry，
/// 合并各源结果并按 version 去重（首个命中优先）。
/// 失败路径：单源异常记录日志并继续下一源，全部失败返回空列表
/// （上层触发镜像 failover / 自定义源，见架构 §11.7）。
/// </summary>
/// <param name="flag">模块标识，如 ModuleFlags.Mysql</param>
/// <param name="ct">取消令牌</param>
/// <returns>可安装版本列表；异常时为空列表（不抛）</returns>
public async Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(
    ModuleFlag flag, CancellationToken ct)
{
    // 决策：版本列表合并取首个命中，而非全量去重——
    // 因为自定义源可能只提供子集版本，首个命中保证内置源优先
    var query = PackageQuery.From(flag, _platformInfo.Current);
    var results = new List<OnlineVersionItem>();
    // 逐源查询：单源失败不中断整体（降级链：OneEnv → 自定义 → 空）
    foreach (var source in _sourceRegistry.Resolve(flag))
    {
        try
        {
            var items = await source.FetchVersionsAsync(query, ct);
            results.AddRange(items);
        }
        catch (OperationCanceledException) { throw; } // 取消必须上抛，禁止吞掉
        catch (Exception ex) { _logger.Warn("source failed", source.SourceId, ex); }
    }
    return results.DistinctBy(i => i.Version).ToList(); // 不变量：version 唯一
}
```

### 4.5 XAML / JSON / 脚本子规范（SHOULD）

- XAML：控件/样式关键节点加 `<!-- 意图 -->`；样式字典命名自解释。
- JSON（PlatformProfile / 声明式扩展）：`"_comment"` 或 `"//"` 字段承载意图注释（AOT 侧读取时剥离）。
- 脚本（ps1/sh）：文件头注释（目的/参数/平台）+ 关键段注释。

### 4.6 本地自查脚本（注释率近似统计）

```bash
# 统计单个 cs 文件注释率（近似：行首识别；CI 用 Roslyn 精确版）
awk 'BEGIN{code=0;cmt=0}
  /^[[:space:]]*(\/\/|\/\*|\*\/|\*|\/\/\/)/{cmt++;next}
  /^[[:space:]]*$/{next}
  {code++}
  END{printf "code=%d comment=%d rate=%.1f%%\n", code, cmt, 100*cmt/(cmt+code)}' "$1"
```

### 4.7 注释率门禁（MUST，CI）

- PR 变更文件：注释率 < 50% → **构建失败**（X7 Analyzer 规则 FLY301 家族 / 独立统计工具）。
- 全量回归：每次 Release 前全工程统计，报告存档。

---

## 五、大小与复杂度限制（核心硬指标）

### 5.1 行数口径（MUST）

| 指标 | 上限 | 口径 |
| :--- | :--- | :--- |
| **单个类/结构体/接口体** | **400 行** | 类型声明体内**非空、非注释**代码行 |
| 方法 | 80 行 | 方法体内非空、非注释行 |
| 圈复杂度 | 15 | 单方法（VS/Roslyn Metrics） |
| 方法参数 | 6 | 超过 → 参数对象/`record` |
| 嵌套层级 | 4 | `if/for/using` 嵌套深度（超出 → 提取方法） |

### 5.2 拆分策略（MUST 手段，禁止为凑数用 partial）

类超限时按顺序执行（不可为绕过限制用 `partial class` 拆文件——partial 仅限源生成/平台适配）：

1. **按职责拆**（P1）：一个「做两件事」的类拆两个（如 `PackageDownloader` 从 `PackageManager` 拆出）。
2. **提取策略/参数对象**：配置与选项提取为 `record`（`DownloadOptions`）。
3. **提取领域服务**：纯逻辑段下沉为模块内私有类或扩展方法（P6 组合）。
4. **文件布局优化**：`region` 分组 + 每 region 可独立阅读（非行数借口，辅助手段）。
5. 确需保留（如含巨大只读映射表的解析器）：**例外评审**——PR 标注「FLY102 例外」，双人 Review 通过。

### 5.3 Analyzer 规则（FLY10x，MUST）

| 规则 | 检查 | 严重级 |
| :--- | :--- | :--- |
| FLY101 | 类型体非空非注释行 > 400 | Error |
| FLY102 | 方法体 > 80 行 | Error |
| FLY103 | 圈复杂度 > 15 | Error |
| FLY104 | 参数 > 6 | Error |
| FLY105 | 嵌套 > 4 | Error |

---

## 六、类型与状态设计（P8）

| 规则 | 等级 |
| :--- | :--- |
| 值对象/配置/事件一律 `record`（或 `readonly struct`）；快照类型公开只读 | MUST |
| 禁止公开可变 `List<>/Dictionary<>` 字段——暴露只读视图或 `IReadOnlyList` | MUST |
| 状态变更走「不可变快照 + CAS 发布」（`SnapshotCenter`），禁止原地修改共享状态 | MUST |
| 实体类型不写 `ToString` 用于日志拼接（用结构化日志） | SHOULD |
| 枚举仅表示封闭集合；可扩展集合用常量字符串 + 校验器 | SHOULD |
| 字段初始化禁止依赖静态可变状态 | MUST |

---

## 七、异步与并发（P10）

| 规则 | 等级 | FLY |
| :--- | :--- | :--- |
| 禁止 `.Result` / `.Wait()` / `.GetAwaiter().GetResult()` | MUST | FLY1001 |
| 禁止裸 `new Thread` / `Task.Factory.StartNew` | MUST | FLY1002 |
| `Task.Run` 仅用于 CPU 密集，且必须经 `BackgroundTaskRegistry` 登记 | MUST | FLY1003 |
| 异步方法禁止 `async void`（事件处理器除外，且内部全 try/catch） | MUST | FLY1004 |
| 公共异步方法必须传播 `CancellationToken`（未使用也应声明以保持签名一致） | MUST | FLY1005 |
| 禁止吞 `OperationCanceledException`（`catch(Exception)` 前必须 `catch(OperationCanceledException){throw;}`） | MUST | FLY1006 |
| 进程内并发经 `KeyedLock`/`SemaphoreSlim.WaitAsync(ct)`；禁止 `lock` 跨 `await` | MUST | FLY1007 |
| 生产者/消费者用 `BoundedChannel`（容量显式声明，禁无界队列） | MUST | FLY1008 |
| 定时任务用 `PeriodicTimer`；禁止 `System.Threading.Timer` 回调重入 | MUST | FLY1009 |
| 全局资源（hosts/PATH/端口）经 `GlobalFileLock` | MUST | FLY1010 |

---

## 八、异常与错误处理（C5/P9）

| 规则 | 等级 |
| :--- | :--- |
| 领域可预期失败返回 `OperationResult`，**禁止**用异常做业务控制流 | MUST |
| 基础设施异常抛 `InfrastructureException`（挂 `ErrorEnvelope` 码）；禁止跨模块裸抛第三方异常 | MUST |
| 新错误码走 `Errors` 注册 + i18n 映射；禁止硬编码消息字符串出现在领域层 | MUST |
| 幂等命令可重试；非幂等命令失败只上报，禁止静默重试 | MUST |
| `catch(Exception)` 必须：记录日志 + 有降级/恢复动作；空 catch 编译报错 | MUST（FLY901） |
| 批量操作：单项失败收集进聚合结果，禁止中断整批 | MUST |
| 重试统一走 `I7 RetryPolicy`（指数退避+抖动），禁止手写循环 | SHOULD |

---

## 九、安全编码（架构 §10）

| 规则 | 等级 |
| :--- | :--- |
| 外部命令一律 `ProcessStartInfo.ArgumentList`（参数数组）；禁止 `cmd /c` + 字符串拼接 | MUST（FLY 红线） |
| 命令模板渲染必经 `SanitizeTemplate` 转义层 | MUST |
| 文件路径一律经 `PathGuard`（解符号链接 + 允许根目录校验）；解压路径逐项校验防 zip-slip | MUST |
| 凭据经 `CredentialVault` 读写；禁止明文写入配置/日志；内存用后 `ZeroMemory` | MUST |
| 日志/审计输出前过脱敏过滤器 | MUST |
| 下载完成必须先过 SHA256/签名校验再解压 | MUST |
| 特权操作一律经 Helper 白名单；扩展禁止自行提权 | MUST |
| 不打印完整连接字符串/令牌到控制台与日志 | MUST |

---

## 十、平台差异（架构 §18）

| 规则 | 等级 |
| :--- | :--- |
| 平台差异实现：`Xxx.Windows.cs / Xxx.Linux.cs / Xxx.macOS.cs` + csproj RID 条件包含 | MUST |
| 业务层**禁止** `OperatingSystem.IsWindows()` / `#if WINDOWS` 散落（Analyzer 拦截）；统一经 `IPlatformInfo` 与 `PlatformProfile` | MUST |
| 模块逻辑零平台分支——只读 `PlatformProfile` 的当前平台节 | MUST |
| 平台能力差异（托盘/hosts/定时任务）经 `PlatformCapabilities` 查询 | MUST |
| 新增平台（Android）只新增适配文件，不动业务代码 | MUST |

---

## 十一、AOT 约束（架构 §19）

| 规则 | 等级 | FLY |
| :--- | :--- | :--- |
| 禁止 `Assembly.Load` / `AssemblyLoadContext` / `Reflection.Emit` / `Activator.CreateInstance(type)`（反射路径） | MUST | FLY（红线） |
| JSON 序列化一律 `[JsonSerializable]` 源生成上下文；禁止运行时反射序列化（Newtonsoft 禁止） | MUST | FLY（红线） |
| P/Invoke 用 `LibraryImport` / CsWin32；禁止 `DllImport` | MUST | FLY（红线） |
| 动态行为一律源码生成器（注册表/i18n/JSON/ModuleFlag） | MUST | FLY701 |
| 核心面项目 `IsAotCompatible=true`；新增依赖必须为 AOT 兼容库（CI 验证） | MUST | — |
| 禁止 `dynamic` / `ExpandoObject` 深度使用 | MUST | FLY（红线） |

---

## 十二、依赖注入（P5）

| 规则 | 等级 |
| :--- | :--- |
| 构造器注入；禁止 `IServiceProvider.GetRequiredService` 在业务代码中任意调用（仅限组合根） | MUST |
| 服务注册集中、按 RID 条件包含（`AddPlatformServices` 每平台一个实现文件） | MUST |
| 禁止在构造函数中执行 IO/异步工作（构造必须快）；初始化经 `InitAsync` | MUST |
| 单例服务禁止持有可释放资源不释放（实现 `IDisposable` 且由容器管理） | SHOULD |

---

## 十三、日志 / 审计 / 监控（架构 §13）

| 规则 | 等级 |
| :--- | :--- |
| 结构化日志（`_logger.Info("{Module} start", flag)`），禁止字符串插值拼接敏感信息 | MUST |
| 日志分级：Info=正常路径 / Warn=降级与可恢复异常 / Error=失败终态 | MUST |
| 特权操作 / MCP 写操作 / Watchdog 动作 / 扩展装卸 / 配置热更 / 凭据访问 → 必须写审计（A9） | MUST |
| 采集指标走 `System.Diagnostics.Metrics` 命名规范：`flyenv.<进程>.<指标>` | SHOULD |

---

## 十四、测试规范

| 规则 | 等级 |
| :--- | :--- |
| 测试项目命名 `FlyEnv.<层>.Tests`；文件 `XxxTests.cs` | MUST |
| 命名：`方法_场景_期望`（如 `FetchVersionsAsync_MultiSource_FirstHitWins`） | MUST |
| 契约测试必须覆盖：模块接口 / Helper 白名单 / 扩展协议 / 软件包流程 / 环境零污染 / PlatformProfile | MUST |
| 测试禁止依赖真实网络/真实服务（用 Testcontainers 与本地桩） | MUST |
| 测试代码同样受注释率约束（测试意图注释：Given/When/Then 简述） | MUST |
| 快照测试（Verify）：配置生成物（nginx.conf/Caddyfile）、shim 生成物 | SHOULD |
| **门禁判据必须落在缺陷发生的那一层**：要判"语言包里有没有这个 key"就读语言包本身，不能读解析后的 `StringCatalog.Get`——后者未命中会回退 zh-CN，`!= key` 这类断言对"漏 key"**结构上不可能失败**（本项目已踩两次：见 FLY1503） | MUST |
| 新增/修改门禁后，**先注入一次缺陷证明它会红**，再相信它是绿的（探针自身也要有"红证"记录） | MUST |
| **判绿前必须先确认构建成功**：`dotnet build` 失败后仍用 `--no-build` 跑测试，会跑**旧二进制**并得到全绿（本项目实测：注入式改动编译不过，测试却 6/6 通过） | MUST |

> **FLY1506 实例（2026-12-02 第八批实测）**：为证明"三态塌成一态"会被抓住，往 `PrivilegeDescription` 里注入了一条不可达的 switch 分支——编译报 `CS8510`，但随后的 `dotnet test --no-build` 输出「已通过 6/6」。**测试跑的是上一次的 DLL**。直到修正注入写法、`BUILD=0` 后才看到真正的 2 条红。
>
> 纪律：**先看 `BUILD=0`，再看测试结果**；`--no-build` 只应出现在"刚刚构建成功"的同一批次里。

> **FLY1503 实例（2026-12-01 第七批实测）**：语言包 key 覆盖测试原本写成 `StringCatalog.Get(key, "da-DK") != key`。故意从 `da-DK.json` 删掉一个 key，测试**仍然绿**——因为 `Get` 的回退链把"缺失"翻译成了"中文文案"，断言拿到的是一个合法的非 key 字符串。改为直接读内嵌 JSON 判 key 存在后，删 key 立刻红（`da-DK.json 缺少 key：ui.customer.sudoFieldHint`）。
>
> 同源教训：`StringCatalog` 是**视图**，语言包 JSON 才是**事实源**；拿视图判事实源，等于没判。

---

## 十五、提交与评审规范

| 规则 | 等级 |
| :--- | :--- |
| Conventional Commits：`<type>(<scope>): <subject>`，type=`feat/fix/refactor/test/docs/chore/perf`，scope=模块号或名（如 `feat(A16): package source template`） | MUST |
| 提交粒度：一次提交一个逻辑变更；禁止混合无关改动 | MUST |
| PR 必过门禁：FLY Analyzer 零告警、注释率 ≥50%（变更文件）、类行数合规、dotnet format 无差异、契约测试全绿 | MUST |
| Review 清单含：注释真实性（非凑数）、降级路径完整性（P9）、并发仲裁（P10）、平台分支检查（§10） | MUST |

---

## 十六、工具与 CI 强制清单

| 工具 | 作用 | 门禁 |
| :--- | :--- | :--- |
| `dotnet format --verify-no-changes` | 格式一致性（.editorconfig + 本规范 §3） | CI 失败 |
| 自定义 Analyzer（X7 扩展，FLY 规则族） | §5/§7/§8/§9/§10/§11 全部 Error 级规则 | CI 失败 |
| Roslyn 注释率统计工具 | §4.1 精确统计（Trivia 级） | PR 变更文件 <50% 失败 |
| Roslyn 行数检查（FLY101/102 或独立工具） | §5.1 | CI 失败 |
| `dotnet publish -c Release`（每 RID） | AOT 编译验证（IL2026/IL3050 零警告） | CI 失败 |
| ApiCompat（Microsoft.DotNet.ApiCompat） | 核心 API 兼容（架构 §5.3） | CI 失败 |
| 新依赖评估（§17.4 四问四过 + 依赖白名单） | 新增 NuGet 包触发 AOT 编译验证与清单校验 | CI 失败 |
| Testcontainers 集成测试 | 服务生命周期（阶段验收） | CI 按阶段启用 |

**本地开发自检**：`dotnet build /warnaserror` + 注释率脚本（§4.6）+ FLY Analyzer 即时提示。

---

## 十七、复用优先（P12，v1.1 新增）

### 17.1 核心规则（MUST）

> **实现任何能力前，必须先查找是否已有**：`.NET BCL 内置 → 已引入的 NuGet 依赖 → FlyEnv 工程内部既有实现 → 生态成熟库（须通过 AOT/安全/性能评估）→ 最后才允许自研。**

查找顺序（自上而下，命中即停止，禁止跳过）：

```
① .NET BCL / 运行库        System.* / Microsoft.Extensions.* / System.Text.Json 等
② 已引入的 NuGet 依赖      Directory.Packages.props 中已存在的包（不得重复引入同类库）
③ FlyEnv 工程内部           Core/Application/Infrastructure 既有模块、X7 源生成器、工具类
④ 生态成熟库                NuGet 官方维护库（须满足 §17.4 评估）
⑤ 自研                     以上均无，才允许创建；且须在注释记录「复用调研结论」（FLY1201 依据）
```

### 17.2 高频场景复用对照表（本工程已定选型）

| 场景 | 首选复用（禁止自研） | 依据 |
| :--- | :--- | :--- |
| JSON 序列化 | `System.Text.Json` + 源生成上下文（X7） | 开发文档 C9/A4 |
| 命令执行/进程 | `System.Diagnostics.Process` + `ArgumentList` | I1 |
| 进程树隔离/记账 | .NET 10 `ProcessGroup` / Job Object（CsWin32 源生成） | 架构 §12/§13 |
| 定时/周期任务 | `PeriodicTimer` / `Task.Delay` | §7 FLY1009 |
| 异步流/背压 | `System.Threading.Channels`（`BoundedChannel`） | §7 FLY1008 |
| 不可变快照/CAS | `LayeredSnapshot`（A4 既有实现）+ `Interlocked` | P8 |
| 日志 | Serilog（已引入） | 架构 §2.2 |
| 配置/状态存储 | `SnapshotCenter`（A4）+ Sqlite（I10） | A4/I10 |
| 下载 | `HttpClient` + `SocketsHttpHandler`（I11 传输） | I11 |
| 压缩 | `System.IO.Compression` + SharpCompress（已引入） | I11 |
| 凭据存储 | `CredentialVault`（I4 既有，DPAPI/Keychain/libsecret） | I4 |
| MVVM | CommunityToolkit.Mvvm（已引入） | 架构 §2.2 |
| MCP | 官方 `ModelContextProtocol` SDK（已引入） | X3 |
| 自动更新 | Velopack（已引入） | A8 |
| 加密哈希 | `System.Security.Cryptography`（SHA256/PQC 等） | 安全 |
| 正则 | `System.Text.RegularExpressions`（`[GeneratedRegex]` 源生成，AOT 友好） | AOT |
| 时间 | `TimeProvider` / `System.TimeProvider`（.NET 8+，测试可控） | 通用 |
| 集合并发 | `ConcurrentDictionary` / `ConcurrentQueue` | 通用 |

**禁止自研的等价物**（示例）：手写 Base64/JSON/XML/正则解析、手写 SHA/MD5、手写线程安全队列（用 Channels）、手写重试循环（用 I7 RetryPolicy）、手写版本比较（用 `compare-versions` 已引入能力/`Version`）。

### 17.3 工程内部复用（P7 延伸）

- 同一能力**只实现一次**：工具方法归入对应 Infrastructure 模块，**禁止**模块间复制粘贴实现（FLY1202）。
- 新增能力前先查 `FlyEnv.Core / FlyEnv.Infrastructure` 是否已有等价实现；已有则直接注入引用（P11 最少知识：经 DI 获取，不 static 直取）。
- 领域术语/常量复用 `ModuleFlag`、`ErrorCode`、`SnapshotHandle` 等既有类型，禁止另起新类型表达同一概念。

### 17.4 新引入生态依赖的评估流程（MUST，四问四过）

引入任何新 NuGet 包前必须完成评估并在 PR 描述记录：

| 问 | 通过标准 |
| :--- | :--- |
| ① 必要性 | 确认 BCL/已引入依赖/工程内部均无等价能力（§17.1 ①–③ 已排查） |
| ② 兼容性 | `IsAotCompatible` 或社区已验证 AOT；**禁止**反射/Emit/动态加载类库（§11） |
| ③ 安全与许可 | 维护活跃、许可证与本工程兼容（MIT/Apache 等）、无已知高危漏洞 |
| ④ 体积与性能 | 增量体积符合性能预算（§架构4.4）；无运行时显著开销 |

未通过任一项 → 回到 §17.1 ④ 换选型，或走自研（⑤）并记录理由。

### 17.5 规则与门禁

| 规则 | 检查 | 严重级 |
| :--- | :--- | :--- |
| FLY1201 | 检测到与 BCL/既有依赖能力等价的手写实现（如手写 Base64/JSON/正则/重试循环等已知清单） | Error（可自动化的清单项）/ Warning（其余 Review 判定） |
| FLY1202 | 跨模块重复实现检测（同形态代码块 > 阈值，Roslyn 相似度分析） | Warning（Review 必查，PR 门禁） |

- **Review 必查**：PR 中每个「新增类/新增 NuGet 包」须自证已走 §17.1 查找顺序（在 PR 描述或代码注释记录调研结论，同时满足 §4 注释要求）。
- CI：新 NuGet 包加入时触发 §17.4 评估清单校验（依赖白名单 + AOT 编译验证）。

---

## 十八、界面主题色与视觉回归（v1.3 新增）

来源：2026-12-01 第五批引入截图基线门禁后，深色形态一次照出 3 处「语义色只在构造期快照」的缺陷（最严重的一处让侧栏选中行的模块名在深色下完全隐形）。这些缺陷编译通过、单测通过、浅色截图也正常，只有**深色形态 + 像素比对**能照到。

| 规则 | 等级 | FLY |
| :--- | :--- | :--- |
| 命令式构建的控件，语义色（`UiTheme.X`）**不得只在构造期赋值**：要么用 `DynamicResource Brush.*` 绑定，要么纳入 `UiThemeScope` 回调同步刷新 | MUST | FLY1501 |
| 承载文字的彩色徽章/标签，**底色与文字色必须成对定义**（`Brush.BadgeXxxBackground` + `Brush.BadgeXxxText`）；禁止拿语义色当底再压白字——深色语义色是为「在深底上可见」而调亮的，白字压上去只有 2.0:1 | MUST | FLY1502 |
| 徽章/标签配色须过 WCAG AA（小字 4.5:1），且**两种主题各自核算**；色值改动由 `ThemeBadgeContrastTests` 兜底，不靠肉眼 | MUST | FLY1502 |
| `UiThemeScope` 的订阅放在被刷新的子控件**构造之后**（回调要访问它们，早订阅只有空引用风险） | MUST | — |
| 主题相关改动必须在**深色形态**下留下截图证据；「浅色正常」不构成深色正常的证据 | MUST | — |
| 提交 UI 改动前跑 `tools/ui-visual-gate.sh`；出现差异须人工确认是预期改动后才 `--update`，禁止为过门禁调高阈值 | MUST | — |
| 基线 `tools/FlyEnv.Ui.Shots/baseline/` 随代码提交；新增页面/形态必须同步补基线（缺基线判红） | MUST | — |
| 「两段式」面板用比例分配（`Grid RowDefinitions="Auto,3*,2*"`），禁止固定像素封顶——`MaxHeight=250` 只在设计尺寸（1080×680）成立，到 760×520 就把另一半压到不可用 | SHOULD | — |
| 会渲染进界面的环境值（临时目录路径、当前时间）在截图前必须钉死（固定目录 + 注入时钟），否则基线永远红 | MUST | — |
| 会渲染进界面的字符串**不得依赖源文件行尾**：C# 原始字符串字面量保留源码行尾，任何一次"把 LF 改成 CRLF"的脚本改写都会改变界面内容；夹具写盘前统一 `Replace("\r\n", "\n")` | MUST | FLY1504 |
| **条件渲染的元素（空态占位、徽章、状态灯）必须有截图证据**：`IsVisible=true` + 非空 `Bounds` 不等于"用户看得见"——空 `ListBox` 的白底会盖住叠放的占位，父容器塌陷会把占位裁掉。判"看得见"只能数像素 | MUST | FLY1505 |
| **XAML 里不得硬编码用户可见文案**：一律 `{x:Static ui:UiStrings.Xxx}`；新增 key 必须同时写进 31 个 `Lang/*.json`（不得只加 zh-CN，否则非中文用户会看到中文或 key 直出） | MUST | FLY1507 |
| **页面骨架统一**：页面根容器用 `Classes="page"`（20px 外边距）、主标题用 `Classes="page-title"`、内容块用 `Classes="card"`。禁止各页各写 `Margin="12"` / `FontSize="18" FontWeight="Bold"` —— 同一层级的标题在 16 个页面里出现 4 种字号，是"看起来不专业"的主要来源 | MUST | FLY1508 |
| **可见性/布局判据不得依赖字符串参数**：`IsVisible="{Binding X, Converter={StaticResource C}, ConverterParameter=invert}"` 这类写法里，参数拼错**不报错**——转换器只认 `not`，于是 `invert` 走默认分支，列表与空态两个分支同时 `false`，整页空白。判据用 ViewModel 布尔属性 + `{Binding !X}` | MUST | FLY1509 |
| **主导航顺序要保证"当前页在首屏可视范围内"**：全局页（总览/设置/诊断/关于）置于模块清单之前；默认着陆页本身就在全局页里，放到 71 个模块之后会出现"侧边栏看不到自己正停在哪一页" | MUST | FLY1509 |
| **"我在哪"只能有一个事实源**：导航高亮（侧边栏/页签/面包屑）只认导航的当前页 Id。禁止再用 `ModuleItem.IsSelected`（它表示"页面展示的是谁"，离开后仍为真）之类**生命周期更长**的状态参与高亮——两个源必然在某次切换后同时为真，界面上就是两处高亮。折叠态实测到两条 3px 激活条即此 | MUST | FLY1510 |
| **极限形态必须有基线**：布局余量 < 8px 的形态（折叠 64px 侧边栏、最小窗口、超长文案）必须单独出图。可用宽度 48px 里塞"激活条 3 + 间距 7 + 底块 24 + 内边距 14 = 48"，余量为 0，任何新增元素都会溢出并让居中元素偏移——这类问题在常规宽度下永远看不到 | MUST | FLY1510 |
| **状态标记的像素证据必须让目标元素真的进入视口**：虚拟化列表只实例化视口内的行，不滚动到目标行，"标记画出来了"就没有证据（拍出来的图里只有状态栏那句计数，行内是空的）。且这类取证会把 `ScrollViewer` 偏移与 extent 估算留在列表上（实测多滚一次：深色主窗口差 6 像素拇指长度、深色折叠态整列图标偏移），所以**必须排在其他基线截图之后**；取证完再把判据置 `false` 复跑，确认只有那两张变红 | MUST | FLY1511 |
| **图标一律矢量或派生标记，禁止 emoji**：emoji 由系统字体决定字形与配色（Windows 上是彩色 Segoe UI Emoji），不随主题变色、跨机器/跨 DPI 不一致，且会让视觉基线不可复现。导航图标用 16 网格中心线 `<Path>`（描边）；模块图标用显示名派生的 1–2 字符标记 | MUST | — |
| **`TextBlock` 居中一律 `HorizontalAlignment="Stretch"` + `TextAlignment="Center"`**，禁止只写 `HorizontalAlignment="Center"`：后者在 headless + Skia 下会出现"有 bounds、只画出边缘几个像素"（诊断页「暂无告警」与侧边栏标记块各踩一次，见 FLY1505） | MUST | FLY1505 |
| **主导航（侧边栏）只允许一个滚动区**：模块分组与全局页放进同一个虚拟化列表，用分隔线分区；禁止"上下两段各自滚动 + 按比例抢高度"——窄窗口下必然把其中一段压到只剩几行 | SHOULD | — |

**反例（本轮真实修掉的）**：

```csharp
// ✗ 构造期快照：切主题后这片文字还是浅色的深灰，深色底上等于隐形
_name.Foreground = UiTheme.TextPrimary;

// ✓ 纳入主题回调
_theme = new UiThemeScope(() => _name.Foreground = UiTheme.TextPrimary);

// ✓ 或交给资源系统（无需订阅、无需 Dispose）
title.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.TextPrimary"));
```

**徽章色反例（FLY1502，2026-12-01 实测）**：

```csharp
// ✗ 语义色当底 + 恒白字：深色 Success #3ECF8E 上白字只有 2.0:1，Info #4D9FFF 上 2.7:1
_border.Background = UiTheme.Success;
_text.Foreground = UiTheme.BadgeText;

// ✓ 成对取：深色=暗底(主色压暗22%)+提亮字(主色+35%)，实测 5.3–6.2:1；浅色=加深实色底+白字
_border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Brush.BadgeSuccessBackground"));
_text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.BadgeSuccessText"));
```

**运行态标记取证反例（FLY1511，2026-12-03 实测）**：

```csharp
// ✗ 只拨开关不滚动：nginx 在几十行之下，虚拟化列表压根没实例化它那一行。
//   截出来的图里侧边栏是干净的——只有一个状态栏"1 运行中"在替它作证。
SetRunning(true);
Add("main-window-running", Light, main);

// ✓ 先让目标行进入视口，再拍；并且把这一组放在所有主窗口截图之后（滚动会留残差）
SetRunning(true);
list.ScrollIntoView(rows.First(r => r.Module?.Flag == ModuleFlags.Nginx));
Add("main-window-running", Light, main);
```

---

## 十九、外部程序包的路径与时序约束（v1.4 新增，2026-12-03）

> 背景：本轮把 nginx / php / mysql / phpMyAdmin 四件真实跑通（下载 → 解压 → 初始化 → 启动 → 站点可访问 → 可登录），
> 踩到的坑**全部来自「我们以为第三方程序会怎么读它自己的配置」这个假设**。以下三条都是实测结论，不是推测。

| 规则 | 级别 | 编号 |
| :--- | :--- | :--- |
| **含非 ASCII 字符的安装路径，外部二进制可能静默失败**：Windows 版 `mysqld` 在 `G:\学习demo\…` 下会截断自身路径，导致 `basedir` 落到盘符根（实测 `Can't find error-message file 'G:\share\english\errmsg.sys'`、`Failed to set datadir to 'G:\data\'`），且**初始化失败仍返回退出码 0**。凡是要 spawn 第三方服务进程的启动前置准备器，必须先判断 `InstallRoot` 是否含非 ASCII 字符，命中就**如实失败**并给出可操作文案（改 `--runpath`），而不是让它带着半个路径跑起来再报一堆看不懂的错 | MUST | FLY1601 |
| **给第三方程序写配置，必须按它的真实解析器边界来**：① `my.ini` 里**不写任何绝对路径**（写相对名如 `log-error=flyenv-err.log`，让程序用自身 exe 推导）；② 文件**不能带 BOM**（`mysqld` 见 BOM 直接 `Found option without preceding group`，且仍可能返回 0）；③ `init-file` **不能写进 `my.ini`**——`--initialize` 阶段同样会读它，那时文件还不存在（`Failed to open the bootstrap file`）。参数化的放在平台档案的 `startArguments` 里 | MUST | FLY1602 |
| **「初始化是否成功」的判据只能用产物，不能用退出码**：`mysqld --initialize` 在选项解析失败时也可能 exit=0（实测 8.4.13.1）。判据取 `data/mysql/` 目录是否成形（`MysqlConfigBootstrapper.IsInitialized`）。同类推论：对外部命令的「成功」定义一律落到可观测产物或协议响应上 | MUST | FLY1603 |
| **幂等注入要覆盖「上一处」的残留，不能只判断「当前值是否存在」**：nginx 主配置的 vhost `include` 行随 runpath 变。只判断「当前目录的行在不在」会在换 runpath 后追加第二行，于是同时加载两处站点（重复 `server_name`），旧目录被删后 `nginx -t` 直接红。判据应是「**形状为本项目写入**（`<…>/vhost/nginx/*.conf`）的行**至多一行**，且指向当前目录」——形状之外的行一律不动，避免误删用户自建 include | MUST | FLY1604 |
| **改完第三方服务配置，用「重启」而不是「reload」，且不许拿退出码当生效证据**：Windows 版 nginx 的 `-s reload` 只给 master 发信号，新 worker 起不来时 `error.log` 只留一行 `worker process … exited with code 5`，而 **`nginx -s reload` 返回 0**。实测：站点改端口后 CLI 报成功、conf 里已写 `listen 8081`，但 `netstat` 没有 8081、`curl` 连不上——「命令成功 = 配置生效」是假等式。**正确做法：只要服务在跑就 `Stop`+`Start` 整重启**（`WebServerGateway.ApplyConfigAsync` → `ILifecycleCoordinator.RestartAsync`）。也不要改用「端口探针猜」：改域名/改根目录根本无端口可探，探针只会把"猜对了"当成"验证过了" | MUST | FLY1605 |
| **夹具的临时目录/合成目录必须可复位**：①任何建临时目录/文件的测试类实现 `IDisposable` 并在 `Dispose` 删除（连 `.bak`/`.tmp`/`.lock` 伴生文件一起），否则一次全量测试就在 `%TEMP%` 里留几百个目录；②截图夹具用**固定名**工作目录时，每轮开始必须**清空重建**自己要用的子树——实测 `modules/php/8.4.28` 上一轮建过没清，第二次运行"php 未安装"的用例照样显示六个页签，截图与预期完全相反（用例自欺） | MUST | FLY1606 |
| **输入归一只能丢弃「确定无意义」的部分，不能替用户改语义**：用户在域名框里粘 `http://demo.test:8080/` 时，丢协议头、丢路径/userinfo 是安全的（那些字节不可能属于域名）；但 `a/b` 这种**没带协议头**的输入不能「截断成 a」——他要建的是哪个站点只有他自己知道，静默改写等于建了一个他没要的站点。正确做法：问号/斜杠只在**确实出现过协议头**时才当分隔符，其余原样交给校验器如实报「域名无效」 | MUST | FLY1607 |
| **第三方程序配置里引用的目录，必须由「写配置的一方」先创建**：nginx 的 `access_log "…/logs/x.log"` 指向不存在的目录时**不是警告而是拒绝启动**——实测（2026-12-08）把 `vhost/logs` 改名挪走后 `service start nginx` 报「启动后立即退出（存活自检未通过）」，目录补回来立刻能起。所以 `RenderConf` 落 conf 之前必须 `CreateDirectory(logDir)`；不能指望「目录迟早会有」。同类：任何 conf/ini 里写死的路径，创建责任归写入方 | MUST | FLY1608 |
| **视觉基线与界面改动必须同批提交**：样式表里把 `Padding 13,6 → 14,7`、页面边距 `20 → 22` 这类「加一档呼吸感」的改动，会让每个字形重新抗锯齿 → **全部 40 张基线一起红**。等到下一次跑门禁时，红的是「全部」，没人能从那 40 张里分离出真正该看的那 1 张（本轮实测：40/40 红，把两处样式回退到 HEAD 后立刻 38/40 变绿）。判据：**改 UI 的提交里必须带上 `--update` 重拍的基线**；门禁报「全红」时，第一件事是查基线是否落后于界面，而不是重装渲染栈 | MUST | FLY1609 |
| **门禁的"比较集合"必须双向闭合**：像素门禁只遍历**本次渲染出的场景**，因此「有截图、无基线」= 该图**从未被比对**；「有基线、无截图」也不必然报红（取决于实现）。实测到过的两个漏洞：①`out/screenshots/` 里留着上一轮的 `sidebar-scrollbar-zoom.png`（该场景早已从工具里删除），目录里 41 张图、基线 40 张，门禁却报 **40/40 全绿**——张数对不上就是"有一张没被看过"的信号；②场景改名后旧基线残留会让门禁永远挂在幽灵页上。判据：**目录张数与场景数必须相等**，两侧都要有"删除过期产物"的动作（基线侧 `WriteBaseline`、输出侧 `PruneStaleOutputs`），且清理要有安全边界（OutDir 与 BaselineDir 同路径时不删，否则等于替用户删基线） | MUST | FLY1610 |

**反例（本轮真实踩到并修掉的）**：

```ini
# ✗ my.ini：绝对路径 + init-file，两个都会炸
[mysqld]
basedir=G:/学习demo/CSharpDemo/FlyEnvDotnet/out/e2e/modules/mysql/8.4.13.1
datadir=G:/学习demo/CSharpDemo/FlyEnvDotnet/out/e2e/modules/mysql/8.4.13.1/data
init-file=data/flyenv-init.sql

# ✓ 只写与机器无关的三项；init-file 交给 PlatformProfile.startArguments
[mysqld]
port=3306
character-set-server=utf8mb4
log-error=flyenv-err.log
```

```csharp
// ✗ 归咎于退出码：初始化其实已经失败，但 exit=0，于是被当成成功继续往下走
if (result.ExitCode != 0) return Fail(...);

// ✓ 判据落到产物上（FLY1603）
if (result.ExitCode != 0 || !MysqlConfigBootstrapper.IsInitialized(context.InstallRoot)) return Fail(...);
```

```csharp
// ✗ 只判断「当前目录的 include 在不在」→ 换 runpath 后 main conf 里留下两行
if (ContainsInclude(confText, dir)) return (confText, Outcome.AlreadyPresent);

// ✓ 先把指向别处的同形状旧行删掉，再判断（FLY1604）
var (stripped, removed) = RemoveForeignVhostIncludes(confText, dir);
```

---

## 附录 A：FLY 规则编号总表

| 编号 | 规则 | 编号 | 规则 |
| :--- | :--- | :--- | :--- |
| FLY101 | 类型体 >400 行 | FLY1001 | `.Result/.Wait()` |
| FLY102 | 方法体 >80 行 | FLY1002 | 裸 `Thread` |
| FLY103 | 圈复杂度 >15 | FLY1003 | 未登记 `Task.Run` |
| FLY104 | 参数 >6 | FLY1004 | `async void` |
| FLY105 | 嵌套 >4 | FLY1005 | 缺 `CancellationToken` |
| FLY201 | 核心加业务分支 | FLY1006 | 吞 `OperationCanceledException` |
| FLY301 | 注释率 <50%（变更文件） | FLY1007 | `lock` 跨 `await` |
| FLY401 | 上帝接口 | FLY1008 | 无界队列 |
| FLY501 | Core 违规引用 | FLY1009 | `Timer` 回调重入 |
| FLY502 | 非构造器注入 | FLY1010 | 未用 `GlobalFileLock` |
| FLY601 | 继承深度 >2 | FLY1101 | 直接持有兄弟服务 |
| FLY701 | 手写平行清单 | FLY1201 | 与 BCL/既有能力等价的手写实现（§17.5） |
| FLY801 | 公开可变集合 | FLY1202 | 跨模块重复实现（Review 级，§17.5） |
| FLY1301 | 无调用方的抽象/配置/扩展点（Review 级，§2.1） | FLY1401 | 同一能力多条调用链或重复中转（Review 级，§2.1） |
| FLY901 | 空 catch | FLY-RED-1 | `Assembly.Load/Reflection.Emit/dynamic` |
| FLY1501 | 命令式控件的语义色只在构造期快照（§18） | FLY-RED-2 | 反射 JSON / Newtonsoft |
| FLY1502 | 徽章底/字未成对定义，白字压在亮语义色上（§18） | FLY-RED-3 | `DllImport` |
| FLY1503 | 门禁判据落在"解析后的视图"而非事实源，导致永绿（§14） | FLY-RED-4 | shell 字符串拼接执行 |
| FLY1504 | 渲染进界面的字符串随源文件行尾漂移（夹具未归一 LF，§18） | FLY1506 | 构建失败后仍用 `--no-build` 的结果判绿（§14） |
| FLY1505 | 条件渲染元素只有"属性正确"没有"像素证据"，实际不可见（§18） | | |
| FLY1507 | XAML 硬编码用户可见文案 / 新 key 未进全部语言包（§18） | | |
| FLY1508 | 页面骨架未统一（各页自写 margin/字号，§18） | | |
| FLY1509 | 可见性判据依赖 `ConverterParameter` 字符串，拼错后两分支同时 false、整页空白；主导航把当前页推到首屏之外（§18） | | |
| FLY1510 | 导航高亮存在多个事实源（离开页面后旧源仍为真 → 两处同时高亮）；布局余量 < 8px 的极限形态没有基线覆盖（§18） | | |
| FLY1511 | 状态标记的取证没让目标行进入视口（虚拟化列表），或滚动残差污染了其他基线（§18） | | |
| FLY1601 | 外部二进制装在非 ASCII 路径下，启动前置准备器未拦截（§19） | FLY1603 | 把退出码当「初始化成功」判据（§19） |
| FLY1602 | 给第三方程序写的配置违反其解析器边界：绝对路径 / BOM / `init-file` 时序（§19） | FLY1604 | 幂等注入只判断当前值，留下上一处运行目录的残留行（§19） |
| FLY1605 | 改完服务配置用 reload 并拿退出码当"已生效"（Windows nginx reload 返回 0 但不生效，§19） | FLY1606 | 夹具临时目录只建不删 / 固定名合成目录不复位，导致残留累积与用例自欺（§19、清理契约 §3） |
| FLY1607 | 输入归一越权：把 `a/b` 静默截断成 `a`，替用户建了个他没要的站点（§19） | FLY1608 | conf/ini 引用不存在的目录，写配置的一方不负责创建（nginx `access_log` 缺目录 = 拒绝启动，§19） |
| FLY1609 | 改了样式不重拍基线，下一次门禁以「40/40 全红」的形式报到（无法定位，§19、§18） | |
| FLY1610 | 像素门禁的比较集合不闭合：输出目录里的旧截图从不清理，「41 张截图 / 40 张基线」仍报全绿——那张图其实没被看过（§19） | | |

## 附录 B：达标样例与反例

| 反例（禁止） | 正例（要求） |
| :--- | :--- |
| `// 定义 i` | `// 决策：合并取首个命中——自定义源可能仅提供子集（P9 降级链）` |
| `catch (Exception) { }` | `catch (Exception ex) { _logger.Warn(...); return Fallback(...); }` |
| `var x = container.GetService<IPackageSource>();` | 构造器注入 `ctor(IPackageSource source)` |
| `if (OperatingSystem.IsWindows()) { ... }` 散落 | 读 `_platformInfo.Capabilities` 或 `PlatformProfile` |
| 手写 Base64/JSON/正则/重试循环（§17.2 禁止清单） | 复用 `System.Text.Json` / `[GeneratedRegex]` / `I7 RetryPolicy` |

---

*本规范 v1.1 评审通过后，FLY 规则族（含 P12 复用优先 FLY1201/1202）随 X7 一并实现并在各阶段 CI 门禁启用。*
