using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>One file or folder the search found.</summary>
    public sealed class FoundFile
    {
        private static readonly Brush FolderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xC5, 0x42)));
        private static readonly Brush FileBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0xB4, 0xF8)));
        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        public FoundFile(string path, bool isFolder, long size, DateTime modified)
        {
            Path = path; IsFolder = isFolder; Size = size; Modified = modified;
        }

        public string Path { get; }
        public bool IsFolder { get; }
        public long Size { get; }
        public DateTime Modified { get; }
        public string Name => System.IO.Path.GetFileName(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Glyph => IsFolder ? "" : "";
        public Brush GlyphBrush => IsFolder ? FolderBrush : FileBrush;
        public string SizeText => IsFolder ? Lang.T("مجلد") : ShellOps.FormatSize(Size);
        public string DateText => Modified.ToLocalTime().ToString("yyyy/MM/dd");
    }

    /// <summary>
    /// "Find a file": looks through the drives for files and folders whose name holds what was typed
    /// (every word, in any order), or matches a pattern with * and ?. The drives are searched side by side,
    /// and what's found shows as it's found. Nothing is kept after the window closes.
    /// </summary>
    public partial class FindFilesView : UserControl
    {
        private const int MaxResults = 3000;

        private readonly ObservableCollection<FoundFile> _results = new();
        private CancellationTokenSource? _cts;

        public FindFilesView()
        {
            InitializeComponent();
            ResultList.ItemsSource = _results;

            DriveBox.Items.Add(new ComboBoxItem { Content = Lang.T("كل الأقراص"), Tag = "" });
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)))
            {
                DriveBox.Items.Add(new ComboBoxItem { Content = d.Name.TrimEnd('\\'), Tag = d.RootDirectory.FullName });
            }
            DriveBox.SelectedIndex = 0;
            Loaded += (_, _) => NameBox.Focus();
        }

        /// <summary>Stops the search and drops the results (the window was hidden).</summary>
        public void Release()
        {
            _cts?.Cancel();
            _results.Clear();
        }

        private void OnNameChanged(object sender, TextChangedEventArgs e) =>
            NameHint.Visibility = NameBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void OnNameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { OnFind(sender, e); e.Handled = true; }
            else if (e.Key == Key.Escape && _cts != null) { _cts.Cancel(); e.Handled = true; }
        }

        private void OnStop(object sender, RoutedEventArgs e) => _cts?.Cancel();

        // ---- Search ----------------------------------------------------------

        private sealed class Progress
        {
            public long Seen, Found;
            public volatile string Folder = "";
        }

        private async void OnFind(object sender, RoutedEventArgs e)
        {
            string text = NameBox.Text.Trim();
            if (text.Length == 0) { NameBox.Focus(); return; }
            string[] roots = DriveBox.SelectedItem is ComboBoxItem { Tag: string r } && r.Length > 0
                ? new[] { r }
                : DriveBox.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag).Where(t => t.Length > 0).ToArray();

            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            var token = cts.Token;

            _results.Clear();
            EmptyHint.Visibility = Visibility.Collapsed;
            FindButton.Visibility = Visibility.Collapsed;
            StopButton.Visibility = Visibility.Visible;

            bool wildcard = text.IndexOfAny(new[] { '*', '?' }) >= 0;
            string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var queue = new ConcurrentQueue<FoundFile>();
            var progress = new Progress();

            // Results go into the list a batch at a time, so the window stays smooth while thousands come in.
            void Drain()
            {
                while (_results.Count < MaxResults && queue.TryDequeue(out var f)) _results.Add(f);
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (_, _) =>
            {
                Drain();
                Status.Text = Lang.F("جاري البحث… {0:N0} نتيجة من {1:N0} ملف  —  {2}", _results.Count, progress.Seen, progress.Folder);
            };
            timer.Start();

            var watch = Stopwatch.StartNew();
            try
            {
                await Task.WhenAll(roots.Select(root => Task.Run(() => Search(root, text, wildcard, words, queue, progress, cts), token)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { CrashLog.Write("find files", ex); }
            finally
            {
                timer.Stop();
            }
            if (_cts != cts) return;   // a newer search started meanwhile
            _cts = null;
            Drain();
            FindButton.Visibility = Visibility.Visible;
            StopButton.Visibility = Visibility.Collapsed;

            // The closest names first: exactly what was typed, then names that start with it.
            var sorted = _results.OrderBy(f => Rank(f.Name, text)).ThenBy(f => f.Name.Length).ToList();
            _results.Clear();
            foreach (var f in sorted) _results.Add(f);

            bool full = progress.Found >= MaxResults;
            if (_results.Count == 0)
            {
                EmptyHint.Text = Lang.T("ما لقى ملف بهالاسم");
                EmptyHint.Visibility = Visibility.Visible;
            }
            Status.Text = full
                ? Lang.F("هذي أول {0:N0} نتيجة. اكتب الاسم بدقة أكثر عشان تلقاه أسرع.", MaxResults)
                : token.IsCancellationRequested
                    ? Lang.F("توقف البحث. لقى {0:N0} نتيجة.", _results.Count)
                    : Lang.F("خلص البحث: {0:N0} نتيجة من {1:N0} ملف في {2:0.0} ثانية.", _results.Count, progress.Seen, watch.Elapsed.TotalSeconds);
            if (_results.Count > 0) ResultList.ScrollIntoView(_results[0]);
        }

        private static int Rank(string name, string text)
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(name), text, StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        private static void Search(string root, string text, bool wildcard, string[] words,
                                   ConcurrentQueue<FoundFile> queue, Progress progress, CancellationTokenSource cts)
        {
            var token = cts.Token;
            string[] skip = { root + "$Recycle.Bin", root + "System Volume Information" };
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
            };

            var found = new FileSystemEnumerable<FoundFile>(
                root,
                (ref FileSystemEntry entry) => new FoundFile(entry.ToFullPath(), entry.IsDirectory,
                                                             entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                options)
            {
                // Only a name that matches becomes a string: the rest is looked at in place, so millions of files go by fast.
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    long n = Interlocked.Increment(ref progress.Seen);
                    if ((n & 4095) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                        progress.Folder = entry.Directory.ToString();
                    }
                    var name = entry.FileName;
                    if (wildcard) return FileSystemName.MatchesSimpleExpression(text, name, ignoreCase: true);
                    foreach (string w in words)
                    {
                        if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
                    }
                    return true;
                },
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                {
                    if (entry.Directory.Length > root.Length + 1) return true;   // only the drive's own top folders are skipped
                    string path = entry.ToFullPath();
                    return !skip.Any(s => path.Equals(s, StringComparison.OrdinalIgnoreCase));
                },
            };

            foreach (var f in found)
            {
                queue.Enqueue(f);
                if (Interlocked.Increment(ref progress.Found) >= MaxResults) { cts.Cancel(); break; }
            }
        }

        // ---- What to do with a result -----------------------------------------

        private FoundFile? Selected => ResultList.SelectedItem as FoundFile;

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { OnOpen(sender, e); e.Handled = true; }
        }

        private void OnOpen(object sender, RoutedEventArgs e)
        {
            if (e is MouseButtonEventArgs m && (m.OriginalSource as DependencyObject)?.FindParent<ListBoxItem>() == null) return;
            if (Selected is not { } f) return;
            try { Process.Start(new ProcessStartInfo(f.Path) { UseShellExecute = true }); }
            catch (Exception ex) { Status.Text = ex.Message; }
        }

        private void OnOpenLocation(object sender, RoutedEventArgs e)
        {
            if (Selected is not { } f) return;
            try { Process.Start("explorer.exe", $"/select,\"{f.Path}\""); }
            catch (Exception ex) { Status.Text = ex.Message; }
        }

        private void OnCopyPath(object sender, RoutedEventArgs e)
        {
            if (Selected is not { } f) return;
            try { Clipboard.SetText(f.Path); Status.Text = Lang.T("انتسخ المسار"); }
            catch { }
        }
    }

    internal static class VisualParentExtensions
    {
        public static T? FindParent<T>(this DependencyObject? d) where T : DependencyObject
        {
            while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }
    }
}
