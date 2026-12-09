using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Cli;

/// <summary>
/// CLI `pkg` 子命令实现：list / fetch / install / remove / source / reconcile。
/// 分组分派与入口见 <c>Program.cs</c>。
/// </summary>
public static partial class Program
{
    /// <summary>`pkg list`：列出已登记（下载/安装）的包。</summary>
    private static async Task<int> PkgListAsync(PackageComposition composition, CancellationToken ct)
    {
        var entries = await composition.Manager.ListAsync(null, ct).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            Console.WriteLine(CliStrings.MsgNoPackages);
            return 0;
        }

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgListHeader, entries.Count));
        foreach (var e in entries)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgListFormat, e.Identity.IdentityKey, e.State, e.Url));
        return 0;
    }

    /// <summary>`pkg fetch &lt;module&gt;`：查询某模块的在线版本。</summary>
    private static async Task<int> PkgFetchAsync(PackageComposition composition, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgFetchUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var versions = await composition.Manager.FetchVersionsAsync(flag, composition.Platform, ct).ConfigureAwait(false);

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgFetchHeader, flag, versions.Count));
        foreach (var v in versions)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgFetchFormat, v.Version, v.SourceId, v.Url));
        return 0;
    }

    /// <summary>`pkg install &lt;module&gt; &lt;version&gt;`：下载校验解压并登记。</summary>
    private static async Task<int> PkgInstallAsync(PackageComposition composition, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 2) { Console.Error.WriteLine(CliStrings.MsgInstallUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var version = rest[1];

        var versions = await composition.Manager.FetchVersionsAsync(flag, composition.Platform, ct).ConfigureAwait(false);
        var target = versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgVersionNotFound, flag, version));
            return 1;
        }

        var progress = new ConsoleProgress();
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgInstalling, flag, version));
        var result = await composition.Manager.InstallAsync(target, flag, composition.Platform, progress, ct).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgInstallFailed, result.Error));
            return 1;
        }

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgInstallDone, result.ExtractDir));
        return 0;
    }

    /// <summary>`pkg remove &lt;module&gt; &lt;version&gt;`：卸载已安装版本（删解压目录 + 清索引 + 广播 uninstalled）。</summary>
    /// <remarks>
    /// 为什么不再只调 <c>RemoveAsync</c>：那条路只删索引条目，解压目录原样留在磁盘上
    /// （旧文案自己都写着"磁盘文件需手动清理"）。后果不只是不回收空间——
    /// <c>ModuleInstallProbe</c> 仍把该版本判为"已安装"，配置/日志页签照旧出现，
    /// 用户删了又"回来"了。GUI 侧早已改成 <c>UninstallAsync</c>，CLI 这里补齐同一条语义。
    /// </remarks>
    private static async Task<int> PkgRemoveAsync(
        PackageComposition composition, ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 2) { Console.Error.WriteLine(CliStrings.MsgRemoveUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var version = rest[1];
        var id = PackageManager.BuildIdentity(flag, version, composition.Platform);

        // 运行中的版本不许删。不能指望文件系统兜底：Windows 上删 exe 会被文件锁挡下
        // （报 deleteFailed，看着像"文件被占用"这种玄学原因）；Linux 上 unlink 反而会成功，
        // 留下"文件已删、进程还在跑"的假状态。所以显式判运行态，并给出可执行的下一步。
        var runtime = lifecycle.GetRuntimeState(flag);
        if (runtime is not null
            && string.Equals(runtime.Version, version, StringComparison.OrdinalIgnoreCase)
            && runtime.State is not (ServiceRunState.Stopped or ServiceRunState.Crashed))
        {
            Console.Error.WriteLine(string.Format(
                CultureInfo.CurrentCulture, CliStrings.MsgRemoveRunning, flag, version));
            return 1;
        }

        var result = await composition.Manager.UninstallAsync(id, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(
                CultureInfo.CurrentCulture, CliStrings.MsgRemoveFailed, result.Error!.Code, result.Error.Message));
            return 1;
        }

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgRemoved, id.IdentityKey));
        return 0;
    }

    /// <summary>`pkg source`：列出已注册源。</summary>
    private static Task<int> PkgSourceAsync(PackageComposition composition, CancellationToken ct)
    {
        var sources = composition.ListSources();
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgRegisteredSources, sources.Count));
        foreach (var s in sources)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSourceFormat, s.SourceId, s.Kind));
        return Task.FromResult(0);
    }

    /// <summary>`pkg reconcile`：对账 modules 目录与 PackageIndex（A11）。</summary>
    private static async Task<int> PkgReconcileAsync(PackageComposition composition, CancellationToken ct)
    {
        var result = await composition.Reconciler.ReconcileAsync(ct).ConfigureAwait(false);
        if (result.Added == 0 && result.Removed == 0)
            Console.WriteLine(CliStrings.MsgReconcileNoop);
        else
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgReconcileDone, result.Added, result.Removed));
        return 0;
    }

    /// <summary>
    /// 控制台进度报告器（实现 IProgress&lt;DownloadProgress&gt;）。
    /// 交互终端刷百分比；输出被重定向时按体积分档，一行一条。
    /// </summary>
    /// <remarks>
    /// 为什么要区分两种模式：重定向（CI、`&gt; log`、被测试进程捕获）时用 <c>\r</c> 刷进度，
    /// 会在日志里留下一长串同一条"0%"。而 <see cref="DownloadProgress.Percent"/> 在
    /// <c>TotalBytes &lt;= 0</c>（服务端没给 Content-Length）时**恒为 0**——
    /// 实测 e2e 的一次失败，注解里 3000 字符预算被几百个 "0%" 吃光，
    /// 真正的错误正文一个字都没留下，等于"红了但查不出原因"。
    /// </remarks>
    private sealed class ConsoleProgress : IProgress<DownloadProgress>
    {
        // 分档粒度：25 MB 一行。太小会刷屏，太大就只剩"开始"和"结束"两个点。
        private const long StepBytes = 25L * 1024 * 1024;

        private readonly bool _interactive = !Console.IsOutputRedirected;
        private long _nextStep = StepBytes;

        /// <inheritdoc />
        public void Report(DownloadProgress value)
        {
            if (!string.IsNullOrEmpty(value.Error))
            {
                Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgProgressError, value.Error));
                return;
            }

            if (value.Completed)
            {
                Console.WriteLine(string.Format(
                    CultureInfo.CurrentCulture, CliStrings.MsgProgressDone, value.ReceivedBytes, value.TotalBytes));
                return;
            }

            if (_interactive)
            {
                Console.Write(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgProgressPercent, value.Percent));
                return;
            }

            if (value.ReceivedBytes < _nextStep)
                return;

            // 一次跳过多档时只打一行：日志要的是"到哪儿了"，不是"跳过了哪几档"。
            while (value.ReceivedBytes >= _nextStep)
                _nextStep += StepBytes;

            Console.WriteLine(string.Format(
                CultureInfo.CurrentCulture, CliStrings.MsgProgressStep, value.ReceivedBytes / (1024 * 1024)));
        }
    }
}
