using System.Text;

namespace Evtx2Txt.Core;

/// <summary>
/// <c>00_INDEX.txt</c> の生成。
///
/// バッチ索引とバリアント索引は **決定論**（日時・絶対パス・処理時間を含めない）で、
/// 同じ入力と引数ならバイト単位で一致する。人間向けの絶対パスや実行日時は、複数
/// バリアント時のみ作るルート索引にだけ書く。
/// </summary>
public static class IndexWriter
{
    private const string Rule = "--------------------------------------------------------------------------------";

    public static void WriteBatch(
        string path,
        VariantOutcome variant,
        BatchPlan batch,
        IReadOnlyList<SkipRecord> globalSkips,
        IReadOnlyList<SkipRecord> failures,
        ConversionOptions options)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, $"バッチ索引 ({batch.DirectoryName})");
        sb.AppendLine($"バッチ         : {batch.DirectoryName}");
        AppendVariantSummary(sb, variant, options, batch.Parts);
        AppendFilter(sb, options.Filter);
        sb.AppendLine($"区切りの理由   : {DescribeClosedBy(batch)}");
        sb.AppendLine();
        AppendGuide(sb);
        AppendEmptyInputs(sb, CombineSkips(globalSkips, variant.SkippedInputs), options);
        AppendPriority(sb, batch.Parts, includeBatchDirectory: false);
        AppendFileList(sb, batch.Parts, "2. このバッチのTXTファイル一覧（名前順）", includeBatchDirectory: false);
        AppendAggregates(sb, batch.Parts);
        AppendSkipsAndFailures(sb, CombineSkips(globalSkips, variant.SkippedInputs), failures);

        Format.WriteTextFile(path, sb.ToString());
    }

    public static void WriteVariant(
        string path,
        VariantOutcome variant,
        IReadOnlyList<SkipRecord> globalSkips,
        IReadOnlyList<SkipRecord> failures,
        ConversionOptions options)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, "全体サマリー / AI読み込み用インデックス");
        AppendVariantSummary(sb, variant, options, variant.Parts);
        AppendFilter(sb, options.Filter);
        sb.AppendLine($"バッチ数       : {variant.Batches.Count} 個");
        sb.AppendLine();
        AppendGuide(sb);
        AppendEmptyInputs(sb, CombineSkips(globalSkips, variant.SkippedInputs), options);
        AppendPriority(sb, variant.Parts, includeBatchDirectory: true);
        AppendFileList(sb, variant.Parts, "2. 全生成TXTファイル一覧（フォルダ階層・名前順）", includeBatchDirectory: true);
        AppendAggregates(sb, variant.Parts);
        AppendSkipsAndFailures(sb, CombineSkips(globalSkips, variant.SkippedInputs), failures);

        Format.WriteTextFile(path, sb.ToString());
    }

    public static void WriteRoot(
        string path,
        string outputRoot,
        IReadOnlyList<string> inputPaths,
        IReadOnlyList<VariantOutcome> variants,
        IReadOnlyList<SkipRecord> globalSkips,
        IReadOnlyList<SkipRecord> failures,
        ConversionOptions options,
        long damagedRecords,
        TimeSpan elapsed)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, "全体サマリー（このファイルはアップロード不要）");
        sb.AppendLine($"生成日時       : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"出力フォルダ   : {outputRoot}");
        sb.AppendLine($"入力パス       : {string.Join(" ; ", inputPaths)}");
        sb.AppendLine($"出力ターゲット : {options.Target.Name} (ソース上限 {options.MaxSources} / 1ファイル {Format.Count(options.MaxWordsPerFile)} 語)");
        sb.AppendLine($"出力モード     : {Format.Mode(options.Mode)}");
        AppendFilter(sb, options.Filter);
        sb.AppendLine($"処理時間       : {elapsed.TotalSeconds:N1} 秒");
        sb.AppendLine($"読み飛ばした壊れたレコード: {Format.Count(damagedRecords)} 件");
        sb.AppendLine();
        sb.AppendLine("アップロード手順: 各バリアントの batchNN フォルダを 1 冊のノートブックに投入してください。");
        sb.AppendLine("                 00_INDEX.txt は各バッチに同梱されています（最初に読ませてください）。");
        sb.AppendLine();

        sb.AppendLine("[バリアント]");
        foreach (var variant in variants)
        {
            var label = VariantLabel(variant.Name);
            if (variant.Parts.Count == 0)
            {
                sb.AppendLine($"- {variant.Name} ({label}): データなし");
                continue;
            }

            sb.AppendLine(
                $"- {variant.Name} ({label}): {variant.Parts.Count} ファイル / {variant.Batches.Count} バッチ / " +
                $"総イベント {Format.Count(variant.Events)} 件 ({Format.LevelCounts(variant.Critical, variant.Error, variant.Warning, variant.Other)})");
            sb.AppendLine($"    出力先: {variant.RootPath}");
            sb.AppendLine($"    索引  : {variant.IndexPath ?? "(なし)"}");
        }

        sb.AppendLine();
        var allSkips = CombineSkips(globalSkips, variants.SelectMany(v => v.SkippedInputs).ToList());
        AppendEmptyInputs(sb, allSkips, options);
        AppendSkipsAndFailures(sb, [], failures);

        Format.WriteTextFile(path, sb.ToString());
    }

    private static void AppendHeader(StringBuilder sb, string title)
    {
        sb.AppendLine("================================================================================");
        sb.AppendLine(title);
        sb.AppendLine("================================================================================");
    }

    private static void AppendVariantSummary(
        StringBuilder sb,
        VariantOutcome variant,
        ConversionOptions options,
        IReadOnlyList<PartStats> parts)
    {
        var eventParts = parts.Where(p => p.IsEventLog).ToList();
        var eventFiles = eventParts.Count;
        var textFiles = parts.Count - eventFiles;
        sb.AppendLine($"出力対象       : {VariantLabel(variant.Name)} ({variant.Name})");
        sb.AppendLine($"生成TXT数      : {parts.Count} ファイル (イベント系: {eventFiles} / テキスト・設定系: {textFiles})");
        sb.AppendLine(
            $"イベント集計   : 総イベント {Format.Count(eventParts.Sum(p => p.Records))} 件 " +
            $"({Format.LevelCounts(eventParts.Sum(p => p.Critical), eventParts.Sum(p => p.Error), eventParts.Sum(p => p.Warning), eventParts.Sum(p => p.Other))})");
        sb.AppendLine($"累積語数       : {Format.Count(parts.Sum(p => p.Words))} 語 (推定)");
        sb.AppendLine($"1ファイル上限  : {Format.Count(options.MaxWordsPerFile)} 語 / {Format.Bytes(options.MaxBytesPerFile)}");
    }

    private static void AppendFilter(StringBuilder sb, EventFilter filter)
    {
        if (filter.IsActive)
        {
            sb.AppendLine($"抽出条件       : {filter.Describe()}");
        }
    }

    private static void AppendGuide(StringBuilder sb)
    {
        sb.AppendLine("[AI解析用ガイド]");
        sb.AppendLine("このファイルは収集ログ・設定ファイルを UTF-8(BOM付き) の .txt に変換した目次です。");
        sb.AppendLine("1. まず「1. 優先確認ファイル（重大・エラー・警告あり）」から調査対象に近いTXTを特定してください。");
        sb.AppendLine("2. 構成・ポリシー確認が必要な場合は「2. 全生成TXTファイル一覧」の [TEXT] ファイルを参照してください。");
        sb.AppendLine("3. 詳細調査が必要なTXTファイル名をユーザーに提示し、追加アップロードを依頼してください。");
        sb.AppendLine("4. ファイル名は入力ルートからの相対パスです。ローカル環境の絶対パスは含みません。");
        sb.AppendLine();
    }

    private static void AppendEmptyInputs(
        StringBuilder sb,
        IReadOnlyList<SkipRecord> skips,
        ConversionOptions options)
    {
        sb.AppendLine($"【空・該当なしの入力】({skips.Count} 件)");
        if (skips.Count == 0)
        {
            sb.AppendLine("  なし");
            sb.AppendLine();
            return;
        }

        var ordered = skips
            .OrderBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Reason)
            .ToList();
        var width = ordered.Max(s => DisplayName(s).Length);
        foreach (var skip in ordered)
        {
            var name = DisplayName(skip);
            sb.AppendLine($"  - {name.PadRight(width)} : {Describe(skip, options)}");
        }

        sb.AppendLine();
    }

    private static void AppendPriority(
        StringBuilder sb,
        IReadOnlyList<PartStats> parts,
        bool includeBatchDirectory)
    {
        sb.AppendLine(Rule);
        sb.AppendLine("1. 優先確認ファイル（重大・エラー・警告を含むTXT：重要度順）");
        sb.AppendLine(Rule);

        var alerts = parts
            .Where(p => p.Alerts > 0)
            .OrderByDescending(p => p.Critical)
            .ThenByDescending(p => p.Error)
            .ThenByDescending(p => p.Warning)
            .ThenBy(p => p.RelativePath, StringComparer.Ordinal)
            .ToList();

        if (alerts.Count == 0)
        {
            sb.AppendLine("該当なし（重大・エラー・警告を含むイベントログTXTはありません）");
            sb.AppendLine();
            return;
        }

        for (var i = 0; i < alerts.Count; i++)
        {
            var part = alerts[i];
            var path = DisplayPath(part, includeBatchDirectory);
            sb.AppendLine($"[{i + 1}] {path}");
            sb.AppendLine($"    種別: {part.Category} [{VariantLabel(part.Variant)}] | 分割: {PartLabel(part)} | サイズ: {Format.Bytes(part.Bytes)}");
            sb.AppendLine($"    件数: 総数 {Format.Count(part.Records)} 件 ({Format.LevelCounts(part.Critical, part.Error, part.Warning, part.Other)})");
            sb.AppendLine($"    期間: {Format.Period(part.First, part.Last)}");
            sb.AppendLine();
        }
    }

    private static void AppendFileList(
        StringBuilder sb,
        IReadOnlyList<PartStats> parts,
        string title,
        bool includeBatchDirectory)
    {
        sb.AppendLine(Rule);
        sb.AppendLine(title);
        sb.AppendLine(Rule);

        var ordered = parts.OrderBy(p => p.RelativePath, StringComparer.Ordinal).ToList();
        if (ordered.Count == 0)
        {
            sb.AppendLine("生成されたTXTファイルはありません。");
            sb.AppendLine();
            return;
        }

        foreach (var part in ordered)
        {
            sb.AppendLine($"- {DisplayPath(part, includeBatchDirectory)}");
            if (part.Category == "TEXT")
            {
                sb.AppendLine(
                    $"  種別: TEXT({part.SourceExtension}) | 元文字コード: {part.EncodingName ?? "unknown"} | 分割: {PartLabel(part)} | " +
                    $"サイズ: {Format.Bytes(part.Bytes)} | 行数: {Format.Count(part.Records)} 行");
            }
            else if (part.Category == "XLSX")
            {
                sb.AppendLine(
                    $"  種別: XLSX({part.SourceExtension}) | 分割: {PartLabel(part)} | " +
                    $"サイズ: {Format.Bytes(part.Bytes)} | 行数: {Format.Count(part.Records)} 行");
            }
            else
            {
                sb.AppendLine(
                    $"  種別: {part.Category} [{VariantLabel(part.Variant)}] | 分割: {PartLabel(part)} | サイズ: {Format.Bytes(part.Bytes)} | " +
                    $"イベント数: {Format.Count(part.Records)} 件 ({Format.LevelCounts(part.Critical, part.Error, part.Warning, part.Other)}) | " +
                    $"期間: {Format.Period(part.First, part.Last)}");
            }
        }

        sb.AppendLine();
    }

    private static void AppendAggregates(StringBuilder sb, IReadOnlyList<PartStats> parts)
    {
        var aggregate = new EventAggregate();
        foreach (var part in parts)
        {
            aggregate.Merge(part.Aggregate);
        }

        sb.AppendLine(Rule);
        sb.AppendLine("3. イベント集計（EventID / Provider / 時間帯: UTC）");
        sb.AppendLine(Rule);

        if (aggregate.ByEventId.Count == 0 && aggregate.ByProvider.Count == 0)
        {
            sb.AppendLine("集計対象のイベントはありません。");
            sb.AppendLine();
            return;
        }

        const int top = 10;
        sb.AppendLine($"[EventID 上位 {top}]");
        if (aggregate.ByEventId.Count == 0)
        {
            sb.AppendLine("  なし");
        }
        else
        {
            foreach (var (eventId, count) in aggregate.ByEventId
                         .OrderByDescending(p => p.Value)
                         .ThenBy(p => p.Key)
                         .Take(top))
            {
                sb.AppendLine($"  EventID {eventId,5} : {Format.Count(count)} 件");
            }

            if (aggregate.ByEventId.Count > top)
            {
                sb.AppendLine($"  ... ほか {aggregate.ByEventId.Count - top} 種類");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"[Provider 上位 {top}]");
        if (aggregate.ByProvider.Count == 0)
        {
            sb.AppendLine("  なし");
        }
        else
        {
            foreach (var (provider, count) in aggregate.ByProvider
                         .OrderByDescending(p => p.Value)
                         .ThenBy(p => p.Key, StringComparer.Ordinal)
                         .Take(top))
            {
                sb.AppendLine($"  {provider,-50} : {Format.Count(count)} 件");
            }

            if (aggregate.ByProvider.Count > top)
            {
                sb.AppendLine($"  ... ほか {aggregate.ByProvider.Count - top} 種類");
            }
        }

        sb.AppendLine();
        sb.AppendLine("[時間帯別（UTC, 1時間ごと）]");
        if (aggregate.ByHour.Count == 0)
        {
            sb.AppendLine("  なし");
        }
        else
        {
            foreach (var (hour, count) in aggregate.ByHour
                         .OrderBy(p => p.Key)
                         .ThenBy(p => p.Value))
            {
                sb.AppendLine(
                    $"  {hour.ToString("yyyy-MM-dd HH", System.Globalization.CultureInfo.InvariantCulture)}:00 UTC : {Format.Count(count)} 件");
            }
        }

        sb.AppendLine();
    }

    private static void AppendSkipsAndFailures(
        StringBuilder sb,
        IReadOnlyList<SkipRecord> skips,
        IReadOnlyList<SkipRecord> failures)
    {
        sb.AppendLine(Rule);
        sb.AppendLine("4. スキップ（0件・空ファイル）および失敗ファイル一覧");
        sb.AppendLine(Rule);
        sb.AppendLine($"[0件スキップ] ({skips.Count} 件)");
        if (skips.Count == 0)
        {
            sb.AppendLine("なし");
        }
        else
        {
            foreach (var skip in skips.OrderBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"- {DisplayName(skip)} ({skip.Reason.Code()})");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"[変換失敗] ({failures.Count} 件)");
        if (failures.Count == 0)
        {
            sb.AppendLine("なし");
        }
        else
        {
            foreach (var failure in failures.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"- {DisplayName(failure)} : {failure.Reason.Code()}: {failure.Message}");
            }
        }
    }

    private static IReadOnlyList<SkipRecord> CombineSkips(
        IReadOnlyList<SkipRecord> global,
        IReadOnlyList<SkipRecord> variant)
    {
        var list = new List<SkipRecord>(global.Count + variant.Count);
        list.AddRange(global);
        list.AddRange(variant);
        return list;
    }

    private static string DescribeClosedBy(BatchPlan batch) => batch.ClosedBy switch
    {
        BatchPlanner.ClosedByFiles => $"ファイル数上限 ({batch.Parts.Count} ファイル)",
        BatchPlanner.ClosedByWords => $"語数上限 ({Format.Count(batch.Words)} 語)",
        _ => "最終バッチ（上限未達）"
    };

    private static string Describe(SkipRecord skip, ConversionOptions options) => skip.Reason switch
    {
        SkipReason.FilteredOut => DescribeFilteredOut(skip, options),
        _ => skip.Describe()
    };

    private static string DescribeFilteredOut(SkipRecord skip, ConversionOptions options)
    {
        var detail = skip.SourceEvents is { } total
            ? $"全 {Format.Count(total)} 件中"
            : null;
        var conditions = new List<string>();
        if (options.Filter.IsActive)
        {
            conditions.Add($"抽出条件: {options.Filter.Describe()}");
        }

        conditions.Add($"--mode {Format.Mode(options.Mode)} 指定");
        var suffix = detail is null
            ? string.Join(" / ", conditions)
            : $"{detail} / {string.Join(" / ", conditions)}";
        return $"絞り込みで 0 件（{suffix}）";
    }

    private static string DisplayName(SkipRecord skip)
    {
        var name = skip.RelativePath.Length > 0 ? skip.RelativePath : skip.FileName;
        return name.Replace('\\', '/');
    }

    private static string DisplayPath(PartStats part, bool includeBatchDirectory)
    {
        if (!includeBatchDirectory)
        {
            return part.FileName;
        }

        return part.RelativePath.Replace('\\', '/');
    }

    private static string PartLabel(PartStats part) => $"{part.PartIndex}/{part.PartCount}";

    public static string VariantLabel(string name) => name == "errors" ? "エラー・警告のみ" : "全件";
}
