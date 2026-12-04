using Avalonia.Media;

namespace FlyEnv.Ui;

/// <summary>
/// 导航字形表（v2 矢量图标集）：16×16 网格、中心线、圆头描边。
///
/// 为什么换掉 emoji：emoji 的字形与配色由系统字体决定（Windows 上是彩色 Segoe UI Emoji），
/// 跨机器 / 跨 DPI 形状不一致，且**不随主题变色**——深色界面上那一排彩色块既不协调，
/// 也让视觉基线在不同机器上不可复现。矢量字形是描边几何，颜色由控件前景决定，深浅色自动跟随。
///
/// 为什么不用 <c>PathIcon</c>：它按"填充"绘制，而本套是**中心线**（几何本身不围合），
/// 填充会把线条画成实心块。这里统一用 <c>Path</c> + Stroke。
///
/// 几何按需解析并缓存（<see cref="Geometry.Parse"/> 不便宜，且每次绑定都会取一次）。
/// 纯静态数据，无反射（AOT 安全）。
/// </summary>
internal static class IconGlyphs
{
    // ---- 键（与 PageDescriptor.Icon 取值一致；新增页面时在此补一条，缺键会让底块空着） ----

    /// <summary>服务总览（层叠）。</summary>
    public const string Overview = "page:overview";

    /// <summary>AI 助手（星芒）。</summary>
    public const string Ai = "page:ai";

    /// <summary>定时任务（时钟）。</summary>
    public const string Cron = "page:cron";

    /// <summary>自定义模块管理（四宫格）。</summary>
    public const string Modules = "page:modules";

    /// <summary>启动组 / 站点分组（房子）。</summary>
    public const string Home = "page:home";

    /// <summary>设置（滑杆）。</summary>
    public const string Settings = "page:settings";

    /// <summary>诊断（脉搏）。</summary>
    public const string Diagnostics = "page:diagnostics";

    /// <summary>审计（清单 + 勾）。</summary>
    public const string Audit = "page:audit";

    /// <summary>日志中心（终端）。</summary>
    public const string Logs = "page:logs";

    /// <summary>更新（下载入托盘）。</summary>
    public const string Update = "page:update";

    /// <summary>关于（信息）。</summary>
    public const string About = "page:about";

    /// <summary>站点（浏览器窗口）。</summary>
    public const string Site = "page:site";

    /// <summary>PHP 扩展（插件六边形）。</summary>
    public const string PhpExtension = "page:php";

    // 所有字形都画在 2..14 之间：外层 16 的方框留 2 单位呼吸位，
    // 统一按 13px 缩放落入 24px 底块后，视觉大小基本一致（不逐个手调偏移）。
    private static readonly Dictionary<string, string> PathData = new(StringComparer.Ordinal)
    {
        [Overview] = "M2 5.8 L8 3.2 L14 5.8 L8 8.4 Z M2 9 L8 11.6 L14 9 M2 12.2 L8 14.8 L14 12.2",
        [Ai] = "M8 2.2 L9.5 6.5 L13.8 8 L9.5 9.5 L8 13.8 L6.5 9.5 L2.2 8 L6.5 6.5 Z",
        [Cron] = "M2 8 A6 6 0 1 1 14 8 A6 6 0 1 1 2 8 M8 4.6 L8 8.2 L10.8 9.6",
        [Modules] = "M2.4 2.4 H7 V7 H2.4 Z M9 2.4 H13.6 V7 H9 Z M2.4 9 H7 V13.6 H2.4 Z M9 9 H13.6 V13.6 H9 Z",
        [Home] = "M2.2 7.4 L8 2.8 L13.8 7.4 M4.2 5.9 V13.2 H11.8 V5.9",
        [Settings] = "M2.2 5.4 H13.8 M2.2 10.6 H13.8 " +
                     "M5.6 3.7 A1.7 1.7 0 1 1 5.6 7.1 A1.7 1.7 0 1 1 5.6 3.7 " +
                     "M10.4 8.9 A1.7 1.7 0 1 1 10.4 12.3 A1.7 1.7 0 1 1 10.4 8.9",
        [Diagnostics] = "M2 8 H5.2 L6.8 4.4 L9.4 11.6 L11 8 H14",
        [Audit] = "M2.2 4.4 H8.6 M2.2 8 H7.2 M2.2 11.6 H8.6 M10.2 11.4 L11.9 13.1 L14.2 10",
        [Logs] = "M2.2 3.4 H13.8 V12.6 H2.2 Z M5 6.4 L7 8.4 L5 10.4 M8.2 10.4 H11.2",
        [Update] = "M8 2.4 V9.6 M4.6 6.4 L8 9.8 L11.4 6.4 M2.4 12.6 H13.6",
        [About] = "M2 8 A6 6 0 1 1 14 8 A6 6 0 1 1 2 8 M8 7.2 V11.8 M8 4.9 V5.5",
        [Site] = "M2.2 3.4 H13.8 V12.6 H2.2 Z M2.2 6.2 H13.8",
        [PhpExtension] = "M8 2.2 L13.2 5.1 V10.9 L8 13.8 L2.8 10.9 V5.1 Z",
    };

    private static readonly Dictionary<string, Geometry> Cache = new(StringComparer.Ordinal);

    /// <summary>全部字形（键 → 路径数据；测试据此校验语法与覆盖率）。</summary>
    public static IReadOnlyDictionary<string, string> All => PathData;

    /// <summary>取字形几何（未知键返回 null：底块会空着，不抛异常——界面不因少一个图标崩掉）。</summary>
    /// <param name="key">字形键（<see cref="Overview"/> 等）。</param>
    public static Geometry? For(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;
            if (!PathData.TryGetValue(key, out var data))
                return null;
            var geometry = Geometry.Parse(data);
            Cache[key] = geometry;
            return geometry;
        }
    }
}
