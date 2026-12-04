using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Json;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Sources;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// X2 扩展仓库测试（P2 验收清单 6）。
/// 场景：
/// 1. 索引 JSON 正常拉取 → 返回版本列表
/// 2. 第一个镜像失败 → failover 到第二个镜像
/// 3. 全部镜像失败 → 返回空列表（降级不抛）
/// </summary>
public class ExtensionRepositorySourceTests
{
    /// <summary>正常拉取索引 JSON → 返回版本列表。</summary>
    [Fact(DisplayName = "X2 索引拉取：正常 JSON → 返回版本列表")]
    public async Task Fetch_NormalJson_ReturnsVersions()
    {
        var indexJson = JsonSerializer.Serialize(new ExtensionIndex
        {
            Format = "1",
            Name = "test-repo",
            Versions = new System.Collections.Generic.List<ExtensionIndexEntry>
            {
                new() { Version = "1.0.0", Url = "https://example.com/pkg-1.0.0.zip", Sha256 = "abc" },
                new() { Version = "2.0.0", Url = "https://example.com/pkg-2.0.0.zip", Sha256 = "def" },
            },
        }, FlyEnvJsonContext.Default.ExtensionIndex);

        var handler = new StubHttpHandler(indexJson, HttpStatusCode.OK);
        var http = new HttpClient(handler);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.test",
            IndexUrls = new[] { "https://mirror.example.com/index.json" },
        };
        var source = new ExtensionRepositorySource(http, config);

        var query = new PackageQuery
        {
            App = new Core.ModuleContracts.ModuleFlag("nginx"),
            Os = PlatformId.Linux,
            Arch = "x64",
            Libc = "glibc",
        };

        var versions = await source.FetchVersionsAsync(query, CancellationToken.None);
        versions.Should().HaveCount(2);
        versions.Should().Contain(v => v.Version == "1.0.0" && v.Url == "https://example.com/pkg-1.0.0.zip");
        versions.Should().Contain(v => v.Version == "2.0.0" && v.SourceId == "ext.test");
    }

    /// <summary>第一个镜像失败 → failover 到第二个镜像。</summary>
    [Fact(DisplayName = "X2 镜像 failover：第一镜像 500 → 第二镜像成功")]
    public async Task Fetch_FirstMirrorFails_FailoverToSecond()
    {
        var indexJson = JsonSerializer.Serialize(new ExtensionIndex
        {
            Format = "1",
            Name = "failover-repo",
            Versions = new System.Collections.Generic.List<ExtensionIndexEntry>
            {
                new() { Version = "3.0.0", Url = "https://example.com/pkg-3.0.0.zip" },
            },
        }, FlyEnvJsonContext.Default.ExtensionIndex);

        // 第一个请求返回 500，第二个返回正常 JSON
        var handler = new StubHttpHandler(indexJson, HttpStatusCode.InternalServerError);
        handler.SecondResponseJson = indexJson;
        handler.SecondResponseCode = HttpStatusCode.OK;
        var http = new HttpClient(handler);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.failover",
            IndexUrls = new[] { "https://mirror1.example.com/index.json", "https://mirror2.example.com/index.json" },
        };
        var source = new ExtensionRepositorySource(http, config);

        var query = new PackageQuery
        {
            App = new Core.ModuleContracts.ModuleFlag("redis"),
            Os = PlatformId.Linux,
            Arch = "x64",
            Libc = "glibc",
        };

        var versions = await source.FetchVersionsAsync(query, CancellationToken.None);
        versions.Should().HaveCount(1);
        versions[0].Version.Should().Be("3.0.0");
    }

    /// <summary>全部镜像失败 → 返回空列表（降级不抛）。</summary>
    [Fact(DisplayName = "X2 全部镜像失败 → 返回空列表（降级不抛）")]
    public async Task Fetch_AllMirrorsFail_ReturnsEmpty()
    {
        var handler = new StubHttpHandler("{}", HttpStatusCode.InternalServerError);
        var http = new HttpClient(handler);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.dead",
            IndexUrls = new[] { "https://mirror1.example.com/index.json", "https://mirror2.example.com/index.json" },
        };
        var source = new ExtensionRepositorySource(http, config);

        var query = new PackageQuery
        {
            App = new Core.ModuleContracts.ModuleFlag("mysql"),
            Os = PlatformId.Linux,
            Arch = "x64",
            Libc = "glibc",
        };

        var versions = await source.FetchVersionsAsync(query, CancellationToken.None);
        versions.Should().BeEmpty();
    }

    /// <summary>配置公钥 + 索引携带有效签名 → 正常返回版本（X2/I4 fail-closed 前提）。</summary>
    [Fact(DisplayName = "X2 签名：公钥配置 + 签名有效 → 返回版本列表")]
    public async Task Fetch_SignedIndex_ValidSignature_ReturnsVersions()
    {
        var (publicKey, json) = BuildSignedIndex("signed-repo", "1.0.0");
        var handler = new StubHttpHandler(json, HttpStatusCode.OK);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.signed",
            IndexUrls = new[] { "https://mirror.example.com/index.json" },
            PublicKey = publicKey,
        };
        var source = new ExtensionRepositorySource(new HttpClient(handler), config);

        var versions = await source.FetchVersionsAsync(NewQuery(), CancellationToken.None);
        versions.Should().HaveCount(1);
        versions[0].Version.Should().Be("1.0.0");
    }

    /// <summary>公钥配置 + 索引被篡改（签名不匹配）→ 拒绝（空列表，fail-closed）。</summary>
    [Fact(DisplayName = "X2 签名：索引篡改 → 签名校验失败 → 空列表（fail-closed）")]
    public async Task Fetch_SignedIndex_Tampered_ReturnsEmpty()
    {
        var (_, json) = BuildSignedIndex("signed-repo", "1.0.0");
        // 篡改：替换版本号（签名不再覆盖实际内容）。
        json = json.Replace("1.0.0", "9.9.9", StringComparison.Ordinal);
        var handler = new StubHttpHandler(json, HttpStatusCode.OK);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.signed",
            IndexUrls = new[] { "https://mirror.example.com/index.json" },
            PublicKey = _lastPublicKey,
        };
        var source = new ExtensionRepositorySource(new HttpClient(handler), config);

        var versions = await source.FetchVersionsAsync(NewQuery(), CancellationToken.None);
        versions.Should().BeEmpty();
    }

    /// <summary>公钥配置 + 索引无签名字段 → 拒绝（空列表，fail-closed）。</summary>
    [Fact(DisplayName = "X2 签名：签名缺失 → 空列表（fail-closed）")]
    public async Task Fetch_SignedIndex_MissingSignature_ReturnsEmpty()
    {
        var (publicKey, _) = BuildSignedIndex("signed-repo", "1.0.0");
        // 无签名索引（P2 时代的合法格式，在公钥配置下必须被拒绝）。
        var json = JsonSerializer.Serialize(new ExtensionIndex
        {
            Format = "1",
            Name = "signed-repo",
            Versions = new System.Collections.Generic.List<ExtensionIndexEntry>
            {
                new() { Version = "1.0.0", Url = "https://example.com/pkg-1.0.0.zip" },
            },
        }, FlyEnvJsonContext.Default.ExtensionIndex);

        var handler = new StubHttpHandler(json, HttpStatusCode.OK);
        var config = new ExtensionRepositoryConfig
        {
            SourceId = "ext.signed",
            IndexUrls = new[] { "https://mirror.example.com/index.json" },
            PublicKey = publicKey,
        };
        var source = new ExtensionRepositorySource(new HttpClient(handler), config);

        var versions = await source.FetchVersionsAsync(NewQuery(), CancellationToken.None);
        versions.Should().BeEmpty();
    }

    // 最近一次 BuildSignedIndex 的公钥（篡改用例复用同钥）。
    private static string _lastPublicKey = string.Empty;

    /// <summary>构造带 ECDSA 签名的索引 JSON（签名 over 规范化载荷，与验证端共用算法）。</summary>
    private static (string PublicKey, string Json) BuildSignedIndex(string name, string version)
    {
        var index = new ExtensionIndex
        {
            Format = "1",
            Name = name,
            Versions = new System.Collections.Generic.List<ExtensionIndexEntry>
            {
                new() { Version = version, Url = "https://example.com/pkg-" + version + ".zip" },
            },
        };

        using var ecdsa = System.Security.Cryptography.ECDsa.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        _lastPublicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var signature = Convert.ToBase64String(ecdsa.SignData(
            Security.RepositorySignatureVerifier.CanonicalPayload(index),
            System.Security.Cryptography.HashAlgorithmName.SHA256));

        var json = JsonSerializer.Serialize(index with { Signature = signature },
            FlyEnvJsonContext.Default.ExtensionIndex);
        return (_lastPublicKey, json);
    }

    /// <summary>复用查询对象（签名用例同构）。</summary>
    private static PackageQuery NewQuery() => new()
    {
        App = new Core.ModuleContracts.ModuleFlag("nginx"),
        Os = PlatformId.Linux,
        Arch = "x64",
        Libc = "glibc",
    };

    /// <summary>
    /// 简单 HTTP 桩：第一次请求返回 FirstResponse，第二次返回 SecondResponse。
    /// </summary>
    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private int _callCount;
        private readonly string _firstJson;
        private readonly HttpStatusCode _firstCode;

        public string? SecondResponseJson { get; set; }
        public HttpStatusCode SecondResponseCode { get; set; } = HttpStatusCode.OK;

        internal StubHttpHandler(string firstJson, HttpStatusCode firstCode)
        {
            _firstJson = firstJson;
            _firstCode = firstCode;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _callCount++;
            var (json, code) = _callCount == 1
                ? (_firstJson, _firstCode)
                : (SecondResponseJson ?? _firstJson, SecondResponseCode);

            var response = new HttpResponseMessage(code)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }
}
