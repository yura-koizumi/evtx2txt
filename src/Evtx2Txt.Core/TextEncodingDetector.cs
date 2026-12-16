using System.Text;

namespace Evtx2Txt.Core;

public enum TextDetectionKind
{
    /// <summary>テキストとして読める。</summary>
    Ok,

    /// <summary>バイトはあるが BOM・NUL・空白・改行のみ。</summary>
    Blank,

    /// <summary>バイナリ、または文字コードを判定できない。</summary>
    Binary
}

public sealed record TextDetection(TextDetectionKind Kind, Encoding? Encoding, string EncodingName)
{
    public static TextDetection Blank(string name) => new(TextDetectionKind.Blank, null, name);
    public static TextDetection Binary() => new(TextDetectionKind.Binary, null, "unknown");
}

/// <summary>
/// テキスト系ファイルの文字コード判定。
///
/// 段階方式: BOM → NUL 周期 (UTF-16) → C0 制御文字 → 厳格 UTF-8 → 厳格 CP932 → 不明。
/// CP932 デコーダは置換フォールバックだと任意のバイト列を受け付けてしまうため、
/// 判定には例外フォールバックを使う。
/// </summary>
public static class TextEncodingDetector
{
    private const int SampleSize = 64 * 1024;

    static TextEncodingDetector()
    {
        // .NET は既定で CP932 を扱えない。フィールド初期化子より先に登録する必要があるため、
        // StrictCp932 は初期化子ではなくここで組み立てる。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        StrictCp932 = Encoding.GetEncoding(
            932,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
    }

    public static Encoding StrictUtf8 { get; } = new UTF8Encoding(false, true);

    public static Encoding StrictCp932 { get; }

    public static TextDetection Detect(string path, long length)
    {
        if (length == 0)
        {
            return TextDetection.Blank("empty");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, SampleSize);
        var sample = new byte[(int)Math.Min(SampleSize, length)];
        var read = ReadAtMost(stream, sample);

        var bom = DetectBom(sample, read);
        if (bom is { } found)
        {
            var blank = IsBlankBytes(sample, read, found.Length, stream);
            return blank
                ? TextDetection.Blank(found.Encoding.WebName)
                : new TextDetection(TextDetectionKind.Ok, found.Encoding, found.Encoding.WebName);
        }

        // BOM なし UTF-16: 片側のバイト位置だけに NUL が周期的に現れる
        if (read >= 4)
        {
            var evenNulls = 0;
            var oddNulls = 0;
            for (var i = 0; i < read; i++)
            {
                if (sample[i] != 0)
                {
                    continue;
                }

                if ((i & 1) == 0)
                {
                    evenNulls++;
                }
                else
                {
                    oddNulls++;
                }
            }

            var pairs = read / 2;
            if (evenNulls == 0 && oddNulls > pairs * 0.3)
            {
                var encoding = new UnicodeEncoding(false, false);
                return IsBlankFile(path, 0) ? TextDetection.Blank("utf-16le") : new TextDetection(TextDetectionKind.Ok, encoding, "utf-16le");
            }

            if (oddNulls == 0 && evenNulls > pairs * 0.3)
            {
                var encoding = new UnicodeEncoding(true, false);
                return IsBlankFile(path, 0) ? TextDetection.Blank("utf-16be") : new TextDetection(TextDetectionKind.Ok, encoding, "utf-16be");
            }
        }

        // 単バイト系のみ: TAB / LF / FF / CR を除く C0 制御文字が 1% を超えたらバイナリ
        if (read > 0)
        {
            var controls = 0;
            for (var i = 0; i < read; i++)
            {
                if (IsBinaryControl(sample[i]))
                {
                    controls++;
                }
            }

            if (controls > read * 0.01)
            {
                return TextDetection.Binary();
            }
        }

        if (IsBlankFile(path, 0))
        {
            return TextDetection.Blank("ascii");
        }

        if (IsValid(path, StrictUtf8))
        {
            return new TextDetection(TextDetectionKind.Ok, new UTF8Encoding(false, false), "utf-8");
        }

        if (IsValid(path, StrictCp932))
        {
            return new TextDetection(TextDetectionKind.Ok, StrictCp932, "shift_jis");
        }

        return TextDetection.Binary();
    }

    /// <summary>TAB (0x09) / LF (0x0A) / FF (0x0C) / CR (0x0D) は除外する。</summary>
    private static bool IsBinaryControl(byte b) => b switch
    {
        0x09 or 0x0A or 0x0C or 0x0D => false,
        >= 0x01 and <= 0x08 => true,
        0x0B => true,
        >= 0x0E and <= 0x1F => true,
        0x7F => true,
        _ => false
    };

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];
    private static readonly byte[] Utf32LeBom = [0xFF, 0xFE, 0x00, 0x00];
    private static readonly byte[] Utf32BeBom = [0x00, 0x00, 0xFE, 0xFF];

    private static (Encoding Encoding, int Length)? DetectBom(byte[] sample, int read)
    {
        if (read >= 4 && StartsWith(sample, Utf32LeBom))
        {
            return (new UTF32Encoding(false, true), 4);
        }

        if (read >= 4 && StartsWith(sample, Utf32BeBom))
        {
            return (new UTF32Encoding(true, true), 4);
        }

        if (read >= 3 && StartsWith(sample, Utf8Bom))
        {
            return (new UTF8Encoding(true), 3);
        }

        if (read >= 2 && StartsWith(sample, Utf16LeBom))
        {
            return (new UnicodeEncoding(false, true), 2);
        }

        if (read >= 2 && StartsWith(sample, Utf16BeBom))
        {
            return (new UnicodeEncoding(true, true), 2);
        }

        return null;
    }

    private static bool StartsWith(byte[] sample, byte[] bom)
    {
        for (var i = 0; i < bom.Length; i++)
        {
            if (sample[i] != bom[i])
            {
                return false;
            }
        }

        return true;
    }

    private static int ReadAtMost(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }

    private static bool IsBlankBytes(byte[] buffer, int count, int skip, Stream rest)
    {
        if (!AllBlank(buffer.AsSpan(skip, count - skip)))
        {
            return false;
        }

        return IsBlankStream(rest);
    }

    private static bool IsBlankFile(string path, int skip)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, SampleSize);
        if (skip > 0)
        {
            stream.Seek(skip, SeekOrigin.Begin);
        }

        return IsBlankStream(stream);
    }

    private static bool IsBlankStream(Stream stream)
    {
        var buffer = new byte[SampleSize];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (!AllBlank(buffer.AsSpan(0, n)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>空と見なせるバイト: NUL・TAB・LF・FF・CR・SPACE。</summary>
    private static bool AllBlank(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b is not (0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValid(string path, Encoding encoding)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, SampleSize);
            var decoder = encoding.GetDecoder();
            var buffer = new byte[SampleSize];
            var chars = new char[encoding.GetMaxCharCount(SampleSize)];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                var flush = stream.Position >= stream.Length;
                decoder.GetChars(buffer, 0, n, chars, 0, flush);
            }

            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
