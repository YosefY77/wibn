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
        private Panel? _clockZone;                     // the separate clock bar's part of the window
        private FrameworkElement _mainZone = null!;    // the main bar's part of the window
        private FrameworkElement? _langBox;
        private readonly TextBlock _lang = new();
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
            if (TaskbarSettings.ShowLanguage) _langBox = LanguageButton();
            var clock = Clock();
            // The clock part can go altogether (the floating island shows the clock, the icons and the language).
            // Its parts are still made (the language is read by them, and the island shows what they read), just not shown.
            bool showClock = TaskbarSettings.ShowClock;
            bool separateClock = TaskbarSettings.SeparateClock && showClock;
            if (!separateClock && showClock)
            {
                right.Children.Add(trayArea);
                if (_langBox != null) right.Children.Add(_langBox);
                right.Children.Add(clock);
            }

            var inner = new Grid { Height = look.BarHeight, VerticalAlignment = VerticalAlignment.Bottom };
            if (look.Mac)
            {
                // Dock: Start and the apps in the middle, the icons and clock at its right end.
                left.HorizontalAlignment = HorizontalAlignment.Center;
                // No extra room at the ends: at its narrowest, the space from the first and last thing in
                // the dock to its sides is the space inside their own boxes, about the same as from the
                // icons to the top of the dock.
                left.Margin = new Thickness(0);
                right.HorizontalAlignment = HorizontalAlignment.Right;
                right.Margin = new Thickness(0, 0, 2, 0);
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
                Background = Glass.Tint(look.Background),
                BorderBrush = Glass.Line(look.Border),
                BorderThickness = look.Mac ? new Thickness(1) : new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(look.Corner),
                Height = look.BarHeight,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, look.Gap),
                Child = Glass.Under(inner, Math.Max(0, look.Corner - 1)),
            };

            if (look.Mac)
            {
                _dock.HorizontalAlignment = HorizontalAlignment.Center;
                var holder = new Grid { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
                _mainZone = holder;   // the dock, with the space under it down to the screen's edge
                holder.Children.Add(_dock);
                holder.Children.Add(ResizeGrip(left: true));
                holder.Children.Add(ResizeGrip(left: false));
                // Three columns: the dock in the middle (the two sides share the rest equally, so it stays
                // centered), the left extras against its left, the right extras and the clock at the right.
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(holder, 1);
                _root.Children.Add(holder);
                _rightGroup = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
                Grid.SetColumn(_rightGroup, 2);
                _root.Children.Add(_rightGroup);
            }
            else
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _root.Children.Add(_dock);
                _mainZone = _dock;
            }

            if (separateClock)
            {
                // The clock as its own taskbar at the right end, in the same style, with the icons next
                // to the clock (sound, network, the hidden ones…) as on Windows' taskbar.
                clock.Margin = new Thickness(4, 0, 8, 0);
                var clockRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                clockRow.Children.Add(trayArea);
                if (_langBox != null) clockRow.Children.Add(_langBox);
                clockRow.Children.Add(clock);
                _clockBar = new Border
                {
                    Background = Glass.Tint(look.Background),
                    BorderBrush = Glass.Line(look.Border),
                    BorderThickness = look.Mac ? new Thickness(1) : new Thickness(0, 1, 0, 0),
                    CornerRadius = new CornerRadius(look.Corner),
                    Height = look.BarHeight,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, look.Gap),
                    Child = Glass.Under(clockRow, Math.Max(0, look.Corner - 1)),
                };
                // In a holder that reaches the screen's edge (the space under it is part of it for the mouse).
                _clockZone = new Grid
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(look.Mac ? 0 : 6, 0, look.Mac ? TaskbarLook.EdgeMargin : 0, 0),
                };
                _clockZone.Children.Add(_clockBar);
                if (!look.Mac) { Grid.SetColumn(_clockZone, 1); _root.Children.Add(_clockZone); }   // Windows style: the main bar stops before it
                else _rightGroup!.Children.Add(_clockZone);   // Mac: at the right end
            }

            // Windows' blur behind the bars (if it's on): the bars' shapes, following them as they slide away and back.
            var corner = look.Corner;
            EdgeLight.Attach(_dock, corner);   // its edge lights up around the mouse
            if (_clockBar != null) EdgeLight.Attach(_clockBar, corner);
            var backdrop = Backdrop.For(this, () => new[] { Backdrop.Box(_dock, corner), _clockBar != null ? Backdrop.Box(_clockBar, corner) : null });
            if (backdrop != null) SourceInitialized += (_, _) => backdrop.Watch(Slide);

            // ---- Live parts
            TaskbarApps.Changed += OnAppsChanged;
            _apps.PreviewMouseLeftButtonDown += OnAppsPress;
            _apps.PreviewMouseMove += OnAppsDrag;
            _apps.PreviewMouseLeftButtonUp += OnAppsDrop;
            _apps.LostMouseCapture += (_, _) => EndDrag(commit: true);
            TaskbarApps.WindowUpdated += RefreshButtons;
            TaskbarHost.ForegroundChanged += RefreshButtons;
            // Followed over the whole bar, not just the row of apps: icons that grow move the others
            // aside, which opens gaps between them. Followed on the row alone, the mouse in a gap
            // "left" it, everything shrank back under the mouse, it was over an icon again, and so on:
            // the shaking. The bar stays under the mouse however the icons move.
            _dock.MouseMove += (_, e) => { if (_dragged == null) MagnifyAt(e.GetPosition(_apps).X); };
            _dock.MouseLeave += (_, _) => MagnifyAt(null);
            Closed += (_, _) =>
            {
                TaskbarApps.Changed -= OnAppsChanged;
                TaskbarApps.WindowUpdated -= RefreshButtons;
                TaskbarHost.ForegroundChanged -= RefreshButtons;
                TaskbarHost.StartChanged -= OnStartChanged;
                TaskPreview.Close();   // its icons are gone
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

        // ---- The parts of the window the bar really takes (not the gaps between them) --------------------

        protected override void ApplyCatch(bool on)
        {
            // While brought up from the screen's edge: the bars' own parts, down to the edge, take the mouse;
            // the gaps between them (and beside a Mac-style dock) stay see-through, as if nothing were there.
            if (_mainZone is Panel main) main.Background = on ? CatchBrush : null;
            if (_clockZone != null) _clockZone.Background = on ? CatchBrush : null;
        }

        public override List<(double from, double to)> Spans()
        {
            var spans = new List<(double, double)>();
            void Add(FrameworkElement? e)
            {
                if (e == null || e.ActualWidth <= 0) return;
                try
                {
                    var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize));
                    spans.Add((r.Left, r.Right));
                }
                catch { }
            }
            Add(_mainZone);
            Add(_clockZone);
            return spans.Count > 0 ? spans : base.Spans();   // not laid out yet: the whole width
        }

        // ---- Keyboard language (ENG, ARA…), as next to Windows' clock -------------------------------------

        private FrameworkElement LanguageButton()
        {
            _lang.Foreground = _look.Text;
            _lang.FontSize = 12;
            _lang.VerticalAlignment = VerticalAlignment.Center;
            _lang.HorizontalAlignment = HorizontalAlignment.Center;
            _lang.Margin = new Thickness(6, 0, 6, 0);
            var box = HoverBox(_lang, double.NaN);
            box.VerticalAlignment = VerticalAlignment.Center;
            // A click opens Windows' own list of input languages (as its taskbar's button does: Win+Space).
            // Before, a click asked the app in front to switch by itself, which some apps never answer
            // (consoles, Store apps, apps run as admin): it seemed stuck.
            box.MouseLeftButtonUp += (_, _) => PressKeys(VK_LWIN, 0x20 /* Space */);
            TaskbarHost.ForegroundChanged += UpdateLanguage;
            // With one input language for all apps (Windows' default), Wibn's own thread switches too.
            InputLanguageManager.Current.InputLanguageChanged += OnOwnLanguageChanged;
            TaskbarLanguage.Start();   // Windows' language bar service: tells when any app's language changes
            TaskbarLanguage.Changed += OnServiceLanguageChanged;
            SourceInitialized += (_, _) =>
            {
                // Windows tells shell windows when the keyboard language changes (HSHELL_LANGUAGE).
                _shellHookMessage = RegisterWindowMessage("SHELLHOOK");
                RegisterShellHookWindow(Hwnd);
                System.Windows.Interop.HwndSource.FromHwnd(Hwnd)?.AddHook(LanguageHook);
            };
            Closed += (_, _) =>
            {
                TaskbarHost.ForegroundChanged -= UpdateLanguage;
                InputLanguageManager.Current.InputLanguageChanged -= OnOwnLanguageChanged;
                TaskbarLanguage.Changed -= OnServiceLanguageChanged;
                TaskbarLanguage.Stop();
                if (Hwnd != IntPtr.Zero) DeregisterShellHookWindow(Hwnd);
            };
            UpdateLanguage();
            return box;
        }

        private uint _shellHookMessage;

        private int _hookNotes;

        private IntPtr LanguageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_shellHookMessage != 0 && msg == (int)_shellHookMessage)
            {
                long code = wParam.ToInt64() & 0x7FFF;
                if (code == 8 /* HSHELL_LANGUAGE */)
                {
                    TaskbarDiag.Log("language: told by HSHELL_LANGUAGE");
                    Dispatcher.BeginInvoke(new Action(UpdateLanguage));   // after the app in front has switched
                }
                else if (_hookNotes++ < 5) TaskbarDiag.Log($"shell hook works (code {code})");
            }
            else if (msg == 0x0051 /* WM_INPUTLANGCHANGE */)
            {
                // With one input language for all apps (Windows' default), Wibn's windows are told too.
                TaskbarDiag.Log("language: told by WM_INPUTLANGCHANGE");
                Dispatcher.BeginInvoke(new Action(UpdateLanguage));
            }
            return IntPtr.Zero;
        }

        private DispatcherTimer? _langAgain;
        private int _langLooks;

        private void OnServiceLanguageChanged(uint thread)
        {
            UpdateLanguage();
            // Windows switches the app's language a moment after the shortcut's keys go up: look once more
            // just after (once, not over and over).
            // Two more looks, a moment later (the app may switch a little after the keys go up). Twice, then stops.
            _langAgain ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) =>
            {
                UpdateLanguage();
                if (++_langLooks >= 2) _langAgain!.Stop(); else _langAgain!.Interval = TimeSpan.FromMilliseconds(400);
            }, Dispatcher);
            _langAgain.Stop();
            _langLooks = 0;
            _langAgain.Interval = TimeSpan.FromMilliseconds(200);
            _langAgain.Start();
        }

        private void OnOwnLanguageChanged(object sender, InputLanguageEventArgs e)
        {
            TaskbarDiag.Log("language: told by InputLanguageManager");
            UpdateLanguage();
        }

        /// <summary>
        /// The language of the window you're typing in: the thread of the window that has the keyboard
        /// focus. (Before: the thread of the window in front, which isn't the one that types for Store apps,
        /// whose frame belongs to another thread, and some others: the wrong language showed.)
        /// </summary>
        // The language as last read from each place Windows keeps it, to see which one just changed.
        private uint _langThread;
        private int _lastOwn = -1, _lastService = -1, _lastLayout = -1, _langNow;

        /// <summary>
        /// The keyboard language now. Windows keeps it in a few places, and with one language for all apps
        /// (Windows' default) none of them is always up to date: the log showed each one stay behind at
        /// times (Wibn's own thread in some apps, the app's own in others: Windows Terminal, Chrome…).
        /// But none of them ever shows a change that didn't happen. So: when the app changes, its own
        /// language (Windows brings an app up to date as it comes in front); otherwise, whichever place
        /// has just changed has the new language.
        /// </summary>
        private void UpdateLanguage()
        {
            try
            {
                bool perApp = false;
                SystemParametersInfo(0x104E /* SPI_GETTHREADLOCALINPUTSETTINGS */, 0, ref perApp, 0);

                // The window in front now (the remembered one may be gone, like Windows' language list after it closes).
                IntPtr front = GetForegroundWindow();
                GetWindowThreadProcessId(front, out uint pid);
                if (front == IntPtr.Zero || pid == (uint)Environment.ProcessId) front = TaskbarHost.Foreground;
                uint thread = front != IntPtr.Zero ? GetWindowThreadProcessId(front, out _) : 0;
                var info = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GUITHREADINFO>() };
                if (thread != 0 && GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero)
                    thread = GetWindowThreadProcessId(info.hwndFocus, out _);

                int service = TaskbarLanguage.LanguageOf(thread);
                int layout = (int)(GetKeyboardLayout(thread).ToInt64() & 0xFFFF);
                int own = InputLanguageManager.Current.CurrentInputLanguage?.LCID ?? 0;
                if (own == 0) own = (int)(GetKeyboardLayout(0).ToInt64() & 0xFFFF);
                int app = service != 0 ? service : layout;

                int pick;
                string why;
                if (perApp || _langNow == 0) { pick = app; why = perApp ? "per app" : "first look"; }
                else if (thread != _langThread) { pick = app != 0 ? app : own; why = "another app in front"; }
                else if (own != _lastOwn) { pick = own; why = "Wibn's changed"; }
                else if (service != 0 && service != _lastService) { pick = service; why = "the app's (service) changed"; }
                else if (layout != _lastLayout) { pick = layout; why = "the app's (layout) changed"; }
                else { pick = _langNow; why = "no change"; }
                _langThread = thread; _lastOwn = own; _lastService = service; _lastLayout = layout;
                if (pick == 0) pick = own;

                var culture = System.Globalization.CultureInfo.GetCultureInfo(pick & 0xFFFF);
                string text = culture.ThreeLetterISOLanguageName.ToUpperInvariant();
                if (pick != _langNow) TaskbarDiag.Log($"keyboard language: {text} ({pick:X4}, {why}; Wibn {own:X4}, app {service:X4}/{layout:X4} in {ClassOf(front)})");
                _langNow = pick;
                _lang.Text = text;
                if (_langBox != null) _langBox.ToolTip = culture.NativeName;
                TaskbarLanguage.SetShown(text, culture.NativeName);
            }
            catch { _lang.Text = ""; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint flags);


        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr hwnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(IntPtr hwnd);

        // ---- Start ---------------------------------------------------------------------------------

        private FrameworkElement StartButton()
        {
            // The picture chosen in the taskbar's settings, or the Start button's own icon (which moves with the menu).
            FrameworkElement glyph;
            if (StartPicture() is { } picture)
            {
                var image = new Image
                {
                    Source = picture, Width = _look.Icon, Height = _look.Icon, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.RenderTransformOrigin = new Point(0.5, 0.5);
                image.RenderTransform = _iconPress;   // the small bounce with the menu
                glyph = image;
            }
            else glyph = StartIcon();
            var button = HoverBox(glyph, _look.Slot);
            button.ToolTip = Lang.T("ابدأ");
            button.MouseLeftButtonUp += (_, _) =>
            {
                if (StartMenu.Running) StartMenu.Toggle();   // Wibn's Start menu, if it's on
                else PressKeys(VK_LWIN);                       // else Windows' own
            };
            TaskbarHost.StartChanged += OnStartChanged;
            return button;
        }

        // ---- The Start button's own icon: a rounded square with an arrow up. With a Start menu open (Wibn's or
        // Windows') on this bar's screen, the square fills white and the arrow turns down (it closes it); closed,
        // back as it was. Drawn, not a picture: sharp at any size. A chosen picture only gives a small bounce.

        private Border? _iconBox;
        private System.Windows.Shapes.Path? _iconArrow;
        private readonly RotateTransform _iconTurn = new();
        private readonly ScaleTransform _iconPress = new(1, 1);
        private readonly SolidColorBrush _iconFill = new(Colors.Transparent), _iconInk = new(Colors.White);
        private bool _startShown;

        private FrameworkElement StartIcon()
        {
            _iconArrow = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 9,17.5 L 15,11.5 L 21,17.5"),
                Stroke = _iconInk, StrokeThickness = 2.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _iconTurn,
                Width = 30, Height = 30,
            };
            _iconBox = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(8.5),
                BorderBrush = Brushes.White, BorderThickness = new Thickness(2.2), Background = _iconFill,
            };
            var grid = new Grid { Width = 30, Height = 30 };
            grid.Children.Add(_iconBox);
            grid.Children.Add(_iconArrow);
            return new Viewbox
            {
                Child = grid, Width = _look.Icon * 1.0, Height = _look.Icon * 1.0,   // as big as the apps' icons
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _iconPress,
            };
        }

        /// <summary>A Start menu opened on a screen, or closed (zero): the icon follows, for this bar's screen.</summary>
        private void OnStartChanged(IntPtr screen)
        {
            bool open = screen != IntPtr.Zero && screen == Monitor;
            if (open == _startShown) return;
            _startShown = open;
            bool animate = SystemParameters.ClientAreaAnimation;
            var time = TimeSpan.FromMilliseconds(animate ? 280 : 0);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
            if (_iconBox != null)
            {
                // Open: filled white, the arrow dark and turned down. Closed: an outline, the arrow white and up.
                _iconFill.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(open ? Colors.White : Colors.Transparent, time) { EasingFunction = ease });
                _iconInk.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(open ? Color.FromRgb(0x0B, 0x0B, 0x0D) : Colors.White, time) { EasingFunction = ease });
                _iconTurn.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(open ? 180 : 0, time) { EasingFunction = ease });
            }
            if (!animate) return;
            // A small press: a little smaller, then back (the same for a chosen picture).
            var press = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
            press.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(0.86, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110))));
            press.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)))
                { EasingFunction = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.5 } });
            _iconPress.BeginAnimation(ScaleTransform.ScaleXProperty, press);
            _iconPress.BeginAnimation(ScaleTransform.ScaleYProperty, press);
        }

        /// <summary>The picture chosen for the Start button, or null (its own icon then).</summary>
        private static ImageSource? StartPicture()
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
                    image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;   // a new picture in the same file shows
                    image.DecodePixelWidth = 96;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
                catch (Exception ex) { CrashLog.Write("taskbar start icon", ex); }
            }
            return null;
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

        // ---- Dragging an app to another place ----------------------------------------------------------

        private AppButton? _pressed, _dragged;
        private Point _pressAt;
        private bool _appsChangedWhileDragging;

        private void OnAppsChanged()
        {
            // An app opening or closing while one is dragged: the bar is made again after it's dropped.
            if (_dragged != null) { _appsChangedWhileDragging = true; return; }
            BuildApps();
        }

        private void OnAppsPress(object sender, MouseButtonEventArgs e)
        {
            if (_ending) return;
            _pressed = FindButton(e.OriginalSource as DependencyObject);
            _pressAt = e.GetPosition(_apps);
        }

        private void OnAppsDrag(object sender, MouseEventArgs e)
        {
            if (_pressed == null || e.LeftButton != MouseButtonState.Pressed) { _pressed = null; return; }
            var at = e.GetPosition(_apps);
            if (_dragged == null)
            {
                // A drag starts once the mouse has moved a little with the button held (a click doesn't move it).
                if (Math.Abs(at.X - _pressAt.X) < SystemParameters.MinimumHorizontalDragDistance * 2) return;
                _dragged = _pressed;
                _grabX = _pressAt.X - _buttons.IndexOf(_dragged) * _slot;   // where on the icon it was held
                MagnifyAt(null);
                CompositionTarget.Rendering -= OnMagnifyFrame;
                foreach (var b in _buttons) b.SetGrow(1, 0);
                _dragged.Opacity = 0.75;
                _apps.CaptureMouse();
            }
            // Its place is the slot under the middle of the icon being held.
            double middle = at.X - _grabX + _slot / 2;
            int to = Math.Clamp((int)Math.Floor(middle / _slot), 0, _buttons.Count - 1);
            int from = _buttons.IndexOf(_dragged);
            if (from >= 0 && to != from)
            {
                // The others glide to their new places, from where they were.
                var before = _buttons.ToDictionary(b => b, b => _buttons.IndexOf(b));
                _buttons.RemoveAt(from);
                _buttons.Insert(to, _dragged);
                _apps.Children.Remove(_dragged);
                _apps.Children.Insert(to, _dragged);
                for (int i = 0; i < _buttons.Count; i++)
                {
                    var b = _buttons[i];
                    if (b != _dragged && before[b] != i) b.GlideFrom((before[b] - i) * _slot);
                }
            }
            // The one held follows the mouse exactly (from its new place).
            _dragged.FollowAt(at.X - _grabX - _buttons.IndexOf(_dragged) * _slot);
            e.Handled = true;
        }

        private void OnAppsDrop(object sender, MouseButtonEventArgs e)
        {
            if (_dragged == null) { _pressed = null; return; }
            e.Handled = true;   // a drop isn't a click on the app
            _apps.ReleaseMouseCapture();   // → EndDrag
        }

        private double _grabX;

        private bool _ending;

        private void EndDrag(bool commit)
        {
            if (_dragged == null || _ending) return;
            _ending = true;
            var dragged = _dragged;
            _pressed = null;
            dragged.Opacity = 1;
            // It glides into its place, then the new order is kept (and the bar made again in it).
            dragged.GlideHome(() =>
            {
                _dragged = null;
                _ending = false;
                if (commit)
                {
                    // The apps in the "more" list keep their places after the ones on the bar.
                    var order = _buttons.Select(b => b.App).Concat(_hidden.Select(b => b.App)).ToList();
                    TaskbarApps.Reorder(order);   // → Changed → the bar is made again in this order
                }
                else if (_appsChangedWhileDragging) BuildApps();
                _appsChangedWhileDragging = false;
            });
        }

        private static AppButton? FindButton(DependencyObject? d)
        {
            while (d != null && d is not AppButton) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as AppButton;
        }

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
            // The app in use is big (as big as magnify makes an icon): the new one grows, the last one goes back.
            if (_maxGrow > 1)
            {
                CompositionTarget.Rendering -= OnMagnifyFrame;
                CompositionTarget.Rendering += OnMagnifyFrame;
            }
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
                return RawMaxDock() - start - right - 4;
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
                Glass.Refresh(_dock.Child);   // the lit edge takes the icons' colors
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
                // The app whose window is in use: as big as the icon under the mouse, all the time. Only it:
                // the icons beside it keep their size (no reach around it, as the mouse has).
                if (_buttons[i].Active) target = _maxGrow;
                double now = _buttons[i].Grow;
                double next = now + (target - now) * 0.3;
                if (Math.Abs(next - target) < 0.004) next = target; else moving = true;
                scales[i] = next;
            }
            // Each icon grows where it is (up from its bottom). They don't push the others aside:
            // pushing moved every icon on the bar, also the ones far from the mouse.
            for (int i = 0; i < n; i++) _buttons[i].SetGrow(scales[i], 0);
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
                TaskbarSettings.DockExtra = (int)Math.Round(_dock.Width - MinDockWidth());
            };
            return grip;
        }

        /// <summary>As narrow as the dock can be: everything in it fits.</summary>
        private double MinDockWidth()
        {
            _dockContent.Measure(new Size(double.PositiveInfinity, _look.BarHeight));
            return _dockContent.DesiredSize.Width + 2;   // + its border
        }

        private double MaxDockWidth()
        {
            return Math.Max(MinDockWidth(), RawMaxDock());
        }

        /// <summary>The widest the dock may be on this screen: centered, clear of the separate clock on both sides.</summary>
        private double RawMaxDock()
        {
            // As wide as the screen less a small space at each side (the same the widgets keep), and, with
            // the clock apart, clear of it on both sides (the dock stays in the middle).
            double clock = _clockZone != null ? MeasureWidth(_clockZone) + TaskbarLook.EdgeMargin : 0;
            return ActualWidth - 2 * TaskbarLook.EdgeMargin - 2 * clock;
        }

        private StackPanel? _rightGroup;   // Mac: the separate clock, at the right end

        /// <summary>Mac: the dock at its saved width (never narrower than its content); Windows: across the screen.</summary>
        private void FitDock()
        {
            if (!_look.Mac || ActualWidth <= 0) return;
            // As wide as its content plus the room you dragged it to: an app opening or closing makes it
            // wider or narrower by that app, and the room at the sides stays as it was.
            double min = MinDockWidth();
            _dock.Width = Math.Clamp(min + TaskbarSettings.DockExtra, min, MaxDockWidth());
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
            Glass.Refresh(_clockBar?.Child);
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
        // A second on the icon: its windows' previews (TaskPreview). Once, restarted each time the mouse comes.
        private readonly System.Windows.Threading.DispatcherTimer _hoverSoon = new() { Interval = TimeSpan.FromSeconds(1) };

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
            _hoverSoon.Tick += (_, _) => { _hoverSoon.Stop(); if (IsMouseOver && App.Running) TaskPreview.Open(this); };
            MouseEnter += (_, _) =>
            {
                if (!look.Mac) _back.Background = look.Hover;
                TaskPreview.Entered(this);   // previews open for another icon: they move here at once
                if (App.Running && !TaskPreview.IsOpenFor(this)) _hoverSoon.Start();
            };
            MouseLeave += (_, _) =>
            {
                _hoverSoon.Stop();
                TaskPreview.Left();
                Refresh(TaskbarHost.Foreground);
            };
            MouseUp += OnMouseUp;
            MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                _hoverSoon.Stop();
                TaskPreview.Close();
                FillMenu();
                _menu.PlacementTarget = this;
                GlassMenu.OpenMenu(_menu);
            };
        }

        private void SetIcon()
        {
            // Underneath: the app's own icon (from its program or Start menu entry).
            // The window's own icon only when the app's isn't known: a window gives at most 32 px (Windows'
            // own taskbar gets it bigger by asking the app), so on top of the sharp app icon it looked blurry.
            TaskbarApps.IconOf(App, icon =>
            {
                _fallback.Source = icon;
                _image.Visibility = icon != null ? Visibility.Collapsed : Visibility.Visible;
            });
            // The window's icon (Store apps too), from ManagedShell; while a window has none, the one underneath shows.
            if (App.Running) _image.SetBinding(Image.SourceProperty, new Binding("Icon") { Source = App.Windows[0] });
        }

        public void Refresh(IntPtr front)
        {
            bool running = App.Running;
            bool active = running && App.Windows.Any(w => TaskbarApps.HandleOf(w) == front);
            Active = active;
            bool attention = running && App.Windows.Any(w => TaskbarApps.Prop(w, "State")?.ToString() == "Flashing");
            _mark.Visibility = running ? Visibility.Visible : Visibility.Hidden;
            ((Shape)_mark).Fill = attention ? _look.Attention : active ? _look.Accent : _look.Muted;
            if (!_look.Mac) _mark.Width = active ? 16 : 6;
            if (!_look.Mac) _back.Background = IsMouseOver ? _look.Hover : active ? _look.Active : Brushes.Transparent;
            // Open: no name on the icon, the previews show it with each window. Pinned and closed (no previews): its name.
            ToolTip = running ? null : App.Name;
        }

        // ---- Moving while being dragged / making room ------------------------------------------------------

        private static readonly System.Windows.Media.Animation.IEasingFunction Glide =
            new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };

        /// <summary>It was just put in a new place: it slides there from where it was (offset in DIP).</summary>
        public void GlideFrom(double offset)
        {
            double from = _shift.X + offset;   // from where it is now (it may still be gliding)
            _shift.BeginAnimation(TranslateTransform.XProperty, null);
            _shift.X = 0;
            if (!SystemParameters.ClientAreaAnimation) return;
            _shift.BeginAnimation(TranslateTransform.XProperty,
                new System.Windows.Media.Animation.DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = Glide, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        }

        /// <summary>Held by the mouse: this far from its place.</summary>
        public void FollowAt(double offset)
        {
            _shift.BeginAnimation(TranslateTransform.XProperty, null);
            _shift.X = offset;
        }

        /// <summary>Let go: back into its place, then <paramref name="done"/>.</summary>
        public void GlideHome(Action done)
        {
            double from = _shift.X;
            _shift.BeginAnimation(TranslateTransform.XProperty, null);
            _shift.X = 0;
            if (!SystemParameters.ClientAreaAnimation || Math.Abs(from) < 0.5) { done(); return; }
            var home = new System.Windows.Media.Animation.DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = Glide, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            home.Completed += (_, _) => done();
            _shift.BeginAnimation(TranslateTransform.XProperty, home);
        }

        /// <summary>The room it has on the bar (less when many apps must fit).</summary>
        public void SetSlot(double width) => Width = width;

        /// <summary>One of its windows is the one in use (in front).</summary>
        public bool Active { get; private set; }

        /// <summary>Magnify: the icon's size and how far it moves aside.</summary>
        public void SetGrow(double scale, double shift)
        {
            Grow = scale;
            _scale.ScaleX = _scale.ScaleY = scale;
            _shift.X = shift;
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            _hoverSoon.Stop();
            TaskPreview.Close();   // a click does what it does; the previews go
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
                // Always on top: its windows stay over every other window (ticked while they are), until it's
                // unticked. Windows keeps it for the window itself ("topmost"), as long as the window is open.
                var handles = App.Windows.Select(TaskbarApps.HandleOf).Where(h => h != IntPtr.Zero).ToList();
                var onTop = new MenuItem
                {
                    Header = Lang.T("خلها فوق كل النوافذ"), Tag = "box", IsCheckable = true,
                    IsChecked = handles.Count > 0 && handles.All(h => (ExStyle(h) & 0x8 /* WS_EX_TOPMOST */) != 0),
                };
                onTop.Click += (_, _) =>
                {
                    bool up = onTop.IsChecked;
                    foreach (var h in handles)
                    {
                        // (An app run as administrator doesn't let Wibn change its windows: Windows refuses.)
                        if (!SetWindowPos(h, up ? HWND_TOPMOST : new IntPtr(-2) /* NOTOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE))
                            CrashLog.Write("always on top", new System.ComponentModel.Win32Exception());
                    }
                    if (up && handles.Count > 0) Activate(handles[0]);
                };
                menu.Items.Add(onTop);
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
