using System.IO;
using FluentAssertions;
using FlyEnv.Infrastructure.Security;
using FlyEnv.Infrastructure.Sites;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 站点自签证书落盘：私钥必须只有属主可读（同机其他用户拿到私钥即可冒充该域名）。
/// </summary>
public class CertificateServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-cert-" + Guid.NewGuid().ToString("N"));

    public CertificateServiceTests() => Directory.CreateDirectory(_root);

    [Fact(DisplayName = "签发证书 → 私钥 0600、证书文件可读，且两者都是 PEM")]
    public async Task Issue_WritesKeyWithOwnerOnlyPermissions()
    {
        var cert = Path.Combine(_root, "ssl", "demo.test.pem");
        var key = Path.Combine(_root, "ssl", "demo.test.key");

        await new CertificateService().IssueAsync("demo.test", ["alias.test"], cert, key, CancellationToken.None);

        File.ReadAllText(cert).Should().Contain("BEGIN CERTIFICATE");
        File.ReadAllText(key).Should().Contain("BEGIN PRIVATE KEY");

        // Windows 上 TryGetUnixMode 返回 null（ACL 由目录继承决定），这条断言只在 Unix 有意义。
        var mode = SecureFile.TryGetUnixMode(key);
        if (mode is not null)
        {
            mode.Value.Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                "私钥必须是 0600：默认 umask 会留下 0644，同机其他用户能直接读走");
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* 忽略清理失败 */ }
    }
}
