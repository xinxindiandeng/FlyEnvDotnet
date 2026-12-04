using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Packages;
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

    /// <summary>`pkg remove &lt;module&gt; &lt;version&gt;`：移除已登记包。</summary>
    private static async Task<int> PkgRemoveAsync(PackageComposition composition, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 2) { Console.Error.WriteLine(CliStrings.MsgRemoveUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var id = PackageManager.BuildIdentity(flag, rest[1], composition.Platform);

        await composition.Manager.RemoveAsync(id, ct).ConfigureAwait(false);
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
    /// 实时刷新下载百分比；完成/出错时换行，避免进度光标残留。
    /// </summary>
    private sealed class ConsoleProgress : IProgress<DownloadProgress>
    {
        /// <inheritdoc />
        public void Report(DownloadProgress value)
        {
            if (!string.IsNullOrEmpty(value.Error))
            {
                Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgProgressError, value.Error));
            }
            else if (value.Completed)
            {
                Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgProgressDone, value.ReceivedBytes, value.TotalBytes));
            }
            else
            {
                Console.Write(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgProgressPercent, value.Percent));
            }
        }
    }
}
