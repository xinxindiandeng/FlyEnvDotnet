using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.TemporalCli;

/// <summary>
/// Temporal CLI 模块（demo asideIndex 51，servicegovernance）：单二进制服务，
/// 与 frpc/temporal 等同模式——InstallableModuleBase（安装委托 A16）+ 档案驱动启动。
/// 平台档案见同目录 PlatformProfile.json；配置/日志走统一约定路径。
/// </summary>
[ServiceModule("temporalcli", ModuleCategory.ServiceGovernance, DisplayName = "Temporal CLI", Order = 51, IsService = false)]
public sealed class TemporalCliModule : InstallableModuleBase
{
    /// <summary>构造 Temporal CLI 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public TemporalCliModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.TemporalCli;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/temporalcli.env"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/temporalcli.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
