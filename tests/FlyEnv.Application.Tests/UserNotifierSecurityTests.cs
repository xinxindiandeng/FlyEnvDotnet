using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Notifications;
using FlyEnv.Core.Notifications;
using FlyEnv.Infrastructure.Platform;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 本地通知落盘的安全约束：文件权限 <c>0600</c> + 内容格式不被权限改造破坏。
///
/// <para>为什么通知也要管权限：通知正文会带安装失败的完整 URL 与本地绝对路径
/// （"下载 xxx 失败：https://...&amp;token=..." 这类），默认 umask 建出来的 0644
/// 等于同机所有用户都能读到用户装了哪些软件、从哪些地址拉包。</para>
///
/// <para>为什么同时断言格式：改权限顺手把写入方式从 AppendAllText 换成 FileStream 之后，
/// 很容易忘掉换行或编码（UTF-8 BOM 会让第一行 JSON 解析失败）。所以这里两条一起测。</para>
/// </summary>
public class UserNotifierSecurityTests
{
    private static (UserNotifier Notifier, string Root) Build()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-notify-" + Guid.NewGuid().ToString("N"));
        var logger = LoggingBootstrapper.Configure();
        var events = new EventBus(logger, new BackgroundTaskRegistry());
        var paths = new PathConfiguration(root);
        return (new UserNotifier(paths, events, logger), root);
    }

    [Fact(DisplayName = "通知落盘：Unix 下 notifications.jsonl 为 0600")]
    public async Task NotifyAsync_WritesFileWith0600()
    {
        var (notifier, root) = Build();
        try
        {
            await notifier.NotifyAsync(new UserNotification
            {
                Level = NotificationLevel.Error,
                Title = "安装失败",
                Message = "下载 https://example.invalid/x.zip 失败",
                Key = "pkg.failed:nginx:1.0.0",
            }, CancellationToken.None);

            var path = Path.Combine(root, "logs", UserNotifier.FileName);
            File.Exists(path).Should().BeTrue();

            if (OperatingSystem.IsWindows())
                return; // Windows 上 SecureFile 为空操作（%LOCALAPPDATA% 已按用户隔离）

            File.GetUnixFileMode(path).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { TryDelete(root); }
    }

    [Fact(DisplayName = "通知落盘：多条写入仍是一行一条可解析 JSON（权限改造不破坏格式）")]
    public async Task NotifyAsync_MultipleLinesRemainParsable()
    {
        var (notifier, root) = Build();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                await notifier.NotifyAsync(new UserNotification
                {
                    Level = NotificationLevel.Info,
                    Title = "t" + i,
                    Message = "m" + i,
                    Key = "k" + i,
                }, CancellationToken.None);
            }

            var path = Path.Combine(root, "logs", UserNotifier.FileName);
            var lines = File.ReadAllLines(path);
            lines.Should().HaveCount(3);
            lines.Should().OnlyContain(l => l.StartsWith('{') && l.EndsWith('}'));

            var paths = new PathConfiguration(root);
            UserNotifier.ReadAll(paths).Should().HaveCount(3);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
    }
}
