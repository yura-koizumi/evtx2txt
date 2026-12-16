namespace Evtx2Txt.Core;

/// <summary>
/// 語数の保守的推定。
///
/// AI ノートブックの「語数」は製品側のトークナイザ由来で、空白区切りトークン数ではない。
/// XML はタグ・属性が空白なしで連続し、日本語には語間空白がないため、空白分割は語数を
/// 過小評価して上限超過を見逃す。そこで多めに数える。
/// </summary>
public static class WordCounter
{
    /// <summary>空白区切りトークン数と、文字種ベースの推定の大きい方。</summary>
    public static long Estimate(string text)
    {
        var (tokens, nonWhitespace, cjk) = Count(text);
        return Combine(tokens, nonWhitespace, cjk);
    }

    /// <summary>1 文字ずつ走査して (空白トークン数, 非空白文字数, CJK 文字数) を返す。</summary>
    public static (long Tokens, long NonWhitespace, long Cjk) Count(ReadOnlySpan<char> text)
    {
        long tokens = 0;
        long nonWhitespace = 0;
        long cjk = 0;
        var inToken = false;

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                inToken = false;
                continue;
            }

            nonWhitespace++;
            if (!inToken)
            {
                tokens++;
                inToken = true;
            }

            if (IsCjk(c))
            {
                cjk++;
            }
        }

        return (tokens, nonWhitespace, cjk);
    }

    /// <summary>走査結果から推定語数を組み立てる（累積カウンタ用）。</summary>
    public static long Combine(long tokens, long nonWhitespace, long cjk)
    {
        if (nonWhitespace <= 0)
        {
            return 0;
        }

        var nonCjk = Math.Max(0, nonWhitespace - cjk);
        var byChars = ((nonCjk + 3) / 4) + cjk;
        return Math.Max(tokens, byChars);
    }

    /// <summary>ひらがな・カタカナ・漢字・全角記号。</summary>
    public static bool IsCjk(char c) =>
        c is >= '\u3000' and <= '\u303F'   // CJK の約物（、。「」など）
            or >= '\u3040' and <= '\u30FF' // ひらがな・カタカナ
            or >= '\u3400' and <= '\u4DBF' // 漢字拡張 A
            or >= '\u4E00' and <= '\u9FFF' // 漢字
            or >= '\uF900' and <= '\uFAFF' // 互換漢字
            or >= '\uFF00' and <= '\uFFEF'; // 全角形

    /// <summary>累積カウンタ。ファイル単位で合算する。</summary>
    public struct Accumulator
    {
        public long Tokens;
        public long NonWhitespace;
        public long Cjk;

        public void Add(ReadOnlySpan<char> text)
        {
            var (t, n, c) = Count(text);
            Tokens += t;
            NonWhitespace += n;
            Cjk += c;
        }

        public readonly long Estimate => Combine(Tokens, NonWhitespace, Cjk);
    }
}
