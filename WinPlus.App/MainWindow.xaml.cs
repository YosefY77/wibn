using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPlus
{
    public partial class MainWindow : Window
    {
        private bool _loading = true;
        private bool _closeForReal;

        public event EventHandler? Hidden;

        /// <summary>
        /// The title bar black like the window (Windows 11: its color, its text, its edge; Windows 10 takes the dark
        /// mode only), so the whole window is one black piece.
        /// </summary>
        private void BlackTitleBar()
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int dark = 1, caption = 0x00000000 /* black */, text = 0x00F7F5F5, edge = 0x001F1C1C;
                DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
                DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, ref caption, sizeof(int));
                DwmSetWindowAttribute(hwnd, 36 /* DWMWA_TEXT_COLOR */, ref text, sizeof(int));
                DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref edge, sizeof(int));
                int round = 2;   // DWMWCP_ROUND: Windows 11's rounded corners, kept with our own title bar
                DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // ---- The window's own title bar --------------------------------------------------------------------

        private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();   // (the usual close: to the tray or quit, as set)

        /// <summary>
        /// Maximized, a window without Windows' frame reaches past the screen's edges by its frame's width: the
        /// content keeps that much away from them. And the maximize button shows "restore".
        /// </summary>
        private void OnWindowState()
        {
            bool max = WindowState == WindowState.Maximized;
            Shell.Margin = max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.FixedFrameVerticalBorderWidth,
                                               SystemParameters.WindowResizeBorderThickness.Top + SystemParameters.FixedFrameHorizontalBorderHeight,
                                               SystemParameters.WindowResizeBorderThickness.Right + SystemParameters.FixedFrameVerticalBorderWidth,
                                               SystemParameters.WindowResizeBorderThickness.Bottom + SystemParameters.FixedFrameHorizontalBorderHeight)
                               : new Thickness(0);
            MaxButton.Content = max ? "\uE923" : "\uE922";
        }

        /// <summary>A page shown: from a little lower and clear to its place, in 0.2 s (not with Windows' animations off).</summary>
        private static void Arrive(FrameworkElement page)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var shift = new TranslateTransform(0, 10);
            page.RenderTransform = shift;
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(220);
            shift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, time) { EasingFunction = ease });
            page.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time) { EasingFunction = ease });
        }

        public MainWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => BlackTitleBar();
            StateChanged += (_, _) => OnWindowState();
            // Each page comes in with a short fade and rise when it's shown.
            foreach (UIElement page in PagesGrid.Children)
                if (page is FrameworkElement f) f.IsVisibleChanged += (_, e) => { if (e.NewValue is true) Arrive(f); };
            // Pages keep one calm column in the middle, however wide the window gets.
            foreach (UIElement page in PagesGrid.Children)
                if (page is ScrollViewer { Content: FrameworkElement body } && double.IsInfinity(body.MaxWidth)) body.MaxWidth = 1040;
            Help.AddButtons(this, AllPages);   // a "!" next to every page's title

            StartupBox.IsChecked = SettingsStore.StartWithWindows;
            WindowPinBox.IsChecked = WindowPin.Enabled;
            CloseButtonBox.SelectedIndex = SettingsStore.CloseButton;
            UpdateDateKey();
            LanguageBox.SelectedIndex = Lang.English ? 1 : 0;
            AccentHost.Content = AccentColor.Picker();   // the app's color: a swatch that opens the color wheel
            _languageReady = true;

            VersionText.Text = "Wibn " + UpdateChecker.CurrentText;
            if (!Suggestions.Ready) SuggestionSection.Visibility = SuggestionRow.Visibility = Visibility.Collapsed;
            BuildFeatureList();
            SetupSideMenu();
            SetupSearch();

            _loading = false;
            ShowPage("home");
        }

        private bool _opening;   // OpenPage is selecting the side-menu item: it shows the exact page itself

        /// <summary>Shows a page, selecting its side-menu item (found by its key).</summary>
        public void OpenPage(string key)
        {
            static System.Windows.Controls.RadioButton? FindNav(DependencyObject root, string key)
            {
                foreach (var child in System.Linq.Enumerable.OfType<DependencyObject>(LogicalTreeHelper.GetChildren(root)))
                {
                    if (child is System.Windows.Controls.RadioButton { CommandParameter: string k } r && k == key) return r;
                    if (FindNav(child, key) is { } found) return found;
                }
                return null;
            }
            if (FindNav(this, NavKey(key)) is { } item) { _opening = true; item.IsChecked = true; _opening = false; }
            ShowPage(key);
        }


        // ---- Features (Settings → المزايا) ----------------------------------------

        /// <summary>A feature's icon: the one of its page in the side menu.</summary>
        private string FeatureGlyph(Features.Feature f)
        {
            foreach (var r in System.Linq.Enumerable.OfType<System.Windows.Controls.RadioButton>(SideList.Children))
                if (r.CommandParameter is string k && System.Array.Exists(f.NavKeys, n => NavKey(n) == k) && r.Tag is string g) return g;
            return "\uE713";
        }

        private void BuildFeatureList()
        {
            FeatureGrid.Children.Clear();
            foreach (var f in Features.All)
            {
                var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = Features.IsOn(f.Id) };
                DockPanel.SetDock(box, Dock.Right);
                var desc = new TextBlock { Text = f.Description, Style = (Style)FindResource("RowDesc") };
                var progress = new ProgressBar
                {
                    Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed,
                    Foreground = (System.Windows.Media.Brush)FindResource("Accent"),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3A, 0x3D, 0x44)),
                    BorderThickness = new Thickness(0),
                };
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = f.Name, Style = (Style)FindResource("RowTitle") });
                text.Children.Add(desc);
                text.Children.Add(progress);
                var dock = new DockPanel();
                dock.Children.Add(box);
                dock.Children.Add(new TextBlock { Text = FeatureGlyph(f), Style = (Style)FindResource("RowIcon") });
                dock.Children.Add(text);
                FeatureGrid.Children.Add(new Border { Style = (Style)FindResource("Row"), Margin = new Thickness(3, 0, 3, 6), Child = dock });

                box.Click += async (_, _) =>
                {
                    bool on = box.IsChecked == true;
                    Features.Set(f.Id, on);
                    ApplyFeatureVisibility();
                    if (Application.Current is App app) app.ApplyFeatures();
                    // Turned on and it needs its extra download: get it now.
                    if (on && !Features.IsDownloaded(f))
                    {
                        box.IsEnabled = false;
                        progress.Visibility = Visibility.Visible;
                        desc.Text = Lang.T("جاري التحميل…");
                        try
                        {
                            await Features.DownloadAsync(f, new Progress<double>(v => progress.Value = v));
                            desc.Text = f.Description;
                        }
                        catch (Exception ex)
                        {
                            CrashLog.Write("feature download", ex);
                            desc.Text = Lang.T("ما تحمّل. بيحاول مرة ثانية لما تفتح الميزة.");
                        }
                        finally
                        {
                            box.IsEnabled = true;
                            progress.Visibility = Visibility.Collapsed;
                        }
                    }
                };
            }
        }

        /// <summary>The features changed from outside (the welcome): the list, the side menu and home again.</summary>
        internal void FeaturesChanged()
        {
            BuildFeatureList();
            ApplyFeatureVisibility();
            NavHome.IsChecked = true;
            ShowPage("home");
        }

        /// <summary>General settings → "ask me again": the welcome's question once more.</summary>
        private void OnAskAgain(object sender, RoutedEventArgs e) =>
            Welcome.Open(this, set => { if (set && Application.Current is App app) { app.ApplyFeatures(); FeaturesChanged(); _ = Features.DownloadMissingAsync(); } });

        /// <summary>Hides the side-menu entries of features that are off.</summary>
        private void ApplyFeatureVisibility()
        {
            TextBlock? header = null;
            bool anyInGroup = false, folded = false;
            void CloseGroup() { if (header != null) header.Visibility = anyInGroup ? Visibility.Visible : Visibility.Collapsed; }
            foreach (var child in SideList.Children)
            {
                if (child is TextBlock group)
                {
                    CloseGroup();
                    header = group;
                    anyInGroup = false;
                    folded = group.Tag is string g && SidePrefs.IsCollapsed(g);
                    UpdateGroupArrow(group, folded);
                }
                else if (child is RadioButton { CommandParameter: string key } nav)
                {
                    bool on = NavOn(key) && !SidePrefs.IsHidden(key);
                    nav.Visibility = on && !folded ? Visibility.Visible : Visibility.Collapsed;
                    if (on) anyInGroup = true;
                    if (!on && nav.IsChecked == true) NavGeneral.IsChecked = true;
                }
                else if (child is RadioButton { CommandParameter: null, DataContext: string rowId } fav)
                {
                    // A favorite's shortcut (a page, or an option inside one): shown while its page and itself are.
                    string page = RowPage(rowId);
                    bool on = Features.IsNavOn(page) && !SidePrefs.IsHidden(page) && !SidePrefs.IsHidden(rowId);
                    fav.Visibility = on && !folded ? Visibility.Visible : Visibility.Collapsed;
                    if (on) anyInGroup = true;
                }
            }
            CloseGroup();
        }

        // ---- Updates ------------------------------------------------------------------

        private UpdateChecker.Release? _release;

        internal void ShowUpdate(UpdateChecker.Release release)
        {
            _release = release;
            UpdateTitle.Text = Lang.F("نسخة جديدة: {0}", release.Tag);
            UpdateSub.Text = Lang.F("عندك {0}", UpdateChecker.CurrentText);
            UpdateText.Text = Lang.F("فيه نسخة جديدة: {0}", release.Tag);
            IgnoreUpdateButton.Visibility = release.Forced ? Visibility.Collapsed : Visibility.Visible;   // an urgent fix can't be ignored
            UpdateBar.Visibility = Visibility.Visible;
        }

        private async void OnUpdateNow(object sender, RoutedEventArgs e)
        {
            if (_release == null) return;
            UpdateNowButton.IsEnabled = false;
            UpdateSub.Text = Lang.T("جاري التحميل…");
            try
            {
                await UpdateChecker.InstallAsync(_release,
                    new Progress<double>(v => UpdateSub.Text = Lang.F("جاري التحميل… {0:P0}", v)), default);
                UpdateSub.Text = Lang.T("جاري التثبيت، البرنامج بيرجع يشتغل لحاله…");
                if (Application.Current is App app) app.ExitForUpdate();
            }
            catch (Exception ex)
            {
                CrashLog.Write("update", ex);
                UpdateSub.Text = Lang.T("ما تحمّل التحديث. جرّب بعدين.");
                UpdateNowButton.IsEnabled = true;
            }
        }

        private void OnWhatsNew(object sender, RoutedEventArgs e) => WhatsNew.Show(this);

        private void OnIgnoreUpdate(object sender, RoutedEventArgs e)
        {
            if (_release != null) UpdateChecker.IgnoredVersion = _release.Tag;
            UpdateBar.Visibility = Visibility.Collapsed;
            UpdateText.Text = Lang.T("تجاهلت النسخة ") + _release?.Tag + Lang.T(". تقدر تحدّث من \"تحقق الحين\".");
        }

        private async void OnCheckUpdate(object sender, RoutedEventArgs e)
        {
            CheckUpdateButton.IsEnabled = false;
            UpdateText.Text = Lang.T("جاري التحقق…");
            var release = await UpdateChecker.CheckAsync(includeIgnored: true);
            CheckUpdateButton.IsEnabled = true;
            if (release != null) ShowUpdate(release);
            else UpdateText.Text = Lang.T("عندك آخر نسخة.");
        }

        public void CloseForReal()
        {
            _closeForReal = true;
            Close();
        }

        // ---- Navigation (PowerToys-style sidebar) ------------------------------

        private BigFilesView? _bigView;
        private TempCleanView? _tempView;
        private DuplicatesView? _dupView;
        private HotkeysPage? _hotkeysPage;
        private DesktopPage? _desktopPage;
        private RamView? _ramView;
        private FileLockPage? _lockPage;
        private StartupPage? _startupPage;
        private DownloadsPage? _downloadsPage;
        private ConvertPage? _convertPage;
        private ToolPage? _resizePage, _compressPage;
        private VideoPage? _videoPage;
        private AudioVideoPage? _audioVideoPage;
        private VideoEditPage? _videoEditPage;
        private UninstallPage? _uninstallPage;
        private DiscordPage? _discordPage;
        private StartMenuPage? _startMenuPage;
        private TaskbarPage? _taskbarPage;
        private WidgetsPage? _widgetsPage;
        private CapturePage? _capturePage;
        private IslandPage? _islandPage;
        private ThemePage? _themePage;
        private SpecsPage? _specsPage;
        private GameModePage? _gamePage;
        private AnimationsPage? _animPage;
        private WallpapersPage? _wallpapersPage;

        private FrameworkElement[] AllPages => new FrameworkElement[]
        {
            PageHome, PageDesktop, PageBig, PageTemp, PageDup, PageHotkeys, PageRam, PageLock, PageStartup, PageUninstall, PageStartMenu, PageTaskbar, PageWidgets, PageIsland, PageTheme, PageDownloads, PageConvert, PageResize, PageCompress, PageAudioVideo, PageVideoEdit, PageVideo, PageCapture, PageSpecs, PageGame, PageAnim, PageWallpapers, PageDiscord, PageGeneral,
        };

        private void OnNavChanged(object sender, RoutedEventArgs e)
        {
            if (PageGeneral == null || _opening) return;  // during startup; OpenPage shows the page itself
            if (sender is RadioButton { CommandParameter: string key }) ShowPage(PartToShow(key));
        }

        /// <param name="quiet">Built for the search: no tabs, not counted as opened.</param>
        private void ShowPage(string key, bool quiet = false)
        {
            key = PageFor(key);
            // Heavy pages are built only when first opened, so they cost nothing until then.
            FrameworkElement page = key switch
            {
                "big" => Build(PageBig, () => BigHost.Content = _bigView ??= new BigFilesView()),
                "clean" => Build(PageTemp, () => TempHost.Content = _tempView ??= new TempCleanView()),
                "dup" => Build(PageDup, () => DupHost.Content = _dupView ??= new DuplicatesView()),
                "hotkeys" => Build(PageHotkeys, () => HotkeysHost.Content = _hotkeysPage ??= new HotkeysPage()),
                "desktop" => Build(PageDesktop, () => DesktopHost.Content = _desktopPage ??= new DesktopPage()),
                "ram" => Build(PageRam, () => RamHost.Content = _ramView ??= new RamView()),
                "lock" => Build(PageLock, () => LockHost.Content = _lockPage ??= new FileLockPage()),
                "startup" => Build(PageStartup, () => StartupHost.Content = _startupPage ??= new StartupPage()),
                "uninstall" => Build(PageUninstall, () => UninstallHost.Content = _uninstallPage ??= new UninstallPage()),
                "startmenu" => Build(PageStartMenu, () => StartMenuHost.Content = _startMenuPage ??= new StartMenuPage()),
                "wibnbar" => Build(PageTaskbar, () => TaskbarHostPage.Content = _taskbarPage ??= new TaskbarPage()),
                "deskwidgets" => Build(PageWidgets, () => WidgetsHostPage.Content = _widgetsPage ??= new WidgetsPage()),
                "island" => Build(PageIsland, () => IslandHostPage.Content = _islandPage ??= new IslandPage()),
                "theme" => Build(PageTheme, () => ThemeHost.Content = _themePage ??= new ThemePage()),
                "downloads" => Build(PageDownloads, () => DownloadsHost.Content = _downloadsPage ??= new DownloadsPage()),
                "convert" => Build(PageConvert, () => ConvertHost.Content = _convertPage ??= new ConvertPage()),
                "resize" => Build(PageResize, () => ResizeHost.Content = _resizePage ??= new ToolPage(MediaTools.Mode.Resize)),
                "compress" => Build(PageCompress, () => CompressHost.Content = _compressPage ??= new ToolPage(MediaTools.Mode.Compress)),
                "audiovideo" => Build(PageAudioVideo, () => AudioVideoHost.Content = _audioVideoPage ??= new AudioVideoPage()),
                "videoedit" => Build(PageVideoEdit, () => VideoEditHost.Content = _videoEditPage ??= new VideoEditPage()),
                "video" => Build(PageVideo, () => VideoHost.Content = _videoPage ??= new VideoPage()),
                "capture" => Build(PageCapture, () => CaptureHost.Content = _capturePage ??= new CapturePage()),
                "specs" => Build(PageSpecs, () => SpecsHost.Content = _specsPage ??= new SpecsPage()),
                "game" => Build(PageGame, () => GameHost.Content = _gamePage ??= new GameModePage()),
                "anim" => Build(PageAnim, () => AnimHost.Content ??= _animPage ??= new AnimationsPage()),
                "wallpapers" => Build(PageWallpapers, () => WallpapersHost.Content ??= _wallpapersPage ??= new WallpapersPage()),
                "discord" => Build(PageDiscord, () => DiscordHost.Content = _discordPage ??= new DiscordPage()),
                "general" => PageGeneral,
                _ => Build(PageHome, () => HomeHost.Content = new HomePage(PageName, PageGlyph, OpenPage,
                         k => NavOn(k) && !SidePrefs.IsHidden(k), () => FindWindow.Open())),   // built again each time: features may have changed
            };
            foreach (var p in AllPages)
            {
                p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            }
            if (quiet) return;
            ShowTabs(key);
            CountUse(NavKey(key));
        }

        private static FrameworkElement Build(FrameworkElement page, Action create)
        {
            create();
            return page;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_closeForReal)
            {
                e.Cancel = true;
                // The X: ask (by default) whether to close Wibn or keep it running beside the clock.
                // Not while Windows is shutting down / signing out: then nothing must wait on a question.
                if (!App.IsSessionEnding)
                {
                    int pick = SettingsStore.CloseButton;
                    if (pick == 0)
                    {
                        var answer = CloseDialog.Ask(this);
                        if (answer == CloseDialog.Choice.Cancel) return;
                        pick = answer == CloseDialog.Choice.Exit ? 2 : 1;
                    }
                    if (pick == 2)
                    {
                        Dispatcher.BeginInvoke(new Action(() => ((App)Application.Current).ExitFromUser()));
                        return;
                    }
                }
                Hide();
                // Free the scan results; the page is rebuilt next time.
                // Free the heavy pages; they are rebuilt next time.
                _bigView?.Release();
                _dupView?.Release();
                _bigView = null; _tempView = null; _dupView = null; _hotkeysPage = null; _desktopPage = null;
                DesktopHost.Content = null;
                _ramView?.Release();
                _ramView = null;
                RamHost.Content = null;
                _lockPage = null;
                LockHost.Content = null;
                _startupPage = null;
                StartupHost.Content = null;
                _downloadsPage = null;
                DownloadsHost.Content = null;
                _convertPage = null;
                ConvertHost.Content = null;
                _resizePage = null; _compressPage = null;
                ResizeHost.Content = null;
                CompressHost.Content = null;
                _videoPage = null;
                VideoHost.Content = null;
                _capturePage = null;
                CaptureHost.Content = null;
                BigHost.Content = null;
                TempHost.Content = null;
                DupHost.Content = null;
                HotkeysHost.Content = null;
                NavHome.IsChecked = true;   // next time it opens on the home tiles
                ShowPage("home");
                Hidden?.Invoke(this, EventArgs.Empty);
            }
            base.OnClosing(e);
        }

        private bool _languageReady;

        private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_languageReady) return;
            bool english = LanguageBox.SelectedIndex == 1;
            if (english == Lang.English) return;
            Lang.Save(english);
            var answer = MessageBox.Show(this,
                english ? "Wibn needs to restart to switch to English. Restart now?"
                        : "يحتاج Wibn إلى إعادة التشغيل ليصبح بالعربية. هل أعيد التشغيل الآن؟",
                "Wibn", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes,
                english ? MessageBoxOptions.None : MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            if (answer == MessageBoxResult.Yes) ((App)Application.Current).RestartApp();
        }

        /// <summary>The developer's support page (PayPal), in the browser.</summary>
        internal const string SupportUrl = "https://paypal.me/YosefY7";

        private void OnSupport(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SupportUrl) { UseShellExecute = true }); }
            catch (Exception ex) { CrashLog.Write("support link", ex); }
        }

        private async void OnSendSuggestion(object sender, RoutedEventArgs e)
        {
            SuggestionSend.IsEnabled = false;
            SuggestionStatus.Text = Lang.T("يرسل…");
            try
            {
                var kind = SuggestionKind.SelectedIndex switch
                {
                    1 => Suggestions.Kind.Complaint,
                    2 => Suggestions.Kind.Bug,
                    _ => Suggestions.Kind.Suggestion,
                };
                string? problem = await Suggestions.Send(SuggestionBox.Text, kind);
                if (problem == null)
                {
                    SuggestionBox.Clear();
                    SuggestionStatus.Text = Lang.T("وصلت رسالتك، شكرًا!");
                }
                else SuggestionStatus.Text = problem;
            }
            finally { SuggestionSend.IsEnabled = true; }
        }

        private void OnExportSettings(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = Lang.T("احفظ إعدادات Wibn"), Filter = Lang.T("إعدادات Wibn") + " (*.wibn)|*.wibn",
                FileName = "Wibn " + DateTime.Now.ToString("yyyy-MM-dd") + ".wibn",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                SettingsTransfer.Export(dlg.FileName);
                MessageBox.Show(this, Lang.T("انحفظت الإعدادات. ما فيها رمز ربط الجوال ولا تسجيل دخولك لتحميل المقاطع."), "Wibn",
                                MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, Lang.MsgOptions);
            }
            catch (Exception ex)
            {
                CrashLog.Write("settings export", ex);
                MessageBox.Show(this, Lang.T("ما قدرت أحفظ الملف") + Environment.NewLine + ex.Message, "Wibn", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, Lang.MsgOptions);
            }
        }

        private void OnImportSettings(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Lang.T("جيب إعدادات Wibn"), Filter = Lang.T("إعدادات Wibn") + " (*.wibn)|*.wibn" };
            if (dlg.ShowDialog(this) != true) return;
            var answer = MessageBox.Show(this, Lang.T("الإعدادات اللي في الملف بتصير بدل إعداداتك الحين، وWibn بيعيد التشغيل. إعداداتك الحالية تنحفظ قبلها احتياط. أكمل؟"), "Wibn",
                                         MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, Lang.MsgOptions);
            if (answer != MessageBoxResult.Yes) return;
            string? problem = SettingsTransfer.Prepare(dlg.FileName);
            if (problem != null)
            {
                MessageBox.Show(this, problem, "Wibn", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, Lang.MsgOptions);
                return;
            }
            ((App)Application.Current).RestartApp();   // applied at the start, before anything reads a setting
        }

        private void OnResetSettings(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this, Lang.T("كل خيارات Wibn بترجع مثل أول ما ثبّته، وWibn بيعيد التشغيل. قوائمك (الاختصارات، الخلفيات، المثبّتة، الملفات المقفلة) واللغة والميزات تبقى. إعداداتك الحالية تنحفظ قبلها احتياط، وتقدر ترجعها من \"جيب من ملف\" (settings-backup.wibn). أكمل؟"), "Wibn",
                                         MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, Lang.MsgOptions);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                // What Wibn changed in Windows itself goes back now, while it still knows how.
                if (SelectionColor.Enabled) SelectionColor.Enabled = false;
                if (CursorTool.Enabled) { CursorTool.Reset(); CursorTool.Enabled = false; }
                SettingsTransfer.RequestReset();
            }
            catch (Exception ex)
            {
                CrashLog.Write("settings reset", ex);
                MessageBox.Show(this, Lang.T("ما قدرت أرجّع الإعدادات") + Environment.NewLine + ex.Message, "Wibn", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, Lang.MsgOptions);
                return;
            }
            ((App)Application.Current).RestartApp();   // applied at the start, before anything reads a setting
        }

        private void OnCloseButtonChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || CloseButtonBox.SelectedIndex < 0) return;
            SettingsStore.CloseButton = CloseButtonBox.SelectedIndex;
        }

        private void OnWindowPinChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            WindowPin.Enabled = WindowPinBox.IsChecked == true;
        }

        // ---- The date-conversion shortcut (General page) ----

        private bool _dateKeyCapturing;

        private void UpdateDateKey()
        {
            bool has = DateConvert.HasHotkey;
            if (!_dateKeyCapturing) DateKeyButton.Content = has ? DateConvert.HotkeyText : Lang.T("اختيار");
            DateKeyClear.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            bool failed = DateConvert.HotkeyFailed;
            DateKeyDesc.Text = failed ? Lang.T("⚠ برنامج ثاني ماخذ هذا الاختصار، اختر غيره")
                : Lang.T("حدد تاريخ بأي برنامج (مثل 15/9 أو 15/9/1447) أو حط الماوس عليه، واضغط الاختصار ويطلع لك بالهجري أو الميلادي. رقمين يعني اليوم والشهر، وثلاثة فيها السنة");
            if (failed) DateKeyDesc.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40));
            else DateKeyDesc.ClearValue(TextBlock.ForegroundProperty);
        }

        private void OnDateKeyClear(object sender, RoutedEventArgs e)
        {
            DateConvert.SetHotkey(0, 0);
            UpdateDateKey();
        }

        private void OnDateKeyPick(object sender, RoutedEventArgs e)
        {
            if (_dateKeyCapturing) return;
            _dateKeyCapturing = true;
            DateConvert.Pause();   // or pressing the current one would run it
            DateKeyButton.Content = Lang.T("اضغط الاختصار…");
            PreviewKeyDown += OnDateKeyCapture;
            Deactivated += OnDateKeyCancel;
        }

        private void EndDateKeyCapture()
        {
            PreviewKeyDown -= OnDateKeyCapture;
            Deactivated -= OnDateKeyCancel;
            _dateKeyCapturing = false;
            UpdateDateKey();
        }

        private void OnDateKeyCancel(object? sender, EventArgs e)
        {
            DateConvert.Refresh();
            EndDateKeyCapture();
        }

        private void OnDateKeyCapture(object sender, KeyEventArgs e)
        {
            if (!_dateKeyCapturing) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { OnDateKeyCancel(null, EventArgs.Empty); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                    or Key.LWin or Key.RWin or Key.None or Key.Tab)
                return;   // wait for the actual key

            uint mods = 0;
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control)) mods |= HotkeyManager.MOD_CONTROL;
            if (m.HasFlag(ModifierKeys.Alt)) mods |= HotkeyManager.MOD_ALT;
            if (m.HasFlag(ModifierKeys.Shift)) mods |= HotkeyManager.MOD_SHIFT;
            if (m.HasFlag(ModifierKeys.Windows) || Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
                mods |= HotkeyManager.MOD_WIN;

            bool alone = key >= Key.F1 && key <= Key.F24;
            if (!alone && (mods & (HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT | HotkeyManager.MOD_WIN)) == 0)
            {
                DateKeyButton.Content = Lang.T("لازم معه Ctrl أو Alt");
                return;
            }
            DateConvert.SetHotkey(mods, (uint)KeyInterop.VirtualKeyFromKey(key));
            EndDateKeyCapture();
        }

        private void OnStartupChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsStore.StartWithWindows = StartupBox.IsChecked == true;
        }
    }
}
