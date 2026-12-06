using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.DotNet;

/// <summary>
/// .NET 运行时官方模块（P2 M2 / 第二批 1b 常用）。
/// 注意：原版 DotNet 不走 OneEnv 而是独立从微软 releases-index.json 抓取；
/// P2 统一走 OneEnv 源（app=dotnet）。
/// 配置/日志定位：统一约定——主配置 dotnet.conf，日志 dotnet.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("dotnet", ModuleCategory.Language, DisplayName = ".NET", Order = 19, IsService = false)]
public sealed class DotNetModule : InstallableModuleBase
{
    /// <summary>构造 .NET 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public DotNetModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.DotNet;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/dotnet.conf"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/dotnet.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
