using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace WinPlus
{
    /// <summary>
    /// The "paste a link" bar that the video shortcut opens in the middle of the screen, in the spirit of
    /// Spotlight: one rounded field. A pasted link (or Enter on a typed one) opens the download panel under it,
    /// on the same glass: the video's picture, title and length, video or sound, the qualities with their sizes,
    /// and while it downloads a bar with how much is done, how long is left and how big it is.
    /// Esc, the shortcut again, the × or a click anywhere else close it (a download goes on).
    /// </summary>
    internal sealed class VideoBar : Window
    {
        private readonly Border _card;
        private readonly TextBox _box;
        private readonly TextBlock _placeholder;
        private readonly Border _chip;
        private readonly TextBlock _chipText;
        private readonly Border _close;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _shift = new();
        private readonly TranslateTransform _shake = new();
        private bool _closing;
        private readonly Border _host;

        // Text and button colors: light on a dark glass, dark when what's behind is light.
        private readonly SolidColorBrush _ink = new(Color.FromRgb(0xF5, 0xF5, 0xF7));
        private readonly SolidColorBrush _inkMuted = new(Color.FromArgb(0x8C, 0xEB, 0xEB, 0xF5));
        private readonly SolidColorBrush _buttonIdle = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _buttonHover = new(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));
        private readonly SolidColorBrush _line = new(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush Accent = new(Color.FromRgb(0x0A, 0x84, 0xFF));
        private static readonly SolidColorBrush Good = new(Color.FromRgb(0x30, 0xD1, 0x58));
        private static readonly SolidColorBrush Warn = new(Color.FromRgb(0xFF, 0x9F, 0x0A));
        private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        private static readonly bool Motion = SystemParameters.ClientAreaAnimation;

        // ---- The panel ----
        private readonly StackPanel _panel;
        private readonly Image _thumb;
        private readonly Border _thumbBox, _durationBadge;
        private readonly TextBlock _durationText, _title, _meta;
        private readonly StackPanel _kindRow, _scopeRow;
        private readonly Border _videoTab, _audioTab, _oneTab, _listTab;
        private readonly WrapPanel _options;
        private readonly StackPanel _formatRow;
        private readonly Border _download;
        private readonly TextBlock _downloadText, _downloadIcon;
        private readonly Grid _track;
        private readonly Border _fill;
        private readonly StackPanel _progressBox;
        private readonly TextBlock _progressLeft, _progressRight, _message;

        private bool _expanded, _busy, _done;
        private int _fetchId;
        private Uri? _link;
        private VideoDownloader.VideoDetails? _details;
        // A YouTube video that's in a playlist: that video, or the whole playlist (each one's details kept).
        private bool _playlist;
        private VideoDownloader.VideoDetails? _videoDetails, _listDetails;
        private bool _audio = VideoDownloader.AudioOnly;
        private int _height = VideoDownloader.LastHeight;
        private int _videoFormat = VideoDownloader.LastVideoFormat;
        private int _audioFormat = VideoDownloader.LastAudioFormat;
        private int _mp3Kbps = VideoDownloader.LastMp3Kbps;

        public VideoBar()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 600;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            Title = "Wibn";
            Opacity = Motion ? 0 : 1;
            Left = -10000; Top = -10000;   // placed on the right screen once it has a DPI

            // Link symbol
            var icon = new TextBlock
            {
                Text = "", FontFamily = Icons, FontSize = 16, Foreground = _inkMuted,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            };

            _box = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _ink,
                CaretBrush = Accent, SelectionBrush = Accent, FontSize = 17, Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight,
                FocusVisualStyle = null,
            };
            _placeholder = new TextBlock
            {
                Text = Lang.T("الصق الرابط هنا"), FontSize = 17, Foreground = _inkMuted, IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center, FlowDirection = Lang.Flow,
                HorizontalAlignment = Lang.English ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            };
            var field = new Grid { Height = 30 };
            field.Children.Add(_placeholder);
            field.Children.Add(_box);

            _chipText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            _chip = new Border
            {
                Background = Accent, CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 2, 8, 3),
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed, Child = _chipText,
            };

            // Paste button: puts what was copied in the field (and a link starts right away).
            var pasteText = new StackPanel { Orientation = Orientation.Horizontal };
            pasteText.Children.Add(new TextBlock
            {
                Text = "", FontFamily = Icons, FontSize = 13, Foreground = _ink,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0),
            });
            pasteText.Children.Add(new TextBlock { Text = Lang.T("لصق"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _ink, VerticalAlignment = VerticalAlignment.Center });
            var paste = Button(pasteText, new Thickness(12, 6, 12, 7), PasteFromClipboard);
            paste.Margin = new Thickness(10, 0, 0, 0);
            paste.ToolTip = "Ctrl+V";

            // Close (once the panel is open).
            _close = Button(new TextBlock { Text = "", FontFamily = Icons, FontSize = 12, Foreground = _ink, VerticalAlignment = VerticalAlignment.Center },
                            new Thickness(9, 8, 9, 8), Dismiss);
            _close.Margin = new Thickness(6, 0, 0, 0);
            _close.ToolTip = Lang.T("إغلاق (Esc)");
            _close.Visibility = Visibility.Collapsed;

            var row = new DockPanel { FlowDirection = Lang.Flow };
            DockPanel.SetDock(icon, Dock.Left);      // (RTL: the right side)
            DockPanel.SetDock(_close, Dock.Right);
            DockPanel.SetDock(paste, Dock.Right);
            DockPanel.SetDock(_chip, Dock.Right);
            row.Children.Add(icon);
            row.Children.Add(_close);
            row.Children.Add(paste);
            row.Children.Add(_chip);
            row.Children.Add(field);

            // ---- The panel under the field ------------------------------------------------------------
            _thumb = new Image { Stretch = Stretch.UniformToFill, FlowDirection = FlowDirection.LeftToRight };
            _durationText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FlowDirection = FlowDirection.LeftToRight };
            _durationBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(6), Child = _durationText,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                FlowDirection = FlowDirection.LeftToRight, Visibility = Visibility.Collapsed,
            };
            var thumbInside = new Grid { FlowDirection = FlowDirection.LeftToRight };
            thumbInside.Children.Add(new TextBlock
            {
                Text = "", FontFamily = Icons, FontSize = 26, Foreground = _inkMuted,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            thumbInside.Children.Add(_thumb);
            thumbInside.Children.Add(_durationBadge);
            _thumbBox = new Border
            {
                Width = 176, Height = 99, CornerRadius = new CornerRadius(10), Background = _buttonIdle,
                ClipToBounds = true, Child = thumbInside, Margin = new Thickness(0, 0, 14, 0),
            };
            _thumbBox.Loaded += (_, _) => _thumbBox.Clip = new RectangleGeometry(new Rect(0, 0, 176, 99), 10, 10);

            _title = new TextBlock
            {
                FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = _ink, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 42, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _meta = new TextBlock { FontSize = 12.5, Foreground = _inkMuted, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };

            _videoTab = Tab("", Lang.T("فيديو"), () => PickKind(false));
            _audioTab = Tab("", Lang.T("صوت"), () => PickKind(true));
            _kindRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _kindRow.Children.Add(_videoTab);
            _kindRow.Children.Add(_audioTab);

            var infoText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            infoText.Children.Add(_title);
            infoText.Children.Add(_meta);
            infoText.Children.Add(_kindRow);

            var info = new DockPanel();
            DockPanel.SetDock(_thumbBox, Dock.Left);
            info.Children.Add(_thumbBox);
            info.Children.Add(infoText);

            _oneTab = Tab("\uE714", Lang.T("هذا المقطع"), () => PickScope(false));
            _listTab = Tab("\uE8FD", Lang.T("القائمة كاملة"), () => PickScope(true));
            _scopeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
            _scopeRow.Children.Add(_oneTab);
            _scopeRow.Children.Add(_listTab);

            _formatRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
            _options = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };

            // The bar under the video: how much is done, how long is left, how big it is.
            _fill = new Border { Background = Accent, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _track = new Grid { Height = 6, Margin = new Thickness(0, 12, 0, 0) };
            _track.Children.Add(new Border { Background = _buttonIdle, CornerRadius = new CornerRadius(3) });
            _track.Children.Add(_fill);
            _track.SizeChanged += (_, _) => SetFill(_fraction);
            _progressLeft = new TextBlock { FontSize = 12, Foreground = _ink, FontWeight = FontWeights.SemiBold };
            _progressRight = new TextBlock { FontSize = 12, Foreground = _inkMuted };
            var progressText = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(_progressRight, Dock.Right);
            progressText.Children.Add(_progressRight);
            progressText.Children.Add(_progressLeft);
            _progressBox = new StackPanel { Visibility = Visibility.Collapsed };
            _progressBox.Children.Add(_track);
            _progressBox.Children.Add(progressText);

            _message = new TextBlock { FontSize = 12.5, Foreground = _inkMuted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

            _downloadIcon = new TextBlock { Text = "", FontFamily = Icons, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) };
            _downloadText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            var downloadInside = new StackPanel { Orientation = Orientation.Horizontal };
            downloadInside.Children.Add(_downloadIcon);
            downloadInside.Children.Add(_downloadText);
            _download = new Border
            {
                Background = Accent, CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 8, 18, 9),
                Cursor = Cursors.Hand, Child = downloadInside, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            _download.MouseEnter += (_, _) => { if (!_busy) _download.Opacity = 0.88; };
            _download.MouseLeave += (_, _) => { if (!_busy) _download.Opacity = 1; };
            _download.MouseLeftButtonDown += (_, e) => { e.Handled = true; OnDownload(); };

            var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(_download, Dock.Right);
            bottom.Children.Add(_download);
            bottom.Children.Add(_message);

            _panel = new StackPanel { Visibility = Visibility.Collapsed, FlowDirection = Lang.Flow };
            _panel.Children.Add(new Border { Height = 1, Background = _line, Margin = new Thickness(-4, 8, -4, 12) });
            _panel.Children.Add(info);
            _panel.Children.Add(_scopeRow);
            _panel.Children.Add(_formatRow);
            _panel.Children.Add(_options);
            _panel.Children.Add(_progressBox);
            _panel.Children.Add(bottom);

            var content = new StackPanel();
            content.Children.Add(row);
            content.Children.Add(_panel);

            _card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 8, 8, 8),
                Child = content,
                Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Direction = 270, Opacity = 0.45, Color = Colors.Black },
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = new TransformCollection { _scale, _shift, _shake } },
            };
            if (!Lang.English) _card.Padding = new Thickness(8, 8, 16, 8);   // mirrored: the button side is the left
            // Room around the card for its shadow.
            _host = new Border { Padding = new Thickness(40, 30, 40, 50), Child = _card };
            Content = _host;

            _box.TextChanged += OnTextChanged;
            PreviewKeyDown += OnKey;
            Deactivated += (_, _) => Dismiss();   // a click anywhere else: it goes the same way as Esc (a download goes on)
            Loaded += OnLoaded;
            Closed += (_, _) => Detach();
            RestoreSession();
        }

        // ---- Little controls ------------------------------------------------------------------------

        private Border Button(UIElement child, Thickness padding, Action click)
        {
            var b = new Border
            {
                Background = _buttonIdle, CornerRadius = new CornerRadius(9), Padding = padding,
                VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Child = child,
            };
            b.MouseEnter += (_, _) => b.Background = _buttonHover;
            b.MouseLeave += (_, _) => b.Background = _buttonIdle;
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        private Border Tab(string glyph, string text, Action click)
        {
            var inside = new StackPanel { Orientation = Orientation.Horizontal };
            inside.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) });
            inside.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var b = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand, Child = inside,
            };
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (!_busy) click(); };
            return b;
        }

        private void StyleTab(Border tab, bool on)
        {
            tab.Background = on ? Accent : _buttonIdle;
            TextElement.SetForeground(tab, on ? Brushes.White : _ink);
        }

        /// <summary>A choice: what it is (1080p, MP3…) and about how big it is.</summary>
        private Border Option(string name, string? note, long size, bool on, Action pick)
        {
            var inside = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight });
            if (note != null)
                top.Children.Add(new TextBlock { Text = note, FontSize = 10.5, FontWeight = FontWeights.Bold, Margin = new Thickness(5, 2, 0, 0), Opacity = 0.75 });
            inside.Children.Add(top);
            inside.Children.Add(new TextBlock
            {
                Text = size > 0 ? "~ " + ShellOps.FormatSize(size) : Lang.T("الحجم غير معروف"),
                FontSize = 11, Opacity = 0.75, Margin = new Thickness(0, 1, 0, 0), FlowDirection = size > 0 ? FlowDirection.LeftToRight : Lang.Flow,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            var b = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 12, 7), Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand, Child = inside, MinWidth = 86,
                Background = on ? Accent : _buttonIdle,
            };
            TextElement.SetForeground(b, on ? Brushes.White : _ink);
            if (!on)
            {
                b.MouseEnter += (_, _) => b.Background = _buttonHover;
                b.MouseLeave += (_, _) => b.Background = _buttonIdle;
            }
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (!_busy) pick(); };
            return b;
        }

        // ---- Showing --------------------------------------------------------------------------------

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // In the middle of the screen the mouse is on, a bit above center (like Spotlight).
            var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            double w = ActualWidth;
            Left = screen.X / dpi.DpiScaleX + (screen.Width / dpi.DpiScaleX - w) / 2;
            Top = screen.Y / dpi.DpiScaleY + screen.Height / dpi.DpiScaleY * 0.24 - 30;


            // Get the keyboard (the shortcut gives us the right to come to the front).
            var hwnd = new WindowInteropHelper(this).Handle;
            SetForegroundWindow(hwnd);
            Activate();
            _box.Focus();
            Keyboard.Focus(_box);

            if (!Motion) return;
            var spring = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(160)) { EasingFunction = smooth });
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, Ms(300)) { EasingFunction = spring });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, Ms(300)) { EasingFunction = spring });
            _shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-14, 0, Ms(280)) { EasingFunction = smooth });
        }

        private static Duration Ms(int ms) => new(TimeSpan.FromMilliseconds(ms));

        // ---- The link -------------------------------------------------------------------------------

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            string text = _box.Text;
            _placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            bool ok = VideoDownloader.IsLink(text, out var uri);
            string? site = ok ? VideoDownloader.SiteName(uri!) : null;
            _chipText.Text = site ?? "";
            _chip.Visibility = site != null ? Visibility.Visible : Visibility.Collapsed;

            // Pasted (not typed letter by letter) a link: go.
            bool pasted = e.Changes.Any(c => c.AddedLength > 4);
            if (ok && pasted && !_restoring) Submit(uri!);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Dismiss();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_expanded && _link != null && VideoDownloader.IsLink(_box.Text, out var same) && same == _link) OnDownload();
                else if (VideoDownloader.IsLink(_box.Text, out var uri)) Submit(uri!);
                else Shake();
            }
        }

        private void PasteFromClipboard()
        {
            string text = "";
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); }
            catch { }   // the clipboard can be busy for a moment
            if (VideoDownloader.IsLink(text, out var uri)) { _box.Text = text; Submit(uri!); }
            else { _box.Focus(); Shake(); }
        }

        /// <summary>A link: the panel opens under the field and asks the site about it.</summary>
        private void Submit(Uri uri)
        {
            if (_closing) return;
            if (_busy) { Shake(); return; }   // one at a time in the panel
            Detach(forget: true);
            _link = uri;
            _details = _videoDetails = _listDetails = null;
            _playlist = VideoDownloader.IsPlaylistOnly(uri);
            _done = false;
            if (!_expanded)
            {
                _expanded = true;
                _panel.Visibility = Visibility.Visible;
                _close.Visibility = Visibility.Visible;
                if (Motion)
                {
                    _panel.Opacity = 0;
                    _panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }
            UpdateScope();
            _ = FetchAsync(uri, _playlist);
        }

        /// <summary>The "this video / whole playlist" choice: only for a YouTube video that's in a playlist.</summary>
        private void UpdateScope()
        {
            bool both = _link != null && VideoDownloader.PlaylistId(_link) != null && !VideoDownloader.IsPlaylistOnly(_link);
            _scopeRow.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
            StyleTab(_oneTab, !_playlist);
            StyleTab(_listTab, _playlist);
        }

        private void PickScope(bool list)
        {
            if (_link == null || list == _playlist) return;
            _playlist = list;
            UpdateScope();
            var known = list ? _listDetails : _videoDetails;
            if (known != null) { ++_fetchId; ShowDetails(known); }
            else _ = FetchAsync(_link, list);
        }

        private async System.Threading.Tasks.Task FetchAsync(Uri uri, bool list)
        {
            int id = ++_fetchId;
            string site = VideoDownloader.SiteName(uri) ?? uri.Host;
            _details = null;
            _thumb.Source = null;
            _durationBadge.Visibility = Visibility.Collapsed;
            _title.Text = !VideoDownloader.IsInstalled ? Lang.T("أول مرة: ينزّل أداة التحميل (yt-dlp)، لحظات…")
                        : list ? Lang.T("يجيب معلومات القائمة…") : Lang.T("يجيب معلومات المقطع…");
            _meta.Text = site;
            _kindRow.Visibility = Visibility.Collapsed;
            _options.Children.Clear();
            _formatRow.Visibility = Visibility.Collapsed;
            _progressBox.Visibility = Visibility.Collapsed;
            SetMessage(Lang.T("تقدر تحمّل على طول بأعلى جودة، أو تنتظر التفاصيل وتختار."), _inkMuted);
            SetButton(Lang.T("تحميل"), "", Accent);

            VideoDownloader.VideoDetails details;
            try { details = list ? await VideoDownloader.GetPlaylistDetailsAsync(uri) : await VideoDownloader.GetDetailsAsync(uri); }
            catch (Exception ex)
            {
                if (ex is not VideoDownloader.UserMessage) CrashLog.Write("video details", ex);
                details = new VideoDownloader.VideoDetails(uri, site, false, site, null, 0, null, new List<VideoDownloader.Quality>(), 0, 0, false, false);
            }
            if (_link != uri) return;
            if (list) _listDetails = details; else _videoDetails = details;   // kept for going back and forth
            if (id != _fetchId || _closing || _busy || _done) return;
            ShowDetails(details);
        }

        private void ShowDetails(VideoDownloader.VideoDetails d)
        {
            _details = d;
            _title.Text = d.Title;
            var meta = new List<string>();
            if (d.Uploader != null) meta.Add(d.Uploader);
            meta.Add(d.Site);
            if (d.Playlist) meta.Add(Lang.T("قائمة تشغيل"));
            else if (d.Many) meta.Add(Lang.T("أكثر من ملف"));
            _meta.Text = string.Join("  ·  ", meta);
            if (d.Playlist && d.Count > 0)
            {
                _durationText.Text = Lang.F("{0} مقطع", d.Count);
                _durationBadge.Visibility = Visibility.Visible;
            }
            else if (d.Duration > 0)
            {
                _durationText.Text = Clock(d.Duration);
                _durationBadge.Visibility = Visibility.Visible;
            }
            else _durationBadge.Visibility = Visibility.Collapsed;
            _thumb.Source = null;
            if (d.Thumbnail != null)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(d.Thumbnail);
                    bmp.DecodePixelWidth = 352;
                    bmp.EndInit();
                    _thumb.Source = bmp;
                }
                catch { }
            }
            if (d.AudioOnly) _audio = true;
            _kindRow.Visibility = d.AudioOnly ? Visibility.Collapsed : Visibility.Visible;
            if (d.Playlist && !d.Known) SetMessage("⚠ " + Lang.T("ما قدرت أفتح القائمة. لو هي خاصة (Private) خلّها غير مدرجة (Unlisted) أو عامة من يوتيوب، وجرّب مرة ثانية."), Warn);
            else SetMessage(d.Playlist ? Lang.T("تنحفظ كلها في مجلد باسم القائمة.")
                            : d.Known ? "" : Lang.T("ما قدرت أجيب تفاصيله، بس تقدر تحمّله."), _inkMuted);
            UpdateScope();
            ShowOptions();
        }

        private void PickKind(bool audio)
        {
            _audio = audio;
            VideoDownloader.AudioOnly = audio;
            ShowOptions();
        }

        // ---- Choices --------------------------------------------------------------------------------

        private static readonly (string Name, string Tip)[] VideoFormats =
        {
            ("MP4", "يشتغل في كل مكان: الجوال والتلفزيون وأي برنامج"),
            ("MKV", "أعلى جودة يعطيها الموقع، بأي ترميز"),
            ("WEBM", "صيغة الويب، حجمها أصغر غالبًا"),
        };

        private static readonly (string Name, string Tip)[] AudioFormats =
        {
            ("MP3", "يشتغل في كل مكان"),
            ("M4A", "صوت الموقع نفسه بدون تحويل"),
            ("OPUS", "جودة عالية بحجم صغير"),
            ("WAV", "بدون ضغط، حجمه كبير"),
            ("FLAC", "بدون فقدان، أصغر من WAV"),
        };

        private static readonly int[] Mp3Rates = { 320, 192, 128 };

        private string VideoFormat => VideoFormats[_videoFormat].Name.ToLowerInvariant();
        private string AudioFormat => AudioFormats[_audioFormat].Name.ToLowerInvariant();

        /// <summary>The formats, then the qualities to pick from, each with its size.</summary>
        private void ShowOptions()
        {
            StyleTab(_videoTab, !_audio);
            StyleTab(_audioTab, _audio);
            ShowFormats();
            _options.Children.Clear();
            var d = _details;
            if (_audio)
            {
                if (AudioFormat == "mp3")
                {
                    foreach (int rate in Mp3Rates)
                    {
                        int r = rate;
                        _options.Children.Add(Option(rate + "k", null, AudioSize("mp3", rate), _mp3Kbps == rate, () =>
                        {
                            _mp3Kbps = r;
                            VideoDownloader.LastMp3Kbps = r;
                            ShowOptions();
                        }));
                    }
                }
                else
                {
                    string note = AudioFormat is "wav" or "flac" ? Lang.T("بدون فقدان") : Lang.T("الأصلي");
                    _options.Children.Add(Option(AudioFormats[_audioFormat].Name, note, AudioSize(AudioFormat, 0), true, () => { }));
                }
            }
            else if (d is { Qualities.Count: > 0 })
            {
                int pick = PickedHeight(d);
                foreach (var q in d.Qualities)
                {
                    var quality = q;
                    _options.Children.Add(Option(q.Height + "p", Badge(q.Height), q.SizeFor(VideoFormat), q.Height == pick, () =>
                    {
                        _height = quality.Height;
                        VideoDownloader.LastHeight = quality.Height;
                        ShowOptions();
                    }));
                }
            }
            else if (d != null)
            {
                _options.Children.Add(Option(Lang.T("أعلى جودة"), null, 0, true, () => { }));
            }
            long size = SelectedSize();
            SetButton(size > 0 ? Lang.F("تحميل  ·  {0}", ShellOps.FormatSize(size)) : Lang.T("تحميل"), "", Accent);
        }

        /// <summary>The row of formats: MP4 / MKV / WEBM for a video, MP3 / M4A / OPUS / WAV / FLAC for its sound.</summary>
        private void ShowFormats()
        {
            _formatRow.Children.Clear();
            _formatRow.Children.Add(new TextBlock
            {
                Text = Lang.T("الصيغة"), FontSize = 12.5, Foreground = _inkMuted, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            });
            var list = _audio ? AudioFormats : VideoFormats;
            int picked = _audio ? _audioFormat : _videoFormat;
            for (int i = 0; i < list.Length; i++)
            {
                int n = i;
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(0, 0, 6, 0),
                    Cursor = Cursors.Hand, ToolTip = Lang.T(list[i].Tip),
                    Child = new TextBlock { Text = list[i].Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight },
                };
                bool on = i == picked;
                chip.Background = on ? Accent : _buttonIdle;
                TextElement.SetForeground(chip, on ? Brushes.White : _ink);
                if (!on)
                {
                    chip.MouseEnter += (_, _) => chip.Background = _buttonHover;
                    chip.MouseLeave += (_, _) => chip.Background = _buttonIdle;
                }
                chip.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    if (_busy) return;
                    if (_audio) { _audioFormat = n; VideoDownloader.LastAudioFormat = n; }
                    else { _videoFormat = n; VideoDownloader.LastVideoFormat = n; }
                    ShowOptions();
                };
                _formatRow.Children.Add(chip);
            }
            _formatRow.Visibility = Visibility.Visible;
        }

        private static string? Badge(int height) => height switch
        {
            >= 4320 => "8K",
            >= 2160 => "4K",
            >= 1440 => "2K",
            >= 720 => "HD",
            _ => null,
        };

        /// <summary>The chosen quality among this video's: the last one picked, or the nearest below it, or the best.</summary>
        private int PickedHeight(VideoDownloader.VideoDetails d)
        {
            if (d.Qualities.Count == 0) return 0;
            if (_height <= 0) return d.Qualities[0].Height;
            var q = d.Qualities.FirstOrDefault(x => x.Height <= _height) ?? d.Qualities[^1];
            return q.Height;
        }

        /// <summary>About how big the sound is in that format (bytes, 0 = not known).</summary>
        private long AudioSize(string format, int kbps)
        {
            var d = _details;
            if (d == null) return 0;
            if (format == "m4a") return d.AudioSize;
            if (format == "opus" && d.OpusSize > 0) return d.OpusSize;
            if (d.Duration <= 0) return 0;
            int rate = format switch
            {
                "mp3" => kbps,
                "opus" => 130,
                "wav" => 1411,    // CD sound, uncompressed
                "flac" => 850,    // about 60% of it
                _ => 0,
            };
            return (long)(d.Duration * rate * 125);   // kilobits a second → bytes
        }

        private long SelectedSize()
        {
            var d = _details;
            if (d == null || !d.Known || d.Many) return 0;
            if (_audio) return AudioSize(AudioFormat, _mp3Kbps);
            int h = PickedHeight(d);
            return d.Qualities.FirstOrDefault(q => q.Height == h)?.SizeFor(VideoFormat) ?? 0;
        }

        private VideoDownloader.Choice CurrentChoice()
        {
            if (_audio) return new VideoDownloader.Choice(true, 0, AudioFormat, AudioFormat == "mp3" ? _mp3Kbps : 0, Playlist: _playlist);
            int h = _details is { } d ? PickedHeight(d) : 0;
            return new VideoDownloader.Choice(false, h, VideoFormat: VideoFormat, Playlist: _playlist);
        }

        // ---- Download -------------------------------------------------------------------------------
        // The download lives on its own (a Session), not in the window: hidden and opened again (the shortcut),
        // the window shows how it's going, or that it's done.

        private sealed class Session
        {
            /// <summary>The panel's download: going, or ended and not seen yet.</summary>
            public static Session? Current;
            /// <summary>A window shows it right now (else an error is said in a notification).</summary>
            public static bool Watched;

            public readonly Uri Link;
            public readonly VideoDownloader.VideoDetails? Details;
            public readonly VideoDownloader.Choice Choice;
            private readonly long _estimate;

            public bool Running { get; private set; } = true;
            public bool Ok { get; private set; }
            public string Error { get; private set; } = "";
            public DateTime EndedAt { get; private set; }
            public double Fraction { get; private set; }
            public string Left { get; private set; } = Lang.T("يجهّز التحميل…");
            public string Right { get; private set; } = "";
            /// <summary>Its end was shown in a window: it can go when that window closes.</summary>
            public bool Shown;
            public event Action? Changed;
            private string _lastStatus = "";

            public Session(Uri link, VideoDownloader.VideoDetails? details, VideoDownloader.Choice choice, long estimate)
            {
                Link = link;
                Details = details;
                Choice = choice;
                _estimate = estimate;
            }

            private void Raise() => Changed?.Invoke();
            private static void OnUi(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

            /// <summary>Starts it (on the window's thread; it goes on when the window closes).</summary>
            public async void Run()
            {
                try
                {
                    // Joining the best picture with its sound, or converting, needs FFmpeg: got here once, with its progress.
                    if (Details != null && VideoDownloader.NeedsFfmpeg(Details, Choice))
                    {
                        Left = Lang.T("يحتاج FFmpeg (تقريبًا 140 ميقا، مرة وحدة بس)…");
                        Raise();
                        await Converter.DownloadFfmpegAsync(new Progress<double>(v =>
                        {
                            Fraction = v;
                            Right = Math.Round(v * 100) + "%";
                            Raise();
                        }), CancellationToken.None);
                        Fraction = 0;
                        Right = "";
                        Left = Lang.T("يجهّز التحميل…");
                        Raise();
                    }
                    Ok = await VideoDownloader.DownloadAsync(Link, Choice.Audio, null,
                        text => OnUi(() => OnStatus(text)), Choice,
                        state => OnUi(() => OnProgress(state)));
                }
                catch (Exception ex)
                {
                    CrashLog.Write("video panel", ex);
                    _lastStatus = "⚠ " + Lang.T("صار خطأ. تأكد من النت ومن الرابط.");
                }
                Running = false;
                EndedAt = DateTime.UtcNow;
                if (Ok)
                {
                    Fraction = 1;
                    Left = Lang.T("تم التحميل ✓");
                    Right = "";
                }
                else
                {
                    Error = _lastStatus.StartsWith("⚠") ? _lastStatus.TrimStart('⚠', ' ') : Lang.T("ما تحمّل. جرّب مرة ثانية.");
                    if (!Watched) App.Notify(Lang.T("ما تحمّل"), Error);   // no window: said in a notification too
                }
                Raise();
            }

            private void OnStatus(string text)
            {
                _lastStatus = text;
                if (!Running || text.StartsWith("⚠")) return;
                if (Fraction <= 0 && !text.StartsWith(Lang.T("يتحمّل "))) { Left = text; Raise(); }   // before the numbers come
            }

            private void OnProgress(VideoDownloader.DownloadState s)
            {
                if (!Running) return;
                if (s.Items > 1)
                {
                    // A playlist: the bar goes across all of it, video after video.
                    double one = s.Phase != null ? 1 : s.Total > 0 ? Math.Clamp((double)s.Done / s.Total, 0, 1) : 0;
                    double f = Math.Clamp((s.Item - 1 + one) / s.Items, 0, 1);
                    if (f >= Fraction) Fraction = f;
                    string doing = s.Phase == "merge" ? Lang.T("يدمج الصوت مع الفيديو…")
                                 : s.Phase == "convert" ? Lang.T("يحوّل الملف…")
                                 : s.Total > 0 ? Lang.F("{0} من {1}", ShellOps.FormatSize(s.Done), ShellOps.FormatSize(s.Total)) : "";
                    Left = Lang.F("مقطع {0} من {1}", s.Item, s.Items) + (doing.Length > 0 ? "  ·  " + doing : "");
                    Right = s.Speed > 0 && s.Phase == null ? ShellOps.FormatSize((long)s.Speed) + "/s" : Right;
                    Raise();
                    return;
                }
                if (s.Phase == "merge" || s.Phase == "convert")
                {
                    Fraction = 1;
                    Left = s.Phase == "merge" ? Lang.T("يدمج الصوت مع الفيديو…") : Lang.T("يحوّل الملف…");
                    Right = s.Total > 0 ? ShellOps.FormatSize(s.Total) : "";
                    Raise();
                    return;
                }
                long total = Math.Max(s.Total, _estimate);
                if (total > 0)
                {
                    double f = Math.Clamp((double)s.Done / total, 0, 1);
                    if (f >= Fraction) Fraction = f;   // never back (the sound after the picture)
                    Left = Lang.F("{0} من {1}", ShellOps.FormatSize(s.Done), ShellOps.FormatSize(total));
                }
                else Left = ShellOps.FormatSize(s.Done);
                var right = new List<string>();
                if (s.Speed > 0 && total > 0) right.Add(Lang.F("باقي {0}", Clock(Math.Max(0, (total - s.Done) / s.Speed))));
                if (s.Speed > 0) right.Add(ShellOps.FormatSize((long)s.Speed) + "/s");
                Right = string.Join("  ·  ", right);
                Raise();
            }
        }

        private Session? _session;
        private bool _sawRunning;   // this window saw it going: once done, it goes by itself a moment later
        private bool _restoring;
        private double _fraction;

        private void OnDownload()
        {
            if (_link == null || _busy) return;
            if (_done)
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + VideoDownloader.SaveFolder + "\""); } catch { }
                Dismiss();
                return;
            }
            ++_fetchId;   // details still on their way: not wanted any more
            var choice = CurrentChoice();
            var session = new Session(_link, _details, choice, choice.Audio ? 0 : SelectedSize());
            Detach(forget: true);
            Session.Current = session;
            _sawRunning = true;
            Attach(session);
            session.Run();
        }

        private void Attach(Session s)
        {
            _session = s;
            Session.Watched = true;
            s.Changed += Render;
            Render();
        }

        /// <summary>Lets go of the download it shows (it goes on). <paramref name="forget"/>: a new one replaces an ended one.</summary>
        private void Detach(bool forget = false)
        {
            var s = _session;
            if (s == null) return;
            s.Changed -= Render;
            Session.Watched = false;
            _session = null;
            if (!s.Running && (s.Shown || forget) && Session.Current == s) Session.Current = null;   // seen: done with it
        }

        /// <summary>The window opened while a download from the panel goes on (or ended unseen): shows it again.</summary>
        private void RestoreSession()
        {
            var s = Session.Current;
            if (s == null) return;
            if (!s.Running && DateTime.UtcNow - s.EndedAt > TimeSpan.FromMinutes(30)) { Session.Current = null; return; }   // long ago
            _restoring = true;
            _box.Text = s.Link.ToString();
            _restoring = false;
            _link = s.Link;
            _expanded = true;
            _panel.Visibility = Visibility.Visible;
            _close.Visibility = Visibility.Visible;
            // The choice it was started with.
            _audio = s.Choice.Audio;
            _height = s.Choice.MaxHeight;
            int vf = Array.FindIndex(VideoFormats, f => f.Name.Equals(s.Choice.VideoFormat, StringComparison.OrdinalIgnoreCase));
            int af = Array.FindIndex(AudioFormats, f => f.Name.Equals(s.Choice.AudioFormat, StringComparison.OrdinalIgnoreCase));
            if (vf >= 0) _videoFormat = vf;
            if (af >= 0) _audioFormat = af;
            if (s.Choice.AudioKbps > 0) _mp3Kbps = s.Choice.AudioKbps;
            _playlist = s.Choice.Playlist;
            UpdateScope();
            if (s.Details != null) ShowDetails(s.Details);
            else
            {
                string site = VideoDownloader.SiteName(s.Link) ?? s.Link.Host;
                _title.Text = site;
                _meta.Text = s.Link.Host;
                _kindRow.Visibility = Visibility.Collapsed;
            }
            _sawRunning = s.Running;
            Attach(s);
        }

        /// <summary>Shows the download as it is now: going, done or failed.</summary>
        private void Render()
        {
            var s = _session;
            if (s == null || _closing) return;
            _busy = s.Running;
            double dim = s.Running ? 0.55 : 1;
            foreach (UIElement o in _options.Children) o.Opacity = dim;
            _kindRow.Opacity = dim;
            _scopeRow.Opacity = dim;
            _formatRow.Opacity = dim;
            _download.Opacity = s.Running ? 0.6 : 1;
            _download.Cursor = s.Running ? Cursors.Arrow : Cursors.Hand;
            if (s.Running)
            {
                _done = false;
                _progressBox.Visibility = Visibility.Visible;
                _fill.Background = Accent;
                if (s.Fraction < _fraction) { _fill.BeginAnimation(WidthProperty, null); _fill.Width = 0; }   // FFmpeg's bar, then the video's
                SetFill(s.Fraction);
                _progressLeft.Text = s.Left;
                _progressRight.Text = s.Right;
                SetMessage("", _inkMuted);
                SetButton(Lang.T("يتحمّل…"), "", Accent);
            }
            else if (s.Ok)
            {
                _done = true;
                s.Shown = true;
                _progressBox.Visibility = Visibility.Visible;
                SetFill(1);
                _fill.Background = Good;
                _progressLeft.Text = s.Left;
                _progressRight.Text = "";
                SetMessage("", _inkMuted);
                SetButton(Lang.T("افتح المجلد"), "", Good);
                if (_sawRunning)
                {
                    // Watched to the end: it's open in its folder already, the panel goes a moment later.
                    _sawRunning = false;
                    var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
                    later.Tick += (_, _) => { later.Stop(); Dismiss(); };
                    later.Start();
                }
            }
            else
            {
                _done = false;
                s.Shown = true;
                _progressBox.Visibility = Visibility.Collapsed;
                SetMessage("⚠ " + s.Error, Warn);
                SetButton(Lang.T("حاول مرة ثانية"), "", Accent);
            }
        }

        private void SetFill(double f)
        {
            _fraction = f;
            double w = Math.Max(0, _track.ActualWidth * f);
            if (Motion && w > _fill.Width) _fill.BeginAnimation(WidthProperty, new DoubleAnimation(w, Ms(200)));
            else { _fill.BeginAnimation(WidthProperty, null); _fill.Width = w; }
        }

        private void SetButton(string text, string glyph, Brush back)
        {
            _downloadText.Text = text;
            _downloadIcon.Text = glyph;
            _download.Background = back;
        }

        private void SetMessage(string text, Brush color)
        {
            _message.Text = text;
            _message.Foreground = color;
        }

        /// <summary>Seconds as 0:32, 3:05 or 1:02:10.</summary>
        private static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Round(seconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        /// <summary>"That's not a link": a short side-to-side shake, like a wrong password on a Mac.</summary>
        private void Shake()
        {
            if (!Motion) { System.Media.SystemSounds.Beep.Play(); return; }
            var a = new DoubleAnimationUsingKeyFrames { Duration = Ms(360) };
            double[] xs = { 0, -12, 10, -7, 5, -2, 0 };
            for (int i = 0; i < xs.Length; i++)
                a.KeyFrames.Add(new EasingDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 60))));
            _shake.BeginAnimation(TranslateTransform.XProperty, a);
        }

        /// <summary>Closes it. A download in the panel goes on (the tray shows it, and it opens in its folder when done).</summary>
        public void Dismiss()
        {
            if (_closing) return;
            _closing = true;
            if (!Motion) { Close(); return; }
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(Opacity, 0, Ms(140)) { EasingFunction = ease };
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.97, Ms(140)) { EasingFunction = ease });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.97, Ms(140)) { EasingFunction = ease });
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}
