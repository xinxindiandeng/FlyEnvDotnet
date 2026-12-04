using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.MariaDB;

/// <summary>
/// MariaDB 数据库服务器官方模块（P2 M1 / 第一批 1a 核心）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 实现 IDatabaseModule：贡献连接信息（密码经 CredentialVault 注入，不在此返回明文——安全编码 §9）。
/// 配置/日志定位：与 MySQL 同族——配置按版本前两位命名（my-{主}.{次}.cnf），日志为 error/slow。
/// </summary>
[ServiceModule("mariadb", ModuleCategory.DataBaseServer, DisplayName = "MariaDB", Order = 7)]
public sealed class MariaDbModule : InstallableModuleBase, IDatabaseModule
{
    /// <summary>构造 MariaDB 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public MariaDbModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.MariaDB;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version)
    {
        // 配置文件名依赖版本前两位（my-10.11.cnf）；无版本无法确定 → 空。
        var parts = version?.Version.Value.Split('.');
        return parts is { Length: >= 2 }
            ? new[] { new FileRef { Path = Resolve(version, $"my-{parts[0]}.{parts[1]}.cnf"), Kind = "config" } }
            : Array.Empty<FileRef>();
    }

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[]
        {
            new FileRef { Path = Resolve(version, "error.log"), Kind = "log" },
            new FileRef { Path = Resolve(version, "slow.log"), Kind = "log" },
        };

    /// <inheritdoc />
    public DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 3306,
            Username = "root",
            Database = "mysql",
            ConnectionString = "host=127.0.0.1;port=3306;user=root;database=mysql",
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}