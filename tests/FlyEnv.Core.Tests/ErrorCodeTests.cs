using FluentAssertions;
using FlyEnv.Core.Errors;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// 错误码（ErrorCode）契约：分层、全局唯一、值语义。
/// 唯一性以值相等为基础——相同码字符串的比较必须按值（而非引用）判定，
/// 这是「错误码全局唯一」约束与去重/聚合的前提（开发文档 C5 / 编程规范 §13）。
/// </summary>
public class ErrorCodeTests
{
    [Fact]
    public void Equal_codes_are_value_equal_regardless_of_instance()
    {
        var a = new ErrorCode("core.module.duplicate");
        var b = new ErrorCode("core.module.duplicate");

        (a == b).Should().BeTrue();
        a.Equals(b).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
    }

    [Fact]
    public void Distinct_codes_are_not_equal()
    {
        new ErrorCode("core.module.duplicate").Should().NotBe(new ErrorCode("core.module.missing"));
    }

    [Fact]
    public void None_is_empty_code()
    {
        ErrorCode.None.Code.Should().BeEmpty();
        ErrorCode.None.ToString().Should().BeEmpty();
    }

    [Fact]
    public void Null_code_normalizes_to_empty()
    {
        new ErrorCode(null!).Code.Should().BeEmpty();
    }

    [Fact]
    public void Whitespace_code_is_preserved_not_trimmed()
    {
        // ErrorCode 仅对 null 归一为空，不做空白裁剪（形态正确性由调用方保证）。
        new ErrorCode("   ").Code.Should().Be("   ");
    }
}
