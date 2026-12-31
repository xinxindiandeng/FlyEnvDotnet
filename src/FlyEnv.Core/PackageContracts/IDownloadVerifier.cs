namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 下载校验契约（I4 / 安全编码 §9）。
/// SHA256 比对 + （预留）签名清单校验；禁止未校验即解压。
/// </summary>
public interface IDownloadVerifier
{
    /// <summary>
    /// 计算流 SHA256（用于登记，不抛）。
    /// </summary>
    /// <param name="stream">待计算流（读取后不重置位置）。</param>
    /// <returns>小写十六进制 SHA256。</returns>
    string ComputeSha256(Stream stream);

    /// <summary>
    /// 校验文件 SHA256 是否与期望一致（expected 为空 → **false**，fail-closed）。
    /// </summary>
    /// <param name="filePath">文件路径。</param>
    /// <param name="expected">期望哈希（空=无哈希可比 → 返回 false）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>一致返回 true。</returns>
    Task<bool> VerifySha256Async(string filePath, string? expected, CancellationToken ct);

    /// <summary>
    /// 校验包清单签名（I4 / P7 验收 7，ECDSA P-256/SHA256）。
    /// </summary>
    /// <param name="manifest">待校验清单。</param>
    /// <param name="publicKeyBase64">配置的公钥（Base64 SPKI）；空/空白视为未配置 → 跳过（返回 true）。</param>
    /// <returns>true=签名有效或未配置公钥；false=公钥已配置但签名缺失/格式错误/不匹配（fail-closed）。</returns>
    bool VerifyManifestSignature(PackageManifest? manifest, string? publicKeyBase64);
}
