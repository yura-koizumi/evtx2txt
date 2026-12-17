using System.Globalization;
using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class IndexWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-index-tests",
        Guid.NewGuid().ToString("N"));

    public IndexWriterTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Batch_index_is_deterministic_and_keeps_text_and_xlsx_out_of_event_counts()
    {
        var parts = BuildMixedParts();
        var variant = new VariantOutcome { Name = "all" };
        variant.Parts.AddRange(parts);
        var batch = new BatchPlan
        {
            Number = 1,
            Parts = parts,
            ClosedBy = BatchPlanner.ClosedByFiles
        };
        var options = CreateOptions();
        var first = Path.Combine(_directory, "first.txt");
        var second = Path.Combine(_directory, "second.txt");

        IndexWriter.WriteBatch(first, variant, batch, [], [], options);
        IndexWriter.WriteBatch(second, variant, batch, [], [], options);

        File.ReadAllBytes(first).ShouldBe(File.ReadAllBytes(second));
        var content = File.ReadAllText(first, Encoding.UTF8);
        content.ShouldContain("生成TXT数      : 3 ファイル (イベント系: 1 / テキスト・設定系: 2)");
        content.ShouldContain("総イベント 5 件");
        content.ShouldContain("重大: 1 / エラー: 1 / 警告: 1 / 情報ほか: 2");
        content.ShouldContain("種別: TEXT(ini)");
        content.ShouldContain("種別: XLSX(xlsx)");
        content.ShouldContain("EventID   100 : 5 件");
        content.ShouldContain("TestProvider");
        content.ShouldNotContain("生成日時");
        content.ShouldNotContain(_directory);
    }

    [Fact]
    public void Variant_index_lists_batch_relative_paths_skips_and_failures()
    {
        var parts = BuildMixedParts();
        var variant = new VariantOutcome { Name = "all" };
        variant.Parts.AddRange(parts);
        variant.Batches.Add(new BatchPlan
        {
            Number = 1,
            Parts = parts,
            ClosedBy = BatchPlanner.ClosedByWords
        });
        variant.SkippedInputs.Add(new SkipRecord(
            "Empty.evtx",
            "Empty.evtx",
            SkipReason.NoEvents,
            Bytes: 100,
            SourceEvents: 0));
        var failures = new List<SkipRecord>
        {
            new("Broken.evtx", "Broken.evtx", SkipReason.ReadError, 50, Message: "壊れています")
        };
        var path = Path.Combine(_directory, "variant.txt");

        IndexWriter.WriteVariant(path, variant, [], failures, CreateOptions());

        var content = File.ReadAllText(path, Encoding.UTF8);
        content.ShouldContain("batch01/Log_evtx.txt");
        content.ShouldContain("batch01/conf_ini.txt");
        content.ShouldContain("batch01/book_xlsx.txt");
        content.ShouldContain("空・該当なしの入力");
        content.ShouldContain("Empty.evtx");
        content.ShouldContain("NO_EVENTS");
        content.ShouldContain("Broken.evtx");
        content.ShouldContain("壊れています");
        content.ShouldNotContain(_directory);
        content.ShouldNotContain("出力フォルダ");
    }

    [Fact]
    public void Root_index_contains_human_context_and_variant_paths()
    {
        var variant = new VariantOutcome { Name = "all" };
        variant.Parts.AddRange(BuildMixedParts());
        variant.Batches.Add(new BatchPlan
        {
            Number = 1,
            Parts = variant.Parts,
            ClosedBy = BatchPlanner.ClosedByFiles
        });
        variant.RootPath = Path.Combine(_directory, "out");
        variant.IndexPath = Path.Combine(variant.RootPath, "00_INDEX.txt");
        var path = Path.Combine(_directory, "root.txt");

        IndexWriter.WriteRoot(
            path,
            variant.RootPath,
            [Path.Combine(_directory, "input")],
            [variant],
            [],
            [],
            CreateOptions(),
            damagedRecords: 3,
            elapsed: TimeSpan.FromSeconds(1.5));

        var content = File.ReadAllText(path, Encoding.UTF8);
        content.ShouldContain("生成日時");
        content.ShouldContain("出力フォルダ");
        content.ShouldContain("読み飛ばした壊れたレコード: 3 件");
        content.ShouldContain("- all (全件): 3 ファイル / 1 バッチ / 総イベント 5 件");
        content.ShouldContain(variant.IndexPath);
    }

    [Fact]
    public void Filter_condition_appears_in_indexes_only_when_specified()
    {
        var parts = BuildMixedParts();
        var variant = new VariantOutcome { Name = "all" };
        variant.Parts.AddRange(parts);
        var batch = new BatchPlan
        {
            Number = 1,
            Parts = parts,
            ClosedBy = BatchPlanner.ClosedByFiles
        };
        var filter = new EventFilter(
            DateTimeOffset.Parse("2026-12-15T00:00:00Z"),
            DateTimeOffset.Parse("2026-12-15T23:59:59.9999999Z"),
            [100],
            ["TestProvider"]);
        var options = CreateOptions() with { Filter = filter };
        var path = Path.Combine(_directory, "filtered.txt");
        var skips = new List<SkipRecord>
        {
            new("Filtered.evtx", "Filtered.evtx", SkipReason.FilteredOut, 100, SourceEvents: 5)
        };

        IndexWriter.WriteBatch(path, variant, batch, skips, [], options);

        var content = File.ReadAllText(path, Encoding.UTF8);
        content.ShouldContain(
            "抽出条件       : 期間 2026-12-15 00:00:00 UTC 〜 2026-12-15 (終日) UTC / " +
            "EventID 100 / Provider TestProvider");
        content.ShouldContain("抽出条件: 期間");
        content.ShouldContain("--mode all 指定");

        var unfilteredPath = Path.Combine(_directory, "unfiltered.txt");
        IndexWriter.WriteBatch(unfilteredPath, variant, batch, skips, [], CreateOptions());
        var unfiltered = File.ReadAllText(unfilteredPath, Encoding.UTF8);
        unfiltered.ShouldNotContain("抽出条件");
    }

    private static ConversionOptions CreateOptions() => new()
    {
        Target = TargetProfile.Notebook,
        OutputBaseDirectory = Path.GetTempPath()
    };

    private static List<PartStats> BuildMixedParts()
    {
        var time = DateTimeOffset.Parse("2026-12-15T09:00:00Z", CultureInfo.InvariantCulture);
        var log = new PartStats
        {
            FileName = "Log_evtx.txt",
            RelativePath = "batch01/Log_evtx.txt",
            Category = "EVTX",
            Variant = "all",
            SourceName = "Log.evtx",
            SourceExtension = "evtx",
            PartIndex = 1,
            PartCount = 1,
            Records = 5,
            Critical = 1,
            Error = 1,
            Warning = 1,
            Other = 2,
            Words = 100,
            Bytes = 500,
            First = time,
            Last = time.AddMinutes(10)
        };
        for (var i = 0; i < 5; i++)
        {
            log.Aggregate.Add(100, "TestProvider", time.AddMinutes(i));
        }

        var text = new PartStats
        {
            FileName = "conf_ini.txt",
            RelativePath = "batch01/conf_ini.txt",
            Category = "TEXT",
            Variant = "all",
            SourceName = "conf.ini",
            SourceExtension = "ini",
            EncodingName = "utf-8",
            PartIndex = 1,
            PartCount = 1,
            Records = 3,
            Words = 50,
            Bytes = 200
        };
        var xlsx = new PartStats
        {
            FileName = "book_xlsx.txt",
            RelativePath = "batch01/book_xlsx.txt",
            Category = "XLSX",
            Variant = "all",
            SourceName = "book.xlsx",
            SourceExtension = "xlsx",
            PartIndex = 1,
            PartCount = 1,
            Records = 4,
            Words = 80,
            Bytes = 300
        };
        return [log, text, xlsx];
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
