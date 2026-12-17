using System.Text.Json.Serialization;

namespace Evtx2Txt.Core;

/// <summary>変換結果。JSON 契約（plan §5）と 1 対 1 に対応する。</summary>
public sealed class ConversionReport
{
    /// <summary>実データを 1 件も作らなかった場合は <c>null</c>。</summary>
    public string? OutputRoot { get; init; }

    public required string Target { get; init; }

    public required string Mode { get; init; }

    public required LimitReport Limits { get; init; }

    public required InputCountReport Inputs { get; init; }

    /// <summary><c>inputs.skipped</c> の内訳（空ファイル・0 件）。</summary>
    public required List<SkipReport> GlobalSkips { get; init; }

    /// <summary><c>inputs.failed</c> の内訳。</summary>
    public required List<SkipReport> FailedInputs { get; init; }

    public required List<VariantReport> Variants { get; init; }

    public int DamagedRecords { get; init; }

    public double ElapsedSeconds { get; init; }

    /// <summary>イベント抽出条件。未指定時は <c>null</c>（テキスト・.xlsx には適用されない）。</summary>
    public EventFilterReport? Filter { get; init; }

    /// <summary>0: 全件成功 / 1: 一部失敗 / 3: 全件失敗。</summary>
    [JsonIgnore]
    public int ExitCode { get; init; }
}

public sealed class EventFilterReport
{
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
    public required IReadOnlyList<int> EventIds { get; init; }
    public required IReadOnlyList<string> Providers { get; init; }
}

public sealed class LimitReport
{
    public long MaxWords { get; init; }
    public long MaxBytes { get; init; }
    public int MaxSources { get; init; }
    public long MaxBatchWords { get; init; }
}

public sealed class InputCountReport
{
    public int Total { get; init; }
    public int Succeeded { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
}

public sealed class SkipReport
{
    public required string Path { get; init; }
    public required string Reason { get; init; }
    public long? Bytes { get; init; }
    public long? SourceEvents { get; init; }
    public string? Message { get; init; }
}

public sealed class VariantReport
{
    public required string Name { get; init; }

    /// <summary>このバリアントの出力ルート。データが無ければ <c>null</c>。</summary>
    public string? Path { get; init; }

    public string? IndexPath { get; init; }

    public int GeneratedDataFiles { get; init; }

    /// <summary>このバリアントだけで 0 件だった入力。<c>inputs.skipped</c> には加算しない。</summary>
    public required List<SkipReport> SkippedInputs { get; init; }

    public required EventCountReport Events { get; init; }

    public required List<BatchReport> Batches { get; init; }
}

public sealed class EventCountReport
{
    public long Total { get; init; }
    public long Critical { get; init; }
    public long Error { get; init; }
    public long Warning { get; init; }
    public long Other { get; init; }
}

public sealed class BatchReport
{
    public required string Dir { get; init; }
    public required string Path { get; init; }
    public string? IndexPath { get; init; }
    public int DataFiles { get; init; }
    public long Words { get; init; }
    public required string ClosedBy { get; init; }
}
