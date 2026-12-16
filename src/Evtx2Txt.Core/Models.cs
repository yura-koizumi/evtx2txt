namespace Evtx2Txt.Core;

public enum InputKind
{
    Evtx,
    Etl,
    Text,
    Xlsx
}

/// <summary>変換対象 1 件。</summary>
public sealed record InputFile(
    string FullPath,
    string RelativePath,
    InputKind Kind,
    long Length,
    string BaseName,
    string Extension)
{
    /// <summary>衝突回避後の論理名（拡張子なし）。例: <c>ServerA_System_evtx</c></summary>
    public string LogicalName { get; set; } = "";
}

/// <summary>スキップ・失敗の理由。</summary>
public enum SkipReason
{
    /// <summary>元ファイルが 0 バイト。</summary>
    SrcEmpty,

    /// <summary>バイトはあるが BOM・NUL・空白・改行のみ。</summary>
    SrcBlank,

    /// <summary>イベントが 0 件。</summary>
    NoEvents,

    /// <summary>イベントはあるが絞り込みで 0 件（バリアント固有）。</summary>
    FilteredOut,

    /// <summary>エンコード判定不能（失敗扱い）。</summary>
    EncodeUnknown,

    /// <summary>解析自体が例外で停止（失敗扱い）。</summary>
    ReadError
}

public static class SkipReasonExtensions
{
    /// <summary>失敗として数える理由か。</summary>
    public static bool IsFailure(this SkipReason reason) =>
        reason is SkipReason.EncodeUnknown or SkipReason.ReadError;

    public static string Code(this SkipReason reason) => reason switch
    {
        SkipReason.SrcEmpty => "SRC_EMPTY",
        SkipReason.SrcBlank => "SRC_BLANK",
        SkipReason.NoEvents => "NO_EVENTS",
        SkipReason.FilteredOut => "FILTERED_OUT",
        SkipReason.EncodeUnknown => "ENCODE_UNKNOWN",
        SkipReason.ReadError => "READ_ERROR",
        _ => reason.ToString()
    };

    /// <summary>索引・サマリに出す日本語の説明。</summary>
    public static string Describe(this SkipRecord record)
    {
        return record.Reason switch
        {
            SkipReason.SrcEmpty => "元ファイルが 0 バイト（収集に失敗している可能性）",
            SkipReason.SrcBlank => "実質空（BOM・空白・改行のみ）",
            SkipReason.NoEvents => "イベント 0 件",
            SkipReason.FilteredOut => record.SourceEvents is { } total
                ? $"絞り込みで 0 件（全 {total:N0} 件中）"
                : "絞り込みで 0 件",
            SkipReason.EncodeUnknown => "文字コードを判定できません",
            SkipReason.ReadError => $"読み取りエラー: {record.Message}",
            _ => record.Reason.ToString()
        };
    }
}

/// <summary>出力を作らなかった入力 1 件。</summary>
public sealed record SkipRecord(
    string RelativePath,
    string FileName,
    SkipReason Reason,
    long? Bytes = null,
    long? SourceEvents = null,
    string? Message = null)
{
    /// <summary>JSON 出力用の絶対パス（索引には出さない）。</summary>
    public string? FullPath { get; init; }

    public bool IsFailure => Reason.IsFailure();
}

/// <summary>1 パート（出力 .txt 1 個）の統計。</summary>
public sealed class PartStats
{
    public required string FileName { get; set; }

    /// <summary>入力ルートからの相対パス（バッチ索引に書く）。</summary>
    public string RelativePath { get; set; } = "";

    public long Bytes { get; set; }
    public long Words { get; set; }
    public long Records { get; set; }
    public long Critical { get; set; }
    public long Error { get; set; }
    public long Warning { get; set; }
    public long Other { get; set; }
    public DateTimeOffset? First { get; set; }
    public DateTimeOffset? Last { get; set; }
    public string SourceName { get; set; } = "";
    public string SourceExtension { get; set; } = "";
    public string Category { get; set; } = "";
    public string Variant { get; set; } = "";
    public string? EncodingName { get; set; }

    /// <summary>同一入力内でのパート番号（1 始まり）と総パート数。</summary>
    public int PartIndex { get; set; }
    public int PartCount { get; set; }

    /// <summary>このパートに含まれるイベントの EventID / Provider / 時間帯集計。</summary>
    public EventAggregate Aggregate { get; } = new();

    /// <summary>イベントログ（.evtx / .etl）のパートか。テキスト・xlsx は行数だけを持つ。</summary>
    public bool IsEventLog => Category is "EVTX" or "ETL";

    public long Alerts => Critical + Error + Warning;
}

/// <summary>1 入力ファイルを変換した結果（バリアント単位）。</summary>
public sealed class FileConversionResult
{
    public required InputFile Input { get; init; }
    public required string Variant { get; init; }

    /// <summary>生成したパート。空なら出力なし。</summary>
    public List<PartStats> Parts { get; } = [];

    /// <summary>出力なしの理由（Part があれば null）。</summary>
    public SkipRecord? Skip { get; set; }

    /// <summary>読み飛ばした壊れたレコード数。</summary>
    public int DamagedRecords { get; set; }

    public bool HasOutput => Parts.Count > 0;
}

/// <summary>バッチ 1 個分の割当。</summary>
public sealed class BatchPlan
{
    public required int Number { get; init; }
    public required List<PartStats> Parts { get; init; }
    public required string ClosedBy { get; init; }

    public string DirectoryName => $"batch{Number:D2}";
    public long Words => Parts.Sum(p => p.Words);
}

/// <summary>バリアント（<c>all</c> / <c>errors</c>）1 個分の結果。</summary>
public sealed class VariantOutcome
{
    public required string Name { get; init; }

    /// <summary>このバリアントの出力ルート（<c>batchNN</c> の親）。</summary>
    public string RootPath { get; set; } = "";

    public string? IndexPath { get; set; }

    /// <summary>全データファイル（スキャン順 → パート順）。</summary>
    public List<PartStats> Parts { get; } = [];

    public List<BatchPlan> Batches { get; } = [];

    /// <summary>このバリアントだけで 0 件だった入力（FILTERED_OUT）。</summary>
    public List<SkipRecord> SkippedInputs { get; } = [];

    public long Events => Parts.Where(p => p.IsEventLog).Sum(p => p.Records);
    public long Critical => Parts.Where(p => p.IsEventLog).Sum(p => p.Critical);
    public long Error => Parts.Where(p => p.IsEventLog).Sum(p => p.Error);
    public long Warning => Parts.Where(p => p.IsEventLog).Sum(p => p.Warning);
    public long Other => Parts.Where(p => p.IsEventLog).Sum(p => p.Other);
    public long Words => Parts.Sum(p => p.Words);
}

/// <summary>イベント集計（EventID / Provider / 時間帯）。</summary>
public sealed class EventAggregate
{
    public Dictionary<int, long> ByEventId { get; } = [];
    public Dictionary<string, long> ByProvider { get; } = new(StringComparer.Ordinal);
    public Dictionary<DateTimeOffset, long> ByHour { get; } = [];

    public void Add(int eventId, string? provider, DateTimeOffset? time)
    {
        ByEventId[eventId] = ByEventId.TryGetValue(eventId, out var c) ? c + 1 : 1;

        var key = string.IsNullOrWhiteSpace(provider) ? "(不明)" : provider;
        ByProvider[key] = ByProvider.TryGetValue(key, out var p) ? p + 1 : 1;

        if (time is not { } t)
        {
            return;
        }

        // 実行環境のタイムゾーンに依存しないよう UTC の 1 時間区切りで数える
        var utc = t.ToUniversalTime();
        var hour = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
        ByHour[hour] = ByHour.TryGetValue(hour, out var h) ? h + 1 : 1;
    }

    public void Merge(EventAggregate other)
    {
        foreach (var (key, count) in other.ByEventId)
        {
            ByEventId[key] = ByEventId.TryGetValue(key, out var c) ? c + count : count;
        }

        foreach (var (key, count) in other.ByProvider)
        {
            ByProvider[key] = ByProvider.TryGetValue(key, out var c) ? c + count : count;
        }

        foreach (var (key, count) in other.ByHour)
        {
            ByHour[key] = ByHour.TryGetValue(key, out var c) ? c + count : count;
        }
    }
}
