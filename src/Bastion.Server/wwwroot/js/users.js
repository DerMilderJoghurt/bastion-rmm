// Benutzer-Verwaltung (ab 0.46.0): Suche, Sortierung, Spaltenfilter, Seiten, Rolle direkt in der Zeile, „…“-Menü.
(() => {
    'use strict';
    const root = document.querySelector('[data-users]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const read = id => JSON.parse(document.getElementById(id).textContent || '[]');
    const token = $('input[name="__RequestVerificationToken"]').value, canManage = root.dataset.canManage === '1';
    const roles = read('users-roles');
    let rows = read('users-data');
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const NoRole = 'Keine Rolle', Status = { active: 'Aktiv', locked: 'Gesperrt', disabled: 'Deaktiviert' };
    const Columns = [
        { key: 'name', label: 'Name', text: r => r.name + (r.username !== r.name ? ` (${r.username})` : '') },
        { key: 'email', label: 'E-Mail', text: r => r.email },
        { key: 'role', label: 'Rolle', text: r => r.role || NoRole, filter: true },
        { key: 'status', label: 'Status', text: r => Status[r.status], filter: true },
        { key: 'twoFactor', label: '2FA', text: r => r.twoFactor ? 'Aktiv' : 'Aus' },
        { key: 'lastLogin', label: 'Letzter Login', text: r => stamp(r.lastLogin) || 'nie', sort: r => r.lastLogin ? Date.parse(r.lastLogin) : 0, desc: true },
        { key: 'created', label: 'Erstellt', text: r => new Date(r.created).toLocaleDateString('de-DE'), sort: r => Date.parse(r.created), desc: true },
    ];
    const column = key => Columns.find(c => c.key === key);
    const Default = () => ({ q: '', cols: {}, sort: 'lastLogin', dir: -1 });
    let state = Default(), page = 1;
    function stamp(v) { return v ? new Date(v).toLocaleString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : ''; }

    const passes = (r, except) => {
        const q = state.q.toLowerCase();
        if (q && ![r.name, r.username, r.email, r.role || NoRole].some(v => (v || '').toLowerCase().includes(q))) return false;
        return Object.entries(state.cols).every(([k, list]) => k === except || !list.length || list.includes(column(k).text(r)));
    };
    function filtered() {
        const c = column(state.sort);
        return rows.filter(r => passes(r)).sort((a, b) => (c.sort ? c.sort(a) - c.sort(b) : c.text(a).localeCompare(c.text(b), 'de', { sensitivity: 'base', numeric: true })) * state.dir
            || a.name.localeCompare(b.name, 'de'));
    }

    // ---- Tabelle ----
    const head = $('[data-users-head]'), body = $('[data-users-rows]'), per = $('[data-users-per]');
    for (const c of Columns) {
        const th = el('th'); th.dataset.col = c.key;
        const b = el('button', 'th-sort'); b.type = 'button';
        b.append(el('span', null, c.label));
        b.insertAdjacentHTML('beforeend', ico('M8 10l4-4 4 4M8 14l4 4 4-4'));
        b.addEventListener('click', () => { if (state.sort === c.key) state.dir = -state.dir; else { state.sort = c.key; state.dir = c.desc ? -1 : 1; } page = 1; render(); });
        th.append(b);
        if (c.filter) {
            const f = el('button', 'th-filter'); f.type = 'button'; f.setAttribute('aria-label', `${c.label} filtern`); f.dataset.tip = 'Filtern';
            f.innerHTML = ico('M4 5h16l-6 7v6l-4 2v-8z');
            f.addEventListener('click', () => openFilter(c, th));
            th.append(f);
        }
        head.append(th);
    }
    head.append(el('th'));

    const initials = name => name.split(/[\s.]+/).filter(Boolean).slice(0, 2).map(w => w[0].toUpperCase()).join('') || '?';
    function row(r) {
        const tr = el('tr');
        tr.dataset.href = `/users/${r.id}`;
        const name = el('td', 'host'), link = el('a', 'user-link');
        link.href = `/users/${r.id}`;
        link.append(el('span', 'avatar', initials(r.name)), el('span', 'user-name', r.name));
        if (r.self) link.append(el('span', 'muted', '(Du)'));
        if (r.username !== r.name) link.dataset.tip = `Benutzername: ${r.username}`;
        name.append(link);
        const role = el('td');
        const sel = el('select', 'select'); sel.setAttribute('aria-label', `Rolle von ${r.name}`);
        if (!r.roleId) sel.append(new Option(NoRole, ''));
        sel.append(...roles.map(x => new Option(x.name, x.id)));
        sel.value = r.roleId || '';
        sel.disabled = !canManage || r.self;
        sel.addEventListener('change', () => setRole(r, sel));
        role.append(sel);
        if (r.extra) { const x = el('span', 'badge user-extra', `+${r.extra}`); x.dataset.tip = `${r.extra} zusätzliche ${r.extra === 1 ? 'Recht' : 'Rechte'} direkt am Benutzer`; role.append(x); }
        const status = el('td'), two = el('td');
        status.append(el('span', `user-badge ${r.status}`, Status[r.status]));
        two.append(el('span', `user-badge ${r.twoFactor ? 'on' : 'off'}`, r.twoFactor ? 'Aktiv' : 'Aus'));
        const more = el('td', 'user-more'), b = el('button', 'icon-button'); b.type = 'button';
        b.setAttribute('aria-label', `Aktionen für ${r.name}`); b.innerHTML = ico('M5 12h.01M12 12h.01M19 12h.01');
        b.addEventListener('click', e => { e.stopPropagation(); openMenu(r, b); });
        more.append(b);
        tr.append(name, el('td', null, r.email || '–'), role, status, two, el('td', null, column('lastLogin').text(r)), el('td', 'muted', column('created').text(r)), more);
        return tr;
    }
    function pageNumbers(cur, pages) {
        const set = [...new Set([1, cur - 1, cur, cur + 1, pages])].filter(n => n >= 1 && n <= pages).sort((a, b) => a - b), out = [];
        for (const n of set) { const last = out[out.length - 1] || 0; if (n - last === 2) out.push(n - 1); else if (n - last > 2) out.push(0); out.push(n); }
        return out;
    }
    function render() {
        const list = filtered(), size = Number(per.value), pages = Math.max(1, Math.ceil(list.length / size));
        page = Math.min(Math.max(1, page), pages);
        const from = (page - 1) * size, part = list.slice(from, from + size);
        head.querySelectorAll('th[data-col]').forEach(th => {
            th.classList.toggle('sorted', th.dataset.col === state.sort); th.dataset.dir = state.dir > 0 ? 'asc' : 'desc';
            th.classList.toggle('filtered', !!state.cols[th.dataset.col]?.length);
        });
        if (part.length) body.replaceChildren(...part.map(row));
        else { const tr = el('tr'), td = el('td', 'empty-row', 'Kein Benutzer passt zu Suche und Filtern.'); td.colSpan = Columns.length + 1; tr.append(td); body.replaceChildren(tr); }
        $('[data-users-range]').textContent = list.length ? `${from + 1}–${from + part.length} von ${list.length}` : '0 von 0';
        const pager = $('[data-users-pager]');
        const btn = (text, to, off, label) => { const b = el('button', 'icon-button' + (to === page && !label ? ' on' : ''), text); b.type = 'button'; b.disabled = off; if (label) b.setAttribute('aria-label', label); b.addEventListener('click', () => { page = to; render(); }); return b; };
        pager.replaceChildren(btn('«', 1, page === 1, 'Erste Seite'), btn('‹', page - 1, page === 1, 'Vorherige Seite'),
            ...pageNumbers(page, pages).map(n => n ? btn(String(n), n, false) : el('span', 'muted', '…')),
            btn('›', page + 1, page === pages, 'Nächste Seite'), btn('»', pages, page === pages, 'Letzte Seite'));
    }

    // ---- Spaltenfilter ----
    const pop = $('[data-col-filter]');
    function openFilter(c, th) {
        if (!pop.hidden && pop.dataset.col === c.key) { pop.hidden = true; return; }
        const counts = new Map();
        for (const r of rows.filter(r => passes(r, c.key))) counts.set(c.text(r), (counts.get(c.text(r)) || 0) + 1);
        const chosen = new Set(state.cols[c.key] || []);
        const box = el('div', 'col-filter-list');
        for (const v of [...counts.keys()].sort((a, b) => a.localeCompare(b, 'de'))) {
            const l = el('label', 'check'), cb = el('input'); cb.type = 'checkbox'; cb.checked = chosen.has(v);
            cb.addEventListener('change', () => { cb.checked ? chosen.add(v) : chosen.delete(v); state.cols[c.key] = [...chosen]; page = 1; render(); });
            l.append(cb, el('span', null, v), el('span', 'muted', String(counts.get(v)))); box.append(l);
        }
        const foot = el('div', 'col-filter-foot'), clear = el('button', 'button ghost small', 'Zurücksetzen'); clear.type = 'button';
        clear.addEventListener('click', () => { delete state.cols[c.key]; pop.hidden = true; render(); });
        foot.append(clear);
        pop.replaceChildren(box, foot); pop.dataset.col = c.key;
        const rect = th.getBoundingClientRect();
        pop.style.left = Math.max(8, Math.min(rect.left + scrollX, scrollX + innerWidth - 270)) + 'px';
        pop.style.top = rect.bottom + scrollY + 4 + 'px';
        pop.hidden = false;
    }

    // ---- Aktionen ----
    async function post(handler, params) {
        try {
            const r = await fetch(`/users?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
            if (!r.ok) return { ok: false, message: r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}` };
            return await r.json();
        } catch { return { ok: false, message: 'Der Server antwortet nicht.' }; }
    }
    const report = r => window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000);
    async function refresh() {
        try {
            const r = await fetch('/users?handler=Rows', { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (!r.ok || r.redirected) { location.reload(); return; }
            rows = await r.json();
        } catch { window.bastionToast('Die Liste konnte nicht geladen werden.', 'error'); }
        render();
    }
    async function setRole(r, sel) {
        const name = sel.options[sel.selectedIndex].text;
        if (!await window.bastionConfirm(`${r.name} die Rolle „${name}“ geben? Die Rechte gelten sofort.`, { ok: 'Rolle ändern' })) { sel.value = r.roleId || ''; return; }
        sel.disabled = true;
        report(await post('Role', { user: r.id, role: sel.value }));
        await refresh();
    }
    const menu = $('[data-users-menu]');
    function openMenu(r, button) {
        if (!menu.hidden && menu.dataset.id === r.id) { menu.hidden = true; return; }
        const items = [[canManage ? 'Bearbeiten' : 'Ansehen', 'M4 20h4L19 9l-4-4L4 16zM13.5 6.5l4 4', () => { location.href = `/users/${r.id}`; }]];
        const act = (op, question, opts) => async () => { if (question && !await window.bastionConfirm(question, opts)) return; report(await post('Action', { user: r.id, op })); await refresh(); };
        if (canManage) {
            if (r.status === 'locked') items.push(['Sperre aufheben', 'M7 11V8a5 5 0 0 1 9.6-2M5 11h14v10H5z', act('unlock')]);
            if (r.twoFactor) items.push(['2FA zurücksetzen', 'M4 12a8 8 0 1 0 2.3-5.7M4 4v5h5', act('2fa', `2FA von ${r.name} zurücksetzen? Authenticator-App, Passkeys und Wiederherstellungscodes werden entfernt.`, { ok: 'Zurücksetzen' })]);
            if (!r.self) {
                items.push(r.status === 'disabled' ? ['Aktivieren', 'M5 12l5 5L20 7', act('enable')]
                    : ['Deaktivieren', 'M5.6 5.6l12.8 12.8M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z', act('disable', `${r.name} deaktivieren? Laufende Sitzungen enden sofort.`, { ok: 'Deaktivieren' })]);
                items.push(null, ['Löschen', 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', act('delete', `Benutzer ${r.name} löschen? Das lässt sich nicht rückgängig machen.`, { danger: true, ok: 'Löschen' }), 'danger']);
            }
        }
        menu.replaceChildren(...items.map(i => {
            if (!i) return el('div', 'menu-sep');
            const b = el('button', 'menu-item ' + (i[3] || '')); b.type = 'button'; b.innerHTML = ico(i[1]); b.append(' ' + i[0]);
            b.addEventListener('click', () => { menu.hidden = true; i[2](); });
            return b;
        }));
        menu.dataset.id = r.id; menu.hidden = false;
        const rect = button.getBoundingClientRect();
        menu.style.left = Math.max(4, rect.right - menu.offsetWidth) + 'px';
        menu.style.top = Math.max(4, Math.min(rect.bottom + 4, innerHeight - menu.offsetHeight - 4)) + 'px';
    }
    document.addEventListener('click', e => {
        if (!menu.hidden && !menu.contains(e.target)) menu.hidden = true;
        if (!pop.hidden && !pop.contains(e.target) && !e.target.closest('.th-filter')) pop.hidden = true;
    });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') { menu.hidden = true; pop.hidden = true; } });
    addEventListener('scroll', () => { menu.hidden = true; }, true);

    // ---- Leiste ----
    const search = $('[data-users-q]');
    search.addEventListener('input', () => { state.q = search.value.trim(); page = 1; render(); });
    window.bastionPaging.bindSelect(per, 'users', () => { page = 1; render(); });
    $('[data-users-refresh]').addEventListener('click', refresh);
    const closeMenus = e => e.currentTarget.closest('details').removeAttribute('open');
    $('[data-users-reset]').addEventListener('click', e => { closeMenus(e); state = Default(); search.value = ''; page = 1; render(); });
    $('[data-users-export]').addEventListener('click', e => {
        closeMenus(e);
        // Führendes = + - @ entschärfen, damit Tabellenprogramme es nicht als Formel lesen.
        const q = v => { let t = String(v ?? '').replace(/\r?\n/g, ' '); if (/^[=+\-@]/.test(t)) t = "'" + t; return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
        const lines = [['Name', 'Benutzername', ...Columns.slice(1).map(c => c.label)], ...filtered().map(r => [r.name, r.username, ...Columns.slice(1).map(c => c.text(r))])];
        const a = el('a'); a.href = URL.createObjectURL(new Blob(['\ufeff' + lines.map(l => l.map(q).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
        a.download = `benutzer-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 2000);
    });
    const views = $('[data-users-views]');
    window.bastionViews({
        menu: views, listEl: $('[data-users-views-list]'), list: read('users-views'), url: '/api/me/user-views', token,
        state: () => state,
        apply: s => {
            state = Default();
            if (typeof s?.q === 'string') state.q = s.q;
            if (column(s?.sort)) { state.sort = s.sort; state.dir = s.dir > 0 ? 1 : -1; }
            for (const c of Columns.filter(c => c.filter)) if (Array.isArray(s?.cols?.[c.key])) state.cols[c.key] = s.cols[c.key].map(String);
            search.value = state.q; page = 1; render();
        },
    });

    // ---- Anlegen ----
    const dialog = document.getElementById('user-new');
    if (dialog) {
        const form = dialog.querySelector('form'), error = dialog.querySelector('[data-users-error]');
        $('[data-users-new]').addEventListener('click', () => { form.reset(); error.hidden = true; dialog.showModal(); form.elements.username.focus(); });
        dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
        form.addEventListener('submit', async e => {
            e.preventDefault();
            const submit = form.querySelector('[type=submit]'); submit.disabled = true;
            const r = await post('Create', Object.fromEntries(new FormData(form)));
            submit.disabled = false;
            if (!r.ok) { error.textContent = r.message; error.hidden = false; return; }
            dialog.close(); report(r); await refresh();
        });
    }
    render();
})();
