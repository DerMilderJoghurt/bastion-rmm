// Bastion RMM – Reiter „Benutzer“ und „Updates“ auf der Geräteseite.
(() => {
    'use strict';
    const root = document.querySelector('[data-admin]');
    if (!root) return;
    const kind = root.dataset.admin, base = root.dataset.base, os = root.dataset.os;
        // Offline zeigt der Reiter den gespeicherten Stand, Änderungen gehen dann nicht.
    const can = { password: root.dataset.canPassword === '1', manage: root.dataset.canManage === '1', install: root.dataset.canInstall === '1' }, may = right => window.bastionMay('localusers.' + right);
    // „Benutzer“ und „Gruppen“ (ab 0.70.2). Die Ansicht steht in der Adresse, damit Links und Neuladen sie treffen.
    window.bastionUserView = view => {
        root.querySelectorAll('[data-ug-view]').forEach(v => { v.hidden = v.dataset.ugView !== view; });
        root.querySelectorAll('[data-ug]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.ug === view)));
        const url = new URL(location.href);
        view === 'groups' ? url.searchParams.set('view', 'groups') : url.searchParams.delete('view');
        history.replaceState(history.state, '', url);
        window.dispatchEvent(new Event('resize'));
    };
    root.querySelectorAll('[data-ug]').forEach(b => b.addEventListener('click', () => { window.bastionUserView(b.dataset.ug); root.querySelector(`[data-ug-view="${b.dataset.ug}"] [data-ug="${b.dataset.ug}"]`)?.focus(); }));
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => root.querySelector(s);
    const rows = $('[data-live-rows]'), stateEl = $('[data-live-state]');
    if (!rows) return;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const td = (text, cls) => el('td', cls, text ?? '—');
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const fmtDate = d => d ? new Date(d).toLocaleDateString(bastionLang.dates) : '—';
    const fmtTime = d => d ? new Date(d).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const fmtBytes = n => !n ? '—' : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1).replace('.', bastionLang.comma)} MB` : `${(n / 1073741824).toFixed(1).replace('.', bastionLang.comma)} GB`;
    async function get(handler, refresh = false) {
        const res = await fetch(`${base}?handler=${handler}${refresh ? '&refresh=1' : ''}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
        return res.json();
    }
    async function post(handler, params) {
        const res = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return res.json();
    }
    // Oben rechts; in offenen Dialogen bleibt die Meldung im Dialog (Dialoge liegen über allem).
    function toast(text, ok, where = root) {
        if (where === root || !where.closest('dialog')) { window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000); return; }
        where.querySelectorAll(':scope > .live-toast').forEach(t => t.remove());
        const n = el('div', 'notice live-toast ' + (ok ? 'ok-box' : 'error-box'), text);
        where.prepend(n);
        setTimeout(() => n.remove(), ok ? 5000 : 9000);
    }
    function iconButton(label, path, fn, cls = '') {
        const b = el('button', 'icon-button ' + cls);
        b.type = 'button'; b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', fn);
        return b;
    }
    /** Normal ist nach dem Namen. Alles andere sortiert der Spaltenkopf, siehe sort.js. */
    const byName = list => list.slice().sort((a, b) => String(a.name ?? a.title ?? '').localeCompare(String(b.name ?? b.title ?? ''), bastionLang.numbers, { sensitivity: 'base', numeric: true }));
    const Grades = { Critical: 4, Important: 3, Moderate: 2, Low: 1 };
    window.bastionSort.values(rows.closest('table'), (x, key) => key === 'severity' ? Grades[x.severity] ?? 0 : key in x ? x[key] : '', { passwordChanged: 'date', lastLogon: 'date', severity: 'rank' });

    // ---------- Benutzer ----------
    const Icons = {
        key: 'M15 7a4 4 0 1 1-3.9 4.9L4 19v2h3v-2h2v-2h2l1.1-1.1A4 4 0 0 1 15 7zM16 9h.01',
        shield: 'M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z', crown: 'M3 18h18M4 8l4 4 4-7 4 7 4-4-2 10H6z',
        start: 'M8 5v14l11-7z', stop: 'M6 6l12 12M18 6L6 18', trash: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', unlock: 'M7 11V8a5 5 0 0 1 9.6-2M5 11h14v10H5z',
    };
    let users = [], mode = 'local';
    const dialog = root.querySelector('[data-user-dialog]');
    function renderUsers() {
        const q = ($('[data-live-filter]').value || '').trim().toLowerCase(), f = $('[data-users-filter]').value;
        let list = users;
        if (q) list = list.filter(u => [u.name, u.fullName, u.container, u.description].some(v => (v || '').toLowerCase().includes(q)));
        list = list.filter(u => window.bastionPick.has(f, [u.enabled ? 'enabled' : 'disabled', u.admin && 'admin', u.locked && 'locked']));
        $('[data-live-title]').textContent = `${mode === 'ad' ? 'AD-Benutzer' : 'Lokale Benutzer'} (${list.length}${list.length !== users.length ? ` von ${users.length}` : ''})`;
        document.querySelectorAll('[data-ug-count="users"]').forEach(b => { b.textContent = `${mode === 'ad' ? 'AD-Benutzer' : 'Benutzer'} ${list.length === users.length ? users.length : `${list.length} von ${users.length}`}`; });
        rows.closest('table').classList.toggle('bulk-none', !users.some(deletable));
        rows.replaceChildren(...byName(list).map(u => {
            const tr = el('tr');
            tr.sortItem = u;
            const name = el('td');
            name.append(el('span', 'sw-name', u.name));
            if (u.source === 'pve') name.append(' ', el('span', 'badge brand', 'Proxmox'));
            const managed = isManaged(u);
            if (managed) name.append(' ', el('span', 'badge brand', 'Bastion'));
            if (u.builtIn) name.append(' ', el('span', 'badge warn', 'Built-in'));
            const session = signedIn(u);
            if (session) name.append(' ', window.bastionSessions.badge(session.state, session.since));
            if (u.neverExpires) name.append(' ', el('span', 'badge', 'Kennwort läuft nie ab'));
            if (u.description) name.title = u.description;
            const status = el('td');
            status.append(el('span', 'badge ' + (u.enabled ? 'ok' : ''), u.enabled ? 'Aktiv' : 'Deaktiviert'));
            if (u.locked) status.append(' ', el('span', 'badge bad', 'Gesperrt'));
            const admin = el('td');
            if (u.admin) admin.append(el('span', 'badge brand', mode === 'ad' ? 'Domänen-Admin' : 'Admin')); else admin.textContent = '—';
            const act = el('td', 'live-actions');
            const pve = u.source === 'pve';
            if (!managed) {
                if (can.password && may('password.reset') && (!pve || u.name.endsWith('@pve'))) act.append(iconButton('Kennwort zurücksetzen', Icons.key, () => openDialog('password', u)));
                if (mode === 'ad' && can.password && may('password.unlock') && u.locked) act.append(iconButton('Entsperren', Icons.unlock, () => userOp(u, 'unlock')));
                if (mode === 'local' && can.manage && may('manage.admin') && !pve && !(u.builtIn && os !== 'windows'))
                    act.append(iconButton(u.admin ? 'Admin-Rechte entziehen' : 'Admin-Rechte geben', Icons.crown, () => userOp(u, 'admin', { admin: u.admin ? 'false' : 'true' }), u.admin ? 'on' : ''));
                if (can.manage && may('manage.switch') && !(pve && u.builtIn))
                    act.append(u.enabled ? iconButton('Deaktivieren', Icons.stop, () => userOp(u, 'disable'), 'danger') : iconButton('Aktivieren', Icons.start, () => userOp(u, 'enable')));
                if (deletable(u)) act.append(iconButton('Löschen', Icons.trash, () => userOp(u, 'delete'), 'danger'));
            }
            tr.append(deletable(u) ? bulk.cell(`${u.source || ''}|${u.name}`, u.name, u) : bulk.cell(), name, td(u.fullName, 'muted'));
            if (mode === 'ad') tr.append(td(u.container, 'muted fine'));
            tr.append(status, admin, td(fmtDate(u.passwordChanged), 'muted'), td(fmtTime(u.lastLogon), 'muted'), act);
            return tr;
        }));
    }
    /** Ist dieses Konto gerade angemeldet? Gleiche Namen aus einer Domäne zählen nicht zum lokalen Konto. */
    const signedIn = u => u.source === 'pve' ? null : window.bastionSessions?.now?.users.find(s => {
        const [name, domain] = s.user.toLowerCase().split('\\').reverse();
        return name === u.name.toLowerCase() && (mode === 'ad' || !domain || domain === (root.dataset.computer || '').toLowerCase());
    });
    if (kind === 'users') document.addEventListener('bastion:sessions', () => { if (users.length) renderUsers(); });
    const deletable = u => mode === 'local' && can.manage && may('manage.delete') && !u.builtIn && !isManaged(u);
    // Dieses Konto verwaltet Bastion. Ein Kennwort von Hand würde beim nächsten Wechsel ohnehin überschrieben.
    const isManaged = u => mode === 'local' && window.bastionAdminAccount && u.name.toLowerCase() === window.bastionAdminAccount.toLowerCase();
    const bulk = kind === 'users' && window.bastionBulk(rows.closest('table'), {
        one: 'Benutzer', many: 'Benutzer', text: 'Die Benutzerordner bleiben erhalten.', done: () => loadUsers(true),
        async remove(u) { setState(`${u.name}: wird gelöscht …`, 'maint'); return post('User', { op: 'delete', name: u.name }); },
    });
    async function userOp(u, op, extra = {}) {
        const text = {
            disable: `„${u.name}“ deaktivieren? Der Benutzer kann sich danach nicht mehr anmelden.`,
            delete: u.source === 'pve' ? `Proxmox-Benutzer „${u.name}“ löschen? Das lässt sich nicht rückgängig machen.`
                : `Benutzer „${u.name}“ löschen? Das lässt sich nicht rückgängig machen. Der Benutzerordner bleibt erhalten.`,
            admin: u.admin ? `„${u.name}“ die Admin-Rechte entziehen?` : `„${u.name}“ Admin-Rechte geben?`,
        }[op];
        if (text && !await bastionConfirm(text)) return;
        setState(`${u.name}: wird geändert …`, 'maint');
        const r = await post('User', { op, name: u.name, ...extra });
        toast(r.message, r.ok);
        await loadUsers(true);
    }
    function randomPassword() {
        const sets = ['ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!#%+-_=?'];
        // Gleichmäßig verteilt: Werte aus dem angebrochenen Rest am oberen Ende werden neu gezogen.
        const below = n => {
            const limit = 2 ** 32 - 2 ** 32 % n, buf = new Uint32Array(1);
            do crypto.getRandomValues(buf); while (buf[0] >= limit);
            return buf[0] % n;
        };
        const all = sets.join(''), chars = Array.from({ length: 16 }, (_, i) => { const set = sets[i] ?? all; return set[below(set.length)]; });
        for (let i = chars.length - 1; i > 0; i--) { const j = below(i + 1); [chars[i], chars[j]] = [chars[j], chars[i]]; }
        return chars.join('');
    }
    let dialogOp = 'create', dialogUser = null;
    // ---- Gruppen beim Anlegen (ab 0.71.0), Vorgabe „Benutzer“ ----
    let groupData = null, picked = new Set();
    const part = name => dialog.querySelector(`[data-user-groups${name}]`);
    async function loadGroups() {
        groupData = null; picked = new Set(); part('').replaceChildren(el('li', 'muted', 'Lädt …')); part('-search').value = ''; syncGroups();
        try { groupData = await get('UserGroups'); } catch (e) { part('').replaceChildren(el('li', 'muted', e.message)); return; }
        groupData.groups.filter(g => g.standard).forEach(g => picked.add(g.id));
        drawGroups();
    }
    function drawGroups() {
        if (!groupData) return;
        const q = part('-search').value.trim().toLocaleLowerCase('de'), few = groupData.groups.length < 8;
        part('-search').hidden = few;
        const list = groupData.groups.filter(g => !q || `${g.name} ${g.comment || ''}`.toLocaleLowerCase('de').includes(q));
        part('').replaceChildren(...list.map(g => {
            const li = el('li'), label = el('label', 'check'), box = el('input'), text = el('span', 'lg-name', g.name);
            box.type = 'checkbox'; box.checked = picked.has(g.id); box.dataset.noDraft = '';
            // Agents vor der 0.79.0 nehmen jedes neue Konto in „Benutzer“ auf.
            box.disabled = groupData.old && g.standard;
            box.addEventListener('change', () => { box.checked ? picked.add(g.id) : picked.delete(g.id); syncGroups(); });
            if (g.comment) text.append(el('small', 'muted', g.comment));
            label.append(box, text); li.append(label);
            return li;
        }));
        if (!list.length) part('').append(el('li', 'muted', 'Keine Gruppe passt zur Suche.'));
        syncGroups();
    }
    function syncGroups() {
        const chosen = (groupData?.groups || []).filter(g => picked.has(g.id)), admin = chosen.find(g => g.admin), ruled = chosen.find(g => g.ruled);
        part('-count').textContent = chosen.length ? chosen.map(g => g.name).join(', ') : groupData ? 'keine' : '';
        part('-admin').hidden = !admin;
        part('-admin').textContent = admin ? `Wer in „${admin.name}“ steht, darf auf dem Gerät alles: Programme installieren, Einstellungen ändern und fremde Dateien lesen.` : '';
        const notes = [ruled && `Für „${ruled.name}“ gleicht eine Regel die Mitglieder ab. Steht das Konto dort nicht, entfernt Bastion es wieder.`,
            groupData?.old ? 'Weitere Gruppen gibt es ab Agent 0.79.0.' : groupData && !groupData.all && os === 'windows' && 'Weitere Gruppen erscheinen, sobald sie gelesen sind und du lokale Gruppen verwalten darfst.'].filter(Boolean);
        part('-note').hidden = !notes.length; part('-note').textContent = notes.join(' ');
    }
    function openDialog(op, u) {
        dialogOp = op; dialogUser = u;
        const form = dialog.querySelector('[data-user-form]');
        form.reset();
        form.password.type = 'password';
        dialog.querySelector('[data-user-error]').hidden = true;
        const create = op === 'create';
        dialog.querySelector('[data-user-dialog-title]').textContent = create ? (os === 'windows' ? 'Lokalen Benutzer anlegen' : 'Benutzer anlegen') : `Kennwort für „${u.name}“ zurücksetzen`;
        dialog.querySelector('[data-user-name-field]').hidden = !create;
        dialog.querySelector('[data-user-full-field]').hidden = !create;
        dialog.querySelector('[data-user-admin-field]').hidden = !create;
        // Proxmox-Benutzer kennen keinen Kennwortablauf.
        const pve = u?.source === 'pve';
        form.neverexpires.closest('label').hidden = pve;
        form.mustchange.closest('label').hidden = pve;
        form.name.required = create;
        form.name.maxLength = os === 'windows' ? 20 : 32;
        if (create) loadGroups();
        dialog.querySelector('[data-user-submit]').textContent = create ? 'Benutzer anlegen' : 'Kennwort setzen';
        dialog.showModal();
        (create ? form.name : form.password).focus();
    }
    if (dialog) {
        dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
        const form = dialog.querySelector('[data-user-form]');
        dialog.querySelector('[data-pw-toggle]').addEventListener('click', () => { form.password.type = form.password.type === 'password' ? 'text' : 'password'; });
        // Beides zugleich geht nicht: wer nie ablaufen lässt, muss es auch nicht ändern.
        form.neverexpires.addEventListener('change', () => { if (form.neverexpires.checked) form.mustchange.checked = false; });
        form.mustchange.addEventListener('change', () => { if (form.mustchange.checked) form.neverexpires.checked = false; });
        dialog.querySelector('[data-pw-generate]').addEventListener('click', () => { form.password.value = randomPassword(); form.password.type = 'text'; });
        part('-search').addEventListener('input', drawGroups);
        part('-search').addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
        form.addEventListener('submit', async e => {
            e.preventDefault();
            const btn = dialog.querySelector('[data-user-submit]'), err = dialog.querySelector('[data-user-error]');
            btn.disabled = true;
            const params = { op: dialogOp, name: dialogOp === 'create' ? form.name.value.trim() : dialogUser.name, password: form.password.value, mustchange: form.mustchange.checked ? 'true' : 'false', neverexpires: form.neverexpires.checked ? 'true' : 'false' };
            if (dialogOp === 'create') Object.assign(params, { fullname: form.fullname.value.trim(), picked: groupData ? 'true' : 'false', groups: [...picked].join(',') });
            const r = await post('User', params);
            btn.disabled = false;
            if (!r.ok) { err.textContent = r.message; err.hidden = false; return; }
            dialog.close();
            toast(r.message, true);
            loadUsers(true);
        });
    }
    $('[data-user-create]')?.addEventListener('click', () => openDialog('create'));
    async function loadUsers(refresh = false) {
        try {
            const r = await get('Users', refresh);
            if (!stand.show(r)) return;
            mode = r.data.mode; users = r.data.users;
            root.querySelectorAll('[data-ad-only]').forEach(e => e.hidden = mode !== 'ad');
            const create = $('[data-user-create]');
            if (create) create.hidden = mode !== 'local' || !can.manage || !may('manage.create');
            $('[data-users-hint]').textContent = mode === 'ad'
                ? `Domänencontroller: Benutzer der Domäne ${r.data.domain || ''}. Kennwörter zurücksetzen, Konten entsperren, aktivieren und deaktivieren.`
                : os === 'windows' ? 'Lokale Benutzer des Geräts.' : (users.some(u => u.source === 'pve') ? 'root und Benutzer des Geräts mit UID ab 1000 (übrige Systemkonten ausgeblendet) sowie die Benutzer der Proxmox-Oberfläche.' : 'root und Benutzer des Geräts mit UID ab 1000 (übrige Systemkonten ausgeblendet).');
            if (stand.offline) $('[data-users-hint]').textContent += ' Das Gerät ist offline, Änderungen merkt Bastion vor.';
            render();
        } catch (e) { setState(e.message, ''); }
    }

    // ---------- Updates ----------
    let state = null, selected = new Set(), timer = null;
    /** Ältere Agents nehmen nur einen Auftrag auf einmal an. Ab 0.84.0 reihen sie ein, dann bleiben alle Knöpfe frei. */
    const blocked = () => !!state?.job && !state.queue;
    const Queue = window.bastionInstalls;
    const StatusText = { available: 'Verfügbar', downloaded: 'Heruntergeladen', installed: 'Installiert', partial: 'Teilweise fehlgeschlagen', failed: 'Fehlgeschlagen', pending: 'Ausstehend' };
    const StatusCls = { available: 'info', downloaded: 'info', installed: 'ok', partial: 'warn', failed: 'bad', pending: 'warn' };
    const SeverityText = { Critical: 'Kritisch', Important: 'Wichtig', Moderate: 'Mittel', Low: 'Niedrig' };
    const SeverityCls = { Critical: 'bad', Important: 'warn', Moderate: '', Low: '' };
    // Updates des Betriebssystems und Updates für Programme stehen getrennt, jede Liste mit eigener Auswahl und eigenem „Alle installieren“ (ab 0.87.0).
    const SystemName = os === 'windows' ? 'Windows' : os === 'macos' ? 'macOS' : 'System';
    const Programs = new Set(['winget', 'office', 'mau', 'brew', 'cask', 'snap', 'flatpak', 'truenas', 'plugin', ...(window.bastionSources || []).map(s => s.id)]);
    const isProgram = u => Programs.has(u.source) || u.source === 'homeassistant' && !['core', 'os', 'supervisor'].includes(u.id.slice(u.id.indexOf(':') + 1));
    /** Updates von macOS meldet der Agent bei den weiteren Quellen. */
    const isMacOs = x => os === 'macos' && x.source === 'macos';
    /** Optionale Windows-Updates stehen unten, zählen nirgends mit und gehen nur einzeln oder ausgewählt. */
    const needed = list => list.filter(u => !u.optional);
    const systemList = () => [...byName([...state.available.filter(u => !isProgram(u)), ...(state.extras || []).filter(isMacOs)
        .map(x => ({ id: x.id, title: x.name, category: 'macOS', status: 'available', rebootRequired: x.rebootRequired, currentVersion: x.version, newVersion: x.available, note: x.note, extra: x }))]), ...byName((state.optional || []).map(u => ({ ...u, optional: true })))];
    const appList = () => byName(state.available.filter(isProgram));
    const isList = () => view === 'system' || view === 'apps';
    const current = () => view === 'apps' ? appList() : systemList();
    const extraList = () => (state?.extras || []).filter(x => !isMacOs(x));
    let opened = false;
    // Was das Patchmanagement über ein Windows-Update entscheidet, kommt mit der Karte „Geltende Patch-Regeln“ (js/patching.js).
    let patch = new Map(), patchManage = false;
    document.addEventListener('bastion:patching', e => { patch = new Map(e.detail.updates.map(u => [u.id, u])); patchManage = e.detail.manage; for (const [id, u] of patch) if (u.effect === 'blocked') selected.delete(id); if (state) renderUpdates(); });
    const barred = u => !u.extra && patch.get(u.id)?.effect === 'blocked';
    const patchRule = u => window.bastionPatching?.device?.blocks.find(b => b.id === patch.get(u.id)?.rule);
    function selectCell(u) {
        const c = el('td', 'sel'), why = u.extra ? unselectable(u.extra) : barred(u) ? 'Das Update ist gesperrt.' : '';
        if (why) { const none = el('span', 'muted', '–'); none.dataset.tip = why; c.append(none); return c; }
        const box = el('input'); box.type = 'checkbox'; box.checked = selected.has(u.id); box.setAttribute('aria-label', `${u.title} auswählen`);
        box.addEventListener('change', () => { if (box.checked) selected.add(u.id); else selected.delete(u.id); updateButtons(); });
        c.append(box);
        return c;
    }
    function actionCell(u) {
        const act = el('td', 'live-actions'), run = runState(u.id, !u.extra);
        if (run) act.append(run);
        else if (barred(u)) { const r = patchRule(u), a = el('a', 'badge bad', 'Gesperrt'); a.href = `/patch-management?tab=blocks${r ? `&open=${r.id}` : ''}`; if (r) a.dataset.tip = `${r.name}\n${r.text}\n${bastionSay(r.scope)}`; act.append(a); }
        else if (u.extra && !u.extra.action) act.append(el('span', 'muted fine', 'Nur Anzeige'));
        else if (can.install) {
            const b = el('button', 'button secondary small', 'Aktualisieren'); b.type = 'button'; b.disabled = blocked();
            b.addEventListener('click', () => u.extra ? runExtra(u.extra) : updateOp('install', [u.id], u.title));
            act.append(b);
            if (!u.extra && packageOf(u.id) && Again.can(packageOf(u.id))) act.append(againIcon(u.id, u.title));
        }
        if (os === 'windows' && patchManage && !u.extra && !isProgram(u) && !barred(u)) act.append(window.bastionDom.iconButton('M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM5.7 5.7l12.6 12.6', 'Update sperren', () => window.bastionPatching.block(window.bastionPatching.blockFrom(u), () => window.bastionPatching.reload())));
        return act;
    }
    function titleCell(u) {
        const title = el('td', 'upd-title'); title.append(el('span', 'sw-name', u.title));
        if (u.optional) { const o = el('span', 'badge outline', 'Optional'); o.dataset.tip = 'Windows bietet dieses Update nur zur Auswahl an. Es zählt nicht als ausstehend. Ob es von selbst kommt, bestimmen seine Kategorie und die Richtlinie.'; title.append(' ', o); }
        if (u.rebootRequired) title.append(' ', el('span', 'badge warn', 'Neustart'));
        return title;
    }
    /** Windows nennt nur, was höchstens geladen wird. Unbrauchbare Angaben lässt der Server weg (UpdateSizes.cs). */
    function sizeCell(u) {
        const c = td(fmtBytes(u.sizeBytes), 'num');
        if (os !== 'windows' || u.source) return c;
        if (u.sizeBytes) c.textContent = `max. ${fmtBytes(u.sizeBytes)}`;
        c.dataset.tip = u.sizeBytes ? 'So viel lädt Windows höchstens. Oft ist es weniger.' : 'Windows nennt für dieses Update keine brauchbare Größe.';
        return c;
    }
    function systemRow(u) {
        const tr = el('tr'), title = titleCell(u);
        tr.sortItem = u;
        if (can.install) tr.append(selectCell(u));
        if (u.newVersion && (u.currentVersion || !u.title.includes(u.newVersion))) { const v = el('span', 'muted fine sw-path'); if (u.currentVersion) v.append(`Installiert: ${u.currentVersion} → `); v.append(el('span', 'badge info', u.newVersion)); title.append(v); }
        if (u.note) title.append(el('span', 'muted fine upd-note', u.note));
        const sev = el('td'); if (u.severity) sev.append(el('span', 'badge ' + (SeverityCls[u.severity] ?? ''), SeverityText[u.severity] || u.severity)); else sev.textContent = '—';
        const st = el('td'); st.append(el('span', 'badge ' + (StatusCls[u.status] || ''), StatusText[u.status] || u.status));
        tr.append(title, td(u.kb, 'mono fine'), td(u.category, 'muted'), sev, sizeCell(u), st, actionCell(u));
        return tr;
    }
    function appRow(u) {
        const tr = el('tr'), next = el('td');
        tr.sortItem = u;
        if (can.install) tr.append(selectCell(u));
        if (u.newVersion) next.append(el('span', 'badge info', u.newVersion)); else next.textContent = '—';
        tr.append(titleCell(u), td(FailedSource[u.source] || u.source, 'muted'), td(u.currentVersion || 'unbekannt', 'mono fine'), next, actionCell(u));
        return tr;
    }
    function renderUpdates() {
        if (!state) return;
        const system = systemList(), count = needed(system).length, apps = appList(), own = view === 'apps' ? apps : system;
        // Beim Öffnen gleich dorthin, wo etwas ansteht.
        if (!opened && state.scannedUtc) { opened = true; if (view === 'system' && !count && apps.length) { showView('apps'); return; } }
        $('[data-upd-view="system"]').textContent = `${SystemName} (${count})`;
        $('[data-upd-view="apps"]').textContent = `Programme (${apps.length})`;
        // Eine Firewall oder ein Linux-Server ohne Snap und Flatpak hat keine Programme, die sich einzeln aktualisieren.
        $('[data-upd-view="apps"]').hidden = !apps.length && !['windows', 'macos'].includes(os) && !(state.managers || []).some(m => Programs.has(m)) && state.source !== 'homeassistant';
        if ($('[data-upd-view="apps"]').hidden && view === 'apps') { showView('system'); return; }
        if (isList()) {
            $('[data-live-title]').textContent = view === 'apps' ? `Programm-Updates (${apps.length})` : os === 'windows' ? `Windows-Updates (${count})` : os === 'macos' ? `macOS-Updates (${system.length})` : `System-Updates (${system.length})`;
            const from = [...new Set((view === 'apps' ? [...(state.managers || []).filter(m => Programs.has(m)), ...own.map(u => u.source)] : [os === 'macos' ? 'macos' : state.source]).filter(Boolean).map(m => SourceName[m] || m))];
            $('[data-upd-meta]').textContent = [from.length ? `Quelle: ${from.join(', ')}` : '', state.scannedUtc ? `zuletzt gesucht ${fmtTime(state.scannedUtc)}` : 'noch nicht gesucht'].filter(Boolean).join(' · ');
        }
        // data-quiet: Alle Gründe sind in den Einstellungen ausgeblendet.
        $('[data-upd-reboot]').hidden = !state.rebootPending || !!$('[data-upd-reboot]').dataset.quiet;
        const none = text => state.scannedUtc ? text : state.job ? 'Wird geprüft …' : 'Noch nicht gesucht.';
        rows.replaceChildren(...(system.length ? system.map(systemRow) : [emptyRow(can.install ? 8 : 7, none('Keine offenen Updates für das System.'))]));
        $('[data-upd-apps]').replaceChildren(...(apps.length ? apps.map(appRow) : [emptyRow(can.install ? 6 : 5, none('Keine offenen Updates für Programme.'))]));
        renderExtras();
        $('[data-upd-view="history"]').textContent = `Verlauf (${state.history.length})`;
        const q = ($('[data-upd-history-filter]').value || '').toLowerCase();
        const hist = state.history.filter(h => !q || h.title.toLowerCase().includes(q) || (h.kb || '').toLowerCase().includes(q));
        root.querySelector('[data-upd-history-title]').textContent = `Verlauf (${hist.length})`;
        root.querySelector('[data-upd-history]').replaceChildren(...(hist.length ? hist.slice(0, 2000).map(h => {
            const tr = el('tr');
            tr.sortItem = h;
            // Windows hat es installiert, dabei aber Fehler gemeldet: Dann steht zum Status auch eine Fehlernummer.
            const how = h.status === 'installed' && h.reason ? 'partial' : h.status, st = el('td'); st.append(el('span', 'badge ' + (StatusCls[how] || ''), StatusText[how] || how));
            // Bei Programmen steht in „category“ nur noch einmal die Quelle.
            const type = h.source && !h.category?.startsWith('Übernahme') ? 'Update' : h.category;
            tr.append(td(h.title), td(FailedSource[h.source] || h.source || SystemSource(), 'muted'), td(h.kb, 'mono fine'), td(type, 'muted'), td(fmtTime(h.date), 'muted'), st);
            return tr;
        }) : [emptyRow(6, 'Kein Verlauf vorhanden.')]));
        renderFailed();
        const prog = $('[data-upd-progress]');
        prog.hidden = !state.job;
        if (state.job) {
            // 0 heißt: Es läuft, aber niemand weiß, wie lange noch. Dann läuft der Balken, statt eine Zahl zu behaupten.
            $('[data-upd-bar]').style.width = state.progress > 0 ? `${state.progress}%` : '';
            prog.classList.toggle('open-end', !(state.progress > 0));
            $('[data-upd-job]').textContent = state.jobMessage || '';
            setState(['scan', 'appscan'].includes(state.job) ? 'Suche läuft' : 'Installation läuft', 'maint');
        } else if (state.lastError) setState('Fehler: ' + state.lastError, 'bad');
        if (!state.supported) setState('Auf diesem System nicht unterstützt', '');
        renderLog();
        updateButtons();
    }
    // Weitere Quellen (Agent ab 0.67.0): jede Zeile für sich, nichts davon läuft über „Alle installieren“ bei System und Programmen.
    const sources = window.bastionSources || [], sourceNames = Object.fromEntries(sources.map(s => [s.id, s.name]));
    const ExtraSource = { ...Object.fromEntries(sources.map(s => [`without:${s.id}`, `Ohne ${s.name}`])), macos: 'macOS', brewadopt: 'Ohne Homebrew', sparkle: 'Eigener Updater', docker: 'Docker-Image', firmware: 'Firmware', service: 'Dienst mit altem Stand', msproducts: 'Windows Update', store: 'Microsoft Store', vendor: 'BIOS und Treiber', office: 'Microsoft 365 / Office' };
    const SourceName = { apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', macos: 'macOS', winget: 'Winget', ...sourceNames, brew: 'Homebrew', cask: 'Homebrew', snap: 'Snap', flatpak: 'Flatpak', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', opnsense: 'OPNsense', homeassistant: 'Home Assistant', truenas: 'TrueNAS', plugin: 'Unraid', mau: 'Microsoft AutoUpdate', office: 'Microsoft 365 / Office', windows: 'Windows Update' };
    const ExtraAction = { install: 'Installieren', adopt: 'Übernehmen', restart: 'Neu starten', enable: 'Einschalten', trigger: 'Aktualisieren', scan: 'Suchen', setup: 'Einrichten' };
    function extraQuestion(x) {
        if (x.id === 'vendor:bios') return `BIOS-Update „${x.name}“ einspielen? Das Gerät muss am Netzteil hängen. BitLocker wird bis zum nächsten Neustart angehalten. Bastion startet nicht neu, das BIOS wird erst beim nächsten Neustart beschrieben. Dabei darf das Gerät nicht ausgeschaltet werden.`;
        if (x.id === 'vendor:driver') return `${x.name}? ${x.note || ''} Bastion startet nicht neu.`;
        if (x.action === 'setup') return `${x.name} einrichten? ${x.note || ''}`;
        if (x.action === 'adopt') return `„${x.name}“ mit Homebrew übernehmen? Homebrew ersetzt das Programm durch Version ${x.available} und hält es künftig aktuell. Einstellungen und Daten bleiben.${batch() ? '' : ' Die App muss dafür geschlossen sein.'}`;
        if (x.action === 'takeover') {
            const [source, id] = x.id.slice('takeover:'.length).split('/');
            return window.bastionTakeoverQuestion({ source, package: id, name: x.name, version: x.available, installed: x.version, sure: true, newer: true });
        }
        if (x.action === 'enable') return `„${x.name}“ einschalten? Windows Update bietet danach auch Updates für andere Produkte von Microsoft an, die auf dem Gerät installiert sind.`;
        if (x.action === 'trigger') return 'Microsoft Store jetzt nach Updates suchen und sie laden lassen?';
        if (x.action === 'restart') return `Dienst „${x.name}“ neu starten? ${x.note || ''}`;
        return x.action === 'scan' ? null : `„${x.name}“ installieren?`;
    }
    // Programme, die Bastion für das Update beenden und danach wieder starten kann (Agent ab 0.75.0, Windows und Mac).
    const batch = () => Array.isArray(state?.runs);
    const closable = x => batch() && (os === 'windows' || os === 'macos') && (['adopt', 'takeover'].includes(x.action) || ['winget', 'cask', 'mau'].includes(x.source) || !!sourceNames[x.source]);
    const QuitChoices = (one, skip) => [
        { value: '', label: 'Nicht beenden', hint: skip },
        { value: 'ask', label: 'Beenden, aktualisieren, starten', hint: `${one ? 'Ist das Programm geöffnet, schließt es sich' : 'Geöffnete Programme schließen sich'} beim angemeldeten Benutzer kurz und ${one ? 'startet' : 'starten'} danach wieder. Reagiert ${one ? 'es' : 'eines'} 30 Sekunden lang nicht, etwa wegen eines ungespeicherten Dokuments, bleibt dort alles, wie es ist.` },
        { value: 'force', label: 'Beenden erzwingen', hint: 'Wie oben, aber was nach 30 Sekunden noch läuft, wird hart beendet. Nicht gespeicherte Änderungen des Benutzers gehen verloren.', danger: true },
    ];
    const askQuit = (text, value, one, skip, items) => window.bastionChoose(text, { value, items, ok: 'Installieren', legend: one ? 'Wenn das Programm geöffnet ist' : 'Wenn Programme geöffnet sind', choices: QuitChoices(one, skip) });
    const Skipped = 'Bei Übernahmen bleibt ein geöffnetes Programm unverändert und steht danach unter „Fehlgeschlagen“.';

    const allowed = x => x.action === 'restart' ? root.dataset.canRestart === '1' : x.action === 'takeover' ? root.dataset.canSoftware === '1' && window.bastionMay('software.install.source') : can.install;
    /** Warum sich eine Zeile nicht auswählen lässt; leer = sie lässt sich auswählen. */
    function unselectable(x) {
        if (!x.action) return x.note || 'Bastion kann diesen Eintrag nur anzeigen.';
        if (!allowed(x)) return 'Dafür fehlt dir das Recht.';
        if (x.id === 'vendor:bios') return 'Das BIOS lässt sich nur einzeln aktualisieren.';
        return ['install', 'adopt', 'takeover', 'trigger'].includes(x.action) ? '' : 'Diese Aktion geht nur einzeln über den Knopf in der Zeile.';
    }
    const target = x => x.action === 'adopt' ? 'wird von Homebrew übernommen' : x.action === 'takeover' ? `wird von ${sourceNames[x.source.slice('without:'.length)] || 'der Paketquelle'} übernommen` : x.action === 'trigger' ? 'sucht und lädt selbst' : 'wird installiert';
    async function runExtras(all, chosen) {
        const can = all.filter(x => !unselectable(x)), picked = can.filter(x => chosen.has(x.id)), list = picked.length ? picked : can;
        if (!list.length) return;
        if (list.length === 1) { chosen.clear(); return runExtra(list[0]); }
        const moves = list.some(x => x.action === 'adopt' || x.action === 'takeover');
        const text = `${picked.length ? list.length : `Alle ${list.length}`} Einträge installieren? ` + (moves ? 'Übernommene Programme ersetzt die Paketquelle durch ihre aktuelle Fassung und hält sie künftig aktuell. Einstellungen und Daten bleiben. ' : '') + 'Es geht der Reihe nach, ein Fehler hält die übrigen nicht auf.';
        const items = list.map(x => `${x.name}${x.available ? ' ' + x.available : ''}: ${target(x)}`);
        const quit = list.some(closable) ? await askQuit(text, '', false, Skipped, items) : await window.bastionChoose(text, { items, ok: 'Installieren', choices: [{ value: '', label: 'Nacheinander installieren' }] });
        if (quit === null) return;
        const r = await post('Updates', { op: 'extra', ids: list.map(x => x.id).join(','), name: list.map(x => x.name).join(', ').slice(0, 118), quit });
        toast(r.message, r.ok);
        if (r.ok) chosen.clear();
        Queue?.refresh();
        setTimeout(() => loadUpdates(true), 300);
    }
    async function runExtra(x, preset = '') {
        const question = extraQuestion(x);
        let quit = '';
        if (closable(x)) {
            quit = await askQuit(question, preset, true, x.action === 'adopt' ? 'Ist es geöffnet, passiert nichts und der Eintrag steht danach unter „Fehlgeschlagen“.' : 'Bastion rührt das geöffnete Programm nicht an. Das Update kann dann scheitern.');
            if (quit === null) return;
        } else if (question && !await bastionConfirm(question)) return;
        const restart = x.action === 'restart';
        const r = restart ? await post('Service', { name: x.id.slice('service:'.length), op: 'restart' }) : await post('Updates', { op: 'extra', extra: x.id, name: x.name, quit });
        toast(r.message, r.ok);
        // Nach dem Neustart eines Dienstes neu suchen, damit die Zeile verschwindet.
        if (r.ok && restart) await post('Updates', { op: 'scan' });
        Queue?.refresh();
        setTimeout(() => loadUpdates(true), 300);
    }
    // ---- Neu installieren (ab 0.80.0) ----
    const Again = window.bastionReinstall;
    /** „quelle:paket“ zu einem Eintrag der Updates, leer bei Windows-Updates, Firmware und Übernahmen. */
    const packageOf = id => {
        if (!id.includes(':')) return ['apt', 'dnf', 'zypper', 'pacman'].includes(state.source) ? `${state.source}:${id}` : '';
        return [...(state.managers || []), 'snap', 'flatpak'].includes(id.slice(0, id.indexOf(':'))) ? id : '';
    };
    const againItem = (id, name) => ({ agent: base.split('/').pop(), package: packageOf(id), name });
    function againIcon(id, name) {
        const b = window.bastionDom.iconButton(Again.Icon, 'Neu installieren …', () => Again.open([againItem(id, name)]));
        b.setAttribute('aria-label', 'Neu installieren');
        return b;
    }
    const againPicked = () => (state && isList() ? current() : []).filter(u => !u.extra && selected.has(u.id) && packageOf(u.id) && Again.can(packageOf(u.id)));
    $('[data-upd-reinstall]')?.addEventListener('click', async () => {
        const r = await Again.open(againPicked().map(u => againItem(u.id, u.title)));
        if (r?.some(x => x.ok)) { selected.clear(); render(); }
    });

    // Fehlgeschlagen und seither nicht nachgeholt (FailedUpdates auf dem Server). „Erneut versuchen“ nur, wenn das Update noch ansteht.
    const FailedSource = { ...ExtraSource, winget: 'Winget', ...sourceNames, brew: 'Homebrew (Terminal)', cask: 'Homebrew (App)', snap: 'Snap', flatpak: 'Flatpak', mau: 'Microsoft AutoUpdate', adopt: 'Homebrew (Übernahme)', apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', opnsense: 'OPNsense', homeassistant: 'Home Assistant', truenas: 'TrueNAS', plugin: 'Unraid' };
    function retry(f, preset = '') {
        const extra = (state.extras || []).find(x => x.id === f.id && x.action);
        if (extra) return runExtra(extra, preset);
        return updateOp('install', f.id === 'packages:all' ? state.available.filter(u => !u.source).map(u => u.id) : [f.id], f.title, preset);
    }
    /** Woher Einträge im Verlauf ohne eigene Quelle kommen. */
    const SystemSource = () => os === 'windows' ? 'Windows Update' : os === 'macos' ? 'macOS' : SourceName[state.source] || state.source;
    /** Was der Agent zu fehlgeschlagenen Updates geschickt hat (ab 0.76.1), nach Kennung. */
    let causes = new Map(), causesOf = '';
    async function loadCauses(list) {
        const now = list.map(f => f.id + f.date).join('\n');
        if (now === causesOf) return;
        causesOf = now;
        try {
            const r = await fetch('/install-errors?' + new URLSearchParams({ handler: 'Data', agent: base.split('/').pop() }), { headers: { Accept: 'application/json' } });
            if (!r.ok || r.redirected) return;
            const rows = (await r.json()).rows.filter(x => !x.fixed && x.action !== 'uninstall').reverse();
            causes = new Map(rows.map(x => [x.key.toLowerCase(), x]));
            renderFailed();
        } catch { }
    }
    function renderFailed() {
        const list = state.failures || [], text = `Fehlgeschlagen (${list.length})`;
        $('[data-upd-view="failed"]').textContent = $('[data-upd-failed-title]').textContent = text;
        $('[data-upd-failed]').replaceChildren(...(list.length ? list.map(f => {
            const tr = el('tr'), name = el('td', 'upd-title'), act = el('td', 'live-actions');
            tr.sortItem = f;
            name.append(el('span', 'sw-name', f.title));
            if (f.version && !f.title.includes(f.version)) name.append(' ', el('span', 'badge info', f.version));
            const known = causes.get(f.id.toLowerCase());
            name.append(el('span', 'muted fine upd-note', known && known.causeKey !== 'unknown' ? known.cause : f.reason || 'Das System nennt keinen Grund.'));
            if (known) act.append(window.bastionInstallError.button({ id: known.id }));
            const fresh = packageOf(f.id);
            if (fresh && Again.can(fresh) && !Queue?.find(f.id, false, true) && !Queue?.find(fresh)) act.append(Again.button([againItem(f.id, f.title)], { failed: true }));
            if (Queue?.find(f.id, false, true)) act.append(Queue.badge(Queue.find(f.id, false, true)));
            else if (!f.open) act.append(el('span', 'muted fine', 'Nicht mehr offen'));
            else if (can.install) {
                const b = el('button', 'button secondary small', 'Erneut versuchen'); b.type = 'button'; b.disabled = blocked();
                b.addEventListener('click', () => retry(f));
                act.append(b);
                const entry = (state.extras || []).find(x => x.id === f.id && x.action) || state.available.find(u => u.id === f.id);
                if (entry && closable(entry)) act.append(restartButton(() => retry(f, 'ask')));
            }
            tr.append(name, td(FailedSource[f.source] || f.source, 'muted'), td(fmtTime(f.date), 'muted'), act);
            return tr;
        }) : [emptyRow(4, 'Keine fehlgeschlagenen Updates.')]));
        if (list.length) loadCauses(list);
    }
    // Immer nur eine der Listen, so füllt sie das Fenster und endet an dessen unterem Rand (fit.js).
    let view = 'system';
    function showView(name) {
        view = name;
        for (const b of root.querySelectorAll('[data-upd-view]')) b.setAttribute('aria-selected', b.dataset.updView === name);
        for (const c of root.querySelectorAll('[data-upd-card]')) c.hidden = !c.dataset.updCard.split(' ').includes(name);
        for (const l of root.querySelectorAll('[data-upd-list]')) l.hidden = l.dataset.updList !== name;
        renderUpdates();
    }
    function restartButton(fn) {
        const b = el('button', 'button secondary small', 'Beenden, aktualisieren, starten'); b.type = 'button'; b.disabled = blocked();
        b.dataset.tip = 'Ein geöffnetes Programm wird beim Benutzer beendet und nach dem Update wieder gestartet.';
        b.addEventListener('click', fn);
        return b;
    }
    /** Stand eines Programms im laufenden Auftrag, sonst null. */
    function runState(id, all = false) {
        const waits = Queue?.find(id, false, all), run = state.job ? (state.runs || []).find(r => r.id === id) : null;
        if (!run || waits?.wait) return waits ? Queue.badge(waits) : null;
        const text = { waiting: 'Wartet', running: run.text || 'Läuft', done: 'Fertig', failed: 'Fehlgeschlagen' }[run.state] || run.state;
        const badge = el('span', 'badge upd-run-state ' + ({ running: 'info', done: 'ok', failed: 'bad' }[run.state] || ''), text);
        if (run.state === 'failed' && run.text) badge.dataset.tip = run.text;
        return badge;
    }
    let chosen = new Set();
    function renderExtras() {
        const tab = $('[data-upd-view="extra"]'), list = extraList(), notes = state.extraNotes || [];
        tab.hidden = !list.length && !notes.length;
        tab.textContent = `Weitere Quellen (${list.length})`;
        if (tab.hidden && view === 'extra') showView('system');
        $('[data-upd-extra-title]').textContent = `Weitere Quellen (${list.length})`;
        // Ältere Agents nehmen nur einen Eintrag auf einmal an.
        const many = batch() && list.some(x => !unselectable(x));
        $('[data-upd-extra-sel]').hidden = $('[data-upd-extra-install]').hidden = !many;
        $('[data-upd-extra-hint]').textContent = many || batch() || !list.some(x => x.action) ? '„Alle installieren“ in den anderen Ansichten nimmt diese Einträge nicht mit' : 'Mehrere auf einmal gehen ab Agent 0.75.0';
        $('[data-upd-extra-rows]').replaceChildren(...(list.length ? list.map(x => {
            const tr = el('tr'), name = el('td', 'upd-title');
            tr.sortItem = x;
            name.append(el('span', 'sw-name', x.name));
            if (x.rebootRequired) name.append(' ', el('span', 'badge warn', 'Neustart'));
            if (x.note) name.append(el('span', 'muted fine upd-note', x.note));
            const next = el('td'); if (x.available) next.append(el('span', 'badge info', x.available)); else next.textContent = '—';
            const act = el('td', 'live-actions');
            const run = runState(x.id);
            if (run) act.append(run);
            else if (x.action && allowed(x)) {
                const b = el('button', 'button secondary small', x.action === 'takeover' ? `In ${sourceNames[x.source.slice('without:'.length)] || 'Paketquelle'} übernehmen` : ExtraAction[x.action] || x.action); b.type = 'button'; b.disabled = blocked();
                b.addEventListener('click', () => runExtra(x));
                act.append(b);
                if (closable(x)) act.append(restartButton(() => runExtra(x, 'ask')));
            } else if (!x.action) act.append(el('span', 'muted fine', 'Nur Anzeige'));
            if (many) {
                const why = unselectable(x), c = el('td', 'sel');
                if (why) { const none = el('span', 'muted', '–'); none.dataset.tip = why; c.append(none); }
                else {
                    const box = el('input'); box.type = 'checkbox'; box.checked = chosen.has(x.id); box.setAttribute('aria-label', `${x.name} auswählen`);
                    box.addEventListener('change', () => { if (box.checked) chosen.add(x.id); else chosen.delete(x.id); updateButtons(); });
                    c.append(box);
                }
                tr.append(c);
            }
            tr.append(name, td(ExtraSource[x.source] || x.source, 'muted'), td(x.version || null, 'mono fine'), next, act);
            return tr;
        }) : [emptyRow(many ? 6 : 5, 'Keine weiteren Updates gefunden.')]));
        const box = $('[data-upd-extra-notes]');
        box.hidden = !notes.length;
        box.replaceChildren(...notes.map(n => el('li', null, n)));
    }
    function emptyRow(cols, text) { const tr = el('tr'); const c = el('td', 'muted', text); c.colSpan = cols; tr.append(c); return tr; }
    // Ausgabe der Installation (Agent ab 0.60.0): läuft live mit und klappt auf, sobald diese Seite einen Auftrag laufen sieht.
    let logRunning = false;
    function renderLog() {
        const log = $('[data-upd-log]'), box = $('[data-upd-output]'), text = state.output || '';
        const running = !!state.job && !['scan', 'appscan'].includes(state.job);
        log.hidden = !text && !running;
        if (log.hidden) return;
        if (running && !logRunning) log.open = true;
        logRunning = running;
        $('[data-upd-log-title]').textContent = running ? 'Ausgabe' : 'Ausgabe der letzten Aktualisierung';
        window.bastionOutput.show(box, text, { running, empty: 'Der Auftrag ist gestartet, gleich folgt die Ausgabe …' });
    }
    /** Kästchen der Liste zu einem Haken im Kopf, nur was der Filter in den Spaltenköpfen zeigt. */
    const shownBoxes = all => [...all.closest('table').tBodies[0].querySelectorAll('tr:not(.cf-out) > td.sel input')];
    function updateButtons() {
        const busy = blocked();
        $('[data-upd-scan]').disabled = busy || ['scan', 'appscan'].includes(state?.job) || stand.offline || !state?.supported;
        const inst = $('[data-upd-install]');
        if (inst) {
            const list = state && isList() ? current().filter(u => !u.extra || !unselectable(u.extra)) : [], ids = list.filter(u => selected.has(u.id));
            inst.disabled = busy || !ids.length && !needed(list).length;
            $('[data-upd-install-label]').textContent = ids.length ? `${ids.length} installieren` : 'Alle installieren';
        }
        const fresh = $('[data-upd-reinstall]'), again = fresh ? againPicked().length : 0;
        if (fresh) { fresh.hidden = !again; fresh.disabled = busy; fresh.querySelector('span').textContent = `${again} neu installieren`; }
        const some = $('[data-upd-extra-install]'), items = (state ? extraList() : []).filter(x => !unselectable(x)), picked = items.filter(x => chosen.has(x.id)).length;
        some.disabled = busy || !items.length;
        $('[data-upd-extra-label]').textContent = picked ? `Ausgewählte installieren (${picked})` : 'Alle installieren';
        const boxes = [...$('[data-upd-extra-rows]').querySelectorAll('tr:not(.cf-out) > td.sel input')];
        $('[data-upd-extra-all]').checked = boxes.length > 0 && boxes.every(b => b.checked);
        for (const all of root.querySelectorAll('[data-upd-all]')) {
            const shown = shownBoxes(all);
            if (state) all.checked = shown.length > 0 && shown.every(b => b.checked);
        }
    }
    async function loadUpdates(refresh = false) {
        clearTimeout(timer);
        try {
            const r = await get('Updates', refresh);
            if (!stand.show(r)) { if (state?.job) timer = setTimeout(() => loadUpdates(true), 5000); return; }
            state = r.data;
            // Offline ist nichts mehr in Arbeit, auch wenn der letzte Stand mitten in einem Auftrag kam.
            if (stand.offline) state.job = null;
            render();
        } catch (e) { setState(e.message, ''); }
        // Läuft gerade eine Suche oder Installation, bleibt der Reiter bis zu ihrem Ende live.
        if (state?.job) timer = setTimeout(() => loadUpdates(true), logRunning ? 1500 : 3000);
    }
    // Fertig oder neu eingereiht: Die Liste zeigt es sofort, auch wenn der Klick auf einer anderen Seite war.
    if (kind === 'updates') document.addEventListener('bastion:installs', () => { if (stand.offline) return; render(); loadUpdates(true); });
    async function updateOp(op, only = null, name = '', preset = '') {
        // Ohne „only“ geht es um die Liste, die gerade zu sehen ist.
        const every = op === 'install' && !only ? current().filter(u => !u.extra && !barred(u)) : [], list = needed(every), ids = only ?? every.filter(u => selected.has(u.id)).map(u => u.id);
        let quit = '';
        if (op === 'install') {
            const question = only ? `„${name}“ aktualisieren?` : ids.length ? `${ids.length} Updates installieren?` : view === 'apps' ? `Alle ${list.length} Programm-Updates installieren?` : os === 'windows' ? `Alle ${list.length} Windows-Updates installieren?` : `Alle ${list.length} System-Updates installieren?`;
            const apps = (ids.length ? state.available.filter(u => ids.includes(u.id)) : list).filter(closable);
            if (state.source === 'opnsense') {
                // Die Firewall aktualisiert sich nur im Ganzen. Eine neue Hauptversion gibt es nur, wenn sie allein gewählt ist.
                const Major = 'opnsense:major', major = ids.length === 1 && ids[0] === Major, rest = state.available.filter(u => u.id !== Major);
                if (!major && !rest.length) { toast('Es gibt nur eine neue Hauptversion. Starte sie über den Knopf in ihrer Zeile.', false); return; }
                const restart = major || rest.some(u => u.rebootRequired);
                const text = (major ? `Auf ${state.available.find(u => u.id === Major)?.title || 'die neue Hauptversion'} umsteigen? Das dauert länger als ein normales Update, bitte sichere vorher die Einstellungen.`
                    : `Alle ${rest.length} Updates der OPNsense installieren? Sie aktualisiert sich immer im Ganzen, auch wenn nur einzelne ausgewählt sind.`)
                    + (restart ? ' Danach startet die Firewall von selbst neu, so lange ist das Netz dahinter ohne Internet.' : ' Dabei kann das Internet kurz ausfallen.');
                if (!await bastionConfirm(text, { title: 'Firewall aktualisieren?', ok: 'Jetzt aktualisieren', danger: true })) return;
            } else if (apps.length) {
                quit = await askQuit(question, preset, apps.length === 1, 'Bastion rührt geöffnete Programme nicht an. Manche Updates klappen trotzdem, andere scheitern oder schließen das Programm selbst.');
                if (quit === null) return;
            } else if (!await bastionConfirm(question)) return;
        }
        // Ohne Kennungen spielt der Agent alles ein, auch die andere Liste. Das geht nur, wo es keine andere gibt, und unter Windows nie: Dort findet er
        // womöglich inzwischen mehr, und Office kennt nur der Server als veraltet.
        const send = op === 'install' && !ids.length && (os === 'windows' || list.length < state.available.length) ? list.map(u => u.id) : ids;
        const r = await post('Updates', { op, ids: send.join(','), count: send.length, quit });
        toast(r.message, r.ok);
        if (r.ok && !only) for (const u of every) selected.delete(u.id);
        Queue?.refresh();
        setTimeout(() => loadUpdates(true), 300);
    }

    function render() { if (kind === 'users') renderUsers(); else renderUpdates(); }
    const stand = window.bastionStand({ root, setState, load: kind === 'users' ? loadUsers : loadUpdates, held: () => !!state?.job });
    if (kind === 'users') {
        $('[data-live-filter]').addEventListener('input', render);
        $('[data-users-filter]').addEventListener('change', render);
        document.addEventListener('bastion:admin-account', () => { if (users.length) render(); });
        loadUsers();
    } else {
        $('[data-upd-scan]').addEventListener('click', () => updateOp('scan'));
        $('[data-upd-install]')?.addEventListener('click', async () => {
            const list = current(), picked = list.filter(u => selected.has(u.id)), run = picked.length ? picked : needed(list), extras = run.filter(u => u.extra);
            if (extras.length) await runExtras(extras.map(u => u.extra), selected);
            if (extras.length < run.length) await updateOp('install');
        });
        $('[data-upd-extra-install]').addEventListener('click', () => runExtras(extraList(), chosen));
        // Jeder Klick rechnet den Haken im Kopf neu aus, deshalb gilt sein Stand vom Anfang.
        $('[data-upd-extra-all]').addEventListener('change', e => {
            const on = e.target.checked;
            for (const box of $('[data-upd-extra-rows]').querySelectorAll('tr:not(.cf-out) > td.sel input')) if (box.checked !== on) box.click();
        });
        for (const all of root.querySelectorAll('[data-upd-all]')) all.addEventListener('change', () => {
            const on = all.checked;
            for (const box of shownBoxes(all)) if (box.checked !== on) box.click();
        });
        $('[data-upd-history-filter]').addEventListener('input', render);
        for (const b of root.querySelectorAll('[data-upd-view]')) b.addEventListener('click', () => showView(b.dataset.updView));
        // Aus dem Reiter „Software“ direkt zu „Weitere Quellen“.
        const asked = new URLSearchParams(location.search).get('view');
        if (asked && $(`[data-upd-view="${CSS.escape(asked)}"]`)) { opened = true; showView(asked); }
        loadUpdates();
    }
})();
