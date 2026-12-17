using System.Text;
using Evtx2Txt.Core;
using Evtx2Txt.Readers;
using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class ReaderSafetyTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "evtx2txt-reader-tests",
        Guid.NewGuid().ToString("N"));

    public ReaderSafetyTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Invalid_evtx_is_reported_as_read_error_without_aborting_other_files()
    {
        var input = Path.Combine(_directory, "in");
        var output = Path.Combine(_directory, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(input, "Broken.evtx"), new byte[512]);
        File.WriteAllText(Path.Combine(input, "Good.ini"), "key=value", new UTF8Encoding(false));

        var report = new ConversionRunner(new EventReaderFactory()).Run([input], new ConversionOptions
        {
            Target = TargetProfile.Notebook,
            OutputBaseDirectory = output,
            Mode = FilterMode.All,
            Parallelism = 1
        });

        report.Inputs.Total.ShouldBe(2);
        report.Inputs.Failed.ShouldBe(1);
        report.Inputs.Succeeded.ShouldBe(1);
        report.FailedInputs.ShouldHaveSingleItem().Reason.ShouldBe("READ_ERROR");
        report.ExitCode.ShouldBe(1);
        File.Exists(Path.Combine(report.OutputRoot!, "batch01", "Good_ini.txt")).ShouldBeTrue();
    }

    [Fact]
    public void Truncated_evtx_with_valid_signature_is_reported_as_read_error()
    {
        var input = Path.Combine(_directory, "in");
        var output = Path.Combine(_directory, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var truncated = new byte[100];
        Encoding.ASCII.GetBytes("ElfFile\0").CopyTo(truncated, 0);
        File.WriteAllBytes(Path.Combine(input, "Truncated.evtx"), truncated);

        var report = new ConversionRunner(new EventReaderFactory()).Run([input], new ConversionOptions
        {
            Target = TargetProfile.Notebook,
            OutputBaseDirectory = output,
            Mode = FilterMode.All,
            Parallelism = 1
        });

        report.Inputs.Failed.ShouldBe(1);
        report.FailedInputs.ShouldHaveSingleItem().Reason.ShouldBe("READ_ERROR");
        report.OutputRoot.ShouldBeNull();
        report.ExitCode.ShouldBe(3);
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
