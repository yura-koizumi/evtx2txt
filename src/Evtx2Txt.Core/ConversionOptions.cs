namespace Evtx2Txt.Core;

/// <summary>出力するイベントの範囲。</summary>
public enum FilterMode
{
    /// <summary>全件。</summary>
    All,

    /// <summary>Level 1-3 (Critical / Error / Warning) のみ。</summary>
    Errors,

    /// <summary><c>all/</c> と <c>errors/</c> の両方。</summary>
    Both
}

/// <summary>変換 1 回分の設定。CLI 引数の検証を通った値だけが入る。</summary>
public sealed record ConversionOptions
{
    public required TargetProfile Target { get; init; }

    /// <summary>出力ベースフォルダ（この下に <c>Converted_XmlTxt_...</c> を作る）。</summary>
    public required string OutputBaseDirectory { get; init; }

    public FilterMode Mode { get; init; } = FilterMode.All;

    public long MaxWordsPerFile { get; init; } = TargetProfile.Notebook.MaxWordsPerFile;

    public long MaxBytesPerFile { get; init; } = TargetProfile.Notebook.MaxBytesPerFile;

    public long MaxBatchWords { get; init; } = TargetProfile.Notebook.MaxBatchWords;

    public int MaxSources { get; init; } = TargetProfile.Notebook.MaxSources;

    public int Parallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 1, 4);

    public bool NoIndex { get; init; }

    public bool DryRun { get; init; }

    public bool ForceReconvert { get; init; }

    public bool SkipHidden { get; init; }

    public bool Recurse { get; init; } = true;

    /// <summary>テキストとして変換する拡張子（先頭ドット・小文字）。</summary>
    public IReadOnlySet<string> TextExtensions { get; init; } = DefaultTextExtensions;

    public bool ExcludeTextOnErrors { get; init; }

    /// <summary>イベントログ（.evtx / .etl）にのみ適用する抽出条件。</summary>
    public EventFilter Filter { get; init; } = EventFilter.None;

    public static readonly IReadOnlySet<string> DefaultTextExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 設定・データ
            ".xml", ".html", ".htm", ".reg", ".inf", ".ini", ".cfg", ".conf", ".config",
            ".properties", ".json", ".jsonc", ".yaml", ".yml", ".toml", ".log", ".tsv",
            ".sql",
            // 表計算（シートをテキスト抽出）
            ".xlsx",
            // スクリプト
            ".ps1", ".psm1", ".psd1", ".py", ".bat", ".cmd", ".sh", ".bash", ".vbs"
        };

    /// <summary>バッチフォルダに入れてよいデータファイル数（索引 1 個を差し引いた値）。</summary>
    public int DataFilesPerBatch
    {
        get
        {
            if (MaxSources <= 0)
            {
                return int.MaxValue;
            }

            return Math.Max(1, NoIndex ? MaxSources : MaxSources - 1);
        }
    }
}
