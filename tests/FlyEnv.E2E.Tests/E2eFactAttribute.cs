namespace FlyEnv.E2ETests;

/// <summary>
/// 真链路用例的开关：<b>只有</b> <c>FLYENV_E2E=1</c> 才真的执行，否则 Skip。
/// </summary>
/// <remarks>
/// 为什么用 Skip 而不是不加这个测试：跳过会出现在报告里（Skipped 计数），
/// 于是"这组用例存在但从没跑过"这件事是可查的事实；而把它藏进注释里，
/// 下一个人根本不会知道有这条链路需要验证。
/// <para>
/// 为什么不用 <c>[Trait]</c> + <c>--filter</c> 控制：filter 忘了加就会在本机跑真实下载，
/// 而本机常驻服务占着 3306/80，跑出来的红是环境冲突——那种红会教人"忽略这组用例"，
/// 比没有更糟。默认关闭、CI 显式打开，方向才是对的。
/// </para>
/// </remarks>
public sealed class E2eFactAttribute : FactAttribute
{
    /// <summary>门控变量名（CI 的 e2e job 设为 1）。</summary>
    public const string GateVariable = "FLYENV_E2E";

    /// <summary>构造：未开门控时把用例标为跳过并说明原因。</summary>
    public E2eFactAttribute()
    {
        if (!E2eGate.Enabled)
            Skip = $"{GateVariable}!=1：真链路需要下载真实模块并占用真实端口，由 GitHub Actions 的 e2e job 执行";
    }
}

/// <summary>门控判定（集中一处，避免各用例各写一遍字符串）。</summary>
internal static class E2eGate
{
    /// <summary>是否允许跑真链路。</summary>
    public static bool Enabled =>
        string.Equals(Environment.GetEnvironmentVariable(E2eFactAttribute.GateVariable), "1", StringComparison.Ordinal);
}
