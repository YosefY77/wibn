using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// "Lock folders to one size": Explorer keeps a view per folder, so making the icons big in one
    /// folder leaves the rest as they were. With this on, Wibn watches the open Explorer windows;
    /// when the view changes in one (View menu, Ctrl + wheel …), that view goes to every folder:
    /// the open windows right away, every folder Explorer remembers (Bags\&lt;n&gt;), and the default
    /// for the ones it doesn't (Bags\AllFolders).
    /// </summary>
    internal static class FolderViews
    {
        /// <summary>A view: FOLDERVIEWMODE (1 icons, 3 list, 4 details, 6 tiles, 10 content) and the icon size in px.</summary>
        public sealed record View(int Mode, int Size);

        private const string BagsKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\Bags";
        private const string MineKey = @"Software\WinPlus\FolderViews";
        private const string FolderTypesKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FolderTypes";

        // ---- The setting -------------------------------------------------------------------

        public static bool Locked
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(MineKey);
                return k?.GetValue("Locked") is int v && v != 0;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(MineKey))
                    k.SetValue("Locked", value ? 1 : 0, RegistryValueKind.DWord);
                if (value)
                {
                    // Start from the folder that's open (the size you just set), or the last one kept.
                    var v = FromOpenWindow() ?? Stored;
                    if (v != null) SetGlobal(v, now: true);
                }
                Refresh();
            }
        }

        /// <summary>The view every folder gets, kept between runs.</summary>
        private static View? Stored
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(MineKey);
                return k?.GetValue("Mode") is int m && k.GetValue("Size") is int s ? new View(m, s) : null;
            }
            set
            {
                if (value == null) return;
                using var k = Registry.CurrentUser.CreateSubKey(MineKey);
                k.SetValue("Mode", value.Mode, RegistryValueKind.DWord);
                k.SetValue("Size", value.Size, RegistryValueKind.DWord);
            }
        }

        // ---- Watching ----------------------------------------------------------------------

        private static DispatcherTimer? _timer;
        private static View? _global;
        private static readonly Dictionary<(IntPtr, string), View> _seen = new();

        /// <summary>Starts or stops the watching to match the setting (and the Desktop feature).</summary>
        public static void Refresh()
        {
            bool on = Locked && Features.IsOn("desktop");
            if (!on)
            {
                _timer?.Stop();
                _seen.Clear();
                return;
            }
            _global ??= Stored;
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
                _timer.Tick += (_, _) => { try { Watch(); } catch (Exception ex) { CrashLog.Write("folder views", ex); _timer.Stop(); } };
            }
            _timer.Start();
        }

        private static void Watch()
        {
            var alive = new HashSet<(IntPtr, string)>();
            View? changedTo = null;
            var windows = ExplorerWindows();
            foreach (var (w, hwnd) in windows)
            {
                string where;
                View now;
                try
                {
                    where = (string)(w.LocationURL ?? "") + "|" + (string)(w.LocationName ?? "");
                    dynamic doc = w.Document;
                    now = Normalize((int)doc.CurrentViewMode, (int)doc.IconSize);
                }
                catch { continue; }   // Home, a page that isn't a folder …
                var key = (hwnd, where);
                alive.Add(key);
                bool same = _seen.TryGetValue(key, out var before);
                _seen[key] = now;
                // The same folder, another view than a moment ago: the user changed it.
                if (same && before != now && now != _global) changedTo = now;
            }
            foreach (var gone in _seen.Keys.Where(k => !alive.Contains(k)).ToList()) _seen.Remove(gone);

            if (changedTo != null) SetGlobal(changedTo, now: false);
            if (_global == null) return;

            // Every open folder on the one view (a folder just opened, or the others after a change).
            foreach (var (w, hwnd) in windows)
            {
                try
                {
                    dynamic doc = w.Document;
                    var now = Normalize((int)doc.CurrentViewMode, (int)doc.IconSize);
                    if (now == _global) continue;
                    if (now.Mode != _global.Mode) doc.CurrentViewMode = _global.Mode;
                    if (_global.Mode == 1 && now.Size != _global.Size) doc.IconSize = _global.Size;
                    string where = (string)(w.LocationURL ?? "") + "|" + (string)(w.LocationName ?? "");
                    _seen[(hwnd, where)] = _global;   // our own change, not the user's
                }
                catch { }
            }
        }

        // ---- Applying to every folder ------------------------------------------------------

        private static readonly DispatcherTimer _saveSoon = new() { Interval = TimeSpan.FromMilliseconds(900) };
        private static bool _saving;

        /// <summary>The new view for all folders. The registry part waits a moment: Ctrl + wheel changes the size many times.</summary>
        private static void SetGlobal(View v, bool now)
        {
            _global = v;
            Stored = v;
            _saveSoon.Stop();
            if (now) { _ = SaveAsync(); return; }
            if (!_saveSoon.Dispatcher.CheckAccess()) return;
            _saveSoon.Tick -= OnSaveSoon;
            _saveSoon.Tick += OnSaveSoon;
            _saveSoon.Start();
        }

        private static void OnSaveSoon(object? s, EventArgs e) { _saveSoon.Stop(); _ = SaveAsync(); }

        private static async Task SaveAsync()
        {
            if (_saving) { _saveSoon.Start(); return; }   // one at a time; the newest view after it
            var v = _global;
            if (v == null) return;
            _saving = true;
            try { await Task.Run(() => WriteRegistry(v)); }
            catch (Exception ex) { CrashLog.Write("folder views: save", ex); }
            finally { _saving = false; }
        }

        private static void WriteRegistry(View v)
        {
            int lvm = v.Mode switch { 4 => 1, 6 => 2, 3 => 4, 10 => 5, _ => 3 };
            string vid = lvm switch
            {
                1 => "{137E7700-3573-11CF-AE69-08002B2E1262}",
                2 => "{65F125E5-7BE1-4810-BA9D-D271C8432CE3}",
                4 => "{0E1FA5E0-3573-11CF-AE69-08002B2E1262}",
                5 => "{30C2C434-0889-4C8D-985D-A9F71F7D1E8E}",
                _ => "{0057D0E0-3573-11CF-AE69-08002B2E1262}",
            };
            void Write(RegistryKey k)
            {
                k.SetValue("Mode", v.Mode, RegistryValueKind.DWord);
                k.SetValue("LogicalViewMode", lvm, RegistryValueKind.DWord);
                k.SetValue("IconSize", v.Size, RegistryValueKind.DWord);
                k.SetValue("Vid", vid, RegistryValueKind.String);
            }

            // Every folder Explorer already remembers (Bags\<n>\Shell\{folder type}).
            using (var bags = Registry.CurrentUser.OpenSubKey(BagsKey, true))
            {
                if (bags != null)
                    foreach (var name in bags.GetSubKeyNames().Where(n => n != "AllFolders"))
                    {
                        try
                        {
                            using var shell = bags.OpenSubKey(name + @"\Shell", true);
                            if (shell == null) continue;
                            foreach (var type in shell.GetSubKeyNames())
                            {
                                using var k = shell.OpenSubKey(type, true);
                                if (k != null) Write(k);
                            }
                        }
                        catch { }   // one odd bag doesn't stop the rest
                    }
            }

            // The default of every folder type, for the folders it doesn't remember yet.
            using var types = Registry.LocalMachine.OpenSubKey(FolderTypesKey);
            using var all = Registry.CurrentUser.CreateSubKey(BagsKey + @"\AllFolders\Shell");
            foreach (var type in types?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!type.StartsWith("{")) continue;
                try
                {
                    using var k = all.CreateSubKey(type);
                    if (k.GetValue("FolderType") == null && types!.OpenSubKey(type) is { } t)
                        using (t) if (t.GetValue("CanonicalName") is string canon) k.SetValue("FolderType", canon, RegistryValueKind.String);
                    Write(k);
                }
                catch { }
            }
        }

        // ---- Explorer windows --------------------------------------------------------------

        private static View Normalize(int mode, int size) => mode switch
        {
            3 => new View(3, 16),
            4 => new View(4, 16),
            6 => new View(6, 48),
            10 => new View(10, 32),
            _ => new View(1, size <= 0 ? 48 : size),   // every icons view
        };

        /// <summary>The view of the Explorer window on top (its shown tab), or null when none is open.</summary>
        private static View? FromOpenWindow()
        {
            var order = new Dictionary<IntPtr, int>();
            EnumWindows((h, _) => { order[h] = order.Count; return true; }, IntPtr.Zero);
            dynamic? best = null;
            int bestRank = int.MaxValue;
            foreach (var (w, hwnd) in ExplorerWindows())
            {
                if (!order.TryGetValue(hwnd, out int rank) || rank >= bestRank || !IsShownTab(w)) continue;
                best = w;
                bestRank = rank;
            }
            if (best == null) return null;
            try
            {
                dynamic doc = best.Document;
                return Normalize((int)doc.CurrentViewMode, (int)doc.IconSize);
            }
            catch { return null; }
        }

        private static List<(dynamic Window, IntPtr Hwnd)> ExplorerWindows()
        {
            var list = new List<(dynamic, IntPtr)>();
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return list;
            dynamic shell = Activator.CreateInstance(type)!;
            foreach (dynamic w in shell.Windows())
            {
                try
                {
                    string? path = w.FullName as string;   // folder windows only, not Internet Explorer leftovers
                    if (path == null || !path.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add((w, new IntPtr((long)w.HWND)));
                }
                catch { }
            }
            return list;
        }

        /// <summary>A window with tabs lists every tab; only the shown one has a visible view.</summary>
        private static bool IsShownTab(dynamic w)
        {
            try
            {
                if ((object)w is not IServiceProvider sp) return true;
                var sidTop = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
                var iid = typeof(IShellBrowser).GUID;
                sp.QueryService(ref sidTop, ref iid, out object b);
                ((IShellBrowser)b).QueryActiveShellView(out object view);
                ((IOleWindow)view).GetWindow(out IntPtr h);
                return IsWindowVisible(h);
            }
            catch { return true; }
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            void QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        }

        [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOleWindow
        {
            void GetWindow(out IntPtr hwnd);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
            void InsertMenusSB(IntPtr menu, IntPtr widths);
            void SetMenuSB(IntPtr menu, IntPtr olemenu, IntPtr active);
            void RemoveMenusSB(IntPtr menu);
            void SetStatusTextSB(IntPtr text);
            void EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool enable);
            void TranslateAcceleratorSB(IntPtr msg, ushort id);
            void BrowseObject(IntPtr pidl, uint flags);
            void GetViewStateStream(uint mode, out IntPtr stream);
            void GetControlWindow(uint id, out IntPtr hwnd);
            void SendControlMsg(uint id, uint msg, IntPtr w, IntPtr l, out IntPtr result);
            void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
        }
    }
}
