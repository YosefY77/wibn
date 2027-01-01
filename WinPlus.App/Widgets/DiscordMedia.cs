using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// What's in a Discord message besides words, drawn in the island: pictures, GIFs (moving), videos (press to
    /// play with sound, again to pause), GIF videos (Tenor's, playing silently in a loop), stickers, and emojis in the
    /// text (Discord's own custom ones from Discord, the others as Twemoji pictures, as Discord shows them).
    /// </summary>
    internal static class DiscordMedia
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly Brush Dark = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x00, 0x00)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        // ---- Pictures, GIFs, videos --------------------------------------------------------------------------

        /// <summary>Its size: as it is, or smaller to fit (its shape kept).</summary>
        private static Size Fit(int w, int h, double maxW, double maxH)
        {
            if (w <= 0 || h <= 0) return new Size(maxW, Math.Min(maxH, maxW * 9 / 16));
            double k = Math.Min(1, Math.Min(maxW / w, maxH / h));
            return new Size(Math.Max(24, w * k), Math.Max(24, h * k));
        }

        /// <summary>
        /// One picture, GIF or video, rounded, at most this big. <paramref name="watching"/>: a video started
        /// (true) or stopped (false), so the island stays while it plays.
        /// </summary>
        public static FrameworkElement Build(DiscordBridge.MediaItem m, double maxW, double maxH, Action<bool>? watching)
        {
            var size = Fit(m.Width, m.Height, maxW, maxH);
            var box = new Border
            {
                Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(10), Background = Dark,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0),
            };
            void Round() => box.Clip = new RectangleGeometry(new Rect(0, 0, box.Width, box.Height), 10, 10);
            Round();
            try
            {
                switch (m.Kind)
                {
                    case "gif": box.Child = Gif(m.Url, size); break;
                    case "gifv": box.Child = Video(m.Url, loop: true, watching); break;
                    case "video": box.Child = Video(m.Url, loop: false, watching); break;
                    default: box.Child = Picture(m.Url, size); break;
                }
            }
            catch (Exception ex) { CrashLog.Write("discord media", ex); }
            return box;
        }

        private static Image Picture(string url, Size size)
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(url);
            img.DecodePixelWidth = (int)Math.Ceiling(size.Width * 2);   // sharp on a high-DPI screen, not bigger
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            var image = new Image { Source = img, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        /// <summary>A GIF, moving: downloaded, its frames made (as the picture widget does), shown each for its time.</summary>
        private static Image Gif(string url, Size size)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var timer = new DispatcherTimer();
            List<(BitmapSource frame, TimeSpan delay)>? frames = null;
            int at = 0;
            timer.Tick += (_, _) =>
            {
                if (frames == null || frames.Count < 2) { timer.Stop(); return; }
                at = (at + 1) % frames.Count;
                image.Source = frames[at].frame;
                timer.Interval = frames[at].delay;
            };
            image.Unloaded += (_, _) => timer.Stop();
            image.Loaded += (_, _) => { if (frames is { Count: > 1 }) timer.Start(); };
            _ = LoadGif();
            return image;

            async System.Threading.Tasks.Task LoadGif()
            {
                try
                {
                    byte[] bytes = await Http.GetByteArrayAsync(url);   // (back on the UI thread after)
                    using (var ms = new MemoryStream(bytes)) frames = PictureWidget.GifFrames(ms, (int)Math.Ceiling(Math.Max(size.Width, size.Height) * 2));
                    if (frames.Count == 0)
                    {
                        var still = new BitmapImage();
                        still.BeginInit();
                        still.StreamSource = new MemoryStream(bytes);
                        still.CacheOption = BitmapCacheOption.OnLoad;
                        still.EndInit();
                        still.Freeze();
                        image.Source = still;
                        return;
                    }
                    image.Source = frames[0].frame;
                    timer.Interval = frames[0].delay;
                    if (image.IsLoaded) timer.Start();
                }
                catch (Exception ex) { CrashLog.Write("discord gif", ex); }
            }
        }

        /// <summary>
        /// A video. Looping (a GIF video): plays silently on its own, over and over. Otherwise: its first picture
        /// with a play button; pressed, it plays with sound; pressed again, it pauses.
        /// </summary>
        /// <remarks>
        /// The video is downloaded first and played from the file: WPF's player didn't open Discord's addresses
        /// ("Only site-of-origin pack URIs are supported for media", in the log), so it gets a file on this PC.
        /// </remarks>
        private static FrameworkElement Video(string url, bool loop, Action<bool>? watching)
        {
            var media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.UniformToFill,
                ScrubbingEnabled = true, IsMuted = loop,
            };
            var grid = new Grid();
            grid.Children.Add(media);
            var wait = new TextBlock { Text = "\uE895", FontFamily = WidgetBits.Icons, FontSize = 16, Foreground = Brushes.White, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(wait);
            bool ready = false, wanted = false;
            _ = Fetch();
            async System.Threading.Tasks.Task Fetch()
            {
                try
                {
                    string file = await Cached(url);
                    media.Source = new Uri(file, UriKind.Absolute);
                    ready = true;
                    grid.Children.Remove(wait);
                    if (loop || wanted) { if (media.IsLoaded) media.Play(); }
                    else if (media.IsLoaded) media.Pause();   // opened paused: its first picture shows
                }
                catch (Exception ex) { CrashLog.Write("discord video " + url, ex); wait.Text = "\uE783"; }
            }
            if (loop)
            {
                media.Loaded += (_, _) => { if (ready) media.Play(); };
                media.MediaEnded += (_, _) => { media.Position = TimeSpan.Zero; media.Play(); };
                return grid;
            }

            var play = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Shade,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uE768", FontFamily = WidgetBits.Icons, FontSize = 18, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) },
            };
            var length = new Border
            {
                Background = Shade, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
                Child = new TextBlock { Foreground = Brushes.White, FontSize = 11 },
            };
            grid.Children.Add(play);
            grid.Children.Add(length);
            grid.Cursor = Cursors.Hand;
            bool playing = false;
            void Set(bool on)
            {
                if (on == playing) return;
                if (!ready) { wanted = on; play.Visibility = on ? Visibility.Collapsed : Visibility.Visible; if (on) watching?.Invoke(true); playing = on; return; }
                playing = on;
                if (on) media.Play(); else media.Pause();
                play.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
                watching?.Invoke(on);
            }
            // Opened paused, so its first picture shows (and how long it is).
            media.Loaded += (_, _) => { if (ready) { if (playing) media.Play(); else media.Pause(); } };
            media.MediaOpened += (_, _) =>
            {
                if (!playing) media.Position = TimeSpan.FromMilliseconds(1);
                if (media.NaturalDuration.HasTimeSpan)
                {
                    var d = media.NaturalDuration.TimeSpan;
                    ((TextBlock)length.Child).Text = d.ToString(d.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
                    length.Visibility = Visibility.Visible;
                }
            };
            media.MediaEnded += (_, _) => { Set(false); media.Position = TimeSpan.FromMilliseconds(1); };
            media.MediaFailed += (_, e) => CrashLog.Write("discord video " + url, e.ErrorException ?? new Exception("the video didn't open"));
            media.Unloaded += (_, _) => { if (playing) { playing = false; watching?.Invoke(false); } };
            grid.MouseLeftButtonUp += (_, e) => { e.Handled = true; Set(!playing); };
            return grid;
        }

        private static readonly string CacheDir = Path.Combine(Path.GetTempPath(), "Wibn", "discord-media");
        private static bool _cleaned;

        /// <summary>The video as a file here (downloaded once; files over a day old are cleared the first time).</summary>
        private static async System.Threading.Tasks.Task<string> Cached(string url)
        {
            Directory.CreateDirectory(CacheDir);
            if (!_cleaned)
            {
                _cleaned = true;
                foreach (var f in Directory.GetFiles(CacheDir))
                    try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f); } catch { }
            }
            string name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(url)));
            string ext = Path.GetExtension(new Uri(url).AbsolutePath);
            if (ext.Length is 0 or > 5) ext = ".mp4";
            string file = Path.Combine(CacheDir, name + ext);
            if (File.Exists(file)) return file;
            string part = file + ".part";
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var from = await response.Content.ReadAsStreamAsync();
                await using var to = File.Create(part);
                await from.CopyToAsync(to);
            }
            File.Move(part, file, overwrite: true);
            return file;
        }

        // ---- Words with emojis --------------------------------------------------------------------------------

        private static readonly Regex Custom = new(@"<(a?):(\w+):(\d+)>", RegexOptions.Compiled);

        /// <summary>
        /// The message's words into <paramref name="text"/>, emojis as pictures in the line. Emojis alone (as
        /// Discord does) are drawn big.
        /// </summary>
        public static void Fill(TextBlock text, string words)
        {
            text.Inlines.Clear();
            var parts = Split(words);
            bool alone = parts.Count > 0 && parts.Count <= 27 && parts.All(p => p.emoji != null || string.IsNullOrWhiteSpace(p.text));
            double size = alone ? 32 : text.FontSize * 1.3;
            var run = new StringBuilder();
            void Flush() { if (run.Length > 0) { text.Inlines.Add(new Run(run.ToString())); run.Clear(); } }
            foreach (var (piece, emoji) in parts)
            {
                if (emoji == null) { run.Append(piece); continue; }
                Flush();
                text.Inlines.Add(new InlineUIContainer(Emoji(emoji, piece, size)) { BaselineAlignment = BaselineAlignment.Center });
            }
            Flush();
        }

        /// <summary>The words in pieces: plain text, and emojis (each with its picture's address).</summary>
        private static List<(string text, string? emoji)> Split(string words)
        {
            var list = new List<(string, string?)>();
            int at = 0;
            foreach (Match m in Custom.Matches(words))
            {
                Unicode(words.Substring(at, m.Index - at), list);
                string animated = m.Groups[1].Value;
                list.Add((":" + m.Groups[2].Value + ":", $"https://cdn.discordapp.com/emojis/{m.Groups[3].Value}.{(animated.Length > 0 ? "gif" : "png")}?size=64"));
                at = m.Index + m.Length;
            }
            Unicode(words.Substring(at), list);
            return list;
        }

        private static void Unicode(string s, List<(string, string?)> list)
        {
            var plain = new StringBuilder();
            var e = StringInfo.GetTextElementEnumerator(s);
            while (e.MoveNext())
            {
                string el = e.GetTextElement();
                string? url = TwemojiOf(el);
                if (url == null) { plain.Append(el); continue; }
                if (plain.Length > 0) { list.Add((plain.ToString(), null)); plain.Clear(); }
                list.Add((el, url));
            }
            if (plain.Length > 0) list.Add((plain.ToString(), null));
        }

        /// <summary>An emoji's Twemoji picture (the pictures Discord uses), or null if it's not an emoji.</summary>
        private static string? TwemojiOf(string el)
        {
            var points = new List<int>();
            for (int i = 0; i < el.Length; i++)
            {
                int cp = char.ConvertToUtf32(el, i);
                if (char.IsHighSurrogate(el[i])) i++;
                points.Add(cp);
            }
            if (points.Count == 0) return null;
            int first = points[0];
            bool keycap = points.Contains(0x20E3);
            bool emoji = keycap
                || (first >= 0x1F000 && first <= 0x1FAFF)
                || (first >= 0x2600 && first <= 0x27BF)
                || (first >= 0x2300 && first <= 0x23FF)
                || (first >= 0x2B00 && first <= 0x2BFF)
                || ((first == 0xA9 || first == 0xAE || (first >= 0x2190 && first <= 0x21FF) || first == 0x3030 || first == 0x303D) && points.Contains(0xFE0F));
            if (!emoji) return null;
            // Twemoji's file names: the code points in hex, without the "as emoji" mark (unless joined with others).
            var used = points.Contains(0x200D) ? points : points.Where(p => p != 0xFE0F).ToList();
            return "https://cdn.jsdelivr.net/gh/jdecked/twemoji@latest/assets/72x72/" + string.Join("-", used.Select(p => p.ToString("x"))) + ".png";
        }

        private static readonly Dictionary<string, BitmapImage> EmojiCache = new();

        /// <summary>An emoji's picture (Discord's animated ones still), or its text if the picture doesn't come.</summary>
        private static FrameworkElement Emoji(string url, string fallback, double size)
        {
            var holder = new Border { Width = size, Height = size, Margin = new Thickness(1, 0, 1, 0) };
            try
            {
                if (!EmojiCache.TryGetValue(url, out var img))
                {
                    img = new BitmapImage();
                    img.BeginInit();
                    img.UriSource = new Uri(url);
                    img.DecodePixelWidth = 64;
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.EndInit();
                    EmojiCache[url] = img;
                }
                var image = new Image { Source = img, Width = size, Height = size };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                holder.Child = image;
                img.DownloadFailed += (_, _) => { EmojiCache.Remove(url); holder.Width = double.NaN; holder.Child = new TextBlock { Text = fallback, FontSize = size * 0.8 }; };
            }
            catch { holder.Width = double.NaN; holder.Child = new TextBlock { Text = fallback }; }
            return holder;
        }
    }
}
