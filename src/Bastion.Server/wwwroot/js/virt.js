// Bastion RMM – Reiter Docker und Proxmox auf der Geräteseite (ab 0.22.0).
(() => {
    'use strict';
    const root = document.querySelector('[data-virt]');
    if (!root) return;
    const kind = root.dataset.virt, base = root.dataset.base, docker = kind === 'docker';
    const can = { control: root.dataset.canControl === '1', snapshots: root.dataset.canSnapshots === '1', console: root.dataset.canConsole === '1' };
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => root.querySelector(s);
    const rows = $('[data-live-rows]'), stateEl = $('[data-live-state]'), filter = $('[data-live-filter]');
    if (!rows) return;
    const links = docker ? null : window.bastionVmLinks(root);
    let items = [], busy = false;

    const fmtBytes = n => n == null || n < 0 ? '–' : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(0)} MB` : `${(n / 1073741824).toFixed(1).replace('.', bastionLang.comma)} GB`;
    const fmtTime = d => d ? new Date(d).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const fmtUptime = s => {
        if (!s) return '—';
        const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60);
        return d > 0 ? `${d} T ${h} h` : h > 0 ? `${h} h ${m} min` : `${m} min`;
    };
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; };
    const td = (text, cls) => el('td', cls, text ?? '—');
    const toast = (text, ok) => window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000);

    async function get(handler, params = {}) {
        const res = await fetch(`${base}?${new URLSearchParams({ handler, ...params })}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
        return res.json();
    }
    async function post(handler, params) {
        const res = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return res.json();
    }
    function iconButton(label, path, fn, cls = '') {
        const b = el('button', 'icon-button ' + cls);
        b.type = 'button'; b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', e => { e.stopPropagation(); fn(); });
        return b;
    }
    const Icons = {
        console: 'M3 4h18v12H3zM8 20h8M12 16v4',
        start: 'M8 5v14l11-7z', shutdown: 'M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0', stop: 'M7 7h10v10H7z', pause: 'M8 5h3v14H8zM13 5h3v14h-3z',
        restart: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', logs: 'M5 4h14v16H5zM8 8h8M8 12h8M8 16h5', snap: 'M4 8h3l2-3h6l2 3h3v11H4zM12 17a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7z',
        restore: 'M4 12a8 8 0 1 0 2.3-5.7M4 4v5h5', trash: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
    };
    // Normal ist nach dem Namen oder der ID. Alles andere sortiert der Spaltenkopf, siehe sort.js.
    const usual = list => list.slice().sort((a, b) => docker ? String(a.name).localeCompare(String(b.name), bastionLang.numbers, { sensitivity: 'base', numeric: true }) : a.vmId - b.vmId);
    window.bastionSort.values(rows.closest('table'), (x, key) => key === 'uptime' ? x.uptime || null : x[key] ?? '', { uptime: 'dur' });
    const title = (text, shown) => $('[data-live-title]').textContent = `${text} (${shown}${shown !== items.length ? ` von ${items.length}` : ''})`;
    filter.addEventListener('input', () => render());
    $('[data-virt-status]').addEventListener('change', () => render());

    // ---------- Dialog mit Einzelheiten (Agent ab 0.68.0) ----------
    const facts = (target, pairs) => target.replaceChildren(...pairs.filter(p => p[1] !== undefined).flatMap(([k, v]) => [el('dt', '', k), el('dd', '', v ?? '—')]));
    const lines = (list, cls = 'mono fine lines') => { const c = el('td', cls); if (list.length) c.append(...list.map(t => el('span', '', t))); else c.textContent = '—'; return c; };
    const fill = (target, list, cols, empty, row) => target.replaceChildren(...(list.length ? list.map(x => { const tr = el('tr'); tr.sortItem = x; tr.append(...row(x)); return tr; })
        : [Object.assign(el('tr'), {})].map(tr => { tr.append(Object.assign(td(empty, 'muted'), { colSpan: cols })); return tr; })));
    const percent = n => `${n.toFixed(1).replace('.', bastionLang.comma)} %`;
    // Die Knöpfe der Zeile noch einmal, mit Beschriftung.
    const labeled = buttons => buttons.map(b => { b.classList.add('labeled'); b.append(el('span', '', b.dataset.tip)); return b; });
    const detail = root.querySelector(docker ? '[data-detail-dialog]' : '[data-snap-dialog]'), D = s => detail.querySelector(`[data-detail-${s}]`);
    let shown = null;
    function openDetail(item) {
        shown = item;
        D('overview').hidden = true; D('loading').hidden = false;
        if (!detail.open) detail.showModal();
        loadDetail();
    }
    async function loadDetail() {
        const item = shown;
        if (!item) return;
        D('loading').textContent = 'Lade …';
        let r;
        try { r = docker ? await get('Container', { container: item.id }) : await get('Guest', { guest: item.id, node: item.node }); } catch (e) { r = { ok: false, message: e.message }; }
        if (shown !== item) return;
        D('loading').textContent = r.at ? `Gerät offline, Stand der Inventarisierung ${fmtTime(r.at)}` : r.message; D('loading').hidden = r.ok && !r.at; D('overview').hidden = !r.ok;
        if (r.ok) (docker ? showContainer : showGuest)(r.data);
    }
    function rowOpens(tr, act, item, open) {
        tr.classList.add('clickable'); tr.dataset.rowDetails = '';
        // Auch ein gesperrter Knopf soll die Zeile nicht öffnen.
        act.addEventListener('click', e => e.stopPropagation());
        tr.addEventListener('click', () => { if (!getSelection().toString()) open(item); });
    }

    // ---------- Docker ----------
    const CState = { running: ['Läuft', 'ok'], exited: ['Beendet', ''], paused: ['Angehalten', 'warn'], restarting: ['Startet neu', 'warn'], created: ['Angelegt', ''], dead: ['Tot', 'bad'], removing: ['Wird entfernt', 'warn'] };
    const HealthText = { healthy: ['gesund', 'ok'], unhealthy: ['ungesund', 'bad'], starting: ['prüft …', 'warn'] };
    function containerButtons(c) {
        const list = [];
        if (can.control) {
            const add = (op, label, icon, enabled, cls) => { if (!window.bastionMay('docker.control.' + (op === 'start' || op === 'unpause' ? 'start' : 'stop'))) return; const b = iconButton(label, icon, () => containerOp(c, op), cls); b.disabled = !enabled || stand.offline; list.push(b); };
            const s = c.state;
            add(s === 'paused' ? 'unpause' : 'start', s === 'paused' ? 'Fortsetzen' : 'Starten', Icons.start, ['exited', 'created', 'paused', 'dead'].includes(s));
            add('stop', 'Stoppen', Icons.stop, ['running', 'restarting', 'paused'].includes(s), 'danger');
            add('restart', 'Neu starten', Icons.restart, s === 'running' || s === 'restarting');
            add('pause', 'Anhalten', Icons.pause, s === 'running');
        }
        const logsButton = iconButton('Logs', Icons.logs, () => openLogs(c)); logsButton.disabled = stand.offline; list.push(logsButton);
        return list;
    }
    const Restart = { no: 'Nie', always: 'Immer', 'unless-stopped': 'Immer, außer von Hand gestoppt', 'on-failure': 'Bei Fehler' };
    const Mount = { volume: 'Volume', bind: 'Ordner', tmpfs: 'Arbeitsspeicher' };
    function openContainer(c) {
        detail.querySelector('[data-detail-title]').textContent = c.name;
        containerHead(c); openDetail(c);
    }
    function containerHead(c) {
        const [label, cls] = CState[c.state] || [c.state, ''];
        D('state').className = 'badge ' + cls; D('state').textContent = label;
        D('actions').replaceChildren(...labeled(containerButtons(c)));
    }
    function showContainer(x) {
        const run = x.state === 'running', since = t => fmtUptime((Date.now() - new Date(t)) / 1000);
        facts(D('system'), [['Image', x.image], ['Image-ID', x.imageId], ['Container-ID', x.id], ['Rechnername', x.hostName], ['Compose-Projekt', x.project ?? undefined], ['Compose-Dienst', x.service ?? undefined], ['Erstellt', fmtTime(x.created)], ['Privilegiert', x.privileged ? 'Ja' : 'Nein']]);
        facts(D('run'), [['Zustand', x.health && HealthText[x.health] ? HealthText[x.health][0] : undefined], ['Laufzeit', run && x.started ? since(x.started) : '—'], ['Gestartet', fmtTime(x.started)],
            ['Beendet', run ? undefined : fmtTime(x.finished)], ['Exit-Code', run || !x.finished ? undefined : `${x.exitCode}${x.outOfMemory ? ' (Arbeitsspeicher voll)' : ''}`],
            ['Neustartregel', (Restart[x.restart] || x.restart) + (x.restart === 'on-failure' && x.restartMax ? `, höchstens ${x.restartMax}×` : '')], ['Neustarts', String(x.restarts)]]);
        facts(D('cpu'), [['CPU', x.cpuPercent != null ? percent(x.cpuPercent) : '—'], ['CPU-Grenze', x.cpuLimit ? `${String(x.cpuLimit).replace('.', bastionLang.comma)} Kerne` : 'Keine'],
            ['Arbeitsspeicher', x.memoryBytes != null ? fmtBytes(x.memoryBytes) : '—'], ['Verfügbar', x.memoryLimit ? fmtBytes(x.memoryLimit) : 'Unbegrenzt']]);
        fill(D('net'), x.networks, 4, x.networkMode === 'host' ? 'Nutzt das Netzwerk des Geräts direkt' : 'Kein Netzwerk', n => [td(n.name), lines([n.ip, n.ip6].filter(Boolean)), td(n.gateway, 'mono fine'), td(n.mac, 'mono fine')]);
        D('ports').textContent = x.ports.join(', ') || '—';
        fill(D('mounts'), x.mounts, 4, 'Keine Volumes', m => [td(m.source || null, 'mono fine sw-path'), td(m.target, 'mono fine sw-path'), td(Mount[m.type] || m.type), td(m.writable ? 'Lesen und schreiben' : 'Nur lesen')]);
        D('env').textContent = x.env.length ? `${x.env.join(', ')}. Werte zeigt Bastion nicht, sie enthalten oft Kennwörter.` : 'Keine';
        D('env').classList.toggle('muted', !x.env.length);
    }
    async function containerOp(c, op) {
        const text = { stop: `Container „${c.name}“ stoppen?`, restart: `Container „${c.name}“ neu starten?`, pause: `Container „${c.name}“ anhalten?` }[op];
        if (text && !await bastionConfirm(text)) return;
        setState(`${c.name}: ${{ start: 'startet', stop: 'wird gestoppt', restart: 'startet neu', pause: 'wird angehalten', unpause: 'wird fortgesetzt' }[op]} …`, 'maint');
        const r = await post('Container', { container: c.id, op, name: c.name });
        toast(r.message, r.ok);
        await load(true);
        refreshDetail();
    }
    // Nach einer Aktion im Dialog: Knöpfe und Angaben auf den neuen Stand bringen.
    function refreshDetail() {
        if (!detail.open || !shown) return;
        const now = items.find(i => i.id === shown.id && i.node === shown.node);
        if (!now) { detail.close(); return; }
        shown = now;
        if (docker) containerHead(now); else guestHead(now);
        loadDetail();
    }
    function renderContainers() {
        const q = filter.value.trim().toLowerCase(), st = $('[data-virt-status]').value;
        let list = items;
        if (q) list = list.filter(c => [c.name, c.image, c.project, c.id].some(v => (v || '').toLowerCase().includes(q)));
        list = list.filter(c => window.bastionPick.has(st, c.state));
        title('Container', list.length);
        rows.replaceChildren(...usual(list).map(c => {
            const tr = el('tr');
            tr.sortItem = c;
            const name = el('td');
            name.append(el('span', 'sw-name', c.name));
            if (c.project) name.append(' ', el('span', 'badge info', c.project));
            name.append(el('span', 'muted fine mono sw-path', c.id));
            const [label, cls] = CState[c.state] || [c.state, ''];
            const st = el('td'); st.append(el('span', 'badge ' + cls, label));
            if (c.health && HealthText[c.health]) st.append(' ', el('span', 'badge ' + HealthText[c.health][1], HealthText[c.health][0]));
            st.title = c.status;
            const ports = el('td', 'mono fine lines');
            if (c.ports.length) c.ports.forEach(p => ports.append(el('span', '', p))); else ports.textContent = '—';
            const mem = c.memoryBytes != null ? fmtBytes(c.memoryBytes) + (c.memoryLimit ? ` / ${fmtBytes(c.memoryLimit)}` : '') : '—';
            const act = el('td', 'live-actions');
            act.append(...containerButtons(c));
            rowOpens(tr, act, c, openContainer);
            tr.append(name, st, td(c.image, 'mono fine'), ports, td(c.cpuPercent != null ? `${c.cpuPercent.toFixed(1).replace('.', bastionLang.comma)} %` : '—', 'num'),
                td(mem, 'num'), td(fmtTime(c.created), 'muted'), act);
            return tr;
        }));
    }
    if (docker) {
        detail.querySelector('[data-close-dialog]').addEventListener('click', () => detail.close());
        detail.addEventListener('click', e => { if (e.target === detail) detail.close(); });
        detail.addEventListener('close', () => { shown = null; });
        detail.querySelector('[data-detail-refresh]').addEventListener('click', loadDetail);
    }
    // Logs
    const logs = root.querySelector('[data-logs-dialog]');
    let logsOf = null, follow = null;
    async function loadLogs() {
        if (!logsOf) return;
        const pre = logs.querySelector('[data-logs-text]');
        const atEnd = pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 20;
        try {
            const r = await get('ContainerLogs', { container: logsOf.id, tail: logs.querySelector('[data-logs-tail]').value });
            pre.textContent = r.ok ? (r.data || '(keine Ausgabe)') : r.message;
        } catch (e) { pre.textContent = e.message; }
        if (atEnd) pre.scrollTop = pre.scrollHeight;
    }
    function openLogs(c) {
        logsOf = c;
        logs.querySelector('[data-logs-title]').textContent = `Logs: ${c.name}`;
        logs.querySelector('[data-logs-text]').textContent = 'Lade …';
        logs.showModal();
        loadLogs().then(() => { const pre = logs.querySelector('[data-logs-text]'); pre.scrollTop = pre.scrollHeight; });
    }
    if (logs) {
        logs.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => logs.close()));
        logs.addEventListener('click', e => { if (e.target === logs) logs.close(); });
        logs.addEventListener('close', () => { clearInterval(follow); follow = null; logs.querySelector('[data-logs-follow]').checked = false; });
        logs.querySelector('[data-logs-refresh]').addEventListener('click', loadLogs);
        logs.querySelector('[data-logs-tail]').addEventListener('change', loadLogs);
        logs.querySelector('[data-logs-follow]').addEventListener('change', e => {
            clearInterval(follow); follow = e.target.checked ? setInterval(loadLogs, 3000) : null;
        });
    }

    // ---------- Proxmox ----------
    const GState = { running: ['Läuft', 'ok'], stopped: ['Aus', ''], paused: ['Angehalten', 'warn'], suspended: ['Angehalten', 'warn'] };
    const GOp = { start: 'startet', shutdown: 'fährt herunter', stop: 'wird ausgeschaltet', reboot: 'startet neu', suspend: 'wird angehalten', resume: 'wird fortgesetzt' };
    function guestButtons(g) {
        const list = [];
        if (can.control && !g.template) {
            const Need = { start: 'start', resume: 'start', stop: 'kill' };
            const add = (op, label, icon, enabled, cls) => { if (!window.bastionMay('proxmox.control.' + (Need[op] ?? 'stop'))) return; const b = iconButton(label, icon, () => guestOp(g, op), cls); b.disabled = !enabled || !!g.lock || stand.offline; list.push(b); };
            const s = g.status;
            add(s === 'paused' ? 'resume' : 'start', s === 'paused' ? 'Fortsetzen' : 'Starten', Icons.start, s === 'stopped' || s === 'paused');
            add('shutdown', 'Herunterfahren', Icons.shutdown, s === 'running');
            add('stop', 'Ausschalten', Icons.stop, s === 'running' || s === 'paused', 'danger');
            add('reboot', 'Neu starten', Icons.restart, s === 'running');
            add('suspend', 'Anhalten', Icons.pause, s === 'running');
        }
        if (can.console && !g.template) {
            const b = iconButton('Konsole', Icons.console, () => openConsole(g));
            b.disabled = g.status !== 'running' || stand.offline;
            list.push(b);
        }
        return list;
    }
    // Konsole im eigenen Fenster: VMs über noVNC, Container (LXC) als Terminal (pct enter).
    function openConsole(g) {
        const lxc = g.type === 'lxc';
        const target = `bastion-console-${base.split('/').pop().replaceAll('-', '')}-${g.vmId}`;
        const fields = lxc ? { ct2: g.vmId, name: g.name } : { guest: g.id, node: g.node, name: g.name };
        bastionPopup.post(base.split('/').pop(), undefined, lxc ? `${base}/shell` : `${base}/console`, target, lxc ? '1100x700' : '1280x860', fields);
    }
    async function guestOp(g, op, extra = {}) {
        const text = {
            shutdown: `„${g.name}“ (${g.vmId}) herunterfahren?`,
            stop: `„${g.name}“ (${g.vmId}) ausschalten? Das ist wie Stecker ziehen, nicht gespeicherte Daten gehen verloren.`,
            reboot: `„${g.name}“ (${g.vmId}) neu starten?`,
            rollback: `„${g.name}“ auf Snapshot „${extra.name}“ zurücksetzen? Alle Änderungen seit dem Snapshot gehen verloren.`,
            delsnapshot: `Snapshot „${extra.name}“ von „${g.name}“ löschen?`,
        }[op];
        if (text && !await bastionConfirm(text)) return null;
        if (GOp[op]) setState(`${g.name}: ${GOp[op]} …`, 'maint');
        const r = await post('Guest', { guest: g.id, node: g.node, op, guestName: g.name, ...extra });
        toast(r.message, r.ok);
        load(true).then(refreshDetail);
        return r;
    }
    function renderGuests() {
        const q = filter.value.trim().toLowerCase(), st = $('[data-virt-status]').value;
        let list = items;
        if (q) list = list.filter(g => [g.name, String(g.vmId), g.tags, g.node].some(v => (v || '').toLowerCase().includes(q)));
        list = list.filter(g => window.bastionPick.has(st, [g.type, g.status]));
        title('VMs und Container', list.length);
        rows.replaceChildren(...usual(list).map(g => {
            const tr = el('tr');
            tr.sortItem = g;
            const name = el('td');
            name.append(el('span', 'sw-name', g.name));
            if (g.template) name.append(' ', el('span', 'badge', 'Vorlage'));
            if (g.lock) name.append(' ', el('span', 'badge warn', `gesperrt: ${g.lock}`));
            (g.tags || '').split(/[;, ]/).filter(Boolean).forEach(t => name.append(' ', el('span', 'badge info', t)));
            const device = links.row(g.id, g.name);
            if (device) name.append(' ', device);
            const [label, cls] = GState[g.status] || [g.status, ''];
            const st = el('td'); st.append(el('span', 'badge ' + cls, label));
            const type = el('td'); type.append(el('span', 'badge ' + (g.type === 'qemu' ? 'brand' : 'dark'), g.type === 'qemu' ? 'VM' : 'LXC'));
            const run = g.status === 'running';
            const act = el('td', 'live-actions');
            act.append(...guestButtons(g), iconButton('Snapshots', Icons.snap, () => openGuest(g, 'snapshots')));
            rowOpens(tr, act, g, x => openGuest(x, 'overview'));
            tr.append(td(String(g.vmId), 'num mono'), name, type, td(g.node, 'muted'), st,
                window.bastionSnaps.count(g.snapshots, () => openGuest(g, 'snapshots'), 'Die Anzahl meldet der Agent ab Version 0.84.0.'),
                td(run ? `${g.cpu.toFixed(1).replace('.', bastionLang.comma)} % von ${g.cpus}` : `${g.cpus} vCPU`, 'num'),
                td(run ? `${fmtBytes(g.mem)} / ${fmtBytes(g.maxMem)}` : fmtBytes(g.maxMem), 'num'),
                td(g.maxDisk ? fmtBytes(g.maxDisk) : '—', 'num'), td(run ? fmtUptime(g.uptime) : '—', 'num muted'), act);
            return tr;
        }));
    }
    // Snapshots
    const snaps = root.querySelector('[data-snap-dialog]');
    let snapOf = null;
    async function loadSnapshots() {
        const body = snaps.querySelector('[data-snap-rows]'), of = snapOf;
        body.replaceChildren(Object.assign(el('tr'), { innerHTML: '<td colspan="5" class="muted">Lade …</td>' }));
        let r;
        try { r = await get('Snapshots', { guest: snapOf.id, node: snapOf.node }); } catch (e) { r = { ok: false, message: e.message }; }
        if (snapOf !== of && snapOf?.id !== of.id) return;
        detail.querySelector('[data-detail-tab=snapshots]').textContent = r.ok ? `Snapshots (${(r.data || []).length})` : 'Snapshots';
        if (!r.ok) { body.replaceChildren(Object.assign(el('tr'), { innerHTML: '' })); body.firstChild.append(Object.assign(td(r.message, 'muted'), { colSpan: 5 })); return; }
        const list = r.data || [], row = items.find(g => g.id === of.id);
        if (row && row.snapshots !== list.length) { row.snapshots = list.length; render(); }
        if (!list.length) { const tr = el('tr'); tr.append(Object.assign(td('Keine Snapshots.', 'muted'), { colSpan: 5 })); body.replaceChildren(tr); return; }
        body.replaceChildren(...window.bastionSnaps.rows(list, { id: s => s.name, parent: s => s.parent, time: s => s.time }).map(entry => {
            const s = entry.item;
            if (!s) return window.bastionSnaps.now(entry, 5);
            const tr = el('tr');
            tr.sortItem = s;
            const act = el('td', 'live-actions');
            if (can.snapshots) {
                act.append(window.bastionNeed('proxmox.snapshots.restore', iconButton('Zurücksetzen', Icons.restore, async () => { const res = await guestOp(snapOf, 'rollback', { name: s.name }); if (res) loadSnapshots(); })));
                act.append(window.bastionNeed('proxmox.snapshots.delete', iconButton('Löschen', Icons.trash, async () => { const res = await guestOp(snapOf, 'delsnapshot', { name: s.name }); if (res) setTimeout(loadSnapshots, 1500); }, 'danger')));
                act.querySelectorAll('button').forEach(b => { b.disabled = stand.offline; });
            }
            tr.append(window.bastionSnaps.cell(entry, s.name), td(fmtTime(s.time), 'muted'), td(s.description, 'muted'), td(s.vmState ? 'ja' : '—'), act);
            return tr;
        }));
    }
    function showPane(name) {
        snaps.querySelectorAll('[data-detail-tab]').forEach(a => a.classList.toggle('active', a.dataset.detailTab === name));
        snaps.querySelectorAll('[data-detail-pane]').forEach(p => p.hidden = p.dataset.detailPane !== name);
    }
    function openGuest(g, pane) {
        snapOf = g;
        snaps.querySelector('[data-snap-title]').textContent = `${g.name} (${g.vmId})`;
        guestHead(g); showPane(pane); openDetail(g); loadSnapshots();
    }
    function guestHead(g) {
        const [label, cls] = GState[g.status] || [g.status, ''];
        D('state').className = 'badge ' + cls; D('state').textContent = label;
        D('actions').replaceChildren(...labeled(guestButtons(g)), links.button(g.id) || '');
    }
    function showGuest(x) {
        const run = x.status === 'running', vm = shown.type === 'qemu';
        facts(D('system'), [['Betriebssystem', x.os], ['Rechnername', x.hostName], ['Art', vm ? 'Virtuelle Maschine' : x.unprivileged ? 'Container (LXC)' : 'Container (LXC), privilegiert'], ['Knoten', shown.node],
            ['Laufzeit', run ? fmtUptime(x.uptime) : '—'], ['Maschinentyp', vm ? x.machine : undefined], ['Firmware', vm ? x.bios : undefined],
            ['Gast-Agent', vm ? { on: 'Eingeschaltet', off: 'Aus', silent: 'Antwortet nicht' }[x.guestAgent] : undefined], ['Startet mit dem Host', x.autoStart ? 'Ja' : 'Nein']]);
        facts(D('cpu'), [['Virtuelle Prozessoren', String(x.cpus)], ['Aufteilung', x.cpuLayout ?? undefined], ['Typ', x.cpuType ?? undefined], ['Auslastung', run ? percent(x.cpu) : '—']]);
        facts(D('mem'), [['Zugewiesen', fmtBytes(x.maxMem)], ['Belegt', run ? fmtBytes(x.mem) : '—'],
            ['Dynamisch (Ballooning)', !vm ? undefined : x.memoryMin === 0 ? 'Aus' : x.memoryMin && x.memoryMin < x.maxMem ? `Ab ${fmtBytes(x.memoryMin)}` : 'Fester Wert'], ['Swap', vm ? undefined : fmtBytes(x.swap)]]);
        // Eine durchgereichte Karte gehört ganz der VM: Der Host kennt nur Anschluss und Namen, Adresse und MAC sieht erst das System darin.
        const passed = x.passthrough ?? [], cards = passed.filter(p => p.kind === 'network'), rest = passed.filter(p => p.kind !== 'network');
        fill(D('net'), [...x.network, ...cards], 5, 'Keine Netzwerkkarten', n => n.slot ? [td(`${n.slot} (${n.name || n.address})`), td('Durchgereicht'), td('—'), td('—'), td('—')]
            : [td(n.name), td(n.switch), lines(n.addresses), td(n.mac, 'mono fine'), td(n.vlan != null ? String(n.vlan) : '—')]);
        if (vm) {
            D('passed-box').hidden = !rest.length;
            fill(D('passed'), rest, 4, '', p => [td(p.name || 'Unbekannt'), td(p.slot), td({ display: 'Grafikkarte', storage: 'Speicher-Controller', usb: 'USB-Controller', audio: 'Ton' }[p.kind] || 'Sonstiges'), td(p.address, 'mono fine')]);
        } else if (D('passed-box')) D('passed-box').hidden = true;
        fill(D('disks'), x.disks, 5, 'Keine Festplatten', d => [td(d.path, 'mono fine sw-path'), td(d.controller), td([d.format, d.type].filter(Boolean).join(' · ') || '—'), td(d.size ? fmtBytes(d.size) : '—', 'num'), td(d.used ? fmtBytes(d.used) : '—', 'num')]);
    }
    if (snaps) {
        snaps.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => snaps.close()));
        snaps.addEventListener('click', e => { if (e.target === snaps) snaps.close(); });
        snaps.querySelector('[data-snap-refresh]').addEventListener('click', () => { loadDetail(); loadSnapshots(); });
        snaps.addEventListener('close', () => { shown = null; });
        snaps.querySelectorAll('[data-detail-tab]').forEach(a => a.addEventListener('click', e => { e.preventDefault(); showPane(a.dataset.detailTab); }));
        snaps.querySelector('[data-snap-form]')?.addEventListener('submit', async e => {
            e.preventDefault();
            const btn = e.target.querySelector('button'); btn.disabled = true;
            const r = await guestOp(snapOf, 'snapshot', { name: snaps.querySelector('[data-snap-name]').value.trim(), description: snaps.querySelector('[data-snap-desc]').value.trim() });
            btn.disabled = false;
            if (r?.ok) { e.target.reset(); setTimeout(loadSnapshots, 2000); }
        });
    }

    // ---------- Laden ----------
    async function load(refresh = false) {
        if (busy) return;
        busy = true;
        try {
            const r = await get(docker ? 'Containers' : 'Guests', refresh ? { refresh: '1' } : {});
            if (!stand.show(r)) return;
            items = r.data || [];
            render();
            links?.open(items, g => openGuest(g, 'overview'));
        } catch (e) { setState(e.message, ''); }
        finally { busy = false; }
    }
    function render() { if (docker) renderContainers(); else renderGuests(); }
    const stand = window.bastionStand({ root, setState, load, every: 10000 });
    load();
})();
