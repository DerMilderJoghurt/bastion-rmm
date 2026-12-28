// Bastion RMM – Dateiübertragung im Fernwartungsfenster. Nutzt einen eigenen Dateikanal (Protokoll wie der Dateibrowser,
// RemoteFilesProtocol). Stellt window.bastionRemoteFiles bereit (Upload aus Strg+V in remote.js).
(() => {
    'use strict';
    const root = document.querySelector('[data-remote]');
    const panel = document.querySelector('[data-remote-files]');
    if (!root || !panel) return;
    const canUpload = panel.dataset.canUpload === '1';
    const $ = s => panel.querySelector(s);
    const list = $('[data-rf-list]'), pathInput = $('[data-rf-path]'), transfers = $('[data-rf-transfers]');
    let ws = null, ready = null, current = '', home = '', sep = '\\', entries = [];

    const fmtSize = n => n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(1).replace('.', bastionLang.comma)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1).replace('.', bastionLang.comma)} MB` : `${(n / 1073741824).toFixed(2).replace('.', bastionLang.comma)} GB`;
    const link = window.bastionFiles.channel(() => ws), request = link.request;
    const moves = window.bastionFiles.transfers(transfers, link, { folders: panel.dataset.folders === '1', foldersHint: panel.dataset.foldersHint, size: fmtSize });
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
            ws.onmessage = link.receive;
            await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = () => reject(new Error('Dateikanal nicht erreichbar.')); });
            ws.onclose = () => { ready = null; link.drop('Verbindung beendet.'); };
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

    // ---- Übertragungen, siehe file-transfer.js ----
    function note(text, ok) { moves.row(text).finish(ok ? 'fertig' : 'Fehler', ok); }

    async function download(path, name, size) {
        if (size > 2 * 1073741824) { note('Über 2 GB geht im Browser nicht', false); return; }
        await moves.download('download', { path }, name, size);
    }

    /** @param pick Dateien oder ein Fund aus bastionFiles.dropped und picked. */
    async function upload(pick) {
        if (!canUpload) { toast('Für das Hochladen fehlt das Recht „Dateien: Dateien hochladen“.'); return; }
        if (Array.isArray(pick)) pick = window.bastionFiles.loose(pick);
        open(true);
        try {
            await connect();
            const dir = current || home;
            const r = await moves.upload(pick, { dir, known: name => entries.some(e => e.name.toLowerCase() === name.toLowerCase()) });
            if (!r) return;
            navigate(dir);
            if (r.done) toast(pick.files.length === 1 ? `„${pick.files[0].file.name}“ auf das Gerät kopiert` : `${window.bastionFiles.files(r.done)} auf das Gerät kopiert`);
        } catch (e) { note(e.message, false); }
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
    $('[data-rf-upload]')?.addEventListener('change', ev => { upload(window.bastionFiles.picked(ev.target.files)); ev.target.value = ''; });
    $('[data-rf-upload-folder]')?.addEventListener('change', ev => { upload(window.bastionFiles.picked(ev.target.files)); ev.target.value = ''; });

    // Ziehen und Ablegen auf das Bild
    const stage = document.querySelector('[data-remote-stage]'), zone = document.querySelector('[data-remote-dropzone]');
    if (canUpload && stage && zone) {
        stage.addEventListener('dragover', ev => { if ([...ev.dataTransfer.types].includes('Files')) { ev.preventDefault(); zone.hidden = false; } });
        stage.addEventListener('dragleave', ev => { if (!stage.contains(ev.relatedTarget)) zone.hidden = true; });
        stage.addEventListener('drop', async ev => {
            ev.preventDefault(); zone.hidden = true;
            if (ev.dataTransfer.files.length) upload(await window.bastionFiles.dropped(ev.dataTransfer));
        });
    }
    window.bastionRemoteFiles = { canUpload, upload };
})();
