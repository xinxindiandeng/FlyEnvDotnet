using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Environment;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Registry;

/// <summary>
/// 模块注册表契约（开发文档 A6 / 编程规范 P7 单一事实源）。
/// 元数据单一来源：官方模块来自 X7 生成 + 扩展模块运行时注册。
/// 同 flag 重复注册即失败（验收/契约）。
/// </summary>
public interface IModuleRegistry
{
    /// <summary>全部已注册描述符。</summary>
    IReadOnlyList<ModuleDescriptor> All { get; }

    /// <summary>
    /// 按标识解析模块。
    /// 平台兼容性不在注册表判定（由 PlatformProfile 在启动时解析平台节决定）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>描述符或 null。</returns>
    ModuleDescriptor? Resolve(ModuleFlag flag);

    /// <summary>具备生命周期（可启停）的模块标识（MCP/UI 元数据）。</summary>
    IReadOnlyList<ModuleFlag> LifecycleFlags();

    /// <summary>可查询（MCP 暴露）的模块标识（MCP 元数据单一来源）。</summary>
    IReadOnlyList<ModuleFlag> QueryableFlags();

    /// <summary>运行时注册扩展模块（重复 flag 抛 DomainException）。</summary>
    /// <param name="descriptor">描述符。</param>
    void RegisterExtension(ModuleDescriptor descriptor);

    /// <summary>
    /// 注销运行时扩展模块（官方模块不可注销，返回 false）。
    /// 用途：用户编辑/删除自定义模块后，让注册表与磁盘定义保持一致，
    /// 避免同名残留导致再次注册冲突。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>移除成功返回 true；官方模块/未注册返回 false。</returns>
    bool TryUnregisterExtension(ModuleFlag flag);
}

/// <summary>
/// 模块注册表实现（A6）。
/// 描述符经构造注入（组合根收集 X7 生成结果传入），支持运行时扩展注册。
/// 平台差异（支持平台/启动模板/端口）由 PlatformProfile 承载，注册表不做平台过滤。
/// </summary>
public sealed class ModuleCatalog : IModuleRegistry
{
    private readonly ConcurrentDictionary<ModuleFlag, ModuleDescriptor> _byFlag = new();
    private readonly HashSet<ModuleFlag> _officialFlags = new();
    private readonly EnvironmentContributionRegistry _envRegistry;

    /// <summary>
    /// 构造注册表（注入初始描述符与环境注入声明，如 X7 生成 + 模块贡献表）。
    /// </summary>
    /// <param name="initial">初始描述符（官方模块）。</param>
    /// <param name="environmentContributions">环境注入声明（I5 数据面，只登记不渲染）。</param>
    public ModuleCatalog(IEnumerable<ModuleDescriptor>? initial = null, IEnumerable<EnvironmentContributionData>? environmentContributions = null)
    {
        _envRegistry = new EnvironmentContributionRegistry();
        if (environmentContributions is not null)
            _envRegistry.Register(environmentContributions);

        if (initial is null)
            return;
        foreach (var d in initial)
        {
            if (!_byFlag.TryAdd(d.Flag, d))
                throw new DomainException(new ErrorEnvelope
                {
                    Code = new ErrorCode("app.registry.duplicate"),
                    Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.DuplicateModule, d.Flag.Name),
                    Details = new Dictionary<string, string> { ["flag"] = d.Flag.Name },
                });
            _officialFlags.Add(d.Flag);
        }
    }

    /// <summary>环境注入声明注册表（I5；P3 渲染生效）。</summary>
    public EnvironmentContributionRegistry EnvironmentContributions => _envRegistry;

    /// <inheritdoc />
    public IReadOnlyList<ModuleDescriptor> All => _byFlag.Values.ToArray();

    /// <inheritdoc />
    public ModuleDescriptor? Resolve(ModuleFlag flag)
        => _byFlag.TryGetValue(flag, out var descriptor) ? descriptor : null;

    /// <inheritdoc />
    /// <remarks>
    /// 排除自定义模块（<see cref="ModuleDescriptor.IsCustomer"/>）：它们无 PlatformProfile，
    /// 走 <c>CustomerModuleRuntime</c> 自行启停，不能进入平台生命周期编排（「全部启动」）。
    /// <para>
    /// 顺序固定为「分类 → 组内 Order → 标识名」：底层是并发字典，遍历顺序不确定，
    /// 若不排序，同一份配置每次启动的列表顺序都不同（截图实测：启动组列表一轮一个样，
    /// 用户找不到刚勾的模块）。排序规则与侧栏分组一致，两处看到的是同一顺序。
    /// </para>
    /// </remarks>
    public IReadOnlyList<ModuleFlag> LifecycleFlags()
        => _byFlag.Values
            .Where(static d => d.IsService && !d.IsCustomer)
            .OrderBy(static d => d.Category)
            .ThenBy(static d => d.Order)
            .ThenBy(static d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static d => d.Flag)
            .ToArray();

    /// <inheritdoc />
    /// <remarks>排除自定义模块：无包/版本索引，不在 MCP 查询面暴露。顺序同 <see cref="LifecycleFlags"/>（确定性）。</remarks>
    public IReadOnlyList<ModuleFlag> QueryableFlags()
        => _byFlag.Values
            .Where(static d => !d.IsCustomer)
            .OrderBy(static d => d.Category)
            .ThenBy(static d => d.Order)
            .ThenBy(static d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static d => d.Flag)
            .ToArray();

    /// <inheritdoc />
    public void RegisterExtension(ModuleDescriptor descriptor)
    {
        if (!_byFlag.TryAdd(descriptor.Flag, descriptor))
            throw new DomainException(new ErrorEnvelope
            {
                Code = new ErrorCode("app.registry.duplicate"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.DuplicateExtensionModule, descriptor.Flag.Name),
                Details = new Dictionary<string, string> { ["flag"] = descriptor.Flag.Name },
            });
    }

    /// <inheritdoc />
    /// <remarks>
    /// 官方模块（构造期注入的 X7 生成结果）是编译期事实，运行期不允许消失——
    /// 否则侧栏菜单会与实际可装配的模块集合漂移。仅扩展注册（自定义模块）可移除。
    /// </remarks>
    public bool TryUnregisterExtension(ModuleFlag flag)
    {
        if (flag.IsEmpty || _officialFlags.Contains(flag))
            return false;
        return _byFlag.TryRemove(flag, out _);
    }
}
