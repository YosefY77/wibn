using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// One widget on the desktop: under every window (on the desktop, like its icons, and still there with
    /// Win+D), on a cell of its screen's <see cref="WidgetGrid"/>. Drag it to move it, its bottom-right corner
    /// to make it bigger or smaller (2×2 cells at the least); it snaps to the grid and never covers another
    /// widget. Right-click for its menu. Each kind of widget lays itself out for its size (<see cref="Build"/>).
    /// </summary>
    internal abstract class WidgetWindow : Window
    {
        public WidgetData Data { get; }
        protected WidgetGrid Cells { get; private set; }
        protected IntPtr Hwnd { get; private set; }

        private readonly Grid _root = new();
        private readonly ContentControl _body = new();
        private readonly Border _frame;
        private bool _editing;   // typing in it (it may take the keyboard)

        /// <summary>A card with a background (most widgets), or nothing but the content (the text widget).</summary>
        protected virtual bool Framed => true;

        /// <summary>The widgets' color, the same as the floating island's (chosen on the page; it changes them all at once).</summary>
        protected static Brush CardBackground => WidgetTheme.Background;
        protected static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        protected static readonly Brush TextMain = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)));
        protected static readonly Brush TextSoft = Freeze(new SolidColorBrush(Color.FromArgb(0xA6, 0xEB, 0xEB, 0xF5)));
        protected static Brush Accent => AccentColor.Brush;        // the app's color (white unless another is picked)
        protected static Brush AccentSoft => AccentColor.Soft;     // a soft highlight of it (white writing over it)
        protected static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        protected WidgetWindow(WidgetData data, WidgetGrid grid)
        {
            Data = data;
            Cells = grid;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Title = "Wibn widget";
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FlowDirection = FlowDirection.LeftToRight;   // the window itself
            // The content's layout is the same in both languages (as in Arabic: the picture, the days of the
            // month… don't swap sides when the language changes); only the writing reads in its language's direction.
            _body.FlowDirection = FlowDirection.RightToLeft;
            var writing = new Style(typeof(TextBlock));
            writing.Setters.Add(new Setter(FlowDirectionProperty, TrExtension.Flow));
            _body.Resources.Add(typeof(TextBlock), writing);
            // Start on its own screen, so WPF picks that screen's scale before anything is laid out.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = grid.Area.Left / grid.Scale; Top = grid.Area.Top / grid.Scale;
            Width = 10; Height = 10;

            _frame = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = Framed ? WidgetTheme.Fill : Brushes.Transparent,
                BorderBrush = Framed ? Glass.Line(CardBorder) : Brushes.Transparent,
                BorderThickness = new Thickness(Framed ? 1 : 0),
                Child = Framed ? Glass.Under(_body, 15) : _body,
                ClipToBounds = false,
            };
            _root.Children.Add(_frame);
            if (Framed) Backdrop.For(this, () => new[] { Backdrop.Box(_frame, 16) });   // Windows' blur behind the frame (if it's on)
            if (Framed) EdgeLight.Attach(_frame, 16);   // its edge lights up around the mouse

            Content = _root;

            MouseEnter += (_, _) => { if (!Framed) _frame.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)); };
            MouseLeave += (_, _) => { if (!Framed && !_editing) _frame.Background = Brushes.Transparent; if (!IsDragging) { Cursor = null; ForceCursor = false; } };
            MouseMove += (_, e) =>
            {
                if (IsDragging || _editing) return;
                // On an edge: the resize arrow, over whatever the widget shows there.
                var cursor = CursorFor(EdgesAt(e.GetPosition(this)));
                Cursor = cursor;
                ForceCursor = cursor != null;
            };
            PreviewMouseLeftButtonDown += OnPress;
            PreviewMouseMove += OnDrag;
            PreviewMouseLeftButtonUp += OnDrop;
            MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(); };
            SourceInitialized += OnSourceInitialized;
            LostMouseCapture += (_, _) =>
            {
                if (_dropping || (!_moving && !_resizing)) return;
                // The mouse was taken away mid-drag: back into its cells.
                _moving = _resizing = _pressed = false;
                StopFrames();
                WidgetGridOverlay.Hide();
                PlaceOnGrid();
                Relayout(force: true);
            };
            // Moved to a screen with another scale, Windows resizes it by that scale: put it back in its cells.
            // (Only its own: an Image's bubbles up here too, see WibnAppBar.)
            // (Not while it's dragged over to another screen: it's put in its cells there when it's let go.)
            DpiChanged += (_, e) => { if (e.Source == this && !_moving) Dispatcher.BeginInvoke(new Action(() => { if (!_moving) PlaceOnGrid(); })); };
            Closed += (_, _) => OnClosedWidget();
        }

        // ---- On the desktop, under every window ------------------------------------------------------

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            Hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(Hwnd, GWL_EXSTYLE, new IntPtr(ExStyle(Hwnd) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            // Owned by the desktop: it stays on the desktop (with Win+D too) and under other windows.
            IntPtr desktop = FindWindow("Progman", null);
            if (desktop != IntPtr.Zero) SetWindowLongPtr(Hwnd, -8 /* GWLP_HWNDPARENT */, desktop);
            HwndSource.FromHwnd(Hwnd)?.AddHook(WndProc);
            PlaceOnGrid();
            SendToBottom();
            // And again once it's shown (showing a new window puts it over the others).
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SendToBottom));
        }

        /// <summary>
        /// Under every window. Our own move: the hook below keeps everyone else from changing its place in
        /// the order, and before, it kept this one too (it stayed over the windows from the moment it was made).
        /// </summary>
        private void SendToBottom()
        {
            if (Hwnd == IntPtr.Zero) return;
            _ownMove = true;
            SetWindowPos(Hwnd, (IntPtr)1 /* HWND_BOTTOM */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            _ownMove = false;
        }

        private bool _ownMove;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0046 /* WM_WINDOWPOSCHANGING */ && !_ownMove && !_editing)
            {
                // Never brought over other windows (a click on it would): it keeps its place in the order.
                var pos = System.Runtime.InteropServices.Marshal.PtrToStructure<WINDOWPOS>(lParam);
                pos.flags |= SWP_NOZORDER;
                System.Runtime.InteropServices.Marshal.StructureToPtr(pos, lParam, false);
            }
            else if (msg == 0x0021 /* WM_MOUSEACTIVATE */ && !_editing)
            {
                handled = true;
                return (IntPtr)3;   // MA_NOACTIVATE: clicks work, it doesn't come forward
            }
            return IntPtr.Zero;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr FindWindow(string cls, string? name);

        // ---- Its place --------------------------------------------------------------------------------

        public void SetGrid(WidgetGrid grid)
        {
            Cells = grid;
            PlaceOnGrid();
        }

        /// <summary>Moves it to its cells (clamped inside the grid) and lays it out for its size.</summary>
        public void PlaceOnGrid()
        {
            Data.W = Math.Clamp(Data.W, 2, Math.Max(2, Cells.Columns));
            Data.H = Math.Clamp(Data.H, 2, Math.Max(2, Cells.Rows));
            Data.Col = Math.Clamp(Data.Col, 0, Math.Max(0, Cells.Columns - Data.W));
            Data.Row = Math.Clamp(Data.Row, 0, Math.Max(0, Cells.Rows - Data.H));
            MoveTo(Cells.RectOf(Data.Col, Data.Row, Data.W, Data.H));
            Relayout();
        }

        private void MoveTo(RECT r)
        {
            if (Hwnd == IntPtr.Zero) return;
            _ownMove = true;
            SetWindowPos(Hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
            _ownMove = false;
        }

        private int _builtW, _builtH;

        /// <summary>The content made again for its size (only when the number of cells changed).</summary>
        protected void Relayout(bool force = false) => RelayoutFor(Data.W, Data.H, force);

        private void RelayoutFor(int w, int h, bool force = false)
        {
            if (!force && _builtW == w && _builtH == h && _body.Content != null) return;
            _builtW = w; _builtH = h;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try { _body.Content = Build(w, h); Glass.Refresh(_frame.Child); }   // its lit edge takes the new content's colors
            catch (Exception ex) { CrashLog.Write("widget " + Data.Kind, ex); _body.Content = null; }
            // Slow ones are written down (the resizing stutter: which part takes the time).
            if (watch.ElapsedMilliseconds >= 15) TaskbarDiag.Log($"widget {Data.Kind} built {w}x{h} in {watch.ElapsedMilliseconds} ms{(_resizing ? " (resizing)" : "")}");
        }

        /// <summary>The content for a size in cells (2×2 at the least). Smaller: fewer things, bigger text for them.</summary>
        protected abstract FrameworkElement Build(int w, int h);

        /// <summary>A font size that reads well at this widget's size (scaled from the smaller side).</summary>
        protected double FontFor(int w, int h, double atTwo) => atTwo * Math.Min(1.8, 1 + (Math.Min(w, h) - 2) * 0.22);

        // ---- Moving: drag it anywhere, it snaps to the grid ---------------------------------------------------

        private Point _pressAt;          // screen pixels
        private RECT _startRect;
        private bool _pressed, _moving, _resizing;

        protected bool IsDragging => _moving || _resizing;

        /// <summary>A control that takes the mouse itself (a slider): pressing on it doesn't move the widget.</summary>
        public static readonly DependencyProperty NoDragProperty =
            DependencyProperty.RegisterAttached("NoDrag", typeof(bool), typeof(WidgetWindow), new PropertyMetadata(false));

        protected static T NoDrag<T>(T element) where T : UIElement { element.SetValue(NoDragProperty, true); return element; }

        private static bool InNoDrag(object? source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d.GetValue(NoDragProperty) is true) return true;
            return false;
        }

        /// <summary>The size of a widget of w×h cells, in DIP.</summary>
        protected Size Dip(int w, int h) =>
            new((w * Cells.CellW + (w - 1) * Cells.Gap) / Cells.Scale, (h * Cells.CellH + (h - 1) * Cells.Gap) / Cells.Scale);

        private void OnPress(object sender, MouseButtonEventArgs e)
        {
            _swallowUp = false;
            if (_editing || _resizing) return;
            if (EdgesAt(e.GetPosition(this)) == 0 && InNoDrag(e.OriginalSource)) return;
            _pressed = true;
            _pressAt = PointToScreen(e.GetPosition(this));
            _startRect = Cells.RectOf(Data.Col, Data.Row, Data.W, Data.H);
            // On one of its edges or corners: that side follows the mouse (bigger or smaller), the other stays.
            _edges = EdgesAt(e.GetPosition(this));
            if (_edges != 0)
            {
                e.Handled = true;
                _resizing = true;
                _lastFrame = default;
                _preview = (Data.Col, Data.Row, Data.W, Data.H);
                CaptureMouse();
                WidgetGridOverlay.Show(Cells, Hwnd);
            }
        }

        // ---- Its edges ------------------------------------------------------------------------------------

        private const int EdgeL = 1, EdgeR = 2, EdgeT = 4, EdgeB = 8;
        private int _edges;
        private (int col, int row, int w, int h) _preview;

        /// <summary>Which edges a point in it (DIP) is on: a band of 8 at the sides, 14 at the corners.</summary>
        private int EdgesAt(Point p)
        {
            double w = ActualWidth, h = ActualHeight, band = 8, corner = 14;
            int edges = 0;
            bool nearX = p.X < corner || p.X > w - corner, nearY = p.Y < corner || p.Y > h - corner;
            if (p.X < band || (nearY && p.X < corner)) edges |= EdgeL;
            if (p.X > w - band || (nearY && p.X > w - corner)) edges |= EdgeR;
            if (p.Y < band || (nearX && p.Y < corner)) edges |= EdgeT;
            if (p.Y > h - band || (nearX && p.Y > h - corner)) edges |= EdgeB;
            return edges;
        }

        private static Cursor? CursorFor(int edges)
        {
            if (edges == (EdgeL | EdgeT) || edges == (EdgeR | EdgeB)) return Cursors.SizeNWSE;
            if (edges == (EdgeR | EdgeT) || edges == (EdgeL | EdgeB)) return Cursors.SizeNESW;
            if (edges == EdgeL || edges == EdgeR) return Cursors.SizeWE;
            if (edges == EdgeT || edges == EdgeB) return Cursors.SizeNS;
            return null;
        }

        private void OnDrag(object sender, MouseEventArgs e)
        {
            if (!_pressed && !_moving && !_resizing) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                // Let go so fast that a move came in already without the button, before the "let go" itself:
                // it's the drop. (Before, this only forgot the drag, the "let go" that followed was ignored,
                // and the widget stayed where the mouse left it, off the grid.)
                if (_moving || _resizing) { FinishDrag(PointToScreen(e.GetPosition(this))); _swallowUp = true; }
                _pressed = false;
                return;
            }
            var now = PointToScreen(e.GetPosition(this));
            double dx = now.X - _pressAt.X, dy = now.Y - _pressAt.Y;
            if (!_resizing && !_moving)
            {
                if (Math.Abs(dx) < 6 && Math.Abs(dy) < 6) return;   // a click, not a drag
                _moving = true;
                _dropGrid = Cells;
                CaptureMouse();
                WidgetGridOverlay.Show(Cells, Hwnd);
            }
            // A mouse sends hundreds of moves a second; the widget follows once per screen frame (the
            // latest place), not once per move: moving and redrawing it hundreds of times a second was the lag.
            _pendingX = dx; _pendingY = dy;
            if (!_frameQueued)
            {
                _frameQueued = true;
                CompositionTarget.Rendering += ApplyDrag;
            }
            e.Handled = true;
        }

        private double _pendingX, _pendingY;
        private bool _frameQueued;

        private void StopFrames()
        {
            if (!_frameQueued) return;
            _frameQueued = false;
            CompositionTarget.Rendering -= ApplyDrag;
        }

        private void ApplyDrag(object? sender, EventArgs e)
        {
            StopFrames();
            if (!_moving && !_resizing) return;
            double dx = _pendingX, dy = _pendingY;
            if (_resizing)
            {
                var frame = System.Diagnostics.Stopwatch.StartNew();
                long tMove = 0, tLayout = 0;
                // The edges held follow the mouse; never smaller than 2×2 cells.
                var r = _startRect;
                int minW = (int)(Cells.CellW * 2 + Cells.Gap), minH = (int)(Cells.CellH * 2 + Cells.Gap);
                if ((_edges & EdgeL) != 0) r.Left = Math.Min(_startRect.Left + (int)dx, _startRect.Right - minW);
                if ((_edges & EdgeR) != 0) r.Right = Math.Max(_startRect.Right + (int)dx, _startRect.Left + minW);
                if ((_edges & EdgeT) != 0) r.Top = Math.Min(_startRect.Top + (int)dy, _startRect.Bottom - minH);
                if ((_edges & EdgeB) != 0) r.Bottom = Math.Max(_startRect.Bottom + (int)dy, _startRect.Top + minH);
                MoveTo(r);
                tMove = frame.ElapsedMilliseconds;
                WidgetGridOverlay.Follow(r);
                _preview = CellsOf(r);
                // The content follows as soon as the size comes to another number of cells.
                long before = frame.ElapsedMilliseconds;
                RelayoutFor(_preview.w, _preview.h);
                tLayout = frame.ElapsedMilliseconds - before;
                WidgetGridOverlay.Mark(Cells.RectOf(_preview.col, _preview.row, _preview.w, _preview.h),
                    DeskWidgets.CanPlace(this, _preview.col, _preview.row, _preview.w, _preview.h));
                if (frame.ElapsedMilliseconds >= 25)
                    TaskbarDiag.Log($"widget {Data.Kind} resize frame {frame.ElapsedMilliseconds} ms: move {tMove}, content {tLayout}, rest {frame.ElapsedMilliseconds - tMove - tLayout}; size {r.Width}x{r.Height} px");
                // The time from one frame to the next, laying out and drawing included (without forcing a layout
                // here): a long gap is the stutter you see.
                var at = DateTime.UtcNow;
                if (_lastFrame != default && (at - _lastFrame).TotalMilliseconds >= 60)
                    TaskbarDiag.Log($"widget {Data.Kind} resize: {(at - _lastFrame).TotalMilliseconds:0} ms since the last frame ({_preview.w}x{_preview.h} cells)");
                _lastFrame = at;
                return;
            }
            var moved = new RECT { Left = _startRect.Left + (int)dx, Top = _startRect.Top + (int)dy, Right = _startRect.Right + (int)dx, Bottom = _startRect.Bottom + (int)dy };
            MoveTo(moved);
            // Over another screen (the mouse is there): that screen's grid shows, and it goes on it when let go.
            GetCursorPos(out POINT mouse);
            var under = DeskWidgets.GridAt(mouse.X, mouse.Y) ?? Cells;
            if (!ReferenceEquals(under, _dropGrid))
            {
                _dropGrid = under;
                WidgetGridOverlay.Show(under, Hwnd);
            }
            WidgetGridOverlay.Follow(moved);
            // Where it will go when let go: shown on the grid (green: free, red: taken).
            var (tc, tr, tw, th) = Target(under, dx, dy);
            WidgetGridOverlay.Mark(under.RectOf(tc, tr, tw, th), DeskWidgets.CanPlace(this, tc, tr, tw, th, under));
        }

        private bool _dropping, _swallowUp;
        private DateTime _lastFrame;

        /// <summary>The cells nearest to a rectangle on the screen (pixels): its sides to the nearest cell lines, inside the grid, 2×2 at the least.</summary>
        private (int col, int row, int w, int h) CellsOf(RECT r)
        {
            double stepX = Cells.CellW + Cells.Gap, stepY = Cells.CellH + Cells.Gap;
            int col = (int)Math.Round((r.Left - Cells.Area.Left) / stepX);
            int row = (int)Math.Round((r.Top - Cells.Area.Top) / stepY);
            int colEnd = (int)Math.Round((r.Right - Cells.Area.Left + Cells.Gap) / stepX);
            int rowEnd = (int)Math.Round((r.Bottom - Cells.Area.Top + Cells.Gap) / stepY);
            col = Math.Clamp(col, 0, Cells.Columns - 2);
            row = Math.Clamp(row, 0, Cells.Rows - 2);
            colEnd = Math.Clamp(colEnd, col + 2, Cells.Columns);
            rowEnd = Math.Clamp(rowEnd, row + 2, Cells.Rows);
            return (col, row, colEnd - col, rowEnd - row);
        }

        private WidgetGrid? _dropGrid;   // the grid of the screen it's dragged over

        /// <summary>The cells on a grid its top-left corner is nearest to, moved this far (pixels): inside that grid,
        /// as many cells as it has (fewer only if that screen's grid is smaller).</summary>
        private (int col, int row, int w, int h) Target(WidgetGrid grid, double dx, double dy)
        {
            int w = Math.Min(Data.W, Math.Max(2, grid.Columns)), h = Math.Min(Data.H, Math.Max(2, grid.Rows));
            var (col, row) = grid.CellAt(_startRect.Left + dx, _startRect.Top + dy);
            return (Math.Clamp(col, 0, Math.Max(0, grid.Columns - w)), Math.Clamp(row, 0, Math.Max(0, grid.Rows - h)), w, h);
        }

        private void OnDrop(object sender, MouseButtonEventArgs e)
        {
            if (_swallowUp) { _swallowUp = false; e.Handled = true; return; }   // the end of a drag already dropped: not a click
            if (!_pressed && !_moving && !_resizing) return;
            _pressed = false;
            if (!_moving && !_resizing) return;   // a plain click: the widget's own
            e.Handled = true;
            FinishDrag(PointToScreen(e.GetPosition(this)));
        }

        /// <summary>Let go at this point on the screen (pixels): into its cells.</summary>
        private void FinishDrag(Point now)
        {
            _pressed = false;
            StopFrames();
            bool wasMoving = _moving, wasResizing = _resizing;
            _dropping = true;
            ReleaseMouseCapture();
            _dropping = false;
            _moving = wasMoving; _resizing = wasResizing;
            WidgetGridOverlay.Hide();
            if (_resizing)
            {
                _resizing = false;
                var (col, row, w, h) = _preview;
                if (DeskWidgets.CanPlace(this, col, row, w, h)) { Data.Col = col; Data.Row = row; Data.W = w; Data.H = h; }
            }
            else
            {
                _moving = false;
                var grid = _dropGrid ?? Cells;
                _dropGrid = null;
                var (col, row, w, h) = Target(grid, now.X - _pressAt.X, now.Y - _pressAt.Y);
                bool free = DeskWidgets.CanPlace(this, col, row, w, h, grid);
                if (free)
                {
                    // On another screen: it's that screen's widget now (its cells, its size in cells: the same
                    // number of cells, each as big as that screen's).
                    if (!ReferenceEquals(grid, Cells)) { Cells = grid; Data.Screen = grid.Device; }
                    Data.Col = col; Data.Row = row; Data.W = w; Data.H = h;
                }
            }
            PlaceOnGrid();   // in its cells: the new ones, or back where it was if they were taken
            Relayout(force: true);
            DeskWidgets.Save();
        }

        // ---- Typing in it (the text widget) ---------------------------------------------------------------

        /// <summary>While typing it can take the keyboard (and comes forward); after, it goes back down.</summary>
        protected void BeginEditing()
        {
            _editing = true;
            SetWindowLongPtr(Hwnd, GWL_EXSTYLE, new IntPtr(ExStyle(Hwnd) & ~WS_EX_NOACTIVATE));
            Activate();
        }

        protected void EndEditing()
        {
            _editing = false;
            SetWindowLongPtr(Hwnd, GWL_EXSTYLE, new IntPtr(ExStyle(Hwnd) | WS_EX_NOACTIVATE));
            if (!Framed) _frame.Background = Brushes.Transparent;
            SendToBottom();
            DeskWidgets.Save();
        }

        // ---- Its menu -----------------------------------------------------------------------------------

        /// <summary>The widget's own items (above the common ones: size and remove).</summary>
        protected virtual void AddMenuItems(ContextMenu menu) { }

        protected static MenuItem Item(string text, Action click, bool check = false)
        {
            var item = new MenuItem { Header = text, IsCheckable = check, IsChecked = check };
            item.Click += (_, _) => click();
            return item;
        }

        private void OpenMenu()
        {
            var menu = new ContextMenu { PlacementTarget = this };
            AddMenuItems(menu);
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var size = new MenuItem { Header = Lang.T("الحجم") };
            foreach (var (w, h) in new[] { (2, 2), (4, 2), (2, 4), (4, 4), (6, 4) })
            {
                int cw = w, ch = h;
                size.Items.Add(Item($"{w}×{h}", () => Resize(cw, ch), check: Data.W == w && Data.H == h));
            }
            menu.Items.Add(size);
            menu.Items.Add(Item(Lang.T("شيل الويدجت"), () => DeskWidgets.Remove(this)));
            GlassMenu.OpenMenu(menu);
        }

        private void Resize(int w, int h)
        {
            if (!DeskWidgets.CanPlace(this, Data.Col, Data.Row, w, h))
            {
                // Not there: the first free place for that size.
                var spot = DeskWidgets.FreeSpot(Cells, w, h, this);
                if (spot == null) return;
                (Data.Col, Data.Row) = spot.Value;
            }
            Data.W = w; Data.H = h;
            PlaceOnGrid();
            DeskWidgets.Save();
        }

        /// <summary>Something it shows changed (its settings): saved, and laid out again.</summary>
        protected void Changed()
        {
            Relayout(force: true);
            DeskWidgets.Save();
        }

        /// <summary>It's going away: stop what it runs.</summary>
        protected virtual void OnClosedWidget() { }
    }

    /// <summary>A widget as kept in the settings file.</summary>
    internal sealed class WidgetData
    {
        public string Kind { get; set; } = "";
        public string Screen { get; set; } = "";   // the screen's device name (\\.\DISPLAY1…)
        public int Col { get; set; }
        public int Row { get; set; }
        public int W { get; set; } = 2;
        public int H { get; set; } = 2;
        public Dictionary<string, string> Props { get; set; } = new();

        public string Get(string key, string fallback = "") => Props.TryGetValue(key, out var v) ? v : fallback;
        public void Set(string key, string value) => Props[key] = value;
    }
}
