using System.Globalization;
using CommunityToolkit.Mvvm.Input;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 服务管理视图模型的日志/配置页签：tail 读取、配置加载保存、目录打开与文件定位约定。
/// 启停主链路见 <c>ServiceManagementViewModel.cs</c>。
/// </summary>
public sealed partial class ServiceManagementViewModel
{
    /// <summary>
    /// 读取日志 tail（模块安装目录 logs/、data/ 优先，回退全局日志目录；验收清单 8）。
    /// 返回文本而非写共享属性：错误日志/访问日志两个页签同时在场，写同一份会被后加载的覆盖。
    /// </summary>
    /// <param name="kind">日志类型（文件名包含匹配；null=全部）。</param>
    public async Task<string> ReadLogsAsync(string? kind)
    {
        try
        {
            var latest = await ResolveLatestLogAsync(kind).ConfigureAwait(true);
            return latest is null ? UiStrings.StatusNoLogs : Tail(latest, 200);
        }
        catch (Exception ex)
        {
            // 读失败别留空白（构造里是 fire-and-forget，异常否则无人观察）。
            return ex.Message;
        }
    }

    // 模块日志优先：安装目录 logs/（nginx 等）、data/（MySQL 的 flyenv-error.log），再回退全局日志目录。
    // ponytail: 目录启发式，模块多了给档案加 LogLayout 字段升级。
    private async Task<string?> ResolveLatestLogAsync(string? kind)
    {
        var extractDir = await ResolveExtractDirAsync().ConfigureAwait(true);
        var dirs = string.IsNullOrEmpty(extractDir)
            ? new[] { _logsDir }
            : new[] { Path.Combine(extractDir, "logs"), Path.Combine(extractDir, "data"), _logsDir };
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir))
                continue;
            var hit = TryFindLatestLog(dir, kind);
            if (hit is not null)
                return hit;
        }
        return null;
    }

    /// <summary>加载配置文件（按安装目录约定定位；未定位到显示占位）。</summary>
    [RelayCommand]
    private async Task LoadConfigAsync()
    {
        var extractDir = await ResolveExtractDirAsync().ConfigureAwait(true);
        var path = extractDir is null ? null : TryFindConfigFile(extractDir);
        ConfigPath = path;
        ConfigText = path is null ? UiStrings.StatusNoConfig : await File.ReadAllTextAsync(path).ConfigureAwait(true);
    }

    /// <summary>保存配置文件（写回原路径；未定位到则忽略）。</summary>
    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        if (ConfigPath is null)
        {
            StatusText = UiStrings.StatusNoConfig;
            return;
        }
        await File.WriteAllTextAsync(ConfigPath, ConfigText).ConfigureAwait(true);
        StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusConfigSaved, ConfigPath);
    }

    /// <summary>打开日志所在目录（模块日志优先，回退全局日志目录；系统文件管理器）。</summary>
    [RelayCommand]
    private async Task OpenLogsDirAsync()
    {
        var latest = await ResolveLatestLogAsync(null).ConfigureAwait(true);
        TryOpenDirectory(latest ?? _logsDir);
    }

    /// <summary>打开配置所在目录（定位到配置文件位置；未定位到则提示）。</summary>
    [RelayCommand]
    private void OpenConfigDir()
    {
        if (ConfigPath is null)
        {
            StatusText = UiStrings.StatusNoConfig;
            return;
        }
        var dir = Path.GetDirectoryName(ConfigPath);
        if (string.IsNullOrEmpty(dir))
        {
            StatusText = UiStrings.StatusNoConfig;
            return;
        }
        TryOpenDirectory(dir);
    }

    // LogsDir 下最新修改的 .log 文件（kind 非空则按文件名包含 error/access 过滤；无 → null）。
    internal static string? TryFindLatestLog(string logsDir, string? kind = null)
        => new DirectoryInfo(logsDir)
            .EnumerateFiles("*.log")
            .Where(f => kind is null || f.Name.Contains(kind, System.StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;

    // 配置文件约定定位：{root}/conf/*.conf（nginx/php-fpm）→ {root}/*.ini（php/mysql）→ {root}/*.conf。
    // ponytail: 约定启发式覆盖三大件；档案加 ConfLayout 字段是正解，模块多时升级。
    internal static string? TryFindConfigFile(string extractDir)
    {
        var confDir = Path.Combine(extractDir, "conf");
        if (Directory.Exists(confDir))
        {
            var inConf = Directory.EnumerateFiles(confDir, "*.conf").FirstOrDefault()
                         ?? Directory.EnumerateFiles(confDir, "*.ini").FirstOrDefault();
            if (inConf is not null)
                return inConf;
        }
        return Directory.EnumerateFiles(extractDir, "*.ini").FirstOrDefault()
               ?? Directory.EnumerateFiles(extractDir, "*.conf").FirstOrDefault();
    }

    // 文件末尾 N 行（环形缓冲，大文件也只留 N 行）。
    // 必须共享读写打开：nginx/mysql 会一直握着日志句柄，File.ReadAllLines 默认独占写
    // 直接 IOException("being used by another process")，页面就只剩空白。
    internal static string Tail(string path, int lines)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var ring = new Queue<string>(lines);
        while (reader.ReadLine() is { } line)
        {
            ring.Enqueue(line);
            if (ring.Count > lines)
                ring.Dequeue();
        }
        return string.Join(Environment.NewLine, ring);
    }
}
