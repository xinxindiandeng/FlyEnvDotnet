using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 真实 IO 密集测试集合（禁并行）：PackageManagerViewModelTests 与其他集合并行时，
/// 同卷 Temp 大量建删目录可能令 LocalDir 目录枚举瞬时失败（异常被 FetchVersions 吞为空列表）→ 串行隔离。
/// </summary>
[CollectionDefinition("package-manager-serial", DisableParallelization = true)]
public sealed class PackageManagerSerialCollection
{
}
