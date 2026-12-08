using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// The video editor, laid out like the common phone/desktop editors: tools on one side (text, pictures, sound,
    /// hiding), the preview in the middle, the selected item's settings on the other side, and a timeline along the
    /// bottom where the video and every added thing has its own layer. Drag a layer's clip to move it in time, its
    /// edges to shorten it, up or down to put it in front of / behind others; sound layers show their waveform.
    ///
    /// Coordinates: the stage is the video's own size in pixels (inside a Viewbox), so a layer's X/Y/W/H and a
    /// text's font size are FFmpeg's pixels too. Times are the original video's seconds. Text is saved as a picture
    /// drawn by WPF, so Arabic, any installed font and the shadow come out exactly as previewed.
    /// </summary>
    internal sealed class VideoEditorWindow : Window
    {
        private static VideoEditorWindow? _open;

        public static readonly string[] VideoExt = { ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".3gp", ".flv", ".ts", ".mts" };
        private static readonly string[] AudioExt = { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".aiff", ".aif" };
        private static readonly string[] ImageExt = { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

        /// <summary>Opens the editor (or brings the open one forward), optionally with a video in it.</summary>
        public static void ShowWindow(Window? owner, string? file = null)
        {
            if (_open == null)
            {
                _open = new VideoEditorWindow();
                if (owner != null && owner.IsVisible) _open.Owner = owner;
                _open.Closed += (_, _) => _open = null;
                _open.Show();
            }
            else
            {
                if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
                _open.Activate();
            }
            if (file != null) _ = _open.LoadAsync(file);
        }

        // ---- Colors
        private static readonly Color AccentColor = Color.FromRgb(0x4C, 0x8D, 0xFF);
        private static readonly Brush AccentBrush = Frozen(AccentColor);
        private static readonly Brush PanelBrush = Frozen(Color.FromRgb(0x23, 0x24, 0x28));
        private static readonly Brush DeepBrush = Frozen(Color.FromRgb(0x17, 0x18, 0x1B));
        private static readonly Brush LineBrush = Frozen(Color.FromRgb(0x33, 0x36, 0x3C));
        private static readonly Brush TileBrush = Frozen(Color.FromRgb(0x2D, 0x2F, 0x34));
        private static readonly Color TextClip = Color.FromRgb(0xC9, 0x8A, 0x2E);
        private static readonly Color ImageClip = Color.FromRgb(0x58, 0x67, 0xD8);
        private static readonly Color HideClip = Color.FromRgb(0x8E, 0x5B, 0xD6);
        private static readonly Color AudioClip = Color.FromRgb(0x17, 0x7E, 0x6E);
        private static readonly Color WaveColor = Color.FromRgb(0x8C, 0xF0, 0xDA);

        private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
        private static Style St(string key) => (Style)Application.Current.FindResource(key);
        private static FontFamily IconFont => (FontFamily)Application.Current.FindResource("IconFont");
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- The video
        private string? _video, _previewFile;
        private double _dur;
        private int _vw = 1280, _vh = 720;
        private double _angle;
        private bool _hasAudio, _proxyTried;
        private double _trimA, _trimB;
        private bool _muted;
        private double _origVol = 1;
        private int _loadId;

        // ---- What the timeline draws
        private float[]? _videoPeaks;
        private readonly List<BitmapSource> _thumbs = new();
        private double _thumbStep = 1;
        private readonly Dictionary<string, float[]> _peaks = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _recentImages = new(), _recentAudio = new();

        // ---- Layers (pictures, text and hiding bottom first; sounds anywhere in the list)
        private readonly List<Layer> _layers = new();
        private Layer? _sel;

        // ---- UI
        private readonly MediaElement _media;
        private readonly Grid _videoBox = new(), _stageRoot = new() { ClipToBounds = true };
        private readonly Canvas _stage = new() { Background = Brushes.Transparent };
        private readonly Viewbox _view;
        private readonly TextBlock _empty, _fileName, _status, _time;
        private readonly TimelineView _tl;
        private readonly ScrollBar _hbar, _vbar;
        private readonly Slider _zoom;
        private readonly Button _play, _save, _cancel, _openOut;
        private readonly ProgressBar _bar;
        private readonly StackPanel _props = new() { Margin = new Thickness(16, 14, 16, 16) };
        private readonly StackPanel _assets = new() { Margin = new Thickness(14, 14, 14, 16) };
        private readonly StackPanel _rail = new() { Margin = new Thickness(0, 10, 0, 0) };
        private readonly FrameworkElement _leftSide, _bottom, _previewBar;
        private int _tab;
        private TextBlock? _trimText, _whenText;
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private bool _playing, _syncingZoom;
        private CancellationTokenSource? _cts;
        private string? _lastOut;

        // ---- Dragging a layer on the stage
        private Layer? _drag;
        private bool _resizing;
        private Point _dragStart;
        private double _ox, _oy, _ow, _oh, _osize;

        private VideoEditorWindow()
        {
            Title = Lang.T("معدّل المقاطع");
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(1640, wa.Width * 0.94); Height = Math.Min(1000, wa.Height * 0.94);
            MinWidth = 1100; MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FlowDirection = Lang.Flow;
            Background = DeepBrush;
            AllowDrop = true;
            try { Icon = new BitmapImage(new Uri("pack://application:,,,/app.ico")); } catch { }
            SourceInitialized += (_, _) => DarkTitle();

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 260 });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(310), MinHeight = 190 });

            // ==== Top bar
            var openBtn = new Button { Style = St("FlatButton"), Content = Lang.T("افتح مقطع…"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
            openBtn.Click += (_, _) => PickVideo();
            _save = new Button { Style = St("AccentButton"), Content = IconText("", Lang.T("تصدير")), Padding = new Thickness(18, 7, 20, 7), IsEnabled = false };
            _save.Click += async (_, _) => await SaveAsync();
            _cancel = new Button { Style = St("FlatButton"), Content = Lang.T("إلغاء"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
            _cancel.Click += (_, _) => _cts?.Cancel();
            _openOut = new Button { Style = St("FlatButton"), Content = Lang.T("افتح مكانه"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
            _openOut.Click += (_, _) =>
            {
                if (_lastOut != null) try { Process.Start("explorer.exe", $"/select,\"{_lastOut}\""); } catch { }
            };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(_openOut);
            actions.Children.Add(_cancel);
            actions.Children.Add(openBtn);
            actions.Children.Add(_save);

            var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            heading.Children.Add(new TextBlock { Text = "", FontFamily = IconFont, FontSize = 18, Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            heading.Children.Add(new TextBlock { Text = Lang.T("معدّل المقاطع"), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            _fileName = new TextBlock { Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
            heading.Children.Add(_fileName);

            _status = new TextBlock { Foreground = Res("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
            _bar = new ProgressBar
            {
                Height = 4, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 5, 0, 0), Width = 260,
                Foreground = AccentBrush, Background = Frozen(Color.FromRgb(0x3A, 0x3D, 0x44)), BorderThickness = new Thickness(0),
            };
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 20, 0) };
            mid.Children.Add(_status);
            mid.Children.Add(_bar);

            var top = new DockPanel { Margin = new Thickness(16, 0, 14, 0) };
            DockPanel.SetDock(actions, Dock.Right);
            DockPanel.SetDock(heading, Dock.Left);
            top.Children.Add(actions);
            top.Children.Add(heading);
            top.Children.Add(mid);
            root.Children.Add(new Border { Background = PanelBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = top });

            // ==== Middle: tools | preview | settings
            var middle = new Grid();
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
            Grid.SetRow(middle, 1);
            root.Children.Add(middle);

            // ---- The rail of tool tabs, and the tools
            var rail = new Border { Background = PanelBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 1, 0), Child = _rail };
            middle.Children.Add(rail);
            var assets = new Border
            {
                Background = PanelBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _assets },
            };
            Grid.SetColumn(assets, 1);
            middle.Children.Add(assets);
            _leftSide = assets;

            // ---- The preview
            _media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true,
                Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            _media.MediaOpened += (_, _) => OnMediaOpened();
            _media.MediaFailed += (_, _) => _ = OnMediaFailedAsync();
            _media.MediaEnded += (_, _) => Pause();
            _videoBox.Background = Brushes.Black;
            _videoBox.Children.Add(_media);
            _stageRoot.Children.Add(_videoBox);
            _stageRoot.Children.Add(_stage);
            _stageRoot.FlowDirection = FlowDirection.LeftToRight;
            _view = new Viewbox { Stretch = Stretch.Uniform, Child = _stageRoot, Visibility = Visibility.Collapsed, Margin = new Thickness(18) };
            _view.SizeChanged += (_, _) => RescaleHandles();
            _empty = new TextBlock
            {
                Text = Lang.T("اسحب مقطع هنا، أو اضغط \"افتح مقطع…\""), Foreground = Res("Muted"), FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            _stage.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _stage) Select(null); };
            _stage.MouseMove += (_, e) => DragLayer(e.GetPosition(_stage));
            _stage.MouseLeftButtonUp += (_, _) => EndDrag();
            _stage.LostMouseCapture += (_, _) => _drag = null;

            _play = new Button
            {
                Style = St("FlatButton"), Width = 42, Height = 34, Padding = new Thickness(0),
                Content = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 15 },
                ToolTip = Lang.T("شغّل / وقّف (Space)"), HorizontalAlignment = HorizontalAlignment.Center,
            };
            _play.Click += (_, _) => TogglePlay();
            _time = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(16, 0, 0, 0), FontFamily = new FontFamily("Segoe UI") };
            var controls = new Grid { FlowDirection = FlowDirection.LeftToRight, Height = 46 };
            controls.Children.Add(_time);
            controls.Children.Add(_play);
            _previewBar = controls;
            var previewGrid = new Grid();
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var screen = new Grid { Background = DeepBrush, ClipToBounds = true };
            screen.Children.Add(_empty);
            screen.Children.Add(_view);
            previewGrid.Children.Add(screen);
            var controlsBox = new Border { Background = PanelBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = controls };
            Grid.SetRow(controlsBox, 1);
            previewGrid.Children.Add(controlsBox);
            Grid.SetColumn(previewGrid, 2);
            middle.Children.Add(previewGrid);

            // ---- Settings of what's selected
            var props = new Border
            {
                Background = PanelBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _props },
            };
            Grid.SetColumn(props, 3);
            middle.Children.Add(props);

            // ==== The splitter and the timeline
            var splitter = new GridSplitter
            {
                Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                Background = LineBrush, ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            };
            Grid.SetRow(splitter, 2);
            root.Children.Add(splitter);

            _tl = new TimelineView(this);
            _hbar = new ScrollBar { Orientation = Orientation.Horizontal, Height = 12, Minimum = 0 };
            _vbar = new ScrollBar { Orientation = Orientation.Vertical, Width = 12, Minimum = 0 };
            _hbar.Scroll += (_, _) => { _tl.ScrollX = _hbar.Value; _tl.InvalidateVisual(); };
            _vbar.Scroll += (_, _) => { _tl.ScrollY = _vbar.Value; _tl.InvalidateVisual(); };
            _tl.ViewChanged += SyncBars;

            _zoom = new Slider { Width = 140, Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            _zoom.ValueChanged += (_, _) => { if (!_syncingZoom) _tl.ZoomTo(_zoom.Value); };
            var tools = new DockPanel { FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(10, 0, 10, 0), Height = 40 };
            var zoomBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            zoomBox.Children.Add(IconButton("", Lang.T("صغّر"), () => _zoom.Value = Math.Max(0, _zoom.Value - 10)));
            zoomBox.Children.Add(_zoom);
            zoomBox.Children.Add(IconButton("", Lang.T("كبّر"), () => _zoom.Value = Math.Min(100, _zoom.Value + 10)));
            zoomBox.Children.Add(IconButton("", Lang.T("ملء الشريط"), () => _tl.Fit()));
            DockPanel.SetDock(zoomBox, Dock.Right);
            tools.Children.Add(zoomBox);
            var edit = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            edit.Children.Add(IconButton("", Lang.T("قصّ عند المؤشر: البداية"), () => SetTrim(_tl.Pos, _trimB)));
            edit.Children.Add(IconButton("", Lang.T("قصّ عند المؤشر: النهاية"), () => SetTrim(_trimA, _tl.Pos), flip: true));
            edit.Children.Add(new Border { Width = 1, Height = 20, Background = LineBrush, Margin = new Thickness(6, 0, 6, 0) });
            edit.Children.Add(IconButton("", Lang.T("كرّره"), () => { if (_sel != null) DuplicateLayer(_sel); }));
            edit.Children.Add(IconButton("", Lang.T("احذف"), () => { if (_sel != null) RemoveLayer(_sel); }));
            tools.Children.Add(edit);

            var tlGrid = new Grid { FlowDirection = FlowDirection.LeftToRight };
            tlGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tlGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            tlGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var toolsBox = new Border { BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = tools };
            Grid.SetColumnSpan(toolsBox, 2);
            tlGrid.Children.Add(toolsBox);
            Grid.SetRow(_tl, 1);
            tlGrid.Children.Add(_tl);
            Grid.SetRow(_vbar, 1); Grid.SetColumn(_vbar, 1);
            tlGrid.Children.Add(_vbar);
            Grid.SetRow(_hbar, 2);
            tlGrid.Children.Add(_hbar);
            var bottom = new Border { Background = PanelBrush, Child = tlGrid };
            Grid.SetRow(bottom, 3);
            root.Children.Add(bottom);
            _bottom = bottom;

            Content = root;

            BuildRail();
            SetEnabled(false);
            _tick.Tick += (_, _) => OnTick();
            Drop += OnDrop;
            DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            PreviewKeyDown += OnKey;
            Closing += (_, _) =>
            {
                _cts?.Cancel();
                _tick.Stop();
                try { _media.Stop(); _media.Source = null; } catch { }
                foreach (var a in _layers.OfType<AudioLayer>()) try { a.Player?.Close(); } catch { }
                DeleteProxy();
            };
            BuildAssets();
            BuildProps();
            ShowTime(0);
        }

        private void SetEnabled(bool on)
        {
            _leftSide.IsEnabled = _bottom.IsEnabled = _previewBar.IsEnabled = _save.IsEnabled = on;
            _rail.IsEnabled = on;
        }

        private static StackPanel IconText(string glyph, string text)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
            return p;
        }

        private static Button IconButton(string glyph, string tip, Action run, bool flip = false)
        {
            var t = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15 };
            if (flip) { t.RenderTransformOrigin = new Point(0.5, 0.5); t.RenderTransform = new ScaleTransform(-1, 1); }
            var b = new Button
            {
                Style = St("FlatButton"), Content = t, Width = 34, Height = 30, Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 4, 0), ToolTip = tip, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            };
            b.Click += (_, _) => run();
            return b;
        }

        // ==== The tools (left) =======================================================================

        private static readonly (string Glyph, string Name)[] Tabs =
        {
            ("", "كتابة"), ("", "صور"), ("", "صوت"), ("", "حجب"),
        };

        private void BuildRail()
        {
            _rail.Children.Clear();
            for (int i = 0; i < Tabs.Length; i++)
            {
                int tab = i;
                bool on = i == _tab;
                var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                s.Children.Add(new TextBlock { Text = Tabs[i].Glyph, FontFamily = IconFont, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, Foreground = on ? AccentBrush : Res("Fg") });
                s.Children.Add(new TextBlock { Text = Lang.T(Tabs[i].Name), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = on ? AccentBrush : Res("Muted") });
                var b = new Border
                {
                    Child = s, Padding = new Thickness(0, 10, 0, 9), Margin = new Thickness(6, 0, 6, 6), CornerRadius = new CornerRadius(8),
                    Background = on ? TileBrush : Brushes.Transparent, Cursor = Cursors.Hand,
                };
                b.MouseLeftButtonUp += (_, _) => { _tab = tab; BuildRail(); BuildAssets(); };
                _rail.Children.Add(b);
            }
        }

        private void BuildAssets()
        {
            _assets.Children.Clear();
            _assets.Children.Add(new TextBlock { Text = Lang.T(Tabs[_tab].Name), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            switch (_tab)
            {
                case 0:
                    _assets.Children.Add(BigButton("", Lang.T("أضف كتابة"), () => AddText(null)));
                    _assets.Children.Add(Muted(Lang.T("أنماط جاهزة")));
                    var grid = new WrapPanel();
                    foreach (var preset in TextPresets())
                    {
                        var sample = preset();
                        sample.Text = Lang.T("نص");
                        sample.Size = 40;
                        var tile = Tile(new Viewbox { Child = MakeText(sample), Margin = new Thickness(8), StretchDirection = StretchDirection.DownOnly }, () => AddText(preset));
                        grid.Children.Add(tile);
                    }
                    _assets.Children.Add(grid);
                    break;

                case 1:
                    _assets.Children.Add(BigButton("", Lang.T("أضف صورة…"), PickImage));
                    _assets.Children.Add(Muted(Lang.T("أو اسحب صورة على المقطع. كل صورة تصير لها طبقة في الشريط.")));
                    if (_recentImages.Count > 0)
                    {
                        _assets.Children.Add(Muted(Lang.T("استخدمتها قبل")));
                        var wrap = new WrapPanel();
                        foreach (var path in _recentImages)
                        {
                            var img = new Image { Source = SmallBitmap(path, 160), Stretch = Stretch.UniformToFill };
                            wrap.Children.Add(Tile(img, () => AddImage(path)));
                        }
                        _assets.Children.Add(wrap);
                    }
                    break;

                case 2:
                    _assets.Children.Add(BigButton("", Lang.T("أضف صوت…"), PickMusic));
                    _assets.Children.Add(Muted(Lang.T("أغنية أو تعليق صوتي. كل صوت يصير له طبقة بموجاته في الشريط، وتقدر تضيف أكثر من واحد.")));
                    if (_recentAudio.Count > 0)
                    {
                        _assets.Children.Add(Muted(Lang.T("استخدمتها قبل")));
                        foreach (var path in _recentAudio)
                        {
                            var row = new DockPanel();
                            row.Children.Add(new TextBlock { Text = "", FontFamily = IconFont, Foreground = Frozen(WaveColor), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                            row.Children.Add(new TextBlock { Text = System.IO.Path.GetFileNameWithoutExtension(path), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                            var item = new Border { Background = TileBrush, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6), Child = row, Cursor = Cursors.Hand };
                            item.MouseLeftButtonUp += (_, _) => _ = AddAudioAsync(path);
                            _assets.Children.Add(item);
                        }
                    }
                    break;

                case 3:
                    _assets.Children.Add(Muted(Lang.T("مربع تحطه فوق أي شي تبي تخفيه، مثل وجه أو رقم.")));
                    _assets.Children.Add(BigButton("", Lang.T("تغبيش"), () => AddHide(0)));
                    _assets.Children.Add(BigButton("", Lang.T("بكسلة"), () => AddHide(1)));
                    _assets.Children.Add(BigButton("", Lang.T("مربع أسود"), () => AddHide(2)));
                    break;
            }
        }

        private static Border BigButton(string glyph, string text, Action run)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            p.Children.Add(new TextBlock { Text = text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            var b = new Border
            {
                Background = TileBrush, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8),
                Child = p, Cursor = Cursors.Hand, BorderBrush = LineBrush, BorderThickness = new Thickness(1),
            };
            b.MouseEnter += (_, _) => b.BorderBrush = AccentBrush;
            b.MouseLeave += (_, _) => b.BorderBrush = LineBrush;
            b.MouseLeftButtonUp += (_, _) => run();
            return b;
        }

        private static Border Tile(UIElement content, Action run)
        {
            var b = new Border
            {
                Width = 113, Height = 70, Background = DeepBrush, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 8, 8),
                BorderBrush = LineBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ClipToBounds = true, Child = content,
            };
            b.MouseEnter += (_, _) => b.BorderBrush = AccentBrush;
            b.MouseLeave += (_, _) => b.BorderBrush = LineBrush;
            b.MouseLeftButtonUp += (_, _) => run();
            return b;
        }

        private static List<Func<TextLayer>> TextPresets() => new()
        {
            () => new TextLayer(),
            () => new TextLayer { Color = Color.FromRgb(0xFF, 0xD6, 0x00) },
            () => new TextLayer { Shadow = false, Box = true },
            () => new TextLayer { Shadow = false, Box = true, Color = Colors.Black, BoxColor = Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF) },
            () => new TextLayer { Color = Color.FromRgb(0xFF, 0x3B, 0x30) },
            () => new TextLayer { Font = "Segoe UI Black", Color = Colors.White },
            () => new TextLayer { Bold = false, Shadow = true, Font = "Georgia" },
            () => new TextLayer { Shadow = false, Box = true, Color = Colors.White, BoxColor = Color.FromArgb(0xF0, 0x0A, 0x84, 0xFF) },
        };

        private static BitmapSource? SmallBitmap(string path, int height)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelHeight = height;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        // ==== Opening ===============================================================================

        private void PickVideo()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("اختر المقطع"),
                Filter = Lang.T("المقاطع") + " (*.mp4;*.mov;*.mkv…)|" + string.Join(";", VideoExt.Select(x => "*" + x)),
            };
            if (dlg.ShowDialog(this) == true) _ = LoadAsync(dlg.FileName);
        }

        private async Task LoadAsync(string file)
        {
            if (_cts != null) return;   // saving
            if (Converter.FindFfmpeg() == null)
            {
                _status.Text = Lang.T("يحتاج FFmpeg أول. حمّله من صفحة معدّل المقاطع");
                return;
            }
            Pause();
            _status.Text = Lang.T("جاري فتح المقطع…");
            try
            {
                var info = await ProbeAsync(file);
                if (info.W <= 0 || info.H <= 0) throw new InvalidDataException("no video stream");
                int id = ++_loadId;
                _video = file;
                _dur = info.Duration > 0 ? info.Duration : 1;
                _vw = info.W; _vh = info.H; _angle = info.Angle; _hasAudio = info.Audio;
                _trimA = 0; _trimB = _dur;
                _muted = false; _origVol = 1;
                foreach (var l in _layers)
                {
                    _stage.Children.Remove(l.Frame);
                    if (l is AudioLayer a) try { a.Player?.Close(); } catch { }
                }
                _layers.Clear();
                _sel = null;
                _videoPeaks = null;
                _thumbs.Clear();
                _proxyTried = false;
                DeleteProxy();

                _stageRoot.Width = _vw; _stageRoot.Height = _vh;
                _videoBox.Width = _vw; _videoBox.Height = _vh;
                _stage.Width = _vw; _stage.Height = _vh;
                _media.Width = _vw; _media.Height = _vh; _media.LayoutTransform = Transform.Identity;
                SetSource(file);

                _tl.Pos = 0;
                _fileName.Text = $"{System.IO.Path.GetFileName(file)}  ·  {_vw}×{_vh}  ·  {Clock(_dur)}";
                _empty.Visibility = Visibility.Collapsed;
                _view.Visibility = Visibility.Visible;
                SetEnabled(true);
                _status.Text = Lang.T("اسحب طرفي المقطع في الشريط عشان تقصه، وأضف كتابة أو صور أو صوت من الأدوات.");
                _openOut.Visibility = Visibility.Collapsed;
                BuildProps();
                Seek(0);
                _tick.Start();
                await Dispatcher.InvokeAsync(() => _tl.Fit(), DispatcherPriority.Loaded);

                _ = MakeThumbsAsync(file, id);
                if (_hasAudio) _ = LoadVideoPeaksAsync(file, id);
            }
            catch (Exception ex)
            {
                CrashLog.Write("video editor open", ex);
                _status.Text = Lang.T("ما قدر يفتح المقطع. تأكد إنه ملف فيديو سليم");
            }
        }

        private async Task LoadVideoPeaksAsync(string file, int id)
        {
            try
            {
                var p = await PeaksAsync(file);
                if (id != _loadId) return;
                _videoPeaks = p;
                _tl.InvalidateVisual();
            }
            catch (Exception ex) { CrashLog.Write("video editor waves", ex); }
        }

        /// <summary>Small pictures of the video along its timeline (from its key frames only, so it's quick).</summary>
        private async Task MakeThumbsAsync(string file, int id)
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wibn-thumbs-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                int count = (int)Math.Clamp(Math.Ceiling(_dur / 2), 12, 90);
                double fps = count / Math.Max(0.1, _dur);
                // Long videos: only their key frames are read (much quicker); short ones may have just one key frame.
                var args = new List<string>();
                if (_dur > 180) args.AddRange(new[] { "-skip_frame", "nokey" });
                args.AddRange(new[]
                {
                    "-i", file, "-an", "-vf", $"fps={fps.ToString("0.#####", Inv)},scale=-2:80", "-q:v", "6",
                    System.IO.Path.Combine(dir, "%04d.jpg"),
                });
                await Converter.RunFfmpegAsync(args.ToArray(), null, CancellationToken.None);
                var files = Directory.GetFiles(dir, "*.jpg").OrderBy(f => f, StringComparer.Ordinal).ToList();
                if (files.Count == 0) return;
                var list = new List<BitmapSource>();
                foreach (var f in files)
                {
                    var b = SmallBitmap(f, 80);
                    if (b != null) list.Add(b);
                }
                if (id != _loadId || list.Count == 0) return;
                _thumbs.Clear();
                _thumbs.AddRange(list);
                _thumbStep = _dur / list.Count;
                _tl.InvalidateVisual();
            }
            catch (Exception ex) { CrashLog.Write("video editor thumbs", ex); }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        /// <summary>The sound's loudness, 100 values a second (0…1), for drawing its waves.</summary>
        private static async Task<float[]> PeaksAsync(string file)
        {
            string exe = Converter.FindFfmpeg() ?? throw new Converter.FfmpegMissingException();
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-v", "error", "-i", file, "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", "pipe:1" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            var peaks = new List<float>();
            await Task.Run(() =>
            {
                var s = p.StandardOutput.BaseStream;
                var buf = new byte[1 << 16];
                int carry = -1, count = 0, max = 0, n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    int i = 0;
                    if (carry >= 0) { Take((short)(carry | (buf[0] << 8))); i = 1; carry = -1; }
                    for (; i + 1 < n; i += 2) Take((short)(buf[i] | (buf[i + 1] << 8)));
                    if (i < n) carry = buf[i];
                }
                void Take(short v)
                {
                    int a = v == short.MinValue ? short.MaxValue : Math.Abs(v);
                    if (a > max) max = a;
                    if (++count == 80) { peaks.Add(max / 32768f); count = 0; max = 0; }
                }
            });
            await p.WaitForExitAsync();
            var arr = peaks.ToArray();
            float top = arr.Length > 0 ? arr.Max() : 0;
            if (top > 0)
            {
                float gain = Math.Min(4f, 0.95f / top);
                for (int i = 0; i < arr.Length; i++) arr[i] *= gain;
            }
            return arr;
        }

        private void SetSource(string file)
        {
            _previewFile = file;
            _media.Source = new Uri(file);
            _media.IsMuted = _muted;
            _media.Volume = Math.Min(1, _origVol);
            _media.Play();
            _media.Pause();
        }

        private void OnMediaOpened()
        {
            int nw = _media.NaturalVideoWidth, nh = _media.NaturalVideoHeight;
            // Phone videos are stored sideways with a "turn me" note. FFmpeg turns them when saving (and our size is
            // already the turned one); if the player didn't turn it, turn it here too.
            bool playerPortrait = nh > nw, ourPortrait = _vh > _vw;
            if (_previewFile == _video && Math.Abs(_angle % 180) == 90 && nw > 0 && playerPortrait != ourPortrait)
            {
                _media.Width = _vh; _media.Height = _vw;
                _media.LayoutTransform = new RotateTransform(_angle);
            }
            else
            {
                _media.Width = _vw; _media.Height = _vh;
                _media.LayoutTransform = Transform.Identity;
            }
            _media.Position = TimeSpan.FromSeconds(_tl.Pos);
        }

        /// <summary>Windows can't play this one (some MKV, WEBM, HEVC…): make a light MP4 copy just for the preview.</summary>
        private async Task OnMediaFailedAsync()
        {
            if (_video == null || _proxyTried) { _status.Text = Lang.T("ما قدر يعرض المقطع هنا، بس الحفظ يشتغل عادي"); return; }
            _proxyTried = true;
            string video = _video;
            string proxy = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wibn-preview-" + Guid.NewGuid().ToString("N") + ".mp4");
            _status.Text = Lang.T("يجهّز المعاينة…");
            _bar.Value = 0;
            _bar.Visibility = Visibility.Visible;
            try
            {
                await Converter.RunFfmpegAsync(new[]
                {
                    "-i", video, "-vf", "scale=-2:'min(720,ih)'", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "28",
                    "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", proxy,
                }, new Progress<double>(v => _bar.Value = v), CancellationToken.None);
                if (_video != video) { try { File.Delete(proxy); } catch { } return; }
                SetSource(proxy);   // FFmpeg already turned it; OnMediaOpened sees it's not the original and leaves it
                _status.Text = "";
            }
            catch (Exception ex)
            {
                CrashLog.Write("video editor preview", ex);
                try { File.Delete(proxy); } catch { }
                _status.Text = Lang.T("ما قدر يعرض المقطع هنا، بس الحفظ يشتغل عادي");
            }
            finally { _bar.Visibility = Visibility.Collapsed; }
        }

        private void DeleteProxy()
        {
            if (_previewFile != null && _previewFile != _video && _previewFile.Contains("wibn-preview-"))
            {
                string p = _previewFile;
                _previewFile = null;
                try { File.Delete(p); } catch { }
            }
        }

        private sealed record VideoInfo(double Duration, int W, int H, double Angle, bool Audio);

        private static async Task<VideoInfo> ProbeAsync(string file)
        {
            string exe = Converter.FindFfmpeg() ?? throw new Converter.FfmpegMissingException();
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-i", file }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();

            double dur = 0, angle = 0;
            int w = 0, h = 0;
            bool audio = false, gotAngle = false;
            foreach (var line in err.Split('\n'))
            {
                int i = line.IndexOf("Duration: ", StringComparison.Ordinal);
                if (i >= 0 && dur == 0 && line.Length >= i + 21 &&
                    TimeSpan.TryParse(line.Substring(i + 10, 11), Inv, out var d))
                    dur = d.TotalSeconds;
                if (w == 0 && line.Contains("Video: ") && !line.Contains("attached pic"))
                {
                    var m = Regex.Match(line, @"[ ,](\d{2,5})x(\d{2,5})[ ,\]]");
                    if (m.Success) { w = int.Parse(m.Groups[1].Value, Inv); h = int.Parse(m.Groups[2].Value, Inv); }
                }
                if (line.Contains("Audio: ")) audio = true;
                var r = Regex.Match(line, @"rotation of (-?[\d.]+) degrees");
                if (r.Success && !gotAngle) { angle = -double.Parse(r.Groups[1].Value, Inv); gotAngle = true; }
                var t = Regex.Match(line, @"^\s*rotate\s*:\s*(-?\d+)");
                if (t.Success && !gotAngle) { angle = double.Parse(t.Groups[1].Value, Inv); gotAngle = true; }
            }
            angle = ((Math.Round(angle) % 360) + 360) % 360;
            if (angle == 90 || angle == 270) (w, h) = (h, w);
            return new VideoInfo(dur, w, h, angle, audio);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            if (_video == null)
            {
                var v = files.FirstOrDefault(f => VideoExt.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()));
                if (v != null) _ = LoadAsync(v);
                return;
            }
            foreach (var f in files)
            {
                string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (ImageExt.Contains(ext)) AddImage(f);
                else if (AudioExt.Contains(ext)) _ = AddAudioAsync(f);
                else if (VideoExt.Contains(ext)) { _ = LoadAsync(f); return; }
            }
        }

        // ==== Playing ===============================================================================

        private void TogglePlay()
        {
            if (_playing) Pause(); else Play();
        }

        private void Play()
        {
            if (_video == null) return;
            double pos = _tl.Pos;
            if (pos < _trimA || pos >= _trimB - 0.05) Seek(_trimA);
            _media.Play();
            _playing = true;
            ((TextBlock)_play.Content).Text = "";
        }

        private void Pause()
        {
            if (!_playing) return;
            _media.Pause();
            _playing = false;
            StopSounds();
            ((TextBlock)_play.Content).Text = "";
            _tl.Pos = _media.Position.TotalSeconds;
        }

        private void StopSounds()
        {
            foreach (var a in _layers.OfType<AudioLayer>())
                if (a.On) { a.Player?.Pause(); a.On = false; }
        }

        private void Seek(double t)
        {
            t = Math.Clamp(t, 0, _dur);
            _media.Position = TimeSpan.FromSeconds(t);
            _tl.Pos = t;
            StopSounds();
            ShowTime(t);
        }

        /// <summary>From the timeline: the play head was dragged there.</summary>
        private void ScrubTo(double t)
        {
            bool was = _playing;
            if (was) Pause();
            Seek(t);
        }

        private void OnTick()
        {
            if (_video == null) return;
            double pos = _playing ? _media.Position.TotalSeconds : _tl.Pos;
            if (_playing)
            {
                if (pos >= _trimB - 0.02)
                {
                    Pause();
                    Seek(_trimA);
                    return;
                }
                _tl.Pos = pos;
                _tl.Follow();
                SyncSounds(pos);
            }
            ShowTime(pos);
        }

        private void ShowTime(double pos)
        {
            _time.Text = Clock(pos) + "  /  " + Clock(_dur);
            foreach (var l in _layers)
            {
                if (l is AudioLayer) continue;
                bool on = pos >= l.From - 0.001 && pos <= l.To + 0.001;
                l.Frame.Opacity = on ? 1 : l == _sel ? 0.35 : 0;
            }
        }

        private void SyncSounds(double pos)
        {
            foreach (var a in _layers.OfType<AudioLayer>())
            {
                if (a.Player == null) continue;
                double want = a.Offset + (pos - a.From);
                if (pos < a.From || pos >= a.To)
                {
                    if (a.On) { a.Player.Pause(); a.On = false; }
                    continue;
                }
                if (!a.On)
                {
                    a.Player.Position = TimeSpan.FromSeconds(want);
                    a.Player.Play();
                    a.On = true;
                }
                else if (Math.Abs(a.Player.Position.TotalSeconds - want) > 0.35)
                    a.Player.Position = TimeSpan.FromSeconds(want);
            }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (_video == null || Keyboard.FocusedElement is TextBox or ComboBox or Slider) return;
            switch (e.Key)
            {
                case Key.Space:
                    TogglePlay();
                    e.Handled = true;
                    break;
                case Key.Delete when _sel != null:
                    RemoveLayer(_sel);
                    e.Handled = true;
                    break;
                case Key.Left or Key.Right or Key.Up or Key.Down when _sel != null && _sel is not AudioLayer:
                    double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                    if (e.Key == Key.Left) _sel.X -= step;
                    if (e.Key == Key.Right) _sel.X += step;
                    if (e.Key == Key.Up) _sel.Y -= step;
                    if (e.Key == Key.Down) _sel.Y += step;
                    Place(_sel);
                    e.Handled = true;
                    break;
                case Key.Left or Key.Right:
                    Pause();
                    Seek(_tl.Pos + (e.Key == Key.Right ? 1 : -1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 0.04));
                    e.Handled = true;
                    break;
            }
        }

        // ==== Layers =================================================================================

        private abstract class Layer
        {
            public double X, Y, W, H, From, To;
            public readonly Grid Frame = new() { Cursor = Cursors.SizeAll, Background = Brushes.Transparent };
            public readonly Rectangle Outline = new() { Stroke = AccentBrush, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            public readonly Border Grip = new()
            {
                Background = Brushes.White, BorderBrush = AccentBrush, Cursor = Cursors.SizeNWSE,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
            };
            public abstract string Kind { get; }
            public abstract string Name { get; }
            public abstract string Glyph { get; }
            public abstract Color ClipColor { get; }
            public abstract Layer Copy();
        }

        private sealed class TextLayer : Layer
        {
            public string Text = "", Font = "Segoe UI";
            public double Size = 60;
            public Color Color = Colors.White, BoxColor = Color.FromArgb(0xA6, 0, 0, 0);
            public bool Bold = true, Box, Shadow = true;
            public override string Kind => Lang.T("كتابة");
            public override string Name => Text.Replace('\n', ' ');
            public override string Glyph => "";
            public override Color ClipColor => TextClip;
            public override Layer Copy() => new TextLayer { Text = Text, Font = Font, Size = Size, Color = Color, BoxColor = BoxColor, Bold = Bold, Box = Box, Shadow = Shadow, X = X + 20, Y = Y + 20, From = From, To = To };
        }

        private sealed class ImageLayer : Layer
        {
            public string Path = "";
            public BitmapSource? Bitmap, Thumb;
            public double Opacity = 1;
            public override string Kind => Lang.T("صورة");
            public override string Name => System.IO.Path.GetFileName(Path);
            public override string Glyph => "";
            public override Color ClipColor => ImageClip;
            public override Layer Copy() => new ImageLayer { Path = Path, Bitmap = Bitmap, Thumb = Thumb, Opacity = Opacity, X = X + 20, Y = Y + 20, W = W, H = H, From = From, To = To };
        }

        private sealed class HideLayer : Layer
        {
            public int Mode;            // 0 blur, 1 pixels, 2 black
            public double Strength = 0.6;
            public override string Kind => Lang.T("حجب");
            public override string Name => Mode switch { 1 => Lang.T("بكسلة"), 2 => Lang.T("مربع أسود"), _ => Lang.T("تغبيش") };
            public override string Glyph => "";
            public override Color ClipColor => HideClip;
            public override Layer Copy() => new HideLayer { Mode = Mode, Strength = Strength, X = X + 20, Y = Y + 20, W = W, H = H, From = From, To = To };
        }

        /// <summary>A sound over the video. From/To: where it plays on the video; Offset: where in the file it starts.</summary>
        private sealed class AudioLayer : Layer
        {
            public string Path = "";
            public double Volume = 1, Offset, Len;
            public MediaPlayer? Player;
            public bool On;
            public override string Kind => Lang.T("صوت");
            public override string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
            public override string Glyph => "";
            public override Color ClipColor => AudioClip;
            public override Layer Copy() => new AudioLayer { Path = Path, Volume = Volume, Offset = Offset, Len = Len, From = From, To = To };
        }

        /// <summary>The text as drawn on the stage, and as saved (the same element, made into a picture).</summary>
        private static Border MakeText(TextLayer t)
        {
            bool arabic = t.Text.Any(c => c >= 0x0600 && c <= 0x06FF || c >= 0xFB50 && c <= 0xFEFF);
            var tb = new TextBlock
            {
                Text = t.Text.Length == 0 ? " " : t.Text, FontFamily = new FontFamily(t.Font), FontSize = Math.Max(4, t.Size),
                Foreground = new SolidColorBrush(t.Color), FontWeight = t.Bold ? FontWeights.Bold : FontWeights.Normal,
                TextAlignment = TextAlignment.Center, FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            };
            if (t.Shadow)
                tb.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = t.Size * 0.18, ShadowDepth = Math.Max(1, t.Size * 0.05), Opacity = 0.85, Direction = 300 };
            double pad = t.Size * 0.22;
            return new Border
            {
                Child = tb, Padding = new Thickness(pad * 1.3, pad * 0.6, pad * 1.3, pad * 0.6),
                Background = t.Box ? new SolidColorBrush(t.BoxColor) : Brushes.Transparent,
                CornerRadius = new CornerRadius(t.Box ? t.Size * 0.2 : 0),
            };
        }

        /// <summary>(Re)makes what the layer shows on the stage.</summary>
        private void Refresh(Layer l)
        {
            FrameworkElement content;
            switch (l)
            {
                case TextLayer t:
                    var b = MakeText(t);
                    b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double cx = t.X + t.W / 2, cy = t.Y + t.H / 2;
                    bool first = t.W == 0;
                    t.W = Math.Ceiling(b.DesiredSize.Width);
                    t.H = Math.Ceiling(b.DesiredSize.Height);
                    if (!first) { t.X = cx - t.W / 2; t.Y = cy - t.H / 2; }   // grows from its middle
                    content = b;
                    break;
                case ImageLayer im:
                    content = new Image { Source = im.Bitmap, Stretch = Stretch.Fill, Opacity = im.Opacity };
                    break;
                case HideLayer h when h.Mode == 2:
                    content = new Rectangle { Fill = Brushes.Black };
                    break;
                case HideLayer h:
                    content = new Rectangle
                    {
                        Fill = new VisualBrush(_videoBox) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill },
                        Effect = new BlurEffect { Radius = 6 + 50 * h.Strength, KernelType = KernelType.Gaussian },
                    };
                    break;
                default: return;
            }
            content.IsHitTestVisible = false;
            l.Frame.Children.Clear();
            l.Frame.Children.Add(content);
            l.Frame.Children.Add(l.Outline);
            l.Frame.Children.Add(l.Grip);
            Place(l);
            _tl.InvalidateVisual();
        }

        private void Place(Layer l)
        {
            Canvas.SetLeft(l.Frame, l.X);
            Canvas.SetTop(l.Frame, l.Y);
            l.Frame.Width = Math.Max(1, l.W);
            l.Frame.Height = Math.Max(1, l.H);
            if (l is HideLayer { Mode: not 2 } && l.Frame.Children.Count > 0 && l.Frame.Children[0] is Rectangle { Fill: VisualBrush vb })
                vb.Viewbox = new Rect(l.X, l.Y, Math.Max(1, l.W), Math.Max(1, l.H));
        }

        private void AddLayer(Layer l)
        {
            l.From = 0;
            l.To = _dur;
            Put(l);
        }

        /// <summary>Puts a ready layer on the stage and timeline, on top, and selects it.</summary>
        private void Put(Layer l)
        {
            _layers.Add(l);
            if (l is not AudioLayer)
            {
                Hook(l);
                _stage.Children.Add(l.Frame);
                Refresh(l);
            }
            RescaleHandles();
            Select(l);
            _tl.ShowLayers();
        }

        private void Hook(Layer l)
        {
            l.Frame.MouseLeftButtonDown += (_, e) =>
            {
                Select(l);
                StartDrag(l, false, e.GetPosition(_stage));
                e.Handled = true;
            };
            l.Grip.MouseLeftButtonDown += (_, e) =>
            {
                Select(l);
                StartDrag(l, true, e.GetPosition(_stage));
                e.Handled = true;
            };
            l.Frame.MouseRightButtonUp += (_, e) =>
            {
                Select(l);
                ShowLayerMenu(l);
                e.Handled = true;
            };
        }

        private void AddText(Func<TextLayer>? preset)
        {
            if (_video == null) return;
            var t = preset?.Invoke() ?? new TextLayer();
            t.Text = Lang.T("اكتب هنا");
            t.Size = Math.Round(Math.Min(_vw, _vh) * 0.08);
            var b = MakeText(t);
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            t.X = (_vw - b.DesiredSize.Width) / 2;
            t.Y = _vh * 0.78 - b.DesiredSize.Height / 2;
            AddLayer(t);
            FocusTextBox();
        }

        private void PickImage()
        {
            if (_video == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("اختر الصورة"),
                Filter = Lang.T("الصور") + " (*.jpg;*.png;*.webp…)|" + string.Join(";", ImageExt.Select(x => "*" + x)),
            };
            if (dlg.ShowDialog(this) == true) AddImage(dlg.FileName);
        }

        private void AddImage(string path)
        {
            if (_video == null) return;
            BitmapImage bmp;
            try
            {
                bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;   // don't keep the file locked
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
            }
            catch
            {
                _status.Text = Lang.T("ما قدر يفتح الصورة");
                return;
            }
            double aspect = bmp.PixelWidth > 0 && bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 1;
            double w = Math.Min(_vw * 0.35, bmp.PixelWidth), h = w / aspect;
            if (h > _vh * 0.5) { h = _vh * 0.5; w = h * aspect; }
            AddLayer(new ImageLayer { Path = path, Bitmap = bmp, Thumb = SmallBitmap(path, 64), W = w, H = h, X = (_vw - w) / 2, Y = (_vh - h) / 2 });
            Remember(_recentImages, path);
            if (_tab == 1) BuildAssets();
        }

        private static void Remember(List<string> list, string path)
        {
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, path);
            if (list.Count > 12) list.RemoveAt(list.Count - 1);
        }

        private void AddHide(int mode)
        {
            if (_video == null) return;
            double w = _vw * 0.25, h = _vh * 0.18;
            AddLayer(new HideLayer { Mode = mode, W = w, H = h, X = (_vw - w) / 2, Y = (_vh - h) / 2 });
        }

        private void PickMusic()
        {
            if (_video == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("اختر ملف الصوت"),
                Filter = Lang.T("الصوت") + " (*.mp3;*.wav;*.m4a…)|" + string.Join(";", AudioExt.Concat(VideoExt).Select(x => "*" + x)),
            };
            if (dlg.ShowDialog(this) == true) _ = AddAudioAsync(dlg.FileName);
        }

        private async Task AddAudioAsync(string path)
        {
            if (_video == null) return;
            Pause();
            double len;
            try { len = await Converter.ProbeDurationAsync(path, CancellationToken.None); }
            catch { len = 0; }
            if (len <= 0) { _status.Text = Lang.T("ما قدر يفتح ملف الصوت"); return; }
            double from = Math.Clamp(_tl.Pos, 0, _dur);
            if (from >= _trimB - 0.2) from = _trimA;
            var a = new AudioLayer { Path = path, Len = len, From = from, To = Math.Min(from + len, Math.Max(_dur, from + 0.1)) };
            SetupPlayer(a);
            Put(a);
            Remember(_recentAudio, path);
            if (_tab == 2) BuildAssets();
            await LoadPeaksAsync(path);
        }

        private async Task LoadPeaksAsync(string path)
        {
            if (_peaks.ContainsKey(path)) return;
            try
            {
                _peaks[path] = Array.Empty<float>();   // (being made)
                _peaks[path] = await PeaksAsync(path);
                _tl.InvalidateVisual();
            }
            catch (Exception ex)
            {
                _peaks.Remove(path);
                CrashLog.Write("video editor waves", ex);
            }
        }

        private static void SetupPlayer(AudioLayer a)
        {
            try
            {
                a.Player = new MediaPlayer { Volume = Math.Min(1, a.Volume) };
                a.Player.Open(new Uri(a.Path));
            }
            catch { a.Player = null; }
        }

        private void RemoveLayer(Layer l)
        {
            _layers.Remove(l);
            if (l is AudioLayer a) { try { a.Player?.Close(); } catch { } a.Player = null; }
            else _stage.Children.Remove(l.Frame);
            if (_sel == l) _sel = null;
            BuildProps();
            _tl.ShowLayers();
        }

        /// <summary>Moves a picture/text/hiding layer to another place among them (higher = in front).</summary>
        private void MoveLayerTo(Layer l, int index)
        {
            int i = _layers.IndexOf(l);
            if (i < 0) return;
            index = Math.Clamp(index, 0, _layers.Count - 1);
            if (i == index) return;
            _layers.RemoveAt(i);
            _layers.Insert(index, l);
            foreach (var x in _layers) if (x is not AudioLayer) _stage.Children.Remove(x.Frame);
            foreach (var x in _layers) if (x is not AudioLayer) _stage.Children.Add(x.Frame);
            _tl.InvalidateVisual();
        }

        /// <summary>One step in front of (+1) or behind (-1) the next picture/text/hiding layer.</summary>
        private void MoveLayer(Layer l, int by)
        {
            var visuals = _layers.Where(x => x is not AudioLayer).ToList();
            int i = visuals.IndexOf(l), j = i + by;
            if (i < 0 || j < 0 || j >= visuals.Count) return;
            MoveLayerTo(l, _layers.IndexOf(visuals[j]));
        }

        private void DuplicateLayer(Layer l)
        {
            var c = l.Copy();
            if (c is AudioLayer a) { SetupPlayer(a); Put(a); return; }
            if (c is TextLayer) c.W = 0;   // measured again
            _layers.Add(c);
            Hook(c);
            _stage.Children.Add(c.Frame);
            Refresh(c);
            if (c is TextLayer) { c.X = l.X + 20; c.Y = l.Y + 20; Place(c); }
            RescaleHandles();
            Select(c);
            _tl.ShowLayers();
        }

        private void ShowLayerMenu(Layer l)
        {
            var visuals = _layers.Where(x => x is not AudioLayer).ToList();
            var entries = new List<GlassMenu.Entry> { new(Lang.T("كرّره"), "", () => DuplicateLayer(l)) };
            if (l is not AudioLayer)
            {
                entries.Add(new(Lang.T("قدّمه للأمام"), "", () => MoveLayer(l, 1)) { Enabled = visuals.IndexOf(l) < visuals.Count - 1 });
                entries.Add(new(Lang.T("رجّعه للخلف"), "", () => MoveLayer(l, -1)) { Enabled = visuals.IndexOf(l) > 0 });
            }
            entries.Add(GlassMenu.Entry.Line);
            entries.Add(new(Lang.T("احذف"), "", () => RemoveLayer(l)));
            try
            {
                var pt = System.Windows.Forms.Cursor.Position;
                new GlassMenu(entries).ShowAt(pt.X, pt.Y);
            }
            catch (Exception ex) { CrashLog.Write("video editor menu", ex); }
        }

        private void Select(Layer? l)
        {
            if (_sel == l) return;
            _sel = l;
            foreach (var x in _layers)
            {
                bool on = x == l;
                x.Outline.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                x.Grip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
            ShowTime(_tl.Pos);
            _tl.InvalidateVisual();
            BuildProps();
        }

        /// <summary>The selection's outline and grip keep the same size on screen, whatever the video's size.</summary>
        private void RescaleHandles()
        {
            double s = _view.ActualWidth > 0 ? Math.Min(_view.ActualWidth / _vw, _view.ActualHeight / _vh) : 1;
            if (s <= 0) s = 1;
            foreach (var l in _layers)
            {
                l.Outline.StrokeThickness = 2 / s;
                l.Outline.StrokeDashArray = new DoubleCollection { 4, 3 };
                l.Grip.Width = l.Grip.Height = 14 / s;
                l.Grip.BorderThickness = new Thickness(2 / s);
                l.Grip.CornerRadius = new CornerRadius(3 / s);
                l.Grip.Margin = new Thickness(0, 0, -7 / s, -7 / s);
            }
        }

        private void StartDrag(Layer l, bool resize, Point at)
        {
            _drag = l;
            _resizing = resize;
            _dragStart = at;
            _ox = l.X; _oy = l.Y; _ow = l.W; _oh = l.H;
            _osize = l is TextLayer t ? t.Size : 0;
            _stage.CaptureMouse();
        }

        private void DragLayer(Point p)
        {
            var l = _drag;
            if (l == null) return;
            double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
            if (!_resizing)
            {
                l.X = _ox + dx;
                l.Y = _oy + dy;
                Place(l);
                return;
            }
            switch (l)
            {
                case TextLayer t:
                    double ratio = Math.Max(0.1, (_oh + dy) / Math.Max(1, _oh));
                    t.Size = Math.Clamp(Math.Round(_osize * ratio), 8, 600);
                    t.W = 0;        // measured again, keeping the top-left corner
                    Refresh(t);
                    t.X = _ox; t.Y = _oy;
                    Place(t);
                    UpdateSizeSlider(t.Size);
                    break;
                case ImageLayer im:
                    double aspect = _ow / Math.Max(1, _oh);
                    double w = Math.Max(16, _ow + Math.Max(dx, dy * aspect));
                    im.W = w;
                    im.H = w / aspect;
                    Place(im);
                    break;
                default:
                    l.W = Math.Max(16, _ow + dx);
                    l.H = Math.Max(16, _oh + dy);
                    Place(l);
                    break;
            }
        }

        private void EndDrag()
        {
            if (_drag == null) return;
            _drag = null;
            _stage.ReleaseMouseCapture();
        }

        // ==== The settings (right) ===================================================================

        private Slider? _sizeSlider;
        private TextBox? _textBox;

        private void UpdateSizeSlider(double v)
        {
            if (_sizeSlider != null) _sizeSlider.Value = v;
        }

        private void FocusTextBox()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_textBox == null) return;
                _textBox.Focus();
                _textBox.SelectAll();
            }));
        }

        private void BuildProps()
        {
            _props.Children.Clear();
            _sizeSlider = null;
            _textBox = null;
            _trimText = null;
            _whenText = null;
            if (_video == null)
            {
                _props.Children.Add(Muted(Lang.T("هنا تطلع خيارات المقطع والصوت وكل شي تضيفه.")));
                return;
            }
            if (_sel != null) { BuildLayerProps(_sel); return; }

            Header("", Lang.T("المقطع"));
            _trimText = Muted("");
            _props.Children.Add(_trimText);
            UpdateTrimText();
            _props.Children.Add(Row2(
                Small(Lang.T("البداية من هنا"), () => SetTrim(_tl.Pos, _trimB)),
                Small(Lang.T("النهاية هنا"), () => SetTrim(_trimA, _tl.Pos))));
            _props.Children.Add(Small(Lang.T("رجّعه كامل"), () => SetTrim(0, _dur)));

            Section(Lang.T("صوت المقطع"));
            if (_hasAudio)
            {
                var sw = new CheckBox { Style = St("Switch"), IsChecked = !_muted };
                sw.Checked += (_, _) => SetMuted(false);
                sw.Unchecked += (_, _) => SetMuted(true);
                _props.Children.Add(Labeled(Lang.T("صوت المقطع الأصلي"), sw));
                if (!_muted)
                    _props.Children.Add(VolumeSlider(Lang.T("علو صوت المقطع"), _origVol, v => { _origVol = v; _media.Volume = Math.Min(1, v); }));
            }
            else _props.Children.Add(Muted(Lang.T("المقطع ما فيه صوت.")));

            Section("");
            _props.Children.Add(Muted(Lang.T("اختر أي طبقة في الشريط تحت عشان تعدّلها.")));
        }

        private void SetMuted(bool muted)
        {
            _muted = muted;
            _media.IsMuted = muted;
            _tl.InvalidateVisual();
            if (_sel == null) BuildProps();
        }

        private void Header(string glyph, string title)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            d.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            d.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            _props.Children.Add(d);
        }

        private void BuildLayerProps(Layer l)
        {
            var back = Small(Lang.T("رجوع"), () => Select(null));
            _props.Children.Add(back);
            Header(l.Glyph, l.Kind);

            switch (l)
            {
                case TextLayer t:
                    _textBox = new TextBox
                    {
                        Text = t.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontSize = 15,
                        Background = DeepBrush, Foreground = Res("Fg"), CaretBrush = Res("Fg"), BorderBrush = LineBrush,
                        Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10),
                    };
                    _textBox.TextChanged += (_, _) => { t.Text = _textBox.Text; Refresh(t); };
                    _props.Children.Add(_textBox);

                    var fonts = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
                    var fontBox = new ComboBox { ItemsSource = fonts, SelectedItem = fonts.Contains(t.Font) ? t.Font : null, MaxDropDownHeight = 360 };
                    fontBox.SelectionChanged += (_, _) => { if (fontBox.SelectedItem is string f) { t.Font = f; Refresh(t); } };
                    _props.Children.Add(Labeled(Lang.T("الخط"), fontBox, stack: true));

                    _sizeSlider = new Slider { Minimum = 8, Maximum = Math.Max(200, Math.Round(_vh * 0.4)), Value = t.Size };
                    var sizeText = Muted(((int)t.Size).ToString(Inv));
                    _sizeSlider.ValueChanged += (_, _) =>
                    {
                        sizeText.Text = ((int)_sizeSlider.Value).ToString(Inv);
                        if (Math.Abs(t.Size - _sizeSlider.Value) < 0.5) return;
                        t.Size = Math.Round(_sizeSlider.Value);
                        Refresh(t);
                    };
                    _props.Children.Add(Labeled(Lang.T("حجم الخط"), sizeText));
                    _props.Children.Add(_sizeSlider);

                    _props.Children.Add(SubLabel(Lang.T("اللون")));
                    _props.Children.Add(ColorRow(t.Color, c => { t.Color = c; Refresh(t); }));

                    _props.Children.Add(Check(Lang.T("عريض"), t.Bold, v => { t.Bold = v; Refresh(t); }));
                    _props.Children.Add(Check(Lang.T("ظل"), t.Shadow, v => { t.Shadow = v; Refresh(t); }));
                    _props.Children.Add(Check(Lang.T("خلفية وراه"), t.Box, v => { t.Box = v; Refresh(t); BuildProps(); }));
                    if (t.Box)
                    {
                        _props.Children.Add(SubLabel(Lang.T("لون الخلفية")));
                        _props.Children.Add(ColorRow(Color.FromRgb(t.BoxColor.R, t.BoxColor.G, t.BoxColor.B),
                            c => { t.BoxColor = Color.FromArgb(t.BoxColor.A, c.R, c.G, c.B); Refresh(t); }));
                        _props.Children.Add(VolumeSlider(Lang.T("شفافية الخلفية"), t.BoxColor.A / 255.0, v =>
                        {
                            t.BoxColor = Color.FromArgb((byte)Math.Round(v * 255), t.BoxColor.R, t.BoxColor.G, t.BoxColor.B);
                            Refresh(t);
                        }, max: 1));
                    }
                    break;

                case ImageLayer im:
                    _props.Children.Add(new TextBlock { Text = im.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8) });
                    _props.Children.Add(VolumeSlider(Lang.T("الشفافية"), im.Opacity, v => { im.Opacity = v; Refresh(im); }, max: 1));
                    _props.Children.Add(Muted(Lang.T("اسحب الزاوية عشان تكبرها أو تصغرها.")));
                    break;

                case HideLayer h:
                    var mode = new ComboBox { ItemsSource = new[] { Lang.T("تغبيش"), Lang.T("بكسلة"), Lang.T("مربع أسود") }, SelectedIndex = h.Mode };
                    mode.SelectionChanged += (_, _) => { h.Mode = mode.SelectedIndex; Refresh(h); BuildProps(); };
                    _props.Children.Add(Labeled(Lang.T("نوع الحجب"), mode, stack: true));
                    if (h.Mode != 2)
                        _props.Children.Add(VolumeSlider(Lang.T("القوة"), h.Strength, v => { h.Strength = v; Refresh(h); }, max: 1));
                    if (h.Mode == 1) _props.Children.Add(Muted(Lang.T("المعاينة تبينه مغبّش، والمحفوظ يطلع مربعات.")));
                    break;

                case AudioLayer a:
                    _props.Children.Add(new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8) });
                    _props.Children.Add(VolumeSlider(Lang.T("علو الصوت"), a.Volume, v =>
                    {
                        a.Volume = v;
                        if (a.Player != null) a.Player.Volume = Math.Min(1, v);
                        _tl.InvalidateVisual();
                    }));
                    var from = SmallField(Clock(a.Offset));
                    from.LostKeyboardFocus += (_, _) =>
                    {
                        if (TryParseTime(from.Text, out double s))
                        {
                            double len = a.To - a.From;
                            a.Offset = Math.Clamp(s, 0, Math.Max(0, a.Len - 0.1));
                            a.To = a.From + Math.Min(len, a.Len - a.Offset);
                            UpdateWhen(a);
                        }
                        from.Text = Clock(a.Offset);
                    };
                    from.KeyDown += (_, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
                    _props.Children.Add(Labeled(Lang.T("يبدأ من ثانية كم في الصوت"), from));
                    _props.Children.Add(Muted(Lang.T("اسحب طرف الطبقة في الشريط عشان تقصها، واسحبها كلها عشان تغيّر وقتها.")));
                    break;
            }

            // ---- When it shows / plays
            Section(l is AudioLayer ? Lang.T("متى يشتغل") : Lang.T("متى يطلع"));
            _whenText = Muted("");
            _props.Children.Add(_whenText);
            UpdateWhen(l);
            _props.Children.Add(Row2(
                Small(Lang.T("يبدأ من هنا"), () =>
                {
                    if (l is AudioLayer) { double len = l.To - l.From; l.From = _tl.Pos; l.To = l.From + len; }
                    else l.From = Math.Min(_tl.Pos, l.To - 0.1);
                    UpdateWhen(l);
                }),
                Small(Lang.T("ينتهي هنا"), () =>
                {
                    double max = l is AudioLayer au ? au.From + au.Len - au.Offset : _dur;
                    l.To = Math.Clamp(_tl.Pos, l.From + 0.1, max);
                    UpdateWhen(l);
                })));
            if (l is not AudioLayer)
                _props.Children.Add(Small(Lang.T("طول المقطع"), () => { l.From = 0; l.To = _dur; UpdateWhen(l); }));

            Section("");
            var del = new Button { Style = St("DangerButton"), Content = Lang.T("احذف"), Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Left };
            del.Click += (_, _) => RemoveLayer(l);
            _props.Children.Add(Row2(Small(Lang.T("كرّره"), () => DuplicateLayer(l)), del));
        }

        /// <summary>A layer's time changed (here or on the timeline).</summary>
        private void UpdateWhen(Layer l)
        {
            if (_whenText != null && l == _sel) _whenText.Text = Lang.F("من {0} إلى {1}", Clock(l.From), Clock(l.To));
            if (l is AudioLayer a && a.On) { a.Player?.Pause(); a.On = false; }   // resynced next tick
            ShowTime(_tl.Pos);
            _tl.InvalidateVisual();
        }

        private FrameworkElement ColorRow(Color now, Action<Color> set)
        {
            var colors = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            Color[] quick =
            {
                Colors.White, Colors.Black, Color.FromRgb(0xFF, 0xD6, 0x00), Color.FromRgb(0xFF, 0x3B, 0x30),
                Color.FromRgb(0x34, 0xC7, 0x59), Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0xAF, 0x52, 0xDE), Color.FromRgb(0xFF, 0x95, 0x00),
            };
            foreach (var c in quick) colors.Children.Add(Swatch(c, c == now, () => { set(c); BuildProps(); }));
            var more = new Button { Style = St("FlatButton"), Content = Lang.T("لون ثاني…"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
            more.Click += (_, _) =>
            {
                var c = ColorPickerWindow.Ask(now, new WindowInteropHelper(this).Handle);
                if (c != null) { set(c.Value); BuildProps(); }
            };
            colors.Children.Add(more);
            return colors;
        }

        private void SetTrim(double a, double b)
        {
            Pause();
            a = Math.Clamp(a, 0, _dur);
            b = Math.Clamp(b, 0, _dur);
            if (b - a < 0.2) { if (a + 0.2 <= _dur) b = a + 0.2; else a = b - 0.2; }
            _trimA = a;
            _trimB = b;
            UpdateTrimText();
            _tl.InvalidateVisual();
        }

        private void UpdateTrimText()
        {
            if (_trimText != null)
                _trimText.Text = Lang.F("من {0} إلى {1} (الطول {2})", Clock(_trimA), Clock(_trimB), Clock(_trimB - _trimA));
        }

        // ---- Small builders
        private void Section(string title)
        {
            _props.Children.Add(new TextBlock
            {
                Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _props.Children.Count == 0 ? 0 : 16, 0, 8),
            });
        }

        private static TextBlock SubLabel(string text) => new() { Text = text, Foreground = Res("Muted"), Margin = new Thickness(0, 8, 0, 6) };

        private static TextBlock Muted(string text) => new()
        {
            Text = text, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        };

        private static Button Small(string text, Action run)
        {
            var b = new Button { Style = St("FlatButton"), Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => run();
            return b;
        }

        private static WrapPanel Row2(params UIElement[] items)
        {
            var w = new WrapPanel();
            foreach (var i in items) w.Children.Add(i);
            return w;
        }

        private static FrameworkElement Labeled(string label, FrameworkElement control, bool stack = false)
        {
            if (stack)
            {
                var s = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                s.Children.Add(new TextBlock { Text = label, Foreground = Res("Muted"), Margin = new Thickness(0, 0, 0, 4) });
                s.Children.Add(control);
                return s;
            }
            var d = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            DockPanel.SetDock(control, Dock.Right);
            control.VerticalAlignment = VerticalAlignment.Center;
            d.Children.Add(control);
            d.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            return d;
        }

        private static FrameworkElement VolumeSlider(string label, double value, Action<double> set, double max = 2)
        {
            var pct = new TextBlock { Foreground = Res("Muted"), Text = Math.Round(value * 100) + "%" };
            var slider = new Slider { Minimum = 0, Maximum = max, Value = value, SmallChange = 0.05, LargeChange = 0.1 };
            slider.ValueChanged += (_, _) =>
            {
                pct.Text = Math.Round(slider.Value * 100) + "%";
                set(slider.Value);
            };
            var s = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            s.Children.Add(Labeled(label, pct));
            s.Children.Add(slider);
            return s;
        }

        private static CheckBox Check(string text, bool value, Action<bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 3, 0, 3) };
            c.Checked += (_, _) => set(true);
            c.Unchecked += (_, _) => set(false);
            return c;
        }

        private static TextBox SmallField(string text) => new()
        {
            Text = text, Width = 80, Background = DeepBrush, Foreground = Res("Fg"), CaretBrush = Res("Fg"), BorderBrush = LineBrush,
            Padding = new Thickness(6, 4, 6, 4), FlowDirection = FlowDirection.LeftToRight, HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        private static Border Swatch(Color c, bool on, Action pick)
        {
            var b = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, 6, 6),
                BorderBrush = on ? AccentBrush : Frozen(Color.FromRgb(0x55, 0x58, 0x5F)), BorderThickness = new Thickness(on ? 3 : 1),
                Cursor = Cursors.Hand,
            };
            b.MouseLeftButtonUp += (_, _) => pick();
            return b;
        }

        private void SyncBars()
        {
            double vw = _tl.ViewWidth, maxX = Math.Max(0, _tl.ContentWidth - vw);
            _hbar.Maximum = maxX;
            _hbar.ViewportSize = vw;
            _hbar.LargeChange = vw * 0.8;
            _hbar.SmallChange = 40;
            _hbar.Value = _tl.ScrollX;
            _hbar.Visibility = maxX > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            double vh = Math.Max(1, _tl.ActualHeight - TimelineView.RulerH), maxY = Math.Max(0, _tl.ContentHeight - _tl.ActualHeight);
            _vbar.Maximum = maxY;
            _vbar.ViewportSize = vh;
            _vbar.LargeChange = vh * 0.8;
            _vbar.SmallChange = 30;
            _vbar.Value = _tl.ScrollY;
            _vbar.Visibility = maxY > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            _syncingZoom = true;
            _zoom.Value = _tl.ZoomValue;
            _syncingZoom = false;
        }

        // ==== Saving =================================================================================

        private async Task SaveAsync()
        {
            if (_video == null || _cts != null) return;
            if (Converter.FindFfmpeg() == null) { _status.Text = Lang.T("يحتاج FFmpeg أول. حمّله من صفحة معدّل المقاطع"); return; }
            Pause();
            string dir = System.IO.Path.GetDirectoryName(_video)!;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = Lang.T("احفظ المقطع"),
                Filter = "MP4 (*.mp4)|*.mp4",
                InitialDirectory = dir,
                FileName = System.IO.Path.GetFileName(Converter.UniquePath(System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(_video) + "-edit.mp4"))),
            };
            if (dlg.ShowDialog(this) != true) return;
            string outPath = dlg.FileName;
            if (string.Equals(System.IO.Path.GetFullPath(outPath), System.IO.Path.GetFullPath(_video), StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = Lang.T("اختر اسم ثاني، ما يصير تحفظ فوق المقطع الأصلي وهو مفتوح");
                return;
            }

            var temps = new List<string>();
            _cts = new CancellationTokenSource();
            _save.IsEnabled = false;
            _cancel.Visibility = Visibility.Visible;
            _openOut.Visibility = Visibility.Collapsed;
            _bar.Value = 0;
            _bar.Visibility = Visibility.Visible;
            _status.Text = Lang.T("جاري الحفظ…");
            try
            {
                var (args, len) = BuildArgs(outPath, temps);
                await Converter.RunFfmpegAsync(args.ToArray(), new Progress<double>(v => _bar.Value = v), _cts.Token, len);
                _lastOut = outPath;
                _status.Text = Lang.F("✓ انحفظ: {0}", System.IO.Path.GetFileName(outPath));
                _openOut.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(outPath); } catch { }
                _status.Text = Lang.T("انلغى");
            }
            catch (Exception ex)
            {
                try { File.Delete(outPath); } catch { }
                CrashLog.Write("video editor save", ex);
                _status.Text = Lang.T("ما قدر يحفظ المقطع. جرّب مرة ثانية، ولو تكرر شيل آخر شي أضفته");
            }
            finally
            {
                foreach (var t in temps) try { File.Delete(t); } catch { }
                _cts.Dispose();
                _cts = null;
                _save.IsEnabled = true;
                _bar.Visibility = Visibility.Collapsed;
                _cancel.Visibility = Visibility.Collapsed;
            }
        }

        private static string N(double v) => v.ToString("0.###", Inv);

        /// <summary>FFmpeg's arguments: the cut video, each layer laid on it in order, the sounds mixed.</summary>
        private (List<string> Args, double Length) BuildArgs(string outPath, List<string> temps)
        {
            double a = _trimA, len = Math.Max(0.1, _trimB - _trimA);
            var args = new List<string> { "-ss", N(a), "-t", N(len), "-i", _video! };
            var f = new List<string>();
            string cur = "0:v";
            int input = 1, k = 0;

            foreach (var l in _layers)
            {
                if (l is AudioLayer) continue;
                double from = Math.Max(0, l.From - a), to = Math.Min(len, l.To - a);
                if (to <= from) continue;
                string en = $"enable='between(t,{N(from)},{N(to)})'";
                int x = (int)Math.Round(l.X), y = (int)Math.Round(l.Y);
                int w = Math.Max(2, (int)Math.Round(l.W)), h = Math.Max(2, (int)Math.Round(l.H));
                string next = "v" + (++k);
                switch (l)
                {
                    case TextLayer t:
                        if (string.IsNullOrWhiteSpace(t.Text)) { k--; continue; }
                        string png = RenderText(t);
                        temps.Add(png);
                        args.AddRange(new[] { "-i", png });
                        f.Add($"[{cur}][{input}:v]overlay={x}:{y}:{en}[{next}]");
                        input++;
                        break;
                    case ImageLayer im:
                        args.AddRange(new[] { "-i", im.Path });
                        string alpha = im.Opacity < 0.999 ? $",colorchannelmixer=aa={N(im.Opacity)}" : "";
                        f.Add($"[{input}:v]scale={w}:{h},format=rgba{alpha}[i{k}]");
                        f.Add($"[{cur}][i{k}]overlay={x}:{y}:{en}[{next}]");
                        input++;
                        break;
                    case HideLayer hd:
                        int x0 = Math.Max(0, x) & ~1, y0 = Math.Max(0, y) & ~1;
                        int x1 = Math.Min(_vw, x + w), y1 = Math.Min(_vh, y + h);
                        int cw = (x1 - x0) & ~1, ch = (y1 - y0) & ~1;
                        if (cw < 8 || ch < 8) { k--; continue; }
                        if (hd.Mode == 2)
                        {
                            f.Add($"[{cur}]drawbox=x={x0}:y={y0}:w={cw}:h={ch}:color=black:t=fill:{en}[{next}]");
                        }
                        else
                        {
                            string fx;
                            if (hd.Mode == 1)
                            {
                                int block = Math.Max(4, (int)Math.Round(Math.Min(_vw, _vh) * (0.012 + 0.05 * hd.Strength)));
                                fx = $"scale={Math.Max(1, cw / block)}:{Math.Max(1, ch / block)}:flags=area,scale={cw}:{ch}:flags=neighbor";
                            }
                            else
                            {
                                int small = Math.Min(cw, ch);
                                int r = Math.Clamp((int)Math.Round(small * (0.05 + 0.2 * hd.Strength)), 1, Math.Max(1, small / 2 - 1));
                                int cr = Math.Clamp(r / 2, 1, Math.Max(1, small / 4 - 1));
                                fx = $"boxblur=luma_radius={r}:luma_power=3:chroma_radius={cr}:chroma_power=3";
                            }
                            f.Add($"[{cur}]split[s{k}][c{k}]");
                            f.Add($"[c{k}]crop={cw}:{ch}:{x0}:{y0},{fx}[b{k}]");
                            f.Add($"[s{k}][b{k}]overlay={x0}:{y0}:{en}[{next}]");
                        }
                        break;
                }
                cur = next;
            }
            f.Add($"[{cur}]scale=trunc(iw/2)*2:trunc(ih/2)*2,setsar=1,format=yuv420p[vout]");

            // ---- Sound: the video's own, and every sound layer, each in its place; mixed over a silent track as long
            // as the video (so the mix always lasts exactly as long, whoever starts or stops first).
            const string Fmt = "aformat=sample_rates=48000:channel_layouts=stereo";
            var mix = new List<string>();
            if (_hasAudio && !_muted)
            {
                f.Add($"[0:a]volume={N(_origVol)},{Fmt}[a0]");
                mix.Add("[a0]");
            }
            int m = 0;
            foreach (var s in _layers.OfType<AudioLayer>())
            {
                double start = Math.Max(s.From, a), end = Math.Min(s.To, _trimB);
                if (end - start < 0.05) continue;
                double skip = s.Offset + (start - s.From);
                if (skip > 0.001) args.AddRange(new[] { "-ss", N(skip) });
                args.AddRange(new[] { "-i", s.Path });
                int ms = (int)Math.Round((start - a) * 1000);
                f.Add($"[{input}:a]atrim=duration={N(end - start)},asetpts=PTS-STARTPTS,volume={N(s.Volume)},{Fmt},adelay={ms}|{ms}[m{++m}]");
                mix.Add($"[m{m}]");
                input++;
            }
            string? aout = null;
            if (mix.Count == 1 && mix[0] == "[a0]") aout = "[a0]";
            else if (mix.Count > 0)
            {
                args.AddRange(new[] { "-f", "lavfi", "-t", N(len), "-i", "anullsrc=r=48000:cl=stereo" });
                f.Add($"[{input}:a]{string.Join("", mix)}amix=inputs={mix.Count + 1}:duration=first:dropout_transition=0:normalize=0[aout]");
                aout = "[aout]";
                input++;
            }

            args.AddRange(new[] { "-filter_complex", string.Join(";", f), "-map", "[vout]" });
            if (aout != null) args.AddRange(new[] { "-map", aout, "-c:a", "aac", "-b:a", "192k" });
            else args.Add("-an");
            args.AddRange(new[]
            {
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-profile:v", "high",
                "-t", N(len), "-movflags", "+faststart", outPath,
            });
            return (args, len);
        }

        /// <summary>The text drawn as a see-through PNG, exactly as it shows on the stage.</summary>
        private static string RenderText(TextLayer t)
        {
            var b = MakeText(t);
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            b.Arrange(new Rect(b.DesiredSize));
            b.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(b.DesiredSize.Width)), h = Math.Max(1, (int)Math.Ceiling(b.DesiredSize.Height));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(b);
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wibn-text-" + Guid.NewGuid().ToString("N") + ".png");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
            return path;
        }

        // ==== Bits ===================================================================================

        private static string Clock(double s)
        {
            if (s < 0) s = 0;
            var t = TimeSpan.FromSeconds(s);
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}"
                : $"{t.Minutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
        }

        /// <summary>"83", "1:23" or "1:23.5" → seconds.</summary>
        private static bool TryParseTime(string text, out double seconds)
        {
            seconds = 0;
            var parts = text.Trim().Replace('،', ',').Replace(',', '.').Split(':');
            if (parts.Length is < 1 or > 3) return false;
            foreach (var p in parts)
            {
                if (!double.TryParse(p, NumberStyles.Float, Inv, out double v) || v < 0) return false;
                seconds = seconds * 60 + v;
            }
            return true;
        }

        private void DarkTitle()
        {
            try
            {
                int on = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
            }
            catch { }
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // ==== The timeline ===========================================================================

        /// <summary>
        /// The tracks: a ruler with the play head; one track per picture/text/hiding layer (the top one in front);
        /// the video itself (its pictures and its sound's waves, the cut handles at its two ends); one track per
        /// sound, with its waves. Drawn by hand (fast with many clips); time runs left to right in any language.
        /// </summary>
        private sealed class TimelineView : FrameworkElement
        {
            public const double HeaderW = 118, RulerH = 28;
            private const double Lead = 16, RowOverlay = 34, RowMain = 70, RowAudio = 46, Gap = 6, MaxPps = 400;

            private static readonly Brush Bg = Frozen(Color.FromRgb(0x1A, 0x1B, 0x1E));
            private static readonly Brush HeaderBg = Frozen(Color.FromRgb(0x23, 0x24, 0x28));
            private static readonly Brush RowBg = Frozen(Color.FromRgb(0x20, 0x21, 0x25));
            private static readonly Brush Tick = Frozen(Color.FromRgb(0x6A, 0x6D, 0x75));
            private static readonly Brush TickText = Frozen(Color.FromRgb(0x9A, 0x9D, 0xA5));
            private static readonly Brush Dim = Frozen(Color.FromArgb(0xB0, 0x10, 0x10, 0x12));
            private static readonly Brush Label = Frozen(Color.FromRgb(0xF2, 0xF3, 0xF5));
            private static readonly Brush Faint = Frozen(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF));
            private static readonly Pen SelPen = FrozenPen(Brushes.White, 2);
            private static readonly Pen EdgePen = FrozenPen(Frozen(Color.FromArgb(0x40, 0, 0, 0)), 1);
            private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            private static readonly Typeface Icons = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            private static Pen FrozenPen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }

            private readonly VideoEditorWindow _ed;
            public double Pps = 50, ScrollX, ScrollY;
            private double _pos;
            public event Action? ViewChanged;

            private enum DragKind { None, Scrub, TrimA, TrimB, Move, Left, Right }
            private DragKind _drag;
            private Layer? _dl;
            private double _grab, _o1, _o2, _o3;

            private readonly record struct Row(Layer? L, int Kind, double Y, double H);   // Kind 0 picture/text/hiding, 1 video, 2 sound

            public TimelineView(VideoEditorWindow ed)
            {
                _ed = ed;
                ClipToBounds = true;
                Focusable = false;
                SizeChanged += (_, _) => { ClampScroll(); ViewChanged?.Invoke(); };
            }

            public double Pos { get => _pos; set { _pos = value; InvalidateVisual(); } }
            public double ViewWidth => Math.Max(1, ActualWidth - HeaderW);
            public double ContentWidth => 2 * Lead + Math.Max(0.1, _ed._dur) * 1.06 * Pps;
            public double ContentHeight => RulerH + 10 + Rows(0).Sum(r => r.H + Gap) + 10;
            private double FitPps => Math.Max(0.5, (ViewWidth - 2 * Lead) / (Math.Max(0.1, _ed._dur) * 1.06));
            private double MinPps => FitPps * 0.6;

            public double X(double t) => HeaderW + Lead + t * Pps - ScrollX;
            public double T(double x) => (x - HeaderW - Lead + ScrollX) / Pps;

            /// <summary>The zoom as 0…100 (for the slider), logarithmic between the smallest and the biggest.</summary>
            public double ZoomValue => Math.Clamp(100 * Math.Log(Pps / MinPps) / Math.Log(MaxPps / MinPps), 0, 100);

            public void ZoomTo(double v)
            {
                double pps = MinPps * Math.Pow(MaxPps / MinPps, Math.Clamp(v, 0, 100) / 100);
                double anchor = Math.Clamp(X(_pos), HeaderW, ActualWidth);
                ZoomAt(pps, anchor, fromSlider: true);
            }

            private void ZoomAt(double pps, double atX, bool fromSlider = false)
            {
                double t = T(atX);
                Pps = Math.Clamp(pps, MinPps, MaxPps);
                ScrollX = HeaderW + Lead + t * Pps - atX;
                ClampScroll();
                if (!fromSlider) ViewChanged?.Invoke(); else ViewChangedNoZoom();
                InvalidateVisual();
            }

            private void ViewChangedNoZoom() => ViewChanged?.Invoke();

            public void Fit()
            {
                Pps = FitPps;
                ScrollX = 0;
                ClampScroll();
                ViewChanged?.Invoke();
                InvalidateVisual();
            }

            /// <summary>New or removed layers: room for them, and the view keeps its place.</summary>
            public void ShowLayers()
            {
                ClampScroll();
                ViewChanged?.Invoke();
                InvalidateVisual();
            }

            /// <summary>While playing: the page turns when the play head reaches the edge.</summary>
            public void Follow()
            {
                double x = X(_pos);
                if (x > ActualWidth - 30 || x < HeaderW)
                {
                    ScrollX = Math.Max(0, _pos * Pps + Lead - 40);
                    ClampScroll();
                    ViewChanged?.Invoke();
                }
            }

            private void ClampScroll()
            {
                ScrollX = Math.Clamp(ScrollX, 0, Math.Max(0, ContentWidth - ViewWidth));
                ScrollY = Math.Clamp(ScrollY, 0, Math.Max(0, ContentHeight - ActualHeight));
            }

            private List<Row> Rows(double scrollY)
            {
                var rows = new List<Row>();
                double y = RulerH + 10 - scrollY;
                var visuals = _ed._layers.Where(l => l is not AudioLayer).ToList();
                for (int i = visuals.Count - 1; i >= 0; i--) { rows.Add(new Row(visuals[i], 0, y, RowOverlay)); y += RowOverlay + Gap; }
                rows.Add(new Row(null, 1, y, RowMain)); y += RowMain + Gap;
                foreach (var a in _ed._layers.OfType<AudioLayer>()) { rows.Add(new Row(a, 2, y, RowAudio)); y += RowAudio + Gap; }
                return rows;
            }

            private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

            private FormattedText Text(string s, double size, Brush b, bool bold = false, double maxW = 0)
            {
                var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, b, Dpi);
                if (maxW > 0) { ft.MaxTextWidth = Math.Max(1, maxW); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
                return ft;
            }

            private FormattedText Glyph(string g, double size, Brush b) =>
                new(g, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Icons, size, b, Dpi);

            // ---- Drawing

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));
                if (_ed._video == null || w <= HeaderW + 10) return;
                double dur = _ed._dur;

                var rows = Rows(ScrollY);
                dc.PushClip(new RectangleGeometry(new Rect(0, RulerH, w, Math.Max(0, h - RulerH))));
                foreach (var r in rows)
                {
                    if (r.Y + r.H < RulerH || r.Y > h) continue;
                    dc.DrawRectangle(RowBg, null, new Rect(HeaderW, r.Y, w - HeaderW, r.H));
                    dc.PushClip(new RectangleGeometry(new Rect(HeaderW, RulerH, w - HeaderW, h - RulerH)));
                    if (r.Kind == 1) DrawVideo(dc, r);
                    else DrawClip(dc, r);
                    dc.Pop();
                    DrawHeader(dc, r);
                }
                dc.Pop();

                // ---- Ruler
                dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, w, RulerH));
                dc.DrawRectangle(HeaderBg, null, new Rect(0, RulerH, HeaderW, Math.Max(0, h - RulerH)));
                foreach (var r in rows)
                    if (r.Y + r.H >= RulerH && r.Y <= h) DrawHeader(dc, r);
                dc.PushClip(new RectangleGeometry(new Rect(HeaderW, 0, w - HeaderW, RulerH)));
                double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200 };
                double major = steps.FirstOrDefault(s => s * Pps >= 80);
                if (major == 0) major = 1200;
                double minor = major / 5;
                double t0 = Math.Floor(Math.Max(0, T(HeaderW)) / minor) * minor, t1 = Math.Min(dur * 1.06, T(w));
                for (double t = t0; t <= t1 + minor / 2; t += minor)
                {
                    double x = X(t);
                    bool isMajor = Math.Abs(t / major - Math.Round(t / major)) < 1e-6;
                    dc.DrawRectangle(Tick, null, new Rect(x, isMajor ? RulerH - 11 : RulerH - 5, 1, isMajor ? 11 : 5));
                    if (isMajor) dc.DrawText(Text(RulerClock(t, major), 10.5, TickText), new Point(x + 4, 4));
                }
                dc.Pop();
                dc.DrawRectangle(null, FrozenPen(Frozen(Color.FromRgb(0x33, 0x36, 0x3C)), 1), new Rect(0, RulerH - 0.5, w, 1));

                // ---- Play head
                double xp = X(_pos);
                if (xp >= HeaderW - 1 && xp <= w + 1)
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(xp - 1, 6, 2, h - 6));
                    var knob = new StreamGeometry();
                    using (var g = knob.Open())
                    {
                        g.BeginFigure(new Point(xp - 6, 4), true, true);
                        g.LineTo(new Point(xp + 6, 4), true, false);
                        g.LineTo(new Point(xp + 6, 12), true, false);
                        g.LineTo(new Point(xp, 18), true, false);
                        g.LineTo(new Point(xp - 6, 12), true, false);
                    }
                    knob.Freeze();
                    dc.DrawGeometry(Brushes.White, null, knob);
                }
            }

            private static string RulerClock(double t, double step)
            {
                var ts = TimeSpan.FromSeconds(Math.Round(t, 2));
                string s = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
                return step < 1 ? s + "." + (ts.Milliseconds / 100) : s;
            }

            private void DrawHeader(DrawingContext dc, Row r)
            {
                dc.DrawRectangle(HeaderBg, null, new Rect(0, r.Y, HeaderW, r.H));
                double cy = r.Y + r.H / 2;
                if (r.Kind == 1)
                {
                    bool muted = _ed._muted || !_ed._hasAudio;
                    var g = Glyph(muted ? "" : "", 15, muted ? Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B)) : Label);
                    dc.DrawRoundedRectangle(Frozen(Color.FromRgb(0x2D, 0x2F, 0x34)), null, new Rect(10, cy - 15, 30, 30), 6, 6);
                    dc.DrawText(g, new Point(25 - g.Width / 2, cy - g.Height / 2));
                    var t = Text(Lang.T("المقطع"), 12, Label, true, HeaderW - 56);
                    dc.DrawText(t, new Point(48, cy - t.Height / 2));
                    return;
                }
                var l = r.L!;
                var gl = Glyph(l.Glyph, 13, Frozen(l.ClipColor == AudioClip ? WaveColor : Lighter(l.ClipColor)));
                dc.DrawText(gl, new Point(14, cy - gl.Height / 2));
                var label = Text(l.Kind, 12, l == _ed._sel ? Label : TickText, l == _ed._sel, HeaderW - 44);
                dc.DrawText(label, new Point(36, cy - label.Height / 2));
            }

            private static Color Lighter(Color c) => Color.FromRgb((byte)((c.R + 255) / 2), (byte)((c.G + 255) / 2), (byte)((c.B + 255) / 2));

            private void DrawVideo(DrawingContext dc, Row r)
            {
                double x0 = X(0), x1 = X(_ed._dur);
                var clip = new Rect(x0, r.Y, Math.Max(1, x1 - x0), r.H);
                dc.PushClip(new RectangleGeometry(clip, 6, 6));
                dc.DrawRectangle(Frozen(Color.FromRgb(0x2B, 0x35, 0x4A)), null, clip);

                double waveH = _ed._hasAudio ? 20 : 0, thumbH = r.H - waveH;
                var thumbs = _ed._thumbs;
                if (thumbs.Count > 0)
                {
                    double tw = Math.Max(20, thumbH * _ed._vw / Math.Max(1.0, _ed._vh));
                    double start = Math.Max(x0, HeaderW - tw);
                    start = x0 + Math.Floor((start - x0) / tw) * tw;
                    for (double x = start; x < Math.Min(x1, ActualWidth); x += tw)
                    {
                        double t = Math.Clamp(T(x + tw / 2), 0, _ed._dur);
                        int i = Math.Clamp((int)(t / _ed._thumbStep), 0, thumbs.Count - 1);
                        dc.DrawImage(thumbs[i], new Rect(x, r.Y, tw, thumbH));
                    }
                }
                if (waveH > 0)
                {
                    var wr = new Rect(x0, r.Y + thumbH, x1 - x0, waveH);
                    dc.DrawRectangle(Frozen(Color.FromRgb(0x1C, 0x3A, 0x5C)), null, wr);
                    bool muted = _ed._muted;
                    if (_ed._videoPeaks is { Length: > 0 } p)
                        DrawWave(dc, p, wr, t => t, Frozen(muted ? Color.FromRgb(0x55, 0x5A, 0x66) : Color.FromRgb(0x7F, 0xB4, 0xFF)), muted ? 0 : _ed._origVol);
                }

                // the parts cut off are dimmed
                double xa = X(_ed._trimA), xb = X(_ed._trimB);
                if (xa > x0) dc.DrawRectangle(Dim, null, new Rect(x0, r.Y, xa - x0, r.H));
                if (xb < x1) dc.DrawRectangle(Dim, null, new Rect(xb, r.Y, x1 - xb, r.H));
                dc.Pop();

                // the kept part's frame and its two handles
                dc.DrawRoundedRectangle(null, SelPen, new Rect(xa, r.Y + 1, Math.Max(2, xb - xa), r.H - 2), 6, 6);
                foreach (var (hx, left) in new[] { (xa, true), (xb, false) })
                {
                    var hr = new Rect(left ? hx : hx - 10, r.Y + 1, 10, r.H - 2);
                    dc.DrawRoundedRectangle(Brushes.White, null, hr, 4, 4);
                    dc.DrawRectangle(Frozen(Color.FromRgb(0x30, 0x30, 0x34)), null, new Rect(hr.X + 4, r.Y + r.H / 2 - 8, 2, 16));
                }
            }

            private void DrawClip(DrawingContext dc, Row r)
            {
                var l = r.L!;
                double x0 = X(l.From), x1 = X(l.To);
                if (x1 < HeaderW || x0 > ActualWidth) return;
                var rect = new Rect(x0, r.Y + 1, Math.Max(4, x1 - x0), r.H - 2);
                bool sel = l == _ed._sel;
                dc.PushClip(new RectangleGeometry(rect, 6, 6));
                dc.DrawRectangle(Frozen(l.ClipColor), null, rect);
                double tx = Math.Max(x0, HeaderW) + 8;   // the name stays in view when the clip starts off screen

                if (l is AudioLayer a)
                {
                    if (_ed._peaks.TryGetValue(a.Path, out var p) && p.Length > 0)
                    {
                        var wr = new Rect(x0, r.Y + 16, rect.Width, r.H - 18);
                        DrawWave(dc, p, wr, t => a.Offset + (t - a.From), Frozen(WaveColor), a.Volume);
                    }
                    var name = Text(a.Name, 11, Label, false, Math.Max(1, x1 - tx - 8));
                    dc.DrawText(name, new Point(tx, r.Y + 2));
                }
                else
                {
                    if (l is ImageLayer im && im.Thumb != null)
                    {
                        double th = r.H - 8, tw = th * im.Thumb.PixelWidth / Math.Max(1.0, im.Thumb.PixelHeight);
                        dc.DrawImage(im.Thumb, new Rect(tx - 4, r.Y + 4, tw, th));
                        tx += tw + 4;
                    }
                    var g = Glyph(l.Glyph, 12, Label);
                    if (l is not ImageLayer) { dc.DrawText(g, new Point(tx, r.Y + r.H / 2 - g.Height / 2)); tx += 20; }
                    var name = Text(l.Name, 12, Label, false, Math.Max(1, x1 - tx - 8));
                    dc.DrawText(name, new Point(tx, r.Y + r.H / 2 - name.Height / 2));
                }
                dc.Pop();
                dc.DrawRoundedRectangle(null, sel ? SelPen : EdgePen, rect, 6, 6);
                if (sel)
                {
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(rect.Left, rect.Top, 7, rect.Height), 3, 3);
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(rect.Right - 7, rect.Top, 7, rect.Height), 3, 3);
                }
            }

            /// <summary>Waves of a sound in a box; fileTime maps the timeline's time to the sound file's.</summary>
            private void DrawWave(DrawingContext dc, float[] peaks, Rect box, Func<double, double> fileTime, Brush brush, double gain)
            {
                double left = Math.Max(box.Left, HeaderW), right = Math.Min(box.Right, ActualWidth);
                if (right <= left) return;
                double mid = box.Top + box.Height / 2, half = box.Height / 2 - 1;
                gain = Math.Clamp(gain, 0, 2);
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    for (double x = left; x < right; x += 2)
                    {
                        double ta = fileTime(T(x)), tb = fileTime(T(x + 2));
                        int i0 = (int)(ta * 100), i1 = (int)(tb * 100);
                        if (i1 < 0 || i0 >= peaks.Length) continue;
                        i0 = Math.Max(0, i0); i1 = Math.Min(peaks.Length - 1, Math.Max(i0, i1));
                        float v = 0;
                        for (int i = i0; i <= i1; i++) if (peaks[i] > v) v = peaks[i];
                        double hgt = Math.Max(0.5, Math.Min(1, v * gain) * half);
                        g.BeginFigure(new Point(x, mid - hgt), true, true);
                        g.LineTo(new Point(x + 1.2, mid - hgt), false, false);
                        g.LineTo(new Point(x + 1.2, mid + hgt), false, false);
                        g.LineTo(new Point(x, mid + hgt), false, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(brush, null, geo);
            }

            // ---- Mouse

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                if (_ed._video == null) return;
                var p = e.GetPosition(this);
                e.Handled = true;
                if (p.Y < RulerH) { Begin(DragKind.Scrub, null, p); _ed.ScrubTo(Math.Clamp(T(p.X), 0, _ed._dur)); return; }
                foreach (var r in Rows(ScrollY))
                {
                    if (p.Y < r.Y || p.Y > r.Y + r.H) continue;
                    if (r.Kind == 1)
                    {
                        if (p.X < HeaderW) { if (_ed._hasAudio) _ed.SetMuted(!_ed._muted); return; }
                        double xa = X(_ed._trimA), xb = X(_ed._trimB);
                        if (p.X >= xa - 4 && p.X <= xa + 14) { Begin(DragKind.TrimA, null, p); return; }
                        if (p.X >= xb - 14 && p.X <= xb + 4) { Begin(DragKind.TrimB, null, p); return; }
                        _ed.Select(null);
                        Begin(DragKind.Scrub, null, p);
                        _ed.ScrubTo(Math.Clamp(T(p.X), 0, _ed._dur));
                        return;
                    }
                    var l = r.L!;
                    double x0 = X(l.From), x1 = X(l.To);
                    if (p.X < HeaderW || p.X >= x0 - 3 && p.X <= x1 + 3)
                    {
                        _ed.Select(l);
                        if (p.X < HeaderW) return;
                        var kind = p.X - x0 <= 9 && x1 - x0 > 20 ? DragKind.Left : x1 - p.X <= 9 ? DragKind.Right : DragKind.Move;
                        Begin(kind, l, p);
                        return;
                    }
                    break;
                }
                _ed.Select(null);
                Begin(DragKind.Scrub, null, p);
                _ed.ScrubTo(Math.Clamp(T(p.X), 0, _ed._dur));
            }

            protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
            {
                var p = e.GetPosition(this);
                foreach (var r in Rows(ScrollY))
                {
                    if (r.L == null || p.Y < r.Y || p.Y > r.Y + r.H) continue;
                    if (p.X < HeaderW || p.X >= X(r.L.From) && p.X <= X(r.L.To))
                    {
                        _ed.Select(r.L);
                        _ed.ShowLayerMenu(r.L);
                        e.Handled = true;
                    }
                    return;
                }
            }

            private void Begin(DragKind kind, Layer? l, Point p)
            {
                _drag = kind;
                _dl = l;
                _grab = T(p.X);
                if (l != null) { _o1 = l.From; _o2 = l.To; _o3 = l is AudioLayer a ? a.Offset : 0; }
                CaptureMouse();
            }

            /// <summary>Close to the play head, the cut or another clip's edge: sticks to it.</summary>
            private double Snap(double t)
            {
                var c = new List<double> { _pos, 0, _ed._dur, _ed._trimA, _ed._trimB };
                foreach (var l in _ed._layers) if (l != _dl) { c.Add(l.From); c.Add(l.To); }
                double best = t, bestD = 8 / Pps;
                foreach (var v in c) if (Math.Abs(v - t) < bestD) { bestD = Math.Abs(v - t); best = v; }
                return best;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                var p = e.GetPosition(this);
                if (_drag == DragKind.None) { Hover(p); return; }
                if (p.X > ActualWidth - 10) { ScrollX += 12; ClampScroll(); ViewChanged?.Invoke(); }
                else if (p.X < HeaderW + 10 && ScrollX > 0) { ScrollX -= 12; ClampScroll(); ViewChanged?.Invoke(); }
                double t = T(p.X), dur = _ed._dur;
                var l = _dl;
                switch (_drag)
                {
                    case DragKind.Scrub:
                        _ed.ScrubTo(Math.Clamp(t, 0, dur));
                        break;
                    case DragKind.TrimA:
                        _ed.SetTrim(Snap(t), _ed._trimB);
                        _ed.Seek(_ed._trimA);
                        break;
                    case DragKind.TrimB:
                        _ed.SetTrim(_ed._trimA, Snap(t));
                        _ed.Seek(_ed._trimB);
                        break;
                    case DragKind.Move when l != null:
                        double len = _o2 - _o1;
                        double nf = _o1 + (t - _grab);
                        double sf = Snap(nf), se = Snap(nf + len);
                        if (sf != nf) nf = sf; else if (se != nf + len) nf = se - len;
                        nf = l is AudioLayer ? Math.Max(0, nf) : Math.Clamp(nf, 0, Math.Max(0, dur - len));
                        l.From = nf;
                        l.To = nf + len;
                        if (l is not AudioLayer) Restack(l, p.Y);
                        _ed.UpdateWhen(l);
                        break;
                    case DragKind.Left when l != null:
                        double st = Snap(t);
                        if (l is AudioLayer au)
                        {
                            st = Math.Clamp(st, Math.Max(0, _o1 - _o3), _o2 - 0.1);
                            au.Offset = _o3 + (st - _o1);
                        }
                        else st = Math.Clamp(st, 0, _o2 - 0.1);
                        l.From = st;
                        _ed.UpdateWhen(l);
                        break;
                    case DragKind.Right when l != null:
                        double et = Snap(t);
                        double max = l is AudioLayer ar ? ar.From + ar.Len - ar.Offset : dur;
                        l.To = Math.Clamp(et, l.From + 0.1, max);
                        _ed.UpdateWhen(l);
                        break;
                }
                InvalidateVisual();
            }

            /// <summary>A picture/text/hiding clip dragged onto another one's track takes its place (in front or behind).</summary>
            private void Restack(Layer l, double y)
            {
                foreach (var r in Rows(ScrollY))
                {
                    if (r.Kind != 0 || r.L == l || y < r.Y || y > r.Y + r.H) continue;
                    _ed.MoveLayerTo(l, _ed._layers.IndexOf(r.L!));
                    return;
                }
            }

            private void Hover(Point p)
            {
                Cursor = Cursors.Arrow;
                if (p.Y < RulerH || _ed._video == null) { Cursor = Cursors.Hand; return; }
                foreach (var r in Rows(ScrollY))
                {
                    if (p.Y < r.Y || p.Y > r.Y + r.H) continue;
                    if (p.X < HeaderW) { Cursor = r.Kind == 1 && _ed._hasAudio ? Cursors.Hand : Cursors.Arrow; return; }
                    if (r.Kind == 1)
                    {
                        double xa = X(_ed._trimA), xb = X(_ed._trimB);
                        Cursor = p.X >= xa - 4 && p.X <= xa + 14 || p.X >= xb - 14 && p.X <= xb + 4 ? Cursors.SizeWE : Cursors.Arrow;
                        return;
                    }
                    double x0 = X(r.L!.From), x1 = X(r.L.To);
                    if (p.X >= x0 - 3 && p.X <= x1 + 3)
                        Cursor = p.X - x0 <= 9 && x1 - x0 > 20 || x1 - p.X <= 9 ? Cursors.SizeWE : Cursors.SizeAll;
                    return;
                }
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                _drag = DragKind.None;
                _dl = null;
                ReleaseMouseCapture();
            }

            protected override void OnLostMouseCapture(MouseEventArgs e)
            {
                _drag = DragKind.None;
                _dl = null;
            }

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                if (_ed._video == null) return;
                var p = e.GetPosition(this);
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    ZoomAt(Pps * (e.Delta > 0 ? 1.2 : 1 / 1.2), Math.Max(p.X, HeaderW));
                else
                {
                    bool fitsDown = ContentHeight <= ActualHeight;
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || fitsDown) ScrollX -= e.Delta * 0.6;
                    else ScrollY -= e.Delta * 0.4;
                    ClampScroll();
                    ViewChanged?.Invoke();
                    InvalidateVisual();
                }
                e.Handled = true;
            }
        }
    }
}
