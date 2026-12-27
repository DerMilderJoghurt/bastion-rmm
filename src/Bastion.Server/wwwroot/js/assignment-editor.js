// Editor einer Zuweisung (ab 0.28.0): Bedingungen mit UND und ODER, Gruppen und Ziehen, ab 0.70.2 mehrere Regeln mit „Dann“ und „Sonst“.
(() => {
    'use strict';
    const editor = document.querySelector('[data-asg-editor]');
    if (!editor) return;
    const { post, toast, esc, ico, count, remove, exceptions: exceptionList, split, removeGlobal } = window.bastionAssignments;
    const Icons = {
        plus: 'M12 5v14M5 12h14', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', close: 'M6 6l12 12M18 6L6 18',
        grip: 'M9 5h.01M15 5h.01M9 12h.01M15 12h.01M9 19h.01M15 19h.01', device: 'M3 4h18v12H3zM8 20h8M12 16v4', caret: 'M6 9l6 6 6-6', check: 'M5 12l5 5L20 7',
        more: 'M5 12h.01M12 12h.01M19 12h.01', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', up: 'M12 19V5M6 11l6-6 6 6', down: 'M12 5v14M6 13l6 6 6-6', clock: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7v5l3 2',
        edit: 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01', link: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
    };
    const data = JSON.parse(editor.querySelector('[data-asg-data]').textContent);
    const canEdit = !!data.canEdit, inPilot = !!editor.dataset.pilot;
    const kinds = Object.fromEntries(data.kinds.map(k => [k.key, k]));
    const customers = data.customers;
    const sites = customers.flatMap(c => c.sites.map(s => ({ ...s, sub: c.name })));
    // Wer nur lesen darf, sieht dieselben Felder gesperrt.
    const picker = (box, items, selected, opts) => window.bastionAssignments.picker(box, items, selected, { ...opts, disabled: opts.disabled || !canEdit });
    const tagItems = list => list.map(t => ({ id: t, name: t }));
    const exItems = { device: data.devices, customer: customers, site: sites, tag: tagItems(data.tags), rule: data.rules };
    let dirty = false, draft = null;

    // ---------------- Stand ----------------
    let rules = [], other = null, exceptions = [];
    const newRule = (r = {}) => ({ id: r.id || uuid(), name: r.name || '', off: !!r.off, until: r.until || '', root: prepare(known(r.filter?.items ? structuredClone(r.filter) : emptyGroup())), actions: structuredClone(r.actions || {}), closed: false });
    const state = { customerIds: new Set(), siteIds: new Set(), tags: [], pass: [] };
    const labelOf = r => r.name.trim() || `Regel ${rules.indexOf(r) + 1}`;

    // --- Kopf und Grundfelder ---
    const $ = s => document.querySelector(s);
    const nameIn = $('[data-asg-name]'), prioIn = $('[data-asg-prio]'), typeSel = editor.querySelector('[data-asg-type]'), typeDesc = $('[data-asg-type-desc]'), activeIn = $('[data-asg-active]');
    const allCust = $('[data-asg-allcust]'), allSites = $('[data-asg-allsites]'), custBox = $('[data-asg-customers]'), siteBox = $('[data-asg-sites]'), filterBox = $('[data-asg-filter]'), tagBox = $('[data-asg-tags]'), globalsIn = $('[data-asg-globals]');
    const { nameOf, uuid, prepare, strip, known, emptyGroup, renderGroup, enhance, groupText, sortable } = window.bastionConditions({
        area: filterBox, data, canEdit, emptyText: 'Keine Bedingungen: Die Regel trifft alle Geräte.', roots: () => rules.map(r => r.root), render: renderRules, changed,
    });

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

    sortable(order => { rules.sort((a, b) => order.indexOf(a.id) - order.indexOf(b.id)); renderRules(); changed(); });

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
                const maint = d.querySelector('[data-asg-maint]'), fit = () => d.querySelectorAll('[data-asg-maint-for]').forEach(x => { x.hidden = x.dataset.asgMaintFor !== maint.value; });
                if (maint) { maint.addEventListener('change', fit); fit(); }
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
    async function dropGlobal(e, name) {
        if (!await removeGlobal(e, name)) return;
        data.globals = data.globals.filter(g => g !== e);
        renderExceptions(); schedulePreview();
    }
    function renderExceptions() {
        const globals = globalsIn.checked && !data.isGlobal ? data.globals : [];
        const tally = () => { $('[data-asg-ex-count]').textContent = exceptions.length + globals.length; };
        exceptionList($('[data-asg-exceptions]'), { list: exceptions, items: exItems, globals, canEdit, removeGlobal: data.canGlobals && dropGlobal, onChange(preview) { tally(); changed(preview); } });
        tally();
    }
    globalsIn.addEventListener('change', () => { renderExceptions(); changed(); });

    // ---------------- Vorschau ----------------
    const pv = split(d => deviceLine(d), d => [d.name, d.customer, d.site, ...d.rules.map(ruleName)]);
    const Changes = { new: ['ok', 'kommt dazu'], moved: ['warn', 'andere Regel'], value: ['info', 'andere Einstellung'] };
    let result = null, timer = 0, run = 0;

    function schedulePreview() { clearTimeout(timer); pv.busy(); timer = setTimeout(preview, 250); }
    async function preview() {
        clearTimeout(timer);
        const mine = ++run;
        pv.busy();
        const r = await post('Preview', payload(), true).catch(() => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
        if (mine !== run) return result;
        result = r.ok ? r : null;
        drawInfo();
        if (r.ok) pv.show(r.devices, `${r.matched} von ${r.total}`, 'Kein Gerät ist betroffen. Prüfe Bedingungen, Kunden und Standorte.', canEdit && diffText(r.devices)); else pv.fail(r.message);
        return result;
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
    function deviceLine(d, why = true) {
        const change = canEdit && Changes[d.change];
        const several = rules.length > 1 || other || rules[0].name;
        return `<li class="${d.open && d.change !== 'gone' ? 'dim' : ''}"><span class="asg-dev-ico">${ico(Icons.device)}</span><a href="${esc(d.href)}">${esc(d.name)}</a>
            <span class="muted">${d.customer ? esc([d.customer, d.site].filter(Boolean).join(' · ')) : 'nicht zugeordnet'}</span><span class="asg-dev-tags">
            ${change ? `<span class="badge ${change[0]}">${change[1]}</span>` : ''}${d.open ? '<span class="badge">Noch keine Daten</span>' : ''}
            ${several ? d.rules.map(id => `<button type="button" class="badge brand" data-goto="${esc(id)}">${esc(ruleName(id))}</button>`).join('') : ''}
            ${why ? `<button type="button" class="button small ghost" data-why="${esc(d.id)}">Warum?</button>` : ''}</span></li>`;
    }
    pv.root.addEventListener('click', e => {
        const go = e.target.closest('[data-goto]'), why = e.target.closest('[data-why]');
        if (go) flash(go.dataset.goto); else if (why) testDialog(why.dataset.why);
    });
    pv.run.addEventListener('click', preview);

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
            if (!now) { toast(pv.root.querySelector('[data-pv-error]').textContent || 'Die Angaben sind unvollständig.', 'error'); return; }
            let how = 'save';
            if (!data.template && now.devices.some(d => d.change)) how = await saveDialog(now.devices);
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
        $('[data-asg-template]').addEventListener('click', () => window.bastionSaveTemplate('assignment', data.id, data.state.name, dirty));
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
