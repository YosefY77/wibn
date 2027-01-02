using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The desktop widgets: which ones, where (kept in desk-widgets.json), their windows, and the grid of
    /// every screen. On while the "deskwidgets" feature is on and the page's switch is on.
    /// </summary>
    internal static class DeskWidgets
    {
        public sealed record Kind(string Id, string Name, string Icon, string Description, int W, int H, Func<WidgetData, WidgetGrid, WidgetWindow> Make);

        /// <summary>The kinds of widget there are (more come in the next steps).</summary>
        public static readonly Kind[] Kinds =
        {
            new("usage", Lang.T("استهلاك الجهاز"), "\uE9D9", Lang.T("المعالج والرام وكرت الشاشة، وكم باقي في القرص. يتحدث كل ثانية"), 4, 2, (d, g) => new UsageWidget(d, g)),
            new("azkar", Lang.T("أذكار"), "\uE734", Lang.T("ذكر مع مصدره. اضغط عليه ويطلع لك ذكر ثاني"), 4, 2, (d, g) => new AzkarWidget(d, g)),
            new("picture", Lang.T("صورة"), "\uEB9F", Lang.T("صورة أو GIF من جهازك، والـGIF يتحرك"), 4, 4, (d, g) => new PictureWidget(d, g)),
            new("text", Lang.T("كتابة"), "\uE8D2", Lang.T("كلامك على سطح المكتب بدون إطار ولا خلفية. دبل كليك عشان تكتب"), 4, 2, (d, g) => new TextWidget(d, g)),
            new("volume", Lang.T("أصوات البرامج"), "\uE767", Lang.T("صوت السماعات وكل برنامج يشغّل صوت. اضغط على أيقونة البرنامج عشان تكتمه"), 4, 2, (d, g) => new VolumeWidget(d, g)),
            new("prayer", Lang.T("مواقيت الصلاة"), "\uE706", Lang.T("أوقات الصلاة بتقويم أم القرى، والصلاة الجاية وكم باقي عليها. كليك يمين للمدينة"), 4, 4, (d, g) => new PrayerWidget(d, g)),
            new("nowplaying", Lang.T("يشتغل الحين"), "\uE8D6", Lang.T("الأغنية أو المقطع اللي يشتغل في أي برنامج، مع صورته وأزرار التشغيل"), 4, 2, (d, g) => new NowPlayingWidget(d, g)),
            new("battery", Lang.T("البطاريات"), "\uE83F", Lang.T("بطارية الماوس والكيبورد والسماعة وبطارية الجهاز. يتحدث كل نص دقيقة"), 4, 2, (d, g) => new BatteryWidget(d, g)),
            new("shortcuts", Lang.T("اختصارات"), "\uE71B", Lang.T("برامجك ومجلداتك المفضلة بكليك وحدة. اسحبها عليه أو كليك يمين ← أضف"), 4, 2, (d, g) => new ShortcutsWidget(d, g)),
            new("calendar", Lang.T("التقويم"), "\uE787", Lang.T("تاريخ اليوم ميلادي أو هجري ومواعيدك الجاية. اضغط عليه عشان التقويم والمواعيد"), 4, 4, (d, g) => new CalendarWidget(d, g)),
        };

        private static readonly List<WidgetWindow> _windows = new();
        private static List<WidgetData> _data = new();
        private static Dictionary<string, WidgetGrid> _grids = new();
        private static bool _on, _regridQueued;

        private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "desk-widgets.json");
        private const string Key = @"Software\WinPlus\DeskWidgets";

        /// <summary>The page's main switch (on at first: there are no widgets until you add some).</summary>
        public static bool Enabled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Enabled") is not int v || v != 0; }
            set { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Enabled", value ? 1 : 0, RegistryValueKind.DWord); Apply(); }
        }

        public static IReadOnlyList<WidgetData> Items => _data;

        public static void Apply()
        {
            if (Features.IsOn("deskwidgets") && Enabled) Start(); else Stop();
        }

        private static void Start()
        {
            if (_on) return;
            _on = true;
            _data = Load();
            SystemEvents.DisplaySettingsChanged += OnScreensChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameter;
            TaskbarSettings.Changed += QueueRegrid;
            MakeWindows();
        }

        public static void Stop()
        {
            if (!_on) return;
            _on = false;
            SystemEvents.DisplaySettingsChanged -= OnScreensChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParameter;
            TaskbarSettings.Changed -= QueueRegrid;
            foreach (var w in _windows.ToList()) w.Close();
            _windows.Clear();
        }

        private static void MakeWindows()
        {
            foreach (var w in _windows.ToList()) w.Close();
            _windows.Clear();
            _grids = WidgetGrid.All().ToDictionary(g => g.Device, g => g);
            foreach (var d in _data) Open(d);
        }

        private static void Open(WidgetData d)
        {
            var kind = Kinds.FirstOrDefault(k => k.Id == d.Kind);
            if (kind == null) return;
            var grid = GridFor(d.Screen);
            d.Screen = grid.Device;
            try
            {
                var w = kind.Make(d, grid);
                _windows.Add(w);
                w.Show();
            }
            catch (Exception ex) { CrashLog.Write("widget " + d.Kind, ex); }
        }

        private static WidgetGrid GridFor(string device)
        {
            if (_grids.TryGetValue(device, out var g)) return g;
            // Its screen isn't here now: the main one.
            return _grids.Values.FirstOrDefault(x => (TaskbarNative.MonitorInfo(x.Monitor).dwFlags & 1) != 0) ?? _grids.Values.First();
        }

        // ---- The screens or the free area changed: the grids are worked out again -------------------------

        private static void OnScreensChanged(object? sender, EventArgs e) => QueueRegrid();

        private static void OnSystemParameter(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) QueueRegrid();
        }

        private static void QueueRegrid()
        {
            if (!_on || _regridQueued) return;
            _regridQueued = true;
            // After the taskbars have been made again (they change the free area).
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                _regridQueued = false;
                if (!_on) return;
                _grids = WidgetGrid.All().ToDictionary(g => g.Device, g => g);
                foreach (var w in _windows) w.SetGrid(GridFor(w.Data.Screen));
            }));
        }

        // ---- Adding, removing, places -------------------------------------------------------------------

        /// <summary>A new widget of this kind, in the first free place of the main screen (or any).</summary>
        public static bool Add(string kindId)
        {
            var kind = Kinds.FirstOrDefault(k => k.Id == kindId);
            if (kind == null) return false;
            if (!_on) { Enabled = true; if (!_on) return false; }
            foreach (var grid in _grids.Values.OrderByDescending(g => (TaskbarNative.MonitorInfo(g.Monitor).dwFlags & 1) != 0))
            {
                foreach (var (w, h) in new[] { (kind.W, kind.H), (2, 2) })
                {
                    var spot = FreeSpot(grid, w, h, null);
                    if (spot == null) continue;
                    var d = new WidgetData { Kind = kind.Id, Screen = grid.Device, Col = spot.Value.col, Row = spot.Value.row, W = w, H = h };
                    _data.Add(d);
                    Open(d);
                    Save();
                    return true;
                }
            }
            return false;   // no room anywhere
        }

        public static void Remove(WidgetWindow w)
        {
            _data.Remove(w.Data);
            _windows.Remove(w);
            w.Close();
            Save();
        }

        /// <summary>The grid of the screen a point is on (pixels), or the nearest screen's.</summary>
        public static WidgetGrid? GridAt(int x, int y)
        {
            IntPtr monitor = TaskbarNative.MonitorFromPoint(new TaskbarNative.POINT { X = x, Y = y }, 2 /* NEAREST */);
            return _grids.Values.FirstOrDefault(g => g.Monitor == monitor);
        }

        /// <summary>Can this widget go on these cells (inside the grid, over no other widget)? On its own screen's
        /// grid, or on another screen's (dragged there).</summary>
        public static bool CanPlace(WidgetWindow? self, int col, int row, int w, int h, WidgetGrid? on = null)
        {
            var grid = on ?? (self != null ? GridFor(self.Data.Screen) : null);
            if (grid != null && (col < 0 || row < 0 || col + w > grid.Columns || row + h > grid.Rows)) return false;
            string screen = on?.Device ?? self?.Data.Screen ?? "";
            return !_data.Any(d => d != self?.Data && d.Screen == screen && col < d.Col + d.W && d.Col < col + w && row < d.Row + d.H && d.Row < row + h);
        }

        /// <summary>The first free cells for a size on a screen (top-left first, like the desktop's icons… from the other corner).</summary>
        public static (int col, int row)? FreeSpot(WidgetGrid grid, int w, int h, WidgetWindow? except)
        {
            for (int row = 0; row + h <= grid.Rows; row++)
                for (int col = grid.Columns - w; col >= 0; col--)   // from the right, away from the desktop's icons
                {
                    bool free = !_data.Any(d => d != except?.Data && d.Screen == grid.Device
                        && col < d.Col + d.W && d.Col < col + w && row < d.Row + d.H && d.Row < row + h);
                    if (free) return (col, row);
                }
            return null;
        }

        // ---- The file -----------------------------------------------------------------------------------

        private static List<WidgetData> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<List<WidgetData>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch (Exception ex) { CrashLog.Write("widgets load", ex); }
            return new();
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { CrashLog.Write("widgets save", ex); }
        }
    }
}
