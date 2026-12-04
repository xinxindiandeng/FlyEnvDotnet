using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// 定时任务页文案访问器（cron 表达式调度；输出日志查看）。
/// 文案正文在 <c>Lang/*.json</c>。
/// </summary>
internal static partial class UiStrings
{
    /// <summary>页面标题：定时任务。</summary>
    public static string CronTitle => StringCatalog.Get("ui.cron.title");

    /// <summary>页面说明。</summary>
    public static string CronHint => StringCatalog.Get("ui.cron.hint");

    /// <summary>空态占位。</summary>
    public static string CronEmpty => StringCatalog.Get("ui.cron.empty");

    /// <summary>「新建」按钮。</summary>
    public static string CronNew => StringCatalog.Get("ui.cron.new");

    /// <summary>「编辑」按钮。</summary>
    public static string CronEdit => StringCatalog.Get("ui.cron.edit");

    /// <summary>「删除」按钮。</summary>
    public static string CronDelete => StringCatalog.Get("ui.cron.delete");

    /// <summary>「保存」按钮。</summary>
    public static string CronSave => StringCatalog.Get("ui.cron.save");

    /// <summary>「取消」按钮。</summary>
    public static string CronCancel => StringCatalog.Get("ui.cron.cancel");

    /// <summary>「立即执行」按钮。</summary>
    public static string CronRunNow => StringCatalog.Get("ui.cron.runNow");

    /// <summary>「刷新」按钮。</summary>
    public static string CronRefresh => StringCatalog.Get("ui.cron.refresh");

    /// <summary>字段：名称。</summary>
    public static string CronFieldName => StringCatalog.Get("ui.cron.fieldName");

    /// <summary>字段：命令。</summary>
    public static string CronFieldCommand => StringCatalog.Get("ui.cron.fieldCommand");

    /// <summary>字段：cron 表达式。</summary>
    public static string CronFieldSchedule => StringCatalog.Get("ui.cron.fieldSchedule");

    /// <summary>字段：启用。</summary>
    public static string CronFieldEnabled => StringCatalog.Get("ui.cron.fieldEnabled");

    /// <summary>表达式格式提示。</summary>
    public static string CronScheduleHint => StringCatalog.Get("ui.cron.scheduleHint");

    /// <summary>「常用」预设标签。</summary>
    public static string CronPreset => StringCatalog.Get("ui.cron.preset");

    /// <summary>列：启用。</summary>
    public static string CronColEnabled => StringCatalog.Get("ui.cron.colEnabled");

    /// <summary>列：名称。</summary>
    public static string CronColName => StringCatalog.Get("ui.cron.colName");

    /// <summary>列：计划。</summary>
    public static string CronColSchedule => StringCatalog.Get("ui.cron.colSchedule");

    /// <summary>列：下次执行。</summary>
    public static string CronColNext => StringCatalog.Get("ui.cron.colNext");

    /// <summary>列：上次执行。</summary>
    public static string CronColLast => StringCatalog.Get("ui.cron.colLast");

    /// <summary>列：结果。</summary>
    public static string CronColResult => StringCatalog.Get("ui.cron.colResult");

    /// <summary>列：次数。</summary>
    public static string CronColCount => StringCatalog.Get("ui.cron.colCount");

    /// <summary>「输出」区标题。</summary>
    public static string CronOutput => StringCatalog.Get("ui.cron.output");

    /// <summary>无输出占位。</summary>
    public static string CronOutputEmpty => StringCatalog.Get("ui.cron.outputEmpty");

    /// <summary>「清空输出」按钮。</summary>
    public static string CronClearOutput => StringCatalog.Get("ui.cron.clearOutput");

    /// <summary>已清空输出。</summary>
    public static string CronOutputCleared => StringCatalog.Get("ui.cron.outputCleared");

    /// <summary>清空输出失败。</summary>
    public static string CronOutputClearFailed => StringCatalog.Get("ui.cron.outputClearFailed");

    /// <summary>已停用（下次执行列）。</summary>
    public static string CronDisabled => StringCatalog.Get("ui.cron.disabled");

    /// <summary>从未执行。</summary>
    public static string CronNever => StringCatalog.Get("ui.cron.never");

    /// <summary>成功。</summary>
    public static string CronSuccess => StringCatalog.Get("ui.cron.success");

    /// <summary>退出码（{0}=码）。</summary>
    public static string CronExitCode => StringCatalog.Get("ui.cron.exitCode");

    /// <summary>命令不能为空。</summary>
    public static string CronEmptyCommand => StringCatalog.Get("ui.cron.emptyCommand");

    /// <summary>表达式无效（{0}=原因）。</summary>
    public static string CronInvalidSchedule => StringCatalog.Get("ui.cron.invalidSchedule");

    /// <summary>已保存。</summary>
    public static string CronSaved => StringCatalog.Get("ui.cron.saved");

    /// <summary>已删除（{0}=名称）。</summary>
    public static string CronDeleted => StringCatalog.Get("ui.cron.deleted");

    /// <summary>执行中。</summary>
    public static string CronRunning => StringCatalog.Get("ui.cron.running");

    /// <summary>已执行（{0}=退出码）。</summary>
    public static string CronRunDone => StringCatalog.Get("ui.cron.runDone");

    /// <summary>已跳过。</summary>
    public static string CronRunSkipped => StringCatalog.Get("ui.cron.runSkipped");
}
