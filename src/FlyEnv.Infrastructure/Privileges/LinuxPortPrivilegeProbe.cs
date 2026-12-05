using System.ComponentModel;
using System.Runtime.InteropServices;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Privileges;

/// <summary>
/// Linux 端口特权探针（rootless 支持的核心）。
///
/// <para><b>背景</b>：Linux 上绑定 &lt; <c>net.ipv4.ip_unprivileged_port_start</c>（默认 1024）的端口
/// 需要 <c>CAP_NET_BIND_SERVICE</c>。Apache / Caddy / FrankenPHP / Nginx 声明了 80/443，
/// AdGuardHome 声明了 53，PureFtpd 声明了 21 —— 以普通用户启动时这些服务必然
/// <c>bind() = EACCES</c>，表现是"进程秒退、日志里只有一行 bind() failed"，
/// 极难与"配置写错"区分。本类把这件事提前到启动前判定，并给出可执行的修复命令。</para>
///
/// <para><b>参照 Podman rootless，只有三条合法路径</b>（其余都是这三条的变体）：</para>
/// <list type="number">
/// <item><b>放宽 sysctl</b>：<c>net.ipv4.ip_unprivileged_port_start=0</c>。一次改全机生效，
///   所有用户都能绑低端口。**本实现刻意不自动做**：它污染系统全局状态、扩大整机攻击面，
///   与项目"环境零污染"的既有契约直接冲突（见 EnvironmentZeroPollution 契约测试）。
///   我们只在判定结果里把它列为可选的人工替代方案。</item>
/// <item><b>文件能力</b>：<c>setcap cap_net_bind_service=+ep &lt;binary&gt;</c>。授权范围精确到
///   单个可执行文件、可随时 <c>setcap -r</c> 撤销，是三条里副作用最小的——所以
///   <see cref="PortPrivilegeRules.SuggestSetCapCommand"/> 推荐它。</item>
/// <item><b>以 root 运行</b>：真实 root 天然满足；但用户命名空间里的伪 root 不一定
///   （见 <see cref="PortPrivilegeRules.IsRealRoot"/> 的注释）。</item>
/// </list>
///
/// <para><b>为什么每次都重新判定，而不是"装的时候授权一次就记下"</b>：内核在**文件被写入时
/// 清除** <c>security.capability</c>。模块升级会覆盖可执行文件 → 能力静默消失。
/// 若我们缓存了"已授权"，升级后第一次启动就会失败且毫无线索。因此判定必须发生在每次启动前，
/// 且只依赖文件当前的真实状态（xattr），不依赖任何我们自己的记录。</para>
/// </remarks>
public sealed partial class LinuxPortPrivilegeProbe : IPortPrivilegeProbe
{
    /// <summary>文件能力所在的安全扩展属性名。</summary>
    private const string CapabilityXattr = "security.capability";

    /// <summary>特权端口分界线的 procfs 路径。</summary>
    private const string UnprivilegedPortStartPath = "/proc/sys/net/ipv4/ip_unprivileged_port_start";

    /// <summary>当前进程的 uid 映射（用于区分真实 root 与用户命名空间伪 root）。</summary>
    private const string UidMapPath = "/proc/self/uid_map";

    /// <summary>libcap 提供的 setcap 工具（Debian/Ubuntu 在 libcap2-bin 包里）。</summary>
    private const string SetCapBinary = "setcap";

    /// <summary>setcap 的软超时（秒）：它只是写一个 xattr，正常 &lt;100ms。</summary>
    private const int SetCapTimeoutSeconds = 20;

    /// <summary>能力 blob 的合理上限：revision 3 也只有 24 字节，留足余量仍能挡住异常数据。</summary>
    private const int MaxCapabilityBlobBytes = 64;

    private readonly ICommandExecutor _executor;

    /// <summary>构造探针。</summary>
    /// <param name="executor">命令执行器（仅授权/撤销时用；判定本身不执行任何命令）。</param>
    public LinuxPortPrivilegeProbe(ICommandExecutor executor) => _executor = executor;

    // ---- P/Invoke（FLY-RED-3 要求 LibraryImport）----

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEuid();

    // ssize_t getxattr(const char *path, const char *name, void *value, size_t size);
    // 用 nint 而不是 Span/byte[]：LibraryImport 对数组需要 MarshalUsing 计数，而这里的
    // "先问长度、再按长度取" 两段式调用本来就要两次，直接传裸指针最直白。
    [LibraryImport("libc", EntryPoint = "getxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetXAttr(string path, string name, nint value, nuint size);

    /// <inheritdoc />
    public PortPrivilegeDecision Evaluate(IReadOnlyList<int>? declaredPorts, string? binaryPath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return PortPrivilegeRules.Decide(
                isLinux: false, isRealRoot: false,
                unprivilegedPortStart: PortPrivilegeDecision.DefaultUnprivilegedPortStart,
                hasBindCapability: false, declaredPorts, binaryPath);
        }

        return PortPrivilegeRules.Decide(
            isLinux: true,
            isRealRoot: ReadIsRealRoot(),
            unprivilegedPortStart: ReadUnprivilegedPortStart(),
            hasBindCapability: ReadHasBindCapability(binaryPath),
            declaredPorts,
            binaryPath);
    }

    /// <inheritdoc />
    public async Task<PrivilegeActionResult> GrantAsync(string binaryPath, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeNotLinux);

        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath))
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeBinaryMissing(binaryPath ?? string.Empty));

        return await RunSetCapAsync(
            ["cap_net_bind_service=+ep", binaryPath],
            successDetail: InfrastructureStrings.PrivilegeGranted(binaryPath),
            failureHint: PortPrivilegeRules.SuggestSetCapCommand(binaryPath),
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PrivilegeActionResult> RevokeAsync(string binaryPath, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeNotLinux);

        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath))
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeBinaryMissing(binaryPath ?? string.Empty));

        return await RunSetCapAsync(
            ["-r", binaryPath],
            successDetail: InfrastructureStrings.PrivilegeRevoked(binaryPath),
            failureHint: PortPrivilegeRules.SuggestRemoveCapCommand(binaryPath),
            ct).ConfigureAwait(false);
    }

    // 统一执行 setcap：非 0 退出码时把 stderr 原样带上（"Operation not permitted" 与
    // "setcap: not found" 的处理方式完全不同，不能合并成一句"授权失败"）。
    private async Task<PrivilegeActionResult> RunSetCapAsync(
        IReadOnlyList<string> arguments, string successDetail, string failureHint, CancellationToken ct)
    {
        CommandResult result;
        try
        {
            result = await _executor.RunAsync(new CommandRequest
            {
                FileName = SetCapBinary,
                Arguments = arguments,
                TimeoutSeconds = SetCapTimeoutSeconds,
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Win32Exception ex)
        {
            // setcap 未安装（Process.Start 找不到可执行文件）：这不是权限问题，
            // 给出的是"先装 libcap2-bin"，否则用户会照着 setcap 命令反复试。
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeSetCapMissing(ex.Message), failureHint);
        }
        catch (InvalidOperationException ex)
        {
            return PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeSetCapMissing(ex.Message), failureHint);
        }

        if (result.ExitCode == 0)
            return PrivilegeActionResult.Ok(successDetail);

        var reason = string.Concat(result.StandardError, result.StandardOutput).Trim();
        if (reason.Length == 0)
            reason = InfrastructureStrings.PrivilegeSetCapExitCode(result.ExitCode);
        return PrivilegeActionResult.Fail(reason, failureHint);
    }

    // 读特权分界线；procfs 读失败（容器里被 mask、非 Linux 内核布局）时退回内核默认 1024。
    private static int ReadUnprivilegedPortStart()
    {
        try
        {
            return PortPrivilegeRules.ParseUnprivilegedPortStart(File.ReadAllText(UnprivilegedPortStartPath));
        }
        catch (IOException)
        {
            return PortPrivilegeDecision.DefaultUnprivilegedPortStart;
        }
        catch (UnauthorizedAccessException)
        {
            return PortPrivilegeDecision.DefaultUnprivilegedPortStart;
        }
    }

    // 真实 root = euid 为 0 且 uid_map 是恒等全量映射。
    private static bool ReadIsRealRoot()
    {
        if (GetEuid() != 0)
            return false;

        try
        {
            return PortPrivilegeRules.IsRealRoot(File.ReadAllText(UidMapPath));
        }
        catch (IOException)
        {
            // 极老内核没有 uid_map（用户命名空间尚未引入）→ euid==0 就是真实 root。
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    // 读文件能力位；无该 xattr（普通文件）→ getxattr 返回 -1，按"没有能力"处理。
    private static bool ReadHasBindCapability(string? binaryPath)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath))
            return false;

        var blob = ReadCapabilityBlob(binaryPath);
        return blob is not null && PortPrivilegeRules.BlobGrantsNetBindService(blob);
    }

    private static byte[]? ReadCapabilityBlob(string path)
    {
        // 第一段：size=0、value=NULL → 返回所需字节数（不分配、不拷贝）。
        var needed = GetXAttr(path, CapabilityXattr, 0, 0);
        if (needed <= 0 || needed > MaxCapabilityBlobBytes)
            return null;

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            var read = GetXAttr(path, CapabilityXattr, buffer, (nuint)needed);
            if (read <= 0)
                return null;
            var bytes = new byte[(int)read];
            Marshal.Copy(buffer, bytes, 0, (int)read);
            return bytes;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
