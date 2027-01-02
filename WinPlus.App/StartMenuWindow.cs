using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WinPlus
{
    /// <summary>
    /// The Start menu's window: search on top (type right away), the pinned apps, every app from A to Z
    /// (a letter opens the letters to jump to), and the user with the power buttons at the bottom.
    /// In the widgets' liquid glass and color. Made once and hidden, so it opens at once.
    /// </summary>
    internal sealed class StartMenuWindow : Window
    {
        private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        private static readonly Brush PlainBack = new SolidColorBrush(Color.FromArgb(0xEC, 0x1E, 0x1F, 0x22));
        private static readonly Brush PlainEdge = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        // With the glass: the same edge as the taskbar's (its thin line, StylePiece), so both glasses look alike. The
        // rim's shine is full too (it was a fifth of the taskbar's), and the light under the mouse as small as on the
        // taskbar: there it's worked out from the bar's thickness, which always comes to its smallest, 30.
        private static readonly Brush GlassEdge = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        private const int Columns = 6;
        private const int PinRows = 3;

        private readonly SolidColorBrush _fg = new(Color.FromRgb(0xF2, 0xF3, 0xF5));
        private readonly SolidColorBrush _muted = new(Color.FromRgb(0xA0, 0xA3, 0xAA));
        private readonly SolidColorBrush _hover = new(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _pressed = new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _field = new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _line = new(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _sheet = new(Color.FromArgb(0xF4, 0x26, 0x27, 0x2B));

        private readonly Grid _host;
        private readonly Border _card;
        private readonly Border _powerButton;
        private PowerTray? _powerTray;   // the power button, opened
        private readonly TranslateTransform _slide = new();
        private readonly TextBox _search;
        private readonly TextBlock _placeholder;
        private readonly Grid _body;
        private readonly DockPanel _home;
        private readonly WrapPanel _pins = new();
        private readonly ScrollViewer _pinScroll;
        private readonly TextBlock _pinsEmpty;
        private readonly StackPanel _all = new();
        private readonly ScrollViewer _allScroll;
        private readonly TextBlock _allCount;
        private readonly StackPanel _results = new();
        private readonly ScrollViewer _resultScroll;
        private readonly Dictionary<string, Border> _letterHeads = new();
        private readonly Image _userPic;
        private readonly TextBlock _userName;
        private Grid? _letters;
        private readonly OutsideClickWatcher _outside = new();
        private bool _waitingForGlass, _open, _closing, _closedForReal;
        private DateTime _closedAt = DateTime.MinValue;
        private readonly System.Windows.Threading.DispatcherTimer _revealFallback = new() { Interval = TimeSpan.FromMilliseconds(250) };
        // While open: it keeps next to the bars, so a bar that comes up (slides in) pushes it up with it, never over it.
        private readonly System.Windows.Threading.DispatcherTimer _follow = new(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        private System.Windows.Forms.Screen? _screen;   // the screen it opened on (it stays there)
        private readonly List<(Border Row, string Path)> _resultRows = new();
        private int _selected = -1;
        private double _pinWidth = 96;

        public bool IsOpen => _open;
        /// <summary>Closed a moment ago by a click outside: that click was on a Start button, which shouldn't open it again.</summary>
        public bool JustClosed => (DateTime.Now - _closedAt).TotalMilliseconds < 350;

        public StartMenuWindow()
        {
            Title = Lang.T("قائمة ابدأ");
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 640;
            Height = 720;
            FontFamily = UiLook.Font();
            Foreground = _fg;

            // ---- Search
            _search = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _fg, CaretBrush = _fg,
                FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
            };
            _placeholder = new TextBlock { Text = Lang.T("اكتب اسم البرنامج…"), Foreground = _muted, FontSize = 15, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _search.TextChanged += (_, _) => { _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Search(); };
            var searchRow = new DockPanel();
            var lens = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 15, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(lens, Dock.Left);
            searchRow.Children.Add(lens);
            searchRow.Children.Add(new Grid { Children = { _placeholder, _search } });
            var searchBox = new Border
            {
                Height = 42, CornerRadius = new CornerRadius(21), Padding = new Thickness(16, 0, 16, 0), Background = _field,
                Margin = new Thickness(22, 22, 22, 14), Child = searchRow, BorderBrush = _line, BorderThickness = new Thickness(1),
            };
            searchBox.MouseLeftButtonDown += (_, _) => _search.Focus();

            // ---- Pinned
            var pinsTitle = SectionTitle(Lang.T("المثبتة"));
            _pinsEmpty = new TextBlock
            {
                Text = Lang.T("ما فيه شي مثبّت. كليك يمين على أي برنامج تحت ← ثبّت في ابدأ"), Foreground = _muted, FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(26, 6, 26, 10), Visibility = Visibility.Collapsed,
            };
            _pinScroll = new ScrollViewer
            {
                Content = _pins, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, Margin = new Thickness(14, 0, 14, 0),
            };
            SmoothScroll.Attach(_pinScroll);
            _pinScroll.SizeChanged += (_, _) => FitPins();
            // A scrollbar coming or going (more than three rows) changes the room for the tiles.
            _pinScroll.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0) FitPins(); };
            var pinsPart = new StackPanel();
            pinsPart.Children.Add(pinsTitle);
            pinsPart.Children.Add(_pinsEmpty);
            pinsPart.Children.Add(_pinScroll);

            // ---- All apps
            _allCount = new TextBlock { FontSize = 12, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 2, 0, 0) };
            var allTitle = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(26, 14, 26, 6) };
            allTitle.Children.Add(new TextBlock { Text = Lang.T("كل البرامج"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _fg });
            allTitle.Children.Add(_allCount);
            var divider = new Border { Height = 1, Background = _line, Margin = new Thickness(22, 10, 22, 0) };
            _allScroll = new ScrollViewer
            {
                Content = _all, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, Margin = new Thickness(14, 0, 14, 6),
            };
            SmoothScroll.Attach(_allScroll);
            _home = new DockPanel();
            DockPanel.SetDock(pinsPart, Dock.Top);
            DockPanel.SetDock(divider, Dock.Top);
            DockPanel.SetDock(allTitle, Dock.Top);
            _home.Children.Add(pinsPart);
            _home.Children.Add(divider);
            _home.Children.Add(allTitle);
            _home.Children.Add(_allScroll);

            // ---- Search results (instead of the above while typing)
            _resultScroll = new ScrollViewer
            {
                Content = _results, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, Margin = new Thickness(14, 0, 14, 6), Visibility = Visibility.Collapsed,
            };
            SmoothScroll.Attach(_resultScroll);
            _body = new Grid();
            _body.Children.Add(_home);
            _body.Children.Add(_resultScroll);

            // ---- The user and the power buttons
            _userPic = new Image { Width = 30, Height = 30, Stretch = Stretch.UniformToFill, Clip = new EllipseGeometry(new Point(15, 15), 15, 15) };
            var userGlyph = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 15, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var picFrame = new Grid { Width = 30, Height = 30 };
            picFrame.Children.Add(new Ellipse { Fill = _field });
            picFrame.Children.Add(userGlyph);
            picFrame.Children.Add(_userPic);
            _userName = new TextBlock { FontSize = 13, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 };
            var userStack = new StackPanel { Orientation = Orientation.Horizontal };
            userStack.Children.Add(picFrame);
            userStack.Children.Add(_userName);
            var user = Hoverable(userStack, new Thickness(8, 5, 12, 5), 19);
            user.ToolTip = Lang.T("الحساب");
            user.MouseLeftButtonUp += (_, e) => { e.Handled = true; UserMenu(); };

            var power = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            power.Children.Add(FooterButton("", Lang.T("مستكشف الملفات"), () => Run(() => StartMenu.Launch(@"shell:AppsFolder\Microsoft.Windows.Explorer"))));
            power.Children.Add(FooterButton("", Lang.T("إعدادات ويندوز"), () => Run(() => StartMenu.Launch("ms-settings:"))));
            power.Children.Add(new Border { Width = 1, Height = 20, Background = _line, Margin = new Thickness(6, 0, 6, 0) });
            power.Children.Add(FooterButton("", Lang.T("قفل"), () => Run(StartMenu.Lock)));
            _powerButton = FooterButton("", Lang.T("خيارات التشغيل"), OpenPower);
            power.Children.Add(_powerButton);
            var footer = new DockPanel { Margin = new Thickness(18, 10, 18, 12) };
            DockPanel.SetDock(power, Dock.Right);
            footer.Children.Add(power);
            footer.Children.Add(user);
            var footerBar = new Border { Background = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00)), BorderBrush = _line, BorderThickness = new Thickness(0, 1, 0, 0), Child = footer, CornerRadius = new CornerRadius(0, 0, 16, 16) };

            var root = new DockPanel();
            DockPanel.SetDock(searchBox, Dock.Top);
            DockPanel.SetDock(footerBar, Dock.Bottom);
            root.Children.Add(searchBox);
            root.Children.Add(footerBar);
            root.Children.Add(_body);

            _card = new Border
            {
                CornerRadius = new CornerRadius(16), Background = PlainBack, BorderBrush = PlainEdge, BorderThickness = new Thickness(1),
                Margin = new Thickness(4), Child = root, FlowDirection = Lang.Flow, RenderTransform = _slide,
            };
            _host = new Grid { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Transparent };
            _host.Children.Add(_card);
            EdgeLight.Attach(_card, 16);   // its edge lights up around the mouse
            Content = _host;
            // Windows' blur behind the card, as behind the widgets, the taskbar and the island (if it's on).
            var backdrop = Backdrop.For(this, () => new[] { Backdrop.Box(_card, 16) });
            backdrop?.Watch(_slide);       // following its slide
            backdrop?.FadeWith(_card);     // and its fade: the blur and the menu come (and go) together

            // Right-click on an empty spot: its settings.
            _card.MouseRightButtonUp += (_, e) =>
            {
                if (e.Handled) return;
                e.Handled = true;
                var cm = new ContextMenu();
                cm.Items.Add(Item("", Lang.T("إعدادات قائمة ابدأ"), () => Run(() => (Application.Current as WinPlus.App)?.ShowPage("startmenu"))));
                GlassMenu.OpenMenu(cm);
            };

            PreviewKeyDown += OnKey;
                        // Another window took the keyboard: closed. Checked once opening is over: while it opens,
                        // Windows may take the focus back for a moment before the menu gets it (the first time, it
                        // closed itself as it opened, then showed while Wibn counted it closed).
                        Deactivated += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                        {
                            if (!_open || IsActive || GetForegroundWindow() == new WindowInteropHelper(this).Handle) return;
                            _closedAt = DateTime.Now;
                            HideIt("it lost the keyboard");
                        }));
            _outside.Clicked += OnClickSomewhere;
            _revealFallback.Tick += (_, _) => Reveal();
            _follow.Tick += (_, _) => { if (_open) Place(); else _follow.Stop(); };
                        Closed += (_, _) => { _outside.Stop(); _follow.Stop(); _revealFallback.Stop(); StartMenu.AppsChanged -= Rebuild; };
            Closing += (_, e) => { if (!_closedForReal) { e.Cancel = true; HideIt("closed"); } };
            StartMenu.AppsChanged += Rebuild;
            Rebuild();
        }

        public void CloseForReal()
        {
            _closedForReal = true;
            Close();
        }

        // ---- Open / close --------------------------------------------------------------------------------

        public void Open()
        {
            _open = true;
            _closing = false;
            PerfProbe.Start("start open");
            AppActions.WarmUp();   // the Start menu's shortcuts, read before a right-click needs them
            _search.Text = "";
            CloseLetters();
            _allScroll.ScrollToTop();
            _pinScroll.ScrollToTop();
            _userName.Text = StartMenu.UserName();
            _userPic.Source ??= StartMenu.UserPicture();
            StartMenu.RefreshApps();   // something installed since: it shows in a moment
            FillPins();

            _card.Opacity = 0;
            _screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            Show();
            Place();
            _follow.Start();
            var hwnd = new WindowInteropHelper(this).Handle;
            // On top of the "always on top" windows too, every time it opens. Showing a hidden window doesn't move it:
            // it came back where it was, under a full-screen game (always on top itself) that came up after it, so
            // only the taskbar (which raises itself) showed over the game, and the menu stayed hidden behind it.
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 /* NOSIZE | NOMOVE */);
            Activate();
            if (GetForegroundWindow() != hwnd) ShellApps.Activate(hwnd);   // Windows lets only the last input's app come forward
            _search.Focus();
            Keyboard.Focus(_search);
            _outside.Start();

            UpdateLayout();
            ShowPlain();
            Reveal();
            TaskbarHost.OnWibnStart(true);   // Wibn's taskbar shows with it, even over a maximized window
            // TEMPORARY (the menu sometimes doesn't show while Wibn counts it open): where it is and whether it came in front.
            var fg = GetForegroundWindow();
            TaskbarDiag.Log($"Wibn's Start menu shown: at {Left:0},{Top:0} {ActualWidth:0}x{ActualHeight:0}, visible {IsVisible}, in front {(fg == hwnd ? "yes" : "no: " + ClassOf(fg))}");
        }

        /// <summary>Next to Windows' taskbar on the screen the mouse is on, in the middle.</summary>
        private void Place()
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var screen = _screen ?? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            var whole = screen.Bounds;
            var free = screen.WorkingArea;
            // Wibn's taskbars that don't keep their part of the screen still cover it: the menu goes above them.
            var (barTop, barBottom) = TaskbarHost.UncountedEdges(whole);
            free = System.Drawing.Rectangle.FromLTRB(free.Left, Math.Max(free.Top, whole.Top + barTop), free.Right, Math.Min(free.Bottom, whole.Bottom - barBottom));
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            double x = free.X / sx, y = free.Y / sy, w = free.Width / sx, h = free.Height / sy;
            double width = Math.Min(640, w - 24), height = Math.Min(720, h - 24);
            double left = x + (w - width) / 2;
            // Next to the bar: under it when it's at the top, above it otherwise.
            bool barOnTop = free.Top - whole.Top > whole.Bottom - free.Bottom;
            double top = barOnTop ? y + 10 : y + h - height - 10;
            // Only what changed (it's called again and again while open, see _follow).
            if (Math.Abs(Width - width) > 0.5) Width = width;
            if (Math.Abs(Height - height) > 0.5) Height = height;
            if (Math.Abs(Left - left) > 0.5) Left = left;
            if (Math.Abs(Top - top) > 0.5) Top = top;
        }

        private void Reveal()
        {
            _waitingForGlass = false;
            _revealFallback.Stop();
            RevealNow();
        }

        private void RevealNow()
        {
            var d = AnimSettings.Open;
            PerfProbe.Note($"menu reveal ({d.TotalMilliseconds} ms)");
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, d) { EasingFunction = ease });
        }

        public void HideIt(string why = "")
        {
            if (!_open && !IsVisible) return;
            TaskbarDiag.Log($"Wibn's Start menu closes: {why} (it was {(_open ? "open" : "closing")}, visible {IsVisible})");
            _open = false;
            TaskbarHost.OnWibnStart(false);
            _follow.Stop();
            ClosePower();
            _outside.Stop();
            _revealFallback.Stop();
            _waitingForGlass = false;
            if (_closing) return;
            _closing = true;
            var d = AnimSettings.Close;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (!_closing) return;   // opened again meanwhile
                _closing = false;
                Hide();
            };
            _card.BeginAnimation(OpacityProperty, fade);
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, d) { EasingFunction = ease });
        }

        /// <summary>Closes it, then does what was picked (an app opens over a closed menu, not behind it).</summary>
        private void Run(Action what)
        {
            HideIt("something in it was picked");
            try { what(); }
            catch (Exception ex) { CrashLog.Write("start menu", ex); }
        }

        private void OnClickSomewhere(IntPtr hwnd)
        {
            if (!_open) return;
            IntPtr top = GetAncestor(hwnd, 2 /* GA_ROOT */);
            var source = top == IntPtr.Zero ? null : HwndSource.FromHwnd(top);
            if (source != null)
            {
                if (source.RootVisual is Window w) { if (w == this || w is GlassMenu or PowerTray) return; }
                else return;   // its own tooltips and popups
            }
            _closedAt = DateTime.Now;
            HideIt($"a click outside it ({ClassOf(top)})");
        }

        private static string ClassOf(IntPtr hwnd)
        {
            var sb = new System.Text.StringBuilder(64);
            return hwnd != IntPtr.Zero && GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "?";
        }

        // ---- Keys --------------------------------------------------------------------------------------

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_powerTray != null) ClosePower();
                else if (_letters != null) CloseLetters();
                else if (_search.Text.Length > 0) _search.Text = "";
                else HideIt("Esc");
                return;
            }
            if (_search.Text.Length == 0) return;
            if (e.Key is Key.Down or Key.Up && _resultRows.Count > 0)
            {
                e.Handled = true;
                Select(Math.Clamp(_selected + (e.Key == Key.Down ? 1 : -1), 0, _resultRows.Count - 1));
            }
            else if (e.Key == Key.Enter && _selected >= 0 && _selected < _resultRows.Count)
            {
                e.Handled = true;
                string path = _resultRows[_selected].Path;
                Run(() => StartMenu.Launch(path));
            }
        }

        private void Select(int index)
        {
            for (int i = 0; i < _resultRows.Count; i++)
                _resultRows[i].Row.Background = i == index ? _pressed : Brushes.Transparent;
            _selected = index;
            if (index >= 0) _resultRows[index].Row.BringIntoView();
        }

        // ---- Pinned --------------------------------------------------------------------------------------

        private void FillPins()
        {
            var byPath = StartMenu.Apps.GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            _pins.Children.Clear();
            foreach (var path in StartMenu.Pins)
                if (byPath.TryGetValue(path, out var app)) _pins.Children.Add(PinTile(app));
            _pinsEmpty.Visibility = _pins.Children.Count == 0 && StartMenu.Apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FitPins();
        }

        /// <summary>
        /// Six to a row; three rows show, more scroll. The room is what's left beside the scrollbar (it shows with more
        /// than three rows): measured on the whole width, six didn't fit once it came, so five went to a row and a
        /// tile's width stayed empty at the side.
        /// </summary>
        private void FitPins()
        {
            double room = _pinScroll.ViewportWidth > 0 ? _pinScroll.ViewportWidth : _pinScroll.ActualWidth;
            if (room < 100) room = Width - 8 - 28;
            _pinWidth = Math.Floor(room / Columns);
            _pins.ItemWidth = _pinWidth;
            _pinScroll.MaxHeight = PinRows * (PinHeight + 4);   // a tile and its margin
        }

        // A pin: 10 above, the icon (34), 7, two lines of its name (2 × 16), 6 below. It was 84 high, so a name's
        // second line had only 11 of its 16: cut across the middle, with no "…" (the box cut it, not the text).
        private const double PinHeight = 92;

        private Border PinTile(StartMenu.App app)
        {
            var image = new Image { Width = 34, Height = 34, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            StartMenu.Icon(app.Path, img => image.Source = img);
            var name = new TextBlock
            {
                Text = app.Name, FontSize = 12, Foreground = _fg, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxHeight = 32, Margin = new Thickness(0, 7, 0, 0),   // two lines at most, then "…"
            };
            var stack = new StackPanel();
            stack.Children.Add(image);
            stack.Children.Add(name);
            var tile = Hoverable(stack, new Thickness(4, 10, 4, 6), 10);
            tile.Height = PinHeight;
            tile.Margin = new Thickness(2);
            tile.ToolTip = app.Name;
            Grow(tile, image);
            tile.MouseLeftButtonUp += (_, e) => { e.Handled = true; Run(() => StartMenu.Launch(app.Path)); };
            tile.MouseRightButtonUp += (_, e) => { e.Handled = true; AppMenu(app, pinned: true); };
            return tile;
        }

        // ---- All apps ------------------------------------------------------------------------------------

        /// <summary>The apps changed (or first read): the A to Z list again, and the pins.</summary>
        private void Rebuild()
        {
            _all.Children.Clear();
            _letterHeads.Clear();
            string? last = null;
            foreach (var app in StartMenu.Apps.OrderBy(a => Rank(Letter(a.Name))).ThenBy(a => Letter(a.Name), StringComparer.Ordinal)
                                                 .ThenBy(a => a.Name, StringComparer.InvariantCultureIgnoreCase))
            {
                string letter = Letter(app.Name);
                if (letter != last)
                {
                    last = letter;
                    var head = LetterHead(letter);
                    _letterHeads[letter] = head;
                    _all.Children.Add(head);
                }
                _all.Children.Add(AppRow(app));
            }
            _allCount.Text = StartMenu.Apps.Count > 0 ? StartMenu.Apps.Count.ToString() : "";
            if (StartMenu.Apps.Count == 0)
                _all.Children.Add(new TextBlock { Text = Lang.T("جاري قراءة البرامج…"), Foreground = _muted, FontSize = 12.5, Margin = new Thickness(12, 6, 12, 6) });
            FillPins();
            if (_search.Text.Length > 0) Search();
        }

        /// <summary>The letter an app is listed under (#: a number or a sign first).</summary>
        private static string Letter(string name)
        {
            char c = name.FirstOrDefault(ch => !char.IsWhiteSpace(ch));
            if (char.IsDigit(c) || !char.IsLetter(c)) return "#";
            c = c switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ة' => 'ه', 'ى' => 'ي', _ => c };
            return char.ToUpperInvariant(c).ToString();
        }

        private static int Rank(string letter) => letter == "#" ? 0 : letter[0] < 0x250 ? 1 : letter[0] is >= '؀' and <= 'ۿ' ? 2 : 3;

        private Border LetterHead(string letter)
        {
            var text = new TextBlock { Text = letter, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var head = Hoverable(text, new Thickness(0), 8);
            head.Width = 32;
            head.Height = 28;
            head.HorizontalAlignment = HorizontalAlignment.Left;
            head.Margin = new Thickness(6, 8, 0, 2);
            head.ToolTip = Lang.T("اختر حرف وتنتقل له");
            head.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowLetters(); };
            return head;
        }

        private Border AppRow(StartMenu.App app, Action? onSelect = null)
        {
            var image = new Image { Width = 26, Height = 26, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            StartMenu.Icon(app.Path, img => image.Source = img);
            var dock = new DockPanel();
            DockPanel.SetDock(image, Dock.Left);
            dock.Children.Add(image);
            dock.Children.Add(new TextBlock { Text = app.Name, FontSize = 13.5, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var row = Hoverable(dock, new Thickness(10, 6, 10, 6), 8);
            row.Margin = new Thickness(0, 1, 0, 1);
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Run(() => StartMenu.Launch(app.Path)); };
            row.MouseRightButtonUp += (_, e) => { e.Handled = true; AppMenu(app, StartMenu.IsPinned(app.Path)); };
            return row;
        }

        // ---- Jumping to a letter -------------------------------------------------------------------------

        private void ShowLetters()
        {
            if (_letters != null) return;
            var grid = new UniformGrid { Columns = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var all = new List<string> { "#" };
            all.AddRange(Enumerable.Range('A', 26).Select(c => ((char)c).ToString()));
            all.AddRange("ابتثجحخدذرزسشصضطظعغفقكلمنهوي".Select(c => c.ToString()));
            all.AddRange(_letterHeads.Keys.Where(k => !all.Contains(k)));
            foreach (var letter in all)
            {
                bool has = _letterHeads.ContainsKey(letter);
                var text = new TextBlock { Text = letter, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var cell = has ? Hoverable(text, new Thickness(0), 8) : new Border { Child = text, Opacity = 0.3 };
                cell.Width = 46;
                cell.Height = 42;
                cell.Margin = new Thickness(2);
                if (has)
                {
                    string l = letter;
                    cell.MouseLeftButtonUp += (_, e) => { e.Handled = true; JumpTo(l); };
                }
                grid.Children.Add(cell);
            }
            var dim = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)) };
            var sheet = new Border
            {
                Background = _sheet, CornerRadius = new CornerRadius(14), Padding = new Thickness(14), BorderBrush = PlainEdge, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = new ScrollViewer
                {
                    Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(200, _body.ActualHeight - 40), Focusable = false,
                },
            };
            sheet.MouseLeftButtonUp += (_, e) => e.Handled = true;
            dim.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseLetters(); };
            dim.Children.Add(sheet);
            _letters = dim;
            _body.Children.Add(dim);
            dim.Opacity = 0;
            dim.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        }

        private void CloseLetters()
        {
            if (_letters == null) return;
            _body.Children.Remove(_letters);
            _letters = null;
        }

        private void JumpTo(string letter)
        {
            CloseLetters();
            if (!_letterHeads.TryGetValue(letter, out var head)) return;
            _all.UpdateLayout();
            double y = head.TranslatePoint(new Point(0, 0), _all).Y;
            _allScroll.ScrollToVerticalOffset(Math.Max(0, y - 4));
        }

        // ---- Search -------------------------------------------------------------------------------------

        private void Search()
        {
            string q = _search.Text.Trim();
            bool searching = q.Length > 0;
            _home.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
            _resultScroll.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
            if (searching) CloseLetters();
            _results.Children.Clear();
            _resultRows.Clear();
            _selected = -1;
            if (!searching) return;

            // Starts with it first, then a word that starts with it, then anywhere in the name.
            var found = StartMenu.Apps
                .Select(a => (App: a, Score: Score(a.Name, q)))
                .Where(x => x.Score >= 0)
                .OrderBy(x => x.Score).ThenBy(x => x.App.Name.Length).ThenBy(x => x.App.Name, StringComparer.InvariantCultureIgnoreCase)
                .Take(40).Select(x => x.App).ToList();

            if (found.Count > 0)
            {
                _results.Children.Add(SectionTitle(Lang.T("البرامج"), new Thickness(12, 0, 12, 6)));
                foreach (var app in found)
                {
                    var row = AppRow(app);
                    _results.Children.Add(row);
                    _resultRows.Add((row, app.Path));
                }
            }
            else
            {
                _results.Children.Add(new TextBlock { Text = Lang.T("ما فيه برنامج بهالاسم"), Foreground = _muted, FontSize = 13, Margin = new Thickness(12, 4, 12, 10) });
            }

            // Not an app: look for it in the files.
            var filesText = new DockPanel();
            var glyph = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 18, Foreground = _fg, Width = 26, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(glyph, Dock.Left);
            filesText.Children.Add(glyph);
            filesText.Children.Add(new TextBlock { Text = Lang.F("دوّر على \"{0}\" في الملفات", q), FontSize = 13.5, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var files = Hoverable(filesText, new Thickness(10, 8, 10, 8), 8);
            files.Margin = new Thickness(0, 8, 0, 0);
            string query = q;
            files.MouseLeftButtonUp += (_, e) => { e.Handled = true; Run(() => StartMenu.Launch("search-ms:query=" + Uri.EscapeDataString(query))); };
            _results.Children.Add(files);
            _resultRows.Add((files, "search-ms:query=" + Uri.EscapeDataString(q)));
            Select(0);
            _resultScroll.ScrollToTop();
        }

        private static int Score(string name, string q)
        {
            if (name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 0;
            int i = name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) return -1;
            return i > 0 && !char.IsLetterOrDigit(name[i - 1]) ? 1 : 2;
        }

        // ---- Menus ---------------------------------------------------------------------------------------

        private void AppMenu(StartMenu.App app, bool pinned)
        {
            var cm = new ContextMenu();
            var found = AppActions.Resolve(app.Path);
            List<AppActions.Recent> recent = new();
            try { recent = AppActions.RecentFiles(AppActions.IdsOf(found).ToList()); } catch (Exception ex) { CrashLog.Write("start menu recent", ex); }
            if (AppActions.RecentMenu(recent, found.Exe, () => HideIt("a recent file was picked")) is { } sub)
            {
                cm.Items.Add(sub);
                cm.Items.Add(new Separator());
            }
            // Like Windows 11's: moving it among the pins, then pin / unpin, then what it runs and where it is,
            // the taskbar, and removing it.
            if (pinned)
            {
                int at = StartMenu.Pins.FindIndex(p => string.Equals(p, app.Path, StringComparison.OrdinalIgnoreCase));
                int count = StartMenu.Pins.Count;
                if (at > 0)
                {
                    cm.Items.Add(Item("\uE74A", Lang.T("انقله للأول"), () => { StartMenu.MovePin(app.Path, 0); FillPins(); }));
                    cm.Items.Add(Item("\uE72B", Lang.T("حرّكه لليسار"), () => { StartMenu.MovePin(app.Path, at - 1); FillPins(); }));
                }
                if (at >= 0 && at < count - 1)
                    cm.Items.Add(Item("\uE72A", Lang.T("حرّكه لليمين"), () => { StartMenu.MovePin(app.Path, at + 1); FillPins(); }));
                cm.Items.Add(Item("\uE77A", Lang.T("شيل من ابدأ"), () => { StartMenu.Unpin(app.Path); FillPins(); }));
            }
            else cm.Items.Add(Item("\uE718", Lang.T("ثبّت في ابدأ"), () => { StartMenu.Pin(app.Path); FillPins(); }));
            cm.Items.Add(new Separator());
            string? shortcutOrProgram = found.Lnk ?? found.Exe;
            if (StartMenu.IsDesktopApp(app.Path) || shortcutOrProgram != null)
                cm.Items.Add(Item("\uE7EF", Lang.T("شغّل كمسؤول"), () => Run(() => { if (shortcutOrProgram != null) AppActions.RunAsAdmin(shortcutOrProgram); else StartMenu.LaunchAsAdmin(app.Path); })));
            // Like Windows: its shortcut in the Start menu's folder, or the program itself when it has none.
            if (shortcutOrProgram != null)
                cm.Items.Add(Item("\uE838", Lang.T("افتح مكان الملف"), () => Run(() => AppActions.OpenLocation(shortcutOrProgram))));
            if (shortcutOrProgram != null)
                cm.Items.Add(Item("\uE946", Lang.T("الخصائص"), () => Run(() => AppActions.Properties(shortcutOrProgram))));
            // Wibn's taskbar (when it's on): pinned there or not.
            if (TaskbarSettings.Enabled)
            {
                cm.Items.Add(new Separator());
                string forBar = shortcutOrProgram ?? app.Path;
                if (TaskbarApps.IsPinnedFile(forBar))
                    cm.Items.Add(Item("\uE77A", Lang.T("شيل من التاسك بار"), () => TaskbarApps.UnpinFile(forBar)));
                else
                    cm.Items.Add(Item("\uE718", Lang.T("ثبّت في التاسك بار"), () => TaskbarApps.PinFile(forBar)));
            }
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("\uE74D", Lang.T("احذف البرنامج…"), () => Run(() => (Application.Current as WinPlus.App)?.ShowPage("uninstall"))));
            GlassMenu.OpenMenu(cm);
        }

        /// <summary>
        /// The power button opens upward into a small glass column, one piece with it: sleep, restart and
        /// shut down on top, and the button itself turns into an arrow that puts it away.
        /// </summary>
        private void OpenPower()
        {
            if (_powerTray != null) { ClosePower(); return; }
            try
            {
                var a = _powerButton.PointToScreen(new Point(0, 0));
                var b = _powerButton.PointToScreen(new Point(_powerButton.ActualWidth, _powerButton.ActualHeight));
                var tray = new PowerTray(this, _powerButton.ActualWidth, _powerButton.ActualHeight, new (string, string, Action)[]
                {
                    ("", Lang.T("سكون"), () => Run(StartMenu.Sleep)),
                    ("", Lang.T("إعادة تشغيل"), () => Run(StartMenu.Restart)),
                    ("", Lang.T("إيقاف التشغيل"), () => Run(StartMenu.PowerOff)),
                });
                tray.ClosedByUser += () => { if (_powerTray == tray) _powerTray = null; };
                _powerTray = tray;
                tray.ShowOver(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            }
            catch (Exception ex) { _powerTray = null; CrashLog.Write("start menu power", ex); }
        }

        private void ClosePower()
        {
            var tray = _powerTray;
            _powerTray = null;
            tray?.CloseIt();
        }

        private void UserMenu()
        {
            var cm = new ContextMenu();
            cm.Items.Add(Item("", Lang.T("إعدادات الحساب"), () => Run(() => StartMenu.Launch("ms-settings:yourinfo"))));
            cm.Items.Add(Item("", Lang.T("قفل"), () => Run(StartMenu.Lock)));
            cm.Items.Add(Item("", Lang.T("تسجيل الخروج"), () => Run(StartMenu.SignOut)));
            GlassMenu.OpenMenu(cm);
        }

        private static MenuItem Item(string glyph, string text, Action click)
        {
            var mi = new MenuItem { Header = text, Icon = new TextBlock { Text = glyph, FontFamily = IconFont } };
            mi.Click += (_, _) => click();
            return mi;
        }

        // ---- Small parts ---------------------------------------------------------------------------------

        private TextBlock SectionTitle(string text, Thickness? margin = null) =>
            new() { Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _fg, Margin = margin ?? new Thickness(26, 0, 26, 8) };

        /// <summary>A rounded spot that lights up under the mouse and darkens while pressed.</summary>
        private Border Hoverable(UIElement child, Thickness padding, double radius)
        {
            var b = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(radius), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            b.MouseEnter += (_, _) => { if (!_resultRows.Any(r => r.Row == b && _resultRows.IndexOf(r) == _selected)) b.Background = _hover; };
            b.MouseLeave += (_, _) => { if (!_resultRows.Any(r => r.Row == b && _resultRows.IndexOf(r) == _selected)) b.Background = Brushes.Transparent; };
            b.MouseLeftButtonDown += (_, e) => { b.Background = _pressed; e.Handled = true; };
            b.MouseLeftButtonUp += (_, _) => { if (b.IsMouseOver) b.Background = _hover; };
            return b;
        }

        /// <summary>The icon grows a little under the mouse.</summary>
        private static void Grow(Border tile, Image image)
        {
            var grow = new ScaleTransform(1, 1);
            image.RenderTransformOrigin = new Point(0.5, 0.5);
            image.RenderTransform = grow;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            void To(double s)
            {
                var a = new DoubleAnimation(s, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
                grow.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                grow.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            tile.MouseEnter += (_, _) => To(1.1);
            tile.MouseLeave += (_, _) => To(1);
        }

        private Border FooterButton(string glyph, string tip, Action click)
        {
            var b = Hoverable(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, new Thickness(0), 8);
            b.Width = 38;
            b.Height = 36;
            b.Margin = new Thickness(2, 0, 2, 0);
            b.ToolTip = tip;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        // ---- Its look --------------------------------------------------------------------------------------

        /// <summary>
        /// The same look as the widgets, the taskbar and the island (the widgets page): matte black with its
        /// see-through amount, or the color chosen there. Shared brushes, so a change there shows here at once.
        /// </summary>
        private void ShowPlain()
        {
            _card.Background = WidgetTheme.Fill;
            _card.BorderBrush = PlainEdge;
            SetLightBehind(WidgetTheme.IsLight);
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
            To(_line, light ? Color.FromArgb(0x1E, 0x00, 0x00, 0x00) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            To(_sheet, light ? Color.FromArgb(0xF4, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xF4, 0x26, 0x27, 0x2B));
        }

        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
