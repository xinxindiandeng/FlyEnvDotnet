using System.IO.Compression;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Compression;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Security;
using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// 安全边界审计：zip-slip 逃逸、站点名注入（路径/nginx 指令/hosts 行）、模板转义、
/// hosts 换行注入、锁名不能逃出临时目录、URL 里的 userinfo 不得进入站点名。
/// 每条断言都检查"没有副作用落到边界外"，而不是只看是否抛异常。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class SecurityBoundaryTests
{
    private const string Category = "安全";

    [Theory(DisplayName = "安全：zip-slip 逃逸条目 → fail-closed，且目标目录外不落盘")]
    [InlineData("../evil.txt")]
    [InlineData("sub/../../evil.txt")]
    [InlineData("/abs-evil.txt")]
    public void ZipSlip_EscapeEntry_IsRejected_AndNothingWrittenOutside(string entryName)
    {
        var root = TestWorkspace.CreateRoot("zip-slip");
        try
        {
            var dest = Path.Combine(root, "dest");
            var zipPath = Path.Combine(root, "evil.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry(entryName);
                using var writer = new StreamWriter(entry.Open());
                writer.Write("pwned");
            }

            var extractor = new SafeZipExtractor();
            var act = () => extractor.Extract(zipPath, dest, CancellationToken.None);

            act.Should().Throw<InvalidOperationException>("zip-slip 条目必须 fail-closed（抛 InvalidOperationException）");
            Directory.GetFiles(root, "evil.txt", SearchOption.AllDirectories).Should().BeEmpty("逃逸内容不能写到目标目录之外");
            Directory.GetFiles(root, "abs-evil.txt", SearchOption.AllDirectories).Should().BeEmpty();
            Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Should().BeEmpty("被拦截的条目不应留下任何文件");

            AuditMetrics.Record(Category, nameof(ZipSlip_EscapeEntry_IsRejected_AndNothingWrittenOutside),
                "escaped_files_written", 0, "files", 0, detail: $"entry={entryName}");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "安全：Windows 反斜杠 zip-slip（..\\evil.txt）→ fail-closed")]
    public void ZipSlip_BackslashEscape_OnWindows_IsRejected()
    {
        if (!OperatingSystem.IsWindows())
            return; // Unix 上反斜杠是普通文件名字符，不会构成路径逃逸；该形态只在 Windows 有威胁。

        var root = TestWorkspace.CreateRoot("zip-slip-bs");
        try
        {
            var dest = Path.Combine(root, "dest");
            var zipPath = Path.Combine(root, "evil-bs.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("..\\evil.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("pwned");
            }

            var extractor = new SafeZipExtractor();
            var act = () => extractor.Extract(zipPath, dest, CancellationToken.None);

            act.Should().Throw<InvalidOperationException>();
            Directory.GetFiles(root, "evil.txt", SearchOption.AllDirectories).Should().BeEmpty();
            AuditMetrics.Record(Category, nameof(ZipSlip_BackslashEscape_OnWindows_IsRejected),
                "escaped_files_written", 0, "files", 0);
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }

    [Theory(DisplayName = "安全：站点名注入/穿越形态 → 全部拒绝")]
    [InlineData("../etc/passwd")]
    [InlineData("a.test; include /etc/passwd")]
    [InlineData("a.test\n127.0.0.1 evil.test")]
    [InlineData("a.test\r\n")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a.test:80")]
    [InlineData("a.test ")]
    [InlineData("a..test")]
    [InlineData("-a.test")]
    [InlineData("a.test-")]
    [InlineData("$(id).test")]
    [InlineData("a.test;server_name evil")]
    [InlineData("a.test\0")]
    public void SiteName_RejectsInjectionAndTraversal(string name)
    {
        SiteNameValidator.IsValid(name).Should().BeFalse($"'{name}' 不能同时作为合法域名与合法文件名");
        var act = () => SiteNameValidator.Ensure(name);
        act.Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "安全：站点名边界长度 → 63 字符标签合法，64 字符标签与 254 总长非法")]
    public void SiteName_LengthBoundaries()
    {
        var label63 = new string('a', 63);
        var label64 = new string('a', 64);

        SiteNameValidator.IsValid(label63 + ".test").Should().BeTrue();
        SiteNameValidator.IsValid(label64 + ".test").Should().BeFalse("单标签不得超过 63 字符（RFC 1035）");
        SiteNameValidator.IsValid(new string('a', 254)).Should().BeFalse("域名总长不得超过 253 字符");
        SiteNameValidator.IsValid("demo.test").Should().BeTrue();
        SiteNameValidator.IsValid("sub_domain.example-1.com").Should().BeTrue();

        AuditMetrics.Record(Category, nameof(SiteName_LengthBoundaries), "accepted_boundary_labels", 63, "chars", 63);
    }

    [Fact(DisplayName = "安全：模板转义只保留白名单字符，命令/配置元字符与路径分隔符全部剔除")]
    public void SanitizeTemplate_StripsCommandAndConfigMetacharacters()
    {
        const string input = "nginx; rm -rf / $(id) `whoami` | & \"' \r\n ..\\/x";
        const string expected = "nginxrm-rfidwhoami..x";

        var sanitized = SanitizeTemplate.Sanitize(input);

        sanitized.Should().Be(expected);
        sanitized.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            .Should().BeTrue("转义结果只能含白名单字符");
        var traversal = SanitizeTemplate.Sanitize("../../etc/passwd");
        traversal.Should().NotContain("/").And.NotContain("\\");

        AuditMetrics.Record(Category, nameof(SanitizeTemplate_StripsCommandAndConfigMetacharacters),
            "stripped_chars", input.Length - sanitized.Length, "chars", input.Length - expected.Length);
    }

    [Fact(DisplayName = "安全：hosts 域名/别名含换行或空格 → 拒绝且 hosts 文件原样不动")]
    public async Task HostsFile_InjectionAttempt_IsRejected_AndFileUnchanged()
    {
        var root = TestWorkspace.CreateRoot("hosts-inject");
        try
        {
            var hostsPath = Path.Combine(root, "hosts");
            const string baseline = "127.0.0.1 localhost\n";
            await File.WriteAllTextAsync(hostsPath, baseline);
            var service = new HostsFileService(hostsPath, flusher: null);

            var badDomain = () => service.AddSiteAsync("a.test\n127.0.0.1 evil.test", Array.Empty<string>(), CancellationToken.None);
            await badDomain.Should().ThrowAsync<ArgumentException>("域名里的换行会注入第二条 hosts 记录");

            var badAlias = () => service.AddSiteAsync("a.test", new[] { "evil.test 127.0.0.1 x" }, CancellationToken.None);
            await badAlias.Should().ThrowAsync<ArgumentException>("别名里的空格会伪造 IP 列");

            (await File.ReadAllTextAsync(hostsPath)).Should().Be(baseline, "被拒绝的写入不能对 hosts 产生任何副作用");
            AuditMetrics.Record(Category, nameof(HostsFile_InjectionAttempt_IsRejected_AndFileUnchanged),
                "injected_lines_written", 0, "lines", 0);
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "安全：URL 输入里的 userinfo/路径不得进入站点名，端口仍被解析")]
    public void SiteAddressParser_StripsUserInfoAndPath()
    {
        var ok = SiteAddressParser.TryParse("http://user:pass@demo.test:8080/a/b?x=1#frag", out var address, out var error);

        ok.Should().BeTrue();
        error.Should().Be(SiteAddressError.None);
        address.Name.Should().Be("demo.test", "userinfo 与路径不能进入站点名（会拼进文件名/nginx 配置）");
        address.Port.Should().Be(8080);
        SiteNameValidator.IsValid(address.Name).Should().BeTrue();

        SiteAddressParser.TryParse("demo.test:99999", out _, out var badPort).Should().BeFalse();
        badPort.Should().Be(SiteAddressError.BadPort);

        AuditMetrics.Record(Category, nameof(SiteAddressParser_StripsUserInfoAndPath),
            "userinfo_chars_in_name", 0, "chars", 0, detail: $"name={address.Name} port={address.Port}");
    }

    [Fact(DisplayName = "安全：锁名里的路径分隔符被归一，锁文件只能落在临时目录内")]
    public async Task GlobalFileLock_LockNameCannotEscapeTempDirectory()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var name = "../../evil-" + suffix;
        var fileLock = new GlobalFileLock();
        // 锁名里的 / 与 \ 都被替换成 _；点号保留 → 文件名形如 flyenv-<user>-.._.._evil-<suffix>.lock
        var expected = Path.Combine(Path.GetTempPath(), $"flyenv-{Environment.UserName}-.._.._evil-{suffix}.lock");

        using (var lease = await fileLock.AcquireAsync(name, CancellationToken.None))
        {
            File.Exists(expected).Should().BeTrue("锁文件必须落在临时目录内且名字被归一");
            Path.GetFullPath(expected).Should().StartWith(Path.GetFullPath(Path.GetTempPath()),
                "锁名里的 ../ 不能把锁文件带出临时目录");
        }

        try { File.Delete(expected); }
        catch (IOException) { /* 清理失败无害 */ }

        AuditMetrics.Record(Category, nameof(GlobalFileLock_LockNameCannotEscapeTempDirectory),
            "lock_files_outside_temp", 0, "files", 0, detail: "锁名 ../../evil 被归一");
    }
}
