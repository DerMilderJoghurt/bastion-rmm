// Checks auf der Geräteseite und auf der Seite eines Netzwerkgeräts (ab 0.76.0). Den Dialog zum Einstellen und die Einzelansicht teilen sich mehrere Seiten, siehe check-form.js und check-detail.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-checks]');
    if (!root) return;
    const { el, icon, button, iconButton } = window.bastionDom, C = window.bastionChecks, { Icons, when } = C;
    const data = JSON.parse(root.querySelector('[data-ck-data]').textContent), base = root.dataset.base, edit = data.canEdit;
    // Bei einem Netzwerkgerät misst ein anderes Gerät, sonst das Gerät selbst.
    const via = data.monitor, away = via ? `Das Überwachungsgerät „${via.name}“ ist gerade nicht verbunden` : 'Das Gerät ist gerade nicht verbunden';
    const sensors = new Map(data.sensors.map(s => [s.id, s]));
    const $ = name => root.querySelector(`[data-ck-${name}]`), body = $('rows'), table = body.closest('table');
    const url = (handler, args = {}) => `${base}?${new URLSearchParams({ handler, ...args })}`;
    const say = r => { if (r.message) window.bastionToast(r.message, r.ok ? { bad: 'error', warn: 'warn', unknown: 'warn' }[r.extra?.status] || 'ok' : 'error'); return r.ok; };
    const running = new Set();
    let list = [], online = false, seen = '', view = null, wanted = new URLSearchParams(location.search).get('check');

    const ref = r => ({ check: r.id, device: data.device.id, name: `${r.name}: ${data.device.name}`, hot: r.alarmed, handled: r.alarm });
    const act = async (handler, args) => { const r = await C.post(url(handler), args); await load(true); return r; };
    const may = what => window.bastionMay('checks.edit.' + what);
    const bulk = edit && window.bastionBulk(table, {
        need: 'checks.edit.delete',
        one: 'Check', many: 'Checks', final: false, text: items => deleteText(items), remove: r => C.post(url('CheckDelete'), { ids: r.id }), done: () => load(true),
        actions: [{ label: 'Sofort ausführen', need: 'checks.edit.run', when: items => items.some(r => r.enabled && !r.problem), run: items => run(items.filter(r => r.enabled && !r.problem).map(r => r.id)) }, ...C.alarmBulk(ref, () => load(true)), { label: 'Einschalten', need: 'checks.edit.switch', run: items => toggle(items, true) }, { label: 'Ausschalten', need: 'checks.edit.switch', run: items => toggle(items, false) }],
    });
    function deleteText(items) {
        const packed = items.some(r => r.package);
        return [items.some(r => r.auto) && 'Der automatische Ping-Check gehört zum Haken „Ping“ am Netzwerkgerät. Der geht damit auch aus.', packed && 'Checks aus einem Paket fallen nur an diesem Gerät weg.', C.Trashed].filter(Boolean).join('\n\n');
    }

    // ---------- Aktionen ----------
    async function run(ids) {
        const mine = ids.length ? ids : list.filter(r => r.enabled && !r.problem).map(r => r.id);
        if (!mine.length) { window.bastionToast(data.cloud ? 'Hier ist kein Check eingeschaltet.' : 'Auf diesem Gerät ist kein Check eingeschaltet.', 'info'); return; }
        mine.forEach(id => running.add(id)); render();
        const r = await C.post(url('CheckRun'), { ids: ids.join(',') });
        mine.forEach(id => running.delete(id));
        C.ran(r, mine.length === 1 ? () => open(mine[0]) : null); await load(true);
    }
    async function toggle(items, on) { say(await act('CheckToggle', { ids: items.map(r => r.id).join(','), on })); }
    async function remove(r) {
        if (!await window.bastionConfirm(deleteText([r]), { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
        if (say(await act('CheckDelete', { ids: r.id }))) view?.close();
    }
    const openForm = (sensor, o) => C.form({ sensor, zone: data.zone, test: values => C.post(url('CheckTest'), values, true), save: values => C.post(url('CheckSave'), values, true), done: () => load(true), ...o });
    function create() {
        if (!data.supported) { window.bastionToast(`Dafür braucht das Gerät mindestens Agent ${data.minAgent}.`, 'error'); return; }
        // Was der Server auswertet, meint ohne Adresse das Netzwerkgerät selbst, mit dem Zugang von dort.
        C.pick(data.sensors, data.plans, s => openForm(s, { title: `Neuer Check: ${s.title}`, check: null, preset: via && { name: `${s.title} ${data.device.name}`, settings: s.server ? {} : { [s.subject]: data.device.address } } }));
    }
    function change(r) {
        const s = sensors.get(r.sensor);
        if (!s) { window.bastionToast('Der Sensor dieses Checks fehlt.', 'error'); return; }
        let d;
        d = C.edit(r, s, {
            zone: data.zone, url, link: r.detached && linkButton(r, () => d.close()),
            // Nach dem Abkoppeln ist es ein neuer Check, die offene Einzelansicht zeigt dann den.
            done: answer => { if (r.package && view) wanted = answer.extra.id; load(true); },
        });
    }
    function linkButton(r, before) {
        const b = button('', 'small ck-violet', () => { before(); attach(r); });
        b.append(icon(Icons.link), ' Wieder mit Paket verknüpfen');
        if (r.detached.problem) { b.disabled = true; b.title = r.detached.problem; }
        return b;
    }
    async function detach(r) { say(await act('CheckDetach', { check: r.id })); }
    /** Zeigt erst, was sich ändert. */
    async function attach(r) {
        const p = await C.get(url('CheckAttach', { check: r.id }));
        if (!p.ok) { say(p); await load(true); return; }
        const table = p.differences.length ? el('div', null, el('p', null, `Diese Werte werden vom Paket „${p.package.name}“ übernommen:`), el('ul', 'ck-diff', ...p.differences.map(x => el('li', null, el('strong', null, x.what), el('span', null, x.before), el('span', 'arrow', '→'), el('b', null, x.after)))))
            : el('div', 'notice info-box', 'Keine Abweichungen, die Werte sind bereits identisch.');
        const go = button('', 'ck-violet', async () => {
            go.disabled = true;
            const answer = await act('CheckAttach', { check: r.id });
            if (say(answer)) { d.close(); view?.close(); } else go.disabled = false;
        });
        go.append(icon(Icons.link), ' Verknüpfen & übernehmen');
        const d = C.dialog('ck-attach', C.head('Vorschau: Wieder verknüpfen', () => d.close()), table, p.off && el('p', null, 'Im Paket ist der Check ausgeschaltet. Er läuft danach hier nicht mehr.'), el('p', 'fine', 'Die bisherigen Messungen bleiben erhalten.'), el('div', 'modal-actions', button('Abbrechen', 'secondary', () => d.close()), go));
    }
    async function inPackage(r) {
        const p = await C.get(url('CheckInPackage', { check: r.id })), s = sensors.get(r.sensor);
        if (!p.ok || !s) { say(p); return; }
        openForm(s, {
            title: `Check im Paket „${p.package.name}“ bearbeiten`, check: p.edit, ok: 'Für alle Geräte speichern', okClass: 'ck-orange', save: values => C.post(url('CheckInPackage'), values, true),
            note: el('div', 'notice warn-box ck-warn', icon(Icons.warn), el('span', null, p.devices === 1 ? 'Diese Änderung gilt für das eine Gerät, das diesen Check aus dem Paket bezieht.' : `Diese Änderung gilt für alle ${p.devices} Geräte, die diesen Check aus dem Paket beziehen.`)),
        });
    }
    const trash = () => C.trash.open({ load: () => C.get(url('CheckTrash')), edit, base: () => base, done: () => load(true) });

    // ---------- Liste ----------
    /** Hinter den drei Punkten und mit der rechten Maustaste auf der Zeile. Dort steht auch, was in der Zeile eigene Knöpfe hat. */
    function menu(r, x, y, whole) {
        const { item } = window.bastionMenu, sections = [], off = (when, why) => when ? `disabled data-tip="${why}"` : '';
        const packages = data.canPackages ? item('packages', Icons.box, 'Zur Pakete-Übersicht') : '';
        if (r.package) sections.push(item('inside', Icons.edit, 'Im Paket bearbeiten', off(!data.canEditPackages, 'Dafür brauchst du das Recht für alle Kunden')) + packages, may('change') ? item('detach', Icons.unlink, 'Nur abkoppeln (ohne zu bearbeiten)') : '');
        else if (r.detached) sections.push((may('change') ? item('attach', Icons.link, 'Wieder mit Paket verknüpfen', off(r.detached.problem, r.detached.problem)) : '') + packages);
        if (may('delete')) sections.push(item('delete', Icons.trash, 'Löschen', '', 'danger'));
        const why = blocked(r), first = whole && [item('open', Icons.eye, 'Check-Ergebnis öffnen') + (edit ? (may('run') ? item('run', Icons.play, 'Jetzt ausführen', window.bastionMenu.off(why)) : '') + (may('change') ? item('change', r.package ? Icons.unlink : Icons.edit, r.package ? 'Vom Paket abkoppeln und bearbeiten' : 'Bearbeiten') : '')
            + (may('switch') ? item('toggle', 'M12 4v8M7.5 7a7 7 0 1 0 9 0', r.enabled ? 'Ausschalten' : 'Einschalten', off(r.locked, bastionSay('Im Paket ausgeschaltet'))) : '') : '')];
        window.bastionMenu(x, y, whole ? r.name : bastionSay('Alarme & Checks'), edit ? [...(first || []), C.alarmMenu(r.alarmed, r.alarm), item('story', window.bastionAlarm.Icons.past, 'Was war kurz vorher?'), ...sections] : first, what => ({ solve: () => C.alarm.solve([ref(r)], () => load(true), may('run') && !blocked(r) ? () => run([r.id]) : null), story: () => window.bastionAlarm.story(ref(r), () => load(true)), open: () => open(r.id), run: () => run([r.id]), change: () => change(r), toggle: () => toggle([r], !r.enabled), ack: () => C.alarm.ack([ref(r)], () => load(true)), reopen: () => C.alarm.reopen([ref(r)], () => load(true)), snooze: () => C.alarm.snooze([ref(r)], ref(r).name, () => load(true)), inside: () => inPackage(r), packages: () => { location.href = '/assignments?section=packages'; }, detach: () => detach(r), attach: () => attach(r), delete: () => remove(r) })[what]());
    }
    function source(r) {
        if (r.package) {
            const p = r.package, pill = el(p.href ? 'a' : 'span', 'ck-src', icon(Icons.link), el('span', null, 'Paket: ', p.name));
            if (p.href) pill.href = p.href;
            pill.dataset.tip = (p.assignment ? `Aus Paket „${p.name}“ über die Zuweisung „${p.assignment.name}“.` : `Aus Paket „${p.name}“, das für alle Geräte gilt.`) + (p.href ? ' ' + bastionSay('Klicken zum Öffnen.') : '');
            return pill;
        }
        if (r.auto) { const pill = el('span', 'ck-src own', 'Automatisch'); pill.dataset.tip = 'Angelegt durch den Haken „Ping“ am Netzwerkgerät.'; return pill; }
        if (r.detached) { const pill = el('span', 'ck-src loose', 'Paket (abgekoppelt)'); pill.dataset.tip = `Kam ursprünglich aus dem Paket „${r.detached.name}“. Änderungen dort gelten hier nicht mehr.`; return pill; }
        return el('span', 'ck-src own', 'Manuell');
    }
    /** Warum sich der Check gerade nicht ausführen lässt. */
    const blocked = r => !r.enabled ? 'Der Check ist ausgeschaltet' : r.status === 'setup' ? 'In Einrichtung laufen keine Checks' : r.status === 'held' ? 'Die Wartung lässt die Checks pausieren' : r.problem || (!online ? away : running.has(r.id) ? 'Ausführung angefordert …' : null);
    function row(r) {
        const s = sensors.get(r.sensor), busy = running.has(r.id), name = el('button', 'ck-open', el('strong', null, r.name)), status = el('td', null, busy ? el('span', 'badge info ck-status', 'Ausführung angefordert …') : C.state(r));
        name.type = 'button'; name.dataset.rowToggle = ''; name.addEventListener('click', () => open(r.id));
        if (r.problem && r.enabled) { const w = el('span', 'ck-mark', icon(Icons.warn)); w.dataset.tip = r.problem; status.append(w); }
        else if (r.stale) { const w = el('span', 'ck-mark', icon(Icons.warn)); w.dataset.tip = 'Seit mehreren Intervallen ist keine Messung angekommen.'; status.append(w); }
        const text = el('button', 'ck-msg', r.message || (r.status === 'pending' ? 'Noch nicht gemessen' : '–'));
        text.type = 'button'; text.dataset.rowToggle = ''; text.addEventListener('click', () => open(r.id));
        const sw = C.switcher(r.enabled, 'Check ein- oder ausschalten'), box = sw.querySelector('input'), on = el('td', null, sw);
        on.dataset.filter = r.enabled ? 'Aktiv' : 'Inaktiv';
        box.disabled = !edit || !may('switch') || r.locked; if (r.locked) sw.dataset.tip = 'Im Paket ausgeschaltet';
        // Der Schalter springt erst um, wenn der Server es gespeichert hat.
        box.addEventListener('click', e => { e.preventDefault(); toggle([r], !r.enabled); });
        const acts = el('td', 'ck-acts');
        if (edit) {
            const go = iconButton(Icons.play, busy ? 'Jetzt ausführen' : blocked(r) || 'Jetzt ausführen', () => run([r.id]), 'ck-run'), change1 = r.package ? iconButton(Icons.unlink, 'Vom Paket abkoppeln und bearbeiten', () => change(r), 'ck-unlink') : iconButton(Icons.edit, 'Bearbeiten', () => change(r));
            go.disabled = !!blocked(r);
            const dots = iconButton(Icons.more, 'Weitere Aktionen', b => { const at = b.getBoundingClientRect(); menu(r, at.right - 250, at.bottom + 4); });
            acts.append(el('span', null, may('run') && go, may('change') && change1, dots));
        }
        const tr = el('tr', r.enabled ? null : 'ck-off', edit && bulk.cell(r.id, r.name, r), el('td', null, el('div', 'ck-name', C.sensorIcon(s), el('span', null, name, el('small', 'muted', r.sensorTitle, r.address ? ` · ${r.address}` : '')))), status, el('td', 'ck-msg-cell', text), el('td', 'nowrap', r.at ? when(r.at) : el('span', 'muted', '–')), el('td', 'nowrap', r.live ? el('span', 'ck-live', 'Live') : r.edit.dailyAt?.length > 2 ? Object.assign(el('span', null, r.every), { title: bastionSay(C.rhythm(r.edit, true)) }) : r.every), el('td', null, source(r)), on, acts);
        tr.dataset.check = r.id;
        const own = new URL(location.href); own.searchParams.set('check', r.id); own.hash = ''; if (!via && !own.pathname.startsWith('/network-devices/')) own.searchParams.set('tab', 'checks');
        tr.dataset.newTab = own.pathname + own.search;
        tr.addEventListener('contextmenu', e => { if (!e.shiftKey) { e.preventDefault(); menu(r, e.clientX, e.clientY, true); } });
        return tr;
    }
    function render() {
        const q = $('search').value.trim().toLowerCase(), hits = list.filter(r => !q || [r.name, r.sensorTitle, r.address, r.message, r.package?.name, r.detached?.name].some(t => t?.toLowerCase().includes(q)));
        body.replaceChildren(...hits.map(row));
        if (!hits.length) { const td = el('td', 'empty-row', list.length ? 'Kein Check passt zur Suche.' : via === null ? 'Ohne Überwachungsgerät kann hier nichts messen.' : data.cloud ? 'Für dieses Microsoft 365 gibt es noch keine Checks.' : 'Für dieses Gerät gibt es noch keine Checks.'); td.colSpan = 9; body.append(el('tr', null, td)); }
        // Bestätigte und zurückgestellte stehen für sich, sie zählen nicht mehr als Alarm.
        const count = kind => list.filter(r => r.alarm ? r.alarm.kind === kind : r.status === kind || kind === 'warn' && r.status === 'unknown').length;
        $('sum').replaceChildren(...[['bad', 'Kritisch'], ['warn', 'Warnung'], ['ack', 'Bestätigt'], ['snoozed', 'Zurückgestellt'], ['ok', 'OK'], ['quiet', 'Ohne Alarm'], ['unchecked', 'Nicht geprüft'], ['setup', 'In Einrichtung'], ['held', 'Pausiert'], ['starting', 'Wartet nach Start']].filter(([k]) => count(k)).map(([k, t]) => el('span', k, el('i'), el('b', null, count(k)), ` ${t}`)));
        const all = $('all'); if (all) { all.disabled = !online || !list.some(r => r.enabled && !r.problem && r.status !== 'setup' && r.status !== 'held') || running.size > 0; all.title = online ? '' : away; }
        $('note').hidden = data.supported || !list.length;
        $('note').textContent = via ? `Checks brauchen auf dem Überwachungsgerät „${via.name}“ mindestens Agent ${data.minAgent}. Bis zum Update prüft Bastion nur, ob das Netzwerkgerät antwortet.` : `Checks brauchen am Gerät mindestens Agent ${data.minAgent}. Bis zum Update misst es nichts.`;
    }
    function dot(level) {
        const i = document.querySelector('[data-checks-dot]');
        if (!i) return;
        i.className = 'tab-dot' + (level ? ' ' + level : ''); i.hidden = !level;
        i.dataset.tip = level === 'bad' ? 'Mindestens ein Check ist kritisch' : 'Mindestens ein Check hat eine Warnung';
    }
    async function load(force) {
        const r = await C.get(url('Checks'));
        if (!r.ok) { if (force) say(r); return false; }
        const text = JSON.stringify(r);
        if (text === seen && !force) return;
        seen = text; list = r.checks; C.trash.count($('trash-count'), r.trash); online = r.online;
        dot(r.dot); render();
        if (view) { const next = list.find(x => x.id === view.id); if (next) view.update(next); else view.close(); }
        if (wanted) { const id = wanted; wanted = null; open(id); }
    }

    // ---------- Einzelansicht ----------
    const link = id => { const u = new URL(location.href); if (id) u.searchParams.set('check', id); else u.searchParams.delete('check'); history.replaceState(history.state, '', u); };
    function open(id) {
        const r = list.find(x => x.id === id), s = r && sensors.get(r.sensor);
        if (!s) { link(null); return; }
        const mine = view = C.open({
            row: r, sensor: s, agent: data.device.id, device: data.device, canEdit: edit, closed: () => { if (view === mine) { view = null; link(null); } }, run: () => run([id]), remove: () => remove(list.find(x => x.id === id)), toggle: on => toggle([list.find(x => x.id === id)], on),
            certify: async certificate => { say(await act('CheckCertificate', { check: id, certificate })); },
            url: (from, to, hours) => url('CheckResults', { check: id, hours, ...(hours ? {} : { from: from.toISOString(), to: to.toISOString() }) }),
            edit: () => change(list.find(x => x.id === id)),
        });
        link(id);
    }

    $('search').addEventListener('input', render);
    $('all')?.addEventListener('click', () => run([]));
    $('new')?.addEventListener('click', create);
    $('trash').addEventListener('click', trash);
    // Ausgeführt aus einem Menü, zum Beispiel über die drei Punkte oben.
    document.addEventListener('bastion:checks', e => {
        if (e.detail.device !== data.device.id) return;
        for (const r of list) if (r.enabled && !r.problem) running[e.detail.busy ? 'add' : 'delete'](r.id);
        if (e.detail.busy) render(); else load(true);
    });
    // Mit einem Check im Live-Betrieb läuft die Ansicht im Takt der Messungen mit.
    bastionFresh.every(() => load(), { seconds: () => list.some(r => r.live && r.enabled) ? 5 : 15, always: true, busy: () => running.size || !view && bastionFresh.busy() });
    load(true);
})();
