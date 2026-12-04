using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Elasticsearch;

/// <summary>
/// Elasticsearch 搜索引擎官方模块（P2 M2 / 第二批 1b 常用）。
/// 配置/日志定位：统一约定——主配置 elasticsearch.yml，日志 elasticsearch.log（不依赖平台/版本）。
/// 独特能力（索引/健康检查）属后续扩展位，本阶段不产生空桩逻辑。
/// </summary>
[ServiceModule("elasticsearch", ModuleCategory.SearchEngine, Order = 3)]
public sealed class ElasticsearchModule : InstallableModuleBase
{
    /// <summary>构造 Elasticsearch 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public ElasticsearchModule(IPackageInstaller installer, IPlatformInfo platform) : base(installer, platform) { }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Elasticsearch;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "etc/elasticsearch.yml"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "var/log/elasticsearch.log"), Kind = "log" } };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
