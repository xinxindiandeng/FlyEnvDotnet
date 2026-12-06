using FluentAssertions;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Lifecycle.Preparers;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PlatformProfiles;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// Temporal 启动前置准备：发行包不提供可直接用的单机配置，首次启动必须按模板生成
/// （SQLite 数据落在安装根 data/），否则 temporal-server 缺少 --config-file 所指文件直接退出。
/// </summary>
public sealed class TemporalStartPreparerTests
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    [Fact(DisplayName = "首次启动：生成配置与数据目录，库路径为安装根绝对路径（正斜杠）")]
    public async Task Prepare_FirstRun_GeneratesConfigAndDataDir()
    {
        using var sandbox = new Sandbox();

        var result = await new TemporalStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("temporal"), "1.32.2", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        Directory.Exists(Path.Combine(sandbox.Root, "data")).Should().BeTrue();

        var yaml = File.ReadAllText(Path.Combine(sandbox.Root, "config", "temporal-server.yaml"));
        var expectedDir = Path.Combine(sandbox.Root, "data").Replace('\\', '/');
        yaml.Should().Contain($"databaseName: \"{expectedDir}/default.db\"")
            .And.Contain($"databaseName: \"{expectedDir}/visibility.db\"")
            .And.Contain("grpcPort: 7233")
            .And.NotContain("\\", "YAML 双引号标量里反斜杠是转义符，路径必须统一为正斜杠");
    }

    [Fact(DisplayName = "重复启动：已有配置（用户可能改过）不被覆盖")]
    public async Task Prepare_ExistingConfig_IsUntouched()
    {
        using var sandbox = new Sandbox();
        var configFile = Path.Combine(sandbox.Root, "config", "temporal-server.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
        const string custom = "log:\n  level: debug\n";
        File.WriteAllText(configFile, custom);

        var result = await new TemporalStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("temporal"), "1.32.2", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllText(configFile).Should().Be(custom);
    }

    private sealed class Sandbox : IDisposable
    {
        public Sandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "flyenv-temporal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清理失败可忽略。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }
}
