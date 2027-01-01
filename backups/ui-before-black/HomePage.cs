using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// The first page Wibn opens on: everything it can do as big tiles in a few plain groups, each with one
    /// short sentence, so someone new to computers can find what they want without reading a long menu.
    /// A tile opens its page. Features that are off (or hidden from the side menu) have no tile.
    /// </summary>
    internal sealed class HomePage : StackPanel
    {
        /// <summary>The groups and their pages, in the side menu's order.</summary>
        private static readonly (string Title, string Icon, Color Color, string[] Keys)[] Groups =
        {
            ("شكل ويندوز", "\uE771", Color.FromRgb(0xA7, 0x8B, 0xFA), new[] { "desktop", "startmenu", "wibnbar", "deskwidgets", "wallpapers", "anim" }),
            ("تنظيف الجهاز", "\uE81C", Color.FromRgb(0x34, 0xD3, 0x99), new[] { "temp", "big", "dup", "bin", "ram", "startup", "uninstall" }),
            ("الصور والمقاطع", "\uE714", Color.FromRgb(0xF4, 0x72, 0xB6), new[] { "video", "capture", "convert", "resize", "compress", "videoedit", "audiovideo" }),
            ("الملفات", "\uE8B7", Color.FromRgb(0xFB, 0xBF, 0x24), new[] { "find", "lock", "downloads", "archive" }),
            ("أدوات", "\uE90F", Color.FromRgb(0x60, 0xA5, 0xFA), new[] { "hotkeys", "volume", "game", "specs" }),
            ("Discord", "\uE8BD", Color.FromRgb(0x7C, 0x86, 0xF7), new[] { "discord" }),
        };

        /// <summary>One plain sentence for each tile.</summary>
        private static string Desc(string key) => key switch
        {
            "desktop" => Lang.T("لون التحديد ومؤشر الماوس"),
            "startmenu" => Lang.T("قائمة ابدأ أسهل وأوضح"),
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
            "videoedit" => Lang.T("قص المقطع وضيف عليه كتابة وصور"),
            "audiovideo" => Lang.T("حط صورة على ملف صوت وسوّه مقطع"),
            "find" => Lang.T("دوّر على أي ملف في جهازك"),
            "lock" => Lang.T("اقفل ملفاتك بكلمة سر"),
            "downloads" => Lang.T("رتّب مجلد التحميلات لحاله"),
            "archive" => Lang.T("سوّ ملف ZIP أو افتحه"),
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
            "Background='#232529' BorderBrush='#30333A' Padding='16,16'>" +
            "<ContentPresenter/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#2C2E33'/>" +
            "<Setter TargetName='Bd' Property='BorderBrush' Value='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'/>" +
            "<Setter TargetName='Bd' Property='RenderTransform'><Setter.Value><TranslateTransform Y='-2'/></Setter.Value></Setter></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#24262A'/></Trigger>" +
            "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

        /// <param name="name">A page's name (as in the side menu).</param>
        /// <param name="glyph">A page's icon (as in the side menu).</param>
        /// <param name="open">Opens a page.</param>
        public HomePage(Func<string, string> name, Func<string, string> glyph, Action<string> open)
        {
            Children.Add(Hero());

            foreach (var (title, icon, color, keys) in Groups)
            {
                var shown = keys.Where(k => Features.IsNavOn(k) && !SidePrefs.IsHidden(k)).ToList();
                if (shown.Count == 0) continue;

                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 26, 0, 12) };
                head.Children.Add(new TextBlock
                {
                    Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 17, Foreground = new SolidColorBrush(color),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
                });
                head.Children.Add(new TextBlock
                {
                    Text = title == "Discord" ? title : Lang.T(title), FontSize = 18, FontWeight = FontWeights.SemiBold,
                    Foreground = Res<Brush>("Fg"), VerticalAlignment = VerticalAlignment.Center,
                });
                Children.Add(head);

                var wrap = new WrapPanel();
                foreach (var key in shown) wrap.Children.Add(Tile(name(key), glyph(key), Desc(key), color, () => open(key)));
                Children.Add(wrap);
            }
        }

        private static Button Tile(string title, string icon, string desc, Color color, Action click)
        {
            var body = new StackPanel();
            // The icon on a soft square of its group's color
            body.Children.Add(new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromArgb(0x2E, color.R, color.G, color.B)), Margin = new Thickness(0, 0, 0, 12),
                Child = new TextBlock
                {
                    Text = icon, FontFamily = Res<FontFamily>("IconFont"), FontSize = 20, Foreground = new SolidColorBrush(color),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            body.Children.Add(new TextBlock
            {
                Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("Fg"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            body.Children.Add(new TextBlock
            {
                Text = desc, FontSize = 12.5, Foreground = Res<Brush>("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
            var b = new Button
            {
                Template = TileTemplate, Content = body, Width = 212, MinHeight = 132, VerticalContentAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 12, 12), Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = desc,
                Tag = new SolidColorBrush(Color.FromArgb(0xB0, color.R, color.G, color.B)),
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
            text.Children.Add(new TextBlock { Text = Lang.T("أهلًا فيك في Wibn"), FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            text.Children.Add(new TextBlock
            {
                Text = Lang.T("وش تبي تسوي؟ اضغط على أي مربع."), FontSize = 15, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 0),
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
            var tip = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(tipIcon, Dock.Left);
            tip.Children.Add(tipIcon);
            tip.Children.Add(tipText);
            text.Children.Add(tip);
            return text;
        }
    }
}
