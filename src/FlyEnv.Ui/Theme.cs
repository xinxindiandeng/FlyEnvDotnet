using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace FlyEnv.Ui;

/// <summary>
/// 主题色板（v2「中性玻璃」）：浅色 / 深色两套语义色 + 主题切换事件。
/// 设计方向（2026-12-02 改版）：中性灰阶承担层次，强调色只做"指示"不做"装饰"；
/// 玻璃感由「表面色阶 + 1px 描边 + 柔和投影 + 12px 圆角」表达，不依赖 DWM 实时模糊
/// （headless 截图无法渲染真实模糊，见 docs/FlyEnvDotnet-UI改版方案.md §3）。
///
/// 所有控件用 <see cref="UiTheme.Current"/> 取色：导航重建的页面构造时读取即自动适配；
/// 常驻控件（侧边栏/顶栏/状态栏）订阅 <see cref="Changed"/> 刷新，切换不重建窗口。
/// 纯静态数据 + 事件，无反射（AOT 安全）。
///
/// ⚠ App.axaml 的 Application.Resources 里有同名默认值（标签语言在 ApplyThemeResources
/// 之前解析，缺了会闪一帧默认色）。两处必须一致 —— ThemeTokenTests 会解析 App.axaml 逐键比对。
/// </summary>
public static class UiTheme
{
    private static bool _isDark;

    /// <summary>主题切换事件（UI 线程触发；常驻控件订阅刷新色值）。</summary>
    public static event Action? Changed;

    /// <summary>当前是否深色（false=浅色）。</summary>
    public static bool IsDark => _isDark;

    /// <summary>切换主题（UI 线程调用；浅/深二态）。</summary>
    /// <param name="dark">true=深色。</param>
    public static void SetDark(bool dark)
    {
        if (_isDark == dark)
            return;
        _isDark = dark;
        Changed?.Invoke();
    }

    // ---- 语义色（两套定义；ImmutableSolidColorBrush 无线程亲和，静态缓存可跨线程读取） ----

    /// <summary>窗口/内容区背景（中性灰阶的"地面"）。</summary>
    public static IBrush Background => Get(_isDark ? DarkBackground : LightBackground);

    /// <summary>侧边栏背景（比内容区亮一档，读作浮在底上的玻璃层）。</summary>
    public static IBrush SidebarBackground => Get(_isDark ? DarkSidebar : LightSidebar);

    /// <summary>卡片/面板表面（内容区内的前层）。</summary>
    public static IBrush Surface => Get(_isDark ? DarkSurface : LightSurface);

    /// <summary>次级表面（输入框底、表头、代码块、行内嵌槽）。</summary>
    public static IBrush SurfaceAlt => Get(_isDark ? DarkSurfaceAlt : LightSurfaceAlt);

    /// <summary>主文字色。</summary>
    public static IBrush TextPrimary => Get(_isDark ? DarkTextPrimary : LightTextPrimary);

    /// <summary>次要文字色（说明/提示/表头）。</summary>
    public static IBrush TextSecondary => Get(_isDark ? DarkTextSecondary : LightTextSecondary);

    /// <summary>三级文字色（占位、时间戳等装饰性信息；不承载关键语义）。</summary>
    public static IBrush TextTertiary => Get(_isDark ? DarkTextTertiary : LightTextTertiary);

    /// <summary>强调/指示色（选中指示条、链接、焦点环）。中性方案里不做大面积填充。</summary>
    public static IBrush Accent => Get(_isDark ? DarkAccent : LightAccent);

    /// <summary>强调色的柔化底（选中行、当前页胶囊；低透明度，不抢文字）。</summary>
    public static IBrush AccentSoft => Get(_isDark ? DarkAccentSoft : LightAccentSoft);

    /// <summary>边框（细分隔线/卡片描边）。</summary>
    public static IBrush Border => Get(_isDark ? DarkBorder : LightBorder);

    /// <summary>强化边框（输入框、需要明确边界的容器）。</summary>
    public static IBrush BorderStrong => Get(_isDark ? DarkBorderStrong : LightBorderStrong);

    /// <summary>悬停背景（列表项/按钮 hover）。</summary>
    public static IBrush HoverBackground => Get(_isDark ? DarkHover : LightHover);

    /// <summary>选中背景（列表项/模块项选中）。</summary>
    public static IBrush SelectedBackground => Get(_isDark ? DarkSelected : LightSelected);

    /// <summary>成功（运行/健康/已下载）。</summary>
    public static IBrush Success => Get(_isDark ? DarkSuccess : LightSuccess);

    /// <summary>危险（崩溃/错误）。</summary>
    public static IBrush Danger => Get(_isDark ? DarkDanger : LightDanger);

    /// <summary>警告（降级/过渡态）。</summary>
    public static IBrush Warning => Get(_isDark ? DarkWarning : LightWarning);

    /// <summary>信息（接管/已安装/来源）。</summary>
    public static IBrush Info => Get(_isDark ? DarkInfo : LightInfo);

    /// <summary>徽章白字（浅色实心徽章通用；深色请改用 <see cref="BadgeSuccessText"/> 等成对色）。</summary>
    public static IBrush BadgeText => Get(BadgeTextColor);

    // ---- 徽章成对色（背景 + 文字必须一起取） ----
    // 为什么不能沿用「语义色当底 + 白字」（FLY1502）：深色的语义色是为了"在深底上可见"而被调亮的
    // （Success #4ADE9B / Info #7DA2FF），把白字压在它上面只有 1.9:1 / 2.4:1——徽章文字基本糊成一片。
    // 因此徽章底与字成对定义：深色 = 主色压暗当底 + 主色提亮当字（实测 6.7–7.9:1）；
    // 浅色 = 加深的实色底 + 白字（实测 5.6–6.1:1）。两组都过 WCAG AA 小字 4.5:1。

    /// <summary>徽章底色（成功）。</summary>
    public static IBrush BadgeSuccessBackground => Get(_isDark ? DarkBadgeSuccessBg : LightBadgeSuccessBg);

    /// <summary>徽章文字（成功）。</summary>
    public static IBrush BadgeSuccessText => Get(_isDark ? DarkBadgeSuccessText : BadgeTextColor);

    /// <summary>徽章底色（信息/来源）。</summary>
    public static IBrush BadgeInfoBackground => Get(_isDark ? DarkBadgeInfoBg : LightBadgeInfoBg);

    /// <summary>徽章文字（信息/来源）。</summary>
    public static IBrush BadgeInfoText => Get(_isDark ? DarkBadgeInfoText : BadgeTextColor);

    /// <summary>徽章底色（警告/需要管理员）。</summary>
    public static IBrush BadgeWarningBackground => Get(_isDark ? DarkBadgeWarningBg : LightBadgeWarningBg);

    /// <summary>徽章文字（警告/需要管理员）。</summary>
    public static IBrush BadgeWarningText => Get(_isDark ? DarkBadgeWarningText : BadgeTextColor);

    /// <summary>徽章底色（中性：未安装/已停用）。</summary>
    public static IBrush BadgeNeutralBackground => Get(_isDark ? DarkBadgeNeutralBg : LightBadgeNeutralBg);

    /// <summary>徽章文字（中性）。</summary>
    public static IBrush BadgeNeutralText => Get(_isDark ? DarkBadgeNeutralText : BadgeTextColor);

    /// <summary>强调色上的文字/图标色（浅色白字；深色强调色偏亮，必须用深字才够对比）。</summary>
    public static IBrush OnAccent => Get(_isDark ? DarkOnAccent : LightOnAccent);

    /// <summary>危险色的柔化底（hover 危险动作时；不改变文字色，只给一层淡红）。</summary>
    public static IBrush DangerSoft => Get(_isDark ? DarkDangerSoft : LightDangerSoft);

    /// <summary>玻璃层表面（半透明：真机叠在窗口底上会透出下层，截图下等价于近白/近黑）。</summary>
    public static IBrush GlassSurface => Get(_isDark ? DarkGlassSurface : LightGlassSurface);

    /// <summary>玻璃层描边（浅色用纯白高光，深色用低透明度白）。</summary>
    public static IBrush GlassBorder => Get(_isDark ? DarkGlassBorder : LightGlassBorder);

    /// <summary>曲线/自绘主色（与强调色同源，保证图表与界面同一套色）。</summary>
    public static IBrush Curve => Get(_isDark ? DarkCurve : LightCurve);

    // ---- 浅色 ----
    // 层次：Background(灰) < Sidebar(近白) < Surface(纯白)。
    // 越"靠前"的层越亮，是玻璃材质的读法；深色反过来（越靠前越亮，靠亮度差而非阴影分层）。

    private static readonly Color LightBackground = Color.FromRgb(244, 245, 247);   // #F4F5F7
    private static readonly Color LightSidebar = Color.FromRgb(251, 252, 253);      // #FBFCFD
    private static readonly Color LightSurface = Color.FromRgb(255, 255, 255);      // #FFFFFF
    private static readonly Color LightSurfaceAlt = Color.FromRgb(247, 248, 250);   // #F7F8FA
    private static readonly Color LightTextPrimary = Color.FromRgb(23, 24, 28);     // #17181C（17.8:1 on white）
    private static readonly Color LightTextSecondary = Color.FromRgb(95, 102, 114); // #5F6672（6.0:1 on white）
    private static readonly Color LightTextTertiary = Color.FromRgb(138, 145, 156); // #8A919C（装饰性）
    private static readonly Color LightAccent = Color.FromRgb(37, 99, 235);         // #2563EB（4.6:1 on white）
    private static readonly Color LightAccentSoft = Color.FromArgb(26, 37, 99, 235); // 强调色 10%
    private static readonly Color LightBorder = Color.FromRgb(228, 231, 236);       // #E4E7EC
    private static readonly Color LightBorderStrong = Color.FromRgb(213, 218, 225); // #D5DAE1
    private static readonly Color LightHover = Color.FromArgb(12, 23, 24, 28);      // rgba(23,24,28,.047)
    private static readonly Color LightSelected = Color.FromArgb(20, 23, 24, 28);   // rgba(23,24,28,.078)
    private static readonly Color LightSuccess = Color.FromRgb(15, 123, 79);        // #0F7B4F
    private static readonly Color LightDanger = Color.FromRgb(192, 57, 43);         // #C0392B
    private static readonly Color LightWarning = Color.FromRgb(154, 91, 0);         // #9A5B00
    private static readonly Color LightInfo = Color.FromRgb(29, 95, 208);           // #1D5FD0
    private static readonly Color LightCurve = Color.FromRgb(29, 95, 208);          // 与 Accent 同族，图表不跑偏
    private static readonly Color LightOnAccent = Color.FromRgb(255, 255, 255);     // 白字压 #2563EB = 4.6:1
    private static readonly Color LightDangerSoft = Color.FromArgb(26, 192, 57, 43);   // 危险色 10%
    private static readonly Color LightGlassSurface = Color.FromArgb(232, 255, 255, 255); // 91% 白
    private static readonly Color LightGlassBorder = Color.FromRgb(255, 255, 255);  // 纯白高光边
    // 徽章底：比同名语义色更深一档（语义色是"文字/图标色"，当底承载白字时不够深）。
    private static readonly Color LightBadgeSuccessBg = Color.FromRgb(18, 118, 74);   // 5.65:1 白字
    private static readonly Color LightBadgeInfoBg = Color.FromRgb(29, 95, 208);      // 5.83:1
    private static readonly Color LightBadgeWarningBg = Color.FromRgb(143, 85, 0);    // 6.06:1
    private static readonly Color LightBadgeNeutralBg = Color.FromRgb(95, 102, 114);  // 6.0:1

    // ---- 深色 ----
    // 层次：Background(#101114) < SurfaceAlt < Sidebar < Surface(#1C1F25)。
    // 深色不许用重阴影，靠"越靠前越亮" + 1px 亮边分出层次。

    private static readonly Color DarkBackground = Color.FromRgb(16, 17, 20);       // #101114
    private static readonly Color DarkSidebar = Color.FromRgb(23, 25, 30);          // #17191E
    private static readonly Color DarkSurface = Color.FromRgb(28, 31, 37);          // #1C1F25
    private static readonly Color DarkSurfaceAlt = Color.FromRgb(21, 23, 27);       // #15171B
    private static readonly Color DarkTextPrimary = Color.FromRgb(236, 237, 239);   // #ECEDEF（13:1 on surface）
    private static readonly Color DarkTextSecondary = Color.FromRgb(163, 169, 179); // #A3A9B3（6.4:1）
    private static readonly Color DarkTextTertiary = Color.FromRgb(115, 122, 133);  // #737A85
    private static readonly Color DarkAccent = Color.FromRgb(125, 162, 255);        // #7DA2FF
    private static readonly Color DarkAccentSoft = Color.FromArgb(36, 125, 162, 255);
    private static readonly Color DarkBorder = Color.FromRgb(42, 46, 54);           // #2A2E36
    private static readonly Color DarkBorderStrong = Color.FromRgb(59, 65, 75);     // #3B414B
    private static readonly Color DarkHover = Color.FromArgb(14, 255, 255, 255);    // rgba(255,255,255,.055)
    private static readonly Color DarkSelected = Color.FromArgb(24, 255, 255, 255); // rgba(255,255,255,.094)
    private static readonly Color DarkSuccess = Color.FromRgb(74, 222, 155);        // #4ADE9B
    private static readonly Color DarkDanger = Color.FromRgb(255, 128, 121);        // #FF8079
    private static readonly Color DarkWarning = Color.FromRgb(245, 190, 90);        // #F5BE5A
    private static readonly Color DarkInfo = Color.FromRgb(125, 162, 255);          // #7DA2FF
    private static readonly Color DarkCurve = Color.FromRgb(125, 162, 255);
    private static readonly Color DarkOnAccent = Color.FromRgb(11, 18, 32);         // 深字压浅蓝（13:1）
    private static readonly Color DarkDangerSoft = Color.FromArgb(36, 255, 128, 121); // 危险色 14%
    private static readonly Color DarkGlassSurface = Color.FromArgb(224, 28, 31, 37); // 88% 表面色
    private static readonly Color DarkGlassBorder = Color.FromArgb(51, 255, 255, 255); // 20% 白
    // 徽章：暗底 + 提亮字（实测 6.7–7.9:1，远高于 AA 小字线）。
    private static readonly Color DarkBadgeSuccessBg = Color.FromRgb(30, 59, 46);     // #1E3B2E
    private static readonly Color DarkBadgeSuccessText = Color.FromRgb(127, 227, 176); // #7FE3B0（7.86:1）
    private static readonly Color DarkBadgeInfoBg = Color.FromRgb(30, 48, 80);        // #1E3050
    private static readonly Color DarkBadgeInfoText = Color.FromRgb(168, 196, 255);   // #A8C4FF
    private static readonly Color DarkBadgeWarningBg = Color.FromRgb(61, 47, 20);     // #3D2F14
    private static readonly Color DarkBadgeWarningText = Color.FromRgb(245, 200, 120); // #F5C878
    private static readonly Color DarkBadgeNeutralBg = Color.FromRgb(45, 50, 58);     // #2D323A
    private static readonly Color DarkBadgeNeutralText = Color.FromRgb(190, 197, 207); // #BEC5CF

    private static readonly Color BadgeTextColor = Color.FromRgb(255, 255, 255);

    // 画刷静态缓存（key=ARGB）。Avalonia 12 的 SolidColorBrush 绑定创建线程，
    // 而主题色会被单测/后台线程读取，故缓存 Immutable 实现（无线程亲和、可安全共享）。
    private static readonly Dictionary<uint, IBrush> Cache = new();
    private static readonly object Gate = new();

    private static IBrush Get(Color color)
    {
        var key = color.ToUInt32();
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var brush))
                return brush;
            brush = new ImmutableSolidColorBrush(color);
            Cache[key] = brush;
            return brush;
        }
    }
}

/// <summary>
/// 主题刷新作用域：常驻控件（侧边栏/顶栏/状态栏/主窗口）订阅 <see cref="UiTheme.Changed"/>，
/// 在回调中重设本控件持有的主题色；Dispose 退订（与页面/控件生命周期绑定，防泄漏）。
/// </summary>
internal sealed class UiThemeScope : IDisposable
{
    private readonly Action _refresh;

    /// <summary>构造并订阅主题切换事件。</summary>
    /// <param name="refresh">主题切换回调（重设本控件主题色）。</param>
    public UiThemeScope(Action refresh)
    {
        _refresh = refresh;
        UiTheme.Changed += OnChanged;
    }

    /// <inheritdoc />
    public void Dispose() => UiTheme.Changed -= OnChanged;

    private void OnChanged() => _refresh();
}
