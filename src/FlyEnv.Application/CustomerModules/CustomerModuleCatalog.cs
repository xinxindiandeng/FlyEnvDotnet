using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.CustomerModules;

/// <summary>
/// 自定义模块目录：持有加载结果，负责「注册进模块注册表」与「按标识解析定义」。
/// 决策：自定义模块经 <see cref="IModuleRegistry.RegisterExtension"/> 运行时注册，
/// 不进入 X7 源生成（官方模块单一事实源 P7/FLY701 不受影响）。
/// </summary>
public sealed class CustomerModuleCatalog
{
    /// <summary>空目录（未配置文件时的默认实例）。</summary>
    public static CustomerModuleCatalog Empty { get; } = new(
        Array.Empty<CustomerModuleDefinition>(),
        Array.Empty<CustomerModuleIssue>(),
        string.Empty,
        fileExists: false,
        path: string.Empty);

    private readonly Dictionary<string, CustomerModuleDefinition> _byId;

    private CustomerModuleCatalog(
        IReadOnlyList<CustomerModuleDefinition> modules,
        IReadOnlyList<CustomerModuleIssue> issues,
        string loadError,
        bool fileExists,
        string path)
    {
        All = modules;
        Issues = issues;
        LoadError = loadError;
        FileExists = fileExists;
        Path = path;
        _byId = modules.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>可用模块（已过滤）。</summary>
    public IReadOnlyList<CustomerModuleDefinition> All { get; }

    /// <summary>被丢弃条目的问题。</summary>
    public IReadOnlyList<CustomerModuleIssue> Issues { get; }

    /// <summary>加载错误（空=正常）。</summary>
    public string LoadError { get; }

    /// <summary>定义文件是否存在。</summary>
    public bool FileExists { get; }

    /// <summary>定义文件全路径。</summary>
    public string Path { get; }

    /// <summary>从磁盘加载。</summary>
    /// <param name="path">定义文件全路径。</param>
    /// <returns>目录实例。</returns>
    public static CustomerModuleCatalog Load(string path)
    {
        var result = CustomerModuleStore.Load(path);
        return new CustomerModuleCatalog(result.Modules, result.Issues, result.Error, result.FileExists, path);
    }

    /// <summary>由内存定义构造目录（保存后热更新 / 测试用；不读盘）。</summary>
    /// <param name="modules">模块定义集（可为 null）。</param>
    /// <returns>目录实例。</returns>
    public static CustomerModuleCatalog FromModules(IEnumerable<CustomerModuleDefinition>? modules)
    {
        var kept = CustomerModuleRules.Filter(modules, out var issues);
        return new CustomerModuleCatalog(kept, issues, string.Empty, fileExists: true, path: string.Empty);
    }

    /// <summary>按标识解析定义。</summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>定义或 null。</returns>
    public CustomerModuleDefinition? Resolve(ModuleFlag flag)
        => flag.IsEmpty ? null : _byId.TryGetValue(flag.Name, out var module) ? module : null;

    /// <summary>
    /// 注册进模块注册表（与官方模块同名者跳过，不抛异常——用户配置错误不应拖垮启动）。
    /// </summary>
    /// <param name="registry">模块注册表。</param>
    /// <returns>因冲突被跳过的标识。</returns>
    public IReadOnlyList<ModuleFlag> RegisterInto(IModuleRegistry registry)
    {
        var skipped = new List<ModuleFlag>();
        foreach (var module in All)
        {
            try
            {
                registry.RegisterExtension(module.ToDescriptor());
            }
            catch (DomainException)
            {
                // 与官方模块或另一自定义模块同名：保留既有者，跳过本条。
                skipped.Add(module.Flag);
            }
        }
        return skipped;
    }
}
