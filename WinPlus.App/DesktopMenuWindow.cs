using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    /// The desktop's menu drawn by Wibn, laid out like Windows 11's (rows with an icon, the name, its keys, an arrow
    /// for a submenu, a check for what's on) in Wibn's look: its color, see-through amount and blur. Submenus open
    /// beside their row when the mouse rests on it. A click outside, Esc, or a command closes it all.
    /// </summary>
    internal sealed class DesktopMenuWindow : Window
    {
        private static DesktopMenuWindow? _root;
        private static readonly OutsideClickWatcher Outside = new();
        private static bool _watching;

        private readonly DesktopMenu.Session _session;
        private readonly DesktopMenuWindow? _parent;
        private DesktopMenuWindow? _child;
        private Border? _childRow;
        private readonly Border _card;
        private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private Action? _afterSoon;
        private bool _ran;

        private readonly Brush _ink, _soft, _hover;

        public static void Open(DesktopMenu.Session session, List<DesktopMenu.Item> items, DesktopMenu.POINT at)
        {
            _root?.CloseAll();
            _root = new DesktopMenuWindow(session, items, null);
            _root.ShowAt(at.X, at.Y, null);
            if (!_watching) { Outside.Clicked += OnOutside; _watching = true; }
            Outside.Start();
        }

        private DesktopMenuWindow(DesktopMenu.Session session, List<DesktopMenu.Item> items, DesktopMenuWindow? parent)
        {
            _session = session;
            _parent = parent;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = parent == null;   // the first one takes the keyboard (Esc); submenus never do
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000;   // placed in pixels once it has its size
            Opacity = 0;
            Title = "Wibn desktop menu";
            // Windows' words come in Windows' language: laid out the way it reads.
            FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            bool light = WidgetTheme.IsLight;
            _ink = Freeze(new SolidColorBrush(light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7)));
            _soft = Freeze(new SolidColorBrush(light ? Color.FromArgb(0x99, 0x1C, 0x1C, 0x1E) : Color.FromArgb(0x99, 0xF5, 0xF5, 0xF7)));
            _hover = Freeze(new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)));

            var list = new StackPanel { Margin = new Thickness(4), MinWidth = 220 };
            foreach (var item in items) list.Children.Add(item.Separator ? Separator(light) : Row(item));
            _card = new Border
            {
                Background = WidgetTheme.Fill, CornerRadius = new CornerRadius(8), Child = list,
                BorderBrush = new SolidColorBrush(light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                Margin = new Thickness(0),
            };
            Content = _card;
            EdgeLight.Attach(_card, 8);   // its edge lights up around the mouse
            Backdrop.For(this, () => new[] { Backdrop.Box(_card, 8) })?.FadeWith(this);   // Windows' blur behind it (if on), fading in with it

            _soon.Tick += (_, _) => { _soon.Stop(); var a = _afterSoon; _afterSoon = null; a?.Invoke(); };
            SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(h, -20).ToInt64() | 0x80 /* TOOLWINDOW */;
                if (parent != null) ex |= 0x08000000 /* NOACTIVATE */;
                SetWindowLongPtr(h, -20, new IntPtr(ex));
            };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Root.CloseAll(); } };
            Closed += (_, _) =>
            {
                _soon.Stop();
                _child?.Close();
                if (_parent == null)
                {
                    if (_root == this) _root = null;
                    Outside.Stop();
                    if (!_ran) _session.End();
                }
            };
        }

        private DesktopMenuWindow Root => _parent?.Root ?? this;

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        /// <summary>At a point on the screen (pixels): the menu's corner there, turned back from the screen's edges.</summary>
        private void ShowAt(int x, int y, Rect? besideRow)
        {
            Show();
            var hwnd = new WindowInteropHelper(this).Handle;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int w = (int)Math.Ceiling(ActualWidth * scale), h = (int)Math.Ceiling(ActualHeight * scale);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromPoint(new DesktopMenu.POINT { X = x, Y = y }, 2 /* NEAREST */), ref info);
            var work = info.rcWork;
            bool rtl = FlowDirection == FlowDirection.RightToLeft;
            int left, top = y;
            if (besideRow is Rect row)
            {
                // Beside its row (on the side the reading goes to), or on the other side if there's no room.
                left = rtl ? (int)row.Left - w : (int)row.Right;
                if (left + w > work.Right || left < work.Left) left = rtl ? (int)row.Right : (int)row.Left - w;
                top = (int)row.Top - (int)(5 * scale);
            }
            else
            {
                left = rtl ? x - w : x;
                if (left + w > work.Right) left = x - w;
                if (left < work.Left) left = x;
            }
            if (top + h > work.Bottom) top = besideRow != null ? work.Bottom - h : y - h;
            left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - w));
            top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - h));
            SetWindowPos(hwnd, new IntPtr(-1) /* TOPMOST */, left, top, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);
            if (_parent == null) { Activate(); Focus(); }
            var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 110 : 0));
            BeginAnimation(OpacityProperty, fade);
        }

        private FrameworkElement Separator(bool light) => new Border
        {
            Height = 1, Margin = new Thickness(8, 4, 8, 4),
            Background = new SolidColorBrush(light ? Color.FromArgb(0x1F, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
        };

        private FrameworkElement Row(DesktopMenu.Item item)
        {
            var grid = new Grid { Height = 32 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            // The icon: what's on (a check or a dot), or the item's own picture, or Windows 11's icon for it.
            FrameworkElement? icon = null;
            if (item.Checked)
                icon = Glyph(item.Radio ? "\uE915" : "\uE73E", item.Radio ? 8 : 13);
            else if (item.SubOrder == 0) icon = Glyph("\uE8A9", 15);   // View
            else if (item.SubOrder == 1) icon = Glyph("\uE8CB", 15);   // Sort by
            else if (IconFor(item) is string g)
                icon = Glyph(g, 15);
            if (icon != null)
            {
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(icon);
            }

            var name = new TextBlock
            {
                Text = item.Text, Foreground = _ink, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = item.Default ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 12, 0),
            };
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);
            if (item.Keys.Length > 0)
            {
                var keys = new TextBlock { Text = item.Keys, Foreground = _soft, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                Grid.SetColumn(keys, 2);
                grid.Children.Add(keys);
            }
            if (item.Sub != IntPtr.Zero)
            {
                var arrow = Glyph(FlowDirection == FlowDirection.RightToLeft ? "\uE76B" : "\uE76C", 10);
                arrow.Foreground = _soft;
                arrow.HorizontalAlignment = HorizontalAlignment.Center;
                arrow.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(arrow, 3);
                grid.Children.Add(arrow);
            }

            var row = new Border { Child = grid, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1) };
            if (item.Disabled) { row.Opacity = 0.4; return row; }

            row.MouseEnter += (_, _) =>
            {
                row.Background = _hover;
                if (_childRow != null && _childRow != row) _childRow.Background = Brushes.Transparent;
                // Resting on a row: its submenu opens (another's closes).
                Soon(() =>
                {
                    if (_childRow == row) return;
                    CloseChild();
                    if (item.Sub != IntPtr.Zero) OpenChild(item, row);
                });
            };
            row.MouseLeave += (_, _) => { if (_childRow != row) row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (item.Sub != IntPtr.Zero) { _soon.Stop(); if (_childRow != row) { CloseChild(); OpenChild(item, row); } return; }
                Pick(item);
            };
            return row;
        }

        private TextBlock Glyph(string glyph, double size) => new()
        {
            Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, Foreground = _ink,
        };

        /// <summary>
        /// Windows 11's icons for the commands it knows. By the shell's name for the command when Windows gives it;
        /// the desktop's menu lives in Explorer and, asked from Wibn, gives none (the log: every name empty), so also by
        /// its words, in English and Arabic (Windows' two languages here). Its own pictures can't be used: they're
        /// Explorer's, and Windows doesn't let another program read them.
        /// </summary>
        private static string? IconFor(DesktopMenu.Item item)
        {
            string v = item.Verb.ToLowerInvariant(), t = item.Text.ToLowerInvariant();
            bool Has(params string[] words) => words.Any(w => v.Contains(w) || t.Contains(w));
            if (Has("refresh", "تحديث")) return "\uE72C";
            if (Has("paste", "لصق")) return "\uE77F";
            if (Has("undo", "تراجع")) return "\uE7A7";
            if (Has("redo")) return "\uE7A6";
            if (Has("newfolder")) return "\uE8F4";
            if (item.Sub != IntPtr.Zero && Has("new", "جديد")) return "\uE710";
            if (Has("display", "إعدادات العرض", "الشاشة")) return "\uE7F4";
            if (Has("personaliz", "تخصيص")) return "\uE771";
            if (Has("terminal", "openinwt", "الوحدة الطرفية", "الطرفية")) return "\uE756";
            if (Has("visual studio", "vs code", "code", "git")) return "\uE943";
            if (Has("nvidia", "amd", "radeon", "intel graphics", "graphics")) return "\uE7F8";
            if (Has("sort", "فرز", "رتّب", "ترتيب")) return "\uE8CB";
            if (Has("properties", "خصائص")) return "\uE946";
            if (Has("open", "افتح", "فتح")) return "\uE8E5";
            return null;
        }

        private void Soon(Action a)
        {
            _afterSoon = a;
            _soon.Stop();
            _soon.Start();
        }

        private void OpenChild(DesktopMenu.Item item, Border row)
        {
            var items = _session.Read(item.Sub, true, item.Index);   // filled in now ("New" lists its kinds of files), as Windows does
            if (items.Count == 0) return;
            _childRow = row;
            row.Background = _hover;
            var topLeft = row.PointToScreen(new Point(0, 0));
            var bottomRight = row.PointToScreen(new Point(row.ActualWidth, row.ActualHeight));
            var box = new Rect(new Point(Math.Min(topLeft.X, bottomRight.X), topLeft.Y), new Point(Math.Max(topLeft.X, bottomRight.X), bottomRight.Y));
            _child = new DesktopMenuWindow(_session, items, this);
            _child.ShowAt((int)box.Right, (int)box.Top, box);
        }

        private void CloseChild()
        {
            if (_childRow != null) _childRow.Background = Brushes.Transparent;
            _childRow = null;
            _child?.Close();
            _child = null;
        }

        private void Pick(DesktopMenu.Item item)
        {
            var root = Root;
            root._ran = true;
            root.CloseAll();
            // After the menu is gone (so the desktop is in front for what the command opens or names).
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _session.Run(item)));
        }

        private void CloseAll()
        {
            if (_parent != null) { Root.CloseAll(); return; }
            Close();
        }

        /// <summary>A click anywhere but in the menu or its submenus closes it.</summary>
        private static void OnOutside(IntPtr hwnd)
        {
            if (_root == null) return;
            IntPtr top = GetAncestor(hwnd, 2 /* GA_ROOT */);
            for (var w = _root; w != null; w = w._child)
                if (new WindowInteropHelper(w).Handle == top) return;
            _root.CloseAll();
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(DesktopMenu.POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
