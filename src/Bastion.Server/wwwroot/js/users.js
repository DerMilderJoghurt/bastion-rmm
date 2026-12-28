// Benutzer-Verwaltung (ab 0.46.0): Suche, Sortierung, Spaltenfilter, Seiten, Rolle direkt in der Zeile, „…“-Menü.
(() => {
    'use strict';
    const root = document.querySelector('[data-users]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const read = id => JSON.parse(document.getElementById(id).textContent || '[]');
    const token = $('input[name="__RequestVerificationToken"]').value, canManage = root.dataset.canManage === '1', may = right => window.bastionMay('users.manage.' + right);
    const roles = read('users-roles');
    let rows = read('users-data');
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const NoRole = 'Keine Rolle', Status = { active: 'Aktiv', locked: 'Gesperrt', disabled: 'Deaktiviert' };
    const TwoFactor = { on: 'Aktiv', due: 'Noch einrichten', exempt: 'Ausgenommen', off: 'Aus' }, Rules = { global: 'Wie global', required: 'Pflicht', exempt: 'Ausgenommen' };
    const twoOf = r => r.twoFactor ? 'on' : r.twoFactorDue ? 'due' : r.twoFactorRule === 'exempt' ? 'exempt' : 'off';
    const Columns = [
        { key: 'name', label: 'Name', text: r => r.name + (r.username !== r.name ? ` (${r.username})` : '') },
        { key: 'email', label: 'E-Mail', text: r => r.email },
        { key: 'role', label: 'Rolle', text: r => r.role || NoRole },
        { key: 'status', label: 'Status', text: r => Status[r.status] },
        { key: 'twoFactor', label: '2FA', text: r => TwoFactor[twoOf(r)] },
        { key: 'lastLogin', label: 'Letzter Login', text: r => stamp(r.lastLogin) || 'nie', sort: r => r.lastLogin ? Date.parse(r.lastLogin) : null, kind: 'date' },
        { key: 'created', label: 'Erstellt', text: r => new Date(r.created).toLocaleDateString(bastionLang.dates), sort: r => Date.parse(r.created), kind: 'date' },
    ];
    const column = key => Columns.find(c => c.key === key);
    const Default = () => ({ q: '', cols: {}, sort: '', dir: 1 });
    let state = Object.assign(Default(), { cols: bastionFilter.shared({}) || {} }), page = 1;
    function stamp(v) { return v ? new Date(v).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : ''; }

    const matches = r => { const q = state.q.toLowerCase(); return !q || [r.name, r.username, r.email, r.role || NoRole].some(v => (v || '').toLowerCase().includes(q)); };
    const colFilter = bastionFilter.columns({
        table: $('[data-users-head]').closest('table'), cols: () => state.cols, items: () => rows.filter(matches), label: k => column(k).label,
        value: (r, k) => column(k)?.text(r), sort: k => sorting.menu(k), change: () => { page = 1; render(); },
    });
    const sorting = window.bastionSort.list({ get: () => ({ key: state.sort, dir: state.dir }), set: (key, dir) => { state.sort = key; state.dir = dir; page = 1; render(); }, kind: k => column(k).kind });
    function filtered() {
        // Normal steht oben, wer zuletzt angemeldet war.
        const c = column(state.sort || 'lastLogin'), list = rows.filter(r => matches(r) && colFilter.pass(r)).sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers));
        return window.bastionSort.order(list, c.sort ?? c.text, state.sort ? state.dir : -1, { kind: c.kind ?? 'text' });
    }

    // ---- Tabelle ----
    const head = $('[data-users-head]'), body = $('[data-users-rows]'), per = $('[data-users-per]');
    if (may('delete')) head.append(el('th', 'sel'));
    const bulk = may('delete') && window.bastionBulk(head.closest('table'), {
        one: 'Benutzer', many: 'Benutzer', text: 'Laufende Sitzungen enden sofort.', done: () => refresh(),
        remove: r => post('Action', { user: r.id, op: 'delete' }),
    });
    for (const c of Columns) {
        const th = el('th'); th.dataset.col = c.key;
        th.append(sorting.button(c.key, c.label));
        th.append(colFilter.button(c.key));
        head.append(th);
    }
    head.append(el('th'));

    const initials = name => name.split(/[\s.]+/).filter(Boolean).slice(0, 2).map(w => w[0].toUpperCase()).join('') || '?';
    function row(r) {
        const tr = el('tr');
        tr.dataset.href = `/settings/users/${r.id}`;
        const name = el('td', 'host'), link = el('a', 'user-link');
        link.href = `/settings/users/${r.id}`;
        link.append(el('span', 'avatar', initials(r.name)), el('span', 'user-name', r.name));
        if (r.self) link.append(el('span', 'muted', '(Du)'));
        if (r.username !== r.name) link.dataset.tip = `Benutzername: ${r.username}`;
        name.append(link);
        const role = el('td');
        const sel = el('select', 'select'); sel.setAttribute('aria-label', `Rolle von ${r.name}`);
        if (!r.roleId) sel.append(new Option(NoRole, ''));
        sel.append(...roles.map(x => new Option(x.name, x.id)));
        sel.value = r.roleId || '';
        sel.disabled = !may('edit') || r.self;
        sel.addEventListener('change', () => setRole(r, sel));
        role.append(sel);
        if (r.extra) { const x = el('span', 'badge user-extra', `+${r.extra}`); x.dataset.tip = `${r.extra} zusätzliche ${r.extra === 1 ? 'Recht' : 'Rechte'} direkt am Benutzer`; role.append(x); }
        const status = el('td'), two = el('td');
        status.append(el('span', `user-badge ${r.status}`, Status[r.status]));
        const mark = el('span', `user-badge ${{ on: 'on', due: 'locked', exempt: 'off', off: 'off' }[twoOf(r)]}`, TwoFactor[twoOf(r)]);
        if (twoOf(r) === 'due') mark.dataset.tip = 'Pflicht, aber noch nicht eingerichtet. Bastion verlangt es bei der nächsten Seite oder Anmeldung.';
        two.append(mark);
        // Aktiv und trotzdem ausgenommen: Der Benutzer dürfte seine 2FA wieder entfernen.
        if (r.twoFactor && r.twoFactorRule === 'exempt') { const x = el('span', 'badge user-extra', 'Ausgenommen'); x.dataset.tip = 'Von der globalen 2FA-Pflicht ausgenommen'; two.append(x); }
        const more = el('td', 'user-more'), b = el('button', 'icon-button'); b.type = 'button'; b.dataset.menu = 'off';
        b.setAttribute('aria-label', `Aktionen für ${r.name}`); b.innerHTML = ico('M5 12h.01M12 12h.01M19 12h.01');
        b.addEventListener('click', e => { e.stopPropagation(); openMenu(r, b); });
        more.append(b);
        if (bulk) tr.append(r.self ? bulk.cell() : bulk.cell(r.id, r.name, r));
        // Ohne den ersten Eintrag: Die Zeile selbst öffnet den Benutzer schon.
        window.bastionRowMenu(tr, () => actionsOf(r).slice(1).filter(Boolean).map(([label, icon, run, cls]) => ({ label, icon, run, danger: cls === 'danger' })), r.name);
        tr.append(name, el('td', null, r.email || '–'), role, status, two, el('td', null, column('lastLogin').text(r)), el('td', 'muted', column('created').text(r)), more);
        return tr;
    }
    function pageNumbers(cur, pages) {
        const set = [...new Set([1, cur - 1, cur, cur + 1, pages])].filter(n => n >= 1 && n <= pages).sort((a, b) => a - b), out = [];
        for (const n of set) { const last = out[out.length - 1] || 0; if (n - last === 2) out.push(n - 1); else if (n - last > 2) out.push(0); out.push(n); }
        return out;
    }
    let views = null;
    function render() {
        views?.sync();
        const list = filtered(), size = Number(per.value), pages = Math.max(1, Math.ceil(list.length / size));
        page = Math.min(Math.max(1, page), pages);
        const from = (page - 1) * size, part = list.slice(from, from + size);
        sorting.mark(head);
        colFilter.draw(list.length, rows.filter(matches).length);
        if (part.length) body.replaceChildren(...part.map(row));
        else { const tr = el('tr'), td = el('td', 'empty-row', 'Kein Benutzer passt zu Suche und Filtern.'); td.colSpan = Columns.length + (bulk ? 2 : 1); tr.append(td); body.replaceChildren(tr); }
        $('[data-users-range]').textContent = list.length ? `${from + 1}–${from + part.length} von ${list.length}` : '0 von 0';
        const pager = $('[data-users-pager]');
        const btn = (text, to, off, label) => { const b = el('button', 'icon-button' + (to === page && !label ? ' on' : ''), text); b.type = 'button'; b.disabled = off; if (label) b.setAttribute('aria-label', label); b.addEventListener('click', () => { page = to; render(); }); return b; };
        pager.replaceChildren(btn('«', 1, page === 1, 'Erste Seite'), btn('‹', page - 1, page === 1, 'Vorherige Seite'),
            ...pageNumbers(page, pages).map(n => n ? btn(String(n), n, false) : el('span', 'muted', '…')),
            btn('›', page + 1, page === pages, 'Nächste Seite'), btn('»', pages, page === pages, 'Letzte Seite'));
    }

    // ---- Aktionen ----
    async function post(handler, params) {
        try {
            const r = await fetch(`/settings/users?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
            if (!r.ok) return { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
            return await r.json();
        } catch { return { ok: false, message: 'Der Server antwortet nicht.' }; }
    }
    const report = r => window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000);
    async function refresh() {
        try {
            const r = await fetch('/settings/users?handler=Rows', { headers: { Accept: 'application/json' }, cache: 'no-store' });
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
    /** Was mit einem Benutzer geht: [Text, Symbol, Funktion, Klasse], null = Linie. */
    function actionsOf(r) {
        const items = [[may('edit') ? 'Bearbeiten' : 'Ansehen', 'M4 20h4L19 9l-4-4L4 16zM13.5 6.5l4 4', () => { location.href = `/settings/users/${r.id}`; }]];
        const act = (op, question, opts) => async () => { if (question && !await window.bastionConfirm(question, opts)) return; report(await post('Action', { user: r.id, op })); await refresh(); };
        if (canManage) {
            if (may('edit')) items.push(['Benutzernamen ändern', 'M4 7V5h16v2M12 5v14M9 19h6', () => edit('user-rename', r)]);
            if (may('reset')) items.push(['Passwort zurücksetzen', 'M14.500 9.500a4 4 0 1 0-4 4c.500 0 1-.100 1.500-.300L14 15h2v2h2v2h3v-3l-6.800-6.800c.200-.500.300-1 .300-1.700z', () => edit('user-password', r)]);
            const rule = to => async () => { report(await post('TwoFactor', { user: r.id, rule: to })); await refresh(); };
            for (const to of Object.keys(Rules)) if (may('edit') && to !== r.twoFactorRule) items.push([{ global: '2FA-Pflicht wie global', required: '2FA zur Pflicht machen', exempt: 'Von der 2FA-Pflicht ausnehmen' }[to], 'M12 3l8 4v5c0 5-3.500 8-8 9-4.500-1-8-4-8-9V7z', rule(to)]);
            if (r.status === 'locked' && may('lock')) items.push(['Sperre aufheben', 'M7 11V8a5 5 0 0 1 9.6-2M5 11h14v10H5z', act('unlock')]);
            if (r.twoFactor && may('reset')) items.push(['2FA zurücksetzen', 'M4 12a8 8 0 1 0 2.3-5.7M4 4v5h5', act('2fa', `2FA von ${r.name} zurücksetzen? Authenticator-App, Passkeys und Wiederherstellungscodes werden entfernt.`, { ok: 'Zurücksetzen' })]);
            if (!r.self && may('lock')) {
                items.push(r.status === 'disabled' ? ['Aktivieren', 'M5 12l5 5L20 7', act('enable')]
                    : ['Deaktivieren', 'M5.6 5.6l12.8 12.8M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z', act('disable', `${r.name} deaktivieren? Laufende Sitzungen enden sofort.`, { ok: 'Deaktivieren' })]);
            }
            if (!r.self && may('delete')) {
                items.push(null, ['Löschen', 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', act('delete', `Benutzer ${r.name} löschen? Das lässt sich nicht rückgängig machen.`, { danger: true, ok: 'Löschen' }), 'danger']);
            }
        }
        return items;
    }
    function openMenu(r, button) {
        if (!menu.hidden && menu.dataset.id === r.id) { menu.hidden = true; return; }
        menu.replaceChildren(...actionsOf(r).map(i => {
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
    });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') menu.hidden = true; });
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
    views = window.bastionViews({
        menu: $('[data-users-views]'), listEl: $('[data-users-views-list]'), list: read('users-views'), url: '/api/me/user-views', token,
        state: () => state, full: s => Object.assign(Default(), s),
        apply: s => {
            state = Default();
            if (typeof s?.q === 'string') state.q = s.q;
            if (column(s?.sort)) { state.sort = s.sort; state.dir = s.dir > 0 ? 1 : -1; }
            for (const c of Columns) if (Array.isArray(s?.cols?.[c.key])) state.cols[c.key] = s.cols[c.key].map(String);
            search.value = state.q; page = 1; render();
        },
    });

    // ---- Umbenennen, Passwort zurücksetzen ----
    function edit(id, r) {
        const d = document.getElementById(id), form = d.querySelector('form');
        form.reset(); form.querySelector('[data-users-error]').hidden = true; form.dataset.user = r.id;
        const who = form.querySelector('[data-users-who]'), name = form.elements.namedItem('name');
        if (who) who.textContent = r.name === r.username ? r.name : `${r.name} (${r.username})`;
        if (name) name.value = r.username;
        d.showModal(); (name || form.elements.password).focus(); name?.select();
    }
    bastionFresh.each('form[data-users-handler]', form => {
        const d = form.closest('dialog'), error = form.querySelector('[data-users-error]'), submit = form.querySelector('[type=submit]');
        d.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => d.close()));
        d.addEventListener('close', () => { if (form.elements.password) form.elements.password.value = ''; });
        form.addEventListener('submit', async e => {
            e.preventDefault(); submit.disabled = true;
            const r = await post(form.dataset.usersHandler, { ...Object.fromEntries(new FormData(form)), user: form.dataset.user });
            submit.disabled = false;
            if (!r.ok) { error.textContent = r.message; error.hidden = false; return; }
            d.close(); report(r); await refresh();
        });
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
    bastionFresh.data('#users-data', next => { rows = next; render(); });
})();
