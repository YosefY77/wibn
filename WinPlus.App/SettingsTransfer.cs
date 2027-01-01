using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Wibn's settings in one small file (.wibn, JSON), and back: every setting under HKCU\Software\WinPlus and a few
    /// small files (appointments, the Start button's picture…).
    ///
    /// Only settings. Never in it: anything personal (your wallpapers, your calendar's appointments, the city for
    /// prayer and weather, what you open most; and never at all: what you copied, the quick note, the shelf and the
    /// download history, which live in their own files or only in memory and aren't read here), anything private
    /// (the phone's pairing code, the cookies for downloads), this PC's programs (pins), and what belongs to this PC
    /// only while Wibn runs (window handles, work areas, Windows' own pointers and colors kept to put back, the locked
    /// files' list). A file from before that has some of these brings them in neither (the same list is skipped).
    ///
    /// A file brought in is applied at Wibn's next start, before anything reads a setting (while it runs, closing
    /// writes some settings again, e.g. where the bars are). The settings it had before are kept in
    /// settings-backup.wibn first.
    /// </summary>
    internal static class SettingsTransfer
    {
        private const string Root = @"Software\WinPlus";
        private const string Format = "wibn-settings";
        private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus");
        private static string PendingPath => Path.Combine(Folder, "settings-pending.wibn");
        private static string ResetPath => Path.Combine(Folder, "settings-reset.pending");
        public static string BackupPath => Path.Combine(Folder, "settings-backup.wibn");

        /// <summary>The taskbar pins this PC had before settings were brought in (from settings-backup.wibn), or none.</summary>
        public static string[] BackupPins()
        {
            try
            {
                if (!File.Exists(BackupPath)) return Array.Empty<string>();
                var doc = JsonNode.Parse(File.ReadAllText(BackupPath));
                if (doc?["registry"]?["CustomTaskbar"]?["Pins"]?["multi"] is JsonArray list)
                    return list.Select(i => (string?)i ?? "").Where(s => s.Length > 0).ToArray();
            }
            catch (Exception ex) { CrashLog.Write("backup pins", ex); }
            return Array.Empty<string>();
        }

        /// <summary>Small files that are settings too (name in the WinPlus folder).</summary>
        private static readonly string[] Files = { "widgets.json", "start-icon.png" };   // (appointments.json: personal, not any more)

        /// <summary>Never exported (key\value, or just a value name anywhere).</summary>
        private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        {
            @"Phone\Code",                                     // private: the phone's pairing code
            @"Video\CookiesFile", @"Video\UpdatedAt", @"Video\UpdatedDay",
            @"CustomTaskbar\Active", @"CustomTaskbar\AppBars", @"CustomTaskbar\WorkAreas", @"CustomTaskbar\SeenWindowsPins",
            @"TaskbarScroll\AutoHideUserState", @"TaskbarScroll\CursorOrigArrow", @"TaskbarScroll\CursorOrigHand",
            @"TaskbarScroll\SelOrigHilight", @"TaskbarScroll\SelOrigHilightText", @"TaskbarScroll\SelOrigHot",
            @"TaskbarScroll\WhatsNewSeen", @"TaskbarScroll\LockedFiles", @"TaskbarScroll\AppActive",
            // This PC's programs, not settings: on another PC they aren't there (pinned apps showed up empty).
            @"CustomTaskbar\Pins", @"CustomTaskbar\PinsPackaged", @"CustomTaskbar\TrayHidden", @"CustomTaskbar\TrayShown",
            @"GameMode\TaskExe", @"Widgets\DiscordTipShown", @"CustomTaskbar\PinsFromBackup",
            // Wibn's own taskbar and Start menu: this PC's programs, and what Windows had pinned here.
            @"WibnTaskbar\Pins", @"WibnTaskbar\WindowsPinsSeen", @"WibnTaskbar\PinsImported", @"WibnTaskbar\TaskbandPinsImported",
            @"WibnTaskbar\StorePinsImported", @"StartMenu\Pins", @"StartMenu\PinsSet", @"StartMenu\WindowsPinsSeen",
            // Personal: your wallpapers (your pictures and videos), where you are, when you last cleaned.
            @"Wallpapers\List", @"Wallpapers\Current", @"Island\City", @"LastClean",
        };

        /// <summary>Whole keys never exported: personal (what you open most, for the home page).</summary>
        private static readonly string[] SkipKeys = { "PageUse" };
        private static readonly string[] SkipNames = { "AppBar", "WasShared" };

        private static bool Skipped(string key, string name)
        {
            if (Skip.Contains(key.Length == 0 ? name : key + "\\" + name)) return true;
            if (SkipKeys.Any(k => key.Equals(k, StringComparison.OrdinalIgnoreCase) || key.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))) return true;
            if (SkipNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
            string n = name.ToLowerInvariant();
            return n.Contains("cookie") || n.Contains("token") || n.Contains("password");
        }

        // ---- Out ---------------------------------------------------------------------------------------

        /// <summary>Writes every setting into this file.</summary>
        public static void Export(string path) => File.WriteAllText(path, Build().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        private static JsonObject Build()
        {
            var reg = new JsonObject();
            using (var root = Registry.CurrentUser.OpenSubKey(Root))
                if (root != null) ReadKey(root, "", reg);
            var files = new JsonObject();
            foreach (var f in Files)
            {
                string p = Path.Combine(Folder, f);
                if (!File.Exists(p) || new FileInfo(p).Length > 2_000_000) continue;
                files[f] = Convert.ToBase64String(File.ReadAllBytes(p));
            }
            return new JsonObject
            {
                ["format"] = Format,
                ["version"] = UpdateChecker.CurrentText,
                ["saved"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                ["registry"] = reg,
                ["files"] = files,
            };
        }

        private static void ReadKey(RegistryKey key, string path, JsonObject into)
        {
            var values = new JsonObject();
            foreach (var name in key.GetValueNames())
            {
                if (Skipped(path, name)) continue;
                object? v = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var kind = key.GetValueKind(name);
                JsonNode? node = kind switch
                {
                    RegistryValueKind.DWord => new JsonObject { ["dword"] = Convert.ToInt32(v) },
                    RegistryValueKind.QWord => new JsonObject { ["qword"] = Convert.ToInt64(v) },
                    RegistryValueKind.String => new JsonObject { ["string"] = name.StartsWith("Widget_") ? WithoutPrograms(v as string ?? "") : v as string ?? "" },
                    RegistryValueKind.ExpandString => new JsonObject { ["expand"] = v as string ?? "" },
                    RegistryValueKind.MultiString => new JsonObject { ["multi"] = new JsonArray(((string[]?)v ?? Array.Empty<string>()).Select(s => (JsonNode?)s).ToArray()) },
                    RegistryValueKind.Binary => new JsonObject { ["binary"] = Convert.ToBase64String((byte[]?)v ?? Array.Empty<byte>()) },
                    _ => null,
                };
                if (node != null) values[name] = node;
            }
            into[path] = values;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var child = key.OpenSubKey(sub);
                if (child != null) ReadKey(child, path.Length == 0 ? sub : path + "\\" + sub, into);
            }
        }

        /// <summary>
        /// A widget's saved info (JSON): its programs, files and folders (shortcuts, quick bar buttons) are left out,
        /// they're this PC's; the quick bar's own actions ("a:…": mute Discord, calculator…) stay, they work anywhere.
        /// </summary>
        private static string WithoutPrograms(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject info || info["Options"] is not JsonObject options) return json;
                if (options["items"] is JsonNode items)
                {
                    var keep = ((string?)items ?? "").Split('\n').Where(l => l.StartsWith("a:")).ToArray();
                    if (keep.Length > 0) options["items"] = string.Join("\n", keep); else options.Remove("items");
                }
                return info.ToJsonString();
            }
            catch { return json; }
        }

        // ---- In ----------------------------------------------------------------------------------------

        /// <summary>Checks a file (is it Wibn's settings?) and keeps it to apply at the next start. Null = fine, else why not.</summary>
        public static string? Prepare(string path)
        {
            try
            {
                var doc = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (doc == null || (string?)doc["format"] != Format || doc["registry"] is not JsonObject)
                    return Lang.T("هذا الملف مو ملف إعدادات Wibn");
                Directory.CreateDirectory(Folder);
                File.Copy(path, PendingPath, true);
                return null;
            }
            catch (Exception ex)
            {
                CrashLog.Write("settings import", ex);
                return Lang.T("ما قدرت أقرأ الملف");
            }
        }

        // ---- Back to the defaults ----------------------------------------------------------------------

        /// <summary>
        /// Kept by a reset: not options but the user's own things (their lists, pins, shortcuts), what Wibn must
        /// remember to give Windows back (anything skipped by the export: originals, locked files…), the language
        /// and which features are on.
        /// </summary>
        private static readonly HashSet<string> KeepOnReset = new(StringComparer.OrdinalIgnoreCase)
        {
            "Language", @"Hotkeys\List", @"Wallpapers\List", @"Wallpapers\Current", @"Sidebar\Favorites",
            @"StartMenu\Pins", @"StartMenu\PinsSet", @"StartMenu\TaskExe", @"Phone\Port", @"TaskbarScroll\AutoHideActive",
            @"WibnTaskbar\StartIcon",   // the Start button's picture you chose
        };

        private static bool KeptOnReset(string path, string name) =>
            path.Equals("Features", StringComparison.OrdinalIgnoreCase)
            || KeepOnReset.Contains(path.Length == 0 ? name : path + "\\" + name)
            || Skipped(path, name);

        /// <summary>Every setting goes back to its default at the next start (the current ones are saved first).</summary>
        public static void RequestReset()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(ResetPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        }

        private static void ApplyReset()
        {
            if (!File.Exists(ResetPath)) return;
            try
            {
                try { Export(BackupPath); } catch (Exception ex) { CrashLog.Write("settings backup", ex); }   // what it had before
                using (var root = Registry.CurrentUser.OpenSubKey(Root, writable: true))
                    if (root != null) ClearKey(root, "");
                CrashLog.Note("settings reset to defaults");
            }
            catch (Exception ex) { CrashLog.Write("settings reset", ex); }
            finally { try { File.Delete(ResetPath); } catch { } }
        }

        /// <summary>Removes the values of the settings (the keys themselves stay).</summary>
        private static void ClearKey(RegistryKey key, string path)
        {
            foreach (var name in key.GetValueNames())
            {
                if (KeptOnReset(path, name)) continue;
                try { key.DeleteValue(name, false); } catch (Exception ex) { CrashLog.Write("settings reset " + name, ex); }
            }
            foreach (var sub in key.GetSubKeyNames())
            {
                using var child = key.OpenSubKey(sub, writable: true);
                if (child != null) ClearKey(child, path.Length == 0 ? sub : path + "\\" + sub);
            }
        }

        /// <summary>At start, before anything reads a setting: a reset, or a file brought in, is applied (once).</summary>
        public static void ApplyPending()
        {
            ApplyReset();
            if (!File.Exists(PendingPath)) return;
            try
            {
                var doc = JsonNode.Parse(File.ReadAllText(PendingPath)) as JsonObject;
                if (doc?["registry"] is JsonObject reg && (string?)doc["format"] == Format)
                {
                    try { Export(BackupPath); } catch (Exception ex) { CrashLog.Write("settings backup", ex); }   // what it had before
                    foreach (var (path, node) in reg)
                    {
                        if (node is not JsonObject values) continue;
                        using var key = Registry.CurrentUser.CreateSubKey(path.Length == 0 ? Root : Root + "\\" + path);
                        foreach (var (name, v) in values)
                        {
                            if (v is not JsonObject one || Skipped(path, name)) continue;
                            Write(key, name, one);
                        }
                    }
                    if (doc["files"] is JsonObject files)
                        foreach (var (name, v) in files)
                        {
                            if (!Files.Contains(name) || v is null) continue;   // only our own small files, by name
                            File.WriteAllBytes(Path.Combine(Folder, name), Convert.FromBase64String((string)v!));
                        }
                    CrashLog.Note("settings imported");
                }
            }
            catch (Exception ex) { CrashLog.Write("settings import", ex); }
            finally { try { File.Delete(PendingPath); } catch { } }
        }

        private static void Write(RegistryKey key, string name, JsonObject one)
        {
            try
            {
                if (one["dword"] is JsonNode d) key.SetValue(name, (int)d, RegistryValueKind.DWord);
                else if (one["qword"] is JsonNode q) key.SetValue(name, (long)q, RegistryValueKind.QWord);
                else if (one["string"] is JsonNode s) key.SetValue(name, (string)s!, RegistryValueKind.String);
                else if (one["expand"] is JsonNode x) key.SetValue(name, (string)x!, RegistryValueKind.ExpandString);
                else if (one["multi"] is JsonArray m) key.SetValue(name, m.Select(i => (string?)i ?? "").ToArray(), RegistryValueKind.MultiString);
                else if (one["binary"] is JsonNode b) key.SetValue(name, Convert.FromBase64String((string)b!), RegistryValueKind.Binary);
            }
            catch (Exception ex) { CrashLog.Write("settings import " + name, ex); }
        }
    }
}
