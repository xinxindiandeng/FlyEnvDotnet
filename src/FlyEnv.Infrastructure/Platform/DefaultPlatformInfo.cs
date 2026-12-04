using System.Runtime.InteropServices;
using FlyEnv.Core.Platform;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>
/// 当前平台信息探测（I 层允许 RuntimeInformation；业务层须经此而非散落 OperatingSystem.IsXxx，编程规范 §10）。
/// 构造快、纯只读；按 RID 条件可替换实现。
/// </summary>
public sealed class DefaultPlatformInfo : IPlatformInfo
{
    /// <summary>检测当前平台标识。</summary>
    public PlatformId Id { get; } = DetectOs();

    /// <summary>检测当前架构（x64/arm64/x86）。</summary>
    public string Arch { get; } = DetectArch();

    /// <summary>检测当前 libc（Linux 下 glibc/musl，其余为 -）。</summary>
    public string Libc { get; } = DetectLibc();

    /// <summary>当前 RID（如 win-x64）。</summary>
    public string Rid => $"{OsToken(Id)}-{Arch}";

    /// <summary>全部受支持平台（全平台分发判断）。</summary>
    public IReadOnlyList<PlatformId> All { get; } = new[] { PlatformId.Windows, PlatformId.Linux, PlatformId.MacOS };

    /// <summary>平台能力声明。</summary>
    public PlatformCapabilities Capabilities { get; } = DetectCapabilities();

    /// <summary>libc 详细信息。</summary>
    public LibcInfo LibcInfo { get; } = DetectLibcInfo();

    private static PlatformId DetectOs() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? PlatformId.Windows
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? PlatformId.MacOS
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? PlatformId.Linux
        : PlatformId.Other;

    private static string DetectArch() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "x64",
    };

    // 决策：musl 特征（Alpine 等）经文件探测；否则 glibc。
    private static string DetectLibc()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return "-";
        if (File.Exists("/lib/ld-musl-x86_64.so.1") || File.Exists("/lib/ld-musl-aarch64.so.1"))
            return "musl";
        return "glibc";
    }

    private static string OsToken(PlatformId os) => os switch
    {
        PlatformId.Windows => "win",
        PlatformId.MacOS => "mac",
        PlatformId.Linux => "linux",
        _ => "win",
    };

    private static LibcInfo DetectLibcInfo() => new() { Kind = DetectLibc() == "musl" ? LibcKind.Musl : LibcKind.Glibc };

    private static PlatformCapabilities DetectCapabilities() => new()
    {
        HasTray = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
        CanElevate = !RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
        HasJobObject = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
        SupportsSandbox = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
        CanWriteHosts = true,
    };
}
