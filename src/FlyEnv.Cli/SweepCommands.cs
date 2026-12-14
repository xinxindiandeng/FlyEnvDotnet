using System.Globalization;
using System.Text;
using System.Text.Json;
using FlyEnv.Application.Json;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Packages.Sweep;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Infrastructure.Platform;
using Serilog;
namespace FlyEnv.Cli;

/// <summary>
/// <c>flyenv store sweep</c>：把商店里的服务**真的装一遍、起一遍、停一遍**，逐条报告结论。
///
/// <para>存在理由：商店里"列出来"和"能用"是两件事。只列不测的话，
/// 某个模块的下载地址失效、某个包的 binLayout 写错、某个服务启动即崩，
/// 都要等用户点下去才发现。这条命令把这件事搬到 CI 里，一次跑完全部模块。</para>
///
/// <para>策略（对应 GitHub Actions 的资源上限）：</para>
/// <list type="bullet">
/// <item>小体积服务 3~4 个并发，大体积（≥ 阈值）独占一批串行；</item>
/// <item>测当前批的同时预取下一批的下载（下载只做下载，不写索引）；</item>
/// <item>每个服务测完立刻拆掉产物，峰值磁盘 ≈ 一批而不是全部；</item>
/// <item>安装前查磁盘余量，不足即明确记 SkippedNoDisk，不产出误导性的"失败"。</item>
/// </list>
/// </summary>
internal static class SweepCommands
{
    /// <summary>执行遍历。</summary>
    /// <param name="composition">包装配。</param>
    /// <param name="profiles">档案索引（取端口/模块清单）。</param>
    /// <param name="lifecycle">生命周期协调器（启停服务）。</param>
    /// <param name="paths">路径配置（取模块目录所在盘做磁盘守卫）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="rest">子命令剩余参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>0=全部通过；1=有失败；2=参数错误。</returns>
    public static async Task<int> SweepAsync(
        PackageComposition composition,
        PlatformProfileIndex profiles,
        ILifecycleCoordinator lifecycle,
        IPathConfiguration paths,
        ILogger logger,
        string[] rest,
        CancellationToken ct)
    {
        var parsed = Parse(rest, out var error);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(CliStrings.MsgSweepUsage);
            return 2;
        }

        var (options, modules, jsonPath, dryRun) = parsed;

        // 不给模块名 = 遍历商店里的全部服务（这正是"从列举到遍历"的落点）。
        var all = modules.Count > 0
            ? modules
            : profiles.LoadedApps.Order(StringComparer.Ordinal).ToList();

        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSweepDiscover, all.Count));

        // 工具型模块只验证下载+解压，不启动（否则必然得到"打印用法后退出"的假失败）。
        var serviceFlags = Modules.Generated.ModuleCatalogGenerated.GeneratedModules()
            .Where(d => d.IsService)
            .Select(d => d.Flag.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targets = await SweepTargetBuilder
            .BuildAsync(all, composition.Manager, composition.Platform, composition.SizeProbe, options, logger, ct,
                isService: name => serviceFlags.Contains(name))
            .ConfigureAwait(false);

        PrintPlan(targets, options);
        if (dryRun)
            return 0;

        using var executor = new ServiceSweepExecutor(
            composition.Manager, lifecycle, profiles, composition.Platform, options, logger);
        var runner = new StoreSweepRunner(
            executor, () => FreeBytes(paths.ModulesDir, logger), options, logger, r => PrintResult(r));

        IReadOnlyList<SweepResult> results;
        try
        {
            results = await runner.RunAsync(targets, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(CliStrings.MsgSweepCanceled);
            return 1;
        }

        PrintSummary(results);
        if (!string.IsNullOrWhiteSpace(jsonPath))
        {
            WriteJsonl(jsonPath, results);
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSweepJson, jsonPath));
        }

        // 只有**缺陷**才让门禁变红。未覆盖（当前平台无版本 / 磁盘不足）必须打印出来，
        // 但不能算失败——只发 Linux 的包在 Windows runner 上查不到版本是正常事实，
        // 把它算红，门禁就常年红着，等于没有信号（见 SweepResult.IsDefect 注释）。
        return results.Any(r => r.IsDefect) ? 1 : 0;
    }

    private static (SweepOptions Options, List<string> Modules, string? JsonPath, bool DryRun) Parse(
        string[] rest, out string? error)
    {
        error = null;
        var modules = new List<string>();
        string? jsonPath = null;
        var dryRun = false;
        var small = 3;
        var largeMb = 80;
        var diskMb = 5 * 1024;
        var liveness = 6;
        var keep = false;
        var onlySmall = false;
        var onlyLarge = false;

        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--small":
                    if (!TryInt(rest, ref i, out small)) { error = CliStrings.MsgSweepUsage; }
                    break;
                case "--large-mb":
                    if (!TryInt(rest, ref i, out largeMb)) { error = CliStrings.MsgSweepUsage; }
                    break;
                case "--disk-mb":
                    if (!TryInt(rest, ref i, out diskMb)) { error = CliStrings.MsgSweepUsage; }
                    break;
                case "--liveness":
                    if (!TryInt(rest, ref i, out liveness)) { error = CliStrings.MsgSweepUsage; }
                    break;
                case "--json":
                    if (i + 1 >= rest.Length) { error = CliStrings.MsgSweepUsage; }
                    else jsonPath = rest[++i];
                    break;
                case "--keep":
                    keep = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--only-small":
                    onlySmall = true;
                    break;
                case "--only-large":
                    onlyLarge = true;
                    break;
                default:
                    if (rest[i].StartsWith("--", StringComparison.Ordinal))
                        error = string.Format(CultureInfo.CurrentCulture, CliStrings.MsgSweepUnknownOption, rest[i]);
                    else
                        modules.Add(rest[i]);
                    break;
            }

            if (error is not null)
                return (new SweepOptions(), modules, jsonPath, dryRun);
        }

        var options = new SweepOptions
        {
            SmallConcurrency = Math.Max(1, small),
            LargeThresholdBytes = Math.Max(1, largeMb) * 1024L * 1024L,
            DiskBudgetBytes = Math.Max(64, diskMb) * 1024L * 1024L,
            LivenessSeconds = Math.Max(0, liveness),
            KeepArtifacts = keep,
            OnlySmall = onlySmall,
            OnlyLarge = onlyLarge,
        };
        return (options, modules, jsonPath, dryRun);
    }

    private static bool TryInt(string[] rest, ref int index, out int value)
    {
        value = 0;
        if (index + 1 >= rest.Length)
            return false;
        if (!int.TryParse(rest[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return false;
        index++;
        value = parsed;
        return true;
    }

    private static void PrintPlan(IReadOnlyList<SweepTarget> targets, SweepOptions options)
    {
        var plan = SweepPlanner.Plan(targets, options);
        Console.WriteLine(string.Format(
            CultureInfo.CurrentCulture, CliStrings.MsgSweepPlan,
            targets.Count, plan.Count, options.SmallConcurrency, options.LargeThresholdBytes / (1024 * 1024)));

        foreach (var target in targets)
        {
            Console.WriteLine(string.Format(
                CultureInfo.CurrentCulture, CliStrings.MsgSweepPlanRow,
                target.Flag,
                target.Version ?? "-",
                target.Bytes is { } b ? (b / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB" : "?",
                SweepPlanner.IsSerialTarget(target, options) ? "大(串行)" : "小(并发)"));
        }
    }

    private static void PrintResult(SweepResult result)
    {
        // 三态而不是两态：SKIP 表示"没测到"（无版本/磁盘不足），
        // 与 FAIL（产品缺陷）在日志里必须一眼可分——CI 的 `grep '^FAIL '` 只抓真缺陷。
        var label = result.Passed ? "PASS" : result.IsDefect ? "FAIL" : "SKIP";
        var line = string.Format(
            CultureInfo.CurrentCulture, CliStrings.MsgSweepResultRow,
            label,
            result.Flag,
            result.Version ?? "-",
            result.Outcome,
            result.ElapsedMs,
            result.Detail);
        if (result.IsDefect)
            Console.Error.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    private static void PrintSummary(IReadOnlyList<SweepResult> results)
    {
        var passed = results.Count(r => r.Outcome == SweepOutcome.Passed);
        var defects = results.Count(r => r.IsDefect);
        var uncovered = results.Count - passed - defects;
        Console.WriteLine(string.Format(
            CultureInfo.CurrentCulture, CliStrings.MsgSweepSummary, passed, results.Count, defects, uncovered));

        foreach (var group in results
                     .Where(r => !r.Passed)
                     .GroupBy(r => r.Outcome)
                     .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal))
        {
            Console.WriteLine(string.Format(
                CultureInfo.CurrentCulture, CliStrings.MsgSweepSummaryGroup,
                group.Key, group.Count(), string.Join(", ", group.Select(r => r.Flag))));
        }
    }

    // 剩余磁盘：取"模块目录所在盘"。取不到就返回 long.MaxValue（不让守卫误伤整轮）。
    private static long FreeBytes(string probePath, ILogger logger)
    {
        try
        {
            // 目录可能还没建（首次运行）→ 退到它最近的已存在祖先，否则 GetPathRoot 拿到空串。
            var existing = probePath;
            while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing))
                existing = Path.GetDirectoryName(existing);

            var root = Path.GetPathRoot(string.IsNullOrEmpty(existing) ? probePath : existing);
            if (string.IsNullOrEmpty(root))
                return long.MaxValue;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            logger.Warning(ex, "读取磁盘余量失败，磁盘守卫按不限制处理");
            return long.MaxValue;
        }
    }

    private static void WriteJsonl(string path, IReadOnlyList<SweepResult> results)
    {
        var builder = new StringBuilder();
        foreach (var result in results)
        {
            builder.Append(JsonSerializer.Serialize(result, ApplicationJsonContext.Default.SweepResult));
            builder.Append('\n');
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        // 不能带 BOM：JSONL 是逐行 JSON，python json.loads 等解析器会把 BOM 当成非法首字符。
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
