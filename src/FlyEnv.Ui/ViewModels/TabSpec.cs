namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 模块页签规格（P8 界面 02 §4 扩展位契约）。
/// 通用页签（服务/包管理）由模板装配；独特功能页签已由 ModulePage 按 Category/Flag 匹配后注入。
/// 未设计的独特能力不注入空页签（降级原则）。
/// 重要（Avalonia 已知问题 #17672）：<see cref="Content"/> 为已构造控件时必须在 UI 就绪后创建；
/// 组合根若在 StartWithClassicDesktopLifetime 之前 new 控件会提前触碰 Dispatcher.UIThread，
/// 导致 MainLoop 抛 PlatformNotSupportedException——因此组合根应传 <see cref="ContentFactory"/> 惰性创建。
/// </summary>
public sealed record TabSpec
{
    /// <summary>页签标题。</summary>
    public required string Header { get; init; }

    /// <summary>页签内容（已构造控件；与 <see cref="ContentFactory"/> 二选一）。</summary>
    public object? Content { get; init; }

    /// <summary>页签内容工厂（惰性创建；组合根推荐用法，规避 UI 线程提前初始化）。</summary>
    public Func<object>? ContentFactory { get; init; }
}
