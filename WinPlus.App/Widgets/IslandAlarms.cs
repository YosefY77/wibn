using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// The island's timers (in so many minutes) and alarms (at a time of day). Kept in island-alarms.json, so they
    /// still ring after Wibn restarts. One timer waits for the next one due, and is set again whenever the list
    /// changes (nothing is checked every second).
    /// </summary>
    internal static class IslandAlarms
    {
        public sealed class Alarm
        {
            public string Id { get; set; } = Guid.NewGuid().ToString("N");
            public bool Timer { get; set; }            // a timer (minutes from when it was set), or an alarm (a time of day)
            public DateTime At { get; set; }           // when it rings (local time)
            public int Minutes { get; set; }           // a timer's length in minutes (older ones)
            public int Seconds { get; set; }           // a timer's length in seconds (to start it again)
            public int Length => Seconds > 0 ? Seconds : Minutes * 60;

            /// <summary>A timer's length as people say it: "1 h 5 min 30 s".</summary>
            public string LengthText
            {
                get
                {
                    var t = TimeSpan.FromSeconds(Length);
                    var parts = new List<string>();
                    if (t.Hours + t.Days * 24 > 0) parts.Add(Lang.F("{0} س", t.Hours + t.Days * 24));
                    if (t.Minutes > 0) parts.Add(Lang.F("{0} د", t.Minutes));
                    if (t.Seconds > 0) parts.Add(Lang.F("{0} ث", t.Seconds));
                    return string.Join(" ", parts);
                }
            }
        }

        private static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "island-alarms.json");
        private static List<Alarm>? _all;
        private static readonly DispatcherTimer _next = new();

        /// <summary>The list changed (added, rung, taken away).</summary>
        public static event Action? Changed;
        /// <summary>One is due now (on the UI thread).</summary>
        public static event Action<Alarm>? Rang;

        public static IReadOnlyList<Alarm> All { get { Load(); return _all!; } }

        /// <summary>A timer this many seconds long.</summary>
        public static void AddTimer(int seconds)
        {
            if (seconds <= 0) return;
            Load();
            _all!.Add(new Alarm { Timer = true, Seconds = seconds, At = DateTime.Now.AddSeconds(seconds) });
            Save();
        }

        /// <summary>The timer that rings first (null: none).</summary>
        public static Alarm? NextTimer => All.Where(a => a.Timer).OrderBy(a => a.At).FirstOrDefault();

        /// <summary>An alarm at this time: today, or tomorrow if that time has passed today.</summary>
        public static void AddAlarm(TimeSpan timeOfDay)
        {
            Load();
            var at = DateTime.Today + timeOfDay;
            if (at <= DateTime.Now) at = at.AddDays(1);
            _all!.Add(new Alarm { Timer = false, At = at });
            Save();
        }

        public static void Remove(string id)
        {
            Load();
            if (_all!.RemoveAll(a => a.Id == id) > 0) Save();
        }

        /// <summary>Reads the list (once) and sets the timer for the next one. Ones whose time passed while Wibn was off ring now.</summary>
        public static void Start()
        {
            Load();
            _next.Tick -= OnNext;
            _next.Tick += OnNext;
            Arm();
        }

        private static void Load()
        {
            if (_all != null) return;
            try { _all = File.Exists(File_) ? JsonSerializer.Deserialize<List<Alarm>>(File.ReadAllText(File_)) ?? new() : new(); }
            catch (Exception ex) { CrashLog.Write("island alarms read", ex); _all = new(); }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
                File.WriteAllText(File_, JsonSerializer.Serialize(_all));
            }
            catch (Exception ex) { CrashLog.Write("island alarms save", ex); }
            Arm();
            Changed?.Invoke();
        }

        /// <summary>The timer for the soonest one (a DispatcherTimer can wait about 24 days at most; longer ones are set again then).</summary>
        private static void Arm()
        {
            _next.Stop();
            if (_all == null || _all.Count == 0) return;
            var wait = _all.Min(a => a.At) - DateTime.Now;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > TimeSpan.FromDays(20)) wait = TimeSpan.FromDays(20);
            _next.Interval = wait + TimeSpan.FromMilliseconds(30);
            _next.Start();
        }

        private static void OnNext(object? sender, EventArgs e)
        {
            _next.Stop();
            var now = DateTime.Now;
            var due = _all!.Where(a => a.At <= now).ToList();
            if (due.Count == 0) { Arm(); return; }
            _all.RemoveAll(a => a.At <= now);
            Save();
            foreach (var a in due) Rang?.Invoke(a);
        }
    }
}
