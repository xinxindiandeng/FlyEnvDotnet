using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Avalonia.Media;
using FlyEnv.Ui;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// App.axaml 的默认色值与 <see cref="UiTheme"/> 的浅色常量逐键一致（含 Fluent 插槽键）。
/// </summary>
/// <remarks>
/// 为什么需要这条：标签语言在 <c>App.ApplyThemeResources</c> 之前要先解析一遍资源
/// （否则启动首帧闪默认色），所以同一组色值在 XAML 与 C# 各存了一份。
/// 两份漂移不会编译报错、也不会让任何页面变红——只会在启动瞬间闪一下，
/// 或者更糟：改了 Theme.cs 却没改 XAML，首帧之后又被覆盖，看起来"生效了"，
/// 于是没人发现 XAML 那份是错的。<see cref="App"/> 的注释一直声称有这条测试，
/// 实际上并不存在（2026-12-03 补上）。
/// <para>
/// 第二段守的是 Fluent 插槽键：这些键名抄错一个字符不会报错，只会**静默无效**
/// ——滚动条仍是系统灰，像素上看不出"改过但没生效"。上一轮的滚动条改造就是因此撤掉的。
/// </para>
/// </remarks>
public class ThemeTokenTests
{
    /// <summary>App.axaml 里的 <c>Brush.*</c> 必须与 UiTheme 同名属性同色（浅色）。</summary>
    [Fact(DisplayName = "App.axaml 的语义色默认值与 Theme.cs 浅色常量一致")]
    public void Semantic_brushes_match_theme_constants()
    {
        var defaults = ReadAppDefaultBrushes();
        var original = UiTheme.IsDark;
        try
        {
            UiTheme.SetDark(false);

            var themeKeys = defaults.Keys.Where(k => k.StartsWith("Brush.", StringComparison.Ordinal)).ToList();
            themeKeys.Should().NotBeEmpty("App.axaml 应当声明语义色默认值");

            foreach (var key in themeKeys)
            {
                var name = key["Brush.".Length..];
                // 只有一处命名不同：XAML 的 Brush.WindowBackground 在 Theme.cs 里叫 Background
                // （它同时被 Window/内容区复用，加 Window 前缀反而误导）。其余必须同名。
                if (name == "WindowBackground")
                    name = "Background";

                var property = typeof(UiTheme).GetProperty(name, BindingFlags.Public | BindingFlags.Static);
                property.Should().NotBeNull($"{key} 在 UiTheme 里找不到同名属性——XAML 与代码已经对不上");

                var expected = ColorOf(property!.GetValue(null)!);
                defaults[key].Should().Be(
                    expected,
                    $"{key} 的 XAML 默认值 {defaults[key]} 与 Theme.cs 的 {expected} 不一致（首帧会闪色）");
            }
        }
        finally
        {
            UiTheme.SetDark(original);
        }
    }

    /// <summary>Fluent 滚动条插槽键必须存在，且映射到既定的语义色。</summary>
    [Fact(DisplayName = "Fluent 滚动条插槽键存在且指向语义色")]
    public void Scrollbar_slot_keys_map_to_semantic_tokens()
    {
        // 键名来源：Avalonia 11.2.0 `Avalonia.Themes.Fluent/Controls/ScrollBar.xaml`。
        // 注意静止态用的是 ScrollBarPanningThumbBackground（"panning"），不是 ScrollBarThumbBackground。
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ScrollBarPanningThumbBackground"] = nameof(UiTheme.TextTertiary),
            ["ScrollBarThumbFillPointerOver"] = nameof(UiTheme.TextSecondary),
            ["ScrollBarThumbFillPressed"] = nameof(UiTheme.TextSecondary),
            ["ScrollBarThumbBackgroundColor"] = nameof(UiTheme.TextSecondary),
            ["ScrollBarThumbFillDisabled"] = nameof(UiTheme.BorderStrong),
            ["ScrollBarTrackFill"] = nameof(UiTheme.Border),
            ["ScrollBarTrackFillPointerOver"] = nameof(UiTheme.BorderStrong),
            ["ScrollBarBackgroundPointerOver"] = nameof(UiTheme.SurfaceAlt),
        };

        var defaults = ReadAppDefaultBrushes();
        var original = UiTheme.IsDark;
        try
        {
            UiTheme.SetDark(false);

            foreach (var (key, token) in expected)
            {
                defaults.Should().ContainKey(key, $"App.axaml 缺 {key}：首帧会是 Fluent 的系统灰");

                var brush = (IBrush)typeof(UiTheme)
                    .GetProperty(token, BindingFlags.Public | BindingFlags.Static)!
                    .GetValue(null)!;
                defaults[key].Should().Be(ColorOf(brush), $"{key} 应指向 UiTheme.{token}");
            }

            // 轨道描边必须是全透明：留着 Fluent 的默认描边，展开态会多出一圈硬边。
            defaults.Should().ContainKey("ScrollBarTrackStroke");
            defaults["ScrollBarTrackStroke"].A.Should().Be(0, "轨道描边必须透明");
        }
        finally
        {
            UiTheme.SetDark(original);
        }
    }

    // 从 bin 目录向上找仓库根：与截图工具同一套定位法，避免依赖当前工作目录。
    private static Dictionary<string, Color> ReadAppDefaultBrushes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
            dir = dir.Parent;

        dir.Should().NotBeNull("找不到仓库根（FlyEnv.slnx）");
        var path = Path.Combine(dir!.FullName, "src", "FlyEnv.Ui", "App.axaml");
        File.Exists(path).Should().BeTrue(path + " 不存在");

        var xKey = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        var result = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var element in XDocument.Load(path).Descendants())
        {
            if (element.Name.LocalName != "SolidColorBrush")
                continue;
            var key = element.Attribute(xKey)?.Value;
            var color = element.Attribute("Color")?.Value;
            if (key is null || color is null)
                continue;
            result[key] = Color.Parse(color);
        }

        return result;
    }

    private static Color ColorOf(object brush)
        => brush is ISolidColorBrush solid
            ? solid.Color
            : throw new Xunit.Sdk.XunitException($"期望实色画刷，实际 {brush.GetType().Name}");
}
