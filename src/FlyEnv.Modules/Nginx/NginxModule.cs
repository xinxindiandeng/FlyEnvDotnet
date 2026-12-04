using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Nginx;

/// <summary>
/// Nginx Web 服务器官方模块（P2 M1.1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项（P7 单一事实源）；
/// 继承 InstallableModuleBase：安装委托 A16（IPackageInstaller → PackageManager）。
/// 平台档案见同目录 PlatformProfile.json（契约测试强校验三平台节）。
/// 配置/日志定位：对齐安装包布局——Windows 用 conf/ 与 logs/，Unix 用 common 前缀（纠偏 demo 的路径混乱）。
/// </summary>
[ServiceModule("nginx", ModuleCategory.WebServer, Order = 2)]
public sealed class NginxModule : InstallableModuleBase
{
    private readonly IPlatformInfo _platform;

    /// <summary>构造 Nginx 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public NginxModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
        _platform = platform;
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Nginx;

    /// <summary>安装包内配置目录（Windows=conf，Unix=common/conf）。</summary>
    private string ConfigDir => _platform.Id == PlatformId.Windows ? "conf" : "common/conf";

    /// <summary>安装包内日志目录（Windows=logs，Unix=common/logs）。</summary>
    private string LogDir => _platform.Id == PlatformId.Windows ? "logs" : "common/logs";

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, $"{ConfigDir}/nginx.conf"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[]
        {
            new FileRef { Path = Resolve(version, $"{LogDir}/error.log"), Kind = "log" },
            new FileRef { Path = Resolve(version, $"{LogDir}/access.log"), Kind = "log" },
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
