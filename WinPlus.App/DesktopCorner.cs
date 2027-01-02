using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The desktop's files from the left edge: when the mouse reaches the left edge of a screen right above the
    /// taskbar, where the desktop shows, a tab slides out; a click on it opens the panel with everything on the
    /// desktop (<see cref="DesktopPanel"/>). It slides back once the mouse has left it for a moment. Ctrl+Alt+D opens
    /// the panel from anywhere. Runs with the widgets' feature, with its own switch on the Widgets page.
    ///
    /// How it knows the mouse is there (it used to ask where the mouse was many times a second): on each screen, a
    /// window one pixel wide on that strip, kept on the desktop under every window (as the widgets are). The mouse
    /// reaches it only where the desktop shows: a program over that spot, or one filling the screen (a game, a
    /// video), gets the mouse itself, so the tab never comes out over them. Windows tells it when the mouse
    /// comes in; nothing is checked on a timer.
    /// </summary>
    internal static class DesktopCorner
    {
        private const string Key = @"Software\WinPlus\Widgets";

        private static readonly DispatcherTimer Reload = new() { Interval = TimeSpan.FromMilliseconds(300) };
        // The tab goes back a moment after the mouse left it and its strip (once, not a repeating check).
        private static readonly DispatcherTimer Away = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private static readonly List<FileSystemWatcher> Watchers = new();
        private static readonly List<EdgeStrip> Strips = new();
        private static CornerCard? _card;
        private static DesktopPanel? _panel;
        private static bool _running, _hooked;

        public static bool Enabled
        {
            get => Read("DesktopCorner", 1) != 0;
            set
            {
                Write("DesktopCorner", value ? 1 : 0);
                Apply();
            }
        }

        /// <summary>On with the widgets' feature and its own switch; off otherwise.</summary>
        public static void Apply()
        {
            if (Enabled && Features.IsOn("deskwidgets")) Start(); else Stop();
        }

        /// <summary>The panel stays when you click outside it.</summary>
        public static bool Pinned
        {
            get => Read("DesktopPanelPinned", 0) != 0;
            set => Write("DesktopPanelPinned", value ? 1 : 0);
        }

        // ---- The shortcut: opens (or closes) the panel from anywhere ----------------------------------

        private const int HotkeyId = 0xB202;
        /// <summary>Ctrl + Alt + D until the user picks another.</summary>
        public const uint DefaultMods = HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT, DefaultKey = 0x44 /* D */;
        public static uint HotkeyMods => (uint)Read("PanelMods", (int)DefaultMods);
        public static uint HotkeyKey => (uint)Read("PanelKey", (int)DefaultKey);
        public static bool HasHotkey => HotkeyKey != 0;
        public static string HotkeyText => HasHotkey ? HotkeyManager.KeyText(HotkeyMods, HotkeyKey) : "";
        /// <summary>Did Windows refuse the shortcut (another program has it)?</summary>
        public static bool HotkeyFailed { get; private set; }

        private static System.Windows.Interop.HwndSource? _window;
        private static bool _registered;

        public static void Init(System.Windows.Interop.HwndSource window)
        {
            if (_window != null) return;
            _window = window;
            window.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == 0x0312 /* WM_HOTKEY */ && wParam.ToInt32() == HotkeyId)
                {
                    handled = true;
                    if (_running) Toggle(_card ??= NewCard());
                }
                return IntPtr.Zero;
            });
            RegisterKey();
        }

        public static void SetHotkey(uint mods, uint vk)
        {
            Write("PanelMods", (int)mods);
            Write("PanelKey", (int)vk);
            RegisterKey();
        }

        /// <summary>Lets go of the shortcut for a moment (while a new one is being picked).</summary>
        public static void PauseKey()
        {
            if (_window == null || !_registered) return;
            UnregisterHotKey(_window.Handle, HotkeyId);
            _registered = false;
        }

        /// <summary>The shortcut on while the corner runs (with the widgets), off otherwise.</summary>
        public static void RegisterKey()
        {
            PauseKey();
            HotkeyFailed = false;
            if (_window == null || !_running || !HasHotkey) return;
            _registered = RegisterHotKey(_window.Handle, HotkeyId, HotkeyMods | 0x4000 /* MOD_NOREPEAT */, HotkeyKey);
            HotkeyFailed = !_registered;
        }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public static void Start()
        {
            if (_running || !Enabled) return;
            _running = true;
            RegisterKey();
            if (!_hooked)
            {
                _hooked = true;
                Reload.Tick += (_, _) => { Reload.Stop(); Refresh(); };
                Away.Tick += (_, _) => { Away.Stop(); _card?.SlideOut(); };
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(PlaceStrips));
                TaskbarSettings.Changed += () => Application.Current?.Dispatcher.BeginInvoke(new Action(PlaceStrips));   // Wibn's taskbar moved the strip's foot
            }
            PlaceStrips();
            Watch();
            // The panel and its tiles (with their icons) ahead of time, so the first click opens it at once.
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { if (_running) Panel().Load(Items()); });
        }

        public static void Stop()
        {
            _running = false;
            PauseKey();
            Reload.Stop();
            Away.Stop();
            foreach (var strip in Strips) strip.Close();
            Strips.Clear();
            foreach (var w in Watchers) w.Dispose();
            Watchers.Clear();
            _card?.Close();
            _card = null;
            _panel?.Close();
            _panel = null;
        }

        // ---- The corner ---------------------------------------------------------------------------

        /// <summary>A strip on every screen's left edge, right above the taskbar (again when screens or the taskbar change).</summary>
        private static void PlaceStrips()
        {
            if (!_running) return;
            foreach (var strip in Strips) strip.Close();
            Strips.Clear();
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var strip = new EdgeStrip(screen);
                strip.Entered += () => OnEdge(screen);
                strip.Exited += OnLeft;
                strip.Show();
                Strips.Add(strip);
            }
        }

        /// <summary>The mouse reached the desktop's left edge on that screen: the tab comes out there.</summary>
        private static void OnEdge(System.Windows.Forms.Screen screen)
        {
            Away.Stop();
            if (FullscreenOn(screen)) return;
            var card = _card ??= NewCard();
            if (!card.Shown) card.SlideIn(screen);
        }

        private static void OnLeft() => Away.Start();

        /// <summary>The strip's foot: the bottom of the screen's free area, above Wibn's taskbar even when it keeps no room.</summary>
        internal static int FootOf(System.Windows.Forms.Screen screen)
        {
            var whole = screen.Bounds;
            int bottom = screen.WorkingArea.Bottom;
            try { bottom = Math.Min(bottom, whole.Bottom - TaskbarHost.UncountedEdges(whole).bottom); } catch { }
            return bottom;
        }

        private static CornerCard NewCard()
        {
            var card = new CornerCard();
            card.MouseEnter += (_, _) => Away.Stop();
            card.MouseLeave += (_, _) => Away.Start();
            card.Clicked += () =>
            {
                card.SlideOut();
                Toggle(card);
            };
            return card;
        }

        /// <summary>A program filling that screen (a game, a video) in front: no card over it.</summary>
        private static bool FullscreenOn(System.Windows.Forms.Screen screen)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == GetShellWindow()) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
            if (!GetWindowRect(fg, out var r)) return false;
            var b = screen.Bounds;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
        }

        // ---- The panel ----------------------------------------------------------------------------

        private static void Toggle(Window opener)
        {
            if (_panel?.IsVisible == true) { _panel.HideIt(); return; }
            var panel = Panel(opener);
            panel.Load(Items());
            panel.ShowCentered();
        }

        private static DesktopPanel Panel(Window? opener = null)
        {
            if (_panel == null)
            {
                _panel = new DesktopPanel(Colors.Transparent, opener ?? (_card ??= NewCard()));
                _panel.PinChanged += pinned => Pinned = pinned;
                var made = _panel;
                made.Closed += (_, _) => { if (_panel == made) _panel = null; };
            }
            _panel.ShowPinned(Pinned);
            return _panel;
        }

        // ---- The desktop's files ----------------------------------------------------------------

        private static IEnumerable<string> Folders() =>
            new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }
                .Select(Environment.GetFolderPath).Where(d => d.Length > 0 && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);

        /// <summary>What the desktop shows: by kind in the user's order (programs, games, folders, files…), then by name; no hidden or system ones.</summary>
        internal static List<string> Items()
        {
            var list = new List<string>();
            foreach (var dir in Folders())
            {
                try
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                    {
                        try
                        {
                            var a = File.GetAttributes(path);
                            if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                            list.Add(path);
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return list
                .OrderBy(DesktopKinds.Rank)
                .ThenBy(DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>Like the desktop: shortcuts without ".lnk" / ".url".</summary>
        internal static string DisplayName(string path)
        {
            string ext = Path.GetExtension(path);
            return ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        }

        private static void Watch()
        {
            if (Watchers.Count > 0) return;
            foreach (var dir in Folders())
            {
                try
                {
                    var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes };
                    FileSystemEventHandler changed = (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => { Reload.Stop(); Reload.Start(); });
                    w.Created += changed;
                    w.Deleted += changed;
                    w.Changed += changed;
                    w.Renamed += (s, e) => changed(s, e);
                    w.EnableRaisingEvents = true;
                    Watchers.Add(w);
                }
                catch { }
            }
        }

        private static void Refresh()
        {
            if (!_running) return;
            var items = Items();
            _panel?.Load(items);   // even while hidden: it's ready (and quick) the next time
        }

        // ---- Settings -----------------------------------------------------------------------------

        private static int Read(string name, int fallback)
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(name) is int v ? v : fallback; }
            catch { return fallback; }
        }

        private static void Write(string name, int value)
        {
            try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue(name, value, RegistryValueKind.DWord); }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }

    /// <summary>
    /// The tab that comes out of the left edge of the screen, right above the taskbar: narrow,
    /// straight, with "Desktop" written up its length. It slides out from behind the edge and
    /// slides back. Always on top, never takes the keyboard.
    /// </summary>
    internal sealed class CornerCard : Window
    {
        public const double TabWidth = 40, TabHeight = 150;
        private const double Hidden = -(TabWidth + 4);   // all of it behind the screen's edge
        private static readonly Brush Edge = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

        private readonly SolidColorBrush _ink = new(Color.FromRgb(0xF2, 0xF3, 0xF5));
        private readonly Border _tab;
        private readonly TranslateTransform _slide = new(Hidden, 0);
        private IntPtr _hwnd;

        public event Action? Clicked;
        public bool Shown { get; private set; }

        /// <summary>Where it is on the screen (real pixels).</summary>
        public DesktopCorner.RECT ScreenRect
        {
            get
            {
                DesktopCorner.RECT r = default;
                if (_hwnd != IntPtr.Zero) GetWindowRect(_hwnd, out r);
                return r;
            }
        }

        public CornerCard()
        {
            Title = "Wibn desktop tab";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = TabWidth + 8;
            Height = TabHeight + 4;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            // Just "Desktop", up the tab (read from the bottom).
            var line = new TextBlock
            {
                Text = Lang.T("سطح المكتب"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _ink,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                FlowDirection = Lang.Flow, LayoutTransform = new RotateTransform(-90),
            };

            _tab = new Border
            {
                Width = TabWidth, Height = TabHeight,
                // The widgets' look (matte black and its see-through amount, or their color), as the taskbar and the island.
                CornerRadius = new CornerRadius(0, 10, 10, 0), Background = WidgetTheme.Fill,
                BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 1, 1), Child = line, Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransform = _slide,
            };
            if (WidgetTheme.IsLight) _ink.Color = Color.FromRgb(0x1C, 0x1C, 0x1E);
            Content = new Grid { Background = Brushes.Transparent, Children = { _tab } };
            // Windows' blur behind it (if on), following its slide.
            Backdrop.For(this, () => new[] { Backdrop.Box(_tab, 10) })?.Watch(_slide);
            EdgeLight.Attach(_tab, 10);   // its edge lights up around the mouse

            _tab.MouseLeftButtonUp += (_, e) => { e.Handled = true; Clicked?.Invoke(); };
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
                SetWindowLongPtr(_hwnd, -20, new IntPtr((ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */) & ~0x40000L /* APPWINDOW */));
            };
        }

        /// <summary>Swings out of the left edge of that screen, its foot right on the taskbar.</summary>
        public void SlideIn(System.Windows.Forms.Screen screen)
        {
            Shown = true;
            if (!IsVisible)
            {
                _slide.BeginAnimation(TranslateTransform.XProperty, null);
                _slide.X = Hidden;
                Show();
            }
            using (new ScreenCapture.DpiScope())
            {
                var area = screen.WorkingArea;
                double scale = ScaleOf(area.Left + 1, area.Bottom - 1);
                int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale);
                SetWindowPos(_hwnd, new IntPtr(-1) /* TOPMOST */, screen.Bounds.Left, DesktopCorner.FootOf(screen) - h, w, h, 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOW */);
            }
            Move(0, 240, EasingMode.EaseOut);
        }

        public void SlideOut()
        {
            if (!Shown) return;
            Shown = false;
            var move = Move(Hidden, 180, EasingMode.EaseIn);
            move.Completed += (_, _) => { if (!Shown) Hide(); };
        }

        private DoubleAnimation Move(double x, int ms, EasingMode mode)
        {
            var a = new DoubleAnimation(x, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = mode } };
            _slide.BeginAnimation(TranslateTransform.XProperty, a);
            return a;
        }

        /// <summary>The screen scale (1 = 100%) of the monitor at that point (real pixels).</summary>
        internal static double ScaleOf(int x, int y)
        {
            try
            {
                IntPtr mon = MonitorFromPoint(new DesktopCorner.POINT { X = x, Y = y }, 2 /* NEAREST */);
                if (GetDpiForMonitor(mon, 0, out uint dpiX, out _) == 0 && dpiX > 0) return dpiX / 96.0;
            }
            catch { }
            return 1;
        }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out DesktopCorner.RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(DesktopCorner.POINT p, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    }

    /// <summary>
    /// One pixel wide on a screen's left edge, as tall as the tab, right above the taskbar: nearly clear (clear pixels
    /// let the mouse through), on the desktop under every window (owned by it, like the widgets), never activated.
    /// Where a window covers it, that window gets the mouse instead: so it hears the mouse only on the bare desktop.
    /// </summary>
    internal sealed class EdgeStrip : Window
    {
        private readonly System.Windows.Forms.Screen _screen;
        private IntPtr _hwnd;
        private bool _ownMove;

        public event Action? Entered, Exited;

        public EdgeStrip(System.Windows.Forms.Screen screen)
        {
            _screen = screen;
            Title = "Wibn desktop edge";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 1;
            Height = CornerCard.TabHeight;
            MouseEnter += (_, _) => Entered?.Invoke();
            MouseLeave += (_, _) => Exited?.Invoke();
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
                SetWindowLongPtr(_hwnd, -20, new IntPtr((ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */) & ~0x40000L /* APPWINDOW */));
                IntPtr desktop = FindWindow("Progman", null);
                if (desktop != IntPtr.Zero) SetWindowLongPtr(_hwnd, -8 /* GWLP_HWNDPARENT */, desktop);
                HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
                Place();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Place));   // showing put it over the others
            };
        }

        /// <summary>Its spot (real pixels) and under every window.</summary>
        private void Place()
        {
            if (_hwnd == IntPtr.Zero) return;
            using (new ScreenCapture.DpiScope())
            {
                int foot = DesktopCorner.FootOf(_screen);
                int h = (int)Math.Round(CornerCard.TabHeight * CornerCard.ScaleOf(_screen.Bounds.Left + 1, foot - 1));
                _ownMove = true;
                SetWindowPos(_hwnd, (IntPtr)1 /* HWND_BOTTOM */, _screen.Bounds.Left, foot - h, 1, h, 0x0010 /* NOACTIVATE */);
                _ownMove = false;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0046 /* WM_WINDOWPOSCHANGING */ && !_ownMove)
            {
                // Never brought over other windows: it keeps its place in the order.
                var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                pos.flags |= 0x0004 /* SWP_NOZORDER */;
                Marshal.StructureToPtr(pos, lParam, false);
            }
            else if (msg == 0x0021 /* WM_MOUSEACTIVATE */)
            {
                handled = true;
                return (IntPtr)3;   // MA_NOACTIVATE
            }
            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)] private struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
