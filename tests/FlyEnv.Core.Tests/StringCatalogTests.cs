using FluentAssertions;
using FlyEnv.Core.Localization;

namespace FlyEnv.Core.Tests;

/// <summary>
/// StringCatalog 契约测试：注册/取用往返、未知键兜底、culture 回退与归一化、测试隔离。
/// 隔离策略：每用例唯一 key 前缀 + ResetForTests 清空，避免跨用例污染。
/// </summary>
public class StringCatalogTests
{
    private static string UniqueKey(string member) => "test.stringCatalog." + member;

    public StringCatalogTests()
    {
        StringCatalog.ResetForTests();
    }

    [Fact(DisplayName = "Register+Get：往返取回原文案")]
    public void Register_ThenGet_ReturnsValue()
    {
        var key = UniqueKey("roundtrip");
        StringCatalog.Register(key, "你好，世界");

        StringCatalog.Get(key).Should().Be("你好，世界");
    }

    [Fact(DisplayName = "未知键：fail-closed 返回 key 本身，不抛")]
    public void Get_UnknownKey_ReturnsKey()
    {
        var key = UniqueKey("unknown");
        StringCatalog.Get(key).Should().Be(key);
    }

    [Fact(DisplayName = "缺失 culture：精确未命中回退 zh-CN 默认值")]
    public void Get_MissingCulture_FallsBackToZhCn()
    {
        var key = UniqueKey("fallback");
        StringCatalog.Register(key, "中文文案");

        StringCatalog.Get(key, "en-US").Should().Be("中文文案");
    }

    [Fact(DisplayName = "culture 归一化：大小写/空白变体命中同一条目")]
    public void Get_CultureNormalization_Matches()
    {
        var key = UniqueKey("normalize");
        StringCatalog.Register(key, "命中", "ZH-CN");

        StringCatalog.Get(key, " zh-cn ").Should().Be("命中");
        StringCatalog.Get(key, null).Should().Be("命中");
    }

    [Fact(DisplayName = "ResetForTests：清空后未知键兜底")]
    public void Reset_ClearsEntries()
    {
        var key = UniqueKey("reset");
        StringCatalog.Register(key, "临时");

        StringCatalog.ResetForTests();

        StringCatalog.Get(key).Should().Be(key);
    }

    [Fact(DisplayName = "接口契约：IStringCatalog 实现与静态目录行为一致")]
    public void Interface_BehavesLikeStaticCatalog()
    {
        // 静态 StringCatalog 即接口实现（P7 接缝验证：实现可用接口引用）。
        IStringCatalog catalog = new StaticStringCatalogAdapter();
        var key = UniqueKey("iface");
        catalog.Register(key, "接口文案");

        catalog.Get(key).Should().Be("接口文案");
        catalog.Get(key, "fr").Should().Be("接口文案"); // 回退 zh-CN
    }

    // 适配器：静态目录的接口形态（生产 P7 可替换为 JSON/X7 实现）。
    private sealed class StaticStringCatalogAdapter : IStringCatalog
    {
        public void Register(string key, string value, string? culture = StringCatalog.DefaultCulture)
            => StringCatalog.Register(key, value, culture);

        public string Get(string key, string? culture = null)
            => StringCatalog.Get(key, culture);
    }
}
