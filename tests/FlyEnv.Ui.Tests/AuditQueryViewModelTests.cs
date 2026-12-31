using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// A9 审计查询 VM 单测（P4 步骤 5，验收 8）。
/// 覆盖：选项集合（全部 + 六类/模块全集）、过滤条件映射（全部=null、回看=0 不限）、
/// 结果行装载与状态文本、查询失败状态回显。
/// </summary>
public sealed class AuditQueryViewModelTests
{
    // ---- 测试替身 ----

    /// <summary>查询替身：捕获过滤条件，返回预设事件或抛错。</summary>
    private sealed class FakeQuery : IAuditQuery
    {
        public AuditQueryFilter? Captured;
        public IReadOnlyList<AuditEvent> Result { get; set; } = Array.Empty<AuditEvent>();
        public Exception? Throw { get; set; }

        public Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditQueryFilter filter, CancellationToken ct)
        {
            Captured = filter;
            return Throw is null ? Task.FromResult(Result) : Task.FromException<IReadOnlyList<AuditEvent>>(Throw);
        }
    }

    // ---- 用例 ----

    [Fact]
    public void Constructor_Should_PrependAll_And_DefaultToNoFilter()
    {
        var vm = new AuditQueryViewModel(new FakeQuery(), new[] { "mysql", "redis" });

        vm.CategoryOptions.Should().HaveCount(8); // 全部 + 七类（P5 新增 Update）
        vm.CategoryOptions[0].Should().Be(UiStrings.AuditAll);
        vm.ModuleOptions.Should().Equal(UiStrings.AuditAll, "mysql", "redis");
        vm.SelectedLookback.Minutes.Should().Be(0); // 默认「全部」=不限时间
    }

    [Fact]
    public async Task Query_WithDefaults_Should_Pass_NullFilters()
    {
        var query = new FakeQuery();
        var vm = new AuditQueryViewModel(query, new[] { "mysql" });

        await vm.QueryAsync(CancellationToken.None);

        query.Captured.Should().NotBeNull();
        query.Captured!.Category.Should().BeNull();
        query.Captured.Module.Should().BeNull();
        query.Captured.Lookback.Should().BeNull();
        vm.StatusText.Should().Be(UiStrings.AuditNoMatch); // 空结果状态
    }

    [Fact]
    public async Task Query_WithSelections_Should_Map_Filters_And_Load_Rows()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        var query = new FakeQuery
        {
            Result = new[]
            {
                new AuditEvent { Category = AuditCategory.Watchdog, Module = "mysql", Action = "restart", Detail = "退出码 1", At = at },
            },
        };
        var vm = new AuditQueryViewModel(query, new[] { "mysql", "redis" });
        vm.SelectedCategory = nameof(AuditCategory.Watchdog);
        vm.SelectedModule = "mysql";
        vm.SelectedLookback = vm.LookbackOptions.First(o => o.Minutes == 60);

        await vm.QueryAsync(CancellationToken.None);

        query.Captured!.Category.Should().Be(AuditCategory.Watchdog);
        query.Captured.Module.Should().Be("mysql");
        query.Captured.Lookback.Should().Be(TimeSpan.FromMinutes(60));

        vm.Rows.Should().ContainSingle();
        vm.Rows[0].Category.Should().Be("Watchdog");
        vm.Rows[0].At.Should().Be(at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.AuditRows, 1));
    }

    [Fact]
    public async Task Query_Failure_Should_Set_ErrorStatus()
    {
        var query = new FakeQuery { Throw = new InvalidOperationException("boom") };
        var vm = new AuditQueryViewModel(query, Array.Empty<string>());

        await vm.QueryAsync(CancellationToken.None);

        // 策略②：状态栏 = 本地化前缀 + 异常类型；正文（boom）只进日志与详情。
        vm.StatusText.Should().Be(string.Format(
            CultureInfo.CurrentCulture, UiStrings.AuditQueryFailed, nameof(InvalidOperationException)));
        vm.StatusText.Should().NotContain("boom");
        vm.Rows.Should().BeEmpty();
    }
}
