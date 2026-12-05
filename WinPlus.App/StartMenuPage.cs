using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>The "Start menu" page: Wibn's Start menu on / off, and the Windows key helper (set up once as admin).</summary>
    internal sealed class StartMenuPage : StackPanel
    {
        private readonly CheckBox _on;
        private readonly TextBlock _keyState;
        private readonly Button _keyButton, _try;
        private bool _keyReady, _busy;

        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public StartMenuPage()
        {
            _on = new CheckBox { Style = St("Switch"), IsChecked = StartMenu.Enabled };
            _on.Click += (_, _) =>
            {
                StartMenu.Enabled = _on.IsChecked == true;
                _ = RefreshAsync();
            };
            Children.Add(VideoPage.Row(_on, "", Lang.T("قائمة ابدأ حق Wibn"),
                Lang.T("تفتح بدل قائمة ويندوز: من زر الويندوز، من Ctrl + Esc، ومن زر ابدأ في التاسك بار"), 3));

            // ---- The Windows key
            _keyState = new TextBlock { Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap };
            _keyButton = new Button { Style = St("AccentButton"), Padding = new Thickness(16, 6, 16, 6), MinWidth = 120 };
            _keyButton.Click += async (_, _) => await KeyButtonAsync();
            Children.Add(VideoPage.Row(_keyButton, "", Lang.T("زر الويندوز"), _keyState, 3));

            _try = new Button { Style = St("FlatButton"), Content = Lang.T("افتحها"), Padding = new Thickness(16, 6, 16, 6), MinWidth = 120 };
            _try.Click += (_, _) => StartMenu.Toggle();
            Children.Add(VideoPage.Row(_try, "", Lang.T("جرّبها"), Lang.T("تفتح القائمة الحين عشان تشوفها"), 3));

            Children.Add(Section(Lang.T("طريقة الاستخدام")));
            Children.Add(Note("• " + Lang.T("اكتب على طول وتطلع لك البرامج. Enter يفتح أول نتيجة، والأسهم تتنقل بينها.")));
            Children.Add(Note("• " + Lang.T("كليك يمين على أي برنامج: ثبّته في ابدأ أو شيله، شغّله كمسؤول، أو احذفه.")));
            Children.Add(Note("• " + Lang.T("اضغط على أي حرف في \"كل البرامج\" وتنتقل لأي حرف ثاني بسرعة.")));
            Children.Add(Note("• " + Lang.T("لو قفلت Wibn، زر الويندوز يرجع يفتح قائمة ويندوز الأصلية على طول.")));
            Children.Add(Note("• " + Lang.T("شكلها ولونها من إعدادات الزجاج والويدجتات.")));

            IsVisibleChanged += (_, _) => { if (IsVisible) _ = RefreshAsync(); };
            _ = RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            bool on = StartMenu.Enabled;
            _on.IsChecked = on;
            _try.IsEnabled = on;
            var (installed, running) = await Task.Run(() => (StartKey.Installed, StartKey.HelperRunning));
            _keyReady = installed;
            if (_busy) return;
            _keyButton.IsEnabled = true;
            if (!installed)
            {
                _keyButton.Content = Lang.T("فعّل زر الويندوز");
                _keyButton.Style = St("AccentButton");
                _keyState.Text = Lang.T("عشان زر الويندوز يفتح قائمة Wibn فوق كل النوافذ، حتى اللي شغالة كمسؤول. ويندوز يطلب موافقة المسؤول مرة وحدة بس. بدونه تفتحها من زر ابدأ في تاسك بار Wibn.");
                _keyState.Foreground = (Brush)Application.Current.FindResource("Muted");
            }
            else
            {
                _keyButton.Content = Lang.T("شيله");
                _keyButton.Style = St("FlatButton");
                _keyState.Text = on && running
                    ? "✓ " + Lang.T("شغال: زر الويندوز يفتح قائمة Wibn.")
                    : on ? Lang.T("مفعّل، ويشتغل بعد لحظات.") : Lang.T("مفعّل، ويشتغل لما تشغّل قائمة ابدأ فوق.");
                _keyState.Foreground = on && running ? new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F)) : (Brush)Application.Current.FindResource("Muted");
            }
        }

        private async Task KeyButtonAsync()
        {
            if (_busy) return;
            _busy = true;
            _keyButton.IsEnabled = false;
            try
            {
                bool ok = _keyReady ? await Task.Run(StartKey.Uninstall) : await Task.Run(StartKey.Install);
                if (!ok && !_keyReady)
                    _keyState.Text = Lang.T("ما تفعّل: لازم توافق على طلب المسؤول.");
                await Task.Delay(1200);   // the helper takes a moment to start
            }
            finally { _busy = false; }
            await RefreshAsync();
        }

        private static TextBlock Section(string text) =>
            new() { Text = text, Style = St("Section"), FontSize = 18, Margin = new Thickness(2, 22, 0, 8) };

        private static TextBlock Note(string text) =>
            new() { Text = text, Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
    }
}
