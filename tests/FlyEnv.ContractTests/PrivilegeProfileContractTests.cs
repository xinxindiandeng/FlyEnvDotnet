using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;

namespace FlyEnv.ContractTests;

/// <summary>
/// 档案 <c>privileges</c> 字段契约（Linux rootless 的数据前提）。
///
/// <para>存在理由：<c>privileges</c> 长期是"填不填都行"的占位字段，全仓为 null。
/// 一旦它有消费者（启动前的端口特权门禁、<c>flyenv privilege status</c> 的清单），
/// 漏填就从"文档不全"升级成"用户看不到该执行哪条命令"。所以把它变成硬约束：</para>
/// <list type="bullet">
/// <item>值必须在受控词表内 —— 拼错（<c>net.bind.privilege</c>）会被当场判红，
///   而不是静默变成"无需特权"；</item>
/// <item>Unix 节声明了 &lt;1024 的端口，就必须声明 <c>net.bind.privileged</c> ——
///   这条把"档案声明"和"实际会发生 EACCES"绑在一起，防止新增模块时漏填。</item>
/// </list>
///
/// <para>为什么不要求 win 节也声明：Windows 没有特权端口概念，
/// 同一份 80 端口在 Windows 上普通用户就能绑。要求 win 也填会制造一条假约束。</para>
/// </summary>
[Trait("Category", "Contract")]
public class PrivilegeProfileContractTests
{
    // 内核默认的 ip_unprivileged_port_start；契约用固定值判定"是否特权端口"，
    // 不读本机 sysctl——契约测试要跨机器可重复。
    private const int DefaultUnprivilegedPortStart = PortPrivilegeDecision.DefaultUnprivilegedPortStart;

    private static async Task<IReadOnlyList<(string Dir, PlatformProfile Profile)>> LoadAllAsync()
    {
        var profilesDir = Path.Combine(AppContext.BaseDirectory, "Profiles");
        Directory.Exists(profilesDir).Should().BeTrue("平台档案应随模块输出复制到测试目录");

        var loader = new PlatformProfileLoader();
        var result = new List<(string, PlatformProfile)>();
        foreach (var dir in Directory.EnumerateDirectories(profilesDir).Order(StringComparer.Ordinal))
        {
            var path = Path.Combine(dir, "PlatformProfile.json");
            if (!File.Exists(path))
                continue;
            result.Add((Path.GetFileName(dir), await loader.LoadAsync(path, CancellationToken.None)));
        }

        result.Should().NotBeEmpty();
        return result;
    }

    [Fact(DisplayName = "privileges：取值必须在受控词表内（拼写错误即红灯）")]
    public async Task Privileges_UseKnownVocabulary()
    {
        foreach (var (dir, profile) in await LoadAllAsync())
        {
            foreach (var (os, section) in profile.Platforms)
            {
                PrivilegeTokens.IsKnownOrEmpty(section.Privileges).Should().BeTrue(
                    $"{dir} 的 {os}.privileges=\"{section.Privileges}\" 不在词表 {string.Join("/", PrivilegeTokens.All)} 内");
            }
        }
    }

    [Fact(DisplayName = "privileges：Unix 节声明 <1024 端口必须声明 net.bind.privileged")]
    public async Task Privileges_LowPortsRequireDeclaration()
    {
        var offenders = new List<string>();
        foreach (var (dir, profile) in await LoadAllAsync())
        {
            foreach (var os in new[] { "linux", "macos" })
            {
                if (!profile.Platforms.TryGetValue(os, out var section))
                    continue;

                var lowPorts = (section.Ports ?? Array.Empty<int>())
                    .Where(p => PortPrivilegeRules.IsPrivilegedPort(p, DefaultUnprivilegedPortStart))
                    .ToArray();
                if (lowPorts.Length == 0)
                    continue;

                if (!PrivilegeTokens.Has(section.Privileges, PrivilegeTokens.NetBindPrivileged))
                    offenders.Add($"{dir}.{os} 端口 [{string.Join(",", lowPorts)}]");
            }
        }

        offenders.Should().BeEmpty(
            $"这些模块在 Unix 上以普通用户启动会 bind() EACCES，必须声明 privileges=net.bind.privileged：{string.Join("；", offenders)}");
    }

    [Fact(DisplayName = "privileges：声明了令牌的模块确实存在特权端口（防死声明）")]
    public async Task Privileges_DeclaredTokenHasLowPorts()
    {
        // 反向检查：声明了 net.bind.privileged 却在任何平台节都没有 <1024 端口，
        // 说明档案在"防空洞"式地加令牌（照抄模板），会让 privilege status 列出一堆无需处理的模块。
        var dead = new List<string>();
        foreach (var (dir, profile) in await LoadAllAsync())
        {
            var declared = profile.Platforms.Values
                .Any(s => PrivilegeTokens.Has(s.Privileges, PrivilegeTokens.NetBindPrivileged));
            if (!declared)
                continue;

            var hasLow = profile.Platforms.Values
                .Any(s => (s.Ports ?? Array.Empty<int>())
                    .Any(p => PortPrivilegeRules.IsPrivilegedPort(p, DefaultUnprivilegedPortStart)));
            if (!hasLow)
                dead.Add(dir);
        }

        dead.Should().BeEmpty($"这些模块声明了 net.bind.privileged 却没有 <1024 端口：{string.Join("；", dead)}");
    }

    [Fact(DisplayName = "privileges：已知需要特权的模块清单（防止无声丢失）")]
    public async Task Privileges_KnownModulesDeclareToken()
    {
        // 锁定当前事实：这 6 个模块的默认端口在 1024 以下。新增模块不受此断言约束
        // （由上一条正向规则覆盖），但**删掉**这 6 个的声明会被这条抓住。
        var expected = new[] { "adguardhome", "apache", "caddy", "frankenphp", "nginx", "pureftpd" };
        var all = await LoadAllAsync();

        foreach (var app in expected)
        {
            var hit = all.FirstOrDefault(x => string.Equals(x.Profile.Module.App, app, StringComparison.Ordinal));
            hit.Profile.Should().NotBeNull($"模块 {app} 的档案应存在");
            var declared = hit.Profile.Platforms.Values
                .Any(s => PrivilegeTokens.Has(s.Privileges, PrivilegeTokens.NetBindPrivileged));
            declared.Should().BeTrue($"{app} 的默认端口在特权区间，必须声明 net.bind.privileged");
        }
    }
}
