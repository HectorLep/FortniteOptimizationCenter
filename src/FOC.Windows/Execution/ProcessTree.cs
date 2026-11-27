using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FOC.Windows.Execution;

/// <summary>
/// Relación padre → hijos de los procesos en ejecución (CreateToolhelp32Snapshot, solo lectura). Se usa antes de
/// un cierre forzado para saber si el árbol de una app contiene algún proceso protegido.
/// </summary>
internal sealed class ProcessTree
{
    private readonly Dictionary<int, List<int>> _children = [];

    public static ProcessTree Snapshot()
    {
        var t = new ProcessTree();
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /*TH32CS_SNAPPROCESS*/, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return t;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return t;
            do
            {
                int pid = (int)e.th32ProcessID, ppid = (int)e.th32ParentProcessID;
                if (pid == ppid || pid <= 4) continue;
                if (!t._children.TryGetValue(ppid, out var l)) t._children[ppid] = l = [];
                l.Add(pid);
            } while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return t;
    }

    /// <summary>
    /// Descendientes de <paramref name="roots"/> (sin incluirlos). Un PID de padre reutilizado no cuenta: el hijo tiene
    /// que haber arrancado después que su padre (cuando se puede comprobar).
    /// </summary>
    public IReadOnlyList<int> Descendants(IReadOnlySet<int> roots)
    {
        var seen = new HashSet<int>(roots);
        var result = new List<int>();
        var queue = new Queue<int>(roots);
        while (queue.Count > 0)
        {
            int parent = queue.Dequeue();
            if (!_children.TryGetValue(parent, out var kids)) continue;
            var parentStart = StartOf(parent);
            foreach (var c in kids)
            {
                if (!seen.Add(c)) continue;
                if (parentStart is { } ps && StartOf(c) is { } cs && cs < ps) continue;
                result.Add(c);
                queue.Enqueue(c);
            }
        }
        return result;
    }

    private static DateTime? StartOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
