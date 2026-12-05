using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>The "Discord" page: add-ons for the Discord app, each added or removed with one button.</summary>
    internal sealed class DiscordPage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public DiscordPage()
        {
            if (!DiscordMods.AnyDiscord)
                Children.Add(VideoPage.Card(Lang.T("ديسكورد مو مثبت"), Lang.T("الإضافات تشتغل على برنامج ديسكورد للكمبيوتر. ثبّته وارجع هنا.")));

            foreach (var mod in DiscordMods.All) Children.Add(ModRow(mod));

            Children.Add(new TextBlock
            {
                Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5, 8, 3, 0),
                Text = Lang.T("لما تضيف أو تشيل إضافة، ديسكورد يتسكّر ويفتح من جديد لحاله."),
            });

            // ---- A light Discord (Rust)
            Children.Add(new TextBlock { Style = St("Section"), Text = Lang.T("ديسكورد خفيف"), Margin = new Thickness(2, 24, 0, 8), FontSize = 18 });
            var trim = new CheckBox { Style = St("Switch"), IsChecked = SettingsStore.DiscordTrim };
            trim.Checked += (_, _) => { SettingsStore.DiscordTrim = true; DiscordTrim.Apply(); };
            trim.Unchecked += (_, _) => { SettingsStore.DiscordTrim = false; DiscordTrim.Apply(); };
            Children.Add(VideoPage.Row(trim, "", Lang.T("خفّف رام ديسكورد"),
                Lang.T("لما ديسكورد أو Dorion مو قدامك، Wibn يرجّع لويندوز الرام اللي ما يستخدمها (من حوالي 1100 ميقا لين 100 إلى 500). ولما يكون قدامك ما يلمسه أبد."), 3));
            Children.Add(DorionRow());
            Children.Add(new TextBlock
            {
                Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5, 8, 3, 0),
                Text = Lang.T("⚠ تنبيه: Dorion مفتوح المصدر ومعروف، وWibn ينزّله من صفحته الرسمية في GitHub بس. لكن ملفاته مو موقّعة، فممكن ويندوز يعطيك تحذير أول مرة. وأي برنامج ديسكورد غير الرسمي (حتى Vencord) يقدر نظريًا يوصل لحسابك، واستخدامه مخالف لشروط ديسكورد. ننصحك تشغّل المصادقة الثنائية (2FA) في حسابك."),
            });
        }

        private static Border DorionRow()
        {
            var desc = new TextBlock { Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap };
            var main = new Button { Style = St("AccentButton"), Padding = new Thickness(16, 6, 16, 6), MinWidth = 90 };
            var remove = new Button { Style = St("FlatButton"), Content = Lang.T("شيل"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
            string about = Lang.T("Dorion: ديسكورد مبني على Rust بدل Electron. حجمه تقريبًا 8 ميقا ويفتح أسرع، ورامه أقل شوي من ديسكورد العادي (ومع \"خفّف رام ديسكورد\" تنزل أكثر بكثير). يشتغل جنب ديسكورد العادي (تسجّل دخولك فيه مرة)، والإضافات اللي فوق تنتقل له لحالها.");

            void Show(string? note = null)
            {
                bool have = Dorion.Installed;
                main.Content = have ? Lang.T("افتح") : Lang.T("ثبّت");
                remove.Visibility = have ? Visibility.Visible : Visibility.Collapsed;
                main.IsEnabled = remove.IsEnabled = true;
                desc.Text = note ?? (have ? Lang.T("✓ مثبّت") + (Dorion.Version is string v ? " (" + v + ")" : "") + "\n" + about : about);
            }

            main.Click += async (_, _) =>
            {
                main.IsEnabled = remove.IsEnabled = false;
                try
                {
                    // Every time: the newest version first (downloaded only when there's a newer one), then it opens.
                    await Dorion.InstallOrUpdateAsync(s => desc.Dispatcher.Invoke(() => desc.Text = s));
                    await System.Threading.Tasks.Task.Run(() => DiscordMods.SyncDorion(restart: false));   // your add-ons go with it
                    Dorion.Open();
                    Show();
                }
                catch (Exception ex) { Show(Lang.T("ما زبطت:") + " " + ex.Message); }
            };
            remove.Click += async (_, _) =>
            {
                main.IsEnabled = remove.IsEnabled = false;
                desc.Text = Lang.T("جاري الإزالة…");
                try { await Dorion.UninstallAsync(); Show(); }
                catch (Exception ex) { Show(Lang.T("ما زبطت:") + " " + ex.Message); }
            };

            Show();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(main);
            buttons.Children.Add(remove);
            return VideoPage.Row(buttons, "", Lang.T("ديسكورد خفيف (Rust)"), desc, 3);
        }

        private static Border ModRow(DiscordMods.Mod mod)
        {
            var desc = new TextBlock { Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap };
            var button = new Button { Padding = new Thickness(16, 6, 16, 6), MinWidth = 90 };

            // ClientTheme: its color, picked with Wibn's color picker (shown once it's added).
            Button? color = null;
            Border? swatch = null;
            if (mod == DiscordMods.ClientTheme)
            {
                swatch = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
                var inside = new StackPanel { Orientation = Orientation.Horizontal };
                inside.Children.Add(swatch);
                inside.Children.Add(new TextBlock { Text = Lang.T("اللون"), VerticalAlignment = VerticalAlignment.Center });
                color = new Button { Style = St("FlatButton"), Content = inside, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            }

            void Show(string? note = null)
            {
                bool on = DiscordMods.IsOn(mod);
                button.Style = St(on ? "FlatButton" : "AccentButton");
                button.Content = on ? Lang.T("شيل") : Lang.T("أضف");
                button.IsEnabled = DiscordMods.AnyDiscord;
                desc.Text = note ?? (on ? Lang.T("✓ مضافة في ديسكورد") + "\n" + mod.Description : mod.Description);
                if (color != null && swatch != null)
                {
                    color.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                    color.IsEnabled = button.IsEnabled;
                    swatch.Background = new SolidColorBrush(ParseHex(DiscordMods.ThemeColor()));
                }
            }

            button.Click += async (_, _) =>
            {
                bool on = DiscordMods.IsOn(mod);
                button.IsEnabled = false;
                if (color != null) color.IsEnabled = false;
                desc.Text = on ? Lang.T("جاري الإزالة…") : Lang.T("جاري الإضافة…");
                try
                {
                    if (on) await DiscordMods.UninstallAsync(mod);
                    else await DiscordMods.InstallAsync(mod, s => desc.Dispatcher.Invoke(() => desc.Text = s));
                    Show();
                }
                catch (Exception ex)
                {
                    Show(Lang.T("ما زبطت:") + " " + ex.Message);
                }
            };

            if (color != null)
                color.Click += async (_, _) =>
                {
                    if (ColorPickerWindow.Ask(ParseHex(DiscordMods.ThemeColor())) is not { } c) return;
                    color.IsEnabled = button.IsEnabled = false;
                    desc.Text = Lang.T("جاري تغيير اللون…");
                    try
                    {
                        await DiscordMods.SetThemeColorAsync($"{c.R:x2}{c.G:x2}{c.B:x2}");
                        Show();
                    }
                    catch (Exception ex) { Show(Lang.T("ما زبطت:") + " " + ex.Message); }
                };

            Show();
            if (color == null) return VideoPage.Row(button, mod.Icon, mod.Name, desc, 3);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(color);
            buttons.Children.Add(button);
            return VideoPage.Row(buttons, mod.Icon, mod.Name, desc, 3);
        }

        private static Color ParseHex(string hex)
        {
            try
            {
                hex = hex.TrimStart('#');
                return Color.FromRgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
            }
            catch { return Color.FromRgb(0x31, 0x33, 0x38); }
        }
    }
}
