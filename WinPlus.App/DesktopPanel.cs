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
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinPlus
{
    /// <summary>
    /// The list of the desktop's files, in the middle of the screen, in the widgets' liquid
    /// glass and color. It can be dragged around; a click anywhere outside it hides it,
    /// unless it's pinned.
    /// </summary>
    internal sealed class DesktopPanel : Window
    {
        private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        private static readonly Brush PlainBack = new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x1F, 0x22));
        private static readonly Brush PlainEdge = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        private static readonly Brush GlassEdge = new LinearGradientBrush(
            Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 90);

        // Light text on a dark glass, dark text on a light one (like the widgets).
        private readonly SolidColorBrush _fg = new(Color.FromRgb(0xF2, 0xF3, 0xF5));
        private readonly SolidColorBrush _muted = new(Color.FromRgb(0xA0, 0xA3, 0xAA));
        private readonly SolidColorBrush _hover = new(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _pressed = new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _field = new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _accent;

        private readonly Window? _opener;
        private readonly Grid _host;
        private readonly Border _card;
        private readonly StackPanel _tiles = new();   // a title and its tiles for each kind, in the user's order
        private readonly List<WrapPanel> _wraps = new();
        private double _itemWidth = double.NaN;
        private readonly SolidColorBrush _sheet = new(Color.FromArgb(0xF4, 0x26, 0x27, 0x2B));
        private Grid? _arrange;   // the "ترتيب" sheet, while open
        private Grid? _body;
        private readonly TextBlock _empty, _count, _placeholder;
        private readonly TextBox _search;
        private readonly Border _pinButton;
        private readonly TextBlock _pinGlyph;
        private readonly OutsideClickWatcher _outside = new();
        private LiquidGlass? _glass;
        private readonly ScaleTransform _zoom = new(1, 1);
        private readonly Dictionary<string, FrameworkElement> _tileCache = new(StringComparer.OrdinalIgnoreCase);
        private bool _waitingForGlass;
        private readonly System.Windows.Threading.DispatcherTimer _revealFallback = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private const double MinTile = 104;
        private List<string> _items = new();
        private bool _pinned;

        /// <summary>The pin button was pressed: pinned (true) or not.</summary>
        public event Action<bool>? PinChanged;

        /// <param name="opener">The widget that opens it (a click on it toggles, so it doesn't count as outside).</param>
        public DesktopPanel(Color accent, Window? opener)
        {
            _accent = new SolidColorBrush(accent);
            _opener = opener;
            Title = Lang.T("سطح المكتب");
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;   // no size grip in the corner
            Width = 760;
            Height = 500;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = Widgets.Font();
            Foreground = _fg;

            // Header: title, count … search, pin, close
            var header = new DockPanel { Margin = new Thickness(18, 14, 12, 10), Background = Brushes.Transparent };
            var close = IconButton(Glyph(""), Lang.T("سكّر"));
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; HideIt(); };
            _pinGlyph = Glyph("", 14);
            _pinButton = IconButton(_pinGlyph, "");
            _pinButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPinned(!_pinned); PinChanged?.Invoke(_pinned); };
            // The kinds' order: programs, games, folders, files… dragged into the order wanted.
            var sort = IconButton(Glyph("\uE8CB", 14), Lang.T("ترتيب الأنواع"));
            sort.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (_arrange == null) ShowArrange(); else CloseArrange(); };
            DockPanel.SetDock(close, Dock.Right);
            DockPanel.SetDock(_pinButton, Dock.Right);
            DockPanel.SetDock(sort, Dock.Right);
            header.Children.Add(close);
            header.Children.Add(_pinButton);
            header.Children.Add(sort);

            _search = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _fg, CaretBrush = _fg,
                FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
            };
            _placeholder = new TextBlock { Text = Lang.T("دوّر…"), Foreground = _muted, FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _search.TextChanged += (_, _) => { _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Fill(); };
            var searchRow = new DockPanel();
            var searchIcon = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 12, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(searchIcon, Dock.Left);
            searchRow.Children.Add(searchIcon);
            searchRow.Children.Add(new Grid { Children = { _placeholder, _search } });
            var searchBox = new Border
            {
                Width = 200, Height = 30, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 10, 0),
                Background = _field, Margin = new Thickness(0, 0, 8, 0), Child = searchRow,
            };
            DockPanel.SetDock(searchBox, Dock.Right);
            header.Children.Add(searchBox);

            var titles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = Lang.T("سطح المكتب"), FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center });
            _count = new TextBlock { FontSize = 12, Foreground = _muted, Margin = new Thickness(10, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(_count);
            header.Children.Add(titles);

            // The files
            _tiles.Margin = new Thickness(10, 0, 10, 10);
            _empty = new TextBlock { Foreground = _muted, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var scroll = new ScrollViewer
            {
                Content = _tiles, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };
            SmoothScroll.Attach(scroll);
            // The tiles share the whole width (no empty strip at the side).
            scroll.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0) FitColumns(scroll.ViewportWidth); };
            scroll.SizeChanged += (_, _) => FitColumns(scroll.ViewportWidth);
            var body = new Grid();
            body.Children.Add(scroll);
            body.Children.Add(_empty);
            _body = body;

            var root = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            root.Children.Add(body);

            // Like a widget's card: rounded, its edge, and the glass (or the plain color) behind.
            _card = new Border
            {
                CornerRadius = new CornerRadius(16), Background = PlainBack, BorderBrush = PlainEdge, BorderThickness = new Thickness(1),
                Margin = new Thickness(4), Child = root, FlowDirection = Lang.Flow,
                RenderTransform = _zoom, RenderTransformOrigin = new Point(0.5, 0.5),
            };
            _host = new Grid { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Transparent };
            _host.Children.Add(_card);
            Content = _host;

            // Drag it by any empty spot (the files and buttons handle their own clicks).
            _card.MouseLeftButtonDown += (_, e) =>
            {
                if (e.Handled || IsInside<TextBox>(e.OriginalSource as DependencyObject)) return;
                try { DragMove(); } catch (InvalidOperationException) { }
            };
            LocationChanged += (_, _) => _glass?.Follow();
            KeyDown += (_, e) => { if (e.Key == Key.Escape) HideIt(); };
            _outside.Clicked += OnClickSomewhere;
            Closed += (_, _) => { _outside.Stop(); StopGlass(); _revealFallback.Stop(); };
            _revealFallback.Tick += (_, _) => Reveal();
        }

        public void SetAccent(Color c)
        {
            _accent.Color = c;
            if (_pinned) _pinButton.Background = _accent;
        }

        public void ShowPinned(bool pinned)
        {
            _pinned = pinned;
            _pinGlyph.Text = pinned ? "" /* pinned */ : "" /* pin */;
            _pinGlyph.Foreground = pinned ? Brushes.White : _fg;
            _pinButton.Background = pinned ? _accent : Brushes.Transparent;
            _pinButton.ToolTip = pinned
                ? Lang.T("مثبّتة: ما تختفي لو ضغطت برّاها. اضغط عشان تلغي التثبيت")
                : Lang.T("ثبّتها: ما تختفي لو ضغطت برّاها");
        }

        /// <summary>Shows it in the middle of the screen the mouse is on (it opens there even if it
        /// was moved last time), and starts listening for clicks outside it. It appears only once
        /// its glass is drawn, so it never shows the plain color first and then jumps to the glass.</summary>
        public void ShowCentered()
        {
            _card.Opacity = 0;
            _search.Text = "";
            Show();
            var dpi = VisualTreeHelper.GetDpi(this);
            var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            double x = area.X / dpi.DpiScaleX, y = area.Y / dpi.DpiScaleY, w = area.Width / dpi.DpiScaleX, h = area.Height / dpi.DpiScaleY;
            Width = Math.Min(760, w - 40);
            Height = Math.Min(500, h - 40);
            Left = x + (w - Width) / 2;
            Top = y + (h - Height) / 2;
            Activate();
            _search.Focus();
            _outside.Start();

            if (_glass != null)
            {
                _glass.Follow();   // kept from last time: only its spot changes, drawn from the picture it has
                Reveal();
                return;
            }
            UpdateLayout();
            _waitingForGlass = true;
            _revealFallback.Start();
            StartGlass();
            if (_glass == null) Reveal();   // no glass: the plain color is already there
        }

        /// <summary>Grows a little into place while it fades in.</summary>
        private void Reveal()
        {
            _waitingForGlass = false;
            _revealFallback.Stop();
            var d = AnimSettings.Open;   // the Animations page
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
        }

        public void HideIt()
        {
            if (!IsVisible) return;
            _outside.Stop();
            _revealFallback.Stop();
            _waitingForGlass = false;
            var d = AnimSettings.Close;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) => { if (_card.Opacity == 0) Hide(); };
            _card.BeginAnimation(OpacityProperty, fade);
            _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, d) { EasingFunction = ease });
            _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, d) { EasingFunction = ease });
        }

        /// <summary>A mouse button went down somewhere (the window under it is given): outside the
        /// panel and its own menus, it hides. The widget that opens it toggles it by itself.</summary>
        private void OnClickSomewhere(IntPtr hwnd)
        {
            if (_pinned || !IsVisible) return;
            IntPtr top = GetAncestor(hwnd, 2 /* GA_ROOT */);
            var source = top == IntPtr.Zero ? null : System.Windows.Interop.HwndSource.FromHwnd(top);
            if (source != null)
            {
                if (source.RootVisual is Window w) { if (w == this || w == _opener || w is GlassMenu) return; }   // its right-click menus are glass menus (their own windows)
                else return;   // its own menus and tooltips (popups)
            }
            HideIt();
        }

        /// <summary>The desktop's items. Tiles are made once per file and kept, so opening it
        /// again (or a file being added) doesn't rebuild every tile and icon.</summary>
        public void Load(List<string> items)
        {
            if (items.SequenceEqual(_items, StringComparer.OrdinalIgnoreCase) && _tiles.Children.Count > 0 && _search.Text.Length == 0) return;
            _items = items;
            var keep = new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _tileCache.Keys.Where(k => !keep.Contains(k)).ToList()) _tileCache.Remove(gone);
            Fill();
        }

        private void Fill()
        {
            string q = _search.Text.Trim();
            var shown = q.Length == 0 ? _items : _items.Where(p => DesktopCorner.DisplayName(p).Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            foreach (var w in _wraps) w.Children.Clear();
            _tiles.Children.Clear();
            _wraps.Clear();
            // The pinned ones on top, then grouped by kind, in the order the user put the kinds in; a section with
            // nothing in it doesn't show. A folded section shows only its title (all open while searching).
            var shownSet = new HashSet<string>(shown, StringComparer.OrdinalIgnoreCase);
            var pinned = DesktopKinds.Pinned.Where(shownSet.Contains).ToList();
            var pinnedSet = new HashSet<string>(pinned, StringComparer.OrdinalIgnoreCase);
            var rest = shown.Where(p => !pinnedSet.Contains(p)).ToList();
            var kindOf = rest.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, DesktopKinds.Of, StringComparer.OrdinalIgnoreCase);
            var sections = new List<(string Id, string Name, string Icon, List<string> Items)>();
            if (pinned.Count > 0) sections.Add((DesktopKinds.PinnedId, "المثبتة", "", pinned));
            foreach (var kind in DesktopKinds.Order)
                sections.Add((kind.Id, kind.Name, kind.Icon, rest.Where(p => kindOf[p] == kind.Id).ToList()));
            foreach (var (id, kindName, icon, mine) in sections)
            {
                if (mine.Count == 0) continue;
                bool folded = q.Length == 0 && DesktopKinds.IsFolded(id);
                _tiles.Children.Add(SectionTitle(id, kindName, icon, mine.Count, folded, _tiles.Children.Count == 0));
                if (folded) continue;
                var wrap = new WrapPanel { ItemWidth = _itemWidth };
                foreach (var path in mine)
                {
                    if (!_tileCache.TryGetValue(path, out var tile)) _tileCache[path] = tile = Tile(path);
                    if (tile.Parent is Panel old) old.Children.Remove(tile);
                    wrap.Children.Add(tile);
                }
                _wraps.Add(wrap);
                _tiles.Children.Add(wrap);
            }
            _count.Text = Lang.F("{0} عنصر", _items.Count);
            _empty.Text = _items.Count == 0 ? Lang.T("سطح المكتب فاضي") : Lang.T("ما فيه شي بهالاسم");
            _empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A section's title: a triangle that folds or opens it (a click anywhere on the title), its icon, name and count.</summary>
        private Border SectionTitle(string id, string kindName, string icon, int count, bool folded, bool first)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            // ▼ open; folded it points along the text (left in Arabic, right in English: the panel is mirrored).
            var arrow = new TextBlock
            {
                Text = "▼", FontSize = 8, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0), RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(folded ? -90 : 0),
            };
            row.Children.Add(arrow);
            row.Children.Add(new TextBlock { Text = icon, FontFamily = IconFont, FontSize = 12, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(new TextBlock { Text = Lang.T(kindName), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 11.5, Foreground = _muted, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            var title = new Border
            {
                Child = row, Background = Brushes.Transparent, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(2, first ? 0 : 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = Lang.T(folded ? "اضغط عشان تفتحها" : "اضغط عشان تخفيها"),
            };
            title.MouseEnter += (_, _) => title.Background = _hover;
            title.MouseLeave += (_, _) => title.Background = Brushes.Transparent;
            title.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_search.Text.Trim().Length > 0) return;   // while searching every section is open
                DesktopKinds.ToggleFold(id);
                Fill();
            };
            return title;
        }

        /// <summary>As many columns as fit, each as wide as the width shared out between them.</summary>
        private void FitColumns(double viewport)
        {
            double room = viewport - _tiles.Margin.Left - _tiles.Margin.Right;
            if (room < MinTile) return;
            int columns = Math.Max(1, (int)(room / MinTile));
            double width = Math.Floor(room / columns);
            if (!double.IsNaN(_itemWidth) && Math.Abs(_itemWidth - width) <= 0.5) return;
            _itemWidth = width;
            foreach (var w in _wraps) w.ItemWidth = width;
        }

        // ---- Liquid glass (the widgets' settings and color) ----------------------------------------

        private void StartGlass()
        {
            StopGlass();
            if (!GlassSettings.DesktopPanel.On) { ShowPlain(); return; }   // its own switch (the rest keep their glass)
            try
            {
                Point at = _card.TranslatePoint(new Point(0, 0), _host);
                var glass = new LiquidGlass(this, _host, _card, new Thickness(at.X, at.Y, 0, 0), 16, GlassSettings.Widgets,
                                            tint: Widgets.BackColor(), live: true,   // the screen behind (windows too), even while dragged
                                            shine: 0.2);   // a big card: the widgets' edge light and mouse light were too strong on it
                if (!glass.Available) { ShowPlain(); return; }
                _glass = glass;
                _card.BorderBrush = GlassEdge;
                glass.LightBehindChanged += light =>
                {
                    SetLightBehind(light);
                    if (_waitingForGlass) Reveal();   // its first picture is on: now it can appear
                };
                glass.Start();
            }
            catch (Exception ex) { ShowPlain(); CrashLog.Write("desktop panel glass", ex); }
        }

        private void StopGlass()
        {
            _glass?.Dispose();
            _glass = null;
        }

        /// <summary>No glass: dark gray, or the widgets' color (dark text on a light one).</summary>
        private void ShowPlain()
        {
            var back = Widgets.BackColor();
            _card.Background = back is { } b ? new SolidColorBrush(Color.FromArgb(0xF0, b.Color.R, b.Color.G, b.Color.B)) : PlainBack;
            _card.BorderBrush = PlainEdge;
            SetLightBehind(back is { } l && Widgets.Lightness(l.Color) > 0.6);
        }

        private void SetLightBehind(bool light)
        {
            var d = new Duration(TimeSpan.FromMilliseconds(200));
            void To(SolidColorBrush b, Color c) => b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, d));
            To(_fg, light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF2, 0xF3, 0xF5));
            To(_muted, light ? Color.FromArgb(0xB0, 0x3C, 0x3C, 0x43) : Color.FromRgb(0xA0, 0xA3, 0xAA));
            To(_hover, light ? Color.FromArgb(0x16, 0x00, 0x00, 0x00) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            To(_pressed, light ? Color.FromArgb(0x26, 0x00, 0x00, 0x00) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            To(_field, light ? Color.FromArgb(0x18, 0x00, 0x00, 0x00) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            To(_sheet, light ? Color.FromArgb(0xF4, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xF4, 0x26, 0x27, 0x2B));
        }

        // ---- The kinds' order ---------------------------------------------------------------------

        /// <summary>The sheet over the files: the kinds as rows, dragged up and down into the order wanted.</summary>
        private void ShowArrange()
        {
            if (_body == null) return;
            var list = new StackPanel();
            foreach (var kind in DesktopKinds.Order) list.Children.Add(KindRow(kind, list));

            var done = new Border
            {
                CornerRadius = new CornerRadius(8), Background = _accent, Padding = new Thickness(18, 6, 18, 6), Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0),
                Child = new TextBlock { Text = Lang.T("تم"), Foreground = Brushes.White, FontSize = 13 },
            };
            done.MouseLeftButtonDown += (_, e) => e.Handled = true;
            done.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseArrange(); };

            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = Lang.T("رتّب الأنواع"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = _fg });
            content.Children.Add(new TextBlock
            {
                Text = Lang.T("اسحبها وحطها بالترتيب اللي تبيه، وقائمة سطح المكتب تعرض ملفاتك كذا"),
                FontSize = 12, Foreground = _muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12),
            });
            content.Children.Add(list);
            content.Children.Add(done);
            var sheet = new Border
            {
                Width = 300, CornerRadius = new CornerRadius(14), Background = _sheet, Padding = new Thickness(18, 16, 18, 16),
                BorderBrush = PlainEdge, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = content,
            };
            sheet.MouseLeftButtonDown += (_, e) => e.Handled = true;   // not a drag of the window, not a close

            // Dimmed files behind; a click on them closes the sheet.
            var dim = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)) };
            dim.MouseLeftButtonDown += (_, e) => { e.Handled = true; CloseArrange(); };
            dim.Children.Add(sheet);
            _arrange = dim;
            _body.Children.Add(dim);
            dim.Opacity = 0;
            dim.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        }

        private void CloseArrange()
        {
            if (_arrange == null || _body == null) return;
            var gone = _arrange;
            _arrange = null;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) => _body.Children.Remove(gone);
            gone.BeginAnimation(OpacityProperty, fade);
        }

        /// <summary>One kind: grab it anywhere and drag it up or down; the others make room as it goes.</summary>
        private Border KindRow(DesktopKinds.Kind kind, StackPanel list)
        {
            var dock = new DockPanel();
            var grip = new TextBlock { Text = "\uE76F", FontFamily = IconFont, FontSize = 13, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(grip, Dock.Right);
            dock.Children.Add(grip);
            dock.Children.Add(new TextBlock { Text = kind.Icon, FontFamily = IconFont, FontSize = 15, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            dock.Children.Add(new TextBlock { Text = Lang.T(kind.Name), FontSize = 13.5, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center });
            var row = new Border
            {
                CornerRadius = new CornerRadius(8), Background = _field, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6),
                Child = dock, Cursor = Cursors.SizeNS, Tag = kind,
            };
            bool dragging = false;
            row.MouseLeftButtonDown += (_, e) => { e.Handled = true; dragging = true; row.Background = _pressed; row.CaptureMouse(); };
            row.MouseMove += (_, e) =>
            {
                if (!dragging || e.LeftButton != MouseButtonState.Pressed) return;
                // Where the mouse is in the list: the place the row goes to.
                double y = e.GetPosition(list).Y;
                double step = row.ActualHeight + row.Margin.Bottom;
                int to = Math.Clamp((int)(y / Math.Max(1, step)), 0, list.Children.Count - 1);
                int from = list.Children.IndexOf(row);
                if (to == from) return;
                list.Children.RemoveAt(from);
                list.Children.Insert(to, row);
                row.CaptureMouse();   // (moving it in the list lets go of the mouse)
            };
            void Drop()
            {
                if (!dragging) return;
                dragging = false;
                row.ReleaseMouseCapture();
                row.Background = row.IsMouseOver ? _hover : _field;
                var order = list.Children.OfType<Border>().Select(b => (DesktopKinds.Kind)b.Tag).ToList();
                if (!order.SequenceEqual(DesktopKinds.Order)) { DesktopKinds.Order = order; Fill(); }
            }
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Drop(); };
            row.LostMouseCapture += (_, _) => { if (dragging && Mouse.LeftButton != MouseButtonState.Pressed) Drop(); };
            row.MouseEnter += (_, _) => { if (!dragging) row.Background = _hover; };
            row.MouseLeave += (_, _) => { if (!dragging) row.Background = _field; };
            return row;
        }

        // ---- One file ----------------------------------------------------------------------------

        private FrameworkElement Tile(string path)
        {
            var image = new Image { Width = 48, Height = 48, Source = ShortcutsWidget.Icon(path), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var name = new TextBlock
            {
                Text = DesktopCorner.DisplayName(path), FontSize = 12, Foreground = _fg, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, Margin = new Thickness(0, 6, 0, 0),
                FlowDirection = FlowDirection.LeftToRight,
            };
            var stack = new StackPanel();
            stack.Children.Add(image);
            stack.Children.Add(name);
            var tile = new Border
            {
                Padding = new Thickness(5, 9, 5, 7), Margin = new Thickness(3), CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand, ToolTip = Path.GetFileName(path),
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            };

            // Under the mouse the tile lights up like the liquid glass: a faint shine all along its edge,
            // much brighter where the mouse is (it follows it), and a soft light on the glass under it.
            // Its icon grows a little. Only then: nothing costs anything at rest.
            var grow = new ScaleTransform(1, 1);
            image.RenderTransformOrigin = new Point(0.5, 0.5);
            image.RenderTransform = grow;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fast = new Duration(TimeSpan.FromMilliseconds(140));
            RadialGradientBrush? rimLight = null, spotLight = null;
            void Follow(Point at)
            {
                if (rimLight == null || spotLight == null) return;
                rimLight.Center = rimLight.GradientOrigin = at;
                spotLight.Center = spotLight.GradientOrigin = at;
            }
            void Light(bool on, Point at = default)
            {
                if (on)
                {
                    double rim = Math.Clamp(GlassSettings.SharedRim, 0, 100) / 100.0;   // the glass's own "rim shine"
                    byte edgeBase = (byte)(0x30 + 0x40 * rim), edgeSpot = (byte)Math.Min(255, 0x90 + 0x70 * rim);
                    rimLight = new RadialGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute, RadiusX = 70, RadiusY = 70,
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb(edgeSpot, 0xFF, 0xFF, 0xFF), 0),
                            new GradientStop(Color.FromArgb((byte)((edgeSpot + edgeBase) / 2), 0xFF, 0xFF, 0xFF), 0.45),
                            new GradientStop(Color.FromArgb(edgeBase, 0xFF, 0xFF, 0xFF), 1),
                        },
                    };
                    var under = _hover.Color;
                    spotLight = new RadialGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute, RadiusX = 80, RadiusY = 80,
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb((byte)Math.Min(255, under.A + 0x1E), 0xFF, 0xFF, 0xFF), 0),
                            new GradientStop(under, 1),
                        },
                    };
                    Follow(at);
                    tile.BorderBrush = rimLight;
                    tile.Background = spotLight;
                }
                else
                {
                    tile.BorderBrush = Brushes.Transparent;
                    tile.Background = Brushes.Transparent;
                    rimLight = spotLight = null;
                }
                var size = new DoubleAnimation(on ? 1.08 : 1, fast) { EasingFunction = ease };
                grow.BeginAnimation(ScaleTransform.ScaleXProperty, size);
                grow.BeginAnimation(ScaleTransform.ScaleYProperty, size);
            }
            tile.MouseEnter += (_, e) => Light(true, e.GetPosition(tile));
            tile.MouseLeave += (_, _) => Light(false);
            tile.MouseMove += (_, e) => Follow(e.GetPosition(tile));

            // A click opens it; a drag takes it out (to a folder, a chat, a program…).
            Point? down = null;
            tile.MouseLeftButtonDown += (_, e) => { down = e.GetPosition(tile); tile.Background = _pressed; tile.CaptureMouse(); e.Handled = true; };
            tile.MouseMove += (_, e) =>
            {
                if (down is not { } at || e.LeftButton != MouseButtonState.Pressed) return;
                var now = e.GetPosition(tile);
                if (Math.Abs(now.X - at.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(now.Y - at.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                down = null;
                tile.ReleaseMouseCapture();
                tile.Background = Brushes.Transparent;
                Light(false);
                try { DragDrop.DoDragDrop(tile, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
                catch { }
            };
            tile.MouseLeftButtonUp += (_, e) =>
            {
                bool click = down != null;
                down = null;
                tile.ReleaseMouseCapture();
                if (tile.IsMouseOver) Light(true, e.GetPosition(tile)); else Light(false);
                e.Handled = true;
                if (click && tile.IsMouseOver) Open(path);
            };
            tile.ContextMenu = TileMenu(path, stack, name);
            return tile;
        }

        private ContextMenu TileMenu(string path, StackPanel stack, TextBlock name)
        {
            var app = Application.Current;
            var menu = new ContextMenu { FlowDirection = Lang.Flow, Style = (Style)app.FindResource("DarkContextMenu") };
            if (app.TryFindResource("DarkMenuItem") is Style item) menu.Resources[typeof(MenuItem)] = item;
            MenuItem Item(string text, Action act)
            {
                var m = new MenuItem { Header = Lang.T(text) };
                m.Click += (_, _) => act();
                return m;
            }
            menu.Items.Add(Item("افتح", () => Open(path)));
            menu.Items.Add(Item("اعرضه في مكانه", () => Reveal(path)));
            // Programs, shortcuts and folders can go on Wibn's taskbar (it shows them within a second).
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (CustomTaskbar.Enabled && (ext is ".lnk" or ".exe" or ".url" || System.IO.Directory.Exists(path)))
                menu.Items.Add(Item("ثبّته في التاسك بار", () => TaskbarApps.AddPin(path)));

            // Pinned: on top of the panel, in a section of its own.
            var pin = new MenuItem();
            pin.Click += (_, _) => { DesktopKinds.TogglePin(path); Fill(); };
            menu.Items.Add(pin);

            // Its kind by hand, when the guess is wrong (a game in a folder of its own…): it moves to that section.
            var kindMenu = new MenuItem { Header = Lang.T("تصنيف كـ…") };
            foreach (var (id, text) in new[] { ("games", "لعبة"), ("programs", "برنامج"), ("files", "ملف") })
            {
                var choice = new MenuItem { Header = Lang.T(text), Tag = id, IsCheckable = false };
                choice.Click += (_, _) => { DesktopKinds.SetKind(path, id); Fill(); };
                kindMenu.Items.Add(choice);
            }
            menu.Items.Add(kindMenu);
            menu.Opened += (_, _) =>
            {
                pin.Header = Lang.T(DesktopKinds.IsPinned(path) ? "شيله من المثبتة" : "ثبّته فوق");
                string now = DesktopKinds.Of(path);
                foreach (var c in kindMenu.Items.OfType<MenuItem>()) c.IsChecked = (string)c.Tag == now;
            };

            menu.Items.Add(new Separator());
            menu.Items.Add(Item("قص", () => ToClipboard(path, cut: true)));
            menu.Items.Add(Item("انسخ", () => ToClipboard(path, cut: false)));
            menu.Items.Add(Item("انسخ المسار", () => { try { Clipboard.SetText(path); } catch { } }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("غيّر الاسم", () => StartRename(path, stack, name)));
            menu.Items.Add(Item("احذف", () => Delete(path)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("الخصائص", () => Properties(path)));
            return menu;
        }

        /// <summary>Copy or cut, like Explorer: pasting it in a folder copies (or moves) the file.</summary>
        private static void ToClipboard(string path, bool cut)
        {
            try
            {
                var data = new DataObject();
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 /* move */ : 5 /* copy | link */)));
                Clipboard.SetDataObject(data, true);
            }
            catch { }
        }

        /// <summary>To the Recycle Bin (it can come back from there).</summary>
        private void Delete(string path)
        {
            try { ShellOps.RecycleFiles(new System.Windows.Interop.WindowInteropHelper(this).Handle, new[] { path }); }
            catch { }
        }

        private static void Properties(string path)
        {
            try { SHObjectProperties(IntPtr.Zero, 0x2 /* SHOP_FILEPATH */, path, null); } catch { }
        }

        /// <summary>The name turns into a box right on the tile: Enter (or clicking away) renames,
        /// Escape leaves it. Like Explorer, only the name is selected, not its extension.</summary>
        private void StartRename(string path, StackPanel stack, TextBlock name)
        {
            bool isDir = Directory.Exists(path);
            string shown = DesktopCorner.DisplayName(path);
            string hiddenExt = shown == Path.GetFileName(path) ? "" : Path.GetExtension(path);   // .lnk / .url stay hidden
            var box = new TextBox
            {
                Text = shown, FontSize = 12, Foreground = _fg, CaretBrush = _fg, Background = _field, SelectionBrush = _accent,
                BorderBrush = _accent, BorderThickness = new Thickness(1), Padding = new Thickness(2),
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxHeight = 52,
                Margin = name.Margin, FlowDirection = FlowDirection.LeftToRight,
            };
            int at = stack.Children.IndexOf(name);
            if (at < 0) return;
            name.Visibility = Visibility.Collapsed;
            stack.Children.Insert(at + 1, box);

            bool done = false;
            void Finish(bool keep)
            {
                if (done) return;
                done = true;
                stack.Children.Remove(box);
                name.Visibility = Visibility.Visible;
                string typed = box.Text.Trim();
                if (!keep || typed.Length == 0 || typed == shown) return;
                if (typed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    MessageBox.Show(Lang.T("الاسم فيه حروف ما تنفع:") + @" \ / : * ? "" < > |", "Wibn", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                string target = Path.Combine(Path.GetDirectoryName(path) ?? "", typed + hiddenExt);
                try
                {
                    if (isDir) Directory.Move(path, target); else File.Move(path, target);
                    name.Text = DesktopCorner.DisplayName(target);   // the watcher brings the new tile in a moment
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Lang.T("ما قدرت أغيّر الاسم:") + Environment.NewLine + ex.Message, "Wibn", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
                else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }   // not the panel's Escape
            };
            box.LostKeyboardFocus += (_, _) => Finish(true);
            box.MouseLeftButtonDown += (_, e) => e.Handled = true;   // not a drag of the tile
            box.Loaded += (_, _) =>
            {
                box.Focus();
                int len = isDir || hiddenExt.Length > 0 || Path.GetExtension(shown).Length == 0 ? shown.Length : shown.Length - Path.GetExtension(shown).Length;
                box.Select(0, len);
            };
        }

        private void Open(string path)
        {
            try
            {
                ShellLauncher.Open(path, null, File.Exists(path) ? Path.GetDirectoryName(path) ?? "" : path);
                if (!_pinned) HideIt();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }

        private static void Reveal(string path)
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
        }

        // ---- Pieces ---------------------------------------------------------------------------------

        private TextBlock Glyph(string glyph, double size = 12) => new()
        {
            Text = glyph, FontFamily = IconFont, FontSize = size, Foreground = _fg,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        private Border IconButton(UIElement content, string tip)
        {
            var b = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent,
                Child = content, Cursor = Cursors.Hand, Margin = new Thickness(4, 0, 0, 0),
            };
            if (tip.Length > 0) b.ToolTip = tip;
            b.MouseEnter += (_, _) => { if (b.Background == Brushes.Transparent) b.Background = _hover; };
            b.MouseLeave += (_, _) => { if (b.Background == _hover) b.Background = Brushes.Transparent; };
            b.MouseLeftButtonDown += (_, e) => e.Handled = true;   // not a drag of the window
            return b;
        }

        private static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
        {
            for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is T) return true;
            return false;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHObjectProperties(IntPtr hwnd, uint type, string name, string? page);
    }

    /// <summary>
    /// Hears every mouse button going down anywhere (a mouse hook on its own thread) and
    /// tells the UI thread which window it went down on.
    /// </summary>
    internal sealed class OutsideClickWatcher
    {
        public event Action<IntPtr>? Clicked;

        private Thread? _thread;
        private uint _threadId;
        private HookProc? _proc;   // kept alive (the hook calls it)

        public void Start()
        {
            if (_thread != null) return;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                _proc = Proc;
                IntPtr hook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _proc, GetModuleHandle(null), 0);
                ready.Set();
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
                if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            }) { IsBackground = true, Name = "Wibn outside clicks" };
            _thread.Start();
            ready.Wait(1000);
        }

        public void Stop()
        {
            if (_thread == null) return;
            PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            _thread = null;
        }

        private IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            int msg = (int)wParam;
            if (code >= 0 && msg is 0x0201 /* left */ or 0x0204 /* right */ or 0x0207 /* middle */ or 0x020B /* side */)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                IntPtr hwnd = WindowFromPoint(info.pt);
                Application.Current?.Dispatcher.BeginInvoke(() => Clicked?.Invoke(hwnd));
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }

        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    }
}
