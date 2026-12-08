using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// hosts 文件服务测试（A15 步骤②：幂等 + 备份 + 一键还原）。
/// </summary>
public class HostsFileServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _hostsPath;
    private readonly HostsFileService _service;

    /// <summary>每个测试独立临时 hosts 文件（不动真实系统文件）。</summary>
    public HostsFileServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "flyenv-hosts-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _hostsPath = Path.Combine(_dir, "hosts");
        File.WriteAllText(_hostsPath, "# 系统 hosts\n127.0.0.1 localhost\n::1 localhost\n");
        // Noop 刷新器：单测不该真的去刷本机 DNS 缓存（那是进程外副作用，且可能被安全策略拦）。
        _service = new HostsFileService(_hostsPath, NoopDnsCacheFlusher.Instance);
    }

    /// <summary>写入 → 行存在 + 首次自动备份 + 原内容保留。</summary>
    [Fact(DisplayName = "写入 → 行+备份+原内容保留")]
    public async Task AddSite_WritesEntryAndBacksUp()
    {
        var wrote = await _service.AddSiteAsync("demo.test", ["www.demo.test"], CancellationToken.None);

        wrote.Should().BeTrue();
        var hosts = await File.ReadAllTextAsync(_hostsPath);
        hosts.Should().Contain("127.0.0.1 demo.test www.demo.test");
        // IPv6 也必须登记：站点监听 [::] 时域名要能解析到 ::1。
        hosts.Should().Contain("::1 demo.test www.demo.test");
        hosts.Should().Contain(HostsFileService.BeginMarker).And.Contain(HostsFileService.EndMarker);
        // 原内容不受影响。
        hosts.Should().Contain("127.0.0.1 localhost").And.Contain("# 系统 hosts");
        // 备份 = 原始内容（FlyEnv 接入前）。
        File.Exists(_hostsPath + ".flyenv.bak").Should().BeTrue();
        (await File.ReadAllTextAsync(_hostsPath + ".flyenv.bak")).Should().NotContain("demo.test");
    }

    /// <summary>重复写入 → 幂等（false + 无重复行）。</summary>
    [Fact(DisplayName = "重复写入 → 幂等（单行）")]
    public async Task AddSite_Twice_Idempotent()
    {
        await _service.AddSiteAsync("demo.test", [], CancellationToken.None);
        var wroteAgain = await _service.AddSiteAsync("demo.test", [], CancellationToken.None);

        wroteAgain.Should().BeFalse("IPv4/IPv6 两行已存在须跳过");
        var lines = await File.ReadAllLinesAsync(_hostsPath);
        lines.Count(l => l.Contains("demo.test")).Should().Be(2, "每个域名写 127.0.0.1 与 ::1 两行");
    }

    /// <summary>移除 → 域名行消失，其它内容（含托管块标记与其它站点）保留。</summary>
    [Fact(DisplayName = "移除 → 域名行消失，其它保留")]
    public async Task RemoveSite_RemovesOnlyThatEntry()
    {
        await _service.AddSiteAsync("a.test", [], CancellationToken.None);
        await _service.AddSiteAsync("b.test", [], CancellationToken.None);

        var removed = await _service.RemoveSiteAsync("a.test", CancellationToken.None);

        removed.Should().BeTrue();
        var hosts = await File.ReadAllTextAsync(_hostsPath);
        hosts.Should().NotContain("a.test");
        hosts.Should().Contain("127.0.0.1 b.test").And.Contain("127.0.0.1 localhost");
    }

    /// <summary>一键还原 → hosts 恢复备份原始内容（解析失败兜底）。</summary>
    [Fact(DisplayName = "还原 → hosts 恢复备份原始内容")]
    public async Task RestoreBackup_RevertsToOriginal()
    {
        await _service.AddSiteAsync("demo.test", [], CancellationToken.None);

        await _service.RestoreBackupAsync(CancellationToken.None);

        (await File.ReadAllTextAsync(_hostsPath))
            .Should().Be("# 系统 hosts\n127.0.0.1 localhost\n::1 localhost\n", "须精确恢复原始内容");
    }

    /// <summary>块外同名行不得被删除（类注释承诺"块外内容永不触碰"）。</summary>
    [Fact(DisplayName = "移除 → 块外同名行不受影响")]
    public async Task RemoveSite_LeavesOutsideBlockUntouched()
    {
        // 用户手工添加的块外行（与 FlyEnv 站点同名）。
        await File.WriteAllTextAsync(
            _hostsPath,
            "# 系统 hosts\n127.0.0.1 localhost\n10.0.0.9 demo.test  # 用户自己的映射\n");
        await _service.AddSiteAsync("demo.test", [], CancellationToken.None);

        var removed = await _service.RemoveSiteAsync("demo.test", CancellationToken.None);

        removed.Should().BeTrue();
        var lines = await File.ReadAllLinesAsync(_hostsPath);
        lines.Should().Contain("10.0.0.9 demo.test  # 用户自己的映射", "块外行不是 FlyEnv 写的，不得删除");
        lines.Should().NotContain(l => l.StartsWith("127.0.0.1 demo.test", StringComparison.Ordinal));
    }

    /// <summary>无托管块时移除 → false（不应把整份 hosts 当托管内容处理）。</summary>
    [Fact(DisplayName = "移除 → 无托管块返回 false 且文件不变")]
    public async Task RemoveSite_NoManagedBlock_ReturnsFalseAndKeepsFile()
    {
        var before = await File.ReadAllTextAsync(_hostsPath);

        var removed = await _service.RemoveSiteAsync("demo.test", CancellationToken.None);

        removed.Should().BeFalse();
        (await File.ReadAllTextAsync(_hostsPath)).Should().Be(before);
    }

    /// <summary>别名变更 → 同域只留一行（旧行先移除，不产生重复）。</summary>
    [Fact(DisplayName = "别名变更 → 同域只留一行")]
    public async Task AddSite_AliasChanged_ReplacesOldLine()
    {
        await _service.AddSiteAsync("demo.test", ["www.demo.test"], CancellationToken.None);
        await _service.AddSiteAsync("demo.test", ["www.demo.test", "api.demo.test"], CancellationToken.None);

        var lines = await File.ReadAllLinesAsync(_hostsPath);
        lines.Count(l => l.StartsWith("127.0.0.1 demo.test", StringComparison.Ordinal))
            .Should().Be(1, "同域名只应保留最新一行");
        lines.Should().Contain("127.0.0.1 demo.test www.demo.test api.demo.test");
        lines.Should().Contain("::1 demo.test www.demo.test api.demo.test");
    }

    /// <summary>域名/别名含换行或空白 → 拒绝写入（防 hosts 行注入）。</summary>
    [Theory(DisplayName = "非法域名/别名 → 拒绝写入")]
    [InlineData("a.test\n0.0.0.0 evil.test", "")]
    [InlineData("a.test", "b.test\n0.0.0.0 evil.test")]
    [InlineData("a test", "")]
    public async Task AddSite_InvalidDomainOrAlias_Throws(string domain, string alias)
    {
        var act = () => _service.AddSiteAsync(domain, alias.Length == 0 ? [] : [alias], CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        (await File.ReadAllTextAsync(_hostsPath)).Should().NotContain("evil.test");
    }

    /// <summary>实现 IDisposable：清理临时目录。</summary>
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }
}
