// Bastion RMM – Bildschirm-Fernwartung im Browser.
// Protokoll: siehe Bastion.Shared/Contracts/RemoteDesktopProtocol.cs (erstes Byte = Typ, Little Endian).
(() => {
    'use strict';
    const root = document.querySelector('[data-remote]');
    if (!root) return;

    const T = {
        ScreenInfo: 0x01, Frame: 0x02, Status: 0x03,
        FrameAck: 0x10, MouseMove: 0x11, MouseButton: 0x12, MouseWheel: 0x13,
        Key: 0x14, CtrlAltDel: 0x15, Settings: 0x16, RefreshFull: 0x17,
    };

    const $ = sel => root.querySelector(sel);
    const canvas = $('[data-remote-canvas]');
    const ctx = canvas.getContext('2d', { alpha: false });
    const stage = $('[data-remote-stage]');
    const overlay = $('[data-remote-overlay]');
    const stateEl = $('[data-remote-state]');
    const infoEl = $('[data-remote-info]');
    const quality = $('[data-remote-quality]');
    const fit = $('[data-remote-fit]');

    let ws = null;
    let open = false;
    let closedByUser = false;
    let frames = 0, bytes = 0;
    const pressed = new Set();

    function setState(text, kind) {
        stateEl.textContent = text;
        stateEl.className = 'status' + (kind ? ' ' + kind : '');
    }
    function showOverlay(text) {
        overlay.textContent = text;
        overlay.hidden = !text;
    }

    // Nur zusehen (Recht „Bildschirm ansehen“): keine Eingaben schicken. Der Server filtert sie ohnehin.
    const viewOnly = root.dataset.viewOnly === '1';
    const inputTypes = new Set([0x11, 0x12, 0x13, 0x14, 0x15]);
    function send(bytesArray) {
        const bytes = bytesArray instanceof ArrayBuffer ? new Uint8Array(bytesArray) : new Uint8Array(bytesArray.buffer ?? bytesArray);
        if (viewOnly && inputTypes.has(bytes[0])) return;
        if (open && ws.readyState === WebSocket.OPEN) ws.send(bytesArray);
    }
    function msg(type, size) {
        const buf = new ArrayBuffer(1 + size);
        const view = new DataView(buf);
        view.setUint8(0, type);
        return view;
    }
    function sendSettings() {
        const v = msg(T.Settings, 2);
        v.setUint8(1, Number(quality.value));
        v.setUint8(2, 20);
        send(v.buffer);
    }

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
        frames++;
        bytes += data.byteLength;
        send(new Uint8Array([T.FrameAck]).buffer);
    }

    function onMessage(ev) {
        const data = ev.data;
        if (!(data instanceof ArrayBuffer) || data.byteLength === 0) return;
        const view = new DataView(data);
        switch (view.getUint8(0)) {
            case T.ScreenInfo: {
                const w = view.getUint16(1, true), h = view.getUint16(3, true);
                if (canvas.width !== w || canvas.height !== h) {
                    canvas.width = w;
                    canvas.height = h;
                }
                showOverlay('');
                setState('Verbunden', 'online');
                break;
            }
            case T.Frame:
                // Bilder strikt nacheinander zeichnen, damit spätere Kacheln frühere überdecken.
                drawing = drawing.then(() => drawFrame(data)).catch(err => console.warn('Bild fehlerhaft', err));
                break;
            case T.Status: {
                const text = new TextDecoder().decode(new Uint8Array(data, 1));
                showOverlay(text);
                break;
            }
        }
    }

    // ---- Verbindung ----
    function connect() {
        const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
        ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
        ws.binaryType = 'arraybuffer';
        setState('Verbinde …', 'connecting');
        showOverlay('Warte auf das Gerät …');
        ws.onopen = () => { open = true; sendSettings(); };
        ws.onmessage = onMessage;
        ws.onclose = ev => {
            open = false;
            setState('Getrennt', '');
            if (!closedByUser)
                showOverlay(ev.reason ? `Verbindung beendet: ${ev.reason}` : 'Verbindung beendet. Über die Geräteseite neu starten.');
        };
    }

    setInterval(() => {
        if (!open) return;
        infoEl.textContent = `${canvas.width}×${canvas.height} · ${frames} Bilder/s · ${(bytes * 8 / 1e6).toFixed(1)} Mbit/s`;
        frames = 0; bytes = 0;
    }, 1000);

    // ---- Maus ----
    function pos(ev) {
        const r = canvas.getBoundingClientRect();
        const x = Math.round((ev.clientX - r.left) * canvas.width / r.width);
        const y = Math.round((ev.clientY - r.top) * canvas.height / r.height);
        return [Math.max(0, Math.min(canvas.width - 1, x)), Math.max(0, Math.min(canvas.height - 1, y))];
    }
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
        v.setUint16(1, pendingMove[0], true);
        v.setUint16(3, pendingMove[1], true);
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
        v.setUint16(3, x, true);
        v.setUint16(5, y, true);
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
    canvas.addEventListener('keydown', ev => {
        ev.preventDefault();
        pressed.add(ev.code);
        key(ev.code, true);
    });
    canvas.addEventListener('keyup', ev => {
        ev.preventDefault();
        pressed.delete(ev.code);
        key(ev.code, false);
    });
    // Fokus weg (z. B. Alt+Tab im eigenen System): gedrückte Tasten lösen, sonst "klemmen" sie auf dem Gerät.
    canvas.addEventListener('blur', () => {
        for (const code of pressed) key(code, false);
        pressed.clear();
    });

    // ---- Leiste ----
    quality.addEventListener('change', () => { sendSettings(); send(new Uint8Array([T.RefreshFull]).buffer); });
    const applyFit = () => stage.classList.toggle('fit', fit.checked);
    fit.addEventListener('change', applyFit);
    applyFit();
    $('[data-remote-cad]').addEventListener('click', () => { send(new Uint8Array([T.CtrlAltDel]).buffer); canvas.focus(); });
    $('[data-remote-fullscreen]').addEventListener('click', async () => {
        if (document.fullscreenElement) { await document.exitFullscreen(); return; }
        await stage.requestFullscreen();
        // Im Vollbild lassen sich Tasten wie Esc oder Alt+Tab (soweit der Browser es erlaubt) mitnehmen.
        try { await navigator.keyboard?.lock?.(); } catch { }
        canvas.focus();
    });
    $('[data-remote-close]').addEventListener('click', () => {
        closedByUser = true;
        ws?.close(1000, 'Vom Benutzer beendet');
        leave();
    });
    // Im Popup-Fenster: Fenster schließen. Sonst zurück zur Geräteseite.
    function leave() {
        if (window.opener && !window.opener.closed) window.close();
        else location.href = root.dataset.back;
    }
    $('[data-remote-back]')?.addEventListener('click', ev => {
        if (window.opener && !window.opener.closed) { ev.preventDefault(); closedByUser = true; ws?.close(1000); window.close(); }
    });
    window.addEventListener('beforeunload', () => { closedByUser = true; ws?.close(1000); });

    connect();
})();
