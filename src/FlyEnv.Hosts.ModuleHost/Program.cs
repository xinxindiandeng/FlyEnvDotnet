using System.Globalization;
using FlyEnv.Hosts.ModuleHost;

// FlyEnv ModuleHost（H3）入口：flyenv-mh --engine <e> --manifest <path> --token <t>
// P0：仅做握手/心跳/回收骨架，不执行服务（A3 留待 P3）。
var argsMap = ParseArgs(args);
var engine = Get(argsMap, "--engine") ?? "declarative";
var manifest = Get(argsMap, "--manifest") ?? string.Empty;
var token = Get(argsMap, "--token") ?? string.Empty;
var pipeName = Environment.GetEnvironmentVariable("FLYENV_PIPE") ?? "flyenv.desktop";

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

try
{
    var client = new ModuleHostClient(pipeName, engine, manifest, token);
    await client.RunAsync(cts.Token);
    Environment.ExitCode = 0;
}
catch (OperationCanceledException) { Environment.ExitCode = 0; }
catch (Exception ex)
{
    Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, ModuleHostStrings.StartFailed, ex.Message));
    Environment.ExitCode = 1;
}

// 仅首字符匹配的参数解析（--key value 或 --key=value）。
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
