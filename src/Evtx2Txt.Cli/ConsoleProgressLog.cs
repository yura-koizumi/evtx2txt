using Evtx2Txt.Core;

namespace Evtx2Txt.Cli;

/// <summary>stderr への進捗出力。<c>--quiet</c> は進捗だけを止め、警告・エラーは残す。</summary>
public sealed class ConsoleProgressLog : IProgressLog
{
    private readonly object _gate = new();
    private readonly bool _quiet;

    public ConsoleProgressLog(bool quiet)
    {
        _quiet = quiet;
    }

    public void Progress(string message)
    {
        if (_quiet)
        {
            return;
        }

        Write("INFO", message);
    }

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        lock (_gate)
        {
            Console.Error.WriteLine($"{level} {Format.ConsoleSafe(message)}");
        }
    }
}
