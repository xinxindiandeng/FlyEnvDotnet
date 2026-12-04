using System.Globalization;
using System.Text;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Core.Concurrency;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.Cron;

/// <summary>
/// 定时任务服务：任务 CRUD + 持久化 + 到期执行 + 输出落盘。
/// 调度用「轮询到期」而非系统计划任务（跨平台一致、可测）：每 <see cref="TickInterval"/>
/// 检查一次 <c>NextRunAt &lt;= now</c>，执行后按当前时刻重算下次时间（不补跑历史积压）。
/// 同一任务不重叠执行（上一次未结束则跳过并记录原因）。
/// </summary>
public sealed class CronService : IAsyncDisposable
{
    /// <summary>持久化文件名（位于运行目录根）。</summary>
    public const string FileName = "cron-jobs.json";

    /// <summary>单次执行保留的输出字符上限（落盘日志另有 1 MB 轮转）。</summary>
    public const int MaxCapturedChars = 8000;

    /// <summary>日志文件轮转阈值（字节）。</summary>
    public const long MaxLogBytes = 1024 * 1024;

    private readonly string _storePath;
    private readonly string _logsDir;
    private readonly ICommandExecutor _executor;
    private readonly IBackgroundTaskRegistry _registry;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _saveLock = new();
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private readonly List<CronTask> _tasks = [];
    private readonly CancellationTokenSource _loopCts = new();
    private Task? _loop;
    private bool _disposed;

    /// <summary>构造服务。</summary>
    /// <param name="storePath">任务文件路径（cron-jobs.json）。</param>
    /// <param name="logsDir">输出日志目录（{logs}/cron）。</param>
    /// <param name="executor">命令执行器（建议用较长软超时的实例）。</param>
    /// <param name="registry">后台任务登记表（轮询循环须经它登记，FLY1003）。</param>
    /// <param name="clock">时钟（默认系统时间；测试注入以驱动到期判定）。</param>
    public CronService(
        string storePath,
        string logsDir,
        ICommandExecutor executor,
        IBackgroundTaskRegistry registry,
        Func<DateTimeOffset>? clock = null)
    {
        _storePath = storePath;
        _logsDir = logsDir;
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>任务快照（按文件顺序）。</summary>
    public IReadOnlyList<CronTask> Tasks => _tasks;

    /// <summary>加载/保存错误（空=正常）。</summary>
    public string Error { get; private set; } = string.Empty;

    /// <summary>调度轮询间隔（默认 15 秒）。</summary>
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>任务执行完成（参数=任务标识；界面据此刷新行状态）。</summary>
    public event EventHandler<string>? TaskCompleted;

    /// <summary>加载任务文件（缺失/损坏时为空列表，不抛）。</summary>
    public void Load()
    {
        var result = CronTaskStore.Load(_storePath);
        Error = result.Error;
        _tasks.Clear();
        var now = _clock();
        foreach (var task in result.Document.Tasks)
        {
            // 下次执行以「当前时刻」为基准重算（重启后不补跑积压；停用任务保持为空）。
            task.NextRunAt = task.Enabled ? NextRun(task.Schedule, now) : null;
            _tasks.Add(task);
        }
    }

    /// <summary>新建任务（表达式无效/命令为空时抛 <see cref="ArgumentException"/>）。</summary>
    /// <param name="name">显示名（空=按命令推导）。</param>
    /// <param name="command">命令行。</param>
    /// <param name="schedule">cron 表达式。</param>
    /// <param name="enabled">是否启用。</param>
    /// <returns>新任务。</returns>
    public CronTask Add(string name, string command, string schedule, bool enabled)
    {
        Validate(command, schedule);
        var now = _clock();
        var task = new CronTask
        {
            Id = Guid.NewGuid().ToString("n"),
            Name = string.IsNullOrWhiteSpace(name) ? DeriveName(command) : name.Trim(),
            Command = command.Trim(),
            Schedule = schedule.Trim(),
            Enabled = enabled,
            NextRunAt = NextRun(schedule, now),
        };
        _tasks.Add(task);
        Save();
        return task;
    }

    /// <summary>修改任务（表达式无效/命令为空时抛 <see cref="ArgumentException"/>）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="name">显示名。</param>
    /// <param name="command">命令行。</param>
    /// <param name="schedule">cron 表达式。</param>
    /// <param name="enabled">是否启用。</param>
    /// <returns>是否找到并修改。</returns>
    public bool Update(string id, string name, string command, string schedule, bool enabled)
    {
        var task = Find(id);
        if (task is null)
            return false;

        Validate(command, schedule);
        task.Name = string.IsNullOrWhiteSpace(name) ? DeriveName(command) : name.Trim();
        task.Command = command.Trim();
        task.Schedule = schedule.Trim();
        task.Enabled = enabled;
        task.NextRunAt = NextRun(task.Schedule, _clock());
        Save();
        return true;
    }

    /// <summary>删除任务。</summary>
    /// <param name="id">任务标识。</param>
    /// <returns>是否找到并删除。</returns>
    public bool Remove(string id)
    {
        var task = Find(id);
        if (task is null)
            return false;
        _tasks.Remove(task);
        Save();
        return true;
    }

    /// <summary>启用/停用（启用时按当前时刻重算下次执行）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="enabled">是否启用。</param>
    /// <returns>是否找到。</returns>
    public bool SetEnabled(string id, bool enabled)
    {
        var task = Find(id);
        if (task is null)
            return false;
        task.Enabled = enabled;
        task.NextRunAt = enabled ? NextRun(task.Schedule, _clock()) : null;
        Save();
        return true;
    }

    /// <summary>按标识查任务。</summary>
    /// <param name="id">任务标识。</param>
    /// <returns>任务或 null。</returns>
    public CronTask? Find(string id)
        => _tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

    /// <summary>启动后台轮询（幂等；异常只记 <see cref="Error"/>，不使宿主崩溃）。</summary>
    public void Start()
    {
        if (_loop is not null)
            return;

        _loop = _registry.RunTrackedAsync(async ct =>
        {
            using var timer = new PeriodicTimer(TickInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    try
                    {
                        await RunDueAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Error = string.Format(CultureInfo.CurrentCulture, CronStrings.RunFailed, ex.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止。
            }
        }, "cron-scheduler", _loopCts.Token);
    }

    /// <summary>
    /// 执行所有到期任务（测试与后台轮询共用同一入口）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>实际执行的任务数（跳过的不计）。</returns>
    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var now = _clock();
        var due = _tasks
            .Where(t => t.Enabled && t.NextRunAt is { } next && next <= now)
            .ToArray();

        var executed = 0;
        foreach (var task in due)
        {
            var result = await ExecuteAsync(task, ct).ConfigureAwait(false);
            if (result.Executed)
                executed++;
        }
        return executed;
    }

    /// <summary>立即执行一次（不改变启用状态；表达式无效时不执行）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public async Task<CronRunResult> RunNowAsync(string id, CancellationToken ct)
    {
        var task = Find(id);
        if (task is null)
            return new CronRunResult { Error = string.Format(CultureInfo.CurrentCulture, CronStrings.NotFound, id) };

        if (!CronExpression.TryParse(task.Schedule, out _, out var error))
            return new CronRunResult { Error = error };

        return await ExecuteAsync(task, ct).ConfigureAwait(false);
    }

    /// <summary>读取任务输出日志尾部（最多 <paramref name="maxChars"/> 字符）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="maxChars">保留的尾部字符数。</param>
    /// <returns>日志文本（无日志时为空）。</returns>
    public string ReadOutput(string id, int maxChars = 20000)
    {
        var path = LogPath(id);
        try
        {
            if (!File.Exists(path))
                return string.Empty;

            var text = File.ReadAllText(path, Encoding.UTF8);
            return text.Length <= maxChars ? text : text[^maxChars..];
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>清空任务输出日志（不存在视为成功）。</summary>
    /// <param name="id">任务标识。</param>
    /// <returns>是否已清理（IO 失败返回 false）。</returns>
    public bool ClearOutput(string id)
    {
        var path = LogPath(id);
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>保存任务文件（串行化；失败只记 <see cref="Error"/>）。</summary>
    public void Save()
    {
        try
        {
            lock (_saveLock)
            {
                CronTaskStore.Save(_storePath, new CronDocument { Tasks = [.. _tasks] });
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    // 单任务执行：重叠保护 + 命令切分 + 执行 + 落盘日志 + 重算下次时间。
    private async Task<CronRunResult> ExecuteAsync(CronTask task, CancellationToken ct)
    {
        if (!_running.Add(task.Id))
            return new CronRunResult { Error = CronStrings.Overlap };

        var startedAt = _clock();
        try
        {
            var tokens = CustomerCommandLine.Split(task.Command);
            if (tokens.Count == 0)
            {
                task.LastError = CronStrings.EmptyCommand;
                task.LastRunAt = startedAt;
                task.NextRunAt = NextRun(task.Schedule, startedAt);
                Save();
                return new CronRunResult { Error = CronStrings.EmptyCommand };
            }

            var request = new CommandRequest
            {
                FileName = tokens[0],
                Arguments = tokens.Skip(1).ToArray(),
            };

            CommandResult result;
            try
            {
                result = await _executor.RunAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                task.LastRunAt = startedAt;
                task.LastError = string.Format(CultureInfo.CurrentCulture, CronStrings.RunFailed, ex.Message);
                task.NextRunAt = NextRun(task.Schedule, startedAt);
                Save();
                TaskCompleted?.Invoke(this, task.Id);
                return new CronRunResult { Error = task.LastError };
            }

            task.LastRunAt = startedAt;
            task.LastExitCode = result.ExitCode;
            task.RunCount++;
            task.LastError = result.ExitCode == 0
                ? null
                : string.Format(CultureInfo.CurrentCulture, CronStrings.RunFailed, "exit " + result.ExitCode);
            task.NextRunAt = NextRun(task.Schedule, _clock());

            var stdout = Truncate(result.StandardOutput);
            var stderr = Truncate(result.StandardError);
            AppendLog(task, startedAt, result, stdout, stderr);
            Save();
            TaskCompleted?.Invoke(this, task.Id);

            return new CronRunResult
            {
                Executed = true,
                ExitCode = result.ExitCode,
                Error = task.LastError,
                StandardOutput = stdout,
                StandardError = stderr,
            };
        }
        finally
        {
            _running.Remove(task.Id);
        }
    }

    // 追加一段执行日志（超过阈值先轮转，避免无限增长）。
    private void AppendLog(CronTask task, DateTimeOffset startedAt, CommandResult result, string stdout, string stderr)
    {
        try
        {
            Directory.CreateDirectory(_logsDir);
            var path = LogPath(task.Id);
            var rotate = false;
            if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                rotate = true;

            var builder = new StringBuilder();
            if (rotate)
                builder.AppendLine("[log rotated]");
            builder.Append('[').Append(startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Append("] exit=").Append(result.ExitCode);
            if (result.TimedOut)
                builder.Append(" (timeout)");
            builder.AppendLine();
            if (stdout.Length > 0)
                builder.AppendLine(stdout);
            if (stderr.Length > 0)
                builder.AppendLine("[stderr] " + stderr);
            builder.AppendLine("----");

            if (rotate)
                File.WriteAllText(path, builder.ToString(), Encoding.UTF8);
            else
                File.AppendAllText(path, builder.ToString(), Encoding.UTF8);
        }
        catch (IOException)
        {
            // 日志写失败不影响任务结果（Error 由调用方状态体现）。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    private string LogPath(string id) => Path.Combine(_logsDir, Sanitize(id) + ".log");

    // 标识进文件名前净化（手改文件可能塞入路径分隔符）。
    private static string Sanitize(string id)
    {
        var chars = id.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray();
        return chars.Length == 0 ? "task" : new string(chars);
    }

    private static string Truncate(string text)
        => text.Length <= MaxCapturedChars ? text : text[..MaxCapturedChars] + "…";

    private static void Validate(string command, string schedule)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException(CronStrings.EmptyCommand, nameof(command));
        if (!CronExpression.TryParse(schedule, out _, out var error))
            throw new ArgumentException(error, nameof(schedule));
    }

    private static DateTimeOffset? NextRun(string schedule, DateTimeOffset now)
        => CronExpression.TryParse(schedule, out var expression, out _)
            ? expression!.NextOccurrence(now)
            : null;

    private static string DeriveName(string command)
    {
        var line = command.Trim().Split('\n', 2)[0].Trim();
        if (line.Length == 0)
            return CronStrings.DefaultName;
        return line.Length <= 24 ? line : line[..24];
    }

    /// <summary>停止轮询并释放资源。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            await _loopCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 已释放。
        }

        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 正常停止。
            }
        }

        _loopCts.Dispose();
    }
}
