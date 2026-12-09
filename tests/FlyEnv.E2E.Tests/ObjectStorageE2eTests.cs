using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 对象存储类别：MinIO。
/// </summary>
/// <remarks>
/// 为什么判据不是"能上传一个对象"：S3 的写操作需要 AWS SigV4 签名，
/// 在测试里手写一份签名器，出问题时很难分清"签名算错了"还是"服务坏了"——
/// 那种红会把人引向错误的结论。
/// <para>
/// 改用两条更强的、且与签名无关的判据：
/// ① <c>/minio/health/live</c> 返回 200 —— 进程真的在服务健康检查；
/// ② 未签名的 <c>GET /</c> 必须返回 <c>403</c> 且正文是 S3 的 XML 错误（<c>AccessDenied</c>）。
/// 第 ② 条是关键：一个只会回 200 的空壳过不了它——只有真的实现了 S3 鉴权层，
/// 才会以这个特定的 XML 结构拒绝匿名请求。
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

/// <summary>MinIO 真链路：健康检查 + S3 鉴权层对匿名请求的拒绝形态。</summary>
public sealed class ObjectStorageE2eTests : IClassFixture<MinioFixture>
{
    private readonly MinioFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public ObjectStorageE2eTests(MinioFixture fixture) => _fixture = fixture;

    /// <summary>健康检查必须是 S3 服务自己的应答，不是某个通用 200。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task HealthEndpointReportsLive()
    {
        var probe = await E2eEnvironment
            .GetAsync(Url("/minio/health/live"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 400));
    }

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

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{MinioFixture.Port}{path}");
}
