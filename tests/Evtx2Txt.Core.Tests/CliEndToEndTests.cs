using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class CliEndToEndTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-cli-tests",
        Guid.NewGuid().ToString("N"));

    public CliEndToEndTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Version_prints_version_and_exits_zero()
    {
        var result = Run("--version");

        result.ExitCode.ShouldBe(0);
        result.StdOut.ShouldContain("evtx2txt ");
    }

    [Fact]
    public void No_arguments_shows_usage_and_exits_two()
    {
        var result = Run();

        result.ExitCode.ShouldBe(2);
        result.StdOut.ShouldContain("使い方:");
        result.StdOut.ShouldContain("evtx2txt C:\\Logs\\System.evtx");
    }

    [Fact]
    public void Unknown_option_exits_two()
    {
        var result = Run("in.evtx", "--wat");

        result.ExitCode.ShouldBe(2);
        result.StdErr.ShouldContain("不明なオプションです: --wat");
    }

    [Fact]
    public void Missing_input_path_exits_two_with_next_step()
    {
        var result = Run(Path.Combine(_directory, "missing.evtx"), "--no-pause");

        result.ExitCode.ShouldBe(2);
        result.StdErr.ShouldContain("入力パスを確認してください");
    }

    [Fact]
    public void Reserved_generic_target_exits_two()
    {
        var result = Run("in.evtx", "--target", "generic", "--no-pause");

        result.ExitCode.ShouldBe(2);
        result.StdErr.ShouldContain("予約名");
    }

    [Fact]
    public void Dry_run_lists_files_without_writing()
    {
        var input = CreateTextFile("policy.ini", "key=value");

        var result = Run(input, "--dry-run", "--no-pause");

        result.ExitCode.ShouldBe(0);
        result.StdOut.ShouldContain("[ドライラン] 対象 1 件");
        result.StdOut.ShouldContain("policy.ini");
        Directory.EnumerateFileSystemEntries(_directory, "*Converted_XmlTxt*", SearchOption.AllDirectories)
            .ShouldBeEmpty();
    }

    [Fact]
    public void Empty_input_is_skipped_with_exit_zero_and_json_contract()
    {
        var empty = Path.Combine(_directory, "zero.evtx");
        File.WriteAllBytes(empty, []);
        var output = Path.Combine(_directory, "out");

        var result = Run(empty, "--out", output, "--json", "--no-pause");

        result.ExitCode.ShouldBe(0);
        using var json = JsonDocument.Parse(result.StdOut);
        var root = json.RootElement;
        root.GetProperty("outputRoot").ValueKind.ShouldBe(JsonValueKind.Null);
        var inputs = root.GetProperty("inputs");
        inputs.GetProperty("total").GetInt32().ShouldBe(1);
        inputs.GetProperty("skipped").GetInt32().ShouldBe(1);
        inputs.GetProperty("failed").GetInt32().ShouldBe(0);
        inputs.GetProperty("total").GetInt32().ShouldBe(
            inputs.GetProperty("succeeded").GetInt32() +
            inputs.GetProperty("skipped").GetInt32() +
            inputs.GetProperty("failed").GetInt32());
        root.GetProperty("globalSkips")[0].GetProperty("reason").GetString().ShouldBe("SRC_EMPTY");
        Directory.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public void Invalid_filter_time_exits_two()
    {
        var result = Run("in.evtx", "--from", "not-a-date", "--no-pause");

        result.ExitCode.ShouldBe(2);
        result.StdErr.ShouldContain("--from");
    }

    [Fact]
    public void Help_lists_event_filter_options()
    {
        var result = Run("--help");

        result.ExitCode.ShouldBe(0);
        result.StdOut.ShouldContain("--from");
        result.StdOut.ShouldContain("--to");
        result.StdOut.ShouldContain("--event-id");
        result.StdOut.ShouldContain("--provider");
    }

    [Fact]
    public void Filter_options_are_reported_in_json_and_do_not_exclude_text()
    {
        var input = CreateTextFile("policy.ini", "key=value");
        var output = Path.Combine(_directory, "out");

        var result = Run(
            input,
            "--out", output,
            "--from", "2026-12-01",
            "--to", "2026-12-17",
            "--event-id", "4624,4625",
            "--provider", "Sec",
            "--json",
            "--no-pause");

        result.ExitCode.ShouldBe(0);
        using var json = JsonDocument.Parse(result.StdOut);
        var root = json.RootElement;
        root.GetProperty("inputs").GetProperty("succeeded").GetInt32().ShouldBe(1);
        root.GetProperty("outputRoot").ValueKind.ShouldBe(JsonValueKind.String);
        var filter = root.GetProperty("filter");
        filter.GetProperty("fromUtc").GetDateTimeOffset()
            .ShouldBe(DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        filter.GetProperty("toUtc").GetDateTimeOffset()
            .ShouldBe(DateTimeOffset.Parse("2026-12-17T23:59:59.9999999Z"));
        filter.GetProperty("eventIds").EnumerateArray().Select(e => e.GetInt32())
            .ShouldBe([4624, 4625]);
        filter.GetProperty("providers").EnumerateArray().Select(e => e.GetString())
            .ShouldBe(["Sec"]);
    }

    [Fact]
    public void Both_mode_with_text_only_writes_all_variant_and_valid_counts()
    {
        var input = CreateTextFile("policy.ini", "key=value");
        var output = Path.Combine(_directory, "out");

        var result = Run(input, "--out", output, "--mode", "both", "--json", "--no-pause");

        result.ExitCode.ShouldBe(0);
        using var json = JsonDocument.Parse(result.StdOut);
        var root = json.RootElement;
        var inputs = root.GetProperty("inputs");
        inputs.GetProperty("total").GetInt32().ShouldBe(1);
        inputs.GetProperty("succeeded").GetInt32().ShouldBe(1);
        inputs.GetProperty("skipped").GetInt32().ShouldBe(0);
        inputs.GetProperty("failed").GetInt32().ShouldBe(0);

        var variants = root.GetProperty("variants");
        variants.GetArrayLength().ShouldBe(2);
        variants[0].GetProperty("name").GetString().ShouldBe("all");
        variants[0].GetProperty("generatedDataFiles").GetInt32().ShouldBe(1);
        variants[1].GetProperty("name").GetString().ShouldBe("errors");
        variants[1].GetProperty("generatedDataFiles").GetInt32().ShouldBe(0);
        variants[1].GetProperty("path").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void Cli_runs_are_deterministic_for_batch_contents()
    {
        var input = CreateTextFile("policy.ini", "key=value\r\n設定=有効");
        var out1 = Path.Combine(_directory, "out1");
        var out2 = Path.Combine(_directory, "out2");

        Run(input, "--out", out1, "--mode", "both", "--json", "--no-pause").ExitCode.ShouldBe(0);
        Run(input, "--out", out2, "--mode", "both", "--json", "--no-pause").ExitCode.ShouldBe(0);

        var root1 = Directory.GetDirectories(out1).Single();
        var root2 = Directory.GetDirectories(out2).Single();
        var hashes1 = HashBatchFiles(root1);
        var hashes2 = HashBatchFiles(root2);

        hashes1.Count.ShouldBeGreaterThan(0);
        hashes2.ShouldBe(hashes1, ignoreOrder: false);

        foreach (var index in Directory.GetFiles(root1, "00_INDEX.txt", SearchOption.AllDirectories))
        {
            if (Path.GetDirectoryName(index) == root1)
            {
                // ルート索引だけは人間向けで実行日時・絶対パスを含む
                continue;
            }

            var content = File.ReadAllText(index, Encoding.UTF8);
            content.ShouldNotContain("生成日時");
            content.ShouldNotContain(_directory);
        }

        var allIndex = Path.Combine(root1, "all", "batch01", "00_INDEX.txt");
        File.ReadAllText(allIndex, Encoding.UTF8).ShouldContain("policy_ini.txt");
    }

    private static List<string> HashBatchFiles(string root)
    {
        var list = new List<string>();
        foreach (var batch in Directory.GetDirectories(root, "batch*", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            foreach (var file in Directory.GetFiles(batch).OrderBy(p => p, StringComparer.Ordinal))
            {
                var bytes = File.ReadAllBytes(file);
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                list.Add($"{relative} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
            }
        }

        return list;
    }

    private string CreateTextFile(string name, string content)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static CliResult Run(params string[] args)
    {
        var baseDirectory = AppContext.BaseDirectory;
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var exeName = OperatingSystem.IsWindows() ? "evtx2txt.exe" : "evtx2txt";
        var exePath = Path.Combine(baseDirectory, exeName);
        if (File.Exists(exePath))
        {
            startInfo.FileName = exePath;
        }
        else
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            startInfo.ArgumentList.Add(Path.Combine(baseDirectory, "evtx2txt.dll"));
        }

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit(60_000).ShouldBeTrue("CLI process timed out");
        return new CliResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed record CliResult(int ExitCode, string StdOut, string StdErr);
}
