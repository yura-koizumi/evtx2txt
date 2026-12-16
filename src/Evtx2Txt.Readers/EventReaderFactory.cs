using Evtx2Txt.Core;

namespace Evtx2Txt.Readers;

/// <summary>入力種別に応じた <see cref="IEventReader" /> の生成。</summary>
public sealed class EventReaderFactory : IEventReaderFactory
{
    public IEventReader Create(InputFile file) => file.Kind switch
    {
        InputKind.Evtx => new EvtxEventReader(file.FullPath),
        InputKind.Etl => new EtlEventReader(file.FullPath),
        _ => throw new ArgumentException($"イベントログではありません: {file.FullPath}", nameof(file))
    };
}
