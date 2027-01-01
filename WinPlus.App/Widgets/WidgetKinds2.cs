using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WinPlus
{
    // ==== Shared bits =========================================================================================

    internal static class WidgetBits
    {
        public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        /// <summary>A program's, file's or folder's icon (a shortcut shows its target's: asking Windows for a
        /// shortcut's own icon makes it look for a missing target, and the UI waits).</summary>
        public static ImageSource? IconOf(string path)
        {
            try
            {
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var (target, _) = ShortcutInfo.Read(path);
                    if (target.Length > 0 && (File.Exists(target) || Directory.Exists(target))) path = target;
                    else return null;
                }
                if (!File.Exists(path) && !Directory.Exists(path)) return null;
                var info = new SHFILEINFO();
                if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /* SHGFI_ICON */) == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
                try
                {
                    var img = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    img.Freeze();
                    return img;
                }
                finally { DestroyIcon(info.hIcon); }
            }
            catch { return null; }
        }

        public static string NameOf(string path)
        {
            if (Directory.Exists(path)) return new DirectoryInfo(path).Name is { Length: > 0 } n ? n : path;
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                try { var d = FileVersionInfo.GetVersionInfo(path).FileDescription; if (!string.IsNullOrWhiteSpace(d)) return d!; } catch { }
            }
            return System.IO.Path.GetFileNameWithoutExtension(path);
        }

        /// <summary>The path a shortcut opens (itself when it isn't one, null when its target is gone).</summary>
        public static string? Target(string path)
        {
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            try { var (target, _) = ShortcutInfo.Read(path); return target.Length > 0 && (File.Exists(target) || Directory.Exists(target)) ? target : null; }
            catch { return null; }
        }

        private static readonly Dictionary<string, ImageSource?> SmallIcons = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Puts a sharp icon in an image: Windows' 32 px one at once, then the 64 px one drawn by the Start menu's
        /// icon helper (another process, kept on disk) once it's ready. The 32 px one alone looked blurry bigger.
        /// </summary>
        public static void SharpIcon(Image img, string path)
        {
            bool got = false;
            if (Target(path) is string target)
                StartMenu.Icon(target, sharp => { if (sharp != null) { got = true; img.Source = sharp; } });   // at once when it's already drawn
            if (got) return;
            if (!SmallIcons.TryGetValue(path, out var small)) SmallIcons[path] = small = IconOf(path);
            if (img.Source == null) img.Source = small;
        }

        /// <summary>A flat round button with a glyph (a click that isn't the end of a drag runs it).</summary>
        public static Border Button(string glyph, double size, Brush fg, Action click, Func<bool> dragging)
        {
            var b = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size * 0.45, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (_, e) => { if (!dragging()) { e.Handled = true; click(); } };
            return b;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    }

    // ==== App volumes ===========================================================================================

    /// <summary>
    /// A slider for the whole PC's volume on top, and under it one for every app that has sound (as in Windows'
    /// mixer: playing ones first). A click on an icon mutes. Windows tells when an app starts or stops, or a
    /// volume changes; the sliders follow in place (one being dragged is left alone), nothing is on a timer.
    /// </summary>
    internal sealed class VolumeWidget : WidgetWindow, IAudioSessionEventsHandler
    {
        private MMDeviceEnumerator? _enumerator;
        private MMDevice? _device;
        private readonly HashSet<string> _watched = new();
        private bool _refreshQueued;

        private sealed class Row
        {
            public PillSlider Slider = null!;
            public FrameworkElement Icon = null!;
            public TextBlock? Percent, Muted;
            public List<AudioSessionControl> Sessions = new();
        }
        private Row? _master;
        private readonly Dictionary<string, Row> _rows = new();
        private List<string> _shown = new();
        private int _maxApps;
        // The apps last read. Making the widget again for a new size uses these: reading the sessions, the
        // programs' names and icons each time was the stutter while it was being resized.
        private List<(string key, string? path, string name, List<AudioSessionControl> sessions)>? _apps;
        private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

        // The sound itself, moving in the sliders. Windows gives how loud it is only when asked (no notice), so it's
        // asked about 25 times a second: as often as the eye follows it, and only while the widget shows.
        private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(40) };

        private static double Decay(double shown, double peak) => Math.Max(peak, shown * 0.82);   // falls back smoothly

        private void Meter()
        {
            if (_device == null || !IsVisible) return;
            try
            {
                if (_master != null) _master.Slider.Level = Decay(_master.Slider.Level, _device.AudioMeterInformation.MasterPeakValue);
                foreach (var r in _rows.Values)
                {
                    double peak = 0;
                    foreach (var s in r.Sessions) { try { peak = Math.Max(peak, s.AudioMeterInformation.MasterPeakValue); } catch { } }
                    r.Slider.Level = Decay(r.Slider.Level, peak);
                }
            }
            catch { }
        }

        public VolumeWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _meter.Tick += (_, _) => Meter();
            _meter.Start();
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _device.AudioEndpointVolume.OnVolumeNotification += _ => QueueRefresh();
                _device.AudioSessionManager.OnSessionCreated += (_, _) => QueueRefresh();
            }
            catch (Exception ex) { CrashLog.Write("volume widget", ex); }
        }

        // Windows tells from its own threads: handled once, on the UI thread.
        private void QueueRefresh()
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { _refreshQueued = false; Update(); }));
        }

        /// <summary>The same apps as shown: their sliders and icons follow. Others: made again.</summary>
        private void Update()
        {
            if (_device == null) return;
            // Being moved or resized: it's made again when let go (with a fresh read then).
            if (IsDragging) { _apps = null; return; }
            var watch = Stopwatch.StartNew();
            List<(string key, string? path, string name, List<AudioSessionControl> sessions)> apps;
            try { apps = _apps = Apps(); } catch (Exception ex) { CrashLog.Write("volume widget", ex); return; }
            var keys = apps.Take(_maxApps).Select(a => a.key).ToList();
            if (watch.ElapsedMilliseconds >= 15) TaskbarDiag.Log($"volume widget: reading the apps took {watch.ElapsedMilliseconds} ms");
            if (_master == null || !keys.SequenceEqual(_shown)) { TaskbarDiag.Log("volume widget: apps changed, made again"); Relayout(force: true); return; }
            ShowMaster();
            foreach (var a in apps.Take(_maxApps)) { var r = _rows[a.key]; r.Sessions = a.sessions; ShowApp(r); }
        }

        private List<(string key, string? path, string name, List<AudioSessionControl> sessions)> Apps()
        {
            var apps = new Dictionary<string, (string? path, string name, bool active, List<AudioSessionControl> list)>();
            if (_device == null) return new();
            var manager = _device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s.IsSystemSoundsSession) continue;
                uint pid = s.GetProcessID;
                if (pid == 0) continue;
                string id = s.GetSessionInstanceIdentifier;
                if (_watched.Add(id)) { try { s.RegisterEventClient(this); } catch { } }
                if (s.State == AudioSessionState.AudioSessionStateExpired) continue;
                string? path = null;
                Process proc;
                try { proc = Process.GetProcessById((int)pid); } catch { continue; }   // gone
                using (proc) { try { path = proc.MainModule?.FileName; } catch { } }   // not ours to read (run as admin)
                string key = path ?? "pid:" + pid;
                bool active = s.State == AudioSessionState.AudioSessionStateActive;
                if (!apps.TryGetValue(key, out var app))
                {
                    string name = "";
                    if (path != null && !NameCache.TryGetValue(path, out name!)) NameCache[path] = name = WidgetBits.NameOf(path);
                    app = (path, name, false, new List<AudioSessionControl>());
                }
                app.list.Add(s);
                apps[key] = (app.path, app.name, app.active || active, app.list);
            }
            return apps.OrderByDescending(a => a.Value.active).ThenBy(a => a.Value.name, StringComparer.CurrentCultureIgnoreCase)
                       .Select(a => (a.Key, a.Value.path, a.Value.name, a.Value.list)).ToList();
        }

        protected override FrameworkElement Build(int w, int h)
        {
            var size = Dip(w, h);
            // Small rows, from the top down; a bigger widget shows more of them (not bigger ones).
            double pad = 12, rowH = 28, icon = 18, font = 11.5;
            bool percent = w >= 3;
            _rows.Clear(); _shown = new(); _master = null;
            var stack = new StackPanel { Margin = new Thickness(pad, pad - 4, pad, pad - 4), VerticalAlignment = VerticalAlignment.Top };
            if (_device == null)
            {
                stack.Children.Add(new TextBlock { Text = Lang.T("ما فيه سماعات شغّالة"), Foreground = TextSoft, FontSize = font, TextWrapping = TextWrapping.Wrap });
                return stack;
            }
            var master = _device.AudioEndpointVolume;
            var masterRow = MakeRow(stack, rowH, icon, font, percent, null, isMaster: true);
            _master = masterRow;
            masterRow.Slider.Moved += () => { try { master.MasterVolumeLevelScalar = (float)(masterRow.Slider.Value / 100); if (master.Mute) master.Mute = false; } catch { } ShowMaster(); };
            ShowMaster();

            var apps = _apps ??= Apps();
            _maxApps = Math.Max(0, (int)Math.Floor((size.Height - 2 * pad + 8 - 5) / rowH) - 1);
            stack.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 2, 0, 2) });
            if (apps.Count == 0 || _maxApps == 0)
            {
                if (_maxApps > 0) stack.Children.Add(new TextBlock { Text = Lang.T("ما فيه برنامج يشغّل صوت"), Foreground = TextSoft, FontSize = font, Margin = new Thickness(0, 6, 0, 0) });
                return stack;
            }
            foreach (var (key, path, name, sessions) in apps.Take(_maxApps))
            {
                var row = MakeRow(stack, rowH, icon, font, percent, path, isMaster: false, name);
                row.Sessions = sessions;
                row.Slider.Moved += () =>
                {
                    float v = (float)(row.Slider.Value / 100);
                    foreach (var s in row.Sessions) { try { s.SimpleAudioVolume.Volume = v; if (s.SimpleAudioVolume.Mute) s.SimpleAudioVolume.Mute = false; } catch { } }
                    ShowApp(row);
                };
                _rows[key] = row;
                _shown.Add(key);
                ShowApp(row);
            }
            return stack;
        }

        private Row MakeRow(Panel into, double rowH, double icon, double font, bool percent, string? path, bool isMaster, string name = "")
        {
            var row = new Row();
            var dock = new DockPanel { Height = rowH };
            var pic = new Grid { Width = icon, Height = icon, Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = isMaster ? null : name };
            if (isMaster)
                pic.Children.Add(new TextBlock { Text = "\uE767", FontFamily = WidgetBits.Icons, FontSize = icon * 0.62, Foreground = TextMain, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else
            {
                var img = new Image { Stretch = Stretch.Uniform };
                if (path != null) WidgetBits.SharpIcon(img, path);
                pic.Children.Add(img);
                if (path == null) pic.Children.Add(new TextBlock { Text = "\uE8D6", FontFamily = WidgetBits.Icons, FontSize = icon * 0.55, Foreground = TextSoft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            row.Muted = new TextBlock { Text = "\uE74F", FontFamily = WidgetBits.Icons, FontSize = icon * 0.42, Foreground = TextMain, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
            pic.Children.Add(row.Muted);
            pic.MouseLeftButtonUp += (_, e) =>
            {
                if (IsDragging) return;
                e.Handled = true;
                try
                {
                    if (isMaster) { var m = _device!.AudioEndpointVolume; m.Mute = !m.Mute; ShowMaster(); }
                    else
                    {
                        bool muted = row.Sessions.All(s => { try { return s.SimpleAudioVolume.Mute; } catch { return false; } });
                        foreach (var s in row.Sessions) { try { s.SimpleAudioVolume.Mute = !muted; } catch { } }
                        ShowApp(row);
                    }
                }
                catch { }
            };
            row.Icon = pic;
            DockPanel.SetDock(pic, Dock.Left);
            dock.Children.Add(pic);
            if (percent)
            {
                row.Percent = new TextBlock { Foreground = TextSoft, FontSize = font, Width = font * 2.6, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(row.Percent, Dock.Right);
                dock.Children.Add(row.Percent);
            }
            row.Slider = NoDrag(new PillSlider(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Brushes.White, Brushes.White) { VerticalAlignment = VerticalAlignment.Center, ThumbRadius = 6.5, Height = 18 });
            dock.Children.Add(row.Slider);
            into.Children.Add(dock);
            return row;
        }

        private void ShowMaster()
        {
            if (_master == null || _device == null) return;
            try
            {
                var m = _device.AudioEndpointVolume;
                double v = Math.Round(m.MasterVolumeLevelScalar * 100);
                if (!_master.Slider.Dragging) _master.Slider.Value = v;
                if (_master.Percent != null) _master.Percent.Text = v + "%";
                if (_master.Icon is Grid g && g.Children[0] is TextBlock t) t.Text = m.Mute ? "\uE74F" : v == 0 ? "\uE992" : v < 34 ? "\uE993" : v < 67 ? "\uE994" : "\uE995";
                _master.Slider.Opacity = m.Mute ? 0.45 : 1;
            }
            catch { }
        }

        private static void ShowApp(Row row)
        {
            double v = 0; bool muted = true;
            foreach (var s in row.Sessions)
            {
                try { v = Math.Max(v, s.SimpleAudioVolume.Volume * 100); muted &= s.SimpleAudioVolume.Mute; } catch { }
            }
            v = Math.Round(v);
            if (!row.Slider.Dragging) row.Slider.Value = v;
            if (row.Percent != null) row.Percent.Text = v + "%";
            if (row.Muted != null) row.Muted.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
            row.Icon.Opacity = muted ? 0.4 : 1;
            row.Slider.Opacity = muted ? 0.45 : 1;
        }

        // Windows tells (from its threads) when an app's sound changes.
        void IAudioSessionEventsHandler.OnVolumeChanged(float volume, bool isMuted) => QueueRefresh();
        void IAudioSessionEventsHandler.OnDisplayNameChanged(string displayName) { }
        void IAudioSessionEventsHandler.OnIconPathChanged(string iconPath) { }
        void IAudioSessionEventsHandler.OnChannelVolumeChanged(uint channelCount, IntPtr newVolumes, uint channelIndex) { }
        void IAudioSessionEventsHandler.OnGroupingParamChanged(ref Guid groupingId) { }
        void IAudioSessionEventsHandler.OnStateChanged(AudioSessionState state) => QueueRefresh();
        void IAudioSessionEventsHandler.OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) => QueueRefresh();

        protected override void OnClosedWidget()
        {
            _meter.Stop();
            try { _device?.Dispose(); _enumerator?.Dispose(); } catch { }
            _device = null;
        }
    }

    // ==== Prayer times (Umm al-Qura) =========================================================================================

    /// <summary>
    /// The prayer times of a city by Umm al-Qura: Fajr at the sun 18.5° under the horizon, Asr at a shadow as
    /// long as the thing (plus its noon shadow), Isha 90 minutes after Maghrib (120 in Ramadan). The next prayer
    /// and how long until it. Right-click for the city. Worked out here, no internet needed.
    /// </summary>
    internal sealed class PrayerWidget : WidgetWindow
    {
        internal sealed record City(string Name, double Lat, double Lng, double Utc);

        internal static readonly City[] Cities =
        {
            new("الرياض", 24.7136, 46.6753, 3), new("جدة", 21.4858, 39.1925, 3), new("مكة المكرمة", 21.3891, 39.8579, 3),
            new("المدينة المنورة", 24.5247, 39.5692, 3), new("الدمام", 26.4207, 50.0888, 3), new("الخبر", 26.2172, 50.1971, 3),
            new("الأحساء", 25.3833, 49.5833, 3), new("الطائف", 21.2703, 40.4158, 3), new("تبوك", 28.3838, 36.5550, 3),
            new("أبها", 18.2164, 42.5053, 3), new("حائل", 27.5114, 41.7208, 3), new("بريدة", 26.3260, 43.9750, 3),
            new("جازان", 16.8892, 42.5511, 3), new("نجران", 17.5656, 44.2289, 3), new("ينبع", 24.0890, 38.0637, 3),
            new("الكويت", 29.3759, 47.9774, 3), new("الدوحة", 25.2854, 51.5310, 3), new("المنامة", 26.2285, 50.5860, 3),
            new("دبي", 25.2048, 55.2708, 4), new("أبوظبي", 24.4539, 54.3773, 4), new("الشارقة", 25.3463, 55.4209, 4), new("مسقط", 23.5880, 58.3829, 4),
        };
        internal static readonly string[] Names = { "الفجر", "الشروق", "الظهر", "العصر", "المغرب", "العشاء" };

        private readonly DispatcherTimer _second = new();
        private TextBlock? _count;
        private DateTime _nextAt;

        public PrayerWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            // The countdown shows seconds (as Tawakkalna's), so it ticks once a second, on the second; only
            // its text changes. When it reaches the prayer, the widget is made again for the next one.
            _second.Tick += (_, _) => { Tick(); ArmSecond(); };
            ArmSecond();
        }

        private void ArmSecond()
        {
            _second.Stop();
            _second.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 15);
            _second.Start();
        }

        private void Tick()
        {
            var left = _nextAt - CityNow(Place);
            if (left <= TimeSpan.Zero || _count == null) { Relayout(force: true); return; }
            _count.Text = Countdown(left);
        }

        internal static string Countdown(TimeSpan left)
        {
            int s = (int)Math.Ceiling(left.TotalSeconds);
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
        }

        private City Place => Cities.FirstOrDefault(c => c.Name == Data.Get("city")) ?? Cities[0];

        internal static readonly int[] Five = { 0, 2, 3, 4, 5 };   // the prayers (sunrise isn't one)

        /// <summary>
        /// As Tawakkalna's widget, top to bottom: the next prayer's sign, "Asr prayer in", the time left (big,
        /// with seconds), and the city on a dark pill. Scaled to the widget's size.
        /// </summary>
        protected override FrameworkElement Build(int w, int h)
        {
            var city = Place;
            var now = CityNow(city);
            var times = Times(city, now.Date);
            int next = Five.FirstOrDefault(i => times[i] > now, -1);
            _nextAt = next >= 0 ? times[next] : Times(city, now.Date.AddDays(1))[0];
            if (next < 0) next = 0;

            var size = Dip(w, h);
            double W = size.Width - 2, H = size.Height - 2;
            if (w <= 2 && h <= 2) return Countdown(city, next, now, Math.Min(W, H * 1.05));

            // Bigger: the countdown as in the small one, and next to it (wide), under it (tall) or under it in a
            // row (square) the day's times, the dates, and the next prayer marked.
            if (W >= H * 1.35)
            {
                double side = Math.Min(H * 1.05, W * 0.48);
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(Countdown(city, next, now, side));
                var list = DayList(times, next, now, W - side, H);
                Grid.SetColumn(list, 1);
                g.Children.Add(list);
                return g;
            }
            if (H >= W * 1.35)
            {
                double top = Math.Min(W * 1.0, H * 0.5);
                var g = new Grid();
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(top) });
                g.RowDefinitions.Add(new RowDefinition());
                g.Children.Add(Countdown(city, next, now, Math.Min(W, top * 1.05)));
                var list = DayList(times, next, now, W, H - top);
                Grid.SetRow(list, 1);
                g.Children.Add(list);
                return g;
            }
            {
                // Square: the dates on top, the countdown, the five in a row at the bottom.
                double fs = Math.Clamp(Math.Min(W, H) / 22, 10, 18);
                var g = new Grid { Margin = new Thickness(fs * 0.9) };
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition());
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.Children.Add(Dates(now.Date, fs));
                var mid = Countdown(city, next, now, Math.Min(W, H) * 0.66);
                Grid.SetRow(mid, 1);
                g.Children.Add(mid);
                var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, Rows = 1 };
                foreach (int i in Five)
                {
                    bool on = i == next;
                    var cell = new Border { CornerRadius = new CornerRadius(fs * 0.7), Background = on ? AccentSoft : new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(0, fs * 0.35, 0, fs * 0.4) };
                    var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    st.Children.Add(new Viewbox { Width = fs * 1.3, Height = fs * 1.3, Child = Sign(i), Margin = new Thickness(0, 0, 0, 3) });
                    st.Children.Add(new TextBlock { Text = Lang.T(Names[i]), FontSize = fs * 0.9, Foreground = TextMain, FontWeight = on ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                    st.Children.Add(new TextBlock { Text = ShortClock(times[i]), FontSize = fs * 0.9, Foreground = on ? TextMain : TextSoft, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center });
                    cell.Child = st;
                    row.Children.Add(cell);
                }
                Grid.SetRow(row, 2);
                g.Children.Add(row);
                return g;
            }
        }

        /// <summary>The Hijri date, and the Gregorian one with the weekday.</summary>
        private static FrameworkElement Dates(DateTime day, double fs)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, fs * 0.3) };
            var greg = new TextBlock { Text = CalText.Date(day, hijri: false, indic: false), Foreground = TextSoft, FontSize = fs * 0.85, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(greg, Dock.Right);
            d.Children.Add(greg);
            d.Children.Add(new TextBlock { Text = CalText.Weekday(day.DayOfWeek) + " · " + CalText.Date(day, hijri: true, indic: false), Foreground = TextMain, FontSize = fs * 0.9, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            return d;
        }

        /// <summary>The dates, then the day's six times (sunrise softer), the next prayer on the accent, past ones dim.</summary>
        private static FrameworkElement DayList(DateTime[] times, int next, DateTime now, double width, double height)
        {
            double pad = Math.Clamp(Math.Min(width, height) * 0.07, 8, 16);
            double rowH = Math.Clamp((height - 2 * pad) / 7.3, 16, 40), fs = Math.Clamp(rowH * 0.48, 9.5, 17);
            var stack = new StackPanel { Margin = new Thickness(pad * 0.6, pad, pad, pad), VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(Dates(now.Date, fs));
            for (int i = 0; i < 6; i++)
            {
                bool on = i == next, past = times[i] <= now && !on;
                var r = new Border { Height = rowH, CornerRadius = new CornerRadius(rowH / 2), Background = on ? AccentSoft : Brushes.Transparent, Padding = new Thickness(rowH * 0.35, 0, rowH * 0.35, 0) };
                var d = new DockPanel();
                var fg = on ? TextMain : past || i == 1 ? TextSoft : TextMain;
                var t = new TextBlock { Text = ShortClock(times[i]) + (times[i].Hour < 12 ? Lang.T(" ص") : Lang.T(" م")), FontSize = fs, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal };
                DockPanel.SetDock(t, Dock.Right);
                d.Children.Add(t);
                var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                name.Children.Add(new Viewbox { Width = fs * 1.1, Height = fs * 1.1, Child = Sign(i == 1 ? 4 : i), Margin = new Thickness(0, 0, fs * 0.45, 0), Opacity = fg == TextSoft ? 0.6 : 1 });
                name.Children.Add(new TextBlock { Text = Lang.T(Names[i]), FontSize = fs, Foreground = fg, FontWeight = on ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
                d.Children.Add(name);
                r.Child = d;
                stack.Children.Add(r);
            }
            return stack;
        }

        /// <summary>The countdown as in Tawakkalna's widget, sized to b (DIP).</summary>
        private FrameworkElement Countdown(City city, int next, DateTime now, double b)
        {
            var root = new DockPanel { Margin = new Thickness(b * 0.07, b * 0.09, b * 0.07, b * 0.08) };

            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), CornerRadius = new CornerRadius(b * 0.06),
                Padding = new Thickness(b * 0.05, b * 0.008, b * 0.05, b * 0.012), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock { Text = city.Name, Foreground = TextMain, FontSize = b * 0.075, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            DockPanel.SetDock(pill, Dock.Bottom);
            root.Children.Add(pill);

            var icon = new Viewbox { Width = b * 0.22, Height = b * 0.22, Child = Sign(next), HorizontalAlignment = HorizontalAlignment.Center };
            DockPanel.SetDock(icon, Dock.Top);
            root.Children.Add(icon);

            var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            middle.Children.Add(new TextBlock { Text = Lang.F("صلاة {0} بعد", Lang.T(Names[next])), Foreground = TextMain, FontSize = b * 0.085, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var left = _nextAt - now;
            _count = new TextBlock
            {
                Text = Countdown(left), Foreground = TextMain, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = b * (left.TotalHours >= 1 ? 0.19 : 0.23), FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, -b * 0.02, 0, 0),
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(_count, FontNumeralAlignment.Tabular);   // the digits don't shift each second
            middle.Children.Add(_count);
            root.Children.Add(middle);
            return root;
        }

        private static string ShortClock(DateTime t) => t.ToString("h:mm", CultureInfo.InvariantCulture);

        /// <summary>The prayer's sign, drawn (24×24, white): a crescent and star, the sun, sun behind a cloud, setting sun, crescent.</summary>
        internal static UIElement Sign(int prayer)
        {
            var c = new Canvas { Width = 24, Height = 24 };
            var white = Brushes.White;
            System.Windows.Shapes.Path P(string data, bool fill, double stroke = 1.6) => new()
            {
                Data = Geometry.Parse(data), Fill = fill ? white : null, Stroke = white, StrokeThickness = stroke,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            };
            void Rays(double cx, double cy, double r1, double r2, int from, int to)
            {
                var sb = new System.Text.StringBuilder();
                for (int a = from; a <= to; a += 45)
                {
                    double rad = a * Math.PI / 180;
                    sb.Append(FormattableString.Invariant($"M{cx + r1 * Math.Cos(rad):0.##},{cy - r1 * Math.Sin(rad):0.##} L{cx + r2 * Math.Cos(rad):0.##},{cy - r2 * Math.Sin(rad):0.##} "));
                }
                c.Children.Add(P(sb.ToString(), false));
            }
            const string Cloud = "M6.5,20.5 H16.5 A3.6,3.6 0 0 0 16.9,13.3 A5.2,5.2 0 0 0 7,14.6 A3,3 0 0 0 6.5,20.5 Z";
            switch (prayer)
            {
                case 0:   // Fajr: a crescent and a star
                    c.Children.Add(P("M14,3.5 A8.5,8.5 0 1 0 20.5,17 A7,7 0 1 1 14,3.5 Z", true, 1.2));
                    c.Children.Add(P("M19,3 L19.6,4.6 L21.2,5.2 L19.6,5.8 L19,7.4 L18.4,5.8 L16.8,5.2 L18.4,4.6 Z", true, 0.6));
                    break;
                case 2:   // Dhuhr: the sun
                    c.Children.Add(P("M12,7.5 A4.5,4.5 0 1 1 11.99,7.5 Z", true));
                    Rays(12, 12, 6.8, 9.5, 0, 315);
                    break;
                case 3:   // Asr: the sun behind a cloud (as in Tawakkalna's)
                    c.Children.Add(P("M15,5.8 A3.6,3.6 0 1 1 14.99,5.8 Z", false));
                    Rays(15, 9.4, 5.4, 7.4, 0, 180);
                    c.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(Cloud), Fill = white, Stroke = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)), StrokeThickness = 1.4 });
                    break;
                case 4:   // Maghrib: the sun going down behind the horizon
                    c.Children.Add(P("M6.5,17 A5.5,5.5 0 0 1 17.5,17 Z", true));
                    Rays(12, 17, 7.6, 10, 45, 135);
                    c.Children.Add(P("M2.5,17 H21.5 M7,20.5 H17", false));
                    break;
                default:  // Isha: a crescent
                    c.Children.Add(P("M14,3.5 A8.5,8.5 0 1 0 20.5,17 A7,7 0 1 1 14,3.5 Z", true, 1.2));
                    break;
            }
            return c;
        }

        private static string Clock(DateTime t) => t.ToString("h:mm", CultureInfo.InvariantCulture) + (t.Hour < 12 ? Lang.T(" ص") : Lang.T(" م"));

        /// <summary>The time now in the city (its own clock, when your PC is set to another zone).</summary>
        internal static DateTime CityNow(City c) => DateTime.UtcNow.AddHours(c.Utc);

        /// <summary>Fajr, sunrise, Dhuhr, Asr, Maghrib, Isha on a day, in the city's own time.</summary>
        internal static DateTime[] Times(City c, DateTime day)
        {
            double jd = day.ToOADate() + 2415018.5;   // Julian day at 0:00 UTC
            double d = jd - 2451545.0 + 0.5 - c.Lng / 360.0;   // around the city's noon
            double g = Rad(357.529 + 0.98560028 * d);
            double qq = 280.459 + 0.98564736 * d;
            double l = Rad(qq + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2 * g));
            double e = Rad(23.439 - 0.00000036 * d);
            double ra = Deg(Math.Atan2(Math.Cos(e) * Math.Sin(l), Math.Cos(l))) / 15.0;
            double decl = Math.Asin(Math.Sin(e) * Math.Sin(l));
            double eqt = qq / 15.0 - Fix(ra, 24);
            eqt = eqt - 24 * Math.Round(eqt / 24);
            double noon = 12 + c.Utc - c.Lng / 15.0 - eqt;
            double lat = Rad(c.Lat);
            double T(double angle) => Deg(Math.Acos(Math.Clamp((-Math.Sin(Rad(angle)) - Math.Sin(decl) * Math.Sin(lat)) / (Math.Cos(decl) * Math.Cos(lat)), -1, 1))) / 15.0;
            double asrAngle = -Deg(Math.Atan(1 / (1 + Math.Tan(Math.Abs(lat - decl)))));   // shadow = 1 × the thing
            double fajr = noon - T(18.5), sunrise = noon - T(0.833), asr = noon + T(asrAngle), maghrib = noon + T(0.833);
            bool ramadan = new UmAlQuraCalendar().GetMonth(day) == 9;
            double isha = maghrib + (ramadan ? 2.0 : 1.5);
            DateTime At(double hours) => day.AddMinutes(Math.Round(hours * 60));
            return new[] { At(fajr), At(sunrise), At(noon + 1.0 / 60), At(asr), At(maghrib), At(isha) };
        }

        private static double Rad(double deg) => deg * Math.PI / 180;
        private static double Deg(double rad) => rad * 180 / Math.PI;
        private static double Fix(double a, double b) { a -= b * Math.Floor(a / b); return a < 0 ? a + b : a; }

        protected override void AddMenuItems(ContextMenu menu)
        {
            var city = new MenuItem { Header = Lang.T("المدينة") };
            foreach (var c in Cities) { string name = c.Name; city.Items.Add(Item(name, () => { Data.Set("city", name); Changed(); }, check: Place.Name == name)); }
            menu.Items.Add(city);
        }

        protected override void OnClosedWidget() => _second.Stop();
    }

    // ==== Now playing ==========================================================================================

    /// <summary>
    /// What's playing in any app (Spotify, YouTube in a browser…): title, artist, picture, playing or not, and
    /// previous / play-pause / next. Windows tells when it changes; <see cref="Changed"/> comes on the UI thread.
    /// Used by the now-playing widget and the now-playing taskbar.
    /// </summary>
    internal sealed class MediaNow : IDisposable
    {
        private readonly Dispatcher _ui;
        private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _manager;
        private Windows.Media.Control.GlobalSystemMediaTransportControlsSession? _session;
        private bool _queued, _rebind, _gone;

        public string Title { get; private set; } = "";
        public string Artist { get; private set; } = "";
        /// <summary>The app playing it (Windows' id for it: "Spotify.exe", "Chrome", a Store app's id…).</summary>
        public string App => _session?.SourceAppUserModelId ?? "";
        public bool Playing { get; private set; }
        public ImageSource? Cover { get; private set; }
        /// <summary>Shuffle on / off (null: the app has none), and repeat: 0 none, 1 the track, 2 the list (null: none).</summary>
        public bool? Shuffle { get; private set; }
        public int? Repeat { get; private set; }
        /// <summary>Where it is and how long it is (zero when the app doesn't tell), as of <see cref="PositionAt"/>.</summary>
        public TimeSpan Position { get; private set; }
        public TimeSpan Length { get; private set; }
        public DateTime PositionAt { get; private set; }
        public bool CanSeek { get; private set; }
        public event Action? Changed;

        /// <summary>Where it is now (moving on from the last time the app told, while it plays).</summary>
        public TimeSpan PositionNow
        {
            get
            {
                var p = Position + (Playing ? DateTime.UtcNow - PositionAt : TimeSpan.Zero);
                return Length > TimeSpan.Zero && p > Length ? Length : p < TimeSpan.Zero ? TimeSpan.Zero : p;
            }
        }

        public MediaNow(Dispatcher ui)
        {
            _ui = ui;
            _ = Connect();
        }

        private async Task Connect()
        {
            try
            {
                _manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_gone) { _manager = null; return; }
                _manager.CurrentSessionChanged += OnSessionChanged;
                Queue(rebind: true);
            }
            catch (Exception ex) { CrashLog.Write("now playing", ex); }
        }

        private void OnSessionChanged(object? s, object? e) => Queue(rebind: true);
        private void OnMedia(object? s, object? e) => Queue();
        private void OnPlayback(object? s, object? e) => Queue();
        private void OnTimeline(object? s, object? e) => Queue();

        /// <summary>Windows tells from its threads: read again once, on the UI thread.</summary>
        private void Queue(bool rebind = false)
        {
            if (rebind) _rebind = true;
            if (_queued || _gone) return;
            _queued = true;
            _ui.BeginInvoke(DispatcherPriority.Background, new Action(async () => { _queued = false; await Read(); }));
        }

        private async Task Read()
        {
            if (_gone) return;
            try
            {
                if (_rebind && _manager != null)
                {
                    _rebind = false;
                    Unhook();
                    _session = _manager.GetCurrentSession();
                    if (_session != null)
                    {
                        _session.MediaPropertiesChanged += OnMedia;
                        _session.PlaybackInfoChanged += OnPlayback;
                        _session.TimelinePropertiesChanged += OnTimeline;
                    }
                }
                if (_session == null) { Title = ""; Artist = ""; Cover = null; Playing = false; }
                else
                {
                    var props = await _session.TryGetMediaPropertiesAsync();
                    Title = props?.Title ?? "";
                    Artist = props?.Artist ?? "";
                    // Not freed: Windows hands back the same playback-info object each time, and once freed
                    // the next read threw "disposed object" (seen in the crash log).
                    var info = _session.GetPlaybackInfo();
                    Playing = info?.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    try
                    {
                        Shuffle = info?.Controls?.IsShuffleEnabled == true ? info.IsShuffleActive ?? false : null;
                        Repeat = info?.Controls?.IsRepeatEnabled == true ? (int)(info.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None) : null;
                        CanSeek = info?.Controls?.IsPlaybackPositionEnabled == true;
                        var t = _session.GetTimelineProperties();
                        Length = t.EndTime - t.StartTime;
                        Position = t.Position - t.StartTime;
                        PositionAt = t.LastUpdatedTime.UtcDateTime;
                        if (PositionAt > DateTime.UtcNow || PositionAt.Year < 2000) PositionAt = DateTime.UtcNow;
                    }
                    catch { Length = Position = TimeSpan.Zero; PositionAt = DateTime.UtcNow; }
                    Cover = props?.Thumbnail != null ? await Picture(props.Thumbnail) : null;
                }
            }
            catch (Exception ex) { CrashLog.Write("now playing read", ex); }
            if (!_gone) Changed?.Invoke();
        }

        private static async Task<ImageSource?> Picture(Windows.Storage.Streams.IRandomAccessStreamReference reference)
        {
            try
            {
                using var stream = await reference.OpenReadAsync();
                using var net = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream);
                var copy = new MemoryStream();
                await net.CopyToAsync(copy);
                copy.Position = 0;
                var img = new BitmapImage();
                img.BeginInit();
                img.StreamSource = copy;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 600;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
        }

        public void Previous() => _ = _session?.TrySkipPreviousAsync();
        public void PlayPause() => _ = _session?.TryTogglePlayPauseAsync();
        public void Next() => _ = _session?.TrySkipNextAsync();
        public void Seek(TimeSpan to) => _ = _session?.TryChangePlaybackPositionAsync(to.Ticks);
        public void ToggleShuffle() { if (Shuffle is bool on) _ = _session?.TryChangeShuffleActiveAsync(!on); }
        /// <summary>None → the list → the track → none.</summary>
        public void NextRepeat()
        {
            if (Repeat is not int r) return;
            var next = r == 0 ? Windows.Media.MediaPlaybackAutoRepeatMode.List : r == 2 ? Windows.Media.MediaPlaybackAutoRepeatMode.Track : Windows.Media.MediaPlaybackAutoRepeatMode.None;
            _ = _session?.TryChangeAutoRepeatModeAsync(next);
        }

        private void Unhook()
        {
            if (_session == null) return;
            _session.MediaPropertiesChanged -= OnMedia;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
            _session = null;
        }

        public void Dispose()
        {
            _gone = true;
            Unhook();
            if (_manager != null) _manager.CurrentSessionChanged -= OnSessionChanged;
            _manager = null;
        }
    }

    /// <summary>What's playing in any app with its picture, and play / next / previous.</summary>
    internal sealed class NowPlayingWidget : WidgetWindow
    {
        private readonly MediaNow _media;
        private string _title => _media.Title;
        private string _artist => _media.Artist;
        private bool _playing => _media.Playing;
        private ImageSource? _cover => _media.Cover;

        public NowPlayingWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _media = new MediaNow(Dispatcher);
            _media.Changed += () => Relayout(force: true);
        }

        protected override FrameworkElement Build(int w, int h)
        {
            double font = FontFor(w, h, 11);
            if (_title.Length == 0)
                return new TextBlock { Text = Lang.T("ما فيه شي يشتغل"), Foreground = TextSoft, FontSize = font, Margin = new Thickness(14), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

            var size = Dip(w, h);
            double W = size.Width - 2, H = size.Height - 2;   // inside the frame's 1 px edge
            double button = Math.Clamp(Math.Min(W, H) * 0.2, 26, 46);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            controls.Children.Add(WidgetBits.Button("\uE892", button, TextMain, () => _media.Previous(), () => IsDragging));
            controls.Children.Add(WidgetBits.Button(_playing ? "\uE769" : "\uE768", button * 1.2, TextMain, () => _media.PlayPause(), () => IsDragging));
            controls.Children.Add(WidgetBits.Button("\uE893", button, TextMain, () => _media.Next(), () => IsDragging));

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, FlowDirection = TrExtension.Flow };
            text.Children.Add(new TextBlock { Text = _title, Foreground = TextMain, FontSize = font * 1.15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (_artist.Length > 0) text.Children.Add(new TextBlock { Text = _artist, Foreground = TextSoft, FontSize = font, TextTrimming = TextTrimming.CharacterEllipsis });

            // The picture, edge to edge (a rounded border's background follows its corners; a clip on it wouldn't).
            Border Cover(CornerRadius corners)
            {
                var b = new Border { CornerRadius = corners, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) };
                if (_cover != null) b.Background = new ImageBrush(_cover) { Stretch = Stretch.UniformToFill };
                else b.Child = new TextBlock { Text = "\uE8D6", FontFamily = WidgetBits.Icons, FontSize = Math.Min(W, H) * 0.3, Foreground = TextSoft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                return b;
            }

            var root = new Grid { FlowDirection = FlowDirection.LeftToRight };   // the picture on the left in any language
            if (W > H * 1.25)
            {
                // Wide: the picture fills the left side from top to bottom, the song and buttons beside it.
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(H) });
                root.ColumnDefinitions.Add(new ColumnDefinition());
                root.Children.Add(Cover(new CornerRadius(15, 0, 0, 15)));
                var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 8, 12, 8) };
                side.Children.Add(text);
                controls.Margin = new Thickness(0, 6, 0, 0);
                side.Children.Add(controls);
                Grid.SetColumn(side, 1);
                root.Children.Add(side);
                return root;
            }
            // Square or tall: the picture fills all of it, darkened at the bottom under the song and buttons.
            root.Children.Add(Cover(new CornerRadius(15)));
            var shade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 0, 0, 0), 0));
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 0.4));
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xD0, 0, 0, 0), 1));
            root.Children.Add(new Border { Background = shade, CornerRadius = new CornerRadius(15) });
            var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 8) };
            bottom.Children.Add(text);
            controls.Margin = new Thickness(0, 4, 0, 0);
            bottom.Children.Add(controls);
            root.Children.Add(bottom);
            return root;
        }

        protected override void OnClosedWidget() => _media.Dispose();
    }

    // ==== Batteries ========================================================================================

    /// <summary>The batteries of the mouse, keyboard, headset (Bluetooth or a USB receiver) and the PC's own. Every half minute.</summary>
    internal sealed class BatteryWidget : WidgetWindow
    {
        private readonly DispatcherTimer _every = new() { Interval = TimeSpan.FromSeconds(30) };
        private List<BatteryReader.Device> _devices = new();
        private bool _reading;

        public BatteryWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _every.Tick += (_, _) => ReadNow();
            _every.Start();
            ReadNow();
        }

        private void ReadNow()
        {
            if (_reading) return;
            _reading = true;
            Task.Run(BatteryReader.ReadAll).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _reading = false;
                    if (t.Status == TaskStatus.RanToCompletion) _devices = t.Result;
                    Relayout(force: true);
                }));
            });
        }

        internal static string Glyph(BatteryReader.Kind k) => k switch
        {
            BatteryReader.Kind.Pc => "\uE7F8", BatteryReader.Kind.Mouse => "\uE962", BatteryReader.Kind.Keyboard => "\uE765",
            BatteryReader.Kind.Headset => "\uE7F6", BatteryReader.Kind.Gamepad => "\uE7FC", _ => "\uE83F",
        };

        protected override FrameworkElement Build(int w, int h)
        {
            double font = FontFor(w, h, 11);
            var stack = new StackPanel { Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Center };
            if (_devices.Count == 0)
            {
                stack.Children.Add(new TextBlock { Text = _reading ? Lang.T("جاري القراءة…") : Lang.T("ما لقيت أجهزة تعطي بطاريتها"), Foreground = TextSoft, FontSize = font, TextWrapping = TextWrapping.Wrap });
                return stack;
            }
            int max = Math.Max(1, h * 2 - 1);
            foreach (var dev in _devices.Take(max))
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
                var icon = new TextBlock { Text = Glyph(dev.Kind), FontFamily = WidgetBits.Icons, FontSize = font * 1.4, Foreground = TextMain, Width = font * 2, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                var percent = new TextBlock
                {
                    Text = (dev.Charging ? "\u26A1" : "") + dev.Percent + "%", FontSize = font * 1.15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = dev.Percent <= 15 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)) : TextMain,
                };
                DockPanel.SetDock(percent, Dock.Right);
                row.Children.Add(percent);
                if (w >= 3) row.Children.Add(new TextBlock { Text = dev.Name, Foreground = TextSoft, FontSize = font, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 8, 0) });
                stack.Children.Add(row);
            }
            return stack;
        }

        protected override void OnClosedWidget() => _every.Stop();
    }

    // ==== Shortcuts ==========================================================================================

    /// <summary>Your favourite programs and folders: a click opens one. Drag files or folders onto it, or right-click → Add.</summary>
    internal sealed class ShortcutsWidget : WidgetWindow
    {
        public ShortcutsWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            AllowDrop = true;
            Drop += (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { foreach (var f in files) Add(f); }
            };
        }

        private List<string> Items => Data.Get("items").Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();

        private void Add(string path)
        {
            var items = Items;
            if (items.Any(i => string.Equals(i, path, StringComparison.OrdinalIgnoreCase))) return;
            items.Add(path);
            Data.Set("items", string.Join("|", items));
            Changed();
        }

        private void Remove(string path)
        {
            Data.Set("items", string.Join("|", Items.Where(i => !string.Equals(i, path, StringComparison.OrdinalIgnoreCase))));
            Changed();
        }

        protected override FrameworkElement Build(int w, int h)
        {
            var items = Items;
            double font = FontFor(w, h, 10);
            if (items.Count == 0)
                return new TextBlock { Text = Lang.T("اسحب برامج أو مجلدات هنا، أو كليك يمين ← أضف"), Foreground = TextSoft, FontSize = font, Margin = new Thickness(14), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            double icon = 32;
            var wrap = new WrapPanel { Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var path in items)
            {
                string p = path;
                var tile = new StackPanel { Width = 70, Margin = new Thickness(2, 4, 2, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = p };
                var pic = new Image { Width = icon, Height = icon, HorizontalAlignment = HorizontalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
                WidgetBits.SharpIcon(pic, p);
                tile.Children.Add(pic);
                tile.Children.Add(new TextBlock { Text = WidgetBits.NameOf(p), Foreground = TextMain, FontSize = font, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
                tile.MouseLeftButtonUp += (_, e) =>
                {
                    if (IsDragging) return;
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) { CrashLog.Write("shortcuts widget", ex); }
                };
                tile.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    var menu = new ContextMenu { PlacementTarget = this };
                    menu.Items.Add(Item(Lang.T("شيله"), () => Remove(p)));
                    menu.Items.Add(Item(Lang.T("أضف برنامج أو ملف"), AddFile));
                    menu.Items.Add(Item(Lang.T("أضف مجلد"), AddFolder));
                    GlassMenu.OpenMenu(menu);
                };
                wrap.Children.Add(tile);
            }
            return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = wrap };
        }

        private void AddFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, DereferenceLinks = false };
            if (dialog.ShowDialog() == true) foreach (var f in dialog.FileNames) Add(f);
        }

        private void AddFolder()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog() == true) Add(dialog.FolderName);
        }

        protected override void AddMenuItems(ContextMenu menu)
        {
            menu.Items.Add(Item(Lang.T("أضف برنامج أو ملف"), AddFile));
            menu.Items.Add(Item(Lang.T("أضف مجلد"), AddFolder));
        }
    }

    // ==== Calendar ==========================================================================================

    /// <summary>An appointment (kept in appointments.json, the same file as before).</summary>
    internal sealed class Appointment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "";
        public DateTime Date { get; set; }
        public int? Minutes { get; set; }          // time of day, or none (all day)
        public string Color { get; set; } = "#4C8DFF";
        public bool Notify { get; set; } = true;
        public int Before { get; set; } = 10;      // minutes before
        public bool Notified { get; set; }

        public DateTime When => Date.Date.AddMinutes(Minutes ?? 9 * 60);   // all-day ones remind at 9:00
    }

    /// <summary>The appointments, and the reminder: one timer set to the next one due (not a check on a schedule).</summary>
    internal static class Appointments
    {
        private static string FilePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "appointments.json");
        private static List<Appointment>? _all;
        private static DispatcherTimer? _remind;
        public static event Action? Changed;

        public static List<Appointment> All
        {
            get
            {
                if (_all != null) return _all;
                try { _all = File.Exists(FilePath) ? System.Text.Json.JsonSerializer.Deserialize<List<Appointment>>(File.ReadAllText(FilePath)) : null; }
                catch (Exception ex) { CrashLog.Write("appointments load", ex); }
                _all ??= new();
                ArmReminder();
                return _all;
            }
        }

        public static void Save()
        {
            try { File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(All)); }
            catch (Exception ex) { CrashLog.Write("appointments save", ex); }
            ArmReminder();
            Changed?.Invoke();
        }

        public static IEnumerable<Appointment> Upcoming(int count) =>
            All.Where(a => a.Date.Date >= DateTime.Today).OrderBy(a => a.When).Take(count);

        /// <summary>The timer goes off when the next reminder is due, once.</summary>
        public static void ArmReminder()
        {
            _remind ??= new DispatcherTimer();
            _remind.Stop();
            _remind.Tick -= OnRemind;
            _remind.Tick += OnRemind;
            var next = (_all ?? new()).Where(a => a.Notify && !a.Notified).Select(a => a.When.AddMinutes(-a.Before)).Where(t => t > DateTime.Now.AddDays(-1)).OrderBy(t => t).FirstOrDefault();
            if (next == default) return;
            var wait = next - DateTime.Now;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > TimeSpan.FromHours(6)) wait = TimeSpan.FromHours(6);   // long waits in steps (the PC may sleep)
            _remind.Interval = wait;
            _remind.Start();
        }

        private static void OnRemind(object? sender, EventArgs e)
        {
            _remind!.Stop();
            bool changed = false;
            foreach (var a in All.Where(a => a.Notify && !a.Notified && a.When.AddMinutes(-a.Before) <= DateTime.Now))
            {
                a.Notified = true;
                changed = true;
                if (a.When > DateTime.Now.AddHours(-1)) ReminderToast.Show(a);   // not ones long past (the PC was off)
            }
            if (changed) Save(); else ArmReminder();
        }
    }

    /// <summary>A small card at the top corner of the screen for a reminder; a click or 15 seconds closes it.</summary>
    internal static class ReminderToast
    {
        public static void Show(Appointment a)
        {
            var area = SystemParameters.WorkArea;
            var text = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
            text.Children.Add(new TextBlock { Text = a.Title, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock
            {
                Text = (a.Minutes is int m ? DateTime.Today.AddMinutes(m).ToString("h:mm tt", CultureInfo.InvariantCulture) + " · " : "") + CalText.Date(a.Date, hijri: false, indic: false),
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
            });
            var card = new Border
            {
                CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x26, 0x26, 0x28)),
                BorderBrush = (Brush)new BrushConverter().ConvertFromString(a.Color)!, BorderThickness = new Thickness(0, 0, 0, 3), Child = text, Width = 300,
            };
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
                ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight, Content = card, FlowDirection = Lang.Flow,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = area.Right - 316, Top = area.Top + 16,
            };
            var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            close.Tick += (_, _) => { close.Stop(); w.Close(); };
            card.MouseLeftButtonUp += (_, _) => { close.Stop(); w.Close(); };
            w.Show();
            close.Start();
            System.Media.SystemSounds.Asterisk.Play();
        }
    }

    /// <summary>Today's date (Gregorian or Hijri) and your next appointments in their colors. A click opens the calendar.</summary>
    internal sealed class CalendarWidget : WidgetWindow
    {
        private readonly DispatcherTimer _midnight = new();

        public CalendarWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            Appointments.Changed += OnAppointments;
            _ = Appointments.All;   // loads them and sets the reminder
            _midnight.Tick += (_, _) => { Relayout(force: true); ArmMidnight(); };
            ArmMidnight();
        }

        private void OnAppointments() => Relayout(force: true);

        private void ArmMidnight()
        {
            _midnight.Stop();
            _midnight.Interval = DateTime.Today.AddDays(1).AddSeconds(2) - DateTime.Now;
            _midnight.Start();
        }

        private bool Hijri => Data.Get("hijri") == "1";

        protected override FrameworkElement Build(int w, int h)
        {
            var today = DateTime.Today;
            var cal = CalText.Of(Hijri, today);
            bool hijri = cal is UmAlQuraCalendar;
            var size = Dip(w, h);
            double pad = 10, W = size.Width - 2 - 2 * pad, H = size.Height - 2 - 2 * pad;
            var root = new Grid { Margin = new Thickness(pad) };
            string monthName = CalText.Month(cal.GetMonth(today), hijri) + " " + cal.GetYear(today) + CalText.Era(hijri);

            if (W > H * 1.5)
            {
                // Wide: today on one side, the month on the other.
                double side = Math.Min(W * 0.34, H * 1.1), fs = Math.Clamp(side / 7, 10, 18);
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side) });
                root.ColumnDefinitions.Add(new ColumnDefinition());
                var day = new StackPanel { Width = side };
                day.Children.Add(new TextBlock { Text = CalText.Weekday(today.DayOfWeek), Foreground = Accent, FontSize = fs, FontWeight = FontWeights.SemiBold });
                day.Children.Add(new TextBlock { Text = cal.GetDayOfMonth(today).ToString(), Foreground = TextMain, FontSize = fs * 3, FontWeight = FontWeights.Bold, Margin = new Thickness(0, -6, 0, -6) });
                day.Children.Add(new TextBlock { Text = monthName, Foreground = TextSoft, FontSize = fs * 0.85, TextWrapping = TextWrapping.Wrap });
                // Today's weekday, number and month stacked: as small as it needs to be to fit the height (it never runs over the month).
                root.Children.Add(new Viewbox { Child = day, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = H, VerticalAlignment = VerticalAlignment.Center });
                var month = Month(today, cal, W - side - 8, H);
                month.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(month, 1);
                root.Children.Add(month);
            }
            else
            {
                // Square or tall: the month's name, every day of the month, and (with room) what's coming.
                double fs = Math.Clamp(W / 14, 10, 17);
                var stack = new StackPanel();
                var head = new DockPanel { Margin = new Thickness(2, 0, 2, 4) };
                var wd = new TextBlock { Text = CalText.Weekday(today.DayOfWeek), Foreground = Accent, FontSize = fs, FontWeight = FontWeights.SemiBold };
                DockPanel.SetDock(wd, Dock.Right);
                head.Children.Add(wd);
                head.Children.Add(new TextBlock { Text = monthName, Foreground = TextMain, FontSize = fs, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                stack.Children.Add(head);
                double headH = fs * 1.4 + 4;
                double gridH = Math.Min(H - headH, W * 1.0);
                stack.Children.Add(Month(today, cal, W, gridH));
                double rest = H - headH - gridH - 10;
                int count = (int)Math.Floor(rest / (fs * 1.55));
                if (count > 0)
                {
                    stack.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 6, 0, 4) });
                    var upcoming = Appointments.Upcoming(count).ToList();
                    if (upcoming.Count == 0) stack.Children.Add(new TextBlock { Text = Lang.T("ما فيه مواعيد جاية"), Foreground = TextSoft, FontSize = fs * 0.9 });
                    foreach (var a in upcoming)
                    {
                        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 2) };
                        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Background = BrushOf(a.Color) };
                        DockPanel.SetDock(dot, Dock.Left);
                        row.Children.Add(dot);
                        string when = a.Date.Date == today ? Lang.T("اليوم") : a.Date.Date == today.AddDays(1) ? Lang.T("بكرة") : CalText.Date(a.Date, Hijri, indic: false);
                        if (a.Minutes is int m) when += " " + today.AddMinutes(m).ToString("h:mm", CultureInfo.InvariantCulture);
                        var t = new TextBlock { Text = when, Foreground = TextSoft, FontSize = fs * 0.85, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                        DockPanel.SetDock(t, Dock.Right);
                        row.Children.Add(t);
                        row.Children.Add(new TextBlock { Text = a.Title, Foreground = TextMain, FontSize = fs * 0.9, TextTrimming = TextTrimming.CharacterEllipsis });
                        stack.Children.Add(row);
                    }
                }
                root.Children.Add(stack);
            }
            var area = new Border { Background = Brushes.Transparent, Child = root, Cursor = Cursors.Hand };
            area.MouseLeftButtonUp += (_, e) => { if (!IsDragging) { e.Handled = true; CalendarWindow.Open(Hijri); } };
            return area;
        }

        private static Brush BrushOf(string color)
        {
            try { return (Brush)new BrushConverter().ConvertFromString(color)!; } catch { return Brushes.DodgerBlue; }
        }

        /// <summary>
        /// Every day of this month (in the calendar chosen), weeks from Sunday. Today on the accent circle; a day
        /// with appointments on a circle of the first one's color, bold, with a dot for each more.
        /// </summary>
        private static FrameworkElement Month(DateTime today, System.Globalization.Calendar cal, double width, double height)
        {
            int dom = cal.GetDayOfMonth(today);
            var first = today.AddDays(1 - dom);
            int days = cal.GetDaysInMonth(cal.GetYear(today), cal.GetMonth(today));
            int lead = (int)first.DayOfWeek;
            int weeks = (lead + days + 6) / 7;
            double cellW = width / 7, cellH = height / (weeks + 1), cell = Math.Min(cellW, cellH), fs = Math.Clamp(cell * 0.46, 8, 18);

            var byDay = Appointments.All.Where(a => a.Date.Date >= first && a.Date.Date < first.AddDays(days))
                                       .GroupBy(a => a.Date.Date).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Minutes ?? -1).ToList());

            var grid = new Grid { Width = width, Height = height };
            for (int c = 0; c < 7; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r <= weeks; r++) grid.RowDefinitions.Add(new RowDefinition());
            string[] heads = Lang.English ? new[] { "S", "M", "T", "W", "T", "F", "S" } : new[] { "ح", "ن", "ث", "ر", "خ", "ج", "س" };
            for (int c = 0; c < 7; c++)
            {
                var t = new TextBlock { Text = heads[c], Foreground = TextSoft, FontSize = fs * 0.85, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(t, c);
                grid.Children.Add(t);
            }
            for (int i = 0; i < days; i++)
            {
                var d = first.AddDays(i);
                int at = lead + i;
                bool isToday = d == today;
                byDay.TryGetValue(d, out var list);
                double dot = cell * 0.84;
                var circle = new Border
                {
                    Width = dot, Height = dot, CornerRadius = new CornerRadius(dot / 2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Background = isToday ? AccentSoft : Brushes.Transparent,
                };
                if (list != null)
                {
                    var color = BrushOf(list[0].Color);
                    if (!isToday && color is SolidColorBrush sc) circle.Background = new SolidColorBrush(Color.FromArgb(0x70, sc.Color.R, sc.Color.G, sc.Color.B));
                    circle.BorderBrush = color;
                    circle.BorderThickness = new Thickness(Math.Max(1.5, cell * 0.07));
                    circle.ToolTip = string.Join("\n", list.Select(a => (a.Minutes is int m ? today.AddMinutes(m).ToString("h:mm ", CultureInfo.InvariantCulture) : "") + a.Title));
                }
                var cellGrid = new Grid();
                cellGrid.Children.Add(circle);
                cellGrid.Children.Add(new TextBlock
                {
                    Text = cal.GetDayOfMonth(d).ToString(), FontSize = fs, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = isToday || list != null ? Brushes.White : d < today ? TextSoft : TextMain,
                    FontWeight = isToday || list != null ? FontWeights.Bold : FontWeights.Normal,
                });
                Grid.SetRow(cellGrid, 1 + at / 7);
                Grid.SetColumn(cellGrid, at % 7);
                grid.Children.Add(cellGrid);
            }
            return grid;
        }

        protected override void AddMenuItems(ContextMenu menu)
        {
            menu.Items.Add(Item(Lang.T("ميلادي"), () => { Data.Set("hijri", "0"); Changed(); }, check: !Hijri));
            menu.Items.Add(Item(Lang.T("هجري"), () => { Data.Set("hijri", "1"); Changed(); }, check: Hijri));
            menu.Items.Add(Item(Lang.T("افتح التقويم"), () => CalendarWindow.Open(Hijri)));
        }

        protected override void OnClosedWidget()
        {
            Appointments.Changed -= OnAppointments;
            _midnight.Stop();
        }
    }

    /// <summary>The calendar in the middle of the screen: the month, the day's appointments, and adding one with a reminder.</summary>
    internal sealed class CalendarWindow : Window
    {
        private static CalendarWindow? _open;
        private DateTime _month, _day = DateTime.Today;
        private readonly bool _hijri;
        private readonly Grid _days = new();
        private readonly TextBlock _title = new();
        private readonly StackPanel _list = new();
        private const string FirstColor = "#4C8DFF";   // a new appointment's color until another is picked

        public static void Open(bool hijri)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new CalendarWindow(hijri);
            _open.Closed += (_, _) => _open = null;
            _open.Show();
            _open.Activate();
        }

        private static Brush B(string c) => (Brush)new BrushConverter().ConvertFromString(c)!;

        private CalendarWindow(bool hijri)
        {
            _hijri = hijri;
            _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = true;
            ResizeMode = ResizeMode.NoResize; Width = 620; Height = 460; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FlowDirection = Lang.Flow; FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            var root = new Grid { Margin = new Thickness(16) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            // The month
            var left = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var prev = WidgetBits.Button(Lang.English ? "\uE76B" : "\uE76C", 30, Brushes.White, () => { _month = CalText.Of(_hijri, _month).AddMonths(_month, -1); Fill(); }, () => false);
            var next = WidgetBits.Button(Lang.English ? "\uE76C" : "\uE76B", 30, Brushes.White, () => { _month = CalText.Of(_hijri, _month).AddMonths(_month, 1); Fill(); }, () => false);
            DockPanel.SetDock(prev, Dock.Left); DockPanel.SetDock(next, Dock.Right);
            head.Children.Add(prev); head.Children.Add(next);
            _title.Foreground = Brushes.White; _title.FontSize = 16; _title.FontWeight = FontWeights.SemiBold; _title.HorizontalAlignment = HorizontalAlignment.Center; _title.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(_title);
            DockPanel.SetDock(head, Dock.Top);
            left.Children.Add(head);
            for (int c = 0; c < 7; c++) _days.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 7; r++) _days.RowDefinitions.Add(new RowDefinition());
            left.Children.Add(_days);
            root.Children.Add(left);

            // The day
            var right = new DockPanel { Margin = new Thickness(16, 0, 0, 0) };
            Grid.SetColumn(right, 1);
            var close = WidgetBits.Button("\uE711", 28, Brushes.White, Close, () => false);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(close, Dock.Top);
            right.Children.Add(close);
            var add = AddForm();
            DockPanel.SetDock(add, Dock.Bottom);
            right.Children.Add(add);
            right.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            root.Children.Add(right);

            Content = new Border
            {
                CornerRadius = new CornerRadius(18), Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x1F, 0x1F, 0x21)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Child = root,
            };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            Deactivated += (_, _) => { if (!_picking) Close(); };
            Fill();
        }

        private bool _picking;

        private void Fill()
        {
            var cal = CalText.Of(_hijri, _month);
            bool hijri = cal is UmAlQuraCalendar;
            // The month shown is the one of the calendar chosen: its first day.
            var first = hijri ? cal.ToDateTime(cal.GetYear(_month), cal.GetMonth(_month), 1, 0, 0, 0, 0) : _month;
            _month = first;
            _title.Text = CalText.Month(cal.GetMonth(first), hijri) + " " + cal.GetYear(first) + CalText.Era(hijri);
            _days.Children.Clear();
            for (int c = 0; c < 7; c++)
            {
                // Short day names: "Sun"…, or the Arabic name without its "ال".
                string wd = CalText.Weekday((DayOfWeek)c);
                string shortName = Lang.English ? wd[..Math.Min(3, wd.Length)] : wd.StartsWith("ال") ? wd[2..] : wd;
                var n = new TextBlock { Text = shortName, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
                Grid.SetColumn(n, c);
                _days.Children.Add(n);
            }
            int inMonth = cal.GetDaysInMonth(cal.GetYear(first), cal.GetMonth(first));
            int start = (int)first.DayOfWeek;
            var marks = Appointments.All.GroupBy(a => a.Date.Date).ToDictionary(g => g.Key, g => g.First().Color);
            for (int i = 0; i < inMonth; i++)
            {
                var day = first.AddDays(i);
                int cell = start + i, r = 1 + cell / 7, c = cell % 7;
                if (r > 6) break;
                bool selected = day == _day, isToday = day == DateTime.Today;
                var box = new Border
                {
                    Margin = new Thickness(2), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
                    Background = selected ? AccentColor.Soft : isToday ? AccentColor.Faint : Brushes.Transparent,
                };
                var inner = new Grid();
                inner.Children.Add(new TextBlock { Text = cal.GetDayOfMonth(day).ToString(), Foreground = Brushes.White, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                if (marks.TryGetValue(day, out var color))
                    inner.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(3), Background = B(color), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
                box.Child = inner;
                var d = day;
                box.MouseLeftButtonUp += (_, _) => { _day = d; Fill(); };
                Grid.SetRow(box, r); Grid.SetColumn(box, c);
                _days.Children.Add(box);
            }
            FillList();
        }

        private void FillList()
        {
            _list.Children.Clear();
            _list.Children.Add(new TextBlock { Text = CalText.Date(_day, _hijri, indic: false, weekday: true), Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
            var items = Appointments.All.Where(a => a.Date.Date == _day).OrderBy(a => a.Minutes ?? -1).ToList();
            if (items.Count == 0) _list.Children.Add(new TextBlock { Text = Lang.T("ما فيه مواعيد في هذا اليوم"), Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), FontSize = 12 });
            foreach (var a in items)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = B(a.Color), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                var appt = a;
                var del = WidgetBits.Button("\uE74D", 24, new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), () => { Appointments.All.Remove(appt); Appointments.Save(); Fill(); }, () => false);
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);
                string time = a.Minutes is int m ? DateTime.Today.AddMinutes(m).ToString("h:mm tt", CultureInfo.InvariantCulture) + "  " : "";
                row.Children.Add(new TextBlock { Text = time + a.Title, Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                _list.Children.Add(row);
            }
        }

        private FrameworkElement AddForm()
        {
            var form = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var title = new TextBox { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(6, 4, 6, 4) };
            var hint = new TextBlock { Text = Lang.T("موعد جديد"), Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
            var time = new TextBox { Width = 70, Padding = new Thickness(6, 4, 6, 4), ToolTip = Lang.T("الوقت، مثل 14:30 (فاضي: طول اليوم)") };
            var before = new ComboBox { Width = 120, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var (label, min) in new[] { (Lang.T("بدون تنبيه"), -1), (Lang.T("وقته"), 0), (Lang.T("قبل 10 دقايق"), 10), (Lang.T("قبل ساعة"), 60), (Lang.T("قبل يوم"), 1440) })
                before.Items.Add(new ComboBoxItem { Content = label, Tag = min });
            before.SelectedIndex = 2;
            // The appointment's color: a dot that opens the color wheel.
            string color = FirstColor;
            var colors = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            colors.Children.Add(ColorPickerWindow.Swatch(
                () => (Color)ColorConverter.ConvertFromString(color),
                c => color = $"#{c.R:X2}{c.G:X2}{c.B:X2}"));
            colors.Children.Add(new TextBlock { Text = Lang.T("لون الموعد"), Foreground = B("#A0A3AA"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var save = new Button { Content = Lang.T("أضف"), Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(6, 0, 0, 0) };
            save.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(title.Text)) return;
                int? minutes = null;
                if (TimeSpan.TryParse(time.Text.Trim(), CultureInfo.InvariantCulture, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1)) minutes = (int)t.TotalMinutes;
                int pick = before.SelectedItem is ComboBoxItem it && it.Tag is int v ? v : 10;
                Appointments.All.Add(new Appointment { Title = title.Text.Trim(), Date = _day, Minutes = minutes, Color = color, Notify = pick >= 0, Before = Math.Max(0, pick) });
                Appointments.Save();
                title.Text = ""; time.Text = "";
                Fill();
            };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(time); line.Children.Add(before); line.Children.Add(save);
            form.Children.Add(hint); form.Children.Add(title); form.Children.Add(colors); form.Children.Add(line);
            return form;
        }
    }
}
