using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Wibn's own Start menu: search on top, the pinned apps, every app from A to Z, and the power buttons.
    /// The Windows key, Ctrl + Esc and the Start buttons (Windows' and Wibn's taskbars) open it; the
    /// Windows key comes through a small admin helper (<see cref="StartKey"/>), so it works over every window.
    /// Wibn closed → Windows' own Start is back at once.
    /// </summary>
    internal static class StartMenu
    {
        public sealed record App(string Name, string Path);

        private const string Key = @"Software\WinPlus\StartMenu";
        private static Mutex? _on;
        private static EventWaitHandle? _open;
        private static RegisteredWaitHandle? _wait;
        private static StartMenuWindow? _window;
        private static List<App> _apps = new();
        private static int _loading;

        /// <summary>The list of apps changed (installed / removed).</summary>
        public static event Action? AppsChanged;
        public static IReadOnlyList<App> Apps => _apps;
        public static bool Running => _on != null;
        /// <summary>Wibn's Start menu is open now.</summary>
        public static bool IsOpen => _window?.IsOpen == true;

        /// <summary>
        /// The switch on the Start menu page. The feature only shows the page; the menu takes over
        /// Windows' Start only once this is on (off at first, so nobody's Start changes by itself).
        /// </summary>
        public static bool Enabled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Enabled") is int v && v != 0; }
            set { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("Enabled", value ? 1 : 0, RegistryValueKind.DWord); Apply(); }
        }

        /// <summary>Starts or stops to match the feature and the switch (at start-up and when either changes).</summary>
        public static void Apply()
        {
            if (Features.IsOn("startmenu") && Enabled) Start();
            else Stop();
        }

        private static void Start()
        {
            if (_on != null) return;
            try
            {
                _on = new Mutex(false, StartKey.OnName);
                _open = new EventWaitHandle(false, EventResetMode.AutoReset, StartKey.OpenName);
                var ui = Application.Current.Dispatcher;
                _wait = ThreadPool.RegisterWaitForSingleObject(_open, (_, _) => ui.BeginInvoke(new Action(Toggle)), null, Timeout.Infinite, false);
            }
            catch (Exception ex) { CrashLog.Write("start menu", ex); Stop(); return; }
            _ = Task.Run(StartKey.EnsureHelper);
            // The apps and their icons are read in the background now, so the first open is instant.
            _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ => RefreshApps(preloadIcons: true));
            // The menu itself made ahead too, when Wibn has nothing else to do: made on the first press of the key,
            // that press waited for it (a quarter of a second in the log) and the menu came late and jerky.
            _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ => Application.Current?.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (Running) _window ??= new StartMenuWindow();
            })));
        }

        public static void Stop()
        {
            _wait?.Unregister(null);
            _wait = null;
            _open?.Dispose();
            _open = null;
            _on?.Dispose();   // the helper sees it's gone: the Windows key is Windows' again
            _on = null;
            if (_window != null) { _window.CloseForReal(); _window = null; }
        }

        /// <summary>The widgets' look changed (matte black, blur): the menu is made again with it the next time it opens.</summary>
        public static void LookChanged()
        {
            if (_window != null) { _window.CloseForReal(); _window = null; }
        }

        /// <summary>Opens it, or closes it if it's open (the Windows key, the Start button).</summary>
        public static void Toggle()
        {
            if (!Running) return;
            bool made = _window == null;
            var w = _window ??= new StartMenuWindow();
            TaskbarDiag.Log($"Start key: Wibn's menu {(made ? "made now" : w.IsOpen ? "open" : "closed")}{(w.JustClosed ? ", just closed" : "")}");
            if (w.IsOpen) w.HideIt("the Start key");
            else if (!w.JustClosed) w.Open();   // the click that closed it was on the Start button itself
        }

        // ---- The apps --------------------------------------------------------------------------------

        /// <summary>Reads every app (like Windows' "All apps") on a thread of its own; <see cref="AppsChanged"/> if it's new.</summary>
        public static void RefreshApps(bool preloadIcons = false)
        {
            if (Interlocked.Exchange(ref _loading, 1) == 1) return;
            var t = new Thread(() =>
            {
                try
                {
                    var list = ReadApps();
                    if (list.Count == 0) return;
                    // Once each time Wibn starts: what's pinned to Windows' own Start menu (slow: every app's menu).
                    List<string>? windowsPins = null;
                    if (!_followedWindows) { _followedWindows = true; windowsPins = ReadWindowsPins(); }
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        bool same = list.Count == _apps.Count && list.Zip(_apps).All(p => p.First == p.Second);
                        if (!same) { _apps = list; MakeDefaultPins(); }
                        bool pinsChanged = windowsPins != null && FollowWindowsPins(windowsPins);
                        if (!same || pinsChanged) AppsChanged?.Invoke();
                    }));
                    if (preloadIcons) foreach (var a in list) Icon(a.Path, null);
                }
                catch (Exception ex) { CrashLog.Write("start menu apps", ex); }
                finally { Interlocked.Exchange(ref _loading, 0); }
            }) { IsBackground = true, Name = "Wibn start apps" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private static readonly string[] NotApps = { ".url", ".chm", ".txt", ".pdf", ".htm", ".html", ".ini", ".log", ".rtf", ".md" };

        private static List<App> ReadApps()
        {
            var list = new List<App>();
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return list;
            dynamic? shell = Activator.CreateInstance(type);
            if (shell == null) return list;
            try
            {
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (dynamic item in folder.Items())
                {
                    string name = (item.Name as string ?? "").Trim(), id = item.Path as string ?? "";
                    if (name.Length == 0 || id.Length == 0) continue;
                    // Uninstallers, help files and web links aren't apps.
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("إلغاء تثبيت") || name.Contains("الغاء تثبيت")) continue;
                    if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                    if (NotApps.Any(x => id.EndsWith(x, StringComparison.OrdinalIgnoreCase))) continue;
                    string path = @"shell:AppsFolder\" + id;
                    if (seen.Add(name + "|" + path)) list.Add(new App(name, path));
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            return list;
        }

        // ---- Icons ----------------------------------------------------------------------------------------
        //
        // Asking Windows for app icons brings its icon code into the process (about 60 MB that stays). So a
        // short helper process (WinPlus.exe --start-icons) draws them into small PNG files and exits, taking
        // that memory with it; Wibn only reads the PNGs (a few MB), and they're ready at the next start too.

        private static readonly string IconDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "StartIcons");
        private static readonly TimeSpan IconAge = TimeSpan.FromDays(14);   // older: drawn again (the app may have a new icon)
        private const int IconPx = 64;

        private static readonly ConcurrentDictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<Action<ImageSource?>>> _waiting = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _toDraw = new(StringComparer.OrdinalIgnoreCase);
        private static bool _drawing;

        private static string IconFile(string path)
        {
            var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
            return Path.Combine(IconDir, Convert.ToHexString(hash) + ".png");
        }

        /// <summary>The app's icon: given to <paramref name="done"/> on the UI thread (right away if it's known).</summary>
        public static void Icon(string path, Action<ImageSource?>? done)
        {
            if (_icons.TryGetValue(path, out var known)) { done?.Invoke(known); return; }
            lock (_waiting)
            {
                if (_waiting.TryGetValue(path, out var list)) { if (done != null) list.Add(done); return; }
                _waiting[path] = done != null ? new List<Action<ImageSource?>> { done } : new List<Action<ImageSource?>>();
            }
            Task.Run(() =>
            {
                string file = IconFile(path);
                var info = new FileInfo(file);
                if (info.Exists)
                {
                    Give(path, Load(file));
                    if (DateTime.Now - info.LastWriteTime > IconAge) Draw(path, waiting: false);   // kept, and drawn again quietly
                }
                else Draw(path, waiting: true);
            });
        }

        private static ImageSource? Load(string file)
        {
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;   // read now, the file isn't held
                img.UriSource = new Uri(file);
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
        }

        private static void Give(string path, ImageSource? img)
        {
            _icons[path] = img;
            List<Action<ImageSource?>>? list;
            lock (_waiting) { _waiting.Remove(path, out list); }
            if (list is { Count: > 0 })
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => { foreach (var d in list) d(img); }));
        }

        /// <summary>Has the helper draw this icon (together with any others asked for meanwhile).</summary>
        private static void Draw(string path, bool waiting)
        {
            lock (_toDraw)
            {
                _toDraw.Add(path);
                if (_drawing) return;
                _drawing = true;
            }
            Task.Run(async () =>
            {
                await Task.Delay(150);   // the others asked for at the same time go along
                while (true)
                {
                    string[] batch;
                    lock (_toDraw)
                    {
                        if (_toDraw.Count == 0) { _drawing = false; return; }
                        batch = _toDraw.ToArray();
                        _toDraw.Clear();
                    }
                    RunHelper(batch);
                    foreach (var p in batch)
                    {
                        string file = IconFile(p);
                        bool waited;
                        lock (_waiting) waited = _waiting.ContainsKey(p);
                        if (waited) Give(p, File.Exists(file) ? Load(file) : null);
                        else if (File.Exists(file)) _icons[p] = Load(file);   // drawn again: the new one from now on
                    }
                }
            });
        }

        private static void RunHelper(string[] paths)
        {
            string? list = null;
            try
            {
                Directory.CreateDirectory(IconDir);
                list = Path.Combine(Path.GetTempPath(), $"wibn-icons-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
                File.WriteAllLines(list, paths, Encoding.UTF8);
                string? exe = Environment.ProcessPath;
                if (exe == null) return;
                using var p = Process.Start(new ProcessStartInfo(exe, $"--start-icons \"{list}\"") { UseShellExecute = false, CreateNoWindow = true });
                if (p != null && !p.WaitForExit(90_000)) { try { p.Kill(); } catch { } }
            }
            catch (Exception ex) { CrashLog.Write("start menu icons", ex); }
            finally { try { if (list != null) File.Delete(list); } catch { } }
        }

        /// <summary>The helper process: draws each app's icon in the list into its PNG, then exits.</summary>
        public static int RunIconHelper(string listFile)
        {
            try
            {
                Directory.CreateDirectory(IconDir);
                foreach (var path in File.ReadAllLines(listFile, Encoding.UTF8))
                {
                    if (path.Length == 0) continue;
                    string file = IconFile(path);
                    try
                    {
                        if (ShellApps.ShellImage(path, IconPx) is not BitmapSource img) { File.Delete(file); continue; }
                        if (img.PixelWidth > IconPx)   // a bigger one than asked: made small, so the file is
                        {
                            var small = new TransformedBitmap(img, new ScaleTransform((double)IconPx / img.PixelWidth, (double)IconPx / img.PixelWidth));
                            img = small;
                        }
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(img));
                        string tmp = file + ".tmp";
                        using (var f = File.Create(tmp)) enc.Save(f);
                        File.Move(tmp, file, true);
                    }
                    catch { }
                }
                return 0;
            }
            catch { return 1; }
        }

        // ---- Pinned ---------------------------------------------------------------------------------

        public static List<string> Pins
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                return (k?.GetValue("Pins") as string[] ?? Array.Empty<string>()).Where(p => p.Length > 0).ToList();
            }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue("Pins", value.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), RegistryValueKind.MultiString);
                k.SetValue("PinsSet", 1, RegistryValueKind.DWord);
            }
        }

        public static bool IsPinned(string path) => Pins.Contains(path, StringComparer.OrdinalIgnoreCase);

        public static void Pin(string path)
        {
            var pins = Pins;
            if (pins.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            pins.Add(path);
            Pins = pins;
        }

        public static void Unpin(string path) => Pins = Pins.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList();

        public static void MovePin(string path, int to)
        {
            var pins = Pins;
            int from = pins.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (from < 0) return;
            pins.RemoveAt(from);
            pins.Insert(Math.Clamp(to, 0, pins.Count), path);
            Pins = pins;
        }

        // ---- Windows' own Start pins ---------------------------------------------------------------------
        //
        // Windows keeps its Start pins in start2.bin, which is encrypted (it reads as random bytes), so it can't be
        // read. But every app pinned to Windows' Start has "Unpin from Start" in its menu: that's how they're found.
        // The action's name is in the user's language; it's taken from Windows itself (shell32's text 51394), so it
        // matches in any language. Each time Wibn starts, what was pinned there since last time comes into Wibn's
        // pins, and what was unpinned there since goes (as the taskbar does with Windows' taskbar pins).

        private static bool _followedWindows;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int LoadString(IntPtr module, uint id, StringBuilder text, int size);

        private static string CleanVerb(string s) => s.Replace("&", "").Trim();

        /// <summary>The apps pinned to Windows' Start (as Wibn's app paths); null if it couldn't tell.</summary>
        private static List<string>? ReadWindowsPins()
        {
            try
            {
                var shell32 = GetModuleHandle("shell32.dll");
                if (shell32 == IntPtr.Zero) shell32 = LoadLibraryEx("shell32.dll", IntPtr.Zero, 0x20 /* LOAD_LIBRARY_AS_IMAGE_RESOURCE */);
                var sb = new StringBuilder(256);
                string unpin = shell32 != IntPtr.Zero && LoadString(shell32, 51394, sb, sb.Capacity) > 0 ? CleanVerb(sb.ToString()) : "";
                if (unpin.Length == 0) { CrashLog.Note("Windows' Start pins: couldn't get the name of \"Unpin from Start\""); return null; }

                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return null;
                dynamic? shell = Activator.CreateInstance(type);
                if (shell == null) return null;
                var pins = new List<string>();
                try
                {
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    foreach (dynamic item in folder.Items())
                    {
                        string id = item.Path as string ?? "";
                        if (id.Length == 0) continue;
                        try
                        {
                            foreach (dynamic verb in item.Verbs())
                                if (CleanVerb(verb.Name as string ?? "").Equals(unpin, StringComparison.OrdinalIgnoreCase)) { pins.Add(@"shell:AppsFolder\" + id); break; }
                        }
                        catch { }
                    }
                }
                finally { Marshal.FinalReleaseComObject(shell); }
                CrashLog.Note($"Windows' Start pins: \"{unpin}\" found on {pins.Count} app(s)");
                return pins;
            }
            catch (Exception ex) { CrashLog.Write("Windows' Start pins", ex); return null; }
        }

        /// <summary>What changed on Windows' Start since last time, into Wibn's pins. True if Wibn's pins changed.</summary>
        private static bool FollowWindowsPins(List<string> now)
        {
            if (now.Count == 0) return false;   // none found: change nothing (it may just not have been able to tell)
            List<string> seen;
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                seen = (k?.GetValue("WindowsPinsSeen") as string[] ?? Array.Empty<string>()).ToList();
            var pins = Pins;
            bool changed = false;
            foreach (var p in now)
                if (!seen.Contains(p, StringComparer.OrdinalIgnoreCase) && !pins.Contains(p, StringComparer.OrdinalIgnoreCase)) { pins.Add(p); changed = true; }
            foreach (var gone in seen)
                if (!now.Contains(gone, StringComparer.OrdinalIgnoreCase) && pins.RemoveAll(p => string.Equals(p, gone, StringComparison.OrdinalIgnoreCase)) > 0) changed = true;
            if (changed) Pins = pins;
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
                k.SetValue("WindowsPinsSeen", now.ToArray(), RegistryValueKind.MultiString);
            return changed;
        }

        /// <summary>The first time: the usual apps that are on this PC (the user changes them after).</summary>
        private static void MakeDefaultPins()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                if (k?.GetValue("PinsSet") is int set && set == 1) return;
            string[] wanted =
            {
                "Microsoft.Windows.Explorer", "windows.immersivecontrolpanel", "chrome", "MSEdge", "firefox", "brave", "opera",
                "WindowsCalculator", "WindowsNotepad", "Microsoft.Windows.Photos", "Microsoft.Paint", "WindowsTerminal",
                "WindowsStore", "Spotify", "Discord", "WhatsApp", "Telegram", "Steam", "Code.exe", "WinPlus", "Wibn",
            };
            var pins = new List<string>();
            foreach (var w in wanted)
            {
                var app = _apps.FirstOrDefault(a => a.Path.Contains(w, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(w, StringComparison.OrdinalIgnoreCase));
                if (app != null && !pins.Contains(app.Path, StringComparer.OrdinalIgnoreCase)) pins.Add(app.Path);
                if (pins.Count >= 12) break;
            }
            Pins = pins;
        }

        // ---- Launching ------------------------------------------------------------------------------

        public static void Launch(string path) => ShellApps.Launch(path);

        /// <summary>The program's own file, when the app is one (C:\...pp.exe), else null.</summary>
        public static string? FileOf(string path)
        {
            const string prefix = @"shell:AppsFolder\";
            string id = path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
            try { return id.Length > 3 && id[1] == ':' && File.Exists(id) ? id : null; }
            catch { return null; }
        }

        public static void OpenLocation(string path)
        {
            if (FileOf(path) is not { } file) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { CrashLog.Write("start menu location", ex); }
        }

        public static void LaunchAsAdmin(string path)
        {
            try { Process.Start(new ProcessStartInfo(FileOf(path) ?? path) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }   // "No" on the admin prompt
            catch (Exception ex) { CrashLog.Write("start menu admin", ex); }
        }

        /// <summary>Desktop programs can be opened as administrator; Store apps can't.</summary>
        public static bool IsDesktopApp(string path)
        {
            string id = path.Substring(path.LastIndexOf('\\') + 1);
            return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                   || (!id.Contains('!') && path.Count(c => c == '\\') > 1);
        }

        // ---- The user and the power buttons ----------------------------------------------------------

        public static string UserName()
        {
            try
            {
                var sb = new StringBuilder(256);
                uint size = (uint)sb.Capacity;
                if (GetUserNameEx(3 /* NameDisplay */, sb, ref size) && sb.Length > 0) return sb.ToString();
            }
            catch { }
            return Environment.UserName;
        }

        public static ImageSource? UserPicture()
        {
            try
            {
                string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\" + sid);
                foreach (var name in new[] { "Image96", "Image192", "Image64", "Image48" })
                {
                    if (k?.GetValue(name) is string file && File.Exists(file))
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(file);
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = 96;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                }
            }
            catch { }
            return null;
        }

        public static void Lock() => LockWorkStation();
        public static void Sleep() => SetSuspendState(false, false, false);
        public static void SignOut() => ExitWindowsEx(0 /* EWX_LOGOFF */, 0);
        public static void Restart() => Shutdown("/r /t 0");
        public static void PowerOff() => Shutdown("/s /hybrid /t 0");   // like Start's "Shut down" (fast startup kept)

        private static void Shutdown(string args)
        {
            try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); }
            catch (Exception ex) { CrashLog.Write("start menu power", ex); }
        }

        [DllImport("secur32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserNameEx(int format, StringBuilder name, ref uint size);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);
        [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint flags, uint reason);
    }
}
