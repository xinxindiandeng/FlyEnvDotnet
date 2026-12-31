using System.Globalization;
using System.IO;
using System.Net.Http;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 更新页单测（P8 界面 10）：检查 → 下载 → 待重启提示。
/// 关注三类真实故障：①委托未注入时不能崩（组合根早期/无更新服务）；②网络异常必须转成
/// 可读文案而不是冒泡；③更新完成后只能提示「重启生效」，不能自己重启（会丢用户未保存状态）。
/// </summary>
public sealed class UpdateViewModelTests
{
    [Fact(DisplayName = "更新页：未注入检查能力 → CanCheck=false，检查后显示已是最新（占位不崩）")]
    public async Task Check_WithoutDelegate_ReportsLatest()
    {
        var vm = new UpdateViewModel();

        vm.CanCheck.Should().BeFalse();
        await vm.CheckCommand.ExecuteAsync(null);

        vm.AvailableVersion.Should().BeNull();
        vm.StatusText.Should().Be(UiStrings.UpdateLatest);
        vm.IsBusy.Should().BeFalse("finally 必须复位，否则按钮永久禁用");
    }

    [Fact(DisplayName = "更新页：检查到新版本 → 记录版本号并给出提示")]
    public async Task Check_FindsVersion_UpdatesState()
    {
        var vm = new UpdateViewModel(checkUpdate: _ => Task.FromResult<string?>("2.0.0"));

        await vm.CheckCommand.ExecuteAsync(null);

        vm.CanCheck.Should().BeTrue();
        vm.AvailableVersion.Should().Be("2.0.0");
        vm.StatusText.Should().Be(string.Format(
            CultureInfo.CurrentCulture, UiStrings.UpdateFound, "2.0.0"));
    }

    [Fact(DisplayName = "更新页：检查抛异常 → 转成失败文案，不冒泡（离线/代理不可用）")]
    public async Task Check_Throws_TurnsIntoMessage()
    {
        var vm = new UpdateViewModel(checkUpdate: _ => throw new HttpRequestException("dns down"));

        var act = () => vm.CheckCommand.ExecuteAsync(null);

        await act.Should().NotThrowAsync();
        // 策略②：状态栏只放本地化前缀 + 异常类型，正文（dns down）进日志与详情。
        vm.StatusText.Should().Contain(nameof(HttpRequestException));
        vm.StatusText.Should().NotContain("dns down");
        vm.IsBusy.Should().BeFalse();
    }

    [Fact(DisplayName = "更新页：无可用版本时点下载 → 直接提示已是最新（不发请求）")]
    public async Task Install_WithoutAvailableVersion_Noop()
    {
        var called = false;
        var vm = new UpdateViewModel(installUpdate: (_, _) =>
        {
            called = true;
            return Task.FromResult(true);
        });

        await vm.InstallCommand.ExecuteAsync(null);

        called.Should().BeFalse("没有目标版本就不该下载");
        vm.StatusText.Should().Be(UiStrings.UpdateLatest);
    }

    [Fact(DisplayName = "更新页：下载成功 → 提示重启生效，且不自动重启（RestartPending 由提供器决定）")]
    public async Task Install_Succeeds_ReportsRestartNeeded()
    {
        string? installed = null;
        var vm = new UpdateViewModel(
            checkUpdate: _ => Task.FromResult<string?>("2.0.0"),
            installUpdate: (v, _) =>
            {
                installed = v;
                return Task.FromResult(true);
            },
            pendingVersion: () => installed);

        await vm.CheckCommand.ExecuteAsync(null);
        await vm.InstallCommand.ExecuteAsync(null);

        installed.Should().Be("2.0.0");
        vm.StatusText.Should().Be(UiStrings.UpdateReady);
        vm.RestartPending.Should().BeTrue();
        vm.RestartPendingVersion.Should().Be("2.0.0");
    }

    [Fact(DisplayName = "更新页：下载失败 → 短失败文案，不残留待重启标记")]
    public async Task Install_Fails_ReportsFailure()
    {
        var vm = new UpdateViewModel(
            checkUpdate: _ => Task.FromResult<string?>("2.0.0"),
            installUpdate: (_, _) => Task.FromResult(false),
            pendingVersion: () => null);

        await vm.CheckCommand.ExecuteAsync(null);
        await vm.InstallCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(UiStrings.UpdateFailedShort);
        vm.RestartPending.Should().BeFalse("失败时不能让用户以为重启就能生效");
    }

    [Fact(DisplayName = "更新页：下载抛异常 → 带原因的失败文案，IsBusy 复位")]
    public async Task Install_Throws_TurnsIntoMessage()
    {
        var vm = new UpdateViewModel(
            checkUpdate: _ => Task.FromResult<string?>("2.0.0"),
            installUpdate: (_, _) => throw new IOException("disk full"));

        await vm.CheckCommand.ExecuteAsync(null);
        var act = () => vm.InstallCommand.ExecuteAsync(null);

        await act.Should().NotThrowAsync();
        vm.StatusText.Should().Contain(nameof(IOException));
        vm.StatusText.Should().NotContain("disk full");
        vm.IsBusy.Should().BeFalse();
    }

    [Fact(DisplayName = "更新页：构造时已有待重启版本 → 立即标记（上次更新后没重启就退出）")]
    public void Construct_WithPendingVersion_MarksRestart()
    {
        var vm = new UpdateViewModel(pendingVersion: () => "3.1.0");

        vm.RestartPending.Should().BeTrue();
        vm.RestartPendingVersion.Should().Be("3.1.0");
    }

    [Fact(DisplayName = "更新页：待重启版本为空串 → 不标记（文件存在但内容为空）")]
    public void Construct_WithEmptyPending_NotMarked()
    {
        var vm = new UpdateViewModel(pendingVersion: () => string.Empty);

        vm.RestartPending.Should().BeFalse();
    }
}
