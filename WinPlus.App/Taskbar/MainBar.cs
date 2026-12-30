using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ManagedShell.WindowsTray;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// The main taskbar of one screen: Start, the apps (pinned and open), the icons next to the
    /// clock, and the clock (or the clock as a taskbar of its own beside it).
    ///
    /// Windows style: a flat bar across the screen, the apps in the middle. Mac style: a floating
    /// dock in the middle; drag its left or right side to make it wider or narrower (it grows on
    /// both sides; never narrower than its content).
    /// </summary>
    internal sealed class MainBar : WibnAppBar
    {
        private readonly TaskbarLook _look;
        private readonly NotificationArea? _tray;
        private readonly Grid _root = new();
        // A background (clear) so the whole row takes the mouse, gaps included.
        private readonly StackPanel _apps = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.Transparent };
        private readonly StackPanel _trayIcons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _dock;                 // the bar itself (Mac: the dock)
        private readonly FrameworkElement _dockContent;
        private readonly Border? _clockBar;            // the separate clock taskbar
        private readonly TextBlock _time = new(), _date = new();
        private readonly DispatcherTimer _clockTimer = new();
        private readonly List<AppButton> _buttons = new();
        private Button? _overflowButton;
        private FrameworkElement _start = null!, _right = null!;
        private double _slot;                          // the room per app now (smaller when many apps must fit)
        private readonly List<AppButton> _hidden = new();   // apps that don't fit: in the "more" list
        private Border? _moreButton;
        private Popup? _more;
        private Popup? _overflow;

        public MainBar(IntPtr monitor, NotificationArea? tray)
            : this(monitor, tray, TaskbarLook.Current()) { }

        private MainBar(IntPtr monitor, NotificationArea? tray, TaskbarLook look)
            : base(monitor, ABE_BOTTOM, look.Thickness, look.Headroom)
        {
            _look = look;
            _tray = tray;
            FlowDirection = FlowDirection.LeftToRight;   // the clock on the right, like Windows, in every language
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Content = _root;

            // ---- The parts of the main bar: Start, apps | icons next to the clock, clock
            var start = StartButton();
            _start = start;
            if (!TaskbarSettings.ShowStart) start.Visibility = Visibility.Collapsed;
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            left.Children.Add(start);
            left.Children.Add(_apps);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _right = right;
            var trayArea = TrayArea();
            var clock = Clock();
            bool separateClock = TaskbarSettings.SeparateClock;
            if (!separateClock)
            {
                right.Children.Add(trayArea);
                right.Children.Add(clock);
            }

            var inner = new Grid { Height = look.BarHeight, VerticalAlignment = VerticalAlignment.Bottom };
            if (look.Mac)
            {
                // Dock: Start and the apps in the middle, the icons and clock at its right end.
                left.HorizontalAlignment = HorizontalAlignment.Center;
                left.Margin = new Thickness(10, 0, 10, 0);
                right.HorizontalAlignment = HorizontalAlignment.Right;
                right.Margin = new Thickness(0, 0, 12, 0);
                var row = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);
                row.Children.Add(left);
                inner.Children.Add(row);
            }
            else
            {
                // Windows 11: Start and the apps centered, the icons and clock on the right.
                left.HorizontalAlignment = HorizontalAlignment.Center;
                right.HorizontalAlignment = HorizontalAlignment.Right;
                right.Margin = new Thickness(0, 0, 8, 0);
                inner.Children.Add(left);
                inner.Children.Add(right);
            }
            _dockContent = inner;

            _dock = new Border
            {
                Background = look.Background,
                BorderBrush = look.Border,
                BorderThickness = look.Mac ? new Thickness(1) : new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(look.Corner),
                Height = look.BarHeight,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, look.Gap),
                Child = inner,
            };

            if (look.Mac)
            {
                _dock.HorizontalAlignment = HorizontalAlignment.Center;
                var holder = new Grid { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
                holder.Children.Add(_dock);
                holder.Children.Add(ResizeGrip(left: true));
                holder.Children.Add(ResizeGrip(left: false));
                _root.Children.Add(holder);
            }
            else
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _root.Children.Add(_dock);
            }

            if (separateClock)
            {
                // The clock as its own taskbar at the right end, in the same style, with the icons next
                // to the clock (sound, network, the hidden ones…) as on Windows' taskbar.
                clock.Margin = new Thickness(4, 0, 8, 0);
                var clockRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                clockRow.Children.Add(trayArea);
                clockRow.Children.Add(clock);
                _clockBar = new Border
                {
                    Background = look.Background,
                    BorderBrush = look.Border,
                    BorderThickness = look.Mac ? new Thickness(1) : new Thickness(0, 1, 0, 0),
                    CornerRadius = new CornerRadius(look.Corner),
                    Height = look.BarHeight,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(look.Mac ? 0 : 6, 0, look.Mac ? 8 : 0, look.Gap),
                    Child = clockRow,
                };
                if (!look.Mac) Grid.SetColumn(_clockBar, 1);   // Windows style: the main bar stops before it
                _root.Children.Add(_clockBar);
            }

            // ---- Live parts
            TaskbarApps.Changed += BuildApps;
            TaskbarApps.WindowUpdated += RefreshButtons;
            TaskbarHost.ForegroundChanged += RefreshButtons;
            // Followed over the whole bar, not just the row of apps: icons that grow move the others
            // aside, which opens gaps between them. Followed on the row alone, the mouse in a gap
            // "left" it, everything shrank back under the mouse, it was over an icon again, and so on:
            // the shaking. The bar stays under the mouse however the icons move.
            _dock.MouseMove += (_, e) => MagnifyAt(e.GetPosition(_apps).X);
            _dock.MouseLeave += (_, _) => MagnifyAt(null);
            Closed += (_, _) =>
            {
                TaskbarApps.Changed -= BuildApps;
                TaskbarApps.WindowUpdated -= RefreshButtons;
                TaskbarHost.ForegroundChanged -= RefreshButtons;
                CompositionTarget.Rendering -= OnMagnifyFrame;
                _clockTimer.Stop();
                DetachTray();
            };
            SizeChanged += (_, _) => FitApps();   // a new screen size, scale or turn (portrait / landscape)
            BuildApps();
            AttachTray();
            StartClock();
        }

        protected override void OnPlaced() => FitApps();

        // ---- Start ---------------------------------------------------------------------------------

        private FrameworkElement StartButton()
        {
            // The picture chosen in the taskbar's settings, or Wibn's logo.
            var glyph = new Image
            {
                Source = StartPicture(),
                Width = _look.Icon, Height = _look.Icon, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(glyph, BitmapScalingMode.HighQuality);
            var button = HoverBox(glyph, _look.Slot);
            button.ToolTip = Lang.T("ابدأ");
            button.MouseLeftButtonUp += (_, _) =>
            {
                if (StartMenu.Running) StartMenu.Toggle();   // Wibn's Start menu, if it's on
                else PressKeys(VK_LWIN);                       // else Windows' own
            };
            return button;
        }

        private static ImageSource StartPicture()
        {
            string path = TaskbarSettings.StartIcon;
            if (path.Length > 0 && System.IO.File.Exists(path))
            {
                try
                {
                    var image = new System.Windows.Media.Imaging.BitmapImage();
                    image.BeginInit();
                    image.UriSource = new Uri(path);
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;   // the file isn't kept open
                    image.DecodePixelWidth = 96;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
                catch (Exception ex) { CrashLog.Write("taskbar start icon", ex); }
            }
            return new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/logo.png"));
        }

        /// <summary>A square with a light background under the mouse (the Windows look for buttons).</summary>
        private Border HoverBox(UIElement child, double width)
        {
            var box = new Border
            {
                Width = width, Height = _look.Mac ? _look.BarHeight - 8 : _look.BarHeight - 8,
                Margin = new Thickness(1, 4, 1, 4), CornerRadius = new CornerRadius(_look.Mac ? 12 : 6),
                Background = Brushes.Transparent, Child = child, VerticalAlignment = VerticalAlignment.Bottom,
            };
            box.MouseEnter += (_, _) => box.Background = _look.Hover;
            box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
            return box;
        }

        // ---- Apps ----------------------------------------------------------------------------------

        private readonly List<AppButton> _all = new();

        private void BuildApps()
        {
            _all.Clear();
            foreach (var app in TaskbarApps.Apps) _all.Add(new AppButton(app, _look));
            FitApps();
            RefreshButtons();
        }

        private void RefreshButtons()
        {
            IntPtr front = TaskbarHost.Foreground;
            foreach (var b in _all) b.Refresh(front);
        }

        // ---- Fitting the apps in any screen (FHD, 2K, 4K, small, portrait…) --------------------------------
        // The room for the apps is worked out from the screen's width (in DIP, so the screen's scale is
        // already in it). When they don't fit at their normal size, each one gets a little less room (as
        // on Windows' taskbar), down to just around its icon; those that still don't fit go in a "more"
        // list at the end. Nothing ever goes outside the bar, whatever the screen.

        /// <summary>The width the row of apps may take on this screen.</summary>
        private double RoomForApps()
        {
            if (ActualWidth <= 0) return double.PositiveInfinity;   // not placed yet: laid out again once it is
            _start.Measure(new Size(double.PositiveInfinity, _look.BarHeight));
            _right.Measure(new Size(double.PositiveInfinity, _look.BarHeight));
            double start = _start.DesiredSize.Width, right = _right.DesiredSize.Width;
            double clock = _clockBar != null ? MeasureWidth(_clockBar) + 8 : 0;
            if (_look.Mac)
                // The dock, as wide as it can be, minus Start, the icons and clock in it, and its edges.
                return RawMaxDock() - start - right - 10 - 10 - 12 - 24;
            // Windows: Start and the apps are centered and must not reach the icons and clock on the right.
            double bar = ActualWidth - clock;
            return bar - 2 * (right + 8) - start - 16;
        }

        private static double MeasureWidth(FrameworkElement e)
        {
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return e.DesiredSize.Width;
        }

        private bool _fitting;

        private void FitApps()
        {
            if (_fitting) return;
            _fitting = true;
            try
            {
                double room = Math.Max(0, RoomForApps());
                int n = _all.Count;
                double normal = _look.Slot, least = _look.Icon + 8;
                _slot = n == 0 ? normal : Math.Clamp(room / n, least, normal);
                int fits = n;
                if (n * _slot > room)
                {
                    // Even at the least room each, not all fit: the last ones go in the list (its button takes one place).
                    fits = Math.Max(0, (int)Math.Floor(room / least) - 1);
                    _slot = least;
                }

                _apps.Children.Clear();
                _buttons.Clear();
                _hidden.Clear();
                for (int i = 0; i < n; i++)
                {
                    var b = _all[i];
                    (b.Parent as Panel)?.Children.Remove(b);
                    b.SetSlot(_slot);
                    b.SetGrow(1, 0);
                    if (i < fits) { _buttons.Add(b); _apps.Children.Add(b); }
                    else _hidden.Add(b);
                }
                if (_hidden.Count > 0) _apps.Children.Add(MoreButton());
                else if (_more != null) _more.IsOpen = false;
                FitDock();
            }
            finally { _fitting = false; }
        }

        /// <summary>The "more" button at the end of the apps, with the ones that don't fit.</summary>
        private FrameworkElement MoreButton()
        {
            var list = new WrapPanel { MaxWidth = 6 * _look.Slot, Margin = new Thickness(6) };
            foreach (var b in _hidden) list.Children.Add(b);
            if (_moreButton == null)
            {
                var glyph = new TextBlock
                {
                    Text = "\uE712", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
                    Foreground = _look.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                _moreButton = HoverBox(glyph, _look.Icon + 8);
                _moreButton.ToolTip = Lang.T("باقي البرامج");
                _more = new Popup
                {
                    PlacementTarget = _moreButton, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
                };
                _moreButton.MouseLeftButtonUp += (_, _) => _more.IsOpen = !_more.IsOpen;
            }
            _more!.Child = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2B, 0x2B, 0x2E)), CornerRadius = new CornerRadius(10),
                BorderBrush = _look.Border, BorderThickness = new Thickness(1), Child = list,
            };
            _moreButton.Width = _slot;
            (_moreButton.Parent as Panel)?.Children.Remove(_moreButton);
            return _moreButton;
        }

        // ---- Magnify: icons near the mouse grow, the closer the bigger; the others move aside -----------

        private double? _mouseX;
        // Read once (the bars are made again when a setting changes), not on every frame.
        private readonly double _maxGrow = TaskbarLook.MaxGrow;
        private readonly double _reachSlots = 1 + TaskbarSettings.MagnifyRange / 100.0 * 4;   // 1 to 5 icons from the mouse

        private void MagnifyAt(double? x)
        {
            if (_maxGrow <= 1) return;
            _mouseX = x;
            CompositionTarget.Rendering -= OnMagnifyFrame;
            CompositionTarget.Rendering += OnMagnifyFrame;   // eases there frame by frame, stops when settled
        }

        private void OnMagnifyFrame(object? sender, EventArgs e)
        {
            double grow = _maxGrow - 1, slot = _slot > 0 ? _slot : _look.Slot;
            double reach = slot * _reachSlots;   // beyond this from the mouse, icons keep their size
            bool moving = false;
            int n = _buttons.Count;
            var scales = new double[n];
            for (int i = 0; i < n; i++)
            {
                double target = 1;
                if (_mouseX is double mx)
                {
                    // Distances from where the buttons are when nothing is magnified (so nothing chases the mouse).
                    double center = i * slot + slot / 2;
                    // Full size under the mouse, less and less toward the edge of the reach, and exactly
                    // none past it: only the icons around the mouse change size, the others just make room.
                    double d = Math.Abs(mx - center) / reach;
                    target = d >= 1 ? 1 : 1 + grow * (1 + Math.Cos(Math.PI * d)) / 2;
                }
                double now = _buttons[i].Grow;
                double next = now + (target - now) * 0.3;
                if (Math.Abs(next - target) < 0.004) next = target; else moving = true;
                scales[i] = next;
            }
            // Bigger icons push the others outward, evenly on both sides.
            double total = 0;
            for (int i = 0; i < n; i++) total += (scales[i] - 1) * slot;
            double before = 0;
            for (int i = 0; i < n; i++)
            {
                double extra = (scales[i] - 1) * slot;
                _buttons[i].SetGrow(scales[i], before + extra / 2 - total / 2);
                before += extra;
            }
            if (!moving) CompositionTarget.Rendering -= OnMagnifyFrame;
        }

        // ---- Mac dock width: drag its sides ------------------------------------------------------------

        private double _dragStartX, _dragStartWidth;

        private FrameworkElement ResizeGrip(bool left)
        {
            var grip = new Border
            {
                Width = 10, Height = _look.BarHeight, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(left ? -5 : 0, 0, left ? 0 : -5, _look.Gap),
                Cursor = Cursors.SizeWE, ToolTip = Lang.T("اسحب عشان تكبّر أو تصغّر التاسك بار"),
            };
            grip.MouseLeftButtonDown += (_, e) =>
            {
                _dragStartX = e.GetPosition(this).X;
                _dragStartWidth = _dock.ActualWidth;
                grip.CaptureMouse();
                e.Handled = true;
            };
            grip.MouseMove += (_, e) =>
            {
                if (!grip.IsMouseCaptured) return;
                double dx = e.GetPosition(this).X - _dragStartX;
                // It grows on both sides at once, so the side you hold follows the mouse.
                double width = _dragStartWidth + (left ? -dx : dx) * 2;
                _dock.Width = Math.Clamp(width, MinDockWidth(), MaxDockWidth());
            };
            grip.MouseLeftButtonUp += (_, _) =>
            {
                if (!grip.IsMouseCaptured) return;
                grip.ReleaseMouseCapture();
                TaskbarSettings.DockWidth = (int)Math.Round(_dock.Width);
            };
            return grip;
        }

        /// <summary>As narrow as the dock can be: everything in it fits.</summary>
        private double MinDockWidth()
        {
            _dockContent.Measure(new Size(double.PositiveInfinity, _look.BarHeight));
            return _dockContent.DesiredSize.Width + 24;
        }

        private double MaxDockWidth()
        {
            return Math.Max(MinDockWidth(), RawMaxDock());
        }

        /// <summary>The widest the dock may be on this screen: centered, clear of the separate clock on both sides.</summary>
        private double RawMaxDock()
        {
            double clock = _clockBar != null ? MeasureWidth(_clockBar) + 24 : 0;
            return ActualWidth - 24 - clock * 2;
        }

        /// <summary>Mac: the dock at its saved width (never narrower than its content); Windows: across the screen.</summary>
        private void FitDock()
        {
            if (!_look.Mac || ActualWidth <= 0) return;
            double min = MinDockWidth();
            double want = TaskbarSettings.DockWidth;
            _dock.Width = Math.Clamp(Math.Max(want, min), min, MaxDockWidth());
        }

        // ---- Icons next to the clock ------------------------------------------------------------------

        private INotifyCollectionChanged? _pinnedView, _unpinnedView;

        private FrameworkElement TrayArea()
        {
            var area = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _overflowButton = new Button
            {
                Content = "\uE70E", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
                Foreground = _look.Text, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Width = 26, Height = 30, Padding = new Thickness(0), Cursor = Cursors.Arrow, Focusable = false,
                ToolTip = Lang.T("الأيقونات المخفية"), Visibility = Visibility.Collapsed,
                Template = FlatTemplate(),
            };
            var wrap = new WrapPanel { MaxWidth = 5 * 34, Margin = new Thickness(6) };
            _overflow = new Popup
            {
                PlacementTarget = _overflowButton, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
                Child = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2B, 0x2B, 0x2E)), CornerRadius = new CornerRadius(10),
                    BorderBrush = _look.Border, BorderThickness = new Thickness(1), Child = wrap,
                },
            };
            _overflow.Tag = wrap;
            _overflowButton.Click += (_, _) => _overflow.IsOpen = !_overflow.IsOpen;
            area.Children.Add(_overflowButton);
            area.Children.Add(_trayIcons);
            return area;
        }

        private static ControlTemplate FlatTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            t.VisualTree = border;
            return t;
        }

        private void AttachTray()
        {
            if (_tray == null) return;
            _pinnedView = _tray.PinnedIcons as INotifyCollectionChanged;
            _unpinnedView = _tray.UnpinnedIcons as INotifyCollectionChanged;
            if (_pinnedView != null) _pinnedView.CollectionChanged += OnTrayChanged;
            if (_unpinnedView != null) _unpinnedView.CollectionChanged += OnTrayChanged;
            BuildTray();
        }

        private void DetachTray()
        {
            if (_pinnedView != null) _pinnedView.CollectionChanged -= OnTrayChanged;
            if (_unpinnedView != null) _unpinnedView.CollectionChanged -= OnTrayChanged;
        }

        private void OnTrayChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildTray();

        private void BuildTray()
        {
            if (_tray == null) return;
            _trayIcons.Children.Clear();
            if (_tray.PinnedIcons != null)
                foreach (var o in _tray.PinnedIcons)
                    if (o is NotifyIcon icon) _trayIcons.Children.Add(TrayButton(icon));

            var wrap = (WrapPanel)_overflow!.Tag;
            wrap.Children.Clear();
            if (_tray.UnpinnedIcons != null)
                foreach (var o in _tray.UnpinnedIcons)
                    if (o is NotifyIcon icon) wrap.Children.Add(TrayButton(icon));
            _overflowButton!.Visibility = wrap.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FitApps();   // the icons next to the clock take room from the apps
        }

        /// <summary>One icon next to the clock. Clicks go to its app, as on Windows' taskbar.</summary>
        private FrameworkElement TrayButton(NotifyIcon icon)
        {
            var image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
            image.SetBinding(Image.SourceProperty, new Binding(nameof(NotifyIcon.Icon)) { Source = icon });
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var box = new Border
            {
                Width = 30, Height = 32, CornerRadius = new CornerRadius(5), Background = Brushes.Transparent,
                Child = image, Margin = new Thickness(1, 0, 1, 0),
            };
            box.SetBinding(ToolTipProperty, new Binding(nameof(NotifyIcon.Title)) { Source = icon });

            uint Mouse()
            {
                GetCursorPos(out var p);
                return ((uint)(p.Y & 0xFFFF) << 16) | (uint)(p.X & 0xFFFF);
            }
            void Where()
            {
                // Its place on the screen: apps open their menus there.
                try
                {
                    var tl = box.PointToScreen(new Point(0, 0));
                    var br = box.PointToScreen(new Point(box.ActualWidth, box.ActualHeight));
                    // ManagedShell's own rectangle, in screen pixels (PointToScreen gives pixels).
                    icon.Placement = new ManagedShell.Interop.NativeMethods.Rect
                    {
                        Left = (int)Math.Round(tl.X), Top = (int)Math.Round(tl.Y),
                        Right = (int)Math.Round(br.X), Bottom = (int)Math.Round(br.Y),
                    };
                }
                catch { }
            }
            box.MouseEnter += (_, _) => { box.Background = _look.Hover; Where(); icon.IconMouseEnter(Mouse()); };
            box.MouseLeave += (_, _) => { box.Background = Brushes.Transparent; icon.IconMouseLeave(Mouse()); };
            box.MouseMove += (_, _) => icon.IconMouseMove(Mouse());
            box.MouseDown += (_, e) => { Where(); icon.IconMouseDown(e.ChangedButton, Mouse(), GetDoubleClickTime()); };
            box.MouseUp += (_, e) =>
            {
                icon.IconMouseUp(e.ChangedButton, Mouse(), GetDoubleClickTime());
                if (_overflow != null && _overflow.IsOpen && e.ChangedButton == MouseButton.Left) _overflow.IsOpen = false;
            };
            return box;
        }

        // ---- Clock ---------------------------------------------------------------------------------

        private FrameworkElement Clock()
        {
            _time.Foreground = _look.Text;
            _time.FontSize = 12;
            _time.HorizontalAlignment = HorizontalAlignment.Right;
            _date.Foreground = _look.Text;
            _date.FontSize = 12;
            _date.HorizontalAlignment = HorizontalAlignment.Right;
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            stack.Children.Add(_time);
            stack.Children.Add(_date);
            var box = HoverBox(stack, double.NaN);
            box.Padding = new Thickness(4, 0, 4, 0);
            box.VerticalAlignment = VerticalAlignment.Center;
            box.ToolTip = Lang.T("الإشعارات والتقويم");
            box.MouseLeftButtonUp += (_, _) => PressKeys(VK_LWIN, 0x4E /* N */);   // Windows' notifications and calendar
            return box;
        }

        private void StartClock()
        {
            UpdateClock();
            _clockTimer.Tick += (_, _) => UpdateClock();
            _clockTimer.Start();
        }

        /// <summary>Shows the time, then waits exactly until the next minute starts.</summary>
        private void UpdateClock()
        {
            var now = DateTime.Now;
            _time.Text = now.ToString("t");
            _date.Text = now.ToString("d");
            _clockTimer.Interval = TimeSpan.FromMilliseconds(60000 - now.Second * 1000 - now.Millisecond + 50);
        }
    }

    /// <summary>One app on the taskbar: its icon, a mark when it's open (wider when in front), and its clicks.</summary>
    internal sealed class AppButton : Grid
    {
        public readonly TaskbarApp App;
        private readonly TaskbarLook _look;
        private readonly Border _back;
        private readonly Grid _visual = new();
        private readonly Image _image = new(), _fallback = new();
        private readonly FrameworkElement _mark;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _shift = new();
        private readonly ContextMenu _menu = new();

        public double Grow { get; private set; } = 1;

        public AppButton(TaskbarApp app, TaskbarLook look)
        {
            App = app;
            _look = look;
            Width = look.Slot;
            Height = look.BarHeight;
            VerticalAlignment = VerticalAlignment.Bottom;
            Background = Brushes.Transparent;
            RenderTransform = _shift;

            _back = new Border
            {
                CornerRadius = new CornerRadius(look.Mac ? 12 : 6), Margin = new Thickness(2, 4, 2, 4),
                Background = Brushes.Transparent,
            };
            Children.Add(_back);

            foreach (var img in new[] { _fallback, _image })
            {
                img.Width = img.Height = look.Icon;
                img.Stretch = Stretch.Uniform;
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                _visual.Children.Add(img);
            }
            _visual.HorizontalAlignment = HorizontalAlignment.Center;
            _visual.VerticalAlignment = VerticalAlignment.Center;
            _visual.Margin = new Thickness(0, 0, 0, look.Mac ? 4 : 2);
            _visual.RenderTransformOrigin = new Point(0.5, 1);   // grows upward from its bottom
            _visual.RenderTransform = _scale;
            Children.Add(_visual);

            // The "open" mark: a short line (Windows) or a dot (Mac) under the icon.
            _mark = look.Mac
                ? new Ellipse { Width = 4, Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) }
                : new Rectangle { Width = 6, Height = 3, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            ((Shape)_mark).Fill = look.Muted;
            _mark.HorizontalAlignment = HorizontalAlignment.Center;
            Children.Add(_mark);

            SetIcon();
            MouseEnter += (_, _) => { if (!look.Mac) _back.Background = look.Hover; };
            MouseLeave += (_, _) => Refresh(TaskbarHost.Foreground);
            MouseUp += OnMouseUp;
            MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                FillMenu();
                _menu.PlacementTarget = this;
                GlassMenu.OpenMenu(_menu);
            };
        }

        private void SetIcon()
        {
            // Underneath: the app's own icon (from its program or Start menu entry).
            TaskbarApps.IconOf(App, icon => _fallback.Source = icon);
            // On top, when it's open: the window's own icon (Store apps too), from ManagedShell.
            // While a window has none, the one underneath shows.
            if (App.Running) _image.SetBinding(Image.SourceProperty, new Binding("Icon") { Source = App.Windows[0] });
        }

        public void Refresh(IntPtr front)
        {
            bool running = App.Running;
            bool active = running && App.Windows.Any(w => TaskbarApps.HandleOf(w) == front);
            bool attention = running && App.Windows.Any(w => TaskbarApps.Prop(w, "State")?.ToString() == "Flashing");
            _mark.Visibility = running ? Visibility.Visible : Visibility.Hidden;
            ((Shape)_mark).Fill = attention ? _look.Attention : active ? _look.Accent : _look.Muted;
            if (!_look.Mac) _mark.Width = active ? 16 : 6;
            if (!_look.Mac) _back.Background = IsMouseOver ? _look.Hover : active ? _look.Active : Brushes.Transparent;
            ToolTip = App.Windows.Count > 1 ? $"{App.Name} ({App.Windows.Count})" : App.Name;
        }

        /// <summary>The room it has on the bar (less when many apps must fit).</summary>
        public void SetSlot(double width) => Width = width;

        /// <summary>Magnify: the icon's size and how far it moves aside.</summary>
        public void SetGrow(double scale, double shift)
        {
            Grow = scale;
            _scale.ScaleX = _scale.ScaleY = scale;
            _shift.X = shift;
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            {
                App.Launch();   // another window
                return;
            }
            if (e.ChangedButton != MouseButton.Left) return;
            if (!App.Running) { App.Launch(); return; }

            var handles = App.Windows.Select(TaskbarApps.HandleOf).Where(h => h != IntPtr.Zero).ToList();
            if (handles.Count == 0) return;
            IntPtr front = TaskbarHost.Foreground;
            int at = handles.IndexOf(front);
            if (handles.Count == 1)
            {
                // In front: minimize it. Otherwise bring it to the front.
                if (at == 0 && !IsIconic(front)) PostMessage(front, WM_SYSCOMMAND, (IntPtr)SC_MINIMIZE, IntPtr.Zero);
                else Activate(handles[0]);
            }
            else
            {
                // Several windows: each click brings the next one to the front.
                Activate(handles[at >= 0 ? (at + 1) % handles.Count : 0]);
            }
        }

        public static void Activate(IntPtr window)
        {
            if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
            SetForegroundWindow(window);
        }

        private void FillMenu()
        {
            var menu = _menu;
            menu.Items.Clear();
            var open = new MenuItem { Header = Lang.T("افتح نافذة جديدة") };
            open.Click += (_, _) => App.Launch();
            menu.Items.Add(open);
            var pin = new MenuItem { Header = App.Pin != null ? Lang.T("شيله من التاسك بار") : Lang.T("ثبّته في التاسك بار") };
            pin.Click += (_, _) => { if (App.Pin != null) TaskbarApps.UnpinApp(App); else TaskbarApps.PinApp(App); };
            menu.Items.Add(pin);
            if (App.Running)
            {
                menu.Items.Add(new Separator());
                var close = new MenuItem { Header = App.Windows.Count > 1 ? Lang.T("سكّر كل النوافذ") : Lang.T("سكّر النافذة") };
                close.Click += (_, _) =>
                {
                    foreach (var w in App.Windows.ToList())
                    {
                        IntPtr h = TaskbarApps.HandleOf(w);
                        if (h != IntPtr.Zero) PostMessage(h, WM_SYSCOMMAND, (IntPtr)SC_CLOSE, IntPtr.Zero);
                    }
                };
                menu.Items.Add(close);
            }
        }
    }
}
