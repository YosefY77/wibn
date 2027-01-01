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

            // ---- Update the add-ons (the newest build, now, without waiting for Wibn's own check)
            Children.Add(UpdateRow());

            // ---- Discord's memory
            Children.Add(new TextBlock { Style = St("Section"), Text = Lang.T("الرام"), Margin = new Thickness(2, 24, 0, 8), FontSize = 18 });
            var trim = new CheckBox { Style = St("Switch"), IsChecked = SettingsStore.DiscordTrim };
            trim.Checked += (_, _) => { SettingsStore.DiscordTrim = true; DiscordTrim.Apply(); };
            trim.Unchecked += (_, _) => { SettingsStore.DiscordTrim = false; DiscordTrim.Apply(); };
            Children.Add(VideoPage.Row(trim, "\uE964", Lang.T("خفّف رام ديسكورد"),
                Lang.T("لما ديسكورد مو قدامك، Wibn يرجّع لويندوز الرام اللي ما يستخدمها. ولما يكون قدامك ما يلمسه أبد."), 3));
        }

        private static Border UpdateRow()
        {
            var desc = new TextBlock { Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap };
            var button = new Button { Style = St("AccentButton"), Content = Lang.T("حدّث"), Padding = new Thickness(16, 6, 16, 6), MinWidth = 90, IsEnabled = DiscordMods.AnyDiscord };
            void Show(string? note = null)
            {
                var built = DiscordMods.InstalledBuild;
                desc.Text = note ?? (built is DateTime t
                    ? Lang.F("النسخة اللي على الجهاز: {0}", t.ToString("yyyy/MM/dd h:mm tt", System.Globalization.CultureInfo.InvariantCulture))
                    : Lang.T("ما فيه نسخة على الجهاز للحين (تنزل أول ما تضيف إضافة)"));
            }
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    bool updated = await DiscordMods.UpdateAsync(s => desc.Dispatcher.Invoke(() => desc.Text = s));
                    Show(updated ? Lang.T("✓ تحدّثت الإضافات لآخر نسخة") + "\n" + desc.Text : Lang.T("✓ الإضافات آخر نسخة"));
                }
                catch (Exception ex) { Show(Lang.T("ما زبطت:") + " " + ex.Message); }
                finally { button.IsEnabled = DiscordMods.AnyDiscord; }
            };
            Show();
            return VideoPage.Row(button, "\uE777", Lang.T("تحديث الإضافات"), desc, 3);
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
                color.Click += (_, _) =>
                {
                    // The color wheel right under the button; "OK" puts the color in Discord (once, not on every move).
                    var popup = ColorPickerWindow.PopupFor(color, ParseHex(DiscordMods.ThemeColor()), null, async c =>
                    {
                        color.IsEnabled = button.IsEnabled = false;
                        desc.Text = Lang.T("جاري تغيير اللون…");
                        try
                        {
                            await DiscordMods.SetThemeColorAsync($"{c.R:x2}{c.G:x2}{c.B:x2}");
                            Show();
                        }
                        catch (Exception ex) { Show(Lang.T("ما زبطت:") + " " + ex.Message); }
                    });
                    popup.IsOpen = true;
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
