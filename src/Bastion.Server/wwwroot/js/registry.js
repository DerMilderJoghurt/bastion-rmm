// Bastion RMM – Registrierungs-Editor in Fenster, Tab oder Overlay. Daten per JSON (Pages/Devices/Registry.cshtml.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-registry]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const base = root.dataset.base, canEdit = root.dataset.canEdit === '1', may = what => canEdit && window.bastionMay('registry.edit.' + what), canCreate = may('create'), canChange = may('change'), canDelete = may('delete'), hasTools = root.dataset.tools === '1';
    const stateEl = $('[data-reg-state]');
    $('[data-tool-close]').addEventListener('click', () => bastionPopup.leave(() => history.back()));
    bastionPopup.tabButton($('[data-tool-tab]'), () => `${base}#${encodeURIComponent(current)}${user ? `&user=${user}` : ''}`);
    const rows = $('[data-reg-rows]'), tree = $('[data-reg-tree]'), pathInput = $('[data-reg-path]');
    if (!rows) { stateEl.textContent = 'Nicht verfügbar'; return; }
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const dialog = document.querySelector('[data-reg-dialog]'), form = document.querySelector('[data-reg-form]');
    const userSelect = $('[data-reg-user]');
    // user: SID, deren Einträge HKEY_CURRENT_USER zeigt. Der Agent selbst läuft als SYSTEM.
    let current = '', editing = null, users = [], user = '', wanted = '', turn = 0;
    const F = { name: form.elements.namedItem('name'), type: form.elements.namedItem('type'), data: form.elements.namedItem('data') };

    /** Nur diesen einen Text schreibt der Agent, alles andere sind Daten. */
    const shownValue = v => v.display === '(Wert nicht festgelegt)' ? bastionSay(v.display) : v.display;
    const setState = (text, kind) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    const isHkcu = p => /^(HKEY_CURRENT_USER|HKCU)(\\|$)/i.test(p);
    const userName = sid => users.find(u => u.sid === sid)?.name;
    const ofUser = () => isHkcu(current) && user ? ` von ${userName(user) || user}` : '';
    const wellKnown = { '.DEFAULT': 'SYSTEM', 'S-1-5-18': 'SYSTEM', 'S-1-5-19': 'Lokaler Dienst', 'S-1-5-20': 'Netzwerkdienst' };
    const hint = path => {
        if (path === 'HKEY_CURRENT_USER') return user ? userName(user) || user : '';
        const sid = /^HKEY_USERS\\([^\\]+)$/.exec(path)?.[1];
        const name = sid && (wellKnown[sid] || userName(sid.replace(/_Classes$/i, '')));
        return name && name !== sid ? name : '';
    };
    const join = (p, n) => p ? `${p}\\${n}` : n;

    async function call(handler, params, post) {
        if (user) params = { ...params, user };
        const url = new URL(base, location.origin);
        url.searchParams.set('handler', handler);
        let init = { headers: { Accept: 'application/json' } };
        if (post) {
            init = { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) };
        } else {
            for (const [k, v] of Object.entries(params)) url.searchParams.set(k, v);
        }
        const res = await fetch(url, init);
        if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
        const body = await res.json();
        if (!body.ok) throw new Error(body.message || 'Fehler');
        return body;
    }
    const list = path => call('List', { path }).then(b => { if (b.data.users) setUsers(b.data.users); return b.data; });
    function setUsers(found) {
        users = found;
        if (!userSelect) return;
        if (!users.some(u => u.sid === user)) user = users[0]?.sid ?? '';
        userSelect.replaceChildren(...users.map(u => new Option(u.sid === 'S-1-5-18' ? u.name : `${u.name} (${u.loaded ? 'angemeldet' : 'nicht angemeldet'})`, u.sid)));
        userSelect.value = user;
    }
    userSelect?.addEventListener('change', async () => {
        user = userSelect.value;
        const old = [...tree.querySelectorAll('li')].find(l => l.dataset.path === 'HKEY_CURRENT_USER');
        old?.replaceWith(node('HKEY_CURRENT_USER', 'HKEY_CURRENT_USER'));
        // Denselben Schlüssel beim anderen Benutzer zeigen, sonst ganz oben anfangen.
        if (!await open(wanted, true)) await open('HKEY_CURRENT_USER', true);
    });

    // ---- Baum (wird beim Aufklappen nachgeladen) ----
    function node(path, name) {
        const li = document.createElement('li');
        li.dataset.path = path;
        const row = document.createElement('div');
        row.className = 'tree-row';
        const twisty = Object.assign(document.createElement('button'), { type: 'button', className: 'tree-twisty', textContent: '▸' });
        twisty.setAttribute('aria-label', 'Aufklappen');
        const label = Object.assign(document.createElement('span'), { className: 'tree-label', textContent: name });
        const who = hint(path), small = text => Object.assign(document.createElement('small'), { className: 'muted', textContent: text });
        // Eine SID füllt die Spalte, der Name steht deshalb davor.
        if (who && name.startsWith('S-1-')) label.replaceChildren(who + (/_Classes$/i.test(name) ? ', Classes' : ''), small(` ${name}`));
        else if (who) label.append(small(` (${who})`));
        label.title = name;
        row.append(twisty, label);
        li.append(row);
        twisty.addEventListener('click', ev => { ev.stopPropagation(); toggle(li); });
        row.addEventListener('click', () => open(path));
        row.addEventListener('contextmenu', ev => { if (ev.shiftKey) return; ev.preventDefault(); keyMenu(li, ev.clientX, ev.clientY); });
        row.addEventListener('dblclick', () => toggle(li));
        return li;
    }
    async function toggle(li, force) {
        const sub = li.querySelector(':scope > ul');
        const twisty = li.querySelector(':scope > .tree-row > .tree-twisty');
        if (sub && force !== true) { sub.remove(); twisty.textContent = '▸'; return null; }
        if (sub) return sub;
        twisty.textContent = '…';
        try {
            const data = await list(li.dataset.path);
            const ul = document.createElement('ul');
            ul.append(...data.subKeys.map(k => node(join(li.dataset.path, k), k)));
            li.append(ul);
            twisty.textContent = data.subKeys.length ? '▾' : '';
            return ul;
        } catch (e) { twisty.textContent = '▸'; setState(e.message, 'offline'); return null; }
    }
    function markSelected(path) {
        tree.querySelectorAll('.tree-row.selected').forEach(r => r.classList.remove('selected'));
        const li = [...tree.querySelectorAll('li')].find(l => l.dataset.path.toLowerCase() === path.toLowerCase());
        li?.querySelector(':scope > .tree-row').classList.add('selected');
        return li;
    }
    // Baum bis zum Pfad aufklappen (z. B. nach Eingabe im Pfadfeld).
    async function reveal(path) {
        const parts = path.split('\\');
        let p = '';
        for (let i = 0; i < parts.length - 1; i++) {
            p = join(p, parts[i]);
            const li = [...tree.querySelectorAll('li')].find(l => l.dataset.path.toLowerCase() === p.toLowerCase());
            if (!li || !(await toggle(li, true))) return;
        }
        markSelected(path)?.scrollIntoView({ block: 'nearest' });
    }

    // ---- Werte ----
    async function open(path, fromInput) {
        setState('Lade …', 'connecting');
        // Nur die letzte Anfrage zählt, sonst stünden nach einem schnellen Wechsel die Werte des vorigen Benutzers da.
        const mine = ++turn;
        wanted = path;
        try {
            const data = await list(path);
            if (mine !== turn) return true;
            current = data.path;
            pathInput.value = current;
            const own = userSelect ?? $('[data-reg-system]');
            if (own) own.hidden = !isHkcu(current);
            render(data);
            setState(`${data.subKeys.length} Unterschlüssel, ${data.values.filter(v => v.type !== 'REG_SZ' || v.name || v.data || v.display !== '(Wert nicht festgelegt)').length} Werte`, 'online');
            if (!markSelected(current) || fromInput) reveal(current);
            return true;
        } catch (e) {
            if (mine !== turn) return true;
            setState(e.message, 'offline');
            pathInput.value = wanted = current;
            return false;
        }
    }
    const bulk = canDelete && window.bastionBulk(rows.closest('table'), {
        one: 'Wert', many: 'Werte', text: () => `Schlüssel ${current}${ofUser()}`, done: () => open(current),
        remove: v => call('Delete', { path: current, name: v.name }, true).catch(e => ({ ok: false, message: e.message })),
    });
    function render(data) {
        rows.replaceChildren(...data.values.map(v => {
            const tr = document.createElement('tr');
            const name = Object.assign(document.createElement('td'), { className: 'mono', textContent: v.name || '(Standard)' });
            const icon = v.type === 'REG_SZ' || v.type === 'REG_EXPAND_SZ' || v.type === 'REG_MULTI_SZ' ? 'Ab' : '01';
            name.prepend(Object.assign(document.createElement('span'), { className: 'reg-icon ' + (icon === 'Ab' ? 'str' : 'bin'), textContent: icon }));
            const type = Object.assign(document.createElement('td'), { textContent: v.type });
            const shown = Object.assign(document.createElement('td'), { className: 'mono reg-data', textContent: shownValue(v), title: shownValue(v) });
            const actions = document.createElement('td');
            actions.className = 'files-actions';
            if (canEdit) {
                if (canChange) actions.append(button('Bearbeiten', 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', () => edit(v)));
                if (canDelete && !(v.name === '' && v.display === '(Wert nicht festgelegt)'))
                    actions.append(button('Löschen', 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', () => removeValue(v), 'danger'));
            }
            if (bulk) tr.append(v.name === '' && v.display === '(Wert nicht festgelegt)' ? bulk.cell() : bulk.cell(`${current}\\${v.name}`, v.name || '(Standard)', v));
            tr.append(name, type, shown, actions);
            tr.addEventListener('click', () => pickRow(tr));
            tr.reg = v;
            tr.addEventListener('contextmenu', ev => { if (ev.shiftKey) return; ev.preventDefault(); ev.stopPropagation(); pickRow(tr); valueMenu(v, ev.clientX, ev.clientY); });
            if (canChange) tr.addEventListener('dblclick', ev => { if (!ev.target.closest('button')) edit(v); });
            return tr;
        }));
        const editKey = canDelete && current.includes('\\');
        root.querySelectorAll('[data-reg-newvalue], [data-reg-newkey]').forEach(b => b.disabled = !canCreate || !current);
        const del = $('[data-reg-delkey]');
        if (del) del.disabled = !editKey || !!fixed(current);
    }
    function pickRow(tr) {
        rows.querySelectorAll('tr.selected').forEach(r => r.classList.remove('selected'));
        tr?.classList.add('selected');
    }
    function button(label, d, fn, cls) {
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'icon-button' + (cls ? ' ' + cls : '');
        b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}"/></svg>`;
        b.addEventListener('click', ev => { ev.stopPropagation(); fn(); });
        return b;
    }

    // ---- Bearbeiten ----
    const hints = {
        REG_DWORD: 'Zahl dezimal oder hex mit 0x (32 Bit)', REG_QWORD: 'Zahl dezimal oder hex mit 0x (64 Bit)',
        REG_BINARY: 'Hex-Bytes, z. B. 01 0a ff', REG_MULTI_SZ: 'Ein Eintrag pro Zeile', REG_EXPAND_SZ: '%Variablen% werden beim Lesen ersetzt', REG_SZ: '',
    };
    F.type.addEventListener('change', () => { document.querySelector('[data-reg-hint]').textContent = hints[F.type.value] ?? ''; });
    function edit(v, type) {
        editing = v;
        document.querySelector('[data-reg-dialog-title]').textContent = v ? 'Wert bearbeiten' : 'Neuer Wert';
        F.name.value = v?.name ?? '';
        F.name.readOnly = !!v;
        F.type.value = v?.type === 'REG_NONE' || v?.type === 'REG_UNKNOWN' ? 'REG_BINARY' : v?.type ?? type ?? 'REG_SZ';
        F.data.value = v ? (v.type === 'REG_BINARY' ? (v.data.match(/../g) ?? []).join(' ').toLowerCase() : v.data) : '';
        F.type.dispatchEvent(new Event('change'));
        document.querySelector('[data-reg-error]').hidden = true;
        dialog.showModal();
        (v ? F.data : F.name).focus();
    }
    form.addEventListener('submit', async ev => {
        ev.preventDefault();
        const err = document.querySelector('[data-reg-error]');
        try {
            const body = await call('Set', { path: current, name: F.name.value, type: F.type.value, data: F.data.value, fresh: String(!editing) }, true);
            dialog.close();
            setState(body.message, 'online');
            open(current);
        } catch (e) { err.textContent = e.message; err.hidden = false; }
    });
    document.querySelectorAll('[data-reg-cancel]').forEach(b => b.addEventListener('click', () => dialog.close()));
    async function removeValue(v) {
        if (!await bastionConfirm(`Wert „${v.name || '(Standard)'}“${ofUser()} löschen?`)) return;
        try { const b = await call('Delete', { path: current, name: v.name }, true); setState(b.message, 'online'); open(current); }
        catch (e) { failed(e); }
    }
    $('[data-reg-newvalue]')?.addEventListener('click', () => edit(null));
    const failed = e => { setState(e.message, 'offline'); bastionToast(e.message, 'error', 9000); };
    const find = path => [...tree.querySelectorAll('li')].find(l => l.dataset.path.toLowerCase() === path.toLowerCase());
    async function newKey(path) {
        const name = await bastionPrompt('', '', { title: 'Neuer Schlüssel', label: `Name, unter ${path}`, maxLength: 255, ok: 'Anlegen' });
        if (!name) return;
        try {
            const b = await call('CreateKey', { path, name }, true);
            setState(b.message, 'online');
            const li = find(path);
            if (li) { li.querySelector(':scope > ul')?.remove(); await toggle(li, true); }
            open(join(path, name), true);
        } catch (e) { failed(e); }
    }
    async function removeKey(path) {
        const last = path.lastIndexOf('\\');
        if (last < 0) return;
        if (!await bastionConfirm(`Schlüssel „${path}“${ofUser()} mit allen Unterschlüsseln und Werten löschen? Das lässt sich nicht rückgängig machen.${hasTools ? ' Über „Exportieren“ legst du vorher eine Sicherung an.' : ''}`)) return;
        try {
            const b = await call('Delete', { path, key: 'true' }, true);
            setState(b.message, 'online');
            find(path)?.remove();
            // Nur weg vom gelöschten Schlüssel, ein anderer geöffneter bleibt stehen.
            if (current.toLowerCase() === path.toLowerCase() || current.toLowerCase().startsWith(path.toLowerCase() + '\\')) open(path.slice(0, last));
        } catch (e) { failed(e); }
    }
    async function renameKey(path) {
        const last = path.lastIndexOf('\\'), parent = path.slice(0, last), old = path.slice(last + 1);
        const to = await bastionPrompt('', old, { title: 'Schlüssel umbenennen', label: `Neuer Name, unter ${parent}`, maxLength: 255, ok: 'Umbenennen' });
        if (!to || to === old) return;
        try {
            const b = await call('Rename', { path, to, key: 'true' }, true);
            setState(b.message, 'online');
            find(path)?.replaceWith(node(join(parent, to), to));
            if (current.toLowerCase() === path.toLowerCase() || current.toLowerCase().startsWith(path.toLowerCase() + '\\')) open(join(parent, to) + current.slice(path.length), true);
        } catch (e) { failed(e); }
    }
    async function renameValue(v) {
        const to = await bastionPrompt('', v.name, { title: 'Wert umbenennen', label: 'Neuer Name', maxLength: 16383, ok: 'Umbenennen' });
        if (!to || to === v.name) return;
        try { const b = await call('Rename', { path: current, name: v.name, to }, true); setState(b.message, 'online'); await open(current); pickRow([...rows.children].find(r => r.reg?.name === to)); }
        catch (e) { failed(e); }
    }
    $('[data-reg-newkey]')?.addEventListener('click', () => newKey(current));
    $('[data-reg-delkey]')?.addEventListener('click', () => removeKey(current));

    // ---- Suche, Export, Berechtigungen (js/registry-tools.js) ----
    const tools = hasTools ? window.bastionRegistryTools({
        call, device: root.dataset.device, user: () => user, path: () => current,
        async open(path, value) {
            if (!await open(path, true)) return;
            const tr = value === null || value === undefined ? null : [...rows.children].find(r => r.reg && r.reg.name.toLowerCase() === value.toLowerCase());
            pickRow(tr); tr?.scrollIntoView({ block: 'center' });
        },
    }) : null;
    $('[data-reg-find]')?.addEventListener('click', () => tools.search('all'));

    // ---- Rechtsklickmenü wie im regedit ----
    const { item, sub } = window.bastionMenu;
    const P = {
        open: 'M6 9l6 6 6-6', add: 'M12 5v14M5 12h14', key: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', text: 'M5 6h14M12 6v13', bits: 'M8 6h1v12M15 6h1v12M5 12h.01M12 12h.01M19 12h.01',
        find: 'M11 18a7 7 0 1 1 0-14 7 7 0 0 1 0 14zM20 20l-4-4', del: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', name: 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', save: 'M12 3v12M7 10l5 5 5-5M4 20h16', rights: 'M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6z', copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
    };
    const Kinds = [['REG_SZ', 'Zeichenfolge', P.text], ['REG_BINARY', 'Binärwert', P.bits], ['REG_DWORD', 'DWORD-Wert (32-Bit)', P.bits], ['REG_QWORD', 'QWORD-Wert (64-Bit)', P.bits], ['REG_MULTI_SZ', 'Wert der mehrteiligen Zeichenfolge', P.text], ['REG_EXPAND_SZ', 'Wert der erweiterbaren Zeichenfolge', P.text]];
    const off = why => why ? `disabled data-tip="${why}"` : '';
    const old = hasTools ? '' : `Braucht mindestens Agent ${root.dataset.toolsVersion}`;
    const No = canEdit ? 'Dafür fehlt dir das Recht' : 'Du darfst die Registrierung nur lesen', noCreate = canCreate ? '' : No, noChange = canChange ? '' : No, noDelete = canDelete ? '' : No;
    const news = () => sub(P.add, 'Neu', item('newkey', P.key, 'Schlüssel') + '<div class="menu-sep"></div>' + Kinds.map(([t, label, d]) => item('new:' + t, d, label)).join(''), off(noCreate));
    /** Hauptzweige und was direkt unter HKEY_LOCAL_MACHINE und HKEY_USERS liegt, gehört fest zu Windows. */
    const fixed = path => !path.includes('\\') || /^(HKEY_LOCAL_MACHINE|HKEY_USERS)\\[^\\]+$/i.test(path) || /^HKEY_CURRENT_USER\\Software$/i.test(path) ? 'Gehört fest zu Windows' : '';
    async function create(act, path) {
        if (act === 'newkey') { newKey(path); return true; }
        if (!act.startsWith('new:')) return false;
        if (path.toLowerCase() === current.toLowerCase() || await open(path)) edit(null, act.slice(4));
        return true;
    }
    function keyMenu(li, x, y) {
        const path = li.dataset.path, isOpen = !!li.querySelector(':scope > ul');
        tree.querySelectorAll('.tree-row.marked').forEach(r => r.classList.remove('marked'));
        li.querySelector(':scope > .tree-row').classList.add('marked');
        window.bastionMenu(x, y, path.split('\\').pop(), [
            item('toggle', isOpen ? 'M6 15l6-6 6 6' : P.open, isOpen ? 'Reduzieren' : 'Erweitern') + news() + item('find', P.find, 'Suchen …', off(old)),
            item('delete', P.del, 'Löschen', off(noDelete || fixed(path)), 'danger') + item('rename', P.name, 'Umbenennen', off(noChange || fixed(path) || old)),
            item('export', P.save, 'Exportieren', off(old)) + item('rights', P.rights, 'Berechtigungen …', off(old)),
            item('copy', P.copy, 'Schlüsselnamen kopieren'),
        ], async act => {
            if (await create(act, path)) return;
            if (act === 'toggle') toggle(li);
            else if (act === 'find') { if (await open(path)) tools.search('here'); }
            else if (act === 'delete') removeKey(path);
            else if (act === 'rename') renameKey(path);
            else if (act === 'export') tools.exportKey(path);
            else if (act === 'rights') tools.permissions(path);
            else window.bastionDom.copy(path, 'Schlüsselname kopiert.');
        });
    }
    function valueMenu(v, x, y) {
        const none = v.name === '' && v.display === '(Wert nicht festgelegt)';
        window.bastionMenu(x, y, v.name || '(Standard)', [
            item('edit', P.name, 'Bearbeiten …', off(noChange)),
            item('delete', P.del, 'Löschen', off(noDelete || (none ? 'Der Wert ist nicht festgelegt' : '')), 'danger') + item('rename', P.text, 'Umbenennen', off(noChange || (v.name === '' ? 'Der Standardwert hat keinen Namen' : '') || old)),
            item('name', P.copy, 'Namen kopieren') + item('data', P.copy, 'Daten kopieren', off(none ? 'Der Wert ist nicht festgelegt' : '')),
        ], act => act === 'edit' ? edit(v) : act === 'delete' ? removeValue(v) : act === 'rename' ? renameValue(v) : act === 'name' ? window.bastionDom.copy(v.name || '(Standard)', 'Name kopiert.') : window.bastionDom.copy(v.data, 'Daten kopiert.'));
    }
    // Freie Fläche rechts: nur „Neu“, wie im regedit.
    rows.closest('.tool-list').addEventListener('contextmenu', ev => {
        if (ev.shiftKey || ev.target.closest('thead') || !current) return;
        ev.preventDefault(); pickRow(null);
        window.bastionMenu(ev.clientX, ev.clientY, current.split('\\').pop(), [news()], act => create(act, current));
    });
    // Tasten wie im regedit: F2 umbenennen, Entf löschen, F5 neu laden, Strg+F suchen.
    document.addEventListener('keydown', ev => {
        if (document.querySelector('dialog[open]') || document.querySelector('.ctx-menu:not([hidden])') || ev.target.closest('input, textarea, select') || !current) return;
        const v = rows.querySelector('tr.selected')?.reg, act = ev.key === 'F2' && canChange && hasTools ? () => v ? v.name && renameValue(v) : !fixed(current) && renameKey(current)
            : ev.key === 'Delete' && canDelete ? () => v ? removeValue(v) : !fixed(current) && removeKey(current)
                : ev.key === 'F5' ? () => open(current) : (ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === 'f' && tools ? () => tools.search('all') : null;
        if (act) { ev.preventDefault(); act(); }
    });

    $('[data-reg-path-form]').addEventListener('submit', ev => { ev.preventDefault(); const p = pathInput.value.trim().replace(/^Computer\\/i, ''); if (p) open(p, true); });

    (async () => {
        try {
            const top = await list('');
            const ul = document.createElement('ul');
            const computer = document.createElement('div');
            computer.className = 'tree-root';
            computer.textContent = 'Computer';
            ul.append(...top.subKeys.map(k => node(k, k)));
            tree.replaceChildren(computer, ul);
            await open('HKEY_LOCAL_MACHINE');
            const hklm = [...tree.querySelectorAll('li')].find(l => l.dataset.path === 'HKEY_LOCAL_MACHINE');
            if (hklm) await toggle(hklm, true);
            // Beim Umzug in einen Tab steht der Schlüssel hinter dem #.
            const [start, sid] = location.hash.slice(1).split('&user=').map(decodeURIComponent);
            if (sid && userSelect && users.some(u => u.sid === sid) && sid !== user) { userSelect.value = user = sid; tree.querySelector('li[data-path="HKEY_CURRENT_USER"]')?.replaceWith(node('HKEY_CURRENT_USER', 'HKEY_CURRENT_USER')); }
            if (start) open(start, true);
        } catch (e) { setState(e.message, 'offline'); tree.textContent = e.message; }
    })();
})();
