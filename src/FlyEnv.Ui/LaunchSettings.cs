using System.Globalization;
using System.Text.Json;

namespace FlyEnv.Ui;

/// <summary>
/// 启动行为设置快照（settings.json 中与"启动/退出"相关的键）：
/// <c>startServicesOnLaunch</c>（启动应用时自动启动上次运行的服务）、
/// <c>launchOnStartup</c>（开机自启）、<c>autoCheckUpdates</c>（启动检查更新）、
/// <c>autoHide</c>（启动后隐藏主界面，仅托盘）、<c>closeToTray</c>（关闭窗口缩小到托盘）、
/// <c>uiFont</c>（界面字体）、<c>codeFont</c>/<c>codeFontSize</c>（代码字体）。
/// 宿主在建 VM 前读取，值仅 true/false 字符串。
/// </summary>
public sealed record LaunchSettings
{
    /// <summary>启动应用时自动执行"全部启动"（默认 false——避免开发机每次启动拉起全部服务）。</summary>
    public bool StartServicesOnLaunch { get; init; }

    /// <summary>开机自启（默认 false）。</summary>
    public bool LaunchOnStartup { get; init; }

    /// <summary>启动后隐藏主界面、仅保留托盘图标（对应 demo Setup/AutoHide；默认 false）。</summary>
    public bool AutoHide { get; init; }

    /// <summary>关闭窗口时缩小到托盘（默认 true；false=关闭即停服退出）。</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>启动时自动检查软件更新（对应 demo AutoUpdate 的 autoCheck；默认 false）。</summary>
    public bool AutoCheckUpdates { get; init; }

    /// <summary>界面字体族（空=系统默认；经 FontManagerOptions 应用，重启生效）。</summary>
    public string UiFont { get; init; } = string.Empty;

    /// <summary>代码字体族（空=内置等宽；启动经 CodeFontManager 应用）。</summary>
    public string CodeFont { get; init; } = string.Empty;

    /// <summary>代码字号（≤0 或缺省=默认；启动经 CodeFontManager 应用）。</summary>
    public double CodeFontSize { get; init; } = CodeFontManager.DefaultFontSize;

    /// <summary>从 settings.json 读取（缺失/损坏回退默认 false，不阻塞启动）。</summary>
    public static LaunchSettings Read(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath))
                return new LaunchSettings();

            using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
            var root = document.RootElement;
            return new LaunchSettings
            {
                StartServicesOnLaunch = TryGetFlag(root, "startServicesOnLaunch"),
                LaunchOnStartup = TryGetFlag(root, "launchOnStartup"),
                AutoCheckUpdates = TryGetFlag(root, "autoCheckUpdates"),
                AutoHide = TryGetFlag(root, "autoHide"),
                CloseToTray = TryGetFlag(root, "closeToTray", true),
                UiFont = root.TryGetProperty("uiFont", out var font)
                    ? font.GetString() ?? string.Empty
                    : string.Empty,
                CodeFont = root.TryGetProperty("codeFont", out var codeFont)
                    ? codeFont.GetString() ?? string.Empty
                    : string.Empty,
                CodeFontSize = TryGetNumber(root, "codeFontSize", CodeFontManager.DefaultFontSize),
            };
        }
        catch (Exception)
        {
            return new LaunchSettings(); // 缺失/损坏 → 默认，不阻塞启动。
        }
    }

    // 读取布尔标志（值形如 "true"/"false" 字符串；缺失/类型不符 → fallback）。
    private static bool TryGetFlag(JsonElement root, string name, bool fallback = false)
        => root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && bool.TryParse(value.GetString(), out var flag)
            ? flag
            : fallback;

    // 读取数值设置（字符串型数字；缺失/非数字/≤0 一律回落默认，防单键损坏影响启动）。
    private static double TryGetNumber(JsonElement root, string name, double fallback)
        => root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && number > 0
            ? number
            : fallback;
}

/// <summary>
/// 开机自启执行器（宿主层）：写/删当前用户 Run 注册表键（HKCU\...\CurrentVersion\Run）。
/// 仅 Windows；经 reg.exe 免 NuGet 依赖（net10.0 纯 TFM 无 Microsoft.Win32.Registry）。
/// 在应用启动时按设置对齐系统状态（exe 路径变化后自动修正）。
/// </summary>
public static class StartupLauncher
{
    private const string RunKeyPath = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FlyEnv.NET";

    /// <summary>按设置对齐开机自启（非 Windows / exe 路径不可得 / reg 失败均静默降级，不阻塞启动）。</summary>
    /// <param name="enable">true=写入 Run 键；false=删除 Run 键。</param>
    public static void Apply(bool enable)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        try
        {
            if (enable)
            {
                var quoted = "\"" + exePath + "\"";
                RunReg($"add \"{RunKeyPath}\" /v \"{ValueName}\" /t REG_SZ /d {quoted} /f");
            }
            else
            {
                // 键不存在时 delete 返回非 0——删除语义不受影响。
                RunReg($"delete \"{RunKeyPath}\" /v \"{ValueName}\" /f");
            }
        }
        catch (Exception)
        {
            // 降级：注册表操作失败不影响应用启动（下次启动重试）。
        }
    }

    // 执行 reg.exe（静默；非 0 退出码不抛——delete 缺键属正常）。
    private static void RunReg(string arguments)
    {
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("reg.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        process?.WaitForExit(5000);
    }
}
