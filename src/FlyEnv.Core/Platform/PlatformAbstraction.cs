namespace FlyEnv.Core.Platform;

/// <summary>
/// 平台标识（开发文档 C8）。
/// 与 RID 家族对应；新增平台（Android）只在此枚举扩展 + 适配文件，不动业务代码。
/// </summary>
public enum PlatformId
{
    /// <summary>Windows。</summary>
    Windows,

    /// <summary>Linux。</summary>
    Linux,

    /// <summary>macOS。</summary>
    MacOS,

    /// <summary>Android（预留，H5）。</summary>
    Android,

    /// <summary>未知/未识别平台（探测兜底，不驱动任何平台专属逻辑）。</summary>
    Other,
}

/// <summary>
/// 平台能力声明（开发文档 C8 / 编程规范 §10）。
/// 业务层经此查询平台差异，禁止散落 OperatingSystem.IsXxx（FLY 红线）。
/// </summary>
public sealed record PlatformCapabilities
{
    /// <summary>是否支持系统托盘。</summary>
    public bool HasTray { get; init; }

    /// <summary>是否可提权（UAC/pkexec/osascript）。</summary>
    public bool CanElevate { get; init; }

    /// <summary>是否支持进程树隔离（Job Object / cgroup / PDEATHSIG）。</summary>
    public bool HasJobObject { get; init; }

    /// <summary>是否支持 S2 级沙箱（缺能力须 fail-closed）。</summary>
    public bool SupportsSandbox { get; init; }

    /// <summary>是否可写 hosts（通常需提权）。</summary>
    public bool CanWriteHosts { get; init; }
}

/// <summary>
/// libc 种类（Linux 平台差异，开发文档 C8）。
/// </summary>
public enum LibcKind
{
    /// <summary>未知/非 Linux。</summary>
    Unknown,

    /// <summary>glibc。</summary>
    Glibc,

    /// <summary>musl（如 Alpine）。</summary>
    Musl,
}

/// <summary>
/// libc 信息（只读值对象，开发文档 C8）。
/// </summary>
public sealed record LibcInfo
{
    /// <summary>libc 种类。</summary>
    public LibcKind Kind { get; init; } = LibcKind.Unknown;

    /// <summary>libc 版本（如 "2.38"）。</summary>
    public string Version { get; init; } = string.Empty;
}

/// <summary>
/// 当前平台信息抽象（开发文档 C8）。
/// 统一暴露平台维度，供 PackageQuery/PlatformProfile/路径配置使用；
/// 具体实现由 Infrastructure 按 RID 条件提供（编程规范 §10）。
/// </summary>
public interface IPlatformInfo
{
    /// <summary>当前平台标识。</summary>
    PlatformId Id { get; }

    /// <summary>当前架构（x64/arm64）。</summary>
    string Arch { get; }

    /// <summary>当前 libc 标识（glibc/musl/-）。</summary>
    string Libc { get; }

    /// <summary>当前 RID（如 win-x64）。</summary>
    string Rid { get; }

    /// <summary>全部受支持平台（用于全平台分发判断）。</summary>
    IReadOnlyList<PlatformId> All { get; }

    /// <summary>平台能力声明。</summary>
    PlatformCapabilities Capabilities { get; }

    /// <summary>libc 详细信息。</summary>
    LibcInfo LibcInfo { get; }
}
