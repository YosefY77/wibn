using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// The "Picture on audio" page: pick a sound (MP3 …) and a picture, and FFmpeg makes an MP4
    /// that shows the picture for the whole sound. Saved next to the sound, never replacing anything.
    /// </summary>
    internal sealed class AudioVideoPage : StackPanel
    {
        private static readonly string[] AudioExt = { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".aiff", ".aif" };
        private static readonly string[] ImageExt = { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

        private string? _audio, _image;
        private readonly TextBlock _audioText, _imageText, _status;
        private readonly Image _preview;
        private readonly Button _make, _cancel, _open;
        private readonly ProgressBar _bar;
        private CancellationTokenSource? _cts;
        private string? _lastOut;

        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public AudioVideoPage()
        {
            AllowDrop = true;
            Drop += OnDrop;
            DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };

            // ---- FFmpeg
            Children.Add(VideoPage.ToolRow(
                "FFmpeg", Lang.T("يحتاجه عشان يسوي المقطع (تقريبًا 140 ميقا)"),
                () => Converter.FindFfmpeg() != null, (p, c) => Converter.DownloadFfmpegAsync(p, c)));

            // ---- The sound
            _audioText = new TextBlock { Style = St("RowDesc"), TextTrimming = TextTrimming.CharacterEllipsis };
            var pickAudio = new Button { Style = St("FlatButton"), Content = Lang.T("اختر…"), Padding = new Thickness(14, 5, 14, 5) };
            pickAudio.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = Lang.T("اختر ملف الصوت"),
                    Filter = Lang.T("الصوت") + " (*.mp3;*.wav;*.m4a…)|" + string.Join(";", AudioExt.Select(x => "*" + x)),
                };
                if (dlg.ShowDialog() == true) SetAudio(dlg.FileName);
            };
            Children.Add(VideoPage.Row(pickAudio, "", Lang.T("الصوت"), _audioText, 3));

            // ---- The picture
            _imageText = new TextBlock { Style = St("RowDesc"), TextTrimming = TextTrimming.CharacterEllipsis };
            var pickImage = new Button { Style = St("FlatButton"), Content = Lang.T("اختر…"), Padding = new Thickness(14, 5, 14, 5) };
            pickImage.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = Lang.T("اختر الصورة"),
                    Filter = Lang.T("الصور") + " (*.jpg;*.png;*.webp…)|" + string.Join(";", ImageExt.Select(x => "*" + x)),
                };
                if (dlg.ShowDialog() == true) SetImage(dlg.FileName);
            };
            Children.Add(VideoPage.Row(pickImage, "", Lang.T("الصورة"), _imageText, 3));

            _preview = new Image
            {
                MaxHeight = 220, MaxWidth = 390, Stretch = Stretch.Uniform, Margin = new Thickness(3, 6, 3, 6),
                HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed,
            };
            Children.Add(_preview);

            // ---- Make it
            _make = new Button { Style = St("AccentButton"), Content = Lang.T("سوّ المقطع"), Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 0, 8, 0) };
            _make.Click += async (_, _) => await MakeAsync();
            _cancel = new Button { Style = St("FlatButton"), Content = Lang.T("إلغاء"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
            _cancel.Click += (_, _) => _cts?.Cancel();
            _open = new Button { Style = St("FlatButton"), Content = Lang.T("افتح مكانه"), Padding = new Thickness(14, 7, 14, 7), Visibility = Visibility.Collapsed };
            _open.Click += (_, _) =>
            {
                if (_lastOut != null) try { Process.Start("explorer.exe", $"/select,\"{_lastOut}\""); } catch { }
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(3, 10, 3, 0) };
            buttons.Children.Add(_make);
            buttons.Children.Add(_cancel);
            buttons.Children.Add(_open);
            Children.Add(buttons);

            _bar = new ProgressBar
            {
                Height = 4, Maximum = 1, Margin = new Thickness(3, 10, 3, 0), Visibility = Visibility.Collapsed,
                Foreground = (Brush)Application.Current.FindResource("Accent"),
                Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x44)), BorderThickness = new Thickness(0),
            };
            Children.Add(_bar);
            _status = new TextBlock { Style = St("RowDesc"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5, 8, 3, 0) };
            Children.Add(_status);

            Update();
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            foreach (var f in files)
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (AudioExt.Contains(ext)) SetAudio(f);
                else if (ImageExt.Contains(ext)) SetImage(f);
            }
        }

        private void SetAudio(string path)
        {
            _audio = path;
            Update();
        }

        private void SetImage(string path)
        {
            _image = path;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;   // don't keep the file locked
                bmp.DecodePixelWidth = 780;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                _preview.Source = bmp;
                _preview.Visibility = Visibility.Visible;
            }
            catch { _preview.Source = null; _preview.Visibility = Visibility.Collapsed; }   // WebP etc.: FFmpeg still reads it
            Update();
        }

        private void Update()
        {
            _audioText.Text = _audio != null ? Path.GetFileName(_audio) : Lang.T("MP3 أو أي ملف صوت. أو اسحبه هنا");
            _imageText.Text = _image != null ? Path.GetFileName(_image) : Lang.T("الصورة اللي تطلع طول المقطع. أو اسحبها هنا");
            _make.IsEnabled = _audio != null && _image != null && _cts == null;
        }

        private async Task MakeAsync()
        {
            if (_audio == null || _image == null) return;
            if (Converter.FindFfmpeg() == null)
            {
                _status.Text = Lang.T("حمّل FFmpeg أول من فوق");
                return;
            }
            string audio = _audio, image = _image;
            string outPath = Converter.UniquePath(Path.Combine(Path.GetDirectoryName(audio)!, Path.GetFileNameWithoutExtension(audio) + ".mp4"));

            _cts = new CancellationTokenSource();
            _make.IsEnabled = false;
            _cancel.Visibility = Visibility.Visible;
            _open.Visibility = Visibility.Collapsed;
            _bar.Value = 0;
            _bar.Visibility = Visibility.Visible;
            _status.Text = Lang.T("جاري التحويل…");
            string? piece = null;   // the 2 seconds of picture that are repeated (a temporary file)
            try
            {
                // Made to play everywhere (Snapchat, WhatsApp, phones): it used to be 4 frames a second and up to
                // 1920 x 1920, which needs H.264 level 5; phones and Snapchat take up to 4.1 (about 1920 x 1080), so
                // the clip came out broken. Now: 30 frames a second, a key frame every 2 s, the picture inside
                // 1920 x 1080 (or 1080 x 1920 standing; a square one 1080 x 1080), even sides, level 4.1.
                // Fast: the picture doesn't change, so only 2 seconds of it are made (one key frame and what follows),
                // and those 2 seconds are repeated, copied as they are, for the whole sound. Making all of it at 30
                // frames a second took about 30 s for a 2-minute song; this takes 2 or 3.
                double seconds = await Converter.ProbeDurationAsync(audio, _cts.Token);
                piece = Path.Combine(Path.GetTempPath(), "wibn-still-" + Guid.NewGuid().ToString("N") + ".mp4");
                await Converter.RunFfmpegAsync(new[]
                {
                    "-loop", "1", "-framerate", "30", "-i", image, "-t", "2",
                    "-vf", "scale='if(gte(iw,ih),min(1920,iw),min(1080,iw))':'if(gte(iw,ih),min(1080,ih),min(1920,ih))'" +
                           ":force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos,setsar=1,format=yuv420p",
                    "-c:v", "libx264", "-tune", "stillimage", "-preset", "veryfast", "-crf", "20", "-r", "30",
                    "-g", "60", "-keyint_min", "60", "-sc_threshold", "0", "-profile:v", "high", "-level:v", "4.1",
                    "-an", piece,
                }, null, _cts.Token);

                // The sound goes first so its length drives the progress. -shortest alone overshoots,
                // so cut at the sound's exact length too.
                var args = new List<string>
                {
                    "-i", audio,
                    "-stream_loop", "-1", "-i", piece,
                    "-map", "1:v:0", "-map", "0:a:0",
                    "-c:v", "copy",
                    "-c:a", "aac", "-b:a", "192k", "-ar", "44100", "-ac", "2",
                    "-shortest",
                };
                if (seconds > 0) { args.Add("-t"); args.Add(seconds.ToString("0.###", CultureInfo.InvariantCulture)); }
                args.AddRange(new[] { "-movflags", "+faststart", outPath });
                await Converter.RunFfmpegAsync(args.ToArray(), new Progress<double>(v => _bar.Value = v), _cts.Token);

                _lastOut = outPath;
                _status.Text = Lang.F("✓ انحفظ: {0}", Path.GetFileName(outPath));
                _open.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(outPath); } catch { }
                _status.Text = Lang.T("انلغى");
            }
            catch (Exception ex)
            {
                try { File.Delete(outPath); } catch { }
                CrashLog.Write("audio to video", ex);
                _status.Text = Lang.T("ما قدر يسوي المقطع. تأكد إن الصوت والصورة سليمين");
            }
            finally
            {
                if (piece != null) try { File.Delete(piece); } catch { }
                _cts.Dispose();
                _cts = null;
                _bar.Visibility = Visibility.Collapsed;
                _cancel.Visibility = Visibility.Collapsed;
                Update();
            }
        }
    }
}
