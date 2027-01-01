using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// The grid the desktop widgets sit on, one per screen. It fills the screen's free area (above Wibn's
    /// taskbar too), with the same space at every side as Wibn's taskbar has from the screen's edges
    /// (<see cref="TaskbarLook.EdgeMargin"/>), and cells about the size of one desktop icon (a 2×2 widget is
    /// about two icons side by side, the smallest). The cells are stretched a little so the grid fits the
    /// area exactly: the space at the left and right (and top and bottom) is the same.
    /// </summary>
    internal sealed class WidgetGrid
    {
        public const double CellDip = 64, GapDip = 12;   // one cell and the space between two (DIP)

        public IntPtr Monitor { get; }
        public string Device { get; }
        public RECT Area { get; }              // pixels
        public int Columns { get; }
        public int Rows { get; }
        public double CellW { get; }           // pixels
        public double CellH { get; }
        public double Gap { get; }
        public double Scale { get; }           // pixels per DIP on this screen

        private WidgetGrid(IntPtr monitor)
        {
            Monitor = monitor;
            var info = MonitorInfo(monitor);
            Device = info.szDevice;
            Scale = ScaleOf(monitor);

            // The free area: Windows' work area, less Wibn's taskbars that don't keep their part of the screen.
            var work = info.rcWork;
            var screen = info.rcMonitor;
            var (barTop, barBottom) = TaskbarHost.UncountedEdges(System.Drawing.Rectangle.FromLTRB(screen.Left, screen.Top, screen.Right, screen.Bottom));
            int top = Math.Max(work.Top, screen.Top + barTop), bottom = Math.Min(work.Bottom, screen.Bottom - barBottom);
            int edge = (int)Math.Round(TaskbarLook.EdgeMargin * Scale);
            Area = new RECT { Left = work.Left + edge, Top = top + edge, Right = work.Right - edge, Bottom = bottom - edge };

            Gap = GapDip * Scale;
            double unit = (CellDip + GapDip) * Scale;
            Columns = Math.Max(2, (int)Math.Round((Area.Width + Gap) / unit));
            Rows = Math.Max(2, (int)Math.Round((Area.Height + Gap) / unit));
            CellW = (Area.Width - (Columns - 1) * Gap) / Columns;
            CellH = (Area.Height - (Rows - 1) * Gap) / Rows;
        }

        /// <summary>A widget's place on the screen (pixels) for its cells.</summary>
        public RECT RectOf(int col, int row, int w, int h)
        {
            double x = Area.Left + col * (CellW + Gap), y = Area.Top + row * (CellH + Gap);
            return new RECT
            {
                Left = (int)Math.Round(x), Top = (int)Math.Round(y),
                Right = (int)Math.Round(x + w * CellW + (w - 1) * Gap), Bottom = (int)Math.Round(y + h * CellH + (h - 1) * Gap),
            };
        }

        /// <summary>The cell nearest to a point on the screen (pixels), for a widget's top-left corner.</summary>
        public (int col, int row) CellAt(double x, double y)
        {
            int col = (int)Math.Round((x - Area.Left) / (CellW + Gap));
            int row = (int)Math.Round((y - Area.Top) / (CellH + Gap));
            return (col, row);
        }

        /// <summary>How many cells a size in pixels comes to (at least 2).</summary>
        public (int w, int h) SpanOf(double width, double height) =>
            (Math.Max(2, (int)Math.Round((width + Gap) / (CellW + Gap))), Math.Max(2, (int)Math.Round((height + Gap) / (CellH + Gap))));

        // ---- Screens ----------------------------------------------------------------------------------

        public static List<WidgetGrid> All()
        {
            var list = new List<WidgetGrid>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) => { list.Add(new WidgetGrid(m)); return true; }, IntPtr.Zero);
            return list;
        }

        private static double ScaleOf(IntPtr monitor)
        {
            try { if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint x, out _) == 0 && x > 0) return x / 96.0; }
            catch { }
            return 1;
        }

        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    }
}
