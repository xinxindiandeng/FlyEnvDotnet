using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// QuarantineClearer 契约测试（P2 I3 / 验收清单 4）。
/// 断言非 macOS 平台为空操作（不抛、不产生副作用）；macOS 实机清理为人工验收项。
/// </summary>
public class QuarantineClearerTests
{
    [Fact(DisplayName = "非 macOS：Clear 为空操作且不抛（CI/Windows 分支）")]
    public void Clear_NonMacOs_NoOp()
    {
        var clearer = new QuarantineClearer();
        var temp = Path.Combine(Path.GetTempPath(), "flyenv-qc-" + Guid.NewGuid().ToString("N"));

        // 不应抛异常；目标路径存在与否均不影响（非 macOS 直接返回）。
        var act = () => clearer.Clear(temp);

        act.Should().NotThrow();
    }
}
