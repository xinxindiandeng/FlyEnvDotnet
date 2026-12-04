using FlyEnv.Core.Localization;

namespace FlyEnv.Core.PlatformProfiles;

/// <summary>
/// PlatformProfile 校验文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 校验错误消息统一于此，契约测试与加载器共用。
/// </summary>
public static class PlatformProfileStrings
{
    static PlatformProfileStrings()
    {
        StringCatalog.Register("platformprofile.moduleAppRequired", "module.app 必填");
        StringCatalog.Register("platformprofile.moduleCategoryRequired", "module.category 必填");
        StringCatalog.Register("platformprofile.missingPlatform", "缺少平台节：{0}");
        StringCatalog.Register("platformprofile.packageAppRequired", "{0}.package.app 必填");
        StringCatalog.Register("platformprofile.binLayoutRequired", "{0}.binLayout 必填");
        StringCatalog.Register("platformprofile.startTemplateRequired", "{0}.startTemplate 必填");
        StringCatalog.Register("platformprofile.stopModeRequired", "{0}.stopMode 必填");
        StringCatalog.Register("platformprofile.probeCommandRequired", "versionProbe.command 必填");
        StringCatalog.Register("platformprofile.probeRegexRequired", "versionProbe.regex 必填");
    }

    /// <summary>module.app 必填。</summary>
    public static string ModuleAppRequired => StringCatalog.Get("platformprofile.moduleAppRequired");

    /// <summary>module.category 必填。</summary>
    public static string ModuleCategoryRequired => StringCatalog.Get("platformprofile.moduleCategoryRequired");

    /// <summary>缺少平台节（{0}=os 键）。</summary>
    public static string MissingPlatform => StringCatalog.Get("platformprofile.missingPlatform");

    /// <summary>package.app 必填（{0}=os 键）。</summary>
    public static string PackageAppRequired => StringCatalog.Get("platformprofile.packageAppRequired");

    /// <summary>binLayout 必填（{0}=os 键）。</summary>
    public static string BinLayoutRequired => StringCatalog.Get("platformprofile.binLayoutRequired");

    /// <summary>startTemplate 必填（{0}=os 键）。</summary>
    public static string StartTemplateRequired => StringCatalog.Get("platformprofile.startTemplateRequired");

    /// <summary>stopMode 必填（{0}=os 键）。</summary>
    public static string StopModeRequired => StringCatalog.Get("platformprofile.stopModeRequired");

    /// <summary>versionProbe.command 必填。</summary>
    public static string ProbeCommandRequired => StringCatalog.Get("platformprofile.probeCommandRequired");

    /// <summary>versionProbe.regex 必填。</summary>
    public static string ProbeRegexRequired => StringCatalog.Get("platformprofile.probeRegexRequired");
}
