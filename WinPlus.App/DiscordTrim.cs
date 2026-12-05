using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinPlus
{
    /// <summary>
    /// "Lighter Discord": Discord and Dorion keep about a gigabyte of memory, most of it pages they touched once and
    /// don't need now. While one isn't in front (a minute after you left it), every couple of minutes Wibn tells
    /// Windows to take back what it isn't using (EmptyWorkingSet on it and all its helper processes); what it needs
    /// comes back by itself as it's used. Never while it's in front, so it never stutters under your hands.
    /// Measured on Dorion: 1,162 MB → 119 MB at once, about 500 MB a minute later.
    /// </summary>
    internal static class DiscordTrim
    {
        private static Timer? _timer;
        private const int CheckMs = 20_000, AwayMs = 60_000, EveryMs = 120_000;
        private static readonly Dictionary<int, long> _lastSeen = new(), _lastTrim = new();   // by root process

        public static void Apply()
        {
            if (SettingsStore.DiscordTrim) _timer ??= new Timer(_ => Tick(), null, 30_000, CheckMs);
            else { _timer?.Dispose(); _timer = null; }
        }

        private static void Tick()
        {
            try
            {
                var roots = Roots();
                if (roots.Count == 0) { _lastSeen.Clear(); _lastTrim.Clear(); return; }
                var parents = ParentMap();
                GetWindowThreadProcessId(GetForegroundWindow(), out uint fgPid);
                long now = Environment.TickCount64;
                foreach (var gone in new List<int>(_lastSeen.Keys)) if (!roots.Contains(gone)) { _lastSeen.Remove(gone); _lastTrim.Remove(gone); }
                foreach (int root in roots)
                {
                    var tree = Tree(root, parents);
                    if (tree.Contains((int)fgPid)) { _lastSeen[root] = now; continue; }   // in front: never
                    if (!_lastSeen.TryGetValue(root, out long seen)) _lastSeen[root] = seen = now;
                    if (now - seen < AwayMs) continue;
                    if (_lastTrim.TryGetValue(root, out long last) && now - last < EveryMs) continue;
                    _lastTrim[root] = now;
                    foreach (int pid in tree) TrimProcess(pid);
                }
            }
            catch (Exception ex) { CrashLog.Write("discord trim", ex); }
        }

        /// <summary>The main process of each Discord (Discord, PTB, Canary) and of Wibn's Dorion.</summary>
        private static List<int> Roots()
        {
            var list = new List<int>();
            string dorionDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "Dorion");
            foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary", "Dorion" })
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        // Discord's helpers have the same name: only the one whose parent isn't a Discord too.
                        if (name == "Dorion" && !(p.MainModule?.FileName ?? "").StartsWith(dorionDir, StringComparison.OrdinalIgnoreCase)) continue;
                        list.Add(p.Id);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            var parents = ParentMap();
            list.RemoveAll(pid => parents.TryGetValue(pid, out int parent) && list.Contains(parent));
            return list;
        }

        private static HashSet<int> Tree(int root, Dictionary<int, int> parents)
        {
            var set = new HashSet<int> { root };
            bool added;
            do
            {
                added = false;
                foreach (var (pid, parent) in parents)
                    if (set.Contains(parent) && set.Add(pid)) added = true;
            } while (added);
            return set;
        }

        private static void TrimProcess(int pid)
        {
            IntPtr h = OpenProcess(0x0100 /* SET_QUOTA */ | 0x0400 /* QUERY_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return;
            try { EmptyWorkingSet(h); } finally { CloseHandle(h); }
        }

        private static Dictionary<int, int> ParentMap()
        {
            var map = new Dictionary<int, int>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2 /* PROCESS */, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                    map[(int)e.th32ProcessID] = (int)e.th32ParentProcessID;
            }
            finally { CloseHandle(snap); }
            return map;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
