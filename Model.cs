using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MCHub
{
    // Enum numbers are the file format: never renumber.
    public enum Kind { Default = 0, Disabled = 1, Keys = 2, Mouse = 3, Macro = 4, Text = 5, Launch = 6, Profile = 7, Shift = 8, Precision = 9 }
    public enum StepType { KeyDown = 0, KeyUp = 1, MouseDown = 2, MouseUp = 3, Wheel = 4, HWheel = 5, Delay = 6, Text = 7, Launch = 8 }
    public enum MacroMode { Once = 0, WhileHeld = 1, Toggle = 2, Sequence = 3 }

    public class Binding
    {
        public Kind Kind { get; set; }
        public List<int> Keys { get; set; } = new List<int>();   // virtual keys, pressed in order and released in reverse
        public string Value { get; set; } = "";                  // mouse action, macro id, text, path, profile id or precision speed
        public string Label { get; set; } = "";
    }
    public class Step
    {
        public StepType Type { get; set; }
        public int Code { get; set; }                            // virtual key, mouse button 1-5, wheel delta or milliseconds
        public string Text { get; set; } = "";
    }
    public class Macro
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "New macro";
        public MacroMode Mode { get; set; }
        public int RepeatDelay { get; set; } = 50;
        public List<Step> Press { get; set; } = new List<Step>();
        public List<Step> Hold { get; set; } = new List<Step>();      // Sequence only
        public List<Step> Release { get; set; } = new List<Step>();   // Sequence only
    }
    public class Profile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "New profile";
        public bool Off { get; set; }                                 // kept, but never used: its apps get the default profile. The default can't be off
        public List<string> Apps { get; set; } = new List<string>();  // executables, as full paths or just file names
        public int PointerSpeed { get; set; }                         // 1-20, 0 = leave Windows setting alone
        public int Dpi { get; set; }                                  // 50-4000 in steps of 50, for mice with M Hub's driver; 0 = the sensor's own
        public bool KeyGap { get; set; } = true;                      // the keys of a shortcut go 15 ms apart, which Remote Desktop needs; off for games
        public Dictionary<string, Binding> Buttons { get; set; } = new Dictionary<string, Binding>();
        public Dictionary<string, Binding> Shift { get; set; } = new Dictionary<string, Binding>();
    }
    public class Config
    {
        public int Version { get; set; } = 1;
        public bool AutoSwitch { get; set; } = true;
        public bool AutoUpdate { get; set; }                         // off: M Hub only goes online when the user checks for updates
        public string DefaultProfile { get; set; } = "";
        public string BackupFolder { get; set; } = "";
        public string DeviceId { get; set; } = "";                 // the device last shown, a folder name in Devices
        public List<Profile> Profiles { get; set; } = new List<Profile>();
        public List<Macro> Macros { get; set; } = new List<Macro>();
        public Dictionary<string, string> Signals { get; set; } = new Dictionary<string, string>(); // hardware signal -> control, learned by the button check

        public Profile Default => Profiles.FirstOrDefault(p => p.Id == DefaultProfile) ?? Profiles[0];
        public Macro FindMacro(string id) => Macros.FirstOrDefault(m => m.Id == id);
        // The exact file wins; otherwise the file name decides, so a profile survives an update that moves the app to another folder.
        public Profile ForApp(string exe) => Profiles.FirstOrDefault(p => p.Apps.Any(a => Eq(a, exe))) ?? Profiles.FirstOrDefault(p => p.Apps.Any(a => Eq(Path.GetFileName(a), Path.GetFileName(exe))));
        public Profile LinkedTo(string exe) => Profiles.FirstOrDefault(p => p.Apps.Any(a => SameApp(a, exe)));
        public static bool SameApp(string a, string b) => Path.IsPathRooted(a) && Path.IsPathRooted(b) ? Eq(a, b) : Eq(Path.GetFileName(a), Path.GetFileName(b));
        static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // Anything can arrive from a hand-edited or restored file, so make it safe to use.
        public Config Normalise()
        {
            Profiles = Profiles?.Where(p => p != null).ToList() ?? new List<Profile>();
            Macros = Macros?.Where(m => m != null).ToList() ?? new List<Macro>();
            if (Profiles.Count == 0) Profiles.Add(new Profile { Name = "Desktop" });
            foreach (var p in Profiles)
            {
                p.Id ??= Guid.NewGuid().ToString("N"); p.Name ??= "Profile"; p.Apps = (p.Apps ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a) && a.IndexOfAny(Path.GetInvalidPathChars()) < 0).ToList();
                p.PointerSpeed = Math.Max(0, Math.Min(20, p.PointerSpeed)); p.Dpi = Math.Max(0, Math.Min(4000, p.Dpi / 50 * 50));
                p.Buttons = Clean(p.Buttons); p.Shift = Clean(p.Shift);
            }
            foreach (var m in Macros)
            {
                m.Id ??= Guid.NewGuid().ToString("N"); m.Name ??= "Macro"; m.RepeatDelay = Math.Max(1, m.RepeatDelay);
                m.Press = (m.Press ?? new List<Step>()).Where(s => s != null).ToList();
                m.Hold = (m.Hold ?? new List<Step>()).Where(s => s != null).ToList();
                m.Release = (m.Release ?? new List<Step>()).Where(s => s != null).ToList();
            }
            DefaultProfile = Default.Id; Default.Off = false;
            BackupFolder ??= "";
            Signals ??= new Dictionary<string, string>();
            DeviceId ??= "";
            // Before 0.13 the M.O.U.S.9 was the only device and every signal was stored. Now a signal names its device, and only what the button check changed is kept.
            var mous9 = Device.All.FirstOrDefault(d => d.Id == "MOUS9")?.Defaults;
            foreach (var k in Signals.Keys.Where(k => !k.Contains(' ')).ToList()) { var v = Signals[k]; Signals.Remove(k); if (mous9 == null || !mous9.TryGetValue(k, out var d) || d != v) Signals["MOUS9 " + k] = v; }
            return this;
        }
        static Dictionary<string, Binding> Clean(Dictionary<string, Binding> d)
        {
            var r = new Dictionary<string, Binding>();
            foreach (var kv in d ?? r)
                if (kv.Value != null && Device.KnownIds.Contains(kv.Key)) { kv.Value.Keys ??= new List<int>(); kv.Value.Value ??= ""; kv.Value.Label ??= ""; r[kv.Key] = kv.Value; }
            return r;
        }
    }

    public static class Store
    {
        public static readonly string AppFolder = Path.GetDirectoryName(typeof(Store).Assembly.Location);
        /// <summary>Where settings are saved. Init picks it at start-up; --data points it elsewhere.</summary>
        public static string Dir = AppFolder;
        public static bool Fallback { get; private set; } // the folder of MHub.exe can't be written to
        /// <summary>Settings sit next to MHub.exe, so the folder can be moved, and updated by unpacking a new version into it. Where it can't be written to, as in Program Files, they go to %APPDATA%\M Hub.</summary>
        public static void Init()
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            try { var t = Path.Combine(AppFolder, "write-test.tmp"); File.WriteAllText(t, ""); File.Delete(t); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Dir = Path.Combine(roaming, "M Hub"); Fallback = true; }
            foreach (var name in new[] { "MC Hub", "Mouse9" }) // where this app kept its settings when it was called MC Hub (0.13-0.15) or Mouse9, and the folder of the exe could not be written to
            {
                var old = Path.Combine(roaming, name);
                if (!Exists && File.Exists(Path.Combine(old, "config.json")))
                    try { Directory.CreateDirectory(Dir); foreach (var f in new[] { "config.json", "config.json.bak", "button-check.json" }) if (File.Exists(Path.Combine(old, f))) File.Copy(Path.Combine(old, f), Path.Combine(Dir, f), true); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { App.Log($"Settings of {name} were not copied: " + e.Message); }
            }
        }
        static string FilePath => Path.Combine(Dir, "config.json");
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public const int KeepBackups = 30;

        public static string ToJson(Config c) => Js.Serialize(c);
        public static Config FromJson(string s) => (Js.Deserialize<Config>(s) ?? throw new InvalidDataException("The file is empty.")).Normalise();
        public static Config Clone(Config c) => FromJson(ToJson(c));
        public static T Copy<T>(T o) => Js.Deserialize<T>(Js.Serialize(o));
        public static bool Exists => File.Exists(FilePath);

        /// <summary>One profile with the macros it uses, in the same format as the settings.</summary>
        public static Config Pack(Profile p, Config from)
        {
            var used = p.Buttons.Values.Concat(p.Shift.Values).Where(b => b.Kind == Kind.Macro).Select(b => b.Value).ToList();
            return new Config { Profiles = { Copy(p) }, Macros = from.Macros.Where(m => used.Contains(m.Id)).ToList(), DefaultProfile = p.Id };
        }
        /// <summary>Adds a packed profile under new ids, so importing twice makes two copies. Apps that already have a profile keep it.</summary>
        public static Profile Unpack(string json, Config to)
        {
            var c = FromJson(json); var p = c.Default; p.Id = Guid.NewGuid().ToString("N"); p.Apps.RemoveAll(a => to.LinkedTo(a) != null);
            foreach (var m in c.Macros)
            {
                var old = m.Id; m.Id = Guid.NewGuid().ToString("N"); var users = p.Buttons.Values.Concat(p.Shift.Values).Where(b => b.Kind == Kind.Macro && b.Value == old).ToList(); if (users.Count == 0) continue;
                foreach (var b in users) b.Value = m.Id; to.Macros.Add(m);
            }
            to.Profiles.Add(p); return p;
        }

        public static Config Load(out string problem)
        {
            problem = null;
            foreach (var f in new[] { FilePath, FilePath + ".bak" })
            {
                if (!File.Exists(f)) continue;
                try { var c = FromJson(File.ReadAllText(f)); if (problem != null) problem = "Your settings file was damaged, so the previous save was loaded. The damaged file was kept."; return c; }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    problem = "Your settings file could not be read (" + e.Message + "). It was kept, and a fresh one was started.";
                    try { File.Copy(f, f + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch (IOException) { }
                }
            }
            return new Config().Normalise();
        }

        public static void Save(Config c)
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            WriteDurable(tmp, ToJson(c));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak"); else File.Move(tmp, FilePath);
        }
        static void WriteDurable(string path, string text)
        {
            using var f = new FileStream(path, FileMode.Create, FileAccess.Write);
            var b = new UTF8Encoding(false).GetBytes(text); f.Write(b, 0, b.Length); f.Flush(true);
        }

        public static string DefaultBackupFolder()
        {
            var od = Environment.GetEnvironmentVariable("OneDrive");
            if (string.IsNullOrEmpty(od) || !Directory.Exists(od)) return "";
            string now = Path.Combine(od, "Backups", "M Hub"), before = Path.Combine(od, "Backups", "MC Hub"); // before 0.16
            return !Directory.Exists(now) && Directory.Exists(before) ? before : now;
        }
        static readonly Regex Mine = new Regex(@"^(mchub|mouse9)-(.+)-\d{8}-\d{6}\.json$", RegexOptions.IgnoreCase); // mouse9: before 0.13
        public static string PcOf(string file) => Mine.Match(file).Groups[2].Value;
        public static List<FileInfo> Backups(string folder) =>
            string.IsNullOrEmpty(folder) || !Directory.Exists(folder) ? new List<FileInfo>()
            : new DirectoryInfo(folder).GetFiles("*.json").Where(f => Mine.IsMatch(f.Name)).OrderByDescending(f => f.Name.Substring(f.Name.Length - 20)).ToList();

        // Returns the new file, or null when the newest backup from this PC already matches.
        public static string Backup(Config c)
        {
            if (string.IsNullOrEmpty(c.BackupFolder)) return null;
            Directory.CreateDirectory(c.BackupFolder);
            var json = ToJson(c); var prefix = "mchub-" + Environment.MachineName + "-";
            var own = Backups(c.BackupFolder).Where(f => string.Equals(PcOf(f.Name), Environment.MachineName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (own.Count > 0 && File.ReadAllText(own[0].FullName) == json) return null;
            var path = Path.Combine(c.BackupFolder, prefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
            WriteDurable(path, json);
            foreach (var old in own.Skip(KeepBackups - 1)) try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return path;
        }
    }
}
