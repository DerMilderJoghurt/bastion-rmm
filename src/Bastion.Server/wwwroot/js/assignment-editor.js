// Editor einer Zuweisung (ab 0.28.0): Bedingungen mit UND und ODER, Gruppen und Ziehen, ab 0.70.2 mehrere Regeln mit „Dann“ und „Sonst“.
(() => {
    'use strict';
    const editor = document.querySelector('[data-asg-editor]');
    if (!editor) return;
    const { post, toast, esc, ico, count, remove, exceptions: exceptionList } = window.bastionAssignments;
    const Icons = {
        plus: 'M12 5v14M5 12h14', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', close: 'M6 6l12 12M18 6L6 18',
        grip: 'M9 5h.01M15 5h.01M9 12h.01M15 12h.01M9 19h.01M15 19h.01', device: 'M3 4h18v12H3zM8 20h8M12 16v4', caret: 'M6 9l6 6 6-6', check: 'M5 12l5 5L20 7',
        more: 'M5 12h.01M12 12h.01M19 12h.01', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', up: 'M12 19V5M6 11l6-6 6 6', down: 'M12 5v14M6 13l6 6 6-6', clock: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7v5l3 2',
        edit: 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01', link: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
    };
    const data = JSON.parse(editor.querySelector('[data-asg-data]').textContent);
    const canEdit = !!data.canEdit, inPilot = !!editor.dataset.pilot;
    const fields = Object.fromEntries(data.catalog.fields.map(f => [f.key, f]));
    const ops = data.catalog.operators, kinds = Object.fromEntries(data.kinds.map(k => [k.key, k]));
    const customers = data.customers;
    const sites = customers.flatMap(c => c.sites.map(s => ({ ...s, sub: c.name })));
    // Wer nur lesen darf, sieht dieselben Felder gesperrt.
    const picker = (box, items, selected, opts) => window.bastionAssignments.picker(box, items, selected, { ...opts, disabled: opts.disabled || !canEdit });
    const tagItems = list => list.map(t => ({ id: t, name: t }));
    const exItems = { device: data.devices, customer: customers, site: sites, tag: tagItems(data.tags), rule: data.rules };
    const PickItems = { devicePick: data.devices, customerPick: customers, sitePick: sites };
    const names = new Map([...data.devices, ...customers, ...sites, ...data.rules, ...(data.customFields || [])].map(x => [x.id, x.name]));
    const nameOf = id => names.get(id) || '(gelöscht)';
    const SuggestFields = new Set(['id', 'name', 'os', 'manufacturer', 'model', 'domain', 'ou', 'tags', 'customer', 'customerNumber', 'customerTags', 'site', 'software', 'softwareVersion', 'service', 'role', 'ruleName', 'custom']);
    /** Felder, deren Wert für sich nichts sagt (ab 0.71.0): Suchen geht nach dem Namen, unter dem Feld steht, wofür der Wert steht. */
    const Known = {
        id: { what: 'Gerät', items: data.devices.map(d => ({ value: d.id, name: d.name, sub: d.sub })) },
        customerNumber: { what: 'Kunde', items: customers.map(c => ({ value: c.number || '', name: c.name, sub: c.number ? null : 'keine Kundennummer hinterlegt' })) },
    };
    const meaning = (field, value) => { const v = (value || '').trim().toLowerCase(); return v ? Known[field].items.filter(i => i.value.toLowerCase() === v).map(i => field === 'id' && i.sub ? `${i.name} (${i.sub})` : i.name).join(', ') : ''; };
    function meaningText(node) {
        const value = (node.value || '').trim();
        if (!value) return `${Known[node.field].what} nach dem Namen suchen oder den Wert eintippen`;
        const name = meaning(node.field, value);
        return name ? `— ${name}` : ['eq', 'neq'].includes(node.cmp) ? `Kein ${Known[node.field].what} mit diesem Wert` : '';
    }
    /** crypto.randomUUID gibt es nur mit HTTPS. */
    function uuid() {
        const b = crypto.getRandomValues(new Uint8Array(16));
        b[6] = b[6] & 15 | 64; b[8] = b[8] & 63 | 128;
        const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
        return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
    }
    let seq = 0, dirty = false, draft = null;

    // ---------------- Stand ----------------
    // Im Editor merkt sich jeder Eintrag, wie er mit dem davor verknüpft ist. Gespeichert wird „and“, „or“ oder gemischt „mix“.
    function prepare(node) {
        node._id = ++seq;
        if (node.items) {
            node.items.forEach((c, i) => { c.join = i === 0 ? 'and' : node.op === 'mix' ? (c.join === 'or' ? 'or' : 'and') : node.op === 'or' ? 'or' : 'and'; prepare(c); });
            node.op = 'and';
        }
        return node;
    }
    function strip(node) {
        if (node.items) {
            const items = node.items.map(strip), joins = node.items.slice(1).map(c => c.join), mixed = new Set(joins).size > 1;
            if (mixed) items.slice(1).forEach((c, i) => { c.join = joins[i]; });
            return { op: mixed ? 'mix' : joins[0] || 'and', items };
        }
        const o = { field: node.field, cmp: node.cmp, value: node.value ?? '' };
        if (node.version != null) o.version = node.version;
        if (node.field === 'custom' && node.key) o.key = node.key;
        return o;
    }
    const emptyGroup = () => ({ op: 'and', items: [] });
    const known = n => n.items ? { ...n, items: n.items.filter(c => c && (c.items || fields[c.field])).map(known) } : n;
    let rules = [], other = null, exceptions = [];
    const newRule = (r = {}) => ({ id: r.id || uuid(), name: r.name || '', off: !!r.off, until: r.until || '', root: prepare(known(r.filter?.items ? structuredClone(r.filter) : emptyGroup())), actions: structuredClone(r.actions || {}), closed: false });
    const state = { customerIds: new Set(), siteIds: new Set(), tags: [], pass: [] };
    const labelOf = r => r.name.trim() || `Regel ${rules.indexOf(r) + 1}`;

    function find(id) {
        const walk = (node, parent) => {
            if (node._id === id) return { node, parent };
            for (const c of node.items || []) { const r = walk(c, node); if (r) return r; }
            return null;
        };
        for (const r of rules) { const hit = walk(r.root, null); if (hit) return hit; }
        return null;
    }
    const contains = (node, id) => node._id === id || (node.items || []).some(c => contains(c, id));

    // --- Kopf und Grundfelder ---
    const $ = s => document.querySelector(s);
    const nameIn = $('[data-asg-name]'), prioIn = $('[data-asg-prio]'), typeSel = editor.querySelector('[data-asg-type]'), typeDesc = $('[data-asg-type-desc]'), activeIn = $('[data-asg-active]');
    const allCust = $('[data-asg-allcust]'), allSites = $('[data-asg-allsites]'), custBox = $('[data-asg-customers]'), siteBox = $('[data-asg-sites]'), filterBox = $('[data-asg-filter]'), tagBox = $('[data-asg-tags]'), globalsIn = $('[data-asg-globals]');

    typeSel.innerHTML = data.types.map(t => `<option value="${esc(t.key)}">${esc(t.label)}</option>`).join('');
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
    function typeInfo() { typeDesc.textContent = data.types.find(x => x.key === typeSel.value)?.description || ''; }
    function head() {
        $('[data-asg-head-name]').textContent = nameIn.value.trim() || data.state.name;
        const t = data.types.find(x => x.key === typeSel.value);
        const tb = $('[data-asg-head-type]');
        tb.textContent = t ? t.label : typeSel.value;
        tb.className = 'badge asg-type-' + typeSel.value;
        const ab = $('[data-asg-head-active]');
        ab.textContent = activeIn.checked ? 'Aktiv' : 'Inaktiv';
        ab.className = 'badge' + (activeIn.checked ? ' ok' : '');
        $('[data-asg-head-prio]').textContent = 'Priorität: ' + (prioIn.value || 0);
        words();
    }
    function changed(preview = true) {
        dirty = true;
        draft?.changed();
        head();
        if (preview) schedulePreview();
    }

    function load(s) {
        nameIn.value = s.name; prioIn.value = s.priority; typeSel.value = data.types.some(t => t.key === s.type) ? s.type : 'all'; activeIn.checked = s.active; allCust.checked = s.allCustomers;
        state.customerIds = new Set(s.customerIds || []); state.siteIds = new Set(s.siteIds || []);
        allSites.checked = state.siteIds.size === 0;
        state.tags = [...s.tags || []]; state.pass = [...s.inheritedTags || []]; globalsIn.checked = !s.skipGlobals;
        const closed = new Set(rules.filter(r => r.closed).map(r => r.id));
        rules = (s.rules?.length ? s.rules : [{}]).map(newRule);
        rules.forEach(r => { r.closed = closed.has(r.id); });
        other = s.else ? { id: s.else.id, actions: structuredClone(s.else.actions || {}) } : null;
        exceptions = (s.exceptions || []).map(e => ({ ...e }));
        renderTypeDd(false); typeInfo(); renderScope(); renderTags(); renderRules(); renderExceptions(); head();
    }
    function payload() {
        const json = list => Object.fromEntries(Object.entries(list).map(([k, a]) => [k, { json: a.json, summary: a.summary }]));
        return {
            name: nameIn.value, priority: parseInt(prioIn.value, 10) || 0, type: typeSel.value, active: activeIn.checked,
            allCustomers: allCust.checked, customerIds: [...state.customerIds], siteIds: allSites.checked ? [] : [...state.siteIds],
            rules: rules.map(r => ({ id: r.id, name: r.name.trim() || null, off: r.off, until: r.until || null, filter: strip(r.root), actions: json(r.actions) })),
            else: other ? { id: other.id, actions: json(other.actions) } : null, exceptions, tags: [...state.tags], inheritedTags: [...state.pass], skipGlobals: !globalsIn.checked,
        };
    }

    nameIn.addEventListener('input', () => changed(false));
    prioIn.addEventListener('input', () => changed());
    typeSel.addEventListener('change', () => { typeInfo(); changed(false); });
    activeIn.addEventListener('change', () => changed());
    // „Für alle Kunden“ / „Für alle Standorte“ einschalten leert die Auswahl darunter.
    allCust.addEventListener('change', () => {
        if (allCust.checked) { state.customerIds.clear(); state.siteIds.clear(); allSites.checked = true; }
        renderScope(); changed();
    });
    allSites.addEventListener('change', () => { if (allSites.checked) state.siteIds.clear(); renderScope(); changed(); });

    // --- Kunden, Standorte und Tags ---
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

    // Drei Stufen je Tag: nur die Zuweisung, sie und alle betroffenen Geräte, oder nur die Geräte.
    document.getElementById('asg-tags-known')?.replaceChildren(...data.ownTags.map(t => new Option('', t)));
    const tags = window.bastionTagBox(tagBox, {
        data: { tags: [], inherited: [] }, canEdit, here: 'die Zuweisung', below: 'alle betroffenen Geräte',
        save(next) { state.tags = next.tags; state.pass = next.inherited; changed(false); return next; },
    });
    const renderTags = () => tags.set({ tags: state.tags, inherited: state.pass });

    // ---------------- Bedingungen ----------------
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
    const newCondition = () => Object.assign(prepare({ field: 'name', cmp: 'eq', value: '' }), { join: 'and' });
    const newGroup = () => Object.assign(prepare(emptyGroup()), { join: 'and' });

    // --- Zeitfenster: Wochentage als Knöpfe, dazu von und bis ---
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], AnyTime = '1234567|22:00|06:00';
    function timeParts(value) { const [days = '', from = '', to = ''] = String(value || AnyTime).split('|'); return { days, from, to }; }
    function timeInput(node, dis) {
        const t = timeParts(node.value);
        return `<div class="asg-time" data-time><span class="asg-days" role="group" aria-label="Wochentage">${Days.map((d, i) => `<button type="button" class="${t.days.includes(i + 1) ? 'on' : ''}" data-day="${i + 1}" aria-pressed="${t.days.includes(i + 1)}" ${dis}>${d}</button>`).join('')}</span>
            <input type="time" class="asg-in" data-k="from" value="${esc(t.from)}" aria-label="von" ${dis} /> <span class="muted">bis</span> <input type="time" class="asg-in" data-k="to" value="${esc(t.to)}" aria-label="bis" ${dis} />
            <span class="muted fine">${t.from === t.to ? 'ganztägig' : t.from > t.to ? 'bis zum nächsten Morgen' : ''}</span></div>`;
    }
    const timeText = value => {
        const t = timeParts(value), list = [...t.days].map(d => Days[d - 1]);
        const days = t.days.length === 7 ? 'täglich' : t.days.length > 2 && '1234567'.includes(t.days) ? `${list[0]} bis ${list.at(-1)}` : list.join(', ');
        return t.from === t.to ? `${days}, ganztägig` : `${days}, ${t.from} bis ${t.to} Uhr`;
    };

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
        if (f.kind === 'pick') return `<div class="asg-picker asg-in-pick" data-pick></div>`;
        if (f.kind === 'time') return timeInput(node, dis);
        if (op && !op.needsValue) return '<span class="asg-in asg-novalue"></span>';
        if (f.kind === 'custom' && !customOf(node)) return '<span class="asg-in asg-novalue"></span>';
        if (kind === 'choice' && op && !op.multi) {
            const c = customOf(node);
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${c.options.map(o => `<option ${o === node.value ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
        }
        if (kind === 'date') return `<input type="date" class="asg-in" data-k="value" value="${esc(node.value)}" ${dis} />`;
        if (kind === 'number') return `<input type="text" inputmode="decimal" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="Zahl" ${dis} autocomplete="off" />`;
        if (f.kind === 'enum') {
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${(f.choices || f.options.map(o => ({ value: o, label: o }))).map(o => `<option value="${esc(o.value)}" ${o.value === node.value ? 'selected' : ''}>${esc(o.label)}</option>`).join('')}</select>`;
        }
        if (kind === 'bool') {
            return `<select class="select asg-in" data-k="value" ${dis}><option value="true" ${node.value !== 'false' ? 'selected' : ''}>Ja</option><option value="false" ${node.value === 'false' ? 'selected' : ''}>Nein</option></select>`;
        }
        if (f.kind === 'rule') {
            const opts = data.rules.map(r => `<option value="${esc(r.id)}" ${r.id === node.value ? 'selected' : ''}>${esc(r.name)}</option>`).join('');
            const missing = node.value && !data.rules.some(r => r.id === node.value) ? '<option value="" selected>(gelöschte Zuweisung)</option>' : '';
            return `<select class="select asg-in" data-k="value" ${dis}><option value="">Zuweisung wählen</option>${missing}${opts}</select>`;
        }
        if (op && op.multi) {
            // Mehrere Werte: Chips mit ×, Eingabe dahinter, Vorschläge darunter.
            const values = splitValues(node.value);
            return `<div class="asg-chips ${canEdit ? '' : 'disabled'}" data-chips ${TagFields.has(node.field) ? 'data-tags' : ''} ${Known[node.field] ? `data-known="${node.field}"` : ''}>
                ${values.map(v => chipHtml(v, TagFields.has(node.field), node.field)).join('')}
                <input type="text" class="asg-chip-input" placeholder="${esc(f.label)} tippen zum Filtern …" ${SuggestFields.has(node.field) ? 'data-suggest' : ''} ${dis} autocomplete="off" />
                <input type="hidden" class="asg-in" data-k="value" value="${esc(values.join(', '))}" />
            </div>`;
        }
        const ph = f.placeholder ? f.placeholder + ' …' : '';
        const input = `<input type="text" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(ph)}" ${SuggestFields.has(node.field) ? 'data-suggest' : ''} ${dis} autocomplete="off" />`;
        return Known[node.field] ? `<div class="asg-known">${input}<small data-known-as>${esc(meaningText(node))}</small></div>` : input;
    }

    const TagFields = new Set(['tags', 'customerTags']);
    function splitValues(v) {
        const seen = new Set();
        return String(v ?? '').split(/[,;]/).map(x => x.trim()).filter(x => x && !seen.has(x.toLowerCase()) && seen.add(x.toLowerCase()));
    }
    function chipHtml(v, tag, field) { const name = Known[field] && meaning(field, v); return `<span class="tag" ${tag ? `data-tag-name="${esc(v)}"` : ''} ${name ? `title="${esc(v)}"` : ''} data-chip="${esc(v)}">${name ? `${field === 'id' ? '' : `${esc(v)} `}<b>${esc(name)}</b>` : esc(v)}${canEdit ? `<button type="button" data-chip-remove aria-label="${esc(v)} entfernen">×</button>` : ''}</span>`; }
    // Werte eines Chip-Felds setzen und wie eine normale Eingabe melden.
    function setChips(box, values) {
        const hidden = box.querySelector('input.asg-in');
        hidden.value = values.join(', ');
        box.querySelectorAll('[data-chip]').forEach(c => c.remove());
        box.querySelector('.asg-chip-input').insertAdjacentHTML('beforebegin', values.map(v => chipHtml(v, box.hasAttribute('data-tags'), box.dataset.known)).join(''));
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
        const dis = canEdit ? '' : 'disabled', f = fields[node.field];
        const opOptions = opsFor(node).map(o => `<option value="${esc(o.key)}" ${o.key === node.cmp ? 'selected' : ''}>${esc(o.label)}</option>`).join('');
        return `<div class="asg-cond ${f?.kind === 'time' ? 'wide-value' : ''}">
            ${canEdit ? `<span class="asg-grip" data-grip title="Ziehen zum Verschieben">${ico(Icons.grip)}</span>` : '<span></span>'}
            <select class="select asg-in" data-k="field" ${dis}>${fieldOptions.replace(`value="${esc(node.field)}"`, m => m + ' selected')}</select>
            ${node.field === 'custom' ? (customFields.length
                ? `<select class="select asg-in" data-k="key" ${dis}>${customOf(node) ? '' : '<option value="" selected>Feld wählen</option>'}${customFields.map(c => `<option value="${esc(c.id)}" ${c.id === node.key ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select>`
                : '<span class="asg-in asg-novalue muted fine">Noch keine eigenen Felder angelegt (Einstellungen).</span>') : ''}
            <select class="select asg-in" data-k="cmp" ${dis}>${opOptions}</select>
            ${valueInput(node)}
            ${canEdit ? `<button type="button" class="icon-button danger" data-del data-tip="Bedingung löschen">${ico(Icons.trash)}</button>` : ''}
        </div>`;
    }

    /** UND bindet stärker: Zusammengehöriges bekommt einen Rahmen, sobald in der Gruppe auch ein ODER steht. */
    function framed(items) {
        const parts = [];
        items.forEach((c, i) => { if (i === 0 || c.join === 'or') parts.push([]); parts.at(-1).push(c); });
        const frames = new Map();
        if (parts.length > 1) for (const p of parts) if (p.length > 1) p.forEach((c, i) => frames.set(c, 'part ' + (i === 0 ? 'part-first' : i === p.length - 1 ? 'part-last' : 'part-mid')));
        return frames;
    }
    function renderLine(node, i, frame, root) {
        const join = i > 0 ? `<button type="button" class="asg-join-button ${node.join}" data-join ${canEdit ? '' : 'disabled'} data-tip="${node.join === 'or' ? 'Umschalten auf UND' : 'Umschalten auf ODER'}">${node.join === 'or' ? 'ODER' : 'UND'}</button>` : root ? '<span class="asg-if">Wenn</span>' : '';
        return `<div class="asg-line ${frame || ''}" data-node="${node._id}"><div class="asg-join">${join}</div>${node.items ? renderGroup(node) : renderCondition(node)}</div>`;
    }
    function renderGroup(node, root = false) {
        const frames = framed(node.items);
        return `<div class="asg-group ${root ? 'root' : ''}" data-group="${node._id}">
            ${root ? '' : `<div class="asg-group-head">${canEdit ? `<span class="asg-grip" data-grip title="Gruppe ziehen zum Verschieben">${ico(Icons.grip)}</span>` : ''}<strong>Gruppe</strong> <span class="muted fine">gehört zusammen, wie in Klammern</span>
                ${canEdit ? `<button type="button" class="icon-button asg-group-del" data-del data-tip="Gruppe löschen">${ico(Icons.close)}</button>` : ''}</div>`}
            <div class="asg-items" data-items="${node._id}">
                ${node.items.map((c, i) => renderLine(c, i, frames.get(c), root)).join('') || `<p class="muted fine asg-empty">${root ? 'Keine Bedingungen: Die Regel trifft alle Geräte.' : `Noch leer.${canEdit ? ' Füge etwas hinzu oder zieh es hierher.' : ''}`}</p>`}
            </div>
            ${canEdit ? `<div class="asg-group-foot">
                <button type="button" class="button small asg-add" data-add="cond">${ico(Icons.plus)} Bedingung</button>
                <button type="button" class="button small secondary" data-add="group">${ico(Icons.plus)} Gruppe</button>
            </div>` : ''}
        </div>`;
    }

    // ---------------- „Dann“ ----------------
    function renderThen(target, key) {
        const rows = Object.entries(target.actions).map(([k, a]) => {
            const kind = kinds[k] || { label: k };
            const edit = canEdit && kind.here && kind.allowed, drop = canEdit && kind.allowed;
            return `<li class="asg-action" data-action="${esc(k)}"><span class="asg-action-text"><strong>${esc(kind.label)}</strong> <span>${esc(a.summary || '')}</span></span>
                ${!kind.here && kind.href ? `<a class="icon-button" href="${esc(kind.href)}" data-tip="Auf der eigenen Seite ändern">${ico(Icons.link)}</a>` : ''}
                ${edit ? `<button type="button" class="icon-button" data-act-edit data-tip="Ändern">${ico(Icons.edit)}</button>` : ''}
                ${drop ? `<button type="button" class="icon-button danger" data-act-del data-tip="Entfernen">${ico(Icons.trash)}</button>` : ''}
                ${canEdit && !kind.allowed ? '<span class="muted fine">Dafür fehlt dir das Recht</span>' : ''}</li>`;
        }).join('');
        const free = data.kinds.filter(k => k.here && !target.actions[k.key] && (typeSel.value === 'all' || k.type === typeSel.value || k.type === 'all'));
        const menu = !canEdit ? '' : `<details class="menu asg-act-menu"><summary class="button small asg-add">${ico(Icons.plus)} Aktion hinzufügen</summary><div class="menu-list">
            ${free.map(k => `<button type="button" class="menu-item" data-act-add="${esc(k.key)}" ${k.allowed ? '' : 'disabled data-tip="Dafür fehlt dir das Recht"'}><span><strong>${esc(k.label)}</strong><small>${esc(k.hint)}</small></span></button>`).join('')}
            ${free.length ? '' : '<p class="muted fine">Für diesen Typ steht schon alles drin.</p>'}
            ${data.planned.map(p => `<button type="button" class="menu-item" disabled><span><strong>${esc(p.label)}</strong><small>${esc(p.hint)}</small></span><span class="soon">Folgt</span></button>`).join('')}</div></details>`;
        return `<div class="asg-then" data-then="${esc(key)}"><div class="asg-join"><span class="asg-if then">Dann</span></div><div class="asg-then-body">
            ${rows ? `<ul class="asg-actions">${rows}</ul>` : `<p class="muted fine asg-empty">${key === 'else' ? 'Noch keine Aktion.' : 'Noch keine Aktion. Andere Zuweisungen können trotzdem fragen, ob ein Gerät hier Mitglied ist.'}</p>`}${menu}</div></div>`;
    }

    // ---------------- Regeln ----------------
    const german = iso => iso ? iso.split('-').reverse().join('.') : '';
    function renderRule(r, i) {
        const expired = r.until && r.until < data.today, more = canEdit ? `<details class="menu"><summary class="icon-button" aria-label="Weitere Aktionen" data-tip="Weitere Aktionen">${ico(Icons.more)}</summary><div class="menu-list">
                <button type="button" class="menu-item" data-rule-do="until">${ico(Icons.clock)} ${r.until ? 'Ablaufdatum ändern …' : 'Zeitlich begrenzen …'}</button>
                <button type="button" class="menu-item" data-rule-do="copy">${ico(Icons.copy)} Duplizieren</button>
                <button type="button" class="menu-item" data-rule-do="up" ${i === 0 ? 'disabled' : ''}>${ico(Icons.up)} Nach oben</button>
                <button type="button" class="menu-item" data-rule-do="down" ${i === rules.length - 1 ? 'disabled' : ''}>${ico(Icons.down)} Nach unten</button>
                <button type="button" class="menu-item danger" data-rule-do="delete" ${rules.length === 1 ? 'disabled data-tip="Eine Regel muss bleiben"' : ''}>${ico(Icons.trash)} Löschen</button></div></details>` : '';
        return `<section class="card asg-rule ${r.off || expired ? 'off' : ''} ${r.closed ? 'closed' : ''}" id="regel-${esc(r.id)}" data-rule="${esc(r.id)}">
            <header class="asg-rule-head">
                ${canEdit ? `<span class="asg-grip" data-rule-grip title="Ziehen ändert die Reihenfolge">${ico(Icons.grip)}</span>` : ''}
                <button type="button" class="icon-button asg-fold" data-rule-do="fold" aria-expanded="${!r.closed}" aria-label="Auf- oder zuklappen">${ico(Icons.caret)}</button>
                <input type="text" class="asg-rule-name" maxlength="100" value="${esc(r.name)}" placeholder="Regel ${i + 1}" aria-label="Name der Regel" ${canEdit ? '' : 'disabled'} />
                <span class="asg-rule-info" data-rule-info></span>
                ${r.until ? `<button type="button" class="badge ${expired ? 'bad' : 'warn'}" data-rule-do="until" ${canEdit ? '' : 'disabled'}>${expired ? `Abgelaufen am ${german(r.until)}` : `Gilt bis ${german(r.until)}`}</button>` : ''}
                ${r.off ? '<span class="badge">Ausgeschaltet</span>' : ''}
                <label class="asg-switch" data-tip="${r.off ? 'Regel einschalten' : 'Regel ausschalten, sie bleibt stehen'}"><input type="checkbox" role="switch" data-rule-on aria-label="Regel ein- oder ausschalten" ${r.off ? '' : 'checked'} ${canEdit ? '' : 'disabled'} /><span class="asg-switch-track"></span></label>
                ${more}
            </header>
            <p class="asg-rule-short muted">${esc(sentence(r))}</p>
            <div class="asg-rule-body">${renderGroup(r.root, true)}${renderThen(r, r.id)}</div>
        </section>`;
    }
    function renderElse() {
        return `<section class="card asg-rule asg-else" id="regel-${esc(other.id)}" data-rule="${esc(other.id)}">
            <header class="asg-rule-head"><strong class="asg-else-name">Sonst</strong><span class="muted">Geräte der gewählten Kunden und Standorte, auf die keine Regel zutrifft</span><span class="asg-rule-info" data-rule-info></span>
                ${canEdit ? `<button type="button" class="icon-button danger" data-rule-do="delete-else" data-tip="„Sonst“ entfernen">${ico(Icons.trash)}</button>` : ''}</header>
            <div class="asg-rule-body">${renderThen(other, 'else')}</div>
        </section>`;
    }
    function renderRules() {
        filterBox.innerHTML = rules.map(renderRule).join('') + (other ? renderElse() : '');
        const add = $('[data-asg-add-else]');
        if (add) add.hidden = !!other;
        enhance();
        drawInfo();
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
                    const all = row ? [...row.querySelectorAll('.asg-combo-input, input.asg-in, .asg-picker-input')] : [];
                    all[all.indexOf(input) + 1]?.focus();
                },
            });
        });
        filterBox.querySelectorAll('[data-pick]:not([data-ready])').forEach(box => {
            box.dataset.ready = '1';
            const node = find(+box.closest('[data-node]').dataset.node).node, items = PickItems[node.field];
            const chosen = new Set(splitValues(node.value));
            // Gelöschte bleiben sichtbar, damit man sie entfernen kann.
            const all = [...items, ...[...chosen].filter(id => !items.some(i => i.id === id)).map(id => ({ id, name: '(gelöscht)' }))];
            const draw = () => picker(box, all, chosen, { single: node.cmp === 'eq' || node.cmp === 'neq', placeholder: `${fields[node.field].placeholder} …`, onChange() { node.value = [...chosen].join(', '); draw(); box.querySelector('.asg-picker-input')?.focus(); changed(); } });
            draw();
        });
    }
    // Fokus auf ein Feld einer Bedingung; bei Auswahlfeldern auf das Suchfeld.
    function focusK(node, k) {
        const line = filterBox.querySelector(`[data-node="${node._id}"]`), el = line?.querySelector(`[data-k="${k}"]`) || (k === 'value' ? line?.querySelector('.asg-picker-input, [data-day]') : null);
        (el?.closest('.asg-combo')?.querySelector('.asg-combo-input') || el?.closest('[data-chips]')?.querySelector('.asg-chip-input') || el)?.focus();
    }
    /** Nur die eine Bedingung neu zeichnen, damit der Rest stehen bleibt. */
    function redraw(node) {
        filterBox.querySelector(`[data-node="${node._id}"] > .asg-cond`).outerHTML = renderCondition(node);
        enhance();
    }

    filterBox.addEventListener('click', async e => {
        if (!canEdit) return;
        const day = e.target.closest('[data-day]');
        if (day) {
            const node = find(+day.closest('[data-node]').dataset.node).node, t = timeParts(node.value), d = day.dataset.day;
            const days = t.days.includes(d) ? t.days.replace(d, '') : [...t.days, d].sort().join('');
            if (!days) { toast('Mindestens ein Tag muss bleiben.', 'info'); return; }
            node.value = `${days}|${t.from}|${t.to}`;
            redraw(node);
            filterBox.querySelector(`[data-node="${node._id}"] [data-day="${d}"]`).focus();
            changed();
            return;
        }
        const add = e.target.closest('[data-add]');
        if (add) {
            const node = add.dataset.add === 'group' ? newGroup() : newCondition();
            const into = find(+add.closest('[data-group]').dataset.group).node;
            // Wer eine reine ODER-Liste baut, will wohl so weitermachen.
            if (into.items.length > 1 && into.items.slice(1).every(c => c.join === 'or')) node.join = 'or';
            into.items.push(node);
            renderRules();
            changed(!node.items);
            if (!node.items) focusK(node, 'field');
            return;
        }
        const line = e.target.closest('[data-node]'), hit = line && find(+line.dataset.node);
        if (!hit) return;
        if (e.target.closest('[data-join]')) {
            hit.node.join = hit.node.join === 'or' ? 'and' : 'or';
            renderRules(); changed();
            filterBox.querySelector(`[data-node="${hit.node._id}"] > .asg-join [data-join]`)?.focus();
        } else if (e.target.closest('[data-del]')) {
            const inside = hit.node.items?.length;
            if (!await bastionConfirm(hit.node.items ? inside ? `Ihre ${inside === 1 ? 'Bedingung fällt' : `${inside} Bedingungen fallen`} beim Speichern mit weg.` : '' : 'Das gilt, sobald du speicherst.', { title: hit.node.items ? 'Gruppe löschen?' : 'Bedingung löschen?', ok: 'Löschen', danger: true })) return;
            hit.parent.items.splice(hit.parent.items.indexOf(hit.node), 1);
            renderRules(); changed();
        }
    });
    function onEdit(e) {
        const input = e.target.closest('.asg-in');
        if (!input?.dataset.k) return;
        const hit = find(+input.closest('[data-node]').dataset.node);
        if (!hit) return;
        const node = hit.node, k = input.dataset.k;
        if (k === 'from' || k === 'to') {
            if (!input.value) return;
            const t = { ...timeParts(node.value), [k]: input.value };
            node.value = `${t.days}|${t.from}|${t.to}`;
            input.closest('[data-time]').querySelector('.fine').textContent = t.from === t.to ? 'ganztägig' : t.from > t.to ? 'bis zum nächsten Morgen' : '';
            changed();
            return;
        }
        const was = node[k];
        node[k] = input.value;
        const known = k === 'value' && input.closest('.asg-known')?.querySelector('[data-known-as]');
        if (known) known.textContent = meaningText(node);
        if (k === 'field' || k === 'key') {
            // Neues Feld: ersten passenden Vergleich wählen, Wert leeren.
            if (k === 'field') node.key = node.field === 'custom' ? customFields[0]?.id : undefined;
            node.cmp = opsFor(node)[0]?.key || 'eq';
            node.value = kindOf(node) === 'bool' ? 'true' : kindOf(node) === 'time' ? AnyTime : '';
            node.version = fields[node.field]?.kind === 'version' ? '' : undefined;
            redraw(node);
            focusK(node, k === 'field' && node.field === 'custom' ? 'key' : 'cmp');
        } else if (k === 'cmp') {
            if (fields[node.field]?.kind === 'version' && node.version === undefined) node.version = '';
            // Wechsel zwischen „ist gleich“ (Auswahl) und „ist eines von“ (Text) bei Auswahlfeldern: Wert passt nicht mehr.
            if (kindOf(node) === 'choice' && was !== node.cmp) node.value = '';
            if (kindOf(node) === 'pick' && (node.cmp === 'eq' || node.cmp === 'neq')) node.value = splitValues(node.value)[0] || '';
            redraw(node);
            focusK(node, 'value');
        }
        changed();
    }
    filterBox.addEventListener('change', onEdit);
    filterBox.addEventListener('input', e => { if (e.target.matches('input.asg-in')) onEdit(e); });

    // --- Regeln: Name, Schalter, Ablaufdatum, Reihenfolge, Duplizieren, Löschen ---
    const ruleOf = el => rules.find(r => r.id === el.closest('[data-rule]')?.dataset.rule);
    filterBox.addEventListener('input', e => { if (e.target.matches('.asg-rule-name')) { ruleOf(e.target).name = e.target.value; changed(false); } });
    filterBox.addEventListener('change', e => { if (e.target.matches('[data-rule-on]')) { const r = ruleOf(e.target); r.off = !e.target.checked; renderRules(); changed(); filterBox.querySelector(`[data-rule="${r.id}"] [data-rule-on]`).focus(); } });
    const freshIds = r => ({ ...r, id: uuid() });
    filterBox.addEventListener('click', async e => {
        const b = e.target.closest('[data-rule-do]');
        if (!b || b.disabled) return;
        const act = b.dataset.ruleDo, r = ruleOf(b), i = rules.indexOf(r);
        if (act === 'fold') { r.closed = !r.closed; renderRules(); filterBox.querySelector(`[data-rule="${r.id}"] [data-rule-do="fold"]`).focus(); return; }
        if (!canEdit) return;
        if (act === 'delete-else') {
            if (!await bastionConfirm('„Sonst“ entfernen? Die Aktionen darin fallen beim Speichern mit weg.', { ok: 'Entfernen', danger: true })) return;
            other = null;
        } else if (act === 'delete') {
            if (!await bastionConfirm(`„${labelOf(r)}“ löschen? Ihre Bedingungen und Aktionen fallen beim Speichern mit weg.`, { ok: 'Löschen', danger: true })) return;
            rules.splice(i, 1);
        } else if (act === 'copy') {
            const copy = newRule(freshIds({ name: r.name ? `${r.name} (Kopie)` : '', off: r.off, until: r.until, filter: strip(r.root), actions: r.actions }));
            rules.splice(i + 1, 0, copy);
            renderRules(); changed(); flash(copy.id);
            return;
        } else if (act === 'up' || act === 'down') { rules.splice(i, 1); rules.splice(i + (act === 'up' ? -1 : 1), 0, r); }
        else if (act === 'until') { if (!await untilDialog(r)) return; }
        renderRules(); changed();
    });
    $('[data-asg-add-rule]')?.addEventListener('click', () => { const r = newRule(); rules.push(r); renderRules(); changed(); flash(r.id); filterBox.querySelector(`[data-rule="${r.id}"] .asg-rule-name`).focus({ preventScroll: true }); });
    $('[data-asg-add-else]')?.addEventListener('click', () => { other = { id: uuid(), actions: {} }; renderRules(); changed(); flash(other.id); });
    function flash(id) {
        const el = document.getElementById('regel-' + id);
        if (!el) return;
        const r = rules.find(x => x.id === id);
        if (r?.closed) { r.closed = false; renderRules(); return flash(id); }
        el.scrollIntoView({ block: el.offsetHeight > innerHeight * .7 ? 'start' : 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
        el.classList.remove('flash'); void el.offsetWidth; el.classList.add('flash');
    }
    async function untilDialog(r) {
        const v = await form('Zeitlich begrenzen', `<p>Die Regel gilt bis zum Ende dieses Tages (${esc(data.zone)}). Danach bleibt sie stehen und ist als abgelaufen gekennzeichnet.</p>
            <label class="field">Letzter Tag<input type="date" name="until" min="${esc(data.today)}" value="${esc(r.until)}" required /></label>`, 'Übernehmen', r.until ? 'Begrenzung aufheben' : null);
        if (!v) return false;
        r.until = v === 'extra' ? '' : v.get('until');
        return true;
    }

    // Reihenfolge ziehen: Erst klappen alle Regeln auf ihre Kopfzeile zusammen, dann läuft es wie bei „Spalten anpassen“.
    filterBox.addEventListener('pointerdown', start => {
        const grip = start.target.closest('[data-rule-grip]');
        if (!grip || !canEdit || start.button || rules.length < 2) return;
        start.preventDefault();
        grip.setPointerCapture(start.pointerId);
        const off = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', off); grip.removeEventListener('pointercancel', off); };
        const move = e => {
            if (Math.abs(e.clientY - start.clientY) < 5) return;
            off();
            const item = grip.closest('.asg-rule'), y = grip.getBoundingClientRect().top;
            filterBox.classList.add('asg-rule-sorting');
            scrollBy(0, grip.getBoundingClientRect().top - y);
            window.bastionSortDrag({
                start: { target: grip, button: 0, pointerId: start.pointerId, clientY: e.clientY, preventDefault() { } }, item, items: [...filterBox.querySelectorAll('.asg-rule:not(.asg-else)')], scroll: null,
                done(moved) {
                    const at = item.getBoundingClientRect().top;
                    filterBox.classList.remove('asg-rule-sorting');
                    if (moved) { const order = [...filterBox.querySelectorAll('.asg-rule:not(.asg-else)')].map(x => x.dataset.rule); rules.sort((a, b) => order.indexOf(a.id) - order.indexOf(b.id)); renderRules(); changed(); }
                    scrollBy(0, document.getElementById(item.id).getBoundingClientRect().top - at);
                },
            });
        };
        grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', off); grip.addEventListener('pointercancel', off);
    });

    // --- Aktionen ---
    /** Kleines Fenster mit Formular. Ergebnis: FormData, „extra“ für den Zusatzknopf oder null. check() darf ablehnen. */
    function form(title, body, ok, extra = null, { wide = false, check = null, ready = null } = {}) {
        return new Promise(done => {
            const d = document.createElement('dialog');
            d.className = 'modal' + (wide ? ' wide' : '');
            d.innerHTML = `<form method="dialog" class="modal-body"><div class="modal-head"><h2>${esc(title)}</h2></div><div class="asg-dialog-body" data-ui-form>${body}</div><p class="error" data-error hidden></p>
                <div class="modal-actions">${extra ? `<button type="button" class="button secondary" data-extra>${esc(extra)}</button><span class="spacer"></span>` : ''}<button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button">${esc(ok)}</button></div></form>`;
            document.body.append(d);
            const f = d.querySelector('form');
            let result = null;
            d.querySelector('[data-cancel]').addEventListener('click', () => d.close());
            d.querySelector('[data-extra]')?.addEventListener('click', () => { result = 'extra'; d.close(); });
            f.addEventListener('submit', async e => {
                e.preventDefault();
                const v = new FormData(f), problem = check ? await check(v) : null, err = d.querySelector('[data-error]');
                err.hidden = !problem; err.textContent = problem || '';
                if (!problem) { result = v; d.close(); }
            });
            d.addEventListener('close', () => { d.remove(); done(result); }, { once: true });
            d.showModal();
            ready?.(d);
        });
    }
    async function editAction(target, key) {
        const kind = kinds[key], before = target.actions[key]?.json;
        const res = await post('ActionForm', { kind: key, json: before || '' }, false, undefined, 'text').catch(() => null);
        if (typeof res !== 'string') { toast(res?.message || 'Keine Verbindung zum Server.', 'error'); return; }
        let read = null;
        const v = await form(kind.label, res, 'Übernehmen', null, {
            wide: true,
            ready(d) {
                window.bastionUiForms?.(d);
                // „Nur von Hand“ kennt keine Uhrzeit.
                const stage = d.querySelector('[data-asg-stage]'), show = () => d.querySelectorAll('[data-asg-window]').forEach(x => { x.hidden = stage.value === '-1'; });
                if (stage) { stage.addEventListener('change', show); show(); }
            },
            async check(f) {
                f.set('kind', key); f.set('before', before || '');
                read = await post('ActionRead', f).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
                return read.ok ? null : read.message;
            },
        });
        if (!v) return;
        target.actions[key] = { json: read.json, summary: read.summary };
        renderRules(); changed();
    }
    filterBox.addEventListener('click', async e => {
        const then = e.target.closest('[data-then]');
        if (!then || !canEdit) return;
        const target = then.dataset.then === 'else' ? other : rules.find(r => r.id === then.dataset.then);
        const add = e.target.closest('[data-act-add]'), key = e.target.closest('[data-action]')?.dataset.action;
        if (add && !add.disabled) { add.closest('details').open = false; editAction(target, add.dataset.actAdd); }
        else if (e.target.closest('[data-act-edit]')) editAction(target, key);
        else if (e.target.closest('[data-act-del]')) {
            const label = e.target.closest('[data-action]').querySelector('strong')?.textContent.trim() || 'Aktion';
            if (!await bastionConfirm('Das gilt, sobald du speicherst.', { title: `„${label}“ entfernen?`, ok: 'Entfernen', danger: true })) return;
            delete target.actions[key]; renderRules(); changed();
        }
    });

    // ---------------- In Worten ----------------
    function describe(n) {
        const f = fields[n.field], op = opsFor(n).find(o => o.key === n.cmp);
        if (!f) return 'unbekannte Bedingung';
        const label = f.kind === 'custom' ? customOf(n)?.name || 'Eigenes Feld' : f.label;
        if (f.kind === 'version') return `„${n.value}“ ${op?.label || ''}${op?.needsValue ? ` ${n.version || '?'}` : ''}`;
        if (op && !op.needsValue) return `${label} ${op.label}`;
        let values;
        if (f.kind === 'time') return `${label} ${op.label} ${timeText(n.value)}`;
        if (f.kind === 'pick') values = splitValues(n.value).map(nameOf);
        else if (f.kind === 'rule') values = n.value ? [nameOf(n.value)] : [];
        else if (kindOf(n) === 'bool') return `${label}: ${n.value === 'false' ? 'Nein' : 'Ja'}`;
        else if (Known[n.field]) values = (op?.multi ? splitValues(n.value) : [n.value]).filter(v => v).map(v => { const name = meaning(n.field, v); return name ? n.field === 'id' ? name : `${v} (${name})` : v; });
        else values = (op?.multi ? splitValues(n.value) : [n.value]).filter(v => v).map(v => f.choices?.find(c => c.value === v)?.label || v);
        return `${label} ${op?.label || ''} ${values.length ? values.slice(0, 4).map(v => `„${v}“`).join(', ') + (values.length > 4 ? ` und ${values.length - 4} weitere` : '') : '…'}`;
    }
    function groupText(items) {
        const parts = [];
        items.filter(c => !c.items || c.items.length).forEach((c, i) => { if (i === 0 || c.join === 'or') parts.push([]); parts.at(-1).push(c.items && c.items.length > 1 ? `(${groupText(c.items)})` : c.items ? groupText(c.items) : describe(c)); });
        return parts.map(p => p.length > 1 && parts.length > 1 ? `(${p.join(' und ')})` : p.join(' und ')).join(' oder ');
    }
    const thenText = target => Object.entries(target.actions).map(([k, a]) => `${kinds[k]?.label || k}: ${a.summary}`).join(', ');
    function sentence(r) {
        const when = groupText(r.root.items), then = thenText(r);
        return `${when ? `Wenn ${when}` : 'Für alle Geräte'}${then ? `, dann ${then}` : ''}.`;
    }
    function words() {
        const some = (ids, max = 3) => { const l = [...ids]; return l.slice(0, max).map(nameOf).join(', ') + (l.length > max ? ` und ${l.length - max} weitere` : ''); };
        const where = allCust.checked ? 'Für alle Kunden.' : state.customerIds.size ? `Nur für ${some(state.customerIds)}${state.siteIds.size ? `, Standorte ${some(state.siteIds)}` : ''}.` : 'Noch kein Kunde gewählt.';
        const live = rules.filter(r => !r.off && !(r.until && r.until < data.today));
        const parts = live.slice(0, 6).map(r => (live.length > 1 || r.name ? `${labelOf(r)}: ` : '') + sentence(r));
        if (live.length > 6) parts.push(`Dazu ${count(live.length - 6, 'weitere Regel', 'weitere Regeln')}.`);
        if (!live.length) parts.push('Alle Regeln sind ausgeschaltet oder abgelaufen.');
        if (other) parts.push(`Sonst ${thenText(other) || 'noch nichts'}.`);
        if (exceptions.length) parts.push(`Ausgenommen: ${exceptions.slice(0, 3).map(e => e.kind === 'tag' ? `Tag ${e.tag}` : nameOf(e.id)).join(', ')}${exceptions.length > 3 ? ` und ${exceptions.length - 3} weitere` : ''}.`);
        $('[data-asg-words]').replaceChildren(...[where, ...parts].map(t => Object.assign(document.createElement('span'), { textContent: t })));
        for (const r of rules) { const p = filterBox.querySelector(`[data-rule="${r.id}"] .asg-rule-short`); if (p) p.textContent = sentence(r); }
    }

    // ---------------- Ausnahmen ----------------
    function renderExceptions() {
        const globals = globalsIn.checked && !data.isGlobal ? data.globals : [];
        const tally = () => { $('[data-asg-ex-count]').textContent = exceptions.length + globals.length; };
        exceptionList($('[data-asg-exceptions]'), { list: exceptions, items: exItems, globals, canEdit, onChange(preview) { tally(); changed(preview); } });
        tally();
    }
    globalsIn.addEventListener('change', () => { renderExceptions(); changed(); });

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
            const mark = t => { const i = q ? t.toLowerCase().indexOf(q) : -1; return i < 0 ? esc(t) : esc(t.slice(0, i)) + '<mark>' + esc(t.slice(i, i + q.length)) + '</mark>' + esc(t.slice(i + q.length)); };
            // Bei Kennungen steht der Name vorn, eingetragen wird der Wert.
            const text = v.name ? `${mark(v.name)}<small>${[v.value, v.sub].filter(Boolean).map(mark).join(' · ')}</small>` : mark(v);
            return `<button type="button" class="${n === sgActive ? 'active' : ''}" data-n="${n}" role="option" ${v.name && !v.value ? 'disabled' : ''}>${text}</button>`;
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
        if (Known[node.field]) {
            const words = sgQuery(input).toLowerCase().split(/\s+/).filter(Boolean), taken = new Set(splitValues(input.closest('[data-chips]')?.querySelector('input.asg-in').value).map(x => x.toLowerCase()));
            const exact = !input.closest('[data-chips]') && !!meaning(node.field, input.value);
            // Steht schon ein bekannter Wert im Feld, zeigt der Klick alle zur Auswahl.
            sgItems = Known[node.field].items.filter(i => (exact || words.every(w => `${i.name} ${i.sub || ''} ${i.value}`.toLowerCase().includes(w))) && !taken.has(i.value.toLowerCase())).slice(0, 50);
            sgActive = -1; sgDraw(); return;
        }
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
        const input = sgInput, v = sgItems[n]?.name ? sgItems[n].value : sgItems[n];
        if (!input || v == null || v === '') return;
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
    // Der Fokus allein öffnet nichts, nur Klick, Pfeil nach unten oder Tippen.
    function sgOpen(input) { if (!input || !canEdit) return; sgInput = input; sgLoad(input); }
    filterBox.addEventListener('click', e => {
        if (e.target.closest('[data-chip-remove]')) return;
        const input = e.target.closest('input[data-suggest]') || e.target.closest('[data-chips]')?.querySelector('input[data-suggest]');
        if (input && (sg.hidden || sgInput !== input)) sgOpen(input);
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
        if (e.key === 'ArrowDown' && e.target.matches('input[data-suggest]') && (sg.hidden || e.target !== sgInput)) { e.preventDefault(); sgOpen(e.target); return; }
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
        } else if (e.key === 'Enter') e.preventDefault();
        else if (e.key === 'Backspace' && input.value === '') {
            const box = input.closest('[data-chips]');
            const values = splitValues(box.querySelector('input.asg-in').value);
            if (values.length) { values.pop(); setChips(box, values); if (!sg.hidden) sgLoad(input); }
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

    // --- Ziehen: Bedingungen und Gruppen verschieben, auch in andere Gruppen und Regeln ---
    // Wie bei „Spalten anpassen“: Die Zeile folgt dem Zeiger, die anderen rutschen zur Seite, an der Zielstelle bleibt eine Lücke.
    // Der Filter selbst ändert sich erst beim Loslassen, Esc bricht ab. Gruppen klappen dabei auf ihre Kopfzeile zusammen.
    filterBox.addEventListener('pointerdown', start => {
        const grip = start.target.closest('[data-grip]');
        if (!grip || !canEdit || start.button || filterBox.querySelector('.asg-lift')) return;
        start.preventDefault();
        const row = grip.closest('[data-node]'), hit = find(+row.dataset.node);
        if (!hit?.parent) return;
        const Edge = 14, calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
        const gap = document.createElement('div');
        gap.className = 'asg-gap';
        let x = start.clientX, y = start.clientY, frame = 0, lifted = false, over = false, left = 0, top = 0, half = 0, home = null;
        filterBox.setPointerCapture(start.pointerId);
        /** Lage ohne laufende Verschiebungen, sonst springt das Ziel während der Bewegung hin und her. */
        function place(el) {
            const base = filterBox.getBoundingClientRect(), h = el.offsetHeight, w = el.offsetWidth;
            let t = 0, l = 0;
            for (let n = el; n && n !== filterBox && filterBox.contains(n); n = n.offsetParent) { t += n.offsetTop; l += n.offsetLeft; }
            if (getComputedStyle(filterBox).position === 'static') { t -= filterBox.offsetTop; l -= filterBox.offsetLeft; }
            return { top: base.top + t, left: base.left + l, bottom: base.top + t + h, right: base.left + l + w, middle: base.top + t + h / 2 };
        }
        const listOf = group => group.querySelector(':scope > [data-items]'), groupOf = line => line.querySelector(':scope > .asg-group');
        const rowsOf = list => [...list.children].filter(c => c.dataset.node);
        /** Umstellen und alles, was dadurch seinen Platz wechselt, dorthin gleiten lassen. */
        function shift(change) {
            const parts = new Set([...filterBox.querySelectorAll('.asg-rule, .asg-line, .asg-group-foot, .asg-then')].filter(e => !row.contains(e)));
            const before = new Map([...parts].map(e => [e, e.getBoundingClientRect().top]));
            for (const e of parts) e.getAnimations().forEach(a => a.effect?.target === e && a.id === 'asg-shift' && a.cancel());
            change();
            if (calm) return;
            const way = new Map([...parts].map(e => [e, before.get(e) - e.getBoundingClientRect().top]));
            for (const e of parts) {
                let around = e.parentElement;
                while (around && !parts.has(around)) around = around.parentElement;
                const d = way.get(e) - (way.get(around) || 0);
                if (Math.abs(d) > .5) e.animate([{ transform: `translateY(${d}px)` }, { transform: 'none' }], { duration: 160, easing: 'ease', id: 'asg-shift' });
            }
        }
        function lift() {
            lifted = true;
            sgClose();
            document.activeElement?.blur?.();
            const r = row.getBoundingClientRect();
            left = r.left; top = r.top;
            home = { list: row.parentElement, next: row.nextElementSibling };
            if (hit.node.items) row.dataset.count = hit.node.items.length === 1 ? '1 Eintrag' : hit.node.items.length + ' Einträge';
            shift(() => {
                row.before(gap);
                row.classList.add('asg-lift');
                Object.assign(row.style, { left: left + 'px', top: top + 'px', width: r.width + 'px' });
                filterBox.append(row);
                gap.style.height = row.offsetHeight + 'px';
            });
            half = row.offsetHeight / 2;
            filterBox.classList.add('asg-sorting');
            mark();
            frame = requestAnimationFrame(step);
        }
        function mark() {
            const target = gap.closest('.asg-group');
            filterBox.querySelectorAll('.asg-group.drop').forEach(g => g !== target && g.classList.remove('drop'));
            target.classList.add('drop');
        }
        function aim() {
            // Innerste Gruppe unter dem Zeiger. Ihr oberer und unterer Rand zählen noch zur Gruppe darüber, damit auch davor und dahinter Platz bleibt.
            const roots = [...filterBox.querySelectorAll('.asg-rule:not(.closed) .asg-group.root')];
            let group = roots.find(r => { const p = place(r); return y >= p.top && y <= p.bottom; }) || roots.find(r => r.contains(gap));
            const all = place(group), px = Math.min(Math.max(x, all.left + 1), all.right - 1);
            for (let next = group; next;) {
                group = next;
                next = rowsOf(listOf(group)).map(groupOf).find(c => {
                    if (!c) return false;
                    const r = place(c);
                    return px >= r.left && px <= r.right && y >= r.top + Edge && y <= r.bottom - Edge;
                });
            }
            const list = listOf(group), rows = rowsOf(list), same = gap.parentElement === list;
            const passed = c => {
                const reach = !same ? 0 : gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING ? half : -half;
                return place(c).middle < y + reach;
            };
            const next = rows.find(c => !passed(c)) || null;
            const now = same ? rows.find(c => gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING) || null : undefined;
            if (next === now) return;
            shift(() => { if (next) next.before(gap); else list.append(gap); });
            mark();
        }
        function step() {
            if (y < 110) scrollBy(0, -9); else if (y > innerHeight - 70) scrollBy(0, 9);
            row.style.transform = `translate(${x - start.clientX}px, ${y - start.clientY}px)`;
            aim();
            frame = requestAnimationFrame(step);
        }
        const move = e => {
            x = e.clientX; y = e.clientY;
            if (!lifted && Math.hypot(x - start.clientX, y - start.clientY) > 4) lift();
        };
        const key = e => { if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); end(false); } };
        const drop = () => end(true), stop = () => end(false);
        const wires = [['pointermove', move], ['pointerup', drop], ['pointercancel', stop], ['lostpointercapture', stop]];
        function end(keep) {
            if (over) return;
            over = true;
            cancelAnimationFrame(frame);
            for (const [kind, fn] of wires) filterBox.removeEventListener(kind, fn);
            document.removeEventListener('keydown', key, true);
            if (!lifted) return;
            if (!keep) shift(() => { if (home.next) home.next.before(gap); else home.list.append(gap); });
            mark();
            const target = find(+gap.parentElement.dataset.items).node, after = rowsOf(gap.parentElement).find(c => gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING);
            const spot = place(gap);
            row.classList.add('asg-settle');
            row.style.transform = `translate(${spot.left - left}px, ${spot.top - top}px)`;
            row.style.width = gap.offsetWidth + 'px';
            setTimeout(() => {
                const from = hit.parent.items.indexOf(hit.node);
                let moved = false;
                if (keep && !contains(hit.node, target._id)) {
                    hit.parent.items.splice(from, 1);
                    const at = after ? target.items.findIndex(n => n._id === +after.dataset.node) : target.items.length;
                    target.items.splice(at, 0, hit.node);
                    // Was bisher ganz vorn stand, hatte noch keine Verknüpfung.
                    if (at > 0 && from === 0) hit.node.join = 'and';
                    moved = target !== hit.parent || at !== from;
                }
                filterBox.classList.remove('asg-sorting');
                renderRules();
                if (moved) changed();
            }, calm ? 0 : 140);
        }
        for (const [kind, fn] of wires) filterBox.addEventListener(kind, fn);
        document.addEventListener('keydown', key, true);
    });

    // ---------------- Vorschau ----------------
    const pv = $('[data-asg-preview]'), pvCount = $('[data-asg-pv-count]'), pvList = $('[data-asg-pv-list]'), pvFoot = $('[data-asg-pv-foot]'), pvQ = $('[data-asg-pv-q]'), pvErr = $('[data-asg-pv-error]');
    const PerPage = 50, Changes = { new: ['ok', 'kommt dazu'], gone: ['bad', 'fällt weg'], moved: ['warn', 'andere Regel'], value: ['info', 'andere Einstellung'] };
    let result = null, page = 0, timer = 0, run = 0;

    function schedulePreview() { clearTimeout(timer); pvCount.textContent = 'wird berechnet …'; timer = setTimeout(preview, 250); }
    async function preview() {
        clearTimeout(timer);
        const mine = ++run;
        pvCount.textContent = 'wird berechnet …';
        const r = await post('Preview', payload(), true).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        if (mine !== run) return result;
        pvErr.hidden = r.ok;
        if (!r.ok) { pvErr.textContent = r.message; pvCount.textContent = '–'; result = null; drawInfo(); return null; }
        result = r;
        pvCount.textContent = `${r.matched} von ${r.total}`;
        page = 0;
        drawInfo(); drawPreview();
        return r;
    }
    const ruleName = id => { const r = rules.find(x => x.id === id); return r ? labelOf(r) : other?.id === id ? 'Sonst' : ''; };
    function diffText(devices) {
        const n = k => devices.filter(d => d.change === k).length, parts = [];
        if (n('new')) parts.push(`${count(n('new'), 'Gerät kommt', 'Geräte kommen')} dazu`);
        if (n('gone')) parts.push(`${count(n('gone'), 'Gerät fällt', 'Geräte fallen')} weg`);
        if (n('moved')) parts.push(`für ${count(n('moved'), 'Gerät', 'Geräte')} gilt eine andere Regel`);
        if (n('value')) parts.push(`für ${count(n('value'), 'Gerät', 'Geräte')} ändern sich Einstellungen`);
        return parts.length > 1 ? `${parts.slice(0, -1).join(', ')} und ${parts.at(-1)}` : parts[0] || '';
    }
    /** Anzahl je Regel, wirkungslose Regeln und Widersprüche. */
    function drawInfo() {
        for (const el of filterBox.querySelectorAll('[data-rule-info]')) {
            const id = el.closest('[data-rule]').dataset.rule, r = result?.rules.find(x => x.id === id), t = rules.find(x => x.id === id) || other;
            const none = !Object.keys(t?.actions || {}).length;
            el.innerHTML = !r ? '' : t === other && none ? '<span class="badge warn">Noch keine Aktion</span>'
                : r.dead === 'none' ? `<span class="badge warn" data-tip="Zurzeit passt kein Gerät, das du sehen darfst">Trifft kein Gerät</span>`
                : r.dead === 'hidden' ? `<span class="badge warn" data-tip="Auf allen passenden Geräten legen Regeln weiter oben schon dasselbe fest">Kommt nie dran</span>`
                : t.off ? '' : `<span class="muted">${count(r.count, 'Gerät', 'Geräte')}</span>`;
        }
        const box = $('[data-asg-warnings]'), list = result?.conflicts || [];
        box.hidden = !list.length;
        box.innerHTML = list.length ? `<strong>${ico(Icons.warn)} ${count(list.length, 'Widerspruch', 'Widersprüche')} mit anderen Zuweisungen</strong><ul>${list.map(c => `<li>${esc(c.kind)}: <a href="${esc(c.href)}">${esc(c.other)}</a> legt für ${count(c.count, 'Gerät', 'Geräte')} etwas anderes fest als ${c.rule ? `„${esc(c.rule)}“` : 'diese Zuweisung'}
            (${esc(c.devices.join(', '))}${c.count > c.devices.length ? ' …' : ''}). Es gilt ${c.wins ? '<strong>diese hier</strong>' : '<strong>die andere</strong>'}: ${esc(c.reason)}.</li>`).join('')}</ul>` : '';
    }
    function drawPreview() {
        const hits = result?.devices || [], t = pvQ.value.trim().toLowerCase();
        const diff = canEdit ? diffText(hits) : '', d = $('[data-asg-pv-diff]');
        d.hidden = !diff; d.textContent = diff ? `Nach dem Speichern: ${diff}.` : '';
        const shown = t ? hits.filter(d => [d.name, d.customer, d.site, ...d.rules.map(ruleName)].some(x => (x || '').toLowerCase().includes(t))) : hits;
        const pages = Math.max(1, Math.ceil(shown.length / PerPage));
        page = Math.min(page, pages - 1);
        const slice = shown.slice(page * PerPage, page * PerPage + PerPage);
        pvList.innerHTML = slice.length ? slice.map(d => deviceLine(d)).join('')
            : `<li class="muted">${hits.length ? 'Kein Treffer passt zur Suche.' : 'Kein Gerät ist betroffen. Prüfe Bedingungen, Kunden und Standorte.'}</li>`;
        pvFoot.innerHTML = shown.length > PerPage
            ? `<span class="muted">${page * PerPage + 1}–${Math.min(shown.length, (page + 1) * PerPage)} von ${shown.length}</span>
               <span class="pager"><button type="button" class="icon-button" data-pg="-1" ${page === 0 ? 'disabled' : ''} aria-label="Zurück">‹</button>
               <span class="pager-num">${page + 1} / ${pages}</span>
               <button type="button" class="icon-button" data-pg="1" ${page >= pages - 1 ? 'disabled' : ''} aria-label="Weiter">›</button></span>` : '';
    }
    function deviceLine(d, why = true) {
        const change = canEdit && Changes[d.change];
        const several = rules.length > 1 || other || rules[0].name;
        return `<li class="${d.change === 'gone' || d.open ? 'dim' : ''}"><span class="asg-dev-ico">${ico(Icons.device)}</span><a href="${esc(d.href)}">${esc(d.name)}</a>
            <span class="muted">${d.customer ? esc([d.customer, d.site].filter(Boolean).join(' · ')) : 'nicht zugeordnet'}</span><span class="asg-dev-tags">
            ${change ? `<span class="badge ${change[0]}">${change[1]}</span>` : ''}${d.open ? '<span class="badge">Noch keine Daten</span>' : ''}
            ${several ? d.rules.map(id => `<button type="button" class="badge brand" data-goto="${esc(id)}">${esc(ruleName(id))}</button>`).join('') : ''}
            ${why ? `<button type="button" class="button small ghost" data-why="${esc(d.id)}">Warum?</button>` : ''}</span></li>`;
    }
    pvFoot.addEventListener('click', e => { const b = e.target.closest('[data-pg]'); if (b) { page += +b.dataset.pg; drawPreview(); } });
    pvQ.addEventListener('input', () => { page = 0; drawPreview(); });
    pvList.addEventListener('click', e => {
        const go = e.target.closest('[data-goto]'), why = e.target.closest('[data-why]');
        if (go) flash(go.dataset.goto); else if (why) testDialog(why.dataset.why);
    });
    $('[data-asg-pv-run]').addEventListener('click', preview);

    // ---------------- Gerät prüfen ----------------
    function testDialog(id = null) {
        const d = document.createElement('dialog');
        d.className = 'modal wide asg-test'; d.dataset.noDirty = '';
        d.innerHTML = `<div class="modal-body"><div class="modal-head"><h2>Gerät prüfen</h2></div><p class="muted">Zeigt, was mit dem Stand im Editor passieren würde. Gespeichert wird dabei nichts.</p>
            <div class="asg-picker" data-device></div><div class="asg-test-result" data-result></div><div class="modal-actions"><button type="button" class="button secondary" data-cancel>Schließen</button></div></div>`;
        document.body.append(d);
        const chosen = new Set(id ? [id] : []), box = d.querySelector('[data-device]'), out = d.querySelector('[data-result]');
        const draw = () => picker(box, data.devices, chosen, { single: true, placeholder: 'Gerät suchen …', onChange() { draw(); check(); } });
        async function check() {
            const device = [...chosen][0];
            if (!device) { out.replaceChildren(); return; }
            out.innerHTML = '<p class="muted">Wird geprüft …</p>';
            const r = await post('Why&device=' + device, payload(), true).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
            if ([...chosen][0] !== device) return;
            out.innerHTML = r.ok ? window.bastionWhy(r.why, { plain: true }) : `<p class="error">${esc(r.message)}</p>`;
        }
        out.addEventListener('click', e => { const a = e.target.closest('a[href*="#regel-"]'); if (a) { e.preventDefault(); d.close(); flash(a.hash.slice(7)); } });
        d.querySelector('[data-cancel]').addEventListener('click', () => d.close());
        d.addEventListener('close', () => d.remove());
        draw();
        d.showModal();
        if (id) check(); else box.querySelector('.asg-picker-input').focus();
    }
    $('[data-asg-test]').addEventListener('click', () => testDialog());

    // ---------------- Verlauf ----------------
    $('[data-asg-history]').addEventListener('click', async () => {
        const list = await fetch(location.pathname + '?handler=Versions', { cache: 'no-store', headers: { Accept: 'application/json' } }).then(r => r.ok && !r.redirected ? r.json() : null, () => null);
        if (!list) { toast('Der Verlauf ließ sich nicht laden.', 'error'); return; }
        const d = document.createElement('dialog');
        d.className = 'modal wide'; d.dataset.noDirty = '';
        d.innerHTML = `<div class="modal-body"><div class="modal-head"><h2>Verlauf</h2></div>${list.length ? `<ul class="asg-versions">${list.map((v, i) => `<li><div><strong>${esc(v.at)} Uhr</strong> <span class="muted">${esc(v.by)}</span>${i === 0 ? ' <span class="badge ok">Gespeichert</span>' : ''}
            <p>${esc(v.summary)}</p></div>${canEdit && v.state && i > 0 ? `<button type="button" class="button small secondary" data-back="${v.id}">Zurückholen</button>` : ''}</li>`).join('')}</ul>` : '<p class="muted">Noch keine Änderung seit der Version 0.70.2.</p>'}
            <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Schließen</button></div></div>`;
        document.body.append(d);
        d.addEventListener('close', () => d.remove());
        d.addEventListener('click', async e => {
            if (e.target.closest('[data-cancel]')) { d.close(); return; }
            const v = list.find(x => String(x.id) === e.target.closest('[data-back]')?.dataset.back);
            if (!v) return;
            if (dirty && !await bastionConfirm('Diese Fassung laden? Was du gerade geändert und noch nicht gespeichert hast, geht dabei verloren.', { ok: 'Laden', danger: true })) return;
            d.close();
            load(v.state); changed();
            toast(`Fassung vom ${v.at} Uhr geladen. Sie gilt erst, wenn du speicherst.`, 'info');
        });
        d.showModal();
    });

    // ---------------- Speichern ----------------
    /** Zeigt, was sich an den Geräten ändert. Ergebnis: null, „save“ oder die Angaben zur Testphase. */
    function saveDialog(devices) {
        const all = devices.filter(d => d.change), max = 100, chosen = new Set();
        return new Promise(done => {
            const d = document.createElement('dialog');
            d.className = 'modal wide asg-save';
            d.innerHTML = `<form method="dialog" class="modal-body"><div class="modal-head"><h2>Änderung speichern</h2></div><p><strong>${esc(diffText(all).replace(/^f/, 'F'))}.</strong></p>
                <ul class="asg-devlist asg-save-list">${all.slice(0, max).map(x => deviceLine(x, false).replaceAll('data-goto', 'disabled data-x')).join('')}${all.length > max ? `<li class="muted">und ${all.length - max} weitere</li>` : ''}</ul>
                ${inPilot ? '<p class="muted">Die Testphase läuft weiter: Auch das gilt erst nur auf den Testgeräten.</p>' : `<div class="bl-choice asg-save-how">
                    <label><input type="radio" name="how" value="now" checked /><span><strong>Sofort für alle</strong><small>Gilt gleich nach dem Speichern</small></span></label>
                    <label><input type="radio" name="how" value="pilot" /><span><strong>Erst auf Testgeräten</strong><small>Nach ein paar Tagen von selbst für alle</small></span></label></div>
                <div data-pilot hidden><div class="asg-field"><span class="asg-label">Testgeräte</span><div class="asg-picker" data-devices></div></div>
                    <label class="field">Danach für alle, nach <span class="asg-days-in"><input type="number" name="days" min="1" max="90" value="3" /> Tagen</span></label></div>`}
                <p class="error" data-error hidden></p>
                <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button">Speichern</button></div></form>`;
            document.body.append(d);
            let out = null;
            const f = d.querySelector('form'), pilot = d.querySelector('[data-pilot]'), box = d.querySelector('[data-devices]');
            const draw = () => picker(box, data.devices, chosen, { placeholder: 'Geräte wählen …', onChange() { draw(); box.querySelector('.asg-picker-input').focus(); } });
            if (box) draw();
            f.addEventListener('change', () => { if (pilot) pilot.hidden = f.elements.how.value !== 'pilot'; });
            d.querySelector('[data-cancel]').addEventListener('click', () => d.close());
            f.addEventListener('submit', e => {
                e.preventDefault();
                if (f.elements.how?.value === 'pilot') {
                    const err = d.querySelector('[data-error]');
                    err.hidden = chosen.size > 0; err.textContent = 'Bitte mindestens ein Testgerät wählen.';
                    if (!chosen.size) return;
                    out = { devices: [...chosen], days: +f.elements.days.value };
                } else out = 'save';
                d.close();
            });
            d.addEventListener('close', () => { d.remove(); done(out); }, { once: true });
            d.showModal();
            d.querySelector('[type=submit]').focus();
        });
    }
    const save = $('[data-asg-save]');
    save?.addEventListener('click', async () => {
        const locked = on => { save.disabled = on; };
        locked(true);
        try {
            const now = await preview();
            if (!now) { toast(pvErr.textContent || 'Die Angaben sind unvollständig.', 'error'); return; }
            let how = 'save';
            if (now.devices.some(d => d.change)) how = await saveDialog(now.devices);
            if (!how) return;
            const body = payload();
            const r = await (how === 'save' ? post('Save', body, true) : post('Pilot', { state: body, ...how }, true)).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
            if (!r.ok) { toast(r.message, 'error'); return; }
            dirty = false;
            draft.saved(body);
            // Verbindungen, Testphase und Verlauf zeigen den gespeicherten Stand.
            try { sessionStorage.setItem('bastion-saved:' + location.pathname, JSON.stringify({ text: r.message, y: scrollY, closed: rules.filter(x => x.closed).map(x => x.id) })); } catch { }
            location.reload();
        } finally { locked(false); }
    });
    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && e.key === 's' && save && !document.querySelector('dialog[open]')) { e.preventDefault(); if (!save.disabled) save.click(); }
    });
    document.querySelectorAll('[data-asg-pilot-end]').forEach(b => b.addEventListener('click', async () => {
        const keep = b.dataset.asgPilotEnd === 'true';
        if (dirty && !await bastionConfirm('Du hast hier noch etwas geändert und nicht gespeichert. Es geht dabei verloren.', { ok: 'Trotzdem weiter', danger: true })) return;
        if (!await bastionConfirm(keep ? 'Die neue Fassung ab sofort auf allen Geräten verwenden?' : 'Die Testphase abbrechen? Die neue Fassung verschwindet und auf den Testgeräten gilt wieder die bisherige.', { ok: keep ? 'Jetzt für alle' : 'Testphase abbrechen', danger: !keep })) return;
        const r = await post('EndPilot', { keep }).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        if (!r.ok) { toast(r.message, 'error'); return; }
        dirty = false; draft.saved();
        try { sessionStorage.setItem('bastion-saved:' + location.pathname, JSON.stringify({ text: r.message })); } catch { }
        location.reload();
    }));

    load(data.state);
    const base = payload();
    let after = null;
    try { after = JSON.parse(sessionStorage.getItem('bastion-saved:' + location.pathname)); sessionStorage.removeItem('bastion-saved:' + location.pathname); } catch { }
    if (after) {
        // Die Meldungen kommen aus dem Rahmen der Seite, der erst danach geladen wird.
        addEventListener('load', () => toast(after.text, 'ok'));
        if (after.closed?.length) { rules.forEach(r => { r.closed = after.closed.includes(r.id); }); renderRules(); }
        if (after.y) requestAnimationFrame(() => scrollTo(0, after.y));
    }
    preview();
    // Vom Gerät aus direkt zur passenden Regel.
    const jump = () => { if (location.hash.startsWith('#regel-')) flash(location.hash.slice(7)); };
    window.addEventListener('hashchange', jump);
    jump();
    if (canEdit) {
        draft = window.bastionDraft({ key: location.pathname, base, isDirty: () => dirty, read: payload, before: editor, apply(d) { load(d); changed(); } });
        draft.offer();
        $('[data-asg-copy]').addEventListener('click', async () => {
            if (dirty && !await bastionConfirm('Kopiert wird der gespeicherte Stand. Was du hier noch nicht gespeichert hast, bleibt als Entwurf bei dieser Zuweisung.', { title: 'Ohne deine Änderungen duplizieren?', ok: 'Duplizieren' })) return;
            const r = await post('Duplicate', { id: data.id }, false, '/assignments').catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
            if (r.ok) location.href = '/assignments/' + r.extra.id; else toast(r.message, 'error');
        });
        $('[data-asg-remove]').addEventListener('click', async () => {
            if (!await remove(data.id, data.state.name)) return;
            dirty = false;
            draft.saved();
            location.replace('/assignments');
        });
    }
})();
