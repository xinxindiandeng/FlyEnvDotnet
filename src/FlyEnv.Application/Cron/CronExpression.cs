using System.Globalization;

namespace FlyEnv.Application.Cron;

/// <summary>
/// 标准 5 字段 cron 表达式（分 时 日 月 周）：解析 + 匹配 + 下次执行时间计算。
/// 支持 <c>*</c>、<c>a</c>、<c>a-b</c>、<c>*/n</c>、<c>a-b/n</c>、<c>a/n</c> 与逗号列表；
/// 周字段 0/7 均为周日。语义遵循 POSIX cron：日与周同时受限时「任一匹配」即命中。
/// 纯计算、无 IO、无时区转换（按传入时间自身的偏移推进），可完全单测。
/// </summary>
public sealed class CronExpression
{
    private readonly HashSet<int> _minutes;
    private readonly HashSet<int> _hours;
    private readonly HashSet<int> _daysOfMonth;
    private readonly HashSet<int> _months;
    private readonly HashSet<int> _daysOfWeek;
    private readonly bool _dayOfMonthRestricted;
    private readonly bool _dayOfWeekRestricted;
    private readonly int[] _sortedHours;
    private readonly int[] _sortedMinutes;

    private CronExpression(
        HashSet<int> minutes, HashSet<int> hours, HashSet<int> daysOfMonth,
        HashSet<int> months, HashSet<int> daysOfWeek, string text)
    {
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
        _dayOfMonthRestricted = !IsFullRange(daysOfMonth, 1, 31);
        _dayOfWeekRestricted = !IsFullRange(daysOfWeek, 0, 6);
        _sortedHours = hours.Order().ToArray();
        _sortedMinutes = minutes.Order().ToArray();
        Text = text;
    }

    /// <summary>规范化后的表达式文本（字段间单空格）。</summary>
    public string Text { get; }

    /// <summary>
    /// 解析表达式。
    /// </summary>
    /// <param name="text">表达式文本（5 个空白分隔字段）。</param>
    /// <param name="expression">解析成功时的实例。</param>
    /// <param name="error">失败原因（成功时为 null）。</param>
    /// <returns>是否解析成功。</returns>
    public static bool TryParse(string? text, out CronExpression? expression, out string? error)
    {
        expression = null;
        error = null;

        var fields = (text ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
        {
            error = string.Format(CultureInfo.CurrentCulture, CronStrings.NeedFiveFields, fields.Length);
            return false;
        }

        if (!TryParseField(fields[0], 0, 59, out var minutes, out error)
            || !TryParseField(fields[1], 0, 23, out var hours, out error)
            || !TryParseField(fields[2], 1, 31, out var daysOfMonth, out error)
            || !TryParseField(fields[3], 1, 12, out var months, out error)
            || !TryParseField(fields[4], 0, 7, out var daysOfWeek, out error))
            return false;

        // 周字段 7 与 0 同义（周日）。
        if (daysOfWeek.Remove(7))
            daysOfWeek.Add(0);

        expression = new CronExpression(
            minutes, hours, daysOfMonth, months, daysOfWeek,
            string.Join(' ', fields));
        return true;
    }

    /// <summary>该时刻是否命中（秒被忽略）。</summary>
    /// <param name="time">待判断时刻。</param>
    /// <returns>是否命中。</returns>
    public bool Matches(DateTimeOffset time)
    {
        if (!_minutes.Contains(time.Minute) || !_hours.Contains(time.Hour) || !_months.Contains(time.Month))
            return false;
        return MatchesDay(time);
    }

    /// <summary>
    /// 计算严格晚于 <paramref name="after"/> 的下一次执行时刻（分钟粒度）。
    /// </summary>
    /// <param name="after">基准时刻（返回值必大于它）。</param>
    /// <param name="maxDays">向前搜索的天数上限（默认 1500 天，覆盖闰年 2/29 组合）。</param>
    /// <returns>下一次执行时刻；在上限内无解时返回 null（如 2 月 30 日）。</returns>
    public DateTimeOffset? NextOccurrence(DateTimeOffset after, int maxDays = 1500)
    {
        var start = new DateTimeOffset(
            after.Year, after.Month, after.Day, after.Hour, after.Minute, 0, after.Offset).AddMinutes(1);

        var day = new DateTimeOffset(start.Year, start.Month, start.Day, 0, 0, 0, start.Offset);
        for (var i = 0; i <= maxDays; i++)
        {
            var candidateDay = day.AddDays(i);
            if (!_months.Contains(candidateDay.Month) || !MatchesDay(candidateDay))
                continue;

            foreach (var hour in _sortedHours)
            {
                foreach (var minute in _sortedMinutes)
                {
                    var candidate = new DateTimeOffset(
                        candidateDay.Year, candidateDay.Month, candidateDay.Day, hour, minute, 0, start.Offset);
                    if (candidate >= start)
                        return candidate;
                }
            }
        }

        return null;
    }

    // 日/周匹配（POSIX：两者同时受限时取「或」）。
    private bool MatchesDay(DateTimeOffset time)
    {
        var domHit = _daysOfMonth.Contains(time.Day);
        var dowHit = _daysOfWeek.Contains((int)time.DayOfWeek);
        if (_dayOfMonthRestricted && _dayOfWeekRestricted)
            return domHit || dowHit;
        if (_dayOfMonthRestricted)
            return domHit;
        if (_dayOfWeekRestricted)
            return dowHit;
        return true;
    }

    private static bool IsFullRange(HashSet<int> set, int min, int max)
    {
        for (var i = min; i <= max; i++)
        {
            if (!set.Contains(i))
                return false;
        }
        return true;
    }

    // 单字段解析：列表 → 项（*、a、a-b、*/n、a-b/n、a/n）。
    private static bool TryParseField(
        string field, int min, int max, out HashSet<int> values, out string? error)
    {
        values = [];
        error = null;

        foreach (var part in field.Split(','))
        {
            var item = part.Trim();
            if (item.Length == 0)
            {
                error = string.Format(CultureInfo.CurrentCulture, CronStrings.EmptyItem, field);
                return false;
            }

            var step = 1;
            var slash = item.IndexOf('/', StringComparison.Ordinal);
            if (slash >= 0)
            {
                var stepText = item[(slash + 1)..];
                item = item[..slash];
                if (!int.TryParse(stepText, NumberStyles.Integer, CultureInfo.InvariantCulture, out step) || step <= 0)
                {
                    error = string.Format(CultureInfo.CurrentCulture, CronStrings.BadStep, field);
                    return false;
                }
            }

            int from;
            int to;
            if (item == "*")
            {
                from = min;
                to = max;
            }
            else
            {
                var dash = item.IndexOf('-', StringComparison.Ordinal);
                if (dash >= 0)
                {
                    if (!TryParseInt(item[..dash], out from) || !TryParseInt(item[(dash + 1)..], out to))
                    {
                        error = string.Format(CultureInfo.CurrentCulture, CronStrings.BadRange, field);
                        return false;
                    }
                }
                else
                {
                    if (!TryParseInt(item, out from))
                    {
                        error = string.Format(CultureInfo.CurrentCulture, CronStrings.BadNumber, field);
                        return false;
                    }
                    // a/n 语义：从 a 到上界按 n 步进；无步进时就是单值。
                    to = slash >= 0 ? max : from;
                }
            }

            if (from < min || to > max || from > to)
            {
                error = string.Format(CultureInfo.CurrentCulture, CronStrings.OutOfRange, field, min, max);
                return false;
            }

            for (var value = from; value <= to; value += step)
                values.Add(value);
        }

        return true;
    }

    private static bool TryParseInt(string text, out int value)
        => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>常用预设（界面下拉用；与 demo ScheduleHelper 的常见档位对齐）。</summary>
    public static IReadOnlyList<CronPreset> Presets { get; } =
    [
        new CronPreset(CronStrings.PresetEveryMinute, "* * * * *"),
        new CronPreset(CronStrings.PresetEvery5Min, "*/5 * * * *"),
        new CronPreset(CronStrings.PresetEvery15Min, "*/15 * * * *"),
        new CronPreset(CronStrings.PresetHourly, "0 * * * *"),
        new CronPreset(CronStrings.PresetDailyMidnight, "0 0 * * *"),
        new CronPreset(CronStrings.PresetDaily9, "0 9 * * *"),
        new CronPreset(CronStrings.PresetWeeklyMonday9, "0 9 * * 1"),
        new CronPreset(CronStrings.PresetMonthly1st, "0 0 1 * *"),
    ];
}

/// <summary>cron 预设（名称 + 表达式）。</summary>
/// <param name="Name">显示名。</param>
/// <param name="Expression">表达式。</param>
public sealed record CronPreset(string Name, string Expression);
