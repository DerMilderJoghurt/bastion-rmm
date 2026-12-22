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
    let items = [], sort = docker ? { key: 'name', dir: 1 } : { key: 'vmId', dir: 1 }, busy = false;
    const NumKeys = ['cpuPercent', 'memoryBytes', 'vmId', 'cpu', 'mem', 'maxDisk', 'uptime'];

    const fmtBytes = n => n == null || n < 0 ? '–' : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(0)} MB` : `${(n / 1073741824).toFixed(1).replace('.', ',')} GB`;
    const fmtTime = d => d ? new Date(d).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const fmtUptime = s => {
        if (!s) return '—';
        const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60);
        return d > 0 ? `${d} T ${h} h` : h > 0 ? `${h} h ${m} min` : `${m} min`;
    };
    const setState = (text, cls) => { stateEl.textContent = text; stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; };
    const td = (text, cls) => el('td', cls, text ?? '—');
    const toast = (text, ok) => window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000);

    async function get(handler, params = {}) {
        const res = await fetch(`${base}?${new URLSearchParams({ handler, ...params })}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
        return res.json();
    }
    async function post(handler, params) {
        const res = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
        if (!res.ok) return { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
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
    function sortBy(list) {
        const { key, dir } = sort;
        return list.slice().sort((a, b) => {
            const x = a[key] ?? (NumKeys.includes(key) ? -1 : ''), y = b[key] ?? (NumKeys.includes(key) ? -1 : '');
            return (typeof x === 'number' && typeof y === 'number' ? x - y : String(x).localeCompare(String(y), 'de', { sensitivity: 'base', numeric: true })) * dir;
        });
    }
    root.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
        const key = th.dataset.sort;
        sort = sort.key === key ? { key, dir: -sort.dir } : { key, dir: NumKeys.includes(key) && key !== 'vmId' ? -1 : 1 };
        render();
    }));
    const markSort = () => root.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === sort.key ? (sort.dir > 0 ? 'asc' : 'desc') : '');
    const title = (text, shown) => $('[data-live-title]').textContent = `${text} (${shown}${shown !== items.length ? ` von ${items.length}` : ''})`;
    filter.addEventListener('input', () => render());
    $('[data-virt-status]').addEventListener('change', () => render());
    $('[data-live-refresh]').addEventListener('click', () => load());

    // ---------- Docker ----------
    const CState = { running: ['Läuft', 'ok'], exited: ['Beendet', ''], paused: ['Angehalten', 'warn'], restarting: ['Startet neu', 'warn'], created: ['Angelegt', ''], dead: ['Tot', 'bad'], removing: ['Wird entfernt', 'warn'] };
    const HealthText = { healthy: ['gesund', 'ok'], unhealthy: ['ungesund', 'bad'], starting: ['prüft …', 'warn'] };
    function containerButtons(c) {
        const list = [];
        if (can.control) {
            const add = (op, label, icon, enabled, cls) => { const b = iconButton(label, icon, () => containerOp(c, op), cls); b.disabled = !enabled; list.push(b); };
            const s = c.state;
            add(s === 'paused' ? 'unpause' : 'start', s === 'paused' ? 'Fortsetzen' : 'Starten', Icons.start, ['exited', 'created', 'paused', 'dead'].includes(s));
            add('stop', 'Stoppen', Icons.stop, ['running', 'restarting', 'paused'].includes(s), 'danger');
            add('restart', 'Neu starten', Icons.restart, s === 'running' || s === 'restarting');
            add('pause', 'Anhalten', Icons.pause, s === 'running');
        }
        list.push(iconButton('Logs', Icons.logs, () => openLogs(c)));
        return list;
    }
    async function containerOp(c, op) {
        const text = { stop: `Container „${c.name}“ stoppen?`, restart: `Container „${c.name}“ neu starten?`, pause: `Container „${c.name}“ anhalten?` }[op];
        if (text && !await bastionConfirm(text)) return;
        setState(`${c.name}: ${{ start: 'startet', stop: 'wird gestoppt', restart: 'startet neu', pause: 'wird angehalten', unpause: 'wird fortgesetzt' }[op]} …`, 'maint');
        const r = await post('Container', { container: c.id, op, name: c.name });
        toast(r.message, r.ok);
        await load();
    }
    function renderContainers() {
        const q = filter.value.trim().toLowerCase(), st = $('[data-virt-status]').value;
        let list = items;
        if (q) list = list.filter(c => [c.name, c.image, c.project, c.id].some(v => (v || '').toLowerCase().includes(q)));
        if (st) list = list.filter(c => c.state === st);
        title('Container', list.length);
        rows.replaceChildren(...sortBy(list).map(c => {
            const tr = el('tr');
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
            tr.append(name, st, td(c.image, 'mono fine'), ports, td(c.cpuPercent != null ? `${c.cpuPercent.toFixed(1).replace('.', ',')} %` : '—', 'num'),
                td(mem, 'num'), td(fmtTime(c.created), 'muted'), act);
            return tr;
        }));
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
            const add = (op, label, icon, enabled, cls) => { const b = iconButton(label, icon, () => guestOp(g, op), cls); b.disabled = !enabled || !!g.lock; list.push(b); };
            const s = g.status;
            add(s === 'paused' ? 'resume' : 'start', s === 'paused' ? 'Fortsetzen' : 'Starten', Icons.start, s === 'stopped' || s === 'paused');
            add('shutdown', 'Herunterfahren', Icons.shutdown, s === 'running');
            add('stop', 'Ausschalten', Icons.stop, s === 'running' || s === 'paused', 'danger');
            add('reboot', 'Neu starten', Icons.restart, s === 'running');
            add('suspend', 'Anhalten', Icons.pause, s === 'running');
        }
        if (can.console && !g.template) {
            const b = iconButton('Konsole', Icons.console, () => openConsole(g));
            b.disabled = g.status !== 'running';
            list.push(b);
        }
        list.push(iconButton('Snapshots', Icons.snap, () => openSnapshots(g)));
        return list;
    }
    // Konsole im eigenen Fenster: VMs über noVNC, Container (LXC) als Terminal (pct enter).
    function openConsole(g) {
        const lxc = g.type === 'lxc';
        const target = `bastion-console-${base.split('/').pop().replaceAll('-', '')}-${g.vmId}`;
        const [pw, ph] = lxc ? [1100, 700] : [1280, 860];
        const w = Math.min(screen.availWidth, pw), h = Math.min(screen.availHeight, ph);
        window.open('', target, `popup=yes,width=${w},height=${h},left=${Math.max(0, (screen.availWidth - w) / 2)},top=${Math.max(0, (screen.availHeight - h) / 2)}`)?.focus();
        const f = document.createElement('form');
        f.method = 'post'; f.target = target; f.action = lxc ? `${base}/shell` : `${base}/console`; f.hidden = true;
        const fields = lxc ? { ct2: g.vmId, name: g.name } : { guest: g.id, node: g.node, name: g.name };
        for (const [k, v] of Object.entries({ ...fields, __RequestVerificationToken: token })) {
            const i = document.createElement('input'); i.type = 'hidden'; i.name = k; i.value = v; f.append(i);
        }
        document.body.append(f); f.submit(); f.remove();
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
        load();
        return r;
    }
    function renderGuests() {
        const q = filter.value.trim().toLowerCase(), st = $('[data-virt-status]').value;
        let list = items;
        if (q) list = list.filter(g => [g.name, String(g.vmId), g.tags, g.node].some(v => (v || '').toLowerCase().includes(q)));
        if (st === 'qemu' || st === 'lxc') list = list.filter(g => g.type === st); else if (st) list = list.filter(g => g.status === st);
        title('VMs und Container', list.length);
        rows.replaceChildren(...sortBy(list).map(g => {
            const tr = el('tr');
            const name = el('td');
            name.append(el('span', 'sw-name', g.name));
            if (g.template) name.append(' ', el('span', 'badge', 'Vorlage'));
            if (g.lock) name.append(' ', el('span', 'badge warn', `gesperrt: ${g.lock}`));
            (g.tags || '').split(/[;, ]/).filter(Boolean).forEach(t => name.append(' ', el('span', 'badge info', t)));
            const [label, cls] = GState[g.status] || [g.status, ''];
            const st = el('td'); st.append(el('span', 'badge ' + cls, label));
            const type = el('td'); type.append(el('span', 'badge ' + (g.type === 'qemu' ? 'brand' : 'dark'), g.type === 'qemu' ? 'VM' : 'LXC'));
            const run = g.status === 'running';
            const act = el('td', 'live-actions');
            act.append(...guestButtons(g));
            tr.append(td(String(g.vmId), 'num mono'), name, type, td(g.node, 'muted'), st,
                td(run ? `${g.cpu.toFixed(1).replace('.', ',')} % von ${g.cpus}` : `${g.cpus} vCPU`, 'num'),
                td(run ? `${fmtBytes(g.mem)} / ${fmtBytes(g.maxMem)}` : fmtBytes(g.maxMem), 'num'),
                td(g.maxDisk ? fmtBytes(g.maxDisk) : '—', 'num'), td(run ? fmtUptime(g.uptime) : '—', 'num muted'), act);
            return tr;
        }));
    }
    // Snapshots
    const snaps = root.querySelector('[data-snap-dialog]');
    let snapOf = null;
    async function loadSnapshots() {
        const body = snaps.querySelector('[data-snap-rows]');
        body.replaceChildren(Object.assign(el('tr'), { innerHTML: '<td colspan="5" class="muted">Lade …</td>' }));
        let r;
        try { r = await get('Snapshots', { guest: snapOf.id, node: snapOf.node }); } catch (e) { r = { ok: false, message: e.message }; }
        if (!r.ok) { body.replaceChildren(Object.assign(el('tr'), { innerHTML: '' })); body.firstChild.append(Object.assign(td(r.message, 'muted'), { colSpan: 5 })); return; }
        const list = r.data || [];
        if (!list.length) { const tr = el('tr'); tr.append(Object.assign(td('Keine Snapshots.', 'muted'), { colSpan: 5 })); body.replaceChildren(tr); return; }
        body.replaceChildren(...list.map(s => {
            const tr = el('tr');
            const act = el('td', 'live-actions');
            if (can.snapshots) {
                act.append(iconButton('Zurücksetzen', Icons.restore, async () => { const res = await guestOp(snapOf, 'rollback', { name: s.name }); if (res) loadSnapshots(); }));
                act.append(iconButton('Löschen', Icons.trash, async () => { const res = await guestOp(snapOf, 'delsnapshot', { name: s.name }); if (res) setTimeout(loadSnapshots, 1500); }, 'danger'));
            }
            tr.append(td(s.name, 'sw-name'), td(fmtTime(s.time), 'muted'), td(s.description, 'muted'), td(s.vmState ? 'ja' : '—'), act);
            return tr;
        }));
    }
    function openSnapshots(g) {
        snapOf = g;
        snaps.querySelector('[data-snap-title]').textContent = `Snapshots: ${g.name} (${g.vmId})`;
        snaps.showModal();
        loadSnapshots();
    }
    if (snaps) {
        snaps.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => snaps.close()));
        snaps.addEventListener('click', e => { if (e.target === snaps) snaps.close(); });
        snaps.querySelector('[data-snap-refresh]').addEventListener('click', loadSnapshots);
        snaps.querySelector('[data-snap-form]')?.addEventListener('submit', async e => {
            e.preventDefault();
            const btn = e.target.querySelector('button'); btn.disabled = true;
            const r = await guestOp(snapOf, 'snapshot', { name: snaps.querySelector('[data-snap-name]').value.trim(), description: snaps.querySelector('[data-snap-desc]').value.trim() });
            btn.disabled = false;
            if (r?.ok) { e.target.reset(); setTimeout(loadSnapshots, 2000); }
        });
    }

    // ---------- Laden ----------
    async function load() {
        if (busy) return;
        busy = true;
        try {
            const r = await get(docker ? 'Containers' : 'Guests');
            if (!r.ok) { setState(r.message, ''); return; }
            items = r.data || [];
            setState(`Stand ${new Date().toLocaleTimeString('de-DE')}`, 'online');
            render();
        } catch (e) { setState(e.message, ''); }
        finally { busy = false; }
    }
    function render() { markSort(); if (docker) renderContainers(); else renderGuests(); }
    load();
    setInterval(() => { if (!document.hidden && !document.querySelector('dialog[open]')) load(); }, 10000);
})();
