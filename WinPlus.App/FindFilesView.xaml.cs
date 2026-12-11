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
    /// "Find a file": looks for files and folders whose name holds what was typed (every word, in any
    /// order), or matches a pattern with * and ?. Windows' search index answers first (instantly, for the
    /// folders it indexes); meanwhile several threads walk the drives, folder by folder, for the rest.
    /// Windows' own folder is left out unless asked. What's found shows as it's found; nothing is kept
    /// after the window closes.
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

        /// <summary>One search: what's looked for, and what was found so far (from the index and the walk both, once each).</summary>
        private sealed class Query
        {
            public readonly string Text;
            public readonly bool Wildcard;
            public readonly string[] Words;
            public readonly CancellationTokenSource Cts;
            public readonly ConcurrentQueue<FoundFile> Queue = new();
            private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.OrdinalIgnoreCase);
            public long Seen, Found;
            public volatile string Folder = "";

            public Query(string text, CancellationTokenSource cts)
            {
                Text = text;
                Cts = cts;
                Wildcard = text.IndexOfAny(new[] { '*', '?' }) >= 0;
                Words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            }

            public bool Matches(ReadOnlySpan<char> name)
            {
                if (Wildcard) return FileSystemName.MatchesSimpleExpression(Text, name, ignoreCase: true);
                foreach (string w in Words)
                {
                    if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
                }
                return true;
            }

            public void Add(FoundFile f)
            {
                if (Cts.IsCancellationRequested || !_seen.TryAdd(f.Path, 0)) return;
                Queue.Enqueue(f);
                if (Interlocked.Increment(ref Found) >= MaxResults) Cts.Cancel();
            }
        }

        private async void OnFind(object sender, RoutedEventArgs e)
        {
            string text = NameBox.Text.Trim();
            if (text.Length == 0) { NameBox.Focus(); return; }
            string[] roots = DriveBox.SelectedItem is ComboBoxItem { Tag: string r } && r.Length > 0
                ? new[] { r }
                : DriveBox.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag).Where(t => t.Length > 0).ToArray();
            bool withWindows = WindowsBox.IsChecked == true;

            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            var token = cts.Token;

            _results.Clear();
            EmptyHint.Visibility = Visibility.Collapsed;
            FindButton.Visibility = Visibility.Collapsed;
            StopButton.Visibility = Visibility.Visible;

            var q = new Query(text, cts);

            // Results go into the list a batch at a time, so the window stays smooth while thousands come in.
            void Drain()
            {
                while (_results.Count < MaxResults && q.Queue.TryDequeue(out var f)) _results.Add(f);
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (_, _) =>
            {
                Drain();
                Status.Text = Lang.F("جاري البحث… {0:N0} نتيجة من {1:N0} ملف  —  {2}", _results.Count, Interlocked.Read(ref q.Seen), q.Folder);
            };
            timer.Start();

            var watch = Stopwatch.StartNew();
            try
            {
                // Windows' own index answers at once for the folders it knows (Desktop, Documents, Downloads…);
                // the walk through the drives meanwhile finds everything else.
                var fromIndex = Task.Run(() => SearchIndex(q, roots));
                var walk = Task.Run(() => Walk(q, roots, withWindows), token);
                await Task.WhenAll(fromIndex, walk);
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

            bool full = Interlocked.Read(ref q.Found) >= MaxResults;
            if (_results.Count == 0)
            {
                EmptyHint.Text = Lang.T("ما لقى ملف بهالاسم");
                EmptyHint.Visibility = Visibility.Visible;
            }
            Status.Text = full
                ? Lang.F("هذي أول {0:N0} نتيجة. اكتب الاسم بدقة أكثر عشان تلقاه أسرع.", MaxResults)
                : token.IsCancellationRequested
                    ? Lang.F("توقف البحث. لقى {0:N0} نتيجة.", _results.Count)
                    : Lang.F("خلص البحث: {0:N0} نتيجة من {1:N0} ملف في {2:0.0} ثانية.", _results.Count, Interlocked.Read(ref q.Seen), watch.Elapsed.TotalSeconds);
            if (_results.Count > 0) ResultList.ScrollIntoView(_results[0]);
        }

        private static int Rank(string name, string text)
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(name), text, StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        // ---- Windows' search index (instant, but only the folders it indexes) ----

        private static void SearchIndex(Query q, string[] roots)
        {
            dynamic? conn = null, rs = null;
            try
            {
                var connType = Type.GetTypeFromProgID("ADODB.Connection");
                var rsType = Type.GetTypeFromProgID("ADODB.Recordset");
                if (connType == null || rsType == null) return;

                // LIKE: % _ [ in the name are plain characters; * and ? are the user's wildcards.
                static string Like(string s, bool wildcard)
                {
                    s = s.Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
                    return wildcard ? s.Replace('*', '%').Replace('?', '_') : "%" + s + "%";
                }
                string where = q.Wildcard
                    ? $"System.FileName LIKE '{Like(q.Text, true)}'"
                    : string.Join(" AND ", q.Words.Select(w => $"System.FileName LIKE '{Like(w, false)}'"));
                string scope = string.Join(" OR ", roots.Select(r => $"SCOPE='file:{r.Replace('\\', '/').Replace("'", "''")}'"));
                string sql = $"SELECT TOP {MaxResults} System.ItemPathDisplay, System.Size, System.DateModified, System.ItemType " +
                             $"FROM SystemIndex WHERE ({where}) AND ({scope})";

                conn = Activator.CreateInstance(connType)!;
                conn.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
                rs = Activator.CreateInstance(rsType)!;
                rs.Open(sql, conn);
                while (!(bool)rs.EOF && !q.Cts.IsCancellationRequested)
                {
                    object pathV = rs.Fields.Item("System.ItemPathDisplay").Value;
                    if (pathV is string path && path.Length > 2 && path[1] == ':')
                    {
                        object sizeV = rs.Fields.Item("System.Size").Value;
                        object dateV = rs.Fields.Item("System.DateModified").Value;
                        object typeV = rs.Fields.Item("System.ItemType").Value;
                        bool folder = typeV is string t && t.Equals("Directory", StringComparison.OrdinalIgnoreCase);
                        long size = sizeV is null or DBNull ? 0 : Convert.ToInt64(sizeV);
                        DateTime date = dateV is DateTime d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : DateTime.MinValue;
                        if (q.Matches(Path.GetFileName(path.AsSpan()))) q.Add(new FoundFile(path, folder, size, date));
                    }
                    rs.MoveNext();
                }
            }
            catch (Exception ex)
            {
                CrashLog.Note("find files: Windows' index not available: " + ex.Message);   // the walk still finds everything
            }
            finally
            {
                try { rs?.Close(); } catch { }
                try { conn?.Close(); } catch { }
            }
        }

        // ---- The walk through the drives: several folders at once ---------------

        private static void Walk(Query q, string[] roots, bool withWindows)
        {
            var token = q.Cts.Token;
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                skip.Add(root + "$Recycle.Bin");
                skip.Add(root + "System Volume Information");
            }
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!withWindows && windows.Length > 0) skip.Add(windows);

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.Offline,
                BufferSize = 64 * 1024,   // fewer trips to the file system for folders with many files
            };

            // Folders still to read. Each thread takes one, reads it, and puts the folders inside it back here.
            var todo = new ConcurrentStack<string>(roots);
            int pending = roots.Length;   // folders put in and not finished yet
            int threads = Math.Clamp(Environment.ProcessorCount, 2, 8);

            void Worker()
            {
                long seen = 0;
                var spin = new SpinWait();
                while (!token.IsCancellationRequested)
                {
                    if (!todo.TryPop(out string? dir))
                    {
                        if (Volatile.Read(ref pending) == 0) break;
                        spin.SpinOnce();
                        continue;
                    }
                    spin.Reset();
                    try
                    {
                        var entries = new FileSystemEnumerable<FoundFile>(
                            dir,
                            // Only a name that matches becomes a string: the rest is looked at in place.
                            (ref FileSystemEntry entry) => new FoundFile(entry.ToFullPath(), entry.IsDirectory,
                                                                         entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                            options)
                        {
                            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                            {
                                seen++;
                                // A folder (not a link to another place) is read later by whichever thread is free.
                                if (entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0)
                                {
                                    string sub = entry.ToFullPath();
                                    if (!skip.Contains(sub))
                                    {
                                        Interlocked.Increment(ref pending);
                                        todo.Push(sub);
                                    }
                                }
                                return q.Matches(entry.FileName);
                            },
                        };
                        foreach (var f in entries) q.Add(f);
                    }
                    catch (Exception) { }   // a folder that went away or can't be read: skip it
                    finally
                    {
                        Interlocked.Decrement(ref pending);
                    }
                    if (seen >= 2048)
                    {
                        Interlocked.Add(ref q.Seen, seen);
                        seen = 0;
                        q.Folder = dir;
                    }
                }
                Interlocked.Add(ref q.Seen, seen);
            }

            var all = new Thread[threads];
            for (int i = 0; i < threads; i++)
            {
                all[i] = new Thread(Worker) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "find files" };
                all[i].Start();
            }
            foreach (var t in all) t.Join();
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
