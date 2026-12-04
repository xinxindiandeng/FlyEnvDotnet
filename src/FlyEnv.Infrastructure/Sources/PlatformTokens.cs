using FlyEnv.Core.Platform;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 平台标识 → 源 os 令牌（win/mac/linux）的单一事实源（P7/P12）。
/// OneEnv 接口与 URL 模板共用同一映射，避免重复实现（FLY1202）。
/// </summary>
internal static class PlatformTokens
{
    /// <summary>将平台标识投影为源请求/模板的 os 令牌。</summary>
    /// <param name="os">平台标识。</param>
    /// <returns>win/mac/linux（未知兜底 win）。</returns>
    internal static string OsToken(PlatformId os) => os switch
    {
        PlatformId.Windows => "win",
        PlatformId.MacOS => "mac",
        PlatformId.Linux => "linux",
        _ => "win",
    };
}
