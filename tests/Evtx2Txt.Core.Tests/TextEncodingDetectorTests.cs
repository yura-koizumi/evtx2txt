using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class TextEncodingDetectorTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-tests",
        Guid.NewGuid().ToString("N"));

    public TextEncodingDetectorTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Utf8_with_bom_is_detected()
    {
        var path = Write("utf8_bom.xml", "<root>日本語</root>", new UTF8Encoding(true));

        var detection = TextEncodingDetector.Detect(path, new FileInfo(path).Length);

        detection.Kind.ShouldBe(TextDetectionKind.Ok);
        detection.Encoding!.WebName.ShouldBe("utf-8");
        detection.Encoding.GetPreamble().Length.ShouldBe(3);
    }

    [Fact]
    public void Utf8_without_bom_is_detected()
    {
        var path = Write("utf8.xml", "<root>設定確認用日本語</root>", new UTF8Encoding(false));

        var detection = TextEncodingDetector.Detect(path, new FileInfo(path).Length);

        detection.Encoding!.WebName.ShouldBe("utf-8");
        detection.Encoding.GetPreamble().Length.ShouldBe(0);
    }

    [Fact]
    public void Utf16le_with_bom_is_detected()
    {
        var path = Write("sample.reg", "Windows Registry Editor Version 5.00\r\n\"値\"=\"日本語\"",
            new UnicodeEncoding(false, true));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Encoding!.WebName.ShouldBe("utf-16");
    }

    [Fact]
    public void Utf16be_with_bom_is_detected()
    {
        var path = Write("utf16_be.inf", "[Version]\r\nComment=日本語", new UnicodeEncoding(true, true));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Encoding!.WebName.ShouldBe("utf-16BE");
    }

    [Fact]
    public void Utf16le_without_bom_is_detected_from_null_period()
    {
        var path = Write("utf16.ini", "[General]\r\nServer=WIN-SRV01\r\nMode=Active\r\n",
            new UnicodeEncoding(false, false));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Encoding!.WebName.ShouldBe("utf-16");
    }

    [Fact]
    public void Cp932_is_detected_as_shift_jis()
    {
        var path = Write("legacy.cfg", "設定項目=業務システム監視\r\n担当者=運用チーム",
            Encoding.GetEncoding(932));

        var detection = TextEncodingDetector.Detect(path, new FileInfo(path).Length);

        detection.Kind.ShouldBe(TextDetectionKind.Ok);
        detection.Encoding!.CodePage.ShouldBe(932);
    }

    [Fact]
    public void Binary_control_characters_are_rejected()
    {
        var bytes = new byte[1024];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = 0x01;
        }

        var path = Path.Combine(_directory, "binary.bin");
        File.WriteAllBytes(path, bytes);

        TextEncodingDetector.Detect(path, bytes.Length).Kind.ShouldBe(TextDetectionKind.Binary);
    }

    [Fact]
    public void Tab_cr_lf_are_not_treated_as_binary()
    {
        var path = Write("tabs.ini", "a\tb\r\nc\fd\r\n", new UTF8Encoding(false));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Kind.ShouldBe(TextDetectionKind.Ok);
    }

    [Fact]
    public void Whitespace_only_file_is_blank()
    {
        var path = Write("blank.txt", "\r\n \t\r\n", new UTF8Encoding(true));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Kind.ShouldBe(TextDetectionKind.Blank);
    }

    [Fact]
    public void Utf8_chars_whose_low_byte_looks_like_control_are_not_binary()
    {
        // UTF-16LE の「、」(U+3001) は 01 30。ASCII を含む NUL 周期判定が先に効き、
        // 制御文字チェックでバイナリ扱いにならないこと
        var path = Write("jp.ini", "Server=WIN01\r\n、。あ漢", new UnicodeEncoding(false, false));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Encoding!.WebName.ShouldBe("utf-16");
    }

    [Fact]
    public void Bomless_utf16le_without_nulls_is_undecidable()
    {
        // BOM も NUL 周期もない UTF-16 日本語は段階判定では特定できない（計画どおり不明扱い）
        var path = Write("jp-only.ini", "、。あ漢", new UnicodeEncoding(false, false));

        TextEncodingDetector.Detect(path, new FileInfo(path).Length).Kind.ShouldBe(TextDetectionKind.Binary);
    }

    private string Write(string name, string content, Encoding encoding)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content, encoding);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
