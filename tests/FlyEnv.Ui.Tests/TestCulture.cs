using System.Globalization;
using System.Runtime.CompilerServices;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 测试进程固定 UI culture 为 zh-CN：Ui 语言包含 en-US，若跟随宿主系统语言，
/// 断言中文文案（如「已启动」「失败」）会随机器漂移。ApplyFromSettings 不在测试中调用，故此处兜底。
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        CultureInfo.DefaultThreadCurrentUICulture = zh;
        CultureInfo.CurrentUICulture = zh;
    }
}
