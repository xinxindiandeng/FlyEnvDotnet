using System.Text.RegularExpressions;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.ContractTests;

/// <summary>
/// 模块契约测试基类（P2 M1 / 验收清单 7）。
/// [Trait("Category","Contract")] 使 `dotnet test --filter "Category=Contract"` 精确命中。
/// 提供：读取随模块目录携带的 PlatformProfile（经加载器强校验）、断言全平台节齐备、
/// 断言版本探测正则命中样本输出、断言 binLayout 渲染路径位于安装根内。
/// </summary>
[Trait("Category", "Contract")]
public abstract class ModuleContractTestBase
{
    /// <summary>读取模块输出目录下的 PlatformProfile.json 并强校验。</summary>
    /// <param name="moduleFolder">模块文件夹名（与 src/FlyEnv.Modules 下一致，如 "Nginx"）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>校验通过的档案。</returns>
    protected static async Task<PlatformProfile> LoadProfileAsync(string moduleFolder, CancellationToken ct)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Profiles", moduleFolder, "PlatformProfile.json");
        var loader = new PlatformProfileLoader();
        return await loader.LoadAsync(path, ct);
    }

    /// <summary>断言档案三平台节齐备且每节核心字段完整。</summary>
    /// <param name="profile">档案。</param>
    protected static void AssertPlatformComplete(PlatformProfile profile)
    {
        profile.Platforms.Keys.Should().Contain(new[] { "win", "linux", "macos" }, "全平台节必填（§18.2）");
        foreach (var (os, section) in profile.Platforms)
        {
            section.Package.App.Should().NotBeNullOrWhiteSpace($"{os}.package.app 必填");
            section.BinLayout.Should().NotBeEmpty($"{os}.binLayout 必填");
            section.StartTemplate.Should().NotBeNullOrWhiteSpace($"{os}.startTemplate 必填");
            section.StopMode.Should().NotBeNullOrWhiteSpace($"{os}.stopMode 必填");
        }
    }

    /// <summary>断言版本探测正则命中样本输出（合并 stdout+stderr，覆盖 stderr 变体）。</summary>
    /// <param name="profile">档案。</param>
    /// <param name="sample">样本输出（含版本号）。</param>
    /// <param name="expectedVersion">期望捕获的版本号。</param>
    protected static void AssertProbeRegex(PlatformProfile profile, string sample, string expectedVersion)
    {
        var match = Regex.Match(sample, profile.VersionProbe.Regex);
        match.Success.Should().BeTrue($"probe 正则 {profile.VersionProbe.Regex} 应命中样本");
        match.Groups[1].Value.Should().Be(expectedVersion, "正则应捕获版本号");
    }

    /// <summary>断言 binLayout 渲染路径全部位于安装根内（无硬编码绝对目录）。</summary>
    /// <param name="profile">档案。</param>
    protected static void AssertBinLayoutWithinRoot(PlatformProfile profile)
    {
        const string root = "/opt/flyenv/root"; // 契约用固定根，渲染后须在其下。
        foreach (var (os, section) in profile.Platforms)
        {
            foreach (var entry in section.BinLayout)
            {
                var rendered = entry.Replace("{root}", root, StringComparison.OrdinalIgnoreCase);
                rendered.StartsWith(root, StringComparison.OrdinalIgnoreCase).Should().BeTrue($"{os} binLayout 须基于 {{root}} 渲染，不得硬编码绝对目录：{entry}");
                rendered.Should().NotContain("..", $"{os} binLayout 禁止路径逃逸：{entry}");
            }
        }
    }

    /// <summary>
    /// 可控平台信息桩（配置/日志定位按平台分支的测试共用）。
    /// 模块配置/日志路径不依赖平台时，传任意 Id 即可。
    /// </summary>
    protected sealed class StubPlatformInfo : IPlatformInfo
    {
        public StubPlatformInfo(PlatformId id) => Id = id;
        public PlatformId Id { get; }
        public string Arch => "x64";
        public string Libc => "-";
        public string Rid => Id switch
        {
            PlatformId.Windows => "win-x64",
            PlatformId.Linux => "linux-x64",
            _ => "osx-x64",
        };
        public IReadOnlyList<PlatformId> All { get; } = new[] { PlatformId.Windows, PlatformId.Linux, PlatformId.MacOS };
        public PlatformCapabilities Capabilities { get; } = new();
        public LibcInfo LibcInfo { get; } = new();
    }
}
