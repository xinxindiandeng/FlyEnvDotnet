using System.Buffers.Binary;
using System.Globalization;

namespace FlyEnv.Infrastructure.Privileges;

/// <summary>
/// 端口特权的**纯函数**判定规则（无 IO、无 P/Invoke，因此可在任意平台单测）。
/// </summary>
/// <remarks>
/// 拆出来的理由：真正的判定依赖三样外部事实（<c>ip_unprivileged_port_start</c>、文件能力位、
/// 真实 euid），而这三样在开发机（Windows）、CI（Linux 容器）、用户机（Linux 桌面）各不相同。
/// 把"取值"和"判断"分开后，判断逻辑的全部 8 条分支都能在 Windows 上被确定性覆盖，
/// 不必为了测一条分支去真实 <c>setcap</c> 或切换 root——那在测试里既慢又不可重复。
/// </remarks>
public static class PortPrivilegeRules
{
    /// <summary><c>CAP_NET_BIND_SERVICE</c> 在 capability 位图中的编号（linux/capability.h）。</summary>
    public const int CapNetBindService = 10;

    /// <summary><c>vfs_cap_data.magic_etc</c> 的"有效位"标志（VFS_CAP_FLAGS_EFFECTIVE）。</summary>
    private const uint VfsCapFlagEffective = 0x000001;

    /// <summary><c>vfs_cap_data.magic_etc</c> 的版本掩码（VFS_CAP_REVISION_MASK）。</summary>
    private const uint VfsCapRevisionMask = 0xFF000000;

    /// <summary>VFS_CAP_REVISION_1（12 字节布局）。</summary>
    private const uint VfsCapRevision1 = 0x01000000;

    /// <summary>VFS_CAP_REVISION_2（20 字节布局）。</summary>
    private const uint VfsCapRevision2 = 0x02000000;

    /// <summary>VFS_CAP_REVISION_3（24 字节布局，带 rootid）。</summary>
    private const uint VfsCapRevision3 = 0x03000000;

    /// <summary>uid_map 里"未启用用户命名空间"时的映射区间长度（2^32-1）。</summary>
    private const uint FullIdRange = 4294967295;

    /// <summary>判定单个端口是否落在特权区间。</summary>
    /// <param name="port">端口号。</param>
    /// <param name="unprivilegedPortStart">特权分界线（&lt; 该值的端口需要特权）。</param>
    /// <returns>true=需要特权。</returns>
    public static bool IsPrivilegedPort(int port, int unprivilegedPortStart)
        => port > 0 && port < unprivilegedPortStart;

    /// <summary>
    /// 解析 <c>/proc/sys/net/ipv4/ip_unprivileged_port_start</c> 的内容。
    /// </summary>
    /// <param name="content">文件内容（如 <c>"1024\n"</c>；可为 null）。</param>
    /// <returns>分界线；内容缺失/非法时返回内核默认值 1024。</returns>
    public static int ParseUnprivilegedPortStart(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return PortPrivilegeDecision.DefaultUnprivilegedPortStart;

        var text = content.Trim();
        // 该文件只可能是一个十进制整数；解析失败说明读到了非常规内容（procfs 被挂成别的、
        // 或内核版本差异），此时退回内核默认值比"当成 0（全部端口免特权）"安全得多。
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return PortPrivilegeDecision.DefaultUnprivilegedPortStart;
        if (value < 0 || value > 65535)
            return PortPrivilegeDecision.DefaultUnprivilegedPortStart;
        return value;
    }

    /// <summary>
    /// 解析 <c>security.capability</c> 扩展属性的原始字节，判定是否带"有效"的
    /// <c>CAP_NET_BIND_SERVICE</c>。
    /// </summary>
    /// <param name="blob">xattr 原始字节（<c>struct vfs_cap_data</c>）。</param>
    /// <returns>true=带有效位。</returns>
    /// <remarks>
    /// 布局（三个版本同构，只差长度）：
    /// <code>
    /// struct vfs_cap_data {
    ///   __le32 magic_etc;                 // 高字节=revision，最低位=EFFECTIVE
    ///   struct { __le32 permitted; __le32 inheritable; } data[2];
    /// };
    /// </code>
    /// <c>CAP_NET_BIND_SERVICE</c>=10 落在 <c>data[0].permitted</c>（低 32 位）内，
    /// 所以偏移 4 处的 LE u32 就是我们要的那一位——三个 revision 都能用同一段代码读。
    /// </remarks>
    public static bool BlobGrantsNetBindService(ReadOnlySpan<byte> blob)
    {
        // 最短合法布局是 revision 1 的 12 字节；短于此必然是残缺数据。
        if (blob.Length < 12)
            return false;

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(blob);
        var revision = magic & VfsCapRevisionMask;
        if (revision != VfsCapRevision1 && revision != VfsCapRevision2 && revision != VfsCapRevision3)
            return false;

        // 只写 permitted 而没置 EFFECTIVE 的文件，execve 时**不会**真的获得能力
        // （内核只把 effective 位抄进进程的 permitted+effective 集）。这一位漏判的后果是：
        // 我们报告"已授权"，服务照样 EACCES——正是这套判定要消灭的那类假阳性。
        if ((magic & VfsCapFlagEffective) == 0)
            return false;

        var permittedLow = BinaryPrimitives.ReadUInt32LittleEndian(blob[4..]);
        return (permittedLow & (1u << CapNetBindService)) != 0;
    }

    /// <summary>
    /// 判定 <c>/proc/self/uid_map</c> 是否表示"真实 root"。
    /// </summary>
    /// <param name="uidMapContent">uid_map 内容（可为 null）。</param>
    /// <returns>true=单行恒等全量映射（真实 root）；false=用户命名空间内的伪 root。</returns>
    /// <remarks>
    /// 为什么要看 uid_map：在 rootless 容器 / <c>unshare -Ur</c> 里 <c>geteuid()==0</c> 成立，
    /// 但那份 CAP_NET_BIND_SERVICE 只对**本用户命名空间拥有的**网络命名空间有效。
    /// 若进程仍在宿主网络命名空间里，绑 80 端口照样 EACCES。
    /// 真实 root 的 uid_map 恒为单行 <c>0 0 4294967295</c>；用户命名空间则必然出现别的映射
    /// （或多行）。据此区分，避免"我是 root 所以一定行"这种会误导用户的结论。
    /// </remarks>
    public static bool IsRealRoot(string? uidMapContent)
    {
        if (string.IsNullOrWhiteSpace(uidMapContent))
            return false;

        var lines = uidMapContent.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length != 1)
            return false;

        var parts = lines[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
            return false;

        if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var inside))
            return false;
        if (!uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var outside))
            return false;
        if (!uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            return false;

        return inside == 0 && outside == 0 && count == FullIdRange;
    }

    /// <summary>
    /// 综合判定（唯一入口；<see cref="LinuxPortPrivilegeProbe"/> 与单测都走这里）。
    /// </summary>
    /// <param name="isLinux">当前是否 Linux。</param>
    /// <param name="isRealRoot">是否真实 root（见 <see cref="IsRealRoot"/>）。</param>
    /// <param name="unprivilegedPortStart">特权分界线。</param>
    /// <param name="hasBindCapability">目标可执行文件是否带有效 <c>cap_net_bind_service</c>。</param>
    /// <param name="declaredPorts">档案声明的端口。</param>
    /// <param name="binaryPath">目标可执行文件（可空）。</param>
    /// <returns>判定结果。</returns>
    public static PortPrivilegeDecision Decide(
        bool isLinux,
        bool isRealRoot,
        int unprivilegedPortStart,
        bool hasBindCapability,
        IReadOnlyList<int>? declaredPorts,
        string? binaryPath)
    {
        if (!isLinux)
        {
            return new PortPrivilegeDecision
            {
                State = PortPrivilegeState.Unsupported,
                Reason = PortPrivilegeReason.NotLinux,
                BinaryPath = binaryPath,
                Detail = InfrastructureStrings.PrivilegeNotLinux,
            };
        }

        // 0 是**合法**取值（sysctl 放宽到 0 = 所有端口都免特权，这是最理想的 rootless 环境），
        // 不能当成"没读到"。只有负数才视为未知，回落内核默认值。
        // 这一条踩过：初版写成 `<= 0 → 默认 1024`，于是"已放宽的系统"被判成"需要授权"，
        // 正好把最该放行的情形拦住了。
        var start = unprivilegedPortStart < 0
            ? PortPrivilegeDecision.DefaultUnprivilegedPortStart
            : unprivilegedPortStart;

        var privileged = new List<int>();
        if (declaredPorts is not null)
        {
            foreach (var port in declaredPorts)
            {
                if (IsPrivilegedPort(port, start) && !privileged.Contains(port))
                    privileged.Add(port);
            }
            privileged.Sort();
        }

        if (privileged.Count == 0)
        {
            return new PortPrivilegeDecision
            {
                State = PortPrivilegeState.NotRequired,
                Reason = PortPrivilegeReason.NoPrivilegedPort,
                BinaryPath = binaryPath,
                UnprivilegedPortStart = start,
                Detail = InfrastructureStrings.PrivilegeNoLowPort(start),
            };
        }

        if (isRealRoot)
        {
            return new PortPrivilegeDecision
            {
                State = PortPrivilegeState.AlreadyPermitted,
                Reason = PortPrivilegeReason.RunningAsRoot,
                PrivilegedPorts = privileged,
                BinaryPath = binaryPath,
                UnprivilegedPortStart = start,
                Detail = InfrastructureStrings.PrivilegeRunningAsRoot,
            };
        }

        if (hasBindCapability)
        {
            return new PortPrivilegeDecision
            {
                State = PortPrivilegeState.AlreadyPermitted,
                Reason = PortPrivilegeReason.FileCapabilityPresent,
                PrivilegedPorts = privileged,
                BinaryPath = binaryPath,
                UnprivilegedPortStart = start,
                Detail = InfrastructureStrings.PrivilegeCapabilityPresent,
            };
        }

        var unreadable = string.IsNullOrWhiteSpace(binaryPath);
        return new PortPrivilegeDecision
        {
            State = PortPrivilegeState.NeedsGrant,
            Reason = unreadable ? PortPrivilegeReason.BinaryUnreadable : PortPrivilegeReason.MissingCapability,
            PrivilegedPorts = privileged,
            BinaryPath = binaryPath,
            UnprivilegedPortStart = start,
            SuggestedCommand = unreadable ? null : SuggestSetCapCommand(binaryPath!),
            Detail = unreadable
                ? InfrastructureStrings.PrivilegeBinaryUnreadable
                : InfrastructureStrings.PrivilegeMissingCapability(string.Join(", ", privileged), start),
        };
    }

    /// <summary>
    /// 生成一次性授权命令（<c>setcap cap_net_bind_service=+ep &lt;path&gt;</c>）。
    /// </summary>
    /// <param name="binaryPath">可执行文件全路径。</param>
    /// <returns>可直接粘贴执行的 shell 命令。</returns>
    /// <remarks>
    /// 用单引号包裹路径并按 POSIX 规则转义（<c>'</c> → <c>'\''</c>），
    /// 因为模块安装目录可能含空格（Windows 用户目录、自定义 runpath）。
    /// </remarks>
    public static string SuggestSetCapCommand(string binaryPath)
    {
        var escaped = "'" + binaryPath.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return "sudo setcap cap_net_bind_service=+ep " + escaped;
    }

    /// <summary>
    /// 生成撤销命令（<c>setcap -r &lt;path&gt;</c>）。
    /// </summary>
    /// <param name="binaryPath">可执行文件全路径。</param>
    /// <returns>可直接粘贴执行的 shell 命令。</returns>
    public static string SuggestRemoveCapCommand(string binaryPath)
    {
        var escaped = "'" + binaryPath.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return "sudo setcap -r " + escaped;
    }
}
