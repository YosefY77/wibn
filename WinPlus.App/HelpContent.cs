using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using static WinPlus.HelpArt;

namespace WinPlus
{
    /// <summary>One feature in a page's help: what it does, why it's worth it, and a picture.</summary>
    internal sealed record HelpItem(string Title, string What, string Why, Func<FrameworkElement> Picture);

    /// <summary>A page's help: a line about the page, then its features.</summary>
    internal sealed record HelpPage(string Title, string Intro, HelpItem[] Items);

    /// <summary>
    /// The help behind the "!" on every page. Each text is in both languages here (not in
    /// Lang.En), since it's long and only shown in this one place.
    /// </summary>
    internal static class HelpContent
    {
        private static string L(string ar, string en) => Lang.English ? en : Lang.T(ar);   // (Arabic: in فصحى)

        private static HelpItem I(string arTitle, string enTitle, string arWhat, string enWhat, string arWhy, string enWhy, Action<HelpArt> draw)
            => new(L(arTitle, enTitle), L(arWhat, enWhat), L(arWhy, enWhy), () => { var a = new HelpArt(); draw(a); return a.Done(); });

        public static HelpPage? For(string page) => page switch
        {
            "desktop" => Desktop(),
            "big" => Big(),
            "temp" => Temp(),
            "dup" => Dup(),
            "bin" => Bin(),
            "hotkeys" => Hotkeys(),
            "ram" => Ram(),
            "lock" => Lock(),
            "startup" => Startup(),
            "uninstall" => UninstallHelp(),
            "startmenu" => StartMenuHelp(),
            "downloads" => Downloads(),
            "convert" => Convert(),
            "resize" => Resize(),
            "compress" => Compress(),
            "archive" => Archive(),
            "audiovideo" => AudioVideo(),
            "videoedit" => VideoEdit(),
            "find" => Find(),
            "video" => Video(),
            "capture" => Capture(),
            "volume" => Volume(),
            "specs" => Specs(),
            "game" => GameHelp(),
            "anim" => Animations(),
            "wallpapers" => WallpapersHelp(),
            "discord" => DiscordHelp(),
            "general" => General(),
            _ => null,
        };

        // ---- Desktop -----------------------------------------------------------------------------

        private static HelpPage Desktop() => new(L("سطح المكتب", "Desktop"),
            L("شكل سطح المكتب والمجلدات ومؤشر الماوس.", "The look of the desktop, folders and the mouse pointer."),
            new[]
            {
                I("لون مربع التحديد", "Selection box color",
                  "المربع اللي يطلع لما تسحب الماوس عشان تحدد ملفات، تعطيه اللون اللي تبيه، وحدوده بعد.",
                  "The box that appears when you drag to select files gets the color you want, its border too.",
                  "تشوف وش حددت بوضوح، وبلون يمشي مع خلفيتك.",
                  "See clearly what you've selected, in a color that suits your wallpaper.",
                  a =>
                  {
                      a.Screen();
                      a.Icon(30, 24, Blue, "a.png");
                      a.Icon(80, 24, Green, "b.mp4");
                      a.Icon(30, 78, Orange, "c.pdf");
                      a.Icon(80, 78, Red, "d.zip");
                      a.Dashed(18, 14, 100, 110, Purple, 0x45);
                      a.Cursor(118, 124);
                  }),
                I("تثبيت الملفات على حجم واحد", "Keep every folder at one size",
                  "ويندوز يحفظ حجم الأيقونات لكل مجلد لحاله، فلو كبّرت الأيقونات في مجلد تبقى باقي المجلدات مثل ما هي. شغّل \"تثبيت الملفات على حجم واحد\" من صفحة سطح المكتب، وبعدها أي حجم أو عرض تحطه في أي مجلد (أيقونات كبيرة، تفاصيل، أو Ctrl مع عجلة الماوس) يتطبق على كل المجلدات على طول: المفتوحة تتغير قدامك، وأي مجلد تفتحه بعدين يطلع بنفس الحجم. لما تشغّله، المجلد المفتوح هو اللي يحدد الحجم.",
                  "Windows keeps the icon size of each folder on its own, so making the icons big in one folder leaves the rest as they were. Turn on \"Keep every folder at one size\" on the Desktop page, and from then on any size or view you set in any folder (large icons, details, or Ctrl + mouse wheel) goes to every folder right away: the open ones change in front of you, and any folder you open later shows at the same size. When you turn it on, the open folder sets the size.",
                  "كل مجلداتك بنفس الشكل، بدل ما تغيّر الحجم مجلد مجلد.",
                  "All your folders look the same, instead of changing the size folder by folder.",
                  a =>
                  {
                      a.Screen();
                      a.Window(14, 14, 110, 100, "A");
                      a.Window(134, 14, 110, 100, "B");
                      a.Icon(30, 44, Blue, "a.png");
                      a.Icon(150, 44, Green, "b.mp4");
                  }),
                I("مؤشر الماوس", "Mouse pointer",
                  "تغيّر لون مؤشر الماوس وحجمه. وأصغر حجم في ويندوز 32 بكسل، فلو تبي مؤشرك الخاص أصغر من كذا نزّل \"حجم المؤشر الخاص\" لين 25%.",
                  "Change the mouse pointer's color and size. Windows' smallest size is 32 px; to make your own pointer smaller than that, lower \"Custom pointer size\" down to 25%.",
                  "تلقاه بسرعة على الشاشة، خصوصًا لو عندك أكثر من شاشة.",
                  "Find it fast on screen, especially with more than one monitor.",
                  a =>
                  {
                      a.Screen();
                      a.Cursor(40, 45, 1);
                      a.Cursor(100, 35, 2, Yellow);
                      a.Cursor(180, 25, 3, Green);
                  }),
            });

        // ---- Cleanup -----------------------------------------------------------------------------

        private static HelpPage Find() => new(L("ابحث عن ملف", "Find a file"),
            L("يدور لك على أي ملف أو مجلد في الجهاز باسمه.", "Finds any file or folder on your PC by its name."),
            new[]
            {
                I("ابحث بالاسم", "Search by name",
                  "اكتب اسم الملف أو جزء منه واضغط Enter أو \"ابحث\". يدور في كل الأقراص مع بعض (أو في القرص اللي تختاره)، والنتائج تطلع أول بأول وهو يدور. لو كتبت أكثر من كلمة لازم كلها تكون في الاسم بأي ترتيب. وتقدر تستخدم * و ? مثل *.pdf (كل ملفات PDF) أو صورة*. يطلع لك أول 3000 نتيجة، والأقرب للاسم اللي كتبته فوق.",
                  "Type the file's name or part of it and press Enter or \"Search\". It looks through all your drives at once (or the one you pick), and results show while it searches. With more than one word, all of them must be in the name, in any order. You can use * and ?, like *.pdf (every PDF) or photo*. It shows up to 3000 results, the closest to what you typed first.",
                  "تلقى ملف نسيت وين حطيته بثواني، بدون ما تفتح مجلد مجلد.",
                  "Find a file you forgot where you put in seconds, without opening folder after folder.",
                  a =>
                  {
                      a.Rect(14, 12, 222, 24, Panel, 6, 255, Line);
                      a.Glyph(28, 24, "", 11, Muted);
                      a.Text(42, 16, "report", 11, Ink);
                      string[] names = { "report.docx", "report 2025.pdf", "old report.xlsx" };
                      for (int i = 0; i < 3; i++)
                      {
                          a.File(30, 62 + i * 30, i == 1 ? "PDF" : "DOC", i == 1 ? Red : Blue, 0.6);
                          a.Text(52, 54 + i * 30, names[i], 11, Ink);
                      }
                  }),
                I("ليش سريع", "Why it's fast",
                  "أول شي يسأل فهرس ويندوز، فالملفات اللي في سطح المكتب والمستندات والتحميلات وغيرها تطلع على طول. وبنفس الوقت يمر على الأقراص بأكثر من مسار مع بعض عشان يلقى الباقي. مجلد ويندوز نفسه ما يدور فيه إلا لو فعّلت \"ابحث في ملفات ويندوز كمان\"، لأنه فيه مئات الآلاف من ملفات النظام اللي غالبًا ما تدورها.",
                  "First it asks Windows' index, so files in your Desktop, Documents, Downloads and the like show at once. At the same time it walks the drives along several paths together to find the rest. Windows' own folder is only searched if you tick \"Search Windows' own files too\", since it holds hundreds of thousands of system files you rarely look for.",
                  "النتائج اللي تبيها تطلع بثانية بدل ما تنتظر القرص كله.",
                  "The results you want show in a second instead of waiting for the whole drive.",
                  a =>
                  {
                      for (int i = 0; i < 4; i++) a.Rect(30 + i * 10, 30 + i * 22, 150, 6, i == 0 ? Green : Blue, 3, 0xFF);
                      a.Glyph(200, 40, "", 26, Yellow);
                  }),
                I("افتح أو روح لمكانه", "Open it or go to it",
                  "دبل كليك على النتيجة (أو Enter) يفتحها. كليك يمين: \"فتح مكانه\" يفتح المجلد اللي فيه والملف محدد، و\"نسخ المسار\" ينسخ مكانه الكامل. \"وقّف البحث\" أو Esc يوقفه.",
                  "Double-click a result (or Enter) to open it. Right-click: \"Open its location\" opens the folder it's in with the file selected, and \"Copy path\" copies its full path. \"Stop\" or Esc stops the search.",
                  "توصل للملف نفسه أو لمجلده على طول.",
                  "Get straight to the file or to its folder.",
                  a =>
                  {
                      a.Folder(70, 70, 40);
                      a.File(160, 70, "PDF", Red);
                  }),
            });

        private static HelpPage Big() => new(L("أكبر الملفات", "Biggest files"),
            L("يلقى لك الملفات اللي ماخذة أكثر مساحة في القرص.", "Finds the files taking the most space on your drive."),
            new[]
            {
                I("أكبر 200 ملف", "The 200 biggest files",
                  "يمر على القرص كله ويرتب لك أكبر الملفات، وتقدر ترسل اللي ما تبيه لسلة المهملات. ملفات ويندوز ما تطلع عشان ما تحذفها بالغلط.",
                  "Goes through the whole drive and lists the biggest files; send the ones you don't want to the recycle bin. Windows' own files never show, so you can't delete them by mistake.",
                  "تفضّي مساحة كبيرة بدقايق، بدل ما تدوّر مجلد مجلد.",
                  "Free up a lot of space in minutes, instead of going folder by folder.",
                  a =>
                  {
                      string[] names = { "game.iso", "movie.mkv", "backup.zip", "video.mp4" };
                      double[] part = { 0.95, 0.7, 0.45, 0.25 };
                      string[] size = { "48 GB", "12 GB", "6 GB", "2 GB" };
                      for (int i = 0; i < 4; i++)
                      {
                          a.Text(14, 16 + i * 32, names[i], 11, Ink);
                          a.Bar(14, 33 + i * 32, 180, part[i], i == 0 ? Red : Blue);
                          a.Text(204, 26 + i * 32, size[i], 11, Muted);
                      }
                  }),
                I("البحث في النتائج", "Search the results",
                  "بعد الفحص اكتب في خانة البحث جزء من اسم الملف أو المجلد أو نوعه (مثل mp4 أو Downloads)، والقائمة تبيّن لك بس اللي يطابق. تقدر تكتب أكثر من كلمة، ولازم كلها تكون في مسار الملف. Esc أو زر × يمسح البحث، والملفات اللي حددتها تبقى محددة.",
                  "After the scan, type part of a file's name, folder or type (like mp4 or Downloads) in the search box and the list shows only what matches. You can type more than one word; all of them must be in the file's path. Esc or the × button clears the search, and the files you ticked stay ticked.",
                  "تلقى الملف اللي تبي تحذفه على طول، بدل ما تقلّب في 200 ملف.",
                  "Find the file you want to delete right away, instead of scrolling through 200.",
                  a =>
                  {
                      a.Rect(14, 12, 222, 24, Panel, 6, 255, Line);
                      a.Glyph(28, 24, "", 11, Muted);
                      a.Text(42, 16, "mp4", 11, Ink);
                      string[] names = { "movie.mp4", "video.mp4" };
                      string[] size = { "12 GB", "2 GB" };
                      for (int i = 0; i < 2; i++)
                      {
                          a.Text(14, 50 + i * 30, names[i], 11, Ink);
                          a.Text(204, 50 + i * 30, size[i], 11, Muted);
                      }
                  }),
            });

        private static HelpPage Temp() => new(L("الملفات المؤقتة", "Temporary files"),
            L("ملفات ويندوز والبرامج يسوونها مؤقتًا وينسونها.", "Files Windows and apps make for a while and then forget."),
            new[]
            {
                I("تنظيف المؤقتة والكاش", "Clean temporary files and cache",
                  "يحذف الملفات المؤقتة وكاش البرامج والمتصفحات. ويندوز والبرامج يرجعون يسوونها لما يحتاجونها، فحذفها آمن.",
                  "Deletes temporary files and app and browser caches. Windows and apps make them again when needed, so it's safe.",
                  "يرجّع لك قيقات من المساحة بضغطة، وأحيانًا يحل مشاكل البرامج.",
                  "Gets back gigabytes with one click, and sometimes fixes misbehaving apps.",
                  a =>
                  {
                      a.Glyph(70, 70, "", 56, Muted);
                      a.Text(30, 16, "Temp", 11, Muted);
                      a.Text(90, 10, "Cache", 11, Muted);
                      a.Arrow(120, 70, 165, 70, Green);
                      a.Center(210, 60, "+ 8.4 GB", 18, Green, true);
                      a.Center(210, 84, L("صارت فاضية", "freed"), 11, Muted);
                  }),
            });

        private static HelpPage Dup() => new(L("الملفات المكررة", "Duplicate files"),
            L("يلقى الملفات اللي عندك منها أكثر من نسخة.", "Finds files you have more than one copy of."),
            new[]
            {
                I("نسخ متطابقة 100%", "100% identical copies",
                  "يقارن محتوى الملفات نفسه، مو بس الاسم. فلو صورة محفوظة مرتين باسمين مختلفين يطلعها.",
                  "Compares what's inside the files, not just the names. A photo saved twice under two names still shows up.",
                  "تحذف النسخ الزايدة وأنت متطمّن إنها نفس الشي بالضبط.",
                  "Delete the extra copies knowing they're exactly the same.",
                  a =>
                  {
                      a.File(40, 40, "JPG", Blue, 1.6);
                      a.File(170, 40, "JPG", Blue, 1.6);
                      a.Center(130, 70, "=", 34, Green, true);
                      a.Center(64, 120, "IMG_01.jpg", 10, Muted);
                      a.Center(194, 120, L("نسخة.jpg", "copy.jpg"), 10, Muted);
                  }),
            });

        private static HelpPage Bin() => new(L("سلة المهملات", "Recycle bin"),
            L("وين يروح اللي تحذفه من البرنامج.", "Where what you delete in the app goes."),
            new[]
            {
                I("كل شي يقدر يرجع", "Everything can come back",
                  "اللي تحذفه من صفحات التنظيف ما ينحذف نهائيًا، يروح لسلة مهملات ويندوز أول.",
                  "What you delete from the cleanup pages isn't gone for good: it goes to Windows' recycle bin first.",
                  "لو حذفت شي بالغلط ترجعه بسهولة.",
                  "Deleted something by mistake? Bring it back easily.",
                  a =>
                  {
                      a.File(40, 50, "PDF", Red, 1.3);
                      a.Arrow(90, 70, 150, 70, Muted);
                      a.Glyph(190, 70, "", 50, Muted);
                      a.Arrow(170, 110, 70, 110, Green);
                      a.Center(120, 128, L("رجّعه", "Restore"), 11, Green, true);
                  }),
            });

        // ---- Tools -------------------------------------------------------------------------------

        private static HelpPage Hotkeys() => new(L("اختصارات الكيبورد", "Keyboard shortcuts"),
            L("اختصاراتك الخاصة اللي تشتغل في أي مكان.", "Your own shortcuts that work anywhere."),
            new[]
            {
                I("اختصار لأي شي", "A shortcut for anything",
                  "تختار أزرار، وتختار وش تفتح: برنامج، ملف، مجلد أو موقع. وتشتغل في أي مكان حتى لو البرنامج مخفي جنب الساعة.",
                  "Pick the keys and what they open: an app, a file, a folder or a website. They work anywhere, even with the app hidden by the clock.",
                  "تفتح اللي تستخدمه كل يوم بلحظة، بدون ما تدوّره.",
                  "Open what you use every day in a moment, without looking for it.",
                  a =>
                  {
                      double x = a.Keys(18, 30, "Ctrl", "Alt", "N");
                      a.Arrow(x + 6, 42, x + 34, 42, Ink);
                      a.Window(x + 42, 16, 252 - x - 42, 60, "Notepad");
                      x = a.Keys(18, 100, "Ctrl", "Alt", "Y");
                      a.Arrow(x + 6, 112, x + 34, 112, Ink);
                      a.Glyph(x + 60, 112, "", 26, Blue);
                  }),
            });

        private static HelpPage Ram() => new(L("استهلاك الرام", "RAM usage"),
            L("وش البرامج اللي ماخذة أكثر رام الحين.", "Which apps take the most memory right now."),
            new[]
            {
                I("أكثر البرامج استهلاكًا", "The hungriest apps",
                  "قائمة البرامج مرتبة حسب الرام اللي ماخذته، مع كل نوافذها مجموعة.",
                  "Your apps sorted by the memory they use, all their windows added up.",
                  "تعرف ليش الجهاز ثقيل، وتسكّر اللي ماخذ أكثر من حقه.",
                  "Find out why the PC is slow and close what's taking too much.",
                  a =>
                  {
                      string[] names = { "Chrome", "Discord", "Photoshop", "Spotify" };
                      double[] part = { 0.9, 0.5, 0.38, 0.2 };
                      string[] size = { "3.1 GB", "1.4 GB", "1.1 GB", "520 MB" };
                      for (int i = 0; i < 4; i++)
                      {
                          a.Rect(14, 18 + i * 32, 14, 14, Apps[i], 3);
                          a.Text(34, 15 + i * 32, names[i], 11, Ink);
                          a.Bar(110, 21 + i * 32, 90, part[i], part[i] > 0.8 ? Red : Blue);
                          a.Text(208, 15 + i * 32, size[i], 10, Muted);
                      }
                  }),
            });

        private static HelpPage Lock() => new(L("قفل الملفات", "File lock"),
            L("تقفل أي ملف أو مجلد بكلمة سر.", "Lock any file or folder with a password."),
            new[]
            {
                I("قفل بكلمة سر", "Lock with a password",
                  "الملف يتشفر تشفير حقيقي (AES-256) ويصير بصيغة .wplock، ومحد يقدر يفتحه إلا بكلمة السر. وتقدر تقفل من الكليك يمين على أي ملف.",
                  "The file is really encrypted (AES-256) into a .wplock, and nobody opens it without the password. You can also lock from the right-click menu.",
                  "ملفاتك الخاصة تبقى خاصة، حتى لو أحد استخدم جهازك أو أخذ الملف.",
                  "Your private files stay private, even if someone uses your PC or takes the file.",
                  a =>
                  {
                      a.File(30, 46, "PDF", Red, 1.4);
                      a.Arrow(84, 72, 120, 72, Ink);
                      a.Glyph(146, 72, "", 34, Yellow);
                      a.Arrow(172, 72, 196, 72, Ink);
                      a.File(204, 46, "LOCK", Purple, 1.4);
                      a.Center(130, 124, "••••••", 16, Muted, true);
                  }),
                I("يرجع يتقفل لحاله", "Locks itself again",
                  "تفتحه بكلمة السر وتشتغل عليه، ولما تسكّر البرنامج اللي فاتحه يرجع يتقفل بنفس الكلمة.",
                  "Open it with the password and work on it; once you close the app it's open in, it locks again with the same password.",
                  "ما تنسى ملف مفتوح بدون قفل.", "You never leave a file unlocked by accident.",
                  a =>
                  {
                      a.Glyph(50, 70, "", 34, Green);
                      a.Window(90, 36, 90, 70, "Word");
                      a.Arrow(186, 70, 206, 70, Ink);
                      a.Glyph(228, 70, "", 34, Yellow);
                  }),
            });

        private static HelpPage Startup() => new(L("برامج بدء التشغيل", "Startup apps"),
            L("البرامج اللي تشتغل لحالها مع تشغيل الجهاز.", "The apps that start by themselves with your PC."),
            new[]
            {
                I("طفّي اللي ما تحتاجه", "Turn off what you don't need",
                  "كل برنامج يشتغل مع الجهاز له مفتاح، تطفيه ويوقف يشتغل لحاله (ويبقى موجود). تطلع حتى تطبيقات المتجر (مثل ChatGPT)، والقائمة تتحدث لحالها أول ما يتغير شي.",
                  "Every app that starts with the PC has a switch; turn it off and it stops starting by itself (it stays installed). Store apps (like ChatGPT) show too, and the list updates by itself the moment anything changes.",
                  "الجهاز يقلع أسرع، والرام تبقى فاضية للي تحتاجه.",
                  "The PC starts faster, and memory stays free for what you need.",
                  a =>
                  {
                      string[] names = { "Steam", "Discord", "Spotify", "OneDrive" };
                      bool[] on = { false, true, false, true };
                      for (int i = 0; i < 4; i++)
                      {
                          a.Rect(18, 18 + i * 30, 14, 14, Apps[i + 1], 3);
                          a.Text(40, 15 + i * 30, names[i], 11, Ink);
                          a.Switch(196, 18 + i * 30, on[i]);
                      }
                  }),
            });

        private static HelpPage Downloads() => new(L("ترتيب التحميلات", "Organize downloads"),
            L("الملفات اللي تنزل تتوزع على مجلدات حسب نوعها.", "Downloaded files are sorted into folders by type."),
            new[]
            {
                I("ترتيب تلقائي", "Automatic sorting",
                  "أول ما يخلص تحميل ملف، يروح لمجلده: الصور مع الصور، المقاطع مع المقاطع، وهكذا. وتقدر ترتب الموجود أو أي مجلد ثاني، وتتراجع.",
                  "As soon as a download finishes, it goes to its folder: pictures with pictures, videos with videos… You can also sort what's there or any other folder, and undo it.",
                  "مجلد التحميلات يبقى مرتب للأبد، وتلقى الملف بسرعة.",
                  "Your Downloads stays tidy for good, and files are easy to find.",
                  a =>
                  {
                      a.Glyph(40, 75, "", 40, Blue);
                      a.Arrow(70, 75, 120, 32, Muted, 1.5);
                      a.Arrow(70, 75, 120, 75, Muted, 1.5);
                      a.Arrow(70, 75, 120, 118, Muted, 1.5);
                      a.Folder(140, 32, 22);
                      a.Folder(140, 75, 22);
                      a.Folder(140, 118, 22);
                      a.Text(160, 25, L("الصور", "Pictures"), 11, Ink);
                      a.Text(160, 68, L("المقاطع", "Videos"), 11, Ink);
                      a.Text(160, 111, L("المستندات", "Documents"), 11, Ink);
                  }),
            });

        // ---- Files -------------------------------------------------------------------------------

        private static HelpPage Convert() => new(L("تحويل الصيغ", "Convert formats"),
            L("تحوّل الصور والمقاطع والصوت لأي صيغة ثانية بسحبة.", "Turn pictures, videos and audio into another format with a drag."),
            new[]
            {
                I("اسحب واضغط Space", "Drag and press Space",
                  "وأنت تسحب أي ملف من المستكشف أو سطح المكتب، اضغط Space وتطلع قائمة دائرية بالصيغ. حط الملف على الصيغة وخلاص.",
                  "While dragging any file from Explorer or the desktop, press Space and a round menu of formats appears. Drop the file on one and you're done.",
                  "بدون مواقع تحويل ولا برامج ثانية، وملفاتك ما تطلع من جهازك.",
                  "No converter websites or other apps, and your files never leave your PC.",
                  a =>
                  {
                      a.Screen();
                      a.Dot(150, 72, 104, Panel, 0xF0);
                      a.Dot(150, 72, 40, Back);
                      string[] fmt = { "PNG", "JPG", "WEBP", "GIF", "ICO", "PDF" };
                      for (int i = 0; i < fmt.Length; i++)
                      {
                          double ang = -Math.PI / 2 + i * Math.PI * 2 / fmt.Length;
                          a.Center(150 + 36 * Math.Cos(ang), 72 + 36 * Math.Sin(ang), fmt[i], 9, i == 0 ? Blue : Ink, true);
                      }
                      a.File(30, 30, "HEIC", Orange);
                      a.Cursor(52, 56);
                      a.Key(20, 112, "Space");
                  }),
                I("ترجع للأصل", "Go back to the original",
                  "الملف الأصلي ينحفظ مخفي 30 يوم، فلو غيّرت رايك ترجعه.",
                  "The original is kept hidden for 30 days, so you can change your mind.",
                  "تجرّب أي تحويل بدون خوف.", "Try any conversion without worry.",
                  a =>
                  {
                      a.File(40, 50, "MP4", Purple, 1.4);
                      a.Arrow(95, 62, 160, 62, Ink);
                      a.File(180, 50, "MP3", Green, 1.4);
                      a.Arrow(160, 100, 95, 100, Yellow);
                      a.Center(128, 120, L("30 يوم", "30 days"), 11, Yellow, true);
                  }),
            });

        private static HelpPage Resize() => new(L("تغيير الأبعاد", "Resize"),
            L("تكبّر أو تصغّر الصور والمقاطع.", "Make pictures and videos bigger or smaller."),
            new[]
            {
                I("اسحب واضغط R", "Drag and press R",
                  "وأنت تسحب صورة أو مقطع اضغط R، وتختار الحجم اللي تبيه.",
                  "While dragging a picture or video, press R and pick the size you want.",
                  "صورة على قد اللي يطلبه موقع أو برنامج، بثواني.",
                  "A picture at exactly the size a website or app asks for, in seconds.",
                  a =>
                  {
                      a.Rect(20, 20, 110, 80, Wall, 4, 255, Line);
                      a.Center(75, 60, "4000×3000", 10, Ink);
                      a.Arrow(140, 60, 170, 60, Ink);
                      a.Rect(180, 40, 56, 42, Wall, 3, 255, Line);
                      a.Center(208, 61, "1280×960", 8, Ink);
                      a.Key(110, 112, "R");
                  }),
            });

        private static HelpPage Compress() => new(L("ضغط الملفات", "Compress"),
            L("تصغّر حجم الصور والمقاطع والصوت.", "Shrink pictures, videos and audio."),
            new[]
            {
                I("اسحب واضغط C", "Drag and press C",
                  "وأنت تسحب الملف اضغط C، ويطلع لك ملف أصغر بنفس الشكل تقريبًا. وما يطلع أكبر من الأصل أبد.",
                  "While dragging the file press C, and you get a smaller file that looks about the same. It's never bigger than the original.",
                  "ترسل المقاطع في الواتس والديسكورد بدون حد الحجم، وتوفر مساحة.",
                  "Send videos on WhatsApp and Discord within their size limits, and save space.",
                  a =>
                  {
                      a.File(30, 34, "MP4", Purple, 1.6);
                      a.Center(54, 112, "120 MB", 12, Ink, true);
                      a.Arrow(100, 64, 150, 64, Ink);
                      a.File(180, 46, "MP4", Purple, 1.1);
                      a.Center(196, 112, "18 MB", 12, Green, true);
                      a.Key(112, 82, "C");
                  }),
            });

        private static HelpPage StartMenuHelp() => new(L("قائمة ابدأ", "Start menu"),
            L("قائمة ابدأ خاصة بـWibn بدل قائمة ويندوز.", "Wibn's own Start menu instead of Windows'."),
            new[]
            {
                I("القائمة", "The menu",
                  "تفتح بدل قائمة ويندوز. فوق خانة البحث: اكتب على طول وتطلع لك البرامج، وEnter يفتح أول نتيجة والأسهم تتنقل بينها، ولو ما لقيت برنامج تقدر تدوّر في الملفات. تحتها البرامج المثبتة، وتحتها كل البرامج من الألف للياء. وتحت اسمك، ومستكشف الملفات، وإعدادات ويندوز، والقفل، وزر التشغيل: اضغطه ويطلع منه لفوق عمود زجاجي فيه السكون وإعادة التشغيل وإيقاف التشغيل، ويصير الزر سهم يشيله.",
                  "Opens instead of Windows' Start. A search box on top: just type and the apps show, Enter opens the first one and the arrows move between them; if no app matches you can search your files. Below it your pinned apps, then every app from A to Z. At the bottom your name, File Explorer, Windows Settings, lock, and the power button: click it and a glass column with sleep, restart and shut down comes up out of it, and the button turns into an arrow that puts it away.",
                  "قائمة نظيفة وسريعة بدون إعلانات ولا مقترحات.",
                  "A clean, fast menu with no ads or suggestions.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(70, 8, 120, 112, Panel, 10);
                      a.Rect(80, 16, 100, 12, Muted, 6, 0x60);
                      for (int r = 0; r < 2; r++)
                          for (int c = 0; c < 4; c++)
                              a.Rect(86 + c * 24, 36 + r * 22, 14, 14, Apps[(r * 4 + c) % Apps.Length], 4);
                      for (int i = 0; i < 3; i++)
                      {
                          a.Rect(84, 84 + i * 9, 7, 6, Apps[i + 3], 2);
                          a.Rect(96, 85 + i * 9, 58, 4, Muted, 2);
                      }
                      a.Dot(84, 113, 8, Ink);
                      a.Glyph(176, 113, "\uE7E8", 9, Ink);
                      a.Taskbar(Apps, 2);
                  }),
                I("زر الويندوز", "The Windows key",
                  "زر الويندوز وCtrl + Esc وزر ابدأ في التاسك بار يفتحونها، وضغطة ثانية تسكّرها. عشان زر الويندوز يشتغل حتى فوق البرامج اللي شغالة كمسؤول، اضغط \"فعّل زر الويندوز\" مرة وحدة ووافق على طلب المسؤول: يشتغل مساعد صغير كمسؤول شغله بس زر الويندوز، وWibn نفسه يظل برنامج عادي. ولو قفلت Wibn، زر الويندوز يرجع يفتح قائمة ويندوز على طول.",
                  "The Windows key, Ctrl + Esc and the taskbar's Start button open it, and pressing again closes it. For the Windows key to work over apps running as administrator too, press \"Turn on the Windows key\" once and accept the admin prompt: a tiny helper runs as administrator just for the key, while Wibn itself stays a normal app. If you close Wibn, the Windows key opens Windows' Start again right away.",
                  "تفتحها بنفس الطريقة اللي متعود عليها، وما يتغير شي لو Wibn مقفول.",
                  "You open it the way you're used to, and nothing changes when Wibn is closed.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(40, 46, 46, 40, Panel, 8);
                      a.Glyph(63, 66, "\uE782", 22, Blue);
                      a.Arrow(96, 66, 140, 66, Ink);
                      a.Rect(150, 22, 80, 92, Panel, 10);
                      a.Rect(158, 30, 64, 9, Muted, 5, 0x60);
                      for (int c = 0; c < 3; c++) a.Rect(162 + c * 20, 48, 12, 12, Apps[c], 3);
                  }),
                I("التثبيت والكليك يمين", "Pinning and right-click",
                  "كليك يمين على أي برنامج: ملفاته الأخيرة، ثبّته في ابدأ أو شيله، انقله لأول المثبتة، شغّله كمسؤول، افتح مكان ملفه، خصائصه، أو احذفه. واضغط على أي حرف في \"كل البرامج\" وتطلع لك الحروف، تختار واحد وتنتقل له.",
                  "Right-click any app: its recent files, pin it to Start or unpin it, move it to the front of the pinned ones, run it as administrator, open its file's location, its properties, or uninstall it. Click any letter in \"All apps\" and the letters show: pick one to jump to it.",
                  "البرامج اللي تستخدمها كل يوم تكون أول شي تشوفه، وتوصل لأي برنامج بضغطتين.",
                  "The apps you use every day are the first thing you see, and any app is two clicks away.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(40, 20, 110, 100, Panel, 10);
                      for (int i = 0; i < 4; i++)
                      {
                          a.Rect(50, 32 + i * 20, 12, 12, Apps[i], 3);
                          a.Rect(68, 35 + i * 20, 60, 5, Muted, 2);
                      }
                      a.Rect(120, 46, 100, 62, Panel, 6, 255, Ink, 0.5);
                      a.Glyph(132, 58, "\uE718", 10, Ink);
                      a.Rect(142, 56, 64, 5, Ink, 2);
                      a.Glyph(132, 76, "\uE7EF", 10, Ink);
                      a.Rect(142, 74, 54, 5, Muted, 2);
                      a.Glyph(132, 94, "\uE74D", 10, Red);
                      a.Rect(142, 92, 48, 5, Muted, 2);
                      a.Cursor(124, 40);
                  }),
            });

        private static HelpPage UninstallHelp() => new(L("حذف البرامج", "Uninstall programs"),
            L("كل البرامج اللي على جهازك في مكان واحد، وتحذف أي واحد منها.", "Every program on your PC in one place, and remove any of them."),
            new[]
            {
                I("البرامج المثبتة", "Installed programs",
                  "كل برنامج مثبت مع ناشره وإصداره وحجمه. اكتب في خانة البحث عشان تلقاه بسرعة، واضغط \"حذف\" ويفتح برنامج الحذف حقه، مثل لوحة التحكم. لما يخلص يختفي من القائمة لحاله.",
                  "Every installed program with its publisher, version and size. Type in the search box to find one fast, press \"Remove\" and its own uninstaller opens, just like Control Panel. When it's done it leaves the list by itself.",
                  "أسرع من الإعدادات ولوحة التحكم، وكله في نفس البرنامج.",
                  "Faster than Settings and Control Panel, and all in the same app.",
                  a =>
                  {
                      a.Screen();
                      for (int i = 0; i < 3; i++)
                      {
                          a.Rect(30, 18 + i * 34, 200, 28, Panel, 6);
                          a.Rect(38, 24 + i * 34, 16, 16, Apps[i], 4);
                          a.Rect(62, 28 + i * 34, 80, 6, Muted, 3);
                          a.Rect(184, 23 + i * 34, 38, 18, Red, 5);
                      }
                  }),
                I("برامج ويندوز المدمجة", "Windows' built-in apps",
                  "البرامج اللي تجي مع ويندوز (مثل Xbox و Clipchamp والطقس والأخبار وSolitaire) وبرامج المتجر، تنحذف لحسابك بضغطة بدون صلاحية المسؤول. وتقدر ترجّع أي واحد منها من المتجر. والبرامج اللي حذفها يخرب ويندوز (أجزاء ويندوز نفسه، المتجر، الحماية، لغة الجهاز، التعريفات، وVisual C++ و.NET) عليها 🔒 محمي وما تنحذف، ومكتوب تحت اسمها السبب. ولو لازم تحذف واحد منها، اضغط Ctrl + Shift + U في الصفحة: يطلع لك تحذير، ولو أكّدت تنفك الحماية لين تطلع من الصفحة أو تضغط \"رجّع الحماية\".",
                  "The apps that come with Windows (like Xbox, Clipchamp, Weather, News and Solitaire) and Store apps are removed for your account in one click, without admin rights. You can get any of them back from the Store. The ones whose removal would break Windows (parts of Windows itself, the Store, security, the PC's language, drivers, Visual C++ and .NET) are marked 🔒 Protected and can't be removed; the reason shows under the name. If you really must remove one, press Ctrl + Shift + U on the page: you get a warning, and if you confirm, protection is off until you leave the page or press \"Lock again\".",
                  "تنظّف قائمة ابدأ من برامج ما تستخدمها وما تقدر تحذفها من الإعدادات.",
                  "Clear Start of apps you never use and Settings won't let you remove.",
                  a =>
                  {
                      a.Screen();
                      a.Window(40, 14, 180, 100, "Start");
                      for (int i = 0; i < 4; i++) a.Rect(56 + i * 40, 44, 26, 26, Apps[i], 6);
                      a.Glyph(155, 57, "", 22, Red);
                  }),
                I("حذف إيدج", "Remove Edge",
                  "ويندوز ما يخليك تحذف Microsoft Edge. هنا تضغط \"احذف إيدج\" ويحذفه، ويمنع تحديثات ويندوز ترجّعه. WebView2 يبقى لأن برامج كثيرة تحتاجه. تأكد قبلها إن عندك متصفح ثاني وإن مفضلتك وباسورداتك منقولة. ولو بغيته بعدين، اضغط \"اسمح برجوعه\" ويفتح لك صفحة تحميله. يطلب موافقة المسؤول.",
                  "Windows won't let you remove Microsoft Edge. Here you press \"Remove Edge\" and it's gone, and Windows Update can't bring it back. WebView2 stays, since many apps need it. Make sure you have another browser and your favorites and passwords are moved first. If you want it later, press \"Allow it back\" and its download page opens. Asks for admin rights.",
                  "متصفح ما تستخدمه يشتغل في الخلفية وياخذ رام ومساحة ويفتح نفسه بدل متصفحك.",
                  "A browser you don't use runs in the background, takes memory and space, and opens itself instead of your browser.",
                  a =>
                  {
                      a.Screen();
                      a.Glyph(90, 64, "", 44, Blue);
                      a.Arrow(130, 64, 170, 64, Ink);
                      a.Glyph(200, 64, "", 34, Red);
                  }),
            });

        private static HelpPage AudioVideo() => new(L("صورة على صوت", "Picture on audio"),
            L("تحط صورة على ملف صوت ويصير مقطع.", "Put a picture on a sound file and get a video."),
            new[]
            {
                I("صوت + صورة = مقطع", "Sound + picture = video",
                  "اختر ملف الصوت (MP3 أو WAV أو M4A أو غيرها) والصورة، أو اسحبهم على الصفحة، واضغط \"سوّ المقطع\". يطلع لك مقطع MP4 بنفس اسم الصوت وجنبه، والصورة تبان طول المقطع. الملفات الأصلية ما تتغير. يحتاج FFmpeg.",
                  "Pick the sound (MP3, WAV, M4A or others) and the picture, or drag them onto the page, and press \"Make video\". You get an MP4 with the sound's name, next to it, showing the picture the whole time. The original files don't change. Needs FFmpeg.",
                  "يوتيوب وانستا والواتس ما يقبلون ملف صوت لحاله. هنا تحوله مقطع بضغطة، وحجمه صغير لأن الصورة ثابتة.",
                  "YouTube, Instagram and WhatsApp statuses don't take a bare sound file. Here it becomes a video in one click, and a small one, since the picture doesn't move.",
                  a =>
                  {
                      a.File(20, 20, "MP3", Orange);
                      a.File(20, 70, "JPG", Blue);
                      a.Arrow(70, 64, 130, 64, Ink);
                      a.File(170, 40, "MP4", Purple, 1.5);
                  }),
            });

        private static HelpPage VideoEdit() => new(L("معدّل المقاطع", "Video editor"),
            L("تعدّل مقطعك: تقصه، تغيّر صوته، وتحط عليه صور وكتابة وتحجب منه أجزاء.", "Edit your video: cut it, change its sound, and put pictures and text on it or hide parts of it."),
            new[]
            {
                I("قص المقطع", "Cut the video",
                  "اضغط \"افتح المعدّل\" واختر مقطع، أو اسحبه على الصفحة. تحت المقطع شريط فيه مقبضين: حرّكهم ويبقى اللي بينهم بس. تقدر توقف عند أي لحظة وتضغط \"البداية من هنا\" أو \"النهاية هنا\". Space يشغّل ويوقّف، والأسهم تمشي إطار إطار (ومع Shift خمس ثواني). لما تخلص اضغط \"تصدير\" ويطلع مقطع MP4 جديد، والأصلي ما يتغير. يحتاج FFmpeg.",
                  "Press \"Open the editor\" and pick a video, or drag it onto the page. Under the video is a bar with two handles: move them and only what's between them is kept. You can stop at any moment and press \"Start here\" or \"End here\". Space plays and pauses, the arrows step frame by frame (with Shift, five seconds). When you're done press \"Export\" and you get a new MP4; the original doesn't change. Needs FFmpeg.",
                  "تشيل البداية والنهاية الزايدة بدون برنامج مونتاج كبير.",
                  "Trim the extra start and end without a big editing program.",
                  a =>
                  {
                      a.Rect(20, 40, 200, 50, Blue, 8, 0x40);
                      a.Rect(70, 40, 100, 50, Blue, 0, 0xA0);
                      a.Rect(66, 34, 8, 62, Blue, 3, 0xFF);
                      a.Rect(166, 34, 8, 62, Blue, 3, 0xFF);
                  }),
                I("الصوت", "The sound",
                  "من لوحة الخيارات تطفّي صوت المقطع الأصلي أو تعلّيه وتخفّضه، أو بضغطة على زر السماعة جنب المقطع في الشريط. ومن أداة \"صوت\" تضيف أغنية أو تعليق صوتي، وكل صوت يصير له طبقة في الشريط تبين موجاته: اسحبها عشان تغيّر متى يبدأ، واسحب طرفها عشان تقصها، وحدد علوه. تقدر تضيف أكثر من صوت.",
                  "From the settings panel turn the original sound off or up and down, or click the speaker beside the video on the timeline. From the \"Audio\" tool add a song or a voice-over: each sound gets its own layer on the timeline showing its waves. Drag it to change when it starts, drag its edge to cut it, and set its volume. You can add more than one.",
                  "تحط أغنية على مقطعك أو تشيل صوت مزعج بضغطة.",
                  "Put a song on your clip, or remove an annoying sound, in one click.",
                  a =>
                  {
                      a.Rect(20, 50, 200, 30, Blue, 6, 0x40);
                      a.Rect(60, 34, 140, 6, Green, 3, 0xFF);
                      a.Glyph(40, 30, "\uE8D6", 22, Green);
                  }),
                I("صور وكتابة", "Pictures and text",
                  "\"أضف كتابة\" يحط كتابة فوق المقطع: اكتبها في اللوحة، واختر الخط من خطوط جهازك، والحجم واللون، وعريض أو بظل أو بخلفية داكنة. \"أضف صورة\" يحط صورة (مثل شعار). اسحب أي واحد بالماوس عشان تحركه، ومن الزاوية تكبره وتصغره. كليك يمين عليه: تكرره أو تقدّمه أو ترجّعه أو تحذفه.",
                  "\"Add text\" puts text over the video: type it in the panel and pick the font (from your PC's fonts), its size and color, bold, a shadow or a dark box behind it. \"Add picture\" lays a picture on it (a logo, say). Drag either with the mouse to move it, and from its corner to make it bigger or smaller. Right-click it to duplicate it, bring it forward, send it back or delete it.",
                  "عنوان أو اسمك أو شعارك على المقطع، بالشكل اللي تبيه.",
                  "A title, your name or your logo on the video, looking the way you want.",
                  a =>
                  {
                      a.Rect(20, 20, 200, 110, Blue, 8, 0x30);
                      a.Center(120, 100, "Wibn", 20, Yellow, true);
                      a.File(150, 30, "PNG", Purple);
                  }),
                I("احجب جزء", "Hide a part",
                  "\"احجب جزء\" يحط مربع تحركه وتكبره فوق أي شي تبي تخفيه، مثل وجه أو رقم أو اسم. نوعه: تغبيش أو بكسلة (مربعات) أو مربع أسود، وتقدر تغيّر قوته.",
                  "\"Hide a part\" lays a box you move and resize over anything you want hidden, like a face, a number or a name. Pick blur, pixels or a black box, and how strong it is.",
                  "تنشر المقطع بدون ما تبين أشياء خاصة.",
                  "Share the clip without showing private things.",
                  a =>
                  {
                      a.Rect(20, 20, 200, 110, Blue, 8, 0x30);
                      a.Dashed(80, 45, 70, 50, Ink, 0x90);
                  }),
                I("متى يطلع", "When it shows",
                  "كل شي تضيفه (كتابة، صورة، حجب، صوت) يصير له طبقة في الشريط تحت. اسحب الطبقة يمين ويسار عشان تغيّر متى يطلع، واسحب طرفها عشان تطوّلها أو تقصّرها، واسحبها فوق أو تحت عشان تحطها قدام أو ورا غيرها. Ctrl مع عجلة الماوس يكبّر الشريط ويصغّره.",
                  "Everything you add (text, picture, hiding, sound) gets its own layer on the timeline below. Drag the layer left and right to change when it shows, drag its edge to make it longer or shorter, and drag it up or down to put it in front of or behind others. Ctrl with the mouse wheel zooms the timeline.",
                  "كتابة تطلع بلحظة معينة، أو تغبيش يتبع الشي اللي تخفيه.",
                  "Text that shows at a certain moment, or a blur only while the thing you're hiding is there.",
                  a =>
                  {
                      a.Rect(20, 60, 200, 26, Blue, 6, 0x40);
                      a.Rect(90, 92, 70, 6, Orange, 3, 0xFF);
                  }),
            });

        private static HelpPage Archive() => new(L("ملف مضغوط", "Archive"),
            L("تحط ملفات ومجلدات في ملف واحد مضغوط.", "Put files and folders into one compressed file."),
            new[]
            {
                I("اسحب واضغط Z", "Drag and press Z",
                  "تسحب ملفات أو مجلد وتضغط Z، ويصير ZIP أو 7Z أو RAR.",
                  "Drag files or a folder and press Z: you get a ZIP, 7Z or RAR.",
                  "ترسل مجموعة ملفات كملف واحد، وبحجم أصغر.",
                  "Send a bunch of files as one, and smaller.",
                  a =>
                  {
                      a.File(20, 30, "JPG", Blue);
                      a.File(40, 50, "PDF", Red);
                      a.File(60, 70, "DOC", Blue);
                      a.Arrow(110, 70, 160, 70, Ink);
                      a.File(180, 44, "ZIP", Yellow, 1.5);
                      a.Key(122, 96, "Z");
                  }),
            });

        private static HelpPage Video() => new(L("تحميل المقاطع", "Download videos"),
            L("تحمّل أي مقطع أو أغنية من رابطها.", "Download any video or song from its link."),
            new[]
            {
                I("Ctrl+H والصق الرابط", "Ctrl+H and paste the link",
                  "من أي مكان اضغط Ctrl+H والصق رابط من يوتيوب أو انستا أو تويتر أو تيك توك أو سبوتيفاي، ويطلع تحته صورة المقطع واسمه وطوله. اختر فيديو أو صوت والصيغة: للفيديو MP4 أو MKV أو WEBM وتطلع جوداته (مثل 1080p و720p) وجنب كل وحدة حجمها، وللصوت MP3 (بثلاث جودات) أو M4A أو OPUS أو WAV أو FLAC. وقف بالماوس على أي صيغة ويقولك وش تفرق. واضغط تحميل، ويطلع شريط تحت المقطع يوضّح كم تحمّل من حجمه وكم باقي من الوقت وسرعة التحميل. تقدر تضغط تحميل على طول قبل ما تطلع التفاصيل، ويتحمّل بأعلى جودة. Wibn يتذكر آخر جودة اخترتها. لو سكّرت النافذة (Esc أو × أو كليك برّاها) التحميل يكمل، ولما ترجع تفتحها (Ctrl+H) تشوف كم باقي له، ولو خلص يبين لك إنه خلص مع زر يفتح المجلد.",
                  "From anywhere press Ctrl+H and paste a link from YouTube, Instagram, X, TikTok or Spotify: the video's picture, name and length show under it. Pick video or audio and the format: video comes as MP4, MKV or WEBM with its qualities (like 1080p and 720p) each with its size, audio as MP3 (three qualities), M4A, OPUS, WAV or FLAC. Hover a format to see what sets it apart. Press Download and a bar under the video shows how much of it is done, how long is left and the speed. You can press Download right away before the details show, and it downloads in the best quality. Wibn remembers the last quality you picked. Close the window (Esc, × or a click outside it) and the download goes on; open it again (Ctrl+H) to see how much is left, or that it's done, with a button to open the folder.",
                  "بدون مواقع تحميل مليانة إعلانات وروابط مشبوهة.",
                  "No download websites full of ads and shady links.",
                  a =>
                  {
                      a.Keys(16, 16, "Ctrl", "H");
                      a.Rect(16, 56, 228, 26, Panel, 13, 255, Line);
                      a.Text(28, 61, "youtube.com/watch?v=…", 11, Muted);
                      a.Rect(16, 98, 228, 30, Panel, 8);
                      a.Bar(26, 116, 150, 0.7, Blue, 5);
                      a.Text(26, 100, "video.mp4", 9, Ink);
                      a.Text(190, 108, "70%", 10, Muted);
                  }),
                I("تحميل قائمة تشغيل من يوتيوب", "Download a YouTube playlist",
                  "الصق رابط قائمة تشغيل من يوتيوب (youtube.com/playlist?list=…) في Ctrl+H، ويطلع اسم القائمة وصاحبها وكم مقطع فيها. ولو الرابط لمقطع داخل قائمة يطلع لك خياران: \"هذا المقطع\" أو \"القائمة كاملة\". اختر فيديو أو صوت والصيغة والجودة مثل أي مقطع (كل مقطع يتحمّل بأقرب جودة عنده)، واضغط تحميل. الشريط يوضّح أي مقطع وصل له (مثل مقطع 3 من 25)، وتنحفظ كلها مرقّمة بترتيب القائمة في مجلد باسمها. المقاطع الخاصة أو المحذوفة يتخطاها ويكمل. القائمة الخاصة (Private) ما تنفتح إلا لصاحبها: خلّها غير مدرجة (Unlisted) أو عامة.",
                  "Paste a YouTube playlist link (youtube.com/playlist?list=…) into Ctrl+H: the playlist's name, its channel and how many videos it has show up. If the link is a video inside a playlist, you get two choices: \"This video\" or \"Whole playlist\". Pick video or audio, the format and the quality like for any video (each video comes in the nearest quality it has), and press Download. The bar shows which video it's on (like Video 3 of 25), and they're all saved, numbered in the playlist's order, in a folder named after it. Private or removed videos are skipped and it carries on. A private playlist only opens for its owner: make it Unlisted or Public.",
                  "قائمة كاملة (أغاني أو دروس) بضغطة وحدة بدل ما تحمّل كل مقطع لحاله.",
                  "A whole playlist (songs or lessons) in one click instead of downloading each video on its own.",
                  a =>
                  {
                      a.Rect(16, 16, 228, 26, Panel, 13, 255, Line);
                      a.Text(28, 21, "youtube.com/playlist?list=…", 11, Muted);
                      a.File(24, 58, "01", Red);
                      a.File(74, 58, "02", Red);
                      a.File(124, 58, "03", Red);
                      a.Bar(26, 128, 200, 0.4, Blue, 5);
                      a.Text(26, 110, "3 / 25", 10, Muted);
                  }),
                I("قص المقطع قبل التحميل", "Trim before downloading",
                  "في صفحة تحميل المقاطع اضغط \"قص مقطع\" والصق رابط يوتيوب: يطلع لك اسم المقطع وصورته وطوله. اسحب الدائرتين على الشريط (أو اكتب الوقت مثل 1:30، أو استخدم أزرار ± الثواني) عشان تحدد من وين يبدأ ووين ينتهي، واختر فيديو أو صوت، واضغط \"قص وحمّل\". \"شوف البداية في يوتيوب\" يفتح المقطع من نفس الثانية عشان تتأكد. القص يحتاج FFmpeg، ولو مو موجود ينزّله لحاله أول مرة.",
                  "On the Download videos page press \"Trim\" and paste a YouTube link: you see the video's name, picture and length. Drag the two circles on the bar (or type a time like 1:30, or use the ± seconds buttons) to pick where it starts and ends, choose video or audio, and press \"Trim & download\". \"See the start on YouTube\" opens the video at that second so you can check. Trimming needs FFmpeg; if it's missing, it's downloaded by itself the first time.",
                  "يتحمّل الجزء اللي تبيه بس، فيخلص أسرع والملف أصغر.",
                  "Only the part you want is downloaded, so it's faster and the file is smaller.",
                  a =>
                  {
                      a.Rect(16, 20, 228, 26, Panel, 13, 255, Line);
                      a.Text(28, 25, "youtube.com/watch?v=…", 11, Muted);
                      a.Rect(26, 74, 208, 8, Line, 4);
                      a.Rect(70, 74, 100, 8, Blue, 4);
                      a.Dot(70, 78, 16, Colors.White);
                      a.Dot(170, 78, 16, Colors.White);
                      a.Text(56, 92, "0:42", 10, Ink);
                      a.Text(156, 92, "2:10", 10, Ink);
                      a.Rect(80, 112, 100, 22, Blue, 6);
                      a.Center(130, 123, "✂", 12, Colors.White, true);
                  }),
                I("تسجيل الدخول وحماية حسابك", "Signing in, and keeping your account safe",
                  "\"سجّل دخول\" في صفحة تحميل المقاطع يفتح نافذة داخل Wibn، تسجّل فيها دخولك في انستقرام أو ريديت أو X أو تيك توك أو فيسبوك. كلمة السر ما تمر على Wibn، والجلسة تنحفظ مشفّرة بحساب ويندوز حقك، فلو أحد نسخ الملف لجهاز ثاني ما يقدر يقرأه. وقت التحميل بس تنكتب نسخة مؤقتة لأداة التحميل وتنحذف على طول. Wibn يتمهّل بين الطلبات، ولو الموقع طلب تأكيد إنه أنت يوقف ويقولك. تقدر تختار ملف cookies.txt بنفسك (وWibn يعرض يحذف الأصلي)، و\"استخدم تسجيل دخول متصفحك\" (المتصفح الافتراضي في جهازك) طافي إلا لو شغّلته. \"إزالة\" يمسح كل شي. أدوات التحميل تنزل من GitHub ويتأكد Wibn من بصمتها (SHA-256) قبل يشغّلها.",
                  "\"Sign in\" on the Download videos page opens a window inside Wibn where you sign in to Instagram, Reddit, X, TikTok or Facebook. Your password never passes through Wibn, and the session is saved encrypted with your Windows account, so a copy of the file on another PC can't be read. Only while downloading is a short-lived copy written for the download tool, and it's deleted right after. Wibn waits between requests, and if the site asks to confirm it's you, it stops and tells you. You can pick a cookies.txt yourself (Wibn offers to delete the original), and \"Use your browser's sign-in\" (your default browser) is off unless you turn it on. \"Remove\" wipes it all. The download tools come from GitHub, and Wibn checks their fingerprint (SHA-256) before running them.",
                  "حسابك ما يطلع من جهازك، وما ينسرق لو أحد أخذ ملفاته.",
                  "Your account stays on your PC, and can't be stolen by someone taking its files.",
                  a =>
                  {
                      a.Rect(80, 50, 100, 70, Panel, 10, 255, Line);
                      a.Rect(100, 22, 60, 40, Line, 30);
                      a.Rect(112, 34, 36, 30, Panel, 18);
                      a.Center(130, 86, "🔒", 22, Ink, false);
                      a.Text(70, 128, "cookies.dat (DPAPI)", 10, Muted);
                  }),
            });

        private static HelpPage Capture() => new(L("تصوير الشاشة", "Screen capture"),
            L("صور وفيديو للشاشة، كل نوع باختصار.", "Screenshots and video of the screen, each with its own shortcut."),
            new[]
            {
                I("صورة لمكان تحدده", "A picture of an area",
                  "تحدد المكان بالماوس وتنحفظ صورته وتنسخ، أو صوّر الشاشة كاملة.",
                  "Select an area with the mouse and it's saved and copied, or capture the whole screen.",
                  "تلصقها على طول في أي محادثة.", "Paste it straight into any chat.",
                  a =>
                  {
                      a.Screen();
                      a.Window(20, 14, 150, 100, "Chrome");
                      a.Rect(0, 0, W, H, Colors.Black, 0, 0x50);
                      a.Dashed(60, 40, 110, 70, Ink, 0x20);
                      a.Cursor(170, 110);
                      a.Glyph(220, 30, "", 26, Ink);
                  }),
                I("نسخ الكتابة من الشاشة", "Copy text from the screen",
                  "حدد مكان فيه كتابة واضغط \"النص\" (أو Ctrl+T)، وينسخ اللي مكتوب فيه على طول: كل سطر تحت الثاني والكلمات بترتيبها مثل ما هي بالشاشة، وتلصقه بأي مكان. يقرا العربي والإنجليزي، ويشتغل بجهازك بدون نت.",
                  "Select an area with writing in it and press \"Text\" (or Ctrl+T): what it says is copied right away, each line under the other and the words in order just like on the screen, ready to paste anywhere. Reads Arabic and English, on your PC, no internet.",
                  "تنسخ كلام من صورة أو فيديو أو برنامج ما يخليك تحدد النص.", "Copy words from a picture, a video or an app that won't let you select them.",
                  a =>
                  {
                      a.Screen();
                      a.Window(20, 14, 150, 100, L("صورة", "Picture"));
                      a.Dashed(34, 44, 122, 44, Ink, 0x20);
                      a.Text(42, 50, "Hello Wibn", 11, Ink);
                      a.Text(42, 66, L("مرحبا", "Second line"), 11, Ink);
                      a.Rect(184, 30, 74, 74, Panel, 8, 255, Line);
                      a.Text(192, 40, "Hello Wibn", 9, Ink);
                      a.Text(192, 54, L("مرحبا", "Second line"), 9, Ink);
                      a.Rect(208, 80, 44, 16, Blue, 8);
                  }),
                I("تسجيل فيديو وآخر دقيقة", "Record, and the last minute",
                  "تسجّل الشاشة فيديو، أو تخليه يحفظ آخر دقيقة صارت بضغطة، مثل اللقطات في الألعاب.",
                  "Record the screen, or keep the last minute and save it with one press, like game clips.",
                  "ما يفوتك موقف صار فجأة.", "Never miss something that just happened.",
                  a =>
                  {
                      a.Screen();
                      a.Window(20, 14, 220, 90, L("لعبة", "Game"));
                      a.Dot(36, 124, 12, Red);
                      a.Text(48, 116, "REC", 11, Red, true);
                      a.Bar(90, 121, 150, 1, Blue, 6);
                      a.Text(176, 104, L("آخر دقيقة", "Last minute"), 10, Muted);
                  }),
            });

        private static HelpPage Volume() => new(L("أصوات البرامج", "App volumes"),
            L("صوت كل برنامج لحاله.", "Each app's volume on its own."),
            new[]
            {
                I("علّي ونزّل كل برنامج", "Turn each app up or down",
                  "كل برنامج يشغّل صوت له شريط، تعلّيه أو تنزّله أو تكتمه.",
                  "Every app playing sound gets a slider to raise, lower or mute it.",
                  "تسمع صاحبك في الديسكورد فوق صوت اللعبة، بدون ما تدوّر في إعدادات ويندوز.",
                  "Hear your friend on Discord over the game, without digging through Windows settings.",
                  a =>
                  {
                      string[] names = { L("لعبة", "Game"), "Discord", "Spotify" };
                      double[] part = { 0.35, 0.9, 0.6 };
                      for (int i = 0; i < 3; i++)
                      {
                          a.Rect(18, 24 + i * 38, 18, 18, Apps[i + 2], 4);
                          a.Text(44, 20 + i * 38, names[i], 11, Ink);
                          a.Slider(44, 38 + i * 38, 170, part[i], Blue);
                      }
                      a.Glyph(236, 104, "", 16, Red);
                  }),
            });

        private static HelpPage Specs() => new(L("مواصفات الجهاز", "PC specs"),
            L("كل شي عن جهازك في مكان واحد.", "Everything about your PC in one place."),
            new[]
            {
                I("كل القطع", "Every part",
                  "المعالج، الرام وكل قطعة فيها، كرت الشاشة، الأقراص، الشاشات، اللوحة الأم وويندوز. وتنسخها كلها بضغطة.",
                  "Processor, RAM and every stick, graphics card, drives, screens, motherboard and Windows. Copy it all with one click.",
                  "تعرف إذا لعبة أو برنامج يشتغل عندك، وترسل مواصفاتك لأحد يساعدك.",
                  "Know if a game or app will run, and send your specs to whoever is helping you.",
                  a =>
                  {
                      string[] k = { "CPU", "RAM", "GPU", "SSD" };
                      string[] v = { "Ryzen 7 7800X3D", "32 GB DDR5", "RTX 4070", "1 TB NVMe" };
                      for (int i = 0; i < 4; i++)
                      {
                          a.Text(18, 16 + i * 30, k[i], 11, Muted, true);
                          a.Text(64, 16 + i * 30, v[i], 11, Ink);
                      }
                      a.Glyph(230, 124, "", 18, Blue);
                  }),
            });

        private static HelpPage GameHelp() => new(L("وضع الألعاب", "Game mode"),
            L("خل المعالج كله للعبة.", "Give the whole processor to your game."),
            new[]
            {
                I("Game Booster Mode", "Game Booster Mode",
                  "شغّله مرة وخلاص: أول ما تفتح لعبة يوقف Windows Update و SysMain وخدمات الخلفية اللي تختارها، ويسكّر برامج مثل OneDrive و Teams لو اخترتها، ويرفع أولوية اللعبة. أول ما تطلع منها يرجّع كل شي لحاله. يعرف ألعاب Steam و Epic و Xbox وغيرها لحاله، وتقدر تضيف لعبتك. أول مرة ويندوز يطلب صلاحية المسؤول مرة وحدة بس.",
                  "Turn it on once: as soon as a game starts it stops Windows Update, SysMain and the background services you pick, closes apps like OneDrive and Teams if you choose, and raises the game's priority. When you leave the game everything comes back by itself. It recognizes Steam, Epic, Xbox and other games on its own, and you can add yours. The first time, Windows asks for admin rights just once.",
                  "تحديث أو فهرسة تشتغل فجأة وسط اللعب تسبب تقطيع ولاق. هنا ما تشتغل إلا بعد ما تخلص.",
                  "An update or indexing kicking in mid-game causes stutter and lag. Here they wait until you're done.",
                  a =>
                  {
                      a.Screen();
                      a.Window(20, 14, 130, 100, "Game");
                      a.Glyph(85, 70, "", 34, Green);
                      a.Rect(164, 22, 84, 22, Panel, 6);
                      a.Text(170, 26, "Update", 10, Muted);
                      a.Glyph(236, 33, "", 10, Red);
                      a.Rect(164, 52, 84, 22, Panel, 6);
                      a.Text(170, 56, "SysMain", 10, Muted);
                      a.Glyph(236, 63, "", 10, Red);
                      a.Rect(164, 82, 84, 22, Panel, 6);
                      a.Text(170, 86, "OneDrive", 10, Muted);
                      a.Glyph(236, 93, "", 10, Red);
                  }),
                I("خفّف ويندوز", "Lighten Windows",
                  "من صفحة وضع الألعاب ← خفّف ويندوز، تختار اللي تبيه: توقيف تسجيل الألعاب في الخلفية (اللي ياخذ من كرت الشاشة طول الوقت)، تشغيل وضع اللعب حق ويندوز، وضع الطاقة \"أفضل أداء\"، توقيف الحركات والظلال الصغيرة، توقيف شفافية ويندوز، توقيف الإعلانات والبرامج اللي ويندوز ينزّلها من نفسه، وتوقيف برامج المتجر في الخلفية. زر \"خفّف بالمقترح\" يشغّل الأهم مرة وحدة، و\"رجّع ويندوز مثل ما كان\" يرجّع كل شي. كله من إعداداتك أنت: ما يلمس ملفات النظام ولا يحذف شي ولا يحتاج صلاحية المسؤول، وWibn يحفظ اللي كان قبل كل تغيير ويرجّعه بالضبط، ولو حذفت Wibn يرجّعها كلها لحالها.",
                  "On the Game mode page → Lighten Windows, pick what you want: turn off background game recording (which costs graphics card all the time), turn on Windows' Game Mode, set the power mode to \"Best performance\", turn off small animations and shadows, turn off Windows' transparency, stop ads and apps Windows installs by itself, and stop Store apps running in the background. \"Apply recommended\" turns on the main ones at once, and \"Put Windows back as it was\" undoes it all. It's all your own settings: nothing touches system files, nothing is deleted, no admin rights needed, and Wibn keeps what was there before each change and puts it back exactly; uninstalling Wibn puts it all back by itself.",
                  "جهاز يعلّق حتى مع أقل إعدادات بالقرافكس غالبًا السبب ويندوز نفسه في الخلفية. هنا تخففه بضغطة، وترجّعه بضغطة.",
                  "A PC that stutters even on the lowest graphics settings is often Windows itself working in the background. Here you lighten it with one click, and undo it with one click.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(30, 20, 200, 26, Panel, 6);
                      a.Text(40, 25, "Game DVR", 10, Muted);
                      a.Glyph(218, 33, "\uE73E", 10, Green);
                      a.Rect(30, 52, 200, 26, Panel, 6);
                      a.Text(40, 57, "Animations", 10, Muted);
                      a.Glyph(218, 65, "\uE73E", 10, Green);
                      a.Rect(30, 84, 200, 26, Panel, 6);
                      a.Text(40, 89, "Best performance", 10, Muted);
                      a.Glyph(218, 97, "\uE73E", 10, Green);
                  }),
            });

        private static HelpPage Animations() => new(L("الحركات", "Animations"),
            L("سرعة فتح قائمة ابدأ.", "How fast the Start menu opens."),
            new[]
            {
                I("سرعة فتح قائمة ابدأ", "How fast the Start menu opens",
                  "قائمة ابدأ حقت Wibn تفتح بحركة تطلع فيها شوي شوي من تحت. تختار كم تاخذ، وتتسكّر بأسرع من كذا شوي. 0 = تطلع على طول بدون حركة. \"رجّع الافتراضي\" يرجّعها مثل أول.",
                  "Wibn's Start menu opens by sliding up a little as it fades in. Pick how long it takes; closing is a bit quicker. 0 = it shows at once with no animation. \"Restore defaults\" puts it back as it was.",
                  "القائمة تفتح بالسرعة اللي تريّحك.",
                  "The menu opens at the pace you like.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(60, 30, 140, 90, Panel, 12, 0xE8);
                      a.Rect(80, 44, 100, 62, Panel, 10, 0x60);
                      a.Center(130, 75, "0.17s", 13, Ink, true);
                  }),
            });

        private static HelpPage DiscordHelp() => new(L("إضافات ديسكورد", "Discord add-ons"),
            L("إضافات لبرنامج ديسكورد على الكمبيوتر، كل وحدة بضغطة زر.", "Add-ons for the Discord desktop app, each one a single click."),
            new[]
            {
                I("إيموجي آيفون", "Apple emojis",
                  "اضغط \"أضف\" وديسكورد يتسكّر ويفتح من جديد، وكل الإيموجي فيه تصير إيموجي الآيفون: في الرسايل وإنت تكتب، والرياكشن، وقائمة الإيموجي (حتى مع لون البشرة)، والحالات والبروفايلات. اضغط \"شيل\" ويرجع ديسكورد مثل ما كان. الإضافة شغالة على ديسكورد العادي وPTB وCanary، وتبقى بعد تحديثات ديسكورد. لو كنت مركّب Vencord من قبل، إعداداته وإضافاته تبقى مثل ما هي، ولما تشيل الإضافة يرجع لك Vencord حقك.",
                  "Press \"Add\" and Discord closes and opens again with every emoji turned into Apple's: in messages and while you type, reactions, the emoji picker (skin tones too), statuses and profiles. Press \"Remove\" and Discord is back as it was. It works on Discord, PTB and Canary, and stays after Discord updates. If you already had Vencord, its settings and plugins stay as they are, and removing the add-on gives you your Vencord back.",
                  "إيموجي الآيفون أوضح وأحلى، وتشوف الإيموجي مثل ما يشوفها أصحابك على الجوال.",
                  "Apple's emojis are clearer and nicer, and you see emojis just like your friends see them on their phones.",
                  a =>
                  {
                      a.Window(20, 14, 220, 122, "Discord");
                      a.Rect(34, 44, 120, 22, Panel, 8);
                      a.Rect(34, 74, 90, 22, Panel, 8);
                      a.Center(58, 112, "\U0001F600", 22);
                      a.Arrow(80, 112, 128, 112, Ink);
                      a.Rect(140, 98, 34, 28, Blue, 8, 0x50, Blue, 2);
                      a.Center(157, 112, "\U0001F600", 22);
                      a.Rect(184, 102, 44, 20, Blue, 6);
                      a.Center(206, 112, L("أضف", "Add"), 10, Ink, true);
                  }),
                I("لون ديسكورد، رفع الصوت، منع التتبّع", "Discord color, volume booster, block tracking",
                  "\"لون ديسكورد\" يلوّن ديسكورد كله باللون اللي تختاره من زر \"اللون\" (يطلع بعد ما تضيفها). \"رفع الصوت\" يخلي شريط صوت أي شخص أو ستريم يوصل لضعف الحد العادي: كليك يمين على الشخص في الكول وارفع صوته. \"منع التتبّع\" يوقف تتبّع ديسكورد لاستخدامك وتقارير الأعطال اللي يرسلها عنك. كل وحدة تنضاف وتنشال لحالها.",
                  "\"Discord color\" colors all of Discord with the color you pick with the \"Color\" button (it shows once it's added). \"Volume booster\" lets anyone's or any stream's volume slider go up to twice the usual limit: right-click the person in the call and turn them up. \"Block tracking\" stops Discord tracking how you use it and the crash reports it sends about you. Each one is added and removed on its own.",
                  "ديسكورد على ذوقك، وأصوات أصحابك الواطية تسمعها زين، وخصوصية أكثر.",
                  "Discord to your taste, quiet friends you can hear well, and more privacy.",
                  a =>
                  {
                      a.Window(20, 14, 220, 122, "Discord", Purple);
                      a.Slider(40, 60, 180, 0.85, Blue);
                      a.Glyph(130, 100, "", 24, Ink);
                  }),
                I("دايم آخر نسخة", "Always the latest version",
                  "قبل ما تنضاف أي إضافة، Wibn يتأكد إن Vencord اللي عندك آخر نسخة، ولو فيه أحدث ينزّلها أول وبعدين يضيف. وبعد ما يشتغل Wibn بشوي يسوي نفس الشي لحاله، وديسكورد ياخذ النسخة الجديدة أول ما ينفتح.",
                  "Before any add-on goes in, Wibn checks that your Vencord is the latest version, and if there's a newer one it downloads it first, then adds it. A little after Wibn starts it does the same by itself, and Discord takes the new version the next time it opens.",
                  "تحديثات ديسكورد ما تخرّب الإضافات، وما تحتاج تسوي شي.",
                  "Discord's updates don't break the add-ons, and you don't have to do a thing.",
                  a =>
                  {
                      a.Glyph(80, 70, "", 40, Blue);
                      a.Arrow(110, 70, 160, 70, Ink);
                      a.Glyph(190, 70, "", 36, Green);
                  }),
                I("خفّف رام ديسكورد", "Lighter Discord memory",
                  "ديسكورد يمسك تقريبًا قيقا رام، وأغلبها أشياء استخدمها مرة وما يحتاجها الحين. لما يكون مو قدامك دقيقة، Wibn كل دقيقتين يرجّع لويندوز الرام اللي ما يستخدمها، واللي يحتاجه يرجع له لحاله وإنت تستخدمه. ولما يكون قدامك ما يلمسه أبد، عشان ما يتقطع وإنت تستخدمه.",
                  "Discord holds about a gigabyte of memory, most of it things they used once and don't need now. Once it hasn't been in front for a minute, every two minutes Wibn gives Windows back the memory it isn't using; what it needs comes back by itself as you use it. While it's in front it's never touched, so it never stutters while you use it.",
                  "الرام اللي كانت رايحة على ديسكورد وهو بالخلفية تصير للعبة أو البرامج اللي قدامك.",
                  "The memory Discord held in the background goes to the game or the apps in front of you.",
                  a =>
                  {
                      a.Bar(30, 50, 200, 0.9, Red, 12);
                      a.Arrow(130, 66, 130, 88, Ink);
                      a.Bar(30, 100, 200, 0.3, Green, 12);
                  }),
            });

        private static HelpPage WallpapersHelp() => new(L("الخلفيات", "Wallpapers"),
            L("خلفياتك كلها في مكان واحد، وتبدّل بينها بضغطة.", "All your wallpapers in one place, switched with one key press."),
            new[]
            {
                I("قائمة الخلفيات بنص الشاشة", "The wallpaper list in the middle of the screen",
                  "أضف صور أو مقاطع (أو مجلد كامل، أو اسحبها على الصفحة). اضغط الاختصار (Ctrl + Alt + W، وتقدر تغيّره) وتطلع خلفياتك بنص الشاشة مثل لينكس: الخلفية المختارة كبيرة بالنص، واللي حولها أصغر وأغمق. تنقّل بالأسهم أو عجلة الماوس، Home و End للأول والأخير، واضغط Enter (أو كليك على اللي بالنص) وتصير خلفيتك، وEsc أو كليك برّا يسكّرها. وفي الصفحة: كليك على أي خلفية يطبّقها، ووقف عليها بالماوس عشان تقدّمها أو تأخرها أو تشيلها من القائمة (الملف نفسه يبقى).",
                  "Add pictures or videos (or a whole folder, or drag them onto the page). Press the shortcut (Ctrl + Alt + W; you can change it) and your wallpapers come up in the middle of the screen, Linux style: the chosen one big in the middle, the ones around it smaller and darker. Move with the arrows or the mouse wheel, Home and End for the first and last, and press Enter (or click the middle one) to set it; Esc or a click outside closes it. On the page: click any wallpaper to set it, and hover it to move it earlier or later or take it off the list (the file itself stays).",
                  "تغيّر جو جهازك بثانية بدون ما تدوّر في المجلدات وإعدادات ويندوز.",
                  "Change your PC's mood in a second, without digging through folders and Windows settings.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(0, 0, W, H, Back, 0, 0x90);
                      a.Rect(14, 48, 56, 32, Purple, 6, 0x70);
                      a.Rect(W - 70, 48, 56, 32, Orange, 6, 0x70);
                      a.Rect(80, 36, 112, 60, Blue, 9, 0xFF, Blue, 3);
                      a.Keys(96, 108, "←", "→", "Enter");
                  }),
                I("حركة التبديل والخلفيات المتحركة", "The transition and animated wallpapers",
                  "الخلفية الجديدة تدخل بحركة تختارها: دائرة تكبر من النص، أو معيّن يكبر، أو تلاشي، أو مسح ناعم، أو موجة، أو انزلاق، أو ستارة، أو مربعات، أو حركة عشوائية كل مرة، أو بدون. والمقاطع (MP4، WebM، MOV…) تصير خلفية متحركة تحت أيقونات سطح المكتب، صوتها مكتوم وتعيد لحالها، ولما تكبّر نافذة على الشاشة الرئيسية أو يكون شي بملء الشاشة تصير صورة ثابتة (آخر إطار منها) وتتسكّر عشان ترجع الرام والمعالج مثل الخلفية العادية، وتكمل من نفس اللحظة لما تصغّر النافذة (تقدر تطفي هالشي). كرت الشاشة يشغّلها، وتختار كم إطار بالثانية: توفير (15) أو عادي (30) أو ناعم (60). ويندوز ياخذ صورة منها كخلفيته، فلو سكّرت Wibn يبقى سطح المكتب بنفس الشكل، ولما يشتغل Wibn ترجع تتحرك.",
                  "The new wallpaper comes in with the animation you pick: a circle growing from the middle, a growing diamond, a fade, a soft wipe, a wave, a slide, blinds, tiles, a random one each time, or none. Videos (MP4, WebM, MOV…) become an animated wallpaper under the desktop icons, muted and looping, and when a window is maximized on the main screen or something is full screen they turn into a still picture (their last frame) and close, so memory and processor use go back to a normal wallpaper's; they carry on from the same moment when you restore the window (you can turn this off). The graphics card plays them, and you pick how many frames a second: Saver (15), Normal (30) or Smooth (60). Windows gets a frame of it as its own wallpaper, so if you close Wibn the desktop still looks the same, and it moves again when Wibn starts.",
                  "سطح مكتب حي وأنيق، بدون برنامج خلفيات ثاني يشتغل بالخلفية.",
                  "A lively, elegant desktop, without another wallpaper app running in the background.",
                  a =>
                  {
                      a.Screen();
                      a.Dot(130, 66, 90, Purple, 0xD0);
                      a.Dot(130, 66, 50, Orange, 0xD0);
                      a.Glyph(130, 66, "\uE768", 20, Ink);
                  }),
            });

        private static HelpPage General() => new(L("الإعدادات العامة", "General settings"),
            L("إعدادات البرنامج نفسه.", "Settings for the app itself."),
            new[]
            {
                I("إغلاق Wibn", "Closing Wibn",
                  "تبي تقفل Wibn كامل؟ اضغط X فوق النافذة، أو كلك يمين على أيقونته جنب الساعة واختر \"إغلاق Wibn\". لما تضغط X فوق النافذة يسألك: \"سكّر Wibn\" يقفله وكل شي غيّره يرجع مثل ويندوز العادي، و\"خلّه شغال بالخلفية\" يخفي النافذة بس وميزاته تبقى شغالة (ترجع له بكليك على أيقونته جنب الساعة). لو اخترت \"لا تسألني مرة ثانية\" يتذكر اختيارك، وتغيّره من هنا في \"زر الإغلاق (X)\".",
                  "Want to close Wibn completely? Press X at the top of the window, or right-click its icon next to the clock and pick \"Close Wibn\". Pressing X on the window asks you: \"Close Wibn\" closes it and everything it changed goes back to normal Windows; \"Keep it running in the background\" only hides the window and its features keep working (click its icon next to the clock to get back). Tick \"Don't ask me again\" and it remembers; change it here in \"The close button (X)\".",
                  "تعرف دايم كيف تقفل البرنامج، وما يظل شغال وأنت ما تدري.",
                  "You always know how to close the app, and it never keeps running without you knowing.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(70, 26, 120, 80, Panel, 10, 0xE0);
                      a.Rect(84, 44, 92, 22, Panel, 6, 0x90);
                      a.Rect(84, 74, 92, 22, Panel, 6, 0x90);
                      a.Rect(172, 30, 14, 14, Muted, 4, 0xC0);
                  }),
                I("حفظ الإعدادات في ملف", "Settings in a file",
                  "\"احفظ في ملف\" يحط كل إعدادات Wibn في ملف صغير (.wibn): الاختصارات والخلفيات وقائمة ابدأ وغيرها. و\"جيب من ملف\" يرجّعها منه، على نفس الجهاز أو جهاز ثاني: Wibn يعيد التشغيل وتصير إعداداته مثل اللي في الملف، وإعداداتك اللي كانت قبل تنحفظ احتياط في settings-backup.wibn داخل مجلد Wibn. الملف فيه الإعدادات بس: ما فيه برامجك (البرامج المثبتة في قائمة ابدأ) لأنها ممكن ما تكون عند غيرك، ولا فيه تسجيل دخولك لتحميل المقاطع، فتقدر تشاركه.",
                  "\"Save to a file\" puts all of Wibn's settings in one small file (.wibn): shortcuts, wallpapers, the Start menu and more. \"Load from a file\" brings them back, on the same PC or another one: Wibn restarts with the file's settings, and the ones you had are kept first in settings-backup.wibn in Wibn's folder. The file holds settings only: not your programs (apps pinned to the Start menu), since others may not have them, nor your sign-in for downloading videos, so it's safe to share.",
                  "تنقل Wibn بشكله كامل لجهاز جديد، أو ترجع لإعداداتك لو غيّرت شي وما عجبك.",
                  "Move Wibn just as you set it up to a new PC, or go back to your settings after a change you didn't like.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(70, 30, 120, 76, Panel, 10, 0xE0);
                      a.Rect(84, 46, 60, 8, Ink, 3, 0xC0);
                      a.Rect(84, 62, 90, 6, Muted, 3, 0x90);
                      a.Rect(84, 76, 80, 6, Muted, 3, 0x90);
                      a.Rect(150, 88, 30, 12, Blue, 4);
                  }),
                I("إعادة تعيين الإعدادات", "Reset settings",
                  "\"إعادة تعيين\" يرجّع كل خيارات Wibn مثل أول ما ثبّته: قائمة ابدأ والحركات والألوان وغيرها، وWibn يعيد التشغيل. لون التحديد ومؤشر الماوس يرجعون مثل ما كانوا في ويندوز. اللي يبقى: قوائمك (الاختصارات، الخلفيات، البرامج المثبّتة، المفضلة، الملفات المقفلة) واللغة والميزات اللي مشغّلها. وقبلها إعداداتك الحالية تنحفظ في settings-backup.wibn داخل مجلد Wibn، ولو ندمت ترجعها من \"جيب من ملف\".",
                  "\"Reset\" puts all of Wibn's options back the way they were when you installed it: the Start menu, animations, colors and the rest, and Wibn restarts. The selection color and the mouse pointer go back to how Windows had them. What stays: your lists (shortcuts, wallpapers, pinned apps, favorites, locked files), the language and the features you have on. Your current settings are saved first in settings-backup.wibn in Wibn's folder; if you change your mind, bring them back with \"Load from a file\".",
                  "لو خرّبت شكل Wibn بتجارب كثيرة، ترجع للبداية بضغطة وبدون ما تخسر قوائمك.",
                  "If lots of tweaking messed up how Wibn looks, start over in one click without losing your lists.",
                  a =>
                  {
                      a.Screen();
                      a.Glyph(120, 66, "", 40, Blue);
                  }),
                I("خيار التثبيت في قائمة النافذة", "Pin option in the window menu",
                  "شغّل \"خيار التثبيت في قائمة النافذة\" من الإعدادات العامة، وبعدها كليك يمين على شريط عنوان أي نافذة (أو Alt+Space) تطلع قائمتها اللي فيها التصغير والتكبير والإغلاق، وفيها خيار جديد قبل الإغلاق: \"Pin on top\" مع أيقونة دبوس. تختاره وتصير النافذة فوق كل النوافذ حتى لو ضغطت على غيرها، ويطلع جنبه علامة صح. تختاره مرة ثانية وترجع النافذة عادية. يطلع الخيار في النافذة من أول ما تصير قدامك. بعض البرامج اللي تسوي قائمة شريط العنوان بنفسها (مثل كروم) ما يطلع فيها، ونوافذ البرامج اللي تشتغل كمسؤول ما يقدر Wibn يثبّتها. لو طفيت الخيار أو سكّرت Wibn ينشال من القوائم. ونافذة Wibn نفسها ما تبقى فوق النوافذ إلا إذا ثبّتها من قائمتها.",
                  "Turn on \"Pin option in the window menu\" on the General page; then right-click any window's title bar (or press Alt+Space) and its menu, the one with minimize, maximize and close, has a new item before Close: \"Pin on top\" with a pin icon. Pick it and the window stays above all the others, even when you click another one, with a check mark beside the item. Pick it again and the window is normal again. The item shows in a window once it has been in front. Some apps that draw their own title-bar menu (like Chrome) don't show it, and windows of apps run as admin can't be pinned by Wibn. Turn the option off or close Wibn and the item goes from the menus. Wibn's own window never stays above the others unless you pin it from its menu.",
                  "تخلي فيديو أو ملاحظة أو حاسبة دايم قدامك وأنت تشتغل على شي ثاني.",
                  "Keep a video, a note or a calculator always in front while you work on something else.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(40, 24, 180, 92, Panel, 10, 0xE0);
                      a.Rect(160, 30, 12, 8, Blue, 3);
                      a.Rect(178, 30, 36, 8, Muted, 3, 0x90);
                      a.Rect(52, 50, 120, 8, Ink, 3, 0xC0);
                      a.Rect(52, 66, 90, 6, Muted, 3, 0x90);
                  }),
                I("تحويل التاريخ هجري وميلادي", "Hijri / Gregorian date conversion",
                  "حدد أي تاريخ بأي برنامج (المتصفح، الوورد، المفكرة…) أو بس حط الماوس عليه، واضغط الاختصار (Ctrl + Alt + H من البداية، وتغيّره من الإعدادات العامة). يطلع تحت الماوس مربع صغير فيه التاريخ بالتقويم الثاني مع اسم اليوم. لو رقمين (مثل 15/9) معناته اليوم والشهر من السنة الحالية، ويطلع لك التحويلين: من هجري لميلادي ومن ميلادي لهجري. لو ثلاثة أرقام (مثل 15/9/1447 أو 2026/03/05) السنة تحدد التقويم: سنة مثل 1447 هجري، وسنة مثل 2026 ميلادي، ولو كتبت بعده هـ أو م يمشي عليها. اضغط على النتيجة وتنسخ بنفس شكل التاريخ. يتسكر المربع بـ Esc أو بضغطة برا. الهجري على تقويم أم القرى. بعض البرامج ما تسمح بقراية الكتابة اللي فيها، وفيها يقول لك ما لقى تاريخ، وكذلك البرامج اللي تشتغل كمسؤول. تطفيه بزر X جنب الاختصار.",
                  "Select any date in any app (the browser, Word, Notepad…) or just put the mouse on it, and press the shortcut (Ctrl + Alt + H at first; change it on the General page). A small box under the mouse shows the date in the other calendar, with the weekday. Two numbers (like 15/9) are the day and month of this year, and you get both ways: Hijri to Gregorian and Gregorian to Hijri. Three numbers (like 15/9/1447 or 2026/03/05): the year tells the calendar, a year like 1447 is Hijri and one like 2026 is Gregorian, and هـ / AH or م / AD after it decides. Click the result to copy it in the same form as the date. Esc or a click outside closes the box. Hijri dates use the Umm al-Qura calendar. Some apps don't let their text be read and you're told no date was found, the same for apps run as admin. Turn it off with the X beside the shortcut.",
                  "تعرف موعد هجري كم يوافق بالميلادي (أو العكس) بدون ما تفتح موقع أو تطبيق.",
                  "Find what a Hijri date is in Gregorian (or the other way) without opening a site or an app.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(60, 30, 140, 40, Panel, 10, 0xE0);
                      a.Rect(72, 40, 70, 6, Muted, 3, 0x90);
                      a.Rect(72, 52, 110, 8, Ink, 3, 0xC0);
                      a.Rect(110, 78, 90, 44, Panel, 6, 0xC0);
                      a.Rect(118, 86, 60, 6, Muted, 3, 0x90);
                      a.Rect(118, 98, 50, 6, Muted, 3, 0x90);
                  }),
                I("المفضلة والإخفاء في القائمة", "Favorites and hiding in the menu",
                  "اضغط كليك يمين على أي صفحة في القائمة الجانبية، أو على أي خيار داخل الصفحات: \"إضافة للمفضلة\" يحط له اختصار فوق في القائمة الجانبية تحت \"خيارات مفضلة\" ويبقى بمكانه الأصلي بعد (الخيار يفتح صفحته ويوريك مكانه)، و\"إخفاء\" يشيله. ترجّع المخفية من كليك يمين ← \"الخيارات المخفية\". واضغط على اسم أي تصنيف (أو السهم جنبه) عشان تطوي صفحاته أو تفتحها.",
                  "Right-click any page in the side menu, or any option inside a page: \"Add to favorites\" puts a shortcut to it at the top of the side menu under \"Favorites\", and it stays in its own place too (an option opens its page and shows where it is), and \"Hide\" takes it away. Bring hidden ones back with right-click → \"Hidden\". Click a group's name (or the arrow by it) to fold or open its pages.",
                  "اللي تستخدمه كثير يكون أول شي، واللي ما تحتاجه ما يزحم القائمة.",
                  "What you use most comes first, and what you don't need stays out of the way.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(60, 22, 90, 92, Panel, 8, 0xE0);
                      a.Rect(70, 32, 40, 5, Muted, 2, 0x90);
                      a.Rect(70, 44, 66, 8, Blue, 3);
                      a.Rect(70, 60, 40, 5, Muted, 2, 0x90);
                      a.Rect(70, 72, 66, 8, Ink, 3, 0xA0);
                      a.Rect(70, 88, 66, 8, Ink, 3, 0xA0);
                      a.Rect(130, 70, 70, 34, Panel, 6, 0xF0);
                      a.Rect(138, 78, 50, 6, Ink, 3, 0xC0);
                      a.Rect(138, 92, 40, 6, Ink, 3, 0xC0);
                  }),
                I("ادعم Wibn", "Support Wibn",
                  "Wibn مجاني. في الإعدادات العامة ← ادعم Wibn، زر \"Buy me a coffee\" يفتح صفحة PayPal في المتصفح، وتقدر تتبرع بالمبلغ اللي تبيه. ما يحتاج حساب في Wibn، وما ينرسل أي شي من جهازك.",
                  "Wibn is free. On the General page → Support Wibn, the \"Buy me a coffee\" button opens a PayPal page in your browser where you can give any amount. No Wibn account is needed, and nothing is sent from your PC.",
                  "تساعد Wibn يكمل ويتطور.",
                  "You help Wibn keep going and get better.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(60, 30, 140, 76, Panel, 10, 0xE0);
                      a.Rect(74, 44, 80, 8, Ink, 3, 0xC0);
                      a.Rect(74, 58, 100, 6, Ink, 3, 0x80);
                      a.Rect(74, 78, 60, 18, Blue, 5);
                  }),
                I("صندوق الاقتراحات والشكاوى", "Suggestions and complaints box",
                  "في الإعدادات العامة ← صندوق الاقتراحات، اختر النوع (اقتراح، شكوى، أو مشكلة في البرنامج)، اكتب رسالتك واضغط \"أرسل\". توصل للمطوّر بس، وما ينرسل معها اسمك ولا اسم جهازك ولا أي ملف: بس رقم نسخة Wibn واللغة. رسالة وحدة كل دقيقة. Wibn ما فيه أي كلمة سر أو رابط سري: الرسالة تروح لوسيط عند المطوّر هو اللي يوصلها، ويمنع السبام، والروابط اللي فيها ما تنضغط.",
                  "On the General page → Suggestion box, pick the kind (suggestion, complaint or bug in the app), write your message and press \"Send\". Only the developer gets it, and your name, your PC's name and no files go with it: just Wibn's version and the language. One message a minute. Wibn holds no password or secret link: the message goes to a relay of the developer's that passes it on, stops spam, and makes links in it unclickable.",
                  "صوتك يوصل للمطوّر مباشرة، بدون حساب وبدون ما تكشف نفسك.",
                  "Your voice reaches the developer directly, with no account and without giving yourself away.",
                  a =>
                  {
                      a.Screen();
                      a.Rect(50, 26, 160, 90, Panel, 10, 0xE0);
                      a.Rect(62, 38, 60, 14, Line, 4);
                      a.Rect(62, 58, 136, 30, Ink, 4, 0x30);
                      a.Rect(62, 94, 44, 16, Blue, 5);
                  }),
                I("يشتغل مع ويندوز", "Starts with Windows",
                  "البرنامج يشتغل لحاله جنب الساعة أول ما يقلع الجهاز، وإغلاق النافذة يخليه يشتغل في الخلفية.",
                  "The app starts by the clock as soon as the PC starts, and closing the window keeps it running in the background.",
                  "كل الميزات جاهزة دايمًا بدون ما تتذكر تفتحه.",
                  "Every feature is always ready without remembering to open it.",
                  a =>
                  {
                      a.Screen();
                      a.Taskbar(Apps[..4], 0, x0: 60, size: 14);
                      a.Rect(196, H - 21, 18, 18, Blue, 4);
                      a.Arrow(205, 90, 205, H - 28, Ink);
                      a.Glyph(205, 70, "", 24, Green);
                  }),
                I("المزايا والتحديثات", "Features and updates",
                  "تشغّل أو تطفي أي ميزة كاملة، واللي تطفيها تختفي من القائمة وما تشتغل في الخلفية. والتحديثات تنزل من هنا.",
                  "Turn whole features on or off; the ones you turn off disappear from the menu and do nothing in the background. Updates come from here too.",
                  "البرنامج يصير خفيف وفيه بس اللي تستخدمه.",
                  "The app stays light, with only what you use.",
                  a =>
                  {
                      string[] names = { L("سطح المكتب", "Desktop"), L("التنظيف", "Cleanup"), L("تحميل المقاطع", "Downloads"), L("الخلفيات", "Wallpapers") };
                      bool[] on = { true, true, false, true };
                      for (int i = 0; i < 4; i++)
                      {
                          a.Text(18, 14 + i * 30, names[i], 11, Ink);
                          a.Switch(150, 16 + i * 30, on[i]);
                      }
                      a.Glyph(220, 70, "", 28, Blue);
                  }),
            });
    }
}
