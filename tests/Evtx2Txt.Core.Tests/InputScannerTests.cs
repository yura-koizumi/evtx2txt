using System.Text;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class InputScannerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-tests",
        Guid.NewGuid().ToString("N"));

    private readonly ConversionOptions _options = new()
    {
        Target = TargetProfile.Notebook,
        OutputBaseDirectory = Path.GetTempPath()
    };

    [Fact]
    public void Collects_evtx_etl_and_configured_text_extensions()
    {
        Directory.CreateDirectory(_directory);
        Touch("A.evtx");
        Touch("B.etl");
        Touch("C.xml");
        Touch("D.reg");
        Touch("ignored.bin");

        var result = InputScanner.Scan([_directory], _options);

        result.Files.Select(f => Path.GetFileName(f.FullPath))
            .ShouldBe(["A.evtx", "B.etl", "C.xml", "D.reg"], ignoreOrder: true);
    }

    [Fact]
    public void Common_config_data_and_script_extensions_are_default_targets()
    {
        Directory.CreateDirectory(_directory);
        string[] accepted =
        [
            ".conf", ".config", ".properties", ".json", ".jsonc", ".yaml", ".yml", ".toml",
            ".log", ".tsv", ".sql", ".ps1", ".psm1", ".psd1", ".py", ".bat", ".cmd",
            ".sh", ".bash", ".vbs", ".xlsx"
        ];
        string[] ignored = [".txt", ".md", ".csv", ".env", ".bin", ".pdf", ".docx", ".png"];
        foreach (var extension in accepted.Concat(ignored))
        {
            Touch("sample" + extension);
        }

        var result = InputScanner.Scan([_directory], _options);

        result.Errors.ShouldBeEmpty();
        result.Files.Select(f => f.Extension.ToLowerInvariant())
            .ShouldBe(accepted, ignoreOrder: true);
        result.Files.Single(f => f.Extension == ".xlsx").Kind.ShouldBe(InputKind.Xlsx);
        result.Files.Where(f => f.Extension != ".xlsx").ShouldAllBe(f => f.Kind == InputKind.Text);
    }

    [Fact]
    public void Previous_output_folders_are_excluded()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Converted_XmlTxt_20260101_000000"));
        Touch("A.evtx");
        Touch(Path.Combine("Converted_XmlTxt_20260101_000000", "Old.evtx"));
        Touch(Path.Combine("NotAnOutput_20260101_000000", "Keep.evtx"));

        var result = InputScanner.Scan([_directory], _options);

        result.Files.Select(f => Path.GetFileName(f.FullPath))
            .ShouldBe(["A.evtx", "Keep.evtx"], ignoreOrder: true);
    }

    [Fact]
    public void Force_reconvert_includes_previous_outputs()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Converted_XmlTxt_20260101_000000"));
        Touch(Path.Combine("Converted_XmlTxt_20260101_000000", "Old.evtx"));

        var options = _options with { ForceReconvert = true };

        InputScanner.Scan([_directory], options).Files.ShouldHaveSingleItem();
    }

    [Fact]
    public void No_recurse_stays_in_the_top_folder()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "sub"));
        Touch("Top.evtx");
        Touch(Path.Combine("sub", "Nested.evtx"));

        var options = _options with { Recurse = false };

        InputScanner.Scan([_directory], options).Files.Select(f => Path.GetFileName(f.FullPath))
            .ShouldBe(["Top.evtx"]);
    }

    [Fact]
    public void Hidden_files_are_skipped_on_request()
    {
        Touch("Visible.evtx");
        if (OperatingSystem.IsWindows())
        {
            var hidden = Touch("Hidden.evtx");
            File.SetAttributes(hidden, FileAttributes.Hidden);
        }
        else
        {
            // Unix ではドットで始まるファイルが隠しファイル
            Touch(".Hidden.evtx");
        }

        var options = _options with { SkipHidden = true };

        InputScanner.Scan([_directory], options).Files.Select(f => Path.GetFileName(f.FullPath))
            .ShouldBe(["Visible.evtx"]);
    }

    [Fact]
    public void Logical_names_are_unique_for_same_file_names()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "a"));
        Directory.CreateDirectory(Path.Combine(_directory, "b"));
        Touch(Path.Combine("a", "System.evtx"));
        Touch(Path.Combine("b", "System.evtx"));

        var files = InputScanner.Scan([_directory], _options).Files;

        files.Count.ShouldBe(2);
        files.Select(f => f.LogicalName).Distinct().Count().ShouldBe(2);
        files.ShouldAllBe(f => f.LogicalName.StartsWith("a_System_evtx") || f.LogicalName.StartsWith("b_System_evtx"));
    }

    [Fact]
    public void Multiple_roots_include_the_root_name_in_paths()
    {
        var first = Path.Combine(_directory, "serverA");
        var second = Path.Combine(_directory, "serverB");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        Touch(Path.Combine("serverA", "System.evtx"));
        Touch(Path.Combine("serverB", "System.evtx"));

        var files = InputScanner.Scan([first, second], _options).Files;

        files.Select(f => f.RelativePath).ShouldBe(["serverA/System.evtx", "serverB/System.evtx"]);
    }

    [Fact]
    public void Missing_input_path_is_reported()
    {
        var result = InputScanner.Scan([Path.Combine(_directory, "missing")], _options);

        result.Errors.ShouldHaveSingleItem();
        result.Files.ShouldBeEmpty();
    }

    [Fact]
    public void Text_files_are_excluded_in_errors_mode_when_requested()
    {
        Directory.CreateDirectory(_directory);
        Touch("A.evtx");
        Touch("B.ini");

        var options = _options with { Mode = FilterMode.Errors, ExcludeTextOnErrors = true };

        InputScanner.Scan([_directory], options).Files.ShouldHaveSingleItem()
            .Kind.ShouldBe(InputKind.Evtx);
    }

    [Fact]
    public void Files_are_sorted_case_insensitively_with_ordinal_tiebreak()
    {
        Directory.CreateDirectory(_directory);
        Touch("b.evtx");
        Touch("A.evtx");
        Touch("C.evtx");

        var names = InputScanner.Scan([_directory], _options).Files
            .Select(f => Path.GetFileName(f.FullPath))
            .ToList();

        names.ShouldBe(["A.evtx", "b.evtx", "C.evtx"]);
    }

    [Fact]
    public void Output_directory_inside_the_input_tree_is_not_scanned()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "sub"));
        Directory.CreateDirectory(Path.Combine(_directory, "out"));
        Touch("Keep.evtx");
        Touch(Path.Combine("sub", "Nested.evtx"));
        Touch(Path.Combine("out", "Old.evtx"));

        var options = _options with { OutputBaseDirectory = Path.Combine(_directory, "out") };

        var files = InputScanner.Scan([_directory], options).Files;

        files.Select(f => Path.GetFileName(f.FullPath)).ShouldBe(["Keep.evtx", "Nested.evtx"], ignoreOrder: true);
    }

    [Fact]
    public void Output_base_equal_to_or_above_the_input_root_does_not_exclude_inputs()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "input"));
        Directory.CreateDirectory(Path.Combine(_directory, "out"));
        Touch(Path.Combine("input", "Keep.evtx"));

        var input = Path.Combine(_directory, "input");
        var sameFolder = InputScanner.Scan([input], _options with { OutputBaseDirectory = input });
        var parentFolder = InputScanner.Scan([input], _options with { OutputBaseDirectory = _directory });

        sameFolder.Files.ShouldHaveSingleItem();
        parentFolder.Files.ShouldHaveSingleItem();
    }

    [Fact]
    public void Staging_directories_are_never_scanned_even_with_force_reconvert()
    {
        Touch("Keep.evtx");
        Touch(Path.Combine(".evtx2txt_abc123", "Leak.evtx"));

        var files = InputScanner.Scan([_directory], _options with { ForceReconvert = true }).Files;

        files.ShouldHaveSingleItem();
        Path.GetFileName(files[0].FullPath).ShouldBe("Keep.evtx");
    }

    private string Touch(string relativePath)
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[1]);
        return path;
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
}
