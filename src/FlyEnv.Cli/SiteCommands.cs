using System.Globalization;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Sites;

namespace FlyEnv.Cli;

/// <summary>
/// site 分组命令处理器（A15 站点全流程）。
/// create：--root/--port/--ssl/--alias/--php/--rewrite 选项组装 SiteSpec 后经协调器编排。
/// </summary>
internal static class SiteCommands
{
    /// <summary>`site create <domain> [--root dir] [--port n] [--ssl] [--alias a1,a2]`：创建站点。</summary>
    public static async Task<int> CreateAsync(SiteCoordinator sites, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgSiteCreateUsage); return 1; }

        // 选项解析：--key value（--ssl/--tunnel 为开关）。
        string root = Environment.CurrentDirectory;
        var port = 80;
        var ssl = false;
        var tunnel = false;
        var tunnelUrl = "http://127.0.0.1:8080";
        var alias = new List<string>();
        string? phpVersion = null;
        var skipHosts = false;
        for (var i = 1; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--root" when i + 1 < rest.Length: root = rest[++i]; break;
                case "--port" when i + 1 < rest.Length && int.TryParse(rest[i + 1], out var p): port = p; i++; break;
                case "--ssl": ssl = true; break;
                case "--tunnel": tunnel = true; break;
                case "--tunnel-url" when i + 1 < rest.Length: tunnelUrl = rest[++i]; break;
                // PHP 站点：给了版本才渲染 fastcgi 转发（NginxConfRenderer 见 PhpVersion 非空即生效）。
                case "--php" when i + 1 < rest.Length: phpVersion = rest[++i]; break;
                // 无管理员权限（CI/沙箱）或自行维护解析时跳过 hosts 写入。
                case "--skip-hosts": skipHosts = true; break;
                case "--alias" when i + 1 < rest.Length:
                    alias.AddRange(rest[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
            }
        }

        // 域名归一（与桌面同一套规则，Core SiteAddressParser）：`http://demo.test:8080/` 直接可用，
        // 端口从域名里取。放在组装 SiteSpec 之前，后面回显的才是真实站点名而不是用户粘的整串 URL。
        if (!SiteAddressParser.TryParse(rest[0], out var address, out var parseError))
        {
            Console.Error.WriteLine(parseError == SiteAddressError.BadPort
                ? string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteBadPort, rest[0])
                : CliStrings.MsgSiteCreateUsage);
            return 1;
        }

        // 域名里写明的端口优先于 --port：粘 URL 时多半不会再改端口参数，让 --port 的默认 80 赢
        // 会把站点悄悄建在 80 上（界面侧同一条规则）。
        if (address.Port is { } namePort)
            port = namePort;

        var site = new SiteSpec
        {
            Name = address.Name, Root = Path.GetFullPath(root), Port = port,
            Type = phpVersion is null ? "static" : "php",
            PhpVersion = phpVersion,
            Alias = alias,
            Ssl = ssl ? new SiteSsl { UseSsl = true, AutoSsl = true } : new SiteSsl(),
            Tunnel = new SiteTunnel { Enabled = tunnel, LocalUrl = tunnelUrl },
        };
        var result = await sites.CreateSiteAsync(site, ct, skipHosts).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteFailed, site.Name, result.Error!.Message));
            return 1;
        }
        // 回显读回真实状态，不回声入参：框架自动识别会把根目录收进 public/，
        // 只回显入参会让用户照着一条不存在的路径去找文件。
        var final = sites.FindSite(site.Name);
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteCreated,
            site.Name, final?.Root ?? site.Root, final?.Port ?? site.Port));
        return 0;
    }

    /// <summary>
    /// `site update &lt;domain&gt; [--name new] [--port n] [--root dir] [--type t] [--php v] [--alias a1,a2]`：修改站点。
    /// 只改命令行上给了的字段，其余原样保留（改端口不会顺带把 PHP 版本/SSL 抹掉）。
    /// </summary>
    public static async Task<int> UpdateAsync(SiteCoordinator sites, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgSiteUpdateUsage); return 1; }

        var original = rest[0];
        // 原站点名同样允许粘成 URL 形状（查找只认归一后的主机名）。
        if (SiteAddressParser.TryParse(original, out var origin, out _))
            original = origin.Name;
        string? newName = null, root = null, type = null, phpVersion = null;
        int? port = null;
        List<string>? alias = null; // null = 没给 --alias（保持原样）；空列表 = 显式清空
        var skipHosts = false;
        for (var i = 1; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--name" when i + 1 < rest.Length: newName = rest[++i]; break;
                case "--root" when i + 1 < rest.Length: root = rest[++i]; break;
                case "--type" when i + 1 < rest.Length: type = rest[++i]; break;
                case "--port" when i + 1 < rest.Length && int.TryParse(rest[i + 1], out var p): port = p; i++; break;
                case "--php" when i + 1 < rest.Length: phpVersion = rest[++i]; break;
                case "--skip-hosts": skipHosts = true; break;
                case "--alias" when i + 1 < rest.Length:
                    alias = rest[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    break;
            }
        }

        // 新域名归一：`--name http://new.test:9090/` 等价于「改名 + 改端口」。
        if (newName is not null)
        {
            if (!SiteAddressParser.TryParse(newName, out var newAddress, out var newError))
            {
                Console.Error.WriteLine(newError == SiteAddressError.BadPort
                    ? string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteBadPort, newName)
                    : CliStrings.MsgSiteUpdateUsage);
                return 1;
            }
            newName = newAddress.Name;
            if (newAddress.Port is { } namePort)
                port = namePort;
        }

        if (newName is null && root is null && type is null && port is null && phpVersion is null && alias is null)
        {
            // 一个字段都没给：不要静默"成功"，那会让用户以为改了。
            Console.Error.WriteLine(CliStrings.MsgSiteUpdateUsage);
            return 1;
        }

        var result = await sites.UpdateSiteAsync(original, current => current with
        {
            Name = newName ?? current.Name,
            Root = root is null ? current.Root : Path.GetFullPath(root),
            Type = type ?? current.Type,
            PhpVersion = phpVersion ?? current.PhpVersion,
            Port = port ?? current.Port,
            Alias = alias ?? current.Alias,
        }, ct, skipHosts).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteFailed, original, result.Error!.Message));
            return 1;
        }
        var finalName = newName ?? original;
        // 端口从改完的站点里读，而不是回显命令行参数：没给 --port 时也要报出真实端口。
        var finalPort = sites.FindSite(finalName)?.Port ?? 0;
        Console.WriteLine(string.Equals(finalName, original, StringComparison.OrdinalIgnoreCase)
            ? string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteUpdated, original, finalPort)
            : string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteRenamed, original, finalName, finalPort));
        return 0;
    }

    /// <summary>`site delete <domain>`：删除站点（hosts/conf 还原）。</summary>
    public static async Task<int> DeleteAsync(SiteCoordinator sites, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgSiteDeleteUsage); return 1; }

        var result = await sites.DeleteSiteAsync(rest[0], ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteFailed, rest[0], result.Error!.Message));
            return 1;
        }
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteDeleted, rest[0]));
        return 0;
    }

    /// <summary>`site list`：列出全部站点。</summary>
    public static int List(SiteCoordinator sites)
    {
        var all = sites.ListSites();
        if (all.Count == 0)
        {
            Console.WriteLine(CliStrings.MsgNoPackages); // 复用「无」文案语义
            return 0;
        }
        foreach (var s in all)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteListFormat,
                s.Name, s.Port, s.Root));
        return 0;
    }

    /// <summary>`site tunnel <domain>`：启动 Cloudflare Tunnel（P4 结转 A15）。</summary>
    public static async Task<int> TunnelAsync(TunnelCoordinator tunnels, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgTunnelUsage); return 1; }

        var result = await tunnels.StartAsync(rest[0], ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteFailed, rest[0], result.Error!.Message));
            return 1;
        }
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgTunnelStarted, rest[0]));
        return 0;
    }

    /// <summary>`site tunnel-stop <domain>`：停止站点隧道。</summary>
    public static async Task<int> TunnelStopAsync(TunnelCoordinator tunnels, string[] rest, CancellationToken ct)
    {
        if (rest.Length < 1) { Console.Error.WriteLine(CliStrings.MsgTunnelUsage); return 1; }

        var result = await tunnels.StopAsync(rest[0], ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSiteFailed, rest[0], result.Error!.Message));
            return 1;
        }
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgTunnelStopped, rest[0]));
        return 0;
    }
}
