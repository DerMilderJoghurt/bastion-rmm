// Bastion RMM – Remote-Shell als echtes Terminal (xterm.js). Protokoll: Bastion.Shared/Contracts/RemoteChannelProtocol.cs (RemoteShellProtocol).
(() => {
    'use strict';
    const root = document.querySelector('[data-shell]');
    if (!root || !window.Terminal) return;
    const T = { Input: 0x60, Restart: 0x61, Resize: 0x62, Stdout: 0x70, Exited: 0x72, Info: 0x73, Sessions: 0x74, HostKey: 0x75 };
    const ssh = root.dataset.shellKind === 'ssh';
    const $ = s => root.querySelector(s);
    const stateEl = $('[data-shell-state]'), infoEl = $('[data-shell-info]'), screen = $('[data-shell-screen]');
    const enc = new TextEncoder(), dec = new TextDecoder();
    const StoreKey = 'bastion-shell-font';
    let ws = null, open = false, closedByUser = false, exited = false;
    let fontSize = Math.min(28, Math.max(9, Number(localStorage.getItem(StoreKey)) || 14));

    const theme = {
        background: '#0c0c0c', foreground: '#cccccc', cursor: '#ffffff', selectionBackground: '#264f78',
        black: '#0c0c0c', red: '#c50f1f', green: '#13a10e', yellow: '#c19c00', blue: '#0037da', magenta: '#881798',
        cyan: '#3a96dd', white: '#cccccc', brightBlack: '#767676', brightRed: '#e74856', brightGreen: '#16c60c',
        brightYellow: '#f9f1a5', brightBlue: '#3b78ff', brightMagenta: '#b4009e', brightCyan: '#61d6d6', brightWhite: '#f2f2f2',
    };
    const term = new window.Terminal({
        fontFamily: '"Cascadia Mono", "Cascadia Code", Consolas, "DejaVu Sans Mono", ui-monospace, monospace',
        fontSize, cursorBlink: true, scrollback: 10000, allowProposedApi: false,
        theme,
    });
    const fit = new window.FitAddon.FitAddon();
    term.loadAddon(fit);
    term.open(screen);

    const setState = (text, kind) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    function send(type, payload) {
        if (!open) return;
        const buf = new Uint8Array(1 + (payload?.length ?? 0));
        buf[0] = type;
        if (payload) buf.set(payload, 1);
        ws.send(buf);
    }
    function sendSize() {
        const b = new Uint8Array(4), v = new DataView(b.buffer);
        v.setUint16(0, term.cols, true); v.setUint16(2, term.rows, true);
        send(T.Resize, b);
    }
    function refit() { try { fit.fit(); } catch { /* unsichtbar */ } }

    // „Alles“ reicht bis zur letzten Bildschirmzeile, auch wenn dort noch nichts steht. Die leeren Zeilen am Ende kopiert niemand mit.
    async function copy() {
        await navigator.clipboard?.writeText(term.getSelection().replace(/\s+$/, '')).catch(() => { });
    }
    /** Alles markieren, auch was schon nach oben gescrollt ist (ab 0.80.0). */
    const windows = root.dataset.windows === '1';
    function isSelectAll(ev) {
        if (ev.altKey || ev.key.toLowerCase() !== 'a') return false;
        if (ev.metaKey) return !ev.ctrlKey; // Mac im Browser
        if (!ev.ctrlKey) return false;
        // Unter Linux und macOS springt Strg+A an den Zeilenanfang, und screen braucht es. Programme im ganzen Fenster, etwa ein Editor, behalten es auch unter Windows.
        return ev.shiftKey || windows && term.buffer.active.type === 'normal';
    }

    // Strg+C mit Markierung kopiert, sonst geht es als Abbruch an die Shell. Strg+V fügt ein (Browser-Paste-Ereignis). Am Mac dasselbe mit ⌘.
    term.attachCustomKeyEventHandler(ev => {
        if (ev.type !== 'keydown') return true;
        const key = ev.key.toLowerCase();
        // Sonst markiert der Browser die Seite oder öffnet eigene Fenster (Strg+Umschalt+A).
        if (isSelectAll(ev)) { ev.preventDefault(); term.selectAll(); return false; }
        if ((ev.ctrlKey || ev.metaKey) && !ev.altKey && key === 'c' && term.hasSelection()) {
            ev.preventDefault();
            copy();
            term.clearSelection();
            return false;
        }
        if (ev.ctrlKey && !ev.altKey && key === 'v') return false;
        if (ev.ctrlKey && ev.shiftKey && key === 'c') return false;
        return true;
    });
    $('[data-shell-all]').addEventListener('click', () => { menu.open = false; term.selectAll(); term.focus(); });
    // Rechtsklick wie in der Windows-Konsole: Markierung kopieren, sonst einfügen.
    screen.addEventListener('contextmenu', async ev => {
        ev.preventDefault();
        if (term.hasSelection()) {
            await copy();
            term.clearSelection();
        } else {
            const text = await navigator.clipboard?.readText().catch(() => '');
            if (text) term.paste(text);
        }
        term.focus();
    });

    term.onData(data => {
        if (exited) { exited = false; send(T.Restart); return; }
        send(T.Input, enc.encode(data));
    });
    term.onBinary(data => send(T.Input, Uint8Array.from(data, c => c.charCodeAt(0) & 0xff)));
    term.onResize(() => sendSize());
    new ResizeObserver(() => refit()).observe(screen);

    function fillUsers(list) {
        const box = $('[data-shell-user-list]');
        if (!box) return;
        const current = root.dataset.user;
        if (!list.length) {
            box.innerHTML = '<span class="menu-item disabled">Kein Benutzer angemeldet</span>';
            return;
        }
        box.replaceChildren(...list.map(s => {
            const b = document.createElement('button');
            b.type = 'submit'; b.name = 'user'; b.value = String(s.id);
            b.className = 'menu-item' + (String(s.id) === current ? ' checked' : '');
            b.textContent = `${s.user} (Sitzung ${s.id}${s.console ? ', Konsole' : ''}, ${s.state})`;
            return b;
        }));
        if (current) {
            const me = list.find(s => String(s.id) === current);
            if (me) $('[data-shell-as]').textContent = me.user;
        }
    }

    /** Der SSH-Server zeigt einen anderen Schlüssel als beim letzten Mal. Weiter geht es erst, wenn der Benutzer ihn annimmt. */
    async function otherKey({ known, seen }) {
        const text = seen ? `Bisher:\n${known}\n\nJetzt:\n${seen}` : `Bisher:\n${known}`;
        const ok = await window.bastionConfirm(`${bastionSay('Das ist normal, wenn der Server neu aufgesetzt wurde. Weißt du davon nichts, gibt sich vielleicht jemand als dieser Server aus. Dann brich ab.')}\n\n${text}`, { ok: 'Neuen Schlüssel annehmen', title: 'Der Server hat einen neuen Schlüssel', danger: true });
        if (!ok) { term.focus(); return; }
        const body = new FormData(); body.append('session', root.dataset.session); body.append('known', known); body.append('seen', seen);
        body.append('__RequestVerificationToken', root.querySelector('input[name="__RequestVerificationToken"]').value);
        const done = await fetch('?handler=Trust', { method: 'POST', body }).then(r => r.ok, () => false);
        if (done) send(T.Restart); else window.bastionToast?.('Der neue Schlüssel ließ sich nicht speichern.', 'error');
        term.focus();
    }

    function connect() {
        const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
        ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
        ws.binaryType = 'arraybuffer';
        setState('Verbinde …', 'connecting');
        ws.onopen = () => { open = true; refit(); sendSize(); term.focus(); };
        ws.onmessage = ev => {
            const data = new Uint8Array(ev.data);
            if (!data.length) return;
            const body = data.subarray(1);
            switch (data[0]) {
                case T.Stdout: term.write(body); break;
                case T.Info: infoEl.textContent = dec.decode(body); setState('Verbunden', 'online'); break;
                case T.Sessions: try { fillUsers(JSON.parse(dec.decode(body))); } catch { /* ignorieren */ } break;
                case T.HostKey: try { otherKey(JSON.parse(dec.decode(body))); } catch { /* ignorieren */ } break;
                case T.Exited: {
                    if (ssh) { term.write(`\r\n\x1b[36m— ${bastionSay('Abgemeldet. Taste drücken, um dich neu anzumelden.')} —\x1b[0m\r\n`); exited = true; setState('Abgemeldet', ''); break; }
                    const code = new DataView(body.buffer, body.byteOffset, 4).getInt32(0, true);
                    term.write(`\r\n\x1b[36m— Shell beendet (Code ${code}). Taste drücken, um sie neu zu starten. —\x1b[0m\r\n`);
                    exited = true;
                    break;
                }
            }
        };
        ws.onclose = ev => {
            open = false;
            setState('Getrennt', '');
            if (!closedByUser)
                term.write(`\r\n\x1b[33m— Verbindung beendet${ev.reason ? ': ' + bastionSay(ev.reason) : ''}. Mit F5 neu verbinden. —\x1b[0m\r\n`);
        };
    }

    function applyFont(delta) {
        fontSize = Math.min(28, Math.max(9, fontSize + delta));
        localStorage.setItem(StoreKey, String(fontSize));
        term.options.fontSize = fontSize;
        $('[data-shell-font-size]').textContent = String(fontSize);
        refit();
    }
    root.querySelectorAll('[data-shell-font]').forEach(b => b.addEventListener('click', () => applyFont(Number(b.dataset.shellFont))));
    $('[data-shell-font-size]').textContent = String(fontSize);

    const menu = $('[data-shell-menu]');
    document.addEventListener('click', ev => { if (menu.open && !menu.contains(ev.target)) menu.open = false; });
    menu.addEventListener('toggle', () => { if (!menu.open) term.focus(); });

    const recording = window.bastionShellRecord?.({ root, term, theme, toast: (text, ms) => window.bastionToast?.(text, 'info', ms) });
    document.addEventListener('click', ev => { for (const d of root.querySelectorAll('[data-close-outside][open]')) if (!d.contains(ev.target)) d.open = false; });

    // KI-Befehle (ab 0.96.0) landen als Text in der Shell und laufen erst mit Enter.
    const picker = $('[data-shell-commands]');
    if (picker) {
        const kind = root.dataset.shellKind, list = $('[data-shell-command-list]'), own = windows ? (kind === 'cmd' ? 'cmd' : 'powershell') : 'bash';
        const note = text => { const s = document.createElement('span'); s.className = 'menu-item disabled'; s.textContent = text; list.replaceChildren(s); };
        /** Mehrere Zeilen als ein Block, damit nicht schon die erste losläuft. In Klammern beendet „exit“ unter Linux nicht gleich die ganze Shell. */
        function block(script) {
            if (own === 'bash') return script.includes('\n') || /\bexit\b/.test(script) ? `(\n${script}\n)` : script;
            if (!script.includes('\n')) return script;
            if (own === 'powershell') return `& {\n${script}\n}`;
            const lines = script.split('\n').map(l => l.trim()).filter(l => l && !/^(rem\b|::|@echo off$)/i.test(l));
            // Sprungmarken, Klammern und %%-Schleifen gehen in der Eingabeaufforderung nur aus einer Datei.
            return lines.some(l => /^:|\bgoto\b|\bsetlocal\b|%%|[()]|\^$/i.test(l)) ? null : lines.join(' & ');
        }
        let loaded = false;
        picker.addEventListener('toggle', async () => {
            if (!picker.open) { term.focus(); return; }
            if (loaded) return;
            try {
                const r = await fetch(`/ai-commands?handler=Device&agent=${root.dataset.device}`, { cache: 'no-store', headers: { Accept: 'application/json' } });
                if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
                const { commands } = await r.json();
                loaded = true;
                if (!commands.length) { note('Für dieses Betriebssystem gibt es noch keinen KI-Befehl.'); return; }
                list.replaceChildren(...commands.map(c => {
                    const b = document.createElement('button'), name = document.createElement('span'), more = document.createElement('small'), text = c.shell === own ? block(c.script) : null;
                    b.type = 'button'; b.className = 'menu-item'; name.textContent = c.name; more.className = 'muted';
                    more.textContent = text !== null ? c.description : c.shell === own ? 'Geht nur über „KI-Befehl ausführen“ am Gerät' : c.shell === 'cmd' ? 'Nur für die Eingabeaufforderung' : 'Nur für PowerShell';
                    b.disabled = text === null;
                    b.addEventListener('click', () => { picker.open = false; term.paste(text); term.focus(); });
                    b.append(name, more);
                    return b;
                }));
            } catch (e) { note(e.message); }
        });
        document.addEventListener('click', ev => { if (picker.open && !picker.contains(ev.target)) picker.open = false; });
    }

    $('[data-shell-restart]').addEventListener('click', () => { exited = false; send(T.Restart); term.focus(); });
    $('[data-shell-close]').addEventListener('click', async () => {
        await recording?.stop();
        closedByUser = true; ws?.close(1000);
        bastionPopup.leave(() => history.back());
    });
    // In einen Tab umziehen: Ohne Sitzung in der Adresse startet die Seite dort eine neue Shell derselben Art.
    const toTab = $('[data-shell-tab]');
    toTab.hidden = !bastionPopup.floating();
    toTab.addEventListener('click', () => {
        const query = new URLSearchParams(location.search);
        query.delete('session');
        if (!window.open(`${location.pathname}?${query}`, '_blank')) { window.bastionToast?.('Der Browser hat den neuen Tab blockiert', 'error'); return; }
        closedByUser = true; ws?.close(1000);
        bastionPopup.leave(() => { });
    });
    // pagehide statt beforeunload: Bricht der Benutzer das Verlassen der Seite ab, läuft die Shell weiter.
    window.addEventListener('pagehide', () => { closedByUser = true; ws?.close(1000); });
    refit();
    connect();
})();
