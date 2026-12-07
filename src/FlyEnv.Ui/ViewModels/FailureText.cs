using System.Globalization;
using FlyEnv.Core.Errors;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 失败文案的统一规则（审计 N-2 的策略②）：**界面只显示本地化通用语 + 错误码，
/// 诊断正文进详情（悬停可见）与日志**。
/// <para>
/// 为什么要有这一层：应用层还有 49 条长诊断（启动/站点/隧道/更新失败详情）是中文，
/// 直接拼进状态栏会让非中文用户看到「界面母语、报错中文」。规则收在一处，
/// 才不会出现「模块页改了、别的页又漏回去」——那正是本轮审计发现的问题形态。
/// </para>
/// <para>
/// 所有入口都会把正文写进日志：状态栏不再承载正文，排障仍要能从日志/诊断页取回原文。
/// </para>
/// </summary>
internal static class FailureText
{
    /// <summary>没有错误码时的稳定占位（机器码，不翻译；便于日志检索与截图比对）。</summary>
    internal const string NoCode = "unknown";

    /// <summary>
    /// 文案里带 <c>{0}</c> 的场景：<c>{0}</c> 填**错误码**，不填诊断正文。
    /// </summary>
    /// <param name="format">本地化前缀（含 {0}，如「启动失败：{0}」）。</param>
    /// <param name="error">错误信封（可为空）。</param>
    /// <returns>状态栏文案与详情（无正文时详情为 null）。</returns>
    internal static (string Text, string? Detail) Describe(string format, ErrorEnvelope? error)
    {
        var code = CodeOf(error);
        var detail = DetailOf(error, code);
        Log(detail);
        return (string.Format(CultureInfo.CurrentCulture, format, code), detail);
    }

    /// <summary>
    /// 文案里没有占位符的场景：状态栏只显示本地化通用语，错误码随正文一起进详情。
    /// </summary>
    /// <param name="text">本地化通用语（如「保存站点修改失败」）。</param>
    /// <param name="error">错误信封（可为空）。</param>
    /// <returns>状态栏文案与详情（无正文时详情为 null）。</returns>
    internal static (string Text, string? Detail) DescribePlain(string text, ErrorEnvelope? error)
    {
        var detail = DetailOf(error, CodeOf(error));
        Log(detail);
        return (text, detail);
    }

    /// <summary>
    /// 异常路径：用异常类型名当"码"（它不随语言变），消息进详情。
    /// </summary>
    /// <param name="format">本地化前缀（含 {0}）。</param>
    /// <param name="exception">异常。</param>
    /// <returns>状态栏文案与详情。</returns>
    internal static (string Text, string? Detail) FromException(string format, Exception exception)
    {
        Log(exception.Message);
        return (string.Format(CultureInfo.CurrentCulture, format, exception.GetType().Name), exception.Message);
    }


    /// <summary>
    /// 只有正文、没有错误码的场景（下载器 / 安装器回传的就是裸字符串）。
    /// 状态栏用稳定占位当"码"，正文进详情与日志。
    /// </summary>
    /// <param name="format">本地化前缀（含 <c>{0}</c>）。</param>
    /// <param name="detail">诊断正文（可为空）。</param>
    /// <returns>状态栏文案与详情（无正文时详情为 null）。</returns>
    internal static (string Text, string? Detail) FromDetail(string format, string? detail)
    {
        var text = string.Format(CultureInfo.CurrentCulture, format, NoCode);
        if (string.IsNullOrEmpty(detail))
            return (text, null); // 空字符串会弹出空白提示框，统一归一成 null
        Log(detail);
        return (text, detail);
    }

    /// <summary>只要状态栏文案（通用语无占位符时用；正文照样进日志）。</summary>
    /// <param name="text">本地化通用语。</param>
    /// <param name="error">错误信封（可为空）。</param>
    /// <returns>状态栏文案。</returns>
    internal static string TextPlain(string text, ErrorEnvelope? error) => DescribePlain(text, error).Text;

    private static string CodeOf(ErrorEnvelope? error)
        => string.IsNullOrWhiteSpace(error?.Code.Code) ? NoCode : error!.Code.Code;

    // 状态栏已经看不到正文了，所以详情要同时带上码与正文：
    // 排障时既知道是哪一类失败（可检索），也拿得到具体原因。
    private static string? DetailOf(ErrorEnvelope? error, string code)
    {
        var message = error?.Message;
        if (string.IsNullOrEmpty(message))
            return null;
        return string.Equals(code, NoCode, StringComparison.Ordinal) ? message : code + " — " + message;
    }

    // 正文只出现在详情里，日志是它唯一的持久化去处（诊断页读的是同一个 sink）。
    private static void Log(string? detail)
    {
        if (detail is not null)
            Serilog.Log.Warning("[ui] failure: {Detail}", detail);
    }
}
