using System.Text.Json.Serialization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;

namespace FlyEnv.Core.ValueObjects;

/// <summary>
/// 磁盘文件引用（配置/日志/pid）。
/// 仅描述路径、用途与存在性，不读取内容（MCP 按需 read_config/read_log）。
/// </summary>
public sealed record FileRef
{
    /// <summary>绝对或相对于模块安装根的路径。</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>用途标签（config/log/pid），供 UI/MCP 分类展示。</summary>
    public string Kind { get; init; } = "file";

    /// <summary>文件是否存在（由快照中心采集时填充，默认 false=未知）。</summary>
    public bool Exists { get; init; }
}

/// <summary>
/// 版本标识：不可变值对象，包装规范版本字符串（如 "8.2.0"）。
/// </summary>
public readonly record struct VersionId
{
    /// <summary>版本字符串（不可为空，空白归一为空）。</summary>
    public string Value { get; }

    /// <summary>构造版本标识。</summary>
    /// <param name="value">版本字符串。</param>
    [JsonConstructor]
    public VersionId(string value) => Value = value ?? string.Empty;

    /// <summary>以版本字符串呈现。</summary>
    public override string ToString() => Value;
}

/// <summary>
/// 已安装软件实例快照（开发文档 C9）。
/// 描述某模块某个版本的安装态；运行时状态由监控层（C4）补充，此处只存静态事实。
/// </summary>
public sealed record SoftInstalled
{
    /// <summary>所属模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>已安装版本。</summary>
    public VersionId Version { get; init; }

    /// <summary>安装根目录绝对路径。</summary>
    public string InstallPath { get; init; } = string.Empty;

    /// <summary>配置文件清单（路径 + 存在性）。</summary>
    public IReadOnlyList<FileRef> ConfigFiles { get; init; } = Array.Empty<FileRef>();

    /// <summary>日志文件清单（路径 + 存在性）。</summary>
    public IReadOnlyList<FileRef> LogFiles { get; init; } = Array.Empty<FileRef>();

    /// <summary>当前是否处于运行态（由运行态追踪 A11 写入）。</summary>
    public bool IsRunning { get; init; }
}

/// <summary>
/// 在线可安装版本项（下载源返回，开发文档 C9）。
/// </summary>
public sealed record OnlineVersionItem
{
    /// <summary>下载地址。</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>版本号。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>发布者版本标识（mVersion，用于同源多构建区分）。</summary>
    public string MVersion { get; init; } = string.Empty;

    /// <summary>来源标识（OneEnv / 自定义源）。</summary>
    public string SourceId { get; init; } = string.Empty;

    /// <summary>
    /// 本地包状态（X4 包管理页标注：已下载/已安装；null=未下载）。
    /// 由 VM 刷新时对照包索引存储填充，非下载源返回字段。
    /// </summary>
    public PackageState? State { get; init; }
}

/// <summary>
/// 包标识：跨平台软件包的不可变主键（开发文档 C9）。
/// 组合维度：app + os + arch + libc + version；用于下载/缓存/解压路径唯一键。
/// </summary>
public sealed record PackageIdentity
{
    /// <summary>模块标识。</summary>
    public ModuleFlag App { get; init; }

    /// <summary>目标平台。</summary>
    public PlatformId Os { get; init; }

    /// <summary>目标架构（x64/arm64）。</summary>
    public string Arch { get; init; } = string.Empty;

    /// <summary>目标 libc（glibc/musl/-）。</summary>
    public string Libc { get; init; } = string.Empty;

    /// <summary>版本号。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>人类可读唯一键，用于缓存目录与日志。</summary>
    public string IdentityKey => $"{App.Name}/{Os}/{Arch}/{Libc}/{Version}";
}

/// <summary>
/// 包查询：向下载源询问版本的请求（开发文档 C9）。
/// 由当前平台信息（IPlatformInfo）投影而来，剥离平台分支（编程规范 §10）。
/// </summary>
public sealed record PackageQuery
{
    /// <summary>目标模块。</summary>
    public ModuleFlag App { get; init; }

    /// <summary>目标平台。</summary>
    public PlatformId Os { get; init; }

    /// <summary>目标架构。</summary>
    public string Arch { get; init; } = string.Empty;

    /// <summary>目标 libc。</summary>
    public string Libc { get; init; } = string.Empty;

    /// <summary>
    /// 由模块标识与平台信息构造查询（剥离 OperatingSystem.IsXxx 分支，统一走 IPlatformInfo）。
    /// </summary>
    /// <param name="app">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <returns>填充好平台维度的包查询。</returns>
    public static PackageQuery From(ModuleFlag app, IPlatformInfo platform) =>
        new() { App = app, Os = platform.Id, Arch = platform.Arch, Libc = platform.Libc };
}

/// <summary>
/// 包规格：下载源解析后的可安装单元（开发文档 C9）。
/// 含下载地址、校验和、体积、平台 bin 布局、安装态。
/// </summary>
public sealed record PackageSpec
{
    /// <summary>包标识主键。</summary>
    public PackageIdentity Identity { get; init; } = new();

    /// <summary>下载地址。</summary>
    public string DownloadUrl { get; init; } = string.Empty;

    /// <summary>SHA256 校验和（下载后须先校验再解压，安全编码 §9）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>压缩包字节数（用于进度与配额校验）。</summary>
    public long SizeBytes { get; init; }

    /// <summary>解压后 bin 布局（可执行文件名列表，供 PlatformProfile 声明）。</summary>
    public IReadOnlyList<string> BinLayout { get; init; } = Array.Empty<string>();

    /// <summary>是否已安装。</summary>
    public bool Installed { get; init; }

    /// <summary>已安装路径（Installed=true 时有效）。</summary>
    public string InstalledPath { get; init; } = string.Empty;
}

/// <summary>
/// 站点：虚拟主机/项目（开发文档 A15，P3 实现；此处仅值对象）。
/// </summary>
public sealed record Site
{
    /// <summary>站点唯一标识。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>站点名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>站点根目录。</summary>
    public string Root { get; init; } = string.Empty;

    /// <summary>监听端口。</summary>
    public int Port { get; init; }

    /// <summary>关联模块（反向代理/运行时）。</summary>
    public IReadOnlyList<ModuleFlag> Modules { get; init; } = Array.Empty<ModuleFlag>();
}

/// <summary>
/// 更新通道（开发文档 C9 / A8 更新编排）。
/// </summary>
public enum UpdateRing
{
    /// <summary>稳定通道。</summary>
    Stable,

    /// <summary>测试通道。</summary>
    Beta,

    /// <summary>先行体验通道。</summary>
    Canary,
}

/// <summary>
/// 数据库连接信息（IDatabaseModule 贡献，开发文档 C1）。
/// 不变量：连接字符串不得含明文密码，密码经 CredentialVault 注入（安全编码 §9）。
/// </summary>
public sealed record DatabaseConnectionInfo
{
    /// <summary>主机（默认本地回环）。</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>端口。</summary>
    public int Port { get; init; }

    /// <summary>用户名。</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>默认数据库名。</summary>
    public string Database { get; init; } = string.Empty;

    /// <summary>连接字符串（不含明文密码）。</summary>
    public string ConnectionString { get; init; } = string.Empty;
}
