using System.Globalization;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;

namespace FlyEnv.Cli;

/// <summary>
/// <c>flyenv privilege</c> 分组：Linux 端口特权的查询与一次性授权（rootless 支持的落地入口）。
///
/// <para>为什么必须有这条命令：服务因 EACCES 秒退时，用户手上只有一行
/// <c>bind() to 0.0.0.0:80 failed (13: Permission denied)</c>。要把它变成"下一步做什么"，
/// 需要三个当前身份相关的事实（特权分界线、目标二进制的能力位、是否真实 root），
/// 而这些只有本进程能准确读到——所以由程序算，并直接把可粘贴的命令给出来。</para>
///
/// <para>边界：<b>不做隐式提权</b>。<c>setcap</c> 需要 root，我们只在本进程已是 root 时执行，
/// 否则把 <c>sudo ...</c> 命令交给用户——静默弹 sudo 或偷偷改 <c>net.ipv4.ip_unprivileged_port_start</c>
/// 都属于"程序替你改了系统"，与项目既有的环境零污染约定冲突。</para>
/// </summary>
internal static class PrivilegeCommands
{
    /// <summary>`privilege status [module]`：列出需要特权端口的模块及其当前判定。</summary>
    /// <param name="profiles">档案索引。</param>
    /// <param name="platform">当前平台。</param>
    /// <param name="probe">端口特权探针。</param>
    /// <param name="store">包索引（用于定位已安装二进制）。</param>
    /// <param name="rest">子命令剩余参数（可为空）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码：0=全部可启动；1=有模块缺少授权。</returns>
    public static async Task<int> StatusAsync(
        PlatformProfileIndex profiles, IPlatformInfo platform, IPortPrivilegeProbe probe,
        IPackageStore store, string[] rest, CancellationToken ct)
    {
        var targets = rest.Length > 0
            ? [rest[0]]
            : profiles.LoadedApps.Order(StringComparer.Ordinal).ToArray();

        Console.WriteLine(CliStrings.MsgPrivilegeHeader);
        var blocked = 0;
        var shown = 0;
        foreach (var app in targets)
        {
            var flag = new ModuleFlag(app);
            var section = ResolveSection(profiles, platform, flag);
            if (section is null)
                continue;

            // 未声明特权端口也没声明特权令牌 → 与端口特权无关，不占版面。
            var declaresToken = PrivilegeTokens.Has(section.Privileges, PrivilegeTokens.NetBindPrivileged);
            var hasLowPort = (section.Ports ?? Array.Empty<int>()).Any(p => p > 0 && p < PortPrivilegeDecision.DefaultUnprivilegedPortStart);
            if (!declaresToken && !hasLowPort && rest.Length == 0)
                continue;

            var binPath = await ResolveBinPathAsync(store, flag, section, ct).ConfigureAwait(false);
            var decision = probe.Evaluate(section.Ports, binPath);
            shown++;
            if (!decision.CanStart)
                blocked++;

            Console.WriteLine(string.Format(
                CultureInfo.CurrentCulture,
                CliStrings.MsgPrivilegeRow,
                flag.Name,
                section.Ports is { Count: > 0 } p ? string.Join(",", p) : "-",
                StateText(decision),
                decision.Detail));
            if (decision.SuggestedCommand is { Length: > 0 } cmd)
                Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeSuggest, cmd));
        }

        if (shown == 0)
            Console.WriteLine(CliStrings.MsgPrivilegeNone);
        if (blocked > 0)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeBlocked, blocked));
        return blocked > 0 ? 1 : 0;
    }

    /// <summary>`privilege grant &lt;module&gt;`：给模块当前已安装的二进制授予 cap_net_bind_service。</summary>
    /// <param name="profiles">档案索引。</param>
    /// <param name="platform">当前平台。</param>
    /// <param name="probe">端口特权探针。</param>
    /// <param name="store">包索引。</param>
    /// <param name="rest">子命令剩余参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码（0=成功）。</returns>
    public static Task<int> GrantAsync(
        PlatformProfileIndex profiles, IPlatformInfo platform, IPortPrivilegeProbe probe,
        IPackageStore store, string[] rest, CancellationToken ct)
        => ApplyAsync(profiles, platform, probe, store, rest, grant: true, ct);

    /// <summary>`privilege revoke &lt;module&gt;`：撤销模块当前已安装二进制的文件能力。</summary>
    /// <param name="profiles">档案索引。</param>
    /// <param name="platform">当前平台。</param>
    /// <param name="probe">端口特权探针。</param>
    /// <param name="store">包索引。</param>
    /// <param name="rest">子命令剩余参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码（0=成功）。</returns>
    public static Task<int> RevokeAsync(
        PlatformProfileIndex profiles, IPlatformInfo platform, IPortPrivilegeProbe probe,
        IPackageStore store, string[] rest, CancellationToken ct)
        => ApplyAsync(profiles, platform, probe, store, rest, grant: false, ct);

    private static async Task<int> ApplyAsync(
        PlatformProfileIndex profiles, IPlatformInfo platform, IPortPrivilegeProbe probe,
        IPackageStore store, string[] rest, bool grant, CancellationToken ct)
    {
        var usage = grant ? CliStrings.MsgPrivilegeGrantUsage : CliStrings.MsgPrivilegeRevokeUsage;
        if (rest.Length < 1)
        {
            Console.Error.WriteLine(usage);
            return 1;
        }

        var flag = new ModuleFlag(rest[0]);
        var section = ResolveSection(profiles, platform, flag);
        if (section is null)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeNoSection, flag.Name));
            return 1;
        }

        var binPath = await ResolveBinPathAsync(store, flag, section, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(binPath))
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeNoInstall, flag.Name));
            return 1;
        }

        var result = grant
            ? await probe.GrantAsync(binPath, ct).ConfigureAwait(false)
            : await probe.RevokeAsync(binPath, ct).ConfigureAwait(false);

        if (result.Succeeded)
        {
            Console.WriteLine(result.Detail);
            // 授权后立刻复判：避免"命令返回 0 但其实没生效"（nosuid 挂载点、
            // 文件系统不支持 xattr 时 setcap 也可能成功写入而内核不采信）。
            var after = probe.Evaluate(section.Ports, binPath);
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeAfter, StateText(after), after.Detail));
            return 0;
        }

        Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeFailed, result.Detail));
        if (result.SuggestedCommand is { Length: > 0 } cmd)
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPrivilegeSuggest, cmd));
        return 1;
    }

    // 解析当前平台节；档案缺失或该平台无节 → null（调用方按"与端口特权无关"处理）。
    private static PlatformSection? ResolveSection(PlatformProfileIndex profiles, IPlatformInfo platform, ModuleFlag flag)
    {
        var profile = profiles.TryResolve(flag);
        if (profile is null)
            return null;
        return new PlatformProfileResolver().Resolve(profile, platform, out _);
    }

    // 取该模块**已安装**版本的可执行文件路径；未安装返回 null。
    // 用已安装版本而不是"随便猜一个路径"：setcap 作用于具体文件，猜错等于什么都没做。
    private static async Task<string?> ResolveBinPathAsync(
        IPackageStore store, ModuleFlag flag, PlatformSection section, CancellationToken ct)
    {
        var entries = await store.ListAsync(flag, ct).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            if (entry.State != PackageState.Installed)
                continue;
            var rendered = string.IsNullOrWhiteSpace(section.StartCommand)
                ? ServiceBinPath.RenderExisting(entry.ExtractDir, section.BinLayout)
                : ServiceBinPath.RenderSingle(entry.ExtractDir, section.StartCommand);
            if (!string.IsNullOrWhiteSpace(rendered) && File.Exists(rendered))
                return rendered;
        }
        return null;
    }

    private static string StateText(PortPrivilegeDecision decision) => decision.State switch
    {
        PortPrivilegeState.NotRequired => CliStrings.MsgPrivilegeStateNotRequired,
        PortPrivilegeState.AlreadyPermitted => CliStrings.MsgPrivilegeStatePermitted,
        PortPrivilegeState.NeedsGrant => CliStrings.MsgPrivilegeStateNeedsGrant,
        _ => CliStrings.MsgPrivilegeStateUnsupported,
    };
}
