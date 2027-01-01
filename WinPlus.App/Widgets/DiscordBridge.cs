using System;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace WinPlus
{
    /// <summary>
    /// Talks with Discord through Wibn's Vencord plugin (discord-mod\plugins\WibnIsland.ts): Discord doesn't tell
    /// other apps who's in your voice room or who's talking, but a plugin inside it can. The plugin sends what it
    /// sees here (a small web server on this PC only, 127.0.0.1:47863) each time it changes, and asks here for
    /// commands (mute, deafen, leave, send a message), waiting until there's one (no checking on a timer).
    /// Only Discord's own pages may talk to it (their Origin).
    /// </summary>
    internal static class DiscordBridge
    {
        public const int Port = 47863;

        public sealed class Member
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("user")] public string User { get; set; } = "";
            [JsonPropertyName("avatar")] public string Avatar { get; set; } = "";
            [JsonPropertyName("speaking")] public bool Speaking { get; set; }
            [JsonPropertyName("muted")] public bool Muted { get; set; }
            [JsonPropertyName("deafened")] public bool Deafened { get; set; }
            // Their sound for you, and what you may do to them in the room (as Discord's own right-click on them).
            [JsonPropertyName("localMuted")] public bool LocalMuted { get; set; }
            [JsonPropertyName("soundboardMuted")] public bool SoundboardMuted { get; set; }
            [JsonPropertyName("volume")] public int Volume { get; set; } = 100;   // 0..200, 100 as it comes
            [JsonPropertyName("serverMuted")] public bool ServerMuted { get; set; }
            [JsonPropertyName("serverDeafened")] public bool ServerDeafened { get; set; }
            [JsonPropertyName("canMute")] public bool CanMute { get; set; }
            [JsonPropertyName("canDeafen")] public bool CanDeafen { get; set; }
            [JsonPropertyName("canMove")] public bool CanMove { get; set; }
        }

        public sealed class Room
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("guild")] public string Guild { get; set; } = "";
        }

        public sealed class ChatMessage
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("avatar")] public string Avatar { get; set; } = "";
            [JsonPropertyName("text")] public string Text { get; set; } = "";
            [JsonPropertyName("time")] public double Time { get; set; }
        }

        public sealed class State
        {
            [JsonPropertyName("chat")] public List<ChatMessage> Chat { get; set; } = new();
            [JsonPropertyName("streaming")] public bool Streaming { get; set; }
            [JsonPropertyName("me")] public Member? Me { get; set; }
            [JsonPropertyName("voice")] public Room? Voice { get; set; }
            [JsonPropertyName("members")] public List<Member> Members { get; set; } = new();
            [JsonPropertyName("selfMute")] public bool SelfMute { get; set; }
            [JsonPropertyName("selfDeaf")] public bool SelfDeaf { get; set; }
        }

        public sealed class Source
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("thumb")] public string Thumb { get; set; } = "";
            [JsonPropertyName("screen")] public bool Screen { get; set; }
        }

        /// <summary>A message to you alone: a mention of you (not @everyone or a role), or a DM.</summary>
        public sealed class Notice
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("channelId")] public string ChannelId { get; set; } = "";
            [JsonPropertyName("guildId")] public string GuildId { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("avatar")] public string Avatar { get; set; } = "";
            [JsonPropertyName("text")] public string Text { get; set; } = "";
            [JsonPropertyName("where")] public string Where { get; set; } = "";   // "server • #channel", or empty for a DM
            [JsonPropertyName("time")] public long Time { get; set; }
            [JsonPropertyName("dnd")] public bool DoNotDisturb { get; set; }   // you were on "do not disturb" when it came
            [JsonPropertyName("media")] public List<MediaItem> Media { get; set; } = new();
            [JsonIgnore] public bool Read { get; set; }   // read in Discord (Discord tells), or "read all" here
        }

        /// <summary>A picture, GIF, video or sticker in a message ("image", "gif", "gifv": a looping GIF video, "video").</summary>
        public sealed class MediaItem
        {
            [JsonPropertyName("kind")] public string Kind { get; set; } = "";
            [JsonPropertyName("url")] public string Url { get; set; } = "";
            [JsonPropertyName("width")] public int Width { get; set; }
            [JsonPropertyName("height")] public int Height { get; set; }
        }

        /// <summary>Someone calling you (a DM or group call ringing), or that call no longer ringing (Ended).</summary>
        public sealed class Call
        {
            [JsonPropertyName("channelId")] public string ChannelId { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("avatar")] public string Avatar { get; set; } = "";
            [JsonPropertyName("group")] public bool Group { get; set; }
            [JsonPropertyName("ended")] public bool Ended { get; set; }
        }

        /// <summary>A call started ringing you, or stopped (on the UI thread).</summary>
        public static event Action<Call>? CallChanged;
        public static void Answer(Call c) => Send(new { type = "answer", channelId = c.ChannelId });
        public static void Decline(Call c) => Send(new { type = "decline", channelId = c.ChannelId });

        /// <summary>The messages to you since Wibn started, the newest first (50 at most).</summary>
        public static readonly List<Notice> Notices = new();
        /// <summary>How many Discord hasn't read yet (the red number on the bell). Ignoring one doesn't read it.</summary>
        public static int Unread => Notices.Count(n => !n.Read);
        /// <summary>Some were read or taken away (the bell's number changed).</summary>
        public static event Action? ReadChanged;

        /// <summary>All read, here and in Discord (its channels marked read there too).</summary>
        public static void ReadAll() { foreach (var n in Notices) n.Read = true; Send(new { type = "readall" }); ReadChanged?.Invoke(); }
        public static void MarkRead(Notice n) { if (n.Read) return; n.Read = true; ReadChanged?.Invoke(); }
        public static void Remove(Notice n) { if (Notices.Remove(n)) ReadChanged?.Invoke(); }
        /// <summary>A message to you came again with more (its GIF or link preview, which Discord adds a moment later).</summary>
        public static event Action<Notice>? NoticeChanged;
        /// <summary>A new message to you (on the UI thread).</summary>
        public static event Action<Notice>? Noticed;

        /// <summary>A reply to a message to you, in its channel, as a reply to it.</summary>
        public static void Reply(Notice n, string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) Send(new { type = "reply", channelId = n.ChannelId, guildId = n.GuildId, messageId = n.Id, text });
        }

        /// <summary>The windows and screens Discord can share (asked with <see cref="AskSources"/>), and when they came.</summary>
        public static List<Source>? Sources { get; private set; }
        public static event Action? SourcesChanged;

        /// <summary>What Discord told last (null: nothing yet).</summary>
        public static State? Now { get; private set; }

        /// <summary>Discord asked for commands lately (the plugin is there and running).</summary>
        public static bool Connected => DateTime.UtcNow - _lastSeen < TimeSpan.FromSeconds(35);

        /// <summary>Discord told something new (on the UI thread).</summary>
        public static event Action? Changed;

        private static TcpListener? _listener;
        private static CancellationTokenSource? _stop;
        private static DateTime _lastSeen = DateTime.MinValue;
        private static readonly Queue<string> _commands = new();
        private static readonly SemaphoreSlim _commandReady = new(0);
        private static int _users;

        /// <summary>Starts listening (counted: each user calls Start and Stop once).</summary>
        public static void Start()
        {
            if (Interlocked.Increment(ref _users) > 1) return;
            try
            {
                _stop = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                var token = _stop.Token;
                _ = Task.Run(() => Accept(token));
                TaskbarDiag.Log($"discord bridge: listening on 127.0.0.1:{Port}");
            }
            catch (Exception ex) { CrashLog.Write("discord bridge", ex); TaskbarDiag.Log("discord bridge: couldn't listen (" + ex.Message + ")"); }
        }

        public static void Stop()
        {
            if (Interlocked.Decrement(ref _users) > 0) return;
            _users = 0;
            try { _stop?.Cancel(); _listener?.Stop(); } catch { }
            _listener = null;
        }

        // ---- Commands for Discord --------------------------------------------------------------------

        public static void ToggleMute() => Send(new { type = "mute" });
        public static void ToggleDeafen() => Send(new { type = "deafen" });
        public static void Leave() => Send(new { type = "leave" });
        /// <summary>Discord's own screen share (its picker, in Discord's window).</summary>
        public static void ScreenShare() => Send(new { type = "screenshare" });
        /// <summary>The room's chat loaded in Discord (if it hasn't been opened there yet).</summary>
        public static void LoadChat() => Send(new { type = "chat" });
        /// <summary>Asks Discord for the windows and screens it can share (they come in <see cref="SourcesChanged"/>).</summary>
        /// <summary>The windows and screens again (<paramref name="keep"/>: the ones shown stay until the new ones come).</summary>
        public static void AskSources(bool keep = false) { if (!keep) Sources = null; Send(new { type = "sources" }); }
        public static void Stream(Source s) => Send(new { type = "stream", id = s.Id, name = s.Name });
        public static void StopStream() => Send(new { type = "stopstream" });
        public static void Message(string text) { if (!string.IsNullOrWhiteSpace(text)) Send(new { type = "send", text }); }

        // Someone in the room (a right-click on them in the island):
        public static void LocalMute(string id) => Send(new { type = "localmute", id });
        public static void SoundboardMute(string id) => Send(new { type = "soundboardmute", id });
        public static void Volume(string id, int value) => Send(new { type = "volume", id, value });
        public static void ServerMute(string id, bool on) => Send(new { type = "servermute", id, on });
        public static void ServerDeafen(string id, bool on) => Send(new { type = "serverdeafen", id, on });
        public static void Disconnect(string id) => Send(new { type = "disconnect", id });
        public static void OpenDm(string id) => Send(new { type = "dm", id });

        private static void Send(object command)
        {
            lock (_commands) _commands.Enqueue(JsonSerializer.Serialize(command));
            _commandReady.Release();
        }

        // ---- The small web server ------------------------------------------------------------------

        private static async Task Accept(CancellationToken token)
        {
            var listener = _listener;
            while (!token.IsCancellationRequested && listener != null)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(token); }
                catch { break; }
                _ = Task.Run(() => Handle(client, token));
            }
        }

        private static async Task Handle(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var (method, path, headers, body) = await Read(stream, token);
                    if (method.Length == 0) return;
                    headers.TryGetValue("origin", out var origin);
                    // Only Discord (its app and its website), not any page in a browser on this PC.
                    bool allowed = origin != null && (origin == "https://discord.com" || origin.EndsWith(".discord.com", StringComparison.Ordinal));
                    if (!allowed) { await Reply(stream, 403, "", origin, token); return; }
                    if (method == "OPTIONS") { await Reply(stream, 204, "", origin, token); return; }

                    if (method == "POST" && path.StartsWith("/state", StringComparison.Ordinal))
                    {
                        _lastSeen = DateTime.UtcNow;
                        State? state = null;
                        try { state = JsonSerializer.Deserialize<State>(body); } catch (Exception ex) { CrashLog.Write("discord bridge state", ex); }
                        await Reply(stream, 200, "ok", origin, token);
                        if (state != null)
                            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { Now = state; Changed?.Invoke(); }));
                        return;
                    }

                    if (method == "POST" && path.StartsWith("/notify", StringComparison.Ordinal))
                    {
                        Notice? notice = null;
                        try { notice = JsonSerializer.Deserialize<Notice>(body); } catch (Exception ex) { CrashLog.Write("discord bridge notice", ex); }
                        await Reply(stream, 200, "ok", origin, token);
                        if (notice != null)
                            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                int known = Notices.FindIndex(x => x.Id == notice.Id);
                                if (known >= 0) { notice.Time = Notices[known].Time; notice.Read = Notices[known].Read; Notices[known] = notice; NoticeChanged?.Invoke(notice); return; }
                                Notices.Insert(0, notice);
                                if (Notices.Count > 50) Notices.RemoveRange(50, Notices.Count - 50);
                                Noticed?.Invoke(notice);
                            }));
                        return;
                    }

                    if (method == "POST" && path.StartsWith("/call", StringComparison.Ordinal))
                    {
                        Call? call = null;
                        try { call = JsonSerializer.Deserialize<Call>(body); } catch (Exception ex) { CrashLog.Write("discord bridge call", ex); }
                        await Reply(stream, 200, "ok", origin, token);
                        if (call != null) Application.Current?.Dispatcher.BeginInvoke(new Action(() => CallChanged?.Invoke(call)));
                        return;
                    }

                    if (method == "POST" && path.StartsWith("/log", StringComparison.Ordinal))
                    {
                        // A line from the plugin (what happened in Discord, which has no log of its own to read here).
                        await Reply(stream, 200, "ok", origin, token);
                        TaskbarDiag.Log("discord plugin: " + (body.Length > 400 ? body[..400] : body));
                        return;
                    }

                    if (method == "POST" && path.StartsWith("/read", StringComparison.Ordinal))
                    {
                        // Which of the messages to you Discord has read now: the bell counts as Discord does.
                        HashSet<string>? read = null;
                        try { read = JsonSerializer.Deserialize<HashSet<string>>(body); } catch (Exception ex) { CrashLog.Write("discord bridge read", ex); }
                        await Reply(stream, 200, "ok", origin, token);
                        if (read != null)
                            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                bool changed = false;
                                foreach (var n in Notices)
                                {
                                    bool r = read.Contains(n.Id);
                                    if (n.Read != r) { n.Read = r; changed = true; }
                                }
                                if (changed) ReadChanged?.Invoke();
                            }));
                        return;
                    }

                    if (method == "POST" && path.StartsWith("/sources", StringComparison.Ordinal))
                    {
                        List<Source>? list = null;
                        try { list = JsonSerializer.Deserialize<List<Source>>(body); } catch (Exception ex) { CrashLog.Write("discord bridge sources", ex); }
                        await Reply(stream, 200, "ok", origin, token);
                        Application.Current?.Dispatcher.BeginInvoke(new Action(() => { Sources = list ?? new(); SourcesChanged?.Invoke(); }));
                        return;
                    }

                    if (method == "GET" && path.StartsWith("/commands", StringComparison.Ordinal))
                    {
                        _lastSeen = DateTime.UtcNow;
                        // Nothing known yet (Wibn just started): ask the plugin for everything at once.
                        if (Now == null) { await Reply(stream, 200, "[{\"type\":\"hello\"}]", origin, token); return; }
                        // Waits for a command (20 s at most: the plugin asks again at once).
                        await _commandReady.WaitAsync(TimeSpan.FromSeconds(20), token);
                        var list = new List<string>();
                        lock (_commands) while (_commands.Count > 0) list.Add(_commands.Dequeue());
                        await Reply(stream, 200, "[" + string.Join(",", list) + "]", origin, token);
                        return;
                    }
                    await Reply(stream, 404, "", origin, token);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { CrashLog.Write("discord bridge request", ex); }
            }
        }

        /// <summary>One HTTP request: its method, path, headers (lower-case names) and body.</summary>
        private static async Task<(string method, string path, Dictionary<string, string> headers, string body)> Read(NetworkStream stream, CancellationToken token)
        {
            var headers = new Dictionary<string, string>();
            var buffer = new byte[64 * 1024];
            int filled = 0, end = -1;
            while (end < 0)
            {
                if (filled == buffer.Length) return ("", "", headers, "");
                int n = await stream.ReadAsync(buffer.AsMemory(filled), token);
                if (n <= 0) return ("", "", headers, "");
                filled += n;
                for (int i = 3; i < filled; i++)
                    if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' && buffer[i - 1] == '\r' && buffer[i] == '\n') { end = i + 1; break; }
            }
            var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) return ("", "", headers, "");
            foreach (var line in lines[1..])
            {
                int colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
            }
            int length = headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out int l) ? Math.Clamp(l, 0, 4 * 1024 * 1024) : 0;
            var body = new byte[length];
            int have = Math.Min(length, filled - end);
            Array.Copy(buffer, end, body, 0, have);
            while (have < length)
            {
                int n = await stream.ReadAsync(body.AsMemory(have), token);
                if (n <= 0) break;
                have += n;
            }
            return (first[0], first[1], headers, Encoding.UTF8.GetString(body, 0, have));
        }

        private static async Task Reply(NetworkStream stream, int status, string body, string? origin, CancellationToken token)
        {
            string reason = status switch { 200 => "OK", 204 => "No Content", 403 => "Forbidden", _ => "Not Found" };
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = new StringBuilder();
            head.Append($"HTTP/1.1 {status} {reason}\r\n");
            if (origin != null && status != 403)
            {
                head.Append($"Access-Control-Allow-Origin: {origin}\r\n");
                head.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
                head.Append("Access-Control-Allow-Headers: content-type\r\n");
                head.Append("Access-Control-Allow-Private-Network: true\r\n");   // Chromium asks this before a site talks to this PC
            }
            head.Append("Content-Type: application/json; charset=utf-8\r\n");
            head.Append($"Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            var h = Encoding.ASCII.GetBytes(head.ToString());
            await stream.WriteAsync(h, token);
            if (bytes.Length > 0) await stream.WriteAsync(bytes, token);
        }
    }
}
