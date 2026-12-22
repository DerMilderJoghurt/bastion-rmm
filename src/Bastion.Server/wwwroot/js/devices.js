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
    const Default = () => ({ quick: [], q: '', tag: '', sort: 'status', dir: 1, per: 25, page: 1, cols: {} });
    let state = Object.assign(Default(), load(StateKey) || {});

    function load(key) { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } }
    function save() { try { localStorage.setItem(StateKey, JSON.stringify({ ...state, page: 1 })); } catch { } }

    const statusOf = r => r.removing ? 'Wird entfernt' : r.maintenance ? 'Wartung' : r.online ? 'Online' : 'Offline';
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
    const problem = r => r.outdated || r.problems > 0 || r.removing;
    const Quick = {
        workstation: r => r.class === 'Workstation', server: r => r.class === 'Server', online: r => r.online,
        problems: problem, maintenance: r => r.maintenance, updates: r => r.updates > 0, offline: r => !r.online,
    };
    // Sprung aus dem Cockpit: /?quick=server,offline setzt nur diese Schnellfilter.
    const fromUrl = new URLSearchParams(location.search).get('quick');
    if (fromUrl) {
        state = Object.assign(Default(), { quick: fromUrl.split(',').filter(q => q in Quick) });
        save();
        history.replaceState(null, '', location.pathname + location.search.replace(/[?&]quick=[^&]*/, '').replace(/^&/, '?'));
    }

    function passes(r, skipCol) {
        if (state.quick.includes('workstation') && state.quick.includes('server')) { if (!(Quick.workstation(r) || Quick.server(r))) return false; }
        else for (const q of state.quick) if (q === 'workstation' || q === 'server') { if (!Quick[q](r)) return false; }
        for (const q of state.quick) if (q !== 'workstation' && q !== 'server' && Quick[q] && !Quick[q](r)) return false;
        if (state.tag && !r.tags.some(t => t.toLowerCase() === state.tag.toLowerCase())) return false;
        for (const [col, values] of Object.entries(state.cols)) {
            if (col === skipCol || !values?.length) continue;
            if (!values.includes(text[col](r))) return false;
        }
        if (state.q) {
            const q = state.q.toLowerCase();
            const hay = [r.name, r.customer, r.site, r.user, r.class, statusOf(r), r.os, r.ip, r.publicIp, r.agent, ...r.tags].filter(Boolean).join(' ').toLowerCase();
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

    function render() {
        const list = filtered();
        // Schnellfilter-Zähler: Anzahl unter den übrigen Filtern.
        document.querySelectorAll('[data-quick]').forEach(b => {
            const q = b.dataset.quick;
            b.classList.toggle('active', state.quick.includes(q));
            if (q === 'offline') b.hidden = !state.quick.includes(q);
            b.querySelector('[data-count]').textContent = `(${rows.filter(Quick[q]).length})`;
        });
        $('[data-dev-q]').value = state.q;
        $('[data-dev-tag]').value = state.tag;
        $('[data-dev-per]').value = String(state.per);
        document.querySelectorAll('th[data-col]').forEach(th => {
            th.classList.toggle('sorted', th.dataset.col === state.sort);
            th.dataset.dir = state.dir > 0 ? 'asc' : 'desc';
            th.classList.toggle('filtered', !!state.cols[th.dataset.col]?.length);
        });
        const pages = Math.max(1, Math.ceil(list.length / state.per));
        state.page = Math.min(Math.max(1, state.page), pages);
        const start = (state.page - 1) * state.per;
        const page = list.slice(start, start + state.per);
        const body = $('[data-dev-rows]');
        body.textContent = '';
        if (!page.length) {
            const tr = el('tr'); const td = el('td', 'empty-row', rows.length ? 'Keine Geräte für diese Filter.' : 'Noch keine Geräte registriert.');
            td.colSpan = 11; tr.append(td); body.append(tr);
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
        try { sessionStorage.setItem('bastion.devices.order', JSON.stringify(list.map(r => r.id).slice(0, 2000))); } catch { }
    }
    function row(r) {
        const tr = el('tr');
        tr.dataset.id = r.id;
        if (selected.has(r.id)) tr.classList.add('selected');
        const sel = el('td', 'sel'); const cb = el('input'); cb.type = 'checkbox'; cb.checked = selected.has(r.id); cb.setAttribute('aria-label', `${r.name} markieren`);
        cb.addEventListener('change', () => { cb.checked ? selected.add(r.id) : selected.delete(r.id); tr.classList.toggle('selected', cb.checked); render(); });
        sel.append(cb); tr.append(sel);
        const name = el('td', 'host');
        const a = el('a', 'host-link'); a.href = `/devices/${r.id}`;
        a.innerHTML = r.class === 'Server'
            ? '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="4" y="4" width="16" height="7" rx="1.5" /><rect x="4" y="13" width="16" height="7" rx="1.5" /></svg>'
            : '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8 20h8M12 16v4" /></svg>';
        a.append(document.createTextNode(r.name)); name.append(a);
        if (r.tags.length) { const tags = el('div', 'dev-tags'); for (const t of r.tags) { const b = el('button', 'tag-badge', t); b.type = 'button'; b.dataset.tip = 'Nach diesem Tag filtern'; b.addEventListener('click', () => { state.tag = t; state.page = 1; save(); render(); }); tags.append(b); } name.append(tags); }
        tr.append(name);
        const cust = el('td'); if (r.customerId) { const l = el('a', 'plain', r.customer); l.href = `/customers/${r.customerId}`; cust.append(l); } else cust.append(el('span', 'unassigned', 'nicht zugeordnet')); tr.append(cust);
        const site = el('td'); if (r.siteId) { const l = el('a', 'plain', r.site); l.href = `/sites/${r.siteId}`; site.append(l); } else site.append(el('span', 'muted', '–')); tr.append(site);
        tr.append(el('td', r.user ? '' : 'muted', r.user || '–'));
        tr.append(el('td', r.class ? '' : 'muted', r.class || '–'));
        const st = el('td'); st.append(el('span', 'status ' + (r.removing ? 'removing' : r.maintenance ? 'maint' : r.online ? 'online' : 'offline'), statusOf(r))); tr.append(st);
        tr.append(el('td', null, r.os || '–'));
        const ip = el('td', 'mono', r.ip || r.publicIp || '–'); if (r.publicIp && r.ip) ip.dataset.tip = `Öffentliche IP: ${r.publicIp}`; tr.append(ip);
        const ag = el('td'); const av = el('span', 'badge mono' + (r.outdated ? ' warn' : ''), r.agent || '–');
        if (r.outdated) av.dataset.tip = 'Agent veraltet'; ag.append(av);
        if (r.updates > 0) { const u = el('span', 'badge upd', `↑ ${r.updates}`); u.dataset.tip = `${r.updates} Update${r.updates === 1 ? '' : 's'} ausstehend`; ag.append(' ', u); }
        if (r.problems > 0) { const p = el('span', 'badge bad', `${r.problems} Problem${r.problems === 1 ? '' : 'e'}`); p.dataset.tip = 'Wiederholte Fehler im Agent, Details auf der Geräteseite'; ag.append(' ', p); }
        tr.append(ag);
        tr.append(el('td', 'nowrap', text.seen(r)));
        return tr;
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
        run.querySelectorAll('[data-run]').forEach(b => b.disabled = !can[{ inventory: 'inventory', agentupdate: 'agentupdate', restart: 'power', shutdown: 'power' }[b.dataset.run]]);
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
    document.querySelectorAll('th[data-col]').forEach(th => {
        const label = el('button', 'th-sort'); label.type = 'button'; label.innerHTML = `<span>${th.textContent}</span><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 10l4-4 4 4M8 14l4 4 4-4" /></svg>`;
        label.addEventListener('click', () => { if (state.sort === th.dataset.col) state.dir = -state.dir; else { state.sort = th.dataset.col; state.dir = 1; } save(); render(); });
        th.textContent = ''; th.append(label);
        if (th.hasAttribute('data-filterable')) {
            const f = el('button', 'th-filter'); f.type = 'button'; f.setAttribute('aria-label', 'Spalte filtern'); f.dataset.tip = 'Filtern';
            f.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16l-6 7v6l-4 2v-8z" /></svg>';
            f.addEventListener('click', e => { e.stopPropagation(); openColFilter(th); });
            th.append(f);
        }
    });
    document.addEventListener('click', e => { if (!pop.hidden && !pop.contains(e.target) && !e.target.closest('.th-filter')) pop.hidden = true; });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') pop.hidden = true; });

    document.querySelectorAll('[data-quick]').forEach(b => b.addEventListener('click', () => {
        const q = b.dataset.quick;
        state.quick = state.quick.includes(q) ? state.quick.filter(x => x !== q) : [...state.quick, q];
        state.page = 1; save(); render();
    }));
    let qt = 0;
    $('[data-dev-q]').addEventListener('input', e => { clearTimeout(qt); qt = setTimeout(() => { state.q = e.target.value.trim(); state.page = 1; save(); render(); }, 120); });
    $('[data-dev-tag]').addEventListener('change', e => { state.tag = e.target.value; state.page = 1; save(); render(); });
    $('[data-dev-per]').addEventListener('change', e => { state.per = +e.target.value || 25; state.page = 1; save(); render(); });
    $('[data-sel-all]').addEventListener('change', e => {
        const list = filtered(); const start = (state.page - 1) * state.per;
        for (const r of list.slice(start, start + state.per)) e.target.checked ? selected.add(r.id) : selected.delete(r.id);
        render();
    });
    $('[data-dev-scope]').addEventListener('change', e => {
        const v = e.target.value;
        location.href = '/' + (v.startsWith('c:') ? '?customer=' + v.slice(2) : v.startsWith('s:') ? '?site=' + v.slice(2) : v === 'none' ? '?site=none' : '');
    });
    $('[data-dev-reset]').addEventListener('click', () => {
        state = Default(); save(); selected.clear(); render();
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

    // Massenaktionen.
    async function bulk(op, params) {
        const body = new URLSearchParams({ op, ids: [...selected].join(','), ...params });
        const res = await fetch('/?handler=Bulk', { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body });
        const r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, { title: 'Geräte' });
        if (r.ok && (op === 'remove' || op === 'site')) selected.clear();
        await refresh(true);
        return r;
    }
    const dialogs = { maintenance: 'bulk-maint-dialog', tags: 'bulk-tags-dialog', site: 'bulk-site-dialog', remove: 'bulk-remove-dialog' };
    document.querySelectorAll('[data-bulk]').forEach(b => b.addEventListener('click', () => {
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
            shutdown: `${n} ${n === 1 ? 'Gerät' : 'Geräte'} sofort herunterfahren? Sie sind danach offline, bis jemand sie einschaltet.` }[op];
        if (q && !await window.bastionConfirm(q, { danger: true, ok: op === 'restart' ? 'Neu starten' : 'Herunterfahren' })) return;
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

    // ---- Rechtsklickmenü pro Gerät (ab 0.34.0) ----
    const ctx = el('div', 'ctx-menu');
    ctx.hidden = true;
    ctx.setAttribute('role', 'menu');
    document.body.append(ctx);
    const svg = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const P = {
        remote: 'M3 4h18v12H3zM8 20h8M12 16v4M10 8l4 2-4 2z', files: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z',
        shell: 'M5 8l4 4-4 4M11 16h8', events: 'M4 4h16v16H4zM8 9h8M8 13h8M8 17h5', registry: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.5h7M16.5 13v7',
        wake: 'M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01', tunnel: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18',
        maint: 'M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.6 2.6-2.4-.6-.6-2.4z',
        open: 'M3 4h18v12H3zM8 20h8M12 16v4', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
    };
    function popupSize(spec) {
        const [pw, ph] = spec.split('x').map(Number);
        const w = Math.min(screen.availWidth, pw), h = Math.min(screen.availHeight, ph);
        return `popup=yes,width=${w},height=${h},left=${Math.max(0, (screen.availWidth - w) / 2)},top=${Math.max(0, (screen.availHeight - h) / 2)}`;
    }
    // POST in ein eigenes Fenster (Fernwartung, Dateien, Shell), wie die Knöpfe auf der Geräteseite.
    function postPopup(url, target, size, fields = {}) {
        window.open('', target, popupSize(size))?.focus();
        const f = el('form'); f.method = 'post'; f.action = url; f.target = target; f.hidden = true;
        for (const [k, v] of Object.entries({ __RequestVerificationToken: token, ...fields })) { const i = el('input'); i.type = 'hidden'; i.name = k; i.value = v; f.append(i); }
        document.body.append(f); f.submit(); f.remove();
    }
    function openMenu(r, x, y) {
        const acts = new Set(r.acts || []);
        const win = r.platform === 'windows', on = r.online, n = r.id.replace(/-/g, '');
        const off = on ? '' : 'disabled data-tip="Gerät ist offline"';
        const sections = [];
        const item = (act, icon, label, attrs = '') => `<button type="button" class="menu-item" data-ctx="${act}" ${attrs}>${svg(icon)}${esc(label)}</button>`;
        const head = t => `<div class="menu-head">${esc(t)}</div>`;
        let first = '';
        if (acts.has('remote')) first += item('remote', P.remote, 'Bildschirm ansehen', off);
        if (acts.has('files')) first += item('files', P.files, 'Datei-Explorer', off);
        if (first) sections.push(first);
        if (acts.has('shell')) {
            const shells = win ? [['cmd', 'Eingabeaufforderung (cmd)'], ['powershell', 'Windows PowerShell'], ['pwsh', 'PowerShell 7+ (pwsh)']] : [['bash', 'bash'], ['sh', 'sh']];
            sections.push(head('Shell') + shells.map(([v, l]) => item('shell:' + v, P.shell, l, off)).join(''));
        }
        if (acts.has('power')) sections.push(item('wake', P.wake, 'Aufwecken (Wake-on-LAN)', on ? 'disabled data-tip="Gerät ist bereits eingeschaltet"' : ''));
        if (acts.has('tunnel')) sections.push(head('Remote') + item('tunnel', P.tunnel, 'URL im Agentennetz öffnen', off));
        if (win && (acts.has('events') || acts.has('registry')))
            sections.push(head('Systemwerkzeuge') + (acts.has('events') ? item('events', P.events, 'Ereignisanzeige', off) : '') + (acts.has('registry') ? item('registry', P.registry, 'Registrierungs-Editor', off) : ''));
        if (acts.has('maintenance')) sections.push(item('maint', P.maint, 'Wartungsmodus setzen …'));
        sections.push(item('open', P.open, 'Gerät öffnen') + item('tab', P.tab, 'In neuem Tab öffnen'));
        ctx.innerHTML = `<div class="ctx-title">${esc(r.name)}</div>` + sections.join('<div class="menu-sep"></div>');
        ctx.dataset.id = r.id;
        ctx.hidden = false;
        // Im Fenster halten.
        const w = ctx.offsetWidth, h = ctx.offsetHeight;
        ctx.style.left = Math.max(4, Math.min(x, window.innerWidth - w - 4)) + 'px';
        ctx.style.top = Math.max(4, Math.min(y, window.innerHeight - h - 4)) + 'px';
        ctx.querySelector('.menu-item:not([disabled])')?.focus();
        ctx._n = n;
    }
    const closeMenu = () => { ctx.hidden = true; };
    document.addEventListener('contextmenu', e => {
        const tr = e.target.closest('table.devices tbody tr[data-id]');
        if (!tr || e.shiftKey) return;   // Umschalt + Rechtsklick = Browsermenü
        const r = rows.find(x => x.id === tr.dataset.id);
        if (!r) return;
        e.preventDefault();
        openMenu(r, e.clientX, e.clientY);
    });
    ctx.addEventListener('click', e => {
        const b = e.target.closest('[data-ctx]');
        if (!b || b.disabled) return;
        const id = ctx.dataset.id, n = ctx._n, act = b.dataset.ctx;
        closeMenu();
        if (act === 'remote') postPopup(`/devices/${id}?handler=Remote`, 'bastion-remote-' + n, '1440x900');
        else if (act === 'files') postPopup(`/devices/${id}?handler=Files`, 'bastion-files-' + n, '1200x800');
        else if (act.startsWith('shell:')) postPopup(`/devices/${id}/shell`, 'bastion-shell-' + n, '1100x700', { shell: act.slice(6) });
        else if (act === 'events') window.open(`/devices/${id}/events`, 'bastion-events-' + n, popupSize('1300x820'))?.focus();
        else if (act === 'registry') window.open(`/devices/${id}/registry`, 'bastion-registry-' + n, popupSize('1300x820'))?.focus();
        else if (act === 'tunnel') window.open(`/devices/${id}/tunnel`, 'bastion-tunnel-' + n, popupSize('1400x900'))?.focus();
        else if (act === 'wake') location.href = `/devices/${id}?open=wake-dialog`;
        else if (act === 'maint') location.href = `/devices/${id}?open=maintenance-dialog`;
        else if (act === 'open') location.href = `/devices/${id}`;
        else if (act === 'tab') window.open(`/devices/${id}`, '_blank');
    });
    document.addEventListener('mousedown', e => { if (!ctx.hidden && !ctx.contains(e.target)) closeMenu(); });
    document.addEventListener('keydown', e => {
        if (ctx.hidden) return;
        if (e.key === 'Escape') closeMenu();
        else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const items = [...ctx.querySelectorAll('.menu-item:not([disabled])')];
            const i = items.indexOf(document.activeElement);
            items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]?.focus();
        }
    });
    window.addEventListener('scroll', closeMenu, true);
    window.addEventListener('blur', closeMenu);
})();
