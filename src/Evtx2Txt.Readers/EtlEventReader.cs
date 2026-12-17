using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

using Evtx2Txt.Core;

namespace Evtx2Txt.Readers;

/// <summary>
/// イベントトレースログ (.etl) の読み取り。
///
/// Windows 標準の <c>tracerpt.exe</c> に XML へデコードさせ、その XML をストリーミングで
/// 読み直す。ネイティブ DLL を同梱せず、単一 exe の配布要件を保てる。
/// </summary>
public sealed partial class EtlEventReader : IEventReader
{
    private readonly string _path;
    private readonly string _tempXml;
    private bool _started;
    private bool _finished;

    public EtlEventReader(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(".etl の読み取りは Windows のみ対応しています（tracerpt.exe を使用）");
        }

        _path = path;
        _tempXml = Path.Combine(Path.GetTempPath(), $"evtx2txt_etl_{Guid.NewGuid():N}.xml");
    }

    public int DamagedRecords { get; private set; }

    public IEnumerable<EventItem> ReadEvents()
    {
        DecodeToXml();
        _started = true;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CheckCharacters = false,
            IgnoreWhitespace = true,
            MaxCharactersFromEntities = 1024 * 1024
        };

        using var stream = new FileStream(_tempXml, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(stream, settings);
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Event")
            {
                // ReadOuterXml は呼び出し後に次のノードへ進む
                var xml = reader.ReadOuterXml();
                yield return ParseEvent(xml);
            }
            else
            {
                reader.Read();
            }
        }

        _finished = true;
        TryDeleteTemp();
    }

    private void DecodeToXml()
    {
        var tracerpt = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "tracerpt.exe");
        if (!File.Exists(tracerpt))
        {
            throw new IOException($"tracerpt.exe が見つかりません: {tracerpt}");
        }

        var psi = new ProcessStartInfo
        {
            // PATH 上の同名 exe を起動しないよう、システムフォルダの絶対パスを使う
            FileName = tracerpt,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(_path);
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(_tempXml);
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("XML");
        psi.ArgumentList.Add("-y");

        using var process = Process.Start(psi)
            ?? throw new IOException("tracerpt.exe を起動できませんでした");

        // 標準出力を読まずに待つとパイプが詰まってデッドロックする
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdout, stderr);

        if (!File.Exists(_tempXml))
        {
            var detail = $"{stdout.Result} {stderr.Result}".Trim();
            detail = WhitespaceRun().Replace(detail, " ");
            throw new IOException($"tracerpt.exe が XML を生成できませんでした (ExitCode={process.ExitCode}): {detail}");
        }
    }

    private EventItem ParseEvent(string xml)
    {
        int? level = null;
        DateTimeOffset? time = null;
        var eventId = 0;
        string? provider = null;

        var system = SystemBlock().Match(xml);
        var scope = system.Success ? system.Groups[1].Value : xml;

        var levelMatch = LevelValue().Match(scope);
        if (levelMatch.Success)
        {
            var raw = levelMatch.Groups[1].Value.Trim();
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                {
                    level = hex;
                }
            }
            else if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
            {
                level = dec;
            }
        }

        var timeMatch = TimeCreated().Match(scope);
        if (timeMatch.Success)
        {
            // 小数 9 桁を 7 桁へ（DateTimeOffset の精度に合わせる）
            var normalized = FractionDigits().Replace(timeMatch.Groups[1].Value, "$1");
            if (DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                time = parsed;
            }
        }

        var idMatch = EventIdValue().Match(scope);
        if (idMatch.Success)
        {
            int.TryParse(idMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out eventId);
        }

        var providerMatch = ProviderName().Match(scope);
        if (providerMatch.Success)
        {
            provider = providerMatch.Groups[1].Value;
        }

        return new EventItem(xml, level, time, eventId, provider, null);
    }

    private void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(_tempXml))
            {
                File.Delete(_tempXml);
            }
        }
        catch (IOException)
        {
            // 一時ファイルが残っても変換結果には影響しない
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        // 途中で止められた場合も一時ファイルを残さない（列挙完了後は削除済み）
        _ = _started;
        _ = _finished;
        TryDeleteTemp();
    }

    [GeneratedRegex(@"<System\b[^>]*>([\s\S]*?)</System>", RegexOptions.CultureInvariant)]
    private static partial Regex SystemBlock();

    [GeneratedRegex(@"<Level\b[^>]*>\s*(0x[0-9a-fA-F]+|\d+)\s*</Level>", RegexOptions.CultureInvariant)]
    private static partial Regex LevelValue();

    [GeneratedRegex(@"<TimeCreated\b[^>]*\bSystemTime=[""']([^""']+)[""']", RegexOptions.CultureInvariant)]
    private static partial Regex TimeCreated();

    [GeneratedRegex(@"(\.\d{7})\d+", RegexOptions.CultureInvariant)]
    private static partial Regex FractionDigits();

    [GeneratedRegex(@"<EventID\b[^>]*>\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex EventIdValue();

    [GeneratedRegex(@"<Provider\b[^>]*\bName=[""']([^""']*)[""']", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderName();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRun();
}
