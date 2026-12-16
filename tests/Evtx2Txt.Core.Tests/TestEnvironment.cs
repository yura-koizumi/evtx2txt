using System.Runtime.CompilerServices;
using System.Text;

namespace Evtx2Txt.Core.Tests;

/// <summary>テストプロセス起動時に CP932 プロバイダを登録する（Windows 以外では既定で未登録）。</summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}
