using System.Globalization;

namespace FlyEnv.Core.PlatformProfiles;

/// <summary>
/// PlatformProfile 校验器（P2 M1.0 第二步 / 架构 §18.2）。
/// 纯函数、无 IO：全平台节（win/linux/macos）必填、每节核心字段必填、版本探测必填。
/// 校验失败返回错误列表（空=通过）；由加载器/契约测试拒绝不完整档案。
/// </summary>
public static class PlatformProfileValidator
{
    // 全平台必填键（大小写不敏感）。
    private static readonly string[] RequiredPlatforms = ["win", "linux", "macos"];

    /// <summary>
    /// 校验平台档案。
    /// </summary>
    /// <param name="profile">档案。</param>
    /// <returns>错误列表（空=通过）。</returns>
    public static IReadOnlyList<string> Validate(PlatformProfile? profile)
    {
        if (profile is null)
            return new[] { PlatformProfileStrings.ModuleAppRequired };

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(profile.Module.App))
            errors.Add(PlatformProfileStrings.ModuleAppRequired);
        if (string.IsNullOrWhiteSpace(profile.Module.Category))
            errors.Add(PlatformProfileStrings.ModuleCategoryRequired);

        // 缺任一平台节即拒绝（验收清单/§18.2 强制）。
        foreach (var os in RequiredPlatforms)
        {
            if (!profile.Platforms.ContainsKey(os))
            {
                errors.Add(string.Format(CultureInfo.CurrentCulture, PlatformProfileStrings.MissingPlatform, os));
                continue;
            }

            var section = profile.Platforms[os];
            if (string.IsNullOrWhiteSpace(section.Package.App))
                errors.Add(string.Format(CultureInfo.CurrentCulture, PlatformProfileStrings.PackageAppRequired, os));
            if (section.BinLayout.Count == 0)
                errors.Add(string.Format(CultureInfo.CurrentCulture, PlatformProfileStrings.BinLayoutRequired, os));
            if (string.IsNullOrWhiteSpace(section.StartTemplate))
                errors.Add(string.Format(CultureInfo.CurrentCulture, PlatformProfileStrings.StartTemplateRequired, os));
            if (string.IsNullOrWhiteSpace(section.StopMode))
                errors.Add(string.Format(CultureInfo.CurrentCulture, PlatformProfileStrings.StopModeRequired, os));
        }

        if (string.IsNullOrWhiteSpace(profile.VersionProbe.Command))
            errors.Add(PlatformProfileStrings.ProbeCommandRequired);
        if (string.IsNullOrWhiteSpace(profile.VersionProbe.Regex))
            errors.Add(PlatformProfileStrings.ProbeRegexRequired);

        return errors;
    }
}
