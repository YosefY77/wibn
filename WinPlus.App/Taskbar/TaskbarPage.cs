using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>The "Taskbar" page: Wibn's taskbar and each of its parts, every one with its own switch.</summary>
    internal sealed class TaskbarPage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);
        private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

        private readonly FrameworkElement _parts;

        public TaskbarPage()
        {
            // ---- On / off
            var on = new CheckBox { Style = St("Switch"), IsChecked = TaskbarSettings.Enabled };
            on.Click += (_, _) =>
            {
                TaskbarSettings.Enabled = on.IsChecked == true;
                TaskbarHost.Apply();
                UpdateEnabled(on.IsChecked == true);
            };
            Children.Add(Row(on, "\uE7C4", Lang.T("تاسك بار Wibn"),
                Lang.T("تاسك بار خاص بـWibn بدل تاسك بار ويندوز: ابدأ، البرامج، الأيقونات اللي جنب الساعة والساعة. لما تطفيه يرجع تاسك بار ويندوز")));

            var parts = new StackPanel();
            _parts = parts;

            // ---- Look
            parts.Children.Add(Section(Lang.T("الشكل")));
            var style = new ComboBox { Width = 170, VerticalAlignment = VerticalAlignment.Center };
            style.Items.Add(Lang.T("مثل ويندوز"));
            style.Items.Add(Lang.T("مثل الماك"));
            style.SelectedIndex = TaskbarSettings.Style;
            style.SelectionChanged += (_, _) => TaskbarSettings.Style = style.SelectedIndex;
            var grid = new OptionGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
            var size = new ComboBox { Width = 170, VerticalAlignment = VerticalAlignment.Center };
            size.Items.Add(Lang.T("صغير"));
            size.Items.Add(Lang.T("وسط"));
            size.Items.Add(Lang.T("كبير"));
            size.SelectedIndex = TaskbarSettings.Size;
            size.SelectionChanged += (_, _) => TaskbarSettings.Size = size.SelectedIndex;
            grid.Children.Add(Row(size, "\uE740", Lang.T("الحجم"), Lang.T("حجم التاسك بار والأيقونات مع بعض")));
            grid.Children.Add(Row(style, "\uE771", Lang.T("الشكل"),
                Lang.T("ويندوز: شريط بعرض الشاشة. الماك: شريط عائم بالنص، تكبّره أو تصغّره بالسحب من طرفه اليمين أو اليسار")));

            // ---- Magnify: its own switch, and how strong
            var magnifyOn = new CheckBox { Style = St("Switch"), IsChecked = TaskbarSettings.MagnifyOn };
            magnifyOn.Click += (_, _) => TaskbarSettings.MagnifyOn = magnifyOn.IsChecked == true;
            grid.Children.Add(Row(magnifyOn, "\uE71E", Lang.T("تكبير الأيقونات تحت الماوس"),
                Lang.T("الأيقونة اللي تحت الماوس تكبر واللي جنبها شوي، مثل الماك")));

            var strength = new PillSlider(Res("Line"), Brushes.White, Brushes.White) { Width = 170, Value = TaskbarSettings.Magnify };
            var strengthText = new TextBlock { Style = St("RowDesc"), Width = 44, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            strengthText.Text = (int)strength.Value + "%";
            // Saved a moment after you stop moving it (every save lays the taskbars out again).
            var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            save.Tick += (_, _) => { save.Stop(); TaskbarSettings.Magnify = Math.Max(1, (int)strength.Value); };
            strength.Moved += () =>
            {
                if (strength.Value < 1) strength.Value = 1;
                strengthText.Text = (int)strength.Value + "%";
                save.Stop();
                save.Start();
            };
            var strengthRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            strengthRow.Children.Add(strength);
            strengthRow.Children.Add(strengthText);
            grid.Children.Add(Row(strengthRow, "\uE9E9", Lang.T("قوة التكبير"), Lang.T("كم تكبر الأيقونة")));
            grid.Children.Add(SliderRow("\uE8A3", Lang.T("مدى التكبير"), Lang.T("كم أيقونة حول الماوس تكبر. الباقي يبقى بحجمه"),
                TaskbarSettings.MagnifyRange, 1, v => (1 + v / 100.0 * 4).ToString("0.#"), v => TaskbarSettings.MagnifyRange = v));

            // ---- The Start button: shown or not
            grid.Children.Add(Switch("\uE80F", Lang.T("زر ابدأ"), Lang.T("زر ابدأ في أول التاسك بار"),
                () => TaskbarSettings.ShowStart, v => TaskbarSettings.ShowStart = v));
            // ---- The Start button's picture
            var pick = new Button { Style = St("FlatButton"), Content = Lang.T("اختر صورة"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
            var reset = new Button { Style = St("FlatButton"), Content = Lang.T("الأيقونة الافتراضية"), Padding = new Thickness(14, 5, 14, 5) };
            pick.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("صور") + "|*.png;*.ico;*.jpg;*.jpeg;*.bmp" };
                if (dialog.ShowDialog() != true) return;
                // Wibn keeps its own copy: the picture stays even if the one chosen is moved or deleted.
                string copy = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "start-icon.png");
                try
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy)!);
                    System.IO.File.Copy(dialog.FileName, copy, true);
                    TaskbarSettings.StartIcon = copy;
                }
                catch (Exception ex) { CrashLog.Write("start icon copy", ex); TaskbarSettings.StartIcon = dialog.FileName; }
            };
            reset.Click += (_, _) => TaskbarSettings.StartIcon = "";
            var startRow = new StackPanel { Orientation = Orientation.Horizontal };
            startRow.Children.Add(pick);
            startRow.Children.Add(reset);
            grid.Children.Add(Row(startRow, "\uE8B9", Lang.T("صورة زر ابدأ"), Lang.T("الصورة اللي على زر ابدأ. تقدر تختار أي صورة PNG أو ICO")));
            parts.Children.Add(grid);

            // ---- Behaviour
            parts.Children.Add(Section(Lang.T("التاسك بارات")));
            var grid2 = new OptionGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
            grid2.Children.Add(Switch("\uE916", Lang.T("تاسك بار الساعة"), Lang.T("الساعة والأيقونات اللي جنبها واللغة. طفّه لو تستخدم الجزيرة العائمة، فيها كل هذا"),
                () => TaskbarSettings.ShowClock, v => TaskbarSettings.ShowClock = v));
            grid2.Children.Add(Switch("\uE823", Lang.T("الساعة لحالها"), Lang.T("الساعة في تاسك بار صغير لحاله جنب التاسك بار الأساسي"),
                () => TaskbarSettings.SeparateClock, v => TaskbarSettings.SeparateClock = v));
            grid2.Children.Add(Switch("\uE774", Lang.T("لغة الكيبورد"), Lang.T("لغة الكتابة الحالية (ENG أو ARA) جنب الساعة. اضغطها وتتغير"),
                () => TaskbarSettings.ShowLanguage, v => TaskbarSettings.ShowLanguage = v));
            grid2.Children.Add(Switch("\uE740", Lang.T("تختفي مع النوافذ المكبّرة"), Lang.T("لما تكبّر نافذة تختفي كل التاسك بارات وتاخذ النافذة الشاشة كاملة. خلّ الماوس عند طرف الشاشة وتطلع. وهي شغالة، التاسك بارات ما تحجز مكان من الشاشة"),
                () => TaskbarSettings.HideOnMaximize, v => TaskbarSettings.HideOnMaximize = v));
            grid2.Children.Add(SliderRow("\uE916", Lang.T("وقت الانتظار قبل ما يطلع"), Lang.T("كم يظل الماوس عند طرف الشاشة قبل ما يطلع التاسك بار المختفي"),
                TaskbarSettings.PeekDelay / 100, 0, v => Lang.F("{0} ث", (v / 10.0).ToString("0.0")), v => TaskbarSettings.PeekDelay = v * 100));
            grid2.Children.Add(Switch("\uE7F4", Lang.T("في كل الشاشات"), Lang.T("تاسك بار في كل شاشة، مو بس الشاشة الأساسية"),
                () => TaskbarSettings.AllScreens, v => TaskbarSettings.AllScreens = v));
            parts.Children.Add(grid2);

            Children.Add(parts);

            UpdateEnabled(on.IsChecked == true);
        }

        private void UpdateEnabled(bool on) => _parts.IsEnabled = on;

        // ---- Building blocks ----------------------------------------------------------------------

        /// <summary>A row with a slider (0–100), its value shown beside it, saved a moment after it stops moving.</summary>
        private static Border SliderRow(string icon, string title, string desc, int value, int least, Func<int, string> label, Action<int> save)
        {
            var slider = new PillSlider(Res("Line"), Brushes.White, Brushes.White) { Width = 170, Value = Math.Clamp(value, 0, 100) };
            var text = new TextBlock { Style = St("RowDesc"), Width = 50, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            text.Text = label((int)slider.Value);
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            wait.Tick += (_, _) => { wait.Stop(); save(Math.Max(least, (int)slider.Value)); };
            slider.Moved += () =>
            {
                if (slider.Value < least) slider.Value = least;
                text.Text = label((int)slider.Value);
                wait.Stop();
                wait.Start();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(slider);
            row.Children.Add(text);
            return Row(row, icon, title, desc);
        }

        private static Border Switch(string icon, string title, string desc, Func<bool> get, Action<bool> set)
        {
            var box = new CheckBox { Style = St("Switch"), IsChecked = get() };
            box.Click += (_, _) => set(box.IsChecked == true);
            return Row(box, icon, title, desc);
        }

        private static TextBlock Section(string text) =>
            new() { Text = text, Style = St("Section"), FontSize = 18, Margin = new Thickness(2, 24, 0, 8) };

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
