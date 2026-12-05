using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>The "Uninstall programs" page: Microsoft Edge, Windows' built-in and Store apps, and desktop programs.</summary>
    internal sealed class UninstallPage : StackPanel
    {
        private readonly TextBox _search;
        private readonly TextBlock _summary;
        private readonly StackPanel _edge = new(), _apps = new(), _programs = new();
        private readonly TextBlock _appsHeader, _programsHeader;
        private readonly List<(Border Row, Uninstaller.App App)> _rows = new();
        private readonly List<(Uninstaller.App App, Button Button, TextBlock Reason)> _guarded = new();
        private readonly Border _unlockedBanner;
        private bool _loading, _keyHooked;

        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public UninstallPage()
        {
            // ---- Search + refresh
            _search = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = (Brush)Application.Current.FindResource("Fg"),
                CaretBrush = (Brush)Application.Current.FindResource("Fg"), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
            };
            var hint = new TextBlock { Text = Lang.T("ابحث عن برنامج…"), Style = St("RowDesc"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
            _search.TextChanged += (_, _) => { hint.Visibility = _search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; Filter(); };
            var searchGrid = new Grid();
            searchGrid.Children.Add(hint);
            searchGrid.Children.Add(_search);
            var searchBox = new Border
            {
                Background = (Brush)Application.Current.FindResource("RowBg"), BorderBrush = (Brush)Application.Current.FindResource("Line"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Child = searchGrid,
            };
            var refresh = new Button { Style = St("FlatButton"), Content = Lang.T("تحديث"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
            refresh.Click += async (_, _) => await LoadAsync();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(refresh, Dock.Right);
            top.Children.Add(refresh);
            top.Children.Add(searchBox);
            Children.Add(top);
            _summary = new TextBlock { Style = St("RowDesc"), Margin = new Thickness(2, 0, 0, 4) };
            Children.Add(_summary);
            Children.Add(Note(Lang.T("البرامج اللي عليها 🔒 محمي ما تنحذف، لأن حذفها يخرب ويندوز (أجزاء ويندوز نفسه، المتجر، الحماية، لغة الجهاز، التعريفات، وVisual C++ و.NET اللي برامج كثيرة تحتاجها). وقف بالماوس على \"محمي\" عشان تعرف السبب.")));
            Children.Add(Note(Lang.T("Ctrl + Shift + U يفك الحماية، على مسؤوليتك.")));

            // ---- Shown while protection is off
            var relock = new Button { Style = St("FlatButton"), Content = "🔒 " + Lang.T("رجّع الحماية"), Padding = new Thickness(14, 5, 14, 5), VerticalAlignment = VerticalAlignment.Center };
            relock.Click += (_, _) => SetUnlocked(false);
            DockPanel.SetDock(relock, Dock.Right);
            var bannerDock = new DockPanel();
            bannerDock.Children.Add(relock);
            bannerDock.Children.Add(new TextBlock
            {
                Text = "⚠ " + Lang.T("الحماية مفكوكة: البرامج اللي حذفها يخرب ويندوز صارت تنحذف. ترجع لحالها لما تطلع من الصفحة."),
                Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80)), TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            });
            _unlockedBanner = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x45, 0x3A)), BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 4, 0, 4), Child = bannerDock, Visibility = Visibility.Collapsed,
            };
            Children.Add(_unlockedBanner);

            // ---- Edge
            Children.Add(Section("Microsoft Edge"));
            Children.Add(_edge);

            // ---- Built-in / Store apps
            _appsHeader = Section(Lang.T("برامج ويندوز والمتجر"));
            Children.Add(_appsHeader);
            Children.Add(Note(Lang.T("تنحذف لحسابك أنت، بدون صلاحية المسؤول. وتقدر ترجّع أي واحد منها من متجر مايكروسوفت.")));
            Children.Add(_apps);

            // ---- Desktop programs
            _programsHeader = Section(Lang.T("البرامج المثبتة"));
            Children.Add(_programsHeader);
            Children.Add(Note(Lang.T("يفتح برنامج الحذف حق البرنامج نفسه، مثل لوحة التحكم بالضبط. بعض البرامج ويندوز يطلب لها موافقة المسؤول.")));
            Children.Add(_programs);

            Loaded += async (_, _) =>
            {
                if (!_keyHooked && Window.GetWindow(this) is { } w)
                {
                    _keyHooked = true;
                    w.PreviewKeyDown += OnWindowKey;
                }
                if (_rows.Count == 0) await LoadAsync();
            };
            // Leaving the page locks it again: unlocking never sticks around.
            IsVisibleChanged += (_, _) => { if (!IsVisible && Uninstaller.Unlocked) SetUnlocked(false); };
        }

        private async Task LoadAsync()
        {
            if (_loading) return;
            _loading = true;
            _summary.Text = Lang.T("جاري القراءة…");
            try
            {
                var (programs, apps) = await Task.Run(() =>
                {
                    List<Uninstaller.App> a;
                    try { a = Uninstaller.LoadStoreApps(); } catch (Exception ex) { CrashLog.Write("store apps", ex); a = new(); }
                    return (Uninstaller.LoadPrograms(), a);
                });
                FillEdge();
                _rows.Clear();
                _guarded.Clear();
                _apps.Children.Clear();
                _programs.Children.Clear();
                foreach (var a in apps) AddRow(_apps, a);
                foreach (var p in programs) AddRow(_programs, p);
                _summary.Text = Lang.F("{0} برنامج و {1} من برامج ويندوز والمتجر", programs.Count, apps.Count);
                Filter();
            }
            finally { _loading = false; }
        }

        // ---- Edge card ---------------------------------------------------------------------------

        private void FillEdge()
        {
            _edge.Children.Clear();
            bool installed = Uninstaller.EdgeInstalled;
            if (installed)
            {
                var remove = new Button { Style = St("DangerButton"), Content = Lang.T("احذف إيدج"), Padding = new Thickness(14, 5, 14, 5) };
                remove.Click += async (_, _) => await RemoveEdgeAsync(remove);
                string ver = Uninstaller.EdgeVersion is { } v ? "  ·  " + v : "";
                _edge.Children.Add(VideoPage.Row(remove, "", "Microsoft Edge" + ver,
                    Lang.T("ويندوز ما يخليك تحذفه من الإعدادات. Wibn يحذفه ويمنع تحديثات ويندوز ترجّعه. WebView2 يبقى لأن برامج كثيرة تحتاجه"), 0));
            }
            else if (Uninstaller.EdgeBlocked)
            {
                var allow = new Button { Style = St("FlatButton"), Content = Lang.T("اسمح برجوعه"), Padding = new Thickness(14, 5, 14, 5) };
                allow.Click += async (_, _) =>
                {
                    allow.IsEnabled = false;
                    if (await Uninstaller.RunEdgeHelperAsync("allow"))
                    {
                        try { Process.Start(new ProcessStartInfo("https://www.microsoft.com/edge/download") { UseShellExecute = true }); } catch { }
                    }
                    FillEdge();
                };
                _edge.Children.Add(VideoPage.Row(allow, "", Lang.T("إيدج محذوف"),
                    Lang.T("ويندوز ممنوع يرجّعه. لو تبيه، اضغط \"اسمح برجوعه\" ويفتح لك صفحة تحميله"), 0));
            }
            else
            {
                _edge.Children.Add(VideoPage.Row(new TextBlock(), "", Lang.T("إيدج مو مثبت"), "", 0));
            }
        }

        private async Task RemoveEdgeAsync(Button button)
        {
            var answer = MessageBox.Show(Window.GetWindow(this)!,
                Lang.T("بيحذف Microsoft Edge من الجهاز ويمنع تحديثات ويندوز ترجّعه.\n\n• المفضلة والباسوردات المحفوظة فيه تضيع لو ما نقلتها لمتصفح ثاني أو ما كانت متزامنة مع حسابك.\n• ملفات PDF والروابط تنفتح بالمتصفح الثاني، فتأكد إن عندك متصفح ثاني.\n• WebView2 يبقى، فالبرامج اللي تحتاجه تشتغل عادي.\n\nويندوز بيطلب موافقة المسؤول. متأكد؟"),
                Lang.T("حذف إيدج"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, Lang.MsgOptions);
            if (answer != MessageBoxResult.Yes) return;
            button.IsEnabled = false;
            button.Content = Lang.T("جاري الحذف…");
            bool ok = await Uninstaller.RunEdgeHelperAsync("remove");
            if (!ok && Uninstaller.EdgeInstalled)
                MessageBox.Show(Window.GetWindow(this)!, Lang.T("ما انحذف إيدج. يمكن ما انعطت موافقة المسؤول، أو ويندوز رفض."),
                    "Wibn", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, Lang.MsgOptions);
            FillEdge();
        }

        // ---- Rows --------------------------------------------------------------------------------

        private void AddRow(Panel host, Uninstaller.App app)
        {
            var remove = new Button { Style = St("DangerButton"), Content = Lang.T("حذف"), Padding = new Thickness(14, 5, 14, 5), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(remove, Dock.Right);

            var icon = new Image { Width = 28, Height = 28, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(icon, Dock.Left);
            _ = LoadIconAsync(icon, app);

            var details = new List<string>();
            if (app.Publisher.Length > 0) details.Add(app.Publisher);
            if (app.Version.Length > 0) details.Add(app.Version);
            if (app.SizeBytes > 0) details.Add(Size(app.SizeBytes));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var title = new TextBlock { Text = app.Name, Style = St("RowTitle"), TextTrimming = TextTrimming.CharacterEllipsis };
            text.Children.Add(title);
            var desc = new TextBlock { Text = string.Join("  ·  ", details), Style = St("RowDesc"), TextTrimming = TextTrimming.CharacterEllipsis };
            text.Children.Add(desc);
            if (app.Protected != null)
            {
                // Removing it breaks Windows: no remove button (unless unlocked), and why.
                var reason = new TextBlock { Text = app.Protected, Style = St("RowDesc"), Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x7A)), TextWrapping = TextWrapping.Wrap };
                text.Children.Add(reason);
                ToolTipService.SetShowOnDisabled(remove, true);
                _guarded.Add((app, remove, reason));
                ShowGuard(app, remove);
            }

            var dock = new DockPanel();
            dock.Children.Add(remove);
            dock.Children.Add(icon);
            dock.Children.Add(text);
            var row = new Border { Style = St("Row"), Margin = new Thickness(0, 0, 0, 6), Child = dock };
            remove.Click += async (_, _) => await RemoveAsync(app, row, remove, desc);
            host.Children.Add(row);
            _rows.Add((row, app));
        }

        // ---- Protection lock --------------------------------------------------------------------

        private void OnWindowKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!IsVisible) return;
            var mods = System.Windows.Input.Keyboard.Modifiers;
            if (e.Key == System.Windows.Input.Key.U && mods == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
            {
                e.Handled = true;
                if (Uninstaller.Unlocked) { SetUnlocked(false); return; }
                var answer = MessageBox.Show(Window.GetWindow(this)!,
                    Lang.T("⚠ تحذير\n\nبتفك الحماية عن البرامج اللي حذفها يخرب ويندوز: أجزاء ويندوز نفسه، المتجر، الحماية، لغة الجهاز، التعريفات، وVisual C++ و.NET.\n\nلو حذفت واحد منها ممكن:\n• قائمة ابدأ أو البحث أو التاسك بار يوقفون\n• ما تقدر تثبّت برامج من المتجر\n• الشاشة أو الصوت أو النت يطفون\n• برامج كثيرة ما تفتح\n\nوممكن ما ترجع إلا بإعادة تثبيت ويندوز. Wibn ما يقدر يرجّعها لك.\n\nمتأكد تبي تفك الحماية؟"),
                    Lang.T("فك الحماية"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, Lang.MsgOptions);
                if (answer == MessageBoxResult.Yes) SetUnlocked(true);
            }
        }

        private void SetUnlocked(bool on)
        {
            Uninstaller.Unlocked = on;
            _unlockedBanner.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (app, button, _) in _guarded) ShowGuard(app, button);
        }

        private void ShowGuard(Uninstaller.App app, Button button)
        {
            bool open = Uninstaller.Unlocked;
            button.Content = open ? "⚠ " + Lang.T("حذف") : "🔒 " + Lang.T("محمي");
            button.Style = St(open ? "DangerButton" : "FlatButton");
            button.IsEnabled = open;
            button.ToolTip = app.Protected;
        }

        private async Task RemoveAsync(Uninstaller.App app, Border row, Button button, TextBlock desc)
        {
            if (app.Protected != null && !Uninstaller.Unlocked) return;
            var answer = app.Protected != null
                ? MessageBox.Show(Window.GetWindow(this)!,
                    Lang.F("⚠ \"{0}\" محمي: {1}.\n\nلو حذفته ممكن يخرب ويندوز وما يرجع إلا بإعادة تثبيته. متأكد تبي تحذفه؟", app.Name, app.Protected),
                    Lang.T("حذف برنامج محمي"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, Lang.MsgOptions)
                : MessageBox.Show(Window.GetWindow(this)!, Lang.F("تبي تحذف \"{0}\"؟", app.Name), Lang.T("حذف برنامج"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, Lang.MsgOptions);
            if (answer != MessageBoxResult.Yes) return;

            button.IsEnabled = false;
            button.Content = Lang.T("جاري الحذف…");
            bool gone;
            if (app.Kind == Uninstaller.Kind.StoreApp)
            {
                string? error = await Uninstaller.RemoveStoreAppAsync(app);
                gone = error == null;
                if (!gone) desc.Text = Lang.T("ويندوز رفض يحذفه") + (error!.Length > 0 ? ": " + error : "");
            }
            else
            {
                bool started = await Uninstaller.RunUninstallerAsync(app);
                // Some uninstallers hand over to a copy of themselves and close at once: watch the entry a while.
                gone = !Uninstaller.StillThere(app);
                for (int i = 0; started && !gone && i < 90; i++)
                {
                    await Task.Delay(2000);
                    gone = !Uninstaller.StillThere(app);
                }
                if (!gone) desc.Text = started ? Lang.T("ما انحذف. يمكن سكّرت برنامج الحذف قبل ما يخلص") : Lang.T("ما اشتغل برنامج الحذف");
            }
            if (gone)
            {
                (row.Parent as Panel)?.Children.Remove(row);
                _rows.RemoveAll(r => r.Row == row);
                _guarded.RemoveAll(g => g.Button == button);
            }
            else if (app.Protected != null) ShowGuard(app, button);
            else
            {
                button.IsEnabled = true;
                button.Content = Lang.T("حذف");
            }
        }

        private void Filter()
        {
            string q = _search.Text.Trim();
            int apps = 0, programs = 0;
            foreach (var (row, app) in _rows)
            {
                bool show = q.Length == 0 || app.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                          || app.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase);
                row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) { if (app.Kind == Uninstaller.Kind.StoreApp) apps++; else programs++; }
            }
            _appsHeader.Text = Lang.T("برامج ويندوز والمتجر") + $"  ({apps})";
            _programsHeader.Text = Lang.T("البرامج المثبتة") + $"  ({programs})";
        }

        // ---- Icons ---------------------------------------------------------------------------------

        private static async Task LoadIconAsync(Image target, Uninstaller.App app)
        {
            var img = await Task.Run(() => app.Kind == Uninstaller.Kind.StoreApp ? Png(app.LogoPath) : ExeIcon(app.IconPath));
            if (img != null) target.Source = img;
        }

        private static ImageSource? ExeIcon(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return Png(path);
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon == null) return null;
                var img = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                return img;
            }
            catch { return null; }
        }

        /// <summary>Store logos are often saved as "Logo.scale-200.png" instead of "Logo.png".</summary>
        private static ImageSource? Png(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                string? file = File.Exists(path) ? path : null;
                if (file == null)
                {
                    string dir = Path.GetDirectoryName(path) ?? "";
                    if (!Directory.Exists(dir)) return null;
                    file = Directory.EnumerateFiles(dir, Path.GetFileNameWithoutExtension(path) + ".*png")
                                    .OrderByDescending(f => f.Contains("scale-200") ? 2 : f.Contains("scale-100") ? 1 : 0)
                                    .FirstOrDefault();
                }
                if (file == null) return null;
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 56;
                img.UriSource = new Uri(file);
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
        }

        private static string Size(long bytes) =>
            bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";

        private static TextBlock Section(string text) =>
            new() { Text = text, Style = St("Section"), FontSize = 18, Margin = new Thickness(2, 22, 0, 8) };

        private static TextBlock Note(string text) =>
            new() { Text = text, Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 8) };
    }
}
