// Bastion RMM – Bildschirm-Fernwartung im Browser.
// Protokoll: siehe Bastion.Shared/Contracts/RemoteDesktopProtocol.cs (erstes Byte = Typ, Little Endian).
(() => {
    'use strict';
    const root = document.querySelector('[data-remote]');
    if (!root) return;

    const T = {
        ScreenInfo: 0x01, Frame: 0x02, Status: 0x03, Clipboard: 0x04, DisplayInfo: 0x05, Sessions: 0x06,
        VideoFrame: 0x07, Notice: 0x08, InputState: 0x09, RecordState: 0x0A,
        FrameAck: 0x10, MouseMove: 0x11, MouseButton: 0x12, MouseWheel: 0x13,
        Key: 0x14, CtrlAltDel: 0x15, Settings: 0x16, RefreshFull: 0x17,
        ClipboardSet: 0x18, TypeText: 0x19, SelectMonitor: 0x1A, SetResolution: 0x1B,
        Declutter: 0x1C, SelectSession: 0x1D, ClipboardSync: 0x1E, LockScreen: 0x1F, TypeKeys: 0x20, InputLock: 0x21, Record: 0x22,
    };
    const MaxText = 256 * 1024;

    const $ = sel => root.querySelector(sel);
    const canvas = $('[data-remote-canvas]');
    const ctx = canvas.getContext('2d', { alpha: false });
    const stage = $('[data-remote-stage]');
    const overlay = $('[data-remote-overlay]');
    const stateEl = $('[data-remote-state]');
    const infoEl = $('[data-remote-info]');
    const timerEl = $('[data-remote-timer]');
    const toastEl = $('[data-remote-toast]');
    const set = name => root.querySelector(`[data-set="${name}"]`);
    const row = name => root.querySelector(`[data-row="${name}"]`);

    // Immer so groß wie der Bildschirm starten, auch wenn der Browser die Größe beim Öffnen anders gewählt hat oder das
    // Fenster schon offen war. In einem gewöhnlichen Tab lässt der Browser das nicht zu. Die Fenster für weitere Monitore
    // behalten ihren Platz, sonst lägen alle übereinander.
    if (window.opener && !new URLSearchParams(location.search).has('monitor')) {
        window.moveTo(screen.availLeft ?? 0, screen.availTop ?? 0);
        window.resizeTo(screen.availWidth, screen.availHeight);
    }

    let ws = null;
    let open = false;
    let closedByUser = false;
    let frames = 0, bytes = 0;
    let connectedAt = 0;
    let displayInfo = null;
    const pressed = new Map();
    /** Hintergrundmodus (background.js): gleiche Übertragung, aber eigene Leiste, Meldungen und eigenes Beenden. */
    let background = null;

    // ---- Einstellungen (ab 0.64.0 im Profil, vorher nur im Browser) ----
    const StoreKey = 'bastion-remote-settings';
    const defaults = { size: '0', quality: '60', fps: '20', codec: 'auto', bitrate: '0', oneToOne: false, clipboard: true, hideCursor: false, declutter: false, shortcuts: false, record: 'normal' };
    let prefs = { ...defaults };
    let saveTimer = 0;
    function savePrefs() {
        clearTimeout(saveTimer);
        saveTimer = setTimeout(async () => {
            const body = JSON.stringify(Object.fromEntries(Object.keys(defaults).map(k => [k, prefs[k]])));
            const headers = { 'Content-Type': 'application/json', RequestVerificationToken: root.querySelector('input[name="__RequestVerificationToken"]').value };
            try { if ((await fetch('/api/me/remote-settings', { method: 'POST', headers, body, keepalive: true })).ok) localStorage.removeItem(StoreKey); } catch { }
        }, 400);
    }
    if (root.dataset.prefs) prefs = { ...defaults, ...JSON.parse(root.dataset.prefs) };
    else {
        // Einmalig übernehmen, was dieser Browser sich bisher gemerkt hat.
        let old = null;
        try { old = JSON.parse(localStorage.getItem(StoreKey)); } catch { }
        if (old) { prefs = { ...defaults, ...old }; savePrefs(); }
    }
    const settingNames = ['size', 'quality', 'fps', 'codec', 'bitrate'];
    for (const name of settingNames) {
        const el = set(name);
        if ([...el.options].some(o => o.value === prefs[name])) el.value = prefs[name];
    }
    set('oneToOne').checked = !!prefs.oneToOne;
    set('hideCursor').checked = !!prefs.hideCursor;
    if (set('clipboard')) set('clipboard').checked = !!prefs.clipboard;

    function setState(text, kind) {
        stateEl.textContent = text;
        stateEl.className = 'status' + (kind ? ' ' + kind : '');
    }
    function showOverlay(text) {
        overlay.textContent = text;
        overlay.hidden = !text;
    }
    let toastTimer = 0;
    function toast(text, ms = 2500) {
        toastEl.textContent = text;
        toastEl.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toastEl.hidden = true, ms);
    }

    // Nur zusehen (Recht „Bildschirm ansehen“): keine Eingaben schicken. Der Server filtert sie ohnehin.
    const viewOnly = root.dataset.viewOnly === '1';
    const viewOnlyAllowed = new Set([T.FrameAck, T.Settings, T.RefreshFull, T.SelectMonitor, T.SelectSession, T.Record]);
    function send(buf) {
        const first = new Uint8Array(buf instanceof ArrayBuffer ? buf : buf.buffer, 0, 1)[0];
        if (viewOnly && !viewOnlyAllowed.has(first)) return;
        if (open && ws.readyState === WebSocket.OPEN) seal ? seal.send(buf instanceof ArrayBuffer ? buf : buf.buffer) : ws.send(buf);
    }
    function msg(type, size) {
        const view = new DataView(new ArrayBuffer(1 + size));
        view.setUint8(0, type);
        return view;
    }
    const simple = type => send(new Uint8Array([type]).buffer);
    function sendText(type, text) {
        const data = new TextEncoder().encode(text.slice(0, MaxText));
        const buf = new Uint8Array(1 + data.length);
        buf[0] = type;
        buf.set(data, 1);
        send(buf.buffer);
    }
    // ---- Codecs ----
    // Was der Browser dekodieren kann (WebCodecs). Die Prüfung ist asynchron, bis dahin gilt JPEG.
    const CodecIds = { jpeg: 1, h264: 2, vp9: 3, av1: 4 };
    const CodecNames = { 1: 'JPEG', 2: 'H.264', 3: 'VP9', 4: 'AV1' };
    const ProbeStrings = { h264: 'avc1.640034', vp9: 'vp09.00.51.08', av1: 'av01.0.12M.08' };
    const browserCodecs = new Set(['jpeg']);
    const codecProbe = (async () => {
        if (typeof VideoDecoder === 'undefined') return;
        for (const [name, codec] of Object.entries(ProbeStrings)) {
            try { if ((await VideoDecoder.isConfigSupported({ codec, optimizeForLatency: true })).supported) browserCodecs.add(name); } catch { }
        }
    })();
    const brokenCodecs = new Set();
    // Gewünschter Codec: „Automatisch“ = H.264, sonst VP9, sonst JPEG (AV1 kostet auf dem Gerät viel Rechenzeit).
    function wantedCodec() {
        const agent = new Set(displayInfo?.codecs || ['jpeg']);
        const usable = c => c === 'jpeg' || (agent.has(c) && browserCodecs.has(c) && !brokenCodecs.has(c));
        const pref = set('codec').value;
        if (pref !== 'auto') return usable(pref) ? pref : 'jpeg';
        return ['h264', 'vp9'].find(usable) || 'jpeg';
    }
    let sentCodec = null;
    function updateCodecOptions() {
        const agent = new Set(displayInfo?.codecs || ['jpeg']);
        for (const o of set('codec').options) {
            if (o.value === 'auto' || o.value === 'jpeg') continue;
            const why = !agent.has(o.value) ? 'nicht auf dem Gerät' : !browserCodecs.has(o.value) ? 'nicht im Browser' : brokenCodecs.has(o.value) ? 'Fehler' : '';
            o.disabled = !!why;
            o.textContent = o.textContent.replace(/ \(.*\)$/, '') + (why ? ` (${why})` : '');
        }
        const video = (displayInfo?.codec || 'jpeg') !== 'jpeg' || wantedCodec() !== 'jpeg';
        row('quality').hidden = video;
    }

    function sendSettings() {
        const codec = wantedCodec();
        sentCodec = codec;
        const v = msg(T.Settings, 8);
        v.setUint8(1, Number(set('quality').value));
        v.setUint8(2, Number(set('fps').value));
        v.setUint16(3, Number(set('size').value), true);
        v.setUint8(5, CodecIds[codec]);
        v.setUint16(6, Math.round(Number(set('bitrate').value) / 100), true);
        v.setUint8(8, set('hideCursor').checked ? 1 : 0);
        send(v.buffer);
    }
    // Nach neuen Infos vom Gerät oder dem Ende der Browser-Prüfung: ggf. anderen Codec anfordern.
    function maybeResendSettings() {
        updateCodecOptions();
        if (open && displayInfo && wantedCodec() !== sentCodec) sendSettings();
    }
    codecProbe.then(maybeResendSettings);
    function sendClipboardSync() {
        const on = !!set('clipboard')?.checked && displayInfo?.canClipboard;
        const v = msg(T.ClipboardSync, 1);
        v.setUint8(1, on ? 1 : 0);
        send(v.buffer);
    }

    // ---- Bild einpassen ----
    function layout() {
        const cw = canvas.width, ch = canvas.height;
        if (!cw || !ch) return;
        const sw = stage.clientWidth, sh = stage.clientHeight;
        const fit = Math.min(sw / cw, sh / ch);
        // 1:1: ein Gerätepixel = ein Bildschirmpixel dieses Computers. Ist das Fenster größer, füllt das Bild es trotzdem (ab 0.65.0).
        const actual = 1 / (window.devicePixelRatio || 1);
        const scroll = set('oneToOne').checked && actual > fit;
        canvas.style.width = scroll ? `${cw * actual}px` : `${Math.floor(cw * fit)}px`;
        canvas.style.height = scroll ? `${ch * actual}px` : `${Math.floor(ch * fit)}px`;
        stage.classList.toggle('fit', !scroll);
    }
    new ResizeObserver(layout).observe(stage);

    // ---- Empfang ----
    let drawing = Promise.resolve();

    async function drawFrame(data) {
        const view = new DataView(data);
        const count = view.getUint16(1, true);
        let off = 3;
        const parts = [];
        for (let i = 0; i < count; i++) {
            const x = view.getUint16(off, true), y = view.getUint16(off + 2, true);
            const w = view.getUint16(off + 4, true), h = view.getUint16(off + 6, true);
            const len = view.getUint32(off + 8, true);
            off += 12;
            const blob = new Blob([new Uint8Array(data, off, len)], { type: 'image/jpeg' });
            off += len;
            parts.push(createImageBitmap(blob).then(img => ({ img, x, y, w, h })));
        }
        for (const p of await Promise.all(parts)) {
            ctx.drawImage(p.img, p.x, p.y, p.w, p.h);
            p.img.close();
        }
        recording?.drawn();
        frames++;
        bytes += data.byteLength;
        simple(T.FrameAck);
    }

    // ---- Video (WebCodecs) ----
    let decoder = null, decoderKey = '', chunkTime = 0, unacked = 0, decodeErrors = 0, ackTimer = 0;
    let activeCodec = 'JPEG';
    function h264CodecString(bytes) {
        // Profil/Level aus dem SPS (NAL-Typ 7) lesen: avc1.PPCCLL
        for (let i = 0; i + 4 < bytes.length; i++) {
            if (bytes[i] === 0 && bytes[i + 1] === 0 && bytes[i + 2] === 1 && (bytes[i + 3] & 0x1F) === 7) {
                const hex = n => n.toString(16).padStart(2, '0');
                return `avc1.${hex(bytes[i + 4])}${hex(bytes[i + 5])}${hex(bytes[i + 6])}`;
            }
        }
        return 'avc1.640034';
    }
    function ackVideo() {
        clearTimeout(ackTimer);
        while (unacked > 0) { unacked--; simple(T.FrameAck); }
    }
    function closeDecoder() {
        if (decoder && decoder.state !== 'closed') { try { decoder.close(); } catch { } }
        decoder = null;
        decoderKey = '';
        ackVideo();
    }
    function decoderFailed(err) {
        console.warn('Video-Dekodierung fehlgeschlagen', err);
        const codec = decoderKey.split(':')[0];
        closeDecoder();
        if (++decodeErrors >= 3 && codec) {
            brokenCodecs.add(codec);
            toast(`${CodecNames[CodecIds[codec]] || codec} lässt sich im Browser nicht anzeigen, weiter mit JPEG`);
            maybeResendSettings();
        }
        simple(T.RefreshFull);
    }
    function onVideo(data) {
        const view = new DataView(data);
        const id = view.getUint8(1), key = (view.getUint8(2) & 1) === 1;
        const w = view.getUint16(3, true), h = view.getUint16(5, true);
        const payload = new Uint8Array(data, 7);
        const name = Object.keys(CodecIds).find(k => CodecIds[k] === id);
        frames++;
        bytes += data.byteLength;
        activeCodec = CodecNames[id] || '?';
        const wantKey = `${name}:${w}x${h}`;
        if (!decoder || decoder.state === 'closed' || decoderKey !== wantKey) {
            closeDecoder();
            if (!key) { simple(T.FrameAck); simple(T.RefreshFull); return; }
            const codec = name === 'h264' ? h264CodecString(payload) : ProbeStrings[name];
            try {
                decoder = new VideoDecoder({
                    output: frame => {
                        ctx.drawImage(frame, 0, 0);
                        frame.close();
                        recording?.drawn();
                        if (unacked > 0) { unacked--; simple(T.FrameAck); }
                        decodeErrors = 0;
                    },
                    error: decoderFailed,
                });
                decoder.configure({ codec, codedWidth: w, codedHeight: h, optimizeForLatency: true });
                decoderKey = wantKey;
            } catch (err) { decoderFailed(err); simple(T.FrameAck); return; }
        }
        try {
            decoder.decode(new EncodedVideoChunk({ type: key ? 'key' : 'delta', timestamp: (chunkTime += 33333), data: payload }));
            unacked++;
            // Falls der Decoder ein Bild zurückhält: Bestätigung spätestens nach 250 ms, damit nichts hängen bleibt.
            clearTimeout(ackTimer);
            ackTimer = setTimeout(ackVideo, 250);
        } catch (err) { decoderFailed(err); simple(T.FrameAck); }
    }

    const decodeText = data => new TextDecoder().decode(new Uint8Array(data, 1));
    const decodeJson = data => { try { return JSON.parse(decodeText(data)); } catch { return null; } };

    function onMessage(data) {
        if (!(data instanceof ArrayBuffer) || data.byteLength === 0) return;
        const view = new DataView(data);
        switch (view.getUint8(0)) {
            case T.ScreenInfo: {
                const w = view.getUint16(1, true), h = view.getUint16(3, true);
                if (canvas.width !== w || canvas.height !== h) {
                    canvas.width = w;
                    canvas.height = h;
                    layout();
                }
                showOverlay('');
                setState('Verbunden', 'online');
                background?.connected();
                if (!connectedAt) connectedAt = Date.now();
                break;
            }
            case T.Frame:
                if (decoder) closeDecoder();
                activeCodec = 'JPEG';
                // Bilder strikt nacheinander zeichnen, damit spätere Kacheln frühere überdecken.
                drawing = drawing.then(() => drawFrame(data)).catch(err => console.warn('Bild fehlerhaft', err));
                break;
            case T.VideoFrame:
                // Erst zeichnen, wenn noch ausstehende JPEG-Kacheln fertig sind.
                drawing = drawing.then(() => onVideo(data)).catch(err => console.warn('Videobild fehlerhaft', err));
                break;
            case T.Notice:
                { const text = decodeText(data); toast(text, Math.max(2500, text.length * 80)); } // lange Anleitungen länger zeigen
                break;
            case T.InputState:
                inputLock.state(view.byteLength > 1 && view.getUint8(1) === 2, view.byteLength > 2 ? new TextDecoder().decode(new Uint8Array(data, 2)) : '');
                break;
            case T.RecordState:
                recording?.state(view.byteLength > 1 && view.getUint8(1) === 1);
                break;
            case T.Status:
                lastStatus = { text: decodeText(data), at: Date.now() };
                showOverlay(bastionSay(lastStatus.text));
                break;
            case T.Clipboard:
                receiveClipboard(decodeText(data));
                break;
            case T.DisplayInfo: {
                const info = decodeJson(data);
                if (info) applyDisplayInfo(info);
                break;
            }
            case T.Sessions: {
                const list = decodeJson(data);
                if (list) applySessions(list);
                break;
            }
            default:
                background?.receive(view.getUint8(0), () => decodeText(data), () => decodeJson(data));
        }
    }

    function option(value, text, selected) {
        const o = document.createElement('option');
        o.value = String(value);
        o.textContent = text;
        o.selected = !!selected;
        return o;
    }

    function selectMonitor(index) {
        const v = msg(T.SelectMonitor, 1);
        v.setInt8(1, index);
        send(v.buffer);
    }

    // Ab zwei Monitoren hat jeder einen Knopf in der Leiste. Der Agent meldet sich, sobald jemand einen an- oder absteckt.
    const monitorButtons = $('[data-remote-monitors]');
    let shownMonitors = '';
    function showMonitorButtons(monitors, current) {
        if (!monitorButtons) return;
        const list = monitors.length > 1 ? monitors : [];
        // Nur bei einer Änderung neu bauen, sonst verlöre der Knopf unter der Maus seinen Hinweis.
        const wanted = JSON.stringify(list);
        if (wanted !== shownMonitors) {
            shownMonitors = wanted;
            const button = (index, text, tip) => {
                const b = document.createElement('button');
                b.type = 'button';
                b.dataset.index = index;
                b.dataset.tip = tip;
                b.setAttribute('aria-label', tip);
                if (index >= 0) b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4.5" width="18" height="12" rx="1.5"/><path d="M9 20h6M12 16.5V20"/></svg>';
                b.append(text);
                return b;
            };
            monitorButtons.replaceChildren(
                ...list.map(m => button(m.index, String(m.index + 1), `Monitor ${m.index + 1}${m.primary ? ' (Haupt)' : ''} · ${m.width}×${m.height}`)),
                ...(list.length ? [button(-1, 'Alle', 'Alle Monitore')] : []));
        }
        monitorButtons.hidden = !list.length;
        for (const b of monitorButtons.children) b.setAttribute('aria-pressed', String(Number(b.dataset.index) === current));
    }
    monitorButtons?.addEventListener('click', e => {
        const b = e.target.closest('button');
        if (!b) return;
        selectMonitor(Number(b.dataset.index));
        canvas.focus({ preventScroll: true });
    });

    function applyDisplayInfo(info) {
        const first = !displayInfo;
        displayInfo = info;
        // Monitore
        const monitors = info.monitors || [];
        const mon = set('monitor');
        mon.replaceChildren(
            option(-1, monitors.length > 1 ? `Alle Monitore` : 'Ganzer Bildschirm', info.monitor === -1),
            ...monitors.map(m => option(m.index, `${m.index + 1}: ${m.name || 'Monitor'} (${m.width}×${m.height}${m.primary ? ', Hauptmonitor' : ''})`, m.index === info.monitor)));
        row('monitor').hidden = monitors.length < 2;
        const multi = root.querySelector('[data-remote-monitor-windows]');
        if (multi) multi.hidden = monitors.length < 2;
        // Fenster für einen bestimmten Monitor (aus „Jeden Monitor in eigenem Fenster“): einmalig umschalten.
        if (first && root.dataset.monitor !== '' && Number(root.dataset.monitor) !== info.monitor
            && monitors.some(m => m.index === Number(root.dataset.monitor))) {
            selectMonitor(Number(root.dataset.monitor));
        }
        showMonitorButtons(monitors, info.monitor);
        document.title = document.title.replace(/^(Monitor \d+ · )?/, monitors.length > 1 && info.monitor >= 0 ? `Monitor ${info.monitor + 1} · ` : '');
        // Auflösung am Gerät
        const res = set('resolution');
        if (res) {
            const cur = info.currentMode;
            const modes = info.modes || [];
            res.replaceChildren(
                option('0', info.resolutionChanged ? 'Zurück zur ursprünglichen' : 'Unverändert', !info.resolutionChanged),
                ...modes.map(m => option(`${m.width}x${m.height}x${m.hz}`, `${m.width}×${m.height}${m.hz ? ` (${m.hz} Hz)` : ''}`,
                    info.resolutionChanged && cur && m.width === cur.width && m.height === cur.height && m.hz === cur.hz)));
            row('resolution').hidden = !info.canChangeResolution || modes.length === 0;
        }
        if (set('declutter')) {
            if (root.dataset.noDeclutter === '1') info.canDeclutter = false; // durch eine Regel gesperrt
            set('declutter').checked = !!info.decluttered;
            row('declutter').hidden = !info.canDeclutter;
            if (first && prefs.declutter && info.canDeclutter && !info.decluttered) sendDeclutter(true);
        }
        if (set('clipboard')) row('clipboard').hidden = !info.canClipboard;
        const lock = $('[data-remote-lock]');
        if (lock) lock.hidden = !info.canLock;
        if (first) sendClipboardSync();
        maybeResendSettings();
    }

    function applySessions(list) {
        inputLock.reset(); // neuer Helfer, er meldet sich gleich selbst
        const sessions = list.sessions || [];
        const sel = set('session');
        const current = list.current ?? null;
        // Der Chat daneben gehört zu dem, dessen Bildschirm man sieht.
        document.dispatchEvent(new CustomEvent('bastion:remote-user', { detail: sessions.find(s => current === null ? s.console : s.id === current)?.user }));
        sel.replaceChildren(
            option('console', 'Aktive Konsole (Standard)', current === null),
            ...sessions.map(s => option(s.id, `${s.name}${s.user ? ` – ${s.user}` : ''} (${s.state}${s.console ? ', Konsole' : ''})`, current === s.id)));
        row('session').hidden = sessions.length < 2 && current === null;
    }

    // ---- Zwischenablage ----
    let pendingClipboard = null;
    async function receiveClipboard(text) {
        if (!set('clipboard')?.checked) return;
        pendingClipboard = text;
        await flushClipboard();
    }
    async function flushClipboard() {
        if (pendingClipboard === null || !document.hasFocus()) return;
        const text = pendingClipboard;
        try {
            await navigator.clipboard.writeText(text);
            pendingClipboard = null;
            toast('Zwischenablage vom Gerät übernommen');
        } catch {
            // Ohne Fokus oder Berechtigung: beim nächsten Fokus erneut versuchen.
        }
    }
    window.addEventListener('focus', flushClipboard);
    document.addEventListener('visibilitychange', flushClipboard);

    async function localClipboard() {
        try { return await navigator.clipboard.readText(); } catch { return null; }
    }

    // ---- Maus und Tastatur am Gerät sperren ----
    // Der Agent bietet es an, sobald es geht. Solange gesperrt ist, fragt er alle paar Sekunden nach. Ohne Antwort gibt er die Eingabe frei.
    const inputLock = (() => {
        const button = $('[data-remote-inputlock]');
        let on = false;
        const ask = value => { const v = msg(T.InputLock, 1); v.setUint8(1, value); send(v.buffer); };
        function show() {
            button.classList.toggle('on', on);
            button.setAttribute('aria-pressed', on);
            button.dataset.tip = on
                ? 'Maus und Tastatur am Gerät sind gesperrt. Klicken gibt sie frei. Strg+Alt+Entf am Gerät hebt die Sperre ebenfalls auf.'
                : 'Maus und Tastatur am Gerät für den Benutzer sperren. Deine Eingaben gehen weiter.';
            button.setAttribute('aria-label', on ? 'Maus und Tastatur am Gerät freigeben' : 'Maus und Tastatur am Gerät sperren');
        }
        button?.addEventListener('click', () => ask(on ? 0 : 1));
        return {
            state(now, reason) {
                if (!button) return;
                if (now) ask(2);
                if (reason) toast(bastionSay(reason), Math.max(4000, reason.length * 80));
                else if (now !== on) toast(now ? 'Maus und Tastatur am Gerät sind gesperrt' : 'Maus und Tastatur am Gerät sind wieder frei');
                on = now;
                button.hidden = false;
                show();
            },
            reset() { if (button) { on = false; button.hidden = true; show(); } },
        };
    })();

    // ---- Ende-zu-Ende-Verschlüsselung und Aufnahme ----
    const lockMenu = $('[data-remote-seal]');
    /** Leer = nicht verschlüsselt. */
    function showSeal(code) {
        if (!lockMenu) return;
        lockMenu.hidden = false;
        lockMenu.classList.toggle('sealed', !!code);
        lockMenu.querySelector('[data-seal-on]').hidden = !code;
        lockMenu.querySelector('[data-seal-off]').hidden = !!code;
        lockMenu.querySelector('[data-seal-code]').textContent = code && `${code.slice(0, 3)} ${code.slice(3)}`;
        lockMenu.querySelector('summary').dataset.tip = code ? 'Ende-zu-Ende verschlüsselt' : 'Nicht Ende-zu-Ende verschlüsselt';
    }
    const recording = window.bastionRemoteRecord?.({
        root, canvas, toast, prefs, savePrefs,
        tell(on) { const v = msg(T.Record, 1); v.setUint8(1, on ? 1 : 0); send(v.buffer); },
    });

    // ---- Verbindung ----
    let seal = null;
    let lastStatus = { text: '', at: 0 };
    function connect() {
        const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
        ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
        ws.binaryType = 'arraybuffer';
        setState('Verbinde …', 'connecting');
        showOverlay('Warte auf das Gerät …');
        const begin = () => { open = true; sendSettings(); shortcuts.update?.(); };
        const end = text => { lastStatus = { text, at: Date.now() }; showOverlay(text); ws.close(1000, 'Verschlüsselung'); };
        seal = root.dataset.sealed !== '1' ? null : window.bastionRemoteSeal({
            session: root.dataset.session, device: root.dataset.device, deliver: onMessage, failed: end,
            raw: data => { if (ws.readyState === WebSocket.OPEN) ws.send(data); },
            ready: code => { showSeal(code); begin(); },
            changed: () => window.bastionConfirm('Der Schlüssel dieses Geräts ist ein anderer als beim letzten Mal. Das ist normal, wenn der Agent oder das System neu installiert wurde. Sonst könnte jemand zwischen dir und dem Gerät mitlesen. Trenne dann die Verbindung und frag beim Gerät nach.',
                { title: 'Schlüssel des Geräts geändert', ok: 'Vertrauen und weiter', cancel: 'Trennen', danger: true }),
        });
        ws.onopen = () => { if (seal) seal.start(); else { showSeal(''); begin(); } };
        ws.onmessage = ev => { if (!(ev.data instanceof ArrayBuffer) || !ev.data.byteLength) return; if (seal) seal.receive(ev.data); else onMessage(ev.data); };
        ws.onclose = ev => {
            open = false;
            recording?.stop();
            shortcuts.update?.();
            connectedAt = 0;
            inputLock.reset();
            setState('Getrennt', '');
            if (background) { showOverlay(''); if (!closedByUser) background.disconnected(bastionSay(ev.reason), Date.now() - lastStatus.at < 3000 ? bastionSay(lastStatus.text) : ''); return; }
            // Hat das Gerät gerade noch gesagt, warum Schluss ist, bleibt das stehen.
            if (!closedByUser && Date.now() - lastStatus.at > 3000)
                showOverlay(ev.reason ? `Verbindung beendet: ${bastionSay(ev.reason)}` : 'Verbindung beendet. Über die Geräteseite neu starten.');
        };
    }

    const two = n => String(n).padStart(2, '0');
    setInterval(() => {
        if (!open) return;
        const mbit = (bytes * 8 / 1e6).toFixed(1).replace('.', bastionLang.comma);
        infoEl.textContent = canvas.width ? `${canvas.width}×${canvas.height} · ${activeCodec} · ${frames} FPS · ${mbit} Mbit/s` : '';
        frames = 0; bytes = 0;
        if (connectedAt) {
            const s = Math.floor((Date.now() - connectedAt) / 1000);
            timerEl.textContent = `${two(Math.floor(s / 3600))}:${two(Math.floor(s / 60) % 60)}:${two(s % 60)}`;
        }
    }, 1000);

    // ---- Maus ----
    // Fenster für einen einzelnen Monitor: Beim Ziehen über den Bildrand hinaus geht die Maus auf dem
    // Nachbarmonitor weiter (z. B. ein Fenster rüberziehen). Das Gerät begrenzt auf den Gesamtbildschirm.
    const singleMonitor = () => (displayInfo?.monitor ?? -1) >= 0 && (displayInfo?.monitors?.length ?? 0) > 1;
    let dragging = 0;
    function pos(ev) {
        const r = canvas.getBoundingClientRect();
        const x = Math.round((ev.clientX - r.left) * canvas.width / r.width);
        const y = Math.round((ev.clientY - r.top) * canvas.height / r.height);
        if (dragging && singleMonitor()) {
            const c = n => Math.max(-32768, Math.min(32767, n));
            return [c(x), c(y)];
        }
        return [Math.max(0, Math.min(canvas.width - 1, x)), Math.max(0, Math.min(canvas.height - 1, y))];
    }
    canvas.addEventListener('pointerdown', ev => {
        dragging++;
        try { canvas.setPointerCapture(ev.pointerId); } catch { }
    });
    // Erst nach dem mouseup zurücksetzen, damit auch das Loslassen jenseits des Rands ankommt.
    const endDrag = () => setTimeout(() => { dragging = 0; }, 0);
    canvas.addEventListener('pointerup', endDrag);
    canvas.addEventListener('lostpointercapture', endDrag);
    // Zwei Monitorfenster nebeneinander: Die Maus kommt herein, dann bekommt dieses Fenster gleich auch die Tastatur.
    canvas.addEventListener('pointerenter', () => {
        if (!document.hasFocus() && singleMonitor()) { try { window.focus(); } catch { } canvas.focus({ preventScroll: true }); }
    });
    let lastMove = 0, pendingMove = null;
    canvas.addEventListener('mousemove', ev => {
        pendingMove = pos(ev);
        const now = performance.now();
        if (now - lastMove < 16) return; // höchstens ~60 Bewegungen pro Sekunde
        lastMove = now;
        flushMove();
    });
    function flushMove() {
        if (!pendingMove) return;
        const v = msg(T.MouseMove, 4);
        v.setInt16(1, pendingMove[0], true);
        v.setInt16(3, pendingMove[1], true);
        pendingMove = null;
        send(v.buffer);
    }
    function button(ev, down) {
        const map = { 0: 0, 1: 1, 2: 2 };
        if (!(ev.button in map)) return;
        ev.preventDefault();
        canvas.focus();
        const [x, y] = pos(ev);
        const v = msg(T.MouseButton, 6);
        v.setUint8(1, map[ev.button]);
        v.setUint8(2, down ? 1 : 0);
        v.setInt16(3, x, true);
        v.setInt16(5, y, true);
        send(v.buffer);
    }
    canvas.addEventListener('mousedown', ev => button(ev, true));
    canvas.addEventListener('mouseup', ev => button(ev, false));
    canvas.addEventListener('contextmenu', ev => ev.preventDefault());
    canvas.addEventListener('wheel', ev => {
        ev.preventDefault();
        // Browser liefern Pixel oder Zeilen, Windows erwartet Vielfache von 120 pro Raste.
        const unit = ev.deltaMode === 1 ? 40 : ev.deltaMode === 2 ? 800 : 1;
        const clamp = n => Math.max(-32000, Math.min(32000, Math.round(n)));
        const v = msg(T.MouseWheel, 4);
        v.setInt16(1, clamp(-ev.deltaY * unit * 1.2), true);
        v.setInt16(3, clamp(ev.deltaX * unit * 1.2), true);
        send(v.buffer);
    }, { passive: false });

    // ---- Tastatur ----
    function key(code, down) {
        if (!code || code.length > 32) return;
        const v = msg(T.Key, 2 + code.length);
        v.setUint8(1, down ? 1 : 0);
        v.setUint8(2, code.length);
        for (let i = 0; i < code.length; i++) v.setUint8(3 + i, code.charCodeAt(i) & 0x7f);
        send(v.buffer);
    }
    // Am Mac heißt Strg+C ⌘C. Wer vor einem PC sitzt, soll nicht umdenken müssen (abschaltbar im Menü der Tasten).
    const isMac = root.dataset.platform === 'macos';
    const command = root.querySelector('[data-remote-command]');
    const CommandKey = 'bastion-remote-mac-command';
    if (command) {
        command.checked = (localStorage.getItem(CommandKey) ?? (/Mac/.test(navigator.platform) ? '0' : '1')) === '1';
        command.addEventListener('change', () => localStorage.setItem(CommandKey, command.checked ? '1' : '0'));
    }
    const target = code => command?.checked ? { ControlLeft: 'MetaLeft', ControlRight: 'MetaRight' }[code] ?? code : code;
    // Mit AltGr liegen die Zeichen am Mac auf anderen Tasten, deshalb geht dort das Zeichen selbst auf die Reise.
    const typed = new Set();
    function macCharacter(ev) {
        if (!isMac || !ev.getModifierState('AltGraph')) return false;
        if (ev.code === 'AltRight') queue(() => ['ControlLeft', 'MetaLeft'].forEach(c => key(c, false))); // Windows drückt bei AltGr auch Strg
        else if ([...ev.key].length === 1) queue(() => sendText(T.TypeText, ev.key));
        else return false;
        typed.add(ev.code);
        return true;
    }
    // Tasten in Reihenfolge senden; Strg+V wartet kurz, bis die lokale Zwischenablage gelesen ist.
    let keyChain = Promise.resolve();
    const queue = fn => { keyChain = keyChain.then(fn).catch(() => { }); };
    // Strg+V: Das Paste-Ereignis des Browsers liefert Text oder kopierte Dateien (ohne Rückfrage nach Berechtigung).
    let pasteWaiter = null;
    canvas.addEventListener('paste', ev => {
        if (!pasteWaiter) return;
        ev.preventDefault();
        const files = [...(ev.clipboardData?.files || [])];
        pasteWaiter(files.length ? { files } : { text: ev.clipboardData?.getData('text/plain') ?? '' });
    });
    const shortcuts = window.bastionRemoteKeys(root, canvas, () => open, prefs, savePrefs, toast);
    // Konsole einer Hyper-V-VM (ab 0.76.1): vmconnect kennt kein Einfügen, deshalb tippt Strg+V den Text. Mit Umschalt geht das Kürzel selbst an die VM.
    const vmConsole = root.dataset.vm === '1';
    function vmPaste(ev) {
        const free = () => { for (const c of new Set([...pressed.values(), 'ControlLeft', 'ShiftLeft'])) key(c, false); };
        if (ev.repeat) { ev.preventDefault(); return; }
        if (ev.shiftKey) {
            ev.preventDefault();
            queue(() => { free(); key('ControlLeft', true); key('KeyV', true); key('KeyV', false); key('ControlLeft', false); });
            return;
        }
        const got = new Promise(resolve => { pasteWaiter = resolve; setTimeout(() => resolve(null), 250); }).finally(() => { pasteWaiter = null; });
        queue(async () => {
            const clip = await got, text = clip ? clip.text : await localClipboard();
            free();
            if (text) typeKeys(text); else toast('In der Zwischenablage ist kein Text.');
        });
    }
    canvas.addEventListener('keydown', ev => {
        if (shortcuts.hello(ev) || macCharacter(ev)) { ev.preventDefault(); return; }
        const code = target(ev.code);
        if (vmConsole && ev.key.toLowerCase() === 'v' && (ev.ctrlKey || ev.metaKey) && !ev.altKey) { vmPaste(ev); return; }
        const isPaste = ev.code === 'KeyV' && (ev.ctrlKey || ev.metaKey) && !ev.altKey && !ev.repeat;
        // Strg+V nicht abfangen, damit der Browser das Paste-Ereignis auslöst.
        if (!isPaste) ev.preventDefault();
        pressed.set(ev.code, code);
        const sync = set('clipboard')?.checked && displayInfo?.canClipboard;
        if (isPaste && background) {
            // Die Zwischenablage am Gerät gehört dem Benutzer dort. Deshalb wird der Text eingetippt, vorher Strg loslassen.
            const got = new Promise(resolve => { pasteWaiter = resolve; setTimeout(() => resolve(null), 250); }).finally(() => { pasteWaiter = null; });
            queue(async () => {
                const clip = await got;
                if (clip?.files) { background.files(clip.files); return; }
                const text = clip ? clip.text : await localClipboard();
                for (const c of ['ControlLeft', 'ControlRight', 'MetaLeft', 'MetaRight']) if (pressed.has(c)) key(pressed.get(c), false);
                if (text) sendText(T.TypeText, text);
            });
            return;
        }
        if (isPaste && (sync || window.bastionRemoteFiles?.canUpload)) {
            const got = new Promise(resolve => {
                pasteWaiter = resolve;
                setTimeout(() => resolve(null), 250);
            }).finally(() => { pasteWaiter = null; });
            queue(async () => {
                const clip = await got;
                if (clip?.files) {
                    // Kopierte Dateien: auf das Gerät übertragen statt Strg+V weiterzugeben.
                    window.bastionRemoteFiles?.upload(clip.files);
                    return;
                }
                if (sync) {
                    const text = clip ? clip.text : await localClipboard();
                    if (text) sendText(T.ClipboardSet, text);
                }
                key(code, true);
            });
        } else {
            if (isPaste) ev.preventDefault();
            queue(() => key(code, true));
        }
    });
    canvas.addEventListener('keyup', ev => {
        ev.preventDefault();
        if (shortcuts.hello(ev)) return;
        if (typed.delete(ev.code)) return;
        const code = pressed.get(ev.code) ?? target(ev.code);
        pressed.delete(ev.code);
        queue(() => key(code, false));
    });
    // Fokus weg (z. B. Alt+Tab im eigenen System): gedrückte Tasten lösen, sonst "klemmen" sie auf dem Gerät.
    canvas.addEventListener('blur', () => {
        const codes = [...pressed.values()];
        pressed.clear();
        queue(() => codes.forEach(c => key(c, false)));
    });

    // Tastenkombination aus dem Menü: alle drücken, dann rückwärts loslassen.
    function combo(spec) {
        if (spec === 'cad') { simple(T.CtrlAltDel); return; }
        const codes = spec.split('+');
        queue(async () => {
            for (const c of codes) key(c, true);
            await new Promise(r => setTimeout(r, 40));
            for (const c of [...codes].reverse()) key(c, false);
        });
    }
    root.querySelectorAll('[data-combo]').forEach(b => b.addEventListener('click', () => {
        combo(b.dataset.combo);
        b.closest('details')?.removeAttribute('open');
        canvas.focus();
    }));

    // ---- Text senden ----
    const textDialog = root.querySelector('[data-remote-text-dialog]');
    if (textDialog) {
        const input = textDialog.querySelector('[data-remote-text-input]');
        $('[data-remote-text]').addEventListener('click', async () => {
            if (!input.value) input.value = (await localClipboard()) ?? '';
            textDialog.showModal();
            input.focus();
            input.select();
        });
        textDialog.querySelector('[data-close]').addEventListener('click', () => textDialog.close());
        textDialog.querySelector('[data-remote-text-clip]')?.addEventListener('click', () => {
            if (!input.value) return;
            sendText(T.ClipboardSet, input.value);
            textDialog.close();
            toast('Text liegt in der Zwischenablage des Geräts');
            canvas.focus();
        });
        textDialog.querySelector('[data-remote-text-type]').addEventListener('click', () => {
            if (!input.value) return;
            sendText(T.TypeText, input.value);
            textDialog.close();
            toast('Text wird eingetippt');
            canvas.focus();
        });
    }
    // ---- Zwischenablage als Tastenanschläge (z. B. Hyper-V-Konsole, die keine Unicode-Eingaben annimmt) ----
    const MaxKeys = 10000;
    function typeKeys(text) {
        text = text.replace(/\r\n?/g, '\n');
        if (text.length > MaxKeys) { toast(`Höchstens ${MaxKeys.toLocaleString(bastionLang.numbers)} Zeichen`); return false; }
        sendText(T.TypeKeys, text);
        toast(`${text.length.toLocaleString(bastionLang.numbers)} Zeichen werden als Tastenanschläge getippt`);
        canvas.focus();
        return true;
    }
    $('[data-remote-typekeys]')?.addEventListener('click', async () => {
        const text = await localClipboard();
        if (text) { typeKeys(text); return; }
        // Ohne Leserecht auf die Zwischenablage (oder wenn sie leer ist) den Dialog zum Einfügen öffnen.
        $('[data-remote-text]')?.click();
    });
    textDialog?.querySelector('[data-remote-text-keys]')?.addEventListener('click', () => {
        const input = textDialog.querySelector('[data-remote-text-input]');
        if (!input.value) return;
        if (typeKeys(input.value)) textDialog.close();
    });
    $('[data-remote-lock]')?.addEventListener('click', () => { simple(T.LockScreen); toast('Gerät wird gesperrt'); });

    // ---- Einstellungen ----
    function onSetting(name, fn) { set(name)?.addEventListener('change', fn); }
    for (const name of settingNames) {
        onSetting(name, () => {
            prefs[name] = set(name).value;
            savePrefs();
            if (name === 'codec') { brokenCodecs.clear(); decodeErrors = 0; }
            updateCodecOptions();
            sendSettings();
            simple(T.RefreshFull);
        });
    }
    onSetting('hideCursor', () => { prefs.hideCursor = set('hideCursor').checked; savePrefs(); if (open) sendSettings(); });
    onSetting('oneToOne', () => { prefs.oneToOne = set('oneToOne').checked; savePrefs(); layout(); });
    onSetting('clipboard', () => { prefs.clipboard = set('clipboard').checked; savePrefs(); sendClipboardSync(); });
    onSetting('monitor', () => selectMonitor(Number(set('monitor').value)));
    // Jeder weitere Monitor bekommt ein eigenes Fenster (eigene Sitzung). Mit der Fensterverwaltung des Browsers
    // (Chrome/Edge) landen die Fenster gleich auf den eigenen Bildschirmen, sonst versetzt.
    // Je Klick lässt der Browser nur ein Fenster zu, solange Pop-ups für Bastion nicht erlaubt sind (ab 0.108.0). Den Rest öffnet man dann im Fenster einzeln.
    const extra = new Map(), extraDialog = $('[data-remote-windows-dialog]'), isOpen = m => { const w = extra.get(m.index); return !!w && !w.closed; };
    /** Die übrigen Monitore und Bildschirme, beide von links nach rechts. Der Bildschirm, auf dem dieses Fenster steht, bleibt frei. */
    async function spread() {
        const mine = displayInfo.monitor >= 0 ? displayInfo.monitor : displayInfo.monitors[0].index;
        if (displayInfo.monitor < 0) selectMonitor(mine);
        let screens = [];
        try { const d = await window.getScreenDetails?.(); screens = d ? d.screens.filter(s => s !== d.currentScreen) : []; } catch { screens = []; }
        const order = (x, y) => (a, b) => a[x] - b[x] || a[y] - b[y];
        screens.sort(order('availLeft', 'availTop'));
        return displayInfo.monitors.filter(m => m.index !== mine).sort(order('x', 'y')).map((monitor, i) => ({ monitor, i, screen: screens[i] }));
    }
    function openMonitor({ monitor, i, screen: s }) {
        if (isOpen(monitor)) { extra.get(monitor.index).focus(); return true; }
        const w = s ? s.availWidth : Math.min(screen.availWidth, 1280), h = s ? s.availHeight : Math.min(screen.availHeight, 800);
        const left = s ? s.availLeft : 60 + 40 * (i + 1), top = s ? s.availTop : 60 + 40 * (i + 1);
        extra.set(monitor.index, window.open(`${location.pathname}?monitor=${monitor.index}`, `bastion-remote-${root.dataset.device.replaceAll('-', '')}-m${monitor.index}`,
            `popup=yes,width=${w},height=${h},left=${left},top=${top}`));
        return isOpen(monitor);
    }
    const spreadDone = places => toast(places.every(p => p.screen) ? 'Fenster für die weiteren Monitore geöffnet' : 'Fenster geöffnet: einfach auf deine anderen Bildschirme ziehen');
    function drawPlaces(places) {
        extraDialog.querySelector('[data-remote-windows-list]').replaceChildren(...places.map(p => {
            const line = document.createElement('li'), name = document.createElement('span'), done = isOpen(p.monitor), b = document.createElement(done ? 'span' : 'button');
            name.textContent = `${p.monitor.index + 1}: ${p.monitor.name || 'Monitor'} (${p.monitor.width}×${p.monitor.height})`;
            b.textContent = done ? 'Geöffnet' : 'Öffnen'; b.className = done ? 'badge ok' : 'button small';
            if (!done) {
                b.type = 'button';
                b.addEventListener('click', () => {
                    if (!openMonitor(p)) { toast('Der Browser hat das Fenster blockiert'); return; }
                    drawPlaces(places);
                    if (places.every(x => isOpen(x.monitor))) { extraDialog.close(); spreadDone(places); }
                });
            }
            line.append(name, b);
            return line;
        }));
    }
    root.querySelector('[data-remote-monitor-windows]')?.addEventListener('click', async () => {
        if ((displayInfo?.monitors?.length ?? 0) < 2) return;
        const places = await spread();
        root.querySelector('details.remote-menu[open]')?.removeAttribute('open');
        const blocked = places.filter(p => !openMonitor(p));
        if (!blocked.length) { spreadDone(places); return; }
        console.info(`Jeden Monitor in eigenem Fenster: ${places.length - blocked.length} von ${places.length} geöffnet, den Rest hat der Browser blockiert.`);
        drawPlaces(places);
        extraDialog.showModal();
    });
    // Wer ein Fenster wieder schließt, soll es hier noch einmal öffnen können.
    extraDialog?.querySelector('[data-remote-windows-close]').addEventListener('click', () => extraDialog.close());
    onSetting('session', () => {
        const value = set('session').value;
        const v = msg(T.SelectSession, 4);
        v.setUint32(1, value === 'console' ? 0xFFFFFFFF : Number(value), true);
        send(v.buffer);
        showOverlay('Wechsle die Sitzung …');
    });
    onSetting('resolution', () => {
        const [w, h, hz] = set('resolution').value === '0' ? [0, 0, 0] : set('resolution').value.split('x').map(Number);
        const v = msg(T.SetResolution, 6);
        v.setUint16(1, w, true);
        v.setUint16(3, h, true);
        v.setUint16(5, hz, true);
        send(v.buffer);
    });
    function sendDeclutter(on) {
        const v = msg(T.Declutter, 1);
        v.setUint8(1, on ? 1 : 0);
        send(v.buffer);
    }
    // Gilt für diese Sitzung. Ob es bei jeder Verbindung passiert, steht im Profil.
    onSetting('declutter', () => sendDeclutter(set('declutter').checked));
    // Offene Menüs bei Klick daneben schließen.
    document.addEventListener('click', ev => {
        root.querySelectorAll('details.remote-menu[open]').forEach(d => { if (!d.contains(ev.target)) d.removeAttribute('open'); });
    });

    // ---- Leiste ----
    $('[data-remote-fullscreen]').addEventListener('click', async () => {
        if (document.fullscreenElement) { await document.exitFullscreen(); return; }
        // Mit dem ganzen Bereich, damit der Chat daneben sichtbar bleibt.
        await stage.parentElement.requestFullscreen();
        // Im Vollbild lassen sich Tasten wie Esc oder Alt+Tab (soweit der Browser es erlaubt) mitnehmen.
        // Das darf nur die oberste Seite, im Overlay also die Seite darunter.
        try { await window.top.navigator.keyboard?.lock?.(); } catch { }
        canvas.focus();
    });
    $('[data-remote-close]').addEventListener('click', async () => {
        if (background && !await background.end()) return;
        closedByUser = true;
        if (recording?.active()) { await recording.stop(); await new Promise(r => setTimeout(r, 1500)); } // dem Browser Zeit zum Speichern lassen
        ws?.close(1000, 'Vom Benutzer beendet');
        leave();
    });
    // Im Popup-Fenster: Fenster schließen. Sonst zurück zur Geräteseite.
    const inPopup = () => window.bastionOverlay.self || window.opener && !window.opener.closed;
    const leave = () => bastionPopup.leave(() => { location.href = root.dataset.back; });
    const back = $('[data-remote-back]');
    if (back && inPopup()) back.hidden = true;
    back?.addEventListener('click', ev => {
        if (inPopup()) { ev.preventDefault(); closedByUser = true; ws?.close(1000); leave(); }
    });
    // Aus dem eigenen Fenster oder Overlay in einen Tab umziehen. Ohne Sitzung in der Adresse baut die Seite dort selbst eine neue auf.
    const toTab = $('[data-remote-tab]');
    toTab.hidden = !bastionPopup.floating();
    toTab.addEventListener('click', () => {
        const monitor = displayInfo?.monitor ?? new URLSearchParams(location.search).get('monitor');
        const query = new URLSearchParams({ ...(monitor == null || monitor === '' ? {} : { monitor }), ...(vmConsole ? { vm: 'true' } : {}) }).toString();
        if (!window.open(location.pathname + (query && '?' + query), '_blank')) { toast('Der Browser hat den neuen Tab blockiert'); return; }
        closedByUser = true;
        ws?.close(1000, 'In Tab verschoben');
        bastionPopup.leave(() => { });
    });
    // pagehide statt beforeunload: Bricht der Benutzer das Verlassen der Seite ab, läuft die Fernwartung weiter.
    window.addEventListener('pagehide', () => { closedByUser = true; ws?.close(1000); });

    background = window.bastionBackground?.({
        root, stage, canvas, toast, setState, showOverlay, send, simple, msg,
        /** Seite neu verbinden: Die alte Sitzung ist damit zu Ende. */
        restart(form) { closedByUser = true; ws?.close(1000); form.submit(); },
    }) ?? null;
    connect();
})();
