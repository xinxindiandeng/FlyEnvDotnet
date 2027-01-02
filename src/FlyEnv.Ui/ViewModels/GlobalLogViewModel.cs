using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 全局日志中心视图模型（P8 界面 09）：聚合各模块日志 + 过滤 + 尾部跟踪。
/// 数据面：_logsDir 下 {module}/*.log 聚合读取（只读文件尾部固定窗口，见 <c>Tail</c>）；
/// tail 订阅经 <see cref="TailEnabled"/> 开关 + 定时刷新（节流，不阻塞 UI）。
/// 页面切走由 View 层 Dispose 停止刷新。
/// </summary>
public sealed partial class GlobalLogViewModel : ObservableObject
{
    private readonly string _logsDir;
    private readonly IReadOnlyList<string> _moduleNames;
    private int _tailLines = 200;

    /// <summary>日志行（最新在前）。</summary>
    public ObservableCollection<LogLine> Lines { get; } = new();

    /// <summary>模块过滤项（「全部」+ 各模块）。</summary>
    public ObservableCollection<string> ModuleFilter { get; } = new();

    /// <summary>级别过滤项。</summary>
    public IReadOnlyList<string> LevelFilter { get; } = new[] { UiStrings.AuditAll, "INFO", "WARN", "ERROR" };

    /// <summary>当前选中模块（null/空=全部）。</summary>
    [ObservableProperty]
    private string? _selectedModule;

    /// <summary>当前选中级别（null/空=全部）。</summary>
    [ObservableProperty]
    private string? _selectedLevel;

    /// <summary>关键字过滤。</summary>
    [ObservableProperty]
    private string _keyword = string.Empty;

    /// <summary>是否跟随尾部（true=定时自动刷新；false=暂停）。</summary>
    [ObservableProperty]
    private bool _tailEnabled = true;

    /// <summary>状态文本（刷新结果）。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>日志行（时间 + 模块 + 级别 + 内容）。</summary>
    public sealed record LogLine(string At, string Module, string Level, string Text);

    /// <summary>构造全局日志中心 VM。</summary>
    /// <param name="logsDir">日志目录（R3 paths.logs）。</param>
    /// <param name="moduleNames">模块名列表（过滤项；组合根透传）。</param>
    public GlobalLogViewModel(string logsDir, IReadOnlyList<string> moduleNames)
    {
        _logsDir = logsDir;
        _moduleNames = moduleNames;
        ModuleFilter.Add(UiStrings.AuditAll);
        foreach (var m in moduleNames)
            ModuleFilter.Add(m);
        _selectedModule = UiStrings.AuditAll;
    }

    /// <summary>刷新聚合日志（UI 线程调用；只读各日志文件尾部窗口，不做整文件读取）。</summary>
    public void Refresh()
    {
        try
        {
            var lines = CollectLines();
            Lines.Clear();
            foreach (var line in lines)
                Lines.Add(line);
            StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.LogRows, Lines.Count);
        }
        catch (Exception ex)
        {
            StatusText = FailureText.FromException(UiStrings.StatusFetchFailed, ex).Text;
        }
    }

    /// <summary>打开日志目录（系统文件管理器；P8 界面 09 补齐「打开日志文件」入口）。</summary>
    [RelayCommand]
    private void OpenLogDir()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _logsDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText = FailureText.FromException(UiStrings.StatusOpenFailed, ex).Text;
        }
    }

    // 聚合读取：遍历 {logs}/{module}/*.log 取最新文件末尾 N 行（默认 200，节流友好）。
    private IReadOnlyList<LogLine> CollectLines()
    {
        var all = new List<LogLine>();
        foreach (var module in _moduleNames)
        {
            var file = TryFindLatestLog(module);
            if (file is null)
                continue;
            var tail = Tail(file, _tailLines);
            foreach (var raw in tail)
                all.Add(ParseLine(module, raw));
        }
        return all
            .Where(Matches)
            .OrderByDescending(l => l.At, StringComparer.Ordinal)
            .ToList();
    }

    // 行解析：期望格式 "HH:mm:ss [LEVEL] text"（宽松：无级别字段按 INFO）。
    private static LogLine ParseLine(string module, string raw)
    {
        var trimmed = raw.Trim();
        var at = trimmed.Length >= 8 && trimmed[2] == ':' ? trimmed[..8] : string.Empty;
        var rest = at.Length > 0 ? trimmed[8..].TrimStart() : trimmed;
        var level = "INFO";
        if (rest.StartsWith("[", StringComparison.Ordinal) && rest.IndexOf(']') is var end && end > 1)
        {
            level = rest[1..end].ToUpperInvariant();
            rest = rest[(end + 1)..].TrimStart();
        }
        return new LogLine(at, module, level, rest);
    }

    // 过滤：模块/级别/关键字（关键字大小写不敏感子串）。
    private bool Matches(LogLine line)
        => (string.IsNullOrEmpty(SelectedModule) || SelectedModule == UiStrings.AuditAll || line.Module == SelectedModule)
           && (string.IsNullOrEmpty(SelectedLevel) || SelectedLevel == UiStrings.AuditAll || line.Level == SelectedLevel)
           && (string.IsNullOrEmpty(Keyword) || line.Text.Contains(Keyword, StringComparison.OrdinalIgnoreCase));

    private string? TryFindLatestLog(string module)
    {
        var dir = Path.Combine(_logsDir, module);
        if (!Directory.Exists(dir))
            return null;
        // 显式按扩展名再筛一次：Windows 的 8.3 短名匹配会让 "*.log" 偶尔命中怪名字，
        // 轮转出来的 app.log.1 也不该被当成"当前日志"。
        return new DirectoryInfo(dir).EnumerateFiles("*.log")
            .Where(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    // 只读文件尾部 N 行（**不整文件读入**）。
    // 日志页每 2s 刷新一次，早先用 File.ReadAllLines 把整份 app.log 读进内存再切片：
    // 日志涨到几十 MB 时每次刷新都要在 UI 线程复制上百万字符，界面周期性卡死。
    // 这里改为定位到文件末尾固定窗口（≤256 KiB）再切行，开销与文件总大小无关。
    // internal：服务管理页签与客户模块日志页签共用这一份（同一类日志文件，别再写第二个读法）。
    internal static IReadOnlyList<string> Tail(string path, int lines)
    {
        const int maxBytes = 256 * 1024;

        using var fs = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = fs.Length;
        if (length == 0)
            return Array.Empty<string>();

        var start = Math.Max(0, length - maxBytes);
        fs.Seek(start, SeekOrigin.Begin);

        var buffer = new byte[length - start];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = fs.Read(buffer, read, buffer.Length - read);
            if (n <= 0)
                break;
            read += n;
        }

        if (read == 0)
            return Array.Empty<string>();

        var text = Encoding.UTF8.GetString(buffer, 0, read);
        var parts = text.Split('\n');

        // 从文件中间开始时首段是半行，丢弃；文件首部可能带 BOM，剥掉。
        var skip = start > 0 ? 1 : 0;
        if (skip == 0 && parts.Length > 0 && parts[0].Length > 0 && parts[0][0] == '\uFEFF')
            parts[0] = parts[0][1..];

        // 结尾换行不多算一行：按行读（ReadLine）语义 "1\n" 只有一行，但 Split 会多出一个空串。
        // 不丢掉它，日志页末尾就永远挂一条空行、尾部行数也少一行。
        var end = parts.Length > skip && parts[^1].Length == 0 ? parts.Length - 1 : parts.Length;

        var available = end - skip;
        if (available <= 0)
            return Array.Empty<string>();

        var take = Math.Min(lines, available);
        var result = new string[take];
        for (var i = 0; i < take; i++)
            result[i] = parts[end - take + i].TrimEnd('\r');

        return result;
    }
}
