using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class BatchPlannerTests
{
    private static PartStats Part(string name, long words) => new()
    {
        FileName = name,
        Words = words
    };

    [Fact]
    public void Fills_up_to_file_limit_then_closes_by_files()
    {
        var parts = new[] { Part("a", 1), Part("b", 1), Part("c", 1) };

        var batches = BatchPlanner.Plan(parts, maxDataFiles: 2, maxWords: 0);

        batches.Count.ShouldBe(2);
        batches[0].Parts.Count.ShouldBe(2);
        batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByFiles);
        batches[1].Parts.Count.ShouldBe(1);
        batches[1].ClosedBy.ShouldBe(BatchPlanner.ClosedByEnd);
    }

    [Fact]
    public void Closes_by_words_before_file_limit()
    {
        var parts = new[] { Part("a", 40), Part("b", 40), Part("c", 10) };

        var batches = BatchPlanner.Plan(parts, maxDataFiles: 99, maxWords: 50);

        batches.Count.ShouldBe(2);
        batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByWords);
        batches[0].Words.ShouldBe(40);
        batches[1].Parts.Select(p => p.FileName).ShouldBe(["b", "c"]);
        batches[1].Words.ShouldBe(50);
        batches[1].ClosedBy.ShouldBe(BatchPlanner.ClosedByWords);
    }

    [Fact]
    public void Single_part_over_word_limit_is_kept_alone()
    {
        var parts = new[] { Part("huge", 1000), Part("small", 1) };

        var batches = BatchPlanner.Plan(parts, maxDataFiles: 99, maxWords: 100);

        batches.Count.ShouldBe(2);
        batches[0].Parts.Single().FileName.ShouldBe("huge");
        batches[1].Parts.Single().FileName.ShouldBe("small");
        batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByWords);
    }

    [Fact]
    public void Zero_means_unlimited()
    {
        var parts = new[] { Part("a", 1), Part("b", 1) };

        var batches = BatchPlanner.Plan(parts, maxDataFiles: int.MaxValue, maxWords: 0);

        batches.ShouldHaveSingleItem();
        batches[0].Parts.Count.ShouldBe(2);
        batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByEnd);
    }

    [Fact]
    public void Exactly_at_word_limit_closes_by_words()
    {
        var parts = new[] { Part("a", 50), Part("b", 1) };

        var batches = BatchPlanner.Plan(parts, maxDataFiles: 99, maxWords: 50);

        batches.Count.ShouldBe(2);
        batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByWords);
    }

    [Fact]
    public void Empty_input_produces_no_batches()
    {
        BatchPlanner.Plan([], 2, 100).ShouldBeEmpty();
    }
}
