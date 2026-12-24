// Bastion RMM – Hintergrundmodus (ab 0.70.0): Leiste, Menüs und Meldungen um die Übertragung aus remote.js herum.
// Programme startet nie die Sitzung selbst, sondern der Server (handler=Launch): Er prüft das Recht und schreibt den Activity Feed.
window.bastionBackground = remote => {
    'use strict';
    const { root, stage, canvas, toast, setState, send, simple, msg, restart } = remote;
    if (!('background' in root.dataset)) return null;
    // Bastion.Shared/Contracts/Background.cs
    const T = { Windows: 0x09, Failed: 0x0A, Progress: 0x0B, Ready: 0x0C, Speed: 0x0D, Refresh: 0x0E, ActivateWindow: 0x21, CloseWindow: 0x22, End: 0x23 };
    const Files = { Request: 0x40, UploadChunk: 0x41, Response: 0x50 }, Chunk = 256 * 1024;
    const $ = s => root.querySelector(s), $$ = s => [...root.querySelectorAll(s)];
    const token = $('input[name="__RequestVerificationToken"]').value;
    const page = `/devices/${root.dataset.device}/background`;
    let windows = [], uploadFolder = '', failed = false;

    async function post(handler, fields = {}) {
        const body = new URLSearchParams({ __RequestVerificationToken: token, session: root.dataset.session, ...fields });
        try {
            const r = await fetch(`${page}?handler=${handler}`, { method: 'POST', body });
            if (r.status === 403) return { ok: false, message: 'Dafür fehlt dir das Recht „Hintergrundmodus“.' };
            if (!r.ok || r.redirected) return { ok: false, message: 'Der Server hat nicht geantwortet. Bitte die Seite neu laden.' };
            return await r.json();
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    const menus = $$('[data-bg-menu]');
    const closeMenus = () => menus.forEach(m => m.removeAttribute('open'));
    menus.forEach(m => m.addEventListener('toggle', () => {
        if (!m.open) return;
        menus.forEach(o => { if (o !== m) o.removeAttribute('open'); });
        m.querySelector('[data-bg-search], input[name="target"]')?.focus();
    }));
    const enable = on => menus.forEach(m => { m.toggleAttribute('data-off', !on); if (!on) m.removeAttribute('open'); m.querySelector('summary').tabIndex = on ? 0 : -1; });
    enable(false);

    // ---- Programme starten ----
    async function launch(fields, name) {
        closeMenus();
        toast(`${name} startet …`, 40000);
        const r = await post('Launch', fields);
        if (r.need === 'license') { root.dataset.license = '0'; toast(''); return launchLicensed(fields, name); }
        // Schon in der Leiste sichtbar: Dann reicht das Fenster als Antwort.
        toast(r.message, r.ok ? 2500 : 9000);
        if (r.ok) canvas.focus();
        return r.ok;
    }
    const license = $('[data-bg-license]'), check = $('[data-bg-license-check]'), agree = license.querySelector('[type="submit"]');
    let afterLicense = null;
    check.addEventListener('change', () => { agree.disabled = !check.checked; });
    license.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => license.close()));
    license.querySelector('form').addEventListener('submit', async ev => {
        ev.preventDefault();
        agree.disabled = true;
        const r = await post('License');
        license.close();
        if (!r.ok) { toast(r.message, 6000); return; }
        root.dataset.license = '1';
        afterLicense?.();
    });
    const launchLicensed = (fields, name) => askLicense(() => launch(fields, name));
    function askLicense(then) {
        closeMenus();
        check.checked = false; agree.disabled = true;
        afterLicense = then;
        license.showModal();
    }
    root.addEventListener('click', ev => {
        const b = ev.target.closest('[data-bg-run]');
        if (!b) return;
        const fields = { kind: b.dataset.bgRun, target: b.dataset.target };
        if (b.dataset.vendor === 'sysinternals' && root.dataset.license !== '1') launchLicensed(fields, b.dataset.name);
        else launch(fields, b.dataset.name);
    });

    // ---- Suche in den Werkzeugen ----
    for (const box of $$('[data-bg-tools]')) {
        const items = [...box.querySelectorAll('[data-bg-run]')].map(b => ({ b, text: `${b.dataset.name} ${b.dataset.exe} ${b.textContent}`.toLowerCase() }));
        const search = box.querySelector('[data-bg-search]');
        search.addEventListener('input', () => {
            const words = search.value.toLowerCase().split(/\s+/).filter(Boolean);
            let any = false;
            for (const i of items) { i.b.hidden = !words.every(w => i.text.includes(w)); any ||= !i.b.hidden; }
            box.querySelectorAll('[data-bg-group]').forEach(g => { g.hidden = !g.querySelector('[data-bg-run]:not([hidden])'); });
            box.querySelector('[data-bg-none]').hidden = any;
        });
        search.addEventListener('keydown', ev => {
            if (ev.key !== 'Enter') return;
            ev.preventDefault();
            const found = items.filter(i => !i.b.hidden);
            if (search.value.trim() && found.length === 1) found[0].b.click();
        });
    }
    const markLoaded = ids => {
        ids.forEach(id => { const m = $(`[data-bg-run="tool"][data-target="${CSS.escape(id)}"] [data-bg-loaded]`); if (m) m.hidden = false; });
        showRefresh();
    };

    // ---- Tools aktualisieren (ab Agent 0.78.0) ----
    const refreshers = $$('[data-bg-refresh]');
    let refreshing = null;
    const loadedOf = vendor => $$(`[data-bg-tools="${vendor}"] [data-bg-run="tool"]`).filter(b => !b.querySelector('[data-bg-loaded]').hidden).map(b => b.dataset.target);
    function showRefresh() {
        for (const b of refreshers) {
            const count = loadedOf(b.dataset.bgRefresh).length;
            b.disabled = !!b.dataset.old || !!refreshing || !count;
            const why = b.dataset.old || (refreshing ? '' : count ? '' : 'Auf diesem Gerät ist noch keines dieser Tools geladen.');
            b.parentElement.toggleAttribute('data-tip', !!why); if (why) b.parentElement.dataset.tip = why;
            b.parentElement.querySelector('[data-bg-refresh-state]').textContent = refreshing === b.dataset.bgRefresh ? '' : count ? `${count} auf dem Gerät geladen` : 'Noch keines geladen';
        }
    }
    async function refresh(button) {
        const vendor = button.dataset.bgRefresh, state = button.parentElement.querySelector('[data-bg-refresh-state]');
        if (vendor === 'sysinternals' && root.dataset.license !== '1') { askLicense(() => refresh(button)); return; }
        refreshing = vendor;
        showRefresh();
        state.textContent = 'Wird vorbereitet …';
        const r = await post('Refresh', { vendor, tools: loadedOf(vendor).join(',') });
        if (!r.ok) { refreshing = null; showRefresh(); toast(r.message, 7000); }
    }
    refreshers.forEach(b => b.addEventListener('click', () => refresh(b)));
    function refreshed(p) {
        const state = refreshing && $(`[data-bg-refresh="${refreshing}"]`).parentElement.querySelector('[data-bg-refresh-state]');
        if (!p.finished) { if (state) state.textContent = `${p.done + 1} von ${p.total}: ${p.name}`; return; }
        refreshing = null;
        showRefresh();
        const of = s => p.results.filter(x => x.state === s), names = list => list.map(x => x.name).join(', ');
        const lines = [];
        if (of('updated').length) lines.push(`Aktualisiert: ${names(of('updated'))}`);
        if (of('current').length) lines.push(`${of('current').length} schon aktuell`);
        if (of('running').length) lines.push(`Läuft gerade, übersprungen: ${names(of('running'))}`);
        for (const f of of('failed')) lines.push(f.message?.includes(f.name) ? f.message : `${f.name}: ${f.message}`);
        const failed = of('failed').length;
        window.bastionToast(lines.join('\n') || 'Keines der Tools ist geladen.', failed ? 'warn' : 'ok', failed ? 15000 : 8000, { title: failed ? 'Nicht alle Tools aktualisiert' : 'Tools aktualisiert' });
    }
    showRefresh();

    // ---- Programm ausführen ----
    const RecentKey = 'bastion-background-recent';
    const recent = () => { try { const l = JSON.parse(localStorage.getItem(RecentKey)); return Array.isArray(l) ? l.filter(x => typeof x === 'string') : []; } catch { return []; } };
    const command = $('[data-bg-command]');
    function showRecent() {
        const list = recent();
        command.querySelector('[data-bg-recent]').hidden = !list.length;
        command.querySelector('[data-bg-recent-list]').replaceChildren(...list.map(text => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'menu-item mono'; b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16v14H4zM7 9l3 3-3 3M12 15h5" /></svg><span></span>';
            b.lastChild.textContent = text;
            b.addEventListener('click', () => run(text));
            return b;
        }));
    }
    async function run(text) {
        if (!await launch({ kind: 'command', target: text }, text.length > 40 ? text.slice(0, 40) + ' …' : text)) return;
        try { localStorage.setItem(RecentKey, JSON.stringify([text, ...recent().filter(x => x !== text)].slice(0, 6))); } catch { }
        showRecent();
    }
    command.addEventListener('submit', ev => { ev.preventDefault(); const text = command.elements.target.value.trim(); if (text) run(text); });
    showRecent();

    // ---- Datei ausführen ----
    const fileForm = $('[data-bg-file]'), fileInput = $('[data-bg-file-input]'), drop = $('[data-bg-drop]'), progress = $('[data-bg-upload]');
    const Allowed = /\.(exe|msi|msc|bat|cmd|ps1)$/i;
    let file = null, sending = false;
    const size = n => n < 1048576 ? `${Math.ceil(n / 1024)} KB` : `${(n / 1048576).toFixed(1).replace('.', bastionLang.comma)} MB`;
    function choose(f) {
        if (!f) return;
        if (!Allowed.test(f.name)) { toast('Ausführen lassen sich EXE, MSI, MSC, BAT, CMD und PS1.', 5000); return; }
        file = f;
        $('[data-bg-file-name]').textContent = f.name;
        $('[data-bg-file-info]').textContent = `${size(f.size)} · andere Datei wählen`;
        fileForm.elements.from.value = 'pc';
        from();
    }
    const from = () => fileForm.querySelectorAll('[data-bg-from]').forEach(e => { e.hidden = e.dataset.bgFrom !== fileForm.elements.from.value; });
    fileForm.querySelectorAll('[name="from"]').forEach(r => r.addEventListener('change', from));
    fileInput.addEventListener('change', () => { choose(fileInput.files[0]); fileInput.value = ''; });
    function dropped(files) { choose(files[0]); if (file) $('[data-bg-file-menu]').setAttribute('open', ''); }
    for (const zone of [drop, stage]) {
        zone.addEventListener('dragover', ev => { if ([...ev.dataTransfer.types].includes('Files')) { ev.preventDefault(); drop.classList.add('over'); } });
        zone.addEventListener('dragleave', () => drop.classList.remove('over'));
        zone.addEventListener('drop', ev => { ev.preventDefault(); drop.classList.remove('over'); if (!failed && uploadFolder) dropped(ev.dataTransfer.files); });
    }
    /** Datei über einen eigenen Kanal in den Ablageordner des Agents kopieren. */
    async function upload(f, report) {
        const r = await post('Upload');
        if (!r.ok) throw new Error(r.message);
        const ws = new WebSocket(`${location.protocol === 'https:' ? 'wss:' : 'ws:'}//${location.host}/relay/${r.session}/viewer`);
        ws.binaryType = 'arraybuffer';
        try {
            const started = Promise.withResolvers(), done = Promise.withResolvers();
            const fail = text => { const e = new Error(text); started.reject(e); done.reject(e); };
            done.promise.catch(() => { });
            ws.onerror = () => fail('Der Dateikanal ist nicht erreichbar.');
            ws.onclose = () => fail('Die Übertragung wurde unterbrochen.');
            ws.onmessage = ev => {
                const data = new Uint8Array(ev.data);
                if (data[0] !== Files.Response) return;
                const a = JSON.parse(new TextDecoder().decode(data.subarray(1)));
                if (!a.ok) fail(bastionSay(a.error) || 'Die Datei ließ sich nicht kopieren.');
                else if (a.done === false) started.resolve();
                else { started.resolve(); done.resolve(); }
            };
            ws.onopen = () => {
                const json = new TextEncoder().encode(JSON.stringify({ id: 1, op: 'upload', path: uploadFolder, name: f.name, size: f.size, overwrite: true }));
                const buf = new Uint8Array(1 + json.length);
                buf[0] = Files.Request; buf.set(json, 1);
                ws.send(buf);
            };
            await started.promise;
            for (let off = 0; off < f.size; off += Chunk) {
                while (ws.bufferedAmount > 8 * Chunk) await new Promise(res => setTimeout(res, 20));
                const data = new Uint8Array(await f.slice(off, off + Chunk).arrayBuffer());
                const buf = new Uint8Array(5 + data.length);
                buf[0] = Files.UploadChunk;
                new DataView(buf.buffer).setUint32(1, 1, true);
                buf.set(data, 5);
                ws.send(buf);
                report(Math.min(f.size, off + data.length), f.size);
            }
            await done.promise;
        } finally { ws.onclose = null; ws.close(1000); }
    }
    fileForm.addEventListener('submit', async ev => {
        ev.preventDefault();
        if (sending) return;
        const local = fileForm.elements.from.value === 'pc', args = fileForm.elements.arguments.value.trim();
        const path = fileForm.elements.path.value.trim().replace(/^"(.*)"$/, '$1');
        if (local ? !file : !path) { toast(local ? 'Bitte zuerst eine Datei wählen.' : 'Bitte den Pfad angeben.', 4000); return; }
        if (!local) { await launch({ kind: 'file', target: path, arguments: args }, path.split(/[\\/]/).pop()); return; }
        const button = fileForm.querySelector('[type="submit"]'), bar = progress.querySelector('.meter > span'), text = progress.querySelector('small');
        sending = button.disabled = true;
        progress.hidden = false;
        try {
            const f = file;
            await upload(f, (n, total) => { bar.style.width = `${total ? 100 * n / total : 100}%`; text.textContent = `${size(n)} von ${size(total)}`; });
            const sep = uploadFolder.includes('\\') ? '\\' : '/';
            await launch({ kind: 'file', target: uploadFolder.replace(/[\\/]+$/, '') + sep + f.name, arguments: args, deleteAfter: fileForm.elements.delete.checked }, f.name);
        } catch (e) { toast(e.message, 8000); }
        finally { sending = button.disabled = false; progress.hidden = true; bar.style.width = '0'; }
    });

    // ---- Leiste mit den offenen Fenstern ----
    const bar = $('[data-bg-windows]');
    const Icons = [
        [/^(cmd|powershell|pwsh|conhost)/i, 'M4 5h16v14H4zM7 9l3 3-3 3M12 15h5'], [/^taskmgr/i, 'M3 4h18v16H3zM7 16v-4M11 16V8M15 16v-6'],
        [/^regedit/i, 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.5h7M16.5 13v7'],
        [/^mmc/i, 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M2 12h3M19 12h3M4.9 19.1L7 17M17 7l2.1-2.1'],
        [/^explorer/i, 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z'],
    ];
    const icon = program => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${Icons.find(([r]) => r.test(program))?.[1] ?? 'M3 5h18v14H3zM3 9h18M6 7h.01M9 7h.01'}" /></svg>`;
    const title = w => w.title || w.program || 'Fenster';
    function windowMessage(type, id) {
        const v = msg(type, 8);
        v.setBigUint64(1, BigInt(id), true);
        send(v.buffer);
        canvas.focus();
    }
    // Reihenfolge wie beim Öffnen: Beim Umschalten soll die Leiste nicht springen.
    const chips = new Map();
    function showWindows(list) {
        windows = list;
        for (const [id, chip] of chips) if (!list.some(w => w.id === id)) { chip.remove(); chips.delete(id); }
        for (const w of [...list].reverse()) {
            let chip = chips.get(w.id);
            if (!chip) {
                chip = document.createElement('span');
                chip.innerHTML = `<button type="button" class="bg-window-main">${icon(w.program)}<span></span></button><button type="button" class="bg-window-close" aria-label="Fenster schließen"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg></button>`;
                chip.firstChild.addEventListener('click', () => windowMessage(T.ActivateWindow, w.id));
                chip.lastChild.addEventListener('click', () => windowMessage(T.CloseWindow, w.id));
                chips.set(w.id, chip);
            }
            chip.className = 'bg-window' + (w.active ? ' active' : '') + (w.minimized ? ' minimized' : '') + (w.blank ? ' blank' : '');
            chip.querySelector('span').textContent = title(w);
            chip.firstChild.dataset.tip = w.blank ? `${title(w)}\nDieses Programm zeichnet auf der verborgenen Arbeitsfläche nichts. Nimm dafür die normale Fernwartung.` : title(w);
        }
        if (chips.size) { if (bar.querySelector(':scope > .muted') || bar.children.length !== chips.size) bar.replaceChildren(...chips.values()); }
        else bar.innerHTML = '<span class="muted">Noch kein Fenster offen</span>';
    }

    // ---- Tempo (ab Agent 0.75.0) ----
    const speed = $('[data-bg-speed]');
    function showSpeed(s) {
        speed.hidden = !s || !windows.length;
        if (!s) return;
        speed.classList.toggle('slow', s.hung);
        speed.textContent = s.hung ? 'Programm antwortet nicht' : `${s.rate} Bilder/s · ${s.milliseconds} ms`;
        speed.dataset.tip = s.hung ? 'Das Fenster vorn zeigt sein letztes Bild\nDie anderen Fenster laufen weiter.'
            : `Das Gerät liefert ${s.rate} Bilder je Sekunde\nDas Fenster vorn braucht ${s.milliseconds} ms, um sich zu zeichnen.\nMehr Bilder stellst du über das Zahnrad ein.`;
    }

    // ---- Beenden ----
    const endDialog = $('[data-bg-end]');
    async function end() {
        if (!failed && windows.length) {
            $('[data-bg-end-list]').replaceChildren(...windows.map(w => { const li = document.createElement('li'); li.innerHTML = icon(w.program) + '<span></span>'; li.lastChild.textContent = title(w); return li; }));
            endDialog.returnValue = '';
            endDialog.showModal();
            await new Promise(r => endDialog.addEventListener('close', r, { once: true }));
            if (endDialog.returnValue !== 'end') return false;
        }
        simple(T.End);
        return true;
    }

    // ---- Kein Bild oder getrennt ----
    const error = $('[data-bg-error]');
    function showError(heading, text, reason, button, hint) {
        $('[data-bg-error-title]').textContent = heading;
        $('[data-bg-error-text]').textContent = text;
        $('[data-bg-error-box]').hidden = !reason;
        $('[data-bg-error-reason]').textContent = reason;
        $('[data-bg-restart-label]').textContent = button;
        $('[data-bg-error-hint]').textContent = hint;
        error.hidden = false;
        canvas.hidden = true;
        enable(false);
        showWindows([]);
        showSpeed(null);
    }
    $('[data-bg-restart]').addEventListener('submit', ev => { ev.preventDefault(); restart(ev.target); });

    return {
        receive(type, text, json) {
            switch (type) {
                case T.Windows: showWindows(json() ?? []); break;
                case T.Speed: showSpeed(json()); break;
                case T.Failed:
                    failed = true;
                    setState('Kein Bild', 'offline');
                    showError('Das Gerät liefert kein Bild', 'Der Agent ist weiter verbunden, nur die verborgene Arbeitsfläche fehlt. Die normale Fernwartung geht davon unabhängig.', text(),
                        'Neu starten', '„Neu starten“ beendet nur den Hintergrundmodus und öffnet ihn neu, nicht das Gerät.');
                    break;
                case T.Progress: {
                    const p = json();
                    if (!p) break;
                    if (p.state === 'loading') toast(`${p.name} wird vom Hersteller geladen …`, 60000);
                    else if (p.state === 'started') { toast(`${p.name} gestartet`); if (p.id) markLoaded([p.id]); }
                    else toast(p.message, 9000);
                    break;
                }
                case T.Refresh: { const p = json(); if (p) refreshed(p); break; }
                case T.Ready: {
                    const r = json();
                    if (r) { uploadFolder = r.uploadFolder; markLoaded(r.loaded ?? []); }
                    break;
                }
            }
        },
        connected() { if (!failed) enable(true); },
        disconnected(reason, last) {
            refreshing = null;
            if (failed) { setState('Kein Bild', 'offline'); return; }
            showError('Verbindung getrennt', last || 'Offene Programme laufen am Gerät noch 10 Minuten weiter. Verbindest du dich in dieser Zeit neu, ist alles noch da.', last ? '' : reason, 'Neu verbinden', '');
        },
        end, files: dropped,
    };
};
