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
    // Suche, Aufräumen und die schnelle Analyse kennt der Agent ab 0.66.0.
    const storage = root.dataset.storage === '1';
    const $ = s => root.querySelector(s);
    const rows = $('[data-files-rows]'), pathInput = $('[data-files-path]'), filter = $('[data-files-filter]');
    const stateEl = $('[data-files-state]'), transfers = $('[data-files-transfers]');
    const enc = new TextEncoder(), dec = new TextDecoder();
    let ws = null, open = false, closedByUser = false, nextId = 1, current = null, entries = [];
    // Auswahl (Namen im aktuellen Ordner), zuletzt angeklickt für Umschalt+Klick, interne Zwischenablage.
    let selected = new Set(), anchor = null, visibleList = [];
    let clip = null; // { mode: 'copy' | 'cut', paths: [] }
    // Versteckte und Systemdateien zeigt das Auge, siehe hidden-files.js.
    const hiddenFiles = window.bastionHidden, hiddenNote = $('[data-files-hidden-note]');
    hiddenNote.addEventListener('click', () => hiddenFiles.set(true));
    hiddenFiles.changed(() => { render(); if (usageShown) usageDraw(usageShown); showHits(); if (picker.open) pickerDraw(); });
    const pending = new Map();

    const setState = (text, kind) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    const Units = [['TB', 2 ** 40, 2], ['GB', 2 ** 30, 2], ['MB', 2 ** 20, 1], ['KB', 1024, 1]];
    function fmtSize(n) {
        const unit = Units.find(u => n >= u[1]);
        return unit ? `${(n / unit[1]).toLocaleString(bastionLang.numbers, { minimumFractionDigits: unit[2], maximumFractionDigits: unit[2] })} ${unit[0]}` : `${n} B`;
    }
    const fmtDate = s => s ? new Date(s).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '';
    const join = (dir, name) => dir.endsWith(sep) || dir.endsWith('/') ? dir + name : dir + sep + name;
    const baseName = p => p.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || p;
    function parent(p) {
        const trimmed = p.replace(/[\\/]+$/, '');
        const i = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
        if (i < 0) return null;
        const up = trimmed.slice(0, i + 1);
        return up.length >= (windows ? 3 : 1) ? up : (windows ? null : '/');
    }
    const Icons = {
        drive: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="7" width="18" height="10" rx="2"/><path d="M7 12h.01"/></svg>',
        dir: '<svg viewBox="0 0 24 24" aria-hidden="true" class="dir"><path d="M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>',
        file: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 3h9l4 4v14H6z"/></svg>',
    };

    function sendRaw(buf) { if (open) ws.send(buf); }
    // handlers.signal bricht ab: Der Agent hört auf und antwortet dann nicht mehr.
    const aborted = e => e.name === 'AbortError';
    function request(op, fields = {}, handlers = {}) {
        const id = nextId++;
        const json = enc.encode(JSON.stringify({ id, op, ...fields }));
        const buf = new Uint8Array(1 + json.length);
        buf[0] = T.Request; buf.set(json, 1);
        return new Promise((resolve, reject) => {
            pending.set(id, { resolve, reject, ...handlers });
            if (!open) { pending.delete(id); reject(new Error('Nicht verbunden.')); return; }
            sendRaw(buf);
            handlers.signal?.addEventListener('abort', () => {
                if (!pending.delete(id)) return;
                const stop = new Uint8Array(5);
                stop[0] = T.Cancel;
                new DataView(stop.buffer).setUint32(1, id, true);
                sendRaw(stop);
                reject(new DOMException('Abgebrochen.', 'AbortError'));
            });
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

    // ---- Anzeige ----
    let drives = [], walk = 0;
    const driveUsed = d => d.totalBytes - d.freeBytes;
    async function loadRoots() {
        const r = await request('roots');
        // Ältere Agents nennen nur Name und Größe.
        drives = r.drives || (r.entries || []).map(e => ({ name: e.name, totalBytes: e.size }));
        const item = (label, icon, path) => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'menu-item'; b.dataset.path = path ?? '';
            b.innerHTML = icon;
            b.append(label);
            b.addEventListener('click', () => navigate(path));
            return b;
        };
        $('[data-files-roots]').replaceChildren(
            item('Laufwerke', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z"/></svg>', null),
            ...drives.map(d => item(d.name + (d.totalBytes ? ` (${fmtSize(d.totalBytes)})` : ''), Icons.drive, d.name)));
    }
    // Markiert links das Laufwerk, in dem man gerade ist. Unter Linux passt der längste Einhängepunkt.
    function markRoot() {
        const norm = p => windows ? p.toLowerCase() : p;
        const inside = d => norm(current).startsWith(norm(d.endsWith(sep) ? d : d + sep)) || norm(current) === norm(d);
        const at = current === null ? '' : drives.map(d => d.name).filter(inside).sort((a, b) => b.length - a.length)[0];
        for (const b of $('[data-files-roots]').children) b.classList.toggle('active', b.dataset.path === at);
    }

    // Anfang des Dateibrowsers: alle Laufwerke als Karten. Dort gibt es keinen Ordner, current ist null.
    async function showDrives() {
        const step = ++walk;
        try { await loadRoots(); } catch (e) { alertBox(e.message); return; }
        if (step !== walk) return;
        current = null; entries = []; visibleList = []; selected = new Set(); anchor = null;
        pathInput.value = ''; filter.value = '';
        rows.replaceChildren(); hiddenNote.hidden = true;
        $('[data-files-drives]').replaceChildren(...drives.map(driveCard));
        showPlace(); updateSelection();
    }
    function showPlace() {
        root.classList.toggle('at-drives', current === null);
        markRoot();
    }
    function driveCard(d) {
        const card = document.createElement('div');
        card.className = 'drive-card';
        card.innerHTML = `<button type="button" class="drive-open"><span class="drive-title">${Icons.drive}<strong></strong><span class="muted"></span></span></button>`;
        const open = card.querySelector('.drive-open');
        open.querySelector('strong').textContent = d.name;
        open.querySelector('.muted').textContent = d.label || '';
        open.addEventListener('click', () => navigate(d.name));
        const line = (cls, ...parts) => { const el = document.createElement('span'); el.className = cls; el.append(...parts); return el; };
        const badge = (text, cls) => Object.assign(document.createElement('span'), { className: 'badge ' + cls, textContent: text });
        if (d.freeBytes !== undefined && d.totalBytes > 0) {
            const pct = 100 * driveUsed(d) / d.totalBytes;
            const meter = line('meter', document.createElement('span'));
            meter.firstChild.className = pct >= 90 ? 'bad' : pct >= 80 ? 'warn' : '';
            meter.firstChild.style.width = `${pct}%`;
            open.append(meter, line('drive-line', `${fmtSize(driveUsed(d))} von ${fmtSize(d.totalBytes)} belegt`, line('muted', `${Math.round(pct)} %`)),
                line('drive-line', line('muted', `${fmtSize(d.freeBytes)} frei`)));
        } else open.append(line('drive-line', line('muted', d.totalBytes ? fmtSize(d.totalBytes) : '')));
        const foot = line('drive-foot');
        if (d.format) foot.append(line('badge mono', d.format));
        if (d.isSystem) foot.append(badge('System', 'info'));
        if (d.kind === 'removable') foot.append(badge('Wechseldatenträger', 'dark'));
        if (d.kind === 'network') foot.append(badge('Netzlaufwerk', 'dark'));
        if (d.kind === 'unreachable') foot.append(badge('Nicht erreichbar', 'warn'));
        const analyse = Object.assign(document.createElement('button'), { type: 'button', className: 'button secondary small', textContent: 'Speicheranalyse' });
        analyse.addEventListener('click', () => analyze(d.name));
        foot.append(analyse);
        card.append(foot);
        return card;
    }

    /** @param path Ordner, null = Übersicht der Laufwerke. */
    async function navigate(path, keep) {
        if (path === null) return showDrives();
        const step = ++walk;
        try {
            const r = await request('list', { path });
            if (step !== walk) return;
            const same = r.path === current;
            current = r.path; entries = r.entries || [];
            pathInput.value = current;
            if (!same) { filter.value = ''; cf.clear(); selected = new Set(); anchor = null; }
            if (keep) selected = new Set(keep);
            selected = new Set([...selected].filter(n => entries.some(e => e.name === n)));
            render(); showPlace();
        } catch (e) { alertBox(e.message); pathInput.value = current ?? ''; }
    }
    const up = () => { if (current !== null) navigate(parent(current)); };
    // Zeigt einen Fund an seinem Platz: Ordner öffnen, bei Dateien den Ordner darum herum.
    async function reveal(e) {
        if (e.dir) return navigate(e.path);
        if (e.hidden) hiddenFiles.set(true);
        await navigate(parent(e.path), [e.name]);
        rows.querySelector('.selected')?.scrollIntoView({ block: 'center' });
    }
    const refresh = keep => navigate(current, keep);

    function matches() {
        const q = filter.value.trim().toLowerCase();
        return hiddenFiles.filter(entries).filter(e => (!q || e.name.toLowerCase().includes(q)));
    }
    // Der Filter gilt für den Ordner, den man gerade sieht, und steht deshalb nicht in der Adresse.
    const cf = window.bastionFilter.attach(rows.closest('table'), { items: matches, row: fileRow, change: () => render(), url: false });
    function fileRow(e) {
        const tr = document.createElement('tr');
        tr.dataset.name = e.name;
        if (e.hidden) tr.classList.add('is-hidden');
        const check = document.createElement('td');
        check.className = 'files-check';
        const box = Object.assign(document.createElement('input'), { type: 'checkbox' });
        box.setAttribute('aria-label', `${e.name} auswählen`);
        box.addEventListener('click', ev => {
            ev.stopPropagation();
            if (ev.shiftKey && anchor) selectRange(e.name, true); else toggle(e.name, box.checked);
            anchor = e.name;
        });
        check.append(box);
        const name = document.createElement('td');
        name.className = 'files-name';
        name.innerHTML = e.dir ? Icons.dir : Icons.file;
        name.append(e.name);
        const size = Object.assign(document.createElement('td'), { className: 'num', textContent: e.dir ? '' : fmtSize(e.size) });
        const date = Object.assign(document.createElement('td'), { textContent: fmtDate(e.modified) });
        const actions = document.createElement('td');
        actions.className = 'files-actions';
        const full = join(current, e.name);
        if (!e.dir) actions.append(action('Herunterladen', Down, () => download(full, e.name, e.size)));
        else actions.append(action('Speicheranalyse', Pie, () => analyze(full)));
        if (!readOnly) {
            actions.append(action('Umbenennen', 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', () => rename(full, e.name)));
            actions.append(action('Löschen', Bin, () => remove([e]), 'danger'));
        }
        tr.append(check, name, size, date, actions);
        // Wie im Explorer: Strg+Klick markiert einzelne dazu, Umschalt+Klick einen Bereich. Ein einfacher Klick markiert nichts,
        // er merkt sich nur den Anfang für den Bereich. Doppelklick öffnet.
        tr.addEventListener('mousedown', ev => { if ((ev.ctrlKey || ev.metaKey || ev.shiftKey) && !ev.target.closest('button, input')) ev.preventDefault(); });
        tr.addEventListener('click', ev => {
            if (ev.button !== 0 || ev.target.closest('button, input')) return;
            const mod = ev.ctrlKey || ev.metaKey;
            if (ev.shiftKey) {
                if (!visibleList.some(x => x.name === anchor)) anchor = e.name;
                selectRange(e.name, mod);
                return; // Der Anfang bleibt, damit sich der Bereich mit dem nächsten Klick ändern lässt.
            }
            if (mod) toggle(e.name, !selected.has(e.name));
            anchor = e.name;
        });
        tr.addEventListener('dblclick', ev => {
            if (ev.target.closest('button, input') || ev.ctrlKey || ev.metaKey || ev.shiftKey) return;
            window.getSelection()?.removeAllRanges();
            openEntry(e);
        });
        // Rechtsklick auf eine markierte Zeile gilt für die ganze Auswahl, sonst nur für diese Zeile (ohne sie zu markieren).
        tr.addEventListener('contextmenu', ev => {
            ev.preventDefault();
            showContext(ev.clientX, ev.clientY, selected.has(e.name) ? selectedEntries() : [e]);
        });
        return tr;
    }
    function render() {
        const visible = hiddenFiles.filter(entries);
        const hiddenCount = entries.length - visible.length;
        hiddenNote.hidden = hiddenCount === 0;
        hiddenNote.textContent = hiddenCount === 1
            ? '1 versteckte oder Systemdatei ausgeblendet – anzeigen'
            : `${hiddenCount} versteckte oder Systemdateien ausgeblendet – anzeigen`;
        visibleList = cf.apply(matches());
        rows.replaceChildren(...visibleList.map(fileRow));
        $('[data-files-empty]').hidden = visibleList.length > 0;
        updateSelection();
    }
    const Pie = 'M12 3a9 9 0 1 0 9 9h-9zM15 3.5A9 9 0 0 1 20.5 9H15z', Down = 'M12 4v12M7 11l5 5 5-5M4 20h16', Bin = 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13';
    function action(label, path, fn, cls) {
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'icon-button' + (cls ? ' ' + cls : '');
        b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', ev => { ev.stopPropagation(); fn(); });
        return b;
    }
    function alertBox(text, ok) {
        root.querySelectorAll('.files-alert').forEach(el => el.remove());
        const el = document.createElement('div');
        el.className = 'notice files-alert ' + (ok ? 'ok-box' : 'error-box');
        el.textContent = text;
        const dialog = root.querySelector('dialog.files-tool[open] .modal-head');
        if (dialog) dialog.after(el); else $('.files-main').prepend(el);
        setTimeout(() => el.remove(), ok ? 3500 : 6000);
    }

    // ---- Auswahl ----
    const selectedEntries = () => entries.filter(e => selected.has(e.name));
    // Einträge aus Suche und Analyse bringen ihren Pfad mit.
    const fullPath = e => e.path ?? join(current, e.name);
    const pathsOf = list => list.map(fullPath);
    function toggle(name, on) {
        if (on) selected.add(name); else selected.delete(name);
        updateSelection();
    }
    function selectRange(to, add) {
        const names = visibleList.map(e => e.name);
        const a = names.indexOf(anchor), b = names.indexOf(to);
        if (a < 0 || b < 0) return;
        if (!add) selected = new Set();
        for (let i = Math.min(a, b); i <= Math.max(a, b); i++) selected.add(names[i]);
        updateSelection();
    }
    function updateSelection() {
        for (const tr of rows.children) {
            const on = selected.has(tr.dataset.name);
            tr.classList.toggle('selected', on);
            const box = tr.querySelector('.files-check input');
            if (box) box.checked = on;
        }
        const all = $('[data-files-all]');
        const visibleSelected = visibleList.filter(e => selected.has(e.name)).length;
        all.checked = visibleList.length > 0 && visibleSelected === visibleList.length;
        all.indeterminate = visibleSelected > 0 && visibleSelected < visibleList.length;
        // Die Leiste bleibt stehen, damit die Liste beim Markieren nicht springt.
        const bar = $('[data-files-selbar]');
        bar.classList.toggle('empty', selected.size === 0);
        bar.querySelectorAll('[data-sel]').forEach(b => { b.disabled = selected.size === 0; });
        $('[data-sel-count]').textContent = selected.size === 0 ? 'Nichts ausgewählt' : `${selected.size} ausgewählt`;
    }
    $('[data-files-all]').addEventListener('change', ev => {
        selected = ev.target.checked ? new Set(visibleList.map(e => e.name)) : new Set();
        updateSelection();
    });

    // ---- Interne Zwischenablage (Kopieren/Ausschneiden/Einfügen auf dem Gerät) ----
    const describe = list => list.length === 1 ? `„${list[0].name ?? baseName(list[0])}“` : `${list.length} Einträge`;
    function setClip(mode, list) {
        if (readOnly || !list.length) return;
        clip = { mode, paths: pathsOf(list) };
        updateClip();
        alertBox(`${describe(list)} ${mode === 'cut' ? 'ausgeschnitten' : 'kopiert'}. Im Zielordner mit Strg+V oder „Hier einfügen“ ablegen.`, true);
    }
    function updateClip() {
        const bar = $('[data-files-clipbar]');
        bar.hidden = !clip;
        if (clip) $('[data-clip-text]').textContent = `${describe(clip.paths)} ${clip.mode === 'cut' ? 'ausgeschnitten' : 'kopiert'}`;
    }
    async function paste(target = current) {
        if (!clip || readOnly || !target) return;
        const move = clip.mode === 'cut';
        const ok = await transfer(move ? 'move' : 'copy', clip.paths, target);
        if (ok && move) { clip = null; updateClip(); }
    }
    $('[data-clip-paste]').addEventListener('click', () => paste());
    $('[data-clip-clear]').addEventListener('click', () => { clip = null; updateClip(); });

    // ---- Aktionen ----
    function openEntry(e) {
        if (e.dir) navigate(fullPath(e)); else download(fullPath(e), e.name, e.size);
    }
    async function transfer(op, paths, target) {
        const label = op === 'move' ? 'Verschiebe' : 'Kopiere';
        const t = transferRow(`${label} ${describe(paths)} → ${target}`, true);
        try {
            await request(op, { paths, target });
            t.finish('fertig');
            refresh();
            return true;
        } catch (e) { t.finish(e.message, false); refresh(); return false; }
    }
    async function zip(list) {
        if (readOnly || !list.length) return;
        const suggestion = list.length === 1 ? `${list[0].dir ? list[0].name : (list[0].name.replace(/\.[^.]+$/, '') || list[0].name)}.zip` : `${baseName(current) || 'Archiv'}.zip`;
        const name = await bastionPrompt('Name der ZIP-Datei', suggestion);
        if (!name) return;
        const t = transferRow(`Packe ${name}`, true);
        try {
            const r = await request('zip', { paths: pathsOf(list), target: current, name });
            t.finish(r.size > 0 ? `fertig, ${r.size} Dateien übersprungen (nicht lesbar)` : 'fertig');
            refresh([baseName(r.path)]);
        } catch (e) { t.finish(e.message, false); }
    }
    async function downloadSelection(list) {
        if (!list.length) return;
        if (list.length === 1 && !list[0].dir) { download(fullPath(list[0]), list[0].name, list[0].size); return; }
        const name = list.length === 1 ? `${list[0].name}.zip` : `${baseName(current) || 'Auswahl'}.zip`;
        const t = transferRow(`↓ ${name}`);
        const parts = []; let got = 0;
        try {
            const r = await request('downloadzip', { paths: pathsOf(list) }, {
                onStart: () => t.progress(0, -1),
                onChunk: c => { parts.push(c.slice()); got += c.length; t.progress(got, -1); },
            });
            save(parts, name);
            t.finish(r.error ? `fertig (${bastionSay(r.error)})` : `fertig, ${fmtSize(got)}`);
        } catch (e) { t.finish(e.message, false); }
    }
    function save(parts, name) {
        const url = URL.createObjectURL(new Blob(parts));
        const a = Object.assign(document.createElement('a'), { href: url, download: name });
        document.body.append(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 60000);
    }
    async function copyPaths(list) {
        const text = (list.length ? pathsOf(list) : [current]).join('\n');
        try { await navigator.clipboard.writeText(text); alertBox(list.length > 1 ? 'Pfade kopiert' : 'Pfad kopiert', true); }
        catch { await bastionPrompt('Pfad kopieren', text, { readOnly: true }); }
    }

    // ---- Übertragungen ----
    let running = 0;
    function transferRow(label, busy) {
        running++;
        transfers.hidden = false;
        const row = document.createElement('div');
        row.className = 'transfer';
        row.innerHTML = '<span class="t-name"></span><span class="meter small"><span></span></span><span class="t-state muted"></span>';
        row.querySelector('.t-name').textContent = label;
        transfers.prepend(row);
        const bar = row.querySelector('.meter > span'), st = row.querySelector('.t-state');
        if (busy) { bar.style.width = '35%'; bar.classList.add('busy'); st.textContent = 'läuft …'; }
        return {
            progress(done, total) {
                if (total > 0) { bar.style.width = `${100 * done / total}%`; st.textContent = `${fmtSize(done)} / ${fmtSize(total)}`; }
                else { bar.style.width = '35%'; bar.classList.add('busy'); st.textContent = `${fmtSize(done)} …`; }
            },
            finish(text, ok = true) {
                running--;
                bar.className = ok ? '' : 'bad'; bar.style.width = '100%'; st.textContent = text;
                setTimeout(() => { row.remove(); transfers.hidden = !transfers.children.length; }, ok ? 8000 : 20000);
            },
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
            save(parts, name);
            t.finish('fertig');
        } catch (e) { t.finish(e.message, false); }
    }

    async function upload(files, dir = current) {
        if (readOnly || !dir) return;
        for (const file of files) {
            const exists = entries.some(e => e.name.toLowerCase() === file.name.toLowerCase()) && dir === current;
            if (exists && !await bastionConfirm(`„${file.name}“ gibt es schon. Überschreiben?`)) continue;
            const t = transferRow(`↑ ${file.name}`);
            try {
                const started = Promise.withResolvers();
                const done = request('upload', { path: dir, name: file.name, size: file.size, overwrite: exists }, {
                    onStart: () => started.resolve(),
                });
                const id = nextId - 1;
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
        if (dir === current) refresh();
    }

    async function rename(path, name) {
        const next = await bastionPrompt('Neuer Name', name);
        if (!next || next === name) return;
        try { await request('rename', { path, name: next }); refresh([next]); } catch (e) { alertBox(e.message); }
    }
    async function remove(list) {
        if (readOnly || !list.length) return [];
        const text = list.length === 1
            ? (list[0].dir ? `Ordner „${list[0].name}“ mit allem Inhalt löschen?` : `„${list[0].name}“ löschen?`)
            : `${list.length} Einträge löschen${list.some(e => e.dir) ? ' (Ordner mit allem Inhalt)' : ''}?`;
        if (!await bastionConfirm(text)) return [];
        const errors = [], done = [];
        for (const e of list) {
            try { await request('delete', { path: fullPath(e) }); done.push(e); } catch (err) { errors.push(`${e.name}: ${err.message}`); }
        }
        if (errors.length) alertBox(errors.join(' · '));
        refresh();
        return done;
    }

    // ---- Zielordner wählen (Kopieren nach / Verschieben nach) ----
    const picker = $('[data-files-picker]');
    let pickerPath = null, pickerDirs = [];
    async function pickerShow(path) {
        try {
            const r = path ? await request('list', { path }) : await request('roots');
            pickerPath = path ? r.path : null;
            picker.querySelector('[data-picker-path]').value = pickerPath ?? '';
            pickerDirs = (r.entries || []).filter(e => e.dir);
            pickerDraw();
        } catch (e) { alertBox(e.message); }
    }
    function pickerDraw() {
        const list = picker.querySelector('[data-picker-list]'), path = pickerPath, dirs = hiddenFiles.filter(pickerDirs), away = pickerDirs.length - dirs.length;
        list.replaceChildren(...dirs.map(e => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'menu-item';
            if (e.hidden) b.classList.add('is-hidden');
            b.innerHTML = Icons.dir;
            b.append(e.name);
            b.addEventListener('click', () => pickerShow(path ? join(pickerPath, e.name) : e.name));
            return b;
        }));
        if (!dirs.length) list.replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Keine Unterordner.' }));
        const note = hiddenFiles.note(away, 'versteckter Ordner', 'versteckte Ordner');
        if (note) list.append(note);
    }
    function pick(op, list) {
        if (readOnly || !list.length) return;
        const paths = pathsOf(list);
        picker.querySelector('[data-picker-title]').textContent = `${describe(list)} ${op === 'move' ? 'verschieben' : 'kopieren'} nach …`;
        const ok = picker.querySelector('[data-picker-ok]');
        ok.textContent = op === 'move' ? 'Hierher verschieben' : 'Hierher kopieren';
        ok.onclick = async () => {
            const target = picker.querySelector('[data-picker-path]').value.trim();
            if (!target) return;
            picker.close();
            await transfer(op, paths, target);
        };
        picker.showModal();
        pickerShow(current);
    }
    picker.querySelector('[data-picker-up]').addEventListener('click', () => pickerShow(pickerPath && parent(pickerPath)));
    picker.querySelector('[data-picker-path]').addEventListener('keydown', ev => {
        if (ev.key === 'Enter') { ev.preventDefault(); pickerShow(ev.target.value.trim()); }
    });

    // ---- Werkzeuge in Dialogen: Speicheranalyse, Suche, Aufräumen ----
    const count = n => n.toLocaleString(bastionLang.numbers);
    const plural = (n, one, many) => `${count(n)} ${n === 1 ? one : many}`;
    const usage = $('[data-files-usage]'), search = $('[data-files-search]'), cleanup = $('[data-files-cleanup]');
    // Übertragungen laufen sonst unsichtbar hinter dem Dialog.
    const transfersHome = transfers.nextSibling;
    for (const d of [usage, search, cleanup]) d?.addEventListener('close', () => root.insertBefore(transfers, transfersHome));
    function openTool(d) {
        if (d.open) return;
        d.showModal();
        d.querySelector('.modal-body').append(transfers);
    }
    function busyState(el, text) {
        const meter = document.createElement('span');
        meter.className = 'meter small';
        meter.innerHTML = '<span class="busy" style="width:35%"></span>';
        el.replaceChildren(meter, text);
    }
    function foundActions(e, dialog, gone) {
        const box = document.createElement('span');
        box.className = 'files-actions';
        box.append(action(e.dir ? 'Ordner öffnen' : 'Ordner der Datei öffnen', 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', () => { dialog.close(); reveal(e); }));
        if (!e.mount) box.append(action(e.dir ? 'Als ZIP herunterladen' : 'Herunterladen', Down, () => downloadSelection([e])));
        if (!readOnly && !e.mount) box.append(action('Löschen', Bin, async () => { if ((await remove([e])).length) gone(); }, 'danger'));
        return box;
    }

    // ---- Speicheranalyse ----
    let usagePath = null, usageStop = null;
    const usagePart = name => usage.querySelector(`[data-usage-${name}]`);
    async function analyze(path, refresh) {
        usageStop?.abort();
        const stop = usageStop = new AbortController();
        usagePath = path;
        openTool(usage);
        const list = usagePart('list'), state = usagePart('state');
        usagePart('path').textContent = path;
        usagePart('up').disabled = !parent(path);
        usagePart('again').hidden = true; usagePart('stop').hidden = false;
        busyState(state, 'Wird berechnet …');
        list.replaceChildren();
        const finish = () => { usagePart('again').hidden = false; usagePart('stop').hidden = true; };
        try {
            const r = await request('usage', { path, refresh: !!refresh }, {
                signal: stop.signal,
                onStart: p => busyState(state, `Bisher ${fmtSize(p.size || 0)} in ${plural(p.scan.files, 'Datei', 'Dateien')} · ${p.scan.current || ''}`),
            });
            if (usageStop !== stop) return;
            finish();
            showUsage(r);
        } catch (e) {
            if (usageStop !== stop) return;
            finish();
            state.textContent = e.message;
        }
    }
    let usageShown = null;
    function showUsage(r) { usageShown = r; usageDraw(r); usagePart('list').scrollTop = 0; }
    function usageDraw(r) {
        const total = r.size || 0, scan = r.scan;
        usagePath = r.path;
        usagePart('path').textContent = r.path;
        const text = [fmtSize(total)];
        if (scan) text.push(`${plural(scan.files, 'Datei', 'Dateien')}, ${plural(scan.folders, 'Ordner', 'Ordner')}`, `Stand ${new Date(scan.at).toLocaleTimeString(bastionLang.dates, { timeStyle: 'short' })}`);
        if (scan?.unreadable) text.push(`${plural(scan.unreadable, 'Ordner war', 'Ordner waren')} nicht lesbar`);
        if (r.error) text.push(bastionSay(r.error));
        usagePart('state').textContent = text.join(' · ');
        // Versteckte zählen in der Summe mit; ausgeblendet stehen sie zusammen in einer Zeile.
        const all = r.entries || [], shown = hiddenFiles.filter(all), away = all.filter(e => e.hidden && !e.mount);
        const awaySize = hiddenFiles.shown() ? 0 : away.reduce((s, e) => s + e.size, 0);
        const max = Math.max(1, ...shown.map(e => e.size), awaySize, scan?.moreSize || 0);
        const row = (e, name) => {
            const el = document.createElement('div');
            el.className = 'usage-row' + (e.dir && !e.mount ? ' dir' : '') + (e.hidden ? ' is-hidden' : '');
            el.innerHTML = `<span class="u-name">${e.dir ? Icons.dir : Icons.file}<span></span></span><span class="u-bar"><span></span></span><span class="u-size"></span><span class="u-pct"></span>`;
            el.querySelector('.u-name span').textContent = name ?? e.name;
            el.querySelector('.u-bar span').style.width = `${100 * e.size / max}%`;
            el.querySelector('.u-size').textContent = e.mount ? 'eigenes Laufwerk' : fmtSize(e.size);
            el.querySelector('.u-pct').textContent = total && !e.mount ? `${(100 * e.size / total).toFixed(1).replace('.', bastionLang.comma)} %` : '';
            return el;
        };
        const list = shown.map(e => {
            const found = { ...e, path: join(r.path, e.name) };
            const el = row(e);
            if (e.dir && !e.mount) {
                el.tabIndex = 0;
                el.addEventListener('click', ev => { if (!ev.target.closest('button')) analyze(found.path); });
                el.addEventListener('keydown', ev => { if (ev.key === 'Enter' && ev.target === el) analyze(found.path); });
            }
            // Ab 0.66.0 zieht der Agent Gelöschtes aus dem Ergebnis ab, die Zahlen kommen also sofort.
            el.append(foundActions(found, usage, () => analyze(r.path)));
            return el;
        });
        if (away.length && !hiddenFiles.shown()) {
            const el = row({ size: awaySize, hidden: true }, plural(away.length, 'versteckter Eintrag, zum Einblenden anklicken', 'versteckte Einträge, zum Einblenden anklicken'));
            el.classList.add('dir'); el.tabIndex = 0;
            el.addEventListener('click', () => hiddenFiles.set(true));
            el.addEventListener('keydown', ev => { if (ev.key === 'Enter') hiddenFiles.set(true); });
            list.push(el);
        }
        if (scan?.more) list.push(row({ size: scan.moreSize }, plural(scan.more, 'weiterer Eintrag', 'weitere Einträge')));
        if (!list.length) list.push(Object.assign(document.createElement('p'), { className: 'files-empty', textContent: 'Ordner ist leer.' }));
        usagePart('list').replaceChildren(...list);
    }
    usage.addEventListener('close', () => { usageStop?.abort(); });
    usagePart('up').addEventListener('click', () => { const p = usagePath && parent(usagePath); if (p) analyze(p); });
    usagePart('again').addEventListener('click', () => analyze(usagePath, true));
    usagePart('stop').addEventListener('click', () => usageStop?.abort());
    $('[data-files-analyze]').addEventListener('click', () => { if (current !== null) analyze(current); });

    // ---- Suche ----
    const Types = [
        ['Alles'],
        ['Nur Dateien', { folders: false }],
        ['Nur Ordner', { folders: true }],
        ['Videos', 'mp4 mkv avi mov wmv m4v mpg mpeg ts m2ts mts flv webm vob 3gp'],
        ['Bilder', 'jpg jpeg png gif bmp tif tiff webp heic heif svg psd raw cr2 cr3 nef arw dng ico'],
        ['Musik', 'mp3 wav flac m4a aac ogg opus wma aif aiff'],
        ['Dokumente', 'pdf doc docx docm dot dotx rtf odt txt md xls xlsx xlsm xlsb ods csv ppt pptx pptm odp pages numbers key'],
        ['Archive und Abbilder', 'zip rar 7z tar gz tgz bz2 xz zst cab iso img vhd vhdx vmdk qcow2 bak'],
        ['E-Mail', 'pst ost msg eml mbox'],
        ['Programme und Skripte', 'exe msi msix appx bat cmd ps1 vbs sh dll sys dmg pkg deb rpm appimage jar'],
        ['Eigene Endungen …', null],
    ];
    const find = name => search.querySelector(`[data-search-${name}]`);
    find('type').append(...Types.map(([label], i) => new Option(label, i)));
    let hits = [], searchStop = null, sort = null;
    const ownType = () => Types[find('type').value][1] === null;
    find('type').addEventListener('change', () => {
        find('ext-wrap').hidden = !ownType();
        if (ownType()) find('ext').focus();
    });
    function searchQuery() {
        const type = Types[find('type').value][1];
        const q = typeof type === 'object' ? { ...type } : {};
        const extensions = type === null ? find('ext').value.split(/[\s,;]+/).map(x => x.replace(/^\*?\./, '')).filter(Boolean) : typeof type === 'string' ? type.split(' ') : [];
        if (extensions.length) q.extensions = extensions;
        if (find('text').value.trim()) q.text = find('text').value.trim();
        const unit = +find('unit').value;
        if (find('min').value) q.minSize = Math.round(find('min').valueAsNumber * unit);
        if (find('max').value) q.maxSize = Math.round(find('max').valueAsNumber * unit);
        // Ganze Tage in der Zeit des Technikers, der letzte zählt mit.
        const day = (input, add) => { const [y, m, d] = input.value.split('-').map(Number); return new Date(y, m - 1, d + add).toISOString(); };
        if (find('after').value) q.after = day(find('after'), 0);
        if (find('before').value) q.before = day(find('before'), 1);
        return q;
    }
    find('form').addEventListener('submit', async ev => {
        ev.preventDefault();
        const state = find('state'), query = searchQuery();
        if (!Object.keys(query).some(k => k !== 'folders')) { state.textContent = 'Bitte einen Namen eingeben oder einen Filter wählen.'; find('text').focus(); return; }
        searchStop?.abort();
        const stop = searchStop = new AbortController();
        hits = []; showHits();
        find('go').hidden = true; find('stop').hidden = false;
        busyState(state, 'Suche läuft …');
        let scan = { files: 0 };
        const looked = () => scan.files ? ` · ${plural(scan.files, 'Datei', 'Dateien')} durchsucht` : '';
        const found = () => hits.length ? plural(hits.length, 'Treffer', 'Treffer') : 'Nichts gefunden';
        const path = find('scope').value ? current : null;
        try {
            const r = await request('search', { ...(path && { path }), search: query }, {
                signal: stop.signal,
                onStart: p => {
                    scan = p.scan;
                    if (p.entries?.length) { hits.push(...p.entries); showHits(); }
                    busyState(state, `${plural(hits.length, 'Treffer', 'Treffer')}${looked()}${scan.current ? ` · ${scan.current}` : ''}`);
                },
            });
            scan = r.scan;
            state.textContent = found() + (scan.more ? ', es gibt noch mehr. Grenze die Suche weiter ein.' : looked()) + (scan.unreadable ? ` · ${plural(scan.unreadable, 'Ordner', 'Ordner')} nicht lesbar` : '');
        } catch (e) {
            if (searchStop !== stop) return;
            state.textContent = aborted(e) ? `Abgebrochen · ${found()}${looked()}` : e.message;
        }
        find('go').hidden = false; find('stop').hidden = true;
    });
    find('stop').addEventListener('click', () => searchStop?.abort());
    search.addEventListener('close', () => searchStop?.abort());
    function showHits() {
        const compare = new Intl.Collator(bastionLang.numbers, { numeric: true, sensitivity: 'base' }).compare;
        const visible = hiddenFiles.filter(hits), note = hiddenFiles.note(hits.length - visible.length, 'versteckter Treffer', 'versteckte Treffer');
        find('hidden').replaceChildren(...[note].filter(Boolean));
        const list = sort ? [...visible].sort((a, b) => sort.dir * (sort.key === 'size' ? a.size - b.size : compare(a[sort.key] || '', b[sort.key] || ''))) : visible;
        search.querySelectorAll('[data-search-sort]').forEach(b => {
            const on = sort?.key === b.dataset.searchSort;
            b.closest('th').setAttribute('aria-sort', on ? (sort.dir > 0 ? 'ascending' : 'descending') : 'none');
        });
        find('rows').replaceChildren(...list.map(e => {
            const tr = document.createElement('tr');
            if (e.hidden) tr.classList.add('is-hidden');
            const cell = (cls, text) => Object.assign(document.createElement('td'), { className: cls, textContent: text });
            const name = cell('files-name', '');
            name.innerHTML = e.dir ? Icons.dir : Icons.file;
            name.append(e.name);
            name.title = e.name;
            const folder = cell('mono files-folder', parent(e.path) || '');
            folder.title = e.path;
            const actions = cell('', '');
            actions.append(foundActions(e, search, () => { hits = hits.filter(h => h !== e); showHits(); }));
            tr.append(name, folder, cell('num', e.dir ? '' : fmtSize(e.size)), cell('files-date', fmtDate(e.modified)), actions);
            tr.addEventListener('dblclick', ev => { if (!ev.target.closest('button')) { search.close(); reveal(e); } });
            return tr;
        }));
    }
    search.querySelectorAll('[data-search-sort]').forEach(b => b.addEventListener('click', () => {
        const key = b.dataset.searchSort;
        // Größe und Datum zuerst absteigend: Gesucht ist meist das Größte oder Neueste.
        sort = sort?.key === key ? { key, dir: -sort.dir } : { key, dir: key === 'size' || key === 'modified' ? -1 : 1 };
        showHits();
    }));
    $('[data-files-find]').addEventListener('click', () => {
        const here = find('scope').options[1];
        here.disabled = current === null;
        here.textContent = current === null ? 'Dieser Ordner' : `Nur in ${baseName(current)}`;
        if (current === null) find('scope').value = '';
        openTool(search);
        find('text').focus(); find('text').select();
    });

    // ---- Aufräumen ----
    const Areas = {
        temp: ['Temporäre Dateien', 'Dateien von Windows, Programmen und Benutzern, die älter als 7 Tage sind.', 'Dateien in /tmp und /var/tmp, die älter als 7 Tage sind.'],
        trash: ['Papierkorb', 'Die Papierkörbe aller Benutzer. Danach lässt sich nichts mehr wiederherstellen.', 'Die Papierkörbe aller Benutzer. Danach lässt sich nichts mehr wiederherstellen.'],
        updates: ['Heruntergeladene Updates', 'Installationsdateien von Windows Update, die älter als 7 Tage sind.'],
        components: ['Alte Systemdateien nach Updates', 'Windows räumt seinen Komponentenspeicher selbst auf. Das kann über 10 Minuten dauern, wie viel frei wird, steht erst danach fest.'],
        packages: ['Heruntergeladene Pakete', '', 'Installationsdateien der Paketverwaltung, die nach der Installation liegen bleiben.'],
    };
    if (cleanup) {
        const part = name => cleanup.querySelector(`[data-cleanup-${name}]`);
        const state = part('state'), list = part('list'), run = part('run');
        let stop = null, working = false;
        const boxes = () => [...list.querySelectorAll('input')];
        function sum() {
            const chosen = boxes().filter(b => b.checked);
            const size = chosen.reduce((n, b) => n + +b.dataset.size, 0);
            run.disabled = working || !chosen.length;
            run.textContent = size ? `${fmtSize(size)} löschen` : 'Löschen';
        }
        function show(items, after) {
            list.replaceChildren(...items.map(i => {
                const [label, win, unix] = Areas[i.key] || [i.key, ''];
                const row = document.createElement('label');
                row.className = 'cleanup-row';
                row.innerHTML = '<input type="checkbox" /><span><strong></strong><span class="muted fine"></span></span><span class="cleanup-size"></span>';
                const box = row.querySelector('input');
                const nothing = after || i.size === 0;
                box.value = i.key; box.dataset.size = i.size || 0;
                box.disabled = nothing; box.checked = !nothing && i.size > 0;
                if (after) box.hidden = true;
                box.addEventListener('change', sum);
                row.querySelector('strong').textContent = label;
                const notes = after ? [] : [windows ? win : unix ?? win];
                if (i.files) notes.push(after ? `${plural(i.files, 'Datei', 'Dateien')} gelöscht.` : `${plural(i.files, 'Datei', 'Dateien')}.`);
                if (after && i.failed) notes.push(`${plural(i.failed, 'Datei ist', 'Dateien sind')} stehen geblieben, meist weil sie gerade benutzt werden.`);
                if (i.error) notes.push(bastionSay(i.error));
                row.querySelector('.fine').textContent = notes.join(' ');
                row.querySelector('.cleanup-size').textContent = i.size == null ? 'unbekannt' : after ? `${fmtSize(i.size)} frei` : fmtSize(i.size);
                return row;
            }));
            sum();
        }
        $('[data-files-cleanup-open]')?.addEventListener('click', async () => {
            openTool(cleanup);
            if (working) return;
            stop?.abort();
            const mine = stop = new AbortController();
            list.replaceChildren(); sum();
            busyState(state, 'Bastion sieht nach, was sich löschen lässt …');
            try {
                const r = await request('cleanup', {}, { signal: mine.signal });
                state.textContent = 'Wähle aus, was gelöscht werden soll.';
                show(r.cleanup);
            } catch (e) { if (stop === mine && !aborted(e)) state.textContent = e.message; }
        });
        cleanup.addEventListener('close', () => { if (!working) stop?.abort(); });
        run.addEventListener('click', async () => {
            const keys = boxes().filter(b => b.checked).map(b => b.value);
            const names = keys.map(k => Areas[k][0]);
            if (!await bastionConfirm(`${names.join(', ')}. Das lässt sich nicht rückgängig machen.`, { title: 'Jetzt aufräumen?', ok: 'Löschen', danger: true })) return;
            working = true;
            boxes().forEach(b => { b.disabled = true; }); sum();
            busyState(state, 'Räumt auf …');
            // Läuft weiter, auch wenn der Dialog zu ist, und ist dann unten zu sehen.
            const t = transferRow('Speicherplatz aufräumen', true);
            try {
                const r = await request('cleanuprun', { paths: keys }, { onStart: p => busyState(state, `Räumt auf: ${Areas[p.path]?.[0] ?? p.path} …`) });
                const freed = r.cleanup.reduce((n, i) => n + (i.size || 0), 0);
                state.textContent = `Fertig, ${fmtSize(freed)} freigeworden.`;
                show(r.cleanup, true);
                t.finish(`${fmtSize(freed)} frei`);
            } catch (e) { state.textContent = e.message; t.finish(e.message, false); }
            working = false; sum();
            if (current === null) refresh();
        });
    }

    // ---- Eigenschaften ----
    const props = $('[data-files-props]');
    const propsSave = props.querySelector('[data-props-save]'), propsRo = props.querySelector('[data-props-ro]'), propsHidden = props.querySelector('[data-props-hidden]');
    let propsPath = null, propsState = null;
    function fillProps(p) {
        propsPath = p.path;
        props.querySelector('[data-props-title]').textContent = `Eigenschaften: ${baseName(p.path) || p.path}`;
        const dl = props.querySelector('[data-props-list]');
        const out = [['Pfad', p.path, 'mono'], ['Typ', p.dir ? 'Ordner' : 'Datei']];
        out.push(['Größe', p.sizeKnown === false ? null : `${fmtSize(p.size)} (${p.size.toLocaleString(bastionLang.numbers)} Bytes)${p.incomplete ? ' – unvollständig' : ''}`]);
        if (p.dir && p.sizeKnown !== false) out.push(['Inhalt', `${p.files.toLocaleString(bastionLang.numbers)} Dateien, ${p.folders.toLocaleString(bastionLang.numbers)} Ordner`]);
        out.push(['Erstellt', fmtDate(p.created)], ['Geändert', fmtDate(p.modified)], ['Letzter Zugriff', fmtDate(p.accessed)]);
        if (p.owner) out.push(['Besitzer', p.owner]);
        if (p.group) out.push(['Gruppe', p.group]);
        if (p.mode) out.push(['Rechte', p.mode, 'mono']);
        if (p.attributes && !p.mode) out.push(['Attribute', p.attributes]);
        dl.replaceChildren(...out.flatMap(([k, v, look]) => {
            const dd = document.createElement('dd');
            if (v === null && p.sizeKnown === false) {
                const b = document.createElement('button'); b.type = 'button'; b.className = 'button secondary small'; b.textContent = 'Größe berechnen';
                b.addEventListener('click', async () => {
                    b.disabled = true; b.textContent = 'Wird berechnet …';
                    try { const r = await request('size', { path: p.path }); fillProps(r.properties); }
                    catch (e) { b.textContent = e.message; }
                });
                dd.append(b);
            } else dd.textContent = v || '–';
            if (look) dd.classList.add('mono');
            return [Object.assign(document.createElement('dt'), { textContent: k }), dd];
        }));
        // Attribute: nur mit Recht „Dateien bearbeiten“; Versteckt nur unter Windows.
        propsState = { ro: !!p.readOnly, hidden: !!p.hidden };
        props.querySelector('[data-props-attrs]').hidden = readOnly;
        propsRo.checked = propsState.ro; propsHidden.checked = propsState.hidden;
        props.querySelector('[data-props-hidden-wrap]').hidden = !p.canHide;
        propsSave.hidden = readOnly; propsSave.disabled = true;
        const acl = p.access || [];
        props.querySelector('[data-props-acl]').hidden = !acl.length;
        props.querySelector('[data-props-acl-rows]').replaceChildren(...acl.map(a => {
            const tr = document.createElement('tr');
            const acc = document.createElement('td'); acc.textContent = a.account;
            if (a.inherited) { const s = document.createElement('span'); s.className = 'muted fine'; s.textContent = ' geerbt'; acc.append(s); }
            const rights = document.createElement('td'); rights.textContent = a.rights;
            const kind = document.createElement('td'); const b = document.createElement('span');
            b.className = 'badge ' + (a.allow ? 'ok' : 'bad'); b.textContent = a.allow ? 'Zulassen' : 'Verweigern'; kind.append(b);
            tr.append(acc, rights, kind); return tr;
        }));
    }
    const propsChanged = () => { propsSave.disabled = !propsState || (propsRo.checked === propsState.ro && propsHidden.checked === propsState.hidden); };
    propsRo.addEventListener('change', propsChanged); propsHidden.addEventListener('change', propsChanged);
    propsSave.addEventListener('click', async () => {
        const fields = { path: propsPath };
        if (propsRo.checked !== propsState.ro) fields.readOnly = propsRo.checked;
        if (propsHidden.checked !== propsState.hidden) fields.hidden = propsHidden.checked;
        propsSave.disabled = true;
        try { const r = await request('attrs', fields); fillProps(r.properties); alertBox('Attribute gespeichert', true); refresh(); }
        catch (e) { alertBox(e.message); propsChanged(); }
    });
    async function properties(path) {
        const dl = props.querySelector('[data-props-list]');
        dl.replaceChildren(Object.assign(document.createElement('dd'), { textContent: 'Wird gelesen …' }));
        props.querySelector('[data-props-attrs]').hidden = true; props.querySelector('[data-props-acl]').hidden = true; propsSave.hidden = true;
        props.showModal();
        try { const r = await request('properties', { path }); fillProps(r.properties); }
        catch (e) { dl.replaceChildren(Object.assign(document.createElement('dd'), { textContent: e.message })); }
    }
    root.querySelectorAll('dialog').forEach(d => {
        d.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => d.close()));
        d.addEventListener('click', ev => { if (ev.target === d) d.close(); });
    });

    // ---- Kontextmenü ----
    const ctx = $('[data-files-context]');
    function menuItem(label, fn, { disabled = false, danger = false, key = '' } = {}) {
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'menu-item' + (danger ? ' danger' : '');
        b.setAttribute('role', 'menuitem');
        b.disabled = disabled;
        b.append(label);
        if (key) b.append(Object.assign(document.createElement('kbd'), { textContent: key }));
        b.addEventListener('click', () => { hideContext(); fn(); });
        return b;
    }
    const sepEl = () => Object.assign(document.createElement('div'), { className: 'menu-sep' });
    function showContext(x, y, list) {
        const items = [];
        const one = list.length === 1 ? list[0] : null;
        const edit = !readOnly;
        if (list.length) {
            if (one) items.push(menuItem('Öffnen', () => openEntry(one), { key: 'Enter' }));
            items.push(menuItem(one && one.dir ? 'Ordner als ZIP herunterladen' : list.length > 1 ? 'Als ZIP herunterladen' : 'Herunterladen', () => downloadSelection(list)));
            if (one && one.dir) items.push(menuItem('Speicheranalyse', () => analyze(join(current, one.name))));
            items.push(sepEl());
            items.push(menuItem('Kopieren', () => setClip('copy', list), { disabled: !edit, key: 'Strg+C' }));
            items.push(menuItem('Ausschneiden', () => setClip('cut', list), { disabled: !edit, key: 'Strg+X' }));
            if (one && one.dir) items.push(menuItem('Einfügen in diesen Ordner', () => paste(join(current, one.name)), { disabled: !edit || !clip }));
            items.push(menuItem('Kopieren nach …', () => pick('copy', list), { disabled: !edit }));
            items.push(menuItem('Verschieben nach …', () => pick('move', list), { disabled: !edit }));
            items.push(menuItem('Als ZIP packen', () => zip(list), { disabled: !edit }));
            items.push(sepEl());
            items.push(menuItem('Umbenennen', () => rename(join(current, one.name), one.name), { disabled: !edit || !one, key: 'F2' }));
            items.push(menuItem(list.length > 1 ? 'Pfade kopieren' : 'Pfad kopieren', () => copyPaths(list)));
            items.push(menuItem('Eigenschaften', () => properties(join(current, one.name)), { disabled: !one }));
            items.push(sepEl());
            items.push(menuItem('Löschen', () => remove(list), { disabled: !edit, danger: true, key: 'Entf' }));
        } else {
            items.push(menuItem('Einfügen', () => paste(), { disabled: readOnly || !clip, key: 'Strg+V' }));
            items.push(menuItem('Neuer Ordner', mkdir, { disabled: readOnly }));
            items.push(menuItem('Neu laden', () => refresh()));
            items.push(sepEl());
            items.push(menuItem('Speicheranalyse', () => analyze(current)));
            items.push(menuItem('Pfad kopieren', () => copyPaths([])));
            items.push(menuItem('Eigenschaften', () => properties(current)));
        }
        ctx.replaceChildren(...items);
        ctx.hidden = false;
        const w = ctx.offsetWidth, h = ctx.offsetHeight;
        ctx.style.left = `${Math.max(6, Math.min(x, innerWidth - w - 6))}px`;
        ctx.style.top = `${Math.max(6, Math.min(y, innerHeight - h - 6))}px`;
    }
    function hideContext() { ctx.hidden = true; }
    document.addEventListener('mousedown', ev => { if (!ctx.hidden && !ctx.contains(ev.target)) hideContext(); });
    window.addEventListener('blur', hideContext);
    window.addEventListener('resize', hideContext);
    $('.files-list').addEventListener('scroll', hideContext);
    $('[data-files-drop]').addEventListener('contextmenu', ev => {
        if (ev.target.closest('tbody tr') || !current) return;
        ev.preventDefault();
        selected = new Set(); updateSelection();
        showContext(ev.clientX, ev.clientY, []);
    });

    // ---- Aktionsleiste ----
    root.querySelectorAll('[data-sel]').forEach(b => b.addEventListener('click', () => {
        const list = selectedEntries();
        switch (b.dataset.sel) {
            case 'download': downloadSelection(list); break;
            case 'copy': setClip('copy', list); break;
            case 'cut': setClip('cut', list); break;
            case 'copyto': pick('copy', list); break;
            case 'moveto': pick('move', list); break;
            case 'zip': zip(list); break;
            case 'delete': remove(list); break;
            case 'clear': selected = new Set(); updateSelection(); break;
        }
    }));

    // ---- Tastatur ----
    document.addEventListener('keydown', ev => {
        if (ev.target.closest?.('input:not([type="checkbox"]), textarea, select') || document.querySelector('dialog[open]')) return;
        if (ev.key === 'Escape') { if (!ctx.hidden) hideContext(); else { selected = new Set(); updateSelection(); } return; }
        const mod = ev.ctrlKey || ev.metaKey;
        const key = ev.key.toLowerCase();
        const list = selectedEntries();
        if (mod && key === 'a') { ev.preventDefault(); selected = new Set(visibleList.map(e => e.name)); updateSelection(); }
        else if (mod && key === 'c' && list.length && !readOnly) { ev.preventDefault(); setClip('copy', list); }
        else if (mod && key === 'x' && list.length && !readOnly) { ev.preventDefault(); setClip('cut', list); }
        else if (ev.key === 'Delete' && list.length) { ev.preventDefault(); remove(list); }
        else if (ev.key === 'F2' && list.length === 1 && !readOnly) { ev.preventDefault(); rename(join(current, list[0].name), list[0].name); }
        else if (ev.key === 'Enter' && list.length === 1) { ev.preventDefault(); openEntry(list[0]); }
        else if (ev.key === 'Backspace' && !mod && current !== null) { ev.preventDefault(); up(); }
    });

    // ---- Bedienung ----
    $('[data-files-path-form]').addEventListener('submit', ev => { ev.preventDefault(); navigate(pathInput.value.trim() || null); });
    $('[data-files-up]').addEventListener('click', up);
    $('[data-files-refresh]').addEventListener('click', () => refresh());
    filter.addEventListener('input', render);
    async function mkdir() {
        if (current === null) return;
        const name = await bastionPrompt('Name des neuen Ordners');
        if (!name) return;
        try { await request('mkdir', { path: current, name }); refresh([name]); } catch (e) { alertBox(e.message); }
    }
    $('[data-files-mkdir]')?.addEventListener('click', mkdir);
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
    }
    // Strg+V: Dateien aus dem Explorer hochladen, sonst das hier Kopierte/Ausgeschnittene einfügen.
    document.addEventListener('paste', ev => {
        if (readOnly || ev.target.closest?.('input:not([type="checkbox"]), textarea') || document.querySelector('dialog[open]')) return;
        const files = [...(ev.clipboardData?.files || [])];
        if (files.length) { ev.preventDefault(); upload(files); }
        else if (clip) { ev.preventDefault(); paste(); }
    });
    $('[data-files-close]').addEventListener('click', () => {
        closedByUser = true; ws?.close(1000);
        bastionPopup.leave(() => history.back());
    });
    // In einen Tab umziehen: Dort startet eine neue Sitzung im selben Ordner.
    bastionPopup.tabButton($('[data-files-tab]'), () => `${location.pathname}${root.dataset.account ? '?account=' + encodeURIComponent(root.dataset.account) : ''}#${encodeURIComponent(current ?? '')}`,
        () => !running || bastionConfirm('Es läuft noch eine Übertragung. Sie bricht ab, wenn du in einen Tab wechselst.', { ok: 'Trotzdem wechseln' }));
    // In der Sitzung eines angemeldeten Benutzers weitermachen (ab 0.71.0).
    $('[data-files-as]')?.addEventListener('click', async ev => {
        const b = ev.currentTarget, at = b.getBoundingClientRect(), { item } = window.bastionMenu, account = root.dataset.account || '';
        b.disabled = true;
        let a;
        try { a = await (await fetch(`${location.pathname}?handler=People`, { headers: { Accept: 'application/json' }, cache: 'no-store' })).json(); } catch { a = { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
        b.disabled = false;
        if (!a.ok) { alertBox(a.message); return; }
        const States = { active: 'angemeldet', locked: 'gesperrt', disconnected: 'getrennt' }, who = 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0', people = a.people || [];
        const now = on => on ? 'disabled data-tip="Darin arbeitest du gerade"' : '';
        window.bastionMenu(at.left, at.bottom + 4, 'Mit den Rechten von', [item('', 'M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6z', 'SYSTEM (Dienst)', now(!account)),
            people.length ? people.map((p, i) => item(String(i), who, `${p.account}${p.name ? ` (${p.name})` : ''}, ${States[p.state] || p.state}`, now(p.account.toLowerCase() === account.toLowerCase()))).join('') : '<p class="muted menu-note">Gerade ist niemand angemeldet.</p>'], async act => {
            if (running && !await bastionConfirm('Es läuft noch eine Übertragung. Sie bricht ab, wenn du wechselst.', { ok: 'Trotzdem wechseln' })) return;
            const f = document.createElement('form');
            f.method = 'post'; f.action = `/devices/${root.dataset.device}?handler=Files`; f.hidden = true;
            for (const [k, v] of [['__RequestVerificationToken', root.querySelector('input[name="__RequestVerificationToken"]').value], ['account', act === '' ? '' : people[Number(act)].account]]) { const i = document.createElement('input'); i.type = 'hidden'; i.name = k; i.value = v; f.append(i); }
            document.body.append(f); f.submit();
        });
    });
    // pagehide statt beforeunload: Bricht der Benutzer das Verlassen der Seite ab, bleibt die Verbindung bestehen.
    window.addEventListener('pagehide', () => { closedByUser = true; ws?.close(1000); });

    // ---- Verbindung ----
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    ws = new WebSocket(`${proto}//${location.host}/relay/${root.dataset.session}/viewer`);
    ws.binaryType = 'arraybuffer';
    ws.onmessage = onMessage;
    ws.onopen = async () => {
        open = true;
        try {
            await showDrives();
            setState('Verbunden', 'online');
            const start = decodeURIComponent(location.hash.slice(1));
            if (start) await navigate(start);
        } catch (e) { setState('Fehler', ''); alertBox(e.message); }
    };
    ws.onclose = ev => {
        open = false;
        setState('Getrennt', '');
        for (const p of pending.values()) p.reject(new Error('Verbindung beendet.'));
        if (!closedByUser) alertBox(`Verbindung beendet${ev.reason ? ': ' + bastionSay(ev.reason) : ''}. Über die Geräteseite neu öffnen.`);
    };
})();
