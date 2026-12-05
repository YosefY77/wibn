using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace WinPlus
{
    /// <summary>
    /// "Text" in the capture bar: reads the writing in the picked area with Windows' own
    /// OCR (nothing leaves the PC) and copies it right away, one line under another as on the
    /// screen (a wider gap between lines becomes an empty line), with a small notice.
    /// Tries each OCR language installed (Arabic, English…) and keeps the one that read most.
    /// </summary>
    internal static class TextGrabber
    {
        public static async void Show(Bitmap part)
        {
            string text;
            try
            {
                text = await ReadAsync(part);
            }
            catch (Exception ex)
            {
                CrashLog.Write("capture ocr", ex);
                CaptureToast.Show(Lang.T("ما قدرت أقرا الكتابة"), ex.Message);
                return;
            }
            finally
            {
                part.Dispose();
            }
            if (text.Length == 0)
            {
                CaptureToast.Show(Lang.T("ما لقيت كتابة"), Lang.T("جرّب تحدد مكان أكبر أو الكتابة أوضح"));
                return;
            }
            if (!await CopyTextAsync(text)) { CaptureToast.Show(Lang.T("ما قدرت أنسخ النص"), Lang.T("جرّب مرة ثانية")); return; }
            string first = text.Split("\r\n")[0];
            if (first.Length > 60) first = first[..60] + "…";
            CaptureToast.Show(Lang.T("انسخ النص"), first + "\n" + Lang.T("تقدر تلصقه بأي مكان (Ctrl+V)"));
        }

        /// <summary>
        /// Puts the text on the clipboard with Windows' own calls. WPF's Clipboard.SetText froze
        /// the app (it retries for about a second inside, and OLE's flush after it) and could
        /// throw even though the text was already copied. Here: open, put, close, and if another
        /// app has the clipboard open right now, wait a moment without blocking and try again.
        /// </summary>
        internal static async Task<bool> CopyTextAsync(string text)
        {
            for (int i = 0; i < 20; i++)
            {
                if (TryPut(text)) return true;
                await Task.Delay(50);
            }
            CrashLog.Write("capture ocr copy", new InvalidOperationException("clipboard busy, error " + Marshal.GetLastWin32Error()));
            return false;
        }

        private static HwndSource? _owner;

        private static bool TryPut(string text)
        {
            // An owner window is needed: with none, Windows refuses SetClipboardData after EmptyClipboard.
            _owner ??= new HwndSource(new HwndSourceParameters("Wibn clipboard") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
            if (!OpenClipboard(_owner.Handle)) return false;
            try
            {
                if (!EmptyClipboard()) return false;
                IntPtr mem = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (UIntPtr)((text.Length + 1) * 2));
                if (mem == IntPtr.Zero) return false;
                IntPtr p = GlobalLock(mem);
                if (p == IntPtr.Zero) { GlobalFree(mem); return false; }
                Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                Marshal.WriteInt16(p, text.Length * 2, 0);
                GlobalUnlock(mem);
                if (SetClipboardData(13 /* CF_UNICODETEXT */, mem) == IntPtr.Zero) { GlobalFree(mem); return false; }
                return true;   // the clipboard owns the memory now
            }
            finally
            {
                CloseClipboard();
            }
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr mem);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr mem);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr mem);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr mem);

        private static async Task<string> ReadAsync(Bitmap part)
        {
            var languages = OcrEngine.AvailableRecognizerLanguages;
            if (languages.Count == 0)
                throw new InvalidOperationException(Lang.T("ويندوز ما فيه لغة للتعرف على الكتابة. أضف لغة من الإعدادات ← الوقت واللغة"));

            using var soft = await Task.Run(() => ToSoftwareBitmap(Prepare(part)));   // off the window thread: no freeze on a big area
            string best = "";
            int bestScore = -1;
            foreach (var language in Ordered(languages))
            {
                var engine = OcrEngine.TryCreateFromLanguage(language);
                if (engine == null) continue;
                var result = await engine.RecognizeAsync(soft);
                int score = Score(result, language);
                if (score > bestScore) { bestScore = score; best = Join(result); }
            }
            return best.Trim();
        }

        /// <summary>The user's own languages first (a tie keeps theirs).</summary>
        private static IEnumerable<Language> Ordered(IReadOnlyList<Language> available)
        {
            var mine = Windows.System.UserProfile.GlobalizationPreferences.Languages;
            return available.OrderBy(l =>
            {
                for (int i = 0; i < mine.Count; i++)
                    if (mine[i].StartsWith(l.LanguageTag.Split('-')[0], StringComparison.OrdinalIgnoreCase)) return i;
                return mine.Count;
            });
        }

        /// <summary>How much it read in its own script: digits, plus Arabic letters for an Arabic
        /// engine and other letters for the rest (Arabic read by an English engine comes out as
        /// Latin junk, and the other way round), so English text goes to the English engine.</summary>
        private static int Score(OcrResult result, Language language)
        {
            bool arabic = language.LanguageTag.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                       || language.LanguageTag.StartsWith("fa", StringComparison.OrdinalIgnoreCase)
                       || language.LanguageTag.StartsWith("ur", StringComparison.OrdinalIgnoreCase);
            int score = 0;
            foreach (var line in result.Lines)
                foreach (var word in line.Words)
                {
                    int good = 0;
                    foreach (char c in word.Text)
                        if (char.IsDigit(c) || (char.IsLetter(c) && IsArabic(c) == arabic)) good++;
                    // A word that's mostly odd marks is likely noise.
                    if (good * 2 >= word.Text.Length) score += good;
                }
            return score;
        }

        private static bool IsArabic(char c) => c is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ﭐ' and <= '﻿';

        /// <summary>Line under line, in the order they are on the screen; a gap bigger than a
        /// line's height becomes an empty line (a new paragraph).</summary>
        private static string Join(OcrResult result)
        {
            var lines = result.Lines
                .Select(l => (Text: LineText(l), Box: Bounds(l)))
                .Where(l => l.Text.Trim().Length > 0)
                .ToList();
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    var prev = lines[i - 1].Box;
                    var cur = lines[i].Box;
                    double gap = cur.Top - prev.Bottom;
                    double height = Math.Max(1, Math.Min(prev.Height, cur.Height));
                    sb.Append("\r\n");
                    if (gap > height * 1.1) sb.Append("\r\n");
                }
                sb.Append(lines[i].Text.Trim());
            }
            return sb.ToString();
        }

        /// <summary>
        /// The words of a line in reading order. Windows gives Arabic words left to right as
        /// they sit on the screen, so "واحد اثنين ثلاثة" came out "ثلاثة اثنين واحد". Here
        /// they're put by their place: an Arabic line from right to left, keeping the English
        /// words and numbers inside it left to right; an English line the other way round.
        /// </summary>
        private static string LineText(OcrLine line)
        {
            var words = line.Words.Where(w => w.Text.Length > 0).ToList();
            if (words.Count == 0) return "";
            int ar = words.Count(w => HasArabic(w.Text));
            bool rtl = ar * 2 >= words.Count && ar > 0;
            words = rtl ? words.OrderByDescending(w => w.BoundingRect.X + w.BoundingRect.Width).ToList()
                        : words.OrderBy(w => w.BoundingRect.X).ToList();

            // A run of words of the other direction reads the other way: flip it back.
            var order = new List<string>(words.Count);
            for (int i = 0; i < words.Count;)
            {
                bool other = rtl ? !HasArabic(words[i].Text) : HasArabic(words[i].Text);
                int j = i;
                while (j < words.Count && (rtl ? !HasArabic(words[j].Text) : HasArabic(words[j].Text)) == other) j++;
                var run = words.GetRange(i, j - i).Select(w => w.Text).ToList();
                if (other) run.Reverse();
                order.AddRange(run);
                i = j;
            }
            return string.Join(" ", order);
        }

        private static bool HasArabic(string word) => word.Any(IsArabic);

        private static Rect Bounds(OcrLine line)
        {
            double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
            foreach (var w in line.Words)
            {
                var x = w.BoundingRect;
                l = Math.Min(l, x.X); t = Math.Min(t, x.Y);
                r = Math.Max(r, x.X + x.Width); b = Math.Max(b, x.Y + x.Height);
            }
            return l == double.MaxValue ? Rect.Empty : new Rect(l, t, r - l, b - t);
        }

        /// <summary>Small writing reads much better bigger: up to 3x, within what OCR takes.
        /// On white so see-through parts don't turn black.</summary>
        private static Bitmap Prepare(Bitmap part)
        {
            int max = (int)OcrEngine.MaxImageDimension;
            int longest = Math.Max(part.Width, part.Height);
            double scale = longest < 400 ? 3 : longest < 1200 ? 2 : 1;
            scale = Math.Min(scale, (double)max / longest);
            int w = Math.Max(1, (int)(part.Width * scale)), h = Math.Max(1, (int)(part.Height * scale));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(part, 0, 0, w, h);
            return bmp;
        }

        private static async Task<SoftwareBitmap> ToSoftwareBitmap(Bitmap bmp)
        {
            using (bmp)
            {
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await stream.WriteAsync(ms.ToArray().AsBuffer());
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            }
        }
    }
}
