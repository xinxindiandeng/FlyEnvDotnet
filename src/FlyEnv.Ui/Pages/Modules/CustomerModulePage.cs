using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Modules;

/// <summary>
/// 自定义模块页（module:{id}，来源 customer-modules.json）。
/// 与通用 <see cref="ModulePage"/> 的区别：无包管理/无平台档案/无生命周期协调器，
/// 执行面全部走 <see cref="CustomerModuleRuntime"/>（一次性执行 + PID 启停）。
/// </summary>
public sealed class CustomerModulePage : PageComponentBase
{
    private readonly CustomerModuleViewModel _vm;
    private readonly CustomerModuleView _view;

    /// <summary>构造自定义模块页。</summary>
    /// <param name="module">模块定义（来自自定义模块目录）。</param>
    /// <param name="runtime">运行时（null=只读展示）。</param>
    /// <param name="terminal">终端会话工厂（null=不提供交互式执行入口）。</param>
    public CustomerModulePage(
        CustomerModuleDefinition module,
        CustomerModuleRuntime? runtime,
        Application.Terminal.TerminalSessionFactory? terminal = null)
    {
        _vm = new CustomerModuleViewModel(module, runtime, terminal, exitAfterRestart: ExitForElevatedRestart);
        _view = new CustomerModuleView(_vm);
    }

    // 以管理员重启成功后结束当前实例。为什么要退出：新实例用的是独立管道
    // （--pipe flyenv.desktop.elevated-<guid>），单实例互斥不会把它挡回去，
    // 两个实例并存会让同一批服务出现两套互相矛盾的运行态。
    // 为什么不先「全部停止」：换身份不是「退出」语义——已在运行的服务由新实例接管（Adopted），
    // 强行停掉反而与用户点这个按钮的意图相反。窗口关闭会走 ApplicationShutdown 分支放行。
    // 管理页（勾选 isSudo 的地方）复用同一退出语义：只拉起新实例不退出会出现两个实例并存。
    internal static void ExitForElevatedRestart()
    {
        // 注意：本命名空间下裸写 Application 会解析到 FlyEnv.Application，故全限定 Avalonia.Application。
        if (Avalonia.Application.Current?.ApplicationLifetime is ClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
            return;
        }

        // 没有桌面生命周期（无窗宿主/测试）：只记一笔，绝不 Environment.Exit——
        // 那会连带杀掉宿主进程，比留下一个实例更糟。
        System.Console.Error.WriteLine("[ui] 提权重启已拉起，但当前宿主无桌面生命周期，未退出旧实例");
    }

    /// <inheritdoc />
    public override string Id => "module:" + _vm.Subtitle;

    /// <inheritdoc />
    public override string Title => _vm.Title;

    /// <inheritdoc />
    public override string Icon => "🧩";

    /// <inheritdoc />
    public override Control View => _view;

    /// <inheritdoc />
    public override void OnActivated() => _vm.RefreshStates();

    /// <inheritdoc />
    public override void Dispose() => _vm.Dispose();
}
