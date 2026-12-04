using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Etcd;

/// <summary>
/// Etcd 分布式键值存储官方模块（demo asideIndex 3，serviceGovernance）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 配置/日志定位：统一约定——主配置 etcd.conf.yml，日志 logs/etcd.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("etcd", ModuleCategory.ServiceGovernance, DisplayName = "Etcd", Order = 3)]
public sealed class EtcdModule : InstallableModuleBase
{
    /// <summary>构造 Etcd 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public EtcdModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Etcd;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etcd.conf.yml"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "logs/etcd.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
