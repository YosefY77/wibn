using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// A shortcut's button (press it, then press the keys) and its ✕ to take it off, like the wallpapers' one.
    /// The feature registers the shortcut itself; this only reads and sets it.
    /// </summary>
    internal sealed class ShortcutPicker : StackPanel
    {
        private readonly Func<string> _text;
        private readonly Func<bool> _failed;
        private readonly Action<uint, uint> _set;
        private readonly Action _pause, _resume;
        private readonly Button _key, _clear;
        private bool _capturing;

        /// <summary>Shown under the row's title: the normal text, or a warning when another program has the shortcut.</summary>
        public TextBlock Desc { get; } = new() { TextWrapping = TextWrapping.Wrap };
        private readonly string _normal;

        /// <param name="text">The shortcut as text ("" = none).</param>
        /// <param name="failed">Windows refused it (another program has it).</param>
        /// <param name="set">A new one (0, 0 = none); registers it.</param>
        /// <param name="pause">Lets go of it while a new one is picked (or pressing it would run it).</param>
        /// <param name="resume">Takes it again (picking was cancelled).</param>
        public ShortcutPicker(string normalDesc, Func<string> text, Func<bool> failed, Action<uint, uint> set, Action pause, Action resume)
        {
            _normal = normalDesc;
            _text = text; _failed = failed; _set = set; _pause = pause; _resume = resume;
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            Desc.Style = (Style)Application.Current.FindResource("RowDesc");
            _key = new Button { Style = (Style)Application.Current.FindResource("FlatButton"), Padding = new Thickness(14, 5, 14, 5), MinWidth = 110 };
            _key.Click += (_, _) => Start();
            _clear = new Button
            {
                Style = (Style)Application.Current.FindResource("FlatButton"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0),
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11 },
                ToolTip = Lang.T("إزالة الاختصار"),
            };
            _clear.Click += (_, _) => { _set(0, 0); Update(); };
            Children.Add(_clear);
            Children.Add(_key);
            Update();
        }

        private void Update()
        {
            string t = _text();
            if (!_capturing) _key.Content = t.Length > 0 ? t : Lang.T("اختيار");
            _clear.Visibility = t.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool failed = _failed();
            Desc.Text = failed ? Lang.T("⚠ برنامج ثاني ماخذ هذا الاختصار، اختر غيره") : _normal;
            Desc.Foreground = failed ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40)) : (Brush)Application.Current.FindResource("Muted");
        }

        private void Start()
        {
            var window = Window.GetWindow(this);
            if (window == null || _capturing) return;
            _capturing = true;
            _pause();
            _key.Content = Lang.T("اضغط الاختصار…");
            window.PreviewKeyDown += OnKey;
            window.Deactivated += OnCancel;
        }

        private void Stop()
        {
            var window = Window.GetWindow(this);
            if (window != null)
            {
                window.PreviewKeyDown -= OnKey;
                window.Deactivated -= OnCancel;
            }
            _capturing = false;
        }

        private void OnCancel(object? sender, EventArgs e) { Stop(); _resume(); Update(); }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (!_capturing) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { OnCancel(null, EventArgs.Empty); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                    or Key.LWin or Key.RWin or Key.None or Key.Tab)
                return;   // wait for the actual key

            uint mods = 0;
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control)) mods |= HotkeyManager.MOD_CONTROL;
            if (m.HasFlag(ModifierKeys.Alt)) mods |= HotkeyManager.MOD_ALT;
            if (m.HasFlag(ModifierKeys.Shift)) mods |= HotkeyManager.MOD_SHIFT;
            if (m.HasFlag(ModifierKeys.Windows) || Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
                mods |= HotkeyManager.MOD_WIN;

            bool alone = key >= Key.F1 && key <= Key.F24;
            if (!alone && (mods & (HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT | HotkeyManager.MOD_WIN)) == 0)
            {
                _key.Content = Lang.T("لازم معه Ctrl أو Alt");
                return;
            }
            Stop();
            _set(mods, (uint)KeyInterop.VirtualKeyFromKey(key));
            Update();
        }
    }
}
