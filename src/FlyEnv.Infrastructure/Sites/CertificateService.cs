using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// 站点 SSL 证书签发服务（开发文档 A15 步骤③）。
/// 用 .NET CertificateRequest 自签（标准库，零外部依赖；mkcert 属可选升级路径）。
/// 证书 = mini-CA + SAN（域名/别名），输出 PEM（.pem/.key）到站点 ssl 目录。
/// </summary>
public sealed class CertificateService
{
    /// <summary>
    /// 为域名签发自签证书（SAN 含全部别名），落盘 certPath/keyPath。
    /// </summary>
    /// <param name="domain">主域名。</param>
    /// <param name="alias">别名（并入 SAN）。</param>
    /// <param name="certPath">证书输出路径（PEM）。</param>
    /// <param name="keyPath">私钥输出路径（PKCS#8 PEM）。</param>
    /// <param name="ct">取消令牌。</param>
    public Task IssueAsync(string domain, IReadOnlyList<string> alias, string certPath, string keyPath, CancellationToken ct)
    {
        // RSA-2048 + SHA256：本地开发证书的通行标准。
        using var rsa = RSA.Create(2048);

        var req = new CertificateRequest(
            $"CN={domain}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // 自签为 CA（浏览器导入根库后即可信任全部站点证书，mkcert 模式）。
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));

        // SAN：主域名 + 别名（现代浏览器只认 SAN，不认 CN）。
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(domain);
        foreach (var a in alias)
            san.AddDnsName(a);
        req.CertificateExtensions.Add(san.Build());

        // 有效期 10 年（本地开发证书，避免频繁续期）。
        using var cert = req.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        // 落盘 PEM（目录不存在则建）。
        var dir = Path.GetDirectoryName(certPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(certPath, cert.ExportCertificatePem());
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
        return Task.CompletedTask;
    }
}
