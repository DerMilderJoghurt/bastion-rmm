// Einstellungen, Eigene Felder (neu ab 0.70.2): Tabelle mit Ziehen auch in andere Kategorien, Fenster mit Zielreglern, Auswahleinträgen und Skripten.
(() => {
    'use strict';
    const read = s => JSON.parse(document.querySelector(s).textContent);
    let data = read('[data-cfa-data]');
    bastionFresh.data('[data-cfa-data]', d => { data = d; draw(); });
    const { types, colors } = read('[data-cfa-static]');
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Icons = { grip: 'M9 6h.01M9 12h.01M9 18h.01M15 6h.01M15 12h.01M15 18h.01', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', trash: 'M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13M10 11v5M14 11v5', close: 'M6 6l12 12M18 6L6 18' };
    const iconButton = (d, title, click, cls = '') => { const b = el('button', 'icon-button ' + cls, svg(d)); b.type = 'button'; b.dataset.tip = title; b.setAttribute('aria-label', title); b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const toast = (text, kind) => text && window.bastionToast(text, kind);
    const NoCategory = 'Ohne Kategorie';

    async function post(handler, body) {
        const json = !(body instanceof URLSearchParams), headers = { RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value };
        if (json) headers['Content-Type'] = 'application/json';
        try {
            const r = await fetch('/settings/fields?handler=' + handler, { method: 'POST', body: json ? JSON.stringify(body) : body, headers });
            if (!r.ok || r.redirected) return { error: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
            return await r.json();
        } catch { return { error: 'Der Server ist nicht erreichbar.' }; }
    }
    async function send(handler, body) {
        const answer = await post(handler, body);
        if (answer.error) toast(answer.error, 'error'); else if (answer.data) { data = answer.data; toast(answer.message, 'ok'); }
        draw();
        return !answer.error;
    }

    // ---- Tabellen ----
    const fieldTable = document.querySelector('[data-cfa-fields] table'), catTable = document.querySelector('[data-cfa-categories] table');
    const fieldBody = fieldTable.tBodies[0], catBody = catTable.tBodies[0];
    const nameOf = id => data.categories.find(c => c.id === id)?.name ?? NoCategory;
    const bulk = (table, one, many, handler, text) => window.bastionBulk(table, {
        one, many, text, need: 'customfields.manage.delete', done: () => draw(),
        async remove(x) { const a = await post(handler, new URLSearchParams({ id: x.id })); if (a.data) data = a.data; return { ok: !a.error, message: a.error || a.message }; },
    });
    const fieldBulk = bulk(fieldTable, 'Feld', 'Felder', 'Delete', list => { const n = list.reduce((sum, f) => sum + f.values, 0); return n ? `${n === 1 ? 'Der eine Wert geht' : `Alle ${n.toLocaleString(bastionLang.numbers)} Werte gehen`} samt Verlauf verloren.` : ''; });
    const catBulk = bulk(catTable, 'Kategorie', 'Kategorien', 'DeleteCategory', `Die Felder darin bleiben erhalten und stehen dann unter „${NoCategory}“.`);
    const fieldFilter = window.bastionFilter.attach(fieldTable, { items: () => data.fields, row: f => fieldRow(f), change: () => draw() });
    const catFilter = window.bastionFilter.attach(catTable, { items: () => data.categories, row: c => catRow(c), change: () => draw() });
    const mayEdit = window.bastionMay('customfields.manage.edit'), dropper = b => window.bastionNeed('customfields.manage.delete', b);
    const gripCell = label => { const g = el('button', 'asg-grip dc-grip', svg(Icons.grip)); g.type = 'button'; g.hidden = !mayEdit; g.setAttribute('aria-label', `${label} verschieben, auch mit den Pfeiltasten`); return el('td', 'dc-grip-cell', g); };
    const open = (tr, run) => { if (!mayEdit) return tr; tr.classList.add('row-link'); tr.addEventListener('click', e => { if (!e.target.closest('button, a')) run(); }); return tr; };

    function fieldRow(f) {
        const name = el('td', 'host', el('span', 'inf-title', f.name), f.required && el('span', 'badge', 'Pflicht'), f.inheritTo.length > 0 && Object.assign(el('span', 'badge', 'Vererbt'), { title: 'An ' + f.inheritText }), f.scripts && el('span', 'badge info', 'Skript'), el('div', 'muted fine mono', f.techName));
        name.dataset.filter = f.name;
        const type = el('td', null, types[f.type]); type.dataset.filter = types[f.type];
        if (f.type === 'list') type.append(el('div', 'cf-chips', ...f.options.slice(0, 5).map(o => window.bastionField.chip(o.name, o.color)), f.options.length > 5 && el('span', 'muted fine', `+${f.options.length - 5}`)));
        const target = el('td', null, f.targetText, f.only.length > 0 && el('div', 'muted fine', 'Nur bei ' + f.only.slice(0, 2).map(e => e.name).join(', ') + (f.only.length > 2 ? ` und ${f.only.length - 2} weiteren` : ''))); target.dataset.filter = f.targetText.split(', ').join('\n');
        const standard = el('td', null, f.defaultText ? window.bastionField.view(f, f.defaultValue, f.defaultText) : el('span', 'muted', '–')); standard.dataset.filter = f.defaultText;
        const usage = el('button', 'link-button', f.values.toLocaleString(bastionLang.numbers)); usage.type = 'button'; usage.dataset.tip = 'Zeigt, wo ein Wert steht'; usage.dataset.menu = 'Verwendung anzeigen'; usage.addEventListener('click', () => showUsage(f.id));
        const tr = el('tr', null, fieldBulk.cell(f.id, f.name, f), gripCell(f.name), name, el('td', null, nameOf(f.categoryId)), type, target, standard, el('td', 'num', f.values ? usage : el('span', 'muted', '0')), el('td', 'num', f.rules ? String(f.rules) : '–'),
            el('td', 'live-actions', mayEdit && iconButton(Icons.edit, 'Bearbeiten', () => edit(f)), dropper(iconButton(Icons.trash, 'Löschen', () => remove(f), 'danger'))));
        tr.dataset.id = f.id;
        return open(tr, () => edit(f));
    }
    function catRow(c) {
        const tr = el('tr', null, catBulk.cell(c.id, c.name, c), gripCell(c.name), el('td', 'host', el('span', 'inf-title', c.name)), el('td', 'num', String(data.fields.filter(f => f.categoryId === c.id).length)),
            el('td', 'live-actions', mayEdit && iconButton(Icons.edit, 'Umbenennen', () => category(c)), dropper(iconButton(Icons.trash, 'Löschen', async () => {
                if (await window.bastionConfirm(`Kategorie „${c.name}“ löschen? Ihre Felder bleiben erhalten und stehen dann unter „${NoCategory}“.`)) send('DeleteCategory', new URLSearchParams({ id: c.id }));
            }, 'danger'))));
        tr.dataset.id = c.id; tr.dataset.share = 'fields:' + c.id;
        return open(tr, () => category(c));
    }
    function wide(text, columns, cls) { const td = el('td', cls === 'cf-group' ? '' : cls, text); td.colSpan = columns; return el('tr', cls === 'cf-group' ? cls : '', td); }
    function draw() {
        const fields = fieldFilter.apply(data.fields), cats = catFilter.apply(data.categories);
        const locked = fields.length !== data.fields.length, rows = [];
        if (locked || !data.categories.length) rows.push(...fields.map(fieldRow));
        else for (const c of [...data.categories, { id: null, name: NoCategory }]) {
            const own = fields.filter(f => f.categoryId === c.id);
            // Auch leere Kategorien stehen da, damit sich ein Feld hineinziehen lässt.
            const head = wide(c.name, 10, 'cf-group'); head.dataset.category = c.id ?? '';
            if (!own.length) head.firstChild.append(el('span', 'muted fine', ' · noch leer, Feld hierher ziehen'));
            rows.push(head, ...own.map(fieldRow));
        }
        if (!data.fields.length) rows.splice(0, rows.length, wide('Noch keine eigenen Felder angelegt.', 10, 'empty-row')); else if (!fields.length) rows.push(wide('Nichts passt zum Filter.', 10, 'empty-row'));
        fieldBody.replaceChildren(...rows);
        catBody.replaceChildren(...cats.map(catRow));
        if (!cats.length) catBody.append(wide(data.categories.length ? 'Nichts passt zum Filter.' : 'Noch keine Kategorien.', 5, 'empty-row'));
        for (const [body, off] of [[fieldBody, locked], [catBody, cats.length !== data.categories.length]])
            for (const g of body.querySelectorAll('.dc-grip')) { g.disabled = off; g.dataset.tip = off ? 'Sortieren geht nur ohne Filter' : 'Ziehen oder Pfeiltasten'; }
    }

    // ---- Reihenfolge ----
    function store(body) {
        if (body === catBody) return send('Order', { categories: [...body.rows].map(tr => tr.dataset.id) });
        let category = null;
        const fields = [];
        for (const tr of body.rows) if (tr.dataset.category != null) category = tr.dataset.category || null; else fields.push({ id: tr.dataset.id, category });
        return send('Order', { fields });
    }
    for (const body of [fieldBody, catBody]) {
        /** Über der ersten Kategorie-Zeile gibt es keinen Platz für ein Feld. */
        const items = () => { const all = [...body.rows]; return all[0]?.dataset.category != null ? all.slice(1) : all; };
        body.addEventListener('pointerdown', e => {
            const grip = e.target.closest('.dc-grip');
            if (!grip || grip.disabled || e.button) return;
            grip.focus();
            window.bastionSortDrag({ start: e, item: grip.closest('tr'), items: items(), scroll: body.closest('.table-scroll'), done: moved => { if (moved) store(body); } });
        });
        let wait = 0;
        body.addEventListener('keydown', e => {
            const grip = e.target.closest('.dc-grip');
            if (!grip || grip.disabled || !['ArrowUp', 'ArrowDown'].includes(e.key)) return;
            e.preventDefault();
            const tr = grip.closest('tr'), all = items(), next = all[all.indexOf(tr) + (e.key === 'ArrowUp' ? -1 : 1)];
            if (!next) return;
            if (e.key === 'ArrowUp') next.before(tr); else next.after(tr);
            grip.focus(); tr.scrollIntoView({ block: 'nearest' });
            clearTimeout(wait);
            wait = setTimeout(async () => { await store(body); body.querySelector(`[data-id="${tr.dataset.id}"] .dc-grip`)?.focus(); }, 700);
        });
    }

    async function category(c) {
        const name = await window.bastionPrompt(c ? 'Neuer Name der Kategorie:' : 'Name der neuen Kategorie:', c?.name || '', { title: c ? 'Kategorie umbenennen' : 'Neue Kategorie', ok: 'Speichern', placeholder: 'z. B. Sicherung', maxLength: 100 });
        if (name?.trim()) send('Category', new URLSearchParams(c ? { id: c.id, name: name.trim() } : { name: name.trim() }));
    }
    async function remove(f) {
        if (await window.bastionConfirm(`„${f.name}“ löschen? ${f.values ? `${f.values === 1 ? 'Der eine Wert geht' : `Alle ${f.values.toLocaleString(bastionLang.numbers)} Werte gehen`} samt Verlauf verloren.` : 'Es sind keine Werte festgelegt.'}`)) send('Delete', new URLSearchParams({ id: f.id }));
    }
    document.querySelector('[data-cat-new]').addEventListener('click', () => category(null));

    // ---- Fenster „Feld bearbeiten“ ----
    const d = document.querySelector('[data-cf-dialog]'), form = d.querySelector('form'), $ = s => d.querySelector(s), F = form.elements;
    const type = F.type, targets = [...d.querySelectorAll('[name="targets"]')], optionBox = $('[data-cf-options]'), defaultBox = $('[data-cf-default]'), error = $('[data-cf-error]');
    let current = null, only = [], places = null, options = [], standard = null, manual = false;
    const comboSync = select => { if (select.dataset.combo) window.bastionCombo(select).sync(); };
    const fail = text => { error.hidden = !text; error.textContent = text || ''; if (text) error.scrollIntoView({ block: 'nearest' }); };

    /** Zeichnet den Standardwert neu, etwa nach einer Änderung an den Einträgen. */
    function drawDefault(value) {
        const names = options.filter(o => o.name.trim());
        standard = window.bastionField.input({ type: type.value, multiple: F.multiple.checked, options: names.map(o => ({ name: o.name.trim(), color: o.color })) }, value, { users: data.users || [], empty: true });
        defaultBox.replaceChildren(type.value === 'list' && !names.length ? el('span', 'muted fine', 'Erst Einträge anlegen.') : standard.el);
    }
    const inheritOn = $('[data-cf-inherit-on]'), heirs = [...d.querySelectorAll('[name="inheritTo"]')];
    const heirList = () => inheritOn.checked ? heirs.filter(h => h.checked && targets.some(t => t.checked && (t.value === 'customer' || t.value === 'site' && h.value !== 'site'))).map(h => h.value) : [];
    function setHeirs(list) { inheritOn.checked = list.length > 0; for (const h of heirs) h.checked = list.includes(h.value); }
    // Frisch eingeschaltet erben erst einmal alle.
    inheritOn.addEventListener('change', () => { if (inheritOn.checked && !heirs.some(h => h.checked)) for (const h of heirs) h.checked = true; });
    function sync() {
        for (const e of d.querySelectorAll('[data-cf-for]')) e.hidden = e.dataset.cfFor !== type.value;
        const secret = type.value === 'password', on = keys => targets.some(t => keys.includes(t.value) && t.checked);
        $('[data-cf-default-wrap]').hidden = secret; const above = on(['site', 'customer']);
        $('[data-cf-inherit]').hidden = !above; $('[data-cf-heirs]').hidden = !above || !inheritOn.checked;
        // Am Standort kommt nur etwas an, wenn das Feld beim Kunden steht.
        heirs[0].closest('label').hidden = !on(['customer']);
        const windows = on(['server', 'client']), unix = on(['mac', 'linux', 'netagent']);
        $('[data-cf-scripts]').hidden = !data.canScripts || secret || type.value === 'user' || !(windows || unix);
        $('[data-cf-script="windows"]').hidden = !windows; $('[data-cf-script="unix"]').hidden = !unix;
        $('[data-cf-script-state]').textContent = (windows && F.scriptWindows.value.trim()) || (unix && F.scriptUnix.value.trim()) ? 'An' : 'Aus';
        const devices = targets.filter(t => t.dataset.device);
        $('[data-cf-all]').textContent = devices.every(t => t.checked) ? 'Keine' : 'Alle';
    }
    // ---- „Nur bei“ ----
    async function drawOnly() {
        const box = $('[data-cf-only]');
        if (!places) {
            box.replaceChildren(el('span', 'muted fine', 'Lädt …'));
            const r = await fetch('/settings/fields?handler=Places', { headers: { Accept: 'application/json' } }).then(r => r.ok && !r.redirected ? r.json() : null).catch(() => null);
            if (!r) return box.replaceChildren(el('span', 'muted fine', 'Die Auswahl ließ sich nicht laden.'));
            places = r;
        }
        window.bastionAssignments.exceptions(box, { list: only, items: places, canEdit: true, notes: false, onChange: countReach, empty: 'Überall, wo das Ziel an ist.',
            words: { what: 'Worauf soll das Feld beschränkt sein?', remove: 'Entfernen', one: 'Auswahl', many: 'Auswahlen', off: 'Solange sie ausgeschaltet ist, gehört kein Gerät dazu' } });
    }
    let asked = 0, wait = 0;
    /** Zeigt, wer das Feld so bekäme. */
    function countReach() {
        clearTimeout(wait);
        const mine = ++asked;
        wait = setTimeout(async () => {
            const r = await post('Reach', body());
            if (mine === asked && d.open) $('[data-cf-reach]').textContent = r.text ? 'Steht damit bei: ' + r.text : '';
        }, 250);
    }
    for (const t of targets) t.addEventListener('change', countReach);
    function optionRow(o) {
        const grip = el('button', 'asg-grip dc-grip', svg(Icons.grip)), dot = el('button', 'dc-dot' + (o.color ? ' kc-' + o.color : ' none')), name = el('input');
        grip.type = dot.type = 'button'; grip.dataset.tip = 'Ziehen oder Pfeiltasten'; grip.setAttribute('aria-label', 'Eintrag verschieben'); dot.dataset.tip = 'Farbe'; dot.setAttribute('aria-label', 'Farbe wählen');
        name.value = o.name; name.maxLength = 100; name.placeholder = 'Eintrag'; name.autocomplete = 'off'; name.setAttribute('aria-label', 'Name des Eintrags');
        name.addEventListener('input', () => {
            // Ein als Standard gewählter Eintrag bleibt es auch unter neuem Namen.
            const chosen = standard?.get().split('\n') ?? [], at = chosen.indexOf(o.name.trim());
            o.name = name.value; if (at >= 0) chosen[at] = o.name.trim();
            drawDefault(chosen.join('\n'));
        });
        name.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); add(o); } });
        dot.addEventListener('click', () => palette(dot, o));
        const row = el('div', 'cf-option', grip, dot, name, iconButton(Icons.trash, 'Entfernen', async () => { if (o.name.trim() && !await window.bastionConfirm('Das gilt, sobald du speicherst.', { title: `„${o.name.trim()}“ entfernen?`, ok: 'Entfernen', danger: true })) return; options.splice(options.indexOf(o), 1); drawOptions(); }));
        grip.addEventListener('pointerdown', e => {
            if (e.button) return;
            grip.focus();
            window.bastionSortDrag({ start: e, item: row, items: [...optionBox.children], scroll: form, done: moved => { if (moved) { options = [...optionBox.children].map(r => r.option); drawDefault(standard.get()); } } });
        });
        grip.addEventListener('keydown', e => {
            const at = options.indexOf(o), to = at + ({ ArrowUp: -1, ArrowDown: 1 }[e.key] ?? 0);
            if (to === at || to < 0 || to >= options.length) return;
            e.preventDefault(); options.splice(at, 1); options.splice(to, 0, o); drawOptions(); optionBox.children[to].querySelector('.asg-grip').focus();
        });
        row.option = o;
        return row;
    }
    function drawOptions() { const v = standard?.get() ?? ''; optionBox.replaceChildren(...options.map(optionRow)); drawDefault(v); }
    function add(after) { const o = { name: '', color: '' }; options.splice(after ? options.indexOf(after) + 1 : options.length, 0, o); drawOptions(); optionBox.children[options.indexOf(o)].querySelector('input').focus(); }
    function palette(dot, o) {
        d.querySelector('.cf-palette')?.remove();
        const box = el('div', 'dc-colors cf-palette', ...[{ key: '', label: 'Ohne Farbe' }, ...colors].map(c => {
            const b = el('button', 'dc-dot' + (c.key ? ' kc-' + c.key : ' none')); b.type = 'button'; b.title = c.label; b.setAttribute('aria-label', c.label); b.setAttribute('aria-checked', String(c.key === (o.color || '')));
            b.addEventListener('click', () => { o.color = c.key; drawOptions(); });
            return b;
        }));
        dot.closest('.cf-option').after(box);
        box.querySelector('[aria-checked="true"]').focus();
    }
    $('[data-cf-option-add]').addEventListener('click', () => add());

    function edit(f) {
        current = f;
        form.reset(); fail('');
        $('[data-cf-title]').textContent = f ? `„${f.name}“ bearbeiten` : 'Neues Feld';
        F.categoryId.replaceChildren(new Option(NoCategory, ''), ...data.categories.map(c => new Option(c.name, c.id)));
        F.categoryId.value = f?.categoryId || '';
        for (const k of ['name', 'techName', 'mask', 'description', 'scriptWindows', 'scriptUnix']) F[k].value = f?.[k] || '';
        manual = !!f;
        type.value = f?.type || 'text'; type.disabled = !!f; type.title = f ? 'Der Typ lässt sich nach dem Anlegen nicht mehr ändern' : '';
        F.multiple.checked = !!f?.multiple; F.required.checked = !!f?.required; setHeirs(f?.inheritTo ?? []);
        for (const t of targets) t.checked = f ? f.targets.includes(t.value) : !!t.dataset.device;
        options = (f?.options ?? []).map(o => ({ ...o, old: o.name }));
        standard = null; optionBox.replaceChildren(...options.map(optionRow)); drawDefault(f?.defaultValue || '');
        only = (f?.only ?? []).map(({ kind, id, tag }) => ({ kind, id, tag })); $('[data-cf-reach]').textContent = ''; places = null; drawOnly();
        $('[data-cf-scripts]').open = !!f?.scripts;
        for (const r of d.querySelectorAll('.cf-test-result')) r.hidden = true;
        comboSync(type); comboSync(F.categoryId); sync();
        d.dataset.clean = JSON.stringify(values());
        d.showModal(); countReach();
        if ($('[data-cf-scripts]').open) loadDevices();
        F.name.focus();
    }
    d.bastionState = {
        dirty: () => JSON.stringify(values()) !== d.dataset.clean,
        read: () => ({ ...values(), id: current?.id || null }),
        apply: v => {
            for (const [k, x] of Object.entries(v)) if (['name', 'techName', 'mask', 'description', 'scriptWindows', 'scriptUnix', 'categoryId', 'type'].includes(k) && F[k]) F[k].value = x;
            F.multiple.checked = v.multiple; F.required.checked = v.required; setHeirs(v.inheritTo ?? []);
            for (const t of targets) t.checked = v.targets.includes(t.value);
            only = JSON.parse(v.only || '[]'); drawOnly(); countReach();
            options = JSON.parse(v.options); manual = true;
            optionBox.replaceChildren(...options.map(optionRow)); drawDefault(v.defaultValue); comboSync(type); comboSync(F.categoryId); sync();
        },
    };
    function values() {
        return { name: F.name.value, techName: F.techName.value, categoryId: F.categoryId.value, type: type.value, targets: targets.filter(t => t.checked).map(t => t.value), mask: F.mask.value, description: F.description.value,
            multiple: F.multiple.checked, required: F.required.checked, inheritTo: heirList(), options: JSON.stringify(options), only: JSON.stringify(only), defaultValue: standard?.get() ?? '', scriptWindows: F.scriptWindows.value, scriptUnix: F.scriptUnix.value };
    }
    function body(extra = {}) {
        const p = new URLSearchParams();
        for (const [k, v] of Object.entries({ ...values(), ...(current ? { id: current.id } : {}), ...extra })) for (const x of [v].flat()) p.append(k, x);
        return p;
    }
    type.addEventListener('change', () => { if (type.value === 'list' && !options.length) options = [{ name: '', color: '' }]; optionBox.replaceChildren(...options.map(optionRow)); drawDefault(''); sync(); });
    F.multiple.addEventListener('change', () => drawDefault(F.multiple.checked ? standard.get() : standard.get().split('\n')[0]));
    form.addEventListener('change', sync);
    form.addEventListener('input', () => fail(''));
    for (const t of [F.scriptWindows, F.scriptUnix]) t.addEventListener('input', sync);
    $('[data-cf-all]').addEventListener('click', () => { const devices = targets.filter(t => t.dataset.device), on = !devices.every(t => t.checked); for (const t of devices) t.checked = on; sync(); countReach(); });
    // Technischen Namen aus dem Anzeigenamen vorschlagen, solange er nicht von Hand geändert wurde.
    F.techName.addEventListener('input', () => { manual = F.techName.value !== ''; });
    F.name.addEventListener('input', () => {
        if (manual) return;
        const map = { ä: 'ae', ö: 'oe', ü: 'ue', Ä: 'Ae', Ö: 'Oe', Ü: 'Ue', ß: 'ss' };
        F.techName.value = F.name.value.replace(/[äöüÄÖÜß]/g, c => map[c]).split(/[^A-Za-z0-9]+/).filter(Boolean).map(w => w[0].toUpperCase() + w.slice(1)).join('').replace(/^[^A-Za-z]+/, '').slice(0, 64);
    });
    for (const b of [$('[data-cf-cancel]'), $('[data-cf-close]')]) b.addEventListener('click', () => d.close());
    form.addEventListener('submit', async e => {
        e.preventDefault();
        if (!targets.some(t => t.checked)) return fail('Bitte mindestens ein Ziel einschalten.');
        if (inheritOn.checked && !$('[data-cf-inherit]').hidden && !heirList().length) return fail('Bitte wählen, wer erbt, oder „Vererben“ ausschalten.');
        const save = form.querySelector('[type="submit"]');
        save.disabled = true;
        let answer = await post('Save', body());
        if (answer.questions) {
            const yes = await window.bastionConfirm(answer.questions.join('\n\n'), { title: `„${F.name.value.trim()}“ speichern?`, ok: 'Trotzdem speichern' });
            answer = yes ? await post('Save', body({ confirmed: true })) : null;
        }
        save.disabled = false;
        if (!answer) return;
        if (answer.error) return fail(answer.error);
        data = answer.data; d.close(); draw(); toast(answer.message, 'ok');
    });

    // ---- Skripte testen ----
    let loaded = false;
    async function loadDevices() {
        if (loaded) return;
        loaded = true;
        for (const [key, windows] of [['windows', true], ['unix', false]]) {
            const select = $(`[data-cf-script="${key}"] select`);
            const r = await fetch(`/settings/fields?handler=TestDevices&windows=${windows}`, { headers: { Accept: 'application/json' } }).then(r => r.ok ? r.json() : null).catch(() => null);
            select.replaceChildren(new Option(r?.devices.length ? 'Testgerät wählen' : r ? `Kein Gerät online (Agent ab ${r.version})` : 'Geräte nicht geladen', ''), ...(r?.devices ?? []).map(x => new Option(x.customer ? `${x.name} · ${x.customer}` : x.name, x.id)));
            comboSync(select);
        }
    }
    $('[data-cf-scripts]').addEventListener('toggle', e => { if (e.target.open) loadDevices(); });
    for (const b of d.querySelectorAll('[data-cf-test]')) b.addEventListener('click', async () => {
        const box = b.closest('[data-cf-script]'), select = box.querySelector('select'), script = box.querySelector('textarea').value, out = box.querySelector('.cf-test-result');
        const show = (cls, ...kids) => { out.hidden = false; out.className = 'cf-test-result ' + cls; out.replaceChildren(...kids.filter(Boolean)); };
        if (!script.trim()) return show('bad', 'Bitte erst ein Skript eingeben.');
        if (!select.value) return show('bad', 'Bitte ein Testgerät wählen.');
        b.disabled = true; show('', 'Läuft auf dem Gerät …');
        const r = await post('TestScript', body({ device: select.value, script }));
        b.disabled = false;
        if (r.error) return show('bad', r.error);
        const output = r.output && el('pre', null, r.output.length > 2000 ? r.output.slice(0, 2000) + ' …' : r.output);
        show(r.ok ? 'ok' : 'bad', el('strong', null, r.ok ? (r.value ? `Neuer Wert: ${r.value}` : 'Keine Ausgabe, das Feld bliebe leer') : r.problem), el('span', 'muted', r.milliseconds < 950 ? ' in unter 1 s' : ` nach ${(r.milliseconds / 1000).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} s`), !r.ok && output);
    });
    document.querySelector('[data-cf-new]').addEventListener('click', () => edit(null));

    // ---- Verwendungen (ab 0.36.0): Klick auf die Zahl in „Werte“ ----
    const u = document.querySelector('[data-cf-usage-dialog]'), rowsEl = u.querySelector('[data-cf-usage-rows]'), q = u.querySelector('[data-cf-usage-q]');
    let usage = null, scope = '';
    const fmt = t => new Date(t).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    function drawUsage() {
        const term = q.value.trim().toLowerCase();
        const list = usage.rows.filter(r => (!scope || r.scope === scope) && (!term || [r.name, r.context, r.value].some(v => (v || '').toLowerCase().includes(term))));
        u.querySelectorAll('[data-cf-usage-tabs] a').forEach(a => {
            const n = a.dataset.scope ? usage.rows.filter(r => r.scope === a.dataset.scope).length : usage.rows.length;
            a.textContent = `${{ '': 'Alle', customer: 'Kunden', site: 'Standorte', device: 'Geräte' }[a.dataset.scope]} (${n})`;
            a.classList.toggle('active', a.dataset.scope === scope);
        });
        if (!list.length) return rowsEl.replaceChildren(wide('Keine Treffer.', 6, 'empty-row'));
        rowsEl.replaceChildren(...list.sort((a, b) => a.scope.localeCompare(b.scope) || a.name.localeCompare(b.name, bastionLang.numbers)).map(r => {
            const link = el('a', null, r.name), tr = el('tr', r.off ? 'cf-off' : '', el('td', null, el('span', 'badge cf-scope ' + r.scope, r.label)), el('td', 'host', link), el('td', 'muted', r.context || '–'), el('td', null, el('span', 'cf-text cf-lines', r.value), r.off && el('span', 'badge warn', r.off)), el('td', 'muted', r.scripted ? 'Skript' : r.by || '–'), el('td', 'muted', fmt(r.updated)));
            link.href = tr.dataset.href = r.href;
            return tr;
        }));
    }
    async function showUsage(id) {
        const r = await fetch(`/settings/fields?handler=Usage&id=${id}`, { headers: { Accept: 'application/json' } }).catch(() => null);
        if (!r?.ok) return toast('Die Verwendungen ließen sich nicht laden.', 'error');
        usage = await r.json(); scope = ''; q.value = '';
        u.querySelector('[data-cf-usage-title]').textContent = `„${usage.field}“: ${usage.total} ${usage.total === 1 ? 'Wert' : 'Werte'}`;
        const note = u.querySelector('[data-cf-usage-note]');
        note.hidden = !usage.hidden; note.textContent = usage.hidden ? `${usage.hidden} weitere ${usage.hidden === 1 ? 'liegt' : 'liegen'} bei Kunden, die du nicht sehen darfst.` : '';
        drawUsage(); u.showModal(); q.focus();
    }
    u.querySelectorAll('[data-cf-usage-tabs] a').forEach(a => a.addEventListener('click', e => { e.preventDefault(); scope = a.dataset.scope; drawUsage(); }));
    q.addEventListener('input', drawUsage);
    u.querySelector('[data-cf-usage-close]').addEventListener('click', () => u.close());
    draw();
})();
