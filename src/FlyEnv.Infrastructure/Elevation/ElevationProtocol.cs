using System.Text.Json;
using FlyEnv.Infrastructure.Json;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Elevation;

/// <summary>
/// 提权请求/结果文件协议（一次性提权子进程的通信载体）。
/// </summary>
/// <remarks>
/// **为什么用文件而不是管道**：提权进程由 `ShellExecute`（`Verb=runas`）拉起，主进程拿不到它的
/// stdio 句柄，也不该为一次命令常驻一个 IPC 服务端。文件是唯一"两边都能访问、且进程被杀也不丢"
/// 的载体——这也是 demo（`src/shared/Sudo.ts`）的做法，本实现保留其思路但去掉了 bat/shell 环节。
/// <para>
/// **为什么先写 `.tmp` 再 rename**：读取方只能看到"完整文件"，否则会读到写了一半的 JSON，
/// 表现为随机的反序列化失败（demo 也是先写 `.tmp` 再 move）。
/// </para>
/// <para>
/// **schema 版本**：提权子进程可能与主进程不是同一版本（升级瞬间、或用户手动替换 exe），
/// 版本不认时必须明确报错，而不是按缺省字段执行——错误的默认值比失败更危险。
/// </para>
/// </remarks>
public static class ElevationProtocol
{
    /// <summary>协议版本（不匹配即拒绝）。</summary>
    public const int SchemaVersion = 1;

    /// <summary>请求文件名。</summary>
    public const string RequestFileName = "request.json";

    /// <summary>结果文件名。</summary>
    public const string ResultFileName = "result.json";

    /// <summary>一次性令牌文件（主进程写、helper 读；与命令行参数里的 token 互为校验）。</summary>
    public const string TokenFileName = "token";

    /// <summary>
    /// 请求/结果文件的读取上限（字节）。
    /// </summary>
    /// <remarks>
    /// 存在的理由：结果文件由**提权进程**写出，主进程无条件读。若不加限制，
    /// 一个异常庞大的 result.json（子进程刷了 GB 级输出、或文件被替换）会把主进程直接 OOM。
    /// 1 MiB 远大于正常需要：helper 侧输出本来就截断在 64 KiB。
    /// </remarks>
    public const long MaxPayloadBytes = 1024 * 1024;

    /// <summary>
    /// 禁止随提权请求注入的环境变量（Unix 动态加载器注入面）。
    /// </summary>
    /// <remarks>
    /// 这些变量的作用是"让进程加载任意共享库/审计模块"，一旦能以管理员身份生效，
    /// 等于把"执行一条白名单命令"变成"执行任意代码"。提权通道的授权来自用户点 UAC，
    /// 用户同意的是**跑那个模块的命令**，不是同意换掉动态加载器。
    /// Windows 上对应的劫持面是 <c>AppInit_DLLs</c> 等注册表项，不是环境变量，故不在此列。
    /// </remarks>
    private static readonly string[] DeniedEnvironmentKeys =
    [
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "LD_AUDIT",
        "DYLD_INSERT_LIBRARIES",
        "DYLD_LIBRARY_PATH",
        "DYLD_FRAMEWORK_PATH",
    ];

    /// <summary>原子写请求（`.tmp` → rename）。</summary>
    /// <param name="path">请求文件路径。</param>
    /// <param name="request">请求内容。</param>
    public static void WriteRequest(string path, ElevationRequest request)
        => WriteAtomic(path, JsonSerializer.Serialize(request, InfrastructureJsonContext.Default.ElevationRequest));

    /// <summary>原子写结果（`.tmp` → rename）。</summary>
    /// <param name="path">结果文件路径。</param>
    /// <param name="result">结果内容。</param>
    public static void WriteResult(string path, ElevationResult result)
        => WriteAtomic(path, JsonSerializer.Serialize(result, InfrastructureJsonContext.Default.ElevationResult));

    /// <summary>读请求（不存在返回 null；schema 不匹配抛 <see cref="InvalidOperationException"/>）。</summary>
    /// <param name="path">请求文件路径。</param>
    /// <returns>请求；文件不存在时为 null。</returns>
    public static ElevationRequest? ReadRequest(string path)
    {
        if (!File.Exists(path))
            return null;
        EnsurePayloadSize(path);
        var text = File.ReadAllText(path);
        var request = JsonSerializer.Deserialize(text, InfrastructureJsonContext.Default.ElevationRequest);
        if (request is null)
            throw new InvalidOperationException(InfrastructureStrings.ElevationRequestUnreadable);
        if (request.Schema != SchemaVersion)
            throw new InvalidOperationException(InfrastructureStrings.ElevationSchemaMismatch(request.Schema, SchemaVersion));
        return request;
    }

    /// <summary>读结果（不存在返回 null；schema 不匹配抛 <see cref="InvalidOperationException"/>）。</summary>
    /// <param name="path">结果文件路径。</param>
    /// <returns>结果；文件不存在时为 null。</returns>
    public static ElevationResult? ReadResult(string path)
    {
        if (!File.Exists(path))
            return null;
        EnsurePayloadSize(path);
        var text = File.ReadAllText(path);
        var result = JsonSerializer.Deserialize(text, InfrastructureJsonContext.Default.ElevationResult);
        if (result is null)
            throw new InvalidOperationException(InfrastructureStrings.ElevationResultUnreadable);
        if (result.Schema != SchemaVersion)
            throw new InvalidOperationException(InfrastructureStrings.ElevationSchemaMismatch(result.Schema, SchemaVersion));
        return result;
    }

    /// <summary>
    /// 校验随请求注入的环境变量是否可接受。
    /// </summary>
    /// <param name="environment">请求携带的环境变量。</param>
    /// <returns>null=可接受；否则为拒绝原因（人读）。</returns>
    /// <remarks>
    /// 只拦"能改变进程加载行为"的那几个键，不做通用白名单——
    /// 通用白名单会把 PHP/MySQL 需要的 <c>PHPRC</c>、<c>MYSQL_HOME</c> 之类一并拦掉，
    /// 逼着以后每个模块都来改这张表。精确拦住真正的提权面，比一张永远不完整的白名单可靠。
    /// </remarks>
    public static string? ValidateEnvironment(IReadOnlyDictionary<string, string>? environment)
    {
        if (environment is null || environment.Count == 0)
            return null;

        foreach (var key in environment.Keys)
        {
            foreach (var denied in DeniedEnvironmentKeys)
            {
                if (string.Equals(key, denied, StringComparison.OrdinalIgnoreCase))
                    return InfrastructureStrings.ElevationEnvDenied(key);
            }
        }
        return null;
    }

    // 大小上限：见 MaxPayloadBytes 注释（防提权进程写出巨型结果把主进程 OOM）。
    private static void EnsurePayloadSize(string path)
    {
        var length = new FileInfo(path).Length;
        if (length > MaxPayloadBytes)
            throw new InvalidOperationException(InfrastructureStrings.ElevationPayloadTooLarge(length, MaxPayloadBytes));
    }

    // 原子写：同目录 `.tmp` 写完再 Move（Move 覆盖语义由 File.Move(overwrite) 保证）。
    // 用 SecureFile 而不是 File.WriteAllText：request.json 里带着注入子进程的环境变量，
    // result.json 可能含命令输出，都不该同机可读（0600）。
    private static void WriteAtomic(string path, string json)
    {
        var tmp = path + ".tmp";
        SecureFile.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
        // Move 保留了 tmp 的权限位，但某些文件系统上 rename 会重置 ACL，补一刀更稳。
        SecureFile.RestrictFile(path);
    }
}

/// <summary>
/// 提权请求（主进程 → helper）。字段与 <c>CommandRequest</c> 同构，<b>不携带命令行字符串</b>。
/// </summary>
public sealed record ElevationRequest
{
    /// <summary>协议版本。</summary>
    public int Schema { get; init; } = ElevationProtocol.SchemaVersion;

    /// <summary>一次性令牌（与命令行参数互为校验，防同机其他进程投递）。</summary>
    public string Token { get; init; } = string.Empty;

    /// <summary>执行模式：<c>run</c>=等退出并回传输出；<c>spawn</c>=只回传 PID。</summary>
    public string Mode { get; init; } = "run";

    /// <summary>可执行文件全路径或 PATH 内命令名。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>参数数组（helper 逐项加入 `ArgumentList`，绝不拼 shell）。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>工作目录（null=helper 进程当前目录）。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>附加环境变量（白名单，不继承主进程全部环境——避免凭据随提权进程扩散）。</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>helper 侧执行软超时（秒）：超过则树杀并标记 TimedOut。</summary>
    public int TimeoutSeconds { get; init; } = 120;
}

/// <summary>提权结果（helper → 主进程）。</summary>
public sealed record ElevationResult
{
    /// <summary>协议版本。</summary>
    public int Schema { get; init; } = ElevationProtocol.SchemaVersion;

    /// <summary>退出码（-1=未执行/启动失败）。</summary>
    public int ExitCode { get; init; } = -1;

    /// <summary>标准输出（已截断）。</summary>
    public string StandardOutput { get; init; } = string.Empty;

    /// <summary>标准错误（已截断）。</summary>
    public string StandardError { get; init; } = string.Empty;

    /// <summary>spawn 模式下的子进程 PID（0=未启动/不适用）。</summary>
    public int Pid { get; init; }

    /// <summary>helper 侧错误描述（空=正常执行完）。</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>是否因超时被树杀。</summary>
    public bool TimedOut { get; init; }
}
