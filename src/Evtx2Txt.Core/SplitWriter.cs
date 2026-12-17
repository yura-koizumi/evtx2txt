using System.Text;

namespace Evtx2Txt.Core;

/// <summary>
/// 語数・サイズ上限でローテーションする分割ライタ。
///
/// 不変条件: 出力 .txt は必ず 1 件以上の実データを含む。ファイルは最初の書き込みで
/// 初めて作り（遅延オープン）、1 件も書かなければ何も残さない。
/// パート名は常に <c>_partNNN</c> で書き出し、1 パートだけなら確定時に接尾辞を外す。
/// </summary>
public sealed class SplitWriter : IDisposable
{
    private const int BomSize = 3;
    private const string NewLine = "\r\n";

    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    private readonly string _directory;
    private readonly string _baseName;
    private readonly long _maxWords;
    private readonly long _maxBytes;
    private readonly List<Part> _parts = [];
    private Part? _current;
    private bool _closed;

    public SplitWriter(string directory, string baseName, long maxWords, long maxBytes)
    {
        _directory = directory;
        _baseName = baseName;
        _maxWords = maxWords;
        _maxBytes = maxBytes;
    }

    public IReadOnlyList<PartStats> Parts => _parts.Select(p => p.Stats).ToList();

    public bool AnyOutput => _parts.Count > 0;

    public long TotalRecords => _parts.Sum(p => p.Stats.Records);

    public long TotalWords => _parts.Sum(p => p.Stats.Words);

    /// <summary>イベント 1 件を書き出す。単一イベントが上限を超えても分割しない（構造を壊せない）。</summary>
    public void WriteEvent(
        string xml,
        int? level,
        DateTimeOffset? time,
        int eventId = 0,
        string? provider = null)
    {
        var bytes = Utf8Bom.GetByteCount(xml) + NewLine.Length;
        var (tokens, nonWs, cjk) = WordCounter.Count(xml);
        var words = WordCounter.Combine(tokens, nonWs, cjk);

        EnsureRoom(bytes, words);
        var part = Open();
        part.Writer.Write(xml);
        part.Writer.Write(NewLine);
        part.Bytes += bytes;
        part.Stats.Records++;
        part.Stats.Aggregate.Add(eventId, provider, time);
        part.Accumulator.Add(xml);

        if (level is 1)
        {
            part.Stats.Critical++;
        }
        else if (level is 2)
        {
            part.Stats.Error++;
        }
        else if (level is 3)
        {
            part.Stats.Warning++;
        }
        else
        {
            part.Stats.Other++;
        }

        if (time is { } t)
        {
            if (part.Stats.First is null || t < part.Stats.First)
            {
                part.Stats.First = t;
            }

            if (part.Stats.Last is null || t > part.Stats.Last)
            {
                part.Stats.Last = t;
            }
        }
    }

    /// <summary>
    /// テキスト 1 行を書き出す。行が単体で上限を超える場合は、行を壊さずに
    /// 文字境界で複数ファイルへ分割する（minified XML / 巨大 .reg 対策）。
    /// </summary>
    public void WriteTextLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            // 空白だけの行は書かない（実質空の出力を作らない）
            return;
        }

        var bytes = Utf8Bom.GetByteCount(line) + NewLine.Length;
        var (tokens, nonWs, cjk) = WordCounter.Count(line);
        var words = WordCounter.Combine(tokens, nonWs, cjk);

        var tooBigForWholePart =
            (_maxBytes > 0 && bytes > _maxBytes) ||
            (_maxWords > 0 && words > _maxWords);

        if (!tooBigForWholePart)
        {
            EnsureRoom(bytes, words);
            WriteLineInternal(line, bytes, words);
            return;
        }

        var offset = 0;
        while (offset < line.Length)
        {
            var (take, chunkBytes, chunkWords) = FitPrefix(line.AsSpan(offset));
            if (take <= 0)
            {
                // 1 文字でも上限を超える場合の最低 1 文字。サロゲートペアは途中で割らない
                take = offset + 1 < line.Length &&
                       char.IsHighSurrogate(line[offset]) &&
                       char.IsLowSurrogate(line[offset + 1])
                    ? 2
                    : 1;
                chunkBytes = Utf8Bom.GetByteCount(line.AsSpan(offset, take)) + NewLine.Length;
                chunkWords = 1;
            }

            EnsureRoom(chunkBytes, chunkWords);
            WriteLineInternal(line.Substring(offset, take), chunkBytes, chunkWords);
            offset += take;
        }
    }

    private void WriteLineInternal(string text, long bytes, long words)
    {
        var part = Open();
        part.Writer.Write(text);
        part.Writer.Write(NewLine);
        part.Bytes += bytes;
        part.Stats.Records++;
        part.Accumulator.Add(text);
    }

    private void EnsureRoom(long bytes, long words)
    {
        if (_current is null)
        {
            return;
        }

        if (_current.Stats.Records == 0)
        {
            return;
        }

        var overBytes = _maxBytes > 0 && _current.Bytes + bytes > _maxBytes;
        var overWords = _maxWords > 0 && _current.Accumulator.Estimate + words > _maxWords;
        if (overBytes || overWords)
        {
            Rotate();
        }
    }

    private void Rotate()
    {
        _current?.Writer.Flush();
        _current?.Writer.Dispose();
        _current = null;
    }

    private Part Open()
    {
        if (_current is not null)
        {
            return _current;
        }

        Directory.CreateDirectory(_directory);
        var number = _parts.Count + 1;
        var fileName = $"{_baseName}_part{number:D3}.txt";
        var path = Path.Combine(_directory, fileName);
        var writer = new StreamWriter(path, append: false, Utf8Bom)
        {
            NewLine = NewLine
        };

        var stats = new PartStats
        {
            FileName = fileName,
            Bytes = BomSize
        };

        var part = new Part(path, writer, stats);
        _parts.Add(part);
        _current = part;
        return part;
    }

    /// <summary>(文字数, バイト数, 語数) — 上限に収まる最大の先頭部分。</summary>
    private (int Take, long Bytes, long Words) FitPrefix(ReadOnlySpan<char> text)
    {
        long bytes = 0;
        long tokens = 0;
        long nonWs = 0;
        long cjk = 0;
        var inToken = false;
        var take = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var step = 1;

            // サロゲートペアの途中で切らない（UTF-8 の不正シーケンスを作らない）
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                step = 2;
            }

            var piece = text.Slice(i, step);
            var pieceBytes = Utf8Bom.GetByteCount(piece);

            var addsToken = !char.IsWhiteSpace(c) && !inToken;
            var pieceNonWs = 0;
            var pieceCjk = 0;
            foreach (var ch in piece)
            {
                if (!char.IsWhiteSpace(ch))
                {
                    pieceNonWs++;
                    if (WordCounter.IsCjk(ch))
                    {
                        pieceCjk++;
                    }
                }
            }

            var nextBytes = bytes + pieceBytes;
            var nextNonWs = nonWs + pieceNonWs;
            var nextCjk = cjk + pieceCjk;
            var nextTokens = tokens + (addsToken ? 1 : 0);
            var nextWords = WordCounter.Combine(nextTokens, nextNonWs, nextCjk);

            if (take > 0 &&
                ((_maxBytes > 0 && nextBytes + NewLine.Length > _maxBytes) ||
                 (_maxWords > 0 && nextWords > _maxWords)))
            {
                break;
            }

            bytes = nextBytes;
            tokens = nextTokens;
            nonWs = nextNonWs;
            cjk = nextCjk;
            inToken = !char.IsWhiteSpace(c);
            take += step;
            i += step - 1;
        }

        return (take, bytes + NewLine.Length, WordCounter.Combine(tokens, nonWs, cjk));
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Rotate();

        // 1 件も書かなかったパートは残さない（安全網）と、統計を確定する
        foreach (var part in _parts)
        {
            part.Stats.Bytes = part.Bytes;
            part.Stats.Words = part.Accumulator.Estimate;
        }

        _parts.RemoveAll(p => p.Stats.Records == 0);

        // 1 パートだけなら _part001 を外して PS 版と同じ名前空間にする
        if (_parts.Count == 1)
        {
            var only = _parts[0];
            var finalName = _baseName + ".txt";
            var finalPath = Path.Combine(_directory, finalName);
            File.Move(only.Path, finalPath, overwrite: true);
            only.Stats.FileName = finalName;
            only.Stats.RelativePath = finalName;
        }
        else
        {
            foreach (var part in _parts)
            {
                part.Stats.RelativePath = part.Stats.FileName;
            }
        }
    }

    private sealed class Part(string path, StreamWriter writer, PartStats stats)
    {
        public string Path { get; } = path;
        public StreamWriter Writer { get; } = writer;
        public PartStats Stats { get; } = stats;
        public WordCounter.Accumulator Accumulator;
        public long Bytes { get; set; } = stats.Bytes;
    }
}
