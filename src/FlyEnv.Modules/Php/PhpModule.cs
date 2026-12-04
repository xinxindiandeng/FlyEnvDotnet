using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Php;

/// <summary>
/// PHP 编程语言运行时官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 注意：原版 PHP 有双包安装（FPM+CLI），P2 仅交付包契约，安装逻辑由 A16 统一处理。
/// 配置/日志定位：对齐安装包布局——主配置 php.ini，日志 php-fpm/fpm-access（不依赖平台）。
/// 独特能力（扩展管理）属后续扩展位，本阶段不产生空桩逻辑。
/// </summary>
[ServiceModule("php", ModuleCategory.Language, Order = 5)]
public sealed class PhpModule : InstallableModuleBase
{
    /// <summary>构造 PHP 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public PhpModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Php;

    /// <inheritdoc />
    /// <remarks>
    /// Windows 版 PHP 的 ini 在安装根（php.ini），没有 etc/ 目录；php-cgi 也先读根目录那份。
    /// 按「实际存在的、php 会读的」顺序找，都没有才回落到 etc/php.ini（供页面新建）。
    /// </remarks>
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version)
    {
        var existing = PhpIniCandidates.FirstOrDefault(rel =>
            version?.InstallPath is { Length: > 0 } root
            && File.Exists(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))));
        return new[] { new FileRef { Path = Resolve(version, existing ?? "etc/php.ini"), Kind = "config" } };
    }

    /// <summary>php.ini 的候选位置（php-cgi 的查找优先级）。</summary>
    internal static readonly string[] PhpIniCandidates = ["etc/php.ini", "php.ini", "php.ini-production", "php.ini-development"];

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[]
        {
            new FileRef { Path = Resolve(version, "var/log/php-fpm.log"), Kind = "log" },
            new FileRef { Path = Resolve(version, "var/log/fpm-access.log"), Kind = "log" },
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}