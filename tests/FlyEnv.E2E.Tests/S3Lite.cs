using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 极简 S3 客户端（AWS Signature V4）：只够「建桶 / 写对象 / 读对象 / 删对象」。
/// </summary>
/// <remarks>
/// 为什么手写签名而不引 AWSSDK.S3：这里要验的是「产品装出来的那个 minio
/// 真的实现了 S3 的读写语义」。用官方 SDK 去连，验的是「SDK 能不能连上」，
/// 而且会给 e2e 工程加一份与产品无关的依赖（本工程刻意保持黑盒、零产品引用）。
/// <para>
/// 算法与 AWS 公开样例逐位对齐（见 <see cref="S3SignatureTests"/>）：两条样例分别覆盖
/// GET 与 PUT、以及「多头部 + 非空 payload」的签名路径。这样「签名算错了」与「服务坏了」
/// 能分开——前者在本地一条单测就能红，不必推到 CI 上用 10 分钟去试错。
/// </para>
/// <para>
/// 路径编码按段走 <see cref="Uri.EscapeDataString"/>。它保留的字符集
/// （<c>-_.!*'()</c>）比 S3 要求的 unreserved 略宽，但本文件只生成
/// <c>[a-z0-9-]</c> 的桶名与 <c>[a-z0-9.-]</c> 的对象键，不触及那些差异字符；
/// 一旦将来要放含空格/中文的键，这里必须换成严格编码器。
/// </para>
/// </remarks>
internal static class S3Lite
{
    /// <summary>MinIO 的默认签名区域（它不校验区域，但签名串里必须有一个稳定值）。</summary>
    public const string Region = "us-east-1";

    private const string Service = "s3";
    private const string Algorithm = "AWS4-HMAC-SHA256";

    // 与 E2eEnvironment 同一个理由：127.0.0.1 不该走系统代理，
    // 否则请求会被转到代理再回来，拿到的就不是本机 minio 的应答。
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>发一个已签名的 S3 请求（时间取当前 UTC）。</summary>
    /// <param name="endpoint">host:port（如 <c>127.0.0.1:9000</c>）。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">路径（以 <c>/</c> 开头，path-style 寻址：<c>/桶/键</c>）。</param>
    /// <param name="body">请求正文（null=空正文）。</param>
    /// <param name="accessKey">Access Key。</param>
    /// <param name="secretKey">Secret Key。</param>
    /// <returns>探测结果。</returns>
    public static Task<HttpProbe> SendAsync(
        string endpoint, HttpMethod method, string path, string? body, string accessKey, string secretKey)
        => SendAsync(endpoint, method, path, body, accessKey, secretKey, DateTime.UtcNow);

    /// <summary>发一个已签名的 S3 请求（时间显式给出，供确定性测试用）。</summary>
    /// <param name="endpoint">host:port。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">路径。</param>
    /// <param name="body">请求正文（null=空正文）。</param>
    /// <param name="accessKey">Access Key。</param>
    /// <param name="secretKey">Secret Key。</param>
    /// <param name="utcNow">签名用的时间（签名只对 ±15 分钟的时钟偏移有效）。</param>
    /// <returns>探测结果。</returns>
    public static async Task<HttpProbe> SendAsync(
        string endpoint, HttpMethod method, string path, string? body,
        string accessKey, string secretKey, DateTime utcNow)
    {
        var payload = body is null ? [] : Encoding.UTF8.GetBytes(body);
        var payloadHash = Hex(SHA256.HashData(payload));
        var amzDate = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        // 只签这三个头：host 是必须的（它把签名钉在这个端点），
        // x-amz-content-sha256 让服务端能校验正文没被改，x-amz-date 防重放。
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = endpoint,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = amzDate,
        };

        var signature = Sign(
            method.Method, CanonicalUri(path), string.Empty, headers, payloadHash, secretKey, amzDate, dateStamp);

        using var request = new HttpRequestMessage(method, "http://" + endpoint + path);
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Algorithm} Credential={accessKey}/{dateStamp}/{Region}/{Service}/aws4_request, " +
                $"SignedHeaders={SignedHeaders(headers)}, Signature={signature}"));

        if (body is not null)
            request.Content = new ByteArrayContent(payload);

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
            responseHeaders[header.Key] = string.Join(", ", header.Value);

        return new HttpProbe((int)response.StatusCode, text, responseHeaders);
    }

    /// <summary>
    /// 计算 SigV4 签名（纯函数，便于用 AWS 公开样例逐位校验）。
    /// </summary>
    /// <param name="method">HTTP 方法（大写）。</param>
    /// <param name="canonicalUri">已编码的规范 URI。</param>
    /// <param name="canonicalQuery">规范查询串（无则空串）。</param>
    /// <param name="headers">参与签名的头（名字必须小写）。</param>
    /// <param name="payloadHash">正文的 SHA256 十六进制。</param>
    /// <param name="secretKey">Secret Key。</param>
    /// <param name="amzDate">形如 <c>20130524T000000Z</c>。</param>
    /// <param name="dateStamp">形如 <c>20130524</c>。</param>
    /// <returns>十六进制签名。</returns>
    internal static string Sign(
        string method,
        string canonicalUri,
        string canonicalQuery,
        IReadOnlyDictionary<string, string> headers,
        string payloadHash,
        string secretKey,
        string amzDate,
        string dateStamp)
    {
        // 规范头必须按名字排序、且每行以 \n 结尾（末尾那个 \n 是格式的一部分）。
        var canonicalHeaders = string.Concat(
            headers.Keys.OrderBy(key => key, StringComparer.Ordinal)
                .Select(key => key + ":" + headers[key] + "\n"));

        // 注意：canonicalHeaders 自己已以 \n 结尾，再拼一个分隔符就得到规范要求的空行。
        var canonicalRequest = string.Join(
            '\n', method, canonicalUri, canonicalQuery, canonicalHeaders, SignedHeaders(headers), payloadHash);

        var scope = string.Create(
            CultureInfo.InvariantCulture, $"{dateStamp}/{Region}/{Service}/aws4_request");
        var stringToSign = string.Join(
            '\n', Algorithm, amzDate, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))));

        // 派生密钥：AWS4+secret → 日期 → 区域 → 服务 → aws4_request，逐级 HMAC。
        var key = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), dateStamp);
        key = Hmac(key, Region);
        key = Hmac(key, Service);
        key = Hmac(key, "aws4_request");
        return Hex(Hmac(key, stringToSign));
    }

    /// <summary>规范 URI：按 <c>/</c> 分段编码（段内的 <c>/</c> 不能被编码掉）。</summary>
    /// <param name="path">原始路径。</param>
    /// <returns>编码后的路径。</returns>
    internal static string CanonicalUri(string path)
        => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>参与签名的头名（小写、分号分隔、已排序）。</summary>
    /// <param name="headers">头字典。</param>
    /// <returns>SignedHeaders 值。</returns>
    private static string SignedHeaders(IReadOnlyDictionary<string, string> headers)
        => string.Join(';', headers.Keys.OrderBy(key => key, StringComparer.Ordinal));

    private static byte[] Hmac(byte[] key, string data)
        => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
