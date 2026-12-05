using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程①：应用商店（增删改查 / 版本选择下载 / 下载进度）。
///
/// 这些用例走真实 <c>PackageManager</c>：源查询 → 下载（本地 HTTP）→ 校验 → 解压 → 索引登记。
/// 断言的对象是**索引与磁盘的真实状态**，不是「管理器说成功了」。
/// </summary>
public class AppStoreFlowTests
{
    private static readonly ModuleFlag Store = new("hbstore");

    [Fact(DisplayName = "应用商店：增（安装）→ 查（列表/按标识解析）→ 改（换版本）→ 删（移除）全链路")]
    public async Task Store_AddQueryUpdateRemove_FullLifecycle()
    {
        await using var fx = new FlowWorkspace();
        fx.WriteProfile(Store);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        fx.RegisterVersion(Store, "1.0.0", server.Url("/hb-1.0.0.zip"));
        fx.RegisterVersion(Store, "2.0.0", server.Url("/hb-2.0.0.zip"));

        // 查（在线）：两个版本都查得到，且按版本号可区分（版本选择的前提）。
        var versions = await fx.Packages.Manager.FetchVersionsAsync(Store, fx.Packages.Platform, CancellationToken.None);
        versions.Select(v => v.Version).Should().BeEquivalentTo(["1.0.0", "2.0.0"]);

        // 增：安装选中的版本。
        var install = await fx.InstallAsync(Store, "1.0.0", null, CancellationToken.None);
        install.Succeeded.Should().BeTrue(install.Error);
        install.ExtractDir.Should().Be(fx.ExtractDir(Store, "1.0.0"));

        // 查（已装）：索引里恰好一条 Installed，且版本正确。
        var afterFirst = await fx.Packages.Manager.ListAsync(Store, CancellationToken.None);
        afterFirst.Should().ContainSingle()
            .Which.State.Should().Be(PackageState.Installed);
        afterFirst[0].Identity.Version.Should().Be("1.0.0");

        // 查（按标识解析）：能按 (app/os/arch/libc/version) 精确取回，状态一致。
        var resolved = await fx.Packages.Manager.ResolveAsync(afterFirst[0].Identity, CancellationToken.None);
        resolved.Should().NotBeNull();
        resolved!.State.Should().Be(PackageState.Installed);
        resolved.ExtractDir.Should().Be(fx.ExtractDir(Store, "1.0.0"));

        // 改（版本选择）：再装第二个版本，两条记录并存——这才能做"版本切换"。
        var second = await fx.InstallAsync(Store, "2.0.0", null, CancellationToken.None);
        second.Succeeded.Should().BeTrue(second.Error);

        var afterSecond = await fx.Packages.Manager.ListAsync(Store, CancellationToken.None);
        afterSecond.Should().HaveCount(2);
        afterSecond.Should().OnlyContain(e => e.State == PackageState.Installed);
        afterSecond.Select(e => e.Identity.Version).Should().BeEquivalentTo(["1.0.0", "2.0.0"]);
        Directory.Exists(fx.ExtractDir(Store, "2.0.0")).Should().BeTrue();

        // 删：移除旧版本记录 → 索引只剩新版本。
        await fx.Packages.Manager.RemoveAsync(afterFirst[0].Identity, CancellationToken.None);
        var afterRemove = await fx.Packages.Manager.ListAsync(Store, CancellationToken.None);
        afterRemove.Should().ContainSingle().Which.Identity.Version.Should().Be("2.0.0");
    }

    [Fact(DisplayName = "下载进度：多次中间上报、字节单调递增、末次 Completed 且 100%")]
    public async Task Download_ProgressIsMonotonicAndCompletes()
    {
        await using var fx = new FlowWorkspace();
        fx.WriteProfile(Store);
        await fx.LoadProfilesAsync(CancellationToken.None);

        // 撑到 ~1.5MB：DownloadService 按 80KB 一块读、读一块报一次，
        // 包太小会一次读完，进度就只有一个 100% —— 那样这条断言证明不了"逐步上报"。
        var zip = FlowWorkspace.BuildFixtureZip("1.0.0", paddingBytes: 1_500_000);
        await using var server = new MiniHttpServer(zip);
        fx.RegisterVersion(Store, "1.0.0", server.Url("/hb-1.0.0.zip"));

        var progress = new RecordingProgress();
        var result = await fx.InstallAsync(Store, "1.0.0", progress, CancellationToken.None);
        result.Succeeded.Should().BeTrue(result.Error);

        var reports = progress.Items;
        // ① 至少要有中间点，否则"进度"只是摆设。
        reports.Count.Should().BeGreaterThan(3, "1.5MB 的包按 80KB 分块下载，应该产生多次进度上报");

        // ② 字节数单调不减（回退会让进度条抽搐）。
        for (var i = 1; i < reports.Count; i++)
            reports[i].ReceivedBytes.Should().BeGreaterThanOrEqualTo(reports[i - 1].ReceivedBytes);

        // ③ 有真正"进行中"的中间态（0 < Percent < 100）。
        reports.Should().Contain(r => r.Percent > 0 && r.Percent < 100, "应存在进行中的中间进度");

        // ④ 末次上报必须 Completed 且 100%，字节数等于包大小。
        var last = reports[^1];
        last.Completed.Should().BeTrue();
        last.Percent.Should().Be(100);
        last.ReceivedBytes.Should().Be(zip.Length);
        last.TotalBytes.Should().Be(zip.Length);
    }

    [Fact(DisplayName = "下载进度：总字节未知（-1）时 Percent 归零而不是抛异常")]
    public void DownloadProgress_UnknownTotal_ReportsZeroPercent()
    {
        // 这条不是走网络的用例，而是把"总大小未知"这个边界钉住：
        // 有些源不返回 Content-Length，此时 Percent 用 0 表示"无法计算"，
        // 而不是除零或假装 100% —— 假装 100% 会让 UI 提前显示完成。
        var progress = new DownloadProgress { ReceivedBytes = 1234, TotalBytes = -1 };
        progress.Percent.Should().Be(0);
        progress.Completed.Should().BeFalse();
    }
}
