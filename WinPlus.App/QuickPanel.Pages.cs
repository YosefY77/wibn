using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Windows.Devices.Radios;

namespace WinPlus
{
    /// <summary>
    /// The quick settings' little menus, opened in the panel itself (like Windows' own) instead of Settings:
    /// Wi-Fi (the networks around: connect, password, disconnect), Bluetooth (the headsets and speakers:
    /// connect / disconnect) and the sound output (which speakers play). A back arrow returns to the tiles.
    /// </summary>
    internal sealed partial class QuickPanelWindow
    {
        private const double ListHeight = 288;   // the same height whatever is in it: the panel doesn't jump as it fills
        private string? _page;                    // null: the tiles
        private StackPanel? _list;                // the page's rows
        private int _pageToken;                   // a newer fill wins over an older one still on its way

        /// <summary>Opens a menu in the panel ("wifi", "bluetooth", "sound"), or back to the tiles (null).</summary>
        private void ShowPage(string? page)
        {
            _page = page;
            _editing = false;
            Rebuild();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        }

        private void BuildPage()
        {
            int token = ++_pageToken;
            string title = _page switch { "wifi" => "واي فاي", "bluetooth" => "بلوتوث", _ => "الصوت يطلع من" };
            RadioKind? radio = _page switch { "wifi" => RadioKind.WiFi, "bluetooth" => RadioKind.Bluetooth, _ => null };

            // The head: back, the name, and the switch (Wi-Fi / Bluetooth).
            var head = new DockPanel { Margin = new Thickness(Pad, Pad - 2, Pad, 6) };
            var back = Round(Icon(Lang.Flow == FlowDirection.RightToLeft ? "" : "", 14, _fg), Lang.T("رجوع"));
            back.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPage(null); };
            back.Margin = new Thickness(0, 0, 6, 0);
            DockPanel.SetDock(back, Dock.Left);
            head.Children.Add(back);
            if (radio is { } kind)
            {
                var sw = Switch(null, async want =>
                {
                    var r = await QuickPanel.RadioOf(kind);
                    if (r == null) return false;
                    try { await r.SetStateAsync(want ? RadioState.On : RadioState.Off); } catch { }
                    return r.State == RadioState.On;
                }, after: () => { if (_page != null) FillPage(_pageToken = _pageToken + 1, 700); });
                DockPanel.SetDock(sw.Control, Dock.Right);
                head.Children.Add(sw.Control);
                _ = Task.Run(async () =>
                {
                    var r = await QuickPanel.RadioOf(kind);
                    Dispatcher.BeginInvoke(() => sw.Set(r?.State == RadioState.On, r != null));
                });
            }
            head.Children.Add(new TextBlock { Text = Lang.T(title), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center });
            _body.Children.Add(head);

            _list = new StackPanel { Margin = new Thickness(Pad - 2, 0, Pad - 2, 0) };
            _body.Children.Add(new ScrollViewer
            {
                Height = ListHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _list, Focusable = false,
            });

            // The rest is in Windows' Settings (a new device to pair, a hidden network…).
            string more = _page switch { "wifi" => "ms-settings:network-wifi", "bluetooth" => "ms-settings:bluetooth", _ => "ms-settings:sound" };
            var link = new TextBlock
            {
                Text = Lang.T(_page == "bluetooth" ? "إقران جهاز جديد وأجهزة ثانية" : "إعدادات أكثر"), FontSize = 12.5, Foreground = _accent,
                Cursor = Cursors.Hand, Margin = new Thickness(Pad + 4, 8, Pad, Pad - 2), HorizontalAlignment = HorizontalAlignment.Left,
            };
            link.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                HideIt();
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(more) { UseShellExecute = true }); } catch { }
            };
            _body.Children.Add(link);
            FillPage(token, 0);
        }

        private void Note(string text, bool busy = false)
        {
            if (_list == null) return;
            _list.Children.Clear();
            _list.Children.Add(new TextBlock
            {
                Text = Lang.T(text), Foreground = _muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(12, busy ? 40 : 30, 12, 0),
            });
        }

        /// <summary>Fills the page's list (after ms, e.g. once a switch took effect).</summary>
        private async void FillPage(int token, int delayMs)
        {
            if (_list == null) return;
            if (delayMs > 0) await Task.Delay(delayMs);
            if (token != _pageToken || _page == null) return;
            switch (_page)
            {
                case "wifi": await FillWifi(token); break;
                case "bluetooth": await FillBluetooth(token); break;
                case "sound": FillSound(); break;
            }
        }

        // ---- Wi-Fi ------------------------------------------------------------------------------------------

        private async Task FillWifi(int token)
        {
            var radio = await QuickPanel.RadioOf(RadioKind.WiFi);
            if (token != _pageToken) return;
            if (radio != null && radio.State != RadioState.On) { Note("الواي فاي طافي"); return; }
            if (_list!.Children.Count == 0) Note("يدوّر على الشبكات…", busy: true);
            var (list, why) = await QuickConnect.Networks(scan: true);
            if (token != _pageToken) return;
            if (list == null || list.Count == 0)
            {
                Note(why switch
                {
                    "access" or "empty" => "ما قدرت أشوف الشبكات. شغّل الموقع لـWibn من إعدادات الخصوصية (ويندوز يطلبه عشان يعرض شبكات الواي فاي)",
                    "none" => "ما فيه واي فاي في هالجهاز",
                    _ => "ما قدرت أجيب الشبكات",
                });
                if (why is "access" or "empty")
                {
                    var open = Pill(Lang.T("افتح إعدادات الموقع"), () => { HideIt(); try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true }); } catch { } });
                    open.HorizontalAlignment = HorizontalAlignment.Center;
                    open.Margin = new Thickness(0, 12, 0, 0);
                    _list.Children.Add(open);
                }
                return;
            }
            _list.Children.Clear();
            foreach (var n in list) _list.Children.Add(WifiRow(n, token));
        }

        private FrameworkElement WifiRow(QuickConnect.Network n, int token)
        {
            string bars = n.Bars switch { <= 1 => "", 2 => "", 3 => "", _ => "" };
            string sub = n.Connected ? "متصل" : n.Secured ? "محمية" : "مفتوحة";
            var (row, subText, extra) = Row(bars, n.Ssid, Lang.T(sub), n.Connected);

            if (n.Connected)
            {
                var off = Pill(Lang.T("قطع الاتصال"), async () =>
                {
                    subText.Text = Lang.T("يقطع…");
                    await QuickConnect.Disconnect();
                    FillPage(_pageToken = _pageToken + 1, 400);
                });
                extra.Children.Add(off);
                return row;
            }

            async void Go(string? password)
            {
                subText.Text = Lang.T("يتصل…");
                string r = await QuickConnect.Connect(n, password);
                if (_page != "wifi") return;
                if (r == "ok") { FillPage(_pageToken = _pageToken + 1, 300); return; }
                if (r == "password")
                {
                    subText.Text = Lang.T(password == null ? "تحتاج كلمة سر" : "كلمة السر غلط");
                    AskPassword();
                    return;
                }
                subText.Text = Lang.T("ما قدر يتصل");
            }

            void AskPassword()
            {
                extra.Children.Clear();
                var box = new PasswordBox
                {
                    Height = 30, Padding = new Thickness(8, 5, 8, 5), Background = _tile, Foreground = _fg, BorderBrush = _line,
                    CaretBrush = _fg, VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight,
                };
                var ok = Pill(Lang.T("اتصال"), () => { if (box.Password.Length > 0) Go(box.Password); });
                ok.Margin = new Thickness(6, 0, 0, 0);
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter && box.Password.Length > 0) { e.Handled = true; Go(box.Password); } };
                var line = new DockPanel { Margin = new Thickness(0, 8, 0, 2) };
                DockPanel.SetDock(ok, Dock.Right);
                line.Children.Add(ok);
                line.Children.Add(box);
                extra.Children.Add(line);
                box.Focus();
            }

            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && IsInside<PasswordBox>(d)) return;
                e.Handled = true;
                if (extra.Children.Count > 0) return;   // already asking
                Go(null);
            };
            return row;
        }

        // ---- Bluetooth ---------------------------------------------------------------------------------------

        private async Task FillBluetooth(int token)
        {
            var radio = await QuickPanel.RadioOf(RadioKind.Bluetooth);
            if (token != _pageToken) return;
            if (radio != null && radio.State != RadioState.On) { Note("البلوتوث طافي"); return; }
            var list = await Task.Run(QuickConnect.Headsets);
            if (token != _pageToken) return;
            if (list.Count == 0) { Note("ما فيه سماعات أو مكبرات صوت بلوتوث مقترنة"); return; }
            _list!.Children.Clear();
            foreach (var h in list)
            {
                var (row, subText, _) = Row("", h.Name, Lang.T(h.Connected ? "متصل" : "غير متصل"), h.Connected);
                row.ToolTip = Lang.T(h.Connected ? "اضغط عشان تقطع الاتصال" : "اضغط عشان تتصل");
                var headset = h;
                row.MouseLeftButtonUp += async (_, e) =>
                {
                    e.Handled = true;
                    bool connect = !headset.Connected;
                    subText.Text = Lang.T(connect ? "يتصل…" : "يقطع…");
                    bool sent = await Task.Run(() => QuickConnect.SetHeadset(headset, connect));
                    if (!sent) { subText.Text = Lang.T("ما قدر"); return; }
                    // It takes a moment: look again a few times until it changed.
                    for (int i = 0; i < 8 && _page == "bluetooth"; i++)
                    {
                        await Task.Delay(1000);
                        var now = await Task.Run(QuickConnect.Headsets);
                        if (now.FirstOrDefault(x => x.Name == headset.Name)?.Connected == connect) break;
                    }
                    if (_page == "bluetooth") FillPage(_pageToken = _pageToken + 1, 0);
                };
                _list.Children.Add(row);
            }
        }

        // ---- Sound output ------------------------------------------------------------------------------------

        private void FillSound()
        {
            var list = QuickConnect.Speakers();
            _list!.Children.Clear();
            if (list.Count == 0) { Note("ما فيه سماعات"); return; }
            foreach (var s in list)
            {
                var (row, _, _) = Row("", s.Name, s.Default ? Lang.T("يطلع منها الصوت الحين") : "", s.Default);
                var speaker = s;
                row.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (speaker.Default) return;
                    QuickConnect.SetSpeaker(speaker.Id);
                    FillSound();
                };
                _list.Children.Add(row);
            }
        }

        // ---- Parts ---------------------------------------------------------------------------------------------

        /// <summary>A row: icon, name and a line under it (lit when it's the one in use), and room for more under that.</summary>
        private (Border Row, TextBlock Sub, StackPanel Extra) Row(string glyph, string name, string sub, bool lit)
        {
            var icon = Icon(glyph, 16, lit ? _accent : _fg);
            icon.Width = 30;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 3, 6, 0);
            var nameText = new TextBlock { Text = name, FontSize = 13, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis };
            var subText = new TextBlock { Text = sub, FontSize = 11.5, Foreground = lit ? _accent : _muted, Margin = new Thickness(0, 1, 0, 0), Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
            subText.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Text") { Source = subText, Converter = new TextVisible() });
            var extra = new StackPanel();
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(nameText);
            words.Children.Add(subText);
            words.Children.Add(extra);
            var dock = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);
            dock.Children.Add(words);
            var row = new Border
            {
                Child = dock, Padding = new Thickness(8, 7, 10, 7), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(8),
                Background = lit ? _tile : Brushes.Transparent, Cursor = Cursors.Hand,
            };
            row.MouseEnter += (_, _) => row.Background = _hover;
            row.MouseLeave += (_, _) => row.Background = lit ? _tile : Brushes.Transparent;
            return (row, subText, extra);
        }

        private sealed class TextVisible : System.Windows.Data.IValueConverter
        {
            public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c) => v is string s && s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
        }

        private Border Pill(string text, Action click)
        {
            var b = new Border
            {
                Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 8, 0, 2), CornerRadius = new CornerRadius(6),
                Background = _tile, BorderBrush = _line, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
            };
            b.MouseEnter += (_, _) => b.Background = _hover;
            b.MouseLeave += (_, _) => b.Background = _tile;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        /// <summary>An on/off switch. set(want) does it and says how it is after; until it's known it's faint.</summary>
        private (FrameworkElement Control, Action<bool, bool> Set) Switch(bool? start, Func<bool, Task<bool>> set, Action? after = null)
        {
            bool on = start == true;
            var knob = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 4, 0) };
            var knobMove = new TranslateTransform();
            knob.RenderTransform = knobMove;
            var track = new Border
            {
                Width = 40, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = knob,
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight,
                Opacity = start == null ? 0.4 : 1,
            };
            void Paint(bool animate)
            {
                track.Background = on ? _accent : Brushes.Transparent;
                track.BorderBrush = on ? _accent : _muted;
                knob.Background = on ? _onText : _fg;
                var to = on ? 18.0 : 0.0;
                if (animate) knobMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() });
                else { knobMove.BeginAnimation(TranslateTransform.XProperty, null); knobMove.X = to; }
            }
            Paint(false);
            bool busy = false;
            track.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (busy || track.Opacity < 1) return;
                busy = true;
                on = !on;
                Paint(true);
                bool now = await set(on);
                if (now != on) { on = now; Paint(true); }
                busy = false;
                after?.Invoke();
            };
            return (track, (value, known) => { on = value; track.Opacity = known ? 1 : 0.4; Paint(false); });
        }

        private static bool IsInside<T>(DependencyObject d) where T : DependencyObject
        {
            for (var x = d; x != null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
                if (x is T) return true;
            return false;
        }
    }
}
