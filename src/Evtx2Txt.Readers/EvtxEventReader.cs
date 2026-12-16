using System.Xml;
using Evtx2Txt.Core;
using evtx;

namespace Evtx2Txt.Readers;

/// <summary>Windows イベントログ (.evtx) の読み取り。MIT の <c>evtx</c> パーサを vendoring して使う。</summary>
public sealed class EvtxEventReader : IEventReader
{
    private readonly FileStream _stream;
    private readonly EventLog _log;
    private int _recordErrors;

    public EvtxEventReader(string path)
    {
        // 使用中ログも読めるよう共有モードで開く（書き込みはしない）
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            _log = new EventLog(_stream)
            {
                // チャンク解析と並行して XML を構築する
                PrepareXml = true
            };
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    /// <summary>読み飛ばした壊れたレコード数（チャンク単位 + レコード単位）。</summary>
    public int DamagedRecords => _log.ErrorRecords.Count + _recordErrors;

    public IEnumerable<EventItem> ReadEvents()
    {
        foreach (var record in _log.GetEventRecords())
        {
            string xml;
            try
            {
                xml = record.ConvertPayloadToXml();
            }
            catch (Exception ex) when (ex is EventLogParseException or XmlException)
            {
                // 1 レコードの破損でファイル全体を止めない
                _recordErrors++;
                continue;
            }

            yield return new EventItem(
                xml,
                LevelNumber(record.Level),
                TimeOrNull(record.TimeCreated),
                record.EventId,
                record.Provider,
                record.Channel);
        }
    }

    /// <summary>破損レコードでは TimeCreated が既定値になる。索引に 0001-01-01 を出さない。</summary>
    private static DateTimeOffset? TimeOrNull(DateTimeOffset value) =>
        value.Year < 1601 ? null : value;

    private static int? LevelNumber(string? levelName) => levelName switch
    {
        "Critical" => 1,
        "Error" => 2,
        "Warning" => 3,
        "Information" => 4,
        "Verbose" => 5,
        "LogAlways" => 0,
        _ => null
    };

    public void Dispose() => _stream.Dispose();
}
