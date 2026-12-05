using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace WinPlus
{
    /// <summary>
    /// Wibn's quick settings: what the taskbar's sound / network button opens instead of Windows' panel.
    /// The volume and brightness, then tiles (Wi-Fi, Bluetooth, mute and shortcuts). The "⋯" button
    /// lets you add tiles and take them away; the choice is kept in the registry.
    /// </summary>
    internal static class QuickPanel
    {
        private const string Key = @"Software\WinPlus\QuickPanel";
        private static QuickPanelWindow? _window;

        public sealed record Item(string Id, string Glyph, string Title, bool Slider = false);

        /// <summary>Everything that can be in it (the order of "add").</summary>
        public static readonly Item[] All =
        {
            new("volume", "", "الصوت", Slider: true),
            new("brightness", "", "السطوع", Slider: true),
            new("wifi", "", "واي فاي"),
            new("bluetooth", "", "بلوتوث"),
            new("mute", "", "كتم الصوت"),
            new("cast", "", "عرض على شاشة"),
            new("project", "", "الشاشات"),
            new("hotspot", "", "نقطة اتصال"),
            new("nightlight", "", "الإضاءة الليلية"),
            new("battery", "", "توفير البطارية"),
            new("focus", "", "عدم الإزعاج"),
            new("snip", "", "تصوير الشاشة"),
            new("vpn", "", "VPN"),
            new("access", "", "تسهيل الاستخدام"),
            new("sound", "", "إعدادات الصوت"),
            new("network", "", "إعدادات الشبكة"),
            new("windows", "", "لوحة ويندوز"),
            new("settings", "", "الإعدادات"),
        };

        private static readonly string[] Defaults = { "volume", "brightness", "wifi", "bluetooth", "mute", "cast", "nightlight", "focus" };

        /// <summary>What's in it now, in order.</summary>
        public static List<string> Chosen
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(Key);
                    if (k?.GetValue("Items") is string[] saved) return saved.Where(id => All.Any(a => a.Id == id)).Distinct().ToList();
                }
                catch { }
                return Defaults.ToList();
            }
            set
            {
                try
                {
                    using var k = Registry.CurrentUser.CreateSubKey(Key);
                    k.SetValue("Items", value.Distinct().ToArray(), RegistryValueKind.MultiString);
                }
                catch { }
            }
        }

        /// <summary>Opens it beside the button that asked (above or under the bar), or closes it.</summary>
        public static void Toggle(FrameworkElement anchor)
        {
            var w = _window ??= new QuickPanelWindow();
            if (w.IsOpen) w.HideIt();
            else if (!w.JustClosed) w.Open(anchor);
        }

        public static void Close() { _window?.HideIt(); }

        // ---- Doing things ------------------------------------------------------------------------------

        public static void Run(string id)
        {
            try
            {
                switch (id)
                {
                    case "cast": KeyPress.Send(KeyPress.LWin, 0x4B /* K */); break;
                    case "project": KeyPress.Send(KeyPress.LWin, 0x50 /* P */); break;
                    case "hotspot": Open("ms-settings:network-mobilehotspot"); break;
                    case "nightlight": Open("ms-settings:nightlight"); break;
                    case "battery": Open("ms-settings:batterysaver"); break;
                    case "focus": Open("ms-settings:quiethours"); break;
                    case "snip": Open("ms-screenclip:"); break;
                    case "vpn": Open("ms-settings:network-vpn"); break;
                    case "access": Open("ms-settings:easeofaccess"); break;
                    case "sound": Open("ms-settings:sound"); break;
                    case "network": Open("ms-settings:network-status"); break;
                    case "settings": Open("ms-settings:"); break;
                    case "windows": KeyPress.Send(KeyPress.LWin, KeyPress.A); break;
                    case "wifi": Open("ms-settings:network-wifi"); break;
                    case "bluetooth": Open("ms-settings:bluetooth"); break;
                }
            }
            catch (Exception ex) { CrashLog.Write("quick panel", ex); }
        }

        private static void Open(string uri) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });

        // ---- Radios (Wi-Fi, Bluetooth) ---------------------------------------------------------------------

        private static bool _asked;

        public static async Task<Radio?> RadioOf(RadioKind kind)
        {
            try
            {
                if (!_asked) { _asked = true; await Radio.RequestAccessAsync(); }
                var all = await Radio.GetRadiosAsync();
                return all.FirstOrDefault(r => r.Kind == kind);
            }
            catch { return null; }
        }

        // ---- Brightness (laptop screens: through WMI) ------------------------------------------------------

        /// <summary>The screen's brightness 0–100, or null when it can't be set from here (most desktop monitors).</summary>
        public static int? Brightness()
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (ManagementObject o in s.Get()) using (o) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }

        public static void SetBrightness(int value)
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (ManagementObject o in s.Get())
                    using (o) o.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)Math.Clamp(value, 0, 100) });
            }
            catch { }
        }
    }

    /// <summary>The quick settings window (made once, hidden between uses).</summary>
    internal sealed partial class QuickPanelWindow : Window
    {
        private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        private static readonly Brush PlainBack = new SolidColorBrush(Color.FromArgb(0xEC, 0x1E, 0x1F, 0x22));
        private static readonly Brush PlainEdge = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        private static readonly Brush GlassEdge = new LinearGradientBrush(
            Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 90);
        private const double PanelWidth = 360;
        private const double Pad = 14, Gap = 8, TileHeight = 48;

        private readonly SolidColorBrush _fg = new(Color.FromRgb(0xF2, 0xF3, 0xF5));
        private readonly SolidColorBrush _muted = new(Color.FromRgb(0xA0, 0xA3, 0xAA));
        private readonly SolidColorBrush _tile = new(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _hover = new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _line = new(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _track = new(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _thumb = new(Color.FromRgb(0x45, 0x45, 0x48));
        private SolidColorBrush _accent = new(Color.FromRgb(0x4C, 0xC2, 0xFF));
        private SolidColorBrush _onText = new(Colors.Black);

        private readonly Grid _host;
        private readonly Border _card;
        private readonly TranslateTransform _slide = new();
        private readonly StackPanel _body = new();
        private readonly TextBlock _battery;
        private readonly TextBlock _editGlyph;
        private readonly OutsideClickWatcher _outside = new();
        private LiquidGlass? _glass;
        private bool _open, _closing, _editing, _fromTop;
        private FrameworkElement? _anchor;
        private DateTime _closedAt = DateTime.MinValue;
        private readonly System.Windows.Threading.DispatcherTimer _dropGlass = new() { Interval = TimeSpan.FromSeconds(30) };

        // The live parts, refreshed while it's open.
        private PillSlider? _volume, _brightness;
        private TextBlock? _volumeGlyph;
        private readonly Dictionary<string, Action> _refreshers = new();
        private readonly System.Windows.Threading.DispatcherTimer _brightWait = new() { Interval = TimeSpan.FromMilliseconds(120) };

        public bool IsOpen => _open;
        public bool JustClosed => (DateTime.Now - _closedAt).TotalMilliseconds < 350;

        public QuickPanelWindow()
        {
            Title = Lang.T("الإعدادات السريعة");
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = PanelWidth + 8;
            SizeToContent = SizeToContent.Height;
            FontFamily = Widgets.Font();
            Foreground = _fg;

            // ---- The bottom row: battery, "⋯" (add / remove) and Windows' settings
            _battery = new TextBlock { FontSize = 12.5, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center };
            _editGlyph = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 15, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var edit = Round(_editGlyph, Lang.T("أضف أو شيل خيارات"));
            edit.MouseLeftButtonUp += (_, e) => { e.Handled = true; _editing = _page == null && !_editing; _page = null; Rebuild(); };
            var gear = Round(new TextBlock { Text = "", FontFamily = IconFont, FontSize = 15, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                             Lang.T("الإعدادات"));
            gear.MouseLeftButtonUp += (_, e) => { e.Handled = true; HideIt(); QuickPanel.Run("settings"); };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(edit);
            buttons.Children.Add(gear);
            var footer = new DockPanel { Margin = new Thickness(Pad + 4, 6, Pad - 4, 6) };
            DockPanel.SetDock(buttons, Dock.Right);
            footer.Children.Add(buttons);
            footer.Children.Add(_battery);
            var footerBar = new Border { Background = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00)), BorderBrush = _line, BorderThickness = new Thickness(0, 1, 0, 0), Child = footer, CornerRadius = new CornerRadius(0, 0, 16, 16) };

            var root = new DockPanel();
            DockPanel.SetDock(footerBar, Dock.Bottom);
            root.Children.Add(footerBar);
            root.Children.Add(_body);

            _card = new Border
            {
                CornerRadius = new CornerRadius(16), Background = PlainBack, BorderBrush = PlainEdge, BorderThickness = new Thickness(1),
                Margin = new Thickness(4), Child = root, FlowDirection = Lang.Flow, RenderTransform = _slide, Width = PanelWidth,
            };
            _host = new Grid { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Transparent };
            _host.Children.Add(_card);
            Content = _host;

            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !(e.OriginalSource is PasswordBox)) { e.Handled = true; if (_page != null) ShowPage(null); else if (_editing) { _editing = false; Rebuild(); } else HideIt(); } };
            Deactivated += (_, _) => { if (_open) { _closedAt = DateTime.Now; HideIt(); } };
            _outside.Clicked += OnClickSomewhere;
            _dropGlass.Tick += (_, _) => { _dropGlass.Stop(); if (!_open) StopGlass(); };
            _brightWait.Tick += (_, _) =>
            {
                _brightWait.Stop();
                if (_brightness == null) return;
                int v = (int)Math.Round(_brightness.Value);
                Task.Run(() => QuickPanel.SetBrightness(v));
            };
            Status.Updated += OnStatus;
            Closing += (_, e) => { e.Cancel = true; HideIt(); };
        }

        // ---- Open / close --------------------------------------------------------------------------------

        public void Open(FrameworkElement anchor)
        {
            _anchor = anchor;
            _open = true;
            _closing = false;
            _dropGlass.Stop();
            _editing = false;
            _page = null;
            _accent = new SolidColorBrush(AccentColor());
            _onText = new SolidColorBrush(Widgets.Lightness(_accent.Color) > 0.55 ? Colors.Black : Colors.White);
            Build();

            _card.Opacity = 0;
            Left = -32000;   // shown off screen first: its size is known before it's placed
            Show();
            UpdateLayout();
            Place(anchor);
            Activate();
            _outside.Start();

            if (_glass != null) _glass.Follow();
            else StartGlass();
            Reveal();
        }

        /// <summary>Beside the bar the button is on: under it when the bar is at the top, above it when it's at the bottom.</summary>
        private void Place(FrameworkElement anchor)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var bar = Window.GetWindow(anchor);
            var barHwnd = bar == null ? IntPtr.Zero : new WindowInteropHelper(bar).Handle;
            if (hwnd == IntPtr.Zero || barHwnd == IntPtr.Zero || !GetWindowRect(barHwnd, out var b) || !GetWindowRect(hwnd, out var me)) return;
            var a = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2));
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromPoint(new CustomTaskbar.POINT { X = (int)a.X, Y = (int)a.Y }, 2), ref mi)) return;
            var mon = mi.rcMonitor;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int gap = (int)Math.Round(6 * scale);
            int w = me.Width, h = me.Height;
            _fromTop = (b.Top + b.Bottom) / 2 < (mon.Top + mon.Bottom) / 2;
            int y = _fromTop ? b.Bottom + gap : b.Top - gap - h;
            int x = Math.Clamp((int)a.X - w / 2, mon.Left + gap, Math.Max(mon.Left + gap, mon.Right - w - gap));
            y = Math.Clamp(y, mon.Top, Math.Max(mon.Top, mon.Bottom - h));
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x1 | 0x4 | 0x10 /* NOSIZE | NOZORDER | NOACTIVATE */);
        }

        /// <summary>Built again while open (an item added or taken away): its height changed, so it's placed and its glass made again.</summary>
        private void Rebuild()
        {
            Build();
            if (!_open || _anchor == null) return;
            UpdateLayout();
            Place(_anchor);
            if (_glass != null) { StopGlass(); StartGlass(); }
        }

        private void Reveal()
        {
            var d = AnimSettings.Open;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_fromTop ? -18 : 18, 0, d) { EasingFunction = ease });
        }

        public void HideIt()
        {
            if (!_open && !IsVisible) return;
            _open = false;
            _outside.Stop();
            if (_closing) return;
            _closing = true;
            var d = AnimSettings.Close;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (!_closing) return;
                _closing = false;
                Hide();
                _dropGlass.Start();
            };
            _card.BeginAnimation(OpacityProperty, fade);
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_fromTop ? -12 : 12, d) { EasingFunction = ease });
        }

        private void OnClickSomewhere(IntPtr hwnd)
        {
            if (!_open) return;
            IntPtr top = GetAncestor(hwnd, 2 /* GA_ROOT */);
            var source = top == IntPtr.Zero ? null : HwndSource.FromHwnd(top);
            if (source != null)
            {
                if (source.RootVisual is Window w) { if (w == this || w is GlassMenu) return; }
                else return;   // its own tooltips and popups
            }
            _closedAt = DateTime.Now;
            HideIt();
        }

        // ---- What's in it --------------------------------------------------------------------------------

        private void Build()
        {
            _body.Children.Clear();
            _refreshers.Clear();
            _volume = _brightness = null;
            _volumeGlyph = null;
            _editGlyph.Text = _editing ? "" : "";   // ✓ while editing, ⋯ otherwise
            if (_page != null) { BuildPage(); return; }   // a little menu (Wi-Fi, Bluetooth, sound)
            var chosen = QuickPanel.Chosen;
            var items = chosen.Select(id => QuickPanel.All.First(a => a.Id == id)).ToList();
            double column = Math.Floor((PanelWidth - 2 - 2 * Pad) / 3);   // (inside the card's 1 px edge)

            if (_editing)
                _body.Children.Add(new TextBlock
                {
                    Text = Lang.T("اضغط − عشان تشيل خيار، و + عشان تضيفه"), Foreground = _muted, FontSize = 12,
                    Margin = new Thickness(Pad + 4, Pad, Pad + 4, 0), TextWrapping = TextWrapping.Wrap,
                });

            // The tiles three to a row, then the sliders (as in Windows).
            var tiles = new WrapPanel { Margin = new Thickness(Pad, Pad, Pad, 0), ItemWidth = column };
            foreach (var it in items.Where(i => !i.Slider))
            {
                var (cell, face) = Tile(it);
                tiles.Children.Add(_editing ? Removable(cell, face, it.Id) : cell);
            }
            if (tiles.Children.Count > 0) _body.Children.Add(tiles);

            var sliders = new StackPanel { Margin = new Thickness(Pad, tiles.Children.Count > 0 ? 2 : Pad, Pad, 0) };
            foreach (var it in items.Where(i => i.Slider))
            {
                var row = SliderRow(it);
                sliders.Children.Add(_editing ? Removable(row, row, it.Id) : row);
            }
            if (sliders.Children.Count > 0) _body.Children.Add(sliders);

            if (!_editing && items.Count == 0)
                _body.Children.Add(new TextBlock
                {
                    Text = Lang.T("فاضية. اضغط ⋯ تحت وأضف اللي تبيه"), Foreground = _muted, FontSize = 12.5,
                    Margin = new Thickness(Pad + 4, 24, Pad + 4, 24), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                });

            if (_editing)
            {
                var rest = QuickPanel.All.Where(a => !chosen.Contains(a.Id)).ToList();
                if (rest.Count > 0)
                {
                    _body.Children.Add(new Border { Height = 1, Background = _line, Margin = new Thickness(Pad, 10, Pad, 0) });
                    _body.Children.Add(new TextBlock { Text = Lang.T("أضف"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _fg, Margin = new Thickness(Pad + 4, 12, Pad, 0) });
                    var add = new WrapPanel { Margin = new Thickness(Pad, 10, Pad, 0), ItemWidth = column };
                    foreach (var it in rest) add.Children.Add(Addable(it));
                    _body.Children.Add(add);
                }
            }
            _body.Children.Add(new Border { Height = Pad - 4 });
            OnStatus();
        }

        private static TextBlock Icon(string glyph, double size, Brush fg) => new()
        {
            Text = glyph, FontFamily = IconFont, FontSize = size, Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight,
        };

        private TextBlock Label(string text, Brush fg) => new()
        {
            Text = text, FontSize = 12, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 7, 2, 0),
        };

        /// <summary>A tile: the button (with its icon) and its name under it. Wi-Fi and Bluetooth have a second
        /// part on the side ("›") that opens their settings, like Windows' own.</summary>
        private (FrameworkElement Cell, Border Face) Tile(QuickPanel.Item it)
        {
            bool split = it.Id is "wifi" or "bluetooth" && !_editing;
            var glyph = Icon(it.Glyph, 16, _fg);
            var face = new Border
            {
                Height = TileHeight, CornerRadius = new CornerRadius(8), Background = _tile, BorderBrush = _line, BorderThickness = new Thickness(1),
                Margin = new Thickness(Gap / 2, 0, Gap / 2, 0), Cursor = Cursors.Hand, SnapsToDevicePixels = true,
            };
            TextBlock? chevron = null;
            Border? more = null, divider = null;
            var main = new Border { Background = Brushes.Transparent, Child = glyph, CornerRadius = new CornerRadius(7) };
            if (split)
            {
                chevron = Icon(Lang.Flow == FlowDirection.RightToLeft ? "" : "", 11, _fg);
                more = new Border { Width = 30, Background = Brushes.Transparent, Child = chevron, CornerRadius = new CornerRadius(0, 7, 7, 0), ToolTip = Lang.T(it.Id == "wifi" ? "الشبكات" : "الأجهزة") };
                divider = new Border { Width = 1, Background = _line, Margin = new Thickness(0, 10, 0, 10) };
                var g = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(more, Dock.Right);
                DockPanel.SetDock(divider, Dock.Right);
                g.Children.Add(more);
                g.Children.Add(divider);
                g.Children.Add(main);
                face.Child = g;
            }
            else face.Child = main;

            var label = Label(Lang.T(it.Title), _fg);
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, Gap + 2) };
            cell.Children.Add(face);
            cell.Children.Add(label);
            cell.ToolTip = Lang.T(it.Title);

            bool? on = null;   // a switch (Wi-Fi, Bluetooth, mute) once it's known
            void Paint()
            {
                bool lit = on == true;
                face.Background = lit ? _accent : _tile;
                face.BorderBrush = lit ? _accent : _line;
                var fg = lit ? _onText : _fg;
                glyph.Foreground = fg;
                if (chevron != null) chevron.Foreground = fg;
                if (divider != null) divider.Background = lit ? new SolidColorBrush(Color.FromArgb(0x40, _onText.Color.R, _onText.Color.G, _onText.Color.B)) : _line;
                var hover = lit ? new SolidColorBrush(Color.FromArgb(0x26, _onText.Color.R, _onText.Color.G, _onText.Color.B)) : _hover;
                main.Background = main.IsMouseOver && !_editing ? hover : Brushes.Transparent;
                if (more != null) more.Background = more.IsMouseOver ? hover : Brushes.Transparent;
            }
            main.MouseEnter += (_, _) => Paint();
            main.MouseLeave += (_, _) => Paint();
            if (more != null) { more.MouseEnter += (_, _) => Paint(); more.MouseLeave += (_, _) => Paint(); }
            Paint();
            if (_editing) return (cell, face);

            switch (it.Id)
            {
                case "wifi":
                case "bluetooth":
                {
                    var kind = it.Id == "wifi" ? RadioKind.WiFi : RadioKind.Bluetooth;
                    Radio? radio = null;
                    // On the window's thread whatever thread the radio answers on.
                    void Show(bool? state) => Dispatcher.BeginInvoke(() => { on = state; Paint(); });
                    _ = Task.Run(async () =>
                    {
                        radio = await QuickPanel.RadioOf(kind);
                        if (radio == null) return;
                        Show(radio.State == RadioState.On);
                        radio.StateChanged += (r, _) => Show(r.State == RadioState.On);
                    });
                    main.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        if (radio == null) { HideIt(); QuickPanel.Run(it.Id); return; }   // no radio here: its settings
                        bool want = radio.State != RadioState.On;
                        on = want; Paint();
                        var r = radio;
                        _ = Task.Run(async () =>
                        {
                            try { await r.SetStateAsync(want ? RadioState.On : RadioState.Off); }
                            catch (Exception ex) { CrashLog.Write("quick panel radio", ex); }
                            Show(r.State == RadioState.On);
                        });
                    };
                    more!.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPage(it.Id); };   // its little menu, here
                    break;
                }
                case "mute":
                    _refreshers["mute"] = () => { on = Status.Muted; Paint(); };
                    main.MouseLeftButtonUp += (_, e) => { e.Handled = true; Status.ToggleMute(); OnStatus(); };
                    break;
                case "sound":
                case "network":
                    // Their little menu here instead of Settings: the speakers, the Wi-Fi networks.
                    main.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPage(it.Id == "sound" ? "sound" : "wifi"); };
                    break;
                case "hotspot":
                {
                    // A switch, like Wi-Fi's (Settings only when there's no hotspot to turn on here).
                    _ = Task.Run(QuickConnect.Hotspot).ContinueWith(t => Dispatcher.BeginInvoke(() => { on = t.Result; Paint(); }));
                    main.MouseLeftButtonUp += async (_, e) =>
                    {
                        e.Handled = true;
                        bool? now = await Task.Run(QuickConnect.Hotspot);
                        if (now == null) { HideIt(); QuickPanel.Run(it.Id); return; }
                        on = !now; Paint();
                        bool ok = await QuickConnect.SetHotspot(!now.Value);
                        on = await Task.Run(QuickConnect.Hotspot); Paint();
                        if (!ok && on == now) { HideIt(); QuickPanel.Run(it.Id); }
                    };
                    break;
                }
                default:
                    main.MouseLeftButtonUp += (_, e) => { e.Handled = true; HideIt(); QuickPanel.Run(it.Id); };
                    break;
            }
            return (cell, face);
        }

        /// <summary>The volume or brightness: its icon (a button for the volume: mute), the bar, the number.</summary>
        private FrameworkElement SliderRow(QuickPanel.Item it)
        {
            var glyph = Icon(it.Glyph, 16, _fg);
            var iconButton = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = glyph };
            var slider = new PillSlider(_track, _accent, _thumb) { Margin = new Thickness(6, 0, 4, 0), IsEnabled = !_editing };
            var value = new TextBlock { FontSize = 12.5, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Width = 28, TextAlignment = TextAlignment.Center };
            var row = new DockPanel { Height = 46, Margin = new Thickness(Gap / 2, 0, Gap / 2, 0), Background = Brushes.Transparent };
            DockPanel.SetDock(iconButton, Dock.Left);
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(iconButton);
            if (it.Id == "volume" && !_editing)
            {
                // "›": which speakers the sound comes out of.
                var pick = new Border
                {
                    Width = 28, Height = 32, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                    Child = Icon(Lang.Flow == FlowDirection.RightToLeft ? "" : "", 11, _fg), ToolTip = Lang.T("الصوت يطلع من"),
                };
                pick.MouseEnter += (_, _) => pick.Background = _hover;
                pick.MouseLeave += (_, _) => pick.Background = Brushes.Transparent;
                pick.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPage("sound"); };
                DockPanel.SetDock(pick, Dock.Right);
                row.Children.Add(pick);
            }
            row.Children.Add(value);
            row.Children.Add(slider);
            row.ToolTip = Lang.T(it.Title);
            slider.ValueChanged += () => value.Text = ((int)Math.Round(slider.Value)).ToString();
            value.Text = "0";
            if (_editing) value.Visibility = Visibility.Hidden;

            if (it.Id == "volume")
            {
                _volume = slider;
                _volumeGlyph = glyph;
                slider.Value = Status.Volume * 100;
                slider.Moved += () => Status.SetVolume((float)(slider.Value / 100));
                if (!_editing)
                {
                    iconButton.Cursor = Cursors.Hand;
                    iconButton.ToolTip = Lang.T("كتم الصوت");
                    iconButton.MouseEnter += (_, _) => iconButton.Background = _hover;
                    iconButton.MouseLeave += (_, _) => iconButton.Background = Brushes.Transparent;
                    iconButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Status.ToggleMute(); OnStatus(); };
                }
                return row;
            }
            // Brightness: only where the screen lets it be set from here (laptops).
            _brightness = slider;
            slider.IsEnabled = false;
            value.Text = "";
            Task.Run(QuickPanel.Brightness).ContinueWith(t => Dispatcher.BeginInvoke(() =>
            {
                if (_brightness != slider) return;
                if (t.Result is int b) { slider.Value = b; slider.IsEnabled = !_editing; }
                else { row.ToolTip = Lang.T("الشاشة هذي ما تسمح بتغيير السطوع من هنا"); row.Opacity = 0.4; }
            }));
            slider.Moved += () => { _brightWait.Stop(); _brightWait.Start(); };
            return row;
        }

        /// <summary>While editing: the item with a red "−" on the corner of its button that takes it away.</summary>
        private FrameworkElement Removable(FrameworkElement cell, FrameworkElement face, string id)
        {
            var badge = Badge("", Color.FromRgb(0xE5, 0x48, 0x48), Lang.T("شيل"));
            badge.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                QuickPanel.Chosen = QuickPanel.Chosen.Where(x => x != id).ToList();
                Rebuild();
            };
            // The badge sits on the button's top corner (a slider row: on the row's).
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            bool row = ReferenceEquals(cell, face);   // a slider: the badge where its number is
            if (row) badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = row ? new Thickness(0, 0, Gap / 2 + 5, 0) : new Thickness(0, -6, Gap / 2 - 6, 0);
            var g = new Grid();
            g.Children.Add(cell);
            g.Children.Add(badge);
            return g;
        }

        /// <summary>While editing: an item not in it yet, a faint button with a green "+" that adds it.</summary>
        private FrameworkElement Addable(QuickPanel.Item it)
        {
            var glyph = Icon(it.Glyph, 16, _muted);
            var face = new Border
            {
                Height = TileHeight, CornerRadius = new CornerRadius(8), BorderBrush = _line, BorderThickness = new Thickness(1),
                Background = Brushes.Transparent, Margin = new Thickness(Gap / 2, 0, Gap / 2, 0), Child = glyph, SnapsToDevicePixels = true,
            };
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, Gap + 2), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = Lang.T("أضف") + ": " + Lang.T(it.Title) };
            cell.Children.Add(face);
            cell.Children.Add(Label(Lang.T(it.Title), _muted));
            var badge = Badge("", Color.FromRgb(0x2F, 0xA8, 0x5E), Lang.T("أضف"));
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.Margin = new Thickness(0, -6, Gap / 2 - 6, 0);
            var g = new Grid();
            g.Children.Add(cell);
            g.Children.Add(badge);
            void Add(object? s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                var list = QuickPanel.Chosen;
                list.Add(it.Id);
                QuickPanel.Chosen = list;
                Rebuild();
            }
            cell.MouseLeftButtonUp += Add;
            badge.MouseLeftButtonUp += Add;
            cell.MouseEnter += (_, _) => face.Background = _tile;
            cell.MouseLeave += (_, _) => face.Background = Brushes.Transparent;
            return g;
        }

        private static Border Badge(string glyph, Color color, string tip) => new()
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, ToolTip = tip,
            Child = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        private Border Round(UIElement child, string tip)
        {
            var b = new Border { Width = 34, Height = 32, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = child, ToolTip = tip, Cursor = Cursors.Hand, Margin = new Thickness(2, 0, 0, 0) };
            b.MouseEnter += (_, _) => b.Background = _hover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            return b;
        }

        /// <summary>The volume, mute and battery as they are now (every second while open, and after a change).</summary>
        private void OnStatus()
        {
            if (!IsVisible && !_open) return;
            if (_volume != null && !_volume.Dragging) _volume.Value = Status.Volume * 100;
            if (_volumeGlyph != null)
                _volumeGlyph.Text = Status.Muted ? "" : Status.Volume < 0.01 ? "" : Status.Volume < 0.34 ? "" : Status.Volume < 0.67 ? "" : "";
            foreach (var r in _refreshers.Values) r();
            _battery.Text = Status.Battery is int b
                ? (Status.Charging ? "⚡ " : "") + b + "%"
                : "";
        }

        /// <summary>Windows' accent color (the on tiles), as Start and the taskbar use it.</summary>
        private static Color AccentColor()
        {
            try
            {
                using var e = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
                if (e?.GetValue("AccentColorMenu") is int abgr)
                {
                    var c = Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
                    // Lighter, as Windows draws it on a dark panel.
                    return Color.FromRgb((byte)(c.R + (255 - c.R) * 0.45), (byte)(c.G + (255 - c.G) * 0.45), (byte)(c.B + (255 - c.B) * 0.45));
                }
            }
            catch { }
            return Color.FromRgb(0x4C, 0xC2, 0xFF);
        }

        // ---- Liquid glass (the widgets' settings and color, like the Start menu) -------------------------

        private void StartGlass()
        {
            StopGlass();
            if (!GlassSettings.Widgets.On) { ShowPlain(); return; }
            try
            {
                Point at = _card.TranslatePoint(new Point(0, 0), _host);
                var glass = new LiquidGlass(this, _host, _card, new Thickness(at.X, at.Y, 0, 0), 16, GlassSettings.Widgets,
                                            tint: Widgets.BackColor(), live: true, shine: 0.3, spot: 45);
                if (!glass.Available) { ShowPlain(); return; }
                _glass = glass;
                _card.Background = Brushes.Transparent;
                _card.BorderBrush = GlassEdge;
                glass.LightBehindChanged += SetLightBehind;
                glass.Start();
            }
            catch (Exception ex) { ShowPlain(); CrashLog.Write("quick panel glass", ex); }
        }

        private void StopGlass()
        {
            _glass?.Dispose();
            _glass = null;
        }

        private void ShowPlain()
        {
            var back = Widgets.BackColor();
            _card.Background = back is { } b ? new SolidColorBrush(Color.FromArgb(0xF0, b.Color.R, b.Color.G, b.Color.B)) : PlainBack;
            _card.BorderBrush = PlainEdge;
            SetLightBehind(back is { } l && Widgets.Lightness(l.Color) > 0.6);
        }

        private void SetLightBehind(bool light)
        {
            var d = new Duration(TimeSpan.FromMilliseconds(200));
            void To(SolidColorBrush b, Color c) => b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, d));
            To(_fg, light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF2, 0xF3, 0xF5));
            To(_muted, light ? Color.FromArgb(0xB0, 0x3C, 0x3C, 0x43) : Color.FromRgb(0xA0, 0xA3, 0xAA));
            To(_tile, light ? Color.FromArgb(0x16, 0x00, 0x00, 0x00) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            To(_hover, light ? Color.FromArgb(0x26, 0x00, 0x00, 0x00) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            To(_line, light ? Color.FromArgb(0x1E, 0x00, 0x00, 0x00) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            To(_track, light ? Color.FromArgb(0x40, 0x00, 0x00, 0x00) : Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF));
            To(_thumb, light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x45, 0x45, 0x48));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public CustomTaskbar.RECT rcMonitor, rcWork; public uint dwFlags; }

        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out CustomTaskbar.RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(CustomTaskbar.POINT p, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    }
}
