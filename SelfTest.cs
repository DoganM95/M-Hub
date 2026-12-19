using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Threading;

namespace MCHub
{
    /// <summary>MHub.exe --selftest report.txt --data tempfolder [--old folder]. Uses the real hooks; everything the app sends is recorded and held back, so nothing reaches other apps.</summary>
    static class SelfTest
    {
        static readonly List<(string what, long at)> seen = new List<(string, long)>(); static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly List<string> log = new List<string>(); static int failed; static Native.HookProc kp, mp;
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

        static void Check(string name, bool ok, string detail = "") { log.Add((ok ? "ok    " : "FAIL  ") + name + (ok || detail == "" ? "" : "  -> " + detail)); if (!ok) failed++; }
        static string Take(int wait = 200) { Thread.Sleep(wait); lock (seen) { var s = string.Join(" ", seen.Select(x => x.what)); seen.Clear(); return s; } }
        static void Expect(string name, string want, int wait = 200) { var got = Take(wait); Check(name, got == want, "wanted [" + want + "] got [" + got + "]"); }

        static void Observe()
        {
            var ready = new ManualResetEventSlim();
            var t = new Thread(() =>
            {
                kp = (c, w, l) => { var k = Marshal.PtrToStructure<Native.KBDLL>(l); if (c == 0 && k.extra == Native.Tag) { lock (seen) seen.Add(((((int)w & 1) == 0 ? "+" : "-") + (k.vk == 0xE7 ? "'" + (char)k.scan : k.vk.ToString("X")), clock.ElapsedMilliseconds)); return new IntPtr(1); } return Native.CallNextHookEx(IntPtr.Zero, c, w, l); };
                mp = (c, w, l) => { if ((int)w == 0x200) return Native.CallNextHookEx(IntPtr.Zero, c, w, l); var m = Marshal.PtrToStructure<Native.MSLL>(l); if (c == 0 && m.extra == Native.Tag) { lock (seen) seen.Add(("m" + ((int)w).ToString("X") + (m.data == 0 ? "" : ":" + (m.data >> 16)), clock.ElapsedMilliseconds)); return new IntPtr(1); } return Native.CallNextHookEx(IntPtr.Zero, c, w, l); };
                Native.SetWindowsHookEx(13, kp, Native.GetModuleHandle(null), 0); Native.SetWindowsHookEx(14, mp, Native.GetModuleHandle(null), 0); ready.Set(); Dispatcher.Run();
            }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
        }
        static void Mouse(uint flags, int data, IntPtr from) => Native.SendInput(1, new[] { new Native.INPUT { type = 0, u = new Native.UNION { m = new Native.MOUSEINPUT { flags = flags, data = data, extra = from } } } }, Marshal.SizeOf(typeof(Native.INPUT)));
        static void Back(bool down, IntPtr from) => Mouse(down ? 0x80u : 0x100u, 1, from);
        static Step S(StepType t, int c) => new Step { Type = t, Code = c };
        static List<Step> TapKey(int vk) => new List<Step> { S(StepType.KeyDown, vk), S(StepType.KeyUp, vk) };

        public static int Run(string report, string old)
        {
            try { Files(); Profiles(); Devices(); if (old != null) Old(old); Live(); } catch (Exception e) { Check("no crash", false, e.ToString()); }
            log.Add(failed == 0 ? "ALL PASSED" : failed + " FAILED"); File.WriteAllLines(report, log); return failed;
        }

        static void Files()
        {
            if (Directory.Exists(Store.Dir) && Directory.EnumerateFileSystemEntries(Store.Dir).Any()) throw new InvalidOperationException("--data must point to an empty folder");
            var c = Store.Load(out var p); Check("first start makes one profile", p == null && c.Profiles.Count == 1);
            c.Profiles[0].Name = "Grüße"; c.Profiles[0].Buttons["Back"] = new Binding { Kind = Kind.Keys, Keys = { 0xA2, 0x7C } }; Store.Save(c); c.Profiles[0].Name = "two"; Store.Save(c);
            Check("settings survive a restart", Store.Load(out p).Profiles[0].Name == "two" && Store.Load(out p).Profiles[0].Buttons["Back"].Keys[1] == 0x7C);
            File.WriteAllText(Path.Combine(Store.Dir, "config.json"), "{ broken"); c = Store.Load(out p); Check("damaged file falls back to the previous save", c.Profiles[0].Name == "Grüße" && p != null && Directory.GetFiles(Store.Dir, "*.damaged-*").Length == 1, p);
            Check("nonsense values are cleaned", Store.FromJson("{\"Profiles\":[{\"Name\":null,\"PointerSpeed\":99,\"Dpi\":4321,\"Buttons\":{\"Back\":null,\"Nope\":{\"Kind\":2}}},null],\"Macros\":null}").Profiles.Single() is Profile q && q.PointerSpeed == 20 && q.Dpi == 4000 && q.Buttons.Count == 0);
            Check("profiles saved before the key gap switch keep the gap", Store.FromJson("{\"Profiles\":[{}]}").Profiles[0].KeyGap && !Store.FromJson("{\"Profiles\":[{\"KeyGap\":false}]}").Profiles[0].KeyGap);
            c.BackupFolder = Path.Combine(Store.Dir, "cloud"); var b1 = Store.Backup(c); Check("backup is written", File.Exists(b1)); Check("unchanged setup is not backed up twice", Store.Backup(c) == null);
            File.WriteAllText(Path.Combine(c.BackupFolder, "mine.json"), "x"); var mark = "mchub-" + Environment.MachineName + "-"; File.WriteAllText(Path.Combine(c.BackupFolder, "mouse9-OTHERPC-20200101-000000.json"), "x");
            for (int i = 0; i < 40; i++) File.WriteAllText(Path.Combine(c.BackupFolder, $"{mark}20200101-{i:000000}.json"), "x"); c.Profiles[0].Name = "three"; Thread.Sleep(1100); var b2 = Store.Backup(c);
            Check("only the last 30 of this PC are kept", Directory.GetFiles(c.BackupFolder, mark + "*").Length == Store.KeepBackups && File.Exists(b2)); Check("other files and other PCs are never pruned", File.Exists(Path.Combine(c.BackupFolder, "mine.json")) && File.Exists(Path.Combine(c.BackupFolder, "mouse9-OTHERPC-20200101-000000.json")));
            Check("backup restores", Store.FromJson(File.ReadAllText(b2)).Profiles[0].Name == "three");
            var logFile = Path.Combine(Store.Dir, "log.txt"); File.WriteAllText(logFile, new string('x', 300 * 1024)); App.Log("one"); App.Log("two");
            Check("the log starts over past 256 KB and keeps the one before", File.ReadAllLines(logFile).Length == 2 && new FileInfo(Path.Combine(Store.Dir, "log.old.txt")).Length == 300 * 1024); File.Delete(logFile);
        }

        static void Devices()
        {
            Check("device files load", Device.Problems.Count == 0, string.Join("; ", Device.Problems));
            int held = 0; byte[] R(int bits) => new byte[] { 0xF2, (byte)'M', (byte)bits, (byte)(bits >> 8), 5, 0, 0xFB, 0xFF, 0, 0 }; string C(byte[] r) => Input.Copied(r, 10, ref held) is var c && c != null ? string.Join(" ", c) : "none";
            var copies = new[] { C(R(0x021)), C(R(0x801)), C(R(0x801)), C(new byte[] { 0xF2, 0, 0, 0, 0, 1, 0, 0, 0, 0 }) };
            Check("filter copies give buttons 6-12 once each", string.Join(" | ", copies) == "(b6, True) | (b6, False) (b12, True) |  | none", string.Join(" | ", copies));
            Check("DPI goes to the driver as a scale in thousandths", BitConverter.ToString(Filter.Report(1980, new byte[] { 16, 32, 16 })) == "FF-4D-43-48-D0-07-10-20-10-00" && BitConverter.ToString(Filter.Report(0, new byte[] { 16, 32, 16 }), 4, 2) == "E8-03");
            Check("filter package is built in", new[] { "MCHubFilter.dll", "mchubfilter.inf", "mchubfilter.cat", "mchub-driver.cer" }.All(f => typeof(Filter).Assembly.GetManifestResourceInfo("Driver/" + f) != null));

            // updates, without going online: reading GitHub's answer, and putting a release in place in a folder of its own
            var rel = Updater.Parse("{\"tag_name\":\"v9.8.7\",\"assets\":[{\"name\":\"notes.txt\",\"browser_download_url\":\"https://x/n\"},{\"name\":\"MHub-9.8.7.zip\",\"browser_download_url\":\"https://x/z\",\"digest\":\"sha256:AB12\"}]}");
            Check("a GitHub release is read with its zip and checksum", rel != null && rel.Version == new Version(9, 8, 7) && rel.Url == "https://x/z" && rel.Sha256 == "AB12");
            Check("a release without M Hub's zip is ignored", Updater.Parse("{\"tag_name\":\"v9.8.7\",\"assets\":[]}") == null);
            var up = Path.Combine(Path.GetTempPath(), "mhub-update-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(up);
            try
            {
                var exe = Path.Combine(up, "MHub.exe"); File.WriteAllText(exe, "old");
                byte[] zip; using (var ms = new MemoryStream()) { using (var a = new ZipArchive(ms, ZipArchiveMode.Create, true)) using (var to = a.CreateEntry("MHub.exe").Open()) using (var me = File.OpenRead(Updater.Exe)) me.CopyTo(to); zip = ms.ToArray(); }
                string sha; using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(zip)).Replace("-", "");
                Check("an update with the wrong checksum is refused", Updater.Install(zip, new Updater.Release { Version = Updater.Mine, Sha256 = new string('0', 64) }, exe) != null && File.ReadAllText(exe) == "old");
                Check("an update with another version inside is refused", Updater.Install(zip, new Updater.Release { Version = new Version(Updater.Mine.Major, Updater.Mine.Minor, Updater.Mine.Build + 1), Sha256 = sha }, exe) != null && File.ReadAllText(exe) == "old" && !File.Exists(Path.Combine(up, "MHub.new.exe")));
                var problem = Updater.Install(zip, new Updater.Release { Version = Updater.Mine, Sha256 = sha }, exe);
                Check("an update takes the exe's place and keeps the replaced one aside", problem == null && new FileInfo(exe).Length == new FileInfo(Updater.Exe).Length && File.ReadAllText(Path.Combine(up, "MHub.old.exe")) == "old", problem ?? "");
                using (File.Open(Path.Combine(up, "MHub.old.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) // still running on another PC that shares the folder, or held by OneDrive
                {
                    problem = Updater.Install(zip, new Updater.Release { Version = Updater.Mine, Sha256 = sha }, exe);
                    Check("an update still works while the file the last one replaced can't be removed", problem == null && File.Exists(Path.Combine(up, "MHub.old2.exe")) && new FileInfo(exe).Length == new FileInfo(Updater.Exe).Length, problem ?? "");
                }
            }
            finally { try { Directory.Delete(up, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            foreach (var d in Device.All) { var p = d.CheckDrawings(out _); Check(d.Id + ": drawings match device.json", p.Count == 0, string.Join("; ", p)); }
            string Try(string json)
            {
                json = json.Replace('\'', '"'); int n = Device.Problems.Count; var to = new Dictionary<string, Device>(); Device.Add(to, "Test", "self-test", f => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));
                var r = Device.Problems.Skip(n).FirstOrDefault(); Device.Problems.RemoveRange(n, Device.Problems.Count - n); return r ?? to["Test"].Get("Left").Name + "|" + string.Join(",", to["Test"].Defaults.Select(x => x.Key + "=" + x.Value));
            }
            const string ok = "{'name':'X','productIds':['1715'],'buttons':['Left','','Back'],'controls':[{'id':'Left'},{'id':'Back'},{'id':'WheelUp'}],'views':[{'name':'Top','art':'t.svg','labels':[{'title':'L','controls':['Left','Back','WheelUp']}]}]}";
            var got = Try(ok); Check("a device file gets standard names and signals", got == "Left click|b1=Left,b3=Back,w+=WheelUp", got);
            got = Try(ok.Replace("'WheelUp']}", "'WheelUp','Nope']}")); Check("a label naming an unknown control is refused", got.Contains("Nope, which is not in"), got);
            got = Try(ok.Replace("'Back','WheelUp']}", "'Back']}")); Check("a control without a label is refused", got.Contains("WheelUp has no label"), got);
            got = Try(ok.Replace("'1715'", "'17'")); Check("a wrong product id is refused", got.Contains("productIds"), got);
            var mous9 = Device.All.Single(d => d.Id == "MOUS9"); Check("the M.O.U.S.9 matches its USB and Bluetooth names only", mous9.Matches(@"\\?\hid#vid_0738&pid_1715&col01#x") && mous9.Matches(@"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&010738_pid&1715_rev&0120_00159e1143e5&col02#x") && !mous9.Matches(@"\\?\hid#vid_0738&pid_1708#x") && !mous9.Matches(@"\\?\hid#vid_046d&pid_1715#x"));
            var c = Store.FromJson("{\"Signals\":{\"b1\":\"Left\",\"b6\":\"Centre\"}}"); Check("button check results from before 0.13 belong to the M.O.U.S.9", c.Signals.Count == 1 && c.Signals["MOUS9 b6"] == "Centre", string.Join(",", c.Signals));
            using var e = new Engine(c); Check("signals follow the device", e.ControlFor("b6") == "Centre" && e.ControlFor("b2") == "Right" && e.ControlFor("w+") == "WheelUp" && e.ControlFor("b13") == null);
        }

        static void Profiles()
        {
            var m = new Macro { Name = "M", Press = TapKey(0x7C) }; var a = new Profile { Name = "A", Apps = { @"C:\one\launcher.exe" }, Buttons = { ["Back"] = new Binding { Kind = Kind.Macro, Value = m.Id } } }; var b = new Profile { Name = "B", Apps = { @"C:\two\launcher.exe", "chrome.exe" } };
            var c = new Config { Profiles = { new Profile { Name = "Desktop" }, a, b }, Macros = { m, new Macro { Name = "unused" } } }.Normalise(); string For(string x) => c.ForApp(x)?.Name ?? "none";
            Check("apps with the same file name are told apart", For(@"c:\ONE\Launcher.exe") == "A" && For(@"C:\two\launcher.exe") == "B"); Check("an app that moved is still found", For(@"D:\new\launcher.exe") == "A"); Check("a file name alone is enough", For(@"C:\Program Files\Chrome\CHROME.EXE") == "B"); Check("other apps have no profile", For(@"C:\x\notepad.exe") == "none"); Check("the default profile is never off", !new Config { Profiles = { new Profile { Off = true } } }.Normalise().Default.Off);
            var json = Store.ToJson(Store.Pack(a, c)); Check("export holds only the macros it needs", Store.FromJson(json).Macros.Count == 1); var d = new Config().Normalise(); var p1 = Store.Unpack(json, d); var p2 = Store.Unpack(json, d);
            Check("import brings the macro and the app along", d.FindMacro(p1.Buttons["Back"].Value)?.Name == "M" && p1.Apps.Count == 1); Check("importing twice makes an independent copy", p1.Id != p2.Id && p1.Buttons["Back"].Value != p2.Buttons["Back"].Value && p2.Apps.Count == 0);
        }

        static void Old(string folder)
        {
            var c = new Config().Normalise(); var (added, notes) = OldProfiles.Import(folder, c); log.Add($"      imported {added}, macros {c.Macros.Count}; " + string.Join("; ", notes));
            Check("old profiles import", added > 0); Check("every macro reference resolves", c.Profiles.SelectMany(p => p.Buttons.Values).Where(b => b.Kind == Kind.Macro).All(b => c.FindMacro(b.Value) != null));
            Check("importing again adds nothing", OldProfiles.Import(folder, c).added == 0); Check("no app belongs to two profiles", c.Profiles.SelectMany(p => p.Apps).GroupBy(a => a.ToLower()).All(g => g.Count() == 1));
            foreach (var p in c.Profiles) log.Add("      " + p.Name + " [" + string.Join(",", p.Apps) + "] " + string.Join("; ", p.Buttons.Select(b => b.Key + "=" + b.Value.Label + "(" + (b.Value.Kind == Kind.Keys ? KeyNames.Chord(b.Value.Keys) : b.Value.Kind == Kind.Macro ? "macro " + c.FindMacro(b.Value.Value)?.Press.Count : b.Value.Kind + " " + b.Value.Value) + ")")));
        }

        static void Live()
        {
            const int F13 = 0x7C, F14 = 0x7D, F15 = 0x7E; IntPtr ours = Input.TestOurs, other = Input.TestOther;
            var once = new Macro { Press = { S(StepType.KeyDown, F13), S(StepType.Delay, 100), S(StepType.KeyUp, F13) } }; var rep = new Macro { Mode = MacroMode.WhileHeld, RepeatDelay = 30, Press = TapKey(F13) }; var tog = new Macro { Mode = MacroMode.Toggle, RepeatDelay = 30, Press = TapKey(F14) };
            var seq = new Macro { Mode = MacroMode.Sequence, RepeatDelay = 2000, Press = TapKey(F13), Hold = TapKey(F14), Release = TapKey(F15) }; var stuck = new Macro { Mode = MacroMode.Toggle, Press = { S(StepType.KeyDown, 0xA2), S(StepType.Delay, 5000) } };
            var a = new Profile { Name = "A" }; var b = new Profile { Name = "B", Apps = { "game.exe" }, Buttons = { ["Back"] = new Binding { Kind = Kind.Keys, Keys = { F15 } } } }; var empty = new Profile { Name = "Empty", Apps = { "empty.exe" } };
            var c = new Config { Profiles = { a, b, empty }, Macros = { once, rep, tog, seq, stuck } }.Normalise();
            using var e = new Engine(c); using var input = new Input(e, true); Thread.Sleep(150); Check("no hook while nothing is remapped", !input.HookActive);
            Observe();
            void Bind(Binding x, string on = "Back") { a.Buttons.Clear(); a.Buttons[on] = x; e.Load(c); Thread.Sleep(80); Take(0); }
            Binding Mac(Macro m) => new Binding { Kind = Kind.Macro, Value = m.Id };

            Bind(new Binding { Kind = Kind.Keys, Keys = { 0xA2, F13 } }); Check("hook is active once something is remapped", input.HookActive);
            Back(true, ours); Thread.Sleep(100); long apart; lock (seen) apart = seen.Count == 2 ? seen[1].at - seen[0].at : -1; Expect("shortcut goes down in order", "+A2 +7C"); Check("a moment apart, as Remote Desktop needs", apart >= 10 && apart <= 40, apart + " ms"); Back(false, ours); Expect("and comes up in reverse", "-7C -A2");
            a.KeyGap = false; e.Load(c); Back(true, ours); Thread.Sleep(100); lock (seen) apart = seen.Count == 2 ? seen[1].at - seen[0].at : -1; Expect("a profile can send them at once, for games", "+A2 +7C"); Check("with no gap", apart >= 0 && apart < 5, apart + " ms"); Back(false, ours); Expect("and still lets go in reverse", "-7C -A2"); a.KeyGap = true; e.Load(c);
            Back(true, other); Back(false, other); Expect("another mouse keeps its normal Back button", "m20B:1 m20C:1");
            Back(true, ours); Take(); Back(true, other); Back(false, other); Back(false, ours); var mixed = Take(300); Check("shortcut is released even when mice overlap", mixed == "m20B:1 m20C:1 -7C -A2", mixed);
            Bind(new Binding { Kind = Kind.Text, Value = "é😀" }); Back(true, ours); Back(false, ours); var typed = Take(); Check("text types any character", typed.StartsWith("+'é -'é") && typed.Split(' ').Length == 6, typed);
            Bind(new Binding { Kind = Kind.Disabled }); Back(true, ours); Back(false, ours); Expect("a disabled button does nothing", "");
            Bind(new Binding { Kind = Kind.Keys, Keys = { F13 } }, "WheelUp"); Mouse(0x800, 120, ours); Expect("wheel notch runs its action", "+7C -7C"); Mouse(0x800, 120, other); Expect("other mouse still scrolls", "m20A:120");

            Bind(Mac(once)); Back(true, ours); Back(false, ours); Thread.Sleep(300); long gap; lock (seen) gap = seen.Count == 2 ? seen[1].at - seen[0].at : -1; Check("macro pause is accurate", gap >= 95 && gap <= 130, gap + " ms"); Take(0);
            Bind(Mac(rep)); Back(true, ours); Thread.Sleep(400); Back(false, ours); var r = Take(150).Split(' ').Length; Check("repeat while held repeats", r >= 12, r + " events"); Expect("and stops on release", "");
            Bind(Mac(tog)); Back(true, ours); Back(false, ours); Check("toggle keeps running after release", Take(300).Split(' ').Length >= 8); Back(true, ours); Back(false, ours); Take(100); Expect("second press stops it", "");
            Bind(Mac(seq)); Back(true, ours); Expect("sequence: press, then hold", "+7C -7C +7D -7D"); Back(false, ours); Expect("sequence: release", "+7E -7E");
            Bind(Mac(stuck)); Back(true, ours); Back(false, ours); Expect("macro holds Ctrl", "+A2"); e.StopMacros(); Expect("stopping a macro lets go of Ctrl", "-A2");

            a.Buttons.Clear(); a.Shift.Clear(); a.Buttons["Wing"] = new Binding { Kind = Kind.Shift }; a.Buttons["Back"] = new Binding { Kind = Kind.Keys, Keys = { F13 } }; a.Shift["Back"] = new Binding { Kind = Kind.Keys, Keys = { F14 } }; e.Load(c); Take(100);
            e.Down("Wing"); Thread.Sleep(30); Back(true, ours); Take(60); e.Up("Wing"); Back(false, ours); Expect("shift layer releases the key it pressed", "-7D"); e.Down("Wing"); Thread.Sleep(30); Back(true, ours); Back(false, ours); Expect("shift layer is used while held", "+7D -7D"); e.Up("Wing"); Back(true, ours); Back(false, ours); Expect("normal layer is back afterwards", "+7C -7C");
            var shown = new List<bool>(); Action<bool> onShift = on => { lock (shown) shown.Add(on); }; e.ShiftChanged += onShift; a.Buttons["Centre"] = new Binding { Kind = Kind.Shift }; e.Load(c);
            e.Down("Wing"); e.Down("Centre"); e.Up("Wing"); e.Up("Centre"); Thread.Sleep(80); e.ShiftChanged -= onShift; Check("the window hears once when shift goes on and once when the last shift button comes up", string.Join(" ", shown) == "True False", string.Join(" ", shown));
            a.Shift.Clear(); a.Buttons.Remove("Centre");

            Bind(new Binding { Kind = Kind.Keys, Keys = { F13 } }); Back(true, ours); Take(60); e.AppActivated("GAME.EXE"); Check("active app switches the profile", e.Current.Name == "B"); Back(false, ours); Expect("key pressed before the switch is still released", "-7C"); Back(true, ours); Back(false, ours); Expect("new profile applies", "+7E -7E");
            e.AppActivated("unknown.exe"); Check("other apps use the default profile", e.Current.Name == "A"); e.AppActivated("empty.exe"); Thread.Sleep(80); Check("hook is gone in a profile without changes", !input.HookActive); c.AutoSwitch = false; e.Load(c); e.AppActivated("game.exe"); Check("switching can be turned off", e.Current.Name == "Empty"); c.AutoSwitch = true; e.Load(c); e.AppActivated("x.exe");
            e.AppActivated("game.exe"); b.Off = true; e.Load(c); Check("turning off the profile in use goes back to the default", e.Current.Name == "A"); e.AppActivated("game.exe"); Check("an app whose profile is off gets the default", e.Current.Name == "A");
            e.Switch(b.Id); Check("a profile that is off can't be switched to", e.Current.Name == "A"); b.Off = false; e.Load(c); e.AppActivated("game.exe"); Check("turned on again, it is used again", e.Current.Name == "B"); e.AppActivated("x.exe");

            Bind(new Binding { Kind = Kind.Keys, Keys = { F13 } }, "Left"); Check("left click can't be lost", e.Resolve("Left").Kind == Kind.Default); a.Buttons["Wing"] = new Binding { Kind = Kind.Mouse, Value = "1" }; e.Load(c); Check("left click can move to another button", e.Resolve("Left").Kind == Kind.Keys);
            Bind(new Binding { Kind = Kind.Keys, Keys = { F13 } }, "Centre"); e.Tap("Centre"); Expect("buttons 6 to 12 work once a signal arrives", "+7C -7C"); e.Paused = true; e.Tap("Centre"); Expect("pausing stops everything", ""); e.Paused = false;
            var speed = Native.WindowsPointerSpeed; Bind(new Binding { Kind = Kind.Mouse, Value = speed < 20 ? "faster" : "slower" }, "Centre"); e.Tap("Centre"); Thread.Sleep(80); Check("pointer speed can be nudged", e.PointerSpeed == (speed < 20 ? speed + 1 : 19)); c.AutoSwitch = true; e.Load(c); e.AppActivated("game.exe"); e.AppActivated("unknown.exe"); Check("and is back to normal after a profile change", e.PointerSpeed == speed);
            var shell = Native.GetShellWindow(); if (shell != IntPtr.Zero) Check("the desktop is told apart from the taskbar, also Explorer's", Native.IsDesktop(shell) && !Native.IsDesktop(FindWindow("Shell_TrayWnd", null)));
            string fg = null; input.AppActivated += x => fg = x; input.CheckForeground(); Thread.Sleep(200); log.Add("      foreground app: " + (fg == null ? "none" : Path.GetFileName(fg)));
            var st = Native.MouseStatus(Device.Active, Native.HidPaths()); log.Add($"      {Device.Active.Name} connected={st.connected} battery={st.battery} vendor channel={(Native.VendorChannelPath(Device.Active) != null)}");
            Take(0);
        }
    }
}
