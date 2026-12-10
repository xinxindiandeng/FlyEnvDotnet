using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 「上游没有 Windows 构建」的模块：网络隧道（frps / frpc / cloudflared）、
/// FTP（pureftpd / ftpsrv）、DNS（adguardhome）、容器运行时（docker / podman），
/// 以及语言运行时里的 dotnet。
/// </summary>
/// <remarks>
/// 这些分类的真实全链路**当前跑不了**：<c>pkg fetch</c> 对它们返回 0 个版本，
/// 也就是说 one-env 源里没有 Windows 构建。缺的是**包源数据**，不是产品代码。
/// <para>
/// 不能因为"没有包"就不测——那会让"源缺数据"与"产品把缺数据当成成功"混在一起，
/// 后者是真正危险的：用户点了安装，界面说成功，磁盘上什么都没有。
/// 所以这里的判据是**诚实性**：
/// ① 查询如实返回"没有任何可下载项"（输出里一个 URL 都没有）；
/// ② 安装失败时必须返回非 0 退出码（否则脚本与 CI 无法据此判断）；
/// ③ 启动失败时必须点名模块与版本，且**不能偷偷拉起进程**。
/// </para>
/// <para>
/// DNS 这一类的代表为什么是 adguardhome 而不是 numa：numa 在源里**有** 23 个 Windows 版本，
/// 但档案声明了 <c>skipSmokeStart</c>（裸启动需要先有配置/交互，无法无人值守起服务），
/// 拿它做真链路只会得到"红在环境"的噪声。adguardhome 是同一分类里**确实没有** Windows 构建的那个，
/// 用它来断言"这一类的上游缺口是真实存在的"才是诚实的那条判据。
/// </para>
/// <para>
/// 一旦上游收录了这些模块的 Windows 构建，这几条用例会立刻从"诚实判据"变成"前提不再成立"而红——
/// 那正是该把真实全链路（装→起→协议交互）补上的信号，套用同目录下其他类别的模板即可。
/// </para>
/// <para>
/// python / dotnet 单独说明：它们所在的 Language 分类**已经有**真实全链路（node / java / go / php），
/// 所以这两条不是"整个分类降级"，而是补上"这个分类里这两个模块装不了"的事实。
/// 尤其 dotnet 值得记一笔：本项目的 <c>DotNetModule</c> 走 OneEnv 源（<c>app=dotnet</c>），
/// 而 OneEnv 没有 Windows 包——原版是从微软 releases-index.json 抓的。
/// 这条用例红了就等于"OneEnv 补上了 dotnet 的 Windows 包"，那时应换成真实全链路。
/// </para>
/// <para>
/// ⚠ python **不在这里**：它上游有 116 个 Windows 版本，判据「输出里没有任何 URL」对它直接是假的
/// （实测就是这条断言把 e2e 弄红了一次）。python 的病不是"没有包"，而是"包是 <c>.exe</c> 安装器、
/// 解压层只会把它原样拷进来"，所以它的判据在
/// <see cref="PythonInstallerOnlyE2eTests"/> 里，断言的是"装不出运行时且产品如实失败"。
/// </para>
/// </remarks>
public sealed class UnavailableUpstreamE2eTests
{
    /// <summary>网络隧道：frps / frpc / cloudflared 均无 Windows 构建。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task TunnelModules_HaveNoWindowsBuild_AndProductReportsItHonestly()
    {
        await AssertNoBuildAsync("tunnel", ["frps", "frpc", "cloudflared"]).ConfigureAwait(false);
    }

    /// <summary>FTP：pureftpd / ftpsrv 均无 Windows 构建。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task FtpModules_HaveNoWindowsBuild_AndProductReportsItHonestly()
    {
        await AssertNoBuildAsync("ftp", ["pureftpd", "ftpsrv"]).ConfigureAwait(false);
    }

    /// <summary>DNS：adguardhome 无 Windows 构建（numa 有构建但无法无人值守启动）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DnsModules_HaveNoWindowsBuild_AndProductReportsItHonestly()
    {
        await AssertNoBuildAsync("dns", ["adguardhome"]).ConfigureAwait(false);
    }

    /// <summary>容器运行时：docker / podman 均无 Windows 构建。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ContainerRuntimeModules_HaveNoWindowsBuild_AndProductReportsItHonestly()
    {
        await AssertNoBuildAsync("container", ["docker", "podman"]).ConfigureAwait(false);
    }

    /// <summary>语言运行时：dotnet 在源里没有 Windows 构建。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DotNet_HasNoWindowsBuild_AndProductReportsItHonestly()
    {
        await AssertNoBuildAsync("lang-no-build", ["dotnet"]).ConfigureAwait(false);
    }

    // 对每个模块依次验证"查询空 → 安装失败 → 启动失败且不留进程"。
    private static async Task AssertNoBuildAsync(string scene, string[] modules)
    {
        var runPath = E2eEnvironment.CreateRunPath("upstream-" + scene);
        try
        {
            foreach (var module in modules)
            {
                // ① 查询：退出码 0（查询本身成功），但一个下载 URL 都没有。
                //    断言"不含 https://"而不是断言某句中文文案：文案会随本地化变，
                //    而"有没有可下载项"是这个模块在这个平台上能否安装的唯一事实。
                var fetch = await FlyEnvCli.RunAsync(
                    runPath, TimeSpan.FromMinutes(2), "pkg", "fetch", module).ConfigureAwait(false);
                fetch.EnsureSuccess($"查询 {module} 的在线版本");
                fetch.StdOut.Should().NotContain(
                    "https://",
                    $"{module} 在 Windows 上不该有可下载项；一旦有了，说明上游已收录构建，" +
                    "这条诚实判据应换成真实全链路。实际输出：" + Brief(fetch));

                // ② 安装：必须非 0。返回 0 会让"装了个不存在的东西"看起来成功。
                var install = await FlyEnvCli.RunAsync(
                    runPath, TimeSpan.FromMinutes(2), "pkg", "install", module, "1.0.0").ConfigureAwait(false);
                install.ExitCode.Should().NotBe(
                    0, $"{module} 没有可装版本时安装必须失败（否则脚本无法判断成败）；实际输出：" + Brief(install));
                install.All.Should().Contain(
                    module, "失败信息必须点名是哪个模块，否则用户不知道该换哪个源：" + Brief(install));

                // ③ 启动：必须非 0、点名版本，且不能留下进程。
                var start = await FlyEnvCli.RunAsync(
                    runPath, TimeSpan.FromMinutes(2), "service", "start", module, "1.0.0").ConfigureAwait(false);
                start.ExitCode.Should().NotBe(0, $"未安装的 {module} 不能启动成功；实际输出：" + Brief(start));
                start.All.Should().Contain(
                    "1.0.0", "失败信息要点名版本：" + Brief(start));
                start.All.Should().NotContain(
                    "pid=", "启动失败时不能有进程被偷偷拉起：" + Brief(start));
            }
        }
        finally
        {
            E2eEnvironment.DeleteDirectory(runPath);
        }
    }

    // 失败信息里先压掉 \r 刷屏再截断，避免真正的错误被挤出长度上限。
    private static string Brief(CliResult result)
        => CliResult.Clip(CliResult.Squeeze(result.All));
}
