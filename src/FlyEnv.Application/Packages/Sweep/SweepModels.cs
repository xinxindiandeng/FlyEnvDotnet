using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>体积分档（决定并发度：小的几个一起跑，大的单独跑）。</summary>
public enum SweepSizeClass
{
    /// <summary>小体积：同批 3~4 个并发。</summary>
    Small,

    /// <summary>大体积：独占一批，串行跑（GitHub runner 的内存/磁盘经不起并发）。</summary>
    Large,
}

/// <summary>单个服务的遍历结论。</summary>
public enum SweepOutcome
{
    /// <summary>装得上、起得来、探活通过、停得掉。</summary>
    Passed,

    /// <summary>源里没有该模块的版本（模块可能只支持其它平台）。</summary>
    NoVersion,

    /// <summary>下载/校验/解压失败。</summary>
    InstallFailed,

    /// <summary>启动失败（含端口特权不足、前置准备失败）。</summary>
    StartFailed,

    /// <summary>起来了但探活不通过（进程已退出 / 端口没监听）。</summary>
    ProbeFailed,

    /// <summary>磁盘余量不足，主动跳过（不是模块的问题）。</summary>
    SkippedNoDisk,

    /// <summary>
    /// 启动需要外部依赖或用户配置（Java/Erlang、RoadRunner 项目、Numa 配置），
    /// 遍历只验证安装与解压。不是模块缺陷，但也确实没有验证启动。
    /// </summary>
    SkippedManual,

    /// <summary>用户取消。</summary>
    Canceled,
}

/// <summary>遍历目标（一个模块的一个具体版本）。</summary>
public sealed record SweepTarget
{
    /// <summary>模块标识（如 nginx）。</summary>
    public string Flag { get; init; } = string.Empty;

    /// <summary>选中版本。</summary>
    public string? Version { get; init; }

    /// <summary>下载地址。</summary>
    public string? Url { get; init; }

    /// <summary>包体积（字节；HEAD 取不到时为 null，按"小"处理）。</summary>
    public long? Bytes { get; init; }

    /// <summary>体积分档。</summary>
    public SweepSizeClass Size { get; init; } = SweepSizeClass.Small;

    /// <summary>在线版本项（安装需要完整项，不只是 URL）。</summary>
    public OnlineVersionItem? Item { get; init; }

    /// <summary>
    /// 是否为"服务"（有常驻进程、可启停）。false=工具型（git/composer/mkcert 这类），
    /// 只验证下载与解压，**不启动**——启动一个打印用法就退出的 CLI 只会产出假失败。
    /// </summary>
    public bool IsService { get; init; } = true;
}

/// <summary>单个服务的遍历结果。</summary>
public sealed record SweepResult
{
    /// <summary>模块标识。</summary>
    public string Flag { get; init; } = string.Empty;

    /// <summary>版本。</summary>
    public string? Version { get; init; }

    /// <summary>结论。</summary>
    public SweepOutcome Outcome { get; init; }

    /// <summary>人读说明（失败原因/跳过原因；通过时为空）。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>耗时（毫秒）。</summary>
    public long ElapsedMs { get; init; }

    /// <summary>包体积（字节，0=未知）。</summary>
    public long Bytes { get; init; }

    /// <summary>档案声明的端口（探活依据）。</summary>
    public IReadOnlyList<int> Ports { get; init; } = Array.Empty<int>();

    /// <summary>是否通过。</summary>
    public bool Passed => Outcome == SweepOutcome.Passed;

    /// <summary>
    /// 是否为**产品缺陷**（决定 CI 门禁红不红）。
    /// </summary>
    /// <remarks>
    /// <para>为什么不能"不是 Passed 就算失败"：模块在当前平台根本没有构建（<see cref="SweepOutcome.NoVersion"/>）
    /// 是**正常事实**——只发 Linux 的包在 Windows runner 上当然查不到版本。若把它算红，
    /// 门禁在任何平台上都会常年失败，等于没有信号。</para>
    /// <para>同理 <see cref="SweepOutcome.SkippedNoDisk"/> 是"没测到"，不是"测坏了"。</para>
    /// <para>这三类必须红：装了起不来、起了探不到、探到了停不掉——都是用户会真实撞上的问题。</para>
    /// </remarks>
    public bool IsDefect => Outcome is SweepOutcome.InstallFailed
        or SweepOutcome.StartFailed
        or SweepOutcome.ProbeFailed;
}

/// <summary>遍历参数（全部可配，默认值面向 GitHub Actions 的 14GB 磁盘 / 7GB 内存）。</summary>
public sealed record SweepOptions
{
    /// <summary>小体积服务的同批并发数（用户要求 3~4）。</summary>
    public int SmallConcurrency { get; init; } = 3;

    /// <summary>超过该体积即视为"大服务"，独占一批（默认 80 MB）。</summary>
    public long LargeThresholdBytes { get; init; } = 80L * 1024 * 1024;

    /// <summary>
    /// 磁盘预算：剩余空间低于该值时停止继续安装（默认 5 GB）。
    /// </summary>
    /// <remarks>
    /// 之所以是"停止"而不是"尽力而为"：GitHub runner 磁盘写满之后，
    /// 后续所有步骤都会以各种离奇方式失败（连 dotnet 自己都写不了临时文件），
    /// 报告会变成一堆假故障。宁可明确报"磁盘不足"，也不要产出误导性结论。
    /// </remarks>
    public long DiskBudgetBytes { get; init; } = 5L * 1024 * 1024 * 1024;

    /// <summary>启动后的观察窗口（秒）：跨过它进程还活着且端口在听，才算"起得来"。</summary>
    public int LivenessSeconds { get; init; } = 6;

    /// <summary>是否保留安装产物（默认 false：测完即删，控制磁盘峰值）。</summary>
    public bool KeepArtifacts { get; init; }

    /// <summary>只跑小体积（CI 上快速冒烟）。</summary>
    public bool OnlySmall { get; init; }

    /// <summary>只跑大体积（单独一个 job，避免和小服务抢磁盘）。</summary>
    public bool OnlyLarge { get; init; }
}
