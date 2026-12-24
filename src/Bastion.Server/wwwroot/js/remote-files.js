// Bastion RMM – Dateiübertragung im Fernwartungsfenster. Nutzt einen eigenen Dateikanal (Protokoll wie der Dateibrowser,
// RemoteFilesProtocol). Stellt window.bastionRemoteFiles bereit (Upload aus Strg+V in remote.js).
(() => {
    'use strict';
    const root = document.querySelector('[data-remote]');
    const panel = document.querySelector('[data-remote-files]');
    if (!root || !panel) return;
    const T = { Request: 0x40, UploadChunk: 0x41, Response: 0x50, DownloadChunk: 0x51 };
    const Chunk = 256 * 1024;
    const canUpload = panel.dataset.canUpload === '1';
    const $ = s => panel.querySelector(s);
    const list = $('[data-rf-list]'), pathInput = $('[data-rf-path]'), transfers = $('[data-rf-transfers]');
    const enc = new TextEncoder(), dec = new TextDecoder();
    let ws = null, ready = null, nextId = 1, current = '', home = '', sep = '\\', entries = [];
    const pending = new Map();

    const fmtSize = n => n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(1)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1)} MB` : `${(n / 1073741824).toFixed(2)} GB`;
    const join = (dir, name) => dir.endsWith('\\') || dir.endsWith('/') ? dir + name : dir + sep + name;
    function parent(p) {
        const t = p.replace(/[\\/]+$/, '');
        const i = Math.max(t.lastIndexOf('\\'), t.lastIndexOf('/'));
        return i < 0 ? null : (i === 0 ? '/' : t.slice(0, i + 1));
    }

    // ---- Verbindung (erst beim ersten Bedarf) ----
    function connect() {
        if (ready) return ready;
        ready = (async () => {
            const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
            const res = await fetch(`/devices/${root.dataset.device}/remote?handler=FilesSession`, {
                method: 'POST', headers: { RequestVerificationToken: token },
            });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung für Dateien.' : `Fehler ${res.status}`);
            const body = await res.json();
            if (!body.ok) throw new Error(body.message || 'Dateikanal nicht verfügbar.');
            const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
            ws = new WebSocket(`${proto}//${location.host}/relay/${body.session}/viewer`);
            ws.binaryType = 'arraybuffer';
            ws.onmessage = onMessage;
            await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = () => reject(new Error('Dateikanal nicht erreichbar.')); });
            ws.onclose = () => { ready = null; for (const p of pending.values()) p.reject(new Error('Verbindung beendet.')); pending.clear(); };
            const h = await request('home');
            home = h.path; sep = home.includes('\\') ? '\\' : '/';
            $('[data-rf-user]').textContent = h.user ? `Desktop von ${h.user}` : '';
            const target = document.querySelector('[data-remote-drop-target]');
            if (target) target.textContent = h.user ? `Desktop von ${h.user}` : home;
            await navigate(home);
        })();
        ready.catch(() => { ready = null; });
        return ready;
    }
    function request(op, fields = {}, handlers = {}) {
        const id = nextId++;
        const json = enc.encode(JSON.stringify({ id, op, ...fields }));
        const buf = new Uint8Array(1 + json.length);
        buf[0] = T.Request; buf.set(json, 1);
        return new Promise((resolve, reject) => {
            pending.set(id, { resolve, reject, ...handlers });
            ws.send(buf);
        }).finally(() => pending.delete(id));
    }
    function onMessage(ev) {
        const data = new Uint8Array(ev.data);
        if (!data.length) return;
        if (data[0] === T.Response) {
            const r = JSON.parse(dec.decode(data.subarray(1)));
            const p = pending.get(r.id);
            if (!p) return;
            if (!r.ok) { p.reject(new Error(bastionSay(r.error) || 'Fehler')); return; }
            if (r.done === false) { p.onStart?.(r); return; }
            p.resolve(r);
        } else if (data[0] === T.DownloadChunk) {
            const id = new DataView(data.buffer, data.byteOffset + 1, 4).getUint32(0, true);
            pending.get(id)?.onChunk?.(data.subarray(5));
        }
    }

    // ---- Liste ----
    async function navigate(path) {
        try {
            const r = await request('list', { path });
            current = r.path; entries = r.entries || [];
            pathInput.value = current;
            render();
        } catch (e) { note(e.message, false); pathInput.value = current; }
    }
    function render() {
        const visible = window.bastionHidden.filter(entries), note = window.bastionHidden.note(entries.length - visible.length, 'versteckter Eintrag', 'versteckte Einträge');
        list.replaceChildren(...visible.map(e => {
            const li = document.createElement('li');
            if (e.hidden) li.className = 'is-hidden';
            li.innerHTML = e.dir
                ? '<svg class="dir" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>'
                : '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M6 3h9l4 4v14H6z"/></svg>';
            li.append(Object.assign(document.createElement('span'), { textContent: e.name }), Object.assign(document.createElement('small'), { textContent: e.dir ? '' : fmtSize(e.size) }));
            li.title = e.dir ? 'Doppelklick öffnet den Ordner' : 'Doppelklick lädt die Datei herunter';
            li.addEventListener('dblclick', () => e.dir ? navigate(join(current, e.name)) : download(join(current, e.name), e.name, e.size));
            return li;
        }));
        if (!entries.length) list.innerHTML = '<li class="muted">Ordner ist leer.</li>';
        if (note) { const li = document.createElement('li'); li.append(note); list.append(li); }
    }
    window.bastionHidden.changed(() => { if (current) render(); });

    // ---- Übertragungen ----
    function row(label) {
        const el = document.createElement('div');
        el.className = 'transfer';
        el.innerHTML = '<span class="t-name"></span><span class="meter small"><span></span></span><span class="t-state muted"></span>';
        el.querySelector('.t-name').textContent = label;
        transfers.prepend(el);
        const bar = el.querySelector('.meter > span'), st = el.querySelector('.t-state');
        return {
            progress(done, total) { bar.style.width = `${total ? 100 * done / total : 100}%`; st.textContent = `${fmtSize(done)} / ${fmtSize(total)}`; },
            finish(text, ok = true) { bar.style.width = '100%'; bar.className = ok ? '' : 'bad'; st.textContent = text; setTimeout(() => el.remove(), ok ? 10000 : 30000); },
        };
    }
    function note(text, ok) { const r = row(text); r.finish(ok ? 'fertig' : 'Fehler', ok); }

    async function download(path, name, size) {
        if (size > 2 * 1073741824) { note('Über 2 GB geht im Browser nicht', false); return; }
        const t = row(`↓ ${name}`);
        const parts = []; let got = 0, total = size;
        try {
            await request('download', { path }, {
                onStart: r => { total = r.size; t.progress(0, total); },
                onChunk: c => { parts.push(c.slice()); got += c.length; t.progress(got, total); },
            });
            const url = URL.createObjectURL(new Blob(parts));
            const a = Object.assign(document.createElement('a'), { href: url, download: name });
            document.body.append(a); a.click(); a.remove();
            setTimeout(() => URL.revokeObjectURL(url), 60000);
            t.finish('heruntergeladen');
        } catch (e) { t.finish(e.message, false); }
    }

    async function upload(files) {
        if (!canUpload) { toast('Für das Hochladen fehlt das Recht „Dateien bearbeiten“.'); return; }
        open(true);
        try { await connect(); } catch (e) { note(e.message, false); return; }
        const dir = current || home;
        for (const file of files) {
            const exists = entries.some(e => e.name.toLowerCase() === file.name.toLowerCase());
            if (exists && !await bastionConfirm(`„${file.name}“ gibt es in ${dir} schon. Überschreiben?`)) continue;
            const t = row(`↑ ${file.name}`);
            try {
                const started = Promise.withResolvers();
                const done = request('upload', { path: dir, name: file.name, size: file.size, overwrite: exists }, { onStart: () => started.resolve() });
                const id = nextId - 1;
                await Promise.race([started.promise, done]);
                for (let off = 0; off < file.size; off += Chunk) {
                    while (ws.bufferedAmount > 8 * Chunk) await new Promise(r => setTimeout(r, 20));
                    const data = new Uint8Array(await file.slice(off, off + Chunk).arrayBuffer());
                    const buf = new Uint8Array(5 + data.length);
                    buf[0] = T.UploadChunk;
                    new DataView(buf.buffer).setUint32(1, id, true);
                    buf.set(data, 5);
                    ws.send(buf);
                    t.progress(Math.min(file.size, off + data.length), file.size);
                }
                await done;
                t.finish(`in ${dir}`);
            } catch (e) { t.finish(e.message, false); }
        }
        navigate(dir);
        toast(files.length === 1 ? `„${files[0].name}“ auf das Gerät kopiert` : `${files.length} Dateien auf das Gerät kopiert`);
    }
    function toast(text) {
        const el = document.querySelector('[data-remote-toast]');
        if (!el) return;
        el.textContent = text; el.hidden = false;
        clearTimeout(toast.t); toast.t = setTimeout(() => { el.hidden = true; }, 3500);
    }

    // ---- Bedienung ----
    function open(show) {
        panel.hidden = !show;
        window.dispatchEvent(new Event('resize'));
        if (show) connect().catch(e => note(e.message, false));
    }
    document.querySelector('[data-remote-files-toggle]')?.addEventListener('click', () => open(panel.hidden));
    $('[data-rf-close]').addEventListener('click', () => open(false));
    $('[data-rf-path-form]').addEventListener('submit', ev => { ev.preventDefault(); navigate(pathInput.value.trim()); });
    $('[data-rf-up]').addEventListener('click', () => { const p = current && parent(current); if (p) navigate(p); });
    $('[data-rf-home]').addEventListener('click', () => home && navigate(home));
    $('[data-rf-upload]')?.addEventListener('change', ev => { upload([...ev.target.files]); ev.target.value = ''; });

    // Ziehen und Ablegen auf das Bild
    const stage = document.querySelector('[data-remote-stage]'), zone = document.querySelector('[data-remote-dropzone]');
    if (canUpload && stage && zone) {
        stage.addEventListener('dragover', ev => { if ([...ev.dataTransfer.types].includes('Files')) { ev.preventDefault(); zone.hidden = false; } });
        stage.addEventListener('dragleave', ev => { if (!stage.contains(ev.relatedTarget)) zone.hidden = true; });
        stage.addEventListener('drop', ev => {
            ev.preventDefault(); zone.hidden = true;
            const files = [...ev.dataTransfer.files].filter(f => f.size > 0 || f.type);
            if (files.length) upload(files);
        });
    }
    window.bastionRemoteFiles = { canUpload, upload };
})();
