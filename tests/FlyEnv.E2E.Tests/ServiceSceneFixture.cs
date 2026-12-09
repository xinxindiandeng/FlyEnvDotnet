using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 单服务真链路场景的公共装配：建隔离运行目录 → 装**真实包** → 起真实进程 → 等就绪 → 收尾。
/// </summary>
/// <remarks>
/// 为什么抽这一层：每个类别要证明的是"这个服务真的在提供服务"，而装配动作
/// （fetch → install → start → 等 → stop → 删目录）在十几个场景里完全相同。
/// 把它们抄十几遍的结果是——改一处超时、改一处诊断格式，要动十几个文件，
/// 漏一个就出现"同一个 bug 只在某个类别复现"的假象。
/// <para>
/// 子类只负责两件事：声明 <see cref="Module"/> / <see cref="SceneName"/>，
/// 以及实现 <see cref="WaitReadyAsync"/> —— 也就是"怎样才算这个服务真的在干活"。
/// 这个判据必须落在**外部可观测事实**上（HTTP 正文、协议应答、SQL 行数据），
/// 不能是"进程还在"或"命令返回 0"。
/// </para>
/// <para>
/// 生命周期用 <see cref="IAsyncLifetime"/> + <c>IClassFixture&lt;T&gt;</c> 挂在测试类上：
/// 一个场景只装一次、起一次，多条断言共享同一个实例。
/// ⚠ 若某个类需要"每条用例都重来"（例如用例之间会互相破坏共享状态），
/// 不要继承本类——那属于另一个场景，应另起一个类并显式说明原因。
/// </para>
/// </remarks>
public abstract class ServiceSceneFixture : IAsyncLifetime
{
    /// <summary>被测模块标识（与 <c>[ServiceModule]</c> 声明一致）。</summary>
    protected abstract string Module { get; }

    /// <summary>场景名：决定隔离运行目录与证据目录（全局唯一，重名会互删目录）。</summary>
    protected abstract string SceneName { get; }

    /// <summary>启动命令的整体超时。首次初始化数据目录的服务（postgres/mysql）要给足。</summary>
    protected virtual TimeSpan StartTimeout => TimeSpan.FromMinutes(8);

    /// <summary>启动后等待"真的能服务"的上限。</summary>
    protected virtual TimeSpan ReadyTimeout => TimeSpan.FromMinutes(3);

    /// <summary>
    /// 是否在 Initialize 里启动服务。默认 true；
    /// 生命周期类用例（要自己验证"装→起→停→卸"）设为 false，由用例自己调 <see cref="StartAsync"/>。
    /// </summary>
    protected virtual bool StartOnInitialize => true;

    /// <summary>隔离运行目录（产品的一切状态都落在这里）。</summary>
    public string RunPath { get; private set; } = string.Empty;

    /// <summary>本次安装的版本（来自真实源的"最新"）。</summary>
    public string Version { get; private set; } = string.Empty;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        RunPath = E2eEnvironment.CreateRunPath(SceneName);

        var versions = await FlyEnvCli.FetchVersionsAsync(RunPath, Module).ConfigureAwait(false);
        versions.Should().NotBeEmpty(
            $"{Module} 在真实源里必须有 Windows 构建；一个版本都没有说明源数据缺失或接口不可用，" +
            "此时这条用例既证明不了产品也证明不了服务");

        Version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(RunPath, Module, Version).ConfigureAwait(false);

        // 安装产物的存在性是"装成功"的唯一硬证据：索引里写着已安装、磁盘上却是空的，
        // 后面所有断言都会以难以理解的方式失败。
        await OnInstalledAsync().ConfigureAwait(false);

        if (StartOnInitialize)
            await StartAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 安装完成后的场景准备（写配置、建站点、准备待访问的数据）。
    /// </summary>
    /// <returns>异步任务。</returns>
    protected virtual Task OnInstalledAsync() => Task.CompletedTask;

    /// <summary>
    /// "这个服务真的在提供服务"的判据。由子类用协议级观测实现（HTTP / SQL / RESP / SMTP）。
    /// </summary>
    /// <returns>异步任务；不满足时直接抛断言失败。</returns>
    protected abstract Task WaitReadyAsync();

    /// <summary>启动服务并等到就绪。</summary>
    /// <returns>异步任务。</returns>
    protected async Task StartAsync()
    {
        var start = await Cli(StartTimeout, "service", "start", Module, Version).ConfigureAwait(false);
        start.EnsureSuccess(
            $"启动 {Module} {Version}",
            // 失败才去取证：成功时多跑一遍诊断纯属浪费。
            start.ExitCode == 0 ? null : await DiagnoseAsync().ConfigureAwait(false));

        // 就绪等待失败时**也要**带上旁证。理由：这一层最常见的失败是"进程在、端口不监听"，
        // 它与"启动命令直接失败"是两种完全不同的病，而前者的子进程输出会被执行器丢弃
        // （stdout 只排空不留存，stderr 只在秒退时进错误消息）——
        // 没有旁证，注解里就只剩一句"在 180s 内没有响应"，分不清是崩了、卡在初始化、
        // 还是端口压根没被解析对。实测代价：meilisearch 在 CI 上就是这样红的。
        try
        {
            await WaitReadyAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var diag = await DiagnoseAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                $"{SceneName}：{Module} 的启动命令成功了，但它没有变成可用的服务。" + ex.Message +
                (string.IsNullOrWhiteSpace(diag) ? string.Empty : Environment.NewLine + "诊断：" + diag),
                ex);
        }
    }

    /// <summary>停止服务（不看退出码：用例可能已经把服务卸掉了）。</summary>
    /// <returns>异步任务。</returns>
    protected async Task StopAsync()
        => await Cli(TimeSpan.FromMinutes(3), "service", "stop", Module).ConfigureAwait(false);

    /// <summary>
    /// 停服再启动，并等到重新就绪。用于"重启后数据还在"这类持久化判据。
    /// </summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 停这一步要看退出码（与 <see cref="DisposeAsync"/> 里的尽力而为不同）：
    /// 重启判据的前提是"真的停过"，如果 stop 失败而 start 又"成功"，
    /// 测到的是同一个进程，那条断言就成了摆设。
    /// </remarks>
    public async Task RestartAsync()
    {
        var stop = await Cli(TimeSpan.FromMinutes(3), "service", "stop", Module).ConfigureAwait(false);
        stop.EnsureSuccess($"停止 {Module}（重启判据的前提）");
        await StartAsync().ConfigureAwait(false);
    }

    /// <summary>启动失败时的旁证（默认空；子类可覆写成"打印配置/日志尾巴"）。</summary>
    /// <returns>诊断文本。</returns>
    protected virtual Task<string?> DiagnoseAsync() => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(RunPath))
            return;

        await StopAsync().ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(RunPath, SceneName);
        E2eEnvironment.DeleteDirectory(RunPath);
    }

    /// <summary>跑一条 CLI 命令（工作目录固定为本场景运行目录）。</summary>
    /// <param name="timeout">超时。</param>
    /// <param name="args">参数。</param>
    /// <returns>调用结果。</returns>
    protected Task<CliResult> Cli(TimeSpan timeout, params string[] args)
        => FlyEnvCli.RunAsync(RunPath, timeout, args);

    /// <summary>在安装目录里找可执行文件（各模块包内布局不同，由子类给出文件名）。</summary>
    /// <param name="fileName">文件名（如 <c>psql.exe</c>）。</param>
    /// <returns>绝对路径；找不到时断言失败并列出实际布局。</returns>
    protected string FindExe(string fileName)
        => E2eEnvironment.FindModuleExecutable(RunPath, Module, fileName);

    /// <summary>
    /// 安装解压目录（即 <c>modules/&lt;module&gt;/&lt;version&gt;</c>）。
    /// </summary>
    /// <returns>绝对路径。</returns>
    /// <remarks>
    /// 必须带版本层：<c>PackageManager</c> 的解压目录就是 <c>modules/&lt;flag&gt;/&lt;version&gt;</c>，
    /// 少了版本层会写到 <c>modules/&lt;module&gt;/</c> 这个"容器"目录里——
    /// 而服务的 <c>{root}</c> 指向版本目录，于是"写了配置但服务读不到"。
    /// 实测代价：caddy 用回了 Preparer 生成的 80 端口配置（起不来），
    /// tomcat 的 webapps/ROOT 写到了 Tomcat 根本不会扫描的地方（返回默认欢迎页）。
    /// </remarks>
    protected string ModuleRoot()
    {
        var modules = Path.Combine(RunPath, "modules", Module);
        if (string.IsNullOrEmpty(Version))
            return modules;

        var versionDir = Path.Combine(modules, Version);
        if (Directory.Exists(versionDir))
            return versionDir;

        // 兜底：版本目录名可能被规范化过（如 19.0 → 19.0.0），取唯一的一级子目录。
        if (!Directory.Exists(modules))
            return modules;

        var dirs = Directory.GetDirectories(modules);
        return dirs.Length == 1 ? dirs[0] : modules;
    }

    /// <summary>拼本机 URL。</summary>
    /// <param name="port">端口。</param>
    /// <param name="path">路径（以 / 开头）。</param>
    /// <returns>完整 URL。</returns>
    protected static string LocalUrl(int port, string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}{path}");

    /// <summary>等待端口可连接（TCP 服务用），失败时带场景名。</summary>
    /// <param name="port">端口。</param>
    /// <param name="timeout">超时。</param>
    /// <returns>异步任务。</returns>
    protected async Task WaitForPortAsync(int port, TimeSpan? timeout = null)
    {
        var listening = await E2eEnvironment.WaitForPortAsync(port, timeout ?? ReadyTimeout).ConfigureAwait(false);
        listening.Should().BeTrue(
            $"{Module} 必须监听 {port.ToString(CultureInfo.InvariantCulture)}（{SceneName} 场景）");
    }

    /// <summary>等待 HTTP 有响应（任意状态码），失败时带场景名。</summary>
    /// <param name="url">URL。</param>
    /// <param name="timeout">超时。</param>
    /// <returns>探测结果。</returns>
    protected async Task<HttpProbe> WaitForHttpAsync(string url, TimeSpan? timeout = null)
    {
        try
        {
            return await E2eEnvironment.WaitForHttpAsync(url, string.Empty, timeout ?? ReadyTimeout)
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"{SceneName} 场景：{ex.Message}", ex);
        }
    }
}
