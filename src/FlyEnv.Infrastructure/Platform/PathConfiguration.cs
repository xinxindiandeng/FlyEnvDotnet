using System.IO;
using System.Text.Json;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>下载目录的取值来源（用于向用户如实说明"这个路径是谁定的"）。</summary>
public enum DownloadsDirSource
{
    /// <summary>未配置 → 默认 &lt;runpath&gt;/downloads。</summary>
    Default,

    /// <summary>来自 &lt;runpath&gt;/settings.json 的 downloadsDir（设置页写入）。</summary>
    Settings,

    /// <summary>来自环境变量 FLYENV_DOWNLOADS。</summary>
    Environment,

    /// <summary>来自命令行 --downloads。</summary>
    CommandLine,
}

/// <summary>
/// 路径配置契约（开发文档 I3 / R3 路径配置）。
/// 提供日志/下载/模块目录的解析；默认运行目录，支持 --runpath 与 FLYENV_RUNPATH 覆盖。
/// </summary>
public interface IPathConfiguration
{
    /// <summary>运行根目录。</summary>
    string RunPath { get; }

    /// <summary>日志目录。</summary>
    string LogsDir { get; }

    /// <summary>下载目录（访问即创建目录）。</summary>
    string DownloadsDir { get; }

    /// <summary>
    /// 下载目录的**路径**（只算不建）。
    /// 只读命令（<c>flyenv paths</c>）与设置页展示必须用它——用 <see cref="DownloadsDir"/> 会顺手建出目录，
    /// "我只是看一眼"不该在磁盘上留下东西。
    /// </summary>
    string DownloadsDirPath { get; }

    /// <summary>下载目录的取值来源（默认/设置文件/环境变量/命令行）。</summary>
    DownloadsDirSource DownloadsSource { get; }

    /// <summary>模块目录。</summary>
    string ModulesDir { get; }

    /// <summary>运行态目录（A11 PID 文件持久化，&lt;runpath&gt;/runtime/）。</summary>
    string RuntimeDir { get; }

    /// <summary>
    /// 将相对路径解析为运行目录下的绝对路径（已存在的根路径原样返回）。
    /// </summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>绝对路径。</returns>
    string Resolve(string relative);
}

/// <summary>
/// 路径配置实现（I3 / R3）。
/// 默认目录：&lt;运行目录&gt;/logs、downloads、modules。
/// 运行目录覆盖优先级：--runpath 显式 &gt; 环境变量 FLYENV_RUNPATH &gt; AppContext.BaseDirectory。
/// 下载目录覆盖优先级：--downloads &gt; 环境变量 FLYENV_DOWNLOADS &gt; settings.json 的 downloadsDir &gt; &lt;runpath&gt;/downloads。
/// <para>
/// 为什么下载目录要能单独指出去：模块目录和 vhost 跟运行目录强绑定（服务进程要按它启动），
/// 但 zip 只是安装介质——用户常见诉求是"程序放 SSD、安装包堆机械盘"。绑定在一起就只能整体搬家。
/// 相对路径按运行目录解析，绝对路径原样使用。
/// </para>
/// </summary>
public sealed class PathConfiguration : IPathConfiguration
{
    /// <summary>下载目录的环境变量名（与 --downloads 等价，供脚本/容器使用）。</summary>
    public const string DownloadsEnvVar = "FLYENV_DOWNLOADS";

    /// <summary>settings.json 里下载目录的键名（设置页写入）。</summary>
    public const string DownloadsSettingsKey = "downloadsDir";

    private readonly string _runPath;
    private readonly string? _downloadsOverride;

    /// <summary>
    /// 构造路径配置。
    /// </summary>
    /// <param name="runPathOverride">--runpath 显式覆盖（null=按优先级解析）。</param>
    /// <param name="downloadsOverride">--downloads 显式覆盖（null=按优先级解析）。</param>
    public PathConfiguration(string? runPathOverride = null, string? downloadsOverride = null)
    {
        // 决策：覆盖优先级 runpath > env > 默认；默认即运行目录（验收清单 2）。
        var env = Environment.GetEnvironmentVariable("FLYENV_RUNPATH");
        _runPath = !string.IsNullOrWhiteSpace(runPathOverride) ? runPathOverride!
            : !string.IsNullOrWhiteSpace(env) ? env!
            : AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

        (_downloadsOverride, DownloadsSource) = ResolveDownloads(
            downloadsOverride, Environment.GetEnvironmentVariable(DownloadsEnvVar), ReadSettingsDownloads(_runPath));
    }

    /// <inheritdoc />
    public string RunPath => _runPath;

    /// <inheritdoc />
    public string LogsDir => Ensure(Path.Combine(_runPath, "logs"));

    /// <inheritdoc />
    public string DownloadsDir => Ensure(DownloadsDirPath);

    /// <inheritdoc />
    public string DownloadsDirPath => _downloadsOverride is null
        ? Path.Combine(_runPath, "downloads")
        : Path.IsPathRooted(_downloadsOverride)
            ? _downloadsOverride
            : Path.Combine(_runPath, _downloadsOverride);

    /// <inheritdoc />
    public DownloadsDirSource DownloadsSource { get; }

    /// <inheritdoc />
    public string ModulesDir => Ensure(Path.Combine(_runPath, "modules"));

    /// <inheritdoc />
    public string RuntimeDir => Ensure(Path.Combine(_runPath, "runtime"));

    /// <inheritdoc />
    public string Resolve(string relative)
        => Path.IsPathRooted(relative) ? relative : Path.Combine(_runPath, relative);

    // 惰性创建目录（首次访问时），避免构造期副作用过重。
    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    // 下载目录四级解析：命令行 > 环境变量 > settings.json > 默认。
    // 做成纯函数（三个来源都当参数传）是为了能直接单测全部四个分支：
    // "改进程环境变量再构造"在并行测试里会污染别的用例（很多测试都 new PathConfiguration）。
    internal static (string? Path, DownloadsDirSource Source) ResolveDownloads(
        string? cli, string? env, string? settings)
    {
        if (!string.IsNullOrWhiteSpace(cli))
            return (cli, DownloadsDirSource.CommandLine);
        if (!string.IsNullOrWhiteSpace(env))
            return (env, DownloadsDirSource.Environment);
        if (!string.IsNullOrWhiteSpace(settings))
            return (settings, DownloadsDirSource.Settings);
        return (null, DownloadsDirSource.Default);
    }

    // 从 settings.json 读 downloadsDir。这里刻意"读不到就当没配"：
    // 设置文件缺失/损坏/无权限都不该让程序起不来（路径解析是启动关键路径）。
    private static string? ReadSettingsDownloads(string runPath)
    {
        var path = Path.Combine(runPath, "settings.json");
        try
        {
            if (!File.Exists(path))
                return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(DownloadsSettingsKey, out var value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
