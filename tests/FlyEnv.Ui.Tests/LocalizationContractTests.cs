using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlyEnv.Core.Localization;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// i18n 完整性契约（P1-3 验收保障）：
/// 语言包 key 集合跨 culture 对齐（防手工编辑漂移静默回退）、
/// UiStrings 全部 getter 解析为正文而非 key 直出、双语言取值可区分。
/// 注：不动全局 culture（LanguagePacks.Apply 是进程级状态），一律用显式 culture 查询，
/// 避免与并行测试（其余 VM 测试断言中文文案）竞态。
/// </summary>
public sealed class LocalizationContractTests
{
    private static readonly Assembly UiAssembly = typeof(LanguagePacks).Assembly;

    // ---- 测试数据 ----

    /// <summary>读取内嵌语言包 JSON（资源名形如 FlyEnv.Ui.Lang.zh-CN.json）。</summary>
    private static Dictionary<string, string> LoadPack(string culture)
    {
        var name = UiAssembly.GetManifestResourceNames()
            .Single(n => n.EndsWith($".Lang.{culture}.json", StringComparison.OrdinalIgnoreCase));
        using var stream = UiAssembly.GetManifestResourceStream(name);
        stream.Should().NotBeNull($"内嵌资源 {name} 必须存在");
        using var document = JsonDocument.Parse(stream!);
        return document.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty, StringComparer.Ordinal);
    }

    // ---- 用例 ----

    [Fact]
    public void LanguagePacks_KeySets_AlignAcrossCultures()
    {
        var zh = LoadPack("zh-CN");

        zh.Count.Should().BeGreaterThan(400, "语言包应承载全部 UI 正文");

        // 31 个内置包必须与 zh-CN 逐一对齐：只对齐 en-US 会漏掉其余 28 个包，
        // 缺 key 时界面会静默回退中文（曾发生：新增功能 35 个 key 只有中英两包）。
        foreach (var option in LanguagePacks.Supported)
        {
            var pack = LoadPack(option.Code);
            pack.Keys.Should().BeEquivalentTo(zh.Keys,
                $"{option.Code} 与 zh-CN 的 key 集合必须逐一对齐（新增 key 必须所有包同步）");

            // 值不允许为空：空值会在界面上表现为空白而非回退文案。
            foreach (var (key, value) in pack)
                value.Should().NotBeNullOrEmpty($"{option.Code}.json 的 {key} 文案不允许为空");
        }
    }

    [Fact]
    public void LanguagePacks_Placeholders_MatchZhCn()
    {
        // {0}/{1} 是 string.Format 契约：翻译漏占位符会在运行时原样露出或吞掉参数。
        var zh = LoadPack("zh-CN");
        var placeholder = new Regex(@"\{\d+\}", RegexOptions.CultureInvariant);

        foreach (var option in LanguagePacks.Supported)
        {
            var pack = LoadPack(option.Code);
            foreach (var (key, value) in pack)
            {
                placeholder.Matches(value).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal)
                    .Should().Equal(
                        placeholder.Matches(zh[key]).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal),
                        $"{option.Code}.json 的 {key} 占位符必须与 zh-CN 一致");
            }
        }
    }

    [Fact]
    public void NewUiTexts_AreLocalized_NotEnglishPlaceholders()
    {
        // 2026-12 补齐的这批文案（曾整批缺失或英文占位）锁死"翻过"，防止再次回退。
        // ui.site.btn.edit 在印尼语中恰为 "Edit"，属合法同形，故不在锁死列表。
        var keys = new[]
        {
            "ui.sidebar.search", "ui.sidebar.noMatch",
            "ui.site.useSsl", "ui.site.useSslHint",
            "ui.pma.header", "ui.pma.noInstalled",
            "ui.site.btn.save", "ui.site.editing",
            "ui.settings.downloadsDir", "ui.settings.downloadsDirHint", "ui.settings.savedRestart",
            "ui.site.notFound", "ui.about.demoReference", "ui.pkg.importFilter",
            "ui.notify.dismiss",
        };
        var english = LoadPack("en-US");
        foreach (var option in LanguagePacks.Supported)
        {
            if (option.Code == "en-US")
                continue;

            var pack = LoadPack(option.Code);
            foreach (var key in keys)
                pack[key].Should().NotBe(english[key], $"{option.Code}.json 的 {key} 仍是英文占位");
        }
    }

    [Theory]
    [InlineData("ja-JP", "app.cron.preset.everyMinute", "毎分")]
    [InlineData("ru-RU", "app.cron.preset.everyMinute", "Каждую минуту")]
    [InlineData("bn-BD", "app.cron.preset.everyMinute", "প্রতি মিনিটে")]
    [InlineData("ja-JP", "app.notify.title.installDone", "インストール完了")]
    [InlineData("en-US", "app.cron.defaultName", "Task")]
    public void AppLayerStrings_AreServedFromLoadedPacks(string culture, string key, string expected)
    {
        // 应用层（cron 预设/校验、通知标题、AI 模板名）与 UI 壳共用同一个目录。
        // 只测 JSON 对齐不够：这里证明运行时 Get(culture) 真的取到译文（否则界面仍回退中文）。
        LanguagePacks.LoadAll();
        StringCatalog.Get(key, culture).Should().Be(expected);
    }

    [Fact]
    public void LanguagePacks_Lookup_DistinguishesCultures()
    {
        LanguagePacks.LoadAll(); // 幂等；确保包已注册。

        // 品牌名等专有名词两语言可能相同（如 ui.window.title="FlyEnv.NET"），
        // 故选按钮/提示类 prose key 断言单点差异，再统计整包差异比例。
        var zh = StringCatalog.Get("ui.btn.refresh", "zh-CN");
        var en = StringCatalog.Get("ui.btn.refresh", "en-US");

        zh.Should().NotBeNullOrEmpty();
        en.Should().NotBeNullOrEmpty();
        en.Should().NotBe(zh, "按钮文案两种语言必须可区分");
        en.Should().NotStartWith("ui.", "未注册 key 才会原样返回（key 直出）");

        // 整包统计：绝大多数 key 两语言值不同（品牌名/数字类 key 允许相同）。
        var zhPack = LoadPack("zh-CN");
        var enPack = LoadPack("en-US");
        var differing = zhPack.Count(kv => enPack[kv.Key] != kv.Value);
        differing.Should().BeGreaterThan(zhPack.Count / 2,
            "en-US 应是真实翻译，而非 zh-CN 的复制");
    }

    [Fact]
    public void UiStrings_Getters_NeverReturnRawKey()
    {
        // 触发静态构造（LanguagePacks.LoadAll）。
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(UiStrings).TypeHandle);

        var properties = typeof(UiStrings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(string))
            .ToArray();

        properties.Length.Should().BeGreaterThan(50, "UiStrings 应承载全部 UI 文案 getter");

        var failures = new List<string>();
        foreach (var property in properties)
        {
            var value = (string)property.GetValue(null)!;
            if (string.IsNullOrEmpty(value))
                failures.Add($"{property.Name}: 空文案");
            else if (value.StartsWith("ui.", StringComparison.Ordinal))
                failures.Add($"{property.Name}: key 直出（{value}）——语言包缺 key");
        }

        failures.Should().BeEmpty("UiStrings 所有 getter 必须解析为正文：\n" + string.Join("\n", failures));
    }

    [Fact]
    public void Supported_Contains_LoadedPacks_Only()
    {
        // 下拉选项必须与实际内嵌语言包一一对应（防"可选语言但包缺失"）。
        var packs = UiAssembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Lang.", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[(n.LastIndexOf(".Lang.", StringComparison.Ordinal) + ".Lang.".Length)..^".json".Length])
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        LanguagePacks.Supported.Select(o => o.Code).OrderBy(n => n, StringComparer.Ordinal)
            .Should().Equal(packs);
    }
}
