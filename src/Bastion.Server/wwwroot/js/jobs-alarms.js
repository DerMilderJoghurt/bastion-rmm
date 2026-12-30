// Der Reiter „Jobs“ auf der Seite „Alarme“ (ab 0.100.0): je Job und Gerät der letzte Lauf, ob dazu ein Alarm offen ist und was man damit tun kann.
// Filter stehen wie bei den Checks in der Adresse: s = Status, z = Zustand, beide als „bad,!ok“, mit „!“ ist ausgeschlossen. Fenster und Aufträge stehen in jobs.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-aj]');
    if (!root) return;
    const { el, icon, iconButton, field, input, finds, token } = window.bastionDom, J = window.bastionJobs, { Icons, KindIcons, raw, link, when, status } = J, $ = s => root.querySelector(s);
    const Path = { ack: 'M5 13l4 4L19 7', undo: 'M9 14l-5-5 5-5M4 9h9a6 6 0 0 1 0 12h-2', bell: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 12 0v5l1.500 2h-15z', snooze: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 9-5.200M18 10.500V16H9M4 4l16 16M4.500 16H6', cross: 'M6 6l12 12M18 6L6 18' };
    const Status = { bad: 'Fehlgeschlagen', warn: 'Warnung', running: 'Läuft', waiting: 'Wartet auf Gerät', ok: 'Erfolgreich', expired: 'Verfallen', cancelled: 'Abgebrochen', skipped: 'Übersprungen' }, Order = Object.keys(Status), State = { open: 'Offen', ack: 'Bestätigt', snoozed: 'Zurückgestellt' };
    /** So oft gescheitert in 30 Tagen gilt als wiederkehrend, wie bei den Checks. */
    const Recurring = 3, Color = { running: 'info', waiting: 'info' };
    let params = new URLSearchParams(location.search), rows = null, views = null;

    // ---------- Filter ----------
    const flags = (name, known) => { const list = (params.get(name) || '').split(','); return { in: list.filter(k => k in known), out: list.filter(k => k[0] === '!' && k.slice(1) in known).map(k => k.slice(1)) }; };
    const fits = (f, k) => (!f.in.length || f.in.includes(k)) && !f.out.includes(k);
    function set(name, value) { params.delete(name); for (const v of [value].flat()) if (v) params.append(name, v); }
    function flag(name, f) { set(name, [...f.in, ...f.out.map(k => '!' + k)].join(',')); changed(); }
    const Fields = {
        kind: ['Art', 'Alle Arten', r => [[r.run.kind, bastionSay(r.run.kindText)]]], type: ['Geräteklasse', 'Alle Klassen', r => [[r.type, bastionSay(r.type)]]], customer: ['Kunde', 'Alle Kunden', r => [[r.run.customerId ?? '', r.run.customer || bastionSay('Ohne Kunde')]]],
        ctag: ['Kunden-Tag', 'Alle Tags', r => r.customerTags.map(t => [t, t])], dtag: ['Geräte-Tag', 'Alle Tags', r => r.tags.map(t => [t, t])],
    };
    const chosen = Object.fromEntries(Object.keys(Fields).map(k => [k, { in: new Set(), out: new Set() }])), Not = 'ohne.', inputs = Object.fromEntries([...root.querySelectorAll('.al-filters [name]')].map(i => [i.name, i]));
    const values = key => { const n = new Map(); for (const r of rows ?? []) if (passes(r, key)) for (const [v, t] of Fields[key][2](r)) n.set(v, [v, (n.get(v)?.[1] ?? 0) + 1, t]); return [...n.values()].sort((a, b) => a[2].localeCompare(b[2], bastionLang.numbers, { numeric: true })); };
    const picks = Object.entries(Fields).map(([key, [label, all, of]]) => {
        const f = window.bastionPick.field({ label, all, chosen: chosen[key], names: v => (rows ?? []).flatMap(of).find(x => x[0] === v)?.[1], load: () => values(key), change() { set(key, [...chosen[key].in]); set(Not + key, [...chosen[key].out]); changed(); } });
        root.querySelector(`[data-aj-field="${key}"]`).append(f.knob);
        return f;
    });
    /** Alles außer Status und Zustand. without = diese Auswahl auslassen, für die Zahlen in ihr selbst. */
    function passes(r, without) {
        if (inputs.live.checked && !r.online || inputs.off.checked && !r.enabled || inputs.repeat.checked && r.times < Recurring) return false;
        for (const [key, [, , of]] of Object.entries(Fields)) {
            if (key === without) continue;
            const c = chosen[key], mine = of(r).map(x => x[0]);
            if (c.in.size && !mine.some(v => c.in.has(v)) || mine.some(v => c.out.has(v))) return false;
        }
        const x = r.run, q = inputs.q.value.trim();
        return !q || finds([x.jobName, x.deviceName, x.customer, x.site, bastionSay(x.kindText), bastionSay(x.message), r.alarm?.note].join('\n'), q);
    }
    /** Bestätigte und zurückgestellte verschwinden mit dem Schalter, außer jemand fragt über den Zustand nach ihnen. */
    const counted = (r, z) => !inputs.hide.checked || !r.alarm || r.alarm.state === 'open' || z.in.includes(r.alarm.state);
    const shown = () => {
        const s = flags('s', Status), z = flags('z', State);
        return (rows ?? []).filter(r => passes(r) && counted(r, z) && fits(s, r.run.state) && (r.alarm ? fits(z, r.alarm.state) : !z.in.length));
    };
    function step(name, known, k) {
        const f = flags(name, known), drop = list => list.filter(x => x !== k);
        flag(name, f.in.includes(k) ? { in: drop(f.in), out: [...f.out, k] } : f.out.includes(k) ? { in: f.in, out: drop(f.out) } : { in: [...f.in, k], out: f.out });
    }
    function chips() {
        const s = flags('s', Status), z = flags('z', State), pass = (rows ?? []).filter(r => passes(r)), hits = pass.filter(r => counted(r, z)), by = k => hits.filter(r => r.run.state === k && (!z.in.length && !z.out.length || r.alarm && fits(z, r.alarm.state))).length;
        const pill = (name, known, k, f, n) => {
            const on = f.in.includes(k), off = f.out.includes(k), b = el('button', `al-chip ${Color[k] ?? k}` + (off ? ' off' : ''), on ? icon(Path.ack) : off && icon(Path.cross), `${bastionSay(known[k])} (${n})`);
            b.type = 'button'; b.setAttribute('aria-pressed', String(on)); b.addEventListener('click', () => step(name, known, k));
            b.dataset.tip = on ? 'Noch ein Klick schließt den Eintrag aus.' : off ? 'Ausgeschlossen. Noch ein Klick hebt das auf.' : 'Zeigt diesen Eintrag. Mehrere lassen sich zusammen wählen.';
            return b;
        };
        $('[data-aj-chips="s"]').replaceChildren(...Order.filter(k => k !== 'skipped' || by(k) || s.in.includes(k) || s.out.includes(k)).map(k => pill('s', Status, k, s, by(k))));
        $('[data-aj-chips="z"]').replaceChildren(...Object.keys(State).map(k => pill('z', State, k, z, pass.filter(r => r.alarm?.state === k).length)));
        for (const b of root.querySelectorAll('[data-aj-count]')) b.textContent = rows ? by(b.dataset.ajCount) : '–';
        for (const b of root.querySelectorAll('[data-aj-tile]')) b.classList.toggle('on', s.in.length === 1 && !s.out.length && s.in[0] === b.dataset.ajTile);
        const open = (rows ?? []).filter(r => r.enabled && r.alarm?.state === 'open').length, n = document.querySelector('[data-aj-open]');
        if (n && rows) { n.textContent = open; n.hidden = !open; }
    }
    /** Liest Filter und Schalter aus der Adresse. */
    function fill() {
        for (const [key, c] of Object.entries(chosen)) for (const [to, name] of [[c.in, key], [c.out, Not + key]]) { to.clear(); for (const v of params.getAll(name)) to.add(v); }
        for (const f of picks) f.sync();
        inputs.q.value = params.get('q') || ''; inputs.live.checked = params.get('live') === '1'; inputs.off.checked = params.get('off') !== '1'; inputs.hide.checked = params.get('hide') === '1'; inputs.repeat.checked = params.get('repeat') === '1';
    }
    function changed() { params.set('tab', 'jobs'); window.history.replaceState(null, '', '/alarms?' + params); foot.reset(); draw(); views?.sync(); }
    let typing = 0;
    inputs.q.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => { set('q', inputs.q.value.trim()); changed(); }, 250); });
    for (const name of ['live', 'hide', 'repeat']) inputs[name].addEventListener('change', () => { set(name, inputs[name].checked && '1'); changed(); });
    inputs.off.addEventListener('change', () => { set('off', !inputs.off.checked && '1'); changed(); });
    /** Kachel: zeigt nur diesen Status, ein zweiter Klick wieder alles. */
    for (const b of root.querySelectorAll('[data-aj-tile]')) b.addEventListener('click', () => { const k = b.dataset.ajTile, s = flags('s', Status); flag('s', { in: s.in.length === 1 && s.in[0] === k && !s.out.length ? [] : [k], out: [] }); });
    $('[data-aj-reset]').addEventListener('click', () => { params = new URLSearchParams(); fill(); changed(); });
    $('[data-aj-refresh]').addEventListener('click', () => load());

    // ---------- Aktionen ----------
    const pair = r => `${r.run.job}:${r.run.device}`, send = async (handler, items, more) => { if (await J.act(handler, { items: items.map(pair).join(','), ...more })) load(); };
    const may = r => r.act, alarmed = r => may(r) && !!r.alarm, open = r => ['waiting', 'running'].includes(r.run.state), again = r => r.run.run && !open(r), only = r => ({ id: r.run.device, name: r.run.deviceName });
    const rerun = r => J.run({ id: r.run.job, name: r.run.jobName, kind: r.run.kind }, { only: only(r), done: load }), settle = items => J.settle(items.map(r => J.asItem(r.run)), load);
    const local = t => new Date(t - new Date(t).getTimezoneOffset() * 6e4).toISOString().slice(0, 16);
    function snooze(items) {
        const f = bastionDialog(items.length === 1 ? 'Alarm zurückstellen' : 'Alarme zurückstellen', 'pm-dialog vl-small'), until = input(local(Date.now() + 864e5), { type: 'datetime-local' }), note = input('', { lines: 3, max: 500, placeholder: 'zum Beispiel: bekannt, wird am Freitag behoben' }), error = J.errorLine();
        until.min = local(Date.now());
        f.content.append(items.length === 1 ? el('p', null, raw('strong', null, items[0].run.jobName), ' ', el('span', null, 'auf'), ' ', raw('strong', null, items[0].run.deviceName)) : el('p', null, `${items.length} Alarme`),
            el('p', 'muted', 'Bis zu diesem Zeitpunkt zählt der Alarm nicht als offen. Der Job läuft weiter wie geplant. Ist er wieder erfolgreich, schließt sich der Alarm von selbst.'), field('Zurückstellen bis', until), field('Notiz (optional)', note, 'Steht am Alarm und im Activity Feed.'), error);
        f.ok.textContent = 'Zurückstellen';
        f.ok.addEventListener('click', async () => {
            const at = new Date(until.value);
            if (!(at > new Date())) { J.say(error, 'Der Zeitpunkt muss in der Zukunft liegen.'); until.focus(); return; }
            f.ok.disabled = true;
            const r = await J.post('Snooze', { items: items.map(pair).join(','), until: at.toISOString(), note: note.value });
            f.ok.disabled = false;
            if (!r.ok) { J.say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); load();
        });
        note.focus();
    }
    const target = r => ({ check: r.run.job, device: r.run.device, kind: 'job', name: `${r.run.jobName}: ${r.run.deviceName}` });
    /** Ein gescheiterter Lauf gilt danach als erledigt, eine Warnung wird bestätigt. */
    const solve = items => { const ack = items.every(r => r.run.ack), one = items.length === 1 ? items[0] : null; window.bastionAlarm.finish(items.map(target), { page: '/jobs', handler: ack ? 'Acknowledge' : 'Confirm', run: one && again(one) ? () => rerun(one) : null, done: load }); };
    const table = $('table.aj-table'), bulk = bastionBulk(table, {
        one: 'Eintrag', many: 'Einträge',
        actions: [
            { label: 'Noch einmal ausführen', when: items => items.some(again), run: items => rerunAll(items.filter(again)) },
            { label: 'Erledigen …', when: items => items.some(alarmed), run: items => solve(items.filter(alarmed)) },
            { label: 'Bestätigen', when: items => items.some(r => alarmed(r) && r.alarm.state !== 'ack'), run: items => send('Confirm', items.filter(r => alarmed(r) && r.alarm.state !== 'ack')) },
            { label: 'Zurückstellen', when: items => items.some(alarmed), run: items => snooze(items.filter(alarmed)) },
            { label: 'Wieder öffnen', when: items => items.some(r => alarmed(r) && r.alarm.state !== 'open'), run: items => send('Reopen', items.filter(r => alarmed(r) && r.alarm.state !== 'open')) },
            { label: 'Als erledigt markieren', when: items => items.some(r => r.run.ack), run: items => settle(items.filter(r => r.run.ack)) },
        ],
    });
    async function rerunAll(items) {
        if (items.length === 1) { rerun(items[0]); return; }
        const power = items.some(r => r.run.kind === 'power');
        if (!await bastionConfirm(power ? 'Die Zeitpläne bleiben, wie sie sind. Manche Geräte starten dabei neu oder fahren herunter.' : 'Die Zeitpläne bleiben, wie sie sind.', { title: `${items.length} Einträge noch einmal ausführen?`, ok: 'Jetzt ausführen', items: items.map(r => `${r.run.jobName} (${r.run.deviceName})`) })) return;
        let bad = null, n = 0;
        // Je Job ein Auftrag für alle seine Geräte.
        for (const [job, list] of Map.groupBy(items, r => r.run.job)) { const a = await J.post('Run', { jobs: job, devices: list.map(r => r.run.device).join(',') }); if (a.ok) n += list.length; else bad ??= a.message; }
        bastionToast(bad ?? `${n} Läufe beauftragt.`, bad ? 'error' : 'ok'); load();
    }
    const history = r => J.history(r.run.job, r.run.device, load);
    function menu(r, x, y) {
        const { item } = window.bastionMenu, state = r.alarm?.state;
        window.bastionMenu(x, y, r.run.jobName, [
            item('history', Icons.hist, 'Verlauf') + item('log', Icons.log, 'Log anzeigen') + item('story', window.bastionAlarm.Icons.past, 'Was war kurz vorher?') + (again(r) ? item('run', Icons.run, 'Noch einmal ausführen') : ''),
            [alarmed(r) && item('solve', window.bastionAlarm.Icons.bulb, 'Erledigen …') + (state === 'ack' ? item('reopen', Path.undo, 'Bestätigung zurücknehmen') : item('ack', Path.ack, 'Bestätigen')) + (state === 'snoozed' ? item('reopen', Path.bell, 'Zurückstellen aufheben') : item('snooze', Path.snooze, 'Zurückstellen')), r.run.ack && item('done', Icons.done, 'Als erledigt markieren')].filter(Boolean).join(''),
            item('job', Icons.job, 'Job öffnen') + item('device', Icons.pc, 'Gerät öffnen'),
        ].filter(Boolean), what => ({
            solve: () => solve([r]), story: () => window.bastionAlarm.story(target(r), load), history: () => history(r), log: () => J.log(r.run.id, load), run: () => rerun(r), ack: () => send('Confirm', [r]), snooze: () => snooze([r]), reopen: () => send('Reopen', [r]), done: () => settle([r]),
            job: () => { location.href = `/jobs?open=${r.run.job}&view=runs`; }, device: () => { location.href = `/devices/${r.run.device}?tab=jobs`; },
        })[what]?.());
    }

    // ---------- Tabelle ----------
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const at = r => r.run.started ?? r.run.slot;
    function situation(a, times) {
        const more = times > 1 && ` · ${times}× in 30 Tagen`;
        if (!a) return el('span', 'muted', J.Dash);
        if (a.state === 'open') return el('div', 'al-state', el('span', null, 'Offen'), el('small', 'muted', `seit ${when(a.since)}`, more));
        const b = el('span', 'badge ck-status ' + (a.state === 'ack' ? 'info' : 'al-later'), State[a.state]);
        b.dataset.tip = [a.until && `${bastionSay('Zurückgestellt bis')} ${when(a.until)}`, a.by, a.note].filter(Boolean).join('\n');
        return el('div', 'al-state', b, el('small', 'muted', a.until ? `bis ${when(a.until)}` : el('span', null, 'von ', raw('span', null, a.by))));
    }
    function row(r) {
        const lage = () => { const s = situation(r.alarm, r.times); if (r.solved) s.append(window.bastionAlarm.known(target(r), load)); return s; };
        const x = r.run, dot = el('i', 'al-dot' + (r.online ? ' on' : '')), n = r.next, a = r.alarm, acts = el('span'); dot.dataset.tip = r.online ? 'Online' : 'Offline';
        const name = el('button', 'ck-open', raw('strong', null, x.jobName)), text = el('button', 'ck-msg', x.message || J.Dash); name.type = text.type = 'button'; name.dataset.rowToggle = '';
        name.addEventListener('click', () => history(r)); text.addEventListener('click', () => J.log(x.id, load));
        const put = (path, tip, click, cls, on) => { const b = iconButton(path, tip, click, cls); b.disabled = !on; acts.append(b); };
        put(Icons.run, open(r) ? 'Der Job läuft gerade oder wartet auf das Gerät' : 'Noch einmal ausführen', () => rerun(r), 'ck-run', again(r));
        const acked = a?.state === 'ack', asleep = a?.state === 'snoozed';
        put(acked ? Path.undo : Path.ack, !a ? 'Es gibt gerade keinen Alarm' : acked ? 'Bestätigung zurücknehmen' : 'Bestätigen', () => send(acked ? 'Reopen' : 'Confirm', [r]), acked ? 'al-undo' : 'al-ack', alarmed(r));
        put(asleep ? Path.bell : Path.snooze, !a ? 'Es gibt gerade keinen Alarm' : asleep ? 'Zurückstellen aufheben' : 'Zurückstellen', () => asleep ? send('Reopen', [r]) : snooze([r]), 'al-snooze', alarmed(r));
        put(Icons.done, x.ack ? 'Erledigt: schließt den Alarm. Scheitert der Job wieder, kommt ein neuer.' : 'Hier gibt es nichts zu erledigen', () => settle([r]), 'al-ack', x.ack);
        const more = iconButton(Icons.dots, 'Weitere Aktionen', () => { const b = more.getBoundingClientRect(); menu(r, b.right - 240, b.bottom + 4); }); acts.append(more);
        const tr = el('tr', r.enabled ? null : 'ck-off', bulk.cell(pair(r), `${x.jobName} (${x.deviceName})`, r), mark(el('td', null, status(x)), bastionSay(x.stateText)), el('td', 'al-customer', x.customer ? raw('span', null, x.customer) : el('span', 'muted', 'Ohne Kunde')),
            mark(el('td', null, el('div', 'al-device', dot, el('span', null, link(`/devices/${x.device}?tab=jobs`, x.deviceName, 'host-link'), x.site && raw('small', 'muted', x.site)))), x.deviceName), mark(el('td', null, el('div', 'ck-name', el('span', 'ck-ico', icon(KindIcons[x.kind] ?? Icons.job)), el('span', null, name, el('small', 'muted', x.kindText)))), x.jobName),
            el('td', 'ck-msg-cell', text), mark(el('td', 'nowrap', when(at(r), x.zone)), undefined, at(r)), mark(el('td', 'nowrap', n.at ? when(n.at, x.zone) : el('span', 'muted', n.text)), undefined, n.at ?? 0), mark(el('td', null, lage()), bastionSay(a ? State[a.state] : 'Kein Alarm')), el('td', 'ck-acts', acts));
        tr.sortItem = r; tr.dataset.newTab = `/jobs?open=${x.job}&view=runs`;
        tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(r, e.clientX, e.clientY); });
        return tr;
    }
    const Rank = { state: r => Order.indexOf(r.run.state), alarm: r => r.alarm ? Object.keys(State).indexOf(r.alarm.state) : 9 };
    window.bastionSort.values(table, (r, key) => Rank[key]?.(r), { state: ['Schlechteste zuerst', 'Beste zuerst'], alarm: ['Offene zuerst', 'Offene zuletzt'] });
    const foot = bastionPaging.footerAfter(table.closest('.table-scroll'), 'alarm-jobs', () => draw()), filter = bastionFilter.attach(table, { items: shown, row, change: () => { foot.reset(); draw(); } });
    function draw() {
        chips();
        const page = foot.slice(filter.apply(shown())), out = page.map(row);
        if (!out.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : 'Noch ist kein Job gelaufen.'); td.colSpan = table.tHead.rows[0].cells.length; out.push(el('tr', null, td)); }
        table.tBodies[0].replaceChildren(...out); bulk.sync();
    }
    async function load() {
        const r = await J.get('Alarms');
        if (!r) return;
        // Schlechteste zuerst, darunter der neueste Lauf oben.
        rows = r.rows.sort((a, b) => Rank.state(a) - Rank.state(b) || at(b) - at(a)); filter.refresh(); for (const f of picks) f.sync(); draw(); views?.sync();
    }

    const knob = $('[data-aj-menu]'), saved = JSON.parse($('[data-aj-views]').textContent), query = p => { const q = new URLSearchParams(p); q.set('tab', 'jobs'); q.sort(); return { query: q.toString() }; };
    // Dieselben Vorlagen wie bei den Checks. Eine von dort führt auf den anderen Reiter.
    if (saved) views = window.bastionViews({
        menu: knob, listEl: $('[data-aj-list-views]'), list: saved.map(v => ({ ...v, state: v.value })), url: '/api/me/alarm-views', token: token(), scope: () => 'jobs', state: () => query(params), full: s => query(String(s?.query || '')),
        apply(s, scope) { if (scope !== 'jobs') { location.href = '/alarms?' + (s?.query || ''); return; } params = new URLSearchParams(String(s?.query || '')); fill(); changed(); },
    });
    else knob.hidden = true;
    fill(); draw(); load();
    bastionFresh.every(() => J.quietly(load));
})();
