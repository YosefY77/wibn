using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace WinPlus
{
    // ==== Device use: CPU, RAM, GPU, disk ==========================================================================

    /// <summary>How much of the processor, memory and graphics card is in use, and how full the system disk is. Every second.</summary>
    internal sealed class UsageWidget : WidgetWindow
    {
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<(TextBlock value, Rectangle fill, FrameworkElement track)> _rows = new();
        private readonly UsageReader _reader = new();

        public UsageWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _tick.Tick += (_, _) => Refresh();
            _tick.Start();
        }

        protected override FrameworkElement Build(int w, int h)
        {
            _rows.Clear();
            double margin = w <= 2 ? 10 : 14, below = h <= 2 ? 3 : 7;
            // Four rows (a line of text and its bar) must fit the widget's height: a smaller widget gets smaller text.
            double room = Dip(w, h).Height - 2 * margin;
            double font = Math.Max(8, Math.Min(FontFor(w, h, 11), (room / 4 - 2 - below) / 1.7));
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(margin) };
            foreach (var name in new[] { Lang.T("المعالج"), Lang.T("الرام"), Lang.T("كرت الشاشة"), Lang.T("القرص") })
            {
                var label = new TextBlock { Text = name, Foreground = TextSoft, FontSize = font, TextTrimming = TextTrimming.CharacterEllipsis };
                var value = new TextBlock { Foreground = TextMain, FontSize = font, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 0, 0, 0) };
                // The name and the number side by side, each in its own column: the number keeps its width, the name gets the rest.
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition());
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(value, 1);
                top.Children.Add(label);
                top.Children.Add(value);
                var track = new Grid { Height = Math.Max(3, font * 0.32), Margin = new Thickness(0, 2, 0, below) };
                track.Children.Add(new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), RadiusX = 2, RadiusY = 2 });
                var fill = new Rectangle { Fill = Accent, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                track.Children.Add(fill);
                stack.Children.Add(top);
                stack.Children.Add(track);
                _rows.Add((value, fill, track));
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Refresh));   // once the bars have their width
            return stack;
        }

        private void Refresh()
        {
            if (_rows.Count < 4) return;
            Show(0, _reader.Cpu());
            Show(1, UsageReader.Ram());
            Show(2, _reader.Gpu());
            Show(3, UsageReader.Disk(out string free));
            _rows[3].value.Text = free;
        }

        private void Show(int i, double percent)
        {
            var (value, fill, track) = _rows[i];
            percent = Math.Clamp(percent, 0, 100);
            value.Text = $"{percent:0}%";
            fill.Width = track.ActualWidth * percent / 100;
            fill.Fill = percent >= 90 ? Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A))) : percent >= 70 ? Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40))) : Accent;
        }

        protected override void OnClosedWidget()
        {
            _tick.Stop();
            _reader.Dispose();
        }
    }

    /// <summary>
    /// Reads the processor's, memory's and graphics card's use and the system disk's free space (for the usage
    /// widget and the usage taskbar). The processor's is measured between two reads.
    /// </summary>
    internal sealed class UsageReader : IDisposable
    {
        private long _idle, _kernel, _user;
        private IntPtr _gpuQuery, _gpuCounter;

        public UsageReader() => OpenGpu();

        public void Dispose()
        {
            if (_gpuQuery != IntPtr.Zero) PdhCloseQuery(_gpuQuery);
            _gpuQuery = IntPtr.Zero;
        }

        public double Cpu()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long di = idle - _idle, dk = kernel - _kernel, du = user - _user;
            _idle = idle; _kernel = kernel; _user = user;
            long total = dk + du;   // kernel time includes idle time
            return total <= 0 ? 0 : (total - di) * 100.0 / total;
        }

        public static double Ram()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? m.dwMemoryLoad : 0;
        }

        /// <summary>The system disk: how full (for the bar), and how much is free (written).</summary>
        public static double Disk(out string free)
        {
            free = "";
            try
            {
                var drive = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                double gb = drive.AvailableFreeSpace / 1073741824.0;
                free = Lang.F("{0} جيجا باقي", gb >= 100 ? gb.ToString("0") : gb.ToString("0.0"));
                return 100 - drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            }
            catch { return 0; }
        }

        // The graphics card's use: Windows' own counters (as Task Manager), the 3D engines of all apps added up.
        private void OpenGpu()
        {
            try
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _gpuQuery) != 0) { _gpuQuery = IntPtr.Zero; return; }
                if (PdhAddEnglishCounter(_gpuQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _gpuCounter) != 0) _gpuCounter = IntPtr.Zero;
                PdhCollectQueryData(_gpuQuery);
            }
            catch { _gpuQuery = IntPtr.Zero; }
        }

        public double Gpu()
        {
            if (_gpuQuery == IntPtr.Zero || _gpuCounter == IntPtr.Zero) return 0;
            try
            {
                if (PdhCollectQueryData(_gpuQuery) != 0) return 0;
                uint size = 0, count = 0;
                PdhGetFormattedCounterArray(_gpuCounter, 0x00000200 /* PDH_FMT_DOUBLE */, ref size, ref count, IntPtr.Zero);
                if (size == 0) return 0;
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArray(_gpuCounter, 0x00000200, ref size, ref count, buffer) != 0) return 0;
                    double sum = 0;
                    int item = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
                    for (int i = 0; i < count; i++)
                        sum += Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>(buffer + i * item).value;
                    return sum;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            catch { return 0; }
        }


        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE { public IntPtr name; public uint status; public double value; }

        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);
        [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    }

    // ==== Adhkar =============================================================================================

    /// <summary>A dhikr with where it's from; a click shows another, at random.</summary>
    internal sealed class AzkarWidget : WidgetWindow
    {
        internal static readonly (string text, string source)[] Azkar =
        {
            ("سبحان الله وبحمده، سبحان الله العظيم", "متفق عليه"),
            ("لا حول ولا قوة إلا بالله", "متفق عليه"),
            ("سبحان الله، والحمد لله، ولا إله إلا الله، والله أكبر", "رواه مسلم"),
            ("لا إله إلا الله وحده لا شريك له، له الملك وله الحمد، وهو على كل شيء قدير", "متفق عليه"),
            ("سبحان الله وبحمده، عدد خلقه، ورضا نفسه، وزنة عرشه، ومداد كلماته", "رواه مسلم"),
            ("أستغفر الله وأتوب إليه", "رواه البخاري"),
            ("اللهم صلِّ على محمد وعلى آل محمد، كما صليت على إبراهيم وعلى آل إبراهيم، إنك حميد مجيد", "رواه البخاري"),
            ("رضيت بالله ربًّا، وبالإسلام دينًا، وبمحمد ﷺ نبيًّا", "رواه أبو داود والترمذي"),
            ("اللهم إنك عفوٌّ تحب العفو فاعفُ عني", "رواه الترمذي"),
            ("يا مقلب القلوب ثبت قلبي على دينك", "رواه الترمذي"),
            ("لا إله إلا أنت سبحانك إني كنت من الظالمين", "سورة الأنبياء: 87"),
            ("ربنا آتنا في الدنيا حسنة وفي الآخرة حسنة وقنا عذاب النار", "سورة البقرة: 201"),
            ("اللهم أعنّي على ذكرك وشكرك وحسن عبادتك", "رواه أبو داود والنسائي"),
            ("سبحان الله العظيم وبحمده", "رواه الترمذي"),
            ("اللهم إني أسألك العفو والعافية في الدنيا والآخرة", "رواه أبو داود وابن ماجه"),
            ("أعوذ بكلمات الله التامات من شر ما خلق", "رواه مسلم"),
            ("بسم الله الذي لا يضر مع اسمه شيء في الأرض ولا في السماء وهو السميع العليم", "رواه أبو داود والترمذي"),
            ("حسبنا الله ونعم الوكيل", "سورة آل عمران: 173"),
        };

        private static readonly Random Pick = new();
        private int _index;

        public AzkarWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _index = int.TryParse(d.Get("index"), out int i) && i >= 0 && i < Azkar.Length ? i : Pick.Next(Azkar.Length);
        }

        protected override FrameworkElement Build(int w, int h)
        {
            var (text, source) = Azkar[_index];
            var size = Dip(w, h);
            double margin = w <= 2 ? 10 : 16, sourceFont = FontFor(w, h, 10);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(margin), FlowDirection = FlowDirection.RightToLeft };
            // The dhikr gets what's left of the widget's real height after the source under it (it shrinks to fit that).
            double textRoom = Math.Max(20, size.Height - 2 * margin - sourceFont * 1.4 - 6);
            var viewbox = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = textRoom, MaxWidth = Math.Max(20, size.Width - 2 * margin) };
            viewbox.Child = new TextBlock
            {
                Text = text, Foreground = TextMain, FontSize = FontFor(w, h, 15), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeight = FontWeights.SemiBold,
                MaxWidth = Math.Max(20, size.Width - 2 * margin),
            };
            stack.Children.Add(viewbox);
            stack.Children.Add(new TextBlock
            {
                Text = source, Foreground = TextSoft, FontSize = sourceFont, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(20, size.Width - 2 * margin),
            });
            var area = new Border { Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand };
            area.MouseLeftButtonUp += (_, _) =>
            {
                if (IsDragging) return;
                int next;
                do next = Pick.Next(Azkar.Length); while (next == _index && Azkar.Length > 1);
                _index = next;
                Data.Set("index", _index.ToString());
                Changed();
            };
            return area;
        }
    }

    // ==== A picture or GIF =========================================================================================

    /// <summary>A picture or an animated GIF from your PC. Right-click: another one, fill the widget or show it whole.</summary>
    internal sealed class PictureWidget : WidgetWindow
    {
        private readonly DispatcherTimer _frameTimer = new();
        private List<(BitmapSource frame, TimeSpan delay)> _frames = new();
        private int _frame;
        private Image? _image;
        private string _loaded = "";

        public PictureWidget(WidgetData d, WidgetGrid g) : base(d, g)
        {
            _frameTimer.Tick += (_, _) => NextFrame();
        }

        private bool Fill => Data.Get("fit", "fill") == "fill";

        protected override FrameworkElement Build(int w, int h)
        {
            string path = Data.Get("path");
            if (path.Length == 0 || !File.Exists(path))
            {
                var empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
                empty.Children.Add(new TextBlock { Text = "\uEB9F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26, Foreground = TextSoft, HorizontalAlignment = HorizontalAlignment.Center });
                empty.Children.Add(new TextBlock { Text = Lang.T("اضغط عشان تختار صورة"), Foreground = TextSoft, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                var area = new Border { Background = Brushes.Transparent, Child = empty };
                area.MouseLeftButtonUp += (_, _) => { if (!IsDragging) Choose(); };
                return area;
            }
            if (path != _loaded) Load(path);
            _image = new Image { Stretch = Fill ? Stretch.UniformToFill : Stretch.Uniform, Source = _frames.Count > 0 ? _frames[_frame].frame : null };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            // Rounded like the card.
            var holder = new Border { CornerRadius = new CornerRadius(15), ClipToBounds = true, Child = _image };
            holder.Loaded += (_, _) => holder.Clip = new RectangleGeometry(new Rect(0, 0, holder.ActualWidth, holder.ActualHeight), 15, 15);
            holder.SizeChanged += (_, _) => holder.Clip = new RectangleGeometry(new Rect(0, 0, holder.ActualWidth, holder.ActualHeight), 15, 15);
            return holder;
        }

        private void Load(string path)
        {
            _frameTimer.Stop();
            _frames = new();
            _frame = 0;
            _loaded = path;
            try
            {
                if (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) { using var file = File.OpenRead(path); _frames = GifFrames(file, 640); }
                if (_frames.Count == 0)
                {
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.UriSource = new Uri(path);
                    img.CacheOption = BitmapCacheOption.OnLoad;   // the file isn't kept open
                    img.DecodePixelWidth = 1200;
                    img.EndInit();
                    img.Freeze();
                    _frames.Add((img, TimeSpan.Zero));
                }
            }
            catch (Exception ex) { CrashLog.Write("picture widget", ex); }
            if (_frames.Count > 1)
            {
                _frameTimer.Interval = _frames[0].delay;
                _frameTimer.Start();
            }
        }

        private void NextFrame()
        {
            if (_frames.Count < 2 || _image == null) return;
            _frame = (_frame + 1) % _frames.Count;
            _image.Source = _frames[_frame].frame;
            _frameTimer.Interval = _frames[_frame].delay;   // each frame for as long as the GIF says
        }

        /// <summary>
        /// A GIF's frames, each drawn whole: a GIF frame is often only the part that changed, put at its place
        /// over the one before (and some say to clear their part after them).
        /// </summary>
        /// <remarks>Also used by the island (GIFs in Discord messages): at most <paramref name="maxSide"/> pixels across.</remarks>
        internal static List<(BitmapSource, TimeSpan)> GifFrames(Stream stream, int maxSide)
        {
            var list = new List<(BitmapSource, TimeSpan)>();
            BitmapDecoder decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count < 2) return list;
            int width = decoder.Frames[0].PixelWidth, height = decoder.Frames[0].PixelHeight;
            if (decoder.Metadata is BitmapMetadata meta)
            {
                if (meta.GetQuery("/logscrdesc/Width") is ushort lw) width = lw;
                if (meta.GetQuery("/logscrdesc/Height") is ushort lh) height = lh;
            }
            // Big GIFs drawn smaller (a widget doesn't need more), and not too many frames: all of them
            // together in at most about 48 MB of memory.
            int count = Math.Min(decoder.Frames.Count, 400);
            double scale = Math.Min(1, (double)maxSide / Math.Max(width, height));
            scale = Math.Min(scale, Math.Sqrt(48e6 / (4.0 * width * height * count)));
            scale = Math.Max(scale, 0.05);
            var canvas = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96, 96, PixelFormats.Pbgra32);
            RenderTargetBitmap? previous = null;
            for (int i = 0; i < count; i++)
            {
                var frame = decoder.Frames[i];
                var m = frame.Metadata as BitmapMetadata;
                double left = m?.GetQuery("/imgdesc/Left") is ushort l ? l : 0;
                double top = m?.GetQuery("/imgdesc/Top") is ushort t ? t : 0;
                int delay = m?.GetQuery("/grctlext/Delay") is ushort d ? d : 10;
                int disposal = m?.GetQuery("/grctlext/Disposal") is byte b ? b : 0;
                var rect = new Rect(left * scale, top * scale, frame.PixelWidth * scale, frame.PixelHeight * scale);

                if (disposal == 3) { previous = new RenderTargetBitmap(canvas.PixelWidth, canvas.PixelHeight, 96, 96, PixelFormats.Pbgra32); previous.Render(Draw(canvas, null, default)); }
                var visual = Draw(canvas, frame, rect);
                var next = new RenderTargetBitmap(canvas.PixelWidth, canvas.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                next.Render(visual);
                next.Freeze();
                list.Add((next, TimeSpan.FromMilliseconds(Math.Max(20, delay * 10))));

                // What's under the next frame.
                if (disposal == 2) { var cleared = new RenderTargetBitmap(canvas.PixelWidth, canvas.PixelHeight, 96, 96, PixelFormats.Pbgra32); cleared.Render(DrawCleared(next, rect)); canvas = cleared; }
                else if (disposal == 3 && previous != null) canvas = previous;
                else canvas = next;
            }
            return list;
        }

        private static DrawingVisual Draw(BitmapSource under, BitmapSource? frame, Rect rect)
        {
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.DrawImage(under, new Rect(0, 0, under.PixelWidth, under.PixelHeight));
                if (frame != null) dc.DrawImage(frame, rect);
            }
            return v;
        }

        private static DrawingVisual DrawCleared(BitmapSource under, Rect rect)
        {
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                var whole = new RectangleGeometry(new Rect(0, 0, under.PixelWidth, under.PixelHeight));
                dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, whole, new RectangleGeometry(rect)));
                dc.DrawImage(under, new Rect(0, 0, under.PixelWidth, under.PixelHeight));
                dc.Pop();
            }
            return v;
        }

        private void Choose()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("صور") + "|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp" };
            if (dialog.ShowDialog() != true) return;
            Data.Set("path", dialog.FileName);
            _loaded = "";
            Changed();
        }

        protected override void AddMenuItems(ContextMenu menu)
        {
            menu.Items.Add(Item(Lang.T("غيّر الصورة"), Choose));
            menu.Items.Add(Item(Lang.T("تملأ الويدجت"), () => { Data.Set("fit", "fill"); Changed(); }, check: Fill));
            menu.Items.Add(Item(Lang.T("تبان كاملة"), () => { Data.Set("fit", "whole"); Changed(); }, check: !Fill));
        }

        protected override void OnClosedWidget()
        {
            _frameTimer.Stop();
            _frames = new();
        }
    }

    // ==== Text =============================================================================================

    /// <summary>Your words on the desktop, no frame or background. Double-click to type; right-click for font, size and color.</summary>
    internal sealed class TextWidget : WidgetWindow
    {
        protected override bool Framed => false;

        private static readonly string[] Fonts = { "Segoe UI Variable Display", "Segoe UI", "Sakkal Majalla", "Arabic Typesetting", "Tahoma", "Arial", "Times New Roman", "Consolas" };
        private static readonly (string name, double size)[] Sizes = { ("صغير", 18), ("وسط", 28), ("كبير", 44), ("كبير جدًا", 64) };

        public TextWidget(WidgetData d, WidgetGrid g) : base(d, g) { }

        private string Text => Data.Get("text", Lang.T("دبل كليك واكتب"));
        private string Font => Data.Get("font", Fonts[0]);
        /// <summary>The font: one of Windows' own, or one installed for you only (its folder is kept with its name).</summary>
        private FontFamily FontOf
        {
            get
            {
                string dir = Data.Get("fontdir");
                try { return dir.Length > 0 ? new FontFamily(new Uri(dir.TrimEnd('/') + "/"), "./#" + Font) : new FontFamily(Font); }
                catch { return new FontFamily(Fonts[0]); }
            }
        }
        private string Align => Data.Get("align", "right");   // the same in both languages (it doesn't jump when the language changes)
        private string VAlign => Data.Get("valign", "center");
        private double Size => double.TryParse(Data.Get("size"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double s) ? s : 28;
        private Color ColorOf => (Color)System.Windows.Media.ColorConverter.ConvertFromString(Data.Get("color", "#FFFFFFFF"));

        protected override FrameworkElement Build(int w, int h)
        {
            var text = new TextBlock
            {
                Text = Text, FontFamily = FontOf, FontSize = Size, Foreground = new SolidColorBrush(ColorOf),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8),
                VerticalAlignment = VAlign == "top" ? VerticalAlignment.Top : VAlign == "bottom" ? VerticalAlignment.Bottom : VerticalAlignment.Center,
                FlowDirection = TrExtension.Flow,
            };
            // Right / center / left as you see them, whatever the language (the text's own direction is mirrored).
            bool rtl = TrExtension.Flow == FlowDirection.RightToLeft;
            text.TextAlignment = Align switch
            {
                "center" => TextAlignment.Center,
                "right" => rtl ? TextAlignment.Left : TextAlignment.Right,
                _ => rtl ? TextAlignment.Right : TextAlignment.Left,
            };
            // Readable on any wallpaper: a soft shadow.
            text.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.55, Color = System.Windows.Media.Colors.Black };
            var area = new Border { Background = Brushes.Transparent, Child = text };
            area.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { e.Handled = true; Edit(area, text); } };
            return area;
        }

        private void Edit(Border area, TextBlock shown)
        {
            var box = new TextBox
            {
                Text = Data.Get("text", ""), FontFamily = shown.FontFamily, FontSize = shown.FontSize, Foreground = shown.Foreground,
                Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), BorderThickness = new Thickness(0), CaretBrush = shown.Foreground,
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(4),
                TextAlignment = shown.TextAlignment, FlowDirection = shown.FlowDirection,
            };
            area.Child = box;
            BeginEditing();
            box.Focus();
            box.SelectAll();
            void Done(bool keep)
            {
                if (area.Child != box) return;
                if (keep) Data.Set("text", box.Text);
                EndEditing();
                Changed();
            }
            box.LostKeyboardFocus += (_, _) => Done(true);
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Done(false); }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Done(true); }
            };
        }

        protected override void AddMenuItems(ContextMenu menu)
        {
            var font = Item(Lang.T("الخط…"), () => FontPickerWindow.Open(Font, (name, dir) =>
            {
                Data.Set("font", name);
                Data.Set("fontdir", dir ?? "");
                Changed();
            }));
            var align = new MenuItem { Header = Lang.T("المحاذاة") };
            foreach (var (key, name) in new[] { ("right", "يمين"), ("center", "وسط"), ("left", "يسار") })
            {
                string k = key;
                align.Items.Add(Item(Lang.T(name), () => { Data.Set("align", k); Changed(); }, check: Align == k));
            }
            align.Items.Add(new Separator());
            foreach (var (key, name) in new[] { ("top", "فوق"), ("center", "بالنص"), ("bottom", "تحت") })
            {
                string k = key;
                align.Items.Add(Item(Lang.T(name), () => { Data.Set("valign", k); Changed(); }, check: VAlign == k));
            }
            var size = new MenuItem { Header = Lang.T("حجم الخط") };
            foreach (var (name, value) in Sizes) { double v = value; size.Items.Add(Item(Lang.T(name), () => { Data.Set("size", v.ToString(System.Globalization.CultureInfo.InvariantCulture)); Changed(); }, check: Math.Abs(Size - v) < 0.5)); }
            var color = ColorPickerWindow.WheelItem(Lang.T("اللون"), ColorOf, c => { Data.Set("color", c.ToString()); Changed(); });
            menu.Items.Add(Item(Lang.T("اكتب"), StartEditFromMenu));
            menu.Items.Add(font);
            menu.Items.Add(align);
            menu.Items.Add(size);
            menu.Items.Add(color);
        }

        private void StartEditFromMenu()
        {
            // The text is the content's first border: find it and edit there.
            if (FindArea(this) is Border area && area.Child is TextBlock shown) Edit(area, shown);
        }

        private static Border? FindArea(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is Border b && b.Child is TextBlock) return b;
                if (FindArea(c) is Border found) return found;
            }
            return null;
        }
    }
    /// <summary>
    /// Every font on this PC (Windows' own and those installed for you only), each shown in itself, with a search.
    /// A click uses it right away.
    /// </summary>
    internal sealed class FontPickerWindow : Window
    {
        private sealed record Entry(string Name, string? Dir, FontFamily Family)
        {
            public string Label => Name;
            public string Sample => "أبجد هوز  Abc 123";
        }

        private static FontPickerWindow? _open;

        public static void Open(string current, Action<string, string?> pick)
        {
            _open?.Close();
            _open = new FontPickerWindow(current, pick);
            _open.Closed += (_, _) => _open = null;
            _open.Show();
            _open.Activate();
        }

        private static List<Entry> All()
        {
            var list = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in System.Windows.Media.Fonts.SystemFontFamilies)
            {
                string name = f.Source;
                if (seen.Add(name)) list.Add(new Entry(name, null, f));
            }
            // Fonts installed "for me only" live in your own folder; WPF doesn't list them with Windows' ones.
            string mine = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            try
            {
                if (System.IO.Directory.Exists(mine))
                {
                    string dir = new Uri(mine + "\\").AbsoluteUri;
                    foreach (var f in System.Windows.Media.Fonts.GetFontFamilies(mine + "\\"))
                    {
                        string name = f.Source;
                        int hash = name.LastIndexOf('#');
                        if (hash >= 0) name = name[(hash + 1)..];
                        if (name.Length > 0 && seen.Add(name)) list.Add(new Entry(name, dir, new FontFamily(new Uri(dir), "./#" + name)));
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("user fonts", ex); }
            return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private FontPickerWindow(string current, Action<string, string?> pick)
        {
            Title = Lang.T("الخط");
            Width = 440; Height = 580;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResize;
            FlowDirection = TrExtension.Flow;
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24));
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            var fonts = All();
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(fonts);

            var search = new TextBox
            {
                Margin = new Thickness(14, 14, 14, 8), Padding = new Thickness(8, 6, 8, 6), FontSize = 14,
                Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x32)), Foreground = Brushes.White, CaretBrush = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            };
            var hint = new TextBlock { Text = Lang.T("دوّر على خط…"), Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), FontSize = 14, Margin = new Thickness(26, 21, 26, 0), IsHitTestVisible = false };
            search.TextChanged += (_, _) =>
            {
                string q = search.Text.Trim();
                hint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                view.Filter = q.Length == 0 ? null : o => ((Entry)o).Name.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            };

            // Each font drawn in itself; only the rows on screen are made (hundreds of fonts).
            var item = new DataTemplate();
            var stack = new FrameworkElementFactory(typeof(StackPanel));
            stack.SetValue(MarginProperty, new Thickness(4, 6, 4, 6));
            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Label"));
            name.SetValue(TextBlock.FontSizeProperty, 12.0);
            name.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
            stack.AppendChild(name);
            var sample = new FrameworkElementFactory(typeof(TextBlock));
            sample.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Sample"));
            sample.SetBinding(TextBlock.FontFamilyProperty, new System.Windows.Data.Binding("Family"));
            sample.SetValue(TextBlock.FontSizeProperty, 20.0);
            sample.SetValue(TextBlock.ForegroundProperty, Brushes.White);
            stack.AppendChild(sample);
            item.VisualTree = stack;

            var list = new ListBox
            {
                ItemsSource = view, ItemTemplate = item, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
                Margin = new Thickness(10, 0, 10, 0),
            };
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(list, true);
            list.SelectedItem = fonts.FirstOrDefault(f => string.Equals(f.Name, current, StringComparison.OrdinalIgnoreCase));
            if (list.SelectedItem != null) list.Loaded += (_, _) => list.ScrollIntoView(list.SelectedItem);
            list.SelectionChanged += (_, _) => { if (list.SelectedItem is Entry e) pick(e.Name, e.Dir); };

            var done = new Button { Content = Lang.T("تم"), Padding = new Thickness(22, 6, 22, 6), Margin = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
            done.Click += (_, _) => Close();

            var root = new DockPanel();
            var top = new Grid();
            top.Children.Add(search);
            top.Children.Add(hint);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            DockPanel.SetDock(done, Dock.Bottom);
            root.Children.Add(done);
            root.Children.Add(list);
            Content = root;
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            Loaded += (_, _) => search.Focus();
        }
    }
}
