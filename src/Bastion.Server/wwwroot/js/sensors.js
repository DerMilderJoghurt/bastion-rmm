// Einstellungen → Sensoren (ab 0.70.4): Katalog und die Versionen je Sensor.
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const card = document.querySelector('[data-sensors]'), table = card.querySelector('table'), box = card.querySelector('.table-scroll'), search = card.querySelector('input'), dialog = document.querySelector('[data-sensor-dialog]');
    const States = { available: ['ok', 'Verfügbar'], planned: ['info', 'Folgt'], withdrawn: ['warn', 'Zurückgezogen'] };
    const state = s => el('span', `badge ${States[s]?.[0] ?? ''}`, States[s]?.[1] ?? s);
    const Newest = (a, b) => b.localeCompare(a, bastionLang.numbers, { numeric: true });
    let all = [];

    const versions = s => [...new Set(s.files.map(f => f.version))].sort(Newest);
    /** „5 min“, „1 h“, „1 Tag“ statt Sekunden. */
    const every = s => s < 60 || s % 60 ? `${s} s` : s < 3600 || s % 3600 ? `${s / 60} min` : s < 86400 || s % 86400 ? `${s / 3600} h` : s === 86400 ? '1 Tag' : `${s / 86400} Tage`;
    const size = b => b < 1048576 ? `${Math.max(1, Math.round(b / 1024)).toLocaleString(bastionLang.numbers)} KB` : `${(b / 1048576).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} MB`;
    const date = t => new Date(t).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });

    const found = () => { const words = search.value.toLowerCase().split(/\s+/).filter(Boolean); return all.filter(s => { const t = [s.name, s.id, s.category, s.description, ...s.tags].join(' ').toLowerCase(); return words.every(w => t.includes(w)); }); };
    function row(s) {
        const tr = el('tr', 'row-link'), name = el('td');
        name.append(el('strong', 'sw-name', s.name), el('div', 'muted fine mono', s.id));
        const status = el('td'), number = versions(s).length;
        status.append(state(s.state));
        tr.append(name, el('td', null, s.category), status, el('td', null, number || '–'), el('td', null, every(s.intervalSeconds)));
        tr.tabIndex = 0;
        tr.addEventListener('click', () => { if (!String(getSelection())) show(s); });
        tr.addEventListener('keydown', e => { if (e.key === 'Enter') show(s); });
        return tr;
    }
    const filter = window.bastionFilter.attach(table, { items: found, row, change: () => { foot.reset(); draw(); } });
    const foot = window.bastionPaging.footerAfter(box, 'sensors', () => draw());
    function draw() {
        const list = foot.slice(filter.apply(found()));
        if (list.length) { table.tBodies[0].replaceChildren(...list.map(row)); return; }
        const tr = el('tr'), td = el('td', 'empty', 'Nichts gefunden.');
        td.colSpan = 5; tr.append(td);
        table.tBodies[0].replaceChildren(tr);
    }
    search.addEventListener('input', () => { foot.reset(); draw(); });

    function show(s) {
        dialog.querySelector('h2').textContent = s.name;
        dialog.querySelector('[data-sensor-id]').textContent = s.id;
        dialog.querySelector('[data-sensor-text]').textContent = s.description;
        dialog.querySelector('[data-sensor-tags]').replaceChildren(el('span', 'badge brand', s.category), state(s.state), ...s.tags.map(t => el('span', 'badge outline', t)));
        const list = versions(s);
        dialog.querySelector('[data-sensor-versions]').replaceChildren(...list.map((v, i) => {
            const files = s.files.filter(f => f.version === v).sort((a, b) => a.system.localeCompare(b.system, bastionLang.numbers)), group = el('details'), head = el('summary');
            group.open = i === 0;
            head.append(el('strong', null, v));
            if (i === 0) head.append(el('span', 'badge ok', 'Aktuell'));
            head.append(el('span', 'muted fine', `${files.length} ${files.length === 1 ? 'System' : 'Systeme'}`));
            const t = el('table', 'devices'), top = el('thead'), body = el('tbody'), tr = el('tr');
            t.dataset.cols = 'off';
            for (const h of ['System', 'Größe', 'Veröffentlicht am']) tr.append(el('th', null, h));
            top.append(tr);
            for (const f of files) { const r = el('tr'); r.append(el('td', null, f.system), el('td', null, size(f.size)), el('td', null, date(f.publishedUtc))); body.append(r); }
            t.append(top, body);
            const scroll = el('div', 'table-scroll');
            scroll.append(t);
            group.append(head, scroll);
            return group;
        }));
        if (!list.length) dialog.querySelector('[data-sensor-versions]').append(el('p', 'muted', 'Noch keine Version veröffentlicht.'));
        dialog.showModal();
    }
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());

    fetch('?handler=List', { cache: 'no-store' }).then(r => r.ok && !r.redirected ? r.json() : Promise.reject()).then(list => {
        all = list.sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers));
        box.hidden = search.parentElement.hidden = !all.length;
        card.querySelector('[data-sensor-empty]').hidden = !!all.length;
        draw();
    }).catch(() => window.bastionToast('Die Sensoren lassen sich gerade nicht laden.', 'error'));
})();
