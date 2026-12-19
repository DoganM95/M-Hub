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

namespace MCHub
{
    public partial class MainWindow : Window
    {
        readonly App app; Config Cfg => app.Cfg;
        (bool, int, bool) hover; // hover activation as Windows had it when the settings were shown
        Profile profile; string control; Macro macro; KeyRecorder recorder; bool filling; TextBox title, nameBox;
        // Lists and the drawing are rebuilt a moment after an edit and never while a mouse button is down. Rebuilding at once would remove the very thing that is being clicked.
        readonly DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }, statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        readonly Action<Profile> onProfile; readonly Action<string, bool, string> onSignal; readonly Action onDevice; readonly Action<bool> onShift; readonly Action onUpdate; Action showUpdate; // showUpdate: refreshes the Updates section of Settings

        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);

        public MainWindow(App a)
        {
            app = a; InitializeComponent(); VersionText.Text = "M Hub " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3); profile = Cfg.Profiles.FirstOrDefault(p => p.Id == app.Engine.Current.Id) ?? Cfg.Default;
            onProfile = p => Dispatcher.BeginInvoke(new Action(refresh.Start)); onSignal = (s, d, x) => Dispatcher.BeginInvoke(new Action(() => CheckSignal(s, d, x)));
            app.Engine.ProfileChanged += onProfile; app.Input.Signal += onSignal;
            onShift = on => Dispatcher.BeginInvoke(new Action(() => ShowShift(on))); app.Engine.ShiftChanged += onShift;
            onUpdate = () => Dispatcher.BeginInvoke(new Action(() => showUpdate?.Invoke())); Updater.Changed += onUpdate;
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
            statusTimer.Tick += (s, e) => UpdateStatus(); statusTimer.Start(); UpdateStatus();
            Deactivated += (s, e) => StopRecording(); // the recorder holds back every key, so it must never outlive our focus
            Closed += (s, e) => { StopRecording(); EndCheck(); statusTimer.Stop(); app.Engine.ProfileChanged -= onProfile; app.Input.Signal -= onSignal; app.Engine.ShiftChanged -= onShift; Updater.Changed -= onUpdate; Device.Changed -= onDevice; };
            SourceInitialized += (s, e) => { int on = 1, black = 0; var h = new WindowInteropHelper(this).Handle; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref black, 4);
                HwndSource.FromHwnd(h).AddHook((IntPtr w, int m, IntPtr wp, IntPtr lp, ref bool done) => { if (m == 0x1A) Dispatcher.BeginInvoke(new Action(HoverChanged)); return IntPtr.Zero; }); }; // 0x1A: a Windows setting changed. Dark title bar, black on Windows 11
            StateChanged += (s, e) => { bool max = WindowState == WindowState.Maximized; Frame.Margin = new Thickness(max ? 8 : 0); MaxButton.Content = max ? "\uE923" : "\uE922"; }; // a maximised window reaches 8 units past the screen edge
            var area = SystemParameters.WorkArea; Width = Math.Max(MinWidth, Math.Min(Width, area.Width - 40)); Height = Math.Max(MinHeight, Math.Min(Height, area.Height - 40));
            refresh.Tick += (s, e) => { if (Mouse.LeftButton == MouseButtonState.Pressed) return; refresh.Stop(); Draw(); FillProfiles(); FillMacroList(); ShowPaused(); };
            PreviewMouseDown += (s, e) => { if (Keyboard.FocusedElement is TextBox t && !t.IsMouseOver) Blur(); }; // clicking anywhere else finishes typing
            PreviewKeyDown += OnKeys; ShowHoverWarning(); title = Box("", v => Rename(profile, v), required: true); title.Style = (Style)FindResource("TitleBox"); title.MaxWidth = 320; Named(title, "Profile name"); TitleHost.Content = title;
            onDevice = () => { if (control != null && Device.Active.Get(control) == null) control = null; EndCheck(); view = 0; FillViews(); RefreshAll(); UpdateStatus(); }; Device.Changed += onDevice;
            FillViews(); RefreshAll();
        }
        void Minimise(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Maximise(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void CloseClicked(object s, RoutedEventArgs e) => Close();
        void Blur() { FocusManager.SetFocusedElement(this, null); Keyboard.ClearFocus(); }
        void OnKeys(object s, KeyEventArgs e)
        {
            if (recorder != null) return;
            if (cancelDialog != null) { if (e.Key == Key.Escape) { e.Handled = true; cancelDialog(); } return; }
            if (Keyboard.FocusedElement is TextBox) return;
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Undo(); }
            else if (ProfileList.IsKeyboardFocusWithin && e.Key == Key.F2) { e.Handled = true; StartRename(); }
            else if (ProfileList.IsKeyboardFocusWithin && e.Key == Key.Delete) { e.Handled = true; DeleteProfile(profile); }
        }
        void UndoClicked(object s, RoutedEventArgs e) => Undo();
        static (bool, int, bool) HoverNow => (Native.HoverActivate, Native.HoverDelay, Native.HoverRaise);
        void ShowHoverWarning() => HoverWarning.Visibility = Native.HoverActivate ? Visibility.Collapsed : Visibility.Visible;
        void HoverChanged() { ShowHoverWarning(); if (PageSettings.Visibility == Visibility.Visible && HoverNow != hover && Mouse.LeftButton == MouseButtonState.Released) FillSettings(); } // changed outside M Hub
        void OpenHoverSettings(object s, RoutedEventArgs e) => NavSettings.IsChecked = true;
        void Undo() { StopRecording(); if (app.Undo()) { RefreshAll(); Say("Undone."); } else Say("Nothing to undo."); }
        void Resume(object s, RoutedEventArgs e) { app.Engine.Paused = false; if (PageSettings.Visibility == Visibility.Visible) FillSettings(); }
        void ShowPaused() => PausedButton.Visibility = app.Engine.Paused && step < 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---------- small building blocks ----------
        Brush B(string k) => (Brush)FindResource(k);
        TextBlock T(string s, double size = 13, string color = "Text", bool bold = false, double top = 0, double bottom = 0) => new TextBlock { Text = s, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, FontFamily = size >= 17 ? (FontFamily)FindResource("Display") : FontFamily, Margin = new Thickness(0, top, 0, bottom) };
        TextBlock OneLine(TextBlock t) { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; return t; }
        TextBlock Glyph(string code, double size = 14, string color = "Muted") => new TextBlock { Text = code, FontFamily = (FontFamily)FindResource("Icons"), FontSize = size, Foreground = B(color), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        static void Named(DependencyObject o, string name) => System.Windows.Automation.AutomationProperties.SetName(o, name);
        static void Fade(UIElement e) { if (SystemParameters.ClientAreaAnimation) e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))); }
        TextBlock Label(string s) => T(s, 12, "Muted", false, 20, 8);
        Button IconBtn(string code, string tip, Action click, bool on = true) { var b = Btn("", click, "Quiet"); b.Content = Glyph(code, 12); b.Padding = new Thickness(8, 7, 8, 7); b.ToolTip = tip; b.IsEnabled = on; Named(b, tip); return b; }
        Border Card(UIElement child, double pad = 20) => new Border { Background = B("Panel"), CornerRadius = new CornerRadius(14), Padding = new Thickness(pad), Child = child };
        // Keys drawn as keycaps: Ctrl + W
        Border Cap(string s, double size = 14) => new Border { Background = B("KeyFill"), BorderBrush = B("Edge"), BorderThickness = new Thickness(1, 1, 1, 3), CornerRadius = new CornerRadius(6), Padding = new Thickness(size * 0.7, size * 0.3, size * 0.7, size * 0.3), MinWidth = size * 2.4, Child = new TextBlock { Text = s, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center } };
        WrapPanel Caps(IEnumerable<int> keys, double size = 14)
        {
            var w = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center }; foreach (var k in keys) { if (w.Children.Count > 0) w.Children.Add(new TextBlock { Text = "+", FontSize = size, Foreground = B("Muted"), Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center }); var c = Cap(KeyNames.Of(k), size); c.Margin = new Thickness(0, 3, 0, 3); w.Children.Add(c); }
            return w;
        }

        Action cancelDialog; IInputElement beforeDialog;
        void OpenDialog(double width, UIElement child, UIElement focus, Action cancel)
        {
            beforeDialog = Keyboard.FocusedElement; cancelDialog = () => { CloseDialog(); cancel(); }; Dialog.Width = width; Dialog.Child = child;
            Shade.Visibility = Visibility.Visible; Fade(Shade); Dispatcher.BeginInvoke(new Action(() => focus.Focus()), DispatcherPriority.Input);
        }
        void CloseDialog() { cancelDialog = null; Shade.Visibility = Visibility.Collapsed; Dialog.Child = null; beforeDialog?.Focus(); }
        void ShadeClicked(object s, MouseButtonEventArgs e) { if (e.OriginalSource == Shade) cancelDialog?.Invoke(); }
        // The app's own question. Pass no = null for a message with one button.
        Task<bool> Ask(string title, string text, string yes, string no = "Cancel")
        {
            var done = new TaskCompletionSource<bool>(); var ok = Btn(yes, () => { CloseDialog(); done.TrySetResult(true); }, "Primary"); var cancel = Btn(no ?? "", () => cancelDialog()); cancel.Background = B("Hover");
            var row = no == null ? Row(ok) : Row(cancel, ok); row.HorizontalAlignment = HorizontalAlignment.Right; row.Margin = new Thickness(0, 24, 0, 0);
            OpenDialog(440, new StackPanel { Children = { T(title, 19, "Text", true, 0, 8), new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = T(text, 13.5, "Muted") }, row } }, ok, () => done.TrySetResult(false)); return done.Task;
        }

        // Real app icons; a letter until the icon is found, or when there is none.
        static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        FrameworkElement AppIcon(Profile p, double size)
        {
            if (p.Id != Cfg.DefaultProfile) return AppIcon(p.Apps.FirstOrDefault(), p.Name, size);
            return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), Background = B("Raised"), Child = Glyph("\uE80F", size * 0.45, "Text") };
        }
        FrameworkElement AppIcon(string exe, string name, double size)
        {
            var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), Background = B("Raised") };
            box.Child = new TextBlock { Text = name.Length > 0 ? name.Substring(0, 1).ToUpper() : "", FontSize = size * 0.42, FontWeight = FontWeights.SemiBold, Foreground = B("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            void Show(ImageSource i) { if (i == null) return; box.Background = Brushes.Transparent; var img = new Image { Source = i }; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality); box.Child = img; }
            async void Load() { var i = await Task.Run(() => Native.AppIcon(exe)); icons[exe] = i; Show(i); }
            if (exe != null) { if (icons.TryGetValue(exe, out var known)) Show(known); else Load(); } return box;
        }
        Button Btn(string s, Action click, string style = null) { var b = new Button { Content = s }; if (style != null) b.Style = (Style)FindResource(style); b.Click += (o, e) => click(); return b; }
        StackPanel Row(params UIElement[] e) { var r = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var x in e) { if (x is FrameworkElement f && r.Children.Count > 0) f.Margin = new Thickness(8, f.Margin.Top, 0, f.Margin.Bottom); r.Children.Add(x); } return r; }
        // Saves a moment after the last key, and at once when the box is left. A required box goes back to its last text when it is left empty.
        TextBox Box(string text, Action<string> changed, bool multi = false, bool required = false)
        {
            var b = new TextBox { Text = text, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap }; if (multi) b.MinHeight = 84; string last = text; var typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            void Done() { typing.Stop(); if (b.Text == last || (required && b.Text.Trim() == "")) return; last = b.Text; changed(b.Text); }
            typing.Tick += (s, e) => Done(); b.TextChanged += (s, e) => { typing.Stop(); typing.Start(); }; b.LostKeyboardFocus += (s, e) => { Done(); if (required && b.Text.Trim() == "") b.Text = last; }; b.Unloaded += (s, e) => Done();
            if (!multi) b.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Done(); Blur(); } }; return b;
        }
        ComboBox Pick<V>(IEnumerable<(string name, V value)> items, V selected, Action<V> changed)
        {
            var c = new ComboBox(); foreach (var (name, value) in items) { var i = new ComboBoxItem { Content = name, Tag = value }; c.Items.Add(i); if (Equals(value, selected)) c.SelectedItem = i; }
            c.SelectionChanged += (s, e) => { if (c.SelectedItem is ComboBoxItem i) changed((V)i.Tag); }; return c;
        }
        public void Say(string s, bool undo = false) { ToastText.Text = s; ToastUndo.Visibility = undo ? Visibility.Visible : Visibility.Collapsed; toastTimer.Interval = TimeSpan.FromSeconds(undo ? 10 : 5); Toast.Visibility = Visibility.Visible; Fade(Toast); toastTimer.Stop(); toastTimer.Start(); }
        void Commit() { app.Changed(); refresh.Start(); }

        public void RefreshAll()
        {
            if (!Cfg.Profiles.Contains(profile)) profile = Cfg.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? Cfg.Default;
            AutoSwitch.IsChecked = Cfg.AutoSwitch; ShowPaused(); FillProfiles(); FillPage();
        }
        void Nav(object s, RoutedEventArgs e)
        {
            if (PageCheck == null) return; StopRecording(); EndCheck(); var tag = (string)((FrameworkElement)s).Tag;
            foreach (var p in new FrameworkElement[] { PageProfiles, PageMacros, PageSettings, PageCheck }) { bool on = p.Name == tag; if (on && p.Visibility != Visibility.Visible) Fade(p); p.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
            FillPage();
        }
        void FillPage() // only the page in front is built: the others would take memory for nothing
        {
            if (PageMacros.Visibility == Visibility.Visible) FillMacros(); else if (PageSettings.Visibility == Visibility.Visible) FillSettings(); else if (PageCheck.Visibility == Visibility.Visible) FillCheck(); else { Draw(); FillEditor(); }
        }
        async void UpdateStatus()
        {
            var paths = await Task.Run(() => Native.HidPaths()); Device.Use(Cfg, paths); var d = Device.Active; // follows a device that is plugged in or paired
            var (on, battery) = await Task.Run(() => Native.MouseStatus(d, paths));
            FilterHint.Visibility = on && Filter.For(d) && !Filter.Current ? Visibility.Visible : Visibility.Collapsed; FilterHintText.Text = Filter.Installed == null ? "Set up the extra buttons" : "Update the driver for DPI";
            StatusDot.Fill = B(on ? "Good" : "Muted"); StatusText.Text = d.Name; StatusText.Foreground = B(on ? "Text" : "Muted"); Status.ToolTip = on ? "Connected" : "Not connected"; bool power = on && battery >= 0;
            BatteryText.Text = power ? battery + "%" : on ? "" : "Not connected"; BatteryIcon.Text = power ? (battery >= 95 ? "\uE83F" : ((char)(0xE850 + battery / 10)).ToString()) : ""; BatteryIcon.Foreground = B(power && battery < 20 ? "Accent" : "Muted");
        }
        void SetUpFilter(object s, RoutedEventArgs e) => ChangeFilter(true);
        async void ChangeFilter(bool install)
        {
            var problem = await Task.Run(() => Filter.Elevate(install));
            Say(problem ?? (install ? "Driver set up. Press an extra button to try it, and pick a DPI in the profile." : "Removed. The mouse uses only Windows' own driver again."));
            UpdateStatus(); if (PageSettings.Visibility == Visibility.Visible) FillSettings();
        }
        static void OnToggle(CheckBox c, Action a) { c.Checked += (s, e) => a(); c.Unchecked += (s, e) => a(); }
        void AutoSwitchChanged(object s, RoutedEventArgs e) { if (Cfg.AutoSwitch == (AutoSwitch.IsChecked == true)) return; Cfg.AutoSwitch = !Cfg.AutoSwitch; app.Changed(); if (Cfg.AutoSwitch) app.Input.CheckForeground(); }

        // ---------- profiles ----------
        void FillProfiles()
        {
            bool keys = ProfileList.IsKeyboardFocusWithin; filling = true; ProfileList.Items.Clear(); var active = app.Engine.Current.Id;
            foreach (var p in Cfg.Profiles.OrderByDescending(p => p.Id == Cfg.DefaultProfile).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                bool none = p.Id != Cfg.DefaultProfile && p.Apps.Count == 0; var i = new ListBoxItem { Tag = p };
                var name = OneLine(T(p.Name, 13.5)); var sub = OneLine(T((p.Off ? "Off · " : "") + (p.Id == Cfg.DefaultProfile ? "Everywhere else" : none ? "No app linked" : string.Join(", ", p.Apps.Select(x => Path.GetFileNameWithoutExtension(x)))), 11.5, "Muted", false, 1));
                var d = new DockPanel(); var icon = AppIcon(p, 32); icon.Margin = new Thickness(0, 0, 12, 0); d.Children.Add(icon); if (p.Off) icon.Opacity = name.Opacity = 0.45;
                var more = IconBtn("\uE712", "Options for " + p.Name, () => { ProfileList.SelectedItem = i; ProfileList.ContextMenu.PlacementTarget = i; ProfileList.ContextMenu.IsOpen = true; }); more.Focusable = false; more.Opacity = p == profile ? 1 : 0; DockPanel.SetDock(more, Dock.Right); d.Children.Add(more);
                i.MouseEnter += (s, e) => more.Opacity = 1; i.MouseLeave += (s, e) => more.Opacity = p == profile ? 1 : 0;
                if (p.Id == active) { var dot = new Ellipse { Width = 7, Height = 7, Fill = B("Good"), ToolTip = "Active now", Margin = new Thickness(6, 0, 2, 0) }; DockPanel.SetDock(dot, Dock.Right); d.Children.Add(dot); }
                d.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } });
                i.Content = d; Named(i, p.Name); ProfileList.Items.Add(i); if (p == profile) ProfileList.SelectedItem = i;
            }
            filling = false; if (keys) Dispatcher.BeginInvoke(new Action(() => (ProfileList.SelectedItem as ListBoxItem)?.Focus()), DispatcherPriority.Loaded);
        }
        void ProfilePicked(object s, SelectionChangedEventArgs e)
        {
            if (filling || !(ProfileList.SelectedItem is ListBoxItem i)) return;
            StopRecording(); profile = (Profile)i.Tag; Draw(); FillEditor(); refresh.Start(); if (!Cfg.AutoSwitch && !profile.Off) app.Engine.Switch(profile.Id);
        }
        void ShowProfile(Profile p, bool settings = true) { StopRecording(); profile = p; if (settings) control = null; FillProfiles(); ProfileList.ScrollIntoView(ProfileList.SelectedItem); Draw(); FillEditor(); }
        void ShowProfileSettings(object s, RoutedEventArgs e) { ShowProfile(profile); EditorScroll.ScrollToTop(); FocusLater(nameBox); }
        void FocusLater(TextBox b) => Dispatcher.BeginInvoke(new Action(() => { b.Focus(); b.SelectAll(); }), DispatcherPriority.Input);
        void StartRename() => FocusLater(title);
        void ProfileDoubleClick(object s, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(ProfileList, (DependencyObject)e.OriginalSource) is ListBoxItem) StartRename(); }
        void Rename(Profile p, string v) { if (p.Name == v.Trim() || v.Trim() == "") return; p.Name = v.Trim(); Commit(); }

        void FillProfileMenu(object s, RoutedEventArgs e)
        {
            var m = ProfileList.ContextMenu; var p = profile; m.Items.Clear(); bool def = p.Id == Cfg.DefaultProfile;
            void Item(string icon, string text, Action a, bool on = true, string keys = "") { var i = new MenuItem { Header = text, Icon = icon, IsEnabled = on, InputGestureText = keys }; i.Click += (o, x) => a(); m.Items.Add(i); }
            Item("\uE8AC", "Rename", StartRename, true, "F2"); Item("\uE71B", "Link an app", () => LinkApp(p), !def); Item("\uE768", "Use this profile now", () => { app.Cfg.AutoSwitch = false; app.Changed(); app.Engine.Switch(p.Id); RefreshAll(); Say(p.Name + " is on. Auto switch is off, so it stays on."); }, !p.Off && (p.Id != app.Engine.Current.Id || Cfg.AutoSwitch)); Item("\uE80F", "Make this the default", () => MakeDefault(p), !def);
            Item("\uE7E8", p.Off ? "Turn on" : "Turn off", () => SetOff(p, !p.Off), !def);
            m.Items.Add(new Separator()); Item("\uE8C8", "Duplicate", () => Duplicate(p)); Item("\uEDE1", "Export to a file", () => Export(p)); Item("\uE777", "Reset all buttons", () => { p.Buttons.Clear(); p.Shift.Clear(); Commit(); FillEditor(); Say("All buttons of " + p.Name + " are back to standard.", true); }, p.Buttons.Count + p.Shift.Count > 0);
            m.Items.Add(new Separator()); Item("\uE74D", "Delete", () => DeleteProfile(p), Cfg.Profiles.Count > 1, "Del");
        }
        void MakeDefault(Profile p) { Cfg.DefaultProfile = p.Id; p.Off = false; Commit(); ShowProfile(p); }
        // An off profile keeps its buttons and apps, but is never used: its apps get the default profile until it is turned on again.
        void SetOff(Profile p, bool off) { if (p.Off == off || p.Id == Cfg.DefaultProfile) return; p.Off = off; Commit(); FillProfiles(); FillEditor(); Say(off ? $"{p.Name} is off. Its apps use {Cfg.Default.Name} until you turn it on again." : $"{p.Name} is on again.", true); }
        void Duplicate(Profile p) { var n = Store.Copy(p); n.Id = Guid.NewGuid().ToString("N"); n.Name += " copy"; n.Apps.Clear(); Cfg.Profiles.Add(n); Commit(); ShowProfile(n); StartRename(); }
        void DeleteProfile(Profile p)
        {
            if (Cfg.Profiles.Count == 1) { Say("This is your only profile, so it can't be deleted."); return; }
            bool def = p.Id == Cfg.DefaultProfile; Cfg.Profiles.Remove(p); if (def) Cfg.DefaultProfile = Cfg.Profiles[0].Id;
            Commit(); ShowProfile(Cfg.Default); Say($"{p.Name} was deleted." + (def ? $" {profile.Name} is now the default." : ""), true);
        }
        void Export(Profile p)
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = string.Concat(p.Name.Split(Path.GetInvalidFileNameChars())) + ".mhub", Filter = "M Hub profile|*.mhub" }; if (d.ShowDialog(this) != true) return;
            try { File.WriteAllText(d.FileName, Store.ToJson(Store.Pack(p, Cfg))); Say(p.Name + " was exported."); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { Say("The file can't be written: " + x.Message); }
        }
        void ImportProfile()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "M Hub profile|*.mhub;*.mchub;*.mouse9;*.json" }; if (d.ShowDialog(this) != true) return;
            try { var p = Store.Unpack(File.ReadAllText(d.FileName), Cfg); Commit(); ShowProfile(p); Say(p.Name + " was imported.", true); }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is InvalidOperationException || x is InvalidDataException) { Say("That file can't be read: " + x.Message); }
        }

        // ---------- picking an app ----------
        void NewProfile(object s, RoutedEventArgs e) => PickApp("New profile", "Choose the app this profile is for. It switches on when you use that app.", true, (name, path) =>
        {
            if (path != "" && Cfg.LinkedTo(path) is Profile q) { ShowProfile(q); Say(name + " already has a profile."); return; }
            var p = new Profile(); if (path != "") { p.Name = name; p.Apps.Add(path); } Cfg.Profiles.Add(p); Commit(); ShowProfile(p); if (path == "") StartRename();
        });
        void LinkApp(Profile p) => PickApp("Link an app", p.Name + " switches on when you use this app.", false, (name, path) =>
        {
            var other = Cfg.LinkedTo(path); if (other == p) { ShowProfile(p); Say(name + " is already linked."); return; }
            if (other != null) other.Apps.RemoveAll(a => Config.SameApp(a, path)); p.Apps.Add(path); if (p.Name == "New profile") p.Name = name; Commit(); ShowProfile(p); if (other != null) Say($"{name} moved here from {other.Name}.", true);
        });
        void PickApp(string head, string text, bool fresh, Action<string, string> picked)
        {
            void Done(string name, string path) { CloseDialog(); picked(name, path); }
            var find = new TextBox(); Named(find, "Search apps"); var hint = T("Search apps", 13, "Muted"); hint.Margin = new Thickness(13, 0, 0, 0); hint.VerticalAlignment = VerticalAlignment.Center; hint.IsHitTestVisible = false;
            var list = new ListBox { Height = 372, Margin = new Thickness(-8, 12, -8, 0) }; Named(list, "Apps"); var wait = T("Looking for apps", 13, "Muted"); wait.Margin = new Thickness(10); list.Items.Add(new ListBoxItem { Content = wait, IsEnabled = false });
            var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false }; var cancel = Btn("Cancel", () => cancelDialog()); cancel.Background = B("Hover"); DockPanel.SetDock(cancel, Dock.Right); buttons.Children.Add(cancel);
            var browse = Btn("Browse", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Apps|*.exe" }; if (d.ShowDialog(this) == true) Done(Native.AppName(d.FileName), d.FileName); }); browse.Background = B("Hover"); buttons.Children.Add(browse);
            if (fresh) { var blank = Btn("Without an app", () => Done("", "")); var file = Btn("Import file", () => { CloseDialog(); ImportProfile(); }); foreach (var b in new[] { blank, file }) { b.Background = B("Hover"); b.Margin = new Thickness(8, 0, 0, 0); buttons.Children.Add(b); } }
            void Choose() { if (list.SelectedItem is ListBoxItem i && i.Tag is App1 a) Done(a.Name, a.Path); }
            void Filter() { hint.Visibility = find.Text == "" ? Visibility.Visible : Visibility.Collapsed; list.SelectedItem = null; foreach (ListBoxItem i in list.Items) if (i.Tag is App1 a) { bool on = a.Name.IndexOf(find.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0 || Path.GetFileName(a.Path).IndexOf(find.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0; i.Visibility = on ? Visibility.Visible : Visibility.Collapsed; if (on && list.SelectedItem == null && find.Text != "") list.SelectedItem = i; } }
            find.TextChanged += (s, e) => Filter(); find.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Choose(); } if (e.Key == Key.Down) { e.Handled = true; var i = list.SelectedItem as ListBoxItem ?? list.Items.Cast<ListBoxItem>().FirstOrDefault(x => x.IsEnabled && x.Visibility == Visibility.Visible); if (i != null) { list.SelectedItem = i; i.Focus(); } } };
            list.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Choose(); } }; list.PreviewMouseLeftButtonUp += (s, e) => { if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) Choose(); };
            OpenDialog(520, new StackPanel { Children = { T(head, 19, "Text", true, 0, 4), T(text, 13, "Muted", false, 0, 16), new Grid { Children = { find, hint } }, list, buttons } }, find, () => { });
            async void Load()
            {
                var apps = await Task.Run(() => Native.Apps()); list.Items.Clear();
                foreach (var a in apps)
                {
                    var icon = AppIcon(a.Path, a.Name, 30); icon.Margin = new Thickness(0, 0, 12, 0); var d = new DockPanel { Children = { icon } }; if (a.Open) { var t = T("Open now", 11.5, "Good"); t.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(t, Dock.Right); d.Children.Add(t); }
                    d.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { OneLine(T(a.Name, 13.5)), OneLine(T(Path.GetFileName(a.Path) + (Cfg.LinkedTo(a.Path) is Profile q ? ", used by " + q.Name : ""), 11.5, "Muted", false, 1)) } });
                    var i = new ListBoxItem { Content = d, Tag = a }; Named(i, a.Name); list.Items.Add(i);
                }
                if (apps.Count == 0) list.Items.Add(new ListBoxItem { Content = T("No apps found. Use Browse.", 13, "Muted"), IsEnabled = false }); Filter();
            }
            Load();
        }
        // While a Shift layer button is held, the window shows that layer, and goes back to the one shown before when it's let go,
        // unless a part of the mouse was picked meanwhile: that was picked to edit its shifted action, so the Shift layer stays.
        bool? layerBefore;
        void ShowShift(bool on)
        {
            if (recorder != null) return; // never cut a key recording short
            if (on) { layerBefore ??= LayerShift.IsChecked == true; LayerShift.IsChecked = true; }
            else if (layerBefore is bool was) { layerBefore = null; (was ? LayerShift : LayerNormal).IsChecked = true; }
        }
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
        // Views, labels and drawings come from Devices/<id>/device.json. One label per physical part, so each part needs only one line, which ends at the data-pin of the label's "pin".
        int view; // index into Device.Active.Views
        static void Place(SvgArt a, double k, double x, double y) { var m = a.Turn; m.Append(new Matrix(k, 0, 0, k, x - a.Box.X * k, y - a.Box.Y * k)); a.Canvas.RenderTransform = new MatrixTransform(m); }
        static UIElement Mini(Device d, string file) { var a = new SvgArt(d, file); foreach (UIElement e in a.Canvas.Children) { e.Effect = null; e.IsHitTestVisible = false; } Place(a, 1, 0, 0); return new Viewbox { Height = 34, Width = 52, Child = new Canvas { Width = a.Box.Width, Height = a.Box.Height, Children = { a.Canvas } } }; }
        void Light(SvgArt a, string id) { if (id != null && a.Parts.TryGetValue(id, out var part)) foreach (var s in part) { s.Fill = B("AccentFill"); s.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xFF, 0x6A, 0x3D), ShadowDepth = 0, BlurRadius = 22, Opacity = 0.75 }; } }

        void StageSized(object s, SizeChangedEventArgs e) => Draw();
        void FillViews()
        {
            var d = Device.Active; view = Math.Min(view, d.Views.Count - 1); ViewTiles.Children.Clear(); ViewTiles.Visibility = d.Views.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < d.Views.Count; i++)
            {
                int n = i; var t = new RadioButton { Style = (Style)FindResource("Tile"), GroupName = "view", IsChecked = i == view, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0), ToolTip = d.Views[i].Name + " view", Content = Mini(d, d.Views[i].Art) };
                Named(t, d.Views[i].Name); t.Checked += (s, e) => { view = n; Draw(); Fade(Stage); }; ViewTiles.Children.Add(t);
            }
        }
        void PickControl(string id)
        {
            StopRecording(); control = id; if (layerBefore != null) layerBefore = true; int v = Device.Active.Views.IndexOf(Device.Active.ViewOf(id));
            if (v != view) ((RadioButton)ViewTiles.Children[v]).IsChecked = true; else Draw(); // show the view that has its label
            FillEditor();
        }

        void Draw()
        {
            if (Stage == null || title == null) return; bool keys = Stage.IsKeyboardFocusWithin; ProfileIcon.Content = AppIcon(profile, 40); Stage.Children.Clear(); ProfileSettings.Background = control == null ? B("Hover") : Brushes.Transparent;
            foreach (var b in new[] { title, nameBox?.Tag == profile ? nameBox : null }) if (b != null && !b.IsKeyboardFocused && b.Text != profile.Name) b.Text = profile.Name;
            double w = Stage.ActualWidth, h = Stage.ActualHeight; if (w < 50 || h < 50) return; // not laid out yet
            var dev = Device.Active; var v = dev.Views[view]; var art = new SvgArt(dev, v.Art); const double least = 150, line = 46, row = 32; double lap = v.LabelOverlap; // where the device is slimmer, labels on the left may reach into its box
            double k = Math.Max(0.3, Math.Min(h * 0.98 / art.Box.Height, (w - 2 * least) / (art.Box.Width - lap))), mw = art.Box.Width * k, mh = art.Box.Height * k, x0 = (w - mw - lap * k) / 2, y0 = (h - mh) / 2;
            var spot = new Ellipse { Width = Math.Min(w, Math.Max(mw, mh) * 1.5), Height = mh * 1.15, Fill = B("Spot"), IsHitTestVisible = false }; Canvas.SetLeft(spot, x0 + (mw - spot.Width) / 2); Canvas.SetTop(spot, y0 + mh / 2 - spot.Height / 2); Stage.Children.Add(spot);
            Place(art, k, x0, y0); Light(art, control); Stage.Children.Add(art.Canvas);
            var labels = new Dictionary<string, Button>(); var plain = art.Parts.SelectMany(p => p.Value).ToDictionary(s => s, s => (s.Stroke, s.StrokeThickness));
            void Glow(string id, bool on) { if (id != control && art.Parts.TryGetValue(id, out var ps)) foreach (var s in ps) { s.Stroke = on ? B("Accent") : plain[s].Stroke; s.StrokeThickness = on ? 1.8 : plain[s].StrokeThickness; } if (labels.TryGetValue(id, out var l) && id != control) l.Background = on ? B("Raised") : Brushes.Transparent; }
            foreach (var part in art.Parts) foreach (var shape in part.Value) { var id = part.Key; shape.Cursor = Cursors.Hand; shape.ToolTip = dev.NameOf(id); shape.MouseEnter += (s, e) => Glow(id, true); shape.MouseLeave += (s, e) => Glow(id, false); shape.MouseLeftButtonUp += (s, e) => PickControl(id); }

            void At(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); Stage.Children.Add(e); }
            Button One(string id, UIElement content, double width, double height)
            {
                Layer.TryGetValue(id, out var b); bool sel = id == control; var l = new Button { Width = width, Height = height, Padding = new Thickness(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = sel ? B("AccentSoft") : Brushes.Transparent, Content = content, ToolTip = Device.Active.NameOf(id) + ": " + Describe(b) };
                Named(l, Device.Active.NameOf(id) + ": " + Describe(b)); l.Click += (s, e) => PickControl(id); l.MouseEnter += (s, e) => Glow(id, true); l.MouseLeave += (s, e) => Glow(id, false); labels[id] = l; return l;
            }
            TextBlock Does(string id, double size) { Layer.TryGetValue(id, out var b); bool set = b != null && b.Kind != Kind.Default; return OneLine(T(Describe(b), size, set ? "Text" : "Muted", set)); }
            foreach (var c in v.Labels)
            {
                if (!art.Pins.TryGetValue(c.Pin, out var raw)) continue; bool one = c.Controls.Count == 1, sel = c.Controls.Contains(control); var pin = new Point((raw.X - art.Box.X) * k + x0, (raw.Y - art.Box.Y) * k + y0);
                bool left = c.Side == "left"; double width = Math.Min(230, Math.Max(least, x0 + lap * k - 8)), x = left ? 0 : w - width, top = pin.Y - (one ? line + 4 : 24); var head = T(c.Title, 12, "Muted");
                Stage.Children.Add(new Line { X1 = left ? 0 : w, Y1 = pin.Y, X2 = pin.X, Y2 = pin.Y, Stroke = B(sel ? "Accent" : "Muted"), StrokeThickness = sel ? 1.5 : 1, Opacity = sel ? 1 : 0.55, IsHitTestVisible = false });
                double r = sel ? 9 : 7; At(new Ellipse { Width = r, Height = r, Fill = B(sel ? "Accent" : "Text"), Stroke = B("Bg"), StrokeThickness = 1.5, IsHitTestVisible = false }, pin.X - r / 2, pin.Y - r / 2);
                if (one) { At(One(c.Controls[0], new StackPanel { Children = { head, Does(c.Controls[0], 14.5) } }, width, line), x, top); continue; }
                head.Margin = new Thickness(8, 0, 0, 0); At(head, x, top); double y = top + 30;
                foreach (var id in c.Controls) { var g = Glyph(Device.Glyph(dev.Get(id).Icon), 12); g.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(g, Dock.Left); var t = Does(id, 13.5); t.VerticalAlignment = VerticalAlignment.Center; At(One(id, new DockPanel { Children = { g, t } }, width, row - 2), x, y); y += row; }
            }
            if (keys && control != null && labels.TryGetValue(control, out var last)) last.Focus();
        }

        // ---------- editor ----------
        static readonly (string name, string value)[] MouseActions = { ("Left click", "1"), ("Right click", "2"), ("Middle click", "3"), ("Back", "4"), ("Forward", "5"), ("Double click", "double"), ("Pointer faster", "faster"), ("Pointer slower", "slower"), ("Scroll up", "wheelup"), ("Scroll down", "wheeldown"), ("Scroll left", "wheelleft"), ("Scroll right", "wheelright") };
        static readonly (string name, string icon, Kind value)[] Kinds = { ("Standard", "\uE962", Kind.Default), ("Shortcut", "\uE765", Kind.Keys), ("Macro", "\uE945", Kind.Macro), ("Mouse action", "\uE7C9", Kind.Mouse), ("Type text", "\uE8D2", Kind.Text), ("Open app, link", "\uE8A7", Kind.Launch), ("Switch profile", "\uE8AB", Kind.Profile), ("Shift layer", "\uE81E", Kind.Shift), ("Precision aim", "\uE81D", Kind.Precision), ("Do nothing", "\uE711", Kind.Disabled) };
        static Binding clip; // copied assignment
        void Head(string icon, string title, string sub, params Button[] tools)
        {
            var box = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Background = B("Raised"), Margin = new Thickness(0, 0, 14, 0), Child = Glyph(icon, 19, "Text") };
            Editor.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 4), Children = { box } }); var dock = (DockPanel)Editor.Children[0]; foreach (var t in tools.Reverse()) { t.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(t, Dock.Right); dock.Children.Add(t); }
            dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { OneLine(T(title, 19, "Text", true)), OneLine(T(sub, 12, "Muted", false, 1)) } });
        }

        void FillEditor()
        {
            if (Editor == null) return; nameBox = null; Editor.Children.Clear(); if (control == null) { FillProfileEditor(); return; }
            var layer = Layer; layer.TryGetValue(control, out var b); b ??= new Binding(); var c = control; void Add(UIElement e) => Editor.Children.Add(e);
            void Set() { if (b.Kind == Kind.Default) layer.Remove(c); else layer[c] = b; Commit(); }
            void SetAndRefresh() { Set(); FillEditor(); }
            Head(Kinds.First(k => k.value == b.Kind).icon, Device.Active.NameOf(c), LayerShift.IsChecked == true ? profile.Name + ", shift layer" : profile.Name,
                IconBtn("\uE8C8", "Copy this assignment", () => { clip = Store.Copy(b); Say("Copied. Pick another button and paste."); FillEditor(); }, b.Kind != Kind.Default), IconBtn("\uE77F", "Paste the copied assignment", () => { b = Store.Copy(clip); SetAndRefresh(); }, clip != null));
            if (LayerShift.IsChecked == true && !profile.Buttons.Values.Any(x => x.Kind == Kind.Shift)) Add(T("No button turns this layer on yet. In the normal layer, give a button the “Shift layer” action.", 12.5, "Accent", false, 14));
            var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) }; Add(Label("Action")); Add(tiles);
            foreach (var (name, icon, k) in Kinds)
            {
                var g = Glyph(icon, 15); g.Margin = new Thickness(0, 0, 10, 0); g.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
                var tile = new RadioButton { Style = (Style)FindResource("Tile"), GroupName = "kind", Margin = new Thickness(3), IsChecked = k == b.Kind, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { g, new TextBlock { Text = name } } } }; Named(tile, name);
                tile.Checked += (s, e) => { bool keys = tile.IsKeyboardFocused; StopRecording(); b = new Binding { Kind = k }; if (k == Kind.Mouse) b.Value = "1"; if (k == Kind.Precision) b.Value = "3"; if (k == Kind.Profile) b.Value = "next"; SetAndRefresh(); if (keys) Editor.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().First().Children.OfType<RadioButton>().First(x => x.IsChecked == true).Focus(); };
                tiles.Children.Add(tile);
            }
            switch (b.Kind)
            {
                case Kind.Keys:
                    var well = new Border { Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), MinHeight = 92, Padding = new Thickness(14), Margin = new Thickness(0, 22, 0, 0) };
                    void Show(IEnumerable<int> keys, string none) { if (keys.Any()) { well.Child = Caps(keys, 16); well.Child.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); } else { var t = T(none, 14, "Muted"); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; well.Child = t; } }
                    Show(b.Keys, "No shortcut yet"); Add(well);
                    Button rec = null; rec = Btn(b.Keys.Count == 0 ? "Record shortcut" : "Record a new one", () =>
                    {
                        if (recorder != null) { StopRecording(); FillEditor(); return; }
                        var keys = new List<int>(); rec.Content = "Cancel"; rec.Style = (Style)FindResource("Live"); well.BorderBrush = B("Accent"); Show(keys, "Press the keys now"); recorder = new KeyRecorder();
                        recorder.Key += (vk, down) => { if (down) { keys.Add(vk); Show(keys, ""); } else if (keys.Count > 0 && recorder?.HeldCount == 0) Dispatcher.BeginInvoke(new Action(() => { StopRecording(); b.Keys = keys; b.Label = ""; SetAndRefresh(); })); };
                    }, b.Keys.Count == 0 ? "Primary" : null); rec.Margin = new Thickness(0, 8, 0, 0); Add(rec);
                    var common = new ComboBox { Margin = new Thickness(0, 8, 0, 0) }; common.Items.Add(new ComboBoxItem { Content = "Common shortcuts" }); common.SelectedIndex = 0; Named(common, "Common shortcuts");
                    foreach (var group in KeyNames.Presets.GroupBy(x => x.group))
                    {
                        common.Items.Add(new ComboBoxItem { Content = group.Key, IsEnabled = false });
                        foreach (var x in group) { var keys = T(KeyNames.Chord(x.keys), 12, "Muted"); keys.Margin = new Thickness(24, 0, 0, 0); DockPanel.SetDock(keys, Dock.Right); var i = new ComboBoxItem { HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = x.keys, Content = new DockPanel { Children = { keys, T(x.name) } } }; Named(i, x.name); common.Items.Add(i); }
                    }
                    common.SelectionChanged += (s, e) => { if (common.SelectedItem is ComboBoxItem i && i.Tag is int[] keys) { b.Keys = keys.ToList(); b.Label = System.Windows.Automation.AutomationProperties.GetName(i); SetAndRefresh(); } }; Add(common);
                    Add(T("The keys stay down for as long as you hold the button.", 12, "Muted", false, 14)); break;
                case Kind.Mouse: Add(Label("Mouse action")); Add(Pick(MouseActions, b.Value, v => { b.Value = v; b.Label = ""; Set(); })); break;
                case Kind.Macro:
                    Add(Label("Macro")); Add(Pick(Cfg.Macros.OrderBy(m => m.Name).Select(m => (m.Name, m.Id)), b.Value, v => { b.Value = v; b.Label = ""; SetAndRefresh(); }));
                    var make = Btn("Create new macro", () => { var m = new Macro { Name = profile.Name + ": " + Device.Active.NameOf(c) }; Cfg.Macros.Add(m); b.Value = m.Id; b.Label = ""; Set(); OpenMacro(m); }); if (Cfg.FindMacro(b.Value) is Macro cur) Add(Pad(Row(Btn("Edit macro", () => OpenMacro(cur)), make))); else Add(Pad(make)); break;
                case Kind.Text: Add(Label("Text to type")); Add(Box(b.Value, v => { b.Value = v; Set(); }, true)); Add(T("Saved as plain text, also in your backups. Don't store passwords here.", 12, "Muted", false, 10)); break;
                case Kind.Launch:
                    Add(Label("App, file, folder or web address")); Add(Box(b.Value, v => { b.Value = v; Set(); }));
                    Add(Pad(Btn("Browse", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Apps and files|*.*", DereferenceLinks = false }; if (d.ShowDialog(this) == true) { b.Value = "\"" + d.FileName + "\""; SetAndRefresh(); } })));
                    Add(T("To pass arguments, put the path in quotes and write them after it.", 12, "Muted", false, 10)); break;
                case Kind.Profile: Add(Label("Switch to")); Add(Pick(new[] { ("Next profile", "next"), ("Previous profile", "prev") }.Concat(Cfg.Profiles.Select(p => (p.Off ? p.Name + " (off)" : p.Name, p.Id))), b.Value, v => { b.Value = v; Set(); })); if (Cfg.AutoSwitch) Add(T("Switching with the active app takes over again when you change windows.", 12, "Muted", false, 10)); break;
                case Kind.Shift: Add(T("While you hold this button, every other button uses its shift layer. Set those up under “Shift layer” above the mouse.", 13, "Muted", false, 14)); break;
                case Kind.Precision: Add(Label("Pointer speed while held")); Add(Speed(int.TryParse(b.Value, out int sp) ? sp : 3, 1, v => v + " of 20", v => { b.Value = v.ToString(); Set(); })); Add(T("Uses the Windows pointer speed, so games that read the mouse directly ignore it.", 12, "Muted", false, 10)); break;
                case Kind.Default: Add(T(LayerShift.IsChecked == true ? "Does the same as in the normal layer." : "The button works the way Windows handles it without this app.", 13, "Muted", false, 14)); break;
            }
            if (b.Kind != Kind.Default)
            {
                Add(Label("Name shown on the mouse (optional)")); Add(Box(b.Label, v => { b.Label = v.Trim(); Set(); }));
            }
            if (c == "Left" && b.Kind != Kind.Default && !Engine.HasLeftClick(profile)) Add(T("Not active yet: first give another button the “Left click” mouse action, so you can always click.", 13, "Accent", false, 14));
        }
        static FrameworkElement Pad(FrameworkElement e) { e.Margin = new Thickness(0, 10, 0, 0); e.HorizontalAlignment = HorizontalAlignment.Left; return e; }
        UIElement Speed(int value, int min, Func<int, string> text, Action<int> changed, int max = 20)
        {
            var t = T(text(value)); t.Width = 110; t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(t, Dock.Right); var s = new Slider { Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1 };
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; later.Tick += (o, e) => { later.Stop(); changed((int)s.Value); };
            s.ValueChanged += (o, e) => { t.Text = text((int)s.Value); later.Stop(); later.Start(); }; return new DockPanel { Children = { t, s } };
        }

        void FillProfileEditor()
        {
            var p = profile; void Add(UIElement e) => Editor.Children.Add(e);
            Head("\uE713", "Profile settings", p.Off ? p.Name + ", off" : p.Name);
            if (p.Id != Cfg.DefaultProfile)
            {
                var on = new CheckBox { Content = "Profile is on", IsChecked = !p.Off }; OnToggle(on, () => SetOff(p, on.IsChecked != true)); Add(Pad(Row(on)));
                if (p.Off) Add(T($"Off: it is never switched to, and its apps use {Cfg.Default.Name}. Its buttons stay as they are.", 12, "Accent", false, 8));
            }
            Add(Label("Name")); nameBox = Box(p.Name, v => Rename(p, v), required: true); nameBox.Tag = p; Named(nameBox, "Name"); Add(nameBox); Add(Label("Switches on for"));
            if (p.Id == Cfg.DefaultProfile) Add(T("Every app that has no profile of its own. This is your default profile.", 13));
            else
            {
                foreach (var a in p.Apps.ToList())
                {
                    var file = Path.GetFileName(a); var x = IconBtn("\uE711", "Unlink " + file, () => { p.Apps.Remove(a); Commit(); FillEditor(); }); DockPanel.SetDock(x, Dock.Right); var icon = AppIcon(a, file, 24); icon.Margin = new Thickness(0, 0, 10, 0); var n = OneLine(T(file)); n.VerticalAlignment = VerticalAlignment.Center; n.ToolTip = a;
                    Add(new Border { Background = B("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 4, 6), Margin = new Thickness(0, 0, 0, 6), Child = new DockPanel { Children = { icon, x, n } } });
                }
                if (p.Apps.Count == 0) Add(T("No app yet, so this profile never switches on by itself.", 13, "Accent", false, 0, 10));
                var link = Btn(p.Apps.Count == 0 ? "Link an app" : "Link another app", () => LinkApp(p), p.Apps.Count == 0 ? "Primary" : null); link.HorizontalAlignment = HorizontalAlignment.Left; Add(link); if (!Cfg.AutoSwitch) Add(T("Auto switch is off, so profiles only change by hand.", 12, "Accent", false, 10));
            }
            Add(Label("Pointer speed (applies to every mouse)")); Add(Speed(p.PointerSpeed, 0, v => v == 0 ? "Windows setting" : v + " of 20", v => { p.PointerSpeed = v; Commit(); }));
            if (Filter.For(Device.Active))
            {
                Add(Label($"DPI (this mouse only)")); Add(Speed(p.Dpi / 50, 0, v => v == 0 ? $"Sensor's own, {Filter.SensorDpi}" : v * 50 + " DPI", v => { p.Dpi = v * 50; Commit(); }, 80));
                if (!Filter.Current) Add(T(Filter.Installed == null ? "Needs M Hub's driver: set it up in Settings, under Extra buttons and DPI." : "Needs the newer M Hub driver: update it in Settings, under Extra buttons and DPI.", 12, "Accent", false, 10));
            }
            Add(Label("Shortcuts"));
            var gap = new CheckBox { Content = "Press the keys of a shortcut 15 ms apart", IsChecked = p.KeyGap }; OnToggle(gap, () => { p.KeyGap = gap.IsChecked == true; Commit(); }); Add(Row(gap));
            Add(T("Remote Desktop needs this, or shortcuts with Alt lose their Alt. Switch it off for games where every millisecond counts.", 12, "Muted", false, 6));
            Add(Label("Manage"));
            var del = Btn("Delete", () => DeleteProfile(p)); del.IsEnabled = Cfg.Profiles.Count > 1; Add(Row(Btn("Duplicate", () => Duplicate(p)), Btn("Export", () => Export(p)), del));
            if (p.Id != Cfg.DefaultProfile) Add(Pad(Btn("Make this the default", () => MakeDefault(p)))); if (Cfg.Profiles.Count == 1) Add(T("Your only profile can't be deleted.", 12, "Muted", false, 10));
            Add(T("Pick a part of the mouse to change what it does.", 12, "Muted", false, 22));
        }

        // ---------- macros ----------
        void OpenMacro(Macro m) { macro = m; NavMacros.IsChecked = true; }
        void FillMacros() { FillMacroList(); FillMacroEditor(); }
        void FillMacroList()
        {
            filling = true; MacroList.Items.Clear(); if (macro == null || !Cfg.Macros.Contains(macro)) macro = Cfg.Macros.FirstOrDefault(m => m.Id == macro?.Id) ?? Cfg.Macros.OrderBy(m => m.Name).FirstOrDefault();
            foreach (var m in Cfg.Macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)) { int n = m.Press.Count + (m.Mode == MacroMode.Sequence ? m.Hold.Count + m.Release.Count : 0); var i = new ListBoxItem { Content = new StackPanel { Children = { OneLine(T(m.Name, 13.5)), T(n == 1 ? "1 step" : n + " steps", 11.5, "Muted", false, 1) } }, Tag = m, ToolTip = m.Name }; Named(i, m.Name); MacroList.Items.Add(i); if (m == macro) MacroList.SelectedItem = i; }
            filling = false;
        }
        void MacroPicked(object s, SelectionChangedEventArgs e) { if (filling || !(MacroList.SelectedItem is ListBoxItem i)) return; StopRecording(); macro = (Macro)i.Tag; FillMacroEditor(); }
        void NewMacro(object s, RoutedEventArgs e) { StopRecording(); macro = new Macro(); Cfg.Macros.Add(macro); Commit(); FillMacros(); FocusLater((TextBox)MacroEditor.Children[0]); }

        bool recordDelays = true;
        void FillMacroEditor()
        {
            MacroEditor.Children.Clear(); var m = macro; void Add(UIElement e) => MacroEditor.Children.Add(e);
            if (m == null) { Add(Glyph("\uE945", 34)); ((TextBlock)MacroEditor.Children[0]).HorizontalAlignment = HorizontalAlignment.Left; Add(T("No macros yet", 24, "Text", true, 16)); Add(T("A macro plays a series of keys, clicks, text and pauses from one button.", 13, "Muted", false, 6, 16)); Add(Pad(Btn("New macro", () => NewMacro(null, null), "Primary"))); return; }
            var name = Box(m.Name, v => { m.Name = v.Trim(); Commit(); }, required: true); name.Style = (Style)FindResource("TitleBox"); name.Margin = new Thickness(-9, 0, 0, 0); Named(name, "Macro name"); Add(name);
            Add(Label("When the button is used")); Add(Pick(new[] { ("Play once per press", MacroMode.Once), ("Repeat while held", MacroMode.WhileHeld), ("Press to start repeating, press again to stop", MacroMode.Toggle), ("Sequence: separate steps for press, hold and release", MacroMode.Sequence) }, m.Mode, v => { m.Mode = v; Commit(); FillMacroEditor(); }));
            if (m.Mode != MacroMode.Once) { Add(Label("Pause between repeats (ms)")); var d = Box(m.RepeatDelay.ToString(), v => { m.RepeatDelay = int.TryParse(v, out int n) ? Math.Max(1, Math.Min(600000, n)) : 50; Commit(); }); d.Width = 100; d.HorizontalAlignment = HorizontalAlignment.Left; Add(d); }
            if (m.Mode == MacroMode.Sequence) { Steps("When pressed", m.Press); Steps("While held (repeats)", m.Hold); Steps("When released", m.Release); } else Steps("Steps", m.Press);
            int used = Cfg.Profiles.Sum(p => p.Buttons.Values.Concat(p.Shift.Values).Count(b => b.Kind == Kind.Macro && b.Value == m.Id));
            Add(T(used == 0 ? "Not assigned to a button yet." : $"Used by {used} button{(used == 1 ? "" : "s")}.", 12, "Muted", false, 26, 4));
            Add(Row(Btn("Duplicate", () => { var n = Store.Copy(m); n.Id = Guid.NewGuid().ToString("N"); n.Name += " copy"; Cfg.Macros.Add(n); macro = n; Commit(); FillMacros(); }), Btn("Delete macro", () =>
            {
                Cfg.Macros.Remove(m); foreach (var d in Cfg.Profiles.SelectMany(p => new[] { p.Buttons, p.Shift })) foreach (var k in d.Where(x => x.Value.Kind == Kind.Macro && x.Value.Value == m.Id).Select(x => x.Key).ToList()) d.Remove(k); macro = null; Commit(); FillMacros(); Say($"{m.Name} was deleted." + (used == 0 ? "" : $" {used} button{(used == 1 ? " is" : "s are")} back to standard."), true);
            })));
        }

        void Steps(string title, List<Step> steps)
        {
            void Add(UIElement e) => MacroEditor.Children.Add(e); void Redo() { Commit(); FillMacroEditor(); }
            Add(T(title, 15, "Text", true, 30, 10));
            for (int n = 0; n < steps.Count; n++)
            {
                int i = n; var s = steps[i]; FrameworkElement body; FrameworkElement Lead(string icon, string x) { var g = Glyph(icon, 13); g.Width = 20; var t = T(x, 13, "Muted"); t.Width = 74; return Row(g, t); }
                TextBox Num(Action<int> set, int max) { var b = Box(Math.Abs(s.Code).ToString(), v => { if (int.TryParse(v, out int x)) set(Math.Max(0, Math.Min(max, x))); Commit(); }); b.Width = 90; return b; }
                switch (s.Type)
                {
                    case StepType.Delay: var ms = T("ms", 13, "Muted"); ms.VerticalAlignment = VerticalAlignment.Center; body = Row(Lead("\uE916", "Wait"), Num(x => s.Code = x, 600000), ms); break;
                    case StepType.Text: var tx = Box(s.Text, v => { s.Text = v; Commit(); }); tx.Width = 330; body = Row(Lead("\uE8D2", "Type"), tx); break;
                    case StepType.Launch: var op = Box(s.Text, v => { s.Text = v; Commit(); }); op.Width = 330; body = Row(Lead("\uE8A7", "Open"), op); break;
                    case StepType.Wheel: case StepType.HWheel: body = Row(Lead("\uE74A", "Scroll"), Cap(s.Type == StepType.Wheel ? (s.Code > 0 ? "Up" : "Down") : s.Code > 0 ? "Right" : "Left")); break;
                    default:
                        bool press = s.Type == StepType.KeyDown || s.Type == StepType.MouseDown, key = s.Type == StepType.KeyDown || s.Type == StepType.KeyUp;
                        body = Row(Lead(press ? "\uE74B" : "\uE74A", press ? "Press" : "Release"), Cap(key ? KeyNames.Of(s.Code) : (MouseActions.FirstOrDefault(a => a.value == s.Code.ToString()).name ?? "Click"), 13)); break;
                }
                foreach (FrameworkElement f in ((StackPanel)body).Children) { f.VerticalAlignment = VerticalAlignment.Center; if (f is StackPanel lead) foreach (FrameworkElement g in lead.Children) g.VerticalAlignment = VerticalAlignment.Center; }
                void Move(int by) { steps.RemoveAt(i); steps.Insert(i + by, s); Redo(); }
                var tools = Row(IconBtn("\uE70E", "Move up", () => Move(-1), i > 0), IconBtn("\uE70D", "Move down", () => Move(1), i < steps.Count - 1), IconBtn("\uE711", "Remove step", () => { steps.RemoveAt(i); Redo(); })); foreach (FrameworkElement f in tools.Children) f.Margin = new Thickness(0); tools.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(tools, Dock.Right);
                bool wait = s.Type == StepType.Delay; Add(new Border { Background = wait ? Brushes.Transparent : B("Raised"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, wait ? 3 : 8, 8, wait ? 3 : 8), MinHeight = wait ? 40 : 50, Margin = new Thickness(0, 0, 0, 4), Child = new DockPanel { Children = { tools, body } } });
            }
            Button rec = null; rec = Btn("Record keys", () =>
            {
                if (recorder != null) { StopRecording(); Redo(); return; }
                rec.Content = "Stop recording"; rec.Style = (Style)FindResource("Live"); var clock = Stopwatch.StartNew(); bool first = true; var down = new List<int>(); recorder = new KeyRecorder();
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
        void FillSettings()
        {
            SettingsPanel.Children.Clear(); StackPanel body = null; void Add(UIElement e) => body.Children.Add(e);
            void Section(string title, string text)
            {
                body = new StackPanel(); var card = Card(body, 22); Grid.SetColumn(card, 1); var left = new StackPanel { Margin = new Thickness(0, 6, 36, 0), Children = { T(title, 18, "Text", true, 0, 6), T(text, 13, "Muted") } };
                SettingsPanel.Children.Add(new Grid { Margin = new Thickness(0, 0, 0, 20), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(320) }, new ColumnDefinition() }, Children = { left, card } });
            }
            hover = HoverNow; var (on, delay, raise) = hover; if (!on && delay == 0) delay = 100; // Windows starts at 0; 100 ms keeps windows from flicking past on the way
            Section("Hover activation", "Also called X-Mouse. The window under the pointer becomes the active one, so your shortcuts and the auto switch go to the app you point at. Windows passes over the desktop; while auto switch is on, M Hub activates it too. This is a Windows setting: it stays as it is when M Hub is closed.");
            var act = new CheckBox { Content = "Activate the window under the pointer", IsChecked = on }; var front = new CheckBox { Content = "Also bring it to the front", IsChecked = raise };
            var wait = Speed((delay + 5) / 10, 0, v => v == 0 ? "No delay" : v * 10 + " ms", v => { Native.HoverDelay = v * 10; hover = HoverNow; }, 100); Named(wait, "Delay");
            var warn = T("Hover activation is off, so shortcuts go to the window you last clicked, and the profile follows that window, even while the pointer is over another app. Turn it on for M Hub to work as intended.", 13, "Accent", false, 12); warn.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            OnToggle(act, () => { bool v = act.IsChecked == true; if (v) Native.HoverDelay = (int)((DockPanel)wait).Children.OfType<Slider>().First().Value * 10; Native.HoverActivate = v; hover = HoverNow; warn.Visibility = v ? Visibility.Collapsed : Visibility.Visible; ShowHoverWarning(); });
            OnToggle(front, () => { Native.HoverRaise = front.IsChecked == true; hover = HoverNow; });
            Add(Row(act)); Add(warn); Add(T("Delay before it activates", 13, "Muted", false, 18, 4)); Add(wait); Add(Pad(Row(front)));
            Section("Cloud backup", Cfg.BackupFolder == "" ? "Choose a folder inside OneDrive, Google Drive or Dropbox. Every change is then backed up there automatically." : $"Every change is saved about 20 seconds later, and your cloud app uploads it. The last {Store.KeepBackups} versions are kept.");
            if (Cfg.BackupFolder != "") { var g = Glyph("\uE753", 20, "Text"); g.Margin = new Thickness(0, 0, 14, 0); Add(new DockPanel { Margin = new Thickness(0, 0, 0, 16), Children = { g, T(Cfg.BackupFolder, 13.5) } }); }
            if (app.LastBackupProblem != null) Add(T("The last backup failed: " + app.LastBackupProblem, 13, "Accent", false, 0, 12));
            var choose = Btn(Cfg.BackupFolder == "" ? "Choose folder" : "Change folder", () => { using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Cfg.BackupFolder != "" ? Cfg.BackupFolder : Environment.GetEnvironmentVariable("OneDrive") ?? "" }; if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { Cfg.BackupFolder = d.SelectedPath; app.Changed(); app.BackupNow(); FillSettings(); } }, Cfg.BackupFolder == "" ? "Primary" : null);
            if (Cfg.BackupFolder == "") Add(Row(choose)); else Add(Row(Btn("Back up now", () => { var f = app.BackupNow(); Say(app.LastBackupProblem != null ? "The backup failed: " + app.LastBackupProblem : f == null ? "The latest backup is already up to date." : "Backed up."); FillSettings(); }, "Primary"), choose));
            List<FileInfo> list; try { list = Store.Backups(Cfg.BackupFolder); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { list = new List<FileInfo>(); Add(T("The backup folder can't be read: " + x.Message, 13, "Accent", false, 12)); }
            if (list.Count > 0)
            {
                Add(T("Earlier versions", 13, "Text", true, 26, 4));
                foreach (var f in list.Take(8))
                {
                    var r = Btn("Restore", () => Restore(f), "Quiet"); DockPanel.SetDock(r, Dock.Right); var n = f.Name; var t = T($"{f.LastWriteTime:g}"); t.Width = 150; t.VerticalAlignment = VerticalAlignment.Center; var pc = T(Store.PcOf(n), 13, "Muted"); pc.VerticalAlignment = VerticalAlignment.Center;
                    Add(new Border { BorderBrush = B("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 5, 0, 5), Child = new DockPanel { Children = { r, t, pc } } });
                }
            }
            Section("Old Mad Catz profiles", $"Brings in buttons, shortcuts and macros that the original software saved for the {Device.Active.Name}. Profiles you already have are left alone."); Add(Row(Btn("Import .pr0 profiles", ImportOld)));
            Section("Assignments", "Pause them to use the mouse as Windows handles it. You can also do this from the icon next to the clock."); var go = new CheckBox { Content = "Assignments are on", IsChecked = !app.Engine.Paused }; OnToggle(go, () => app.Engine.Paused = go.IsChecked != true); Add(Row(go));
            Section("Device", "M Hub shows and listens to one Mad Catz device at a time, and switches to one that is connected by itself. More devices come through pull requests: see CONTRIBUTING.md in the M-Hub repository.");
            Add(Pick(Device.All.Select(d => (d.Name, d)), Device.Active, d => Dispatcher.BeginInvoke(new Action(() => { Device.Select(d, Cfg); app.Changed(); }))));
            if (Device.Problems.Count > 0) Add(T("These device files could not be used:\n" + string.Join("\n", Device.Problems), 12, "Accent", false, 12));
            if (Filter.For(Device.Active))
            {
                var v = Filter.Installed; bool set = v != null, old = set && !Filter.Current;
                Section("Extra buttons and DPI", "Windows passes on only five mouse buttons, and the mouse's sensor has a fixed DPI. A small M Hub driver on the mouse's Bluetooth connection hands M Hub the other seven buttons and scales the movement to each profile's DPI. It is set up once per PC, as administrator. Remove leaves only Windows' own driver.");
                Add(T(!set ? "Not set up on this PC yet. Connect the mouse first." : old ? $"Version {v.ToString(2)} is set up, which has no DPI yet. Update it with the mouse connected." : $"Version {v.ToString(2)} is set up on this PC.", 13.5));
                Add(Pad(Row(old ? new[] { Btn("Update", () => ChangeFilter(true), "Primary"), Btn("Remove", () => ChangeFilter(false), "Quiet") } : new[] { Btn(set ? "Remove" : "Set up", () => ChangeFilter(!set), set ? "Quiet" : "Primary") })));
            }
            Section("Settings folder", "Everything M Hub saves is in this folder. Move it as a whole, or update by unpacking a new version into it after exiting M Hub from the icon next to the clock.");
            Add(T(!Store.Fallback ? Store.Dir : Store.Dir + "\nThe folder of MHub.exe can't be written to, so settings are kept here instead.", 13.5)); Add(Pad(Row(Btn("Open folder", () => Process.Start("explorer.exe", "\"" + Store.Dir + "\"")?.Dispose()))));
            Section("Startup", "Closing the window keeps M Hub running next to the clock. Switching startup off keeps the entry, switched off as in Task Manager. Remove deletes it from the registry.");
            var run = new CheckBox { Content = "Start with Windows", IsChecked = Autostart.On }; var entry = T("", 12, "Muted", false, 10); Button remove = null; remove = Btn("Remove startup entry", () => { Autostart.Remove(); run.IsChecked = false; ShowEntry(); Say("The startup entry was removed."); }, "Quiet");
            void ShowEntry() { var c = Autostart.Command; entry.Text = c == null ? "No startup entry in the registry." : (Autostart.On ? "Starts " : "Switched off. It would start ") + c; remove.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible; }
            OnToggle(run, () => { if (run.IsChecked == true) Autostart.Enable(); else if (Autostart.Command != null) Autostart.Disable(); ShowEntry(); }); ShowEntry(); Add(Row(run)); Add(entry); Add(Pad(Row(remove)));
            if (App.IsAdmin) Add(T("Running as administrator, so assignments also work in apps that do.", 12, "Muted", false, 14));
            else { Add(T("Apps that run as administrator, such as Task Manager and some games, only get your assignments if M Hub does too.", 12, "Muted", false, 14)); Add(Pad(Btn("Restart as administrator", () => { if (!app.RestartAsAdmin()) Say("M Hub was not restarted."); }))); }
            Section("Updates", "M Hub can update itself from its releases on GitHub. While automatic updates are off, it only goes online when you check.");
            var auto = new CheckBox { Content = "Update automatically", IsChecked = Cfg.AutoUpdate }; var updState = T("", 13.5, "Text", false, 10); var updBtn = Btn("", UpdateClicked);
            showUpdate = () => { updState.Text = $"This is version {Updater.Mine}." + (Updater.Status is string st ? " " + st : ""); updBtn.Content = Updater.Ready ? "Restart now" : Updater.Available != null ? $"Update to {Updater.Available.Version}" : "Check now"; updBtn.IsEnabled = !Updater.Busy;
                updBtn.Style = Updater.Ready || Updater.Available != null ? (Style)FindResource("Primary") : null; };
            OnToggle(auto, () => { Cfg.AutoUpdate = auto.IsChecked == true; app.Changed(); if (Cfg.AutoUpdate) _ = Updater.Check(true); }); showUpdate(); Add(Row(auto)); Add(updState); Add(Pad(Row(updBtn)));
            Section("About", "A free, independent app for people who still use their Mad Catz devices.");
            Add(T("M Hub is not affiliated with, endorsed by or supported by Mad Catz. Mad Catz, M.O.U.S.9 and the names of other devices are trademarks of their owners, used here only to say which devices M Hub works with.", 13.5));
        }
        async void UpdateClicked()
        {
            if (Updater.Ready) { app.RestartUpdated(); return; }
            bool install = Updater.Available != null; await Updater.Check(install); // the first click looks, the next one installs and restarts
            if (install && Updater.Ready) app.RestartUpdated();
        }
        async void Restore(FileInfo f)
        {
            if (!await Ask("Restore this version?", $"All current profiles and macros are replaced with the version from {f.LastWriteTime:g}. Your current setup is backed up first.", "Restore")) return;
            try
            {
                var c = Store.FromJson(File.ReadAllText(f.FullName)); app.BackupNow(); if (app.LastBackupProblem != null) { Say("Nothing was changed, because your current setup could not be backed up: " + app.LastBackupProblem); return; }
                c.BackupFolder = Cfg.BackupFolder; app.Cfg = c; control = null; macro = null; app.Changed(); RefreshAll(); Say("Restored.", true);
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is ArgumentException || x is InvalidOperationException || x is InvalidDataException) { Say("That backup can't be read: " + x.Message); }
        }
        void ImportOld()
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); var pub = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments); var od = Environment.GetEnvironmentVariable("OneDrive") ?? docs;
            var start = new[] { docs, pub, Path.Combine(od, "Documents") }.Select(d => Path.Combine(d, "Mad Catz", Device.Active.Name)).FirstOrDefault(Directory.Exists) ?? docs;
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = start, Description = "Choose the folder that contains your .pr0 files" }; if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            int added; List<string> notes; try { (added, notes) = OldProfiles.Import(dlg.SelectedPath, Cfg); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { Say("That folder can't be read: " + x.Message); return; }
            if (added > 0) { app.Changed(); RefreshAll(); }
            _ = Ask($"{added} profile{(added == 1 ? "" : "s")} imported", notes.Count > 0 ? "Worth knowing:\n\n" + string.Join("\n", notes) : "Pick one on the left to see its buttons.", "OK", null);
        }

        // ---------- button check ----------
        static string[] CheckOrder => Device.Active.Controls.Select(c => c.Id).ToArray(); // as listed in device.json
        int step = -1; Dictionary<string, List<string>> found; List<object> raw; HashSet<string> noise; DispatcherTimer settle; bool wasPaused; Stopwatch checkClock;
        void FillCheck()
        {
            CheckPanel.Children.Clear(); CheckPanel.ColumnDefinitions.Clear(); CheckPanel.ColumnDefinitions.Add(new ColumnDefinition()); CheckPanel.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 40, 0) }; CheckPanel.Children.Add(left); void Add(UIElement e) => left.Children.Add(e); var id = step < 0 ? null : CheckOrder[step];
            var dev = Device.Active; var art = new SvgArt(dev, (id != null ? dev.ViewOf(id) : dev.Views[0]).Art); Light(art, id); Place(art, 1, 40, 40); foreach (UIElement e in art.Canvas.Children) e.IsHitTestVisible = false;
            var view = new Viewbox { Height = 560, Stretch = Stretch.Uniform, Child = new Canvas { Width = art.Box.Width + 80, Height = art.Box.Height + 80, Children = { new Ellipse { Width = art.Box.Width + 80, Height = art.Box.Height + 80, Fill = B("Spot") }, art.Canvas } } }; Grid.SetColumn(view, 1); CheckPanel.Children.Add(view);
            if (id == null)
            {
                Add(T("Button check", 34, "Text", true)); Add(T("Press each control once when asked. M Hub learns which signal your mouse sends for it. Takes about a minute, and you need to be at this PC: a mouse connected here sends nothing through Remote Desktop.", 14, "Muted", false, 12, 22));
                if (System.Windows.Forms.SystemInformation.TerminalServerSession) Add(T("You are connected through Remote Desktop right now.", 13.5, "Accent", false, 0, 18));
                var start = Btn(found == null ? "Start" : "Run again", () => { wasPaused = app.Engine.Paused; app.Engine.Paused = true; found = new Dictionary<string, List<string>>(); raw = new List<object>(); noise = new HashSet<string>(); checkClock = Stopwatch.StartNew(); NextCheck(); }, "Primary"); start.Padding = new Thickness(28, 11, 28, 11); start.FontSize = 14; start.HorizontalAlignment = HorizontalAlignment.Left; Add(start);
                if (found != null)
                {
                    Add(T("Last result", 15, "Text", true, 34, 10)); var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 }; Add(grid);
                    foreach (var c in CheckOrder) { bool ok = found.TryGetValue(c, out var f) && f.Count > 0; var g = Glyph(ok ? "\uE73E" : "\uE711", 13, ok ? "Good" : "Accent"); g.ToolTip = ok ? "Works" : "No signal"; g.Margin = new Thickness(0, 0, 10, 0); Named(g, ok ? "Works" : "No signal"); grid.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5), Children = { g, T(Device.Active.NameOf(c), 13, ok ? "Text" : "Muted") } }); }
                }
                return;
            }
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 26) }; for (int i = 0; i < CheckOrder.Length; i++) bar.Children.Add(new Border { Width = 20, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0), Background = B(i == step ? "Accent" : i < step ? "Muted" : "Hover") }); Add(bar);
            Add(T($"{step + 1} of {CheckOrder.Length}", 13, "Muted")); Add(T(dev.Get(id).Turns ? Device.Active.NameOf(id) + ": one notch" : "Press " + Device.Active.NameOf(id).ToLower(), 34, "Text", true, 6, 10));
            Add(T(found.TryGetValue(id, out var got) && got.Count > 0 ? "Got it" : "Waiting for a signal", 15, got?.Count > 0 ? "Good" : "Muted", false, 0, 28));
            Add(Row(Btn("No reaction, skip it", NextCheck), Btn("Stop", () => { EndCheck(); FillCheck(); }, "Quiet")));
        }
        void NextCheck()
        {
            settle?.Stop(); step++; if (step < CheckOrder.Length) { found[CheckOrder[step]] = new List<string>(); FillCheck(); return; }
            foreach (var kv in found) foreach (var s in kv.Value) Cfg.Signals[Device.Active.Id + " " + s] = kv.Key;
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; try { File.WriteAllText(Path.Combine(Store.Dir, "button-check.json"), js.Serialize(new { device = Device.Active.Id, found, raw })); } catch (IOException x) { App.Log(x.Message); }
            app.Changed(); EndCheck(); FillCheck(); Say("Done. " + found.Count(f => f.Value.Count > 0) + " of " + CheckOrder.Length + " controls send a signal.");
        }
        void EndCheck() { if (step < 0) return; settle?.Stop(); step = -1; app.Engine.Paused = wasPaused; ShowPaused(); }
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
