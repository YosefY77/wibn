using System;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text;
using System.Threading;

namespace WinPlus
{
    /// <summary>
    /// Wibn's log. Everything goes in taskbar.log (with the DLL's lines); errors also go, in full, in
    /// crash.log: date, version, thread and the whole exception. Some crashes can't be caught inside
    /// the app (an AccessViolation, a crash in native code): Windows writes those in its Application
    /// log, and the next start copies them into crash.log (<see cref="CheckLastRun"/>).
    /// </summary>
    internal static class CrashLog
    {
        private static readonly object Gate = new();
        private static readonly string Dir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus");

        public static string CrashFile => Path.Combine(Dir, "crash.log");
        private static string RunningFile => Path.Combine(Dir, "running.txt");
        private static string CheckedFile => Path.Combine(Dir, "crash-check.txt");

        public static void Write(string where, Exception? ex)
        {
            Append($"CRASH ({where}): {ex}");
            Crash($"Error in: {where}", ex?.ToString() ?? "(no details)");
        }

        /// <summary>A plain line in the log (e.g. when the app starts).</summary>
        public static void Note(string text) => Append(text);

        private static void Append(string text)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                lock (Gate)
                    File.AppendAllText(Path.Combine(Dir, "taskbar.log"),
                        $"{DateTime.Now:HH:mm:ss.fff} [app] {text}\r\n");
            }
            catch { }
        }

        /// <summary>One full entry in crash.log.</summary>
        private static void Crash(string title, string details)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var t = Thread.CurrentThread;
                var sb = new StringBuilder();
                sb.Append("==== ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append("  Wibn ").Append(UpdateChecker.Current)
                  .Append("  Windows ").Append(Environment.OSVersion.Version)
                  .Append("  thread ").Append(t.ManagedThreadId)
                  .Append(string.IsNullOrEmpty(t.Name) ? "" : $" \"{t.Name}\"")
                  .Append(t.IsThreadPoolThread ? " (pool)" : "")
                  .Append("\r\n").Append(title).Append("\r\n").Append(details).Append("\r\n\r\n");
                lock (Gate)
                {
                    // Kept small: an old one is moved aside once it passes 1 MB.
                    var f = new FileInfo(CrashFile);
                    if (f.Exists && f.Length > 1_000_000)
                        File.Move(CrashFile, Path.Combine(Dir, "crash.old.log"), overwrite: true);
                    File.AppendAllText(CrashFile, sb.ToString());
                }
            }
            catch { }
        }

        // ---- Crashes the app couldn't write itself ------------------------------------------------

        /// <summary>
        /// At start: did Wibn close last time without going through "exit"? Then copy what Windows wrote about
        /// WinPlus.exe since the last check (.NET Runtime 1026 / 1023, Application Error 1000) into crash.log.
        /// Runs in the background; nothing here may stop the app from starting.
        /// </summary>
        public static void CheckLastRun()
        {
            bool unclean;
            try { unclean = File.Exists(RunningFile); } catch { unclean = false; }
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(RunningFile, DateTime.Now.ToString("o"));
            }
            catch { }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var since = DateTime.Now.AddDays(-7);
                    try
                    {
                        if (File.Exists(CheckedFile) && DateTime.TryParse(File.ReadAllText(CheckedFile).Trim(), null,
                                System.Globalization.DateTimeStyles.RoundtripKind, out var last) && last > since)
                            since = last;
                    }
                    catch { }
                    var checkedAt = DateTime.Now;

                    int found = ReadWindowsCrashes(since);
                    if (unclean && found == 0)
                        Crash("Wibn closed without exiting last time",
                              "Windows has no report of it (the PC was turned off, the process was ended, or it closed itself).");
                    if (found > 0) Note($"last time Wibn crashed: {found} report(s) copied into crash.log");

                    File.WriteAllText(CheckedFile, checkedAt.ToString("o"));
                }
                catch (Exception ex) { Append("crash check failed: " + ex.Message); }
            });
        }

        /// <summary>Wibn is closing normally (not a crash).</summary>
        public static void CleanExit()
        {
            try { File.Delete(RunningFile); } catch { }
        }

        private static int ReadWindowsCrashes(DateTime since)
        {
            string from = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string query =
                "*[System[(Provider[@Name='.NET Runtime'] and (EventID=1026 or EventID=1023)) or " +
                "(Provider[@Name='Application Error'] and EventID=1000)] and " +
                $"System[TimeCreated[@SystemTime>='{from}']]]";
            int count = 0;
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query));
            for (EventRecord? e = reader.ReadEvent(); e != null; e = reader.ReadEvent())
            {
                using (e)
                {
                    string text;
                    try { text = e.FormatDescription() ?? ""; } catch { text = ""; }
                    if (text.Length == 0)
                    {
                        // No message file for it: the raw values still say what happened.
                        var parts = new StringBuilder();
                        foreach (var p in e.Properties) parts.Append(p.Value).Append("\r\n");
                        text = parts.ToString();
                    }
                    if (text.IndexOf("WinPlus.exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    count++;
                    Crash($"Wibn crashed (Windows' report, {e.ProviderName} {e.Id}, at {e.TimeCreated:yyyy-MM-dd HH:mm:ss})",
                          text.Trim());
                }
            }
            return count;
        }
    }
}
