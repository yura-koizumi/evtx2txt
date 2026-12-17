using Evtx2Txt.Cli;
using Evtx2Txt.Core;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class ArgumentParserTests
{
    [Fact]
    public void Defaults_match_the_notebook_profile()
    {
        var result = ArgumentParser.Parse(["C:\\logs"]);

        result.Error.ShouldBeNull();
        var options = result.Options!;
        options.Inputs.ShouldBe(["C:\\logs"]);
        options.Target.ShouldBe(TargetProfile.Notebook);
        options.Mode.ShouldBe(FilterMode.All);
        options.MaxWords.ShouldBeNull();
        options.MaxBytes.ShouldBeNull();
        options.MaxSources.ShouldBeNull();
        options.MaxBatchWords.ShouldBeNull();
        options.NoIndex.ShouldBeFalse();
        options.Json.ShouldBeFalse();
        options.Pause.ShouldBeNull();
    }

    [Theory]
    [InlineData("100MB", 104857600)]
    [InlineData("100mb", 104857600)]
    [InlineData("1.5GB", 1610612736)]
    [InlineData("512KB", 524288)]
    [InlineData("1024", 1024)]
    [InlineData("0", 0)]
    public void Size_values_accept_suffixes(string text, long expected)
    {
        ArgumentParser.TryParseSize(text, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(expected);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1MB")]
    [InlineData("")]
    public void Invalid_sizes_are_rejected(string text)
    {
        ArgumentParser.TryParseSize(text, out _).ShouldBeFalse();
    }

    [Fact]
    public void Parses_all_common_options()
    {
        var result = ArgumentParser.Parse([
            "in1", "in2",
            "--target", "copilot",
            "-o", "out",
            "--mode=both",
            "--max-words", "1000",
            "--max-size", "5MB",
            "--max-sources", "300",
            "--max-batch-words", "2000",
            "--text-ext", "xml,.json",
            "--no-recurse",
            "--exclude-text-on-errors",
            "--parallel", "8",
            "--no-index",
            "--json",
            "--quiet",
            "--dry-run",
            "--force-reconvert",
            "--skip-hidden",
            "--no-pause"
        ]);

        result.Error.ShouldBeNull();
        var options = result.Options!;
        options.Inputs.ShouldBe(["in1", "in2"]);
        options.Target.Name.ShouldBe("copilot");
        options.OutputBase.ShouldBe("out");
        options.Mode.ShouldBe(FilterMode.Both);
        options.MaxWords.ShouldBe(1000);
        options.MaxBytes.ShouldBe(5 * 1024 * 1024);
        options.MaxSources.ShouldBe(300);
        options.MaxBatchWords.ShouldBe(2000);
        options.TextExtensions!.ShouldBe([".xml", ".json"], ignoreOrder: true);
        options.NoRecurse.ShouldBeTrue();
        options.ExcludeTextOnErrors.ShouldBeTrue();
        options.Parallel.ShouldBe(8);
        options.NoIndex.ShouldBeTrue();
        options.Json.ShouldBeTrue();
        options.Quiet.ShouldBeTrue();
        options.DryRun.ShouldBeTrue();
        options.ForceReconvert.ShouldBeTrue();
        options.SkipHidden.ShouldBeTrue();
        options.Pause.ShouldBe(false);
    }

    [Fact]
    public void Generic_target_is_reserved()
    {
        var result = ArgumentParser.Parse(["in", "--target", "generic"]);

        result.Options.ShouldBeNull();
        result.Error.ShouldNotBeNull();
        result.Error!.ShouldContain("予約名");
    }

    [Fact]
    public void Unknown_option_is_an_error()
    {
        ArgumentParser.Parse(["in", "--wat"]).Error.ShouldBe("不明なオプションです: --wat");
    }

    [Fact]
    public void Missing_value_is_an_error()
    {
        ArgumentParser.Parse(["in", "--mode"]).Error!.ShouldContain("値がありません");
    }

    [Fact]
    public void Invalid_mode_is_an_error()
    {
        ArgumentParser.Parse(["in", "--mode", "everything"]).Error!.ShouldContain("--mode");
    }

    [Fact]
    public void Parallel_zero_means_automatic()
    {
        var options = ArgumentParser.Parse(["in", "--parallel", "0"]).Options!;

        options.Parallel.ShouldBeGreaterThanOrEqualTo(1);
        options.Parallel.ShouldBeLessThanOrEqualTo(4);
    }

    [Fact]
    public void Double_dash_stops_option_parsing()
    {
        var options = ArgumentParser.Parse(["in", "--", "--weird-name"]).Options!;

        options.Inputs.ShouldBe(["in", "--weird-name"]);
    }

    [Fact]
    public void Pause_and_no_pause_last_wins()
    {
        ArgumentParser.Parse(["in", "--pause", "--no-pause"]).Options!.Pause.ShouldBe(false);
        ArgumentParser.Parse(["in", "--no-pause", "--pause"]).Options!.Pause.ShouldBe(true);
    }

    [Fact]
    public void Parses_event_filter_options()
    {
        var result = ArgumentParser.Parse([
            "in",
            "--from", "2026-12-01",
            "--to", "2026-12-17",
            "--event-id", "4624,4625",
            "--event-id", "7045",
            "--provider", "Microsoft-Windows-Security-Auditing",
            "--provider", "Foo,Bar"
        ]);

        result.Error.ShouldBeNull();
        var options = result.Options!;
        options.From.ShouldBe(DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        options.To.ShouldBe(DateTimeOffset.Parse("2026-12-17T23:59:59.9999999Z"));
        options.EventIds.ShouldBe([4624, 4625, 7045], ignoreOrder: true);
        options.Providers.ShouldBe(
            ["Microsoft-Windows-Security-Auditing", "Foo", "Bar"],
            ignoreOrder: true);

        var conversion = options.ToConversionOptions("out").Filter;
        conversion.IsActive.ShouldBeTrue();
        conversion.FromUtc.ShouldBe(options.From);
        conversion.ToUtc.ShouldBe(options.To);
    }

    [Fact]
    public void Filter_time_offsets_are_normalized_to_utc()
    {
        var result = ArgumentParser.Parse([
            "in",
            "--from=2026-12-17T09:00:00+09:00",
            "--to", "2026-12-17T09:30:00Z"
        ]);

        result.Error.ShouldBeNull();
        result.Options!.From.ShouldBe(DateTimeOffset.Parse("2026-12-17T00:00:00Z"));
        result.Options.To.ShouldBe(DateTimeOffset.Parse("2026-12-17T09:30:00Z"));
    }

    [Fact]
    public void Same_day_date_only_range_is_valid()
    {
        var result = ArgumentParser.Parse(["in", "--from", "2026-12-17", "--to", "2026-12-17"]);

        result.Error.ShouldBeNull();
        result.Options!.From.ShouldBe(DateTimeOffset.Parse("2026-12-17T00:00:00Z"));
        result.Options.To.ShouldBe(DateTimeOffset.Parse("2026-12-17T23:59:59.9999999Z"));
    }

    [Theory]
    [InlineData("--from", "not-a-date")]
    [InlineData("--from", "2026-02-30")]
    [InlineData("--to", "2026-12-17T25:00:00Z")]
    [InlineData("--to", "")]
    public void Invalid_filter_times_are_rejected(string option, string value)
    {
        var result = ArgumentParser.Parse(["in", option, value]);

        result.Options.ShouldBeNull();
        result.Error!.ShouldContain(option);
    }

    [Fact]
    public void From_after_to_is_rejected()
    {
        var result = ArgumentParser.Parse([
            "in",
            "--from", "2026-12-17T10:00:00Z",
            "--to", "2026-12-17T09:00:00Z"
        ]);

        result.Options.ShouldBeNull();
        result.Error!.ShouldContain("--from");
        result.Error!.ShouldContain("--to");
    }

    [Theory]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1,,2")]
    [InlineData("")]
    public void Invalid_event_ids_are_rejected(string value)
    {
        var result = ArgumentParser.Parse(["in", "--event-id", value]);

        result.Options.ShouldBeNull();
        result.Error!.ShouldContain("--event-id");
    }

    [Theory]
    [InlineData("")]
    [InlineData("A,,B")]
    public void Invalid_providers_are_rejected(string value)
    {
        var result = ArgumentParser.Parse(["in", "--provider", value]);

        result.Options.ShouldBeNull();
        result.Error!.ShouldContain("--provider");
    }

    [Fact]
    public void Help_and_version_are_flags()
    {
        ArgumentParser.Parse(["--help"]).Options!.ShowHelp.ShouldBeTrue();
        ArgumentParser.Parse(["--version"]).Options!.ShowVersion.ShouldBeTrue();
    }
}
