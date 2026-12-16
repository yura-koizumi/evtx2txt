namespace Evtx2Txt.Core;

/// <summary>進捗・警告・エラーの出力先。CLI が実装する。</summary>
public interface IProgressLog
{
    /// <summary>進捗（<c>--quiet</c> で抑制される）。</summary>
    void Progress(string message);

    /// <summary>警告（<c>--quiet</c> でも残す）。</summary>
    void Warn(string message);

    /// <summary>エラー（<c>--quiet</c> でも残す）。</summary>
    void Error(string message);
}

public sealed class NullProgressLog : IProgressLog
{
    public static NullProgressLog Instance { get; } = new();

    public void Progress(string message)
    {
    }

    public void Warn(string message)
    {
    }

    public void Error(string message)
    {
    }
}
