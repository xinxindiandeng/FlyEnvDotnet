namespace FlyEnv.E2ETests;

/// <summary>
/// SigV4 签名器的自证：用 AWS 官方文档公布的样例逐位比对。
/// </summary>
/// <remarks>
/// 为什么这组用例不用门控（<see cref="E2eFactAttribute"/>）也要存在：
/// 签名错的表现是 <c>403 SignatureDoesNotMatch</c>——那和「minio 坏了」「凭据不对」
/// 长得一模一样。如果不在这里把算法钉死，一个签名 bug 会被误读成产品缺陷，
/// 然后去改不该改的地方。
/// <para>
/// 两条样例来自 AWS 文档的「Example: GET Object」与「Example: PUT Object」：
/// 前者覆盖 GET + Range 头 + 空正文，后者覆盖 PUT + 多头部 + 非空正文。
/// 两个向量同时通过，说明「规范请求拼装 / 派生密钥 / 排序与编码」三处都没偏。
/// </para>
/// <para>
/// 这两条是纯函数测试：不联网、不起服务，毫秒级，因此在 <c>ci.yml</c> 与
/// <c>e2e.yml</c> 里都会跑——真链路红之前，算法错先在这里红。
/// </para>
/// </remarks>
public sealed class S3SignatureTests
{
    // AWS 文档样例里公开的凭据（不是任何真实账号的密钥）。
    private const string SampleSecret = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
    private const string SampleAmzDate = "20130524T000000Z";
    private const string SampleDateStamp = "20130524";

    // 空正文的 SHA256：这个常量本身也是个锚点，签名串最后一行就是它。
    private const string EmptyPayloadHash =
        "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    /// <summary>AWS 文档「Example: GET Object」的签名必须逐位重现。</summary>
    [Fact]
    public void GetObject_MatchesAwsPublishedExample()
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = "examplebucket.s3.amazonaws.com",
            ["range"] = "bytes=0-9",
            ["x-amz-content-sha256"] = EmptyPayloadHash,
            ["x-amz-date"] = SampleAmzDate,
        };

        var signature = S3Lite.Sign(
            "GET", "/test.txt", string.Empty, headers, EmptyPayloadHash, SampleSecret, SampleAmzDate, SampleDateStamp);

        signature.Should().Be(
            "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
            "AWS 文档公布的 GET Object 样例签名是 f0e8bdb8…；对不上说明规范请求或派生密钥算错了");
    }

    /// <summary>AWS 文档「Example: PUT Object」的签名必须逐位重现（多头部 + 非空正文）。</summary>
    [Fact]
    public void PutObject_MatchesAwsPublishedExample()
    {
        // 正文 "Welcome to Amazon S3." 的 SHA256（文档给出）。
        const string payloadHash = "44ce7dd67c959e0d3524ffac1771dfbba87d2b6b4b4e99e42034a8b803f8b072";

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["date"] = "Fri, 24 May 2013 00:00:00 GMT",
            ["host"] = "examplebucket.s3.amazonaws.com",
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = SampleAmzDate,
            ["x-amz-storage-class"] = "REDUCED_REDUNDANCY",
        };

        // 文档里的键是 test$file.text，$ 在规范 URI 里必须编码成 %24。
        var signature = S3Lite.Sign(
            "PUT", "/test%24file.text", string.Empty, headers, payloadHash, SampleSecret, SampleAmzDate, SampleDateStamp);

        signature.Should().Be(
            "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd",
            "AWS 文档公布的 PUT Object 样例签名是 98ad7217…；对不上说明多头部排序或非空正文的哈希拼装错了");
    }

    /// <summary>规范 URI 必须只编码「段内」字符，不能把路径分隔符 <c>/</c> 一起编码掉。</summary>
    /// <remarks>
    /// 这条看着琐碎，但它错了的表现是「所有带子路径的对象都 403」：
    /// 桶根能读写、<c>/桶/目录/文件</c> 一律签名不匹配。那种红极难反推到「斜杠被编码成 %2F」。
    /// </remarks>
    [Fact]
    public void CanonicalUri_KeepsSlashSeparators_ButEncodesSegmentContent()
    {
        S3Lite.CanonicalUri("/bucket/docs/a b.txt").Should().Be(
            "/bucket/docs/a%20b.txt", "路径分隔符必须保留，段内空格必须编码");

        S3Lite.CanonicalUri("/bucket").Should().Be("/bucket", "单段路径不该被改动");
    }
}
