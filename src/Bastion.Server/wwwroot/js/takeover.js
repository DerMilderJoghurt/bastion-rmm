// Bastion RMM – Programme in eine Paketverwaltung übernehmen, über alle Geräte (ab 0.68.6).
(() => {
    'use strict';
    const root = document.querySelector('[data-take]');
    if (!root) return;
    const $ = s => root.querySelector(s), dialog = document.querySelector('[data-take-dialog]'), d$ = s => dialog.querySelector(s);
    const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const button = (text, cls, click) => { const b = el('button', cls, text); b.type = 'button'; b.addEventListener('click', click); return b; };
    const devices = n => `${n} ${n === 1 ? 'Gerät' : 'Geräte'}`;
    const onDevices = n => `Auf ${n === 1 ? 'einem Gerät' : `${n} Geräten`} übernehmen`;
    const id = r => [r.source, r.key, r.package].join('\n');
    const usable = r => r.state === 'sure' || r.state === 'confirmed';
    const open = d => d.status === 'waiting' || d.status === 'running';
    const free = d => d.canInstall && !open(d) && d.status !== 'ok';
    const Status = { waiting: ['Wartet', 'info'], running: ['Läuft', 'info'], ok: ['Übernommen', 'ok'], failed: ['Fehlgeschlagen', 'bad'] };
    const State = { sure: ['Sicher', 'ok'], confirmed: ['Bestätigt', 'ok'], unsure: ['Unsicher', 'warn'], rejected: ['Abgelehnt', 'outline'] };

    let view = JSON.parse(document.getElementById('take-data').textContent), timer, busy = false;
    const chosen = new Map(); // Programm → ausgewählte Geräte
    const expanded = new Set();
    const search = $('[data-take-search]'), customer = $('[data-take-customer]'), state = $('[data-take-state]'), elsewhere = $('[data-take-elsewhere]'), all = $('[data-take-all]'), run = $('[data-take-run]'), stop = $('[data-take-cancel]');

    // Was Winget schon aktuell hält, steht nur auf Wunsch in der Liste. Ein laufender Auftrag bleibt immer sichtbar.
    const shown = r => r.devices.filter(d => window.bastionPick.has(customer.value, d.customerId || '') && (elsewhere.checked || !d.elsewhere || d.status));
    const matches = () => {
        const q = search.value.trim().toLowerCase();
        return view.rows.filter(r => (state.value === '' ? r.state !== 'rejected' : window.bastionPick.has(state.value, usable(r) ? 'sure' : r.state))
            && (!q || r.name.toLowerCase().includes(q) || r.package.includes(q)) && shown(r).length);
    };
    // Auswahl und „Übernehmen“ gelten nur für das, was der Filter zeigt.
    const rows = () => matches().filter(cf.pass);
    const picked = r => shown(r).filter(d => free(d) && chosen.get(id(r))?.has(d.id));
    function pick(r, list, on) {
        const set = chosen.get(id(r)) || new Set();
        for (const d of list) if (on) set.add(d.id); else set.delete(d.id);
        chosen.set(id(r), set);
    }

    const cf = window.bastionFilter.attach($('[data-take-rows]').closest('table'), { items: matches, row: line, change: () => render() });
    function render() {
        cf.refresh();
        const list = cf.apply(matches()), body = $('[data-take-rows]'), pos = body.closest('.table-scroll').scrollTop;
        body.replaceChildren(...list.flatMap(r => expanded.has(id(r)) ? [line(r), detail(r)] : [line(r)]));
        if (!list.length) {
            const td = el('td', 'muted', view.rows.length ? 'Keine Treffer für diese Filter.' : 'Noch nichts zum Übernehmen. Die Geräte vergleichen ihre Programme alle 12 Stunden. Chocolatey muss dafür auf dem Gerät eingerichtet sein.');
            td.colSpan = 7;
            const tr = el('tr'); tr.append(td); body.append(tr);
        }
        body.closest('.table-scroll').scrollTop = pos;
        const sum = list.filter(usable).reduce((n, r) => n + picked(r).length, 0);
        run.disabled = !sum; run.textContent = sum ? onDevices(new Set(list.filter(usable).flatMap(r => picked(r).map(d => d.id))).size) : 'Übernehmen';
        const can = list.filter(r => usable(r) && shown(r).some(free));
        all.disabled = !can.length; all.checked = can.length > 0 && can.every(r => shown(r).filter(free).every(d => chosen.get(id(r))?.has(d.id)));
        all.indeterminate = !all.checked && sum > 0;
        const waiting = view.rows.flatMap(r => r.devices).filter(d => d.status === 'waiting' && d.canInstall).length;
        stop.hidden = !waiting; stop.textContent = `Alle ${waiting} wartenden abbrechen`;
        if (waiting === 1) stop.textContent = 'Wartende Übernahme abbrechen';
        clearTimeout(timer);
        timer = setTimeout(refresh, view.rows.some(r => r.devices.some(open)) ? 4000 : 30000);
    }

    function line(r) {
        const tr = el('tr'), list = shown(r), can = list.filter(free), sel = el('td', 'sel'), box = el('input');
        box.type = 'checkbox'; box.disabled = !usable(r) || !can.length; box.setAttribute('aria-label', `${r.name} auswählen`);
        if (r.state === 'unsure') sel.title = 'Bestätige zuerst, dass das Paket passt.';
        const n = picked(r).length;
        box.checked = n > 0 && n === can.length; box.indeterminate = n > 0 && n < can.length;
        box.addEventListener('change', () => { pick(r, can, box.checked); render(); });
        sel.append(box);
        const name = el('td', 'host'), toggle = button('', 'link-button take-toggle', () => { const k = id(r); if (!expanded.delete(k)) expanded.add(k); render(); });
        toggle.dataset.rowToggle = '';
        toggle.setAttribute('aria-expanded', expanded.has(id(r))); toggle.append(el('span', 'take-arrow'), el('strong', null, r.name));
        name.append(toggle, el('span', 'muted fine take-package', `${r.sourceName}: ${r.package}${r.title && r.state === 'unsure' ? ` („${r.title}“)` : ''}`));
        const versions = [...new Set(list.map(d => d.installed || 'unbekannt'))].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { numeric: true }));
        const customers = new Set(list.map(d => d.customerId)).size, count = el('td', null, devices(list.length));
        const counts = { running: 0, waiting: 0, failed: 0, ok: 0 };
        for (const d of list) if (d.status) counts[d.status]++;
        const sub = el('span', 'inf-below');
        sub.append(customers > 1 ? `${customers} Kunden` : list[0]?.customer || 'Nicht zugeordnet');
        count.append(sub);
        for (const [key, value] of Object.entries(counts)) if (value) count.append(el('span', `badge ${Status[key][1]} take-count`, `${value} ${Status[key][0].toLowerCase()}`));
        const fit = el('td'); fit.append(el('span', `badge ${State[r.state][1]}`, State[r.state][0]));
        const act = el('td', 'take-actions');
        if (usable(r)) {
            // Der Knopf meint alle Kunden, auch wenn gerade nach einem gefiltert ist.
            const everywhere = r.devices.filter(d => free(d) && (elsewhere.checked || !d.elsewhere));
            if (everywhere.length) act.append(button('Bei allen übernehmen', 'button secondary small', () => ask([[r, everywhere]], true)));
            if (r.state === 'confirmed' && view.canDecide) act.append(button('Zurücknehmen', 'button ghost small', () => decide(r, null)));
        } else if (view.canDecide) {
            if (r.state === 'unsure') act.append(button('Passt', 'button secondary small', () => decide(r, true)), button('Passt nicht', 'button ghost small', () => decide(r, false)));
            else act.append(button('Zurücknehmen', 'button ghost small', () => decide(r, null)));
        }
        const shownVersions = el('td', 'mono fine', versions.slice(0, 3).join(', ') + (versions.length > 3 ? ` und ${versions.length - 3} weitere` : ''));
        name.dataset.filter = r.name; count.dataset.filter = devices(list.length); shownVersions.dataset.filter = versions.join('\n');
        tr.append(sel, name, shownVersions, el('td', 'mono fine', r.latest || '–'), count, fit, act);
        return tr;
    }

    function detail(r) {
        const tr = el('tr', 'take-detail'), td = el('td'); td.colSpan = 7;
        const ul = el('ul');
        for (const d of shown(r)) {
            const li = el('li'), label = el('label', 'check'), box = el('input'), text = el('span', 'take-device');
            box.type = 'checkbox'; box.disabled = !usable(r) || !free(d); box.checked = !!chosen.get(id(r))?.has(d.id) && free(d);
            box.addEventListener('change', () => { pick(r, [d], box.checked); render(); });
            const link = el('a', null, d.name); link.href = `/devices/${d.id}?tab=software`;
            text.append(link, el('span', 'muted fine', [d.customer || 'Nicht zugeordnet', d.site].filter(Boolean).join(' · ')));
            label.append(box, text);
            const info = el('span', 'take-info');
            info.append(el('span', 'mono fine', d.installed || 'unbekannt'));
            if (d.elsewhere) info.append(el('span', 'badge outline', d.elsewhere === 'winget' ? 'Winget hält es aktuell' : `${d.elsewhere} hält es aktuell`));
            if (d.status) {
                const [name, style] = Status[d.status];
                info.append(el('span', `badge ${style}`, d.status === 'waiting' && !d.online ? 'Wartet, Gerät ist offline' : name));
            } else if (!d.online) info.append(el('span', 'badge outline', 'Offline'));
            if (!d.canInstall) info.append(el('span', 'muted fine', 'Keine Berechtigung zum Installieren'));
            if (d.status === 'waiting' && d.canInstall) info.append(button('Abbrechen', 'button ghost small', () => cancel([d.job])));
            li.append(label, info);
            if (d.message && d.status !== 'ok') li.append(el('p', d.status === 'failed' ? 'av-error' : 'muted fine', d.message));
            ul.append(li);
        }
        td.append(ul); tr.append(td);
        return tr;
    }

    async function send(handler, body) {
        try {
            const r = await fetch('?handler=' + handler, { method: 'POST', headers: { RequestVerificationToken: token, 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (!r.ok || r.redirected) throw new Error(r.redirected ? 'Bitte neu anmelden.' : r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}`);
            const answer = await r.json();
            view = answer.view; fill(); render();
            return answer;
        } catch (e) { window.bastionToast(e instanceof TypeError ? 'Der Server ist gerade nicht erreichbar.' : e.message, 'error'); return null; }
    }
    async function refresh() {
        if (document.hidden || busy || dialog.open) { timer = setTimeout(refresh, 4000); return; }
        try {
            const r = await fetch('?handler=State', { cache: 'no-store' });
            if (r.ok && !r.redirected && !busy && !dialog.open) { view = await r.json(); fill(); }
        } catch { /* nächster Versuch */ }
        render();
    }

    let ready = [];
    function ask(items, everywhere) {
        ready = items;
        const ids = new Set(items.flatMap(([, list]) => list.map(d => d.id))), names = items.map(([r]) => r.name);
        const customers = new Set(items.flatMap(([, list]) => list.map(d => d.customerId))).size, off = items.flatMap(([, list]) => list).filter(d => !d.online);
        const source = [...new Set(items.map(([r]) => r.sourceName))].join(' und ');
        d$('#take-title').textContent = `${names.length === 1 ? `„${names[0]}“` : `${names.length} Programme`} in ${source} übernehmen?`;
        d$('[data-take-text]').textContent = `${everywhere ? 'Das betrifft alle' : 'Das betrifft'} ${devices(ids.size)}${customers > 1 ? ` bei ${customers} Kunden` : ''}. ${source} installiert das Paket einmal über das vorhandene Programm, das dafür geschlossen sein sollte. Künftige Updates kommen von dort${items.some(([, l]) => l.some(d => d.elsewhere === 'winget')) ? ' und nicht mehr über Winget' : ''}.`;
        d$('[data-take-list]').replaceChildren(...items.map(([r, list]) => {
            const box = el('div'); box.append(el('strong', null, r.name), el('span', 'mono fine muted', ` ${r.package} ${r.latest}`));
            const ul = el('ul');
            for (const d of list) ul.append(el('li', null, `${d.name}${d.customer ? `, ${d.customer}` : ''}${d.online ? '' : ' (offline)'}`));
            box.append(ul); return box;
        }));
        d$('[data-take-hint]').textContent = 'Die Geräte kommen nacheinander an die Reihe.' + (off.length ? ' Was offline ist, holt die Übernahme nach, sobald es wieder da ist. Bis dahin lässt sie sich abbrechen.' : '');
        d$('[data-take-ok]').textContent = onDevices(ids.size);
        dialog.showModal();
    }
    d$('[data-take-ok]').addEventListener('click', async e => {
        e.target.disabled = busy = true;
        const answer = await send('Takeover', ready.map(([r, list]) => ({ source: r.source, key: r.key, package: r.package, devices: list.map(d => d.id) })));
        e.target.disabled = busy = false;
        dialog.close();
        if (!answer) return;
        for (const [r] of ready) { chosen.delete(id(r)); expanded.add(id(r)); }
        render();
        window.bastionToast(`${answer.added} ${answer.added === 1 ? 'Übernahme' : 'Übernahmen'} beauftragt.${answer.skipped ? ` ${answer.skipped} übersprungen.` : ''}`, answer.added ? 'ok' : 'warn');
    });
    dialog.addEventListener('click', e => { if (e.target.closest('[data-take-close]')) dialog.close(); });
    const decide = (r, fits) => send('Mapping', { source: r.source, key: r.key, package: r.package, fits });
    async function cancel(jobs) {
        const answer = await send('Cancel', jobs);
        if (answer) window.bastionToast(answer.cancelled ? `${answer.cancelled} ${answer.cancelled === 1 ? 'Übernahme' : 'Übernahmen'} abgebrochen.` : 'Die Übernahme läuft schon.', answer.cancelled ? 'ok' : 'warn');
    }

    function fill() {
        const value = customer.value;
        customer.replaceChildren(new Option('Alle Kunden', ''), ...view.customers.map(c => new Option(c.name, c.id)));
        customer.value = value;
    }
    for (const c of [search, elsewhere]) c.addEventListener('input', render);
    for (const c of [customer, state]) c.addEventListener('change', render);
    all.addEventListener('change', () => { for (const r of rows().filter(usable)) pick(r, shown(r).filter(free), all.checked); render(); });
    run.addEventListener('click', () => ask(rows().filter(usable).map(r => [r, picked(r)]).filter(([, list]) => list.length), false));
    stop.addEventListener('click', async () => {
        const jobs = view.rows.flatMap(r => r.devices).filter(d => d.status === 'waiting' && d.canInstall).map(d => d.job);
        if (await window.bastionConfirm(`Alle wartenden Übernahmen abbrechen? Was gerade läuft, wird fertig.`, { ok: 'Übernahmen abbrechen' })) cancel(jobs);
    });
    fill(); render();
})();
