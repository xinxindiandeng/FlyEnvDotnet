using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// hosts 回环名跳过 + DNS 刷新（2026-12-08 对照上游 <c>isLoopbackName</c> / <c>launchWindowsDnsRefresh</c>）。
/// </summary>
public sealed class HostsFileServiceLoopbackTests : IDisposable
{
    private readonly string _dir;
    private readonly string _hostsPath;
    private readonly FakeFlusher _flusher = new();

    public HostsFileServiceLoopbackTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "flyenv-hosts-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _hostsPath = Path.Combine(_dir, "hosts");
        File.WriteAllText(_hostsPath, "# 系统 hosts\n127.0.0.1 localhost\n::1 localhost\n");
    }

    /// <summary>localhost 由系统固有解析：写 hosts 既无必要，还要策划一次管理员授权（UAC）。</summary>
    [Theory(DisplayName = "回环名 → 不写 hosts（返回 false，文件字节不变）")]
    [InlineData("localhost")]
    [InlineData("LocalHost")]
    [InlineData("app.localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public async Task AddSite_LoopbackOnly_SkipsWrite(string domain)
    {
        var service = new HostsFileService(_hostsPath, _flusher);
        var before = await File.ReadAllTextAsync(_hostsPath);

        var wrote = await service.AddSiteAsync(domain, [], CancellationToken.None);

        wrote.Should().BeFalse();
        (await File.ReadAllTextAsync(_hostsPath)).Should().Be(before, "回环名不该动 hosts");
        _flusher.Calls.Should().Be(0, "没写就不必刷 DNS");
    }

    /// <summary>
    /// 回环主域名 + 非回环别名 → 必须写：别名要靠 hosts 才能解析。
    /// 这一行同时保留主域名——RemoveSiteAsync 是按「行内含该域名」定位要删的行的，
    /// 把主域名滤掉会让这条记录再也删不掉。
    /// </summary>
    [Fact(DisplayName = "回环主域名 + 非回环别名 → 照写，且行内保留主域名")]
    public async Task AddSite_LoopbackDomainWithRealAlias_Writes()
    {
        var service = new HostsFileService(_hostsPath, _flusher);

        var wrote = await service.AddSiteAsync("localhost", ["demo.test"], CancellationToken.None);

        wrote.Should().BeTrue();
        var lines = await File.ReadAllLinesAsync(_hostsPath);
        lines.Should().Contain("127.0.0.1 localhost demo.test");
        lines.Should().Contain("::1 localhost demo.test");

        // 能删：移除按域名定位，别名仍随行删除。
        (await service.RemoveSiteAsync("localhost", CancellationToken.None)).Should().BeTrue();
        (await File.ReadAllLinesAsync(_hostsPath)).Should().NotContain(l => l.Contains("demo.test"));
    }

    /// <summary>真正改到文件才刷 DNS；幂等跳过（第二遍已存在）不刷。</summary>
    [Fact(DisplayName = "DNS 刷新：仅在真实写入/移除后发生一次")]
    public async Task DnsFlush_OnlyOnActualChange()
    {
        var service = new HostsFileService(_hostsPath, _flusher);

        await service.AddSiteAsync("demo.test", [], CancellationToken.None);
        _flusher.Calls.Should().Be(1);

        await service.AddSiteAsync("demo.test", [], CancellationToken.None); // 幂等：无写入
        _flusher.Calls.Should().Be(1);

        await service.RemoveSiteAsync("demo.test", CancellationToken.None);
        _flusher.Calls.Should().Be(2);

        await service.RemoveSiteAsync("demo.test", CancellationToken.None); // 已不存在：无写入
        _flusher.Calls.Should().Be(2);
    }

    /// <summary>刷新失败（权限/命令缺失）不得把已经成功的 hosts 写入变成失败。</summary>
    [Fact(DisplayName = "DNS 刷新抛异常 → 写入仍算成功")]
    public async Task DnsFlush_Throws_WriteStillSucceeds()
    {
        var service = new HostsFileService(_hostsPath, new ThrowingFlusher());

        var wrote = await service.AddSiteAsync("demo.test", [], CancellationToken.None);

        wrote.Should().BeTrue();
        (await File.ReadAllLinesAsync(_hostsPath)).Should().Contain("127.0.0.1 demo.test");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }

    private sealed class FakeFlusher : IDnsCacheFlusher
    {
        public int Calls { get; private set; }

        public Task FlushAsync(CancellationToken ct)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingFlusher : IDnsCacheFlusher
    {
        public Task FlushAsync(CancellationToken ct) => throw new InvalidOperationException("ipconfig 不可用");
    }
}
