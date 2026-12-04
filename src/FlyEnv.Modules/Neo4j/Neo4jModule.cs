using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.Neo4j;

/// <summary>
/// Neo4j 图数据库官方模块（demo asideIndex 52，dataBaseServer）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 实现 IDatabaseModule：贡献连接信息（HTTP 7474 / Bolt 7687）。
/// 配置/日志定位：neo4j 官方约定——conf/neo4j.conf，logs/neo4j.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("neo4j", ModuleCategory.DataBaseServer, DisplayName = "Neo4j", Order = 52)]
public sealed class Neo4jModule : InstallableModuleBase, IDatabaseModule
{
    /// <summary>构造 Neo4j 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public Neo4jModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.Neo4j;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "conf/neo4j.conf"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "logs/neo4j.log"), Kind = "log" } };

    /// <inheritdoc />
    public DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 7687,
            Username = "neo4j",
            Database = "neo4j",
            ConnectionString = "bolt://127.0.0.1:7687 (http:7474)",
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}
