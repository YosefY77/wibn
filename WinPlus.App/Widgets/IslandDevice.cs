using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinPlus
{
    /// <summary>
    /// The island's PC tab: the use (processor, graphics card and its heat, memory) with the last minute drawn under
    /// it, the internet now (down, up, ping), the disk's free space, the program using the PC most (and a button that
    /// closes it), the batteries, and quick buttons (free the memory, game mode, empty the recycle bin).
    /// Everything is read only while the island is open (these tiles exist only then).
    /// </summary>
    internal sealed partial class IslandTiles
    {
        private readonly List<(string id, TextBlock value)> _use = new();
        private TextBlock? _gpuHeat, _net, _disk, _topName, _topUse;
        private Border? _topClose;
        private Polyline? _graph;
        private StackPanel? _batteries;
        private readonly Queue<double> _cpuLast = new();   // the last minute, a reading a second
        private const int GraphSeconds = 60;
        private const double GraphW = 330, GraphH = 30;

        private long _netDown = -1, _netUp = -1;
        private DateTime _netAt;
        private int _ping = -1;
        private int _tick;   // seconds since the tab was made (what's slower is read every few)
        private bool _pinging, _readingTop, _readingHeat, _readingBatteries;
        private int _topPid;

        // Read when the island opens, so the batteries show at once: the last ones read (they're slow to read).
        private static List<BatteryReader.Device>? _lastBatteries;

        private void BuildDevice()
        {
            var stack = new StackPanel { FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 2, 0, 4) };

            // The use, big.
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 3 };
            foreach (var id in new[] { "CPU", "GPU", "RAM" })
            {
                var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var v = T("", Text, 19, bold: true);
                v.FlowDirection = FlowDirection.LeftToRight;
                v.HorizontalAlignment = HorizontalAlignment.Center;
                System.Windows.Documents.Typography.SetNumeralAlignment(v, FontNumeralAlignment.Tabular);
                cell.Children.Add(v);
                var label = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                var l = T(id, Soft, 11.5);
                l.FlowDirection = FlowDirection.LeftToRight;
                label.Children.Add(l);
                if (id == "GPU")
                {
                    _gpuHeat = T("", Soft, 11.5);   // its heat, when Windows tells it (as Task Manager shows it)
                    _gpuHeat.FlowDirection = FlowDirection.LeftToRight;
                    label.Children.Add(_gpuHeat);
                }
                cell.Children.Add(label);
                grid.Children.Add(cell);
                _use.Add((id, v));
            }
            stack.Children.Add(grid);

            // The processor over the last minute.
            _graph = new Polyline { Stroke = Accent, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            var graphBox = new Grid { Width = GraphW, Height = GraphH, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true, ToolTip = Lang.T("المعالج آخر دقيقة") };
            graphBox.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) });
            graphBox.Children.Add(_graph);
            stack.Children.Add(graphBox);

            // The internet now, and the disk.
            var lines = new Grid { Margin = new Thickness(6, 8, 6, 0) };
            lines.ColumnDefinitions.Add(new ColumnDefinition());
            lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _net = T("", Text, 11.5);
            _net.FlowDirection = FlowDirection.LeftToRight;
            _net.ToolTip = Lang.T("الإنترنت الحين: تحميل، رفع، والبنق");
            lines.Children.Add(_net);
            _disk = T("", Soft, 11.5);
            _disk.FlowDirection = FlowDirection.LeftToRight;
            Grid.SetColumn(_disk, 1);
            lines.Children.Add(_disk);
            stack.Children.Add(lines);

            // The program using the PC most, and a button that closes it.
            // Always as tall as with its button (the button hidden, not taken out): when a program came up, the row
            // grew, the island didn't, and the buttons under it were pushed down and cut off.
            var top = new Grid { Margin = new Thickness(6, 8, 6, 0), Height = 24 };
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _topName = T("", Text, 11.5);
            _topName.TextTrimming = TextTrimming.CharacterEllipsis;
            _topName.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(_topName);
            _topUse = T("", Soft, 11.5);
            _topUse.VerticalAlignment = VerticalAlignment.Center;
            _topUse.Margin = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(_topUse, 1);
            top.Children.Add(_topUse);
            _topClose = Pill(T(Lang.T("سكّره"), Text, 11.5), Lang.T("يسكّر البرنامج"));
            _topClose.Height = 24;
            _topClose.Padding = new Thickness(10, 0, 10, 0);
            _topClose.Visibility = Visibility.Hidden;
            _topClose.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTop(); };
            Grid.SetColumn(_topClose, 2);
            top.Children.Add(_topClose);
            stack.Children.Add(top);

            // The batteries (the last read ones at once; read again every half minute while it's open).
            _batteries = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            stack.Children.Add(_batteries);
            if (_lastBatteries != null) ShowBatteries(_lastBatteries);

            // Quick buttons.
            // Side by side in equal parts of the width (they never reach past its edges), their words shortened with "…" if need be.
            var buttons = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 10, 0, 0) };
            var free = Word(Lang.T("فضّي الرام"));
            var freeButton = Quick("\uE964", free, Lang.T("يرجّع لويندوز الذاكرة اللي البرامج ماسكتها وما تستخدمها"));
            freeButton.Padding = new Thickness(6, 0, 6, 0);
            freeButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; FreeMemory(free); };
            buttons.Children.Add(freeButton);
            if (Features.IsOn("game"))
            {
                var game = Word(Lang.T("وضع اللعب"));
                var gameButton = Quick("\uE7FC", game, Lang.T("يوقف الخدمات والبرامج اللي تثقل الجهاز لين تضغطه مرة ثانية"));
                gameButton.Padding = new Thickness(6, 0, 6, 0);
                void ShowGame() => game.Text = GameBoost.ActiveGame != null ? Lang.T("وضع اللعب شغّال") : Lang.T("وضع اللعب");
                ShowGame();
                gameButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; GameBoost.ToggleManual(); ShowGame(); };
                Action changed = () => _ui.BeginInvoke(new Action(() => { if (!_gone) ShowGame(); }));
                GameBoost.Changed += changed;
                _deviceGone += () => GameBoost.Changed -= changed;
                buttons.Children.Add(gameButton);
            }
            // The recycle bin emptied with one press (how much is in it shown on it).
            var bin = Word(BinText());
            var binButton = Quick("\uE74D", bin, Lang.T("يفضّي سلة المهملات"));
            binButton.Padding = new Thickness(6, 0, 6, 0);
            binButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; EmptyBin(bin); };
            buttons.Children.Add(binButton);
            stack.Children.Add(buttons);

            _deviceBox.Child = stack;
            ShowUsage();
            Resized?.Invoke();
        }

        private Action? _deviceGone;

        /// <summary>
        /// A quick button: its icon and word in a pill as wide as its part of the row (the word shortened with "…" if
        /// it doesn't fit, never past the button's edges).
        /// </summary>
        private static Border Quick(string glyph, TextBlock word, string tip)
        {
            var inside = new Grid { HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = TrExtension.Flow };
            inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inside.Children.Add(new TextBlock { Text = glyph, FontFamily = WidgetBits.Icons, FontSize = 12, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            word.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(word, 1);
            inside.Children.Add(word);
            var b = Pill(inside, tip);
            b.Margin = new Thickness(2, 0, 2, 0);
            return b;
        }

        /// <summary>A quick button's word: a little smaller, shortened with "…" when the button is narrow.</summary>
        private static TextBlock Word(string text)
        {
            var t = T(text, Text, 11);
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        private void DeviceDispose() => _deviceGone?.Invoke();

        /// <summary>Each second (with the rest of the island): the use, the graph, the internet; the slower ones every few.</summary>
        private void ShowUsage()
        {
            if (_gone) return;
            double cpu = 0;
            foreach (var (id, value) in _use)
            {
                double v = Math.Clamp(id == "CPU" ? _usage.Cpu() : id == "GPU" ? _usage.Gpu() : UsageReader.Ram(), 0, 100);
                if (id == "CPU") cpu = v;
                value.Text = $"{v:0}%";
            }
            _cpuLast.Enqueue(cpu);
            while (_cpuLast.Count > GraphSeconds) _cpuLast.Dequeue();
            DrawGraph();
            ShowNetwork();
            if (_tick % 2 == 0) { Ping(); ReadTop(); ReadHeat(); }
            if (_tick % 10 == 0) ShowDisk();
            if (_tick % 30 == 0) ReadBatteries();
            _tick++;
        }

        private void DrawGraph()
        {
            if (_graph == null) return;
            var points = new PointCollection();
            int n = _cpuLast.Count, i = 0;
            double step = GraphW / (GraphSeconds - 1);
            foreach (var v in _cpuLast)
            {
                points.Add(new Point(GraphW - (n - 1 - i) * step, GraphH - 1 - v / 100 * (GraphH - 3)));
                i++;
            }
            points.Freeze();
            _graph.Points = points;
        }

        // ---- The internet ---------------------------------------------------------------------------------------

        private void ShowNetwork()
        {
            if (_net == null) return;
            long down = 0, up = 0;
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var s = nic.GetIPStatistics();
                    down += s.BytesReceived;
                    up += s.BytesSent;
                }
            }
            catch { return; }
            var now = DateTime.UtcNow;
            string speeds = "";
            if (_netDown >= 0)
            {
                double secs = Math.Max(0.2, (now - _netAt).TotalSeconds);
                speeds = $"↓ {Speed(Math.Max(0, down - _netDown) / secs)}   ↑ {Speed(Math.Max(0, up - _netUp) / secs)}";
            }
            _netDown = down; _netUp = up; _netAt = now;
            if (speeds.Length == 0) return;
            _net.Text = speeds + (_ping >= 0 ? $"   · {_ping} ms" : "");
        }

        private static string Speed(double bytesPerSecond) =>
            bytesPerSecond >= 1024 * 1024 ? $"{bytesPerSecond / 1024 / 1024:0.0} MB/s" : $"{bytesPerSecond / 1024:0} KB/s";

        private async void Ping()
        {
            if (_pinging) return;
            _pinging = true;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync("1.1.1.1", 1500);
                _ping = reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1;
            }
            catch { _ping = -1; }
            finally { _pinging = false; }
        }

        // ---- The disk -------------------------------------------------------------------------------------------

        private void ShowDisk()
        {
            if (_disk == null) return;
            try
            {
                var drive = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                double free = drive.AvailableFreeSpace / 1024d / 1024 / 1024, all = drive.TotalSize / 1024d / 1024 / 1024;
                _disk.Text = Lang.F("{0}: {1} جيجا باقي من {2}", drive.Name.TrimEnd('\\', ':'), free.ToString(free >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture), all.ToString("0", CultureInfo.InvariantCulture));
                _disk.Foreground = free / all < 0.1 ? Brushes.OrangeRed : Soft;
            }
            catch { }
        }

        // ---- The program using the PC most ----------------------------------------------------------------------

        // Each program's processor time at the last look (by process id), to see how much it used since.
        private readonly Dictionary<int, TimeSpan> _cpuTimes = new();
        private DateTime _cpuTimesAt;

        private void ReadTop()
        {
            if (_readingTop) return;
            _readingTop = true;
            Task.Run(() =>
            {
                int me = Environment.ProcessId, session = Process.GetCurrentProcess().SessionId;
                var now = DateTime.UtcNow;
                double secs = _cpuTimesAt == default ? 0 : (now - _cpuTimesAt).TotalSeconds;
                var seen = new Dictionary<int, TimeSpan>();
                (int pid, string name, double use) best = (0, "", 0);
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        try
                        {
                            if (p.Id == me || p.Id <= 4 || p.SessionId != session) continue;   // not Wibn, not Windows' own
                            var t = p.TotalProcessorTime;
                            seen[p.Id] = t;
                            if (secs > 0 && _cpuTimes.TryGetValue(p.Id, out var before))
                            {
                                double use = (t - before).TotalSeconds / secs / Environment.ProcessorCount * 100;
                                if (use > best.use) best = (p.Id, p.ProcessName, use);
                            }
                        }
                        catch { }   // (not allowed to look at it)
                    }
                }
                _cpuTimes.Clear();
                foreach (var kv in seen) _cpuTimes[kv.Key] = kv.Value;
                _cpuTimesAt = now;
                string shown = best.pid != 0 ? FriendlyName(best.pid, best.name) : "";
                _ui.BeginInvoke(new Action(() =>
                {
                    _readingTop = false;
                    if (_gone || _topName == null || _topUse == null || _topClose == null || secs == 0) return;
                    if (best.pid == 0 || best.use < 1)
                    {
                        _topName.Text = Lang.T("ولا برنامج ماخذ من الجهاز شي يذكر");
                        _topName.Foreground = Soft;
                        _topUse.Text = "";
                        _topClose.Visibility = Visibility.Hidden;
                        _topPid = 0;
                        return;
                    }
                    _topPid = best.pid;
                    _topName.Text = shown;
                    _topName.Foreground = Text;
                    _topUse.Text = $"{best.use:0}%";
                    _topClose.Visibility = Visibility.Visible;
                }));
            });
        }

        /// <summary>The program's own name (its file's description, as Task Manager shows it), or its process name.</summary>
        private static string FriendlyName(int pid, string fallback)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                string? file = p.MainModule?.FileName;
                if (file != null)
                {
                    string d = FileVersionInfo.GetVersionInfo(file).FileDescription ?? "";
                    if (d.Trim().Length > 0) return d.Trim();
                }
            }
            catch { }
            return fallback;
        }

        /// <summary>Closes it as its own close button would; one with no window to close is ended.</summary>
        private void CloseTop()
        {
            int pid = _topPid;
            if (pid == 0) return;
            Task.Run(() =>
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (!p.CloseMainWindow()) p.Kill();
                }
                catch (Exception ex) { CrashLog.Write("island close program", ex); }
            });
            if (_topClose != null) _topClose.Visibility = Visibility.Hidden;
        }

        // ---- The graphics card's heat (as Task Manager reads it, from the display driver) -----------------------

        private void ReadHeat()
        {
            if (_readingHeat || _gpuHeat == null) return;
            _readingHeat = true;
            Task.Run(() =>
            {
                int heat = GpuHeat.Read();
                _ui.BeginInvoke(new Action(() =>
                {
                    _readingHeat = false;
                    if (_gone || _gpuHeat == null) return;
                    _gpuHeat.Text = heat > 0 ? $" · {heat}°" : "";
                    _gpuHeat.Foreground = heat >= 85 ? Brushes.OrangeRed : Soft;
                }));
            });
        }

        // ---- The batteries --------------------------------------------------------------------------------------

        private void ReadBatteries()
        {
            if (_readingBatteries) return;
            _readingBatteries = true;
            Task.Run(BatteryReader.ReadAll).ContinueWith(t =>
            {
                var list = t.IsCompletedSuccessfully ? t.Result : null;
                _ui.BeginInvoke(new Action(() =>
                {
                    _readingBatteries = false;
                    // A read that found nothing (Bluetooth not answering this time) keeps the ones shown.
                    if (list == null || list.Count == 0) return;
                    _lastBatteries = list;
                    if (!_gone) ShowBatteries(list);
                }));
            });
        }

        private void ShowBatteries(List<BatteryReader.Device> list)
        {
            if (_batteries == null) return;
            _batteries.Children.Clear();
            foreach (var d in list.Take(4))
            {
                var g = new TextBlock { Text = BatteryWidget.Glyph(d.Kind), FontFamily = WidgetBits.Icons, FontSize = 13, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), ToolTip = d.Name };
                _batteries.Children.Add(g);
                _batteries.Children.Add(new TextBlock { Text = d.Percent + "%", Foreground = d.Percent <= 15 ? Brushes.OrangeRed : Text, FontSize = 12, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = d.Name });
            }
            Resized?.Invoke();
        }

        // ---- Free the memory ------------------------------------------------------------------------------------

        /// <summary>Every program's memory it holds but doesn't use goes back to Windows (they read it back as they need it).</summary>
        private void FreeMemory(TextBlock word)
        {
            word.Text = Lang.T("جاري…");
            Task.Run(() =>
            {
                long before = AvailableMemory();
                int me = Environment.ProcessId;
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        if (p.Id <= 4) continue;
                        IntPtr h = OpenProcess(0x0100 /* SET_QUOTA */ | 0x0400 /* QUERY_INFORMATION */, false, p.Id);
                        if (h == IntPtr.Zero) continue;   // (not allowed: Windows' own, or another user's)
                        try { EmptyWorkingSet(h); } finally { CloseHandle(h); }
                    }
                }
                System.Threading.Thread.Sleep(600);
                long freed = Math.Max(0, AvailableMemory() - before);
                _ui.BeginInvoke(new Action(() =>
                {
                    if (_gone) return;
                    word.Text = Lang.F("فضّيت {0} ميقا", (freed / 1024 / 1024).ToString(CultureInfo.InvariantCulture));
                    var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    back.Tick += (_, _) => { back.Stop(); if (!_gone) word.Text = Lang.T("فضّي الرام"); };
                    back.Start();
                }));
            });
        }

        // ---- The recycle bin ------------------------------------------------------------------------------------

        /// <summary>"Empty the bin" with how much is in it, or that it's empty.</summary>
        private static string BinText()
        {
            long size = BinSize();
            return size > 0 ? Lang.F("فضّي السلة ({0})", Size(size)) : Lang.T("السلة فاضية");
        }

        private static long BinSize()
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
        }

        private static string Size(long bytes) =>
            bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

        private void EmptyBin(TextBlock word)
        {
            long size = BinSize();
            if (size == 0) { word.Text = Lang.T("السلة فاضية"); return; }
            word.Text = Lang.T("جاري…");
            Task.Run(() =>
            {
                // Without Windows' own "are you sure" box, progress or sound: the press is the asking.
                int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 /* NOCONFIRMATION */ | 0x2 /* NOPROGRESSUI */ | 0x4 /* NOSOUND */);
                if (hr != 0) CrashLog.Write("island recycle bin", new COMException("SHEmptyRecycleBin", hr));
                _ui.BeginInvoke(new Action(() =>
                {
                    if (_gone) return;
                    word.Text = hr == 0 ? Lang.F("فضّيت {0}", Size(size)) : Lang.T("ما زبط");
                    var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    back.Tick += (_, _) => { back.Stop(); if (!_gone) word.Text = BinText(); };
                    back.Start();
                }));
            });
        }

        [StructLayout(LayoutKind.Sequential)]   // (64-bit: natural packing, 24 bytes; Wibn is 64-bit only)
        private struct SHQUERYRBINFO { public int cbSize; public long i64Size, i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

        private static long AvailableMemory()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? (long)m.ullAvailPhys : 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
    }

    /// <summary>
    /// The graphics card's temperature as Windows' display drivers give it (what Task Manager shows, WDDM 2.4 and
    /// later): each card's performance data from the kernel's display interface. 0 when no card tells it.
    /// </summary>
    internal static class GpuHeat
    {
        public static int Read()
        {
            try
            {
                var e = new D3DKMT_ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return 0;
                var infos = new D3DKMT_ADAPTERINFO[e.NumAdapters];
                var pin = GCHandle.Alloc(infos, GCHandleType.Pinned);
                int best = 0;
                try
                {
                    e.pAdapters = pin.AddrOfPinnedObject();
                    if (D3DKMTEnumAdapters2(ref e) != 0) return 0;
                    for (int i = 0; i < e.NumAdapters; i++)
                    {
                        var data = new D3DKMT_ADAPTER_PERFDATA();
                        var dataPin = GCHandle.Alloc(data, GCHandleType.Pinned);
                        try
                        {
                            var q = new D3DKMT_QUERYADAPTERINFO
                            {
                                hAdapter = infos[i].hAdapter, Type = 62 /* KMTQAITYPE_ADAPTERPERFDATA */,
                                pPrivateDriverData = dataPin.AddrOfPinnedObject(), PrivateDriverDataSize = (uint)Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>(),
                            };
                            if (D3DKMTQueryAdapterInfo(ref q) == 0)
                            {
                                data = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(dataPin.AddrOfPinnedObject());
                                int c = (int)Math.Round(data.Temperature / 10.0);   // tenths of a degree
                                if (c is > 0 and < 150 && c > best) best = c;
                            }
                        }
                        finally { dataPin.Free(); }
                    }
                }
                finally
                {
                    foreach (var info in infos)
                        if (info.hAdapter != 0) { var close = new D3DKMT_CLOSEADAPTER { hAdapter = info.hAdapter }; D3DKMTCloseAdapter(ref close); }
                    pin.Free();
                }
                return best;
            }
            catch { return 0; }
        }

        [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }
        [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_ADAPTERINFO { public uint hAdapter; public uint LuidLow; public int LuidHigh; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }   // (the LUID as its two halves: 4-byte aligned, as in C)
        [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }
        [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }
        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
            public uint FanRPM, Power, Temperature;
            public byte PowerStateOverride;
        }

        [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 e);
        [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO q);
        [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER c);
    }
}
