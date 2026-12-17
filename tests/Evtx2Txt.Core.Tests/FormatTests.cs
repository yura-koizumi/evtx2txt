using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class FormatTests
{
    [Fact]
    public void ConsoleSafe_replaces_control_characters()
    {
        Format.ConsoleSafe("\u001b[31mred\u001b[0m\r\nnext\tx").ShouldBe(" [31mred [0m  next x");
        Format.ConsoleSafe(null).ShouldBe("");
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1,023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1048576, "1.00 MB")]
    public void Bytes_formats_with_invariant_units(long bytes, string expected)
    {
        Format.Bytes(bytes).ShouldBe(expected);
    }

    [Fact]
    public void Time_and_period_use_utc()
    {
        var utc = DateTimeOffset.Parse("2026-12-15T09:05:06Z");
        var shifted = utc.ToOffset(TimeSpan.FromHours(9));

        Format.Time(shifted).ShouldBe("2026-12-15 09:05:06");
        Format.Time(null).ShouldBe("");
        Format.Period(null, utc).ShouldBe("日時情報なし");
        Format.Period(utc, shifted).ShouldBe("2026-12-15 09:05:06 ~ 2026-12-15 09:05:06 UTC");
    }

    [Fact]
    public void WriteTextFile_writes_utf8_bom_and_crlf_regardless_of_input_newlines()
    {
        var path = Path.Combine(Path.GetTempPath(), $"evtx2txt-format-{Guid.NewGuid():N}.txt");
        try
        {
            Format.WriteTextFile(path, "一行目\n二行目\r\n三行目");

            var bytes = File.ReadAllBytes(path);
            bytes[0..3].ShouldBe([(byte)0xEF, (byte)0xBB, (byte)0xBF]);
            Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3)
                .ShouldBe("一行目\r\n二行目\r\n三行目");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
