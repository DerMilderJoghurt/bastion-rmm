// Seite „Alarme“ (ab 0.76.0): alle Checks aller Geräte, die man sehen darf, als Liste, als Tabelle nach Kunden und je Gerät gezählt.
// Filter, Reihenfolge und Seite stehen in der Adresse. Der Server filtert und schickt immer nur eine Seite.
(() => {
    'use strict';
    const root = document.querySelector('[data-alarms]');
    if (!root) return;
    const { el, icon, button, iconButton } = window.bastionDom, C = window.bastionChecks, { Icons, when } = C;
    const data = JSON.parse(root.querySelector('[data-al-data]').textContent), sensors = new Map(data.sensors.map(s => [s.id, s]));
    const $ = (name, value) => root.querySelector(`[data-al-${name}${value === undefined ? '' : `="${value}"`}]`), box = $('list');
    const Path = { cross: 'M6 6l12 12M18 6L6 18',
        bad: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM9 9l6 6M15 9l-6 6', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01', ok: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8 12.5l2.700 2.700L16 9.800',
        silent: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 9-5.200M18 10.500V16H9M4 4l16 16M4.500 16H6', never: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8 12h8', off: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM10 9v6M14 9v6',
        ...C.AlarmIcons, contact: 'M4 4l16 16M8.500 8.700A8 8 0 0 0 5 11M12 6a12 12 0 0 1 9 4M15 13.500a5 5 0 0 0-3-1M12 18h.01', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6', caret: 'M6 9l6 6 6-6', screen: 'M3 5h18v11H3zM9 20h6M12 16v4', message: 'M4 5h16v11H9l-5 4z', columns: 'M4 5h16v14H4zM9.5 5v14M14.5 5v14',
    };
    const Severity = { bad: 'Kritisch', warn: 'Warnung', ok: 'OK', silent: 'Ohne Alarm', never: 'Nicht gelaufen' }, State = { open: 'Offen', ack: 'Bestätigt', snoozed: 'Zurückgestellt' };
    const All = Object.keys(Severity), Fields = [['sensor', 'Sensor', 'Alle Sensoren'], ['kind', 'Geräteklasse', 'Alle Klassen'], ['customer', 'Kunde', 'Alle Kunden'], ['ctag', 'Kunden-Tag', 'Alle Tags'], ['dtag', 'Geräte-Tag', 'Alle Tags']];
    /** Alles, wonach sich einschließen und ausschließen lässt. In der Adresse steht Ausgeschlossenes unter „nicht.…“. */
    const chosen = Object.fromEntries(['sensor', 'kind', 'customer', 'ctag', 'dtag', 'status', 'device', 'check', 'message', 'day', 'every', 'online', 'state', 'reason', 'site'].map(k => [k, { in: new Set(), out: new Set() }])), Not = 'ohne.';
    const url = (handler, more) => { const q = new URLSearchParams(params); q.set('handler', handler); for (const [k, v] of Object.entries(more || {})) q.set(k, v); return '/alarms?' + q; };
    let params = new URLSearchParams(location.search), answer = null, seen = '', ticket = 0, views = null;
    const ContactSensor = { id: 'contact', title: 'Letzter Kontakt', icon: Path.contact };
    sensors.set(ContactSensor.id, ContactSensor);
    const running = new Set(), opened = new Map(), folded = new Set(), heads = [];

    // ---------- Filter ----------
    const view = () => { const v = params.get('view'); return ['list', 'table', 'devices'].includes(v) ? v : data.prefs.view; }, /** Schwere (s) und Zustand (z) stehen als „bad,warn,!ok“ in der Adresse, mit „!“ ist ausgeschlossen. */
        flags = name => { const known = name === 's' ? Severity : State, list = (params.get(name) || '').split(','); return { in: list.filter(k => k in known), out: list.filter(k => k[0] === '!' && k.slice(1) in known).map(k => k.slice(1)) }; };
    function set(name, value) { params.delete(name); for (const v of [value].flat()) if (v) params.append(name, v); params.delete('p'); }
    const flag = (name, f) => { set(name, [...f.in, ...f.out.map(k => '!' + k)].join(',')); load(); };
    /** Kachel: zeigt nur diese Schwere, ein zweiter Klick wieder alles. */
    function only(k) { const s = flags('s'); flag('s', { in: s.in.length === 1 && s.in[0] === k && !s.out.length ? [] : [k], out: [] }); }
    /** Wie bei jedem Filter: erst dabei, dann ausgeschlossen, dann egal. Die anderen Einträge bleiben, wie sie sind. */
    function step(name, k) {
        const f = flags(name), drop = list => list.filter(x => x !== k);
        flag(name, f.in.includes(k) ? { in: drop(f.in), out: [...f.out, k] } : f.out.includes(k) ? { in: f.in, out: drop(f.out) } : { in: [...f.in, k], out: f.out });
    }
    function pill(name, k, text, f) {
        const on = f.in.includes(k), off = f.out.includes(k), b = el('button', `al-chip ${k}` + (off ? ' off' : ''), on ? icon(Path.ack) : off && icon(Path.cross), text);
        b.type = 'button'; b.setAttribute('aria-pressed', String(on)); b.addEventListener('click', () => step(name, k));
        b.dataset.tip = on ? 'Noch ein Klick schließt den Eintrag aus.' : off ? 'Ausgeschlossen. Noch ein Klick hebt das auf.' : 'Zeigt diesen Eintrag. Mehrere lassen sich zusammen wählen.';
        return b;
    }
    const number = n => C.number(n ?? 0);
    function chips() {
        const s = flags('s'), z = flags('z'), c = answer?.counts || {}, t = answer?.states || {};
        $('severity').replaceChildren(...All.map(k => pill('s', k, `${bastionSay(Severity[k])} (${number(c[k])})`, s)));
        $('state').replaceChildren(...Object.keys(State).map(k => pill('z', k, `${bastionSay(State[k])} (${number(t[k])})`, z)));
        for (const b of root.querySelectorAll('[data-al-count]')) b.textContent = answer ? number(c[b.dataset.alCount]) : '–';
        for (const b of root.querySelectorAll('[data-al-tile]')) b.classList.toggle('on', b.dataset.alTile === 'devices' ? view() === 'devices' : s.in.length === 1 && !s.out.length && s.in[0] === b.dataset.alTile);
        for (const b of root.querySelectorAll('button[data-al-view]')) { b.classList.toggle('on', b.dataset.alView === view()); b.setAttribute('aria-selected', String(b.dataset.alView === view())); }
    }
    const inputs = Object.fromEntries([...root.querySelectorAll('.al-filters [name]')].map(i => [i.name, i]));
    const title = { sensor: data.sensors.map(s => [s.id, s.title]), kind: data.kinds.map(k => [k.id, k.label]), customer: data.customers.map(c => [c.id, c.name]) };
    const values = key => async () => { const r = await C.get(url('Values', { col: key })); if (!Array.isArray(r)) throw new Error(); return r; };
    const picked = key => () => { set(key, [...chosen[key].in]); set(Not + key, [...chosen[key].out]); sync(); load(); };
    const picks = Fields.map(([key, label, all]) => {
        const f = window.bastionPick.field({ label, all, chosen: chosen[key], names: v => title[key]?.find(x => x[0] === v)?.[1], load: values(key), change: picked(key) });
        $('field', key).append(f.knob); return f;
    });
    /** Feld und Spaltenkopf zeigen denselben Filter. */
    function sync() { picks.forEach(f => f.sync()); heads.forEach(h => h.sync()); }
    function fill() {
        for (const [key, c] of Object.entries(chosen)) for (const [set, name] of [[c.in, key], [c.out, Not + key]]) { set.clear(); for (const v of params.getAll(name)) set.add(v); }
        sync();
        inputs.q.value = params.get('q') || '';
        inputs.online.checked = params.get('live') === '1'; inputs.enabled.checked = params.get('off') !== '1'; inputs.repeat.checked = params.get('repeat') === '1'; inputs.handled.checked = params.get('done') !== '1';
    }
    let typing = 0;
    inputs.q.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => { set('q', inputs.q.value.trim()); load(); }, 300); });
    inputs.online.addEventListener('change', () => { set('live', inputs.online.checked && '1'); load(); });
    inputs.enabled.addEventListener('change', () => { set('off', !inputs.enabled.checked && '1'); load(); });
    inputs.handled.addEventListener('change', () => { set('done', !inputs.handled.checked && '1'); load(); });
    inputs.repeat.addEventListener('change', () => { set('repeat', inputs.repeat.checked && '1'); load(); });
    root.querySelectorAll('[data-al-tile]').forEach(b => b.addEventListener('click', () => {
        const k = b.dataset.alTile;
        if (k === 'devices') show('devices');
        else only(k);
    }));
    /** Ansicht und ausgeblendete Spalten der Tabelle merkt sich Bastion je Benutzer. */
    function remember(change) { Object.assign(data.prefs, change); fetch('/api/me/alarm-prefs', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: window.bastionDom.token() }, body: JSON.stringify(data.prefs) }).catch(() => null); }
    function show(name) { params.delete('sort'); params.delete('dir'); params.delete('p'); set('view', name); remember({ view: name }); build(); load(); }
    root.querySelectorAll('button[data-al-view]').forEach(b => b.addEventListener('click', () => show(b.dataset.alView)));
    $('reset').addEventListener('click', () => { params = new URLSearchParams({ view: view() }); build(); fill(); load(); });
    $('refresh').addEventListener('click', () => load());
    /** Spalten der Liste, in der Tabelle die Sensoren mit eigener Spalte. */
    $('more').addEventListener('click', e => {
        const b = e.currentTarget, at = b.getBoundingClientRect();
        e.stopPropagation();
        if (view() === 'table') { kindsMenu(b); return; }
        window.bastionMenu(at.right - 240, at.bottom + 4, bastionSay('Ansicht'), [window.bastionMenu.item('cols', Path.columns, 'Spalten anpassen')], () => box.querySelector('.cols-bar')?.open());
    });

    // Ausgeführt aus dem Menü eines Geräts, zum Beispiel in der Seitenleiste.
    document.addEventListener('bastion:checks', e => {
        for (const r of answer?.rows || []) if (r.agent === e.detail.device && runs(r)) running[e.detail.busy ? 'add' : 'delete'](keyOf(r));
        if (e.detail.busy) draw(); else load(true);
    });

    // ---------- Aktionen ----------
    const { pageOf, tabOf } = C;
    const keyOf = r => `${r.id}:${r.agent}`;
    const { say } = C;
    const again = () => load(true), ref = r => ({ check: r.id, device: r.agent, contact: r.contact, name: `${r.name}: ${r.device}`, hot: r.edit && (r.severity === 'bad' || r.severity === 'warn'), handled: r.state });
    const runs = r => r.enabled && !r.problem && r.online && !r.contact;
    async function run(items) {
        const usable = items.filter(runs);
        if (!usable.length) { window.bastionToast('Davon lässt sich gerade keiner ausführen. Die Geräte müssen verbunden und die Checks eingeschaltet sein.', 'info'); return; }
        usable.forEach(r => running.add(keyOf(r))); draw();
        const byAgent = Map.groupBy(usable, r => r.agent), jobs = [...byAgent], failed = [], total = {};
        let last = null;
        // Je Gerät ein Auftrag, höchstens sechs zugleich.
        await Promise.all(Array.from({ length: Math.min(6, jobs.length) }, async () => {
            for (let job; (job = jobs.shift());) {
                const [, list] = job, r = last = await C.post(`${pageOf(list[0])}?handler=CheckRun`, { ids: list.map(x => x.id).join(',') });
                if (r.ok) total[r.extra.status] = (total[r.extra.status] || 0) + 1; else failed.push(`${list[0].device}: ${r.message}`);
                list.forEach(x => running.delete(keyOf(x)));
            }
        }));
        if (byAgent.size === 1) C.ran(last, usable.length === 1 ? () => open(usable[0]) : null);
        else if (failed.length) window.bastionToast(`${usable.length} Checks ausgeführt, ${failed.length} Geräte haben nicht geantwortet.\n${failed.slice(0, 5).join('\n')}`, 'error');
        else C.ran({ ok: true, message: `${usable.length} Checks ausgeführt.`, extra: { status: total.bad ? 'bad' : total.warn || total.unknown ? 'warn' : 'ok' } });
        await load(true);
    }
    const may = what => window.bastionMay('checks.edit.' + what);
    async function silence(r, on) { say(await C.post('/alarms?handler=Silent', { items: `${r.id}:${r.agent}`, on })); await load(true); }
    /** Hinter den drei Punkten und mit der rechten Maustaste auf der Zeile. */
    function menu(r, x, y) {
        const { item } = window.bastionMenu, sections = [];
        const why = !r.enabled ? 'Der Check ist ausgeschaltet' : r.problem || (!r.online && !r.cloud ? r.net ? 'Das Überwachungsgerät ist gerade nicht verbunden' : 'Das Gerät ist gerade nicht verbunden' : running.has(keyOf(r)) ? 'Ausführung angefordert …' : null);
        if (r.edit && may('alarms')) sections.push(C.alarmMenu(ref(r).hot, r.state));
        sections.push((r.contact ? '' : item('check', Icons.eye, 'Check-Ergebnis öffnen') + (r.edit && may('run') ? item('run', Icons.play, 'Jetzt ausführen', window.bastionMenu.off(why)) : '')) + (r.message ? item('message', Path.message, 'Ganze Meldung anzeigen') : '') + (hot(r) || r.times ? item('story', window.bastionAlarm.Icons.past, 'Was war kurz vorher?') : '') + item('device', Path.screen, r.cloud ? 'Microsoft 365 öffnen' : 'Gerät öffnen'));
        if (r.edit && !r.contact && may('alarms')) sections.push(r.silent ? item('loud', Path.bell, 'Wieder Alarm auslösen', r.silentInPackage ? `disabled data-tip="${bastionSay('Im Paket ist der Alarm ausgeschaltet')}"` : '') : item('silent', Path.snooze, 'Keinen Alarm mehr auslösen'));
        window.bastionMenu(x, y, bastionSay('Alarme & Checks'), sections, what => ({
            solve: () => C.alarm.solve([ref(r)], again, r.enabled && runs(r) && may('run') ? () => run([r]) : null), story: () => window.bastionAlarm.story(ref(r), again), check: () => open(r), run: () => run([r]), message: () => tell(r), device: () => { location.href = pageOf(r); },
            ack: () => C.alarm.ack([ref(r)], again), snooze: () => C.alarm.snooze([ref(r)], ref(r).name, again), reopen: () => C.alarm.reopen([ref(r)], again), silent: () => silence(r, true), loud: () => silence(r, false),
        })[what]());
    }
    const below = b => { const at = b.getBoundingClientRect(); return [at.right - 240, at.bottom + 4]; };
    const right = (row, r) => { row.addEventListener('contextmenu', e => { if (!e.shiftKey) { e.preventDefault(); menu(r, e.clientX, e.clientY); } }); return row; };
    const tell = r => C.message({ status: r.contact ? r.status : r.measured, at: r.at, message: r.message, more: !r.contact && !!r.at }, C.detailsOf(r));
    /** Ein Klick auf die Meldung öffnet dasselbe wie einer auf die Zeile. „Letzter Kontakt“ hat keine Einzelansicht. */
    const read = r => r.contact ? tell(r) : open(r);

    /** Einzelansicht wie auf der Geräteseite. */
    const open = r => C.show(r, sensors.get(r.sensor), () => load(true));

    // ---------- Ansichten ----------
    const hot = r => r.severity === 'bad' || r.severity === 'warn';
    /** Bei Netzwerkgeräten zählt, ob das überwachende Gerät gerade messen kann. */
    const status = r => { if (r.cloud) return el('span', null, 'Microsoft 365'); const s = el('span', null, r.net ? r.online ? 'Wird geprüft' : 'Nicht geprüft' : r.online ? 'Online' : 'Offline'); if (r.net && !r.online) s.dataset.tip = 'Das Überwachungsgerät ist nicht verbunden'; return s; };
    const device = r => { const a = el('a', 'host-link', r.device); a.href = tabOf(r); return a; };
    const presence = r => { const i = el('i', 'al-dot' + (r.online ? ' on' : '')); i.dataset.tip = r.cloud ? 'Microsoft 365' : r.net ? r.online ? 'Wird geprüft' : 'Das Überwachungsgerät ist nicht verbunden' : r.online ? 'Online' : 'Offline'; return i; };
    /** Spalte zum Sortieren, Beschriftung, Filter, immer sichtbar. */
    const Heads = {
        list: [['severity', 'Schwere', 'status'], ['customer', 'Kunde', 'customer'], ['device', 'Gerät', 'device', true], ['sensor', 'Sensor', 'check'], ['message', 'Nachricht', 'message'], ['at', 'Letzter Lauf', 'day'], ['every', 'Intervall', 'every'], ['online', 'Gerätestatus', 'online'], ['state', 'Lage', 'state']],
        devices: [['device', 'Gerät', 'device'], ['customer', 'Kunde', 'customer'], ['site', 'Standort', 'site'], ['kind', 'Geräteart', 'kind'], ['checks', 'Checks', 'status']],
    };
    const SortKinds = {
        severity: ['Schlechteste zuerst', 'Beste zuerst'], checks: ['Beste zuerst', 'Schlechteste zuerst'], at: 'date', every: 'dur', online: ['Online zuerst', 'Offline zuerst'], state: ['Offene zuerst', 'Offene zuletzt'],
        kind: 'rank',
    };
    const sorting = window.bastionSort.list({
        get: () => ({ key: params.get('sort'), dir: params.get('dir') === 'desc' ? -1 : 1 }), set: (key, dir) => { set('sort', key); set('dir', key && dir < 0 ? 'desc' : null); load(); }, kind: k => SortKinds[k],
    });
    let table = null, body = null, bulk = null, foot = null;
    function header([key, label, filter, lock]) {
        const th = el('th', null, sorting.button(key, label));
        th.dataset.sort = key; th.dataset.label = label; if (lock) th.dataset.colLock = '';
        const f = window.bastionPick.head({ label, chosen: chosen[filter], names: v => title[filter]?.find(x => x[0] === v)?.[1], load: values(filter), change: picked(filter), sort: sorting.menu(key) });
        heads.push(f); th.append(f.knob);
        return th;
    }
    function build() {
        heads.length = 0; bulk = null;
        table = el('table', `devices al-table alv-${view()}`); body = el('tbody');
        const row = el('tr'); table.append(el('thead', null, row), body);
        table.dataset.filter = 'own';
        if (view() !== 'table') table.dataset.cols = 'alarms-' + view();
        opened.clear();
        const canEdit = data.canEdit && view() === 'list';
        if (Heads[view()]) row.append(...(canEdit ? [el('th', 'sel')] : []), ...Heads[view()].map(header), ...(view() === 'list' ? [Object.assign(el('th', 'ck-acts', 'Aktionen'))] : []));
        if (view() === 'list') row.lastElementChild.dataset.filter = 'off';
        const scroll = el('div', 'table-scroll', table);
        foot = pager();
        box.replaceChildren(...(view() === 'table' ? [el('div', 'al-fold', el('span', 'remote-spacer'), button('Alle aufklappen', 'ghost small', () => { folded.clear(); draw(); }), button('Alle zuklappen', 'ghost small', () => { for (const r of answer?.rows || []) folded.add('c' + (r.customerId ?? '')); draw(); }), kindsButton())] : []), scroll, foot.host);
        if (canEdit) bulk = window.bastionBulk(table, { one: 'Check', many: 'Checks', actions: [{ label: 'Sofort ausführen', need: 'checks.edit.run', when: items => items.some(runs), run }, ...C.alarmBulk(ref, again)] });
    }
    function pager() {
        const per = el('select', 'select'), range = el('span', 'muted'), numbers = el('div', 'pager al-pager'), host = el('div', 'dev-foot', el('label', 'dev-per', 'pro Seite ', per), range, numbers);
        window.bastionPaging.bindSelect(per, 'alarms', () => { params.delete('p'); load(); });
        const go = (label, page, tip, on) => { const b = el('button', 'icon-button' + (on ? ' on' : ''), label); b.type = 'button'; b.disabled = page < 1 || page > pages; b.setAttribute('aria-label', tip); if (on) b.setAttribute('aria-current', 'page'); b.addEventListener('click', () => { if (page > 1) params.set('p', page); else params.delete('p'); load(); box.querySelector('.table-scroll').scrollTop = 0; }); return b; };
        let pages = 1;
        return { host, per: () => per.value, draw() {
            const { total, page, size } = answer; pages = Math.max(1, Math.ceil(total / size));
            const from = (page - 1) * size;
            range.textContent = total ? `${number(from + 1)}–${number(Math.min(total, from + size))} von ${number(total)}` : '0 von 0';
            const near = [...new Set([1, page - 1, page, page + 1, pages, ...(page < 4 ? [2, 3, 4] : [])])].filter(p => p >= 1 && p <= pages).sort((a, b) => a - b), list = [];
            near.forEach((p, i) => { if (i && p - near[i - 1] > 1) list.push(el('span', 'muted', '…')); list.push(go(String(p), p, `Seite ${p}`, p === page)); });
            numbers.replaceChildren(go('«', page > 1 ? 1 : 0, 'Erste Seite'), go('‹', page - 1, 'Vorherige Seite'), ...list, go('›', page + 1, 'Nächste Seite'), go('»', page < pages ? pages : pages + 1, 'Letzte Seite'));
        } };
    }
    const mark = r => running.has(keyOf(r)) ? el('span', 'badge info ck-status', 'Ausführung angefordert …') : C.state({ status: r.status, reason: r.reason });
    const rhythm = r => { const s = r.live ? el('span', 'ck-live', 'Live') : el('span', r.every ? null : 'muted', r.every || '–'); if (r.rhythm) s.dataset.tip = r.rhythm; return s; };
    /** Offen, bestätigt oder zurückgestellt, darunter seit wann. Nur wo es einen Alarm gibt. */
    const situation = r => hot(r) ? el('div', 'al-state', r.state ? C.alarmMark(r.state) : el('span', null, 'Offen'), el('small', 'muted', `seit ${when(r.since, false)}`, r.times > 1 && ` · ${r.times}× in 30 Tagen`), r.solved && window.bastionAlarm.known(ref(r), again)) : el('span', 'muted', '–');
    const Draw = {
        list(r) {
            const s = sensors.get(r.sensor), name = el('button', 'ck-open', el('strong', null, r.contact ? bastionSay(r.name) : r.name)), text = el('button', 'ck-msg', r.problem && !r.message ? r.problem : r.message || (r.at ? '–' : 'Noch nicht gemessen'));
            name.type = 'button'; name.dataset.rowToggle = ''; name.addEventListener('click', () => open(r));
            text.type = 'button'; text.disabled = r.contact && !r.message; if (!r.contact) text.dataset.rowToggle = ''; text.addEventListener('click', () => read(r));
            const acts = el('td', 'ck-acts'), row = el('span');
            if (r.edit) {
                const go = iconButton(Icons.play, r.problem || (r.online ? 'Jetzt ausführen' : r.net ? 'Das Überwachungsgerät ist gerade nicht verbunden' : 'Das Gerät ist gerade nicht verbunden'), () => run([r]), 'ck-run'); go.disabled = !runs(r) || running.has(keyOf(r));
                const acked = r.state?.kind === 'ack', asleep = r.state?.kind === 'snoozed', undo = () => C.alarm.reopen([ref(r)], again);
                const ack = iconButton(acked ? Path.undo : Path.ack, acked ? 'Bestätigung zurücknehmen' : 'Bestätigen', () => acked ? undo() : C.alarm.ack([ref(r)], again), acked ? 'al-undo' : 'al-ack'), later = iconButton(asleep ? Path.bell : Path.snooze, asleep ? 'Zurückstellen aufheben' : 'Zurückstellen', () => asleep ? undo() : C.alarm.snooze([ref(r)], ref(r).name, again), 'al-snooze');
                ack.disabled = later.disabled = !hot(r);
                row.append(...(r.contact ? [] : [go]), ack, later);
            }
            row.append(iconButton(Icons.more, 'Weitere Aktionen', b => menu(r, ...below(b)))); acts.append(row);
            const tr = el('tr', r.enabled ? null : 'ck-off', bulk && (r.edit ? bulk.cell(keyOf(r), `${r.name} (${r.device})`, r) : bulk.cell()), el('td', null, mark(r)), el('td', 'al-customer', r.customer || el('span', 'muted', 'Ohne Kunde')), el('td', null, el('div', 'al-device', presence(r), el('span', null, device(r), r.site && el('small', 'muted', r.site)))),
                el('td', null, el('div', 'ck-name', C.sensorIcon(s), el('span', null, name, !r.contact && el('small', 'muted', r.sensorTitle, r.address ? ` · ${r.address}` : '')))), el('td', 'ck-msg-cell', text), el('td', 'nowrap', r.at ? when(r.at, false) : el('span', 'muted', '–')), el('td', 'nowrap', rhythm(r)), el('td', 'nowrap', status(r)), el('td', 'nowrap', situation(r)), acts);
            tr.dataset.newTab = C.linkOf(r);
            return right(tr, r);
        },
        /** Klick auf ein Plättchen klappt darunter die Checks mit diesem Status auf, Klick in die Zeile das erste. */
        devices(r) {
            const now = opened.get(r.agent), kinds = Order.filter(k => r.counts[k]);
            const pills = kinds.map(k => {
                const b = el('button', `al-num ${k}` + (now === k ? ' on' : ''), `${number(r.counts[k])} ${bastionSay(Severity[k] || 'Deaktiviert')}`); b.type = 'button'; b.setAttribute('aria-expanded', String(now === k));
                b.addEventListener('click', e => { e.stopPropagation(); if (now === k) opened.delete(r.agent); else opened.set(r.agent, k); draw(); }); return b;
            });
            const tr = el('tr', 'al-open' + (now ? ' on' : ''), el('td', null, el('div', 'al-device', presence(r), device(r))), el('td', null, r.customer), el('td', null, r.site || el('span', 'muted', 'Ohne Standort')), el('td', null, r.kindTitle), el('td', null, el('span', 'al-nums', ...pills)));
            tr.addEventListener('click', e => { if (!e.target.closest('a, button')) (pills[now ? kinds.indexOf(now) : 0] || pills[0])?.click(); });
            if (!now || !kinds.includes(now)) return tr;
            const td = el('td', 'al-under'), box = el('div', 'al-checks', el('span', 'muted', 'Lade …')), below = el('tr', 'al-under-row', td); td.colSpan = Heads.devices.length; td.append(box);
            inside(r, now).then(list => { box.replaceChildren(...list.map(x => {
                const name = el('button', 'ck-open', el('strong', null, x.contact ? bastionSay(x.name) : x.name)); name.type = 'button'; name.addEventListener('click', () => open(x));
                const text = el('button', 'ck-msg', x.message || x.problem || '–'); text.type = 'button'; text.disabled = x.contact && !x.message; text.addEventListener('click', () => read(x));
                const more = iconButton(Icons.more, 'Weitere Aktionen', b => menu(x, ...below(b)));
                return right(el('div', x.enabled ? null : 'ck-off', C.sensorIcon(sensors.get(x.sensor)), el('span', null, name, !x.contact && el('small', 'muted', x.sensorTitle, x.address ? ` · ${x.address}` : '')), C.state({ status: x.status, reason: x.reason, alarm: x.state }), text, el('span', 'muted nowrap', x.at ? when(x.at) : '–'), more), x);
            })); });
            const both = document.createDocumentFragment(); both.append(tr, below); return both;
        },
    };
    /** Checks eines Geräts mit dieser Schwere, so wie der Filter gerade steht. */
    async function inside(r, k) { const q = await C.get(url('Data', { view: 'list', device: r.agent, s: k, per: 250, p: 1, sort: 'sensor', dir: '' })); return q.rows || []; }
    /** Welche Sensoren in der Tabelle eine Spalte haben. */
    function kindsButton() {
        return iconButton(Icons.more, 'Check-Arten auswählen', kindsMenu);
    }
    function kindsMenu(at) {
        const r = at.getBoundingClientRect(), all = [...sensors.values()], hidden = new Set(data.prefs.hidden);
        window.bastionMenu(r.right - 240, r.bottom + 4, bastionSay('Check-Arten'), [all.map(s => window.bastionMenu.item(s.id, hidden.has(s.id) ? Path.never : Path.ack, s.title, '', hidden.has(s.id) ? 'muted' : 'al-ok')).join('')], id => { if (!hidden.delete(id)) hidden.add(id); remember({ hidden: [...hidden] }); draw(); });
    }
    /** Kunde, Standort und Geräteart als Zwischenzeilen, je Sensor eine Spalte. */
    function grid() {
        const row = table.tHead.rows[0], columns = answer.sensors.filter(c => !data.prefs.hidden.includes(c.id));
        row.replaceChildren(el('th', null, 'Gerät'), ...columns.map(c => { const th = el('th', 'al-col', C.sensorIcon(sensors.get(c.id)), columns.length < 7 && el('span', null, c.title)); th.dataset.tip = c.title; return th; }));
        const out = [], last = {};
        /** Zugeklappt steht je Spalte der schlimmste Status aller Geräte darunter. */
        const filler = key => columns.map(c => {
            const worst = folded.has(key) && answer.groups?.[key]?.[c.id], td = el('td', 'al-col');
            if (worst) { const s = el('span', `al-cell ${worst.severity}` + (worst.handled ? ' dim' : ''), icon(Path[worst.severity]), worst.count > 1 && el('small', null, number(worst.count))); s.dataset.tip = `${number(worst.count)} ${bastionSay(Severity[worst.severity] || 'Deaktiviert')}`; td.append(s); }
            return td;
        });
        for (const r of answer.rows) {
            const c = r.customerId ?? '', site = r.siteId ?? '', groups = [['c' + c, 'Kunde', r.customer || bastionSay('Ohne Kunde'), r.inCustomer], [`s${c}/${site}`, 'Standort', r.site || bastionSay('Ohne Standort'), r.inSite], [`k${c}/${site}/${r.kind}`, 'Geräteart', bastionSay(r.kindTitle), r.inKind]];
            let hidden = false;
            groups.forEach(([key, label, name, n], depth) => {
                if (last[depth] !== key) {
                    last[depth] = key; for (let i = depth + 1; i < 3; i++) last[i] = null;
                    if (!hidden) {
                        const b = el('button', 'al-group', icon(Path.caret), el('span', null, bastionSay(label), ': ', el('strong', null, name)), el('small', 'muted', `Anzahl: ${number(n)}`)), tr = el('tr', `al-group-row d${depth}` + (folded.has(key) ? ' closed' : ''), el('td', null, b), ...filler(key));
                        b.type = 'button'; b.setAttribute('aria-expanded', String(!folded.has(key))); b.addEventListener('click', () => { if (!folded.delete(key)) folded.add(key); draw(); });
                        out.push(tr);
                    }
                }
                hidden ||= folded.has(key);
            });
            if (hidden) continue;
            out.push(el('tr', null, el('td', 'al-leaf', el('div', 'al-device', presence(r), device(r))), ...columns.map(c => {
                const list = r.checks.filter(x => x.sensor === c.id), td = el('td', 'al-col');
                if (!list.length) return td;
                const worst = [...list].sort((a, b) => Order.indexOf(a.severity) - Order.indexOf(b.severity) || a.handled - b.handled)[0], b = el('button', `al-cell ${worst.severity}` + (worst.handled ? ' dim' : ''), icon(Path[worst.severity]), list.length > 1 && el('small', null, String(list.length)));
                b.type = 'button'; b.dataset.tip = list.map(x => `${x.name}: ${bastionSay(Severity[x.severity] || 'Deaktiviert')}${x.reason ? ` (${bastionSay(x.reason)})` : ''}`).join('\n');
                b.addEventListener('click', () => {
                    if (list.length === 1) { open({ ...r, ...list[0] }); return; }
                    const at = b.getBoundingClientRect();
                    window.bastionMenu(at.left, at.bottom + 4, r.device, [list.map((x, i) => window.bastionMenu.item(i, Path[x.severity], x.name, '', 'al-' + x.severity)).join('')], i => open({ ...r, ...list[i] }));
                });
                td.append(b); return td;
            })));
        }
        body.replaceChildren(...out);
        return out.length;
    }
    const Order = ['bad', 'warn', 'silent', 'never', 'ok', 'off'];
    function draw() {
        chips();
        if (!answer) return;
        sorting.mark(table.tHead.rows[0], th => th.dataset.sort);
        const some = view() === 'table' ? grid() : (body.replaceChildren(...answer.rows.map(Draw[view()])), answer.rows.length);
        if (!some) { const td = el('td', 'empty-row', answer.any ? 'Dazu gibt es keinen Check.' : 'Noch läuft auf keinem Gerät ein Check. Checks legst du am Gerät im Reiter „Checks“ an oder verteilst sie mit Check-Paketen über Zuweisungen.'); td.colSpan = Math.max(1, table.tHead.rows[0].cells.length); body.replaceChildren(el('tr', null, td)); }
        bulk?.sync(); foot.draw();
    }

    // ---------- Laden ----------
    /** Die erste Antwort steht schon in der Seite. Sie gilt einmal und nur für die Ansicht und Länge, für die sie gedacht ist. */
    let first = $('first');
    function started(per) {
        const f = first; first = null;
        return f && f.dataset.view === view() && f.dataset.per === String(per) ? JSON.parse(f.textContent) : null;
    }
    async function load(quiet) {
        views?.sync(); if (!quiet) { chips(); box.classList.add('loading'); }
        const q = params.toString(), mine = ++ticket;
        history.replaceState(history.state, '', '/alarms' + (q ? '?' + q : ''));
        const r = started(foot.per()) ?? await C.get(url('Data', { per: foot.per() }));
        if (mine !== ticket) return;
        box.classList.remove('loading');
        if (!r.rows) { if (!quiet) window.bastionToast(r.message || 'Die Alarme konnten nicht geladen werden.', 'error'); return false; }
        const text = JSON.stringify(r);
        if (quiet === 'poll' && (text === seen || bastionFresh.busy())) return;
        seen = text; answer = r; draw();
    }

    // Die Adresse nennt immer die Ansicht, damit ein Link bei jedem dieselbe zeigt.
    params.set('view', view());
    build(); fill();
    const knob = root.querySelector('details[data-al-views]');
    views = window.bastionViews({
        menu: knob, listEl: knob.querySelector('[data-al-views-list]'), list: data.views.map(v => ({ ...v, state: v.value })), url: '/api/me/alarm-views', token: window.bastionDom.token(),
        state: () => { const q = new URLSearchParams(params); q.delete('p'); return { query: q.toString() }; },
        full: s => { const q = new URLSearchParams(String(s?.query || '')); q.delete('p'); q.sort(); return { query: q.toString() }; },
        // Vorlagen vom Reiter „Jobs“ führen dorthin (ab 0.100.0).
        apply: (s, scope) => { if (scope === 'jobs') { location.href = '/alarms?' + (s?.query || ''); return; } params = new URLSearchParams(String(s?.query || '')); params.delete('handler'); params.set('view', view()); remember({ view: view() }); build(); fill(); load(); },
    });
    load();
    bastionFresh.every(() => load('poll'), { busy: () => running.size });
})();
