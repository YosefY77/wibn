import definePlugin, { OptionType } from "@utils/types";
import { definePluginSettings } from "@api/Settings";
import { EmojiStore, Parser } from "@webpack/common";

import emojiSequences from "file://_apple-emoji-sequences.txt";
import smokerImg from "file://_special-smoker.png?base64";
import tongueImg from "file://_special-tongue.png?base64";
import moonImg from "file://_special-moon.png?base64";

const APPLE_CDN = "https://cdn.jsdelivr.net/gh/iamcal/emoji-data@master/img-apple-160/";

// note: skin tone modifiers (1F3FB-1F3FF) are NOT Extended_Pictographic but are
// valid parts of emoji sequences - without them every toned emoji gets rejected
const EMOJI_ONLY_RE = /^[\p{Extended_Pictographic}\u{1F1E6}-\u{1F1FF}\u{FE0F}\u{200D}\u{20E3}\u{E0020}-\u{E007F}\u{1F3FB}-\u{1F3FF}0-9#*]+$/u;
// a valid surrogate must contain an actual emoji core (rejects bare tone modifiers like "🏻")
const HAS_EMOJI_CORE_RE = /[\p{Extended_Pictographic}\u{1F1E6}-\u{1F1FF}0-9#*]/u;
const DISCORD_ASSET_RE = /\/assets\/([0-9a-f]{8,40})\.(?:svg|png)/i;

const hashMap = new Map<string, string>();
// every learned surrogate containing a skin tone modifier - used to verify that
// base + tone actually forms a real toned emoji before applying it
const tonedSet = new Set<string>();
// FE0F-stripped surrogates that have an Apple image available; anything else
// (invalid flag pairs, female/male/medical signs, ...) must keep Discord's render
const knownEmojis = new Set<string>();
// stripped surrogate -> the canonical corpus form (correct FE0F placement for the CDN file)
const knownOriginals = new Map<string, string>();
// background image filenames verified to exist / known missing
const verifiedOk = new Set<string>();
const verifiedBad = new Set<string>();
let mapBuilt = false;
let building = false;

let observer: MutationObserver | undefined;
let frame = 0;

function toFilename(emoji: string, stripFe0f: boolean) {
    const codes: string[] = [];
    for (const ch of emoji) {
        const cp = ch.codePointAt(0)!;
        if (stripFe0f && cp === 0xfe0f) continue;
        // emoji-data image files use 4-digit lowercase hex (0030-fe0f-20e3.png)
        codes.push(cp.toString(16).padStart(4, "0"));
    }
    return `${codes.join("-")}.png`;
}

function stripFe0f(emoji: string) {
    return emoji.replace(/\uFE0F/g, "");
}

function findEmojiNode(value: unknown, depth = 0): { type: string; src: string } | null {
    if (!value || typeof value !== "object" || depth > 6) return null;
    const v = value as Record<string, unknown>;
    if (v.type === "emoji" && typeof v.src === "string") return v as { type: string; src: string };
    if (Array.isArray(v)) {
        for (const item of v) {
            const found = findEmojiNode(item, depth + 1);
            if (found) return found;
        }
        return null;
    }
    for (const key of ["props", "node", "children"]) {
        if (v[key] !== undefined) {
            const found = findEmojiNode(v[key], depth + 1);
            if (found) return found;
        }
    }
    for (const key in v) {
        const child = v[key];
        if (child && typeof child === "object" && key.length < 24) {
            const found = findEmojiNode(child, depth + 1);
            if (found) return found;
        }
    }
    return null;
}

function learnSurrogate(surrogate: string): boolean {
    if (!surrogate || surrogate.length > 16 || !EMOJI_ONLY_RE.test(surrogate)) return true;
    if (HAS_EMOJI_CORE_RE.test(surrogate) && /[\u{1F3FB}-\u{1F3FF}]/u.test(surrogate)) tonedSet.add(stripFe0f(surrogate));
    try {
        const parsed = (Parser as any).parse(surrogate);
        const node = findEmojiNode(parsed);
        if (!node) return false;
        const match = DISCORD_ASSET_RE.exec(node.src);
        if (!match) return false;
        hashMap.set(match[1], surrogate);
        return true;
    } catch {
        return false;
    }
}

function collectStoreSurrogates(into: Set<string>) {
    const store: any = EmojiStore;
    if (!store) return;
    const methods = ["emojiFrecencyWithoutFetchingLatest", "getTopEmoji", "getNewlyAddedEmoji", "searchWithoutFetchingLatest"];
    for (const name of methods) {
        try {
            const result = store[name]?.();
            const arr = Array.isArray(result) ? result : [];
            for (const e of arr) {
                const sur = e?.surrogates ?? e?.surrogate ?? e?.emoji;
                if (typeof sur === "string") into.add(sur);
            }
        } catch {}
    }
}

function generateCorpus(): string[] {
    const out = new Set<string>();

    // Complete emoji list generated from iamcal/emoji-data (matches the CDN images).
    // Includes every base emoji, FE0F variant, skin tone variant, ZWJ sequence, flag and keycap.
    for (const line of emojiSequences.split("\n")) {
        const s = line.trim();
        if (s && s.length <= 16 && EMOJI_ONLY_RE.test(s) && HAS_EMOJI_CORE_RE.test(s)) {
            out.add(s);
            const stripped = stripFe0f(s);
            knownEmojis.add(stripped);
            // later corpus lines (FE0F-qualified forms) win - the CDN files use them
            knownOriginals.set(stripped, s);
        }
    }

    collectStoreSurrogates(out);

    return [...out];
}

function isKnownSurrogate(sur: string) {
    return knownEmojis.size === 0 || knownEmojis.has(stripFe0f(sur));
}

// map a Discord surrogate to the canonical corpus form so the generated
// filename matches the actual CDN file (e.g. Discord "⚧" -> file "26a7-fe0f.png")
function canonicalize(sur: string) {
    return knownOriginals.get(stripFe0f(sur)) ?? sur;
}

function buildMap() {
    if (building || mapBuilt) return;
    building = true;
    let corpus = generateCorpus();
    let index = 0;
    let rounds = 0;
    let failed: string[] = [];
    let lastFailed = Infinity;

    const step = () => {
        const end = Math.min(index + 350, corpus.length);
        for (; index < end; index++) {
            // Parser.parse fails for some entries while Discord is still initializing,
            // collect failures across all chunks and retry them after a delay
            if (!learnSurrogate(corpus[index])) failed.push(corpus[index]);
        }
        if (index < corpus.length) {
            setTimeout(step, 50);
        } else if (failed.length && failed.length < lastFailed && ++rounds < 6) {
            // stop retrying as soon as a round makes no progress (permanently
            // unparseable entries like bare text-presentation forms)
            lastFailed = failed.length;
            corpus = failed;
            index = 0;
            failed = [];
            setTimeout(step, 2000);
        } else {
            mapBuilt = true;
            building = false;
            schedule();
        }
    };
    setTimeout(step, 100);
}

function giveUpImg(img: HTMLImageElement) {
    // no Apple image: keep Discord's render and remember the src we gave up on,
    // otherwise the next scan retries -> 404 -> restore -> retry ... (endless flicker)
    img.onerror = null;
    img.onload = null;
    img.dataset.appleState = "fail";
    const orig = img.dataset.appleOrig;
    if (orig && img.src !== orig) img.src = orig;
    img.dataset.appleFailSrc = img.src;
}

function applyImg(img: HTMLImageElement, surrogate: string) {
    const canonical = canonicalize(surrogate);
    const full = toFilename(canonical, false);
    const stripped = toFilename(canonical, true);
    // pick the file we already know works - a 404 round-trip on every freshly
    // mounted element (reactions re-mount on every count change) shows as a blank flash
    let candidates = full === stripped ? [full] : [full, stripped];
    if (img.dataset.appleStrip === "1") candidates = [stripped];
    const known = candidates.find(f => verifiedOk.has(f));
    if (known) candidates = [known];
    else candidates = candidates.filter(f => !verifiedBad.has(f));
    if (!candidates.length) {
        giveUpImg(img);
        return;
    }

    const filename = candidates[0];
    img.dataset.appleState = "ok";
    img.dataset.appleStrip = filename === stripped && filename !== full ? "1" : "0";
    img.onload = () => {
        verifiedOk.add(filename);
        img.onload = null;
    };
    img.onerror = () => {
        verifiedBad.add(filename);
        if (candidates.length > 1) applyImg(img, surrogate);
        else giveUpImg(img);
    };
    // load + paint in the same frame when the file is cached (no blank frame)
    if (img.loading !== "eager") img.loading = "eager";
    if (img.decoding !== "sync") img.decoding = "sync";
    const url = APPLE_CDN + filename;
    if (img.src !== url) img.src = url;
}

function surrogateFromAltAndName(img: HTMLImageElement): string | null {
    const alt = img.getAttribute("alt") ?? "";
    if (alt && !alt.startsWith(":") && alt.length <= 32 && EMOJI_ONLY_RE.test(alt)) return alt;

    const dataName = img.getAttribute("data-name") ?? "";
    if (dataName && !dataName.startsWith(":") && dataName.length <= 32 && EMOJI_ONLY_RE.test(dataName)) return dataName;

    const assetMatch = DISCORD_ASSET_RE.exec(img.src);
    if (assetMatch) {
        const fromMap = hashMap.get(assetMatch[1]);
        if (fromMap) return fromMap;
    }

    return null;
}

function processImg(img: HTMLImageElement) {
    switch (img.dataset.appleState) {
        case "ok":
            if (img.src.startsWith("data:")) {
                // special emoji conversion - keep the custom alt in sync
                const cachedSur = img.dataset.appleSur;
                const special = cachedSur ? specialFor(cachedSur) : undefined;
                if (special && img.getAttribute("alt") !== `:${special.name}:`) img.setAttribute("alt", `:${special.name}:`);
                return;
            }
            if (!img.src.startsWith(APPLE_CDN)) {
                // Discord changed the image (e.g. skin tone change or element reuse),
                // re-resolve from current sources instead of reusing the stale cache.
                const fresh = surrogateFromAltAndName(img);
                const sur = fresh ?? img.dataset.appleSur ?? undefined;
                const special = sur ? specialFor(sur) : undefined;
                if (special && sur) {
                    img.dataset.appleSur = sur;
                    if (img.getAttribute("alt") !== `:${special.name}:`) img.setAttribute("alt", `:${special.name}:`);
                    if (img.src !== special.image) img.src = special.image;
                    return;
                }
                if (sur) {
                    img.dataset.appleSur = sur;
                    applyImg(img, sur);
                } else {
                    delete img.dataset.appleState;
                }
            }
            return;
        case "fail":
            // Discord may swap the asset after we gave up (e.g. placeholder -> real emoji),
            // retry when the source changed since the failure.
            if (img.dataset.appleFailSrc === img.src) return;
            delete img.dataset.appleState;
            delete img.dataset.appleFailSrc;
            break;
    }

    const currentSrc = img.src;
    if (currentSrc.startsWith(APPLE_CDN)) {
        img.dataset.appleState = "ok";
        return;
    }

    const surrogate = surrogateFromAltAndName(img);
    const special = surrogate ? specialFor(surrogate) : undefined;

    if (special && surrogate) {
        img.dataset.appleOrig = currentSrc;
        img.dataset.appleState = "ok";
        img.dataset.appleSur = surrogate;
        img.onerror = null;
        if (img.getAttribute("alt") !== `:${special.name}:`) img.setAttribute("alt", `:${special.name}:`);
        if (img.src !== special.image) img.src = special.image;
        return;
    }

    if (!surrogate || (mapBuilt && !isKnownSurrogate(surrogate))) {
        if (DISCORD_ASSET_RE.test(currentSrc) && mapBuilt) {
            img.dataset.appleState = "fail";
            img.dataset.appleFailSrc = currentSrc;
        }
        return;
    }

    img.dataset.appleOrig = currentSrc;
    img.dataset.appleStrip = "0";
    img.dataset.appleSur = surrogate;
    applyImg(img, surrogate);
}

// combine a base surrogate with the picker's selected skin tone.
// tonedSet holds FE0F-stripped corpus forms, so comparisons are FE0F-insensitive
// (Discord's "✌️" + tone must match corpus "✌🏼"). ZWJ sequences take the tone
// after the first component (🏃‍♂️ -> 🏃🏼‍♂️, not 🏃‍♂️🏼).
function applyToneToBase(base: string, toneHex: string): string | null {
    const tone = String.fromCodePoint(parseInt(toneHex, 16));

    const direct = base + tone;
    if (tonedSet.has(stripFe0f(direct))) return direct;

    const parts = base.split("\u200D");
    if (parts.length > 1) {
        for (let i = 0; i < parts.length - 1; i++) {
            // glue the tone directly onto the component - joining with ZWJ would
            // wrap the tone in separators (🏃‍♂️🏼 is invalid, 🏃🏼‍♂️ is correct)
            const head = parts.slice(0, i + 1).join("\u200D");
            const tail = parts.slice(i + 1).join("\u200D");
            const candidate = head + tone + (tail ? "\u200D" + tail : "");
            if (tonedSet.has(stripFe0f(candidate))) return candidate;
        }
    }
    return null;
}

function surrogateFromFiber(el: HTMLElement): string | null {
    try {
        const fiberKey = Object.keys(el).find(k => k.startsWith("__reactFiber$") || k.startsWith("__reactInternalInstance$"));
        if (!fiberKey) return null;
        let fiber = (el as unknown as Record<string, any>)[fiberKey];
        for (let i = 0; i < 10 && fiber; i++) {
            const props = fiber?.memoizedProps;
            if (props && typeof props === "object") {
                const candidates = [
                    props.emoji?.surrogates,
                    props.emoji?.surrogate,
                    props.node?.surrogate,
                    props.surrogates,
                    props.surrogate
                ];
                for (const c of candidates) {
                    // validate and keep walking: e.g. the diversity popup items expose
                    // surrogate = the bare skin tone modifier ("🏻") which has no emoji core
                    if (typeof c === "string" && c && EMOJI_ONLY_RE.test(c) && HAS_EMOJI_CORE_RE.test(c)) {
                        // the picker grid passes the selected skin tone separately as a hex
                        // codepoint ("1f3ff") while surrogates stays the base emoji - combine
                        // them when the base actually supports that tone
                        const tone = props.surrogateCodePoint;
                        if (typeof tone === "string" && /^1f3f[b-f]$/i.test(tone)) {
                            const toned = applyToneToBase(c, tone);
                            if (toned) return toned;
                        }
                        return c;
                    }
                }
            }
            fiber = fiber.return;
        }
    } catch {}
    return null;
}

function restoreBackground(el: HTMLElement) {
    // no Apple image available - put Discord's original background back
    const orig = el.dataset.appleOrigBg;
    if (orig !== undefined) el.setAttribute("style", orig);
    else {
        el.style.backgroundImage = "";
        el.style.backgroundPosition = "";
        el.style.backgroundSize = "";
        el.style.backgroundRepeat = "";
    }
    el.dataset.appleState = "fail";
    el.dataset.appleFailBg = el.style.backgroundImage || getComputedStyle(el).backgroundImage || "";
}

function convertBackground(el: HTMLElement, surrogate: string) {
    const applyStyle = (filename: string) => {
        el.style.backgroundImage = `url("${APPLE_CDN}${filename}")`;
        el.style.backgroundPosition = "center";
        el.style.backgroundSize = "contain";
        el.style.backgroundRepeat = "no-repeat";
    };

    const tryFile = (filename: string, next?: () => void) => {
        if (verifiedOk.has(filename)) {
            applyStyle(filename);
            return;
        }
        if (verifiedBad.has(filename)) {
            next?.();
            return;
        }
        // apply optimistically so cached images render instantly (no flash), then
        // verify in the background - background images have no onerror, so without
        // the probe a missing file would leave the cell blank
        applyStyle(filename);
        const probe = new Image();
        probe.onload = () => {
            verifiedOk.add(filename);
            if (el.isConnected) applyStyle(filename);
        };
        probe.onerror = () => {
            verifiedBad.add(filename);
            next?.();
        };
        probe.src = APPLE_CDN + filename;
    };

    el.dataset.appleState = "ok";
    const canonical = canonicalize(surrogate);
    const full = toFilename(canonical, false);
    const stripped = toFilename(canonical, true);
    if (full === stripped) tryFile(full, () => restoreBackground(el));
    else tryFile(full, () => tryFile(stripped, () => restoreBackground(el)));
}

function processBackgroundEl(el: HTMLElement, deep: boolean) {
    switch (el.dataset.appleState) {
        case "ok": {
            const current = el.style.backgroundImage || "";
            if (!current.includes("jsdelivr") && !current.includes("data:image")) {
                // Discord changed the background (e.g. skin tone change or element reuse),
                // re-resolve from current sources instead of reusing the stale cache.
                // The new asset hash is the most faithful source (it reflects the toned render).
                const assetHash = DISCORD_ASSET_RE.exec(current)?.[1];
                const fresh = (assetHash ? hashMap.get(assetHash) : undefined)
                    ?? surrogateFromFiber(el)
                    ?? el.dataset.appleSur
                    ?? "";
                const special = fresh ? specialFor(fresh) : undefined;
                if (special) {
                    el.dataset.appleSur = fresh;
                    applySpecialBackground(el, special);
                } else {
                    const usable = fresh && EMOJI_ONLY_RE.test(fresh) && HAS_EMOJI_CORE_RE.test(fresh) && (!mapBuilt || isKnownSurrogate(fresh));
                    if (usable) {
                        el.dataset.appleSur = fresh;
                        convertBackground(el, fresh);
                    } else if (fresh && mapBuilt && !isKnownSurrogate(fresh)) {
                        // Discord switched to an emoji we cannot style - restore its render
                        restoreBackground(el);
                    }
                }
            } else if (deep) {
                // already converted - verify the emoji under this element has not
                // changed (React recycles cells when the picker re-renders).
                // only on deep scans (childList mutations) to keep scrolls cheap
                const fresh = surrogateFromFiber(el);
                if (fresh && fresh !== el.dataset.appleSur && EMOJI_ONLY_RE.test(fresh) && HAS_EMOJI_CORE_RE.test(fresh) && (!mapBuilt || isKnownSurrogate(fresh))) {
                    const special = specialFor(fresh);
                    el.dataset.appleSur = fresh;
                    if (special) applySpecialBackground(el, special);
                    else convertBackground(el, fresh);
                }
            }
            return;
        }
        case "fail":
            // retry when Discord swapped the background after we gave up
            if (el.dataset.appleFailBg === (el.style.backgroundImage || getComputedStyle(el).backgroundImage || "")) return;
            delete el.dataset.appleState;
            delete el.dataset.appleFailBg;
            break;
    }

    const bg = el.style.backgroundImage || getComputedStyle(el).backgroundImage || "";
    if (bg.includes("jsdelivr")) {
        el.dataset.appleState = "ok";
        return;
    }

    let surrogate = hashMap.get(DISCORD_ASSET_RE.exec(bg)?.[1] ?? "") ?? null;

    // fiber fallback: the fiber surrogate can lag behind the actual render
    // (e.g. it holds the base emoji while Discord renders the toned variant)
    if (!surrogate) surrogate = surrogateFromFiber(el);

    const special = surrogate ? specialFor(surrogate) : undefined;
    if (special) {
        el.dataset.appleSur = surrogate;
        applySpecialBackground(el, special);
        return;
    }

    if (!surrogate || !EMOJI_ONLY_RE.test(surrogate) || !HAS_EMOJI_CORE_RE.test(surrogate) || (mapBuilt && !isKnownSurrogate(surrogate))) {
        // only give up once the hashMap is fully built - earlier failures are retried
        if (mapBuilt && bg.includes("/assets/")) {
            el.dataset.appleState = "fail";
            el.dataset.appleFailBg = bg;
        }
        return;
    }

    const origStyle = el.getAttribute("style");
    if (origStyle !== null) el.dataset.appleOrigBg = origStyle;
    el.dataset.appleSur = surrogate;
    convertBackground(el, surrogate);
}

function scan(deep = false) {
    for (const img of document.images) processImg(img);

    const bgCandidates = document.querySelectorAll<HTMLElement>(
        "[style*='background-image'], [class~='emoji']:not(img), [class*='emojiSpriteImage'], [class*='diversityEmojiItem']"
    );
    bgCandidates.forEach(el => processBackgroundEl(el, deep));
}

function schedule() {
    if (frame) return;
    frame = requestAnimationFrame(() => {
        frame = 0;
        scan();
    });
}

const settings = definePluginSettings({
    smoker: {
        type: OptionType.BOOLEAN,
        description: ":smoker: (replaces :dotted_line_face:)",
        default: true
    },
    tongueOut: {
        type: OptionType.BOOLEAN,
        description: ":tongue_out: (replaces :no_mouth:)",
        default: true
    },
    moonWithGlasses: {
        type: OptionType.BOOLEAN,
        description: ":moon_with_glasses: (replaces :new_moon_with_face:)",
        default: true
    }
});

// custom emojis by hiro - keyed by FE0F-stripped surrogate
const SPECIAL_EMOJIS: Record<string, { image: string; name: string; enabled: () => boolean }> = {
    "\u{1FAE5}": { image: `data:image/png;base64,${smokerImg}`, name: "smoker", enabled: () => settings.store.smoker !== false },
    "\u{1F636}": { image: `data:image/png;base64,${tongueImg}`, name: "tongue_out", enabled: () => settings.store.tongueOut !== false },
    "\u{1F31A}": { image: `data:image/png;base64,${moonImg}`, name: "moon_with_glasses", enabled: () => settings.store.moonWithGlasses !== false }
};

function specialFor(surrogate: string) {
    const special = SPECIAL_EMOJIS[stripFe0f(surrogate)];
    return special?.enabled() ? special : undefined;
}

function applySpecialBackground(el: HTMLElement, special: { image: string; name: string }) {
    const origStyle = el.getAttribute("style");
    if (origStyle !== null) el.dataset.appleOrigBg = origStyle;
    el.dataset.appleState = "ok";
    el.style.backgroundImage = `url("${special.image}")`;
    el.style.backgroundPosition = "center";
    el.style.backgroundSize = "contain";
    el.style.backgroundRepeat = "no-repeat";
    const parent = el.parentElement;
    if (parent?.getAttribute("aria-label")) parent.setAttribute("aria-label", `:${special.name}:`);
}

export default definePlugin({
    name: "AppleEmojis",
    description: "Replaces all default Discord emojis with Apple/iOS style emojis everywhere (messages, typing, reactions, emoji picker, statuses, popouts)",
    tags: ["Appearance", "Emotes", "Fun"],
    authors: [{ name: "hiro" }],

    settings,
    start() {
        buildMap();
        schedule();
        // scan synchronously inside the observer: mutation callbacks run BEFORE the
        // browser paints, so cells get their Apple image before anything is visible -
        // no flash of Discord emojis. deep scans (fiber verification of converted
        // cells) only run for childList mutations to keep scrolling cheap.
        observer = new MutationObserver(mutations => {
            let deep = false;
            for (const m of mutations) {
                if (m.type === "childList") {
                    if (m.addedNodes.length || m.removedNodes.length) { deep = true; break; }
                }
            }
            scan(deep);
        });
        observer.observe(document.body, {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ["src", "style"]
        });
    },

    stop() {
        observer?.disconnect();
        observer = undefined;
        if (frame) {
            cancelAnimationFrame(frame);
            frame = 0;
        }
        document.querySelectorAll<HTMLImageElement>("img[data-apple-state]").forEach(img => {
            img.onerror = null;
            img.onload = null;
            const orig = img.dataset.appleOrig;
            if (orig?.startsWith("http")) img.src = orig;
            delete img.dataset.appleState;
            delete img.dataset.appleOrig;
            delete img.dataset.appleStrip;
            delete img.dataset.appleSur;
            delete img.dataset.appleFailSrc;
        });
        document.querySelectorAll<HTMLElement>("[data-apple-state]").forEach(el => {
            if (el instanceof HTMLImageElement) return;
            const orig = el.dataset.appleOrigBg;
            if (orig !== undefined) el.setAttribute("style", orig);
            else {
                el.style.backgroundImage = "";
                el.style.backgroundPosition = "";
                el.style.backgroundSize = "";
                el.style.backgroundRepeat = "";
            }
            delete el.dataset.appleState;
            delete el.dataset.appleOrigBg;
            delete el.dataset.appleSur;
            delete el.dataset.appleFailBg;
        });
    }
});