using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Apache;

/// <summary>
/// Apache HTTP 服务器官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 配置/日志定位：对齐安装包布局——Windows 用 conf/logs，Unix 用 common 前缀（与 Nginx 一致）；
/// 主配置 httpd.conf，日志 error_log/access_log。demo 的 md5/版本号命名属过设计，改用标准布局。
/// </summary>
[ServiceModule("apache", ModuleCategory.WebServer, Order = 1)]
public sealed class ApacheModule : InstallableModuleBase
{
    private readonly IPlatformInfo _platform;

    /// <summary>构造 Apache 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public ApacheModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
        _platform = platform;
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Apache;

    /// <summary>安装包内配置目录（Windows=conf，Unix=common/conf）。</summary>
    private string ConfigDir => _platform.Id == PlatformId.Windows ? "conf" : "common/conf";

    /// <summary>安装包内日志目录（Windows=logs，Unix=common/logs）。</summary>
    private string LogDir => _platform.Id == PlatformId.Windows ? "logs" : "common/logs";

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, $"{ConfigDir}/httpd.conf"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[]
        {
            new FileRef { Path = Resolve(version, $"{LogDir}/error_log"), Kind = "log" },
            new FileRef { Path = Resolve(version, $"{LogDir}/access_log"), Kind = "log" },
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}