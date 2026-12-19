using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace MCHub
{
    /// <summary>Decides what a control does in the current profile and plays it. Presses run in order on one thread; each macro gets its own.</summary>
    public class Engine : IDisposable
    {
        class Held { public Binding B; public int Gap; public ManualResetEvent Released = new ManualResetEvent(false); }

        readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
        readonly ConcurrentDictionary<string, Held> held = new ConcurrentDictionary<string, Held>();
        readonly ConcurrentDictionary<string, CancellationTokenSource> running = new ConcurrentDictionary<string, CancellationTokenSource>(); // macro per control
        volatile Config cfg; volatile Profile current; volatile bool paused; volatile int precision, nudge; int shift; // nudge: steps added by "Pointer faster" and "Pointer slower" until the profile changes
        public event Action<Profile> ProfileChanged;
        public event Action<bool> ShiftChanged; // a Shift layer button went down (true) or the last one held came up
        public event Action<string> Failed;
        public Profile Current => current;
        public bool AutoSwitch => cfg.AutoSwitch;

        public Engine(Config c)
        {
            Native.KeepTimerPrecision();
            cfg = Store.Clone(c); current = cfg.Default;
            new Thread(() => { foreach (var a in work.GetConsumingEnumerable()) Try(a); }) { IsBackground = true, Name = "actions" }.Start();
            ApplySpeed();
        }

        // The engine keeps its own copy, so edits in the window can never change a profile halfway through a press.
        public void Load(Config c)
        {
            var id = current.Id; cfg = Store.Clone(c); current = cfg.Profiles.FirstOrDefault(p => p.Id == id && !p.Off) ?? cfg.Default; // a profile switched off while in use gives way to the default
            ApplySpeed(); ProfileChanged?.Invoke(current);
        }
        public bool Paused { get => paused; set { paused = value; if (value) StopMacros(); ApplySpeed(); ProfileChanged?.Invoke(current); } }

        public void Switch(string id)
        {
            var p = cfg.Profiles.FirstOrDefault(x => x.Id == id && !x.Off) ?? cfg.Default; if (p.Id == current.Id) return;
            current = p; nudge = 0; ApplySpeed(); ProfileChanged?.Invoke(p);
        }
        public void AppActivated(string exe) { if (cfg.AutoSwitch) Switch((cfg.ForApp(exe) ?? cfg.Default).Id); } // Switch takes the default for a profile that is off

        int BaseSpeed => !paused && current.PointerSpeed > 0 ? current.PointerSpeed : Native.WindowsPointerSpeed;
        public int PointerSpeed => precision > 0 ? precision : paused ? BaseSpeed : Math.Max(1, Math.Min(20, BaseSpeed + nudge));
        void ApplySpeed() => Native.SetPointerSpeed(PointerSpeed);
        public int Dpi => paused ? 0 : current.Dpi;

        static readonly Binding Plain = new Binding();
        public Binding Resolve(string control)
        {
            if (paused) return Plain;
            var p = current; Binding b = null;
            if (shift > 0) p.Shift.TryGetValue(control, out b);
            if (b == null || b.Kind == Kind.Default) p.Buttons.TryGetValue(control, out b);
            b ??= Plain;
            return control == "Left" && b.Kind != Kind.Default && !HasLeftClick(p) ? Plain : b; // never lock the user out of clicking
        }
        public static bool HasLeftClick(Profile p) => p.Buttons.Any(x => x.Key != "Left" && x.Value.Kind == Kind.Mouse && x.Value.Value == "1");
        public string ControlFor(string signal) => cfg.Signals.TryGetValue(Device.Active.Id + " " + signal, out var c) || Device.Active.Defaults.TryGetValue(signal, out c) ? c : null;
        public bool IsRemapped(string control) => Resolve(control).Kind != Kind.Default;
        public bool NeedsHook => !paused && current.Buttons.Concat(current.Shift).Any(x => x.Value.Kind != Kind.Default);

        /// <summary>Runs something on the action thread, in order with everything else that is sent.</summary>
        public void Do(Action a) { if (!work.IsAddingCompleted) work.Add(a); }

        public void Down(string control)
        {
            var h = new Held { B = Resolve(control), Gap = current.KeyGap ? KeyGap : 0 };
            if (h.B.Kind == Kind.Default || !held.TryAdd(control, h)) return;
            Do(() => Start(control, h));
        }
        public void Up(string control) { if (control != null && held.TryRemove(control, out var h)) { h.Released.Set(); Do(() => End(h)); } }
        public void Tap(string control) { Down(control); Up(control); }

        // Remote Desktop loses a modifier that arrives at the same moment as the key it modifies (Alt+F4 became F4), so the keys of a shortcut go
        // a moment apart, unless the profile turns that off for games where every millisecond counts.
        const int KeyGap = 15;
        void Start(string control, Held h)
        {
            var b = h.B;
            switch (b.Kind)
            {
                case Kind.Keys: for (int i = 0; i < b.Keys.Count; i++) { if (i > 0 && h.Gap > 0) Pause(h.Gap); Native.Key(b.Keys[i], true); } break;
                case Kind.Mouse:
                    if (int.TryParse(b.Value, out int n)) Native.Button(n, true);
                    else if (b.Value == "faster" || b.Value == "slower") { nudge = Math.Max(1, Math.Min(20, BaseSpeed + nudge + (b.Value == "faster" ? 1 : -1))) - BaseSpeed; ApplySpeed(); }
                    else if (b.Value == "double") for (int i = 0; i < 2; i++) { Native.Button(1, true); Native.Button(1, false); }
                    else if (b.Value == "wheelup" || b.Value == "wheeldown") Native.Wheel(b.Value == "wheelup" ? 120 : -120, false);
                    else if (b.Value == "wheelleft" || b.Value == "wheelright") Native.Wheel(b.Value == "wheelright" ? 120 : -120, true);
                    break;
                case Kind.Text: Native.Type(b.Value); break;
                case Kind.Launch: ThreadPool.QueueUserWorkItem(_ => Try(() => Open(b.Value))); break; // a slow start must not hold up clicks
                case Kind.Shift: if (Interlocked.Increment(ref shift) == 1) ShiftChanged?.Invoke(true); break;
                case Kind.Precision: precision = int.TryParse(b.Value, out int s) && s >= 1 && s <= 20 ? s : 3; ApplySpeed(); break;
                case Kind.Profile:
                    var list = cfg.Profiles.Where(p => !p.Off).ToList(); int at = list.FindIndex(p => p.Id == current.Id);
                    Switch(b.Value == "next" ? list[(at + 1) % list.Count].Id : b.Value == "prev" ? list[(at + list.Count - 1) % list.Count].Id : b.Value);
                    break;
                case Kind.Macro: if (cfg.FindMacro(b.Value) is Macro m) Play(control, m, h.Released); break;
            }
        }
        void End(Held h)
        {
            switch (h.B.Kind)
            {
                case Kind.Keys: for (int i = h.B.Keys.Count - 1; i >= 0; i--) { Native.Key(h.B.Keys[i], false); if (i > 0 && h.Gap > 0) Pause(h.Gap); } break;
                case Kind.Mouse: if (int.TryParse(h.B.Value, out int n)) Native.Button(n, false); break;
                case Kind.Shift: if (Interlocked.Decrement(ref shift) == 0) ShiftChanged?.Invoke(false); break;
                case Kind.Precision: precision = 0; ApplySpeed(); break;
            }
        }
        static void Pause(int ms) { Native.Precise(true); Thread.Sleep(ms); Native.Precise(false); }

        void Play(string control, Macro m, ManualResetEvent released)
        {
            // A second press stops a toggle; every other mode ignores presses until it has finished.
            if (running.TryGetValue(control, out var old)) { if (m.Mode == MacroMode.Toggle) old.Cancel(); return; }
            var cts = new CancellationTokenSource(); running[control] = cts; var t = cts.Token;
            new Thread(() =>
            {
                var down = new List<(bool key, int code)>(); Native.Precise(true); // its pauses are exact to the millisecond
                Try(() =>
                {
                    switch (m.Mode)
                    {
                        case MacroMode.Once: Run(m.Press, t, null, down); break;
                        case MacroMode.Toggle:
                            while (!t.IsCancellationRequested) { Run(m.Press, t, null, down); Wait(m.RepeatDelay, t, null); }
                            break;
                        case MacroMode.WhileHeld:
                            do { Run(m.Press, t, released, down); Wait(m.RepeatDelay, t, released); } while (!t.IsCancellationRequested && !released.WaitOne(0));
                            break;
                        case MacroMode.Sequence:
                            Run(m.Press, t, null, down);
                            while (m.Hold.Count > 0 && !t.IsCancellationRequested && !released.WaitOne(0)) { Run(m.Hold, t, released, down); Wait(m.RepeatDelay, t, released); }
                            WaitHandle.WaitAny(new[] { released, t.WaitHandle });
                            Run(m.Release, t, null, down);
                            break;
                    }
                });
                // Whatever the macro left pressed is let go, so a stopped macro can never leave Ctrl stuck.
                for (int i = down.Count - 1; i >= 0; i--) if (down[i].key) Native.Key(down[i].code, false); else Native.Button(down[i].code, false);
                running.TryRemove(control, out _); Native.Precise(false);
            }) { IsBackground = true, Name = "macro " + m.Name }.Start();
        }
        static void Wait(int ms, CancellationToken t, ManualResetEvent stop)
        {
            if (stop == null) t.WaitHandle.WaitOne(ms); else WaitHandle.WaitAny(new[] { t.WaitHandle, stop }, ms);
        }
        static void Run(List<Step> steps, CancellationToken t, ManualResetEvent stop, List<(bool key, int code)> down)
        {
            foreach (var s in steps)
            {
                if (t.IsCancellationRequested || (stop != null && stop.WaitOne(0))) return;
                switch (s.Type)
                {
                    case StepType.KeyDown: Native.Key(s.Code, true); down.Add((true, s.Code)); break;
                    case StepType.KeyUp: Native.Key(s.Code, false); down.Remove((true, s.Code)); break;
                    case StepType.MouseDown: Native.Button(s.Code, true); down.Add((false, s.Code)); break;
                    case StepType.MouseUp: Native.Button(s.Code, false); down.Remove((false, s.Code)); break;
                    case StepType.Wheel: Native.Wheel(s.Code, false); break;
                    case StepType.HWheel: Native.Wheel(s.Code, true); break;
                    case StepType.Delay: Wait(Math.Max(0, s.Code), t, stop); break;
                    case StepType.Text: Native.Type(s.Text ?? ""); break;
                    case StepType.Launch: Open(s.Text); break;
                }
            }
        }
        static void Open(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            target = Environment.ExpandEnvironmentVariables(target.Trim()); string args = "";
            int q = target[0] == '"' ? target.IndexOf('"', 1) : -1;
            if (q > 0) { args = target.Substring(q + 1).Trim(); target = target.Substring(1, q - 1); } // "C:\path\app.exe" arguments
            Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true })?.Dispose();
        }
        void Try(Action a) { try { a(); } catch (Exception e) when (!(e is OutOfMemoryException)) { Failed?.Invoke(e.Message); } }

        public bool MacroRunning => !running.IsEmpty;
        public bool Holding => !held.IsEmpty;
        public void StopMacros() { foreach (var c in running.Values) c.Cancel(); }
        public void Dispose()
        {
            StopMacros(); foreach (var c in held.Keys.ToList()) Up(c);
            work.CompleteAdding();
            for (int i = 0; i < 50 && (MacroRunning || !work.IsCompleted); i++) Thread.Sleep(10);
            Native.SetPointerSpeed(Native.WindowsPointerSpeed);
        }
    }
}
