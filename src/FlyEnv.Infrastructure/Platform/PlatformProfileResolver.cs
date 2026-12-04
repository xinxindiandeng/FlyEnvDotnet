using System.Globalization;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>
/// 平台档案解析器（P2 I3 平台陷阱）。
/// 解析当前平台对应节；Linux 且档案声明 libcVariants 时强校验当前 libc ∈ 变体，
/// 否则明确报错（Alpine 装错 glibc 包被拦截，验收清单 3）。
/// </summary>
public sealed class PlatformProfileResolver
{
    /// <summary>
    /// 解析当前平台节。
    /// </summary>
    /// <param name="profile">平台档案。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="errors">失败原因（成功为 null）。</param>
    /// <returns>当前平台节；不适用/不匹配返回 null。</returns>
    public PlatformSection? Resolve(PlatformProfile profile, IPlatformInfo platform, out IReadOnlyList<string>? errors)
    {
        var osKey = OsKey(platform.Id);
        if (!profile.Platforms.TryGetValue(osKey, out var section))
        {
            errors = new[] { string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.SectionMissing, osKey) };
            return null;
        }

        // Linux + libcVariants 非空：强校验（I3：Alpine 必须选 musl 变体或明确报错）。
        if (platform.Id == PlatformId.Linux && section.Package.LibcVariants.Count > 0)
        {
            var current = NormalizeLibc(platform.Libc);
            var matched = section.Package.LibcVariants.Any(v => NormalizeLibc(v) == current);
            if (!matched)
            {
                errors = new[]
                {
                    string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.LibcMismatch, platform.Libc, string.Join("/", section.Package.LibcVariants)),
                };
                return null;
            }
        }

        errors = null;
        return section;
    }

    // 平台键（与 PlatformProfile 约定一致：win/linux/macos）。
    private static string OsKey(PlatformId id) => id switch
    {
        PlatformId.Windows => "win",
        PlatformId.Linux => "linux",
        PlatformId.MacOS => "macos",
        _ => "win",
    };

    // libc 归一化（"musl"/"glibc"/"-" → 小写；"-" 视为不适用）。
    private static string NormalizeLibc(string libc)
        => string.IsNullOrWhiteSpace(libc) || libc == "-" ? "any" : libc.Trim().ToLowerInvariant();
}
