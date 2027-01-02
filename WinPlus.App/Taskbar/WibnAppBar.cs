using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// A taskbar window along the top or bottom of one screen. It keeps its part of the screen the
    /// official way (an "app bar", like Windows' own taskbar): maximized windows stop at it, and
    /// app bars on the same edge stack instead of covering each other.
    ///
    /// The window can be taller than the part it keeps ("headroom", toward the middle of the
    /// screen): room for icons that grow under the mouse. That part is see-through, so clicks
    /// there go to whatever is behind.
    ///
    /// States (set by <see cref="TaskbarHost"/>): shown and keeping its space; hidden and giving
    /// the space back (a window is maximized); or shown over the windows without keeping space
    /// (the mouse came to the screen's edge while hidden).
    /// </summary>
    internal class WibnAppBar : Window
    {
        public IntPtr Monitor { get; }
        public int Edge { get; }                 // ABE_TOP or ABE_BOTTOM
        protected double BarThickness;            // the part it keeps (device-independent pixels)

        /// <summary>Its thickness (device-independent pixels).</summary>
        public double Thickness => BarThickness;

        /// <summary>
        /// When it doesn't keep its part of the screen, Windows doesn't stack it after the other bars on
        /// its edge: this is how far from the edge it goes instead (the bars before it), in DIP.
        /// </summary>
        public double EdgeOffset { get; set; }
        protected double Headroom;                // extra see-through room toward the middle

        /// <summary>Explorer started again (after a crash or a restart); every bar hears it, so listeners may get it more than once.</summary>
        public static event Action? ExplorerRestarted;

        protected IntPtr Hwnd { get; private set; }
        private uint _callbackMessage, _taskbarCreated;
        private bool _registered, _fullscreenHere, _wantVisible = true, _wantReserve = true;
        private RECT _lastSet, _lastWindow;   // what was last asked for, so nothing is redone (and no bar answers another forever)

        public WibnAppBar(IntPtr monitor, int edge, double thickness, double headroom)
        {
            Monitor = monitor;
            Edge = edge;
            BarThickness = thickness;
            Headroom = headroom;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Title = "Wibn taskbar";

            // Start on its own screen, so WPF picks that screen's DPI before anything is laid out.
            var info = MonitorInfo(monitor);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = info.rcMonitor.Left; Top = info.rcMonitor.Top;
            Width = 10; Height = 10;

            SourceInitialized += OnSourceInitialized;
            // Only the window's own scale changing (it moved to another screen). WPF raises this event on an
            // Image too, while it's being measured, and it bubbles up to the window: answering that one
            // re-laid out the taskbar in the middle of a layout pass, and WPF ends the app at once for that
            // ("Unknown Hard Error", FailFast in PropagateResumeLayout: the crashes after start).
            DpiChanged += (_, e) => { if (e.Source != this) return; _lastSet = default; _lastWindow = default; Place(); };
            Closed += (_, _) => Unregister();
        }

        /// <summary>Screen pixels per device-independent pixel on this window's screen.</summary>
        protected double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            Hwnd = new WindowInteropHelper(this).Handle;
            // No Alt+Tab entry, and clicking it never takes the focus from the app you're in
            // (so the taskbar still knows which window was in front).
            long ex = ExStyle(Hwnd) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLongPtr(Hwnd, GWL_EXSTYLE, new IntPtr(ex));
            _callbackMessage = RegisterWindowMessage("WibnAppBarMessage");
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            HwndSource.FromHwnd(Hwnd)?.AddHook(WndProc);
            ApplyState();
        }

        /// <summary>
        /// Shown or not, and keeping its part of the screen or not: each on its own (hidden but keeping
        /// it, for a full-screen app; shown without keeping it, over a maximized window).
        /// </summary>
        /// <summary>
        /// On top of the "always on top" windows again (shown already): a full-screen game keeps itself on top and came
        /// over the bar after it was shown, so with a Start menu open the bar stayed behind the game.
        /// </summary>
        public void ToTop()
        {
            if (Hwnd != IntPtr.Zero && IsWindowVisible(Hwnd))
                SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public void SetState(bool visible, bool reserve)
        {
            _wantVisible = visible;
            _wantReserve = reserve;
            if (Hwnd != IntPtr.Zero) ApplyState();
            else if (visible || reserve)
            {
                // Made now (its window is needed to keep its part of the screen).
                Show();
                if (!visible) ApplyState(animate: false);   // WPF shows it as it's made: out of sight again, at once
            }
        }

        public bool Reserving => _registered;

        private static readonly Brush Catcher = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        /// <summary>
        /// The whole window takes the mouse, its see-through parts too (a 1-alpha background instead of a
        /// clear one). For a bar brought up from the screen's edge: otherwise the mouse, still at the edge,
        /// is over a see-through part of it (the space under a Mac-style dock, or the bar while it slides
        /// in), "leaves" the bar at once, and the bar goes down again: up and down, over and over.
        /// </summary>
        public bool CatchMouse
        {
            get => _catch;
            set { _catch = value; ApplyCatch(value); }
        }
        private bool _catch;

        /// <summary>Which parts take the mouse while brought up: the whole window here; a bar with gaps (the
        /// separate clock) only its parts, so the mouse over a gap is over nothing.</summary>
        protected virtual void ApplyCatch(bool on) => Background = on ? Catcher : Brushes.Transparent;

        protected static Brush CatchBrush => Catcher;

        /// <summary>
        /// Where along the window the bar really is (DIP, from the window's left), for the edge that brings
        /// it up: only these parts, not the empty space between them.
        /// </summary>
        public virtual List<(double from, double to)> Spans() => new() { (0, ActualWidth) };

        /// <summary>The window on the screen (pixels), or null before it's made.</summary>
        public RECT? ScreenRect() => Hwnd != IntPtr.Zero && GetWindowRect(Hwnd, out var r) ? r : null;

        public double PixelsPerDip => Scale;

        private void ApplyState() => ApplyState(animate: true);

        private void ApplyState(bool animate)
        {
            TaskbarDiag.Log($"state {Who}: visible {_wantVisible}, reserve {_wantReserve}, full screen here {_fullscreenHere}, registered {_registered}");
            bool reserve = _wantReserve;
            if (reserve && !_registered) { Register(); _lastSet = default; }
            else if (!reserve && _registered) Unregister();
            Place();
            bool show = _wantVisible && !_fullscreenHere;
            if (!animate || !_ready)
            {
                // Made just now, or put in its state at once: no movement.
                _ready = true;
                _shown = show;
                _slideVersion++;
                Slide.BeginAnimation(TranslateTransform.YProperty, null);
                Slide.Y = 0;
                ShowWindow(Hwnd, show ? SW_SHOWNOACTIVATE : SW_HIDE);
                if (show) SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                return;
            }
            if (show == _shown)
            {
                if (show) SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                return;
            }
            _shown = show;
            SlideTo(show);
        }

        // ---- Sliding out of sight (down, or up for a bar at the top) and back ---------------------------

        private bool _shown, _ready;
        private int _slideVersion;
        private TranslateTransform? _slide;

        protected TranslateTransform Slide
        {
            get
            {
                if (_slide == null)
                {
                    _slide = new TranslateTransform();
                    if (Content is UIElement content) content.RenderTransform = _slide;
                }
                return _slide;
            }
        }

        private void SlideTo(bool show)
        {
            int version = ++_slideVersion;
            double away = (BarThickness + Headroom + 4) * (Edge == ABE_TOP ? -1 : 1);
            bool animations = SystemParameters.ClientAreaAnimation;   // Windows' "animation effects" setting
            var slide = Slide;
            if (show)
            {
                double from = slide.Y;                 // from where it is (it may be on its way out)
                if (Math.Abs(from) < 0.5) from = away;
                ShowWindow(Hwnd, SW_SHOWNOACTIVATE);
                SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                if (!animations) { slide.BeginAnimation(TranslateTransform.YProperty, null); slide.Y = 0; return; }
                var up = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop,
                };
                up.Completed += (_, _) => { if (version == _slideVersion) slide.Y = 0; };
                slide.Y = 0;
                slide.BeginAnimation(TranslateTransform.YProperty, up);
            }
            else
            {
                if (!animations) { ShowWindow(Hwnd, SW_HIDE); return; }
                var down = new DoubleAnimation(slide.Y, away, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                };
                down.Completed += (_, _) =>
                {
                    if (version != _slideVersion) return;   // shown again meanwhile
                    ShowWindow(Hwnd, SW_HIDE);
                    slide.BeginAnimation(TranslateTransform.YProperty, null);
                    slide.Y = 0;
                };
                slide.BeginAnimation(TranslateTransform.YProperty, down);
            }
        }

        private void Register()
        {
            var abd = Data();
            abd.uCallbackMessage = _callbackMessage;
            AppBarMsg(ABM_NEW, ref abd, "ABM_NEW");
            _registered = true;
        }

        private void Unregister()
        {
            if (!_registered || Hwnd == IntPtr.Zero) return;
            var abd = Data();
            AppBarMsg(ABM_REMOVE, ref abd, "ABM_REMOVE");
            _registered = false;
        }

        /// <summary>A message to Windows' app bar list, timed (diagnostics: a slow answer is noted).</summary>
        private string Who => $"{(Edge == ABE_TOP ? "top" : "bottom")} bar {Monitor.ToInt64():X}";
        private void AppBarMsg(int msg, ref APPBARDATA abd, string name)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SHAppBarMessage(msg, ref abd);
            if (sw.ElapsedMilliseconds >= 15) TaskbarDiag.Log($"SLOW {name} {Who}: {sw.ElapsedMilliseconds} ms");
        }

        private APPBARDATA Data() => new() { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = Hwnd, uEdge = Edge };

        /// <summary>Works out its place on the screen (asking Windows for the space if it keeps it) and moves there.</summary>
        protected void Place()
        {
            if (Hwnd == IntPtr.Zero) return;
            var screen = MonitorInfo(Monitor).rcMonitor;
            double scale = Scale;
            int thick = (int)Math.Ceiling(BarThickness * scale);
            int room = (int)Math.Ceiling(Headroom * scale);

            RECT bar = screen;
            if (!_registered)
            {
                int offset = (int)Math.Round(EdgeOffset * scale);
                if (Edge == ABE_TOP) bar.Top += offset; else bar.Bottom -= offset;
            }
            if (Edge == ABE_TOP) bar.Bottom = bar.Top + thick; else bar.Top = bar.Bottom - thick;

            if (_registered)
            {
                // Windows moves it past app bars already on this edge (e.g. an extra taskbar under the main one).
                var abd = Data();
                abd.rc = bar;
                AppBarMsg(ABM_QUERYPOS, ref abd, "ABM_QUERYPOS");
                if (Edge == ABE_TOP) abd.rc.Bottom = abd.rc.Top + thick; else abd.rc.Top = abd.rc.Bottom - thick;
                if (!Same(abd.rc, _lastSet))
                {
                    AppBarMsg(ABM_SETPOS, ref abd, "ABM_SETPOS");
                    _lastSet = abd.rc;
                }
                bar = abd.rc;
            }

            // The window: the bar plus the see-through room toward the middle of the screen.
            int top = Edge == ABE_TOP ? bar.Top : bar.Top - room;
            var window = new RECT { Left = bar.Left, Top = top, Right = bar.Right, Bottom = top + thick + room };
            if (Same(window, _lastWindow)) return;
            _lastWindow = window;
            SetWindowPos(Hwnd, HWND_TOPMOST, window.Left, window.Top, window.Width, window.Height, SWP_NOACTIVATE);
            OnPlaced();
        }

        /// <summary>The window moved or changed size (the content lays itself out again).</summary>
        protected virtual void OnPlaced() { }

        private static bool Same(RECT a, RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == _callbackMessage && _callbackMessage != 0)
            {
                switch (wParam.ToInt32())
                {
                    case ABN_POSCHANGED:
                        TaskbarDiag.Log($"ABN_POSCHANGED {Who}");
                        Place();   // another app bar on this edge came, went or changed size
                        break;
                    case ABN_FULLSCREENAPP:
                        // A full-screen app (a game, a video) opened or closed. Windows tells every app bar;
                        // only the one on that app's screen steps aside.
                        bool fullscreen = lParam != IntPtr.Zero;
                        IntPtr front = GetForegroundWindow();
                        TaskbarDiag.Log($"ABN_FULLSCREENAPP {(fullscreen ? "on" : "off")} {Who}, front {ClassOf(front)} on {MonitorFromWindow(front, MONITOR_DEFAULTTONEAREST).ToInt64():X}");
                        if (!fullscreen || MonitorFromWindow(front, MONITOR_DEFAULTTONEAREST) == Monitor)
                        {
                            _fullscreenHere = fullscreen;
                            ApplyState();
                        }
                        break;
                }
                handled = true;
            }
            else if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                // Explorer restarted and forgot all app bars: ask for the space again.
                _registered = false;
                _lastSet = default;
                _lastWindow = default;
                ApplyState();
                ExplorerRestarted?.Invoke();
            }
            else if (msg == 0x0047 /* WM_WINDOWPOSCHANGED */ && _registered)
            {
                // Tell Windows when it moves, as app bars must.
                var abd = Data();
                AppBarMsg(ABM_WINDOWPOSCHANGED, ref abd, "ABM_WINDOWPOSCHANGED");
            }
            return IntPtr.Zero;
        }

        /// <summary>The bar's own part of the window (without the headroom), for placing its content.</summary>
        protected VerticalAlignment BarSide => Edge == ABE_TOP ? VerticalAlignment.Top : VerticalAlignment.Bottom;
    }
}
