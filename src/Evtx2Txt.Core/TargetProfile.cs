namespace Evtx2Txt.Core;

/// <summary>AI ノートブック製品ごとの上限。</summary>
public sealed record TargetProfile(
    string Name,
    int MaxSources,
    long MaxWordsPerFile,
    long MaxBytesPerFile,
    long MaxBatchWords)
{
    /// <summary>Gemini Notebook (GWS 100 Plus) と Copilot Notebooks の厳しい方に合わせた既定。</summary>
    public static TargetProfile Notebook { get; } = new("notebook", 100, 400_000, 100L * 1024 * 1024, 20_000_000);

    /// <summary>Gemini Notebook (GWS 100 Plus)。ソース 100。</summary>
    public static TargetProfile Gemini { get; } = new("gemini", 100, 400_000, 100L * 1024 * 1024, 20_000_000);

    /// <summary>Copilot Notebooks (M365 Enterprise)。ソース 300。</summary>
    public static TargetProfile Copilot { get; } = new("copilot", 300, 400_000, 100L * 1024 * 1024, 20_000_000);

    public static IReadOnlyList<TargetProfile> All { get; } = [Notebook, Gemini, Copilot];

    public static bool TryParse(string? value, out TargetProfile profile)
    {
        profile = Notebook;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Name, value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                profile = candidate;
                return true;
            }
        }

        return false;
    }
}
