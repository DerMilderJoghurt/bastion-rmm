// Bastion RMM – Tabelle der Installations-Tokens: Suche, Sortieren, Seiten.
(() => {
    'use strict';
    const root = document.querySelector('[data-token-table]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const all = [...root.querySelectorAll('[data-tok-rows] tr')];
    let sort = { key: 'expires', dir: -1 }, page = 1;
    const size = () => Number($('[data-tok-size]').value);
    const val = (tr, key) => key === 'uses' ? Number(tr.dataset.uses) : tr.dataset[key] || '';
    function visible() {
        const q = $('[data-tok-search]').value.trim().toLowerCase();
        return all.filter(tr => (!q || ['prefix', 'customer', 'site', 'os', 'status', 'by'].some(k => val(tr, k).toLowerCase().includes(q))));
    }
    const cf = window.bastionFilter.attach(root.querySelector('table'), { items: visible, change: () => { page = 1; render(); } });
    function render() {
        const list = cf.apply(visible()).sort((a, b) => {
            const x = val(a, sort.key), y = val(b, sort.key);
            return (typeof x === 'number' ? x - y : String(x).localeCompare(String(y), 'de', { sensitivity: 'base', numeric: true })) * sort.dir;
        });
        const pages = Math.max(1, Math.ceil(list.length / size()));
        page = Math.min(Math.max(1, page), pages);
        const from = (page - 1) * size();
        const body = $('[data-tok-rows]');
        all.forEach(tr => tr.hidden = true);
        list.slice(from, from + size()).forEach(tr => { tr.hidden = false; body.append(tr); });
        $('[data-tok-range]').textContent = list.length ? `${from + 1}–${Math.min(from + size(), list.length)} von ${list.length}` : '0 von 0';
        $('[data-tok-page]').textContent = `${page} / ${pages}`;
        $('[data-tok-empty]').hidden = list.length > 0;
        root.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === sort.key ? (sort.dir > 0 ? 'asc' : 'desc') : '');
        root.querySelector('[data-page="first"]').disabled = root.querySelector('[data-page="prev"]').disabled = page <= 1;
        root.querySelector('[data-page="last"]').disabled = root.querySelector('[data-page="next"]').disabled = page >= pages;
        return pages;
    }
    root.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
        sort = sort.key === th.dataset.sort ? { key: sort.key, dir: -sort.dir } : { key: th.dataset.sort, dir: th.dataset.sort === 'expires' || th.dataset.sort === 'uses' ? -1 : 1 };
        render();
    }));
    $('[data-tok-search]').addEventListener('input', () => { page = 1; render(); });
    window.bastionPaging.bindSelect($('[data-tok-size]'), 'tokens', () => { page = 1; render(); });
    root.querySelectorAll('[data-page]').forEach(b => b.addEventListener('click', () => {
        page = { first: 1, prev: page - 1, next: page + 1, last: Infinity }[b.dataset.page];
        render();
    }));
    // Mehrfachauswahl (ab 0.38.0): Kästchen, „alle sichtbaren“, gemeinsam widerrufen oder entfernen.
    const boxes = () => [...root.querySelectorAll('[data-tok-sel]')];
    const selAll = $('[data-tok-sel-all]'), bulk = $('[data-tok-bulk]');
    function syncSel() {
        const chosen = boxes().filter(b => b.checked);
        const shown = boxes().filter(b => !b.closest('tr').hidden);
        bulk.hidden = chosen.length === 0;
        $('[data-tok-sel-count]').textContent = `${chosen.length} ausgewählt`;
        const active = chosen.filter(b => b.dataset.active === '1').length, inactive = chosen.length - active;
        const rv = root.querySelector('[data-tok-bulk-op="revoke"]'), del = root.querySelector('[data-tok-bulk-op="delete"]');
        rv.disabled = !active; rv.querySelector('span').textContent = `Widerrufen (${active})`;
        del.disabled = !inactive; del.querySelector('span').textContent = `Entfernen (${inactive})`;
        selAll.checked = shown.length > 0 && shown.every(b => b.checked);
        selAll.indeterminate = !selAll.checked && shown.some(b => b.checked);
        boxes().forEach(b => b.closest('tr').classList.toggle('selected', b.checked));
    }
    root.addEventListener('change', e => { if (e.target.matches('[data-tok-sel]')) syncSel(); });
    selAll.addEventListener('change', () => { boxes().filter(b => !b.closest('tr').hidden).forEach(b => b.checked = selAll.checked); syncSel(); });
    $('[data-tok-sel-clear]').addEventListener('click', () => { boxes().forEach(b => b.checked = false); syncSel(); });
    root.querySelectorAll('[data-tok-bulk-op]').forEach(btn => btn.addEventListener('click', async () => {
        const op = btn.dataset.tokBulkOp;
        const ids = boxes().filter(b => b.checked && (b.dataset.active === '1') === (op === 'revoke')).map(b => b.value);
        if (!ids.length) return;
        const n = ids.length === 1 ? '1 Token' : `${ids.length} Tokens`;
        const ok = await window.bastionConfirm(op === 'revoke'
            ? `${n} widerrufen? Skripte mit diesen Tokens funktionieren danach nicht mehr.`
            : `${n} entfernen?`);
        if (!ok) return;
        const form = document.querySelector('[data-tok-bulk-form]');
        form.querySelector('[name=op]').value = op;
        form.querySelectorAll('[name=ids]').forEach(i => i.remove());
        for (const id of ids) { const i = document.createElement('input'); i.type = 'hidden'; i.name = 'ids'; i.value = id; form.append(i); }
        form.submit();
    }));
    // Klick auf die Zeile (nicht auf Knöpfe) schaltet das Kästchen um.
    root.querySelector('[data-tok-rows]').addEventListener('click', e => {
        if (e.target.closest('button, a, input, form')) return;
        const cb = e.target.closest('tr')?.querySelector('[data-tok-sel]');
        if (cb) { cb.checked = !cb.checked; syncSel(); }
    });
    render();
    syncSel();
})();
