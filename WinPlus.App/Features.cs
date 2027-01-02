using System;
using System.Linq;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The features the user chose (in the installer, or later in Settings → Features).
    /// A feature that's off doesn't show in the side menu and starts nothing in the
    /// background. Heavy extras (FFmpeg, yt-dlp) are only downloaded for the
    /// features that need them.
    /// Stored in HKCU\Software\WinPlus\Features (the installer writes it); a
    /// missing value means the feature's default: on, except the newer ones that
        /// start off (e.g. a build run straight from the source, or an update).
    /// </summary>
    internal static class Features
    {
        public sealed record Feature(string Id, string Name, string Description, string[] NavKeys, string? Download = null, bool DefaultOn = true);

        public static readonly Feature[] All =
        {
            new("desktop", Lang.T("سطح المكتب"), Lang.T("لون مربع التحديد ومؤشر الماوس"), new[] { "desktop" }),
            new("cleanup", Lang.T("التنظيف"), Lang.T("التنظيف (الملفات المؤقتة والكاش وسلة المهملات) والمساحة (أكبر الملفات والمكررة)"), new[] { "big", "temp", "dup", "bin" }),
            new("find", Lang.T("ابحث عن ملف"), Lang.T("نافذة بحث سريعة عن أي ملف أو مجلد، من الصفحة الرئيسية أو باختصار تحطه في اختصارات الكيبورد"), new[] { "find" }),
            new("hotkeys", Lang.T("اختصارات الكيبورد"), Lang.T("اختصاراتك الخاصة في أي مكان"), new[] { "hotkeys" }),
            new("specs", Lang.T("مواصفات الجهاز"), Lang.T("كل مواصفات جهازك: المعالج، الرام وكل قطعة فيها، كرت الشاشة، الأقراص، الشاشات، اللوحة الأم وويندوز"), new[] { "specs" }),
            new("ram", Lang.T("استهلاك الرام"), Lang.T("أكثر البرامج استهلاكًا للرام"), new[] { "ram" }),
            new("lock", Lang.T("قفل الملفات"), Lang.T("قفل الملفات والمجلدات بكلمة سر"), new[] { "lock" }),
            new("startup", Lang.T("برامج بدء التشغيل"), Lang.T("طفّي البرامج اللي تشتغل مع الجهاز"), new[] { "startup" }),
            new("deskwidgets", Lang.T("ويدجتس سطح المكتب"), Lang.T("ويدجتس على سطح المكتب: استهلاك الجهاز، أذكار، صور، كتابة وغيرها"), new[] { "deskwidgets" }),
            new("wibnbar", Lang.T("تاسك بار Wibn"), Lang.T("تاسك بار خاص بـWibn بدل تاسك بار ويندوز، بشكل ويندوز أو الماك"), new[] { "wibnbar" }),
            new("startmenu", Lang.T("قائمة ابدأ"), Lang.T("قائمة ابدأ خاصة بـWibn بدل قائمة ويندوز: بحث، المثبتة، وكل البرامج"), new[] { "startmenu" }),
            new("uninstall", Lang.T("حذف البرامج"), Lang.T("احذف البرامج المثبتة وبرامج ويندوز المدمجة، حتى إيدج"), new[] { "uninstall" }),
            new("downloads", Lang.T("ترتيب التحميلات"), Lang.T("توزيع الملفات على مجلدات حسب النوع"), new[] { "downloads" }),
            new("convert", Lang.T("تحويل الصيغ"), Lang.T("اسحب ملف واضغط Space. المقاطع والصوت تحتاج FFmpeg (تقريبًا 140 ميقا)"), new[] { "convert" }, "ffmpeg"),
            new("resize", Lang.T("تغيير الأبعاد"), Lang.T("اسحب صورة أو مقطع واضغط R"), new[] { "resize" }),
            new("compress", Lang.T("ضغط الملفات"), Lang.T("اسحب ملف واضغط C، بدون ما يكبر الملف أبد"), new[] { "compress" }),
            new("audiovideo", Lang.T("صورة على صوت"), Lang.T("حط صورة على ملف MP3 ويصير مقطع MP4. يحتاج FFmpeg"), new[] { "audiovideo" }, "ffmpeg"),
            new("videoedit", Lang.T("معدّل المقاطع"), Lang.T("قص المقطع، شيل صوته أو ضيف صوت فوقه، وحط صور وكتابة بالخط واللون اللي تبيه، واحجب أجزاء منه. يحتاج FFmpeg"), new[] { "videoedit" }, "ffmpeg"),
            new("video", Lang.T("تحميل المقاطع"), Lang.T("Ctrl+H والصق رابط من يوتيوب، انستا، تويتر، ريديت، تيك توك، سبوتيفاي. يحتاج yt-dlp (تقريبًا 18 ميقا)"), new[] { "video" }, "ytdlp"),
            new("capture", Lang.T("تصوير الشاشة"), Lang.T("صورة لمكان تحدده أو للشاشة كاملة، تسجيل فيديو، وحفظ آخر دقيقة. كل نوع باختصار تختاره. الفيديو يحتاج FFmpeg"), new[] { "capture" }),
            new("game", Lang.T("وضع الألعاب"), Lang.T("Game Booster: يوقف خدمات الخلفية مثل Windows Update و SysMain أثناء اللعب ويرجّعها بعدها"), new[] { "game" }),
            new("wallpapers", Lang.T("الخلفيات"), Lang.T("خلفياتك من صور ومقاطع متحركة، وتبدّل بينها باختصار يفتحها بنص الشاشة مع حركة ناعمة"), new[] { "wallpapers" }),
            new("discord", "Discord", Lang.T("إضافات لبرنامج ديسكورد تضيفها بضغطة زر، أولها إيموجي الآيفون"), new[] { "discord" }),
        };

        private const string Key = @"Software\WinPlus\Features";

        public static bool IsOn(string id)
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            if (key?.GetValue(id) is int v) return v != 0;
            return All.FirstOrDefault(f => f.Id == id)?.DefaultOn ?? true;
        }

        public static void Set(string id, bool on)
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue(id, on ? 1 : 0, RegistryValueKind.DWord);
        }

        /// <summary>
        /// Screen capture is on for everyone (it was off unless chosen): once, with the update that turned it on by
        /// default, also for those who had it off then. After that, their own choice again.
        /// </summary>
        public static void CaptureOnForEveryone()
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(Key);
                if (key.GetValue("_captureOnForEveryone") is int) return;   // done already
                key.SetValue("capture", 1, RegistryValueKind.DWord);
                key.SetValue("_captureOnForEveryone", 1, RegistryValueKind.DWord);
            }
            catch (Exception ex) { CrashLog.Write("features", ex); }
        }

        /// <summary>Is the side-menu page with this key part of an enabled feature?</summary>
        public static bool IsNavOn(string navKey)
        {
            var f = All.FirstOrDefault(x => x.NavKeys.Contains(navKey));
            return f == null || IsOn(f.Id);
        }

        /// <summary>Is the extra download of this feature already here?</summary>
        public static bool IsDownloaded(Feature f) => f.Download switch
        {
            "ffmpeg" => Converter.FindFfmpeg() != null,
            "ytdlp" => VideoDownloader.IsInstalled,
            _ => true,
        };

        public static System.Threading.Tasks.Task DownloadAsync(Feature f, IProgress<double>? progress) => f.Download switch
        {
            "ffmpeg" => Converter.DownloadFfmpegAsync(progress, default),
            "ytdlp" => VideoDownloader.InstallAsync(progress, default),
            _ => System.Threading.Tasks.Task.CompletedTask,
        };

        /// <summary>
        /// After installing: download the extras of the chosen features in the
        /// background (the installer itself stays small).
        /// </summary>
        public static async System.Threading.Tasks.Task DownloadMissingAsync()
        {
            foreach (var f in All.Where(f => f.Download != null && IsOn(f.Id) && !IsDownloaded(f)))
            {
                try { await DownloadAsync(f, null); }
                catch (Exception ex) { CrashLog.Write("download " + f.Download, ex); }
            }
        }
    }
}
