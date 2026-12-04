namespace FlyEnv.Core.ModuleContracts;

/// <summary>自定义模块校验问题码（稳定枚举；UI 只按码翻译，不解析文案）。</summary>
public enum CustomerModuleIssueCode
{
    /// <summary>模块标识为空。</summary>
    EmptyModuleId,

    /// <summary>模块标识非法（须 kebab-case：小写字母/数字开头，仅含 a-z0-9 . _ -）。</summary>
    InvalidModuleId,

    /// <summary>模块标识重复。</summary>
    DuplicateModuleId,

    /// <summary>模块数量超限。</summary>
    TooManyModules,

    /// <summary>显示名为空。</summary>
    EmptyLabel,

    /// <summary>执行项数量超限。</summary>
    TooManyItems,

    /// <summary>执行项标识为空或非法。</summary>
    InvalidItemId,

    /// <summary>执行项标识重复。</summary>
    DuplicateItemId,

    /// <summary>命令为空（CommandType=Command）。</summary>
    EmptyCommand,

    /// <summary>脚本文件为空（CommandType=File）。</summary>
    EmptyCommandFile,
}

/// <summary>自定义模块校验问题（码 + 目标 + 细节；细节仅用于日志，不含敏感值）。</summary>
public sealed record CustomerModuleIssue(CustomerModuleIssueCode Code, string Target, string Detail);

/// <summary>
/// 自定义模块规则（纯领域校验，无 IO）：标识字符集、规模上限、执行项的必填项。
/// 决策：标识字符集在此强校验——标识会进入页面 Id（<c>module:{id}</c>）、分组键与
/// 日志文件名，放任任意字符串等于把路径/键的注入面留给用户输入。
/// </summary>
public static class CustomerModuleRules
{
    /// <summary>单个标识最大长度。</summary>
    public const int MaxIdLength = 64;

    /// <summary>自定义模块数量上限（防止一次性注册过多拖慢侧栏装配）。</summary>
    public const int MaxModules = 64;

    /// <summary>单模块执行项数量上限。</summary>
    public const int MaxItemsPerModule = 100;

    /// <summary>标识是否合法（kebab-case：字母/数字开头，仅 a-z0-9 与 . _ -）。</summary>
    /// <param name="value">待校验标识。</param>
    /// <returns>合法返回 true。</returns>
    public static bool IsValidId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength)
            return false;

        // 首字符必须是字母或数字（禁止以 . - _ 开头，避免隐藏文件/光学歧义）。
        if (!char.IsAsciiLetterOrDigit(value[0]))
            return false;

        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                continue;
            return false;
        }
        return true;
    }

    /// <summary>规范化（去空白；标识转小写）。非法输入原样返回，交由 <see cref="Validate"/> 报错。</summary>
    /// <param name="module">原始定义。</param>
    /// <returns>规范化后的定义（新实例）。</returns>
    public static CustomerModuleDefinition Normalize(CustomerModuleDefinition module) => module with
    {
        Id = (module.Id ?? string.Empty).Trim().ToLowerInvariant(),
        Label = (module.Label ?? string.Empty).Trim(),
        Items = (module.Items ?? Array.Empty<CustomerModuleExecItemDefinition>())
            .Select(i => i with
            {
                Id = (i.Id ?? string.Empty).Trim().ToLowerInvariant(),
                Name = (i.Name ?? string.Empty).Trim(),
                Command = (i.Command ?? string.Empty).Trim(),
                CommandFile = (i.CommandFile ?? string.Empty).Trim(),
                PidPath = (i.PidPath ?? string.Empty).Trim(),
                ConfigPaths = NormalizePaths(i.ConfigPaths),
                LogPaths = NormalizePaths(i.LogPaths),
            })
            .ToArray(),
        ConfigPaths = NormalizePaths(module.ConfigPaths),
        LogPaths = NormalizePaths(module.LogPaths),
    };

    /// <summary>校验单个模块（不含跨模块重名）。</summary>
    /// <param name="module">待校验定义（建议先 <see cref="Normalize"/>）。</param>
    /// <returns>问题列表；空=合法。</returns>
    public static IReadOnlyList<CustomerModuleIssue> Validate(CustomerModuleDefinition module)
    {
        var issues = new List<CustomerModuleIssue>();
        if (string.IsNullOrEmpty(module.Id))
        {
            issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.EmptyModuleId, string.Empty, "id is empty"));
            return issues;
        }
        if (!IsValidId(module.Id))
            issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.InvalidModuleId, module.Id, "id must be kebab-case"));

        if (string.IsNullOrEmpty(module.Label))
            issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.EmptyLabel, module.Id, "label is empty"));

        if (module.Items.Count > MaxItemsPerModule)
            issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.TooManyItems, module.Id, $"items > {MaxItemsPerModule}"));

        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in module.Items)
        {
            if (!IsValidId(item.Id))
            {
                issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.InvalidItemId, module.Id, "item id invalid"));
                continue;
            }
            if (!itemIds.Add(item.Id))
                issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.DuplicateItemId, module.Id, item.Id));

            if (item.CommandType == CustomerCommandType.File)
            {
                if (string.IsNullOrEmpty(item.CommandFile))
                    issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.EmptyCommandFile, module.Id, item.Id));
            }
            else if (string.IsNullOrEmpty(item.Command))
            {
                issues.Add(new CustomerModuleIssue(CustomerModuleIssueCode.EmptyCommand, module.Id, item.Id));
            }
        }
        return issues;
    }

    /// <summary>
    /// 批量规范化 + 过滤：丢弃非法模块与重复标识，并报出全部问题（fail-closed：坏条目不影响好条目）。
    /// </summary>
    /// <param name="modules">原始定义集（可为 null）。</param>
    /// <param name="issues">输出的问题列表（含被丢弃条目）。</param>
    /// <returns>可用模块（保持输入顺序）。</returns>
    public static IReadOnlyList<CustomerModuleDefinition> Filter(
        IEnumerable<CustomerModuleDefinition>? modules,
        out IReadOnlyList<CustomerModuleIssue> issues)
    {
        var collected = new List<CustomerModuleIssue>();
        var kept = new List<CustomerModuleDefinition>();
        if (modules is null)
        {
            issues = collected;
            return kept;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in modules)
        {
            var module = Normalize(raw);
            var moduleIssues = Validate(module);
            if (moduleIssues.Count > 0)
            {
                collected.AddRange(moduleIssues);
                continue;
            }
            if (!seen.Add(module.Id))
            {
                collected.Add(new CustomerModuleIssue(CustomerModuleIssueCode.DuplicateModuleId, module.Id, "duplicate id"));
                continue;
            }
            if (kept.Count >= MaxModules)
            {
                collected.Add(new CustomerModuleIssue(CustomerModuleIssueCode.TooManyModules, module.Id, $"modules > {MaxModules}"));
                continue;
            }
            kept.Add(module);
        }

        issues = collected;
        return kept;
    }

    // 去空白 + 丢弃空条目（保留名称，空名允许由 UI 按路径末段兜底）。
    private static IReadOnlyList<CustomerPathEntry> NormalizePaths(IReadOnlyList<CustomerPathEntry>? paths)
    {
        if (paths is null || paths.Count == 0)
            return Array.Empty<CustomerPathEntry>();

        var list = new List<CustomerPathEntry>(paths.Count);
        foreach (var p in paths)
        {
            var path = (p.Path ?? string.Empty).Trim();
            if (path.Length == 0)
                continue;
            list.Add(p with { Name = (p.Name ?? string.Empty).Trim(), Path = path });
        }
        return list;
    }
}
