using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>The animations' settings (HKCU\Software\WinPlus\Animations).</summary>
    internal static class AnimSettings
    {
        private const string Key = @"Software\WinPlus\Animations";

        public const int DefaultOpen = 170;

        /// <summary>How long the Start menu takes to open (ms; 0 = at once). Closing takes two thirds of it.</summary>
        public static int OpenMs { get => Math.Clamp(Get("OpenMs", DefaultOpen), 0, 1000); set => Set("OpenMs", value); }

        public static TimeSpan Open => TimeSpan.FromMilliseconds(Math.Max(1, OpenMs));
        public static TimeSpan Close => TimeSpan.FromMilliseconds(Math.Max(1, OpenMs * 2 / 3));

        private static int Get(string name, int def)
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(name) is int v ? v : def; }
            catch { return def; }
        }

        private static void Set(string name, int value)
        {
            try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue(name, value, RegistryValueKind.DWord); } catch { }
        }
    }

    /// <summary>The "Animations" page: how fast Wibn's Start menu opens.</summary>
    internal sealed class AnimationsPage : StackPanel
    {
        private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

        public AnimationsPage()
        {
            // ---- The Start menu opening ----
            Children.Add(Section(Lang.T("قائمة ابدأ")));
            Children.Add(SliderRow("", Lang.T("سرعة فتح قائمة ابدأ"),
                Lang.T("كم تاخذ النافذة لين تفتح (وتتسكّر بأسرع من كذا شوي). 0 = تطلع على طول بدون حركة"),
                0, 1000, AnimSettings.OpenMs, v => AnimSettings.OpenMs = v, Seconds).Row);

            var reset = new Button { Style = Res<Style>("FlatButton"), Content = Lang.T("رجّع الافتراضي"), Padding = new Thickness(16, 7, 16, 7), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 18, 0, 0) };
            reset.Click += (_, _) =>
            {
                AnimSettings.OpenMs = AnimSettings.DefaultOpen;
                if (Parent is ContentControl host) host.Content = new AnimationsPage();   // the page again, with the defaults
            };
            Children.Add(reset);
        }

        private static string Seconds(int ms) =>
            ms == 0 ? Lang.T("بدون") : Lang.F("{0} ث", (ms / 1000.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>A row with a slider and its value; saves as it moves.</summary>
        private static (PillSlider Slider, Border Row) SliderRow(string icon, string title, string desc, int min, int max, int value, Action<int> save, Func<int, string> show)
        {
            // The same slider as everywhere in Wibn, in steps of 10 between min and max.
            double Pct(int v) => (v - min) * 100.0 / (max - min);
            var slider = new PillSlider(Res<Brush>("Line"), Brushes.White, Brushes.White) { Width = 240, VerticalAlignment = VerticalAlignment.Center, Value = Pct(value) };
            var text = new TextBlock { Text = show(value), Style = Res<Style>("RowDesc"), MinWidth = 54, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            int shown = value;
            slider.Moved += () =>
            {
                int v = (int)Math.Round((min + slider.Value * (max - min) / 100) / 10.0) * 10;
                v = Math.Clamp(v, min, max);
                if (v == shown) return;
                shown = v;
                text.Text = show(v);
                save(v);
            };
            var box = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = Lang.Flow };
            box.Children.Add(slider);
            box.Children.Add(text);
            return (slider, Row(box, icon, title, desc));
        }

        private static TextBlock Section(string text) =>
            new() { Text = text, Style = Res<Style>("Section"), FontSize = 18, Margin = new Thickness(2, 24, 0, 8) };

        private static Border Row(UIElement control, string icon, string title, string desc)
        {
            DockPanel.SetDock(control, Dock.Right);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, Style = Res<Style>("RowTitle") });
            text.Children.Add(new TextBlock { Text = desc, Style = Res<Style>("RowDesc"), TextWrapping = TextWrapping.Wrap });
            var dock = new DockPanel();
            dock.Children.Add(control);
            dock.Children.Add(new TextBlock { Text = icon, Style = Res<Style>("RowIcon") });
            dock.Children.Add(text);
            return new Border { Style = Res<Style>("Row"), Child = dock, Margin = new Thickness(0, 0, 0, 8) };
        }
    }
}
