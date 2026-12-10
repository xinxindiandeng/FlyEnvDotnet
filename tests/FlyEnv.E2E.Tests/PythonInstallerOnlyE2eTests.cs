namespace FlyEnv.E2ETests;

/// <summary>
/// Python：上游**有** 116 个 Windows 版本，但每一个都是 <c>.exe</c> 安装器，不是压缩包。
/// 这条用例验证的是「装不出运行时时产品会不会假装装好了」。
/// </summary>
/// <remarks>
/// 为什么它不能算「上游没有构建」：<c>pkg fetch python</c> 返回 116 个版本、每个都带下载地址，
/// 判据「输出里一个 <c>https://</c> 都没有」当场就是假的。把它留在
/// <see cref="UnavailableUpstreamE2eTests"/> 里只会得到一条假绿——它测的是另一个前提。
/// <para>
/// 真正的缺陷链是这样的：<c>SafeArchiveExtractor</c> 按**魔数**分派，<c>.exe</c> 的 <c>MZ</c>
/// 头被归入「单文件可执行包」，于是安装器被**原样拷进**安装目录，而不是被解包成运行时。
/// 档案声明的 <c>binLayout</c> 是 <c>{root}/python.exe</c>，磁盘上却是
/// <c>python-3.15.3-amd64.exe</c>，所以启动必然失败。
/// </para>
/// <para>
/// 因此这里的判据分两段，且都是外部可观测事实：
/// ① **上游形态**——每个下载项都以 <c>.exe</c> 结尾。上游一旦改发 zip/tar.gz，这条立刻红，
///    那正是「该换成真实全链路（装→跑代码→取回计算结果）」的信号；
/// ② **产品后果**——装完之后 <c>python.exe</c> 这个声明入口**不存在**，且启动如实失败、
///    点名模块、不留进程。只要产品有一天开始对 python 报「启动成功」，②就红。
/// </para>
/// <para>
/// 为什么先 <c>EnsureSuccess</c> 判安装成功：不判的话，「装出来的目录里没有 python.exe」
/// 会因为没有安装目录而**白捡一个绿**——产品彻底坏掉时这条测试照样通过，等于没测。
/// </para>
/// </remarks>
public sealed class PythonInstallerOnlyE2eTests
{
    /// <summary>装 python 的最长等待：单个 25 MB 安装器，给足超时而不是给足重试。</summary>
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(15);

    /// <summary>上游只发安装器 → 产品装不出运行时 → 启动必须如实失败。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ExeInstallerIsNotARuntime_AndProductFailsHonestly()
    {
        var runPath = E2eEnvironment.CreateRunPath("lang-python");
        try
        {
            // ① 上游形态：所有下载项都是安装器。
            var fetch = await FlyEnvCli
                .RunAsync(runPath, TimeSpan.FromMinutes(3), "pkg", "fetch", "python").ConfigureAwait(false);
            fetch.EnsureSuccess("查询 python 的在线版本");

            var downloadLines = fetch.StdOut
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Contains("https://", StringComparison.Ordinal))
                .ToList();

            downloadLines.Should().NotBeEmpty(
                "python 在真实源里必须有 Windows 下载项（实测 116 个版本）；" +
                "一个都没有说明源不可达或包名写错了，此时这条用例证明不了任何事");

            downloadLines
                .Where(line => !line.Contains(".exe", StringComparison.Ordinal))
                .Should()
                .BeEmpty(
                    "python 的每个 Windows 包都应是 .exe 安装器；出现非 .exe 的下载项说明上游改发压缩包了，" +
                    "这条诚实判据应立刻换成真实全链路（装 → 跑一段代码 → 取回计算结果）。" +
                    "实际输出：" + CliResult.Clip(fetch.StdOut, 800));

            // ② 装：产品接受这个包（PE 头被当成单文件可执行包，安装器原样落盘）。
            var version = FlyEnvCli.PickLatest(
                await FlyEnvCli.FetchVersionsAsync(runPath, "python").ConfigureAwait(false));
            var install = await FlyEnvCli
                .RunAsync(runPath, InstallTimeout, "pkg", "install", "python", version).ConfigureAwait(false);
            install.EnsureSuccess($"安装 python {version}");

            // ③ 后果一：档案声明的入口（{root}/python.exe）从未出现。
            var moduleRoot = ModuleRoot(runPath, "python", version);
            Directory.Exists(moduleRoot).Should().BeTrue(
                $"安装成功后必须落盘到 modules/python/{version}；实际不存在：{moduleRoot}");

            File.Exists(Path.Combine(moduleRoot, "python.exe")).Should().BeFalse(
                "安装器被原样拷进来，不会变成运行时——binLayout 声明的 python.exe 不该存在。" +
                "若它存在了，说明产品已经会执行 .exe 安装器，这条判据应换成真实全链路。实际布局：" +
                Layout(moduleRoot));

            // ④ 后果二：启动必须失败，且不能偷偷拉起进程。
            var start = await FlyEnvCli
                .RunAsync(runPath, TimeSpan.FromMinutes(2), "service", "start", "python", version)
                .ConfigureAwait(false);

            start.ExitCode.Should().NotBe(
                0, "没有运行时就不该启动成功（否则脚本与界面都无法判断成败）：" + CliResult.Clip(start.All, 600));
            start.All.Should().Contain(
                "python", "失败信息必须点名是哪个模块，否则用户不知道该去查哪份档案：" + CliResult.Clip(start.All, 400));
            start.All.Should().NotContain(
                "pid=", "启动失败时不能有进程被偷偷拉起：" + CliResult.Clip(start.All, 400));
        }
        finally
        {
            E2eEnvironment.DeleteDirectory(runPath);
        }
    }

    /// <summary>定位 <c>modules/&lt;module&gt;/&lt;version&gt;</c>（版本目录可能被规范化过）。</summary>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名。</param>
    /// <param name="version">版本。</param>
    /// <returns>绝对路径。</returns>
    private static string ModuleRoot(string runPath, string module, string version)
    {
        var modules = Path.Combine(runPath, "modules", module);
        var exact = Path.Combine(modules, version);
        if (Directory.Exists(exact))
            return exact;

        // 兜底：版本目录名可能被规范化过（3.15.3 → 3.15.3.0 之类），取唯一的一级子目录。
        if (!Directory.Exists(modules))
            return exact;

        var dirs = Directory.GetDirectories(modules);
        return dirs.Length == 1 ? dirs[0] : exact;
    }

    /// <summary>把目录内容拼成一行，失败信息里直接给出"实际是什么"。</summary>
    /// <param name="dir">目录。</param>
    /// <returns>形如 <c>python-3.15.3-amd64.exe (25,000,000 字节)</c> 的描述。</returns>
    private static string Layout(string dir)
    {
        if (!Directory.Exists(dir))
            return "(目录不存在)";

        var entries = Directory.EnumerateFileSystemEntries(dir)
            .Select(entry => Path.GetFileName(entry))
            .Order(StringComparer.Ordinal)
            .ToList();

        return entries.Count == 0 ? "(空目录)" : string.Join(", ", entries);
    }
}
