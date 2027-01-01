using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace WinPlus
{
    /// <summary>
    /// What an extra taskbar shows: one or more pieces of information side by side (the prayer countdown, the
    /// processor, the graphics card…), the same as the desktop widgets show, kept short to fit a bar. One text
    /// size for all. Each piece reads its data as its widget does (Windows' notices where there are some; a timer
    /// where the thing changes on its own: use each second, batteries every half minute).
    /// </summary>
    internal sealed class ExtraContent : Border, IDisposable
    {
        public readonly ExtraSpec Spec;
        public readonly TaskbarLook Look;
        private readonly List<ExtraPart> _parts = new();

        // Shared by the processor / memory / graphics / disk pieces: one reader and one tick for them all.
        private UsageReader? _usage;
        private DispatcherTimer? _usageTick;

        public ExtraContent(ExtraSpec spec, TaskbarLook look)
        {
            Spec = spec;
            Look = look;
            Padding = new Thickness(10, 0, 10, 0);
            Background = Brushes.Transparent;
            // The pieces start from the bar's own side: from the left in a bar on the left, from the right in one
            // on the right (the first one ticked at that end), whatever the language.
            bool right = spec.Side == "right";
            FlowDirection = right ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            foreach (var id in spec.Items)
            {
                ExtraPart? part;
                try { part = ExtraPart.Make(id, this); }
                catch (Exception ex) { CrashLog.Write("extra taskbar " + id, ex); part = null; }
                if (part == null) continue;
                part.Margin = new Thickness(_parts.Count == 0 ? 0 : 18, 0, 0, 0);
                _parts.Add(part);
                row.Children.Add(part);
            }
            Child = row;
            if (_parts.OfType<UsagePart>().Any())
            {
                _usage = new UsageReader();
                _usageTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _usageTick.Tick += (_, _) => { foreach (var p in _parts.OfType<UsagePart>()) p.Show(_usage); };
                _usageTick.Start();
                Loaded += (_, _) => { foreach (var p in _parts.OfType<UsagePart>()) p.Show(_usage); };
            }
        }

        /// <summary>The pieces of information there are, in the order offered.</summary>
        public static (string id, string name)[] Kinds => new[]
        {
            ("prayer", Lang.T("مواقيت الصلاة")), ("cpu", Lang.T("المعالج")), ("gpu", Lang.T("كرت الشاشة")), ("ram", Lang.T("الرام")),
            ("disk", Lang.T("القرص")), ("nowplaying", Lang.T("يشتغل الحين")), ("volume", Lang.T("الصوت")), ("battery", Lang.T("البطاريات")),
            ("date", Lang.T("التاريخ")), ("azkar", Lang.T("أذكار")),
        };

        /// <summary>The one text size of the bar.</summary>
        public double Fs => Math.Clamp(Look.ExtraThickness * 0.36, 11, 15);

        public void AddMenuItems(ContextMenu menu, Action<string, string> set)
        {
            foreach (var p in _parts) p.AddMenuItems(menu, set);
        }

        public void Dispose()
        {
            _usageTick?.Stop();
            _usage?.Dispose();
            foreach (var p in _parts) p.Dispose();
        }
    }

    /// <summary>One piece of information in an extra taskbar: a short line (an icon or label, and its value).</summary>
    internal abstract class ExtraPart : StackPanel, IDisposable
    {
        protected readonly ExtraContent Owner;

        protected ExtraPart(ExtraContent owner)
        {
            Owner = owner;
            FlowDirection = TrExtension.Flow;   // its own text reads in the language's direction (the row's is the bar's side)
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            Background = Brushes.Transparent;
        }

        public static ExtraPart? Make(string id, ExtraContent owner) => id switch
        {
            "prayer" => new PrayerPart(owner),
            "cpu" or "gpu" or "ram" or "disk" => new UsagePart(owner, id),
            "nowplaying" => new NowPlayingPart(owner),
            "volume" => new VolumePart(owner),
            "battery" => new BatteryPart(owner),
            "date" => new DatePart(owner),
            "azkar" => new AzkarPart(owner),
            _ => null,
        };

        protected TaskbarLook Look => Owner.Look;
        protected double Fs => Owner.Fs;

        protected TextBlock Text(string text, Brush fg, bool bold = false) => new()
        {
            Text = text, Foreground = fg, FontSize = Fs, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        protected TextBlock Glyph(string glyph, Brush fg) => new()
        {
            Text = glyph, FontFamily = WidgetBits.Icons, FontSize = Fs, Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        protected static MenuItem Entry(string text, Action click, bool check = false)
        {
            var item = new MenuItem { Header = text, IsCheckable = check, IsChecked = check };
            item.Click += (_, _) => click();
            return item;
        }

        public virtual void AddMenuItems(ContextMenu menu, Action<string, string> set) { }
        public virtual void Dispose() { }
    }

    // ---- Processor, graphics card, memory, disk: "CPU 23%" ---------------------------------------------

    internal sealed class UsagePart : ExtraPart
    {
        private readonly string _id;
        private readonly TextBlock _value;

        public UsagePart(ExtraContent owner, string id) : base(owner)
        {
            _id = id;
            FlowDirection = FlowDirection.LeftToRight;
            string label = id switch { "cpu" => "CPU", "gpu" => "GPU", "ram" => "RAM", _ => "C:" };
            var l = Text(label, Look.Muted);
            l.Margin = new Thickness(0, 0, 6, 0);
            Children.Add(l);
            _value = Text("", Look.Text, bold: true);
            System.Windows.Documents.Typography.SetNumeralAlignment(_value, FontNumeralAlignment.Tabular);
            Children.Add(_value);
            ToolTip = id switch { "cpu" => Lang.T("المعالج"), "gpu" => Lang.T("كرت الشاشة"), "ram" => Lang.T("الرام"), _ => Lang.T("القرص") };
        }

        public void Show(UsageReader reader)
        {
            if (_id == "disk")
            {
                // How much is free on the system disk.
                try
                {
                    var drive = new System.IO.DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                    double gb = drive.AvailableFreeSpace / 1073741824.0;
                    _value.Text = (gb >= 100 ? gb.ToString("0") : gb.ToString("0.0")) + " GB";
                }
                catch { _value.Text = "—"; }
                return;
            }
            double v = _id switch { "cpu" => reader.Cpu(), "gpu" => reader.Gpu(), _ => UsageReader.Ram() };
            v = Math.Clamp(v, 0, 100);
            _value.Text = $"{v:0}%";
            _value.Foreground = v >= 90 ? Brushes.OrangeRed : v >= 75 ? Look.Attention : Look.Text;
        }
    }

    // ---- The prayer countdown: its sign, its name, the time left ---------------------------------------

    internal sealed class PrayerPart : ExtraPart
    {
        private readonly DispatcherTimer _second = new();
        private TextBlock? _count;
        private DateTime _nextAt;

        private PrayerWidget.City Place => PrayerWidget.Cities.FirstOrDefault(c => c.Name == Owner.Spec.Get("city")) ?? PrayerWidget.Cities[0];

        public PrayerPart(ExtraContent owner) : base(owner)
        {
            Build();
            // The countdown shows seconds: its text changes each second; made again when the prayer comes.
            _second.Tick += (_, _) =>
            {
                var left = _nextAt - PrayerWidget.CityNow(Place);
                if (left <= TimeSpan.Zero) Build();
                else if (_count != null) _count.Text = PrayerWidget.Countdown(left);
                Arm();
            };
            Arm();
        }

        private void Arm()
        {
            _second.Stop();
            _second.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 15);
            _second.Start();
        }

        private void Build()
        {
            Children.Clear();
            var city = Place;
            var now = PrayerWidget.CityNow(city);
            var times = PrayerWidget.Times(city, now.Date);
            int next = PrayerWidget.Five.FirstOrDefault(i => times[i] > now, -1);
            _nextAt = next >= 0 ? times[next] : PrayerWidget.Times(city, now.Date.AddDays(1))[0];
            if (next < 0) next = 0;
            Children.Add(new Viewbox { Width = Fs * 1.25, Height = Fs * 1.25, Child = PrayerWidget.Sign(next), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            Children.Add(Text(Lang.T(PrayerWidget.Names[next]), Look.Muted));
            _count = Text(PrayerWidget.Countdown(_nextAt - now), Look.Text, bold: true);
            _count.FlowDirection = FlowDirection.LeftToRight;
            _count.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Documents.Typography.SetNumeralAlignment(_count, FontNumeralAlignment.Tabular);
            Children.Add(_count);
            ToolTip = city.Name + "\n" + string.Join("\n", PrayerWidget.Five.Select(i => Lang.T(PrayerWidget.Names[i]) + "  " + times[i].ToString("h:mm", CultureInfo.InvariantCulture)));
        }

        public override void AddMenuItems(ContextMenu menu, Action<string, string> set)
        {
            var city = new MenuItem { Header = Lang.T("المدينة") };
            foreach (var c in PrayerWidget.Cities) { string name = c.Name; city.Items.Add(Entry(name, () => set("city", name), check: Place.Name == name)); }
            menu.Items.Add(city);
        }

        public override void Dispose() => _second.Stop();
    }

    // ---- Now playing: a small picture, the title, play / pause -----------------------------------------

    internal sealed class NowPlayingPart : ExtraPart
    {
        private readonly MediaNow _media;

        public NowPlayingPart(ExtraContent owner) : base(owner)
        {
            FlowDirection = FlowDirection.LeftToRight;
            _media = new MediaNow(Dispatcher);
            _media.Changed += Build;
            Build();
        }

        private void Build()
        {
            Children.Clear();
            if (_media.Title.Length == 0) { Children.Add(Glyph("\uE8D6", Look.Muted)); Children.Add(Text("—", Look.Muted)); return; }
            double size = Fs * 1.6;
            var pic = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) };
            if (_media.Cover != null) pic.Background = new ImageBrush(_media.Cover) { Stretch = Stretch.UniformToFill };
            Children.Add(pic);
            var title = Text(_media.Title, Look.Text);
            title.MaxWidth = Fs * 14;
            title.FlowDirection = TrExtension.Flow;
            title.ToolTip = _media.Artist.Length > 0 ? _media.Title + "\n" + _media.Artist : _media.Title;
            Children.Add(title);
            var play = WidgetBits.Button(_media.Playing ? "\uE769" : "\uE768", Fs * 2, Look.Text, _media.PlayPause, () => false);
            play.Margin = new Thickness(4, 0, 0, 0);
            Children.Add(play);
        }

        public override void Dispose() => _media.Dispose();
    }

    // ---- Volume: its icon (a click mutes, the wheel changes it) and how much ------------------------------

    internal sealed class VolumePart : ExtraPart
    {
        private MMDeviceEnumerator? _enumerator;
        private MMDevice? _device;
        private readonly TextBlock _icon, _value;
        private bool _queued;

        public VolumePart(ExtraContent owner) : base(owner)
        {
            Cursor = Cursors.Hand;
            _icon = Glyph("\uE767", Look.Text);
            _value = Text("", Look.Text, bold: true);
            Children.Add(_icon);
            Children.Add(_value);
            ToolTip = Lang.T("اضغط عشان تكتم، ودحرج الماوس عشان تعلّي أو توطّي");
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _device.AudioEndpointVolume.OnVolumeNotification += _ => Queue();   // from Windows' thread
            }
            catch (Exception ex) { CrashLog.Write("extra taskbar volume", ex); }
            MouseLeftButtonUp += (_, e) => { e.Handled = true; try { if (_device != null) _device.AudioEndpointVolume.Mute = !_device.AudioEndpointVolume.Mute; } catch { } Show(); };
            MouseWheel += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (_device == null) return;
                    var m = _device.AudioEndpointVolume;
                    m.MasterVolumeLevelScalar = (float)Math.Clamp(Math.Round(m.MasterVolumeLevelScalar * 50 + (e.Delta > 0 ? 1 : -1)) / 50, 0, 1);   // steps of 2%
                    if (m.Mute) m.Mute = false;
                }
                catch { }
                Show();
            };
            Show();
        }

        private void Queue()
        {
            if (_queued) return;
            _queued = true;
            Dispatcher.BeginInvoke(new Action(() => { _queued = false; Show(); }));
        }

        private void Show()
        {
            if (_device == null) { _value.Text = "—"; return; }
            try
            {
                var m = _device.AudioEndpointVolume;
                double v = Math.Round(m.MasterVolumeLevelScalar * 100);
                _value.Text = v + "%";
                _icon.Text = m.Mute ? "\uE74F" : v == 0 ? "\uE992" : v < 34 ? "\uE993" : v < 67 ? "\uE994" : "\uE995";
                _value.Foreground = m.Mute ? Look.Muted : Look.Text;
            }
            catch { }
        }

        public override void Dispose()
        {
            try { _device?.Dispose(); _enumerator?.Dispose(); } catch { }
            _device = null;
        }
    }

    // ---- Batteries: each device's icon and percent --------------------------------------------------------

    internal sealed class BatteryPart : ExtraPart
    {
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(30) };
        private bool _gone;

        public BatteryPart(ExtraContent owner) : base(owner)
        {
            FlowDirection = FlowDirection.LeftToRight;
            Children.Add(Glyph("\uE83F", Look.Muted));
            _tick.Tick += (_, _) => Read();
            _tick.Start();
            Read();
        }

        // Reading the devices waits on them (Bluetooth, USB): off the UI thread.
        private void Read() => Task.Run(BatteryReader.ReadAll).ContinueWith(t =>
        {
            if (_gone) return;
            var list = t.IsCompletedSuccessfully ? t.Result : new List<BatteryReader.Device>();
            Dispatcher.BeginInvoke(new Action(() => Show(list)));
        });

        private void Show(List<BatteryReader.Device> devices)
        {
            if (_gone) return;
            Children.Clear();
            if (devices.Count == 0) { Children.Add(Glyph("\uE83F", Look.Muted)); Children.Add(Text("—", Look.Muted)); return; }
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                var icon = Glyph(BatteryWidget.Glyph(d.Kind), Look.Muted);
                icon.Margin = new Thickness(i == 0 ? 0 : 12, 0, 5, 0);
                icon.ToolTip = d.Name;
                Children.Add(icon);
                var p = Text(d.Percent + "%", d.Percent <= 15 ? Brushes.OrangeRed : Look.Text, bold: true);
                p.ToolTip = d.Name;
                Children.Add(p);
            }
        }

        public override void Dispose() { _gone = true; _tick.Stop(); }
    }

    // ---- The date (a click opens the calendar) -------------------------------------------------------------

    internal sealed class DatePart : ExtraPart
    {
        private readonly DispatcherTimer _midnight = new();
        private bool Hijri => Owner.Spec.Get("hijri") == "1";

        public DatePart(ExtraContent owner) : base(owner)
        {
            Cursor = Cursors.Hand;
            _midnight.Tick += (_, _) => { Build(); Arm(); };
            Arm();
            MouseLeftButtonUp += (_, e) => { e.Handled = true; CalendarWindow.Open(Hijri); };
            Build();
        }

        private void Arm()
        {
            _midnight.Stop();
            _midnight.Interval = DateTime.Today.AddDays(1).AddSeconds(2) - DateTime.Now;
            _midnight.Start();
        }

        private void Build()
        {
            Children.Clear();
            var today = DateTime.Today;
            Children.Add(Glyph("\uE787", Look.Muted));
            Children.Add(Text(CalText.Date(today, Hijri, indic: false), Look.Text, bold: true));
            ToolTip = CalText.Weekday(today.DayOfWeek) + "\n" + CalText.Date(today, !Hijri, indic: false);
        }

        public override void AddMenuItems(ContextMenu menu, Action<string, string> set)
        {
            menu.Items.Add(Entry(Lang.T("ميلادي"), () => set("hijri", "0"), check: !Hijri));
            menu.Items.Add(Entry(Lang.T("هجري"), () => set("hijri", "1"), check: Hijri));
        }

        public override void Dispose() => _midnight.Stop();
    }

    // ---- A dhikr (a click shows another) -------------------------------------------------------------------

    internal sealed class AzkarPart : ExtraPart
    {
        private static readonly Random Pick = new();
        private int _index;
        private readonly TextBlock _text;

        public AzkarPart(ExtraContent owner) : base(owner)
        {
            Cursor = Cursors.Hand;
            FlowDirection = FlowDirection.RightToLeft;
            _text = Text("", Look.Text);
            _text.MaxWidth = Fs * 24;
            Children.Add(_text);
            _index = Pick.Next(AzkarWidget.Azkar.Length);
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                int next;
                do next = Pick.Next(AzkarWidget.Azkar.Length); while (next == _index && AzkarWidget.Azkar.Length > 1);
                _index = next;
                Show();
            };
            Show();
        }

        private void Show()
        {
            var (text, source) = AzkarWidget.Azkar[_index];
            _text.Text = text;
            ToolTip = text + "\n" + source;
        }
    }
}
