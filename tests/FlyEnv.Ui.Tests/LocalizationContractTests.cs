using System.Reflection;
using System.Text.Json;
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
        var en = LoadPack("en-US");

        zh.Count.Should().BeGreaterThan(200, "语言包应承载全部 UI 正文");
        en.Keys.Should().BeEquivalentTo(zh.Keys,
            "en-US 与 zh-CN 的 key 集合必须逐一对齐（新增 key 必须两边同步）");

        // 值不允许为空：空值会在界面上表现为空白而非回退文案。
        foreach (var (key, value) in zh.Concat(en))
            value.Should().NotBeNullOrEmpty($"key {key} 的文案不允许为空");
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
