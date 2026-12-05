using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace WinPlus
{
    /// <summary>
    /// Dorion: a light Discord app made with Rust (Tauri) on Windows' own WebView2, instead of Discord's Electron. Its
    /// portable build (github.com/SpikeHD/Dorion) goes in %LOCALAPPDATA%\WinPlus\Dorion, with a Start menu shortcut.
    /// Before it's put in (or opened from the page) the newest release is looked up, and downloaded when it's newer.
    /// Discord itself stays as it is: the two live side by side.
    /// </summary>
    internal static class Dorion
    {
        private const string Api = "https://api.github.com/repos/SpikeHD/Dorion/releases/latest";

        internal static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "Dorion");
        private static string Exe => Path.Combine(Dir, "Dorion.exe");
        private static string VersionPath => Path.Combine(Dir, "wibn-version.txt");
        private static string StartShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Dorion.lnk");

        public static bool Installed => File.Exists(Exe);

        public static bool Running
        {
            get
            {
                foreach (var p in Process.GetProcessesByName("Dorion"))
                {
                    try { if (p.MainModule?.FileName is string f && f.StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch { }
                    finally { p.Dispose(); }
                }
                return false;
            }
        }

        public static string? Version
        {
            get { try { return File.Exists(VersionPath) ? File.ReadAllText(VersionPath).Trim() : null; } catch { return null; } }
        }

        private static readonly System.Net.Http.HttpClient Http = MakeHttp();

        private static System.Net.Http.HttpClient MakeHttp()
        {
            var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Wibn");
            return h;
        }

        /// <summary>The newest release: its tag and the Windows x64 portable zip (null when GitHub can't be reached).</summary>
        private static async Task<(string Tag, string Url)?> LatestAsync()
        {
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api));
                string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith("_win64_portable.zip", StringComparison.OrdinalIgnoreCase))
                        return (tag, a.GetProperty("browser_download_url").GetString() ?? "");
                }
            }
            catch (Exception ex) { CrashLog.Write("dorion latest", ex); }
            return null;
        }

        /// <summary>
        /// Puts in (or updates) Dorion: the newest release if it's newer than this one, then the Start menu shortcut.
        /// Gives back whether a new version came in. status: what it's doing now.
        /// </summary>
        public static async Task<bool> InstallOrUpdateAsync(Action<string>? status = null)
        {
            status?.Invoke(Lang.T("أتأكد من آخر نسخة…"));
            var latest = await LatestAsync();
            if (latest == null)
            {
                if (Installed) return false;   // offline: the one here is fine
                throw new InvalidOperationException(Lang.T("ما قدرت أوصل لـGitHub. تأكد من النت وجرّب مرة ثانية."));
            }
            var (tag, url) = latest.Value;
            if (Installed && Version == tag) { MakeShortcut(); return false; }

            status?.Invoke(Lang.T("جاري تحميل Dorion…"));
            string zip = Path.Combine(Path.GetTempPath(), "wibn-dorion-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await File.WriteAllBytesAsync(zip, await Http.GetByteArrayAsync(url));
                status?.Invoke(Lang.T("جاري التثبيت…"));
                await Task.Run(() =>
                {
                    Stop();   // its files are in use while it runs
                    Directory.CreateDirectory(Dir);
                    // Over the old version: its settings and sign-in (kept next to it, it's the portable build) stay.
                    ZipFile.ExtractToDirectory(zip, Dir, overwriteFiles: true);
                    if (!File.Exists(Exe)) throw new IOException(Lang.T("ملف Dorion اللي نزل ناقص."));
                    File.WriteAllText(VersionPath, tag);
                    MakeShortcut();
                });
                return true;
            }
            finally { try { File.Delete(zip); } catch { } }
        }

        public static void Open()
        {
            try { Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Dir }); }
            catch (Exception ex) { CrashLog.Write("dorion open", ex); }
        }

        public static Task UninstallAsync() => Task.Run(() =>
        {
            Stop();
            try { File.Delete(StartShortcut); } catch { }
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
        });

        internal static void Stop()
        {
            foreach (var name in new[] { "Dorion", "updater" })
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        // Only ours (another app could have an "updater" too).
                        if (p.MainModule?.FileName is string f && f.StartsWith(Dir, StringComparison.OrdinalIgnoreCase))
                        { p.Kill(true); p.WaitForExit(5000); }
                    }
                    catch { }
                    p.Dispose();
                }
            System.Threading.Thread.Sleep(300);
        }

        // ---- The Start menu shortcut (Wibn's Start menu lists it too) -------------------------------------

        private static void MakeShortcut()
        {
            object? link = null;
            try
            {
                link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!);
                var sl = (IShellLinkW)link!;
                sl.SetPath(Exe);
                sl.SetWorkingDirectory(Dir);
                sl.SetDescription("Dorion (Discord)");
                sl.SetIconLocation(Exe, 0);
                ((IPersistFile)link!).Save(StartShortcut, true);
            }
            catch (Exception ex) { CrashLog.Write("dorion shortcut", ex); }
            finally { if (link != null) Marshal.ReleaseComObject(link); }
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath(IntPtr file, int cch, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription(IntPtr name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory(IntPtr dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments(IntPtr args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation(IntPtr path, int cch, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        }
    }
}
