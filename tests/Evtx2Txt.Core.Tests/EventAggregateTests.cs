using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class EventAggregateTests
{
    [Fact]
    public void Counts_event_id_provider_and_utc_hour()
    {
        var aggregate = new EventAggregate();
        aggregate.Add(4624, "Microsoft-Windows-Security-Auditing", DateTimeOffset.Parse("2026-12-15T09:10:00+09:00"));
        aggregate.Add(4624, "Microsoft-Windows-Security-Auditing", DateTimeOffset.Parse("2026-12-15T00:55:00+00:00"));
        aggregate.Add(7036, null, null);

        aggregate.ByEventId[4624].ShouldBe(2);
        aggregate.ByEventId[7036].ShouldBe(1);
        aggregate.ByProvider["Microsoft-Windows-Security-Auditing"].ShouldBe(2);
        aggregate.ByProvider["(不明)"].ShouldBe(1);

        // +09:00 の 09:10 は UTC 00:10 → 00:00 のバケット
        aggregate.ByHour.Count.ShouldBe(1);
        aggregate.ByHour[new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero)].ShouldBe(2);
    }

    [Fact]
    public void Merge_sums_counts_without_double_counting()
    {
        var a = new EventAggregate();
        a.Add(1, "P1", DateTimeOffset.Parse("2026-12-15T01:00:00Z"));
        var b = new EventAggregate();
        b.Add(1, "P1", DateTimeOffset.Parse("2026-12-15T01:30:00Z"));
        b.Add(2, "P2", DateTimeOffset.Parse("2026-12-15T02:00:00Z"));

        a.Merge(b);

        a.ByEventId[1].ShouldBe(2);
        a.ByEventId[2].ShouldBe(1);
        a.ByProvider["P1"].ShouldBe(2);
        a.ByHour.Count.ShouldBe(2);
        a.ByHour.Values.Sum().ShouldBe(3);
    }

    [Fact]
    public void Index_contains_event_id_provider_and_hour_sections()
    {
        var directory = Path.Combine(Path.GetTempPath(), "evtx2txt-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var input = Path.Combine(directory, "in");
            var output = Path.Combine(directory, "out");
            Directory.CreateDirectory(input);
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(input, "System.evtx"), new byte[1]);

            var factory = new FakeReaderFactory();
            factory.Scripts["System.evtx"] = FakeScript.With(2, 3);

            var report = new ConversionRunner(factory).Run([input], new ConversionOptions
            {
                Target = TargetProfile.Notebook,
                OutputBaseDirectory = output,
                Mode = FilterMode.All,
                Parallelism = 1
            });

            var index = File.ReadAllText(
                Path.Combine(report.OutputRoot!, "batch01", "00_INDEX.txt"),
                System.Text.Encoding.UTF8);
            index.ShouldContain("[EventID 上位");
            index.ShouldContain("EventID     1 : 1 件");
            index.ShouldContain("[Provider 上位");
            index.ShouldContain("TestProvider");
            index.ShouldContain("[時間帯別（UTC, 1時間ごと）]");
            index.ShouldContain("2026-12-15 00:00 UTC : 2 件");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
