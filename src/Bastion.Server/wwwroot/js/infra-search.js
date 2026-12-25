// Suche über das ganze Inventar (ab 0.71.0). Der Server liefert die Treffer nach Bereichen, Auswahl, Filter und Blättern laufen hier.
(() => {
    'use strict';
    const table = document.querySelector('[data-inv-table]');
    if (!table) return;
    const { el, button } = window.bastionDom, A = window.bastionAreas, $ = s => document.querySelector(s);
    const input = $('[data-inv-search]'), chips = $('[data-inv-chips]'), card = $('[data-inv-card]'), summary = $('[data-inv-summary]'), exporter = $('[data-inv-export]'), intro = summary.textContent;
    const count = (n, one, many) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : many}`;
    const words = () => input.value.trim().split(/\s+/).filter(Boolean);
    let items = [], groups = [], chosen = '', asked = 0, shownFor = null;

    async function find(q, all) {
        const r = await fetch(`/infrastructure/search?${new URLSearchParams({ handler: 'Find', q, ...(all ? { all: true } : {}) })}`, { cache: 'no-store', headers: { Accept: 'application/json' } });
        if (!r.ok || r.redirected) throw new Error(`Fehler ${r.status}`);
        const d = await r.json();
        return { groups: d.groups, items: d.groups.flatMap(g => g.hits.map(h => ({ ...h, group: g, device: d.devices[h.id] }))) };
    }

    // ---- Treffer hervorheben ----
    function marked(text) {
        const out = document.createDocumentFragment(), list = words().map(w => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).sort((a, b) => b.length - a.length);
        if (!list.length) { out.append(text); return out; }
        // Mit Klammer im Ausdruck stehen die Treffer an jeder zweiten Stelle.
        text.split(new RegExp(`(${list.join('|')})`, 'gi')).forEach((part, i) => { if (part) out.append(i % 2 ? el('mark', null, part) : part); });
        return out;
    }
    const link = (cls, href, content) => { const a = el('a', cls, content); a.href = href; return a; };

    const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'infra-search', () => draw());
    const visible = () => chosen ? items.filter(i => i.group.key === chosen) : items;
    const filter = window.bastionFilter.attach(table, { items: visible, row, change: () => { foot.reset(); draw(); }, before: (a, b) => groups.indexOf(a.group) - groups.indexOf(b.group) });

    function row(h) {
        const tr = el('tr'), isDevice = h.group.key === 'devices', title = el('td', 'inv-title'), where = el('td', h.where ? 'area-text' : 'muted'), d = h.device;
        title.append(isDevice ? link('host-link', `/devices/${h.id}`, marked(h.title)) : el('span', 'inf-title', marked(h.title))); title.dataset.filter = h.title;
        where.append(h.where ? marked(bastionSay(h.where)) : '—');
        const place = [d.customer || 'Nicht zugeordnet', d.site].filter(Boolean).join(' · '), customer = el('td', d.customer ? null : 'muted', marked(place)), device = el('td', null, link('host-link', `/devices/${h.id}`, marked(d.name)));
        customer.dataset.filter = d.customer || 'Nicht zugeordnet'; device.dataset.filter = d.name;
        tr.append(title, where, device, customer);
        if (!isDevice) { tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) details(h); }); }
        return tr;
    }

    async function details(h) {
        const d = { id: h.id, name: h.device.name, place: [h.device.customer || 'Nicht zugeordnet', h.device.site].filter(Boolean).join(' · ') };
        let blocks;
        if (h.values) blocks = await A.blocks('sys.' + h.group.key, h.group.columns, h.values, h.id);
        else if (h.facts && !['hardware', 'network'].includes(h.group.key)) blocks = [{ title: '', facts: h.facts }];
        else {
            try {
                const r = await fetch(`/infrastructure/${h.group.key}?${new URLSearchParams({ handler: 'Detail', id: h.id, ...(h.key ? { key: h.key, sub: h.sub || '', text: h.text || '' } : {}) })}`, { cache: 'no-store', headers: { Accept: 'application/json' } });
                if (!r.ok || r.redirected) throw new Error();
                blocks = await r.json();
            } catch { window.bastionToast('Die Einzelheiten konnten nicht geladen werden.', 'error'); return; }
        }
        window.bastionDetails(h.title, blocks, { device: d, actions: [{ label: `Zum Bereich „${h.group.title}“`, run: () => { location.href = areaLink(h.group); } }] });
    }
    /** Der Bereich sucht nach einem Stück Text, mehrere Wörter in beliebiger Reihenfolge kennt er nicht. */
    const areaLink = g => `/infrastructure/${g.key}` + (words().length === 1 && g.key !== 'groups' ? `?q=${encodeURIComponent(words()[0])}` : '');

    function draw() {
        const list = filter.apply(visible()), part = foot.slice(list), rows = [];
        let last = null;
        for (const h of part) {
            if (h.group !== last) {
                const g = last = h.group, td = el('td'), tr = el('tr', 'inv-group');
                td.colSpan = 4;
                td.append(el('strong', null, g.title), el('span', 'count-badge', g.total.toLocaleString(bastionLang.numbers)));
                if (g.total > g.hits.length) td.append(el('span', 'muted fine', `Hier stehen die ersten ${g.hits.length.toLocaleString(bastionLang.numbers)}. Mit einem weiteren Wort grenzt du es ein.`));
                if (g.key !== 'devices') td.append(el('span', 'remote-spacer'), link('plain', areaLink(g), 'Bereich öffnen'));
                tr.append(td); rows.push(tr);
            }
            rows.push(row(h));
        }
        if (!rows.length) { const td = el('td', 'muted', 'Keine Treffer für diese Filter.'); td.colSpan = 4; rows.push(el('tr', null, td)); }
        table.tBodies[0].replaceChildren(...rows);
    }
    function drawChips() {
        const chip = (key, title, n) => { const b = button(title, '', () => { chosen = key; foot.reset(); drawChips(); draw(); }); b.className = 'chip' + (chosen === key ? ' active' : ''); const c = el('span', null, n.toLocaleString(bastionLang.numbers)); c.dataset.count = ''; b.append(c); b.setAttribute('aria-pressed', chosen === key); return b; };
        chips.replaceChildren(chip('', 'Alle', groups.reduce((s, g) => s + g.total, 0)), ...groups.map(g => chip(g.key, g.title, g.total)));
    }

    async function run() {
        const q = input.value.trim();
        if (q === shownFor) return;
        shownFor = q;
        const mine = ++asked;
        history.replaceState(null, '', '/infrastructure/search' + (q ? `?q=${encodeURIComponent(q)}` : ''));
        if (!words().some(w => w.length >= Number(table.dataset.min))) { items = []; groups = []; chips.hidden = card.hidden = exporter.hidden = true; summary.textContent = q ? 'Gib mindestens zwei Zeichen ein.' : intro; return; }
        summary.textContent = 'Sucht …';
        let found;
        try { found = await find(q); } catch (e) { if (mine === asked) { shownFor = null; summary.textContent = `Die Suche hat nicht geklappt (${e.message}).`; } return; }
        if (mine !== asked) return;
        ({ groups, items } = found);
        if (!groups.some(g => g.key === chosen)) chosen = '';
        const total = groups.reduce((s, g) => s + g.total, 0);
        summary.textContent = total ? `${count(total, 'Treffer', 'Treffer')} in ${count(groups.length, 'Bereich', 'Bereichen')}.` : `Nichts gefunden zu „${q}“.`;
        chips.hidden = card.hidden = exporter.hidden = !total;
        foot.reset(); drawChips(); draw();
    }
    let timer = 0;
    input.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(run, 300); });
    input.form.addEventListener('submit', e => { e.preventDefault(); clearTimeout(timer); run(); });

    exporter.addEventListener('click', async () => {
        exporter.disabled = true;
        try {
            // Auf der Seite stehen nur die ersten Treffer je Bereich, der Export holt alle.
            const all = groups.some(g => g.total > g.hits.length) ? (await find(input.value.trim(), true)).items : items;
            const list = filter.apply(chosen ? all.filter(i => i.group.key === chosen) : all);
            const lines = [['Bereich', 'Treffer', 'Fundstelle', 'Gerät', 'Kunde', 'Standort'], ...list.map(h => [h.group.title, h.title, h.where || '', h.device.name, h.device.customer || '', h.device.site || ''])];
            const cell = v => { let t = String(v).replace(/\r?\n/g, ' '); if (/^[=+\-@\t]/.test(t)) t = "'" + t; return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
            const a = el('a');
            a.href = URL.createObjectURL(new Blob(['\ufeff' + lines.map(l => l.map(cell).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
            a.download = `inventar-suche-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
            setTimeout(() => URL.revokeObjectURL(a.href), 2000);
            window.bastionToast(`${count(list.length, 'Treffer', 'Treffer')} exportiert.`, 'ok');
        } catch { window.bastionToast('Der Export hat nicht geklappt.', 'error'); }
        exporter.disabled = false;
    });
    run();
    if (!input.value) input.focus();
})();
