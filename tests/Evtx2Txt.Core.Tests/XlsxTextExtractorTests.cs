using System.Globalization;
using System.IO.Compression;
using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class XlsxTextExtractorTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-xlsx-tests",
        Guid.NewGuid().ToString("N"));

    public XlsxTextExtractorTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Extracts_sheets_shared_strings_numbers_booleans_errors_and_dates()
    {
        var path = Path.Combine(_directory, "sample.xlsx");
        CreateWorkbook(path);

        var lines = XlsxTextExtractor.ReadLines(path).ToList();

        lines.ShouldBe(
        [
            "===== Sheet: Data =====",
            "Name\t値",
            "Alice\t42\t\tメモ",
            "2024-01-01\tTRUE\t#N/A",
            "3",
            "===== Sheet: Empty =====",
            "(セルなし)"
        ]);
    }

    [Fact]
    public void Cell_text_with_newlines_and_tabs_is_normalized_to_one_line()
    {
        var path = Path.Combine(_directory, "multiline.xlsx");
        CreateWorkbook(path);

        var lines = XlsxTextExtractor.ReadLines(path).ToList();

        lines.ShouldAllBe(line => !line.Contains('\r') && !line.Contains('\n'));
    }

    [Fact]
    public void Corrupt_xlsx_throws_invalid_data_exception()
    {
        var path = Path.Combine(_directory, "broken.xlsx");
        File.WriteAllText(path, "this is not a zip file", new UTF8Encoding(false));

        Should.Throw<InvalidDataException>(() => XlsxTextExtractor.ReadLines(path).ToList());
    }

    [Fact]
    public void Column_reference_beyond_excel_limits_falls_back_without_giant_padding()
    {
        var path = Path.Combine(_directory, "far.xlsx");
        CreateMinimalWorkbook(path,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="inlineStr"><is><t>ok</t></is></c>
                  <c r="ZZZZZZ" t="inlineStr"><is><t>far</t></is></c>
                </row>
              </sheetData>
            </worksheet>
            """);

        var lines = XlsxTextExtractor.ReadLines(path).ToList();

        lines.ShouldContain("ok\tfar");
        lines.ShouldAllBe(line => line.Length < 100);
    }

    [Fact]
    public void Deeply_nested_xml_is_rejected()
    {
        var path = Path.Combine(_directory, "deep.xlsx");
        var nested = string.Concat(Enumerable.Repeat("<a>", 100)) +
                     string.Concat(Enumerable.Repeat("</a>", 100));
        CreateMinimalWorkbook(path,
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1"><v>1</v><x>{nested}</x></c></row>
              </sheetData>
            </worksheet>
            """);

        Should.Throw<InvalidDataException>(() => XlsxTextExtractor.ReadLines(path).ToList());
    }

    [Fact]
    public void Extraction_limits_cap_entries_metadata_shared_strings_and_total_bytes()
    {
        var path = Path.Combine(_directory, "limits.xlsx");
        CreateWorkbook(path);

        Should.Throw<InvalidDataException>(() =>
            XlsxTextExtractor.ReadLines(path, new XlsxExtractionLimits(MaxEntries: 2)).ToList());
        Should.Throw<InvalidDataException>(() =>
            XlsxTextExtractor.ReadLines(path, new XlsxExtractionLimits(MaxTotalBytes: 10)).ToList());
        Should.Throw<InvalidDataException>(() =>
            XlsxTextExtractor.ReadLines(path, new XlsxExtractionLimits(MaxMetadataBytes: 10)).ToList());
        Should.Throw<InvalidDataException>(() =>
            XlsxTextExtractor.ReadLines(path, new XlsxExtractionLimits(MaxSharedStrings: 1)).ToList());
        Should.Throw<InvalidDataException>(() =>
            XlsxTextExtractor.ReadLines(path, new XlsxExtractionLimits(MaxSharedStringChars: 1)).ToList());
    }

    [Fact]
    public void Runner_converts_xlsx_to_utf8_bom_text_and_reports_corrupt_as_read_error()
    {
        var input = Path.Combine(_directory, "in");
        var output = Path.Combine(_directory, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        CreateWorkbook(Path.Combine(input, "sample.xlsx"));
        File.WriteAllText(Path.Combine(input, "broken.xlsx"), "not a zip", new UTF8Encoding(false));

        var report = new ConversionRunner(new FakeReaderFactory()).Run([input], new ConversionOptions
        {
            Target = TargetProfile.Notebook,
            OutputBaseDirectory = output,
            Mode = FilterMode.All,
            Parallelism = 1
        });

        report.Inputs.Total.ShouldBe(2);
        report.Inputs.Succeeded.ShouldBe(1);
        report.Inputs.Failed.ShouldBe(1);
        report.FailedInputs.ShouldHaveSingleItem().Reason.ShouldBe("READ_ERROR");
        report.ExitCode.ShouldBe(1);

        report.Variants[0].GeneratedDataFiles.ShouldBe(1);
        report.Variants[0].Events.Total.ShouldBe(0);
        var outputPath = Path.Combine(report.OutputRoot!, "batch01", "sample_xlsx.txt");
        File.Exists(outputPath).ShouldBeTrue();
        var bytes = File.ReadAllBytes(outputPath);
        bytes[0].ShouldBe((byte)0xEF);
        File.ReadAllText(outputPath, Encoding.UTF8).ShouldContain("2024-01-01\tTRUE\t#N/A");

        var index = File.ReadAllText(
            Path.Combine(report.OutputRoot!, "batch01", "00_INDEX.txt"),
            Encoding.UTF8);
        index.ShouldContain("種別: XLSX(xlsx)");
    }

    private static void CreateWorkbook(string path)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        Add(archive, "xl/workbook.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Data" sheetId="1" r:id="rId1"/>
                <sheet name="Empty" sheetId="2" r:id="rId2"/>
              </sheets>
            </workbook>
            """);

        Add(archive, "xl/_rels/workbook.xml.rels",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="/xl/worksheets/sheet2.xml"/>
            </Relationships>
            """);

        Add(archive, "xl/sharedStrings.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="3" uniqueCount="3">
              <si><t>Name</t></si>
              <si><t>値</t></si>
              <si><r><t>Ali</t></r><r><t>ce</t></r></si>
            </sst>
            """);

        Add(archive, "xl/styles.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <numFmts count="1"><numFmt numFmtId="164" formatCode="yyyy-mm-dd"/></numFmts>
              <cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="164"/></cellXfs>
            </styleSheet>
            """);

        var serial = new DateTime(2024, 1, 1).ToOADate().ToString("R", CultureInfo.InvariantCulture);
        Add(archive, "xl/worksheets/sheet1.xml",
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
                <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2"><v>42</v></c><c r="D2" t="inlineStr"><is><t>メモ</t></is></c></row>
                <row r="3"><c r="A3" s="1"><v>{serial}</v></c><c r="B3" t="b"><v>1</v></c><c r="C3" t="e"><v>#N/A</v></c></row>
                <row r="4"/>
                <row r="5"><c r="A5"><f>1+2</f><v>3</v></c></row>
              </sheetData>
            </worksheet>
            """);

        Add(archive, "xl/worksheets/sheet2.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData/></worksheet>
            """);
    }

    private static void CreateMinimalWorkbook(string path, string sheetXml)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        Add(archive, "xl/workbook.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Sheet1" sheetId="1" r:id="rId1"/>
              </sheets>
            </workbook>
            """);
        Add(archive, "xl/_rels/workbook.xml.rels",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        Add(archive, "xl/worksheets/sheet1.xml", sheetXml);
    }

    private static void Add(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
