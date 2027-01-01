using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 一覧に表示する日時を、時刻帯・オフセット・<see cref="DateTimeKind"/> を持たない秒単位の壁時計として表します。
/// プレイログのDATE、プレイリスト詳細のADD DATE、プレイリスト一覧のLAST UPDATEの検索が共有します。
/// </summary>
internal readonly struct WallClockSecond : IComparable<WallClockSecond>, IEquatable<WallClockSecond>
{
    private readonly int year;
    private readonly int month;
    private readonly int day;
    private readonly int hour;
    private readonly int minute;
    private readonly int second;

    private WallClockSecond(int year, int month, int day, int hour, int minute, int second)
    {
        _ = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        this.year = year;
        this.month = month;
        this.day = day;
        this.hour = hour;
        this.minute = minute;
        this.second = second;
    }

    /// <summary>
    /// Gets the four-digit calendar year component.
    /// </summary>
    internal int Year => year;

    /// <summary>
    /// Gets the calendar month component.
    /// </summary>
    internal int Month => month;

    /// <summary>
    /// Gets the calendar day component.
    /// </summary>
    internal int Day => day;

    /// <summary>
    /// Gets the hour component.
    /// </summary>
    internal int Hour => hour;

    /// <summary>
    /// Gets the minute component.
    /// </summary>
    internal int Minute => minute;

    /// <summary>
    /// Gets the second component.
    /// </summary>
    internal int Second => second;

    /// <summary>
    /// Projects Unix-second data into the displayed wall-clock components for a specific time zone.
    /// </summary>
    /// <param name="unixSeconds">The source Unix timestamp in whole seconds.</param>
    /// <param name="timeZone">The time zone used only for the projection.</param>
    /// <returns>The projected year, month, day, hour, minute, and second.</returns>
    internal static WallClockSecond FromUnixSeconds(long unixSeconds, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        DateTime utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        DateTime displayed = TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone);
        return FromDateTime(displayed);
    }

    /// <summary>
    /// Projects a displayed date value while deliberately ignoring its kind and sub-second ticks.
    /// </summary>
    /// <param name="value">The displayed date value whose calendar components are used.</param>
    /// <returns>The value's year, month, day, hour, minute, and second.</returns>
    internal static WallClockSecond FromDateTime(DateTime value)
    {
        return new WallClockSecond(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second);
    }

    /// <summary>
    /// Creates an unspecified <see cref="DateTime"/> containing these display components.
    /// </summary>
    /// <returns>A date value with no offset or local-time ambiguity metadata.</returns>
    internal DateTime ToDateTime()
    {
        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
    }

    /// <summary>
    /// Formats this value using the canonical search timestamp representation.
    /// </summary>
    /// <returns>The invariant <c>yyyy/MM/dd HH:mm:ss</c> representation.</returns>
    internal string ToCanonicalTimestamp()
    {
        return year.ToString("D4", CultureInfo.InvariantCulture)
            + "/" + month.ToString("D2", CultureInfo.InvariantCulture)
            + "/" + day.ToString("D2", CultureInfo.InvariantCulture)
            + " " + hour.ToString("D2", CultureInfo.InvariantCulture)
            + ":" + minute.ToString("D2", CultureInfo.InvariantCulture)
            + ":" + second.ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public int CompareTo(WallClockSecond other)
    {
        int comparison = year.CompareTo(other.year);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = month.CompareTo(other.month);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = day.CompareTo(other.day);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = hour.CompareTo(other.hour);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = minute.CompareTo(other.minute);
        return comparison != 0 ? comparison : second.CompareTo(other.second);
    }

    /// <inheritdoc />
    public bool Equals(WallClockSecond other)
    {
        return year == other.year
            && month == other.month
            && day == other.day
            && hour == other.hour
            && minute == other.minute
            && second == other.second;
    }

    /// <inheritdoc />
    public override bool Equals(object obj)
    {
        return obj is WallClockSecond other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return HashCode.Combine(year, month, day, hour, minute, second);
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return ToCanonicalTimestamp();
    }
}

/// <summary>
/// <c>date:</c> 検索の構文と、両端を含む壁時計の範囲です。日時列を持つ各一覧が共有し、
/// 選択行からの範囲作成だけはプレイログの操作が使います。
/// </summary>
internal sealed class DateSearchTerm
{
    // 表示をコピーした日時と既存のslash日時を、同じ壁時計秒として受理する。
    private static readonly string[] LocalTimestampFormats = ["yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss"];

    private static readonly string[] ExactDayFormats =
    [
        "yyyy-MM-dd",
        "yyyy/M/d",
        "yyyy/MM/dd",
        "yyyyMMdd"
    ];

    private DateSearchTerm(WallClockSecond start, WallClockSecond end)
    {
        Start = start;
        End = end;
    }

    /// <summary>
    /// Gets the inclusive local wall-clock start of this term.
    /// </summary>
    internal WallClockSecond Start { get; }

    /// <summary>
    /// Gets the inclusive local wall-clock end of this term.
    /// </summary>
    internal WallClockSecond End { get; }

    /// <summary>
    /// Gets the canonical closed-range clause emitted for a selection snapshot.
    /// </summary>
    internal string Clause =>
        $"date:\"{Start.ToCanonicalTimestamp()}..{End.ToCanonicalTimestamp()}\"";

    /// <summary>
    /// 固定Gregorianの日付とハイフン・slash日時を、時刻帯変換せず壁時計の検索条件へ解析します。
    /// </summary>
    /// <param name="term">The normalized field term.</param>
    /// <param name="parsed">The parsed local wall-clock term when successful.</param>
    /// <returns><see langword="true"/> when the term is a supported exact day, timestamp, or closed range.</returns>
    internal static bool TryParse(string term, out DateSearchTerm parsed)
    {
        parsed = null;
        string text = term?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return false;
        }

        const string delimiter = "..";
        int delimiterIndex = text.IndexOf(delimiter, StringComparison.Ordinal);
        if (delimiterIndex >= 0)
        {
            if (text.IndexOf(delimiter, delimiterIndex + delimiter.Length, StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            string startText = text[..delimiterIndex];
            string endText = text[(delimiterIndex + delimiter.Length)..];
            if (!TryParseLocalTimestamp(startText, out WallClockSecond start)
                || !TryParseLocalTimestamp(endText, out WallClockSecond end)
                || start.CompareTo(end) > 0)
            {
                return false;
            }

            parsed = new DateSearchTerm(start, end);
            return true;
        }

        if (TryParseLocalTimestamp(text, out WallClockSecond timestamp))
        {
            parsed = new DateSearchTerm(timestamp, timestamp);
            return true;
        }

        if (!DateTime.TryParseExact(
                text,
                ExactDayFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime day))
        {
            return false;
        }

        var dayStart = WallClockSecond.FromDateTime(day.Date);
        var dayEnd = WallClockSecond.FromDateTime(
            day.Date.AddHours(23).AddMinutes(59).AddSeconds(59));
        parsed = new DateSearchTerm(dayStart, dayEnd);
        return true;
    }

    /// <summary>
    /// Captures the minimum and maximum displayed PlayedAt values from a multi-row selection.
    /// </summary>
    /// <param name="rows">The selected Play Log rows in their current table order.</param>
    /// <param name="snapshot">The immutable local wall-clock range snapshot.</param>
    /// <returns><see langword="true"/> only when at least two Play Log rows are selected.</returns>
    internal static bool TryCreate(IEnumerable<PlayHistoryRow> rows, out DateSearchTerm snapshot)
    {
        snapshot = null;
        WallClockSecond[] playedAt = [.. (rows ?? [])
            .Where(row => row != null)
            .Select(row => row.PlayedAtWallClockSecond)];
        if (playedAt.Length < 2)
        {
            return false;
        }

        snapshot = new DateSearchTerm(playedAt.Min(), playedAt.Max());
        return true;
    }

    /// <summary>
    /// Tests one displayed wall-clock value against this inclusive range.
    /// </summary>
    /// <param name="displayedAt">The displayed wall-clock second.</param>
    /// <returns><see langword="true"/> when the value lies within the closed range.</returns>
    internal bool Matches(WallClockSecond displayedAt)
    {
        return displayedAt.CompareTo(Start) >= 0 && displayedAt.CompareTo(End) <= 0;
    }

    /// <summary>
    /// Appends this canonical clause while preserving the caller's keyword text exactly.
    /// </summary>
    /// <param name="keywordFilter">The existing keyword filter.</param>
    /// <returns>The existing filter followed by this term using the contract's spacing rule.</returns>
    internal string AppendTo(string keywordFilter)
    {
        string existing = keywordFilter ?? string.Empty;
        if (existing.Length == 0)
        {
            return Clause;
        }

        return char.IsWhiteSpace(existing[^1])
            ? existing + Clause
            : existing + " " + Clause;
    }

    private static bool TryParseLocalTimestamp(string text, out WallClockSecond timestamp)
    {
        if (!DateTime.TryParseExact(
                text ?? string.Empty,
                LocalTimestampFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime parsed))
        {
            timestamp = default;
            return false;
        }

        timestamp = WallClockSecond.FromDateTime(parsed);
        return true;
    }
}
