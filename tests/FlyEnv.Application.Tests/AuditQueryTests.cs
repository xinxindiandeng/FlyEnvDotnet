using System.Text;
using FlyEnv.Application.Logging;

namespace FlyEnv.Application.Tests;

/// <summary>
/// A9 审计查询单测（P4 步骤 5 审计查看页数据面）。
/// 覆盖：类别/模块过滤（大小写不敏感）、回看窗口、损坏行跳过、最新在前排序与截断、文件缺失。
/// </summary>
public sealed class AuditQueryTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.log");
    private readonly AuditStore _store;

    public AuditQueryTests() => _store = new AuditStore(_file);

    /// <summary>清理临时审计文件。</summary>
    public void Dispose()
    {
        if (File.Exists(_file))
            File.Delete(_file);
    }

    // 事件构造捷径（At 显式传入便于回看窗口与排序断言）。
    private static AuditEvent E(AuditCategory cat, string module, string action, DateTimeOffset at) => new()
    {
        Category = cat,
        Module = module,
        Action = action,
        Detail = "detail",
        At = at,
    };

    [Fact]
    public async Task Query_Should_Filter_By_Category_And_Module_CaseInsensitive()
    {
        var now = DateTimeOffset.UtcNow;
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "restart", now), CancellationToken.None);
        await _store.RecordAsync(E(AuditCategory.Privilege, "mysql", "writeHosts", now), CancellationToken.None);
        await _store.RecordAsync(E(AuditCategory.Watchdog, "redis", "restart", now), CancellationToken.None);

        var rows = await _store.QueryAsync(
            new AuditQueryFilter { Category = AuditCategory.Watchdog, Module = "MySQL" }, CancellationToken.None);

        rows.Should().ContainSingle();
        rows[0].Action.Should().Be("restart");
        rows[0].Module.Should().Be("mysql"); // 命中原始行，非过滤条件回显
    }

    [Fact]
    public async Task Query_Should_Apply_Lookback_Window()
    {
        var now = DateTimeOffset.UtcNow;
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "old", now.AddHours(-2)), CancellationToken.None);
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "fresh", now.AddMinutes(-1)), CancellationToken.None);

        var rows = await _store.QueryAsync(
            new AuditQueryFilter { Lookback = TimeSpan.FromMinutes(15) }, CancellationToken.None);

        rows.Should().ContainSingle(r => r.Action == "fresh"); // 旧事件被窗口排除
    }

    [Fact]
    public async Task Query_Should_Skip_Corrupt_And_Empty_Lines()
    {
        await File.AppendAllTextAsync(_file, "{ 坏行\n\n", Encoding.UTF8); // 半行/损坏行 + 空行
        await _store.RecordAsync(E(AuditCategory.ConfigHotReload, "nginx", "reload", DateTimeOffset.UtcNow), CancellationToken.None);

        var rows = await _store.QueryAsync(new AuditQueryFilter(), CancellationToken.None);

        rows.Should().ContainSingle(r => r.Action == "reload"); // 损坏行跳过不致查询失败
    }

    [Fact]
    public async Task Query_Should_Order_Newest_First_And_Cap_MaxEntries()
    {
        var baseTime = DateTimeOffset.UtcNow.AddHours(-1);
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "t1", baseTime), CancellationToken.None);
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "t2", baseTime.AddMinutes(1)), CancellationToken.None);
        await _store.RecordAsync(E(AuditCategory.Watchdog, "mysql", "t3", baseTime.AddMinutes(2)), CancellationToken.None);

        var rows = await _store.QueryAsync(new AuditQueryFilter { MaxEntries = 2 }, CancellationToken.None);

        rows.Should().HaveCount(2);
        rows.Select(r => r.Action).Should().ContainInOrder("t3", "t2"); // 最新在前 + 截断最旧
    }

    [Fact]
    public async Task Query_Missing_File_Should_Return_Empty()
    {
        var rows = await _store.QueryAsync(new AuditQueryFilter(), CancellationToken.None);

        rows.Should().BeEmpty(); // 首启无审计文件不是错误
    }

    /// <summary>
    /// 回归闸：审计文件名只能来自 <see cref="AuditStore.DefaultFileName"/>。
    /// 以前桌面宿主写 <c>audit.log</c>、CLI 写 <c>audit.jsonl</c>，同一台机器上真的出现两个审计文件，
    /// 而 <c>flyenv paths</c> 只提其中一个——这种分歧在界面上完全看不出来，只能靠源码扫描钉住。
    /// </summary>
    [Fact]
    public void Audit_file_name_has_single_source_of_truth()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
            dir = dir.Parent;
        dir.Should().NotBeNull("找不到仓库根（FlyEnv.slnx）");

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(
            Path.Combine(dir!.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(file), "AuditStore.cs", StringComparison.Ordinal))
                continue; // 常量定义处就是唯一允许出现字面量的地方

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("\"audit.log\"", StringComparison.Ordinal)
                    || lines[i].Contains("\"audit.jsonl\"", StringComparison.Ordinal))
                {
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        offenders.Should().BeEmpty("审计文件名请用 AuditStore.DefaultFileName，不要在宿主/CLI 各写一份字面量");
    }
}
