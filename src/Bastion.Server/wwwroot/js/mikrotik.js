// Bastion RMM – ein MikroTik-Router von innen (ab 0.83.0). Links die Bereiche, rechts Tabelle, Übersicht, Verkehr, Sicherungen, Werkzeuge oder Befehle.
// Welche Felder und Knöpfe ein Bereich hat, beschreibt der Server (RosCatalog.cs, RosActions.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-mikrotik]');
    if (!root) return;
    const { el, icon, button, iconButton, call, copy, field, check, input, select, token } = window.bastionDom;
    const $ = s => document.querySelector(s), $$ = s => [...document.querySelectorAll(s)], base = root.dataset.base, flag = k => root.dataset[k] === '1';
    const defs = JSON.parse($('[data-mt-defs]').textContent), byKey = new Map(defs.areas.map(a => [a.key, a]));
    const pane = $('[data-mt-pane]'), stateEl = $('[data-mt-state]'), filter = $('[data-mt-filter]'), tools = $('[data-mt-tools]'), refresh = $('[data-mt-refresh]'), textEl = $('[data-mt-text]');
    const Pen = 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Dots = 'M5 12h.01M12 12h.01M19 12h.01', Up = 'M12 19V5M6 11l6-6 6 6', Down = 'M12 5v14M6 13l6 6 6-6', Power = 'M12 3v9M6.3 7a8 8 0 1 0 11.4 0', Plus = 'M12 5v14M5 12h14', Twin = 'M9 9h11v11H9zM5 15H4V4h11v1', Bolt = 'M13 3L5 14h6l-1 7 8-11h-6z';
    const Own = { overview: 'Übersicht', traffic: 'Verkehr', backups: 'Sicherungen', tools: 'Werkzeuge', commands: 'Befehle' };
    let state = null, shown = 'overview', busy = false;

    // Namen, Kommentare und Adressen kommen vom Router und werden nie übersetzt.
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const stamp = v => v ? new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const num = (n, digits = 1) => n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: digits });
    /** „3w2d20h59m47s“ oder „3w2d20:59:47“ so, wie Bastion Zeiten sonst schreibt. */
    const uptime = text => {
        const unit = u => +(new RegExp('(\\d+)' + u + '(?!s)').exec(text)?.[1] ?? 0), clock = /(\d+):(\d+):\d+/.exec(text), days = unit('w') * 7 + unit('d'), hours = clock ? +clock[1] : unit('h'), minutes = clock ? +clock[2] : unit('m');
        return !text ? null : bastionSay(days ? `${days} ${days === 1 ? 'Tag' : 'Tage'}, ${hours} Std` : hours ? `${hours} Std ${minutes} Min` : `${minutes} Min`);
    };
    const bytes = n => { n = +n; if (!isFinite(n)) return '—'; const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0; while (n >= 1000 && i < 4) { n /= 1000; i++; } return `${num(n, i ? 1 : 0)} ${u[i]}`; };
    const rate = n => { const u = ['bit/s', 'kbit/s', 'Mbit/s', 'Gbit/s']; let i = 0; while (n >= 1000 && i < 3) { n /= 1000; i++; } return `${num(n, i ? 1 : 0)} ${u[i]}`; };
    const yes = v => v === 'true' || v === 'yes', rows = key => state?.areas[key] ?? [], one = key => rows(key)[0] ?? {};

    async function post(handler, body) {
        const json = body !== undefined && !(body instanceof URLSearchParams);
        let r;
        try { r = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) }, body: json ? JSON.stringify(body) : body }); }
        catch { return { state: 'failed', message: 'Bastion ist nicht erreichbar.' }; }
        if (!r.ok || r.redirected) return { state: 'failed', message: r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}` };
        return r.json();
    }
    const form = values => new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined));

    // ---- Ändern ----
    /** Führt etwas aus und zeigt danach den neuen Stand. */
    async function run(handler, body, working = 'Wird am Router geändert …') {
        if (busy) { window.bastionToast('Es läuft noch eine Änderung.', 'info'); return null; }
        busy = true; setState(working, 'maint'); root.setAttribute('aria-busy', 'true');
        const r = await post(handler, body);
        busy = false; root.removeAttribute('aria-busy');
        if (r.state !== 'waiting') window.bastionToast(r.message, r.state === 'done' ? 'ok' : 'error');
        await load();
        return r;
    }
    const nameOf = (def, r) => r.comment || r.name || def.fields.filter(f => f.show && r[f.key] && f.kind !== 'bytes').slice(0, 3).map(f => r[f.key]).join(' ') || r['.id'];
    const fixed = (def, r) => yes(r.dynamic) || !!def.keep && yes(r[def.keep]);
    const guard = def => def.harmless ? '' : ` Bastion sichert vorher. Ist der Router danach nicht mehr erreichbar, nimmt er es nach ${defs.minutes} Minuten selbst zurück.`;

    function options(f) {
        if (!f.options) return null;
        if (f.options[0] !== '@') return f.options.split('|');
        const [area, key] = f.options.slice(1).split('.');
        return [...new Set(rows(area).map(r => r[key]).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'de', { numeric: true }));
    }
    const plain = v => v === 'true' ? 'yes' : v === 'false' ? 'no' : v ?? '';
    const words = v => v === 'yes' ? 'Ja' : v === 'no' ? 'Nein' : v;
    /** Eingabefeld zu einem Wert. control.read() liefert den Wert für den Router. */
    function control(f, value) {
        value = plain(value);
        const list = options(f);
        if (f.kind === 'secret') { const i = input('', { type: 'password', placeholder: 'Unverändert' }); i.autocomplete = 'new-password'; i.read = () => i.value; return i; }
        if (f.kind === 'long') { const i = input(value, { lines: 12, mono: true }); i.read = () => i.value.replaceAll('\n', '\r\n'); return i; }
        if (list && f.kind === 'select') {
            // Der Router nimmt auch andere Werte an, etwa „!ether1“. Die lassen sich eintippen.
            const all = [...new Set(['', ...list, value])], closed = f.options === 'yes|no';
            const s = select([...all.map(v => [v, v === '' ? '—' : closed ? words(v) : v]), ...(closed ? [] : [['\u0001', 'Andere Angabe …']])], value), own = input('', { placeholder: 'Angabe wie in RouterOS' }), box = el('div', 'mt-choice', s, own);
            s.translate = closed; own.hidden = true;
            s.addEventListener('change', () => { own.hidden = s.value !== '\u0001'; if (!own.hidden) { own.value = value; own.focus(); } });
            box.read = () => s.value === '\u0001' ? own.value.trim() : s.value;
            return box;
        }
        const i = input(value); i.read = () => i.value.trim(); return i;
    }

    /** Fenster zum Anlegen oder Ändern. copyOf = Vorlage für einen neuen Eintrag. */
    function edit(def, row, { copyOf, before } = {}) {
        const from = row ?? copyOf ?? {}, fields = def.fields.filter(f => f.edit && !(row && f.onlyNew));
        const w = window.bastionDialog(row ? `${def.label}: ändern` : `${def.label}: neu`, 'wide'), controls = new Map();
        if (row) w.content.append(raw('p', 'muted mt-of', nameOf(def, row)));
        const add = (f, box) => { const c = control(f, from[f.key]); controls.set(f, c); const l = field(f.label + (f.required ? ' *' : ''), c, f.hint); if (f.kind === 'long') l.classList.add('mt-wide'); box.append(l); };
        const main = el('div', 'mt-form'), more = el('div', 'mt-form');
        // Beim Ändern stehen gesetzte Werte vorne, der Rest ist aufklappbar.
        for (const f of fields) add(f, f.required || f.show || from[f.key] || f.kind === 'secret' || f.kind === 'long' ? main : more);
        w.content.append(main);
        if (more.childElementCount) { const d = el('details', 'mt-more', el('summary', null, 'Weitere Bedingungen und Werte'), more); w.content.append(d); }
        if (!def.harmless) w.content.append(el('p', 'muted fine', `Bastion sichert vorher und prüft danach, ob der Router noch erreichbar ist. Wenn nicht, nimmt er die Änderung nach ${defs.minutes} Minuten selbst zurück.`));
        const error = el('p', 'connect-warn'); error.hidden = true; w.content.append(error);
        w.ok.textContent = row ? 'Speichern' : 'Anlegen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const values = {}, seen = {};
            for (const [f, c] of controls) {
                const v = c.read(), old = row ? plain(row[f.key]) : '';
                if (row ? f.kind === 'secret' ? !v : v === (f.kind === 'long' ? old : old) : !v) continue;
                values[f.key] = v; if (row && f.kind !== 'secret') seen[f.key] = row[f.key] ?? '';
            }
            if (row && !Object.keys(values).length) { w.d.close(); return; }
            w.ok.disabled = w.cancel.disabled = true; w.ok.textContent = 'Wird geändert …';
            const r = await run('Edit', { Area: def.key, Verb: row ? 'set' : 'add', Ids: row ? [row['.id']] : [], Values: values, Seen: row ? seen : null, Before: before ?? null });
            w.ok.disabled = w.cancel.disabled = false; w.ok.textContent = row ? 'Speichern' : 'Anlegen';
            if (!r || r.state === 'failed') { error.hidden = false; error.textContent = r?.message ?? ''; } else w.d.close();
        });
    }
    async function toggle(def, list, on) {
        if (!def.harmless && !on && !await window.bastionConfirm(`${list.length === 1 ? `„${nameOf(def, list[0])}“` : `${list.length} Einträge`} ausschalten?${guard(def)}`, { danger: true, ok: 'Ausschalten' })) return;
        run('Edit', { Area: def.key, Verb: on ? 'enable' : 'disable', Ids: list.map(r => r['.id']) });
    }
    async function remove(def, list) {
        const ask = list.length === 1 ? `„${nameOf(def, list[0])}“ löschen?` : `${list.length} Einträge löschen?`;
        if (!await window.bastionConfirm(ask + guard(def), { danger: true, ok: 'Löschen', items: list.length > 1 ? list.map(r => nameOf(def, r)) : undefined })) return;
        run('Edit', { Area: def.key, Verb: 'remove', Ids: list.map(r => r['.id']) });
    }
    async function act(a, def, row) {
        const go = async values => {
            const r = await run('Act', { Key: a.key, Entry: row?.['.id'] ?? null, Values: values ?? null }, a.shows ? 'Läuft am Router …' : undefined);
            if (r && a.shows && r.output) output(a.label, r.output);
        };
        if (a.fields?.length) {
            const w = window.bastionDialog(a.label), all = new Map();
            for (const f of a.fields) { const c = control(f, ''); all.set(f.key, c); w.content.append(field(f.label, c, f.hint)); }
            w.ok.textContent = 'Starten'; w.ok.type = 'submit';
            w.ok.addEventListener('click', () => { const values = Object.fromEntries([...all].map(([k, c]) => [k, c.read()])); if (Object.values(values).some(v => !v)) return; w.d.close(); go(values); });
            return;
        }
        const title = row ? `${a.label}: „${nameOf(def, row)}“?` : `${a.label}?`;
        if (a.confirm && !await window.bastionConfirm(`${title} ${a.confirm}`, { ok: a.label, danger: true })) return;
        go();
    }
    function output(title, text) {
        const w = window.bastionDialog(title, 'wide');
        const p = raw('pre', 'mt-output', text); w.content.append(p);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Kopieren'; w.ok.addEventListener('click', () => copy(text));
    }

    // ---- Tabellen ----
    function cell(f, r) {
        const v = r[f.key];
        if (v === undefined || v === '') return el('td', 'muted', '—');
        if (f.kind === 'bool') return el('td', null, el('span', 'badge ' + (yes(v) ? 'ok' : ''), yes(v) ? 'Ja' : 'Nein'));
        if (f.kind === 'bytes') { const t = el('td', 'num', bytes(v)); t.dataset.value = v; return t; }
        if (v === 'true' || v === 'false' || f.options === 'yes|no') return el('td', null, words(plain(v)));
        const t = raw('td', /address|mac|port|gateway|key|servers|network|ranges|target|fingerprint/.test(f.key) ? 'mono' : 'mt-cell', v);
        return t;
    }
    function table(def) {
        const all = rows(def.key), used = all.length ? def.fields.filter(f => f.show && all.some(r => r[f.key])) : def.fields.filter(f => f.show);
        // Der Kommentar sagt am meisten, er steht vorne. Spalten ohne einen einzigen Wert bleiben weg.
        const cols = def.move ? [...used.filter(f => f.key === 'comment'), ...used.filter(f => f.key !== 'comment')] : [...used.filter(f => f.key !== 'public-key'), ...used.filter(f => f.key === 'public-key')], t = el('table', 'devices live-table mt-table'), body = el('tbody'), head = el('tr'), wrap = el('div', 'table-scroll', t), canPick = def.remove || def.toggle;
        t.dataset.cols = 'mt-' + def.key;
        if (canPick) head.append(el('th', 'sel'));
        if (def.move) head.append(el('th', 'num', 'Nr.'));
        if (def.toggle || byKey.get(def.key).toggle !== undefined) head.append(el('th', null, 'Zustand'));
        head.append(...cols.map(c => el('th', c.kind === 'bytes' ? 'num' : null, c.label)));
        const last = el('th', 'live-actions'); last.dataset.filter = 'off'; head.append(last);
        t.append(el('thead', null, head), body);
        const box = el('div', null, wrap), foot = window.bastionPaging.footerAfter(wrap, 'mt-' + def.key, () => draw());
        let items = [];
        const picks = canPick && window.bastionBulk(t, {
            one: 'Eintrag', many: 'Einträge',
            actions: [...(def.toggle ? [{ label: 'Einschalten', run: l => toggle(def, l, true), when: l => l.some(r => yes(r.disabled)) }, { label: 'Ausschalten', run: l => toggle(def, l, false), when: l => l.some(r => !yes(r.disabled)) }] : []), ...(def.remove ? [{ label: 'Löschen', run: l => remove(def, l) }] : [])],
        });
        const line = r => {
            const locked = fixed(def, r), at = items.indexOf(r), acts = actionsOf(def, r, locked, at), off = yes(r.disabled);
            const mark = el('td', null, off ? el('span', 'badge', 'Aus') : yes(r.invalid) ? el('span', 'badge bad', 'Ungültig') : el('span', 'badge ok', 'An'), yes(r.dynamic) && ' ', yes(r.dynamic) && el('span', 'badge info', 'Automatisch'));
            const tr = el('tr', off ? 'mt-off' : null, ...(canPick ? [locked ? picks.cell() : picks.cell(r['.id'], nameOf(def, r), r)] : []), def.move && el('td', 'num muted', String(at + 1)), mark, ...cols.map(c => cell(c, r)));
            const first = acts.find(a => a.key === 'edit'), rest = acts.filter(a => a !== first);
            const menu = (x, y) => window.bastionMenu(x, y, nameOf(def, r), [acts.filter(a => !a.danger), acts.filter(a => a.danger)].filter(g => g.length).map(g => g.map(a => window.bastionMenu.item(a.key, a.icon, a.label, '', a.danger ? 'danger-text' : '')).join('')), key => acts.find(a => a.key === key)?.run());
            tr.append(el('td', 'live-actions', first && iconButton(Pen, 'Ändern', first.run), rest.length > 0 && iconButton(Dots, 'Weitere Aktionen', b => { const q = b.getBoundingClientRect(); menu(q.left, q.bottom + 4); })));
            if (acts.length) tr.addEventListener('contextmenu', e => { if (!e.shiftKey) { e.preventDefault(); menu(e.clientX, e.clientY); } });
            tr.dataset.rowDetails = '';
            tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) details(def, r, acts); });
            return tr;
        };
        const cf = window.bastionFilter.attach(t, { items: () => items, row: line, change: () => { foot.reset(); draw(); } });
        function draw() {
            const list = foot.slice(cf.apply(match(items)));
            body.replaceChildren(...list.map(line));
            if (!list.length) { const none = el('td', 'empty-row', items.length ? 'Nichts passt zum Filter.' : 'Hier ist am Router nichts eingetragen.'); none.colSpan = head.children.length; body.append(el('tr', null, none)); }
        }
        return { box, set(next) { items = next; draw(); } };
    }
    const match = list => { const w = filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean); return w.length ? list.filter(r => { const text = Object.values(r).join(' ').toLowerCase(); return w.every(x => text.includes(x)); }) : list; };
    function actionsOf(def, r, locked, at) {
        const all = [], list = rows(def.key);
        if (!locked) {
            if (def.change) all.push({ key: 'edit', icon: Pen, label: 'Ändern', run: () => edit(def, r) });
            if (def.toggle) all.push(yes(r.disabled) ? { key: 'on', icon: Power, label: 'Einschalten', run: () => toggle(def, [r], true) } : { key: 'off', icon: Power, label: 'Ausschalten', run: () => toggle(def, [r], false) });
        }
        if (def.add) all.push({ key: 'copy', icon: Twin, label: 'Duplizieren', run: () => edit(def, null, { copyOf: r }) });
        if (def.move && def.change && !locked) {
            const go = before => run('Edit', { Area: def.key, Verb: 'move', Ids: [r['.id']], Before: before ?? null });
            const firstFree = list.findIndex(x => !fixed(def, x));
            if (at > firstFree) all.push({ key: 'up', icon: Up, label: 'Nach oben', run: () => go(list[at - 1]['.id']) }, { key: 'top', icon: Up, label: 'Ganz nach oben', run: () => go(list[firstFree]['.id']) });
            if (at < list.length - 1) all.push({ key: 'down', icon: Down, label: 'Nach unten', run: () => go(list[at + 2]?.['.id']) }, { key: 'bottom', icon: Down, label: 'Ganz nach unten', run: () => go(null) });
            if (def.add) all.push({ key: 'above', icon: Plus, label: 'Neue Regel davor', run: () => edit(def, null, { before: r['.id'] }) });
        }
        for (const a of def.actions) if (!state.actions[a.key] || state.actions[a.key].includes(r['.id'])) all.push({ key: a.key, icon: Bolt, label: a.label, run: () => act(a, def, r) });
        if (def.remove && !locked) all.push({ key: 'delete', icon: Trash, label: 'Löschen', danger: true, run: () => remove(def, [r]) });
        return all;
    }
    function details(def, r, acts) {
        const facts = def.fields.filter(f => f.kind !== 'secret' && r[f.key]).map(f => ({ name: f.label, value: f.kind === 'bytes' ? bytes(r[f.key]) : words(plain(r[f.key])), mono: true, long: f.kind === 'long' }));
        if (yes(r.dynamic)) facts.push({ name: 'Herkunft', value: 'Vom Router selbst angelegt, nicht änderbar' });
        window.bastionDetails(nameOf(def, r), [{ title: '', facts }], { under: `${bastionSay(def.label)}, ${root.dataset.name}`, actions: acts.filter(a => ['edit', 'on', 'off', 'delete'].includes(a.key)) });
    }

    // ---- Übersicht ----
    const facts = list => el('dl', 'facts right', ...list.filter(([, v]) => v !== undefined && v !== null && v !== '').flatMap(([k, v]) => [el('dt', null, k), v instanceof Node ? el('dd', null, v) : raw('dd', null, String(v))]));
    const card = (title, content, ...actions) => el('section', 'mt-card', el('div', 'mt-card-head', el('h3', null, title), el('span', 'remote-spacer'), ...actions), content);
    const badge = (text, cls) => el('span', 'badge ' + (cls || ''), text);
    const share = (used, total) => total > 0 ? `${Math.round(100 * used / total)} %` : null;
    function overview() {
        const r = one('resource'), b = one('routerboard'), u = one('update'), l = one('license'), health = [...rows('health').map(h => [h.name, h.value, h.type]), ...Object.entries(one('health6')).map(([k, v]) => [k, v, ''])].filter(h => h[1]);
        const Names = { temperature: 'Temperatur', 'cpu-temperature': 'Temperatur der CPU', 'board-temperature1': 'Temperatur der Platine', voltage: 'Spannung', 'fan1-speed': 'Lüfter 1', 'fan2-speed': 'Lüfter 2', 'psu1-state': 'Netzteil 1', 'psu2-state': 'Netzteil 2', 'power-consumption': 'Verbrauch' };
        const version = el('span', null, raw('span', null, r.version || '—'), ' ', state.outdated === true ? badge('Update verfügbar', 'warn') : state.outdated === false ? badge('Aktuell', 'ok') : '');
        const problems = [];
        const services = rows('services').filter(s => !yes(s.disabled) && !yes(s.dynamic));
        const openly = services.filter(s => ['telnet', 'ftp', 'www', 'api'].includes(s.name) && !s.address).map(s => s.name);
        if (openly.length) problems.push(['Unverschlüsselte Dienste ohne Begrenzung auf eigene Netze:', openly.join(', '), 'services']);
        if (rows('users').some(x => x.name === 'admin' && !yes(x.disabled))) problems.push(['Der Benutzer „admin“ ist aktiv. Ein eigener Name macht es Angreifern schwerer.', '', 'users']);
        const invalid = defs.areas.filter(a => rows(a.key).some(x => yes(x.invalid) && !yes(x.disabled)));
        for (const a of invalid) problems.push([`${bastionSay(a.label)}:`, bastionSay('Einträge sind ungültig'), a.key]);
        const grid = el('div', 'mt-cards');
        grid.append(card('Router', facts([['Name', one('identity').name], ['Modell', b.model || r['board-name']], ['Seriennummer', b['serial-number']], ['RouterOS', version], ['Neueste Version', state.outdated ? `${state.latest} (${u.channel})` : null], ['Firmware', b['current-firmware'] && el('span', null, raw('span', null, b['current-firmware']), ' ', state.firmware && badge('Neuere vorhanden', 'warn'))], ['Lizenz', l.level || l.nlevel], ['Betriebszeit', uptime(r.uptime)]])));
        grid.append(card('Auslastung', facts([['CPU', r['cpu-load'] !== undefined ? `${r['cpu-load']} %` : null], ['Kerne', r['cpu-count'] && `${r['cpu-count']}${r['cpu-frequency'] ? ` × ${r['cpu-frequency']} MHz` : ''}`], ['Arbeitsspeicher', share(r['total-memory'] - r['free-memory'], +r['total-memory']) + ' ' + bastionSay('von') + ' ' + bytes(r['total-memory'])], ['Speicherplatz', bytes(r['free-hdd-space']) + ' ' + bastionSay('frei von') + ' ' + bytes(r['total-hdd-space'])], ['Defekte Blöcke', r['bad-blocks'] && r['bad-blocks'] !== '0' ? r['bad-blocks'] + ' %' : null], ...health.map(([n, v, t]) => [Names[n] ?? n, t ? `${v} ${t === 'C' ? '°C' : t}` : v])])));
        const wan = rows('routes').filter(x => x['dst-address'] === '0.0.0.0/0' && yes(x.active)), cloud = one('cloud');
        grid.append(card('Internet', facts([['Ausgang', wan.map(x => { const [gate, port] = (x['immediate-gw'] || x['gateway-status']?.replace(/ reachable via +/, '%') || x.gateway || '').split('%'); return port ? `${port} (${gate})` : gate; }).join(', ') || null], ['Öffentliche Adresse', cloud['public-address']], ['Name im Internet', cloud['dns-name']], ['DNS-Server', [one('dns').servers, one('dns')['dynamic-servers']].filter(Boolean).join(',').replaceAll(',', ', ')], ['Geräte über DHCP', String(rows('leases').filter(x => x.status === 'bound').length)], ['WLAN-Geräte', rows('wifi').length || rows('wireless').length ? String(rows('wifi-clients').length + rows('wireless-clients').length) : null], ['VPN-Einwahlen', String(rows('ppp-active').length)]])));
        const auto = state.backup;
        if (flag('backup')) grid.append(card('Sicherung', facts([['Zuletzt geprüft', auto.at ? stamp(auto.at) : bastionSay('Noch nie')], ['Gespeicherte Stände', String(auto.count)], ['Täglich', el('span', null, auto.off ? 'Aus' : 'Ein')], ['Problem', auto.problem && el('span', 'danger-text', auto.problem)]]), button('Ansehen', 'secondary small', () => show('backups'))));
        for (const f of defs.forms) {
            if (!state.areas[f.key]) continue;
            const now = one(f.key);
            grid.append(card(f.label, facts(f.fields.map(x => [x.label, ['yes', 'no', 'true', 'false'].includes(now[x.key]) ? bastionSay(words(plain(now[x.key]))) : x.key.includes('servers') ? now[x.key]?.replaceAll(',', ', ') : now[x.key]])), f.change && f.fields.some(x => x.edit) && button('Ändern', 'secondary small', () => settings(f, now))));
        }
        const box = el('div', null);
        if (problems.length) box.append(el('div', 'mt-hints', ...problems.map(([text, what, area]) => { const a = el('button', 'link-button', 'Ansehen'); a.type = 'button'; a.addEventListener('click', () => show(area)); return el('div', 'notice warn-box', el('span', null, text), ' ', raw('span', null, what), ' ', a); })));
        box.append(grid);
        return box;
    }
    function settings(f, now) {
        const w = window.bastionDialog(f.label), all = new Map(), error = el('p', 'connect-warn'); error.hidden = true;
        for (const x of f.fields.filter(x => x.edit)) { const c = control(x, now[x.key]); all.set(x, c); w.content.append(field(x.label, c, x.hint)); }
        w.content.append(error); w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const values = Object.fromEntries([...all].map(([x, c]) => [x.key, c.read()]).filter(([k, v]) => v !== plain(now[k])));
            if (!Object.keys(values).length) { w.d.close(); return; }
            w.ok.disabled = true;
            const r = await run('Form', { Key: f.key, Values: values });
            w.ok.disabled = false;
            if (!r || r.state === 'failed') { error.hidden = false; error.textContent = r?.message ?? ''; } else w.d.close();
        });
    }

    // ---- Verkehr (NetFlow) ----
    let hours = 24;
    async function traffic(box) {
        const head = el('div', 'mt-bar'), body = el('div');
        const on = state.flow.on, pick = select([[1, 'Letzte Stunde'], [6, '6 Stunden'], [24, '24 Stunden'], [168, '7 Tage']].map(([v, t]) => [String(v), t]), String(hours));
        pick.addEventListener('change', () => { hours = +pick.value; render(); });
        head.append(pick, el('span', 'remote-spacer'));
        if (flag('manage')) head.append(button(on ? 'Auswertung ausschalten' : 'Auswertung einschalten', on ? 'secondary small' : 'small', async () => {
            if (!await window.bastionConfirm(on ? 'Auswertung ausschalten? Der Router schickt dann keine Verkehrsdaten mehr. Die bisherigen bleiben 14 Tage.' : 'Auswertung einschalten? Bastion stellt am Router „Traffic Flow“ ein. Er meldet dann per NetFlow an das überwachende Gerät, wer wie viel überträgt, auf UDP-Port 2055. Gespeichert werden Adressen und Datenmengen, keine Inhalte.', { ok: on ? 'Ausschalten' : 'Einschalten' })) return;
            run('Flow', form({ on: !on }));
        }));
        box.replaceChildren(head, body);
        if (state.flow.problem) body.append(el('div', 'notice warn-box', state.flow.problem));
        let r;
        try { r = await call(`${base}?handler=Flow&hours=${hours}`); } catch (e) { body.append(el('p', 'sys-empty muted', e.message)); return; }
        if (!r.hosts.length) { body.append(el('p', 'sys-empty muted', on ? 'Noch keine Daten. Nach dem Einschalten dauert es etwa fünf Minuten. Kommt nichts, sperrt vielleicht eine Firewall UDP-Port 2055 am überwachenden Gerät.' : 'Zeigt, welches Gerät wie viel Internetverkehr verursacht, womit und wohin. Dafür meldet der Router seine Verbindungen per NetFlow.')); return; }
        body.append(chart(r.line));
        const list = (title, key, heads, data, line) => {
            const t = el('table', 'devices live-table'), b = el('tbody', null, ...data.map(line)); t.dataset.cols = 'mt-flow-' + key;
            t.append(el('thead', null, el('tr', null, ...heads.map((h, i) => el('th', i ? 'num' : null, h)))), b);
            return el('section', 'mt-flow', el('h3', null, title), el('div', 'table-scroll', t));
        };
        const n = v => { const t = el('td', 'num', bytes(v)); t.dataset.value = v; return t; };
        body.append(el('div', 'mt-flows', list('Geräte', 'hosts', ['Gerät', 'Herunter', 'Hoch'], r.hosts, h => el('tr', null, el('td', null, h.ip === 'Router' ? el('span', null, 'Der Router selbst') : raw('span', null, h.name || h.ip), h.name && raw('small', 'muted block mono', h.ip)), n(h.down), n(h.up))),
            list('Womit', 'apps', ['Dienst', 'Daten'], r.apps, a => el('tr', null, el('td', null, bastionSay(a.name)), n(a.bytes))), list('Wohin', 'peers', ['Adresse', 'Daten'], r.peers, a => el('tr', null, raw('td', 'mono', a.name), n(a.bytes)))));
    }
    /** Verlauf, oben herunter und unten hoch. */
    function chart(line) {
        const W = 1000, H = 160, max = Math.max(1, ...line.flatMap(l => [l[1], l[2]])), x0 = line[0][0], x1 = Math.max(x0 + 1, line.at(-1)[0]);
        const X = t => (t - x0) / (x1 - x0) * W, path = i => 'M' + line.map(l => `${X(l[0]).toFixed(1)},${(H - 4 - l[i] / max * (H - 12)).toFixed(1)}`).join('L');
        const box = el('div', 'mt-chart');
        box.innerHTML = `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img"><path class="down" d="${path(1)}"/><path class="up" d="${path(2)}"/></svg>`;
        box.append(el('div', 'mt-legend', el('span', 'down', 'Herunter'), el('span', 'up', 'Hoch'), el('span', 'remote-spacer'), el('span', 'muted', `${bastionSay('Spitze')} ${rate(max)}`), el('span', 'muted', `${stamp(x0)} – ${stamp(x1)}`)));
        return box;
    }

    // ---- Sicherungen ----
    async function backups(box) {
        const bar = el('div', 'mt-bar'), body = el('div', null, el('p', 'sys-empty muted', 'Lade …'));
        const auto = check('Jeden Tag von selbst sichern', !state.backup.off, async v => { const r = await post('BackupAuto', form({ on: v })); window.bastionToast(r.message, r.ok ? 'ok' : 'error'); state.backup.off = !v; });
        bar.append(auto, el('span', 'remote-spacer'), button('Jetzt sichern', 'small', async b => { b.disabled = true; b.textContent = 'Wird gesichert …'; const r = await post('Backup', form({})); window.bastionToast(r.message, r.ok ? 'ok' : 'error'); await load(); }));
        box.replaceChildren(bar, body);
        let list;
        try { list = await call(`${base}?handler=Backups`); } catch (e) { body.replaceChildren(el('p', 'sys-empty muted', e.message)); return; }
        if (state.backup.problem) body.append(el('div', 'notice warn-box', state.backup.problem));
        if (!list.length) { body.replaceChildren(el('p', 'sys-empty muted', 'Noch keine Sicherung. Bastion sichert jeden Tag und vor jeder Änderung, wenn sich etwas geändert hat.')); return; }
        const t = el('table', 'devices live-table mt-table'), b = el('tbody'); t.dataset.cols = 'mt-backups';
        const heads = ['Zeit', 'Anlass', 'Von', 'RouterOS', 'Größe', 'Zurückspielen'].map(h => el('th', h === 'Größe' ? 'num' : null, h)), pick = el('th', 'sel'), last = el('th', 'live-actions'); last.dataset.filter = 'off'; heads[0].dataset.date = '';
        t.append(el('thead', null, el('tr', null, pick, ...heads, last)), b);
        const drop = async item => { const r = await post('BackupDelete', form({ backup: item.id })); return { ok: r.ok === true, message: r.message }; };
        body.replaceChildren(el('div', 'table-scroll', t));
        const picks = window.bastionBulk(t, { one: 'Sicherung', many: 'Sicherungen', remove: drop, done: load, actions: [{ label: 'Vergleichen', when: l => l.length === 2, run: l => compare(l[0].id, l[1].id) }] });
        for (const x of list) {
            const when = el('td', null, stamp(x.at)); when.dataset.value = Date.parse(x.at) / 1000;
            const size = el('td', 'num', bytes(x.size)); size.dataset.value = x.size;
            const tr = el('tr', null, picks.cell(x.id, stamp(x.at), x), when, el('td', 'mt-cell', x.reason), x.by ? raw('td', null, x.by) : el('td', 'muted', 'Bastion'), raw('td', null, x.version), size, el('td', null, x.full ? badge('Möglich', 'ok') : badge('Nur Befehle')),
                el('td', 'live-actions', button('Änderungen', 'secondary small', () => compare(x.id)), iconButton(Dots, 'Weitere Aktionen', q => { const p = q.getBoundingClientRect(); menu(x, p.left, p.bottom + 4); })));
            tr.addEventListener('contextmenu', e => { if (!e.shiftKey) { e.preventDefault(); menu(x, e.clientX, e.clientY); } });
            b.append(tr);
        }
        function menu(x, px, py) {
            const I = window.bastionMenu.item, Arrow = 'M12 4v11M7 10l5 5 5-5M5 20h14';
            window.bastionMenu(px, py, stamp(x.at), [I('diff', 'M8 4v16M16 4v16M4 8h8M12 16h8', 'Änderungen ansehen') + I('text', Arrow, 'Befehle herunterladen (.rsc)') + (x.full ? I('full', Arrow, 'Vollständig herunterladen (.backup)') : ''),
                (x.full && flag('manage') ? I('restore', 'M3.5 12a8.5 8.5 0 1 0 2.6-6.1M3.5 4v4.5H8', 'Zurückspielen', '', 'danger-text') : '') + I('delete', Trash, 'Löschen', '', 'danger-text')], async key => {
                if (key === 'diff') compare(x.id);
                if (key === 'text' || key === 'full') download({ backup: x.id, full: key === 'full' });
                if (key === 'delete' && await window.bastionConfirm(`Sicherung vom ${stamp(x.at)} löschen?`, { danger: true, ok: 'Löschen' })) { await drop(x); load(); }
                if (key === 'restore' && await window.bastionConfirm(`Sicherung vom ${stamp(x.at)} zurückspielen? Der Router ersetzt alle Einstellungen durch diesen Stand und startet neu. Alles dahinter ist so lange ohne Netz. Den jetzigen Stand sichert Bastion vorher.`, { danger: true, ok: 'Zurückspielen' })) { setState('Wird zurückgespielt …', 'maint'); const r = await post('Restore', form({ backup: x.id })); window.bastionToast(r.message, r.ok ? 'ok' : 'error'); load(); }
            });
        }
    }
    function download(values) {
        const f = el('form'); f.method = 'post'; f.action = `${base}?handler=BackupFile`; f.hidden = true;
        for (const [k, v] of Object.entries({ ...values, __RequestVerificationToken: token() })) { const i = el('input'); i.name = k; i.value = v; f.append(i); }
        document.body.append(f); f.submit(); f.remove();
    }
    async function compare(id, other) {
        const r = await post('Compare', form({ backup: id, with: other }));
        if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
        const w = window.bastionDialog(`${bastionSay('Stand vom')} ${stamp(r.at)}`, 'wide'), text = r.lines.map(l => (l.kind || ' ') + ' ' + l.text).join('\n');
        w.content.append(el('p', 'muted', r.against ? `${bastionSay('Verglichen mit dem Stand vom')} ${stamp(r.against)}` : 'Davor gibt es keine Sicherung, darum steht hier alles.'));
        const pre = raw('pre', 'mt-output mt-diff');
        pre.append(...r.lines.map(l => el('span', l.kind === '+' ? 'add' : l.kind === '-' ? 'gone' : l.kind === '@' ? 'gap' : l.text[0] === '/' ? 'path' : null, l.kind === '@' ? '⋯' : `${l.kind || ' '} ${l.text}`)));
        w.content.append(r.lines.length ? pre : el('p', null, 'Es gibt keine Unterschiede.'));
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Kopieren'; w.ok.addEventListener('click', () => copy(text));
    }

    // ---- Werkzeuge und Befehle ----
    function toolbox() {
        return el('div', 'mt-tools', ...defs.actions.filter(a => a.fields?.length).map(a => { const b = button(a.label, 'secondary', () => act(a)); return b; }));
    }
    function commands() {
        const area = input('', { lines: 12, mono: true, placeholder: '/ip firewall address-list\nadd list=gesperrt address=203.0.113.5', label: 'Befehle' }), safe = check('Zurücknehmen, wenn der Router danach nicht erreichbar ist', true, null, `Der Router lädt dann nach ${defs.minutes} Minuten die Sicherung von vorher und startet neu.`), out = raw('pre', 'mt-output'); out.hidden = true;
        area.dataset.noDraft = '';
        const go = button('Ausführen', '', async () => {
            if (!area.value.trim()) return;
            if (!await window.bastionConfirm('Diese Befehle am Router ausführen? Bastion sichert den Stand vorher.', { ok: 'Ausführen', danger: true })) return;
            go.disabled = true; out.hidden = true;
            const r = await run('Script', { Script: area.value, Guard: safe.input.checked }, 'Läuft am Router …');
            go.disabled = false;
            // Nach dem Neuzeichnen steht hier ein neues Fenster, darum die Antwort extra.
            if (r) { out.hidden = false; out.textContent = [r.output, r.state === 'failed' ? r.message : ''].filter(Boolean).join('\n') || bastionSay('Ausgeführt, ohne Ausgabe.'); }
        });
        return el('div', 'mt-commands', area, safe, el('div', 'mt-bar', el('span', 'muted fine', 'Wie in der Konsole von RouterOS, eine Zeile je Befehl. Der Text kommt nicht ins Protokoll.'), el('span', 'remote-spacer'), go), out);
    }

    // ---- Seite ----
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const views = new Map();
    function render() {
        if (!state) return;
        const def = byKey.get(shown);
        $$('[data-mt-area]').forEach(b => b.setAttribute('aria-current', String(b.dataset.mtArea === shown)));
        $('[data-mt-title]').textContent = def?.label ?? Own[shown];
        textEl.textContent = def?.hint ?? '';
        filter.hidden = !def; tools.replaceChildren();
        setState(`${bastionSay('Stand')} ${stamp(state.at)}${state.via ? `, ${bastionSay('über')} ${state.via === 'rest' ? 'REST' : 'SSH'}` : ''}`, flag('online') ? 'online' : '');
        if (def) {
            if (def.add) { const b = button('Neu', 'small', () => edit(def)); b.prepend(icon(Plus), ' '); tools.append(b); }
            if (def.key === 'hotspot-users' && def.add) tools.prepend(button('Gutscheine erzeugen', 'secondary small', vouchers));
            let v = views.get(shown); if (!v) views.set(shown, v = table(def));
            if (v.box.parentElement !== pane) pane.replaceChildren(v.box);
            v.set(rows(shown));
        } else if (shown === 'overview') pane.replaceChildren(overview());
        else if (shown === 'traffic') traffic(pane);
        else if (shown === 'backups') backups(pane);
        else if (shown === 'tools') { if (!pane.querySelector('.mt-tools')) pane.replaceChildren(toolbox()); }
        else if (shown === 'commands') { if (!pane.querySelector('.mt-commands')) pane.replaceChildren(commands()); }
    }
    function vouchers() {
        const w = window.bastionDialog('Gutscheine erzeugen'), count = input('10', { type: 'number' }), profile = select([['', 'default'], ...rows('hotspot-profiles').map(p => p.name).filter(n => n && n !== 'default').map(n => [n, n])]), time = select([['1h', '1 Stunde'], ['3h', '3 Stunden'], ['1d', '1 Tag'], ['7d', '7 Tage'], ['30d', '30 Tage'], ['', 'Unbegrenzt']], '1d'), server = select([['', 'Alle Portale'], ...rows('hotspots').map(h => [h.name, h.name])]), note = input('', { placeholder: 'z. B. Tagung', max: 60 });
        count.min = 1; count.max = 100;
        w.content.append(field('Anzahl', count, 'Höchstens 100 auf einmal'), field('Gültig', time, 'Zählt nur, solange der Gast angemeldet ist'), field('Profil', profile, 'Bandbreite und Geräte je Gutschein'), field('Portal', server), field('Notiz', note));
        w.ok.textContent = 'Erzeugen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const n = Math.min(100, Math.max(1, +count.value || 0)); w.ok.disabled = true;
            const r = await post('Vouchers', { Count: n, Time: time.value, Profile: profile.value, Server: server.value, Note: note.value.trim() });
            w.ok.disabled = false; window.bastionToast(r.message, r.state === 'done' ? 'ok' : 'error');
            if (r.state !== 'done') return;
            w.d.close(); load(); codes(r.output.split('\n'), time.selectedOptions[0].textContent);
        });
    }
    /** Die neuen Codes, einmal zum Drucken. */
    function codes(list, valid) {
        const w = window.bastionDialog('Gutscheine', 'wide'); w.d.dataset.noDirty = '';
        const sheet = el('div', 'mt-vouchers', ...list.map(c => el('div', null, el('small', null, 'WLAN-Gutschein'), raw('strong', 'mono', c), el('small', 'muted', `${bastionSay('Gültig')}: ${bastionSay(valid)}`))));
        w.content.append(el('p', 'muted', 'Name und Kennwort sind derselbe Code. Am Router stehen sie unter „Gutscheine und Gäste“.'), sheet);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Drucken';
        w.actions.prepend(button('Kopieren', 'secondary', () => copy(list.join('\n'))));
        w.ok.addEventListener('click', () => { document.body.classList.add('mt-printing'); window.print(); document.body.classList.remove('mt-printing'); });
    }
    function pending() {
        const box = $('[data-mt-pending]'), p = state.pending, badge = $('.page-head .status'), there = state.online && p?.state !== 'waiting';
        badge.className = 'status ' + (there ? 'online' : 'offline'); badge.textContent = there ? 'Erreichbar' : 'Nicht erreichbar';
        if (!p) { box.replaceChildren(); return; }
        if (p.state === 'undone') {
            box.replaceChildren(el('div', 'notice error-box', el('strong', null, 'Der Router hat eine Änderung zurückgenommen.'), ' ', el('span', null, 'Er war danach nicht mehr erreichbar:'), ' ', el('span', null, p.what), ' ', flag('manage') && button('Verstanden', 'secondary small', async () => { await post('Dismiss', form({})); load(); })));
            return;
        }
        box.replaceChildren(el('div', 'notice warn-box', el('strong', null, 'Der Router ist nach einer Änderung nicht mehr erreichbar.'), ' ', el('span', null, p.what), el('br'), el('span', null, p.full ? 'Meldet er sich nicht, lädt er die Sicherung von vorher und startet neu, spätestens um' : 'Meldet er sich nicht, nimmt er sie selbst zurück, spätestens um'), ' ', el('strong', null, new Date(p.untilUtc).toLocaleTimeString(bastionLang.dates, { timeStyle: 'short' })), '.'));
        clearTimeout(pending.timer); pending.timer = setTimeout(load, 5000);
    }
    function count() {
        for (const b of $$('[data-mt-area]')) {
            const def = byKey.get(b.dataset.mtArea); if (!def) { if (b.dataset.mtArea === 'backups') b.querySelector('.sys-count').textContent = state.backup.count || ''; continue; }
            b.hidden = !state.areas[def.key] && !['log', 'files'].includes(def.key);
            b.querySelector('.sys-count').textContent = rows(def.key).length ? rows(def.key).length.toLocaleString(bastionLang.numbers) : '';
        }
        for (const g of $$('[data-mt-group]')) g.hidden = !g.querySelector('[data-mt-area]:not([hidden])');
        const pick = $('[data-mt-pick]');
        pick.replaceChildren(...$$('[data-mt-group]:not([hidden])').map(g => { const o = document.createElement('optgroup'); o.label = g.dataset.mtGroup; o.append(...[...g.querySelectorAll('[data-mt-area]:not([hidden])')].map(b => new Option(b.querySelector('span').textContent, b.dataset.mtArea))); return o; }));
        pick.value = shown;
    }
    async function load() {
        try { state = await call(`${base}?handler=State`); } catch (e) { setState(e.message, 'offline'); return; }
        root.dataset.online = state.online ? '1' : '0'; refresh.disabled = !state.online;
        count(); pending(); render();
    }
    async function reread() {
        refresh.disabled = true; setState('Wird live abgefragt …', 'maint');
        const r = await post('Read', form({ area: byKey.has(shown) ? shown : '' }));
        if (!r.ok) window.bastionToast(r.message, 'error');
        await load();
    }
    function show(area) {
        shown = area; filter.value = ''; history.replaceState(null, '', '#' + area); render(); $('[data-mt-pick]').value = area;
        // Protokoll und Dateien liest Bastion erst, wenn jemand hinsieht.
        if (['log', 'files'].includes(area) && flag('online')) reread();
        window.dispatchEvent(new Event('resize'));
    }
    $$('[data-mt-area]').forEach(b => b.addEventListener('click', () => show(b.dataset.mtArea)));
    $('[data-mt-pick]').addEventListener('change', e => show(e.target.value));
    filter.addEventListener('input', render);
    refresh.addEventListener('click', reread);
    const quick = defs.actions.filter(a => !a.fields?.length);
    if (quick.length) $('[data-mt-head]').append(...quick.filter(a => a.key === 'check-update').map(a => button(a.label, 'secondary', () => act(a))), iconButton(Dots, 'Weitere Aktionen', b => { const q = b.getBoundingClientRect(); window.bastionMenu(q.left - 180, q.bottom + 4, root.dataset.name, [quick.filter(a => a.key !== 'check-update').map(a => window.bastionMenu.item(a.key, Bolt, a.label)).join('')], key => act(quick.find(a => a.key === key))); }, 'boxed'));
    const wanted = location.hash.slice(1);
    if (byKey.has(wanted) || Own[wanted] && $(`[data-mt-area="${wanted}"]`)) shown = wanted;
    window.addEventListener('hashchange', () => { const a = location.hash.slice(1); if (a !== shown && (byKey.has(a) || Own[a])) show(a); });
    load();
})();
