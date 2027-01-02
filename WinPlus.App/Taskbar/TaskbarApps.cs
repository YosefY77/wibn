using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// One app on Wibn's taskbar: pinned, running, or both. Its windows come from ManagedShell's
    /// list of taskbar windows (the same rules Windows' taskbar uses); several windows of one app
    /// are one item, like on Windows' taskbar.
    /// </summary>
    internal sealed class TaskbarApp
    {
        /// <summary>How the app is recognized: its AppUserModelID (how Windows groups windows) and/or its program file.</summary>
        public string Aumid = "", Exe = "";
        /// <summary>Set when it's pinned (the stored pin).</summary>
        public string? Pin;
        /// <summary>ManagedShell's ApplicationWindow objects, in the order Windows lists them.</summary>
        public readonly List<object> Windows = new();

        public bool Running => Windows.Count > 0;

        public string Name
        {
            get
            {
                if (Windows.Count > 0 && TaskbarApps.Prop(Windows[0], "Title") is string t && t.Length > 0) return t;
                if (Exe.Length > 0)
                {
                    try
                    {
                        var info = FileVersionInfo.GetVersionInfo(Exe);
                        if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription!;
                    }
                    catch { }
                    return Path.GetFileNameWithoutExtension(Exe);
                }
                return Aumid;
            }
        }

        /// <summary>
        /// Is a window with this ID / program file this app? Same ID: yes. Else the same program file,
        /// compared as full paths (a pin's shortcut may write it another way: %ProgramFiles%, short
        /// names…), except for the programs that host many different apps' windows (Store apps all
        /// run in ApplicationFrameHost), where only the ID tells them apart.
        /// </summary>
        public bool Matches(string aumid, string exe)
        {
            if (Aumid.Length > 0 && aumid.Length > 0 && string.Equals(Aumid, aumid, StringComparison.OrdinalIgnoreCase)) return true;
            if (Exe.Length == 0 || exe.Length == 0) return false;
            string mine = TaskbarApps.NormalPath(Exe), theirs = TaskbarApps.NormalPath(exe);
            if (!string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase))
            {
                // A pinned game shortcut (Steam's .url): the game is any program in its installed folder.
                if (Pin != null && Exe.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    return TaskbarApps.GameFolder(Exe) is string folder && theirs.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
                return Pin != null && TaskbarApps.IsLaunchedCopy(mine, theirs);
            }
            if (Aumid.Length > 0 && aumid.Length > 0 && TaskbarApps.IsHost(exe)) return false;
            return true;
        }

        /// <summary>The key it keeps its place on the bar by.</summary>
        public string Key => Pin ?? (Aumid + "|" + TaskbarApps.NormalPath(Exe)).ToLowerInvariant();

        /// <summary>Starts it (another window if it's already running).</summary>
        public void Launch()
        {
            try
            {
                if (Exe.Length > 0 && File.Exists(Exe))
                    Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Exe) ?? "" })?.Dispose();
                else if (Aumid.Length > 0)
                    Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + Aumid) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { CrashLog.Write("taskbar launch " + Name, ex); }
        }
    }

    /// <summary>The apps on the taskbar (pinned first, then the other running ones) and the pins.</summary>
    internal static class TaskbarApps
    {
        /// <summary>The list changed (an app opened, closed, was pinned…). Always on the UI thread.</summary>
        public static event Action? Changed;
        /// <summary>A window's title or state changed (the buttons redraw their tooltip / attention mark).</summary>
        public static event Action? WindowUpdated;

        public static IReadOnlyList<TaskbarApp> Apps => _apps;
        private static List<TaskbarApp> _apps = new();
        private static INotifyCollectionChanged? _source;
        private static System.Collections.IEnumerable? _view;
        private static readonly HashSet<INotifyPropertyChanged> _watched = new();

        /// <summary>Starts following ManagedShell's window list.</summary>
        public static void Attach(System.Collections.IEnumerable groupedWindows)
        {
            Detach();
            _view = groupedWindows;
            _source = groupedWindows as INotifyCollectionChanged;
            if (_source != null) _source.CollectionChanged += OnWindowsChanged;
            if (!TaskbarSettings.PinsImported) ImportWindowsPins();
            if (!TaskbarSettings.TaskbandPinsImported) ImportTaskbandPins();
            FollowWindowsPins();   // pinned or unpinned on Windows' taskbar since last time (while Wibn's was off)
            Rebuild();
        }

        public static void Detach()
        {
            if (_source != null) _source.CollectionChanged -= OnWindowsChanged;
            _source = null;
            _view = null;
            foreach (var w in _watched) w.PropertyChanged -= OnWindowPropertyChanged;
            _watched.Clear();
            _apps = new List<TaskbarApp>();
        }

        private static void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnUi(Rebuild);

        /// <summary>
        /// ManagedShell sends some changes from other threads (a window's icon is loaded on a
        /// background thread). The taskbars are UI, so every change is handed to the UI thread.
        /// </summary>
        private static void OnUi(Action action)
        {
            var ui = Application.Current?.Dispatcher;
            if (ui == null || ui.HasShutdownStarted) return;
            if (ui.CheckAccess()) action();
            else ui.BeginInvoke(action);
        }

        private static void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is "Title" or "State" or "Icon") OnUi(() => WindowUpdated?.Invoke());
        }

        /// <summary>Puts the list together again from the pins and the open windows.</summary>
        public static void Rebuild()
        {
            var apps = new List<TaskbarApp>();
            foreach (var pin in TaskbarSettings.Pins)
            {
                var (aumid, exe) = SplitPin(pin);
                if (aumid.Length == 0 && exe.Length == 0) continue;
                // File Explorer's pin has only its ID; its windows have only their program file.
                if (exe.Length == 0 && aumid.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
                    exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                apps.Add(new TaskbarApp { Aumid = aumid, Exe = exe, Pin = pin });
            }

            var seen = new HashSet<INotifyPropertyChanged>();
            if (_view != null)
            {
                foreach (var window in _view)
                {
                    if (window == null) continue;
                    var (aumid, exe) = Identify(window);
                    var app = apps.FirstOrDefault(a => a.Matches(aumid, exe));
                    if (app == null)
                    {
                        app = new TaskbarApp { Aumid = aumid, Exe = exe };
                        apps.Add(app);
                    }
                    else
                    {
                        // A pin made from a program file learns the app's ID, and the other way round.
                        if (app.Aumid.Length == 0) app.Aumid = aumid;
                        if (app.Exe.Length == 0) app.Exe = exe;
                    }
                    app.Windows.Add(window);
                    if (window is INotifyPropertyChanged npc)
                    {
                        seen.Add(npc);
                        if (_watched.Add(npc)) npc.PropertyChanged += OnWindowPropertyChanged;
                    }
                }
            }
            // The order you dragged them into (kept while Wibn runs; pins keep theirs for good).
            if (_order.Count > 0)
                apps = apps.Select((a, i) => (a, i))
                           .OrderBy(x => { int at = _order.IndexOf(x.a.Key); return at < 0 ? int.MaxValue : at; })
                           .ThenBy(x => x.i).Select(x => x.a).ToList();
            LogUnmatched(apps);

            foreach (var gone in _watched.Where(w => !seen.Contains(w)).ToList())
            {
                gone.PropertyChanged -= OnWindowPropertyChanged;
                _watched.Remove(gone);
            }
            _apps = apps;
            Changed?.Invoke();
        }

        // ---- Packaged apps ---------------------------------------------------------------------------

        private static readonly Dictionary<uint, string> _packaged = new();

        private static string PackagedId(IntPtr window)
        {
            TaskbarNative.GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0) return "";
            if (_packaged.TryGetValue(pid, out var known)) return known;
            string id = "";
            IntPtr process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (process != IntPtr.Zero)
            {
                try
                {
                    uint length = 512;
                    var sb = new System.Text.StringBuilder((int)length);
                    if (GetApplicationUserModelId(process, ref length, sb) == 0) id = sb.ToString();   // 15703: not packaged
                }
                finally { CloseHandle(process); }
            }
            if (_packaged.Count > 512) _packaged.Clear();
            _packaged[pid] = id;
            return id;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, System.Text.StringBuilder id);

        // ---- Comparing program files -----------------------------------------------------------------

        private static readonly Dictionary<string, string> _normal = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A program file's path written one way: variables expanded, short (8.3) names made long, full path.</summary>
        public static string NormalPath(string path)
        {
            if (path.Length == 0) return "";
            if (_normal.TryGetValue(path, out var known)) return known;
            string p = path.Trim().Trim('"');
            try
            {
                p = Environment.ExpandEnvironmentVariables(p);
                p = KnownFolderPath(p);
                p = Path.GetFullPath(p);
                var sb = new System.Text.StringBuilder(1024);
                if (GetLongPathName(p, sb, sb.Capacity) > 0) p = sb.ToString();
            }
            catch { }
            _normal[path] = p;
            return p;
        }

        /// <summary>
        /// A pinned program that starts the real one from a folder inside its own, a new folder for each
        /// version (Discord, Medal and other "Squirrel" apps: Discord\Update.exe or Discord\Discord.exe
        /// start Discord\app-1.0.9275\Discord.exe): that window is the pin's app.
        /// </summary>
        public static bool IsLaunchedCopy(string pinExe, string windowExe)
        {
            string? pinDir = Path.GetDirectoryName(pinExe), winDir = Path.GetDirectoryName(windowExe);
            if (pinDir == null || winDir == null) return false;
            if (!string.Equals(Path.GetDirectoryName(winDir), pinDir, StringComparison.OrdinalIgnoreCase)) return false;   // one folder down
            string pinName = Path.GetFileName(pinExe);
            return pinName.Equals(Path.GetFileName(windowExe), StringComparison.OrdinalIgnoreCase)
                || pinName.Equals("Update.exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Programs that show other apps' windows (so their file doesn't say which app it is).</summary>
        public static bool IsHost(string exe)
        {
            string name = Path.GetFileName(exe);
            return name.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
                || name.Equals("WWAHost.exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// "{folder id}\rest" (how Windows writes the ID of a program without one of its own, e.g.
        /// {6D809377-…}\Google\Chrome\Application\chrome.exe) as a real path.
        /// </summary>
        private static string KnownFolderPath(string p)
        {
            if (p.Length < 40 || p[0] != '{') return p;
            int end = p.IndexOf('}');
            if (end < 0 || !Guid.TryParse(p[..(end + 1)], out var id)) return p;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr ptr) != 0) return p;
            try { return Marshal.PtrToStringUni(ptr) + p[(end + 1)..]; }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }

        [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetLongPathName(string shortPath, System.Text.StringBuilder longPath, int size);

        // ---- A window: which app, its handle -------------------------------------------------------

        /// <summary>A property of a ManagedShell object by name (read this way so a renamed member doesn't break the build).</summary>
        public static object? Prop(object o, string name)
        {
            try { return o.GetType().GetProperty(name)?.GetValue(o); }
            catch { return null; }
        }

        public static IntPtr HandleOf(object window) => Prop(window, "Handle") is IntPtr h ? h : IntPtr.Zero;

        /// <summary>The window's app: ManagedShell's AppUserModelID (it knows Store apps too), else the window's own, and its program file.</summary>
        public static (string aumid, string exe) Identify(object window)
        {
            IntPtr h = HandleOf(window);
            string aumid = Prop(window, "AppUserModelID") as string ?? "";
            if (aumid.Length == 0 && h != IntPtr.Zero) aumid = TaskbarNative.AumidOf(h) ?? "";
            string exe = Prop(window, "WinFileName") as string ?? "";
            if (exe.Length == 0 && h != IntPtr.Zero) exe = TaskbarNative.ExeOf(h) ?? "";
            // A packaged app (from the Store or an MSIX: Windows Terminal, Claude…) has its ID from its package,
            // not on its window: what Windows' taskbar groups it and its pin by.
            if (aumid.Length == 0 && h != IntPtr.Zero && !IsHost(exe)) aumid = PackagedId(h);
            // An ID that is just a file path (written plainly or as "{folder id}\path") is the program
            // file, not a real ID.
            bool isPath = (aumid.Length > 2 && aumid[1] == ':') || (aumid.StartsWith("{") && aumid.Contains("}\\"));
            if (isPath) { if (exe.Length == 0) exe = NormalPath(aumid); aumid = ""; }
            return (aumid, exe);
        }

        // ---- Pins ----------------------------------------------------------------------------------

        private static (string aumid, string exe) SplitPin(string pin)
        {
            int bar = pin.IndexOf('|');
            return bar < 0 ? ("", pin) : (pin[..bar], pin[(bar + 1)..]);
        }

        private static string MakePin(string aumid, string exe) => aumid + "|" + exe;

        /// <summary>
        /// The pin for a program, a shortcut to one, or an app's ID (a Store app, as the Start menu lists it:
        /// shell:AppsFolder\ID). Null if it isn't one.
        /// </summary>
        private static string? PinOf(string path)
        {
            string aumid = "", exe = "";
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) (exe, aumid) = ShortcutInfo.Read(path);
            else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) exe = path;   // (.url: a game's shortcut, Steam's and others')
            else aumid = path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) ? path[@"shell:AppsFolder\".Length..] : path;
            if (exe.Length == 0 && aumid.Length == 0) return null;
            if (exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;   // a shortcut to a shortcut: not a program
            return MakePin(aumid, exe);
        }

        private static readonly Dictionary<string, string?> _gameFolders = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The folder a game shortcut's game is installed in (Steam's steam://rungameid/ID: the library folder that has
        /// that game, from Steam's own files), with a \ at the end; null if it isn't known. Read once per shortcut.
        /// </summary>
        public static string? GameFolder(string url)
        {
            lock (_gameFolders)
                if (_gameFolders.TryGetValue(url, out var known)) return known;
            string? folder = null;
            try
            {
                string? link = File.ReadLines(url).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..].Trim();
                var m = link == null ? null : System.Text.RegularExpressions.Regex.Match(link, @"^steam://rungameid/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m != null && m.Success)
                {
                    string id = m.Groups[1].Value;
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                    if (key?.GetValue("SteamPath") is string steam)
                    {
                        steam = steam.Replace('/', '\\');
                        var libraries = new List<string> { steam };
                        string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                        if (File.Exists(vdf))
                            foreach (System.Text.RegularExpressions.Match lib in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                                libraries.Add(lib.Groups[1].Value.Replace("\\\\", "\\"));
                        foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            string manifest = Path.Combine(lib, "steamapps", "appmanifest_" + id + ".acf");
                            if (!File.Exists(manifest)) continue;
                            var dir = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
                            if (dir.Success) { folder = NormalPath(Path.Combine(lib, "steamapps", "common", dir.Groups[1].Value)).TrimEnd('\\') + "\\"; break; }
                        }
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("taskbar game folder", ex); }
            lock (_gameFolders) _gameFolders[url] = folder;
            return folder;
        }

        /// <summary>Whether that program / shortcut / app is pinned to Wibn's taskbar.</summary>
        public static bool IsPinnedFile(string path) => PinOf(path) is string pin && TaskbarSettings.Pins.Any(p => SamePin(p, pin));

        /// <summary>Takes that program / shortcut / app off Wibn's taskbar.</summary>
        public static void UnpinFile(string path)
        {
            if (PinOf(path) is not string pin) return;
            var pins = TaskbarSettings.Pins;
            if (pins.RemoveAll(p => SamePin(p, pin)) == 0) return;
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        /// <summary>A program, a shortcut to one, or an app's ID (the desktop panel's and the Start menu's "pin to the taskbar"): pinned unless it already is.</summary>
        public static void PinFile(string path)
        {
            if (PinOf(path) is not string pin) return;
            var pins = TaskbarSettings.Pins;
            if (pins.Any(p => SamePin(p, pin))) return;
            pins.Add(pin);
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        public static void PinApp(TaskbarApp app)
        {
            if (app.Pin != null) return;
            var pins = TaskbarSettings.Pins;
            pins.Add(MakePin(app.Aumid, app.Exe));
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        public static void UnpinApp(TaskbarApp app)
        {
            if (app.Pin == null) return;
            var pins = TaskbarSettings.Pins;
            pins.Remove(app.Pin);
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        private static readonly List<string> _order = new();

        /// <summary>The apps in the order they were dragged into: pins saved in that order, the others kept that way while Wibn runs.</summary>
        public static void Reorder(IReadOnlyList<TaskbarApp> order)
        {
            _order.Clear();
            _order.AddRange(order.Select(a => a.Key));
            var pins = order.Where(a => a.Pin != null).Select(a => a.Pin!).ToList();
            var saved = TaskbarSettings.Pins;
            foreach (var p in saved) if (!pins.Contains(p)) pins.Add(p);   // (none should be missing)
            if (!pins.SequenceEqual(saved)) TaskbarSettings.Pins = pins;
            Rebuild();
        }

        // Diagnostics (to be removed with TaskbarDiag): a running app that didn't join a pin, with both sides'
        // IDs, so a pin that still shows apart from its app can be seen in the log.
        private static readonly HashSet<string> _logged = new();
        private static void LogUnmatched(List<TaskbarApp> apps)
        {
            foreach (var a in apps.Where(a => a.Pin == null && a.Running))
            {
                string key = a.Aumid + "|" + a.Exe;
                if (!_logged.Add(key)) continue;
                TaskbarDiag.Log($"app not pinned: id '{a.Aumid}', file '{a.Exe}'");
            }
            if (_logged.Add("#pins"))
                foreach (var a in apps.Where(a => a.Pin != null))
                    TaskbarDiag.Log($"pin: id '{a.Aumid}', file '{a.Exe}' -> '{NormalPath(a.Exe)}'");
        }

        /// <summary>Moves a pinned app to another place among the pins.</summary>
        public static void MovePin(TaskbarApp app, int toIndex)
        {
            if (app.Pin == null) return;
            var pins = TaskbarSettings.Pins;
            if (!pins.Remove(app.Pin)) return;
            pins.Insert(Math.Clamp(toIndex, 0, pins.Count), app.Pin);
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        /// <summary>Once: the apps pinned to Windows' own taskbar become Wibn's pins (from their shortcuts).</summary>
        private static void ImportWindowsPins()
        {
            var pins = new List<string>();
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                if (Directory.Exists(folder))
                {
                    foreach (var lnk in Directory.GetFiles(folder, "*.lnk").OrderBy(File.GetCreationTimeUtc))
                    {
                        var (target, aumid) = ShortcutInfo.Read(lnk);
                        if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(aumid)) continue;
                        if (target.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) && aumid.Length == 0) aumid = "Microsoft.Windows.Explorer";
                        string pin = MakePin(aumid, target);
                        if (!pins.Contains(pin)) pins.Add(pin);
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("taskbar pins import", ex); }
            TaskbarSettings.Pins = pins;
            TaskbarSettings.PinsImported = true;
        }

        /// <summary>
        /// Windows' taskbar pins, as Windows has them: its registry value lists every pin in its order, each as
        /// a shortcut to the pin's own shortcut file (in User Pinned\TaskBar, or ImplicitAppShortcuts for some
        /// apps such as Steam). Each of those files is read for the real program (MSI "advertised" shortcuts,
        /// like Photoshop's, through Windows Installer). The first import read only the TaskBar folder, and
        /// missed pins kept elsewhere or as advertised shortcuts; and a try before this one added the shortcut
        /// files themselves as pins (two buttons for one app). This puts Wibn's pins in Windows' order, keeps
        /// the ones you added in Wibn after them, and drops those wrong ones. Once.
        /// </summary>
        private static void ImportTaskbandPins()
        {
            var imported = ReadWindowsPins();
            if (imported.Count > 0)
            {
                var pins = new List<string>(imported);
                foreach (var old in TaskbarSettings.Pins)
                {
                    var (_, exe) = SplitPin(old);
                    if (exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;   // the wrong ones from before
                    if (!pins.Any(p => SamePin(p, old))) pins.Add(old);                       // added in Wibn: kept, after
                }
                TaskbarSettings.Pins = pins;
            }
            else
            {
                // Nothing readable there: at least the wrong ones go.
                TaskbarSettings.Pins = TaskbarSettings.Pins.Where(p => !SplitPin(p).exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            TaskbarSettings.TaskbandPinsImported = true;
            TaskbarDiag.Log($"pins from Windows' taskbar: {imported.Count} read");
        }

        /// <summary>Windows' own taskbar pins, in its order (see <see cref="ImportTaskbandPins"/> for how they're kept).</summary>
        private static List<string> ReadWindowsPins()
        {
            var imported = new List<string>();
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
                if (key?.GetValue("FavoritesResolve") is byte[] data)
                    foreach (var link in SplitLinks(data))
                    {
                        var (target, aumid) = ShortcutInfo.ReadBytes(link);
                        // It points to the pin's shortcut file: what that one opens is the app.
                        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                            (target, aumid) = ShortcutInfo.Read(target);
                        if (target.Length == 0 && aumid.Length == 0) continue;
                        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                        if (target.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) && aumid.Length == 0) aumid = "Microsoft.Windows.Explorer";
                        string pin = MakePin(aumid, target);
                        if (!imported.Any(p => SamePin(p, pin))) imported.Add(pin);
                    }
            }
            catch (Exception ex) { CrashLog.Write("taskbar pins import (registry)", ex); }

            return imported;
        }

        /// <summary>
        /// Pins changed on Windows' own taskbar since Wibn last looked (pinned while Wibn's taskbar was off, or before
        /// Wibn): what was pinned there since comes into Wibn's pins (at the end), what was unpinned there since goes.
        /// The ones that didn't change there stay as they are in Wibn (moved or taken away in Wibn: kept that way).
        /// The import above happened once, so pins made in Windows after it never showed; this compares with what
        /// Windows had the last time (<see cref="TaskbarSettings.WindowsPinsSeen"/>), each time the taskbar starts.
        /// </summary>
        private static void FollowWindowsPins()
        {
            var now = ReadWindowsPins();
            if (now.Count == 0) return;   // nothing readable: change nothing (and keep the last list)
            var seen = TaskbarSettings.WindowsPinsSeen;
            var pins = TaskbarSettings.Pins;
            bool changed = false;
            foreach (var pin in now)
                if (!seen.Any(s => SamePin(s, pin)) && !pins.Any(p => SamePin(p, pin))) { pins.Add(pin); changed = true; TaskbarDiag.Log("pinned on Windows' taskbar since: " + pin); }
            foreach (var gone in seen)
                if (!now.Any(n => SamePin(n, gone)))
                {
                    int i = pins.FindIndex(p => SamePin(p, gone));
                    if (i >= 0) { pins.RemoveAt(i); changed = true; TaskbarDiag.Log("unpinned on Windows' taskbar since: " + gone); }
                }
            if (changed) TaskbarSettings.Pins = pins;
            TaskbarSettings.WindowsPinsSeen = now;
        }

        /// <summary>Two pins for the same app (same ID, or same program file however it's written).</summary>
        private static bool SamePin(string a, string b)
        {
            var (ia, ea) = SplitPin(a);
            var (ib, eb) = SplitPin(b);
            if (ia.Length > 0 && ib.Length > 0) return ia.Equals(ib, StringComparison.OrdinalIgnoreCase);
            return ea.Length > 0 && eb.Length > 0 && NormalPath(ea).Equals(NormalPath(eb), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The shortcuts inside a block of bytes: each starts with a shortcut's header (size 0x4C + its class ID).</summary>
        private static List<byte[]> SplitLinks(byte[] data)
        {
            byte[] head = { 0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46 };
            var starts = new List<int>();
            for (int i = 0; i + head.Length <= data.Length; i++)
            {
                int j = 0;
                while (j < head.Length && data[i + j] == head[j]) j++;
                if (j == head.Length) starts.Add(i);
            }
            var links = new List<byte[]>();
            for (int k = 0; k < starts.Count; k++)
            {
                int end = k + 1 < starts.Count ? starts[k + 1] : data.Length;
                links.Add(data[starts[k]..end]);
            }
            return links;
        }

        // ---- Icons of apps that aren't running ------------------------------------------------------

        private static readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The app's icon when it has no window to take one from.</summary>
        public static void IconOf(TaskbarApp app, Action<ImageSource?> done)
        {
            if (app.Exe.Length > 0 && !app.Exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(app.Exe))
            {
                if (!_icons.TryGetValue(app.Exe, out var icon))
                {
                    icon = ExeIcon(app.Exe);
                    _icons[app.Exe] = icon;
                }
                done(icon);
                // That one is Windows' 32 px icon, blurry once it's drawn bigger (and at 125%/150%). The sharp
                // one (64 px, drawn by the Start menu's icon helper, kept on disk) replaces it once it's ready.
                string exe = app.Exe;
                StartMenu.Icon(exe, sharp => { if (sharp != null) { _icons[exe] = sharp; done(sharp); } });
            }
            else if (app.Aumid.Length > 0)
            {
                StartMenu.Icon(@"shell:AppsFolder\" + app.Aumid, img => Application.Current?.Dispatcher.BeginInvoke(new Action(() => done(img))));
            }
            else done(null);
        }

        private static ImageSource? ExeIcon(string exe)
        {
            try
            {
                var info = new SHFILEINFO();
                // The big (32 px) shell icon, as File Explorer shows it.
                if (SHGetFileInfo(exe, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /* SHGFI_ICON */) == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                    return null;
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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    }

    /// <summary>Reads a shortcut (.lnk): the program it opens and the AppUserModelID it gives it.</summary>
    internal static class ShortcutInfo
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint count);
            int GetAt(uint index, out PROPERTYKEY key);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            int Commit();
        }

        [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr pointer;
            [FieldOffset(16)] public IntPtr pad;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistStream
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            [PreserveSig] int Load(System.Runtime.InteropServices.ComTypes.IStream stream);
            void Save(System.Runtime.InteropServices.ComTypes.IStream stream, bool clearDirty);
            void GetSizeMax(out long size);
        }

        [DllImport("shlwapi.dll")] private static extern System.Runtime.InteropServices.ComTypes.IStream? SHCreateMemStream(byte[] data, uint size);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetShortcutTarget(string shortcut, System.Text.StringBuilder product, System.Text.StringBuilder feature, System.Text.StringBuilder component);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern int MsiGetComponentPath(string product, string component, System.Text.StringBuilder path, ref uint length);

        /// <summary>The program an advertised (Windows Installer) shortcut starts, or null.</summary>
        private static string? MsiTarget(string lnk)
        {
            try
            {
                var product = new System.Text.StringBuilder(39);
                var feature = new System.Text.StringBuilder(39);
                var component = new System.Text.StringBuilder(39);
                if (MsiGetShortcutTarget(lnk, product, feature, component) != 0) return null;
                uint length = 1024;
                var path = new System.Text.StringBuilder((int)length);
                int state = MsiGetComponentPath(product.ToString(), component.ToString(), path, ref length);
                // INSTALLSTATE_LOCAL (3) or _SOURCE (4): installed, path known
                return state is 3 or 4 && path.Length > 0 ? path.ToString() : null;
            }
            catch { return null; }
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

        /// <summary>A shortcut kept as bytes (Windows keeps the taskbar's pins this way too): the program, and the app's ID.</summary>
        public static (string target, string aumid) ReadBytes(byte[] data)
        {
            object? link = null;
            try
            {
                var stream = SHCreateMemStream(data, (uint)data.Length);
                if (stream == null) return ("", "");
                link = new ShellLink();
                if (((IPersistStream)link).Load(stream) != 0) return ("", "");
                return Describe(link);
            }
            catch { return ("", ""); }
            finally { if (link != null) Marshal.ReleaseComObject(link); }
        }

        public static (string target, string aumid) Read(string lnk)
        {
            object? link = null;
            try
            {
                link = new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var (target, aumid) = Describe(link);
                // An "advertised" shortcut (made by Windows Installer: Photoshop, Office…) points to the
                // installer's own files (an icon in C:\Windows\Installer…): the program is found through it.
                if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && MsiTarget(lnk) is string real) target = real;
                return (target, aumid);
            }
            catch { return ("", ""); }
            finally { if (link != null) Marshal.ReleaseComObject(link); }
        }

        private static (string target, string aumid) Describe(object link)
        {
            {
                var sb = new System.Text.StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string target = sb.ToString();
                string aumid = "";
                if (link is IPropertyStore store)
                {
                    var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                    if (store.GetValue(ref key, out var value) == 0)
                    {
                        try { if (value.vt == 31) aumid = Marshal.PtrToStringUni(value.pointer) ?? ""; }
                        finally { PropVariantClear(ref value); }
                    }
                }
                // A Store app (or anything in Windows' Apps folder) has no program file: its ID is in the item itself.
                if (aumid.Length == 0 && target.Length == 0)
                {
                    ((IShellLinkW)link).GetIDList(out IntPtr pidl);
                    if (pidl != IntPtr.Zero)
                    {
                        try
                        {
                            if (SHGetNameFromIDList(pidl, 0x80028000 /* SIGDN_DESKTOPABSOLUTEPARSING */, out IntPtr name) == 0)
                            {
                                string path = Marshal.PtrToStringUni(name) ?? "";
                                Marshal.FreeCoTaskMem(name);
                                // "::{4234D49B-…}\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" (the Apps folder) → the ID
                                if (path.StartsWith("::{4234D49B-0245-4DF3-B780-3893943456E1}\\", StringComparison.OrdinalIgnoreCase))
                                    aumid = path[(path.IndexOf('\\') + 1)..];
                                else if (path.Length > 2 && path[1] == ':') target = path;
                            }
                        }
                        finally { Marshal.FreeCoTaskMem(pidl); }
                    }
                }
                return (target, aumid);
            }
        }
    }
}
