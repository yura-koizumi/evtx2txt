using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Evtx2Txt.Core;

/// <summary>
/// <c>.xlsx</c>（Office Open XML スプレッドシート）からシートごとのテキストを抽出する。
///
/// 外部ライブラリを使わず ZIP と XML を直接読む。セルの値（共有文字列・インライン文字列・
/// 数値・真偽値・エラー・数式のキャッシュ値・日付書式のシリアル値）を TSV 風の行として
/// 出力する。書式・グラフ・画像・結合セルの見た目などは再現しない。
/// </summary>
public static class XlsxTextExtractor
{
    private static readonly HashSet<int> BuiltInDateFormats =
    [
        14, 15, 16, 17, 18, 19, 20, 21, 22,
        27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
        45, 46, 47,
        50, 51, 52, 53, 54, 55, 56, 57, 58
    ];

    public static IEnumerable<string> ReadLines(string path) =>
        ReadLines(path, XlsxExtractionLimits.Default);

    internal static IEnumerable<string> ReadLines(string path, XlsxExtractionLimits limits)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException($"xlsx のエントリ数が多すぎます: {archive.Entries.Count}");
        }

        // 宣言サイズは詐称できるため、実際に読み出したバイト数で上限を管理する
        var budget = new DecompressionBudget(limits.MaxTotalBytes);
        var sharedStrings = ReadSharedStrings(archive, limits, budget);
        var dateStyles = ReadDateStyles(archive, limits, budget);
        var date1904 = false;
        var sheets = ReadSheetList(archive, limits, budget, out date1904);

        if (sheets.Count == 0)
        {
            // workbook.xml / rels が壊れていても worksheet があれば拾う
            var fallback = archive.Entries
                .Where(e => e.FullName.Replace('\\', '/').StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) &&
                            e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.Ordinal)
                .Select((e, index) => ($"Sheet{index + 1}", e.FullName))
                .ToList();
            sheets = fallback;
        }

        if (sheets.Count == 0)
        {
            yield return "(シートなし)";
            yield break;
        }

        foreach (var (name, entryName) in sheets)
        {
            var entry = FindEntry(archive, entryName);
            yield return $"===== Sheet: {SanitizeInline(name)} =====";

            if (entry is null)
            {
                yield return "(シートを読み取れません)";
                continue;
            }

            var wroteRow = false;
            foreach (var line in ReadWorksheetRows(entry, sharedStrings, dateStyles, date1904, limits, budget))
            {
                wroteRow = true;
                yield return line;
            }

            if (!wroteRow)
            {
                yield return "(セルなし)";
            }
        }
    }

    private static List<(string Name, string EntryName)> ReadSheetList(
        ZipArchive archive,
        XlsxExtractionLimits limits,
        DecompressionBudget budget,
        out bool date1904)
    {
        date1904 = false;
        var result = new List<(string, string)>();
        var workbookEntry = FindEntry(archive, "xl/workbook.xml");
        if (workbookEntry is null)
        {
            return result;
        }

        var workbook = LoadXml(workbookEntry, limits, budget);
        var root = workbook.Root;
        if (root is null)
        {
            return result;
        }

        var workbookPr = root.Elements().FirstOrDefault(e => e.Name.LocalName == "workbookPr");
        var date1904Value = (string?)workbookPr?.Attribute("date1904");
        date1904 = date1904Value is "1" or "true" or "TRUE";

        var relationships = ReadRelationships(archive, limits, budget);
        var sheets = root.Elements().FirstOrDefault(e => e.Name.LocalName == "sheets");
        if (sheets is null)
        {
            return result;
        }

        foreach (var sheet in sheets.Elements().Where(e => e.Name.LocalName == "sheet"))
        {
            var name = (string?)sheet.Attribute("name") ?? "";
            var relationshipId = sheet.Attributes()
                .FirstOrDefault(a => a.Name.LocalName == "id")?.Value;

            if (string.IsNullOrEmpty(name))
            {
                name = $"Sheet{result.Count + 1}";
            }

            if (relationshipId is null || !relationships.TryGetValue(relationshipId, out var target))
            {
                target = $"worksheets/sheet{result.Count + 1}.xml";
            }

            result.Add((name, ResolveWorkbookTarget(target)));
        }

        return result;
    }

    private static Dictionary<string, string> ReadRelationships(
        ZipArchive archive,
        XlsxExtractionLimits limits,
        DecompressionBudget budget)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var entry = FindEntry(archive, "xl/_rels/workbook.xml.rels");
        if (entry is null)
        {
            return map;
        }

        var document = LoadXml(entry, limits, budget);
        if (document.Root is null)
        {
            return map;
        }

        foreach (var relationship in document.Root.Elements().Where(e => e.Name.LocalName == "Relationship"))
        {
            var id = (string?)relationship.Attribute("Id");
            var target = (string?)relationship.Attribute("Target");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
            {
                map[id] = target;
            }
        }

        return map;
    }

    private static string ResolveWorkbookTarget(string target)
    {
        var normalized = target.Replace('\\', '/').TrimStart('/');
        var combined = normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : "xl/" + normalized;

        // ".." を解決して ZIP 内の正規化されたエントリ名にする
        var stack = new List<string>();
        foreach (var segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack);
    }

    private static List<string> ReadSharedStrings(
        ZipArchive archive,
        XlsxExtractionLimits limits,
        DecompressionBudget budget)
    {
        var result = new List<string>();
        var entry = FindEntry(archive, "xl/sharedStrings.xml");
        if (entry is null)
        {
            return result;
        }

        using var stream = OpenEntry(entry, limits.MaxEntryBytes, budget);
        using var reader = CreateXmlReader(stream, limits.MaxXmlDepth);
        long totalChars = 0;
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si" &&
                XNode.ReadFrom(reader) is XElement si)
            {
                if (result.Count >= limits.MaxSharedStrings)
                {
                    throw new InvalidDataException($"共有文字列が多すぎます: {result.Count}");
                }

                var text = CollectText(si);
                totalChars += text.Length;
                if (totalChars > limits.MaxSharedStringChars)
                {
                    throw new InvalidDataException("共有文字列の合計文字数が上限を超えました");
                }

                result.Add(text);
            }
            else
            {
                reader.Read();
            }
        }

        return result;
    }

    private static List<bool> ReadDateStyles(
        ZipArchive archive,
        XlsxExtractionLimits limits,
        DecompressionBudget budget)
    {
        var result = new List<bool>();
        var entry = FindEntry(archive, "xl/styles.xml");
        if (entry is null)
        {
            return result;
        }

        var document = LoadXml(entry, limits, budget);
        var root = document.Root;
        if (root is null)
        {
            return result;
        }

        var customFormats = new Dictionary<int, string>();
        var numFmts = root.Elements().FirstOrDefault(e => e.Name.LocalName == "numFmts");
        if (numFmts is not null)
        {
            foreach (var numFmt in numFmts.Elements().Where(e => e.Name.LocalName == "numFmt"))
            {
                if (int.TryParse((string?)numFmt.Attribute("numFmtId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                {
                    customFormats[id] = (string?)numFmt.Attribute("formatCode") ?? "";
                }
            }
        }

        var cellXfs = root.Elements().FirstOrDefault(e => e.Name.LocalName == "cellXfs");
        if (cellXfs is null)
        {
            return result;
        }

        foreach (var xf in cellXfs.Elements().Where(e => e.Name.LocalName == "xf"))
        {
            if (!int.TryParse((string?)xf.Attribute("numFmtId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var numFmtId))
            {
                result.Add(false);
                continue;
            }

            if (BuiltInDateFormats.Contains(numFmtId))
            {
                result.Add(true);
            }
            else if (customFormats.TryGetValue(numFmtId, out var formatCode))
            {
                result.Add(IsDateFormat(formatCode));
            }
            else
            {
                result.Add(false);
            }
        }

        return result;
    }

    private static bool IsDateFormat(string formatCode)
    {
        var stripped = new StringBuilder(formatCode.Length);
        var inQuotes = false;
        for (var i = 0; i < formatCode.Length; i++)
        {
            var c = formatCode[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
            {
                continue;
            }

            if (c == '\\' || c == '_' || c == '*')
            {
                i++;
                continue;
            }

            if (c == '[')
            {
                var end = formatCode.IndexOf(']', i + 1);
                if (end < 0)
                {
                    break;
                }

                var inner = formatCode[(i + 1)..end];
                if (inner.Length > 0 && (inner[0] is 'h' or 'H' or 'm' or 'M' or 's' or 'S'))
                {
                    stripped.Append(inner);
                }

                i = end;
                continue;
            }

            stripped.Append(c);
        }

        foreach (var c in stripped.ToString())
        {
            if (c is 'y' or 'Y' or 'm' or 'M' or 'd' or 'D' or 'h' or 'H' or 's' or 'S')
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> ReadWorksheetRows(
        ZipArchiveEntry entry,
        List<string> sharedStrings,
        List<bool> dateStyles,
        bool date1904,
        XlsxExtractionLimits limits,
        DecompressionBudget budget)
    {
        using var stream = OpenEntry(entry, limits.MaxEntryBytes, budget);
        using var reader = CreateXmlReader(stream, limits.MaxXmlDepth);

        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "row" &&
                XNode.ReadFrom(reader) is XElement row)
            {
                var line = BuildRowLine(row, sharedStrings, dateStyles, date1904);
                if (line is not null)
                {
                    yield return line;
                }
            }
            else
            {
                reader.Read();
            }
        }
    }

    private static string? BuildRowLine(
        XElement row,
        List<string> sharedStrings,
        List<bool> dateStyles,
        bool date1904)
    {
        var cells = new SortedDictionary<int, string>();
        var nextColumn = 1;

        foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "c"))
        {
            var reference = (string?)cell.Attribute("r");
            var column = ParseColumnIndex(reference);
            if (column <= 0)
            {
                column = nextColumn;
            }

            if (column <= 0 || column > MaxColumns)
            {
                continue;
            }

            nextColumn = column + 1;
            var value = GetCellText(cell, sharedStrings, dateStyles, date1904);
            if (value.Length > 0 || cells.ContainsKey(column))
            {
                cells[column] = value;
            }
        }

        if (cells.Count == 0 || cells.Values.All(string.IsNullOrEmpty))
        {
            return null;
        }

        var last = cells.Keys.Max();
        var builder = new StringBuilder();
        for (var column = 1; column <= last; column++)
        {
            if (column > 1)
            {
                builder.Append('\t');
            }

            if (cells.TryGetValue(column, out var value))
            {
                builder.Append(value);
            }
        }

        return builder.ToString();
    }

    private static string GetCellText(
        XElement cell,
        List<string> sharedStrings,
        List<bool> dateStyles,
        bool date1904)
    {
        var type = (string?)cell.Attribute("t") ?? "";
        if (type == "inlineStr")
        {
            var inline = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "is");
            return inline is null ? "" : SanitizeInline(CollectText(inline));
        }

        var raw = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? "";
        switch (type)
        {
            case "s":
                if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
                    index >= 0 && index < sharedStrings.Count)
                {
                    return SanitizeInline(sharedStrings[index]);
                }

                return "";
            case "b":
                return raw.Trim() == "1" ? "TRUE" : "FALSE";
            case "str":
                return SanitizeInline(raw);
            case "e":
                return SanitizeInline(raw);
            default:
                if (raw.Length == 0)
                {
                    return "";
                }

                var styleIndex = 0;
                _ = int.TryParse((string?)cell.Attribute("s"), NumberStyles.Integer, CultureInfo.InvariantCulture, out styleIndex);
                if (styleIndex >= 0 && styleIndex < dateStyles.Count && dateStyles[styleIndex] &&
                    double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
                {
                    var formatted = FormatSerialDate(serial, date1904);
                    if (formatted is not null)
                    {
                        return formatted;
                    }
                }

                return SanitizeInline(raw);
        }
    }

    private static string? FormatSerialDate(double serial, bool date1904)
    {
        try
        {
            var value = date1904 ? serial + 1462 : serial;
            if (value >= 0 && value < 1)
            {
                return TimeSpan.FromDays(value).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
            }

            var date = DateTime.FromOADate(value);
            return date.TimeOfDay == TimeSpan.Zero
                ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Excel の最大列数 (XFD)。悪意ある参照で巨大なタブ列を作らないための上限。</summary>
    private const int MaxColumns = 16384;

    private static int ParseColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var column = 0;
        foreach (var c in reference)
        {
            int digit;
            if (c is >= 'A' and <= 'Z')
            {
                digit = c - 'A' + 1;
            }
            else if (c is >= 'a' and <= 'z')
            {
                digit = c - 'a' + 1;
            }
            else
            {
                break;
            }

            column = column * 26 + digit;
            if (column > MaxColumns)
            {
                return 0;
            }
        }

        return column;
    }

    private static string CollectText(XElement element)
    {
        var builder = new StringBuilder();
        foreach (var text in element.Descendants().Where(e => e.Name.LocalName == "t"))
        {
            if (text.Ancestors().Any(a => a.Name.LocalName is "rPh" or "phoneticPr"))
            {
                continue;
            }

            builder.Append(text.Value);
        }

        return builder.ToString();
    }

    private static string SanitizeInline(string value)
    {
        if (value.Length == 0)
        {
            return "";
        }

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(c is '\r' or '\n' or '\t' ? ' ' : char.IsControl(c) ? ' ' : c);
        }

        return builder.ToString();
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive archive, string name)
    {
        var normalized = name.Replace('\\', '/');
        return archive.Entries.FirstOrDefault(
            e => e.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// ZIP エントリを開き、展開後の実バイト数を上限で監視する。ZIP ヘッダの展開後サイズは
    /// 偽装できるため、宣言値だけでなく実際に読み出した量も制限する。
    /// </summary>
    private static Stream OpenEntry(ZipArchiveEntry entry, long entryLimit, DecompressionBudget budget)
    {
        if (entry.Length > entryLimit)
        {
            throw new InvalidDataException($"xlsx のエントリが大きすぎます: {entry.FullName}");
        }

        return new BoundedReadStream(entry.Open(), entryLimit, budget, entry.FullName);
    }

    private static XDocument LoadXml(ZipArchiveEntry entry, XlsxExtractionLimits limits, DecompressionBudget budget)
    {
        var limit = Math.Min(limits.MaxEntryBytes, limits.MaxMetadataBytes);
        using var stream = OpenEntry(entry, limit, budget);
        using var reader = CreateXmlReader(stream, limits.MaxXmlDepth);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static XmlReader CreateXmlReader(Stream stream, int maxDepth) =>
        new DepthLimitedXmlReader(
            XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CheckCharacters = false,
                IgnoreComments = true,
                MaxCharactersFromEntities = 1024 * 1024
            }),
            maxDepth);

    /// <summary>複数エントリ合計の展開後バイト数上限。</summary>
    private sealed class DecompressionBudget(long limit)
    {
        private long _used;

        public void Consume(long bytes, string entryName)
        {
            _used += bytes;
            if (_used > limit)
            {
                throw new InvalidDataException(
                    $"xlsx の展開サイズが上限を超えました（{limit:N0} バイト、{entryName}）");
            }
        }
    }

    /// <summary>エントリ 1 個の展開後バイト数を監視する読み取り専用ストリーム。</summary>
    private sealed class BoundedReadStream(
        Stream inner,
        long limit,
        DecompressionBudget budget,
        string entryName) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Account(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Account(inner.Read(buffer));

        public override int ReadByte()
        {
            var value = inner.ReadByte();
            if (value >= 0)
            {
                Account(1);
            }

            return value;
        }

        private int Account(int read)
        {
            if (read <= 0)
            {
                return read;
            }

            _read += read;
            if (_read > limit)
            {
                throw new InvalidDataException($"xlsx のエントリが大きすぎます: {entryName}");
            }

            budget.Consume(read, entryName);
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// XML の深さを監視するリーダ。XNode.ReadFrom は再帰的に DOM を組み立てるため、
    /// 深いネストでスタックがあふれるのを防ぐ。
    /// </summary>
    private sealed class DepthLimitedXmlReader(XmlReader inner, int maxDepth) : XmlReader
    {
        public override XmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Prefix => inner.Prefix;
        public override bool HasValue => inner.HasValue;
        public override string Value => inner.Value;
        public override int Depth => inner.Depth;
        public override string BaseURI => inner.BaseURI;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override int AttributeCount => inner.AttributeCount;
        public override bool EOF => inner.EOF;
        public override ReadState ReadState => inner.ReadState;
        public override XmlNameTable NameTable => inner.NameTable;

        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override bool MoveToElement() => inner.MoveToElement();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override void Close() => inner.Close();
        public override void ResolveEntity() => inner.ResolveEntity();

        public override bool Read()
        {
            var hasNode = inner.Read();
            if (hasNode && inner.Depth > maxDepth)
            {
                throw new InvalidDataException($"xlsx の XML ネストが深すぎます（上限 {maxDepth}）");
            }

            return hasNode;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>xlsx 抽出時の安全上限（テストから小さい値に差し替えられるよう internal）。</summary>
internal sealed record XlsxExtractionLimits(
    long MaxEntryBytes = 512L * 1024 * 1024,
    long MaxTotalBytes = 1024L * 1024 * 1024,
    long MaxMetadataBytes = 32L * 1024 * 1024,
    int MaxEntries = 10_000,
    int MaxSharedStrings = 2_000_000,
    long MaxSharedStringChars = 100_000_000,
    int MaxXmlDepth = 64)
{
    public static readonly XlsxExtractionLimits Default = new();
}
