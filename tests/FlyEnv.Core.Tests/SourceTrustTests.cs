using FlyEnv.Core.ExtensionContracts;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// 来源可信度判定契约（P0 无 OS 沙箱，受信边界由来源信任补偿）。
/// 内置源（builtin.）受信，安装前免确认；自定义源不受信，需 UI 确认。
/// </summary>
public class SourceTrustTests
{
    [Theory]
    [InlineData("builtin.one-env", true, false)]
    [InlineData("BUILTIN.ONE-ENV", true, false)]     // 前缀匹配大小写不敏感
    [InlineData("local.test", false, true)]           // 自定义 LocalDir 源
    [InlineData("", false, true)]                     // 空标识保守按不受信
    [InlineData(null, false, true)]                   // null 保守按不受信
    public void Classifies_SourceId(string? sourceId, bool trusted, bool needsConfirm)
    {
        Assert.Equal(trusted, SourceTrust.IsTrusted(sourceId));
        Assert.Equal(needsConfirm, SourceTrust.RequiresUntrustedConfirm(sourceId));
    }
}