using Avalonia;
using Avalonia.Media;

namespace FlyEnv.Ui;

/// <summary>
/// 代码字体管理器（P8 界面 08，对应 demo CodeFont）。
/// 代码/日志/配置/审计文本框统一走 <c>TextBox.code</c> 样式，其字体族与字号经
/// App.Resources 的 <c>CodeFontFamily</c> / <c>CodeFontSize</c> 以 DynamicResource 引用；
/// 本类在启动与设置变更时覆盖这两个资源，保存后即时跟随。
/// 空字体族回退内置等宽字体，字号 ≤ 0 回退默认——保证任何设置值都不会让文本不可读。
/// </summary>
public static class CodeFontManager
{
    /// <summary>默认等宽字体族（三平台常见等宽字体，Avalonia 按序回退）。</summary>
    public const string DefaultFontFamily = "Consolas, Courier New, monospace";

    /// <summary>默认代码字号。</summary>
    public const double DefaultFontSize = 12;

    /// <summary>
    /// 应用代码字体（须在 UI 线程调用）。
    /// 无 <see cref="Application.Current"/>（单测/无显示环境）时静默跳过，不抛异常。
    /// </summary>
    /// <param name="fontFamily">字体族（空=内置等宽）。</param>
    /// <param name="fontSize">字号（≤0=默认）。</param>
    public static void Apply(string? fontFamily, double fontSize)
    {
        // 全限定：本程序集命名空间为 FlyEnv.Ui，裸 Application 会优先命中 FlyEnv.Application 命名空间。
        var app = Avalonia.Application.Current;
        if (app is null)
            return;

        app.Resources["CodeFontFamily"] = new FontFamily(
            string.IsNullOrWhiteSpace(fontFamily) ? DefaultFontFamily : fontFamily);
        app.Resources["CodeFontSize"] = fontSize > 0 ? fontSize : DefaultFontSize;
    }
}
