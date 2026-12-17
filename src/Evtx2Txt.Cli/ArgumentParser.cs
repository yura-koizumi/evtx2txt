using System.Globalization;
using Evtx2Txt.Core;

namespace Evtx2Txt.Cli;

/// <summary>解析済みのコマンドライン。</summary>
public sealed class CliOptions
{
    public List<string> Inputs { get; } = [];

    public TargetProfile Target { get; set; } = TargetProfile.Notebook;

    public string? OutputBase { get; set; }

    public FilterMode Mode { get; set; } = FilterMode.All;

    public long? MaxWords { get; set; }

    public long? MaxBytes { get; set; }

    public int? MaxSources { get; set; }

    public long? MaxBatchWords { get; set; }

    public IReadOnlySet<string>? TextExtensions { get; set; }

    public bool NoRecurse { get; set; }

    public bool ExcludeTextOnErrors { get; set; }

    public int Parallel { get; set; } = Math.Clamp(Environment.ProcessorCount, 1, 4);

    public bool NoIndex { get; set; }

    public bool Json { get; set; }

    public bool Quiet { get; set; }

    public bool DryRun { get; set; }

    public bool ForceReconvert { get; set; }

    public bool SkipHidden { get; set; }

    public DateTimeOffset? From { get; set; }

    public DateTimeOffset? To { get; set; }

    public HashSet<int> EventIds { get; } = [];

    public HashSet<string> Providers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><c>null</c> = 自動（一時コンソールのみ）。</summary>
    public bool? Pause { get; set; }

    public bool ShowHelp { get; set; }

    public bool ShowVersion { get; set; }

    public ConversionOptions ToConversionOptions(string outputBase) => new()
    {
        Target = Target,
        OutputBaseDirectory = outputBase,
        Mode = Mode,
        MaxWordsPerFile = MaxWords ?? Target.MaxWordsPerFile,
        MaxBytesPerFile = MaxBytes ?? Target.MaxBytesPerFile,
        MaxBatchWords = MaxBatchWords ?? Target.MaxBatchWords,
        MaxSources = MaxSources ?? Target.MaxSources,
        Parallelism = Parallel,
        NoIndex = NoIndex,
        DryRun = DryRun,
        ForceReconvert = ForceReconvert,
        SkipHidden = SkipHidden,
        Recurse = !NoRecurse,
        TextExtensions = TextExtensions ?? ConversionOptions.DefaultTextExtensions,
        ExcludeTextOnErrors = ExcludeTextOnErrors,
        Filter = new EventFilter(From, To, EventIds, Providers)
    };
}

public sealed class ParseResult
{
    public CliOptions? Options { get; init; }
    public string? Error { get; init; }

    public static ParseResult Ok(CliOptions options) => new() { Options = options };
    public static ParseResult Fail(string error) => new() { Error = error };
}

public static class ArgumentParser
{
    public static ParseResult Parse(IReadOnlyList<string> args)
    {
        var options = new CliOptions();
        var positionalOnly = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (positionalOnly || !arg.StartsWith('-') || arg == "-")
            {
                options.Inputs.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                positionalOnly = true;
                continue;
            }

            var (name, inlineValue) = SplitOption(arg);

            switch (name)
            {
                case "--help":
                case "-h":
                case "-?":
                    options.ShowHelp = true;
                    break;
                case "--version":
                    options.ShowVersion = true;
                    break;
                case "--json":
                    options.Json = true;
                    break;
                case "--quiet":
                    options.Quiet = true;
                    break;
                case "--dry-run":
                    options.DryRun = true;
                    break;
                case "--no-index":
                    options.NoIndex = true;
                    break;
                case "--no-recurse":
                    options.NoRecurse = true;
                    break;
                case "--skip-hidden":
                    options.SkipHidden = true;
                    break;
                case "--force-reconvert":
                    options.ForceReconvert = true;
                    break;
                case "--exclude-text-on-errors":
                    options.ExcludeTextOnErrors = true;
                    break;
                case "--pause":
                    options.Pause = true;
                    break;
                case "--no-pause":
                    options.Pause = false;
                    break;
                case "--target":
                    if (!TryValue(args, ref i, inlineValue, name, out var target, out var targetError))
                    {
                        return ParseResult.Fail(targetError!);
                    }

                    if (target.Equals("generic", StringComparison.OrdinalIgnoreCase))
                    {
                        return ParseResult.Fail("--target generic は予約名です。notebook / gemini / copilot を指定してください。");
                    }

                    if (!TargetProfile.TryParse(target, out var profile))
                    {
                        return ParseResult.Fail($"--target の値が不正です: {target}（notebook / gemini / copilot）");
                    }

                    options.Target = profile;
                    break;
                case "--out":
                case "-o":
                    if (!TryValue(args, ref i, inlineValue, name, out var outValue, out var outError))
                    {
                        return ParseResult.Fail(outError!);
                    }

                    options.OutputBase = outValue;
                    break;
                case "--mode":
                    if (!TryValue(args, ref i, inlineValue, name, out var mode, out var modeError))
                    {
                        return ParseResult.Fail(modeError!);
                    }

                    switch (mode.ToLowerInvariant())
                    {
                        case "all":
                            options.Mode = FilterMode.All;
                            break;
                        case "errors":
                            options.Mode = FilterMode.Errors;
                            break;
                        case "both":
                            options.Mode = FilterMode.Both;
                            break;
                        default:
                            return ParseResult.Fail($"--mode の値が不正です: {mode}（all / errors / both）");
                    }

                    break;
                case "--event-id":
                    if (!TryValue(args, ref i, inlineValue, name, out var eventIdText, out var eventIdError))
                    {
                        return ParseResult.Fail(eventIdError!);
                    }

                    foreach (var raw in eventIdText.Split(',', StringSplitOptions.TrimEntries))
                    {
                        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var eventId) ||
                            eventId is < 0 or > 65535)
                        {
                            return ParseResult.Fail(
                                $"--event-id の値が不正です: {eventIdText}（0〜65535 の整数をカンマ区切りで指定）");
                        }

                        options.EventIds.Add(eventId);
                    }

                    break;
                case "--provider":
                    if (!TryValue(args, ref i, inlineValue, name, out var providerText, out var providerError))
                    {
                        return ParseResult.Fail(providerError!);
                    }

                    foreach (var raw in providerText.Split(',', StringSplitOptions.TrimEntries))
                    {
                        if (raw.Length == 0)
                        {
                            return ParseResult.Fail($"--provider の値が不正です: {providerText}");
                        }

                        options.Providers.Add(raw);
                    }

                    break;
                case "--from":
                    if (!TryValue(args, ref i, inlineValue, name, out var fromText, out var fromError))
                    {
                        return ParseResult.Fail(fromError!);
                    }

                    if (!TryParseFilterTime(fromText, out var from, out _))
                    {
                        return ParseResult.Fail(
                            $"--from の値が不正です: {fromText}（例: 2026-12-01 または 2026-12-01T09:00:00Z）");
                    }

                    options.From = from;
                    break;
                case "--to":
                    if (!TryValue(args, ref i, inlineValue, name, out var toText, out var toError))
                    {
                        return ParseResult.Fail(toError!);
                    }

                    if (!TryParseFilterTime(toText, out var to, out var toDateOnly))
                    {
                        return ParseResult.Fail(
                            $"--to の値が不正です: {toText}（例: 2026-12-17 または 2026-12-17T09:00:00Z）");
                    }

                    // 日付のみの --to はその日全体（UTC）を含む
                    if (toDateOnly)
                    {
                        to = new DateTimeOffset(to.Year, to.Month, to.Day, 23, 59, 59, TimeSpan.Zero)
                            .AddTicks(TimeSpan.TicksPerSecond - 1);
                    }

                    options.To = to;
                    break;
                case "--max-words":
                    if (!TryLong(args, ref i, inlineValue, name, 0, out var maxWords, out var wordsError))
                    {
                        return ParseResult.Fail(wordsError!);
                    }

                    options.MaxWords = maxWords;
                    break;
                case "--max-size":
                    if (!TryValue(args, ref i, inlineValue, name, out var sizeText, out var sizeError))
                    {
                        return ParseResult.Fail(sizeError!);
                    }

                    if (!TryParseSize(sizeText, out var size))
                    {
                        return ParseResult.Fail($"--max-size の値が不正です: {sizeText}（例: 100MB）");
                    }

                    options.MaxBytes = size;
                    break;
                case "--max-sources":
                    if (!TryLong(args, ref i, inlineValue, name, 0, out var maxSources, out var sourcesError))
                    {
                        return ParseResult.Fail(sourcesError!);
                    }

                    options.MaxSources = maxSources > int.MaxValue ? int.MaxValue : (int)maxSources;
                    break;
                case "--max-batch-words":
                    if (!TryLong(args, ref i, inlineValue, name, 0, out var maxBatchWords, out var batchError))
                    {
                        return ParseResult.Fail(batchError!);
                    }

                    options.MaxBatchWords = maxBatchWords;
                    break;
                case "--parallel":
                    if (!TryLong(args, ref i, inlineValue, name, 0, out var parallel, out var parallelError))
                    {
                        return ParseResult.Fail(parallelError!);
                    }

                    options.Parallel = parallel == 0
                        ? Math.Clamp(Environment.ProcessorCount, 1, 4)
                        : (int)Math.Clamp(parallel, 1, 64);
                    break;
                case "--text-ext":
                    if (!TryValue(args, ref i, inlineValue, name, out var extensions, out var extError))
                    {
                        return ParseResult.Fail(extError!);
                    }

                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var raw in extensions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (raw.Length == 0)
                        {
                            continue;
                        }

                        set.Add(raw.StartsWith('.') ? raw : "." + raw);
                    }

                    options.TextExtensions = set;
                    break;
                default:
                    return ParseResult.Fail($"不明なオプションです: {arg}");
            }
        }

        if (options.From is { } fromValue && options.To is { } toValue && fromValue > toValue)
        {
            return ParseResult.Fail("--from は --to 以前の日時にしてください。");
        }

        return ParseResult.Ok(options);
    }

    private static readonly string[] FilterTimeFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-ddTHH:mm",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-ddTHH:mmzzz",
        "yyyy-MM-dd HH:mmzzz",
        "yyyy-MM-ddTHH:mm:sszzz",
        "yyyy-MM-dd HH:mm:sszzz",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz"
    ];

    /// <summary>
    /// 抽出条件の日時を解析して UTC に正規化する。オフセット省略時は UTC。
    /// 日付のみの場合は 00:00:00 UTC とし、<paramref name="dateOnly" /> を true にする。
    /// </summary>
    private static bool TryParseFilterTime(string text, out DateTimeOffset value, out bool dateOnly)
    {
        value = default;
        dateOnly = false;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        // ISO 8601 の Z を TryParseExact の zzz 形式に合わせる
        if (trimmed.EndsWith('Z') || trimmed.EndsWith('z'))
        {
            trimmed = trimmed[..^1] + "+00:00";
        }

        var parsed = DateTimeOffset.TryParseExact(
            trimmed,
            FilterTimeFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out value);
        if (!parsed)
        {
            return false;
        }

        dateOnly = !trimmed.Contains(':');
        return true;
    }

    private static (string Name, string? Inline) SplitOption(string arg)
    {
        var separator = arg.IndexOf('=');
        if (separator < 0)
        {
            return (arg, null);
        }

        return (arg[..separator], arg[(separator + 1)..]);
    }

    private static bool TryValue(
        IReadOnlyList<string> args,
        ref int index,
        string? inline,
        string name,
        out string value,
        out string? error)
    {
        if (inline is not null)
        {
            value = inline;
            error = null;
            return true;
        }

        if (index + 1 >= args.Count)
        {
            value = "";
            error = $"{name} に値がありません。";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static bool TryLong(
        IReadOnlyList<string> args,
        ref int index,
        string? inline,
        string name,
        long minimum,
        out long value,
        out string? error)
    {
        if (!TryValue(args, ref index, inline, name, out var text, out error))
        {
            value = 0;
            return false;
        }

        if (!long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value) ||
            value < minimum)
        {
            error = $"{name} の値が不正です: {text}（{minimum} 以上）";
            return false;
        }

        return true;
    }

    /// <summary><c>100MB</c> / <c>1.5GB</c> / <c>1024</c> を受け付ける（1024 進）。</summary>
    public static bool TryParseSize(string text, out long bytes)
    {
        bytes = 0;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var multiplier = 1L;
        foreach (var (suffix, factor) in new (string, long)[]
                 {
                     ("TB", 1024L * 1024 * 1024 * 1024),
                     ("GB", 1024L * 1024 * 1024),
                     ("MB", 1024L * 1024),
                     ("KB", 1024L),
                     ("B", 1L)
                 })
        {
            if (!trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            multiplier = factor;
            trimmed = trimmed[..^suffix.Length].Trim();
            break;
        }

        if (!double.TryParse(
                trimmed,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var number) ||
            number < 0)
        {
            return false;
        }

        var result = number * multiplier;
        if (result > long.MaxValue)
        {
            return false;
        }

        bytes = (long)Math.Round(result);
        return true;
    }
}
