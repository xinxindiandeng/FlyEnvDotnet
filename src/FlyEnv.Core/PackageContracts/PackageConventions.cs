namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 软件包领域约定字典（集中维护，避免散落硬编码，编程规范：单一事实源）。
/// 源标识前缀、索引文件名等跨层共用常量统一于此，基础设施/应用/UI/CLI 同源引用。
/// </summary>
public static class PackageConventions
{
    /// <summary>内置源标识前缀（注册表按此前缀识别内置源并优先解析）。</summary>
    public const string SourceIdPrefixBuiltin = "builtin.";

    /// <summary>自定义源标识前缀（不受信，安装前需用户确认；不得冒充 builtin.）。</summary>
    public const string SourceIdPrefixCustom = "custom.";

    /// <summary>包索引文件名（PackageIndex 原子存储，I10；AOT 安全 JSON）。</summary>
    public const string IndexFileName = "packages.index.json";

    /// <summary>
    /// phpMyAdmin 的包名（**不是模块**：上游 FlyEnv 把它做成 MySQL 工具栏的一键建站）。
    /// 包源、UI 扩展页、CLI 三处都按这个名字定位，故集中于此。
    /// </summary>
    public const string PhpMyAdminPackage = "phpmyadmin";
}
