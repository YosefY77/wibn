using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// Finding a file, in a window of its own (it was a page in Wibn's side menu): opened from the home page, or
    /// with a keyboard shortcut (Shortcuts → "ابحث عن ملف"). One at a time: opening it again brings it to the
    /// front. Esc closes it; closed, its results are let go.
    /// </summary>
    internal sealed class FindWindow : Window
    {
        private static FindWindow? _open;
        private readonly FindFilesView _view = new();

        public static void Open()
        {
            if (!Features.IsOn("find")) return;
            if (_open != null)
            {
                if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
                _open.Activate();
                _open.FocusBox();
                return;
            }
            _open = new FindWindow();
            _open.Show();
            _open.Activate();
        }

        private FindWindow()
        {
            Title = Lang.T("ابحث عن ملف") + " — Wibn";
            Width = 860;
            Height = 620;
            MinWidth = 560;
            MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FlowDirection = Lang.Flow;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("Bg");
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Fg");
            Icon = Application.Current.MainWindow?.Icon;   // Wibn's

            var page = new DockPanel { Margin = new Thickness(28, 20, 28, 20) };
            var head = new StackPanel();
            DockPanel.SetDock(head, Dock.Top);
            head.Children.Add(new TextBlock { Text = Lang.T("ابحث عن ملف"), Style = (Style)Application.Current.FindResource("PageTitle") });
            head.Children.Add(new TextBlock
            {
                Text = Lang.T("اكتب اسم الملف أو المجلد أو جزء منه، ويدور عليه في كل القرص. تقدر تستخدم * مثل *.pdf"),
                Style = (Style)Application.Current.FindResource("PageDesc"),
            });
            page.Children.Add(head);
            page.Children.Add(_view);
            Content = page;

            SourceInitialized += (_, _) => DarkTitleBar();
            Loaded += (_, _) => FocusBox();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            Closed += (_, _) => { _view.Release(); _open = null; };
        }

        private void FocusBox() =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { _view.NameBox.Focus(); _view.NameBox.SelectAll(); }));

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>A black title bar, as Wibn's window.</summary>
        private void DarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1, caption = 0x000C0A0A /* #0A0A0C as BGR */, text = 0x00F7F5F5;
                DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
                DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, ref caption, sizeof(int));
                DwmSetWindowAttribute(hwnd, 36 /* DWMWA_TEXT_COLOR */, ref text, sizeof(int));
            }
            catch { }
        }
    }
}
