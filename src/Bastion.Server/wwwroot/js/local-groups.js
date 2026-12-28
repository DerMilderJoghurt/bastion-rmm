// Lokale Gruppen (ab 0.70.1): Übersicht unter „Inventar“ mit einer Zeile je Gruppe, Ansicht „Gruppen“ am Gerät (ab 0.70.2), Regeln je Ebene mit
// Vorschau vor dem Angleichen.
(() => {
    'use strict';
    const root = document.querySelector('[data-local-groups]');
    if (!root) return;
    const device = root.dataset.localGroups, body = root.querySelector('[data-lg-body]');
    const $ = s => root.querySelector(s);
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const option = (value, text) => new Option(text, value);
    const many = (n, one, more) => `${n.toLocaleString(bastionLang.dates)} ${n === 1 ? one : more}`;
    const stamp = d => d ? new Date(d).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : 'noch nie';
    const failed = e => window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error');
    const Admins = 'S-1-5-32-544', Users = 'S-1-5-32-545';
    const Sources = { local: 'Lokales Konto', domain: 'Domäne', entra: 'Entra', system: 'Windows', unknown: 'Unbekannt' };
    const Marks = { allowed: 'ok', protected: 'outline', extra: 'warn', last: 'warn', unknown: 'warn', missing: 'warn', absent: 'outline' };

    async function call(handler, args = {}, post = false) {
        const values = new URLSearchParams();
        for (const [k, v] of Object.entries(args)) for (const x of Array.isArray(v) ? v : [v]) if (x != null && x !== '') values.append(k, x);
        const url = '/infrastructure/groups?handler=' + handler;
        const r = post
            ? await fetch(url, { method: 'POST', headers: { RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value }, body: values })
            : await fetch(`${url}&${values}`, { cache: 'no-store', headers: { Accept: 'application/json' } });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
        return r.json();
    }

    function table(key, heads, items, row, empty) {
        const t = el('table', 'devices live-table'), rows = el('tbody'), wrap = el('div', 'table-scroll', t);
        t.dataset.cols = key;
        t.append(el('thead', null, el('tr', null, ...heads.map((h, i) => { const th = el('th', h ? null : i ? 'live-actions' : 'inf-caret', h); if (!h) th.dataset.filter = 'off'; return th; }))), rows);
        const box = el('div', null, wrap), foot = window.bastionPaging.footerAfter(wrap, key, () => render());
        // Eine Zeile zum Aufklappen bringt ihre Einzelheiten als zweite Zeile mit.
        const cf = window.bastionFilter.attach(t, { items: () => items, row: i => [row(i)].flat()[0], change: () => { foot.reset(); render(); } });
        function render() {
            const shown = foot.slice(cf.apply(items)).flatMap(row);
            if (!shown.length) { const td = el('td', 'muted', items.length ? 'Nichts passt zum Filter.' : empty); td.colSpan = heads.length; shown.push(el('tr', null, td)); }
            rows.replaceChildren(...shown);
        }
        render();
        return { box, set(next) { items = next; render(); } };
    }
    function dialog(title, cls = '') {
        const d = el('dialog', 'modal ' + cls), form = el('form', 'modal-body'), actions = el('div', 'modal-actions'), content = el('div');
        form.append(el('div', 'modal-head', el('h2', null, title)), content, actions);
        form.addEventListener('submit', e => e.preventDefault());
        const cancel = button('Abbrechen', 'secondary', () => d.close()), ok = button('', '', () => { });
        actions.append(cancel, ok); d.append(form);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, content, cancel, ok };
    }
    const member = m => el('span', 'badge ' + (Marks[m.verdict] || 'outline'), m.text);
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    /** Zeile mit Pfeil vorn und Einzelheiten darunter. fill(td) füllt sie beim ersten Aufklappen. */
    function fold(key, title, open, cells, fill) {
        const caret = el('button', 'icon-button small', svg('M9 6l6 6-6 6')), tr = el('tr', 'inf-group', el('td', 'inf-caret', caret), ...cells), td = el('td'), more = el('tr', 'inf-more', td);
        caret.type = 'button'; caret.dataset.rowToggle = ''; caret.setAttribute('aria-label', title);
        td.colSpan = cells.length + 1;
        const show = on => { more.hidden = !on; tr.classList.toggle('open', on); caret.setAttribute('aria-expanded', String(on)); on ? open.add(key) : open.delete(key); if (on && !td.childNodes.length) fill(td); };
        caret.addEventListener('click', e => { e.stopPropagation(); show(more.hidden); });
        show(open.has(key));
        return [tr, more];
    }
    const cell = (value, ...kids) => { const td = el('td', null, ...kids); td.dataset.filter = value; return td; };
    const count = n => el('span', 'count-badge inf-count', n.toLocaleString(bastionLang.numbers));
    const drifted = n => n ? el('span', 'badge warn', many(n, 'Abweichung', 'Abweichungen')) : el('span', 'muted', '–');
    /** Mitglieder mit „Entfernen“ und „Hinzufügen“, d = { id, name, platform, online } */
    function memberEditor(g, d, changed) {
        const list = memberList(g, m => m.sid && window.bastionMay('localgroups.manage.members') && button('Entfernen', 'small danger', async b => {
            const admin = g.sid === Admins || ['sudo', 'wheel', 'admin'].includes(g.title);
            if (!await window.bastionConfirm(`${m.name} aus „${g.title}“ auf ${d.name} entfernen?${admin ? ' Das Konto verliert damit die Admin-Rechte.' : ''} Wer gerade angemeldet ist, behält seine Rechte bis zur nächsten Anmeldung.`, { title: 'Aus der Gruppe entfernen', ok: 'Entfernen', danger: true })) return;
            b.disabled = true;
            if (await sendMember({ device: d.id, group: g.sid, sid: m.sid })) changed(); else b.disabled = false;
        }));
        const mine = window.bastionMay('localgroups.manage.members'), add = mine && button('Hinzufügen …', 'small secondary', () => addMembers(g, d, changed));
        return el('div', null, list, el('div', 'lg-add', add, mine && g.own && button('Gruppe bearbeiten …', 'small secondary', () => editGroup(g, d, changed)), mine && g.own && button('Gruppe löschen', 'small danger', () => deleteGroup(g, d, changed))));
    }
    /** Neue Gruppe oder vorhandene ändern (ab 0.71.0), g = null legt an. */
    async function editGroup(g, d, changed) {
        let known = { users: [] };
        if (!g) try { known = await call('Accounts', { device: d.id }); } catch (e) { failed(e); return; }
        const { d: win, content, ok } = dialog(g ? `Gruppe „${g.title}“ bearbeiten` : 'Neue Gruppe', 'lg-pick'), windows = d.platform === 'windows';
        const name = el('input'), comment = el('input'), field = (text, input) => el('label', 'field', el('span', null, text), input);
        name.type = comment.type = 'text'; name.required = true; name.maxLength = windows ? 256 : 32; name.spellcheck = false; comment.maxLength = 256;
        name.value = g?.name || ''; comment.value = g?.comment || '';
        content.append(field('Name', name));
        if (windows) content.append(field('Beschreibung', comment));
        const members = g ? null : accountPicker(known.users, windows, () => { });
        if (members) content.append(el('h4', null, 'Mitglieder'), members.node);
        if (!d.online) content.append(el('p', 'muted fine', 'Das Gerät ist offline, die Änderung wird vorgemerkt.'));
        ok.textContent = g ? 'Speichern' : 'Gruppe anlegen'; ok.type = 'submit';
        ok.onclick = async e => {
            e.preventDefault();
            if (!name.reportValidity()) return;
            ok.disabled = true;
            if (await sendGroup({ device: d.id, op: g ? 'edit' : 'create', group: g?.sid, name: name.value.trim(), comment: comment.value.trim(), members: members?.values() })) { win.close(); changed(); } else ok.disabled = false;
        };
        name.focus();
    }
    async function sendGroup(args) {
        try {
            const r = await call('Group', args, true);
            window.bastionToast(r.message, r.warn ? 'warn' : r.ok ? 'ok' : 'error');
            return r.ok;
        } catch (e) { failed(e); return false; }
    }
    async function deleteGroup(g, d, changed) {
        const n = g.members.filter(m => m.source).length;
        if (!await window.bastionConfirm(`„${g.title}“ auf ${d.name} löschen? ${n ? `${many(n, 'Konto verliert', 'Konten verlieren')} damit alle Rechte, die über diese Gruppe kommen, etwa auf Ordner und Freigaben. Die Konten selbst bleiben.` : 'Niemand steht darin.'} Eine neue Gruppe mit demselben Namen bekommt diese Rechte nicht zurück.`, { title: 'Gruppe löschen', ok: 'Löschen', danger: true })) return;
        if (await sendGroup({ device: d.id, op: 'delete', group: g.sid })) changed();
    }
    /** Alle Benutzer des Geräts zum Ankreuzen, unter Windows dazu ein Feld für Domäne und Entra. inside(u): steht schon in der Gruppe. */
    function accountPicker(users, windows, changed, inside = () => false) {
        const search = el('input'), list = el('ul', 'lg-accounts'), other = el('input'), picked = new Set(), node = el('div', null, search, list);
        search.type = 'search'; search.placeholder = 'Benutzer suchen'; search.setAttribute('aria-label', 'Benutzer suchen');
        const draw = () => {
            const q = search.value.trim().toLocaleLowerCase('de'), rows = users.filter(u => !q || `${u.name} ${u.fullName || ''}`.toLocaleLowerCase('de').includes(q));
            list.replaceChildren(...rows.map(u => {
                const box = el('input'); box.type = 'checkbox'; box.checked = inside(u) || picked.has(u.name); box.disabled = inside(u);
                box.addEventListener('change', () => { box.checked ? picked.add(u.name) : picked.delete(u.name); changed(); });
                return el('li', null, el('label', 'check', box, el('span', 'lg-name', u.name, el('small', 'muted', [u.fullName, !u.enabled && 'abgeschaltet', inside(u) && 'schon Mitglied'].filter(Boolean).join(' · ')))));
            }));
            if (!rows.length) list.append(el('li', 'muted', users.length ? 'Kein Benutzer passt zur Suche.' : 'Bastion kennt die Benutzer dieses Geräts noch nicht. Sie kommen mit dem nächsten Inventar.'));
        };
        search.addEventListener('input', draw); draw();
        if (windows) {
            other.type = 'text'; other.maxLength = 256; other.spellcheck = false; other.placeholder = 'FIRMA\\Name, FIRMA\\Gruppe oder AzureAD\\Name'; other.addEventListener('input', changed);
            node.append(el('label', 'field', el('span', null, 'Oder ein Konto aus Domäne oder Entra'), other));
        }
        return { node, values: () => [...picked, other.value.trim()].filter(Boolean), focus: () => search.focus() };
    }
    async function sendMember(args, sure = false) {
        try {
            const r = await call('Member', { ...args, sure: sure || null }, true);
            if (r.warning) return await window.bastionConfirm(r.warning, { title: 'Die Regel spricht dagegen', ok: 'Trotzdem ändern' }) ? sendMember(args, true) : false;
            window.bastionToast(r.message, r.ok ? 'ok' : 'error');
            return true;
        } catch (e) { failed(e); return false; }
    }
    async function addMembers(g, d, changed) {
        let known;
        try { known = await call('Accounts', { device: d.id }); } catch (e) { failed(e); return; }
        const { d: win, content, ok } = dialog(`In „${g.title}“ aufnehmen`, 'lg-pick'), windows = d.platform === 'windows';
        const short = n => n.replace(/^.*\\/, '').toLowerCase(), inside = new Set(g.members.filter(m => m.sid && m.source === 'local').map(m => windows ? short(m.name) : m.name));
        const sync = () => { const n = pick.values().length; ok.disabled = !n; ok.textContent = n > 1 ? `${n} Konten aufnehmen` : 'Aufnehmen'; };
        const pick = accountPicker(known.users, windows, () => sync(), u => inside.has(windows ? u.name.toLowerCase() : u.name));
        content.append(el('p', 'muted fine', `Alle Benutzer, die es auf ${d.name} gibt.${d.online ? '' : ' Das Gerät ist offline, die Änderung wird vorgemerkt.'}`), pick.node);
        sync();
        ok.onclick = async () => {
            ok.disabled = true;
            if (await sendMember({ device: d.id, group: g.sid, names: pick.values() })) { win.close(); changed(); } else sync();
        };
        pick.focus();
    }
    const memberList = (g, act) => g.members.length ? el('ul', 'lg-members', ...g.members.map(m => el('li', null, el('span', 'lg-name', m.name,
        el('small', 'muted', [Sources[m.source], m.kind === 'group' && 'Gruppe', !m.enabled && 'abgeschaltet', m.why, m.error].filter(Boolean).join(' · '))), m.text && member(m), act?.(m)))) : el('p', 'muted fine', 'Niemand steht in dieser Gruppe.');

    // ---- Stand ----
    const stateText = d => d.old || (d.state === 'dc' ? 'Domänencontroller haben keine lokalen Gruppen.' : d.state === 'failed' ? d.message || 'Nicht lesbar' : !d.at ? d.online ? 'Wird gleich gelesen' : 'Noch nicht gelesen, offline' : null);
    // Vor der ersten Prüfung mit einer neuen Regel weiß Bastion nicht, ob alles passt.
    const waitText = d => d.waits ? d.online ? 'Wird gleich geprüft' : 'Regel noch nicht geprüft, offline' : null;
    const wanted = (open, g) => (!open.empty || g.members.length > 0) && (!open.drift || g.drift > 0);

    /**
     * Alle Gruppen eines Geräts, für seinen Reiter und das Fenster hinter „Anzeigen“. Gibt beide Teile getrennt zurück, damit der Kopf am Gerät in der
     * Kopfzeile der Karte stehen kann.
     */
    function groupView(id, changed) {
        const open = new Set(), show = { empty: false, drift: false }, info = el('p', 'muted fine lg-info'), holder = el('div'), views = el('span', 'lg-toggles');
        let d = null, list = null, timer = 0, gone = false;
        const choice = (text, key) => { const i = el('input'); i.type = 'checkbox'; i.checked = show[key]; i.addEventListener('change', () => { show[key] = i.checked; draw(); }); return el('label', 'check', i, text); };
        const onlyDrift = choice('Nur Abweichungen', 'drift');
        views.append(choice('Leere ausblenden', 'empty'), onlyDrift);
        const check = button('Jetzt prüfen', 'secondary small', async b => { b.disabled = true; try { const r = await call('Check', { device: id }, true); window.bastionToast(r.message, r.ok ? 'ok' : 'warn'); } catch (e) { failed(e); } load(); });
        const rule = window.bastionNeed('localgroups.manage.rules', button('Regel …', 'secondary small', () => rules('device:' + id, d.name)));
        const create = window.bastionNeed('localgroups.manage.members', button('Neue Gruppe …', 'small', () => editGroup(null, { id, name: d.name, platform: d.platform, online: d.online && !d.old }, load)));
        function draw() {
            const text = stateText(d), windows = d.platform === 'windows', from = d.from[0].toUpperCase() + d.from.slice(1);
            info.replaceChildren(text ? '' : [windows ? d.on ? `Regel: ${d.mode}, ${from}.` : `Keine Regel (${d.from}), Bastion ändert hier nichts.` : 'Regeln für Gruppen gibt es nur unter Windows.', waitText(d) ? waitText(d) + '.' : `${d.on ? 'Geprüft' : 'Gelesen'}: ${stamp(d.at)}`].join(' '));
            check.textContent = d.aligns ? 'Jetzt angleichen' : 'Jetzt prüfen';
            check.disabled = !d.online || !!d.old; rule.hidden = !windows || d.state === 'dc'; create.hidden = !!text && !d.groups.length; onlyDrift.hidden = !d.on; views.hidden = !!text && !d.groups.length;
            if (text && !d.groups.length) { list = null; holder.replaceChildren(el('p', 'muted lg-pad', text)); return; }
            // Selbst angelegte Gruppen gleich nach „Administratoren“ und „Benutzer“, sonst gehen sie zwischen denen des Systems unter.
            const rank = g => g.sid === Admins || g.sid === Users ? 0 : g.own ? 1 : 2;
            const items = d.groups.filter(g => wanted({ empty: show.empty, drift: show.drift && d.on }, g)).sort((a, b) => rank(a) - rank(b));
            // Beim Nachladen bleibt die Tabelle stehen, samt Filter und Blättern.
            if (list) list.set(items);
            else holder.replaceChildren((list = table('local-groups-device', ['', 'Gruppe', 'Beschreibung', 'Mitglieder', 'Abweichungen'], items, g => fold(g.sid, `Mitglieder von ${g.title}`, open, [
                cell(g.title, el('span', 'inf-title', g.title), g.check && el('span', 'badge outline lg-ruled', 'mit Regel'), g.own && el('span', 'badge outline lg-ruled', 'eigene')), cell(g.comment || '', el('span', g.comment ? 'lg-comment' : 'muted', g.comment || '–')),
                cell(String(g.members.filter(m => m.source).length), count(g.members.filter(m => m.source).length)), cell(g.drift ? 'Ja' : 'Nein', drifted(g.drift)),
            ], td => td.append(memberEditor(g, { id, name: d.name, platform: d.platform, online: d.online && !d.old }, load))), 'Keine Gruppen.')).box);
        }
        async function load(quiet) {
            clearTimeout(timer);
            try { d = await call('Data', { device: id }); if (bastionFresh.same(holder, d) && quiet === true) { again(); return; } } catch (e) { if (!d) holder.replaceChildren(el('p', 'muted lg-pad', e.message)); return; }
            if (gone) return;
            draw(); changed?.(d); again();
        }
        // Nach einer neuen Regel fragt Bastion die Geräte gleich, das dauert ein paar Sekunden.
        const again = () => { if (d.online && !d.old && (!d.at || d.waits)) timer = setTimeout(() => load(true), 5000); };
        return { load, info, holder, views, actions: [create, check, rule], stop() { gone = true; clearTimeout(timer); } };
    }

    /** Fenster hinter „Anzeigen“. */
    function openDevice(id, name) {
        const { d, content, cancel, ok } = dialog(`Lokale Gruppen: ${name}`, 'wide lg-dialog lg-view'), view = groupView(id);
        ok.remove(); cancel.textContent = 'Schließen';
        content.append(el('div', 'lg-head', view.info, el('div', 'lg-actions', ...view.actions)), view.views, view.holder);
        onRule = view.load;
        d.addEventListener('close', () => { view.stop(); onRule = load; load(); });
        view.load();
    }

    // ---- Übersicht im Inventar ----
    const Systems = { windows: 'Windows', linux: 'Linux', macos: 'Mac' };
    const open = new Set(), shown = { empty: true, drift: false };
    let data = null, list = null, timer = 0, onRule = () => load();
    function overview() {
        const parts = [`${many(data.devices, 'Gerät', 'Geräte')}`], note = (names, one, more) => { if (names.length) { const s = el('span', 'lg-note', many(names.length, one, more)); s.title = names.slice(0, 30).join('\n') + (names.length > 30 ? `\nund ${names.length - 30} weitere` : ''); parts.push(s); } };
        note(data.waits, 'noch nicht geprüft', 'noch nicht geprüft'); note(data.old, 'mit zu altem Agent', 'mit zu altem Agent'); note(data.failed, 'nicht lesbar', 'nicht lesbar'); note(data.dc, 'Domänencontroller ohne lokale Gruppen', 'Domänencontroller ohne lokale Gruppen');
        $('[data-lg-info]').replaceChildren(...parts.flatMap((p, i) => i ? [' · ', p] : [p]));
        const items = data.groups.filter(g => (!shown.empty || g.members > 0) && (!shown.drift || g.drift > 0));
        if (list) { list.set(items); return; }
        list = table('local-groups', ['', 'Gruppe', 'System', 'Geräte', 'Mitglieder', 'Abweichungen'], items, g => fold(g.key, `Geräte mit ${g.title}`, open, [
            cell(g.title, el('span', 'inf-title', g.title), g.comment && el('span', 'inf-below', g.comment)), cell(Systems[g.platform], Systems[g.platform]), cell(String(g.devices), count(g.devices)), cell(String(g.members), count(g.members)), cell(g.drift ? 'Ja' : 'Nein', drifted(g.drift)),
        ], td => devices(g, td)), 'Noch keine Gruppen gelesen.');
        body.replaceChildren(list.box);
    }
    async function devices(g, td) {
        td.replaceChildren(el('p', 'muted fine', 'Lädt …'));
        let rows;
        try { rows = await call('Members', { key: g.key }); } catch (e) { td.replaceChildren(el('p', 'muted fine', e.message)); return; }
        if (shown.empty) rows = rows.filter(r => r.group.members.length);
        if (shown.drift) rows = rows.filter(r => r.group.drift);
        const unfolded = new Set(rows.length === 1 ? [rows[0].id] : []);
        td.replaceChildren(el('div', 'inf-detail', table('local-groups-devices', ['', 'Gerät', 'Kunde', 'Mitglieder', 'Abweichungen', 'Geprüft', ''], rows, r => {
            const url = `/devices/${encodeURIComponent(r.id)}?tab=users&view=groups`, a = el('a', 'plain', r.name), tab = el('a', 'icon-button small', svg('M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5'));
            a.href = tab.href = url; tab.target = '_blank'; tab.rel = 'noopener'; tab.dataset.tip = 'In neuem Tab öffnen'; tab.setAttribute('aria-label', `${r.name} in neuem Tab öffnen`);
            const n = r.group.members.filter(m => m.source).length;
            return fold(r.id, `Mitglieder auf ${r.name}`, unfolded, [cell(r.name, a), cell(r.customer || 'Nicht zugeordnet', r.customer || 'Nicht zugeordnet', r.site && el('span', 'inf-below', r.site)), cell(String(n), count(n)),
                cell(r.group.drift ? 'Ja' : 'Nein', r.waits && r.group.check ? el('span', 'muted', 'Noch nicht geprüft') : drifted(r.group.drift), r.group.check && el('span', 'inf-below', r.mode)), el('td', 'nowrap', stamp(r.at)),
                el('td', 'inf-act lg-act', button('Anzeigen', 'small secondary', () => openDevice(r.id, r.name)), tab)], cell => cell.append(memberList(r.group)));
        }, 'Kein Gerät.').box));
    }

    // ---- Am Gerät ----
    const view = device ? groupView(device, d => {
        const n = d.groups.length, dc = d.state === 'dc';
        document.querySelectorAll('[data-ug-count="groups"]').forEach(b => { b.textContent = n ? `Gruppen ${n}` : 'Gruppen'; if (d.drift) b.append(el('span', 'ug-dot')); b.title = d.drift ? many(d.drift, 'Abweichung von der Regel', 'Abweichungen von der Regel') : ''; });
        // Ein Domänencontroller hat keine lokalen Gruppen, dann gibt es nichts umzuschalten.
        document.querySelectorAll('[data-ug-switch]').forEach(s => { s.hidden = dc; });
        if (dc && document.querySelector('[data-ug-view="users"]')) window.bastionUserView?.('users');
    }) : null;
    if (view) {
        $('[data-lg-head]').append(view.views, ...view.actions);
        body.replaceChildren(view.info, view.holder);
    }
    async function load(quiet) {
        if (view) return view.load(quiet);
        clearTimeout(timer);
        try {
            data = await call('Groups');
            if (data.soon) timer = setTimeout(() => load(true), 5000);
            if (bastionFresh.same(root, data) && quiet === true) return;
            overview();
        } catch (e) { if (!data) body.replaceChildren(el('p', 'muted lg-pad', e.message)); }
    }
    root.querySelectorAll('[data-lg-show]').forEach(i => { i.checked = shown[i.dataset.lgShow]; i.addEventListener('change', () => { shown[i.dataset.lgShow] = i.checked; open.clear(); overview(); }); });

    // ---- Regeln ----
    async function rules(wanted = '', name = '') {
        const { d, content, ok } = dialog('Lokale Gruppen: Regel', 'wide lg-dialog');
        ok.textContent = 'Speichern';
        const scope = el('select', 'select'), box = el('div');
        try {
            const t = await call('Targets'), own = m => m ? ` · ${m}` : '';
            if (t.all) scope.append(option('all:', `Alle Kunden · ${t.allMode}`));
            const group = (label, list) => { if (!list.length) return; const g = el('optgroup'); g.label = label; g.append(...list); scope.append(g); };
            t.customers.forEach(c => group(c.name, [option('customer:' + c.id, `${c.name}, alle Standorte${own(c.mode)}`), ...c.sites.map(s => option('site:' + s.id, s.name + own(s.mode)))]));
            group('Zuweisungen', t.rules.map(r => option('rule:' + r.id, r.name + own(r.mode))));
            group('Geräte', t.devices.map(x => option('device:' + x.id, x.name + own(x.mode))));
            if (wanted && ![...scope.options].some(o => o.value === wanted)) scope.append(option(wanted, name));
            if (wanted) scope.value = wanted;
        } catch (e) { d.close(); failed(e); return; }
        content.append(el('label', 'field', el('span', null, 'Gilt für'), scope), box);
        const at = () => { const [level, target] = scope.value.split(':'); return { level, target }; };
        let read = () => null;
        async function show() {
            ok.disabled = true;
            let r;
            try { r = await call('Rule', at()); } catch (e) { box.replaceChildren(el('p', 'muted', e.message)); return; }
            const start = r.rule || r.inherited?.rule || { mode: 'off', admins: true, users: false, adminList: [], userList: [] };
            const modes = [...(r.inherited ? [['', 'Wie die Ebene darüber', `${r.inherited.text}, ${r.inherited.from}`]] : []), ['off', 'Aus', 'Bastion prüft und ändert nichts.'], ['report', 'Nur melden', 'Abweichungen stehen am Gerät, in der Übersicht und im Activity Feed.'],
                ['align', 'Automatisch angleichen', 'Bastion entfernt, wer nicht erlaubt ist, und nimmt auf, wer fehlt. Konten löscht es nie. Vorher siehst du, was sich ändert.']];
            const chosen = r.rule || !r.inherited ? start.mode : '';
            const pick = el('div', 'bl-choice', ...modes.map(([value, title, text]) => { const i = el('input'); i.type = 'radio'; i.name = 'lg-mode'; i.value = value; i.checked = value === chosen; return el('label', null, i, el('span', null, el('strong', null, title), el('small', null, text))); }));
            const mode = () => pick.querySelector('input:checked')?.value ?? '';
            const editors = [[Admins, 'Administratoren', 'admins', 'adminList', 'Immer bleiben: der eingebaute Administrator, das von Bastion verwaltete Admin-Konto, Domänen-Admins und die Rollen, die Entra einträgt. Den letzten nutzbaren Administrator entfernt Bastion nie.'],
                [Users, 'Benutzer', 'users', 'userList', 'Immer bleiben: Domänen-Benutzer und die Einträge, die Windows selbst anlegt. Über sie dürfen sich meist weiter alle Benutzer anmelden.']].map(([sid, title, flag, list, note]) => {
                const on = el('input'), entries = start[list].slice(), chips = el('ul', 'lg-entries'), input = el('input'), part = el('div', 'lg-part');
                on.type = 'checkbox'; on.checked = start[flag];
                input.type = 'text'; input.maxLength = 256; input.spellcheck = false; input.placeholder = 'Name, FIRMA\\Name, FIRMA\\Gruppe oder AzureAD\\Name'; input.setAttribute('aria-label', title + ': Konto oder Gruppe');
                const same = (a, b) => a.sid && b.sid ? a.sid === b.sid : a.name.replace(/^\.\\/, '').toLowerCase() === b.name.replace(/^\.\\/, '').toLowerCase();
                const add = e => { if (entries.some(x => same(x, e))) window.bastionToast('Das steht schon in der Liste.', 'warn'); else { entries.push(e); draw(); } };
                const type = () => { const value = input.value.trim(); if (!value) { input.focus(); return; } add({ name: value }); input.value = ''; };
                input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); type(); } });
                const found = r.found.filter(f => f.group === sid);
                const seen = table('local-groups-found', ['Name', 'Art', 'Geräte', ''], found, f => {
                    const has = entries.some(x => same(x, f)), td = el('td', 'right', has ? el('span', 'badge ok', 'Erlaubt') : button('Erlauben', 'small secondary', () => add({ name: f.name, sid: f.sid })));
                    return el('tr', null, el('td', null, f.name), el('td', null, Sources[f.source]), el('td', null, f.devices), td);
                }, r.read ? 'Außer den Mitgliedern, die immer bleiben, steht hier niemand drin.' : 'Noch kein Gerät dieser Ebene wurde gelesen.');
                const draw = () => {
                    chips.replaceChildren(...entries.map(e => { const x = button('Entfernen', 'small danger', async () => { if (!await window.bastionConfirm('Das gilt, sobald du speicherst.', { title: `„${e.name}“ entfernen?`, ok: 'Entfernen', danger: true })) return; entries.splice(entries.indexOf(e), 1); draw(); }); x.setAttribute('aria-label', e.name + ' entfernen'); return el('li', null, el('span', null, e.name), x); }));
                    if (!entries.length) chips.append(el('li', 'muted', 'Niemand zusätzlich erlaubt.'));
                    seen.set(found);
                };
                draw();
                part.append(el('p', 'muted fine', note), el('h4', null, 'Erlaubt'), chips, el('div', 'vuln-add', input, button('Hinzufügen', '', type)), el('h4', null, 'Auf den Geräten gefunden'), seen.box);
                const sync = () => { part.hidden = !on.checked; };
                on.addEventListener('change', sync); sync();
                return { node: el('section', 'lg-edit', el('label', 'check lg-check', on, ` ${title} festlegen`), part), values: () => { if (input.value.trim()) type(); return { [flag]: on.checked, [list]: entries }; } };
            });
            const rest = el('div', null, ...editors.map(e => e.node), el('p', 'muted fine', 'Ein Name ohne Domäne meint das lokale Konto auf jedem Gerät. Wer gerade angemeldet ist, behält seine Rechte, bis er sich abmeldet. Domänencontroller nimmt Bastion immer aus.'));
            const sync = () => { rest.hidden = mode() === '' || mode() === 'off'; };
            pick.addEventListener('change', sync); sync();
            read = () => mode() === '' ? null : Object.assign({ mode: mode() }, ...editors.map(e => e.values()));
            box.replaceChildren(pick, rest);
            ok.disabled = false;
        }
        scope.addEventListener('change', show);
        async function save(seen) {
            const rule = read();
            const r = await call('Save', { ...at(), rule: rule && JSON.stringify(rule), seen }, true);
            if (r.preview) return preview(r.preview, () => save(r.seen));
            window.bastionToast(r.message, r.ok ? 'ok' : 'warn');
            if (r.ok) { d.close(); onRule(); setTimeout(() => onRule(), 4000); }
        }
        ok.onclick = async () => { ok.disabled = true; try { await save(); } catch (e) { failed(e); } ok.disabled = false; };
        show();
    }

    /** Was sich auf welchem Gerät ändert. Erst danach speichert Bastion. */
    function preview(rows, confirm) {
        const { d, content, ok, cancel } = dialog('Das ändert sich auf den Geräten', 'wide vuln-wide');
        const remove = rows.reduce((n, r) => n + r.remove.length, 0), added = rows.reduce((n, r) => n + r.add.length, 0), open = rows.filter(r => r.note).length;
        const lines = list => list.length ? list.map(x => el('div', null, x)) : [el('span', 'muted', '–')];
        content.append(el('p', null, rows.length ? `Bastion entfernt ${many(remove, 'Mitglied', 'Mitglieder')} und nimmt ${added.toLocaleString(bastionLang.numbers)} auf. Die Änderungen beginnen gleich nach dem Speichern, bei Geräten, die offline sind, sobald sie sich melden.` : 'Auf den Geräten ist schon alles so, wie es die Regel vorsieht. Bastion ändert jetzt nichts und gleicht künftige Abweichungen an.'));
        if (open) content.append(el('div', 'notice', `Von ${many(open, 'Gerät', 'Geräten')} kennt Bastion den Stand noch nicht. Dort gilt dieselbe Regel, wer entfernt wird, steht danach im Activity Feed.`));
        if (rows.length) content.append(table('local-groups-preview', ['Gerät', 'Kunde', 'Wird entfernt', 'Wird aufgenommen', 'Bleibt trotzdem'], rows, r => el('tr', null, el('td', null, r.name, r.note && el('span', 'inf-below', r.note)), el('td', null, r.customer || 'Nicht zugeordnet'), el('td', 'lg-out', ...lines(r.remove)), el('td', null, ...lines(r.add)), el('td', null, ...lines(r.stay.map(s => s + ' (letzter Administrator)')))), '').box);
        cancel.textContent = 'Zurück';
        ok.textContent = remove ? `Speichern und ${many(remove, 'Mitglied', 'Mitglieder')} entfernen` : 'Speichern';
        if (remove) ok.classList.add('danger-solid');
        ok.onclick = async () => { ok.disabled = true; d.close(); try { await confirm(); } catch (e) { failed(e); } };
    }

    document.querySelector('[data-lg-rules]')?.addEventListener('click', () => rules());
    // Aus der Suche: gleich mit dem Fenster öffnen.
    const jump = () => { if (location.hash === '#regeln' && document.querySelector('[data-lg-rules]')) { history.replaceState(null, '', location.pathname + location.search); rules(); } };
    window.addEventListener('hashchange', jump);
    jump();
    load();
    bastionFresh.every(() => load(true), { seconds: 30 });
    if (new URLSearchParams(location.search).has('rule')) rules();
})();
