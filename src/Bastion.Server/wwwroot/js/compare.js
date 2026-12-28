// Seite „Geräte vergleichen“ (ab 0.78.0): Software, Dienste und Einstellungen zweier Geräte nebeneinander.
(() => {
    'use strict';
    const root = document.querySelector('[data-cmp]');
    if (!root) return;
    const { el } = window.bastionDom, $ = s => root.querySelector(s), form = $('[data-cmp-form]'), [a, b] = [form.elements.a, form.elements.b];
    const data = JSON.parse(document.getElementById('cmp-data').textContent);

    const go = () => { if (a.value && b.value) location.href = '/devices/compare?' + new URLSearchParams({ a: a.value, b: b.value }) + location.hash; };
    form.addEventListener('change', go);
    $('[data-cmp-swap]').addEventListener('click', () => {
        const old = a.value; a.value = b.value; b.value = old;
        for (const s of [a, b]) s.dispatchEvent(new Event('change', { bubbles: true }));
    });
    if (!data.a) return;

    const States = { same: ['Gleich', 'ok'], differs: ['Verschieden', 'warn'], a: ['Nur links', 'info'], b: ['Nur rechts', 'info'], own: ['Kennung', ''] };
    const Orders = { differs: 0, a: 1, b: 2, own: 3, same: 4 };
    const parts = new Map(data.parts.map(p => [p.key, p])), search = $('[data-cmp-search]'), diff = $('[data-cmp-diff]');
    const name = r => r.entry ?? r.fact ?? '', state = r => r.own ? 'own' : r.same ? 'same' : r.a === null ? 'b' : r.b === null ? 'a' : 'differs';
    function prepare() { for (const p of parts.values()) {
        for (const r of p.rows) r.state = state(r);
        // Bei den Einstellungen bleibt die Reihenfolge der Bereiche, sonst zuerst, was verschieden ist.
        if (p.key !== 'settings') p.rows.sort((x, y) => Orders[x.state] - Orders[y.state] || name(x).localeCompare(name(y), bastionLang.dates, { sensitivity: 'base', numeric: true }));
        p.different = p.rows.filter(r => !r.same).length;
        const count = $(`[data-cmp-part="${p.key}"] [data-cmp-count]`);
        count.textContent = p.missing ? '' : p.different;
    } }
    prepare();
    bastionFresh.data('#cmp-data', d => { if (!d.a) return; parts.clear(); for (const p of d.parts) parts.set(p.key, p); prepare(); render(); });
    let part = parts.has(location.hash.slice(1)) ? location.hash.slice(1) : 'software';

    const value = text => text === null ? el('span', 'muted', '–') : el('div', 'cmp-value', ...text.split('\n').map(t => el('span', null, t)));
    const line = r => el('tr', r.same ? null : 'cmp-other', el('td', null, el('strong', null, name(r))), el('td', 'muted', r.group), el('td', null, value(r.a)), el('td', null, value(r.b)),
        el('td', null, el('span', 'badge ' + States[r.state][1], States[r.state][0])));
    const found = () => {
        const q = search.value.trim().toLowerCase();
        return parts.get(part).rows.filter(r => (!diff.checked || !r.same) && (!q || [name(r), r.group, r.a, r.b].some(v => v && v.toLowerCase().includes(q))));
    };
    const tables = {};
    for (const host of root.querySelectorAll('[data-cmp-table]')) {
        const table = host.querySelector('table'), key = host.dataset.cmpTable;
        tables[key] = { host, body: table.tBodies[0], filter: window.bastionFilter.attach(table, { items: () => key === part ? found() : [], row: line, change: () => render() }) };
    }
    function render() {
        const p = parts.get(part), t = tables[part];
        for (const [key, x] of Object.entries(tables)) x.host.hidden = key !== part;
        for (const x of root.querySelectorAll('[data-cmp-part]')) x.setAttribute('aria-pressed', x.dataset.cmpPart === part);
        const rows = found();
        t.filter.refresh();
        const shown = t.filter.apply(rows);
        t.body.replaceChildren(...shown.map(line));
        if (!shown.length) {
            const td = el('td', 'muted', p.missing ?? (p.rows.length && !p.different && diff.checked && !search.value ? 'Hier sind beide Geräte gleich.' : 'Keine Treffer für diese Filter.'));
            td.colSpan = 5; t.body.append(el('tr', null, td));
        }
        $('[data-cmp-sum]').textContent = p.missing ? '' : p.different === 1 ? `1 Unterschied bei ${p.rows.length} Einträgen` : `${p.different} Unterschiede bei ${p.rows.length} Einträgen`;
    }
    root.addEventListener('click', e => {
        const x = e.target.closest('[data-cmp-part]');
        if (!x) return;
        part = x.dataset.cmpPart; history.replaceState(null, '', '#' + part); render();
    });
    search.addEventListener('input', render);
    diff.addEventListener('change', render);
    render();
})();
