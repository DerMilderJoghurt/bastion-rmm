// Bastion RMM – Registrierungs-Editor in Fenster, Tab oder Overlay. Daten per JSON (Pages/Devices/Registry.cshtml.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-registry]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const base = root.dataset.base, canEdit = root.dataset.canEdit === '1';
    const stateEl = $('[data-reg-state]');
    $('[data-tool-close]').addEventListener('click', () => bastionPopup.leave(() => history.back()));
    bastionPopup.tabButton($('[data-tool-tab]'), () => `${base}#${encodeURIComponent(current)}`);
    const rows = $('[data-reg-rows]'), tree = $('[data-reg-tree]'), pathInput = $('[data-reg-path]');
    if (!rows) { stateEl.textContent = 'Nicht verfügbar'; return; }
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const dialog = document.querySelector('[data-reg-dialog]'), form = document.querySelector('[data-reg-form]');
    let current = '', editing = null;
    const F = { name: form.elements.namedItem('name'), type: form.elements.namedItem('type'), data: form.elements.namedItem('data') };

    const setState = (text, kind) => { stateEl.textContent = text; stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    const join = (p, n) => p ? `${p}\\${n}` : n;

    async function call(handler, params, post) {
        const url = new URL(base, location.origin);
        url.searchParams.set('handler', handler);
        let init = { headers: { Accept: 'application/json' } };
        if (post) {
            init = { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) };
        } else {
            for (const [k, v] of Object.entries(params)) url.searchParams.set(k, v);
        }
        const res = await fetch(url, init);
        if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
        const body = await res.json();
        if (!body.ok) throw new Error(body.message || 'Fehler');
        return body;
    }
    const list = path => call('List', { path }).then(b => b.data);

    // ---- Baum (wird beim Aufklappen nachgeladen) ----
    function node(path, name) {
        const li = document.createElement('li');
        li.dataset.path = path;
        const row = document.createElement('div');
        row.className = 'tree-row';
        const twisty = Object.assign(document.createElement('button'), { type: 'button', className: 'tree-twisty', textContent: '▸' });
        twisty.setAttribute('aria-label', 'Aufklappen');
        const label = Object.assign(document.createElement('span'), { className: 'tree-label', textContent: name });
        row.append(twisty, label);
        li.append(row);
        twisty.addEventListener('click', ev => { ev.stopPropagation(); toggle(li); });
        row.addEventListener('click', () => open(path));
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
        try {
            const data = await list(path);
            current = data.path;
            pathInput.value = current;
            render(data);
            setState(`${data.subKeys.length} Unterschlüssel, ${data.values.filter(v => v.type !== 'REG_SZ' || v.name || v.data || v.display !== '(Wert nicht festgelegt)').length} Werte`, 'online');
            if (!markSelected(current) || fromInput) reveal(current);
        } catch (e) {
            setState(e.message, 'offline');
            pathInput.value = current;
        }
    }
    function render(data) {
        rows.replaceChildren(...data.values.map(v => {
            const tr = document.createElement('tr');
            const name = Object.assign(document.createElement('td'), { className: 'mono', textContent: v.name || '(Standard)' });
            const icon = v.type === 'REG_SZ' || v.type === 'REG_EXPAND_SZ' || v.type === 'REG_MULTI_SZ' ? 'ab' : '01';
            name.prepend(Object.assign(document.createElement('span'), { className: 'reg-icon ' + (icon === 'ab' ? 'str' : 'bin'), textContent: icon }));
            const type = Object.assign(document.createElement('td'), { textContent: v.type });
            const shown = Object.assign(document.createElement('td'), { className: 'mono reg-data', textContent: v.display, title: v.display });
            const actions = document.createElement('td');
            actions.className = 'files-actions';
            if (canEdit) {
                actions.append(button('Bearbeiten', 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', () => edit(v)));
                if (!(v.name === '' && v.display === '(Wert nicht festgelegt)'))
                    actions.append(button('Löschen', 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', () => removeValue(v), 'danger'));
            }
            tr.append(name, type, shown, actions);
            tr.addEventListener('click', () => {
                rows.querySelectorAll('tr.selected').forEach(r => r.classList.remove('selected'));
                tr.classList.add('selected');
            });
            if (canEdit) tr.addEventListener('dblclick', ev => { if (!ev.target.closest('button')) edit(v); });
            return tr;
        }));
        const editKey = canEdit && current.includes('\\');
        root.querySelectorAll('[data-reg-newvalue], [data-reg-newkey]').forEach(b => b.disabled = !canEdit || !current);
        const del = $('[data-reg-delkey]');
        if (del) del.disabled = !editKey;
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
    function edit(v) {
        editing = v;
        document.querySelector('[data-reg-dialog-title]').textContent = v ? 'Wert bearbeiten' : 'Neuer Wert';
        F.name.value = v?.name ?? '';
        F.name.readOnly = !!v;
        F.type.value = v?.type === 'REG_NONE' || v?.type === 'REG_UNKNOWN' ? 'REG_BINARY' : v?.type ?? 'REG_SZ';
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
            const body = await call('Set', { path: current, name: F.name.value, type: F.type.value, data: F.data.value }, true);
            dialog.close();
            setState(body.message, 'online');
            open(current);
        } catch (e) { err.textContent = e.message; err.hidden = false; }
    });
    document.querySelectorAll('[data-reg-cancel]').forEach(b => b.addEventListener('click', () => dialog.close()));
    async function removeValue(v) {
        if (!await bastionConfirm(`Wert „${v.name || '(Standard)'}“ löschen?`)) return;
        try { const b = await call('Delete', { path: current, name: v.name }, true); setState(b.message, 'online'); open(current); }
        catch (e) { setState(e.message, 'offline'); }
    }
    $('[data-reg-newvalue]')?.addEventListener('click', () => edit(null));
    $('[data-reg-newkey]')?.addEventListener('click', async () => {
        const name = await bastionPrompt('Name des neuen Schlüssels:');
        if (!name) return;
        try {
            const b = await call('CreateKey', { path: current, name }, true);
            setState(b.message, 'online');
            const li = markSelected(current);
            if (li) { li.querySelector(':scope > ul')?.remove(); await toggle(li, true); }
            open(join(current, name), true);
        } catch (e) { setState(e.message, 'offline'); }
    });
    $('[data-reg-delkey]')?.addEventListener('click', async () => {
        if (!current.includes('\\')) return;
        if (!await bastionConfirm(`Schlüssel „${current}“ mit allen Unterschlüsseln und Werten löschen?`)) return;
        try {
            const b = await call('Delete', { path: current, key: 'true' }, true);
            setState(b.message, 'online');
            const parent = current.slice(0, current.lastIndexOf('\\'));
            markSelected(current)?.remove();
            open(parent);
        } catch (e) { setState(e.message, 'offline'); }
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
            const start = decodeURIComponent(location.hash.slice(1));
            if (start) open(start, true);
        } catch (e) { setState(e.message, 'offline'); tree.textContent = e.message; }
    })();
})();
