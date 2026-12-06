using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Codex;

/// <summary>
/// Codex 模块（demo asideIndex 104，aicoding）：CLI 工具型（isService=false 对齐 demo），
/// 安装即可用，无服务进程。继承 InstallableModuleBase，安装委托 A16（IPackageInstaller → PackageManager）。
/// 平台档案见同目录 PlatformProfile.json；配置/日志走统一约定路径。
/// </summary>
[ServiceModule("codex", ModuleCategory.AiCoding, DisplayName = "Codex", Order = 104, IsService = false)]
public sealed class CodexModule : InstallableModuleBase
{
    /// <summary>构造 Codex 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public CodexModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Codex;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/codex.env"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/codex.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
