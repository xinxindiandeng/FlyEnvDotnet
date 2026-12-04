using FlyEnv.Application.Execution;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Ui;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 诊断页「运行权限」一行（isSudo 收尾）：三态文案、刷新跟随事实源、未装配时的兜底。
/// </summary>
/// <remarks>
/// 为什么单独一个文件：这条信息是"用户判断自己该不该看到 UAC"的唯一全局入口，
/// 判据要落在"三种状态下文案确实不同"上——三态写成一个文案是最容易发生的静默退化。
/// </remarks>
public sealed class DiagnosticsPrivilegeTests
{
    private static readonly ModuleFlag Nginx = new("nginx");

    // 最小替身：无运行服务、无采样（本文件的用例只关心权限行，不该被矩阵数据干扰）。
    private sealed class NoStates : IRuntimeStateLookup
    {
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => null;
    }

    private static DiagnosticsViewModel NewVm(Func<ElevationStatus>? status)
        => new(
            new[] { Nginx },
            new NoStates(),
            (flag, _) => Task.FromResult(new ServiceHealth { Flag = flag, Status = HealthStatus.Healthy }),
            (_, _) => Array.Empty<MetricsSample>(),
            status);

    [Fact(DisplayName = "已是管理员 → 显示「管理员（已提权）」")]
    public void Elevated_shows_elevated_text()
        => NewVm(() => ElevationStatus.Elevated).PrivilegeText
            .Should().Be(UiStrings.DiagPrivilegeElevated);

    [Fact(DisplayName = "标准用户 → 显示「执行提权项时会请求确认」")]
    public void NotElevated_shows_standard_text()
        => NewVm(() => ElevationStatus.NotElevated).PrivilegeText
            .Should().Be(UiStrings.DiagPrivilegeStandard);

    [Fact(DisplayName = "平台不支持 / 未装配 → 显示「不支持提权」")]
    public void Unsupported_or_missing_source_shows_unsupported_text()
    {
        NewVm(() => ElevationStatus.Unsupported).PrivilegeText
            .Should().Be(UiStrings.DiagPrivilegeUnsupported);
        // 组合根漏注入时不能空白，也不能假装是管理员：按"提权不可用"显示最接近事实。
        NewVm(null).PrivilegeText.Should().Be(UiStrings.DiagPrivilegeUnsupported);
    }

    [Fact(DisplayName = "三态文案互不相同（防止三态被写成同一句）")]
    public void Three_states_have_distinct_texts()
    {
        var elevated = NewVm(() => ElevationStatus.Elevated).PrivilegeText;
        var standard = NewVm(() => ElevationStatus.NotElevated).PrivilegeText;
        var unsupported = NewVm(() => ElevationStatus.Unsupported).PrivilegeText;

        elevated.Should().NotBe(standard);
        standard.Should().NotBe(unsupported);
        elevated.Should().NotBe(unsupported);
    }

    [Fact(DisplayName = "刷新后文案跟随事实源（不缓存首次结果）")]
    public async Task Refresh_follows_source_change()
    {
        var status = ElevationStatus.NotElevated;
        var vm = NewVm(() => status);

        status = ElevationStatus.Elevated;
        await vm.RefreshAsync(CancellationToken.None);

        vm.PrivilegeText.Should().Be(UiStrings.DiagPrivilegeElevated);
    }

    [Fact(DisplayName = "构造期即给出文案（首屏不依赖用户点刷新）")]
    public void Text_is_set_without_refresh()
        => NewVm(() => ElevationStatus.Elevated).PrivilegeText.Should().NotBeNullOrEmpty();
}
