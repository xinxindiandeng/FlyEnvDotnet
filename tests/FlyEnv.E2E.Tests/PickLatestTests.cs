namespace FlyEnv.E2ETests;

/// <summary>
/// 「取最新版本」的纯逻辑判据：不联网、不装包，因此不加 <see cref="E2eFactAttribute"/> 门控。
/// </summary>
/// <remarks>
/// 为什么这条纯逻辑值得单独一组用例：它是所有真链路场景的**版本入口**，
/// 一旦选错版本，红的会是下游那句「找不到主类」/「不支持的选项」，
/// 归因方向完全错误（实测代价：java 两条用例因装到 JDK 8 而红了一整轮 CI，
/// 报错信息里没有半个字提到版本选择）。
/// <para>
/// 这里的判据必须能在 <see cref="FlyEnvCli.PickLatest"/> 退化成
/// <see cref="Version.TryParse"/> 时**真的变红**——所以第一条用例直接钉住
/// 那个让解析器失手的输入形状（单段版本号）。
/// </para>
/// </remarks>
public sealed class PickLatestTests
{
    /// <summary>
    /// java 源里的真实版本集合：<c>25</c> 必须胜出，而不是被解析器丢掉后剩下 <c>8.0.432</c>。
    /// </summary>
    /// <remarks>
    /// 这是回归用例，输入照抄真实源（<c>pkg fetch java</c> 返回 25 / 8.0.432 / 1）。
    /// <c>Version.TryParse("25")</c> 返回 false——它要求至少两段——所以旧实现会装 JDK 8。
    /// </remarks>
    [Fact]
    public void SingleSegmentVersion_BeatsMultiSegmentLowerMajor()
    {
        FlyEnvCli.PickLatest(["25", "8.0.432", "1"]).Should().Be(
            "25",
            "单段版本号 25 是 JDK 25，必须胜过 8.0.432；取到 8.0.432 说明比较器又要求「至少两段」了");
    }

    /// <summary>段数不同时按 0 补齐：<c>1.10</c> 大于 <c>1.9</c>（数字段比较，不是字典序）。</summary>
    [Fact]
    public void MissingSegments_AreTreatedAsZero()
    {
        FlyEnvCli.PickLatest(["1.9", "1.10"]).Should().Be("1.10", "10 > 9 必须按数字比，而不是按字符串比");
    }

    /// <summary>常规三段式版本号仍按原语义取最大。</summary>
    [Fact]
    public void MultiSegmentVersions_AreComparedNumerically()
    {
        FlyEnvCli.PickLatest(["1.26.9", "1.27.5", "1.27.4"]).Should().Be("1.27.5");
    }

    /// <summary>带预发布后缀的版本不因为后缀而变小：<c>1.2.3-rc1</c> 大于 <c>1.2.2</c>。</summary>
    /// <remarks>
    /// 后缀只在同段号之间才有意义（<c>1.2.3-rc1</c> vs <c>1.2.3</c>），本工具不承担那个精度：
    /// 它只需要选出「比现有版本新」的那个来跑用例。若将来要区分预发布，必须显式加规则并补用例，
    /// 而不是靠"看起来对"。
    /// </remarks>
    [Fact]
    public void PrereleaseSuffix_DoesNotDemoteVersion()
    {
        FlyEnvCli.PickLatest(["1.2.2", "1.2.3-rc1"]).Should().Be("1.2.3-rc1");
    }

    /// <summary>空列表必须显式报错，不能返回空串让下游拿空版本去装包。</summary>
    [Fact]
    public void EmptyList_Throws()
    {
        var act = () => FlyEnvCli.PickLatest([]);
        act.Should().Throw<ArgumentException>("版本列表为空时没有任何「最新」可言，静默返回空串只会把错误推到安装步骤");
    }

    /// <summary>版本号切段规则：数字前缀、非数字前缀、后缀都要按约定处理。</summary>
    /// <param name="raw">原始版本串。</param>
    /// <param name="expected">期望的数字段。</param>
    [Theory]
    [InlineData("8.0.432", new[] { 8, 0, 432 })]
    [InlineData("25", new[] { 25 })]
    [InlineData("v1.2.3", new[] { 1, 2, 3 })]
    [InlineData("1.27.5-rc1", new[] { 1, 27, 5, 0 })]
    [InlineData("latest", new[] { 0 })]
    public void VersionKey_SplitsIntoNumericSegments(string raw, int[] expected)
    {
        FlyEnvCli.VersionKey(raw).Should().Equal(
            expected, $"{raw} 的切段结果决定了它跟别的版本怎么比大小");
    }
}
