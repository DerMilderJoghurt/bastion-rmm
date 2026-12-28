// Einstellungen → Felder & Tags → Tags (ab 0.71.0): alle Tags mit Farbe und Verwendung, anlegen, umbenennen, vergeben und löschen.
(() => {
    'use strict';
    const table = document.querySelector('[data-tags-table]'), d = document.querySelector('[data-tag-dialog]');
    if (!table) return;
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = p => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${p}" /></svg>`; return x.firstChild; };
    const Icons = { edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', trash: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const Kinds = [['customer', 'Kunden'], ['site', 'Standorte'], ['device', 'Geräte'], ['rule', 'Zuweisungen']];
    const Modes = { here: 'direkt', both: 'direkt, vererbt weiter', pass: 'vererbt nur weiter' };
    const count = (n, one, many) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : many}`;
    const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
    async function get(handler) {
        const r = await fetch('/settings/tags?handler=' + handler, { cache: 'no-store', headers: { Accept: 'application/json' } });
        if (!r.ok || r.redirected) throw new Error(`Fehler ${r.status}`);
        return r.json();
    }
    async function post(handler, body) {
        try {
            const r = await fetch('/settings/tags?handler=' + handler, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(body) });
            return r.ok && !r.redirected ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    const chip = t => { const c = el('span', 'tag tag-chip', el('span', null, t.name)); c.dataset.tagName = t.name; return c; };
    const own = t => t.uses.filter(u => u.mode !== 'inherited');

    // ---- Liste ----
    let tags = [];
    const rows = table.tBodies[0], foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'tags', () => render());
    const filter = window.bastionFilter.attach(table, { items: () => tags, row, change: () => { foot.reset(); render(); } });
    const bulk = window.bastionBulk(table, {
        one: 'Tag', many: 'Tags', need: 'tags.manage.delete', done: load,
        text: list => { const n = list.reduce((s, t) => s + own(t).length, 0); return n ? `Sie werden an ${count(n, 'Stelle', 'Stellen')} entfernt. Das lässt sich nicht rückgängig machen.` : 'Kein Kunde, Standort oder Gerät verwendet sie.'; },
        remove: t => post('Delete', { name: t.name }),
    });
    function cell(t, kind) {
        const all = t.uses.filter(u => u.kind === kind), direct = all.filter(u => u.mode !== 'inherited').length, td = el('td', 'num');
        td.dataset.filter = String(all.length);
        if (!all.length) { td.append(el('span', 'muted', '–')); return td; }
        td.append(el('span', 'count-badge', all.length.toLocaleString(bastionLang.numbers)));
        if (direct !== all.length) td.dataset.tip = `${direct.toLocaleString(bastionLang.numbers)} direkt, ${(all.length - direct).toLocaleString(bastionLang.numbers)} geerbt`;
        return td;
    }
    function row(t) {
        const tr = el('tr'), name = el('td', null, chip(t)), need = el('td'), act = el('td', 'live-actions');
        tr.dataset.rowDetails = '';
        name.dataset.filter = t.name;
        const places = [...new Set(t.locks.map(l => l.name))];
        need.dataset.filter = places.join(', ') || 'nichts';
        need.append(places.length ? el('span', null, places.slice(0, 2).join(', ') + (places.length > 2 ? ` und ${places.length - 2} weitere` : '')) : el('span', 'muted', '–'));
        const edit = el('button', 'icon-button', svg(Icons.edit)), drop = el('button', 'icon-button danger', svg(Icons.trash));
        edit.type = drop.type = 'button'; edit.dataset.tip = 'Bearbeiten'; edit.setAttribute('aria-label', `Tag ${t.name} bearbeiten`); drop.dataset.tip = 'Löschen'; drop.setAttribute('aria-label', `Tag ${t.name} löschen`);
        edit.addEventListener('click', e => { e.stopPropagation(); open(t); }); drop.addEventListener('click', e => { e.stopPropagation(); remove(t); });
        act.append(window.bastionNeed('tags.manage.edit', edit), window.bastionNeed('tags.manage.delete', drop));
        tr.append(t.locks.length ? bulk.cell() : bulk.cell(t.name, t.name, t), name, ...Kinds.map(([k]) => cell(t, k)), need, act);
        tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) details(t); });
        return tr;
    }
    function render() {
        const shown = foot.slice(filter.apply(tags));
        const empty = el('td', 'muted', tags.length ? 'Nichts passt zum Filter.' : 'Noch keine Tags. Lege oben das erste an oder trag eines bei einem Gerät oder Kunden ein.');
        empty.colSpan = 8;
        rows.replaceChildren(...(shown.length ? shown.map(row) : [el('tr', null, empty)]));
        bulk.sync?.();
    }
    async function load() {
        try { tags = (await get('List')).tags; render(); }
        catch (e) { window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error'); }
    }

    // ---- Verwendung ----
    function usage(t) {
        const box = el('div', 'tag-uses');
        for (const [kind, title] of Kinds) {
            const list = t.uses.filter(u => u.kind === kind);
            if (!list.length) continue;
            const ul = el('ul', 'lg-members');
            for (const u of list) {
                const a = el('a', 'plain', u.name);
                a.href = u.href;
                ul.append(el('li', null, el('span', 'lg-name', a, u.sub && el('small', 'muted', u.sub)), el('span', 'muted fine', u.from || Modes[u.mode])));
            }
            box.append(el('h3', null, title + ' ', el('span', 'count-badge', list.length.toLocaleString(bastionLang.numbers))), ul);
        }
        if (t.locks.length) {
            const ul = el('ul', 'lg-members');
            for (const l of t.locks) { const a = l.href ? el('a', 'plain', l.name) : el('span', null, l.name); if (l.href) a.href = l.href; ul.append(el('li', null, el('span', 'lg-name', a), el('span', 'muted fine', l.note))); }
            box.append(el('h3', null, 'Wird gebraucht von'), ul);
        }
        if (t.hidden) box.append(el('p', 'muted fine', `Dazu ${count(t.hidden, 'Stelle', 'Stellen')}, die du nicht sehen darfst.`));
        if (!box.childNodes.length) box.append(el('p', 'muted', 'Dieses Tag verwendet gerade niemand.'));
        return box;
    }
    function dialog(head, content, ...actions) {
        const x = el('dialog', 'modal wide tag-details'), close = el('button', 'icon-button', svg('M6 6l12 12M18 6L6 18'));
        close.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => x.close());
        x.append(el('div', 'modal-body', el('div', 'modal-head', el('h2', null, ...head), close), ...content, el('div', 'modal-actions', ...actions)));
        x.addEventListener('close', () => x.remove());
        document.body.append(x); x.showModal();
        return x;
    }
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; b.addEventListener('click', click); return b; };
    function details(t) {
        const x = dialog(['Tag ', chip(t)], [usage(t)], window.bastionNeed('tags.manage.delete', button('Löschen', 'danger', () => { x.close(); remove(t); })), window.bastionNeed('tags.manage.edit', button('Bearbeiten …', 'secondary', () => { x.close(); open(t); })), button('Schließen', '', () => x.close()));
    }
    /** Vor dem Löschen steht alles da, was das Tag noch hat. */
    function remove(t) {
        const n = own(t).length + t.hidden;
        if (t.locks.length) {
            const x = dialog([chip(t), ' lässt sich noch nicht löschen'], [el('p', null, 'Diese Stellen entscheiden nach dem Tag. Ohne es träfen sie auf einmal andere Geräte. Nimm es dort zuerst heraus.'), usage({ ...t, uses: [], hidden: 0 })], button('Schließen', '', () => x.close()));
            return;
        }
        const ok = button(n ? `Löschen und an ${count(n, 'Stelle', 'Stellen')} entfernen` : 'Löschen', 'danger-solid', async () => {
            ok.disabled = true;
            const r = await post('Delete', { name: t.name });
            window.bastionToast(r.message, r.ok ? 'ok' : 'error');
            if (r.ok) { x.close(); load(); } else ok.disabled = false;
        });
        const x = dialog([chip(t), ' löschen?'], [el('p', null, n ? 'Das Tag verschwindet überall, wo es heute steht. Das lässt sich nicht rückgängig machen.' : 'Kein Kunde, Standort oder Gerät verwendet es.'), n ? usage(t) : ''], button('Abbrechen', 'secondary', () => x.close()), ok);
    }

    // ---- Anlegen und bearbeiten ----
    const form = d.querySelector('form'), F = form.elements, error = d.querySelector('[data-error]');
    let current = null, color = '', targets = [], places = null;
    const syncMode = () => { d.querySelector('[data-tag-mode-field]').hidden = !targets.some(t => t.kind !== 'device'); };
    async function drawTargets() {
        const box = d.querySelector('[data-tag-targets]');
        syncMode();
        if (!places) {
            box.replaceChildren(el('span', 'muted fine', 'Lädt …'));
            try { places = await get('Places'); } catch { box.replaceChildren(el('span', 'muted fine', 'Die Auswahl ließ sich nicht laden.')); return; }
        }
        window.bastionAssignments.exceptions(box, { list: targets, items: places, canEdit: true, notes: false, onChange: syncMode, empty: 'Noch nichts gewählt. Das geht auch später.',
            words: { what: 'Wer soll das Tag bekommen?', remove: 'Entfernen', one: 'Auswahl', many: 'Auswahlen', off: 'Diese Zuweisung ist ausgeschaltet' } });
        // Ein Tag bekommt kein Tag.
        box.querySelector('option[value="tag"]')?.remove();
    }
    function drawColors() { d.querySelector('[data-tag-swatches]').replaceChildren(window.bastionTags.swatches(color, c => { color = c; })); }
    function open(t) {
        current = t; form.reset(); error.hidden = true; color = t?.color || ''; targets = [];
        d.querySelector('h2').textContent = t ? `Tag „${t.name}“ bearbeiten` : 'Neues Tag';
        F.name.value = t?.name || '';
        drawColors(); drawTargets();
        d.showModal(); F.name.focus();
    }
    d.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => d.close()));
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const name = F.name.value.trim(), submit = form.querySelector('[type=submit]');
        error.hidden = true;
        if (!name) { F.name.focus(); return; }
        submit.disabled = true;
        const r = await post('Save', { old: current?.name || null, name, color, mode: F.mode.value, targets: targets.map(({ kind, id }) => ({ kind, id })) });
        submit.disabled = false;
        if (!r.ok) { error.textContent = r.message; error.hidden = false; return; }
        d.close();
        window.bastionToast(r.message, r.warn ? 'warn' : 'ok');
        await window.bastionTags.reload();
        load();
    });
    document.querySelector('[data-tag-new]').addEventListener('click', () => open(null));
    load();
})();
