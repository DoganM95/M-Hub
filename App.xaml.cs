using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.19.1")]
[assembly: System.Reflection.AssemblyTitle("M Hub")]
[assembly: System.Reflection.AssemblyProduct("M Hub")]

namespace MCHub
{
    public partial class App : Application
    {
        public Config Cfg; public Engine Engine; public Input Input;
        Forms.NotifyIcon tray; MainWindow window; Mutex single; DispatcherTimer backupTimer, updateTimer, trim; DateTime lastCheck; bool dirty; List<string> undo = new List<string>(); string saved;
        string dataArg = ""; // --data, passed on to a restarted copy
        public string LastBackupProblem { get; private set; }
        public DateTime? LastBackup { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            string Arg(string n) { int i = Array.IndexOf(e.Args, n); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
            if (Arg("--filter") is string f) { Shutdown(Filter.Run(f == "install")); return; } // started as administrator by Filter.Elevate
            if (Arg("--data") is string dir) { Store.Dir = Path.GetFullPath(dir); dataArg = $" --data \"{Store.Dir}\""; } else { CloseOldNames(); Store.Init(); Autostart.Repoint(); }
            if (Arg("--selftest") is string report) { Shutdown(SelfTest.Run(report, Arg("--old"))); return; }

            var show = new EventWaitHandle(false, EventResetMode.AutoReset, "MCHub.Show" + Store.Dir.GetHashCode());
            single = new Mutex(true, "MCHub.Single" + Store.Dir.GetHashCode(), out bool first);
            if (!first && CloseOlderBuild()) try { first = single.WaitOne(5000); } catch (AbandonedMutexException) { first = true; } // "abandoned" means it is ours now
            if (!first && e.Args.Contains("--restart")) try { first = single.WaitOne(15000); } catch (AbandonedMutexException) { first = true; }
            if (!first) { show.Set(); Shutdown(); return; } // already running: bring that window up
            Updater.CleanUp();
            ThreadPool.RegisterWaitForSingleObject(show, (s, t) => Dispatcher.BeginInvoke(new Action(ShowWindow)), null, -1, false);
            DispatcherUnhandledException += (s, x) => { x.Handled = true; Log(x.Exception.ToString()); MessageBox.Show("Something went wrong: " + x.Exception.Message, "M Hub"); };
            AppDomain.CurrentDomain.UnhandledException += (s, x) => Log("Ended by: " + x.ExceptionObject); // can't be stopped, but leaves a trace
            // Drawn without the graphics card: the window is simple, and the graphics driver, which would stay loaded with its memory after the window
            // closes, is never loaded. It also avoids WPF's crashes when the driver resets, as after sleep.
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            bool fresh = !Store.Exists; Cfg = Store.Load(out var problem);
            if (fresh && Arg("--data") == null)
            {
                Cfg.BackupFolder = Store.DefaultBackupFolder(); var b = Store.Backups(Cfg.BackupFolder).FirstOrDefault();
                if (b != null && MessageBox.Show($"A backup from {b.LastWriteTime:g} was found in your cloud folder. Restore it?", "M Hub", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    try { var folder = Cfg.BackupFolder; Cfg = Store.FromJson(File.ReadAllText(b.FullName)); Cfg.BackupFolder = folder; } catch (Exception x) { problem = "The backup could not be read: " + x.Message; }
                Store.Save(Cfg);
            }
            Device.Verify(); Device.Use(Cfg, Native.HidPaths());
            saved = Store.ToJson(Cfg); Engine = new Engine(Cfg); Input = new Input(Engine);
            Input.AppActivated += p => Engine.AppActivated(p); Input.CheckForeground();
            Engine.Failed += m => Dispatcher.BeginInvoke(new Action(() => tray?.ShowBalloonTip(4000, "M Hub", "An action could not run: " + m, Forms.ToolTipIcon.Warning)));
            backupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; backupTimer.Tick += (s, a) => { backupTimer.Stop(); BackupNow(); };
            trim = new DispatcherTimer(); trim.Tick += (s, a) => { trim.Stop(); Native.Trim(); };

            tray = new Forms.NotifyIcon { Text = "M Hub", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
            using (var i = GetResourceStream(new Uri("MHub.ico", UriKind.Relative)).Stream) tray.Icon = new System.Drawing.Icon(i);
            tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };
            tray.ContextMenuStrip.Opening += (s, a) => { a.Cancel = false; FillMenu(); };
            Engine.ProfileChanged += p => Dispatcher.BeginInvoke(new Action(() => { if (tray != null) tray.Text = ("M Hub: " + (Engine.Paused ? "paused" : p.Name)) is var t && t.Length > 63 ? t.Substring(0, 63) : t; }));
            SessionEnding += (s, a) => Quit();
            if (e.Args.Contains("--updated")) tray.ShowBalloonTip(4000, "M Hub", $"Updated to version {Updater.Mine}.", Forms.ToolTipIcon.Info);
            if (!e.Args.Contains("--tray")) ShowWindow();
            if (problem != null) MessageBox.Show(problem, "M Hub");
            backupTimer.Start(); // catches up if the last run ended before its backup; does nothing when the newest one already matches
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) }; updateTimer.Tick += (s, a) => AutoUpdate(); updateTimer.Start();
            if (window == null) TrimLater(30);
        }

        /// <summary>M Hub gives back the memory it no longer needs: half a minute after start in the tray or after the window closed,
        /// a few seconds after the window went behind another one or was minimised, and once the window has been built and drawn. Not at once, as the window is often opened or used again right away.</summary>
        void TrimLater(int seconds) { trim.Stop(); trim.Interval = TimeSpan.FromSeconds(seconds); trim.Start(); }

        /// <summary>Ends this app under its old names, Mouse9 before 0.13 and MC Hub before 0.16: left running, both would act on every click.
        /// MCHub.exe next to this file goes too, so an update unpacked into the folder leaves one app in it.</summary>
        static void CloseOldNames()
        {
            using var me = Process.GetCurrentProcess();
            foreach (var name in new[] { "Mouse9", "MCHub" })
                foreach (var p in Process.GetProcessesByName(name)) using (p)
                    try { if (p.SessionId == me.SessionId && p.MainModule.FileVersionInfo.ProductName is "Mouse9" or "MC Hub") { p.Kill(); p.WaitForExit(5000); } }
                    catch (Exception x) when (x is System.ComponentModel.Win32Exception || x is InvalidOperationException) { } // runs as administrator, or has just ended
            try { File.Delete(Path.Combine(Store.AppFolder, "MCHub.exe")); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { } // still running as administrator, or read-only
        }

        /// <summary>Ends a running M Hub that was started from this same file before the file was updated. Settings are saved on every edit, so nothing is lost.</summary>
        static bool CloseOlderBuild()
        {
            using var me = Process.GetCurrentProcess(); var file = me.MainModule.FileName; bool closed = false;
            foreach (var p in Process.GetProcessesByName(me.ProcessName)) using (p)
                try { if (p.Id != me.Id && p.SessionId == me.SessionId && p.StartTime < File.GetLastWriteTime(file) && string.Equals(p.MainModule.FileName, file, StringComparison.OrdinalIgnoreCase)) { p.Kill(); closed |= p.WaitForExit(5000); } }
                catch (Exception x) when (x is System.ComponentModel.Win32Exception || x is InvalidOperationException) { } // runs as administrator, or has just ended
            return closed;
        }

        void FillMenu()
        {
            var m = tray.ContextMenuStrip.Items; m.Clear();
            m.Add("Open M Hub", null, (s, a) => ShowWindow()); m.Add(new Forms.ToolStripSeparator());
            foreach (var p in Cfg.Profiles.Where(p => !p.Off).Take(30))
                ((Forms.ToolStripMenuItem)m.Add(p.Name, null, (s, a) => { Cfg.AutoSwitch = false; Changed(); Engine.Switch(p.Id); window?.RefreshAll(); })).Checked = p.Id == Engine.Current.Id; // picking one by hand keeps it
            m.Add(new Forms.ToolStripSeparator());
            ((Forms.ToolStripMenuItem)m.Add("Switch with active app", null, (s, a) => { Cfg.AutoSwitch = !Cfg.AutoSwitch; Changed(); Input.CheckForeground(); window?.RefreshAll(); })).Checked = Cfg.AutoSwitch;
            ((Forms.ToolStripMenuItem)m.Add("Pause all assignments", null, (s, a) => Engine.Paused = !Engine.Paused)).Checked = Engine.Paused;
            m.Add("Stop running macros", null, (s, a) => Engine.StopMacros()); m.Add(new Forms.ToolStripSeparator());
            m.Add("Exit", null, (s, a) => Quit());
        }

        public void ShowWindow()
        {
            if (window == null) { window = new MainWindow(this); window.Closed += (s, a) => { window = null; TrimLater(30); }; window.Deactivated += (s, a) => TrimLater(5); window.StateChanged += (s, a) => { if (window?.WindowState == WindowState.Minimized) TrimLater(5); }; window.Activated += (s, a) => trim.Stop(); window.ContentRendered += (s, a) => TrimLater(3); } // minimised: also when it never had the focus, as on a locked PC
            window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal; window.Activate();
        }

        /// <summary>Saves, applies and schedules a backup. Call after every edit.</summary>
        public void Changed()
        {
            var now = Store.ToJson(Cfg); if (now != saved) { undo.Add(saved); if (undo.Count > 50) undo.RemoveAt(0); saved = now; }
            try { Store.Save(Cfg); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { MessageBox.Show("Your change could not be saved: " + x.Message, "M Hub"); }
            Engine.Load(Cfg); dirty = true; backupTimer.Stop(); backupTimer.Start();
        }
        /// <summary>Takes back the last edit. Settings that are not edits stay: auto switch, automatic updates, the backup folder and what the button check learned.</summary>
        public bool Undo()
        {
            while (undo.Count > 0)
            {
                var c = Store.FromJson(undo[undo.Count - 1]); undo.RemoveAt(undo.Count - 1); c.AutoSwitch = Cfg.AutoSwitch; c.AutoUpdate = Cfg.AutoUpdate; c.BackupFolder = Cfg.BackupFolder; c.Signals = Cfg.Signals; c.DeviceId = Cfg.DeviceId;
                var json = Store.ToJson(c); if (json == saved) continue; Cfg = c; saved = json; Changed(); return true;
            }
            return false;
        }
        public static bool IsAdmin => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        public bool RestartAsAdmin()
        {
            try { Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--restart" + dataArg) { UseShellExecute = true, Verb = "runas" })?.Dispose(); } catch (System.ComponentModel.Win32Exception) { return false; } // refused
            Quit(); return true;
        }
        /// <summary>With automatic updates on: looks for one a minute after start and then every 6 hours, and restarts into an installed one
        /// once the PC has had no input for two minutes and no button or macro is busy, so a restart never cuts into a game.</summary>
        async void AutoUpdate()
        {
            if (!Cfg.AutoUpdate) return;
            if (Updater.Ready) { if (Native.IdleSeconds >= 120 && !Engine.MacroRunning && !Engine.Holding) RestartUpdated(); return; }
            if (DateTime.Now - lastCheck < TimeSpan.FromHours(6)) return;
            lastCheck = DateTime.Now; await Updater.Check(true);
        }
        /// <summary>Starts the updated MHub.exe, which waits for this copy to end.</summary>
        public void RestartUpdated()
        {
            try { Process.Start(Updater.Exe, "--restart --updated" + dataArg + (window == null ? " --tray" : ""))?.Dispose(); }
            catch (System.ComponentModel.Win32Exception x) { Log("Update restart: " + x.Message); return; }
            Quit();
        }
        public string BackupNow()
        {
            try { var f = Store.Backup(Cfg); dirty = false; LastBackupProblem = null; LastBackup = DateTime.Now; return f; }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is NotSupportedException) { LastBackupProblem = x.Message; Log("Backup: " + x.Message); return null; }
        }
        public static void Log(string s)
        {
            try
            {
                Directory.CreateDirectory(Store.Dir); string f = Path.Combine(Store.Dir, "log.txt"), old = Path.Combine(Store.Dir, "log.old.txt");
                if (new FileInfo(f) is { Exists: true, Length: > 256 * 1024 }) { File.Delete(old); File.Move(f, old); } // a problem that repeats can't fill the disk
                File.AppendAllText(f, DateTime.Now.ToString("s") + " " + s + Environment.NewLine);
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        void Quit()
        {
            if (tray == null) return;
            tray.Dispose(); tray = null; if (dirty) BackupNow();
            Input.Dispose(); Engine.Dispose(); Shutdown();
        }
    }

    /// <summary>Start with Windows: a Run value, and the StartupApproved flag that Task Manager uses to switch it off without removing it.</summary>
    static class Autostart
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", Name = "M Hub", OldName = "MC Hub"; // OldName: before 0.16
        static string Line => $"\"{System.Reflection.Assembly.GetExecutingAssembly().Location}\" --tray";
        public static string Command { get { using var k = Registry.CurrentUser.OpenSubKey(Run); return k?.GetValue(Name) as string; } }
        // 02 on, 03 off; Windows writes other even and odd numbers too
        public static bool On { get { if (Command == null) return false; using var k = Registry.CurrentUser.OpenSubKey(Approved); return !(k?.GetValue(Name) is byte[] b) || b.Length == 0 || (b[0] & 1) == 0; } }
        public static void Enable()
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.SetValue(Name, Line);
            using (var a = Registry.CurrentUser.CreateSubKey(Approved)) a.SetValue(Name, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        }
        public static void Disable() { var b = new byte[12]; b[0] = 3; BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(b, 4); using var a = Registry.CurrentUser.CreateSubKey(Approved); a.SetValue(Name, b, RegistryValueKind.Binary); } // with the time it was switched off, as Task Manager writes it
        public static void Remove()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Run, true)) k?.DeleteValue(Name, false);
            using (var a = Registry.CurrentUser.OpenSubKey(Approved, true)) a?.DeleteValue(Name, false);
        }
        /// <summary>After the folder was moved, the entry would start nothing, so it follows this copy.</summary>
        public static void Repoint()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Run, true); using var a = Registry.CurrentUser.OpenSubKey(Approved, true);
                if (k?.GetValue(OldName) != null) // the entry from before the rename carries over, switched on or off as it was
                {
                    k.SetValue(Name, Line); k.DeleteValue(OldName, false);
                    if (a?.GetValue(OldName) is byte[] state) { a.SetValue(Name, state, RegistryValueKind.Binary); a.DeleteValue(OldName, false); }
                }
            }
            catch (Exception x) when (x is ArgumentException || x is UnauthorizedAccessException || x is System.Security.SecurityException || x is IOException) { }
            var c = Command; if (c == null || c == Line) return; var exe = c.StartsWith("\"") ? c.Split('"')[1] : c.Split(' ')[0];
            try { if (!File.Exists(exe)) using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.SetValue(Name, Line); } catch (Exception x) when (x is ArgumentException || x is UnauthorizedAccessException || x is System.Security.SecurityException) { }
        }
    }
}
