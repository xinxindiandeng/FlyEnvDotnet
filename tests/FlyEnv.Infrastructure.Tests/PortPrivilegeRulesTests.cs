using System.Buffers.Binary;
using FlyEnv.Infrastructure.Privileges;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 端口特权判定规则测试（Linux rootless）。
///
/// 这些用例全部是**纯函数**：不读 procfs、不做 setcap、不要求 root。
/// 之所以能这样测，是因为 <see cref="PortPrivilegeRules"/> 把"取事实"和"下结论"分开了——
/// 否则每条分支都要在真实 root / 真实文件能力之间来回切换，在 CI 里既慢又不可重复。
/// </summary>
public class PortPrivilegeRulesTests
{
    // 构造一个 vfs_cap_data blob：revision 2 布局（20 字节），可指定 effective 与 permitted 位。
    private static byte[] BuildCapBlob(bool effective, uint permittedLow, uint revision = 0x02000000)
    {
        var blob = new byte[20];
        var magic = revision | (effective ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), magic);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), permittedLow);
        // data[1]（高 32 位）留 0：CAP_NET_BIND_SERVICE=10 落在低位字里。
        return blob;
    }

    [Theory(DisplayName = "特权端口判定：严格小于分界线才算特权（1024 本身不特权）")]
    [InlineData(80, 1024, true)]
    [InlineData(443, 1024, true)]
    [InlineData(1023, 1024, true)]
    [InlineData(1024, 1024, false)]
    [InlineData(8080, 1024, false)]
    [InlineData(80, 0, false)]      // sysctl 放宽到 0：所有端口都免特权
    [InlineData(0, 1024, false)]    // 非法端口不算
    public void IsPrivilegedPort_ComparesAgainstBoundary(int port, int start, bool expected)
        => PortPrivilegeRules.IsPrivilegedPort(port, start).Should().Be(expected);

    [Theory(DisplayName = "sysctl 解析：正常值/带换行/非法值回落默认 1024")]
    [InlineData("1024\n", 1024)]
    [InlineData("0\n", 0)]
    [InlineData("  80  ", 80)]
    [InlineData("", 1024)]
    [InlineData(null, 1024)]
    [InlineData("not-a-number", 1024)]
    [InlineData("-1", 1024)]
    [InlineData("70000", 1024)]  // 超出端口范围 → 视为读到脏数据
    public void ParseUnprivilegedPortStart_FallsBackToDefault(string? content, int expected)
        => PortPrivilegeRules.ParseUnprivilegedPortStart(content).Should().Be(expected);

    [Fact(DisplayName = "能力位：带 EFFECTIVE 且含 CAP_NET_BIND_SERVICE → 采信")]
    public void BlobGrants_EffectiveAndBitSet_ReturnsTrue()
    {
        var blob = BuildCapBlob(effective: true, permittedLow: 1u << PortPrivilegeRules.CapNetBindService);
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeTrue();
    }

    [Fact(DisplayName = "能力位：只有 permitted 没有 EFFECTIVE → 不采信（execve 后拿不到能力）")]
    public void BlobGrants_NotEffective_ReturnsFalse()
    {
        var blob = BuildCapBlob(effective: false, permittedLow: 1u << PortPrivilegeRules.CapNetBindService);
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeFalse();
    }

    [Fact(DisplayName = "能力位：只授了别的能力（如 CAP_NET_RAW）→ 不采信")]
    public void BlobGrants_OtherCapabilityOnly_ReturnsFalse()
    {
        // CAP_NET_RAW = 13
        var blob = BuildCapBlob(effective: true, permittedLow: 1u << 13);
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeFalse();
    }

    [Theory(DisplayName = "能力位：残缺 blob / 未知 revision → 一律不采信（fail-closed）")]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(11)]
    public void BlobGrants_TruncatedBlob_ReturnsFalse(int length)
    {
        var blob = new byte[length];
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeFalse();
    }

    [Fact(DisplayName = "能力位：未知 revision → 不采信")]
    public void BlobGrants_UnknownRevision_ReturnsFalse()
    {
        var blob = BuildCapBlob(effective: true, permittedLow: 1u << PortPrivilegeRules.CapNetBindService, revision: 0x09000000);
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeFalse();
    }

    [Fact(DisplayName = "能力位：revision 3（24 字节，带 rootid）同样能读出低 32 位")]
    public void BlobGrants_Revision3_ReadsLowWord()
    {
        var blob = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), 0x03000000u | 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), 1u << PortPrivilegeRules.CapNetBindService);
        PortPrivilegeRules.BlobGrantsNetBindService(blob).Should().BeTrue();
    }

    [Theory(DisplayName = "uid_map：仅单行恒等全量映射才是真实 root")]
    [InlineData("         0          0 4294967295\n", true)]
    [InlineData("0 0 4294967295", true)]
    [InlineData("         0       1000          1\n", false)]  // rootless 容器典型映射
    [InlineData("0 0 65536\n", false)]                        // 部分映射（仍是 userns）
    [InlineData("0 0 4294967295\n0 0 4294967295\n", false)]   // 多行 → 嵌套 userns
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRealRoot_RequiresIdentityFullRangeMap(string? content, bool expected)
        => PortPrivilegeRules.IsRealRoot(content).Should().Be(expected);

    [Fact(DisplayName = "综合判定：非 Linux → Unsupported，且允许启动（保持既有行为）")]
    public void Decide_NotLinux_UnsupportedButStartable()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: false, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: [80], binaryPath: "/x/nginx");

        decision.State.Should().Be(PortPrivilegeState.Unsupported);
        decision.Reason.Should().Be(PortPrivilegeReason.NotLinux);
        decision.CanStart.Should().BeTrue();
        decision.SuggestedCommand.Should().BeNull();
    }

    [Fact(DisplayName = "综合判定：无特权端口 → NotRequired")]
    public void Decide_NoPrivilegedPort_NotRequired()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: [8080, 3306], binaryPath: "/x/mysqld");

        decision.State.Should().Be(PortPrivilegeState.NotRequired);
        decision.Reason.Should().Be(PortPrivilegeReason.NoPrivilegedPort);
        decision.PrivilegedPorts.Should().BeEmpty();
        decision.CanStart.Should().BeTrue();
    }

    [Fact(DisplayName = "综合判定：ports 为 null（未声明）→ NotRequired，不误拦")]
    public void Decide_NullPorts_NotRequired()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: null, binaryPath: "/x/bin");

        decision.State.Should().Be(PortPrivilegeState.NotRequired);
        decision.CanStart.Should().BeTrue();
    }

    [Fact(DisplayName = "综合判定：sysctl 放宽到 0 → 80 端口也算 NotRequired")]
    public void Decide_BoundaryZero_AllPortsUnprivileged()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 0, hasBindCapability: false,
            declaredPorts: [80, 443], binaryPath: "/x/caddy");

        decision.State.Should().Be(PortPrivilegeState.NotRequired);
        decision.CanStart.Should().BeTrue();
    }

    [Fact(DisplayName = "综合判定：真实 root → AlreadyPermitted")]
    public void Decide_RealRoot_AlreadyPermitted()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: true, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: [80, 443], binaryPath: "/x/nginx");

        decision.State.Should().Be(PortPrivilegeState.AlreadyPermitted);
        decision.Reason.Should().Be(PortPrivilegeReason.RunningAsRoot);
        decision.PrivilegedPorts.Should().Equal(80, 443);
        decision.CanStart.Should().BeTrue();
    }

    [Fact(DisplayName = "综合判定：文件能力存在 → AlreadyPermitted")]
    public void Decide_CapabilityPresent_AlreadyPermitted()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: true,
            declaredPorts: [80], binaryPath: "/x/nginx");

        decision.State.Should().Be(PortPrivilegeState.AlreadyPermitted);
        decision.Reason.Should().Be(PortPrivilegeReason.FileCapabilityPresent);
        decision.CanStart.Should().BeTrue();
    }

    [Fact(DisplayName = "综合判定：普通用户 + 无能力 → NeedsGrant，且给出可粘贴的 setcap 命令")]
    public void Decide_MissingCapability_NeedsGrantWithCommand()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: [443, 80, 80], binaryPath: "/opt/flyenv/modules/nginx/1.28.0/nginx");

        decision.State.Should().Be(PortPrivilegeState.NeedsGrant);
        decision.Reason.Should().Be(PortPrivilegeReason.MissingCapability);
        decision.CanStart.Should().BeFalse();
        // 去重 + 升序：档案里重复/乱序声明不该让提示信息抖动。
        decision.PrivilegedPorts.Should().Equal(80, 443);
        decision.SuggestedCommand.Should().Be(
            "sudo setcap cap_net_bind_service=+ep '/opt/flyenv/modules/nginx/1.28.0/nginx'");
    }

    [Fact(DisplayName = "综合判定：二进制路径缺失 → NeedsGrant 但不给命令（不知道该作用于哪个文件）")]
    public void Decide_BinaryMissing_NoSuggestedCommand()
    {
        var decision = PortPrivilegeRules.Decide(
            isLinux: true, isRealRoot: false, unprivilegedPortStart: 1024, hasBindCapability: false,
            declaredPorts: [80], binaryPath: null);

        decision.State.Should().Be(PortPrivilegeState.NeedsGrant);
        decision.Reason.Should().Be(PortPrivilegeReason.BinaryUnreadable);
        decision.SuggestedCommand.Should().BeNull();
    }

    [Fact(DisplayName = "建议命令：路径含空格与单引号时按 POSIX 规则转义")]
    public void SuggestSetCapCommand_EscapesQuotesAndSpaces()
    {
        PortPrivilegeRules.SuggestSetCapCommand("/opt/my app/it's/nginx")
            .Should().Be("sudo setcap cap_net_bind_service=+ep '/opt/my app/it'\\''s/nginx'");
        PortPrivilegeRules.SuggestRemoveCapCommand("/opt/nginx")
            .Should().Be("sudo setcap -r '/opt/nginx'");
    }

    [Theory(DisplayName = "privileges 词表：已知令牌可识别，逗号分隔可含多个")]
    [InlineData("net.bind.privileged", true)]
    [InlineData("admin", false)]               // 声明 admin 不等于声明低端口绑定
    [InlineData("admin,net.bind.privileged", true)]
    [InlineData("net.bind.privilege", false)]  // 拼写错误必须能查出来
    [InlineData(null, false)]
    public void PrivilegeTokens_Has_MatchesKnownTokens(string? declaration, bool expected)
        => PrivilegeTokens.Has(declaration, PrivilegeTokens.NetBindPrivileged).Should().Be(expected);

    [Theory(DisplayName = "privileges 词表：未声明不算非法，拼错算非法")]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("admin", true)]
    [InlineData("net.bind.privileged", true)]
    [InlineData("net.bind.privilege", false)]
    public void PrivilegeTokens_IsKnownOrEmpty(string? token, bool expected)
        => PrivilegeTokens.IsKnownOrEmpty(token).Should().Be(expected);
}
