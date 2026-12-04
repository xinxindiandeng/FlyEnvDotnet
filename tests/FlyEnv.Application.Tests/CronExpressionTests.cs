using FluentAssertions;
using FlyEnv.Application.Cron;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// cron 表达式：解析（字段/步进/区间/列表）、匹配（日与周 OR 语义）、下次执行计算（跨月/跨年/闰日/无解）。
/// 纯计算，无时钟依赖（基准时刻显式传入）。
/// </summary>
public class CronExpressionTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(8));

    [Theory(DisplayName = "解析：常见写法全部合法")]
    [InlineData("* * * * *")]
    [InlineData("*/5 * * * *")]
    [InlineData("0 9 * * 1")]
    [InlineData("0 0 1 * *")]
    [InlineData("0,30 8-18 * * 1-5")]
    [InlineData("10-50/10 * * * *")]
    [InlineData("5/15 * * * *")]
    [InlineData("0 0 * * 7")]
    public void TryParse_accepts_common_forms(string text)
    {
        CronExpression.TryParse(text, out var expression, out var error).Should().BeTrue(error);
        expression.Should().NotBeNull();
    }

    [Theory(DisplayName = "解析：字段数/步进/范围/数值错误均被拒绝并给出原因")]
    [InlineData("* * * *", "5 个字段")]
    [InlineData("* * * * * *", "5 个字段")]
    [InlineData("*/0 * * * *", "步进")]
    [InlineData("60 * * * *", "范围")]
    [InlineData("* 24 * * *", "范围")]
    [InlineData("0 0 0 * *", "范围")]
    [InlineData("0 0 * 13 *", "范围")]
    [InlineData("0 0 * * 8", "范围")]
    [InlineData("a * * * *", "数值")]
    [InlineData("5-1 * * * *", "范围")]
    [InlineData("1,,2 * * * *", "空项")]
    public void TryParse_rejects_invalid_forms(string text, string expectedFragment)
    {
        CronExpression.TryParse(text, out var expression, out var error).Should().BeFalse();
        expression.Should().BeNull();
        error.Should().Contain(expectedFragment);
    }

    [Fact(DisplayName = "匹配：*/5 只在整 5 分命中")]
    public void Matches_respects_step()
    {
        CronExpression.TryParse("*/5 * * * *", out var expression, out _).Should().BeTrue();

        expression!.Matches(new DateTimeOffset(2026, 12, 1, 10, 5, 0, TimeSpan.Zero)).Should().BeTrue();
        expression.Matches(new DateTimeOffset(2026, 12, 1, 10, 7, 0, TimeSpan.Zero)).Should().BeFalse();
    }

    [Fact(DisplayName = "匹配：周字段 7 与 0 同为周日")]
    public void Matches_treats_seven_as_sunday()
    {
        CronExpression.TryParse("0 0 * * 7", out var expression, out _).Should().BeTrue();

        // 2026-12-06 是周日。
        expression!.Matches(new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero)).Should().BeTrue();
        expression.Matches(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero)).Should().BeFalse();
    }

    [Fact(DisplayName = "匹配：日与周同时受限时取「或」（POSIX 语义）")]
    public void Matches_uses_or_semantics_for_dom_and_dow()
    {
        CronExpression.TryParse("0 0 13 * 5", out var expression, out _).Should().BeTrue();

        // 2026-12-13 是周日但为 13 日 → 命中（日匹配）。
        expression!.Matches(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero)).Should().BeTrue();
        // 2026-12-04 是周五但非 13 日 → 命中（周匹配）。
        expression.Matches(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero)).Should().BeTrue();
        // 2026-12-03 是周四且非 13 日 → 不命中。
        expression.Matches(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero)).Should().BeFalse();
    }

    [Fact(DisplayName = "下次执行：*/5 从 10:03 推到 10:05")]
    public void NextOccurrence_rounds_up_within_hour()
    {
        CronExpression.TryParse("*/5 * * * *", out var expression, out _).Should().BeTrue();

        var next = expression!.NextOccurrence(Base.AddMinutes(3));

        next.Should().Be(new DateTimeOffset(2026, 12, 1, 10, 5, 0, TimeSpan.FromHours(8)));
    }

    [Fact(DisplayName = "下次执行：严格大于基准（同一分钟不再返回）")]
    public void NextOccurrence_is_strictly_after()
    {
        CronExpression.TryParse("0 10 * * *", out var expression, out _).Should().BeTrue();

        var next = expression!.NextOccurrence(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(8)));

        next.Should().Be(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(8)));
    }

    [Fact(DisplayName = "下次执行：跨月（每月 1 日 00:00）")]
    public void NextOccurrence_crosses_month()
    {
        CronExpression.TryParse("0 0 1 * *", out var expression, out _).Should().BeTrue();

        var next = expression!.NextOccurrence(Base);

        next.Should().Be(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(8)));
    }

    [Fact(DisplayName = "下次执行：闰日（2/29）跨年命中")]
    public void NextOccurrence_finds_leap_day()
    {
        CronExpression.TryParse("0 0 29 2 *", out var expression, out _).Should().BeTrue();

        var next = expression!.NextOccurrence(Base);

        next.Should().Be(new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.FromHours(8)));
    }

    [Theory(DisplayName = "下次执行：永不可能的组合返回 null")]
    [InlineData("0 0 30 2 *")]
    [InlineData("0 0 31 4 *")]
    public void NextOccurrence_returns_null_for_impossible_dates(string text)
    {
        CronExpression.TryParse(text, out var expression, out _).Should().BeTrue();

        expression!.NextOccurrence(Base, maxDays: 800).Should().BeNull();
    }

    [Fact(DisplayName = "预设：全部可解析且能算出下次执行")]
    public void Presets_are_valid()
    {
        foreach (var preset in CronExpression.Presets)
        {
            CronExpression.TryParse(preset.Expression, out var expression, out var error)
                .Should().BeTrue($"{preset.Name}: {error}");
            expression!.NextOccurrence(Base).Should().NotBeNull($"{preset.Name} 应有下次执行时间");
        }
    }

    [Fact(DisplayName = "规范化：表达式文本按单空格拼接")]
    public void Text_is_normalized()
    {
        CronExpression.TryParse("  0   9  *  *  1 ", out var expression, out _).Should().BeTrue();

        expression!.Text.Should().Be("0 9 * * 1");
    }
}
