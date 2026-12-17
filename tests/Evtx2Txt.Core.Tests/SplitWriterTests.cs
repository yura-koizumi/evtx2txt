using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class SplitWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void Closing_without_writing_creates_nothing()
    {
        var output = Path.Combine(_directory, "lazy");

        using (var writer = new SplitWriter(output, "sample_evtx", maxWords: 0, maxBytes: 1024))
        {
            writer.AnyOutput.ShouldBeFalse();
        }

        Directory.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public void Single_part_has_no_part_suffix_and_utf8_bom()
    {
        var output = Path.Combine(_directory, "single");
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "System_evtx", maxWords: 0, maxBytes: 10240))
        {
            writer.WriteEvent("<Event>1</Event>", 2, DateTimeOffset.Parse("2026-12-15T09:00:00Z"));
            writer.WriteEvent("<Event>2</Event>", 4, DateTimeOffset.Parse("2026-12-15T10:00:00Z"));
            parts = writer.Parts;
        }

        var part = parts.ShouldHaveSingleItem();
        part.FileName.ShouldBe("System_evtx.txt");
        File.Exists(Path.Combine(output, part.FileName)).ShouldBeTrue();
        File.Exists(Path.Combine(output, "System_evtx_part001.txt")).ShouldBeFalse();
        HasUtf8Bom(Path.Combine(output, part.FileName)).ShouldBeTrue();
        part.Records.ShouldBe(2);
        part.Error.ShouldBe(1);
        part.Other.ShouldBe(1);
        part.Words.ShouldBeGreaterThan(0);
        part.Bytes.ShouldBeGreaterThan(3);
    }

    [Fact]
    public void Splits_by_bytes_and_tracks_stats_per_part()
    {
        var output = Path.Combine(_directory, "split");
        const string chunk = "<Event><System><Level>1</Level></System><Data>AAAAAAAAAABBBBBBBBBBCCCCCCCCCC</Data></Event>";
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "BigLog_evtx", maxWords: 0, maxBytes: 200))
        {
            writer.WriteEvent(chunk, 1, DateTimeOffset.Parse("2026-12-15T08:00:00Z"));
            writer.WriteEvent(chunk, 2, DateTimeOffset.Parse("2026-12-15T09:30:00Z"));
            writer.WriteEvent(chunk, 3, DateTimeOffset.Parse("2026-12-15T11:00:00Z"));
            writer.WriteEvent(chunk, 4, DateTimeOffset.Parse("2026-12-15T12:15:00Z"));
            writer.WriteEvent(chunk, 2, DateTimeOffset.Parse("2026-12-15T15:45:00Z"));
            parts = writer.Parts;
        }

        parts.Count.ShouldBeGreaterThanOrEqualTo(2);
        parts[0].FileName.ShouldBe("BigLog_evtx_part001.txt");
        parts[0].Records.ShouldBe(2);
        parts[0].Critical.ShouldBe(1);
        parts[0].Error.ShouldBe(1);
        parts[0].First.ShouldBe(DateTimeOffset.Parse("2026-12-15T08:00:00Z"));
        parts[0].Last.ShouldBe(DateTimeOffset.Parse("2026-12-15T09:30:00Z"));
        parts[1].FileName.ShouldBe("BigLog_evtx_part002.txt");
        parts.Sum(p => p.Records).ShouldBe(5);
    }

    [Fact]
    public void Splits_by_estimated_words()
    {
        var output = Path.Combine(_directory, "words");
        var body = "<Event>" + new string('x', 400) + "</Event>";
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "words_evtx", maxWords: 60, maxBytes: 0))
        {
            // 1 イベント単体で上限を超えるため、イベントを壊さず 1 ファイル 1 件で分かれる
            writer.WriteEvent(body, 4, null);
            writer.WriteEvent(body, 4, null);
            parts = writer.Parts;
        }

        parts.Count.ShouldBe(2);
        parts.ShouldAllBe(p => p.Records == 1);
    }

    [Fact]
    public void Rotates_by_words_while_staying_under_the_limit()
    {
        var output = Path.Combine(_directory, "word-split");
        var body = "<Event>" + new string('x', 100) + "</Event>";
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "small_evtx", maxWords: 60, maxBytes: 0))
        {
            for (var i = 0; i < 3; i++)
            {
                writer.WriteEvent(body, 4, null);
            }

            parts = writer.Parts;
        }

        parts.Count.ShouldBe(2);
        parts.ShouldAllBe(p => p.Words <= 60);
        parts.Sum(p => p.Records).ShouldBe(3);
    }

    [Fact]
    public void Oversized_event_goes_to_its_own_file_without_splitting()
    {
        var output = Path.Combine(_directory, "oversized");
        var big = "<Event>" + new string('z', 500) + "</Event>";
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "big_evtx", maxWords: 0, maxBytes: 100))
        {
            writer.WriteEvent("<Event>small</Event>", 4, null);
            writer.WriteEvent(big, 2, null);
            parts = writer.Parts;
        }

        parts.Count.ShouldBe(2);
        parts[1].Records.ShouldBe(1);
        parts[1].Bytes.ShouldBeGreaterThan(100);
    }

    [Fact]
    public void Whitespace_only_text_lines_are_not_written()
    {
        var output = Path.Combine(_directory, "blank");

        using (var writer = new SplitWriter(output, "blank_txt", maxWords: 0, maxBytes: 10240))
        {
            writer.WriteTextLine("   ");
            writer.WriteTextLine("");
            writer.WriteTextLine("\t");
            writer.AnyOutput.ShouldBeFalse();
        }

        Directory.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public void Oversized_text_line_is_split_at_character_boundaries()
    {
        var output = Path.Combine(_directory, "forced");
        var line = string.Concat(Enumerable.Repeat("日本語テスト", 200));
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "minified_xml", maxWords: 30, maxBytes: 0))
        {
            writer.WriteTextLine(line);
            parts = writer.Parts;
        }

        parts.Count.ShouldBeGreaterThan(1);
        var rebuilt = string.Concat(parts.Select(p =>
            File.ReadAllText(Path.Combine(output, p.FileName), Encoding.UTF8).TrimEnd('\r', '\n')));
        rebuilt.ShouldBe(line);
        parts.ShouldAllBe(p => p.Words <= 30);
    }

    [Fact]
    public void Oversized_line_never_splits_a_surrogate_pair()
    {
        var output = Path.Combine(_directory, "surrogate");
        var line = string.Concat(Enumerable.Repeat("a😀", 200));
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "emoji_txt", maxWords: 8, maxBytes: 16))
        {
            writer.WriteTextLine(line);
            parts = writer.Parts;
        }

        var strict = new UTF8Encoding(false, true);
        foreach (var part in parts)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, part.FileName));
            Should.NotThrow(() => strict.GetString(bytes));
        }

        var rebuilt = string.Concat(parts.Select(p =>
            File.ReadAllText(Path.Combine(output, p.FileName), Encoding.UTF8).TrimEnd('\r', '\n')));
        rebuilt.ShouldBe(line);
    }

    [Fact]
    public void Oversized_line_with_one_byte_limit_keeps_surrogate_pairs_intact()
    {
        var output = Path.Combine(_directory, "surrogate-tiny");
        var line = "😀😀日本語";
        IReadOnlyList<PartStats> parts;

        using (var writer = new SplitWriter(output, "emoji_txt", maxWords: 0, maxBytes: 1))
        {
            writer.WriteTextLine(line);
            parts = writer.Parts;
        }

        parts.Count.ShouldBeGreaterThan(1);
        var strict = new UTF8Encoding(false, true);
        foreach (var part in parts)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, part.FileName));
            Should.NotThrow(() => strict.GetString(bytes));
        }

        var rebuilt = string.Concat(parts.Select(p =>
            File.ReadAllText(Path.Combine(output, p.FileName), Encoding.UTF8).TrimEnd('\r', '\n')));
        rebuilt.ShouldBe(line);
        parts.ShouldAllBe(p => p.Bytes > 3);
    }

    private static bool HasUtf8Bom(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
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
