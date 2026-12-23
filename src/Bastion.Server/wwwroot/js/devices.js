// Geräteübersicht (ab 0.26.0): Schnellfilter, Spaltenfilter, Suche, Sortierung, Seiten, Auswahl und Massenaktionen.
// Filter und Sortierung bleiben im Browser gespeichert, „Vorlagen“ speichern benannte Filter im Benutzerprofil (ab 0.41.0).
(() => {
    const root = document.querySelector('[data-devices]');
    if (!root) return;
    const $ = s => document.querySelector(s);
    const can = JSON.parse(root.dataset.can || '{}');
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const StateKey = 'bastion.devices.state', ViewsKey = 'bastion.devices.views';
    let rows = JSON.parse($('#devices-data').textContent || '[]');
    const selected = new Set();
    const Default = () => ({ quick: [], q: '', tag: '', sort: 'status', dir: 1, page: 1, cols: {} });
    let state = Object.assign(Default(), load(StateKey) || {});
    let tile = null; // Geräte hinter einer Kachel im Cockpit, siehe unten

    function load(key) { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } }
    // Mit einer Kachel aus dem Cockpit bleiben die eigenen Filter unberührt.
    function save() { if (tile) return; try { localStorage.setItem(StateKey, JSON.stringify({ ...state, page: 1 })); } catch { } }

    const statusOf = r => r.removing ? 'Wird entfernt' : r.maintenance ? 'Wartung' : r.state?.levelLabel ? `Offline (${r.state.levelLabel})` : r.state?.label ?? (r.online ? 'Online' : 'Offline');
    const text = {
        name: r => r.name, customer: r => r.customer || 'Nicht zugeordnet', site: r => r.site || '–', user: r => r.user || '–',
        class: r => r.class || '–', status: statusOf, os: r => r.os || '–', ip: r => r.ip || r.publicIp || '–', agent: r => r.agent || '–',
        seen: r => r.seen ? new Date(r.seen).toLocaleString('de-DE') : 'nie',
    };
    const sortKey = {
        status: r => (r.online ? 0 : 1) + (r.removing ? 3 : 0),
        seen: r => -(r.seen ? Date.parse(r.seen) : 0),
        ip: r => (r.ip || r.publicIp || '').split('.').map(n => n.padStart(3, '0')).join('.'),
        agent: r => (r.agent || '').split('.').map(n => n.padStart(5, '0')).join('.'),
    };
    // Spalten (ab 0.43.0): Auswahl und Reihenfolge im Benutzerprofil, eigene Felder kommen dazu.
    const colData = JSON.parse($('#devices-columns')?.textContent || '{}');
    const Base = [
        ['customer', 'Kunde', true], ['site', 'Standort', true], ['user', 'Letzter Benutzer', true], ['class', 'Klasse', true],
        ['status', 'Status', true], ['os', 'Betriebssystem', true], ['ip', 'IP-Adresse', false], ['agent', 'Agent', true], ['seen', 'Letzter Heartbeat', false],
    ];
    const Extra = [
        ['dns', 'DNS-Hostname', false], ['custNo', 'Kundennummer', true], ['contact', 'Ansprechpartner', true], ['manufacturer', 'Hersteller', true],
        ['kind', 'Netzwerkgerät-Kategorie', true], ['model', 'Modell', true], ['serial', 'Seriennummer', false], ['osVersion', 'OS-Version', true], ['osSupport', 'Ende der Unterstützung', true], ['cpu', 'CPU', true], ['ram', 'RAM', true, 'bytes'],
        ['mac', 'MAC-Adresse', false], ['domain', 'Domäne', true], ['created', 'Angelegt am', false, 'date'], ['boot', 'Systemstartzeit', false, 'date'],
        ['uptime', 'Betriebszeit', false, 'uptime'], ['reboot', 'Neustart benötigt', true], ['schedRestart', 'Geplanter Neustart', false, 'date'],
        ['health', 'Agent-Zustand', true], ['tags', 'Tags', true], ['notes', 'Notizen', false],
    ];
    const Cols = new Map();
    for (const [key, label, filter] of Base) Cols.set(key, { key, label, filter, group: 'Standard', base: true });
    for (const [key, label, filter, type] of Extra) Cols.set(key, { key, label, filter, type, group: 'Standard' });
    const TargetLabel = { customer: 'Kunde', site: 'Standort', device: 'Gerät' };
    for (const c of colData.custom || []) Cols.set(c.key, { key: c.key, label: c.name, filter: true, group: 'Eigene Felder · ' + c.category, target: TargetLabel[c.target] || '' });
    const DefaultCols = Base.map(b => b[0]);
    let columns = (colData.chosen || DefaultCols).filter(k => Cols.has(k));
    if (!columns.length) columns = [...DefaultCols];
    const fmtBytes = n => { const g = n / 1073741824; return g >= 1 ? `${g.toFixed(g >= 10 ? 0 : 1).replace('.', ',')} GB` : `${Math.round(n / 1048576)} MB`; };
    const fmtDate = v => new Date(v).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' });
    const uptimeOf = r => r.x?.boot && r.online ? Date.now() - Date.parse(r.x.boot) : null;
    const fmtUptime = ms => { const m = Math.floor(ms / 60000), d = Math.floor(m / 1440), h = Math.floor(m % 1440 / 60); return d ? `${d} T ${h} Std` : h ? `${h} Std ${m % 60} Min` : `${m % 60} Min`; };
    for (const c of Cols.values()) {
        if (c.base) continue;
        text[c.key] = c.type === 'date' ? (r => r.x?.[c.key] ? fmtDate(r.x[c.key]) : '–')
            : c.type === 'bytes' ? (r => r.x?.[c.key] ? fmtBytes(+r.x[c.key]) : '–')
            : c.type === 'uptime' ? (r => { const u = uptimeOf(r); return u == null ? '–' : fmtUptime(u); })
            : (r => r.x?.[c.key] ?? '–');
        if (c.type === 'date') sortKey[c.key] = r => r.x?.[c.key] ? Date.parse(r.x[c.key]) : Infinity;
        if (c.type === 'bytes') sortKey[c.key] = r => r.x?.[c.key] ? +r.x[c.key] : Infinity;
        if (c.type === 'uptime') sortKey[c.key] = r => uptimeOf(r) ?? Infinity;
    }
    const problem = r => r.outdated || r.problems > 0 || r.removing;
    const Quick = {
        workstation: r => r.class === 'Workstation', server: r => r.class === 'Server', network: r => !!r.net, online: r => r.online,
        fault: r => !!r.state?.fault, warning: r => !!r.state?.warning, problems: problem, maintenance: r => r.maintenance, updates: r => r.updates > 0, offline: r => !r.online && r.state?.key !== 'unknown',
    };
    const Classes = ['workstation', 'server', 'network'];
    // Sprung aus dem Cockpit: /?quick=server,offline setzt nur diese Schnellfilter.
    const fromUrl = new URLSearchParams(location.search).get('quick');
    if (fromUrl) {
        state = Object.assign(Default(), { quick: fromUrl.split(',').filter(q => Object.hasOwn(Quick, q)) });
        save();
        history.replaceState(null, '', location.pathname + location.search.replace(/[?&]quick=[^&]*/, '').replace(/^&/, '?'));
    }

    // Kachel im Cockpit: /?tile=<Kachel> zeigt genau die Geräte dahinter. Gilt nur für diesen Aufruf, nicht für die gespeicherten Filter.
    const tileKey = new URLSearchParams(location.search).get('tile');
    if (tileKey) tile = { title: '', ids: new Set() };
    if (tile) state = Default();
    const dropTile = () => { tile = null; history.replaceState(null, '', location.pathname); };

    function passes(r, skipCol) {
        if (tile && !tile.ids.has(r.id)) return false;
        // Mehrere Klassen gelten zusammen als „eine davon“, alle anderen Filter müssen zutreffen.
        const classes = Classes.filter(q => state.quick.includes(q));
        if (classes.length && !classes.some(q => Quick[q](r))) return false;
        for (const q of state.quick) if (!Classes.includes(q) && Object.hasOwn(Quick, q) && !Quick[q](r)) return false;
        if (state.tag && !r.tags.some(t => t.toLowerCase() === state.tag.toLowerCase())) return false;
        for (const [col, values] of Object.entries(state.cols)) {
            if (col === skipCol || !values?.length) continue;
            if (text[col] && !values.includes(text[col](r))) return false;
        }
        if (state.q) {
            const q = state.q.toLowerCase();
            const hay = [r.name, ...r.tags, r.publicIp, r.net?.kind, ...columns.map(k => text[k]?.(r))].filter(Boolean).join(' ').toLowerCase();
            if (!q.split(/\s+/).every(part => hay.includes(part))) return false;
        }
        return true;
    }
    function filtered() {
        const key = sortKey[state.sort] || (r => (text[state.sort] || text.name)(r).toLowerCase());
        return rows.filter(r => passes(r)).sort((a, b) => {
            const x = key(a), y = key(b);
            return (x < y ? -1 : x > y ? 1 : a.name.localeCompare(b.name, 'de', { sensitivity: 'base' })) * state.dir;
        });
    }

    function el(tag, cls, txt) { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; }
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

    const perPage = () => window.bastionPaging.size('devices');
    function render() {
        const list = filtered();
        // Schnellfilter-Zähler: Anzahl unter den übrigen Filtern.
        document.querySelectorAll('[data-quick]').forEach(b => {
            const q = b.dataset.quick;
            b.classList.toggle('active', state.quick.includes(q));
            if (q === 'offline') b.hidden = !state.quick.includes(q);
            if (q === 'network') b.hidden = !state.quick.includes(q) && !rows.some(Quick.network);
            if (q === 'warning') b.hidden = !state.quick.includes(q) && !rows.some(Quick.warning);
            b.querySelector('[data-count]').textContent = `(${rows.filter(Quick[q]).length})`;
        });
        const chip = $('[data-tile-chip]');
        chip.hidden = !tile?.title;
        if (tile) { chip.querySelector('[data-tile-name]').textContent = tile.title; chip.querySelector('[data-tile-count]').textContent = `(${rows.filter(r => tile.ids.has(r.id)).length})`; }
        $('[data-dev-q]').value = state.q;
        $('[data-dev-tag]').value = state.tag;
        document.querySelectorAll('th[data-col]').forEach(th => {
            th.classList.toggle('sorted', th.dataset.col === state.sort);
            th.dataset.dir = state.dir > 0 ? 'asc' : 'desc';
            th.classList.toggle('filtered', !!state.cols[th.dataset.col]?.length);
        });
        const per = perPage();
        const pages = Math.max(1, Math.ceil(list.length / per));
        state.page = Math.min(Math.max(1, state.page), pages);
        const start = (state.page - 1) * per;
        const page = list.slice(start, start + per);
        const body = $('[data-dev-rows]');
        body.textContent = '';
        if (!page.length) {
            const tr = el('tr'); const td = el('td', 'empty-row', rows.length ? 'Keine Geräte für diese Filter.' : 'Noch keine Geräte registriert.');
            td.colSpan = columns.length + 2; tr.append(td); body.append(tr);
        }
        for (const r of page) body.append(row(r));
        $('[data-dev-range]').textContent = list.length ? `${start + 1}–${start + page.length} von ${list.length}` : '0 von 0';
        pager(pages);
        const all = $('[data-sel-all]');
        all.checked = page.length > 0 && page.every(r => selected.has(r.id));
        all.indeterminate = !all.checked && page.some(r => selected.has(r.id));
        // Nicht mehr vorhandene Geräte aus der Auswahl nehmen.
        for (const id of [...selected]) if (!rows.some(r => r.id === id)) selected.delete(id);
        actions();
        const on = rows.filter(r => r.online).length;
        const label = $('[data-dev-summary]').textContent.split(' · ').slice(1).join(' · ');
        $('[data-dev-summary]').textContent = `${on} von ${rows.length} online` + (list.length !== rows.length ? ` · ${list.length} angezeigt` : '') + (label && !label.includes('angezeigt') ? ` · ${label}` : '');
        try { sessionStorage.setItem('bastion.devices.order', JSON.stringify(list.filter(r => !r.net).map(r => r.id).slice(0, 2000))); } catch { }
    }
    function row(r) {
        const tr = el('tr');
        tr.dataset.id = r.id;
        Object.assign(tr.dataset, { device: r.id, deviceName: r.name, deviceSite: r.site || '', devicePlatform: r.platform, deviceOnline: r.online ? '1' : '0', deviceActs: (r.acts || []).join(' ') });
        if (r.net) tr.dataset.deviceNet = JSON.stringify(r.net);
        if (selected.has(r.id)) tr.classList.add('selected');
        const sel = el('td', 'sel'); const cb = el('input'); cb.type = 'checkbox'; cb.checked = selected.has(r.id); cb.setAttribute('aria-label', `${r.name} markieren`);
        cb.addEventListener('change', () => { cb.checked ? selected.add(r.id) : selected.delete(r.id); tr.classList.toggle('selected', cb.checked); render(); });
        sel.append(cb); tr.append(sel);
        const name = el('td', 'host');
        const a = el('a', 'host-link'); a.href = r.net?.href ?? `/devices/${r.id}`;
        a.innerHTML = r.net ? `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${esc(r.net.icon)}" /></svg>` : r.class === 'Server'
            ? '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="4" y="4" width="16" height="7" rx="1.5" /><rect x="4" y="13" width="16" height="7" rx="1.5" /></svg>'
            : '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8 20h8M12 16v4" /></svg>';
        a.append(document.createTextNode(r.name)); name.append(a);
        if (r.tags.length) { const tags = el('div', 'dev-tags'); for (const t of r.tags) { const b = el('button', 'tag-badge', t); b.type = 'button'; b.dataset.tip = 'Nach diesem Tag filtern'; b.addEventListener('click', () => { state.tag = t; state.page = 1; save(); render(); }); tags.append(b); } name.append(tags); }
        tr.append(name);
        for (const k of columns) tr.append(cell(k, r));
        return tr;
    }
    function cell(k, r) {
        switch (k) {
            case 'customer': { const td = el('td'); if (r.customerId) { const l = el('a', 'plain', r.customer); l.href = `/customers/${r.customerId}`; td.append(l); } else td.append(el('span', 'unassigned', 'nicht zugeordnet')); return td; }
            case 'site': { const td = el('td'); if (r.siteId) { const l = el('a', 'plain', r.site); l.href = `/sites/${r.siteId}`; td.append(l); } else td.append(el('span', 'muted', '–')); return td; }
            case 'user': return el('td', r.user ? '' : 'muted', r.user || '–');
            case 'class': if (r.net) { const td = el('td', null, r.class); td.append(el('small', 'dev-kind', r.net.kind)); return td; } return el('td', r.class ? '' : 'muted', r.class || '–');
            case 'status': {
                const td = el('td', 'status-cell'), plain = r.removing || r.maintenance;
                const badge = el('span', 'status ' + (r.removing ? 'removing' : r.maintenance ? 'maint' : r.state?.key ?? (r.online ? 'online' : 'offline')), plain ? statusOf(r) : r.state?.label ?? statusOf(r));
                if (!plain && r.state?.hint) badge.dataset.tip = r.state.hint;
                td.append(badge);
                if (!plain && r.state?.levelLabel) td.append(el('span', 'status ' + (r.state.fault ? 'fault' : 'warning'), r.state.levelLabel));
                return td;
            }
            case 'os': return el('td', null, r.os || '–');
            case 'ip': { const td = el('td', 'mono', r.ip || r.publicIp || '–'); if (r.publicIp && r.ip) td.dataset.tip = `Öffentliche IP: ${r.publicIp}`; return td; }
            case 'agent': {
                if (r.net) { const td = el('td', 'muted', '–'); td.dataset.tip = r.net.monitorName ? `Ohne Agent, überwacht durch ${r.net.monitorName}` : 'Ohne Agent, wird nicht überwacht'; return td; }
                const td = el('td'); const av = el('span', 'badge mono' + (r.outdated ? ' warn' : ''), r.agent || '–');
                if (r.outdated) av.dataset.tip = 'Agent veraltet'; td.append(av);
                if (r.updates > 0) { const u = el('span', 'badge upd', `↑ ${r.updates}`); u.dataset.tip = `${r.updates} Update${r.updates === 1 ? '' : 's'} ausstehend`; td.append(' ', u); }
                if (r.problems > 0) { const p = el('span', 'badge bad', `${r.problems} Problem${r.problems === 1 ? '' : 'e'}`); p.dataset.tip = 'Wiederholte Fehler im Agent, Details auf der Geräteseite'; td.append(' ', p); }
                return td;
            }
            case 'seen': return el('td', 'nowrap', text.seen(r));
            default: {
                const v = text[k] ? text[k](r) : '–';
                const c = Cols.get(k);
                const td = el('td', (v === '–' ? 'muted ' : '') + (['serial', 'mac', 'dns', 'custNo'].includes(k) ? 'mono' : k === 'notes' ? 'wrap' : 'nowrap'), v);
                if (c?.type === 'date' && r.x?.[k]) td.dataset.tip = new Date(r.x[k]).toLocaleString('de-DE');
                return td;
            }
        }
    }
    function pager(pages) {
        const p = $('[data-dev-pager]'); p.textContent = '';
        const btn = (label, page, disabled, aria) => { const b = el('button', 'icon-button', label); b.type = 'button'; b.disabled = disabled; b.setAttribute('aria-label', aria); b.addEventListener('click', () => { state.page = page; render(); }); p.append(b); };
        btn('«', 1, state.page === 1, 'Erste Seite'); btn('‹', state.page - 1, state.page === 1, 'Vorherige Seite');
        p.append(el('span', 'pager-num', `${state.page} / ${pages}`));
        btn('›', state.page + 1, state.page === pages, 'Nächste Seite'); btn('»', pages, state.page === pages, 'Letzte Seite');
    }
    function actions() {
        const n = selected.size;
        document.querySelectorAll('[data-n]').forEach(s => s.textContent = `${s.dataset.label} (${n})`);
        const map = { remove: 'remove', maintenance: 'maintenance', tags: 'edit', site: 'edit' };
        document.querySelectorAll('[data-bulk]').forEach(b => {
            const allowed = can[map[b.dataset.bulk]];
            b.disabled = !n || !allowed;
            if (!allowed) b.dataset.tip = 'Dafür fehlt das Recht';
        });
        const run = $('[data-bulk-run]');
        run.classList.toggle('disabled', !n);
        if (!n) run.open = false;
        run.querySelectorAll('[data-run]').forEach(b => b.disabled = !can[{ inventory: 'inventory', agentupdate: 'agentupdate', restart: 'power', shutdown: 'power', rdinstall: 'rustdesk', rdremove: 'rustdesk' }[b.dataset.run]]);
    }

    // Spaltenfilter: Werte der Spalte unter den übrigen Filtern, als Liste mit Kästchen.
    const pop = $('[data-col-filter]');
    function openColFilter(th) {
        const col = th.dataset.col;
        if (!pop.hidden && pop.dataset.col === col) { pop.hidden = true; return; }
        const counts = new Map();
        for (const r of rows.filter(r => passes(r, col))) { const v = text[col](r); counts.set(v, (counts.get(v) || 0) + 1); }
        const current = new Set(state.cols[col] || []);
        pop.textContent = ''; pop.dataset.col = col;
        const search = el('input'); search.type = 'search'; search.placeholder = 'Werte filtern'; search.className = 'col-filter-q';
        const list = el('div', 'col-filter-list');
        const values = [...counts.keys()].sort((a, b) => a.localeCompare(b, 'de', { numeric: true }));
        for (const v of values) {
            const l = el('label', 'check'); const cb = el('input'); cb.type = 'checkbox'; cb.value = v; cb.checked = current.has(v);
            cb.addEventListener('change', () => { cb.checked ? current.add(v) : current.delete(v); state.cols[col] = [...current]; state.page = 1; save(); render(); });
            l.append(cb, el('span', null, v), el('span', 'muted', String(counts.get(v)))); list.append(l);
        }
        search.addEventListener('input', () => list.querySelectorAll('label').forEach(l => l.hidden = !l.textContent.toLowerCase().includes(search.value.toLowerCase())));
        const foot = el('div', 'col-filter-foot');
        const clear = el('button', 'button ghost small', 'Zurücksetzen'); clear.type = 'button';
        clear.addEventListener('click', () => { delete state.cols[col]; save(); render(); pop.hidden = true; });
        foot.append(clear);
        pop.append(search, list, foot);
        const rect = th.getBoundingClientRect();
        pop.style.left = Math.min(rect.left + scrollX, scrollX + innerWidth - 270) + 'px';
        pop.style.top = rect.bottom + scrollY + 4 + 'px';
        pop.hidden = false;
        search.focus();
    }
    function buildHead() {
        const tr = $('[data-dev-head]');
        tr.querySelectorAll('th[data-col]').forEach(th => th.remove());
        for (const k of ['name', ...columns]) {
            const c = k === 'name' ? { label: 'Name', filter: false } : Cols.get(k);
            const th = el('th'); th.dataset.col = k;
            const label = el('button', 'th-sort'); label.type = 'button';
            label.append(el('span', null, c.label));
            label.insertAdjacentHTML('beforeend', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 10l4-4 4 4M8 14l4 4 4-4" /></svg>');
            label.addEventListener('click', () => { if (state.sort === k) state.dir = -state.dir; else { state.sort = k; state.dir = 1; } save(); render(); });
            th.append(label);
            if (c.filter) {
                const f = el('button', 'th-filter'); f.type = 'button'; f.setAttribute('aria-label', 'Spalte filtern'); f.dataset.tip = 'Filtern';
                f.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16l-6 7v6l-4 2v-8z" /></svg>';
                f.addEventListener('click', e => { e.stopPropagation(); openColFilter(th); });
                th.append(f);
            }
            tr.append(th);
        }
    }
    buildHead();
    document.addEventListener('click', e => { if (!pop.hidden && !pop.contains(e.target) && !e.target.closest('.th-filter')) pop.hidden = true; });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') pop.hidden = true; });

    document.querySelectorAll('[data-quick]').forEach(b => b.addEventListener('click', () => {
        const q = b.dataset.quick;
        state.quick = state.quick.includes(q) ? state.quick.filter(x => x !== q) : [...state.quick, q];
        state.page = 1; save(); render();
    }));
    $('[data-tile-chip]').addEventListener('click', () => { dropTile(); state = Object.assign(Default(), load(StateKey) || {}); render(); });
    if (tile) fetch(`/?handler=Tile&key=${encodeURIComponent(tileKey)}`).then(r => r.ok ? r.json() : Promise.reject()).then(t => { if (tile) { tile = { title: t.title, ids: new Set(t.ids) }; render(); } },
        () => { dropTile(); render(); window.bastionToast('Die Geräte zu dieser Kachel konnten nicht geladen werden.', 'error'); });
    let qt = 0;
    $('[data-dev-q]').addEventListener('input', e => { clearTimeout(qt); qt = setTimeout(() => { state.q = e.target.value.trim(); state.page = 1; save(); render(); }, 120); });
    $('[data-dev-tag]').addEventListener('change', e => { state.tag = e.target.value; state.page = 1; save(); render(); });
    window.bastionPaging.bindSelect($('[data-dev-per]'), 'devices', () => { state.page = 1; render(); });
    $('[data-sel-all]').addEventListener('change', e => {
        const list = filtered(); const start = (state.page - 1) * perPage();
        for (const r of list.slice(start, start + perPage())) e.target.checked ? selected.add(r.id) : selected.delete(r.id);
        render();
    });
    $('[data-dev-scope]').addEventListener('change', e => {
        const v = e.target.value;
        location.href = '/' + (v.startsWith('c:') ? '?customer=' + v.slice(2) : v.startsWith('s:') ? '?site=' + v.slice(2) : v === 'none' ? '?site=none' : '');
    });
    $('[data-dev-reset]').addEventListener('click', () => {
        dropTile(); state = Default(); save(); selected.clear(); render();
        if (root.dataset.filter) location.href = '/';
    });
    $('[data-dev-refresh]').addEventListener('click', () => refresh(true));

    // Vorlagen = gespeicherte Filter im Benutzerprofil (gleiche Liste auf jedem Rechner).
    const views = $('[data-dev-views-list]');
    let viewList = JSON.parse($('#devices-views')?.textContent || '[]');
    async function viewsApi(body) {
        const r = await fetch('/api/me/device-views', {
            method: 'POST', headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token }, body: JSON.stringify(body)
        });
        if (!r.ok) throw new Error(String(r.status));
        viewList = await r.json();
        renderViews();
    }
    function renderViews() {
        views.textContent = '';
        const add = el('button', 'menu-item', '+ Aktuelle Filter speichern …'); add.type = 'button';
        add.addEventListener('click', async () => {
            $('[data-dev-views]').open = false;
            const name = await window.bastionPrompt('Name der Vorlage', '', { ok: 'Speichern' });
            if (!name) return;
            try {
                await viewsApi({ op: 'save', name, state: { ...state, page: 1 }, scope: root.dataset.filter || '' });
                window.bastionToast(`Vorlage „${name}“ gespeichert.`, 'ok');
            } catch { window.bastionToast('Vorlage konnte nicht gespeichert werden.', 'error'); }
        });
        views.append(add);
        if (viewList.length) views.append(el('div', 'menu-sep'));
        for (const v of viewList) {
            const line = el('div', 'view-line');
            const b = el('button', 'menu-item', v.name); b.type = 'button';
            b.addEventListener('click', () => {
                state = Object.assign(Default(), v.state); save();
                const scope = v.scope || '';
                if (scope !== (root.dataset.filter || '')) {
                    location.href = '/' + (scope.startsWith('c:') ? '?customer=' + scope.slice(2) : scope.startsWith('s:') ? '?site=' + scope.slice(2) : scope === 'none' ? '?site=none' : '');
                    return;
                }
                $('[data-dev-views]').open = false; render();
            });
            const del = el('button', 'icon-button small'); del.type = 'button'; del.setAttribute('aria-label', `Vorlage ${v.name} löschen`); del.dataset.tip = 'Löschen';
            del.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg>';
            del.addEventListener('click', async e => {
                e.stopPropagation();
                if (!await window.bastionConfirm(`Vorlage „${v.name}“ löschen?`)) return;
                try { await viewsApi({ op: 'delete', name: v.name }); }
                catch { window.bastionToast('Vorlage konnte nicht gelöscht werden.', 'error'); }
            });
            line.append(b, del); views.append(line);
        }
        if (!viewList.length) views.append(el('div', 'menu-note muted', 'Noch keine Vorlagen. Sie werden in deinem Profil gespeichert.'));
    }
    renderViews();
    // Alte Vorlagen aus dem Browser einmalig ins Profil übernehmen (erst nach Erfolg im Browser löschen).
    (async () => {
        const legacy = load(ViewsKey);
        if (!Array.isArray(legacy)) return;
        if (!legacy.length || viewList.length) { try { localStorage.removeItem(ViewsKey); } catch { } return; }
        try {
            await viewsApi({ op: 'import', import: legacy.map(v => ({ name: String(v.name || ''), state: v.state || {}, scope: v.scope || '' })) });
            localStorage.removeItem(ViewsKey);
        } catch { }
    })();


    // Spalten anpassen und CSV-Export (ab 0.43.0).
    const colDialog = document.getElementById('dev-columns-dialog');
    let draft = [];
    function renderCols() {
        const body = colDialog.querySelector('[data-cols-body]');
        const q = colDialog.querySelector('[data-cols-search]').value.trim().toLowerCase();
        const match = c => !q || c.label.toLowerCase().includes(q) || (c.group || '').toLowerCase().includes(q);
        body.textContent = '';
        body.append(el('h3', null, `Sichtbare Spalten (${draft.length + 1}) – in dieser Reihenfolge`));
        const vis = el('div', 'cols-list');
        const nameLine = el('div', 'cols-line fixed');
        const nb = el('input'); nb.type = 'checkbox'; nb.checked = true; nb.disabled = true;
        nameLine.append(nb, el('span', null, 'Name'), el('span', 'muted fine', 'immer sichtbar'));
        vis.append(nameLine);
        draft.forEach((k, i) => {
            const c = Cols.get(k); if (!match(c)) return;
            const line = el('div', 'cols-line');
            const cb = el('input'); cb.type = 'checkbox'; cb.checked = true; cb.setAttribute('aria-label', c.label + ' ausblenden');
            cb.addEventListener('change', () => { draft.splice(draft.indexOf(k), 1); renderCols(); });
            const lab = el('span', null, c.label);
            line.append(cb, lab);
            if (c.target) line.append(el('span', 'badge cols-target', c.target));
            const up = el('button', 'icon-button small', '↑'); up.type = 'button'; up.disabled = i === 0; up.setAttribute('aria-label', c.label + ' nach oben');
            const down = el('button', 'icon-button small', '↓'); down.type = 'button'; down.disabled = i === draft.length - 1; down.setAttribute('aria-label', c.label + ' nach unten');
            up.addEventListener('click', () => { [draft[i - 1], draft[i]] = [draft[i], draft[i - 1]]; renderCols(); });
            down.addEventListener('click', () => { [draft[i + 1], draft[i]] = [draft[i], draft[i + 1]]; renderCols(); });
            line.append(el('span', 'remote-spacer'), up, down);
            vis.append(line);
        });
        body.append(vis);
        const groups = new Map();
        for (const c of Cols.values()) if (!draft.includes(c.key) && match(c)) { if (!groups.has(c.group)) groups.set(c.group, []); groups.get(c.group).push(c); }
        for (const [g, list] of groups) {
            body.append(el('h3', null, g));
            const box = el('div', 'cols-list');
            for (const c of list) {
                const line = el('label', 'cols-line');
                const cb = el('input'); cb.type = 'checkbox';
                cb.addEventListener('change', () => { draft.push(c.key); renderCols(); });
                line.append(cb, el('span', null, c.label));
                if (c.target) line.append(el('span', 'badge cols-target', c.target));
                box.append(line);
            }
            body.append(box);
        }
        if (!(colData.custom || []).length && !q) body.append(el('p', 'muted fine', 'Eigene Felder erscheinen hier, sobald du unter Verwaltung › Eigene Felder welche anlegst.'));
    }
    $('[data-dev-columns-open]').addEventListener('click', () => {
        $('[data-dev-more]').open = false;
        draft = [...columns];
        colDialog.querySelector('[data-cols-search]').value = '';
        renderCols(); colDialog.showModal();
    });
    colDialog.querySelector('[data-cols-search]').addEventListener('input', renderCols);
    colDialog.querySelector('[data-cols-default]').addEventListener('click', () => { draft = [...DefaultCols]; renderCols(); });
    colDialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => colDialog.close()));
    colDialog.querySelector('[data-cols-apply]').addEventListener('click', async () => {
        const same = draft.length === DefaultCols.length && draft.every((k, i) => k === DefaultCols[i]);
        try {
            const r = await fetch('/api/me/device-columns', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify({ columns: same ? [] : draft }) });
            if (!r.ok) throw new Error();
        } catch { window.bastionToast('Spalten konnten nicht gespeichert werden.', 'error'); return; }
        columns = [...draft];
        if (!['name', ...columns].includes(state.sort) && !(state.sort in sortKey) && !text[state.sort]) state.sort = 'name';
        colDialog.close(); buildHead(); render();
        window.bastionToast('Spalten übernommen.', 'ok');
    });
    $('[data-dev-export]').addEventListener('click', () => {
        $('[data-dev-more]').open = false;
        const list = filtered();
        const q = v => { const t = String(v ?? '').replace(/\r?\n/g, ' '); return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
        const val = (k, r) => k === 'customer' ? (r.customer || '') : k === 'site' ? (r.site || '') : k === 'ip' ? (r.ip || r.publicIp || '')
            : k === 'seen' ? (r.seen ? new Date(r.seen).toLocaleString('de-DE') : '') : (text[k]?.(r) ?? '').replace(/^–$/, '');
        const lines = [['Name', ...columns.map(k => Cols.get(k).label)].map(q).join(';')];
        for (const r of list) lines.push([r.name, ...columns.map(k => val(k, r))].map(q).join(';'));
        const blob = new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' });
        const a = document.createElement('a'); a.href = URL.createObjectURL(blob);
        a.download = `geraete-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 2000);
        window.bastionToast(`${list.length} ${list.length === 1 ? 'Gerät' : 'Geräte'} exportiert.`, 'ok');
    });

    // Massenaktionen.
    async function bulk(op, params) {
        const body = new URLSearchParams({ op, ids: [...selected].join(','), ...params });
        const res = await fetch('/?handler=Bulk', { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body });
        const r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, { title: 'Geräte' });
        if (r.ok && op === 'remove') selected.clear();
        await refresh(true);
        return r;
    }
    const dialogs = { maintenance: 'bulk-maint-dialog', tags: 'bulk-tags-dialog', remove: 'bulk-remove-dialog' };
    document.querySelectorAll('[data-bulk]').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.bulk === 'site') {
            window.bastionMove(rows.filter(r => selected.has(r.id)).map(r => ({ id: r.id, name: r.name, site: r.site })), async () => { selected.clear(); await refresh(true); });
            return;
        }
        const d = document.getElementById(dialogs[b.dataset.bulk]);
        const names = rows.filter(r => selected.has(r.id)).map(r => r.name);
        d.querySelector('[data-bulk-count]').textContent = `${names.length} ${names.length === 1 ? 'Gerät' : 'Geräte'}: ${names.slice(0, 6).join(', ')}${names.length > 6 ? ` und ${names.length - 6} weitere` : ''}`;
        d.querySelector('form').reset();
        d.querySelector('[data-remove-submit]')?.setAttribute('disabled', '');
        d.showModal();
    }));
    document.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));
    const word = document.querySelector('[data-confirm-word]');
    word?.addEventListener('input', () => { document.querySelector('[data-remove-submit]').disabled = word.value.trim().toLowerCase() !== word.dataset.confirmWord; });
    document.querySelectorAll('[data-bulk-form]').forEach(f => f.addEventListener('submit', async e => {
        e.preventDefault();
        const params = Object.fromEntries(new FormData(f).entries());
        if (f.dataset.bulkForm === 'remove' && !params.uninstall) params.uninstall = 'false';
        f.closest('dialog').close();
        await bulk(f.dataset.bulkForm, params);
    }));
    document.querySelectorAll('[data-run]').forEach(b => b.addEventListener('click', async () => {
        $('[data-bulk-run]').open = false;
        const op = b.dataset.run, n = selected.size;
        const q = { restart: `${n} ${n === 1 ? 'Gerät' : 'Geräte'} sofort neu starten? Angemeldete Benutzer verlieren nicht gespeicherte Daten.`,
            shutdown: `${n} ${n === 1 ? 'Gerät' : 'Geräte'} sofort herunterfahren? Sie sind danach offline, bis jemand sie einschaltet.`,
            rdinstall: `RustDesk auf ${n === 1 ? 'dem markierten Gerät' : `${n} markierten Geräten`} installieren?`,
            rdremove: `RustDesk von ${n === 1 ? 'dem markierten Gerät' : `${n} markierten Geräten`} deinstallieren? Das gilt auch, wo es schon vor Bastion da war: Wer es dort sonst noch benutzt, kommt danach nicht mehr darauf. Geräte mit „So lassen“ bleiben unberührt.` }[op];
        if (q && !await window.bastionConfirm(q, { danger: op !== 'rdinstall', ok: { restart: 'Neu starten', shutdown: 'Herunterfahren', rdinstall: 'Installieren', rdremove: 'Deinstallieren' }[op] })) return;
        await bulk(op, {});
    }));
    $('[data-bulk-run] summary').addEventListener('click', e => { if (!selected.size) e.preventDefault(); });

    // Alle 15 Sekunden nachladen, außer bei offenem Dialog, Menü oder Filter.
    async function refresh(force) {
        if (!force && (document.hidden || document.querySelector('dialog[open], details[open]') || !pop.hidden)) return;
        try {
            const res = await fetch(location.pathname + (location.search ? location.search + '&' : '?') + 'handler=Rows', { headers: { Accept: 'application/json' } });
            if (res.ok) { rows = await res.json(); render(); }
        } catch { }
    }
    setInterval(() => refresh(false), 15000);
    render();
})();
