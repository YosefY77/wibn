using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace WinPlus
{
    /// <summary>
    /// What a taskbar app's right-click menu can do besides opening and pinning, like on Windows' taskbar:
    /// its recent files, run as administrator, open the program's folder, its properties, and end task.
    /// </summary>
    internal static class TaskbarAppMenu
    {
        /// <summary>The program's file (C:\...\app.exe), when it's a normal program; null for Store apps.</summary>
        public static string? ProgramOf(TaskbarApps.Group g)
        {
            var candidates = new List<string?> { g.Pin?.Target };
            candidates.AddRange(g.Windows.Where(w => !w.ById).Select(w => (string?)w.Exe));
            candidates.Add(g.Launch);
            foreach (var c in candidates)
            {
                if (string.IsNullOrEmpty(c) || !c.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        /// <summary>What "run as administrator" opens: the pinned shortcut (with its arguments) or the program.</summary>
        private static string? AdminTarget(TaskbarApps.Group g)
        {
            if (g.Pin?.Path is { } p && p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) return p;
            return ProgramOf(g);
        }

        public static bool CanRunAsAdmin(TaskbarApps.Group g) => AdminTarget(g) != null;

        public static void RunAsAdmin(TaskbarApps.Group g) => RunAsAdmin(AdminTarget(g));

        public static void OpenLocation(TaskbarApps.Group g) => OpenLocation(ProgramOf(g));

        public static void Properties(TaskbarApps.Group g) => Properties(AdminTarget(g));

        // ---- By file ---------------------------------------------------------------------------------

        public static void RunAsAdmin(string? target)
        {
            if (target == null) return;
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }   // "No" on the admin prompt
            catch (Exception ex) { CrashLog.Write("app admin", ex); }
        }

        /// <summary>Opens the folder the file is in, with the file picked.</summary>
        public static void OpenLocation(string? file)
        {
            if (file == null) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { CrashLog.Write("app location", ex); }
        }

        public static void Properties(string? file)
        {
            if (file == null) return;
            try { SHObjectProperties(IntPtr.Zero, 0x2 /* SHOP_FILEPATH */, file, null); }
            catch (Exception ex) { CrashLog.Write("app properties", ex); }
        }

        // ---- A Start menu app (shell:AppsFolder\id) -------------------------------------------------

        /// <summary>A Start menu app's shortcut in the Start menu's folders and its program (either may be missing).</summary>
        public sealed record StartApp(string Id, string? Lnk, string? Exe);

        public static StartApp Resolve(string path)
        {
            const string prefix = @"shell:AppsFolder\";
            string id = path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
            string? exe = null;
            try
            {
                if (id.Length > 3 && id[1] == ':' && File.Exists(id)) exe = id;
                else if (TaskbarApps.AumidPath(id) is { } p && File.Exists(p)) exe = p;
            }
            catch { }
            string? lnk = null;
            var links = Shortcuts();
            if (links.TryGetValue(id, out var l)) lnk = l;
            else if (exe != null && links.TryGetValue(exe, out l)) lnk = l;
            if (exe == null && lnk != null)
            {
                try { if (TaskbarApps.PlainPath(TaskbarApps.LinkInfo(lnk).Target) is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(t)) exe = t; }
                catch { }
            }
            if (lnk == null && id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(id)) lnk = id;
            return new StartApp(id, lnk, exe);
        }

        /// <summary>The ids its recent files may be kept under (its own, then its program's).</summary>
        public static IEnumerable<string> IdsOf(StartApp app)
        {
            yield return app.Id;
            if (app.Exe != null) foreach (var id in ExeIds(app.Exe)) yield return id;
        }

        private static Dictionary<string, string>? _shortcuts;
        private static int _warming;

        /// <summary>Reads the Start menu's shortcuts in the background when they're old (so a right-click doesn't wait).</summary>
        public static void WarmUp()
        {
            if (_shortcuts != null && Environment.TickCount64 - _shortcutsAt < 150_000) return;
            if (System.Threading.Interlocked.Exchange(ref _warming, 1) == 1) return;
            var t = new System.Threading.Thread(() =>
            {
                try { Shortcuts(); } catch { }
                finally { System.Threading.Interlocked.Exchange(ref _warming, 0); }
            }) { IsBackground = true, Name = "Wibn start shortcuts" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }
        private static long _shortcutsAt;

        /// <summary>Every shortcut in the Start menu's folders, by its app id and by its program (cached a few minutes).</summary>
        private static Dictionary<string, string> Shortcuts()
        {
            if (_shortcuts != null && Environment.TickCount64 - _shortcutsAt < 180_000) return _shortcuts;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
            {
                string root;
                try { root = Environment.GetFolderPath(folder); } catch { continue; }
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList(); } catch { continue; }
                foreach (var f in files)
                {
                    try
                    {
                        var (target, aumid) = TaskbarApps.LinkInfo(f);
                        if (aumid != null) map.TryAdd(aumid, f);
                        if (TaskbarApps.PlainPath(target) is { } t) map.TryAdd(t, f);
                    }
                    catch { }
                }
            }
            _shortcuts = map;
            _shortcutsAt = Environment.TickCount64;
            return map;
        }

        // ---- End task ----------------------------------------------------------------------------

        /// <summary>The processes behind the app's windows (never Explorer, which is the desktop too, nor Wibn).</summary>
        private static List<int> Processes(TaskbarApps.Group g)
        {
            var ids = new HashSet<int>();
            int me = Environment.ProcessId;
            foreach (var w in g.Windows)
            {
                if (w.Uwp) continue;   // ApplicationFrameHost holds every Store app's frame
                GetWindowThreadProcessId(w.Hwnd, out uint pid);
                if (pid == 0 || pid == me) continue;
                if (w.Exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                ids.Add((int)pid);
            }
            return ids.ToList();
        }

        public static bool CanEndTask(TaskbarApps.Group g) => Processes(g).Count > 0;

        /// <summary>Stops the app right away, even when it doesn't answer (its unsaved work is lost, as in Windows).</summary>
        public static void EndTask(TaskbarApps.Group g)
        {
            foreach (int pid in Processes(g))
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(); }
                catch (Exception ex) { CrashLog.Write("taskbar end task", ex); }
            }
        }

        // ---- Recent files (the jump list) ---------------------------------------------------------

        public sealed record Recent(string Name, string Open);

        /// <summary>"Recent files" with each one under it (null when there are none), opened with the app itself when it's a normal program.</summary>
        public static System.Windows.Controls.MenuItem? RecentMenu(List<Recent> recent, string? program, Action? before = null)
        {
            if (recent.Count == 0) return null;
            var sub = new System.Windows.Controls.MenuItem
            {
                Header = Lang.T("الملفات الأخيرة"),
                Icon = new System.Windows.Controls.TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 },
            };
            foreach (var r in recent)
            {
                var file = r;
                var item = new System.Windows.Controls.MenuItem { Header = file.Name };
                item.Click += (_, _) =>
                {
                    before?.Invoke();
                    try
                    {
                        if (program != null && File.Exists(file.Open)) ShellLauncher.Open(program, "\"" + file.Open + "\"");
                        else ShellLauncher.Open(file.Open);
                    }
                    catch (Exception ex) { CrashLog.Write("app recent open", ex); }
                };
                sub.Items.Add(item);
            }
            return sub;
        }

        /// <summary>The files the app opened lately, newest first (what Windows shows over its taskbar button).</summary>
        public static List<Recent> RecentFiles(TaskbarApps.Group g, int max = 10) => RecentFiles(AppIds(g), max);

        public static List<Recent> RecentFiles(IEnumerable<string> ids, int max = 10)
        {
            foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var found = RecentFor(id, max);
                    if (found.Count > 0) return found;
                }
                catch { }
            }
            return new List<Recent>();
        }

        /// <summary>
        /// The ids Windows may keep the app's recent files under: the one it says it has, else its program's path
        /// (with a known folder in front of it, as Windows writes it, or plain).
        /// </summary>
        private static IEnumerable<string> AppIds(TaskbarApps.Group g)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new List<string?> { g.Pin?.Aumid };
            ids.AddRange(g.Windows.Select(w => w.Aumid));
            if (g.Launch.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) ids.Add(g.Launch.Substring(@"shell:AppsFolder\".Length));
            if (ProgramOf(g) is { } exe) ids.AddRange(ExeIds(exe));
            foreach (var id in ids)
                if (!string.IsNullOrWhiteSpace(id) && seen.Add(id)) yield return id;
        }

        /// <summary>A program's ids as Windows writes them: with a known folder in front of its path, or the plain path.</summary>
        private static IEnumerable<string> ExeIds(string exe)
        {
            foreach (var (folder, guid) in KnownFolders)
            {
                string root;
                try { root = Environment.GetFolderPath(folder); } catch { continue; }
                if (string.IsNullOrEmpty(root)) continue;
                root = root.TrimEnd('\\') + "\\";
                if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) yield return guid + "\\" + exe.Substring(root.Length);
            }
            yield return exe;
        }

        private static readonly (Environment.SpecialFolder, string)[] KnownFolders =
        {
            (Environment.SpecialFolder.System, "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"),
            (Environment.SpecialFolder.ProgramFilesX86, "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"),
            (Environment.SpecialFolder.ProgramFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}"),
            (Environment.SpecialFolder.Windows, "{F38BF404-1D43-42F2-9305-67DE0B28FC23}"),
            (Environment.SpecialFolder.LocalApplicationData, "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"),
        };

        private static List<Recent> RecentFor(string appId, int max)
        {
            var list = new List<Recent>();
            var lists = (IApplicationDocumentLists)new ApplicationDocumentListsClass();
            try
            {
                lists.SetAppID(appId);
                var iid = typeof(IObjectArray).GUID;
                if (lists.GetList(0 /* ADLT_RECENT */, (uint)max, ref iid, out object o) != 0 || o is not IObjectArray array) return list;
                try
                {
                    array.GetCount(out uint n);
                    var itemId = typeof(IShellItem).GUID;
                    for (uint i = 0; i < n && list.Count < max; i++)
                    {
                        if (array.GetAt(i, ref itemId, out object io) != 0 || io is not IShellItem item) continue;
                        try
                        {
                            string? name = Name(item, 0 /* SIGDN_NORMALDISPLAY */);
                            string? open = Name(item, unchecked((int)0x80058000) /* SIGDN_FILESYSPATH */) ?? Name(item, unchecked((int)0x80028000) /* SIGDN_DESKTOPABSOLUTEPARSING */);
                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(open)) list.Add(new Recent(name, open));
                        }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                }
                finally { Marshal.ReleaseComObject(array); }
            }
            finally { Marshal.ReleaseComObject(lists); }
            return list;
        }

        private static string? Name(IShellItem item, int sigdn)
        {
            if (item.GetDisplayName(sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        [ComImport, Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28")]
        private class ApplicationDocumentListsClass { }

        [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationDocumentLists
        {
            [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
            [PreserveSig] int GetList(int listType, uint itemsDesired, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem parent);
            [PreserveSig] int GetDisplayName(int sigdn, out IntPtr name);
            [PreserveSig] int GetAttributes(uint mask, out uint attrs);
            [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHObjectProperties(IntPtr hwnd, uint type, string name, string? page);
    }
}
