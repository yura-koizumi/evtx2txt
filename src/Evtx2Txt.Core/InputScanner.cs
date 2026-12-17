namespace Evtx2Txt.Core;

public sealed record ScanError(string Path, string Message);

public sealed class ScanResult
{
    public List<InputFile> Files { get; } = [];
    public List<ScanError> Errors { get; } = [];
}

/// <summary>
/// 入力パスの解決。
///
/// 並列変換の前に、対象の列挙・並び順・論理名の確定をすべて逐次で行う。
/// ここが決定論の起点になる（同じ入力なら同じ名前・同じ順序）。
/// </summary>
public static class InputScanner
{
    public static ScanResult Scan(IReadOnlyList<string> rawInputs, ConversionOptions options)
    {
        var result = new ScanResult();
        var resolved = new List<(string FullPath, bool IsDirectory, string Name)>();
        var seenInputs = new HashSet<string>(PathComparer);

        foreach (var raw in rawInputs)
        {
            var cleaned = raw.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            var full = Path.GetFullPath(cleaned);
            if (Directory.Exists(full))
            {
                if (seenInputs.Add(full))
                {
                    resolved.Add((full, true, new DirectoryInfo(full).Name));
                }
            }
            else if (File.Exists(full))
            {
                if (seenInputs.Add(full))
                {
                    resolved.Add((full, false, Path.GetFileName(full)));
                }
            }
            else
            {
                result.Errors.Add(new ScanError(cleaned, "指定されたパスが見つかりません"));
            }
        }

        if (resolved.Count == 0)
        {
            return result;
        }

        var multiRoot = resolved.Count > 1;
        var seenFiles = new HashSet<string>(PathComparer);
        var candidates = new List<(InputFile File, string SortKey)>();

        foreach (var (full, isDirectory, name) in resolved)
        {
            if (!isDirectory)
            {
                AddCandidate(full, name, full, seenFiles, candidates, options);
                continue;
            }

            var root = Path.GetFullPath(full).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // 出力先が入力フォルダの内側にある場合、その配下は走査しない（自己取り込み防止）
            var excludedOutput = ResolveExcludedOutput(options.OutputBaseDirectory, root);
            var enumeration = new EnumerationOptions
            {
                RecurseSubdirectories = options.Recurse,
                IgnoreInaccessible = true,
                // シンボリックリンク・ジャンクションをたどらない（入力ルート外の
                // 読み取りや循環による無限走査を防ぐ）。明示指定された単一ファイルは対象。
                AttributesToSkip = FileAttributes.ReparsePoint |
                    (options.SkipHidden ? FileAttributes.Hidden | FileAttributes.System : 0),
                MatchCasing = MatchCasing.CaseInsensitive
            };

            foreach (var path in Directory.EnumerateFiles(root, "*", enumeration))
            {
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!options.ForceReconvert && IsPreviousOutput(path))
                {
                    continue;
                }

                if (IsStagingPath(relative) ||
                    (excludedOutput is not null && IsInside(path, excludedOutput)))
                {
                    continue;
                }

                var sortKey = multiRoot ? $"{name}/{relative}" : relative;
                AddCandidate(path, sortKey, path, seenFiles, candidates, options);
            }
        }

        candidates.Sort((a, b) =>
        {
            var byKey = string.Compare(a.SortKey, b.SortKey, StringComparison.OrdinalIgnoreCase);
            return byKey != 0 ? byKey : string.Compare(a.SortKey, b.SortKey, StringComparison.Ordinal);
        });

        // 論理名の確定（衝突は連番）
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, _) in candidates)
        {
            var logical = BuildLogicalName(file);
            var unique = logical;
            var suffix = 2;
            while (!used.Add(unique))
            {
                unique = $"{logical}_{suffix}";
                suffix++;
            }

            file.LogicalName = unique;
            result.Files.Add(file);
        }

        return result;
    }

    private static void AddCandidate(
        string fullPath,
        string relativePath,
        string sortKey,
        HashSet<string> seen,
        List<(InputFile, string)> sink,
        ConversionOptions options)
    {
        var extension = Path.GetExtension(fullPath);
        if (string.IsNullOrEmpty(extension))
        {
            return;
        }

        InputKind kind;
        if (extension.Equals(".evtx", StringComparison.OrdinalIgnoreCase))
        {
            kind = InputKind.Evtx;
        }
        else if (extension.Equals(".etl", StringComparison.OrdinalIgnoreCase))
        {
            kind = InputKind.Etl;
        }
        else if (options.TextExtensions.Contains(extension))
        {
            if (options.ExcludeTextOnErrors && options.Mode == FilterMode.Errors)
            {
                return;
            }

            kind = extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
                ? InputKind.Xlsx
                : InputKind.Text;
        }
        else
        {
            return;
        }

        if (!seen.Add(fullPath))
        {
            return;
        }

        var info = new FileInfo(fullPath);
        sink.Add((new InputFile(
            fullPath,
            relativePath,
            kind,
            info.Length,
            info.Name[..^extension.Length],
            extension), sortKey));
    }

    private static bool IsPreviousOutput(string path)
    {
        var normalized = path.Replace('\\', '/');
        var index = normalized.IndexOf("/Converted_XmlTxt_", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return false;
        }

        // Converted_XmlTxt_<8桁>_<6桁> のみを除外する（部分一致の誤爆を避ける）
        var rest = normalized[(index + "/Converted_XmlTxt_".Length)..];
        var separator = rest.IndexOf('/');
        var segment = separator < 0 ? rest : rest[..separator];
        return segment.Length >= 15 &&
               segment[..8].All(char.IsAsciiDigit) &&
               segment[8] == '_' &&
               segment.AsSpan(9, 6).ToArray().All(char.IsAsciiDigit);
    }

    private static string BuildLogicalName(InputFile file)
    {
        var withoutExtension = file.RelativePath;
        var lastDot = withoutExtension.LastIndexOf('.');
        if (lastDot > 0)
        {
            withoutExtension = withoutExtension[..lastDot];
        }

        var tag = file.Kind switch
        {
            InputKind.Evtx => "evtx",
            InputKind.Etl => "etl",
            InputKind.Xlsx => "xlsx",
            _ => file.Extension.TrimStart('.').ToLowerInvariant()
        };

        var raw = $"{withoutExtension}_{tag}";
        var chars = raw.Select(c => c switch
        {
            '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' => '_',
            var ch when char.IsControl(ch) => '_',
            var ch => ch
        }).ToArray();

        var cleaned = new string(chars).Trim(' ', '.', '_');
        if (cleaned.Length == 0)
        {
            cleaned = "log_" + tag;
        }

        return cleaned.Length <= 120 ? cleaned : cleaned[..120];
    }

    /// <summary>作業用ステージング（<c>.evtx2txt_&lt;guid&gt;</c>）配下は常に走査しない。</summary>
    private static bool IsStagingPath(string relativePath)
    {
        foreach (var segment in relativePath.Split('/'))
        {
            if (segment.StartsWith(".evtx2txt_", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>出力ベースが入力ルートの内側にあるときだけ、そのパスを返す。</summary>
    private static string? ResolveExcludedOutput(string? outputBaseDirectory, string root)
    {
        if (string.IsNullOrWhiteSpace(outputBaseDirectory))
        {
            return null;
        }

        string outputBase;
        try
        {
            outputBase = Path.GetFullPath(outputBaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (outputBase.Equals(root, PathComparison) || !IsInside(outputBase, root))
        {
            return null;
        }

        return outputBase;
    }

    private static bool IsInside(string candidate, string directory)
    {
        var relative = Path.GetRelativePath(directory, Path.GetFullPath(candidate));
        return relative.Length > 0 &&
               relative != "." &&
               relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relative.StartsWith("../", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
