using System.IO;
using FluentAssertions;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Sites;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 站点库（sites.json）的跨进程写盘行为：GUI 与 CLI 并存，一边读一边写不该失败。
/// </summary>
public class SiteStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-sitestore-" + Guid.NewGuid().ToString("N"));

    private string StorePath => Path.Combine(_root, "sites.json");

    public SiteStoreTests() => Directory.CreateDirectory(_root);

    [Fact(DisplayName = "另一个进程持有只读句柄时保存 → 等句柄释放后成功，不抛 sharing violation")]
    public async Task Save_WaitsForConcurrentReader()
    {
        var store = new SiteStore(StorePath);
        await store.SaveAsync(new SiteSpec { Name = "a.test", Root = "/srv/a" }, CancellationToken.None);

        // FileShare.Read：Windows 上这意味着别的进程不能改名/删除该文件——即 SaveAsync 的
        // 原子替换会被拒。产品必须重试到读句柄关闭，而不是把这次保存变成异常。
        var reader = new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var save = store.SaveAsync(new SiteSpec { Name = "b.test", Root = "/srv/b" }, CancellationToken.None);

            // .tmp 落盘 = 保存已进入替换阶段（正在被读句柄挡住并重试）。
            for (var i = 0; i < 300 && !File.Exists(StorePath + ".tmp"); i++)
                await Task.Delay(10);
            reader.Dispose();

            await save;
        }
        finally
        {
            reader.Dispose();
        }

        store.Find("a.test").Should().NotBeNull();
        store.Find("b.test").Should().NotBeNull("新增站点要落在同一份库文件里");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* 忽略清理失败 */ }
    }
}
