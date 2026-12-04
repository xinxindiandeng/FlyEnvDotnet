using System.Globalization;
using System.Text.Json;
using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// 语言包加载器（i18n 数据面）：把内嵌 <c>Lang/{culture}.json</c> 注册进 <see cref="StringCatalog"/>。
/// 新增语言只加一份 JSON（csproj 通配内嵌），不改 C#；缺失 key 由 StringCatalog 回退 zh-CN。
/// </summary>
public static class LanguagePacks
{
    /// <summary>内置可选语言（原生名称不翻译；下拉与持久化共用）。</summary>
    public static IReadOnlyList<LanguageOption> Supported { get; } = new[]
    {
        new LanguageOption("zh-CN", "简体中文"),
        new LanguageOption("zh-Hant", "繁體中文"),
        new LanguageOption("en-US", "English"),
        new LanguageOption("ja-JP", "日本語"),
        new LanguageOption("ko-KR", "한국어"),
        new LanguageOption("de-DE", "Deutsch"),
        new LanguageOption("fr-FR", "Français"),
        new LanguageOption("es-ES", "Español"),
        new LanguageOption("ru-RU", "Русский"),
        new LanguageOption("pt-BR", "Português (Brasil)"),
        new LanguageOption("it-IT", "Italiano"),
        new LanguageOption("pt-PT", "Português (Portugal)"),
        new LanguageOption("nl-NL", "Nederlands"),
        new LanguageOption("pl-PL", "Polski"),
        new LanguageOption("tr-TR", "Türkçe"),
        new LanguageOption("uk-UA", "Українська"),
        new LanguageOption("id-ID", "Bahasa Indonesia"),
        new LanguageOption("vi-VN", "Tiếng Việt"),
        new LanguageOption("sv-SE", "Svenska"),
        new LanguageOption("da-DK", "Dansk"),
        new LanguageOption("nb-NO", "Norsk bokmål"),
        new LanguageOption("cs-CZ", "Čeština"),
        new LanguageOption("ro-RO", "Română"),
        new LanguageOption("fi-FI", "Suomi"),
        new LanguageOption("hu-HU", "Magyar"),
        new LanguageOption("el-GR", "Ελληνικά"),
        new LanguageOption("bg-BG", "Български"),
        new LanguageOption("hr-HR", "Hrvatski"),
        new LanguageOption("ar-SA", "العربية"),
        new LanguageOption("az-AZ", "Azərbaycan dili"),
        new LanguageOption("bn-BD", "বাংলা"),
    };

    // 幂等：UiStrings 静态构造与测试可能重复调用，只加载一次。
    private static int _loaded;

    /// <summary>加载全部内嵌语言包（幂等；首次访问 UiStrings 时触发）。</summary>
    public static void LoadAll()
    {
        if (Interlocked.Exchange(ref _loaded, 1) == 1)
            return;

        var assembly = typeof(LanguagePacks).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            // 资源名形如 FlyEnv.Ui.Lang.zh-CN.json；按 .Lang. 段解析 culture。
            const string marker = ".Lang.";
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            var index = name.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0)
                continue;

            var culture = name[(index + marker.Length)..^".json".Length];
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
                continue;

            using var document = JsonDocument.Parse(stream);
            foreach (var property in document.RootElement.EnumerateObject())
                StringCatalog.Register(property.Name, property.Value.GetString() ?? property.Name, culture);
        }
    }

    /// <summary>
    /// 从 settings.json 读取 language 并应用 UI culture（缺失/损坏保持默认 zh-CN）。
    /// 宿主在建 VM 前调用，保证静态文案按目标语言解析。
    /// </summary>
    /// <param name="settingsPath">settings.json 路径。</param>
    public static void ApplyFromSettings(string settingsPath)
    {
        var culture = StringCatalog.DefaultCulture;
        try
        {
            if (File.Exists(settingsPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (document.RootElement.TryGetProperty("language", out var language)
                    && language.GetString() is { Length: > 0 } name)
                {
                    culture = name;
                }
            }
        }
        catch (Exception)
        {
            // 缺失/损坏/无权限 → 默认语言，不阻塞启动。
        }

        Apply(culture);
    }

    /// <summary>应用 UI culture（同时设默认线程，避免后台线程回退系统语言）。</summary>
    /// <param name="culture">culture 名称（如 en-US）。</param>
    public static void Apply(string culture)
    {
        try
        {
            var info = CultureInfo.GetCultureInfo(culture);
            CultureInfo.DefaultThreadCurrentUICulture = info;
            CultureInfo.CurrentUICulture = info;
        }
        catch (CultureNotFoundException)
        {
            // 非法 culture → 保持进程默认。
        }
    }
}

/// <summary>语言选项：<see cref="Code"/> 为持久化值，<see cref="DisplayName"/> 为下拉显示名。</summary>
/// <param name="Code">culture 名称（如 en-US）。</param>
/// <param name="DisplayName">原生语言名（如 English）。</param>
public sealed record LanguageOption(string Code, string DisplayName);
