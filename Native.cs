using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MCHub
{
    public class App1 { public string Name, Path; public bool Open; } // an app to pick from

    static class Native
    {
        public static readonly IntPtr Tag = new IntPtr(0x4D3930);       // marks input this app sends, so it never reacts to itself

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int size; public uint time; }
        [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
        /// <summary>Seconds since the last key press or mouse input anywhere in this session.</summary>
        public static int IdleSeconds { get { var i = new LASTINPUTINFO { size = Marshal.SizeOf(typeof(LASTINPUTINFO)) }; return GetLastInputInfo(ref i) ? (int)((uint)Environment.TickCount - i.time) / 1000 : 0; } }
        public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        public delegate void WinEventProc(IntPtr h, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy, data; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] public struct UNION { [FieldOffset(0)] public MOUSEINPUT m; [FieldOffset(0)] public KEYBDINPUT k; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public UNION u; }
        [StructLayout(LayoutKind.Sequential)] public struct MSLL { public int x, y; public int data; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] public struct KBDLL { public int vk, scan, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] public struct RID { public ushort page, usage; public uint flags; public IntPtr hwnd; }
        [StructLayout(LayoutKind.Sequential)] public struct DEVINFO { public int size; public Guid cls; public int inst; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)] public struct DEVIF { public int size; public Guid cls; public int flags; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)] public struct PROPKEY { public Guid fmt; public int pid; public PROPKEY(string g, int p) { fmt = new Guid(g); pid = p; } }

        [DllImport("user32", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32")] public static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
        [DllImport("user32")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string n);
        [DllImport("user32", SetLastError = true)] public static extern bool RegisterRawInputDevices(RID[] r, uint n, int size);
        [DllImport("user32")] public static extern int GetRawInputData(IntPtr h, uint cmd, byte[] data, ref int size, int header);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetRawInputDeviceInfo(IntPtr h, uint cmd, StringBuilder s, ref int size);
        [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
        [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32")] public static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
        [DllImport("user32", SetLastError = true)] public static extern bool SystemParametersInfo(uint a, uint b, IntPtr p, uint f);
        [DllImport("kernel32")] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, uint f, StringBuilder s, ref int n);
        [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm")] static extern uint timeEndPeriod(uint ms);
        [DllImport("hid")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("setupapi", CharSet = CharSet.Unicode)] public static extern IntPtr SetupDiGetClassDevs(IntPtr g, string en, IntPtr h, uint f);
        [DllImport("setupapi", CharSet = CharSet.Unicode)] public static extern IntPtr SetupDiGetClassDevs(ref Guid g, string en, IntPtr h, uint f);
        [DllImport("setupapi")] public static extern bool SetupDiEnumDeviceInfo(IntPtr s, int i, ref DEVINFO d);
        [DllImport("setupapi")] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref DEVIF o);
        [DllImport("setupapi", CharSet = CharSet.Unicode)] public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref DEVIF d, IntPtr buf, int size, IntPtr need, IntPtr info);
        [DllImport("setupapi", CharSet = CharSet.Unicode)] public static extern bool SetupDiGetDeviceProperty(IntPtr s, ref DEVINFO d, ref PROPKEY k, out int type, byte[] buf, int size, out int need, int flags);
        [DllImport("setupapi")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string p, uint a, uint share, IntPtr sec, uint disp, uint f, IntPtr t);

        // ---- staying light ----
        [StructLayout(LayoutKind.Sequential)] struct THROTTLING { public int version, mask, state; }
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern bool SetProcessInformation(IntPtr p, int kind, ref THROTTLING t, int size);
        [DllImport("kernel32")] static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);
        /// <summary>Windows ticks its clock every 15.6 ms; while any app asks for 1 ms, the whole PC ticks faster and uses more power. So macros and shortcuts
        /// ask only while they time their keys, and Windows 11, which ignores the request from an app with no visible window, is told to keep it for M Hub.</summary>
        public static void KeepTimerPrecision() { var t = new THROTTLING { version = 1, mask = 4 }; try { SetProcessInformation(GetCurrentProcess(), 4, ref t, 12); } catch (EntryPointNotFoundException) { } } // 4: ignore timer resolution; before Windows 8 there is nothing to keep
        public static void Precise(bool on) { if (on) timeBeginPeriod(1); else timeEndPeriod(1); }
        /// <summary>Hands everything M Hub isn't using back to Windows: the window's leftovers, and pages that only start-up needed. Whatever is needed again comes back on its own.</summary>
        public static void Trim()
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        // ---- sending input ----
        static readonly HashSet<int> Extended = new HashSet<int> { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5 };
        static bool IsExtended(int vk) => Extended.Contains(vk) || (vk >= 0xA6 && vk <= 0xB7);
        static void Send(params INPUT[] i) => SendInput((uint)i.Length, i, Marshal.SizeOf(typeof(INPUT)));
        static INPUT K(int vk, int scan, uint f) => new INPUT { type = 1, u = new UNION { k = new KEYBDINPUT { vk = (ushort)vk, scan = (ushort)scan, flags = f, extra = Tag } } };
        static INPUT M(uint f, int data) => new INPUT { type = 0, u = new UNION { m = new MOUSEINPUT { flags = f, data = data, extra = Tag } } };

        // Scan codes go along with virtual keys because many games only read scan codes.
        public static void Key(int vk, bool down) => Send(K(vk, (int)MapVirtualKey((uint)vk, 0), (IsExtended(vk) ? 1u : 0u) | (down ? 0u : 2u)));
        public static void Button(int b, bool down)
        {
            switch (b)
            {
                case 1: Send(M(down ? 2u : 4u, 0)); break;
                case 2: Send(M(down ? 8u : 0x10u, 0)); break;
                case 3: Send(M(down ? 0x20u : 0x40u, 0)); break;
                case 4: case 5: Send(M(down ? 0x80u : 0x100u, b - 3)); break;
            }
        }
        public static void Wheel(int delta, bool horizontal) => Send(M(horizontal ? 0x1000u : 0x800u, delta));
        public static void Type(string s)
        {
            foreach (char c in s.Replace("\r\n", "\n"))
                if (c == '\n') { Key(0x0D, true); Key(0x0D, false); } else Send(K(0, c, 4), K(0, c, 6));
        }

        // ---- pointer speed ----
        static int lastSpeed;
        public static int WindowsPointerSpeed => int.TryParse(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Mouse", "MouseSensitivity", "10") as string, out var v) ? Math.Max(1, Math.Min(20, v)) : 10;
        // Not written to the user's profile, so Windows' own setting always comes back at the next sign-in.
        // Windows' "activate a window by hovering over it with the mouse" (X-Mouse). Windows keeps these settings; M Hub only reads and changes them.
        [DllImport("user32")] static extern bool SystemParametersInfo(uint a, uint b, out int v, uint f);
        static int Spi(uint get) => SystemParametersInfo(get, 0, out int v, 0) ? v : 0;
        static void Spi(uint set, int v) => SystemParametersInfo(set, 0, new IntPtr(v), 3); // 3: save it and tell open apps
        public static bool HoverActivate { get => Spi(0x1000) != 0; set => Spi(0x1001, value ? 1 : 0); }
        public static bool HoverRaise { get => Spi(0x100C) != 0; set => Spi(0x100D, value ? 1 : 0); }
        public static int HoverDelay { get => Spi(0x2002); set => Spi(0x2003, value); } // milliseconds

        public static void SetPointerSpeed(int v)
        {
            if (v == lastSpeed || (lastSpeed == 0 && v == WindowsPointerSpeed)) return;
            lastSpeed = v; SystemParametersInfo(0x71, 0, new IntPtr(v), 0);
        }

        // ---- foreground app ----
        public static string ProcessPath(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out int pid); var path = PathOf(pid);
            if (path != null && path.EndsWith("\\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) // Store apps live in a child window
                EnumChildWindows(hwnd, (h, _) => { GetWindowThreadProcessId(h, out int c); if (c != pid && PathOf(c) is string p) { path = p; return false; } return true; }, IntPtr.Zero);
            return path;
        }
        // Passing through these is not "using another app": the taskbar, Start, search, Alt+Tab, the volume and notification panels, the lock screen.
        static readonly HashSet<string> Shell = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "SearchUI.exe", "ShellExperienceHost.exe", "ShellHost.exe", "TextInputHost.exe", "LockApp.exe", "LogonUI.exe" };
        static readonly HashSet<string> Folders = new HashSet<string> { "CabinetWClass", "ExploreWClass", "Progman", "WorkerW" }; // Explorer's real windows: folders and the desktop
        /// <summary>The app a window belongs to, or null when the window is only part of Windows itself. starting = a Store app that has not drawn its window yet.</summary>
        public static string FrontApp(IntPtr hwnd, out bool starting)
        {
            starting = false; GetWindowThreadProcessId(hwnd, out int pid); var p = ProcessPath(hwnd);
            if (p == null) try { using var x = System.Diagnostics.Process.GetProcessById(pid); p = x.ProcessName + ".exe"; } catch (ArgumentException) { return null; } // a protected game hides its folder, not its name
            var n = Path.GetFileName(p); if (n.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) { starting = true; return null; }
            return Shell.Contains(n) || (n.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && !Folders.Contains(ClassOf(hwnd))) ? null : p;
        }
        /// <summary>The desktop behind the icons, which Windows' hover activation passes over.</summary>
        public static bool IsDesktop(IntPtr h) => ClassOf(h) is "Progman" or "WorkerW" && string.Equals(Path.GetFileName(ProcessPath(h)), "explorer.exe", StringComparison.OrdinalIgnoreCase);
        /// <summary>Makes a window the active one, as a click on it would. Windows lets only the app that gave the last input do this, so an empty
        /// mouse input goes first: it moves and clicks nothing. An open menu still keeps its place.</summary>
        public static void Activate(IntPtr h) { Send(M(0, 0)); SetForegroundWindow(h); }
        public static bool ButtonDown => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0; // left, right, middle
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
        [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32")] public static extern IntPtr GetAncestor(IntPtr h, int flags);
        [DllImport("user32")] public static extern IntPtr GetShellWindow();
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] static extern short GetAsyncKeyState(int vk);
        static string ClassOf(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, s.Capacity); return s.ToString(); }
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);

        /// <summary>Open apps first, then everything in the Start menu. Takes about a second, so call it in the background.</summary>
        public static List<App1> Apps()
        {
            var r = new List<App1>(); int own = System.Diagnostics.Process.GetCurrentProcess().Id;
            void Add(string name, string path, bool open) { if (!r.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase) || (Config.SameApp(a.Path, path) && !(Path.IsPathRooted(path) && Path.IsPathRooted(a.Path))))) r.Add(new App1 { Name = name, Path = path, Open = open }); }
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out int pid); if (pid == own || !IsWindowVisible(h) || GetWindowTextLength(h) == 0 || (DwmGetWindowAttribute(h, 14, out int hidden, 4) == 0 && hidden != 0)) return true;
                if (FrontApp(h, out var _) is string p && ClassOf(h) != "Progman") Add(AppName(p), p, true); return true;
            }, IntPtr.Zero);
            r = r.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); int open = r.Count;
            try
            {
                var shell = Activator.CreateInstance(System.Type.GetTypeFromProgID("WScript.Shell")); object Get(object o, string n, System.Reflection.BindingFlags f, params object[] a) => o.GetType().InvokeMember(n, f, null, o, a);
                const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod, read = System.Reflection.BindingFlags.GetProperty;
                foreach (var root in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs }) foreach (var f in Links(Environment.GetFolderPath(root)))
                    try
                    {
                        var l = Get(shell, "CreateShortcut", call, f); var target = (string)Get(l, "TargetPath", read); var args = (string)Get(l, "Arguments", read); var name = Path.GetFileNameWithoutExtension(f); if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        int at = args.IndexOf("--processStart ", StringComparison.OrdinalIgnoreCase); if (at >= 0) target = args.Substring(at + 15).Trim().Split(' ')[0].Trim('"'); // Discord and others start through an updater
                        else if (!File.Exists(target) || target.IndexOf(@"\Windows\Installer\", StringComparison.OrdinalIgnoreCase) >= 0 || target.EndsWith("_proxy.exe", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(target) + "|" + name, "unins|deinstall", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                        Add(name, target, false);
                    }
                    catch (Exception x) when (x is System.Reflection.TargetInvocationException || x is COMException || x is ArgumentException) { } // a broken shortcut
            }
            catch (Exception x) when (x is COMException || x is ArgumentNullException || x is IOException || x is UnauthorizedAccessException) { } // no Start menu to read; open apps and Browse still work
            return r.Take(open).Concat(r.Skip(open).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
        }
        static IEnumerable<string> Links(string dir)
        {
            string[] files = { }, dirs = { }; try { files = Directory.GetFiles(dir, "*.lnk"); dirs = Directory.GetDirectories(dir); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException) { }
            return files.Concat(dirs.SelectMany(Links));
        }
        public static string AppName(string path)
        {
            try { var n = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); if (!string.IsNullOrEmpty(n)) return n; } catch (Exception x) when (x is IOException || x is ArgumentException) { }
            return Path.GetFileNameWithoutExtension(path);
        }
        static string PathOf(int pid)
        {
            var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null;
            try { var s = new StringBuilder(1024); int n = s.Capacity; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : null; } finally { CloseHandle(h); }
        }

        // ---- device lookup ----
        /// <summary>Every HID interface that is present, such as \\?\hid#{...}_dev_vid&amp;010738_pid&amp;1715...&amp;col02#...</summary>
        public static List<string> HidPaths()
        {
            var r = new List<string>(); HidD_GetHidGuid(out var g); var set = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x12); var buf = Marshal.AllocHGlobal(2048);
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new DEVIF { size = Marshal.SizeOf(typeof(DEVIF)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) return r;
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref d, buf, 2048, IntPtr.Zero, IntPtr.Zero)) r.Add(Marshal.PtrToStringUni(buf + 4));
                }
            }
            finally { Marshal.FreeHGlobal(buf); SetupDiDestroyDeviceInfoList(set); }
        }
        public static string VendorChannelPath(Device d) => d.VendorChannel == "" ? null : HidPaths().FirstOrDefault(p => d.Matches(p) && p.IndexOf(d.VendorChannel, StringComparison.OrdinalIgnoreCase) > 0);

        static PROPKEY Friendly = new PROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14), Battery = new PROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2), Connected = new PROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        /// <summary>Connection and battery as Windows reports them. Battery is -1 when unknown.</summary>
        public static (bool connected, int battery) MouseStatus(Device dev, IList<string> paths)
        {
            if (dev.BluetoothName == "") return (paths.Any(dev.Matches), -1);
            var set = SetupDiGetClassDevs(IntPtr.Zero, "BTHLE", IntPtr.Zero, 6); var b = new byte[512];
            try
            {
                var d = new DEVINFO { size = Marshal.SizeOf(typeof(DEVINFO)) };
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
                {
                    if (!SetupDiGetDeviceProperty(set, ref d, ref Friendly, out _, b, b.Length, out int n, 0) || !Encoding.Unicode.GetString(b, 0, n).Contains(dev.BluetoothName)) continue;
                    bool on = SetupDiGetDeviceProperty(set, ref d, ref Connected, out _, b, b.Length, out _, 0) && b[0] != 0;
                    int bat = SetupDiGetDeviceProperty(set, ref d, ref Battery, out _, b, b.Length, out _, 0) ? b[0] : -1;
                    return (on, bat);
                }
                return (paths.Any(dev.Matches), -1);
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        // ---------- app icons ----------
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, out IntPtr icon, out uint id, uint count, uint flags);
        [DllImport("user32")] static extern bool DestroyIcon(IntPtr h);
        /// <summary>Finds an installed app by its file name and returns its 64 px icon, or null.</summary>
        public static System.Windows.Media.ImageSource AppIcon(string exe)
        {
            var name = System.IO.Path.GetFileName(exe); var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string Reg(Microsoft.Win32.RegistryKey root, string key) { using var k = root.OpenSubKey(key); return k?.GetValue("") as string; }
            string Running() { foreach (var p in System.Diagnostics.Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(name))) using (p) return p.MainModule.FileName; return null; }
            string Exe(string command) { if (command == null) return null; command = command.Trim(); return command.StartsWith("\"") ? command.Split('"')[1] : command.Substring(0, command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4); }
            const string paths = @"Software\Microsoft\Windows\CurrentVersion\App Paths\";
            foreach (var place in new Func<string>[] { () => exe, () => Reg(Microsoft.Win32.Registry.CurrentUser, paths + name), () => Reg(Microsoft.Win32.Registry.LocalMachine, paths + name), () => Exe(Reg(Microsoft.Win32.Registry.ClassesRoot, @"Applications\" + name + @"\shell\open\command")), () => System.IO.Path.Combine(windows, name), () => System.IO.Path.Combine(windows, "System32", name), Running })
                try
                {
                    var file = place()?.Trim('"'); if (file == null || !System.IO.Path.IsPathRooted(file) || !System.IO.File.Exists(file)) continue;
                    if (PrivateExtractIcons(file, 0, 64, 64, out var h, out _, 1, 0) == 0 || h == IntPtr.Zero) continue;
                    try { var i = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(h, System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()); i.Freeze(); return i; } finally { DestroyIcon(h); }
                }
                catch (Exception) { } // a missing or protected app only costs its icon
            return null;
        }
    }
}
