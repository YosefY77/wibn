/*
 * Wibn island: tells Wibn (on this PC) who's in your voice room, who's talking, and whether you're muted or
 * deafened, so its floating island can show it; and does what you press there: mute, deafen, leave, send a
 * message to the room's chat. Wibn listens on 127.0.0.1:47863 (only this PC; it answers Discord's pages only).
 */
import { getIntlMessage, sendMessage } from "@utils/discord";
import definePlugin from "@utils/types";
import { findByPropsLazy, findStoreLazy } from "@webpack";
import { ChannelStore, FluxDispatcher, GuildMemberStore, GuildStore, MediaEngineStore, MessageActions, MessageStore, PermissionsBits, PermissionStore, PresenceStore, RestAPI, SelectedChannelStore, UserStore, VoiceStateStore } from "@webpack/common";

const VoiceActions = findByPropsLazy("toggleSelfMute", "toggleSelfDeaf");
const ChannelActions = findByPropsLazy("disconnect", "selectVoiceChannel");
const ReadStateStore = findStoreLazy("ReadStateStore");
const StreamingStore = findStoreLazy("ApplicationStreamingStore");
const CallActions = findByPropsLazy("stopRinging", "ring");
// Someone's sound for you only (muted, louder, quieter), as Discord's own right-click on them.
const AudioActions = findByPropsLazy("toggleLocalMute", "setLocalVolume");
const PrivateChannels = findByPropsLazy("openPrivateChannel");

/** A line in Wibn's log (what went wrong here, so it can be fixed: Discord's console isn't seen). */
function report(text: string) {
    console.log("[WibnIsland]", text);
    fetch(BASE + "/log", { method: "POST", headers: { "Content-Type": "text/plain" }, body: text }).catch(() => { });
}

const BASE = "http://127.0.0.1:47863";
const speaking = new Set<string>();
let streaming = false;   // you're sharing your screen
let pushTimer: ReturnType<typeof setTimeout> | undefined;
let running = false;

const sleep = (ms: number) => new Promise(r => setTimeout(r, ms));

/**
 * The person's picture as a PNG address on Discord's picture server, made from their picture's ID (their server
 * picture in that server, if they have one). Made here, not asked from Discord's own helper: that one changed and gave
 * nothing (no pictures in Wibn), and it gives WebP, which Windows can't read without an extra codec. Someone with no
 * picture gets Discord's default one.
 */
function avatarOf(user: any, guildId?: string): string {
    try {
        if (!user?.id) return "";
        const memberAvatar = guildId ? GuildMemberStore.getMember?.(guildId, user.id)?.avatar : null;
        if (memberAvatar) return `https://cdn.discordapp.com/guilds/${guildId}/users/${user.id}/avatars/${memberAvatar}.png?size=64`;
        if (user.avatar) return `https://cdn.discordapp.com/avatars/${user.id}/${user.avatar}.png?size=64`;
        const index = user.discriminator && user.discriminator !== "0" ? Number(user.discriminator) % 5 : Number((BigInt(user.id) >> 22n) % 6n);
        return `https://cdn.discordapp.com/embed/avatars/${index}.png`;
    } catch (e) {
        report("avatar failed: " + String(e));
        return "";
    }
}

function nameOf(user: any): string {
    return user?.globalName || user?.username || "";
}

/** The room's chat (the voice channel's text): its last messages. */
function recentChat(channelId: string) {
    try {
        const list: any = MessageStore.getMessages(channelId);
        const all: any[] = list?.toArray?.() ?? list?._array ?? [];
        return all.slice(-20).map(m => ({
            id: m.id,
            name: nameOf(m.author),
            avatar: avatarOf(m.author),
            text: m.content ?? "",
            time: +new Date(m.timestamp),
        }));
    } catch { return []; }
}

/** The room's chat loaded (Discord loads a channel's messages only when it's opened). */
function loadChat(channelId: string | null | undefined) {
    if (!channelId) return;
    try {
        const list: any = MessageStore.getMessages(channelId);
        const count = list?.length ?? list?._array?.length ?? 0;
        if (count === 0) MessageActions.fetchMessages({ channelId, limit: 25 });
    } catch { }
}

/** Discord's own "share your screen" (its picker: a window or a whole screen, and which screen), in Discord's window. */
function openScreenShare() {
    try { (window as any).DiscordNative?.window?.focus?.(); } catch { }
    let label = "";
    try { label = getIntlMessage("SHARE_YOUR_SCREEN") ?? ""; } catch { }
    const buttons = Array.from(document.querySelectorAll("button[aria-label]")) as HTMLButtonElement[];
    const button = buttons.find(b => label && b.getAttribute("aria-label") === label)
        ?? buttons.find(b => /share your screen|screen share|شاشت|الشاشة/i.test(b.getAttribute("aria-label") ?? ""));
    if (button) button.click();
    else console.warn("[WibnIsland] Discord's screen share button wasn't found");
}

/** The windows and screens you can share, with small pictures, sent to Wibn (its island shows the picker). */
async function sendSources() {
    try {
        const capture = (window as any).DiscordNative?.desktopCapture;
        const sources: any[] = await capture.getDesktopCaptureSources({ types: ["window", "screen"], thumbnailSize: { width: 320, height: 180 } });
        const list = sources.map(s => ({
            id: s.id,
            name: s.name ?? "",
            thumb: s.url ?? "",
            screen: String(s.id).startsWith("screen"),
        }));
        await fetch(BASE + "/sources", { method: "POST", headers: { "Content-Type": "text/plain" }, body: JSON.stringify(list) });
    } catch (e) { console.error("[WibnIsland] sources", e); }
}

/** Are you streaming now (Discord's own record; the events seen here if that can't be read)? */
function isStreaming(): boolean {
    try { return !!StreamingStore.getCurrentUserActiveStream?.(); } catch { return streaming; }
}

/**
 * Shares a window or screen picked in the island, straight away (as Discord's own picker does), with its sound:
 * the event Discord's own "start stream" sends (STREAM_START), dispatched here. (Discord's module with
 * startStream/stopStream isn't found by those names any more: "Reflect.get called on non-object" in the log.)
 */
function startStream(id: string, name: string) {
    const channelId = SelectedChannelStore.getVoiceChannelId();
    if (!channelId) { report("stream: not in a voice channel"); return; }
    const channel: any = ChannelStore.getChannel(channelId);
    const guildId: string | null = channel?.guild_id ?? null;
    try {
        FluxDispatcher.dispatch({
            type: "STREAM_START", streamType: guildId ? "guild" : "call", guildId, channelId, appContext: "APP",
            pid: null, sourceId: id, sourceName: name, audioSourceId: null, sound: true, previewDisabled: false,
        } as any);
    } catch (e) { report("stream: STREAM_START failed: " + String(e)); openScreenShare(); return; }
    setTimeout(() => { if (!isStreaming()) report("stream: no stream 3 s after STREAM_START"); }, 3000);
}

/** The key of your stream now: Discord's own, or made the way Discord makes it. */
function myStreamKey(): string | null {
    try {
        const s: any = StreamingStore.getCurrentUserActiveStream?.();
        if (s) return s.streamType === "guild" ? `guild:${s.guildId}:${s.channelId}:${s.ownerId}` : `call:${s.channelId}:${s.ownerId}`;
    } catch (e) { report("stream: active stream unknown: " + String(e)); }
    const channelId = SelectedChannelStore.getVoiceChannelId();
    const me = UserStore.getCurrentUser();
    if (!channelId || !me) return null;
    const channel: any = ChannelStore.getChannel(channelId);
    return channel?.guild_id ? `guild:${channel.guild_id}:${channelId}:${me.id}` : `call:${channelId}:${me.id}`;
}

/** Stops your stream at once: the event Discord's own "stop stream" sends (STREAM_STOP). */
function stopStream() {
    const key = myStreamKey();
    if (!key) { report("stop stream: no stream key"); return; }
    try { FluxDispatcher.dispatch({ type: "STREAM_STOP", streamKey: key, appContext: "APP" } as any); }
    catch (e) { report("stop stream: STREAM_STOP failed: " + String(e)); return; }
    setTimeout(() => { if (isStreaming()) report("stop stream: still streaming 2 s after STREAM_STOP (" + key + ")"); }, 2000);
}

/** Whether their soundboard sounds are muted for you (Discord's store for it, where this Discord has it). */
function soundboardMuted(userId: string): boolean {
    try {
        const store: any = MediaEngineStore;
        if (typeof store.isLocalSoundboardMuted === "function") return !!store.isLocalSoundboardMuted(userId);
        const mutes = store.getLocalSoundboardMutes?.() ?? store.getSettings?.()?.localSoundboardMutes;
        return Array.isArray(mutes) ? mutes.includes(userId) : !!(mutes && mutes[userId]);
    } catch { return false; }
}

function can(permission: bigint, channel: any): boolean {
    try { return PermissionStore.can(permission, channel); } catch { return false; }
}

/** Something done to someone in the room as the server's moderator would (mute, deafen, move out): Discord's own API. */
function moderate(userId: string, body: any, what: string) {
    const channelId = SelectedChannelStore.getVoiceChannelId();
    const guildId = channelId ? ChannelStore.getChannel(channelId)?.guild_id : null;
    if (!guildId || !userId) return;
    RestAPI.patch({ url: `/guilds/${guildId}/members/${userId}`, body })
        .catch((e: any) => report(`${what} failed: ` + String(e?.body?.message ?? e?.message ?? e)));
}

/** What Wibn shows: you, the voice room (if you're in one), the people in it. */
function snapshot() {
    const me = UserStore.getCurrentUser();
    const channelId = SelectedChannelStore.getVoiceChannelId();
    const channel: any = channelId ? ChannelStore.getChannel(channelId) : null;
    const guildId: string | undefined = channel?.guild_id ?? undefined;
    const guild: any = guildId ? GuildStore.getGuild(guildId) : null;
    const states: Record<string, any> = channelId ? (VoiceStateStore.getVoiceStatesForChannel(channelId) ?? {}) : {};

    const members = Object.values(states).map((s: any) => {
        const user = UserStore.getUser(s.userId);
        return {
            id: s.userId,
            name: nameOf(user),
            user: user?.username ?? "",
            avatar: avatarOf(user, guildId),
            speaking: speaking.has(s.userId),
            muted: !!(s.selfMute || s.mute),
            deafened: !!(s.selfDeaf || s.deaf),
            // For Wibn's right-click on them: their sound for you, and what you're allowed to do to them in the room.
            localMuted: !!MediaEngineStore.isLocalMute?.(s.userId),
            soundboardMuted: soundboardMuted(s.userId),
            volume: Math.round(MediaEngineStore.getLocalVolume?.(s.userId) ?? 100),
            serverMuted: !!s.mute,
            serverDeafened: !!s.deaf,
            canMute: !!(guildId && channel && can(PermissionsBits.MUTE_MEMBERS, channel)),
            canDeafen: !!(guildId && channel && can(PermissionsBits.DEAFEN_MEMBERS, channel)),
            canMove: !!(guildId && channel && can(PermissionsBits.MOVE_MEMBERS, channel)),
        };
    });

    let roomName = channel?.name ?? "";
    if (channel && !roomName) {
        // A call in a DM or group: named after the people in it.
        const ids: string[] = channel.recipients ?? [];
        roomName = ids.map(id => nameOf(UserStore.getUser(id))).filter(Boolean).join(", ");
    }

    return {
        me: me ? { id: me.id, name: nameOf(me), user: me.username, avatar: avatarOf(me), speaking: speaking.has(me.id), muted: false, deafened: false } : null,
        voice: channel ? { id: channel.id, name: roomName, guild: guild?.name ?? "" } : null,
        members,
        chat: channelId ? recentChat(channelId) : [],
        streaming: isStreaming(),
        selfMute: !!MediaEngineStore.isSelfMute?.(),
        selfDeaf: !!MediaEngineStore.isSelfDeaf?.(),
    };
}

/** Pictures, GIFs, videos and stickers in a message (4 at most), for the island to show. */
function mediaOf(message: any) {
    const out: any[] = [];
    const proxied = (x: any) => x?.proxy_url ?? x?.proxyURL ?? x?.url ?? "";
    for (const a of message.attachments ?? []) {
        const type: string = a.content_type ?? a.contentType ?? "";
        const gif = type === "image/gif" || /\.gif$/i.test(a.filename ?? "");
        const kind = gif ? "gif" : type.startsWith("image/") ? "image" : type.startsWith("video/") ? "video" : "";
        if (kind) out.push({ kind, url: kind === "video" ? (a.url ?? proxied(a)) : proxied(a), width: a.width ?? 0, height: a.height ?? 0 });
    }
    for (const e of message.embeds ?? []) {
        const video = e.video, image = e.image ?? e.thumbnail;
        if (e.type === "gifv" && video) out.push({ kind: "gifv", url: proxied(video), width: video.width ?? 0, height: video.height ?? 0 });
        else if (e.type === "image" && image) out.push({ kind: /\.gif(\?|$)/i.test(image.url ?? "") ? "gif" : "image", url: proxied(image), width: image.width ?? 0, height: image.height ?? 0 });
        else if (e.type === "video" && video && !/youtube\.com|youtu\.be/i.test(e.url ?? "")) out.push({ kind: "video", url: proxied(video), width: video.width ?? 0, height: video.height ?? 0 });
    }
    for (const st of message.sticker_items ?? message.stickerItems ?? []) {
        const format = st.format_type ?? st.formatType;
        if (format === 3) continue;   // Lottie stickers: not pictures
        out.push({ kind: format === 4 ? "gif" : "image", url: `https://media.discordapp.net/stickers/${st.id}.${format === 4 ? "gif" : "png"}?size=160`, width: 120, height: 120 });
    }
    return out.slice(0, 4);
}

// The messages sent to Wibn, with their channels (their GIFs and links come a moment later, in an update; and
// Wibn counts them as Discord does: not read until Discord has them read).
const notified = new Map<string, string>();
let readTimer: ReturnType<typeof setTimeout> | undefined;

/** Has Discord read this message (its channel read up to it, or nothing unread there)? */
function isRead(id: string, channelId: string): boolean {
    try {
        const ack: string | undefined = ReadStateStore.ackMessageId?.(channelId);
        if (ack) return BigInt(id) <= BigInt(ack);
        return !ReadStateStore.hasUnread?.(channelId);
    } catch { return false; }
}

/** Tells Wibn which of its messages Discord has read now (a moment after the last change). */
function pushRead() {
    clearTimeout(readTimer);
    readTimer = setTimeout(() => {
        const read = [...notified].filter(([id, ch]) => isRead(id, ch)).map(([id]) => id);
        fetch(BASE + "/read", { method: "POST", headers: { "Content-Type": "text/plain" }, body: JSON.stringify(read) }).catch(() => { });
    }, 150);
}

/** "Read all" in Wibn: Discord reads those channels too (as its own "mark as read"). */
function readAll() {
    const channels = [...new Set(notified.values())];
    try {
        FluxDispatcher.dispatch({
            type: "BULK_ACK", context: "APP",
            channels: channels.map(channelId => ({ channelId, messageId: ReadStateStore.lastMessageId?.(channelId), readStateType: 0 })),
        });
    } catch (e) { console.error("[WibnIsland] read all", e); }
    pushRead();
}

/**
 * A message to you alone (someone mentioned you by name, not @everyone or a role; or wrote to you in a DM):
 * Wibn's island shows it, with a box to reply.
 */
/** That chat is the one open in Discord, and Discord's window is showing (in front, or at least not minimized). */
function chatOpenOnScreen(channelId: string): boolean {
    try {
        if (SelectedChannelStore.getChannelId() !== channelId) return false;
        return document.hasFocus() || document.visibilityState === "visible";
    } catch { return false; }
}

function notifyIfForMe(message: any, channelId: string) {
    const me = UserStore.getCurrentUser();
    if (!me || !message?.author || message.author.id === me.id) return;
    const channel: any = ChannelStore.getChannel(channelId);
    const dm = channel?.type === 1;   // a DM (not a group)
    const mentioned = Array.isArray(message.mentions) && message.mentions.some((u: any) => (u?.id ?? u) === me.id);
    if (!dm && !mentioned) return;
    // The chat is open in Discord and Discord is on the screen: you're reading it there, no notice in Wibn
    // (only once you've gone to another chat, or Discord is minimized, as Discord itself does).
    if (chatOpenOnScreen(channelId) && !notified.has(message.id)) return;
    const author = UserStore.getUser(message.author.id) ?? message.author;
    const guild: any = channel?.guild_id ? GuildStore.getGuild(channel.guild_id) : null;
    // Mentions written as their names; a message with only a picture or a file says so.
    let text: string = (message.content ?? "").replace(/<@!?(\d+)>/g, (_: string, id: string) => "@" + (nameOf(UserStore.getUser(id)) || "user"));
    const media = mediaOf(message);
    // A GIF or picture sent as its link (Discord's GIF picker): the picture shows, not the link.
    if (media.length && /^https?:\/\/\S+$/.test(text.trim()) && (message.embeds ?? []).some((e: any) => e.url === text.trim())) text = "";
    if (!text.trim() && !media.length && message.attachments?.length) text = "📎 " + (message.attachments[0].filename ?? "");
    notified.set(message.id, channelId);
    if (notified.size > 200) notified.delete(notified.keys().next().value as string);
    const notice = {
        id: message.id,
        channelId,
        guildId: channel?.guild_id ?? "",
        name: nameOf(author) || message.author.username || "",
        avatar: avatarOf(author, channel?.guild_id),
        text,
        media,
        where: guild ? `${guild.name} • #${channel?.name ?? ""}` : "",
        time: Date.now(),
        // Your status: on "do not disturb" Wibn doesn't pop it up (unless you told it to anyway).
        dnd: (() => { try { return PresenceStore.getStatus(me.id) === "dnd"; } catch { return false; } })(),
    };
    fetch(BASE + "/notify", { method: "POST", headers: { "Content-Type": "text/plain" }, body: JSON.stringify(notice) }).catch(() => { });
    pushRead();   // (read already, if it's the channel you're looking at)
}

// ---- Calls: someone calling you (a DM or group call ringing you) ---------------------------------------

const ringing = new Set<string>();   // the calls ringing you now (their channels)

/** A call's state changed: ringing you (and you're not in it), or not any more. Wibn shows it with answer / decline. */
function onCall(channelId: string, ringingIds: string[] | undefined) {
    const me = UserStore.getCurrentUser();
    if (!me || !channelId) return;
    const forMe = (ringingIds ?? []).includes(me.id) && SelectedChannelStore.getVoiceChannelId() !== channelId;
    if (forMe === ringing.has(channelId)) return;
    if (forMe) ringing.add(channelId); else ringing.delete(channelId);
    const channel: any = ChannelStore.getChannel(channelId);
    const others: string[] = (channel?.recipients ?? []).filter((id: string) => id !== me.id);
    const first = others.length ? UserStore.getUser(others[0]) : null;
    const call = {
        channelId,
        name: channel?.name || others.map(id => nameOf(UserStore.getUser(id))).filter(Boolean).join(", "),
        avatar: avatarOf(first),
        group: others.length > 1,
        ended: !forMe,
    };
    fetch(BASE + "/call", { method: "POST", headers: { "Content-Type": "text/plain" }, body: JSON.stringify(call) }).catch(() => { });
}

/** Declines a call ringing you (Discord's own "decline"; if it's not found, what went wrong goes to Wibn's log). */
function decline(channelId: string) {
    try { CallActions.stopRinging(channelId); }
    catch (e) { report("call: stopRinging failed: " + String(e)); }
    onCall(channelId, []);
}

/** Tells Wibn, a moment after the last change (many changes at once go together). */
function push() {
    clearTimeout(pushTimer);
    pushTimer = setTimeout(() => {
        // text/plain: a plain request (no preflight); Wibn reads it as JSON.
        fetch(BASE + "/state", { method: "POST", headers: { "Content-Type": "text/plain" }, body: JSON.stringify(snapshot()) }).catch(() => { });
    }, 40);
}

function run(command: any) {
    try {
        switch (command?.type) {
            case "mute": VoiceActions.toggleSelfMute(); break;
            case "deafen": VoiceActions.toggleSelfDeaf(); break;
            case "leave": ChannelActions.disconnect(); break;
            case "screenshare": openScreenShare(); break;
            case "sources": sendSources(); break;
            case "stream": startStream(String(command.id ?? ""), String(command.name ?? "")); break;
            case "stopstream": stopStream(); break;
            case "chat": loadChat(SelectedChannelStore.getVoiceChannelId()); break;
            case "send": {
                const id = SelectedChannelStore.getVoiceChannelId();
                if (id && typeof command.text === "string" && command.text.trim()) sendMessage(id, { content: command.text });
                break;
            }
            case "reply": {
                // A reply (with Discord's reply link to the message) in the message's channel.
                if (typeof command.text === "string" && command.text.trim() && command.channelId)
                    sendMessage(String(command.channelId), { content: command.text }, true, {
                        messageReference: { channel_id: String(command.channelId), message_id: String(command.messageId ?? ""), guild_id: command.guildId || undefined },
                    } as any);
                break;
            }
            case "readall": readAll(); break;
            case "answer": if (command.channelId) { ChannelActions.selectVoiceChannel(String(command.channelId)); onCall(String(command.channelId), []); } break;
            case "decline": if (command.channelId) decline(String(command.channelId)); break;
            case "hello": pushRead(); break;
            // Right-click on someone in the island:
            case "localmute": if (command.id) AudioActions.toggleLocalMute(String(command.id)); break;
            case "soundboardmute":
                if (!command.id) break;
                if (typeof AudioActions.toggleLocalSoundboardMute === "function") AudioActions.toggleLocalSoundboardMute(String(command.id));
                else report("soundboard mute: this Discord has no toggleLocalSoundboardMute");
                break;
            case "volume": if (command.id) AudioActions.setLocalVolume(String(command.id), Math.max(0, Math.min(200, Number(command.value) || 0))); break;
            case "servermute": moderate(String(command.id ?? ""), { mute: !!command.on }, "server mute"); break;
            case "serverdeafen": moderate(String(command.id ?? ""), { deaf: !!command.on }, "server deafen"); break;
            case "disconnect": moderate(String(command.id ?? ""), { channel_id: null }, "disconnect"); break;
            case "dm": if (command.id) PrivateChannels.openPrivateChannel(String(command.id)); break;
        }
    } catch (e) { console.error("[WibnIsland]", e); }
    setTimeout(push, 120);
}

/** Asks Wibn for commands; Wibn answers when there's one (or after a while with none), and it asks again. */
async function listen() {
    while (running) {
        try {
            const r = await fetch(BASE + "/commands");
            if (!r.ok) { await sleep(3000); continue; }
            const list = await r.json();
            if (Array.isArray(list)) for (const c of list) run(c);
        } catch {
            await sleep(3000);   // Wibn isn't running: try again in a while
        }
    }
}

export default definePlugin({
    name: "WibnIsland",
    description: "Shows your voice room in Wibn's floating island (who's in it, who's talking) and lets you mute, deafen, leave and send messages from there; messages to you (mentions and DMs) show there too, with a reply box.",
    authors: [{ name: "hiro", id: 0n }],
    enabledByDefault: true,

    flux: {
        SPEAKING({ userId, speakingFlags }: { userId: string; speakingFlags: number; }) {
            const was = speaking.has(userId);
            if (speakingFlags) speaking.add(userId); else speaking.delete(userId);
            if (was !== speaking.has(userId)) push();
        },
        VOICE_STATE_UPDATES() { push(); },
        AUDIO_TOGGLE_LOCAL_MUTE() { push(); },
        AUDIO_SET_LOCAL_VOLUME() { push(); },
        AUDIO_TOGGLE_LOCAL_SOUNDBOARD_MUTE() { push(); },
        VOICE_CHANNEL_SELECT({ channelId }: { channelId?: string; }) {
            speaking.clear(); loadChat(channelId); push();
            if (channelId && ringing.has(channelId)) onCall(channelId, []);   // answered in Discord: not ringing any more
        },
        MESSAGE_CREATE({ channelId, message, optimistic }: { channelId: string; message: any; optimistic?: boolean; }) {
            if (channelId === SelectedChannelStore.getVoiceChannelId()) push();
            if (!optimistic) notifyIfForMe(message, channelId);
        },
        MESSAGE_UPDATE({ message }: { message: any; }) {
            if (message?.channel_id === SelectedChannelStore.getVoiceChannelId()) push();
            // A message to you got its GIF or link preview: Wibn shows it again, with it.
            if (message?.id && notified.has(message.id)) {
                const whole = MessageStore.getMessage(message.channel_id, message.id) ?? message;
                notifyIfForMe(whole, message.channel_id);
            }
        },
        MESSAGE_DELETE({ channelId }: { channelId: string; }) { if (channelId === SelectedChannelStore.getVoiceChannelId()) push(); },
        LOAD_MESSAGES_SUCCESS({ channelId }: { channelId: string; }) { if (channelId === SelectedChannelStore.getVoiceChannelId()) push(); },
        STREAM_START() { setTimeout(push, 300); },
        STREAM_STOP() { setTimeout(push, 300); },
        STREAM_CREATE({ streamKey }: { streamKey: string; }) { if (streamKey?.endsWith(UserStore.getCurrentUser()?.id ?? "-")) { streaming = true; push(); } },
        STREAM_DELETE({ streamKey }: { streamKey: string; }) { if (streamKey?.endsWith(UserStore.getCurrentUser()?.id ?? "-")) { streaming = false; push(); } },
        CALL_CREATE({ channelId, ringing }: { channelId: string; ringing?: string[]; }) { onCall(channelId, ringing); },
        CALL_UPDATE({ channelId, ringing }: { channelId: string; ringing?: string[]; }) { onCall(channelId, ringing); },
        CALL_DELETE({ channelId }: { channelId: string; }) { onCall(channelId, []); },
        MESSAGE_ACK() { pushRead(); },
        BULK_ACK() { pushRead(); },
        CHANNEL_SELECT() { pushRead(); },
        AUDIO_TOGGLE_SELF_MUTE() { push(); },
        AUDIO_TOGGLE_SELF_DEAF() { push(); },
        CONNECTION_OPEN() { push(); },
    },

    start() {
        running = true;
        push();
        listen();
    },

    stop() {
        running = false;
    },
});
