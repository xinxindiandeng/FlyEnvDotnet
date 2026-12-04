namespace FlyEnv.Application.Orchestration;

/// <summary>ModuleHost 启动选项（由组合根解析实际可执行文件路径）。</summary>
public sealed record ModuleHostOptions
{
    /// <summary>ModuleHost 可执行文件（dll/exe 路径；部署后为 flyenv-mh）。</summary>
    public string ExecutablePath { get; init; } = "flyenv-mh";

    /// <summary>
    /// 插在引擎参数前的参数前缀（开发/测试中为 dotnet 宿主 dll，如 ["dotnet", "flyenv-mh.dll"]；
    /// 生产部署 flyenv-mh 直接接收参数时留空）。
    /// </summary>
    public IReadOnlyList<string> ArgumentPrefix { get; init; } = Array.Empty<string>();

    /// <summary>内存上限（字节；0=不检测；超限 → 优雅排空重启宿主，P4 结转 #5）。</summary>
    public long MemoryLimitBytes { get; init; }

    /// <summary>排空等待上限（在途任务完成宽限；超时强杀树兜底）。</summary>
    public TimeSpan DrainingTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>滚动替换就绪等待上限（拉起后至首条心跳；超时销毁新宿主保留旧实例）。</summary>
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>超限重启冷却（防泄漏宿主重启风暴；ponytail: 单时间戳，多宿主时升级为每槽位预算）。</summary>
    public TimeSpan RestartCooldown { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// drain 通知通道（组合根绑 IPC 广播；null=无通知直接等待+强杀）。
    /// ponytail: 单宿主拓扑用广播；多宿主时改按会话定向发送。
    /// </summary>
    public Func<CancellationToken, Task>? RequestDrain { get; init; }
}
