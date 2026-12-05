using System.Globalization;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Cli;

/// <summary>
/// service 分组命令处理器（A3 生命周期仲裁入口）。
/// 从 Program.cs 拆出（文件行数约束）；分派仍在 Program.RunSvcAsync。
/// </summary>
internal static class ServiceCommands
{
    /// <summary>`service start <module> <version>`：经 A3 仲裁启动服务。</summary>
    public static async Task<int> StartAsync(ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 2) { Console.Error.WriteLine(CliStrings.MsgServiceStartUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var version = rest[1];

        var result = await lifecycle.StartAsync(flag, version, OperationSource.User, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceFailed, flag, result.Error!.Message));
            return 1;
        }

        var runtime = lifecycle.GetRuntimeState(flag);
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceStarted, flag, version, runtime?.Pid));
        return 0;
    }

    /// <summary>`service stop <module>`：经 A3 仲裁停止服务。</summary>
    public static async Task<int> StopAsync(ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgServiceStopUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);

        var result = await lifecycle.StopAsync(flag, OperationSource.User, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceFailed, flag, result.Error!.Message));
            return 1;
        }

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceStopped, flag));
        return 0;
    }

    /// <summary>`service pause <module>`：挂起进程（端口不释放、状态不丢）。</summary>
    public static async Task<int> PauseAsync(ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgServicePauseUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);

        var result = await lifecycle.PauseAsync(flag, OperationSource.User, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceFailed, flag, result.Error!.Message));
            return 1;
        }

        var runtime = lifecycle.GetRuntimeState(flag);
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServicePaused, flag, runtime?.Pid));
        return 0;
    }

    /// <summary>`service resume <module>`：恢复被挂起的进程。</summary>
    public static async Task<int> ResumeAsync(ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgServicePauseUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);

        var result = await lifecycle.ResumeAsync(flag, OperationSource.User, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceFailed, flag, result.Error!.Message));
            return 1;
        }

        var runtime = lifecycle.GetRuntimeState(flag);
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceResumed, flag, runtime?.Pid));
        return 0;
    }

    /// <summary>`service switch <module> <version>`：经 A3 仲裁切换运行版本（A4）。</summary>
    public static async Task<int> SwitchAsync(ILifecycleCoordinator lifecycle, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 2) { Console.Error.WriteLine(CliStrings.MsgServiceSwitchUsage); return 1; }
        var flag = new ModuleFlag(rest[0]);
        var version = rest[1];

        var result = await lifecycle.SwitchVersionAsync(flag, version, OperationSource.User, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceFailed, flag, result.Error!.Message));
            return 1;
        }

        var runtime = lifecycle.GetRuntimeState(flag);
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceSwitched, flag, version, runtime?.Pid));
        return 0;
    }

    /// <summary>`service status [<module>]`：查询服务运行态。</summary>
    public static int Status(ILifecycleCoordinator lifecycle, string[] rest)
    {
        // 无参数：列出全部运行中服务。
        if (rest.Length == 0)
        {
            var all = lifecycle.RunningServices();
            if (all.Count == 0)
            {
                Console.WriteLine(CliStrings.MsgNoPackages); // 复用「无」文案语义
                return 0;
            }
            foreach (var r in all)
                Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceRunning, r.Flag, r.Version, r.Pid));
            return 0;
        }

        // 有参数：查指定模块。
        var flag = new ModuleFlag(rest[0]);
        var runtime = lifecycle.GetRuntimeState(flag);
        if (runtime is null)
        {
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceNotRunning, flag));
            return 0;
        }
        // 暂停与运行必须分开报：两者都是「有登记」，但端口占用与可用性完全不同。
        if (runtime.State == FlyEnv.Core.Events.ServiceRunState.Paused)
        {
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServicePaused, flag, runtime.Pid));
            return 0;
        }
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgServiceRunning, flag, runtime.Version, runtime.Pid));
        return 0;
    }
}
