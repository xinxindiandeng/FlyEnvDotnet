using FlyEnv.Core.Localization;

namespace FlyEnv.Infrastructure;

/// <summary>
/// 基础设施层文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 承载非包域的命令执行/进程树/IPC 传输/并发原语的异常与日志文案；
/// 包文件错误文案见 <see cref="PackageFileConventions"/>。
/// </summary>
public static class InfrastructureStrings
{
    static InfrastructureStrings()
    {
        // 命令执行（I1）
        StringCatalog.Register("infra.exec.commandFileNameEmpty", "命令文件名不能为空");
        StringCatalog.Register("infra.exec.readOutputFailed", "[读取输出失败] {0}");
        StringCatalog.Register("infra.exec.spawnTreeFailed", "拉起进程树失败：{0}");
        // 进程树（I1）
        StringCatalog.Register("infra.exec.killTreeFailed", "杀死进程树失败 pid={0}");
        StringCatalog.Register("infra.exec.killTreeException", "杀死进程树异常 pid={0}");
        // IPC 传输（I9）
        StringCatalog.Register("infra.ipc.frameTooLarge", "帧超过上限 {0}");
        StringCatalog.Register("infra.ipc.frameInvalid", "非法帧长度 {0}");
        StringCatalog.Register("infra.ipc.streamClosedMidFrame", "流在帧读取中途关闭");
        // 并发原语（I8）
        StringCatalog.Register("infra.concurrency.keyEmpty", "键不能为空");
        StringCatalog.Register("infra.concurrency.lockNameEmpty", "锁名不能为空");
        StringCatalog.Register("infra.concurrency.globalLockFailed", "获取全局锁失败");
        // 平台档案加载（P2）
        StringCatalog.Register("infra.platform.profileNotFound", "平台配置文件不存在：{0}");
        StringCatalog.Register("infra.platform.profileInvalid", "平台配置文件校验失败：{0}");
        // 平台解析与陷阱（P2 I3）
        StringCatalog.Register("infra.platform.sectionMissing", "缺少 {0} 平台节");
        StringCatalog.Register("infra.platform.libcMismatch", "当前 libc={0} 不在档案变体 {1} 内（Alpine 需 musl 变体）");
        StringCatalog.Register("infra.platform.defenderFirstScan", "Windows Defender 将对新安装的可执行文件做首次扫描（大文件可能短暂延迟）");
        // 提权通道（isSudo）
        StringCatalog.Register("infra.elevation.requestUnreadable", "提权请求文件无法解析");
        StringCatalog.Register("infra.elevation.resultUnreadable", "提权结果文件无法解析");
        StringCatalog.Register("infra.elevation.schemaMismatch", "提权协议版本不匹配（请求 {0}，本进程 {1}），请重启应用以对齐版本");
        StringCatalog.Register("infra.elevation.tokenMismatch", "提权请求令牌校验失败（已拒绝执行）");
        StringCatalog.Register("infra.elevation.canceled", "已取消提权（未获得管理员授权）");
        StringCatalog.Register("infra.elevation.launchFailed", "无法启动提权进程：{0}");
        StringCatalog.Register("infra.elevation.timeout", "等待提权执行超时（{0} 秒）");
        StringCatalog.Register("infra.elevation.unsupported", "当前平台不支持单次提权");
        StringCatalog.Register("infra.elevation.hostFailed", "提权进程执行失败：{0}");
        StringCatalog.Register("infra.elevation.outputTruncated", "…输出已截断");
        StringCatalog.Register("infra.elevation.envDenied", "提权请求试图注入环境变量 {0}（可改变动态加载行为），已拒绝执行");
        StringCatalog.Register("infra.elevation.payloadTooLarge", "提权载荷过大（{0} 字节 > 上限 {1}），已拒绝读取");
        // 端口特权（Linux rootless）
        StringCatalog.Register("infra.privilege.notLinux", "当前平台不做端口特权判定（仅 Linux 存在 <1024 端口限制）");
        StringCatalog.Register("infra.privilege.noLowPort", "声明端口均不低于 {0}，普通用户可直接绑定");
        StringCatalog.Register("infra.privilege.runningAsRoot", "以 root 运行，可直接绑定特权端口");
        StringCatalog.Register("infra.privilege.capabilityPresent", "可执行文件已带 cap_net_bind_service 有效位");
        StringCatalog.Register("infra.privilege.missingCapability", "端口 {0} 低于特权分界线 {1}，当前身份无 CAP_NET_BIND_SERVICE");
        StringCatalog.Register("infra.privilege.binaryUnreadable", "可执行文件路径不可用，无法读取能力位");
        StringCatalog.Register("infra.privilege.binaryMissing", "可执行文件不存在：{0}");
        StringCatalog.Register("infra.privilege.granted", "已授予 cap_net_bind_service：{0}");
        StringCatalog.Register("infra.privilege.revoked", "已撤销文件能力：{0}");
        StringCatalog.Register("infra.privilege.setCapMissing", "setcap 不可用（Debian/Ubuntu 需安装 libcap2-bin）：{0}");
        StringCatalog.Register("infra.privilege.setCapExitCode", "setcap 退出码 {0}");
    }

    /// <summary>命令文件名不能为空。</summary>
    public static string CommandFileNameEmpty => StringCatalog.Get("infra.exec.commandFileNameEmpty");

    /// <summary>读取输出失败（{0}=异常消息）。</summary>
    public static string ReadOutputFailed => StringCatalog.Get("infra.exec.readOutputFailed");

    /// <summary>拉起进程树失败（{0}=命令文件名）。</summary>
    public static string SpawnTreeFailed => StringCatalog.Get("infra.exec.spawnTreeFailed");

    /// <summary>杀死进程树失败（{0}=pid）。</summary>
    public static string KillTreeFailed => StringCatalog.Get("infra.exec.killTreeFailed");

    /// <summary>杀死进程树异常（{0}=pid）。</summary>
    public static string KillTreeException => StringCatalog.Get("infra.exec.killTreeException");

    /// <summary>帧超过上限（{0}=上限字节数）。</summary>
    public static string FrameTooLarge => StringCatalog.Get("infra.ipc.frameTooLarge");

    /// <summary>非法帧长度（{0}=长度）。</summary>
    public static string FrameInvalid => StringCatalog.Get("infra.ipc.frameInvalid");

    /// <summary>流在帧读取中途关闭。</summary>
    public static string StreamClosedMidFrame => StringCatalog.Get("infra.ipc.streamClosedMidFrame");

    /// <summary>键不能为空。</summary>
    public static string KeyEmpty => StringCatalog.Get("infra.concurrency.keyEmpty");

    /// <summary>锁名不能为空。</summary>
    public static string LockNameEmpty => StringCatalog.Get("infra.concurrency.lockNameEmpty");

    /// <summary>获取全局锁失败。</summary>
    public static string GlobalLockFailed => StringCatalog.Get("infra.concurrency.globalLockFailed");

    /// <summary>平台配置文件不存在（{0}=路径）。</summary>
    public static string ProfileNotFound => StringCatalog.Get("infra.platform.profileNotFound");

    /// <summary>平台配置文件校验失败（{0}=错误列表）。</summary>
    public static string ProfileInvalid => StringCatalog.Get("infra.platform.profileInvalid");

    /// <summary>缺少平台节（{0}=os 键）。</summary>
    public static string SectionMissing => StringCatalog.Get("infra.platform.sectionMissing");

    /// <summary>libc 不匹配（{0}=当前 libc，{1}=档案变体）。</summary>
    public static string LibcMismatch => StringCatalog.Get("infra.platform.libcMismatch");

    /// <summary>Windows Defender 首次扫描提示。</summary>
    public static string DefenderFirstScan => StringCatalog.Get("infra.platform.defenderFirstScan");

    // ---- 提权通道（isSudo）：主进程与 helper 共用同一套文案 ----

    /// <summary>提权请求文件无法解析。</summary>
    public static string ElevationRequestUnreadable => StringCatalog.Get("infra.elevation.requestUnreadable");

    /// <summary>提权结果文件无法解析。</summary>
    public static string ElevationResultUnreadable => StringCatalog.Get("infra.elevation.resultUnreadable");

    /// <summary>协议版本不匹配（{0}=请求版本，{1}=本进程版本）。</summary>
    public static string ElevationSchemaMismatch(int request, int current)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.schemaMismatch"),
            request,
            current);

    /// <summary>令牌校验失败。</summary>
    public static string ElevationTokenMismatch => StringCatalog.Get("infra.elevation.tokenMismatch");

    /// <summary>输出被截断的提示（追加在截断内容末尾）。</summary>
    public static string ElevationOutputTruncated => StringCatalog.Get("infra.elevation.outputTruncated");

    /// <summary>用户取消提权。</summary>
    public static string ElevationCanceled => StringCatalog.Get("infra.elevation.canceled");

    /// <summary>无法启动提权进程（{0}=异常消息）。</summary>
    public static string ElevationLaunchFailed(string reason)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.launchFailed"),
            reason);

    /// <summary>等待提权执行超时（{0}=秒）。</summary>
    public static string ElevationTimeout(int seconds)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.timeout"),
            seconds);

    /// <summary>平台不支持提权。</summary>
    public static string ElevationUnsupported => StringCatalog.Get("infra.elevation.unsupported");

    /// <summary>helper 侧执行失败（{0}=原因）。</summary>
    public static string ElevationHostFailed(string reason)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.hostFailed"),
            reason);

    /// <summary>提权请求注入了被禁止的环境变量（{0}=变量名）。</summary>
    public static string ElevationEnvDenied(string key)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.envDenied"),
            key);

    /// <summary>提权载荷超过读取上限（{0}=实际字节数，{1}=上限）。</summary>
    public static string ElevationPayloadTooLarge(long actual, long limit)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.elevation.payloadTooLarge"),
            actual,
            limit);

    // ---- 端口特权（Linux rootless）：判定与授权 ----

    /// <summary>非 Linux 不做端口特权判定。</summary>
    public static string PrivilegeNotLinux => StringCatalog.Get("infra.privilege.notLinux");

    /// <summary>声明端口全部在特权区间之外（{0}=特权分界线）。</summary>
    public static string PrivilegeNoLowPort(int unprivilegedPortStart)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.noLowPort"),
            unprivilegedPortStart);

    /// <summary>以真实 root 运行，天然满足。</summary>
    public static string PrivilegeRunningAsRoot => StringCatalog.Get("infra.privilege.runningAsRoot");

    /// <summary>可执行文件已带 cap_net_bind_service 有效位。</summary>
    public static string PrivilegeCapabilityPresent => StringCatalog.Get("infra.privilege.capabilityPresent");

    /// <summary>缺少文件能力（{0}=端口列表，{1}=特权分界线）。</summary>
    public static string PrivilegeMissingCapability(string ports, int unprivilegedPortStart)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.missingCapability"),
            ports,
            unprivilegedPortStart);

    /// <summary>可执行文件路径不可用，无法读取能力位。</summary>
    public static string PrivilegeBinaryUnreadable => StringCatalog.Get("infra.privilege.binaryUnreadable");

    /// <summary>可执行文件不存在（{0}=路径）。</summary>
    public static string PrivilegeBinaryMissing(string path)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.binaryMissing"),
            path);

    /// <summary>已授予文件能力（{0}=路径）。</summary>
    public static string PrivilegeGranted(string path)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.granted"),
            path);

    /// <summary>已撤销文件能力（{0}=路径）。</summary>
    public static string PrivilegeRevoked(string path)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.revoked"),
            path);

    /// <summary>setcap 不可用（{0}=异常消息）。</summary>
    public static string PrivilegeSetCapMissing(string reason)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.setCapMissing"),
            reason);

    /// <summary>setcap 非 0 退出且无输出（{0}=退出码）。</summary>
    public static string PrivilegeSetCapExitCode(int exitCode)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            StringCatalog.Get("infra.privilege.setCapExitCode"),
            exitCode);
}
