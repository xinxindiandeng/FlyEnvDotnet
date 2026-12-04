using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>
/// 定时任务页（global:cron）：cron 表达式任务表 + 增删改 + 立即执行 + 输出查看。
/// demo Cron 的「系统计划任务」列表（读 Windows 计划任务/launchd）未迁移，本页只管自管任务。
/// </summary>
public sealed class CronPage : PageComponentBase
{
    private readonly CronView _view;

    /// <summary>构造页面（VM 由组合根注入；单例以保留编辑中的输入）。</summary>
    /// <param name="vm">定时任务页 VM。</param>
    public CronPage(CronViewModel vm) => _view = new CronView(vm);

    /// <inheritdoc />
    public override string Id => "global:cron";

    /// <inheritdoc />
    public override string Title => UiStrings.CronTitle;

    /// <inheritdoc />
    public override string Icon => "⏱";

    /// <inheritdoc />
    public override Control View => _view;
}
