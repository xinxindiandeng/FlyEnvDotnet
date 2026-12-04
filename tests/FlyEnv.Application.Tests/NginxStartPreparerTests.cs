using FluentAssertions;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Lifecycle.Preparers;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PlatformProfiles;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// nginx 启动前置准备：路径约束（Windows 版 nginx 不认非 ASCII 路径）与 vhost include 注入。
/// </summary>
public sealed class NginxStartPreparerTests
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    [Fact(DisplayName = "安装路径含中文 → 明确失败，而不是让 nginx 神秘秒退")]
    public async Task Prepare_NonAsciiInstallRoot_FailsWithReason()
    {
        var root = Path.Combine(Path.GetTempPath(), "学习demo", Guid.NewGuid().ToString("N"));
        var preparer = new NginxStartPreparer(Path.Combine(root, "vhost"), Logger);

        var result = await preparer.PrepareAsync(
            new ServiceStartContext(new ModuleFlag("nginx"), "1.28.3", root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Message.Should().Contain("非 ASCII");
    }
}
