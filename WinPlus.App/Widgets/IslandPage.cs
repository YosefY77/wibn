using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WinPlus
{
    /// <summary>
    /// The floating island's own page: its switch, and what was only in its right-click menu before (Discord's
    /// messages on "do not disturb", the alarm's sound). Its color and see-through black are with the widgets'
    /// (one look for the widgets, the taskbar and the island).
    /// </summary>
    internal sealed class IslandPage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public IslandPage()
        {
            var on = new CheckBox { Style = St("Switch"), IsChecked = Island.Enabled };
            var parts = new StackPanel { IsEnabled = Island.Enabled };
            on.Click += (_, _) => { Island.Enabled = on.IsChecked == true; parts.IsEnabled = on.IsChecked == true; };
            Children.Add(Row(on, "\uEA8F", Lang.T("الجزيرة العائمة"),
                Lang.T("تحت النوافذ فوق الشاشة، وتطلع فوقها لما تفتحها أو يجيك إشعار أو يرن المنبه")));

            parts.Children.Add(new TextBlock { Text = Lang.T("الإشعارات"), Style = St("Section") });
            var dnd = new CheckBox { Style = St("Switch"), IsChecked = IslandPrefs.NoticesOnDnd };
            dnd.Click += (_, _) => IslandPrefs.NoticesOnDnd = dnd.IsChecked == true;
            parts.Children.Add(Row(dnd, "\uE8BD", Lang.T("إشعارات الدسكورد حتى مع عدم الإزعاج"),
                Lang.T("مطفي: لما تكون بوضع عدم الإزعاج بالدسكورد، الرسايل تروح للجرس بس وما تطلع")));

            parts.Children.Add(new TextBlock { Text = Lang.T("المنبه والمؤقت"), Style = St("Section") });
            var sounds = AlarmSounds.All();
            var sound = new ComboBox { Width = 190 };
            foreach (var (_, name) in sounds) sound.Items.Add(name);
            string chosen = AlarmSounds.Chosen;
            sound.SelectedIndex = sounds.FindIndex(x => x.file == chosen);
            bool ready = false;
            sound.SelectionChanged += (_, _) =>
            {
                if (!ready || sound.SelectedIndex < 0) return;
                var file = sounds[sound.SelectedIndex].file;
                IslandPrefs.AlarmSound = file;
                AlarmSounds.Preview(file);   // to hear it
            };
            ready = true;
            // Listen to the one chosen again, any time.
            var listen = new Button
            {
                Style = St("FlatButton"), Content = "\uE768", FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = 13, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(8, 0, 0, 0),
                ToolTip = Lang.T("اسمع الصوت"), IsEnabled = sounds.Count > 0,
            };
            listen.Click += (_, _) => AlarmSounds.Preview(sound.SelectedIndex >= 0 ? sounds[sound.SelectedIndex].file : AlarmSounds.Chosen);
            var soundBox = new StackPanel { Orientation = Orientation.Horizontal };
            soundBox.Children.Add(sound);
            soundBox.Children.Add(listen);
            parts.Children.Add(Row(soundBox, "\uE767", Lang.T("صوت المنبه"),
                sounds.Count > 0 ? Lang.T("من أصوات ويندوز. اضغط زر التشغيل جنبه عشان تسمعه")
                                 : Lang.T("ما لقيت أصوات منبه في ويندوز، فيرن بصوت تنبيه بسيط")));

            parts.Children.Add(new TextBlock
            {
                Text = Lang.T("لون الجزيرة وشفافيتها وتغبيشها من صفحة الويدجتس، عشان يكون شكل الويدجتس والتاسك بار والجزيرة واحد."),
                Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 18, 0, 0),
            });
            Children.Add(parts);
        }

        private static Border Row(UIElement control, string icon, string title, string desc)
        {
            DockPanel.SetDock(control, Dock.Right);
            if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            text.Children.Add(new TextBlock { Text = title, Style = St("RowTitle") });
            text.Children.Add(new TextBlock { Text = desc, Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap });
            var dock = new DockPanel();
            dock.Children.Add(control);
            dock.Children.Add(new TextBlock { Text = icon, Style = St("RowIcon") });
            dock.Children.Add(text);
            return new Border { Style = St("Row"), Margin = new Thickness(3, 0, 3, 6), Child = dock };
        }
    }
}
