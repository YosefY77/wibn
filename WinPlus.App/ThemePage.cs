using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// The "Theme" page: Wibn's look in one place. The app's color, and the one look of everything Wibn draws over
    /// the desktop (the widgets, the island, the taskbar, the Start menu, the desktop tab): its color, how see-through
    /// it is and the blur behind it. (They were on the widgets page.)
    /// </summary>
    internal sealed class ThemePage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public ThemePage()
        {
            var grid = new OptionGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };

            grid.Children.Add(Row(AccentColor.Picker(), "\uE790", Lang.T("لون البرنامج"),
                Lang.T("أبيض، أو اضغط الدائرة واختر أي لون من العجلة: يتغير في البرنامج والجزيرة والويدجتس والتاسك بار")));

            var color = ColorPickerWindow.Swatch(() => WidgetTheme.Shade, WidgetTheme.Pick);
            grid.Children.Add(Row(color, "\uE771", Lang.T("لون الخلفية"),
                Lang.T("لون واحد للويدجتس والجزيرة والتاسك بار وقائمة ابدأ ولسان سطح المكتب، يتغير فيهم كلهم مع بعض")));

            var glassOn = new CheckBox { Style = St("Switch"), IsChecked = Glass.On };
            glassOn.Click += (_, _) => Glass.On = glassOn.IsChecked == true;
            grid.Children.Add(Row(glassOn, "\uE91B", Lang.T("الأسود المطفي"),
                Lang.T("الويدجتس والتاسك بار والجزيرة أسود مطفي")));

            // How see-through it is, live as the slider moves.
            grid.Children.Add(Row(Slider(Glass.Clear, v => Glass.Clear = v), "\uE706", Lang.T("الشفافية"),
                Lang.T("0% ما يبين اللي وراه، وكل ما زادت يبين أكثر")));

            var blur = new CheckBox { Style = St("Switch"), IsChecked = Glass.Blur };
            blur.Click += (_, _) => Glass.Blur = blur.IsChecked == true;
            grid.Children.Add(Row(blur, "\uE91B", Lang.T("تغبيش اللي وراها"),
                Lang.T("تغبيش ويندوز نفسه، فيطلع في الستريم. يبان لما تكون الشفافية أكثر من 0%، وكل ما زادت الشفافية بان التغبيش أكثر")));

            grid.Children.Add(Row(Slider(Glass.BlurMore, v => Glass.BlurMore = v), "\uE91B", Lang.T("قوة التغبيش"),
                Lang.T("0% تغبيش ويندوز بس، وكل ما زادت تغبش أكثر")));

            var edgeLight = new CheckBox { Style = St("Switch"), IsChecked = EdgeLight.Enabled };
            edgeLight.Click += (_, _) => EdgeLight.Enabled = edgeLight.IsChecked == true;
            grid.Children.Add(Row(edgeLight, "\uE706", Lang.T("لمعة الأطراف"),
                Lang.T("لما تحط الماوس على الويدجتس والجزيرة والتاسك بار والقوائم، حافتها تنور نور خفيف حول الماوس")));

            // The desktop's right-click menu drawn by Wibn, in this look (Windows' own commands in it).
            var menu = new CheckBox { Style = St("Switch"), IsChecked = DesktopMenu.Enabled };
            menu.Click += (_, _) => DesktopMenu.Enabled = menu.IsChecked == true;
            grid.Children.Add(Row(menu, "\uE700", Lang.T("قائمة كليك يمين على سطح المكتب"),
                Lang.T("كليك يمين على مكان فاضي في سطح المكتب يطلع قائمة بشكل Wibn ولونه وتغبيشه، فيها نفس أوامر ويندوز. على أيقونة تطلع قائمة ويندوز مثل العادة")));

            Children.Add(grid);
        }

        /// <summary>A 0–100 slider with its value beside it, changing the setting as it moves.</summary>
        private static FrameworkElement Slider(int now, Action<int> set)
        {
            var slider = new PillSlider((Brush)Application.Current.FindResource("Line"), Brushes.White, Brushes.White) { Width = 170, Value = now, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = now + "%", Style = St("RowDesc"), MinWidth = 40, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            int last = now;
            slider.Moved += () => { int v = (int)Math.Round(slider.Value); if (v == last) return; last = v; set(v); text.Text = v + "%"; };
            var box = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = Lang.Flow };
            box.Children.Add(slider);
            box.Children.Add(text);
            return box;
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
