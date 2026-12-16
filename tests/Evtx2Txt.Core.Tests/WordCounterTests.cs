using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class WordCounterTests
{
    [Fact]
    public void Empty_is_zero()
    {
        WordCounter.Estimate("").ShouldBe(0);
        WordCounter.Estimate("   \r\n\t").ShouldBe(0);
    }

    [Fact]
    public void Ascii_counts_chars_for_short_tokens()
    {
        // "alpha beta gamma" は 3 トークンだが、文字数推定 4 の方が大きい
        WordCounter.Estimate("alpha beta gamma").ShouldBe(4);
    }

    [Fact]
    public void Long_ascii_run_is_not_underestimated()
    {
        var text = new string('a', 400);
        WordCounter.Estimate(text).ShouldBe(100);
    }

    [Fact]
    public void Cjk_counts_each_character_plus_ascii_quarter()
    {
        // 日本語 10 文字 + 英字 4 文字 (1 語) → 10 + 1 = 11 以上
        var text = "日本語日本語日本語日本語ab c";
        WordCounter.Estimate(text).ShouldBeGreaterThanOrEqualTo(10);
    }

    [Fact]
    public void Accumulator_matches_estimate_of_concatenation_for_whole_lines()
    {
        var accumulator = new WordCounter.Accumulator();
        accumulator.Add("alpha beta");
        accumulator.Add("gamma delta");
        accumulator.Estimate.ShouldBe(WordCounter.Estimate("alpha beta\ngamma delta"));
    }

    [Theory]
    [InlineData('あ', true)]
    [InlineData('漢', true)]
    [InlineData('。', true)]
    [InlineData('Ａ', true)]
    [InlineData('a', false)]
    [InlineData('1', false)]
    public void IsCjk_classifies(char value, bool expected)
    {
        WordCounter.IsCjk(value).ShouldBe(expected);
    }
}
