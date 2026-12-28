// Splits a process's private memory (Task Manager's Memory column) by owner: each DLL's private pages, mapped files, and private allocations by size.
// Build: & "<Visual Studio>\MSBuild\Current\Bin\Roslyn\csc.exe" /platform:x64 /out:WsMap.exe WsMap.cs
// Usage: WsMap.exe <process id> [lines, default 40]
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

static class WsMap
{
    [StructLayout(LayoutKind.Sequential)] struct MBI { public IntPtr Base, AllocBase; public uint AllocProtect; public IntPtr Size; public uint State, Protect, Type; }
    [DllImport("kernel32")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32")] static extern IntPtr VirtualQueryEx(IntPtr p, IntPtr at, out MBI m, IntPtr size);
    [DllImport("psapi", SetLastError = true)] static extern bool QueryWorkingSet(IntPtr p, IntPtr buffer, int size);
    [DllImport("psapi", CharSet = CharSet.Unicode)] static extern int GetMappedFileName(IntPtr p, IntPtr at, StringBuilder s, int n);

    static void Main(string[] args)
    {
        var p = OpenProcess(0x0400 | 0x0010, false, int.Parse(args[0])); // query information, read memory
        int n = 1 << 22; var buf = Marshal.AllocHGlobal(n * 8); var mbi = new IntPtr(Marshal.SizeOf(typeof(MBI)));
        if (!QueryWorkingSet(p, buf, n * 8)) { Console.WriteLine("QueryWorkingSet failed: " + Marshal.GetLastWin32Error()); return; }
        long count = Marshal.ReadInt64(buf); var priv = new List<long>();
        for (long i = 0; i < count; i++) { long e = Marshal.ReadInt64(buf, (int)(8 + i * 8)); if ((e & 0x100) == 0) priv.Add(e & ~0xFFFL); } // bit 8: shared
        priv.Sort();
        var groups = new Dictionary<string, long>(); MBI m; long end = 0; string key = "";
        foreach (var a in priv)
        {
            if (a >= end)
            {
                VirtualQueryEx(p, new IntPtr(a), out m, mbi); end = (long)m.Base + (long)m.Size;
                if (m.Type == 0x1000000 || m.Type == 0x40000) // image, mapped file
                {
                    var s = new StringBuilder(512); GetMappedFileName(p, new IntPtr(a), s, 512);
                    key = (m.Type == 0x1000000 ? "dll  " : "map  ") + System.IO.Path.GetFileName(s.ToString());
                }
                else
                {
                    long total = 0; MBI r; var at = m.AllocBase; // the whole allocation, to tell the GC heap and big buffers apart
                    while (VirtualQueryEx(p, at, out r, mbi) != IntPtr.Zero && r.AllocBase == m.AllocBase) { total += (long)r.Size; at = new IntPtr((long)r.Base + (long)r.Size); }
                    key = "priv " + ((long)m.AllocBase).ToString("X12") + " (" + total / 1024 + " KB reserved)";
                }
            }
            long v; groups.TryGetValue(key, out v); groups[key] = v + 4096;
        }
        Console.WriteLine("private working set " + priv.Count * 4 + " KB");
        foreach (var g in groups.OrderByDescending(x => x.Value).Take(args.Length > 1 ? int.Parse(args[1]) : 40)) Console.WriteLine((g.Value / 1024).ToString().PadLeft(8) + " KB  " + g.Key);
        Console.WriteLine("by kind: " + string.Join(", ", groups.GroupBy(x => x.Key.Substring(0, 4)).Select(x => x.Key + " " + x.Sum(y => y.Value) / 1024 + " KB")));
    }
}
