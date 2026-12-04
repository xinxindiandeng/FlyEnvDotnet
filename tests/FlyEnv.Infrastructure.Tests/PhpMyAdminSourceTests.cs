using System.Net;
using System.Text;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Sources;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// PhpMyAdminSource 契约测试（2026-12-03 补）：
/// ① 只回答 phpmyadmin（其它模块零网络请求）；② 从官方发布页解析版本并按语义版本降序；
/// ③ 下载地址按官方 CDN 规则拼装；④ 非 2xx / 传输异常一律降级为空列表（P9 不抛）。
/// </summary>
public class PhpMyAdminSourceTests
{
    private static PackageQuery QueryFor(string name) => PackageQuery.From(new ModuleFlag(name), new DefaultPlatformInfo());

    [Fact(DisplayName = "范围隔离：查询其它模块时不发请求、返回空")]
    public async Task Fetch_OtherModule_DoesNotHitNetwork()
    {
        using var handler = new StubHandler(_ => throw new InvalidOperationException("不该发出请求"));
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("nginx"), CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact(DisplayName = "发布页解析：按语义版本降序、去重、带 builtin 源标识")]
    public async Task Fetch_FilesPage_ParsesVersionsDescending()
    {
        // 发布页里每个版本会出现多次（zip/tar.gz/english 各自一行），且顺序不保证。
        const string html = """
            <a href="5.2.2/phpMyAdmin-5.2.2-all-languages.zip">5.2.2</a>
            <a href="5.2.3/phpMyAdmin-5.2.3-all-languages.zip">5.2.3</a>
            <a href="5.2.3/phpMyAdmin-5.2.3-english.zip">english</a>
            <a href="5.2.3/phpMyAdmin-5.2.3-all-languages.tar.gz">tar</a>
            <a href="4.9.11/phpMyAdmin-4.9.11-all-languages.zip">4.9.11</a>
            """;
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        });
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("phpmyadmin"), CancellationToken.None);

        items.Select(i => i.Version).Should().Equal("5.2.3", "5.2.2", "4.9.11");
        items.Should().OnlyContain(i => i.SourceId == "builtin.phpmyadmin");
        items[0].MVersion.Should().Be("5.2");
    }

    [Fact(DisplayName = "下载地址：官方 CDN 规则（目录名与文件名同版本号）")]
    public async Task Fetch_BuildsOfficialCdnUrl()
    {
        const string html = """<a href="5.2.3/phpMyAdmin-5.2.3-all-languages.zip">x</a>""";
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        });
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("phpmyadmin"), CancellationToken.None);

        items[0].Url.Should().Be(
            "https://files.phpmyadmin.net/phpMyAdmin/5.2.3/phpMyAdmin-5.2.3-all-languages.zip");
    }

    [Fact(DisplayName = "数量上限：历史版本很多时只保留最近的 24 个")]
    public void Parse_CapsVersionCount()
    {
        var html = string.Concat(Enumerable.Range(1, 40)
            .Select(i => $"<a href=\"{i}.0.0/phpMyAdmin-{i}.0.0-all-languages.zip\">x</a>"));

        var items = PhpMyAdminSource.Parse(html);

        items.Should().HaveCount(24);
        items[0].Version.Should().Be("40.0.0");
    }

    [Fact(DisplayName = "非 2xx：降级为空列表，不抛")]
    public async Task Fetch_NonSuccess_ReturnsEmpty()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("phpmyadmin"), CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact(DisplayName = "传输异常：降级为空列表，不抛")]
    public async Task Fetch_TransportError_ReturnsEmpty()
    {
        using var handler = new StubHandler(_ => throw new HttpRequestException("network down"));
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("phpmyadmin"), CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact(DisplayName = "容错读取：流读到一半抛 IOException 时保留已读内容")]
    public async Task ReadTolerantAsync_TruncatedStream_KeepsWhatArrived()
    {
        var bytes = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        using var stream = new TruncatingStream(bytes, 6);

        var text = await PhpMyAdminSource.ReadTolerantAsync(stream, CancellationToken.None);

        text.Should().Be("012345");
    }

    [Fact(DisplayName = "容错读取（经 HttpResponseMessage/StreamContent 真实路径）")]
    public async Task ReadBodyTolerant_ViaStreamContent_KeepsWhatArrived()
    {
        var bytes = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new TruncatingStream(bytes, 6)),
        };

        var text = await PhpMyAdminSource.ReadBodyTolerantAsync(response, CancellationToken.None);

        text.Should().Be("012345");
    }

    [Fact(DisplayName = "响应体被截断（官方发布页实测如此）：保留已读部分，仍能列出近期版本")]
    public async Task Fetch_TruncatedBody_StillParsesWhatArrived()
    {
        // 复刻实测现象：正文读到一半连接被断开。ReadAsStringAsync 在这种输入下直接抛，
        // 于是「页面列着 55 个版本」变成「在线源没有可用版本」，phpMyAdmin 建站整条断掉。
        const string html = """
            <a href="5.2.3/phpMyAdmin-5.2.3-all-languages.zip">5.2.3</a>
            <a href="5.2.2/phpMyAdmin-5.2.2-all-languages.zip">5.2.2</a>
            """;
        var bytes = Encoding.UTF8.GetBytes(html);

        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            // 只给前 60 字节，剩下的读取直接抛 IOException（模拟连接中断）。
            Content = new StreamContent(new TruncatingStream(bytes, 60)),
        });
        using var http = new HttpClient(handler);
        var source = new PhpMyAdminSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("phpmyadmin"), CancellationToken.None);

        // 60 字节里恰好包含 5.2.3 的链接；5.2.2 在截断点之后，读不到是正常的。
        items.Select(i => i.Version).Should().Equal("5.2.3");
    }

    // 读到 limit 字节后抛 IOException 的流（模拟响应体被中途掐断）。
    private sealed class TruncatingStream(byte[] data, int limit) : Stream
    {
        private int _position;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= limit)
                throw new IOException("响应体被截断");
            var take = Math.Min(Math.Min(count, limit - _position), data.Length - _position);
            Array.Copy(data, _position, buffer, offset, take);
            _position += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // 不要在这里直接返回 new ValueTask<int>(Read(buffer.ToArray(), ...))：
            // buffer.ToArray() 是**拷贝**，读进去的数据回不到调用方，表现为"读到 0 字节"。
            var temp = new byte[buffer.Length];
            var read = Read(temp, 0, temp.Length);
            temp.AsSpan(0, read).CopyTo(buffer.Span);
            return new ValueTask<int>(read);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
