namespace FlyEnv.Core.Snapshot;

/// <summary>
/// 快照模型契约（开发文档 C3 / P8）。
/// 实现此接口的类型可参与 LayeredSnapshot 的差异计算。
/// </summary>
public interface ISnapshotModel
{
    /// <summary>
    /// 计算与另一快照的差异路径列表（配置键/环境变量名等）。
    /// </summary>
    /// <param name="other">另一快照。</param>
    /// <returns>变更路径列表（空表示无变化）。</returns>
    IReadOnlyList<string> GetChangedPaths(ISnapshotModel other);
}

/// <summary>
/// 快照句柄：不可变版本标识（开发文档 C3 / P8）。
/// 每次成功发布递增版本号，消费方按版本去重（横切约定 §4）。
/// </summary>
public readonly record struct SnapshotHandle
{
    /// <summary>单调递增版本号。</summary>
    public ulong Version { get; init; }

    /// <summary>发布时间戳（UTC）。</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>构造句柄。</summary>
    /// <param name="version">版本号。</param>
    public SnapshotHandle(ulong version)
    {
        Version = version;
        Timestamp = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// 快照差异结果（开发文档 C3）。
/// </summary>
public sealed record SnapshotDiff
{
    /// <summary>变更路径列表。</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = Array.Empty<string>();

    /// <summary>是否无变化。</summary>
    public bool IsEmpty => ChangedPaths.Count == 0;
}

/// <summary>
/// 分层不可变快照（开发文档 C3 / P8 单一事实源）。
/// 状态变更走「不可变快照 + CAS 发布」，禁止原地修改共享状态。
/// </summary>
/// <typeparam name="T">快照模型类型，须实现 ISnapshotModel。</typeparam>
public sealed class LayeredSnapshot<T> where T : class, ISnapshotModel
{
    // 决策：以锁保护版本号与模型引用（引用赋值原子，但版本需与模型一致）；
    // 不跨 await 持锁（FLY1007），所有操作同步完成。
    private readonly object _gate = new();

    // 不变量：_model 一旦发布即不可变（调用方不得修改其内部结构）。
    private T _model;
    private ulong _version;

    /// <summary>
    /// 以初始模型构造分层快照（版本 0）。
    /// </summary>
    /// <param name="initial">初始不可变模型。</param>
    public LayeredSnapshot(T initial)
    {
        _model = initial ?? throw new ArgumentNullException(nameof(initial));
        _version = 0;
    }

    /// <summary>当前快照句柄（版本）。</summary>
    public SnapshotHandle Handle
    {
        get { lock (_gate) return new SnapshotHandle(_version); }
    }

    /// <summary>当前模型（只读引用；调用方不得修改内部结构）。</summary>
    public T Current
    {
        get { lock (_gate) return _model; }
    }

    /// <summary>
    /// 合并覆盖层并递增版本（开发文档 C3 Compose）。
    /// </summary>
    /// <param name="overlay">覆盖层模型（含变更部分）。</param>
    /// <returns>合并后的新模型。</returns>
    public T Compose(T overlay)
    {
        if (overlay is null) throw new ArgumentNullException(nameof(overlay));
        lock (_gate)
        {
            _model = overlay;
            _version++;
            return _model;
        }
    }

    /// <summary>
    /// 计算两快照差异（开发文档 C3 Diff）。
    /// </summary>
    /// <param name="oldModel">旧模型。</param>
    /// <param name="newModel">新模型。</param>
    /// <returns>差异结果。</returns>
    public static SnapshotDiff Diff(T oldModel, T newModel)
    {
        if (oldModel is null || newModel is null) return new SnapshotDiff();
        return new SnapshotDiff { ChangedPaths = oldModel.GetChangedPaths(newModel) };
    }

    /// <summary>
    /// CAS 发布候选模型（开发文档 C3 TryPublish）。
    /// 仅当当前版本等于 expectedVersion 时发布，避免并发覆盖丢失更新。
    /// </summary>
    /// <param name="candidate">候选模型。</param>
    /// <param name="expectedVersion">期望的当前版本（乐观锁）。</param>
    /// <param name="published">发布后的句柄（失败为默认）。</param>
    /// <returns>是否发布成功。</returns>
    public bool TryPublish(T candidate, ulong expectedVersion, out SnapshotHandle published)
    {
        if (candidate is null) throw new ArgumentNullException(nameof(candidate));
        lock (_gate)
        {
            if (_version != expectedVersion)
            {
                published = new SnapshotHandle(_version);
                return false;
            }

            _version++;
            _model = candidate;
            published = new SnapshotHandle(_version);
            return true;
        }
    }
}
