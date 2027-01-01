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
    /// The extra taskbars on one side of the main taskbar, in its row and as tall as it: on the left, beside
    /// the main bar; on the right, beside the clock's taskbar (on its left). Each as wide as set (a share of the
    /// screen's width); drag its inner end to make it wider or narrower. Right-click: what it shows, its side,
    /// take it away. The main taskbar leaves them their room (<see cref="MainBar"/>).
    /// </summary>
    internal sealed class ExtraStrip : StackPanel
    {
        private sealed class Item
        {
            public int Index;
            public ExtraSpec Spec = null!;
            public Border Box = null!;
            public ExtraContent Content = null!;
        }

        private readonly List<Item> _items = new();
        private readonly TaskbarLook _look;
        private readonly bool _right;
        private readonly Func<double> _room;            // the width the shares are of (DIP)
        private readonly Func<double> _mostForSide;     // the most this side may take now (DIP)
        private readonly Action _resized;
        public const double Gap = 8;
        private const double Grip = 6;

        public bool Any => _items.Count > 0;

        /// <param name="inBar">Windows style: inside the full-width bar (no box of its own); Mac: a floating box like the dock.</param>
        public ExtraStrip(bool right, List<(int index, ExtraSpec spec)> items, TaskbarLook look, bool inBar,
                          Func<double> room, Func<double> mostForSide, Action resized)
        {
            _right = right;
            _look = look;
            _room = room;
            _mostForSide = mostForSide;
            _resized = resized;
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Bottom;
            // The first one at the outer end: from the left on the left side, from the right (next to the clock) on the right.
            FlowDirection = right ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            foreach (var (index, spec) in items)
            {
                var content = new ExtraContent(spec, look);
                var box = new Border
                {
                    Background = inBar ? Brushes.Transparent : look.Background,
                    BorderBrush = inBar ? Brushes.Transparent : look.Border,
                    BorderThickness = new Thickness(inBar ? 0 : 1),
                    CornerRadius = new CornerRadius(look.Mac ? look.Corner : 6),
                    Height = look.BarHeight,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(_items.Count == 0 ? 0 : Gap, 0, 0, inBar ? 0 : look.Gap),
                    Child = content,
                    ClipToBounds = true,
                };
                content.FlowDirection = spec.Side == "right" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                var item = new Item { Index = index, Spec = spec, Box = box, Content = content };
                box.PreviewMouseLeftButtonDown += (_, e) => StartResize(item, e);
                box.PreviewMouseMove += (_, e) => OnMove(item, e);
                box.PreviewMouseLeftButtonUp += (_, e) => EndResize(item, e);
                box.LostMouseCapture += (_, _) => { if (_resizing == item) EndResize(item, null); };
                box.MouseLeave += (_, _) => { if (_resizing == null) box.Cursor = null; };
                box.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(item); };
                _items.Add(item);
                Children.Add(box);
            }
        }

        public void DisposeAll() { foreach (var i in _items) i.Content.Dispose(); }

        /// <summary>The boxes at their widths for the screen's width now (DIP), never more than this side may take.</summary>
        public void Layout()
        {
            double room = Math.Max(100, _room());
            double most = Math.Max(0, _mostForSide());
            double total = _items.Sum(i => i.Spec.Width * room) + Gap * Math.Max(0, _items.Count - 1);
            double k = total > most && total > 0 ? most / total : 1;   // a smaller screen: all a little narrower
            foreach (var i in _items) i.Box.Width = Math.Max(40, i.Spec.Width * room * k);
        }

        public IEnumerable<FrameworkElement> Boxes => _items.Select(i => (FrameworkElement)i.Box);

        // ---- Wider or narrower: drag the inner end (toward the main bar) -----------------------------------

        private Item? _resizing;
        private double _startX, _startWidth;

        private bool OnGrip(Item i, MouseEventArgs e)
        {
            // The box's own coordinates are mirrored on the right side (its flow is right to left).
            double x = e.GetPosition(i.Box).X;
            return x >= i.Box.ActualWidth - Grip;   // its far end from the side it starts at = toward the main bar
        }

        private void StartResize(Item i, MouseButtonEventArgs e)
        {
            if (!OnGrip(i, e)) return;
            e.Handled = true;
            _resizing = i;
            _startX = e.GetPosition(this).X;
            _startWidth = i.Box.ActualWidth;
            i.Box.CaptureMouse();
        }

        private void OnMove(Item i, MouseEventArgs e)
        {
            if (_resizing == null)
            {
                i.Box.Cursor = OnGrip(i, e) ? Cursors.SizeWE : null;
                return;
            }
            if (_resizing != i) return;
            e.Handled = true;
            double dx = e.GetPosition(this).X - _startX;   // (this strip's coordinates follow its flow: toward the bar is +)
            double others = _items.Where(o => o != i).Sum(o => o.Box.ActualWidth + Gap);
            double most = Math.Max(40, _mostForSide() - others);
            double w = Math.Clamp(_startWidth + dx, 40, most);
            i.Box.Width = w;
            i.Spec.Width = Math.Max(ExtraSpec.MinWidth, w / Math.Max(100, _room()));
            _resized();
        }

        private void EndResize(Item i, MouseButtonEventArgs? e)
        {
            if (_resizing != i) return;
            if (e != null) e.Handled = true;
            _resizing = null;
            if (i.Box.IsMouseCaptured) i.Box.ReleaseMouseCapture();
            // Saved without laying the taskbars out again: this one already shows it.
            var all = TaskbarSettings.Extras;
            if (i.Index < all.Count) { all[i.Index].Width = i.Spec.Width; TaskbarSettings.SaveExtrasQuietly(all); }
        }

        // ---- Right-click: what it shows, its side, take it away -------------------------------------------

        private static MenuItem MenuEntry(string text, Action click, bool check = false)
        {
            var item = new MenuItem { Header = text, IsCheckable = check, IsChecked = check };
            item.Click += (_, _) => click();
            return item;
        }

        private void OpenMenu(Item i)
        {
            var menu = new ContextMenu { PlacementTarget = i.Box };
            void Change(Action<ExtraSpec> edit)
            {
                var all = TaskbarSettings.Extras;
                if (i.Index >= all.Count) return;
                edit(all[i.Index]);
                TaskbarSettings.Extras = all;   // the taskbars are laid out again
            }
            // What it shows: tick as many as you like (they line up in the order ticked).
            var shows = new MenuItem { Header = Lang.T("يعرض") };
            var items = i.Spec.Items;
            foreach (var (id, name) in ExtraContent.Kinds)
            {
                string k = id;
                bool on = items.Contains(k);
                var entry = MenuEntry(name, () => Change(s =>
                {
                    var now = s.Items;
                    if (on) now.Remove(k); else now.Add(k);
                    s.Items = now;
                }));
                entry.IsCheckable = true;
                entry.IsChecked = on;
                shows.Items.Add(entry);
            }
            menu.Items.Add(shows);
            i.Content.AddMenuItems(menu, (key, value) => Change(s => s.Props[key] = value));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Lang.T("على اليسار"), () => Change(s => s.Side = "left"), check: i.Spec.Side != "right"));
            menu.Items.Add(MenuEntry(Lang.T("على اليمين"), () => Change(s => s.Side = "right"), check: i.Spec.Side == "right"));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Lang.T("شيل التاسك بار"), () =>
            {
                var now = TaskbarSettings.Extras;
                if (i.Index < now.Count) { now.RemoveAt(i.Index); TaskbarSettings.Extras = now; }
            }));
            GlassMenu.OpenMenu(menu);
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
