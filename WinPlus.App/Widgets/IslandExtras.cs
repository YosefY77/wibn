using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// What was copied lately (text and pictures, 25 at most, newest first), kept in memory only (copied things can
    /// be private: nothing is written to the disk). Windows tells each change (the island listens for it).
    /// </summary>
    internal static class IslandClipboard
    {
        public sealed class Item
        {
            public string? Text;
            public BitmapSource? Picture;
            public DateTime At = DateTime.Now;
        }

        public static readonly List<Item> Items = new();
        public static event Action? Changed;
        private static string? _ours;   // what the island put back itself (not a new copy)

        /// <summary>The clipboard changed: what's on it now, at the top.</summary>
        public static void Capture()
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string t = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(t) || t == _ours) { _ours = null; return; }
                    Items.RemoveAll(i => i.Text == t);
                    Items.Insert(0, new Item { Text = t.Length > 20000 ? t[..20000] : t });
                }
                else if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource img)
                {
                    // Kept small (a picture for the list), so many copies don't fill the memory.
                    double k = Math.Min(1, 480.0 / Math.Max(img.PixelWidth, img.PixelHeight));
                    BitmapSource keep = k < 1 ? new TransformedBitmap(img, new System.Windows.Media.ScaleTransform(k, k)) : img;
                    var frozen = new WriteableBitmap(keep);
                    frozen.Freeze();
                    Items.Insert(0, new Item { Picture = frozen });
                    if (Items.Count(i => i.Picture != null) > 8) Items.Remove(Items.Last(i => i.Picture != null));
                }
                else return;
                if (Items.Count > 25) Items.RemoveRange(25, Items.Count - 25);
                Changed?.Invoke();
            }
            catch (Exception ex) { CrashLog.Write("island clipboard", ex); }   // (another app holding the clipboard)
        }

        /// <summary>Puts it on the clipboard again (and to the top).</summary>
        public static void Use(Item item)
        {
            try
            {
                if (item.Text != null) { _ours = item.Text; Clipboard.SetText(item.Text); }
                else if (item.Picture != null) Clipboard.SetImage(item.Picture);
                Items.Remove(item);
                Items.Insert(0, item);
                Changed?.Invoke();
            }
            catch (Exception ex) { CrashLog.Write("island clipboard use", ex); }
        }

        public static void Clear() { Items.Clear(); Changed?.Invoke(); }
    }

    /// <summary>
    /// The shelf: files and folders dropped on the island, kept there (island-shelf.json) until dragged out or taken
    /// away. Only their paths are kept: the files stay where they are.
    /// </summary>
    internal static class IslandShelf
    {
        private static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "island-shelf.json");
        private static List<string>? _paths;
        public static event Action? Changed;

        /// <summary>The ones still there (gone ones are left out).</summary>
        public static List<string> Paths
        {
            get
            {
                Load();
                _paths!.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
                return _paths;
            }
        }

        public static void Add(IEnumerable<string> paths)
        {
            Load();
            foreach (var p in paths) if (!_paths!.Contains(p, StringComparer.OrdinalIgnoreCase)) _paths.Add(p);
            Save();
        }

        public static void Remove(string path) { Load(); if (_paths!.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0) Save(); }
        public static void Clear() { Load(); _paths!.Clear(); Save(); }

        private static void Load()
        {
            if (_paths != null) return;
            try { _paths = File.Exists(File_) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(File_)) ?? new() : new(); }
            catch { _paths = new(); }
        }

        private static void Save()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(File_)!); File.WriteAllText(File_, JsonSerializer.Serialize(_paths)); }
            catch (Exception ex) { CrashLog.Write("island shelf", ex); }
            Changed?.Invoke();
        }
    }

    /// <summary>The downloads of Wibn's downloader since Wibn started (newest first), for the island's download box.</summary>
    internal static class IslandDownloads
    {
        public static readonly List<VideoDownloader.Activity> Recent = new();
        public static event Action? Changed;

        /// <summary>A download started, moved on or ended.</summary>
        public static void Track(VideoDownloader.Activity a)
        {
            if (!Recent.Contains(a)) { Recent.Insert(0, a); if (Recent.Count > 10) Recent.RemoveRange(10, Recent.Count - 10); }
            Changed?.Invoke();
        }

        /// <summary>The list emptied (a download still going stays).</summary>
        public static void Clear()
        {
            Recent.RemoveAll(a => !a.Running);
            Changed?.Invoke();
        }
    }

    /// <summary>The quick note: one text, kept in island-note.txt.</summary>
    internal static class IslandNote
    {
        private static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "island-note.txt");

        public static string Text
        {
            get { try { return File.Exists(File_) ? File.ReadAllText(File_) : ""; } catch { return ""; } }
            set
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(File_)!); File.WriteAllText(File_, value); }
                catch (Exception ex) { CrashLog.Write("island note", ex); }
            }
        }
    }

    /// <summary>
    /// The weather where the prayer city is (Open-Meteo: free, no key): the temperature and the kind of weather.
    /// Asked when shown and again every 30 minutes while something shows it (it changes slowly).
    /// </summary>
    internal static class IslandWeather
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
        public static double? Temperature { get; private set; }
        public static int Code { get; private set; } = -1;
        private static DateTime _at = DateTime.MinValue;
        private static string _city = "";
        public static event Action? Changed;

        /// <summary>Asks again if it's older than 30 minutes or the city changed.</summary>
        public static async Task RefreshAsync(PrayerWidget.City city)
        {
            if (city.Name == _city && DateTime.UtcNow - _at < TimeSpan.FromMinutes(30)) return;
            _city = city.Name;
            _at = DateTime.UtcNow;
            try
            {
                string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={city.Lat}&longitude={city.Lng}&current=temperature_2m,weather_code");
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                var current = doc.RootElement.GetProperty("current");
                Temperature = current.GetProperty("temperature_2m").GetDouble();
                Code = current.GetProperty("weather_code").GetInt32();
                Changed?.Invoke();
            }
            catch (Exception ex) { _at = DateTime.MinValue; CrashLog.Write("island weather", ex); }
        }

        /// <summary>A symbol for the weather (WMO codes), drawn with Segoe UI Symbol.</summary>
        public static string Symbol => Code switch
        {
            0 => "\u2600",                          // clear
            1 or 2 => "\u26C5",                     // a few clouds
            3 => "\u2601",                          // cloudy
            45 or 48 => "\u2248",                   // fog
            >= 51 and <= 67 or >= 80 and <= 82 => "\u2614",   // drizzle, rain, showers
            >= 71 and <= 77 or 85 or 86 => "\u2744",          // snow
            >= 95 => "\u26A1",                      // thunder
            _ => "\u2601",
        };

        /// <summary>The kind of weather in words (for the tooltip).</summary>
        public static string Words => Code switch
        {
            0 => Lang.T("صافي"),
            1 or 2 => Lang.T("غائم جزئيًا"),
            3 => Lang.T("غائم"),
            45 or 48 => Lang.T("ضباب"),
            >= 51 and <= 67 or >= 80 and <= 82 => Lang.T("مطر"),
            >= 71 and <= 77 or 85 or 86 => Lang.T("ثلج"),
            >= 95 => Lang.T("رعد"),
            _ => "",
        };
    }
}
