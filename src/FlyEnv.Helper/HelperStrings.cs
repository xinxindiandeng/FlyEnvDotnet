using FlyEnv.Core.Localization;

namespace FlyEnv.Helper;

/// <summary>
/// Helper 特权进程文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 承载鉴权/越权安全提示与操作结果文案；安全文案统一此处便于审计与本地化。
/// </summary>
internal static class HelperStrings
{
    static HelperStrings()
    {
        StringCatalog.Register("helper.security.operationDenied", "越权操作被拒：{0} 不在白名单");
        StringCatalog.Register("helper.security.operationFailed", "操作失败：{0}");
        StringCatalog.Register("helper.security.tokenMissing", "缺少一次性令牌");
        StringCatalog.Register("helper.security.noSharedSecret", "无共享密钥（Desktop 未初始化 helper.token）");
        StringCatalog.Register("helper.security.tokenInvalid", "令牌无效（一次性令牌不匹配）");
        StringCatalog.Register("helper.security.pathEscape", "目标路径越权：{0} 不在运行目录内");
        StringCatalog.Register("helper.result.written", "已写入 {0}");
        StringCatalog.Register("helper.log.prefix", "[flyenv-helper] {0}");
    }

    /// <summary>越权操作被拒（{0}=操作名）。</summary>
    public static string OperationDenied => StringCatalog.Get("helper.security.operationDenied");

    /// <summary>操作失败（{0}=异常消息）。</summary>
    public static string OperationFailed => StringCatalog.Get("helper.security.operationFailed");

    /// <summary>缺少一次性令牌。</summary>
    public static string TokenMissing => StringCatalog.Get("helper.security.tokenMissing");

    /// <summary>无共享密钥。</summary>
    public static string NoSharedSecret => StringCatalog.Get("helper.security.noSharedSecret");

    /// <summary>令牌无效。</summary>
    public static string TokenInvalid => StringCatalog.Get("helper.security.tokenInvalid");

    /// <summary>目标路径越权（{0}=完整路径）。</summary>
    public static string PathEscape => StringCatalog.Get("helper.security.pathEscape");

    /// <summary>已写入（{0}=路径）。</summary>
    public static string Written => StringCatalog.Get("helper.result.written");

    /// <summary>日志前缀（{0}=消息）。</summary>
    public static string LogPrefix => StringCatalog.Get("helper.log.prefix");
}
