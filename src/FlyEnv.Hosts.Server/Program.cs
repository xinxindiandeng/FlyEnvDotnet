namespace FlyEnv.Hosts.Server;

/// <summary>
/// FlyEnv.Hosts.Server：H2 无头服务器宿主（P0 仅骨架，不含服务业务）。
/// 真实服务器逻辑在后续阶段实现；此处提供可构建的入口占位，保证全方案可编译/发布。
/// P0 边界：无服务执行、无下载解压、无站点与监控。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.WriteLine(ServerStrings.PlaceholderBanner);
        return 0;
    }
}
