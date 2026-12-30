// Softwarepakete im Patchmanagement (ab 0.113.0): Liste, Anlegen, Ändern und Löschen.
(() => {
    'use strict';
    const page = document.querySelector('[data-software-sets]');
    if (!page) return;
    const { el, iconButton, field, input, finds } = window.bastionDom, kit = window.bastionPatchKit('/patch-management/software-sets'), { get, post, raw, link, when } = kit;
    const Pen = 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', Bin = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3';
    const table = page.querySelector('table'), body = table.tBodies[0], q = page.querySelector('[data-q]'), sources = JSON.parse(page.dataset.sources).filter(s => !s.set);
    let rows = [], manage = false, asked = new URLSearchParams(location.search).get('open');

    const bulk = page.querySelector('th.sel') ? window.bastionBulk(table, { one: 'Softwarepaket', many: 'Softwarepakete', remove: s => post('Delete', { set: s.id }), done: () => load(), text: () => 'Installierte Programme bleiben auf den Geräten.' }) : null;

    async function load(silent) {
        const r = silent ? await kit.quietly(() => get('List')) : await get('List');
        if (!r) return;
        ({ rows, manage } = r); draw();
        if (asked) { const s = rows.find(x => x.id === asked); asked = null; if (s) edit(s); }
    }
    function draw() {
        const hits = rows.filter(s => finds(`${s.name} ${s.description} ${s.items.map(i => i.name).join(' ')}`, q.value));
        body.replaceChildren(...hits.map(s => {
            const uses = [...s.configs.map(c => el('div', '', link(c.href, c.name), ' ', el('small', 'muted', c.source))), ...s.jobs.map(j => el('div', '', raw('span', '', j), ' ', el('small', 'muted', 'Job'))), ...s.workflows.map(w => el('div', '', raw('span', '', w), ' ', el('small', 'muted', 'Workflow')))];
            const name = raw('button', 'link-button', s.name); name.type = 'button'; name.addEventListener('click', () => edit(s));
            return el('tr', '', bulk && bulk.cell(s.id, s.name, s), el('td', '', name, s.description && raw('small', 'muted block', s.description)), raw('td', '', s.items.map(i => i.name).join(', ')), el('td', '', [...new Set(s.items.map(i => i.own ? 'Eigene Pakete' : i.source || 'Nicht mehr eingerichtet'))].join(', ')),
                el('td', '', ...uses.length ? uses : [el('span', 'muted', s.uses ? 'Für dich nicht zu sehen' : 'Noch nirgends')]), el('td', 'num', String(s.devices)), el('td', 'nowrap', when(s.updated), raw('small', 'muted block', s.updatedBy)),
                el('td', 'live-actions', manage && iconButton(Pen, 'Bearbeiten', () => edit(s)), manage && iconButton(Bin, 'Löschen', () => remove(s), 'danger')));
        }), ...(hits.length ? [] : [(() => { const td = el('td', 'empty-row', rows.length ? 'Nichts gefunden.' : 'Noch kein Softwarepaket.'); td.colSpan = table.tHead.rows[0].cells.length; return el('tr', '', td); })()]));
        bulk?.sync?.();
    }
    async function remove(s) {
        if (!await window.bastionConfirm(`Das Softwarepaket „${s.name}“ wird gelöscht. Installierte Programme bleiben auf den Geräten.`, { ok: 'Löschen', danger: true })) return;
        const r = await post('Delete', { set: s.id }); window.bastionToast(r.message, r.ok ? 'ok' : 'error'); load();
    }
    function edit(s) {
        const f = window.bastionDialog(s ? 'Softwarepaket bearbeiten' : 'Neues Softwarepaket', 'pm-dialog'), error = el('p', 'av-error'); error.hidden = true;
        const name = input(s?.name ?? '', { max: 100, placeholder: 'Zum Beispiel Standardsoftware' }), about = input(s?.description ?? '', { max: 500, placeholder: 'Wofür das Paket gedacht ist' });
        name.translate = about.translate = false;
        const pick = window.bastionPackagePick(sources, s?.items.map(i => ({ id: i.id, name: i.name })) ?? [], { many: true, mixed: true });
        f.content.append(field('Name', name), field('Beschreibung', about), el('div', 'field', el('span', 'field-label', 'Programme'), el('small', 'muted', 'Du kannst Programme aus mehreren Quellen mischen. Es gilt immer die neueste Version. Brauchst du bei einem Programm eine feste Version oder eigene Parameter, trag es in der Konfiguration zusätzlich einzeln ein, das geht vor.'), pick.box), error);
        f.ok.textContent = 'Speichern';
        if (!manage) { f.ok.remove(); f.content.querySelectorAll('input, button').forEach(x => { x.disabled = true; }); return; }
        f.ok.addEventListener('click', async () => {
            const wrong = !name.value.trim() ? 'Bitte einen Namen angeben.' : pick.problem();
            if (wrong) { error.textContent = wrong; error.hidden = false; return; }
            if (s?.uses && !await window.bastionConfirm(`Die Änderung gilt überall, wo „${s.name}“ steckt: ${s.uses === 1 ? '1 Stelle' : s.uses + ' Stellen'}, ${s.devices === 1 ? '1 Gerät' : s.devices + ' Geräte'} über Konfigurationen. Was du herausnimmst, bleibt auf den Geräten installiert.`, 'Speichern')) return;
            f.ok.disabled = true;
            const r = await post('Save', { set: s?.id ?? null, name: name.value, description: about.value, items: JSON.stringify(pick.items()) });
            f.ok.disabled = false;
            if (r.ok) { f.d.close(); window.bastionToast(r.message, 'ok'); load(); } else { error.textContent = r.message; error.hidden = false; }
        });
        name.focus();
    }
    q.addEventListener('input', draw);
    page.querySelector('[data-new]')?.addEventListener('click', () => edit(null));
    load();
    window.bastionFresh.every(() => load(true), { seconds: 30 });
})();
