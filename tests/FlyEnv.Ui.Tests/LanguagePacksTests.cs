using System.Text.Json;
using FlyEnv.Core.Localization;
using FlyEnv.Ui;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 语言包契约测试：内嵌 Lang/*.json 能被 LanguagePacks 解析并注册，全部内置语言的文案可取。
/// （非中文语言漏翻会回退 zh-CN，故用「与中文文案不同」作为漏翻检查。）
/// </summary>
public class LanguagePacksTests
{
    public LanguagePacksTests() => LanguagePacks.LoadAll();

    /// <summary>抽样 key：覆盖主壳/菜单/设置/模块页/总览/分组文案。</summary>
    public static readonly string[] SampleKeys =
    [
        "ui.toolbar.startAll",
        "ui.toolbar.groupDo",
        "ui.menu.logCenter",
        "ui.menu.update",
        "ui.settings.language",
        "ui.settings.languageRestartHint",
        "ui.tab.service",
        "ui.module.running",
        "ui.overview.title",
        "ui.group.webServer",
    ];

    /// <summary>
    /// 提权（isSudo）+ 诊断页运行权限文案：31 个语言包必须都有。
    /// </summary>
    public static readonly string[] SudoKeys =
    [
        "ui.customer.sudoBadge",
        "ui.customer.sudoBadgePending",
        "ui.customer.sudoBadgeUnsupported",
        "ui.customer.sudoRestart",
        "ui.customer.sudoRestartTip",
        "ui.customer.sudoFieldHint",
        "ui.diag.privilege",
        "ui.diag.privilegeElevated",
        "ui.diag.privilegeStandard",
        "ui.diag.privilegeUnsupported",
    ];

    [Theory(DisplayName = "全部内置语言：抽样文案可取且与中文不同")]
    [MemberData(nameof(SupportedCultureKeys))]
    public void AllCultures_CoverSampleKeys(string culture, string key)
    {
        var zh = StringCatalog.Get(key, "zh-CN");
        var text = StringCatalog.Get(key, culture);

        text.Should().NotBe(key, $"{culture} 语言包必须覆盖 {key}");
        text.Should().NotBe(zh, $"{culture} 不应回退到中文文案");
    }

    public static IEnumerable<object[]> SupportedCultureKeys()
        => from option in LanguagePacks.Supported
           where option.Code != "zh-CN"
           from key in SampleKeys
           select new object[] { option.Code, key };

    [Fact(DisplayName = "未覆盖 culture：回退 zh-CN 而非 key 直出")]
    public void UnknownCulture_FallsBackToZhCn()
        => StringCatalog.Get("ui.toolbar.startAll", "xx-XX").Should().Be("全部启动");

    [Fact(DisplayName = "全部语言包：内嵌 JSON 里真的有这些 key（直接读包，不走回退）")]
    public void AllPacks_ContainKeysInPackItself()
    {
        foreach (var option in LanguagePacks.Supported)
        {
            var present = PackValues(option.Code);
            foreach (var key in SampleKeys
                         .Concat(SudoKeys)
                         .Concat(["ui.settings.startServicesOnLaunch", "ui.settings.launchOnStartup"]))
            {
                present.Should().ContainKey(key, $"{option.Code}.json 缺少 key：{key}");
            }
        }
    }

    /// <summary>
    /// 提权/诊断文案不得是英文占位：除 en-US 外，每个包的文案都必须与英文不同。
    /// </summary>
    /// <remarks>
    /// 这条判据来自上一批的诚实登记（28 个包曾是英文占位，见审计文档 §3.6.7）。
    /// "有 key" 与 "翻过" 是两件事：前者只能保证界面不吐 key，后者才决定用户能不能读懂。
    /// </remarks>
    [Fact(DisplayName = "提权/诊断文案已本地化（不是英文占位）")]
    public void SudoAndDiagTexts_AreLocalized_NotEnglishPlaceholders()
    {
        var english = PackValues("en-US");
        foreach (var option in LanguagePacks.Supported)
        {
            if (option.Code == "en-US")
                continue;

            var pack = PackValues(option.Code);
            foreach (var key in SudoKeys)
            {
                pack[key].Should().NotBe(
                    english[key], $"{option.Code}.json 的 {key} 仍是英文占位");
            }
        }
    }

    // 直接读内嵌语言包本身，而不是 StringCatalog.Get：
    // Get 未命中会回退 zh-CN（不是回吐 key），所以 "Get(...) != key" 这类断言对
    // "漏翻/缺 key" 是**永远绿**的——它测不到自己要测的东西（本文件原断言正是如此，
    // 实测删掉 da-DK 的一个 key 仍然通过）。判"语言包到底有没有这个 key"只能看包。
    private static IReadOnlyDictionary<string, string> PackValues(string culture)
    {
        var assembly = typeof(LanguagePacks).Assembly;
        var suffix = ".Lang." + culture + ".json";
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("缺少内嵌语言包：" + culture);

        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("语言包资源打不开：" + name);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateObject()
            .ToDictionary(static property => property.Name,
                static property => property.Value.GetString() ?? string.Empty,
                StringComparer.Ordinal);
    }
}
