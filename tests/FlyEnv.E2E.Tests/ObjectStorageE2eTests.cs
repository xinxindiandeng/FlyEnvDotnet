using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 对象存储类别：MinIO。
/// </summary>
/// <remarks>
/// 判据必须走「写 → 读 → 核对 → 删 → 再读」的完整往返，而不是只看健康检查返回 200。
/// <para>
/// 为什么不能只做「未签名请求被拒」（这是上一版的判据）：它证明的是「鉴权层在」，
/// 一个只实现了鉴权、把对象写进内存就丢的实现同样能通过。真正要证明的是
/// <b>对象被真的存下来了、再取出来还是同一份字节</b>——那需要签名后真的写一次。
/// </para>
/// <para>
/// 为什么要手写 SigV4（见 <see cref="S3Lite"/>）：S3 的写操作必须签名，而签名错误
/// 与服务故障的表现都是 <c>403</c>。签名算法本身由 <see cref="S3SignatureTests"/>
/// 用 AWS 公开样例钉死，所以这里出现的 403 只可能是服务侧的问题。
/// </para>
/// <para>
/// 凭据来自产品自己的环境注入（<c>ModuleEnvironmentContributions</c> 给 minio 子进程
/// 设了 <c>MINIO_ROOT_USER/PASSWORD</c>）——用产品注入的那一对，等于顺带验证了
/// 「环境注入真的生效」：注入丢了，这里的签名会以 403 失败。
/// </para>
/// </remarks>
public sealed class MinioFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "minio";

    /// <inheritdoc />
    protected override string SceneName => "storage-minio";

    /// <summary>S3 API 端口（档案里写死 127.0.0.1:9000）。</summary>
    public const int Port = 9000;

    /// <summary>产品注入给 minio 子进程的 Access Key（见 ModuleEnvironmentContributions）。</summary>
    public const string AccessKey = "flyenv";

    /// <summary>产品注入给 minio 子进程的 Secret Key。</summary>
    public const string SecretKey = "flyenv123";

    /// <summary>签名用的端点（与 profile 的 <c>--address</c> 一致）。</summary>
    public static string Endpoint => string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{Port}");

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/minio/health/live")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "MinIO 的健康检查必须返回 200；正文：" + CliResult.Clip(probe.Body, 400));
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        // minio 最常见的启动失败原因是数据目录不存在：把实际布局打出来，一眼能看出来。
        var data = Path.Combine(ModuleRoot(), "data");
        return Task.FromResult<string?>(
            $"数据目录 {data} 存在={Directory.Exists(data)}；" +
            $"安装目录一级项：{CliResult.Clip(string.Join(", ", Directory.Exists(ModuleRoot()) ? Directory.EnumerateFileSystemEntries(ModuleRoot()).Select(Path.GetFileName) : []), 400)}");
    }
}

/// <summary>MinIO 真链路：鉴权形态、对象往返、重启后仍在。</summary>
public sealed class ObjectStorageE2eTests : IClassFixture<MinioFixture>
{
    private readonly MinioFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public ObjectStorageE2eTests(MinioFixture fixture) => _fixture = fixture;

    /// <summary>匿名请求必须被 S3 鉴权层以 XML 错误拒绝。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 这条同时证明三件事：S3 API 路由在、鉴权层在、错误响应是标准 S3 形态。
    /// 如果返回 200，说明这个端口上跑的根本不是 S3 服务（或者鉴权被关掉了）。
    /// </remarks>
    [E2eFact]
    public async Task AnonymousRequest_IsRejectedWithS3Error()
    {
        var probe = await E2eEnvironment.GetAsync(Url("/"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(
            403, "未签名的 S3 请求必须被拒绝（403）；返回 200 说明鉴权层没在工作：" +
            CliResult.Clip(probe.Body, 600));

        probe.Body.Should().Contain(
            "AccessDenied", "错误正文必须是 S3 的 XML 错误码；实际：" + CliResult.Clip(probe.Body, 600));
        probe.Body.Should().Contain(
            "<Error", "必须是 S3 风格的 XML 错误体，而不是 HTML 错误页；实际：" + CliResult.Clip(probe.Body, 600));
    }

    /// <summary>建桶 → 写对象 → 读回同一份字节 → 删除 → 再读必须 404。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 这是本类别唯一能证明「对象真的被存下来」的判据：只断言 PUT 返回 200 的话，
    /// 一个「收下就丢」的实现照样过。读回正文逐字相等，才把「存了」变成事实。
    /// </remarks>
    [E2eFact]
    public async Task ObjectRoundTrip_ThroughSignedS3Api()
    {
        var bucket = "e2e-bucket-" + Guid.NewGuid().ToString("N")[..8];
        var key = "docs/obj-" + Guid.NewGuid().ToString("N")[..8] + ".txt";
        var content = "s3-body-" + Guid.NewGuid().ToString("N");

        var create = await SendAsync(HttpMethod.Put, "/" + bucket, null).ConfigureAwait(false);
        create.Status.Should().Be(
            200, "建桶必须成功（403 说明签名或凭据不对，409 说明桶名冲突）；正文：" +
            CliResult.Clip(create.Body, 600));

        var put = await SendAsync(HttpMethod.Put, "/" + bucket + "/" + key, content).ConfigureAwait(false);
        put.Status.Should().Be(200, "写对象必须成功；正文：" + CliResult.Clip(put.Body, 600));

        var get = await SendAsync(HttpMethod.Get, "/" + bucket + "/" + key, null).ConfigureAwait(false);
        get.Status.Should().Be(200, "刚写入的对象必须能读回；正文：" + CliResult.Clip(get.Body, 600));
        get.Body.Should().Be(
            content,
            "取回的必须是写入的那份字节，逐字相同 —— 只断言 200 的话，一个「收下就丢」的实现也能过");

        var delete = await SendAsync(HttpMethod.Delete, "/" + bucket + "/" + key, null).ConfigureAwait(false);
        delete.Status.Should().Be(204, "删除对象必须返回 204；正文：" + CliResult.Clip(delete.Body, 600));

        var gone = await SendAsync(HttpMethod.Get, "/" + bucket + "/" + key, null).ConfigureAwait(false);
        gone.Status.Should().Be(404, "删掉的对象必须读不到；返回 200 说明删除只是显示效果");
        gone.Body.Should().Contain(
            "NoSuchKey", "删除后再读必须给出 S3 的 NoSuchKey 错误码，而不是空正文；实际：" +
            CliResult.Clip(gone.Body, 600));
    }

    /// <summary>重启服务后对象仍在：证明数据落在数据目录，不是进程内存。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 这条与 Redis/MySQL 的「重启后还在」同一语义，但多一层意义：
    /// minio 的启动参数里带 <c>{root}/data</c>，如果 <c>{root}</c> 被解析成临时目录，
    /// 数据会在每次启动后消失——那种缺陷只有重启一次才看得见。
    /// </remarks>
    [E2eFact]
    public async Task ObjectSurvivesServiceRestart()
    {
        var bucket = "e2e-persist-" + Guid.NewGuid().ToString("N")[..8];
        var key = "keep.txt";
        var content = "persist-" + Guid.NewGuid().ToString("N");

        var create = await SendAsync(HttpMethod.Put, "/" + bucket, null).ConfigureAwait(false);
        create.Status.Should().Be(200, "建桶必须成功；正文：" + CliResult.Clip(create.Body, 600));

        var put = await SendAsync(HttpMethod.Put, "/" + bucket + "/" + key, content).ConfigureAwait(false);
        put.Status.Should().Be(200, "写对象必须成功；正文：" + CliResult.Clip(put.Body, 600));

        // 重启判据的前提是「真的停过」：RestartAsync 里 stop 失败会直接抛，不会静默继续。
        await _fixture.RestartAsync().ConfigureAwait(false);

        var get = await SendAsync(HttpMethod.Get, "/" + bucket + "/" + key, null).ConfigureAwait(false);
        get.Status.Should().Be(
            200, "重启后对象必须还能读到；404 说明数据没落到 {root}/data（或每次启动都重建数据目录）；" +
            "正文：" + CliResult.Clip(get.Body, 600));
        get.Body.Should().Be(content, "重启后读回的字节必须与重启前写入的完全一致");
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{MinioFixture.Port}{path}");

    private static Task<HttpProbe> SendAsync(HttpMethod method, string path, string? body)
        => S3Lite.SendAsync(MinioFixture.Endpoint, method, path, body, MinioFixture.AccessKey, MinioFixture.SecretKey);
}
