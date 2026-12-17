using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.11.1")]
[assembly: System.Reflection.AssemblyTitle("Mouse9")]
[assembly: System.Reflection.AssemblyProduct("Mouse9")]

namespace Mouse9
{
    public partial class App : Application
    {
        public Config Cfg; public Engine Engine; public Input Input;
        Forms.NotifyIcon tray; MainWindow window; Mutex single; DispatcherTimer backupTimer; bool dirty; List<string> undo = new List<string>(); string saved;
        public string LastBackupProblem { get; private set; }
        public DateTime? LastBackup { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            string Arg(string n) { int i = Array.IndexOf(e.Args, n); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
            if (Arg("--data") is string dir) Store.Dir = Path.GetFullPath(dir);
            if (Arg("--selftest") is string report) { Shutdown(SelfTest.Run(report, Arg("--old"))); return; }

            var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Mouse9.Show" + Store.Dir.GetHashCode());
            single = new Mutex(true, "Mouse9.Single" + Store.Dir.GetHashCode(), out bool first);
            if (!first && CloseOlderBuild()) try { first = single.WaitOne(5000); } catch (AbandonedMutexException) { first = true; } // "abandoned" means it is ours now
            if (!first && e.Args.Contains("--restart")) try { first = single.WaitOne(15000); } catch (AbandonedMutexException) { first = true; }
            if (!first) { show.Set(); Shutdown(); return; } // already running: bring that window up
            ThreadPool.RegisterWaitForSingleObject(show, (s, t) => Dispatcher.BeginInvoke(new Action(ShowWindow)), null, -1, false);
            DispatcherUnhandledException += (s, x) => { x.Handled = true; Log(x.Exception.ToString()); MessageBox.Show("Something went wrong: " + x.Exception.Message, "Mouse9"); };

            bool fresh = !Store.Exists; Cfg = Store.Load(out var problem);
            if (fresh && Arg("--data") == null)
            {
                Cfg.BackupFolder = Store.DefaultBackupFolder(); var b = Store.Backups(Cfg.BackupFolder).FirstOrDefault();
                if (b != null && MessageBox.Show($"A Mouse9 backup from {b.LastWriteTime:g} was found in your cloud folder. Restore it?", "Mouse9", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    try { var folder = Cfg.BackupFolder; Cfg = Store.FromJson(File.ReadAllText(b.FullName)); Cfg.BackupFolder = folder; } catch (Exception x) { problem = "The backup could not be read: " + x.Message; }
                Store.Save(Cfg);
            }
            saved = Store.ToJson(Cfg); Engine = new Engine(Cfg); Input = new Input(Engine);
            Input.AppActivated += p => Engine.AppActivated(p); Input.CheckForeground();
            Engine.Failed += m => Dispatcher.BeginInvoke(new Action(() => tray.ShowBalloonTip(4000, "Mouse9", "An action could not run: " + m, Forms.ToolTipIcon.Warning)));
            backupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; backupTimer.Tick += (s, a) => { backupTimer.Stop(); BackupNow(); };

            tray = new Forms.NotifyIcon { Text = "Mouse9", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
            using (var i = GetResourceStream(new Uri("Mouse9.ico", UriKind.Relative)).Stream) tray.Icon = new System.Drawing.Icon(i);
            tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };
            tray.ContextMenuStrip.Opening += (s, a) => { a.Cancel = false; FillMenu(); };
            Engine.ProfileChanged += p => Dispatcher.BeginInvoke(new Action(() => { if (tray != null) tray.Text = ("Mouse9: " + (Engine.Paused ? "paused" : p.Name)) is var t && t.Length > 63 ? t.Substring(0, 63) : t; }));
            SessionEnding += (s, a) => Quit();
            if (!e.Args.Contains("--tray")) ShowWindow();
            if (problem != null) MessageBox.Show(problem, "Mouse9");
            backupTimer.Start(); // catches up if the last run ended before its backup; does nothing when the newest one already matches
        }

        /// <summary>Ends a running Mouse9 that was started from this same file before the file was updated. Settings are saved on every edit, so nothing is lost.</summary>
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
            m.Add("Open Mouse9", null, (s, a) => ShowWindow()); m.Add(new Forms.ToolStripSeparator());
            foreach (var p in Cfg.Profiles.Take(30))
                ((Forms.ToolStripMenuItem)m.Add(p.Name, null, (s, a) => { Cfg.AutoSwitch = false; Changed(); Engine.Switch(p.Id); window?.RefreshAll(); })).Checked = p.Id == Engine.Current.Id; // picking one by hand keeps it
            m.Add(new Forms.ToolStripSeparator());
            ((Forms.ToolStripMenuItem)m.Add("Switch with active app", null, (s, a) => { Cfg.AutoSwitch = !Cfg.AutoSwitch; Changed(); Input.CheckForeground(); window?.RefreshAll(); })).Checked = Cfg.AutoSwitch;
            ((Forms.ToolStripMenuItem)m.Add("Pause all assignments", null, (s, a) => Engine.Paused = !Engine.Paused)).Checked = Engine.Paused;
            m.Add("Stop running macros", null, (s, a) => Engine.StopMacros()); m.Add(new Forms.ToolStripSeparator());
            m.Add("Exit", null, (s, a) => Quit());
        }

        public void ShowWindow()
        {
            if (window == null) { window = new MainWindow(this); window.Closed += (s, a) => window = null; }
            window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal; window.Activate();
        }

        /// <summary>Saves, applies and schedules a backup. Call after every edit.</summary>
        public void Changed()
        {
            var now = Store.ToJson(Cfg); if (now != saved) { undo.Add(saved); if (undo.Count > 50) undo.RemoveAt(0); saved = now; }
            try { Store.Save(Cfg); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { MessageBox.Show("Your change could not be saved: " + x.Message, "Mouse9"); }
            Engine.Load(Cfg); dirty = true; backupTimer.Stop(); backupTimer.Start();
        }
        /// <summary>Takes back the last edit. Settings that are not edits stay: auto switch, the backup folder and what the button check learned.</summary>
        public bool Undo()
        {
            while (undo.Count > 0)
            {
                var c = Store.FromJson(undo[undo.Count - 1]); undo.RemoveAt(undo.Count - 1); c.AutoSwitch = Cfg.AutoSwitch; c.BackupFolder = Cfg.BackupFolder; c.Signals = Cfg.Signals;
                var json = Store.ToJson(c); if (json == saved) continue; Cfg = c; saved = json; Changed(); return true;
            }
            return false;
        }
        public static bool IsAdmin => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        public bool RestartAsAdmin()
        {
            try { Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--restart") { UseShellExecute = true, Verb = "runas" })?.Dispose(); } catch (System.ComponentModel.Win32Exception) { return false; } // refused
            Quit(); return true;
        }
        public string BackupNow()
        {
            try { var f = Store.Backup(Cfg); dirty = false; LastBackupProblem = null; LastBackup = DateTime.Now; return f; }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is NotSupportedException) { LastBackupProblem = x.Message; Log("Backup: " + x.Message); return null; }
        }
        public static void Log(string s) { try { Directory.CreateDirectory(Store.Dir); File.AppendAllText(Path.Combine(Store.Dir, "log.txt"), DateTime.Now.ToString("s") + " " + s + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        void Quit()
        {
            if (tray == null) return;
            tray.Dispose(); tray = null; if (dirty) BackupNow();
            Input.Dispose(); Engine.Dispose(); Shutdown();
        }
    }
}
