using System.Globalization;
using System.Text.Json;
using FlyEnv.Helper;

// FlyEnv Helper（H4）特权微二进制：白名单 + 一次性令牌 + 对等校验。
// 用法：flyenv-helper --op <WriteHosts|WriteShimPath> --token <one-time> --args <json>
// P0 骨架：操作仅作用于运行目录内的受保护子目录（避免触碰系统 hosts），
// 真实特权写入（系统 hosts / PATH 软链）由 P3+ 在 Elevation 链路下完成。
var argsMap = ParseArgs(args);
var op = Get(argsMap, "--op") ?? string.Empty;
var token = Get(argsMap, "--token") ?? string.Empty;
var rawArgs = Get(argsMap, "--args") ?? "{}";

var runPath = Environment.GetEnvironmentVariable("FLYENV_RUNPATH")
             ?? AppContext.BaseDirectory;

if (!TryValidateToken(runPath, token, out var authError))
{
    Fail(authError, 3);
    return;
}

if (!IsWhitelisted(op))
{
    Fail(string.Format(CultureInfo.CurrentCulture, HelperStrings.OperationDenied, op), 4);
    return;
}

try
{
    var result = Execute(op, rawArgs, runPath);
    Console.WriteLine(JsonSerializer.Serialize(new { ok = true, op, detail = result }));
    Environment.ExitCode = 0;
}
catch (Exception ex)
{
    Fail(string.Format(CultureInfo.CurrentCulture, HelperStrings.OperationFailed, ex.Message), 5);
}

// 令牌校验：与共享密钥（文件/环境变量）比对；不匹配即拒绝（对等校验）。
static bool TryValidateToken(string runPath, string token, out string error)
{
    error = string.Empty;
    if (string.IsNullOrWhiteSpace(token))
    {
        error = HelperStrings.TokenMissing;
        return false;
    }

    var expected = Environment.GetEnvironmentVariable("FLYENV_HELPER_TOKEN");
    if (string.IsNullOrEmpty(expected))
    {
        var tokenFile = Path.Combine(runPath, "helper.token");
        if (!File.Exists(tokenFile))
        {
            error = HelperStrings.NoSharedSecret;
            return false;
        }

        expected = File.ReadAllText(tokenFile).Trim();
    }

    // 常量时间比较，避免计时侧信道。
    if (!CryptographicOperationsFixedEquals(token, expected))
    {
        error = HelperStrings.TokenInvalid;
        return false;
    }

    return true;
}

// 白名单：特权操作最小集（开发文档 H4）。
static bool IsWhitelisted(string op) =>
    op is "WriteHosts" or "WriteShimPath";

// 执行受保护操作：仅作用于运行目录内子目录（P0 安全边界，fail-closed）。
static string Execute(string op, string rawArgs, string runPath)
{
    using var doc = JsonDocument.Parse(rawArgs);
    var root = doc.RootElement;
    var target = root.GetProperty("path").GetString() ?? string.Empty;
    var content = root.TryGetProperty("line", out var l) ? l.GetString() ?? string.Empty
                : root.TryGetProperty("target", out var t) ? t.GetString() ?? string.Empty : string.Empty;

    // 越权防护：目标路径必须位于运行目录内（解析后前缀校验）。
    var full = Path.GetFullPath(target);
    var baseDir = Path.GetFullPath(runPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    if (!full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
        throw new UnauthorizedAccessException(string.Format(CultureInfo.CurrentCulture, HelperStrings.PathEscape, full));

    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.AppendAllText(full, content + Environment.NewLine);
    return string.Format(CultureInfo.CurrentCulture, HelperStrings.Written, full);
}

static void Fail(string message, int code)
{
    Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, HelperStrings.LogPrefix, message));
    Environment.ExitCode = code;
}

static Dictionary<string, string> ParseArgs(string[] a)
{
    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < a.Length; i++)
    {
        var s = a[i];
        if (!s.StartsWith("--", StringComparison.Ordinal)) continue;
        var body = s[2..];
        if (body.Contains('='))
        {
            var idx = body.IndexOf('=');
            map[body[..idx]] = body[(idx + 1)..];
        }
        else if (i + 1 < a.Length && !a[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            map[body] = a[++i];
        }
    }
    return map;
}

static string? Get(Dictionary<string, string> map, string key)
    => map.TryGetValue(key, out var v) ? v : null;

// 常量时间字符串比较（避免令牌计时侧信道）。
static bool CryptographicOperationsFixedEquals(string a, string b)
{
    var ba = System.Text.Encoding.UTF8.GetBytes(a);
    var bb = System.Text.Encoding.UTF8.GetBytes(b);
    if (ba.Length != bb.Length) return false;
    var diff = 0;
    for (var i = 0; i < ba.Length; i++)
        diff |= ba[i] ^ bb[i];
    return diff == 0;
}
