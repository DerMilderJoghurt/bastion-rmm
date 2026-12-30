// Einstellungen → Sensoren & Checks → Checks (ab 0.79.0): alle Checks mit ihrer Verwendung und der Papierkorb aller Geräte.
// Ein- und ausschalten, löschen und wiederherstellen gehen an die Seite des Geräts. Checks aus einem Paket ändert man nur dort.
(() => {
    'use strict';
    const card = document.querySelector('[data-ca]');
    if (!card) return;
    const { el, icon, iconButton, button } = window.bastionDom, C = window.bastionChecks, { Icons, when } = C, edit = card.dataset.edit === '1';
    const table = card.querySelector('table'), body = table.tBodies[0], search = card.querySelector('[data-ca-search]'), Open = 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6';
    const num = n => n.toLocaleString(bastionLang.numbers), page = r => (r.cloud ? '/m365/' : r.net ? '/network-devices/' : '/devices/') + r.device;
    const url = (handler, args = {}) => `/settings/checks?${new URLSearchParams({ handler, ...args })}`;
    const Order = ['bad', 'warn', 'unknown', 'ack', 'snoozed', 'quiet', 'unchecked', 'setup', 'held', 'starting', 'pending', 'ok', 'na', 'off'];
    // Bestätigte und zurückgestellte Alarme stehen für sich, sie zählen nicht mehr als Alarm.
    const badge = k => k === 'ack' || k === 'snoozed' ? el('span', 'badge ck-status ' + (k === 'ack' ? 'info' : 'al-later'), k === 'ack' ? 'Bestätigt' : 'Zurückgestellt') : C.badge(k);
    let list = [], sensors = new Map();

    const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'all-checks', render), filter = window.bastionFilter.attach(table, { items: () => list, row, change: () => { foot.reset(); render(); } });
    const bulk = edit && window.bastionBulk(table, {
        one: 'Check', many: 'Checks', final: false, done: load, remove: r => C.post(`${page(r)}?handler=CheckDelete`, { ids: r.id }),
        text: items => [items.some(r => r.kind === 'auto') && 'Der automatische Ping-Check gehört zum Haken „Ping“ am Netzwerkgerät. Der geht damit auch aus.', C.Trashed].filter(Boolean).join('\n\n'),
        actions: [{ label: 'Einschalten', when: items => items.some(r => !r.enabled), run: items => toggle(items, true) }, { label: 'Ausschalten', when: items => items.some(r => r.enabled), run: items => toggle(items, false) }],
    });

    async function toggle(items, on) {
        let good = 0;
        for (const r of items.filter(r => r.enabled !== on)) {
            const answer = await C.post(`${page(r)}?handler=CheckToggle`, { ids: r.id, on });
            if (answer.ok) good++; else window.bastionToast(`${r.owner}: ${bastionSay(answer.message)}`, 'error');
        }
        if (good) window.bastionToast(on ? 'Eingeschaltet.' : 'Ausgeschaltet.', 'ok');
        await load();
    }
    /** Bearbeiten geht gleich hier, ohne zum Gerät zu springen. */
    async function change(r) {
        const at = handler => `${page(r)}?handler=${handler}`, answer = await C.get(at('Checks')), check = answer.checks?.find(c => c.id === r.id), sensor = sensors.get(check?.sensor);
        if (!sensor) { window.bastionToast(answer.ok === false ? answer.message : check ? 'Der Sensor dieses Checks fehlt.' : 'Diesen Check gibt es am Gerät nicht mehr.', 'error'); await load(); return; }
        C.edit(check, sensor, { zone: answer.zone, url: at, done: load });
    }
    async function remove(r) {
        if (!await window.bastionConfirm([r.kind === 'auto' && 'Der automatische Ping-Check gehört zum Haken „Ping“ am Netzwerkgerät. Der geht damit auch aus.', C.Trashed].filter(Boolean).join('\n\n'), { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
        const answer = await C.post(`${page(r)}?handler=CheckDelete`, { ids: r.id });
        window.bastionToast(answer.message, answer.ok ? 'ok' : 'error');
        await load();
    }

    const Source = { package: ['Check-Paket', ''], detached: ['Paket (abgekoppelt)', ' loose'], auto: ['Automatisch', ' own'], own: ['Manuell', ' own'] };
    function source(r) {
        const [text, cls] = Source[r.kind], pill = el('span', 'ck-src' + cls, r.kind === 'package' && icon(Icons.link), el('span', null, text));
        if (r.kind === 'detached') pill.dataset.tip = `Kam ursprünglich aus dem Paket „${r.from}“. Änderungen dort gelten hier nicht mehr.`;
        if (r.kind === 'auto') pill.dataset.tip = 'Angelegt durch den Haken „Ping“ am Netzwerkgerät.';
        return pill;
    }
    function states(r) {
        const td = el('td'), there = Order.filter(k => r.status[k]);
        // Bei nur einem Gerät sagt das Schild schon alles.
        td.append(...(there.length ? there.map(k => { const b = badge(k); if (r.kind === 'package') b.prepend(`${num(r.status[k])} `); return b; }) : [el('span', 'muted', '–')]));
        td.className = 'ca-states'; td.dataset.filter = there.map(k => badge(k).textContent).join('\n') || 'nichts';
        return td;
    }
    function row(r) {
        const owner = el('a', 'plain', r.owner), acts = el('td', 'ck-acts'), sw = C.switcher(r.enabled, 'Check ein- oder ausschalten'), box = sw.querySelector('input'), on = el('td', null, sw);
        owner.href = r.href;
        on.dataset.filter = r.enabled ? 'Aktiv' : 'Inaktiv';
        box.disabled = !edit || r.kind === 'package';
        if (r.kind === 'package') sw.dataset.tip = r.note || 'Kommt aus einem Check-Paket und wird dort geschaltet.';
        // Der Schalter springt erst um, wenn der Server es gespeichert hat.
        box.addEventListener('click', e => { e.preventDefault(); toggle([r], !r.enabled); });
        const jump = iconButton(Open, r.kind === 'package' ? 'Im Paket öffnen' : 'Am Gerät öffnen', () => { location.href = r.href; }, 'ca-open');
        acts.append(el('span', null, edit && r.kind !== 'package' && iconButton(Icons.edit, 'Bearbeiten', () => change(r)), jump, edit && r.kind !== 'package' && iconButton(Icons.trash, 'Löschen', () => remove(r), 'danger')));
        const name = el('td', null, el('div', 'ck-name', el('span', null, el('strong', null, r.name), el('small', 'muted', r.sensorTitle, r.address ? ` · ${r.address}` : ''))));
        name.dataset.filter = r.name;
        const place = el('td', null, owner, r.kind !== 'package' && el('small', 'muted ck-under', r.customer || 'nicht zugeordnet')); place.dataset.filter = r.owner;
        const tr = el('tr', r.enabled ? null : 'ck-off', edit && (r.kind === 'package' ? bulk.cell() : bulk.cell(r.id, r.name, r)), name, el('td', null, source(r)), place, el('td', 'nowrap', r.every),
            el('td', 'num', r.devices ? num(r.devices) : el('span', 'muted', '–')), el('td', 'num', r.leftOut ? num(r.leftOut) : el('span', 'muted', '–')), states(r), on, acts);
        tr.dataset.rowDetails = ''; tr.dataset.newTab = r.href;
        tr.addEventListener('contextmenu', e => {
            if (e.shiftKey || e.target.closest('a')) return;
            e.preventDefault();
            const { item } = window.bastionMenu, own = edit && r.kind !== 'package';
            window.bastionMenu(e.clientX, e.clientY, r.name, [item('usage', Icons.eye, 'Verwendung anzeigen') + item('open', Open, r.kind === 'package' ? 'Im Paket öffnen' : 'Am Gerät öffnen'),
                own && item('change', Icons.edit, 'Bearbeiten') + item('toggle', 'M12 4v8M7.5 7a7 7 0 1 0 9 0', r.enabled ? 'Ausschalten' : 'Einschalten'), own && item('delete', Icons.trash, 'Löschen', '', 'danger')],
                what => ({ usage: () => usage(r), open: () => { location.href = r.href; }, change: () => change(r), toggle: () => toggle([r], !r.enabled), delete: () => remove(r) })[what]());
        });
        tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) usage(r); });
        return tr;
    }
    function render() {
        const q = search.value.trim().toLowerCase(), hits = foot.slice(filter.apply(list.filter(r => !q || [r.name, r.sensorTitle, r.address, r.owner, r.customer, r.from].some(t => t?.toLowerCase().includes(q)))));
        body.replaceChildren(...hits.map(row));
        if (!hits.length) { const td = el('td', 'empty-row', list.length ? 'Nichts passt zum Filter.' : 'Es gibt noch keine Checks. Lege sie an einem Gerät oder in einem Check-Paket an.'); td.colSpan = table.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
        if (bulk) bulk.sync();
    }
    async function load(quiet) {
        const r = await C.get(url('List'));
        if (quiet === true && !r.ok) return false;
        if (bastionFresh.same('checks-admin', r) && quiet === true) return;
        if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
        list = r.rows; sensors = new Map(r.sensors.map(s => [s.id, s])); filter.refresh(); C.trash.count(document.querySelector('[data-ca-trash-count]'), r.trash); render();
    }

    // ---------- Verwendung ----------
    async function usage(r) {
        const rows = el('tbody'), sub = el('p', 'muted fine', [r.kind === 'package' ? `Aus dem Check-Paket „${r.from}“.` : '', r.note].filter(Boolean).map(t => bastionSay(t)).join(' '));
        const t = el('table', 'devices', el('thead', null, el('tr', null, ...['Gerät', 'Kunde', 'Standort', 'Status', 'Meldung', 'Letzte Messung'].map(h => el('th', null, h)))), rows);
        t.dataset.cols = 'check-usage';
        const go = el('a', 'button', r.kind === 'package' ? 'Im Paket öffnen' : 'Am Gerät öffnen'); go.href = r.href;
        const scroll = el('div', 'table-scroll', t), d = C.dialog('ck-trash', C.head(r.name, () => d.close()), sub.textContent && sub, scroll, el('div', 'modal-actions', button('Schließen', 'secondary', () => d.close()), go));
        const wait = el('td', 'empty-row', 'Lade …'); wait.colSpan = 6; rows.append(el('tr', null, wait));
        const answer = await C.get(url('Usage', { id: r.id }));
        if (!answer.ok) { d.close(); window.bastionToast(answer.message, 'error'); return; }
        const Away = { out: ['Ausgelassen', 'Am Gerät gelöscht, liegt dort im Papierkorb.'], loose: ['Abgekoppelt', 'Das Gerät hat dafür einen eigenen Check.'] };
        rows.replaceChildren(...answer.rows.map(u => {
            const a = el('a', 'plain', u.device), away = Away[u.state]; a.href = u.href;
            const state = el('td', null, away ? el('span', 'badge outline ck-status', away[0]) : badge(u.state));
            if (u.reason) state.firstChild.dataset.tip = u.reason;
            return el('tr', null, el('td', null, a), el('td', null, u.customer || '–'), el('td', null, u.site || '–'), state, el('td', null, away ? el('span', 'muted', away[1]) : u.message || '–'), el('td', 'nowrap', u.at && !away ? when(u.at, false) : '–'));
        }));
        if (!answer.rows.length) { const td = el('td', 'empty-row', 'Dieser Check läuft gerade auf keinem Gerät.'); td.colSpan = 6; rows.append(el('tr', null, td)); }
    }

    const trash = () => C.trash.open({ load: () => C.get(url('Trash')), edit, device: true, base: r => (r.device.cloud ? '/m365/' : r.device.net ? '/network-devices/' : '/devices/') + r.device.id, done: load });
    document.querySelector('[data-ca-trash]').addEventListener('click', trash);
    search.addEventListener('input', () => { foot.reset(); render(); });
    // Aus der Suche: gleich mit dem Papierkorb öffnen, auch wenn die Seite schon offen ist.
    const jump = () => { if (location.hash === '#papierkorb') { history.replaceState(null, '', location.pathname + location.search); trash(); } };
    window.addEventListener('hashchange', jump);
    load().then(jump);
    bastionFresh.every(() => load(true));
})();
