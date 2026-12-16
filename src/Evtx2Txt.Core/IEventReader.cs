namespace Evtx2Txt.Core;

/// <summary>書き出すイベント 1 件。</summary>
public sealed record EventItem(
    string Xml,
    int? Level,
    DateTimeOffset? Time,
    int EventId,
    string? Provider,
    string? Channel);

/// <summary>イベントログ (.evtx / .etl) の読み取り。</summary>
public interface IEventReader : IDisposable
{
    /// <summary>遅延評価でイベントを列挙する。全件をメモリに載せない。</summary>
    IEnumerable<EventItem> ReadEvents();

    /// <summary>読み飛ばした壊れたレコード数（列挙完了後に確定する）。</summary>
    int DamagedRecords { get; }
}

/// <summary>
/// 入力ファイルから <see cref="IEventReader" /> を作る。Core が Readers に依存しないための境界。
/// </summary>
public interface IEventReaderFactory
{
    IEventReader Create(InputFile file);
}
