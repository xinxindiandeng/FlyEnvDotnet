using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// DNS 缓存刷新（hosts 变更后调用）。
/// </summary>
/// <remarks>
/// 为什么需要（2026-12-08 对照上游 <c>fork/module/Host/index.ts</c> 的 <c>launchWindowsDnsRefresh</c>）：
/// hosts 文件是每次解析时读取的，但 Windows DNS Client 服务会把**此前的失败查询**做负缓存。
/// 于是「刚把 demo.test 写进 hosts，浏览器仍报无法访问」完全可以发生，用户只能等缓存过期或重启浏览器。
/// 上游因此在 hosts 变更后主动刷新一次缓存。
/// <para>
/// 契约：**best-effort**，任何失败（找不到命令、被安全策略拦、超时）都不得向上抛——
/// hosts 已经写成功，刷新失败只是"可能要多等一会儿"，不该让建站整体报错。
/// </para>
/// </remarks>
public interface IDnsCacheFlusher
{
    /// <summary>刷新本机 DNS 缓存（失败静默）。</summary>
    /// <param name="ct">取消令牌。</param>
    Task FlushAsync(CancellationToken ct);
}

/// <summary>不做任何事（非 Windows 平台 / 测试用）。</summary>
public sealed class NoopDnsCacheFlusher : IDnsCacheFlusher
{
    /// <summary>共享实例（无状态）。</summary>
    public static readonly NoopDnsCacheFlusher Instance = new();

    /// <inheritdoc />
    public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Windows 实现：<c>ipconfig /flushdns</c>（不需要管理员权限）。
/// </summary>
public sealed class WindowsDnsCacheFlusher : IDnsCacheFlusher
{
    // 超时上限：ipconfig 正常几十毫秒。给 5 秒是为了防某些机器上 DNS 服务卡住把建站拖死。
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task FlushAsync(CancellationToken ct)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        Process? process = null;
        try
        {
            process = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                // 必须重定向并读空：不接管输出时子进程可能因管道缓冲区写满而卡住。
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
                return;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            var drain = Task.WhenAll(
                process.StandardOutput.ReadToEndAsync(CancellationToken.None),
                process.StandardError.ReadToEndAsync(CancellationToken.None));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await drain.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                                       or InvalidOperationException
                                       or OperationCanceledException
                                       or IOException)
        {
            // best-effort：见接口注释。刷不到只影响"多久能解析到新域名"，不影响 hosts 本身。
        }
        finally
        {
            process?.Dispose();
        }
    }
}
