using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Downloads videos (or just the audio) from a link: YouTube, Instagram, X,
    /// Reddit, TikTok and the hundreds of other sites yt-dlp knows. Spotify songs
    /// are encrypted, so for those the same song is looked up on YouTube.
    ///
    /// yt-dlp.exe (open source) is downloaded once into %LOCALAPPDATA%\WinPlus\yt-dlp.
    /// FFmpeg, when there, gives the best quality (separate video + audio joined)
    /// and MP3; without it, the best single file the site offers.
    ///
    /// Nothing runs in the background: one shortcut (RegisterHotKey) and, while a
    /// download is going, one yt-dlp process.
    /// </summary>
    internal static class VideoDownloader
    {
        private const string OurKey = @"Software\WinPlus\Video";
        private const int HotkeyId = 0xB001;
        private const int WM_HOTKEY = 0x0312;

        public static string Folder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "yt-dlp");
        public static string ExePath => Path.Combine(Folder, "yt-dlp.exe");
        public static bool IsInstalled => File.Exists(ExePath);

        // ---- Settings ---------------------------------------------------------------------

        /// <summary>The shortcut's own switch (the feature itself is in Features).</summary>
        public static bool Enabled
        {
            get => GetInt("Enabled", 1) != 0;
            set { SetInt("Enabled", value ? 1 : 0); Refresh(); }
        }

        /// <summary>Ctrl+H by default.</summary>
        public static uint HotkeyMods
        {
            get => (uint)GetInt("HotkeyMods", (int)HotkeyManager.MOD_CONTROL);
            set => SetInt("HotkeyMods", (int)value);
        }

        public static uint HotkeyKey
        {
            get => (uint)GetInt("HotkeyKey", 0x48 /* H */);
            set => SetInt("HotkeyKey", (int)value);
        }

        public static string HotkeyText => HotkeyManager.KeyText(HotkeyMods, HotkeyKey);

        /// <summary>false = video, true = audio only (MP3).</summary>
        public static bool AudioOnly
        {
            get => GetInt("AudioOnly", 0) != 0;
            set => SetInt("AudioOnly", value ? 1 : 0);
        }

        /// <summary>The quality last picked in the download panel (pixels high, 0 = the best).</summary>
        public static int LastHeight
        {
            get => GetInt("LastHeight", 0);
            set => SetInt("LastHeight", value);
        }

        /// <summary>The video's kind last picked in the download panel: 0 MP4, 1 MKV, 2 WEBM.</summary>
        public static int LastVideoFormat
        {
            get => Math.Clamp(GetInt("LastVideoFormat", 0), 0, 2);
            set => SetInt("LastVideoFormat", value);
        }

        /// <summary>The sound's kind last picked in the download panel: 0 MP3, 1 M4A, 2 OPUS, 3 WAV, 4 FLAC.</summary>
        public static int LastAudioFormat
        {
            get => Math.Clamp(GetInt("LastAudioFormat", 0), 0, 4);
            set => SetInt("LastAudioFormat", value);
        }

        /// <summary>The MP3 quality last picked in the download panel (kilobits a second).</summary>
        public static int LastMp3Kbps
        {
            get => GetInt("LastMp3Kbps", 320) is var k && k is 320 or 192 or 128 ? k : 320;
            set => SetInt("LastMp3Kbps", value);
        }

        /// <summary>Where finished files go (the user's Downloads folder by default).</summary>
        public static string SaveFolder
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(OurKey);
                if (key?.GetValue("Folder") is string f && f.Length > 0 && Directory.Exists(f)) return f;
                return DownloadsOrganizer.DownloadsFolder;
            }
            set
            {
                using var key = Registry.CurrentUser.CreateSubKey(OurKey);
                if (string.IsNullOrEmpty(value)) key.DeleteValue("Folder", false);
                else key.SetValue("Folder", value);
            }
        }

        /// <summary>
        /// Signed in (Wibn's sign-in window, or a cookies.txt the user picked), kept encrypted
        /// in <see cref="CookieVault"/>. Used only when a site wants a sign-in.
        /// </summary>
        public static bool HasSignIn => CookieVault.HasSignIn;

        /// <summary>
        /// Also try the default browser's sign-ins when a site wants one. Off unless the user
        /// turns it on: it reads the browser's own sessions.
        /// </summary>
        public static bool UseBrowser
        {
            get => GetInt("UseBrowser", 0) != 0;
            set => SetInt("UseBrowser", value ? 1 : 0);
        }

        /// <summary>
        /// The PC's default browser, as the tools name it ("firefox", "chrome"…) and as people
        /// know it, or null when it's one they can't read. Chromium browsers (Chrome, Edge,
        /// Brave…) lock their sign-ins with "app-bound" encryption, so reading them can fail;
        /// <see cref="Explain"/> then points to Wibn's own sign-in.
        /// </summary>
        public static (string Tool, string Name)? DefaultBrowser
        {
            get
            {
                string progId = "";
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
                    progId = key?.GetValue("ProgId") as string ?? "";
                }
                catch { }
                string p = progId.ToLowerInvariant();
                if (p.StartsWith("firefoxurl")) return ("firefox", "Firefox");
                if (p.StartsWith("msedgehtm")) return ("edge", "Microsoft Edge");
                if (p.StartsWith("chromehtml")) return ("chrome", "Google Chrome");
                if (p.StartsWith("bravehtml")) return ("brave", "Brave");
                if (p.StartsWith("opera gx")) return ("opera", "Opera GX");
                if (p.StartsWith("opera")) return ("opera", "Opera");
                if (p.StartsWith("vivaldihtm")) return ("vivaldi", "Vivaldi");
                if (p.StartsWith("whalehtml")) return ("whale", "Naver Whale");
                if (p.StartsWith("chromiumhtm")) return ("chromium", "Chromium");
                return null;
            }
        }

        public static bool IsDefaultFolder
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(OurKey);
                return key?.GetValue("Folder") is not string f || f.Length == 0;
            }
        }

        // ---- Shortcut -----------------------------------------------------------------------

        private static HwndSource? _window;
        private static bool _registered;
        private static VideoBar? _bar;

        /// <summary>Did Windows refuse the shortcut (another program has it)?</summary>
        public static bool HotkeyFailed { get; private set; }

        public static void Init(HwndSource window)
        {
            if (_window != null) return;
            _window = window;
            window.AddHook(WndProc);
        }

        /// <summary>Registers / drops the shortcut to match the settings.</summary>
        public static void Refresh()
        {
            if (_window == null) return;
            if (_registered) { UnregisterHotKey(_window.Handle, HotkeyId); _registered = false; }
            HotkeyFailed = false;
            if (!Features.IsOn("video") || !Enabled) return;
            _registered = RegisterHotKey(_window.Handle, HotkeyId, HotkeyMods | 0x4000 /* MOD_NOREPEAT */, HotkeyKey);
            HotkeyFailed = !_registered;
        }

        /// <summary>Lets go of the shortcut for a moment (while a new one is being picked).</summary>
        public static void Pause()
        {
            if (_window != null && _registered) { UnregisterHotKey(_window.Handle, HotkeyId); _registered = false; }
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                ShowBar();
            }
            return IntPtr.Zero;
        }

        public static void ShowBar()
        {
            try
            {
                if (_bar != null) { _bar.Dismiss(); return; }   // the shortcut again closes it
                _bar = new VideoBar();
                _bar.Closed += (_, _) => _bar = null;
                _bar.Show();
            }
            catch (Exception ex)
            {
                CrashLog.Write("VideoBar", ex);
                _bar = null;
            }
        }

        // ---- Links ----------------------------------------------------------------------------

        /// <summary>A web link? (what was pasted, trimmed)</summary>
        public static bool IsLink(string text, out Uri? uri)
        {
            uri = null;
            text = text.Trim();
            if (text.Length < 8 || text.Contains(' ')) return false;
            if (!text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var u)) return false;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
            if (!u.Host.Contains('.')) return false;
            uri = u;
            return true;
        }

        /// <summary>The site's name for the bar ("YouTube"), or null.</summary>
        public static string? SiteName(Uri uri)
        {
            string h = uri.Host.ToLowerInvariant();
            bool Is(string d) => h == d || h.EndsWith("." + d);
            if (Is("youtube.com") || Is("youtu.be")) return "YouTube";
            if (Is("instagram.com")) return "Instagram";
            if (Is("twitter.com") || Is("x.com")) return "X";
            if (Is("reddit.com") || Is("redd.it")) return "Reddit";
            if (Is("tiktok.com")) return "TikTok";
            if (Is("spotify.com") || Is("spotify.link")) return "Spotify";
            if (Is("facebook.com") || Is("fb.watch")) return "Facebook";
            if (Is("snapchat.com")) return "Snapchat";
            if (Is("twitch.tv")) return "Twitch";
            if (Is("soundcloud.com")) return "SoundCloud";
            if (Is("vimeo.com")) return "Vimeo";
            return null;
        }

        /// <summary>The YouTube playlist a link is in (its list= id), or null.</summary>
        public static string? PlaylistId(Uri uri)
        {
            if (SiteName(uri) != "YouTube") return null;
            var m = Regex.Match(uri.Query, @"[?&]list=([A-Za-z0-9_-]{2,})");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>A link to a whole playlist (not a video that happens to be in one)?</summary>
        public static bool IsPlaylistOnly(Uri uri)
        {
            if (PlaylistId(uri) == null) return false;
            bool video = Regex.IsMatch(uri.Query, @"[?&]v=") || uri.Host.Contains("youtu.be")
                      || uri.AbsolutePath.StartsWith("/shorts/") || uri.AbsolutePath.StartsWith("/live/");
            return !video;
        }

        private static string PlaylistLink(string id) => "https://www.youtube.com/playlist?list=" + id;

        // ---- Download -------------------------------------------------------------------------

        private static int _active;

        /// <summary>A part of a video to keep: from Start to End, in seconds.</summary>
        public readonly record struct Cut(double Start, double End);

        public static Task DownloadAsync(Uri uri) => DownloadAsync(uri, null, null, null);

        /// <summary>A download as the island shows it: from where, how far (0..1, below 0: not known), and at its end whether it worked and its files.</summary>
        public sealed class Activity
        {
            public string Site = "";
            public double Fraction = -1;
            public bool Running = true, Ok;
            public List<string> Files = new();
        }

        /// <summary>A download started, moved on, or ended (on the UI thread).</summary>
        public static event Action<Activity>? ActivityChanged;

        private static void Tell(Activity a) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => ActivityChanged?.Invoke(a)));

        /// <summary>
        /// Downloads the link. <paramref name="audioOnly"/> overrides the page's setting,
        /// <paramref name="cut"/> keeps only that part (needs FFmpeg) and <paramref name="status"/>
        /// hears how it's going (from any thread). True when the file(s) were saved.
        /// </summary>
        public static async Task<bool> DownloadAsync(Uri uri, bool? audioOnly, Cut? cut, Action<string>? status,
                                                     Choice? choice = null, Action<DownloadState>? progress = null)
        {
            string site = SiteName(uri) ?? uri.Host;
            var activity = new Activity { Site = site };
            Tell(activity);
            var report = progress;
            progress = s =>
            {
                report?.Invoke(s);
                double f = s.Phase != null ? 1
                         : s.Items > 1 ? Math.Clamp((s.Item - 1 + (s.Total > 0 ? (double)s.Done / s.Total : 0)) / s.Items, 0, 1)
                         : s.Total > 0 ? Math.Clamp((double)s.Done / s.Total, 0, 1) : -1;
                if (f >= 0 && f >= activity.Fraction) { activity.Fraction = f; Tell(activity); }   // (never back)
            };
            Interlocked.Increment(ref _active);
            App.SetTrayText(Lang.T("Wibn: يتحمّل من ") + site + "…");
            status?.Invoke(Lang.T("يجهّز التحميل…"));
            string temp = Path.Combine(Path.GetTempPath(), "Wibn-video-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                if (!File.Exists(ExePath))
                {
                    App.Notify(Lang.T("تحميل المقاطع"), Lang.T("أول مرة: ينزّل أداة التحميل (yt-dlp)، لحظات…"));
                    await InstallAsync(null, CancellationToken.None);
                }
                await UpdateAsync(force: false);   // once a day: sites change, the tools catch up fast

                if (cut != null && Converter.FindFfmpeg() == null)
                    throw new UserMessage(Lang.T("القص يحتاج FFmpeg. حمّله من صفحة تحميل المقاطع."));
                uri = await ResolveShareLinkAsync(uri, site);
                string target = uri.ToString();
                bool audio = choice?.Audio ?? audioOnly ?? AudioOnly;
                if (site == "Spotify")
                {
                    // Spotify's audio is encrypted: find the same song on YouTube.
                    string? song = await SpotifySongAsync(uri);
                    if (song == null)
                        throw new UserMessage(Lang.T("هذا الرابط من سبوتيفاي مو أغنية وحدة. انسخ رابط أغنية (مو ألبوم أو قائمة)."));
                    target = "ytsearch1:" + song + " audio";
                    audio = true;
                }
                bool list = choice?.Playlist == true && cut == null && PlaylistId(uri) is not null;
                if (list) target = PlaylistLink(PlaylistId(uri)!);
                else if (choice != null) choice = choice with { Playlist = false };
                Directory.CreateDirectory(temp);
                status?.Invoke(cut != null ? Lang.T("يحمّل الجزء اللي اخترته ويقصّه…") : Lang.T("يتحمّل…"));

                var (files, error) = await FetchAsync(uri, site, target, audio, temp, cut, status, choice, progress);
                if (files.Count == 0)
                {
                    // Maybe the site changed since the last update: update now and try once more.
                    if (await UpdateAsync(force: true))
                    {
                        var again = await FetchAsync(uri, site, target, audio, temp, cut, status, choice, progress);
                        files = again.files;
                        error = again.error ?? error;
                    }
                }
                if (files.Count == 0)
                {
                    CrashLog.Write("video download " + site, new Exception(error));
                    throw new UserMessage(Explain(error));
                }

                // Move them to the chosen folder (a new name if one is there already).
                string folder = SaveFolder;
                Directory.CreateDirectory(folder);
                var saved = new List<string>();
                foreach (var f in files)
                {
                    // A playlist keeps its own folder (named after it); anything else goes straight in.
                    string rel = list ? Path.GetRelativePath(temp, f) : Path.GetFileName(f);
                    string dest = Converter.UniquePath(Path.Combine(folder, rel));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    DownloadsOrganizer.Skip(dest);   // it's where the user asked for it: don't sort it away
                    await Task.Run(() => File.Move(f, dest));
                    saved.Add(dest);
                }
                ShowInFolder(saved);
                activity.Ok = true;
                activity.Files = saved;
                return true;
            }
            catch (UserMessage ex)
            {
                if (status != null) status("⚠ " + ex.Message);
                else App.Notify(Lang.T("ما تحمّل"), ex.Message);
            }
            catch (Exception ex)
            {
                CrashLog.Write("video download", ex);
                if (status != null) status("⚠ " + Lang.T("صار خطأ. تأكد من النت ومن الرابط."));
                else App.Notify(Lang.T("ما تحمّل"), Lang.T("صار خطأ. تأكد من النت ومن الرابط."));
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
                if (Interlocked.Decrement(ref _active) == 0) App.SetTrayText(null);
                activity.Running = false;
                Tell(activity);
            }
            return false;
        }

        // ---- Choices and progress (the download panel) --------------------------------------------

        /// <summary>
        /// What to download: the video at most <see cref="MaxHeight"/> pixels high (0 = the best), or its sound
        /// as MP3 (<see cref="AudioKbps"/>, 0 = the best) or as the site's own M4A.
        /// </summary>
        public sealed record Choice(bool Audio, int MaxHeight = 0, string AudioFormat = "mp3", int AudioKbps = 0, string VideoFormat = "mp4",
                                   bool Playlist = false);

        /// <summary>
        /// How a download is going: the bytes so far (of every file it downloads, e.g. the picture then the sound),
        /// the total known so far, its speed (bytes a second) and what it does after downloading ("merge", "convert").
        /// Unknown numbers are below 0. In a playlist, <see cref="Item"/> of <see cref="Items"/> is the video it's on,
        /// and Done / Total are that video's file only.
        /// </summary>
        public sealed record DownloadState(long Done, long Total, double Speed, string? Phase, int Item = 0, int Items = 0);

        /// <summary>Adds up yt-dlp's progress lines, file after file.</summary>
        private sealed class Meter
        {
            private readonly Action<DownloadState>? _report;
            private long _before, _lastDone, _lastTotal;
            private double _speed = -1;
            private int _item, _items;
            public Meter(Action<DownloadState>? report) => _report = report;

            private static double Num(string[] p, int i) =>
                i < p.Length && double.TryParse(p[i].Trim(), System.Globalization.NumberStyles.Float,
                                                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;

            public void Progress(string[] parts)
            {
                if (_report == null) return;
                long done = (long)Num(parts, 1);
                double total = Num(parts, 2);
                if (total <= 0) total = Num(parts, 3);
                double speed = Num(parts, 4);
                if (done < 0) return;
                int item = (int)Num(parts, 5), items = (int)Num(parts, 6);
                if (items > 1 && item > 0)
                {
                    // A playlist: how far into this video, and which one it is.
                    _item = item; _items = items;
                    if (speed > 0) _speed = speed;
                    _report(new DownloadState(done, total > 0 ? (long)total : -1, _speed, null, item, items));
                    return;
                }
                // A new file started (the sound after the picture): the last one is done.
                if (done < _lastDone / 2 && _lastTotal > 0) _before += _lastTotal;
                _lastDone = done;
                if (total > 0) _lastTotal = (long)total;
                if (speed > 0) _speed = speed;
                _report(new DownloadState(_before + done, _lastTotal > 0 ? _before + _lastTotal : -1, _speed, null));
            }

            public void Line(string line)
            {
                if (_report == null) return;
                string? phase = line.StartsWith("[Merger]") ? "merge"
                              : line.StartsWith("[ExtractAudio]") || line.StartsWith("[VideoConvertor]") ? "convert"
                              : null;
                if (phase != null) _report(new DownloadState(_before + _lastDone, _lastTotal > 0 ? _before + _lastTotal : -1, -1, phase, _item, _items));
            }
        }

        /// <summary>
        /// One quality the video comes in, and about how big it is (bytes, 0 = not known) as an MP4, as the best
        /// there is (an MKV takes any) and as a WEBM.
        /// </summary>
        public sealed record Quality(int Height, long Size, long SizeBest = 0, long SizeWebm = 0)
        {
            public long SizeFor(string format) => format switch
            {
                "mkv" => SizeBest > 0 ? SizeBest : Size,
                "webm" => SizeWebm > 0 ? SizeWebm : SizeBest > 0 ? SizeBest : Size,
                _ => Size,
            };
        }

        /// <summary>
        /// What the download panel shows about a link: title, picture, length, the qualities with their sizes,
        /// the sound's size. <see cref="Known"/> is false when it couldn't be asked (a post of pictures…):
        /// then it can still be downloaded, only without those details.
        /// </summary>
        public sealed record VideoDetails(Uri Link, string Site, bool Known, string Title, string? Uploader, double Duration, string? Thumbnail,
                                          List<Quality> Qualities, long AudioSize, int MaxSingleFile, bool Many, bool AudioOnly, long OpusSize = 0,
                                          bool Playlist = false, int Count = 0);

        /// <summary>Does this video need FFmpeg for that choice (joining a picture and a sound, or making an MP3)?</summary>
        public static bool NeedsFfmpeg(VideoDetails d, Choice c)
        {
            if (Converter.FindFfmpeg() != null) return false;
            if (c.Audio) return c.AudioFormat != "m4a";   // anything but the site's own sound is converted
            if (c.VideoFormat != "mp4") return true;          // joined or put in another container
            if (!d.Known || d.Qualities.Count == 0) return false;
            int best = d.Qualities[0].Height;
            int want = c.MaxHeight > 0 ? Math.Min(c.MaxHeight, best) : best;
            return want > d.MaxSingleFile;
        }

        /// <summary>Asks the site about the link (no download), for the panel. Never throws for a link it can't ask about.</summary>
        public static async Task<VideoDetails> GetDetailsAsync(Uri uri)
        {
            string site = SiteName(uri) ?? uri.Host;
            VideoDetails Unknown(string title, bool audioOnly = false) =>
                new(uri, site, false, title, null, 0, null, new List<Quality>(), 0, 0, false, audioOnly);
            if (!File.Exists(ExePath)) await InstallAsync(null, CancellationToken.None);
            await UpdateAsync(force: false);
            if (site == "Spotify")
            {
                string? song = null;
                try { song = await SpotifySongAsync(uri); } catch { }
                return Unknown(song ?? "Spotify", audioOnly: true);
            }
            if (IsPlaylistOnly(uri)) return await GetPlaylistDetailsAsync(uri);
            uri = await ResolveShareLinkAsync(uri, site);
            string? text = await InfoJsonAsync(uri, playlist: site != "YouTube");
            if (text == null) return Unknown(site);
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                bool many = false;
                var r = root;
                // A post with several (an Instagram carousel, an X post): the first one tells what it is.
                if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    int n = entries.GetArrayLength();
                    if (n == 0) return Unknown(site);
                    many = n > 1;
                    r = entries[0];
                }
                static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                static double Dbl(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                double duration = Dbl(r, "duration");
                string id = Str(r, "id");
                bool yt = Str(r, "extractor_key").Equals("Youtube", StringComparison.OrdinalIgnoreCase);
                string thumb = yt && id.Length > 0 ? $"https://i.ytimg.com/vi/{id}/hqdefault.jpg" : Str(r, "thumbnail");
                if (thumb.Length == 0) thumb = Str(root, "thumbnail");
                string title = Str(r, "title");
                if (many && Str(root, "title") is { Length: > 0 } postTitle) title = postTitle;
                if (title.Length == 0) title = site;
                string uploader = Str(r, "uploader") is { Length: > 0 } u ? u : Str(r, "channel");

                long SizeOf(JsonElement f)
                {
                    double size = Dbl(f, "filesize");
                    if (size <= 0) size = Dbl(f, "filesize_approx");
                    double tbr = Dbl(f, "tbr");
                    if (size <= 0 && duration > 0 && tbr > 0) size = tbr * 1000 / 8 * duration;
                    return (long)size;
                }

                // The formats: the best one for each height (an MP4 first, like the download), and the sound's.
                var best = new Dictionary<int, (long Size, double Tbr, bool Mp4, bool Single)>();
                var top = new Dictionary<int, (long Size, double Tbr, bool Single)>();     // the best at that height, any kind (MKV)
                var webm = new Dictionary<int, (long Size, double Tbr, bool Single)>();    // a WEBM one
                long audioSize = 0, opusSize = 0;
                double audioRate = -1, opusRate = -1;
                bool audioM4a = false, anyVideo = false;
                int maxSingle = 0;
                if (r.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in formats.EnumerateArray())
                    {
                        string v = Str(f, "vcodec"), a = Str(f, "acodec"), ext = Str(f, "ext");
                        if (Str(f, "protocol").Contains("mhtml")) continue;   // storyboards
                        bool hasVideo = v.Length > 0 && v != "none";
                        bool hasAudio = a.Length > 0 && a != "none";
                        int h = (int)Dbl(f, "height");
                        if (hasVideo && h > 0)
                        {
                            anyVideo = true;
                            if (hasAudio) maxSingle = Math.Max(maxSingle, h);
                            bool mp4 = ext == "mp4";
                            double tbr = Dbl(f, "tbr");
                            long size = SizeOf(f);
                            if (!best.TryGetValue(h, out var had) || (mp4 && !had.Mp4) || (mp4 == had.Mp4 && tbr > had.Tbr))
                                best[h] = (size, tbr, mp4, hasAudio);
                            if (!top.TryGetValue(h, out var t1) || tbr > t1.Tbr) top[h] = (size, tbr, hasAudio);
                            if (ext == "webm" && (!webm.TryGetValue(h, out var t2) || tbr > t2.Tbr)) webm[h] = (size, tbr, hasAudio);
                        }
                        else if (hasAudio && !hasVideo)
                        {
                            bool m4a = ext == "m4a";
                            double rate = Dbl(f, "abr");
                            if (rate <= 0) rate = Dbl(f, "tbr");
                            if ((m4a && !audioM4a) || (m4a == audioM4a && rate > audioRate))
                            {
                                audioM4a = m4a;
                                audioRate = rate;
                                audioSize = SizeOf(f);
                            }
                            if (a.StartsWith("opus") && rate > opusRate) { opusRate = rate; opusSize = SizeOf(f); }
                        }
                    }
                }
                else if (Dbl(r, "height") > 0) anyVideo = true;

                var all = best.Where(kv => kv.Key >= 144)
                              .OrderByDescending(kv => kv.Key)
                              .Select(kv =>
                              {
                                  // Several: the first one's size says little.
                                  long With(long size, bool single, long sound) => size > 0 && !many ? size + (single ? 0 : sound) : 0;
                                  long otherSound = opusSize > 0 ? opusSize : audioSize;
                                  long mkv = top.TryGetValue(kv.Key, out var t) ? With(t.Size, t.Single, otherSound) : 0;
                                  long web = webm.TryGetValue(kv.Key, out var w) ? With(w.Size, w.Single, otherSound) : 0;
                                  return new Quality(kv.Key, With(kv.Value.Size, kv.Value.Single, audioSize), mkv, web);
                              })
                              .ToList();
                // Clear steps only (1080 and 1088 aren't two choices worth showing).
                var shown = new List<Quality>();
                foreach (var q in all)
                    if (shown.Count == 0 || shown[^1].Height - q.Height >= (q.Height <= 480 ? 60 : 100)) shown.Add(q);
                if (shown.Count > 6) shown = shown.Take(6).ToList();
                bool audioOnly = !anyVideo && (audioSize > 0 || site == "SoundCloud");
                return new VideoDetails(uri, site, true, title, uploader.Length > 0 ? uploader : null, duration,
                                        thumb.Length > 0 ? thumb : null, shown, audioSize, maxSingle, many, audioOnly, opusSize);
            }
            catch (Exception ex)
            {
                CrashLog.Write("video details", ex);
                return Unknown(site);
            }
        }

        /// <summary>
        /// The YouTube playlist the link is in (or is): its name, channel, how many videos and how long all of
        /// them are. Only the list is read (fast), not each video.
        /// </summary>
        public static async Task<VideoDetails> GetPlaylistDetailsAsync(Uri uri)
        {
            string? id = PlaylistId(uri);
            var unknown = new VideoDetails(uri, "YouTube", false, Lang.T("قائمة تشغيل"), null, 0, null, StandardQualities(), 0, 0, true, false,
                                           Playlist: true);
            if (id == null) return unknown;
            if (!File.Exists(ExePath)) await InstallAsync(null, CancellationToken.None);
            await UpdateAsync(force: false);
            string? text = await InfoJsonAsync(new Uri(PlaylistLink(id)), playlist: true, flat: true);
            if (text == null) return unknown;
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                static double Dbl(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                int count = 0;
                double duration = 0;
                string? thumb = null;
                if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                    foreach (var e in entries.EnumerateArray())
                    {
                        count++;
                        duration += Dbl(e, "duration");
                        if (thumb == null && Str(e, "id") is { Length: > 0 } vid) thumb = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg";
                    }
                if (Dbl(root, "playlist_count") is > 0 and var pc) count = Math.Max(count, (int)pc);
                if (count == 0) return unknown;
                string title = Str(root, "title") is { Length: > 0 } t ? t : Lang.T("قائمة تشغيل");
                string uploader = Str(root, "uploader") is { Length: > 0 } u ? u : Str(root, "channel");
                return new VideoDetails(uri, "YouTube", true, title, uploader.Length > 0 ? uploader : null, duration, thumb,
                                        StandardQualities(), 0, 0, true, false, Playlist: true, Count: count);
            }
            catch (Exception ex)
            {
                CrashLog.Write("playlist details", ex);
                return unknown;
            }
        }

        /// <summary>The usual YouTube qualities (each video gets the nearest it has); sizes not known.</summary>
        private static List<Quality> StandardQualities() =>
            new[] { 2160, 1440, 1080, 720, 480, 360 }.Select(h => new Quality(h, 0)).ToList();

        /// <summary>yt-dlp's answer about a link (JSON), with the browser's sign-in when the site wants one; null if none.</summary>
        private static async Task<string?> InfoJsonAsync(Uri uri, bool playlist, bool flat = false)
        {
            foreach (var cookies in new string?[] { null }.Concat(Browsers()))
            {
                var args = new List<string> { "-J", "--force-ipv4", "--no-warnings", "--encoding", "utf-8" };
                if (flat) args.AddRange(new[] { "--flat-playlist", "--yes-playlist" });
                else args.AddRange(playlist ? new[] { "--yes-playlist", "-I", "1:10" } : new[] { "--no-playlist" });
                using var jar = await AddCookiesAsync(args, cookies, "yt-dlp");
                args.Add("--");
                args.Add(uri.ToString());
                var json = new StringBuilder();
                var (_, err) = await RunToolAsync(ExePath, args, Path.GetTempPath(), line => { lock (json) json.AppendLine(line); });
                string text;
                lock (json) text = json.ToString().Trim();
                if (text.StartsWith("{")) return text;
                if (!NeedsLogin(err) || AccountChallenged(err)) break;
            }
            return null;
        }

        /// <summary>What's behind a link, for the trim window.</summary>
        public sealed record VideoInfo(Uri Link, string Id, string Title, string? Uploader, double Duration, string? Thumbnail, bool IsYouTube);

        /// <summary>
        /// Asks yt-dlp about the video without downloading it: its title, length and
        /// picture. Throws <see cref="UserMessage"/> with what went wrong.
        /// </summary>
        public static async Task<VideoInfo> GetInfoAsync(Uri uri)
        {
            string site = SiteName(uri) ?? uri.Host;
            if (site == "Spotify")
                throw new UserMessage(Lang.T("القص لمقاطع الفيديو بس، مو أغاني سبوتيفاي."));
            if (!File.Exists(ExePath)) await InstallAsync(null, CancellationToken.None);
            await UpdateAsync(force: false);
            uri = await ResolveShareLinkAsync(uri, site);

            string error = "";
            foreach (var cookies in new string?[] { null }.Concat(Browsers()))
            {
                var args = new List<string> { "-J", "--force-ipv4", "--no-playlist", "--no-warnings", "--encoding", "utf-8" };
                using var jar = await AddCookiesAsync(args, cookies, "yt-dlp");
                args.Add("--");
                args.Add(uri.ToString());
                var json = new StringBuilder();
                var (_, err) = await RunToolAsync(ExePath, args, Path.GetTempPath(), line => { lock (json) json.AppendLine(line); });
                string text;
                lock (json) text = json.ToString().Trim();
                if (text.StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(text);
                    var r = doc.RootElement;
                    string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    double duration = r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
                    if (duration <= 0)
                        throw new UserMessage(Lang.T("ما قدرت أعرف طول المقطع (يمكن بث مباشر). جرّب مقطع ثاني."));
                    string id = Str("id");
                    bool yt = Str("extractor_key").Equals("Youtube", StringComparison.OrdinalIgnoreCase);
                    // YouTube's own picture may be .webp; its .jpg always opens.
                    string thumb = yt && id.Length > 0 ? $"https://i.ytimg.com/vi/{id}/hqdefault.jpg" : Str("thumbnail");
                    string uploader = Str("uploader") is { Length: > 0 } u ? u : Str("channel");
                    return new VideoInfo(uri, id, Str("title"), uploader.Length > 0 ? uploader : null, duration,
                                         thumb.Length > 0 ? thumb : null, yt);
                }
                error += err;
                if (!NeedsLogin(err) || AccountChallenged(err)) break;
            }
            CrashLog.Write("video info", new Exception(error));
            throw new UserMessage(Explain(error));
        }

        /// <summary>
        /// Tries the ways to get what's behind the link, best first, until one gives files:
        ///   * yt-dlp: videos (and audio) from almost any site;
        ///   * gallery-dl: posts with pictures (Instagram, TikTok photo posts, X, Reddit…),
        ///     all of them when a post has several;
        ///   * the same again with the browser's sign-in, when a site wants one;
        ///   * Instagram: the public embed page, as a last resort.
        /// </summary>
        private static async Task<(List<string> files, string? error)> FetchAsync(Uri uri, string site, string target, bool audio, string temp,
                                                                                 Cut? cut, Action<string>? status,
                                                                                 Choice? choice = null, Action<DownloadState>? progress = null)
        {
            var errors = new StringBuilder();
            bool pictures = !audio && cut == null && site != "YouTube" && site != "Spotify" && site != "SoundCloud" && site != "Twitch";
            // Instagram posts and TikTok photo posts are mostly pictures: gallery-dl first.
            bool reel = Regex.IsMatch(uri.AbsolutePath, "/(reel|reels|tv)/");
            bool picturesFirst = pictures && ((site == "Instagram" && !reel) || uri.AbsolutePath.Contains("/photo/"));

            async Task<List<string>> Try(Func<Task<(List<string>, string?)>> run)
            {
                var (got, err) = await run();
                if (got.Count == 0 && err != null) errors.AppendLine(err);
                return got;
            }

            var order = new List<Func<string?, Task<List<string>>>>();
            Func<string?, Task<List<string>>> video = cookies => Try(() => RunYtDlpAsync(target, audio, temp, site, cookies, cut, status, choice, progress));
            Func<string?, Task<List<string>>> gallery = cookies => Try(() => RunGalleryDlAsync(target, temp, cookies));
            if (picturesFirst) { order.Add(gallery); order.Add(video); }
            else { order.Add(video); if (pictures && site != "TikTok") order.Add(gallery); }   // TikTok: tikwm below is quicker

            foreach (var step in order)
            {
                var got = await step(null);
                if (got.Count > 0) return (got, null);
            }

            // TikTok hides some posts behind a sign-in ("may not be comfortable for some
            // audiences"); a public download service gets them without one.
            if (site == "TikTok" && cut == null)
            {
                var got = await TikwmAsync(uri, audio, temp, errors);
                if (got.Count > 0) return (got, null);
            }

            // Wants a sign-in (or is rate limited): use the browser's, like being on the site.
            // Each try is paced (see PaceSignedInAsync), and once the site starts asking the
            // account to prove it's a person, stop: more tries only make it worse.
            if (NeedsLogin(errors.ToString()))
            {
                foreach (var browser in Browsers())
                    foreach (var step in order)
                    {
                        if (AccountChallenged(errors.ToString())) goto signedInDone;
                        var got = await step(browser);
                        if (got.Count > 0) return (got, null);
                    }
            }
            signedInDone:

            if (site == "Instagram" && !audio && cut == null)
            {
                var got = await InstagramEmbedAsync(uri, temp);
                if (got.Count > 0) return (got, null);
            }
            return (new List<string>(), errors.ToString());
        }

        private const string DesktopAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";
        private const string PhoneAgent =
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";

        /// <summary>
        /// Share links (vm.tiktok.com/…, tiktok.com/t/…, instagram.com/share/…, t.co/…)
        /// only lead to the post when opened like a browser; the tools got sent to the
        /// home page instead ("Unsupported URL: tiktok.com/"). Follow them here.
        /// </summary>
        private static async Task<Uri> ResolveShareLinkAsync(Uri uri, string site)
        {
            string path = uri.AbsolutePath;
            bool share = site switch
            {
                "TikTok" => !path.Contains("/video/") && !path.Contains("/photo/") && !path.StartsWith("/@"),
                "Instagram" => path.StartsWith("/share/"),
                _ => uri.Host is "t.co" or "redd.it" or "fb.watch" || path.Contains("/s/") && site == "Reddit",
            };
            if (!share) return uri;

            bool IsPost(Uri u) => site switch
            {
                "TikTok" => u.AbsolutePath.Contains("/video/") || u.AbsolutePath.Contains("/photo/"),
                "Instagram" => Regex.IsMatch(u.AbsolutePath, @"/(p|reel|reels|tv)/"),
                _ => u.Host != uri.Host,
            };

            foreach (var agent in new[] { DesktopAgent, PhoneAgent })
            {
                try
                {
                    using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true };
                    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
                    http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                    http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
                    Uri current = uri;
                    for (int hop = 0; hop < 8; hop++)
                    {
                        using var resp = await http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead);
                        var location = resp.Headers.Location;
                        if (location != null && (int)resp.StatusCode is >= 300 and < 400)
                        {
                            current = location.IsAbsoluteUri ? location : new Uri(current, location);
                            if (IsPost(current)) return Clean(current);
                            continue;
                        }
                        // Landed on a page: it names the post it is about.
                        string html = await resp.Content.ReadAsStringAsync();
                        foreach (var pattern in new[]
                        {
                            "<link[^>]+rel=\"canonical\"[^>]+href=\"([^\"]+)\"",
                            "<meta[^>]+property=\"og:url\"[^>]+content=\"([^\"]+)\"",
                        })
                        {
                            var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
                            if (m.Success && Uri.TryCreate(WebUtility.HtmlDecode(m.Groups[1].Value), UriKind.Absolute, out var found) && IsPost(found))
                                return Clean(found);
                        }
                        break;
                    }
                }
                catch (Exception ex)
                {
                    CrashLog.Write("share link " + uri, ex);
                }
            }
            return uri;   // let the tools try it as it is
        }

        /// <summary>The post's address without the tracking part after "?".</summary>
        private static Uri Clean(Uri u) =>
            u.Host.Contains("tiktok") || u.Host.Contains("instagram") ? new Uri(u.GetLeftPart(UriPartial.Path)) : u;

        /// <summary>
        /// tikwm.com: a free public service that hands out a TikTok post's video (without
        /// the watermark), its pictures or its sound, no sign-in needed.
        /// </summary>
        private static async Task<List<string>> TikwmAsync(Uri uri, bool audio, string temp, StringBuilder errors)
        {
            var saved = new List<string>();
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(DesktopAgent);
                string json = await http.GetStringAsync("https://www.tikwm.com/api/?hd=1&url=" + Uri.EscapeDataString(uri.ToString()));
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("code", out var code) || code.GetInt32() != 0 || !root.TryGetProperty("data", out var data))
                {
                    errors.AppendLine("tikwm: " + (root.TryGetProperty("msg", out var msg) ? msg.ToString() : json[..Math.Min(200, json.Length)]));
                    return saved;
                }
                string Str(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                string Abs(string u) => u.StartsWith("http") ? u : "https://www.tikwm.com" + (u.StartsWith("/") ? "" : "/") + u;

                string id = Str("id");
                string title = string.Join("_", Str("title").Split(Path.GetInvalidFileNameChars())).Trim();
                if (title.Length > 80) title = title[..80].Trim();
                string name = (title.Length > 0 ? title + " " : "") + "[" + (id.Length > 0 ? id : "tiktok") + "]";

                var files = new List<(string url, string ext)>();
                if (audio)
                {
                    string music = Str("music");
                    if (music.Length > 0) files.Add((Abs(music), ".mp3"));
                }
                else if (data.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > 0)
                {
                    foreach (var img in images.EnumerateArray())
                        if (img.ValueKind == JsonValueKind.String) files.Add((Abs(img.GetString()!), ".jpg"));
                }
                else
                {
                    string video = Str("hdplay");
                    if (video.Length == 0) video = Str("play");
                    if (video.Length > 0) files.Add((Abs(video), ".mp4"));
                }

                int n = 1;
                foreach (var (url, ext) in files.Take(50))
                {
                    string file = Path.Combine(temp, files.Count > 1 ? $"{name}_{n++}{ext}" : name + ext);
                    using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        using var input = await resp.Content.ReadAsStreamAsync();
                        using var output = File.Create(file);
                        await input.CopyToAsync(output);
                    }
                    saved.Add(file);
                }
                if (saved.Count == 0) errors.AppendLine("tikwm: nothing in the answer");
            }
            catch (Exception ex)
            {
                errors.AppendLine("tikwm: " + ex.Message);
            }
            return saved;
        }

        private static bool NeedsLogin(string error)
        {
            string e = error.ToLowerInvariant();
            return e.Contains("login") || e.Contains("log in") || e.Contains("cookies") || e.Contains("sign in")
                || e.Contains("authentication") || e.Contains("blocked by network security")   // Reddit
                || e.Contains("playlist does not exist")   // YouTube says this for a private playlist too
                || e.Contains("rate-limit") || e.Contains("rate limit") || e.Contains("401") || e.Contains("403");
        }

        /// <summary>
        /// The site is holding the account back (Instagram's "checkpoint" / "challenge",
        /// "please wait a few minutes", a suspension): trying again signed in can get it locked.
        /// </summary>
        private static bool AccountChallenged(string error)
        {
            string e = error.ToLowerInvariant();
            // Exact phrases only: plain "challenge" is also in yt-dlp's YouTube warnings ("n challenge").
            return e.Contains("checkpoint_required") || e.Contains("challenge_required") || e.Contains("feedback_required")
                || e.Contains("please wait a few minutes") || e.Contains("account has been suspended") || e.Contains("account has been disabled");
        }

        /// <summary>Sign-ins the tools can use: Wibn's own (encrypted) first, then the default browser's if the user allowed it.</summary>
        private static IEnumerable<string> Browsers()
        {
            if (HasSignIn) yield return "vault";
            if (UseBrowser && DefaultBrowser is { } b) yield return b.Tool;
        }

        /// <summary>The tool couldn't open the browser's sign-ins (locked while it's open, or app-bound encryption).</summary>
        private static bool BrowserLocked(string error)
        {
            string e = error.ToLowerInvariant();
            return e.Contains("could not copy") || e.Contains("app-bound") || e.Contains("app bound") || e.Contains("dpapi")
                || e.Contains("failed to decrypt") || e.Contains("cookie database");
        }

        /// <summary>"1.05" for 65 s, "1.02.03" past an hour (file names can't have ":").</summary>
        private static string TimeName(double t)
        {
            var ts = TimeSpan.FromSeconds(Math.Round(t));
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}.{ts.Minutes:00}.{ts.Seconds:00}" : $"{ts.Minutes}.{ts.Seconds:00}";
        }

        internal sealed class UserMessage : Exception
        {
            public UserMessage(string m) : base(m) { }
        }

        private static string Explain(string? error)
        {
            string e = (error ?? "").ToLowerInvariant();
            if (AccountChallenged(e))
                return Lang.T("الموقع وقّف حسابك مؤقت عشان يتأكد إنه أنت. افتح الموقع من المتصفح أو الجوال وأكّد، وانتظر شوي قبل تحمّل مرة ثانية.");
            if (e.Contains("playlist does not exist") || e.Contains("playlist is private"))
                return Lang.T("ما قدرت أفتح القائمة. لو هي خاصة (Private) خلّها غير مدرجة (Unlisted) أو عامة من يوتيوب، وجرّب مرة ثانية.");
            if (BrowserLocked(e) && !HasSignIn)
                return Lang.T("ما قدرت أقرأ تسجيل دخولك من المتصفح (كروم وإيدج وأغلب المتصفحات يقفلونه). اضغط \"سجّل دخول\" في Wibn ← تحميل المقاطع، أو سكّر المتصفح وجرّب مرة ثانية.");
            if (e.Contains("private") || NeedsLogin(e))
                return !HasSignIn
                    ? Lang.T("الموقع يبي تسجيل دخول. اضغط \"سجّل دخول\" في Wibn ← تحميل المقاطع وجرّب مرة ثانية.")
                    : Lang.T("المنشور خاص أو حسابك ما يقدر يشوفه، أو تسجيل الدخول انتهى: اضغط \"سجّل دخول\" مرة ثانية.");
            if (e.Contains("unable to download") || e.Contains("timed out") || e.Contains("getaddrinfo") || e.Contains("connection"))
                return Lang.T("مشكلة في النت. جرّب مرة ثانية.");
            if (e.Contains("not available") || e.Contains("removed") || e.Contains("404") || e.Contains("not found"))
                return Lang.T("المنشور انحذف أو مو متاح.");
            if (e.Contains("unsupported url") || e.Contains("no suitable extractor"))
                return Lang.T("هذا الموقع ما ينفع منه التحميل، أو الرابط مو رابط مقطع أو صورة.");
            return Lang.T("ما قدرت أحمّل من هذا الرابط.");
        }

        /// <summary>Finished files in the temp folder (not the half-done ones).</summary>
        private static List<string> FinishedFiles(string temp) =>
            Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".part") && !f.EndsWith(".ytdl") && !f.Contains(".temp.") && !f.EndsWith(".json"))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Runs yt-dlp; returns the finished files (in <paramref name="temp"/>) or the error text.</summary>
        private static async Task<(List<string> files, string? error)> RunYtDlpAsync(string target, bool audio, string temp, string site, string? cookies,
                                                                                     Cut? cut = null, Action<string>? status = null,
                                                                                     Choice? choice = null, Action<DownloadState>? progress = null)
        {
            string? ffmpeg = Converter.FindFfmpeg();
            bool list = choice?.Playlist == true;
            // A playlist: a folder named after it, the videos numbered in its order.
            string name = list ? "%(playlist_title).80B/%(playlist_index)03d - %(title).100B [%(id)s]" : "%(title).100B [%(id)s]";
            if (cut is Cut c) name += $" ({TimeName(c.Start)} - {TimeName(c.End)})";
            var args = new List<string>
            {
                "--no-mtime", "--windows-filenames", "--no-part", "--newline", "--force-ipv4",
                "--encoding", "utf-8", "--color", "never",
                "-P", temp,
                "-o", name + ".%(ext)s",
                "--print", "after_move:WPFILE:%(filepath)s",
                "--progress", "--progress-template",
                "download:WPPROG:%(progress._percent_str)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(info.playlist_autonumber)s|%(info.n_entries)s",
            };
            // A YouTube link inside a playlist means that one video; elsewhere a link
            // with several (an Instagram or X post) means all of them.
            // A playlist: all of it, skipping the ones that can't be had (private, removed).
            if (list) args.AddRange(new[] { "--yes-playlist", "--ignore-errors" });
            else if (site == "YouTube") args.Add("--no-playlist");
            else args.AddRange(new[] { "--yes-playlist", "-I", "1:30" });
            if (site == "TikTok") args.AddRange(new[] { "--impersonate", "chrome" });   // TikTok blocks plain requests
            using var jar = await AddCookiesAsync(args, cookies, "yt-dlp");
            if (cut is Cut part)
            {
                // Only that part is downloaded, cut on the exact second (the edges get re-encoded).
                static string Inv(double t) => t.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                args.AddRange(new[] { "--download-sections", $"*{Inv(part.Start)}-{Inv(part.End)}", "--force-keyframes-at-cuts" });
            }
            if (ffmpeg != null)
            {
                args.Add("--ffmpeg-location");
                args.Add(Path.GetDirectoryName(ffmpeg)!);
            }
            int height = choice is { Audio: false } ? choice.MaxHeight : 0;
            string container = choice is { Audio: false } ? choice.VideoFormat : "mp4";
            if (audio && choice is { AudioFormat: "opus" or "wav" or "flac" } && ffmpeg != null)
            {
                // Converted from the best sound there is (Opus straight from the site's when it has one).
                string from = choice.AudioFormat == "opus" ? "ba[acodec^=opus]/ba/b" : "ba/b";
                args.AddRange(new[] { "-f", from, "-x", "--audio-format", choice.AudioFormat, "--audio-quality", "0" });
            }
            else if (audio && choice is { AudioFormat: "m4a" or "opus" or "wav" or "flac" })
            {
                // The site's own sound, as it is (no converting: the best it has).
                args.AddRange(new[] { "-f", "ba[ext=m4a]/ba/b" });
                if (ffmpeg != null) args.AddRange(new[] { "-x", "--audio-format", "m4a" });
            }
            else if (audio)
            {
                string quality = choice is { AudioKbps: > 0 } ? choice.AudioKbps + "K" : "0";
                if (ffmpeg != null) args.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", quality });
                else args.AddRange(new[] { "-f", "ba[ext=m4a]/ba/b" });
            }
            else if (!audio && container is "mkv" or "webm" && ffmpeg != null)
            {
                // MKV: the very best picture and sound, whatever their kind. WEBM: WEBM ones first (an MKV if it can't be one).
                string h = height > 0 ? $"[height<={height}]" : "";
                string f = container == "webm"
                    ? $"bv*{h}[ext=webm]+ba[ext=webm]/bv*{h}+ba/b{h}/bv*+ba/b"
                    : $"bv*{h}+ba/b{h}/bv*+ba/b";
                args.AddRange(new[] { "-f", f, "--merge-output-format", container == "webm" ? "webm/mkv" : "mkv" });
                if (container == "mkv") args.AddRange(new[] { "--remux-video", "mkv" });
            }
            else if (height > 0)
            {
                // At most the chosen quality (the nearest below it when that one isn't there).
                string h = $"[height<={height}]";
                if (ffmpeg != null)
                    args.AddRange(new[] { "-f", $"bv*{h}[ext=mp4]+ba[ext=m4a]/bv*{h}+ba/b{h}/bv*+ba/b", "--merge-output-format", "mp4" });
                else
                    args.AddRange(new[] { "-f", $"b{h}[ext=mp4]/b{h}/b" });
            }
            else if (ffmpeg != null)
            {
                // Best quality, as an MP4 that plays everywhere.
                args.AddRange(new[] { "-f", "bv*[ext=mp4]+ba[ext=m4a]/bv*+ba/b", "--merge-output-format", "mp4" });
            }
            else
            {
                args.AddRange(new[] { "-f", "b[ext=mp4]/b" });  // one file with sound
            }
            args.Add("--");
            args.Add(target);

            var meter = new Meter(progress);
            var (exit, error) = await RunToolAsync(ExePath, args, temp, line =>
            {
                if (!line.StartsWith("WPPROG:")) { meter.Line(line); return; }
                string[] parts = line.Substring(7).Split('|');
                string percent = parts[0].Trim();
                if (parts.Length > 6 && int.TryParse(parts[5].Trim(), out int item) && int.TryParse(parts[6].Trim(), out int items) && items > 1)
                    percent = $"{item}/{items} · {percent}";
                App.SetTrayText(Lang.T("Wibn: يتحمّل ") + percent);
                status?.Invoke(Lang.T("يتحمّل ") + percent);
                meter.Progress(parts);
            }, list ? TimeSpan.FromHours(12) : null);

            // This yt-dlp can't pretend to be a browser: the same without it.
            if (site == "TikTok" && error.Contains("mpersonat", StringComparison.OrdinalIgnoreCase) && FinishedFiles(temp).Count == 0)
            {
                int i = args.IndexOf("--impersonate");
                if (i >= 0) args.RemoveRange(i, 2);
                (exit, error) = await RunToolAsync(ExePath, args, temp, null);
            }

            var files = FinishedFiles(temp);
            return (files, files.Count == 0 ? "yt-dlp: " + error : null);
        }

        /// <summary>Runs gallery-dl (pictures, and the videos in the same post).</summary>
        private static async Task<(List<string> files, string? error)> RunGalleryDlAsync(string target, string temp, string? cookies)
        {
            if (!File.Exists(GalleryPath))
            {
                try { await InstallGalleryAsync(CancellationToken.None); }
                catch (Exception ex) { return (new List<string>(), "gallery-dl install: " + ex.Message); }
            }
            var args = new List<string> { "-D", temp, "--no-part", "--no-mtime", "--range", "1-50" };
            using var jar = await AddCookiesAsync(args, cookies, "gallery-dl");
            args.Add("--");
            args.Add(target);
            var (exit, error) = await RunToolAsync(GalleryPath, args, temp, null);
            var files = FinishedFiles(temp);
            return (files, files.Count == 0 ? "gallery-dl: " + error : null);
        }

        /// <summary>
        /// "vault" = Wibn's own sign-in (written to a short-lived cookies.txt: dispose the
        /// returned jar after the run); otherwise a browser name. Signed-in runs are paced
        /// and ask the tool to go slower, so the site doesn't take the account for a bot.
        /// </summary>
        private static async Task<CookieVault.Jar?> AddCookiesAsync(List<string> args, string? cookies, string tool)
        {
            if (cookies == null) return null;
            CookieVault.Jar? jar = null;
            if (cookies == "vault")
            {
                jar = CookieVault.Open();
                if (jar == null) return null;
                args.AddRange(new[] { "--cookies", jar.Path });
            }
            else args.AddRange(new[] { "--cookies-from-browser", cookies });
            args.AddRange(tool == "gallery-dl" ? new[] { "--sleep-request", "1-2" } : new[] { "--sleep-requests", "1" });
            await PaceSignedInAsync();
            return jar;
        }

        private static readonly SemaphoreSlim SignedInTurn = new(1, 1);
        private static DateTime _lastSignedIn = DateTime.MinValue;

        /// <summary>At least a few seconds between two signed-in runs, however many downloads are going.</summary>
        private static async Task PaceSignedInAsync()
        {
            await SignedInTurn.WaitAsync();
            try
            {
                var wait = _lastSignedIn.AddSeconds(4) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                _lastSignedIn = DateTime.UtcNow;
            }
            finally { SignedInTurn.Release(); }
        }

        /// <summary>Runs a tool hidden; returns its exit code and what it said on stderr.</summary>
        private static async Task<(int exit, string error)> RunToolAsync(string exe, List<string> args, string workDir, Action<string>? onLine,
                                                                         TimeSpan? limit = null)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workDir,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";

            var errors = new StringBuilder();
            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null && errors.Length < 4000) errors.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var done = p.WaitForExitAsync();
            if (await Task.WhenAny(done, Task.Delay(limit ?? TimeSpan.FromMinutes(30))) != done)
            {
                try { p.Kill(true); } catch { }
                return (-1, "timed out");
            }
            return (p.ExitCode, errors.ToString());
        }

        /// <summary>
        /// Instagram's public embed page lists a post's pictures and videos without a
        /// sign-in. Used when the tools can't get a post.
        /// </summary>
        private static async Task<List<string>> InstagramEmbedAsync(Uri uri, string temp)
        {
            var saved = new List<string>();
            try
            {
                var m = Regex.Match(uri.AbsolutePath, @"/(?:p|reel|reels|tv)/([A-Za-z0-9_-]+)");
                if (!m.Success) return saved;
                string code = m.Groups[1].Value;
                using var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(DesktopAgent);
                http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
                http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                http.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "iframe");
                http.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
                http.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
                http.DefaultRequestHeaders.Referrer = new Uri("https://www.google.com/");
                using var resp = await http.GetAsync($"https://www.instagram.com/p/{code}/embed/captioned/");
                string html = await resp.Content.ReadAsStringAsync();

                // A video post shows its cover picture here: that's not the video, so leave it.
                bool video = html.Contains("EmbeddedMediaVideo") || html.Contains("\"is_video\":true") || html.Contains("VideoSpritePlayButton");

                // The post's picture: <img class="EmbeddedMediaImage" … src="…">
                // (the other pictures on the page are the account's, in its hover card).
                string? picture = null;
                var tag = Regex.Match(html, "<img[^>]*class=\"EmbeddedMediaImage\"[^>]*>", RegexOptions.IgnoreCase);
                if (tag.Success)
                {
                    // srcset lists sizes ("url 640w, url 1080w"): the last is the biggest.
                    var srcset = Regex.Match(tag.Value, "srcset=\"([^\"]+)\"");
                    if (srcset.Success)
                        picture = WebUtility.HtmlDecode(srcset.Groups[1].Value).Split(',').Last().Trim().Split(' ')[0];
                    if (string.IsNullOrEmpty(picture))
                    {
                        var src = Regex.Match(tag.Value, "\\ssrc=\"([^\"]+)\"");
                        if (src.Success) picture = WebUtility.HtmlDecode(src.Groups[1].Value);
                    }
                }
                CrashLog.Note($"instagram embed {code}: HTTP {(int)resp.StatusCode}, {html.Length} chars, picture={(picture != null)}, video={video}");
                if (picture == null || video) return saved;

                string path = Path.Combine(temp, $"instagram_{code}.jpg");
                var bytes = await http.GetByteArrayAsync(picture);
                await File.WriteAllBytesAsync(path, bytes);
                saved.Add(path);

                // A post with several pictures: without a sign-in Instagram only shows the first.
                if (IsCarouselPicture(picture))
                    App.Notify(Lang.T("انستقرام"), Lang.T("تحمّلت أول صورة بس. انستقرام ما يعطي باقي صور البوست إلا لما تكون مسجّل دخول: اضغط \"سجّل دخول\" في Wibn ← تحميل المقاطع وجرّب مرة ثانية."));
            }
            catch (Exception ex)
            {
                CrashLog.Write("instagram embed", ex);
            }
            return saved;
        }

        /// <summary>Instagram marks each picture's address with what it is (base64 "efg"): one of several?</summary>
        private static bool IsCarouselPicture(string url)
        {
            try
            {
                var m = Regex.Match(url, "[?&]efg=([^&]+)");
                if (!m.Success) return false;
                string b64 = Uri.UnescapeDataString(m.Groups[1].Value).Replace('-', '+').Replace('_', '/');
                b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
                return Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Contains("CAROUSEL", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>"Artist - Song" of a Spotify track link, or null (album, playlist…).</summary>
        private static async Task<string?> SpotifySongAsync(Uri uri)
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Wibn");
            using var resp = await http.GetAsync(uri);
            var final = resp.RequestMessage?.RequestUri ?? uri;   // spotify.link → open.spotify.com
            if (!final.AbsolutePath.Contains("/track/")) return null;
            string html = await resp.Content.ReadAsStringAsync();

            // <title>Song - song and lyrics by Artist | Spotify</title>
            var m = Regex.Match(html, @"<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string t = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                t = Regex.Replace(t, @"\s*\|\s*Spotify\s*$", "");
                var by = Regex.Match(t, @"^(.*?) - (?:song(?: and lyrics)?|single|lyrics) by (.*)$", RegexOptions.IgnoreCase);
                if (by.Success) return by.Groups[2].Value.Trim() + " - " + by.Groups[1].Value.Trim();
                if (t.Length > 0 && !t.Equals("Spotify", StringComparison.OrdinalIgnoreCase)) return t;
            }
            // og:title (song) + og:description ("Artist · Album · Song · 2020")
            string? Meta(string prop)
            {
                var mm = Regex.Match(html, "<meta[^>]+property=\"" + prop + "\"[^>]+content=\"([^\"]*)\"", RegexOptions.IgnoreCase);
                return mm.Success ? WebUtility.HtmlDecode(mm.Groups[1].Value).Trim() : null;
            }
            string? title = Meta("og:title");
            string? artist = Meta("og:description")?.Split('·').FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(title)) return string.IsNullOrEmpty(artist) ? title : artist + " - " + title;
            return null;
        }

        /// <summary>Opens the folder in File Explorer with the file(s) selected.</summary>
        public static void ShowInFolder(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0) return;
            var pidls = new List<IntPtr>();
            IntPtr folder = IntPtr.Zero;
            try
            {
                if (paths.Count == 1)
                {
                    IntPtr pidl = ILCreateFromPathW(paths[0]);
                    if (pidl != IntPtr.Zero)
                    {
                        pidls.Add(pidl);
                        if (SHOpenFolderAndSelectItems(pidl, 0, null, 0) == 0) return;
                    }
                }
                else
                {
                    // Several files (an Instagram post with many pictures): select them all.
                    folder = ILCreateFromPathW(Path.GetDirectoryName(paths[0])!);
                    foreach (var p in paths)
                    {
                        IntPtr pidl = ILCreateFromPathW(p);
                        if (pidl != IntPtr.Zero) pidls.Add(pidl);
                    }
                    if (folder != IntPtr.Zero && pidls.Count > 0)
                    {
                        var children = pidls.Select(ILFindLastID).ToArray();
                        if (SHOpenFolderAndSelectItems(folder, (uint)children.Length, children, 0) == 0) return;
                    }
                }
            }
            catch { }
            finally
            {
                foreach (var p in pidls) ILFree(p);
                if (folder != IntPtr.Zero) ILFree(folder);
            }
            try { Process.Start("explorer.exe", $"/select,\"{paths[0]}\""); } catch { }
        }

        public static void ShowInFolder(string path) => ShowInFolder(new[] { path });

        // ---- The tools ---------------------------------------------------------------------------

        /// <summary>gallery-dl.exe (open source): pictures from posts. Next to yt-dlp.</summary>
        public static string GalleryPath => Path.Combine(Folder, "gallery-dl.exe");

        /// <summary>Downloads yt-dlp (and gallery-dl) from GitHub, whichever is missing.</summary>
        public static async Task InstallAsync(IProgress<double>? progress, CancellationToken cancel)
        {
            if (!File.Exists(ExePath))
            {
                // The nightly build: site changes are fixed there first.
                try { await InstallToolAsync("yt-dlp/yt-dlp-nightly-builds", "yt-dlp.exe", ExePath, progress, cancel); }
                catch (OperationCanceledException) { throw; }
                catch { await InstallToolAsync("yt-dlp/yt-dlp", "yt-dlp.exe", ExePath, progress, cancel); }
            }
            // The pictures tool is a bonus: videos work without it, so a problem here
            // doesn't stop anything (it's tried again when a post needs it).
            if (!File.Exists(GalleryPath))
            {
                try { await InstallGalleryAsync(cancel); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { CrashLog.Write("gallery-dl install", ex); }
            }
            SetInt("UpdatedAt", NowMinutes());
        }

        /// <summary>
        /// gallery-dl's Windows exe. Its file name has changed between releases, and
        /// not every release has one, so look through the recent ones (GitHub, then
        /// its Codeberg mirror).
        /// </summary>
        private static async Task InstallGalleryAsync(CancellationToken cancel)
        {
            static bool IsWindowsExe(string name)
            {
                string n = name.ToLowerInvariant();
                return n.StartsWith("gallery-dl") && n.EndsWith(".exe") && !n.Contains("x86") && !n.Contains("32") && !n.Contains("arm");
            }
            var tried = new List<string>();
            foreach (var api in new[]
            {
                "https://api.github.com/repos/mikf/gallery-dl/releases?per_page=8",
                "https://codeberg.org/api/v1/repos/mikf/gallery-dl/releases?limit=8",
            })
            {
                try
                {
                    await DownloadFromReleasesAsync(api, IsWindowsExe, GalleryPath, null, cancel);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { tried.Add(ex.Message); }
            }
            throw new InvalidOperationException("gallery-dl: " + string.Join(" | ", tried));
        }

        private static Task InstallToolAsync(string repo, string asset, string path,
                                             IProgress<double>? progress, CancellationToken cancel) =>
            DownloadFromReleasesAsync($"https://api.github.com/repos/{repo}/releases?per_page=5",
                                      name => name == asset, path, progress, cancel);

        /// <summary>The newest release (of a GitHub / Codeberg release list) with a matching file: download it.</summary>
        private static async Task DownloadFromReleasesAsync(string api, Func<string, bool> wanted, string path,
                                                            IProgress<double>? progress, CancellationToken cancel)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Wibn");
            string json = await http.GetStringAsync(api, cancel);
            using var doc = JsonDocument.Parse(json);
            string? url = null, fileName = null, sha256 = null, sumsUrl = null;
            var names = new List<string>();
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) continue;
                if (!release.TryGetProperty("assets", out var assets)) continue;
                sumsUrl = null;
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    names.Add(name);
                    if (name.Equals("SHA2-256SUMS", StringComparison.OrdinalIgnoreCase) || name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase))
                        sumsUrl = a.GetProperty("browser_download_url").GetString();
                    if (url == null && wanted(name))
                    {
                        url = a.GetProperty("browser_download_url").GetString();
                        fileName = name;
                        // GitHub lists each file's SHA-256 ("sha256:…") since 2025.
                        if (a.TryGetProperty("digest", out var dg) && dg.GetString() is string d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            sha256 = d.Substring(7);
                    }
                }
                if (url != null) break;
            }
            if (string.IsNullOrEmpty(url))
                throw new InvalidOperationException("no matching file at " + api + " (files: " + string.Join(", ", names.Take(20)) + ")");

            // Without a digest, the release's own checksum list (yt-dlp publishes SHA2-256SUMS).
            if (sha256 == null && sumsUrl != null)
            {
                string sums = await http.GetStringAsync(sumsUrl, cancel);
                foreach (var line in sums.Split('\n'))
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[1] == fileName) { sha256 = parts[0]; break; }
                }
            }
            // A program that gets the user's sign-in is never run unchecked.
            if (sha256 == null || !Regex.IsMatch(sha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidOperationException("no SHA-256 for " + fileName + " at " + api);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string download = path + ".download";
            string got;
            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0;
                using var input = await resp.Content.ReadAsStreamAsync(cancel);
                using var file = File.Create(download);
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                byte[] buffer = new byte[1 << 16];
                long done = 0, lastReport = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), cancel);
                    hash.AppendData(buffer, 0, n);
                    done += n;
                    if (total > 0 && done - lastReport > total / 50) { lastReport = done; progress?.Report((double)done / total); }
                }
                got = System.Convert.ToHexString(hash.GetHashAndReset());
            }
            if (!got.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                Converter.TryDelete(download);
                throw new InvalidOperationException($"{fileName}: SHA-256 mismatch (expected {sha256}, got {got})");
            }
            File.Move(download, path, true);
        }

        private static int NowMinutes() => (int)((DateTime.UtcNow - DateTime.UnixEpoch).TotalMinutes);

        /// <summary>
        /// Updates both tools: once a day before downloading, or (force) after a failed
        /// download, at most once an hour. True if it ran.
        /// </summary>
        private static async Task<bool> UpdateAsync(bool force)
        {
            int now = NowMinutes();
            int last = GetInt("UpdatedAt", 0);
            if (now - last < (force ? 60 : 24 * 60)) return false;
            SetInt("UpdatedAt", now);
            await RunUpdateAsync(ExePath, "--force-ipv4", "--update-to", "nightly");
            if (File.Exists(GalleryPath)) await RunUpdateAsync(GalleryPath, "--update");
            return true;
        }

        private static async Task RunUpdateAsync(string exe, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p == null) return;
                var done = p.WaitForExitAsync();
                if (await Task.WhenAny(done, Task.Delay(TimeSpan.FromMinutes(2))) != done) { try { p.Kill(); } catch { } }
            }
            catch { }
        }

        // ---- Helpers --------------------------------------------------------------------------

        private static int GetInt(string name, int fallback)
        {
            using var key = Registry.CurrentUser.OpenSubKey(OurKey);
            return key?.GetValue(name) is int v ? v : fallback;
        }

        private static void SetInt(string name, int value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(OurKey);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ILCreateFromPathW(string path);
        [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] private static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl,
            [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[]? apidl, uint flags);
    }
}
