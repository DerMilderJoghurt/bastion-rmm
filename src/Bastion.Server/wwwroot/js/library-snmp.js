// SNMP-Vorlagen (ab 0.111.0): Liste in der Bibliothek und die Seite einer Vorlage mit Stammdaten und Werten.
// Namen, Beschreibungen und Texte aus MIBs kommen über raw() und werden nicht übersetzt.
(() => {
    'use strict';
    const { el, icon, button, iconButton, field, check, input, select } = window.bastionDom, K = window.bastionScripts, { Icons, raw, badge, when, get, post, act, withIcon, Dash } = K;
    const may = right => window.bastionMay('library.' + right), edit = may('snmp');
    const Wave = 'M12 5v6M5 19v-3h14v3M12 11v5M9 2h6v3H9zM3 19h4v3H3zM17 19h4v3h-4z', Up = 'M6 15l6-6 6 6', Below = 'M6 9l6 6 6-6';
    const Types = ['Integer', 'Integer32', 'UInteger32', 'OctetString', 'ObjectIdentifier', 'BitString', 'IpAddress', 'Counter32', 'Counter64', 'Gauge32', 'TimeTicks', 'Opaque', 'NsapAddress'];
    const Tests = [['equal', 'Wert vergleichen'], ['high', 'Hoher Wert ist schlecht'], ['low', 'Niedriger Wert ist schlecht']], States = [['', 'Nur Text'], ['ok', 'OK'], ['warning', 'Warnung'], ['critical', 'Kritisch']], Colors = { ok: 'ok', warning: 'warn', critical: 'bad' };
    const stateBadge = s => badge(Colors[s] ?? 'outline', { ok: 'OK', warning: 'Warnung', critical: 'Kritisch' }[s] ?? 'Unbekannt');
    const hinted = (label, i, hint, cls) => { const f = field(label, i, hint); if (cls) f.classList.add(cls); return f; };

    /** Eingabe mit Vorschlägen. ask(text) liefert [[wert, text]], take(wert) läuft, sobald einer gewählt ist. */
    let lists = 0;
    function suggest(i, ask, take) {
        const list = el('datalist'); let wait = 0, last = '';
        list.id = 'sn-list-' + ++lists; i.setAttribute('list', list.id); list.translate = false;
        const fill = async () => { const q = i.value.trim(); if (q === last) return; last = q; const found = await ask(q); if (q !== i.value.trim()) return; list.replaceChildren(...found.map(([v, t]) => { const o = el('option', null, t === v ? '' : t); o.value = v; return o; })); };
        i.addEventListener('input', () => { clearTimeout(wait); if (take?.(i.value.trim())) return; wait = setTimeout(fill, 220); });
        i.addEventListener('focus', fill);
        return el('span', 'sn-suggest', i, list);
    }
    /** Kurze Angaben hintereinander, Eingabe mit Enter. */
    function tokens(values, placeholder, label, clean = t => t) {
        let list = [...values];
        const i = input('', { placeholder, max: 400 }), box = el('div', 'sn-tokens');
        i.setAttribute('aria-label', label); i.dataset.noDirty = '';
        const add = () => { const more = i.value.split(/[,;\s]+/).map(t => clean(t.trim())).filter(t => t && !list.includes(t)); if (i.value) i.value = ''; if (more.length) { list.push(...more); draw(); box.dispatchEvent(new Event('change', { bubbles: true })); } };
        const draw = () => box.replaceChildren(...list.map((t, n) => el('span', 'sn-token', raw('span', 'mono', t), iconButton(Icons.close, 'Entfernen', () => { list.splice(n, 1); draw(); box.dispatchEvent(new Event('change', { bubbles: true })); i.focus(); }, 'small'))), i);
        i.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ',' || e.key === ';') { e.preventDefault(); add(); i.focus(); } else if (e.key === 'Backspace' && !i.value && list.length) { list.pop(); draw(); box.dispatchEvent(new Event('change', { bubbles: true })); i.focus(); } });
        i.addEventListener('blur', add);
        box.addEventListener('click', e => { if (e.target === box) i.focus(); });
        draw();
        return { box, input: i, read: () => { add(); return [...list]; }, set(v) { list = [...v]; draw(); }, get size() { return list.length; } };
    }

    // ---------- Liste ----------
    const L = window.bastionLibrary;
    if (L?.root.dataset.lb === 'snmp') {
        const { filters, search, table, cell, mark, title, still, every, menu, dots, item, fill, pairs, has } = L, { finds } = window.bastionDom;
        const reload = () => t.reload(), view = r => { location.href = `/library/snmp/${r.id}`; };
        const bulk = bastionBulk(L.$('table.pm-table'), { need: 'library.snmp', one: 'Vorlage', many: 'Vorlagen', text: 'Vorlagen, die ein Check noch benutzt, lassen sich nicht löschen.', remove: r => post('SnmpDelete', { ids: r.id }), done: reload });
        const items = r => [item('open', edit ? Icons.pen : Icons.eye, edit ? 'Bearbeiten' : 'Ansehen') + item('tab', Icons.open, 'In neuem Tab öffnen') + (edit ? item('copy', Icons.copy, 'Duplizieren') : '') + (window.bastionMay('checks.edit.packages') ? item('package', Icons.plus, 'Als Check-Paket') : '') + window.bastionShare.item(), edit && item('delete', Icons.bin, 'Löschen', '', 'danger')];
        const pick = r => what => ({ open: () => view(r), tab: () => open(`/library/snmp/${r.id}`, '_blank', 'noopener'), copy: async () => { if ((await act('SnmpCopy', { id: r.id })).ok) reload(); }, package: () => toPackage(r), community: () => window.bastionShare('snmp', r.id, r.name), delete: () => drop(r, reload) })[what]();
        const t = table('library-snmp', {
            none: 'Noch keine SNMP-Vorlage. Leg eine an und trag die OIDs ein, die dich interessieren.', bulk: () => bulk, sorts: { value: (r, key) => key === 'used' ? r.used.length : r[key], kinds: { updated: 'date' } },
            match: r => has(filters.category.value, r.category) && has(filters.maker.value, r.maker) && (!search.value.trim() || finds(`${r.name}\n${r.description}\n${r.maker}\n${r.category}\n${r.deviceClass}\n${r.words}`, search.value)),
            after(rows) { const n = L.root.querySelector('[data-lb-n="snmp"]'); if (n && rows.length) n.textContent = rows.length; },
            load: still('snmp', async () => { const r = await get('Snmp'); if (!r) return null; for (const k of ['category', 'maker']) fill(k, pairs(r.templates.map(x => [x[k], x[k]]))); return r.templates; }),
            row(r) {
                const used = r.used.length ? el('span', null, r.used.length === 1 ? '1 Check' : `${r.used.length} Checks`) : null; if (used) used.dataset.tip = r.used.slice(0, 12).join('\n');
                const text = v => cell(v && raw('span', null, v)), name = title(Wave, r.name, r.description, () => view(r)), link = el('a', 'link-button'), old = name.querySelector('.link-button');
                link.href = `/library/snmp/${r.id}`; link.textContent = r.name; link.translate = false; old.replaceWith(link);
                const tr = el('tr', null, bulk.cell(r.id, r.name, r), name, text(r.category), text(r.maker), text(r.deviceClass), cell(badge('outline', 'v' + r.version)), mark(cell(String(r.values)), undefined, r.values), mark(cell(used), undefined, r.used.length), mark(cell(el('span', 'nowrap', when(r.updated)), raw('small', 'muted block', r.by)), undefined, r.updated),
                    el('td', 'asg-actions', iconButton(edit ? Icons.pen : Icons.eye, edit ? 'Bearbeiten' : 'Ansehen', () => view(r)), dots(r.name, () => items(r), pick(r))));
                tr.sortItem = r; tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (e.target.closest('a, button, input, label')) return; if (e.ctrlKey || e.metaKey) open(link.href, '_blank', 'noopener'); else view(r); });
                tr.addEventListener('auxclick', e => { if (e.button === 1 && !e.target.closest('a, button, input, label')) open(link.href, '_blank', 'noopener'); });
                menu(tr, r.name, () => items(r), pick(r));
                return tr;
            },
        });
        L.actions.snmp = () => {
            const f = K.dialog('Neue SNMP-Vorlage', 'lb-m'), name = input('', { max: 100, placeholder: 'z. B. USV im Serverraum' }), rest = ['category', 'maker', 'deviceClass'].map(k => [k, input('', { max: 100 })]);
            const known = k => pairs(t.rows.map(r => [r[k], r[k]])), boxes = Object.fromEntries(rest.map(([k, i]) => [k, suggest(i, async () => known(k))]));
            f.content.append(field('Name', name), el('div', 'lb-2', field('Kategorie', boxes.category), field('Hersteller', boxes.maker)), field('Geräteklasse', boxes.deviceClass, 'Zum Beispiel USV, Switch oder Klimagerät.'));
            f.ok.textContent = 'Anlegen'; name.focus();
            f.ok.onclick = () => f.busy(async () => { const r = await post('Snmp', { name: name.value, ...Object.fromEntries(rest.map(([k, i]) => [k, i.value])) }, true); if (!r.ok) { f.say(r.message); return; } location.href = `/library/snmp/${r.extra.id}`; });
        };
        reload(); every(reload);
        return;
    }
    async function toPackage(r) { const a = await act('SnmpPackage', { id: r.id }); if (a.ok) location.href = `/check-packages/${a.extra.id}`; }
    async function drop(r, done) { if (await bastionConfirm('Die Werte und der Zugang darin verschwinden mit.', { title: `SNMP-Vorlage „${r.name}“ löschen?`, ok: 'Löschen', danger: true }) && (await act('SnmpDelete', { ids: r.id })).ok) done(); }

    // ---------- Seite einer Vorlage ----------
    const root = document.querySelector('[data-snmp]');
    if (!root) return;
    const id = root.dataset.snmp, at = k => document.querySelectorAll(`[data-sn="${k}"]`);
    let t = null, items = [], others = [];
    const find = async q => (await get('SnmpNames', { q }))?.nodes ?? [];

    async function load() {
        const r = await get('SnmpTemplate', { id });
        if (!r) return;
        t = r; items = r.items;
        for (const n of at('name')) n.textContent = r.name;
        const used = at('used')[0];
        used.textContent = r.used.length ? r.used.length === 1 ? 'Wird von einem Check benutzt.' : `Wird von ${r.used.length} Checks benutzt.` : 'Wird noch von keinem Check benutzt.'; used.dataset.tip = r.used.slice(0, 12).join('\n');
        const more = iconButton(Icons.dots, 'Weitere Aktionen', () => {
            const b = more.getBoundingClientRect(), item = window.bastionMenu.item;
            window.bastionMenu(b.left, b.bottom, t.name, [item('copy', Icons.copy, 'Duplizieren'), item('delete', Icons.bin, 'Löschen', '', 'danger')], async what => {
                if (what === 'delete') return drop(t, () => { location.href = '/library?tab=snmp'; });
                const a = await act('SnmpCopy', { id }); if (a.ok) location.href = `/library/snmp/${a.extra.id}`;
            });
        });
        at('actions')[0].replaceChildren(...[window.bastionMay('devices.view.snmp') && withIcon(Icons.run, 'Ausprobieren', 'secondary', tryOut), window.bastionMay('checks.edit.packages') && withIcon(Icons.plus, 'Als Check-Paket', 'secondary', () => toPackage(t)), edit && more].filter(Boolean));
        base(); draw();
    }

    // ---- Stammdaten ----
    let draft = null, dirty = () => false;
    function base() {
        const card = at('base')[0], o = (value, more) => { const i = input(value, more); i.disabled = !edit; return i; }, pick = (options, value) => { const s = select(options, value); s.disabled = !edit; return s; };
        const known = k => [...new Set(others.map(x => x[k]).filter(Boolean))].sort().map(v => [v, v]);
        const plain = { name: o(t.name, { max: 100 }), category: o(t.category, { max: 100 }), maker: o(t.maker, { max: 100 }), deviceClass: o(t.deviceClass, { max: 100 }), description: o(t.description, { lines: 2, max: 2000 }),
            version: pick([['2c', 'v2c'], ['1', 'v1'], ['3', 'v3']], t.version), port: o(t.port, { type: 'number' }), timeout: o(t.timeout, { type: 'number' }), retries: o(t.retries, { type: 'number' }), user: o(t.user, { max: 64 }),
            level: pick([['authPriv', 'Anmeldung und Verschlüsselung'], ['authNoPriv', 'Nur Anmeldung'], ['noAuthNoPriv', 'Ohne Kennwort']], t.level), auth: pick(['SHA-256', 'SHA-512', 'SHA-1', 'MD5'].map(v => [v, v]), t.auth), privacy: pick(['AES-128', 'AES-192', 'AES-256', 'DES'].map(v => [v, v]), t.privacy) };
        const Ranges = { port: [1, 65535], timeout: [100, 60000], retries: [0, 10] };
        for (const [k, [min, max]] of Object.entries(Ranges)) Object.assign(plain[k], { min, max, step: k === 'timeout' ? 100 : 1 });
        // Kennwörter kommen nie vom Server zurück und nie in den Entwurf: null = so lassen, leer = entfernen.
        const secrets = {}, secret = (key, has) => {
            const i = o('', { type: 'password', max: 200, placeholder: has ? bastionSay('Gespeichert, leer lassen zum Behalten') : '' }), eye = iconButton(Icons.eye, 'Anzeigen', () => { i.type = i.type === 'password' ? 'text' : 'password'; eye.setAttribute('aria-pressed', i.type === 'text'); });
            let gone = false; i.autocomplete = 'new-password'; i.dataset.noDraft = '';
            const box = el('span', 'secret-field', i, eye); i.addEventListener('input', () => { gone = false; });
            if (has && edit) { const x = iconButton(Icons.close, 'Gespeichertes entfernen', () => { gone = true; i.value = ''; i.placeholder = ''; x.remove(); i.dispatchEvent(new Event('change', { bubbles: true })); }); box.append(x); }
            secrets[key] = () => i.value ? i.value : gone ? '' : null;
            return box;
        };
        const community = secret('community', t.hasCommunity), authPassword = secret('authPassword', t.hasAuthPassword), privacyPassword = secret('privacyPassword', t.hasPrivacyPassword);
        const v2 = hinted('Community', community), v3 = el('div', 'sn-v3', field('Security-Name', plain.user), field('Sicherheits-Level', plain.level)), auth = [field('Auth-Protokoll', plain.auth), field('Auth-Kennwort', authPassword)], priv = [field('Priv-Protokoll', plain.privacy), field('Priv-Kennwort', privacyPassword)];
        v3.append(...auth, ...priv);
        const show = () => { const three = plain.version.value === '3'; v2.hidden = three; v3.hidden = !three; for (const f of auth) f.hidden = plain.level.value === 'noAuthNoPriv'; for (const f of priv) f.hidden = plain.level.value !== 'authPriv'; };
        const read = () => Object.fromEntries(Object.entries(plain).map(([k, i]) => [k, i.value.trim()])), before = read(), error = el('p', 'av-error lb-error'); error.hidden = true; error.setAttribute('role', 'alert');
        const save = withIcon(Icons.ok, 'Speichern', '', async () => {
            const wrong = Object.keys(Ranges).find(k => !plain[k].checkValidity() || plain[k].value === ''); if (wrong) { plain[wrong].reportValidity(); if (plain[wrong].value !== '') return; }
            save.disabled = true;
            const values = read(), r = await post('Snmp', { ...values, id, port: Number(values.port) || 0, timeout: Number(values.timeout) || 0, retries: values.retries === '' ? 2 : Number(values.retries), ...Object.fromEntries(Object.entries(secrets).map(([k, f]) => [k, f()])) }, true);
            save.disabled = false; error.hidden = r.ok; error.textContent = r.ok ? '' : bastionSay(r.message);
            if (r.ok) { bastionToast(r.message, 'ok'); draft?.saved(values); await load(); }
        });
        const form = el('div', 'sn-form', el('div', 'lb-3', hinted('Name', plain.name), field('Kategorie', suggest(plain.category, async () => known('category'))), field('Hersteller', suggest(plain.maker, async () => known('maker')))),
            el('div', 'lb-3 sn-about', field('Geräteklasse', suggest(plain.deviceClass, async () => known('deviceClass'))), field('Beschreibung', plain.description)),
            el('div', 'sn-access', hinted('SNMP-Version', plain.version), (v2.classList.add('sn-community'), v2), field('Port', plain.port), field('Timeout erster Versuch (ms)', plain.timeout), field('Wiederholungen', plain.retries)), v3,
            el('p', 'muted fine', 'Jede Wiederholung wartet länger: Timeout mal Nummer des Versuchs. Hat ein Netzwerkgerät einen eigenen Zugang für SNMP, gilt dort dieser.'), error);
        if (edit) form.append(el('div', 'sn-foot', save));
        card.replaceChildren(el('div', 'card-head', el('h2', null, 'Stammdaten')), form);
        dirty = () => edit && form.isConnected && (JSON.stringify(read()) !== JSON.stringify(before) || Object.values(secrets).some(f => f() !== null));
        const changed = () => { show(); draft?.changed(); }; form.addEventListener('input', changed); form.addEventListener('change', changed);
        show(); state = { read, before, apply(d) { for (const [k, i] of Object.entries(plain)) if (k in d) { if (i.bastionSet) i.bastionSet(d[k]); else i.value = d[k]; } show(); } };
        if (!draft && edit) { draft = window.bastionDraft({ key: `library-snmp:${id}`, base: before, isDirty: () => dirty(), read: () => state.read(), apply: d => state.apply(d), before: form }); draft.offer(); }
    }
    let state = null;

    // ---- Werte ----
    const groupOf = i => i.group ? 'g' + i.group.toLowerCase() : 'i' + i.id;
    const blocks = () => { const all = new Map(); for (const x of items) { const k = groupOf(x.item); if (!all.has(k)) all.set(k, []); all.get(k).push(x); } return [...all.values()]; };
    async function store(next, done) {
        const r = await post('SnmpItems', { id, stamp: t.stamp, items: next }, true);
        if (r.ok) { t.stamp = r.extra.stamp; items = r.extra.items; draw(); done?.(); }
        return r;
    }
    const raws = () => items.map(x => x.item);
    async function quick(next) { const r = await store(next); if (!r.ok) bastionToast(r.message, 'error', 9000); }
    const range = (i, unit) => {
        const u = unit ? ' ' + unit : '';
        if (i.test === 'equal') return [i.ok && `OK: ${i.ok}`, i.warn && `Warnung: ${i.warn}`].filter(Boolean).join(' · ');
        return i.ok ? [`OK ${bastionSay(i.test === 'high' ? 'bis' : 'ab')} ${i.ok}${u}`, i.warn && `${bastionSay('Warnung')} ${bastionSay(i.test === 'high' ? 'bis' : 'ab')} ${i.warn}${u}`].filter(Boolean).join(' · ') : '';
    };
    function draw() {
        const card = at('items')[0], body = el('tbody'), all = blocks();
        const head = el('div', 'card-head', el('h2', null, 'OIDs'), el('span', 'count-badge', items.length), el('span', 'remote-spacer'));
        if (edit) head.append(withIcon(Icons.down, 'Aus MIB hinzufügen', 'secondary small', fromMib), withIcon(Icons.plus, 'OID hinzufügen', 'small', () => itemDialog(null)));
        const row = (x, b, n) => {
            const i = x.item, many = b.length > 1, name = raw(edit ? 'button' : 'strong', edit ? 'link-button' : null, i.name); if (edit) { name.type = 'button'; name.addEventListener('click', () => itemDialog(i)); }
            const marks = [i.label && badge('outline', 'Zeilen beschriftet'), i.columns.length > 0 && badge('outline', `Spalten: ${i.columns.length}`), i.noValue.length > 0 && badge('outline', `Kein-Wert-Marker: ${i.noValue.length}`), i.regex && badge('outline', 'Regex'), i.unit && raw('span', 'badge outline', i.unit)].filter(Boolean);
            const calculated = i.kind === 'calculated', number = calculated ? raw('code', 'mono', '∑ ' + i.formula) : raw('code', 'mono', i.oid || i.start + (i.end ? ` … ${i.end}` : '')), limits = range(i, i.unit), rated = i.ok || i.warn;
            const move = (step) => { const order = all.map(g => g.map(y => y.item)), at = all.indexOf(b); if (many) { const k = order[at].indexOf(i), to = k + step; if (to < 0 || to >= order[at].length) return; [order[at][k], order[at][to]] = [order[at][to], order[at][k]]; } else { const to = at + step; if (to < 0 || to >= order.length) return; [order[at], order[to]] = [order[to], order[at]]; } quick(order.flat()); };
            const tr = el('tr', many ? 'sn-alt' : null, el('td', 'host', el('div', 'sn-name', many && el('span', 'sn-nr', n + 1), el('div', null, name, i.description && raw('small', 'muted block', i.description), marks.length > 0 && el('div', 'sn-marks', ...marks)))),
                el('td', 'sn-oid', number, x.symbol && raw('small', 'muted block', x.symbol), !calculated && !i.oid && el('small', 'muted block', 'Alle Zeilen darunter')), el('td', null, badge(calculated ? 'info' : 'outline', calculated ? 'Berechnet' : 'Standard')),
                el('td', null, rated ? el('span', null, Tests.find(([k]) => k === i.test)?.[1]) : el('span', 'muted', i.map.some(m => m.status) ? 'Nach Zuordnung' : 'Nur anzeigen'), limits && raw('small', 'muted block', limits)), el('td', 'num', i.map.length || el('span', 'muted', Dash)), el('td', 'asg-actions'));
            if (edit) tr.lastChild.append(iconButton(Up, 'Nach oben', () => move(-1), 'small'), iconButton(Below, 'Nach unten', () => move(1), 'small'), iconButton(Icons.pen, 'Bearbeiten', () => itemDialog(i), 'small'), iconButton(Icons.bin, 'Löschen', () => remove([i]), 'small danger'));
            if (edit) { tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) itemDialog(i); }); }
            tr.addEventListener('contextmenu', e => { if (!edit || e.shiftKey) return; e.preventDefault(); const item = window.bastionMenu.item; window.bastionMenu(e.clientX, e.clientY, i.name, [item('edit', Icons.pen, 'Bearbeiten') + item('copy', Icons.copy, 'Duplizieren') + item('alt', Icons.plus, 'Alternative hinzufügen'), item('delete', Icons.bin, 'Löschen', '', 'danger')], what => ({ edit: () => itemDialog(i), copy: () => itemDialog({ ...i, id: undefined }), alt: () => alternative(i), delete: () => remove([i]) })[what]()); });
            return tr;
        };
        for (const b of all) {
            if (b.length > 1) { const td = el('td', null, el('div', 'sn-group', raw('strong', null, b[0].item.group), el('span', 'muted fine', `Alternativen: ${b.length}. Eine Ergebniszeile, die erste OID mit einem Wert wird bewertet.`), el('span', 'remote-spacer'), edit && iconButton(Up, 'Gruppe nach oben', () => shift(b, -1), 'small'), edit && iconButton(Below, 'Gruppe nach unten', () => shift(b, 1), 'small'), edit && iconButton(Icons.plus, 'Alternative hinzufügen', () => alternative(b[0].item), 'small'))); td.colSpan = 6; body.append(el('tr', 'sn-group-row', td)); }
            body.append(...b.map((x, n) => row(x, b, n)));
        }
        function shift(b, step) { const order = [...all], k = order.indexOf(b), to = k + step; if (to < 0 || to >= order.length) return; [order[k], order[to]] = [order[to], order[k]]; quick(order.flat().map(x => x.item)); }
        if (!items.length) { const td = el('td', 'empty-row', 'Noch kein Wert. Trag eine OID ein oder übernimm Werte aus einer MIB.'); td.colSpan = 6; body.append(el('tr', null, td)); }
        const table = el('table', 'devices sn-items', el('thead', null, el('tr', null, el('th', null, 'Bezeichnung'), el('th', null, 'OID'), el('th', null, 'Typ'), el('th', null, 'Auswertung'), el('th', 'num', 'Zuordnungen'), el('th'))), body);
        card.replaceChildren(head, el('div', 'table-scroll', table));
    }
    async function remove(gone) { if (await bastionConfirm('Checks mit dieser Vorlage lesen ihn dann nicht mehr. Der bisherige Verlauf bleibt.', { title: `„${gone[0].name}“ löschen?`, ok: 'Löschen', danger: true })) quick(raws().filter(i => !gone.includes(i))); }
    /** Alternative zu einem Wert: Beide bekommen dieselbe Gruppe. */
    const alternative = i => itemDialog({ group: i.group || i.name, test: i.test, ok: i.ok, warn: i.warn, unit: i.unit, map: i.map }, i.group ? null : i);

    // ---- Ein Wert ----
    const Empty = { name: '', kind: 'standard', description: '', returns: '', group: '', oid: '', start: '', end: '', formula: '', depends: [], columns: [], test: 'equal', ok: '', warn: '', regex: '', label: '', noValue: [], unit: '', map: [] };
    /** partner = dieser Eintrag kommt mit in die Gruppe. */
    function itemDialog(had, partner) {
        const i = { ...Empty, ...had }, fresh = !i.id, f = K.dialog(fresh ? 'OID hinzufügen' : 'OID bearbeiten', 'lb-m sn-dialog'), clean = v => v.replace(/^\.+|\.+$/g, '');
        const o = (v, more) => input(v, more), name = o(i.name, { max: 100 }), kind = select([['standard', 'Standard'], ['calculated', 'Berechnet']], i.kind), about = o(i.description, { max: 500 }), returns = select([['', 'Wie vom Gerät genannt'], ...Types.map(v => [v, v])], i.returns), group = o(i.group, { max: 100 }), unit = o(i.unit, { max: 20, placeholder: 'z. B. °C' });
        let nodes = [];
        const names = async q => { nodes = q.length > 1 ? await find(q) : []; return nodes.map(n => [n.oid, `${n.name}${n.about ? ' · ' + n.about.slice(0, 80) : ''}`]); };
        const byOid = v => nodes.find(n => n.oid === v || n.name === v);
        const take = (own, walk) => v => {
            const n = byOid(v); if (!n) return false;
            own.value = walk ? n.oid.replace(/\.0$/, '') : n.oid; if (!name.value) name.value = n.name; if (n.returns && !returns.value) { returns.value = n.returns; returns.bastionSet?.(n.returns); } if (n.unit && !unit.value) unit.value = n.unit.slice(0, 20);
            // Eine Spalte hat je Zeile einen Wert, sie gehört in den Range-Start.
            if (n.column && own === oid) { oid.value = ''; start.value = n.oid; if (n.label && !label.value) label.value = n.label; bastionToast('Das ist die Spalte einer Tabelle. Sie steht jetzt unter „Range-Start“.', 'ok'); }
            if (n.map?.length && !maps.size) maps.set(n.map.map(m => ({ ...m, status: '' })));
            show(); return true;
        };
        const oid = o(i.oid, { mono: true, placeholder: '1.3.6.1.2.1.1.3.0' }), start = o(i.start, { mono: true, placeholder: '1.3.6.1.2.1.2.2.1.8' }), end = o(i.end, { mono: true }), label = o(i.label, { mono: true, placeholder: '1.3.6.1.2.1.2.2.1.2' });
        const formula = o(i.formula, { mono: true, placeholder: '{0}/{1}*100' }), depends = tokens(i.depends, 'OID, dann Enter', 'Abhängigkeits-OIDs', clean), columns = tokens(i.columns, 'OID der Spalte, dann Enter', 'Tabellen-Spalten', clean), noValue = tokens(i.noValue, 'z. B. -5 oder <-200, dann Enter', 'Kein-Wert-Marker');
        const test = select(Tests, i.test), ok = o(i.ok, { max: 200 }), warn = o(i.warn, { max: 200 }), regex = o(i.regex, { mono: true, max: 200, placeholder: '(\\d+)' }), maps = mapping(i.map);
        for (const x of [oid, start, end, label]) x.addEventListener('blur', () => { x.value = clean(x.value.trim()); });
        const F = {
            oid: field('OID', suggest(oid, names, take(oid)), 'Nummer oder Name aus einer MIB. Ein einzelner Wert endet auf .0.'), start: field('Range-Start (Walk)', suggest(start, names, take(start, true)), 'Liest alles unter dieser Nummer, je Zeile ein Wert. Die OID darf dann leer bleiben.'), end: field('Range-Ende', end, 'Leer heißt: alles unter dem Range-Start.'),
            formula: field('Formel', formula, '{0} ist die erste OID darunter, {1} die zweite. Möglich sind + - * / %, Vergleiche, AND, OR, NOT, IIF(Bedingung, dann, sonst), MIN, MAX, ABS und ROUND.'), depends: hintBox('Abhängigkeits-OIDs', depends.box, 'Einzelne Werte in der Reihenfolge {0}, {1} …'), columns: hintBox('Tabellen-Spalten', columns.box, 'Rechnet je Zeile der Tabelle. Dann entfallen die Abhängigkeits-OIDs.'),
            label: field('Beschriftungs-Spalte', suggest(label, names, take(label, true)), 'Spalte, in der steht, wie die Zeilen heißen, zum Beispiel ifDescr.'), ok: field('Ok-Wert(e)', ok), warn: field('Warn-Wert(e)', warn),
        };
        function hintBox(text, box, hint) { return el('div', 'field', el('span', null, text), box, el('small', 'muted', hint)); }
        const hint = el('p', 'muted fine sn-hint'), standard = el('div', 'lb-side', F.oid, el('div', 'lb-2', F.start, F.end)), calculated = el('div', 'lb-side', F.formula, F.columns, F.depends);
        function show() {
            const calc = kind.value === 'calculated', walk = calc ? columns.size > 0 : !!start.value.trim(), how = test.value;
            standard.hidden = calc; calculated.hidden = !calc; F.depends.hidden = columns.size > 0; F.end.hidden = !start.value.trim() && !end.value.trim(); F.label.hidden = !walk && !label.value;
            hint.textContent = how === 'equal' ? 'Mehrere Werte mit Komma trennen, auch 10..20, <5 oder >=3. Passt keiner, ist der Wert kritisch. Ohne Angaben zeigt Bastion den Wert nur an.' : how === 'high' ? 'Bis zum Ok-Wert ist alles in Ordnung, bis zum Warn-Wert gibt es eine Warnung, darüber ist es kritisch.' : 'Ab dem Ok-Wert ist alles in Ordnung, ab dem Warn-Wert gibt es eine Warnung, darunter ist es kritisch.';
            ok.placeholder = how === 'equal' ? 'z. B. 2, 3' : how === 'high' ? 'z. B. 70' : 'z. B. 20'; warn.placeholder = how === 'equal' ? 'z. B. 4' : how === 'high' ? 'z. B. 90' : 'z. B. 10';
        }
        f.content.append(el('div', 'lb-2', field('Dienstname', name), field('Typ', kind)), field('Beschreibung', about), el('div', 'lb-2', field('Rückgabewerte', returns), field('Alternativ-Gruppe', suggest(group, async () => [...new Set(items.map(x => x.item.group).filter(Boolean))].map(v => [v, v])), 'Gleicher Name heißt: eine Ergebniszeile, die erste OID mit einem Wert zählt.')),
            standard, calculated, F.label, el('div', 'lb-3', field('Auswertung', test), F.ok, F.warn), hint,
            el('div', 'lb-2', field('Einheit', unit), field('Regex-Extraktion', regex, 'Holt eine Zahl oder ein Wort aus einem Text. Der Teil in Klammern zählt.')), hintBox('Kein-Wert-Marker', noValue.box, 'Diese Werte heißen beim Gerät „gibt es nicht“ und werden übersprungen.'),
            el('div', 'field', el('span', null, 'Werte als Text'), maps.box, el('small', 'muted', 'Zum Beispiel 3 → Kritisch. Ein Status hier geht vor der Auswertung.')));
        f.content.addEventListener('input', show); f.content.addEventListener('change', show); show();
        f.ok.textContent = fresh ? 'Hinzufügen' : 'Speichern'; if (fresh) name.focus();
        const read = () => ({ id: i.id, name: name.value, kind: kind.value, description: about.value, returns: returns.value, group: group.value, oid: clean(oid.value.trim()), start: clean(start.value.trim()), end: clean(end.value.trim()), formula: formula.value, depends: depends.read(), columns: columns.read(), test: test.value, ok: ok.value, warn: warn.value, regex: regex.value, label: clean(label.value.trim()), noValue: noValue.read(), unit: unit.value, map: maps.read() });
        f.ok.onclick = () => f.busy(async () => {
            const now = read(), g = now.group.trim().toLowerCase(), next = raws().map(x => x.id === i.id ? now : partner && x.id === partner.id ? { ...x, group: now.group } : x); if (fresh) { delete now.id; const last = g ? next.findLastIndex(x => x.group.toLowerCase() === g) : -1; if (last >= 0) next.splice(last + 1, 0, now); else next.push(now); }
            const r = await store(next); if (!r.ok) { f.say(r.message); return; } f.d.close();
        });
    }
    /** Zuordnung Wert → Text und Status. */
    function mapping(list) {
        const rows = el('div', 'sn-maps'), box = el('div', 'sn-map', rows);
        const add = m => {
            const value = input(m.value, { max: 100, placeholder: 'Wert' }), text = input(m.text, { max: 100, placeholder: 'Text' }), status = select(States, m.status), line = el('div', null, value, text, status, iconButton(Icons.bin, 'Entfernen', () => { line.remove(); box.dispatchEvent(new Event('change', { bubbles: true })); }, 'small danger'));
            value.setAttribute('aria-label', 'Wert'); text.setAttribute('aria-label', 'Text'); status.setAttribute('aria-label', 'Status'); line.read = () => ({ value: value.value.trim(), text: text.value.trim(), status: status.value }); rows.append(line); return value;
        };
        list.forEach(add); box.append(withIcon(Icons.plus, 'Wert hinzufügen', 'secondary small', () => add({ value: '', text: '', status: '' }).focus()));
        return { box, get size() { return rows.children.length; }, set(l) { rows.replaceChildren(); l.forEach(add); }, read: () => [...rows.children].map(l => l.read()).filter(m => m.value) };
    }

    // ---- Aus MIB ----
    async function fromMib() {
        const r = await get('SnmpMibs'); if (!r) return;
        const f = K.dialog('Aus MIB hinzufügen', 'lb-edit'), chosen = new Map(), count = el('span', 'muted'), box = el('div', 'sn-mib');
        if (!r.mibs.length) {
            const link = el('a', 'button', 'MIB-Dateien öffnen'); link.href = '/settings/mibs';
            f.content.append(el('p', null, 'Es ist noch keine MIB hochgeladen. Lade die Datei des Herstellers unter „Einstellungen“, „SNMP-MIBs“ hoch, danach kannst du hier die Werte ankreuzen.')); f.ok.replaceWith(link); return;
        }
        const module = select(r.mibs.map(m => [m.module, `${m.module} · ${m.values === 1 ? '1 Wert' : m.values + ' Werte'}`])), q = input('', { type: 'search', placeholder: 'Name, OID oder Beschreibung suchen …', label: 'Suchen' }); module.dataset.search = ''; module.translate = false; module.dataset.noDirty = q.dataset.noDirty = '';
        let groups = [];
        const known = new Set(raws().flatMap(i => [i.oid, i.start])), sync = () => { count.textContent = chosen.size === 1 ? '1 ausgewählt' : `${chosen.size} ausgewählt`; f.ok.textContent = chosen.size === 1 ? '1 hinzufügen' : `${chosen.size} hinzufügen`; f.ok.disabled = !chosen.size; };
        function list() {
            const word = q.value.trim(), hits = groups.map(g => ({ ...g, nodes: g.nodes.filter(n => !word || window.bastionDom.finds(`${n.name}\n${n.oid}\n${n.about}\n${g.title}\n${module.value}`, word)) })).filter(g => g.nodes.length);
            box.replaceChildren(...hits.map(g => {
                const all = check('', false), marks = [], b = all.input, still = () => { const on = g.nodes.filter(n => chosen.has(n.oid)).length; b.checked = on === g.nodes.length; b.indeterminate = on > 0 && on < g.nodes.length; };
                const set = (n, on) => { if (on) chosen.set(n.oid, n); else chosen.delete(n.oid); };
                b.setAttribute('aria-label', 'Alle dieser Gruppe'); b.addEventListener('change', () => { g.nodes.forEach(n => set(n, b.checked)); marks.forEach(m => { m.checked = b.checked; }); sync(); }); all.addEventListener('click', e => e.stopPropagation());
                const rows = g.nodes.map(n => {
                    const c = el('input'), line = el('label', 'sn-node', c, el('span', null, raw('strong', null, n.name), known.has(n.oid) && badge('outline', 'Schon in der Vorlage'), n.about && raw('small', 'muted block', n.about)), raw('code', 'mono', n.oid), raw('span', 'muted fine', n.returns)); c.type = 'checkbox'; c.checked = chosen.has(n.oid);
                    c.addEventListener('change', () => { set(n, c.checked); still(); sync(); }); marks.push(c); return line;
                });
                still();
                const d = el('details', 'sn-tree', el('summary', null, all, raw('strong', 'mono', g.title), badge('outline', g.nodes.length === 1 ? '1 Wert' : `${g.nodes.length} Werte`), g.table && badge('info', 'Tabelle')), ...rows); d.open = !!word || hits.length < 4; return d;
            }));
            if (!hits.length) box.append(el('p', 'empty-row', 'Nichts passt zur Suche.'));
        }
        const loadModule = async () => { box.replaceChildren(el('p', 'muted', 'Lade …')); const m = module.value, a = await get('SnmpMib', { module: m }); if (a && m === module.value) { groups = a.groups; list(); } };
        module.addEventListener('change', loadModule); q.addEventListener('input', list);
        f.content.append(el('div', 'sn-mib-top', field('MIB', module), field('Suchen', q)), box); f.left(count); sync(); loadModule();
        f.ok.onclick = () => f.busy(async () => {
            // Neue Werte zeigt Bastion zuerst nur an, Grenzen setzt der Benutzer.
            const more = [...chosen.values()].map(n => ({ ...Empty, name: n.name, returns: n.returns, unit: n.unit.slice(0, 20), description: n.about, map: (n.map ?? []).map(m => ({ ...m, status: '' })), ...(n.column ? { start: n.oid, label: n.label ?? '' } : { oid: n.oid }) }));
            const a = await store([...raws(), ...more]); if (!a.ok) { f.say(a.message); return; } f.d.close(); bastionToast(more.length === 1 ? '1 Wert hinzugefügt.' : `${more.length} Werte hinzugefügt.`, 'ok');
        });
    }

    // ---- Ausprobieren ----
    async function tryOut() {
        const r = await get('SnmpDevices'); if (!r) return;
        const f = K.dialog('Vorlage ausprobieren', 'lb-m'), out = el('div', 'sn-try');
        f.cancel.textContent = 'Schließen';
        if (!r.devices.length) { f.ok.remove(); f.content.append(el('p', null, 'Es sind noch von keinem Netzwerkgerät SNMP-Werte gespeichert. Öffne ein Netzwerkgerät und lies dort unter „SNMP“ die Werte aus.')); return; }
        const device = select(r.devices.map(d => [d.id, `${d.name} · ${d.customer}`])); device.dataset.search = ''; device.translate = false; device.dataset.noDirty = '';
        const run = () => f.busy(async () => {
            const a = await get('SnmpTry', { id, device: device.value }); if (!a) return;
            const d = r.devices.find(x => x.id === device.value);
            out.replaceChildren(el('div', 'lb-line', stateBadge({ warn: 'warning', bad: 'critical' }[a.status] ?? a.status), raw('p', null, a.message)), ...a.lines.map(l => el('section', 'lb-box', el('div', 'lb-line', raw('strong', null, l.title), l.source && raw('span', 'muted fine', l.source)),
                ...(l.rows.length ? l.rows.slice(0, 60).map(x => el('div', 'sn-try-row', raw('span', 'muted', x.title), raw('span', null, x.text), l.rated ? stateBadge(x.status) : null)) : [el('span', 'muted', 'Das Gerät nennt keinen Wert.')]), l.rows.length > 60 && el('span', 'muted fine', `und ${l.rows.length - 60 + l.more} weitere Zeilen`))), el('p', 'muted fine', `Gerechnet mit den Werten vom ${when(d.at)}. Vom Gerät gelesen wurde dafür nichts.`));
        });
        f.content.append(field('Netzwerkgerät', device, 'Bastion nimmt die zuletzt gespeicherten Werte des Geräts.'), out); f.ok.textContent = 'Auswerten'; f.ok.onclick = run; run();
    }

    load().then(async () => { others = (await get('Snmp'))?.templates ?? []; });
})();
