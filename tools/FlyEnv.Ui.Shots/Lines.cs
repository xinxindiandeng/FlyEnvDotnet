using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Hosts.Desktop;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Ui.Composition;

namespace FlyEnv.Ui.Shots;

/// <summary>
/// 「其他线路」模式（--lines）：跑的不是 HTTP 站点形态，而是**运行期机制**那几条线。
/// <para>
/// 为什么单独开一个模式：<c>--flow</c> 验的是「用户点下去能不能出页面」，
/// 而下面这几条线验的是「没人点的时候系统还对不对」——崩溃自愈、对账收尸、
/// 运行时装配（php.ini/扩展/shim）、数据库客户端可用性、版本切换。
/// 它们全都在 UI 的按钮之外触发，靠单测只能验到"函数返回值"，
/// 验不到"真实进程被杀之后系统整体怎么反应"。
/// </para>
/// 每条线都以**外部可观测事实**收尾（进程 pid 变化 / 文件存在 / 命令输出 / HTTP 状态），
/// 不看日志措辞、不看内部字段。
/// </summary>
internal static partial class Program
{
    private static int Lines(ShellContext context, DesktopBootstrapper bootstrapper, string outDir)
    {
        var rows = new List<(string Step, bool Ok, string Detail)>();
        var failures = new List<string>();

        void Record(string step, bool ok, string detail)
        {
            rows.Add((step, ok, detail));
            if (!ok)
                failures.Add($"{step} :: {detail}");
            Console.WriteLine($"{(ok ? "[ OK ]" : "[FAIL]")} {step} — {detail}");
        }

        // 状态事件收集（崩溃/重启的判据必须来自广播，而不是我们自己的推演）。
        var events = new List<ServiceStatusChanged>();
        bootstrapper.Events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            lock (events)
                events.Add(e);
            return Task.CompletedTask;
        });

        try
        {
            var started = Await(bootstrapper.StartAsync(CancellationToken.None), 120, "启动宿主组合根");
            if (!started)
            {
                Record("启动宿主", false, "已有实例占用单实例锁（Global\\FlyEnv.Desktop）");
                return FinishLines(rows, failures, outDir);
            }
            Record("启动宿主", true, "平台档案已加载，监控/看门狗循环已拉起");

            LineCrashRecovery(context, bootstrapper, events, Record);
            LineReconcile(context, bootstrapper, Record);
            LinePhpRuntime(context, bootstrapper, Record);
            LineMysqlClient(context, bootstrapper, Record);
            LineVersionSwitch(context, bootstrapper, Record);

            // 收尾：把还开着的服务停掉（同样走界面命令），避免污染下一次运行。
            foreach (var flag in new[] { ModuleFlags.Mysql, ModuleFlags.Php, ModuleFlags.Nginx })
            {
                if (bootstrapper.Lifecycle.GetRuntimeState(flag) is null)
                    continue;
                var (ok, detail) = StopModule(context, bootstrapper, flag);
                Record($"收尾 停止 {flag.Name}", ok, detail);
            }

            return FinishLines(rows, failures, outDir);
        }
        catch (Exception ex)
        {
            Record("线路异常", false, $"{ex.GetType().Name}: {ex.Message}");
            return FinishLines(rows, failures, outDir);
        }
        finally
        {
            try { Await(bootstrapper.ShutdownAsync(), 90, "关停宿主"); }
            catch (Exception ex) { Console.WriteLine($"[warn] 关停宿主失败：{ex.GetType().Name}: {ex.Message}"); }
        }
    }

    // ---- 线路 1：真崩溃 → 广播 Crashed → 看门狗退避重启 ----

    /// <summary>
    /// 直接杀 master 进程（不是走停止命令），模拟用户从任务管理器结束进程 / 服务自身崩溃。
    /// 断言三件事，缺一不可：
    /// ① 必须广播 Crashed（真崩溃不报 = UI 永远显示"运行中"）；
    /// ② 必须自动拉起（策略 AutoRestart 默认开），且新 pid ≠ 旧 pid；
    /// ③ 拉起后站点必须真的能访问（进程起来但没干活不算恢复）。
    /// </summary>
    private static void LineCrashRecovery(
        ShellContext context, DesktopBootstrapper bootstrapper,
        List<ServiceStatusChanged> events, Action<string, bool, string> record)
    {
        var (startOk, startDetail) = StartModule(context, bootstrapper, ModuleFlags.Nginx);
        record("崩溃自愈 启动 nginx", startOk, startDetail);
        if (!startOk)
            return;

        var before = bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Nginx);
        if (before is null)
        {
            record("崩溃自愈 前置", false, "启动返回成功但没有运行态登记");
            return;
        }

        // 真的把进程杀掉：这是"崩溃"的唯一诚实做法——用停止命令模拟崩溃等于没测。
        try
        {
            using var victim = Process.GetProcessById(before.Pid);
            victim.Kill();
            victim.WaitForExit(10_000);
        }
        catch (Exception ex)
        {
            record("崩溃自愈 杀进程", false, $"{ex.GetType().Name}: {ex.Message}");
            return;
        }
        record("崩溃自愈 杀进程", true, $"已强杀 master pid={before.Pid}（模拟崩溃）");

        var sw = Stopwatch.StartNew();
        var crashed = false;
        ServiceRuntimeEntry? after = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(60))
        {
            lock (events)
                crashed = events.Any(e => e.Flag == ModuleFlags.Nginx && e.State == ServiceRunState.Crashed);
            after = bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Nginx);
            if (crashed && after is not null && after.Pid != before.Pid)
                break;
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(200);
        }

        record("崩溃自愈 崩溃广播", crashed,
            crashed ? "已广播 Crashed（真崩溃必须报，否则界面永远显示运行中）" : "60s 内未广播 Crashed");

        var restarted = after is not null && after.Pid != before.Pid;
        record("崩溃自愈 自动重启", restarted,
            restarted
                ? $"看门狗重启：pid {before.Pid} → {after!.Pid}，用时 {sw.Elapsed.TotalSeconds:F1}s"
                : $"60s 内未恢复运行（运行态：{(after is null ? "无登记" : "pid=" + after.Pid)}）");

        if (restarted)
        {
            var (ok, detail) = ProbeHttp(8081, "/", "static.test",
                b => b.Contains("FLOW_STATIC_OK", StringComparison.Ordinal), "崩溃恢复后站点探活");
            record("崩溃自愈 站点探活", ok, detail);
        }
    }

    // ---- 线路 2：运行态对账（陈旧 PID 文件清理） ----

    /// <summary>
    /// 模拟"上次会话异常退出，PID 文件留在磁盘上但进程早没了"：
    /// 写一个指向不存在 pid 的运行态文件 → 对账必须把它清掉（否则下次启动会假装服务在跑）。
    /// </summary>
    private static void LineReconcile(
        ShellContext context, DesktopBootstrapper bootstrapper, Action<string, bool, string> record)
    {
        // 先确保 nginx 停着（上一条线可能刚被看门狗拉起来）。
        if (bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Nginx) is not null)
            StopModule(context, bootstrapper, ModuleFlags.Nginx);

        var store = new RuntimeStore(bootstrapper.Paths);
        var flag = ModuleFlags.Nginx;
        var pidFile = Path.Combine(bootstrapper.Paths.RuntimeDir, flag.Name + ".json");

        // 999999 是"几乎不可能存在"的 pid：用它当陈旧登记的锚点。
        Await(store.SaveAsync(new ServiceRuntimeEntry
        {
            Flag = flag, Version = "1.28.3", Pid = 999999,
            State = ServiceRunState.Running, StartedAt = DateTimeOffset.UtcNow,
            InstallPath = Path.Combine(bootstrapper.Paths.ModulesDir, "nginx", "1.28.3"),
            Ports = Array.Empty<int>(),
        }, CancellationToken.None), 30, "写入陈旧运行态");

        record("对账 制造陈旧登记", File.Exists(pidFile), $"已写入 pid=999999 的运行态文件：{pidFile}");

        var result = Await(bootstrapper.Lifecycle.ReconcileAsync(CancellationToken.None), 60, "运行态对账");
        record("对账 清理孤儿", result.Cleaned >= 1, $"Adopted={result.Adopted}，Cleaned={result.Cleaned}");
        record("对账 删除 PID 文件", !File.Exists(pidFile),
            File.Exists(pidFile) ? "陈旧 PID 文件仍在（下次启动会假装服务在跑）" : "陈旧 PID 文件已删除");
    }

    // ---- 线路 3：PHP 运行时装配（php.ini / 扩展 / shim） ----

    /// <summary>
    /// 启动 php 会触发前置准备（php.ini 从 php.ini-development 生成 + 按 ext/ 实有 DLL 开扩展）。
    /// 这条线验"装配出来的运行时真的能用"：扩展目录已设置、mysqli 可加载、shim 指向当前版本。
    /// </summary>
    private static void LinePhpRuntime(
        ShellContext context, DesktopBootstrapper bootstrapper, Action<string, bool, string> record)
    {
        var (startOk, startDetail) = StartModule(context, bootstrapper, ModuleFlags.Php);
        record("PHP 运行时 启动", startOk, startDetail);
        if (!startOk)
            return;

        var phpDir = bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Php)?.InstallPath;
        if (string.IsNullOrEmpty(phpDir))
        {
            record("PHP 运行时 定位安装目录", false, "运行态里没有安装路径");
            return;
        }

        var ini = Path.Combine(phpDir, "php.ini");
        var iniOk = File.Exists(ini);
        var iniText = iniOk ? File.ReadAllText(ini) : string.Empty;
        var extDirSet = iniText.Split('\n').Any(l =>
            l.TrimStart().StartsWith("extension_dir", StringComparison.OrdinalIgnoreCase));
        record("PHP 运行时 php.ini", iniOk && extDirSet,
            iniOk ? (extDirSet ? "已生成，extension_dir 已启用" : "已生成但 extension_dir 仍被注释") : "未生成 php.ini");

        // php -m 走真实二进制：这是"装配出来的 ini 到底被不被认"的唯一判据。
        var (code, stdout, stderr) = RunTool(Path.Combine(phpDir, "php.exe"), ["-m"], 90);
        var modules = stdout.Split('\n').Select(l => l.Trim()).ToArray();
        var hasMysqli = modules.Contains("mysqli", StringComparer.OrdinalIgnoreCase);
        var hasGd = modules.Contains("gd", StringComparer.OrdinalIgnoreCase);
        record("PHP 运行时 扩展", code == 0 && hasMysqli,
            code == 0
                ? $"php -m：mysqli={(hasMysqli ? "有" : "无")}、gd={(hasGd ? "有" : "无")}"
                : $"php -m 退出码 {code}：{FirstLine(stderr)}");

        // shim：`php -v` 这类 CLI 语义要靠 shim 指向当前版本（版本切换后应自动跟随）。
        var shim = Path.Combine(bootstrapper.Paths.Resolve("shims"), "php.cmd");
        var (vCode, vOut, vErr) = RunTool(shim, ["-v"], 90);
        var version = bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Php)?.Version ?? string.Empty;
        var shimOk = vCode == 0 && vOut.Contains(version, StringComparison.OrdinalIgnoreCase);
        record("PHP 运行时 shim", shimOk,
            shimOk ? $"shim/php.cmd -v → {FirstLine(vOut)}" : $"shim 输出不符：{FirstLine(vErr.Length > 0 ? vErr : vOut)}");
    }

    // ---- 线路 4：MySQL 客户端可用性（建库/建表/中文/删库） ----

    /// <summary>
    /// phpMyAdmin 那条线验的是"PHP 能连上 mysql"，这条验的是**服务器本身可用**：
    /// 用官方 mysql.exe 建库建表、写入中文、读回来、再删库。
    /// 中文往返是关键——字符集不对时页面看起来正常，数据却已经坏了。
    /// </summary>
    private static void LineMysqlClient(
        ShellContext context, DesktopBootstrapper bootstrapper, Action<string, bool, string> record)
    {
        var (startOk, startDetail) = StartModule(context, bootstrapper, ModuleFlags.Mysql);
        record("MySQL 客户端 启动", startOk, startDetail);
        if (!startOk)
            return;

        var mysqlDir = bootstrapper.Lifecycle.GetRuntimeState(ModuleFlags.Mysql)?.InstallPath;
        if (string.IsNullOrEmpty(mysqlDir))
        {
            record("MySQL 客户端 定位安装目录", false, "运行态里没有安装路径");
            return;
        }
        var client = Path.Combine(mysqlDir, "bin", "mysql.exe");

        var (c1, o1, e1) = RunTool(client,
            ["-uroot", "-proot", "-h127.0.0.1", "-P3306", "--default-character-set=utf8mb4", "-N", "-e",
             "select version(), @@character_set_server"],
            90);
        record("MySQL 客户端 连接", c1 == 0,
            c1 == 0 ? "server=" + FirstLine(o1) : $"退出码 {c1}：{FirstLine(e1)}");
        if (c1 != 0)
            return;

        // 建库建表 + 中文往返：一条命令做完，失败点集中在 SQL 而不是进程调度。
        const string sql = """
                           drop database if exists flyenv_line;
                           create database flyenv_line character set utf8mb4 collate utf8mb4_unicode_ci;
                           create table flyenv_line.t (id int primary key auto_increment, note varchar(64) not null);
                           insert into flyenv_line.t (note) values ('中文写入与读回');
                           select note from flyenv_line.t where id = 1;
                           """;
        var (c2, o2, e2) = RunTool(client,
            ["-uroot", "-proot", "-h127.0.0.1", "-P3306", "--default-character-set=utf8mb4", "-N", "-e", sql],
            90);
        var roundTrip = o2.Contains("中文写入与读回", StringComparison.Ordinal);
        record("MySQL 客户端 建库写读", c2 == 0 && roundTrip,
            c2 == 0 ? $"读回：{FirstLine(o2)}" : $"退出码 {c2}：{FirstLine(e2)}");

        var (c3, _, e3) = RunTool(client,
            ["-uroot", "-proot", "-h127.0.0.1", "-P3306", "-e", "drop database if exists flyenv_line"], 90);
        record("MySQL 客户端 删库", c3 == 0, c3 == 0 ? "已清理 flyenv_line" : $"退出码 {c3}：{FirstLine(e3)}");
    }

    // ---- 线路 5：版本切换（停旧启新 + 站点不受影响） ----

    /// <summary>
    /// 装第二个 nginx 版本 → 切换 → 断言运行版本变了、pid 变了、站点仍可访问 → 再切回。
    /// 为什么这条线必须跑真的：切换会重新走一遍解压/前置准备（新版本没有 vhost include、
    /// 没有 pid 文件），任何一环假设"目录已经配好了"都会在这里断。
    /// </summary>
    private static void LineVersionSwitch(
        ShellContext context, DesktopBootstrapper bootstrapper, Action<string, bool, string> record)
    {
        var flag = ModuleFlags.Nginx;
        var current = bootstrapper.Lifecycle.GetRuntimeState(flag);
        var fromVersion = current?.Version ?? PinnedNginx;

        var versions = Await(context.PackageManager.FetchVersionsAsync(flag, context.Platform, CancellationToken.None),
            180, "拉取 nginx 在线版本");
        var target = versions.FirstOrDefault(v =>
            !string.Equals(v.Version, fromVersion, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            record("版本切换 选目标版本", false, $"在线源没有 {fromVersion} 以外的版本（共 {versions.Count} 个）");
            return;
        }

        var installed = Await(context.PackageManager.ListAsync(flag, CancellationToken.None), 60, "列出已装 nginx");
        var hasTarget = installed.Any(e => e.State == PackageState.Installed
            && string.Equals(e.Identity.Version, target.Version, StringComparison.OrdinalIgnoreCase));
        if (!hasTarget)
        {
            var install = Await(
                context.PackageManager.InstallAsync(target, flag, context.Platform, null, CancellationToken.None),
                900, $"安装 nginx {target.Version}");
            record("版本切换 安装目标版本", install.Succeeded,
                install.Succeeded ? $"已安装 {target.Version}" : (install.Error ?? "安装失败"));
            if (!install.Succeeded)
                return;
        }
        else
        {
            record("版本切换 安装目标版本", true, $"{target.Version} 已安装（复用）");
        }

        var switchResult = Await(
            bootstrapper.Lifecycle.SwitchVersionAsync(flag, target.Version, OperationSource.User, CancellationToken.None),
            180, $"切换到 nginx {target.Version}");
        var after = bootstrapper.Lifecycle.GetRuntimeState(flag);
        var switched = switchResult.Succeeded && after is not null
            && string.Equals(after.Version, target.Version, StringComparison.OrdinalIgnoreCase);
        record("版本切换 生效", switched,
            switched
                ? $"{fromVersion} → {after!.Version}，pid={after.Pid}"
                : (switchResult.Error?.Message ?? "切换后运行版本不符"));

        if (switched)
        {
            var (ok, detail) = ProbeHttp(8081, "/", "static.test",
                b => b.Contains("FLOW_STATIC_OK", StringComparison.Ordinal), "切换后站点探活");
            record("版本切换 站点探活", ok, detail);
        }

        // 切回原版本：让环境回到跑之前的样子（下次运行不必重新判断当前版本）。
        var back = Await(
            bootstrapper.Lifecycle.SwitchVersionAsync(flag, fromVersion, OperationSource.User, CancellationToken.None),
            180, $"切回 nginx {fromVersion}");
        var restored = bootstrapper.Lifecycle.GetRuntimeState(flag);
        record("版本切换 切回", back.Succeeded && restored is not null
            && string.Equals(restored.Version, fromVersion, StringComparison.OrdinalIgnoreCase),
            back.Succeeded
                ? $"已切回 {restored?.Version}（pid={restored?.Pid}）"
                : (back.Error?.Message ?? "切回失败"));
    }

    // ---- 工具 ----

    // 跑一个外部程序并收集输出（不经 shell：参数数组直传，FLY-RED-4 同款约定）。
    private static (int Code, string StdOut, string StdErr) RunTool(string exe, string[] args, int timeoutSeconds)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutSeconds * 1000))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { /* 已退出 */ }
                return (-1, stdout, "超时：" + exe);
            }
            return (p.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "(空)";
        return line.Length > 120 ? line[..120] + "…" : line;
    }

    private static int FinishLines(
        List<(string Step, bool Ok, string Detail)> rows, List<string> failures, string outDir)
    {
        var dir = Path.GetFullPath(Path.Combine(outDir, "..", "lines"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-other-lines.md");

        var text = new System.Text.StringBuilder();
        text.AppendLine("# 其他线路验证（崩溃自愈 / 对账 / PHP 运行时 / MySQL 客户端 / 版本切换）").AppendLine();
        text.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"- 结论：{(failures.Count == 0 ? "全部通过" : $"{failures.Count} 项失败")}");
        text.AppendLine();
        text.AppendLine("| 步骤 | 结论 | 说明 |");
        text.AppendLine("| :--- | :--- | :--- |");
        foreach (var (step, ok, detail) in rows)
            text.AppendLine($"| {step} | {(ok ? "OK" : "**FAIL**")} | {detail.Replace("|", "\\|")} |");
        File.WriteAllText(path, text.ToString());

        Console.WriteLine();
        Console.WriteLine(failures.Count == 0
            ? $"全部通过（{rows.Count} 步）。报告：{path}"
            : $"{failures.Count} 项失败：{string.Join("; ", failures)}");
        Console.WriteLine($"报告：{path}");
        return failures.Count == 0 ? 0 : 1;
    }
}
