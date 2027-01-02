using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows.Controls.Primitives;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    // ==== The widgets' (and the island's) color ==========================================================

    /// <summary>
    /// One color for the desktop widgets and the floating island. The brush is shared (not frozen): setting a new
    /// color changes everything drawn with it at once.
    /// </summary>
    internal static class WidgetTheme
    {
        private const string Key = @"Software\WinPlus\DeskWidgets";
        public static readonly SolidColorBrush Background = new(Read());
        /// <summary>The same color, thinner: over the glass (the glass shows through it).</summary>
        public static readonly SolidColorBrush Thin = new(ThinOf(Read()));
        private static Color ThinOf(Color c) => Color.FromArgb((byte)Math.Min(c.A, (byte)0x18), c.R, c.G, c.B);   // just a touch: the glass stays matte black
        /// <summary>The background to draw with: the thin one over glass.</summary>
        public static Brush Fill => Glass.On ? Glass.Black : Background;

        // Whether the user picked a color (the matte black look keeps its own black until then).
        private static bool _chosen;

        public static Color Color
        {
            get => Background.Color;
            set
            {
                Background.Color = value;
                Thin.Color = ThinOf(value);
                _chosen = true;
                Glass.ColorChanged();   // the matte black look is drawn in this color too
                try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("Color", value.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String); }
                catch (Exception ex) { CrashLog.Write("widget color", ex); }
            }
        }

        /// <summary>A color from the wheel: its see-through amount stays as it was.</summary>
        public static void Pick(Color rgb) => Color = Color.FromArgb(Background.Color.A, rgb.R, rgb.G, rgb.B);

        /// <summary>The color the matte black look is drawn in (its own black until the user picks one).</summary>
        public static Color Shade => _chosen ? Background.Color : Color.FromRgb(0x0B, 0x0B, 0x0D);

        /// <summary>Light enough that dark words are needed on it.</summary>
        public static bool IsLight => UiLook.Lightness(Glass.On ? Shade : Background.Color) > 0.6 && (!Glass.On || Glass.Clear < 50);

        private static Color Read()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                if (k?.GetValue("Color") is string s && ColorConverter.ConvertFromString(s) is Color c) { _chosen = true; return c; }
            }
            catch { }
            return Color.FromArgb(0xD9, 0x1F, 0x1F, 0x21);
        }
    }

    // ==== The floating island ============================================================================

    /// <summary>The floating island at the top of the main screen (on with its switch on the widgets page).</summary>
    internal static class Island
    {
        private const string Key = @"Software\WinPlus\Island";
        private static IslandWindow? _window;

        public static bool Enabled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Enabled") is not int v || v != 0; }   // on unless switched off
            set { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Enabled", value ? 1 : 0, RegistryValueKind.DWord); Apply(); }
        }

        public static void Apply()
        {
            bool feature = Features.IsOn("deskwidgets"), on = Enabled;
            TaskbarDiag.Log($"island: widgets feature {(feature ? "on" : "off")}, switch {(on ? "on" : "off")}");
            if (feature && on) Start(); else Stop();
        }

        private static void Start()
        {
            if (_window != null) return;
            try
            {
                _window = new IslandWindow();
                _window.Closed += (_, _) => _window = null;
                _window.Show();
                var w = _window;
                w.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    TaskbarDiag.Log($"island shown: {w.Left:0},{w.Top:0} {w.ActualWidth:0}x{w.ActualHeight:0} DIP, visible {w.IsVisible}, body {w.BodySize}")));
            }
            catch (Exception ex) { CrashLog.Write("island", ex); _window = null; }
        }

        public static void Stop()
        {
            var w = _window;
            _window = null;
            try { w?.Close(); } catch (Exception ex) { CrashLog.Write("island close", ex); }
        }
    }

    /// <summary>
    /// The island's outline: a body hanging from the screen's top edge, its bottom corners round, and where it
    /// meets the edge it widens in two soft curves (as in the drawing). Drawn for its body's width and height,
    /// which animate; centered at the top of the element.
    /// </summary>
    internal sealed class IslandShape : FrameworkElement
    {
        public static readonly DependencyProperty BodyWidthProperty = DependencyProperty.Register(nameof(BodyWidth), typeof(double), typeof(IslandShape),
            new FrameworkPropertyMetadata(200.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((IslandShape)d).ShapeChanged?.Invoke()));
        public static readonly DependencyProperty BodyHeightProperty = DependencyProperty.Register(nameof(BodyHeight), typeof(double), typeof(IslandShape),
            new FrameworkPropertyMetadata(34.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((IslandShape)d).ShapeChanged?.Invoke()));

        public double BodyWidth { get => (double)GetValue(BodyWidthProperty); set => SetValue(BodyWidthProperty, value); }
        public double BodyHeight { get => (double)GetValue(BodyHeightProperty); set => SetValue(BodyHeightProperty, value); }

        /// <summary>The curve where it meets the edge, and its bottom corners: they grow with it.</summary>
        public double Fillet => Math.Clamp(BodyHeight * 0.3, 8, 13);
        public double Corner => Math.Clamp(BodyHeight * 0.42, 14, 24);

        public event Action? ShapeChanged;
        private readonly Brush _fill = WidgetTheme.Fill;

        private static readonly Pen Edge = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1));
        private static Pen Frozen(Pen p) { p.Freeze(); return p; }

        /// <summary>The body alone (inside the curves at the top), in this element's coordinates.</summary>
        public Rect Body => new((ActualWidth - BodyWidth) / 2, 0, BodyWidth, BodyHeight);

        public Geometry Outline()
        {
            double w = BodyWidth, h = BodyHeight, f = Fillet, r = Math.Min(Corner, Math.Min(w / 2, h / 2));
            double x0 = (ActualWidth - w) / 2, x1 = x0 + w;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x0 - f, 0), true, true);
                c.LineTo(new Point(x1 + f, 0), false, false);
                c.ArcTo(new Point(x1, f), new Size(f, f), 0, false, SweepDirection.Counterclockwise, true, true);   // the curve into the edge (a quarter circle: the blur behind matches it)
                c.LineTo(new Point(x1, h - r), true, true);
                c.QuadraticBezierTo(new Point(x1, h), new Point(x1 - r, h), true, true);      // round bottom corner
                c.LineTo(new Point(x0 + r, h), true, true);
                c.QuadraticBezierTo(new Point(x0, h), new Point(x0, h - r), true, true);
                c.LineTo(new Point(x0, f), true, true);
                c.ArcTo(new Point(x0 - f, 0), new Size(f, f), 0, false, SweepDirection.Counterclockwise, true, true);
            }
            g.Freeze();
            return g;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= 0) return;
            dc.DrawGeometry(_fill, Edge, Outline());
        }
    }

    /// <summary>
    /// The floating island: small, it shows what's going on (the song playing, or the time and the next prayer);
    /// with the mouse over it, it grows smoothly and shows its boxes: what's playing with full control, the apps'
    /// sound, prayer and calendar, the PC's use and batteries. Right-click for its color.
    /// </summary>
    internal sealed class IslandWindow : Window
    {
        private const double ExpandedW = 370, MaxH = 520, SmallH = 34, Room = 30;
        private const double SmallMaxW = 700;   // small, with a voice room, a song and the prayer side by side   // Room: around it, for the curves at the top
        private readonly IslandShape _shape = new();
        private readonly Grid _content = new();
        private readonly ContentControl _small = new(), _big = new();
        private readonly DispatcherTimer _second = new();
        private readonly MediaNow _media;
        private bool _open;
        private IntPtr _hwnd;

        // The big view's live parts (made when it opens, dropped when it closes).
        private IslandTiles? _tiles;

        public IslandWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = false;   // behind the windows, on the desktop (up over them while a Start menu is open)
            Title = "Wibn island";
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FlowDirection = FlowDirection.LeftToRight;
            Width = Math.Max(ExpandedW, SmallMaxW) + 2 * Room;   // the widest it gets: small with everything in it, or open
            Height = Math.Ceiling(SmallH * 1.12 + 10);   // as tall as the small island (see FitHeight); taller as it grows
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = 0;

            var root = new Grid();
            root.Children.Add(_shape);
            _content.HorizontalAlignment = HorizontalAlignment.Center;
            _content.VerticalAlignment = VerticalAlignment.Top;
            _content.ClipToBounds = true;
            _content.Children.Add(_small);
            _content.Children.Add(_big);
            _noticeHost.Visibility = Visibility.Collapsed;
            _noticeHost.Opacity = 0;
            _content.Children.Add(_noticeHost);
            _big.Opacity = 0;
            _big.Visibility = Visibility.Collapsed;
            root.Children.Add(_content);
            Content = root;

            // The content follows the outline as it grows (its own box, clipped to the round corners).
            _shape.ShapeChanged += FitContent;
            // Its edge lights up around the mouse (its own outline: the curves into the screen's edge too).
            var light = EdgeLight.Attach(_shape, 0, events: this, outline: _shape.Outline);
            if (light != null) _shape.ShapeChanged += light.InvalidateVisual;
            var backdrop = _backdrop = Backdrop.For(this, () =>
            {
                // Its body, with the top corners past the screen's edge (so only the bottom ones are round), and its two
                // ears: the curves into the screen's edge at its top corners. Without them the ears had the color with
                // nothing blurred behind, a different shade from the body.
                var body = _shape.Body;
                double r = Math.Min(_shape.Corner, Math.Min(body.Width, body.Height) / 2), f = _shape.Fillet;
                var main = Backdrop.Box(_shape, new Rect(body.X, body.Y - r, body.Width, body.Height + r), r);
                // Each ear reaches one pixel into the body: side by side on a fraction of a pixel, the two soft edges
                // each covered half of it and a thin line showed between the curve and the body.
                var left = Backdrop.Box(_shape, new Rect(body.Left - f, body.Top, f + 1, f), 0);
                var right = Backdrop.Box(_shape, new Rect(body.Right - 1, body.Top, f + 1, f), 0);
                Backdrop.Shape? Ear(Backdrop.Shape? box, Point center)
                {
                    if (box is not { } b || Window.GetWindow(_shape) is not Window w) return null;
                    try { return b with { Hollow = _shape.TransformToAncestor(w).Transform(center) }; } catch { return null; }
                }
                return new[] { main, Ear(left, new Point(body.Left - f, body.Top + f)), Ear(right, new Point(body.Right + f, body.Top + f)) };
            });   // Windows' blur behind it (if it's on)
            if (backdrop != null) _shape.ShapeChanged += backdrop.Update;   // its shape animates without a layout
            backdrop?.FadeWith(this);     // it fades in and out over the windows (see OnStart): the blur with it
            _shape.SizeChanged += (_, _) => FitContent();

            _media = new MediaNow(Dispatcher);
            _media.Changed += () => { BuildSmall(); _tiles?.MediaChanged(); };

            // A message to you showing: the mouse over it keeps it (no opening into the big view); leaving, 5 s more.
            // A click: open. Open, it stays until a click outside it.
            MouseEnter += (_, _) => { if (_notice != null) _noticeTimer.Stop(); };
            MouseLeave += (_, _) => { if (_notice != null && !_replying && !_watching) { _noticeTimer.Stop(); _noticeTimer.Start(); } };
            MouseLeftButtonUp += (_, e) => { if (!_open && _notice == null && _alarm == null && _call == null) { e.Handled = true; Open(); } };
            // The mouse on the small island: it grows longer and shows everything going on; off it, back as it was.
            MouseEnter += (_, _) =>
            {
                if (_showAll || _open || _notice != null || _alarm != null || _call != null) return;
                _showAll = true;
                _ = IslandWeather.RefreshAsync(SmallCity);   // (asks only if it's older than 30 minutes)
                ShowAllChanged();
            };
            MouseLeave += (_, _) => { if (_showAll) { _showAll = false; ShowAllChanged(); } };
            // Up for the mouse at the edge: back under the window once the mouse goes off it (not while it's open).
            MouseLeave += (_, _) => { if (_peek && !_open) { _peek = false; OnStart(TaskbarHost.StartScreen); } };
            Closed += (_, _) => HideEdge();
            IslandWeather.Changed += OnWeatherForSmall;
            Closed += (_, _) => IslandWeather.Changed -= OnWeatherForSmall;
            // Pressed while it's over the windows with a Start menu: Windows closes the Start menu as the button goes
            // down, and the island went back under the windows right then, so the button's release went to the window
            // under it and the island never opened. While it's pressed it stays where it is; released, it opens (and
            // stays over the windows until a click outside it), or goes back under them.
            PreviewMouseLeftButtonDown += (_, _) => _pressed = true;
            PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(new Action(Unpress));   // after the click has opened it
            MouseLeave += (_, _) => { if (_pressed) Unpress(); };
            IslandAlarms.Rang += OnRang;
            IslandAlarms.Changed += OnAlarmsListChanged;
            TaskbarLanguage.ShownChanged += OnLanguageShown;
            IslandAlarms.Start();
            _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); if (!IsMouseOver && !_replying && !_watching) HideNotice(); };
            DiscordBridge.Noticed += OnNotice;
            DiscordBridge.NoticeChanged += OnNoticeChanged;
            DiscordBridge.ReadChanged += OnRead;
            DiscordBridge.Start();
            DiscordBridge.Changed += OnDiscord;
            MouseRightButtonUp += (_, e) => { e.Handled = true; Menu(); };

            // The small view's countdown (with seconds) and clock: its text changes each second, on the second.
            _second.Tick += (_, _) => { TickSmall(); _tiles?.Second(); ArmSecond(); };
            ArmSecond();

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ExStyle(_hwnd) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
                // Owned by the desktop, as the widgets: it stays with the desktop (Win+D too), under the windows.
                IntPtr desktop = FindWindow("Progman", null);
                if (desktop != IntPtr.Zero) SetWindowLongPtr(_hwnd, -8 /* GWLP_HWNDPARENT */, desktop);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => OnStart(TaskbarHost.StartScreen)));
                // What's copied: Windows tells each change (WM_CLIPBOARDUPDATE), kept for the clipboard list.
                HwndSource.FromHwnd(_hwnd)?.AddHook(ClipboardHook);
                AddClipboardFormatListener(_hwnd);
            };
            TaskbarHost.StartChanged += OnStart;

            // Files dropped on the island go on its shelf.
            AllowDrop = true;
            DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Drop += (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && !_draggingOut) { IslandShelf.Add(files); e.Effects = DragDropEffects.Copy; }
                e.Handled = true;
            };
            IslandShelf.Changed += OnShelf;
            VideoDownloader.ActivityChanged += OnDownload;
            DiscordBridge.CallChanged += OnCall;
            Closed += (_, _) => { if (_hwnd != IntPtr.Zero) RemoveClipboardFormatListener(_hwnd); IslandShelf.Changed -= OnShelf; VideoDownloader.ActivityChanged -= OnDownload; DiscordBridge.CallChanged -= OnCall; IslandAlarms.Rang -= OnRang; IslandAlarms.Changed -= OnAlarmsListChanged; TaskbarLanguage.ShownChanged -= OnLanguageShown; StopRinging(); DiscordBridge.Noticed -= OnNotice; DiscordBridge.NoticeChanged -= OnNoticeChanged; DiscordBridge.ReadChanged -= OnRead; _noticeTimer.Stop(); TaskbarHost.StartChanged -= OnStart; _second.Stop(); StopOutsideClicks(); _media.Dispose(); _tiles?.Dispose(); DiscordBridge.Changed -= OnDiscord; DiscordBridge.Stop(); };

            BuildSmall();
        }

        /// <summary>
        /// A Start menu opened on its screen: up over everything with it (as the taskbar). Closed, or on another
        /// screen: back under the windows.
        /// </summary>
        private void OnStart(IntPtr screen)
        {
            if (_hwnd == IntPtr.Zero) return;
            // Pressed right now (the button itself, not WPF's word for it): the click that closes a Start menu is read
            // by Wibn before the island hears of its own press, so a flag set on the press came too late, sometimes.
            if (!_pressed && PressedOnIt()) _pressed = true;
            bool up = (screen != IntPtr.Zero && screen == MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST)) || _notice != null || _alarm != null || _call != null || _open || _pressed || _peek;   // (open: in use, over everything)   // a message to you shows over the windows too
            bool changed = up != _up;
            if (changed)
            {
                _up = up;
                TaskbarDiag.Log($"island {(up ? "up over the windows" : "back under the windows")} (Start on screen {screen.ToInt64():X}, the island on {MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST).ToInt64():X})");
            }
            // Coming up over the windows: it fades in, smoothly. Going back under them: it fades
            // out first, goes under, and fades back in there (where the desktop shows). Windows' animations off: at once.
            // The window itself fades (its see-through amount as Windows puts it on the screen): the island isn't drawn
            // again on every frame. It doesn't move: moved, its blur (a window of its own behind it) followed a frame
            // late, and the two shook against each other.
            // Only what you'd see change is animated: it fades in only if a window was covering it (it was hidden),
            // and fades out only if a window will cover it. Where nothing covers it, coming up or going back changes
            // nothing on the screen; fading it there made it blink out and back, which looked like a stutter.
            // A new turn only when it really goes up or back: asked again while coming up (a Start menu, a message…),
            // a new turn cancelled the coming up half way: it stayed see-through, or came up at once.
            int turn = changed ? ++_zTurn : _zTurn;
            bool smooth = changed && SystemParameters.ClientAreaAnimation && Covered();
            if (up)
            {
                if (smooth)
                {
                    // See-through first, and over the windows only once that's on the screen: raised first, it showed
                    // whole for a frame before the fade began from nothing, a blink as it came up.
                    double from = Opacity < 1 ? Opacity : 0;   // from where a fade out got to (it's hidden under a window)
                    BeginAnimation(OpacityProperty, null);
                    Opacity = from;
                    _comingUp = true;
                    AfterFrames(3, () =>
                    {
                        if (turn != _zTurn) return;   // back under meanwhile
                        _comingUp = false;
                        Raise(HWND_TOPMOST);
                        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                        var fade = new DoubleAnimation(Opacity, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                        fade.Completed += (_, _) => { if (turn == _zTurn) Whole(); };
                        BeginAnimation(OpacityProperty, fade);
                    });
                }
                else if (!_comingUp)   // (coming up already: it goes up when it's see-through)
                {
                    Raise(HWND_TOPMOST);
                    if (changed) Whole();   // all there at once
                }
            }
            else if (smooth)
            {
                _comingUp = false;
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                fade.Completed += (_, _) =>
                {
                    if (turn != _zTurn) return;   // up again meanwhile
                    Lower();
                    Whole();   // there again, under the window that covers it
                };
                BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                _comingUp = false;
                Lower();
                if (changed) Whole();
            }
        }

        /// <summary>Fully there, no fade going.</summary>
        private void Whole()
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
        }

        /// <summary>Does something once WPF has drawn this many more frames (what was just changed is on the screen).</summary>
        private static void AfterFrames(int frames, Action then)
        {
            int left = frames;
            EventHandler? tick = null;
            tick = (_, _) =>
            {
                if (--left > 0) return;
                CompositionTarget.Rendering -= tick;
                then();
            };
            CompositionTarget.Rendering += tick;
        }

        /// <summary>
        /// Whether one of your apps' windows is over the island's place (so it's hidden while it's under the windows).
        /// </summary>
        private bool Covered()
        {
            if (_hwnd == IntPtr.Zero || PresentationSource.FromVisual(_shape) == null) return false;
            var body = _shape.Body;
            var a = _shape.PointToScreen(body.TopLeft);
            var b = _shape.PointToScreen(body.BottomRight);
            var box = new RECT { Left = (int)Math.Min(a.X, b.X), Top = (int)Math.Min(a.Y, b.Y), Right = (int)Math.Max(a.X, b.X), Bottom = (int)Math.Max(a.Y, b.Y) };
            uint me = (uint)Environment.ProcessId;
            bool covered = false;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == me) return true;                                     // Wibn's own (the taskbar, the Start menu…)
                if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;   // on another desktop, or a hidden app
                var cls = new System.Text.StringBuilder(32);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() is "Progman" or "WorkerW") return true;   // the desktop itself
                // Only a window you'd see over it: an app's window. Not the see-through ones that are "visible" and
                // show nothing there: overlays that clicks go through (games', Discord's, the graphics card's…),
                // helper windows (tool windows, a tooltip's, a shell's own parts). With those counted, on the bare
                // desktop the island looked covered: pressing Windows, it faded out and in while in plain sight.
                long ex = GetWindowLongPtr(h, -20 /* GWL_EXSTYLE */).ToInt64();
                if ((ex & 0x20 /* TRANSPARENT */) != 0) return true;
                if ((ex & 0x80 /* TOOLWINDOW */) != 0 && (ex & 0x40000 /* APPWINDOW */) == 0) return true;
                if ((ex & 0x80000 /* LAYERED */) != 0 && GetLayeredWindowAttributes(h, out uint key, out byte alpha, out uint how) && (how & 0x2 /* LWA_ALPHA */) != 0 && alpha == 0) return true;
                if (!GetWindowRect(h, out RECT r)) return true;
                if (r.Left < box.Right && box.Left < r.Right && r.Top < box.Bottom && box.Top < r.Bottom)
                {
                    covered = true;
                    var title = new System.Text.StringBuilder(64); GetWindowText(h, title, title.Capacity);
                    TaskbarDiag.Log($"island covered by {cls} \"{title}\" (pid {pid}) at {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");   // TEMPORARY
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return covered;
        }

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

        private int _zTurn;            // which coming up / going back this is (a late fade leaves a newer one alone)

        private Backdrop? _backdrop;   // its blur: moved with it in the order of windows (see Raise)

        // Under everything (HWND_BOTTOM also ends "always on top"), with its blur in the same step.
        private void Lower() => Raise(new IntPtr(1) /* HWND_BOTTOM */);

        private void Raise(IntPtr after)
        {
            if (_backdrop != null) _backdrop.Stack(after);
            else SetWindowPos(_hwnd, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            // Under the windows: a line at the top edge above it brings it up (as the taskbar's does); over them: none.
            if (after == new IntPtr(1) /* HWND_BOTTOM */) ShowEdge(); else HideEdge();
        }

        // ---- Under a maximized window: up with the mouse at the top edge, after the taskbar's wait -------------

        private EdgeTrigger? _edge;
        private DispatcherTimer? _peekWait;
        private bool _peek;   // up over the windows for the mouse at the edge, till the mouse leaves it

        private void ShowEdge()
        {
            if (_edge != null || _hwnd == IntPtr.Zero || !IsVisible) return;
            if (!GetWindowRect(_hwnd, out RECT r)) return;
            IntPtr monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            var edge = new EdgeTrigger(monitor, top: true, r.Left, r.Right);
            edge.Touched += OnEdgeTouched;
            edge.Gone += _ => _peekWait?.Stop();   // left before the wait ended: it stays under
            _edge = edge;
            edge.Show();
        }

        private void HideEdge()
        {
            _peekWait?.Stop();
            if (_edge == null) return;
            var edge = _edge;
            _edge = null;
            edge.Close();
        }

        /// <summary>The mouse at the top edge over it: up over whatever is there (any window), after the wait set for
        /// the taskbar (Taskbar page), so passing by doesn't bring it up.</summary>
        private void OnEdgeTouched(EdgeTrigger edge)
        {
            int delay = TaskbarSettings.PeekDelay;
            if (delay <= 0) { PeekUp(); return; }
            _peekWait ??= new DispatcherTimer();
            _peekWait.Stop();
            _peekWait.Interval = TimeSpan.FromMilliseconds(delay);
            _peekWait.Tick -= OnPeekWaited;
            _peekWait.Tick += OnPeekWaited;
            _peekWait.Start();
        }

        private void OnPeekWaited(object? sender, EventArgs e)
        {
            _peekWait?.Stop();   // once: a wait, not a repeating check
            if (_edge != null) PeekUp();
        }

        private void PeekUp()
        {
            _peek = true;
            OnStart(TaskbarHost.StartScreen);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);

        // ---- A message to you (a mention of you, or a DM): the island grows a little and shows it for 5 s ------

        private const double NoticeW = 340;
        private readonly ContentControl _noticeHost = new() { Margin = new Thickness(14, 10, 14, 12), VerticalAlignment = VerticalAlignment.Top };
        private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
        private DiscordBridge.Notice? _notice;
        private bool _replying;

        private FrameworkElement? _smallBell;

        /// <summary>Read or taken away: the bells' numbers (and the list) again.</summary>
        private void OnRead()
        {
            BuildSmall();
            _tiles?.NoticesChanged();
        }

        private void OnNotice(DiscordBridge.Notice n)
        {
            BuildSmall();   // the small bell's number
            _tiles?.NoticesChanged();
            if (_open || _replying || _alarm != null || _call != null) return;   // open (it's in the bell), writing a reply to another one, or an alarm ringing
            if (n.DoNotDisturb && !IslandPrefs.NoticesOnDnd) return;   // "do not disturb" in Discord: only in the bell
            ShowCard(n, fresh: true);
        }

        private void ShowCard(DiscordBridge.Notice n, bool fresh)
        {
            _notice = n;
            var card = IslandTiles.NoticeCard(n, NoticeTyping, () =>
            {
                // Sent: a moment to see it went, then away.
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                t.Tick += (_, _) => { t.Stop(); DiscordBridge.Remove(n); if (_notice == n) HideNotice(); };   // replied to: away from the bell too
                t.Start();
            }, null, () => { if (_notice == n) HideNotice(); }, NoticeWatching);   // ignored: away from here, still in the bell and its number
            _noticeHost.Content = card;
            _noticeHost.Visibility = Visibility.Visible;
            Fade(_small, 0, 120);
            if (fresh) Fade(_noticeHost, 1, 260);
            card.Measure(new Size(NoticeW - 28, double.PositiveInfinity));
            Animate(NoticeW, Math.Min(MaxH, card.DesiredSize.Height + 22), grow: true);
            OnStart(TaskbarHost.StartScreen);   // over the windows while it shows
            if (!fresh) return;   // (the same message again: its 5 s go on)
            _noticeTimer.Stop();
            if (!IsMouseOver) _noticeTimer.Start();
        }

        private bool _watching;

        /// <summary>A video in the message playing: it stays while it plays (5 s more after).</summary>
        private void NoticeWatching(bool on)
        {
            _watching = on;
            if (!on && _notice != null && !IsMouseOver && !_replying) { _noticeTimer.Stop(); _noticeTimer.Start(); }
        }

        /// <summary>The message showing got its GIF or link preview (Discord adds it a moment later): shown again with it.</summary>
        private void OnNoticeChanged(DiscordBridge.Notice n)
        {
            if (_tiles != null) _tiles.NoticesChanged();
            if (_notice == null || _notice.Id != n.Id || _replying || _watching) return;
            _notice = null;
            _noticeHost.Content = null;
            ShowCard(n, fresh: false);
        }

        // ---- A timer or alarm ringing: the island shows it (over the windows) with a sound, until it's stopped ----

        private IslandAlarms.Alarm? _alarm;
        private System.Media.SoundPlayer? _ring;
        private readonly DispatcherTimer _ringFor = new() { Interval = TimeSpan.FromMinutes(1) };

        // ---- Downloads, the shelf, the clipboard ----------------------------------------------------------

        private VideoDownloader.Activity? _download;
        private Border? _dlBar;
        private TextBlock? _dlText;
        private bool _draggingOut;   // (a drag from the shelf itself: not dropped back on it)

        private void OnDownload(VideoDownloader.Activity a)
        {
            IslandDownloads.Track(a);
            bool started = _download != a;
            _download = a;
            if (a.Running && !started && _dlBar != null) { ShowDownload(); return; }   // moving on: just the bar
            BuildSmall();
            if (!a.Running)
            {
                // Done: shown 8 s (a click opens the file), then away.
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t.Tick += (_, _) => { t.Stop(); if (_download == a) { _download = null; BuildSmall(); } };
                t.Start();
            }
        }

        private void ShowDownload()
        {
            if (_download == null || _dlBar == null || _dlText == null) return;
            double f = _download.Fraction;
            _dlBar.Width = 44 * Math.Max(0, f);
            _dlText.Text = f < 0 ? "…" : Math.Round(f * 100).ToString(CultureInfo.InvariantCulture) + "%";
        }

        private void OnShelf() => Dispatcher.BeginInvoke(new Action(BuildSmall));

        /// <summary>Lets a drag start from the shelf in the island without it taking its own drop.</summary>
        public void DraggingOut(bool on) => _draggingOut = on;

        private IntPtr ClipboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x031D /* WM_CLIPBOARDUPDATE */) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(IslandClipboard.Capture));
            return IntPtr.Zero;
        }

        [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        // ---- Someone calling you on Discord: the island shows who, with "answer" and "decline" -------------

        private DiscordBridge.Call? _call;

        private void OnCall(DiscordBridge.Call c)
        {
            if (c.Ended)
            {
                if (_call == null || _call.ChannelId != c.ChannelId) return;
                HideCall();
                return;
            }
            if (_open) Close_();
            if (_notice != null) HideNotice();
            _call = c;
            var card = new StackPanel { FlowDirection = FlowDirection.LeftToRight };
            var top = new DockPanel();
            var face = IslandTiles.Avatar(c.Avatar, 44, false, 0);
            face.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(face, Dock.Left);
            top.Children.Add(face);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = T(c.Name, Text, 15, bold: true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(name);
            words.Children.Add(T(c.Group ? Lang.T("مكالمة جماعية في الدسكورد") : Lang.T("يتصل عليك في الدسكورد"), Soft, 12.5));
            top.Children.Add(words);
            card.Children.Add(top);
            var buttons = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(CallButton("\uE717", Lang.T("رفض"), Color.FromRgb(0xED, 0x42, 0x45), () => { DiscordBridge.Decline(c); HideCall(); }));
            buttons.Children.Add(CallButton("\uE717", Lang.T("رد"), Color.FromRgb(0x3B, 0xA5, 0x5C), () => { DiscordBridge.Answer(c); HideCall(); }));
            card.Children.Add(buttons);

            _noticeHost.Content = card;
            _noticeHost.Visibility = Visibility.Visible;
            Fade(_small, 0, 120);
            Fade(_noticeHost, 1, 260);
            card.Measure(new Size(NoticeW - 28, double.PositiveInfinity));
            Animate(NoticeW, Math.Min(MaxH, card.DesiredSize.Height + 22), grow: true);
            OnStart(TaskbarHost.StartScreen);   // over the windows while it rings
        }

        private static Border CallButton(string glyph, string text, Color color, Action click)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            row.Children.Add(new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var b = new Border { Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(4, 0, 4, 0), Cursor = Cursors.Hand, Background = new SolidColorBrush(color), Child = row };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        private void HideCall()
        {
            if (_call == null) return;
            _call = null;
            Fade(_noticeHost, 0, 140, () => { if (_notice == null && _alarm == null && _call == null) { _noticeHost.Visibility = Visibility.Collapsed; _noticeHost.Content = null; } });
            Fade(_small, 1, 260);
            AnimateSmall();
            OnStart(TaskbarHost.StartScreen);
        }

        private void OnLanguageShown() => Dispatcher.BeginInvoke(new Action(BuildSmall));   // (the keyboard language changed: the small island shows it)

        private void OnAlarmsListChanged() => Dispatcher.BeginInvoke(new Action(BuildSmall));   // (a timer added or gone: the small island shows it)

        private void OnRang(IslandAlarms.Alarm a)
        {
            if (_open) Close_();
            if (_notice != null) HideNotice();
            _alarm = a;
            var card = new StackPanel { FlowDirection = FlowDirection.LeftToRight };
            var top = new DockPanel();
            var icon = new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Brushes.White, Margin = new Thickness(0, 0, 12, 0),
                Child = new TextBlock { Text = a.Timer ? "\uE916" : "\uEA8F", FontFamily = WidgetBits.Icons, FontSize = 18, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(icon, Dock.Left);
            top.Children.Add(icon);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(T(a.Timer ? Lang.T("انتهى المؤقت") : Lang.T("المنبه"), Text, 15, bold: true));
            words.Children.Add(T(a.Timer ? a.LengthText : a.At.ToString("h:mm tt", CultureInfo.InvariantCulture), Soft, 12.5));
            top.Children.Add(words);
            card.Children.Add(top);
            var buttons = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(AlarmButton(a.Timer ? Lang.T("مرة ثانية") : Lang.T("غفوة 5 د"), false, () => { IslandAlarms.AddTimer(a.Timer ? a.Length : 5 * 60); StopAlarm(); }));
            buttons.Children.Add(AlarmButton(Lang.T("إيقاف"), true, StopAlarm));
            card.Children.Add(buttons);

            _noticeHost.Content = card;
            _noticeHost.Visibility = Visibility.Visible;
            Fade(_small, 0, 120);
            Fade(_noticeHost, 1, 260);
            card.Measure(new Size(NoticeW - 28, double.PositiveInfinity));
            Animate(NoticeW, Math.Min(MaxH, card.DesiredSize.Height + 22), grow: true);
            OnStart(TaskbarHost.StartScreen);   // over the windows while it rings
            Ring();
        }

        private Border AlarmButton(string text, bool main, Action click)
        {
            var b = new Border
            {
                Height = 34, CornerRadius = new CornerRadius(17), Margin = new Thickness(4, 0, 4, 0), Cursor = Cursors.Hand,
                Background = main ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                Child = new TextBlock { Text = text, Foreground = main ? Brushes.Black : Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        /// <summary>The alarm sound chosen (one of Windows' own), over and over, for a minute at most (the card stays after).</summary>
        private void Ring()
        {
            StopRinging();
            try
            {
                string? file = AlarmSounds.File(IslandPrefs.AlarmSound);
                _ring = file != null ? new System.Media.SoundPlayer(file) : new System.Media.SoundPlayer(new MemoryStream(Chime.Value));   // (none of Windows' here: beeps)
                _ring.PlayLooping();
            }
            catch (Exception ex) { CrashLog.Write("island alarm sound", ex); }
            _ringFor.Tick -= OnRingFor;
            _ringFor.Tick += OnRingFor;
            _ringFor.Start();
        }

        private void OnRingFor(object? sender, EventArgs e) => StopRinging();

        private static readonly Lazy<byte[]> Chime = new(MakeBeeps);

        /// <summary>
        /// An alarm clock's sound, made here (a WAV in memory): four quick beeps, the same note (no tune), then a
        /// pause. 1.2 s, played over and over.
        /// </summary>
        private static byte[] MakeBeeps()
        {
            const int rate = 44100;
            const double length = 1.2, hz = 1760, on = 0.085, gap = 0.065, edge = 0.005;
            int n = (int)(rate * length);
            var sound = new double[n];
            for (int beep = 0; beep < 4; beep++)
            {
                int start = (int)(beep * (on + gap) * rate);
                for (int i = 0; i < (int)(on * rate) && start + i < n; i++)
                {
                    double t = (double)i / rate;
                    double envelope = Math.Min(1, Math.Min(t / edge, (on - t) / edge));   // no clicks at its ends
                    sound[start + i] = envelope * (Math.Sin(2 * Math.PI * hz * t) + 0.15 * Math.Sin(2 * Math.PI * 2 * hz * t));
                }
            }
            double peak = sound.Max(x => Math.Abs(x)), gain = 0.42 / peak;
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                int data = n * 2;
                w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray());
                w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8.ToArray()); w.Write(data);
                foreach (double x in sound) w.Write((short)Math.Round(x * gain * 32767));
            }
            return ms.ToArray();
        }

        private void StopRinging()
        {
            _ringFor.Stop();
            try { _ring?.Stop(); _ring?.Dispose(); } catch { }
            _ring = null;
        }

        private void StopAlarm()
        {
            if (_alarm == null) return;
            _alarm = null;
            StopRinging();
            Fade(_noticeHost, 0, 140, () => { if (_notice == null && _alarm == null) { _noticeHost.Visibility = Visibility.Collapsed; _noticeHost.Content = null; } });
            Fade(_small, 1, 260);
            AnimateSmall();
            OnStart(TaskbarHost.StartScreen);   // back under the windows
        }

        private void NoticeTyping(bool on)
        {
            _replying = on;
            AllowTyping(on);
            if (!on && _notice != null && !IsMouseOver) { _noticeTimer.Stop(); _noticeTimer.Start(); }
        }

        private void HideNotice()
        {
            if (_notice == null) return;
            _notice = null;
            _noticeTimer.Stop();
            if (_replying) { _replying = false; AllowTyping(false); }
            _watching = false;
            Fade(_noticeHost, 0, 140, () => { if (_notice == null) { _noticeHost.Visibility = Visibility.Collapsed; _noticeHost.Content = null; } });
            Fade(_small, 1, 260);
            AnimateSmall();
            OnStart(TaskbarHost.StartScreen);   // back under the windows (unless a Start menu is open)
        }

        public string BodySize => $"{_shape.BodyWidth:0}x{_shape.BodyHeight:0}";

        private bool _typing;

        private void OnDiscord() { BuildSmall(); _tiles?.DiscordChanged(); }

        /// <summary>
        /// Typing in it (a message to Discord): the island takes the keyboard for that (it never does otherwise, so
        /// a click on it doesn't take the focus from your app), and stays open until you're done.
        /// </summary>
        private void AllowTyping(bool on)
        {
            _typing = on;
            if (_hwnd == IntPtr.Zero) return;
            long ex = ExStyle(_hwnd);
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(on ? ex & ~(long)WS_EX_NOACTIVATE : ex | WS_EX_NOACTIVATE));
            if (on) Activate();
        }

        private void ArmSecond()
        {
            _second.Stop();
            _second.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 15);
            _second.Start();
        }


        private void FitContent()
        {
            var body = _shape.Body;
            _content.Width = Math.Max(0, body.Width);
            _content.Height = Math.Max(0, body.Height);
            double r = Math.Min(_shape.Corner, Math.Min(body.Width, body.Height) / 2);
            _content.Clip = new RectangleGeometry(new Rect(0, -r, Math.Max(0, body.Width), Math.Max(0, body.Height + r)), r, r);
        }

        // ---- Growing and shrinking --------------------------------------------------------------------------

        private void Animate(double w, double h, bool grow, int? ms = null)
        {
            var ease = grow ? (IEasingFunction)new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseInOut };
            var time = TimeSpan.FromMilliseconds(ms ?? (grow ? 420 : 300));
            int turn = ++_sizeTurn;
            // The window as tall as it needs (it's see-through, and Windows copies all of it to the screen on every
            // frame anything in it moves or fades: at its full height all the time, that copy made its animations, and
            // the others with it, stutter). Taller at once when it grows; shorter once it has shrunk.
            FitHeight(Math.Max(h, _shape.BodyHeight));
            var height = new DoubleAnimation(h, time) { EasingFunction = ease };
            height.Completed += (_, _) => { if (turn == _sizeTurn) FitHeight(h); };
            _shape.BeginAnimation(IslandShape.BodyWidthProperty, new DoubleAnimation(w, time) { EasingFunction = ease });
            _shape.BeginAnimation(IslandShape.BodyHeightProperty, height);
        }

        private int _sizeTurn;
        private bool _showAll;   // the mouse is on the small island: everything in it (see BuildSmall)

        /// <summary>
        /// Longer with everything in it, or back, smoothly. What's in it doesn't fade or go away: the new parts are
        /// there at once and show as it grows (faded, even over each other, it looked like it went away and came back).
        /// </summary>
        private void ShowAllChanged()
        {
            int turn = ++_leaveTurn;
            bool wasSong = _songHover;
            if (!_showAll) _songHover = false;   // (a paused song's controls stay only while the mouse is on it)
            if (_open || _notice != null || _alarm != null || _call != null) { BuildSmall(); return; }
            _small.BeginAnimation(OpacityProperty, null);
            _small.Opacity = 1;
            if (_showAll || !SystemParameters.ClientAreaAnimation)
            {
                BuildSmall();
                Animate(SmallWidth(), SmallH, grow: false, ms: 420);
                return;
            }
            // The mouse went off it: what the short island has stays where it is; only the rest goes, folding
            // away (narrower to nothing and fading) as the island closes in, so what stays slides to its place with
            // it. Then the short island takes its place: the same things where they already are (only the date, if
            // the time went, fades in at the end).
            var wide = _small.Content;
            var extras = _extras.ToList();
            bool wideTime = _clock != null;   // (with the time the date is under it; without, on its own at the right)
            BuildSmall();                 // the short one, made now (for its width)
            var compact = _small.Content;
            // What the short one has that the long one didn't: it fades in at the end, in its place (the date if the
            // time went; with a song's controls: the time, the date, the language and the faces).
            var fadeIn = wasSong ? _shortOnly.ToList() : wideTime && _clock == null && _smallDate != null ? new List<FrameworkElement> { _smallDate } : new List<FrameworkElement>();
            double w = SmallWidth();
            _small.Content = wide;
            Animate(w, SmallH, grow: false, ms: 420);
            var time = TimeSpan.FromMilliseconds(420);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            DoubleAnimation? last = null;
            foreach (var e in extras)
            {
                var fold = new ScaleTransform(1, 1);
                e.LayoutTransform = fold;
                e.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(new Thickness(0), time) { EasingFunction = ease });
                e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
                last = new DoubleAnimation(0, time) { EasingFunction = ease };
                fold.BeginAnimation(ScaleTransform.ScaleXProperty, last);
            }
            void Done()
            {
                if (turn != _leaveTurn) return;   // the mouse came back meanwhile
                if (!ReferenceEquals(_small.Content, wide)) return;   // made again meanwhile (something changed)
                _small.Content = compact;
                foreach (var e in fadeIn) { e.Opacity = 0; Fade(e, 1, 200); }
            }
            if (last != null) last.Completed += (_, _) => Done();
            else Done();
        }

        private int _leaveTurn;
        private readonly List<FrameworkElement> _extras = new();   // in the long island only (see BuildSmall)
        private readonly List<FrameworkElement> _shortOnly = new();   // in the short island, not in the long one with a song
        private bool _songHover;   // the long island shows a song's controls (kept while paused from them)

        private void Only(StackPanel row, int from)
        {
            for (int i = from; i < row.Children.Count; i++) if (row.Children[i] is FrameworkElement e) _shortOnly.Add(e);
        }

        /// <summary>The song's controls: back, play or pause, next (the app playing it does it).</summary>
        private void Controls(StackPanel row)
        {
            var box = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            box.Children.Add(Control("\uE892", Lang.T("السابق"), _media.Previous));
            box.Children.Add(Control(_media.Playing ? "\uE769" : "\uE768", _media.Playing ? Lang.T("إيقاف مؤقت") : Lang.T("شغّل"), _media.PlayPause, big: true));
            box.Children.Add(Control("\uE893", Lang.T("التالي"), _media.Next));
            row.Children.Add(box);
        }

        private FrameworkElement Control(string glyph, string tip, Action act, bool big = false)
        {
            double size = big ? 26 : 22;
            var button = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brushes.Transparent,
                Margin = new Thickness(2, 0, 2, 0), Cursor = Cursors.Hand, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = big ? 13 : 11, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var hover = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            button.MouseEnter += (_, _) => button.Background = hover;
            button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
            button.MouseLeftButtonDown += (_, e) => e.Handled = true;
            // (Handled: a click on it isn't a click that opens the island.)
            button.MouseLeftButtonUp += (_, e) => { e.Handled = true; try { act(); } catch (Exception ex) { CrashLog.Write("island song control", ex); } };
            return button;
        }

        private void Extras(StackPanel row, int from)
        {
            for (int i = from; i < row.Children.Count; i++) if (row.Children[i] is FrameworkElement e) _extras.Add(e);
        }

        private void OnWeatherForSmall()
        {
            if (!_showAll || _open || _notice != null || _alarm != null || _call != null) return;
            BuildSmall();
            Animate(SmallWidth(), SmallH, grow: false, ms: 420);
        }

        private static PrayerWidget.City SmallCity => PrayerWidget.Cities.FirstOrDefault(c => c.Name == IslandPrefs.City) ?? PrayerWidget.Cities[0];

        // ---- More, with the mouse on it: the weather -----------------------------------------------------

        private StackPanel Piece(StackPanel row, string? tip = null)
        {
            var box = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(row.Children.Count > 0 ? 18 : 0, 0, 0, 0), FlowDirection = FlowDirection.LeftToRight, ToolTip = tip };
            row.Children.Add(box);
            return box;
        }

        private void Weather(StackPanel row)
        {
            if (IslandWeather.Temperature is not double t) return;
            var box = Piece(row, IslandWeather.Words + "  ·  " + SmallCity.Name);
            box.Children.Add(new TextBlock { Text = IslandWeather.Symbol, FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 14, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            box.Children.Add(T(Math.Round(t).ToString(CultureInfo.InvariantCulture) + "°", Text, 13, bold: true));
        }

        private bool _comingUp;  // see-through, waiting to go over the windows (see OnStart)   // which growing / shrinking this is (an older one finishing late leaves the size alone)

        /// <summary>
        /// The window's height for an island this tall: with room for a grow's overshoot. Only the height changes (the
        /// window stays where it is, from the top of the screen), so what's shown doesn't move while it's resized.
        /// </summary>
        private void FitHeight(double body)
        {
            double height = Math.Min(MaxH + Room, Math.Ceiling(body * 1.12 + 10));
            if (Math.Abs(Height - height) >= 1) Height = height;
        }

        private static void Fade(UIElement e, double to, int ms, Action? done = null)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
            if (done != null) a.Completed += (_, _) => done();
            e.BeginAnimation(OpacityProperty, a);
        }

        private bool _pressed;   // the left button is down on it
        private bool _up;        // over the windows (for the log: when it comes up and goes back)

        /// <summary>The left mouse button is down with the mouse over the island.</summary>
        private bool PressedOnIt()
        {
            int button = GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 0x02 : 0x01;   // the left one, as the user's buttons are set
            if ((GetAsyncKeyState(button) & 0x8000) == 0 || !CursorAt(out POINT p)) return false;
            return GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */) == _hwnd;
        }

        [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool CursorAt(out POINT p);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

        private void Unpress()
        {
            if (!_pressed) return;
            _pressed = false;
            OnStart(TaskbarHost.StartScreen);
        }

        private void Open()
        {
            if (_open) return;
            _open = true;
            TaskbarDiag.Log("island opened (clicked)");
            OnStart(TaskbarHost.StartScreen);   // over every window while it's in use
            IslandTiles.TrayApps.Clear();
            WatchOutsideClicks();
            if (_tiles == null)
            {
                _tiles = new IslandTiles(_media, Dispatcher, AllowTyping);
                // Its new height once WPF has laid the change out: measured at once, it was the height from before
                // the change (the panels between the changed part and the top weren't marked for a new measure yet,
                // so they gave their old sizes): opening the hidden icons shrank it, closing them grew it.
                _tiles.Resized += () => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (_open) Animate(ExpandedW, BigHeight(), grow: true); }));
            }
            _big.Content = _tiles.Root;
            if (_smallBell?.IsMouseOver == true) _tiles.ShowBell();
            _big.Visibility = Visibility.Visible;
            Fade(_small, 0, 120);
            Fade(_big, 1, 260);
            Animate(ExpandedW, BigHeight(), grow: true);
        }

        /// <summary>As tall as what it shows (no empty space under it), within the window.</summary>
        private double BigHeight() => _tiles == null ? 200 : Math.Clamp(_tiles.HeightFor(ExpandedW), 120, MaxH);

        // ---- Clicks outside it (it closes) -------------------------------------------------------------------

        /// <summary>Small: as wide as what it shows.</summary>
        private void AnimateSmall() => Animate(SmallWidth(), SmallH, grow: false);

        // Clicks anywhere, while it's open: Windows tells every click (a low-level mouse hook, on this thread), and
        // one outside it closes it. Not a click in Wibn's own windows (its menus), nor in the windows and menus of
        // the apps whose icons were clicked in it (an icon's menu or window is part of using it).
        private IntPtr _mouseHook;
        private HookProc? _mouseProc;

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        private void WatchOutsideClicks()
        {
            if (_mouseHook != IntPtr.Zero) return;
            _mouseProc = OnMouse;
            _mouseHook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _mouseProc, GetModuleHandle(null), 0);
            if (_mouseHook == IntPtr.Zero) CrashLog.Write("island outside clicks", new System.ComponentModel.Win32Exception());
        }

        private void StopOutsideClicks()
        {
            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            int msg = wParam.ToInt32();
            if (code >= 0 && (msg == 0x0201 || msg == 0x0202 || msg == 0x0204 || msg == 0x0207))   // left down / up, right, middle
            {
                var p = Marshal.PtrToStructure<POINT>(lParam);   // (the struct starts with the point)
                Dispatcher.BeginInvoke(new Action(() => OnButton(msg, p)));   // the hook returns at once
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private POINT? _outsideDown;   // the left button went down outside the island here (a click or the start of a drag)

        /// <summary>
        /// A left click outside closes it, but on the button's release, and only if the mouse didn't move: a drag
        /// that starts outside (a file dragged from Explorer to the shelf) keeps it open. Right and middle close at once.
        /// </summary>
        private void OnButton(int msg, POINT p)
        {
            if (!_open) { _outsideDown = null; return; }
            if (msg == 0x0202)
            {
                if (_outsideDown is POINT d && Math.Abs(p.X - d.X) <= 6 && Math.Abs(p.Y - d.Y) <= 6) Close_();
                _outsideDown = null;
                return;
            }
            if (!Outside(p)) { _outsideDown = null; return; }
            if (msg == 0x0201) _outsideDown = p;
            else Close_();
        }

        private bool Outside(POINT p)
        {
            IntPtr root = GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */);
            if (root == _hwnd) return false;
            GetWindowThreadProcessId(root, out uint pid);
            return pid != (uint)Environment.ProcessId && !IslandTiles.TrayApps.Contains(pid);
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

        private void Close_()
        {
            if (!_open) return;
            _open = false;
            _peek = IsMouseOver && _peek;   // (up for the edge: it stays only while the mouse is still on it)
            TaskbarDiag.Log("island closed (a click outside it)");
            StopOutsideClicks();
            OnStart(TaskbarHost.StartScreen);   // back under the windows
            Fade(_big, 0, 140, () =>
            {
                if (_open) return;
                _big.Visibility = Visibility.Collapsed;
                _big.Content = null;
                _tiles?.Dispose();   // its readers (use, batteries, sound) stop while it's small
                _tiles = null;
            });
            Fade(_small, 1, 260);
            AnimateSmall();
        }

        // ---- Small: what's going on ---------------------------------------------------------------------------

        private TextBlock? _clock, _count;
        private DateTime _prayerAt;

        private static readonly Brush Text = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)));
        private static readonly Brush Soft = Frozen(new SolidColorBrush(Color.FromArgb(0xA6, 0xEB, 0xEB, 0xF5)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        private static TextBlock T(string s, Brush fg, double size = 13, bool bold = false) => new()
        {
            Text = s, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <summary>A song playing: its picture, title and moving bars. Otherwise: the time and the next prayer's countdown.</summary>
        private void BuildSmall()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0) };
            IslandTiles.Spin(_media.Playing);
            _clock = _count = null;
            _smallDate = null;
            _extras.Clear();
            _shortOnly.Clear();
            bool songHover = false;      // the mouse on it with a song: the song's controls instead of the time, the date, the faces
            TextBlock? byBell = null;   // the time, next to the bell (in a voice room)
            bool faces = false;         // the people in a voice room, from the left end
            // With the mouse on it: everything going on, side by side (it grows longer for it): the people in a voice
            // room, the song playing, the time and the next prayer with its countdown. Otherwise the one that matters
            // most: a voice room, or a song, or the time and the prayer.
            var room = DiscordBridge.Connected ? DiscordBridge.Now : null;
            bool inRoom = room?.Voice != null && room.Members.Count > 0;
            bool playing = _media.Title.Length > 0 && _media.Playing;
            if (!_showAll)
            {
                if (playing) Disc(row);   // the song's disc, at the left end
                if (inRoom)
                {
                    int from = row.Children.Count;
                    faces = true; byBell = Faces(row, room!); _clock = byBell; FacesAfterDisc(row, playing);
                    Only(row, from);   // (not in the long one while a song plays: they show again as it shortens)
                }
                else if (playing) Song(row, SongFull);   // no voice room: the disc and the title
                else { int from = row.Children.Count; Clock(row); Prayer(row); Only(row, from); }
                TickSmall();
            }
            else
            {
                // What the short island doesn't have is kept in _extras: when the mouse goes off it, only those go
                // (folding away), and what it has stays where it is.
                int at;
                // A song (playing, or paused from here: its controls stay while the mouse is on it): the disc, its
                // title and its controls, then the prayer and the weather. The time, the date, the language and the
                // faces of a voice room go for it.
                songHover = _media.Title.Length > 0 && (playing || _songHover);
                _songHover = songHover;
                if (songHover)
                {
                    int first = row.Children.Count;
                    Disc(row);
                    if (!playing) Extras(row, first);   // (paused: the short one has no disc)
                    at = row.Children.Count;
                    Song(row, SongFull);
                    if (inRoom || !playing) Extras(row, at);   // (the short one has the title only out of a voice room)
                    at = row.Children.Count;
                    Controls(row);
                    Prayer(row);
                    Weather(row);
                    Extras(row, at);
                    TickSmall();
                }
                else
                {
                if (playing) Disc(row);
                if (inRoom) { faces = true; byBell = Faces(row, room!); _clock = byBell; FacesAfterDisc(row, playing); }
                if (playing)
                {
                    at = row.Children.Count;
                    // In a voice room its title (shorter) shows only here; out of one the short island has it whole too.
                    Song(row, inRoom ? 120 : SongFull);
                    if (inRoom) Extras(row, at);
                }
                at = row.Children.Count;
                if (!inRoom) Clock(row);
                Prayer(row);
                if (inRoom || playing) Extras(row, at);
                at = row.Children.Count;
                Weather(row);
                Extras(row, at);
                TickSmall();
                }
            }

            // At the right end: the bell (with the red number of messages to you not read yet; with the mouse on
            // it, the island opens at the list), the time (in a voice room), and a timer running (its time left).
            _smallBell = null;
            _timerLeft = null;
            var right = new List<FrameworkElement>();
            if (DiscordBridge.Connected || DiscordBridge.Notices.Count > 0)
            {
                _smallBell = IslandTiles.RoundBell(24, DiscordBridge.Unread);
                _smallBell.Margin = new Thickness(0, 0, 6, 0);
                right.Add(_smallBell);
            }
            if (byBell != null)
            {
                var timeBox = WithDate(byBell);
                timeBox.Margin = new Thickness(12, 0, 8, 0);
                right.Add(timeBox);
                _shortOnly.Add(timeBox);
            }
            _smallTimer = IslandAlarms.NextTimer;
            if (_smallTimer != null)
            {
                var timer = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight };
                timer.Children.Add(new TextBlock { Text = "\uE916", FontFamily = WidgetBits.Icons, FontSize = 12, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                _timerLeft = T("", Text, 12.5, bold: true);
                System.Windows.Documents.Typography.SetNumeralAlignment(_timerLeft, FontNumeralAlignment.Tabular);
                timer.Children.Add(_timerLeft);
                right.Add(timer);
                ShowTimerLeft();
            }
            // The date and the keyboard language, small, one over the other (out of the way of the rest).
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            if (_clock == null)
            {
                // No time shown (a song playing): the date here, on its own.
                _smallDate = T("", Text, 11, bold: true);
                _smallDate.HorizontalAlignment = HorizontalAlignment.Center;
                info.Children.Add(_smallDate);
            }
            if (TaskbarLanguage.Shown.Length > 0)
            {
                var language = T(TaskbarLanguage.Shown, Soft, 9.5);
                language.HorizontalAlignment = HorizontalAlignment.Center;
                language.ToolTip = TaskbarLanguage.ShownName;
                info.Children.Add(language);
            }
            if (info.Children.Count > 0 && !songHover) { right.Add(info); _shortOnly.Add(info); }

            // A download going (or just done), and how many things are on the shelf.
            _dlBar = null; _dlText = null;
            if (_download != null)
            {
                var dl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight, Cursor = Cursors.Hand };
                dl.Children.Add(new TextBlock { Text = _download.Running ? "\uE896" : _download.Ok ? "\uE73E" : "\uE783", FontFamily = WidgetBits.Icons, FontSize = 12, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                if (_download.Running)
                {
                    var track = new Border { Width = 44, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center };
                    _dlBar = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Text, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                    track.Child = _dlBar;
                    dl.Children.Add(track);
                    _dlText = T("", Text, 11, bold: true);
                    _dlText.Margin = new Thickness(6, 0, 0, 0);
                    dl.Children.Add(_dlText);
                    ShowDownload();
                }
                else dl.Children.Add(T(_download.Ok ? Lang.T("تم التحميل") : Lang.T("ما تحمّل"), Text, 11.5, bold: true));
                var done = _download;
                dl.MouseLeftButtonUp += (_, e) =>
                {
                    if (done.Running || !done.Ok || done.Files.Count == 0) return;
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo(done.Files[0]) { UseShellExecute = true })?.Dispose(); } catch { }
                };
                dl.ToolTip = done.Site;
                right.Add(dl);
            }
            int shelf = IslandShelf.Paths.Count;
            if (shelf > 0)
            {
                var onShelf = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight, ToolTip = Lang.T("الرف") };
                onShelf.Children.Add(new TextBlock { Text = "\uE8B7", FontFamily = WidgetBits.Icons, FontSize = 12, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                onShelf.Children.Add(T(shelf.ToString(CultureInfo.InvariantCulture), Text, 11.5, bold: true));
                right.Add(onShelf);
            }
            ShowSmallDate();
            if (right.Count > 0)
            {
                // The faces as far from the left end as the bell is from the right one.
                row.Margin = new Thickness(faces && _smallBell != null ? _smallBell.Margin.Right : 16, 0, 10, 0);
                var line = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                foreach (var e in right) { DockPanel.SetDock(e, Dock.Right); line.Children.Add(e); }
                if (_smallBell == null) right[0].Margin = new Thickness(right[0].Margin.Left, 0, 14, 0);   // (the right end: room to the curve)
                line.Children.Add(row);
                _small.Content = line;
            }
            else _small.Content = row;
            if (!_open && _notice == null && _alarm == null && _call == null) AnimateSmall();   // (not under a message, an alarm or a call showing)
        }

        private TextBlock? _timerLeft;
        private IslandAlarms.Alarm? _smallTimer;

        /// <summary>The running timer's time left, in the small island.</summary>
        private void ShowTimerLeft()
        {
            if (_timerLeft == null || _smallTimer == null) return;
            var left = _smallTimer.At - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            _timerLeft.Text = left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"m\:ss");
        }

        private TextBlock? _smallDate;

        /// <summary>The time with the date under it, white, in the same writing (a little smaller).</summary>
        private FrameworkElement WithDate(TextBlock time)
        {
            time.HorizontalAlignment = HorizontalAlignment.Center;
            time.Margin = new Thickness(0, 0, 0, -2);
            _smallDate = T("", Text, 11, bold: true);
            _smallDate.HorizontalAlignment = HorizontalAlignment.Center;
            var box = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(time);
            box.Children.Add(_smallDate);
            return box;
        }
        private static readonly CultureInfo Gregorian = new("ar-AE");   // Arabic month names on the Gregorian calendar

        /// <summary>Today's date, short ("1 يناير" / "Jan 1").</summary>
        private void ShowSmallDate()
        {
            if (_smallDate == null) return;
            var d = DateTime.Now;
            _smallDate.Text = Lang.English ? d.ToString("MMM d", CultureInfo.InvariantCulture) : d.Day.ToString(CultureInfo.InvariantCulture) + " " + Gregorian.DateTimeFormat.GetMonthName(d.Month);
        }

        // ---- The small island's parts (each with a space before it when something's already in the row) --------

        /// <summary>The people in a voice room, each a little over the one before (lit while they talk), and "+N"
        /// for those there's no room for. Returns the time, for the right end by the bell.</summary>
        private TextBlock Faces(StackPanel row, DiscordBridge.State room)
        {
            const int Shown = 5;
            row.HorizontalAlignment = HorizontalAlignment.Left;
            int i = 0;
            foreach (var m in room.Members.Take(Shown))
            {
                var face = IslandTiles.Avatar(m.Avatar, 22, m.Speaking, 1.6);
                face.Margin = new Thickness(0);
                var ring = new Border
                {
                    CornerRadius = new CornerRadius(12.5), BorderBrush = WidgetTheme.Fill, BorderThickness = new Thickness(1.5), Child = face,
                    Margin = new Thickness(i == 0 ? 0 : -7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                Panel.SetZIndex(ring, Shown - i);   // the first on top, the next ones under it
                var member = m;
                if (member.Id != room.Me?.Id)
                    ring.MouseRightButtonUp += (_, e) => { e.Handled = true; IslandTiles.PersonMenu(member, ring); };   // (not the island's own menu)
                row.Children.Add(ring);
                i++;
            }
            if (room.Members.Count > Shown)
            {
                var more = T("+" + (room.Members.Count - Shown), Soft, 12, bold: true);
                more.Margin = new Thickness(6, 0, 0, 0);
                row.Children.Add(more);
            }
            return T("", Text, 12.5, bold: true);
        }

        /// <summary>The song playing: the record turning (its picture in the middle), its name and the bars.</summary>
        /// <summary>The song playing's disc (its title in the tooltip), at the left end: the faces of a voice room after it.</summary>
        private void Disc(StackPanel row)
        {
            var disc = IslandTiles.Vinyl(_media.Cover, 24);
            disc.Margin = new Thickness(0);   // (what comes after it keeps its own space from it)
            disc.ToolTip = _media.Title;
            row.Children.Add(disc);
        }

        private const double SongFull = 120;   // a song's title: the longer ones move along to show all of it

        /// <summary>After the disc, the faces right next to it.</summary>
        private static void FacesAfterDisc(StackPanel row, bool disc)
        {
            if (disc && row.Children.Count > 1 && row.Children[1] is FrameworkElement first)
                first.Margin = new Thickness(4, first.Margin.Top, first.Margin.Right, first.Margin.Bottom);
        }

        /// <summary>The song playing: its title and moving bars (its disc is at the left end).</summary>
        private void Song(StackPanel row, double maxWidth)
        {
            var title = Marquee(_media.Title, maxWidth);
            // (Its space is its own: it folds away with it.) Right after the disc, close to it.
            bool afterDisc = row.Children.Count == 1;
            title.Margin = new Thickness(row.Children.Count == 0 ? 0 : afterDisc ? 10 : 16, 0, 0, 0);
            row.Children.Add(title);
            row.Children.Add(Bars());
        }

        /// <summary>
        /// A title no wider than this: a longer one keeps its place (the island doesn't grow for it) and moves along
        /// slowly to show all of it, waits at the end, comes back, and again. Arabic starts at its right.
        /// </summary>
        private static FrameworkElement Marquee(string text, double maxWidth)
        {
            var words = T(text, Text);
            words.TextTrimming = TextTrimming.None;
            bool arabic = false;
            foreach (char ch in text) { if (char.IsLetter(ch)) { arabic = ch >= 0x0600 && ch <= 0x06FF; break; } }
            words.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double width = Math.Ceiling(words.DesiredSize.Width), height = Math.Ceiling(words.DesiredSize.Height);
            if (width <= maxWidth) return words;

            var move = new TranslateTransform();
            words.RenderTransform = move;
            var strip = new Canvas { Width = maxWidth, Height = height, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            Canvas.SetLeft(words, 0);
            strip.Children.Add(words);

            double far = width - maxWidth;                 // how far it moves
            double start = arabic ? -far : 0, end = arabic ? 0 : -far;
            var wait = TimeSpan.FromSeconds(1.6);
            var go = TimeSpan.FromSeconds(far / 28);       // about 28 DIP a second: easy to read
            var back = TimeSpan.FromSeconds(0.6);
            var ride = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            ride.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            ride.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(wait)));
            ride.KeyFrames.Add(new LinearDoubleKeyFrame(end, KeyTime.FromTimeSpan(wait + go)));
            ride.KeyFrames.Add(new DiscreteDoubleKeyFrame(end, KeyTime.FromTimeSpan(wait + go + wait)));
            ride.KeyFrames.Add(new EasingDoubleKeyFrame(start, KeyTime.FromTimeSpan(wait + go + wait + back), new CubicEase { EasingMode = EasingMode.EaseInOut }));
            move.X = start;
            // Moving only while it's shown: taken away (the island made again), its animation stops.
            strip.Loaded += (_, _) => { if (SystemParameters.ClientAreaAnimation) move.BeginAnimation(TranslateTransform.XProperty, ride); };
            strip.Unloaded += (_, _) => move.BeginAnimation(TranslateTransform.XProperty, null);
            strip.ToolTip = text;
            return strip;
        }

        /// <summary>The time, the date under it.</summary>
        private void Clock(StackPanel row)
        {
            _clock = T("", Text, 12.5, bold: true);
            var time = WithDate(_clock);
            time.Margin = new Thickness(row.Children.Count > 0 ? 18 : 0, 0, 0, 0);
            row.Children.Add(time);
        }

        /// <summary>The next prayer and the time left to it.</summary>
        private void Prayer(StackPanel row)
        {
            var city = PrayerWidget.Cities.FirstOrDefault(c => c.Name == IslandPrefs.City) ?? PrayerWidget.Cities[0];
            var now = PrayerWidget.CityNow(city);
            var times = PrayerWidget.Times(city, now.Date);
            int next = PrayerWidget.Five.FirstOrDefault(i => times[i] > now, -1);
            _prayerAt = next >= 0 ? times[next] : PrayerWidget.Times(city, now.Date.AddDays(1))[0];
            if (next < 0) next = 0;
            row.Children.Add(new Viewbox { Width = 16, Height = 16, Child = PrayerWidget.Sign(next), Margin = new Thickness(row.Children.Count > 0 ? 18 : 0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(T(Lang.T(PrayerWidget.Names[next]), Soft));
            _count = T("", Text, 13, bold: true);
            _count.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Documents.Typography.SetNumeralAlignment(_count, FontNumeralAlignment.Tabular);
            row.Children.Add(_count);
        }

        private void TickSmall()
        {
            ShowTimerLeft();
            ShowSmallDate();
            if (_clock != null) _clock.Text = DateTime.Now.ToString("h:mm", CultureInfo.InvariantCulture);
            if (_count != null)
            {
                var city = PrayerWidget.Cities.FirstOrDefault(c => c.Name == IslandPrefs.City) ?? PrayerWidget.Cities[0];
                var left = _prayerAt - PrayerWidget.CityNow(city);
                if (left <= TimeSpan.Zero) { BuildSmall(); return; }
                _count.Text = PrayerWidget.Countdown(left);
            }
        }

        /// <summary>Three bars moving up and down (sound playing).</summary>
        private static FrameworkElement Bars()
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Height = 16, VerticalAlignment = VerticalAlignment.Center };
            var accent = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
            double[] speeds = { 0.42, 0.55, 0.36 };
            for (int i = 0; i < 3; i++)
            {
                var bar = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = accent, Margin = new Thickness(1.5, 0, 1.5, 0), RenderTransformOrigin = new Point(0.5, 1) };
                var scale = new ScaleTransform(1, 0.4);
                bar.RenderTransform = scale;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromSeconds(speeds[i])) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
                panel.Children.Add(bar);
            }
            return panel;
        }

        private double SmallWidth()
        {
            if (_small.Content is not FrameworkElement e) return 180;
            e.Measure(new Size(double.PositiveInfinity, SmallH));
            return Math.Clamp(e.DesiredSize.Width + 8, 150, SmallMaxW);
        }

        // ---- Right-click: its color (the widgets' too), prayer city, take it away -----------------------------

        private void Menu()
        {
            var menu = new ContextMenu { PlacementTarget = this };
            // The color on the wheel, live on the island (and the widgets and Start menu: one color for them all).
            menu.Items.Add(ColorPickerWindow.WheelItem(Lang.T("اللون"), WidgetTheme.Shade, c => { WidgetTheme.Pick(c); _shape.InvalidateVisual(); }));
            var city = new MenuItem { Header = Lang.T("المدينة") };
            foreach (var c in PrayerWidget.Cities)
            {
                string n = c.Name;
                var item = new MenuItem { Header = n, IsCheckable = true, IsChecked = (IslandPrefs.City.Length == 0 ? PrayerWidget.Cities[0].Name : IslandPrefs.City) == n };
                item.Click += (_, _) => { IslandPrefs.City = n; BuildSmall(); _tiles?.Second(); };
                city.Items.Add(item);
            }
            menu.Items.Add(city);
            // The alarm sound: Windows' own alarm and ring sounds; choosing one plays it once.
            var sounds = new MenuItem { Header = Lang.T("صوت المنبه") };
            foreach (var (file, name) in AlarmSounds.All())
            {
                string f = file;
                var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = string.Equals(AlarmSounds.Chosen, f, StringComparison.OrdinalIgnoreCase) };
                item.Click += (_, _) => { IslandPrefs.AlarmSound = f; AlarmSounds.Preview(f); };
                sounds.Items.Add(item);
            }
            if (sounds.Items.Count > 0) menu.Items.Add(sounds);
            var dnd = new MenuItem { Header = Lang.T("إشعارات الدسكورد حتى مع عدم الإزعاج"), IsCheckable = true, IsChecked = IslandPrefs.NoticesOnDnd };
            dnd.Click += (_, _) => IslandPrefs.NoticesOnDnd = dnd.IsChecked;
            menu.Items.Add(dnd);
            menu.Items.Add(new Separator());
            var off = new MenuItem { Header = Lang.T("شيل الجزيرة") };
            off.Click += (_, _) => Island.Enabled = false;
            menu.Items.Add(off);
            GlassMenu.OpenMenu(menu);
        }
    }

    /// <summary>Windows' alarm and ring sounds (Windows\Media\Alarm01…10.wav, Ring01…10.wav).</summary>
    internal static class AlarmSounds
    {
        private static string Media => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");

        /// <summary>Each sound's file name and its name in the menu ("Alarm 1", "Ring 1"…), the alarms first.</summary>
        public static List<(string file, string name)> All()
        {
            var list = new List<(string, string)>();
            try
            {
                foreach (var (prefix, word) in new[] { ("Alarm", Lang.T("منبه")), ("Ring", Lang.T("رنين")) })
                    foreach (var f in Directory.GetFiles(Media, prefix + "*.wav").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        string number = new string(name.Where(char.IsDigit).ToArray()).TrimStart('0');
                        list.Add((Path.GetFileName(f), number.Length > 0 ? word + " " + number : name));
                    }
            }
            catch (Exception ex) { CrashLog.Write("alarm sounds", ex); }
            return list;
        }

        /// <summary>The one chosen, or Windows' first alarm sound.</summary>
        public static string Chosen
        {
            get
            {
                string c = IslandPrefs.AlarmSound;
                if (c.Length > 0 && System.IO.File.Exists(Path.Combine(Media, c))) return c;
                var all = All();
                return all.Count > 0 ? all[0].file : "";
            }
        }

        /// <summary>The full path of a sound (the chosen one, or Windows' first if it's not there); null: none at all.</summary>
        public static string? File(string name)
        {
            string c = name.Length > 0 && System.IO.File.Exists(Path.Combine(Media, name)) ? name : Chosen;
            return c.Length > 0 ? Path.Combine(Media, c) : null;
        }

        private static System.Media.SoundPlayer? _preview;

        /// <summary>Plays it once (to hear it when choosing).</summary>
        public static void Preview(string name)
        {
            try { _preview?.Stop(); _preview = new System.Media.SoundPlayer(Path.Combine(Media, name)); _preview.Play(); }
            catch (Exception ex) { CrashLog.Write("alarm sound preview", ex); }
        }
    }

    /// <summary>The island's own settings.</summary>
    internal static class IslandPrefs
    {
        private const string Key = @"Software\WinPlus\Island";

        public static string City
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("City") as string ?? ""; } catch { return ""; } }
            set { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("City", value, RegistryValueKind.String); }
        }

        /// <summary>The alarm's sound: one of Windows' sounds (its file name, in Windows\Media).</summary>
        public static string AlarmSound
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("AlarmSound") as string ?? ""; } catch { return ""; } }
            set { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("AlarmSound", value, RegistryValueKind.String); }
        }

        /// <summary>Messages to you pop up even on Discord's "do not disturb" (off: they go only to the bell then).</summary>
        public static bool NoticesOnDnd
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("NoticesOnDnd") is int v && v != 0; } catch { return false; } }
            set { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("NoticesOnDnd", value ? 1 : 0, RegistryValueKind.DWord); }
        }
    }

    // ==== The big view's boxes ==========================================================================

    /// <summary>
    /// The island open: a row of icons at its top, one for each thing (what's playing, the apps' sound, prayer and
    /// calendar, the PC), and under them the one chosen: what's playing with full control, the sliders… Made when
    /// the island opens; their readers stop when it closes. The last one chosen opens next time.
    /// </summary>
    internal sealed partial class IslandTiles : IDisposable
    {
        public readonly DockPanel Root = new() { Margin = new Thickness(14, 6, 14, 12) };
        private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
        // The light behind the chosen icon: one, sliding from icon to icon.
        private readonly Border _highlight = new()
        {
            Width = 36, Height = 26, CornerRadius = new CornerRadius(13), HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), RenderTransform = new TranslateTransform(),
        };
        private bool _highlightPlaced;

        /// <summary>What it shows changed size (another icon chosen, a song came): the island fits it.</summary>
        public event Action? Resized;
        private readonly ContentControl _page = new();
        private static string _chosen = "";

        /// <summary>The icon chosen now ("media", "discord"…).</summary>
        public static string Chosen => _chosen;

        /// <summary>Another icon was chosen.</summary>
        public event Action? TabChanged;
        private readonly MediaNow _media;
        private readonly Dispatcher _ui;
        private readonly Border _mediaBox = Tile(), _soundBox = Tile(), _prayerBox = Tile(), _deviceBox = Tile(), _trayBox = Tile(), _discordBox = Tile(), _toolsBox = Tile(), _downloadBox = Tile();
        private readonly UsageReader _usage = new();
        private readonly IslandSound _sound;
        private bool _gone;

        private static readonly Brush Text = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)));
        private static readonly Brush Soft = Frozen(new SolidColorBrush(Color.FromArgb(0xA6, 0xEB, 0xEB, 0xF5)));
        private static Brush Accent => AccentColor.Brush;   // the app's color (white unless another is picked)
        private static readonly Brush Track = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        private readonly Action<bool> _allowTyping;

        public IslandTiles(MediaNow media, Dispatcher ui, Action<bool> allowTyping)
        {
            _media = media;
            _ui = ui;
            _allowTyping = allowTyping;
            var tabRow = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            tabRow.Children.Add(_highlight);
            tabRow.Children.Add(_tabs);
            DockPanel.SetDock(tabRow, Dock.Top);
            Root.Children.Add(tabRow);
            Root.Children.Add(_page);
            foreach (var (id, glyph, name, box) in new[]
            {
                ("media", "\uE8D6", Lang.T("يشتغل الحين"), _mediaBox), ("sound", "\uE767", Lang.T("الصوت"), _soundBox),
                ("prayer", "\uE787", Lang.T("الصلاة والتقويم"), _prayerBox), ("device", "\uE7F8", Lang.T("الجهاز"), _deviceBox),
                ("tray", "\uF0E2", Lang.T("الساعة والأيقونات"), _trayBox), ("tools", "\uE8F1", Lang.T("الرف والحافظة والملاحظة"), _toolsBox),
                ("download", "\uE896", Lang.T("تحميل المقاطع"), _downloadBox),
                ("discord", "", Lang.T("الدسكورد"), _discordBox),
            })
            {
                var tab = new Border
                {
                    Width = 36, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(2, 0, 2, 0), Cursor = Cursors.Hand, ToolTip = name,
                    Background = Brushes.Transparent, Tag = id,
                    Child = glyph.Length > 0
                        ? new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                        : DiscordTabIcon(),
                };
                var b = box;
                string i = id;
                tab.MouseLeftButtonUp += (_, e) => { e.Handled = true; Choose(i, b); };
                _tabs.Children.Add(tab);
                _boxes[id] = box;
            }
            _sound = new IslandSound(_soundBox, ui);
            BuildMedia();
            BuildPrayer();
            BuildDevice();
            ReadBatteries();
            BuildTrayBox();
            BuildTools();
            BuildDownloads();
            IslandDownloads.Changed += OnDownloadsChanged;
            IslandShelf.Changed += OnToolsChanged;
            IslandClipboard.Changed += OnToolsChanged;
            BuildDiscord();
            // What's playing first when something plays; otherwise the one chosen last.
            bool inRoom = DiscordBridge.Connected && DiscordBridge.Now?.Voice != null;
            string first = inRoom ? "discord" : _media.Title.Length > 0 && _media.Playing ? "media" : _chosen.Length > 0 ? _chosen : "media";
            Choose(first, _boxes[first]);
        }

        private readonly Dictionary<string, Border> _boxes = new();

        /// <summary>Discord's logo (its mascot's face), drawn in the island's own color, about this wide.</summary>
        private static readonly Geometry DiscordShape = FrozenShape("F1 M 107.7 8.07 A 105.15 105.15 0 0 0 81.47 0 a 72.06 72.06 0 0 0 -3.36 6.83 A 97.68 97.68 0 0 0 49 6.83 72.37 72.37 0 0 0 45.64 0 105.89 105.89 0 0 0 19.39 8.09 C 2.79 32.65 -1.71 56.6 0.54 80.21 h 0 A 105.73 105.73 0 0 0 32.71 96.36 77.7 77.7 0 0 0 39.6 85.25 a 68.42 68.42 0 0 1 -10.85 -5.18 c 0.91 -0.66 1.8 -1.34 2.66 -2 a 75.57 75.57 0 0 0 64.32 0 c 0.87 0.71 1.76 1.39 2.66 2 a 68.68 68.68 0 0 1 -10.87 5.19 77 77 0 0 0 6.89 11.1 A 105.25 105.25 0 0 0 126.6 80.22 h 0 C 129.24 52.84 122.09 29.11 107.7 8.07 Z M 42.45 65.69 C 36.18 65.69 31 60 31 53 s 5 -12.74 11.43 -12.74 S 54 46 53.89 53 48.84 65.69 42.45 65.69 Z m 42.24 0 C 78.41 65.69 73.25 60 73.25 53 s 5 -12.74 11.44 -12.74 S 96.23 46 96.12 53 91.08 65.69 84.69 65.69 Z");
        private static Geometry FrozenShape(string data) { var g = Geometry.Parse(data); g.Freeze(); return g; }

        private FrameworkElement DiscordTabIcon()
        {
            var g = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(DiscordLogo(15, Text));
            _discordBadge = Badge(DiscordBridge.Unread);
            _discordBadge.Margin = new Thickness(0, -7, -11, 0);
            _discordBadge.MinWidth = 14; _discordBadge.Height = 14;
            g.Children.Add(_discordBadge);
            return g;
        }

        public static FrameworkElement DiscordLogo(double width, Brush color) => new System.Windows.Shapes.Path
        {
            Data = DiscordShape, Fill = color, Stretch = Stretch.Uniform, Width = width, Height = width * 96.36 / 127.14,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        private void Choose(string id, Border box)
        {
            _chosen = id;
            _page.Content = box;
            // The light slides to the chosen icon (each icon takes 36 + 2 + 2).
            int index = 0;
            for (int n = 0; n < _tabs.Children.Count; n++) if ((string)((Border)_tabs.Children[n]).Tag == id) index = n;
            var move = (TranslateTransform)_highlight.RenderTransform;
            double x = index * 40 + 2;
            if (!_highlightPlaced) { move.X = x; _highlightPlaced = true; }
            else move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            foreach (Border tab in _tabs.Children)
                if (tab.Child is FrameworkElement g) g.Opacity = (string)tab.Tag == id ? 1 : 0.6;
            if (id == "media") _mediaBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ShowPosition));
            Resized?.Invoke();
            TabChanged?.Invoke();
        }

        /// <summary>How tall it is at this width (DIP).</summary>
        public double HeightFor(double width)
        {
            Root.Measure(new Size(width, double.PositiveInfinity));
            return Root.DesiredSize.Height;
        }

        private static Border Tile() => new() { Padding = new Thickness(4, 0, 4, 0), Background = Brushes.Transparent };

        private static TextBlock T(string s, Brush fg, double size = 12.5, bool bold = false) => new()
        {
            Text = s, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = TrExtension.Flow,
        };

        public void MediaChanged() => BuildMedia();

        /// <summary>Each second: the song's place, the prayer countdown, the PC's use.</summary>
        public void Second()
        {
            if (_gone) return;
            ShowPosition();
            if (_prayerCount != null)
            {
                var left = _prayerAt - PrayerWidget.CityNow(City);
                if (left <= TimeSpan.Zero) BuildPrayer(); else _prayerCount.Text = PrayerWidget.Countdown(left);
            }
            ShowUsage();
            ShowClock();
            ShowAlarmTimes();
            if (DateTime.Now.Second == 0) _ = IslandWeather.RefreshAsync(City);   // (once a minute it looks; it asks again after 30 minutes)
        }

        // ---- What's playing ----------------------------------------------------------------------------

        private Border? _bar, _barFill;
        private TextBlock? _pos, _len;

        private void BuildMedia()
        {
            _bar = _barFill = null; _pos = _len = null;
            if (_media.Title.Length == 0)
            {
                var none = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 12) };
                none.Children.Add(new TextBlock { Text = "\uE8D6", FontFamily = WidgetBits.Icons, FontSize = 16, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                none.Children.Add(T(Lang.T("ما فيه شي يشتغل"), Soft));
                _mediaBox.Child = none;
                Resized?.Invoke();
                return;
            }
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight };

            // The record turning (its picture in the middle), the title, who, and the app playing it.
            var top = new DockPanel();
            var disc = Vinyl(_media.Cover, 96);
            disc.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(disc, Dock.Left);
            top.Children.Add(disc);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = T(_media.Title, Text, 15, bold: true);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(title);
            if (_media.Artist.Length > 0) { var a = T(_media.Artist, Soft, 12.5); a.Margin = new Thickness(0, 3, 0, 0); a.TextTrimming = TextTrimming.CharacterEllipsis; words.Children.Add(a); }
            string app = AppName(_media.App);
            if (app.Length > 0)
            {
                var from = T(app, Soft, 11);
                from.Opacity = 0.75;
                from.Margin = new Thickness(0, 8, 0, 0);
                words.Children.Add(from);
            }
            top.Children.Add(words);
            stack.Children.Add(top);
            Spin(_media.Playing);

            // Where it is: the time so far, the line (a click goes there), the length, in one row.
            if (_media.Length > TimeSpan.Zero)
            {
                var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _pos = T("", Soft, 11);
                _pos.FlowDirection = FlowDirection.LeftToRight;
                _pos.MinWidth = 34;
                row.Children.Add(_pos);
                _bar = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Track, VerticalAlignment = VerticalAlignment.Center };
                _barFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Text, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                _bar.Child = _barFill;
                var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(0, 6, 0, 6), Child = _bar, Margin = new Thickness(8, 0, 8, 0), Cursor = _media.CanSeek ? Cursors.Hand : null };
                if (_media.CanSeek)
                    hit.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        double f = Math.Clamp(e.GetPosition(_bar).X / Math.Max(1, _bar.ActualWidth), 0, 1);
                        _media.Seek(TimeSpan.FromTicks((long)(_media.Length.Ticks * f)));
                    };
                Grid.SetColumn(hit, 1);
                row.Children.Add(hit);
                _len = T("", Soft, 11);
                _len.FlowDirection = FlowDirection.LeftToRight;
                _len.MinWidth = 34;
                _len.TextAlignment = TextAlignment.Right;
                Grid.SetColumn(_len, 2);
                row.Children.Add(_len);
                stack.Children.Add(row);
            }

            // The buttons: shuffle, previous, play / pause, next, repeat.
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            if (_media.Shuffle is bool shuffle) buttons.Children.Add(Dim(WidgetBits.Button("\uE8B1", 28, shuffle ? Accent : Text, _media.ToggleShuffle, () => false), shuffle));
            buttons.Children.Add(WidgetBits.Button("\uE892", 32, Text, _media.Previous, () => false));
            buttons.Children.Add(WidgetBits.Button(_media.Playing ? "\uE769" : "\uE768", 36, Text, _media.PlayPause, () => false));
            buttons.Children.Add(WidgetBits.Button("\uE893", 32, Text, _media.Next, () => false));
            if (_media.Repeat is int repeat) buttons.Children.Add(Dim(WidgetBits.Button(repeat == 1 ? "\uE8ED" : "\uE8EE", 28, repeat != 0 ? Accent : Text, _media.NextRepeat, () => false), repeat != 0));
            stack.Children.Add(buttons);
            _mediaBox.Child = stack;
            _mediaBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ShowPosition));
            Resized?.Invoke();
        }

        // ---- The record ------------------------------------------------------------------------------------

        /// <summary>One turning for every record shown (the small island's and this one): they turn together, and a new one picks up where it was.</summary>
        public static readonly RotateTransform DiscTurn = new();
        private static bool _turning;

        /// <summary>Turning while it plays (one turn in 8 s); paused, it stops where it is.</summary>
        public static void Spin(bool playing)
        {
            if (playing == _turning) return;
            _turning = playing;
            double at = DiscTurn.Angle % 360;
            DiscTurn.BeginAnimation(RotateTransform.AngleProperty, null);
            DiscTurn.Angle = at;
            if (playing && SystemParameters.ClientAreaAnimation)
                DiscTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(at, at + 360, TimeSpan.FromSeconds(8)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        private static readonly Brush VinylBlack = Frozen(new RadialGradientBrush(Color.FromRgb(0x1C, 0x1C, 0x1F), Color.FromRgb(0x08, 0x08, 0x0A)));
        private static readonly Pen Groove = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)), 0.6));
        private static Pen Frozen(Pen p) { p.Freeze(); return p; }
        private static readonly Brush Shine = Frozen(new LinearGradientBrush(
            new GradientStopCollection { new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.3), new(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 0.5), new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.7) },
            new Point(0, 0), new Point(1, 1)));

        /// <summary>
        /// A record: black with fine grooves, the song's picture as its round label, the hole in the middle; it
        /// turns (<see cref="DiscTurn"/>) while the light on it stays still, as on a real one.
        /// </summary>
        public static FrameworkElement Vinyl(ImageSource? cover, double size)
        {
            var turning = new Grid { Width = size, Height = size, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = DiscTurn };
            turning.Children.Add(new System.Windows.Shapes.Ellipse { Fill = VinylBlack });
            if (size >= 40)
                for (double r = 0.62; r < 0.97; r += 0.07)
                    turning.Children.Add(new System.Windows.Shapes.Ellipse { Width = size * r, Height = size * r, Stroke = Groove.Brush, StrokeThickness = Groove.Thickness, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            double label = size * (size >= 40 ? 0.5 : 0.62);
            turning.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = label, Height = label, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Fill = cover != null ? new ImageBrush(cover) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x40)),
            });
            double hole = Math.Max(2.5, size * 0.06);
            turning.Children.Add(new System.Windows.Shapes.Ellipse { Width = hole, Height = hole, Fill = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var still = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            still.Children.Add(turning);
            if (size >= 40) still.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Shine, IsHitTestVisible = false });
            return still;
        }

        /// <summary>The app's name from Windows' id for it ("Spotify.exe" → Spotify, a Store app's id → its name part).</summary>
        private static string AppName(string id)
        {
            if (id.Length == 0) return "";
            string name = id;
            int bang = name.IndexOf('!');
            if (bang >= 0) name = name[(bang + 1)..];
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            int dot = name.LastIndexOf('.');
            if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
            if (name.Length > 0 && name.All(char.IsLetterOrDigit) && name.Length >= 12 && name.All(c => char.IsDigit(c) || (c >= 'A' && c <= 'F'))) return "";   // a hash (Firefox's): no name
            return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : "";
        }

        private static FrameworkElement Dim(FrameworkElement e, bool on) { e.Opacity = on ? 1 : 0.6; return e; }

        private void ShowPosition()
        {
            if (_bar == null || _barFill == null || _media.Length <= TimeSpan.Zero) return;
            var p = _media.PositionNow;
            _barFill.Width = _bar.ActualWidth * Math.Clamp(p.TotalSeconds / _media.Length.TotalSeconds, 0, 1);
            if (_pos != null) _pos.Text = Time(p);
            if (_len != null) _len.Text = Time(_media.Length);
        }

        private static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        // ---- Prayer and calendar ------------------------------------------------------------------------

        private TextBlock? _prayerCount;
        private DateTime _prayerAt;
        private static PrayerWidget.City City => PrayerWidget.Cities.FirstOrDefault(c => c.Name == IslandPrefs.City) ?? PrayerWidget.Cities[0];

        private void BuildPrayer()
        {
            var city = City;
            var now = PrayerWidget.CityNow(city);
            var times = PrayerWidget.Times(city, now.Date);
            int next = PrayerWidget.Five.FirstOrDefault(i => times[i] > now, -1);
            _prayerAt = next >= 0 ? times[next] : PrayerWidget.Times(city, now.Date.AddDays(1))[0];
            if (next < 0) next = 0;

            // The next prayer and the time left on one side; the day's five under it, the next one lit.
            var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
            var head = new DockPanel();
            var sign = new Viewbox { Width = 26, Height = 26, Child = PrayerWidget.Sign(next), Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(sign, Dock.Left);
            head.Children.Add(sign);
            _prayerCount = T(PrayerWidget.Countdown(_prayerAt - now), Text, 19, bold: true);
            _prayerCount.FlowDirection = FlowDirection.LeftToRight;
            System.Windows.Documents.Typography.SetNumeralAlignment(_prayerCount, FontNumeralAlignment.Tabular);
            DockPanel.SetDock(_prayerCount, Dock.Right);
            head.Children.Add(_prayerCount);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(T(Lang.F("صلاة {0} بعد", Lang.T(PrayerWidget.Names[next])), Text, 13, bold: true));
            words.Children.Add(T(city.Name + " · " + CalText.Date(DateTime.Today, hijri: true, indic: false), Soft, 11.5));
            head.Children.Add(words);
            stack.Children.Add(head);

            var five = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 5, Margin = new Thickness(0, 10, 0, 0) };
            foreach (int i in PrayerWidget.Five)
            {
                bool on = i == next;
                var cell = new Border { CornerRadius = new CornerRadius(10), Background = on ? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent, Padding = new Thickness(0, 5, 0, 5), Margin = new Thickness(2, 0, 2, 0) };
                var c = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var n = T(Lang.T(PrayerWidget.Names[i]), on ? Text : Soft, 11.5, bold: on);
                n.HorizontalAlignment = HorizontalAlignment.Center;
                c.Children.Add(n);
                var t = T(times[i].ToString("h:mm", CultureInfo.InvariantCulture), on ? Text : Soft, 12, bold: on);
                t.FlowDirection = FlowDirection.LeftToRight;
                t.HorizontalAlignment = HorizontalAlignment.Center;
                c.Children.Add(t);
                cell.Child = c;
                five.Children.Add(cell);
            }
            stack.Children.Add(five);

            var appointment = Appointments.Upcoming(1).FirstOrDefault();
            if (appointment != null)
            {
                var a = T("•  " + appointment.Title + "  ·  " + CalText.Date(appointment.Date, false, false), Soft, 11.5);
                a.Margin = new Thickness(2, 10, 0, 0);
                stack.Children.Add(a);
            }
            var area = new Border { Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand };
            area.MouseLeftButtonUp += (_, e) => { e.Handled = true; CalendarWindow.Open(false); };
            _prayerBox.Child = area;
            Resized?.Invoke();
        }

        // ---- The PC: in IslandDevice.cs ----------------------------------------------------------------------

        // ---- Discord: the voice room (through Wibn's Vencord plugin) ----------------------------------------

        private static readonly Dictionary<string, Task<ImageSource?>> AvatarCache = new();
        private static readonly System.Net.Http.HttpClient AvatarHttp = MakeAvatarHttp();
        private static readonly Brush Talking = Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0xA5, 0x5C)));
        private static readonly Brush Danger = Frozen(new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45)));
        private TextBox? _message;

        public void DiscordChanged()
        {
            if (_bellOpen) return;   // the messages to you stay as they are (a reply may be being written)
            // Not while typing: making the box again would lose what's written.
            if (_message != null && _message.IsKeyboardFocused) { UpdateRoomOnly(); FillChat(); return; }
            if (_picking && DiscordBridge.Now?.Voice != null) return;   // the picker stays as it is while people talk
            BuildDiscord();
        }

        /// <summary>A new message to you came: the bell (or the list, if it's open) shows it.</summary>
        public void NoticesChanged()
        {
            UpdateBadges();
            if (_bellOpen) BuildBell();
            else if (_message == null || !_message.IsKeyboardFocused) BuildDiscord();
        }

        private bool _bellOpen;

        /// <summary>The messages to you since Wibn started, newest first, each with its reply box.</summary>
        private void BuildBell()
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10), FlowDirection = FlowDirection.LeftToRight };
            var back = RoundButton("\uE72B", Lang.T("رجوع"), false, Danger, () => { _bellOpen = false; BuildDiscord(); }, size: 30);
            back.Margin = new Thickness(0);
            DockPanel.SetDock(back, Dock.Left);
            head.Children.Add(back);
            if (DiscordBridge.Unread > 0)
            {
                // Read all: the red numbers go.
                var all = new Border
                {
                    CornerRadius = new CornerRadius(13), Padding = new Thickness(12, 5, 12, 5), Background = Card, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                    Child = T(Lang.T("قراءة الكل"), Accent, 12, bold: true),
                };
                all.MouseLeftButtonUp += (_, e) => { e.Handled = true; DiscordBridge.ReadAll(); };
                DockPanel.SetDock(all, Dock.Right);
                head.Children.Add(all);
            }
            var title = T(Lang.T("الإشعارات"), Text, 14, bold: true);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new Thickness(10, 0, 0, 0);
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(title);
            var count = Badge(DiscordBridge.Unread);
            count.HorizontalAlignment = HorizontalAlignment.Left;
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(count);
            head.Children.Add(titleRow);
            stack.Children.Add(head);
            if (DiscordBridge.Notices.Count == 0)
            {
                var none = T(Lang.T("ما فيه إشعارات للحين"), Soft, 12);
                none.HorizontalAlignment = HorizontalAlignment.Center;
                none.Margin = new Thickness(0, 6, 0, 12);
                stack.Children.Add(none);
            }
            else
            {
                var list = new StackPanel();
                foreach (var n in DiscordBridge.Notices)
                {
                    var notice = n;
                    // Replied to: "sent" a moment, then away from the bell.
                    var card = NoticeCard(n, _allowTyping, () =>
                    {
                        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                        t.Tick += (_, _) => { t.Stop(); DiscordBridge.Remove(notice); };
                        t.Start();
                    }, () => Resized?.Invoke(), null);
                    // Not read yet: a little brighter, with a blue edge.
                    list.Children.Add(new Border
                    {
                        Child = card, Background = n.Read ? Card : Unread, BorderBrush = n.Read ? Brushes.Transparent : Accent, BorderThickness = new Thickness(n.Read ? 0 : 1),
                        CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8),
                    });
                }
                stack.Children.Add(new ScrollViewer
                {
                    Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
                });
            }
            _discordBox.Child = stack;
            Resized?.Invoke();
        }

        private static readonly Brush Unread = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush BadgeRed = Frozen(new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45)));

        /// <summary>The red number (top right of a bell): how many aren't read. None: hidden.</summary>
        public static Border Badge(int count) => new()
        {
            MinWidth = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = BadgeRed, Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -5, 0),
            IsHitTestVisible = false, Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture), Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

        /// <summary>A bell with its red number.</summary>
        public static FrameworkElement BellIcon(double size, int count, Brush color)
        {
            var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(new TextBlock { Text = "\uEA8F", FontFamily = WidgetBits.Icons, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2, 2, 0) });
            var b = Badge(count);
            b.Margin = new Thickness(0, -5, -8, 0);
            g.Children.Add(b);
            return g;
        }

        /// <summary>A round button with the bell in it and its red number (the small island's).</summary>
        public static FrameworkElement RoundBell(double size, int count)
        {
            var circle = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uEA8F", FontFamily = WidgetBits.Icons, FontSize = size * 0.46, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var b = Badge(count);
            b.Margin = new Thickness(0, -4, -5, 0);
            b.MinWidth = 14; b.Height = 14;
            return new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { circle, b } };
        }

        /// <summary>The Discord tab, with its list of messages to you open.</summary>
        public void ShowBell()
        {
            _bellOpen = true;
            if (_boxes.TryGetValue("discord", out var box)) Choose("discord", box);
            BuildDiscord();
        }

        private Border? _discordBadge;

        /// <summary>The red numbers again (some were read, or a new one came).</summary>
        public void UpdateBadges()
        {
            int n = DiscordBridge.Unread;
            if (_discordBadge != null)
            {
                _discordBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
                ((TextBlock)_discordBadge.Child).Text = n > 99 ? "99+" : n.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The apps whose icons were clicked in the island since it opened (their windows don't close it).</summary>
        public static readonly HashSet<uint> TrayApps = new();

        private static bool Arabic(string s) => s.Any(c => c >= '\u0600' && c <= '\u06FF');

        /// <summary>
        /// A message to you: their picture and name, where (the server and channel, or a DM), what they wrote, and a
        /// bar to reply. Pressed, the bar becomes a box to write in (the island takes the keyboard while you write);
        /// Enter sends it as a reply to that message, Esc leaves it.
        /// </summary>
        public static FrameworkElement NoticeCard(DiscordBridge.Notice n, Action<bool> allowTyping, Action? replied, Action? resized, Action? dismissed, Action<bool>? watching = null)
        {
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight };
            var top = new DockPanel();
            var pic = Avatar(n.Avatar, 32, false, 0);
            pic.Margin = new Thickness(0, 0, 10, 0);
            pic.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(pic, Dock.Left);
            top.Children.Add(pic);
            var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new DockPanel();
            // Ignore it: away from the island (and from the bell).
            if (dismissed != null)
            {
                var ignore = RoundButton("\uE711", Lang.T("تجاهل"), false, Danger, dismissed, size: 22);
                ignore.Margin = new Thickness(8, 0, 0, 0);
                ignore.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(ignore, Dock.Right);
                nameRow.Children.Add(ignore);
            }
            var time = T(DateTimeOffset.FromUnixTimeMilliseconds(n.Time).LocalDateTime.ToString("h:mm", CultureInfo.InvariantCulture), Soft, 11);
            DockPanel.SetDock(time, Dock.Right);
            nameRow.Children.Add(time);
            var name = T(n.Name, Text, 13, bold: true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            nameRow.Children.Add(name);
            who.Children.Add(nameRow);
            var where = T(n.Where.Length > 0 ? n.Where : Lang.T("رسالة خاصة"), Soft, 11);
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            who.Children.Add(where);
            top.Children.Add(who);
            stack.Children.Add(top);

            if (n.Text.Trim().Length > 0)
            {
                var words = T("", Text, 12.5);
                DiscordMedia.Fill(words, n.Text);   // with its emojis as pictures
                words.TextWrapping = TextWrapping.Wrap;
                words.TextTrimming = TextTrimming.CharacterEllipsis;
                words.MaxHeight = 80;   // about three lines (or a row of big emojis)
                words.Margin = new Thickness(42, 4, 0, 0);
                if (Arabic(n.Text)) { words.FlowDirection = FlowDirection.RightToLeft; words.TextAlignment = TextAlignment.Left; }
                stack.Children.Add(words);
            }
            // Its pictures, GIFs, videos and stickers.
            if (n.Media.Count > 0)
            {
                // One: up to 256 × 200. More: two a row, smaller.
                bool many = n.Media.Count > 1;
                var grid = new WrapPanel { Margin = new Thickness(42, 2, 0, 0), Width = 262, HorizontalAlignment = HorizontalAlignment.Left };
                foreach (var m in n.Media.Take(4))
                {
                    var media = DiscordMedia.Build(m, many ? 126 : 256, many ? 126 : 200, watching);
                    media.Margin = new Thickness(0, 6, 6, 0);
                    grid.Children.Add(media);
                }
                stack.Children.Add(grid);
            }

            // The reply: a bar, then a box to write in.
            var holder = new Border { Height = 34, CornerRadius = new CornerRadius(17), Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), Margin = new Thickness(0, 10, 0, 0), Cursor = Cursors.IBeam };
            var hint = T(Lang.F("رد على {0}…", n.Name), Soft, 12);
            hint.IsHitTestVisible = false;
            hint.Margin = new Thickness(14, 0, 14, 0);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.FlowDirection = TrExtension.Flow;
            var box = new TextBox
            {
                Background = Brushes.Transparent, Foreground = Text, CaretBrush = Text, BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 4, 0), FontSize = 12.5, FlowDirection = TrExtension.Flow, VerticalContentAlignment = VerticalAlignment.Center,
            };
            box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool sent = false;
            void SendIt()
            {
                if (string.IsNullOrWhiteSpace(box.Text)) return;
                DiscordBridge.Reply(n, box.Text);
                sent = true;
                var done = T("\u2713 " + Lang.T("انرسل الرد"), Talking, 12, bold: true);
                done.VerticalAlignment = VerticalAlignment.Center;
                done.HorizontalAlignment = HorizontalAlignment.Center;
                holder.Child = done;
                holder.Cursor = null;
                Keyboard.ClearFocus();
                allowTyping(false);
                replied?.Invoke();
            }
            var send = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 3, 0), Cursor = Cursors.Hand, ToolTip = Lang.T("أرسل"),
                Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uE724", FontFamily = WidgetBits.Icons, FontSize = 12.5, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            send.MouseLeftButtonUp += (_, e) => { e.Handled = true; SendIt(); };
            box.PreviewMouseLeftButtonDown += (_, _) => { if (!box.IsKeyboardFocused && !sent) { allowTyping(true); box.Focus(); } };
            box.LostKeyboardFocus += (_, _) => { if (!sent) allowTyping(false); };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; SendIt(); }
                else if (e.Key == Key.Escape) { e.Handled = true; box.Text = ""; Keyboard.ClearFocus(); allowTyping(false); }
            };
            var field = new DockPanel { FlowDirection = FlowDirection.LeftToRight };
            DockPanel.SetDock(send, Dock.Right);
            field.Children.Add(send);
            field.Children.Add(new Grid { Children = { box, hint } });
            holder.Child = field;
            stack.Children.Add(holder);
            return stack;
        }

        private WrapPanel? _people;
        private StackPanel? _chat;
        private ScrollViewer? _chatView;

        private void ShowChat(bool on)
        {
            if (_chatView == null) return;
            if (on) { DiscordBridge.LoadChat(); FillChat(); }
            _chatView.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Resized?.Invoke();
            if (on) _chatView.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => _chatView.ScrollToBottom()));
        }

        /// <summary>The room's last messages: picture, name, words (each in its own language's direction), newest at the bottom.</summary>
        private void FillChat()
        {
            if (_chat == null) return;
            _chat.Children.Clear();
            var list = DiscordBridge.Now?.Chat ?? new List<DiscordBridge.ChatMessage>();
            if (list.Count == 0)
            {
                var none = T(Lang.T("ما فيه رسايل في شات الروم"), Soft, 11.5);
                none.HorizontalAlignment = HorizontalAlignment.Center;
                none.Margin = new Thickness(0, 4, 0, 4);
                _chat.Children.Add(none);
                return;
            }
            foreach (var m in list)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8), FlowDirection = FlowDirection.LeftToRight };
                var pic = Avatar(m.Avatar, 26, false, 0);
                pic.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(pic, Dock.Left);
                row.Children.Add(pic);
                var body = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
                var when = m.Time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)m.Time).LocalDateTime.ToString("h:mm", CultureInfo.InvariantCulture) : "";
                var head = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                head.Inlines.Add(new System.Windows.Documents.Run(m.Name) { Foreground = Text, FontWeight = FontWeights.SemiBold });
                head.Inlines.Add(new System.Windows.Documents.Run("  " + when) { Foreground = Soft, FontSize = 10 });
                body.Children.Add(head);
                bool arabic = false;
                foreach (char ch in m.Text) { if (char.IsLetter(ch)) { arabic = ch >= 0x0600 && ch <= 0x06FF; break; } }
                body.Children.Add(new TextBlock
                {
                    Text = m.Text.Length > 0 ? m.Text : "…", Foreground = Text, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    // Arabic reads right to left, but sits at the left like the rest (Right in a right-to-left block is the left side).
                    FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, TextAlignment = arabic ? TextAlignment.Right : TextAlignment.Left,
                });
                row.Children.Add(body);
                _chat.Children.Add(row);
            }
            _chatView?.ScrollToBottom();
            if (_chatView?.Visibility == Visibility.Visible) Resized?.Invoke();
        }
        private void UpdateRoomOnly() { if (_people != null) FillPeople(_people, DiscordBridge.Now); }

        private static System.Net.Http.HttpClient MakeAvatarHttp()
        {
            var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Wibn");
            return http;
        }

        /// <summary>A Discord avatar's picture: fetched once, then kept. Fetched by Wibn itself, not by BitmapImage's own
        /// downloader (WPF's old HttpWebRequest): that one waited 100 s and gave up ("The operation has timed out") on
        /// an avatar that Discord's picture server gives at once, so it stayed the empty circle.</summary>
        public static Task<ImageSource?> AvatarImage(string url)
        {
            if (url.Length == 0) return Task.FromResult<ImageSource?>(null);
            if (AvatarCache.TryGetValue(url, out var known)) return known;
            var task = FetchAvatar(url);
            AvatarCache[url] = task;
            return task;
        }

        private static async Task<ImageSource?> FetchAvatar(string url)
        {
            // Discord gives its pictures as WebP, which Windows can't read without an extra codec: asked as PNG.
            string asked = System.Text.RegularExpressions.Regex.Replace(url, @"\.webp(?=\?|$)", ".png", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                             .Replace("format=webp", "format=png", StringComparison.OrdinalIgnoreCase);
            try
            {
                using var response = await AvatarHttp.GetAsync(asked);
                if (!response.IsSuccessStatusCode) throw new Exception($"Discord answered {(int)response.StatusCode} {response.ReasonPhrase}");
                byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                var b = new BitmapImage();
                b.BeginInit();
                b.StreamSource = new MemoryStream(bytes);
                b.DecodePixelWidth = 96;
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception ex)
            {
                // Not kept as a failure: asked again the next time the avatar is drawn (no internet for a moment).
                AvatarCache.Remove(url);
                CrashLog.Write("discord avatar " + asked, ex);
                return null;
            }
        }

        /// <summary>A round picture (Discord's avatar), with a green ring while the person talks.</summary>
        public static FrameworkElement Avatar(string url, double size, bool speaking, double ring = 2.5)
        {
            var circle = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Margin = new Thickness(2, 0, 2, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderBrush = speaking ? Talking : Brushes.Transparent, BorderThickness = new Thickness(ring), VerticalAlignment = VerticalAlignment.Center,
            };
            var picture = AvatarImage(url);
            void Put(ImageSource? img)
            {
                if (img != null) circle.Child = new Border { CornerRadius = new CornerRadius(size / 2), Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill } };
            }
            if (picture.IsCompleted) Put(picture.Result);
            else _ = ((Func<Task>)(async () => Put(await picture)))();   // (back on the UI thread: it was asked from it)
            if (speaking) circle.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0x3B, 0xA5, 0x5C), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 };
            return circle;
        }

        private static readonly Brush Card = Frozen(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush Line = Frozen(new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)));

        /// <summary>The others in the room (you're in the bar under them), lit while they talk.</summary>
        private void FillPeople(WrapPanel panel, DiscordBridge.State? st)
        {
            panel.Children.Clear();
            if (st == null) return;
            var others = st.Members.Where(m => st.Me == null || m.Id != st.Me.Id).ToList();
            if (others.Count == 0)
            {
                var alone = T(Lang.T("أنت لحالك في الروم"), Soft, 12);
                alone.Margin = new Thickness(0, 8, 0, 8);
                panel.Children.Add(alone);
                return;
            }
            // Big pictures, no names (they show under the mouse), lit and a little bigger while they talk.
            foreach (var m in others)
            {
                var pic = new Grid { Width = 58, Height = 58, Margin = new Thickness(6, 2, 6, 6), ToolTip = m.Name + (m.User.Length > 0 ? "  @" + m.User : "") };
                var face = Avatar(m.Avatar, 54, m.Speaking, 3);
                face.HorizontalAlignment = HorizontalAlignment.Center;
                if (m.Speaking) { face.RenderTransformOrigin = new Point(0.5, 0.5); face.RenderTransform = new ScaleTransform(1.06, 1.06); }
                pic.Children.Add(face);
                if (m.Muted || m.Deafened)
                    pic.Children.Add(new Border
                    {
                        Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Danger, BorderBrush = WidgetTheme.Background, BorderThickness = new Thickness(2),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                        Child = new TextBlock { Text = m.Deafened ? "\uE7F6" : "\uE74F", FontFamily = WidgetBits.Icons, FontSize = 8.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    });
                // Right-click: what Discord's own right-click on them does (their sound for you; and, if you may,
                // muting or deafening them for everyone, or taking them out of the room), and a message to them.
                var member = m;
                pic.Background = Brushes.Transparent;
                pic.MouseRightButtonUp += (_, e) => { e.Handled = true; PersonMenu(member, pic); };
                panel.Children.Add(pic);
            }
        }

        /// <summary>
        /// Right-click on someone in the voice room (the big pictures here, or the small ones on the small island):
        /// what Discord's own right-click on them does. Their volume for you, muting them or their soundboard for you;
        /// and, only if you're allowed to in that server, muting or deafening them for everyone or taking them out of
        /// the room (not shown at all otherwise). And a message to them.
        /// </summary>
        public static void PersonMenu(DiscordBridge.Member m, FrameworkElement at)
        {
            var menu = new ContextMenu { PlacementTarget = at };
            var title = new MenuItem { Header = m.Name, IsEnabled = false };
            menu.Items.Add(title);

            // Their volume, for you (0–200%, as in Discord), live as the slider moves.
            var slider = new PillSlider(Track, Brushes.White, Brushes.White) { Width = 150, Value = Math.Clamp(m.Volume, 0, 200) / 2.0, VerticalAlignment = VerticalAlignment.Center };
            var percent = T(m.Volume + "%", Soft, 11.5);
            percent.MinWidth = 38;
            percent.Margin = new Thickness(8, 0, 0, 0);
            percent.VerticalAlignment = VerticalAlignment.Center;
            slider.Moved += () =>
            {
                int v = (int)Math.Round(slider.Value * 2);
                percent.Text = v + "%";
                DiscordBridge.Volume(m.Id, v);
            };
            var volumeRow = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 4, 0, 4) };
            volumeRow.Children.Add(new TextBlock { Text = "\uE767", FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            volumeRow.Children.Add(slider);
            volumeRow.Children.Add(percent);
            volumeRow.ToolTip = Lang.T("صوته عندك بس");
            menu.Items.Add(new MenuItem { Header = volumeRow, StaysOpenOnClick = true, Tag = "element" });   // (a row of its own in the menu)

            // Options as Discord shows them: the words, and a square at the end, ticked when on. A click ticks or
            // unticks it and the menu stays open.
            var local = new MenuItem { Header = Lang.T("ميوت عندي"), IsCheckable = true, IsChecked = m.LocalMuted, StaysOpenOnClick = true, Tag = "box", ToolTip = Lang.T("ما تسمعه أنت بس، والباقين يسمعونه") };
            local.Click += (_, _) => DiscordBridge.LocalMute(m.Id);
            menu.Items.Add(local);
            var board = new MenuItem { Header = Lang.T("ميوت الساوند بورد"), IsCheckable = true, IsChecked = m.SoundboardMuted, StaysOpenOnClick = true, Tag = "box", ToolTip = Lang.T("ما تسمع أصوات الساوند بورد اللي يشغّلها (عندك بس)") };
            board.Click += (_, _) => DiscordBridge.SoundboardMute(m.Id);
            menu.Items.Add(board);

            if (m.CanMute || m.CanDeafen || m.CanMove)
            {
                menu.Items.Add(new Separator());
                if (m.CanMute)
                {
                    var mute = new MenuItem { Header = Lang.T("ميوت للكل"), IsCheckable = true, IsChecked = m.ServerMuted, StaysOpenOnClick = true, Tag = "box", ToolTip = Lang.T("ما أحد بالروم يسمعه (صلاحية السيرفر)") };
                    mute.Click += (_, _) => DiscordBridge.ServerMute(m.Id, mute.IsChecked);   // (ticked or not, after the click)
                    menu.Items.Add(mute);
                }
                if (m.CanDeafen)
                {
                    var deaf = new MenuItem { Header = Lang.T("ديفن للكل"), IsCheckable = true, IsChecked = m.ServerDeafened, StaysOpenOnClick = true, Tag = "box", ToolTip = Lang.T("ما يسمع أحد بالروم (صلاحية السيرفر)") };
                    deaf.Click += (_, _) => DiscordBridge.ServerDeafen(m.Id, deaf.IsChecked);
                    menu.Items.Add(deaf);
                }
                if (m.CanMove)
                {
                    var kick = new MenuItem { Header = Lang.T("طلّعه من الروم") };
                    kick.Click += (_, _) => DiscordBridge.Disconnect(m.Id);
                    menu.Items.Add(kick);
                }
            }
            menu.Items.Add(new Separator());
            var dm = new MenuItem { Header = Lang.T("رسالة خاصة"), ToolTip = Lang.T("تنفتح المحادثة معه في الدسكورد") };
            dm.Click += (_, _) => DiscordBridge.OpenDm(m.Id);
            menu.Items.Add(dm);
            GlassMenu.OpenMenu(menu);   // in Wibn's own menu (its look, the square options, the slider)
        }

        /// <summary>A round button: soft when off; on (muted, deafened), its color.</summary>
        private static Border RoundButton(string glyph, string tip, bool on, Brush onColor, Action click, Brush? iconColor = null, double size = 44)
        {
            var b = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Margin = new Thickness(8, 0, 8, 0), Cursor = Cursors.Hand, ToolTip = tip,
                Background = on ? onColor : new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
                Child = new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = size * 0.36, Foreground = iconColor ?? Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var normal = b.Background;
            b.MouseEnter += (_, _) => { if (!on) b.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)); };
            b.MouseLeave += (_, _) => b.Background = normal;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        // ---- Sharing your screen: the picker, here in the island (as Discord's: screens or windows) ---------

        private bool _picking, _pickScreens = true;
        private static readonly Dictionary<string, ImageSource> ThumbCache = new();

        private void OpenPicker()
        {
            _picking = true;
            DiscordBridge.SourcesChanged -= OnSources;
            DiscordBridge.SourcesChanged += OnSources;
            DiscordBridge.AskSources();
            WatchWindows(true);
            BuildDiscord();
        }

        private void ClosePicker()
        {
            _picking = false;
            DiscordBridge.SourcesChanged -= OnSources;
            WatchWindows(false);
            BuildDiscord();
        }

        // While the picker is open: a window minimized or brought back (a minimized one has no picture to share,
        // so Discord leaves it out), and the list is asked for again, the old one staying until the new one comes.
        // Windows tells (a WinEvent hook); half a second after, so the window is drawn again first.
        private IntPtr _windowHook;
        private WinEventProc? _windowProc;
        private DispatcherTimer? _askAgain;

        private void WatchWindows(bool on)
        {
            if (on && _windowHook == IntPtr.Zero)
            {
                _askAgain ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => { _askAgain!.Stop(); if (_picking && !_gone) DiscordBridge.AskSources(keep: true); }, _ui) { IsEnabled = false };
                _windowProc = (_, _, _, idObject, _, _, _) => { if (idObject == 0) { _askAgain.Stop(); _askAgain.Start(); } };
                _windowHook = SetWinEventHook(0x0016 /* MINIMIZESTART */, 0x0017 /* MINIMIZEEND */, IntPtr.Zero, _windowProc, 0, 0, 0 /* OUTOFCONTEXT */);
            }
            else if (!on && _windowHook != IntPtr.Zero)
            {
                UnhookWinEvent(_windowHook);
                _windowHook = IntPtr.Zero;
                _askAgain?.Stop();
            }
        }

        private void OnSources() { if (_picking && !_gone) BuildDiscord(); }

        /// <summary>A picture sent as a data: URL (Discord's thumbnails).</summary>
        private static ImageSource? Thumb(string data)
        {
            if (data.Length == 0) return null;
            if (ThumbCache.TryGetValue(data, out var known)) return known;
            try
            {
                int comma = data.IndexOf(',');
                var bytes = Convert.FromBase64String(comma >= 0 ? data[(comma + 1)..] : data);
                var img = new System.Windows.Media.Imaging.BitmapImage();
                img.BeginInit();
                img.StreamSource = new System.IO.MemoryStream(bytes);
                img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                if (ThumbCache.Count > 60) ThumbCache.Clear();
                ThumbCache[data] = img;
                return img;
            }
            catch { return null; }
        }

        /// <summary>One of Wibn's own windows (its island, widgets, taskbar, the blur behind them): not something to share.</summary>
        private static bool OwnWindow(string name) =>
            name.Length == 0 || name is "Wibn blur" or "Wibn island" or "Wibn widget" or "Wibn taskbar" || name.StartsWith("Wibn glass effect", StringComparison.Ordinal);

        private void BuildPicker()
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
            // Back, and the two kinds: screens or windows.
            // (one over the other: the two kinds in the middle of the whole width, not of what's left beside Back)
            var head = new Grid { Margin = new Thickness(0, 0, 0, 10), FlowDirection = FlowDirection.LeftToRight };
            var back = RoundButton("\uE72B", Lang.T("رجوع"), false, Danger, ClosePicker, size: 30);
            back.Margin = new Thickness(0);
            back.HorizontalAlignment = HorizontalAlignment.Left;
            head.Children.Add(back);
            var kinds = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (screens, name) in new[] { (true, Lang.T("الشاشات")), (false, Lang.T("النوافذ")) })
            {
                bool k = screens;
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand,
                    Background = _pickScreens == k ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                    Child = T(name, _pickScreens == k ? Text : Soft, 12, bold: _pickScreens == k),
                };
                pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; _pickScreens = k; BuildDiscord(); };
                kinds.Children.Add(pill);
            }
            head.Children.Add(kinds);
            stack.Children.Add(head);

            var sources = DiscordBridge.Sources;
            if (sources == null)
            {
                var wait = T(Lang.T("جاري…"), Soft, 12);
                wait.HorizontalAlignment = HorizontalAlignment.Center;
                wait.Margin = new Thickness(0, 20, 0, 24);
                stack.Children.Add(wait);
            }
            else
            {
                var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
                foreach (var src in sources.Where(x => x.Screen == _pickScreens && !OwnWindow(x.Name)))
                {
                    var item = src;
                    var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Margin = new Thickness(3), Cursor = Cursors.Hand, Background = Card, ToolTip = item.Name };
                    var inner = new StackPanel();
                    var pic = new Border { Height = 86, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) };
                    if (Thumb(item.Thumb) is ImageSource img) pic.Background = new ImageBrush(img) { Stretch = Stretch.Uniform };
                    inner.Children.Add(pic);
                    var n = T(item.Name, Text, 11.5);
                    n.Margin = new Thickness(2, 5, 2, 0);
                    inner.Children.Add(n);
                    card.Child = inner;
                    card.MouseEnter += (_, _) => card.Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
                    card.MouseLeave += (_, _) => card.Background = Card;
                    card.MouseLeftButtonUp += (_, e) => { e.Handled = true; DiscordBridge.Stream(item); ClosePicker(); };
                    grid.Children.Add(card);
                }
                if (grid.Children.Count == 0) stack.Children.Add(T(Lang.T("ما فيه شي"), Soft, 12));
                else stack.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            }
            _discordBox.Child = stack;
            Resized?.Invoke();
        }

        private void BuildDiscord()
        {
            _people = null; _message = null; _chat = null; _chatView = null;
            if (_picking && DiscordBridge.Now?.Voice != null) { BuildPicker(); return; }
            _picking = false;
            if (_bellOpen) { BuildBell(); return; }
            var st = DiscordBridge.Now;
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
            if (!DiscordBridge.Connected || st == null)
            {
                // Not talking to Discord: Discord isn't on the PC, or Wibn's mod isn't in it (a button puts it in
                // right here), or Discord just isn't running.
                var mod = DiscordMods.All.First(m => m.Plugin == "WibnIsland");
                bool installed = DiscordMods.DiscordInstalled, modIn = installed && DiscordMods.IsOn(mod);
                string say = !installed ? Lang.T("الدسكورد مو مثبّت في جهازك")
                           : !modIn ? Lang.T("عشان يطلع الروم اللي أنت فيه هنا وتتحكم فيه، لازم تحمّل مود Wibn للدسكورد")
                           : Lang.T("شغّل الدسكورد مع مود Wibn، وتطلع هنا الروم اللي أنت فيه");
                var none = T(say, Soft, 12);
                none.TextWrapping = TextWrapping.Wrap;
                none.TextAlignment = TextAlignment.Center;
                none.Margin = new Thickness(8, 12, 8, modIn || !installed ? 14 : 10);
                stack.Children.Add(none);
                if (installed && !modIn)
                {
                    var word = T(Lang.T("حمّل المود"), Text, 12, bold: true);
                    var button = Pill("\uE896", word, Lang.T("يحمّل المود ويضيفه للدسكورد (يتسكّر الدسكورد وينفتح)"));
                    button.HorizontalAlignment = HorizontalAlignment.Center;
                    button.Padding = new Thickness(16, 0, 16, 0);
                    button.Margin = new Thickness(0, 0, 0, 14);
                    bool busy = false;
                    button.MouseLeftButtonUp += async (_, e) =>
                    {
                        e.Handled = true;
                        if (busy) return;
                        busy = true;
                        try
                        {
                            await DiscordMods.InstallAsync(mod, s => _ui.BeginInvoke(new Action(() => { if (!_gone) { none.Text = s; Resized?.Invoke(); } })));
                            if (_gone) return;
                            none.Text = Lang.T("تم! الدسكورد ينفتح الحين، وأول ما يشتغل يطلع الروم هنا");
                            button.Visibility = Visibility.Collapsed;
                        }
                        catch (Exception ex)
                        {
                            CrashLog.Write("island discord mod", ex);
                            if (!_gone) none.Text = Lang.T("ما زبط التحميل:") + " " + ex.Message;
                        }
                        finally { busy = false; if (!_gone) Resized?.Invoke(); }
                    };
                    stack.Children.Add(button);
                }
                _discordBox.Child = stack;
                Resized?.Invoke();
                return;
            }

            // 1) The room: its name, and the server under it, in the middle.
            if (st.Voice != null)
            {
                var head = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
                var title = T(st.Voice.Name, Text, 14, bold: true);
                title.HorizontalAlignment = HorizontalAlignment.Center;
                head.Children.Add(title);
                if (st.Voice.Guild.Length > 0)
                {
                    var server = T(st.Voice.Guild + "  ·  " + Lang.F("{0} بالروم", st.Members.Count), Soft, 11.5);
                    server.HorizontalAlignment = HorizontalAlignment.Center;
                    head.Children.Add(server);
                }
                stack.Children.Add(head);

                // 2) The others in the room.
                _people = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
                FillPeople(_people, st);
                stack.Children.Add(_people);
            }
            else
            {
                var none = T(Lang.T("مو داخل روم صوتي"), Soft, 12);
                none.HorizontalAlignment = HorizontalAlignment.Center;
                none.Margin = new Thickness(0, 4, 0, 10);
                stack.Children.Add(none);
            }

            // 3) You on the left (picture, name, @), the buttons on the right: mute, deafen, share your screen, leave.
            var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            // The bell: the messages to you (mentions and DMs), lit when there are new ones.
            int unread = DiscordBridge.Unread;
            var bellButton = RoundButton("\uEA8F", unread > 0 ? Lang.F("{0} إشعار جديد", unread) : Lang.T("الإشعارات"), false, Accent, ShowBell, size: 36);
            bellButton.Margin = new Thickness(0);
            buttons.Children.Add(new Grid { Children = { bellButton, Badge(unread) } });
            buttons.Children.Add(RoundButton(st.SelfMute ? "\uE74F" : "\uE720", Lang.T("ميوت"), st.SelfMute, Danger, DiscordBridge.ToggleMute, size: 36));
            buttons.Children.Add(RoundButton("\uE7F6", Lang.T("ديفن"), st.SelfDeaf, Danger, DiscordBridge.ToggleDeafen, size: 36));
            if (st.Voice != null)
            {
                var share = RoundButton("\uE7F4", st.Streaming ? Lang.T("أنت تشارك شاشتك (اضغط عشان توقف)") : Lang.T("شارك شاشتك: نافذة أو الشاشة كاملة"),
                    st.Streaming, Talking, () => { if (DiscordBridge.Now?.Streaming == true) DiscordBridge.StopStream(); else OpenPicker(); }, size: 36);
                if (st.Streaming)
                {
                    // Sharing: the mouse on it turns it red with an X (it stops the stream).
                    var glyph = (TextBlock)share.Child;
                    share.MouseEnter += (_, _) => { share.Background = Danger; glyph.Text = "\uE711"; };
                    share.MouseLeave += (_, _) => { share.Background = Talking; glyph.Text = "\uE7F4"; };
                }
                buttons.Children.Add(share);
                buttons.Children.Add(RoundButton("\uE778", Lang.T("اطلع من الروم"), true, Danger, DiscordBridge.Leave, size: 36));
            }
            foreach (FrameworkElement b in buttons.Children) b.Margin = new Thickness(5, 0, 0, 0);
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            if (st.Me != null)
            {
                var me = Avatar(st.Me.Avatar, 34, st.Me.Speaking, 2);
                DockPanel.SetDock(me, Dock.Left);
                bar.Children.Add(me);
                var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
                who.Children.Add(T(st.Me.Name, Text, 12.5, bold: true));
                who.Children.Add(T("@" + st.Me.User, Soft, 11));
                bar.Children.Add(who);
            }
            stack.Children.Add(bar);

            // The room's chat: shows while you write (above the field).
            _chat = new StackPanel();
            _chatView = new ScrollViewer
            {
                Content = _chat, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed, Focusable = false,
            };
            stack.Children.Add(_chatView);

            // 4) A message to the room's chat: one rounded field with its send arrow inside.
            if (st.Voice != null)
            {
                _message = new TextBox
                {
                    Background = Brushes.Transparent, Foreground = Text, CaretBrush = Text, BorderThickness = new Thickness(0),
                    Padding = new Thickness(12, 0, 4, 0), FontSize = 12.5, FlowDirection = TrExtension.Flow, VerticalContentAlignment = VerticalAlignment.Center,
                };
                var box = _message;
                var hint = T(Lang.T("اكتب رسالة للروم…"), Soft, 12);
                hint.IsHitTestVisible = false;
                hint.Margin = new Thickness(14, 0, 14, 0);
                hint.FlowDirection = TrExtension.Flow;
                box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                void SendIt()
                {
                    DiscordBridge.Message(box.Text);
                    box.Text = "";
                }
                var send = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand, ToolTip = Lang.T("أرسل"),
                    Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "\uE724", FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                send.MouseLeftButtonUp += (_, e) => { e.Handled = true; SendIt(); };
                box.PreviewMouseLeftButtonDown += (_, _) => { if (!box.IsKeyboardFocused) { _allowTyping(true); box.Focus(); } };
                box.GotKeyboardFocus += (_, _) => ShowChat(true);
                box.LostKeyboardFocus += (_, _) => { ShowChat(false); _allowTyping(false); };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter) { e.Handled = true; SendIt(); }
                    else if (e.Key == Key.Escape) { e.Handled = true; box.Text = ""; Keyboard.ClearFocus(); _allowTyping(false); }
                };
                var field = new DockPanel { FlowDirection = FlowDirection.LeftToRight };
                DockPanel.SetDock(send, Dock.Right);
                field.Children.Add(send);
                field.Children.Add(new Grid { Children = { box, hint } });
                stack.Children.Add(new Border { Child = field, Height = 38, CornerRadius = new CornerRadius(19), Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), Margin = new Thickness(0, 14, 0, 0) });
            }
            _discordBox.Child = stack;
            Resized?.Invoke();
        }

        // ---- The clock taskbar's things: the time and date, the icons next to the clock (with the arrow for the
        // hidden ones), the keyboard language, the sound -----------------------------------------------------

        private WrapPanel? _trayRow;
        private WrapPanel? _hiddenRow;
        private bool _showHidden;
        private TextBlock? _bigTime, _dateLine, _langText;
        private System.Collections.Specialized.INotifyCollectionChanged? _pinnedView, _unpinnedView;

        private void BuildTrayBox()
        {
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 2, 0, 4) };

            // 2) Three buttons of the same size: the keyboard language, the sound, the notifications.
            var buttons = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(-3, 0, -3, 0) };
            _langText = new TextBlock { Foreground = Text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var lang = Pill("\uE774", _langText, Lang.T("لغة الكتابة"));
            lang.MouseLeftButtonUp += (_, e) => { e.Handled = true; PressKeys(VK_LWIN, 0x20 /* Space */); };   // Windows' list of languages
            buttons.Children.Add(lang);
            // Windows' quick settings (Wi-Fi, Bluetooth, sound, brightness…): its own icon, not the speaker's.
            var quick = Pill("\uE9E9", new TextBlock { Text = Lang.T("إعدادات سريعة"), Foreground = Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Lang.T("الواي فاي والبلوتوث والصوت والإضاءة"));
            quick.MouseLeftButtonUp += (_, e) => { e.Handled = true; PressKeys(VK_LWIN, 0x41 /* A */); };
            buttons.Children.Add(quick);
            var notes = Pill("\uE7E7", new TextBlock { Text = Lang.T("الإشعارات"), Foreground = Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Lang.T("الإشعارات والتقويم"));
            notes.MouseLeftButtonUp += (_, e) => { e.Handled = true; PressKeys(VK_LWIN, 0x4E /* N */); };
            buttons.Children.Add(notes);
            stack.Children.Add(buttons);

            // 3) The icons next to the clock, together in one box (the arrow first, as on Windows), with the time and
            // date at its right end (as on the taskbar, in the room the icons leave), the hidden ones under them.
            _trayRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            _hiddenRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
            _bigTime = T("", Text, 13, bold: true);
            _bigTime.FlowDirection = FlowDirection.LeftToRight;
            _bigTime.HorizontalAlignment = HorizontalAlignment.Right;
            clock.Children.Add(_bigTime);
            _dateLine = T("", Soft, 11);
            _dateLine.HorizontalAlignment = HorizontalAlignment.Right;
            clock.Children.Add(_dateLine);
            var top = new DockPanel();
            DockPanel.SetDock(clock, Dock.Right);
            top.Children.Add(clock);
            // The weather where the prayer city is, beside the time.
            _weather = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0), FlowDirection = FlowDirection.LeftToRight };
            DockPanel.SetDock(_weather, Dock.Right);
            top.Children.Add(_weather);
            ShowWeather();
            IslandWeather.Changed += ShowWeather;
            _ = IslandWeather.RefreshAsync(City);
            // The timer and alarm: an icon; pressed, the clock to set them opens under.
            _timerIcon = new Border
            {
                Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Lang.T("مؤقت ومنبه"), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uE916", FontFamily = WidgetBits.Icons, FontSize = 18, Foreground = Text },
            };
            _timerIcon.MouseEnter += (_, _) => _timerIcon.Opacity = 0.75;
            _timerIcon.MouseLeave += (_, _) => _timerIcon.Opacity = 1;
            _timerIcon.MouseLeftButtonUp += (_, e) => { e.Handled = true; _pickerOpen = !_pickerOpen; ShowPicker(); };
            DockPanel.SetDock(_timerIcon, Dock.Right);
            top.Children.Add(_timerIcon);
            top.Children.Add(_trayRow);
            var icons = new StackPanel();
            icons.Children.Add(top);
            icons.Children.Add(_hiddenRow);
            stack.Children.Add(new Border
            {
                Child = icons, CornerRadius = new CornerRadius(12), Padding = new Thickness(4), Margin = new Thickness(0, 10, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            });

            // 4) Timers and alarms.
            stack.Children.Add(BuildAlarms());
            _trayBox.Child = stack;
            IslandAlarms.Changed += OnAlarmsChanged;

            TaskbarLanguage.ShownChanged += ShowLanguage;
            ShowLanguage();
            var tray = TaskbarHost.Tray;
            if (tray != null)
            {
                _pinnedView = tray.PinnedIcons as System.Collections.Specialized.INotifyCollectionChanged;
                _unpinnedView = tray.UnpinnedIcons as System.Collections.Specialized.INotifyCollectionChanged;
                if (_pinnedView != null) _pinnedView.CollectionChanged += OnTrayChanged;
                if (_unpinnedView != null) _unpinnedView.CollectionChanged += OnTrayChanged;
            }
            BuildTrayIcons();
            ShowClock();
        }

        /// <summary>A button with an icon and a word, all the same size side by side.</summary>
        private static Border Pill(string glyph, TextBlock word, string tip)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = TrExtension.Flow };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            row.Children.Add(word);
            return Pill(row, tip);
        }

        private static Border Pill(UIElement child, string tip)
        {
            var b = new Border { Child = child, Height = 32, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, ToolTip = tip };
            b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            b.MouseLeave += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            return b;
        }

        private void OnTrayChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => _ui.BeginInvoke(new Action(BuildTrayIcons));

        private void BuildTrayIcons()
        {
            if (_gone || _trayRow == null || _hiddenRow == null) return;
            _trayRow.Children.Clear();
            _hiddenRow.Children.Clear();
            var tray = TaskbarHost.Tray;
            if (tray == null) { var n = T(Lang.T("الأيقونات تطلع لما يكون تاسك بار Wibn شغّال"), Soft, 11); n.Margin = new Thickness(6, 6, 6, 6); _trayRow.Children.Add(n); Resized?.Invoke(); return; }
            int hidden = 0;
            if (tray.UnpinnedIcons != null)
                foreach (var o in tray.UnpinnedIcons)
                    if (o is ManagedShell.WindowsTray.NotifyIcon icon && !IsVolume(icon)) { _hiddenRow.Children.Add(TrayButton(icon)); hidden++; }
            if (hidden > 0)
            {
                // The arrow: the hidden icons in a row under these (as Windows' arrow opens them).
                var arrow = new Border
                {
                    Width = 28, Height = 30, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Lang.T("الأيقونات المخفية"),
                    Child = new TextBlock { Text = _showHidden ? "\uE70D" : "\uE70E", FontFamily = WidgetBits.Icons, FontSize = 11, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                arrow.MouseLeftButtonUp += (_, e) => { e.Handled = true; _showHidden = !_showHidden; TaskbarDiag.Log($"island tray arrow: hidden icons {(_showHidden ? "shown" : "hidden")}"); BuildTrayIcons(); };
                _trayRow.Children.Add(arrow);
            }
            if (tray.PinnedIcons != null)
                foreach (var o in tray.PinnedIcons)
                    if (o is ManagedShell.WindowsTray.NotifyIcon icon && !IsVolume(icon)) _trayRow.Children.Add(TrayButton(icon));
            _hiddenRow.Visibility = _showHidden && hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
            TaskbarDiag.Log($"island tray icons: {_trayRow.Children.Count} in the row, {hidden} hidden ({(_showHidden ? "shown" : "not shown")})");
            Resized?.Invoke();
        }

        // Windows' volume icon (its fixed id): the quick settings button above has the sound, so it isn't shown twice.
        private static readonly Guid VolumeIcon = new("7820AE73-23E3-4229-82C1-E41CB67D5B9C");

        private static bool IsVolume(ManagedShell.WindowsTray.NotifyIcon icon)
        {
            try { return icon.GetType().GetProperty("GUID")?.GetValue(icon) is Guid g && g == VolumeIcon; }
            catch { return false; }
        }

        /// <summary>One icon next to the clock: its picture, its name, and every click goes to its app (as on the taskbar).</summary>
        private static FrameworkElement TrayButton(ManagedShell.WindowsTray.NotifyIcon icon)
        {
            var image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
            image.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(ManagedShell.WindowsTray.NotifyIcon.Icon)) { Source = icon });
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var box = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = image, Margin = new Thickness(1, 0, 1, 0) };
            box.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(ManagedShell.WindowsTray.NotifyIcon.Title)) { Source = icon });
            uint Mouse() { GetCursorPos(out var p); return ((uint)(p.Y & 0xFFFF) << 16) | (uint)(p.X & 0xFFFF); }
            void Where()
            {
                // Its place on the screen: apps open their menus there.
                try
                {
                    var tl = box.PointToScreen(new Point(0, 0));
                    var br = box.PointToScreen(new Point(box.ActualWidth, box.ActualHeight));
                    icon.Placement = new ManagedShell.Interop.NativeMethods.Rect { Left = (int)Math.Round(tl.X), Top = (int)Math.Round(tl.Y), Right = (int)Math.Round(br.X), Bottom = (int)Math.Round(br.Y) };
                }
                catch { }
            }
            box.MouseEnter += (_, _) => { box.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)); Where(); icon.IconMouseEnter(Mouse()); };
            box.MouseLeave += (_, _) => { box.Background = Brushes.Transparent; icon.IconMouseLeave(Mouse()); };
            box.MouseMove += (_, _) => icon.IconMouseMove(Mouse());
            box.MouseDown += (_, e) =>
            {
                e.Handled = true;
                Where();
                // Its app's windows and menus don't close the island when clicked.
                try { GetWindowThreadProcessId(icon.HWnd, out uint pid); if (pid != 0) TrayApps.Add(pid); } catch { }
                icon.IconMouseDown(e.ChangedButton, Mouse(), GetDoubleClickTime());
            };
            box.MouseUp += (_, e) => { e.Handled = true; icon.IconMouseUp(e.ChangedButton, Mouse(), GetDoubleClickTime()); };
            return box;
        }

        private void ShowLanguage()
        {
            if (_langText == null) return;
            string text = TaskbarLanguage.Shown;
            if (text.Length == 0)
            {
                // Wibn's taskbar off: the keyboard language as Wibn's own window has it.
                var c = InputLanguageManager.Current.CurrentInputLanguage;
                text = c?.ThreeLetterISOLanguageName.ToUpperInvariant() ?? "";
            }
            _langText.Text = text;
        }

        // ---- Timers and alarms -------------------------------------------------------------------------------

        private StackPanel? _alarmList;
        private readonly List<(TextBlock text, IslandAlarms.Alarm alarm)> _alarmTimes = new();

        private Border? _timerIcon;
        private Border? _picker;
        private bool _pickerOpen, _alarmMode;
        private int _pickH, _pickM = 5, _pickS, _pickPm;   // (alarm: _pickH 0..11 as 12 AM..11, _pickPm 0 AM / 1 PM)
        private TextBlock? _pickNote;

        /// <summary>
        /// The clock to set a timer or an alarm (shown when its icon is pressed): "timer" or "alarm" on top, then the
        /// hours and the minutes, each turned with the mouse wheel (or a click on the number above or under), and
        /// the button to start it. Under it, the ones set, each with its time left and an X.
        /// </summary>
        private FrameworkElement BuildAlarms()
        {
            var box = new StackPanel();
            _picker = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 10, 10, 10), Margin = new Thickness(0, 10, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)), Visibility = Visibility.Collapsed,
            };
            box.Children.Add(_picker);
            _alarmList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            box.Children.Add(_alarmList);
            FillAlarms();
            return box;
        }

        private void ShowPicker()
        {
            if (_picker == null) return;
            if (!_pickerOpen) { _picker.Visibility = Visibility.Collapsed; _picker.Child = null; Resized?.Invoke(); return; }
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight };

            // Timer or alarm.
            var modes = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(30, 0, 30, 8) };
            Border Mode(string text, bool alarm)
            {
                bool on = _alarmMode == alarm;
                var b = new Border
                {
                    Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand,
                    Background = on ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                    Child = new TextBlock { Text = text, Foreground = on ? Text : Soft, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                b.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (_alarmMode == alarm) return;
                    _alarmMode = alarm;
                    if (alarm) { var now = DateTime.Now; _pickH = now.Hour % 12; _pickPm = now.Hour >= 12 ? 1 : 0; _pickM = now.Minute; }
                    else { _pickH = 0; _pickM = 5; _pickS = 0; }
                    ShowPicker();
                };
                return b;
            }
            modes.Children.Add(Mode(Lang.T("مؤقت"), false));
            modes.Children.Add(Mode(Lang.T("منبه"), true));
            stack.Children.Add(modes);

            // The hours and the minutes, side by side.
            var wheels = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            TextBlock Colon() => new() { Text = ":", Foreground = Text, FontSize = 24, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 14) };
            if (_alarmMode)
            {
                // 12 hours (12 AM … 11), the minutes, and AM / PM.
                wheels.Children.Add(Wheel(() => _pickH, v => _pickH = v, 12, Lang.T("ساعة"), v => (v == 0 ? 12 : v).ToString(CultureInfo.InvariantCulture)));
                wheels.Children.Add(Colon());
                wheels.Children.Add(Wheel(() => _pickM, v => _pickM = v, 60, Lang.T("دقيقة")));
                var ampm = Wheel(() => _pickPm, v => _pickPm = v, 2, "", v => v == 0 ? "AM" : "PM");
                ampm.Margin = new Thickness(8, 0, 0, 0);
                wheels.Children.Add(ampm);
            }
            else
            {
                wheels.Children.Add(Wheel(() => _pickH, v => _pickH = v, 24, Lang.T("ساعة")));
                wheels.Children.Add(Colon());
                wheels.Children.Add(Wheel(() => _pickM, v => _pickM = v, 60, Lang.T("دقيقة")));
                wheels.Children.Add(Colon());
                wheels.Children.Add(Wheel(() => _pickS, v => _pickS = v, 60, Lang.T("ثانية")));
            }
            stack.Children.Add(wheels);

            _pickNote = T("", Soft, 11.5);
            _pickNote.HorizontalAlignment = HorizontalAlignment.Center;
            _pickNote.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(_pickNote);
            ShowPickNote();

            var start = new Border
            {
                Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(40, 10, 40, 0), Cursor = Cursors.Hand, Background = Accent,
                Child = new TextBlock { Text = _alarmMode ? Lang.T("أضف المنبه") : Lang.T("ابدأ المؤقت"), Foreground = AccentColor.OnAccent, FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            start.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_alarmMode) IslandAlarms.AddAlarm(new TimeSpan(_pickH + 12 * _pickPm, _pickM, 0));
                else if (TimerSeconds > 0) IslandAlarms.AddTimer(TimerSeconds);
                else return;
                _pickerOpen = false;
                ShowPicker();
            };
            stack.Children.Add(start);
            _picker.Child = stack;
            _picker.Visibility = Visibility.Visible;
            Resized?.Invoke();
        }

        private int TimerSeconds => _pickH * 3600 + _pickM * 60 + _pickS;

        /// <summary>Under the wheels: what it will be ("rings at 7:30 PM", "rings in 1 h 5 min").</summary>
        private void ShowPickNote()
        {
            if (_pickNote == null) return;
            if (_alarmMode)
            {
                var at = DateTime.Today + new TimeSpan(_pickH + 12 * _pickPm, _pickM, 0);
                if (at <= DateTime.Now) at = at.AddDays(1);
                _pickNote.Text = Lang.F("يرن الساعة {0}", at.ToString("h:mm tt", CultureInfo.InvariantCulture)) + (at.Date == DateTime.Today ? "" : "  ·  " + Lang.T("بكرة"));
            }
            else _pickNote.Text = TimerSeconds == 0 ? Lang.T("حرّك عجلة الماوس على الأرقام") : Lang.F("يرن بعد {0}", new IslandAlarms.Alarm { Seconds = TimerSeconds }.LengthText);
        }

        /// <summary>
        /// A number to turn: the one chosen big in the middle, the ones before and after it faint above and under.
        /// The mouse wheel turns it (up: bigger), round and round; a click on the one above or under goes there.
        /// </summary>
        private FrameworkElement Wheel(Func<int> get, Action<int> set, int count, string label, Func<int, string>? text = null)
        {
            text ??= v => v.ToString("00", CultureInfo.InvariantCulture);
            var above = T("", Soft, 13);
            var now = T("", Text, 28, bold: true);
            var under = T("", Soft, 13);
            foreach (var t in new[] { above, now, under }) { t.HorizontalAlignment = HorizontalAlignment.Center; System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); t.FlowDirection = FlowDirection.LeftToRight; }
            above.Opacity = under.Opacity = 0.55;
            void Show()
            {
                int v = get();
                above.Text = text((v - 1 + count) % count);
                now.Text = text(v);
                under.Text = text((v + 1) % count);
                ShowPickNote();
            }
            void Step(int by) { set(((get() + by) % count + count) % count); Show(); }
            var column = new StackPanel { Width = count == 2 ? 52 : 58 };
            column.Children.Add(above);
            column.Children.Add(now);
            column.Children.Add(under);
            var name = T(label.Length > 0 ? label : " ", Soft, 10.5);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 2, 0, 0);
            column.Children.Add(name);
            var wheel = new Border { Child = column, CornerRadius = new CornerRadius(12), Padding = new Thickness(0, 4, 0, 4), Background = Card, Cursor = Cursors.SizeNS, ToolTip = Lang.T("حرّك عجلة الماوس") };
            wheel.MouseWheel += (_, e) => { e.Handled = true; Step(e.Delta > 0 ? 1 : -1); };
            above.MouseLeftButtonUp += (_, e) => { e.Handled = true; Step(-1); };
            under.MouseLeftButtonUp += (_, e) => { e.Handled = true; Step(1); };
            Show();
            return wheel;
        }

        private void OnAlarmsChanged() => _ui.BeginInvoke(new Action(() => { if (!_gone) { FillAlarms(); Resized?.Invoke(); } }));

        /// <summary>The ones set, soonest first: a timer with its time left, an alarm with its time; each with an X.</summary>
        private void FillAlarms()
        {
            if (_alarmList == null) return;
            _alarmList.Children.Clear();
            _alarmTimes.Clear();
            foreach (var a in IslandAlarms.All.OrderBy(a => a.At))
            {
                var row = new DockPanel { Margin = new Thickness(2, 2, 2, 2), FlowDirection = FlowDirection.LeftToRight };
                var icon = new TextBlock { Text = a.Timer ? "\uE916" : "\uEA8F", FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                string id = a.Id;
                var x = RoundButton("\uE711", Lang.T("إلغاء"), false, Danger, () => IslandAlarms.Remove(id), size: 24);
                x.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(x, Dock.Right);
                row.Children.Add(x);
                var text = T("", Text, 12.5, bold: true);
                text.VerticalAlignment = VerticalAlignment.Center;
                System.Windows.Documents.Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
                row.Children.Add(text);
                _alarmTimes.Add((text, a));
                _alarmList.Children.Add(row);
            }
            ShowAlarmTimes();
        }

        /// <summary>Each second: the timers' time left (the alarms' times don't change).</summary>
        private void ShowAlarmTimes()
        {
            foreach (var (text, a) in _alarmTimes)
            {
                if (a.Timer)
                {
                    var left = a.At - DateTime.Now;
                    if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                    text.Text = Lang.T("مؤقت") + " " + a.LengthText + "  ·  " + (left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"m\:ss"));
                }
                else
                {
                    string day = a.At.Date == DateTime.Today ? "" : "  ·  " + Lang.T("بكرة");
                    text.Text = Lang.T("منبه") + "  " + a.At.ToString("h:mm tt", CultureInfo.InvariantCulture) + day;
                }
            }
        }

        // ---- The weather -------------------------------------------------------------------------------------

        private StackPanel? _weather;

        private void ShowWeather()
        {
            if (_weather == null || _gone) return;
            _weather.Children.Clear();
            if (IslandWeather.Temperature is not double t) return;
            _weather.Children.Add(new TextBlock { Text = IslandWeather.Symbol, FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 15, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            _weather.Children.Add(T(Math.Round(t).ToString(CultureInfo.InvariantCulture) + "°", Text, 13, bold: true));
            _weather.ToolTip = IslandWeather.Words + "  ·  " + City.Name;
        }

        // ---- Downloads (Wibn's downloader) --------------------------------------------------------------------

        private TextBox? _linkBox;
        private Border? _dlFill;
        private TextBlock? _dlPercent;

        private void OnDownloadsChanged() => _ui.BeginInvoke(new Action(() =>
        {
            if (_gone) return;
            var now = IslandDownloads.Recent.FirstOrDefault();
            if (now is { Running: true } && _dlFill != null && _dlPercent != null) { ShowDownloading(now); return; }   // moving on: just the bar
            if (_linkBox?.IsKeyboardFocused == true) return;   // (not while a link is being written)
            BuildDownloads();
        }));

        /// <summary>
        /// A link (what's copied, if it's one) and two buttons: the video, or its sound only, with the downloader's
        /// own settings (quality, folder); "more choices" opens Wibn's downloader itself. Under them, the download
        /// going and the last ones (a click opens the file).
        /// </summary>
        private void BuildDownloads()
        {
            _dlFill = null; _dlPercent = null;
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2), FlowDirection = FlowDirection.LeftToRight };
            // Empty when it opens (what's copied isn't put in by itself); a link being written stays when it's made again.
            string kept = _linkBox?.Text ?? "";
            _linkBox = new TextBox
            {
                Text = kept, Background = Brushes.Transparent, Foreground = Text, CaretBrush = Text, BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 8, 0), FontSize = 12.5, FlowDirection = FlowDirection.LeftToRight, VerticalContentAlignment = VerticalAlignment.Center,
            };
            var box = _linkBox;
            var faint = T(Lang.T("الصق رابط المقطع…"), Soft, 12);
            faint.IsHitTestVisible = false;
            faint.Margin = new Thickness(14, 0, 14, 0);
            faint.VerticalAlignment = VerticalAlignment.Center;
            faint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            box.TextChanged += (_, _) => faint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            box.PreviewMouseLeftButtonDown += (_, _) => { if (!box.IsKeyboardFocused) { _allowTyping(true); box.Focus(); } };
            box.LostKeyboardFocus += (_, _) => _allowTyping(false);
            var frame = new Border { Height = 36, CornerRadius = new CornerRadius(18), Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), Child = new Grid { Children = { box, faint } } };
            stack.Children.Add(frame);

            void Go(bool audio)
            {
                if (!VideoDownloader.IsLink(box.Text, out var uri) || uri == null) { frame.BorderBrush = Danger; return; }
                frame.BorderBrush = Line;
                box.Text = "";
                Keyboard.ClearFocus();
                _allowTyping(false);
                _ = VideoDownloader.DownloadAsync(uri, audio, null, null);
            }
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(false); } };
            var buttons = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(-3, 8, -3, 0) };
            buttons.Children.Add(Pill("\uE714", new TextBlock { Text = Lang.T("فيديو"), Foreground = Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Lang.T("حمّل المقطع")));
            buttons.Children.Add(Pill("\uE8D6", new TextBlock { Text = Lang.T("صوت بس"), Foreground = Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Lang.T("حمّل الصوت بس")));
            ((Border)buttons.Children[0]).MouseLeftButtonUp += (_, e) => { e.Handled = true; Go(false); };
            ((Border)buttons.Children[1]).MouseLeftButtonUp += (_, e) => { e.Handled = true; Go(true); };
            stack.Children.Add(buttons);
            stack.Children.Add(SmallLink(Lang.T("خيارات أكثر (الجودة والصيغة والقص)…"), VideoDownloader.ShowBar));

            // The download going, then the last ones.
            var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var d in IslandDownloads.Recent)
            {
                var item = d;
                var row = new DockPanel { Margin = new Thickness(2, 3, 2, 3) };
                var icon = new TextBlock { Text = item.Running ? "\uE896" : item.Ok ? "\uE73E" : "\uE783", FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = item.Running || item.Ok ? Text : Danger, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                if (item.Running)
                {
                    var words = new StackPanel();
                    var top = new DockPanel();
                    _dlPercent = T("", Soft, 11);
                    DockPanel.SetDock(_dlPercent, Dock.Right);
                    top.Children.Add(_dlPercent);
                    top.Children.Add(T(Lang.F("يتحمّل من {0}…", item.Site), Text, 12));
                    words.Children.Add(top);
                    var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Track, Margin = new Thickness(0, 5, 0, 0) };
                    _dlFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Text, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                    track.Child = _dlFill;
                    words.Children.Add(track);
                    row.Children.Add(words);
                    list.Children.Add(row);
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ShowDownloading(item)));
                    continue;
                }
                string file = item.Files.FirstOrDefault() ?? "";
                if (item.Ok && file.Length > 0)
                {
                    var folder = RoundButton("\uE838", Lang.T("افتح المجلد"), false, Danger, () => { try { Process.Start("explorer.exe", "/select,\"" + file + "\"")?.Dispose(); } catch { } }, size: 24);
                    folder.Margin = new Thickness(6, 0, 0, 0);
                    DockPanel.SetDock(folder, Dock.Right);
                    row.Children.Add(folder);
                }
                var name = T(item.Ok ? (file.Length > 0 ? Path.GetFileName(file) : item.Site) : Lang.F("ما تحمّل من {0}", item.Site), item.Ok ? Text : Soft, 12);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(name);
                if (item.Ok && file.Length > 0)
                {
                    row.Cursor = Cursors.Hand;
                    row.Background = Brushes.Transparent;
                    row.ToolTip = file;
                    row.MouseLeftButtonUp += (_, e) => { e.Handled = true; try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); } catch { } };
                }
                list.Children.Add(row);
            }
            if (list.Children.Count > 0) stack.Children.Add(list);
            if (IslandDownloads.Recent.Any(a => !a.Running)) stack.Children.Add(SmallLink(Lang.T("امسح سجل التحميل"), IslandDownloads.Clear));
            _downloadBox.Child = stack;
            Resized?.Invoke();
        }

        private void ShowDownloading(VideoDownloader.Activity a)
        {
            if (_dlFill?.Parent is not Border track || _dlPercent == null) return;
            double f = a.Fraction;
            _dlFill.Width = track.ActualWidth * Math.Max(0, f);
            _dlPercent.Text = f < 0 ? "" : Math.Round(f * 100).ToString(CultureInfo.InvariantCulture) + "%";
        }

        // ---- The shelf, the clipboard, the note ---------------------------------------------------------------

        private static string _toolsPage = "shelf";
        private TextBox? _noteBox;
        private DispatcherTimer? _noteSave;

        private void OnToolsChanged() => _ui.BeginInvoke(new Action(() =>
        {
            if (_gone || _toolsPage == "note") return;   // (the note isn't made again while it's written in)
            BuildTools();
        }));

        private void BuildTools()
        {
            _noteBox = null;
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2), FlowDirection = FlowDirection.LeftToRight };
            var pills = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            foreach (var (id, name) in new[] { ("shelf", Lang.T("الرف")), ("clip", Lang.T("الحافظة")), ("note", Lang.T("ملاحظة")) })
            {
                string page = id;
                bool on = _toolsPage == id;
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand,
                    Background = on ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                    Child = T(name, on ? Text : Soft, 12, bold: on),
                };
                pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; _toolsPage = page; BuildTools(); };
                pills.Children.Add(pill);
            }
            stack.Children.Add(pills);
            stack.Children.Add(_toolsPage switch { "clip" => ClipboardList(), "note" => NoteBox(), _ => ShelfList() });
            _toolsBox.Child = stack;
            Resized?.Invoke();
        }

        /// <summary>The shelf: what was dropped on the island. Drag one out to put it anywhere; double-click opens it; right-click takes it off.</summary>
        private FrameworkElement ShelfList()
        {
            var paths = IslandShelf.Paths;
            if (paths.Count == 0)
            {
                var hint = T(Lang.T("اسحب ملفات أو مجلدات على الجزيرة وتنحفظ هنا، وبعدين اسحبها منها لأي مكان"), Soft, 12);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.TextAlignment = TextAlignment.Center;
                hint.Margin = new Thickness(10, 6, 10, 12);
                return hint;
            }
            var box = new StackPanel();
            var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var path in paths)
            {
                string p = path;
                var item = new StackPanel { Width = 74, Margin = new Thickness(3), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = p };
                item.Children.Add(FileIcon(p));
                var name = T(Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, Text, 11);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.TextAlignment = TextAlignment.Center;
                name.HorizontalAlignment = HorizontalAlignment.Center;
                name.MaxWidth = 70;
                name.Margin = new Thickness(0, 4, 0, 0);
                item.Children.Add(name);
                var holder = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(2, 6, 2, 6), Child = item, Background = Brushes.Transparent };
                holder.MouseEnter += (_, _) => holder.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
                holder.MouseLeave += (_, _) => holder.Background = Brushes.Transparent;
                Point? down = null;
                holder.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2) { e.Handled = true; try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true })?.Dispose(); } catch { } return; }
                    down = e.GetPosition(holder);
                };
                holder.PreviewMouseLeftButtonUp += (_, _) => down = null;
                holder.PreviewMouseMove += (_, e) =>
                {
                    if (down is not Point start || e.LeftButton != MouseButtonState.Pressed) return;
                    var now = e.GetPosition(holder);
                    if (Math.Abs(now.X - start.X) < 5 && Math.Abs(now.Y - start.Y) < 5) return;
                    down = null;
                    var window = Window.GetWindow(holder) as IslandWindow;
                    window?.DraggingOut(true);
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { p });
                        var result = DragDrop.DoDragDrop(holder, data, DragDropEffects.Copy | DragDropEffects.Move);
                        if (result == DragDropEffects.Move && !File.Exists(p) && !Directory.Exists(p)) IslandShelf.Remove(p);   // moved away: off the shelf
                    }
                    catch (Exception ex) { CrashLog.Write("island shelf drag", ex); }
                    finally { window?.DraggingOut(false); }
                };
                holder.MouseRightButtonUp += (_, e) => { e.Handled = true; IslandShelf.Remove(p); };
                wrap.Children.Add(holder);
            }
            box.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            box.Children.Add(SmallLink(Lang.T("فضّ الرف"), IslandShelf.Clear));
            return box;
        }

        /// <summary>A file's own icon (as in Explorer); a folder's is the folder glyph.</summary>
        private static FrameworkElement FileIcon(string path)
        {
            if (Directory.Exists(path))
                return new TextBlock { Text = "\uE8B7", FontFamily = WidgetBits.Icons, FontSize = 30, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center };
            try
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    var img = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    img.Freeze();
                    return new Image { Source = img, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
                }
            }
            catch { }
            return new TextBlock { Text = "\uE8A5", FontFamily = WidgetBits.Icons, FontSize = 30, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center };
        }

        private static TextBlock SmallLink(string text, Action click)
        {
            var link = T(text, Soft, 11.5);
            link.HorizontalAlignment = HorizontalAlignment.Center;
            link.Margin = new Thickness(0, 8, 0, 0);
            link.Cursor = Cursors.Hand;
            link.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return link;
        }

        /// <summary>The clipboard: what was copied lately (newest first). A click copies it again.</summary>
        private FrameworkElement ClipboardList()
        {
            var items = IslandClipboard.Items;
            if (items.Count == 0)
            {
                var hint = T(Lang.T("اللي تنسخه يطلع هنا، وتضغط عليه وينتسخ من جديد"), Soft, 12);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.TextAlignment = TextAlignment.Center;
                hint.Margin = new Thickness(10, 6, 10, 12);
                return hint;
            }
            var box = new StackPanel();
            var list = new StackPanel();
            foreach (var it in items.ToList())
            {
                var item = it;
                var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6), Background = Card, Cursor = Cursors.Hand };
                if (item.Picture != null)
                    card.Child = new Image { Source = item.Picture, MaxHeight = 80, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
                else
                {
                    var text = T(item.Text!.Replace("\r", "").Trim(), Text, 12);
                    text.TextWrapping = TextWrapping.Wrap;
                    text.TextTrimming = TextTrimming.CharacterEllipsis;
                    text.MaxHeight = 36;   // two lines
                    if (Arabic(item.Text)) { text.FlowDirection = FlowDirection.RightToLeft; text.TextAlignment = TextAlignment.Left; }
                    card.Child = text;
                }
                card.MouseEnter += (_, _) => card.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
                card.MouseLeave += (_, _) => card.Background = Card;
                card.MouseLeftButtonUp += (_, e) => { e.Handled = true; IslandClipboard.Use(item); };
                list.Children.Add(card);
            }
            box.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            box.Children.Add(SmallLink(Lang.T("امسح القائمة"), IslandClipboard.Clear));
            return box;
        }

        /// <summary>The quick note: written here, kept as it's written (a moment after the last key).</summary>
        private FrameworkElement NoteBox()
        {
            var box = new TextBox
            {
                Text = IslandNote.Text, AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap, Height = 170,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Card, Foreground = Text, CaretBrush = Text,
                BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), FontSize = 13, FlowDirection = TrExtension.Flow,
            };
            _noteBox = box;
            _noteSave ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => { _noteSave!.Stop(); if (_noteBox != null) IslandNote.Text = _noteBox.Text; }, _ui) { IsEnabled = false };
            box.TextChanged += (_, _) => { _noteSave.Stop(); _noteSave.Start(); };
            box.PreviewMouseLeftButtonDown += (_, _) => { if (!box.IsKeyboardFocused) { _allowTyping(true); box.Focus(); } };
            box.LostKeyboardFocus += (_, _) => { _noteSave.Stop(); IslandNote.Text = box.Text; _allowTyping(false); };
            box.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); _allowTyping(false); } };
            return new Border { CornerRadius = new CornerRadius(12), Child = box, ClipToBounds = true };
        }

        private void ShowClock()
        {
            if (_bigTime == null || _dateLine == null) return;
            var now = DateTime.Now;
            _bigTime.Text = now.ToString("t");
            _dateLine.Text = CalText.Weekday(now.DayOfWeek) + "  " + now.ToString("d");
            _dateLine.ToolTip = CalText.Date(now.Date, hijri: true, indic: false);   // the Hijri date, under the mouse
        }

        public void Dispose()
        {
            _gone = true;
            DeviceDispose();
            _usage.Dispose();
            _sound.Dispose();
            TaskbarLanguage.ShownChanged -= ShowLanguage;
            DiscordBridge.SourcesChanged -= OnSources;
            WatchWindows(false);
            IslandAlarms.Changed -= OnAlarmsChanged;
            IslandWeather.Changed -= ShowWeather;
            IslandShelf.Changed -= OnToolsChanged;
            IslandClipboard.Changed -= OnToolsChanged;
            IslandDownloads.Changed -= OnDownloadsChanged;
            if (_pinnedView != null) _pinnedView.CollectionChanged -= OnTrayChanged;
            if (_unpinnedView != null) _unpinnedView.CollectionChanged -= OnTrayChanged;
        }
    }

    /// <summary>
    /// The island's sound box: the PC's volume on top, and under it each app with sound playing now, each with its
    /// slider (a click on an icon mutes). Windows tells when an app starts or stops or a volume changes.
    /// </summary>
    internal sealed class IslandSound : IAudioSessionEventsHandler, IDisposable
    {
        private readonly Border _box;
        private readonly Dispatcher _ui;
        private MMDeviceEnumerator? _enumerator;
        private MMDevice? _device;
        private readonly HashSet<string> _watched = new();
        private bool _queued, _gone;
        private readonly List<(PillSlider slider, Func<double> read)> _sliders = new();
        // The sound moving in the sliders: asked about 25 times a second while the island is open (Windows has no notice for it).
        private readonly List<(PillSlider slider, Func<double> peak)> _meters = new();
        private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(40) };

        private static readonly Brush Text = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)));
        private static readonly Brush Soft = Frozen(new SolidColorBrush(Color.FromArgb(0xA6, 0xEB, 0xEB, 0xF5)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        public IslandSound(Border box, Dispatcher ui)
        {
            _box = box;
            _ui = ui;
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _device.AudioEndpointVolume.OnVolumeNotification += _ => Queue(rebuild: false);
                _device.AudioSessionManager.OnSessionCreated += (_, _) => Queue(rebuild: true);
            }
            catch (Exception ex) { CrashLog.Write("island sound", ex); }
            _meter.Tick += (_, _) =>
            {
                foreach (var (slider, peak) in _meters)
                    if (slider.IsVisible) slider.Level = Math.Max(Safe(peak), slider.Level * 0.82);
            };
            _meter.Start();
            Build();
        }

        private bool _rebuild;
        private void Queue(bool rebuild)
        {
            if (rebuild) _rebuild = true;
            if (_queued || _gone) return;
            _queued = true;
            _ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _queued = false;
                if (_gone) return;
                if (_rebuild) { _rebuild = false; Build(); }
                else foreach (var (slider, read) in _sliders) if (!slider.Dragging) slider.Value = read();
            }));
        }

        private PillSlider Slider(Func<double> read, Action<double> write)
        {
            var s = new PillSlider(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Brushes.White, Brushes.White)
            { ThumbRadius = 6.5, Height = 18, VerticalAlignment = VerticalAlignment.Center, Value = read() };
            s.Moved += () => write(s.Value);
            _sliders.Add((s, read));
            return s;
        }

        private void Build()
        {
            _sliders.Clear();
            _meters.Clear();
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight };
            if (_device == null) { _box.Child = new TextBlock { Text = Lang.T("ما فيه سماعات شغّالة"), Foreground = Soft, FontSize = 12 }; return; }
            var master = _device.AudioEndpointVolume;
            var device = _device;
            var masterSlider = Slider(() => Safe(() => master.MasterVolumeLevelScalar * 100), v => { try { master.MasterVolumeLevelScalar = (float)(v / 100); master.Mute = false; } catch { } });
            _meters.Add((masterSlider, () => device.AudioMeterInformation.MasterPeakValue));
            stack.Children.Add(Row("\uE767", null, masterSlider, () => { try { master.Mute = !master.Mute; } catch { } }));
            foreach (var (path, sessions) in Apps().Take(4))
            {
                var list = sessions;
                var appSlider = Slider(() => Safe(() => list.Max(s => s.SimpleAudioVolume.Volume) * 100), v => { foreach (var s in list) { try { s.SimpleAudioVolume.Volume = (float)(v / 100); s.SimpleAudioVolume.Mute = false; } catch { } } });
                _meters.Add((appSlider, () => list.Max(s => Safe(() => s.AudioMeterInformation.MasterPeakValue))));
                stack.Children.Add(Row(null, path, appSlider,
                    () => { bool muted = list.All(s => Safe(() => s.SimpleAudioVolume.Mute ? 1 : 0) == 1); foreach (var s in list) { try { s.SimpleAudioVolume.Mute = !muted; } catch { } } }));
            }
            _box.Child = stack;
        }

        private static double Safe(Func<double> read) { try { return read(); } catch { return 0; } }

        private FrameworkElement Row(string? glyph, string? path, PillSlider slider, Action click)
        {
            var dock = new DockPanel { Height = 30 };
            FrameworkElement icon;
            if (glyph != null) icon = new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = 15, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Width = 20 };
            else
            {
                var img = new Image { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, ToolTip = path != null ? WidgetBits.NameOf(path) : null };
                if (path != null) WidgetBits.SharpIcon(img, path);
                icon = new Border { Child = img, Width = 20 };
            }
            var holder = new Border { Child = icon, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 0) };
            holder.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            DockPanel.SetDock(holder, Dock.Left);
            dock.Children.Add(holder);
            dock.Children.Add(slider);
            return dock;
        }

        /// <summary>The apps playing sound now (by program), registered for Windows' notices.</summary>
        private List<(string? path, List<AudioSessionControl> sessions)> Apps()
        {
            var apps = new Dictionary<string, (string? path, List<AudioSessionControl> list)>();
            if (_device == null) return new();
            try
            {
                var manager = _device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    if (s.IsSystemSoundsSession) continue;
                    uint pid = s.GetProcessID;
                    if (pid == 0) continue;
                    if (_watched.Add(s.GetSessionInstanceIdentifier)) { try { s.RegisterEventClient(this); } catch { } }
                    if (s.State != AudioSessionState.AudioSessionStateActive) continue;
                    string? path = null;
                    try { using var p = Process.GetProcessById((int)pid); try { path = p.MainModule?.FileName; } catch { } } catch { continue; }
                    string key = path ?? "pid:" + pid;
                    if (!apps.TryGetValue(key, out var app)) apps[key] = app = (path, new List<AudioSessionControl>());
                    app.list.Add(s);
                }
            }
            catch (Exception ex) { CrashLog.Write("island sound apps", ex); }
            return apps.Values.Select(a => (a.path, a.list)).ToList();
        }

        void IAudioSessionEventsHandler.OnVolumeChanged(float volume, bool isMuted) => Queue(rebuild: false);
        void IAudioSessionEventsHandler.OnDisplayNameChanged(string displayName) { }
        void IAudioSessionEventsHandler.OnIconPathChanged(string iconPath) { }
        void IAudioSessionEventsHandler.OnChannelVolumeChanged(uint channelCount, IntPtr newVolumes, uint channelIndex) { }
        void IAudioSessionEventsHandler.OnGroupingParamChanged(ref Guid groupingId) { }
        void IAudioSessionEventsHandler.OnStateChanged(AudioSessionState state) => Queue(rebuild: true);
        void IAudioSessionEventsHandler.OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) => Queue(rebuild: true);

        public void Dispose()
        {
            _gone = true;
            _meter.Stop();
            try { _device?.Dispose(); _enumerator?.Dispose(); } catch { }
            _device = null;
        }
    }
}
