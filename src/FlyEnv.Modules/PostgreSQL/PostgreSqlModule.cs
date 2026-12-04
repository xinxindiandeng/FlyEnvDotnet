using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.PostgreSQL;

/// <summary>
/// PostgreSQL 数据库服务器官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 实现 IDatabaseModule：贡献连接信息（密码经 CredentialVault 注入，不在此返回明文——安全编码 §9）。
/// 配置/日志定位：主配置 postgresql.conf，日志 logs/postgresql.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("postgresql", ModuleCategory.DataBaseServer, DisplayName = "PostgreSQL", Order = 9)]
public sealed class PostgreSqlModule : InstallableModuleBase, IDatabaseModule
{
    /// <summary>构造 PostgreSQL 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public PostgreSqlModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.PostgreSQL;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "postgresql.conf"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "logs/postgresql.log"), Kind = "log" } };

    /// <inheritdoc />
    public DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 5432,
            Username = "postgres",
            Database = "postgres",
            ConnectionString = "host=127.0.0.1;port=5432;user=postgres;database=postgres",
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}