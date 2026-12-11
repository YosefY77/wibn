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

        public MainWindow()
        {
            InitializeComponent();
            Help.AddButtons(this, AllPages);   // a "!" next to every page's title

            StartupBox.IsChecked = SettingsStore.StartWithWindows;
            WindowPinBox.IsChecked = WindowPin.Enabled;
            UpdateDateKey();
            LanguageBox.SelectedIndex = Lang.English ? 1 : 0;
            _languageReady = true;
            ColorBox.IsChecked = SettingsStore.ColorEnabled;
            SetupColorPicker();
            ShowYearBox.IsChecked = SettingsStore.ShowYear;
            MagnifyBox.IsChecked = SettingsStore.Magnify;
            IndicatorBox.IsChecked = SettingsStore.IndicatorColor;
            TaskbarGlassBox.IsChecked = SettingsStore.TaskbarStyle == 1;
            TaskbarGlassSlider.Value = Math.Clamp(SettingsStore.TaskbarOpacity, 0, 90);
            TaskbarGlassText.Text = $"{(int)TaskbarGlassSlider.Value}%";
            AutoHideBox.IsChecked = TaskbarPlacement.AutoHideEnabled;
            CustomTaskbarHost.Content = new CustomTaskbarPage();
            InfoBarHost.Content = new InfoBarPage();

            VersionText.Text = "Wibn " + UpdateChecker.CurrentText;
            if (!Suggestions.Ready) SuggestionSection.Visibility = SuggestionRow.Visibility = Visibility.Collapsed;
            BuildFeatureList();
            SetupSideMenu();
            SetupSearch();

            _loading = false;
        }

        public void SetStatus(string text) => StatusText.Text = text;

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
            if (FindNav(this, key) is { } item) item.IsChecked = true;
            ShowPage(key);
        }

        /// <summary>Shows the Taskbar page (Wibn's taskbar → its settings).</summary>
        public void OpenTaskbarPage()
        {
            NavScroll.IsChecked = true;
            ShowPage("taskbar");
        }

        // ---- Features (Settings → المزايا) ----------------------------------------

        /// <summary>A feature's icon: the one of its page in the side menu.</summary>
        private string FeatureGlyph(Features.Feature f)
        {
            foreach (var r in System.Linq.Enumerable.OfType<System.Windows.Controls.RadioButton>(SideList.Children))
                if (r.CommandParameter is string k && System.Array.IndexOf(f.NavKeys, k) >= 0 && r.Tag is string g) return g;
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
                    bool on = Features.IsNavOn(key) && !SidePrefs.IsHidden(key);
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
        private CleanupPage? _binView;
        private HotkeysPage? _hotkeysPage;
        private DesktopPage? _desktopPage;
        private RamView? _ramView;
        private FileLockPage? _lockPage;
        private StartupPage? _startupPage;
        private DownloadsPage? _downloadsPage;
        private ConvertPage? _convertPage;
        private ToolPage? _resizePage, _compressPage, _archivePage;
        private VideoPage? _videoPage;
        private AudioVideoPage? _audioVideoPage;
        private VideoEditPage? _videoEditPage;
        private FindFilesView? _findView;
        private UninstallPage? _uninstallPage;
        private DiscordPage? _discordPage;
        private StartMenuPage? _startMenuPage;
        private CapturePage? _capturePage;
        private VolumePage? _volumePage;
        private WidgetsPage? _widgetsPage;
        private SpecsPage? _specsPage;
        private GameModePage? _gamePage;
        private AnimationsPage? _animPage;
        private WallpapersPage? _wallpapersPage;

        private FrameworkElement[] AllPages => new FrameworkElement[]
        {
            PageTaskbar, PageDesktop, PageBig, PageFind, PageTemp, PageDup, PageBin, PageHotkeys, PageRam, PageLock, PageStartup, PageUninstall, PageStartMenu, PageDownloads, PageConvert, PageResize, PageCompress, PageArchive, PageAudioVideo, PageVideoEdit, PageVideo, PageCapture, PageVolume, PageSpecs, PageGame, PageWidgets, PageGlass, PageAnim, PageWallpapers, PageDiscord, PageGeneral,
        };

        private void OnNavChanged(object sender, RoutedEventArgs e)
        {
            if (PageGeneral == null) return;  // during startup
            if (sender is RadioButton { CommandParameter: string key }) ShowPage(key);
        }

        private void ShowPage(string key)
        {
            // Heavy pages are built only when first opened, so they cost nothing until then.
            FrameworkElement page = key switch
            {
                "big" => Build(PageBig, () => BigHost.Content = _bigView ??= new BigFilesView()),
                "find" => Build(PageFind, () => FindHost.Content = _findView ??= new FindFilesView()),
                "temp" => Build(PageTemp, () => TempHost.Content = _tempView ??= new TempCleanView()),
                "dup" => Build(PageDup, () => DupHost.Content = _dupView ??= new DuplicatesView()),
                "bin" => Build(PageBin, () => BinHost.Content = _binView ??= new CleanupPage()),
                "hotkeys" => Build(PageHotkeys, () => HotkeysHost.Content = _hotkeysPage ??= new HotkeysPage()),
                "desktop" => Build(PageDesktop, () => DesktopHost.Content = _desktopPage ??= new DesktopPage()),
                "ram" => Build(PageRam, () => RamHost.Content = _ramView ??= new RamView()),
                "lock" => Build(PageLock, () => LockHost.Content = _lockPage ??= new FileLockPage()),
                "startup" => Build(PageStartup, () => StartupHost.Content = _startupPage ??= new StartupPage()),
                "uninstall" => Build(PageUninstall, () => UninstallHost.Content = _uninstallPage ??= new UninstallPage()),
                "startmenu" => Build(PageStartMenu, () => StartMenuHost.Content = _startMenuPage ??= new StartMenuPage()),
                "downloads" => Build(PageDownloads, () => DownloadsHost.Content = _downloadsPage ??= new DownloadsPage()),
                "convert" => Build(PageConvert, () => ConvertHost.Content = _convertPage ??= new ConvertPage()),
                "resize" => Build(PageResize, () => ResizeHost.Content = _resizePage ??= new ToolPage(MediaTools.Mode.Resize)),
                "compress" => Build(PageCompress, () => CompressHost.Content = _compressPage ??= new ToolPage(MediaTools.Mode.Compress)),
                "archive" => Build(PageArchive, () => ArchiveHost.Content = _archivePage ??= new ToolPage(MediaTools.Mode.Archive)),
                "audiovideo" => Build(PageAudioVideo, () => AudioVideoHost.Content = _audioVideoPage ??= new AudioVideoPage()),
                "videoedit" => Build(PageVideoEdit, () => VideoEditHost.Content = _videoEditPage ??= new VideoEditPage()),
                "video" => Build(PageVideo, () => VideoHost.Content = _videoPage ??= new VideoPage()),
                "capture" => Build(PageCapture, () => CaptureHost.Content = _capturePage ??= new CapturePage()),
                "volume" => Build(PageVolume, () => VolumeHost.Content = _volumePage ??= new VolumePage()),
                "widgets" => Build(PageWidgets, () => WidgetsHost.Content = _widgetsPage ??= new WidgetsPage()),
                "specs" => Build(PageSpecs, () => SpecsHost.Content = _specsPage ??= new SpecsPage()),
                "game" => Build(PageGame, () => GameHost.Content = _gamePage ??= new GameModePage()),
                "glass" => Build(PageGlass, () => GlassHost.Content ??= GlassSettings.Page()),
                "anim" => Build(PageAnim, () => AnimHost.Content ??= _animPage ??= new AnimationsPage()),
                "wallpapers" => Build(PageWallpapers, () => WallpapersHost.Content ??= _wallpapersPage ??= new WallpapersPage()),
                "discord" => Build(PageDiscord, () => DiscordHost.Content = _discordPage ??= new DiscordPage()),
                "general" => PageGeneral,
                _ => PageTaskbar,
            };
            foreach (var p in AllPages)
            {
                p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static FrameworkElement Build(FrameworkElement page, Action create)
        {
            create();
            return page;
        }

        // ---- Taskbar look ---------------------------------------------------------

        /// <summary>Glass taskbar: Windows' own blur under our color, see-through. Its own
        /// switch: the Liquid Glass page's main switch doesn't touch it.</summary>
        private void OnTaskbarGlassChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsStore.TaskbarStyle = TaskbarGlassBox.IsChecked == true ? 1 : 0;
            TaskbarInjector.SignalRefresh();
        }

        private readonly System.Windows.Threading.DispatcherTimer _glassTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };

        private void OnTaskbarGlassSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TaskbarGlassText == null) return;
            TaskbarGlassText.Text = $"{(int)TaskbarGlassSlider.Value}%";
            if (_loading) return;
            SettingsStore.TaskbarOpacity = (int)TaskbarGlassSlider.Value;
            if (TaskbarGlassBox.IsChecked != true) { TaskbarGlassBox.IsChecked = true; return; }  // moving it turns it on
            // The taskbar follows live, not on every single step.
            _glassTimer.Stop();
            _glassTimer.Tick -= OnGlassTimer;
            _glassTimer.Tick += OnGlassTimer;
            _glassTimer.Start();
        }

        private void OnGlassTimer(object? sender, EventArgs e)
        {
            _glassTimer.Stop();
            TaskbarInjector.SignalRefresh();
        }

        private void OnLookChanged(object sender, RoutedEventArgs e)
        {
            if (_loading || MagnifyBox == null) return;
            SettingsStore.Magnify = MagnifyBox.IsChecked == true;
            SettingsStore.IndicatorColor = IndicatorBox.IsChecked == true;
            SettingsStore.Enabled = SettingsStore.Magnify;  // magnify runs inside the taskbar-list engine
            TaskbarInjector.SignalRefresh();
        }

        private void OnShowYearChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsStore.ShowYear = ShowYearBox.IsChecked == true;
        }

        // ---- Auto-hide ----------------------------------------------

        private void OnAutoHideChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            TaskbarPlacement.AutoHideEnabled = AutoHideBox.IsChecked == true;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_closeForReal)
            {
                e.Cancel = true;
                Hide();
                // Free the scan results; the page is rebuilt next time.
                // Free the heavy pages; they are rebuilt next time.
                _bigView?.Release();
                _findView?.Release();
                _findView = null;
                FindHost.Content = null;
                _dupView?.Release();
                _bigView = null; _tempView = null; _dupView = null; _binView = null; _hotkeysPage = null; _desktopPage = null;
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
                _resizePage = null; _compressPage = null; _archivePage = null;
                ResizeHost.Content = null;
                CompressHost.Content = null;
                ArchiveHost.Content = null;
                _videoPage = null;
                VideoHost.Content = null;
                _capturePage = null;
                CaptureHost.Content = null;
                BigHost.Content = null;
                TempHost.Content = null;
                DupHost.Content = null;
                BinHost.Content = null;
                HotkeysHost.Content = null;
                NavScroll.IsChecked = true;
                Hidden?.Invoke(this, EventArgs.Empty);
            }
            base.OnClosing(e);
        }

        // ---- Taskbar color -------------------------------------------------

        // The taskbar follows the picker live; the timer keeps it from being
        // updated on every single mouse move.
        private readonly System.Windows.Threading.DispatcherTimer _colorTimer =
            new() { Interval = TimeSpan.FromMilliseconds(60) };
        private uint _pendingColor;

        private void SetupColorPicker()
        {
            Picker.Color = SettingsStore.Color;
            Picker.ColorChanged += argb =>
            {
                _pendingColor = argb;
                _colorTimer.Stop();
                _colorTimer.Start();
            };
            _colorTimer.Tick += (_, _) =>
            {
                _colorTimer.Stop();
                SettingsStore.Color = _pendingColor;
                if (ColorBox.IsChecked != true)
                {
                    ColorBox.IsChecked = true;  // picking a color turns the feature on
                }
                else
                {
                    TaskbarInjector.SignalRefresh();
                }
                if (Widgets.Back == Widgets.BackMode.Taskbar) Widgets.RefreshGlass();   // widgets in the taskbar's color follow it
            };
        }

        private void OnColorToggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsStore.ColorEnabled = ColorBox.IsChecked == true;
            TaskbarInjector.SignalRefresh();
            if (Widgets.Back == Widgets.BackMode.Taskbar) Widgets.RefreshGlass();
            _ = TaskbarInjector.EnsureStartMenuAsync();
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

        private async void OnReconnect(object sender, RoutedEventArgs e)
        {
            if (Application.Current is App app)
            {
                await app.ConnectAsync();
            }
        }

        public void ShowRestartButton(bool show)
        {
            RestartButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) NavGeneral.IsChecked = true;  // the button lives on that page
        }

        private async void OnRestartExplorer(object sender, RoutedEventArgs e)
        {
            RestartButton.IsEnabled = false;
            SetStatus(Lang.T("جاري إعادة تشغيل التاسك بار…"));
            await TaskbarInjector.RestartExplorerAsync();
            RestartButton.IsEnabled = true;
            if (Application.Current is App app)
            {
                await app.ConnectAsync();
            }
        }

        private void OnOpenLog(object sender, RoutedEventArgs e)
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinPlus", "taskbar.log");
            if (File.Exists(path))
            {
                ShellLauncher.Open(path);
            }
            else
            {
                SetStatus(Lang.T("ما فيه سجل للحين — الـDLL ما اشتغل داخل التاسك بار."));
            }
        }
    }
}
