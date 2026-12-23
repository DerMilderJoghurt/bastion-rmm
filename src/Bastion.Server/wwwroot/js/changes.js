// Bastion RMM – Reiter „Änderungen“ auf der Geräteseite (ab 0.68.7).
(() => {
    'use strict';
    const root = document.querySelector('[data-changes]');
    if (!root) return;
    const $ = name => root.querySelector(`[data-ch-${name}]`);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const Areas = { software: 'Software', hardware: 'Hardware', users: 'Benutzer', ip: 'IP-Adresse', os: 'Betriebssystem', bitlocker: 'BitLocker' };
    const Kinds = { add: ['Hinzugefügt', 'ok'], remove: ['Entfernt', 'bad'], change: ['Geändert', 'info'] };
    let items = null, more = false;
    const foot = window.bastionPaging.footerAfter(root.querySelector('.table-scroll'), 'changes', () => render());

    async function load() {
        try {
            const res = await fetch(`${root.dataset.base}?handler=Changes`, { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            ({ items, more } = await res.json());
            render();
        } catch (e) { $('state').textContent = e.message; }
    }
    const cf = window.bastionFilter.attach(root.querySelector('table'), { items: matches, row, change: () => { foot.reset(); render(); } });
    function matches() {
        const area = $('area').value, kind = $('kind').value, q = $('filter').value.trim().toLowerCase();
        return (items || []).filter(i => (!area || i.area === area) && (!kind || i.kind === kind) && (!q || [i.name, i.before, i.after].some(v => v?.toLowerCase().includes(q))));
    }
    function row(i) {
        const tr = el('tr'), what = el('td'), [label, cls] = Kinds[i.kind] || [i.kind, ''];
        what.append(el('span', 'badge ' + cls, label));
        tr.append(el('td', 'nowrap', new Date(i.at).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' })), el('td', '', Areas[i.area] || i.area), what,
            el('td', 'ch-text sw-name', i.name), el('td', 'ch-text muted', i.before || '–'), el('td', 'ch-text', i.after || '–'));
        return tr;
    }
    function render() {
        if (!items) return;
        const list = cf.apply(matches());
        $('title').textContent = `Änderungen (${list.length === items.length ? items.length : `${list.length} von ${items.length}`})`;
        $('state').textContent = more ? 'Nur die neuesten 5.000' : 'Aus dem Vergleich der Inventare, ein Jahr lang (BitLocker unbegrenzt)';
        const rows = foot.slice(list).map(row);
        if (!rows.length) {
            const tr = el('tr'), td = el('td', 'muted', items.length ? 'Nichts passt zum Filter.' : 'Noch keine Änderungen. Bastion vergleicht ab jetzt jedes neue Inventar mit dem vorigen.');
            td.colSpan = 6; tr.append(td); rows.push(tr);
        }
        $('rows').replaceChildren(...rows);
    }
    const again = () => { foot.reset(); render(); };
    $('area').addEventListener('change', again);
    $('kind').addEventListener('change', again);
    $('filter').addEventListener('input', again);
    document.addEventListener('bastion:inventory', e => { e.preventDefault(); if (e.detail.done) load(); });
    load();
})();
