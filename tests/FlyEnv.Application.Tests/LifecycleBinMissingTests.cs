using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 「可执行文件不存在」门禁（LifecycleCoordinator 3-pre）。
/// </summary>
/// <remarks>
/// <para>为什么这条值得单独测：商店全量遍历在 CI 上跑出过一批
/// <c>An error occurred trying to start process '.../apache/2.4.71/bin/httpd.exe'</c>——
/// 既没说缺的是哪个文件（错误里其实有，但埋在 Process.Start 的套话里），
/// 也没说**实际有什么**。而包内布局（<c>Apache24/</c>、<c>bun-windows-x64/</c>）
/// 与档案 binLayout 不一致正是这类失败的唯一成因。</para>
/// <para>所以判据是两条：① 拦在启动之前（不产生"启动了但立刻没了"的假象）；
/// ② 错误消息里必须有实际布局——没有它，修一个模块就要重新下载几十 MB 才能查明真相。</para>
/// </remarks>
public partial class LifecycleCoordinatorTests
{
    [Fact(DisplayName = "可执行文件不存在 → Fail(binMissing)，且错误里带出安装目录的实际布局")]
    public async Task Start_BinMissing_ReportsActualLayout()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            await fx.RegisterInstalledAsync("nginx", "1.26.2");

            // Given:包内布局与档案不一致——可执行文件实际在包裹目录里（apache 的 Apache24/、
            // bun 的 bun-windows-x64/ 都是这个形态），而 binLayout 指向 {root}/...
            var expectedBin = OperatingSystem.IsWindows()
                ? Path.Combine(fx.Root, "modules", "nginx", "1.26.2", "nginx.exe")
                : Path.Combine(fx.Root, "modules", "nginx", "1.26.2", "sbin", "nginx");
            File.Delete(expectedBin);
            var actualBin = Path.Combine(fx.Root, "modules", "nginx", "1.26.2", "nginx-1.26.2", "nginx.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(actualBin)!);
            await File.WriteAllTextAsync(actualBin, string.Empty);

            // When
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // Then:拦在拉起进程之前，且错误本身就能定位问题
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.binMissing");
            result.Error!.Message.Should().Contain("nginx-1.26.2/nginx.exe", "错误里要带出实际布局，否则无从判断 binLayout 该怎么改");
            fx.Executor.SpawnCount.Should().Be(0, "缺可执行文件时不该拉起任何进程");
        }
        finally { await fx.DisposeAsync(); }
    }

    [Fact(DisplayName = "binLayout 通配符：多版本并存时取字典序最小，且不整树收集匹配")]
    public void RenderExisting_Wildcard_PicksSmallestMatch()
    {
        // 现实形态：ruby/python 的发布物把可执行文件放在带版本号的包裹目录里，
        // 档案只能写 {root}/*/bin/ruby.exe。装了多个版本时，选择结果必须确定。
        var root = Path.Combine(Path.GetTempPath(), "flyenv-bindir-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var dir in new[] { "ruby-3.4.7-x64", "ruby-3.4.10-x64" })
            {
                Directory.CreateDirectory(Path.Combine(root, dir, "bin"));
                File.WriteAllText(Path.Combine(root, dir, "bin", "ruby.exe"), string.Empty);
            }

            ServiceBinPath.RenderExisting(root, new[] { "{root}/*/bin/ruby.exe" })
                .Should().Be(Path.Combine(root, "ruby-3.4.10-x64", "bin", "ruby.exe"),
                    "多版本并存时取字典序最小，不受文件系统枚举顺序影响");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
