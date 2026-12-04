using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Redis;

/// <summary>
/// Redis 缓存与数据结构存储官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 配置/日志定位：对齐安装包布局——配置与日志均按主版本命名（redis-7.conf / redis-7.log，不依赖平台）。
/// 独特能力（Redis Commander 数据查看）属后续扩展位，本阶段不产生空桩逻辑。
/// </summary>
[ServiceModule("redis", ModuleCategory.CacheAndQueue, Order = 11)]
public sealed class RedisModule : InstallableModuleBase
{
    /// <summary>构造 Redis 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public RedisModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Redis;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version)
    {
        var major = version?.Version.Value.Split('.') is { Length: >= 1 } parts ? parts[0] : null;
        return major is null
            ? Array.Empty<FileRef>()
            : new[] { new FileRef { Path = Resolve(version, $"redis-{major}.conf"), Kind = "config" } };
    }

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version)
    {
        var major = version?.Version.Value.Split('.') is { Length: >= 1 } parts ? parts[0] : null;
        return major is null
            ? Array.Empty<FileRef>()
            : new[] { new FileRef { Path = Resolve(version, $"redis-{major}.log"), Kind = "log" } };
    }

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}