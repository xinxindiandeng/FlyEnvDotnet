namespace FlyEnv.Application.CustomerModules;

/// <summary>
/// 自定义模块命令行切分（命令字符串 → 可执行文件 + 参数数组）。
/// 决策：切分后以 <c>ProcessStartInfo.ArgumentList</c> 逐项传递，**不经 shell**
/// （FLY-RED-4：禁止把用户输入拼成单条命令行）。因此支持引号分组，
/// 但 <c>|</c> <c>&gt;</c> <c>&amp;&amp;</c> 等 shell 语义不生效——需要管道/重定向时，
/// 请改用 <c>CommandType=File</c> 把逻辑写进脚本。
/// </summary>
public static class CustomerCommandLine
{
    /// <summary>切分命令行（空白分隔；单/双引号分组；双引号内 <c>\"</c> 与 <c>\\</c> 转义）。</summary>
    /// <param name="commandLine">命令字符串。</param>
    /// <returns>词元列表（空输入返回空列表；引号未闭合时取到行尾，宽容处理）。</returns>
    public static IReadOnlyList<string> Split(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return Array.Empty<string>();

        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var inSingle = false;
        var inDouble = false;
        var hasToken = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];

            if (inSingle)
            {
                if (c == '\'')
                    inSingle = false;
                else
                    current.Append(c);
                continue;
            }

            if (inDouble)
            {
                if (c == '\\' && i + 1 < commandLine.Length && commandLine[i + 1] is '"' or '\\')
                {
                    current.Append(commandLine[i + 1]);
                    i++;
                }
                else if (c == '"')
                {
                    inDouble = false;
                }
                else
                {
                    current.Append(c);
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inDouble = true;
                    hasToken = true;
                    continue;
                case '\'':
                    inSingle = true;
                    hasToken = true;
                    continue;
                case ' ' or '\t' or '\r' or '\n':
                    if (hasToken)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                        hasToken = false;
                    }
                    continue;
                default:
                    current.Append(c);
                    hasToken = true;
                    continue;
            }
        }

        if (hasToken)
            tokens.Add(current.ToString());

        return tokens;
    }
}
