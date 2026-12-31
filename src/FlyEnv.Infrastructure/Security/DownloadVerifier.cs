using System.Security.Cryptography;
using System.Text;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Infrastructure.Security;

/// <summary>
/// 下载校验（I4 / 安全编码 §9）。
/// SHA256 比对 + 包清单签名校验（P7 验收 7）；禁止未校验即解压。
/// </summary>
public sealed class DownloadVerifier : IDownloadVerifier
{
    /// <inheritdoc />
    public string ComputeSha256(Stream stream)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <inheritdoc />
    /// <remarks>
    /// 期望哈希为空 → **返回 false（fail-closed）**，不再"视为通过"。
    /// 以前返回 true，"没有哈希"与"校验通过"在结果上完全一样（等于没校验）；
    /// 需要放行无哈希源的调用方应在 DownloadRequest 上显式声明，而不是让校验器假装通过。
    /// </remarks>
    public Task<bool> VerifySha256Async(string filePath, string? expected, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return Task.FromResult(false);
        if (!File.Exists(filePath))
            return Task.FromResult(false);

        using var sha = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        var hash = sha.ComputeHash(fs); // 同步计算（加密操作，体量可控）
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        return Task.FromResult(string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    /// <remarks>
    /// fail-closed：公钥已配置时签名缺失/格式错误/不匹配一律拒绝；
    /// 公钥为空 → 未配置，跳过（与索引签名 PublicKey 语义一致）。
    /// </remarks>
    public bool VerifyManifestSignature(PackageManifest? manifest, string? publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64))
            return true; // 未配置公钥 → 跳过
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Signature))
            return false; // fail-closed：载荷或签名缺失即拒绝

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return ecdsa.VerifyData(
                CanonicalManifestPayload(manifest),
                Convert.FromBase64String(manifest.Signature),
                HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; } // Base64 非法
        catch (CryptographicException) { return false; } // 公钥/签名非法
    }

    /// <summary>
    /// 规范化清单载荷：Version + 按相对路径排序的每文件 "RelativePath\0Sha256" 行（UTF8）。
    /// 确定性且 AOT 安全（不依赖反射序列化），生产签名端与校验端共用同一字节。
    /// </summary>
    public static byte[] CanonicalManifestPayload(PackageManifest manifest)
    {
        var sb = new StringBuilder();
        sb.Append(manifest.Version).Append('\n');
        foreach (var f in manifest.Files.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
            sb.Append(f.RelativePath).Append('\0').Append(f.Sha256.Trim()).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
