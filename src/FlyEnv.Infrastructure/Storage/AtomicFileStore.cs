using System.Text.Json;
using System.Text.Json.Serialization;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Storage;

/// <summary>
/// 原子文件存储契约（开发文档 I10）。
/// JSON 原子写（tmp+rename+.bak）+ 损坏回退 .bak/默认；不阻塞启动。
/// </summary>
public interface IAtomicStore
{
    /// <summary>序列化并原子写入 JSON（先写 .tmp 再替换，旧文件备份 .bak）。</summary>
    /// <typeparam name="T">类型。</typeparam>
    /// <param name="path">目标路径。</param>
    /// <param name="value">值。</param>
    /// <param name="ct">取消令牌。</param>
    Task SaveJsonAsync<T>(string path, T value, CancellationToken ct);

    /// <summary>读取并反序列化 JSON；缺失或损坏回退 .bak，再失败返回 default。</summary>
    /// <typeparam name="T">类型。</typeparam>
    /// <param name="path">目标路径。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>反序列化值或 default。</returns>
    Task<T?> LoadJsonAsync<T>(string path, CancellationToken ct);
}

/// <summary>
/// 原子文件存储实现（I10 / 验收清单 8）。
/// 依赖注入 System.Text.Json 源生成上下文（AOT 友好，禁 Newtonsoft）。
/// 决策：写坏 config.json 时回退 .bak/默认值不阻塞启动。
/// </summary>
public sealed class AtomicFileStore : IAtomicStore
{
    private readonly JsonSerializerContext _context;

    /// <summary>构造原子存储。</summary>
    /// <param name="context">源生成 JSON 上下文（必须含 T 的映射）。</param>
    public AtomicFileStore(JsonSerializerContext context) => _context = context;

    /// <inheritdoc />
    public async Task SaveJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + ".tmp";
        await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            await JsonSerializer.SerializeAsync(fs, value, typeof(T), _context, ct).ConfigureAwait(false);
        }

        // 备份旧文件（损坏回退用），再原子替换。
        if (File.Exists(path))
        {
            var backup = path + ".bak";
            File.Copy(path, backup, overwrite: true);
        }

        File.Move(tempPath, path, overwrite: true);
    }

    /// <inheritdoc />
    public async Task<T?> LoadJsonAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            return default;

        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            return (T?)await JsonSerializer.DeserializeAsync(fs, typeof(T), _context, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 决策：主文件损坏 → 回退 .bak；再失败返回 default（不阻塞启动，验收清单 8）。
            var backup = path + ".bak";
            if (!File.Exists(backup))
                return default;
            await using var bf = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            return (T?)await JsonSerializer.DeserializeAsync(bf, typeof(T), _context, ct).ConfigureAwait(false);
        }
    }
}
