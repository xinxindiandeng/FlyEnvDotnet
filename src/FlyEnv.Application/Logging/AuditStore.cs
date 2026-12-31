using System.Text;
using System.Text.Json;
using FlyEnv.Application.Json;
using FlyEnv.Infrastructure.Security;
using Serilog;

namespace FlyEnv.Application.Logging;

/// <summary>
/// 审计 sink 契约（开发文档 A9）。
/// </summary>
public interface IAuditSink
{
    /// <summary>记录一条审计事件（脱敏后落盘）。</summary>
    /// <param name="auditEvent">审计事件。</param>
    /// <param name="ct">取消令牌。</param>
    Task RecordAsync(AuditEvent auditEvent, CancellationToken ct);
}

/// <summary>
/// 审计查询契约（开发文档 A9 / P4 步骤 5 审计查看页数据面）。
/// 独立于 IAuditSink（ISP）：写消费方（Watchdog/Monitoring 等）不感知查询。
/// </summary>
public interface IAuditQuery
{
    /// <summary>按条件查询审计事件（最新在前，截 MaxEntries 条）。</summary>
    /// <param name="filter">过滤条件。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>匹配事件（新→旧）。</returns>
    Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditQueryFilter filter, CancellationToken ct);
}

/// <summary>
/// 文件审计 sink（A9 / 横切约定 §4）。
/// 以 JSON 行追加写入审计文件；串行化写入避免交错。
/// 决策：写前对 Detail 脱敏，禁止明文凭据/连接串进入审计（安全编码 §9）。
/// </summary>
public sealed class AuditStore : IAuditSink, IAuditQuery
{
    /// <summary>
    /// 审计文件名（单一事实源）。桌面宿主与 CLI 都从这里取：
    /// 以前两边各写一份字面量（<c>audit.log</c> / <c>audit.jsonl</c>），
    /// 结果同一台机器上出现两个审计文件，而 <c>flyenv paths</c> 的说明只提其中一个。
    /// </summary>
    public const string DefaultFileName = "audit.jsonl";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _filePath;

    /// <summary>构造文件审计 sink。</summary>
    /// <param name="auditFilePath">审计文件路径。</param>
    public AuditStore(string auditFilePath) => _filePath = auditFilePath;

    /// <inheritdoc />
    public async Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
    {
        var safe = auditEvent with { Detail = LoggingBootstrapper.Desensitize(auditEvent.Detail) };
        var line = JsonSerializer.Serialize(safe, typeof(AuditEvent), ApplicationJsonContext.Default);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 0600：审计行含执行过的命令与路径，属"不该同机可读"的一类（见 SecureFile 注释）。
            await SecureFile.AppendLineAsync(_filePath, line, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditQueryFilter filter, CancellationToken ct)
    {
        if (!File.Exists(_filePath))
            return Array.Empty<AuditEvent>();

        var cutoff = filter.Lookback is { } lb ? DateTimeOffset.UtcNow - lb : DateTimeOffset.MinValue;
        var module = string.IsNullOrEmpty(filter.Module) ? null : filter.Module;
        var matched = new List<AuditEvent>();
        // ponytail: 全文件流式扫描后排序（本机单用户审计量 KB~MB 级可接受）；
        // 升级路径：倒序分块读尾部 + 索引文件（大审计量场景）。
        await foreach (var line in File.ReadLinesAsync(_filePath, Encoding.UTF8, ct).ConfigureAwait(false))
        {
            if (line.Length == 0)
                continue;
            AuditEvent? evt;
            try
            {
                evt = JsonSerializer.Deserialize(line, typeof(AuditEvent), ApplicationJsonContext.Default) as AuditEvent;
            }
            catch (JsonException)
            {
                continue; // 半行/损坏行（并发写瞬态）：跳过，不使查询失败（FLY901 显式失败边界）。
            }
            if (evt is null
                || (filter.Category is { } c && evt.Category != c)
                || (module is not null && !string.Equals(evt.Module, module, StringComparison.OrdinalIgnoreCase))
                || evt.At < cutoff)
            {
                continue;
            }
            matched.Add(evt);
        }

        matched.Sort(static (a, b) => b.At.CompareTo(a.At)); // 最新在前（查看页默认视角）。
        return matched.Count <= filter.MaxEntries ? matched : matched.GetRange(0, filter.MaxEntries);
    }
}

/// <summary>
/// 日志引导与脱敏（开发文档 A9 / 编程规范 §13）。
/// 配置 Serilog（控制台 + 结构化）；提供敏感数据脱敏过滤器。
/// </summary>
public static partial class LoggingBootstrapper
{
    /// <summary>
    /// 配置并返回 Serilog 日志器（控制台 + 可选文件落盘）。
    /// </summary>
    /// <param name="logsDir">日志目录（非空则追加文件 sink 写 app.log；P8 修复：GUI 启动下控制台不可见，必须落盘）。</param>
    /// <param name="minimumLevel">最小级别。</param>
    /// <returns>配置好的日志器。</returns>
    public static Serilog.ILogger Configure(string? logsDir = null, Serilog.Events.LogEventLevel minimumLevel = Serilog.Events.LogEventLevel.Information)
    {
        // 决策：AOT 下用 Console 接收器（已引入）；文件审计走 AuditStore 独立通道。
        // P8 修复：desktop 以 GUI 启动无控制台窗口，日志必须同时落盘 {logsDir}/app.log。
        // 零依赖：自定义 ILogEventSink 写文件（不引入 Serilog.Sinks.File，保持依赖面最小）。
        var config = new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}");
        if (!string.IsNullOrWhiteSpace(logsDir))
        {
            try
            {
                System.IO.Directory.CreateDirectory(logsDir);
                config = config.WriteTo.Sink(new AppLogFileSink(System.IO.Path.Combine(logsDir, "app.log")));
            }
            catch (Exception ex)
            {
                // 目录不可写时降级为仅控制台，不阻塞启动。
                System.Console.Error.WriteLine($"[logging] file sink disabled: {ex.Message}");
            }
        }
        return config.CreateLogger();
    }

    /// <summary>
    /// 极简文件日志 sink（app.log 追加 + 按大小轮转；零第三方依赖，AOT 安全）。
    /// 并发经锁串行；写失败静默降级（日志故障不影响主流程）。
    /// <para>
    /// **轮转**：单文件上限 <see cref="DefaultMaxBytes"/>，最多保留 <see cref="DefaultMaxFiles"/> 份
    /// （<c>app.log</c> + <c>app.log.1..N-1</c>）。早先不轮转，长期运行后 app.log 无限增长，
    /// 既吃磁盘也让日志页的读取成本随运行时长线性上升。
    /// </para>
    /// </summary>
    internal sealed class AppLogFileSink : Serilog.Core.ILogEventSink
    {
        /// <summary>单份日志上限（10 MiB）。</summary>
        internal const long DefaultMaxBytes = 10L * 1024 * 1024;

        /// <summary>保留份数（app.log + 4 份历史）。</summary>
        internal const int DefaultMaxFiles = 5;

        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _maxFiles;
        private readonly object _gate = new();

        // 当前文件字节数缓存（-1=未知，首次写入时探测）。避免每行都 stat 一次。
        private long _size = -1;

        public AppLogFileSink(string path) : this(path, DefaultMaxBytes, DefaultMaxFiles)
        {
        }

        internal AppLogFileSink(string path, long maxBytes, int maxFiles)
        {
            _path = path;
            _maxBytes = Math.Max(1, maxBytes);
            _maxFiles = Math.Max(1, maxFiles);
        }

        public void Emit(Serilog.Events.LogEvent logEvent)
        {
            var line = $"[{logEvent.Timestamp:yyyy-MM-dd HH:mm:ss.fff} {logEvent.Level}] {logEvent.RenderMessage()}{System.Environment.NewLine}"
                       + (logEvent.Exception is null ? string.Empty : logEvent.Exception + System.Environment.NewLine);
            Emit(line);
        }

        /// <summary>写一行（含轮转判定）。内部可见以便测试用极小上限验证轮转。</summary>
        internal void Emit(string line)
        {
            var bytes = System.Text.Encoding.UTF8.GetByteCount(line);
            lock (_gate)
            {
                try
                {
                    if (_size < 0)
                        _size = System.IO.File.Exists(_path) ? new System.IO.FileInfo(_path).Length : 0;

                    if (_size > 0 && _size + bytes > _maxBytes)
                    {
                        Rotate();
                        _size = 0;
                    }

                    System.IO.File.AppendAllText(_path, line);
                    _size += bytes;
                }
                catch
                {
                    // 日志写失败不阻塞主流程；下次写入重新探测大小（可能已被外部改动）。
                    _size = -1;
                }
            }
        }

        // 顺移一份：删除最老，app.log.1 → .2 …，app.log → .1。
        private void Rotate()
        {
            if (_maxFiles <= 1)
            {
                System.IO.File.WriteAllText(_path, string.Empty);
                return;
            }

            var oldest = RotatedPath(_maxFiles - 1);
            if (System.IO.File.Exists(oldest))
                System.IO.File.Delete(oldest);

            for (var i = _maxFiles - 2; i >= 1; i--)
            {
                var source = RotatedPath(i);
                if (System.IO.File.Exists(source))
                    System.IO.File.Move(source, RotatedPath(i + 1), overwrite: true);
            }

            if (System.IO.File.Exists(_path))
                System.IO.File.Move(_path, RotatedPath(1), overwrite: true);
        }

        // 历史份后缀用 ".N" 而不是 ".N.log"：让日志页的 "*.log" 匹配不到历史文件。
        private string RotatedPath(int index) => _path + "." + index;
    }

    /// <summary>
    /// 脱敏：移除/遮蔽常见敏感模式（密码、令牌、连接串）。
    /// 用于日志与审计输出前（安全编码 §9）。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <returns>脱敏后文本。</returns>
    public static string Desensitize(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        // 决策：正则替换高危字段值为 ***；[GeneratedRegex] 源生成，AOT 友好。
        return SensitivePattern().Replace(text, "$1***");
    }

    // AOT 友好：源生成正则，避免运行时编译（编程规范 §17.2）。
    [System.Text.RegularExpressions.GeneratedRegex(
        @"(password|token|secret|connectionstring|apikey)\s*[:=]\s*['\""][^'\"" ]*['\""]",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex SensitivePattern();
}
