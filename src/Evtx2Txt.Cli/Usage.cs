using System.Reflection;
using Evtx2Txt.Core;

namespace Evtx2Txt.Cli;

internal static class Usage
{
    public const string Examples =
        """
        例:
          evtx2txt C:\Logs\System.evtx
          evtx2txt C:\Collected\Logs --out D:\Out
          evtx2txt C:\Collected\Logs --mode both --target copilot
          evtx2txt C:\Collected\Logs --from 2026-12-01 --to 2026-12-17 --event-id 4624,4625
        """;

    public const string Text =
        """
        evtx2txt 0.1 - イベントログ・設定ファイルを AI ノートブック用テキストに変換します

        使い方:
          evtx2txt <入力...> [オプション]

        入力:
          ファイルまたはフォルダ（複数指定可）。フォルダは .evtx / .etl / .xlsx と
          対象拡張子のテキストを再帰的に集めます。.xlsx はシートをテキスト抽出します。
          抽出条件 (--from / --to / --event-id / --provider) は .evtx / .etl にのみ
          適用され、テキスト・.xlsx は常に変換されます。
          エクスプローラーからのドラッグ＆ドロップでも実行できます。

        オプション:
          --target notebook|copilot|gemini  出力上限のプリセット (既定 notebook)
          -o, --out <DIR>                   出力ベースフォルダ
          --mode all|errors|both            全件 / 重大・エラー・警告のみ / 両方
          --from <日時>                     この日時以降のイベント（UTC。日付のみは 00:00 から）
          --to <日時>                       この日時以前のイベント（UTC。日付のみはその日全体）
          --event-id <N,...>                EventID で抽出（0〜65535 / カンマ区切り・複数指定可）
          --provider <名前,...>             Provider で抽出（完全一致・大文字小文字無視 / 複数指定可）
          --max-words <N>                   1 ファイルの推定語数上限 (既定 400000 / 0 で無効)
          --max-size <100MB>                1 ファイルのサイズ上限 (既定 100MB / 0 で無効)
          --max-sources <N>                 バッチ内の総ファイル数上限・索引込み (既定 100)
          --max-batch-words <N>             バッチの累積語数上限 (既定 20000000)
          --text-ext <.xml,.ini,...>        テキスト／表計算として変換する拡張子（上書き）
          --no-recurse                      サブフォルダを探索しない
          --exclude-text-on-errors          --mode errors でテキストを除外
          --parallel <N>                    並列度 (既定 min(CPU,4) / 0 で自動)
          --no-index                        00_INDEX.txt を生成しない
          --json                            結果を JSON で stdout に出力
          --quiet                           進捗を抑制（警告・エラーは残す）
          --dry-run                         対象一覧だけ表示し、書き込まない
          --force-reconvert                 過去の出力フォルダも対象にする
          --skip-hidden                     隠し・システムファイルを除外
          --pause / --no-pause              処理後の Enter 待ちを強制 / 抑止
          --version                         バージョン表示
          -h, --help                        このヘルプ

        出力:
          <出力ベース>/Converted_XmlTxt_<日時>_<pid>/batchNN/ を 1 冊の
          ノートブックに投入してください。00_INDEX.txt は各バッチに同梱されます。

        終了コード: 0 成功 / 1 一部失敗 / 2 引数・入力・出力先のエラー / 3 全件失敗
        """;

    public static string VersionText()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Usage).Assembly.GetName().Version?.ToString()
            ?? "0.1.0";
        return $"evtx2txt {version}";
    }
}

internal static class Summary
{
    public static void Print(ConversionReport report, bool quiet)
    {
        if (quiet)
        {
            return;
        }

        var output = Console.Out;
        output.WriteLine("============================================================");
        output.WriteLine(report.Inputs.Failed == 0 ? "変換が完了しました" : "変換が完了しました（失敗あり）");
        output.WriteLine("============================================================");

        if (report.OutputRoot is null)
        {
            output.WriteLine("実データが 1 件も生成されなかったため、出力フォルダは作成していません。");
        }
        else
        {
            output.WriteLine($"出力フォルダ : {Format.ConsoleSafe(report.OutputRoot)}");
        }

        if (report.Filter is not null)
        {
            var filter = new EventFilter(
                report.Filter.FromUtc,
                report.Filter.ToUtc,
                report.Filter.EventIds,
                report.Filter.Providers);
            output.WriteLine($"抽出条件     : {Format.ConsoleSafe(filter.Describe())}（イベントログのみ）");
        }

        output.WriteLine(
            $"入力         : {report.Inputs.Total} 件 (成功 {report.Inputs.Succeeded} / " +
            $"スキップ {report.Inputs.Skipped} / 失敗 {report.Inputs.Failed})");

        var dataFiles = report.Variants.Sum(v => v.GeneratedDataFiles);
        var batches = report.Variants.Sum(v => v.Batches.Count);
        if (dataFiles > 0)
        {
            output.WriteLine($"生成TXT      : {dataFiles:N0} ファイル / {batches:N0} バッチ");
        }

        foreach (var variant in report.Variants.Where(v => v.GeneratedDataFiles > 0))
        {
            var events = variant.Events;
            var label = variant.Name == "all" ? "全件" : "エラー・警告のみ";
            output.WriteLine(
                $"  {variant.Name,-6} ({label}): {variant.GeneratedDataFiles:N0} ファイル / " +
                $"イベント {events.Total:N0} 件 " +
                $"(重大 {events.Critical:N0} / エラー {events.Error:N0} / 警告 {events.Warning:N0} / 他 {events.Other:N0})");
            output.WriteLine($"           出力先: {Format.ConsoleSafe(variant.Path ?? "(なし)")}");
        }

        if (report.GlobalSkips.Count > 0)
        {
            output.WriteLine($"空・0件スキップ: {report.GlobalSkips.Count} 件");
            foreach (var skip in report.GlobalSkips.Take(10))
            {
                output.WriteLine($"  - {Format.ConsoleSafe(skip.Path)} ({skip.Reason})");
            }

            if (report.GlobalSkips.Count > 10)
            {
                output.WriteLine($"  ... ほか {report.GlobalSkips.Count - 10} 件（00_INDEX.txt を参照）");
            }
        }

        if (report.FailedInputs.Count > 0)
        {
            output.WriteLine($"失敗         : {report.FailedInputs.Count} 件");
            foreach (var failure in report.FailedInputs.Take(10))
            {
                output.WriteLine(
                    $"  - {Format.ConsoleSafe(failure.Path)} ({failure.Reason}) {Format.ConsoleSafe(failure.Message)}");
            }

            if (report.FailedInputs.Count > 10)
            {
                output.WriteLine($"  ... ほか {report.FailedInputs.Count - 10} 件（00_INDEX.txt を参照）");
            }

            output.WriteLine(
                "対処: 失敗した元ファイルが壊れていないか・使用中でないかを確認し、" +
                "必要なら --out で書き込み可能なフォルダを指定してください。");
        }

        if (report.DamagedRecords > 0)
        {
            output.WriteLine($"読み飛ばした壊れたレコード: {report.DamagedRecords:N0} 件");
        }

        output.WriteLine($"処理時間     : {report.ElapsedSeconds:N1} 秒");

        if (report.OutputRoot is not null)
        {
            output.WriteLine();
            output.WriteLine("次の手順: 出力フォルダ内の batch01, batch02 ... を 1 冊ずつノートブックに投入してください。");
        }
    }
}
