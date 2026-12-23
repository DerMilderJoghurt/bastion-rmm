// Zuweisungen (ab 0.28.0): Regel-Liste und Regel-Editor mit verschachtelten Gruppen, UND/ODER und Drag & Drop.
(() => {
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const toast = (text, kind) => window.bastionToast ? window.bastionToast(text, kind) : console.log(text);
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const Icons = {
        plus: 'M12 5v14M5 12h14',
        trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        close: 'M6 6l12 12M18 6L6 18',
        grip: 'M9 5h.01M15 5h.01M9 12h.01M15 12h.01M9 19h.01M15 19h.01',
        device: 'M3 4h18v12H3zM8 20h8M12 16v4',
        caret: 'M6 9l6 6 6-6',
        check: 'M5 12l5 5L20 7',
    };

    async function post(handler, data, json, path = location.pathname) {
        const url = path + '?handler=' + handler;
        const res = await fetch(url, {
            method: 'POST',
            headers: json
                ? { Accept: 'application/json', 'Content-Type': 'application/json', RequestVerificationToken: token }
                : { Accept: 'application/json', RequestVerificationToken: token },
            body: json ? JSON.stringify(data) : new URLSearchParams(data),
        });
        if (res.status === 403) return { ok: false, message: 'Dafür fehlt dir das Recht.' };
        if (!res.ok) return { ok: false, message: 'Fehler ' + res.status };
        return res.json();
    }

    /** Dialog vor dem Löschen. Er zeigt, wo die Regeln verwendet werden. true = gelöscht. */
    async function remove(ids, name) {
        const uses = await fetch('/assignments?handler=Uses&ids=' + ids, { cache: 'no-store', headers: { Accept: 'application/json' } }).then(r => r.ok && !r.redirected ? r.json() : null, () => null);
        if (!uses) { toast('Bastion konnte nicht prüfen, wo die Regel verwendet wird. Bitte noch einmal versuchen.', 'error'); return false; }
        const one = !ids.includes(','), fixed = uses.filter(u => !u.loose), blocked = fixed.length > 0;
        const what = one ? `„${name}“` : name;
        const items = (blocked ? fixed : uses).map(u => `<li>${u.href ? `<a href="${esc(u.href)}">${esc(u.name)}</a>` : `<strong>${esc(u.name)}</strong>`}
            <span class="badge">${u.rule ? 'Regel' : 'Einstellung'}</span> <span class="muted">${esc(u.note)}${one ? '' : ` · verwendet „${esc(u.target)}“`}</span></li>`).join('');
        const text = blocked ? 'Diese Stellen würden sonst unbemerkt mehr oder weniger Geräte treffen. Nimm die Regel zuerst dort heraus.'
            : uses.length ? 'Diese Regeln hängen von allen Zuweisungen ab. Nach dem Löschen können sie andere Geräte treffen.'
            : 'Keine andere Stelle verwendet sie. Das Löschen lässt sich nicht rückgängig machen.';
        const d = document.createElement('dialog');
        d.className = 'modal wide';
        d.innerHTML = `<form method="dialog" class="modal-body">
            <div class="modal-head"><h2>${esc(blocked ? (one ? `${what} wird noch verwendet` : 'Markierte Regeln werden noch verwendet') : `${what} löschen?`)}</h2></div>
            <p class="asg-remove-text">${text}</p>${items ? `<ul class="asg-devlist asg-refs asg-remove-list">${items}</ul>` : ''}
            <div class="modal-actions"><button type="submit" class="button secondary" value="">${blocked ? 'Schließen' : 'Abbrechen'}</button>
            ${blocked ? '' : '<button type="submit" class="button danger" value="ok">Löschen</button>'}</div></form>`;
        document.body.append(d);
        d.showModal();
        await new Promise(done => d.addEventListener('close', done, { once: true }));
        d.remove();
        if (d.returnValue !== 'ok') return false;
        const r = await post('Delete', { ids, confirmed: uses.length > 0 }, false, '/assignments').catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        if (!r.ok) toast(r.message, 'error');
        return r.ok;
    }

    // ---------------- Liste ----------------
    const list = document.querySelector('[data-asg-list]');
    const newBtn = document.querySelector('[data-asg-new]');
    if (newBtn) newBtn.addEventListener('click', async () => {
        const name = await bastionPrompt('Vergib einen sprechenden Namen. Filter, Priorität und Typ legst du danach im Editor fest.', '', {
            title: 'Neue Zuweisung', ok: 'Anlegen', label: 'Name der Zuweisung', placeholder: 'z. B. „Server mit Tag Backup“', maxLength: 200,
        });
        if (!name) return;
        const r = await post('Create', { name });
        if (r.ok) location.href = '/assignments/' + r.extra.id;
        else toast(r.message, 'error');
    });
    if (list) {
        const table = document.querySelector('.asg-table');
        const rows = [...table.querySelectorAll('tbody tr[data-id]')];
        const q = list.querySelector('[data-asg-q]');
        const type = list.querySelector('[data-asg-type]');
        const empty = table.querySelector('[data-asg-empty]');
        const count = document.querySelector('[data-asg-count]');
        const all = table.querySelector('[data-asg-all]');
        const bulk = list.querySelector('[data-asg-bulk]');
        const key = 'bastion.assignments.list';
        try { const s = JSON.parse(sessionStorage.getItem(key) || '{}'); q.value = s.q || ''; type.value = s.type || ''; } catch { }

        const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'assignments', () => apply());
        const matches = () => {
            const text = q.value.trim().toLowerCase();
            return rows.filter(tr => (!text || tr.dataset.name.toLowerCase().includes(text)) && (!type.value || tr.dataset.type === type.value));
        };
        const cf = window.bastionFilter.attach(table, { items: matches, change: () => { foot.reset(); apply(); } });
        function apply() {
            const hits = cf.apply(matches());
            const shown = hits.length, page = new Set(foot.slice(hits));
            for (const tr of rows) tr.hidden = !page.has(tr);
            if (empty && rows.length) {
                empty.hidden = shown > 0;
            }
            count.textContent = shown === rows.length ? `${rows.length} ${rows.length === 1 ? 'Regel' : 'Regeln'}` : `${shown} von ${rows.length} Regeln`;
            try { sessionStorage.setItem(key, JSON.stringify({ q: q.value, type: type.value })); } catch { }
            selection();
        }
        const selected = () => rows.filter(tr => !tr.hidden && tr.querySelector('[data-asg-sel]')?.checked);
        function selection() {
            if (!bulk) return;
            const s = selected();
            rows.forEach(tr => tr.classList.toggle('selected', !!tr.querySelector('[data-asg-sel]')?.checked));
            bulk.hidden = s.length === 0;
            bulk.querySelector('[data-asg-selcount]').textContent = `${s.length} markiert`;
            const visible = rows.filter(tr => !tr.hidden);
            if (all) { all.checked = s.length > 0 && s.length === visible.length; all.indeterminate = s.length > 0 && s.length < visible.length; }
        }
        q.addEventListener('input', apply);
        type.addEventListener('change', apply);
        list.querySelector('[data-asg-reload]').addEventListener('click', () => location.reload());
        all?.addEventListener('change', () => { rows.filter(tr => !tr.hidden).forEach(tr => tr.querySelector('[data-asg-sel]').checked = all.checked); selection(); });
        table.addEventListener('change', e => { if (e.target.matches('[data-asg-sel]')) selection(); });
        table.addEventListener('click', async e => {
            const tr = e.target.closest('tr[data-id]');
            if (!tr) return;
            if (e.target.closest('[data-asg-dup]')) {
                const r = await post('Duplicate', { id: tr.dataset.id });
                if (r.ok) location.href = '/assignments/' + r.extra.id; else toast(r.message, 'error');
            } else if (e.target.closest('[data-asg-del]')) {
                if (await remove(tr.dataset.id, tr.dataset.name)) location.reload();
            }
        });
        bulk?.addEventListener('click', async e => {
            const op = e.target.closest('[data-asg-bulk-op]')?.dataset.asgBulkOp;
            if (!op) return;
            const s = selected();
            const ids = s.map(tr => tr.dataset.id).join(',');
            if (op === 'delete') {
                if (await remove(ids, s.length === 1 ? s[0].dataset.name : `${s.length} Regeln`)) location.reload();
            } else {
                const r = await post('Active', { ids, active: op === 'on' });
                if (r.ok) location.reload(); else toast(r.message, 'error');
            }
        });
        apply();
    }

    // ---------------- Editor ----------------
    const editor = document.querySelector('[data-asg-editor]');
    if (!editor) return;
    const data = JSON.parse(editor.querySelector('[data-asg-data]').textContent);
    const canEdit = !!data.canEdit;
    const rule = data.rule;
    const fields = Object.fromEntries(data.catalog.fields.map(f => [f.key, f]));
    const ops = data.catalog.operators;
    const customers = data.customers;
    const SuggestFields = new Set(['name', 'os', 'manufacturer', 'model', 'domain', 'ou', 'tags', 'customer', 'site', 'software', 'softwareVersion', 'service', 'role', 'ruleName', 'custom']);
    let seq = 0;
    let dirty = false, draft = null;
    // Entwurf: „Wiederherstellen“ lädt die Seite neu und baut sie aus dem Entwurf statt aus dem gespeicherten Stand auf.
    const DraftKey = location.pathname, RestoreKey = 'bastion-restore:' + DraftKey;
    const plain = n => n.items ? { op: n.op === 'or' ? 'or' : 'and', items: n.items.filter(c => c && (c.items || fields[c.field])).map(plain) } : strip(n);
    const draftBase = { name: rule.name, priority: rule.priority, type: rule.type, active: rule.active, allCustomers: rule.allCustomers, customerIds: rule.customerIds || [], siteIds: rule.siteIds || [], filter: plain(rule.filter?.items ? rule.filter : { items: [] }) };
    let restored = false;
    function restoreDraft(d) { try { sessionStorage.setItem(RestoreKey, JSON.stringify(d)); } catch { return; } location.reload(); }
    try {
        const d = JSON.parse(sessionStorage.getItem(RestoreKey));
        sessionStorage.removeItem(RestoreKey);
        if (canEdit && d?.filter?.items && data.types.some(t => t.key === d.type)) {
            Object.assign(rule, d, { filter: plain(d.filter) });
            restored = true;
        }
    } catch { }

    // Jeder Knoten bekommt eine Kennung für Drag & Drop; beim Speichern fällt sie weg.
    function prepare(node) {
        node._id = ++seq;
        if (node.items) node.items.forEach(prepare);
        return node;
    }
    const root = prepare(rule.filter && rule.filter.items ? rule.filter : { op: 'and', items: [] });
    root.op = root.op === 'or' ? 'or' : 'and';
    function strip(node) {
        if (node.items) return { op: node.op, items: node.items.map(strip) };
        const o = { field: node.field, cmp: node.cmp, value: node.value ?? '' };
        if (node.version != null) o.version = node.version;
        if (node.field === 'custom' && node.key) o.key = node.key;
        return o;
    }
    function find(id, node = root, parent = null) {
        if (node._id === id) return { node, parent };
        for (const c of node.items || []) { const r = find(id, c, node); if (r) return r; }
        return null;
    }
    const contains = (node, id) => node._id === id || (node.items || []).some(c => contains(c, id));

    // --- Kopf und Grundfelder ---
    const $ = s => document.querySelector(s);
    const nameIn = editor.querySelector('[data-asg-name]');
    const prioIn = editor.querySelector('[data-asg-prio]');
    const typeSel = editor.querySelector('[data-asg-type]');
    const typeDesc = editor.querySelector('[data-asg-type-desc]');
    const activeIn = editor.querySelector('[data-asg-active]');
    const allCust = editor.querySelector('[data-asg-allcust]');
    const allSites = editor.querySelector('[data-asg-allsites]');
    const custBox = editor.querySelector('[data-asg-customers]');
    const siteBox = editor.querySelector('[data-asg-sites]');
    const filterBox = editor.querySelector('[data-asg-filter]');

    nameIn.value = rule.name;
    prioIn.value = rule.priority;
    typeSel.innerHTML = data.types.map(t => `<option value="${esc(t.key)}">${esc(t.label)}</option>`).join('');
    typeSel.value = rule.type;
    // Typ-Auswahl als eigene Liste: farbige Beschriftung plus Beschreibung je Eintrag.
    const typeDd = document.createElement('div');
    typeDd.className = 'asg-dd';
    typeSel.hidden = true;
    typeSel.after(typeDd);
    const typeBadge = key => { const t = data.types.find(x => x.key === key); return `<span class="badge asg-type-${esc(key)}">${esc(t ? t.label : key)}</span>`; };
    function renderTypeDd(open) {
        typeDd.innerHTML = `<button type="button" class="asg-dd-field" ${canEdit ? '' : 'disabled'} aria-haspopup="listbox">${typeBadge(typeSel.value)}
                <span class="asg-picker-caret">${ico(Icons.caret)}</span></button>
            <div class="asg-dd-menu" role="listbox" ${open ? '' : 'hidden'}>${data.types.map(t => `
                <button type="button" class="asg-dd-opt ${t.key === typeSel.value ? 'on' : ''}" data-type="${esc(t.key)}" role="option">
                    <span class="asg-dd-check">${t.key === typeSel.value ? ico(Icons.check) : ''}</span>
                    <span>${typeBadge(t.key)}<span class="asg-dd-desc">${esc(t.description)}</span></span>
                </button>`).join('')}</div>`;
    }
    renderTypeDd(false);
    typeDd.addEventListener('click', e => {
        const opt = e.target.closest('[data-type]');
        if (opt) {
            typeSel.value = opt.dataset.type;
            typeSel.dispatchEvent(new Event('change'));
            renderTypeDd(false);
            typeDd.querySelector('.asg-dd-field').focus();
            return;
        }
        if (e.target.closest('.asg-dd-field')) renderTypeDd(typeDd.querySelector('.asg-dd-menu').hidden);
    });
    typeDd.addEventListener('keydown', e => { if (e.key === 'Escape') renderTypeDd(false); });
    document.addEventListener('click', e => { if (e.target.isConnected && !typeDd.contains(e.target) && !typeDd.querySelector('.asg-dd-menu').hidden) renderTypeDd(false); });
    // „Ausgewertet von“: welche Bereiche diese Regel auswerten (Typ „Alle“ = alle Bereiche).
    function renderUsedBy() {
        const usedBy = $('[data-asg-usedby]');
        if (!usedBy) return;
        const keys = typeSel.value === 'all' ? data.types.filter(t => t.key !== 'all').map(t => t.key) : [typeSel.value];
        usedBy.innerHTML = keys.map(typeBadge).join(' ');
    }
    renderUsedBy();
    activeIn.checked = rule.active;
    allCust.checked = rule.allCustomers;
    const state = { customerIds: new Set(rule.customerIds || []), siteIds: new Set(rule.siteIds || []) };
    allSites.checked = state.siteIds.size === 0;

    function typeInfo() {
        const t = data.types.find(x => x.key === typeSel.value);
        typeDesc.textContent = t ? t.description : '';
    }
    function head() {
        $('[data-asg-head-name]').textContent = nameIn.value.trim() || rule.name;
        const t = data.types.find(x => x.key === typeSel.value);
        const tb = $('[data-asg-head-type]');
        tb.textContent = t ? t.label : typeSel.value;
        tb.className = 'badge asg-type-' + typeSel.value;
        const ab = $('[data-asg-head-active]');
        ab.textContent = activeIn.checked ? 'Aktiv' : 'Inaktiv';
        ab.className = 'badge' + (activeIn.checked ? ' ok' : '');
        $('[data-asg-head-prio]').textContent = 'Priorität: ' + (prioIn.value || 0);
    }
    function changed(preview = true) {
        dirty = true;
        draft?.changed();
        head();
        if (preview) schedulePreview();
    }
    typeInfo();
    nameIn.addEventListener('input', () => changed(false));
    prioIn.addEventListener('input', () => changed(false));
    typeSel.addEventListener('change', () => { typeInfo(); renderUsedBy(); changed(false); });
    activeIn.addEventListener('change', () => changed(false));
    // „Für alle Kunden“ / „Für alle Standorte“ einschalten leert die Auswahl darunter.
    allCust.addEventListener('change', () => {
        if (allCust.checked) { state.customerIds.clear(); state.siteIds.clear(); allSites.checked = true; }
        renderScope(); changed();
    });
    allSites.addEventListener('change', () => { if (allSites.checked) state.siteIds.clear(); renderScope(); changed(); });

    // --- Auswahl Kunden und Standorte: Chips, Suche direkt im Feld, Liste mit Haken, bleibt beim Auswählen offen ---
    function picker(box, items, selected, opts) {
        const chips = [...selected].map(id => items.find(i => i.id === id)).filter(Boolean);
        const off = !!opts.disabled || !canEdit;
        box.classList.toggle('disabled', !!opts.disabled);
        box._q = box._q || '';
        box.innerHTML = `
            <div class="asg-picker-field">
                ${chips.map(c => `<span class="tag">${esc(c.name)}${off ? '' : `<button type="button" data-remove="${esc(c.id)}" aria-label="${esc(c.name)} entfernen">×</button>`}</span>`).join('')}
                <input type="text" class="asg-picker-input" placeholder="${esc(chips.length ? '' : opts.placeholder)}" value="${esc(box._q)}" autocomplete="off" ${off ? 'disabled' : ''} />
                ${chips.length && !off ? `<button type="button" class="asg-picker-clear" data-clear aria-label="Auswahl leeren" data-tip="Auswahl leeren">×</button>` : ''}
                <span class="asg-picker-caret">${ico(Icons.caret)}</span>
            </div>
            <div class="asg-picker-menu" ${box._open && !off ? '' : 'hidden'} role="listbox"><div class="asg-picker-list"></div></div>`;
        if (off) { box._open = false; return; }
        const field = box.querySelector('.asg-picker-field');
        const input = field.querySelector('input');
        const menu = box.querySelector('.asg-picker-menu');
        const listEl = menu.querySelector('.asg-picker-list');
        let active = 0;
        function fill() {
            const t = box._q.trim().toLowerCase();
            const shown = items.filter(i => !t || i.name.toLowerCase().includes(t));
            active = Math.min(active, Math.max(0, shown.length - 1));
            listEl.innerHTML = shown.length
                ? shown.map((i, n) => `<button type="button" class="asg-picker-opt ${selected.has(i.id) ? 'on' : ''} ${n === active ? 'active' : ''}" data-id="${esc(i.id)}" role="option">
                    <span class="asg-dd-check">${selected.has(i.id) ? ico(Icons.check) : ''}</span>${esc(i.name)}</button>`).join('')
                : '<p class="muted fine">Nichts gefunden.</p>';
        }
        const open = () => { box._open = true; menu.hidden = false; fill(); };
        if (box._open) fill();
        const toggle = id => { if (selected.has(id)) selected.delete(id); else selected.add(id); opts.onChange(); };
        field.addEventListener('mousedown', e => {
            if (e.target.closest('[data-remove], [data-clear]')) return;
            if (e.target !== input) e.preventDefault();
            input.focus();
            if (menu.hidden) open(); else if (e.target !== input) { box._open = false; menu.hidden = true; }
        });
        field.addEventListener('click', e => {
            const rm = e.target.closest('[data-remove]');
            if (rm) { selected.delete(rm.dataset.remove); opts.onChange(); return; }
            if (e.target.closest('[data-clear]')) { selected.clear(); box._q = ''; opts.onChange(); }
        });
        input.addEventListener('input', () => { box._q = input.value; active = 0; open(); });
        input.addEventListener('focus', () => { if (menu.hidden) open(); });
        input.addEventListener('keydown', e => {
            const opts2 = [...listEl.querySelectorAll('[data-id]')];
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                if (menu.hidden) { open(); return; }
                active = (active + (e.key === 'ArrowDown' ? 1 : -1) + opts2.length) % Math.max(1, opts2.length);
                opts2.forEach((o, n) => o.classList.toggle('active', n === active));
                opts2[active]?.scrollIntoView({ block: 'nearest' });
            } else if (e.key === 'Enter') {
                e.preventDefault();
                if (opts2[active]) toggle(opts2[active].dataset.id);
            } else if (e.key === 'Escape') {
                box._open = false; menu.hidden = true;
            } else if (e.key === 'Backspace' && input.value === '' && selected.size) {
                selected.delete([...selected].pop()); opts.onChange();
            }
        });
        listEl.addEventListener('mousedown', e => e.preventDefault());
        listEl.addEventListener('click', e => { const o = e.target.closest('[data-id]'); if (o) toggle(o.dataset.id); });
    }
    document.addEventListener('mousedown', e => {
        document.querySelectorAll('.asg-picker').forEach(p => {
            if (p._open && !p.contains(e.target)) { p._open = false; p._q = ''; const m = p.querySelector('.asg-picker-menu'); if (m) m.hidden = true; const i = p.querySelector('.asg-picker-input'); if (i) i.value = ''; }
        });
    });
    function renderScope() {
        // Fokus und offene Liste bleiben nach dem Neuzeichnen erhalten.
        const focused = document.activeElement?.closest?.('.asg-picker');
        picker(custBox, customers, state.customerIds, {
            disabled: allCust.checked, placeholder: allCust.checked ? 'Alle Kunden' : 'Kunden wählen …',
            onChange: () => {
                if (state.customerIds.size !== 1) { state.siteIds.clear(); allSites.checked = true; }
                renderScope(); changed();
            },
        });
        const single = !allCust.checked && state.customerIds.size === 1;
        const cust = single ? customers.find(c => c.id === [...state.customerIds][0]) : null;
        allSites.disabled = !single || !canEdit;
        if (!single) allSites.checked = true;
        picker(siteBox, cust ? cust.sites : [], state.siteIds, {
            disabled: !single || allSites.checked,
            placeholder: !single ? (allCust.checked ? 'Alle Standorte' : 'Erst einen einzelnen Kunden wählen, um Standorte zu filtern.') : allSites.checked ? 'Alle Standorte von ' + cust.name : 'Standorte wählen …',
            onChange: () => { renderScope(); changed(); },
        });
        if (focused) focused.querySelector('.asg-picker-input:not(:disabled)')?.focus();
    }
    renderScope();

    // --- Filterbaum ---
    const fieldOptions = data.catalog.fields.map(f => `<option value="${esc(f.key)}">${esc(f.label)}</option>`).join('');
    const customFields = data.customFields || [];
    const CustomKinds = { number: 'number', bool: 'bool', list: 'choice', date: 'date' };
    const customOf = node => customFields.find(c => c.id === node.key);
    // Filterart einer Bedingung; bei eigenen Feldern nach dem Typ des gewählten Felds.
    function kindOf(node) {
        const f = fields[node.field];
        if (!f) return 'text';
        if (f.kind !== 'custom') return f.kind;
        const c = customOf(node);
        return c ? CustomKinds[c.type] || 'text' : 'text';
    }
    function opsFor(node) { return ops[kindOf(node)] || []; }
    function newCondition() { return prepare({ field: 'name', cmp: 'eq', value: '' }); }
    function newGroup() { return prepare({ op: 'and', items: [] }); }

    function valueInput(node) {
        const f = fields[node.field];
        const op = opsFor(node).find(o => o.key === node.cmp);
        const dis = canEdit ? '' : 'disabled';
        if (!f) return '';
        const kind = kindOf(node);
        if (f.kind === 'version') {
            return `<input type="text" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(f.placeholder)}" data-suggest ${dis} autocomplete="off" />` +
                (op && op.needsValue ? `<input type="text" class="asg-in asg-version" data-k="version" value="${esc(node.version)}" placeholder="Version, z. B. 24.1" ${dis} />` : '');
        }
        if (op && !op.needsValue) return '<span class="asg-in asg-novalue"></span>';
        if (f.kind === 'custom' && !customOf(node)) return '<span class="asg-in asg-novalue"></span>';
        if (kind === 'choice' && op && !op.multi) {
            const c = customOf(node);
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${c.options.map(o => `<option ${o === node.value ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
        }
        if (kind === 'date') return `<input type="date" class="asg-in" data-k="value" value="${esc(node.value)}" ${dis} />`;
        if (kind === 'number') return `<input type="text" inputmode="decimal" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="Zahl" ${dis} autocomplete="off" />`;
        if (f.kind === 'enum') {
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${f.options.map(o => `<option ${o === node.value ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
        }
        if (kind === 'bool') {
            return `<select class="select asg-in" data-k="value" ${dis}><option value="true" ${node.value !== 'false' ? 'selected' : ''}>Ja</option><option value="false" ${node.value === 'false' ? 'selected' : ''}>Nein</option></select>`;
        }
        if (f.kind === 'rule') {
            const opts = data.rules.map(r => `<option value="${esc(r.id)}" ${r.id === node.value ? 'selected' : ''}>${esc(r.name)}</option>`).join('');
            const missing = node.value && !data.rules.some(r => r.id === node.value) ? '<option value="" selected>(gelöschte Regel)</option>' : '';
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Regel wählen</option>${missing}${opts}</select>`;
        }
        if (op && op.multi) {
            // Mehrere Werte: Chips mit ×, Eingabe dahinter, Vorschläge darunter.
            const values = splitValues(node.value);
            return `<div class="asg-chips ${canEdit ? '' : 'disabled'}" data-chips>
                ${values.map(chipHtml).join('')}
                <input type="text" class="asg-chip-input" placeholder="${esc(f.label)} tippen zum Filtern …" ${SuggestFields.has(node.field) ? 'data-suggest' : ''} ${dis} autocomplete="off" />
                <input type="hidden" class="asg-in" data-k="value" value="${esc(values.join(', '))}" />
            </div>`;
        }
        const ph = f.placeholder ? f.placeholder + ' …' : '';
        return `<input type="text" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(ph)}" ${SuggestFields.has(node.field) ? 'data-suggest' : ''} ${dis} autocomplete="off" />`;
    }

    function splitValues(v) {
        const seen = new Set();
        return String(v ?? '').split(/[,;]/).map(x => x.trim()).filter(x => x && !seen.has(x.toLowerCase()) && seen.add(x.toLowerCase()));
    }
    function chipHtml(v) { return `<span class="tag" data-chip="${esc(v)}">${esc(v)}${canEdit ? `<button type="button" data-chip-remove aria-label="${esc(v)} entfernen">×</button>` : ''}</span>`; }
    // Werte eines Chip-Felds setzen und wie eine normale Eingabe melden.
    function setChips(box, values) {
        const hidden = box.querySelector('input.asg-in');
        hidden.value = values.join(', ');
        box.querySelectorAll('[data-chip]').forEach(c => c.remove());
        box.querySelector('.asg-chip-input').insertAdjacentHTML('beforebegin', values.map(chipHtml).join(''));
        hidden.dispatchEvent(new Event('change', { bubbles: true }));
    }
    function addChip(input, v) {
        const box = input.closest('[data-chips]');
        const values = splitValues(box.querySelector('input.asg-in').value);
        for (const x of splitValues(v)) if (!values.some(y => y.toLowerCase() === x.toLowerCase())) values.push(x);
        input.value = '';
        setChips(box, values);
        input.focus();
    }

    function renderCondition(node) {
        const dis = canEdit ? '' : 'disabled';
        const opOptions = opsFor(node).map(o => `<option value="${esc(o.key)}" ${o.key === node.cmp ? 'selected' : ''}>${esc(o.label)}</option>`).join('');
        return `<div class="asg-cond" data-node="${node._id}">
            ${canEdit ? `<span class="asg-grip" data-grip title="Ziehen zum Verschieben">${ico(Icons.grip)}</span>` : ''}
            <select class="select asg-in" data-k="field" ${dis}>${fieldOptions.replace(`value="${esc(node.field)}"`, m => m + ' selected')}</select>
            ${node.field === 'custom' ? (customFields.length
                ? `<select class="select asg-in" data-k="key" ${dis}>${customOf(node) ? '' : '<option value="" selected>Feld wählen</option>'}${customFields.map(c => `<option value="${esc(c.id)}" ${c.id === node.key ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select>`
                : '<span class="asg-in asg-novalue muted fine">Noch keine eigenen Felder angelegt (Einstellungen).</span>') : ''}
            <select class="select asg-in" data-k="cmp" ${dis}>${opOptions}</select>
            ${valueInput(node)}
            ${canEdit ? `<button type="button" class="icon-button danger" data-del data-tip="Bedingung löschen">${ico(Icons.trash)}</button>` : ''}
        </div>`;
    }

    function renderGroup(node, depth) {
        const isRoot = node === root;
        const items = node.items.map(c => c.items ? renderGroup(c, depth + 1) : renderCondition(c)).join('');
        return `<div class="asg-group ${node.op === 'or' ? 'or' : 'and'}" data-node="${node._id}" data-depth="${depth}">
            <div class="asg-group-head">
                ${canEdit && !isRoot ? `<span class="asg-grip" data-grip title="Gruppe ziehen zum Verschieben">${ico(Icons.grip)}</span>` : ''}
                <div class="asg-andor" role="group" aria-label="Verknüpfung">
                    <button type="button" class="${node.op === 'and' ? 'on' : ''}" data-op="and" ${canEdit ? '' : 'disabled'}>UND</button>
                    <button type="button" class="${node.op === 'or' ? 'on' : ''}" data-op="or" ${canEdit ? '' : 'disabled'}>ODER</button>
                </div>
                <span class="muted fine">${node.op === 'or' ? 'mindestens eine Bedingung muss zutreffen' : 'alle Bedingungen müssen zutreffen'}</span>
                ${canEdit && !isRoot ? `<button type="button" class="icon-button asg-group-del" data-del data-tip="Gruppe löschen">${ico(Icons.close)}</button>` : ''}
            </div>
            <div class="asg-items" data-items="${node._id}">
                ${items || `<p class="muted fine asg-empty">Noch keine Bedingungen. Über „Neue Bedingung“ hinzufügen${canEdit ? ' oder etwas hierher ziehen' : ''}.</p>`}
            </div>
            ${canEdit ? `<div class="asg-group-foot">
                <button type="button" class="button small asg-add" data-add="cond">${ico(Icons.plus)} Neue Bedingung</button>
                <button type="button" class="button small secondary" data-add="group">${ico(Icons.plus)} Neue Gruppe</button>
            </div>` : ''}
        </div>`;
    }

    function renderFilter() {
        filterBox.innerHTML = renderGroup(root, 0);
        enhance();
    }

    // --- Auswahlfelder der Bedingungen zum Tippen und Suchen (Feld, Vergleich, eigenes Feld, Auswahlwerte) ---
    // Die eigentliche <select> bleibt (versteckt) im Baum, damit Auswertung und Speichern unverändert bleiben.
    function enhance() {
        filterBox.querySelectorAll('select.asg-in:not([data-combo])').forEach(sel => {
            window.bastionCombo(sel, {
                skip: o => o.value === '' && o.text.startsWith('('),
                // Gleicher Wert: weiter zum nächsten Eingabefeld der Bedingung.
                onSame: input => {
                    const row = input.closest('.asg-cond');
                    const all = row ? [...row.querySelectorAll('.asg-combo-input, input.asg-in')] : [];
                    all[all.indexOf(input) + 1]?.focus();
                },
            });
        });
    }
    // Fokus auf ein Feld einer Bedingung; bei Auswahlfeldern auf das Suchfeld.
    function focusK(node, k) {
        const el = filterBox.querySelector(`[data-node="${node._id}"] [data-k="${k}"]`);
        (el?.closest('.asg-combo')?.querySelector('.asg-combo-input') || el?.closest('[data-chips]')?.querySelector('.asg-chip-input') || el)?.focus();
    }
    renderFilter();

    filterBox.addEventListener('click', e => {
        if (!canEdit) return;
        const el = e.target.closest('[data-node]');
        if (!el) return;
        const id = +el.dataset.node;
        const hit = find(id);
        if (!hit) return;
        const opBtn = e.target.closest('[data-op]');
        if (opBtn) { hit.node.op = opBtn.dataset.op; renderFilter(); changed(); return; }
        const add = e.target.closest('[data-add]');
        if (add) {
            const node = add.dataset.add === 'group' ? newGroup() : newCondition();
            hit.node.items.push(node);
            renderFilter();
            changed(false);
            if (!node.items) focusK(node, 'field');
            return;
        }
        if (e.target.closest('[data-del]') && hit.parent) {
            hit.parent.items.splice(hit.parent.items.indexOf(hit.node), 1);
            renderFilter();
            changed();
        }
    });
    function onEdit(e) {
        const input = e.target.closest('.asg-in');
        if (!input) return;
        const el = input.closest('[data-node]');
        const hit = find(+el.dataset.node);
        if (!hit) return;
        const node = hit.node;
        const k = input.dataset.k;
        node[k] = input.value;
        if (k === 'field' || k === 'key') {
            // Neues Feld: ersten passenden Vergleich wählen, Wert leeren.
            if (k === 'field') node.key = node.field === 'custom' ? customFields[0]?.id : undefined;
            node.cmp = opsFor(node)[0]?.key || 'eq';
            node.value = kindOf(node) === 'bool' ? 'true' : '';
            node.version = fields[node.field]?.kind === 'version' ? '' : undefined;
            el.outerHTML = renderCondition(node);
            enhance();
            focusK(node, k === 'field' && node.field === 'custom' ? 'key' : 'cmp');
        } else if (k === 'cmp') {
            if (fields[node.field]?.kind === 'version' && node.version === undefined) node.version = '';
            // Wechsel zwischen „ist gleich“ (Auswahl) und „ist eines von“ (Text) bei Auswahlfeldern: Wert passt nicht mehr.
            if (kindOf(node) === 'choice' && input.dataset.k === 'cmp') node.value = '';
            el.outerHTML = renderCondition(node);
            enhance();
            focusK(node, 'value');
        }
        changed();
    }
    filterBox.addEventListener('change', onEdit);
    filterBox.addEventListener('input', e => { if (e.target.matches('input.asg-in')) onEdit(e); });

    // --- Vorschläge beim Tippen: passende Werte aus den Geräten (Software, Dienste, Rollen, Betriebssysteme …) ---
    const sg = document.createElement('div');
    sg.className = 'asg-suggest';
    sg.hidden = true;
    sg.setAttribute('role', 'listbox');
    document.body.append(sg);
    let sgInput = null, sgItems = [], sgActive = -1, sgRun = 0, sgTimer = 0;
    function sgPlace() {
        if (!sgInput) return;
        const r = (sgInput.closest('[data-chips]') || sgInput).getBoundingClientRect();
        sg.style.left = (r.left + window.scrollX) + 'px';
        sg.style.top = (r.bottom + window.scrollY + 4) + 'px';
        sg.style.minWidth = r.width + 'px';
    }
    function sgClose() { sg.hidden = true; sgInput = null; sgItems = []; sgActive = -1; }
    function sgDraw() {
        if (!sgInput || !sgItems.length) { sg.hidden = true; return; }
        const q = sgQuery(sgInput).toLowerCase();
        sg.innerHTML = sgItems.map((v, n) => {
            const i = q ? v.toLowerCase().indexOf(q) : -1;
            const text = i < 0 ? esc(v) : esc(v.slice(0, i)) + '<mark>' + esc(v.slice(i, i + q.length)) + '</mark>' + esc(v.slice(i + q.length));
            return `<button type="button" class="${n === sgActive ? 'active' : ''}" data-n="${n}" role="option">${text}</button>`;
        }).join('');
        sgPlace();
        sg.hidden = false;
    }
    // Bei „ist eines von“ zählt nur der Teil nach dem letzten Komma.
    function sgMulti(input) {
        if (input.closest('[data-chips]')) return false;
        const node = find(+input.closest('[data-node]').dataset.node)?.node;
        return !!(node && opsFor(node).find(o => o.key === node.cmp)?.multi);
    }
    function sgQuery(input) { const v = input.value; return sgMulti(input) ? v.slice(v.lastIndexOf(',') + 1).trim() : v.trim(); }
    async function sgLoad(input) {
        const node = find(+input.closest('[data-node]').dataset.node)?.node;
        if (!node) return;
        const mine = ++sgRun;
        const params = new URLSearchParams({ handler: 'Suggest', field: node.field, q: input.value });
        if (node.key) params.set('key', node.key);
        const res = await fetch(location.pathname + '?' + params, { headers: { Accept: 'application/json' } }).catch(() => null);
        const list = res && res.ok ? await res.json() : [];
        if (mine !== sgRun || sgInput !== input) return;
        const q = sgQuery(input).toLowerCase();
        const chosen = new Set(splitValues(input.closest('[data-chips]')?.querySelector('input.asg-in').value).map(x => x.toLowerCase()));
        sgItems = list.filter(v => v.toLowerCase() !== q && !chosen.has(v.toLowerCase())).slice(0, 50);
        sgActive = -1;
        sgDraw();
    }
    function sgPick(n) {
        const input = sgInput, v = sgItems[n];
        if (!input || v == null) return;
        if (input.closest('[data-chips]')) {
            sgClose();
            addChip(input, v);
            sgInput = input;
            sgLoad(input);
            return;
        }
        if (sgMulti(input)) {
            const parts = input.value.split(',').map(x => x.trim()).filter(Boolean);
            if (!input.value.trim().endsWith(',')) parts.pop();
            parts.push(v);
            input.value = parts.join(', ');
        } else input.value = v;
        input.dispatchEvent(new Event('input', { bubbles: true }));
        sgClose();
        input.focus();
    }
    filterBox.addEventListener('focusin', e => {
        const input = e.target.closest('input[data-suggest]');
        if (!input || !canEdit) return;
        sgInput = input;
        sgLoad(input);
    });
    filterBox.addEventListener('input', e => {
        const input = e.target.closest('input[data-suggest]');
        if (!input) return;
        sgInput = input;
        clearTimeout(sgTimer);
        sgTimer = setTimeout(() => sgLoad(input), 120);
    });
    filterBox.addEventListener('focusout', e => { if (e.target === sgInput) setTimeout(() => { if (document.activeElement !== sgInput) sgClose(); }, 150); });
    filterBox.addEventListener('keydown', e => {
        if (!sgInput || e.target !== sgInput || sg.hidden) return;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            sgActive = (sgActive + (e.key === 'ArrowDown' ? 1 : -1) + sgItems.length + 1) % (sgItems.length + 1);
            if (sgActive === sgItems.length) sgActive = -1;
            sgDraw();
            sg.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
        } else if (e.key === 'Enter' && sgActive >= 0) { e.preventDefault(); sgPick(sgActive); }
        else if (e.key === 'Escape') sgClose();
    });
    sg.addEventListener('mousedown', e => { e.preventDefault(); const b = e.target.closest('[data-n]'); if (b) sgPick(+b.dataset.n); });
    window.addEventListener('resize', sgPlace);
    window.addEventListener('scroll', sgPlace, true);

    // --- Chip-Felder („ist eines von“): Enter oder Komma übernimmt, Rücktaste entfernt den letzten Wert ---
    filterBox.addEventListener('keydown', e => {
        const input = e.target.closest('.asg-chip-input');
        if (!input) return;
        if ((e.key === 'Enter' || e.key === ',' || e.key === ';') && input.value.trim()) {
            e.preventDefault();
            sgClose();
            addChip(input, input.value);
            sgInput = input;
            sgLoad(input);
        } else if (e.key === 'Enter') e.preventDefault();
        else if (e.key === 'Backspace' && input.value === '') {
            const box = input.closest('[data-chips]');
            const values = splitValues(box.querySelector('input.asg-in').value);
            if (values.length) { values.pop(); setChips(box, values); sgLoad(input); }
        }
    });
    filterBox.addEventListener('click', e => {
        const rm = e.target.closest('[data-chip-remove]');
        const box = e.target.closest('[data-chips]');
        if (!box || !canEdit) return;
        if (rm) {
            const v = rm.closest('[data-chip]').dataset.chip;
            setChips(box, splitValues(box.querySelector('input.asg-in').value).filter(x => x !== v));
        }
        box.querySelector('.asg-chip-input').focus();
    });
    // Beim Verlassen: angefangenen Text als Wert übernehmen.
    filterBox.addEventListener('focusout', e => {
        const input = e.target.closest?.('.asg-chip-input');
        if (input && input.value.trim()) setTimeout(() => { if (document.activeElement !== input && input.isConnected && input.value.trim()) addChip(input, input.value), input.blur(); }, 160);
    });

    // --- Drag & Drop: Bedingungen und Gruppen verschieben, auch in andere Gruppen ---
    let drag = null;
    const marker = document.createElement('div');
    marker.className = 'asg-drop-marker';
    filterBox.addEventListener('mousedown', e => {
        const grip = e.target.closest('[data-grip]');
        if (!grip) return;
        const el = grip.closest('[data-node]');
        el.draggable = true;
    });
    filterBox.addEventListener('dragstart', e => {
        const el = e.target.closest?.('[data-node]');
        if (!el || !el.draggable) { e.preventDefault(); return; }
        drag = { id: +el.dataset.node, el };
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', 'asg-' + drag.id);
        requestAnimationFrame(() => el.classList.add('dragging'));
    });
    function dropTarget(e) {
        // Innerste Gruppe unter dem Mauszeiger (auch über Kopf oder Fußleiste einer Gruppe);
        // nie die gezogene Gruppe selbst oder eine ihrer Untergruppen.
        let g = e.target.closest?.('.asg-group');
        while (g && drag && drag.el.contains(g)) g = g.parentElement.closest('.asg-group');
        if (!g || !filterBox.contains(g)) return null;
        const items = g.querySelector(':scope > [data-items]');
        const children = [...items.children].filter(c => c.dataset.node && c !== drag.el);
        let index = children.length;
        for (let i = 0; i < children.length; i++) {
            const r = children[i].getBoundingClientRect();
            if (e.clientY < r.top + r.height / 2) { index = i; break; }
        }
        return { items, index, before: children[index] || null };
    }
    filterBox.addEventListener('dragover', e => {
        if (!drag) return;
        const t = dropTarget(e);
        if (!t) { marker.remove(); return; }
        e.preventDefault();
        e.dataTransfer.dropEffect = 'move';
        if (t.before) t.items.insertBefore(marker, t.before); else t.items.append(marker);
        filterBox.querySelectorAll('.asg-group.drop').forEach(g => g.classList.remove('drop'));
        t.items.parentElement.classList.add('drop');
    });
    filterBox.addEventListener('drop', e => {
        if (!drag) return;
        e.preventDefault();
        const t = dropTarget(e);
        const id = drag.id;
        end();
        if (!t) return;
        const target = find(+t.items.dataset.items)?.node;
        const hit = find(id);
        if (!target || !hit || !hit.parent || contains(hit.node, target._id)) return;
        // Zielposition ohne den gezogenen Knoten zählen (so wie in dropTarget).
        const siblings = target.items.filter(n => n !== hit.node);
        const beforeNode = siblings[t.index] || null;
        hit.parent.items.splice(hit.parent.items.indexOf(hit.node), 1);
        const at = beforeNode ? target.items.indexOf(beforeNode) : target.items.length;
        target.items.splice(at, 0, hit.node);
        renderFilter();
        changed();
    });
    function end() {
        marker.remove();
        filterBox.querySelectorAll('.dragging, .asg-group.drop').forEach(x => x.classList.remove('dragging', 'drop'));
        filterBox.querySelectorAll('[draggable="true"]').forEach(x => x.draggable = false);
        drag = null;
    }
    filterBox.addEventListener('dragend', end);
    document.addEventListener('mouseup', () => { if (!drag) filterBox.querySelectorAll('[draggable="true"]').forEach(x => x.draggable = false); });

    // --- Vorschau ---
    const pv = document.querySelector('[data-asg-preview]');
    const pvCount = pv.querySelector('[data-asg-pv-count]');
    const pvList = pv.querySelector('[data-asg-pv-list]');
    const pvFoot = pv.querySelector('[data-asg-pv-foot]');
    const pvQ = pv.querySelector('[data-asg-pv-q]');
    const pvErr = pv.querySelector('[data-asg-pv-error]');
    const PerPage = 50;
    let hits = [], page = 0, timer = 0, run = 0;

    function payload() {
        return {
            name: nameIn.value, priority: parseInt(prioIn.value, 10) || 0, type: typeSel.value, active: activeIn.checked,
            allCustomers: allCust.checked, customerIds: [...state.customerIds], siteIds: allSites.checked ? [] : [...state.siteIds],
            filter: strip(root),
        };
    }
    function schedulePreview() { clearTimeout(timer); pvCount.textContent = 'wird berechnet …'; timer = setTimeout(preview, 250); }
    async function preview() {
        clearTimeout(timer);
        const mine = ++run;
        pvCount.textContent = 'wird berechnet …';
        const r = await post('Preview', payload(), true).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        if (mine !== run) return;
        pvErr.hidden = r.ok;
        if (!r.ok) { pvErr.textContent = r.message; pvCount.textContent = '–'; return; }
        hits = r.devices;
        pvCount.textContent = `${r.matched} von ${r.total} Geräten getroffen`;
        page = 0;
        drawPreview();
    }
    function drawPreview() {
        const t = pvQ.value.trim().toLowerCase();
        const shown = t ? hits.filter(d => [d.name, d.customer, d.site].some(x => (x || '').toLowerCase().includes(t))) : hits;
        const pages = Math.max(1, Math.ceil(shown.length / PerPage));
        page = Math.min(page, pages - 1);
        const slice = shown.slice(page * PerPage, page * PerPage + PerPage);
        pvList.innerHTML = slice.length
            ? slice.map(d => `<li><span class="asg-dev-ico">${ico(Icons.device)}</span><a href="${esc(d.href)}">${esc(d.name)}</a>
                <span class="muted">${d.customer ? esc([d.customer, d.site].filter(Boolean).join(' · ')) : 'nicht zugeordnet'}</span>
                ${d.class ? `<span class="badge">${esc(d.class)}</span>` : ''}</li>`).join('')
            : `<li class="muted">${hits.length ? 'Kein Treffer passt zur Suche.' : 'Kein Gerät trifft auf diese Regel zu. Prüfe Filter, Kunden- oder Standortwahl.'}</li>`;
        pvFoot.innerHTML = shown.length > PerPage
            ? `<span class="muted">${page * PerPage + 1}–${Math.min(shown.length, (page + 1) * PerPage)} von ${shown.length}</span>
               <span class="pager"><button type="button" class="icon-button" data-pg="-1" ${page === 0 ? 'disabled' : ''} aria-label="Zurück">‹</button>
               <span class="pager-num">${page + 1} / ${pages}</span>
               <button type="button" class="icon-button" data-pg="1" ${page >= pages - 1 ? 'disabled' : ''} aria-label="Weiter">›</button></span>`
            : shown.length ? `<span class="muted">${shown.length} ${shown.length === 1 ? 'Gerät' : 'Geräte'}</span>` : '';
    }
    pvFoot.addEventListener('click', e => { const b = e.target.closest('[data-pg]'); if (b) { page += +b.dataset.pg; drawPreview(); } });
    pvQ.addEventListener('input', () => { page = 0; drawPreview(); });
    pv.querySelector('[data-asg-pv-run]')?.addEventListener('click', () => { pvCount.textContent = 'wird berechnet …'; preview(); });
    preview();

    // --- Speichern ---
    /** Verwendung und betroffene Geräte zeigen den gespeicherten Stand, also nach dem Speichern neu holen. */
    async function refreshTop() {
        try {
            const r = await fetch(location.pathname, { cache: 'no-store' });
            const top = r.ok && !r.redirected && new DOMParser().parseFromString(await r.text(), 'text/html').querySelector('[data-asg-top]');
            if (top) { $('[data-asg-top]').replaceWith(top); renderUsedBy(); }
        } catch { /* bleibt bis zum nächsten Laden */ }
    }
    const save = document.querySelector('[data-asg-save]');
    save?.addEventListener('click', async () => {
        save.disabled = true;
        const r = await post('Save', payload(), true).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        save.disabled = false;
        if (r.ok) {
            dirty = false;
            draft.saved(payload());
            toast(r.message, 'ok');
            $('[data-asg-crumb]').textContent = nameIn.value.trim();
            document.title = nameIn.value.trim() + ' · Zuweisungen';
            refreshTop();
        } else toast(r.message, 'error');
    });
    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && e.key === 's' && save) { e.preventDefault(); save.click(); }
    });
    if (canEdit) {
        draft = window.bastionDraft({ key: DraftKey, base: draftBase, isDirty: () => dirty, read: payload, before: editor, apply(d) { restoreDraft(d); } });
        if (restored) changed(false); else draft.offer();
        $('[data-asg-copy]').addEventListener('click', async () => {
            if (dirty && !await bastionConfirm('Kopiert wird der gespeicherte Stand. Was du hier noch nicht gespeichert hast, bleibt als Entwurf bei dieser Regel.', { title: 'Ohne deine Änderungen duplizieren?', ok: 'Duplizieren' })) return;
            const r = await post('Duplicate', { id: rule.id }, false, '/assignments').catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
            if (r.ok) location.href = '/assignments/' + r.extra.id; else toast(r.message, 'error');
        });
        $('[data-asg-remove]').addEventListener('click', async () => {
            if (!await remove(rule.id, $('[data-asg-crumb]').textContent)) return;
            dirty = false;
            draft.saved();
            location.replace('/assignments');
        });
    }
})();
