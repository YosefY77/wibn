using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// Asked when the main window's X is pressed: close Wibn for real, or leave it running beside the clock.
    /// Made for people new to computers: two big plain buttons and one sentence each, so nobody is left
    /// wondering why the app "didn't close".
    /// </summary>
    internal sealed class CloseDialog : Window
    {
        public enum Choice { Cancel, Background, Exit }

        public Choice Result { get; private set; } = Choice.Cancel;

        private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

        private CloseDialog()
        {
            Title = "Wibn";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Res<Brush>("Bg");
            Foreground = Res<Brush>("Fg");
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            FlowDirection = Lang.Flow;

            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            root.Children.Add(new TextBlock
            {
                Text = Lang.T("تبي تسكّر Wibn؟"), FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14),
            });

            root.Children.Add(Option("\uE711", Lang.T("سكّر Wibn"),
                Lang.T("يقفل البرنامج كامل، وكل شي غيّره يرجع مثل ويندوز العادي"), "DangerButton", Choice.Exit));
            root.Children.Add(Option("\uE921", Lang.T("خلّه شغال بالخلفية"),
                Lang.T("النافذة تختفي بس ميزاته تبقى شغالة. ترجع له من أيقونته جنب الساعة"), "FlatButton", Choice.Background));

            var remember = new CheckBox
            {
                Content = Lang.T("لا تسألني مرة ثانية"), Foreground = Res<Brush>("Muted"), Margin = new Thickness(2, 10, 0, 0),
            };
            root.Children.Add(remember);
            root.Children.Add(new TextBlock
            {
                Text = Lang.T("تقدر تغيّرها بعدين من الإعدادات العامة"), Style = Res<Style>("RowDesc"), Margin = new Thickness(2, 2, 0, 0),
            });
            Content = root;

            Closed += (_, _) =>
            {
                if (remember.IsChecked == true && Result != Choice.Cancel)
                    SettingsStore.CloseButton = Result == Choice.Background ? 1 : 2;
            };
            KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        private Button Option(string icon, string title, string desc, string style, Choice choice)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = desc, FontSize = 12.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            var dock = new DockPanel { Width = 372 };
            var glyph = new TextBlock
            {
                Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 14, 0),
            };
            DockPanel.SetDock(glyph, Dock.Left);
            dock.Children.Add(glyph);
            dock.Children.Add(text);
            var b = new Button
            {
                Style = Res<Style>(style), Content = dock, Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            b.Click += (_, _) => { Result = choice; Close(); };
            return b;
        }

        /// <summary>Shows the question over the owner and returns what was picked (Cancel if the dialog was just closed).</summary>
        public static Choice Ask(Window? owner)
        {
            var d = new CloseDialog();
            if (owner != null && owner.IsVisible) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            d.ShowDialog();
            return d.Result;
        }
    }
}
