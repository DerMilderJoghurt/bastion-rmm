// Editor eines Check-Pakets (ab 0.76.0): „Immer“, dazu „Wenn“, „Sonst wenn“ und „Sonst“ mit denselben Bedingungen wie in den Zuweisungen (conditions.js).
// Gespeichert wird immer das ganze Paket. Ein Check behält dabei seine Kennung, damit sein Verlauf bleibt.
(() => {
    'use strict';
    const editor = document.querySelector('[data-cp-editor]');
    if (!editor) return;
    const $ = s => document.querySelector(s), C = window.bastionChecks, I = C.Icons;
    const { esc, ico, picker, toast, count, exceptions: exceptionList, split, removeGlobal } = window.bastionAssignments;
    const data = JSON.parse($('[data-cp-data]').textContent), sensors = JSON.parse($('[data-cp-sensors]').textContent), canEdit = !!data.canEdit;
    const Paths = { grip: 'M9 5h.01M15 5h.01M9 12h.01M15 12h.01M9 19h.01M15 19h.01', caret: 'M6 9l6 6 6-6', up: 'M12 19V5M6 11l6-6 6 6', down: 'M12 5v14M6 13l6 6 6-6', clock: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7v5l3 2', device: 'M3 4h18v12H3zM8 20h8M12 16v4', move: 'M4 12h14M13 6l6 6-6 6' };
    const area = $('[data-cp-blocks]'), nameIn = $('[data-cp-name]'), aboutIn = $('[data-cp-about]'), activeIn = $('[data-cp-active]'), allIn = $('[data-cp-all]'), globalsIn = $('[data-cp-globals]'), targetBox = $('[data-cp-targets]');
    const { uuid, prepare, strip, known, emptyGroup, renderGroup, enhance, groupText, sortable } = window.bastionConditions({
        area, data, canEdit, emptyText: 'Noch keine Bedingung. Füge mindestens eine hinzu.', roots: () => blocks.map(b => b.root), render, changed,
    });
    const exItems = { device: data.devices, customer: data.customers, site: data.customers.flatMap(c => c.sites.map(s => ({ ...s, sub: c.name }))), tag: data.tags.map(t => ({ id: t, name: t })), rule: data.rules };
    let blocks = [], other = null, checks = [], exceptions = [], targets = new Set(), closed = new Set(), dirty = false, draft = null, result = null;

    // ---------------- Stand ----------------
    const newBlock = (b = {}) => ({ id: b.id || uuid(), name: b.name || '', off: !!b.off, until: b.until || '', root: prepare(known(b.filter?.items ? structuredClone(b.filter) : emptyGroup())) });
    function load(s) {
        nameIn.value = s.name || ''; aboutIn.value = s.description || ''; activeIn.checked = s.enabled !== false; allIn.checked = !!s.everywhere;
        targets = new Set((s.rules || []).filter(id => data.targets.some(t => t.id === id)));
        blocks = (s.branches || []).map(newBlock); other = s.else || null; checks = structuredClone(s.checks || []);
        exceptions = structuredClone(s.exceptions || []); globalsIn.checked = !s.skipGlobals;
        head(); drawTargets(); drawExceptions(); render();
    }
    const payload = () => ({
        name: nameIn.value.trim(), description: aboutIn.value.trim(), enabled: activeIn.checked, everywhere: allIn.checked, rules: [...targets],
        branches: blocks.map(b => ({ id: b.id, name: b.name.trim() || null, off: b.off, until: b.until || null, filter: strip(b.root) })), else: other, checks: checks.map(c => ({ ...c })),
        exceptions: exceptions.map(e => ({ ...e })), skipGlobals: !globalsIn.checked,
    });
    function changed(preview = true) { dirty = true; head(); shorts(); draft?.changed(); if (preview) schedule(); }
    function head() {
        $('[data-cp-title]').textContent = $('[data-cp-crumb]').textContent = nameIn.value.trim() || 'Ohne Namen';
        $('[data-cp-heading]').textContent = `Checks im Paket (${checks.length})`;
    }
    function drawTargets() {
        const links = data.targets.filter(t => targets.has(t.id) && (t.href || t.sub)), box = $('[data-cp-links]');
        targetBox.hidden = box.hidden = allIn.checked;
        box.innerHTML = links.map(t => `${t.href ? `<a href="${esc(t.href)}">${ico('M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5')} ${esc(t.name)}</a>` : esc(t.name)}${t.sub ? ` <span class="badge">${esc(t.sub)}</span>` : ''}`).map(t => `<span>${t}</span>`).join('');
        picker(targetBox, data.targets, targets, { placeholder: 'Zuweisung wählen …', disabled: !canEdit, onChange() { drawTargets(); targetBox.querySelector('.asg-picker-input')?.focus(); changed(); } });
    }
    nameIn.addEventListener('input', () => changed(false));
    aboutIn.addEventListener('input', () => changed(false));
    activeIn.addEventListener('change', () => changed());
    allIn.addEventListener('change', () => { drawTargets(); changed(); });

    // ---------------- Ausnahmen ----------------
    async function dropGlobal(e, name) {
        if (!await removeGlobal(e, name)) return;
        data.globals = data.globals.filter(g => g !== e);
        drawExceptions(); schedule();
    }
    function drawExceptions() {
        const globals = globalsIn.checked ? data.globals : [], tally = () => { $('[data-cp-ex-count]').textContent = exceptions.length + globals.length; };
        exceptionList($('[data-cp-exceptions]'), { list: exceptions, items: exItems, globals, canEdit, removeGlobal: data.canGlobals && dropGlobal, onChange(preview) { tally(); changed(preview); } });
        tally();
    }
    globalsIn.addEventListener('change', () => { drawExceptions(); changed(); });

    // ---------------- Blöcke ----------------
    const german = iso => iso ? iso.split('-').reverse().join('.') : '';
    const kindOf = b => blocks[0] === b ? 'Wenn' : 'Sonst wenn';
    const labelOf = id => { const b = blocks.find(x => x.id === id); return !id ? 'Immer' : b ? b.name.trim() || (blocks[0] === b ? 'Wenn' : `Sonst wenn (${blocks.indexOf(b) + 1}.)`) : 'Sonst'; };
    const inBlock = id => checks.filter(c => (c.branch || null) === id);

    const toggle = (key, text, on, usable, tip) => `<label class="asg-switch small cp-switch" data-tip="${esc(tip)}">${text}<input type="checkbox" role="switch" data-check-set="${key}" ${on ? 'checked' : ''} ${canEdit && usable ? '' : 'disabled'} /><span class="asg-switch-track"></span></label>`;
    // „Freigegeben“ heißt bei Druckern auf Englisch etwas anderes.
    const released = bastionSay('Freigegeben (Check)').replace(' (Check)', '');
    function renderCheck(c) {
        const s = sensors.find(x => x.id === c.sensor), subject = s?.subject && c.settings?.[s.subject];
        const limits = !s ? '' : s.limits.filter(l => c.limits?.[l.key] != null).map(l => `<span class="cp-limit ${l.level}" data-tip="${esc(l.label)}">${l.below ? '≤' : '≥'} ${esc(C.number(c.limits[l.key], c.limits[l.key] % 1 ? 1 : 0))} ${esc(s.values.find(v => v.key === l.value)?.unit || '')}</span>`).join('');
        return `<li class="cp-check ${c.enabled && c.rollout !== false ? '' : 'off'}" id="check-${esc(c.id)}" data-check="${esc(c.id)}">
            <span class="ck-ico">${ico(s?.icon || I.check)}</span>
            <button type="button" class="cp-name" data-check-do="edit" ${s && canEdit ? '' : 'disabled'}><strong>${esc(c.name)}</strong><small class="muted">${esc([s?.title || c.sensor, subject].filter(Boolean).join(' · '))}</small></button>
            ${s ? '' : '<span class="badge bad">Sensor fehlt</span>'}${c.silent ? '<span class="badge outline">Ohne Alarm</span>' : ''}
            <span class="cp-limits">${limits}</span><span class="muted fine nowrap">${bastionSay(C.rhythm(c))}</span>
            ${toggle('rollout', 'Ausrollen', c.rollout !== false, true, 'An: Der Check kommt auf alle passenden Geräte.\nAus: Er wird von allen Geräten entfernt und bleibt nur hier im Paket stehen. Der bisherige Verlauf ist wieder da, wenn du ihn erneut ausrollst.')}
            ${toggle('enabled', released, c.enabled, c.rollout !== false, 'An: Der Check läuft auf den Geräten.\nAus: Er liegt dort und ist zu sehen, misst aber nicht und löst keinen Alarm aus.')}
            ${canEdit ? `<button type="button" class="icon-button" data-check-do="menu" aria-label="Weitere Aktionen" data-tip="Weitere Aktionen">${ico(I.more)}</button>` : ''}</li>`;
    }
    function renderChecks(id) {
        const list = inBlock(id);
        return `<div class="cp-checks">${list.length ? `<ul>${list.map(renderCheck).join('')}</ul>` : `<p class="muted fine asg-empty">${id ? 'Noch kein Check. Geräte, für die dieser Block gilt, bekommen nur die unter „Immer“.' : 'Noch kein Check.'}</p>`}
            ${canEdit ? `<button type="button" class="button small asg-add" data-add-check>${ico(I.plus)} Check hinzufügen</button>` : ''}</div>`;
    }
    const then = id => `<div class="asg-then"><div class="asg-join"><span class="asg-if then">Dann</span></div><div class="asg-then-body">${renderChecks(id)}</div></div>`;
    const info = '<span class="asg-rule-info" data-rule-info></span>';
    function renderAlways() {
        return `<section class="card asg-rule cp-always" id="block-always" data-rule=""><header class="asg-rule-head"><strong class="asg-else-name">Immer</strong><span class="muted cp-grow">läuft auf jedem Gerät mit diesem Paket</span>${info}</header>
            <div class="asg-rule-body">${renderChecks(null)}</div></section>`;
    }
    function renderBlock(b, i) {
        const expired = b.until && b.until < data.today, shut = closed.has(b.id);
        const more = canEdit ? `<details class="menu"><summary class="icon-button" aria-label="Weitere Aktionen" data-tip="Weitere Aktionen">${ico(I.more)}</summary><div class="menu-list">
                <button type="button" class="menu-item" data-rule-do="until">${ico(Paths.clock)} ${b.until ? 'Ablaufdatum ändern …' : 'Zeitlich begrenzen …'}</button>
                <button type="button" class="menu-item" data-rule-do="copy">${ico(I.copy)} Duplizieren</button>
                <button type="button" class="menu-item" data-rule-do="up" ${i === 0 ? 'disabled' : ''}>${ico(Paths.up)} Nach oben</button>
                <button type="button" class="menu-item" data-rule-do="down" ${i === blocks.length - 1 ? 'disabled' : ''}>${ico(Paths.down)} Nach unten</button>
                <button type="button" class="menu-item danger" data-rule-do="delete">${ico(I.trash)} Löschen</button></div></details>` : '';
        return `<section class="card asg-rule ${b.off || expired ? 'off' : ''} ${shut ? 'closed' : ''}" id="block-${esc(b.id)}" data-rule="${esc(b.id)}">
            <header class="asg-rule-head">
                ${canEdit ? `<span class="asg-grip" data-rule-grip title="Ziehen ändert die Reihenfolge">${ico(Paths.grip)}</span>` : ''}
                <button type="button" class="icon-button asg-fold" data-rule-do="fold" aria-expanded="${!shut}" aria-label="Auf- oder zuklappen">${ico(Paths.caret)}</button>
                <span class="badge brand cp-kind">${kindOf(b)}</span>
                <input type="text" class="asg-rule-name" maxlength="100" value="${esc(b.name)}" placeholder="Name, zum Beispiel Server" aria-label="Name des Blocks" ${canEdit ? '' : 'disabled'} />
                ${info}
                ${b.until ? `<button type="button" class="badge ${expired ? 'bad' : 'warn'}" data-rule-do="until" ${canEdit ? '' : 'disabled'}>${expired ? `Abgelaufen am ${german(b.until)}` : `Gilt bis ${german(b.until)}`}</button>` : ''}
                ${b.off ? '<span class="badge">Ausgeschaltet</span>' : ''}
                <label class="asg-switch" data-tip="${b.off ? 'Block einschalten' : 'Block ausschalten, er bleibt stehen'}"><input type="checkbox" role="switch" data-rule-on aria-label="Block ein- oder ausschalten" ${b.off ? '' : 'checked'} ${canEdit ? '' : 'disabled'} /><span class="asg-switch-track"></span></label>
                ${more}
            </header>
            <p class="asg-rule-short muted"></p>
            <div class="asg-rule-body">${renderGroup(b.root, true)}${then(b.id)}</div></section>`;
    }
    function renderElse() {
        return `<section class="card asg-rule asg-else" id="block-${esc(other)}" data-rule="${esc(other)}"><header class="asg-rule-head"><strong class="asg-else-name">Sonst</strong><span class="muted">Geräte mit diesem Paket, auf die kein Block darüber zutrifft</span>${info}
            ${canEdit ? `<button type="button" class="icon-button danger" data-rule-do="delete-else" data-tip="„Sonst“ entfernen">${ico(I.trash)}</button>` : ''}</header><div class="asg-rule-body">${renderChecks(other)}</div></section>`;
    }
    function render() {
        area.innerHTML = renderAlways() + blocks.map(renderBlock).join('') + (other ? renderElse() : '');
        const addElse = $('[data-cp-add="else"]'), label = $('[data-cp-add-label]');
        if (addElse) { addElse.hidden = !blocks.length || !!other; label.textContent = blocks.length ? '„Sonst wenn“ hinzufügen' : '„Wenn“ hinzufügen'; }
        enhance(); shorts(); infos();
    }
    /** Zugeklappt steht der Block in einem Satz da. */
    function shorts() {
        for (const b of blocks) {
            const list = inBlock(b.id), p = area.querySelector(`[data-rule="${b.id}"] .asg-rule-short`), when = groupText(b.root.items);
            if (p) p.textContent = `${kindOf(b)} ${when || '…'}, dann ${list.length ? list.map(c => c.name).join(', ') : 'kein eigener Check'}.`;
        }
    }
    function infos() {
        for (const el of area.querySelectorAll('[data-rule-info]')) {
            const id = el.closest('[data-rule]').dataset.rule, n = !result ? null : id ? result.blocks.find(b => b.id === id)?.count || 0 : result.total, b = blocks.find(x => x.id === id);
            el.innerHTML = n == null || b?.off || !n && location.pathname.includes('/template/') ? '' : n ? `<span class="muted">${count(n, 'Gerät', 'Geräte')}</span>` : `<span class="badge warn">Trifft kein Gerät</span>`;
        }
    }
    function flash(id) {
        const el = document.getElementById(id);
        if (!el) return;
        el.scrollIntoView({ block: el.offsetHeight > innerHeight * .7 ? 'start' : 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
        el.classList.remove('flash'); void el.offsetWidth; el.classList.add('flash');
    }
    const without = list => list.length ? `Darin ${list.length === 1 ? 'steckt ein Check' : `stecken ${list.length} Checks`}. Beim Speichern ${list.length === 1 ? 'verschwindet er' : 'verschwinden sie'} mit Verlauf und Alarmen von den Geräten.` : 'Das gilt, sobald du speicherst.';

    area.addEventListener('input', e => { if (e.target.matches('.asg-rule-name')) { blocks.find(b => b.id === e.target.closest('[data-rule]').dataset.rule).name = e.target.value; changed(false); } });
    area.addEventListener('change', e => {
        if (e.target.matches('[data-rule-on]')) { const b = blocks.find(x => x.id === e.target.closest('[data-rule]').dataset.rule); b.off = !e.target.checked; render(); changed(); area.querySelector(`[data-rule="${b.id}"] [data-rule-on]`).focus(); }
        else if (e.target.matches('[data-check-set]')) { const c = checkOf(e.target), key = e.target.dataset.checkSet; c[key] = e.target.checked; render(); changed(); area.querySelector(`[data-check="${c.id}"] [data-check-set="${key}"]`).focus(); }
    });
    area.addEventListener('click', async e => {
        const act = e.target.closest('[data-rule-do]'), add = e.target.closest('[data-add-check]'), check = e.target.closest('[data-check-do]');
        if (add) return addCheck(add.closest('[data-rule]').dataset.rule || null);
        if (check && !check.disabled) return check.dataset.checkDo === 'edit' ? editCheck(checkOf(check)) : checkMenu(checkOf(check), check.getBoundingClientRect().right - 250, check.getBoundingClientRect().bottom + 4);
        if (!act || act.disabled) return;
        const what = act.dataset.ruleDo, b = blocks.find(x => x.id === act.closest('[data-rule]').dataset.rule), i = blocks.indexOf(b);
        if (what === 'fold') { if (!closed.delete(b.id)) closed.add(b.id); render(); area.querySelector(`[data-rule="${b.id}"] [data-rule-do="fold"]`).focus(); return; }
        if (!canEdit) return;
        if (what === 'delete-else') {
            if (!await bastionConfirm(without(inBlock(other)), { title: '„Sonst“ entfernen?', ok: 'Entfernen', danger: true })) return;
            checks = checks.filter(c => c.branch !== other); other = null;
        } else if (what === 'delete') {
            // „Sonst“ ohne „Wenn“ gibt es nicht.
            const last = blocks.length === 1 && other, lost = [...inBlock(b.id), ...(last ? inBlock(other) : [])];
            if (!await bastionConfirm((last ? '„Sonst“ fällt mit weg, weil es ohne „Wenn“ nichts bedeutet. ' : '') + without(lost), { title: `„${labelOf(b.id)}“ löschen?`, ok: 'Löschen', danger: true })) return;
            checks = checks.filter(c => !lost.includes(c)); blocks.splice(i, 1); if (last) other = null;
        } else if (what === 'copy') {
            const copy = newBlock({ name: b.name ? `${b.name} (Kopie)` : '', off: b.off, until: b.until, filter: strip(b.root) });
            blocks.splice(i + 1, 0, copy); checks.push(...inBlock(b.id).map(c => ({ ...structuredClone(c), id: uuid(), branch: copy.id })));
            render(); changed(); flash('block-' + copy.id); return;
        } else if (what === 'up' || what === 'down') { blocks.splice(i, 1); blocks.splice(i + (what === 'up' ? -1 : 1), 0, b); }
        else if (what === 'until') { untilDialog(b); return; }
        render(); changed();
    });
    // Rechtsklick auf einen Check: dasselbe Menü wie hinter „…“ (ab 0.106.0).
    if (canEdit) area.addEventListener('contextmenu', e => {
        const row = e.target.closest('[data-check]');
        if (!row || e.shiftKey) return;
        e.preventDefault(); checkMenu(checkOf(row), e.clientX, e.clientY);
    });
    sortable(order => { blocks.sort((a, b) => order.indexOf(a.id) - order.indexOf(b.id)); render(); changed(); });
    bastionFresh.each('[data-cp-add]', btn => btn.addEventListener('click', () => {
        const id = btn.dataset.cpAdd === 'else' ? (other = uuid()) : (blocks.push(newBlock()), blocks.at(-1).id);
        render(); changed(); flash('block-' + id);
        area.querySelector(`[data-rule="${id}"] .asg-rule-name`)?.focus({ preventScroll: true });
    }));
    function untilDialog(b) {
        const { el, button, input } = window.bastionDom, day = input(b.until, { type: 'date' }), set = v => { b.until = v; d.close(); render(); changed(); };
        day.min = data.today; day.required = true;
        const f = el('form', null, el('p', null, 'Der Block gilt bis zum Ende dieses Tages. Danach bleibt er stehen und ist als abgelaufen gekennzeichnet.'), el('label', 'field', 'Letzter Tag', day),
            el('div', 'modal-actions', b.until && button('Begrenzung aufheben', 'secondary', () => set('')), el('span', 'remote-spacer'), button('Abbrechen', 'secondary', () => d.close()), Object.assign(button('Übernehmen'), { type: 'submit' })));
        f.addEventListener('submit', e => { e.preventDefault(); set(day.value); });
        const d = C.dialog('', C.head('Zeitlich begrenzen', () => d.close()), f);
    }

    // ---------------- Checks ----------------
    const checkOf = el => checks.find(c => c.id === el.closest('[data-check]').dataset.check);
    const later = 'Das gilt, sobald du das Paket speicherst.';
    /** Neu eingegebene Kennwörter verschlüsselt der Server sofort. So steht im Paket und im Entwurf nie eines im Klartext. */
    async function sealed(v) {
        if (!sensors.find(s => s.id === v.sensor)?.fields.some(f => f.secret && v.settings[f.key])) return { ok: true, values: v };
        const r = await C.post(location.pathname + '?handler=Seal', v, true);
        return r.ok ? { ok: true, values: { ...v, settings: r.settings } } : r;
    }
    function addCheck(branch) {
        C.pick(sensors, JSON.parse($('[data-cp-plans]').textContent), sensor => C.form({
            title: 'Neuer Check', sensor, check: null, note: window.bastionDom.el('p', 'muted fine', `${bastionSay('Läuft bei:')} ${labelOf(branch)}. ${bastionSay(later)}`), ok: 'Hinzufügen',
            save: async v => { const r = await sealed(v); if (!r.ok) return r; const c = { ...r.values, id: uuid(), branch }; checks.push(c); render(); changed(); setTimeout(() => flash('check-' + c.id)); return { ok: true }; },
        }));
    }
    function editCheck(c) {
        C.form({
            title: c.name, sensor: sensors.find(s => s.id === c.sensor), check: c, note: window.bastionDom.el('p', 'muted fine', later), ok: 'Übernehmen',
            save: async v => { const r = await sealed(v); if (!r.ok) return r; Object.assign(c, r.values, { id: c.id, branch: c.branch, enabled: c.enabled, rollout: c.rollout }); render(); changed(); return { ok: true }; },
        });
    }
    function checkMenu(c, x, y) {
        const item = window.bastionMenu.item, mine = inBlock(c.branch || null), i = mine.indexOf(c);
        const places = [null, ...blocks.map(b => b.id), ...(other ? [other] : [])].filter(id => id !== (c.branch || null));
        window.bastionMenu(x, y, c.name, [
            (sensors.some(s => s.id === c.sensor) ? item('edit', I.edit, 'Bearbeiten') : '') + item('copy', I.copy, 'Duplizieren') + (i > 0 ? item('up', Paths.up, 'Nach oben') : '') + (i < mine.length - 1 ? item('down', Paths.down, 'Nach unten') : ''),
            places.map(id => item('to:' + (id || ''), Paths.move, `Verschieben nach „${labelOf(id)}“`)).join(''),
            item('delete', I.trash, 'Löschen', '', 'danger'),
        ], async what => {
            if (what === 'edit') return editCheck(c);
            if (what === 'copy') { const copy = { ...structuredClone(c), id: uuid(), name: `${c.name} (Kopie)`.slice(0, 100) }; checks.splice(checks.indexOf(c) + 1, 0, copy); render(); changed(); return flash('check-' + copy.id); }
            if (what.startsWith('to:')) { c.branch = what.slice(3) || null; checks.splice(checks.indexOf(c), 1); checks.push(c); }
            else if (what === 'delete') { if (!await bastionConfirm('Beim Speichern verschwindet er mit Verlauf und Alarmen von allen Geräten.', { title: `„${c.name}“ löschen?`, ok: 'Löschen', danger: true })) return; checks.splice(checks.indexOf(c), 1); }
            else { const swap = mine[i + (what === 'up' ? -1 : 1)], a = checks.indexOf(c), b = checks.indexOf(swap); [checks[a], checks[b]] = [checks[b], checks[a]]; }
            render(); changed();
            if (what !== 'delete') flash('check-' + c.id);
        });
    }

    // ---------------- Geräte ----------------
    const pv = split(d => `<li><span class="asg-dev-ico">${ico(Paths.device)}</span><a href="/devices/${esc(d.id)}?tab=checks">${esc(d.name)}</a> <span class="muted">${d.customer ? esc(d.customer) : 'nicht zugeordnet'}</span>
            <span class="asg-dev-tags">${d.change === 'new' && canEdit ? '<span class="badge ok">kommt dazu</span>' : ''}${d.none ? '<span class="badge warn" data-tip="Der kleine Agent für OPNsense, NAS und andere misst Checks ab Version 0.86.0.">ohne Checks</span>' : d.old ? '<span class="badge warn" data-tip="Checks laufen erst nach dem Update des Agents">Agent zu alt</span>' : ''}${d.block ? `<button type="button" class="badge brand" data-goto="${esc(d.block)}">${esc(labelOf(d.block))}</button>` : blocks.length ? '<span class="badge">Nur „Immer“</span>' : ''}</span></li>`, d => [d.name, d.customer, d.block && labelOf(d.block), d.by]);
    let timer = 0, run = 0;
    function schedule() { clearTimeout(timer); pv.busy(); timer = setTimeout(preview, 300); }
    async function preview() {
        clearTimeout(timer);
        const mine = ++run, r = await C.post(location.pathname + '?handler=Preview', payload(), true);
        if (mine !== run) return;
        result = r.ok ? r : null; tiles(); infos();
        if (!r.ok) { pv.fail(r.message); return; }
        const n = change => r.devices.filter(d => d.change === change).length, more = n('new'), gone = n('gone');
        pv.show(r.devices, r.total, allIn.checked || targets.size ? 'Zurzeit passt kein Gerät.' : 'Noch keine Zuweisung gewählt, deshalb bekommt kein Gerät dieses Paket.',
            canEdit && [more && `${count(more, 'Gerät kommt', 'Geräte kommen')} dazu`, gone && `${count(gone, 'Gerät fällt', 'Geräte fallen')} weg`].filter(Boolean).join(' und '));
    }
    function tiles() {
        $('[data-cp-exempt]').textContent = result?.exempt ? `${count(result.exempt, 'Gerät', 'Geräte')} ausgenommen` : '';
        for (const t of document.querySelectorAll('[data-cp-tile]')) t.textContent = result ? C.number(result[t.dataset.cpTile], 0) : '–';
        $('[data-cp-tile="next"]').classList.toggle('differs', !!result && result.next !== result.now);
    }
    pv.run.addEventListener('click', () => { pv.busy(); preview(); });
    pv.root.addEventListener('click', e => { const b = e.target.closest('[data-goto]'); if (b) flash('block-' + b.dataset.goto); });

    // ---------------- Neue Zuweisung ----------------
    const fresh = $('[data-cp-assign-new]');
    $('[data-cp-assign]')?.addEventListener('click', () => { const f = fresh.querySelector('form'); f.reset(); f.elements.name.value = nameIn.value.trim(); fresh.showModal(); f.elements.name.select(); });
    fresh?.querySelector('[data-close]').addEventListener('click', () => fresh.close());
    fresh?.querySelector('form').addEventListener('submit', async e => {
        e.preventDefault();
        const f = e.target, r = await C.post(location.pathname + '?handler=Assignment', { name: f.elements.name.value, template: f.elements.template.value }, true);
        if (!r.ok) { toast(r.message, 'error'); return; }
        fresh.close(); data.targets.push(r.target); targets.add(r.target.id); allIn.checked = false;
        drawTargets(); changed();
        toast('Zuweisung angelegt, noch inaktiv. Speichere das Paket und schalte sie dann über den Link ein.', 'ok');
    });

    // ---------------- Speichern ----------------
    const save = $('[data-cp-save]'), note = 'bastion-saved:' + location.pathname;
    save?.addEventListener('click', async () => {
        save.disabled = true;
        const body = payload(), r = await C.post(location.pathname + '?handler=Save', body, true);
        save.disabled = false;
        if (!r.ok) { toast(r.message, 'error'); return; }
        dirty = false; draft.saved(body);
        try { sessionStorage.setItem(note, JSON.stringify({ text: r.message, y: scrollY, closed: [...closed] })); } catch { }
        location.reload();
    });
    document.addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && e.key === 's' && save && !document.querySelector('dialog[open]')) { e.preventDefault(); if (!save.disabled) save.click(); } });
    $('[data-cp-template]')?.addEventListener('click', () => window.bastionSaveTemplate('package', data.id, data.state.name, dirty));
    $('[data-cp-copy]')?.addEventListener('click', async () => {
        if (dirty && !await bastionConfirm('Kopiert wird der gespeicherte Stand. Was du hier noch nicht gespeichert hast, bleibt als Entwurf bei diesem Paket.', { title: 'Ohne deine Änderungen duplizieren?', ok: 'Duplizieren' })) return;
        const r = await C.post('/check-packages?handler=Duplicate', { id: data.id });
        if (r.ok) location.href = '/check-packages/' + r.extra.id; else toast(r.message, 'error');
    });
    $('[data-cp-remove]')?.addEventListener('click', async () => {
        if (!await bastionConfirm(`Die Checks darin verschwinden${result?.now ? ` von ${result.now === 1 ? 'einem Gerät' : `${result.now} Geräten`}` : ''}, mit ihrem Verlauf und ihren Alarmen. Abgekoppelte Checks bleiben.`, { title: `„${data.state.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
        const r = await C.post('/check-packages?handler=Delete', { ids: data.id });
        if (!r.ok) { toast(r.message, 'error'); return; }
        dirty = false; draft?.saved();
        try { sessionStorage.setItem('bastion-saved:/check-packages', r.message); } catch { }
        location.replace('/check-packages');
    });

    let after = null;
    try { after = JSON.parse(sessionStorage.getItem(note)); sessionStorage.removeItem(note); } catch { }
    if (after) closed = new Set(after.closed);
    load(data.state);
    if (canEdit) { draft = window.bastionDraft({ key: location.pathname, base: payload(), isDirty: () => dirty, read: payload, before: editor, apply(d) { load(d); changed(); } }); draft.offer(); }
    preview();
    if (after) addEventListener('load', () => { toast(after.text, 'ok'); scrollTo(0, after.y); });
    const jump = () => { if (location.hash.startsWith('#check-')) { const c = checks.find(x => '#check-' + x.id === location.hash); if (c?.branch && closed.delete(c.branch)) render(); flash(location.hash.slice(1)); } };
    addEventListener('hashchange', jump);
    if (!after) jump();
})();
