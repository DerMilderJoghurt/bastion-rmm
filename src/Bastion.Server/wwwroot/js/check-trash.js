// Papierkorb für gelöschte Checks (ab 0.79.0): am Gerät, am Netzwerkgerät und in den Einstellungen für alle zusammen.
//   bastionChecks.trash.open({ load, edit, base(row), device, done })
//     load()     liefert { ok, rows }
//     base(row)  Seite des Geräts. Wiederherstellen und endgültig löschen gehen immer dorthin, damit gelten die Rechte des Geräts.
//     device     zeigt, zu welchem Gerät ein Check gehört
(() => {
    'use strict';
    const { el, icon, button, iconButton } = window.bastionDom, C = window.bastionChecks, { Icons, when } = C;
    const Back = 'M4 10h10a5 5 0 0 1 0 10H9M4 10l5-5M4 10l5 5';
    const Kept = 'Gehört zum Paket und bleibt dort. An diesem Gerät ist er nur ausgelassen.';

    function origin(r) {
        const [text, cls, tip] = { package: [`Paket: ${r.from}`, '', Kept], detached: ['Paket (abgekoppelt)', ' loose', `Kam ursprünglich aus dem Paket „${r.from}“.`], auto: ['Automatisch', ' own', 'Kommt mit dem Haken „Ping“ am Netzwerkgerät zurück.'], own: ['Manuell', ' own', ''] }[r.origin];
        const pill = el('span', 'ck-src' + cls, r.origin === 'package' && icon(Icons.link), el('span', null, text));
        if (tip) pill.dataset.tip = tip;
        return pill;
    }

    function open(o) {
        if (!window.bastionMay('checks.edit.delete')) o = { ...o, edit: false };
        let rows = [], busy = false;
        const search = el('input', 'live-filter'), body = el('tbody'), info = el('p', 'muted fine', 'Checks bleiben hier ohne zeitliche Grenze liegen. Ihre Messungen werden so lange aufgehoben, wie unter „Daten & Aufbewahrung“ eingestellt.');
        search.type = 'search'; search.placeholder = 'Check suchen …'; search.setAttribute('aria-label', 'Suchen');
        const last = el('th', 'ck-acts', 'Aktionen'); last.dataset.filter = 'off';
        const table = el('table', 'devices ck-table', el('thead', null, el('tr', null, o.edit && el('th', 'sel'), el('th', null, 'Check'), o.device && el('th', null, 'Gerät'), el('th', null, 'Quelle'), el('th', null, 'Intervall'), el('th', null, 'Gelöscht am'), el('th', null, 'Gelöscht von'), o.edit && last)), body);
        table.dataset.cols = o.device ? 'check-trash-all' : 'check-trash';
        const scroll = el('div', 'table-scroll', table);
        const d = C.dialog('ck-trash', C.head('Papierkorb', () => d.close()), el('div', 'ck-trash-bar', info, search), scroll);
        document.activeElement?.blur();
        const foot = window.bastionPaging.footerAfter(scroll, 'check-trash', render), filter = window.bastionFilter.attach(table, { items: () => rows, row, change: () => { foot.reset(); render(); } });
        const bulk = o.edit && window.bastionBulk(table, {
            one: 'Check', many: 'Checks',
            actions: [{ label: 'Wiederherstellen', run: restore }, { label: 'Endgültig löschen', when: items => items.some(r => r.origin !== 'package'), run: purge }],
        });

        /** Jedes Gerät bekommt seinen eigenen Auftrag. */
        async function send(handler, items) {
            if (busy) return;
            busy = true;
            const groups = new Map();
            for (const r of items) groups.set(o.base(r), [...(groups.get(o.base(r)) || []), r]);
            const answers = [];
            for (const [base, list] of groups) answers.push({ ...await C.post(`${base}?handler=${handler}`, { ids: list.map(r => r.id).join(',') }), list });
            busy = false;
            const good = answers.filter(a => a.ok), n = good.reduce((sum, a) => sum + a.list.length, 0);
            if (good.length === 1) window.bastionToast(good[0].message, 'ok');
            else if (good.length) window.bastionToast(handler === 'CheckRestore' ? `${n} Checks sind wiederhergestellt.` : `${n} Checks endgültig gelöscht.`, 'ok');
            for (const a of answers.filter(a => !a.ok).slice(0, 5)) window.bastionToast(o.device ? `${a.list[0].device.name}: ${bastionSay(a.message)}` : a.message, 'error');
            await load();
            o.done?.();
        }
        async function restore(items) { await send('CheckRestore', items); }
        async function purge(items) {
            const own = items.filter(r => r.origin !== 'package'), n = own.length;
            const text = ['Einstellungen und Messungen sind danach weg. Das lässt sich nicht rückgängig machen.', n < items.length && 'Checks aus einem Paket sind nicht dabei. Sie gehören zum Paket und bleiben an diesem Gerät ausgelassen.'].filter(Boolean).join('\n\n');
            if (await window.bastionConfirm(text, { title: n === 1 ? `„${own[0].name}“ endgültig löschen?` : `${n} Checks endgültig löschen?`, ok: 'Endgültig löschen', danger: true, items: n > 1 ? own.map(r => r.name) : undefined })) await send('CheckPurge', own);
        }

        function row(r) {
            const acts = el('td', 'ck-acts');
            if (o.edit) {
                const drop = iconButton(Icons.trash, r.origin === 'package' ? Kept : 'Endgültig löschen', () => purge([r]), 'danger');
                drop.disabled = r.origin === 'package';
                acts.append(el('span', null, iconButton(Back, 'Wiederherstellen', () => restore([r])), drop));
            }
            const name = el('td', null, el('div', 'ck-name', el('span', null, el('strong', null, r.name), el('small', 'muted', r.sensorTitle, r.address ? ` · ${r.address}` : ''))));
            name.dataset.filter = r.name;
            let place = null;
            if (o.device) {
                const link = el('a', 'plain', r.device.name); link.href = o.base(r) + (r.device.net ? '' : '?tab=checks');
                place = el('td', null, link, r.device.customer && el('small', 'muted ck-under', r.device.customer)); place.dataset.filter = r.device.name;
            }
            return el('tr', null, o.edit && bulk.cell(`${o.base(r)}:${r.id}`, r.name, r), name, place, el('td', null, origin(r)), el('td', 'nowrap', r.every), el('td', 'nowrap', when(r.at, false)), el('td', null, r.by || '–'), o.edit && acts);
        }
        function render() {
            const q = search.value.trim().toLowerCase(), hits = filter.apply(rows.filter(r => !q || [r.name, r.sensorTitle, r.address, r.from, r.by, r.device?.name, r.device?.customer].some(t => t?.toLowerCase().includes(q))));
            const shown = foot.slice(hits);
            body.replaceChildren(...shown.map(row));
            if (!shown.length) { const td = el('td', 'empty-row', rows.length ? 'Nichts passt zum Filter.' : 'Der Papierkorb ist leer.'); td.colSpan = table.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            bulk?.sync?.();
        }
        async function load() {
            const r = await o.load();
            if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
            rows = r.rows; filter.refresh(); render();
        }
        search.addEventListener('input', () => { foot.reset(); render(); });
        body.append(el('tr', null, Object.assign(el('td', 'empty-row', 'Lade …'), { colSpan: table.tHead.rows[0].cells.length })));
        load();
        return d;
    }

    function count(badge, n) { badge.hidden = !n; badge.textContent = n ? n.toLocaleString(bastionLang.numbers) : ''; }

    C.trash = { open, count };
})();
