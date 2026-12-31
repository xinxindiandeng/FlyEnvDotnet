using System.Text;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// DownloadVerifier 契约测试：SHA256 计算正确性、匹配/不匹配、expected=null 跳过校验。
/// </summary>
public class DownloadVerifierTests
{
    private static readonly DownloadVerifier Verifier = new();

    [Fact(DisplayName = "ComputeSha256：已知输入与标准摘要一致（小写十六进制）")]
    public void ComputeSha256_KnownVector()
    {
        // "abc" 的 SHA256 标准摘要。
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("abc"));
        var hash = Verifier.ComputeSha256(stream);
        hash.Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact(DisplayName = "VerifySha256Async：匹配返回 true")]
    public async Task Verify_Match_ReturnsTrue()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-vf-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllTextAsync(file, "abc");
        try
        {
            var ok = await Verifier.VerifySha256Async(file, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", CancellationToken.None);
            ok.Should().BeTrue();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(DisplayName = "VerifySha256Async：不匹配返回 false")]
    public async Task Verify_Mismatch_ReturnsFalse()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-vf-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllTextAsync(file, "abc");
        try
        {
            var ok = await Verifier.VerifySha256Async(file, "deadbeef", CancellationToken.None);
            ok.Should().BeFalse();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(DisplayName = "VerifySha256Async：expected 为空 → false（fail-closed，不得视为通过）")]
    public async Task Verify_EmptyExpected_FailsClosed()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-vf-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllTextAsync(file, "abc");
        try
        {
            // null 与空串/空白都是"没有期望值"：没有可比对的哈希就不是校验通过。
            (await Verifier.VerifySha256Async(file, null, CancellationToken.None)).Should().BeFalse();
            (await Verifier.VerifySha256Async(file, "", CancellationToken.None)).Should().BeFalse();
            (await Verifier.VerifySha256Async(file, "  ", CancellationToken.None)).Should().BeFalse();
        }
        finally
        {
            File.Delete(file);
        }
    }
}
