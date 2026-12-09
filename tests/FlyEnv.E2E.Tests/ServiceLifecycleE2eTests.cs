using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 服务全生命周期真链路：装 → 起 → 真的在服务 → 停 → 卸 → 再起报未安装。
/// </summary>
/// <remarks>
/// 与既有三个 Web 场景的分工（避免重复下载同一份 nginx，也避免重复断言同一件事）：
/// <list type="bullet">
///   <item><c>WebServerE2eTests</c>：起好之后"服务得对不对"（正文来源、点文件拦截、缓存头、站点日志）。</item>
///   <item><c>WebServerLifecycleE2eTests</c>：站点配置改动是否生效（改端口、删站点）。</item>
///   <item><b>本类</b>：用户真正会走的那条命令链，且每一步都用**外部可观测事实**收尾——
///         "卸载干净了"不看退出码，看目录在不在、端口还通不通、还能不能再起来。</item>
/// </list>
/// <para>
/// 为什么偏偏要这一条：其余用例都是"装配好之后测行为"，卸载这条路径在 CI 里从来没有被
/// 真实走过一遍。而它恰好是上一版最假的地方——<c>pkg remove</c> 只删索引、不动磁盘，
/// 用户看到"已移除"但几百 MB 还在、模块页仍判"已安装"。
/// </para>
/// <para>
/// 为什么用 nginx：它是唯一"能装、能起、还能用一次 HTTP 请求证明在干活"的轻量模块
/// （php-fpm 没有 HTTP 面、mysql 要额外建库、phpmyadmin 依赖前两者）。
/// </para>
/// </remarks>
public sealed class ServiceLifecycleE2eTests : IAsyncLifetime
{
    private const string Module = "nginx";
    private const string Domain = "e2e-svc.test";

    // 停服后端口释放可能滞后（子进程收尾 + TIME_WAIT），给足但有限：
    // 给不够会红在"偶发"上，给太宽会把"真的没停"拖成一条慢用例。
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(60);

    private string _runPath = string.Empty;
    private string _siteRoot = string.Empty;
    private string _version = string.Empty;
    private string _token = string.Empty;
    private int _port;

    /// <summary>装 nginx、建一个站点，但**不启动**——启动属于被测链路本身。</summary>
    /// <returns>异步任务。</returns>
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        _runPath = E2eEnvironment.CreateRunPath("svc-life");
        var versions = await FlyEnvCli.FetchVersionsAsync(_runPath, Module).ConfigureAwait(false);
        _version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(_runPath, Module, _version).ConfigureAwait(false);

        // 随机标记：证明最后那个 200 是我们这份文件，而不是 nginx 的默认页。
        _token = "flyenv-svc-" + Guid.NewGuid().ToString("N");
        _siteRoot = Path.Combine(_runPath, "www", "svc");
        Directory.CreateDirectory(_siteRoot);
        await File.WriteAllTextAsync(
            Path.Combine(_siteRoot, "index.html"),
            $"<!doctype html><meta charset=\"utf-8\"><h1>{_token}</h1>", Encoding.UTF8).ConfigureAwait(false);

        _port = E2eEnvironment.FreePort();
        var create = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2),
            "site", "create", Domain, "--root", _siteRoot, "--port",
            _port.ToString(CultureInfo.InvariantCulture), "--skip-hosts").ConfigureAwait(false);
        create.EnsureSuccess($"建站 {Domain}");
    }

    /// <summary>收尾：尽力停服、留证据、删运行目录（卸载成功后停服会失败，属预期）。</summary>
    /// <returns>异步任务。</returns>
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(_runPath))
            return;

        // 不看退出码：用例可能在"已卸载"之后失败，此时停服必然报未安装。
        await FlyEnvCli.RunAsync(_runPath, TimeSpan.FromMinutes(2), "service", "stop", Module).ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(_runPath, "svc-life");
        E2eEnvironment.DeleteDirectory(_runPath);
    }

    /// <summary>
    /// 装 → 起 → 服务 → 停 → 卸 → 再起：每一步都以磁盘/端口/HTTP 的事实为准。
    /// </summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task Install_Start_Serve_Stop_Uninstall_ThenStartReportsNotInstalled()
    {
        // ① 安装产物落盘：索引里写着"已安装"不算证据，得能看见文件。
        var moduleRoot = Path.Combine(_runPath, "modules", Module);
        Directory.Exists(moduleRoot).Should().BeTrue($"安装后必须存在解压目录：{moduleRoot}");
        var exe = E2eEnvironment.FindModuleExecutable(_runPath, Module, "nginx.exe");
        File.Exists(exe).Should().BeTrue($"安装后必须存在可执行文件：{exe}");

        // ② 启动：CLI 报出来的 PID 必须是真活着的进程（不是"打印了 pid 就退出"）。
        var start = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(3), "service", "start", Module, _version).ConfigureAwait(false);
        start.EnsureSuccess($"启动 {Module} {_version}");

        var pid = ParsePid(start.StdOut);
        pid.Should().BeGreaterThan(0, "启动输出里必须带 pid；实际输出：" + Brief(start));
        IsAlive(pid).Should().BeTrue($"pid={pid.ToString(CultureInfo.InvariantCulture)} 应当仍在运行");

        // ③ 真的在服务：从外部取回我们自己写的那份 HTML。
        //    这一条把"端口在听"升级成"这个进程在按站点配置提供内容"。
        var page = await E2eEnvironment
            .WaitForHttpAsync(Url("/"), Domain, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        page.Status.Should().Be(200, "站点必须能服务；正文：" + CliResult.Clip(page.Body));
        page.Body.Should().Contain(
            _token, "首页必须来自我们写的 index.html —— 端口在听不等于服务的是这个目录");

        // ④ 停止：端口必须真的释放（用户能观测到的"停了"就是这个）。
        var stop = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2), "service", "stop", Module).ConfigureAwait(false);
        stop.EnsureSuccess($"停止 {Module}");

        (await WaitForPortClosedAsync(_port, StopTimeout).ConfigureAwait(false))
            .Should().BeTrue($"停止后 {_port.ToString(CultureInfo.InvariantCulture)} 必须在 {StopTimeout.TotalSeconds:0}s 内释放");

        // ⑤ 卸载：解压目录必须消失。旧版只删索引，这一条会当场红——正是它要防的回归。
        var remove = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2), "pkg", "remove", Module, _version).ConfigureAwait(false);
        remove.EnsureSuccess($"卸载 {Module} {_version}");

        Directory.Exists(moduleRoot).Should().BeFalse(
            $"卸载必须真的删掉解压目录（留着就是磁盘泄漏 + 仍被判为已安装）：{moduleRoot}");

        var list = await FlyEnvCli.RunAsync(_runPath, TimeSpan.FromMinutes(1), "pkg", "list").ConfigureAwait(false);
        list.EnsureSuccess("列出已登记包");
        list.StdOut.Should().NotContain(_version, "索引里不该再有这条记录；实际输出：" + Brief(list));

        // ⑥ 再启动：必须如实失败（未安装），且**不能偷偷拉起进程**。
        var again = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2), "service", "start", Module, _version).ConfigureAwait(false);
        again.ExitCode.Should().NotBe(
            0, "已卸载的版本不能再起来，否则「卸载」只是个显示效果；实际输出：" + Brief(again));
        again.All.Should().Contain(
            _version, "失败信息要点名是哪个版本没装（否则用户不知道该重装什么）；实际输出：" + Brief(again));

        // 观察窗口：断言"没起来"必须有窗口，否则在进程来得及 bind 之前就通过，等于什么都没验。
        (await PortStaysClosedAsync(_port, TimeSpan.FromSeconds(3)).ConfigureAwait(false))
            .Should().BeTrue($"启动失败时不能有进程偷偷占用 {_port.ToString(CultureInfo.InvariantCulture)}");
    }

    // 失败信息里必须能看见"到底哪一步说了什么"：先压掉 \r 刷屏再截断，
    // 否则几百个同值百分比会把真正的错误挤出长度上限（实测踩过）。
    private static string Brief(CliResult result) => CliResult.Clip(CliResult.Squeeze(result.All));

    /// <summary>拼本站 URL。</summary>
    /// <param name="path">路径。</param>
    /// <returns>完整 URL。</returns>
    private string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_port}{path}");

    // 从"…已启动（pid=1234）"里取 PID。只认 ASCII 的 "pid=" 前缀，
    // 不解析中文文案：本地化改了不该让这条用例跟着改。
    private static int ParsePid(string output)
    {
        const string Marker = "pid=";
        var at = output.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0)
            return 0;

        var start = at + Marker.Length;
        var end = start;
        while (end < output.Length && char.IsAsciiDigit(output[end]))
            end++;

        return end > start && int.TryParse(output.AsSpan(start, end - start), out var pid) ? pid : 0;
    }

    // 进程是否还活着：已退出/不存在都算 false（Pid 复用在这里不构成风险——窗口只有几秒）。
    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // 端口是否接受连接：本机 loopback 被拒是立刻返回的，不需要额外超时控制。
    private static bool Accepts(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    // 等端口关闭：停服后子进程收尾有先后，一次探测就断言会偶发假红。
    private static async Task<bool> WaitForPortClosedAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!Accepts(port))
                return true;
            await Task.Delay(200).ConfigureAwait(false);
        }
        return !Accepts(port);
    }

    // 在一个窗口内持续确认端口**始终**不接受连接：断言"没起来"只能这样证。
    private static async Task<bool> PortStaysClosedAsync(int port, TimeSpan window)
    {
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            if (Accepts(port))
                return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
        return !Accepts(port);
    }
}
