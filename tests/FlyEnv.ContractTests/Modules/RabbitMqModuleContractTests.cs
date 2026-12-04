using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.RabbitMQ;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// RabbitMQ 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class RabbitMqModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "RabbitMQ Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("RabbitMQ", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "3.13.7", "3.13.7");
    }

    [Fact(DisplayName = "RabbitMQ 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "rabbitmq-3.13.7.zip",
            [("sbin/rabbitmq-server", "rabbitmq-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RabbitMqModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "rabbitmq-3.13.7");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("rabbitmq-3.13.7", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "rabbitmq", "rabbitmq-3.13.7", "sbin/rabbitmq-server")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "RabbitMQ 配置定位：统一约定 rabbitmq.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsRabbitmqConf()
    {
        var module = new RabbitMqModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "rabbitmq.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/rabbitmq.conf");
    }

    [Fact(DisplayName = "RabbitMQ 日志定位：统一约定 rabbit.log")]
    public void GetLogFiles_ReturnsRabbitLog()
    {
        var module = new RabbitMqModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "rabbit.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/rabbit.log");
    }
}
