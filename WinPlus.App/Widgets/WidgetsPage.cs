using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>The "Widgets" page: the main switch, and a row for each kind of widget to add one to the desktop.</summary>
    internal sealed class WidgetsPage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);
        private readonly OptionGrid _kinds = new() { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
        private readonly TextBlock _note = new();

        public WidgetsPage()
        {
            var on = new CheckBox { Style = St("Switch"), IsChecked = DeskWidgets.Enabled };
            on.Click += (_, _) => { DeskWidgets.Enabled = on.IsChecked == true; _kinds.IsEnabled = on.IsChecked == true; };
            Children.Add(Row(on, "\uE8A9", Lang.T("ويدجتس سطح المكتب"),
                Lang.T("ويدجتس على سطح المكتب تحت النوافذ. اسحب الويدجت عشان تنقله، واسحب زاويتها تحت عشان تكبّرها أو تصغّرها، وكليك يمين لخياراتها")));

            // The desktop's tab: out of the left edge, right above the taskbar, where the desktop shows.
            var tab = new CheckBox { Style = St("Switch"), IsChecked = DesktopCorner.Enabled };
            tab.Click += (_, _) => DesktopCorner.Enabled = tab.IsChecked == true;
            Children.Add(Row(tab, "\uE8A1", Lang.T("لسان سطح المكتب"),
                Lang.F("وصّل الماوس لطرف الشاشة اليسار فوق التاسك بار ويطلع لسان، اضغطه وتشوف كل ملفات سطح المكتب. أو {0} من أي مكان", DesktopCorner.HotkeyText)));

            // The one color of the widgets and the island (the island's own page has its switch).
            var color = new ComboBox { Width = 170, VerticalAlignment = VerticalAlignment.Center };
            var presets = WidgetTheme.Presets;
            foreach (var (name, _) in presets) color.Items.Add(name);
            color.SelectedIndex = System.Array.FindIndex(presets, p => p.color == WidgetTheme.Color);
            color.SelectionChanged += (_, _) => { if (color.SelectedIndex >= 0) WidgetTheme.Color = presets[color.SelectedIndex].color; };
            Children.Add(Row(color, "\uE790", Lang.T("لون الويدجتس والجزيرة وقائمة ابدأ"), Lang.T("لون واحد للويدجتس والجزيرة العائمة وقائمة ابدأ حقت Wibn، يتغير فيهم كلهم مع بعض")));

            var glassOn = new CheckBox { Style = St("Switch"), IsChecked = Glass.On };
            glassOn.Click += (_, _) => Glass.On = glassOn.IsChecked == true;
            Children.Add(Row(glassOn, "\uE91B", Lang.T("الأسود المطفي"),
                Lang.T("الويدجتس والتاسك بار والجزيرة أسود مطفي")));

            // How see-through the black is, live as the slider moves.
            var clear = new PillSlider((Brush)Application.Current.FindResource("Line"), Brushes.White, Brushes.White) { Width = 170, Value = Glass.Clear, VerticalAlignment = VerticalAlignment.Center };
            var clearText = new TextBlock { Text = Glass.Clear + "%", Style = St("RowDesc"), MinWidth = 40, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            clear.Moved += () => { int v = (int)Math.Round(clear.Value); if (v == Glass.Clear) return; Glass.Clear = v; clearText.Text = v + "%"; };
            var clearBox = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = Lang.Flow };
            clearBox.Children.Add(clear);
            clearBox.Children.Add(clearText);
            Children.Add(Row(clearBox, "\uE706", Lang.T("شفافية الأسود"),
                Lang.T("0% أسود كامل، وكل ما زادت يبين اللي وراه أكثر")));

            var blur = new CheckBox { Style = St("Switch"), IsChecked = Glass.Blur };
            blur.Click += (_, _) => Glass.Blur = blur.IsChecked == true;
            Children.Add(Row(blur, "\uE91B", Lang.T("تغبيش اللي وراها"),
                Lang.T("تغبيش ويندوز نفسه، فيطلع في الستريم. يبان لما تكون الشفافية أكثر من 0%، وكل ما زادت الشفافية بان التغبيش أكثر")));

            // How strong the blur is, live as the slider moves.
            var more = new PillSlider((Brush)Application.Current.FindResource("Line"), Brushes.White, Brushes.White) { Width = 170, Value = Glass.BlurMore, VerticalAlignment = VerticalAlignment.Center };
            var moreText = new TextBlock { Text = Glass.BlurMore + "%", Style = St("RowDesc"), MinWidth = 40, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            more.Moved += () => { int v = (int)Math.Round(more.Value); if (v == Glass.BlurMore) return; Glass.BlurMore = v; moreText.Text = v + "%"; };
            var moreBox = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = Lang.Flow };
            moreBox.Children.Add(more);
            moreBox.Children.Add(moreText);
            Children.Add(Row(moreBox, "\uE91B", Lang.T("قوة التغبيش"),
                Lang.T("0% تغبيش ويندوز بس، وكل ما زادت تغبش أكثر")));

            Children.Add(new TextBlock { Text = Lang.T("أضف ويدجت"), Style = St("Section"), FontSize = 18, Margin = new Thickness(2, 24, 0, 8) });
            foreach (var kind in DeskWidgets.Kinds)
            {
                var add = new Button { Style = St("FlatButton"), Content = Lang.T("إضافة"), Padding = new Thickness(14, 5, 14, 5) };
                string id = kind.Id;
                add.Click += (_, _) =>
                {
                    _note.Text = DeskWidgets.Add(id) ? "" : Lang.T("ما فيه مكان فاضي على سطح المكتب لويدجت جديدة. شيل وحدة أو صغّرها.");
                };
                _kinds.Children.Add(Row(add, kind.Icon, kind.Name, kind.Description));
            }
            _kinds.IsEnabled = on.IsChecked == true;
            Children.Add(_kinds);
            _note.Style = St("RowDesc");
            _note.Margin = new Thickness(2, 8, 0, 0);
            _note.TextWrapping = TextWrapping.Wrap;
            Children.Add(_note);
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
