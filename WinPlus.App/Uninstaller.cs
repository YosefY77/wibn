using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Removing installed programs: desktop programs (their own uninstaller, from the registry),
    /// Windows' built-in and Store apps (removed for this user, no admin needed), and Microsoft Edge
    /// (its own setup.exe, through a short elevated copy of Wibn: WinPlus.exe --edge remove|allow).
    /// Edge's WebView2 is never touched: many apps (Wibn's sign-in window too) need it.
    /// </summary>
    internal static class Uninstaller
    {
        public enum Kind { Program, StoreApp }

        public sealed class App
        {
            public Kind Kind { get; init; }
            public string Name { get; init; } = "";
            public string Publisher { get; init; } = "";
            public string Version { get; init; } = "";
            public long SizeBytes { get; init; }
            public string? IconPath { get; init; }
            public string? LogoPath { get; init; }
            public string Uninstall { get; init; } = "";      // Program: the uninstall command
            public string RegKey { get; init; } = "";         // Program: hive\path of its entry
            public string PackageFullName { get; init; } = ""; // StoreApp
            public string? Protected { get; init; }           // why it can't be removed: removing it breaks Windows
        }

        private static readonly (RegistryHive Hive, RegistryView View, string Path)[] Roots =
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        // Edge's own entries: Edge has its own card, WebView2 and the updater stay.
        private static readonly string[] HiddenKeys = { "Microsoft Edge", "Microsoft Edge Update", "Microsoft EdgeWebView" };

        // ---- Desktop programs ------------------------------------------------------------------

        /// <summary>The user unlocked protection (shortcut on the page, after a warning). Never saved:
        /// it locks again as soon as the page is left.</summary>
        public static bool Unlocked { get; set; }

        public static List<App> LoadPrograms()
        {
            var list = new List<App>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (hive, view, path) in Roots)
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var root = baseKey.OpenSubKey(path);
                    if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        if (HiddenKeys.Contains(sub, StringComparer.OrdinalIgnoreCase)) continue;
                        try
                        {
                            using var k = root.OpenSubKey(sub);
                            if (k == null) continue;
                            string name = (k.GetValue("DisplayName") as string ?? "").Trim();
                            string cmd = (k.GetValue("UninstallString") as string ?? "").Trim();
                            if (name.Length == 0 || cmd.Length == 0) continue;
                            if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                            if (k.GetValue("ParentKeyName") != null) continue;           // an update of another program
                            string release = k.GetValue("ReleaseType") as string ?? "";
                            if (release is "Update" or "Hotfix" or "Security Update") continue;
                            if (name.StartsWith("Wibn", StringComparison.OrdinalIgnoreCase)) continue;  // ourselves
                            string version = k.GetValue("DisplayVersion") as string ?? "";
                            if (!seen.Add(name + "|" + version)) continue;              // the same in 32 and 64 bit views

                            string? icon = k.GetValue("DisplayIcon") as string;
                            if (icon != null)
                            {
                                icon = Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'));
                                int comma = icon.LastIndexOf(',');
                                if (comma > 2 && !File.Exists(icon)) icon = icon[..comma].Trim().Trim('"');
                            }
                            long size = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0;
                            list.Add(new App
                            {
                                Kind = Kind.Program,
                                Name = name,
                                Publisher = (k.GetValue("Publisher") as string ?? "").Trim(),
                                Version = version,
                                SizeBytes = size,
                                IconPath = icon,
                                Uninstall = cmd,
                                RegKey = $"{hive}|{view}|{path}\\{sub}",
                                Protected = ProgramProtection(name, (k.GetValue("Publisher") as string ?? "").Trim()),
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Is this program's entry still in the registry?</summary>
        public static bool StillThere(App app)
        {
            try
            {
                var p = app.RegKey.Split('|');
                using var baseKey = RegistryKey.OpenBaseKey(Enum.Parse<RegistryHive>(p[0]), Enum.Parse<RegistryView>(p[1]));
                using var k = baseKey.OpenSubKey(p[2]);
                return k != null;
            }
            catch { return false; }
        }

        /// <summary>Starts the program's own uninstaller (Windows asks for admin if it needs it).
        /// Waits for it; some uninstallers hand over to a copy of themselves, so the caller then
        /// watches the registry entry too. False if it didn't start (e.g. "No" on the admin prompt).</summary>
        public static async Task<bool> RunUninstallerAsync(App app)
        {
            if (app.Protected != null && !Unlocked) return false;   // removing it breaks Windows
            var (exe, args) = SplitCommand(app.Uninstall);
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
                if (p == null) return false;
                await p.WaitForExitAsync();
                return true;
            }
            catch (Exception ex)
            {
                CrashLog.Note("uninstall " + app.Name + ": " + ex.Message);
                return false;
            }
        }

        internal static (string Exe, string Args) SplitCommand(string command)
        {
            string c = Environment.ExpandEnvironmentVariables(command.Trim());
            // MsiExec /I{guid} opens the "change" screen in some entries: /X removes.
            if (c.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                int brace = c.IndexOf('{');
                if (brace >= 0)
                {
                    int end = c.IndexOf('}', brace);
                    if (end > brace) return ("msiexec.exe", "/X" + c[brace..(end + 1)]);
                }
                int sp = c.IndexOf(' ');
                return ("msiexec.exe", sp > 0 ? c[(sp + 1)..] : "");
            }
            if (c.StartsWith('"'))
            {
                int end = c.IndexOf('"', 1);
                if (end > 0) return (c[1..end], c[(end + 1)..].Trim());
            }
            // Unquoted: the path ends at ".exe" (paths have spaces: C:\Program Files\...).
            int exeEnd = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd > 0) return (c[..(exeEnd + 4)], c[(exeEnd + 4)..].Trim());
            int space = c.IndexOf(' ');
            return space > 0 ? (c[..space], c[(space + 1)..]) : (c, "");
        }

        // ---- Windows / Store apps --------------------------------------------------------------

        // ---- Protected: removing these breaks Windows, so they stay -------------------------------

        private static string WindowsPart => Lang.T("جزء من ويندوز. لو انحذف تخرب قائمة ابدأ أو البحث أو التاسك بار");
        private static string StorePart => Lang.T("بدونه ما تقدر تثبّت ولا تصلّح أي برنامج من المتجر");
        private static string SecurityPart => Lang.T("حماية ويندوز (مكافح الفيروسات وجدار الحماية)");
        private static string LanguagePart => Lang.T("لغة ويندوز. لو انحذفت تتغير لغة الجهاز وتخرب بعض النصوص");
        private static string RuntimePart => Lang.T("برامج كثيرة وأجزاء من ويندوز تحتاجه عشان تشتغل");
        private static string DriverPart => Lang.T("تعريف من تعريفات الجهاز. لو انحذف ممكن تطفي الشاشة أو الصوت أو النت");

        /// <summary>Why this Store / built-in package must stay, or null if it can go.</summary>
        internal static string? PackageProtection(string id)
        {
            bool Is(params string[] names) => names.Any(n => id.Equals(n, StringComparison.OrdinalIgnoreCase));
            bool Starts(params string[] names) => names.Any(n => id.StartsWith(n, StringComparison.OrdinalIgnoreCase));

            if (Is("Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.Winget.Source"))
                return StorePart;
            if (Is("Microsoft.SecHealthUI")) return SecurityPart;
            if (Starts("Microsoft.LanguageExperiencePack")) return LanguagePart;
            if (Starts("Microsoft.WindowsAppRuntime", "MicrosoftCorporationII.WinAppRuntime", "Microsoft.WinAppRuntime",
                       "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.NET.", "Microsoft.Services.Store",
                       "Microsoft.DirectXRuntime", "Microsoft.WidgetsPlatformRuntime"))
                return RuntimePart;
            // Windows' own pieces (Start, search, taskbar, sign-in, file explorer…). Widgets, Photos, Dev Home can go.
            if (Starts("MicrosoftWindows.Client.", "MicrosoftWindows.UndockedDevKit", "Microsoft.Windows.", "windows.",
                       "Microsoft.AAD.", "Microsoft.AccountsControl", "Microsoft.StartExperiencesApp", "Microsoft.ECApp",
                       "Microsoft.LockApp", "Microsoft.CredDialogHost", "Microsoft.Win32WebViewHost", "Microsoft.BioEnrollment",
                       "Microsoft.ApplicationCompatibilityEnhancements")
                && !Is("MicrosoftWindows.Client.WebExperience", "Microsoft.Windows.Photos", "Microsoft.Windows.DevHome",
                       "Microsoft.Windows.Ai.Copilot.Provider"))
                return WindowsPart;
            return null;
        }

        /// <summary>Why this desktop program must stay, or null if it can go.</summary>
        internal static string? ProgramProtection(string name, string publisher)
        {
            bool Has(string s) => name.Contains(s, StringComparison.OrdinalIgnoreCase);
            bool microsoft = publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
            if (Has("Visual C++") && Has("Redistributable")) return RuntimePart;
            if (microsoft && (Has(".NET") || Has("Windows Desktop Runtime") || Has("ASP.NET Core") || Has("Windows App Runtime")
                              || Has("DirectX") || Has("Update Health Tools") || Has("GameInput") || Has("WebView2")))
                return RuntimePart;
            // Graphics, sound, network, chipset… drivers.
            if (Has("Driver") || Has("Chipset") || Has("Management Engine") || Has("Rapid Storage") || Has("Serial IO")
                || Has("Bluetooth") || Has("Wi-Fi") || Has("Wireless LAN") || Has("Ethernet") || Has("PhysX")
                || Has("NVIDIA HD Audio") || Has("High Definition Audio"))
                return DriverPart;
            return null;
        }

        public static List<App> LoadStoreApps()
        {
            var list = new List<App>();
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty))
            {
                try
                {
                    if (pkg.IsFramework || pkg.IsResourcePackage || pkg.IsBundle) continue;
                    // System-signed ones are Windows itself (Settings, the shell…): Windows won't remove them.
                    if (pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) continue;
                    if (pkg.Id.Name.StartsWith("Microsoft.MicrosoftEdge", StringComparison.OrdinalIgnoreCase)) continue;  // Edge: its own card
                    string name = "";
                    try { name = pkg.DisplayName; } catch { }
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = pkg.Id.Name;
                    string? logo = null;
                    try { logo = pkg.Logo?.LocalPath; } catch { }
                    string pub = "";
                    try { pub = pkg.PublisherDisplayName; } catch { }
                    var v = pkg.Id.Version;
                    list.Add(new App
                    {
                        Kind = Kind.StoreApp,
                        Name = name,
                        Publisher = pub,
                        Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                        LogoPath = logo,
                        PackageFullName = pkg.Id.FullName,
                        Protected = PackageProtection(pkg.Id.Name),
                    });
                }
                catch { }
            }
            return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Removes a Store / built-in app for this user. Null if it worked, else Windows' reason.</summary>
        public static async Task<string?> RemoveStoreAppAsync(App app)
        {
            if (app.Protected != null && !Unlocked) return app.Protected;   // removing it breaks Windows
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var result = await pm.RemovePackageAsync(app.PackageFullName).AsTask();
                // The truth is whether it's still installed for this user (IsRegistered doesn't mean that here).
                bool stillThere = false;
                try { stillThere = pm.FindPackageForUser(string.Empty, app.PackageFullName) != null; } catch { }
                if (!stillThere) return null;
                string error = result.ErrorText ?? "";
                if (result.ExtendedErrorCode != null) error = $"0x{result.ExtendedErrorCode.HResult:X8} " + error;
                CrashLog.Note("remove app " + app.PackageFullName + ": " + error);
                return error.Trim();
            }
            catch (Exception ex)
            {
                CrashLog.Note("remove app " + app.PackageFullName + ": " + ex.Message);
                return ex.Message;
            }
        }

        // ---- Microsoft Edge --------------------------------------------------------------------

        private const string EdgeStableGuid = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";   // Edge (not WebView2)
        private const string EdgeUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge";

        /// <summary>Edge's setup.exe uninstall command, or null if Edge isn't installed.</summary>
        public static string? EdgeUninstallCommand()
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var k = baseKey.OpenSubKey(EdgeUninstallKey);
                    if (k?.GetValue("UninstallString") is string s && s.Length > 0)
                    {
                        var (exe, _) = SplitCommand(s);
                        if (File.Exists(exe)) return s;
                    }
                }
                catch { }
            }
            return null;
        }

        public static bool EdgeInstalled => EdgeUninstallCommand() != null;

        public static string? EdgeVersion
        {
            get
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                    using var k = baseKey.OpenSubKey(EdgeUninstallKey);
                    return k?.GetValue("DisplayVersion") as string;
                }
                catch { return null; }
            }
        }

        /// <summary>Is Edge blocked from coming back (set by Wibn when it removed it)?</summary>
        public static bool EdgeBlocked
        {
            get
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\EdgeUpdate");
                    return k?.GetValue("Install" + EdgeStableGuid) is int v && v == 0;
                }
                catch { return false; }
            }
        }

        /// <summary>Runs "WinPlus.exe --edge remove|allow" as admin. False if the user said no or it failed.</summary>
        public static async Task<bool> RunEdgeHelperAsync(string action)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true, Verb = "runas", Arguments = "--edge " + action,
                });
                if (p == null) return false;
                await p.WaitForExitAsync();
                return p.ExitCode == 0;
            }
            catch { return false; }   // "No" on the admin prompt
        }

        /// <summary>Runs inside the elevated helper: WinPlus.exe --edge remove|allow.</summary>
        public static int RunElevatedHelper(string[] args)
        {
            try
            {
                return args[1] switch
                {
                    "remove" => RemoveEdge(),
                    "allow" => AllowEdge(),
                    _ => 2,
                };
            }
            catch (Exception ex)
            {
                CrashLog.Write("edge helper", ex);
                return 1;
            }
        }

        private static int RemoveEdge()
        {
            string? cmd = EdgeUninstallCommand();
            if (cmd == null) return 0;   // already gone
            var (exe, args) = SplitCommand(cmd);

            // Edge's setup refuses outside the EU unless it thinks the old Edge is still there:
            // an empty placeholder for it does that. Removed again right after.
            string legacyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                                            "SystemApps", "Microsoft.MicrosoftEdge_8wekyb3d8bbwe");
            string legacyExe = Path.Combine(legacyDir, "MicrosoftEdge.exe");
            bool madeDir = !Directory.Exists(legacyDir), madeExe = false;
            try
            {
                if (!File.Exists(legacyExe))
                {
                    Directory.CreateDirectory(legacyDir);
                    File.WriteAllBytes(legacyExe, Array.Empty<byte>());
                    madeExe = true;
                }
            }
            catch { }
            try
            {
                using (var dev = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
                                            .CreateSubKey(@"SOFTWARE\Microsoft\EdgeUpdateDev"))
                    dev.SetValue("AllowUninstall", "", RegistryValueKind.String);
            }
            catch { }

            // Stop Windows Update / Edge's updater putting it back (WebView2 is a different GUID: untouched).
            BlockEdge(true);

            if (!args.Contains("--force-uninstall")) args += " --force-uninstall";
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }))
                p?.WaitForExit(180_000);

            try { if (madeExe) File.Delete(legacyExe); } catch { }
            try { if (madeDir && !Directory.EnumerateFileSystemEntries(legacyDir).Any()) Directory.Delete(legacyDir); } catch { }
            try
            {
                using var dev = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
                                           .OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdateDev", true);
                dev?.DeleteValue("AllowUninstall", false);
            }
            catch { }

            // Its shortcuts, if setup left any.
            foreach (var lnk in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Microsoft Edge.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "Microsoft Edge.lnk"),
            })
            {
                try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
            }

            if (EdgeUninstallCommand() == null) return 0;
            BlockEdge(false);   // didn't go: don't leave the block behind
            return 1;
        }

        private static int AllowEdge()
        {
            BlockEdge(false);
            return 0;
        }

        private static void BlockEdge(bool block)
        {
            using (var pol = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\EdgeUpdate"))
            {
                if (block) pol.SetValue("Install" + EdgeStableGuid, 0, RegistryValueKind.DWord);
                else pol.DeleteValue("Install" + EdgeStableGuid, false);
            }
            using var upd = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\EdgeUpdate");
            if (block) upd.SetValue("DoNotUpdateToEdgeWithChromium", 1, RegistryValueKind.DWord);
            else upd.DeleteValue("DoNotUpdateToEdgeWithChromium", false);
        }
    }
}
