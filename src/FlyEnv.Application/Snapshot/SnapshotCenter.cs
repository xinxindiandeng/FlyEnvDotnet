using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Snapshot;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Snapshot;

/// <summary>
/// 快照中心契约（开发文档 A4 / P8 不可变快照 + CAS）。
/// 配置/环境状态以不可变快照存储，变更走 CAS 发布并广播（横切约定 §4）。
/// </summary>
public interface ISnapshotCenter
{
    /// <summary>注册一个命名快照存储（初始模型）。</summary>
    /// <typeparam name="T">快照模型类型。</typeparam>
    /// <param name="name">存储名。</param>
    /// <param name="initial">初始模型。</param>
    /// <returns>分层快照句柄。</returns>
    LayeredSnapshot<T> Store<T>(string name, T initial) where T : class, ISnapshotModel;

    /// <summary>读取当前快照（只读引用）。</summary>
    /// <typeparam name="T">快照类型。</typeparam>
    /// <param name="name">存储名。</param>
    /// <returns>当前模型或 null。</returns>
    T? Get<T>(string name) where T : class, ISnapshotModel;

    /// <summary>
    /// 更新快照：校验 → Diff → CAS 发布（失败即版本冲突）。
    /// </summary>
    /// <typeparam name="T">快照类型。</typeparam>
    /// <param name="name">存储名。</param>
    /// <param name="candidate">候选模型。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果。</returns>
    Task<OperationResult> UpdateAsync<T>(string name, T candidate, CancellationToken ct) where T : class, ISnapshotModel;
}

/// <summary>
/// 快照中心实现（A4）。
/// 每个命名存储对应一个 LayeredSnapshot&lt;T&gt;；CAS 发布避免并发覆盖丢失更新。
/// ComposeEnv/SwitchModuleVersionAsync 在 P3/A8 完善（此处提供合并壳与版本切换占位）。
/// </summary>
public sealed class SnapshotCenter : ISnapshotCenter
{
    private readonly ConcurrentDictionary<string, object> _stores = new();

    /// <inheritdoc />
    public LayeredSnapshot<T> Store<T>(string name, T initial) where T : class, ISnapshotModel
    {
        var snapshot = new LayeredSnapshot<T>(initial);
        _stores[name] = snapshot;
        return snapshot;
    }

    /// <inheritdoc />
    public T? Get<T>(string name) where T : class, ISnapshotModel
    {
        if (_stores.TryGetValue(name, out var existing) && existing is LayeredSnapshot<T> snapshot)
            return snapshot.Current;
        return null;
    }

    /// <inheritdoc />
    public Task<OperationResult> UpdateAsync<T>(string name, T candidate, CancellationToken ct) where T : class, ISnapshotModel
    {
        if (!_stores.TryGetValue(name, out var existing) || existing is not LayeredSnapshot<T> snapshot)
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.snapshot.notFound"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.SnapshotStoreMissing, name),
                Details = new Dictionary<string, string> { ["name"] = name },
            }));

        // CAS：以当前版本为期望，发布失败即冲突（由上层重试或丢弃）。
        var expected = snapshot.Handle.Version;
        var published = snapshot.TryPublish(candidate, expected, out _);
        return Task.FromResult(published
            ? OperationResult.Ok()
            : OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.snapshot.conflict"),
                Message = ApplicationStrings.SnapshotCasConflict,
                Details = new Dictionary<string, string> { ["name"] = name },
            }));
    }
}
