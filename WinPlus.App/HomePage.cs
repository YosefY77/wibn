using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// The first page Wibn opens on. At the top, how the PC is doing (the disk, the RAM, the recycle bin, the last
    /// cleaning), each a card that opens its page. Then the pages you open most, and a button to find a file. Then
    /// every page as a tile in the side menu's groups, each with one short sentence. Features that are off (or
    /// hidden from the side menu) have no tile.
    /// </summary>
    internal sealed class HomePage : StackPanel
    {
        /// <summary>The groups and their pages, in the side menu's order.</summary>
        private static readonly (string Title, string Icon, string[] Keys)[] Groups =
        {
            ("الشكل", "\uE771", new[] { "theme", "desktop", "startmenu", "wibnbar", "island", "deskwidgets", "wallpapers" }),
            ("الجهاز", "\uE7F8", new[] { "clean", "storage", "ram", "startup", "uninstall", "specs" }),
            ("الملفات والوسائط", "\uE8B7", new[] { "filetool", "video", "capture", "videoedit", "lock", "downloads" }),
            ("أدوات", "\uE90F", new[] { "hotkeys", "game", "discord" }),
        };

        /// <summary>Shown under "وصول سريع" until you've opened enough pages for it to know what you use.</summary>
        private static readonly string[] Starters = { "clean", "storage", "video", "filetool", "capture", "startup" };

        /// <summary>One plain sentence for each tile.</summary>
        private static string Desc(string key) => key switch
        {
            "clean" => Lang.T("فضّي الملفات المؤقتة والكاش وسلة المهملات بضغطة"),
            "storage" => Lang.T("وش ماخذ مساحة جهازك: أكبر الملفات والمكررة"),
            "filetool" => Lang.T("حوّل الصيغة، غيّر الأبعاد أو صغّر الحجم"),
            "island" => Lang.T("المشغل والإشعارات والمنبه فوق الشاشة"),
            "theme" => Lang.T("لون Wibn وشفافيته وتغبيشه"),
            "desktop" => Lang.T("لون التحديد ومؤشر الماوس"),
            "startmenu" => Lang.T("قائمة ابدأ أسهل وأوضح، وسرعة فتحها"),
            "wibnbar" => Lang.T("تاسك بار بشكل ويندوز أو الماك"),
            "deskwidgets" => Lang.T("ويدجتس على سطح المكتب"),
            "wallpapers" => Lang.T("خلفيات من صور ومقاطع متحركة"),
            "anim" => Lang.T("سرعة فتح قائمة ابدأ"),
            "temp" => Lang.T("امسح الملفات اللي ما لها داعي وفضّي مساحة"),
            "big" => Lang.T("شوف وش الملفات اللي ماخذة مساحة"),
            "dup" => Lang.T("لقى الملفات المكررة واحذفها"),
            "bin" => Lang.T("فضّي سلة المهملات"),
            "ram" => Lang.T("شوف وش البرامج اللي ماخذة الرام"),
            "startup" => Lang.T("خلّ الجهاز يشتغل أسرع"),
            "uninstall" => Lang.T("احذف البرامج اللي ما تبيها"),
            "video" => Lang.T("نزّل مقاطع من يوتيوب وتيك توك وغيرها"),
            "capture" => Lang.T("صوّر الشاشة أو سجّلها فيديو"),
            "convert" => Lang.T("غيّر صيغة صورة أو مقطع أو صوت"),
            "resize" => Lang.T("كبّر أو صغّر أبعاد صورة أو مقطع"),
            "compress" => Lang.T("صغّر حجم الملف"),
            "videoedit" => Lang.T("قص المقطع وضيف عليه كتابة وصور، أو حط صورة على صوت"),
            "audiovideo" => Lang.T("حط صورة على ملف صوت وسوّه مقطع"),
            "find" => Lang.T("دوّر على أي ملف في جهازك"),
            "lock" => Lang.T("اقفل ملفاتك بكلمة سر"),
            "downloads" => Lang.T("رتّب مجلد التحميلات لحاله"),
            "hotkeys" => Lang.T("اختصارات تفتح لك الأشياء بسرعة"),
            "volume" => Lang.T("صوت كل برنامج لحاله"),
            "game" => Lang.T("خلّ الألعاب أسرع"),
            "specs" => Lang.T("اعرف مواصفات جهازك"),
            "discord" => Lang.T("إضافات حلوة لبرنامج ديسكورد"),
            _ => "",
        };

        private static ControlTemplate? _tileTemplate;

        /// <summary>A rounded card that lights its edge under the mouse.</summary>
        private static ControlTemplate TileTemplate => _tileTemplate ??= (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<Border x:Name='Bd' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' CornerRadius='14' BorderThickness='1' " +
            "Background='#111114' BorderBrush='#1E1E22' Padding='18,18'>" +
            "<ContentPresenter/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#17171B'/>" +
            "<Setter TargetName='Bd' Property='BorderBrush' Value='#34343A'/></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#0E0E11'/></Trigger>" +
            "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='#5A5A62'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

        /// <param name="name">A page's name (as in the side menu).</param>
        /// <param name="glyph">A page's icon (as in the side menu).</param>
        /// <param name="open">Opens a page.</param>
        /// <param name="shown">Is this side-menu page there (on, and not hidden)?</param>
        /// <param name="find">Opens the window to find a file.</param>
        public HomePage(Func<string, string> name, Func<string, string> glyph, Action<string> open, Func<string, bool> shown, Action find)
        {
            Children.Add(Hero());
            Children.Add(Status(open, shown));

            // ---- What you use most, and finding a file
            var quick = MainWindow.MostUsed().Where(k => Groups.Any(g => g.Keys.Contains(k)) && shown(k)).Take(6).ToList();
            foreach (var k in Starters)
                if (quick.Count < 6 && !quick.Contains(k) && shown(k)) quick.Add(k);
            Children.Add(Head("\uE945", Lang.T("وصول سريع"), null));
            var row = new WrapPanel();
            foreach (var key in quick)
            {
                string k = key;
                row.Children.Add(Tile(name(k), glyph(k), Desc(k), () => open(k)));
            }
            if (Features.IsOn("find"))
                row.Children.Add(Tile(Lang.T("ابحث عن ملف"), "\uE721", Lang.T("نافذة بحث سريعة. تقدر تحط لها اختصار من اختصارات الكيبورد"), find));
            Children.Add(row);

            // ---- Everything, in the side menu's groups
            foreach (var (title, icon, keys) in Groups)
            {
                var list = keys.Where(shown).ToList();
                if (list.Count == 0) continue;
                Children.Add(Head(icon, Lang.T(title), list.Count));
                var wrap = new WrapPanel();
                foreach (var key in list)
                {
                    string k = key;
                    wrap.Children.Add(Tile(name(k), glyph(k), Desc(k), () => open(k)));
                }
                Children.Add(wrap);
            }
        }

        private static StackPanel Head(string icon, string title, int? count)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 34, 0, 14) };
            head.Children.Add(new TextBlock
            {
                Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 14, Foreground = Res<Brush>("Muted"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0),
            });
            head.Children.Add(new TextBlock
            {
                Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("Muted"), VerticalAlignment = VerticalAlignment.Center,
            });
            if (count is int n)
                head.Children.Add(new TextBlock
                {
                    Text = n.ToString(), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x62)),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0),
                });
            return head;
        }

        // ---- How the PC is doing -------------------------------------------------------------------------

        /// <summary>Four cards: the system disk, the RAM, the recycle bin, the last cleaning. Read once, as the page is made.</summary>
        private static UIElement Status(Action<string> open, Func<string, bool> shown)
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-6, 28, -6, 0) };

            double diskFull = UsageReader.Disk(out string free);
            grid.Children.Add(Card("\uEDA2", Lang.T("القرص"), free.Length > 0 ? free : "—", diskFull / 100, shown("storage") ? () => open("storage") : null));

            double ram = UsageReader.Ram();
            grid.Children.Add(Card("\uE964", Lang.T("الرام"), Lang.F("{0:0}% مستخدم", ram), ram / 100, shown("ram") ? () => open("ram") : null));

            string bin = ShellOps.QueryRecycleBin(out long items, out long bytes)
                ? (items == 0 ? Lang.T("فاضية") : ShellOps.FormatSize(bytes)) : "—";
            grid.Children.Add(Card("\uE74D", Lang.T("سلة المهملات"), bin, null, shown("clean") ? () => open("clean") : null));

            var last = TempCleanView.LastCleaned;
            string when = last == null ? Lang.T("ما نظّفت للحين")
                : (DateTime.Now - last.Value).TotalDays < 1 ? Lang.T("اليوم")
                : Lang.F("قبل {0} يوم", (int)(DateTime.Now - last.Value).TotalDays);
            grid.Children.Add(Card("\uE81C", Lang.T("آخر تنظيف"), when, null, shown("clean") ? () => open("clean") : null));
            return grid;
        }

        /// <summary>A card: its icon and name, the value big, and a thin bar (0..1) under it when there's one.</summary>
        private static Button Card(string icon, string title, string value, double? bar, Action? click)
        {
            var body = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(new TextBlock
            {
                Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 13, Foreground = Res<Brush>("Muted"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            });
            top.Children.Add(new TextBlock { Text = title, FontSize = 12.5, Foreground = Res<Brush>("Muted"), VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(top);
            body.Children.Add(new TextBlock
            {
                Text = value, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("Fg"), Margin = new Thickness(0, 10, 0, 0),
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (bar is double v)
            {
                var track = new Grid { Height = 4, Margin = new Thickness(0, 12, 0, 0) };
                track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x29)) });
                var fill = new Border { CornerRadius = new CornerRadius(2), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
                track.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * Math.Clamp(v, 0, 1);
                track.Children.Add(fill);
                body.Children.Add(track);
            }
            var b = new Button
            {
                Template = TileTemplate, Content = body, Margin = new Thickness(6, 0, 6, 0), MinHeight = 104,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                Cursor = click != null ? System.Windows.Input.Cursors.Hand : null, Focusable = click != null,
            };
            if (click != null) b.Click += (_, _) => click();
            return b;
        }

        private static Button Tile(string title, string icon, string desc, Action click)
        {
            var body = new StackPanel();
            // The icon, white on a dark square
            body.Children.Add(new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x23)), Margin = new Thickness(0, 0, 0, 14),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)), BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 18, Foreground = Res<Brush>("Fg"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            body.Children.Add(new TextBlock
            {
                Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("Fg"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            body.Children.Add(new TextBlock
            {
                Text = desc, FontSize = 12.5, Foreground = Res<Brush>("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), LineHeight = 18,
            });
            var b = new Button
            {
                Template = TileTemplate, Content = body, Width = 220, MinHeight = 140, VerticalContentAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 12, 12), Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = desc,
            };
            b.Click += (_, _) => click();
            return b;
        }

        /// <summary>
        /// The welcome at the top: plain white text lined up with the tiles under it, and the two things new people
        /// ask most (how to close Wibn, and how to turn off what they don't want).
        /// </summary>
        private static StackPanel Hero()
        {
            var text = new StackPanel { Margin = new Thickness(2, 0, 0, 0), MaxWidth = 992, HorizontalAlignment = HorizontalAlignment.Stretch };
            text.Children.Add(new TextBlock
            {
                Text = DateTime.Now.ToString("dddd  ·  d MMMM", System.Globalization.CultureInfo.CurrentUICulture), FontSize = 13,
                Foreground = Res<Brush>("Muted"), Margin = new Thickness(0, 6, 0, 8),
            });
            text.Children.Add(new TextBlock
            {
                Text = Lang.T("أهلًا فيك في Wibn"), FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            });
            text.Children.Add(new TextBlock
            {
                Text = Lang.T("وش تبي تسوي؟ اضغط على أي مربع."), FontSize = 16, Foreground = Res<Brush>("Muted"), Margin = new Thickness(0, 8, 0, 0),
            });

            var tipIcon = new TextBlock
            {
                Text = "\uE946", FontFamily = Res<FontFamily>("IconFont"), FontSize = 13, Foreground = Brushes.White, Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0),
            };
            var tipText = new TextBlock
            {
                Text = Lang.T("تبي تقفل البرنامج؟ اضغط X فوق النافذة واختر \"سكّر Wibn\". وأي ميزة ما تبيها تقدر تطفيها من \"الإعدادات العامة\"."),
                FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, Opacity = 0.7,
            };
            var tip = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };
            DockPanel.SetDock(tipIcon, Dock.Left);
            tip.Children.Add(tipIcon);
            tip.Children.Add(tipText);
            text.Children.Add(new Border
            {
                Child = tip, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x14)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x22)),
                BorderThickness = new Thickness(1), MaxWidth = 700,
            });
            return text;
        }
    }
}
