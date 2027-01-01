using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// A line one pixel thick along a screen's edge, there only while that screen's taskbars are
    /// hidden for a maximized window: the mouse touching it shows them.
    /// </summary>
    internal sealed class EdgeTrigger : Window
    {
        public IntPtr Monitor { get; }
        public bool AtTop { get; }
        public event Action<EdgeTrigger>? Touched, Gone;

        private readonly int _from, _to;   // screen pixels along the edge (0, 0: the whole edge)

        public EdgeTrigger(IntPtr monitor, bool top, int fromX = 0, int toX = 0)
        {
            _from = fromX; _to = toX;
            Monitor = monitor;
            AtTop = top;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            // Almost see-through: fully clear pixels would let the mouse through, and it must land here.
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = 10; Height = 1;
            var screen = MonitorInfo(monitor).rcMonitor;
            Left = screen.Left; Top = screen.Top;
            SourceInitialized += (_, _) =>
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ExStyle(h) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
                var r = MonitorInfo(Monitor).rcMonitor;
                int left = r.Left, right = r.Right;
                if (_to > _from) { left = Math.Max(left, _from); right = Math.Min(right, _to); }
                SetWindowPos(h, HWND_TOPMOST, left, AtTop ? r.Top : r.Bottom - 2, Math.Max(1, right - left), 2, SWP_NOACTIVATE);
            };
            MouseEnter += (_, _) => Touched?.Invoke(this);
            MouseLeave += (_, _) => Gone?.Invoke(this);
        }
    }
}
