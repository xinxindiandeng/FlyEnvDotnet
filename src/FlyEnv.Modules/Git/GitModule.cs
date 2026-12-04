using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Git;

/// <summary>
/// Git 版本控制工具官方模块（P2 M2 / 第二批 1b 常用）。
/// 工具型模块（Console），无独立服务进程。
/// 注意：原版 Git 不走 OneEnv 而是直接检查系统 PATH 上的 git；
/// P2 统一走 OneEnv 源（app=git）。
/// 配置/日志定位：统一约定——主配置 gitconfig，日志 git.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("git", ModuleCategory.Console, IsService = false, Order = 21)]
public sealed class GitModule : InstallableModuleBase
{
    /// <summary>构造 Git 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public GitModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Git;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/gitconfig"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/git.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
