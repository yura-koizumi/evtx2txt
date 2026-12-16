// Support shims for the vendored evtx parser.
//
// Upstream (https://github.com/EricZimmerman/evtx) depends on Force.Crc32, Serilog,
// ServiceStack.Text, YamlDotNet, FluentValidation. Only the CRC and the log calls are
// needed by the parser core, so they are replaced here and the rest of the upstream
// dependencies are not shipped. See THIRD-PARTY-NOTICES.txt.
using System;
using System.Diagnostics;

namespace evtx;

/// <summary>CRC-32 (IEEE 802.3, the variant used by the evtx format).</summary>
internal static class Crc32
{
    private static readonly uint[] Table = CreateTable();

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }

    public static uint Compute(byte[] buffer, int offset, int count)
    {
        return Append(0, buffer, offset, count);
    }

    /// <summary>Continues a CRC: <paramref name="crc" /> is a value returned by this class.</summary>
    public static uint Append(uint crc, byte[] buffer, int offset, int count)
    {
        var c = crc ^ 0xFFFFFFFFu;
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            c = Table[(c ^ buffer[i]) & 0xFF] ^ (c >> 8);
        }

        return c ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// Replaces Serilog. The parser uses structured templates ({Name}); this sink ignores the
/// arguments and only reports the template at trace level. Nothing is surfaced to the user:
/// damaged records are reported through <see cref="EventLog.ErrorRecords" /> instead.
/// </summary>
internal static class Log
{
    public static void Verbose(string template, params object[] args)
    {
    }

    public static void Debug(string template, params object[] args)
    {
    }

    public static void Information(string template, params object[] args)
    {
    }

    public static void Warning(string template, params object[] args)
    {
        Trace.WriteLine(template);
    }

    public static void Error(string template, params object[] args)
    {
        Trace.WriteLine(template);
    }

    public static void Error(Exception exception, string template, params object[] args)
    {
        Trace.WriteLine($"{template} {exception.Message}");
    }

    public static void Fatal(string template, params object[] args)
    {
        Trace.WriteLine(template);
    }

    public static void Fatal(Exception exception, string template, params object[] args)
    {
        Trace.WriteLine($"{template} {exception.Message}");
    }
}
