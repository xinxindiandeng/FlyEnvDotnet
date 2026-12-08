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

    // 替换旧文件时的重试次数与退避基数。
    // 存在理由：Windows 上 `File.Move(src, dst, overwrite:true)` 只要目标文件**被任何句柄打开**
    // 就报 UnauthorizedAccessException —— 实测三种共享模式（Read / ReadWrite / ReadWrite|Delete）
    // 全都被拒，FILE_SHARE_DELETE 也救不了。所以"读侧放宽共享"不是解药，真正的解药是
    // 让读句柄别在替换期间存活（PackageStore 用一把锁把读写串起来）。
    // 这里保留重试是为了另外两类**不受本进程控制**的瞬时占用：
    //   - 杀软/EDR 首扫刚写出的 .tmp；
    //   - 另一个进程（GUI 与 CLI 并存）正在读同一个文件。
    // 这类占用是暂时的，退避后往往就通了；用尽仍失败则如实抛出（见 catch 内注释）。
    private const int ReplaceAttempts = 6;
    private static readonly TimeSpan ReplaceBackoff = TimeSpan.FromMilliseconds(40);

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
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Copy(path, path + ".bak", overwrite: true);
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < ReplaceAttempts && ex is IOException or UnauthorizedAccessException)
            {
                // 瞬时占用：退避后重试（40ms × n）。用尽仍失败则如实抛出——
                // 掩盖真实的权限/占用问题比失败更糟（调用方需要知道这次真的没写进去）。
                await Task.Delay(ReplaceBackoff * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<T?> LoadJsonAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            return default;

        try
        {
            await using var fs = OpenForSharedRead(path);
            return (T?)await JsonSerializer.DeserializeAsync(fs, typeof(T), _context, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 决策：主文件损坏 → 回退 .bak；再失败返回 default（不阻塞启动，验收清单 8）。
            var backup = path + ".bak";
            if (!File.Exists(backup))
                return default;
            await using var bf = OpenForSharedRead(backup);
            return (T?)await JsonSerializer.DeserializeAsync(bf, typeof(T), _context, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 以"最不碍事"的共享模式打开读句柄。
    /// <para><b>这里不承担正确性</b>：实测 Windows 上 <c>File.Move(overwrite:true)</c> 对<b>任何</b>
    /// 已打开的句柄都会拒绝（<c>Read</c> / <c>ReadWrite</c> / <c>ReadWrite|Delete</c> 三种模式
    /// 一律 <c>UnauthorizedAccessException</c>），所以放宽共享并不足以让并发替换成功。
    /// 真正的互斥在调用方（如 <c>PackageStore</c> 按文件路径加锁，读也不与写并行）。</para>
    /// <para>仍然带上 <see cref="FileShare.ReadWrite"/> 与 <see cref="FileShare.Delete"/>：
    /// 读句柄不该主动剥夺别人的写/删权利（例如运维手工替换、或将来引入 delete+rename 路径），
    /// 而且它是"读不会把写挡在门外"的必要不充分条件——拦不住的部分交给重试。</para>
    /// </summary>
    private static FileStream OpenForSharedRead(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
}
