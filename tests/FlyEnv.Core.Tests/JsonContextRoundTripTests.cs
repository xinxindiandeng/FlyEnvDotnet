using System.Text.Json;
using FluentAssertions;
using FlyEnv.Core.Json;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// FlyEnvJsonContext（源生成）序列化往返契约：AOT 兼容前提，禁止运行时反射。
/// 覆盖嵌套 record / enum / 集合 / record struct 等跨进程与存储复用的核心值对象。
/// </summary>
public class JsonContextRoundTripTests
{
    [Fact]
    public void ModuleDescriptor_round_trips_with_nested_flag()
    {
        var original = new ModuleDescriptor
        {
            Flag = ModuleFlags.Nginx,
            Category = ModuleCategory.WebServer,
            ImplementationType = "FlyEnv.Modules.Nginx.NginxModule, FlyEnv.Modules",
        };

        var json = JsonSerializer.Serialize(original, FlyEnvJsonContext.Default.ModuleDescriptor);
        var restored = JsonSerializer.Deserialize<ModuleDescriptor>(json, FlyEnvJsonContext.Default.ModuleDescriptor);

        restored.Should().NotBeNull();
        restored.Should().BeEquivalentTo(original);
    }

    [Fact]
    public void PackageIdentity_round_trips_with_flag_and_os_enum()
    {
        var original = new PackageIdentity
        {
            App = ModuleFlags.Php,
            Os = PlatformId.Linux,
            Arch = "x64",
            Libc = "glibc",
            Version = "8.2.0",
        };

        var json = JsonSerializer.Serialize(original, FlyEnvJsonContext.Default.PackageIdentity);
        var restored = JsonSerializer.Deserialize<PackageIdentity>(json, FlyEnvJsonContext.Default.PackageIdentity);

        restored.Should().BeEquivalentTo(original);
        restored!.IdentityKey.Should().Be(original.IdentityKey);
    }

    [Fact]
    public void Site_round_trips_with_module_flag_collection()
    {
        var original = new Site
        {
            Id = "s1",
            Name = "demo",
            Root = "/var/www",
            Port = 8080,
            Modules = new[] { ModuleFlags.Nginx, ModuleFlags.Php },
        };

        var json = JsonSerializer.Serialize(original, FlyEnvJsonContext.Default.Site);
        var restored = JsonSerializer.Deserialize<Site>(json, FlyEnvJsonContext.Default.Site);

        restored.Should().BeEquivalentTo(original);
    }

    [Fact]
    public void DatabaseConnectionInfo_round_trips()
    {
        var original = new DatabaseConnectionInfo
        {
            Host = "127.0.0.1",
            Port = 3306,
            Username = "root",
            Database = "flyenv",
            ConnectionString = "Server=127.0.0.1;Port=3306;Database=flyenv",
        };

        var json = JsonSerializer.Serialize(original, FlyEnvJsonContext.Default.DatabaseConnectionInfo);
        var restored = JsonSerializer.Deserialize<DatabaseConnectionInfo>(json, FlyEnvJsonContext.Default.DatabaseConnectionInfo);

        restored.Should().BeEquivalentTo(original);
    }

    [Fact]
    public void SoftInstalled_round_trips_with_nested_records_and_file_refs()
    {
        var original = new SoftInstalled
        {
            Flag = ModuleFlags.Redis,
            Version = new VersionId("7.2.0"),
            InstallPath = "/opt/redis",
            IsRunning = true,
            ConfigFiles = new[]
            {
                new FileRef { Path = "/opt/redis/redis.conf", Kind = "config", Exists = true },
            },
            LogFiles = new[]
            {
                new FileRef { Path = "/var/log/redis.log", Kind = "log", Exists = false },
            },
        };

        var json = JsonSerializer.Serialize(original, FlyEnvJsonContext.Default.SoftInstalled);
        var restored = JsonSerializer.Deserialize<SoftInstalled>(json, FlyEnvJsonContext.Default.SoftInstalled);

        restored.Should().BeEquivalentTo(original);
    }
}
