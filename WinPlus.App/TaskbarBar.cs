using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace WinPlus
{
    /// <summary>
    /// One of Wibn's taskbars (one per screen): Start, search and task view, the apps,
    /// then the status icons, the clock and the "show desktop" corner. It never takes the
    /// focus from the window you're working in, so clicking an app's button can minimize it.
    /// </summary>
    internal sealed class TaskbarBar : Window
    {
        public const string WindowTitle = "Wibn Taskbar";

        /// <summary>Windows asking for attention (flashing orange on Windows' taskbar).</summary>
        public static readonly HashSet<IntPtr> Flashing = new();

        private readonly bool _primary;
        private IntPtr _hwnd;
        private double _scale = 1;
        private CustomTaskbar.RECT _strip, _monitor, _placed;
        private bool _vertical, _top, _shown, _built;
        private int _shellMsg;

        private readonly Grid _root = new();
        private readonly Grid _host = new();                 // the window's content (the glass's untransformed parent)
        private readonly Border _card = new();               // the bar's background: glass, a color, or see-through
        private readonly List<LiquidGlass> _glasses = new();   // one per piece (two when the clock has its own bar)
        private Border? _appsCard, _trayCard;                  // the two pieces, when split
        private ClockBar? _clockWin;                           // the clock's piece on another edge
        private FrameworkElement? _trayInside;                 // what's in the clock's piece (the clock, status, icons)
        private CustomTaskbar.RECT _full;                      // where it would be at full length (the widgets line up with this)
        private readonly DispatcherTimer _glassSoon = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly DispatcherTimer _glassCheck = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer _wallpaper = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        private double _radius;
        private StackPanel _apps = new();
        private readonly Dictionary<string, AppButton> _buttons = new();
        private string _signature = "";
        private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _soon = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(80) };
        private TextBlock? _time, _date, _net, _vol, _bat;
        private FrameworkElement? _clock;

        // Looks (worked out in ApplyLook)
        internal readonly SolidColorBrush Ink = new(Colors.White), Hover = new(Colors.Transparent), Pressed = new(Colors.Transparent), ActiveBack = new(Colors.Transparent);
        internal static readonly SolidColorBrush Accent = new(Color.FromRgb(0x4C, 0xC2, 0xFF));
        internal static readonly SolidColorBrush FlashBack = new(Color.FromArgb(0x80, 0xFF, 0x95, 0x00));
        internal double ButtonSize = 40, IconPx = 24;
        internal bool Vertical => _vertical;
        internal bool AtTop => _top;
        /// <summary>The screen it's on, and where it is now (screen pixels; empty until placed).</summary>
        internal CustomTaskbar.RECT Monitor => _monitor;
        internal CustomTaskbar.RECT Placed => _placed;
        /// <summary>Where it would be at its full length (not shortened by dragging its ends).</summary>
        internal CustomTaskbar.RECT FullPlaced => _placed.Width == 0 ? default : _full;
        /// <summary>The apps and the clock on two bars of their own (horizontal bars only).</summary>
        private bool SplitOn => CustomTaskbar.Split && !_vertical;
        /// <summary>The clock's piece is on another edge than the apps, in its own window.</summary>
        private bool ClockApart => SplitOn && CustomTaskbar.ClockApartEdge(_top ? 1 : 0) >= 0;
        /// <summary>The clock's piece is at the top of the screen (for the arrow's panel, which opens away from it).</summary>
        internal bool ClockAtTop => ClockApart ? CustomTaskbar.ClockEdge == 1 : _top;
        /// <summary>Where the clock's own bar is (empty unless it's apart and showing).</summary>
        internal CustomTaskbar.RECT ClockPlaced => _clockWin?.Placed ?? default;
        /// <summary>Where the clock's own bar is (or goes when it comes back), even while it's hidden.</summary>
        internal CustomTaskbar.RECT ClockSpot => _clockLast;
        internal CustomTaskbar.RECT PlacedRect => _placed;
        /// <summary>The clock is on a bar of its own, on the screen.</summary>
        internal bool ClockOnItsOwn => ClockApart && _clockWin != null && _clockWin.IsVisible && _clockLast.Width > 0;
        /// <summary>Where the bar (its apps' piece) is, screen pixels (kept while it's hidden too).</summary>
        internal CustomTaskbar.RECT AppsSpot => _placed;
        /// <summary>Hidden only because the window in front is under it: the info bars beside it stay.</summary>
        internal bool CoverHidden, ClockCoverHidden;
        /// <summary>The shape that's used: split bars are always floating pieces.</summary>
        private int ShapeNow => SplitOn ? 1 : CustomTaskbar.Shape;

        public TaskbarBar(bool primary)
        {
            _primary = primary;
            Title = WindowTitle;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            AllowsTransparency = true;   // really see-through, and the glass is drawn by Wibn (like the widgets)
            AllowDrop = true;
            _card.Child = _root;
            _host.Children.Add(_card);
            Content = _host;
            FlowDirection = WindowsIsRtl() ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            TaskbarApps.Ours.Add(_hwnd);
            long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (IntPtr)(ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            int yes = 1;
            DwmSetWindowAttribute(_hwnd, DWMWA_EXCLUDED_FROM_PEEK, ref yes, 4);
            var src = HwndSource.FromHwnd(_hwnd);
            src.AddHook(WndProc);
            _scale = src.CompositionTarget.TransformToDevice.M11;

            if (_primary)
            {
                _shellMsg = RegisterWindowMessage("SHELLHOOK");
                RegisterShellHookWindow(_hwnd);
            }

            _refresh.Tick += (_, _) => RefreshApps();
            _glassSoon.Tick += (_, _) => { _glassSoon.Stop(); StartGlass(); };
            _glassCheck.Tick += (_, _) => { try { CheckGlass(); } catch (Exception ex) { CrashLog.Write("taskbar glass check", ex); } };
            _glassCheck.Start();
            _wallpaper.Tick += (_, _) => { foreach (var g in _glasses) g.Refresh(); };   // wallpaper slideshows
            InputLang.Changed += ShowLang;
            TrayHost.Changed += RefreshTray;
            _soon.Tick += (_, _) => { _soon.Stop(); CustomTaskbar.RefreshAll(); };
            Status.Updated += ShowStatus;
            LiquidGlass.GpuBack += OnGpuBack;
            ContextMenuOpening += (_, e) => e.Handled = true;
            MouseRightButtonUp += (s, e) =>
            {
                if (e.OriginalSource == _root || e.OriginalSource == _card || e.OriginalSource == _appsCard || e.OriginalSource == _trayCard
                    || e.OriginalSource is Grid or DockPanel or StackPanel)
                {
                    if (SplitOn && Within(e.OriginalSource, _trayCard)) ClockMenu(_trayCard!); else BarMenu();
                    e.Handled = true;
                }
            };
            Drop += OnDrop;
            HookEndDrag();
            HookPieceDrag(this);   // before moving the bar: a press on a piece's end makes it longer instead
            HookMoveDrag();
        }

        // ---- Place and look ---------------------------------------------------------------------

        /// <summary>Called by the manager four times a second: where it goes and whether it shows.</summary>
        /// <param name="clockVisible">The clock's own bar (on the other edge) shows: over a full-screen app it comes
        /// on its own when the mouse goes to its edge. Null = with the bar.</param>
        public void Place(CustomTaskbar.RECT strip, CustomTaskbar.RECT monitor, bool visible, CustomTaskbar.RECT windowsTray, bool slide = false, bool overFullscreen = false, bool? clockVisible = null)
        {
            // Being dragged to another edge: it stays exactly as it is until it's let go (hiding or moving it
            // now would take the mouse away from the drag and drop it somewhere it wasn't meant to go).
            if (_movingBar) return;
            UpdateAppBar(windowsTray, monitor);
            bool vertical = strip.Height > strip.Width;
            bool top = !vertical && strip.Top <= monitor.Top + 1;
            if (!_built || !Same(strip, _strip) || vertical != _vertical || top != _top)
            {
                _strip = strip; _monitor = monitor; _vertical = vertical; _top = top;
                ApplyLook();
            }

            if (!visible)
            {
                if (_shown)
                {
                    TaskbarPreview.HideNow();
                    CloseFlyout();
                    if (slide) SlideTo(1);   // goes down off the screen, then hides
                    else HideNow();
                }
                ShowClock(clockVisible ?? false, slide, overFullscreen);
                return;
            }
            bool first = !_shown;
            if (first)
            {
                _slide = slide ? 1 : 0;   // comes up from the screen's edge
                Show(); _shown = true; _refresh.Start();
                // Its live glass stayed while it was hidden (see HideNow), at the size it had then. An app that opened
                // meanwhile (often the very window that hid the bar, a video over it) made the apps' piece longer,
                // but a hidden bar's glass isn't resized: back up, the glass was short and the last icons stood
                // past its ends. Now it takes the pieces' sizes as they are as soon as the bar is back.
                if (CustomTaskbar.Look == 0 && _glasses.Count > 0) ResizeGlassSoon();
            }
            SlideTo(0);
            var r = first || _placed.Width == 0 ? Target() : _placed;
            if (first || !Same(r, _placed))
            {
                bool endsMoved = !Same(r, _placed);
                _placed = r;
                MoveWindow();
                if (endsMoved) CustomTaskbar.WidgetsFollowSoon();
                // Just up: a new glass. Only longer or shorter (the dock as apps open): the glass takes the new size
                // where it is (the live glass follows its window by itself), not away for a moment.
                if (_slide == 0) { if (first) RestartGlass(); else ResizeGlassSoon(); }
            }
            // Full-screen apps (games, videos) often put themselves on top of everything too:
            // the bar keeps coming back above them while it's showing.
            else if (overFullscreen && _slideClock == null)
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | 0x2 /* NOMOVE */ | 0x1 /* NOSIZE */);
            if (first) RefreshApps();
            ShowClock(clockVisible ?? true, slide, overFullscreen);
            PlaceClock();
        }

        // ---- Longer pieces (split taskbar): drag a piece's end ---------------------------------------------
        //
        // The apps' piece: both ends when it's in the middle (it grows both ways), its right end when it's
        // at the start. The clock's piece: its left end (it stays at the right). Never shorter than what's
        // on it; a double-click on the end makes it just that long again.

        private Border? _lenPiece;
        private bool _lenPending, _lenDragging;
        private int _lenSide;                 // -1 = left end, 1 = right end
        private double _lenFromX, _lenFromWidth;

        /// <summary>The pieces take their saved lengths (after a change on another screen's bar too).</summary>
        internal void ApplyPieceLengths()
        {
            if (_appsCard == null || _trayCard == null) return;
            _appsCard.MinWidth = CustomTaskbar.AppsLength;
            _trayCard.MinWidth = CustomTaskbar.ClockLength;
            FitAppsPiece();
            AlignClock();
            PlaceClock();
        }

        /// <summary>
        /// The rule for the apps' piece of a split bar: as long as what's on it (Start, then one button's width for each
        /// app), never shorter than the length it was given, never longer than the bar has room for. Set here, right when
        /// an app opens or closes, and its glass takes the new length at once (it used to be left to WPF's own sizing,
        /// and the glass didn't always follow: the icons went past its ends).
        /// </summary>
        private void FitAppsPiece()
        {
            if (_appsCard?.Child is not FrameworkElement content || _lenDragging) return;
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double want = Math.Max(CustomTaskbar.AppsLength, content.DesiredSize.Width + _appsCard.Padding.Left + _appsCard.Padding.Right);
            if (_placed.Width > 0)
            {
                double max = MaxPieceLength(_appsCard);
                if (max > 0) want = Math.Min(want, max);
            }
            want = Math.Ceiling(want);
            if (_appsCard.Width == want) return;
            _appsCard.Width = want;
            if (CustomTaskbar.Look == 0) ResizeGlassSoon();
        }

        /// <summary>In a clock piece longer than what's in it: the clock on the right, the left, or in the middle.</summary>
        private void AlignClock()
        {
            if (_trayInside == null || !SplitOn) return;
            _trayInside.HorizontalAlignment = CustomTaskbar.ClockAlign switch
            {
                1 => HorizontalAlignment.Left,
                2 => HorizontalAlignment.Center,
                _ => HorizontalAlignment.Right,
            };
        }

        /// <summary>The clock piece's right-click menu: where the clock sits in it, then the bar's menu.</summary>
        private void ClockMenu(UIElement target)
        {
            var menu = NewMenu();
            var place = new MenuItem { Header = Lang.T("مكان الساعة في التاسك بار") };
            foreach (var (name, v) in new[] { ("يمين", 0), ("يسار", 1), ("الوسط", 2) })
            {
                int value = v;
                var i = Item(Lang.T(name), () => CustomTaskbar.ClockAlign = value);
                i.IsCheckable = true;
                i.IsChecked = CustomTaskbar.ClockAlign == value;
                place.Items.Add(i);
            }
            menu.Items.Add(LockToggle());
            place.IsEnabled = !CustomTaskbar.Locked;   // locked: the clock stays where it is
            menu.Items.Add(place);
            if (ClockApart)
            {
                // On its own edge: at its right or left end (the info bar beside it takes the rest).
                var side = new MenuItem { Header = Lang.T("جهة تاسك بار الساعة") };
                foreach (var (name, v) in new[] { ("يمين", 0), ("يسار", 1) })
                {
                    int value = v;
                    var i = Item(Lang.T(name), () => CustomTaskbar.ClockSide = value);
                    i.IsCheckable = true;
                    i.IsChecked = CustomTaskbar.ClockSide == value;
                    side.Items.Add(i);
                }
                side.IsEnabled = !CustomTaskbar.Locked;
                menu.Items.Add(side);
            }
            menu.Items.Add(CoverToggle());
            menu.Items.Add(StreamsToggle());
            menu.Items.Add(InkMenu());
            menu.Items.Add(DateMenu());
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.T("إعدادات تاسك بار Wibn"), () => (Application.Current as App)?.ShowTaskbarSettings(), "\uE713"));
            menu.Items.Add(Item(Lang.T("مدير المهام"), () => TaskbarApps.Launch("taskmgr.exe"), "\uE9D9"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.T("رجّع تاسك بار ويندوز"), () => CustomTaskbar.Enabled = false, "\uE7E8"));
            OpenMenu(menu, target, atMouse: true);
        }

        /// <summary>Which piece's end is under the mouse (screen pixels), and which end.</summary>
        private (Border? Piece, int Side) PieceEndAt(Window w, Point screen)
        {
            if (!SplitOn || _appsCard == null || _trayCard == null || CustomTaskbar.Locked) return (null, 0);
            double zone = EndZone * _scale;
            bool center = CustomTaskbar.Align == 0;
            foreach (var piece in new[] { _appsCard, _trayCard })
            {
                if (Window.GetWindow(piece) != w || !piece.IsVisible || piece.ActualWidth < 4) continue;
                var a = piece.PointToScreen(new Point(0, 0));
                var z = piece.PointToScreen(new Point(piece.ActualWidth, piece.ActualHeight));
                double l = Math.Min(a.X, z.X), r = Math.Max(a.X, z.X), t = Math.Min(a.Y, z.Y), b = Math.Max(a.Y, z.Y);
                if (screen.Y < t || screen.Y > b) continue;
                bool atLeft = Math.Abs(screen.X - l) <= zone, atRight = Math.Abs(screen.X - r) <= zone;
                if (piece == _trayCard)
                {
                    // Its inner end: the left one, or the right one when it's on its own at the left of its edge.
                    if (ClockApart && CustomTaskbar.ClockSide == 1) { if (atRight) return (piece, 1); }
                    else if (atLeft) return (piece, -1);
                    continue;
                }
                if (atRight) return (piece, 1);
                if (atLeft && center) return (piece, -1);
            }
            return (null, 0);
        }

        private void HookPieceDrag(Window w)
        {
            w.PreviewMouseMove += (_, e) =>
            {
                var at = w.PointToScreen(e.GetPosition(w));
                if (_lenDragging && _lenPiece != null)
                {
                    // Out = longer. The apps' piece in the middle grows both ways, so twice the move.
                    double moved = (at.X - _lenFromX) * _lenSide / _scale;
                    if (_lenPiece == _appsCard && CustomTaskbar.Align == 0) moved *= 2;
                    _lenPiece.MinWidth = Math.Clamp(_lenFromWidth + moved, 0, MaxPieceLength(_lenPiece));
                    if (_lenPiece == _trayCard)
                    {
                        PlaceClock();
                        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SnapClockToWidgets();   // Shift: as wide as the nearest widget
                    }
                    e.Handled = true;
                    return;
                }
                if (_lenPending && e.LeftButton == MouseButtonState.Pressed && Math.Abs(at.X - _lenFromX) > 3 * _scale && _lenPiece != null)
                {
                    _lenDragging = true;
                    _lenFromWidth = _lenPiece.ActualWidth;
                    if (_lenPiece == _appsCard) _appsCard.Width = double.NaN;   // its length follows the drag (MinWidth) until it's let go   // from what it really is now (at least what's on it)
                    TaskbarPreview.HideNow();
                    w.CaptureMouse();
                    e.Handled = true;
                    return;
                }
                if (PieceEndAt(w, at).Piece != null) w.Cursor = Cursors.SizeWE;
                else if (w != this) w.Cursor = null;   // the bar's own window: its ends set the cursor themselves
            };
            w.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.Handled) return;
                var at = w.PointToScreen(e.GetPosition(w));
                if (w == this && EndAt(at.X) != 0) return;   // the bar's ends make the whole bar shorter
                var (piece, side) = PieceEndAt(w, at);
                if (piece == null) return;
                e.Handled = true;   // not a drag of the bar or the clock, not a click
                if (e.ClickCount == 2) { SaveLength(piece, 0); return; }   // just as long as what's on it again
                _lenPiece = piece;
                _lenSide = side;
                _lenFromX = at.X;
                _lenPending = true;
            };
            w.PreviewMouseLeftButtonUp += (_, e) =>
            {
                _lenPending = false;
                if (!_lenDragging) return;
                e.Handled = true;
                EndLength(w);
            };
            w.LostMouseCapture += (_, _) => { if (_lenDragging) EndLength(w); };
        }

        private void EndLength(Window w)
        {
            _lenDragging = false;
            if (w.IsMouseCaptured) w.ReleaseMouseCapture();
            if (_lenPiece != null) SaveLength(_lenPiece, (int)Math.Round(_lenPiece.MinWidth));
            _lenPiece = null;
        }

        private void SaveLength(Border piece, int dip)
        {
            if (piece == _appsCard) CustomTaskbar.AppsLength = dip; else CustomTaskbar.ClockLength = dip;   // every screen's bar takes it
        }

        /// <summary>How long a piece may get: the clock's own bar up to half the screen; beside each other,
        /// the two pieces must still fit on the bar.</summary>
        private double MaxPieceLength(Border piece)
        {
            double bar = _placed.Width / _scale;
            if (piece == _trayCard && ClockApart) return (_monitor.Right - _monitor.Left) / _scale / 2;
            var other = piece == _appsCard ? _trayCard : _appsCard;
            double otherW = other != null && Window.GetWindow(other) == this ? other.ActualWidth : 0;
            double room = bar - otherW - 24;
            return Math.Max(0, piece == _appsCard && CustomTaskbar.Align == 0 ? room - otherW : room);   // in the middle: room on both sides of it
        }

        /// <summary>The clock's own bar being dragged with Shift held: its left end goes to the left edge of the
        /// nearest widget, so the bar and the widgets over (or under) it are just as wide.</summary>
        private void SnapClockToWidgets()
        {
            if (_clockWin == null || _trayCard == null || !ClockApart || CustomTaskbar.ClockSide != 0) return;
            var p = _clockWin.Placed;
            if (p.Width == 0) return;
            int best = int.MaxValue;
            foreach (var l in Widgets.CardLefts(_monitor.Left, _monitor.Right))
                if (l < p.Right && Math.Abs(l - p.Left) < Math.Abs(best)) best = l - p.Left;
            if (best == 0 || best == int.MaxValue) return;
            double want = _trayCard.MinWidth - best / _scale;
            if (want < 0 || want > MaxPieceLength(_trayCard)) return;
            _trayCard.MinWidth = want;
            PlaceClock();
        }

        // ---- The clock's own bar (split, on another edge) ---------------------------------------------

        private ClockBar NewClockWindow()
        {
            var w = new ClockBar { Foreground = TrayInk, FlowDirection = FlowDirection };   // its own text color (for what's behind it, see SetTrayInk)
            w.MouseRightButtonUp += (_, e) =>
            {
                if (e.OriginalSource == _trayCard || e.OriginalSource is Grid or StackPanel) { ClockMenu(_trayCard!); e.Handled = true; }
            };
            HookPieceDrag(w);      // before moving the clock: its end makes it longer
            HookClockDrag(w);
            return w;
        }

        private void CloseClockWindow()
        {
            if (_clockWin == null) return;
            var w = _clockWin;
            _clockWin = null;
            w.Host.Children.Clear();
            try { w.Close(); } catch { }
            CustomTaskbar.WidgetsFollowSoon();
        }

        /// <summary>On the clock's edge of this screen, at its chosen end (right or left), as tall as the bar's pieces.</summary>
        private void PlaceClock()
        {
            if (_clockWin == null || _trayCard == null) return;
            int edge = CustomTaskbar.ClockEdge;
            var strip = CustomTaskbar.EdgeStrip(_monitor, _hwnd, edge);
            int gap = (int)Math.Round(5 * _scale);
            _trayCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int w = (int)Math.Ceiling(_trayCard.DesiredSize.Width * _scale);
            var r = new CustomTaskbar.RECT { Top = strip.Top + gap, Bottom = strip.Bottom - gap };
            if (CustomTaskbar.ClockSide == 1) { r.Left = strip.Left + gap; r.Right = r.Left + w; }
            else { r.Right = strip.Right - gap; r.Left = r.Right - w; }
            _clockLast = r;
            if (!_clockOn && !_clockWin.IsVisible) return;   // hidden (full screen): only where it would go
            if (_clockWin.PlaceAt(r, ClockSlideDy(r)) && _clockSlide == 0)
            {
                ResizeGlassSoon();   // (wider or narrower: its glass takes the new size, not made again)
                CustomTaskbar.WidgetsFollowSoon();
            }
        }

        /// <summary>How far the clock's own bar is pushed off its edge (top or bottom) while the taskbar slides.</summary>
        private int ClockSlideDy(CustomTaskbar.RECT r) => ClockSlideDy(r, _clockSlide);

        private int ClockSlideDy(CustomTaskbar.RECT r, double slide)
        {
            if (slide <= 0) return 0;
            bool top = r.Top - _monitor.Top < _monitor.Bottom - r.Bottom;
            int depth = _clockDepth > 0 ? _clockDepth : top ? r.Bottom - _monitor.Top : _monitor.Bottom - r.Top;   // as far as the other bars on its edge
            return top ? -(int)Math.Round(depth * slide) : (int)Math.Round(depth * slide);
        }

        // The clock's own bar slides on its own: over a full-screen app the mouse at its edge brings only it.
        private bool _clockOn = true;
        private double _clockSlide, _clockFrom, _clockTo;
        private int _clockDepth;   // how far it slides (pixels): as far as the other bars on its edge
        private SlideTimer? _clockClock;

        internal bool ClockShowing => _clockWin != null && _clockWin.IsVisible && !(_clockClock != null && _clockTo >= 1);

        private void ShowClock(bool on, bool slide, bool overFullscreen)
        {
            _clockOn = on;
            if (_clockWin == null || !ClockApart) return;
            if (on)
            {
                if (!_clockWin.IsVisible && _clockClock == null)
                {
                    _clockSlide = slide ? 1 : 0;   // comes in from the screen's edge
                    PlaceClock();
                }
                ClockSlideTo(0);
                // Full-screen apps put themselves on top too: it keeps coming back above them.
                if (overFullscreen && _clockClock == null && _clockWin.IsVisible)
                    SetWindowPos(_clockWin.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | 0x2 /* NOMOVE */ | 0x1 /* NOSIZE */);
                return;
            }
            if (!_clockWin.IsVisible) return;
            if (slide) ClockSlideTo(1);
            else { StopClockSlide(); _clockSlide = 0; _clockWin.HideIt(); }
        }

        private void ClockSlideTo(double to)
        {
            if (_clockClock != null ? _clockTo == to : _clockSlide == to) return;
            _clockHold = to < _clockSlide && _clockSlide >= 1 ? System.Diagnostics.Stopwatch.StartNew() : null;
            _clockFrom = _clockSlide;
            _clockDepth = _clockLast.Width > 0 ? CustomTaskbar.SlideDepth(_clockLast, _monitor) : 0;   // one block with the other bars on its edge
            _clockTo = to;
            var run = new SlideTimer();
            _clockClock = run;
            if (_clockHold != null) HookHold();
            else StartClockSlide(run);
        }

        private void StopClockSlide()
        {
            if (_clockClock == null) return;
            _clockClock = null;   // its step on the slide thread sees it and stops
            if (_clockWin != null) GpuGlass.Slide(_clockWin.Handle, 0, 0, 0, 0, 0);
        }

        /// <summary>The clock's bar starts sliding (like <see cref="StartSlide"/>).</summary>
        private void StartClockSlide(SlideTimer run)
        {
            var win = _clockWin;
            var r = _clockLast;
            bool gpu = win != null && r.Width > 0 && GpuSlides(win);
            if (gpu)
                GpuGlass.Slide(win!.Handle, r.Left, r.Top + ClockSlideDy(r, _clockFrom), r.Left, r.Top + ClockSlideDy(r, _clockTo), (int)SlideMs);
            else if (win != null) GpuGlass.Slide(win.Handle, 0, 0, 0, 0, 0);
            SlideDriver.Run(() => ClockSlideStep(run, gpu));
        }

        /// <summary>On the slide thread, once each screen frame: the clock's bar a step further.</summary>
        private bool ClockSlideStep(SlideTimer run, bool gpu)
        {
            if (!ReferenceEquals(_clockClock, run)) return false;
            double t = Math.Min(1, (gpu ? run.Elapsed : run.Step()) / SlideMs);
            _clockSlide = t >= 1 ? _clockTo : _clockFrom + (_clockTo - _clockFrom) * (1 - Math.Pow(1 - t, 3));
            var r = _clockLast;
            var win = _clockWin;
            if (!gpu && win != null && r.Width > 0)
                SetWindowPos(win.Handle, IntPtr.Zero, r.Left, r.Top + ClockSlideDy(r), r.Width, r.Height, SlideFlags);
            if (t < 1) return true;
            Dispatcher.BeginInvoke(new Action(() => ClockSlideDone(run)));
            return false;
        }

        /// <summary>The clock's bar is at the end of its slide (back on the window thread).</summary>
        private void ClockSlideDone(SlideTimer run)
        {
            if (!ReferenceEquals(_clockClock, run)) return;
            _clockClock = null;
            if (_clockSlide >= 1) { _clockWin?.HideIt(); _clockSlide = 0; return; }
            if (_clockWin != null && _clockLast.Width > 0) _clockWin.PlaceAt(_clockLast, ClockSlideDy(_clockLast));
            // In its place again: the glass sees what's behind it now. A live glass already does (it follows the
            // clock's bar as it slides): built again, the clock's bar came back after the others.
            if (!LiquidGlass.LiveStream || _glasses.Count == 0) RestartGlass();
        }

        private CustomTaskbar.RECT _clockLast;   // where the clock's own bar goes (kept while it's hidden too)

        /// <summary>
        /// What's really on the screen of this bar (screen pixels), and whether it's showing: the two pieces of a
        /// split bar (and the clock's own bar), else the bar itself. The info bar sits beside them on their edge.
        /// </summary>
        internal IEnumerable<(CustomTaskbar.RECT Rect, bool Shown)> ScreenPieces()
        {
            if (_placed.Width == 0) yield break;
            bool shown = Showing || CoverHidden;
            if (SplitOn && _appsCard != null && _trayCard != null)
            {
                foreach (var piece in new[] { _appsCard, _trayCard })
                {
                    if (Window.GetWindow(piece) != this || piece.ActualWidth < 4) continue;
                    Point at;
                    try { at = piece.TranslatePoint(new Point(0, 0), _host); } catch { continue; }
                    int w = (int)Math.Round(piece.ActualWidth * _scale), h = (int)Math.Round(piece.ActualHeight * _scale);
                    int l = FlowDirection == FlowDirection.RightToLeft
                        ? _placed.Right - (int)Math.Round(at.X * _scale) - w   // laid out from the right
                        : _placed.Left + (int)Math.Round(at.X * _scale);
                    int t = _placed.Top + (int)Math.Round(at.Y * _scale);
                    yield return (new CustomTaskbar.RECT { Left = l, Top = t, Right = l + w, Bottom = t + h }, shown);
                }
                if (ClockApart && _clockWin != null && _clockLast.Width > 0) yield return (_clockLast, ClockShowing || ClockCoverHidden);
                yield break;
            }
            yield return (_placed, shown);
        }

        /// <summary>Dragging an empty spot of the clock's piece moves only the clock: to the top, the bottom, or back beside the apps.</summary>
        private void HookClockDrag(Window w)
        {
            bool pending = false, moving = false;
            Point from = default;
            int target = 0;
            w.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.Handled || !(e.OriginalSource == _trayCard || e.OriginalSource is Grid or StackPanel)) return;
                pending = true;
                from = w.PointToScreen(e.GetPosition(w));
            };
            w.PreviewMouseMove += (_, e) =>
            {
                if (!pending || e.LeftButton != MouseButtonState.Pressed) { pending = false; return; }
                var now = w.PointToScreen(e.GetPosition(w));
                if (!moving)
                {
                    if (Math.Abs(now.X - from.X) < 14 * _scale && Math.Abs(now.Y - from.Y) < 14 * _scale) return;
                    moving = true;
                    CloseFlyout();
                    w.CaptureMouse();
                    _edgePreview ??= new EdgePreview();
                }
                target = ClockTarget(now);
                _moveSide = CustomTaskbar.ClockSide;   // it keeps the end it was at (right-click → its side to change it)
                _edgePreview?.ShowAt(ClockPreview(target, _moveSide), Accent.Color);
                e.Handled = true;
            };
            void End(bool apply)
            {
                bool was = moving;
                moving = pending = false;
                if (w.IsMouseCaptured) w.ReleaseMouseCapture();
                _edgePreview?.Close();
                _edgePreview = null;
                if (was && apply) SetClockEdge(target, _moveSide);
            }
            w.PreviewMouseLeftButtonUp += (_, e) => { if (moving) { e.Handled = true; End(true); } pending = false; };
            w.LostMouseCapture += (_, _) => { if (moving) End(true); };
            w.KeyDown += (_, e) => { if (moving && e.Key == Key.Escape) End(false); };
        }

        /// <summary>The top or the bottom of this screen, whichever the mouse is nearer.</summary>
        private int ClockTarget(Point screen) => screen.Y < (_monitor.Top + _monitor.Bottom) / 2.0 ? 1 : 0;

        /// <summary>The clock goes to this edge, at this end of it (0 = right, 1 = left); on the apps' edge it's beside them again.</summary>
        private static void SetClockEdge(int edge, int side)
        {
            int apps = CustomTaskbar.Edge;
            if (edge != apps) CustomTaskbar.ClockSide = side;
            CustomTaskbar.ClockEdge = edge == apps ? -1 : edge;
        }

        private int _moveSide;


        /// <summary>Where the clock would go, lit up while it's dragged: its half of that edge (the whole edge beside the apps).</summary>
        private CustomTaskbar.RECT ClockPreview(int edge, int side)
        {
            var strip = CustomTaskbar.EdgeStrip(_monitor, _hwnd, edge);
            if (edge == CustomTaskbar.Edge) return strip;
            int mid = (strip.Left + strip.Right) / 2;
            if (side == 1) strip.Right = mid; else strip.Left = mid;
            return strip;
        }

        private static bool Within(object source, FrameworkElement? box)
        {
            if (box == null) return false;
            for (var d = source as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
                if (d == box) return true;
            return false;
        }

        /// <summary>Up (or on its way up), not hidden or sliding down.</summary>
        internal bool Showing => _shown && !(_slideClock != null && _slideTo >= 1);
        /// <summary>Just shown, it (or the clock's bar) still waits for its glass before it slides in.</summary>
        internal bool ComingUp =>
            (_slideClock != null && _slideTo < 1 && _slideHold != null && !GlassShows(this)) ||
            (_clockClock != null && _clockTo < 1 && _clockHold != null && _clockWin != null && !GlassShows(_clockWin));

        /// <summary>Start's gate opened: a slide in that was waiting starts now, with the menu.</summary>
        internal void ReleaseHold()
        {
            if (_holdHooked) Hold(true);
        }

        private void HideNow()
        {
            StopSlide();
            _slide = 0;
            // A live glass stays on while it's hidden (it copies nothing then): stopped, it stopped the clock's
            // bar's glass too, and that came back late.
            Hide(); _shown = false; TaskbarPreview.HideNow(); CloseMyMenu(); if (!LiquidGlass.LiveStream) StopGlass(); CloseFlyout();
            if (_clockWin != null && !_clockOn) { StopClockSlide(); _clockSlide = 0; _clockWin.HideIt(); }
            else if (ClockShowing && (!LiquidGlass.LiveStream || _glasses.Count == 0)) RestartGlass();   // the clock's bar stays on its own: its glass again
        }

        // ---- Sliding off the screen's edge (full screen) ------------------------------------------------

        private double _slide, _slideFrom, _slideTo;   // 0 = in its place, 1 = fully off the screen
        private int _slideDepth;   // how far it slides (pixels): as far as the other bars on its edge
        private SlideTimer? _slideClock;
        private const double SlideMs = 170;

        private System.Diagnostics.Stopwatch? _slideHold, _clockHold;   // waiting for the glass before sliding in
        private const int GlassWaitMs = 350;

        /// <summary>The glass of this window is on the screen (or there's none to wait for).</summary>
        private bool GlassShows(Window w)
        {
            if (CustomTaskbar.Look != 0 || !GlassSettings.Taskbar.On) return true;
            bool all = true;
            foreach (var g in _glasses)
                if (ReferenceEquals(g.Owner, w) && !g.ShowsNow()) all = false;
            return all;
        }

        private void SlideTo(double to)
        {
            if (_slideClock != null ? _slideTo == to : _slide == to) return;
            if (to >= 1) { CloseMyMenu(); TaskbarPreview.HideNow(); }   // hiding: its menu (and the windows' pictures) go with it
            // Coming in from off the screen: it waits (a moment at most) for its glass, so it slides in with it.
            _slideHold = to < _slide && _slide >= 1 ? System.Diagnostics.Stopwatch.StartNew() : null;
            _slideFrom = _slide;
            _slideDepth = _placed.Width > 0 ? CustomTaskbar.SlideDepth(_placed, _monitor) : 0;   // one block with the other bars on its edge
            _slideTo = to;
            var run = new SlideTimer();
            _slideClock = run;
            if (_slideHold != null) HookHold();
            else StartSlide(run);
        }

        private void StopSlide()
        {
            if (_slideClock == null) return;
            _slideClock = null;   // its step on the slide thread sees it and stops
            GpuGlass.Slide(_hwnd, 0, 0, 0, 0, 0);
        }

        /// <summary>
        /// The slide starts. With its glass on the graphics card, the glass's thread moves the bar (in the same
        /// screen frame as its glass); the slide thread here then only keeps count of how far it is.
        /// </summary>
        private void StartSlide(SlideTimer run)
        {
            bool gpu = GpuSlides(this);
            if (gpu)
            {
                var (x0, y0) = SlidAt(_slideFrom);
                var (x1, y1) = SlidAt(_slideTo);
                GpuGlass.Slide(_hwnd, x0, y0, x1, y1, (int)SlideMs);
            }
            else GpuGlass.Slide(_hwnd, 0, 0, 0, 0, 0);
            SlideDriver.Run(() => SlideStep(run, gpu));
        }

        // Waiting for the glass (on the window thread, each frame) before a slide in starts.
        private bool _holdHooked;

        private void HookHold()
        {
            if (_holdHooked) return;
            _holdHooked = true;
            CompositionTarget.Rendering += HoldFrame;
        }

        private void HoldFrame(object? sender, EventArgs e) => Hold(false);

        /// <summary>
        /// The waiting slides in start once their glass shows (or after a moment). While Start is coming up they wait
        /// for its gate instead, and then start right away (force), together with the menu and the other bars.
        /// </summary>
        private void Hold(bool force)
        {
            if (!force && StartMenuWindow.BarsGate) return;
            if (_slideHold != null && _slideClock is { } run
                && (force || GlassShows(this) || _slideHold.ElapsedMilliseconds >= GlassWaitMs))
            {
                _slideHold = null;
                run.Restart();
                StartSlide(run);
            }
            if (_clockHold != null && _clockClock is { } crun
                && (force || _clockWin == null || GlassShows(_clockWin) || _clockHold.ElapsedMilliseconds >= GlassWaitMs))
            {
                _clockHold = null;
                crun.Restart();
                StartClockSlide(crun);
            }
            if ((_slideHold == null || _slideClock == null) && (_clockHold == null || _clockClock == null))
            {
                _slideHold = _clockHold = null;
                CompositionTarget.Rendering -= HoldFrame;
                _holdHooked = false;
            }
        }

        /// <summary>
        /// On the slide thread, once each screen frame: the bar a step further. Not from WPF's frames: they
        /// come about 60 times a second, so on a faster screen (144 Hz) the bar moved every 2nd or 3rd frame,
        /// unevenly, and its glass (which follows it every frame) a frame behind now and then: it stuttered.
        /// </summary>
        private bool SlideStep(SlideTimer run, bool gpu)
        {
            if (!ReferenceEquals(_slideClock, run)) return false;
            // Moved by the glass's thread (in real time): the same count here, so they end together.
            double t = Math.Min(1, (gpu ? run.Elapsed : run.Step()) / SlideMs);
            _slide = t >= 1 ? _slideTo : _slideFrom + (_slideTo - _slideFrom) * (1 - Math.Pow(1 - t, 3));
            if (!gpu) MoveWindow(SlideFlags);
            if (t < 1) return true;
            Dispatcher.BeginInvoke(new Action(() => SlideDone(run)));
            return false;
        }

        /// <summary>The bar is at the end of its slide (back on the window thread).</summary>
        private void SlideDone(SlideTimer run)
        {
            if (!ReferenceEquals(_slideClock, run)) return;
            _slideClock = null;
            if (_slide >= 1) { HideNow(); return; }
            MoveWindow();
            // In its place again: the glass sees what's behind it now. A live glass already does (it follows
            // the bar as it slides): built again, it came back late.
            if (!LiquidGlass.LiveStream || _glasses.Count == 0) RestartGlass();
        }

        // While sliding: only moved (it's already on top; putting it on top again each frame was work for nothing).
        // ASYNCWINDOWPOS: the slide thread only asks; waiting on the window thread for each bar lost frames (see glass.cpp StepSlides).
        private const uint SlideFlags = SWP_NOACTIVATE | 0x4 /* NOZORDER */ | 0x1 /* NOSIZE */ | 0x4000 /* ASYNCWINDOWPOS */;

        /// <summary>The window at its place, pushed toward the screen's edge as far as it's slid.</summary>
        private void MoveWindow(uint flags = 0)
        {
            var r = _placed;
            var (x, y) = SlidAt(_slide);
            if (flags != 0) SetWindowPos(_hwnd, IntPtr.Zero, x, y, r.Width, r.Height, flags);
            else SetWindowPos(_hwnd, HWND_TOPMOST, x, y, r.Width, r.Height, SWP_NOACTIVATE);
        }

        /// <summary>The window's corner (screen pixels) when it's slid this far (0 = in its place, 1 = off the screen).</summary>
        private (int X, int Y) SlidAt(double slide)
        {
            var r = _placed;
            int dx = 0, dy = 0;
            if (slide > 0)
            {
                int D(int own) => (int)Math.Round((_slideDepth > 0 ? _slideDepth : own) * slide);   // as far as the other bars on its edge
                if (!_vertical) dy = _top ? -D(r.Bottom - _monitor.Top) : D(_monitor.Bottom - r.Top);
                else if (r.Left - _monitor.Left < _monitor.Right - r.Right) dx = -D(r.Right - _monitor.Left);
                else dx = D(_monitor.Right - r.Left);
            }
            return (r.Left + dx, r.Top + dy);
        }

        /// <summary>All of this window's glass is on the graphics card: the glass's thread slides it (see <see cref="GpuGlass.Slide"/>).</summary>
        private bool GpuSlides(Window w)
        {
            if (!GpuGlass.CanSlide || CustomTaskbar.Look != 0 || !GlassSettings.Taskbar.On) return false;
            bool any = false;
            foreach (var g in _glasses)
                if (ReferenceEquals(g.Owner, w)) { if (!g.OnGpu) return false; any = true; }
            return any;
        }

        /// <summary>Where the window goes, in screen pixels, for the chosen shape.</summary>
        private CustomTaskbar.RECT Target()
        {
            var s = _strip;
            int shape = ShapeNow;
            int gap = (int)Math.Round(5 * _scale);
            var r = shape == 0 ? s : new CustomTaskbar.RECT { Left = s.Left + gap, Top = s.Top + gap, Right = s.Right - gap, Bottom = s.Bottom - gap };
            _full = r;
            if (shape != 2 && !_vertical)
            {
                // Made shorter by dragging an end: both ends come in by the same amount (it stays centered).
                int inset = InsetPx(r.Width);
                r.Left += inset; r.Right -= inset;
            }
            if (shape == 0) return r;
            if (shape == 2)
            {
                // Dock: only as long as what's on it, in the middle.
                _root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (_vertical)
                {
                    int len = Math.Min(r.Height, (int)Math.Ceiling(_root.DesiredSize.Height * _scale) + gap * 2);
                    int mid = (s.Top + s.Bottom) / 2;
                    r.Top = mid - len / 2; r.Bottom = r.Top + len;
                }
                else
                {
                    int len = Math.Min(r.Width, (int)Math.Ceiling(_root.DesiredSize.Width * _scale) + gap * 2);
                    int mid = (s.Left + s.Right) / 2;
                    r.Left = mid - len / 2; r.Right = r.Left + len;
                }
            }
            return r;
        }

        // ---- Shorter or longer by dragging an end ------------------------------------------------------
        //
        // The outer few pixels at either end of a horizontal bar (full or floating) can be dragged in or
        // out; both ends move together. A click there still does what it did (e.g. "show desktop" at the
        // far end): only a press that moves becomes a drag. A double-click there makes it full length again.

        private const double EndZone = 7;        // DIPs at each end that can be dragged
        private const double MinLength = 320;    // never shorter than this (DIPs), nor than what's on it
        private double? _dragInset;              // while dragging: the length being tried (DIPs at each end)
        private double _dragFromX, _dragFromInset;
        private int _dragSide;                    // -1 = left end, 1 = right end
        private bool _dragPending, _dragging;

        /// <summary>Works out its place again (the length changed).</summary>
        internal void Relayout()
        {
            _placed = default;   // the next tick puts it in its new place and redoes the glass
        }

        /// <summary>How far each end comes in (pixels), kept so what's on the bar still fits.</summary>
        private int InsetPx(int fullWidth)
        {
            double want = (_dragInset ?? CustomTaskbar.Inset) * _scale;
            if (want <= 0) return 0;
            _root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double min = Math.Max(MinLength * _scale, _root.DesiredSize.Width * _scale + 24 * _scale);
            double max = Math.Max(0, (fullWidth - min) / 2);
            return (int)Math.Round(Math.Clamp(want, 0, max));
        }

        private bool CanResize => ShapeNow != 2 && !_vertical && _placed.Width > 0 && !CustomTaskbar.Locked;   // locked: as long as it is

        /// <summary>Which end the mouse is at (screen pixels): -1 left, 1 right, 0 neither.</summary>
        private int EndAt(double screenX)
        {
            if (!CanResize) return 0;
            double zone = EndZone * _scale;
            if (screenX - _placed.Left <= zone) return -1;
            if (_placed.Right - screenX <= zone) return 1;
            return 0;
        }

        private double ScreenX(MouseEventArgs e) => PointToScreen(e.GetPosition(this)).X;

        private void HookEndDrag()
        {
            PreviewMouseMove += (_, e) =>
            {
                double x = ScreenX(e);
                if (_dragPending && !_dragging && e.LeftButton == MouseButtonState.Pressed && Math.Abs(x - _dragFromX) > 4 * _scale)
                {
                    _dragging = true;
                    _dragInset = CustomTaskbar.Inset;
                    _dragFromInset = InsetPx(_strip.Width) / _scale;
                    _dragInset = _dragFromInset;
                    TaskbarPreview.HideNow();
                    CaptureMouse();
                }
                if (_dragging)
                {
                    // Toward the middle = shorter; both ends move together.
                    double moved = (x - _dragFromX) * -_dragSide / _scale;
                    _dragInset = Math.Max(0, _dragFromInset + moved);
                    var r = Target();
                    if (!Same(r, _placed)) { _placed = r; MoveWindow(); }
                    e.Handled = true;
                    return;
                }
                Cursor = EndAt(x) != 0 ? Cursors.SizeWE : null;
            };
            MouseLeave += (_, _) => { if (!_dragging) Cursor = null; };
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                double x = ScreenX(e);
                int side = EndAt(x);
                if (side == 0) return;
                if (e.ClickCount == 2)
                {
                    _dragPending = false;
                    e.Handled = true;
                    if (CustomTaskbar.Inset != 0) CustomTaskbar.Inset = 0;   // full length again
                    return;
                }
                _dragPending = true;   // a click still goes through; it's a drag only once the mouse moves
                _dragSide = side;
                _dragFromX = x;
            };
            PreviewMouseLeftButtonUp += (_, e) =>
            {
                _dragPending = false;
                if (!_dragging) return;
                e.Handled = true;   // not a click on what's at the end
                EndDrag();
            };
            LostMouseCapture += (_, _) => { if (_dragging) EndDrag(); };
        }

        // ---- Moving it to another edge by dragging it ---------------------------------------------------
        //
        // Pressing on an empty spot of the bar and dragging shows where it would go (the screen edge
        // nearest the mouse: bottom, top, left or right); letting go puts it there. The windows and the
        // widgets make room for it.

        private bool _movePending, _movingBar, _moveClock;
        private Point _moveFrom;
        private int _moveEdge;
        private EdgePreview? _edgePreview;

        private bool IsEmptySpot(object source) =>
            source == _root || source == _card || source == _host || source == _appsCard || source == _trayCard || source is Grid or DockPanel or StackPanel;

        private void HookMoveDrag()
        {
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.Handled || !IsEmptySpot(e.OriginalSource)) return;
                if (CustomTaskbar.Locked) return;   // locked: it stays on its edge
                if (EndAt(ScreenX(e)) != 0) return;   // the ends make it shorter instead
                _movePending = true;
                _moveClock = SplitOn && Within(e.OriginalSource, _trayCard);   // the clock's piece: only the clock moves
                _moveFrom = PointToScreen(e.GetPosition(this));
            };
            PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    // The button was let go without the bar hearing it: the drag ends here (where it was let go).
                    if (_movingBar) { UpdateMoveTarget(CursorNow()); EndMove(apply: true); }
                    _movePending = false;
                    return;
                }
                if (!_movePending && !_movingBar) return;
                var now = PointToScreen(e.GetPosition(this));
                if (!_movingBar)
                {
                    if (Math.Abs(now.X - _moveFrom.X) < 14 * _scale && Math.Abs(now.Y - _moveFrom.Y) < 14 * _scale) return;
                    _movingBar = true;
                    TaskbarPreview.HideNow();
                    CloseFlyout();
                    CaptureMouse();
                    _edgePreview ??= new EdgePreview();
                    _moveWatch.Start();
                }
                UpdateMoveTarget(now);
                e.Handled = true;
            };
            PreviewMouseLeftButtonUp += (_, e) =>
            {
                _movePending = false;
                if (!_movingBar) return;
                e.Handled = true;
                UpdateMoveTarget(CursorNow());
                EndMove(apply: true);
            };
            // The mouse was taken away (another window, the bar hidden): nothing moves, the highlight goes.
            LostMouseCapture += (_, _) => { if (_movingBar) EndMove(apply: false); };
            KeyDown += (_, e) => { if (_movingBar && e.Key == Key.Escape) EndMove(apply: false); };
            Closed += (_, _) => { if (_movingBar || _edgePreview != null) EndMove(apply: false); };
            IsVisibleChanged += (_, _) => { if (!IsVisible && (_movingBar || _edgePreview != null)) EndMove(apply: false); };
            // A watch while it's dragged: the button let go anywhere (even where the bar can't hear it)
            // ends the drag, so the highlight never stays behind.
            _moveWatch.Tick += (_, _) =>
            {
                try
                {
                    if (!_movingBar) { _moveWatch.Stop(); return; }
                    var p = CursorNow();
                    if ((GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) == 0) { UpdateMoveTarget(p); EndMove(apply: true); }
                    else UpdateMoveTarget(p);
                }
                catch (Exception ex) { CrashLog.Write("taskbar move watch", ex); EndMove(apply: false); }
            };
        }

        private readonly DispatcherTimer _moveWatch = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };

        /// <summary>Where the bar (or the clock) would go with the mouse here, and the highlight there.</summary>
        private void UpdateMoveTarget(Point now)
        {
            if (_moveClock)
            {
                _moveEdge = ClockTarget(now);
                _moveSide = CustomTaskbar.ClockSide;   // it keeps the end it was at (right-click → its side to change it)
                _edgePreview?.ShowAt(ClockPreview(_moveEdge, _moveSide), Accent.Color);
            }
            else
            {
                var (edge, strip) = EdgePreview.NearestEdge((int)now.X, (int)now.Y, _hwnd);
                _moveEdge = edge;
                _edgePreview?.ShowAt(strip, Accent.Color);
            }
        }

        private static Point CursorNow()
        {
            GetCursorPos(out var p);
            return new Point(p.X, p.Y);
        }

        [StructLayout(LayoutKind.Sequential)] private struct MovePoint { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out MovePoint p);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

        private void EndMove(bool apply)
        {
            bool was = _movingBar;
            _movingBar = false;
            _movePending = false;
            _moveWatch.Stop();
            if (IsMouseCaptured) ReleaseMouseCapture();
            _edgePreview?.Close();
            _edgePreview = null;
            if (!apply || !was) return;
            if (_moveClock) SetClockEdge(_moveEdge, _moveSide);
            else CustomTaskbar.Edge = _moveEdge;   // every bar goes there; the windows and widgets make room
        }

        private void EndDrag()
        {
            _dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            int inset = (int)Math.Round(InsetPx(_strip.Width) / _scale);   // what it really ended at (kept to fit)
            _dragInset = null;
            CustomTaskbar.Inset = inset;   // saved; every bar (all screens) takes it, and the widgets line up again
        }

        private static bool Same(CustomTaskbar.RECT a, CustomTaskbar.RECT b) =>
            a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        /// <summary>Builds the bar again with the current settings.</summary>
        public void ApplyLook()
        {
            _built = true;
            // The glass's last pictures: the rebuilt bar shows them until its new glass is ready, not a dark
            // gray (which looked like the bar blinking black whenever it was rebuilt).
            var oldApps = _appsCard?.Background as ImageBrush;
            var oldTray = _trayCard?.Background as ImageBrush;
            var oldCard = _card.Background as ImageBrush;
            int shape = ShapeNow, look = CustomTaskbar.Look, opacity = Math.Clamp(CustomTaskbar.Opacity, 0, 100);
            int rgb = CustomTaskbar.BackColor;
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

            // Light background → dark icons and text (the glass says so itself once it sees what's behind).
            SetInk(look != 0 && Widgets.Lightness(color) > 0.6 && (look == 1 || opacity >= 50));

            // Background
            double h = (_vertical ? _strip.Width : _strip.Height) / _scale - (shape == 0 ? 0 : 10);
            _radius = shape == 0 ? 0 : Math.Clamp(h / 2 - 4, 6, 14);
            StopGlass();
            byte alpha = (byte)Math.Max(1, opacity * 255 / 100);   // never 0: fully clear parts would let clicks through
            _cardBack = look switch
            {
                1 => new SolidColorBrush(color),
                2 => new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)),
                _ => new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E)),   // until the glass is ready (or with it off)
            };
            if (SplitOn)
            {
                // The window itself is clear between the two pieces (clicks there go to what's under it).
                _card.Background = null;
                _card.BorderThickness = new Thickness(0);
                _card.CornerRadius = new CornerRadius(0);
            }
            else StylePiece(_card, shape);

            // Sizes (in device-independent pixels)
            double thick = (_vertical ? _strip.Width : _strip.Height) / _scale;
            if (shape != 0) thick -= 10;
            if (thick < 24) thick = 40;
            IconPx = CustomTaskbar.IconSize switch { 0 => 20, 2 => 28, _ => 24 };
            ButtonSize = Math.Max(24, Math.Min(thick - 6, IconPx + 16));
            IconPx = Math.Min(IconPx, ButtonSize - 10);

            Build();
            if (look == 0 && GlassSettings.Taskbar.On)
            {
                if (SplitOn)
                {
                    if (_appsCard != null && oldApps != null) _appsCard.Background = oldApps;
                    if (_trayCard != null && oldTray != null) _trayCard.Background = oldTray;
                }
                else if (oldCard != null) _card.Background = oldCard;
            }
            if (look == 0) RestartGlass();
            _signature = "";
            RefreshApps();
            RefreshTray();
            ShowStatus();
            _placed = default;   // re-placed on the next tick (the dock's length may have changed)
        }

        private void Build()
        {
            _root.Children.Clear();
            _root.ColumnDefinitions.Clear();
            _root.RowDefinitions.Clear();
            _buttons.Clear();
            var orient = _vertical ? Orientation.Vertical : Orientation.Horizontal;

            // Start, search, task view
            var start = new StackPanel { Orientation = orient, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            if (CustomTaskbar.StartButton) start.Children.Add(StartButton());
            if (CustomTaskbar.SearchButton)
                { Border? search = null; search = SmallButton("", Lang.T("البحث"), () => ShellFlyout.Open(search!, KeyPress.LWin, KeyPress.S)); start.Children.Add(search); }
            if (CustomTaskbar.TaskViewButton)
                start.Children.Add(SmallButton("", Lang.T("عرض المهام"), () => KeyPress.Send(KeyPress.LWin, KeyPress.Tab)));

            _apps = new StackPanel { Orientation = orient, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

            var front = new StackPanel { Orientation = orient, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            front.Children.Add(start);
            front.Children.Add(_apps);

            // Status, clock, desktop corner
            var tray = new StackPanel { Orientation = orient, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _chevron = SmallButton(ClockAtTop ? "\uE70D" : "\uE70E", Lang.T("الأيقونات المخفية"), OpenTrayFlyout, 12);
            tray.Children.Add(_chevron);
            _trayIcons = new StackPanel { Orientation = orient, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            tray.Children.Add(_trayIcons);
            tray.Children.Add(LangButton());
            tray.Children.Add(StatusButton());
            tray.Children.Add(ClockButton());
            var end = new StackPanel { Orientation = orient };
            _trayInside = end;
            end.Children.Add(tray);
            if (CustomTaskbar.DesktopCorner) end.Children.Add(DesktopCorner());

            bool center = CustomTaskbar.Align == 0 && ShapeNow != 2;
            var pad = _vertical ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0);
            _appsCard = _trayCard = null;
            if (SplitOn)
            {
                // Two bars: the apps (in the middle, or at the start), and the clock with what's around it at the end.
                _appsCard = new Border { Child = front, Padding = new Thickness(4, 0, 4, 0) };
                _trayCard = new Border { Child = end, Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right };
                StylePiece(_appsCard, 1);
                _appsCard.MinWidth = CustomTaskbar.AppsLength;
                _trayCard.MinWidth = CustomTaskbar.ClockLength;
                AlignClock();
                StylePiece(_trayCard, 1);
                _appsCard.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                // A piece that grows or shrinks (an app opened) gets its glass redone for its new size.
                _appsCard.SizeChanged += (_, _) => { if (CustomTaskbar.Look == 0) ResizeGlassSoon(); };
                _trayCard.SizeChanged += (_, _) => { if (CustomTaskbar.Look == 0) ResizeGlassSoon(); };
                if (center)
                {
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(_appsCard, 1);
                    Grid.SetColumn(_trayCard, 2);
                }
                else
                {
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(_trayCard, 2);
                }
                _root.Children.Add(_appsCard);
                if (ClockApart)
                {
                    _clockWin ??= NewClockWindow();
                    _clockWin.SetPiece(_trayCard);
                }
                else
                {
                    _root.Children.Add(_trayCard);
                    CloseClockWindow();
                }
                return;
            }
            CloseClockWindow();
            if (center)
            {
                // Three slots: the middle one is centered on the whole bar, like Windows 11.
                if (_vertical)
                {
                    _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                    _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                    Grid.SetRow(front, 1);
                    Grid.SetRow(end, 2);
                    end.VerticalAlignment = VerticalAlignment.Bottom;
                }
                else
                {
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(front, 1);
                    Grid.SetColumn(end, 2);
                    end.HorizontalAlignment = HorizontalAlignment.Right;
                }
                _root.Children.Add(front);
                _root.Children.Add(end);
            }
            else
            {
                var dock = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(end, _vertical ? Dock.Bottom : Dock.Right);
                dock.Children.Add(end);
                front.HorizontalAlignment = _vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                front.VerticalAlignment = _vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
                front.Margin = pad;
                if (CustomTaskbar.Shape == 2)
                {
                    // The dock is exactly as long as what's on it.
                    var line = new StackPanel { Orientation = orient, Margin = pad };
                    front.Margin = new Thickness(0);
                    line.Children.Add(front);
                    line.Children.Add(new Border { Width = _vertical ? 0 : 10, Height = _vertical ? 10 : 0 });
                    line.Children.Add(end);
                    line.HorizontalAlignment = HorizontalAlignment.Center;
                    line.VerticalAlignment = VerticalAlignment.Center;
                    _root.Children.Add(line);
                    return;
                }
                dock.Children.Add(front);
                _root.Children.Add(dock);
            }
        }

        // ---- The apps ---------------------------------------------------------------------------

        /// <summary>Puts the buttons in line with the open windows and pins.</summary>
        public void RefreshApps()
        {
            if (!_built) return;
            List<TaskbarApps.Group> groups;
            try { groups = TaskbarApps.Groups(); }
            catch (Exception ex) { CrashLog.Write("taskbar groups", ex); return; }

            string sig = string.Join("|", groups.Select(g => g.Key + ":" + g.Windows.Count));
            if (sig != _signature)
            {
                _signature = sig;
                var keep = new Dictionary<string, AppButton>(_buttons);
                _buttons.Clear();
                _apps.Children.Clear();
                foreach (var g in groups)
                {
                    if (!keep.TryGetValue(g.Key, out var b)) b = new AppButton(this);
                    _buttons[g.Key] = b;
                    _apps.Children.Add(b);
                }
                if (ShapeNow == 2) _placed = default;   // the dock grows / shrinks
                FitAppsPiece();   // a split bar's apps piece: one button longer or shorter
            }
            IntPtr fg = TaskbarApps.Foreground();
            foreach (var g in groups)
                if (_buttons.TryGetValue(g.Key, out var b)) b.Show(g, fg);
        }

        /// <summary>
        /// Where a window's button is on screen (in pixels), on any of Wibn's taskbars that shows it now; null if none.
        /// For the minimize animation, to know where the window goes.
        /// </summary>
        internal static Rect? ButtonRect(IntPtr hwnd)
        {
            foreach (var bar in Application.Current.Windows.OfType<TaskbarBar>())
            {
                if (bar.Gone || !bar.IsVisible) continue;
                foreach (var b in bar._buttons.Values)
                {
                    if (b.Group == null || !b.IsVisible || b.ActualWidth < 1 || !b.Group.Windows.Any(w => w.Hwnd == hwnd)) continue;
                    try
                    {
                        var a = b.PointToScreen(new Point(0, 0));
                        var z = b.PointToScreen(new Point(b.ActualWidth, b.ActualHeight));
                        return new Rect(new Point(Math.Min(a.X, z.X), Math.Min(a.Y, z.Y)), new Point(Math.Max(a.X, z.X), Math.Max(a.Y, z.Y)));
                    }
                    catch { }
                }
            }
            return null;
        }

        /// <summary>The pinned buttons, in order (for dragging them around).</summary>
        internal List<AppButton> PinnedButtons() =>
            _apps.Children.OfType<AppButton>().Where(b => b.Group?.Pin != null).ToList();

        /// <summary>All the apps' buttons (pinned and open), in order.</summary>
        internal List<AppButton> AppButtons() => _apps.Children.OfType<AppButton>().ToList();

        /// <summary>
        /// The dragged button to this place. It never leaves the bar itself (the ones between move to its other side):
        /// taken out and put back, it lost the mouse, and stopped following it (it stuck) when the mouse got off it.
        /// </summary>
        internal void MoveButton(AppButton b, int index)
        {
            var kids = _apps.Children;
            int from = kids.IndexOf(b);
            index = Math.Clamp(index, 0, kids.Count - 1);
            if (from < 0 || index == from) return;
            if (index > from)
            {
                // Right (or down): the ones after it, up to its new place, go before it.
                for (int i = 0; i < index - from; i++)
                {
                    var next = kids[from + i + 1];   // (it's at from + i now)
                    kids.RemoveAt(from + i + 1);
                    kids.Insert(from + i, next);
                }
            }
            else
            {
                // Left (or up): the ones before it, from its new place, go after it.
                for (int i = 0; i < from - index; i++)
                {
                    var prev = kids[index];
                    kids.RemoveAt(index);
                    kids.Insert(from, prev);
                }
            }
        }

        internal void Changed() { _signature = ""; RefreshApps(); }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            foreach (var f in files)
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".exe" or ".lnk") TaskbarApps.AddPin(f);
            }
            CustomTaskbar.RefreshAll();
        }

        // ---- Buttons ------------------------------------------------------------------------------

        internal Border ButtonFrame(UIElement child, double w, double h)
        {
            var b = new Border
            {
                Width = w, Height = h, CornerRadius = new CornerRadius(5), Background = Brushes.Transparent,
                Child = child, Margin = new Thickness(_vertical ? 0 : 2, _vertical ? 2 : 0, _vertical ? 0 : 2, _vertical ? 2 : 0),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            };
            b.MouseEnter += (_, _) => { if (b.Tag == null) b.Background = Hover; };
            b.MouseLeave += (_, _) => { if (b.Tag == null) b.Background = Brushes.Transparent; };
            b.PreviewMouseLeftButtonDown += (_, _) => { if (b.Tag == null) b.Background = Pressed; };
            b.PreviewMouseLeftButtonUp += (_, _) => { if (b.Tag == null) b.Background = b.IsMouseOver ? Hover : Brushes.Transparent; };
            return b;
        }

        private Border SmallButton(string glyph, string tip, Action click, double size = 16)
        {
            var t = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,   // (its window's text color)
            };
            double s = ButtonSize;
            var b = ButtonFrame(t, _vertical ? s : Math.Max(28, s - 6), s);
            b.ToolTip = tip;
            b.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
            return b;
        }

        private Border StartButton()
        {
            // Windows' logo in its blue by default; the icon and color are chosen on the Taskbar page.
            var logo = StartLogo.Build(CustomTaskbar.StartIcon, CustomTaskbar.StartColor, IconPx * 0.98);
            var b = ButtonFrame(logo, ButtonSize, ButtonSize);
            b.ToolTip = Lang.T("ابدأ");
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (StartMenu.Running) StartMenu.Toggle();   // Wibn's own Start menu
                else ShellFlyout.Open(b, KeyPress.LWin);
            };
            b.MouseRightButtonUp += (_, e) => { ShellFlyout.Open(b, KeyPress.LWin, KeyPress.X); e.Handled = true; };
            return b;
        }

        private TextBlock? _lang, _region;
        private Border? _langButton;

        /// <summary>The keyboard language (ENG / ARA) like Windows shows it; a click switches it.</summary>
        private Border LangButton()
        {
            _lang = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            _region = new TextBlock { FontSize = 10, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            stack.Children.Add(_lang);
            if (ButtonSize >= 32) stack.Children.Add(_region);
            var b = ButtonFrame(stack, double.NaN, ButtonSize);
            if (_vertical) { b.Width = ButtonSize; b.Height = double.NaN; stack.Margin = new Thickness(0, 4, 0, 4); }
            b.ToolTip = Lang.T("لغة الكيبورد (كليك عشان تغيّرها)");
            b.MouseLeftButtonUp += (_, e) => { ShellFlyout.Open(b, KeyPress.LWin, KeyPress.Space); e.Handled = true; };
            _langButton = b;
            InputLang.Touch();
            ShowLang();
            return b;
        }

        private void ShowLang()
        {
            if (_lang == null || _region == null || _langButton == null) return;
            _langButton.Visibility = InputLang.Many ? Visibility.Visible : Visibility.Collapsed;
            _lang.Text = InputLang.Language;
            _region.Text = InputLang.Region;
        }

        private Border StatusButton()
        {
            var icons = new StackPanel { Orientation = _vertical ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            TextBlock G() => new()
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15,
                Margin = _vertical ? new Thickness(0, 2, 0, 2) : new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight,
            };
            _net = G(); _vol = G(); _bat = G();
            icons.Children.Add(_net);
            icons.Children.Add(_vol);
            icons.Children.Add(_bat);
            var b = ButtonFrame(icons, double.NaN, ButtonSize);
            b.Padding = new Thickness(4, 0, 4, 0);
            if (_vertical) { b.Width = ButtonSize; b.Height = double.NaN; b.Padding = new Thickness(0, 4, 0, 4); }
            b.MouseLeftButtonUp += (_, e) => { QuickPanel.Toggle(b); e.Handled = true; };   // Wibn's quick settings, beside the bar
            b.MouseWheel += (_, e) => { Status.ChangeVolume(e.Delta > 0 ? 0.02f : -0.02f); e.Handled = true; };
            return b;
        }

        private Border ClockButton()
        {
            _time = new TextBlock { FontSize = 12, HorizontalAlignment = _vertical ? HorizontalAlignment.Center : HorizontalAlignment.Right, FlowDirection = FlowDirection.LeftToRight };
            _date = new TextBlock { FontSize = 12, HorizontalAlignment = _vertical ? HorizontalAlignment.Center : HorizontalAlignment.Right, FlowDirection = FlowDirection.LeftToRight };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            stack.Children.Add(_time);
            if (CustomTaskbar.ShowDate && ButtonSize >= 32) stack.Children.Add(_date);
            if (_vertical) { stack.Margin = new Thickness(0, 4, 0, 4); _time.FontSize = 11; _date.FontSize = 10; }
            var b = ButtonFrame(stack, double.NaN, ButtonSize);
            if (_vertical) { b.Width = ButtonSize + 8; b.Height = double.NaN; }
            b.MouseLeftButtonUp += (_, e) => { ShellFlyout.Open(b, KeyPress.LWin, KeyPress.N); e.Handled = true; };
            _clock = b;
            return b;
        }

        private Border DesktopCorner()
        {
            var line = new Border
            {
                Width = _vertical ? double.NaN : 1, Height = _vertical ? 1 : double.NaN,
                Background = new SolidColorBrush(Color.FromArgb(0x50, Ink.Color.R, Ink.Color.G, Ink.Color.B)),
                Margin = _vertical ? new Thickness(6, 0, 6, 0) : new Thickness(0, 8, 0, 8),
            };
            var b = new Border
            {
                Width = _vertical ? double.NaN : 10, Height = _vertical ? 10 : double.NaN, Background = Brushes.Transparent,
                Child = line, Margin = _vertical ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0),
                ToolTip = Lang.T("سطح المكتب"),
            };
            line.Opacity = 0;
            b.MouseEnter += (_, _) => line.Opacity = 1;
            b.MouseLeave += (_, _) => line.Opacity = 0;
            b.MouseLeftButtonUp += (_, e) => { ToggleDesktop(); e.Handled = true; };
            return b;
        }

        private static void ToggleDesktop()
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                object? shell = Activator.CreateInstance(type);
                type.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
            catch { KeyPress.Send(KeyPress.LWin, KeyPress.D); }
        }

        // ---- Thicker than Windows' strip: the extra room is asked for as an app bar ----------------------

        private bool _appBar;
        private CustomTaskbar.RECT _appBarWant;
        private int _appBarMsg;

        private void UpdateAppBar(CustomTaskbar.RECT tray, CustomTaskbar.RECT monitor)
        {
            bool horizontal = tray.Width >= tray.Height;
            bool bottom = tray.Bottom >= monitor.Bottom - 1, top = tray.Top <= monitor.Top + 1;
            int extra = (int)Math.Round(CustomTaskbar.ThicknessDip * _scale) - tray.Height;
            if (CustomTaskbar.HideInFullscreen) { RemoveAppBar(); return; }   // the whole screen is the windows' then
            if (CustomTaskbar.Edge != 0) { RemoveAppBar(); return; }           // moved to the top or a side: the work area keeps its room
            // Only beside a normal horizontal taskbar (not Windows' auto-hide, which keeps no room).
            if (!horizontal || tray.Height < 24 || extra <= 0 || !(bottom || top)) { RemoveAppBar(); return; }

            var want = bottom
                ? new CustomTaskbar.RECT { Left = monitor.Left, Right = monitor.Right, Top = tray.Top - extra, Bottom = tray.Top }
                : new CustomTaskbar.RECT { Left = monitor.Left, Right = monitor.Right, Top = tray.Bottom, Bottom = tray.Bottom + extra };
            if (_appBar && Same(want, _appBarWant)) return;   // only when it changes: each change moves maximized windows
            _appBarWant = want;

            if (!_appBar)
            {
                if (_appBarMsg == 0) _appBarMsg = RegisterWindowMessage("WibnAppBar");
                var nw = new CustomTaskbar.APPBARDATA { cbSize = Marshal.SizeOf<CustomTaskbar.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = (uint)_appBarMsg };
                if (CustomTaskbar.SHAppBarMessage(ABM_NEW, ref nw) == IntPtr.Zero) return;
                _appBar = true;
                CustomTaskbar.RememberAppBar(_hwnd, true);
            }
            var abd = new CustomTaskbar.APPBARDATA { cbSize = Marshal.SizeOf<CustomTaskbar.APPBARDATA>(), hWnd = _hwnd, uEdge = bottom ? ABE_BOTTOM : ABE_TOP, rc = want };
            CustomTaskbar.SHAppBarMessage(ABM_QUERYPOS, ref abd);
            if (bottom) abd.rc.Top = abd.rc.Bottom - extra; else abd.rc.Bottom = abd.rc.Top + extra;   // keep the thickness
            CustomTaskbar.SHAppBarMessage(ABM_SETPOS, ref abd);
            CustomTaskbar.RefitMaximizedSoon();
        }

        private void RemoveAppBar()
        {
            if (!_appBar) return;
            var abd = new CustomTaskbar.APPBARDATA { cbSize = Marshal.SizeOf<CustomTaskbar.APPBARDATA>(), hWnd = _hwnd };
            CustomTaskbar.SHAppBarMessage(ABM_REMOVE, ref abd);
            CustomTaskbar.RefitMaximizedSoon();
            _appBar = false;
            _appBarWant = default;
            CustomTaskbar.RememberAppBar(_hwnd, false);
        }

        private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABE_TOP = 1, ABE_BOTTOM = 3;

        // ---- The icons next to the clock --------------------------------------------------------------

        private Border? _chevron;
        private StackPanel? _trayIcons;
        private TrayFlyout? _flyout;
        private readonly Dictionary<TrayHost.Icon, TrayIconView> _trayViews = new();

        /// <summary>The icons chosen to show on the bar; the rest are under the arrow.</summary>
        private void RefreshTray()
        {
            if (_trayIcons == null) return;
            _trayIcons.Children.Clear();
            _trayViews.Clear();
            if (!TrayHost.Active) return;
            foreach (var i in TrayHost.Icons.Where(i => !i.Hidden && i.Image != null && TrayHost.OnBar(i)))
            {
                var v = new TrayIconView(this, i, ButtonSize, onBar: true);
                _trayViews[i] = v;
                _trayIcons.Children.Add(v);
            }
            if (_flyout?.IsOpen == true) _flyout.Fill();
            if (ShapeNow == 2) _placed = default;   // the dock's length changed
        }

        /// <summary>Where an icon's button is on the screen, in pixels (null if this bar doesn't show it).</summary>
        public CustomTaskbar.RECT? TrayIconRect(TrayHost.Icon icon)
        {
            if (!_shown) return null;
            if (_trayViews.TryGetValue(icon, out var v) && v.IsVisible) return ScreenRect(v);
            // Under the arrow: its button in the open panel.
            if (_flyout?.IsOpen == true && _flyout.IconRect(icon) is { } r) return r;
            return null;
        }

        /// <summary>The arrow's place on the screen (for icons under it when its panel is closed).</summary>
        public CustomTaskbar.RECT? ChevronRect() =>
            _shown && _chevron is { IsVisible: true } c ? ScreenRect(c) : null;

        internal static CustomTaskbar.RECT ScreenRect(FrameworkElement v)
        {
            var a = v.PointToScreen(new Point(0, 0));
            var z = v.PointToScreen(new Point(v.ActualWidth, v.ActualHeight));
            return new CustomTaskbar.RECT
            {
                Left = (int)Math.Min(a.X, z.X), Top = (int)Math.Min(a.Y, z.Y),
                Right = (int)Math.Max(a.X, z.X), Bottom = (int)Math.Max(a.Y, z.Y),
            };
        }

        /// <summary>The arrow: the hidden icons in a small panel (or, if Wibn couldn't take the icons, Windows' taskbar for a moment).</summary>
        private void OpenTrayFlyout()
        {
            if (!TrayHost.Active) { CustomTaskbar.Peek(); return; }
            if (_flyout?.IsOpen == true) { _flyout.CloseIt(); _flyout = null; return; }
            TaskbarPreview.HideNow();
            if (_chevron != null) _flyout = new TrayFlyout(this, _chevron);
        }

        internal void CloseFlyout() { _flyout?.CloseIt(); _flyout = null; }

        /// <summary>An icon in the panel was clicked: keep where it is (its app asks soon after), then close the panel.</summary>
        internal void CloseFlyoutFor(TrayHost.Icon icon)
        {
            if (_flyout?.IsOpen == true) _flyout.Remember(icon);
            CloseFlyout();
        }

        // ---- Status and clock --------------------------------------------------------------------

        private void ShowStatus()
        {
            if (_time == null || _date == null) return;
            var now = DateTime.Now;
            var c = CultureInfo.CurrentCulture;
            _time.Text = now.ToString(CustomTaskbar.Seconds ? c.DateTimeFormat.LongTimePattern : c.DateTimeFormat.ShortTimePattern, c);
            _date.Text = CustomTaskbar.DateNumbers
                ? now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)   // numbers: the Gregorian date in 0-9 digits
                : now.ToString(c.DateTimeFormat.ShortDatePattern, c);
            if (_clock != null) _clock.ToolTip = now.ToString(c.DateTimeFormat.LongDatePattern, c);

            if (_net != null)
            {
                _net.Text = Status.Wifi ? "" : "";
                _net.Opacity = Status.Online ? 1 : 0.4;
                _net.ToolTip = Status.Online ? null : Lang.T("ما فيه إنترنت");
            }
            if (_vol != null)
            {
                float v = Status.Volume;
                _vol.Text = Status.Muted ? "" : v <= 0.01 ? "" : v < 0.34 ? "" : v < 0.67 ? "" : "";
                _vol.ToolTip = Status.Muted ? Lang.T("مكتوم") : $"{Math.Round(v * 100)}%";
            }
            if (_bat != null)
            {
                if (Status.Battery is { } p)
                {
                    int step = Math.Clamp((int)Math.Round(p / 10.0), 0, 10);
                    _bat.Text = Status.Charging
                        ? (step == 10 ? "" : ((char)(0xE85A + step)).ToString())
                        : (step == 10 ? "" : ((char)(0xE850 + step)).ToString());
                    _bat.ToolTip = $"{p}%";
                    _bat.Visibility = Visibility.Visible;
                }
                else _bat.Visibility = Visibility.Collapsed;
            }
        }

        // ---- Menus ---------------------------------------------------------------------------------

        internal static ContextMenu NewMenu()
        {
            var app = Application.Current;
            var menu = new ContextMenu { FlowDirection = Lang.Flow };
            menu.Style = (Style)app.FindResource("DarkContextMenu");
            menu.Resources[typeof(MenuItem)] = app.FindResource("DarkMenuItem");
            menu.Resources[MenuItem.SeparatorStyleKey] = app.FindResource("DarkMenuSeparator");
            return menu;
        }

        internal static MenuItem Item(string header, Action click, string? glyph = null)
        {
            var i = new MenuItem { Header = header };
            if (glyph != null) i.Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 };
            i.Click += (_, _) => click();
            return i;
        }

        internal void OpenMenu(ContextMenu menu, UIElement target, bool atMouse = false)
        {
            TaskbarPreview.HideNow();
            menu.PlacementTarget = target;
            if (atMouse) menu.Placement = PlacementMode.MousePoint;   // where the right-click was
            else
            {
                menu.Placement = _vertical ? PlacementMode.Right : _top ? PlacementMode.Bottom : PlacementMode.Top;
                if (_vertical && FlowDirection == FlowDirection.RightToLeft) menu.Placement = PlacementMode.Left;
            }
            _wpfMenu = menu;
            GlassMenu.OpenMenu(menu);
            _glassMenu = menu.IsOpen ? null : GlassMenu.Last;
        }

        // The bar's own right-click menu: it goes away with the bar when the bar hides.
        private GlassMenu? _glassMenu;
        private ContextMenu? _wpfMenu;

        private void CloseMyMenu()
        {
            if (_glassMenu is { IsClosed: false } g) g.CloseIt();
            _glassMenu = null;
            if (_wpfMenu is { IsOpen: true } w) w.IsOpen = false;
            _wpfMenu = null;
        }

        /// <summary>"Hide when a window is under it", on or off (in the bar's and the clock's menus).</summary>
        internal static MenuItem CoverToggle()
        {
            var i = Item(Lang.T("يختفي لما تكون نافذة تحته"), () => CustomTaskbar.HideOverWindow = !CustomTaskbar.HideOverWindow);
            i.IsCheckable = true;
            i.IsChecked = CustomTaskbar.HideOverWindow;
            return i;
        }

        /// <summary>"Lock", on or off (every bar's menu): while it's on, no bar can be dragged to another place or resized.</summary>
        internal static MenuItem LockToggle()
        {
            var i = Item(Lang.T("تثبيت"), () => CustomTaskbar.Locked = !CustomTaskbar.Locked, "");
            i.IsCheckable = true;
            i.IsChecked = CustomTaskbar.Locked;
            return i;
        }

        /// <summary>The text and icons' color on every bar, from any bar's menu: by itself, or one of a few colors
        /// (any other color on the Taskbar page).</summary>
        internal static MenuItem InkMenu()
        {
            var menu = new MenuItem { Header = Lang.T("لون الكتابة والأيقونات") };
            menu.Icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 };
            int now = CustomTaskbar.InkColor;
            var auto = Item(Lang.T("تلقائي (حسب اللي وراه)"), () => CustomTaskbar.InkColor = -1);
            auto.IsCheckable = true;
            auto.IsChecked = now < 0;
            menu.Items.Add(auto);
            menu.Items.Add(new Separator());
            foreach (var (name, rgb) in InkColors)
            {
                int value = rgb;
                var i = new MenuItem { Header = Lang.T(name), IsCheckable = true, IsChecked = now == value };
                i.Icon = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)) };
                i.Click += (_, _) => CustomTaskbar.InkColor = value;
                menu.Items.Add(i);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.T("لون ثاني…"), () => (Application.Current as App)?.ShowTaskbarSettings()));
            return menu;
        }

        internal static readonly (string Name, int Rgb)[] InkColors =
        {
            ("أبيض", 0xF5F5F7), ("أسود", 0x1C1C1E), ("أزرق", 0x4C8DFF), ("أخضر", 0x34C759),
            ("أحمر", 0xFF453A), ("ذهبي", 0xFFD60A), ("وردي", 0xFF6BB5), ("بنفسجي", 0xBF5AF2),
        };

        /// <summary>The date under the clock: on or off, and in Windows' format or in numbers (the bar's and the clock's menus).</summary>
        internal static MenuItem DateMenu()
        {
            var menu = new MenuItem { Header = Lang.T("التاريخ") };
            menu.Icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 };
            var show = Item(Lang.T("التاريخ تحت الساعة"), () => CustomTaskbar.ShowDate = !CustomTaskbar.ShowDate);
            show.IsCheckable = true;
            show.IsChecked = CustomTaskbar.ShowDate;
            menu.Items.Add(show);
            menu.Items.Add(new Separator());
            var sample = DateTime.Now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            foreach (var (name, numbers) in new[] { (Lang.T("بنفس صيغة ويندوز"), false), (Lang.T("بالأرقام") + "  " + sample, true) })
            {
                bool value = numbers;
                var i = Item(name, () => { CustomTaskbar.DateNumbers = value; if (!CustomTaskbar.ShowDate) CustomTaskbar.ShowDate = true; });
                i.IsCheckable = true;
                i.IsChecked = CustomTaskbar.DateNumbers == value;
                menu.Items.Add(i);
            }
            return menu;
        }

        /// <summary>"Show in streams", on or off (the bar's, the clock's and the info bars' menus).</summary>
        internal static MenuItem StreamsToggle()
        {
            var i = Item(Lang.T("يظهر في البث"), () => CustomTaskbar.ShowInStreams = !CustomTaskbar.ShowInStreams);
            i.IsCheckable = true;
            i.IsChecked = CustomTaskbar.ShowInStreams;
            return i;
        }

        private void BarMenu()
        {
            var menu = NewMenu();
            menu.Items.Add(LockToggle());
            menu.Items.Add(CoverToggle());
            menu.Items.Add(StreamsToggle());
            menu.Items.Add(InkMenu());
            menu.Items.Add(DateMenu());
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.T("إعدادات تاسك بار Wibn"), () => (Application.Current as App)?.ShowTaskbarSettings(), ""));
            menu.Items.Add(Item(Lang.T("مدير المهام"), () => TaskbarApps.Launch("taskmgr.exe"), ""));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.T("رجّع تاسك بار ويندوز"), () => CustomTaskbar.Enabled = false, ""));
            OpenMenu(menu, _root, atMouse: true);
        }

        // ---- Window plumbing -------------------------------------------------------------------------

        public void CloseBar()
        {
            // Every step on its own: one failing must never leave the window up (it would stay
            // on the screen forever, even over full-screen apps, with nothing moving it).
            void Step(string what, Action a) { try { a(); } catch (Exception ex) { CrashLog.Write("taskbar close: " + what, ex); } }
            Step("app bar", RemoveAppBar);
            Step("slide", () => { StopSlide(); StopClockSlide(); });
            Step("refresh", _refresh.Stop);
            Step("glass", () => { _glassCheck.Stop(); StopGlass(); });
            Step("clock", CloseClockWindow);
            Step("events", () => { Status.Updated -= ShowStatus; InputLang.Changed -= ShowLang; TrayHost.Changed -= RefreshTray; LiquidGlass.GpuBack -= OnGpuBack; });
            Step("flyout", () => _flyout?.CloseIt());
            Step("preview", TaskbarPreview.HideNow);
            Step("shell hook", () => { if (_primary) DeregisterShellHookWindow(_hwnd); });
            TaskbarApps.Ours.Remove(_hwnd);
            Gone = true;
            try { Close(); }
            catch (Exception ex) { CrashLog.Write("taskbar close", ex); try { Hide(); } catch { } }
        }

        /// <summary>Closed for good (not just hidden for a full-screen app).</summary>
        internal bool Gone { get; private set; }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE) { handled = true; return (IntPtr)MA_NOACTIVATE; }
            if (_appBarMsg != 0 && msg == _appBarMsg && w.ToInt32() == 1 /* ABN_POSCHANGED */) _appBarWant = default;
            if (msg == 0x001A /* WM_SETTINGCHANGE */ && w.ToInt32() == 0x14 /* SPI_SETDESKWALLPAPER */) foreach (var g in _glasses) g.Refresh();
            if (_shellMsg != 0 && msg == _shellMsg)
            {
                int code = w.ToInt32();
                if (code == HSHELL_FLASH) Flashing.Add(l);
                else if (code is HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED) Flashing.Remove(l);
                else if (code == HSHELL_WINDOWDESTROYED) Flashing.Remove(l);
                if (!_soon.IsEnabled) _soon.Start();
            }
            return IntPtr.Zero;
        }

        private bool _lightNow;   // what the glass last said is behind

        /// <summary>It was away because the PC was left alone (CustomTaskbar.IdleHidden): it slides back in.</summary>
        internal bool IdleBack;

        /// <summary>The text color chosen (or back to by itself): everything in it now, "white" icons too.</summary>
        internal void ReInk()
        {
            SetInk(_lightNow);
            _signature = "";   // the app buttons again, with their icons in the new color
            RefreshApps();
            RefreshTray();
        }

        /// <summary>
        /// The clock's own bar's text color (on its own edge, e.g. at the top): for what's behind its own glass. It
        /// had the apps' bar's: dark over a light page at the bottom, so at the top over a dark one it couldn't be read.
        /// With the clock beside the apps it's the same as <see cref="Ink"/>.
        /// </summary>
        internal readonly SolidColorBrush TrayInk = new(Colors.White);
        private bool? _trayLight;   // what the clock's own bar's glass last said is behind (null: none yet)

        private static Color InkFor(bool lightBehind) =>
            CustomTaskbar.FixedInk ?? (lightBehind ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7));

        private void SetTrayInk(bool lightBehind)
        {
            _trayLight = lightBehind;
            TrayInk.Color = InkFor(lightBehind);
        }

        internal void SetInk(bool lightBehind)
        {
            _lightNow = lightBehind;
            var ink = InkFor(lightBehind);
            Ink.Color = ink;
            // The clock's own bar keeps its own (once its glass said); beside the apps it's the same.
            TrayInk.Color = _clockWin != null ? InkFor(_trayLight ?? false) : ink;
            Hover.Color = Color.FromArgb(0x24, ink.R, ink.G, ink.B);
            Pressed.Color = Color.FromArgb(0x16, ink.R, ink.G, ink.B);
            ActiveBack.Color = Color.FromArgb(0x18, ink.R, ink.G, ink.B);
            Foreground = Ink;
        }

        // ---- Liquid glass (the same as the widgets': the wallpaper behind, blurred and bent) ----------

        /// <summary>The Liquid Glass page changed something: redo the glass with it.</summary>
        public void RefreshGlass()
        {
            if (CustomTaskbar.Look != 0) return;
            foreach (var p in Pieces()) p.Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E));
            RestartGlass();
        }

        private Brush _cardBack = new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E));

        /// <summary>What has a background: the whole bar, or the two pieces when split.</summary>
        private IEnumerable<Border> Pieces()
        {
            if (_appsCard != null && _trayCard != null) { yield return _appsCard; yield return _trayCard; }
            else yield return _card;
        }

        /// <summary>Each piece with the window and host it's in (the clock's piece may be in its own window).</summary>
        private IEnumerable<(Window Window, FrameworkElement Host, Border Piece)> GlassPieces()
        {
            foreach (var p in Pieces())
            {
                if (p == _trayCard && _clockWin != null && p.Parent == _clockWin.Host) { if (_clockWin.IsVisible) yield return (_clockWin, _clockWin.Host, p); }
                else if (_shown) yield return (this, _host, p);
            }
        }

        /// <summary>A bar's (or a piece's) background, edge and corners for the chosen look.</summary>
        private void StylePiece(Border b, int shape)
        {
            b.CornerRadius = new CornerRadius(_radius);
            b.Background = _cardBack;
            b.BorderThickness = new Thickness(shape == 0 ? 0 : 1);
            b.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        }

        private void RestartGlass()
        {
            if (CustomTaskbar.Look != 0) return;
            StopGlass();
            _glassSoon.Stop();
            _glassSoon.Start();
        }

        private bool _resizeQueued;

        /// <summary>
        /// A piece grew or shrank (an app opened or closed, the clock got wider): its glass takes the new size where
        /// it is, once the layout is done. Made again instead, it was away for a moment each time (the bar showed its
        /// plain color until the new glass got a picture): the glass "went and came back".
        /// </summary>
        private void ResizeGlassSoon()
        {
            if (_resizeQueued) return;
            _resizeQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _resizeQueued = false;
                if (CustomTaskbar.Look != 0) return;
                if (_glasses.Count == 0 || _glassSoon.IsEnabled) { RestartGlass(); return; }
                foreach (var (window, host, piece) in GlassPieces())
                {
                    var g = _glasses.FirstOrDefault(x => x.Target == piece);
                    if (g == null)
                    {
                        if (piece.ActualWidth >= 4) { RestartGlass(); return; }   // a piece that had none: all again
                        continue;
                    }
                    Point at = piece.TranslatePoint(new Point(0, 0), host);
                    if (!g.Resize(new Thickness(at.X, at.Y, 0, 0))) { RestartGlass(); return; }
                }
            }), DispatcherPriority.Loaded);
        }

        /// <summary>Streaming stopped: the glass drawn the old way meanwhile goes back on the graphics card.</summary>
        private void OnGpuBack()
        {
            if (_glasses.Count > 0 && CustomTaskbar.Look == 0) RestartGlass();
        }

        /// <summary>
        /// Every few seconds while it shows: its glass is still there. A glass that didn't start (the bar wasn't
        /// on the screen yet) or stopped left it see-through or with an old picture: started again.
        /// </summary>
        private bool _noGlass;   // this PC can't have it: not tried again and again

        private void CheckGlass()
        {
            if (_noGlass || CustomTaskbar.Look != 0 || !GlassSettings.Taskbar.On || _glassSoon.IsEnabled || _movingBar) return;
            if (!Showing || _slideClock != null) return;
            int want = GlassPieces().Count(p => p.Piece.ActualWidth >= 4);
            if (want == 0) return;
            if (_glasses.Count < want || _glasses.Any(g => !g.Running)) RestartGlass();
        }

        private void StopGlass()
        {
            foreach (var g in _glasses) g.Dispose();
            _glasses.Clear();
            _wallpaper.Stop();
            _trayLight = null;   // (its new glass tells again)
        }

        private void StartGlass()
        {
            StopGlass();
            if (!(_shown || ClockShowing) || CustomTaskbar.Look != 0) return;
            if (!GlassSettings.Taskbar.On)
            {
                // Turned off on the Liquid Glass page: plain dark gray.
                foreach (var p in Pieces()) p.Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E));
                SetInk(false);
                return;
            }
            try
            {
                // The look (bend, colors, frost, tint, rim) is the one set on the Liquid Glass page.
                UpdateLayout();
                _clockWin?.UpdateLayout();
                bool first = true;
                foreach (var (window, host, piece) in GlassPieces())
                {
                    if (piece.ActualWidth < 4) continue;
                    // Its plain color until the new glass shows (not see-through, not the old glass's last picture).
                    piece.Background = _cardBack;
                    Point at = piece.TranslatePoint(new Point(0, 0), host);
                    // Live: what's really behind the bar (windows, a screen-edge light, videos…). While a window shrinks
                    // or grows over it (minimize, restore…) it shows the wallpaper instead (see GlassCalm).
                    var glass = new LiquidGlass(window, host, piece, new Thickness(at.X, at.Y, 0, 0), _radius, GlassSettings.Taskbar,
                                                tint: CustomTaskbar.GlassTint(), live: true);
                    if (!glass.Available) { _noGlass = true; return; }   // stays the plain color
                    _glasses.Add(glass);
                    if (_clockWin != null && window == _clockWin)
                        glass.LightBehindChanged += light => SetTrayInk(light);   // the clock's own bar: for what's behind it there
                    else if (first)
                    {
                        glass.LightBehindChanged += light => SetInk(light);   // the apps' piece sets the icons' color
                        first = false;
                    }
                    glass.Start();
                }
                if (_glasses.Count > 0) _wallpaper.Start();
            }
            catch (Exception ex) { CrashLog.Write("taskbar glass", ex); }
        }

        /// <summary>Is Windows' own taskbar laid out right to left (Arabic / Hebrew Windows)?</summary>
        private static bool WindowsIsRtl()
        {
            IntPtr tray = TrayHost.ExplorerTray();
            return tray != IntPtr.Zero && (GetWindowLongPtr(tray, GWL_EXSTYLE).ToInt64() & WS_EX_LAYOUTRTL) != 0;
        }

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYOUTRTL = 0x00400000;
        private const int DWMWA_EXCLUDED_FROM_PEEK = 12, DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_DONOTROUND = 1, DWMWCP_ROUND = 2;
        private const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        private const int HSHELL_WINDOWDESTROYED = 2, HSHELL_WINDOWACTIVATED = 4, HSHELL_RUDEAPPACTIVATED = 0x8004, HSHELL_FLASH = 0x8006;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x10;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    }

    /// <summary>One app's button on the bar: its icon, a line under it while it runs, and its menu.</summary>
    internal sealed class AppButton : Border
    {
        private readonly TaskbarBar _bar;
        private readonly Image _icon = new();
        private readonly Border _line = new() { CornerRadius = new CornerRadius(1.5) };
        private readonly TextBlock _label = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        private string _iconFor = "";
        private Color? _iconTint;   // the color its "white" icon is in (null = its own colors)
        // Unread messages (from the window's name, like "(3) Discord"): a red dot or count at the icon's corner.
        private readonly Border _badge = new()
        {
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0x3B, 0x3B)), CornerRadius = new CornerRadius(7),
            MinWidth = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), BorderThickness = new Thickness(1),
        };
        private readonly TextBlock _badgeText = new()
        {
            FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, -1, 3, 0),
        };
        private Point? _press;
        private bool _dragging;
        private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(450) };

        public TaskbarApps.Group? Group { get; private set; }

        public AppButton(TaskbarBar bar)
        {
            _bar = bar;
            CornerRadius = new CornerRadius(5);
            Background = Brushes.Transparent;
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
            _icon.Width = _icon.Height = bar.IconPx;
            _icon.VerticalAlignment = VerticalAlignment.Center;
            _icon.HorizontalAlignment = HorizontalAlignment.Center;

            var content = new Grid();
            // The hover highlight: a layer of its own, see-through until the mouse comes, then it fades in (and out).
            _hoverLayer.CornerRadius = new CornerRadius(5);
            _hoverLayer.Background = bar.Hover;
            _hoverLayer.Opacity = 0;
            _hoverLayer.IsHitTestVisible = false;
            content.Children.Add(_hoverLayer);
            var inner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(_icon);
            inner.Children.Add(_label);
            content.Children.Add(inner);
            content.Children.Add(_line);
            content.Children.Add(_badge);
            _badge.Child = _badgeText;
            Child = content;

            bool labels = CustomTaskbar.Labels && !bar.Vertical;
            _label.Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
            _label.Foreground = bar.Ink;
            Height = bar.ButtonSize;
            if (labels) { MaxWidth = 170; MinWidth = bar.ButtonSize; Padding = new Thickness(8, 0, 8, 0); inner.HorizontalAlignment = HorizontalAlignment.Left; _hoverLayer.Margin = new Thickness(-8, 0, -8, 0); }
            else Width = bar.ButtonSize;
            Margin = bar.Vertical ? new Thickness(0, 2, 0, 2) : new Thickness(2, 0, 2, 0);
            if (bar.Vertical)
            {
                _line.Width = 3; _line.HorizontalAlignment = HorizontalAlignment.Left; _line.VerticalAlignment = VerticalAlignment.Center;
                _line.Margin = new Thickness(1, 0, 0, 0);
            }
            else
            {
                _line.Height = 3; _line.VerticalAlignment = bar.AtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                _line.HorizontalAlignment = HorizontalAlignment.Center; _line.Margin = new Thickness(0, 1, 0, 1);
            }

            MouseEnter += (_, _) => { FadeHover(true); if (Group?.Windows.Count > 0) _hover.Start(); else ToolTip = Group?.Name; };
            MouseLeave += (_, _) => { FadeHover(false); _hover.Stop(); Paint(); TaskbarPreview.HideSoon(); };
            _hover.Tick += (_, _) => { _hover.Stop(); if (IsMouseOver && !_dragging && !GlassMenu.AnyOpen) ShowPreview(); };
            // Right-click: the windows' pictures never come up over its menu.
            PreviewMouseRightButtonDown += (_, _) => { _hover.Stop(); TaskbarPreview.HideNow(); };
            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
            MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle && Group != null) TaskbarApps.Launch(Group.Launch); };
            MouseRightButtonUp += (_, e) => { Menu(); e.Handled = true; };
            // The wheel on an app: its own volume up or down.
            MouseWheel += (_, e) =>
            {
                if (Group == null) return;
                _hover.Stop(); TaskbarPreview.HideSoon();
                WheelVolume.App(this, Group, e.Delta);
                e.Handled = true;
            };
        }

        private bool _active, _flash;

        /// <summary>Shows a group's state (called on every refresh).</summary>
        public void Show(TaskbarApps.Group g, IntPtr foreground)
        {
            Group = g;
            Color? tint = CustomTaskbar.WhiteIcons ? CustomTaskbar.FixedInk ?? Colors.White : null;
            if (_iconFor != g.IconSource || _iconTint != tint)
            {
                var img = TaskbarApps.Icon(g.IconSource, g.Windows.FirstOrDefault()?.Hwnd ?? IntPtr.Zero);
                if (img != null)
                {
                    _iconFor = g.IconSource;
                    _iconTint = tint;
                    _icon.Source = tint is { } t ? TaskbarApps.Tint(img, t) : img;
                }
                // None yet: the icon it had stays (never an empty button) and it's asked again on the next refresh.
            }
            _active = g.Windows.Any(w => w.Hwnd == foreground);
            _flash = !_active && g.Windows.Any(w => TaskbarBar.Flashing.Contains(w.Hwnd));
            int unread = g.Windows.Count == 0 ? -1 : g.Windows.Max(w => TaskbarApps.Unread(w.Title));
            _badge.Visibility = unread >= 0 ? Visibility.Visible : Visibility.Collapsed;
            _badgeText.Text = unread > 99 ? "99+" : unread > 0 ? unread.ToString() : "";
            _badgeText.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
            _badge.Height = unread > 0 ? 14 : 8;
            _badge.MinWidth = unread > 0 ? 14 : 8;
            _label.Text = g.Windows.Count == 1 ? g.Windows[0].Title : g.Name;
            int n = g.Windows.Count;
            _line.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            double len = _active ? 16 : 6;
            if (_bar.Vertical) _line.Height = len; else _line.Width = len;
            _line.Background = _active ? TaskbarBar.Accent : new SolidColorBrush(Color.FromArgb(0x99, _bar.Ink.Color.R, _bar.Ink.Color.G, _bar.Ink.Color.B));
            if (n > 0) ToolTip = null;
            Paint();
        }

        private void Paint()
        {
            // (The hover is its own layer on top, see FadeHover.)
            Background = _flash ? TaskbarBar.FlashBack : _active ? _bar.ActiveBack : Brushes.Transparent;
        }

        private readonly Border _hoverLayer = new();
        private static readonly System.Windows.Media.Animation.IEasingFunction HoverEase = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };

        /// <summary>The hover highlight fades in quickly and smoothly when the mouse comes, and out when it goes.</summary>
        private void FadeHover(bool on)
        {
            var a = new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 120 : 180)) { EasingFunction = HoverEase };
            _hoverLayer.BeginAnimation(OpacityProperty, a);
        }

        private void ShowPreview()
        {
            if (Group == null || Group.Windows.Count == 0 || GlassMenu.AnyOpen) return;
            TaskbarPreview.ShowFor(this, _bar, Group);
        }

        // ---- Clicks and dragging -----------------------------------------------------------------

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _press = e.GetPosition(_bar);
            _dragging = false;
            Background = _bar.Pressed;
            CaptureMouse();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_press == null || e.LeftButton != MouseButtonState.Pressed || Group == null) return;
            var p = e.GetPosition(_bar);
            if (!_dragging && (p - _press.Value).Length < 6) return;
            if (!_dragging) { _dragging = true; TaskbarPreview.HideNow(); _hover.Stop(); }
            if (!IsMouseCaptured) CaptureMouse();   // keeps following the mouse even off the button
            // Which slot is the mouse over? Anywhere among all the apps, pinned and open (as on Windows' taskbar):
            // kept apart, a pinned app stopped at the last pinned one and an open one at the first open one.
            var same = _bar.AppButtons();
            int index = 0;
            foreach (var other in same)
            {
                if (other == this) continue;
                var c = other.TranslatePoint(new Point(other.ActualWidth / 2, other.ActualHeight / 2), _bar);
                bool after = _bar.Vertical ? p.Y > c.Y : p.X > c.X;   // same (mirrored) coordinates for both
                if (after) index++;
            }
            int now = same.IndexOf(this);
            if (index != now) _bar.MoveButton(this, index);   // (the apps' row holds only the app buttons)
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            ReleaseMouseCapture();
            bool wasDrag = _dragging;
            _press = null;
            _dragging = false;
            Paint();
            e.Handled = true;
            if (Group == null) return;
            if (wasDrag)
            {
                if (Group.Pin != null) TaskbarApps.MovePin(Group.Pin, _bar.PinnedButtons().IndexOf(this));
                TaskbarApps.SetOrder(_bar.AppButtons().Where(b => b.Group != null).Select(b => b.Group!.Key));
                CustomTaskbar.RefreshAll();
                return;
            }
            if (!IsMouseOver) return;
            Click();
        }

        private void Click()
        {
            var g = Group!;
            TaskbarBar.Flashing.RemoveWhere(h => g.Windows.Any(w => w.Hwnd == h));
            if (g.Windows.Count == 0 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                TaskbarApps.Launch(g.Launch);
                return;
            }
            IntPtr fg = TaskbarApps.Foreground();
            if (g.Windows.Count == 1)
            {
                var h = g.Windows[0].Hwnd;
                TaskbarPreview.HideNow();
                if (h == fg && !TaskbarApps.IsMinimized(h)) TaskbarApps.Minimize(h);
                else TaskbarApps.Activate(h);
            }
            else
            {
                // Several windows: a click brings them all up over every other window, the next click minimizes
                // them all (one of them is picked from the pictures over the button). Only "all up" when they really
                // are all on top: one in front with the others behind other apps' windows still brings them up.
                TaskbarPreview.HideNow();
                var hwnds = g.Windows.Select(w => w.Hwnd).ToList();
                bool up = hwnds.Contains(fg) && TaskbarApps.AllOnTop(hwnds);
                if (up) foreach (var w in g.Windows) TaskbarApps.Minimize(w.Hwnd);
                else TaskbarApps.ShowAll(g.Windows.Select(w => w.Hwnd).ToList());
            }
            _bar.Dispatcher.BeginInvoke(new Action(() => _bar.RefreshApps()), DispatcherPriority.Background);
        }

        private void Menu()
        {
            if (Group == null) return;
            _hover.Stop();
            TaskbarPreview.HideNow();
            var g = Group;
            var menu = TaskbarBar.NewMenu();
            // Its recent files (Windows' jump list), opened with the app itself when it's a normal program.
            List<TaskbarAppMenu.Recent> recent = new();
            try { recent = TaskbarAppMenu.RecentFiles(g); } catch (Exception ex) { CrashLog.Write("taskbar recent", ex); }
            string? program = TaskbarAppMenu.ProgramOf(g);
            if (TaskbarAppMenu.RecentMenu(recent, program) is { } sub)
            {
                menu.Items.Add(sub);
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(TaskbarBar.Item(g.Name, () => TaskbarApps.Launch(g.Launch)));
            if (TaskbarAppMenu.CanRunAsAdmin(g))
                menu.Items.Add(TaskbarBar.Item(Lang.T("شغّل كمسؤول"), () => TaskbarAppMenu.RunAsAdmin(g), ""));
            if (program != null)
                menu.Items.Add(TaskbarBar.Item(Lang.T("افتح مكان الملف"), () => TaskbarAppMenu.OpenLocation(g), ""));
            if (g.Pin != null)
                menu.Items.Add(TaskbarBar.Item(Lang.T("شيله من التاسك بار"), () => { TaskbarApps.Unpin(g.Pin); CustomTaskbar.RefreshAll(); }, ""));
            else
                menu.Items.Add(TaskbarBar.Item(Lang.T("ثبّته في التاسك بار"), () => { TaskbarApps.PinGroup(g); CustomTaskbar.RefreshAll(); }, ""));
            if (program != null)
                menu.Items.Add(TaskbarBar.Item(Lang.T("الخصائص"), () => TaskbarAppMenu.Properties(g), ""));
            if (g.Windows.Count > 0)
            {
                menu.Items.Add(new Separator());
                if (TaskbarAppMenu.CanEndTask(g))
                    menu.Items.Add(TaskbarBar.Item(Lang.T("إنهاء المهمة"), () => TaskbarAppMenu.EndTask(g), ""));
                if (g.Windows.Count == 1)
                    menu.Items.Add(TaskbarBar.Item(Lang.T("سكّر النافذة"), () => TaskbarApps.Close(g.Windows[0].Hwnd), ""));
                else
                    menu.Items.Add(TaskbarBar.Item(Lang.F("سكّر كل النوافذ ({0})", g.Windows.Count), () => { foreach (var w in g.Windows) TaskbarApps.Close(w.Hwnd); }, ""));
            }
            _bar.OpenMenu(menu, this);
        }
    }

    /// <summary>One icon next to the clock: clicks and hovering go to its app, like on Windows' taskbar.</summary>
    internal sealed class TrayIconView : Border
    {
        private readonly TrayHost.Icon _icon;
        private readonly TaskbarBar _bar;
        private readonly bool _onBar;
        private bool _double;

        public TrayIconView(TaskbarBar bar, TrayHost.Icon icon, double size, bool onBar)
        {
            _bar = bar;
            _icon = icon;
            _onBar = onBar;
            CornerRadius = new CornerRadius(5);
            Background = Brushes.Transparent;
            Width = onBar ? (bar.Vertical ? size : Math.Max(24, size * 0.72)) : size;
            Height = onBar ? (bar.Vertical ? Math.Max(24, size * 0.72) : size) : size;
            var img = new Image { Source = CustomTaskbar.WhiteIcons ? TaskbarApps.Tint(icon.Image, CustomTaskbar.FixedInk ?? Colors.White) : icon.Image, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Child = img;
            if (!string.IsNullOrWhiteSpace(icon.Tip) && (icon.ShowTip || icon.Version < 4)) ToolTip = icon.Tip;

            Brush hover = onBar ? bar.Hover : new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            MouseEnter += (_, _) => { Background = hover; TrayHost.Hover(_icon, true); };
            MouseLeave += (_, _) => { Background = Brushes.Transparent; TrayHost.Hover(_icon, false); };
            MouseMove += (_, _) => TrayHost.Mouse(_icon, 0x200 /* WM_MOUSEMOVE */);
            MouseDown += OnDown;
            MouseUp += OnUp;
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (e.ChangedButton == MouseButton.Left) { _double = e.ClickCount == 2; TrayHost.LeftDown(_icon, _double); }
            else if (e.ChangedButton == MouseButton.Right) TrayHost.RightDown(_icon);
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            // Its window opens next, where the icon was. A right click keeps the panel open: the app's menu opens
            // over it, and the panel closes only on a left click somewhere else.
            if (!_onBar && e.ChangedButton != MouseButton.Right) _bar.CloseFlyoutFor(_icon);
            if (e.ChangedButton == MouseButton.Left) TrayHost.LeftUp(_icon, _double);
            else if (e.ChangedButton == MouseButton.Right) TrayHost.RightUp(_icon);
            else if (e.ChangedButton == MouseButton.Middle) TrayHost.MiddleClick(_icon);
        }
    }

    /// <summary>The network, volume and battery (one copy for all bars, updated every second).</summary>
    internal static class Status
    {
        public static bool Online, Wifi, Muted, Charging;
        public static float Volume;
        public static int? Battery;
        public static event Action? Updated;

        private static readonly DispatcherTimer _timer = Start();
        private static MMDeviceEnumerator? _enumerator;
        private static MMDevice? _device;
        private static int _ticks;

        private static DispatcherTimer Start()
        {
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += (_, _) => { try { Update(); } catch { } Updated?.Invoke(); };
            t.Start();
            return t;
        }

        private static void Update()
        {
            if (!CustomTaskbar.Running) return;
            if (_ticks++ % 5 == 0)
            {
                // Every 5 s: the network and which speaker is the default.
                var up = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                                && n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                                && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                                && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                Online = up.Count > 0 && System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
                Wifi = up.Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
                       && !up.Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Ethernet);
                try
                {
                    _enumerator ??= new MMDeviceEnumerator();
                    var d = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (_device == null || _device.ID != d.ID) { _device?.Dispose(); _device = d; } else d.Dispose();
                }
                catch { _device = null; }

                var power = System.Windows.Forms.SystemInformation.PowerStatus;
                Battery = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) || power.BatteryLifePercent > 1.0f
                    ? null : (int)Math.Round(power.BatteryLifePercent * 100);
                Charging = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            }
            if (_device != null)
            {
                try
                {
                    Volume = _device.AudioEndpointVolume.MasterVolumeLevelScalar;
                    Muted = _device.AudioEndpointVolume.Mute;
                }
                catch { _device = null; }
            }
        }

        public static void SetVolume(float to)
        {
            try
            {
                if (_device == null) Update();
                if (_device == null) return;
                var v = _device.AudioEndpointVolume;
                v.MasterVolumeLevelScalar = Math.Clamp(to, 0f, 1f);
                if (v.Mute && to > 0) v.Mute = false;
                Volume = v.MasterVolumeLevelScalar;
                Muted = v.Mute;
                Updated?.Invoke();
            }
            catch { }
        }

        public static void ToggleMute()
        {
            try
            {
                if (_device == null) Update();
                if (_device == null) return;
                var v = _device.AudioEndpointVolume;
                v.Mute = !v.Mute;
                Muted = v.Mute;
                Updated?.Invoke();
            }
            catch { }
        }

        public static void ChangeVolume(float by)
        {
            try
            {
                if (_device == null) return;
                var v = _device.AudioEndpointVolume;
                v.MasterVolumeLevelScalar = Math.Clamp(v.MasterVolumeLevelScalar + by, 0f, 1f);
                if (v.Mute && by > 0) v.Mute = false;
                Volume = v.MasterVolumeLevelScalar;
                Muted = v.Mute;
                Updated?.Invoke();
            }
            catch { }
        }
    }

    /// <summary>Presses keys as if typed (Win, Win+S…), for the buttons that open Windows' own panels.</summary>
    internal static class KeyPress
    {
        public const byte LWin = 0x5B, Space = 0x20, Tab = 0x09, S = 0x53, A = 0x41, N = 0x4E, X = 0x58, D = 0x44;

        public static void Send(params byte[] keys)
        {
            foreach (var k in keys) keybd_event(k, 0, KEYEVENTF_EXTENDEDKEY(k), UIntPtr.Zero);
            foreach (var k in keys.Reverse()) keybd_event(k, 0, KEYEVENTF_EXTENDEDKEY(k) | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static uint KEYEVENTF_EXTENDEDKEY(byte k) => k == LWin ? 1u : 0u;
        private const uint KEYEVENTF_KEYUP = 2;
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    }

    /// <summary>The keyboard language of the window you're typing in (checked 5 times a second, it's cheap).</summary>
    internal static class InputLang
    {
        public static string Language = "", Region = "";
        public static bool Many;
        public static event Action? Changed;

        private static readonly DispatcherTimer _timer = Start();
        private static IntPtr _last = new(-1);
        private static int _lastCount = -1;

        private static DispatcherTimer Start()
        {
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            t.Tick += (_, _) => { if (CustomTaskbar.Running) Update(); };
            t.Start();
            return t;
        }

        /// <summary>Right away (a new bar asks before the first tick).</summary>
        public static void Touch() { if (_lastCount < 0) Update(); }

        private static void Update()
        {
            IntPtr fg = GetForegroundWindow();
            uint thread = GetWindowThreadProcessId(fg, out _);
            // A Store app's typing happens in its inner window.
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            if (cls.ToString() == "ApplicationFrameWindow")
            {
                IntPtr core = FindWindowEx(fg, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (core != IntPtr.Zero) thread = GetWindowThreadProcessId(core, out _);
            }
            IntPtr hkl = GetKeyboardLayout(thread);
            if (hkl == IntPtr.Zero) hkl = GetKeyboardLayout(0);
            int count = GetKeyboardLayoutList(0, null);
            if (hkl == _last && count == _lastCount) return;
            _last = hkl;
            _lastCount = count;
            Many = count > 1;
            int langId = (int)(hkl.ToInt64() & 0xFFFF);
            try
            {
                var culture = new CultureInfo(langId);
                Language = culture.ThreeLetterISOLanguageName.ToUpperInvariant();
                try { Region = new RegionInfo(culture.Name).TwoLetterISORegionName; } catch { Region = ""; }
            }
            catch { Language = "?"; Region = ""; }
            Changed?.Invoke();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, IntPtr[]? list);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    }
}
