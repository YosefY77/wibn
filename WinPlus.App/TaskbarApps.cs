using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// What Wibn's taskbar shows: the open windows (the same ones Windows' taskbar would
    /// show), grouped by app, and the pinned apps. Also their icons (from the shell, so
    /// Store apps get their real icon too) and switching to / minimizing / closing a window.
    /// </summary>
    internal static class TaskbarApps
    {
        /// <summary>One open window.</summary>
        public sealed class Win
        {
            public IntPtr Hwnd;
            public string Title = "";
            public string Exe = "";       // full path, lower case ("" if it couldn't be read)
            public string? Aumid;         // the app id the window says it belongs to
            public bool Uwp;              // a Store app (hosted by ApplicationFrameHost)
            public bool Packaged;         // an installed-from-a-package app (its id comes from its process)
            public string Key => Aumid ?? Exe;
            /// <summary>Opened (and its icon found) by its app id, not by its program.</summary>
            public bool ById => (Uwp || Packaged) && Aumid != null;
        }

        /// <summary>One button: a pinned app and/or the windows of one app.</summary>
        public sealed class Group
        {
            public string Key = "";
            public Pin? Pin;
            public readonly List<Win> Windows = new();
            public string Name = "";
            public string IconSource = "";   // a path or shell:AppsFolder\id for the icon
            public string Launch = "";       // what opens a new one
        }

        /// <summary>A pinned app: a shortcut (.lnk), a program (.exe) or a Store app (shell:AppsFolder\id).</summary>
        public sealed class Pin
        {
            public string Path = "";
            public string? Target;     // the program it opens, lower case
            public string? Aumid;
            public string Name = "";
        }

        // ---- Pins -------------------------------------------------------------------------------

        private const string Key = @"Software\WinPlus\CustomTaskbar";
        private static List<Pin>? _pins;

        public static List<Pin> Pins
        {
            get
            {
                if (_pins != null) return _pins;
                string[]? saved = null;
                bool packagedDone = false;
                try
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
                    saved = k?.GetValue("Pins") as string[];
                    packagedDone = k?.GetValue("PinsPackaged") is int done && done == 1;
                }
                catch { }
                saved ??= ImportWindowsPins();
                if (!packagedDone)
                {
                    // Store / packaged apps pinned to Windows' taskbar (they aren't shortcuts): once.
                    var withPackaged = saved.ToList();
                    AddPackagedPins(withPackaged);
                    saved = withPackaged.ToArray();
                    try { using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key); k.SetValue("PinsPackaged", 1); } catch { }
                }
                // A pin that isn't on this PC (e.g. settings brought in from another PC) is dropped: it only showed
                // up as an empty button. Network paths (maybe just offline now) stay.
                var all = saved.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var here = all.Where(OnThisPc).ToList();
                // Most of them aren't here: the list came from another PC (settings brought in before they left the
                // pins out) and replaced this PC's own. This PC's pins come back from Windows' own taskbar.
                if (all.Count - here.Count >= Math.Max(1, here.Count))
                {
                    var mine = ImportWindowsPins().ToList();
                    AddPackagedPins(mine);
                    here = here.Concat(mine.Where(OnThisPc)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    CrashLog.Note($"taskbar pins: {all.Count - here.Count} from another PC left out, this PC's taken from Windows");
                }
                // Once: settings brought in from another PC (before they left the pins out) replaced this PC's own
                // pins, and those pinned on Wibn's taskbar are nowhere else. They're in the backup kept at that moment.
                bool fromBackup = false;
                try
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                    if (k.GetValue("PinsFromBackup") is not int seen || seen != 1)
                    {
                        k.SetValue("PinsFromBackup", 1);
                        var back = SettingsTransfer.BackupPins().Where(OnThisPc).Where(p => !here.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                        if (back.Count > 0)
                        {
                            here.AddRange(back);
                            fromBackup = true;
                            CrashLog.Note($"taskbar pins: {back.Count} brought back from the settings backup");
                        }
                    }
                }
                catch (Exception ex) { CrashLog.Write("taskbar pins backup", ex); }
                _pins = here.Select(MakePin).ToList();
                if (saved.Length > 0 || fromBackup) SavePins();
                return _pins;
            }
        }

        /// <summary>Is this pin on this PC: its file or folder there, its Store app installed (network paths: yes).</summary>
        private static bool OnThisPc(string p)
        {
            if (p.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return DisplayName(p) != null;
            if (p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"\\")) return true;
            return System.IO.File.Exists(p) || System.IO.Directory.Exists(p);
        }

        /// <summary>
        /// Wibn's taskbar was turned on: every app pinned to Windows' taskbar that isn't on Wibn's yet is pinned there
        /// too (after the ones it has). Nothing is taken off.
        /// </summary>
        public static void TakeInWindowsPins()
        {
            try
            {
                var current = (Directory.Exists(WindowsPinsDir) ? Directory.GetFiles(WindowsPinsDir, "*.lnk") : Array.Empty<string>()).ToList();
                current.AddRange(ImplicitWindowsPins(TaskbandBlob()));
                foreach (var (aumid, _) in WindowsPackagedPins())
                {
                    string path = @"shell:AppsFolder\" + aumid;
                    if (DisplayName(path) != null) current.Add(path);
                }
                var pins = Pins;
                int added = 0;
                foreach (var path in current)
                {
                    if (!OnThisPc(path) || pins.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                    var pin = MakePin(path);
                    if (pins.Any(p => SamePinnedApp(p, pin))) continue;   // the same app pinned another way
                    pins.Add(pin);
                    added++;
                }
                // What Windows has now counts as seen (so the follow-up below doesn't take it in twice).
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("SeenWindowsPins", current.ToArray(), Microsoft.Win32.RegistryValueKind.MultiString);
                    k.SetValue("SeenHasImplicit", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }
                if (added > 0) { SavePins(); CrashLog.Note($"taskbar pins: {added} taken in from Windows' taskbar"); }
            }
            catch (Exception ex) { CrashLog.Write("take in windows pins", ex); }
        }

        // ---- Following Windows' pins --------------------------------------------------------------

        private static DateTime _lastSync = DateTime.MinValue;
        private static string _lastSyncSig = "";

        private static string WindowsPinsDir => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        private static string ImplicitPinsDir => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\ImplicitAppShortcuts");

        /// <summary>
        /// Apps with their own app id (Steam…) are pinned from a shortcut Windows keeps in
        /// "ImplicitAppShortcuts\{hash}\", not in the TaskBar folder. That folder also holds shortcuts
        /// that aren't pinned, so only the ones Windows' pin list names count.
        /// </summary>
        private static List<string> ImplicitWindowsPins(byte[]? blob)
        {
            var list = new List<string>();
            try
            {
                if (blob == null || !Directory.Exists(ImplicitPinsDir)) return list;
                var texts = new[]
                {
                    System.Text.Encoding.Unicode.GetString(blob),
                    System.Text.Encoding.Unicode.GetString(blob, 1, blob.Length - 1),
                };
                foreach (var sub in Directory.GetDirectories(ImplicitPinsDir))
                {
                    string hash = Path.GetFileName(sub);
                    foreach (var lnk in Directory.GetFiles(sub, "*.lnk"))
                    {
                        string name = Path.GetFileName(lnk);
                        foreach (var t in texts)
                        {
                            int at = t.IndexOf(hash, StringComparison.OrdinalIgnoreCase);
                            int n = at < 0 ? -1 : t.IndexOf(name, at, StringComparison.OrdinalIgnoreCase);
                            if (n >= 0 && n - at < 400) { list.Add(lnk); break; }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static byte[]? TaskbandBlob()
        {
            try
            {
                using var tb = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
                return tb?.GetValue("Favorites") as byte[];
            }
            catch { return null; }
        }

        private static bool IsImplicitPin(string p) =>
            p.StartsWith(ImplicitPinsDir + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// An app pinned to Windows' taskbar later on ("Pin to taskbar" in Start or a right-click menu)
        /// shows up here too; one unpinned there goes away here. Pins added or removed only on Wibn's
        /// bar are left alone. Cheap: only looks again when Windows' list changed.
        /// </summary>
        private static void SyncWindowsPins()
        {
            if ((DateTime.Now - _lastSync).TotalSeconds < 1.5) return;
            _lastSync = DateTime.Now;
            try
            {
                string dir = WindowsPinsDir;
                byte[]? blob = TaskbandBlob();
                var lnks = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.lnk") : Array.Empty<string>();
                string sig = string.Join("|", lnks.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) + "#" +
                             (blob == null ? "" : Convert.ToBase64String(System.Security.Cryptography.SHA1.HashData(blob)));
                if (sig == _lastSyncSig) return;
                _lastSyncSig = sig;

                // What Windows has pinned now.
                var current = new List<string>(lnks);
                current.AddRange(ImplicitWindowsPins(blob));
                foreach (var (aumid, _) in WindowsPackagedPins())
                {
                    string path = @"shell:AppsFolder\" + aumid;
                    if (DisplayName(path) != null) current.Add(path);
                }

                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                var seen = k.GetValue("SeenWindowsPins") as string[];
                k.SetValue("SeenWindowsPins", current.ToArray(), Microsoft.Win32.RegistryValueKind.MultiString);
                bool hadImplicit = k.GetValue("SeenHasImplicit") is int;
                k.SetValue("SeenHasImplicit", 1, Microsoft.Win32.RegistryValueKind.DWord);
                if (seen == null) return;   // the first time: what's there was already taken in
                var seenSet = new HashSet<string>(seen, StringComparer.OrdinalIgnoreCase);
                // Versions before 2.7 didn't count the implicit pins (Steam games…) as seen: the first time after the
                // update they count as seen now, not as new pins (one taken off Wibn's bar on purpose stays off).
                if (!hadImplicit) foreach (var path in current) if (IsImplicitPin(path)) seenSet.Add(path);
                var curSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);

                bool changed = false;
                var pins = Pins;
                foreach (var path in current)
                {
                    if (seenSet.Contains(path)) continue;
                    if (pins.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                    var pin = MakePin(path);
                    // The same app may already be pinned another way (its program, or its app id).
                    if (pins.Any(p => SamePinnedApp(p, pin))) continue;
                    pins.Add(pin);
                    changed = true;
                }
                // Unpinned from Windows: a shortcut that's gone would be broken anyway. Store apps only
                // when Windows' list was really read (it's taken out of binary data).
                bool packagedRead = current.Any(p => p.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase));
                foreach (var gone in seen.Where(p => !curSet.Contains(p)))
                {
                    bool isLnk = gone.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                    if (!isLnk && !packagedRead) continue;
                    // An implicit shortcut stays on disk after it's unpinned: Windows' list decides.
                    if (isLnk && File.Exists(gone) && !(IsImplicitPin(gone) && blob != null)) continue;
                    var pin = pins.FirstOrDefault(p => string.Equals(p.Path, gone, StringComparison.OrdinalIgnoreCase));
                    if (pin != null) { pins.Remove(pin); changed = true; }
                }
                if (changed) SavePins();
            }
            catch (Exception ex) { CrashLog.Write("taskbar pin sync", ex); }
        }

        private static bool SamePinnedApp(Pin a, Pin b)
        {
            if (a.Aumid != null && b.Aumid != null && string.Equals(a.Aumid, b.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
            return a.Target != null && b.Target != null && a.Target.EndsWith(".exe") && a.Target == b.Target;
        }

        public static void SavePins()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue("Pins", (_pins ?? new()).Select(p => p.Path).ToArray(), Microsoft.Win32.RegistryValueKind.MultiString);
            }
            catch { }
        }

        /// <summary>The first time: the apps already pinned to Windows' taskbar.</summary>
        private static string[] ImportWindowsPins()
        {
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                if (!Directory.Exists(dir)) return Array.Empty<string>();
                var files = Directory.GetFiles(dir, "*.lnk").ToList();
                files.AddRange(ImplicitWindowsPins(TaskbandBlob()));
                // File Explorer first, like on Windows' own taskbar.
                files.Sort((a, b) =>
                {
                    bool ea = IsExplorerLink(a), eb = IsExplorerLink(b);
                    return ea != eb ? (ea ? -1 : 1) : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                });
                return files.ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        private static bool IsExplorerLink(string lnk)
        {
            var (target, aumid) = LinkInfo(lnk);
            return (target ?? "").EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(aumid, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Windows keeps Store / packaged apps pinned to its taskbar (Claude, Terminal...) in the registry,
        /// not as shortcuts: their ids, each with the shortcut pinned just before it (null if first).
        /// </summary>
        private static List<(string Aumid, string? After)> WindowsPackagedPins()
        {
            var list = new List<(string, string?)>();
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
                if (k?.GetValue("Favorites") is not byte[] blob) return list;
                var token = new System.Text.RegularExpressions.Regex(
                    @"[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}![A-Za-z0-9.\-]+|[^\x00-\x1f\\/:*?""<>|]+\.lnk");
                // The text can start on an odd byte, so read it both ways.
                for (int shift = 0; shift < 2; shift++)
                {
                    // Each reading on its own: a name read the other way round is just noise.
                    string text = System.Text.Encoding.Unicode.GetString(blob, shift, blob.Length - shift);
                    string? last = null;
                    foreach (System.Text.RegularExpressions.Match m in token.Matches(text))
                    {
                        string t = m.Value;
                        if (t.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) last = t;
                        else if (!list.Any(x => string.Equals(x.Item1, t, StringComparison.OrdinalIgnoreCase))) list.Add((t, last));
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>Adds Windows' pinned packaged apps that aren't pinned here yet (once), next to their old neighbors.</summary>
        private static void AddPackagedPins(List<string> pins)
        {
            foreach (var (aumid, after) in WindowsPackagedPins())
            {
                string path = @"shell:AppsFolder\" + aumid;
                if (pins.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) continue;
                if (DisplayName(path) == null) continue;   // not installed any more
                int at = 0;
                if (after != null)
                {
                    // The name may carry stray letters in front (it's read out of binary data).
                    int i = pins.FindIndex(p => p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
                                               after.EndsWith(System.IO.Path.GetFileName(p), StringComparison.OrdinalIgnoreCase));
                    if (i >= 0) at = i + 1;
                }
                pins.Insert(at, path);
            }
        }

        public static Pin MakePin(string path)
        {
            var pin = new Pin { Path = path };
            if (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            {
                pin.Aumid = path.Substring(@"shell:AppsFolder\".Length);
                pin.Name = DisplayName(path) ?? pin.Aumid;
                pin.Target = AumidPath(pin.Aumid);   // a normal program listed in Start by its path
            }
            else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var (target, aumid) = LinkInfo(path);
                pin.Target = PlainPath(target) ?? AumidPath(aumid);
                if (string.Equals(aumid, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
                    pin.Target = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe").ToLowerInvariant();
                pin.Aumid = aumid;
                pin.Name = System.IO.Path.GetFileNameWithoutExtension(path);
            }
            else
            {
                pin.Target = path.ToLowerInvariant();
                pin.Name = FileDescription(path) ?? System.IO.Path.GetFileNameWithoutExtension(path);
            }
            return pin;
        }

        public static bool IsPinned(Group g) => g.Pin != null;

        public static void PinGroup(Group g)
        {
            if (g.Pin != null) return;
            var w = g.Windows.FirstOrDefault();
            if (w == null) return;
            string path = w.ById ? @"shell:AppsFolder\" + w.Aumid : w.Exe;
            if (string.IsNullOrEmpty(path)) return;
            var pin = MakePin(path);
            if (!w.ById) pin.Aumid ??= w.Aumid;
            Pins.Add(pin);
            SavePins();
        }

        public static void AddPin(string path)
        {
            if (Pins.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))) return;
            Pins.Add(MakePin(path));
            SavePins();
        }

        public static void Unpin(Pin pin)
        {
            Pins.Remove(pin);
            SavePins();
        }

        public static void MovePin(Pin pin, int index)
        {
            var list = Pins;
            if (!list.Remove(pin)) return;
            list.Insert(Math.Clamp(index, 0, list.Count), pin);
            SavePins();
        }

        // ---- Windows ----------------------------------------------------------------------------

        private static readonly Dictionary<IntPtr, Win> _known = new();
        private static readonly int _myPid = Environment.ProcessId;

        /// <summary>Our own bar and preview windows: never shown as apps.</summary>
        public static readonly HashSet<IntPtr> Ours = new();

        /// <summary>The open windows, in the order they first appeared.</summary>
        public static List<Win> OpenWindows()
        {
            var seen = new List<IntPtr>();
            EnumWindows((h, _) => { if (Shows(h)) seen.Add(h); return true; }, IntPtr.Zero);

            var alive = new HashSet<IntPtr>(seen);
            foreach (var dead in _known.Keys.Where(h => !alive.Contains(h)).ToList()) _known.Remove(dead);

            var result = new List<Win>();
            // Keep the old order; new windows go at the end.
            foreach (var w in _known.Values) w.Title = Title(w.Hwnd);
            foreach (var h in seen)
            {
                if (_known.ContainsKey(h)) continue;
                _known[h] = Describe(h);
            }
            result.AddRange(_known.Values);
            return result;
        }

        /// <summary>The buttons: pins first (in their order), then the other running apps.</summary>
        public static List<Group> Groups()
        {
            SyncWindowsPins();
            var groups = new List<Group>();
            var byKey = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
            foreach (var pin in Pins)
            {
                var g = new Group
                {
                    Key = "pin:" + pin.Path, Pin = pin, Name = pin.Name,
                    IconSource = pin.Path, Launch = pin.Path,
                };
                groups.Add(g);
            }
            foreach (var w in OpenWindows())
            {
                // Its own pin first (same app id), then the pin of the same program.
                var pinned = groups.FirstOrDefault(g => g.Pin != null && SameId(g.Pin, w))
                          ?? groups.FirstOrDefault(g => g.Pin != null && Matches(g.Pin, w));
                if (pinned != null) { pinned.Windows.Add(w); continue; }
                if (!byKey.TryGetValue(w.Key, out var g2))
                {
                    g2 = new Group
                    {
                        Key = w.Key,
                        Name = w.ById ? (DisplayName(@"shell:AppsFolder\" + w.Aumid) ?? w.Title)
                                     : (FileDescription(w.Exe) ?? System.IO.Path.GetFileNameWithoutExtension(w.Exe)),
                        IconSource = w.ById ? @"shell:AppsFolder\" + w.Aumid : w.Exe,
                        Launch = w.ById ? @"shell:AppsFolder\" + w.Aumid : w.Exe,
                    };
                    byKey[w.Key] = g2;
                    groups.Add(g2);
                }
                g2.Windows.Add(w);
            }
            // In the order they were dragged into (pinned and open apps mixed, as on Windows' taskbar); ones that
            // weren't there then (just opened, just pinned) after them. (OrderBy keeps the rest in their order.)
            if (_order.Count > 0)
                groups = groups.OrderBy(g => { int i = _order.FindIndex(k => string.Equals(k, g.Key, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).ToList();
            return groups;
        }

        // The buttons' order as dragged on the bar, pinned and open apps together (until Wibn restarts, like
        // Windows' own taskbar; the pins' own order is saved too, see MovePin).
        private static readonly List<string> _order = new();

        /// <summary>An app was dragged: the bar's buttons are in this order now.</summary>
        public static void SetOrder(IEnumerable<string> keys)
        {
            var now = keys.ToList();
            // Apps on another bar (another screen) keep their place after these.
            now.AddRange(_order.Where(k => !now.Contains(k, StringComparer.OrdinalIgnoreCase)));
            _order.Clear();
            _order.AddRange(now);
        }

        private static bool SameId(Pin pin, Win w) =>
            pin.Aumid != null && w.Aumid != null && string.Equals(pin.Aumid, w.Aumid, StringComparison.OrdinalIgnoreCase);

        /// <summary>Is this window the pinned app's (so it goes on the pin, not on a second button)?</summary>
        private static bool Matches(Pin pin, Win w)
        {
            if (SameId(pin, w)) return true;
            if (pin.Aumid != null && w.Aumid != null)
            {
                // Different app ids: only the same app with a longer id (e.g. "Chrome" and
                // "Chrome.UserData.Profile1"), never a web app made with it ("…_crx_…").
                if (!w.Aumid.StartsWith(pin.Aumid + ".", StringComparison.OrdinalIgnoreCase) ||
                    w.Aumid.Contains("_crx_", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (w.Exe.Length == 0) return false;
            if (pin.Target != null)
            {
                if (pin.Target == w.Exe) return true;
                // A launcher next to the program (Discord's Update.exe opens app-1.2\Discord.exe).
                string dir = Path.GetDirectoryName(pin.Target) ?? "";
                if (OwnFolder(dir) && w.Exe.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) &&
                    pin.Target.EndsWith("update.exe")) return true;
                if (pin.Target.EndsWith(".exe")) return false;
            }
            // No program to compare (an installer's shortcut): the same name.
            string pinName = pin.Name.Trim();
            return pinName.Length > 2 && (
                string.Equals(FileDescription(w.Exe), pinName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileNameWithoutExtension(w.Exe), pinName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>A program's own folder, not a shared one (Windows, Program Files, AppData…).</summary>
        private static bool OwnFolder(string dir)
        {
            if (dir.Length < 4) return false;
            string[] shared =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            };
            foreach (var s in shared)
            {
                if (s.Length == 0) continue;
                if (string.Equals(dir, s, StringComparison.OrdinalIgnoreCase)) return false;
                if (s == shared[0] && dir.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        /// <summary>A shortcut's target as a full path, lower case ("{known folder}\..." resolved; a shell name like "File Explorer" gives null).</summary>
        internal static string? PlainPath(string? target)
        {
            if (string.IsNullOrEmpty(target)) return null;
            if (target.StartsWith("{")) return AumidPath(target);
            return System.IO.Path.IsPathRooted(target) ? target.ToLowerInvariant() : null;
        }

        /// <summary>
        /// Normal programs in Start have their path as app id, sometimes with a known folder in front
        /// ("{6D809377-…}\Google\Chrome\Application\chrome.exe"): the program's full path, lower case.
        /// </summary>
        internal static string? AumidPath(string? aumid)
        {
            if (string.IsNullOrEmpty(aumid) || !aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                if (aumid.StartsWith("{") && aumid.IndexOf('}') is int end and > 0 && Guid.TryParse(aumid.Substring(0, end + 1), out var id))
                {
                    if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) != 0) return null;
                    try { return Path.Combine(Marshal.PtrToStringUni(p)!, aumid.Substring(end + 1).TrimStart('\\')).ToLowerInvariant(); }
                    finally { Marshal.FreeCoTaskMem(p); }
                }
                return Path.IsPathRooted(aumid) ? aumid.ToLowerInvariant() : null;
            }
            catch { return null; }
        }

        /// <summary>A packaged app's id, from its process (null for normal programs).</summary>
        private static string? ProcessAumid(uint pid)
        {
            IntPtr p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (p == IntPtr.Zero) return null;
            try
            {
                int len = 512;
                var sb = new StringBuilder(len);
                return GetApplicationUserModelId(p, ref len, sb) == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            catch { return null; }
            finally { CloseHandle(p); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

        [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        /// <summary>Would Windows' taskbar show this window?</summary>
        private static bool Shows(IntPtr h)
        {
            if (!IsWindowVisible(h) || Ours.Contains(h)) return false;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            IntPtr owner = GetWindow(h, GW_OWNER);
            bool app = (ex & WS_EX_APPWINDOW) != 0;
            if (!app)
            {
                if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return false;
                if (owner != IntPtr.Zero) return false;
            }
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
            string cls = ClassOf(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow") return false;
            if (GetWindowTextLength(h) == 0) return false;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == _myPid && !IsOurMainWindow(h)) return false;
            return true;
        }

        private static bool IsOurMainWindow(IntPtr h) =>
            Application.Current?.MainWindow is { } m && new System.Windows.Interop.WindowInteropHelper(m).Handle == h;

        private static Win Describe(IntPtr h)
        {
            var w = new Win { Hwnd = h, Title = Title(h), Aumid = WindowAumid(h) };
            GetWindowThreadProcessId(h, out uint pid);
            w.Exe = ProcessPath(pid).ToLowerInvariant();
            if (ClassOf(h) == "ApplicationFrameWindow" || w.Exe.EndsWith(@"\applicationframehost.exe"))
            {
                w.Uwp = true;
                // The real app runs in a child window's process.
                IntPtr child = FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (child != IntPtr.Zero)
                {
                    GetWindowThreadProcessId(child, out uint cpid);
                    string real = ProcessPath(cpid).ToLowerInvariant();
                    if (real.Length > 0) w.Exe = real;
                }
            }
            if (w.Aumid == null && ProcessAumid(pid) is { } id) { w.Aumid = id; w.Packaged = true; }
            if (!w.Uwp) w.Exe = MainProgram(pid, w.Exe);
            return w;
        }

        /// <summary>
        /// Some apps draw their window from a helper program (Steam's window is steamwebhelper.exe,
        /// started by steam.exe): the app is the program that started it, if that sits in a folder
        /// above the helper's. Its name, icon and what opens it come from there.
        /// </summary>
        private static string MainProgram(uint pid, string exe)
        {
            if (exe.Length == 0 || !Path.GetFileNameWithoutExtension(exe).Contains("helper")) return exe;
            try
            {
                uint parent = ParentPid(pid);
                if (parent == 0) return exe;
                string main = ProcessPath(parent).ToLowerInvariant();
                string dir = Path.GetDirectoryName(main) ?? "";
                if (main.Length == 0 || main == exe || !OwnFolder(dir) || !exe.StartsWith(dir + "\\")) return exe;
                return main;
            }
            catch { return exe; }
        }

        private static uint ParentPid(uint pid)
        {
            IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                    if (e.th32ProcessID == pid) return e.th32ParentProcessID;
                return 0;
            }
            finally { CloseHandle(snap); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);

        public static string Title(IntPtr h)
        {
            int n = GetWindowTextLength(h);
            if (n <= 0) return "";
            var sb = new StringBuilder(n + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static readonly Dictionary<uint, string> _paths = new();

        public static string ProcessPathOf(uint pid) => ProcessPath(pid);

        private static string ProcessPath(uint pid)
        {
            string? p;
            lock (_paths) if (_paths.TryGetValue(pid, out p)) return p;   // also used by the tray thread
            p = "";
            IntPtr hp = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(hp, 0, sb, ref len)) p = sb.ToString();
                CloseHandle(hp);
            }
            lock (_paths)
            {
                if (_paths.Count > 500) _paths.Clear();
                _paths[pid] = p;
            }
            return p;
        }

        // ---- Doing things -----------------------------------------------------------------------

        public static IntPtr Foreground() => GetForegroundWindow();

        public static bool IsMinimized(IntPtr h) => IsIconic(h);

        /// <summary>Brings a window to the front (restoring it if it's minimized).</summary>
        public static void Activate(IntPtr h)
        {
            // Start (or search) open: it closes first, like a click on Windows' own taskbar, so the
            // window comes up on its own (and over a full-screen app the bar goes away with Start).
            if (CustomTaskbar.IsStartOrSearch(GetForegroundWindow()))
            {
                keybd_event(VK_ESCAPE, 0, 0, UIntPtr.Zero);
                keybd_event(VK_ESCAPE, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                // Wait for it to really close, or it hands the front back to the old window after ours.
                for (int i = 0; i < 25 && CustomTaskbar.IsStartOrSearch(GetForegroundWindow()); i++)
                    System.Threading.Thread.Sleep(10);
            }
            IntPtr before = GetForegroundWindow();
            if (IsIconic(h))
            {
                GlassCalm.Now();
                // Wibn gets the last input first (a tap of Alt), so the restore itself may bring the window to the
                // front: restored without that, Windows sometimes left it down (or up but behind the others).
                TapAlt();
                AllowSetForegroundWindow(ASFW_ANY);
                ShowWindow(h, SW_RESTORE);
                // An app running as administrator (or some store apps): Windows refuses that to Wibn, but lets
                // Alt+Tab's own way through, and that brings it back to the front as well.
                if (IsIconic(h)) SwitchToThisWindow(h, true);
                CheckShown(h, before);   // and looked at again a moment later: once in a while it still stayed down
                if (IsIconic(h)) return;
            }
            // Above every window right away, even if Windows refuses to give it the keyboard
            // (a short "always on top" and back; skipped for windows that are on top by themselves).
            bool topmost = ((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
            if (!topmost)
            {
                SetWindowPosApps(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_RAISE);
                SetWindowPosApps(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_RAISE);
            }
            if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
            TapAlt();
            if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
            // Borrow the front window's input for a moment.
            uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (attached) AttachThreadInput(me, front, false);
            // Last: what Alt+Tab itself uses.
            if (GetForegroundWindow() != h) SwitchToThisWindow(h, true);
        }

        /// <summary>
        /// Windows only lets the app that got the last input change the front window, and Wibn's bar never takes
        /// the focus. A tap of Alt counts as Wibn's input (an empty key isn't always enough); Alt down and up
        /// together opens no menu.
        /// </summary>
        private static void TapAlt()
        {
            keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
            keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        /// <summary>
        /// A minimized window brought up from the bar is looked at again a little later: if it's still minimized,
        /// or came up but stayed behind (the front window is still the one from before the click), it's brought up
        /// once more. A different window in front by then (the user went on to something else) is left alone.
        /// </summary>
        private static void CheckShown(IntPtr h, IntPtr before)
        {
            int tries = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) =>
            {
                tries++;
                if (!IsWindow(h)) { timer.Stop(); return; }
                IntPtr fg = GetForegroundWindow();
                if (fg == h && !IsIconic(h)) { timer.Stop(); return; }
                if (fg != before && fg != IntPtr.Zero && !Ours.Contains(fg) && fg != h) { timer.Stop(); return; }
                CrashLog.Note($"taskbar: window still not up after a click (try {tries}, minimized: {IsIconic(h)})");
                if (IsIconic(h))
                {
                    TapAlt();
                    ShowWindow(h, SW_RESTORE);
                    if (IsIconic(h)) SwitchToThisWindow(h, true);
                }
                if (!IsIconic(h) && GetForegroundWindow() != h)
                {
                    TapAlt();
                    if (!SetForegroundWindow(h) || GetForegroundWindow() != h) SwitchToThisWindow(h, true);
                }
                if (tries >= 2) timer.Stop();
            };
            timer.Start();
        }

        /// <summary>
        /// After opening an app from the bar: Windows often puts its new window behind the others
        /// (Wibn's bar never has the focus, so the app isn't allowed to come forward by itself).
        /// The first new window that shows within a few seconds is brought to the front.
        /// </summary>
        private static void FrontWhenItOpens()
        {
            var before = new HashSet<IntPtr>();
            EnumWindows((h, _) => { if (Shows(h)) before.Add(h); return true; }, IntPtr.Zero);
            var started = DateTime.Now;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (_, _) =>
            {
                if ((DateTime.Now - started).TotalSeconds > 10) { timer.Stop(); return; }
                IntPtr found = IntPtr.Zero;
                EnumWindows((h, _) =>
                {
                    if (!before.Contains(h) && Shows(h)) { found = h; return false; }   // EnumWindows goes top to bottom
                    return true;
                }, IntPtr.Zero);
                if (found == IntPtr.Zero) return;
                timer.Stop();
                if (GetForegroundWindow() != found) Activate(found);
            };
            timer.Start();
        }

        /// <summary>
        /// Unread messages an app shows in its window's name: "(3) …" is 3, "• …" is some (0).
        /// Discord, browsers, WhatsApp and many others do this. -1: nothing new.
        /// </summary>
        public static int Unread(string title)
        {
            if (string.IsNullOrEmpty(title)) return -1;
            var t = title.TrimStart('‎', '‏', ' ');
            if (t.StartsWith("•") || t.StartsWith("●")) return 0;
            if (t.Length > 2 && t[0] == '(')
            {
                int close = t.IndexOf(')');
                if (close > 1 && close <= 6 && int.TryParse(t.AsSpan(1, close - 1).ToString().TrimEnd('+'), out int n) && n > 0) return n;
            }
            return -1;
        }

        /// <summary>The icon in white and a little see-through (the "white icons" look); bright parts stay brighter.</summary>
        public static ImageSource? Whiten(ImageSource? src) => Tint(src, Colors.White);

        /// <summary>The icon in one color (its shape and shading kept, by how light each part was): "white icons" in
        /// the text color chosen for the bars.</summary>
        public static ImageSource? Tint(ImageSource? src, Color color)
        {
            if (src is not BitmapSource b) return src;
            try
            {
                var conv = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, hgt = conv.PixelHeight, stride = w * 4;
                var px = new byte[stride * hgt];
                conv.CopyPixels(px, stride, 0);
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    if (a == 0) continue;
                    double lum = (0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2]) / 255.0;
                    px[i] = color.B; px[i + 1] = color.G; px[i + 2] = color.R;
                    px[i + 3] = (byte)Math.Round(a * (0.5 + 0.5 * lum) * 0.88);
                }
                var o = BitmapSource.Create(w, hgt, b.DpiX > 0 ? b.DpiX : 96, b.DpiY > 0 ? b.DpiY : 96, PixelFormats.Bgra32, null, px, stride);
                o.Freeze();
                return o;
            }
            catch { return src; }
        }

        /// <summary>Brings all these windows up over every other app's (restoring the minimized ones), the first one in front.</summary>
        public static void ShowAll(List<IntPtr> windows)
        {
            if (windows.Count == 0) return;
            GlassCalm.Now();
            for (int i = windows.Count - 1; i >= 1; i--)
            {
                var h = windows[i];
                if (IsIconic(h) && !ShowWindow(h, SW_SHOWNOACTIVATE) && IsIconic(h))
                    PostMessage(h, WM_SYSCOMMAND, (IntPtr)SC_RESTORE, IntPtr.Zero);   // an administrator's window
                // A plain "to the top" is refused to Wibn for another app's window that isn't in front (it stayed
                // behind the others): a short "always on top" and back, as for the one that gets the keyboard.
                if (((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) continue;
                SetWindowPosApps(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_RAISE);
                SetWindowPosApps(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_RAISE);
            }
            Activate(windows[0]);
        }

        /// <summary>
        /// Are these windows all up, over every other app's window (none minimized, and the top windows on the
        /// screen are theirs)? Then a click on their button minimizes them; otherwise it brings them all up.
        /// </summary>
        public static bool AllOnTop(List<IntPtr> windows)
        {
            if (windows.Count == 0 || windows.Any(IsIconic)) return false;
            var mine = new HashSet<IntPtr>(windows);
            int seen = 0;
            bool onTop = true;
            EnumWindows((h, _) =>   // top to bottom
            {
                if (!Shows(h) || IsIconic(h) || ((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) return true;
                if (!mine.Contains(h)) { onTop = false; return false; }   // another app's window above one of them
                return ++seen < mine.Count;
            }, IntPtr.Zero);
            return onTop;
        }

        public static void Minimize(IntPtr h) { GlassCalm.Now(); PostMessage(h, WM_SYSCOMMAND, (IntPtr)SC_MINIMIZE, IntPtr.Zero); }

        public static void Close(IntPtr h) => PostMessage(h, WM_SYSCOMMAND, (IntPtr)SC_CLOSE, IntPtr.Zero);

        public static void Launch(string what)
        {
            if (string.IsNullOrEmpty(what)) return;
            AllowSetForegroundWindow(ASFW_ANY);
            FrontWhenItOpens();
            try
            {
                // Explorer starts it, so it isn't Wibn's child (Task Manager would count it as part of Wibn).
                ShellLauncher.Open(what);
            }
            catch (Exception ex) { CrashLog.Write("taskbar launch", ex); }
        }

        // ---- Icons ------------------------------------------------------------------------------

        private static readonly Dictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);
        // Icons Windows didn't give (busy at startup, the app still installing…): asked again after a few seconds,
        // not kept as "none" for good (the button stayed empty until Wibn restarted).
        private static readonly Dictionary<string, long> _iconMissed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The icon of a program, shortcut or Store app (cached).</summary>
        public static ImageSource? Icon(string source, IntPtr windowFallback = default)
        {
            if (string.IsNullOrEmpty(source)) return WindowIcon(windowFallback);
            if (_icons.TryGetValue(source, out var cached)) return cached;
            if (_iconMissed.TryGetValue(source, out long at) && Environment.TickCount64 - at < 5000) return WindowIcon(windowFallback);
            ImageSource? img = null;
            try { img = ShellImage(source, 64); } catch { }
            if (img == null)
            {
                if (_iconMissed.Count >= 200) _iconMissed.Clear();
                _iconMissed[source] = Environment.TickCount64;
                return WindowIcon(windowFallback);
            }
            _iconMissed.Remove(source);
            if (_icons.Count >= 200) _icons.Clear();   // a limit: icons still in use are taken again when needed
            _icons[source] = img;
            return img;
        }

        private static ImageSource? WindowIcon(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            try
            {
                SendMessageTimeout(h, WM_GETICON, (IntPtr)ICON_BIG, IntPtr.Zero, SMTO_ABORTIFHUNG, 100, out IntPtr icon);
                if (icon == IntPtr.Zero) icon = GetClassLongPtr(h, GCLP_HICON);
                if (icon == IntPtr.Zero) return null;
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        internal static ImageSource? ShellImage(string path, int size)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IShellItemImageFactory factory) != 0 || factory == null) return null;
            try
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out IntPtr hbmp) != 0 || hbmp == IntPtr.Zero)
                    return null;
                try { return FromHBitmap(hbmp); }
                finally { DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }

        /// <summary>A shell bitmap with its see-through parts kept (WPF's own way loses them).</summary>
        private static BitmapSource? FromHBitmap(IntPtr hbmp)
        {
            var bm = new BITMAP();
            if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var pixels = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbmp, 0, (uint)h, pixels, ref bi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
            src.Freeze();
            return src;
        }

        // ---- Names ------------------------------------------------------------------------------

        private static readonly Dictionary<string, string?> _names = new(StringComparer.OrdinalIgnoreCase);

        private static string? FileDescription(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return null;
            if (_names.TryGetValue(exe, out var n)) return n;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                n = string.IsNullOrWhiteSpace(v.FileDescription) ? null : v.FileDescription.Trim();
            }
            catch { n = null; }
            _names[exe] = n;
            return n;
        }

        private static string? DisplayName(string parsingName)
        {
            if (_names.TryGetValue(parsingName, out var n)) return n;
            n = null;
            try
            {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out IShellItem item) == 0 && item != null)
                {
                    if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out IntPtr p) == 0 && p != IntPtr.Zero)
                    {
                        n = Marshal.PtrToStringUni(p);
                        Marshal.FreeCoTaskMem(p);
                    }
                    Marshal.ReleaseComObject(item);
                }
            }
            catch { }
            _names[parsingName] = n;
            return n;
        }

        // ---- Property stores (a window's app id, a shortcut's target) ----------------------------

        private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
        private static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

        private static string? WindowAumid(IntPtr h)
        {
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(h, ref iid, out IPropertyStore store) != 0 || store == null) return null;
                try { return ReadString(store, PKEY_AppUserModel_ID); }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch { return null; }
        }

        internal static (string? Target, string? Aumid) LinkInfo(string lnk)
        {
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreFromParsingName(lnk, IntPtr.Zero, 0, ref iid, out IPropertyStore store) != 0 || store == null) return (null, null);
                try { return (ReadString(store, PKEY_Link_TargetParsingPath), ReadString(store, PKEY_AppUserModel_ID)); }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch { return (null, null); }
        }

        private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
        {
            var k = key;
            var pv = new PROPVARIANT();
            if (store.GetValue(ref k, out pv) != 0) return null;
            try
            {
                if (pv.vt == 31 /* VT_LPWSTR */ && pv.ptr != IntPtr.Zero)
                {
                    var s = Marshal.PtrToStringUni(pv.ptr);
                    return string.IsNullOrWhiteSpace(s) ? null : s;
                }
                return null;
            }
            finally { PropVariantClear(ref pv); }
        }

        // ---- Native --------------------------------------------------------------------------------

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
        private const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int SW_RESTORE = 9;
        private const uint WM_SYSCOMMAND = 0x0112, WM_GETICON = 0x007F;
        private const int SC_MINIMIZE = 0xF020, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120;
        private const int ICON_BIG = 1, GCLP_HICON = -14;
        private const uint SMTO_ABORTIFHUNG = 2;
        private const uint KEYEVENTF_KEYUP = 2;
        private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
        private const int SIGDN_NORMALDISPLAY = 0;

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", EntryPoint = "SetWindowPos")] private static extern bool SetWindowPosApps(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        private const int SW_SHOWNOACTIVATE = 4;
        private const long WS_EX_TOPMOST = 0x8;
        private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
        private const uint SWP_RAISE = 0x1 | 0x2 | 0x10 | 0x40;   // NOSIZE, NOMOVE, NOACTIVATE, SHOWWINDOW
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr h, bool altTab);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
        private const int ASFW_ANY = -1;
        private const byte VK_MENU = 0x12, VK_ESCAPE = 0x1B;
        private const uint KEYEVENTF_EXTENDEDKEY = 1;
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hp, int flags, StringBuilder sb, ref int size);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItemImageFactory item);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem item);
        [DllImport("shell32.dll", PreserveSig = true)]
        private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid riid, out IPropertyStore store);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, ref Guid riid, out IPropertyStore store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid; public int pid;
            public PROPERTYKEY(Guid g, int p) { fmtid = g; pid = p; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr ptr;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr bc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem parent);
            [PreserveSig] int GetDisplayName(int sigdn, out IntPtr name);
            [PreserveSig] int GetAttributes(uint mask, out uint attrs);
            [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }
    }
}
