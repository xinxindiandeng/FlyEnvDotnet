using System.IO;
using System.Text.Json;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Core.Json;
using FlyEnv.Core.Notifications;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Security;
using Serilog;

namespace FlyEnv.Application.Notifications;

/// <summary>
/// 本地通知实现：**事件广播 + JSONL 落盘**双路。
///
/// 为什么两路都要：
/// ① 事件——UI 订阅后弹提示，用户当场就知道「装好了」；
/// ② 落盘——通知是「跨会话的事实」，重启之后要还能回答「上次那个版本装成功了吗」；
///    CLI / 无人值守场景根本没有 UI，落盘是唯一可验收的痕迹。
///
/// 为什么吞异常：通知是旁路。装包成功但通知写盘失败（磁盘满/权限）时，
/// 正确行为是「装好了，只是没提示」，而不是把已经成功的安装回滚成失败。
/// 所以这里所有异常都记日志后吞掉，绝不上抛给主流程。
/// </summary>
public sealed class UserNotifier : IUserNotifier
{
    /// <summary>通知落盘文件名（位于 paths.LogsDir 下）。</summary>
    public const string FileName = "notifications.jsonl";

    // 落盘串行化：AppendAllTextAsync 在多任务并发时并非原子，
    // 交叉写入会把两条 JSON 粘成一行、整行报废（JSONL 对换行极度敏感）。
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _logPath;
    private readonly IEventBus _events;
    private readonly ILogger _logger;

    /// <summary>构造通知通道。</summary>
    /// <param name="paths">路径配置（取 LogsDir 作为落盘位置）。</param>
    /// <param name="events">事件总线（广播 UserNotified）。</param>
    /// <param name="logger">日志。</param>
    public UserNotifier(IPathConfiguration paths, IEventBus events, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _logPath = Path.Combine(paths.LogsDir, FileName);
        _events = events;
        _logger = logger;
    }

    /// <summary>通知落盘文件的绝对路径（测试与诊断用，与写入同一规则）。</summary>
    /// <param name="paths">路径配置。</param>
    /// <returns>JSONL 文件路径。</returns>
    public static string LogPath(IPathConfiguration paths)
        => Path.Combine(paths.LogsDir, FileName);

    /// <inheritdoc />
    public async Task NotifyAsync(UserNotification notification, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // ① 事件：UI 提示。失败不影响落盘（两条通道互不拖累）。
        try
        {
            await _events.PublishAsync(new UserNotified
            {
                Level = notification.Level,
                Title = notification.Title,
                Message = notification.Message,
                Flag = notification.Flag,
                Key = notification.Key,
                At = notification.At,
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning(ex, "通知事件广播失败 key={Key}（不影响主流程）", notification.Key);
        }

        // ② 落盘：跨重启可查。一行一条 JSON，便于 tail/grep。
        try
        {
            var line = JsonSerializer.Serialize(notification, FlyEnvJsonContext.Default.UserNotification);
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // 0600：通知里会带安装失败的完整 URL 与本地绝对路径，不该同机可读
                //（SecureFile 的注释里说明了为什么不能"先写再 chmod"）。
                await SecureFile.AppendLineAsync(_logPath, line, ct).ConfigureAwait(false);
            }
            finally { _writeLock.Release(); }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning(ex, "通知落盘失败 path={Path}（不影响主流程）", _logPath);
        }
    }

    /// <summary>读取已落盘的全部通知（诊断/测试用；坏行跳过，不因一行损坏丢掉全部）。</summary>
    /// <param name="paths">路径配置。</param>
    /// <returns>通知列表（按写入顺序）。</returns>
    public static IReadOnlyList<UserNotification> ReadAll(IPathConfiguration paths)
    {
        var path = LogPath(paths);
        if (!File.Exists(path))
            return Array.Empty<UserNotification>();

        var list = new List<UserNotification>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                var item = JsonSerializer.Deserialize(line, FlyEnvJsonContext.Default.UserNotification);
                if (item is not null)
                    list.Add(item);
            }
            catch (JsonException)
            {
                // 坏行（手工编辑/断电截断）跳过：宁可少一条通知，也不让诊断功能整体失败。
                continue;
            }
        }
        return list;
    }
}
