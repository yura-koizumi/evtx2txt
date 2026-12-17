using System.Diagnostics;

namespace Evtx2Txt.Core;

/// <summary>入力パスが見つからない等、変換を始められないエラー（exit 2）。</summary>
public sealed class InputPathException : Exception
{
    public InputPathException(IReadOnlyList<ScanError> errors)
        : base(string.Join("; ", errors.Select(e => $"{e.Path}: {e.Message}")))
    {
        Errors = errors;
    }

    public IReadOnlyList<ScanError> Errors { get; }
}

/// <summary>
/// 変換パイプライン: スキャン → 並列変換（<c>.staging</c>） → バッチ割当 → 配置 → 索引。
///
/// 並列変換の完了順は実行ごとに変わるため、結果は **スキャン順** に並べ直してから
/// バッチへ割り当てる。これが「同じ入力+引数なら batchNN の中身がバイト一致」の土台。
/// </summary>
public sealed class ConversionRunner
{
    private readonly IEventReaderFactory _readers;
    private readonly IProgressLog _log;

    public ConversionRunner(IEventReaderFactory readers, IProgressLog? log = null)
    {
        _readers = readers;
        _log = log ?? NullProgressLog.Instance;
    }

    public ConversionReport Run(
        IReadOnlyList<string> rawInputs,
        ConversionOptions options,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var scan = InputScanner.Scan(rawInputs, options);
        if (scan.Errors.Count > 0)
        {
            throw new InputPathException(scan.Errors);
        }

        var variants = options.Mode switch
        {
            FilterMode.All => new[] { "all" },
            FilterMode.Errors => new[] { "errors" },
            _ => new[] { "all", "errors" }
        };

        if (scan.Files.Count == 0)
        {
            _log.Warn("変換対象のファイルがありません（.evtx / .etl / 指定拡張子のテキスト）。");
            return EmptyReport(options, variants, stopwatch.Elapsed);
        }

        _log.Progress($"対象 {scan.Files.Count} 件 / 並列度 {options.Parallelism} / モード {Format.Mode(options.Mode)}");

        var outputRoot = BuildOutputRoot(options.OutputBaseDirectory);
        var staging = Path.Combine(FindExistingDirectory(options.OutputBaseDirectory), $".evtx2txt_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(staging);
            var outcomes = ConvertAll(scan.Files, variants, staging, options, cancellationToken);

            var globalSkips = outcomes.Where(o => o.GlobalSkip is not null).Select(o => o.GlobalSkip!).ToList();
            var failures = outcomes.Where(o => o.Failure is not null).Select(o => o.Failure!).ToList();

            foreach (var skip in globalSkips)
            {
                _log.Warn($"スキップ: {skip.RelativePath} ({skip.Reason.Code()}) {skip.Describe()}");
            }

            foreach (var failure in failures)
            {
                _log.Error($"失敗: {failure.RelativePath} ({failure.Reason.Code()}) {failure.Message}");
            }

            var variantOutcomes = BuildVariantOutcomes(outcomes, variants, options);
            var succeeded = CountSucceeded(outcomes, variants);
            var skipped = outcomes.Length - failures.Count - succeeded;
            var hasData = variantOutcomes.Any(v => v.Parts.Count > 0);
            var damagedRecords = outcomes.Sum(o => o.DamagedRecords);

            if (hasData)
            {
                Place(
                    outputRoot,
                    staging,
                    variantOutcomes,
                    globalSkips,
                    failures,
                    options,
                    rawInputs,
                    variants.Length > 1,
                    damagedRecords,
                    stopwatch.Elapsed);
            }
            else
            {
                _log.Warn("実データが 1 件も生成されなかったため、出力フォルダは作成しません。");
            }

            var exitCode = failures.Count == 0
                ? 0
                : succeeded + skipped == 0
                    ? 3
                    : 1;

            return new ConversionReport
            {
                OutputRoot = hasData ? outputRoot : null,
                Target = options.Target.Name,
                Mode = Format.Mode(options.Mode),
                Limits = new LimitReport
                {
                    MaxWords = options.MaxWordsPerFile,
                    MaxBytes = options.MaxBytesPerFile,
                    MaxSources = options.MaxSources,
                    MaxBatchWords = options.MaxBatchWords
                },
                Inputs = new InputCountReport
                {
                    Total = outcomes.Length,
                    Succeeded = succeeded,
                    Skipped = skipped,
                    Failed = failures.Count
                },
                GlobalSkips = globalSkips.Select(ToReport).ToList(),
                FailedInputs = failures.Select(ToReport).ToList(),
                Variants = variantOutcomes.Select(v => ToReport(v, options)).ToList(),
                DamagedRecords = damagedRecords,
                ElapsedSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1),
                Filter = ToReport(options.Filter),
                ExitCode = exitCode
            };
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private InputOutcome[] ConvertAll(
        IReadOnlyList<InputFile> files,
        string[] variants,
        string staging,
        ConversionOptions options,
        CancellationToken cancellationToken)
    {
        var outcomes = new InputOutcome[files.Count];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.Parallelism),
            CancellationToken = cancellationToken
        };

        Parallel.For(0, files.Count, parallelOptions, index =>
        {
            var outcome = ConvertOne(files[index], variants, staging, options, cancellationToken);
            outcomes[index] = outcome;

            if (outcome.Failure is null && outcome.GlobalSkip is null)
            {
                _log.Progress($"変換: {files[index].RelativePath}");
            }
        });

        return outcomes;
    }

    private InputOutcome ConvertOne(
        InputFile file,
        string[] variants,
        string staging,
        ConversionOptions options,
        CancellationToken cancellationToken)
    {
        var outcome = new InputOutcome(file);

        if (file.Length == 0)
        {
            outcome.GlobalSkip = Skip(file, SkipReason.SrcEmpty, bytes: 0);
            return outcome;
        }

        return file.Kind switch
        {
            InputKind.Text => ConvertText(file, variants, staging, options, outcome, cancellationToken),
            InputKind.Xlsx => ConvertXlsx(file, variants, staging, options, outcome, cancellationToken),
            _ => ConvertEventLog(file, variants, staging, options, outcome, cancellationToken)
        };
    }

    private InputOutcome ConvertText(
        InputFile file,
        string[] variants,
        string staging,
        ConversionOptions options,
        InputOutcome outcome,
        CancellationToken cancellationToken)
    {
        TextDetection detection;
        try
        {
            detection = TextEncodingDetector.Detect(file.FullPath, file.Length);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // スキャン後に消えた・開けない等もファイル単位の失敗にする（バッチ全体を止めない）
            outcome.Failure = Skip(file, SkipReason.ReadError, file.Length, message: ex.Message);
            return outcome;
        }

        if (detection.Kind == TextDetectionKind.Binary)
        {
            outcome.Failure = Skip(file, SkipReason.EncodeUnknown, file.Length, message: "文字コードを判定できません");
            return outcome;
        }

        if (detection.Kind == TextDetectionKind.Blank)
        {
            outcome.GlobalSkip = Skip(file, SkipReason.SrcBlank, file.Length);
            return outcome;
        }

        // テキスト系は「全件」バリアントにだけ入れる（both で同じ設定を二重に読ませない）。
        // errors 単独モードでは設定ファイルも同梱する（PS 版の ErrorWarning と同じ）。
        var target = variants.Contains("all")
            ? "all"
            : options.ExcludeTextOnErrors
                ? null
                : "errors";

        if (target is null)
        {
            outcome.VariantSkips[variants[0]] = Skip(file, SkipReason.FilteredOut, file.Length);
            return outcome;
        }

        var writer = new SplitWriter(
            Path.Combine(staging, target),
            file.LogicalName,
            options.MaxWordsPerFile,
            options.MaxBytesPerFile);

        try
        {
            using var stream = new FileStream(
                file.FullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 64 * 1024);
            using var reader = new StreamReader(
                stream,
                detection.Encoding!,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 64 * 1024);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteTextLine(line);
            }

            writer.Dispose();
            var parts = FinalizeParts(file, writer, target, "TEXT", detection.EncodingName);
            if (parts.Count == 0)
            {
                // 改行・空白だけだった
                outcome.GlobalSkip = Skip(file, SkipReason.SrcBlank, file.Length);
            }
            else
            {
                outcome.Parts[target] = parts;
            }
        }
        catch (OperationCanceledException)
        {
            writer.Dispose();
            DeleteStaged(staging, target, file.LogicalName);
            throw;
        }
        catch (Exception ex)
        {
            writer.Dispose();
            DeleteStaged(staging, target, file.LogicalName);
            outcome.Parts.Clear();
            outcome.GlobalSkip = null;
            outcome.Failure = Skip(file, SkipReason.ReadError, file.Length, message: ex.Message);
        }

        return outcome;
    }

    private InputOutcome ConvertXlsx(
        InputFile file,
        string[] variants,
        string staging,
        ConversionOptions options,
        InputOutcome outcome,
        CancellationToken cancellationToken)
    {
        // テキスト系と同じく all があれば all にだけ入れる
        var target = variants.Contains("all")
            ? "all"
            : options.ExcludeTextOnErrors
                ? null
                : "errors";

        if (target is null)
        {
            outcome.VariantSkips[variants[0]] = Skip(file, SkipReason.FilteredOut, file.Length);
            return outcome;
        }

        var writer = new SplitWriter(
            Path.Combine(staging, target),
            file.LogicalName,
            options.MaxWordsPerFile,
            options.MaxBytesPerFile);

        try
        {
            foreach (var line in XlsxTextExtractor.ReadLines(file.FullPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteTextLine(line);
            }

            writer.Dispose();
            var parts = FinalizeParts(file, writer, target, "XLSX", null);
            if (parts.Count == 0)
            {
                outcome.Failure = Skip(file, SkipReason.ReadError, file.Length, message: "内容を抽出できませんでした");
            }
            else
            {
                outcome.Parts[target] = parts;
            }
        }
        catch (OperationCanceledException)
        {
            writer.Dispose();
            DeleteStaged(staging, target, file.LogicalName);
            throw;
        }
        catch (Exception ex)
        {
            writer.Dispose();
            DeleteStaged(staging, target, file.LogicalName);
            outcome.Parts.Clear();
            outcome.GlobalSkip = null;
            outcome.Failure = Skip(file, SkipReason.ReadError, file.Length, message: ex.Message);
        }

        return outcome;
    }

    private InputOutcome ConvertEventLog(
        InputFile file,
        string[] variants,
        string staging,
        ConversionOptions options,
        InputOutcome outcome,
        CancellationToken cancellationToken)
    {
        var writers = new Dictionary<string, SplitWriter>(variants.Length);
        foreach (var variant in variants)
        {
            writers[variant] = new SplitWriter(
                Path.Combine(staging, variant),
                file.LogicalName,
                options.MaxWordsPerFile,
                options.MaxBytesPerFile);
        }

        try
        {
            using var reader = _readers.Create(file);
            var filter = options.Filter;
            long total = 0;

            foreach (var item in reader.ReadEvents())
            {
                cancellationToken.ThrowIfCancellationRequested();
                total++;

                // 抽出条件はイベントログのレコードにのみ適用する（テキスト・.xlsx は対象外）
                if (!filter.Matches(item))
                {
                    continue;
                }

                foreach (var (variant, writer) in writers)
                {
                    if (variant == "errors" && !IsAlert(item.Level))
                    {
                        continue;
                    }

                    writer.WriteEvent(item.Xml, item.Level, item.Time, item.EventId, item.Provider);
                }
            }

            outcome.SourceEvents = total;
            outcome.DamagedRecords = reader.DamagedRecords;

            var category = file.Kind == InputKind.Evtx ? "EVTX" : "ETL";
            foreach (var (variant, writer) in writers)
            {
                writer.Dispose();
                var parts = FinalizeParts(file, writer, variant, category, null);
                if (parts.Count > 0)
                {
                    outcome.Parts[variant] = parts;
                }
                else if (total == 0)
                {
                    outcome.GlobalSkip = Skip(file, SkipReason.NoEvents, file.Length, sourceEvents: 0);
                }
                else
                {
                    outcome.VariantSkips[variant] = Skip(
                        file,
                        SkipReason.FilteredOut,
                        file.Length,
                        sourceEvents: total);
                }
            }
        }
        catch (OperationCanceledException)
        {
            DisposeAll(writers);
            foreach (var variant in variants)
            {
                DeleteStaged(staging, variant, file.LogicalName);
            }

            throw;
        }
        catch (Exception ex)
        {
            DisposeAll(writers);
            foreach (var variant in variants)
            {
                DeleteStaged(staging, variant, file.LogicalName);
            }

            outcome.Parts.Clear();
            outcome.VariantSkips.Clear();
            outcome.GlobalSkip = null;
            outcome.Failure = Skip(file, SkipReason.ReadError, file.Length, outcome.SourceEvents, ex.Message);
        }

        return outcome;
    }

    private static List<VariantOutcome> BuildVariantOutcomes(
        IReadOnlyList<InputOutcome> outcomes,
        IReadOnlyList<string> variants,
        ConversionOptions options)
    {
        var results = new List<VariantOutcome>(variants.Count);

        foreach (var name in variants)
        {
            var variant = new VariantOutcome { Name = name };
            foreach (var outcome in outcomes)
            {
                if (outcome.Parts.TryGetValue(name, out var parts))
                {
                    variant.Parts.AddRange(parts);
                }

                if (outcome.VariantSkips.TryGetValue(name, out var skip))
                {
                    variant.SkippedInputs.Add(skip);
                }
            }

            variant.Batches.AddRange(
                BatchPlanner.Plan(variant.Parts, options.DataFilesPerBatch, options.MaxBatchWords));
            results.Add(variant);
        }

        return results;
    }

    private static int CountSucceeded(IReadOnlyList<InputOutcome> outcomes, IReadOnlyList<string> variants)
    {
        var count = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.Failure is not null || outcome.GlobalSkip is not null)
            {
                continue;
            }

            if (variants.Any(outcome.Parts.ContainsKey))
            {
                count++;
            }
        }

        return count;
    }

    private static void Place(
        string outputRoot,
        string staging,
        IReadOnlyList<VariantOutcome> variants,
        IReadOnlyList<SkipRecord> globalSkips,
        IReadOnlyList<SkipRecord> failures,
        ConversionOptions options,
        IReadOnlyList<string> inputPaths,
        bool multipleVariants,
        long damagedRecords,
        TimeSpan elapsed)
    {
        Directory.CreateDirectory(outputRoot);

        foreach (var variant in variants)
        {
            variant.RootPath = multipleVariants
                ? Path.Combine(outputRoot, variant.Name)
                : outputRoot;

            if (variant.Parts.Count == 0)
            {
                continue;
            }

            Directory.CreateDirectory(variant.RootPath);

            foreach (var batch in variant.Batches)
            {
                var batchDirectory = Path.Combine(variant.RootPath, batch.DirectoryName);
                Directory.CreateDirectory(batchDirectory);

                foreach (var part in batch.Parts)
                {
                    var destination = Path.Combine(batchDirectory, part.FileName);
                    File.Move(Path.Combine(staging, variant.Name, part.FileName), destination);
                    part.RelativePath = $"{batch.DirectoryName}/{part.FileName}";
                }

                if (!options.NoIndex)
                {
                    IndexWriter.WriteBatch(
                        Path.Combine(batchDirectory, "00_INDEX.txt"),
                        variant,
                        batch,
                        globalSkips,
                        failures,
                        options);
                }
            }

            if (!options.NoIndex)
            {
                variant.IndexPath = Path.Combine(variant.RootPath, "00_INDEX.txt");
                IndexWriter.WriteVariant(variant.IndexPath, variant, globalSkips, failures, options);
            }
        }

        if (!options.NoIndex && multipleVariants)
        {
            IndexWriter.WriteRoot(
                Path.Combine(outputRoot, "00_INDEX.txt"),
                outputRoot,
                inputPaths,
                variants,
                globalSkips,
                failures,
                options,
                damagedRecords,
                elapsed);
        }
    }

    private static ConversionReport EmptyReport(
        ConversionOptions options,
        IReadOnlyList<string> variants,
        TimeSpan elapsed) =>
        new()
        {
            OutputRoot = null,
            Target = options.Target.Name,
            Mode = Format.Mode(options.Mode),
            Limits = new LimitReport
            {
                MaxWords = options.MaxWordsPerFile,
                MaxBytes = options.MaxBytesPerFile,
                MaxSources = options.MaxSources,
                MaxBatchWords = options.MaxBatchWords
            },
            Inputs = new InputCountReport(),
            GlobalSkips = [],
            FailedInputs = [],
            Variants = variants.Select(v => new VariantReport
            {
                Name = v,
                Path = null,
                IndexPath = null,
                GeneratedDataFiles = 0,
                SkippedInputs = [],
                Events = new EventCountReport(),
                Batches = []
            }).ToList(),
            DamagedRecords = 0,
            ElapsedSeconds = Math.Round(elapsed.TotalSeconds, 1),
            Filter = ToReport(options.Filter),
            ExitCode = 0
        };

    private static VariantReport ToReport(VariantOutcome variant, ConversionOptions options) =>
        new()
        {
            Name = variant.Name,
            Path = variant.Parts.Count > 0 ? variant.RootPath : null,
            IndexPath = variant.IndexPath,
            GeneratedDataFiles = variant.Parts.Count,
            SkippedInputs = variant.SkippedInputs.Select(ToReport).ToList(),
            Events = new EventCountReport
            {
                Total = variant.Events,
                Critical = variant.Critical,
                Error = variant.Error,
                Warning = variant.Warning,
                Other = variant.Other
            },
            Batches = variant.Batches.Select(batch => new BatchReport
            {
                Dir = batch.DirectoryName,
                Path = Path.Combine(variant.RootPath, batch.DirectoryName),
                IndexPath = options.NoIndex ? null : Path.Combine(variant.RootPath, batch.DirectoryName, "00_INDEX.txt"),
                DataFiles = batch.Parts.Count,
                Words = batch.Words,
                ClosedBy = batch.ClosedBy
            }).ToList()
        };

    private static EventFilterReport? ToReport(EventFilter filter) =>
        !filter.IsActive
            ? null
            : new EventFilterReport
            {
                FromUtc = filter.FromUtc,
                ToUtc = filter.ToUtc,
                EventIds = filter.EventIds is { Count: > 0 } ids ? ids.Order().ToList() : [],
                Providers = filter.Providers is { Count: > 0 } providers
                    ? providers.Order(StringComparer.OrdinalIgnoreCase).ToList()
                    : []
            };

    private static SkipReport ToReport(SkipRecord skip) =>
        new()
        {
            Path = skip.FullPath ?? skip.RelativePath,
            Reason = skip.Reason.Code(),
            Bytes = skip.Bytes,
            SourceEvents = skip.SourceEvents,
            Message = skip.Message
        };

    private static SkipRecord Skip(
        InputFile file,
        SkipReason reason,
        long? bytes = null,
        long? sourceEvents = null,
        string? message = null) =>
        new(file.RelativePath, Path.GetFileName(file.FullPath), reason, bytes, sourceEvents, message)
        {
            FullPath = file.FullPath
        };

    private static List<PartStats> FinalizeParts(
        InputFile file,
        SplitWriter writer,
        string variant,
        string category,
        string? encodingName)
    {
        var parts = writer.Parts.ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            part.Variant = variant;
            part.Category = category;
            part.SourceName = Path.GetFileName(file.FullPath);
            part.SourceExtension = file.Extension.TrimStart('.').ToLowerInvariant();
            part.EncodingName = encodingName;
            part.PartIndex = i + 1;
            part.PartCount = parts.Count;
        }

        return parts;
    }

    private static bool IsAlert(int? level) => level is 1 or 2 or 3;

    private static void DisposeAll(Dictionary<string, SplitWriter> writers)
    {
        foreach (var writer in writers.Values)
        {
            try
            {
                writer.Dispose();
            }
            catch (IOException)
            {
                // 破棄対象なので書き込み失敗は無視する
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void DeleteStaged(string staging, string variant, string baseName)
    {
        var directory = Path.Combine(staging, variant);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (IsStagedFileName(Path.GetFileName(path), baseName))
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>
    /// その入力が書いたステージングファイル名か（<c>baseName.txt</c> または
    /// <c>baseName_partNNN.txt</c>）。論理名の接頭辞が同じ別入力のファイルを消さないよう厳密に判定する。
    /// </summary>
    private static bool IsStagedFileName(string fileName, string baseName)
    {
        if (fileName.Equals(baseName + ".txt", StringComparison.Ordinal))
        {
            return true;
        }

        var prefix = baseName + "_part";
        const string suffix = ".txt";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
            !fileName.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        var digitsLength = fileName.Length - prefix.Length - suffix.Length;
        if (digitsLength < 3)
        {
            return false;
        }

        for (var i = prefix.Length; i < prefix.Length + digitsLength; i++)
        {
            if (!char.IsAsciiDigit(fileName[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// ステージングは出力ベースと同じボリュームに置く必要がある。出力ベースがまだ
    /// 存在しなければ、作らずに最も近い既存の親を使う（実データが 0 件のときに
    /// 出力ベースごと作ってしまわないため）。
    /// </summary>
    private static string FindExistingDirectory(string directory)
    {
        var current = directory;
        while (!Directory.Exists(current))
        {
            var parent = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            current = parent;
        }

        if (!Directory.Exists(current))
        {
            Directory.CreateDirectory(current);
        }

        return current;
    }

    private static string BuildOutputRoot(string baseDirectory)
    {
        var name = $"Converted_XmlTxt_{DateTime.Now:yyyyMMdd_HHmmss}_{Environment.ProcessId}";
        var candidate = Path.Combine(baseDirectory, name);
        var suffix = 2;
        while (Directory.Exists(candidate) || File.Exists(candidate))
        {
            candidate = Path.Combine(baseDirectory, $"{name}_{suffix}");
            suffix++;
        }

        return candidate;
    }

    private static void TryDeleteDirectory(string directory)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private sealed class InputOutcome(InputFile file)
    {
        public InputFile File { get; } = file;

        /// <summary>バリアント名 → 生成パート。</summary>
        public Dictionary<string, List<PartStats>> Parts { get; } = new(StringComparer.Ordinal);

        /// <summary>バリアント固有のスキップ（FILTERED_OUT）。</summary>
        public Dictionary<string, SkipRecord> VariantSkips { get; } = new(StringComparer.Ordinal);

        /// <summary>全バリアント共通のスキップ（空・0 件）。</summary>
        public SkipRecord? GlobalSkip { get; set; }

        public SkipRecord? Failure { get; set; }

        public long SourceEvents { get; set; }

        public int DamagedRecords { get; set; }
    }
}
