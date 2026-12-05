using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// The Start menu's power button, opened: a small glass column over it with sleep, restart and shut down,
    /// and at the bottom (right where the power button is) an arrow that puts it away. A window of its own
    /// (that never takes the keyboard from the Start menu), so it gets real glass like the glass menus.
    /// Closes with the arrow, Esc, a click anywhere else, or the Start menu closing.
    /// </summary>
    internal sealed class PowerTray : Window
    {
        private const double Gap = 2;   // between the buttons, and above the first
        private const double OpenMs = 170, CloseMs = 130;
        private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        private readonly IntPtr _hwnd;
        // Windows may make the window itself wider than asked (a smallest width): the glass keeps its own size,
        // in the window's bottom-left corner, and that corner goes on the power button.
        private readonly Grid _host = new() { FlowDirection = FlowDirection.LeftToRight };
        private readonly Border _card = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(0, Gap, 0, 0), BorderThickness = new Thickness(1) };
        // Grows up out of the button and shrinks back into it.
        private readonly ScaleTransform _grow = new(1, 0.4);
        private readonly SolidColorBrush _ink = new(Colors.White);
        private readonly SolidColorBrush _hover = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _pressed = new(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(60) };
        private readonly double _scale;
        private LiquidGlass? _glass;
        private Vector _glassAt;
        private bool _closed;

        /// <summary>Put away by itself (the arrow, a click elsewhere).</summary>
        public event Action? ClosedByUser;

        /// <param name="items">Top to bottom: icon, name, what it does.</param>
        public PowerTray(Window owner, double buttonWidth, double buttonHeight, IEnumerable<(string Glyph, string Tip, Action Run)> items)
        {
            Owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FlowDirection = Lang.Flow;
            _host.Children.Add(_card);
            Content = _host;

            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
            SetWindowLongPtr(_hwnd, -20, (IntPtr)(ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */));
            var src = HwndSource.FromHwnd(_hwnd);
            src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x21 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; }
                return IntPtr.Zero;
            });
            _scale = src.CompositionTarget.TransformToDevice.M11;

            var back = Widgets.BackColor();
            _card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            _card.Background = back is { } b
                ? new SolidColorBrush(Color.FromArgb(0xF0, b.Color.R, b.Color.G, b.Color.B))
                : new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x1F, 0x22));
            SetInk(back is { } l && Widgets.Lightness(l.Color) > 0.6);

            // Exactly as wide as the power button (its edge included), the arrow exactly where the button is.
            double w = Math.Max(10, buttonWidth - 2);
            var stack = new StackPanel();
            foreach (var (glyph, tip, run) in items)
            {
                var item = Button(glyph, tip, w, buttonHeight - 2, () => run());
                item.Margin = new Thickness(0, 0, 0, Gap);
                stack.Children.Add(item);
            }
            stack.Children.Add(Button("", Lang.T("إخفاء"), w, buttonHeight - 1, () => { CloseIt(); ClosedByUser?.Invoke(); }));
            _card.Child = stack;
            _card.Width = buttonWidth;
            _card.HorizontalAlignment = HorizontalAlignment.Left;
            _card.VerticalAlignment = VerticalAlignment.Bottom;
            _card.FlowDirection = Lang.Flow;
            _card.RenderTransformOrigin = new Point(0.5, 1);
            _card.RenderTransform = _grow;
            _card.Opacity = 0;

            _watch.Tick += (_, _) => Watch();
        }

        /// <summary>Its arrow right over the power button (the button's edges in real pixels).</summary>
        public void ShowOver(double left, double top, double right, double bottom)
        {
            Show();
            UpdateLayout();
            var at = VisualTreeHelper.GetOffset(_card);   // where the glass is in the window (not its animation)
            Left = left / _scale - at.X;
            Top = bottom / _scale - (at.Y + _card.ActualHeight);
            UpdateLayout();
            _glassAt = VisualTreeHelper.GetOffset(_card);
            StartGlass();
            _watch.Start();
            var d = TimeSpan.FromMilliseconds(OpenMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
            _grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
        }

        private Border Button(string glyph, string tip, double width, double height, Action click)
        {
            var b = new Border
            {
                Width = width, Height = height, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip,
                Child = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Foreground = _ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            b.MouseEnter += (_, _) => b.Background = _hover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (_, e) => { b.Background = _pressed; e.Handled = true; };
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!b.IsMouseOver) return;
                b.Background = _hover;
                click();
            };
            return b;
        }

        private void SetInk(bool lightBehind)
        {
            _ink.Color = lightBehind ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);
            _hover.Color = lightBehind ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
            _pressed.Color = lightBehind ? Color.FromArgb(0x2E, 0, 0, 0) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
        }

        private void StartGlass()
        {
            if (_closed || !GlassSettings.Widgets.On) return;
            try
            {
                var glass = new LiquidGlass(this, _host, _card, new Thickness(_glassAt.X, _glassAt.Y, 0, 0), 10, GlassSettings.Widgets, tint: Widgets.BackColor());
                if (!glass.Available) return;
                _glass = glass;
                glass.LightBehindChanged += light => SetInk(light);
                glass.Start();
            }
            catch (Exception ex) { CrashLog.Write("power tray glass", ex); }
        }

        /// <summary>A click anywhere but on it: it goes (the Start menu stays). Esc is the Start menu's (it has the keyboard).</summary>
        private void Watch()
        {
            if (_closed) return;
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
            if (down && !IsMouseOver) { CloseIt(); ClosedByUser?.Invoke(); }
        }

        public void CloseIt()
        {
            if (_closed) return;
            _closed = true;
            _watch.Stop();
            IsHitTestVisible = false;
            void Gone()
            {
                _glass?.Dispose();
                _glass = null;
                try { Close(); } catch { }
            }
            if (!IsVisible) { Gone(); return; }   // the Start menu went: nothing to see
            var d = TimeSpan.FromMilliseconds(CloseMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) => Gone();
            _card.BeginAnimation(OpacityProperty, fade);
            _grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.4, d) { EasingFunction = ease });
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    }
}
