using FluentAssertions;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Lifecycle.Preparers;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PlatformProfiles;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// Elasticsearch 启动前置准备：首次启动被中断后留下的残缺安全配置必须能被自愈，
/// 否则之后每次启动都死在 SSLService（且报错看不出根因）。
/// </summary>
public sealed class ElasticsearchStartPreparerTests
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    [Fact(DisplayName = "首次启动中断的残缺配置 → 截掉自动配置块，下次启动可重新生成")]
    public async Task Prepare_TornAutoConfig_IsTruncated()
    {
        using var sandbox = new Sandbox();
        var yml = Path.Combine(sandbox.Root, "config", "elasticsearch.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(yml)!);
        File.WriteAllText(yml,
            "# 发行版原有内容\ncluster.name: flyenv\n\n" +
            "# generated to configure Elasticsearch security features on 05-12-2026 18:23:30\n" +
            "xpack.security.enabled: true\n" +
            "xpack.security.transport.ssl:\n  keystore.secure_password: abc\n" +
            "xpack.security.transport.ssl.truststore.secure_password: def\n");

        var result = await new ElasticsearchStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("elasticsearch"), "9.5.7", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var repaired = File.ReadAllText(yml);
        repaired.Should().Contain("cluster.name: flyenv", "用户/发行版原有配置必须保留")
            .And.NotContain("generated to configure", "自动配置块应被整块截掉")
            .And.NotContain("secure_password");
    }

    [Fact(DisplayName = "健康配置（含生效的 xpack 键）→ 内容与密钥零改动")]
    public async Task Prepare_HealthyConfig_IsUntouched()
    {
        using var sandbox = new Sandbox();
        var yml = Path.Combine(sandbox.Root, "config", "elasticsearch.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(yml)!);
        const string healthy =
            "# generated to configure Elasticsearch security features on 05-12-2026 18:23:30\n" +
            "xpack.security.enabled: true\n" +
            "xpack.security.transport.ssl:\n  enabled: true\n  keystore.path: certs/transport.p12\n";
        File.WriteAllText(yml, healthy);
        var keystore = Path.Combine(sandbox.Root, "config", "elasticsearch.keystore");
        File.WriteAllText(keystore, "secret");
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "config", "certs"));

        var result = await new ElasticsearchStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("elasticsearch"), "9.5.7", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllText(yml).Should().Be(healthy);
        File.Exists(keystore).Should().BeTrue("健康安装的密钥不能被动");
    }

    [Fact(DisplayName = "重复解压：瘦 yml（仅注释提到 xpack）+ 旧 keystore/certs → 成对清除")]
    public async Task Prepare_StaleGeneratedState_IsReset()
    {
        using var sandbox = new Sandbox();
        var configDir = Path.Combine(sandbox.Root, "config");
        Directory.CreateDirectory(configDir);
        // 发行版原样 yml：xpack 只出现在注释里，没有生效配置。
        const string pristine =
            "# 发行版原样配置\ncluster.name: elasticsearch\n#xpack.security.enabled: true\n";
        File.WriteAllText(Path.Combine(configDir, "elasticsearch.yml"), pristine);

        var keystore = Path.Combine(configDir, "elasticsearch.keystore");
        File.WriteAllText(keystore, "stale");
        var certs = Path.Combine(configDir, "certs");
        Directory.CreateDirectory(certs);
        File.WriteAllText(Path.Combine(certs, "transport.p12"), "stale-cert");

        var result = await new ElasticsearchStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("elasticsearch"), "9.5.7", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.Exists(keystore).Should().BeFalse("旧密钥与新 yml 不一致，必须清除");
        Directory.Exists(certs).Should().BeFalse("证书与密钥成对生成，必须一起清除");
        File.ReadAllText(Path.Combine(configDir, "elasticsearch.yml")).Should().Be(pristine, "yml 本身不动");
    }

    [Fact(DisplayName = "配置文件不存在（尚未解压完/被删）→ 直接放行")]
    public async Task Prepare_MissingConfig_IsNoOp()
    {
        using var sandbox = new Sandbox();

        var result = await new ElasticsearchStartPreparer(Logger).PrepareAsync(
            new ServiceStartContext(new ModuleFlag("elasticsearch"), "9.5.7", sandbox.Root, new PlatformSection()),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.Exists(Path.Combine(sandbox.Root, "config", "elasticsearch.yml")).Should().BeFalse();
    }

    private sealed class Sandbox : IDisposable
    {
        public Sandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "flyenv-es-" + Guid.NewGuid().ToString("N"));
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
