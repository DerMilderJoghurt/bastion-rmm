// Fenster „Eigenschaften“ im Active Directory (ab 0.103.0). Zuerst steht der gespeicherte Stand da, dann kommen alle Attribute live vom Domänencontroller.
// Nichts gilt sofort: Erst „Speichern“ schickt alles, was sich geändert hat, in einem Auftrag. Ausnahmen sind „Entsperren“ und „Kennwort“, sie stehen oben als Knöpfe.
(() => {
    'use strict';
    const { el, icon, button, iconButton, input, select, field, copy } = window.bastionDom;
    const Tabs = { gen: 'Allgemein', acc: 'Konto', org: 'Organisation', mem: 'Mitglieder', mof: 'Mitglied von', prof: 'Profil', obj: 'Objekt', att: 'Attribute' };
    const Order = { user: ['gen', 'acc', 'org', 'mof', 'prof', 'obj', 'att'], group: ['gen', 'mem', 'mof', 'obj', 'att'], pc: ['gen', 'mof', 'obj', 'att'], mail: ['gen', 'org', 'mof', 'obj', 'att'], msa: ['gen', 'mof', 'obj', 'att'], ou: ['gen', 'obj', 'att'], dir: ['gen', 'obj', 'att'], domain: ['gen', 'obj', 'att'], foreign: ['gen', 'mof', 'obj', 'att'] };
    const Days = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'];

    // ---- Anmeldezeiten: 168 Stunden ab Sonntag 0 Uhr UTC, 1 Bit je Stunde ----
    const shift = () => Math.round(-new Date().getTimezoneOffset() / 60);
    const slot = (day, hour) => (((day + 1) % 7 * 24 + hour - shift()) % 168 + 168) % 168;
    const bytesOf = hex => hex && /^[0-9a-f]{42}$/i.test(hex) ? hex.match(/../g).map(h => parseInt(h, 16)) : null;
    const base64 = bytes => btoa(String.fromCharCode(...bytes));

    window.bastionAdProps = (kit, ops, A) => {
        const { I, raw, act, sign, badge, when, notice, swatch, grid, name } = kit, { can } = A;

        async function open(id, tab) {
            const w = ops.dialog('Eigenschaften', 'wide ad-props');
            w.content.append(el('p', 'muted', 'Lade …')); w.ok.hidden = true; w.cancel.textContent = 'Schließen';
            const r = await kit.ask('AdObject', { item: id });
            if (!w.d.isConnected) return;
            if (!r.ok) { w.content.replaceChildren(notice('error', null, r.message)); return; }
            const o = r.data, row = o.row, kind = row.kind, tabs = Order[kind] ?? Order.foreign, online = r.online;
            w.head.textContent = kind === 'group' ? `Gruppe „${row.name}“` : ops.folder(row) ? `Ordner „${row.name}“` : `Eigenschaften von „${row.name}“`;
            const locked = !can.admin && row.admin, free = online && !locked && kind !== 'foreign', edit = free && can.edit(kind), link = free && can.join, save = edit || link || free && can.toggle;

            // ---- Was sich geändert hat ----
            const attributes = new Map(), fields = new Map(), more = new Map(), staged = { groups: new Map(), quitGroups: new Set(), members: new Map(), quitMembers: new Set(), values: new Map() };
            let live = null, primary = null;
            function change() {
                const d = {}, f = {};
                for (const [k, i] of fields) if (!i.disabled && i.value.trim() !== i.was) f[k] = i.value.trim() ? i.dataset.lines ? [i.value.trim()] : [i.value.trim()] : [];
                for (const [k, v] of staged.values) f[k] = v;
                if (Object.keys(f).length) d.fields = f;
                for (const [k, x] of more) { const v = x.get(); if (v !== x.before && v !== undefined) d[k] = v; }
                if (staged.groups.size) d.groups = [...staged.groups.keys()];
                if (staged.quitGroups.size) d.quitGroups = [...staged.quitGroups];
                if (staged.members.size) d.members = [...staged.members.keys()];
                if (staged.quitMembers.size) d.quitMembers = [...staged.quitMembers];
                if (primary) d.primary = primary;
                return d;
            }
            const dirty = () => Object.keys(change()).length > 0;
            const look = () => { w.ok.disabled = !dirty(); };
            const track = (key, get) => more.set(key, { get, before: get() });

            // ---- Kopf ----
            const top = el('div', 'ad-uh', sign(kind, row), el('div', null, raw('strong', null, row.name), raw('span', 'muted', [o.upn || row.sam || o.email, row.place].filter(Boolean).join(' · '))), ...row.marks.map(badge), el('span', 'remote-spacer'));
            const later = run => { w.d.close(); run(); };
            if (o.locked && can.unlock) top.append(tool(act('open', 'Entsperren', 'secondary small', () => later(() => ops.unlock([row])))));
            if (kind === 'user' && can.reset) top.append(tool(act('key', 'Kennwort …', 'secondary small', () => later(() => ops.password(row)))));
            if (o.cloud) { const a = kit.link(`/m365/${o.cloud.tenant}?tab=users&item=${o.cloud.id}`, ''); a.className = 'button secondary small'; a.dataset.tip = o.cloud.name; a.append(icon(I.cloud), el('span', null, 'Microsoft 365')); top.append(a); }
            if (row.device) { const a = kit.link(`/devices/${row.device.id}`, ''); a.className = 'button secondary small'; a.append(icon(I.pc), el('span', null, 'Gerät öffnen')); top.append(a); }
            function tool(b) { if (!online) { b.disabled = true; b.dataset.tip = 'Dafür muss der Domänencontroller online sein'; } return b; }
            const nav = el('nav', 'tabs ad-pt'), panes = {}, made = {};
            for (const t of tabs) {
                const a = el('a', null, Tabs[t]); a.href = '#'; a.dataset.tab = t; a.addEventListener('click', e => { e.preventDefault(); show(t); });
                nav.append(a); panes[t] = el('div', 'ad-pb'); panes[t].hidden = true;
            }
            const state = el('p', 'muted fine ad-live', online ? 'Alle Angaben werden gerade vom Domänencontroller geholt …' : 'Der Domänencontroller ist offline. Du siehst den letzten Stand, ändern geht erst wieder, wenn er da ist.');
            w.content.replaceChildren(top, ...locked && (can.edit(kind) || can.join) ? [notice('info', null, `Dieses Objekt hat über „${o.adminName ?? row.name}“ Macht über die ganze Domäne. Ändern darf es nur, wer das Recht „Geschützte Bereiche der Domäne: Admin-Konten ändern“ hat.`)] : [], nav, ...Object.values(panes), state);
            function show(t) {
                for (const a of nav.children) a.classList.toggle('active', a.dataset.tab === t);
                for (const [k, p] of Object.entries(panes)) p.hidden = k !== t;
                if (!made[t]) { made[t] = true; draw[t](panes[t]); }
            }
            if (save) {
                w.ok.hidden = false; w.cancel.textContent = 'Abbrechen';
                ops.submit(w, 'Speichern', 'check', () => dirty() ? ops.send('edit', [row.id], change()) : 'Es hat sich nichts geändert.');
                w.ok.disabled = true;
                w.d.addEventListener('input', look); w.d.addEventListener('change', look);
                w.d.bastionState = { dirty: () => staged.groups.size + staged.quitGroups.size + staged.members.size + staged.quitMembers.size + staged.values.size > 0, read: () => null, apply() { } };
            }

            // ---- Bausteine ----
            /** Feld zu einem Attribut. Bis der Server geantwortet hat, ist es gesperrt. known = Wert aus dem gespeicherten Stand. */
            function attr(key, label, o2 = {}) {
                const i = o2.options ? select(o2.options) : input('', { max: 1024, lines: o2.lines, type: o2.type });
                i.name = key; i.disabled = true; i.was = o2.known ?? ''; i.value = i.was;
                fields.set(key, i); if (live) fill(key, i);
                const box = field(label, i, o2.hint); if (o2.wide) box.classList.add('w2');
                return box;
            }
            function fill(key, i) {
                const a = attributes.get(key.toLowerCase());
                const v = a?.values[0] ?? '';
                if (i.tagName === 'SELECT' && v && ![...i.options].some(x => x.value === v)) i.append(new Option(v, v));
                if (i.was === i.value.trim()) i.value = v;
                i.was = v.trim(); i.disabled = !edit || a?.edit === false || !a;
            }
            const plain = (label, ...v) => el('div', 'field', el('span', null, label), el('div', 'ad-plain', ...v));
            const lock = l => { l.input.disabled = !edit; return l; };
            const form = (...kids) => el('div', 'ad-form', ...kids);
            /** Vorgesetzter oder Verwalter mit Suche. */
            function boss(label, kinds) {
                let now = { id: live?.managedBy ?? '', name: live?.managedByName ?? '' };
                const text = el('span'), box = el('div', 'field w2', el('span', null, label), el('div', 'ad-like', text));
                const draw1 = () => { text.replaceChildren(now.id ? raw('strong', null, now.name) : el('span', 'muted', live ? 'Niemand' : 'Lade …')); drop.hidden = !now.id; look(); };
                const pick = button('Ändern …', 'secondary small', async () => { const [x] = await ops.choose({ title: label, kinds, many: false, skip: [row.id] }) ?? []; if (x) { now = x; draw1(); } }), drop = iconButton(I.x, 'Entfernen', () => { now = { id: '', name: '' }; draw1(); });
                if (edit) box.lastChild.append(pick, drop);
                draw1();
                const start = () => { now = { id: live.managedBy ?? '', name: live.managedByName ?? '' }; track('boss', () => now.id || ''); draw1(); };
                if (live) start(); else waiting.push(start);
                return box;
            }
            const waiting = [];
            let gone = null, missed = null;

            // ---- Reiter ----
            const draw = {
                gen(p) {
                    if (kind === 'user') p.append(form(attr('givenName', 'Vorname'), attr('sn', 'Nachname'), attr('displayName', 'Anzeigename', { wide: true, known: o.display }), attr('description', 'Beschreibung', { wide: true, known: row.note }), attr('physicalDeliveryOfficeName', 'Büro'), attr('telephoneNumber', 'Rufnummer'), attr('mobile', 'Mobil'), attr('mail', 'E-Mail', { known: o.email }), attr('wWWHomePage', 'Webseite'), attr('info', 'Notiz', { wide: true, lines: 3 })));
                    else if (kind === 'mail') p.append(form(attr('givenName', 'Vorname'), attr('sn', 'Nachname'), attr('displayName', 'Anzeigename', { wide: true, known: o.display }), attr('mail', 'E-Mail', { known: o.email }), attr('telephoneNumber', 'Rufnummer'), attr('description', 'Beschreibung', { wide: true, known: row.note })));
                    else if (kind === 'group') {
                        const type = select([['', 'Sicherheitsgruppe'], ['1', 'Verteilergruppe']], o.distribution ? '1' : ''), scope = select([['global', 'Global'], ['local', 'Lokal in der Domäne'], ['universal', 'Universal']], o.scope ?? 'global');
                        type.name = 'type'; scope.name = 'scope'; type.disabled = scope.disabled = !edit || row.system;
                        track('distribution', () => type.value === '1'); track('scope', () => scope.value);
                        p.append(form(plain('Gruppenname vor Windows 2000', raw('span', null, row.sam ?? '')), attr('mail', 'E-Mail', { known: o.email }), field('Art', type, 'Rechte vergeben geht nur mit einer Sicherheitsgruppe.'), field('Bereich', scope), attr('description', 'Beschreibung', { wide: true, known: row.note }), attr('info', 'Notiz', { wide: true, lines: 3 }), boss('Verwaltet von', 'user,group')));
                    } else if (kind === 'pc') p.append(form(plain('Betriebssystem', raw('span', null, row.os ?? kit.Dash)), plain('DNS-Name', raw('span', null, o.host ?? kit.Dash)), plain('Gerät in Bastion', row.device ? kit.link(`/devices/${row.device.id}`, row.device.name) : badge({ tone: 'warn', text: 'Ohne Agent' })), plain('BitLocker', o.key ? 'Schlüssel liegt im Active Directory' : 'Kein Schlüssel im Active Directory'), plain('Letzte Anmeldung', when(row.last) || kit.Dash), attr('location', 'Standort'), attr('description', 'Beschreibung', { wide: true, known: row.note }), boss('Verwaltet von', 'user,group')));
                    else if (kind === 'ou') p.append(form(attr('description', 'Beschreibung', { wide: true, known: row.note }), attr('street', 'Straße', { wide: true }), attr('postalCode', 'Postleitzahl'), attr('l', 'Ort'), boss('Verwaltet von', 'user,group')), inside());
                    else p.append(form(attr('description', 'Beschreibung', { wide: true, known: row.note })), ops.folder(row) ? inside() : '');
                },
                acc(p) {
                    if (o.locked) {
                        const from = o.lockedBy?.name, at = o.lockedAt ? `Gesperrt seit ${when(o.lockedAt)}.` : 'Das Konto ist gesperrt.';
                        p.append(notice('error', at, ...from ? ['Zu viele falsche Kennwörter von ', /^0{8}-/.test(o.lockedBy.id) ? raw('strong', null, from) : kit.link(`/devices/${o.lockedBy.id}`, from), '. Oft ist dort noch das alte Kennwort gespeichert, zum Beispiel für ein Netzlaufwerk.'] : ['Woher die falschen Kennwörter kamen, steht nicht im Protokoll des Servers.']));
                    }
                    const info = A.info(), [local, suffix] = (o.upn ?? '').split('@'), upn = input(local ?? '', { max: 64 }), ends = select([...new Set([suffix, info.domain, ...info.suffixes].filter(Boolean))].map(s => [s, '@' + s]), suffix ?? info.domain), sam = input(row.sam ?? '', { max: 20 });
                    upn.name = 'upn'; ends.name = 'suffix'; sam.name = 'sam'; upn.disabled = ends.disabled = sam.disabled = !edit;
                    track('upn', () => upn.value.trim() ? `${upn.value.trim()}@${ends.value}` : ''); track('sam', () => sam.value.trim() || undefined);
                    const on = lock(swatch('Konto ist aktiv', null, !o.disabled)), must = lock(swatch('Kennwort bei der nächsten Anmeldung ändern', null, o.mustChange)), never = lock(swatch('Kennwort läuft nie ab', 'Für Benutzer nicht empfohlen', o.neverExpires));
                    // Beides zusammen geht bei Windows nicht.
                    must.input.addEventListener('change', () => { if (must.input.checked) never.input.checked = false; }); never.input.addEventListener('change', () => { if (never.input.checked) must.input.checked = false; });
                    on.input.disabled = !(free && can.toggle); track('enabled', () => on.input.checked); track('mustChange', () => must.input.checked); track('neverExpires', () => never.input.checked);
                    // Windows merkt sich den Tag danach um 0 Uhr, gemeint ist der Tag davor.
                    const last = o.ends ? new Date(new Date(o.ends).getTime() - 432e5).toLocaleDateString('sv-SE') : '', until = select([['', 'Nie'], ['1', 'Am …']], last ? '1' : ''), day = input(last, { type: 'date', label: 'Letzter Tag' });
                    until.name = 'until'; day.name = 'day'; until.disabled = day.disabled = !edit; day.hidden = !last;
                    until.addEventListener('change', () => { day.hidden = !until.value; if (until.value && !day.value) day.value = new Date(Date.now() + 30 * 864e5).toLocaleDateString('sv-SE'); });
                    track('expires', () => until.value ? day.value || undefined : '');
                    const pcs = select([['', 'Allen Computern'], ['1', 'Nur an bestimmten …']], ''), names = input('', { max: 1024, placeholder: 'PC-01, PC-02', label: 'Computer' });
                    pcs.name = 'where'; names.name = 'computers'; pcs.disabled = names.disabled = true; names.hidden = true;
                    pcs.addEventListener('change', () => { names.hidden = !pcs.value; if (pcs.value) names.focus(); });
                    const times = select([['', 'Immer'], ['1', 'Eingeschränkt …']], ''), table = hours(() => look());
                    times.name = 'times'; times.disabled = true; table.box.hidden = true;
                    times.addEventListener('change', () => { table.box.hidden = !times.value; });
                    const start = () => {
                        const w1 = attributes.get('userworkstations')?.values[0] ?? '', h = bytesOf(attributes.get('logonhours')?.values[0]);
                        names.value = w1.split(',').filter(Boolean).join(', '); pcs.value = w1 ? '1' : ''; names.hidden = !w1; pcs.disabled = names.disabled = !edit;
                        const some = !!h && h.some(b => b !== 255); table.set(h ?? new Array(21).fill(255)); times.value = some ? '1' : ''; table.box.hidden = !some; times.disabled = !edit; table.lock(!edit);
                        for (const s of [pcs, times]) s.dispatchEvent(new Event('bastion:sync'));
                        track('computers', () => pcs.value ? names.value.split(/[,;\s]+/).filter(Boolean).join(',').toUpperCase() || undefined : ''); track('hours', () => times.value ? table.get() : '');
                    };
                    if (live) start(); else waiting.push(start);
                    p.append(form(el('div', 'field', el('span', null, 'Anmeldename'), el('span', 'ad-upn', upn, ends)), field('Anmeldename vor Windows 2000', sam, info.netbios ? `Mit Domäne: ${info.netbios}\\${row.sam ?? ''}` : null)), el('div', 'ad-sws', on, must, never),
                        el('div', 'ad-form ad-f3', el('div', 'field', el('span', null, 'Konto läuft ab'), until, day), el('div', 'field', el('span', null, 'Anmelden darf sich an'), pcs, names), el('div', 'field', el('span', null, 'Anmeldezeiten'), times)), table.box,
                        kit.facts([['Letzte Anmeldung', when(row.last) || 'Nie'], ['Kennwort gesetzt', when(o.passwordSet) || 'Noch nie'], ['Kennwort läuft ab', o.neverExpires ? 'Nie' : when(row.ends) || kit.Dash], o.rule && ['Kennwortregel', raw('span', null, o.rule.name || bastionSay('Regel der Domäne'))], ['Angemeldet an', ...o.online.length ? o.online.flatMap((d, i) => [i ? ', ' : null, kit.link(`/devices/${d.id}`, d.name)]) : ['Gerade nirgends']]]));
                },
                org(p) { p.append(form(attr('title', 'Position'), attr('department', 'Abteilung', { known: o.departmentName }), attr('company', 'Firma'), attr('employeeID', 'Personalnummer'), attr('streetAddress', 'Straße', { wide: true }), attr('postalCode', 'Postleitzahl'), attr('l', 'Ort'), attr('st', 'Bundesland'), attr('co', 'Land'), boss('Vorgesetzter', 'user'))); },
                prof(p) {
                    p.append(form(attr('profilePath', 'Profilpfad', { wide: true, hint: 'Leer lassen für ein ganz normales Profil auf dem Computer.' }), attr('scriptPath', 'Anmeldeskript', { wide: true, hint: 'Pfad unterhalb von NETLOGON, zum Beispiel start.cmd.' }), attr('homeDrive', 'Laufwerk', { options: [['', 'Keins'], ...'DEFGHIJKLMNOPQRSTUVWXYZ'].map(l => Array.isArray(l) ? l : [l + ':', l + ':']) }), attr('homeDirectory', 'Basisordner', { hint: 'Zum Beispiel \\\\server\\benutzer\\name' })));
                },
                mem: p => members(p), mof: p => memberOf(p),
                obj(p) {
                    const facts = el('div');
                    p.append(facts);
                    const start = () => {
                        const line = (k, v) => v && [k, raw('span', 'mono', v), iconButton(I.copy, `${k} kopieren`, () => copy(v, `${k} kopiert.`), 'small')];
                        facts.replaceChildren(kit.facts([['Ordner', raw('span', null, row.place ?? '')], ['Angelegt', when(live?.created ?? o.created)], ['Zuletzt geändert', when(live?.changed)], line('Voller Name im Verzeichnis', live?.dn ?? o.dn), line('SID', live?.sid), line('GUID', row.id.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5'))]));
                    };
                    start();
                    const guard = () => { start(); if (!live) return; const s = lock(swatch('Gegen versehentliches Löschen schützen', 'Verhindert auch das Verschieben mit den Werkzeugen von Microsoft', live.protected)); track('protected', () => s.input.checked); p.append(el('div', 'ad-sws', s)); };
                    if (live) guard(); else waiting.push(guard);
                },
                att: p => values(p),
            };
            function inside() {
                const list = o.content ?? [];
                return el('p', 'muted', list.length ? 'Darin liegen: ' + list.map(c => ops.count(c.count, ...(ops.Kind[c.kind] ?? ['Objekt', 'Objekte']))).join(', ') + '.' : 'Der Ordner ist leer.');
            }

            function memberOf(p) {
                const g = grid('memberof', {
                    small: true, one: 'Gruppe', many: 'Gruppen', none: 'Es ist in keiner Gruppe.', id: r => r.direct && !r.primary && link ? r.id : null, title: r => r.name,
                    cols: [{ t: 'Gruppe', k: 'name', v: r => r.name, c: r => name('group', r.name) }, { t: 'Art', k: 'type', v: r => r.type, c: r => r.type }, { t: 'Woher', k: 'via', v: r => r.fresh ? 0 : r.primary ? 1 : r.direct ? 2 : 3, c: r => r.fresh ? badge({ tone: 'info', text: 'Kommt dazu' }) : r.primary ? 'Hauptgruppe' : r.direct ? 'Direkt' : [`Über `, raw('span', null, r.viaName ?? '')] },
                        { act: true, c: r => link && r.direct && !r.primary ? iconButton(I.x, 'Entfernen', () => drop([r])) : null }],
                    bulk: link ? [{ label: 'Entfernen', run: drop }] : null, dots: false,
                    menu: (rows, x, y) => {
                        const r = rows[0], off = window.bastionMenu.off;
                        window.bastionMenu(x, y, rows.length === 1 ? r.name : ops.amount(rows.map(() => ({ kind: 'group' }))), [
                            rows.length === 1 && !r.fresh ? kit.item('open', I.set, 'Eigenschaften der Gruppe') : '',
                            (edit && rows.length === 1 && kind === 'user' ? kit.item('main', I.star, 'Als Hauptgruppe festlegen', off(r.primary ? 'Das ist sie schon' : r.direct && !r.fresh ? '' : 'Das geht nur mit einer direkten Mitgliedschaft')) : '') + (link ? kit.item('drop', I.x, 'Entfernen', off(rows.every(x1 => x1.direct && !x1.primary) ? '' : 'Das geht nur mit einer direkten Mitgliedschaft'), 'danger') : ''),
                        ], a => { if (a === 'open') later(() => open(r.id)); else if (a === 'drop') drop(rows); else { primary = r.id; for (const x1 of o.groups) x1.primary = x1.id === r.id; feed(); look(); } });
                    },
                });
                function drop(rows) { for (const r of rows) if (r.fresh) staged.groups.delete(r.id); else staged.quitGroups.add(r.id); feed(); look(); }
                const feed = () => g.set([...staged.groups.values(), ...o.groups.filter(x => !staged.quitGroups.has(x.id))]);
                const q = kit.finder('Gruppe suchen …', v => g.where(v.trim() ? r => window.bastionDom.finds(r.name, v) : null));
                p.append(el('div', 'ad-bar', q, el('span', 'remote-spacer'), link && act('plus', 'Gruppe hinzufügen …', 'small', async () => {
                    const l = await ops.choose({ title: 'Gruppen hinzufügen', kinds: 'group', ok: 'Hinzufügen', skip: [row.id, ...o.groups.filter(x => x.direct && !staged.quitGroups.has(x.id)).map(x => x.id), ...staged.groups.keys()] });
                    if (!l || ops.guarded(l)) return;
                    for (const x of l) if (staged.quitGroups.has(x.id)) staged.quitGroups.delete(x.id); else staged.groups.set(x.id, { ...x, direct: true, fresh: true });
                    feed(); look();
                })), g.box);
                feed();
            }

            function members(p) {
                const from = select([['', 'Direkte Mitglieder'], ['1', 'Auch über andere Gruppen']], '');
                from.dataset.noDraft = ''; from.setAttribute('aria-label', 'Mitglieder');
                const g = grid('members', {
                    small: true, one: 'Mitglied', many: 'Mitglieder', none: 'Die Gruppe ist leer.', id: r => r.direct && link ? r.row.id : null, title: r => r.row.name,
                    cols: [{ t: 'Name', k: 'name', v: r => r.row.name, c: r => name(r.row.kind, r.row.name, r.row.sub, { row: r.row }) }, { t: 'Typ', k: 'type', v: r => r.row.type, c: r => r.row.type }, { t: 'Status', k: 'state', c: r => r.fresh ? badge({ tone: 'info', text: 'Kommt dazu' }) : r.row.marks.map(badge) },
                        { t: 'Woher', k: 'via', v: r => r.viaName ?? '', c: r => r.direct ? 'Direkt' : ['Über ', raw('span', null, r.viaName ?? '')], hide: true }, { act: true, c: r => link && r.direct ? iconButton(I.x, 'Entfernen', () => drop([r])) : null }],
                    bulk: link ? [{ label: 'Entfernen', run: drop }] : null, dots: false,
                    menu: (rows, x, y) => window.bastionMenu(x, y, rows.length === 1 ? rows[0].row.name : ops.amount(rows.map(r => r.row)), [rows.length === 1 && !rows[0].fresh ? kit.item('open', I.set, 'Eigenschaften') : '', link ? kit.item('drop', I.x, 'Aus der Gruppe entfernen', window.bastionMenu.off(rows.every(r => r.direct) ? '' : 'Das geht nur mit einer direkten Mitgliedschaft'), 'danger') : ''], a => a === 'open' ? later(() => open(rows[0].row.id)) : drop(rows)),
                });
                function drop(rows) { for (const r of rows) if (r.fresh) staged.members.delete(r.row.id); else staged.quitMembers.add(r.row.id); feed(); look(); }
                const feed = () => g.set([...staged.members.values(), ...(o.members ?? []).filter(x => !staged.quitMembers.has(x.row.id) && (x.direct || from.value))]);
                from.addEventListener('change', feed);
                const q = kit.finder('Mitglied suchen …', v => g.where(v.trim() ? r => window.bastionDom.finds(`${r.row.name} ${r.row.sam ?? ''}`, v) : null));
                p.append(el('div', 'ad-bar', q, from, el('span', 'remote-spacer'), link && act('plus', 'Mitglied hinzufügen …', 'small', async () => {
                    const l = await ops.choose({ title: 'Mitglieder hinzufügen', kinds: 'user,group,pc,mail,msa', ok: 'Hinzufügen', skip: [row.id, ...(o.members ?? []).filter(x => x.direct && !staged.quitMembers.has(x.row.id)).map(x => x.row.id), ...staged.members.keys()] });
                    for (const x of l ?? []) if (staged.quitMembers.has(x.id)) staged.quitMembers.delete(x.id); else staged.members.set(x.id, { direct: true, fresh: true, row: { id: x.id, name: x.name, kind: x.kind, type: x.type, sub: x.user, sam: x.user, marks: [] } });
                    feed(); look();
                })), g.box);
                feed();
            }

            function values(p) {
                const all = select([['', 'Nur mit Wert'], ['1', 'Alle']], '');
                all.dataset.noDraft = ''; all.setAttribute('aria-label', 'Attribute');
                const time = v => /^\d{4}-\d\d-\d\dT/.test(v) ? new Date(v).toLocaleString(bastionLang.dates) : v, now = a => staged.values.get(a.name) ?? a.values;
                const g = grid('attributes', {
                    small: true, none: online ? 'Lade …' : 'Alle Attribute gibt es nur live, dafür muss der Domänencontroller online sein.', id: a => a.name, title: a => a.name,
                    cols: [{ t: 'Attribut', k: 'name', v: a => a.name, c: a => raw('span', 'mono', a.name) }, { t: 'Wert', k: 'value', c: a => a.type === 'secret' ? el('span', 'muted', a.secret ? 'Vorhanden, bleibt auf dem Server' : '') : now(a).length ? [raw('span', 'mono ad-val', now(a).slice(0, 20).map(time).join('\n')), now(a).length > 20 && el('small', 'muted', `und ${now(a).length - 20} weitere`), staged.values.has(a.name) && badge({ tone: 'info', text: 'Geändert' })] : staged.values.has(a.name) ? badge({ tone: 'info', text: 'Wird geleert' }) : null },
                        { act: true, c: a => edit && a.edit ? iconButton(I.pen, 'Ändern', () => write(a)) : null }],
                    dots: false, menu: (rows, x, y) => { const a = rows[0]; window.bastionMenu(x, y, a.name, [(edit ? kit.item('edit', I.pen, 'Ändern …', window.bastionMenu.off(a.edit ? '' : 'Dieses Attribut ändert Bastion nicht')) : '') + kit.item('copy', I.copy, 'Wert kopieren', a.type === 'secret' || !now(a).length ? 'disabled' : '') + kit.item('name', I.copy, 'Namen kopieren')], k => k === 'edit' ? write(a) : copy(k === 'copy' ? now(a).map(time).join('\n') : a.name)); },
                });
                async function write(a) {
                    const d = ops.dialog(a.name, ''), i = a.type === 'bool' ? select([['', 'Leer'], ['True', 'Ja'], ['False', 'Nein']], now(a)[0] ?? '') : input(now(a).join('\n'), { lines: a.many ? 6 : 0, type: a.type === 'int' ? 'number' : 'text', max: 4000 });
                    d.d.dataset.noDirty = ''; d.head.translate = false; i.name = 'value';
                    d.content.append(field('Wert', i, a.many ? 'Mehrere Werte: jeder in einer eigenen Zeile. Leer löscht das Attribut.' : 'Leer löscht das Attribut.'));
                    d.ok.textContent = 'Übernehmen'; d.ok.type = 'submit';
                    d.d.querySelector('form').addEventListener('submit', () => {
                        const v = a.many ? i.value.split('\n').map(x => x.trim()).filter(Boolean) : i.value.trim() ? [i.value.trim()] : [];
                        // Steht dasselbe Attribut auch in einem Feld der anderen Reiter, gilt es dort.
                        const f = [...fields].find(([k]) => k.toLowerCase() === a.name.toLowerCase())?.[1];
                        if (v.join('\n') === a.values.join('\n')) staged.values.delete(a.name); else if (f && !a.many) { f.value = v[0] ?? ''; staged.values.set(a.name, v); f.was = f.value; } else staged.values.set(a.name, v);
                        d.d.close(); g.draw(); look();
                    });
                    i.focus();
                }
                const feed = () => g.set([...attributes.values()].filter(a => all.value || a.values.length || a.secret || staged.values.has(a.name)), { text: live ? 'Hier ist nichts.' : undefined });
                all.addEventListener('change', feed);
                const q = kit.finder('Attribut suchen …', v => g.where(v.trim() ? a => window.bastionDom.finds(`${a.name} ${a.values.join(' ')}`, v) : null));
                p.append(el('div', 'ad-bar', q, all), g.box);
                missed = () => g.set([], { text: gone });
                if (live) feed(); else { waiting.push(feed); if (gone) missed(); }
            }

            function hours(changed) {
                const box = el('div', 'ad-hours'), bits = new Array(168).fill(true), cells = [];
                let fixed = true, paint = null;
                const set = (i, on) => { bits[i] = on; cells[i]?.classList.toggle('on', on); cells[i]?.setAttribute('aria-checked', on); };
                const table = el('div', 'ad-hgrid');
                table.append(el('span'), ...Array.from({ length: 24 }, (_, h) => el('small', 'muted', h % 3 ? '' : String(h))));
                Days.forEach((name1, d) => {
                    const head = button(name1, 'link-button', () => { if (fixed) return; const all = Array.from({ length: 24 }, (_, h) => slot(d, h)), on = !all.every(i => bits[i]); all.forEach(i => set(i, on)); changed(); }); head.className = 'link-button';
                    table.append(head);
                    for (let h = 0; h < 24; h++) { const i = slot(d, h), c = el('span', 'on'); cells[i] = c; c.dataset.slot = i; c.setAttribute('role', 'checkbox'); c.setAttribute('aria-checked', 'true'); c.setAttribute('aria-label', `${name1}, ${h} bis ${h + 1} Uhr`); table.append(c); }
                });
                table.addEventListener('pointerdown', e => { const c = e.target.closest('[data-slot]'); if (!c || fixed || e.button) return; e.preventDefault(); paint = !bits[c.dataset.slot]; set(c.dataset.slot, paint); });
                table.addEventListener('pointermove', e => { if (paint === null) return; const c = document.elementFromPoint(e.clientX, e.clientY)?.closest?.('[data-slot]'); if (c && table.contains(c)) set(c.dataset.slot, paint); });
                addEventListener('pointerup', () => { if (paint !== null) { paint = null; changed(); } });
                const all = (fn, text) => button(text, 'secondary small', () => { if (fixed) return; for (let d = 0; d < 7; d++) for (let h = 0; h < 24; h++) set(slot(d, h), fn(d, h)); changed(); });
                box.append(table, el('div', 'ad-more', all((d, h) => d < 5 && h >= 7 && h < 18, 'Montag bis Freitag, 7 bis 18 Uhr'), all(() => true, 'Alles'), all(() => false, 'Nichts')), el('p', 'muted fine', 'Grün heißt: Anmelden ist erlaubt. Ziehen mit der Maus ändert mehrere Stunden. Die Uhrzeiten gelten in deiner Zeitzone.'));
                return { box, lock(v) { fixed = v; box.classList.toggle('fixed', v); }, set(b) { for (let i = 0; i < 168; i++) set(i, !!(b[i >> 3] >> (i & 7) & 1)); }, get() { const b = new Array(21).fill(0); bits.forEach((on, i) => { if (on) b[i >> 3] |= 1 << (i & 7); }); return base64(b); } };
            }

            show(tabs.includes(tab) ? tab : tabs[0]);
            if (!online) return;
            const d = await kit.ask('AdDetail', { item: id });
            if (!w.d.isConnected) return;
            if (!d.ok || !d.data) { state.textContent = d.message || 'Der Domänencontroller hat nicht geantwortet.'; state.className = 'fine ad-bad'; gone = state.textContent; missed?.(); return; }
            live = d.data;
            for (const a of live.attributes) attributes.set(a.name.toLowerCase(), { ...a, values: a.values ?? [] });
            state.textContent = save ? 'Live vom Domänencontroller. Geändert wird erst mit „Speichern“.' : 'Live vom Domänencontroller.';
            for (const [k, i] of fields) fill(k, i);
            for (const run of waiting.splice(0)) run();
            look();
        }
        return { open };
    };
})();
