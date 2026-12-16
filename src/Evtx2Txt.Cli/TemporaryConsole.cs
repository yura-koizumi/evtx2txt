using System.Runtime.InteropServices;

namespace Evtx2Txt.Cli;

/// <summary>
/// エクスプローラーからの D&amp;D／ダブルクリックで起動された「一時コンソール」かの判定。
///
/// 通常のシェルから起動された場合まで Enter 待ちにしないよう、単なる
/// <c>Console.IsInputRedirected</c> ではなく、そのコンソールにアタッチしているプロセス数を
/// 見る（エクスプローラー起動なら自分 1 個だけ）。Windows 以外では常に false。
/// </summary>
public static class TemporaryConsole
{
    private const uint Th32csSnapProcess = 0x00000002;

    public static bool IsTemporaryConsole()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            return false;
        }

        try
        {
            var buffer = new uint[2];
            var count = GetConsoleProcessList(buffer, (uint)buffer.Length);
            if (count == 1)
            {
                return true;
            }

            return ParentIsExplorer();
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool ParentIsExplorer()
    {
        var self = (uint)Environment.ProcessId;
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return false;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return false;
            }

            var parents = new Dictionary<uint, uint>();
            var names = new Dictionary<uint, string>();
            do
            {
                parents[entry.ProcessId] = entry.ParentProcessId;
                names[entry.ProcessId] = entry.ExeFile ?? "";
            }
            while (Process32Next(snapshot, ref entry));

            if (!parents.TryGetValue(self, out var parent))
            {
                return false;
            }

            return names.TryGetValue(parent, out var name) &&
                   name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    public static void Pause()
    {
        try
        {
            Console.Error.WriteLine();
            Console.Error.Write("Enter キーを押すと終了します...");
            Console.ReadLine();
        }
        catch (IOException)
        {
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }
}
