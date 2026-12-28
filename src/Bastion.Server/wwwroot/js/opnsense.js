// Bastion RMM – eine OPNsense von innen (ab 0.85.0). Links die Bereiche, rechts Tabelle, Übersicht, Verkehr, Sicherungen oder Gutscheine.
// Welche Bereiche es gibt, beschreibt der Server (OpnCatalog.cs). Welche Felder sie haben und was dort erlaubt ist, sagt die Firewall selbst.
(() => {
    'use strict';
    const root = document.querySelector('[data-opnsense]');
    if (!root) return;
    const { el, icon, button, iconButton, call, field, check, input, select } = window.bastionDom, { raw, stamp, bytes, badge, cell, time, form, facts, card, match, poster, traffic, diff, codes } = window.bastionNet;
    const $ = s => document.querySelector(s), $$ = s => [...document.querySelectorAll(s)], base = root.dataset.base, flag = k => root.dataset[k] === '1', may = (...rights) => window.bastionMay(...rights), change = def => flag('manage') && may(def.right), post = poster(base);
    const defs = JSON.parse($('[data-opn-defs]').textContent), byKey = new Map(defs.areas.map(a => [a.key, a]));
    const pane = $('[data-opn-pane]'), stateEl = $('[data-opn-state]'), filter = $('[data-opn-filter]'), tools = $('[data-opn-tools]'), refresh = $('[data-opn-refresh]'), textEl = $('[data-opn-text]');
    const Pen = 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Dots = 'M5 12h.01M12 12h.01M19 12h.01', Up = 'M12 19V5M6 11l6-6 6 6', Down = 'M12 5v14M6 13l6 6 6-6', Power = 'M12 3v9M6.3 7a8 8 0 1 0 11.4 0', Plus = 'M12 5v14M5 12h14', Twin = 'M9 9h11v11H9zM5 15H4V4h11v1', Sheet = 'M6 3h9l4 4v14H6zM15 3v4h4M9 12h7M9 16h7';
    const Own = {
        overview: ['Übersicht'], traffic: ['Verkehr'], backups: ['Sicherungen'], legacy: ['Alte Regeln', 'Regeln und NAT aus der alten Ansicht der OPNsense. Hier lassen sie sich schalten und löschen, ändern geht nur an der Firewall. Regeln einer einzelnen Schnittstelle gelten erst nach denen unter „Regeln“.'],
        leases: ['Vergebene Adressen', 'Welches Gerät gerade welche Adresse vom DHCP-Server der Firewall hat.'], guests: ['Gutscheine', 'Zugangscodes für das Gäste-Portal. Die Firewall speichert Kennwörter nur verschlüsselt, zu sehen sind sie nur direkt nach dem Erstellen.'], sessions: ['Angemeldete Gäste', 'Wer gerade am Gäste-Portal angemeldet ist.'],
    };
    const Legacy = { filter: 'Regel', nat: 'Portfreigabe', outbound: 'Ausgehendes NAT' };
    let state = null, shown = 'overview', busy = false, loose = null;

    const rows = key => key === 'legacy' ? state?.legacy ?? [] : key === 'leases' ? state?.leases ?? [] : key === 'sessions' ? state?.sessions ?? [] : state?.areas[key]?.rows ?? [], fieldsOf = key => state?.areas[key]?.fields ?? [], isOn = r => 'enabled' in r ? r.enabled === '1' : r.disabled !== '1';
    const split = v => (v || '').split(/[,\n]/).map(x => x.trim()).filter(Boolean);
    const nets = () => (state.snapshot.interfaces ?? []).filter(i => i.key).map(i => [i.key, i.title]);
    /** Die OPNsense schreibt „lan“ für das Netz und „lanip“ für ihre Adresse darin. */
    const place = v => {
        if (v === 'any') return bastionSay('Alle');
        if (v === '(self)') return bastionSay('Diese Firewall');
        for (const [key, name] of nets()) { if (v === key) return `${name} (${bastionSay('Netz')})`; if (v === key + 'ip') return `${name} (${bastionSay('Adresse der Firewall')})`; }
        return v;
    };
    /** Der Wert, wie ihn ein Mensch liest. */
    const show = (f, r) => { const v = r[f.key]; return f.kind === 'bool' ? bastionSay(v === '1' ? 'Ja' : 'Nein') : f.kind === 'secret' ? bastionSay('Gesetzt') : f.kind === 'network' ? split(v).map(place).join(', ') : f.key === 'protocol' && v === 'any' ? bastionSay('Alle') : f.named ? bastionSay(r['%' + f.key] ?? v) : f.kind === 'lines' ? split(v).join(', ') : r['%' + f.key] ?? v; };
    const nameOf = (def, r) => def.key === 'legacy' ? r.descr || `${r.interface} ${r.source} → ${r.destination}` : r.description || r.descr || r.name || r.ifname || state.areas[def.key].columns.map(c => fieldsOf(def.key).find(f => f.key === c)).filter(f => f && r[f.key] && f.kind !== 'bool' && f.kind !== 'secret').slice(0, 3).map(f => show(f, r)).join(' ') || r['.id'];

    // ---- Ändern ----
    const Confirm = 'bastion-opn-confirm', asking = () => localStorage.getItem(Confirm) === '1';
    /** Führt etwas aus und zeigt danach den neuen Stand. */
    async function run(handler, body, working = 'Wird an der Firewall geändert …') {
        if (busy) { window.bastionToast('Es läuft noch eine Änderung.', 'info'); return null; }
        busy = true; setState(working, 'maint'); root.setAttribute('aria-busy', 'true');
        const r = await post(handler, body);
        busy = false; root.removeAttribute('aria-busy');
        window.bastionToast(r.message, r.state === 'done' ? 'ok' : r.state === 'waiting' ? 'info' : 'error');
        await load();
        return r;
    }
    const send = edit => run('Edit', { Edit: edit, Confirm: asking() });
    const guard = def => def.harmless ? '' : ' ' + bastionSay('Bastion sichert vorher. Ist die Firewall danach nicht mehr erreichbar, nimmt sie es selbst zurück.');
    /** Aliase, die die OPNsense selbst anlegt und pflegt. */
    const fixed = (def, r) => def.key === 'aliases' && (r.type === 'internal' || ['bogons', 'bogonsv6', 'virusprot', 'sshlockout'].includes(r.name));
    const several = (def, list) => list.length === 1 ? `„${nameOf(def, list[0])}“` : `${list.length} ${bastionSay('Einträge')}`;

    /** Vorschläge für Adressen und Ports. Eintippen geht immer. */
    function suggest(i, kind) {
        const aliases = rows('aliases').filter(a => (a.type === 'port') === (kind === 'port')).map(a => [a.name, a.description]);
        const all = kind === 'port' ? [['22', 'SSH'], ['53', 'DNS'], ['80', 'HTTP'], ['443', 'HTTPS'], ['3389', 'RDP'], ...aliases] : [['any', place('any')], ['(self)', place('(self)')], ...nets().flatMap(([k]) => [[k, place(k)], [k + 'ip', place(k + 'ip')]]), ...aliases];
        const list = el('datalist', null, ...all.map(([v, t]) => new Option(t || v, v))); list.id = 'opn-list-' + Math.random().toString(36).slice(2); list.translate = false;
        i.setAttribute('list', list.id);
        const box = el('div', 'mt-choice', i, list); box.read = i.read; return box;
    }
    /** Eingabefeld zu einem Wert. control.read() liefert den Wert für die Firewall. */
    function control(f, value) {
        value ??= '';
        if (f.kind === 'bool') { const s = select([['1', 'Ja'], ['0', 'Nein']], value === '1' ? '1' : '0'); s.read = () => s.value === '0' && !value ? value : s.value; return s; }
        if (f.kind === 'secret') { const i = input('', { type: 'password', placeholder: value ? 'Unverändert' : '' }); i.autocomplete = 'new-password'; i.dataset.noDraft = ''; i.read = () => i.value.trim(); return i; }
        if (f.kind === 'lines') { const i = input(value, { lines: 6, mono: true }); i.read = () => split(i.value).join('\n'); return i; }
        if (f.kind === 'select') {
            const list = f.options.map(([v, t]) => [v, f.named ? bastionSay(t || v) : f.key === 'protocol' && v === 'any' ? bastionSay('Alle') : t || v || '—']); if (!list.some(o => o[0] === value)) list.unshift([value, value || '—']);
            const s = select(list, value); s.translate = false; s.read = () => s.value; return s;
        }
        if (f.kind === 'many') {
            const picked = new Set(split(value)), all = [...f.options.filter(o => o[0]), ...[...picked].filter(v => !f.options.some(o => o[0] === v)).map(v => [v, v])], list = el('div', 'opn-many');
            for (const [v, t] of all) { const c = check(f.named ? bastionSay(t || v) : t || v, picked.has(v), on => { if (on) picked.add(v); else picked.delete(v); }); c.translate = false; list.append(c); }
            if (!all.length) list.append(el('small', 'muted', 'Noch nichts zur Auswahl.'));
            const box = el('div', 'mt-choice', list);
            if (all.length > 10) { const q = input('', { type: 'search', placeholder: 'Suchen …', label: 'Suchen' }); q.dataset.noDraft = ''; q.addEventListener('input', () => { const w = q.value.trim().toLowerCase(); for (const c of list.children) c.hidden = !c.textContent.toLowerCase().includes(w); }); box.prepend(q); }
            // Die Firewall behält die Reihenfolge, in der sie die Auswahl nennt.
            box.read = () => { const now = all.map(([v]) => v).filter(v => picked.has(v)); return now.length === split(value).length && now.every(v => split(value).includes(v)) ? value : now.join(','); };
            return box;
        }
        const i = input(value); i.read = () => f.kind === 'list' ? split(i.value).join(',') : i.value.trim();
        return f.kind === 'network' || f.kind === 'port' ? suggest(i, f.kind) : i;
    }
    /** Alle Felder eines Fensters, die wichtigen vorn. */
    function sheet(w, fields, from, isNew) {
        const all = new Map(), main = el('div', 'mt-form'), more = el('div', 'mt-form');
        for (const f of fields) {
            const old = isNew && !(f.key in from) ? f.start : from[f.key] ?? '', c = control(f, old), label = f.label + (f.required && f.kind !== 'bool' ? ' *' : ''), hint = f.hint ?? (f.kind === 'list' ? 'Mehrere mit Komma' : f.kind === 'lines' ? 'Je Zeile ein Eintrag' : null);
            // Eine Liste mit Kästchen darf nicht selbst in einer Beschriftung stehen, sonst schaltet jeder Klick das erste.
            const box = f.kind === 'many' ? el('div', 'field', el('span', null, label), c, hint && el('small', 'muted', hint)) : field(label, c, hint), wrong = el('small', 'danger-text'); wrong.hidden = true; box.append(wrong);
            if (f.kind === 'lines') box.classList.add('mt-wide');
            all.set(f.key, { f, c, old, wrong, box }); (f.front || f.required || !isNew && old && old !== f.start ? main : more).append(box);
        }
        w.content.append(main);
        const rest = more.childElementCount && el('details', 'mt-more', el('summary', null, 'Weitere Einstellungen'), more); if (rest) w.content.append(rest);
        const error = el('p', 'connect-warn'); error.hidden = true; w.content.append(error);
        return {
            all,
            /** Was die Firewall zu welchem Feld meldet. */
            fail(r) {
                error.hidden = false; error.textContent = r?.message ?? '';
                const said = r?.fields ? JSON.parse(r.fields) : {};
                for (const [key, x] of all) { x.wrong.hidden = !said[key]; x.wrong.textContent = said[key] ?? ''; if (said[key] && rest && more.contains(x.box)) rest.open = true; }
            },
        };
    }

    /** Fenster zum Anlegen oder Ändern. copyOf = Vorlage für einen neuen Eintrag. */
    function edit(def, row, { copyOf, before } = {}) {
        const from = { ...(row ?? copyOf ?? {}) }, w = window.bastionDialog(row ? `${bastionSay(def.label)}: ${bastionSay('ändern')}` : `${bastionSay(def.label)}: ${bastionSay('neu')}`, 'wide');
        if (row) w.content.append(raw('p', 'muted mt-of', nameOf(def, row)));
        if (from.subnet && from.subnet_bits) from.network = `${from.subnet}/${from.subnet_bits}`;
        if (copyOf) for (const f of fieldsOf(def.key)) if (f.kind === 'secret') delete from[f.key];
        const s = sheet(w, fieldsOf(def.key).filter(f => f.front || !f.key.startsWith('.')), from, !row);
        if (s.all.has('privkey') || s.all.has('psk')) {
            const psk = !s.all.has('privkey'), b = button('Schlüssel erzeugen', 'secondary small', async () => {
                b.disabled = true; const r = await post('Keys', form({ psk })); b.disabled = false;
                if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
                for (const key of psk ? ['psk'] : ['privkey', 'pubkey']) { const c = s.all.get(key)?.c; if (c) { c.value = r[key]; c.dispatchEvent(new Event('input', { bubbles: true })); } }
                window.bastionToast('Erzeugt. Gespeichert wird erst mit dem Knopf unten.', 'ok');
            });
            s.all.get(psk ? 'psk' : 'privkey').box.append(b);
        }
        if (!def.harmless) w.content.append(el('p', 'muted fine', 'Bastion sichert vorher. Ist die Firewall nach der Änderung nicht mehr erreichbar, nimmt sie alles von selbst zurück.'));
        w.ok.textContent = row ? 'Speichern' : 'Anlegen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const values = {}, seen = {};
            for (const [key, { f, c, old }] of s.all) {
                const v = c.read();
                if (f.kind === 'secret' ? !v : row ? v === old : v === f.start) continue;
                values[key] = v; if (row && f.kind !== 'secret' && key in row) seen[key] = row[key];
            }
            if (row && !Object.keys(values).length) { w.d.close(); return; }
            w.ok.disabled = w.cancel.disabled = true; w.ok.textContent = 'Wird geändert …';
            const r = await send({ Area: def.key, Verb: row ? 'set' : 'add', Ids: row ? [row['.id']] : [], Values: values, Seen: row ? seen : null, Before: before ?? null });
            w.ok.disabled = w.cancel.disabled = false; w.ok.textContent = row ? 'Speichern' : 'Anlegen';
            if (!r || r.state === 'failed') s.fail(r); else w.d.close();
        });
    }
    async function toggle(def, list, on) {
        if (!def.harmless && !on && !await window.bastionConfirm(`${several(def, list)} ${bastionSay('ausschalten?')}${guard(def)}`, { danger: true, ok: 'Ausschalten' })) return;
        send({ Area: def.key, Verb: on ? 'enable' : 'disable', Ids: list.map(r => r['.id']) });
    }
    async function remove(def, list) {
        if (!await window.bastionConfirm(`${several(def, list)} ${bastionSay('löschen?')}${guard(def)}`, { danger: true, ok: 'Löschen', items: list.length > 1 ? list.map(r => nameOf(def, r)) : undefined })) return;
        send({ Area: def.key, Verb: 'remove', Ids: list.map(r => r['.id']) });
    }
    /** Einträge für andere Firewalls merken. */
    async function template(def, list) {
        let known; try { known = await call(`${base}?handler=Templates`); } catch (e) { window.bastionToast(e.message, 'error'); return; }
        const w = window.bastionDialog('Als Vorlage speichern'), into = select([['', 'Neue Vorlage'], ...known.map(t => [t.id, t.name])], ''), name = input(list.length === 1 ? nameOf(def, list[0]) : def.label, { max: 100 }), line = field('Name', name);
        into.dataset.search = '';
        into.addEventListener('change', () => { line.hidden = !!into.value; });
        w.content.append(el('p', 'muted', `${several(def, list)}. ${bastionSay('Kennwörter und Schlüssel kommen nicht mit, danach fragt Bastion beim Anwenden. Verweise auf andere Einträge dieser Firewall fallen weg.')}`), field('Speichern in', into), line);
        w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => { const r = await post('Template', { Area: def.key, Ids: list.map(r => r['.id']), Name: name.value, Into: into.value || null }); window.bastionToast(r.message, r.ok ? 'ok' : 'error'); if (r.ok) w.d.close(); });
    }

    // ---- Tabellen ----
    /** Tabelle mit Suche, Filtern, Seiten und Auswahl. o = { key, heads(tr), row(r, picks), bulk, empty, text } */
    function grid(o) {
        const t = el('table', 'devices live-table mt-table'), body = el('tbody'), head = el('tr'), wrap = el('div', 'table-scroll', t); t.dataset.cols = 'opn-' + o.key;
        if (o.bulk) head.append(el('th', 'sel'));
        head.append(...o.heads); t.append(el('thead', null, head), body);
        const box = el('div', null, wrap), foot = window.bastionPaging.footerAfter(wrap, 'opn-' + o.key, () => draw()), picks = o.bulk && window.bastionBulk(t, o.bulk);
        let items = [];
        const line = r => o.row(r, picks, items), f = window.bastionFilter.attach(t, { items: () => items, row: line, change: () => { foot.reset(); draw(); } });
        function draw() {
            const list = foot.slice(f.apply(match(items, filter.value, o.text ?? (r => Object.values(r).join(' ')))));
            body.replaceChildren(...list.map(line));
            if (!list.length) { const none = el('td', 'empty-row', items.length ? 'Nichts passt zum Filter.' : o.empty); none.colSpan = head.children.length; body.append(el('tr', null, none)); }
        }
        return { box, draw, set(next) { items = next; draw(); } };
    }
    const head = (text, cls) => { const th = el('th', cls, text); if (cls === 'live-actions') th.dataset.filter = 'off'; if (cls === 'date') { th.className = ''; th.dataset.date = ''; } return th; };
    /** Zeile, die sich aufklappen lässt und mit der rechten Maustaste ihr Menü zeigt. */
    function wired(tr, name, acts, open) {
        const menu = (x, y) => window.bastionMenu(x, y, name, [acts.filter(a => !a.danger), acts.filter(a => a.danger)].filter(g => g.length).map(g => g.map(a => window.bastionMenu.item(a.key, a.icon, a.label, '', a.danger ? 'danger-text' : '')).join('')), key => acts.find(a => a.key === key)?.run());
        const first = acts.find(a => a.key === 'edit'), rest = acts.length > (first ? 1 : 0);
        tr.append(el('td', 'live-actions', first && iconButton(Pen, 'Ändern', first.run), rest && iconButton(Dots, 'Weitere Aktionen', b => { const q = b.getBoundingClientRect(); menu(q.left, q.bottom + 4); })));
        if (acts.length) tr.addEventListener('contextmenu', e => { if (!e.shiftKey) { e.preventDefault(); menu(e.clientX, e.clientY); } });
        if (open) { tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) open(); }); }
        return tr;
    }
    const mono = f => ['network', 'port', 'lines'].includes(f.kind) || /address|mac|addr|gateway|server|subnet|pools|pubkey|^ip$|network|target/.test(f.key);
    function value(f, r) {
        const v = r[f.key];
        if (v === undefined || v === '') return el('td', 'muted', '—');
        if (f.key === 'action') return el('td', null, badge(show(f, r), v === 'pass' ? 'ok' : 'bad'));
        if (f.kind === 'bool') return el('td', null, badge(v === '1' ? 'Ja' : 'Nein', v === '1' ? 'ok' : ''));
        if (f.kind === 'secret') return el('td', 'muted', 'Gesetzt');
        const t = raw('td', 'mt-cell' + (mono(f) ? ' mono' : ''), show(f, r)); t.title = t.textContent; return t;
    }
    /** Bei Regeln steht in der Spalte die Schnittstelle, ohne Angabe gelten sie überall. */
    const everywhere = (def, f, r) => def.key === 'rules' && f.key === 'interface' && !r.interface ? el('td', null, 'Alle') : null;
    function table(def) {
        const fields = fieldsOf(def.key), all = rows(def.key), cols = state.areas[def.key].columns.map(c => fields.find(f => f.key === c) ?? { key: c, label: c, kind: 'text' });
        const lead = def.key === 'rules' || def.move ? cols.filter(f => /^descr/.test(f.key)) : [], show = [...lead, ...cols.filter(f => !lead.includes(f))].filter(f => !all.length || f.key === 'interface' || all.some(r => r[f.key]));
        const manage = change(def), bulk = manage && (def.toggle || !def.look) && {
            one: 'Eintrag', many: 'Einträge',
            actions: [...(def.toggle ? [{ label: 'Einschalten', run: l => toggle(def, l, true), when: l => l.some(r => !isOn(r)) }, { label: 'Ausschalten', run: l => toggle(def, l, false), when: l => l.some(isOn) }] : []), ...(def.look ? [] : [{ label: 'Als Vorlage speichern', need: 'opnsense.manage.templates', run: l => template(def, l) }, { label: 'Löschen', run: l => remove(def, l) }])],
        };
        return grid({
            key: def.key, bulk, empty: 'Hier ist an der Firewall nichts eingetragen.',
            heads: [...(def.move ? [head('Nr.', 'num')] : []), ...(def.toggle ? [head('Zustand')] : []), ...show.map(f => head(f.label)), head('', 'live-actions')],
            row(r, picks, items) {
                const at = items.indexOf(r), on = !def.toggle || isOn(r), own = fixed(def, r), acts = manage && !own ? actionsOf(def, r, at) : [];
                const tr = el('tr', on ? null : 'mt-off', picks && (own ? picks.cell() : picks.cell(r['.id'], nameOf(def, r), r)), def.move && el('td', 'num muted', String(at + 1)), def.toggle && el('td', null, on ? badge('An', 'ok') : badge('Aus'), own && ' ', own && badge('Automatisch', 'info')), ...show.map(f => everywhere(def, f, r) ?? value(f, r)));
                return wired(tr, nameOf(def, r), acts, () => details(def, r, acts));
            },
        });
    }
    function actionsOf(def, r, at) {
        const all = [], list = rows(def.key);
        if (!def.look) all.push({ key: 'edit', icon: Pen, label: 'Ändern', run: () => edit(def, r) });
        if (def.toggle) all.push(isOn(r) ? { key: 'off', icon: Power, label: 'Ausschalten', run: () => toggle(def, [r], false) } : { key: 'on', icon: Power, label: 'Einschalten', run: () => toggle(def, [r], true) });
        if (def.look) return all;
        all.push({ key: 'copy', icon: Twin, label: 'Duplizieren', run: () => edit(def, null, { copyOf: r }) });
        if (def.move) {
            // Nur Regeln derselben Gruppe und Schnittstelle beeinflussen sich, an den anderen vorbei ändert Verschieben nichts.
            const group = x => (x.prio_group ?? '') === (r.prio_group ?? ''), near = x => group(x) && (x.interface ?? '') === (r.interface ?? ''), go = before => send({ Area: def.key, Verb: 'move', Ids: [r['.id']], Before: before?.['.id'] ?? null });
            const above = list.slice(0, at).filter(near), below = list.slice(at + 1).filter(near);
            if (above.length) all.push({ key: 'up', icon: Up, label: 'Nach oben', run: () => go(above.at(-1)) }); if (above.length > 1) all.push({ key: 'top', icon: Up, label: 'Ganz nach oben', run: () => go(above[0]) });
            if (below.length) all.push({ key: 'down', icon: Down, label: 'Nach unten', run: () => go(list.slice(list.indexOf(below[0]) + 1).find(group)) }); if (below.length > 1) all.push({ key: 'bottom', icon: Down, label: 'Ganz nach unten', run: () => go(null) });
            all.push({ key: 'above', icon: Plus, label: 'Neue Regel davor', run: () => edit(def, null, { copyOf: { interface: r.interface ?? '' }, before: r['.id'] }) });
        }
        all.push({ key: 'template', icon: Sheet, label: 'Als Vorlage speichern', run: () => template(def, [r]) }, { key: 'delete', icon: Trash, label: 'Löschen', danger: true, run: () => remove(def, [r]) });
        return all;
    }
    function details(def, r, acts) {
        const list = fieldsOf(def.key).filter(f => r[f.key] && !(f.kind === 'bool' && r[f.key] === '0' && !f.front)).map(f => ({ name: f.label, value: show(f, r), mono: true, long: f.kind === 'lines' }));
        window.bastionDetails(nameOf(def, r), [{ title: '', facts: list }], { under: `${bastionSay(def.label)}, ${root.dataset.name}`, actions: acts.filter(a => ['edit', 'on', 'off', 'delete'].includes(a.key)) });
    }
    /** Regeln aus der alten Ansicht der OPNsense: schalten und löschen. */
    function legacy() {
        const def = { key: 'legacy' }, manage = flag('manage') && may('opnsense.manage.rules'), Action = { pass: ['Erlauben', 'ok'], block: ['Verwerfen', 'bad'], reject: ['Ablehnen', 'bad'] };
        return grid({
            key: 'legacy', empty: 'Keine alten Regeln.', bulk: manage && { one: 'Eintrag', many: 'Einträge', actions: [{ label: 'Einschalten', run: l => toggle(def, l, true), when: l => l.some(r => !isOn(r)) }, { label: 'Ausschalten', run: l => toggle(def, l, false), when: l => l.some(isOn) }, { label: 'Löschen', run: l => remove(def, l) }] },
            heads: [...['Art', 'Zustand', 'Beschreibung', 'Schnittstelle', 'Aktion', 'Protokoll', 'Quelle', 'Ziel', 'Weiter an'].map(h => head(h)), head('', 'live-actions')],
            row(r, picks) {
                const on = isOn(r), acts = manage ? [on ? { key: 'off', icon: Power, label: 'Ausschalten', run: () => toggle(def, [r], false) } : { key: 'on', icon: Power, label: 'Einschalten', run: () => toggle(def, [r], true) }, { key: 'delete', icon: Trash, label: 'Löschen', danger: true, run: () => remove(def, [r]) }] : [];
                const what = Action[r.type];
                return wired(el('tr', on ? null : 'mt-off', picks && picks.cell(r['.id'], nameOf(def, r), r), el('td', null, Legacy[r.list] ?? r.list), el('td', null, on ? badge('An', 'ok') : badge('Aus')), cell(r.descr, 'mt-cell'), cell(split(r.interface).map(i => nets().find(n => n[0] === i)?.[1] ?? i).join(', ')), el('td', null, what ? badge(...what) : '—'), cell(r.protocol), cell(r.source, 'mono'), cell(r.destination, 'mono'), cell(r.target, 'mono')), nameOf(def, r), acts);
            },
        });
    }
    const leases = () => grid({
        key: 'leases', empty: 'Gerade ist keine Adresse vergeben.', heads: [head('Gerät'), head('IP-Adresse'), head('MAC-Adresse'), head('Schnittstelle'), head('Fest'), head('Läuft ab', 'date'), head('', 'live-actions')],
        row(r) {
            const fixed = r.is_reserved === '1' || r.is_reserved === 'true', until = +r.expire > 0 ? new Date(r.expire * 1000) : null, target = state.areas['dnsmasq-hosts'] && r.is_kea !== '1' ? 'dnsmasq-hosts' : 'kea-reservations', def = byKey.get(target);
            const acts = flag('manage') && may('opnsense.manage.network') && !fixed && state.areas[target] ? [{ key: 'fix', icon: Plus, label: 'Adresse fest vergeben', run: () => edit(def, null, { copyOf: target === 'dnsmasq-hosts' ? { host: r.hostname === '*' ? '' : r.hostname ?? '', ip: r.address, hwaddr: r.hwaddr } : { hostname: r.hostname ?? '', ip_address: r.address, hw_address: r.hwaddr } }) }] : [];
            return wired(el('tr', null, cell(r.hostname === '*' ? '' : r.hostname, 'host'), cell(r.address, 'mono'), cell(r.hwaddr, 'mono'), cell(r.if_descr), el('td', null, fixed ? badge('Ja', 'ok') : badge('Nein')), time(until)), r.hostname || r.address, acts);
        },
    });
    const sessions = () => grid({
        key: 'sessions', empty: 'Gerade ist niemand angemeldet.', heads: [head('Benutzer'), head('IP-Adresse'), head('MAC-Adresse'), head('Seit', 'date'), head('Herunter', 'num'), head('Hoch', 'num'), head('', 'live-actions')],
        row(r) {
            const size = v => { const t = el('td', 'num', bytes(v)); t.dataset.value = v; return t; };
            const acts = flag('manage') && may('opnsense.manage.guests') ? [{ key: 'end', icon: Power, label: 'Abmelden', danger: true, run: async () => { if (await window.bastionConfirm(`${bastionSay('Gast abmelden?')} ${r.name || r.ip}`, { danger: true, ok: 'Abmelden' })) run('Disconnect', form({ session: r.id, name: r.name || r.ip })); } }] : [];
            return wired(el('tr', null, cell(r.name, 'host'), cell(r.ip, 'mono'), cell(r.mac, 'mono'), time(r.since), size(r.down), size(r.up)), r.name || r.ip, acts);
        },
    });

    // ---- Übersicht ----
    function overview() {
        const S = state.snapshot, grid = el('div', 'opn-cards'), manage = flag('manage'), hints = [];
        const tone = r => r.state && badge(bastionSay(r.state), r.tone), info = (S.system ?? []).map(r => [bastionSay(r.title), r.value || r.state ? el('span', null, r.value && raw('span', null, String(r.value)), r.value && r.state && ' ', tone(r)) : null]);
        grid.append(card('Firewall', facts([...info, ['Betriebssystem', S.system ? null : state.version]])));
        if (S.gateways?.length) grid.append(card('Internet', facts(S.gateways.map(g => [g.title, el('span', null, g.address && raw('span', 'mono', g.address + ' '), tone(g), g.delay && raw('small', 'muted block', [g.delay, g.loss && g.loss !== '0.0 %' && `${bastionSay('Verlust')} ${g.loss}`].filter(Boolean).join(', ')))])), state.areas.gateways && button('Gateways', 'secondary small', () => go('gateways'))));
        if (S.interfaces?.length) grid.append(card('Schnittstellen', facts(S.interfaces.map(i => [i.title, el('span', null, tone(i), i.ipv4 && ' ', i.ipv4 && raw('span', 'mono', split(i.ipv4).join(', ')), raw('small', 'muted block', [i.device, i.speed].filter(Boolean).join(', ')))]))));
        if (S.vpn?.length) grid.append(card('VPN', facts(S.vpn.slice(0, 12).map(v => [v.title, el('span', null, tone(v), raw('small', 'muted block', [v.kind, v.remote].filter(Boolean).join(', ')))])), state.areas['wg-peers'] && button('WireGuard', 'secondary small', () => go('wg-peers'))));
        if (state.backup) grid.append(card('Sicherung', facts([['Letzte', state.backup.at ? stamp(state.backup.at) : bastionSay('Noch nie')], ['Gespeicherte Stände', String(state.backup.count)], ['Nach jeder Änderung', el('span', null, state.backup.off ? 'Aus' : 'Ein')]]), button('Ansehen', 'secondary small', () => go('backups'))));
        for (const f of state.forms) grid.append(card(f.label, facts(f.fields.filter(x => x.front).map(x => [x.label, f.values[x.key] ? show(x, f.values) : null])), change(f) && button('Ändern', 'secondary small', () => settings(f))));
        for (const g of S.gateways ?? []) if (g.tone === 'bad') hints.push(['Ein Gateway antwortet nicht:', g.title, null]);
        const open = rows('rules').filter(r => isOn(r) && r.action === 'pass' && r.direction !== 'out' && r.source_net === 'any' && r.source_not !== '1' && r.destination_net === 'any' && r.destination_not !== '1' && !r.destination_port && (S.gateways ?? []).some(g => split(r['%interface'] ?? r.interface).includes(g.interface)));
        if (open.length) hints.push(['Diese Regel lässt aus dem Internet alles durch:', open.map(r => nameOf(byKey.get('rules'), r)).join(', '), 'rules']);
        if (rows('legacy').length) hints.push([`${rows('legacy').length} ${bastionSay('Regeln stammen noch aus der alten Ansicht der OPNsense. Bastion kann sie schalten und löschen, aber nicht ändern.')}`, '', 'legacy', 'info']);
        for (const [key, a] of Object.entries(state.areas)) if (a.error) hints.push([`${bastionSay(byKey.get(key)?.label ?? key)}:`, a.error, null]);
        const box = el('div');
        if (hints.length) box.append(el('div', 'mt-hints', ...hints.map(([text, what, area, kind]) => { const a = el('button', 'link-button', 'Ansehen'); a.type = 'button'; a.addEventListener('click', () => go(area)); return el('div', 'notice ' + (kind ?? 'warn-box'), el('span', null, text), ' ', raw('span', null, what), ' ', area && a); })));
        box.append(grid);
        return box;
    }
    function settings(f) {
        const w = window.bastionDialog(f.label, 'wide'), s = sheet(w, f.fields, f.values, false);
        w.content.append(el('p', 'muted fine', 'Bastion sichert vorher. Ist die Firewall nach der Änderung nicht mehr erreichbar, nimmt sie alles von selbst zurück.'));
        w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const values = Object.fromEntries([...s.all].map(([key, x]) => [key, x.c.read(), x]).filter(([, v, x]) => x.f.kind === 'secret' ? v : v !== x.old));
            if (!Object.keys(values).length) { w.d.close(); return; }
            w.ok.disabled = true; const r = await run('Form', { Key: f.key, Values: values, Confirm: asking() }); w.ok.disabled = false;
            if (!r || r.state === 'failed') s.fail(r); else w.d.close();
        });
    }

    // ---- Verkehr (NetFlow) ----
    const flows = box => traffic(box, {
        url: base, flow: state.flow, self: 'Die Firewall selbst', toggle: flag('manage') && may('opnsense.manage.network') && button(state.flow.on ? 'Auswertung ausschalten' : 'Auswertung einschalten', state.flow.on ? 'secondary small' : 'small', flowSwitch),
        wait: 'Noch keine Daten. Nach dem Einschalten dauert es etwa fünf Minuten.', none: 'Zeigt, welches Gerät wie viel Verkehr verursacht, womit und wohin. Dafür meldet die Firewall ihre Verbindungen per NetFlow an den Agent, der auf ihr läuft.',
    });
    async function flowSwitch() {
        if (state.flow.on) { if (await window.bastionConfirm('Auswertung ausschalten? Die bisherigen Daten bleiben 14 Tage.', { ok: 'Ausschalten' })) run('Flow', form({ on: false })); return; }
        const w = window.bastionDialog('Auswertung einschalten'), all = state.flow.nets.map(n => { const c = check(n.name, n.own); c.translate = false; return [n, c]; });
        w.content.append(el('p', 'muted', 'Die Firewall meldet dann, wer wie viel überträgt. Die Meldungen bleiben auf der Firewall, der Agent zählt sie zusammen. Gespeichert werden Adressen und Datenmengen, keine Inhalte, höchstens 14 Tage.'), el('div', 'field', el('span', null, 'Diese Netze auswerten'), el('div', 'opn-many', ...all.map(a => a[1])), el('small', 'muted', 'Vorgeschlagen sind die eigenen Netze. Die Seite zum Internet braucht es nicht, sonst zählt Verkehr doppelt.')));
        w.ok.textContent = 'Einschalten'; w.ok.type = 'submit';
        w.ok.addEventListener('click', () => { const nets = all.filter(a => a[1].input.checked).map(a => a[0].key); if (!nets.length) { window.bastionToast('Bitte mindestens ein Netz wählen.', 'error'); return; } w.d.close(); const body = form({ on: true }); nets.forEach(n => body.append('nets', n)); run('Flow', body); });
    }

    // ---- Sicherungen ----
    async function backups(box) {
        const url = `/devices/${root.dataset.id}?handler=ConfigBackup`, tell = r => window.bastionToast(r.message ?? 'Gespeichert.', r.ok ? 'ok' : 'error'), ask = (what, values) => call(url + what, values).catch(e => ({ ok: false, message: e.message }));
        const bar = el('div', 'mt-bar'), body = el('div', null, el('p', 'sys-empty muted', 'Lade …'));
        const auto = check('Nach jeder Änderung von selbst sichern', !state.backup.off, async v => { const r = await ask('Automatic', { on: v }); if (!r.ok) { auto.input.checked = !v; tell(r); } else state.backup.off = !v; });
        auto.input.disabled = !may('configbackup.automatic');
        bar.append(auto, el('span', 'remote-spacer'), state.online && may('configbackup.create') && button('Jetzt sichern', 'small', async b => { b.disabled = true; b.textContent = 'Wird gesichert …'; tell(await ask('', {})); await load(); }));
        box.replaceChildren(bar, body);
        const r = await ask('s'); if (!r.rows) { body.replaceChildren(el('p', 'sys-empty muted', r.message ?? '')); return; }
        if (!r.rows.length) { body.replaceChildren(el('p', 'sys-empty muted', 'Noch keine Sicherung. Bastion sichert nach jeder Änderung.')); return; }
        const drop = x => ask('Delete', { backup: x.id }), at = x => x.changed || x.at;
        const g = grid({
            key: 'backups', empty: '', heads: [head('Geändert', 'date'), head('Änderung'), head('Benutzer'), head('Gesichert', 'date'), head('Gesichert von'), head('Version'), head('Größe', 'num'), head('', 'live-actions')],
            bulk: { one: 'Sicherung', many: 'Sicherungen', need: 'configbackup.delete', text: 'Die Sicherungen sind danach endgültig weg.', remove: drop, done: load, actions: [{ label: 'Vergleichen', need: 'configbackup.download', when: l => l.length === 2, run: l => compare(l[0].id, l[1].id) }] },
            row(x, picks) {
                const size = el('td', 'num', bytes(x.size)); size.dataset.value = x.size;
                const acts = [...(may('configbackup.download') ? [{ key: 'diff', icon: 'M8 4v16M16 4v16M4 8h8M12 16h8', label: 'Änderungen ansehen', run: () => compare(x.id) }, { key: 'file', icon: 'M12 4v11M7 10l5 5 5-5M5 20h14', label: 'Herunterladen', run: () => { location.href = `${url}File&backup=${x.id}`; } }] : []),
                    ...(flag('manage') && may('configbackup.restore') ? [{ key: 'restore', icon: 'M3.5 12a8.5 8.5 0 1 0 2.6-6.1M3.5 4v4.5H8', label: 'Zurückspielen', danger: true, run: () => restore(x) }] : []),
                    ...(may('configbackup.delete') ? [{ key: 'delete', icon: Trash, label: 'Löschen', danger: true, run: async () => { if (!await window.bastionConfirm(`${bastionSay('Sicherung löschen?')} ${stamp(at(x))}`, { danger: true, ok: 'Löschen' })) return; const a = await drop(x); if (a.ok) load(); else tell(a); } }] : [])];
                return wired(el('tr', null, picks.cell(x.id, stamp(at(x)), x), time(at(x)), cell(x.title, 'mt-cell'), cell(x.account), time(x.at), x.by ? raw('td', null, x.by) : el('td', 'muted', 'Bastion'), cell(x.version), size), stamp(at(x)), acts, may('configbackup.download') ? () => compare(x.id) : null);
            },
        });
        body.replaceChildren(el('p', 'muted fine sys-text', `${bastionSay('Die Dateien enthalten Kennwörter und private Schlüssel der Firewall. Bastion speichert sie verschlüsselt, heruntergeladen sind sie es nicht mehr.')} ${bastionSay('So viele Stände bleiben')}: ${r.keep}.`), g.box); g.set(r.rows); loose = g;
        window.dispatchEvent(new Event('resize'));
    }
    async function restore(x) {
        if (await window.bastionConfirm(`${bastionSay('Sicherung zurückspielen?')} ${stamp(x.changed || x.at)}. ${bastionSay('Die Firewall ersetzt alle Einstellungen durch diesen Stand und übernimmt sie, Verbindungen brechen dabei kurz ab. Den jetzigen Stand sichert Bastion vorher. Ist die Firewall danach nicht mehr erreichbar, nimmt sie es selbst zurück.')}`, { danger: true, ok: 'Zurückspielen' })) run('Restore', form({ backup: x.id }), 'Wird zurückgespielt …');
    }
    async function compare(id, other) { const r = await post('Compare', form({ backup: id, with: other })); if (r.ok) diff(r); else window.bastionToast(r.message, 'error'); }

    // ---- Gutscheine ----
    let provider = null;
    const span = s => { const d = s / 86400, h = s / 3600; return s <= 0 ? '—' : d >= 1 && Number.isInteger(d) ? `${d} ${bastionSay(d === 1 ? 'Tag' : 'Tage')}` : h >= 1 && Number.isInteger(h) ? `${h} ${bastionSay(h === 1 ? 'Stunde' : 'Stunden')}` : `${Math.round(s / 60)} ${bastionSay('Minuten')}`; };
    async function guests(box) {
        if (!state.providers.length) { box.replaceChildren(el('p', 'sys-empty muted', 'Für Gutscheine braucht die Firewall einen Server vom Typ „Voucher“. Den legst du dort unter „System“, „Zugang“, „Server“ an und wählst ihn hier beim Gäste-Portal unter „Anmeldung über“.')); return; }
        if (!state.providers.includes(provider)) provider = state.providers[0];
        const bar = el('div', 'mt-bar'), body = el('div', null, el('p', 'sys-empty muted', 'Lade …')), manage = flag('manage') && may('opnsense.manage.guests') && state.online;
        if (state.providers.length > 1) { const s = select(state.providers.map(p => [p, p]), provider); s.translate = false; s.addEventListener('change', () => { provider = s.value; guests(box); }); bar.append(s); }
        bar.append(el('span', 'remote-spacer'), manage && button('Gutscheine erstellen', 'small', vouchers)); box.replaceChildren(bar, body);
        if (!state.online) { body.replaceChildren(el('p', 'sys-empty muted', 'Gutscheine liest Bastion direkt von der Firewall. Dafür muss sie online sein.')); return; }
        let r; try { r = await call(`${base}?handler=Vouchers&provider=${encodeURIComponent(provider)}`); } catch (e) { r = { ok: false, message: e.message }; }
        if (!r.ok) { body.replaceChildren(el('p', 'sys-empty muted', r.message)); return; }
        const States = { unused: ['Unbenutzt', 'info'], valid: ['In Benutzung', 'ok'], expired: ['Abgelaufen', ''] }, drop = async v => { const a = await post('VoucherDrop', form({ provider, ...v })); window.bastionToast(a.message, a.ok ? 'ok' : 'error'); guests(box); };
        const g = grid({
            key: 'guests', empty: 'Noch keine Gutscheine.', heads: [head('Code'), head('Gruppe'), head('Zustand'), head('Gültig', 'num'), head('Seit', 'date'), head('Bis', 'date'), head('Einlösbar bis', 'date'), head('', 'live-actions')],
            row(v) {
                const used = v.state !== 'unused', valid = el('td', 'num', span(v.validity)); valid.dataset.value = v.validity;
                const acts = manage ? [...(v.state !== 'expired' ? [{ key: 'end', icon: Power, label: 'Sofort beenden', danger: true, run: async () => { if (await window.bastionConfirm(`${bastionSay('Gutschein sofort beenden?')} ${v.code}`, { danger: true, ok: 'Beenden' })) drop({ code: v.code }); } }] : []),
                    { key: 'old', icon: Trash, label: 'Abgelaufene dieser Gruppe löschen', danger: true, run: async () => { if (await window.bastionConfirm(`${bastionSay('Abgelaufene Gutscheine löschen? Gruppe:')} ${v.group}`, { danger: true, ok: 'Löschen' })) drop({ group: v.group, expired: true }); } },
                    { key: 'group', icon: Trash, label: 'Ganze Gruppe löschen', danger: true, run: async () => { if (await window.bastionConfirm(`${bastionSay('Alle Gutscheine dieser Gruppe löschen, auch die in Benutzung? Gruppe:')} ${v.group}`, { danger: true, ok: 'Löschen' })) drop({ group: v.group }); } }] : [];
                return wired(el('tr', null, raw('td', 'mono', v.code), cell(v.group), el('td', null, badge(...(States[v.state] ?? [v.state, '']))), valid, time(used && v.start), time(used && v.end), time(v.until)), v.code, acts);
            },
        });
        body.replaceChildren(g.box); g.set(r.vouchers); loose = g; window.dispatchEvent(new Event('resize'));
    }
    function vouchers() {
        const w = window.bastionDialog('Gutscheine erstellen'), count = input('10', { type: 'number' }), valid = select([['60', '1 Stunde'], ['180', '3 Stunden'], ['1440', '1 Tag'], ['4320', '3 Tage'], ['10080', '7 Tage'], ['43200', '30 Tage']], '1440'), until = select([['0', 'Unbegrenzt'], ['1', '1 Tag'], ['7', '7 Tage'], ['30', '30 Tage'], ['90', '90 Tage'], ['365', '1 Jahr']], '30'), group = input('', { max: 60, placeholder: 'z. B. Tagung' });
        count.min = 1; count.max = 500;
        w.content.append(field('Anzahl', count, 'Höchstens 500 auf einmal'), field('Gültig', valid, 'Ab der ersten Anmeldung'), field('Einlösbar', until, 'So lange kann sich jemand damit das erste Mal anmelden'), field('Gruppe', group, 'Zum Wiederfinden und gemeinsam Löschen'));
        w.ok.textContent = 'Erstellen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true; const r = await post('Vouchers', { Provider: provider, Group: group.value.trim(), Count: +count.value || 0, Minutes: +valid.value, Days: +until.value }); w.ok.disabled = false;
            window.bastionToast(r.message, r.ok ? 'ok' : 'error'); if (!r.ok) return;
            const label = valid.selectedOptions[0].textContent; w.d.close(); render(); codes(r.vouchers, label, 'Oben steht der Benutzername, darunter das Kennwort. Die Kennwörter zeigt die Firewall nur jetzt, danach nicht mehr.');
        });
    }

    // ---- Seite ----
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const Grids = { legacy, leases, sessions }, views = new Map();
    function render() {
        if (!state) return;
        const def = byKey.get(shown), listed = def || Grids[shown];
        $$('[data-opn-area]').forEach(b => b.setAttribute('aria-current', String(b.dataset.opnArea === shown)));
        $('[data-opn-title]').textContent = def?.label ?? Own[shown][0]; textEl.textContent = def?.hint ?? Own[shown]?.[1] ?? '';
        filter.hidden = !listed && !['guests', 'backups'].includes(shown); tools.replaceChildren();
        setState(`${bastionSay('Stand')} ${stamp(state.times?.[shown] ?? state.at)}`, state.online ? 'online' : '');
        if (listed) {
            if (def && !def.look && change(def)) { const b = button('Neu', 'small', () => edit(def)); b.prepend(icon(Plus), ' '); tools.append(b); }
            // Welche Spalten es gibt, hängt vom Inhalt ab.
            const sign = def ? state.areas[shown].columns.filter(c => rows(shown).some(r => r[c])).join() : ''; let v = views.get(shown);
            if (!v || v.sign !== sign) views.set(shown, v = Object.assign(def ? table(def) : Grids[shown](), { sign }));
            if (v.box.parentElement !== pane) pane.replaceChildren(v.box);
            v.set(rows(shown));
        } else ({ overview: () => pane.replaceChildren(overview()), traffic: () => flows(pane), backups: () => backups(pane), guests: () => guests(pane) })[shown]?.();
    }
    function pending() {
        const box = $('[data-opn-pending]'), p = state.pending, light = $('[data-opn-online]'), decide = keep => run('Decide', form({ keep }), keep ? 'Wird bestätigt …' : 'Wird zurückgenommen …');
        light.className = 'status ' + (state.online ? 'online' : 'offline'); light.textContent = state.online ? 'Online' : 'Offline';
        if (!p) { box.replaceChildren(); return; }
        if (p.state === 'undone' || p.state === 'broken') { box.replaceChildren(el('div', 'notice error-box', el('strong', null, p.message), ' ', el('span', null, p.what), ' ', flag('manage') && button('Verstanden', 'secondary small', async () => { await post('Dismiss', form({})); load(); }))); return; }
        const left = el('strong'), tick = () => { const s = Math.max(0, Math.round((new Date(p.untilUtc) - Date.now()) / 1000)); left.textContent = `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; };
        if (p.state === 'waiting') {
            tick();
            box.replaceChildren(el('div', 'notice warn-box', el('strong', null, 'Geht noch alles? Dann bestätige die Änderung.'), ' ', el('span', null, p.what), el('br'), el('span', null, 'Ohne Bestätigung nimmt die Firewall sie zurück in'), ' ', left, ' ', flag('manage') && el('span', 'mt-decide', button('Behalten', 'small', () => decide(true)), button('Zurücknehmen', 'secondary small', () => decide(false)))));
            clearInterval(pending.clock); pending.clock = setInterval(() => { if (left.isConnected) tick(); else clearInterval(pending.clock); }, 1000);
        } else box.replaceChildren(el('div', 'notice info', el('strong', null, 'Die Firewall übernimmt gerade eine Änderung.'), ' ', el('span', null, p.what), el('br'), el('span', null, 'Ist sie danach nicht mehr erreichbar, nimmt sie alles von selbst zurück.')));
    }
    function count() {
        const there = { legacy: rows('legacy').length, leases: rows('leases').length || state.areas['dnsmasq-hosts'] || state.areas['kea-subnets'], guests: state.areas.zones, sessions: state.areas.zones };
        for (const b of $$('[data-opn-area]')) {
            const key = b.dataset.opnArea, n = key === 'backups' ? state.backup?.count : byKey.has(key) || Grids[key] ? rows(key).length : 0;
            if (byKey.has(key)) b.hidden = !state.areas[key]; else if (key in there) b.hidden = !there[key];
            const c = b.querySelector('.sys-count'); if (c) c.textContent = n ? n.toLocaleString(bastionLang.numbers) : '';
        }
        for (const g of $$('[data-opn-group]')) g.hidden = !g.querySelector('[data-opn-area]:not([hidden])');
        const pick = $('[data-opn-pick]');
        pick.replaceChildren(...$$('[data-opn-group]:not([hidden])').map(g => { const o = document.createElement('optgroup'); o.label = g.dataset.opnGroup; o.append(...[...g.querySelectorAll('[data-opn-area]:not([hidden])')].map(b => new Option(b.querySelector('span').textContent, b.dataset.opnArea))); return o; }));
        pick.value = shown;
    }
    async function load(quiet) {
        const own = quiet === true;
        let r; try { r = await fetch(`${base}?handler=State`, { cache: 'no-store' }); } catch { if (!own) setState('Bastion ist nicht erreichbar.', 'offline'); return false; }
        // Beim ersten Mal liest die Firewall noch.
        if (r.status === 404) return;
        if (!r.ok || r.redirected) { if (!own) setState(`Fehler ${r.status}`, 'offline'); return false; }
        const next = await r.json();
        if (bastionFresh.same(root, next) && own) return;
        state = next;
        root.hidden = false; $('[data-opn-empty]')?.remove(); $('[data-opn-version]').textContent = state.version ?? '';
        refresh.disabled = !state.online;
        const gone = byKey.has(shown) && !state.areas[shown]; if (gone) shown = 'overview';
        count(); pending(); render();
        if (state.problem) setState(state.problem, 'offline');
    }
    async function reread() {
        refresh.disabled = true; setState('Wird live abgefragt …', 'maint');
        const r = await post('Read', form({ area: byKey.has(shown) ? shown : shown === 'legacy' || shown === 'leases' ? shown : shown === 'guests' || shown === 'sessions' ? 'guests' : '' }));
        if (!r.ok) window.bastionToast(r.message, 'error');
        await load();
    }
    function go(area) { shown = area; filter.value = ''; history.replaceState(null, '', '#' + area); render(); $('[data-opn-pick]').value = area; window.dispatchEvent(new Event('resize')); }
    const known = key => byKey.has(key) ? !!state?.areas[key] : !!Own[key] && !!$(`[data-opn-area="${key}"]`);
    $$('[data-opn-area]').forEach(b => b.addEventListener('click', () => go(b.dataset.opnArea)));
    $('[data-opn-pick]').addEventListener('change', e => go(e.target.value));
    filter.addEventListener('input', () => (views.get(shown) ?? loose)?.draw());
    refresh.addEventListener('click', reread);
    if (flag('manage')) $('[data-opn-head]').append(check('Änderungen erst nach meiner Bestätigung behalten', asking(), on => localStorage.setItem(Confirm, on ? '1' : '0'), 'Ohne deine Bestätigung nimmt die Firewall sie zurück.'));
    // Nur eigene Bereiche: Own['constructor'] gäbe es sonst auch.
    const fromHash = () => [...byKey.keys(), ...Object.keys(Own)].find(k => k === location.hash.slice(1));
    shown = fromHash() ?? shown;
    window.addEventListener('hashchange', () => { const a = fromHash(); if (a && a !== shown && known(a)) go(a); });
    load();
    bastionFresh.every(() => load(true), { seconds: () => !state || state.pending ? 5 : 15 });
})();
