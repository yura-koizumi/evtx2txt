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
    /// <summary>1 エントリの展開後サイズ上限（ZIP 爆弾対策）。</summary>
    private const long MaxEntryBytes = 512L * 1024 * 1024;

    private static readonly HashSet<int> BuiltInDateFormats =
    [
        14, 15, 16, 17, 18, 19, 20, 21, 22,
        27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
        45, 46, 47,
        50, 51, 52, 53, 54, 55, 56, 57, 58
    ];

    public static IEnumerable<string> ReadLines(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

        var sharedStrings = ReadSharedStrings(archive);
        var dateStyles = ReadDateStyles(archive);
        var date1904 = false;
        var sheets = ReadSheetList(archive, out date1904);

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
            foreach (var line in ReadWorksheetRows(entry, sharedStrings, dateStyles, date1904))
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

    private static List<(string Name, string EntryName)> ReadSheetList(ZipArchive archive, out bool date1904)
    {
        date1904 = false;
        var result = new List<(string, string)>();
        var workbookEntry = FindEntry(archive, "xl/workbook.xml");
        if (workbookEntry is null)
        {
            return result;
        }

        var workbook = LoadXml(workbookEntry);
        var root = workbook.Root;
        if (root is null)
        {
            return result;
        }

        var workbookPr = root.Elements().FirstOrDefault(e => e.Name.LocalName == "workbookPr");
        var date1904Value = (string?)workbookPr?.Attribute("date1904");
        date1904 = date1904Value is "1" or "true" or "TRUE";

        var relationships = ReadRelationships(archive);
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

    private static Dictionary<string, string> ReadRelationships(ZipArchive archive)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var entry = FindEntry(archive, "xl/_rels/workbook.xml.rels");
        if (entry is null)
        {
            return map;
        }

        var document = LoadXml(entry);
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

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var result = new List<string>();
        var entry = FindEntry(archive, "xl/sharedStrings.xml");
        if (entry is null)
        {
            return result;
        }

        using var stream = OpenEntry(entry);
        using var reader = CreateXmlReader(stream);
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si" &&
                XNode.ReadFrom(reader) is XElement si)
            {
                result.Add(CollectText(si));
            }
            else
            {
                reader.Read();
            }
        }

        return result;
    }

    private static List<bool> ReadDateStyles(ZipArchive archive)
    {
        var result = new List<bool>();
        var entry = FindEntry(archive, "xl/styles.xml");
        if (entry is null)
        {
            return result;
        }

        var document = LoadXml(entry);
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
        bool date1904)
    {
        using var stream = OpenEntry(entry);
        using var reader = CreateXmlReader(stream);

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

    private static int ParseColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var column = 0;
        foreach (var c in reference)
        {
            if (c is >= 'A' and <= 'Z')
            {
                column = checked(column * 26 + (c - 'A' + 1));
            }
            else if (c is >= 'a' and <= 'z')
            {
                column = checked(column * 26 + (c - 'a' + 1));
            }
            else
            {
                break;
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

    private static Stream OpenEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxEntryBytes)
        {
            throw new InvalidDataException($"xlsx のエントリが大きすぎます: {entry.FullName}");
        }

        return entry.Open();
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = OpenEntry(entry);
        using var reader = CreateXmlReader(stream);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static XmlReader CreateXmlReader(Stream stream) =>
        XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CheckCharacters = false,
            IgnoreComments = true
        });
}
