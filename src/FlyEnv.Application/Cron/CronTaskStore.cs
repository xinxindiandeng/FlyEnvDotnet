using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyEnv.Application.Cron;

/// <summary>定时任务文档加载结果（fail-closed：坏文件返回空文档 + 原因，不阻塞启动）。</summary>
public sealed record CronLoadResult
{
    /// <summary>文档（文件缺失/损坏时为空文档）。</summary>
    public CronDocument Document { get; init; } = new();

    /// <summary>文件是否存在。</summary>
    public bool FileExists { get; init; }

    /// <summary>IO/解析失败原因（空=正常）。</summary>
    public string Error { get; init; } = string.Empty;
}

/// <summary>
/// 定时任务持久化（<c>cron-jobs.json</c>）：加载/保存 + 归一化（标识补齐、名称兜底、上限）。
/// 写入先落 <c>.tmp</c> 再原子替换，旧文件备份 <c>.bak</c>。
/// </summary>
public static class CronTaskStore
{
    /// <summary>任务数上限（防止手改文件塞爆调度循环）。</summary>
    public const int MaxTasks = 200;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>读取任务（缺失=空文档且不算错误；损坏=空文档 + 原因）。</summary>
    /// <param name="path">文件全路径。</param>
    /// <returns>加载结果（已归一化）。</returns>
    public static CronLoadResult Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new CronLoadResult { FileExists = false };

        try
        {
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<CronDocument>(stream, Options) ?? new CronDocument();
            return new CronLoadResult { Document = Normalize(document), FileExists = true };
        }
        catch (JsonException ex)
        {
            return new CronLoadResult { FileExists = true, Error = "invalid json: " + ex.Message };
        }
        catch (IOException ex)
        {
            return new CronLoadResult { FileExists = true, Error = "io error: " + ex.Message };
        }
        catch (UnauthorizedAccessException ex)
        {
            return new CronLoadResult { FileExists = true, Error = "access denied: " + ex.Message };
        }
    }

    /// <summary>写入任务（目录不存在则创建；先写 <c>.tmp</c> 再原子替换）。</summary>
    /// <param name="path">文件全路径。</param>
    /// <param name="document">文档（内部先归一化）。</param>
    public static void Save(string path, CronDocument document)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var normalized = Normalize(document);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, normalized, Options);

        if (File.Exists(path))
        {
            try
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            catch (IOException)
            {
                // 备份失败不影响主流程。
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// 归一化：空标识补 GUID、名称兜底（取命令首行前 24 字）、去重标识、数量上限。
    /// **不计算 <see cref="CronTask.NextRunAt"/>**——调度时间由 <c>CronService</c> 按注入时钟负责，
    /// 否则保存时会用真实时钟覆盖服务算好的值（并原地改到调用方实例）。
    /// 返回副本，不改入参。
    /// </summary>
    /// <param name="document">原始文档（不会被修改）。</param>
    /// <returns>归一化后的新文档。</returns>
    public static CronDocument Normalize(CronDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tasks = new List<CronTask>();
        foreach (var source in document.Tasks ?? [])
        {
            if (source is null || string.IsNullOrWhiteSpace(source.Command))
                continue;

            var task = source.Clone();
            if (string.IsNullOrWhiteSpace(task.Id) || !seen.Add(task.Id))
            {
                task.Id = Guid.NewGuid().ToString("n");
                seen.Add(task.Id);
            }

            task.Command = task.Command.Trim();
            task.Schedule = string.IsNullOrWhiteSpace(task.Schedule) ? "*/5 * * * *" : task.Schedule.Trim();
            task.Name = string.IsNullOrWhiteSpace(task.Name) ? DeriveName(task.Command) : task.Name.Trim();

            tasks.Add(task);
            if (tasks.Count >= MaxTasks)
                break;
        }

        return new CronDocument { Version = document.Version <= 0 ? 1 : document.Version, Tasks = tasks };
    }

    // 名称兜底：命令首行前 24 字。
    private static string DeriveName(string command)
    {
        var line = command.Split('\n', 2)[0].Trim();
        if (line.Length == 0)
            return CronStrings.DefaultName;
        return line.Length <= 24 ? line : line[..24];
    }
}
