using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// 内嵌终端文案访问器（XTerm 类交互执行；文案正文在 <c>Lang/*.json</c>）。
/// </summary>
internal static partial class UiStrings
{
    /// <summary>终端窗口标题。</summary>
    public static string TerminalTitle => StringCatalog.Get("ui.terminal.title");

    /// <summary>输入框占位提示。</summary>
    public static string TerminalInput => StringCatalog.Get("ui.terminal.input");

    /// <summary>「发送」按钮。</summary>
    public static string TerminalBtnSend => StringCatalog.Get("ui.terminal.btnSend");

    /// <summary>「清屏」按钮。</summary>
    public static string TerminalBtnClear => StringCatalog.Get("ui.terminal.btnClear");

    /// <summary>启动失败（{0}=原因）。</summary>
    public static string TerminalStartFailed => StringCatalog.Get("ui.terminal.startFailed");

    /// <summary>运行中（{0}=PID）。</summary>
    public static string TerminalRunningPid => StringCatalog.Get("ui.terminal.runningPid");

    /// <summary>进程已退出（{0}=退出码）。</summary>
    public static string TerminalExited => StringCatalog.Get("ui.terminal.exited");

    /// <summary>「终端」按钮（执行项条目上）。</summary>
    public static string CustomerBtnTerminal => StringCatalog.Get("ui.customer.btnTerminal");
}
