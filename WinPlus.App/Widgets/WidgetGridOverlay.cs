using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// While a widget is dragged or resized: the screen's grid drawn faintly under it, and the cells it will
    /// take when let go (green when free, red when another widget is there). Only while dragging.
    /// </summary>
    internal static class WidgetGridOverlay
    {
        private static Window? _window;
        private static Canvas? _canvas;
        private static WidgetGrid? _grid;

        private static readonly Brush CellFill = Frozen(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush CellLine = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush FreeFill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0x30, 0xD1, 0x58)));
        private static readonly Brush FreeLine = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x30, 0xD1, 0x58)));
        private static readonly Brush TakenFill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0x45, 0x3A)));
        private static readonly Brush TakenLine = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0x45, 0x3A)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        // The grid shows only in a circle around the widget being dragged, fading out at its edge. The grid
        // is drawn once, on a window over the whole grid that doesn't move (a window that moved with the widget
        // and its drawing moved back were never shown at the same moment: the shaking); only the circle moves.
        // That window is drawn by the graphics card (not a "layered" window, whose every change is redrawn by
        // the processor), so moving the circle costs next to nothing.
        private static RadialGradientBrush? _fade;
        private static IntPtr _gridHwnd;

        /// <summary>Shows the grid around the widget being dragged (just under it).</summary>
        public static void Show(WidgetGrid grid, IntPtr widget)
        {
            Hide();
            _grid = grid;
            _widget = widget;
            _canvas = new Canvas();
            double s = grid.Scale;
            // Drawn as blocks of 2×2 cells (the smallest widget), so it reads easily; the cells themselves
            // (where a widget can go) stay the same.
            for (int c = 0; c < grid.Columns; c += 2)
                for (int r = 0; r < grid.Rows; r += 2)
                {
                    var rect = grid.RectOf(c, r, Math.Min(2, grid.Columns - c), Math.Min(2, grid.Rows - r));
                    var cell = new Rectangle
                    {
                        Width = rect.Width / s, Height = rect.Height / s, RadiusX = 14, RadiusY = 14,
                        Fill = CellFill, Stroke = CellLine, StrokeThickness = 1,
                    };
                    Canvas.SetLeft(cell, (rect.Left - grid.Area.Left) / s);
                    Canvas.SetTop(cell, (rect.Top - grid.Area.Top) / s);
                    _canvas.Children.Add(cell);
                }
            var holder = new Grid { Opacity = 0, Background = Brushes.Transparent };
            holder.Children.Add(_canvas);
            // A circle: full in the middle, gone at its soft edge.
            _fade = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute };
            _fade.GradientStops.Add(new GradientStop(Colors.Black, 0.5));
            _fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            holder.OpacityMask = _fade;

            var area = grid.Area;
            _window = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = false, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Content = holder,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = area.Left / s, Top = area.Top / s, Width = 10, Height = 10,
                IsHitTestVisible = false,
            };
            var window = _window;
            window.SourceInitialized += (_, _) =>
            {
                IntPtr h = new WindowInteropHelper(window).Handle;
                // See-through where nothing is drawn: drawn into the desktop's composition with its own transparency.
                if (HwndSource.FromHwnd(h)?.CompositionTarget is HwndTarget target) target.BackgroundColor = Colors.Transparent;
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(h, ref margins);
                int square = 1;   // DWMWCP_DONOTROUND: no rounded corners from Windows 11
                DwmSetWindowAttribute(h, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref square, sizeof(int));
                SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ExStyle(h) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
                IntPtr desktop = FindWindow("Progman", null);
                if (desktop != IntPtr.Zero) SetWindowLongPtr(h, -8 /* GWLP_HWNDPARENT */, desktop);
                SetWindowPos(h, widget, area.Left, area.Top, area.Width, area.Height, SWP_NOACTIVATE);
                if (ReferenceEquals(window, _window)) _gridHwnd = h;
            };
            window.DpiChanged += (_, _) =>
            {
                IntPtr h = new WindowInteropHelper(window).Handle;
                SetWindowPos(h, widget, area.Left, area.Top, area.Width, area.Height, SWP_NOACTIVATE);
            };
            window.Show();
            if (GetWindowRect(widget, out var w)) Follow(w);
            holder.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        /// <summary>The widget moved or changed size (screen pixels): the circle of grid goes with it.</summary>
        public static void Follow(RECT widget)
        {
            if (_grid == null || _fade == null) return;
            double s = _grid.Scale;
            var center = new Point(((widget.Left + widget.Right) / 2.0 - _grid.Area.Left) / s, ((widget.Top + widget.Bottom) / 2.0 - _grid.Area.Top) / s);
            // Reaching about two blocks past the widget's sides.
            double radius = (Math.Max(widget.Width, widget.Height) / 2.0 + 2 * 2 * (_grid.CellW + _grid.Gap)) / s;
            _fade.Center = center;
            _fade.GradientOrigin = center;
            _fade.RadiusX = radius;
            _fade.RadiusY = radius;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // The cells the widget will take: a small window of its own that only moves. (Drawn on the grid's
        // window, the whole screen-sized window was drawn again for every move of the mouse: the lag.)
        private static Window? _marker;
        private static Border? _markerBox;
        private static IntPtr _markerHwnd, _widget;
        private static RECT _markedAt;
        private static bool? _markedFree;

        /// <summary>The cells the widget will take (pixels on the screen), and whether they're free.</summary>
        public static void Mark(RECT target, bool free)
        {
            if (_grid == null) return;
            if (_marker == null)
            {
                _markerBox = new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(2) };
                _marker = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Content = _markerBox,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = target.Left / _grid.Scale, Top = target.Top / _grid.Scale,
                    Width = 10, Height = 10, IsHitTestVisible = false,
                };
                _marker.SourceInitialized += (_, _) =>
                {
                    _markerHwnd = new WindowInteropHelper(_marker).Handle;
                    SetWindowLongPtr(_markerHwnd, GWL_EXSTYLE, new IntPtr(ExStyle(_markerHwnd) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | 0x20 /* WS_EX_TRANSPARENT */));
                    IntPtr desktop = FindWindow("Progman", null);
                    if (desktop != IntPtr.Zero) SetWindowLongPtr(_markerHwnd, -8 /* GWLP_HWNDPARENT */, desktop);
                };
                _markedAt = default;
                _markedFree = null;
                _marker.Show();
            }
            if (_markedFree != free)
            {
                _markedFree = free;
                _markerBox!.Background = free ? FreeFill : TakenFill;
                _markerBox.BorderBrush = free ? FreeLine : TakenLine;
            }
            if (_markerHwnd != IntPtr.Zero && !Same(target, _markedAt))
            {
                _markedAt = target;
                // Just under the widget being dragged, over the grid.
                SetWindowPos(_markerHwnd, _widget, target.Left, target.Top, target.Width, target.Height, SWP_NOACTIVATE);
            }
        }

        private static bool Same(RECT a, RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        public static void Hide()
        {
            _marker?.Close();
            _marker = null;
            _markerBox = null;
            _markerHwnd = IntPtr.Zero;
            // The grid fades out, then goes.
            var window = _window;
            if (window?.Content is UIElement holder && SystemParameters.ClientAreaAnimation)
            {
                var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
                fadeOut.Completed += (_, _) => window.Close();
                holder.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            }
            else window?.Close();
            _window = null;
            _canvas = null;
            _fade = null;
            _gridHwnd = IntPtr.Zero;
            _grid = null;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr FindWindow(string cls, string? name);
    }
}
