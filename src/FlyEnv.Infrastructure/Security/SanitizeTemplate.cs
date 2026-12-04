using System.Text;

namespace FlyEnv.Infrastructure.Security;

/// <summary>
/// 模板转义（I4 / 安全编码 §9）。
/// URL 模板渲染前对标识输入转义，防止路径遍历与查询注入
/// （验收常见坑：URL 模板未转义 → 站点名等输入可注入）。
/// 决策：仅保留白名单字符（字母数字 . - _），其余剔除；零正则依赖，AOT 友好。
/// </summary>
public static class SanitizeTemplate
{
    /// <summary>
    /// 校验并转义单个模板变量值。
    /// </summary>
    /// <param name="value">原始值（如 app 名、版本、os）。</param>
    /// <returns>安全值（非法字符剔除）；空输入返回空。</returns>
    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        // 仅保留白名单字符；剔除路径分隔符与注入字符（P9 显式失败路径）。
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')
                builder.Append(c);
        }

        return builder.ToString();
    }
}
