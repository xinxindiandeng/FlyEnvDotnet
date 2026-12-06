# FlyEnv.NET 程序架构重构优化报告

> 评审基线：2026-11-29　｜　参考对象：`demo/FlyEnv`（Vue3 原版）与当前 `src`
> 范围：模块模型、运行态归属、UI 组合、i18n、测试安全网。不涉及视觉细节与安装器内部实现。

## 一、结论

分层与微内核方向是对的：Core 契约、Application 编排、Infrastructure 适配、Modules 实现、Ui 外壳、Hosts 宿主职责清楚，源生成器替代了 demo 的 if-else 分发，AOT 约束也落到了生成期。当前架构的主要矛盾不在"层"，而在两个概念没有收敛：

1. **"一个模块"被拆成了 5～6 处声明**：特性、`ModuleFlags` 常量、`PlatformProfile.json`、契约测试、UI 图标表、UI 文案。
2. **"一个模块的运行态"没有唯一所有者**：侧栏、模块页、总览、启动组、顶部工具栏各自解析版本、各自调启停、各自拼错误文案。

demo 的做法恰好相反：每个模块一份 `Module.ts` 声明（含排序/图标/是否服务）+ 一份 `AsideSetup` 运行态（`currentVersion/serviceRunning/groupDo/switchChange`）。本轮重构应把这两点学过来，而不是继续加抽象。

Top 5 问题：

- P0-1 描述符元数据只生成一半：16/37 个模块显示名错误，正确值其实已在 profile 里。
- P0-2 启停逻辑 5 处重复，页面切走即销毁，状态靠事件广播补丁。
- P0-3 `IsService` 双轨定义：侧栏开关与"全部启动"口径不一致，`Other` 类模块被漏掉。
- P1-1 页面/模块两套元数据，扩展页过滤两遍，侧栏顺序与 demo 不一致。
- P1-5 契约测试实测 16 个红灯，"新增模块不改 UI"的安全网目前不可用。

## 二、demo 的架构事实（作为基准）

- **模块 = 3 个文件**：`Module.ts`（声明）+ `Index.vue`（模块页）+ `aside.vue`（侧栏注入）。`demo/FlyEnv/src/render/core/App.ts#L3-L13` 用 `import.meta.glob('@/components/*/Module.ts')` 自动发现，按 `asideIndex` 排序。
- **声明字段齐全**：`label/icon/index/aside/asideIndex/isService/isTray/platform`，见 `demo/FlyEnv/src/render/core/type.ts#L138-L174`。新增模块不需要改任何全局列表。
- **运行态单点**：每个 flag 一份 `AppModuleTab`（`demo/FlyEnv/src/render/core/Module.ts#L7-L27`）与一份 `AsideSetup`（`demo/FlyEnv/src/render/core/ASide.ts#L22-L118`），内部提供 `currentVersion/serviceDisabled/serviceRunning/groupDo/switchChange`；侧栏和模块页读同一份。
- **模块页自组合页签**：通用页签 + 模块自己的配置/日志组件，见 `demo/FlyEnv/src/render/components/Nginx/Index.vue`，不需要中央注册表登记独特页签。
- **i18n 是数据**：`demo/FlyEnv/src/lang` 下 9 个语言包。

**该学**：声明式清单、显式排序、运行态单点、模块页自组合。
**不该学**：demo 的全局 reactive 单例在 .NET 里会变成静态可变状态，应改为可注入、可测试的 store；demo 的 `BaseManager` 分发链已被源生成器替代，不要回退。

## 三、当前架构快照

```
[ServiceModule] --源生成--> ModuleDescriptor --注册--> ModuleCatalog
                                   |
                          PageRegistrar.Build
                                   |
                          PageRegistry --> Sidebar / NavigationService
                                   |
              ModulePage --> ModuleView（通用 5 页签 + 扩展页签）
                                   |
        PackageManager / LifecycleCoordinator / IPackageStore / IEventBus
```

现状规模：12 个 src 项目 + 5 个测试项目；src 约 20.5k 行、tests 约 9.8k 行；37 个模块。分层本身没有明显越界，问题集中在"元数据来源"和"状态归属"。

## 四、问题清单

### P0-1 描述符元数据是"半成品"，UI 又被硬编码兜底

**现象**
- 生成器只输出 `Flag/Category/Platforms/ImplementationType` 四个字段（[ModuleCatalogGenerator.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.SourceGenerators/ModuleCatalogGenerator.cs#L140-L149)）。
- 因此 `DisplayName/Icon/IsService` 永远停在默认值（[ModuleDescriptor.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Core/ModuleContracts/ModuleDescriptor.cs#L23-L30)）。
- UI 退回"flag 首字母大写"（[ModuleUiMeta.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ModuleUiMeta.cs#L66-L88)），实测 16/37 个名字错误：`dotnet → Dotnet`、`postgresql → Postgresql`、`frpc → Frpc`、`golang → Golang`、`mariadb → Mariadb`、`pureftpd → Pureftpd`、`rabbitmq → Rabbitmq`、`meilisearch → Meilisearch`、`emqx → Emqx`……
- 正确值其实早就在每个 `PlatformProfile.json` 的 `module.displayName` 里（[PlatformProfile.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Core/PlatformProfiles/PlatformProfile.cs#L24-L35)），但没有任何代码读取它。
- 图标另有 25 条硬编码 `FlagIcons`（[ModuleUiMeta.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ModuleUiMeta.cs#L35-L64)）；新增模块想有专属图标必须改 UI 代码，与 P8 §3.3"新增模块不改 UI"直接冲突。

**根因**：编译期生成器与运行期 profile 各拿一半数据，UI 用第三张硬编码表补洞。

**改法（最小）**
- 生成器从 `PlatformProfile.json`（作为 `AdditionalFiles`）读取 `module.displayName`，或给 `[ServiceModule]` 增加可选 `displayName/icon/isService/order` 参数；二选一，不要两边都写。
- `PageRegistrar` 只认 descriptor；`FlagIcons` 只保留无法从 profile 得到的 emoji 兜底，不再承担"新模块必改"的职责。

**验收**：16 个错误名归零；新增 1 个模块只改 2 个文件（模块类 + profile）。

### P0-2 模块运行态没有单一所有者，启停逻辑 5 份

**现象**
- 同一段"解析最新已安装版本 → 调 `ILifecycleCoordinator` → 拼失败文案"分别出现在：
  - [ModuleItem.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ModuleItem.cs#L112-L125)（侧栏开关）
  - [ServiceManagementViewModel.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ServiceManagementViewModel.cs#L110-L120)（模块页）
  - [ShellViewModel.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ShellViewModel.cs#L114-L135)（顶部"全部启动"）
  - [ServiceOverviewViewModel.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ServiceOverviewViewModel.cs#L143-L165)（总览"全部启动"，与 Shell 几乎逐行重复）
  - [StartupGroupViewModel.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/StartupGroupViewModel.cs#L91)（启动组）
- 导航是"切走即销毁"（[NavigationService.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Navigation/NavigationService.cs#L45-L54)），模块页 tab、滚动、日志状态不保留。

**后果**：状态同步只能靠 `IEventBus` 广播补丁；同一个模块在侧栏、总览、模块页之间可能短暂不一致；任何一处修文案/修版本解析都要改 4～5 个文件。

**demo 对照**：`AsideSetup` 一份 + `AppModuleTab` 一份，见 [ASide.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/ASide.ts#L47-L117)、[Module.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/Module.ts#L7-L27)。

**改法（最小）**
- 在 Ui 层加一个薄 `ModuleRuntimeStore`：按 flag 缓存 `CurrentVersion/IsRunning/IsBusy/LastError/InstalledCount`，内部只调 `ILifecycleCoordinator` 与 `IPackageStore`；5 处 VM 改为读同一份并订阅变更。
- `RunAllAsync` 收进 store，"全部启动"两处只做调用与展示。
- `NavigationService` 增加按 `PageDescriptor.Id` 的缓存（最近 N 页）或至少把 tab index 持久化，避免用户切页丢状态。

**验收**：`grep StartAsync` 只剩 store + 2 个入口；一次启停后侧栏/总览/模块页显示一致；切回模块页 tab 不丢。

### P0-3 `IsService` 双轨定义，"全部启动"漏模块

**现象**
- descriptor 的 `IsService` 默认 `true` 且生成器从不赋值（[ModuleDescriptor.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Core/ModuleContracts/ModuleDescriptor.cs#L29-L30)），侧栏据此显示开关（[ModuleItem.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ModuleItem.cs#L39)）。
- 但 `LifecycleFlags()` 又按 `Category` 白名单过滤（[ModuleCatalog.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Application/Registry/ModuleCatalog.cs#L92-L120)），`Other` 不在白名单。
- 结果：`emqx`、`tomcat`（`ModuleCategory.Other`）侧栏有开关，却不会被"全部启动/启动组"纳入；两个口径必然漂移。

**改法（最小）**：`IsService` 由 `[ServiceModule]` 显式声明（或从 profile 推导），`LifecycleFlags()` 只读 `descriptor.IsService`，删除 `IsLifecycle` 分类表。

**验收**：开关集合 == 生命周期集合；契约测试加一条断言锁死。

### P1-1 两套元数据模型、扩展页过滤两遍、排序与 demo 不一致

**现象**
- `PageDescriptor` 复制了 `ModuleDescriptor` 的 `Category/Flag/IsService`（[PageRegistrar.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Composition/PageRegistrar.cs#L86-L100)），侧栏却又直接用 `vm.Groups`（[SidebarRegion.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Shell/SidebarRegion.cs#L45-L47)）。
- `ModulePage` 先过滤扩展页（[ModulePage.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Pages/Modules/ModulePage.cs#L34-L47)），`ModuleView` 再按同样条件过滤一遍（[ModuleView.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Views/ModuleView.cs#L76-L91)）。
- `PageRegistry` 用 `Dictionary.Values` 返回（[PageRegistry.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Navigation/PageRegistry.cs#L37-L47)），全局菜单顺序依赖实现细节；模块顺序是"分类枚举序 + 名字序"（[MainViewModel.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/MainViewModel.cs#L44-L51)），而 demo 用显式 `asideIndex`（[App.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/App.ts#L11-L13)），导致 `Console` 类排在最前，与 demo 不同。

**改法（最小）**：`PageDescriptor` 收敛为导航三要素（Id/Title/Icon/Group/Factory）；模块页直接从 descriptor 生成；扩展过滤只保留 `ModulePage` 一处；给 descriptor 增加显式 `Order`（可来自 profile 或特性）。

**验收**：侧栏顺序与 demo 对齐且可配置；扩展页只过滤一次；`PageDescriptor` 不再持有服务语义字段。

### P1-2 组合根用属性袋做服务定位

**现象**
- [Program.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Hosts.Desktop/Program.cs#L104-L127) 给 `App` 逐个赋 18 个依赖；`App` 成为可变属性袋。
- `PageRegistrar.Build` 有 16 个参数（[PageRegistrar.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Composition/PageRegistrar.cs#L23-L39)）；[DesktopBootstrapper.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Hosts.Desktop/DesktopBootstrapper.cs) 337 行。
- 新增一个全局页要同时改 App、Program、PageRegistrar 三处，且 UI 组合无法单测。

**改法（不引容器）**：用一个只读聚合对象（如 `AppContext`）承载现有实例，`App` 只接 1 个参数，`PageRegistrar.Build(AppContext)`。这是去参数化，不是新增框架。

**验收**：`App` 可设属性 18 → 1；新增全局页只改 PageRegistrar。

### P1-3 i18n 只有接缝，没有语言包与切换

**现象**
- `StringCatalog` 已支持 culture，但生产只注册 `zh-CN`（[StringCatalog.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Core/Localization/StringCatalog.cs#L20-L54)、[UiStrings.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/UiStrings.cs#L20-L60)）；设置页没有语言项。
- `UiStrings` 196 行 + `UiStrings.P8` 392 行，后者已贴 400 行红线；新增语言只能复制常量。
- 菜单还复用了按钮 key：[PageRegistrar.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Composition/PageRegistrar.cs#L69-L78) 中"日志中心"用 `LogBtnRefresh`、"检查更新"用 `UpdateBtnCheck`，语义错位。
- demo 是 9 个语言包的数据驱动。

**改法（最小）**：zh-CN 字典原样抽成嵌入 JSON（key 不变），启动时按 culture 注册；设置页增加语言下拉；修正错用 key。后续语言只加 JSON，不改 C#。

**验收**：切到第二语言后主壳/菜单/模块页无 key 直出；`UiStrings*.cs` 不再承载正文。

### P1-4 平台事实源仍有两套

**现象**：`PlatformProfile.json` 已声明 `category/displayName/startTemplate/ports/binLayout`，`[ServiceModule]` 又声明 `category/platforms`，模块类里还有平台分支（[NginxModule.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Modules/Nginx/NginxModule.cs#L32-L36)）。同一个"平台差异"分散三处，改一处漏两处。

**改法（已完成）**：profile 作为平台/启动事实源；`[ServiceModule]` 删除 `platforms` 参数与属性，只保留 `flag/category` 及 UI 命名参数供编译期注册；`ModuleDescriptor.Platforms` 同步删除，`IModuleRegistry.Resolve` 收敛为按 flag 解析（平台兼容性在启动时由 profile 平台节判定）；模块类只保留无法配置的路径约定。契约测试新增 profile↔特性一致性断言：`module.app == flag`、`module.category == Category`、同一 flag 档案唯一。

**验收**：新增模块的平台差异只改 profile；两边不一致时契约测试失败。

### P1-5 测试在跨项目并行下不稳定，安全网不可信

**实测**
- 解决方案级并行运行：总计 467，出现 16～19 个非确定性失败，集中在离线安装端到端（`Expected versions {empty} ...`、`未找到可安装版本：adguardhome-0.107.52`），[FrpsModuleContractTests.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/tests/FlyEnv.ContractTests/Modules/FrpsModuleContractTests.cs#L37-L45) 可复现。
- 按项目单独运行：Core 38、Infrastructure 86、Application 136、Ui 42、Contract 165，**全部通过**。

**根因（2026-11-29 已定位，非共享目录/固定端口）**
1. 跨项目：Ui 测试 `PhpExtensionViewModelTests` 在 finally 误调 `DeleteRoot(Path.GetTempPath())`，会递归清理整个 `%TEMP%`；解决方案级并行时删掉 ContractTests 离线夹具 `%TEMP%\flyenv-ct-*` 下的 zip，触发 `Expected versions {empty}` / `未找到可安装版本`。
2. 单项目：`ProtocolProbesTests.Http_GarbageReply_IsUnhealthy` 的脚本服务端只读 1 字节请求就写应答并关闭，未读入站数据使 Windows 发 RST、丢弃已写应答，客户端读到「远程主机强迫关闭」而非 `unexpected reply`。

**改法（已完成）**：删除误删 `%TEMP%` 的 finally；HTTP 探活脚本新增 `DrainRequestAsync`，读完请求头再应答/关闭（三处 HTTP 脚本同步）。不需要 CI 串行兜底；37 份近同构契约测试参数化属可读性优化、与稳定性无关，按 P13/YAGNI 暂不做。

**验收**：解决方案级 `dotnet test` 稳定全绿；新增模块测试只加一行数据。

### P2 容量与卫生（按需处理，不做纯搬家）

- 无文件 >400 行，但有 7 个 >300 行：`LifecycleCoordinator` 393、`UpdateOrchestrator` 364、`DesktopBootstrapper` 337、`WatchdogOrchestrator` 336、`IpcRouter` 329、`ModuleHostOrchestrator` 319、`ServiceManagementViewModel` 319。下次因功能触碰时顺手拆，单独重构不产生可量化收益。（`UiStrings.P8` 已随 P1-3 降到 214 行。）
- 页面状态丢失随 P0-2 一起解决，不单独立项。
- 根目录 `_diag.txt/_diag2.txt/_diag3.txt/stack.txt` 属调试残留，删除即可。
- 全局页图标仍是硬编码 emoji（[PageRegistrar.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Composition/PageRegistrar.cs#L44-L83)），随 P0-1 一起收敛数据来源。

## 五、重构批次

### 第一批：收敛"模块"概念（P0，不加新层）

1. descriptor 元数据补齐（P0-1）与 `IsService` 单轨（P0-3）。
2. 引入 `ModuleRuntimeStore`，合并 5 处启停逻辑（P0-2）。
3. 契约测试加"开关集合 == 生命周期集合""显示名非空"两条断言。

**出口标准**：16 个错误名归零；一键启停覆盖所有开关模块；`grep StartAsync` 只剩 store 与入口。

### 第二批：组合与 i18n（P1）

4. `PageDescriptor` 收敛 + `AppContext` 去参数化（P1-1/P1-2）。
5. i18n 抽 JSON + 语言切换 + 修正错用 key（P1-3）。
6. 修离线夹具，契约测试转绿并按 `[Theory]` 参数化（P1-5）。

**出口标准**：侧栏顺序与 demo 一致；新增全局页只改一处；第二语言可用；测试全绿。

### 第三批：按需清理（P2）

7. 触碰到的 >300 行文件顺手拆（优先 `LifecycleCoordinator`、`UiStrings.P8`、`DesktopBootstrapper`）。
8. 导航页缓存策略随实际卡顿/丢状态反馈再定。

## 六、度量基线

- 新增模块触点：5～6 个文件 → 2 个（模块类 + profile；测试一行）
- 启停实现点：5 → 1
- 模块显示名错误：16/37 → 0
- `IsService` 定义：2 → 1
- 可用语言：1 → ≥2 且可切换
- 契约测试：448 通过 / 16 失败 → 全绿
- 组合根参数：18 个属性 + 16 个方法参数 → 各 1 个聚合对象
- >300 行文件：8 个 → 不新增（触碰时下降）

## 七、明确不做（YAGNI）

- 不引入 DI 容器、MVVM 框架或事件总线替代品；现有手写组合根够用。
- 不拆项目：12 个 src 项目对 2 万行已偏多，继续增加只会加编译与导航成本。
- 不做插件热加载/运行期反射发现：与 AOT 目标冲突，且当前 37 个模块都是编译期已知。
- 不为"未来可能出现的能力"预建抽象；只按现有模块收敛。
- 不重写 XAML/视觉样式，本报告与皮肤无关。

## 八、实测与证据

- 测试命令：`dotnet test <项目> --no-restore --nologo`（按项目执行）
- 结果：Core 38、Infrastructure 86、Application 136、Ui 42、Contract 165，合计 467 通过 / 0 失败。
- 解决方案级并行执行会出现跨项目夹具竞争导致的非确定性失败，详见 P1-5。
- 主要证据文件：见上文各条链接；demo 对照见 [App.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/App.ts)、[ASide.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/ASide.ts)、[Module.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/Module.ts)、[Nginx/Module.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/components/Nginx/Module.ts)、[type.ts](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/demo/FlyEnv/src/render/core/type.ts)。

## 九、实施进度（2026-11-29）

- 规范：编程规范升到 v1.2，新增 P13 不过度设计、P14 直接实现，强化 P6 组合高于继承（§2.1）。
- P0-1 完成：[ServiceModule] 增加 `DisplayName/IsService` 命名参数，X7 生成器写入描述符；16 个模块显示名改为产品名（`.NET/PostgreSQL/Node.js/frp Client/Go` 等）。
- P0-3 完成：`LifecycleFlags()` 只读 `descriptor.IsService`，删除分类白名单；git/composer/示例模块显式 `IsService = false`，emqx/tomcat 恢复进入一键启动。
- 新增 [ModuleMetadataContractTests.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/tests/FlyEnv.ContractTests/ModuleMetadataContractTests.cs)：锁死显示名、IsService 与生命周期集合一致。
- P0-2 完成：新增 [ModuleRuntimeStore.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/ViewModels/ModuleRuntimeStore.cs)，统一"已安装版本解析 + 单模块启停 + 批量启停"；侧栏/模块页/总览/启动组改为组合调用，`_lifecycle.StartAsync/StopAsync` 在 Ui 层只剩 store 一处。
- P0-2 收尾：`ModuleRuntimeStore` 改为组合根唯一实例（`Program.cs` 创建一次），经 `ShellContext.ModuleRuntime` 注入侧栏/外壳/总览/启动组/模块页，5 处各自 `new ModuleRuntimeStore(lifecycle, store)` 删除；`RunningServices()` 收进该门面，UI 各 VM 不再直连 `ILifecycleCoordinator`；`ShellContext` 删除已无消费者的 `Lifecycle`。
- P1-1 完成：`PageDescriptor` 删除未使用的 `IsService`，新增 `Order`；`PageRegistry` 按 Order→Id 稳定排序；`ModuleView` 删除二次扩展过滤，`TabSpec` 删除 3 个匹配字段；扩展匹配只保留 `ModulePage` 一处。
- P1-2 完成：新增 [ShellContext.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Composition/ShellContext.cs)；`App` 可设属性 18→1，`PageRegistrar.Build` 参数 16→1，Program 一次打包、`with` 补齐页面注册表。
- P1-3 完成：zh-CN 正文抽到 [Lang/zh-CN.json](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Lang/zh-CN.json)（227 key），新增 [Lang/en-US.json](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Lang/en-US.json)；新增 [LanguagePacks.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/LanguagePacks.cs) 读取内嵌 JSON 并按 culture 注册；`StringCatalog.Get` 缺省 culture 改为当前 UI culture（未命中仍回退 zh-CN）；设置页语言下拉绑定 `Language` 并持久化 `language`，重启生效；`UiStrings*.cs` 只留 getter；修正"日志中心/软件更新"复用按钮 key 的语义错位，并补齐漏注册的 `ui.toolbar.groupDo`。
- P1-5 完成：删除 Ui 测试误删 `%TEMP%` 的 finally（跨项目偶发红灯根因）；HTTP 探活脚本改 `DrainRequestAsync` 先读走请求再关闭（RST 丢应答根因）。
- P1-4 完成：`[ServiceModule]` 删除 `platforms` 参数与属性（38 个模块同步），平台/启动事实统一由 `PlatformProfile.json` 承载；`ModuleDescriptor.Platforms` 删除，`IModuleRegistry.Resolve` 收敛为按 flag；[ModuleMetadataContractTests.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/tests/FlyEnv.ContractTests/ModuleMetadataContractTests.cs) 新增 profile↔特性一致性断言（`module.app==flag`、`module.category==Category`、档案唯一）。
- 验证：全解决方案编译 0 警告 0 错误；解决方案级 `dotnet test` 全绿（Core 38 / Ui 199 / Infrastructure 91 / Application 269 / Contract 296，合计 893）。
- 报告内 P0 + P1 项已全部完成。

### 第三批：P2 按需清理（2026-11-29）

- 删除根目录调试残留：`_diag.txt` / `_diag2.txt` / `_diag3.txt` / `stack.txt`（2026-08 诊断输出，报告 P2 明确"删除即可"）。
- 导航页缓存完成（P0-2 改法第三条 / P2"页面状态丢失"）：[NavigationService.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/src/FlyEnv.Ui/Navigation/NavigationService.cs) 改为按 Id 的 LRU 页缓存（上限 8 页）——切出页仅 `OnDeactivated` 不再销毁，切回模块页保留页签/滚动/日志状态；超限淘汰或服务释放时才 `Dispose`；未知 Id / Factory 异常仍降级占位。生命周期契约（切入加载/切出退订）不变，各页订阅在构造期建立、隐藏期持续同步（与 `ModuleRuntimeStore` 状态一致目标相同向）。
- 新增 [NavigationServiceTests.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/tests/FlyEnv.Ui.Tests/NavigationServiceTests.cs)：7 条用例锁死缓存复用（Factory 单调）、切出不销毁、同页重导航不重复失活、LRU 淘汰重建、未知 Id / Factory 异常降级、Dispose 全量释放。
- 验证：解决方案级 `dotnet test` 全绿（Core 38 / Ui 63 / Infrastructure 86 / Application 136 / Contract 166，合计 489）；编译 0 警告。
- 剩余：>300 行文件（`LifecycleCoordinator` 440 / `UpdateOrchestrator` 399 / `DesktopBootstrapper` 394 等 7 个）按 P13"不做纯搬家"，因功能触碰时顺手拆；全局页图标硬编码 emoji 维持现状（全局页仅 10 个固定项，声明已在 PageRegistrar 单处内联，无可收敛收益）。

### 补遗：侧栏显式排序对齐 demo asideIndex（2026-11-30，P1-1 验收补齐）

- 核查发现 P1-1 此前只完成了"全局页 Order + PageRegistry 稳定排序"，**模块侧栏/模块页仍是"分类枚举序 + 字典序"**，未对齐 demo 的显式 `asideIndex`。
- 本次补齐：`[ServiceModule]` 新增 `Order` 命名参数（默认 `int.MaxValue`=组内末尾），X7 生成器写入 `ModuleDescriptor.Order`；30 个模块按 demo `asideIndex` 声明（apache=1 / nginx=2 / caddy=3 / php=5 / mysql=6 / node=17 / java=18 / dotnet=golang=ruby=podman=docker=19 / python=20 / git=21 / clickhouse=24 等；demo 无对应的 emqx/frpc/frps/nacos/solr/adguardhome/composer 未声明，排组内末尾）。
- 消费端：`MainViewModel` 组内按 `Order → Flag 名` 排序（分组序仍按 Category）；`PageRegistrar` 模块页 `PageDescriptor.Order = descriptor.Order`。
- 新增契约测试 `Order_AlignsWithDemoAsideIndex`：锁死 WebServer/DataBaseServer/Language 三组的组内相对顺序与"未声明=末尾"语义。
- 验证：解决方案级 `dotnet test` 全绿（Core 38 / Ui 63 / Infrastructure 86 / Application 136 / Contract 167，合计 490）。
- 新增模块触点不变：模块类（含 `Order`）+ profile 共 2 个文件。

### 补遗：>300 行文件优先级拆分（2026-11-30，第三批第 7 项完成）

报告优先级清单（`LifecycleCoordinator`、`UiStrings.P8`、`DesktopBootstrapper`）全部完成，拆分均为 partial 分部/独立文件，无行为变化、无新抽象：

- `LifecycleCoordinator` 440 → **285**（主文件：装配/启动编排/版本切换/查询辅助）+ `LifecycleCoordinator.Operations.cs` **180**（停止 graceful→KillTree、退出监视收尸、查询、MarkCrashed、Reconcile 委托）。
- `DesktopBootstrapper` 394 → **219**（字段/构造装配/组合选项）+ `DesktopBootstrapper.Runtime.cs` **178**（公共属性面 + StartAsync/ShutdownAsync/DisposeAsync）+ `DesktopBootstrapper.Reconcile.cs` **87**（对账循环/心跳消费/日志定位）。
- `UpdateOrchestrator` 399 → **197**（字段/L0 热更/持久化装载）+ `IUpdateOrchestrator.cs` **73**（契约独立文件）+ `UpdateOrchestrator.Assets.cs` **170**（L1 资产原子替换与校验辅助）。
- `UiStrings.P8` 此前已随 P1-3 降至 214（无需再拆）。

验证：全解决方案编译 0 警告 0 错误；解决方案级 `dotnet test` 全绿（Core 38 / Ui 67 / Infrastructure 86 / Application 136 / Contract 167，合计 **494**；Ui 计数 63→67 为此前陈旧二进制的统计误差，已按源码静态核对 67 个用例）。

剩余 >300 行（`IpcRouter` 373 / `WatchdogOrchestrator` 373 / `ModuleHostOrchestrator` 359 / `ServiceManagementViewModel` 345）维持 P13 策略：因功能触碰时顺手拆。

### 补遗：i18n 语言包完整性契约（2026-11-30，P1-3 验收保障）

- 现状核实：`zh-CN.json` 与 `en-US.json` 各 230 key、当前零漂移、en 无中文残留——但**两边手工维护，漂移无测试拦截**（缺 key 会静默回退 zh-CN，验收"无 key 直出"会慢慢烂掉）。
- 新增 [LocalizationContractTests.cs](file:///g:/学习demo/CSharpDemo/FlyEnvDotnet/tests/FlyEnv.Ui.Tests/LocalizationContractTests.cs) 4 条：
  1. 语言包 key 集合跨 culture 逐一对齐 + 值非空；
  2. 显式 culture 取值可区分（单点 prose key + 整包 >50% 值不同，防 en-US 沦为复制；品牌名 key 允许相同——首版断言误选 `ui.window.title`="FlyEnv.NET" 两语言同名而红灯，已修正）；
  3. `UiStrings` 全部 getter（反射枚举）解析为正文而非 key 直出（空文案/`ui.` 前缀即红灯）；
  4. `LanguagePacks.Supported` 下拉选项与实际内嵌语言包一一对应。
- 设计约束：测试一律用显式 culture 查询（`StringCatalog.Get(key, culture)`），不动 `LanguagePacks.Apply` 的进程级 culture 状态，避免与并行测试竞态。
- 验证：解决方案级 `dotnet test` 连续 3 次全绿（Core 38 / Ui 67 / Infrastructure 86 / Application 136 / Contract 167，合计 494）。

### 补遗：剩余超长文件清零（2026-11-30，第三批第 7 项收尾）

上轮遗留的 4 个 >300 行产品文件（`IpcRouter` 373 / `WatchdogOrchestrator` 373 / `ModuleHostOrchestrator` 359 / `ServiceManagementViewModel` 345）本轮全部按"契约 / 入口 / 分部"拆开，**纯移动、无行为变化**：

| 文件 | 拆分前 | 拆分后 |
|---|---|---|
| `Ipc/IIpcRouter.cs` + `Ipc/IpcRouter.cs` + `Ipc/IpcRouter.Server.cs` | 373 | 57 + 195（客户端调用面）+ 139（监听/握手/读循环/信封分发） |
| `Watchdog/WatchdogOrchestrator.cs` + `.Restart.cs` | 373 | 223（告警矩阵分发）+ 169（重启排程/执行/内存扫描/判定小工具） |
| `Orchestration/IModuleHostOrchestrator.cs` + `ModuleHostOptions.cs` + `ModuleHostOrchestrator.cs` | 359 | 61 + 32 + 271 |
| `ViewModels/ServiceManagementViewModel.cs` + `.Files.cs` | 345 | 242（启停主链路）+ 115（日志/配置页签与文件定位约定） |

- 顺手拆 `Cli/Program.cs` 354 行：入口/参数解析/分组分派 240 行 + `Program.Pkg.cs` 132 行（pkg 六个子命令与 `ConsoleProgress`）。该文件随 CLI 命令增长已越过阈值，属"功能触碰时拆分"。
- 拆分后 src 下 >300 行文件仅剩 `Core/ModuleContracts/ModuleFlag.cs`（337 行）——内容为 `ModuleCategory` 枚举 + 69 个 `ModuleFlag` 静态声明，属单一声明表，按 P13 不拆（拆了只是把常量表挪位置）。
- 验证：全解决方案编译 0 警告 0 错误；解决方案级 `dotnet test` 全绿（Core 38 / Ui 131 / Infrastructure 86 / Application 136 / Contract 296，合计 **687**）。本轮实测基线在改动前后逐项一致（687 → 687），可确认拆分未改变行为。（报告早前记录的 494 为当时代码规模；Ui 67→131、Contract 167→296 是后续功能与契约测试增长，非本次改动引入。）

度量更新：

- src >300 行文件：4 → **1**（仅剩声明表）；含此前已拆的，累计 8 → 1。
- 拆分新增文件均为同命名空间 `partial` / 独立契约文件，无新抽象层、无新依赖。

### 补遗：关停死锁修复（2026-11-30，AutoHide 落地时暴露）

落地 AutoHide（启动隐藏到托盘）需要把桌面生命周期改为 `ShutdownMode.OnExplicitShutdown` 并显式 `Shutdown()`，实测随即暴露一个**既有缺陷**（非本轮引入）：窗口关闭后进程常驻。

- **症状**：关闭窗口 → 日志依次出现「生命周期退出 → 关停组合根」，然后停住不再前进；进程一直存活（`Get-Process` 有 PID、无窗口），只能强杀。
- **根因**：`IpcRouter.DisposeAsync` 是 `async` 且以裸 `await Task.Yield()` 收尾——`Task.Yield()` 会把续体排到调用线程的 `SynchronizationContext`。Avalonia 主线程的 `DispatcherSynchronizationContext` 在 `MainLoop` 退出后仍在，但**不会再泵消息**；而 `Program` 又在该主线程用 `GetAwaiter().GetResult()` 同步等待关停 → 续体永远排不上 → 死锁。定位方式：在 `ShutdownAsync` 各步之间临时插入检查点日志，确认卡在 `await _router.DisposeAsync()`。
- **修复**：
  1. `IpcRouter.DisposeAsync` 改为同步完成（`return ValueTask.CompletedTask`）——该方法本就无异步工作，`Task.Yield()` 属历史遗留；
  2. `Program` 关停期间临时 `SynchronizationContext.SetSynchronizationContext(null)`，使整条关停链路等价于全程 `ConfigureAwait(false)`（并更新原注释：不能再假定"内部都 ConfigureAwait(false)"）；
  3. 关停加首尾日志「关停组合根 / 关停完成」，下次若再挂可一眼定位。
- **回归用例**：`tests/FlyEnv.Application.Tests/IpcRouterDisposeTests.cs` 用"只收不泵"的 `SynchronizationContext` 复现前提，同步等待 `DisposeAsync` 必须在 5s 内完成。**已按"先证明探针会红"验证**：把实现临时退回 `async + await Task.Yield()` 时该用例 5s 超时红灯，恢复修复后 11ms 绿灯。
- **实测**：关闭窗口后进程 <250ms 内退出，日志完整输出「生命周期退出 → 关停组合根 → 关停完成」。
- 顺带修正：`MainWindow.Dispose()` 此前**从未被调用**（注释声称"窗口关闭时调用"），现由 `desktop.Exit` 统一释放（状态栏定时器/托盘/导航/VM）。
- 验证：全解决方案 0 警告 0 错误；`dotnet test` 全绿（Core 38 / Ui 142 / Infrastructure 86 / Application **137** / Contract 296，合计 **699**）。

### 度量更正：SettingsViewModel 二次越线并收口（2026-11-30 晚）

前面记录「src >300 行：4 → 1（仅 ModuleFlag.cs）」在 AutoHide 批次后已不成立——`SettingsViewModel` 因新增 `AutoHide`/`closeToTray` 相关成员涨到 **320 行**，本轮做自定义模块时一并收口：

| 文件 | 拆分前 | 拆分后 |
|---|---|---|
| `Ui/ViewModels/SettingsViewModel.cs` | 320 | 264（通用设置：主题/托盘/启动/代理/字体/语言 + 持久化） |
| `Ui/ViewModels/SettingsViewModel.Config.cs` | — | 68（全局配置文件分区：打开/保存/载入默认/另存为） |

当前 src 下 >300 行仅剩 `Core/ModuleContracts/ModuleFlag.cs`（337 行，枚举 + 69 条 flag 声明表，按 P13 不拆）。验证：0 警告 0 错误；`dotnet test` **729 通过 / 0 失败**（Core 38 / Ui 146 / Infrastructure 86 / Application 163 / Contract 296）。

### 补遗：自定义模块图形化编辑器与运行期热更新（2026-11-30 晚）

上一批把自定义模块接到 `customer-modules.json` 后，"定义面"仍需手写 JSON（审计文档 3.6.1 记录为缺项）。本批补上图形化增删改，并因此**首次需要"运行期增删模块"能力**——这是与 P0-2/P1-1 同源的问题：模块集合此前被视为构造期常量。

**新增（Ui 层，无新依赖）**

| 文件 | 作用 |
|---|---|
| `Ui/ViewModels/CustomerModuleManagerViewModel.cs` | 管理页 VM：列表 + 编辑器 + 执行项编辑行（`CustomerItemEditorViewModel` 同文件）+ 保存/删除 |
| `Ui/ViewModels/CustomerPathText.cs` | 路径列表 ↔ 多行文本（每行 `名称|路径`，名称可省；模块级与执行项级共用） |
| `Ui/Views/CustomerModulesView.axaml(.cs)` + `Ui/Pages/Global/CustomerModulesPage.cs` | 全局页 `global:customer-modules`（Order=15，单例 VM——LRU 页缓存切回保留编辑态） |

**契约扩展（各 +1 个成员，均为"注销"）**

- `IModuleRegistry.TryUnregisterExtension(flag) -> bool`：`ModuleCatalog` 记录构造期注入的官方 flag 集合，**官方模块拒绝注销**（否则侧栏菜单会与可装配集合漂移）。
- `IPageRegistry.Unregister(id)`：页面表按 Id 移除；注册本就是"同 Id 覆盖"，两者合起来才支持改名。

**运行期刷新链路（本批真正的架构增量）**

- `MainViewModel`：`AllItems` 由 `IReadOnlyList` 改为 `ObservableCollection<ModuleItem>`——设置页"模块显隐"持有同一实例，无需重建即可同步；新增 `Reload(descriptors)` + `Reloaded` 事件。描述符**值相等**时复用原 `ModuleItem`（保留运行态/显隐/选中），变化者重建（`DisplayName` 是只读属性，无法原地改）；选中项消失时回退首项。
- `SidebarRegion`：分组控件是**命令式构建**（非数据绑定），订阅 `Reloaded` 重建；旧 `ModuleItemControl` 先 `Dispose`（其 `Dispose` 退订 `item.PropertyChanged`），折叠态在重建后重新应用。
- 保存顺序固定为：规范化 → 校验 → **原子写盘** → 注销旧注册 → 注册新描述符 → 页面表同步 → 侧栏重建。落盘失败即返回，不改运行时——磁盘是跨会话的事实源，运行时只是它的投影。

**两个容易静默出错的地方（已加防护）**

1. **编辑会清空未展示字段**：执行项级 `configPaths/logPaths` 若不随 `From()` 带回，用户"只改显示名"就会丢掉手写路径。现在折叠区可编辑 + `From()` 必带回，并对"仅改 label 时 item 级路径仍保留"加了回归用例。
2. **删除误触**：二次点击确认（第一次只把目标名写进状态行，切换选中即清除待确认态）——不依赖弹窗 API，可单测。

**验证**

- i18n：+42 key × 8 语言包（250 → **292**，key 集合由既有契约测试逐一对齐）。
- 测试：**+19**（Application 6：注册表注销契约/官方模块保护/重注册；Ui 13：新建保存即时生效、非法 id/label、标识冲突、被官方同名的自定义模块保存被拒、改名清理旧注册、label 更新侧栏、路径往返、item 级路径保留、删除二次确认、待确认态重置、Reload 保选中/回退）。
- 全量：0 警告 0 错误；`dotnet test` 全绿 **749**（Core 38 / Ui 160 / Infrastructure 86 / Application 169 / Contract 296）。
- GUI 冒烟（真实进程）：运行目录放 1 个自定义模块 → 日志 `[customer-modules] 已加载 1 个自定义模块（跳过冲突 0，问题条目 0）`，模块数 70 → 71；窗口 `hwnd≠0`、标题 `FlyEnv.NET`、响应正常（新全局页注册未拖垮启动）。`closeToTray=false` 下关窗 → 日志 `生命周期退出 → 关停组合根 → 关停完成`，进程 3s 内退出（关停耗时 32ms）。
- 冒烟踩坑（值得记住）：`LaunchSettings.TryGetFlag` 只接受 **字符串** 值（`"false"`），写 JSON 布尔 `false` 会被静默忽略 → 第一次冒烟表现为"关窗不退出"，实为设置未生效，不是回归。
- 已知偶发（非本轮引入）：解决方案级并行跑时 `frps 安装：离线 LocalDir 源端到端` 偶发红灯（首次全量出现 1 例）；单独跑该 4 条用例、单跑整个 ContractTests（296）、以及随后两次全量复跑均全绿。夹具目录已是 GUID 唯一（`OfflinePackageFixture`），判定为跨项目并行下的临时资源竞争残留，与 P1-5 同类，未在本轮处理。

**未做（如实标注）**：管理页视觉未经人工确认（仓库无 headless 截图链路）；`isSudo` 提权交互（仍只记录字段 + 执行项标记，不代输密码）；侧栏对"互斥模式下哪个执行项在跑"的联动展示（互斥本身在 `CustomerModuleRuntime.StartServiceAsync` 已生效）；执行项路径的存在性校验（当前只校验非空）。

---

## E-1 配置图形化编辑 + 内嵌终端 + 截图链路（2026-12-01）

**本批主题**：审计里最后两项"demo 有、.NET 无"的交互能力（配置编辑 / 终端执行），以及把"视觉未人工确认"变成可复现证据的截图链路。

### 一、新增依赖（一次评估，两个用途）

| 包 | 版本 | 用途 | 取舍 |
|---|---|---|---|
| `TKCode.Arc.Editor.Controls` | **1.3.3-preview.11** | 配置/日志编辑器 | 2026-12-06 替换 AvaloniaEdit（按"基于 CodeEditor"的要求）；要求 Avalonia ≥12.2，故同期把 Avalonia 全库升级到 12.2.1 |
| `Avalonia.Headless` + `Avalonia.Skia` | 12.2.1 | 截图链路真绘制 | `UseHeadlessDrawing=false` 才会真正 Skia 绘制；默认的空壳绘制截出来是白图，等于没验 |

两者均进 CPM（`Directory.Packages.props`），版本唯一来源不变。

### 二、数据面：`Application/TextFiles/ConfigTextFile`

职责单一（无 UI、无语法解析），是"编辑一个文件不该悄悄改变它"这条要求的落点：

| 能力 | 实现要点 |
|---|---|
| 读 | BOM（UTF-8/16/32）→ 编码；无 BOM 走严格 UTF-8 试解；行尾按首个换行判定；4 MiB 上限（超限只报大小，不进编辑器） |
| 写 | 按快照编码 + BOM + 行尾还原；先 `.tmp` 再 `File.Move(overwrite)`；替换前留一份 `.bak`（失败不阻断保存） |
| 护栏 | `HadInvalidBytes`（疑似 GBK）→ `CanSave=false`：按 UTF-8 读已丢字符，写回会把损坏固化 |
| 脏判定 | `IsDirty` 归一化行尾后比较（`\r\n` ↔ `\n` 不算改动） |

### 三、视图面

- `CustomerModuleView` 配置页签：`ae:TextEditor`（行号/高亮/只读绑定 `!IsConfigEditable`）+ 保存/还原 + 元信息（`大小 · 编码 · 行尾 · 语法`）+ 脏标记圆点（tooltip 走 i18n）。
- **AvaloniaEdit 的 `Text` 是普通 CLR 属性，不能在 XAML 里绑定**（编译期 `AVLN3000: Unable to find suitable setter`）→ 文本双向同步写在 code-behind（`_pushingToEditor` 防回环）。（2026-12-06 已由 TKCode.Arc CodeEditor 取代：`Text` 是可绑定的 StyledProperty，双向绑定直接写在 XAML，code-behind 同步桥已删除。）
- 高亮映射：`json→Json` / `ini→Properties` / `xml→Xml`，其余保持纯文本——**用错的高亮比没有更糟**。

### 四、内嵌终端

| 层 | 类型 | 说明 |
|---|---|---|
| Infrastructure | `IInteractiveProcessHost` / `InteractiveProcessHost` | stdin 重定向保持打开；stdout/stderr 用 `BeginOutputReadLine` 逐行回调（`ReadToEnd` 会退化成批处理）；写入失败静默丢弃 |
| Application | `TerminalSessionFactory` / `TerminalSession` | 命令行经 `CustomerCommandLine.Split` → `ArgumentList`（与一次性执行同一套规则，不经 shell）；启动失败转"带 Error 的空会话" |
| Ui | `TerminalViewModel` + `TerminalWindow` | 打开即启动；回车发送并回显；输出上限 20 万字符按行边界裁剪；退出码入状态行；关闭窗口即释放并树杀 |

组合根：`DesktopBootstrapper.Terminal` → `ShellContext.Terminal` → `PageRegistrar` → `CustomerModulePage` → VM；VM 只发 `TerminalRequested` 事件，开窗由视图层做（VM 不碰窗口）。

### 五、截图链路：`tools/FlyEnv.Ui.Shots`

```
dotnet run --project tools/FlyEnv.Ui.Shots -- out/screenshots
# → customer-module-items.png / customer-module-config.png / customer-module-log.png / terminal-window.png
```

三条必须记住的规则（都是本批实测踩出来的）：

1. **工具必须注入与线上同构的依赖**：第一次跑"执行/终端按钮整排消失"，不是布局 bug，而是 `CanRun`/`HasTerminal` 为 false 导致 `IsVisible=false`。
2. **截图前要 `DrainJobs()` + `ForceRenderTimerTick()`**：headless 下布局/绘制挂在渲染定时器上，不推进就截到"文本已更新、界面未重排"的中间态（终端只显示 1/4 行）。
3. **不要在工具里手动再调 `StartCommand`**：`TerminalWindow.Opened` 已负责启动，重复调用会让输出整段重复。

据此**实测确认**（不再是"XAML 编译通过"）：三页签布局、按钮列对齐、JSON 高亮与行号、元信息行、终端回声与逐行输出顺序均正常，无错位/裁切。

### 六、验证

- 编译 **0 警告 0 错误**（`FlyEnv.slnx` 已含 tools 项目）。
- `dotnet test` 全绿 **796**（Core 38 / Ui 175 / Infrastructure 90 / Application 197 / Contract 296），较上轮 749 **+47**：
  - Application +28：`ConfigTextFile`（编码/BOM/行尾保真、原子写、备份、超限、非 UTF-8、脏判定、语法映射、大小格式化）+ 终端会话（切分、空命令、启动失败收敛、发送/停止、PID 与运行态）。
  - Ui +15：配置编辑闭环（载入/改文本/脏标记/保存落盘/还原/缺失/非 UTF-8/超限/切换即载入）+ 终端 VM（回声、逐行输出、发送回显、退出码、清屏、启动失败、缓冲上限）。
  - Infrastructure +4：真实进程（`dotnet --version`）验证启动拿 PID、逐行输出、退出码、退出后写入不抛、幂等释放。
- i18n：+15 key × 8 语言包（292 → **307**），key 集合由既有契约测试逐一对齐。

### 七、未做（如实标注）

- **stdin 端到端**未用真实进程验证：需要一个"读 stdin 再回应"的确定性子进程，测试机无稳定可用者；当前验证到"确实写进了进程对象"。
- 编辑器无 YAML/脚本高亮与查找替换面板（`AvaloniaEdit` 内置定义有限）。（2026-12-06 换 CodeEditor 后：YAML/脚本有 Monarch 高亮，查找替换为 CodeEditor 内置能力。）
- 截图链路只覆盖自定义模块页与终端窗口；主窗口需要整套 `ShellContext`（Lifecycle/Store/PackageManager 等），未纳入本批。

---

## F-1 主窗口纳入截图链路 + 截图驱动的缺陷修复（2026-12-01 第四批）

上一批的诚实结论是"截图只覆盖自定义模块页与终端，主窗口需要整套 ShellContext，未纳入"。本批把它补上，**并因此修掉 5 个编译与单测都照不到的缺陷**。

### 一、架构增量：组合根装配成为单一事实源

| 变更 | 说明 |
|---|---|
| 新增 `Hosts.Desktop/DesktopComposition.cs` | 原先躺在 `Program.Main` 里的 130 行装配（VM 树 → `ShellContext` → `PageRegistrar`）抽成 `Build(bootstrapper, launch, read, write)`，返回 `DesktopShell(Context, Cron)` |
| `Program.cs` | 改调 `DesktopComposition.Build`，并保留原有次序（**装配先于 `StartAsync`**：事件订阅先就位，启动期对账产生的状态变化不会漏）；cron 仍由宿主在启动成功后 `Start()`、关停时先 `DisposeAsync()` |
| `MainWindow.Navigate(pageId)` | 新增公开入口，供宿主外部入口与截图工具切页；与侧栏点击走同一个 `INavigationService`，不造旁路 |
| `tools/FlyEnv.Ui.Shots` | 引用 `Hosts.Desktop`（Exe）：`new DesktopBootstrapper(RunPath=临时目录)` + `DesktopComposition.Build`，**不 `StartAsync`**（不抢单实例锁、不起 IPC、不拉 ModuleHost） |

为什么不铺一条"更轻"的路：工具若自己拼 18 项依赖，截出来的是"看起来差不多"的另一个应用。上一批"执行/终端按钮整排消失"的假象就是这么来的（少注 runtime → `IsVisible=false`）。**截图工具必须与线上同一份装配，差异只能来自数据。**

### 二、截图暴露的 5 个缺陷（全部已修）

| 缺陷 | 根因 | 修法 |
|---|---|---|
| 侧栏 71 个模块只显示 5 行 | `SidebarRegion` 用 `DockPanel` 把 12 项全局菜单 Dock 在 Bottom，按内容高度先吃掉 ~330px | `Grid`：模块区 `*` / 全局菜单 `Auto + MaxHeight=250` 自查滚动 + 1px 分隔线（读者看得出是"两段"而不是被截断） |
| 侧栏顶部空 36px | `TopToolbarControl.Margin.Top=36` 是 demo 给 macOS 交通灯留的位；.NET 版红黄绿在独立 `TitleBarRegion` 里 | 6px |
| 模块页出现 `端口 {0}` | 标签列绑了内联格式串 `ui.service.ports`（带 `{0}` 的模板，只该给转换器） | 标签改名词键 `ui.overview.col.ports` |
| 状态栏两次"运行中" | `运行中: ○` 与 `71 模块 · 0 运行中` 语义重复；`○` 与色点也重复 | 删文案，语义移入色点 tooltip |
| 启动组顺序每次不同 | `LifecycleFlags()/QueryableFlags()` 直接遍历 `ConcurrentDictionary.Values`（顺序不确定） | 注册表内统一排序（分类 → Order → 标识名），与侧栏分组同规则；新增 2 条顺序确定性用例 |

观感类顺带修：启动组列表固定 `MaxHeight=320` → 改 Grid 吃满（原实现最后一行被拦腰截断）；自定义模块管理页右栏空态补居中占位。

### 三、门禁

- 0 警告 0 错误。
- `dotnet test`：Core 38 / Ui 429 / Infrastructure 91 / Application 269→**271**（+2 顺序确定性）全绿。
- ContractTests：296 通过 / 3 失败，**均为环境**——2 条「环境零污染」用例需要 `reg.exe` 读注册表，沙箱程序黑名单拒绝启动；1 条「Temporal CLI 离线安装」实际仍走 `OneEnvSource.FetchVersionsAsync` 网络拉取，超时取消。三者都不受本批改动影响，但值得后续修：**"离线"用例不该访问网络**。
- 截图 11 张，逐张人工核验通过。

### 四、未做（如实标注）

- 截图不含深色主题与窄窗口（<1080）两形态。
- 未做基线像素比对，因此仍不能自动发现"改 A 弄坏 B"的视觉回归（当前靠人眼看图）。
- 设置页首个页签在 headless 下带一圈焦点框（疑为 focus adorner 渲染产物，真机未复现，未处理）。
