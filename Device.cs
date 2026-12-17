using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MCHub
{
    /// <summary>
    /// A Mad Catz device: Devices/&lt;Id&gt;/device.json and one drawing per view. CONTRIBUTING.md explains every field.
    /// Every folder in Devices is built into MCHub.exe. A Devices folder next to MCHub.exe adds devices, or replaces a built-in one with the same folder name, without building.
    /// </summary>
    public class Device
    {
        public class Control { public string Id { get; set; } public string Name { get; set; } public string Icon { get; set; } public bool Turns { get; set; } }
        public class Label { public string Title { get; set; } public string Side { get; set; } public string Pin { get; set; } public List<string> Controls { get; set; } }
        public class View { public string Name { get; set; } public string Art { get; set; } public double LabelOverlap { get; set; } public List<Label> Labels { get; set; } }

        [ScriptIgnore] public string Id { get; private set; }       // the folder name; saved in settings, so never rename a published device
        [ScriptIgnore] public string Source { get; private set; }   // "built in" or a folder, for messages
        public string Name { get; set; }
        public string VendorId { get; set; } = "0738";
        public List<string> ProductIds { get; set; }
        public string BluetoothName { get; set; }
        public string VendorChannel { get; set; }
        public List<string> Buttons { get; set; }
        public List<Control> Controls { get; set; }
        public List<View> Views { get; set; }
        Func<string, Stream> open; Regex match;

        // Shared ids, so a profile works the same on every device. Their names and icons need not be repeated in device.json.
        static readonly Dictionary<string, Control> Standard = new[]
        {
            new Control { Id = "Left", Name = "Left click" }, new Control { Id = "Right", Name = "Right click" }, new Control { Id = "Middle", Name = "Wheel click", Icon = "click" },
            new Control { Id = "WheelUp", Name = "Wheel up", Icon = "up", Turns = true }, new Control { Id = "WheelDown", Name = "Wheel down", Icon = "down", Turns = true },
            new Control { Id = "TiltLeft", Name = "Wheel tilt left", Icon = "left", Turns = true }, new Control { Id = "TiltRight", Name = "Wheel tilt right", Icon = "right", Turns = true },
            new Control { Id = "Back", Name = "Back" }, new Control { Id = "Forward", Name = "Forward" },
        }.ToDictionary(c => c.Id);
        // Windows reports the wheel the same way for every mouse.
        static readonly Dictionary<string, string> WheelSignals = new Dictionary<string, string> { ["w+"] = "WheelUp", ["w-"] = "WheelDown", ["hw-"] = "TiltLeft", ["hw+"] = "TiltRight" };

        /// <summary>Device files that could not be used, with the reason.</summary>
        public static readonly List<string> Problems = new List<string>();
        /// <summary>Control ids of every device, so settings keep the assignments of a device that isn't shown.</summary>
        public static readonly HashSet<string> KnownIds = new HashSet<string>();
        public static readonly List<Device> All = LoadAll();
        /// <summary>The device the window shows and the mouse hook listens to.</summary>
        public static Device Active { get; private set; } = All[0];
        public static event Action Changed;

        public Stream Open(string file) => open(file);
        public bool Matches(string hidPath) => match.IsMatch(hidPath);
        public Control Get(string id) => Controls.FirstOrDefault(c => c.Id == id);
        public string NameOf(string id) => Get(id)?.Name ?? (Standard.TryGetValue(id, out var s) ? s.Name : id);
        public View ViewOf(string id) => Views.FirstOrDefault(v => v.Labels.Any(l => l.Controls.Contains(id))) ?? Views[0];
        public static string Glyph(string icon) => icon == "up" ? "" : icon == "down" ? "" : icon == "left" ? "" : icon == "right" ? "" : "";
        /// <summary>signal -> control until the button check learns otherwise: b1, b2, ... in the order of "buttons", and the wheel.</summary>
        [ScriptIgnore] public Dictionary<string, string> Defaults { get; private set; }

        /// <summary>Shows the chosen device while it is connected, else a connected one, else the chosen one.</summary>
        public static void Use(Config c, IList<string> paths)
        {
            bool On(Device d) => paths.Any(d.Matches); var chosen = All.FirstOrDefault(d => d.Id == c.DeviceId);
            Select(chosen != null && On(chosen) ? chosen : All.FirstOrDefault(On) ?? chosen ?? All[0], c);
        }
        public static void Select(Device d, Config c) { c.DeviceId = d.Id; if (d == Active) return; Active = d; Changed?.Invoke(); }

        static List<Device> LoadAll()
        {
            var found = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase); var asm = typeof(Device).Assembly;
            var res = asm.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/'), n => n);
            foreach (var n in res.Keys.Where(n => n.StartsWith("Devices/") && n.EndsWith("/device.json")))
            {
                var dir = n.Substring(0, n.Length - "device.json".Length);
                Add(found, dir.Split('/')[1], "built in", f => res.TryGetValue(dir + f, out var r) ? asm.GetManifestResourceStream(r) : throw new FileNotFoundException(f + " is not in the device folder"));
            }
            var disk = Path.Combine(Store.AppFolder, "Devices");
            if (Directory.Exists(disk)) foreach (var d in Directory.GetDirectories(disk).Where(d => File.Exists(Path.Combine(d, "device.json"))))
                Add(found, Path.GetFileName(d), d, f => File.OpenRead(Path.Combine(d, f)));
            return found.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        internal static void Add(Dictionary<string, Device> to, string id, string source, Func<string, Stream> open)
        {
            try
            {
                string json; using (var r = new StreamReader(open("device.json"))) json = r.ReadToEnd();
                var d = new JavaScriptSerializer().Deserialize<Device>(json) ?? throw new InvalidDataException("the file is empty");
                d.Id = id; d.Source = source; d.open = open; d.Check(); to[id] = d; KnownIds.UnionWith(d.Controls.Select(c => c.Id)); // a working folder next to the exe replaces the built-in one
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException || e is InvalidDataException)
            { Problems.Add($"{id} ({source}): {e.Message}"); }
        }

        // Every mistake gets a message that says what to fix, because this is what contributors see first.
        void Check()
        {
            void Need(bool ok, string what) { if (!ok) throw new InvalidDataException(what); }
            bool Hex(string s) => Regex.IsMatch(s ?? "", "^[0-9A-Fa-f]{4}$");
            Need(!string.IsNullOrWhiteSpace(Name), "\"name\" is missing");
            Need(Hex(VendorId), "\"vendorId\" must be 4 hex digits, such as 0738");
            ProductIds ??= new List<string>(); Need(ProductIds.Count > 0 && ProductIds.All(Hex), "\"productIds\" needs at least one product id of 4 hex digits, such as 1715");
            BluetoothName ??= ""; VendorChannel ??= ""; Buttons = (Buttons ?? new List<string>()).Select(b => b ?? "").ToList(); Controls ??= new List<Control>(); Views ??= new List<View>();
            foreach (var c in Controls)
            {
                Need(!string.IsNullOrWhiteSpace(c?.Id), "a control has no \"id\"");
                if (Standard.TryGetValue(c.Id, out var s)) { c.Name ??= s.Name; c.Icon ??= s.Icon; c.Turns |= s.Turns; }
                Need(!string.IsNullOrWhiteSpace(c.Name), $"control {c.Id} needs a \"name\"");
            }
            var ids = Controls.Select(c => c.Id).ToList(); var twice = ids.GroupBy(x => x).FirstOrDefault(g => g.Count() > 1); Need(twice == null, $"control {twice?.Key} is listed twice");
            foreach (var b in Buttons) Need(b == "" || ids.Contains(b), $"\"buttons\" names {b}, which is not in \"controls\". Use \"\" for a HID button that isn't used");
            Need(Views.Count > 0, "\"views\" needs at least one view");
            foreach (var v in Views)
            {
                Need(!string.IsNullOrWhiteSpace(v?.Name) && !string.IsNullOrWhiteSpace(v.Art), "every view needs a \"name\" and an \"art\" file"); v.Labels ??= new List<Label>();
                foreach (var l in v.Labels)
                {
                    Need(!string.IsNullOrWhiteSpace(l?.Title) && l.Controls?.Count > 0, $"every label in view {v.Name} needs a \"title\" and \"controls\"");
                    foreach (var c in l.Controls) Need(ids.Contains(c), $"label \"{l.Title}\" names {c}, which is not in \"controls\"");
                    l.Side ??= "left"; Need(l.Side == "left" || l.Side == "right", $"label \"{l.Title}\": \"side\" is left or right"); l.Pin ??= l.Controls[0];
                }
            }
            var labelled = Views.SelectMany(v => v.Labels).SelectMany(l => l.Controls).ToList();
            foreach (var c in ids) Need(labelled.Count(x => x == c) == 1, labelled.Contains(c) ? $"control {c} has more than one label" : $"control {c} has no label, so it can't be picked");
            Defaults = Buttons.Select((c, i) => (s: "b" + (i + 1), c)).Where(x => x.c != "").Concat(WheelSignals.Where(w => ids.Contains(w.Value)).Select(w => (s: w.Key, c: w.Value))).ToDictionary(x => x.s, x => x.c);
            match = new Regex($@"vid(&0[12]|_){VendorId}[&_]pid[&_]({string.Join("|", ProductIds)})", RegexOptions.IgnoreCase); // USB writes vid_0738&pid_1715, Bluetooth vid&020738_pid&1715
        }

        /// <summary>Loads each drawing and compares it with device.json. broken: a drawing can't be shown at all.</summary>
        public List<string> CheckDrawings(out bool broken)
        {
            var r = new List<string>(); broken = false;
            foreach (var v in Views)
            {
                SvgArt a;
                try { a = new SvgArt(this, v.Art); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { r.Add($"{v.Art} can't be shown: {e.Message}"); broken = true; continue; }
                foreach (var l in v.Labels) if (!a.Pins.ContainsKey(l.Pin)) r.Add($"{v.Art} has no data-pin on data-control=\"{l.Pin}\", where the line of \"{l.Title}\" ends");
                foreach (var id in a.Parts.Keys) if (Get(id) == null) r.Add($"{v.Art}: data-control=\"{id}\" is not in \"controls\"");
                if (a.Skipped.Count > 0) r.Add($"{v.Art}: {string.Join(", ", a.Skipped.Distinct())} left out. Only <path> and <circle> directly inside <svg> are drawn");
            }
            return r;
        }
        /// <summary>Loads every drawing once. A device that can't be drawn is left out; smaller mistakes are only reported.</summary>
        public static void Verify()
        {
            foreach (var d in All.ToList()) { var p = d.CheckDrawings(out bool broken); Problems.AddRange(p.Select(x => $"{d.Id} ({d.Source}): {x}")); if (broken && All.Count > 1) All.Remove(d); }
            if (!All.Contains(Active)) Active = All[0];
        }
    }
}
