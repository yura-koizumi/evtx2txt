using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Evtx2Txt.Core;
using Evtx2Txt.Readers;

namespace Evtx2Txt.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static int Main(string[] args)
    {
        // リダイレクト時も含めて常に UTF-8 で出力する（日本語 Windows の既定 CP932 で
        // パイプやテストから文字化けしないように）
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
        }

        try
        {
            // CP932 は .NET の既定プロバイダには含まれない
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
        }

        var parsed = ArgumentParser.Parse(args);
        if (parsed.Error is not null || parsed.Options is null)
        {
            Console.Error.WriteLine($"ERROR {Format.ConsoleSafe(parsed.Error)}");
            Console.Error.WriteLine("ヘルプ: evtx2txt --help");
            return Finish(2, null, quiet: false);
        }

        var cli = parsed.Options;

        if (cli.ShowHelp)
        {
            Console.Out.WriteLine(Usage.Text);
            return 0;
        }

        if (cli.ShowVersion)
        {
            Console.Out.WriteLine(Usage.VersionText());
            return 0;
        }

        if (cli.Inputs.Count == 0)
        {
            Console.Out.WriteLine(Usage.Text);
            Console.Out.WriteLine();
            Console.Out.WriteLine(Usage.Examples);
            return Finish(2, cli, cli.Quiet);
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            var outputBase = ResolveOutputBase(cli);
            if (!cli.DryRun)
            {
                outputBase = EnsureWritable(outputBase);
            }

            var conversion = cli.ToConversionOptions(outputBase);
            var log = new ConsoleProgressLog(cli.Quiet);

            if (cli.DryRun)
            {
                return Finish(RunDryRun(cli, conversion), cli, cli.Quiet);
            }

            var runner = new ConversionRunner(new EventReaderFactory(), log);
            var report = runner.Run(cli.Inputs, conversion, cancellation.Token);

            if (cli.Json)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            }
            else
            {
                Summary.Print(report, cli.Quiet);
            }

            return Finish(report.ExitCode, cli, cli.Quiet);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("ERROR 中断されました。");
            return Finish(2, cli, cli.Quiet);
        }
        catch (InputPathException ex)
        {
            foreach (var error in ex.Errors)
            {
                Console.Error.WriteLine(
                    $"ERROR {Format.ConsoleSafe(error.Path)}: {Format.ConsoleSafe(error.Message)}");
            }

            Console.Error.WriteLine("入力パスを確認してください。");
            return Finish(2, cli, cli.Quiet);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"ERROR {Format.ConsoleSafe(ex.Message)}");
            return Finish(2, cli, cli.Quiet);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR 予期しないエラー: {Format.ConsoleSafe(ex.Message)}");
            if (Environment.GetEnvironmentVariable("EVTX2TXT_DEBUG") == "1")
            {
                Console.Error.WriteLine(ex);
            }

            return Finish(2, cli, cli.Quiet);
        }
    }

    private static int RunDryRun(CliOptions cli, ConversionOptions conversion)
    {
        var scan = InputScanner.Scan(cli.Inputs, conversion);
        if (scan.Errors.Count > 0)
        {
            throw new InputPathException(scan.Errors);
        }

        Console.Out.WriteLine($"[ドライラン] 対象 {scan.Files.Count} 件（書き込みません）");
        foreach (var file in scan.Files)
        {
            Console.Out.WriteLine($"  {file.Kind,-4} {Format.Bytes(file.Length),10}  {Format.ConsoleSafe(file.RelativePath)}");
        }

        Console.Out.WriteLine();
        Console.Out.WriteLine(
            $"出力予定: {Format.ConsoleSafe(Path.Combine(conversion.OutputBaseDirectory, "Converted_XmlTxt_<日時>_<pid>"))}");
        Console.Out.WriteLine($"モード: {Format.Mode(cli.Mode)} / ターゲット: {cli.Target.Name} / 索引: {(cli.NoIndex ? "なし" : "あり")}");
        if (conversion.Filter.IsActive)
        {
            Console.Out.WriteLine($"抽出条件: {Format.ConsoleSafe(conversion.Filter.Describe())}（イベントログのみ）");
        }

        return 0;
    }

    private static string ResolveOutputBase(CliOptions cli)
    {
        if (!string.IsNullOrWhiteSpace(cli.OutputBase))
        {
            return Path.GetFullPath(TrimQuotes(cli.OutputBase));
        }

        var first = Path.GetFullPath(TrimQuotes(cli.Inputs[0]));
        if (Directory.Exists(first))
        {
            var parent = Path.GetDirectoryName(first.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(parent) ? first : parent;
        }

        var directory = Path.GetDirectoryName(first);
        return string.IsNullOrEmpty(directory) ? Environment.CurrentDirectory : directory;
    }

    /// <summary>
    /// 出力ベースに書き込めるか確認する。一時コンソール（D&amp;D）ならデスクトップへ
    /// フォールバックし、シェルからなら exit 2 にする（勝手に別の場所へ書かない）。
    /// </summary>
    private static string EnsureWritable(string directory)
    {
        try
        {
            // 出力ベースはデータが 1 件もできたときだけ作る。ここではまだ作らず、
            // 実際に作られる場所（無ければ最も近い既存の親）に書けるかだけを確かめる。
            var probeDirectory = directory;
            while (!Directory.Exists(probeDirectory))
            {
                var parent = Path.GetDirectoryName(
                    probeDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(parent))
                {
                    break;
                }

                probeDirectory = parent;
            }

            if (!Directory.Exists(probeDirectory))
            {
                throw new IOException($"出力先の親フォルダが見つかりません: {directory}");
            }

            var probe = Path.Combine(probeDirectory, $".evtx2txt_write_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (TemporaryConsole.IsTemporaryConsole())
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
                {
                    Console.Error.WriteLine($"WARN 出力先に書き込めないため、デスクトップに出力します: {desktop}");
                    return desktop;
                }
            }

            var example = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(example))
            {
                example = Path.Combine(Path.GetTempPath(), "evtx2txt_out");
            }

            throw new IOException(
                $"出力先に書き込めません: {directory}{Environment.NewLine}" +
                $"--out で書き込み可能なフォルダを指定してください（例: --out \"{example}\"）",
                ex);
        }
    }

    private static string TrimQuotes(string value) => value.Trim().Trim('"');

    private static bool ShouldPause(CliOptions? cli, bool quiet)
    {
        if (cli?.Pause == false)
        {
            return false;
        }

        if (cli?.Pause == true)
        {
            return true;
        }

        if (cli?.Json == true || quiet)
        {
            return false;
        }

        return TemporaryConsole.IsTemporaryConsole();
    }

    private static int Finish(int exitCode, CliOptions? cli, bool quiet)
    {
        if (ShouldPause(cli, quiet))
        {
            TemporaryConsole.Pause();
        }

        return exitCode;
    }
}
