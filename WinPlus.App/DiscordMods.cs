using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WinPlus
{
    /// <summary>
    /// Discord add-ons. They are plugins in our own build of Vencord (WinPlus.App\DiscordMod, made by
    /// update-discord-mod.ps1), put in %LOCALAPPDATA%\WinPlus\discord\vencord and loaded by a small
    /// app.asar in Discord's resources (Discord's own one is kept as _app.asar, like Vencord's installer
    /// does). Our build has Vencord's updater off: with it on, Vencord replaced itself with the official
    /// build, which has none of our plugins, and the add-ons were gone (that was AppleEmojis' bug).
    /// The plugins are turned on in Vencord's settings.json, the same file a normal Vencord uses, so the
    /// user's other Vencord plugins and settings stay.
    /// The build is kept fresh: GitHub makes it again from the newest Vencord every 6 hours (the "discord-mod"
    /// release, see .github\workflows\discord-mod.yml). Before an add-on goes in, and a little after Wibn starts,
    /// the newest of that one, the one on the PC and the one inside Wibn is the one used.
    /// </summary>
    internal static class DiscordMods
    {
        /// <summary>An add-on: a Vencord plugin, and the plugin's setting that turns it on ("enabled"; for a plugin
        /// Vencord always runs, like NoTrack, its own switch).</summary>
        public sealed record Mod(string Plugin, string Name, string Description, string Icon, string Setting = "enabled");

        public static readonly Mod[] All =
        {
            new("AppleEmojis", Lang.T("إيموجي آيفون"),
                Lang.T("يحوّل كل إيموجي ديسكورد لإيموجي الآيفون: في الرسايل والرياكشن وقائمة الإيموجي والحالات"), ""),
            new("ClientTheme", Lang.T("لون ديسكورد"),
                Lang.T("يلوّن ديسكورد كله باللون اللي تختاره: الخلفيات والقوائم والرسايل"), "\uE790"),
            new("VolumeBooster", Lang.T("رفع الصوت"),
                Lang.T("شريط صوت أي شخص أو ستريم يوصل لضعف الحد العادي، لو صوته واطي"), "\uE767"),
            new("NoTrack", Lang.T("منع التتبّع"),
                Lang.T("يوقف تتبّع ديسكورد لاستخدامك وتقارير الأعطال اللي يرسلها عنك"), "\uE72E", "disableAnalytics"),
        };

        public static readonly Mod ClientTheme = All.First(m => m.Plugin == "ClientTheme");

        // wibn-extension.zip: the same build as a browser extension, for Dorion (see SyncDorion).
        private static readonly string[] Files = { "patcher.js", "preload.js", "renderer.js", "renderer.css", "renderer.js.LEGAL.txt", "wibn-extension.zip" };
        private const string ReleaseUrl = "https://github.com/YosefY77/wibn/releases/download/discord-mod/";
        private static readonly string[] Clients = { "Discord", "DiscordPTB", "DiscordCanary" };

        private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static string ModDir => Path.Combine(LocalAppData, "WinPlus", "discord");
        private static string LoaderDir => Path.Combine(ModDir, "vencord");
        private static string PatcherPath => Path.Combine(LoaderDir, "patcher.js");
        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vencord", "settings", "settings.json");

        private const long StubMax = 100 * 1024;   // a loader app.asar is tiny, Discord's own is megabytes

        // ---- State --------------------------------------------------------------------------------

        /// <summary>The resources folder of a client's newest version (Discord keeps the old ones a while).</summary>
        private static string? Resources(string client)
        {
            try
            {
                string dir = Path.Combine(LocalAppData, client);
                if (!Directory.Exists(dir)) return null;
                var app = Directory.GetDirectories(dir, "app-*")
                    .OrderByDescending(d => Version.TryParse(Path.GetFileName(d)[4..], out var v) ? v : new Version(0, 0))
                    .FirstOrDefault();
                string? res = app == null ? null : Path.Combine(app, "resources");
                return res != null && Directory.Exists(res) ? res : null;
            }
            catch { return null; }
        }

        public static bool DiscordInstalled => Clients.Any(c => Resources(c) != null);

        private static bool IsOurLoader(string asar)
        {
            try
            {
                if (!File.Exists(asar) || new FileInfo(asar).Length >= StubMax) return false;
                string text = Encoding.UTF8.GetString(File.ReadAllBytes(asar)).Replace("\\\\", "\\");
                return text.Contains(PatcherPath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool Injected => Clients.Any(c => Resources(c) is string r && IsOurLoader(Path.Combine(r, "app.asar")));

        /// <summary>On in Discord, or in Dorion (the light Discord).</summary>
        public static bool IsOn(Mod mod) => PluginEnabled(mod) && ((Injected && File.Exists(PatcherPath)) || Directory.Exists(DorionExtension));

        /// <summary>A Discord to add to: the regular one or Dorion.</summary>
        public static bool AnyDiscord => DiscordInstalled || Dorion.Installed;

        // ---- Vencord's settings.json -------------------------------------------------------------

        private static JsonObject ReadSettings()
        {
            if (!File.Exists(SettingsPath)) return new JsonObject();
            var node = JsonNode.Parse(File.ReadAllText(SettingsPath), null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return node as JsonObject ?? throw new InvalidOperationException(Lang.T("ملف إعدادات Vencord خربان"));
        }

        private static bool PluginEnabled(Mod mod)
        {
            try { return ReadSettings()["plugins"]?[mod.Plugin]?[mod.Setting]?.GetValue<bool>() == true; }
            catch { return false; }
        }

        private static void SetPlugin(Mod mod, bool on) => SetValue(mod.Plugin, mod.Setting, on);

        private static void SetValue(string plugin, string key, JsonNode value)
        {
            var root = ReadSettings();
            if (root["plugins"] is not JsonObject plugins) root["plugins"] = plugins = new JsonObject();
            if (plugins[plugin] is not JsonObject p) plugins[plugin] = p = new JsonObject();
            p[key] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            File.WriteAllText(SettingsPath, json, new UTF8Encoding(false));
        }

        /// <summary>ClientTheme's color ("RRGGBB"), Vencord's default if none was chosen.</summary>
        public static string ThemeColor()
        {
            try { return ReadSettings()["plugins"]?["ClientTheme"]?["color"]?.GetValue<string>() ?? "313338"; }
            catch { return "313338"; }
        }

        /// <summary>A new color for ClientTheme: Discord reads it as it starts, so it's opened again if it's open.</summary>
        public static Task SetThemeColorAsync(string hex) => Task.Run(() =>
        {
            var running = StopDiscord();
            try { SetValue("ClientTheme", "color", hex); }
            finally { StartDiscord(running); }
            SyncDorion(restart: true);
        });

        // ---- Files ------------------------------------------------------------------------------

        private static byte[] Embedded(string name)
        {
            using var s = typeof(DiscordMods).Assembly.GetManifestResourceStream("WinPlus.DiscordMod." + name)
                ?? throw new FileNotFoundException(name);
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }

        // ---- Which build (version.txt: "<when it was built, UTC> <Vencord's commit>") -------------------

        private static string VersionPath => Path.Combine(LoaderDir, "version.txt");

        /// <summary>The build time, to tell which is newer (ISO text in UTC: compared as text).</summary>
        private static string Stamp(string? version) => version?.Trim().Split(' ')[0] ?? "";

        private static string? InstalledVersion()
        {
            try { return File.Exists(VersionPath) && File.Exists(PatcherPath) ? File.ReadAllText(VersionPath).Trim() : null; }
            catch { return null; }
        }

        private static string EmbeddedVersion => Encoding.UTF8.GetString(Embedded("version.txt")).Trim();

        /// <summary>The build inside Wibn, where the one on the PC is older (or missing).</summary>
        private static void WriteEmbedded()
        {
            Directory.CreateDirectory(LoaderDir);
            File.WriteAllText(Path.Combine(LoaderDir, "package.json"), "{}");
            foreach (var f in Files) File.WriteAllBytes(Path.Combine(LoaderDir, f), Embedded(f));
            File.WriteAllText(VersionPath, EmbeddedVersion);
        }

        private static readonly System.Net.Http.HttpClient Http = MakeHttp();

        private static System.Net.Http.HttpClient MakeHttp()
        {
            var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Wibn");
            return h;
        }

        /// <summary>
        /// Makes sure the newest build is on the PC: the one on GitHub (made from the newest Vencord) if it's newer
        /// than this one, else the one inside Wibn if that's newer. Offline: what's here (or inside Wibn) is used.
        /// Gives back whether it was updated.
        /// </summary>
        public static async Task<bool> EnsureLatestAsync()
        {
            string? have = InstalledVersion();
            string best = Stamp(have);
            bool updated = false;
            if (string.CompareOrdinal(Stamp(EmbeddedVersion), best) > 0)
            {
                WriteEmbedded();
                best = Stamp(EmbeddedVersion);
                updated = have != null;
            }

            string? remote = null;
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                remote = (await Http.GetStringAsync(ReleaseUrl + "version.txt", quick.Token)).Trim();
            }
            catch { }
            if (remote == null || Stamp(remote).Length < 10 || string.CompareOrdinal(Stamp(remote), best) <= 0) return updated;

            // Downloaded next to it first, then put in place: a broken download never leaves half a build.
            string tmp = Path.Combine(ModDir, "download");
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                foreach (var f in Files)
                    await File.WriteAllBytesAsync(Path.Combine(tmp, f), await Http.GetByteArrayAsync(ReleaseUrl + f));
                if (new FileInfo(Path.Combine(tmp, "renderer.js")).Length < 100_000) return updated;   // not a real build
                Directory.CreateDirectory(LoaderDir);
                File.WriteAllText(Path.Combine(LoaderDir, "package.json"), "{}");
                foreach (var f in Files) File.Copy(Path.Combine(tmp, f), Path.Combine(LoaderDir, f), true);
                File.WriteAllText(VersionPath, remote);
                return true;
            }
            catch (Exception ex)
            {
                CrashLog.Write("discord add-ons download", ex);
                return updated;
            }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
        }

        /// <summary>A little after Wibn starts: add-ons already added get the newest build (Discord takes it on its next start).</summary>
        public static async Task RefreshIfInstalled()
        {
            try
            {
                if (File.Exists(PatcherPath)) await EnsureLatestAsync();
                SyncDorion(restart: false);   // a newer build for Dorion too (it takes it on its next start)
            }
            catch { }
        }

        // ---- Dorion (the light Discord) ------------------------------------------------------------------
        //
        // Dorion is Discord in Windows' WebView2, so the desktop build can't go in it. But it loads every folder in
        // its "extensions" folder as a browser extension, and Vencord comes as one too: the same build (with the same
        // plugins) as an extension goes there. Vencord's extension keeps its settings in the page (localStorage), not
        // in settings.json: a small script that runs just before it (wibn-settings.js) turns on there exactly what's
        // on here, with ClientTheme's color. So whatever is added in Wibn is in Dorion too.

        private static string DorionExtension => Path.Combine(Dorion.Dir, "extensions", "WibnVencord");

        /// <summary>
        /// Dorion gets the add-ons that are on (or loses them all when none is). restart: Dorion takes extensions only
        /// as it starts, so an open one is opened again.
        /// </summary>
        public static void SyncDorion(bool restart)
        {
            try
            {
                if (!Dorion.Installed) return;
                var on = All.Where(PluginEnabled).ToList();
                bool running = restart && Dorion.Running;
                if (running) Dorion.Stop();
                try
                {
                    if (on.Count == 0)
                    {
                        if (Directory.Exists(DorionExtension)) Directory.Delete(DorionExtension, true);
                        return;
                    }
                    if (!File.Exists(Path.Combine(LoaderDir, "wibn-extension.zip")) ||
                        string.CompareOrdinal(Stamp(EmbeddedVersion), Stamp(InstalledVersion())) > 0)
                        WriteEmbedded();

                    // The extension itself, again only when the build changed (its version is kept next to it).
                    string stampFile = Path.Combine(DorionExtension, "wibn-version.txt");
                    string build = InstalledVersion() ?? EmbeddedVersion;
                    if (!File.Exists(stampFile) || File.ReadAllText(stampFile).Trim() != build)
                    {
                        if (Directory.Exists(DorionExtension)) Directory.Delete(DorionExtension, true);
                        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(LoaderDir, "wibn-extension.zip"), DorionExtension);
                        // wibn-settings.js runs right before Vencord, in the page.
                        string manifestPath = Path.Combine(DorionExtension, "manifest.json");
                        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
                        foreach (var cs in manifest["content_scripts"]!.AsArray())
                        {
                            var js = cs!["js"]!.AsArray();
                            if (js.Any(x => x?.GetValue<string>() == "dist/Vencord.js")) js.Insert(0, "wibn-settings.js");
                        }
                        manifest["name"] = "Wibn add-ons";
                        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                        File.WriteAllText(stampFile, build);
                    }

                    // What's on here, on there too (and what's off, off).
                    var plugins = new JsonObject();
                    foreach (var m in All)
                    {
                        bool isOn = on.Contains(m);
                        var p = new JsonObject { [m.Setting] = isOn };
                        if (m.Setting != "enabled") p["enabled"] = true;   // a plugin Vencord always runs: only its switch
                        if (m == ClientTheme) p["color"] = ThemeColor();
                        plugins[m.Plugin] = p;
                    }
                    string wanted = plugins.ToJsonString();
                    string script = """
                        (() => { try {
                          const want = WANT;
                          const s = JSON.parse(localStorage.getItem("VencordSettings") || "{}");
                          s.plugins = s.plugins || {};
                          for (const [k, v] of Object.entries(want)) s.plugins[k] = Object.assign(s.plugins[k] || {}, v);
                          localStorage.setItem("VencordSettings", JSON.stringify(s));
                        } catch (e) { console.error("[Wibn] add-on settings", e); } })();
                        """.Replace("WANT", wanted);
                    File.WriteAllText(Path.Combine(DorionExtension, "wibn-settings.js"), script, new UTF8Encoding(false));

                    // Dorion can load the official Vencord itself (its settings → Client Mods): two Vencords would clash.
                    string cfgPath = Path.Combine(Dorion.Dir, "config.json");
                    if (File.Exists(cfgPath) && JsonNode.Parse(File.ReadAllText(cfgPath)) is JsonObject cfg && cfg["client_mods"] is JsonArray mods)
                    {
                        var keep = mods.Select(x => x?.GetValue<string>()).Where(x => x is not ("Vencord" or "Equicord")).ToList();
                        if (keep.Count != mods.Count)
                        {
                            cfg["client_mods"] = new JsonArray(keep.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                            File.WriteAllText(cfgPath, cfg.ToJsonString(), new UTF8Encoding(false));
                        }
                    }
                }
                finally { if (running) Dorion.Open(); }
            }
            catch (Exception ex) { CrashLog.Write("dorion add-ons", ex); }
        }

        /// <summary>A minimal asar: index.js that loads our patcher.js, and a package.json.</summary>
        private static byte[] LoaderAsar()
        {
            string js = "require(" + JsonSerializer.Serialize(PatcherPath) + ");";
            byte[] index = Encoding.UTF8.GetBytes(js);
            byte[] pkg = Encoding.UTF8.GetBytes("{\"name\":\"discord\",\"main\":\"index.js\"}");
            byte[] header = Encoding.UTF8.GetBytes(
                "{\"files\":{\"index.js\":{\"size\":" + index.Length + ",\"offset\":\"0\"},\"package.json\":{\"size\":" + pkg.Length + ",\"offset\":\"" + index.Length + "\"}}}");
            int padded = (header.Length + 3) & ~3;
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write(4u);                         // pickle: its payload is one uint32,
            w.Write((uint)(8 + padded));         //   the size of the header pickle
            w.Write((uint)(4 + padded));         // header pickle: payload size,
            w.Write((uint)header.Length);        //   string length, string, padding
            w.Write(header);
            w.Write(new byte[padded - header.Length]);
            w.Write(index);
            w.Write(pkg);
            return m.ToArray();
        }

        private static string Previous(string client) => Path.Combine(ModDir, "previous-" + client + ".asar");

        private static void Inject(string client, string res)
        {
            string asar = Path.Combine(res, "app.asar"), backup = Path.Combine(res, "_app.asar");
            if (File.Exists(asar))
            {
                if (new FileInfo(asar).Length >= StubMax)
                {
                    // Discord's own: keep it as _app.asar (a newer Discord replaces an older backup).
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(asar, backup);
                }
                else if (!IsOurLoader(asar))
                {
                    // Another loader (e.g. the official Vencord): kept, to put back when the add-ons go.
                    File.Copy(asar, Previous(client), true);
                }
            }
            if (!File.Exists(backup)) throw new IOException(Lang.T("ما لقيت ملفات ديسكورد الأصلية. ثبّت ديسكورد من جديد وجرّب مرة ثانية."));
            File.WriteAllBytes(asar, LoaderAsar());
        }

        private static void Restore(string client, string res)
        {
            string asar = Path.Combine(res, "app.asar"), backup = Path.Combine(res, "_app.asar");
            if (!IsOurLoader(asar)) return;
            string prev = Previous(client);
            if (File.Exists(prev))
            {
                File.Copy(prev, asar, true);
                File.Delete(prev);
            }
            else if (File.Exists(backup))
            {
                File.Delete(asar);
                File.Move(backup, asar);
            }
        }

        // ---- Discord itself ---------------------------------------------------------------------

        /// <summary>Closes every Discord (its files are in use while it runs); gives back the ones that were open.</summary>
        private static List<string> StopDiscord()
        {
            var running = new List<string>();
            foreach (var c in Clients)
            {
                var procs = Process.GetProcessesByName(c);
                if (procs.Length > 0) running.Add(c);
                foreach (var p in procs)
                {
                    try { p.Kill(true); p.WaitForExit(5000); } catch { }
                    p.Dispose();
                }
            }
            if (running.Count > 0) Thread.Sleep(1200);   // let Windows let go of the files
            return running;
        }

        private static void StartDiscord(IEnumerable<string> clients)
        {
            foreach (var c in clients)
            {
                try
                {
                    string update = Path.Combine(LocalAppData, c, "Update.exe");
                    if (File.Exists(update)) Process.Start(new ProcessStartInfo(update, "--processStart " + c + ".exe") { UseShellExecute = true });
                }
                catch { }
            }
        }

        // ---- Add / remove -----------------------------------------------------------------------

        /// <summary>
        /// Adds an add-on: first the newest Vencord build (downloaded if there's a newer one), then Discord is closed,
        /// the add-on turned on and the loader put in, and Discord opened again. status: what it's doing now.
        /// </summary>
        public static async Task InstallAsync(Mod mod, Action<string>? status = null)
        {
            var clients = Clients.Where(c => Resources(c) != null).ToList();
            if (clients.Count == 0 && !Dorion.Installed) throw new InvalidOperationException(Lang.T("ديسكورد مو مثبت على الجهاز."));
            status?.Invoke(Lang.T("أتأكد إن Vencord آخر نسخة…"));
            bool updated = await EnsureLatestAsync();
            if (!File.Exists(PatcherPath)) WriteEmbedded();
            status?.Invoke(updated ? Lang.T("تحدّث Vencord لآخر نسخة، جاري الإضافة…") : Lang.T("جاري الإضافة…"));
            await Task.Run(() =>
            {
                var running = StopDiscord();
                try
                {
                    SetPlugin(mod, true);
                    foreach (var c in clients) Inject(c, Resources(c)!);
                }
                finally { StartDiscord(running); }
                SyncDorion(restart: true);   // the light Discord gets it too
            });
        }

        public static Task UninstallAsync(Mod mod) => Task.Run(() =>
        {
            var running = StopDiscord();
            try
            {
                SetPlugin(mod, false);
                // The last add-on gone: Discord goes back to how it was.
                if (!All.Any(m => m != mod && PluginEnabled(m)))
                    foreach (var c in Clients)
                        if (Resources(c) is string res) Restore(c, res);
            }
            finally { StartDiscord(running); }
            SyncDorion(restart: true);
        });
    }
}
