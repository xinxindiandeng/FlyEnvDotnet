using System.Globalization;
using Avalonia;
using FlyEnv.Hosts.Desktop;
using TKCode.Arc;
using FlyEnv.Infrastructure.Elevation;
using FlyEnv.Ui;
using Serilog;

// FlyEnv Desktop（H1）入口：组合根 → 启动微内核 → 显示 Avalonia UI（P8 三区外壳）。
// 无显示环境（CI/集成测试）可直接驱动 DesktopBootstrapper，无需进入 Avalonia 生命周期。

// 提权子进程分流（isSudo）：必须放在**所有**初始化之前——
// 它只需要读写文件，一旦走进 Serilog/Avalonia/单实例检查，就会多一个窗口、多一个实例、
// 甚至被单实例逻辑判为"重复启动"而退出（那时主进程只会看到"helper 已退出但没结果"）。
// 注意：这里刻意不改正常启动链——不带该参数时下面一行都不执行。
if (TryRunElevatedChild(args))
    return;

// 全局异常上报（启动异常无痕 → 落控制台日志）。崩溃由 .NET 打印，未观察任务异常进后台不崩，
// 二者都需显式捕获才能进 Serilog。
// 预置控制台 logger：bootstrapper 构造期抛异常、全局处理器触发时已可用（后续由组合根接管同源 sink）。
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    Log.Fatal(e.ExceptionObject as Exception, "未处理异常导致进程终止");
TaskScheduler.UnobservedTaskException += (_, e) =>
{
    Log.Error(e.Exception, "未观察的任务异常");
    e.SetObserved();
};

var options = new DesktopOptions
{
    RunPath = AppContext.BaseDirectory,
    // `--pipe` 用于「以管理员身份重启」：旧实例仍持有默认管道名，
    // 新实例若同名会被单实例检查判为重复启动而直接退出（用户看到的只是"点了没反应"）。
    // 单实例互斥名由管道名派生（见 DesktopBootstrapper.StartAsync），两者必须一起换。
    PipeName = ReadOption(args, "--pipe")
               ?? Environment.GetEnvironmentVariable("FLYENV_PIPE")
               ?? "flyenv.desktop",
};

Log.Information("[startup] 构造组合根");
var bootstrapper = new DesktopBootstrapper(options);
Log.Information("[startup] 组合根构造完成，模块数 {Count}", bootstrapper.RegisteredDescriptors.Count);

// 语言（重启生效）：建 VM 前应用 settings.json 的 language，静态文案按目标语言包解析。
var settingsPath = bootstrapper.Paths.Resolve("settings.json");
LanguagePacks.ApplyFromSettings(settingsPath);

// 启动行为设置：开机自启对齐系统 Run 键；启动应用时自动启动服务（见 StartAsync 成功后）。
var launchSettings = LaunchSettings.Read(settingsPath);
StartupLauncher.Apply(launchSettings.LaunchOnStartup);

/* ponytail: 顶层刻意不 await——Avalonia 生命周期必须跑在真实主线程（UI/Dispatcher 泵消息）。
   async Main 下若前有 await，无 SynchronizationContext 时续体会切到线程池线程，
   StartWithClassicDesktopLifetime 建窗后不泵消息 → 窗口冻结。用 GetAwaiter 阻塞主线程同步执行。 */

// 外壳装配（VM 树 + ShellContext + 页面注册表）：与截图/集成测试工具共用同一份实现
// （DesktopComposition）——否则"工具里拼一份、线上拼一份"迟早漂移，截到的就不是线上界面。
// 必须早于 StartAsync：事件总线订阅先就位，启动期对账产生的状态变化才不会漏掉。
var composed = DesktopComposition.Build(bootstrapper, launchSettings, ReadFileAsync, WriteFileAsync);
var context = composed.Context;
var shell = context.Shell;

try
{
    if (!bootstrapper.StartAsync(CancellationToken.None).GetAwaiter().GetResult())
    {
        Console.Error.WriteLine(DesktopStrings.SingleInstanceConflict);
        return;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, DesktopStrings.StartFailed, ex.Message));
    return;
}

// 自动启动服务（设置 startServicesOnLaunch=true 时）：组合根就绪后经登记表后台执行"全部启动"。
// 启停结果经事件总线刷新侧栏/总览；关停时随登记表统一取消（FLY1003）。
if (launchSettings.StartServicesOnLaunch)
{
    Log.Information("[startup] 自动启动服务（startServicesOnLaunch）");
    _ = bootstrapper.BackgroundTasks.RunTrackedAsync(
        async ct => await shell.StartAllCommand.ExecuteAsync(null).ConfigureAwait(false),
        "startup-autostart", CancellationToken.None);
}

// 自动检查更新（设置 autoCheckUpdates=true 时）：启动后经登记表触发检查命令。
// CanCheck=false（检查委托未接后端）时跳过——链路先就绪，后端接入即生效。
if (launchSettings.AutoCheckUpdates && context.Updates.CanCheck)
{
    Log.Information("[startup] 自动检查更新（autoCheckUpdates）");
    _ = bootstrapper.BackgroundTasks.RunTrackedAsync(
        async ct => await context.Updates.CheckCommand.ExecuteAsync(null).ConfigureAwait(false),
        "startup-autoupdate-check", CancellationToken.None);
}

// 定时任务轮询（cron）：装配阶段只 Load，组合根就绪后才 Start（避免启动期就拉起子进程）。
composed.Cron.Start();

// 启动 Avalonia 桌面生命周期（需要显示；无显示环境由集成测试直接驱动 bootstrapper）。
Log.Information("[startup] 进入 Avalonia 生命周期");
/* ponytail: App（Avalonia Application 子类）必须在 Configure 工厂里构造——setup 之前 new App
   会提前初始化主线程 Dispatcher.UIThread 且 _controlledImpl 未绑定平台线程接口，
   StartCore 调 Dispatcher.MainLoop 时抛 PlatformNotSupportedException（Avalonia#17672）。
   Vm/Shell 等 VM 为纯 POCO 不入 dispatcher，可在 setup 前构造；App 延后到 setup 期创建。 */
// 界面字体（设置 uiFont 非空时）：FontManagerOptions 指定默认字体族，重启生效。
var uiFont = launchSettings.UiFont;
var builder = AppBuilder.Configure(() => new App { Context = context })
    .UsePlatformDetect()
    // Arc 包注册：CodeEditor（配置/日志编辑器）依赖 Arc 的设计令牌与主题资源；
    // 页签/按钮等其余控件仍走 Fluent + 本项目样式，不混用 Arc 组件。
    .UseArc(arc => arc.UseArcControls().UseArcCodeEditor()
        .WithTheme(t => t.Appearance(ArcAppearance.System).Accent(ArcAccentPreset.Neutral)));
if (!string.IsNullOrWhiteSpace(uiFont))
    builder = builder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = uiFont });
builder.StartWithClassicDesktopLifetime(args);
Log.Information("[startup] 生命周期退出");

// 应用退出后确定性关停。注意：此刻 Avalonia 消息泵已退出，主线程上的 Dispatcher 同步上下文
// 虽仍挂着但已不会再泵消息——任何未 ConfigureAwait(false) 的 await 续体都会永远排在它上面。
// 因此关停期间临时摘掉同步上下文（等价于全程 ConfigureAwait(false)），再同步等待完成。
Log.Information("[startup] 关停组合根");
var ambientContext = SynchronizationContext.Current;
SynchronizationContext.SetSynchronizationContext(null);
try
{
    // 先停定时任务轮询（避免关停期间还拉起子进程），再关组合根。
    composed.Cron.DisposeAsync().AsTask().GetAwaiter().GetResult();
    bootstrapper.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
catch (Exception ex)
{
    Log.Error(ex, "关停组合根失败");
}
finally
{
    SynchronizationContext.SetSynchronizationContext(ambientContext);
}
Log.Information("[startup] 关停完成");

// 读文件委托（缺失返回空对象；损坏由调用方回退默认）。
async Task<string> ReadFileAsync(string path, CancellationToken ct)
    => File.Exists(path)
        ? await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)
        : "{}";

// 写文件委托（原子：写临时文件后移动覆盖）。
async Task WriteFileAsync(string path, string content, CancellationToken ct)
{
    var tmp = path + ".tmp";
    await File.WriteAllTextAsync(tmp, content, ct).ConfigureAwait(false);
    File.Move(tmp, path, overwrite: true);
}

// 提权子进程入口：`FlyEnv.Hosts.Desktop.exe --elevated-run <workDir> --token <token>`。
// 返回 true 表示本进程就是 helper，已执行完（调用方应立即 return，不再初始化 UI）。
bool TryRunElevatedChild(string[] argv)
{
    var workDir = ReadOption(argv, "--elevated-run");
    if (workDir is null)
        return false;

    var token = ReadOption(argv, "--token") ?? string.Empty;
    var exitCode = ElevatedCommandHost.RunAsync(workDir, token).GetAwaiter().GetResult();
    Environment.ExitCode = exitCode;
    return true;
}

// 取 `--name value` 形式的值（helper 只有两个参数，不需要通用解析器）。
static string? ReadOption(string[] argv, string name)
{
    for (var i = 0; i < argv.Length; i++)
    {
        if (string.Equals(argv[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < argv.Length)
            return argv[i + 1];
    }
    return null;
}
