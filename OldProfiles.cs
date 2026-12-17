using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MCHub
{
    /// <summary>Reads the original Mad Catz .pr0 profiles.</summary>
    public static class OldProfiles
    {
        static readonly Dictionary<string, string> KnownApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Adobe Photoshop"] = "Photoshop.exe", ["Autodesk Inventor"] = "Inventor.exe", ["Chrome"] = "chrome.exe", ["Google Chrome"] = "chrome.exe", ["Explorer"] = "explorer.exe",
            ["Microsoft Notepad"] = "notepad.exe", ["Microsoft Systemconfig"] = "msconfig.exe", ["Microsoft Visual Studio"] = "devenv.exe", ["Mozilla Firefox"] = "firefox.exe",
            ["Spotify"] = "Spotify.exe", ["Task Manager"] = "Taskmgr.exe", ["Visual Studio Code"] = "Code.exe", ["VLC Player"] = "vlc.exe", ["Windows Command Line"] = "cmd.exe",
            ["Windows Media Player"] = "wmplayer.exe", ["Windows Photoanzeige"] = "Photos.exe", ["Winrar"] = "WinRAR.exe"
        };
        static readonly Dictionary<int, int> Consumer = new Dictionary<int, int>
        { [0xE9] = 0xAF, [0xEA] = 0xAE, [0xE2] = 0xAD, [0xCD] = 0xB3, [0xB5] = 0xB0, [0xB6] = 0xB1, [0xB7] = 0xB2, [0x223] = 0xAC, [0x224] = 0xA6, [0x225] = 0xA7, [0x227] = 0xA8, [0x221] = 0xAA, [0x18A] = 0xB4, [0x192] = 0xB7 };

        // HID keyboard usages 0x04.. to set-1 scan codes (0x100 = extended key)
        static readonly int[] Scan = {
            0x1E,0x30,0x2E,0x20,0x12,0x21,0x22,0x23,0x17,0x24,0x25,0x26,0x32,0x31,0x18,0x19,0x10,0x13,0x1F,0x14,0x16,0x2F,0x11,0x2D,0x15,0x2C, // A-Z
            0x02,0x03,0x04,0x05,0x06,0x07,0x08,0x09,0x0A,0x0B,0x1C,0x01,0x0E,0x0F,0x39,0x0C,0x0D,0x1A,0x1B,0x2B,0x2B,0x27,0x28,0x29,0x33,0x34,0x35,0x3A, // 1..CapsLock
            0x3B,0x3C,0x3D,0x3E,0x3F,0x40,0x41,0x42,0x43,0x44,0x57,0x58 }; // F1-F12
        static readonly Dictionary<int, int> FixedVk = new Dictionary<int, int>
        {
            [0x46] = 0x2C, [0x47] = 0x91, [0x48] = 0x13, [0x49] = 0x2D, [0x4A] = 0x24, [0x4B] = 0x21, [0x4C] = 0x2E, [0x4D] = 0x23, [0x4E] = 0x22, [0x4F] = 0x27, [0x50] = 0x25, [0x51] = 0x28, [0x52] = 0x26,
            [0x53] = 0x90, [0x54] = 0x6F, [0x55] = 0x6A, [0x56] = 0x6D, [0x57] = 0x6B, [0x58] = 0x0D, [0x59] = 0x61, [0x5A] = 0x62, [0x5B] = 0x63, [0x5C] = 0x64, [0x5D] = 0x65, [0x5E] = 0x66, [0x5F] = 0x67, [0x60] = 0x68, [0x61] = 0x69, [0x62] = 0x60, [0x63] = 0x6E,
            [0x65] = 0x5D, [0xE0] = 0xA2, [0xE1] = 0xA0, [0xE2] = 0xA4, [0xE3] = 0x5B, [0xE4] = 0xA3, [0xE5] = 0xA1, [0xE6] = 0xA5, [0xE7] = 0x5C
        };
        // The old files store key positions, so go through the scan code and the user's own layout (US "Y" is "Z" on a German keyboard).
        public static int VkFromHid(int usage)
        {
            if (FixedVk.TryGetValue(usage, out var vk)) return vk;
            if (usage == 0x64) return (int)Native.MapVirtualKey(0x56, 3);
            int i = usage - 4;
            return i >= 0 && i < Scan.Length ? (int)Native.MapVirtualKey((uint)Scan[i], 3) : 0;
        }

        class Node { public string Text; public List<Node> Kids = new List<Node>(); public string Tag => Regex.Match(Text, @"^\w+").Value; public string this[string k] { get { var m = Regex.Match(Text, @"(?:^|\s)" + k + @"=(?:'([^']*)'|(\S+))"); return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value; } }
            public IEnumerable<Node> All(string tag) => Kids.SelectMany(k => (k.Tag == tag ? new[] { k } : new Node[0]).Concat(k.All(tag))); }

        static Node Parse(string s)
        {
            var root = new Node { Text = "" }; var stack = new Stack<Node>(); stack.Push(root);
            int i = 0; var sb = new StringBuilder(); bool quote = false;
            void Flush() { var t = sb.ToString().Trim(); sb.Clear(); if (t.Length > 0 && stack.Peek() != root && stack.Peek().Text == null) stack.Peek().Text = t; }
            for (; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\'') quote = !quote;
                if (!quote && ch == '[') { Flush(); var n = new Node(); stack.Peek().Kids.Add(n); stack.Push(n); }
                else if (!quote && ch == ']') { Flush(); var n = stack.Count > 1 ? stack.Pop() : root; n.Text ??= ""; }
                else sb.Append(ch);
            }
            foreach (var n in stack) n.Text ??= "";
            return root;
        }
        static int Num(string s) { if (s == null) return 0; try { return unchecked((int)(s.StartsWith("0x") ? Convert.ToUInt32(s.Substring(2), 16) : uint.Parse(s))); } catch (Exception e) when (e is FormatException || e is OverflowException) { return 0; } }

        public static Profile Read(string path, List<Macro> macros)
        {
            var text = File.ReadAllText(path, Encoding.Unicode).TrimStart('﻿');
            if (!text.StartsWith("[profile=")) throw new InvalidDataException("not a readable Mad Catz profile");
            int art = text.IndexOf("[blasts", StringComparison.Ordinal); if (art > 0) text = text.Substring(0, art); // embedded icons
            var root = Parse(text); var name = Path.GetFileNameWithoutExtension(path);
            var p = new Profile { Name = name };
            if (KnownApps.TryGetValue(name, out var exe)) p.Apps.Add(exe);
            var commands = root.All("actioncommand").Where(c => c["actioncommand"] != null).GroupBy(c => c["actioncommand"]).ToDictionary(g => g.Key, g => g.First());
            foreach (var b in root.All("assignments").SelectMany(a => a.All("button")))
            {
                int n = Num(b["button"]) & 0xFFFF; var band = b.All("band").FirstOrDefault();
                var buttons = Device.Active.Buttons; // the old software numbered the buttons as the device reports them
                if (n < 1 || n > buttons.Count || buttons[n - 1] == "" || band?["command"] == null || !commands.TryGetValue(band["command"], out var cmd)) continue;
                var bind = Convert_(cmd, name, macros); if (bind != null) p.Buttons[buttons[n - 1]] = bind;
            }
            return p;
        }

        static Binding Convert_(Node cmd, string profile, List<Macro> macros)
        {
            var press = new List<Step>(); var hold = new List<Step>(); var release = new List<Step>(); bool held = false;
            foreach (var block in cmd.All("actionblock"))
            {
                var to = block["type"] == "repeat" ? hold : block["type"] == "release" ? release : press;
                if (to == press && block["actionblock"] != "macro") held = true;
                foreach (var a in block.All("action"))
                {
                    int u = Num(a["usage"]), page = Num(a["page"]), v = Num(a["value"]); string dev = a["device"];
                    if (dev == "keyboard" && VkFromHid(u) is int vk && vk != 0) to.Add(new Step { Type = v != 0 ? StepType.KeyDown : StepType.KeyUp, Code = vk });
                    else if (dev == "hotkey" && Consumer.TryGetValue(u, out var mk)) { to.Add(new Step { Type = StepType.KeyDown, Code = mk }); if (!held) to.Add(new Step { Type = StepType.KeyUp, Code = mk }); }
                    else if (dev == "mouse" && page == 9 && u >= 1 && u <= 5) to.Add(new Step { Type = v != 0 ? StepType.MouseDown : StepType.MouseUp, Code = u });
                    else if (dev == "mouse" && page == 1 && u == 0x38) to.Add(new Step { Type = StepType.Wheel, Code = v == 0xFF || v < 0 ? -120 : 120 });
                }
            }
            var label = cmd["name"]?.Trim() ?? "";
            if (press.Count + hold.Count + release.Count == 0) return null;
            // A plain shortcut or click stays a simple, directly editable assignment.
            if (hold.Count == 0)
            {
                var downs = press.TakeWhile(s => s.Type == StepType.KeyDown).Select(s => s.Code).ToList(); var ups = press.Skip(downs.Count).Concat(release).ToList();
                bool closes = ups.All(s => s.Type == StepType.KeyUp) && ups.Select(s => s.Code).Distinct().Count() == ups.Count && (ups.Count == downs.Count || held) && ups.All(s => downs.Contains(s.Code));
                if (downs.Count > 0 && downs.Distinct().Count() == downs.Count && closes) return new Binding { Kind = Kind.Keys, Keys = downs, Label = label };
                var all = press.Concat(release).ToList();
                if (all[0].Type == StepType.MouseDown && all.Count <= 2 && all.Skip(1).All(s => s.Type == StepType.MouseUp && s.Code == all[0].Code)) return new Binding { Kind = Kind.Mouse, Value = all[0].Code.ToString(), Label = label };
                if (all.Count == 1 && all[0].Type == StepType.Wheel) return new Binding { Kind = Kind.Mouse, Value = all[0].Code > 0 ? "wheelup" : "wheeldown", Label = label };
            }
            var m = new Macro { Name = profile + ": " + (label == "" ? "Macro" : label), Mode = hold.Count + release.Count > 0 ? MacroMode.Sequence : MacroMode.Once, Press = press, Hold = hold, Release = release };
            macros.Add(m);
            return new Binding { Kind = Kind.Macro, Value = m.Id, Label = label };
        }

        /// <summary>Imports a folder into the config. A profile that already has the same name is left alone.</summary>
        public static (int added, List<string> skipped) Import(string folder, Config c)
        {
            int added = 0; var skipped = new List<string>();
            foreach (var f in Directory.GetFiles(folder, "*.pr0").OrderBy(x => x))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (c.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) { skipped.Add(name + " (a profile with this name exists)"); continue; }
                try
                {
                    var macros = new List<Macro>(); var p = Read(f, macros);
                    if (p.Buttons.Count == 0) { skipped.Add(name + " (no button assignments)"); continue; }
                    // Two profiles cannot own the same app: the first one keeps it.
                    foreach (var a in p.Apps.ToList()) if (c.ForApp(a) is Profile other) { p.Apps.Remove(a); skipped.Add($"{name}: imported, but {a} already belongs to {other.Name}"); }
                    c.Profiles.Add(p); c.Macros.AddRange(macros); added++;
                    if (string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase))
                    {
                        var was = c.Default; c.DefaultProfile = p.Id;
                        if (was.Buttons.Count + was.Shift.Count + was.Apps.Count == 0) c.Profiles.Remove(was); // the untouched starter profile
                    }
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) { skipped.Add(name + " (" + e.Message + ")"); }
            }
            return (added, skipped);
        }
    }
}
