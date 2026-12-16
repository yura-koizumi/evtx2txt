namespace Evtx2Txt.Core;

/// <summary>
/// データファイルをバッチへ割り当てる。
///
/// 入力はスキャン順 → パート順に並んだ <see cref="PartStats" />。<see cref="BatchPlan" /> の
/// 区切りはファイル数と累積推定語数の早い方。単一パートが語数上限を超える場合は、
/// それだけで 1 バッチに収める（構造を分割できないため）。
/// </summary>
public static class BatchPlanner
{
    public const string ClosedByFiles = "files";
    public const string ClosedByWords = "words";
    public const string ClosedByEnd = "end";

    public static List<BatchPlan> Plan(
        IReadOnlyList<PartStats> parts,
        int maxDataFiles,
        long maxWords)
    {
        var batches = new List<BatchPlan>();
        var current = new List<PartStats>();
        long words = 0;

        void Close(string reason)
        {
            if (current.Count == 0)
            {
                return;
            }

            batches.Add(new BatchPlan
            {
                Number = batches.Count + 1,
                Parts = [.. current],
                ClosedBy = reason
            });
            current.Clear();
            words = 0;
        }

        foreach (var part in parts)
        {
            var overFiles = current.Count >= maxDataFiles;
            var overWords = maxWords > 0 && current.Count > 0 && words + part.Words > maxWords;

            if (current.Count > 0 && (overFiles || overWords))
            {
                Close(overWords ? ClosedByWords : ClosedByFiles);
            }

            current.Add(part);
            words += part.Words;
        }

        if (current.Count > 0)
        {
            // 上限ちょうどで終わった場合は、その上限を理由として記録する
            var reason =
                current.Count >= maxDataFiles ? ClosedByFiles :
                maxWords > 0 && words >= maxWords ? ClosedByWords :
                ClosedByEnd;
            Close(reason);
        }

        return batches;
    }
}
