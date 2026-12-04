using FlyEnv.Core.Localization;

namespace FlyEnv.Application.Cron;

/// <summary>
/// 定时任务（cron）文案字典：key → zh-CN 默认值，经 Core StringCatalog 注册。
/// 静态构造即注册（CLR 保证首次访问成员前执行）；属性访问器供调用点引用。
/// </summary>
internal static class CronStrings
{
    static CronStrings()
    {
        StringCatalog.Register("app.cron.needFiveFields", "cron 表达式需要 5 个字段（分 时 日 月 周），当前 {0} 个");
        StringCatalog.Register("app.cron.emptyItem", "cron 表达式含空项：{0}");
        StringCatalog.Register("app.cron.badStep", "cron 步进值无效：{0}");
        StringCatalog.Register("app.cron.badRange", "cron 区间无效：{0}");
        StringCatalog.Register("app.cron.badNumber", "cron 数值无效：{0}");
        StringCatalog.Register("app.cron.outOfRange", "cron 取值超出范围（{1}-{2}）：{0}");
        StringCatalog.Register("app.cron.emptyCommand", "命令为空");
        StringCatalog.Register("app.cron.runFailed", "执行失败：{0}");
        StringCatalog.Register("app.cron.notFound", "定时任务不存在：{0}");
        StringCatalog.Register("app.cron.noNextRun", "该表达式在可预见范围内不会再触发（如 2 月 30 日）");
        StringCatalog.Register("app.cron.overlap", "上一次执行尚未结束，本次跳过");
        StringCatalog.Register("app.cron.defaultName", "任务");
    }

    /// <summary>名称兜底（命令为空时）。</summary>
    public static string DefaultName => StringCatalog.Get("app.cron.defaultName");

    /// <summary>字段数不足（{0}=实际字段数）。</summary>
    public static string NeedFiveFields => StringCatalog.Get("app.cron.needFiveFields");

    /// <summary>空项（{0}=字段原文）。</summary>
    public static string EmptyItem => StringCatalog.Get("app.cron.emptyItem");

    /// <summary>步进无效（{0}=字段原文）。</summary>
    public static string BadStep => StringCatalog.Get("app.cron.badStep");

    /// <summary>区间无效（{0}=字段原文）。</summary>
    public static string BadRange => StringCatalog.Get("app.cron.badRange");

    /// <summary>数值无效（{0}=字段原文）。</summary>
    public static string BadNumber => StringCatalog.Get("app.cron.badNumber");

    /// <summary>超范围（{0}=字段原文，{1}=下界，{2}=上界）。</summary>
    public static string OutOfRange => StringCatalog.Get("app.cron.outOfRange");

    /// <summary>命令为空。</summary>
    public static string EmptyCommand => StringCatalog.Get("app.cron.emptyCommand");

    /// <summary>执行失败（{0}=原因）。</summary>
    public static string RunFailed => StringCatalog.Get("app.cron.runFailed");

    /// <summary>任务不存在（{0}=标识）。</summary>
    public static string NotFound => StringCatalog.Get("app.cron.notFound");

    /// <summary>表达式永不再触发。</summary>
    public static string NoNextRun => StringCatalog.Get("app.cron.noNextRun");

    /// <summary>上次执行未结束。</summary>
    public static string Overlap => StringCatalog.Get("app.cron.overlap");
}
