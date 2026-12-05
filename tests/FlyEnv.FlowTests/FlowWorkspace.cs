using System.Globalization;
using System.IO.Compression;
using System.Net.Sockets;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Notifications;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using Serilog;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程测试工作区：**真组件**装配 + 一次性临时运行目录。
///
/// 只替换两样东西：
/// ① 网络对端 → <see cref="MiniHttpServer"/>（本地回环，CI 无外网依赖）；
/// ② 被安装的产物 → 心跳夹具（<c>FlyEnv.HeartbeatFixture</c>，可观测"被调度"这一事实）。
/// 下载器、校验器、解压器、包索引、生命周期协调器、命令执行器全部是产品实现，
/// 所以这里的断言反映真实链路，而不是"桩和桩聊得来"。
/// </summary>
internal sealed class FlowWorkspace : IAsyncDisposable
{
    private readonly BackgroundTaskRegistry _registry;
    private readonly List<int> _spawnedPids = new();
    private readonly Dictionary<string, OnlineVersionItem> _catalogue = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModuleFlag> _catalogueFlags = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger _logger;
    private bool _disposed;

    /// <summary>构造工作区（临时根目录 + 全链路装配）。</summary>
    public FlowWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "flyenv-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);

        Paths = new PathConfiguration(Root);
        _logger = new LoggerConfiguration().MinimumLevel.Debug().CreateLogger();
        _registry = new BackgroundTaskRegistry();
        Events = new EventBus(_logger, _registry);
        Notifier = new UserNotifier(Paths, Events, _logger);

        // 内置源用桩源顶替：避免真实 OneEnv / phpMyAdmin 网络请求把用例变成"看网速"。
        Packages = PackageComposition.Build(
            Paths, Events, builtinSource: new StubSource("test.source", VersionsFor), notifier: Notifier);

        Profiles = new PlatformProfileIndex(Path.Combine(Root, "Profiles"));
        ShimsDir = Path.Combine(Root, "shims");

        EnvContributions = new EnvironmentContributionRegistry();
        Lifecycle = new LifecycleCoordinator(
            new KeyedLock(), Events, new CommandExecutionService(), Packages.Store, Profiles,
            EnvContributions, new RuntimeStore(Paths), Packages.Platform, _logger,
            ShimsDir,
            // 存活窗口/停止窗口压到很短：真进程几毫秒内就能确认，没必要每个用例白等 5 秒。
            livenessWindow: TimeSpan.FromMilliseconds(300),
            stopExitWindow: TimeSpan.FromSeconds(2),
            suspender: new ProcessSuspender(),
            notifier: Notifier);
    }

    /// <summary>临时运行根目录。</summary>
    public string Root { get; }

    /// <summary>路径配置（downloads/modules/runtime/logs 全在 Root 下）。</summary>
    public PathConfiguration Paths { get; }

    /// <summary>事件总线（断言领域事件用）。</summary>
    public IEventBus Events { get; }

    /// <summary>通知通道（断言"本地通知"用）。</summary>
    public UserNotifier Notifier { get; }

    /// <summary>包管理装配（管理器 + 索引 + 平台）。</summary>
    public PackageComposition Packages { get; }

    /// <summary>档案索引（每个测试模块各写一份 PlatformProfile.json）。</summary>
    public PlatformProfileIndex Profiles { get; }

    /// <summary>环境贡献注册表（隔离用例断言"只注入子进程"）。</summary>
    public EnvironmentContributionRegistry EnvContributions { get; }

    /// <summary>生命周期协调器（真执行器 + 真挂起实现）。</summary>
    public LifecycleCoordinator Lifecycle { get; }

    /// <summary>shim 目录。</summary>
    public string ShimsDir { get; }

    /// <summary>夹具可执行文件（由 ProjectReference 复制到测试输出目录）。</summary>
    public static string FixtureBinaryPath
    {
        get
        {
            foreach (var name in new[] { "FlyEnv.HeartbeatFixture.exe", "FlyEnv.HeartbeatFixture" })
            {
                var path = Path.Combine(AppContext.BaseDirectory, name);
                if (File.Exists(path))
                    return path;
            }
            throw new FileNotFoundException(
                "找不到心跳夹具 FlyEnv.HeartbeatFixture——请确认 tests/FlyEnv.HeartbeatFixture 已被构建并复制到测试输出目录");
        }
    }

    /// <summary>把夹具打进一个带 wrapper 目录的 zip（同时验证解压拍平）。</summary>
    /// <param name="version">版本号（决定 wrapper 目录名）。</param>
    /// <param name="paddingBytes">附加的填充字节数（把包撑大，保证下载进度能分多次上报）。</param>
    /// <remarks>
    /// 必须把夹具的**整套产物**（apphost + dll + runtimeconfig.json + deps.json）都打进去：
    /// 只放 .exe 时进程会在启动瞬间退出（apphost 找不到同名 dll/runtimeconfig），
    /// 而症状是「启动后立即退出」——看着像生命周期缺陷，其实是打包不完整。
    /// </remarks>
    public static byte[] BuildFixtureZip(string version, int paddingBytes = 0)
    {
        var binDir = Path.GetDirectoryName(FixtureBinaryPath)!;
        var binName = Path.GetFileName(FixtureBinaryPath);
        var baseName = Path.GetFileNameWithoutExtension(FixtureBinaryPath);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var wrapper = "hb-" + version;
            foreach (var file in Directory.GetFiles(binDir, baseName + ".*"))
            {
                // 只取夹具自己的产物（不把测试工程依赖一起打进去）。
                if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    && !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetFileName(file), binName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var entry = archive.CreateEntry(wrapper + "/" + Path.GetFileName(file), CompressionLevel.Fastest);
                using (var dst = entry.Open())
                using (var src = File.OpenRead(file))
                    src.CopyTo(dst);

                // Unix 上必须把可执行位写进 zip（高 16 位的 Unix mode）：真实的 Unix 包都带这个信息，
                // 不带的话解压出来是 0644，进程根本起不来——那测的就不是产品，而是"测试造了个坏包"。
                // 0x81ED = 0o100755（普通文件 + rwxr-xr-x）；C# 没有八进制字面量，所以写十六进制并注明。
                if (!OperatingSystem.IsWindows()
                    && string.Equals(Path.GetFileName(file), binName, StringComparison.OrdinalIgnoreCase))
                {
                    entry.ExternalAttributes = 0x81ED << 16;
                }
            }

            // 填充文件：让包体积 > 多个 80KB 读块，下载进度才会出现中间点。
            if (paddingBytes > 0)
            {
                var pad = archive.CreateEntry(wrapper + "/padding.bin", CompressionLevel.NoCompression);
                using var padStream = pad.Open();
                var buffer = new byte[Math.Min(paddingBytes, 64 * 1024)];
                Random.Shared.NextBytes(buffer);
                var written = 0;
                while (written < paddingBytes)
                {
                    var len = Math.Min(buffer.Length, paddingBytes - written);
                    padStream.Write(buffer, 0, len);
                    written += len;
                }
            }
        }
        return ms.ToArray();
    }

    /// <summary>登记一个可安装版本（URL 指向本地服务）。</summary>
    /// <param name="flag">模块。</param>
    /// <param name="version">版本号。</param>
    /// <param name="url">下载地址。</param>
    public OnlineVersionItem RegisterVersion(ModuleFlag flag, string version, string url)
    {
        var item = new OnlineVersionItem { Url = url, Version = version, SourceId = "test.source", MVersion = version };
        _catalogue[Key(flag, version)] = item;
        _catalogueFlags[Key(flag, version)] = flag;
        return item;
    }

    // 桩源按模块过滤：一个工作区里会有多个测试模块，不能把 A 的版本回答给 B。
    private IReadOnlyList<OnlineVersionItem> VersionsFor(ModuleFlag flag)
        => _catalogue
            .Where(kv => _catalogueFlags.TryGetValue(kv.Key, out var f) && f.Name == flag.Name)
            .Select(kv => kv.Value)
            .ToArray();

    /// <summary>写一份平台档案（win/linux/macos 三节齐全，bin 指向夹具）。</summary>
    /// <param name="flag">模块。</param>
    /// <param name="port">启动参数里的监听端口（0=不监听）。</param>
    public void WriteProfile(ModuleFlag flag, int port = 0)
    {
        var dir = Path.Combine(Root, "Profiles", flag.Name);
        Directory.CreateDirectory(dir);
        var json = ProfileJson(flag.Name, port);
        File.WriteAllText(Path.Combine(dir, "PlatformProfile.json"), json);
    }

    /// <summary>把已写的档案加载进索引（必须在 WriteProfile 之后调用）。</summary>
    public Task LoadProfilesAsync(CancellationToken ct) => Profiles.LoadAsync(ct);

    // 三平台节都写：校验器要求全平台节存在（真实模块同样如此），
    // 而 win/linux 的 apphost 文件名不同（.exe 后缀），所以按平台给不同的 binLayout。
    // 注意这里用 $$""" 原始插值串：{{...}} 才是插值，单个 { } 原样输出，
    // 所以 {root} 占位符不需要任何转义（这正是选 $$ 而不是 $"..." 的原因）。
    private static string ProfileJson(string app, int port)
    {
        var args = port > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"\"startArguments\": [\"--file\", \"{{root}}/heartbeat.txt\", \"--env-dump\", \"{{root}}/env.txt\", \"--listen\", \"{port}\"], \"ports\": [{port}],")
            : "\"startArguments\": [\"--file\", \"{root}/heartbeat.txt\", \"--env-dump\", \"{root}/env.txt\"],";

        return $$"""
        {
          "module": { "app": "{{app}}", "category": "Language", "displayName": "{{app}}" },
          "versionProbe": { "command": "{{app}}", "arguments": ["--version"], "regex": "(\\d+\\.\\d+\\.\\d+)" },
          "platforms": {
            "win": {
              "package": { "app": "{{app}}" },
              "binLayout": ["{root}/FlyEnv.HeartbeatFixture.exe"],
              "startTemplate": "run",
              {{args}}
              "stopMode": "kill"
            },
            "linux": {
              "package": { "app": "{{app}}", "libcVariants": ["glibc", "musl"] },
              "binLayout": ["{root}/FlyEnv.HeartbeatFixture"],
              "startTemplate": "run",
              {{args}}
              "stopMode": "kill"
            },
            "macos": {
              "package": { "app": "{{app}}" },
              "binLayout": ["{root}/FlyEnv.HeartbeatFixture"],
              "startTemplate": "run",
              {{args}}
              "stopMode": "kill"
            }
          }
        }
        """;
    }

    /// <summary>经真实 PackageManager 安装指定版本。</summary>
    public async Task<PackageInstallResult> InstallAsync(
        ModuleFlag flag, string version, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (!_catalogue.TryGetValue(Key(flag, version), out var item))
            throw new InvalidOperationException($"版本未登记：{flag.Name} {version}");

        return await Packages.Manager.InstallAsync(item, flag, Packages.Platform, progress, ct).ConfigureAwait(false);
    }

    /// <summary>启动服务并记录 PID（供 Dispose 兜底清理）。</summary>
    public async Task<OperationResult> StartAsync(ModuleFlag flag, string version, CancellationToken ct)
    {
        var result = await Lifecycle.StartAsync(flag, version, OperationSource.User, ct).ConfigureAwait(false);
        var runtime = Lifecycle.GetRuntimeState(flag);
        if (runtime is not null)
            lock (_spawnedPids) { _spawnedPids.Add(runtime.Pid); }
        return result;
    }

    // ---- 进程事实观测 ----

    /// <summary>取一个当前空闲的回环端口（用完即释放，测试内独占使用）。</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>某模块某版本的解压目录（与 PackageManager 同一路径规则）。</summary>
    public string ExtractDir(ModuleFlag flag, string version)
        => Path.Combine(Paths.ModulesDir, flag.Name, version);

    /// <summary>进程是否存活（OS 事实，不信任协调器登记）。</summary>
    public static bool IsAlive(int pid)
    {
        if (pid <= 0)
            return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>心跳文件当前行数（被挂起时该数字不再增长）。</summary>
    public static int HeartbeatLines(string path)
    {
        if (!File.Exists(path))
            return 0;
        try
        {
            // 与写入方共享读：写入方用 AppendAllText（独占句柄），所以这里要容忍瞬时 IO 冲突。
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            var count = 0;
            while (reader.ReadLine() is not null)
                count++;
            return count;
        }
        catch (IOException) { return 0; }
    }

    /// <summary>端口是否有人监听且会应答（连上并收到字节才算"真的在服务"）。</summary>
    public static bool PortAnswers(int port)
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync("127.0.0.1", port);
            if (!connect.Wait(TimeSpan.FromSeconds(2)))
                return false;
            using var stream = client.GetStream();
            stream.ReadTimeout = 2000;
            var buffer = new byte[16];
            var read = stream.Read(buffer, 0, buffer.Length);
            return read > 0;
        }
        catch (SocketException) { return false; }
        catch (IOException) { return false; }
        catch (AggregateException) { return false; }
    }

    /// <summary>端口是否处于监听状态（不要求应答：用于证明"挂起后端口仍被占"）。</summary>
    public static bool PortListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync("127.0.0.1", port);
            return connect.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException) { return false; }
        catch (SocketException) { return false; }
    }

    /// <summary>轮询等待条件成立（默认 10s；超时返回 false，由调用方断言）。</summary>
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (condition())
                return true;
            await Task.Delay(50).ConfigureAwait(false);
        }
        return condition();
    }

    /// <summary>等待某模块到达指定状态（经协调器登记观察）。</summary>
    public async Task<bool> WaitForStateAsync(ModuleFlag flag, ServiceRunState state, TimeSpan? timeout = null)
        => await WaitUntilAsync(() => Lifecycle.GetRuntimeState(flag)?.State == state, timeout).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        // 兜底清理：先按协调器停止（走正常链路），再对残留 PID 树杀。
        // 顺序不能反：先树杀会让协调器的退出监视看到"意外退出"，日志里留下假崩溃。
        try
        {
            foreach (var runtime in Lifecycle.RunningServices())
            {
                try { await Lifecycle.StopAsync(runtime.Flag, OperationSource.System, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { /* 清理路径尽力而为 */ }
            }
        }
        catch (Exception) { /* 同上 */ }

        lock (_spawnedPids)
        {
            foreach (var pid in _spawnedPids)
            {
                try
                {
                    if (IsAlive(pid))
                        System.Diagnostics.Process.GetProcessById(pid).Kill(entireProcessTree: true);
                }
                catch (Exception) { /* 进程可能已退出 */ }
            }
        }

        try { await _registry.CancelAllAsync().ConfigureAwait(false); }
        catch (Exception) { /* 清理路径尽力而为 */ }
        Packages.Dispose();
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
        catch (IOException) { /* 句柄未及时释放：临时目录留给 OS 清理 */ }
        catch (UnauthorizedAccessException) { }
    }

    private static string Key(ModuleFlag flag, string version) => flag.Name + "@" + version;
}

/// <summary>本地桩源：只回答预先登记的版本，绝不联网。</summary>
internal sealed class StubSource : IPackageSource
{
    private readonly Func<ModuleFlag, IReadOnlyList<OnlineVersionItem>> _versions;

    public StubSource(string sourceId, Func<ModuleFlag, IReadOnlyList<OnlineVersionItem>> versions)
    {
        SourceId = sourceId;
        _versions = versions;
    }

    public string SourceId { get; }

    public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

    public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
        => ValueTask.FromResult(_versions(query.App));
}

/// <summary>同步收集进度（默认 Progress&lt;T&gt; 会切到同步上下文，断言时可能还没跑完）。</summary>
internal sealed class RecordingProgress : IProgress<DownloadProgress>
{
    private readonly List<DownloadProgress> _items = new();

    public IReadOnlyList<DownloadProgress> Items
    {
        get { lock (_items) { return _items.ToArray(); } }
    }

    public void Report(DownloadProgress value)
    {
        lock (_items) { _items.Add(value); }
    }
}
