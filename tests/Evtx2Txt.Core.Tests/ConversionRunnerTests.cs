using System.Text;
using Evtx2Txt.Core;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class ConversionRunnerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _input;
    private readonly string _output;

    public ConversionRunnerTests()
    {
        _input = Path.Combine(_directory, "in");
        _output = Path.Combine(_directory, "out");
        Directory.CreateDirectory(_input);
        Directory.CreateDirectory(_output);
    }

    [Fact]
    public void Both_mode_reads_once_and_fans_out_to_all_and_errors()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        CreateFile("B.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2, 4, 3);
        factory.Scripts["B.evtx"] = FakeScript.With(4);

        var report = Run(factory, FilterMode.Both);

        report.Variants.Count.ShouldBe(2);
        var all = report.Variants.Single(v => v.Name == "all");
        var errors = report.Variants.Single(v => v.Name == "errors");
        all.Events.Total.ShouldBe(4);
        errors.Events.Total.ShouldBe(2);
        errors.SkippedInputs.ShouldHaveSingleItem().Reason.ShouldBe("FILTERED_OUT");
        errors.SkippedInputs[0].SourceEvents.ShouldBe(1);

        report.Inputs.Total.ShouldBe(2);
        report.Inputs.Succeeded.ShouldBe(2);
        report.Inputs.Skipped.ShouldBe(0);
        report.Inputs.Failed.ShouldBe(0);
        report.ExitCode.ShouldBe(0);

        all.Path.ShouldNotBeNull();
        errors.Path.ShouldNotBeNull();
        Directory.Exists(Path.Combine(all.Path!, "batch01")).ShouldBeTrue();
        Directory.Exists(Path.Combine(errors.Path!, "batch01")).ShouldBeTrue();
    }

    [Fact]
    public void All_mode_creates_no_errors_variant()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2, 4);

        var report = Run(factory, FilterMode.All);

        report.Variants.ShouldHaveSingleItem().Name.ShouldBe("all");
        report.OutputRoot.ShouldNotBeNull();
        Directory.Exists(Path.Combine(report.OutputRoot!, "errors")).ShouldBeFalse();
        report.Variants[0].Events.Total.ShouldBe(2);
    }

    [Fact]
    public void Zero_byte_input_is_skipped_without_creating_output_root()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Empty.evtx", 0);

        var report = Run(factory, FilterMode.All);

        report.OutputRoot.ShouldBeNull();
        report.Inputs.Skipped.ShouldBe(1);
        report.Inputs.Failed.ShouldBe(0);
        report.GlobalSkips.ShouldHaveSingleItem().Reason.ShouldBe("SRC_EMPTY");
        report.ExitCode.ShouldBe(0);
    }

    [Fact]
    public void Blank_text_input_is_skipped()
    {
        var factory = new FakeReaderFactory();
        var path = Path.Combine(_input, "Blank.ini");
        File.WriteAllText(path, "\r\n \t\r\n", new UTF8Encoding(true));

        var report = Run(factory, FilterMode.All);

        report.GlobalSkips.ShouldHaveSingleItem().Reason.ShouldBe("SRC_BLANK");
        report.OutputRoot.ShouldBeNull();
    }

    [Fact]
    public void Event_log_without_events_is_skipped()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Nothing.evtx", 1);
        factory.Scripts["Nothing.evtx"] = FakeScript.With();

        var report = Run(factory, FilterMode.All);

        report.GlobalSkips.ShouldHaveSingleItem().Reason.ShouldBe("NO_EVENTS");
        report.OutputRoot.ShouldBeNull();
    }

    [Fact]
    public void Read_error_discards_partial_output_and_fails()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Broken.evtx", 1);
        factory.Scripts["Broken.evtx"] = new FakeScript
        {
            Events = FakeScript.With(2, 2).Events,
            EnumerateError = "Unexpected chunk header"
        };

        var report = Run(factory, FilterMode.All);

        report.OutputRoot.ShouldBeNull();
        report.Inputs.Failed.ShouldBe(1);
        report.FailedInputs.ShouldHaveSingleItem().Reason.ShouldBe("READ_ERROR");
        report.FailedInputs[0].Message!.ShouldContain("Unexpected chunk header");
        report.ExitCode.ShouldBe(3);
        Directory.EnumerateDirectories(_output, ".evtx2txt_*").ShouldBeEmpty();
    }

    [Fact]
    public void Binary_text_is_encode_unknown_failure()
    {
        var factory = new FakeReaderFactory();
        var bytes = Enumerable.Repeat((byte)0x01, 2048).ToArray();
        File.WriteAllBytes(Path.Combine(_input, "broken.ini"), bytes);

        var report = Run(factory, FilterMode.All);

        report.FailedInputs.ShouldHaveSingleItem().Reason.ShouldBe("ENCODE_UNKNOWN");
        report.ExitCode.ShouldBe(3);
    }

    [Fact]
    public void Cp932_text_is_converted_to_utf8_bom()
    {
        var factory = new FakeReaderFactory();
        var expected = "設定項目=業務システム監視\r\n担当者=運用チーム";
        File.WriteAllText(Path.Combine(_input, "legacy.cfg"), expected, Encoding.GetEncoding(932));

        var report = Run(factory, FilterMode.All);

        var outputPath = Path.Combine(report.OutputRoot!, "batch01", "legacy_cfg.txt");
        File.Exists(outputPath).ShouldBeTrue();
        var bytes = File.ReadAllBytes(outputPath);
        bytes[0].ShouldBe((byte)0xEF);
        File.ReadAllText(outputPath, Encoding.UTF8).TrimEnd('\r', '\n').ShouldBe(expected);

        var content = File.ReadAllText(Path.Combine(report.OutputRoot!, "batch01", "00_INDEX.txt"), Encoding.UTF8);
        content.ShouldContain("TEXT(cfg)");
        content.ShouldContain("shift_jis");
    }

    [Fact]
    public void Text_is_written_only_to_all_variant_in_both_mode()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2);
        File.WriteAllText(Path.Combine(_input, "policy.ini"), "key=value", new UTF8Encoding(false));

        var report = Run(factory, FilterMode.Both);

        var all = report.Variants.Single(v => v.Name == "all");
        var errors = report.Variants.Single(v => v.Name == "errors");
        all.GeneratedDataFiles.ShouldBe(2);
        errors.GeneratedDataFiles.ShouldBe(1);
        all.Events.Total.ShouldBe(1);
        errors.Events.Total.ShouldBe(1);

        var errorFiles = Directory
            .GetFiles(Path.Combine(errors.Path!, "batch01"), "*.txt")
            .Select(Path.GetFileName)
            .Where(name => name != "00_INDEX.txt")
            .ToList();
        errorFiles.ShouldHaveSingleItem().ShouldBe("A_evtx.txt");

        var allFiles = Directory
            .GetFiles(Path.Combine(all.Path!, "batch01"), "*.txt")
            .Select(Path.GetFileName)
            .Where(name => name != "00_INDEX.txt")
            .ToList();
        allFiles.ShouldContain("A_evtx.txt");
        allFiles.ShouldContain("policy_ini.txt");
    }

    [Fact]
    public void Damaged_records_are_counted_not_failed()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Damaged.evtx", 1);
        factory.Scripts["Damaged.evtx"] = new FakeScript
        {
            Events = FakeScript.With(2).Events,
            Damaged = 7
        };

        var report = Run(factory, FilterMode.All);

        report.DamagedRecords.ShouldBe(7);
        report.Inputs.Failed.ShouldBe(0);
        report.ExitCode.ShouldBe(0);
    }

    [Fact]
    public void Batches_are_split_by_max_sources()
    {
        var factory = new FakeReaderFactory();
        for (var i = 1; i <= 5; i++)
        {
            File.WriteAllText(Path.Combine(_input, $"file{i}.ini"), $"value={i}", new UTF8Encoding(false));
        }

        var report = Run(factory, FilterMode.All, options => options with { MaxSources = 3 });

        var variant = report.Variants[0];
        variant.Batches.Count.ShouldBe(3);
        variant.Batches[0].DataFiles.ShouldBe(2);
        variant.Batches[0].ClosedBy.ShouldBe(BatchPlanner.ClosedByFiles);
        variant.Batches[1].DataFiles.ShouldBe(2);
        variant.Batches[2].DataFiles.ShouldBe(1);
    }

    [Fact]
    public void No_index_option_writes_no_index_files()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2);

        var report = Run(factory, FilterMode.All, options => options with { NoIndex = true });

        report.Variants[0].IndexPath.ShouldBeNull();
        Directory.EnumerateFiles(report.OutputRoot!, "00_INDEX.txt", SearchOption.AllDirectories).ShouldBeEmpty();
        report.Variants[0].Batches[0].IndexPath.ShouldBeNull();
    }

    [Fact]
    public void Batch_index_is_deterministic_and_has_no_absolute_paths()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2, 3);

        var first = Run(factory, FilterMode.All);
        var second = Run(factory, FilterMode.All);

        first.OutputRoot.ShouldNotBe(second.OutputRoot);
        var firstIndex = Path.Combine(first.OutputRoot!, "batch01", "00_INDEX.txt");
        var secondIndex = Path.Combine(second.OutputRoot!, "batch01", "00_INDEX.txt");

        File.ReadAllBytes(firstIndex).ShouldBe(File.ReadAllBytes(secondIndex));

        var content = File.ReadAllText(firstIndex, Encoding.UTF8);
        content.ShouldNotContain(_input);
        content.ShouldNotContain(_output);
        content.ShouldNotContain("生成日時");
        content.ShouldContain("A_evtx.txt");

        var dataFile = Path.Combine(first.OutputRoot!, "batch01", "A_evtx.txt");
        File.ReadAllBytes(dataFile).ShouldBe(File.ReadAllBytes(Path.Combine(second.OutputRoot!, "batch01", "A_evtx.txt")));
    }

    [Fact]
    public void Root_index_contains_human_context_only_in_both_mode()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2);

        var report = Run(factory, FilterMode.Both);
        var rootIndex = Path.Combine(report.OutputRoot!, "00_INDEX.txt");

        File.Exists(rootIndex).ShouldBeTrue();
        var content = File.ReadAllText(rootIndex, Encoding.UTF8);
        content.ShouldContain("生成日時");
        content.ShouldContain(report.OutputRoot!);
        content.ShouldContain("all");
        content.ShouldContain("errors");
    }

    [Fact]
    public void Index_priority_orders_critical_before_warning()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Warn.evtx", 1);
        CreateFile("Crit.evtx", 1);
        factory.Scripts["Warn.evtx"] = FakeScript.With(3, 3);
        factory.Scripts["Crit.evtx"] = FakeScript.With(1, 2);

        var report = Run(factory, FilterMode.All);
        var content = File.ReadAllText(Path.Combine(report.OutputRoot!, "batch01", "00_INDEX.txt"), Encoding.UTF8);

        var crit = content.IndexOf("Crit_evtx.txt", StringComparison.Ordinal);
        var warn = content.IndexOf("Warn_evtx.txt", StringComparison.Ordinal);
        crit.ShouldBeGreaterThan(0);
        warn.ShouldBeGreaterThan(crit);
    }

    [Fact]
    public void Failure_cleanup_keeps_staged_files_of_prefix_colliding_logical_names()
    {
        var factory = new FakeReaderFactory();
        Directory.CreateDirectory(Path.Combine(_input, "dir1"));
        CreateFile(Path.Combine("dir1", "A.evtx"), 1);
        CreateFile("dir1_A.evtx", 1);
        factory.Scripts["A.evtx"] = new FakeScript
        {
            Events = FakeScript.With(2).Events,
            EnumerateError = "broken after first event"
        };
        factory.Scripts["dir1_A.evtx"] = FakeScript.With(4);

        var report = Run(factory, FilterMode.All);

        report.Inputs.Total.ShouldBe(2);
        report.Inputs.Succeeded.ShouldBe(1);
        report.Inputs.Failed.ShouldBe(1);
        report.ExitCode.ShouldBe(1);
        var output = Path.Combine(report.OutputRoot!, "batch01", "dir1_A_evtx_2.txt");
        File.Exists(output).ShouldBeTrue();
        File.ReadAllText(output, Encoding.UTF8).ShouldContain("<Level>4</Level>");
    }

    [Fact]
    public void Event_filter_limits_logs_and_leaves_text_files_converted()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        File.WriteAllText(Path.Combine(_input, "policy.ini"), "key=value", new UTF8Encoding(false));
        factory.Scripts["A.evtx"] = new FakeScript
        {
            Events =
            [
                FakeEvent(4625, 4, "2026-12-17T08:59:59Z", "Sec", "TOO-EARLY"),
                FakeEvent(4625, 2, "2026-12-17T09:00:00Z", "Sec", "KEEP-FROM"),
                FakeEvent(4625, 1, "2026-12-17T10:00:00Z", "Sec", "KEEP-TO"),
                FakeEvent(4625, 4, "2026-12-17T10:00:01Z", "Sec", "TOO-LATE"),
                FakeEvent(4624, 4, "2026-12-17T09:30:00Z", "Sec", "WRONG-ID"),
                FakeEvent(4625, 4, "2026-12-17T09:30:00Z", "Other", "WRONG-PROVIDER")
            ]
        };
        var filter = new EventFilter(
            DateTimeOffset.Parse("2026-12-17T09:00:00Z"),
            DateTimeOffset.Parse("2026-12-17T10:00:00Z"),
            [4625],
            ["sec"]);

        var report = Run(factory, FilterMode.All, options => options with { Filter = filter });

        report.ExitCode.ShouldBe(0);
        report.Inputs.Succeeded.ShouldBe(2);
        report.Variants[0].Events.Total.ShouldBe(2);
        report.Variants[0].Events.Error.ShouldBe(1);
        report.Variants[0].Events.Critical.ShouldBe(1);
        report.Filter.ShouldNotBeNull();
        report.Filter!.EventIds.ShouldBe([4625]);
        report.Filter.Providers.ShouldBe(["sec"]);

        var eventText = File.ReadAllText(
            Path.Combine(report.OutputRoot!, "batch01", "A_evtx.txt"),
            Encoding.UTF8);
        eventText.ShouldContain("KEEP-FROM");
        eventText.ShouldContain("KEEP-TO");
        eventText.ShouldNotContain("TOO-EARLY");
        eventText.ShouldNotContain("TOO-LATE");
        eventText.ShouldNotContain("WRONG-ID");
        eventText.ShouldNotContain("WRONG-PROVIDER");

        // テキストは抽出条件の対象外
        File.Exists(Path.Combine(report.OutputRoot!, "batch01", "policy_ini.txt")).ShouldBeTrue();

        var index = File.ReadAllText(
            Path.Combine(report.OutputRoot!, "batch01", "00_INDEX.txt"),
            Encoding.UTF8);
        index.ShouldContain("抽出条件");
        index.ShouldContain("2026-12-17 09:00:00 UTC 〜 2026-12-17 10:00:00 UTC");
        index.ShouldContain("EventID 4625");
        index.ShouldContain("Provider sec");
        index.ShouldNotContain(_input);
    }

    [Fact]
    public void Event_filter_with_no_matches_is_filtered_out_and_not_a_failure()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = FakeScript.With(2, 4);
        var filter = new EventFilter(null, null, [999], null);

        var report = Run(factory, FilterMode.All, options => options with { Filter = filter });

        report.OutputRoot.ShouldBeNull();
        report.ExitCode.ShouldBe(0);
        report.Inputs.Skipped.ShouldBe(1);
        report.Inputs.Failed.ShouldBe(0);
        report.GlobalSkips.ShouldBeEmpty();
        var skip = report.Variants[0].SkippedInputs.ShouldHaveSingleItem();
        skip.Reason.ShouldBe("FILTERED_OUT");
        skip.SourceEvents.ShouldBe(2);
    }

    [Fact]
    public void Event_filter_combines_with_both_mode_and_errors_variant()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = new FakeScript
        {
            Events =
            [
                FakeEvent(1, 4, "2026-12-17T09:00:00Z", "P", "MATCH-INFO"),
                FakeEvent(1, 2, "2026-12-17T09:10:00Z", "P", "MATCH-ERROR"),
                FakeEvent(2, 1, "2026-12-17T09:20:00Z", "P", "NON-MATCH-CRITICAL")
            ]
        };
        var filter = new EventFilter(null, null, [1], null);

        var report = Run(factory, FilterMode.Both, options => options with { Filter = filter });

        var all = report.Variants.Single(v => v.Name == "all");
        var errors = report.Variants.Single(v => v.Name == "errors");
        all.Events.Total.ShouldBe(2);
        all.Events.Other.ShouldBe(1);
        all.Events.Error.ShouldBe(1);
        errors.Events.Total.ShouldBe(1);
        errors.Events.Error.ShouldBe(1);
        errors.Events.Critical.ShouldBe(0);
        report.ExitCode.ShouldBe(0);
    }

    [Fact]
    public void Missing_event_time_is_excluded_when_time_filter_is_set()
    {
        var factory = new FakeReaderFactory();
        CreateFile("A.evtx", 1);
        factory.Scripts["A.evtx"] = new FakeScript
        {
            Events =
            [
                new EventItem("<Event>NO-TIME</Event>", 4, null, 1, "P", "System"),
                FakeEvent(1, 4, "2026-12-17T09:00:00Z", "P", "HAS-TIME")
            ]
        };
        var filter = new EventFilter(
            DateTimeOffset.Parse("2026-12-17T00:00:00Z"),
            null,
            null,
            null);

        var report = Run(factory, FilterMode.All, options => options with { Filter = filter });

        report.Variants[0].Events.Total.ShouldBe(1);
        var text = File.ReadAllText(
            Path.Combine(report.OutputRoot!, "batch01", "A_evtx.txt"),
            Encoding.UTF8);
        text.ShouldContain("HAS-TIME");
        text.ShouldNotContain("NO-TIME");
    }

    [Fact]
    public void Report_counts_always_add_up()
    {
        var factory = new FakeReaderFactory();
        CreateFile("Empty.evtx", 0);
        CreateFile("NoEvents.evtx", 1);
        factory.Scripts["NoEvents.evtx"] = FakeScript.With();
        CreateFile("Ok.evtx", 1);
        factory.Scripts["Ok.evtx"] = FakeScript.With(2);
        CreateFile("Broken.evtx", 1);
        factory.Scripts["Broken.evtx"] = new FakeScript { EnumerateError = "boom" };

        var report = Run(factory, FilterMode.Both);

        report.Inputs.Total.ShouldBe(4);
        report.Inputs.Total.ShouldBe(report.Inputs.Succeeded + report.Inputs.Skipped + report.Inputs.Failed);
        report.Inputs.Failed.ShouldBe(report.FailedInputs.Count);
        report.Inputs.Skipped.ShouldBe(report.GlobalSkips.Count);
        report.ExitCode.ShouldBe(1);
    }

    private ConversionReport Run(
        FakeReaderFactory factory,
        FilterMode mode,
        Func<ConversionOptions, ConversionOptions>? configure = null)
    {
        var options = new ConversionOptions
        {
            Target = TargetProfile.Notebook,
            OutputBaseDirectory = _output,
            Mode = mode,
            Parallelism = 1
        };

        if (configure is not null)
        {
            options = configure(options);
        }

        return new ConversionRunner(factory).Run([_input], options);
    }

    private static EventItem FakeEvent(int id, int? level, string time, string? provider, string marker) =>
        new(
            $"<Event>{marker}</Event>",
            level,
            DateTimeOffset.Parse(time),
            id,
            provider,
            "System");

    private void CreateFile(string name, int length)
    {
        File.WriteAllBytes(Path.Combine(_input, name), new byte[length]);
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

internal sealed class FakeScript
{
    public IReadOnlyList<EventItem> Events { get; init; } = [];
    public int Damaged { get; init; }
    public string? EnumerateError { get; init; }

    public static FakeScript With(params int[] levels) => new()
    {
        Events = levels.Select((level, index) => new EventItem(
                $"<Event><System><Level>{level}</Level><EventID>{index + 1}</EventID></System></Event>",
                level,
                DateTimeOffset.Parse("2026-12-15T00:00:00Z").AddMinutes(index),
                index + 1,
                "TestProvider",
                "TestChannel"))
            .ToList()
    };
}

internal sealed class FakeReaderFactory : IEventReaderFactory
{
    public Dictionary<string, FakeScript> Scripts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEventReader Create(InputFile file)
    {
        if (!Scripts.TryGetValue(Path.GetFileName(file.FullPath), out var script))
        {
            throw new InvalidOperationException($"No fake script for {file.FullPath}");
        }

        return new FakeReader(script);
    }

    private sealed class FakeReader(FakeScript script) : IEventReader
    {
        public int DamagedRecords => script.Damaged;

        public IEnumerable<EventItem> ReadEvents()
        {
            foreach (var item in script.Events)
            {
                yield return item;
            }

            if (script.EnumerateError is not null)
            {
                throw new IOException(script.EnumerateError);
            }
        }

        public void Dispose()
        {
        }
    }
}
