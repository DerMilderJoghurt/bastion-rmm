// Seite „Benachrichtigungen“ (ab 0.112.0): Regeln, Verlauf und das Fenster „Neue Regel“. Kanäle und Zeiten sind gewöhnliche Formulare.
//   /settings/notifications?rule=Kennung   öffnet diese Regel
(() => {
    'use strict';
    const root = document.querySelector('[data-notify]');
    if (!root) return;
    const { el, icon, iconButton, check, input, select, finds } = window.bastionDom, K = window.bastionScripts, { raw, badge, when, Icons, Dash } = K;
    const Page = '/settings/notifications', W = window.bastionWorkflows, post = (handler, values) => W.post(handler, values, { page: Page }), act = (handler, values) => W.act(handler, values, { page: Page });
    async function get(handler, args = {}) {
        try { const r = await window.bastionDom.call(`${Page}?${new URLSearchParams({ handler, ...args })}`); if (r.ok) return r; bastionToast(r.message, 'error', 8000); } catch (e) { bastionToast(e.message, 'error'); }
        return null;
    }
    const $ = s => root.querySelector(s), may = right => window.bastionMay('settings.notifications' + (right ? '.' + right : '')), item = (...a) => window.bastionMenu.item(...a), has = (value, x) => window.bastionPick.has(value, x);
    const Up = 'M6 15l6-6 6 6', Down = 'M6 9l6 6 6-6', Send = 'M21 3L10 14M21 3l-7 18-4-7-7-4z', On = 'M12 4v8M7 7a7 7 0 1 0 10 0';
    const Channels = {
        mail: ['E-Mail (SMTP)', 'M3 6h18v12H3zM3 7l9 7 9-7'], graph: ['Microsoft 365', 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z'], telegram: ['Telegram', Send],
        apprise: ['Apprise', 'M4 12a8 8 0 0 1 16 0M8 12a4 4 0 0 1 8 0M12 12v8'], webhook: ['Webhook', 'M9 8a4 4 0 1 1 6 3l3 5M6 13a4 4 0 1 0 5 5h6M12 8l-4 8M17 20a3 3 0 1 0 0-5'],
    };
    const Classes = { server: 'Server', workstation: 'Workstation', network: 'Netzwerkgerät', m365: 'Microsoft 365' }, Systems = { windows: 'Windows', mac: 'Mac', 'linux-server': 'Linux-Server', 'linux-client': 'Linux-Client' };
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const label = (cls, text, data) => data ? raw('span', 'nt-l ' + cls, text) : el('span', 'nt-l ' + cls, text);
    const menu = (tr, name, items, run) => tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('input')) return; e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, name, items(), run); });
    const dots = (name, items, run) => { const b = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = b.getBoundingClientRect(); window.bastionMenu(r.left, r.bottom, name, items(), run); }); return b; };
    const count = (key, n) => { const e = $(`[data-nt-count="${key}"]`); if (e) { e.hidden = !n; e.textContent = n; } };
    /** Kanal mit Symbol, darunter der Empfänger. */
    const way = (channel, ...below) => el('span', 'nt-w', icon(Channels[channel]?.[1] ?? Send), el('span', null, Channels[channel]?.[0] ?? channel, ...below.filter(Boolean).map(b => { const s = el('small', 'muted block'); s.append(b); s.title = s.textContent; return s; })));

    function table({ key, match, row, none, sorts, bulk, columns }) {
        const t = $(`[data-nt-table="${key}"]`); if (!t) return null;
        const body = t.tBodies[0], search = $(`[data-nt-q="${key}"]`), foot = bastionPaging.footerAfter(t.closest('.table-scroll'), 'notify-' + key, () => draw()); let rows = null;
        window.bastionSort.values(t, sorts.value, sorts.kinds);
        const restart = () => { foot.reset(); draw(); }, found = () => (rows ?? []).filter(r => match(r, search.value.trim())), filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const hits = filter.apply(found()), page = foot.slice(hits); body.replaceChildren(...page.map(row));
            if (!page.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            bulk?.()?.sync();
        }
        search.addEventListener('input', restart); draw();
        return { t, draw, restart, set(r) { rows = r; filter.refresh(); draw(); }, get rows() { return rows ?? []; } };
    }

    // ---------- Regeln ----------
    let choices = null; const Names = { events: {}, sensors: {} }, Script = 'script';
    async function known() {
        if (choices) return choices;
        const c = await get('Choices'); if (!c) return null;
        for (const e of c.events) Names.events[e.key] = bastionSay(e.label);
        for (const s of c.sensors) Names.sensors[s.id] = bastionSay(s.label);
        return choices = c;
    }
    const filters = Object.fromEntries([...root.querySelectorAll('[data-nt-f]')].map(s => [s.dataset.ntF, s]));
    const some = (list, make, most = 4) => list.length > most + 1 ? [...list.slice(0, most).map(make), label('t', '+' + (list.length - most))] : list.map(make);
    const scope = r => [...some(r.customers, c => label('k', c, true)), ...r.rule.classes.map(c => label('g', Classes[c] ?? c)), ...r.rule.systems.map(s => label('g', Systems[s] ?? s)), ...some(r.rule.customerTags, t => label('t', t, true)), ...some(r.rule.deviceTags, t => label('t', t, true))];
    const kinds = r => [...some(r.rule.events, e => label('e', Names.events[e] ?? e)), ...some(r.rule.sensors.flatMap(s => s === Script && r.scripts.length ? r.scripts.map(n => label('c', `${Names.sensors[s] ?? s}: ${n}`, true)) : [label('c', Names.sensors[s] ?? s)]), l => l)];
    const words = nodes => nodes.map(n => bastionSay(n.textContent));
    const receiver = r => r.rule.contact ? 'Hauptkontakt des Kunden' : r.rule.to ? raw('span', null, r.rule.to) : 'Wie im Kanal';
    const reload = async () => { await known(); const r = await get('List'); if (!r || bastionFresh.same('notify-rules', r)) return; count('rules', r.rules.length); count('open', r.open); rules.set(r.rules); };
    const again = async a => { if (a?.ok) await reload(); return a; };
    const bulk = bastionBulk($('[data-nt-table="rules"]'), {
        need: 'settings.notifications.rules.delete', one: 'Regel', many: 'Regeln', text: 'Was gerade noch wartet, geht nicht mehr raus. Der Verlauf bleibt.', remove: r => post('Delete', { ids: r.id }), done: reload,
        actions: [{ label: 'Einschalten', need: 'settings.notifications.rules', run: rows => act('Switch', { ids: rows.map(r => r.id).join(','), on: true }).then(again) }, { label: 'Ausschalten', need: 'settings.notifications.rules', run: rows => act('Switch', { ids: rows.map(r => r.id).join(','), on: false }).then(again) }],
    });
    const move = (r, to) => act('Move', { id: r.id, to }).then(again);
    const items = r => [
        item('open', may('rules') ? Icons.pen : Icons.eye, may('rules') ? 'Bearbeiten' : 'Ansehen') + (may('rules') ? item('switch', On, r.enabled ? 'Ausschalten' : 'Einschalten') + item('copy', Icons.copy, 'Duplizieren') : ''),
        may('rules') && item('top', Up, 'Ganz nach oben', r.order === 1 ? 'disabled' : '') + item('end', Down, 'Ganz nach unten', r.order === rules.rows.length ? 'disabled' : ''),
        may('test') && r.rule.send && item('test', Send, 'Test senden'),
        may('rules.delete') && item('delete', Icons.bin, 'Löschen', '', 'danger'),
    ].filter(Boolean);
    async function choose(r, key) {
        if (key === 'open') edit(r); else if (key === 'switch') act('Switch', { ids: r.id, on: !r.enabled }).then(again); else if (key === 'copy') edit({ ...r, id: null, name: `${r.name} (${bastionSay('Kopie')})` }); else if (key === 'top') move(r, 1); else if (key === 'end') move(r, rules.rows.length);
        else if (key === 'test') act('TestRule', { rule: JSON.stringify(r.rule) });
        else if (key === 'delete' && await bastionConfirm('Was gerade noch wartet, geht nicht mehr raus. Der Verlauf bleibt.', { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true })) act('Delete', { ids: r.id }).then(again);
    }
    const rules = table({
        key: 'rules', none: 'Noch keine Regel. Ohne Regel meldet Bastion keine Alarme.', bulk: () => bulk,
        match: (r, q) => has(filters.channel.value, r.rule.send ? r.rule.channel : '') && has(filters.active.value, r.enabled ? 'on' : 'off') && (!q || finds([r.name, r.description, r.rule.to, r.rule.contact ? bastionSay('Hauptkontakt des Kunden') : '', bastionSay(Channels[r.rule.channel]?.[0] ?? ''), ...words(scope(r)), ...words(kinds(r)), ...r.customers].join(' '), q)),
        sorts: { value: (r, k) => ({ order: r.order })[k], kinds: { order: 'number' } },
        row(r) {
            const send = r.rule.send, where = scope(r), what = kinds(r), arrow = (d, tip, to) => { const b = iconButton(d, tip, () => move(r, to), 'small'); b.disabled = to < 1 || to > rules.rows.length; return b; };
            const order = el('span', 'nt-o', el('b', null, r.order), ...(may('rules') ? [arrow(Up, 'Nach oben', r.order - 1), arrow(Down, 'Nach unten', r.order + 1)] : []));
            const name = el('button', 'link-button plain nt-name'); name.type = 'button'; name.append(raw('strong', null, r.name)); name.addEventListener('click', () => edit(r));
            const sw = check('', r.enabled, async on => { const a = await act('Switch', { ids: r.id, on }); if (a.ok) reload(); else rules.draw(); }); sw.className = 'asg-switch small'; sw.input.setAttribute('role', 'switch'); sw.input.setAttribute('aria-label', 'Aktiv'); sw.lastChild.className = 'asg-switch-track'; sw.input.disabled = !may('rules');
            const spare = send && r.rule.fallback && r.rule.fallback !== 'none' && el('span', null, `Ersatz: ${bastionSay(Channels[r.rule.fallback]?.[0] ?? '')}`);
            const tr = el('tr', r.enabled ? null : 'nt-off', bulk.cell(r.id, r.name, r), mark(el('td', null, order), String(r.order), r.order), mark(el('td', 'host', el('div', null, name, r.enabled && r.problem && el('small', 'r block', r.problem), r.description && raw('small', 'muted block', r.description))), r.name, r.name),
                mark(el('td', 'nt-ls', ...(where.length ? where : [label('t', 'Alle Kunden')])), where.length ? words(where).join('\n') : bastionSay('Alle Kunden')), mark(el('td', 'nt-ls', ...(what.length ? what : [el('span', 'muted', 'Alles')]), r.rule.level > 1 && el('small', 'muted block', 'Nur Kritisches')), what.length ? words(what).join('\n') : bastionSay('Alles')),
                mark(el('td', null, badge(send ? 'ok' : 'bad', send ? 'Senden' : 'Nichts senden')), bastionSay(send ? 'Senden' : 'Nichts senden')), mark(el('td', null, send ? way(r.rule.channel, receiver(r), spare) : el('span', 'muted', Dash)), send ? bastionSay(Channels[r.rule.channel]?.[0] ?? '') : ''), mark(el('td', null, sw), bastionSay(r.enabled ? 'Ja' : 'Nein')),
                el('td', 'asg-actions', iconButton(may('rules') ? Icons.pen : Icons.eye, may('rules') ? 'Bearbeiten' : 'Ansehen', () => edit(r)), dots(r.name, () => items(r), k => choose(r, k))));
            menu(tr, r.name, () => items(r), k => choose(r, k)); return tr;
        },
    });
    for (const s of Object.values(filters)) s.addEventListener('change', rules.restart);

    // ---------- Fenster „Neue Regel“ ----------
    /** Auswahl als Etiketten mit Suche. list = [[Wert, Text], …], Texte sind Namen und Tags. */
    function picker(list, chosen, none, cls, changed) {
        const box = el('div', 'nt-pick'), q = input('', { placeholder: none }), pop = el('div', 'nt-pop'), name = v => list.find(([x]) => x.toLowerCase() === v.toLowerCase())?.[1] ?? v; q.type = 'text'; q.setAttribute('role', 'combobox'); pop.hidden = true; box.dataset.noDirty = '';
        const draw = () => {
            box.replaceChildren(...chosen.map(v => { const l = label(cls, name(v), true), x = el('button', 'nt-x', '×'); x.type = 'button'; x.setAttribute('aria-label', bastionSay('Entfernen')); x.addEventListener('click', e => { e.stopPropagation(); chosen.splice(chosen.indexOf(v), 1); draw(); changed(); }); l.append(x); return l; }), q, pop);
            q.placeholder = bastionSay(chosen.length ? 'Weitere …' : none);
        };
        const show = () => {
            const left = list.filter(([v, t]) => !chosen.some(c => c.toLowerCase() === v.toLowerCase()) && finds(t, q.value));
            pop.replaceChildren(...left.slice(0, 100).map(([v, t]) => { const b = raw('button', null, t); b.type = 'button'; b.addEventListener('mousedown', e => { e.preventDefault(); chosen.push(v); q.value = ''; draw(); changed(); q.focus(); show(); }); return b; }), ...(left.length ? [] : [el('p', 'muted', list.length ? 'Nichts gefunden.' : 'Hier gibt es noch nichts.')])); pop.hidden = false; window.bastionFloat(pop, box);
        };
        q.addEventListener('focus', show); q.addEventListener('input', show); q.addEventListener('blur', () => { pop.hidden = true; q.value = ''; });
        q.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); const first = pop.querySelector('button'); if (!pop.hidden && first && q.value) first.dispatchEvent(new MouseEvent('mousedown', { cancelable: true })); } else if (e.key === 'Escape' && !pop.hidden) { e.preventDefault(); e.stopPropagation(); pop.hidden = true; } else if (e.key === 'Backspace' && !q.value && chosen.length) { chosen.pop(); draw(); q.focus(); changed(); } });
        box.addEventListener('click', e => { if (e.target === box) q.focus(); }); draw(); return box;
    }
    const chips = (list, chosen, changed) => el('div', 'nt-chips', ...list.map(([v, t]) => { const b = el('button', 'chip', t), on = () => { b.classList.toggle('active', chosen.includes(v)); b.setAttribute('aria-pressed', chosen.includes(v)); }; b.type = 'button'; b.addEventListener('click', () => { const i = chosen.indexOf(v); if (i < 0) chosen.push(v); else chosen.splice(i, 1); on(); changed(); }); on(); return b; }));
    const line = (title, hint, ...body) => el('div', 'nt-r', el('span', null, title, hint && (hint instanceof Node ? hint : el('small', null, hint))), el('div', null, ...body));
    const timed = (list, value, unit, min, max) => { const s = select(list, ''); s.dataset.duration = unit; s.dataset.min = min; s.dataset.max = max; if (value !== null && !list.some(([v]) => String(v) === String(value))) s.dataset.value = value; else s.value = String(value ?? ''); return s; };

    async function edit(old) {
        const c = await known(); if (!c) return;
        const o = structuredClone(old?.rule ?? { customers: [], classes: [], systems: [], events: [], sensors: [], scripts: [], customerTags: [], deviceTags: [], level: 1, send: true, channel: c.channels.find(x => x.on)?.key ?? 'mail', to: '', contact: false, fallback: '', fallbackTo: '', recovery: 'reply', remind: null, wait: 5, quiet: true, subject: '', text: '' });
        const f = K.dialog(old?.id ? 'Regel bearbeiten' : 'Neue Regel', 'nt-dialog'), write = may('rules'); let last = null;
        f.content.classList.remove('lb'); f.content.classList.add('nt');
        const name = input(old?.name ?? '', { max: 200, placeholder: 'Zum Beispiel: Server und Firewalls' }), about = input(old?.description ?? '', { max: 500, placeholder: 'Wofür ist sie da? (optional)' }); name.setAttribute('aria-label', 'Name'); about.setAttribute('aria-label', 'Beschreibung');
        const toggle = (on, name) => { const l = check('', on); l.className = 'asg-switch'; l.input.setAttribute('role', 'switch'); l.input.setAttribute('aria-label', name); l.lastChild.className = 'asg-switch-track'; return l; };
        const active = toggle(old?.enabled ?? true, 'Regel aktiv');

        // Wann
        // Nur zum Check „Skript“. Was die Regel schon nennt, steht auch dann da, wenn es nicht mehr für Checks gedacht oder gelöscht ist.
        const scripts = c.scripts.filter(s => s.check || o.scripts.includes(s.id)).map(s => [s.id, s.name]); for (const id of o.scripts) if (!scripts.some(([x]) => x === id)) scripts.push([id, bastionSay('Gelöschtes Skript')]);
        const scriptLine = line('Skripte', 'Beim Check „Skript“', picker(scripts, o.scripts, 'Alle Skripte', 'c', () => { }));
        const chosen = el('small'), tell = () => { scriptLine.hidden = !o.sensors.includes(Script); chosen.textContent = o.sensors.length ? bastionSay(o.sensors.length === 1 ? '1 ausgewählt' : `${o.sensors.length} ausgewählt`) : ''; };
        const groups = [...Map.groupBy(c.sensors, s => s.category || 'Weitere')].sort((a, b) => bastionSay(a[0]).localeCompare(bastionSay(b[0])));
        const checks = el('div', 'nt-cat', ...groups.flatMap(([g, list]) => [el('em', null, g), chips(list.map(s => [s.id, s.label]).sort((a, b) => bastionSay(a[1]).localeCompare(bastionSay(b[1]))), o.sensors, tell)])); tell();
        const level = el('div', 'nt-seg'); level.setAttribute('role', 'group'); level.setAttribute('aria-label', 'Ab Zustand');
        const levels = [[1, 'Warnung'], [2, 'Kritisch']].map(([v, t]) => { const b = el('button', null, t); b.type = 'button'; b.addEventListener('click', () => { o.level = v; paint(); }); level.append(b); return [v, b]; });
        const when = el('section', 'nt-box', el('h3', null, 'Wann greift die Regel?'), el('p', null, 'Keine Auswahl heißt alle. Bei Meldungen und Checks reicht ein Treffer, alles andere muss zugleich passen.'),
            line('Kunden', null, picker(c.customers.map(x => [x.id, x.name]), o.customers, 'Alle Kunden', 'k', () => { })), line('Geräteklasse', null, chips(Object.entries(Classes), o.classes, () => { })), line('System', 'Linux-Client: mit Desktop', chips(Object.entries(Systems), o.systems, () => { })), line('Meldungen', 'Ohne Check', chips(c.events.map(e => [e.key, e.label]), o.events, () => { })), line('Checks', chosen, checks), scriptLine,
            line('Kunden-Tags', null, picker(c.customerTags.map(t => [t, t]), o.customerTags, 'Alle', 't', () => { })), line('Geräte-Tags', 'Auch geerbte', picker(c.deviceTags.map(t => [t, t]), o.deviceTags, 'Alle', 't', () => { })), line('Ab Zustand', null, level));

        // Was dann
        const radio = (on, title, hint) => { const i = el('input'); i.type = 'radio'; i.name = 'nt-send'; i.checked = o.send === on; i.addEventListener('change', () => { o.send = on; paint(); }); return el('label', 'pm-choice', i, el('span', null, el('strong', null, title), el('small', 'muted', hint))); };
        const channelOptions = keep => c.channels.map(x => [x.key, x.on || x.key === keep && !x.on ? x.label + (x.on ? '' : ` (${bastionSay('aus')})`) : null]).filter(([, t]) => t);
        const channel = select(channelOptions(o.channel), o.channel), to = input(o.to, { max: 2000 }), contact = check('An den Hauptkontakt des Kunden', o.contact, () => paint(), 'Gibt es keinen, gehen sie an die Empfänger darunter.'); channel.setAttribute('aria-label', 'Kanal'); to.setAttribute('aria-label', 'Empfänger');
        const spare = select([['', c.fallback ? `${bastionSay('Wie eingestellt')} (${bastionSay(Channels[c.fallback][0])})` : 'Wie eingestellt (kein Ersatz)'], ['none', 'Kein Ersatz'], ...channelOptions(o.fallback)], o.fallback), spareTo = input(o.fallbackTo, { max: 2000, placeholder: 'Leer = wie im Kanal' }); spare.setAttribute('aria-label', 'Ersatzkanal'); spareTo.setAttribute('aria-label', 'Empfänger im Ersatzkanal');
        const recovery = select([['reply', 'Als Antwort auf die erste Nachricht'], ['new', 'Als neue Nachricht'], ['none', 'Nicht senden']], o.recovery); recovery.setAttribute('aria-label', 'Entwarnung');
        const hours = n => n === 1 ? 'jede Stunde' : n === 24 ? 'täglich' : `alle ${n} Stunden`;
        const remind = timed([['', c.remind ? `${bastionSay('Wie eingestellt')} (${bastionSay(hours(c.remind))})` : 'Wie eingestellt (aus)'], ['0', 'Aus'], ['1', 'Jede Stunde'], ['4', 'Alle 4 Stunden'], ['24', 'Täglich']], o.remind, 'hours', 1, 720); remind.setAttribute('aria-label', 'Erinnerung');
        const wait = timed([['0', 'sofort'], ['5', '5 Minuten'], ['15', '15 Minuten'], ['60', '1 Stunde'], ['1440', '1 Tag']], o.wait, 'minutes', 1, 10080); wait.setAttribute('aria-label', 'Gleiche Meldung');
        const quiet = toggle(o.quiet, 'Ruhezeiten'), sub = input(o.subject, { max: 250, placeholder: '{Status}: {Meldung} bei {Kunde}' }), text = input(o.text, { lines: 3, max: 4000, placeholder: 'Standardtext' }); sub.setAttribute('aria-label', 'Betreff'); text.setAttribute('aria-label', 'Text');
        let field = text; for (const i of [sub, text]) i.addEventListener('focus', () => { field = i; });
        const tokens = el('div', 'nt-tok', ...c.tokens.map(t => { const b = raw('button', null, `{${t}}`); b.type = 'button'; b.addEventListener('click', () => { field.setRangeText(`{${t}}`, field.selectionStart, field.selectionEnd, 'end'); field.focus(); }); return b; }));
        const toHint = el('small'), toLine = line('Empfänger', toHint, to), more = el('div', 'nt-more', line('Kanal', null, channel), line('', null, contact), toLine, line('Ersatzkanal', null, el('div', 'nt-in', spare, spareTo)), line('Entwarnung', null, recovery), line('Erinnerung', 'Nur Kritisches', remind),
            line('Gleiche Meldung', null, el('div', 'nt-in', el('span', null, 'frühestens erneut nach'), wait)), line('Ruhezeiten', null, el('div', 'nt-in', quiet, el('span', null, 'In Ruhezeiten nur Kritisches sofort'))));
        const own = el('section', 'nt-box', el('h3', null, 'Eigener Text'), el('p', null, 'Leer lassen für den Standardtext. Gemeinsame Nachrichten haben immer den Standardtext.'), line('Betreff', null, sub), line('Text', null, text), line('Platzhalter', 'Klick fügt ein', tokens));
        const contactLine = contact.closest('.nt-r');
        function paint() {
            for (const [v, b] of levels) { b.classList.toggle('active', o.level === v); b.setAttribute('aria-pressed', o.level === v); }
            const ch = c.channels.find(x => x.key === channel.value), mail = ['mail', 'graph'].includes(channel.value);
            more.hidden = own.hidden = !o.send; contactLine.hidden = !mail; to.placeholder = bastionSay(ch?.hint ?? ''); toHint.textContent = bastionSay(mail && contact.input.checked ? 'Ohne Hauptkontakt' : 'Leer = wie im Kanal'); spareTo.hidden = !spare.value || spare.value === 'none'; if (test) test.hidden = !o.send;
        }
        channel.addEventListener('change', paint); spare.addEventListener('change', paint);
        const values = () => ({ ...o, scripts: scriptLine.hidden ? [] : o.scripts, channel: o.send ? channel.value : '', to: to.value, contact: contact.input.checked && ['mail', 'graph'].includes(channel.value), fallback: spare.value, fallbackTo: spareTo.hidden ? '' : spareTo.value, recovery: recovery.value, remind: remind.value === '' ? null : Number(remind.value), wait: Number(wait.value), quiet: quiet.input.checked, subject: sub.value, text: text.value });
        const all = () => JSON.stringify([name.value, about.value, active.input.checked, values()]);
        const test = may('test') ? K.withIcon(Send, 'Test senden', 'secondary', () => f.busy(async () => { const r = await post('TestRule', { rule: JSON.stringify(values()) }); if (r.ok) bastionToast(r.message, 'ok'); else f.say(r.message); })) : null;
        if (test) f.left(test);
        const head = el('section', 'nt-box', line('Name', null, name), line('Beschreibung', null, about), line('Regel aktiv', null, active));
        f.content.append(head, when, el('section', 'nt-box', el('h3', null, 'Was passiert dann?'), el('div', 'nt-act', radio(true, 'Senden', 'Regeln darunter gelten weiter.'), radio(false, 'Nichts senden', 'Alles darunter bleibt still.')), more), own);
        window.bastionDuration.enhance(remind); window.bastionDuration.enhance(wait); paint(); last = all();
        if (!write) { for (const x of f.content.querySelectorAll('input,select,textarea,button')) x.disabled = true; f.ok.hidden = true; f.cancel.textContent = 'Schließen'; return; }
        f.d.addEventListener('cancel', e => { if (e.target === f.d && all() !== last) { e.preventDefault(); leave(); } });
        const leave = async () => { if (all() === last || await bastionConfirm('Deine Änderungen an dieser Regel gehen verloren.', { title: 'Nicht gespeicherte Änderungen', ok: 'Verwerfen', danger: true })) f.d.close(); };
        for (const b of [f.cancel, f.head.parentElement.querySelector('.icon-button')]) b.addEventListener('click', e => { if (all() !== last) { e.stopImmediatePropagation(); leave(); } }, true);
        f.ok.textContent = 'Speichern';
        f.ok.addEventListener('click', () => f.busy(async () => {
            const r = await post('Save', { id: old?.id ?? null, name: name.value, description: about.value, enabled: active.input.checked, rule: JSON.stringify(values()) });
            if (!r.ok) { f.say(r.message); return; } bastionToast(r.message, 'ok'); f.d.close(); reload();
        }));
        if (!old) name.focus();
    }
    document.querySelector('[data-nt-new]')?.addEventListener('click', () => edit(null));

    // ---------- Verlauf ----------
    const levelBadge = r => r.kind === 'end' ? badge('ok', 'Entwarnung') : r.kind === 'many' ? badge('outline', 'Sammelnachricht') : r.level >= 2 ? badge('bad', 'Kritisch') : r.level === 1 ? badge('warn', 'Warnung') : badge('outline', 'Hinweis');
    const clock = ms => new Date(ms).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });
    const outcome = r => r.state === 'sent' ? r.via ? ['ok', 'Über Ersatzkanal', `${bastionSay(Channels[r.via]?.[0] ?? r.via)}: ${bastionSay('nach 2 Fehlern')}`] : ['ok', 'Gesendet', r.reply ? 'Als Antwort' : '']
        : r.state === 'held' ? ['outline', `Bis ${clock(r.due)} gesammelt`, ''] : r.state === 'waiting' ? r.attempts ? ['warn', `Neuer Versuch um ${clock(r.due)}`, r.error] : ['outline', 'Wird gesendet', ''] : r.state === 'failed' ? ['bad', 'Nicht zugestellt', r.error] : ['outline', 'Nicht gesendet', r.error];
    async function text(r) {
        const t = await get('Text', { id: r.id }); if (!t) return;
        const f = K.dialog('Nachricht', 'lb-m'), body = raw('pre', 'nt-text', t.body); f.content.append(raw('strong', null, t.subject), body); if (t.planned) f.content.prepend(el('p', 'muted', 'Diese Nachricht ist noch nicht geschrieben. Das ist die Meldung dazu.'));
        f.ok.textContent = 'Kopieren'; f.ok.className = 'button secondary'; f.ok.addEventListener('click', () => window.bastionDom.copy(`${t.subject}\n\n${t.body}`)); f.cancel.textContent = 'Schließen';
    }
    const logs = {};
    for (const key of ['log', 'open']) {
        if (!$(`[data-nt-table="${key}"]`)) continue;
        const open = key === 'open', days = $('[data-nt-days]'), load = async () => { const r = await get('Log', open ? { open: true } : { days: days.value }); if (!r || bastionFresh.same('notify-' + key, r)) return; if (open) count('open', r.rows.length); logs[key].set(r.rows); };
        const send = rows => act('Retry', { ids: rows.flatMap(r => r.ids).join(',') }).then(load), drop = rows => act('Drop', { ids: rows.flatMap(r => r.ids).join(',') }).then(load);
        const many = !open ? null : bastionBulk($('[data-nt-table="open"]'), { need: 'settings.notifications.retry', one: 'Nachricht', many: 'Nachrichten', text: 'Sie gehen nicht mehr raus. Im Verlauf bleiben sie stehen.', remove: r => post('Drop', { ids: r.ids.join(',') }), done: load, actions: [{ label: 'Jetzt senden', need: 'settings.notifications.retry', run: send }] });
        const items = r => [item('text', Icons.eye, 'Text ansehen') + (r.link ? item('device', Icons.open, 'Gerät öffnen') : ''), may('retry') && ['waiting', 'held', 'failed'].includes(r.state) && item('send', Send, 'Jetzt senden') + item('drop', Icons.bin, 'Verwerfen', '', 'danger')].filter(Boolean);
        const run = async (r, k) => { if (k === 'text') text(r); else if (k === 'device') location.href = r.link; else if (k === 'send') send([r]); else if (k === 'drop' && await bastionConfirm('Sie geht nicht mehr raus. Im Verlauf bleibt sie stehen.', { title: 'Nachricht verwerfen?', ok: 'Verwerfen', danger: true })) drop([r]); };
        logs[key] = table({
            key, none: open ? 'Alles zugestellt. Hier steht, was noch wartet oder nicht ankam.' : 'In dieser Zeit ging nichts raus.', bulk: () => many,
            match: (r, q) => !q || finds([bastionSay(r.title), r.device, r.site, ...r.customers, ...r.rules, r.to].join(' '), q), sorts: { value: (r, k) => ({ at: r.at })[k], kinds: { at: 'date' } },
            row(r) {
                const [cls, said, more] = outcome(r), place = r.count > 1 ? raw('small', 'muted block', r.customers.length > 3 ? bastionSay(`${r.customers.length} Kunden`) : r.customers.join(', ')) : raw('small', 'muted block', [r.customers[0], r.device || r.site].filter(Boolean).join(' · '));
                const what = el('button', 'link-button plain nt-name', el('strong', null, r.title)); what.type = 'button'; what.addEventListener('click', () => text(r));
                const tr = el('tr', null, open && many.cell(r.id, bastionSay(r.title), r), mark(el('td', null, when(r.at)), when(r.at, true), r.at), mark(el('td', null, levelBadge(r)), bastionSay(levelBadge(r).textContent)), mark(el('td', 'host', el('div', null, what, place)), [r.device, ...r.customers].filter(Boolean).join('\n'), bastionSay(r.title)), mark(el('td', null, r.rules.length > 1 ? `${r.rules.length} Regeln` : raw('span', null, r.rules[0])), r.rules.join('\n')),
                    mark(el('td', null, way(r.channel, r.to ? raw('span', null, r.to) : 'Wie im Kanal')), bastionSay(Channels[r.channel]?.[0] ?? '')), mark(el('td', null, badge(cls, said), more && el('small', 'muted block', more)), bastionSay(said)), el('td', 'asg-actions', iconButton(Icons.eye, 'Text ansehen', () => text(r)), dots(bastionSay(r.title), () => items(r), k => run(r, k))));
                menu(tr, bastionSay(r.title), () => items(r), k => run(r, k)); return tr;
            },
        });
        logs[key].load = load; if (!open) days.addEventListener('change', () => { logs[key].restart(); load(); });
    }

    // ---------- Kanäle: Testmail, Microsoft 365, eigener Text ----------
    /** Schritte einer Prüfung: was ging, woran es lag, und wie weit es nicht mehr kam. */
    const steps = list => el('ul', 'nt-check', ...list.map(s => el('li', s.ok === true ? 'ok' : s.ok === false ? 'bad' : 'skip', icon(s.ok === true ? 'M5 12l5 5 9-10' : s.ok === false ? 'M6 6l12 12M18 6L6 18' : 'M7 12h10'), el('span', null, raw('strong', null, s.name), s.text && raw('small', null, s.text)))));
    async function probe(way) {
        const f = K.dialog('Testmail', 'lb-m'), state = el('p', 'muted', 'Wird verschickt …'); f.d.dataset.noDraft = ''; f.content.append(state); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
        const r = await post('Probe', { way }); if (!f.d.isConnected) return;
        f.content.replaceChildren(el('p', 'notice ' + (r.ok ? 'info-box' : 'warn-box'), r.message), r.ok && r.to ? el('p', 'muted', el('span', null, 'An:'), ' ', raw('span', null, r.to)) : '', r.steps?.length ? steps(r.steps) : '');
        f.ok.hidden = false; f.ok.textContent = 'Noch einmal'; f.ok.onclick = () => { f.d.close(); probe(way); };
    }
    for (const b of root.querySelectorAll('[data-nt-probe]')) b.addEventListener('click', () => probe(b.dataset.ntProbe));
    $('[data-nt-copy]')?.addEventListener('click', () => window.bastionDom.copy($('[data-nt-limit]').textContent));

    async function connect(again) {
        const f = K.dialog('Mit Microsoft 365 verbinden', 'cm-connect'), read = check('Auch E-Mails lesen, für den Workflow-Auslöser „E-Mail kommt an“', false); f.d.dataset.noDraft = '';
        f.content.append(el('p', null, 'Bastion legt in eurem Microsoft 365 die App „Bastion RMM“ an, die nur E-Mails senden darf. Dafür meldet sich einmal ein Globaler Administrator bei Microsoft an.'),
            el('ul', 'nt-list', el('li', null, 'Microsoft fragt nach der Zustimmung für „Microsoft Graph Command Line Tools“. Das ist die App von Microsoft, mit der Bastion einrichtet.'), el('li', null, 'Bastion sieht das Kennwort nicht und speichert die Anmeldung nicht. Angemeldet bleibt nur die neue App, mit einem eigenen Zertifikat.'),
                again && el('li', null, 'Die vorhandene App bleibt und bekommt ein neues Zertifikat.')), read);
        f.ok.textContent = 'Weiter'; f.ok.onclick = () => f.busy(async () => {
            const r = await post('Connect', { read: read.input.checked }); if (!r.ok) { f.say(r.message); return; } if (!f.d.isConnected) return;
            const open = el('a', 'button', 'Microsoft öffnen'), code = raw('strong', 'cm-code', r.code), state = el('p', 'muted', 'Bastion wartet auf die Anmeldung …'); open.href = r.address; open.target = '_blank'; open.rel = 'noopener noreferrer'; state.setAttribute('role', 'status');
            f.content.replaceChildren(el('ol', 'cm-steps', el('li', null, el('span', null, 'Kopiere diesen Code:'), el('div', 'cm-codeline', code, K.withIcon(Icons.copy, 'Kopieren', 'secondary small', () => window.bastionDom.copy(r.code)))), el('li', null, el('span', null, 'Öffne Microsoft, gib den Code ein und melde dich als Globaler Administrator an.'), el('div', null, open)), el('li', null, 'Stimme den Rechten zu. Danach geht es hier von selbst weiter.')), state,
                el('p', 'muted fine', 'Meldet Microsoft „Sie können von hier aus nicht darauf zugreifen“ oder eine gesperrte Anmeldung, verbietet euer bedingter Zugriff die Anmeldung mit Code. Dann nimm den Weg von Hand.'));
            f.ok.hidden = true; f.d.addEventListener('close', () => post('ConnectStop', {}), { once: true }); wait(state);
        });
        async function wait(state) {
            while (f.d.isConnected) {
                await new Promise(go => setTimeout(go, 3000)); if (!f.d.isConnected) return;
                const a = await post('Connected', {}); if (!f.d.isConnected) { if (a.ok && !a.waiting) location.reload(); return; }
                if (!a.ok) { state.className = 'av-error'; state.textContent = a.message; return; }
                if (!a.waiting) { finish(a); return; }
            }
        }
        function finish(a) {
            const from = input(a.from, { type: 'email', max: 254, placeholder: 'technik@example.de' }), name = input(a.name, { max: 100, placeholder: 'IT-Support' }), to = input(a.to, { max: 2000, placeholder: 'technik@example.de' }), field = window.bastionDom.field;
            f.content.replaceChildren(el('p', 'notice info-box', el('span', null, 'Verbunden. Angemeldet war'), ' ', raw('strong', null, a.account)), field('Absender-Postfach', from, 'Auch ein freigegebenes Postfach geht. Es braucht weder einen Benutzer noch ein Kennwort.'),
                field('Absendername', name, 'Exchange Online zeigt meist trotzdem den Anzeigenamen des Postfachs.'), field('Empfänger ab Werk', to, 'Mehrere mit Komma. Jede Regel kann eigene haben.'));
            f.ok.hidden = false; f.ok.textContent = 'Speichern und Testmail schicken'; f.d.addEventListener('close', () => location.assign('/settings/notifications?tab=kanaele')); from.focus();
            f.ok.onclick = () => f.busy(async () => {
                const r = await post('ConnectSave', { from: from.value, name: name.value, to: to.value }); if (!r.ok) { f.say(r.message); return; }
                f.ok.textContent = 'Testmail …'; let p;
                // Eine neue App kennt Microsoft nicht sofort überall.
                for (let i = 0; i < 6 && f.d.isConnected; i++) { p = await post('Probe', { way: 'graph' }); if (p.ok || !p.steps?.[0] || p.steps[2]?.ok === false) break; await new Promise(go => setTimeout(go, 10000)); }
                f.content.replaceChildren(el('p', 'notice ' + (p.ok ? 'info-box' : 'warn-box'), p.message), p.steps?.length ? steps(p.steps) : ''); f.ok.hidden = true; f.cancel.textContent = 'Fertig';
            });
        }
    }
    $('[data-nt-connect]')?.addEventListener('click', e => connect(!!e.currentTarget.dataset.keep));

    const texts = $('[data-nt-texts]');
    if (texts) {
        const fields = [...texts.querySelectorAll('input[data-standard], textarea[data-standard]')]; let last = fields[1];
        for (const i of fields) i.addEventListener('focus', () => { last = i; });
        texts.querySelector('[data-nt-tokens]').addEventListener('click', e => { const t = e.target.closest('[data-token]')?.dataset.token; if (!t) return; last.setRangeText(t, last.selectionStart, last.selectionEnd, 'end'); last.dispatchEvent(new Event('input', { bubbles: true })); last.focus(); });
        texts.querySelector('[data-nt-standard]').addEventListener('click', async () => { if (!await bastionConfirm('Betreff und Text werden wieder so, wie Bastion sie mitbringt. Gespeichert ist es erst mit „Speichern“.', { title: 'Texte zurücksetzen?', ok: 'Zurücksetzen' })) return; for (const i of fields) { i.value = i.dataset.standard; i.dispatchEvent(new Event('input', { bubbles: true })); } });
    }

    // ---------- Laden ----------
    const shown = key => !$(`div[data-panel="${key}"]`)?.hidden, refresh = () => { if (shown('regeln')) reload(); if (shown('verlauf')) logs.log?.load(); if (shown('offen')) logs.open?.load(); };
    root.querySelector('[data-set-tabs]').addEventListener('click', () => setTimeout(refresh)); window.bastionFresh.every(refresh);
    reload().then(() => { const id = new URLSearchParams(location.search).get('rule'), r = id && rules.rows.find(x => x.id === id); if (r) edit(r); }); refresh();
})();
