using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Caddy;

/// <summary>
/// Caddy Web 服务器官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 配置/日志定位：对齐安装包布局——主配置 Caddyfile，日志 caddy.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("caddy", ModuleCategory.WebServer, Order = 3)]
public sealed class CaddyModule : InstallableModuleBase
{
    /// <summary>构造 Caddy 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public CaddyModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Caddy;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "Caddyfile"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "caddy.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}