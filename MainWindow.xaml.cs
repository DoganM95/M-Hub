using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Mouse9
{
    public partial class MainWindow : Window
    {
        readonly App app; Config Cfg => app.Cfg;
        Profile profile; string control; Macro macro; KeyRecorder recorder; bool filling;
        readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }, statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        readonly Action<Profile> onProfile; readonly Action<string, bool, string> onSignal;

        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);

        public MainWindow(App a)
        {
            app = a; InitializeComponent(); profile = Cfg.Profiles.FirstOrDefault(p => p.Id == app.Engine.Current.Id) ?? Cfg.Default;
            onProfile = p => Dispatcher.BeginInvoke(new Action(FillProfiles)); onSignal = (s, d, x) => Dispatcher.BeginInvoke(new Action(() => CheckSignal(s, d, x)));
            app.Engine.ProfileChanged += onProfile; app.Input.Signal += onSignal;
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
            statusTimer.Tick += (s, e) => UpdateStatus(); statusTimer.Start(); UpdateStatus();
            Deactivated += (s, e) => StopRecording(); // the recorder holds back every key, so it must never outlive our focus
            Closed += (s, e) => { StopRecording(); EndCheck(); statusTimer.Stop(); app.Engine.ProfileChanged -= onProfile; app.Input.Signal -= onSignal; };
            SourceInitialized += (s, e) => { int on = 1, black = 0; var h = new WindowInteropHelper(this).Handle; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref black, 4); }; // dark title bar, black on Windows 11
            RefreshAll();
        }

        // ---------- small building blocks ----------
        Brush B(string k) => (Brush)FindResource(k);
        TextBlock T(string s, double size = 13, string color = "Text", bool bold = false, double top = 0, double bottom = 0) => new TextBlock { Text = s, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, bottom) };
        TextBlock Label(string s) => T(s, 12, "Muted", false, 16, 6);
        Button Btn(string s, Action click, string style = null) { var b = new Button { Content = s }; if (style != null) b.Style = (Style)FindResource(style); b.Click += (o, e) => click(); return b; }
        StackPanel Row(params UIElement[] e) { var r = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var x in e) { if (x is FrameworkElement f && r.Children.Count > 0) f.Margin = new Thickness(8, f.Margin.Top, 0, f.Margin.Bottom); r.Children.Add(x); } return r; }
        TextBox Box(string text, Action<string> changed, bool multi = false)
        {
            var b = new TextBox { Text = text, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap }; if (multi) b.MinHeight = 84; string last = text;
            void Done() { if (b.Text != last) { last = b.Text; changed(b.Text); } }
            b.LostKeyboardFocus += (s, e) => Done(); b.Unloaded += (s, e) => Done(); if (!multi) b.KeyDown += (s, e) => { if (e.Key == Key.Enter) Done(); }; return b;
        }
        ComboBox Pick<V>(IEnumerable<(string name, V value)> items, V selected, Action<V> changed)
        {
            var c = new ComboBox(); foreach (var (name, value) in items) { var i = new ComboBoxItem { Content = name, Tag = value }; c.Items.Add(i); if (Equals(value, selected)) c.SelectedItem = i; }
            c.SelectionChanged += (s, e) => { if (c.SelectedItem is ComboBoxItem i) changed((V)i.Tag); }; return c;
        }
        public void Say(string s) { ToastText.Text = s; Toast.Visibility = Visibility.Visible; toastTimer.Stop(); toastTimer.Start(); }
        void Commit() { app.Changed(); Draw(); }

        public void RefreshAll()
        {
            if (!Cfg.Profiles.Contains(profile)) profile = Cfg.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? Cfg.Default;
            AutoSwitch.IsChecked = Cfg.AutoSwitch; FillProfiles(); Draw(); FillEditor(); FillMacros(); FillSettings(); FillCheck();
        }
        void Nav(object s, RoutedEventArgs e)
        {
            if (PageCheck == null) return; StopRecording(); EndCheck(); var tag = (string)((FrameworkElement)s).Tag;
            foreach (var p in new FrameworkElement[] { PageProfiles, PageMacros, PageSettings, PageCheck }) p.Visibility = p.Name == tag ? Visibility.Visible : Visibility.Collapsed;
            if (tag == "PageMacros") FillMacros(); if (tag == "PageSettings") FillSettings(); if (tag == "PageCheck") FillCheck(); if (tag == "PageProfiles") { Draw(); FillEditor(); }
        }
        async void UpdateStatus()
        {
            var (on, battery) = await Task.Run(() => Native.MouseStatus());
            StatusDot.Fill = B(on ? "Good" : "Muted"); StatusText.Text = on ? "M.O.U.S.9 connected" + (battery >= 0 ? $", battery {battery}%" : "") : "M.O.U.S.9 not connected";
        }
        static void OnToggle(CheckBox c, Action a) { c.Checked += (s, e) => a(); c.Unchecked += (s, e) => a(); }
        void AutoSwitchChanged(object s, RoutedEventArgs e) { if (Cfg.AutoSwitch == (AutoSwitch.IsChecked == true)) return; Cfg.AutoSwitch = !Cfg.AutoSwitch; app.Changed(); if (Cfg.AutoSwitch) app.Input.CheckForeground(); }

        // ---------- profiles ----------
        void FillProfiles()
        {
            filling = true; ProfileList.Items.Clear(); var active = app.Engine.Current.Id;
            foreach (var p in Cfg.Profiles.OrderByDescending(p => p.Id == Cfg.DefaultProfile).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = T(p.Name, 13.5); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
                var sub = T(p.Id == Cfg.DefaultProfile ? "Used when no other app matches" : p.Apps.Count == 0 ? "No app linked" : string.Join(", ", p.Apps.Select(x => Path.GetFileNameWithoutExtension(x))), 11.5, "Muted"); sub.TextWrapping = TextWrapping.NoWrap; sub.TextTrimming = TextTrimming.CharacterEllipsis;
                var d = new DockPanel(); if (p.Id == active) { var dot = new Ellipse { Width = 8, Height = 8, Fill = B("Accent"), ToolTip = "Active now" }; DockPanel.SetDock(dot, Dock.Right); d.Children.Add(dot); }
                d.Children.Add(new StackPanel { Children = { name, sub } });
                var i = new ListBoxItem { Content = d, Tag = p }; System.Windows.Automation.AutomationProperties.SetName(i, p.Name); ProfileList.Items.Add(i); if (p == profile) ProfileList.SelectedItem = i;
            }
            filling = false;
        }
        void ProfilePicked(object s, SelectionChangedEventArgs e)
        {
            if (filling || !(ProfileList.SelectedItem is ListBoxItem i)) return;
            StopRecording(); profile = (Profile)i.Tag; Draw(); FillEditor(); if (!Cfg.AutoSwitch) app.Engine.Switch(profile.Id);
        }
        void NewProfile(object s, RoutedEventArgs e) { profile = new Profile(); Cfg.Profiles.Add(profile); control = null; Commit(); FillProfiles(); FillEditor(); }
        void ShowProfileSettings(object s, RoutedEventArgs e) { control = null; Draw(); FillEditor(); }
        void LayerPicked(object s, RoutedEventArgs e) { if (Stage == null || app == null) return; StopRecording(); Draw(); FillEditor(); }
        Dictionary<string, Binding> Layer => LayerShift.IsChecked == true ? profile.Shift : profile.Buttons;

        string Describe(Binding b)
        {
            if (b == null || b.Kind == Kind.Default) return LayerShift.IsChecked == true ? "Same as normal" : "Standard";
            if (b.Label != "") return b.Label;
            switch (b.Kind)
            {
                case Kind.Disabled: return "Does nothing";
                case Kind.Keys: return b.Keys.Count == 0 ? "No shortcut set" : KeyNames.Chord(b.Keys);
                case Kind.Mouse: return MouseActions.FirstOrDefault(m => m.value == b.Value).name ?? "Mouse action";
                case Kind.Macro: return Cfg.FindMacro(b.Value) is Macro m1 ? m1.Name : "No macro chosen";
                case Kind.Text: return b.Value == "" ? "No text set" : "Types “" + b.Value.Split('\n')[0].Trim() + "”";
                case Kind.Launch: return b.Value == "" ? "Nothing to open" : "Opens " + Short(b.Value);
                case Kind.Profile: return b.Value == "next" ? "Next profile" : b.Value == "prev" ? "Previous profile" : "Profile: " + (Cfg.Profiles.FirstOrDefault(p => p.Id == b.Value)?.Name ?? "not set");
                case Kind.Shift: return "Hold for shift layer";
                default: return "Hold for precision aim";
            }
        }
        static string Short(string s) { try { var n = Path.GetFileNameWithoutExtension(s.Trim().Trim('"')); return n == "" || s.Contains("://") ? s : n; } catch (ArgumentException) { return s; } }

        // ---------- the mouse ----------
        // Where each label sits, per view. Where its line ends comes from the drawing itself (data-pin in Assets/*.svg).
        const double CardW = 180, CardH = 58;
        static readonly Dictionary<string, Point> TopCards = new Dictionary<string, Point>
        {
            ["TiltLeft"] = new Point(0, 10), ["Left"] = new Point(0, 200), // ordered so that no two lines cross
            ["Right"] = new Point(580, 0), ["WheelUp"] = new Point(580, 92), ["TiltRight"] = new Point(580, 184), ["Middle"] = new Point(580, 276), ["WheelDown"] = new Point(580, 368), ["Centre"] = new Point(580, 460)
        };
        static readonly Dictionary<string, Point> SideCards = new Dictionary<string, Point>
        { ["Forward"] = new Point(0, 20), ["ThumbLeft"] = new Point(193, 20), ["ThumbRight"] = new Point(387, 20), ["Back"] = new Point(580, 20), ["Precision"] = new Point(243, 452) };
        void ViewPicked(object s, RoutedEventArgs e) { if (Stage != null && app != null) Draw(); }
        void PickControl(string id)
        {
            StopRecording(); control = id; bool side = ViewSide.IsChecked == true;
            if (!(side ? SideCards : TopCards).ContainsKey(id)) { if (side) ViewTop.IsChecked = true; else ViewSide.IsChecked = true; } else Draw(); // show the view that has its label
            FillEditor();
        }

        void Draw()
        {
            if (Stage == null) return; ProfileTitle.Text = profile.Name; Stage.Children.Clear();
            bool side = ViewSide.IsChecked == true; var cards = side ? SideCards : TopCards; var art = new SvgArt(side ? "mouse-side.svg" : "mouse-top.svg");
            double k = side ? 720 / art.Box.Width : 500 / art.Box.Height, ox = (Stage.Width - art.Box.Width * k) / 2 - art.Box.X * k, oy = (side ? 120 : 10) - art.Box.Y * k;
            art.Canvas.RenderTransform = new MatrixTransform(k, 0, 0, k, ox, oy); Stage.Children.Add(art.Canvas);
            foreach (var part in art.Parts) foreach (var shape in part.Value)
            {
                var id = part.Key; if (id == control) shape.Fill = B("Accent"); shape.Cursor = Cursors.Hand; shape.ToolTip = Controls.Names[id];
                shape.MouseEnter += (s, e) => shape.Opacity = 0.8; shape.MouseLeave += (s, e) => shape.Opacity = 1; shape.MouseLeftButtonUp += (s, e) => PickControl(id);
            }
            foreach (var card in cards.OrderBy(c => c.Key == control))
            {
                var id = card.Key; var at = card.Value; var raw = art.Pins[id]; var pin = new Point(raw.X * k + ox, raw.Y * k + oy);
                Layer.TryGetValue(id, out var b); bool set = b != null && b.Kind != Kind.Default, sel = id == control;
                Point from, bend; if (side) { bool above = at.Y < pin.Y; from = new Point(at.X + CardW / 2, above ? at.Y + CardH : at.Y); bend = new Point(from.X, from.Y + (above ? 16 : -16)); } else { bool left = at.X < pin.X; from = new Point(left ? at.X + CardW : at.X, at.Y + CardH / 2); bend = new Point(from.X + (left ? 16 : -16), from.Y); }
                foreach (var (color, width) in new[] { ("Bg", 4.0), (sel ? "Accent" : "Muted", sel ? 2.0 : 1.2) }) // a dark edge keeps the line readable on the drawing
                    Stage.Children.Add(new Polyline { Stroke = B(color), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round, Points = { from, bend, pin }, IsHitTestVisible = false });
                var dot = new Ellipse { Width = 11, Height = 11, Fill = B(sel ? "Text" : set ? "Accent" : "Muted"), Stroke = B("Bg"), StrokeThickness = 2, IsHitTestVisible = false }; Canvas.SetLeft(dot, pin.X - 5.5); Canvas.SetTop(dot, pin.Y - 5.5); Stage.Children.Add(dot);
                var what = T(Describe(b), 14, set ? "Text" : "Muted", set); what.TextWrapping = TextWrapping.NoWrap; what.TextTrimming = TextTrimming.CharacterEllipsis;
                var label = new Button { Width = CardW, Height = CardH, Padding = new Thickness(13, 0, 10, 0), HorizontalContentAlignment = HorizontalAlignment.Left, Background = B(sel ? "Hover" : "Panel"), BorderBrush = B(sel ? "Accent" : "Line"), BorderThickness = new Thickness(1), Content = new StackPanel { Width = CardW - 26, Children = { T(Controls.Names[id], 12, "Muted"), what } }, ToolTip = Describe(b) };
                System.Windows.Automation.AutomationProperties.SetName(label, Controls.Names[id] + ": " + Describe(b)); label.Click += (s, e) => PickControl(id);
                Canvas.SetLeft(label, at.X); Canvas.SetTop(label, at.Y); Stage.Children.Add(label);
            }
        }

        // ---------- editor ----------
        static readonly (string name, string value)[] MouseActions = { ("Left click", "1"), ("Right click", "2"), ("Middle click", "3"), ("Back", "4"), ("Forward", "5"), ("Double click", "double"), ("Scroll up", "wheelup"), ("Scroll down", "wheeldown"), ("Scroll left", "wheelleft"), ("Scroll right", "wheelright") };
        static readonly (string name, Kind value)[] Kinds = { ("Standard", Kind.Default), ("Keyboard shortcut", Kind.Keys), ("Macro", Kind.Macro), ("Mouse action", Kind.Mouse), ("Type text", Kind.Text), ("Open app, file or link", Kind.Launch), ("Switch profile", Kind.Profile), ("Hold for shift layer", Kind.Shift), ("Hold for precision aim", Kind.Precision), ("Do nothing", Kind.Disabled) };

        void FillEditor()
        {
            if (Editor == null) return; Editor.Children.Clear(); if (control == null) { FillProfileEditor(); return; }
            var layer = Layer; layer.TryGetValue(control, out var b); b ??= new Binding(); var c = control; void Add(UIElement e) => Editor.Children.Add(e);
            void Set() { if (b.Kind == Kind.Default) layer.Remove(c); else layer[c] = b; Commit(); }
            void SetAndRefresh() { Set(); FillEditor(); }
            Add(T(Controls.Names[c], 18, "Text", true)); Add(T(LayerShift.IsChecked == true ? "While the shift button is held" : "In " + profile.Name, 12, "Muted", false, 2));
            Add(Label("What it does")); Add(Pick(Kinds, b.Kind, k => { b = new Binding { Kind = k }; if (k == Kind.Mouse) b.Value = "1"; if (k == Kind.Precision) b.Value = "3"; if (k == Kind.Profile) b.Value = "next"; SetAndRefresh(); }));
            switch (b.Kind)
            {
                case Kind.Keys:
                    Add(Label("Shortcut")); var show = T(b.Keys.Count == 0 ? "Not set" : KeyNames.Chord(b.Keys), 17, b.Keys.Count == 0 ? "Muted" : "Text", true); Add(new Border { Background = B("Panel"), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 12, 14, 12), Child = show });
                    Button rec = null; rec = Btn(b.Keys.Count == 0 ? "Press a shortcut" : "Change shortcut", () =>
                    {
                        if (recorder != null) { StopRecording(); FillEditor(); return; }
                        var keys = new List<int>(); rec.Content = "Cancel"; show.Text = "Press the keys now"; recorder = new KeyRecorder();
                        recorder.Key += (vk, down) => { if (down) { keys.Add(vk); show.Text = KeyNames.Chord(keys); } else if (keys.Count > 0 && recorder?.HeldCount == 0) Dispatcher.BeginInvoke(new Action(() => { StopRecording(); b.Keys = keys; b.Label = ""; SetAndRefresh(); })); };
                    }, "Primary"); rec.Margin = new Thickness(0, 10, 0, 0); Add(rec);
                    Add(Label("Or pick a common one")); Add(Pick(new[] { ("Choose", -1) }.Concat(KeyNames.Presets.Select((p, i) => (p.group + ": " + p.name, i))), -1, i => { if (i < 0) return; var p = KeyNames.Presets[i]; b.Keys = p.keys.ToList(); b.Label = p.name; SetAndRefresh(); }));
                    Add(T("The keys stay down for as long as you hold the button.", 12, "Muted", false, 14)); break;
                case Kind.Mouse: Add(Label("Action")); Add(Pick(MouseActions, b.Value, v => { b.Value = v; b.Label = ""; Set(); })); break;
                case Kind.Macro:
                    Add(Label("Macro")); Add(Pick(Cfg.Macros.OrderBy(m => m.Name).Select(m => (m.Name, m.Id)), b.Value, v => { b.Value = v; b.Label = ""; SetAndRefresh(); }));
                    var make = Btn("Create new macro", () => { var m = new Macro { Name = profile.Name + ": " + Controls.Names[c] }; Cfg.Macros.Add(m); b.Value = m.Id; b.Label = ""; Set(); OpenMacro(m); }); if (Cfg.FindMacro(b.Value) is Macro cur) Add(Pad(Row(Btn("Edit macro", () => OpenMacro(cur)), make))); else Add(Pad(make)); break;
                case Kind.Text: Add(Label("Text to type")); Add(Box(b.Value, v => { b.Value = v; Set(); }, true)); Add(T("Saved as plain text, also in your backups. Don't store passwords here.", 12, "Muted", false, 10)); break;
                case Kind.Launch:
                    Add(Label("App, file, folder or web address")); Add(Box(b.Value, v => { b.Value = v; Set(); }));
                    Add(Pad(Btn("Browse", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Apps and files|*.*", DereferenceLinks = false }; if (d.ShowDialog(this) == true) { b.Value = "\"" + d.FileName + "\""; SetAndRefresh(); } })));
                    Add(T("To pass arguments, put the path in quotes and write them after it.", 12, "Muted", false, 10)); break;
                case Kind.Profile: Add(Label("Switch to")); Add(Pick(new[] { ("Next profile", "next"), ("Previous profile", "prev") }.Concat(Cfg.Profiles.Select(p => (p.Name, p.Id))), b.Value, v => { b.Value = v; Set(); })); if (Cfg.AutoSwitch) Add(T("Switching with the active app takes over again when you change windows.", 12, "Muted", false, 10)); break;
                case Kind.Shift: Add(T("While you hold this button, every other button uses its shift layer. Set those up under “Shift layer” above the mouse.", 13, "Muted", false, 14)); break;
                case Kind.Precision: Add(Label("Pointer speed while held")); Add(Speed(int.TryParse(b.Value, out int sp) ? sp : 3, 1, v => v + " of 20", v => { b.Value = v.ToString(); Set(); })); Add(T("Uses the Windows pointer speed, so games that read the mouse directly ignore it.", 12, "Muted", false, 10)); break;
                case Kind.Default: Add(T(LayerShift.IsChecked == true ? "Does the same as in the normal layer." : "The button works the way Windows handles it without this app.", 13, "Muted", false, 14)); break;
            }
            if (b.Kind != Kind.Default)
            {
                Add(Label("Name shown on the mouse (optional)")); Add(Box(b.Label, v => { b.Label = v.Trim(); Set(); }));
                Add(Pad(Btn("Reset to standard", () => { b = new Binding(); SetAndRefresh(); }, "Quiet")));
            }
            if (c == "Left" && b.Kind != Kind.Default && !Engine.HasLeftClick(profile)) Add(T("Not active yet: first give another button the “Left click” mouse action, so you can always click.", 13, "Accent", false, 14));
        }
        static FrameworkElement Pad(FrameworkElement e) { e.Margin = new Thickness(0, 10, 0, 0); e.HorizontalAlignment = HorizontalAlignment.Left; return e; }
        UIElement Speed(int value, int min, Func<int, string> text, Action<int> changed)
        {
            var t = T(text(value)); t.Width = 110; t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(t, Dock.Right); var s = new Slider { Minimum = min, Maximum = 20, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1 };
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; later.Tick += (o, e) => { later.Stop(); changed((int)s.Value); };
            s.ValueChanged += (o, e) => { t.Text = text((int)s.Value); later.Stop(); later.Start(); }; return new DockPanel { Children = { t, s } };
        }

        void FillProfileEditor()
        {
            var p = profile; void Add(UIElement e) => Editor.Children.Add(e);
            Add(T("Profile settings", 18, "Text", true)); Add(T("Pick a button on the mouse to change what it does.", 12, "Muted", false, 2));
            Add(Label("Name")); Add(Box(p.Name, v => { p.Name = v.Trim() == "" ? "Profile" : v.Trim(); Commit(); FillProfiles(); }));
            if (p.Id == Cfg.DefaultProfile) Add(T("This is your default profile. It is used whenever the active app has no profile of its own.", 13, "Muted", false, 14));
            else
            {
                Add(Label("Switch to this profile for"));
                foreach (var a in p.Apps.ToList()) { var x = Btn("Remove", () => { p.Apps.Remove(a); Commit(); FillProfiles(); FillEditor(); }, "Quiet"); DockPanel.SetDock(x, Dock.Right); var n = T(a); n.VerticalAlignment = VerticalAlignment.Center; Add(new DockPanel { Children = { x, n } }); }
                void AddApp(string exe) { if (p.Apps.Contains(exe, StringComparer.OrdinalIgnoreCase)) return; var other = Cfg.ForApp(exe); if (other != null) { other.Apps.RemoveAll(a => string.Equals(a, exe, StringComparison.OrdinalIgnoreCase)); Say($"{exe} moved here from {other.Name}."); } p.Apps.Add(exe); if (p.Name == "New profile") p.Name = Path.GetFileNameWithoutExtension(exe); Commit(); FillProfiles(); FillEditor(); }
                var open = OpenApps(); Add(Pick(new[] { ("Add an open app", "") }.Concat(open), "", v => { if (v != "") AddApp(v); }));
                Add(Pad(Btn("Browse for an app", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Apps|*.exe" }; if (d.ShowDialog(this) == true) AddApp(Path.GetFileName(d.FileName)); })));
            }
            Add(Label("Pointer speed (applies to every mouse)")); Add(Speed(p.PointerSpeed, 0, v => v == 0 ? "Windows setting" : v + " of 20", v => { p.PointerSpeed = v; Commit(); }));
            Add(Label("Manage"));
            Add(Row(Btn("Duplicate", () => { var n = Store.Copy(p); n.Id = Guid.NewGuid().ToString("N"); n.Name += " copy"; n.Apps.Clear(); Cfg.Profiles.Add(n); profile = n; Commit(); FillProfiles(); FillEditor(); }), Btn("Delete", () =>
            {
                if (Cfg.Profiles.Count == 1) { Say("This is your only profile, so it can't be deleted."); return; }
                if (MessageBox.Show(this, $"Delete the profile “{p.Name}”?", "Mouse9", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Cfg.Profiles.Remove(p); if (Cfg.DefaultProfile == p.Id) Cfg.DefaultProfile = Cfg.Profiles[0].Id; profile = Cfg.Default; Commit(); FillProfiles(); FillEditor();
            })));
            if (p.Id != Cfg.DefaultProfile) Add(Pad(Btn("Make this the default", () => { Cfg.DefaultProfile = p.Id; Commit(); FillProfiles(); FillEditor(); })));
        }
        static List<(string, string)> OpenApps()
        {
            var r = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase); int own = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses()) using (p)
                if (p.MainWindowHandle != IntPtr.Zero && p.Id != own && Native.ProcessPath(p.MainWindowHandle) is string f) { var n = Path.GetFileName(f); r[Path.GetFileNameWithoutExtension(n)] = n; }
            return r.Select(x => (x.Key, x.Value)).ToList();
        }

        // ---------- macros ----------
        void OpenMacro(Macro m) { macro = m; ((RadioButton)((DockPanel)NavProfiles.Parent).Children[2]).IsChecked = true; }
        void FillMacros()
        {
            filling = true; MacroList.Items.Clear(); if (macro == null || !Cfg.Macros.Contains(macro)) macro = Cfg.Macros.FirstOrDefault(m => m.Id == macro?.Id) ?? Cfg.Macros.OrderBy(m => m.Name).FirstOrDefault();
            foreach (var m in Cfg.Macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)) { var t = T(m.Name, 13.5); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; var i = new ListBoxItem { Content = t, Tag = m, ToolTip = m.Name }; MacroList.Items.Add(i); if (m == macro) MacroList.SelectedItem = i; }
            filling = false; FillMacroEditor();
        }
        void MacroPicked(object s, SelectionChangedEventArgs e) { if (filling || !(MacroList.SelectedItem is ListBoxItem i)) return; StopRecording(); macro = (Macro)i.Tag; FillMacroEditor(); }
        void NewMacro(object s, RoutedEventArgs e) { macro = new Macro(); Cfg.Macros.Add(macro); Commit(); FillMacros(); }

        bool recordDelays = true;
        void FillMacroEditor()
        {
            MacroEditor.Children.Clear(); var m = macro; void Add(UIElement e) => MacroEditor.Children.Add(e);
            if (m == null) { Add(T("No macros yet", 20, "Text", true)); Add(T("A macro plays a series of keys, clicks, text and pauses from one button.", 13, "Muted", false, 6, 16)); Add(Pad(Btn("New macro", () => NewMacro(null, null), "Primary"))); return; }
            Add(Label("Name")); Add(Box(m.Name, v => { m.Name = v.Trim() == "" ? "Macro" : v.Trim(); Commit(); FillMacros(); }));
            Add(Label("When the button is used")); Add(Pick(new[] { ("Play once per press", MacroMode.Once), ("Repeat while held", MacroMode.WhileHeld), ("Press to start repeating, press again to stop", MacroMode.Toggle), ("Sequence: separate steps for press, hold and release", MacroMode.Sequence) }, m.Mode, v => { m.Mode = v; Commit(); FillMacroEditor(); }));
            if (m.Mode != MacroMode.Once) { Add(Label("Pause between repeats (ms)")); var d = Box(m.RepeatDelay.ToString(), v => { m.RepeatDelay = int.TryParse(v, out int n) ? Math.Max(1, Math.Min(600000, n)) : 50; Commit(); }); d.Width = 100; d.HorizontalAlignment = HorizontalAlignment.Left; Add(d); }
            if (m.Mode == MacroMode.Sequence) { Steps("When pressed", m.Press); Steps("While held (repeats)", m.Hold); Steps("When released", m.Release); } else Steps("Steps", m.Press);
            int used = Cfg.Profiles.Sum(p => p.Buttons.Values.Concat(p.Shift.Values).Count(b => b.Kind == Kind.Macro && b.Value == m.Id));
            Add(T(used == 0 ? "Not assigned to a button yet." : $"Used by {used} button{(used == 1 ? "" : "s")}.", 12, "Muted", false, 26, 4));
            Add(Row(Btn("Duplicate", () => { var n = Store.Copy(m); n.Id = Guid.NewGuid().ToString("N"); n.Name += " copy"; Cfg.Macros.Add(n); macro = n; Commit(); FillMacros(); }), Btn("Delete macro", () =>
            {
                if (MessageBox.Show(this, used == 0 ? $"Delete “{m.Name}”?" : $"“{m.Name}” is used by {used} button(s), which will go back to standard. Delete it?", "Mouse9", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Cfg.Macros.Remove(m); foreach (var d in Cfg.Profiles.SelectMany(p => new[] { p.Buttons, p.Shift })) foreach (var k in d.Where(x => x.Value.Kind == Kind.Macro && x.Value.Value == m.Id).Select(x => x.Key).ToList()) d.Remove(k); macro = null; Commit(); FillMacros();
            })));
        }

        void Steps(string title, List<Step> steps)
        {
            void Add(UIElement e) => MacroEditor.Children.Add(e); void Redo() { Commit(); FillMacroEditor(); }
            Add(T(title, 15, "Text", true, 24, 8));
            for (int n = 0; n < steps.Count; n++)
            {
                int i = n; var s = steps[i]; FrameworkElement body; TextBlock Cap(string x) { var t = T(x); t.VerticalAlignment = VerticalAlignment.Center; t.Width = 110; t.Foreground = B("Muted"); return t; }
                TextBox Num(Action<int> set, int max) { var b = Box(Math.Abs(s.Code).ToString(), v => { if (int.TryParse(v, out int x)) set(Math.Max(0, Math.Min(max, x))); Commit(); }); b.Width = 90; return b; }
                switch (s.Type)
                {
                    case StepType.Delay: var ms = T("ms", 13, "Muted"); ms.VerticalAlignment = VerticalAlignment.Center; body = Row(Cap("Wait"), Num(x => s.Code = x, 600000), ms); break;
                    case StepType.Text: var tx = Box(s.Text, v => { s.Text = v; Commit(); }); tx.Width = 330; body = Row(Cap("Type"), tx); break;
                    case StepType.Launch: var op = Box(s.Text, v => { s.Text = v; Commit(); }); op.Width = 330; body = Row(Cap("Open"), op); break;
                    case StepType.Wheel: case StepType.HWheel: body = Row(Cap("Scroll"), T(s.Type == StepType.Wheel ? (s.Code > 0 ? "Up" : "Down") : s.Code > 0 ? "Right" : "Left")); break;
                    default:
                        bool press = s.Type == StepType.KeyDown || s.Type == StepType.MouseDown, key = s.Type == StepType.KeyDown || s.Type == StepType.KeyUp;
                        body = Row(Cap(press ? "Press" : "Release"), T(key ? KeyNames.Of(s.Code) : (MouseActions.FirstOrDefault(a => a.value == s.Code.ToString()).name ?? "Click") + " button", 13, "Text", true)); break;
                }
                foreach (FrameworkElement f in ((StackPanel)body).Children) f.VerticalAlignment = VerticalAlignment.Center;
                void Move(int by) { steps.RemoveAt(i); steps.Insert(i + by, s); Redo(); }
                Button Icon(string path, string tip, Action go, bool on = true) { var b = Btn("", go, "Quiet"); b.Content = new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Stroke = B("Muted"), StrokeThickness = 1.6, Width = 12, Height = 12 }; b.ToolTip = tip; b.IsEnabled = on; System.Windows.Automation.AutomationProperties.SetName(b, tip); return b; }
                var tools = Row(Icon("M1,8 L6,3 L11,8", "Move up", () => Move(-1), i > 0), Icon("M1,4 L6,9 L11,4", "Move down", () => Move(1), i < steps.Count - 1), Icon("M2,2 L10,10 M10,2 L2,10", "Remove step", () => { steps.RemoveAt(i); Redo(); })); DockPanel.SetDock(tools, Dock.Right);
                Add(new Border { Background = B("Panel"), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 5, 6, 5), MinHeight = 40, Margin = new Thickness(0, 0, 0, 4), Child = new DockPanel { Children = { tools, body } } });
            }
            Button rec = null; rec = Btn("Record keys", () =>
            {
                if (recorder != null) { StopRecording(); Redo(); return; }
                rec.Content = "Stop recording"; var clock = Stopwatch.StartNew(); bool first = true; var down = new List<int>(); recorder = new KeyRecorder();
                recorder.Key += (vk, d) => { if (recordDelays && !first) steps.Add(new Step { Type = StepType.Delay, Code = (int)clock.ElapsedMilliseconds }); first = false; clock.Restart(); steps.Add(new Step { Type = d ? StepType.KeyDown : StepType.KeyUp, Code = vk }); if (d) down.Add(vk); else down.Remove(vk); rec.Content = $"Stop recording ({steps.Count} steps)"; };
                onRecordEnd = () => { foreach (var k in Enumerable.Reverse(down)) steps.Add(new Step { Type = StepType.KeyUp, Code = k }); app.Changed(); };
            }, "Primary");
            void Put(params Step[] s) { steps.AddRange(s); Redo(); }
            var more = new ComboBox { Width = 170 }; more.Items.Add(new ComboBoxItem { Content = "Add step" }); more.SelectedIndex = 0;
            void Opt(string name, Func<Step[]> make) => more.Items.Add(new ComboBoxItem { Content = name, Tag = make });
            Opt("Wait", () => new[] { new Step { Type = StepType.Delay, Code = 100 } }); Opt("Type text", () => new[] { new Step { Type = StepType.Text } }); Opt("Open app or link", () => new[] { new Step { Type = StepType.Launch } });
            foreach (var (name, v) in MouseActions.Take(5)) { int c = int.Parse(v); Opt(name + (c > 3 ? " button" : ""), () => new[] { new Step { Type = StepType.MouseDown, Code = c }, new Step { Type = StepType.MouseUp, Code = c } }); }
            Opt("Scroll up", () => new[] { new Step { Type = StepType.Wheel, Code = 120 } }); Opt("Scroll down", () => new[] { new Step { Type = StepType.Wheel, Code = -120 } });
            more.SelectionChanged += (o, e) => { if (more.SelectedItem is ComboBoxItem i && i.Tag is Func<Step[]> f) Put(f()); };
            var del = new CheckBox { Content = "Record pauses", IsChecked = recordDelays, VerticalAlignment = VerticalAlignment.Center }; OnToggle(del, () => recordDelays = del.IsChecked == true);
            var bar = Row(rec, more, del); del.Margin = new Thickness(18, 0, 0, 0); bar.Margin = new Thickness(0, 6, 0, 0); Add(bar);
        }
        Action onRecordEnd;
        void StopRecording() { if (recorder == null) return; recorder.Dispose(); recorder = null; var f = onRecordEnd; onRecordEnd = null; f?.Invoke(); if (f == null) FillEditor(); else if (PageMacros.Visibility == Visibility.Visible) FillMacroEditor(); }

        // ---------- backup and settings ----------
        const string RunKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run";
        void FillSettings()
        {
            SettingsPanel.Children.Clear(); void Add(UIElement e) => SettingsPanel.Children.Add(e);
            Add(T("Cloud backup", 20, "Text", true));
            Add(T(Cfg.BackupFolder == "" ? "Choose a folder inside OneDrive, Google Drive or Dropbox. Every change is then backed up there automatically." : $"Every change is saved to this folder about 20 seconds later, and your cloud app uploads it. The last {Store.KeepBackups} versions are kept.", 13, "Muted", false, 6, 14));
            if (Cfg.BackupFolder != "") Add(new Border { Background = B("Panel"), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 10), Child = T(Cfg.BackupFolder) });
            if (app.LastBackupProblem != null) Add(T("The last backup failed: " + app.LastBackupProblem, 13, "Accent", false, 0, 10));
            var choose = Btn(Cfg.BackupFolder == "" ? "Choose folder" : "Change folder", () => { using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Cfg.BackupFolder != "" ? Cfg.BackupFolder : Environment.GetEnvironmentVariable("OneDrive") ?? "" }; if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { Cfg.BackupFolder = d.SelectedPath; app.Changed(); app.BackupNow(); FillSettings(); } }, Cfg.BackupFolder == "" ? "Primary" : null);
            if (Cfg.BackupFolder == "") Add(Row(choose)); else Add(Row(Btn("Back up now", () => { var f = app.BackupNow(); Say(app.LastBackupProblem != null ? "The backup failed: " + app.LastBackupProblem : f == null ? "The latest backup is already up to date." : "Backed up."); FillSettings(); }, "Primary"), choose));
            List<FileInfo> list; try { list = Store.Backups(Cfg.BackupFolder); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { list = new List<FileInfo>(); Add(T("The backup folder can't be read: " + x.Message, 13, "Accent", false, 10)); }
            if (list.Count > 0)
            {
                Add(Label("Restore an earlier version"));
                foreach (var f in list.Take(8))
                {
                    var r = Btn("Restore", () => Restore(f), "Quiet"); DockPanel.SetDock(r, Dock.Right); var n = f.Name; var t = T($"{f.LastWriteTime:g}   from {n.Substring(7, Math.Max(0, n.Length - 7 - 21))}"); t.VerticalAlignment = VerticalAlignment.Center; Add(new DockPanel { Children = { r, t } });
                }
            }
            Add(T("Old Mad Catz profiles", 20, "Text", true, 34)); Add(T("Brings in buttons, shortcuts and macros from the original software. Profiles you already have are left alone.", 13, "Muted", false, 6, 14));
            Add(Row(Btn("Import .pr0 profiles", ImportOld)));
            Add(T("Startup", 20, "Text", true, 34, 12)); var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var run = new CheckBox { Content = "Start with Windows", IsChecked = Microsoft.Win32.Registry.GetValue(RunKey, "Mouse9", null) is string cmd && cmd.Contains(exe) };
            OnToggle(run, () => { using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey.Substring(18)); if (run.IsChecked == true) k.SetValue("Mouse9", $"\"{exe}\" --tray"); else k.DeleteValue("Mouse9", false); }); Add(Row(run));
            Add(T("Closing this window keeps Mouse9 running next to the clock. Apps that run as administrator, such as Task Manager, only get your assignments if Mouse9 does too.", 12, "Muted", false, 12));
        }
        void Restore(FileInfo f)
        {
            if (MessageBox.Show(this, $"Replace all current profiles and macros with the version from {f.LastWriteTime:g}? Your current setup is backed up first.", "Mouse9", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try
            {
                var c = Store.FromJson(File.ReadAllText(f.FullName)); app.BackupNow(); if (app.LastBackupProblem != null) { Say("Nothing was changed, because your current setup could not be backed up: " + app.LastBackupProblem); return; }
                c.BackupFolder = Cfg.BackupFolder; app.Cfg = c; control = null; macro = null; app.Changed(); RefreshAll(); Say("Restored.");
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is InvalidOperationException || x is InvalidDataException) { Say("That backup can't be read: " + x.Message); }
        }
        void ImportOld()
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); var pub = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments); var od = Environment.GetEnvironmentVariable("OneDrive") ?? docs;
            var start = new[] { docs, pub, Path.Combine(od, "Documents") }.Select(d => Path.Combine(d, "Mad Catz", "M.O.U.S.9")).FirstOrDefault(Directory.Exists) ?? docs;
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = start, Description = "Choose the folder that contains your .pr0 files" }; if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            int added; List<string> notes; try { (added, notes) = OldProfiles.Import(dlg.SelectedPath, Cfg); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { Say("That folder can't be read: " + x.Message); return; }
            if (added > 0) { app.Changed(); RefreshAll(); }
            MessageBox.Show(this, $"{added} profile{(added == 1 ? "" : "s")} imported." + (notes.Count > 0 ? "\n\nWorth knowing:\n" + string.Join("\n", notes) : ""), "Mouse9");
        }

        // ---------- button check ----------
        static readonly string[] CheckOrder = { "Left", "Right", "Middle", "WheelUp", "WheelDown", "TiltLeft", "TiltRight", "Centre", "Back", "Forward", "Precision", "ThumbLeft", "ThumbRight", "Wing" };
        int step = -1; Dictionary<string, List<string>> found; List<object> raw; HashSet<string> noise; DispatcherTimer settle; bool wasPaused; Stopwatch checkClock;
        void FillCheck()
        {
            CheckPanel.Children.Clear(); void Add(UIElement e) => CheckPanel.Children.Add(e);
            if (step < 0)
            {
                Add(T("Button check", 20, "Text", true)); Add(T("Press each control once when asked. Mouse9 learns which signal your mouse sends for it. Takes about a minute, and you need to be at this PC: a mouse connected here sends nothing through Remote Desktop.", 13, "Muted", false, 6, 16));
                if (System.Windows.Forms.SystemInformation.TerminalServerSession) Add(T("You are connected through Remote Desktop right now.", 13, "Accent", false, 0, 14));
                Add(Pad(Btn("Start", () => { wasPaused = app.Engine.Paused; app.Engine.Paused = true; found = new Dictionary<string, List<string>>(); raw = new List<object>(); noise = new HashSet<string>(); checkClock = Stopwatch.StartNew(); NextCheck(); }, "Primary")));
                if (found != null)
                {
                    Add(T("Last result", 15, "Text", true, 30, 8));
                    foreach (var c in CheckOrder) { found.TryGetValue(c, out var f); var v = T(f == null || f.Count == 0 ? "No signal" : "Works", 13, f == null || f.Count == 0 ? "Accent" : "Good"); DockPanel.SetDock(v, Dock.Right); Add(new DockPanel { Margin = new Thickness(0, 4, 0, 4), Children = { v, T(Controls.Names[c]) } }); }
                }
                return;
            }
            var id = CheckOrder[step]; Add(T($"{step + 1} of {CheckOrder.Length}", 13, "Muted")); Add(T(id.StartsWith("Wheel") || id.StartsWith("Thumb") || id.StartsWith("Tilt") ? Controls.Names[id] + ": one notch" : id == "Wing" ? "Press any button that was not asked for yet" : "Press " + Controls.Names[id].ToLower(), 30, "Text", true, 8, 10));
            Add(T(found.TryGetValue(id, out var got) && got.Count > 0 ? "Got it" : "Waiting for a signal", 14, got?.Count > 0 ? "Good" : "Muted", false, 0, 24));
            Add(Row(Btn("No reaction, skip it", NextCheck), Btn("Stop", () => { EndCheck(); FillCheck(); }, "Quiet")));
        }
        void NextCheck()
        {
            settle?.Stop(); step++; if (step < CheckOrder.Length) { found[CheckOrder[step]] = new List<string>(); FillCheck(); return; }
            foreach (var kv in found) foreach (var s in kv.Value) Cfg.Signals[s] = kv.Key;
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; try { File.WriteAllText(Path.Combine(Store.Dir, "button-check.json"), js.Serialize(new { found, raw })); } catch (IOException x) { App.Log(x.Message); }
            app.Changed(); EndCheck(); FillCheck(); Say("Done. " + found.Count(f => f.Value.Count > 0) + " of " + CheckOrder.Length + " controls send a signal.");
        }
        void EndCheck() { if (step < 0) return; settle?.Stop(); step = -1; app.Engine.Paused = wasPaused; }
        void CheckSignal(string s, bool down, string detail)
        {
            if (step < 0 || step >= CheckOrder.Length) return; var id = CheckOrder[step]; raw.Add(new { t = checkClock.ElapsedMilliseconds, step = id, signal = s, down, detail });
            if (!down || found.Any(f => f.Key != id && f.Value.Contains(s))) return; // already belongs to an earlier control, such as clicking Skip
            var mine = found[id]; if (mine.Contains(s)) return;
            if (s[0] == 'v' && mine.Any(x => x[0] != 'v')) return; if (s[0] != 'v') mine.RemoveAll(x => x[0] == 'v'); // the vendor channel only counts when nothing else reports the button
            mine.Add(s); FillCheck(); settle?.Stop(); settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) }; settle.Tick += (o, e) => NextCheck(); settle.Start(); // a control can send more than one signal
        }
    }
}
