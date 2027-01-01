using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The first time Wibn opens: "what do you want from it?" (a gamer, the looks, tools for work, cleaning the PC,
    /// or all of it; one or more), then the features that gives, to change before starting. Someone who used
    /// Wibn before this question existed isn't asked (they chose their features already). General settings has
    /// "ask me again". Nothing that changes Windows turns on by itself here: Wibn's taskbar and Start menu only
    /// get their pages, and stay off until switched on there.
    /// </summary>
    internal static class Welcome
    {
        private const string Key = @"Software\WinPlus";

        /// <summary>Not asked yet. (Someone from before the question is marked as asked the first time this is read.)</summary>
        public static bool Pending
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Key))
                        if (k?.GetValue("Welcomed") is int v && v != 0) return false;
                    // Used Wibn before: "what's new" was seen then.
                    using (var old = Registry.CurrentUser.OpenSubKey(@"Software\WinPlus\TaskbarScroll"))
                        if (old?.GetValue("WhatsNewSeen") is string) { MarkDone(); return false; }
                    return true;
                }
                catch { return false; }
            }
        }

        private static void MarkDone()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Welcomed", 1, RegistryValueKind.DWord);
                // First run: this version's "what's new" isn't news.
                using (var old = Registry.CurrentUser.CreateSubKey(@"Software\WinPlus\TaskbarScroll"))
                    if (old.GetValue("WhatsNewSeen") is not string) old.SetValue("WhatsNewSeen", UpdateChecker.CurrentText);
            }
            catch (Exception ex) { CrashLog.Write("welcome: mark done", ex); }
        }

        private static WelcomeWindow? _open;

        /// <param name="done">After it closes (answered or skipped): true if features were set.</param>
        public static void Open(Window? owner, Action<bool> done)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new WelcomeWindow();
            if (owner != null && owner.IsVisible) { _open.Owner = owner; _open.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            _open.Closed += (_, _) =>
            {
                bool set = _open.Answered;
                _open = null;
                MarkDone();
                done(set);
            };
            _open.Show();
            _open.Activate();
        }

        internal sealed record Profile(string Id, string Icon, string Title, string Desc, string[] Features, bool Island);

        internal static readonly Profile[] Profiles =
        {
            new("gamer", "\uE7FC", "قيمر", "وضع الألعاب، تصوير آخر دقيقة من اللعب، إضافات ديسكورد والجزيرة",
                new[] { "game", "capture", "discord", "ram", "hotkeys" }, true),
            new("looks", "\uE771", "الشكل والجماليات", "تاسك بار وقائمة ابدأ جديدة، الجزيرة العائمة، الويدجتس والخلفيات",
                new[] { "desktop", "deskwidgets", "wibnbar", "startmenu", "wallpapers" }, true),
            new("tools", "\uE90F", "أدوات وشغل", "تحويل الملفات وضغطها، تحميل المقاطع وتعديلها، قفل الملفات وترتيب التحميلات",
                new[] { "convert", "resize", "compress", "video", "videoedit", "audiovideo", "lock", "downloads", "find", "hotkeys" }, false),
            new("clean", "\uE81C", "تنظيف وسرعة الجهاز", "تنظيف الجهاز، وش ماخذ المساحة، الرام، برامج بدء التشغيل وحذف البرامج",
                new[] { "cleanup", "ram", "startup", "uninstall", "specs" }, false),
        };
    }

    internal sealed class WelcomeWindow : Window
    {
        private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

        private readonly HashSet<string> _chosen = new();
        private bool _all;
        private readonly Grid _stage = new();
        private readonly Dictionary<string, CheckBox> _switches = new();
        private CheckBox? _island;

        /// <summary>The features were set ("ابدأ"); false: skipped or closed.</summary>
        public bool Answered { get; private set; }

        public WelcomeWindow()
        {
            Title = "Wibn";
            Width = 880;
            Height = 660;
            MinWidth = 680;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FlowDirection = Lang.Flow;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0C));
            Foreground = Res<Brush>("Fg");
            try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }
            Content = _stage;
            SourceInitialized += (_, _) => DarkTitleBar();
            ShowChoose();
        }

        // ---- Step 1: what do you want from Wibn? ------------------------------------------------------------

        private readonly List<(Border Card, string Id)> _cards = new();
        private Button? _next;

        private void ShowChoose()
        {
            _cards.Clear();
            var page = new DockPanel { Margin = new Thickness(48, 36, 48, 28) };

            var head = new StackPanel();
            DockPanel.SetDock(head, Dock.Top);
            head.Children.Add(new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/logo.png")),
                Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18),
            });
            head.Children.Add(new TextBlock
            {
                Text = Lang.T("أهلًا فيك في Wibn"), FontSize = 34, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            });
            head.Children.Add(new TextBlock
            {
                Text = Lang.T("وش تبي من Wibn؟ اختر واحد أو أكثر، ونشغّل لك اللي يناسبك."), FontSize = 15,
                Foreground = Res<Brush>("Muted"), Margin = new Thickness(0, 8, 0, 26), TextWrapping = TextWrapping.Wrap,
            });
            page.Children.Add(head);

            var bottom = Buttons(
                (Lang.T("تخطي"), "FlatButton", () => Close()),
                (Lang.T("التالي"), "AccentButton", () => ShowFeatures()), out var buttons);
            _next = buttons[1];
            page.Children.Add(bottom);

            var cards = new OptionGrid { Columns = 2, MinColumnWidth = 300, Margin = new Thickness(-6, 0, -6, 0) };
            foreach (var p in Welcome.Profiles)
                cards.Children.Add(Card(p.Id, p.Icon, Lang.T(p.Title), Lang.T(p.Desc)));
            var all = Card("all", "\uE8FD", Lang.T("أبي كل شي"), Lang.T("كل مزايا Wibn شغالة"));
            var body = new StackPanel();
            body.Children.Add(cards);
            body.Children.Add(all);
            page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });

            _stage.Children.Clear();
            _stage.Children.Add(page);
            Refresh();
        }

        /// <summary>A choice: its icon on a tile, its name and what it gives; a click picks it or lets it go.</summary>
        private Border Card(string id, string icon, string title, string desc)
        {
            var tile = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 16, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x23)), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var check = new TextBlock
            {
                Text = "\uE73E", FontFamily = Res<FontFamily>("IconFont"), FontSize = 14, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 2, 0, 0), Visibility = Visibility.Hidden, Tag = "check",
            };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = desc, FontSize = 12.5, Foreground = Res<Brush>("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) });
            var dock = new DockPanel();
            DockPanel.SetDock(tile, Dock.Left);
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(tile);
            dock.Children.Add(check);
            dock.Children.Add(text);
            var card = new Border
            {
                Child = dock, CornerRadius = new CornerRadius(16), Padding = new Thickness(20, 18, 20, 18), Margin = new Thickness(6, 0, 6, 12),
                BorderThickness = new Thickness(1.5), Cursor = Cursors.Hand,
            };
            card.MouseEnter += (_, _) => Refresh();
            card.MouseLeave += (_, _) => Refresh();
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (id == "all") { _all = !_all; if (_all) _chosen.Clear(); }
                else { _all = false; if (!_chosen.Remove(id)) _chosen.Add(id); }
                Refresh();
            };
            _cards.Add((card, id));
            return card;
        }

        private void Refresh()
        {
            foreach (var (card, id) in _cards)
            {
                bool on = id == "all" ? _all : _chosen.Contains(id);
                card.Background = new SolidColorBrush(on ? Color.FromRgb(0x18, 0x18, 0x1C) : card.IsMouseOver ? Color.FromRgb(0x14, 0x14, 0x17) : Color.FromRgb(0x11, 0x11, 0x14));
                card.BorderBrush = on ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x27));
                if (card.Child is DockPanel d)
                    foreach (var c in d.Children.OfType<TextBlock>())
                        if (c.Tag as string == "check") c.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            }
            if (_next != null) _next.IsEnabled = _all || _chosen.Count > 0;
        }

        // ---- Step 2: the features that gives -----------------------------------------------------------------

        private void ShowFeatures()
        {
            var picked = Welcome.Profiles.Where(p => _all || _chosen.Contains(p.Id)).ToList();
            var on = new HashSet<string>(_all ? Features.All.Select(f => f.Id) : picked.SelectMany(p => p.Features));
            bool island = _all || picked.Any(p => p.Island);

            var page = new DockPanel { Margin = new Thickness(48, 36, 48, 28) };
            var head = new StackPanel();
            DockPanel.SetDock(head, Dock.Top);
            head.Children.Add(new TextBlock
            {
                Text = Lang.T("هذي المزايا اللي بتشتغل"), FontSize = 30, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            });
            head.Children.Add(new TextBlock
            {
                Text = Lang.T("تقدر تشيل أو تضيف الحين، أو بعدين من الإعدادات العامة ← المزايا. التاسك بار وقائمة ابدأ ما يتغيرون إلا لما تشغّلهم من صفحتهم."),
                FontSize = 14, Foreground = Res<Brush>("Muted"), Margin = new Thickness(0, 8, 0, 22), TextWrapping = TextWrapping.Wrap,
            });
            page.Children.Add(head);

            page.Children.Add(Buttons(
                (Lang.T("رجوع"), "FlatButton", () => ShowChoose()),
                (Lang.T("ابدأ"), "AccentButton", () => Finish()), out _));

            var grid = new OptionGrid { Columns = 2, MinColumnWidth = 300, Margin = new Thickness(-3, 0, -3, 0) };
            _switches.Clear();
            _island = Switch(island);
            grid.Children.Add(Row(_island, "\uEA8F", Lang.T("الجزيرة العائمة"), Lang.T("المشغل والإشعارات والمنبه فوق الشاشة")));
            foreach (var f in Features.All)
            {
                var box = Switch(on.Contains(f.Id));
                _switches[f.Id] = box;
                grid.Children.Add(Row(box, "", f.Name, f.Description));
            }
            page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid });

            _stage.Children.Clear();
            _stage.Children.Add(page);
        }

        private static CheckBox Switch(bool on) => new() { Style = Res<Style>("Switch"), IsChecked = on };

        private static Border Row(CheckBox box, string icon, string title, string desc)
        {
            DockPanel.SetDock(box, Dock.Right);
            box.VerticalAlignment = VerticalAlignment.Center;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            text.Children.Add(new TextBlock { Text = title, Style = Res<Style>("RowTitle") });
            text.Children.Add(new TextBlock { Text = desc, Style = Res<Style>("RowDesc"), TextWrapping = TextWrapping.Wrap });
            var dock = new DockPanel();
            dock.Children.Add(box);
            if (icon.Length > 0) dock.Children.Add(new TextBlock { Text = icon, Style = Res<Style>("RowIcon") });
            dock.Children.Add(text);
            return new Border { Style = Res<Style>("Row"), Margin = new Thickness(3, 0, 3, 6), Child = dock };
        }

        private void Finish()
        {
            foreach (var (id, box) in _switches) Features.Set(id, box.IsChecked == true);
            if (_island != null && Island.Enabled != (_island.IsChecked == true)) Island.Enabled = _island.IsChecked == true;
            Answered = true;
            Close();
        }

        /// <summary>The two buttons at the bottom: the first at the start, the second (the main one) at the end.</summary>
        private static DockPanel Buttons((string Text, string Style, Action Click) first, (string Text, string Style, Action Click) second, out Button[] made)
        {
            var row = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
            DockPanel.SetDock(row, Dock.Bottom);
            var a = new Button { Style = Res<Style>(first.Style), Content = first.Text, Padding = new Thickness(22, 10, 22, 10), Margin = new Thickness(0) };
            a.Click += (_, _) => first.Click();
            var b = new Button { Style = Res<Style>(second.Style), Content = second.Text, Padding = new Thickness(30, 10, 30, 10), Margin = new Thickness(0), FontWeight = FontWeights.SemiBold };
            b.Click += (_, _) => second.Click();
            DockPanel.SetDock(a, Dock.Left);
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(a);
            row.Children.Add(b);
            made = new[] { a, b };
            return row;
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void DarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1, caption = 0x000C0A0A /* #0A0A0C as BGR */, text = 0x00F7F5F5;
                DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
                DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, ref caption, sizeof(int));
                DwmSetWindowAttribute(hwnd, 36 /* DWMWA_TEXT_COLOR */, ref text, sizeof(int));
            }
            catch { }
        }
    }
}
