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

            // Their color, see-through amount and blur: on the Theme page (one look for everything Wibn draws).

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
