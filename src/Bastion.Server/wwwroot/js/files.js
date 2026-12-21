// Bastion RMM – Dateibrowser im Browser. Protokoll: Bastion.Shared/Contracts/RemoteChannelProtocol.cs (RemoteFilesProtocol).
(() => {
    'use strict';
    const root = document.querySelector('[data-files]');
    if (!root) return;
    const T = { Request: 0x40, UploadChunk: 0x41, Cancel: 0x42, Response: 0x50, DownloadChunk: 0x51 };
    const Chunk = 256 * 1024;
    const readOnly = root.dataset.readOnly === '1';
    const windows = root.dataset.windows === '1';
    const sep = windows ? '\\' : '/';
    const $ = s => root.querySelector(s);
    const rows = $('[data-files-rows]'), pathInput = $('[data-files-path]'), filter = $('[data-files-filter]');
    const stateEl = $('[data-files-state]'), transfers = $('[data-files-transfers]');
    const enc = new TextEncoder(), dec = new TextDecoder();
    let ws = null, open = false, closedByUser = false, nextId = 1, current = null, entries = [];
    // Versteckte und Systemdateien sind standardmäßig aus; die Wahl merkt sich der Browser.
    let showHidden = localStorage.getItem('bastion-files-hidden') === '1';
    const hiddenBtn = $('[data-files-hidden]'), hiddenNote = $('[data-files-hidden-note]');
    function applyHidden() {
        hiddenBtn.setAttribute('aria-pressed', showHidden ? 'true' : 'false');
        hiddenBtn.classList.toggle('active', showHidden);
        hiddenBtn.querySelector('[data-eye-on]').hidden = !showHidden;
        hiddenBtn.querySelector('[data-eye-off]').hidden = showHidden;
        const tip = showHidden ? 'Versteckte und Systemdateien ausblenden' : 'Versteckte und Systemdateien einblenden';
        hiddenBtn.dataset.tip = tip; hiddenBtn.setAttribute('aria-label', tip);
    }
    function setShowHidden(v) {
        showHidden = v;
        localStorage.setItem('bastion-files-hidden', v ? '1' : '0');
        applyHidden(); render();
    }
    hiddenBtn.addEventListener('click', () => setShowHidden(!showHidden));
    hiddenNote.addEventListener('click', () => setShowHidden(true));
    applyHidden();
    const pending = new Map();

    const setState = (text, kind) => { stateEl.textContent = text; stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    const fmtSize = n => n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(1)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1)} MB` : `${(n / 1073741824).toFixed(2)} GB`;
    const fmtDate = s => s ? new Date(s).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' }) : '';
    const join = (dir, name) => dir.endsWith(sep) || dir.endsWith('/') ? dir + name : dir + sep + name;
    function parent(p) {
        const trimmed = p.replace(/[\\/]+$/, '');
        const i = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
        if (i < 0) return null;
        const up = trimmed.slice(0, i + 1);
        return up.length >= (windows ? 3 : 1) ? up : (windows ? null : '/');
    }

    function sendRaw(buf) { if (open) ws.send(buf); }
    function request(op, fields = {}, handlers = {}) {
        const id = nextId++;
        const json = enc.encode(JSON.stringify({ id, op, ...fields }));
        const buf = new Uint8Array(1 + json.length);
        buf[0] = T.Request; buf.set(json, 1);
        return new Promise((resolve, reject) => {
            pending.set(id, { resolve, reject, ...handlers });
            if (!open) { pending.delete(id); reject(new Error('Nicht verbunden.')); return; }
            sendRaw(buf);
        }).finally(() => pending.delete(id));
    }

    function onMessage(ev) {
        const data = new Uint8Array(ev.data);
        if (!data.length) return;
        if (data[0] === T.Response) {
            const r = JSON.parse(dec.decode(data.subarray(1)));
            const p = pending.get(r.id);
            if (!p) return;
            if (!r.ok) { p.reject(new Error(r.error || 'Fehler')); return; }
            if (r.done === false) { p.onStart?.(r); return; }
            p.resolve(r);
        } else if (data[0] === T.DownloadChunk) {
            const id = new DataView(data.buffer, data.byteOffset + 1, 4).getUint32(0, true);
            pending.get(id)?.onChunk?.(data.subarray(5));
        }
    }

    // ---- Anzeige ----
    async function showRoots() {
        const r = await request('roots');
        const list = $('[data-files-roots]');
        list.replaceChildren(...(r.entries || []).map(e => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'menu-item';
            b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="7" width="18" height="10" rx="2"/><path d="M7 12h.01"/></svg>';
            b.append(e.name + (e.size ? ` (${fmtSize(e.size)})` : ''));
            b.addEventListener('click', () => navigate(e.name));
            return b;
        }));
        return r.entries || [];
    }

    async function navigate(path) {
        try {
            const r = await request('list', { path });
            current = r.path; entries = r.entries || [];
            pathInput.value = current;
            filter.value = '';
            render();
        } catch (e) { alertBox(e.message); pathInput.value = current ?? ''; }
    }

    function render() {
        const q = filter.value.trim().toLowerCase();
        const visible = showHidden ? entries : entries.filter(e => !e.hidden);
        const hiddenCount = entries.length - visible.length;
        hiddenNote.hidden = hiddenCount === 0;
        hiddenNote.textContent = hiddenCount === 1
            ? '1 versteckte oder Systemdatei ausgeblendet – anzeigen'
            : `${hiddenCount} versteckte oder Systemdateien ausgeblendet – anzeigen`;
        const list = q ? visible.filter(e => e.name.toLowerCase().includes(q)) : visible;
        rows.replaceChildren(...list.map(e => {
            const tr = document.createElement('tr');
            if (e.hidden) tr.classList.add('is-hidden');
            const name = document.createElement('td');
            name.className = 'files-name';
            name.innerHTML = e.dir
                ? '<svg viewBox="0 0 24 24" aria-hidden="true" class="dir"><path d="M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>'
                : '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 3h9l4 4v14H6z"/></svg>';
            name.append(e.name);
            const size = Object.assign(document.createElement('td'), { className: 'num', textContent: e.dir ? '' : fmtSize(e.size) });
            const date = Object.assign(document.createElement('td'), { textContent: fmtDate(e.modified) });
            const actions = document.createElement('td');
            actions.className = 'files-actions';
            const full = join(current, e.name);
            if (!e.dir) actions.append(action('Herunterladen', 'M12 4v12M7 11l5 5 5-5M4 20h16', () => download(full, e.name, e.size)));
            if (!readOnly) {
                actions.append(action('Umbenennen', 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', () => rename(full, e.name)));
                actions.append(action('Löschen', 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', () => remove(full, e.name, e.dir), 'danger'));
            }
            tr.append(name, size, date, actions);
            // Einfacher Klick markiert, Doppelklick öffnet den Ordner bzw. lädt die Datei herunter.
            tr.addEventListener('click', () => {
                rows.querySelectorAll('tr.selected').forEach(r => r.classList.remove('selected'));
                tr.classList.add('selected');
            });
            tr.addEventListener('dblclick', ev => {
                if (ev.target.closest('button')) return;
                window.getSelection()?.removeAllRanges();
                if (e.dir) navigate(full); else download(full, e.name, e.size);
            });
            return tr;
        }));
        $('[data-files-empty]').hidden = list.length > 0;
    }
    function action(label, path, fn, cls) {
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'icon-button' + (cls ? ' ' + cls : '');
        b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', ev => { ev.stopPropagation(); fn(); });
        return b;
    }
    function alertBox(text) {
        const el = document.createElement('div');
        el.className = 'notice error-box files-alert';
        el.textContent = text;
        $('.files-main').prepend(el);
        setTimeout(() => el.remove(), 6000);
    }

    // ---- Übertragungen ----
    function transferRow(label) {
        transfers.hidden = false;
        const row = document.createElement('div');
        row.className = 'transfer';
        row.innerHTML = '<span class="t-name"></span><span class="meter small"><span></span></span><span class="t-state muted"></span>';
        row.querySelector('.t-name').textContent = label;
        transfers.prepend(row);
        const bar = row.querySelector('.meter > span'), st = row.querySelector('.t-state');
        return {
            progress(done, total) { const p = total ? 100 * done / total : 100; bar.style.width = `${p}%`; st.textContent = `${fmtSize(done)} / ${fmtSize(total)}`; },
            finish(text, ok = true) { bar.style.width = '100%'; bar.className = ok ? '' : 'bad'; st.textContent = text; setTimeout(() => { row.remove(); transfers.hidden = !transfers.children.length; }, ok ? 8000 : 20000); },
        };
    }

    async function download(path, name, size) {
        if (size > 2 * 1073741824) { alertBox('Dateien über 2 GB lassen sich im Browser nicht herunterladen.'); return; }
        const t = transferRow(`↓ ${name}`);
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
            t.finish('fertig');
        } catch (e) { t.finish(e.message, false); }
    }

    async function upload(files, dir = current) {
        if (readOnly || !dir) return;
        for (const file of files) {
            const exists = entries.some(e => e.name.toLowerCase() === file.name.toLowerCase()) && dir === current;
            if (exists && !confirm(`„${file.name}“ gibt es schon. Überschreiben?`)) continue;
            const t = transferRow(`↑ ${file.name}`);
            let id = 0;
            try {
                const done = request('upload', { path: dir, name: file.name, size: file.size, overwrite: exists }, {
                    onStart: () => started.resolve(),
                });
                id = nextId - 1;
                const started = Promise.withResolvers();
                // Antwort auf den Start oder Fehler abwarten, bevor Daten fließen.
                await Promise.race([started.promise, done]);
                for (let off = 0; off < file.size; off += Chunk) {
                    while (ws.bufferedAmount > 8 * Chunk) await new Promise(r => setTimeout(r, 20));
                    const data = new Uint8Array(await file.slice(off, off + Chunk).arrayBuffer());
                    const buf = new Uint8Array(5 + data.length);
                    buf[0] = T.UploadChunk;
                    new DataView(buf.buffer).setUint32(1, id, true);
                    buf.set(data, 5);
                    sendRaw(buf);
                    t.progress(Math.min(file.size, off + data.length), file.size);
                }
                await done;
                t.finish('fertig');
            } catch (e) { t.finish(e.message, false); }
        }
        if (dir === current) navigate(current);
    }

    async function rename(path, name) {
        const next = prompt('Neuer Name', name);
        if (!next || next === name) return;
        try { await request('rename', { path, name: next }); navigate(current); } catch (e) { alertBox(e.message); }
    }
    async function remove(path, name, dir) {
        if (!confirm(dir ? `Ordner „${name}“ mit allem Inhalt löschen?` : `„${name}“ löschen?`)) return;
        try { await request('delete', { path }); navigate(current); } catch (e) { alertBox(e.message); }
    }

    // ---- Bedienung ----
    $('[data-files-path-form]').addEventListener('submit', ev => { ev.preventDefault(); navigate(pathInput.value.trim()); });
    $('[data-files-up]').addEventListener('click', () => { const p = current && parent(current); if (p) navigate(p); });
    $('[data-files-refresh]').addEventListener('click', () => current && navigate(current));
    filter.addEventListener('input', render);
    $('[data-files-mkdir]')?.addEventListener('click', async () => {
        const name = prompt('Name des neuen Ordners');
        if (!name) return;
        try { await request('mkdir', { path: current, name }); navigate(current); } catch (e) { alertBox(e.message); }
    });
    $('[data-files-upload]')?.addEventListener('change', ev => { upload([...ev.target.files]); ev.target.value = ''; });
    // Ziehen und Ablegen aus dem Explorer bzw. Finder
    const drop = $('[data-files-drop]'), zone = $('[data-files-dropzone]');
    if (!readOnly) {
        drop.addEventListener('dragover', ev => { if ([...ev.dataTransfer.types].includes('Files')) { ev.preventDefault(); zone.hidden = false; } });
        drop.addEventListener('dragleave', ev => { if (!drop.contains(ev.relatedTarget)) zone.hidden = true; });
        drop.addEventListener('drop', ev => {
            ev.preventDefault(); zone.hidden = true;
            const files = [...ev.dataTransfer.files].filter(f => f.size > 0 || f.type);
            if (files.length) upload(files);
        });
        // Strg+V mit kopierten Dateien
        document.addEventListener('paste', ev => {
            if (ev.target.closest?.('input, textarea')) return;
            const files = [...(ev.clipboardData?.files || [])];
            if (files.length) { ev.preventDefault(); upload(files); }
        });
    }
    $('[data-files-close]').addEventListener('click', () => {
        closedByUser = true; ws?.close(1000);
        if (window.opener && !window.opener.closed) window.close(); else history.back();
    });
    window.addEventListener('beforeunload', () => { closedByUser = true; ws?.close(1000); });

    // ---- Verbindung ----
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
    ws.binaryType = 'arraybuffer';
    ws.onmessage = onMessage;
    ws.onopen = async () => {
        open = true;
        try {
            const roots = await showRoots();
            setState('Verbunden', 'online');
            if (roots.length) navigate(roots[0].name);
        } catch (e) { setState('Fehler', ''); alertBox(e.message); }
    };
    ws.onclose = ev => {
        open = false;
        setState('Getrennt', '');
        for (const p of pending.values()) p.reject(new Error('Verbindung beendet.'));
        if (!closedByUser) alertBox(`Verbindung beendet${ev.reason ? ': ' + ev.reason : ''}. Über die Geräteseite neu öffnen.`);
    };
})();
