namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 交互式进程句柄（stdin 保持打开，stdout/stderr 逐行回调）。
/// 与 <see cref="ICommandExecutor"/> 的分工：执行器管"跑完拿结果"，
/// 本接口管"跑着聊"——内嵌终端（XTerm 类）需要向仍在运行的进程追加输入。
/// </summary>
public interface IInteractiveProcess : IDisposable
{
    /// <summary>进程标识（0=尚未启动）。</summary>
    int Pid { get; }

    /// <summary>是否仍在运行（已退出或句柄失效均为 false）。</summary>
    bool IsRunning { get; }

    /// <summary>向标准输入写一行（进程不读 stdin 或已关闭时静默丢弃）。</summary>
    /// <param name="text">一行文本（不含换行符）。</param>
    void WriteLine(string text);

    /// <summary>杀进程树（含子进程）。</summary>
    /// <param name="ct">取消令牌。</param>
    Task KillAsync(CancellationToken ct);
}

/// <summary>
/// 交互式进程宿主：以重定向 stdin/stdout/stderr 的方式启动外部命令。
/// 安全约束沿用 I1：命令经 <see cref="CommandRequest.FileName"/> + ArgumentList 数组传递，
/// 绝不拼接 shell 字符串（FLY-RED-4）。
/// </summary>
public interface IInteractiveProcessHost
{
    /// <summary>启动进程（启动失败抛 <see cref="FlyEnv.Core.Errors.InfrastructureException"/>）。</summary>
    /// <param name="request">命令请求。</param>
    /// <param name="onOutput">输出回调（stdout/stderr 合并按行回调，可能在工作线程上调用）。</param>
    /// <param name="onExit">退出回调（参数=退出码，可能在非 UI 线程上调用）。</param>
    /// <returns>交互式进程句柄。</returns>
    IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit);
}
