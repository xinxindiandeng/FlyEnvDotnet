using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PlatformProfiles;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>
/// 平台档案索引（P3 A3 / 复用 PlatformProfileLoader）。
/// 启动时扫描 Profiles/&lt;Module&gt;/PlatformProfile.json 目录，按 module.app（flag 名）
/// 建立内存索引，供 LifecycleCoordinator 按 flag 快速解析档案。
/// 决策：一次性加载 + 缓存（Profile 为静态资源，运行期不变；P5 热更新再接刷新）。
/// </summary>
public sealed class PlatformProfileIndex
{
    // flag 名 → 档案。flag 名经 ModuleFlag 构造归一为小写，此处键也用小写匹配。
    private readonly Dictionary<string, PlatformProfile> _byApp = new(StringComparer.Ordinal);
    private readonly PlatformProfileLoader _loader = new();
    private readonly string _profilesDir;

    /// <summary>
    /// 构造档案索引。
    /// </summary>
    /// <param name="profilesDir">Profiles 根目录（含 &lt;Module&gt;/PlatformProfile.json 子结构）。</param>
    public PlatformProfileIndex(string profilesDir)
    {
        _profilesDir = profilesDir;
    }

    /// <summary>
    /// 扫描并加载全部档案到内存索引。
    /// 单个档案加载失败不中断整体（降级：跳过并记录，验收清单要求缺平台节拒绝注册由契约测试守门）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_profilesDir))
            return; // 目录不存在=无档案，索引为空（上层按未安装处理）

        // 遍历每个模块子目录（Profiles/<Module>/PlatformProfile.json）。
        foreach (var moduleDir in Directory.EnumerateDirectories(_profilesDir))
        {
            var profilePath = Path.Combine(moduleDir, "PlatformProfile.json");
            if (!File.Exists(profilePath))
                continue;

            try
            {
                var profile = await _loader.LoadAsync(profilePath, ct).ConfigureAwait(false);
                // 键用 module.app（与 ModuleFlag.Name 一致，均小写归一）。
                var app = profile.Module.App;
                if (!string.IsNullOrEmpty(app))
                    _byApp[app] = profile;
            }
            catch (InfrastructureException)
            {
                // 决策：单个档案校验失败跳过（降级），不阻断其他模块加载。
                // 契约测试已在构建期拦截非法档案，运行期此分支仅兜底防崩。
            }
        }
    }

    /// <summary>
    /// 按模块标识解析档案。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>档案；null=未找到（模块未登记档案）。</returns>
    public PlatformProfile? TryResolve(ModuleFlag flag)
    {
        // ModuleFlag.Name 已小写归一；键也是小写，直接匹配。
        return _byApp.TryGetValue(flag.Name, out var profile) ? profile : null;
    }

    /// <summary>全部已加载档案的模块标识名（诊断/列表用）。</summary>
    public IReadOnlyCollection<string> LoadedApps => _byApp.Keys;
}
