using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Select a date in any app (15/9 or 15/9/1447), or put the mouse on it, and press the shortcut (Ctrl+Alt+H at
    /// first): a small glass box shows by the mouse with the date in the other calendar (Hijri ↔ Gregorian, Umm al-Qura).
    /// Two numbers are the day and the month (this year, both ways shown); three have the year too, and the year tells
    /// which calendar it is in. A click on a row copies the result.
    ///
    /// How: the shortcut is a Windows hotkey on Wibn's message window (the app in front keeps the focus); the text is
    /// read with UI Automation (the selection, or the line under the mouse) off the UI thread.
    /// </summary>
    internal static class DateConvert
    {
        private const string Key = @"Software\WinPlus\DateConvert";
        private const int HotkeyId = 0xB301;
        private const int WM_HOTKEY = 0x0312;
        public const uint DefaultMods = HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT, DefaultKey = 0x48;   // Ctrl+Alt+H

        private static int GetInt(string name, int fallback)
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(name) is int v ? v : fallback; } catch { return fallback; }
        }

        public static uint HotkeyMods => (uint)GetInt("Mods", (int)DefaultMods);
        public static uint HotkeyKey => (uint)GetInt("Key", (int)DefaultKey);
        public static bool HasHotkey => HotkeyKey != 0;
        public static string HotkeyText => HasHotkey ? HotkeyManager.KeyText(HotkeyMods, HotkeyKey) : "";

        /// <summary>Did Windows refuse the shortcut (another program has it)?</summary>
        public static bool HotkeyFailed { get; private set; }

        /// <summary>No key (0) turns it off.</summary>
        public static void SetHotkey(uint mods, uint vk)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue("Mods", (int)mods, RegistryValueKind.DWord);
                k.SetValue("Key", (int)vk, RegistryValueKind.DWord);
            }
            catch { }
            Refresh();
        }

        private static HwndSource? _window;
        private static bool _registered;

        public static void Init(HwndSource window)
        {
            if (_window != null) return;
            _window = window;
            window.AddHook(WndProc);
            Refresh();
        }

        public static void Refresh()
        {
            if (_window == null) return;
            Pause();
            HotkeyFailed = false;
            if (HasHotkey)
            {
                _registered = RegisterHotKey(_window.Handle, HotkeyId, HotkeyMods | 0x4000 /* MOD_NOREPEAT */, HotkeyKey);
                HotkeyFailed = !_registered;
            }
        }

        /// <summary>Lets go of the shortcut (while a new one is being picked, and when Wibn closes).</summary>
        public static void Pause()
        {
            if (_window == null || !_registered) return;
            UnregisterHotKey(_window.Handle, HotkeyId);
            _registered = false;
        }

        public static void Stop()
        {
            Pause();
            CloseBox();
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                _ = Look();
            }
            return IntPtr.Zero;
        }

        private static DateBox? _box;   // UI thread only
        private static int _seq;

        // ---- Reading the date ---------------------------------------------------------------------------------

        private static async Task Look()
        {
            int seq = ++_seq;
            CloseBox();
            GetCursorPos(out POINT pt);
            List<Option>? options = null;
            string found = "";
            try
            {
                var read = Task.Run(() => ReadAt(pt));
                if (await Task.WhenAny(read, Task.Delay(1500)) == read && read.Result is { } r)
                {
                    var m = Find(r.Text, r.Offset);
                    if (m != null) { options = Options(m); found = m.Value.Trim(); }
                }
            }
            catch (Exception ex) { CrashLog.Write("date convert read", ex); }
            if (seq != _seq) return;
            if (options == null || options.Count == 0)
            {
                CaptureToast.Show(Lang.T("ما لقيت تاريخ"), Lang.T("حدد التاريخ (مثل 15/9/1447) أو حط الماوس عليه، واضغط الاختصار"));
                return;
            }
            try
            {
                _box = new DateBox(found, options);
                _box.Closed += (s, _) => { if (ReferenceEquals(_box, s)) _box = null; };
                _box.ShowNear(pt.X, pt.Y);
            }
            catch (Exception ex) { CrashLog.Write("date convert box", ex); }
        }

        /// <summary>The selected text (offset -1), or the line under the mouse and where in it the mouse is.</summary>
        private static (string Text, int Offset)? ReadAt(POINT p)
        {
            var pt = new Point(p.X, p.Y);

            // The selection in the app in front (the shortcut doesn't move the focus).
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused != null && focused.Current.ProcessId != Environment.ProcessId && Selection(focused) is { } sel) return (sel, -1);
            }
            catch { }

            // Else the line under the mouse.
            IntPtr hwnd = WindowFromPoint(p);
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return null;   // Wibn's own windows: never (and no waiting on our UI thread)

            AutomationElement? el;
            try { el = AutomationElement.FromPoint(pt); } catch { return null; }
            var walker = TreeWalker.ControlViewWalker;
            for (int i = 0; el != null && i < 10; i++)
            {
                try
                {
                    if (el.TryGetCurrentPattern(TextPattern.Pattern, out object o))
                    {
                        var tp = (TextPattern)o;
                        if (Selection(el) is { } sel) return (sel, -1);
                        var at = tp.RangeFromPoint(pt);
                        var line = at.Clone();
                        line.ExpandToEnclosingUnit(TextUnit.Line);
                        string text = line.GetText(400);
                        var before = line.Clone();
                        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, at, TextPatternRangeEndpoint.Start);
                        return (text, before.GetText(400).Length);
                    }
                }
                catch { }
                try { el = walker.GetParent(el); } catch { el = null; }
            }
            return null;
        }

        private static string? Selection(AutomationElement el)
        {
            if (!el.TryGetCurrentPattern(TextPattern.Pattern, out object o)) return null;
            var ranges = ((TextPattern)o).GetSelection();
            if (ranges.Length == 0) return null;
            string s = ranges[0].GetText(60);
            return string.IsNullOrWhiteSpace(s) || s.Length > 40 ? null : s;
        }

        // 15/9 · 15/9/1447 · 1447-09-15 · 15.9.2026, maybe with هـ / م after it.
        private static readonly Regex DateRx = new(
            @"(?<![\d/.\-])(?<a>\d{1,4})\s?(?<s>[/\-.])\s?(?<b>\d{1,2})(?:\s?\k<s>\s?(?<c>\d{1,4}))?(?![\d/\-]|\.\d)(?:\s?(?<era>هـ|ه|م|AH|AD|H)(?!\p{L}))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static Match? Find(string text, int offset)
        {
            text = Normalize(text);
            if (offset < 0)
            {
                // A selection: it has to be just the date.
                var m = DateRx.Match(text.Trim());
                return m.Success && m.Index == 0 && m.Length == text.Trim().Length ? m : null;
            }
            foreach (Match m in DateRx.Matches(text))
                if (offset >= m.Index - 1 && offset <= m.Index + m.Length) return m;
            return null;
        }

        /// <summary>Western digits, and no direction marks.</summary>
        private static string Normalize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c is >= '٠' and <= '٩') sb.Append((char)('0' + (c - '٠')));
                else if (c is >= '۰' and <= '۹') sb.Append((char)('0' + (c - '۰')));
                else if (c is '‎' or '‏' or '؜' or '‪' or '‫' or '‬' or '⁦' or '⁧' or '⁨' or '⁩') continue;
                else if (c == ' ') sb.Append(' ');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        internal sealed record Option(bool FromHijri, string Result, string Copy);

        private static readonly UmAlQuraCalendar Um = new();

        private static List<Option> Options(Match m)
        {
            var list = new List<Option>();
            string a = m.Groups["a"].Value, b = m.Groups["b"].Value, c = m.Groups["c"].Value;
            string sep = m.Groups["s"].Value;
            string era = m.Groups["era"].Value.ToUpperInvariant();
            bool? hijri = era switch { "هـ" or "ه" or "AH" or "H" => true, "م" or "AD" => false, _ => null };

            if (c.Length == 0)
            {
                // Day and month (this year). "15.9" is a number, not a date.
                if (sep == "." || a.Length > 2) return list;
                int d = int.Parse(a), mo = int.Parse(b);
                if (hijri != false) Add(list, true, d, mo, null, sep, false);
                if (hijri != true) Add(list, false, d, mo, null, sep, false);
                return list;
            }

            bool yearFirst = a.Length == 4;
            int y = int.Parse(yearFirst ? a : c), day = int.Parse(yearFirst ? c : a), month = int.Parse(b);
            if ((yearFirst ? a : c).Length < 4) return list;   // 15/9/47: which century? left alone
            bool fromHijri = hijri ?? y < 1700;
            Add(list, fromHijri, day, month, y, sep, yearFirst);
            return list;
        }

        private static void Add(List<Option> list, bool fromHijri, int d, int m, int? y, string sep, bool yearFirst)
        {
            if (m is < 1 or > 12 || d is < 1 or > 31) return;
            DateTime date;
            try
            {
                if (fromHijri)
                {
                    int year = y ?? Um.GetYear(DateTime.Today);
                    if (d > Um.GetDaysInMonth(year, m)) return;
                    date = Um.ToDateTime(year, m, d, 0, 0, 0, 0);
                }
                else
                {
                    int year = y ?? DateTime.Today.Year;
                    if (d > DateTime.DaysInMonth(year, m)) return;
                    date = new DateTime(year, m, d);
                    if (date < Um.MinSupportedDateTime || date > Um.MaxSupportedDateTime) return;
                }
            }
            catch (ArgumentOutOfRangeException) { return; }

            System.Globalization.Calendar to = fromHijri ? new GregorianCalendar() : Um;
            int td = to.GetDayOfMonth(date), tm = to.GetMonth(date), ty = to.GetYear(date);
            string copy = y == null ? $"{td}{sep}{tm}"
                : yearFirst ? $"{ty}{sep}{tm:00}{sep}{td:00}" : $"{td}{sep}{tm}{sep}{ty}";
            list.Add(new Option(fromHijri, CalText.Date(date, hijri: !fromHijri, indic: false, weekday: true), copy));
        }

        // ---- The box ------------------------------------------------------------------------------------------

        private static void CloseBox()
        {
            _box?.CloseIt();
            _box = null;
        }

        /// <summary>The glass box with the converted date (one row, or two when the calendar isn't known).</summary>
        private sealed class DateBox : Window
        {
            private readonly Grid _host = new();
            private readonly Border _card = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(6), BorderThickness = new Thickness(1) };
            private readonly SolidColorBrush _ink = new(Colors.White), _muted = new(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
            private readonly SolidColorBrush _hover = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            private readonly List<(Border Row, Option Option, TextBlock Sub)> _rows = new();
            private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(60) };
            private readonly long _openedAt = Environment.TickCount64;
            private LiquidGlass? _glass;
            private double _scale = 1;
            private bool _closed, _done;

            public DateBox(string found, List<Option> options)
            {
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                SizeToContent = SizeToContent.WidthAndHeight;
                FlowDirection = Lang.Flow;
                FontFamily = Widgets.Font();
                TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

                var stack = new StackPanel();
                stack.Children.Add(new TextBlock
                {
                    Text = found, FontSize = 11, Foreground = _muted, Margin = new Thickness(10, 2, 10, 4),
                    FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = Lang.English ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                });
                foreach (var o in options)
                {
                    var title = new TextBlock { Text = Lang.T(o.FromHijri ? "من هجري لميلادي" : "من ميلادي لهجري"), FontSize = 11.5, Foreground = _muted };
                    var sub = new TextBlock { Text = o.Result, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _ink, Margin = new Thickness(0, 1, 0, 0) };
                    var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    text.Children.Add(title);
                    text.Children.Add(sub);
                    var glyph = new TextBlock
                    {
                        Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                        Foreground = _ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
                    };
                    var line = new StackPanel { Orientation = Orientation.Horizontal };
                    line.Children.Add(glyph);
                    line.Children.Add(text);
                    var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 14, 7), Background = Brushes.Transparent, Child = line };
                    row.MouseEnter += (_, _) => row.Background = _hover;
                    row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(row, o, sub); };
                    row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                    stack.Children.Add(row);
                    _rows.Add((row, o, sub));
                }
                _card.Child = stack;
                _host.Children.Add(_card);
                Content = _host;

                var hwnd = new WindowInteropHelper(this).EnsureHandle();
                long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
                SetWindowLongPtr(hwnd, -20, (IntPtr)(ex | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */));
                var src = HwndSource.FromHwnd(hwnd);
                src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == 0x21 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; }
                    return IntPtr.Zero;
                });
                _scale = src.CompositionTarget.TransformToDevice.M11;

                var back = Widgets.BackColor();
                _card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
                _card.Background = back is { } b
                    ? new SolidColorBrush(Color.FromArgb(0xF0, b.Color.R, b.Color.G, b.Color.B))
                    : new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x1F, 0x22));
                SetInk(back is { } lb && Widgets.Lightness(lb.Color) > 0.6);
                _watch.Tick += (_, _) => Watch();
            }

            private void SetInk(bool lightBehind)
            {
                var c = lightBehind ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);
                _ink.Color = c;
                _muted.Color = Color.FromArgb(0xB0, c.R, c.G, c.B);
                _hover.Color = lightBehind ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
            }

            /// <summary>Just under the mouse (above it near the bottom of the screen).</summary>
            public void ShowNear(int x, int y)
            {
                Show();
                UpdateLayout();
                double w = ActualWidth * _scale, h = ActualHeight * _scale;
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y)).WorkingArea;
                double gap = 18 * _scale;
                double px = x - w / 2;
                double py = y + gap + h <= screen.Bottom ? y + gap : y - h - gap;
                px = Math.Clamp(px, screen.Left, Math.Max(screen.Left, screen.Right - w));
                py = Math.Clamp(py, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
                Left = px / _scale;
                Top = py / _scale;
                UpdateLayout();
                StartGlass();
                _watch.Start();
            }

            private void StartGlass()
            {
                if (_closed || !GlassSettings.Widgets.On) return;
                try
                {
                    var glass = new LiquidGlass(this, _host, _card, new Thickness(0), 12, GlassSettings.Widgets, tint: Widgets.BackColor(), live: true);
                    if (!glass.Available) return;
                    _glass = glass;
                    glass.LightBehindChanged += light => SetInk(light);
                    glass.Start();
                }
                catch (Exception ex) { CrashLog.Write("date convert glass", ex); }
            }

            /// <summary>Esc, a click outside it, or half a minute untouched closes it.</summary>
            private void Watch()
            {
                if (_closed) return;
                bool esc = (GetAsyncKeyState(0x1B) & 0x8000) != 0;
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
                if (esc || (down && !IsMouseOver && !_done) || (!_done && Environment.TickCount64 - _openedAt > 30000)) CloseIt();
            }

            /// <summary>A click on a row copies that date.</summary>
            private async void Pick(Border row, Option option, TextBlock sub)
            {
                if (_closed || _done) return;
                _done = true;
                row.Background = _hover;
                bool ok = await TextGrabber.CopyTextAsync(option.Copy);
                sub.Text = ok ? Lang.F("انسخ: {0}", option.Copy) : Lang.T("ما قدرت أنسخ النص");
                await Task.Delay(1100);
                CloseIt();
            }

            public void CloseIt()
            {
                if (_closed) return;
                _closed = true;
                _watch.Stop();
                _glass?.Dispose();
                _glass = null;
                try { Close(); } catch { }
            }
        }

        // ---- Win32 ----------------------------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    }
}
