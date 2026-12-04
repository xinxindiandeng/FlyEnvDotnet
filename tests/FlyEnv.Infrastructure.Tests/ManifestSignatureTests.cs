using System.IO;
using System.Security.Cryptography;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Download;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 签名版本清单校验测试（P7 步骤 4 / 验收 7）。
/// 覆盖：合法签名通过、篡改签名拒绝（fail-closed）、未配置公钥跳过、
/// DiffUpdater 验签失败拒绝并清理输出目录（不下载任何文件）。
/// </summary>
public class ManifestSignatureTests
{
    // 生成 ECDSA P-256 密钥对，对清单规范化载荷签名，返回 (公钥 SPKI, 签名)。
    private static (string PublicKey, string Signature) Sign(PackageManifest manifest)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sig = ecdsa.SignData(DownloadVerifier.CanonicalManifestPayload(manifest), HashAlgorithmName.SHA256);
        return (Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(sig));
    }

    private static PackageManifest Manifest(string version = "1.0")
        => new()
        {
            Version = version,
            Files = new[]
            {
                new PackageManifestFile { RelativePath = "a", Sha256 = "x" },
                new PackageManifestFile { RelativePath = "b", Sha256 = "y" },
            },
        };

    // ---------- DownloadVerifier.VerifyManifestSignature ----------

    [Fact(DisplayName = "合法签名 → 通过")]
    public void ValidSignature_Should_Pass()
    {
        var verifier = new DownloadVerifier();
        var manifest = Manifest();
        var (pub, sig) = Sign(manifest);
        manifest = manifest with { Signature = sig };

        verifier.VerifyManifestSignature(manifest, pub).Should().BeTrue();
    }

    [Fact(DisplayName = "篡改签名 → 拒绝 (fail-closed)")]
    public void TamperedSignature_Should_Reject()
    {
        var verifier = new DownloadVerifier();
        var manifest = Manifest();
        var (pub, _) = Sign(manifest);
        manifest = manifest with { Signature = "dGFtcGVyZWQK" }; // 伪造签名

        verifier.VerifyManifestSignature(manifest, pub).Should().BeFalse();
    }

    [Fact(DisplayName = "未配置公钥 → 跳过（true）")]
    public void NoPublicKey_Should_Skip()
    {
        var verifier = new DownloadVerifier();
        var manifest = Manifest(); // 无签名

        verifier.VerifyManifestSignature(manifest, null).Should().BeTrue();
        verifier.VerifyManifestSignature(manifest, "  ").Should().BeTrue();
    }

    [Fact(DisplayName = "公钥已配置但签名缺失 → 拒绝")]
    public void ConfiguredKey_MissingSignature_Should_Reject()
    {
        var verifier = new DownloadVerifier();
        var manifest = Manifest();
        var (pub, _) = Sign(manifest);

        verifier.VerifyManifestSignature(manifest with { Signature = null }, pub).Should().BeFalse();
    }

    // ---------- DiffUpdater：验签失败拒绝并清理 ----------

    [Fact(DisplayName = "DiffUpdater：合法签名 → 差分成功")]
    public async Task DiffUpdater_ValidSignature_Should_Apply()
    {
        var root = Path.Combine(Path.GetTempPath(), "mssig-" + Guid.NewGuid().ToString("N"));
        try
        {
            var oldDir = Path.Combine(root, "old");
            var newDir = Path.Combine(root, "new");
            Directory.CreateDirectory(oldDir);
            File.WriteAllBytes(Path.Combine(oldDir, "a"), new byte[] { 1 });

            var installed = new PackageManifest { Files = new[] { new PackageManifestFile { RelativePath = "a", Sha256 = "same" } } };
            var target = new PackageManifest
            {
                Files = new[]
                {
                    new PackageManifestFile { RelativePath = "a", Sha256 = "same" },
                    new PackageManifestFile { RelativePath = "b", Sha256 = "x" },
                },
            };
            var (pub, sig) = Sign(target);
            target = target with { Signature = sig };

            var stub = new RecordingDownloadStub();
            var updater = new DiffUpdater(new ManifestDiffProvider(), stub, new DownloadVerifier(), pub);

            var result = await updater.ApplyAsync(installed, oldDir, target, "http://m/pkg", newDir, null, CancellationToken.None);

            result.IsDiff.Should().BeTrue();
            result.Succeeded.Should().BeTrue();
            stub.RequestedUrls.Should().Equal("http://m/pkg/b"); // 验签通过后才下载
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "DiffUpdater：篡改签名 → 拒绝且清理输出目录、不下载")]
    public async Task DiffUpdater_TamperedSignature_Should_Reject_And_Clean()
    {
        var root = Path.Combine(Path.GetTempPath(), "mssig-" + Guid.NewGuid().ToString("N"));
        try
        {
            var oldDir = Path.Combine(root, "old");
            var newDir = Path.Combine(root, "new");
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(newDir);
            File.WriteAllBytes(Path.Combine(newDir, "junk"), new byte[] { 9 }); // 预置残留

            var target = new PackageManifest { Files = new[] { new PackageManifestFile { RelativePath = "b", Sha256 = "x" } } };
            var (pub, _) = Sign(target);
            target = target with { Signature = "dGFtcGVyZWQK" }; // 伪造签名

            var installed = new PackageManifest { Files = new[] { new PackageManifestFile { RelativePath = "a", Sha256 = "same" } } };
            var stub = new RecordingDownloadStub();
            var updater = new DiffUpdater(new ManifestDiffProvider(), stub, new DownloadVerifier(), pub);

            var result = await updater.ApplyAsync(installed, oldDir, target, "http://m/pkg", newDir, null, CancellationToken.None);

            result.IsDiff.Should().BeTrue();
            result.Succeeded.Should().BeFalse();
            result.Error.Should().Be("manifest signature invalid");
            stub.RequestedUrls.Should().BeEmpty(); // 未发起任何下载
            Directory.Exists(newDir).Should().BeFalse(); // 输出目录已清理
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // 下载桩：按 URL 落盘并记录请求 URL。
    private sealed class RecordingDownloadStub : IDownloadService
    {
        public List<string> RequestedUrls { get; } = new();
        public Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            RequestedUrls.Add(request.Item.Url);
            var name = Path.GetFileName(request.Item.Url);
            File.WriteAllBytes(Path.Combine(request.DestinationDir, name), new byte[] { 0 });
            return Task.FromResult(new DownloadResult
            {
                Succeeded = true,
                LocalPath = Path.Combine(request.DestinationDir, name),
            });
        }
    }
}