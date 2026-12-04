using System.IO;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 启动/退出设置读取单测：autoHide（启动隐藏到托盘）与 closeToTray（关闭即退出）。
/// 覆盖缺键默认、类型错误回落、文件缺失与 JSON 损坏（均不得抛出、不得阻塞启动）。
/// </summary>
public sealed class LaunchSettingsTests
{
    // 建临时 settings.json（唯一子目录，避免并行测试互相覆盖）。
    // 用 AppContext.BaseDirectory 而非 Path.GetTempPath：后者在裁剪环境下可能回落到不可写的 C:\WINDOWS。
    private static string TempSettings(string json)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "launch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact(DisplayName = "读取：autoHide/closeToTray 字符串布尔 → 原样解析")]
    public void Read_ParsesAutoHideAndCloseToTray()
    {
        var path = TempSettings("""{"autoHide":"true","closeToTray":"false"}""");

        var launch = LaunchSettings.Read(path);

        launch.AutoHide.Should().BeTrue();
        launch.CloseToTray.Should().BeFalse();
    }

    [Fact(DisplayName = "读取：缺键 → autoHide 默认 false、closeToTray 默认 true（关闭即托盘）")]
    public void Read_MissingKeys_UsesDefaults()
    {
        var launch = LaunchSettings.Read(TempSettings("{}"));

        launch.AutoHide.Should().BeFalse();
        launch.CloseToTray.Should().BeTrue();
    }

    [Fact(DisplayName = "读取：类型错误（数字/非布尔串）→ 回落默认，不误判为 true")]
    public void Read_InvalidValueTypes_FallBackToDefaults()
    {
        var launch = LaunchSettings.Read(TempSettings("""{"autoHide":1,"closeToTray":"yes"}"""));

        launch.AutoHide.Should().BeFalse();
        launch.CloseToTray.Should().BeTrue("值不可解析时保留既有语义：关闭缩托盘");
    }

    [Fact(DisplayName = "读取：文件缺失 / JSON 损坏 → 默认值且不抛出")]
    public void Read_MissingOrCorruptFile_DoesNotThrow()
    {
        var missing = Path.Combine(AppContext.BaseDirectory, "launch-tests",
            Guid.NewGuid().ToString("N"), "settings.json");
        Action missingAct = () =>
        {
            var launch = LaunchSettings.Read(missing);
            launch.AutoHide.Should().BeFalse();
            launch.CloseToTray.Should().BeTrue();
        };
        missingAct.Should().NotThrow();

        var corrupt = TempSettings("{ not json");
        Action corruptAct = () => LaunchSettings.Read(corrupt);
        corruptAct.Should().NotThrow();
        LaunchSettings.Read(corrupt).CloseToTray.Should().BeTrue();
    }
}
