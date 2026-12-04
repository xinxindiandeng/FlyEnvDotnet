using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Frps;

/// <summary>
/// frp 服务端（frps）隧道官方模块（P2 M3 / 第三批 1c 扩展）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 配置/日志定位：统一约定——主配置 frps.toml，日志 frps.log（不依赖平台/版本）。
/// 独特能力（隧道配置/状态）属后续扩展位，本阶段不产生空桩逻辑。
/// </summary>
[ServiceModule("frps", ModuleCategory.NetworkTunnel, DisplayName = "frp Server")]
public sealed class FrpsModule : InstallableModuleBase
{
    /// <summary>构造 frps 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public FrpsModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Frps;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/frps.toml"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/frps.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}