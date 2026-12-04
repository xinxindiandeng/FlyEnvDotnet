using FluentAssertions;
using FlyEnv.Core.PlatformProfiles;

namespace FlyEnv.Core.Tests;

/// <summary>
/// PlatformProfileValidator 契约测试（P2 M1.0 / §18.2）。
/// 规则：全平台节（win/linux/macos）必填、每节核心字段必填、版本探测必填；缺节即拒绝。
/// </summary>
public class PlatformProfileValidatorTests
{
    private static PlatformProfile ValidProfile() => new()
    {
        Module = new ModuleProfile { App = "nginx", Category = "WebServer", DisplayName = "Nginx" },
        VersionProbe = new VersionProbeConfig { Command = "nginx", Arguments = ["-v"], Regex = "nginx/(\\d+\\.\\d+\\.\\d+)" },
        Platforms = new Dictionary<string, PlatformSection>(StringComparer.OrdinalIgnoreCase)
        {
            ["win"] = Section(),
            ["linux"] = Section(),
            ["macos"] = Section(),
        },
    };

    private static PlatformSection Section() => new()
    {
        Package = new PackageRef { App = "nginx" },
        BinLayout = ["bin/nginx"],
        StartTemplate = "run",
        StopMode = "graceful",
    };

    [Fact(DisplayName = "合法档案：三平台节齐全 → 零错误")]
    public void Validate_ValidProfile_NoErrors()
        => PlatformProfileValidator.Validate(ValidProfile()).Should().BeEmpty();

    [Fact(DisplayName = "缺 linux 平台节 → 拒绝并指明缺节")]
    public void Validate_MissingPlatformSection_Rejected()
    {
        var profile = ValidProfile();
        profile.Platforms.Remove("linux");

        var errors = PlatformProfileValidator.Validate(profile);

        errors.Should().Contain(e => e.Contains("linux", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "win 节缺 binLayout → 拒绝")]
    public void Validate_MissingBinLayout_Rejected()
    {
        var profile = ValidProfile();
        profile.Platforms["win"] = Section() with { BinLayout = Array.Empty<string>() };

        var errors = PlatformProfileValidator.Validate(profile);

        errors.Should().Contain(e => e.Contains("binLayout", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "缺版本探测 → 拒绝")]
    public void Validate_MissingVersionProbe_Rejected()
    {
        var profile = ValidProfile();
        var modified = profile with { VersionProbe = new VersionProbeConfig() };

        var errors = PlatformProfileValidator.Validate(modified);

        errors.Should().Contain(e => e.Contains("versionProbe", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "空档案（null）→ 拒绝")]
    public void Validate_Null_Rejected()
        => PlatformProfileValidator.Validate(null).Should().NotBeEmpty();
}
