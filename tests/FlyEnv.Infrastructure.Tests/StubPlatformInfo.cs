using FlyEnv.Core.Platform;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 可控平台信息（测试桩）：Id/Libc 可设，用于平台档案解析与陷阱判定测试。
/// </summary>
internal sealed class StubPlatformInfo : IPlatformInfo
{
    /// <summary>平台标识。</summary>
    public PlatformId Id { get; set; }

    /// <summary>架构。</summary>
    public string Arch { get; set; } = "x64";

    /// <summary>libc（glibc/musl/-）。</summary>
    public string Libc { get; set; } = "-";

    /// <inheritdoc />
    public string Rid => Id switch
    {
        PlatformId.Windows => "win-x64",
        PlatformId.Linux => "linux-x64",
        PlatformId.MacOS => "osx-x64",
        _ => "win-x64",
    };

    /// <inheritdoc />
    public IReadOnlyList<PlatformId> All { get; } = new[] { PlatformId.Windows, PlatformId.Linux, PlatformId.MacOS };

    /// <inheritdoc />
    public PlatformCapabilities Capabilities { get; } = new();

    /// <inheritdoc />
    public LibcInfo LibcInfo { get; } = new();
}
