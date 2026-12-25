// Bastion RMM – Kundenliste (ab 0.40.0): Suche, Tag-Filter, Sortieren, Seiten, Dialog „Kunde anlegen“.
(() => {
    'use strict';
    const dialog = document.querySelector('[data-cust-dialog]');
    document.querySelector('[data-cust-new]')?.addEventListener('click', () => { dialog.showModal(); dialog.querySelector('input').focus(); });
    dialog?.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));

    const root = document.querySelector('[data-cust-table]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const all = [...root.querySelectorAll('[data-cust-rows] tr')];
    const numeric = new Set(['servers', 'workstations', 'network']);
    let sort = { key: 'name', dir: 1 }, page = 1;
    const size = () => Number($('[data-cust-size]').value);
    const val = (tr, k) => numeric.has(k) ? Number(tr.dataset[k]) : (tr.dataset[k] || '');
    function visible() {
        const q = $('[data-cust-search]').value.trim().toLowerCase(), tag = $('[data-cust-tag]').value;
        return all.filter(tr => (!q || ['name', 'number', 'matchcode', 'email', 'phone', 'city', 'tags'].some(k => (tr.dataset[k] || '').toLowerCase().includes(q)))
            && window.bastionPick.has(tag, (tr.dataset.tags || '').split('\n')));
    }
    const cf = window.bastionFilter.attach(root.querySelector('table'), { items: visible, change: () => { page = 1; render(); } });
    function render() {
        const list = cf.apply(visible()).sort((a, b) => {
            const x = val(a, sort.key), y = val(b, sort.key);
            // Leere Werte immer ans Ende.
            if (x === '' && y !== '') return 1;
            if (y === '' && x !== '') return -1;
            return (typeof x === 'number' ? x - y : String(x).localeCompare(String(y), 'de', { sensitivity: 'base', numeric: true })) * sort.dir;
        });
        const pages = Math.max(1, Math.ceil(list.length / size()));
        page = Math.min(Math.max(1, page), pages);
        const from = (page - 1) * size(), body = $('[data-cust-rows]');
        all.forEach(tr => tr.hidden = true);
        list.slice(from, from + size()).forEach(tr => { tr.hidden = false; body.append(tr); });
        $('[data-cust-range]').textContent = list.length ? `${from + 1}–${Math.min(from + size(), list.length)} von ${list.length}` : '0 von 0';
        $('[data-cust-page]').textContent = `${page} / ${pages}`;
        $('[data-cust-empty]').hidden = list.length > 0;
        root.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === sort.key ? (sort.dir > 0 ? 'asc' : 'desc') : '');
        root.querySelector('[data-page="prev"]').disabled = page <= 1;
        root.querySelector('[data-page="next"]').disabled = page >= pages;
        try { sessionStorage.setItem('bastion.customers', JSON.stringify({ q: $('[data-cust-search]').value, tag: $('[data-cust-tag]').value, sort })); } catch { }
    }
    try {
        const s = JSON.parse(sessionStorage.getItem('bastion.customers') || 'null');
        if (s) { $('[data-cust-search]').value = s.q || ''; $('[data-cust-tag]').value = s.tag || ''; if (s.sort) sort = s.sort; }
    } catch { }
    root.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
        const k = th.dataset.sort;
        sort = sort.key === k ? { key: k, dir: -sort.dir } : { key: k, dir: numeric.has(k) ? -1 : 1 };
        render();
    }));
    $('[data-cust-search]').addEventListener('input', () => { page = 1; render(); });
    $('[data-cust-tag]').addEventListener('change', () => { page = 1; render(); });
    window.bastionPaging.bindSelect($('[data-cust-size]'), 'customers', () => { page = 1; render(); });
    root.querySelectorAll('[data-page]').forEach(b => b.addEventListener('click', () => { page += b.dataset.page === 'next' ? 1 : -1; render(); }));
    // Rechtsklick auf eine Zeile, wie in der Geräteliste (ab 0.76.1).
    $('[data-cust-rows]').addEventListener('contextmenu', e => {
        const tr = e.target.closest('tr[data-href]');
        if (!tr || e.shiftKey) return;
        e.preventDefault();
        const { item } = window.bastionMenu, id = tr.dataset.href.split('/').pop();
        window.bastionMenu(e.clientX, e.clientY, tr.dataset.name, [
            item('open', 'M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16', 'Kunde öffnen') + item('tab', 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', 'In neuem Tab öffnen') + window.bastionFavorite.item('customer', id),
        ], act => { if (act === 'favorite') window.bastionFavorite.toggle('customer', id); else if (act === 'tab') window.open(tr.dataset.href, '_blank'); else location.href = tr.dataset.href; });
    });
    render();
})();
