using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using static MCHub.Native;

namespace MCHub
{
    /// <summary>
    /// Listens to the device M Hub shows (Device.Active). A low-level hook can block a click but cannot tell which mouse made it; raw input knows the mouse but cannot block.
    /// So a remapped click is held back by the hook, matched with its raw input report, then either runs its action (this mouse) or is passed on (any other mouse).
    /// Signals: b1..b32 buttons, w+/w- wheel, hw+/hw- sideways, v{byte}.{bit} on the mouse's own vendor channel.
    /// </summary>
    public class Input : IDisposable
    {
        const int GiveUpMs = 80;

        class Event { public string Signal; public bool Down; public int Delta; public long At; public bool Ours; }
        readonly Engine engine; readonly bool test; Dispatcher disp; HwndSource window; DispatcherTimer timer, poll, desk; IntPtr front, deskSeen; bool deskWatch;
        IntPtr hook, fgHook; HookProc hookProc; WinEventProc fgProc; volatile bool closing, listening; // listening: the vendor channel is open
        readonly AutoResetEvent wake = new AutoResetEvent(false); // the vendor channel should be tried again
        readonly byte[] report = new byte[64]; static readonly int Head = 8 + 2 * IntPtr.Size; // a raw mouse report and the size of its header
        readonly List<Event> waiting = new List<Event>(), early = new List<Event>();
        readonly Dictionary<string, int> blocked = new Dictionary<string, int>(); readonly HashSet<string> passedOn = new HashSet<string>(); // counted, as two mice can hold the same button
        readonly Dictionary<IntPtr, bool> ours = new Dictionary<IntPtr, bool>(); uint lastRaw; readonly Action onDevice;
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly int OwnPid = Process.GetCurrentProcess().Id;

        /// <summary>signal, down, detail. Raised for this mouse only, on a background thread.</summary>
        public event Action<string, bool, string> Signal;
        public event Action<string> AppActivated;
        public static readonly IntPtr TestOurs = new IntPtr(0x7E57), TestOther = new IntPtr(0x7E58);

        public Input(Engine e, bool testMode = false)
        {
            engine = e; test = testMode; if (!test) Filter.Dpi = e.Dpi; var ready = new ManualResetEventSlim(); Exception error = null;
            var t = new Thread(() =>
            {
                try { Setup(); } catch (Exception x) { error = x; ready.Set(); return; }
                ready.Set(); Dispatcher.Run();
            }) { IsBackground = true, Name = "input", Priority = ThreadPriority.Highest };
            t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
            if (error != null) throw new InvalidOperationException("Could not listen to the mouse: " + error.Message, error);
            new Thread(ReadVendorChannel) { IsBackground = true, Name = "vendor channel" }.Start();
            engine.ProfileChanged += _ => { UpdateHook(); SendDpi(); }; UpdateHook();
            onDevice = () => { disp.BeginInvoke(new Action(ours.Clear)); wake.Set(); }; Device.Changed += onDevice; // another device is shown: which mouse is ours is asked again
        }

        void Setup()
        {
            disp = Dispatcher.CurrentDispatcher; disp.UnhandledException += (s, x) => { x.Handled = true; App.Log("Input: " + x.Exception); }; // a mistake costs one event, never the mouse
            window = new HwndSource(new HwndSourceParameters("M Hub input") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); window.AddHook(WndProc);
            if (!RegisterRawInputDevices(new[] { new RID { page = 1, usage = 2, flags = 0x100, hwnd = window.Handle } }, 1, Marshal.SizeOf(typeof(RID)))) throw new Win32Exception();
            hookProc = OnHook; fgProc = OnForeground;
            fgHook = SetWinEventHook(3, 3, IntPtr.Zero, fgProc, 0, 0, 0);
            desk = new DispatcherTimer(DispatcherPriority.Background, disp); desk.Tick += (s, a) => CheckDesktop();
            poll = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (s, a) => { var h = GetForegroundWindow(); if (h != IntPtr.Zero && h != front) Report(h); WatchDesktop(); }, disp); // Windows does not report every change, and Store apps are not known until they have drawn their window
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Send, (s, a) => Expire(), disp); timer.Stop();
        }

        // Without remapped buttons there is nothing to block, so the hook is removed and adds no latency at all.
        void UpdateHook() => disp.BeginInvoke(new Action(() =>
        {
            if (closing) return;
            if (engine.NeedsHook && hook == IntPtr.Zero) hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
            else if (!engine.NeedsHook && hook != IntPtr.Zero && blocked.Count == 0) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }));
        public bool HookActive => hook != IntPtr.Zero;
        void SendDpi() { if (test || Filter.Dpi == engine.Dpi) return; Filter.Dpi = engine.Dpi; System.Threading.Tasks.Task.Run(Filter.Send); } // Send takes the newest value, so the order the tasks run in doesn't matter

        IntPtr OnHook(int code, IntPtr w, IntPtr l)
        {
          try
          {
            int msg = (int)w;
            if (code != 0 || msg == 0x200) return CallNextHookEx(hook, code, w, l);
            var s = Marshal.PtrToStructure<MSLL>(l);
            bool testInput = test && (s.extra == TestOurs || s.extra == TestOther);
            if ((s.flags & 1) != 0 && !testInput) return CallNextHookEx(hook, code, w, l); // sent by software, including us
            int hi = s.data >> 16; string sig = null; bool down = true;
            switch (msg)
            {
                case 0x201: sig = "b1"; break;
                case 0x202: sig = "b1"; down = false; break;
                case 0x204: sig = "b2"; break;
                case 0x205: sig = "b2"; down = false; break;
                case 0x207: sig = "b3"; break;
                case 0x208: sig = "b3"; down = false; break;
                case 0x20B: sig = "b" + (3 + hi); break;
                case 0x20C: sig = "b" + (3 + hi); down = false; break;
                case 0x20A: sig = hi > 0 ? "w+" : "w-"; break;
                case 0x20E: sig = hi > 0 ? "hw+" : "hw-"; break;
            }
            if (sig == null) return CallNextHookEx(hook, code, w, l);
            bool wheel = sig[0] != 'b';
            if (down)
            {
                var c = engine.ControlFor(sig); if (c == null || !engine.IsRemapped(c)) return CallNextHookEx(hook, code, w, l);
                if (!wheel) { blocked.TryGetValue(sig, out int n); blocked[sig] = n + 1; }
            }
            else { if (!blocked.TryGetValue(sig, out int n)) return CallNextHookEx(hook, code, w, l); if (n == 1) blocked.Remove(sig); else blocked[sig] = n - 1; } // if the press went through, the release must too
            var e = new Event { Signal = sig, Down = down, Delta = wheel ? hi : 0, At = Clock.ElapsedMilliseconds };
            int i = early.FindIndex(x => x.Signal == sig && x.Down == down);
            if (i >= 0) { e.Ours = early[i].Ours; early.RemoveAt(i); disp.BeginInvoke(DispatcherPriority.Send, new Action(() => Settle(e))); }
            else { waiting.Add(e); timer.Start(); }
            return new IntPtr(1);
          }
          catch (Exception x) { ThreadPool.QueueUserWorkItem(_ => App.Log("Mouse hook: " + x)); return CallNextHookEx(hook, code, w, l); } // a mistake here lets the click through; thrown on, it would end M Hub
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != 0xFF) return IntPtr.Zero;
            if (deskWatch && !desk.IsEnabled) desk.Start(); // the pointer may be on the desktop now
            // This runs for every movement of every mouse, so the report is read into one buffer, with nothing allocated.
            int size = report.Length; if (GetRawInputData(l, 0x10000003, report, ref size, Head) < Head + 24 || BitConverter.ToInt32(report, 0) != 0) return IntPtr.Zero;
            var device = new IntPtr(IntPtr.Size == 8 ? BitConverter.ToInt64(report, 8) : BitConverter.ToInt32(report, 8));
            int buttons = BitConverter.ToUInt16(report, Head + 4), data = BitConverter.ToInt16(report, Head + 6); uint raw = BitConverter.ToUInt32(report, Head + 8), extra = BitConverter.ToUInt32(report, Head + 20);
            bool plain = buttons == 0 && raw == 0 && lastRaw == 0; // plain movement
            if (plain && listening) return IntPtr.Zero;
            bool mine;
            if (device == IntPtr.Zero)
            {
                if (!test || (extra != (uint)TestOurs && extra != (uint)TestOther)) return IntPtr.Zero;
                mine = extra == (uint)TestOurs;
            }
            else if (!ours.TryGetValue(device, out mine))
            {
                var n = new StringBuilder(512); int len = n.Capacity; GetRawInputDeviceInfo(device, 0x20000007, n, ref len);
                ours[device] = mine = Device.Active.Matches(n.ToString());
            }
            if (mine && !listening && Device.Active.VendorChannel != "") wake.Set(); // the mouse is back from sleep or was just connected
            if (plain) return IntPtr.Zero;
            for (int b = 0; b < 5; b++)
            {
                if ((buttons & (1 << (b * 2))) != 0) Raw("b" + (b + 1), true, 0, mine);
                if ((buttons & (2 << (b * 2))) != 0) Raw("b" + (b + 1), false, 0, mine);
            }
            if ((buttons & 0x400) != 0) Raw(data > 0 ? "w+" : "w-", true, data, mine);
            if ((buttons & 0x800) != 0) Raw(data > 0 ? "hw+" : "hw-", true, data, mine);
            if (mine)
            {
                for (int b = 5; b < 32; b++) { uint bit = 1u << b; if (((raw ^ lastRaw) & bit) != 0) Direct("b" + (b + 1), (raw & bit) != 0, "raw " + raw.ToString("X")); }
                lastRaw = raw;
            }
            return IntPtr.Zero;
        }

        void Raw(string sig, bool down, int delta, bool mine)
        {
            if (mine) Signal?.Invoke(sig, down, delta == 0 ? "" : "delta " + delta);
            int i = waiting.FindIndex(x => x.Signal == sig && x.Down == down);
            if (i >= 0) { var e = waiting[i]; waiting.RemoveAt(i); e.Ours = mine; Settle(e); }
            else if (hook != IntPtr.Zero) { early.Add(new Event { Signal = sig, Down = down, At = Clock.ElapsedMilliseconds, Ours = mine }); timer.Start(); }
        }
        // Signals Windows does not act on need no blocking.
        void Direct(string sig, bool down, string detail)
        {
            Signal?.Invoke(sig, down, detail);
            if (engine.ControlFor(sig) is string c) if (down) engine.Down(c); else engine.Up(c);
        }

        void Settle(Event e)
        {
            var c = engine.ControlFor(e.Signal); bool wheel = e.Signal[0] != 'b'; var key = (e.Ours ? "ours " : "other ") + e.Signal;
            bool pass = e.Down ? !e.Ours || c == null || !engine.IsRemapped(c) : passedOn.Contains(key);
            if (!pass) { if (wheel) engine.Tap(c); else if (e.Down) engine.Down(c); else engine.Up(c); return; }
            // Never send from this thread: our own hook runs here, and two hooks waiting on each other stall all mouse input.
            if (wheel) { engine.Do(() => Wheel(e.Delta, e.Signal[0] == 'h')); return; }
            if (e.Down) passedOn.Add(key); else passedOn.Remove(key);
            engine.Do(() => Button(int.Parse(e.Signal.Substring(1)), e.Down));
        }
        // No raw report arrived: treat it as another mouse, so no click is ever lost.
        void Expire()
        {
            long now = Clock.ElapsedMilliseconds; early.RemoveAll(x => now - x.At > GiveUpMs);
            while (waiting.Count > 0 && now - waiting[0].At > GiveUpMs) { var e = waiting[0]; waiting.RemoveAt(0); Settle(e); }
            if (waiting.Count + early.Count == 0) timer.Stop();
        }

        void ReadVendorChannel()
        {
            while (!closing)
            {
                try
                {
                    var dev = Device.Active; var path = VendorChannelPath(dev);
                    if (path != null) using (var f = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        if (!f.IsInvalid) using (var s = new FileStream(f, FileAccess.Read, 1))
                        {
                            listening = true; if (!test) Filter.Send(); // the mouse has just (re)connected, and the driver starts without a DPI
                            byte[] b = new byte[10], last = new byte[10]; int n, held = 0;
                            while (!closing && (n = s.Read(b, 0, b.Length)) > 0 && dev == Device.Active)
                            {
                                var hex = BitConverter.ToString(b, 0, n);
                                if (Copied(b, n, ref held) is var copy && copy != null) { foreach (var (sig, down) in copy) disp.BeginInvoke(new Action(() => Direct(sig, down, hex))); continue; }
                                for (int i = 1; i < n; i++) for (int bit = 0; bit < 8; bit++)
                                    if (((b[i] ^ last[i]) >> bit & 1) != 0) { string sig = $"v{i}.{bit}"; bool down = (b[i] >> bit & 1) != 0; disp.BeginInvoke(new Action(() => Direct(sig, down, hex))); }
                                Array.Copy(b, last, n);
                            }
                        }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is OperationCanceledException) { } // asleep or out of range
                finally { listening = false; }
                // While the mouse sleeps or is away, this looks again every 3 seconds. The first report it sends when it is back, or another device
                // being shown, cuts the wait short, so the extra buttons and DPI work at once. At most once a second, whatever happens.
                Thread.Sleep(1000); wake.Reset(); wake.WaitOne(2000);
            }
        }

        /// <summary>MCHubFilter's copy of the mouse report (F2 'M' then report F1): the buttons 6-12 that changed since held, which Windows drops. null for any other report.</summary>
        public static List<(string sig, bool down)> Copied(byte[] b, int n, ref int held)
        {
            if (n != 10 || b[1] != 'M') return null;
            int now = (b[2] | b[3] << 8) & 0xFFF, changed = now ^ held; held = now; var r = new List<(string, bool)>();
            for (int i = 5; i < 12; i++) if ((changed >> i & 1) != 0) r.Add(("b" + (i + 1), (now >> i & 1) != 0));
            return r;
        }

        void OnForeground(IntPtr h, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time) => Report(hwnd);
        void Report(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out int pid); if (pid == 0) return; if (pid == OwnPid) { front = hwnd; return; } // editing a profile must not switch away from it
            var p = FrontApp(hwnd, out bool starting); if (starting) return; front = hwnd; if (p != null) AppActivated?.Invoke(p);
        }
        // Windows' hover activation passes over the desktop, so the app pointed at before keeps the keyboard and its profile stays.
        // Once the pointer has rested on the desktop for the hover delay, M Hub activates it, as a click would. Not while a button is held,
        // as in a drag, and not out of Start, search or the taskbar's menus, which would close.
        void WatchDesktop()
        {
            deskWatch = !test && engine.AutoSwitch && HoverActivate; if (!deskWatch) return;
            var wait = TimeSpan.FromMilliseconds(Math.Max(50, HoverDelay)); if (desk.Interval != wait) desk.Interval = wait;
        }
        void CheckDesktop()
        {
            desk.Stop(); if (!deskWatch || !GetCursorPos(out var at)) return;
            var h = GetAncestor(WindowFromPoint(at), 2); var fg = GetForegroundWindow(); // 2: the top window
            if (h == fg || ButtonDown || !IsDesktop(h) || FrontApp(fg, out _) == null) { deskSeen = IntPtr.Zero; return; }
            if (deskSeen != h) { deskSeen = h; desk.Start(); return; } // still on it one wait later
            deskSeen = IntPtr.Zero; Activate(h);
        }
        public void CheckForeground() => disp.BeginInvoke(new Action(() => Report(GetForegroundWindow())));

        public void Dispose()
        {
            closing = true; wake.Set(); Device.Changed -= onDevice; if (!test && Filter.Dpi != 0) { Filter.Dpi = 0; Filter.Send(); } // back to the sensor's own
            disp.Invoke(() => { if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook); UnhookWinEvent(fgHook); timer.Stop(); poll.Stop(); window.Dispose(); });
            disp.InvokeShutdown();
        }
    }
}
