using FlyEnv.Application.Snapshot;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 配置变更集（开发文档 A8 / P5 步骤 1，L0 快照热更入参）。
/// 增/改走 Changed，删走 Removed；键约定小写点分（同 StringCatalog/错误码风格）。
/// </summary>
public sealed record ConfigChangeSet
{
    /// <summary>新增/修改的键值对。</summary>
    public IReadOnlyDictionary<string, string> Changed { get; init; } = new Dictionary<string, string>();

    /// <summary>删除的键列表。</summary>
    public IReadOnlyList<string> Removed { get; init; } = Array.Empty<string>();

    /// <summary>变更集为空（空操作短路）。</summary>
    public bool IsEmpty => Changed.Count == 0 && Removed.Count == 0;
}

/// <summary>
/// L0 应用结果（验收 P5-1）：热更 key 已生效（快照 CAS + 广播）；
/// 非热更 key 仅持久化（下次启动经 config.json 装载生效），调用方据此提示需重启。
/// </summary>
public sealed record L0Result
{
    /// <summary>已热更生效的键（增/改/删统一列出）。</summary>
    public IReadOnlyList<string> AppliedKeys { get; init; } = Array.Empty<string>();

    /// <summary>需重启生效的键（UI 应提示）。</summary>
    public IReadOnlyList<string> RestartRequiredKeys { get; init; } = Array.Empty<string>();
}

/// <summary>
/// L2/L3 更新包描述（A8 / P5 步骤 2；文档名 ExtensionPackage，更名以覆盖 L3 官方服务包）。
/// L2 扩展 = ModuleHost 宿主级滚动替换（新清单/新宿主握手就绪→旧宿主 draining）；
/// L3 官方服务包 = 服务级版本切换（Stop 优雅排空在途→Start 新版；失败自动回滚旧版）。
/// 新版本须已安装（A16 下载+校验前置，P5 §1 复用包管理）。
/// </summary>
public sealed record UpdatePackage
{
    /// <summary>目标模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>新版本（须已安装于包索引）。</summary>
    public string NewVersion { get; init; } = string.Empty;

    /// <summary>true=L3 官方服务包（服务级切换）；false=L2 扩展（宿主级滚动替换）。</summary>
    public bool IsServicePackage { get; init; }

    /// <summary>L2：新声明式清单路径（null=沿用旧宿主清单，仅换宿主）。</summary>
    public string? ManifestPath { get; init; }

    /// <summary>L2：新宿主协议要求范围（如 "^1.1"；null=不检查，A10）。</summary>
    public string? RequiresProtocol { get; init; }

    /// <summary>L2：新宿主握手令牌（组合根生成）。</summary>
    public string Token { get; init; } = string.Empty;
}

/// <summary>
/// L4 核心更新包描述（A8 / P5 步骤 3）。
/// 新核心包已下载/解压于 SourceDir（Velopack 产物；A16 下载+校验前置）。
/// 经 FileSystemCoreUpdater 原子替换 core 目录 + 保留 .bak 回滚点 →
/// 标记重启待定（H1 秒级重开；托管服务独立进程，重启无损，对账恢复）。
/// </summary>
public sealed record CorePackage
{
    /// <summary>新核心版本（标记文件落盘，供对账/展示）。</summary>
    public string NewVersion { get; init; } = string.Empty;

    /// <summary>核心包解压目录（须真实存在；原子替换源）。</summary>
    public string SourceDir { get; init; } = string.Empty;

    /// <summary>入口校验文件（null=不校验内容；如 "appmanifest.json"）。</summary>
    public string? EntryFile { get; init; }
}

/// <summary>
/// 核心更新应用结果（A8 L4）：RestartPending=true 表示已完成安装并标记重启待定。
/// </summary>
public sealed record CoreUpdateResult
{
    /// <summary>新核心版本。</summary>
    public string NewVersion { get; init; } = string.Empty;

    /// <summary>是否已标记重启待定（H1 据此秒级重开）。</summary>
    public bool RestartPending { get; init; }
}

/// <summary>资产包类别（A8 L1：原子替换的三类资产）。</summary>
public enum AssetKind
{
    /// <summary>语言包（替换后立即重注册 StringCatalog，秒级生效）。</summary>
    LanguagePack,

    /// <summary>主题（文件级就位；主题运行时随 P7 打磨接入）。</summary>
    Theme,

    /// <summary>声明式模块清单（文件就位；ModuleHost 下轮拉起读取）。</summary>
    DeclarativeManifest,
}

/// <summary>
/// 资产包描述（A8 L1 入参）：源目录（已下载解压）+ 校验入口文件。
/// 目标目录由类别约定（assets/lang|theme|manifest），调用方不可指定（防路径逃逸）。
/// </summary>
public sealed record AssetPackage
{
    /// <summary>资产类别（决定目标目录与校验/应用规则）。</summary>
    public AssetKind Kind { get; init; }

    /// <summary>源目录（A16 下载解压产物；须真实存在）。</summary>
    public string SourceDir { get; init; } = string.Empty;

    /// <summary>入口文件名（语言包/manifest 校验入口；null=Theme 不校验内容）。</summary>
    public string? EntryFile { get; init; }

    /// <summary>语言包 culture（null=zh-CN 默认）。</summary>
    public string? Culture { get; init; }
}
