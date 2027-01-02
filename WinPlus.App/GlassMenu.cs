using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// Wibn's right-click menu: plain and dark, with submenus that open beside it.
    /// It never takes the focus; a click anywhere else closes it.
    /// </summary>
    internal sealed class GlassMenu : Window
    {
        public sealed class Entry
        {
            public string Text = "", Glyph = "";
            public Action? Run;
            public bool Checked, IsLine, Enabled = true, StaysOpen;
            public Brush? Swatch;                 // a color dot instead of a glyph (color choices)
            public Func<bool>? CheckedNow;        // stays open: its check mark after a click
            public List<Entry>? Children;
            public bool Box;                      // a square at its end, ticked when on (Discord's way of showing an option)
            public FrameworkElement? Element;     // a row of its own (a slider, the color wheel): shown as it is, not clicked
            public Entry() { }
            public Entry(string text, string glyph, Action? run = null) { Text = text; Glyph = glyph; Run = run; }
            public static Entry Line => new() { IsLine = true };
        }

        private static readonly List<GlassMenu> Open = new();
        private readonly GlassMenu? _parent;
        private GlassMenu? _child;
        private Border? _childRow;
        private readonly IntPtr _hwnd;
        private readonly Grid _host = new();
        private readonly Border _card = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(4), BorderThickness = new Thickness(1) };
        private readonly SolidColorBrush _ink = new(Colors.White);
        private readonly SolidColorBrush _hover = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        // A click outside every open glass menu closes them. Told by Windows (a low-level mouse hook, only while a
        // menu is open) with the window the click landed on, not asked every 60 ms: that asked GetAsyncKeyState (the
        // button is down now) and WPF's IsMouseOver (from the mouse moves WPF has handled so far). A quick move onto
        // the menu and a click came before WPF had handled the moves: "down, and not over any menu", so the first
        // click in a menu just opened closed it (the log: "closed by a click outside (1 open)", then picked on the
        // second try, in the desktop tab's "Classify as" as in the widgets' menus).
        private static readonly OutsideClickWatcher Clicks = NewClicks();
        private const int EscKey = 0x5157;
        private bool _escRegistered;
        private readonly DispatcherTimer _openSoon = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private double _scale = 1;
        private bool _closed;

        public GlassMenu(List<Entry> entries, GlassMenu? parent = null, IntPtr owner = default)
        {
            _parent = parent;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FlowDirection = Lang.Flow;
            FontFamily = UiLook.Font();
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            _host.Children.Add(_card);
            Content = _host;

            // Owned by the window it's opened from (a submenu: by its menu). Windows keeps an owned window over its
            // owner whatever happens to the order of windows: a menu opened from Wibn's Start menu (always on top,
            // and put on top again as it shows) went under it, and so could a taskbar's or the island's, raised
            // over everything after the menu showed.
            var helper = new WindowInteropHelper(this) { Owner = parent?._hwnd ?? owner };
            _hwnd = helper.EnsureHandle();
            long ex = GetWindowLongPtr(_hwnd, -20).ToInt64();
            SetWindowLongPtr(_hwnd, -20, (IntPtr)(ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */));
            var src = HwndSource.FromHwnd(_hwnd);
            src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x21 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; }
                if (msg == 0x0312 /* WM_HOTKEY */ && w.ToInt32() == EscKey) { handled = true; CloseAll(); }
                return IntPtr.Zero;
            });
            _scale = src.CompositionTarget.TransformToDevice.M11;

            ApplyLook();
            Fill(entries);
            _openSoon.Tick += (_, _) =>
            {
                _openSoon.Stop();
                // On its way to the open submenu the mouse crosses other rows of this menu (slowly, or across many
                // rows, longer than any wait): the submenu closed on the way, and the click in it landed on nothing
                // ("Classify as → Game" needed a second try; the log: the click came with only this menu open). So,
                // like Windows' and macOS's menus: while the mouse keeps moving toward the submenu (inside the
                // triangle from where it was to the submenu's near side), the switch waits; it happens once the mouse
                // rests on a row, or goes another way.
                GetCursorPos(out var now);
                if (_child != null && now != _aimFrom && HeadingTo(_child, _aimFrom, now))
                {
                    _aimFrom = now;
                    _openSoon.Interval = TimeSpan.FromMilliseconds(120);
                    _openSoon.Start();
                    return;
                }
                OpenPending();
            };
            // On its way to a submenu the mouse crosses other rows of this menu; reaching the submenu, those don't
            // count: the submenu stays (it closed on the way, and the first click in it went nowhere).
            MouseEnter += (_, _) => _parent?.KeepChild();
            // The glass starts in ShowAt / ShowBeside, once the menu is in its place:
            // on Loaded it's still where Show() put it, so it copied the wrong part of the desktop.
            Open.Add(this);
            Clicks.Start();
        }

        /// <summary>The mouse is on an open glass menu (or one of its submenus).</summary>
        public static bool MouseOverAny => Open.Any(m => m.IsMouseOver);

        /// <summary>A glass menu is open now.</summary>
        public static bool AnyOpen => Open.Count > 0;

        /// <summary>The last menu <see cref="ShowInstead"/> opened (its owner can close it, e.g. a taskbar that hides).</summary>
        public static GlassMenu? Last { get; private set; }

        public bool IsClosed => _closed;

        public static void CloseAll()
        {
            foreach (var m in Open.ToList()) m.CloseIt();
        }

        // ---- Every WPF right-click menu in Wibn opens as this one ------------------------------------

        private static bool _installed;

        /// <summary>
        /// From now on, any ContextMenu Wibn opens (a widget's, a taskbar's, the info bar's…, and new ones later)
        /// shows as a glass menu at the mouse instead, with the same items. Menus it can't show (custom
        /// controls inside) and the text boxes' own cut/copy/paste menus stay as they are.
        /// </summary>
        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnWpfMenuOpened));
        }

        /// <summary>
        /// Shows a WPF menu straight away as a glass menu at the mouse, without opening the WPF one at all:
        /// opened, its white window shows for a moment right where the glass menu goes, and the glass can copy it
        /// (a white menu behind the glass one). False if it can't be shown that way (then open it as usual).
        /// </summary>
        public static bool ShowInstead(ContextMenu cm)
        {
            List<Entry>? entries;
            try { entries = Convert(cm.Items); } catch (Exception ex) { CrashLog.Write("glass menu", ex); return false; }
            if (entries == null || entries.Count == 0) return false;
            GetCursorPos(out var pt);
            try
            {
                CloseAll();
                var m = new GlassMenu(entries, owner: OwnerFor(cm));
                Last = m;
                m.ShowAt(pt.X, pt.Y);
                return true;
            }
            catch (Exception ex) { CrashLog.Write("glass menu", ex); return false; }
        }

        /// <summary>The window a menu is opened from (its target's, else Wibn's window under the mouse: a right-click
        /// is where the mouse is), when that window is always on top itself (Wibn's Start menu, taskbar, the island
        /// over the windows): the one that can be put over the menu. Not one under the windows (a widget): owned by
        /// it, the menu would go down with it.</summary>
        private static IntPtr OwnerFor(ContextMenu cm)
        {
            IntPtr h = IntPtr.Zero;
            if (cm.PlacementTarget is DependencyObject target && Window.GetWindow(target) is Window w && w is not GlassMenu)
                h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero)
            {
                GetCursorPos(out var pt);
                IntPtr root = GetAncestor(WindowFromPoint(pt), 2 /* GA_ROOT */);
                if (root != IntPtr.Zero && HwndSource.FromHwnd(root) is { RootVisual: not GlassMenu }) h = root;
            }
            return h != IntPtr.Zero && (GetWindowLongPtr(h, -20).ToInt64() & 0x8 /* WS_EX_TOPMOST */) != 0 ? h : IntPtr.Zero;
        }

        /// <summary>Opens a right-click menu: as a glass menu when it can be, else the WPF one.</summary>
        public static void OpenMenu(ContextMenu cm)
        {
            if (!ShowInstead(cm)) cm.IsOpen = true;
        }

        private static void OnWpfMenuOpened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu cm || !ReferenceEquals(e.OriginalSource, cm)) return;
            if (cm.PlacementTarget is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) return;
            // Whether it can be a glass menu is known only after the menu's own Opened handlers: this class handler
            // runs before them, and some set their items' text there. It was asked here, before them: the desktop
            // tab's menu (its "Pin on top" row gets its text in Opened) couldn't be the first time, so the first
            // right-click on a tile opened WPF's own menu, where a click on "Classify as → Game" did nothing (a
            // WPF menu in a window that never comes to the front); from the second time on the text was there and
            // it opened as a glass menu. Now: hidden at once, and decided after them.
            GetCursorPos(out var pt);
            cm.Opacity = 0;
            // Its window is already on the screen: hide it now, so the glass menu's glass never copies it.
            var popup = PresentationSource.FromVisual(cm) as HwndSource;
            if (popup != null) ShowWindow(popup.Handle, 0 /* SW_HIDE */);
            // After the menu's own Opened handlers (some fill their items there), before anything is drawn.
            cm.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (!cm.IsOpen) return;
                var entries = Convert(cm.Items);
                if (entries == null || entries.Count == 0)
                {
                    // Can't be shown as a glass menu (a control of its own inside): WPF's menu, shown after all.
                    cm.Opacity = 1;
                    if (popup != null && !popup.IsDisposed) ShowWindow(popup.Handle, 8 /* SW_SHOWNA */);
                    return;
                }
                cm.IsOpen = false;
                cm.Opacity = 1;
                try
                {
                    CloseAll();
                    new GlassMenu(entries, owner: OwnerFor(cm)).ShowAt(pt.X, pt.Y);
                }
                catch (Exception ex) { CrashLog.Write("glass menu", ex); }
            }));
        }

        /// <summary>A WPF menu's items as glass menu entries; null if one of them can't be shown that way.</summary>
        private static List<Entry>? Convert(ItemCollection items)
        {
            var list = new List<Entry>();
            foreach (var o in items)
            {
                if (o is Separator s)
                {
                    if (s.Visibility == Visibility.Visible && list.Count > 0 && !list[^1].IsLine) list.Add(Entry.Line);
                    continue;
                }
                if (o is not MenuItem mi) return null;
                if (mi.Visibility != Visibility.Visible) continue;
                // A row of its own (MenuItem.Tag "element": its header is a slider, the color wheel…): moved into the glass menu as it is.
                if (Equals(mi.Tag, "element") && mi.Header is FrameworkElement own)
                {
                    mi.Header = null;   // (it can have one parent only)
                    list.Add(new Entry { Element = own });
                    continue;
                }
                string? text = TextOf(mi.Header) ?? (mi.Command as RoutedUICommand)?.Text;
                if (text == null) return null;
                var e = new Entry(text, "") { Enabled = mi.IsEnabled, Checked = mi.IsChecked, Box = Equals(mi.Tag, "box") };
                if (mi.Icon is TextBlock tb) e.Glyph = tb.Text;
                else if (mi.Icon is System.Windows.Shapes.Shape shape) e.Swatch = shape.Fill;
                if (mi.HasItems)
                {
                    var children = Convert(mi.Items);
                    if (children == null) return null;
                    e.Children = children;
                }
                else
                {
                    var item = mi;
                    e.StaysOpen = mi.StaysOpenOnClick;
                    if (mi.IsCheckable) e.CheckedNow = () => item.IsChecked;
                    e.Run = () =>
                    {
                        if (item.IsCheckable) item.IsChecked = !item.IsChecked;
                        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                        if (item.Command is { } cmd)
                        {
                            if (cmd is RoutedCommand rc)
                            {
                                var target = item.CommandTarget ?? item;
                                if (rc.CanExecute(item.CommandParameter, target)) rc.Execute(item.CommandParameter, target);
                            }
                            else if (cmd.CanExecute(item.CommandParameter)) cmd.Execute(item.CommandParameter);
                        }
                    };
                }
                list.Add(e);
            }
            while (list.Count > 0 && list[^1].IsLine) list.RemoveAt(list.Count - 1);
            return list;
        }

        private static string? TextOf(object? header)
        {
            switch (header)
            {
                case null: return null;
                case string s: return s;
                case TextBlock t: return t.Text;
                case FrameworkElement fe:
                    var parts = LogicalTreeHelper.GetChildren(fe).OfType<object>().Select(TextOf).Where(x => !string.IsNullOrEmpty(x)).ToList();
                    return parts.Count > 0 ? string.Join(" ", parts) : null;
                default: return header.ToString();
            }
        }

        // ---- Look: the widgets' ---------------------------------------------------------------------

        /// <summary>The look of the widgets, the island and Wibn's taskbar (the Theme page): their color and
        /// see-through amount (the same brush, so it changes with them), and Windows' blur behind it when that's on.</summary>
        private void ApplyLook()
        {
            bool light = WidgetTheme.IsLight;
            _card.Background = WidgetTheme.Fill;
            _card.BorderBrush = new SolidColorBrush(light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetInk(light);
            _backdrop = Backdrop.For(this, () => new[] { Backdrop.Box(_card, 10) });
        }

        private Backdrop? _backdrop;
        private bool _lit;

        private void SetInk(bool lightBehind)
        {
            _ink.Color = lightBehind ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);
            _hover.Color = lightBehind ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
        }

        // ---- Rows -----------------------------------------------------------------------------------

        private Entry? _pending;
        private Border? _pendingRow;
        private System.Drawing.Point _aimFrom;   // where the mouse was when the wait to switch submenus began

        private void Fill(List<Entry> entries)
        {
            var stack = new StackPanel { MinWidth = 210 };
            bool anyCheck = entries.Any(e => !e.Box && e.Element == null && (e.Checked || e.CheckedNow != null || e.Swatch != null || (e.Children == null && e.Glyph.Length == 0 && !e.IsLine)));
            foreach (var e in entries)
            {
                if (e.IsLine)
                {
                    stack.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4), Background = _ink, Opacity = 0.15 });
                    continue;
                }
                if (e.Element != null)
                {
                    // Opened again (a submenu shown a second time): out of the row it was in before (a crash otherwise).
                    if (e.Element.Parent is Decorator was) was.Child = null;
                    else if (e.Element.Parent is Panel wasIn) wasIn.Children.Remove(e.Element);
                    stack.Children.Add(new Border { Padding = new Thickness(8, 6, 10, 6), Child = e.Element });
                    continue;
                }
                var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 10, 6), Background = Brushes.Transparent, Cursor = e.Enabled ? Cursors.Hand : Cursors.Arrow, Opacity = e.Enabled ? 1 : 0.45 };
                var dock = new DockPanel();
                string mark = e.Checked && !e.Box ? "" : e.Glyph;
                var glyph = new TextBlock { Text = mark, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Width = 22, Foreground = _ink, VerticalAlignment = VerticalAlignment.Center };
                if (e.Swatch != null && !e.Checked)
                {
                    var dot = new Grid { Width = 22 };
                    dot.Children.Add(new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = e.Swatch, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
                    DockPanel.SetDock(dot, Dock.Left);
                    dock.Children.Add(dot);
                }
                else
                {
                    DockPanel.SetDock(glyph, Dock.Left);
                    if (mark.Length > 0 || anyCheck) dock.Children.Add(glyph);
                }
                // An option with a square at its end: empty when off, ticked (in the app's color) when on.
                Border? box = null;
                if (e.Box)
                {
                    box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                    PaintBox(box, e.Checked);
                    DockPanel.SetDock(box, Dock.Right);
                    dock.Children.Add(box);
                }
                if (e.Children != null)
                {
                    var arrow = new TextBlock { Text = FlowDirection == FlowDirection.RightToLeft ? "" : "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = _ink, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                    DockPanel.SetDock(arrow, Dock.Right);
                    dock.Children.Add(arrow);
                }
                // Clear to read on any glass: a bit bigger and heavier.
                dock.Children.Add(new TextBlock { Text = e.Text, Foreground = _ink, FontSize = 14, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
                row.Child = dock;

                var entry = e;
                row.MouseEnter += (_, _) =>
                {
                    if (!entry.Enabled) return;
                    row.Background = _hover;
                    if (_childRow == row) { _openSoon.Stop(); return; }
                    _pending = entry; _pendingRow = row;
                    // Open (or close) the submenu after a short pause; longer while one is open (the mouse may be
                    // crossing this row on its way to it).
                    GetCursorPos(out _aimFrom);
                    _openSoon.Interval = TimeSpan.FromMilliseconds(220);
                    _openSoon.Stop(); _openSoon.Start();
                };
                row.MouseLeave += (_, _) => { if (_childRow != row) row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += (_, ev) =>
                {
                    ev.Handled = true;
                    if (!entry.Enabled) return;
                    if (entry.Children != null) { _pending = entry; _pendingRow = row; OpenPending(); return; }
                    if (entry.StaysOpen)
                    {
                        try { entry.Run?.Invoke(); } catch (Exception ex) { CrashLog.Write("desktop menu item", ex); }
                        if (entry.CheckedNow != null)
                        {
                            if (box != null) PaintBox(box, entry.CheckedNow());
                            else glyph.Text = entry.CheckedNow() ? "" : "";
                        }
                        return;
                    }
                    CloseAll();
                    try { entry.Run?.Invoke(); } catch (Exception ex) { CrashLog.Write("desktop menu item", ex); }
                };
                stack.Children.Add(row);
            }
            _card.Child = stack;
            if (!_lit) { _lit = true; EdgeLight.Attach(_card, 10); }   // its edge lights up around the mouse
        }

        private void PaintBox(Border box, bool on)
        {
            box.BorderBrush = on ? AccentColor.Brush : new SolidColorBrush(Color.FromArgb(0x99, _ink.Color.R, _ink.Color.G, _ink.Color.B));
            box.Background = on ? AccentColor.Brush : Brushes.Transparent;
            box.Child = on ? new TextBlock { Text = "\uE73E", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = AccentColor.OnAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null;
        }

        private void KeepChild()
        {
            _openSoon.Stop();
            _pending = null; _pendingRow = null;
            foreach (var row in (_card.Child as Panel)?.Children.OfType<Border>() ?? Enumerable.Empty<Border>())
                if (row != _childRow) row.Background = Brushes.Transparent;
            if (_childRow != null) _childRow.Background = _hover;
        }

        /// <summary>The mouse, gone from <paramref name="from"/> to <paramref name="now"/>, is on its way to the
        /// submenu: inside the triangle from where it was to the submenu's near corners (a little wider, for an
        /// unsteady hand).</summary>
        private bool HeadingTo(GlassMenu child, System.Drawing.Point from, System.Drawing.Point now)
        {
            double s = child._scale;
            double cl = child.Left * s, cr = (child.Left + child.ActualWidth) * s, ct = child.Top * s - 8, cb = (child.Top + child.ActualHeight) * s + 8;
            double nearX = Math.Abs(cl - from.X) < Math.Abs(cr - from.X) ? cl : cr;
            // Moving away from the submenu's side isn't toward it.
            if (Math.Sign(nearX - from.X) != Math.Sign(now.X - from.X) && now.X != from.X) return false;
            return InTriangle(now.X, now.Y, from.X, from.Y, nearX, ct, nearX, cb);
        }

        private static bool InTriangle(double px, double py, double ax, double ay, double bx, double by, double cx, double cy)
        {
            double d1 = (px - bx) * (ay - by) - (ax - bx) * (py - by);
            double d2 = (px - cx) * (by - cy) - (bx - cx) * (py - cy);
            double d3 = (px - ax) * (cy - ay) - (cx - ax) * (py - ay);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        private void OpenPending()
        {
            if (_closed || _pendingRow == null || _pending == null) return;
            if (_childRow == _pendingRow) return;
            if (_child != null) { _child.CloseIt(); _child = null; }
            if (_childRow != null) _childRow.Background = Brushes.Transparent;
            _childRow = null;
            if (_pending.Children == null) return;
            _childRow = _pendingRow;
            _childRow.Background = _hover;
            _child = new GlassMenu(_pending.Children, this);
            // Beside this row: to the side the text runs toward, or the other one if there's no room.
            var a = _childRow.PointToScreen(new Point(0, 0));
            var z = _childRow.PointToScreen(new Point(_childRow.ActualWidth, _childRow.ActualHeight));
            double left = Math.Min(a.X, z.X), right = Math.Max(a.X, z.X), top = Math.Min(a.Y, z.Y);
            _child.ShowBeside(left - 6 * _scale, right + 6 * _scale, top - 5 * _scale, FlowDirection == FlowDirection.RightToLeft);
        }

        // ---- Place ----------------------------------------------------------------------------------

        /// <summary>The menu's corner at the mouse (screen pixels), kept on the screen.</summary>
        public void ShowAt(int x, int y)
        {
            Show();
            UpdateLayout();
            double w = ActualWidth * _scale, h = ActualHeight * _scale;
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y)).WorkingArea;
            bool rtl = FlowDirection == FlowDirection.RightToLeft;
            double px = rtl ? x - w : x;
            if (px + w > screen.Right) px = x - w;
            if (px < screen.Left) px = x;
            double py = y + h > screen.Bottom ? y - h : y;
            px = Math.Clamp(px, screen.Left, Math.Max(screen.Left, screen.Right - w));
            py = Math.Clamp(py, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
            Left = px / _scale;
            Top = py / _scale;
            UpdateLayout();
            OnTop();
            // Esc closes it: the menu never takes the keyboard (it doesn't take the focus from your app), so Esc
            // is Wibn's for as long as the menu is open, as it is for Windows' own menus.
            _escRegistered = RegisterHotKey(_hwnd, EscKey, 0x4000 /* NOREPEAT */, 0x1B);
        }

        private void ShowBeside(double left, double right, double top, bool towardLeft)
        {
            Show();
            UpdateLayout();
            double w = ActualWidth * _scale, h = ActualHeight * _scale;
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)left, (int)top)).WorkingArea;
            double px = towardLeft ? left - w : right;
            if (px < screen.Left) px = right;
            if (px + w > screen.Right) px = left - w;
            double py = Math.Clamp(top, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
            Left = px / _scale;
            Top = py / _scale;
            UpdateLayout();
            OnTop();
        }

        /// <summary>At the very top of the windows "always on top" (where Windows' own menus go), without taking the keyboard.</summary>
        private void OnTop()
        {
            if (_backdrop != null) _backdrop.Stack(new IntPtr(-1) /* HWND_TOPMOST */);   // (its blur right behind it, in the same step)
            else SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x2 /* NOMOVE */ | 0x1 /* NOSIZE */ | 0x10 /* NOACTIVATE */);
        }

        // ---- Closing --------------------------------------------------------------------------------

        private static OutsideClickWatcher NewClicks()
        {
            var w = new OutsideClickWatcher();
            w.Clicked += hwnd =>
            {
                if (Open.Count == 0) return;
                IntPtr root = GetAncestor(hwnd, 2 /* GA_ROOT */);
                if (Open.Any(m => m._hwnd == root || m._hwnd == hwnd)) return;
                CloseAll();
            };
            return w;
        }

        public void CloseIt()
        {
            if (_closed) return;
            _closed = true;
            _openSoon.Stop();
            _child?.CloseIt();
            if (_escRegistered) { UnregisterHotKey(_hwnd, EscKey); _escRegistered = false; }
            Open.Remove(this);
            if (Open.Count == 0) Clicks.Stop();
            try { Close(); } catch { }
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(System.Drawing.Point pt);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point pt);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    }
}
