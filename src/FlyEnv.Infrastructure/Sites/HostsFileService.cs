using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// 系统 hosts 文件服务（开发文档 A15 步骤②）。
/// 写入走标记块（BEGIN/END）实现幂等与精确还原；首次修改前备份原文件。
/// 备份仅一份（.flyenv.bak）：保留 FlyEnv 接入前最原始状态，一键还原即回滚全部托管行。
/// <para>
/// **写盘方式**：临时文件 + <see cref="File.Replace(string,string,string?)"/> 原子替换。
/// hosts 是整机级文件，<c>File.WriteAllLines</c> 会先截断再写，中途崩溃/断电会留下空文件或半截，
/// 造成全机域名解析异常 —— 因此绝不直接覆盖写。
/// </para>
/// <para>
/// **边界**：块外内容永不读写修改（含删除）。块内只增删 FlyEnv 自己的域名行。
/// </para>
/// <para>
/// **两条省事规则**（2026-12-08 对照上游）：① 整行都是回环名（<c>localhost</c> / <c>*.localhost</c> /
/// <c>127.0.0.1</c> / <c>::1</c>）时根本不写——系统本就能解析，不该为它索要管理员权限；
/// ② 每次真正改到文件后刷新一次 DNS 缓存，否则浏览器可能继续用负缓存报"无法访问"。
/// </para>
/// </summary>
public sealed class HostsFileService
{
    // 托管标记块：FlyEnv 写入的域名行全部位于块内，块外内容永不触碰。
    public const string BeginMarker = "# FlyEnv BEGIN";
    public const string EndMarker = "# FlyEnv END";

    // 原子替换用的临时文件后缀（与 .flyenv.bak 区分，避免被当成备份）。
    private const string TempSuffix = ".flyenv.tmp";

    private readonly string _hostsPath;
    private readonly string _backupPath;
    private readonly IDnsCacheFlusher _flusher;

    /// <summary>
    /// 构造 hosts 服务。
    /// </summary>
    /// <param name="hostsPath">hosts 路径（null=按当前 OS 取系统默认；测试注入临时路径）。</param>
    /// <param name="flusher">DNS 缓存刷新器（null=Windows 用 ipconfig，其它平台 no-op）。</param>
    public HostsFileService(string? hostsPath = null, IDnsCacheFlusher? flusher = null)
    {
        _hostsPath = hostsPath ?? DefaultHostsPath();
        _backupPath = _hostsPath + ".flyenv.bak";
        _flusher = flusher ?? (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new WindowsDnsCacheFlusher()
            : NoopDnsCacheFlusher.Instance);
    }

    /// <summary>当前 hosts 文件路径（供诊断/测试）。</summary>
    public string HostsPath => _hostsPath;

    /// <summary>
    /// 登记站点域名到 hosts（幂等）：127.0.0.1 + ::1 两种地址各一行。
    /// </summary>
    /// <returns>true=本次写入；false=已存在（幂等跳过）。</returns>
    public async Task<bool> AddSiteAsync(string domain, IReadOnlyList<string> alias, CancellationToken ct)
    {
        EnsureValidEntry(domain, alias);

        // 整行都是回环名 → 不写：localhost / 127.0.0.1 / ::1 由系统固有解析，
        // 写系统 hosts 需要管理员权限，为一条本就能解析的域名弹 UAC 只会让人觉得这是个坏软件
        // （上游 isLoopbackName 同款判断，2026-12-08 对照）。
        // 判据取「整行」而不是「逐名过滤」：只要有一个非回环名（别名）需要解析就必须写 hosts，
        // 且这一行必须保留主域名——RemoveSiteAsync 是按行内是否含该域名定位要删的行的，
        // 把主域名滤掉会让这条记录再也删不掉。
        if (AllLoopback(domain, alias))
            return false;

        var lines = await ReadAllLinesAsync(ct).ConfigureAwait(false);
        var entries = BuildEntries(domain, alias);

        // 幂等：IPv4/IPv6 两行都在才跳过（老版本只写过 127 行，需要补上 ::1）。
        if (entries.All(e => lines.Contains(e, StringComparer.OrdinalIgnoreCase)))
            return false;

        // 首次修改前备份（备份存在则保留最早原始态）。
        await BackupOnceAsync(ct).ConfigureAwait(false);

        var updated = UpsertManagedBlock(lines, domain, entries);
        await WriteAllLinesAsync(updated, ct).ConfigureAwait(false);
        await FlushDnsAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 移除站点域名行（幂等）：不存在返回 false。
    /// </summary>
    /// <remarks>
    /// 只在托管标记块内删除。块外的同名行（用户手工添加、其它工具写入）一律不动——
    /// 这是类注释承诺的边界，早先实现误删过块外行。
    /// </remarks>
    public async Task<bool> RemoveSiteAsync(string domain, CancellationToken ct)
    {
        var lines = await ReadAllLinesAsync(ct).ConfigureAwait(false);
        var block = FindBlock(lines);
        if (block is null)
            return false; // 无托管块：无内容可删。

        var (begin, end) = block.Value;

        var updated = new List<string>(lines.Length);
        var removedAny = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > begin && i < end && BelongsToDomain(lines[i], domain))
            {
                removedAny = true;
                continue;
            }
            updated.Add(lines[i]);
        }

        if (!removedAny)
            return false;

        await WriteAllLinesAsync(updated.ToArray(), ct).ConfigureAwait(false);
        await FlushDnsAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 一键还原：用备份覆盖 hosts（A15 步骤② 备份对比还原 / 解析失败恢复）。
    /// </summary>
    public async Task RestoreBackupAsync(CancellationToken ct)
    {
        if (!File.Exists(_backupPath))
            throw new FileNotFoundException("hosts 备份不存在", _backupPath);

        // 同样走"临时文件 + 原子替换"，避免还原过程被打断又留下半截 hosts。
        var temp = _hostsPath + TempSuffix;
        File.Copy(_backupPath, temp, overwrite: true);
        ReplaceAtomically(temp);
        await FlushDnsAsync(ct).ConfigureAwait(false);
    }

    // ---- 内部实现 ----

    // 组装域名行：IPv4 与 IPv6 各一行。
    // 站点已监听 [::]，域名也必须解析到 ::1，否则 IPv6 域名访问到不了 nginx。
    private static string[] BuildEntries(string domain, IReadOnlyList<string> alias)
    {
        var names = alias.Count == 0 ? domain : $"{domain} {string.Join(' ', alias)}";
        return [$"127.0.0.1 {names}", $"::1 {names}"];
    }

    // 在标记块内插入/更新条目行：块存在→移除本域名旧行后插到 End 前；不存在→文件尾新建块。
    private static string[] UpsertManagedBlock(string[] lines, string domain, IReadOnlyList<string> entries)
    {
        var block = FindBlock(lines);
        if (block is null)
        {
            // 无块 → 文件尾新建（保留原文件结尾换行行为：数组写盘统一补行）。
            return [.. lines, BeginMarker, .. entries, EndMarker];
        }

        var (begin, end) = block.Value;

        var result = new List<string>(lines.Length + entries.Count);
        for (var i = 0; i < lines.Length; i++)
        {
            // 新条目统一插在 END 标记之前（与"是否删除了旧行"无关——旧行恰好是 END 前一行时，
            // 若把插入挂在"处理完最后一行"上，会随 continue 一起被跳过）。
            if (i == end)
            {
                result.AddRange(entries);
                result.Add(lines[i]);
                continue;
            }

            // 块内属于本域名的旧行（alias 变更/历史重复）先移除，避免同域多行。
            if (i > begin && i < end && BelongsToDomain(lines[i], domain))
                continue;

            result.Add(lines[i]);
        }

        return result.ToArray();
    }

    // 定位托管块：返回 (BEGIN 下标, END 下标)；块缺失或顺序颠倒返回 null。
    private static (int Begin, int End)? FindBlock(string[] lines)
    {
        var begin = Array.IndexOf(lines, BeginMarker);
        var end = Array.IndexOf(lines, EndMarker);
        return begin >= 0 && end > begin ? (begin, end) : null;
    }

    // 该行是否属于指定域名：跳过注释行，从第 2 个词元起按整词比对（首个词元是 IP）。
    private static bool BelongsToDomain(string line, string domain)
    {
        if (IsComment(line))
            return false;

        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < tokens.Length; i++)
        {
            if (string.Equals(tokens[i], domain, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsComment(string line)
        => line.TrimStart().StartsWith('#');

    // 防御：域名/别名不得含空白、换行或注释符（否则可注入额外 hosts 行）。
    // 站点层已有域名白名单校验，此处是纵深防御的第二道。
    private static void EnsureValidEntry(string domain, IReadOnlyList<string> alias)
    {
        ValidateToken(domain, nameof(domain));
        foreach (var a in alias)
        {
            if (!string.IsNullOrWhiteSpace(a))
                ValidateToken(a, nameof(alias));
        }
    }

    private static void ValidateToken(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("hosts 条目不能为空", paramName);
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || c == '#')
                throw new ArgumentException($"hosts 条目含非法字符：'{value}'", paramName);
        }
    }

    // 整行都是回环名 → 这条记录不需要 hosts（见 AddSiteAsync 注释）。
    private static bool AllLoopback(string domain, IReadOnlyList<string> alias)
    {
        if (!IsLoopbackName(domain))
            return false;
        foreach (var a in alias)
        {
            if (!string.IsNullOrWhiteSpace(a) && !IsLoopbackName(a))
                return false;
        }
        return true;
    }

    // 回环名：系统/浏览器对它们有固有解析，写 hosts 既不必要也改变不了行为。
    // 只认精确的几种形状，别用 "含 localhost" 这类模糊判断（demo.localhost.cn 是真实域名）。
    private static bool IsLoopbackName(string name)
    {
        var n = name.Trim();
        return n.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || n.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
               || n == "127.0.0.1"
               || n == "::1";
    }

    // hosts 改完后刷新 DNS 缓存（best-effort：失败只影响"多久能解析到新域名"，不否定写入）。
    private async Task FlushDnsAsync(CancellationToken ct)
    {
        try
        {
            await _flusher.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 见接口注释：刷新是锦上添花，不允许把已经成功的 hosts 写入变成失败。
        }
    }

    // 首次修改前备份（备份已存在则跳过——保留最原始态）。
    private Task BackupOnceAsync(CancellationToken ct)
    {
        if (File.Exists(_backupPath))
            return Task.CompletedTask;
        File.Copy(_hostsPath, _backupPath, overwrite: false);
        return Task.CompletedTask;
    }

    private async Task<string[]> ReadAllLinesAsync(CancellationToken ct)
        => await File.ReadAllLinesAsync(_hostsPath, ct).ConfigureAwait(false);

    // 原子写：临时文件 + File.Replace（保留目标文件 ACL/属性，不覆盖 .flyenv.bak）。
    private async Task WriteAllLinesAsync(string[] lines, CancellationToken ct)
    {
        var temp = _hostsPath + TempSuffix;
        await File.WriteAllLinesAsync(temp, lines, ct).ConfigureAwait(false);
        ReplaceAtomically(temp);
    }

    // 用临时文件原子替换目标；不支持 Replace 的文件系统退化为覆盖移动（仍优于截断写）。
    private void ReplaceAtomically(string temp)
    {
        if (!File.Exists(_hostsPath))
        {
            File.Move(temp, _hostsPath, overwrite: true);
            return;
        }

        try
        {
            // destinationBackupFileName = null：绝不能用 Replace 的备份参数，
            // 否则会把 .flyenv.bak 覆盖成"接入后"的内容，丢掉最原始态。
            File.Replace(temp, _hostsPath, destinationBackupFileName: null);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException)
        {
            File.Move(temp, _hostsPath, overwrite: true);
        }
    }

    // 系统 hosts 默认路径（Windows: System32\drivers\etc\hosts；Unix: /etc/hosts）。
    private static string DefaultHostsPath()
        => RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts")
            : "/etc/hosts";
}
