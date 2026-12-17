using System.Globalization;

namespace Evtx2Txt.Core;

/// <summary>
/// イベントログ（.evtx / .etl）に適用する抽出条件。
/// 指定した条件はすべて AND で評価する。テキスト・.xlsx には適用しない。
/// </summary>
public sealed class EventFilter
{
    public static readonly EventFilter None = new(null, null, null, null);

    public EventFilter(
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        IEnumerable<int>? eventIds,
        IEnumerable<string>? providers)
    {
        FromUtc = fromUtc?.ToUniversalTime();
        ToUtc = toUtc?.ToUniversalTime();
        EventIds = eventIds is null ? null : new HashSet<int>(eventIds);
        Providers = providers is null
            ? null
            : new HashSet<string>(providers, StringComparer.OrdinalIgnoreCase);
        IsActive = FromUtc is not null ||
                   ToUtc is not null ||
                   EventIds is { Count: > 0 } ||
                   Providers is { Count: > 0 };
    }

    /// <summary>下限（この日時以降、UTC）。</summary>
    public DateTimeOffset? FromUtc { get; }

    /// <summary>上限（この日時以前、UTC）。日付のみの指定はその日の終わりまで。</summary>
    public DateTimeOffset? ToUtc { get; }

    public IReadOnlySet<int>? EventIds { get; }

    public IReadOnlySet<string>? Providers { get; }

    public bool IsActive { get; }

    public bool Matches(EventItem item) => Matches(item.Time, item.EventId, item.Provider);

    public bool Matches(DateTimeOffset? time, int eventId, string? provider)
    {
        if (EventIds is { Count: > 0 } && !EventIds.Contains(eventId))
        {
            return false;
        }

        if (Providers is { Count: > 0 })
        {
            if (string.IsNullOrEmpty(provider) || !Providers.Contains(provider))
            {
                return false;
            }
        }

        if (FromUtc is { } from && (time is not { } start || start < from))
        {
            return false;
        }

        if (ToUtc is { } to && (time is not { } end || end > to))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 索引・JSON 用の説明。UTC・不変カルチャのみを使い、実行環境に依存しない。
    /// </summary>
    public string Describe()
    {
        if (!IsActive)
        {
            return "なし";
        }

        var parts = new List<string>();
        if (FromUtc is not null || ToUtc is not null)
        {
            var from = FromUtc is { } f ? FormatBound(f, wholeDay: false) : "指定なし";
            var to = ToUtc is { } t
                ? FormatBound(t, wholeDay: t.TimeOfDay == EndOfDay)
                : "指定なし";
            parts.Add($"期間 {from} 〜 {to}");
        }

        if (EventIds is { Count: > 0 } ids)
        {
            parts.Add($"EventID {string.Join(", ", ids.Order())}");
        }

        if (Providers is { Count: > 0 } providers)
        {
            parts.Add($"Provider {string.Join(", ", providers.Order(StringComparer.OrdinalIgnoreCase))}");
        }

        return string.Join(" / ", parts);
    }

    private static readonly TimeSpan EndOfDay =
        TimeSpan.FromDays(1) - TimeSpan.FromTicks(1);

    private static string FormatBound(DateTimeOffset value, bool wholeDay)
    {
        var utc = value.ToUniversalTime();
        return wholeDay
            ? $"{utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} (終日) UTC"
            : $"{utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC";
    }
}
