using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>An extra taskbar along the top or bottom of a screen. Empty for now; it keeps its part of the screen.</summary>
    internal sealed class ExtraBar : WibnAppBar
    {
        public ExtraBar(IntPtr monitor, bool top)
            : this(monitor, top, TaskbarLook.Current()) { }

        private ExtraBar(IntPtr monitor, bool top, TaskbarLook look)
            : base(monitor, top ? ABE_TOP : ABE_BOTTOM, look.ExtraThickness, 0)
        {
            FlowDirection = FlowDirection.LeftToRight;
            double inset = look.Mac ? look.Gap : 0;
            Content = new Border
            {
                Background = look.Background,
                BorderBrush = look.Border,
                BorderThickness = look.Mac ? new Thickness(1) : top ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(look.Mac ? look.Corner * 0.8 : 0),
                // Mac style: a floating bar, a little in from the screen's edges.
                Margin = look.Mac ? new Thickness(8, inset, 8, inset) : new Thickness(0),
            };
        }
    }

    /// <summary>
    /// A line one pixel thick along a screen's edge, there only while that screen's taskbars are
    /// hidden for a maximized window: the mouse touching it shows them.
    /// </summary>
    internal sealed class EdgeTrigger : Window
    {
        public IntPtr Monitor { get; }
        public bool AtTop { get; }
        public event Action<EdgeTrigger>? Touched, Gone;

        public EdgeTrigger(IntPtr monitor, bool top)
        {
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
                SetWindowPos(h, HWND_TOPMOST, r.Left, AtTop ? r.Top : r.Bottom - 2, r.Width, 2, SWP_NOACTIVATE);
            };
            MouseEnter += (_, _) => Touched?.Invoke(this);
            MouseLeave += (_, _) => Gone?.Invoke(this);
        }
    }
}
