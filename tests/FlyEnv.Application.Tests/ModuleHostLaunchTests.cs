using FlyEnv.Application.Orchestration;

namespace FlyEnv.Application.Tests;

/// <summary>
/// ModuleHost 启动方式的判据（发布工程）：**同目录有原生 exe 就用它，没有才退化到 dotnet + dll**。
/// <para>
/// 为什么值得单测：走错分支不会编译报错，也不会在开发机上出错（开发机一定有 .NET）——
/// 只有装到用户机器上才表现为「装好了但模块全起不来」。这类只在发布后才暴露的分支，
/// 必须用测试把判据钉住。
/// </para>
/// </summary>
public sealed class ModuleHostLaunchTests
{
    private static readonly string ExeName =
        OperatingSystem.IsWindows() ? "FlyEnv.Hosts.ModuleHost.exe" : "FlyEnv.Hosts.ModuleHost";

    [Fact]
    public void Resolve_prefers_native_host_beside_the_app()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "flyenv-launch-native");

        var (executable, arguments) = ModuleHostLaunch.Resolve(
            baseDir, path => path.EndsWith(ExeName, StringComparison.Ordinal));

        executable.Should().Be(Path.Combine(baseDir, ExeName), "部署包必须用随包分发的原生 exe");
        arguments.Should().BeEmpty("原生 exe 直接接收参数，不需要 dll 路径前缀");
        ModuleHostLaunch.IsNativeHost(executable).Should().BeTrue();
    }

    [Fact]
    public void Resolve_falls_back_to_dotnet_with_dll_prefix()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "flyenv-launch-dev");

        var (executable, arguments) = ModuleHostLaunch.Resolve(baseDir, _ => false);

        executable.Should().Be(ModuleHostLaunch.DotnetHost);
        arguments.Should().ContainSingle("开发期只传 dll 路径一个参数")
            .Which.Should().Be(Path.Combine(baseDir, "FlyEnv.Hosts.ModuleHost.dll"),
                "参数前缀必须是 dll 的绝对路径");
        ModuleHostLaunch.IsNativeHost(executable).Should().BeFalse();
    }

    [Fact]
    public void Resolve_uses_platform_specific_executable_name()
    {
        string? probed = null;
        var baseDir = Path.Combine(Path.GetTempPath(), "flyenv-launch-probe");

        ModuleHostLaunch.Resolve(baseDir, path => { probed = path; return false; });

        // 探测的就是本平台应有的名字：Windows 带 .exe，Unix 不带后缀。
        // 写死 ".exe" 会让 Linux/macOS 永远落到 dotnet 分支（等于发布包里没有原生宿主）。
        probed.Should().Be(Path.Combine(baseDir, ExeName));
        Path.GetFileName(probed!).Should().Be(ExeName);
    }
}
