// Liste der Check-Pakete (ab 0.76.0). Der Editor steht in check-package.js.
(() => {
    'use strict';
    const table = document.querySelector('[data-cp-list]');
    if (!table) return;
    const C = window.bastionChecks, body = table.tBodies[0], rows = bastionFresh.list(body, 'tr[data-id]', () => apply()), canEdit = !!table.querySelector('th.sel'), may = what => canEdit && window.bastionMay('checks.edit.' + what);
    const search = document.querySelector('[data-cp-q]'), empty = body.querySelector('[data-cp-empty]'), total = document.querySelector('[data-cp-count]');
    const post = (handler, data) => C.post('/check-packages?handler=' + handler, data);
    const reload = text => { if (text) try { sessionStorage.setItem('bastion-saved:' + location.pathname, text); } catch { } location.reload(); };
    const gone = list => { const devices = list.reduce((n, tr) => Math.max(n, +tr.dataset.devices), 0); return `Die Checks darin verschwinden${devices ? ` von ${devices === 1 ? 'einem Gerät' : `${devices} Geräten`}` : ''}, mit ihrem Verlauf und ihren Alarmen. Abgekoppelte Checks bleiben.`; };

    let views = null;
    function apply() {
        const words = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
        let shown = 0;
        for (const tr of rows) { const hit = words.every(w => tr.dataset.find.includes(w)); tr.hidden = !hit; if (hit) shown++; }
        empty.hidden = shown > 0;
        views?.sync();
        total.textContent = shown === rows.length ? `${shown} ${shown === 1 ? 'Check-Paket' : 'Check-Pakete'}` : `${shown} von ${rows.length}`;
    }
    search.addEventListener('input', apply);

    const actions = {
        open: tr => { location.href = tr.dataset.href; },
        tab: tr => { window.open(tr.dataset.href, '_blank'); },
        copy: async tr => { const r = await post('Duplicate', { id: tr.dataset.id }); if (r.ok) location.href = '/check-packages/' + r.extra.id; else bastionToast(r.message, 'error'); },
        template: tr => window.bastionSaveTemplate('package', tr.dataset.id, tr.dataset.name),
        active: tr => active([tr], tr.dataset.active !== '1'),
        delete: async tr => {
            if (!await bastionConfirm(gone([tr]), { title: `„${tr.dataset.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
            const r = await post('Delete', { ids: tr.dataset.id });
            if (r.ok) reload(r.message); else bastionToast(r.message, 'error');
        },
    };
    async function active(list, on) {
        const r = await post('Active', { ids: list.map(tr => tr.dataset.id).join(','), active: on });
        if (r.ok) reload(r.message); else { bastionToast(r.message, 'error'); for (const tr of list) tr.querySelector('[data-cp-on]').checked = tr.dataset.active === '1'; }
    }
    if (canEdit) {
        const bulk = bastionBulk(table, {
            need: 'checks.edit.packagedelete',
            one: 'Check-Paket', many: 'Check-Pakete', text: gone, final: true, reload: true, remove: tr => post('Delete', { ids: tr.dataset.id }),
            actions: [{ label: 'Aktivieren', need: 'checks.edit.packageswitch', run: list => active(list, true), when: list => list.some(tr => tr.dataset.active !== '1') }, { label: 'Deaktivieren', need: 'checks.edit.packageswitch', run: list => active(list, false), when: list => list.some(tr => tr.dataset.active === '1') }],
        });
        bastionFresh.each(body, 'tr[data-id]', tr => tr.prepend(bulk.cell(tr.dataset.id, tr.dataset.name, tr)));
    }
    table.addEventListener('click', e => { const b = e.target.closest('[data-cp-act]'); if (b) actions[b.dataset.cpAct](b.closest('tr')); });
    table.addEventListener('change', e => { if (e.target.matches('[data-cp-on]')) active([e.target.closest('tr')], e.target.checked); });
    table.addEventListener('contextmenu', e => {
        const tr = e.target.closest('tr[data-id]');
        if (!tr || e.shiftKey) return;
        e.preventDefault();
        const item = window.bastionMenu.item, I = C.Icons;
        window.bastionMenu(e.clientX, e.clientY, tr.dataset.name, [
            item('open', I.box, 'Öffnen') + item('tab', 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', 'In neuem Tab öffnen') + window.bastionFavorite.item('package', tr.dataset.id),
            (may('packages') ? item('copy', I.copy, 'Duplizieren') + item('template', 'M4 4h16v5H4zM4 13h7v7H4zM15 13h5v7h-5z', 'Als Vorlage speichern') : '') + (may('packageswitch') ? item('active', 'M12 3v9M6.500 6.500a8 8 0 1 0 11 0', tr.dataset.active === '1' ? 'Deaktivieren' : 'Aktivieren') : '') + window.bastionShare.item(),
            may('packagedelete') ? item('delete', I.trash, 'Löschen', '', 'danger') : '',
        ], act => act === 'favorite' ? window.bastionFavorite.toggle('package', tr.dataset.id) : act === 'community' ? window.bastionShare('checkpackage', tr.dataset.id, tr.dataset.name) : actions[act](tr));
    });

    const create = document.querySelector('[data-cp-create]');
    document.querySelector('[data-cp-new]')?.addEventListener('click', () => { create.querySelector('form').reset(); create.showModal(); create.querySelector('input').focus(); });
    // Die Vorlage schlägt einen Namen vor, solange keiner eingetippt ist.
    create?.addEventListener('change', e => { const n = create.querySelector('[name=name]'); if (e.target.name === 'template' && (!n.value || n.dataset.auto === n.value)) n.value = n.dataset.auto = e.target.value === 'empty' ? '' : e.target.dataset.label; });
    create?.querySelector('[data-close]').addEventListener('click', () => create.close());
    create?.querySelector('form').addEventListener('submit', async e => {
        e.preventDefault();
        const r = await post('Create', new FormData(e.target));
        if (r.ok) location.href = '/check-packages/' + r.extra.id; else bastionToast(r.message, 'error');
    });

    // ---- Vorlagen ----
    const menu = document.querySelector('[data-cp-views]'), cols = window.bastionFilter.of(table);
    views = window.bastionViews({
        menu, listEl: menu.querySelector('[data-cp-views-list]'), list: JSON.parse(document.getElementById('package-views').textContent || '[]'), url: '/api/me/package-views', token: window.bastionDom.token(),
        state: () => ({ q: search.value.trim(), cols: cols.read() }), full: s => ({ q: '', cols: {}, ...s }),
        apply: s => { search.value = typeof s?.q === 'string' ? s.q : ''; cols.write(s?.cols); apply(); },
    });
    table.addEventListener('bastion:filter', () => views.sync());

    let saved = null;
    try { saved = sessionStorage.getItem('bastion-saved:' + location.pathname); sessionStorage.removeItem('bastion-saved:' + location.pathname); } catch { }
    if (saved) addEventListener('load', () => bastionToast(saved, 'ok'));
    apply();
})();
