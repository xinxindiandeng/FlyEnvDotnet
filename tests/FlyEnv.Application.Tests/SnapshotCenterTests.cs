using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Application.Snapshot;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Snapshot;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 快照中心（SnapshotCenter）契约：不可变快照 + CAS 发布（开发文档 A4 / P8）。
/// 并发更新以 CAS 避免丢失更新；未知存储返回 notFound；版本冲突返回 conflict。
/// </summary>
public class SnapshotCenterTests
{
    private sealed record EnvModel : ISnapshotModel
    {
        public string Scope { get; init; } = string.Empty;
        public int Revision { get; init; }

        public IReadOnlyList<string> GetChangedPaths(ISnapshotModel other)
        {
            if (other is not EnvModel o) return new[] { "*" };
            var c = new List<string>();
            if (Scope != o.Scope) c.Add("scope");
            if (Revision != o.Revision) c.Add("revision");
            return c;
        }
    }

    [Fact]
    public async Task Store_then_Get_returns_initial_model()
    {
        var center = new SnapshotCenter();
        center.Store("env", new EnvModel { Scope = "global", Revision = 1 });

        var current = center.Get<EnvModel>("env");

        current.Should().BeEquivalentTo(new EnvModel { Scope = "global", Revision = 1 });
    }

    [Fact]
    public async Task UpdateAsync_publishes_candidate_and_Get_reflects_it()
    {
        var center = new SnapshotCenter();
        center.Store("env", new EnvModel { Scope = "global", Revision = 1 });

        var result = await center.UpdateAsync("env", new EnvModel { Scope = "global", Revision = 2 }, default);

        result.Succeeded.Should().BeTrue();
        center.Get<EnvModel>("env")!.Revision.Should().Be(2);
    }

    [Fact]
    public async Task UpdateAsync_on_unknown_store_fails_with_notFound_code()
    {
        var center = new SnapshotCenter();

        var result = await center.UpdateAsync("missing", new EnvModel { Scope = "x" }, default);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(new ErrorCode("app.snapshot.notFound"));
    }

    [Fact]
    public async Task Sequential_UpdateAsync_compose_without_losing_updates()
    {
        // UpdateAsync 基于当前版本做 CAS 发布：连续更新应依次叠加，不丢更新。
        // （并发冲突分支由 Core 层 LayeredSnapshotTests.TryPublish_fails_on_stale_expected_version 确定性覆盖。）
        var center = new SnapshotCenter();
        center.Store("env", new EnvModel { Scope = "global", Revision = 1 });

        var r1 = await center.UpdateAsync("env", new EnvModel { Scope = "global", Revision = 2 }, default);
        var r2 = await center.UpdateAsync("env", new EnvModel { Scope = "global", Revision = 3 }, default);

        r1.Succeeded.Should().BeTrue();
        r2.Succeeded.Should().BeTrue();
        center.Get<EnvModel>("env")!.Revision.Should().Be(3); // 最新候选生效，无丢失更新
    }
}
