// Bastion RMM – Reiter „Activity Feed“ auf der Geräteseite (ab 0.68.7, bis 0.70.2 „Änderungen“).
(() => {
    'use strict';
    const root = document.querySelector('[data-changes]');
    if (!root) return;
    const $ = name => root.querySelector(`[data-ch-${name}]`);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const Severity = { info: 'Info', warn: 'Warnung', critical: 'Kritisch' };
    let items = null, more = false, all = true;
    const foot = window.bastionPaging.footerAfter(root.querySelector('.table-scroll'), 'changes', () => render());

    async function load() {
        try {
            const res = await fetch(`${root.dataset.base}?handler=Changes`, { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
            ({ items, more, all } = await res.json());
            const select = $('action');
            select.replaceChildren(select.options[0], ...[...new Set(items.map(i => i.action))].sort((a, b) => a.localeCompare(b, bastionLang.numbers)).map(a => new Option(a, a)));
            render();
        } catch (e) { $('state').textContent = e.message; }
    }
    const cf = window.bastionFilter.attach(root.querySelector('table'), { items: matches, row, change: () => { foot.reset(); render(); } });
    function matches() {
        const days = Number($('days').value), since = days ? Date.now() - days * 864e5 : 0, kind = $('kind').value, action = $('action').value, q = $('filter').value.trim().toLowerCase();
        return (items || []).filter(i => (!since || Date.parse(i.at) >= since) && window.bastionPick.has(kind, i.change ? 'changes' : 'other') && window.bastionPick.has(action, i.action)
            && (!q || [i.action, i.details, i.error, i.who, i.area].some(v => v?.toLowerCase().includes(q))));
    }
    const time = i => new Date(i.at).toLocaleString(bastionLang.words, { dateStyle: 'medium', timeStyle: 'medium' }).replace(',', '');
    function badge(i) { return el('span', `badge audit-badge ${i.css}`, i.result); }
    function row(i) {
        const tr = el('tr'), what = el('td'), result = el('td'), more = el('td', 'ch-text');
        what.append(el('span', `act act-${i.color}`, i.action));
        i.result ? result.append(badge(i)) : result.append(el('span', 'muted', '–'));
        more.append(el('span', '', i.details || (i.error ? '' : '–')));
        if (i.error) more.append(el('small', 'audit-error', i.error));
        tr.append(el('td', 'nowrap', time(i)), el('td', '', i.who || '–'), what, result, more);
        tr.dataset.rowDetails = '';
        tr.addEventListener('click', () => {
            if (String(getSelection())) return;
            tr.classList.add('picked');
            const LengthOnly = 'Dauer ';
            window.bastionEntry({
                title: i.action, time: time(i), badges: [i.severity && el('span', `sev sev-${i.severity}`, Severity[i.severity]), i.result && badge(i)].filter(Boolean),
                facts: [['Akteur', i.change ? 'Aus dem Vergleich der Inventare' : `${i.who || 'Unbekannt'} (${i.actor})`], ['IP-Adresse', i.ip], ['Gerät', root.dataset.name], ['Kunde', root.dataset.customer, root.dataset.customerId && `/customers/${root.dataset.customerId}`],
                    ['Bereich', i.area], ['Dauer', i.length]], changes: i.changes, details: i.change && i.changes.length || i.details?.startsWith(LengthOnly) ? '' : i.details, error: i.error, run: i.run, closed: () => tr.classList.remove('picked'),
            });
        });
        return tr;
    }
    function render() {
        if (!items) return;
        const list = cf.apply(matches());
        $('title').textContent = `Activity Feed (${list.length === items.length ? items.length : `${list.length} von ${items.length}`})`;
        $('state').textContent = [more && 'Nur die neuesten 5.000 je Art', !all && 'Nur Änderungen am Gerät, für Aktionen fehlt dir das Recht „Activity Feed und Protokoll: Activity Feed ansehen“'].filter(Boolean).join(' · ');
        const rows = foot.slice(list).map(row);
        if (!rows.length) {
            const tr = el('tr'), td = el('td', 'muted', items.length ? 'Nichts passt zum Filter.' : 'Noch keine Einträge. Hier steht, was am Gerät getan wurde und was sich von einem Inventar zum nächsten geändert hat.');
            td.colSpan = 5; tr.append(td); rows.push(tr);
        }
        $('rows').replaceChildren(...rows);
    }
    const again = () => { foot.reset(); render(); };
    for (const name of ['days', 'kind', 'action']) $(name).addEventListener('change', again);
    $('filter').addEventListener('input', again);
    document.addEventListener('bastion:inventory', e => { e.preventDefault(); if (e.detail.done) load(); });
    load();
})();
