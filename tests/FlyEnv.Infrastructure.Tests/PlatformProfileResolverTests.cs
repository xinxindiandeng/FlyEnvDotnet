using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// PlatformProfileResolver 契约测试（P2 I3 / 验收清单 3）。
/// libcVariants 匹配（musl/glibc 变体选择）、不匹配明确报错（Alpine 拦截）、
/// 非 Linux 跳过 libc 校验、缺平台节报错。
/// </summary>
public class PlatformProfileResolverTests
{
    private static PlatformProfile ProfileWithLibc(params string[] variants) => new()
    {
        Module = new ModuleProfile { App = "nginx", Category = "WebServer" },
        VersionProbe = new VersionProbeConfig { Command = "nginx", Regex = "nginx/(\\d+)" },
        Platforms = new Dictionary<string, PlatformSection>(StringComparer.OrdinalIgnoreCase)
        {
            ["win"] = Section(),
            ["linux"] = Section(variants),
            ["macos"] = Section(),
        },
    };

    private static PlatformSection Section(params string[] libcVariants) => new()
    {
        Package = new PackageRef { App = "nginx", LibcVariants = libcVariants },
        BinLayout = ["{root}/bin/nginx"],
        StartTemplate = "run",
        StopMode = "graceful",
    };

    [Fact(DisplayName = "Linux + libcVariants 含当前 musl：命中变体")]
    public void Resolve_LinuxMusl_Match()
    {
        var resolver = new PlatformProfileResolver();
        var platform = new StubPlatformInfo { Id = PlatformId.Linux, Libc = "musl" };

        var section = resolver.Resolve(ProfileWithLibc("glibc", "musl"), platform, out var errors);

        section.Should().NotBeNull();
        errors.Should().BeNull();
    }

    [Fact(DisplayName = "Linux + libcVariants 不含当前 musl：明确报错（Alpine 拦截）")]
    public void Resolve_LinuxMuslMismatch_Errors()
    {
        var resolver = new PlatformProfileResolver();
        var platform = new StubPlatformInfo { Id = PlatformId.Linux, Libc = "musl" };

        var section = resolver.Resolve(ProfileWithLibc("glibc"), platform, out var errors);

        section.Should().BeNull();
        errors.Should().NotBeNull().And.Contain(e => e.Contains("libc", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Windows：跳过 libc 校验，命中 win 节")]
    public void Resolve_Windows_IgnoresLibc()
    {
        var resolver = new PlatformProfileResolver();
        var platform = new StubPlatformInfo { Id = PlatformId.Windows, Libc = "-" };

        var section = resolver.Resolve(ProfileWithLibc("glibc"), platform, out var errors);

        section.Should().NotBeNull();
        errors.Should().BeNull();
    }

    [Fact(DisplayName = "缺平台节：报错并返回 null")]
    public void Resolve_MissingSection_Errors()
    {
        var resolver = new PlatformProfileResolver();
        var platform = new StubPlatformInfo { Id = PlatformId.MacOS };
        var profile = ProfileWithLibc("glibc");
        profile.Platforms.Remove("macos");

        var section = resolver.Resolve(profile, platform, out var errors);

        section.Should().BeNull();
        errors.Should().NotBeNull().And.Contain(e => e.Contains("macos", StringComparison.Ordinal));
    }
}
