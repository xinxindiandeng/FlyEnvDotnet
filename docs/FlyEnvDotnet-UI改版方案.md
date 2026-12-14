# FlyEnvDotnet UI 改版方案与执行记录（v2「中性玻璃」）

> 日期：2026-12-02
> 范围：`src/FlyEnv.Ui`（设计系统 / 外壳 / 页面骨架），不含业务逻辑与提权链路
> 目标：界面现代化、布局符合视觉习惯、外壳与页面统一到 MVVM（View + ViewModel + Service）

---

## 一、改版前的问题（逐项核实，非印象）

| 层面 | 事实 | 后果 |
| :--- | :--- | :--- |
| 主色 | `App.axaml` 的 `Brush.Accent = #2F6FED`（蓝），`Theme.cs` 的 `UiTheme.Accent = #FDAB1F`（橙） | **两套主色互相打架**，界面上几乎看不到品牌色 |
| 外壳 | `TitleBarControl` / `TopToolbarControl` / `StatusBarControl` / `SidebarRegion` 全部用 `new` 拼控件并手动订阅主题与悬停 | 命令式 UI，**不是 MVVM**；主题切换靠手工重刷，漏一个控件就留一处深色隐形的字 |
| 侧边栏 | `Grid RowDefinitions="Auto,3*,2*"` 把模块区与全局区分成两段各自滚动 | 760×520 下模块区只剩 3 行，「启动组」以下的项被切在可视区外；右侧多出一条抢眼的滚动条 |
| 页面 | 16 个页面各自写 `Margin="12"`、标题 `FontSize="16/18/20"` + `Bold/SemiBold` 混用 | 同一层级的标题出现 4 种字号，页面之间像不同人做的 |
| 控件 | Fluent 默认灰块按钮、裸复选框、emoji 当图标 | 密度松散，缺少层次与容器 |

---

## 二、设计语言：中性色 + 玻璃质感

选型来自需求方确认：**中性 + 透明磨砂玻璃**，密度**舒适**。

### 2.1 关于"真实磨砂玻璃"的边界（必须说清）

Windows 的毛玻璃由 DWM 合成，**headless + Skia 的截图管线无法渲染真实模糊**——基线里只会得到纯色。因此本版的做法是：

- **视觉上按玻璃语言构建**：表面比地面亮一档、1px 低对比描边、极轻外投影（`offset 12 / blur 28 / spread -18`，几乎只留一圈晕）、12px 圆角；
- **不启用** `TransparencyLevelHint = Mica/AcrylicBlur`。原因：一旦窗口透明化，截图环境（`ActualTransparencyLevel = None`）就退化成"桌面透出"，基线不可读、可读性也无法保证。

结论：**当前是"玻璃质感"，不是"实时模糊"**。若后续要真模糊，应作为独立一批：加运行时能力探测 + 只在支持的环境启用 + 为"不支持"环境保留不透明兜底，并接受该形态无法进像素基线。

### 2.2 色板（浅 / 深两套，全部经 `DynamicResource`）

| 语义 | 浅色 | 深色 | 用途 |
| :--- | :--- | :--- | :--- |
| Background | `#F4F5F7` | `#101114` | 窗口地面 |
| Sidebar | `#FBFCFD` | `#17191E` | 侧边栏（比地面亮一档 = 浮起） |
| Surface | `#FFFFFF` | `#1C1F25` | 卡片表面 |
| SurfaceAlt | `#F7F8FA` | `#15171B` | 输入框底 / 表头 / 内凹槽 |
| TextPrimary | `#17181C` | `#ECEDEF` | 主文字（17.8:1 / 13:1） |
| TextSecondary | `#5F6672` | `#A3A9B3` | 说明 / 表头（6.0:1 / 6.4:1） |
| TextTertiary | `#8A919C` | `#737A85` | 占位、装饰 |
| Accent | `#2563EB` | `#7DA2FF` | 只做**指示**：选中条、焦点环、链接 |
| Border / Strong | `#E4E7EC` / `#D5DAE1` | `#2A2E36` / `#3B414B` | 描边 |

层叠关系是刻意的：`Background < Sidebar < Surface`，越"靠前"越亮（深色同理，靠亮度差而不是阴影分层）。

### 2.3 尺寸

| 项 | 值 |
| :--- | :--- |
| 间距 | 4 / 8 / 12 / 20（页面外边距 20，卡片内边距 16，卡片间距 12） |
| 圆角 | 6（小控件）/ 8（按钮、列表行）/ 10～12（卡片、面板）/ 999（胶囊） |
| 行高 | 列表行 34（侧边栏）/ 40（设置项）/ 44（选择行） |
| 字号 | 20 页标题 / 13 正文 / 12.5 控件 / 11.5 辅助 |
| 按钮 | 高 32（`sm` 26），左右内边距 13 |

### 2.4 强调色的使用纪律

中性方案里，**强调色不做大面积填充**：

- 侧边栏激活态 = 浅灰底 + **左侧 3px 圆角竖条**（不是整行蓝底）；
- 主按钮 = **近黑实心**（深色主题下 `TextPrimary` 是浅色 → 自动变成"浅底深字"，不需要第二套规则）；
- 蓝色只留给"唯一必须被看到"的动作（`.accent`）与焦点/选中指示。

---

## 三、MVVM 结构（View / ViewModel / Service）

改造前后对照：

| 区域 | 改造前 | 改造后 |
| :--- | :--- | :--- |
| 侧边栏 | `SidebarRegion.cs` 内 `new` 分组 Border / 行控件 / 全局按钮，手动管 hover 与选中 | `SidebarViewModel`（扁平 `SidebarRow` 列表 + 搜索 + 折叠 + 激活态）+ XAML `ListBox` 虚拟化模板 |
| 标题栏 | `TitleBarControl.cs` 内搭控件树 | `TitleBarControl.axaml` + code-behind 只留**窗口行为**（拖动、最小化/最大化/关闭） |
| 状态栏 | `StatusBarControl.cs` 内搭控件 + 转换器映射画刷 | XAML + `ShellViewModel` 绑定，颜色全走 `DynamicResource` |
| 顶栏工具条 | `TopToolbarControl` 独立控件、按运行态手动切图标 | 并入侧边栏顶部，命令绑 `ShellViewModel.ToggleGroupCommand` + `GroupDoGlyph` |
| 页面 | 各页自写字号/边距 | `Classes="page" / "page-title" / "card" / "section-title"` 统一骨架 |

**依赖方向保持不变**：`SidebarViewModel` 不引用 `INavigationService`（它带 Avalonia `Control`），只持有 `Action<string>` 导航回调 —— ViewModel 仍无 Avalonia 依赖，可在无显示环境单测。

### 3.1 扁平化为什么必要

71 个模块 + 分组头若用嵌套 `ItemsControl`，滚动区无法虚拟化，首屏要实例化全部行（含启停开关绑定）；嵌套 `ListBox` 又会引入"多个选中源"。扁平成一个 `ListBox` 后：单选中源、行回收、键盘上下键可直接切页。

行的激活态**不另存一份状态**：模块行转发 `ModuleItem.IsSelected`，全局行用导航注入的 `IsActive` —— 避免"侧边栏高亮"与"当前页"两套状态不同步。

---

## 四、变更清单

### 新增

| 文件 | 作用 |
| :--- | :--- |
| `src/FlyEnv.Ui/Styles/Core.axaml` | 字体基线、窗口、滚动条、排版工具类（`page-title` / `caption` / `mono` / `empty-line`） |
| `src/FlyEnv.Ui/Styles/Controls.axaml` | Button（`primary` / `ghost` / `icon` / `danger` / `link` / `sm`）、TextBox、ComboBox、CheckBox、ListBox、TabItem、ToolTip |
| `src/FlyEnv.Ui/Styles/Surfaces.axaml` | 页面骨架、`card` / `panel` / `inset` / `glass` / `pill` / `badge` / `row` / `empty-state` |
| `src/FlyEnv.Ui/ViewModels/SidebarViewModel.cs` | 侧边栏行模型与过滤/折叠/激活逻辑 |
| `src/FlyEnv.Ui/Controls/TitleBarControl.axaml` | 标题栏外观（品牌 + 当前页标题 + 窗口控制） |
| `src/FlyEnv.Ui/Controls/StatusBarControl.axaml` | 状态栏外观 |
| `docs/FlyEnvDotnet-UI改版方案.md` | 本文 |

### 删除（已被声明式模板取代，无残留引用）

`Controls/ModuleItemControl.cs`、`Controls/TopToolbarControl.cs`

### 重写

`Theme.cs`（色板 v2，新增 `SurfaceAlt` / `TextTertiary` / `BorderStrong` / `AccentSoft` / `OnAccent` / `DangerSoft` / `GlassSurface` / `GlassBorder` / `BadgeNeutral*`）、`App.axaml`（拆样式文件 + 资源同步）、`App.cs`（新增 token 刷新）、`Shell/MainShell.axaml|cs`、`Shell/SidebarRegion.axaml|cs`、`Shell/TitleBarRegion.cs`、`Controls/StatusBarControl.cs`、`Views/StartupGroupView.axaml`、`Views/ServiceOverviewView.axaml`、`Views/SettingsView.axaml`、`Views/CronView.axaml`、`Views/DiagnosticsView.axaml`、`Views/ConfigView.axaml`、`Views/LogsView.axaml`

### 骨架批量套用

`AboutView` / `UpdateView` / `AuditQueryView` / `SiteManagementView` / `PackageManagementView` / `ServiceManagementView` / `CustomerModulesView` / `CustomerModuleView` / `AiChatView` / `PhpExtensionView` / `GlobalLogView`

### i18n

新增 2 个 key：`ui.sidebar.search`、`ui.sidebar.noMatch`（31 个语言包全部写入）。

---

## 五、验证结果

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `dotnet build` **0 警告 0 错误**（全解决方案） |
| 测试 | **1225 通过**（Core 65 / Ui 449 / Infra 117 / Application 298 / Contract 296）；2 条失败为沙箱拦截 `reg.exe` 的环境性失败，与本批改动无关 |
| 视觉门禁 | **24/24 PASS，连续两次**（`tools/ui-visual-gate.sh --check`） |
| 旧基线 | 已备份到 `tools/FlyEnv.Ui.Shots/baseline-prev/`（24 张），可逐张对照改版前后 |

> v2.1（§九，图标系统）之后：基线 **26 张**、测试 **1249 条**（Ui 471）。下表的数字是 v2 首轮当批基数。

抽查过的形态：主窗口（浅/深/窄）、设置、定时任务、诊断、AI 助手、自定义模块管理、模块详情、徽章页。

---

## 六、改版中修掉的既有缺陷

| 缺陷 | 表现 | 修法 |
| :--- | :--- | :--- |
| 自定义模块页右栏空态不显示 | 编辑器未打开时右侧**整片空白**，用户不知道为什么 | 根因是显式 `HorizontalAlignment="Center"` 的 `TextBlock` 在 headless+Skia 下有 bounds 却不绘制（诊断页"暂无告警"同一个坑）。改为交给 `.empty-line` 的 `Stretch + TextAlignment=Center` |
| 标题栏品牌重复 | 显示成 `FlyEnv.NET .NET` | 去掉硬编码后缀，品牌文本统一由 `WindowTitle` 提供 |
| 深色下复选框几乎不可见 | 未选中框边 `#3B414B` 落在 `#101114` 上只有 1.9:1 | 勾选框描边改用 `TextTertiary` |
| 定时任务表头与数据差 10px | 列宽相同但表头多了内边距，首列文字错位 | 首列补偿 6px（列宽对齐 ≠ 视觉对齐） |
| 设置页保存按钮在视野外 | 内容比一屏高，按钮随内容滚到最底部 | 保存按钮固定在页签底部 |

---

## 七、未完成与风险（如实登记）

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| 真实 DWM 磨砂模糊 | ❌ 未做 | 见 §2.1：截图不可验证，需独立一批做运行时探测 + 兜底 |
| 非中文语言包措辞 | ⚠️ 待校对 | 新增 2 个 key 在 30 个非中文包里是**英文占位**，与上一批 sudo 文案同样处理，需母语者统一替换 |
| 自定义模块管理页 / 模块详情页 | ⚠️ 仅骨架级 | 只统一了边距与标题；执行项行、编辑器表单未做卡片化重排，视觉上仍偏朴素 |
| AI 助手页三栏 | ⚠️ 仅骨架级 | 左会话列表与中对话区仍直接铺在页面背景上，未加容器边界 |
| 服务总览空态 | ✅ 已修（v2.1） | 原本是**整页空白**：`ConverterParameter=invert` 与转换器只认的 `not` 不匹配，列表与空态两个分支同时 false。见 §9.4 |
| 真机 UAC / 托盘 / 缩放 125% | ⚠️ 未验 | 像素基线在 headless 固定 DPI 下成立；真机 125%/150% 缩放下的换行与裁切需人工看 |
| 提交 | ❌ 无法落地 | 工作目录及其上层无 `.git` |

---

## 八、后续建议（按性价比排序）

1. **模块图标矢量化**：当前 71 个模块用 emoji（已收进 24×24 圆角底座缓解参差）。换成单色矢量图标集是"再上一个档次"的最大单点收益，但需要一张 图标映射表 + 71 项核对。
2. **AI 助手页与自定义模块页的容器化**：这两页仍有"内容直接铺在背景上"的区域，加 `card`/`panel` 即可与前几页一致。
3. **真机高 DPI 巡检**：125% / 150% 下重点看表头列宽与侧边栏折叠态。
4. **明暗切换动效**：Avalonia 的过渡需要逐属性声明，建议只做侧边栏/卡片背景的 120ms 淡入，避免全量过渡带来的性能与基线抖动。

---

## 九、v2.1：图标系统（2026-12-02 追加）

### 9.1 为什么把 emoji 全换掉

改版前 71 个模块 + 13 个全局页全部用 emoji 当图标（`🌐` `🐬` `⚡`…）。三个问题，按严重度排：

1. **不受主题控制**：emoji 是彩色字形，深色界面上那一排彩色块与中性玻璃语言直接冲突（截图里尤其明显：侧边栏一半是灰阶线框、一半是彩色贴纸）。
2. **跨机器不一致**：字形由系统字体（Windows 上是 Segoe UI Emoji）决定，字体版本不同则形状不同，视觉基线换台机器就红——基线一旦"不可复现"，门禁的价值就没了。
3. **维护成本**：`ModuleUiMeta` 里 57 条 `模块名 → emoji` 的映射，新增模块要记得补，漏补就退回分类默认图标。

### 9.2 两套图标的分工（同一套底块）

| 对象 | 表现 | 来源 | 为什么 |
| :--- | :--- | :--- | :--- |
| 全局页（13 个） | 16 网格中心线的 `<Path>`（描边） | `IconGlyphs`（键 `page:*`） | 数量固定、结构性强，值得一笔一画画准 |
| 模块（71 个） | 1–2 字符标记（`NG` / `MA` / `N8`） | `ModuleUiMeta.Monogram(显示名)` | 需要"每个模块都不一样"，但不值得画 71 张品牌图；由名字派生后新增模块零维护 |

两者共用 `Border.icon-tile` 底块（24px / 圆角 7 / `SurfaceAlt` 底），激活行统一变 `AccentSoft` 底 + `Accent` 前景。

**标记规则**：拉丁名取前两个字母数字（跳过 `-`/空格，`swoole-cli → SW`、`n8n → N8`），CJK 名取首字（两个汉字在 24px 里放不下），脏数据退化为 `?`。

### 9.3 一条必须遵守的实现约束

**图标颜色只能写在样式里，不能写在元素上。** `<Path Stroke="{DynamicResource ...}">` 是局部值，优先级高于样式 setter，于是 `Border.icon-tile.active Path { Stroke=Accent }` 这条规则会完全失效——表现是"选中行图标还是灰的"，很难反查到原因。本批把底块样式统一提到 `Styles/Controls.axaml`（侧边栏与总览页共用一份），颜色全部由 setter 给出。

### 9.4 本批修掉的缺陷

| 缺陷 | 表现 | 根因 |
| :--- | :--- | :--- |
| **服务总览整页空白** | 头部显示"67 个服务 · 0 运行中"，下面**什么都没有**——列表和空态都不显示 | XAML 写 `ConverterParameter=invert`，转换器只认 `not`。参数不匹配不报错，`empty=false` 于列表、`empty=false` 于空态，两个分支同时隐藏。改为 VM 布尔属性 `HasServices` + `{Binding !HasServices}`，并删掉该转换器 |
| 侧边栏看不到当前页 | 默认着陆"启动组"，但侧边栏从模块分组开始，当前页在 71 项之后 | v2 把全局页排在模块清单末尾。改为全局页在前 + 分隔线分区 |
| 模块标记只画出一小截 | `GI` 只剩一条竖线 | `.monogram` 用了 `HorizontalAlignment="Center"`——与诊断页"暂无告警"同一个 headless+Skia 绘制缺陷，改 `Stretch + TextAlignment=Center` |
| 复选框与文字贴在一起 | `☐Mkcert` 看起来像方框压住第一个字 | `CheckBox.Padding` 被压成 0（为去掉 Fluent 的多余边线），内容间距只能由内容元素自己给，补 `Margin="10,0,0,0"` |

### 9.5 验证

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `--no-incremental` **0 警告 0 错误** |
| 测试 | **1249 条**：Core 65 / **Ui 471** / Infra 117 / Application 298 / Contract 298 |
| 测试失败 | Contract 2 条（沙箱拦 `reg.exe`，环境性）；Application `ApplyL4_InvalidSource` 在全量并行跑里偶发 1 条，**单跑通过**——已登记为 flaky，与本批无关 |
| 视觉门禁 | **26/26 PASS，连续两次**（新增 `service-overview.png` / `.dark.png`） |
| 单测边界 | 测试工程没有 Avalonia 渲染宿主，`Geometry.Parse` 会抛 `IPlatformRenderInterface` 缺失。故 `ModuleIconTests` 只判**路径字符串**（命令白名单 + 坐标必须落在 0..16），"是否真的画出来"交给像素门禁——两者分工写进了测试注释 |

### 9.6 仍未做

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| 模块品牌识别 | ⚠️ 有意取舍 | 标记只能表达"前两个字母"，`mysql` / `mariadb` / `mongodb` 靠 `MY`/`MA`/`MO` 区分，不如图标直观；要品牌感就得引入 SVG 图标资源与授权，不在本批范围 |
| 折叠态下的标记 | ✅ **已在 v2.2 补齐** | 新增 `main-window-folded.png` / `.dark.png` 两张基线；折叠几何实测底块 x=20..43、中心 31.5 = 64px 中线；标记对比度浅色 5.29–5.44:1、深色 7.49–7.59:1，均过 AA。详见 §10 |
| 图标动效 | ⚠️ 未做 | 激活态目前是瞬时换色，没有过渡 |

---

## 十、v2.2：折叠态基线 + 激活态单一来源（2026-12-02 追加）

### 10.1 为什么先补折叠态

v2.1 结尾登记过一条"折叠态没有像素证据"。补它的原因是**折叠是 64px 的极限形态**：可用内容宽 48px，
而"激活条 3 + 间距 7 + 底块 24"正好 34、加上内边距 14 刚好 48 —— 没有余量。这种贴着上限的布局，
不靠像素说话就等于没验。

补法上刻意**不走捷径**：不直接改控件宽度，而是调用与用户点折叠键同一条路径的
`Shell.ToggleSidebarCommand` → `RequestToggleSidebar` → `MainShell.ToggleSidebar`。
直接改 `Width` 截出来的图会绕过"命令没接上"这类真实故障，那就成了自欺。

新增两张：`main-window-folded.png` / `main-window-folded.dark.png`（基线 26 → 28）。

### 10.2 折叠态照出的缺陷：两行同时高亮

像素扫描（沿 x=16 扫蓝色竖条）得到**两段**：`y=275..290` 与 `y=569..584`。
前者是当前页「启动组」，后者是上次停留的模块 `GI`。

根因是激活态有**两个事实源**：

| 行类型 | v2 初版的事实源 | 问题 |
| :--- | :--- | :--- |
| 模块行 | 转发 `ModuleItem.IsSelected` | 它表示"模块页当前展示的是谁"，离开模块页后**仍为真**；`MainViewModel` 构造时还会默认选中第一个模块 |
| 全局行 | 导航注入的 `ActivePageId` | 本身正确 |

于是侧边栏在回答"我在哪"时给了两个答案。改为**唯一来源：导航的当前页 Id**
（模块页 Id 形如 `module:<flag>`），`ApplyActive()` 对所有行统一推导。

**改动的安全性有像素层面的证据**：13 张基线变红，差异框**全部是同一个**
`(8,606)-(259,641)`、252×36 —— 正好一行侧边栏；差异像素数 9028（浅）/ 9031（深），
前后完全一致。其余 15 张零变化，说明改动只落在那一行。

### 10.3 折叠态的可用性补强

| 问题 | 处理 | 依据 |
| :--- | :--- | :--- |
| 71 个图标没有文字，折叠后无从辨认 | 行体加 `ToolTip.Tip="{Binding Title}"` | 折叠态唯一的辨识手段是悬停 |
| 运行点会把图标挤偏 | 新增 `ShowRunDot`（展开：行尾，占列）/ `ShowRunDotFolded`（折叠：叠在底块右上角，**不占宽度**） | 折叠态行宽 48：底块 24 + 行尾点 14 + 内边距 14 = 52，超 4px；居中对齐会向两侧各溢 2px，图标看起来右偏 |

折叠态的小圆点额外加了 1px 侧边栏底色描边：它压在字形笔画上，没这圈描边会糊成一团。

### 10.4 折叠态标记可读性：实测对比度

v2.1 登记"折叠态标记可读性没有核算"。现在有了（像素取样，小字 AA 阈值 4.5:1）：

| 形态 | 底块主色 | 标记笔色 | 对比度 |
| :--- | :--- | :--- | :--- |
| 浅色（`GI`） | `#F7F8FA` | `#5F6672` | **5.44:1** |
| 浅色（`MK`） | `#F7F8FA` | `#5F6687` | **5.29:1** |
| 深色（`GI`） | `#15171B` | `#A3A9B3` | **7.59:1** |
| 深色（`MK`） | `#15171B` | `#A3A9A4` | **7.49:1** |

结论：全部过 AA。观感上"偏暗"来自 10px 字号本身，不是对比度不足。

### 10.5 关于高 DPI：修正上一批的判断

v2.1 结尾把"折叠态"和"125%/150% 缩放"并列成"同一类风险"，**这个归类是错的**，此处更正：

1. **headless 无法模拟 DPI**。`Avalonia.Headless 11.2.0` 的 `RenderScaling` 是只读的固定值（1），
   包里没有任何可配置项；`AvaloniaHeadlessPlatformOptions` 只管是否真绘制。故"加一个 150% 基线"
   **在本工具里做不到**，不是"还没做"。
2. **等比缩放不改变布局关系**。Avalonia 的布局在设备无关像素（DIP）里算完再按比例栅格化，
   所有长度同乘一个系数，行高、间距、列宽的比例全部不变——所以"高 DPI 会导致裁切/错位"这个担心
   是不成立的。
3. 真实且无法自动化的风险只剩一条：**1px 描边在非整数倍缩放下可能发虚或渲染成 2px**
   （如 150% 时 1 DIP = 1.5 物理像素）。这是光栅化细节，只能真机看，且不影响可用性。

故高 DPI 从"有风险待巡检"降级为"**真机观感项，CI 不可覆盖**"，不再占"未验证缺陷"的位置。

### 10.6 验证

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `--no-incremental` **0 警告 0 错误** |
| 测试 | **1253 通过**：Core 65 / **Ui 475**（+4）/ Infra 117 / Application 298 / Contract 296（另 2 条沙箱拦 `reg.exe`，环境性） |
| 视觉门禁 | **28/28 PASS，连续两次**（新增两张折叠态） |
| 反证 | 把 `IsRowActive` 改回 `Module?.IsSelected ?? IsActive` → 3 条新测试**全红**；把 `ShowRunDot` 改回 `=> IsRunning` → 折叠用例**红**。两处均已复原 |

### 10.7 仍未做

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| 折叠态 + 有服务运行 | ✅ **v2.3 已补**（见 §11） | 曾因截图环境无运行中服务而只有逻辑单测背书；v2.3 用运行态装饰器驱动真实链路，已出浅/深两套像素证据 |
| 真机高 DPI 观感 | ⚠️ CI 不可覆盖 | 见 10.5：不是"待办"，是工具边界 |
| 侧边栏浮层滚动条 | ✅ **v2.4 已定制**（见 §12） | 曾登记为"沿用 Fluent 默认细条、未主题化"；v2.4 按模板真实键名改为语义色，并把静止态从 1px 调到 2px |

---

## 十一、v2.3：运行态标记的像素证据

### 11.1 这一件为什么拖到最后

v2.2 的收尾清单里只有一条还带 ⚠️：**折叠态 + 有服务运行**。原因不是难做，而是
"本机没有真实运行中的服务"——`ShowRunDotFolded` 只有 `IsRunning` 为真时才绘制，
截图工具不启动任何进程，于是这一形态永远只有 `SidebarActiveStateTests` 的逻辑背书：
证明得了"开关对不对"，证明不了"画出来对不对"。

而它恰恰是全套界面里**布局余量最小**的形态：64px 侧边栏、48px 内容宽、
24px 底块上要压一个 7px 圆点外加 1px 描边。这种地方"逻辑正确"与"看起来正确"是两件事
（v2.1 的 monogram 只画出小截、FLY1505 的"有 bounds 但看不见"都栽在这里）。

### 11.2 做法：装饰器 + 真实事件链

三处决定，都不是随手选的：

1. **不新建一个空协调器，而是包装真实的那个**。`DesktopComposition` 把同一个
   `ILifecycleCoordinator` 同时交给侧栏门面、外壳（一键启停/运行计数）和诊断页。
   换成"自己实现一个什么都不知道的空壳"，这三个消费方读到的就是另一套事实，
   截出来的图与线上不同构——正是本工具早期"少注依赖导致按钮整排消失"那类错误的翻版。
   故 `DesktopComposition.Build` 新增一个可选参数（生产调用不传），工具传进去的是
   `RunningStateOverride(bootstrapper.Lifecycle, nginx)`：只回答"nginx 在跑"，其余全部转发。

2. **不直接改 `SidebarRow.ShowRunDot`，而是发 `ServiceStatusChanged` 事件**。
   走 `EventBus → MainViewModel.ApplyStatus → ModuleItem.OnStatusChanged → SidebarRow`
   这条线上同一条链路，才能顺带证明绑定确实通。直接改行的属性只能证明"我以为界面会变"。

3. **截图放在所有主窗口截图之后**（见 11.3 的第二次踩坑）。

状态栏的运行计数由窗口里的 `DispatcherTimer` 刷新，headless 下不 tick，故显式调
`Shell.RefreshSummary()`（同一个方法，不新造入口）。否则图上会出现"侧栏有圆点、
状态栏写 0 运行中"这种自相矛盾的证据。

### 11.3 两次踩坑

**第一次：拍出来是假的。** 圆点没画出来。原因不是绑定错，而是**列表虚拟化**：
nginx 在几十行之下，没滚到它那一行，那一行根本没被实例化。第一版图里唯一的
"运行中"痕迹是状态栏那颗绿点和"1 运行中"——而行内是干净的。如果不做像素检查，
这张图会作为"已覆盖"进基线，是比没有基线更坏的结果。

修法：`ScrollIntoView` 定位到目标行再拍，且定位失败就抛异常（不产出假证据）。

**第二次：取证污染了别人的基线。** 加上滚动后，`main-window.dark` 差 6 像素、
`main-window-folded.dark` 整列图标偏移。查像素发现是滚动条拇指长度变了 3px——
虚拟化列表滚动后 `Extent` 是**估算值**，滚一趟再滚回来，估算值不会精确还原。
这不是 bug，是虚拟化的固有行为，靠"滚回顶部"消不掉。

修法：把这一组搬到收尾专节（窄窗截图之后），任何残差都不可能落在别人的基线上。
搬完 28 张既有基线立刻回到全绿。

### 11.4 反证（两次，都只红该红的两张）

| 临时改法 | 结果 |
| :--- | :--- |
| `ShowRunDotFolded => false` | 只有 `main-window-folded-running` / `.dark` 变红，差异框恰是 **7×7**：浅 `(39,360)-(45,366)`、深 `(39,324)-(45,330)`，框内密度 82% |
| `ShowRunDot => false` | 只有 `main-window-running` / `.dark` 变红，差异框恰是 **6×6**：`(244,669)-(249,674)`，框内密度 100% |

两次都是"恰好只红那两张 + 框尺寸等于标记尺寸"，说明探针有真实信号、且**只**指向这个标记。
复原后 32/32 全绿。

### 11.5 顺手修的一条无关 flaky

全量并行时 `CustomerModuleConfigEditingTests.Switching_selected_config_auto_loads_new_file`
偶发失败：它靠"轮询最多 1 秒"等一个即发即忘的 `LoadConfigAsync`，而 5 个测试程序集
同时跑（Contract 还在起进程）时 `Task.Delay` 的实际间隔被拉长。单跑该测试类 8/8 通过。
**断言一字未改**，只把等待预算 1s → 5s 并写明原因——把调度抖动误判成功能回归，比放宽等待更有害。

### 11.6 验证

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `--no-incremental` **0 警告 0 错误** |
| 测试 | **1251 通过**：Core 65 / Ui 475 / Infra 117 / Application 298 / Contract 296（另 2 条沙箱拦 `reg.exe`，环境性） |
| 视觉门禁 | **32/32 PASS，连续两次**（新增 4 张：运行态 × 折叠/展开 × 浅/深） |
| 反证 | 见 11.4：判据置 false 后，各自只红 2 张，差异框等于标记尺寸；均已复原 |
| 像素实测 | 展开态圆点 6×6 于 `(244,669)`（行尾、Auto 列）；折叠态角标 7×7 跨在底块右上角，含 1px 侧栏底色描边 |

### 11.7 仍未做

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| 侧边栏浮层滚动条 | ✅ **v2.4 已定制**（见 §12） | 与 10.7 同一条。上一轮曾起过一版令牌（只在 `Theme.cs` 写了浅色四个色值），因既无深色定义也无任何 XAML 引用、且无法验证 Fluent 模板到底认哪组资源键，**整组撤掉**而不是留半成品。v2.4 先把模板读清楚再动手，见 §12.1 |
| 真机高 DPI 观感 | ⚠️ CI 不可覆盖 | 见 10.5 |
| 运行中 + 窄窗 / 多服务并存 | — | 未出图。前者与展开态同构（圆点在 Auto 列，窄窗只是更早触发省略号），后者差异在"行尾出现多个圆点"，视觉上不构成新形态；若后续接入真实服务列表再补 |

---

## 十二、v2.4：滚动条主题化（2026-12-03 追加）

### 12.1 上一轮为什么撤、这一轮凭什么做

上一轮卡住的不是"配色不好选"，而是**不知道模板认哪组键**：Fluent 的滚动条没有直接暴露
`Thumb.Background`，颜色全走 `DynamicResource` 插槽。凭直觉填一组键，改完像素一模一样，
既证明不了"生效了"，也证明不了"没生效"——留着就是死代码加一张会骗人的差异图，所以整组撤掉。

这一轮先把模板读清楚再动手。Avalonia 11.2.0 `Avalonia.Themes.Fluent/Controls/ScrollBar.xaml`
里的事实（逐条对照过，不是推测）：

| 状态 | 键 | 由谁设置 |
| :--- | :--- | :--- |
| 静止（小态） | `ScrollBarPanningThumbBackground` | ControlTheme `FluentScrollBarThumb` 的 `Background` Setter |
| 悬停 | `ScrollBarThumbFillPointerOver` | `FluentScrollBarThumb` 的 `^:pointerover` 样式 |
| 按下 | `ScrollBarThumbFillPressed` | `^:pressed` 样式 |
| 禁用 | `ScrollBarThumbFillDisabled` | `^:disabled` 样式 |
| 展开（指针进入/拖动） | `ScrollBarThumbBackgroundColor` | `ScrollBar` 的 `^[IsExpanded=true] /template/ Thumb` 样式 |
| 轨道（仅展开态显形） | `ScrollBarTrackFill` / `ScrollBarTrackFillPointerOver` / `ScrollBarTrackStroke` | 模板内 `Rectangle#TrackRect` |
| 展开态槽底 | `ScrollBarBackgroundPointerOver` | `^[IsExpanded=true] /template/ Grid#Root` |

关键一条：静止态用的是 **`ScrollBarPanningThumbBackground`**（"panning"），
不是名字更像的 `ScrollBarThumbBackground`。差一个词，效果是"改了但没生效"。

### 12.2 配色：不新增色系，复用文字三级阶梯

滚动条不是新材质，它就是一条装饰性指示。色板里已有"三级文字"这一档，再为它新增一套
浅/深色值，等于多一份要同步维护的东西。映射如下（对比度为与侧边栏底色 `#FBFCFD` / `#17191E` 的实测值）：

| 状态 | 语义色 | 浅色 | 深色 | 对比度（浅/深） |
| :--- | :--- | :--- | :--- | :--- |
| 静止 | TextTertiary | `#8A919C` | `#737A85` | 3.1:1 / 4.1:1 |
| 悬停 | TextSecondary | `#5F6672` | `#A3A9B3` | 5.6:1 / 7.4:1 |
| 按下 / 展开 | TextSecondary | 同上 | 同上 | 同上 |
| 禁用 | BorderStrong | `#D5DAE1` | `#3B414B` | 更弱，不诱导拖动 |
| 轨道 | Border / BorderStrong | `#E4E7EC` / `#D5DAE1` | `#2A2E36` / `#3B414B` | 仅展开态可见 |
| 展开态槽底 | SurfaceAlt | `#F7F8FA` | `#15171B` | 比侧栏亮/暗一档，读作凹槽 |

静止态 3.1:1 是刻意选的：WCAG 对非文本 UI 元素的下限是 3:1，再淡就等于没有；
再深就会像上一轮那样，在 64px 侧栏边上读成"一条系统的灰边"。

### 12.3 几何：静止态 1px → 2px（实测关系，不是推断）

顺手想解决"拇指贴着分隔线"的问题，于是给拇指加了右边距。结果与直觉相反，实测：

| 拇指右边距 | 静止态可见宽度 | 位置 |
| :--- | :--- | :--- |
| 0（原状） | 1px | x=63 |
| 2 | 2px | x=62..63 |
| 4 | 3px | x=61..63 |

右缘始终贴在 x=63。原因：Fluent 的"小态"拇指是**右缘锚定 + 0.5 缩放**的，
右边距等价于**加宽**而不是内缩。取 2px（与 Win11 浮层滚动条同一量级，比 1px 更易辨认）。
悬停展开后的宽度按同一规则推算是 4px，但 headless 造不出指针悬停，**没有截图**，登记为未验证项。

**没能做到的**：拇指与分隔线之间的缝隙。要留缝只能把整条 `ScrollBar` 左移，
那会牵动 10px 槽位的占位，属于布局改动，本轮不做（登记在 12.7）。

顺带删掉 `Styles/Core.axaml` 里的 `ScrollViewer.slim`：全仓没有任何地方挂过 `slim` 类
（只有定义、没有引用），留着会让人以为侧栏已经是 6px。

### 12.4 证据：差异只落在滚动条那两列

改前 → 改后（同一像素点，折叠态、100% DPI）：

| 位置 | 改前 | 改后 | 说明 |
| :--- | :--- | :--- | :--- |
| 浅色 x=63（折叠） | `(122,122,122)` `#7A7A7A` | x=62..63 `(138,145,156)` `#8A919C` | Fluent 中性灰 → TextTertiary |
| 深色 x=63（折叠） | `(133,133,133)` `#858585` | x=62..63 `(115,122,133)` `#737A85` | Fluent 中性灰 → TextTertiary（深） |
| 浅色 x=267（展开侧栏） | `(149,150,150)` | x=266..267 `(161,168,177)`+`(138,145,156)` | 抗锯齿边 + 实色 |

32 张基线逐张比对新旧：**19 张有差异、13 张 0 差异**。差异只出现在几条 **2 列宽**的竖带上
（折叠侧栏 `62..63`、展开侧栏 `266..267`、内容区 `1086..1087` / `1089..1090` / `1098..1099` / `729..730`），
没有任何横向位移——包围盒被两条竖带撑开，但**差异列集合本身就只有这些列**。
这条比"32/32 PASS"更能说明问题：PASS 只证明"和基线一致"，
逐列差异才证明"变的是滚动条，没顺手改坏布局"。

### 12.5 反证（两次，都只红该红的）

| 注入 | 结果 |
| :--- | :--- |
| 把 `ScrollBarPanningThumbBackground` 的 XAML 默认值改回 `#FF7A7A7A`，并把 `Brush.Border` 改错 1 位 | `ThemeTokenTests` 两条**全红**，消息精确到键与色值：`ScrollBarPanningThumbBackground 应指向 UiTheme.TextTertiary, but found #ff7a7a7a` / `Brush.Border 的 XAML 默认值 #ffe5e7ec 与 Theme.cs 的 #ffe4e7ec 不一致` |
| 注释掉 `App.cs` 里的 `SetBrush("ScrollBarPanningThumbBackground", …)` | 浅色仍是 `#8A919C`（XAML 默认值兜住），**深色也变成 `#8A919C`**（本该 `#737A85`）——证明"首帧"与"主题切换"是两条路径，缺一条就有一种情况是错的 |

第二条是这一轮最有价值的发现：如果只改 XAML 不改 `ApplyThemeResources`，深色主题下
滚动条会停在浅色值上；反之如果只改代码不改 XAML，启动首帧会闪一下系统灰。
两条路径都写、并且用 `ThemeTokenTests` 把"两份值必须相等"钉死，才不会漏。

### 12.6 验证

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `-c Release -warnaserror` **0 警告 0 错误** |
| 测试 | **1253 通过**：Core 65 / **Ui 477（+2）** / Infra 117 / Application 298 / Contract 296（另 2 条沙箱拦 `reg.exe`，环境性） |
| 视觉门禁 | **32/32 PASS**，写入基线后连续两次 |
| 新增测试 | `ThemeTokenTests` 2 条：App.axaml 的 `Brush.*` 与 `Theme.cs` 浅色常量逐键比对；Fluent 滚动条插槽键必须存在且指向既定语义色 |

### 12.7 仍未做

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| 拇指与分隔线之间的缝隙 | — | 需整条 `ScrollBar` 左移（会牵动槽位占位），当前是"2px 拇指紧贴 1px 分隔线"；视觉上可接受，登记备查 |
| 真机 125% / 150% 观感 | ⚠️ 工具边界 | 截图工具固定在 100% DPI（见 10.5）。拇指从 1px 变 2px 后，150% 下是 3 物理像素（整数、更稳），125% 下是 2.5（仍会取整）——只能真机看，不影响可用性 |
| 运行中 + 窄窗 / 多服务并存 | — | 未单独出图，判断不构成新形态（理由见 11.7） |

---

## 十三、v3：现代工作台（2026-12-15，参考上游 FlyEnv）

### 13.1 方向

在 v2「中性玻璃」的色板与层级之上，参考上游 FlyEnv 的"侧栏分组导航 + 顶部胶囊页签 + 高密度卡片列表"结构，做一轮**布局层**的现代化：

- **外壳**：标题栏 48px，品牌块用实心 Accent + 反色图标；侧栏选中行改为浅强调底（AccentSoft）+ 左侧 3px 强调竖条；顶部快捷按钮收进圆角工具槽；搜索框独立凹槽样式；折叠态保持图标列居中。
- **分段页签**：`SegmentControl` 轨道为 SurfaceAlt + 1px 描边，选中项为实心强调色胶囊（文字用 OnAccent，深色下不糊），未选中项仅 hover 提亮；内容区上移 10px 与页签条贴合。
- **页面卡片**：卡片圆角 14 / 内边距 20 / 1px 描边，页面外边距 24；`PageCardControl` 同步圆角与描边；新增 `Border.pill.accent`、`Border.row.row-hover` 与 `.stat-label/.stat-value.compact/.success/.info` 排版工具类。
- **服务总览**：顶部三块指标瓦片（已注册 / 运行中 / 已安装）先给全局结论，分类卡头带数量胶囊，服务行 8px 状态点 + 28px 图标底块 + 合并元信息（版本·PID·端口）+ 语义色状态文字 + 语义化启停按钮。
- **启动组**：双列选择卡片网格，整卡可点（清除 Fluent CheckBox 自带边线与白底），选中态 = AccentSoft 底 + Accent 描边 + 图标底块激活；页头显示已选计数胶囊。
- **服务管理**：顶部状态摘要卡（状态灯 + 运行摘要/端口 + 版本选择）→ 四块指标瓦片 → 动作卡片（主/次/危险语义）→ 状态条（完整诊断挂在 ToolTip）。
- **自定义模块页/管理页**：编辑区与列表区统一为卡片容器；配置/日志编辑器圆角 10；执行项与终端窗口同步圆角。

### 13.2 本批修掉的缺陷

| 缺陷 | 表现 | 根因 / 修法 |
| :--- | :--- | :--- |
| 总览分类数量胶囊空白 | 分类卡头右侧只有一个空圆圈 | `ModuleGroup.Items` 是数组，`Items.Count` 是显式接口实现，XAML 反射绑定取不到；新增 `ModuleGroup.Count`（=> Items.Count）并改绑 |
| 运行中仍显示「启动」按钮 | 概览行在运行态可能同时出现「停止」与「启动」 | 原来 Start 只看 `IsInstalled`；新增 `ModuleItem.ShowStart`（= IsInstalled && Runtime is null）并随 Runtime/IsInstalled 变更通知 |
| 深色下分段页签选中文字对比不足 | 浅强调底上白字发糊 | `SegmentControl` 选中文字改用 `UiTheme.OnAccent`（浅色=白、深色=深色），文本色由主题决定 |
| 概览运行计数不刷新 | 顶部指标与摘要不随状态事件更新 | `RefreshRunningCount` 同时通知 `ModuleSummary` 与 `InstalledCount` |

### 13.3 验证

| 项目 | 结果 |
| :--- | :--- |
| 构建 | `FlyEnv.Ui -c Release --no-restore` **0 警告 0 错误** |
| 测试 | 全解决方案 **1993 通过 / 0 失败**（Core 91、Ui 649、Infra 309、Application 591、Contract 306、Flow 26、E2E 21；E2E 另有 48 跳过） |
| 视觉门禁 | 40 张基线经 `--update` 重写后 `--check` **40/40 PASS**；`--self-test` 5 项通过；`--smoke` 40 张均渲染出内容 |
| 逐张目检 | 主窗口浅/深/窄/折叠/运行/通知、模块页浅/深/窄、服务总览浅/深、通用设置浅/深、诊断、AI 助手、定时任务、站点管理、自定义模块三页签/管理页/提权态、终端窗口 |

### 13.4 验证边界

- 像素基线来自 headless + Skia 真渲染，**不验证**真实 DWM 毛玻璃、真机 125%/150% DPI 缩放、UAC 弹窗与真实窗口控制按钮；
- 深色/折叠/窄窗/通知态均只通过同一 headless 管线出图，未在真实桌面逐一操作；
- 本轮未改主题 token 与语言包 key（复用既有 key），`ThemeTokenTests` / `ThemeBadgeContrastTests` / `LocalizationContractTests` 保持在全量测试中通过。
