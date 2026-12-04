using System.Text.Json;
using System.Text.Json.Serialization;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.CustomerModules;

/// <summary>自定义模块加载结果（fail-closed：坏文件返回空集 + 原因，不阻塞启动）。</summary>
public sealed record CustomerModuleLoadResult
{
    /// <summary>可用模块（已规范化、去重、过滤）。</summary>
    public IReadOnlyList<CustomerModuleDefinition> Modules { get; init; } = Array.Empty<CustomerModuleDefinition>();

    /// <summary>被丢弃条目的问题（码 + 目标；用于日志与界面提示）。</summary>
    public IReadOnlyList<CustomerModuleIssue> Issues { get; init; } = Array.Empty<CustomerModuleIssue>();

    /// <summary>文件是否存在。</summary>
    public bool FileExists { get; init; }

    /// <summary>IO/解析失败原因（空=正常；文件缺失也算正常）。</summary>
    public string Error { get; init; } = string.Empty;
}

/// <summary>
/// 自定义模块定义持久化（<c>customer-modules.json</c>）。
/// 格式带版本号，便于后续演进；写入先落临时文件再原子替换，避免半截文件。
/// </summary>
public static class CustomerModuleStore
{
    /// <summary>文件名（位于运行目录根）。</summary>
    public const string FileName = "customer-modules.json";

    /// <summary>当前文件格式版本。</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// 读取定义（文件缺失=空集且不算错误；损坏=空集 + <see cref="CustomerModuleLoadResult.Error"/>）。
    /// </summary>
    /// <param name="path">文件全路径。</param>
    /// <returns>加载结果。</returns>
    public static CustomerModuleLoadResult Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new CustomerModuleLoadResult { FileExists = false };

        try
        {
            using var stream = File.OpenRead(path);
            var file = JsonSerializer.Deserialize<CustomerModuleFileDto>(stream, Options);
            var modules = CustomerModuleRules.Filter(file?.Modules, out var issues);
            return new CustomerModuleLoadResult
            {
                Modules = modules,
                Issues = issues,
                FileExists = true,
            };
        }
        catch (JsonException ex)
        {
            return new CustomerModuleLoadResult { FileExists = true, Error = "invalid json: " + ex.Message };
        }
        catch (IOException ex)
        {
            return new CustomerModuleLoadResult { FileExists = true, Error = "io error: " + ex.Message };
        }
        catch (UnauthorizedAccessException ex)
        {
            return new CustomerModuleLoadResult { FileExists = true, Error = "access denied: " + ex.Message };
        }
    }

    /// <summary>
    /// 写入定义（目录不存在则创建；先写 <c>.tmp</c> 再原子替换）。
    /// </summary>
    /// <param name="path">文件全路径。</param>
    /// <param name="modules">模块集合（建议先规范化）。</param>
    public static void Save(string path, IReadOnlyList<CustomerModuleDefinition> modules)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var file = new CustomerModuleFileDto
        {
            Version = CurrentVersion,
            Modules = modules.ToArray(),
        };

        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, file, Options);

        File.Move(temp, path, overwrite: true);
    }

    // 文件根结构（版本 + 模块数组）。
    private sealed class CustomerModuleFileDto
    {
        public int Version { get; set; } = CurrentVersion;

        public CustomerModuleDefinition[]? Modules { get; set; }
    }
}
