using FlyEnv.Application.Registry;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Modules.Generated;

namespace FlyEnv.ContractTests;

/// <summary>
/// 模块元数据契约（X7 单一事实源）：
/// 显示名必须与产品名一致；IsService 显式声明；生命周期集合与 IsService 集合完全相同。
/// </summary>
[Trait("Category", "Contract")]
public class ModuleMetadataContractTests
{
    private static readonly IReadOnlyList<ModuleDescriptor> Descriptors =
        ModuleCatalogGenerated.GeneratedModules();

    [Fact(DisplayName = "模块显示名：使用产品名而非 Flag 首字母")]
    public void DisplayNames_AreProductNames()
    {
        var byFlag = Descriptors.ToDictionary(d => d.Flag.Name, StringComparer.Ordinal);

        byFlag["dotnet"].DisplayName.Should().Be(".NET");
        byFlag["postgresql"].DisplayName.Should().Be("PostgreSQL");
        byFlag["node"].DisplayName.Should().Be("Node.js");
        byFlag["frpc"].DisplayName.Should().Be("frp Client");
        byFlag["golang"].DisplayName.Should().Be("Go");
    }

    [Fact(DisplayName = "IsService：工具型为 false，Other 类服务为 true")]
    public void ServiceFlags_AreExplicit()
    {
        var byFlag = Descriptors.ToDictionary(d => d.Flag.Name, StringComparer.Ordinal);

        byFlag["git"].IsService.Should().BeFalse();
        byFlag["composer"].IsService.Should().BeFalse();
        byFlag["sample-declarative"].IsService.Should().BeFalse();
        byFlag["emqx"].IsService.Should().BeTrue();
        byFlag["tomcat"].IsService.Should().BeTrue();
    }

    [Fact(DisplayName = "生命周期集合 == IsService 集合（禁止分类白名单双轨）")]
    public void LifecycleFlags_MatchIsService()
    {
        var catalog = new ModuleCatalog(Descriptors);
        var expected = Descriptors.Where(d => d.IsService).Select(d => d.Flag.Name).OrderBy(n => n, StringComparer.Ordinal);
        var actual = catalog.LifecycleFlags().Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal);

        actual.Should().Equal(expected);
    }

    [Fact(DisplayName = "Order：对齐 demo asideIndex（组内小者在前，未声明=末尾）")]
    public void Order_AlignsWithDemoAsideIndex()
    {
        var byFlag = Descriptors.ToDictionary(d => d.Flag.Name, StringComparer.Ordinal);

        // demo 抽样锚点（asideIndex）：组内相对顺序锁死，防排序回退为纯字典序。
        var webServer = Descriptors.Where(d => d.Category == ModuleCategory.WebServer)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        webServer.Should().Equal("apache", "nginx", "caddy", "frankenphp", "httpserver");

        var database = Descriptors.Where(d => d.Category == ModuleCategory.DataBaseServer)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        database.Should().Equal("mysql", "mariadb", "mongodb", "postgresql", "qdrant", "clickhouse", "neo4j");

        var languages = Descriptors.Where(d => d.Category == ModuleCategory.Language)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        languages.Should().Equal("php", "roadrunner", "swoole-cli", "node", "java", "bun", "deno", "dotnet", "erlang", "golang", "gradle", "perl", "ruby", "rust", "zig", "flutter", "python");

        // 对象存储组（rustfs 对齐 demo asideIndex 5）。
        var storage = Descriptors.Where(d => d.Category == ModuleCategory.ObjectStorage)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        storage.Should().Equal("minio", "rustfs");

        // AI 编码助手组（demo aiCoding，isService=false 的 CLI 工具型）。
        var aiCoding = Descriptors.Where(d => d.Category == ModuleCategory.AiCoding)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        aiCoding.Should().Equal("kimi", "claudecode", "codex", "opencode", "antigravity", "copilotcli");

        // AI 运行时组（cliproxyapi=1 + ollama=13 + n8n=100 + hermes=101）。
        var ai = Descriptors.Where(d => d.Category == ModuleCategory.Ai)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        ai.Should().Equal("cliproxyapi", "ollama", "n8n", "hermes");

        // 命令行工具组（git=21 + mkcert=23 + composer 未声明=末尾）。
        var console = Descriptors.Where(d => d.Category == ModuleCategory.Console)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        console.Should().Equal("git", "mkcert", "composer");

        // 服务治理组（consul/etcd=3 并列按名序 + temporal=50 + temporalcli=51 + nacos 未声明=末尾）。
        var governance = Descriptors.Where(d => d.Category == ModuleCategory.ServiceGovernance)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        governance.Should().Equal("consul", "etcd", "temporal", "temporalcli", "nacos");

        // FTP 服务器组（pureftpd=14 + ftpsrv=15）。
        var ftp = Descriptors.Where(d => d.Category == ModuleCategory.FtpServer)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        ftp.Should().Equal("pureftpd", "ftpsrv");

        // DNS 服务器组（numa=1 + adguardhome 未声明=末尾）。
        var dns = Descriptors.Where(d => d.Category == ModuleCategory.DnsServer)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        dns.Should().Equal("numa", "adguardhome");

        // 网络隧道组（cloudflared=20 + frpc/frps 未声明=末尾）。
        var tunnel = Descriptors.Where(d => d.Category == ModuleCategory.NetworkTunnel)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        tunnel.Should().Equal("cloudflared", "frpc", "frps");

        // 搜索引擎组（typesense 对齐 demo asideIndex 3，与 elasticsearch 并列按名序）。
        var search = Descriptors.Where(d => d.Category == ModuleCategory.SearchEngine)
            .OrderBy(d => d.Order).ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.Flag.Name).ToArray();
        search.Should().Equal("elasticsearch", "typesense", "zincsearch", "meilisearch", "solr");

        // 未声明 Order 的模块（demo 无对应）排组内末尾。
        byFlag["emqx"].Order.Should().Be(int.MaxValue);
        byFlag["composer"].Order.Should().Be(int.MaxValue);
        byFlag["tomcat"].Order.Should().Be(4);
    }

    [Fact(DisplayName = "Profile 与特性一致：module.app==flag，module.category==Category")]
    public async Task Profiles_MatchAttributeFacts()
    {
        // 事实源分工：平台/启动事实在 PlatformProfile.json；特性只留编译期注册信息。
        // 两边唯一重叠的是分类，故此处锁死 module.app==flag、module.category==Category，任一边改动而未同步即红灯。
        var byFlag = Descriptors.ToDictionary(d => d.Flag.Name, StringComparer.Ordinal);
        var profilesDir = Path.Combine(AppContext.BaseDirectory, "Profiles");
        Directory.Exists(profilesDir).Should().BeTrue("平台档案应随模块输出复制到测试目录");

        var loader = new PlatformProfileLoader();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(profilesDir))
        {
            var path = Path.Combine(dir, "PlatformProfile.json");
            if (!File.Exists(path))
                continue;

            var profile = await loader.LoadAsync(path, CancellationToken.None);

            // 档案必须对应一个已注册模块（module.app 即 flag 规范名）。
            byFlag.Should().ContainKey(profile.Module.App, $"档案 {dir} 的 module.app 必须对应已注册模块");
            // 分类不准许两份事实漂移：特性声明与 profile 声明必须逐字一致。
            byFlag[profile.Module.App].Category.ToString().Should().Be(
                profile.Module.Category, $"{profile.Module.App} 的分类在 [ServiceModule] 与 profile 中必须一致");
            // 同一 flag 只能有一份档案，避免加载顺序决定事实源。
            seen.Add(profile.Module.App).Should().BeTrue($"{profile.Module.App} 的 PlatformProfile 重复");
        }
    }
}
