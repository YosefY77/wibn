using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// The windows of an app, small and live, above its taskbar icon: it opens when the mouse has stayed on the icon
    /// for a second (<see cref="AppButton"/>). One preview per window, each with its title and an X (top right) to
    /// close it; a click on one brings that window to the front. The mouse staying on a preview for a second shows
    /// that window as a ghost where it is on the screen (to see which one it is). It goes once the mouse has left the
    /// icon and the previews for a moment. It has the look of the taskbar and the widgets (their color, see-through
    /// black and blur).
    ///
    /// The previews are Windows' own live thumbnails (DWM), drawn by Windows into this window. Windows doesn't draw
    /// them into "layered" windows (WPF's see-through ones), so this window isn't one: it's see-through the way the
    /// widgets' grid is, through Windows' composition (its frame over the whole window, a clear background).
    /// </summary>
    internal static class TaskPreview
    {
        private static PreviewWindow? _window;
        private static AppButton? _for;
        // After the mouse left the icon and the previews: gone a moment later (once, not a repeating check).
        private static readonly DispatcherTimer Away = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private static bool _hooked;

        /// <summary>The previews of this icon's app's windows, above it.</summary>
        public static void Open(AppButton button)
        {
            Hook();
            Away.Stop();
            var handles = button.App.Windows.Select(TaskbarApps.HandleOf).Where(h => h != IntPtr.Zero).ToList();
            if (handles.Count == 0) { Close(); return; }
            _for = button;
            _window ??= new PreviewWindow();
            _window.ShowFor(button, handles, button.App.Windows.Select(w => TaskbarApps.Prop(w, "Title") as string ?? "").ToList());
        }

        /// <summary>The mouse came onto an icon: if the previews are open for another one, they move to this one at once.</summary>
        public static void Entered(AppButton button)
        {
            Away.Stop();
            if (_window?.IsVisible == true && _for != button && button.App.Running) Open(button);
        }

        public static void Left() => Away.Start();

        public static bool IsOpenFor(AppButton button) => _window?.IsVisible == true && _for == button;

        public static void Close()
        {
            Away.Stop();
            _window?.HideAll();
            _for = null;
        }

        private static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            Away.Tick += (_, _) =>
            {
                Away.Stop();
                if (_window?.IsMouseOver == true || _for?.IsMouseOver == true) return;   // back on them meanwhile
                Close();
            };
        }

        internal static void StayWhileOver() => Away.Stop();
        internal static void LeftPreviews() => Away.Start();
    }

    /// <summary>The previews' window (see <see cref="TaskPreview"/>).</summary>
    internal sealed class PreviewWindow : Window
    {
        private const double ThumbW = 220, ThumbH = 132, TitleH = 30, Pad = 8;

        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(Pad) };
        private readonly Border _card;
        private readonly List<(IntPtr Window, IntPtr Thumb, Border Box)> _items = new();
        private readonly DispatcherTimer _ghostSoon = new() { Interval = TimeSpan.FromSeconds(1) };
        private GhostWindow? _ghost;
        private IntPtr _ghostFor, _hwnd;

        public PreviewWindow()
        {
            Title = "Wibn previews";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;   // see above: Windows draws its thumbnails only into windows that aren't layered
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            _card = new Border
            {
                Child = _row, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), Background = WidgetTheme.Fill,
            };
            Content = _card;
            Backdrop.For(this, () => new[] { Backdrop.Box(_card, 12) });   // Windows' blur behind (if on)
            EdgeLight.Attach(_card, 12);   // its edge lights up around the mouse

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is HwndTarget target) target.BackgroundColor = Colors.Transparent;
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                int square = 1;   // its card draws its own rounded corners
                DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref square, sizeof(int));
                int none = unchecked((int)0xFFFFFFFE);   // DWMWA_COLOR_NONE: no border line from Windows
                DwmSetWindowAttribute(_hwnd, 34 /* DWMWA_BORDER_COLOR */, ref none, sizeof(int));
                long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
                SetWindowLongPtr(_hwnd, -20, new IntPtr(ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */));
            };
            HwndSourceHook();
            MouseEnter += (_, _) => TaskPreview.StayWhileOver();
            MouseLeave += (_, _) => { StopGhost(); TaskPreview.LeftPreviews(); };
            LayoutUpdated += (_, _) => PlaceThumbs();
            _ghostSoon.Tick += (_, _) => { _ghostSoon.Stop(); ShowGhost(); };
        }

        private void HwndSourceHook()
        {
            SourceInitialized += (_, _) => HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0021 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; }   // MA_NOACTIVATE: clicks work, no focus taken
                return IntPtr.Zero;
            });
        }

        /// <summary>A preview for each of these windows, above that icon.</summary>
        public void ShowFor(AppButton button, List<IntPtr> windows, List<string> titles)
        {
            Clear();
            for (int i = 0; i < windows.Count; i++) _row.Children.Add(Item(windows[i], i < titles.Count ? titles[i] : ""));
            if (!IsVisible) Show();
            UpdateLayout();
            foreach (var item in _items.ToList()) Register(item.Window);
            Place(button);
            PlaceThumbs();
        }

        private FrameworkElement Item(IntPtr window, string title)
        {
            var fg = new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5));
            var close = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
                ToolTip = Lang.T("سكّر"),
            };
            close.MouseEnter += (_, _) => close.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
            close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
            close.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                PostMessage(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                Remove(window);
            };
            var head = new DockPanel { Height = TitleH, LastChildFill = true, FlowDirection = FlowDirection.LeftToRight };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(new TextBlock
            {
                Text = title, Foreground = fg, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0), FlowDirection = Lang.Flow,
            });
            var box = new Border { Width = ThumbW, Height = ThumbH, Background = Brushes.Transparent };   // Windows draws the window here
            var body = new StackPanel();
            body.Children.Add(head);
            body.Children.Add(box);
            var item = new Border
            {
                Child = body, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 6), Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
            };
            var hover = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            item.MouseEnter += (_, _) =>
            {
                item.Background = hover;
                StopGhost();
                _ghostFor = window;
                _ghostSoon.Start();   // a second on it: its ghost where it is
            };
            item.MouseLeave += (_, _) =>
            {
                item.Background = Brushes.Transparent;
                StopGhost();
            };
            item.MouseLeftButtonUp += (_, e) =>
            {
                if (e.Handled) return;
                AppButton.Activate(window);
                TaskPreview.Close();
            };
            _items.Add((window, IntPtr.Zero, box));
            return item;
        }

        // ---- Windows' live thumbnails ----------------------------------------------------------------------

        private void Register(IntPtr window)
        {
            int i = _items.FindIndex(x => x.Window == window);
            if (i < 0 || _hwnd == IntPtr.Zero) return;
            if (DwmRegisterThumbnail(_hwnd, window, out IntPtr thumb) != 0) return;
            _items[i] = (window, thumb, _items[i].Box);
        }

        /// <summary>Each thumbnail in its box (real pixels), as big as fits with the window's own shape.</summary>
        private void PlaceThumbs()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            foreach (var (window, thumb, box) in _items)
            {
                if (thumb == IntPtr.Zero || !box.IsVisible) continue;
                Rect r;
                try { r = box.TransformToAncestor(this).TransformBounds(new Rect(0, 0, box.ActualWidth, box.ActualHeight)); }
                catch { continue; }
                double left = r.Left * dpi.DpiScaleX, top = r.Top * dpi.DpiScaleY, w = r.Width * dpi.DpiScaleX, h = r.Height * dpi.DpiScaleY;
                if (DwmQueryThumbnailSourceSize(thumb, out var size) == 0 && size.cx > 0 && size.cy > 0)
                {
                    double k = Math.Min(w / size.cx, h / size.cy);
                    double tw = size.cx * k, th = size.cy * k;
                    left += (w - tw) / 2; top += (h - th) / 2; w = tw; h = th;
                }
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x1 /* RECTDESTINATION */ | 0x8 /* VISIBLE */ | 0x10 /* SOURCECLIENTAREAONLY */,
                    rcDestination = new RECT { Left = (int)left, Top = (int)top, Right = (int)(left + w), Bottom = (int)(top + h) },
                    fVisible = 1, fSourceClientAreaOnly = 0,
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        private void Remove(IntPtr window)
        {
            int i = _items.FindIndex(x => x.Window == window);
            if (i < 0) return;
            if (_items[i].Thumb != IntPtr.Zero) DwmUnregisterThumbnail(_items[i].Thumb);
            var box = _items[i].Box;
            _items.RemoveAt(i);
            // The item is the box's grandparent (item → body → box).
            if (box.Parent is FrameworkElement body && body.Parent is UIElement item) _row.Children.Remove(item);
            StopGhost();
            if (_items.Count == 0) TaskPreview.Close();
        }

        private void Clear()
        {
            StopGhost();
            foreach (var (_, thumb, _) in _items) if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
            _items.Clear();
            _row.Children.Clear();
        }

        public void HideAll()
        {
            Clear();
            if (IsVisible) Hide();
        }

        /// <summary>Centered above the icon, inside the screen.</summary>
        private void Place(AppButton button)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point at;
            try { at = button.PointToScreen(new Point(button.ActualWidth / 2, 0)); } catch { return; }   // real pixels
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)at.X, (int)at.Y));
            double w = ActualWidth * dpi.DpiScaleX, h = ActualHeight * dpi.DpiScaleY;
            double x = Math.Clamp(at.X - w / 2, screen.Bounds.Left + 8, screen.Bounds.Right - w - 8);
            double y = at.Y - h - 8;
            if (y < screen.Bounds.Top) y = at.Y + button.ActualHeight * dpi.DpiScaleY + 8;   // a bar at the top: under it
            SetWindowPos(_hwnd, new IntPtr(-1) /* TOPMOST */, (int)x, (int)y, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);
        }

        // ---- The ghost: the window, see-through, where it is on the screen --------------------------------

        private void ShowGhost()
        {
            if (_ghostFor == IntPtr.Zero || !IsMouseOver) return;
            _ghost ??= new GhostWindow();
            _ghost.ShowFor(_ghostFor);
            // The previews stay over the ghost.
            SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 /* NOMOVE */ | 0x0010);
        }

        private void StopGhost()
        {
            _ghostSoon.Stop();
            _ghost?.HideIt();
        }

        // ---- Windows' functions -----------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DWM_THUMBNAIL_PROPERTIES
        {
            public int dwFlags;
            public RECT rcDestination, rcSource;
            public byte opacity;
            public int fVisible, fSourceClientAreaOnly;
        }

        [DllImport("dwmapi.dll")] internal static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] internal static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] internal static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
        [DllImport("dwmapi.dll")] internal static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }

    /// <summary>
    /// A window's ghost: its live picture, see-through, exactly where the window is on the screen (where it goes back
    /// to, if it's minimized), with a light outline. Only shows; the mouse isn't meant for it.
    /// </summary>
    internal sealed class GhostWindow : Window
    {
        private IntPtr _hwnd, _thumb;
        private int _w, _h, _shown;   // _shown: which showing this is (a fade-out finishing late leaves a newer one alone)
        private const byte See = 0x90;   // how see-through the ghost is at most

        /// <summary>0 (gone) to 1 (fully there): the window's picture and its outline fade in and out together, smoothly.</summary>
        private static readonly DependencyProperty FadeProperty = DependencyProperty.Register("Fade", typeof(double), typeof(GhostWindow),
            new PropertyMetadata(0.0, (d, e) => ((GhostWindow)d).OnFade((double)e.NewValue)));

        private void OnFade(double f)
        {
            if (Content is UIElement c) c.Opacity = f;
            if (_thumb == IntPtr.Zero) return;
            var props = new PreviewWindow.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 /* OPACITY */ | 0x8 | 0x10,
                rcDestination = new PreviewWindow.RECT { Left = 0, Top = 0, Right = _w, Bottom = _h },
                opacity = (byte)Math.Round(See * Math.Clamp(f, 0, 1)), fVisible = 1, fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(_thumb, ref props);
        }

        public GhostWindow()
        {
            Title = "Wibn ghost";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;   // a thumbnail needs a window that isn't layered (see PreviewWindow)
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            IsHitTestVisible = false;
            Content = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Opacity = 0,   // faded in when shown
            };
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is HwndTarget target) target.BackgroundColor = Colors.Transparent;
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                int none = unchecked((int)0xFFFFFFFE);
                DwmSetWindowAttribute(_hwnd, 34 /* DWMWA_BORDER_COLOR */, ref none, sizeof(int));
                long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
                SetWindowLongPtr(_hwnd, -20, new IntPtr(ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */));
            };
        }

        public void ShowFor(IntPtr window)
        {
            Gone();
            // Where it is (Windows 11's visible bounds, without the invisible resize border), or where it goes back to.
            RECT r;
            if (IsIconic(window))
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!GetWindowPlacement(window, ref wp)) return;
                r = wp.rcNormalPosition;
            }
            else if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(window, out r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 20 || h < 20) return;
            if (!IsVisible) Show();
            SetWindowPos(_hwnd, new IntPtr(-1), r.Left, r.Top, w, h, 0x0010 /* NOACTIVATE */);
            if (DwmRegisterThumbnail(_hwnd, window, out _thumb) != 0) { _thumb = IntPtr.Zero; return; }
            _w = w; _h = h;
            _shown++;
            // Fades in (at once with Windows' animations off).
            var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 260 : 0);
            BeginAnimation(FadeProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time)
                { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }

        /// <summary>Fades out, then goes.</summary>
        public void HideIt()
        {
            if (!IsVisible || _thumb == IntPtr.Zero) { Gone(); return; }
            int shown = _shown;
            var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 180 : 0);
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, time)
                { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn } };
            fade.Completed += (_, _) => { if (shown == _shown) Gone(); };
            BeginAnimation(FadeProperty, fade);
        }

        /// <summary>Gone at once (its picture let go).</summary>
        private void Gone()
        {
            _shown++;
            BeginAnimation(FadeProperty, null);
            SetValue(FadeProperty, 0.0);
            if (_thumb != IntPtr.Zero) { DwmUnregisterThumbnail(_thumb); _thumb = IntPtr.Zero; }
            if (IsVisible) Hide();
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMinPosition, ptMaxPosition; public RECT rcNormalPosition; }
        [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PreviewWindow.DWM_THUMBNAIL_PROPERTIES props);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
