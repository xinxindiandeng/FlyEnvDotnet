namespace FlyEnv.Application.Orchestration;

/// <summary>
/// ModuleHost 启动方式的解析（开发期 vs 部署后）。
/// <para>
/// 为什么要单独抽出来：开发期宿主是 <c>dotnet FlyEnv.Hosts.ModuleHost.dll</c>（依赖机器上的 .NET），
/// 部署后是随包分发的原生 exe（AOT）。如果部署包仍走 <c>dotnet</c> 分支，用户机器没装 .NET 就
/// 「装好了但所有模块都起不来」——而这条路径没有任何编译期信号，只能在发布后人工发现。
/// 所以判据写在这里：**同目录有 exe 就用 exe，没有才退化到 dotnet**，并允许注入文件存在性判断以便单测。
/// </para>
/// </summary>
public static class ModuleHostLaunch
{
    /// <summary>ModuleHost 的程序集名（exe/dll 同名）。</summary>
    public const string AssemblyName = "FlyEnv.Hosts.ModuleHost";

    /// <summary>退化路径用的宿主（开发机/CI 上有 .NET SDK）。</summary>
    public const string DotnetHost = "dotnet";

    /// <summary>
    /// 解析宿主的可执行文件与参数前缀。
    /// </summary>
    /// <param name="baseDir">应用目录（部署后=发布目录，开发期=bin 目录）。</param>
    /// <param name="exists">文件存在性判断（单测注入）。</param>
    /// <returns>可执行文件路径与参数前缀；参数为空表示 exe 直接接收参数。</returns>
    public static (string Executable, IReadOnlyList<string> Arguments) Resolve(
        string baseDir, Func<string, bool> exists)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDir);
        ArgumentNullException.ThrowIfNull(exists);

        // Windows 带 .exe；Unix 的可执行文件不带后缀（PublishAot 产出同名文件）。
        var exeName = OperatingSystem.IsWindows() ? AssemblyName + ".exe" : AssemblyName;
        var exePath = Path.Combine(baseDir, exeName);
        if (exists(exePath))
            return (exePath, Array.Empty<string>());

        // 退化：开发期 dotnet + dll（AOT 产物不存在时）。
        var dllPath = Path.Combine(baseDir, AssemblyName + ".dll");
        return (DotnetHost, new[] { dllPath });
    }

    /// <summary>解析结果是否走「原生 exe」路径（用于启动日志区分开发期/部署期）。</summary>
    /// <param name="executable">解析出的可执行文件。</param>
    /// <returns>true=原生 exe；false=dotnet 宿主。</returns>
    public static bool IsNativeHost(string executable)
        => !string.Equals(executable, DotnetHost, StringComparison.Ordinal);
}
