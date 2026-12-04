using System.Security.Cryptography;
using System.Text.Json;
using FlyEnv.Core.Json;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Infrastructure.Security;

/// <summary>
/// 扩展仓库索引签名验证器（X2/I4，P4 结转）。
/// 规范化载荷 = ExtensionIndex 去除 Signature 后经源生成上下文序列化的 UTF8 字节
/// （源生成属性顺序固定，生产/验证两侧字节一致）；签名 = ECDSA P-256/SHA256（Base64）；
/// 公钥 = Base64(SubjectPublicKeyInfo)。
/// fail-closed：公钥已配置时签名缺失、格式错误或不匹配一律拒绝。
/// </summary>
public static class RepositorySignatureVerifier
{
    /// <summary>
    /// 校验索引签名。
    /// </summary>
    /// <param name="index">拉取到的索引文档。</param>
    /// <param name="publicKeyBase64">配置的公钥（Base64 SPKI）。</param>
    /// <returns>true=签名有效或未配置公钥的调用方语义由调用方决定；false=任何不满足条件。</returns>
    public static bool Verify(ExtensionIndex? index, string publicKeyBase64)
    {
        // fail-closed：载荷或签名缺失即拒绝（不降级放行）。
        if (string.IsNullOrWhiteSpace(publicKeyBase64) || index is null || string.IsNullOrWhiteSpace(index.Signature))
            return false;

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return ecdsa.VerifyData(
                CanonicalPayload(index),
                Convert.FromBase64String(index.Signature),
                HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; } // Base64 非法
        catch (CryptographicException) { return false; } // 公钥/签名非法
    }

    /// <summary>规范化载荷：去除 Signature 字段后源生成序列化（确定性，供生产端签名与验证端共用）。</summary>
    public static byte[] CanonicalPayload(ExtensionIndex index)
        => JsonSerializer.SerializeToUtf8Bytes(new ExtensionIndex
        {
            Format = index.Format,
            Name = index.Name,
            Versions = index.Versions,
        }, FlyEnvJsonContext.Default.ExtensionIndex);
}
