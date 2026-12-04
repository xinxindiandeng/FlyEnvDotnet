using FluentAssertions;
using FlyEnv.Core.Snapshot;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// 分层不可变快照（LayeredSnapshot&lt;T&gt;）契约：不可变 + CAS 发布，禁止原地改共享状态。
/// 对应开发文档 C3 / P8 单一事实源。
/// </summary>
public class LayeredSnapshotTests
{
    private sealed record TestModel : ISnapshotModel
    {
        public string Name { get; init; } = string.Empty;
        public int Value { get; init; }

        public IReadOnlyList<string> GetChangedPaths(ISnapshotModel other)
        {
            if (other is not TestModel o) return new[] { "*" };
            var changes = new List<string>();
            if (Name != o.Name) changes.Add("name");
            if (Value != o.Value) changes.Add("value");
            return changes;
        }
    }

    [Fact]
    public void Constructor_starts_at_version_zero()
    {
        var snap = new LayeredSnapshot<TestModel>(new TestModel { Name = "a", Value = 1 });

        snap.Handle.Version.Should().Be(0);
        snap.Current.Should().BeEquivalentTo(new TestModel { Name = "a", Value = 1 });
    }

    [Fact]
    public void TryPublish_succeeds_with_matching_expected_version_and_bumps_version()
    {
        var snap = new LayeredSnapshot<TestModel>(new TestModel { Name = "a", Value = 1 });

        var ok = snap.TryPublish(new TestModel { Name = "b", Value = 2 }, expectedVersion: 0, out var handle);

        ok.Should().BeTrue();
        handle.Version.Should().Be(1);
        snap.Handle.Version.Should().Be(1);
        snap.Current.Should().BeEquivalentTo(new TestModel { Name = "b", Value = 2 });
    }

    [Fact]
    public void TryPublish_fails_on_stale_expected_version_and_keeps_state()
    {
        var snap = new LayeredSnapshot<TestModel>(new TestModel { Name = "a", Value = 1 });
        snap.TryPublish(new TestModel { Name = "b", Value = 2 }, 0, out _); // 版本 -> 1

        var ok = snap.TryPublish(new TestModel { Name = "c", Value = 3 }, expectedVersion: 0, out var handle);

        ok.Should().BeFalse();
        handle.Version.Should().Be(1);     // 报告当前真实版本，供上层重试
        snap.Handle.Version.Should().Be(1); // 未变更
        snap.Current.Should().BeEquivalentTo(new TestModel { Name = "b", Value = 2 }); // 状态未变
    }

    [Fact]
    public void Compose_replaces_model_and_increments_version()
    {
        var snap = new LayeredSnapshot<TestModel>(new TestModel { Name = "a", Value = 1 });

        var next = snap.Compose(new TestModel { Name = "z", Value = 9 });

        next.Should().BeEquivalentTo(new TestModel { Name = "z", Value = 9 });
        snap.Handle.Version.Should().Be(1);
    }

    [Fact]
    public void Diff_reports_only_changed_paths()
    {
        var oldM = new TestModel { Name = "a", Value = 1 };
        var newM = new TestModel { Name = "a", Value = 2 };

        var diff = LayeredSnapshot<TestModel>.Diff(oldM, newM);

        diff.ChangedPaths.Should().BeEquivalentTo(new[] { "value" });
        diff.IsEmpty.Should().BeFalse();
    }
}
