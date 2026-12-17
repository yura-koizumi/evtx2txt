using Evtx2Txt.Core;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class EventFilterTests
{
    private static readonly DateTimeOffset Base = DateTimeOffset.Parse("2026-12-17T09:00:00Z");

    [Fact]
    public void None_matches_everything_including_missing_time_and_provider()
    {
        EventFilter.None.IsActive.ShouldBeFalse();
        EventFilter.None.Matches(null, 0, null).ShouldBeTrue();
        EventFilter.None.Matches(new EventItem("<Event/>", 1, Base, 4624, "Provider", "System")).ShouldBeTrue();
        EventFilter.None.Describe().ShouldBe("なし");
    }

    [Fact]
    public void Time_range_is_inclusive_on_both_ends()
    {
        var filter = new EventFilter(Base, Base.AddHours(1), null, null);

        filter.Matches(Base.AddTicks(-1), 1, "P").ShouldBeFalse();
        filter.Matches(Base, 1, "P").ShouldBeTrue();
        filter.Matches(Base.AddMinutes(30), 1, "P").ShouldBeTrue();
        filter.Matches(Base.AddHours(1), 1, "P").ShouldBeTrue();
        filter.Matches(Base.AddHours(1).AddTicks(1), 1, "P").ShouldBeFalse();
    }

    [Fact]
    public void Missing_time_is_excluded_only_when_a_time_filter_is_set()
    {
        new EventFilter(Base, null, null, null).Matches(null, 1, "P").ShouldBeFalse();
        new EventFilter(null, Base, null, null).Matches(null, 1, "P").ShouldBeFalse();
        new EventFilter(null, null, [1], null).Matches(null, 1, "P").ShouldBeTrue();
    }

    [Fact]
    public void Time_bounds_with_offsets_are_compared_as_utc_instants()
    {
        var filter = new EventFilter(
            DateTimeOffset.Parse("2026-12-17T18:00:00+09:00"),
            DateTimeOffset.Parse("2026-12-17T18:00:00+09:00"),
            null,
            null);

        filter.FromUtc.ShouldBe(Base);
        filter.ToUtc.ShouldBe(Base);
        filter.Matches(Base, 1, "P").ShouldBeTrue();
        filter.Matches(Base.AddSeconds(1), 1, "P").ShouldBeFalse();
    }

    [Fact]
    public void Event_ids_and_providers_are_combined_with_and()
    {
        var filter = new EventFilter(null, null, [4624, 4625], ["Microsoft-Windows-Security-Auditing"]);

        filter.Matches(Base, 4624, "microsoft-windows-security-auditing").ShouldBeTrue();
        filter.Matches(Base, 4625, "Microsoft-Windows-Security-Auditing").ShouldBeTrue();
        filter.Matches(Base, 7045, "Microsoft-Windows-Security-Auditing").ShouldBeFalse();
        filter.Matches(Base, 4624, "OtherProvider").ShouldBeFalse();
        filter.Matches(Base, 4624, null).ShouldBeFalse();
        filter.Matches(Base, 4624, "Microsoft-Windows-Security-Auditing (partial)").ShouldBeFalse();
    }

    [Fact]
    public void Describe_is_deterministic_and_uses_utc()
    {
        var filter = new EventFilter(
            DateTimeOffset.Parse("2026-12-01T09:00:00+09:00"),
            DateTimeOffset.Parse("2026-12-17T23:59:59.9999999Z"),
            [7045, 4624, 4625],
            ["ZProvider", "aProvider"]);

        filter.Describe().ShouldBe(
            "期間 2026-12-01 00:00:00 UTC 〜 2026-12-17 (終日) UTC / " +
            "EventID 4624, 4625, 7045 / Provider aProvider, ZProvider");
    }
}
