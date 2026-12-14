using System.Runtime.InteropServices;

namespace AgentsToTabs.Core.Terminal;

public sealed record ProcessEntry(int Pid, int ParentPid, string Exe);

public static class ProcessTable
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);

    public static List<ProcessEntry>? Snapshot()
    {
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return null;
        try
        {
            var list = new List<ProcessEntry>();
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return null;
            do list.Add(new ProcessEntry((int)e.th32ProcessID, (int)e.th32ParentProcessID, e.szExeFile ?? ""));
            while (Process32NextW(snap, ref e));
            return list;
        }
        finally { CloseHandle(snap); }
    }

    public static int? ForeignClaudeCount(IReadOnlyCollection<int> ownedRoots, IReadOnlyList<ProcessEntry>? table)
    {
        if (table is null) return null;
        var byPid = table.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        bool Owned(ProcessEntry p)
        {
            var seen = new HashSet<int>();
            for (var cur = p; cur is not null && seen.Add(cur.Pid); cur = byPid.GetValueOrDefault(cur.ParentPid))
                if (ownedRoots.Contains(cur.Pid)) return true;
            return false;
        }
        return table.Count(p => p.Exe.Equals("claude.exe", StringComparison.OrdinalIgnoreCase) && !Owned(p));
    }
}
