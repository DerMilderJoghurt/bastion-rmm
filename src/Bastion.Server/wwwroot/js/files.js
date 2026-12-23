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
    // Auswahl (Namen im aktuellen Ordner), zuletzt angeklickt für Umschalt+Klick, interne Zwischenablage.
    let selected = new Set(), anchor = null, visibleList = [];
    let clip = null; // { mode: 'copy' | 'cut', paths: [] }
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
    const baseName = p => p.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || p;
    function parent(p) {
        const trimmed = p.replace(/[\\/]+$/, '');
        const i = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
        if (i < 0) return null;
        const up = trimmed.slice(0, i + 1);
        return up.length >= (windows ? 3 : 1) ? up : (windows ? null : '/');
    }
    const Icons = {
        dir: '<svg viewBox="0 0 24 24" aria-hidden="true" class="dir"><path d="M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>',
        file: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 3h9l4 4v14H6z"/></svg>',
    };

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

    async function navigate(path, keep) {
        try {
            const r = await request('list', { path });
            const same = r.path === current;
            current = r.path; entries = r.entries || [];
            pathInput.value = current;
            if (!same) { filter.value = ''; selected = new Set(); anchor = null; }
            if (keep) selected = new Set(keep);
            selected = new Set([...selected].filter(n => entries.some(e => e.name === n)));
            render();
        } catch (e) { alertBox(e.message); pathInput.value = current ?? ''; }
    }
    const refresh = keep => current && navigate(current, keep);

    function render() {
        const q = filter.value.trim().toLowerCase();
        const visible = showHidden ? entries : entries.filter(e => !e.hidden);
        const hiddenCount = entries.length - visible.length;
        hiddenNote.hidden = hiddenCount === 0;
        hiddenNote.textContent = hiddenCount === 1
            ? '1 versteckte oder Systemdatei ausgeblendet – anzeigen'
            : `${hiddenCount} versteckte oder Systemdateien ausgeblendet – anzeigen`;
        visibleList = q ? visible.filter(e => e.name.toLowerCase().includes(q)) : visible;
        rows.replaceChildren(...visibleList.map(e => {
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
            if (!e.dir) actions.append(action('Herunterladen', 'M12 4v12M7 11l5 5 5-5M4 20h16', () => download(full, e.name, e.size)));
            if (!readOnly) {
                actions.append(action('Umbenennen', 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', () => rename(full, e.name)));
                actions.append(action('Löschen', 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', () => remove([e]), 'danger'));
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
        }));
        $('[data-files-empty]').hidden = visibleList.length > 0;
        updateSelection();
    }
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
        $('.files-main').prepend(el);
        setTimeout(() => el.remove(), ok ? 3500 : 6000);
    }

    // ---- Auswahl ----
    const selectedEntries = () => entries.filter(e => selected.has(e.name));
    const pathsOf = list => list.map(e => join(current, e.name));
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
        if (e.dir) navigate(join(current, e.name)); else download(join(current, e.name), e.name, e.size);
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
        if (list.length === 1 && !list[0].dir) { download(join(current, list[0].name), list[0].name, list[0].size); return; }
        const name = list.length === 1 ? `${list[0].name}.zip` : `${baseName(current) || 'Auswahl'}.zip`;
        const t = transferRow(`↓ ${name}`);
        const parts = []; let got = 0;
        try {
            const r = await request('downloadzip', { paths: pathsOf(list) }, {
                onStart: () => t.progress(0, -1),
                onChunk: c => { parts.push(c.slice()); got += c.length; t.progress(got, -1); },
            });
            save(parts, name);
            t.finish(r.error ? `fertig (${r.error})` : `fertig, ${fmtSize(got)}`);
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
        if (readOnly || !list.length) return;
        const text = list.length === 1
            ? (list[0].dir ? `Ordner „${list[0].name}“ mit allem Inhalt löschen?` : `„${list[0].name}“ löschen?`)
            : `${list.length} Einträge löschen${list.some(e => e.dir) ? ' (Ordner mit allem Inhalt)' : ''}?`;
        if (!await bastionConfirm(text)) return;
        const errors = [];
        for (const e of list) {
            try { await request('delete', { path: join(current, e.name) }); } catch (err) { errors.push(`${e.name}: ${err.message}`); }
        }
        if (errors.length) alertBox(errors.join(' · '));
        refresh();
    }

    // ---- Zielordner wählen (Kopieren nach / Verschieben nach) ----
    const picker = $('[data-files-picker]');
    let pickerPath = null;
    async function pickerShow(path) {
        const list = picker.querySelector('[data-picker-list]');
        try {
            const r = path ? await request('list', { path }) : await request('roots');
            pickerPath = path ? r.path : null;
            picker.querySelector('[data-picker-path]').value = pickerPath ?? '';
            const dirs = (r.entries || []).filter(e => e.dir && (showHidden || !e.hidden));
            list.replaceChildren(...dirs.map(e => {
                const b = document.createElement('button');
                b.type = 'button'; b.className = 'menu-item';
                b.innerHTML = Icons.dir;
                b.append(e.name);
                b.addEventListener('click', () => pickerShow(path ? join(pickerPath, e.name) : e.name));
                return b;
            }));
            if (!dirs.length) list.replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Keine Unterordner.' }));
        } catch (e) { alertBox(e.message); }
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

    // ---- Speicheranalyse ----
    const usage = $('[data-files-usage]');
    let usagePath = null;
    async function analyze(path) {
        usagePath = path;
        if (!usage.open) usage.showModal();
        const list = usage.querySelector('[data-usage-list]');
        const head = usage.querySelector('[data-usage-path]');
        head.textContent = `${path} – wird berechnet …`;
        list.replaceChildren();
        try {
            const r = await request('usage', { path });
            if (usagePath !== path) return;
            const total = r.size || 0;
            head.textContent = `${r.path} · ${fmtSize(total)}${r.error ? ` · ${r.error}` : ''}`;
            const shown = (r.entries || []).filter(e => showHidden || !e.hidden);
            const max = Math.max(1, ...shown.map(e => e.size));
            list.replaceChildren(...shown.map(e => {
                const row = document.createElement('div');
                row.className = 'usage-row' + (e.dir ? ' dir' : '');
                row.innerHTML = `<span class="u-name">${e.dir ? Icons.dir : Icons.file}<span></span></span><span class="u-bar"><span></span></span><span class="u-size"></span><span class="u-pct"></span>`;
                row.querySelector('.u-name span').textContent = e.name;
                row.querySelector('.u-bar span').style.width = `${100 * e.size / max}%`;
                row.querySelector('.u-size').textContent = fmtSize(e.size);
                row.querySelector('.u-pct').textContent = total ? `${(100 * e.size / total).toFixed(1).replace('.', ',')} %` : '';
                if (e.dir) row.addEventListener('click', () => analyze(join(r.path, e.name)));
                return row;
            }));
        } catch (e) { if (usagePath === path) head.textContent = `${path} – ${e.message}`; }
    }
    usage.querySelector('[data-usage-up]').addEventListener('click', () => { const p = usagePath && parent(usagePath); if (p) analyze(p); });

    // ---- Eigenschaften ----
    const props = $('[data-files-props]');
    const propsSave = props.querySelector('[data-props-save]'), propsRo = props.querySelector('[data-props-ro]'), propsHidden = props.querySelector('[data-props-hidden]');
    let propsPath = null, propsState = null;
    function fillProps(p) {
        propsPath = p.path;
        props.querySelector('[data-props-title]').textContent = `Eigenschaften: ${baseName(p.path) || p.path}`;
        const dl = props.querySelector('[data-props-list]');
        const out = [['Pfad', p.path], ['Typ', p.dir ? 'Ordner' : 'Datei']];
        out.push(['Größe', p.sizeKnown === false ? null : `${fmtSize(p.size)} (${p.size.toLocaleString('de-DE')} Bytes)${p.incomplete ? ' – unvollständig' : ''}`]);
        if (p.dir && p.sizeKnown !== false) out.push(['Inhalt', `${p.files.toLocaleString('de-DE')} Dateien, ${p.folders.toLocaleString('de-DE')} Ordner`]);
        out.push(['Erstellt', fmtDate(p.created)], ['Geändert', fmtDate(p.modified)], ['Letzter Zugriff', fmtDate(p.accessed)]);
        if (p.owner) out.push(['Besitzer', p.owner]);
        if (p.group) out.push(['Gruppe', p.group]);
        if (p.mode) out.push(['Rechte', p.mode]);
        if (p.attributes && !p.mode) out.push(['Attribute', p.attributes]);
        dl.replaceChildren(...out.flatMap(([k, v]) => {
            const dd = document.createElement('dd');
            if (k === 'Größe' && v === null) {
                const b = document.createElement('button'); b.type = 'button'; b.className = 'button secondary small'; b.textContent = 'Größe berechnen';
                b.addEventListener('click', async () => {
                    b.disabled = true; b.textContent = 'Wird berechnet …';
                    try { const r = await request('size', { path: p.path }); fillProps(r.properties); }
                    catch (e) { b.textContent = e.message; }
                });
                dd.append(b);
            } else dd.textContent = v || '–';
            if (k === 'Pfad' || k === 'Rechte') dd.classList.add('mono');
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
        else if (ev.key === 'Backspace' && !mod) { const p = current && parent(current); if (p) { ev.preventDefault(); navigate(p); } }
    });

    // ---- Bedienung ----
    $('[data-files-path-form]').addEventListener('submit', ev => { ev.preventDefault(); navigate(pathInput.value.trim()); });
    $('[data-files-up]').addEventListener('click', () => { const p = current && parent(current); if (p) navigate(p); });
    $('[data-files-refresh]').addEventListener('click', () => refresh());
    filter.addEventListener('input', render);
    async function mkdir() {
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
    bastionPopup.tabButton($('[data-files-tab]'), () => `${location.pathname}#${encodeURIComponent(current ?? '')}`,
        () => !running || bastionConfirm('Es läuft noch eine Übertragung. Sie bricht ab, wenn du in einen Tab wechselst.', { ok: 'Trotzdem wechseln' }));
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
            const roots = await showRoots();
            setState('Verbunden', 'online');
            const start = decodeURIComponent(location.hash.slice(1));
            if (start) await navigate(start);
            if (current === null && roots.length) navigate(roots[0].name);
        } catch (e) { setState('Fehler', ''); alertBox(e.message); }
    };
    ws.onclose = ev => {
        open = false;
        setState('Getrennt', '');
        for (const p of pending.values()) p.reject(new Error('Verbindung beendet.'));
        if (!closedByUser) alertBox(`Verbindung beendet${ev.reason ? ': ' + ev.reason : ''}. Über die Geräteseite neu öffnen.`);
    };
})();
