using FlyEnv.Core.Json;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Storage;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// PackageStore 契约测试：注册/列出/解析/移除往返，以及按模块筛选（I10）。
/// 复用 AtomicFileStore + FlyEnvJsonContext（AOT 安全，与产品一致）。
/// </summary>
public class PackageStoreTests : IDisposable
{
    // 索引文件登记表：进 IDisposable 统一删（以前有的用例删了、有的没删，全量测试每次留 56 个）。
    private readonly List<string> _indexPaths = new();

    // 每个 store 的根目录（索引文件放在里面），Dispose 时整树删。
    // 为什么索引不能直接放 TEMP 根：调用方拿 `Path.GetDirectoryName(indexPath)` 当"程序目录"，
    // 于是它在 **TEMP 根**下建出 `modules/php/<v>`，而自己的 finally 只删那一层 →
    // TEMP 根上残留 `modules/php`（实测：`%TEMP%/modules/php` 与 `out/tmp/modules/php` 两处都有，
    // 后者的成因是 TMP 被门禁指到 out/tmp）。这正是 FLY1606 的同类问题：目录不在自己名下，
    // 就一定会留残骸——先给它一个**属于自己的根**，删根就必然干净。
    private readonly List<string> _roots = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var path in _indexPaths)
        {
            foreach (var suffix in new[] { string.Empty, ".bak", ".tmp" })
            {
                try
                {
                    if (File.Exists(path + suffix))
                        File.Delete(path + suffix);
                }
                catch (IOException)
                {
                    // 句柄晚释放：残留无害，不掩盖断言失败。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上。
                }
            }
        }
        _indexPaths.Clear();

        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 同上：清不掉只是残留，不掩盖断言失败。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
        _roots.Clear();
    }

    private PackageStore BuildStore(out string indexPath)
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-idx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        indexPath = Path.Combine(root, "packages.index.json");
        _indexPaths.Add(indexPath);
        var atomic = new AtomicFileStore(FlyEnvJsonContext.Default);
        return new PackageStore(atomic, indexPath, FlyEnvJsonContext.Default);
    }

    private static PackageIndexEntry Entry(string app, string version)
        => new()
        {
            Identity = new PackageIdentity
            {
                App = new ModuleFlag(app),
                Os = PlatformId.Windows,
                Arch = "x64",
                Libc = "-",
                Version = version,
            },
            State = PackageState.Installed,
            ZipPath = "z.zip",
            ExtractDir = "out",
            Sha256 = null,
            Url = "https://x/" + app + "-" + version + ".zip",
        };

    [Fact(DisplayName = "注册→列出→解析→移除 往返一致")]
    public async Task RoundTrip_RegisterListResolveRemove()
    {
        var store = BuildStore(out var indexPath);
        try
        {
            var id = new PackageIdentity { App = new ModuleFlag("php"), Os = PlatformId.Windows, Arch = "x64", Libc = "-", Version = "8.2" };
            await store.RegisterAsync(Entry("php", "8.2"), CancellationToken.None);

            var all = await store.ListAsync(null, CancellationToken.None);
            all.Should().ContainSingle();

            var resolved = await store.ResolveAsync(id, CancellationToken.None);
            resolved.Should().NotBeNull();
            resolved!.Identity.Version.Should().Be("8.2");

            await store.RemoveAsync(id, CancellationToken.None);
            (await store.ListAsync(null, CancellationToken.None)).Should().BeEmpty();
        }
        finally
        {
            File.Delete(indexPath);
        }
    }

    [Fact(DisplayName = "注册落盘存相对路径，读出还原绝对（程序目录可整体搬家）")]
    public async Task Register_StoresRelative_ListResolvesAbsolute()
    {
        var store = BuildStore(out var indexPath);
        var root = Path.GetDirectoryName(indexPath)!;
        var dir = Path.Combine(root, "modules", "php", "8.3.37");
        Directory.CreateDirectory(dir);
        try
        {
            var entry = Entry("php", "8.3.37") with
            {
                ExtractDir = dir,
                ZipPath = Path.Combine(root, "downloads", "php.zip"),
            };
            await store.RegisterAsync(entry, CancellationToken.None);

            var raw = await File.ReadAllTextAsync(indexPath);
            raw.Should().Contain("modules/php/8.3.37", "索引存相对路径，换根目录后也能重新锚定");
            raw.Should().Contain("downloads/php.zip");

            var listed = (await store.ListAsync(new ModuleFlag("php"), CancellationToken.None)).Single();
            listed.ExtractDir.Should().Be(dir, "对调用方仍返回可直接使用的绝对路径");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact(DisplayName = "旧索引里的失效绝对路径 → 按 modules/ 后缀重新锚定到当前根")]
    public async Task Load_RebasesStaleAbsolutePath()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-rebase-" + Guid.NewGuid().ToString("N"));
        var indexPath = Path.Combine(root, "packages.index.json");
        Directory.CreateDirectory(Path.Combine(root, "modules", "nginx", "1.28.3"));
        _indexPaths.Add(indexPath);
        try
        {
            var atomic = new AtomicFileStore(FlyEnvJsonContext.Default);
            var gone = Path.Combine(Path.GetTempPath(), "gone-" + Guid.NewGuid().ToString("N"), "modules", "nginx", "1.28.3");
            await atomic.SaveJsonAsync(
                indexPath,
                new PackageIndex { Entries = [Entry("nginx", "1.28.3") with { ExtractDir = gone }] },
                CancellationToken.None);

            var store = new PackageStore(atomic, indexPath, FlyEnvJsonContext.Default);
            var listed = (await store.ListAsync(new ModuleFlag("nginx"), CancellationToken.None)).Single();

            listed.ExtractDir.Should().Be(Path.Combine(root, "modules", "nginx", "1.28.3"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact(DisplayName = "ListAsync(flag)：仅返回该模块条目")]
    public async Task ListByFlag_FiltersModule()
    {
        var store = BuildStore(out var indexPath);
        try
        {
            await store.RegisterAsync(Entry("php", "8.2"), CancellationToken.None);
            await store.RegisterAsync(Entry("nginx", "1.25"), CancellationToken.None);

            var phpOnly = await store.ListAsync(new ModuleFlag("php"), CancellationToken.None);
            phpOnly.Should().ContainSingle().Which.Identity.App.Name.Should().Be("php");
        }
        finally
        {
            File.Delete(indexPath);
        }
    }
}
