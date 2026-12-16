using System.Globalization;
using System.Text;

namespace Evtx2Txt.Core;

/// <summary>表示用の書式。カルチャ非依存で、同じ入力なら同じ文字列になる。</summary>
public static class Format
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Bytes(long bytes)
    {
        if (bytes >= 1024L * 1024)
        {
            return string.Create(Invariant, $"{bytes / 1024d / 1024d:N2} MB");
        }

        if (bytes >= 1024)
        {
            return string.Create(Invariant, $"{bytes / 1024d:N1} KB");
        }

        return string.Create(Invariant, $"{bytes:N0} B");
    }

    public static string Count(long value) => value.ToString("N0", Invariant);

    public static string Time(DateTimeOffset? value) =>
        value is { } t ? t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", Invariant) : "";

    public static string Period(DateTimeOffset? first, DateTimeOffset? last) =>
        first is null || last is null
            ? "日時情報なし"
            : $"{Time(first)} ~ {Time(last)} UTC";

    public static string LevelCounts(long critical, long error, long warning, long other) =>
        $"重大: {Count(critical)} / エラー: {Count(error)} / 警告: {Count(warning)} / 情報ほか: {Count(other)}";

    public static string Mode(FilterMode mode) => mode switch
    {
        FilterMode.All => "all",
        FilterMode.Errors => "errors",
        _ => "both"
    };

    /// <summary>制御文字を空白に置き換える（端末エスケープ注入・改行偽装の防止）。</summary>
    public static string ConsoleSafe(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsControl(chars[i]))
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }

    /// <summary>UTF-8 BOM 付きで書き出す。改行は常に CRLF（OS に依存させない）。</summary>
    public static void WriteTextFile(string path, string content)
    {
        var normalized = content.Replace("\r\n", "\n").Replace("\n", "\r\n");
        File.WriteAllText(path, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
