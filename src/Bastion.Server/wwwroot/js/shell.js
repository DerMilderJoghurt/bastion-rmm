// Bastion RMM – Remote-Shell im Browser. Protokoll: Bastion.Shared/Contracts/RemoteChannelProtocol.cs (RemoteShellProtocol).
(() => {
    'use strict';
    const root = document.querySelector('[data-shell]');
    if (!root) return;
    const T = { Input: 0x60, Restart: 0x61, Stdout: 0x70, Stderr: 0x71, Exited: 0x72, Info: 0x73 };
    const $ = s => root.querySelector(s);
    const out = $('[data-shell-output]'), input = $('[data-shell-input]'), stateEl = $('[data-shell-state]');
    const prompt = $('[data-shell-prompt]').textContent;
    const enc = new TextEncoder(), dec = new TextDecoder();
    const history = [];
    let histPos = 0, ws = null, open = false, closedByUser = false;
    const MaxChars = 2_000_000;

    function setState(text, kind) { stateEl.textContent = text; stateEl.className = 'status' + (kind ? ' ' + kind : ''); }
    function append(text, cls) {
        const atBottom = out.scrollHeight - out.scrollTop - out.clientHeight < 40;
        const span = document.createElement('span');
        if (cls) span.className = cls;
        span.textContent = text;
        out.append(span);
        // Sehr lange Ausgaben vorne kürzen, damit der Browser flüssig bleibt.
        while (out.textContent.length > MaxChars && out.firstChild) out.firstChild.remove();
        if (atBottom) out.scrollTop = out.scrollHeight;
    }
    function send(type, text) {
        if (!open) return;
        const data = text ? enc.encode(text) : new Uint8Array();
        const buf = new Uint8Array(1 + data.length);
        buf[0] = type; buf.set(data, 1);
        ws.send(buf);
    }

    function connect() {
        const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
        ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
        ws.binaryType = 'arraybuffer';
        setState('Verbinde …', 'connecting');
        ws.onopen = () => { open = true; };
        ws.onmessage = ev => {
            const data = new Uint8Array(ev.data);
            if (!data.length) return;
            const body = data.subarray(1);
            switch (data[0]) {
                case T.Stdout: append(dec.decode(body)); break;
                case T.Stderr: append(dec.decode(body), 'err'); break;
                case T.Info: append(`— ${dec.decode(body)}\n`, 'info'); setState('Verbunden', 'online'); input.focus(); break;
                case T.Exited: append(`— Shell beendet (Code ${new DataView(body.buffer, body.byteOffset, 4).getInt32(0, true)}). Der nächste Befehl startet sie neu.\n`, 'info'); break;
            }
        };
        ws.onclose = ev => {
            open = false;
            setState('Getrennt', '');
            if (!closedByUser) append(`— Verbindung beendet${ev.reason ? ': ' + ev.reason : ''}. Über die Geräteseite neu öffnen.\n`, 'info');
        };
    }

    function run(cmd) {
        append(`${prompt} ${cmd}\n`, 'cmd');
        if (cmd.trim()) { history.push(cmd); if (history.length > 200) history.shift(); }
        histPos = history.length;
        // PowerShell mit "-Command -" braucht nach mehrzeiligen Blöcken eine Leerzeile.
        const tail = root.dataset.windows === '1' && cmd.includes('\n') ? '\n\n' : '\n';
        send(T.Input, cmd + tail);
    }

    $('[data-shell-form]').addEventListener('submit', ev => { ev.preventDefault(); run(input.value); input.value = ''; resize(); });
    function resize() { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 200) + 'px'; }
    input.addEventListener('input', resize);
    input.addEventListener('keydown', ev => {
        if (ev.key === 'Enter' && !ev.shiftKey) { ev.preventDefault(); run(input.value); input.value = ''; resize(); return; }
        if (ev.key === 'ArrowUp' && !input.value.includes('\n') && histPos > 0) { ev.preventDefault(); input.value = history[--histPos]; }
        else if (ev.key === 'ArrowDown' && !input.value.includes('\n')) {
            ev.preventDefault();
            histPos = Math.min(history.length, histPos + 1);
            input.value = history[histPos] ?? '';
        } else if (ev.key === 'c' && ev.ctrlKey && !input.value && !window.getSelection()?.toString()) {
            ev.preventDefault(); send(T.Restart);
        } else if (ev.key === 'l' && ev.ctrlKey) { ev.preventDefault(); out.replaceChildren(); }
    });
    $('[data-shell-restart]').addEventListener('click', () => { send(T.Restart); input.focus(); });
    $('[data-shell-clear]').addEventListener('click', () => { out.replaceChildren(); input.focus(); });
    $('[data-shell-close]').addEventListener('click', () => {
        closedByUser = true; ws?.close(1000);
        if (window.opener && !window.opener.closed) window.close(); else history.back();
    });
    out.addEventListener('click', () => { if (!window.getSelection()?.toString()) input.focus(); });
    window.addEventListener('beforeunload', () => { closedByUser = true; ws?.close(1000); });
    connect();
})();
