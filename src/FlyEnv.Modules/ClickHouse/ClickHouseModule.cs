using System.IO;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules.ClickHouse;

/// <summary>
/// ClickHouse 列式数据库官方模块（P2 M2 / 第二批 1b 常用）。
/// [ServiceModule] 声明由 X7 生成注册表项；继承 InstallableModuleBase：
/// 安装委托 A16（IPackageInstaller → PackageManager）。平台档案见同目录 PlatformProfile.json。
/// 实现 IDatabaseModule：贡献连接信息（密码经 CredentialVault 注入，不在此返回明文——安全编码 §9）。
/// 配置/日志定位：主配置 config.xml，日志 logs/clickhouse-server.log（不依赖平台/版本）。
/// </summary>
[ServiceModule("clickhouse", ModuleCategory.DataBaseServer, DisplayName = "ClickHouse", Order = 24)]
public sealed class ClickHouseModule : InstallableModuleBase, IDatabaseModule
{
    /// <summary>构造 ClickHouse 模块。</summary>
    /// <param name="installer">包安装器（A16 适配器，组合根注入）。</param>
    /// <param name="platform">当前平台信息。</param>
    public ClickHouseModule(IPackageInstaller installer, IPlatformInfo platform)
        : base(installer, platform)
    {
    }

    /// <summary>模块标识（与 [ServiceModule] 声明一致）。</summary>
    public override ModuleFlag Flag => ModuleFlags.ClickHouse;

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "config.xml"), Kind = "config" } };

    /// <inheritdoc />
    public override IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) =>
        new[] { new FileRef { Path = Resolve(version, "logs/clickhouse-server.log"), Kind = "log" } };

    /// <inheritdoc />
    public DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 9000,
            Username = "default",
            Database = "default",
            ConnectionString = "host=127.0.0.1;port=9000;user=default;database=default",
        };

    /// <summary>相对路径 → 有版本时拼到安装根；无版本返回相对模板路径。</summary>
    private static string Resolve(SoftInstalled? version, string rel)
        => version?.InstallPath is { Length: > 0 } root
            ? Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))
            : rel;
}