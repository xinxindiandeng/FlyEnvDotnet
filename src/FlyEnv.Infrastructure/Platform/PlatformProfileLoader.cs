using System.Globalization;
using System.Text.Json;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Json;
using FlyEnv.Core.PlatformProfiles;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>
/// 平台档案加载器（P2 M1 / I3）。
/// 读取 PlatformProfile.json → 源生成反序列化（AOT 安全）→ 强校验（缺平台节拒绝）。
/// 失败统一转 InfrastructureException（外部故障信封），供契约测试与装配层捕获。
/// </summary>
public sealed class PlatformProfileLoader
{
    /// <summary>
    /// 加载并校验平台档案。
    /// </summary>
    /// <param name="path">Profile 路径。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>校验通过的档案。</returns>
    /// <exception cref="InfrastructureException">文件缺失或校验失败。</exception>
    public async Task<PlatformProfile> LoadAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.platform.profileNotFound"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.ProfileNotFound, path),
            });

        await using var fs = File.OpenRead(path);
        var profile = await JsonSerializer.DeserializeAsync<PlatformProfile>(fs, FlyEnvJsonContext.Default.PlatformProfile, ct).ConfigureAwait(false);

        var errors = PlatformProfileValidator.Validate(profile);
        if (errors.Count > 0)
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.platform.profileInvalid"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.ProfileInvalid, string.Join("; ", errors)),
            });

        return profile!;
    }
}
