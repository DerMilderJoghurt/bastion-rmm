// Programmpakete im Patchmanagement (ab 0.99.0): Katalog, Konfiguration, Ausnahmen und History je Paketquelle. Dieselbe Seite für WinGet, Homebrew, APT, DNF und Quellen aus Erweiterungen.
//   data-pk="Reiter" an der Seite, data-source = Kennung der Quelle. data-system = Pakete des Systems (APT, DNF), data-user = auch als angemeldeter Benutzer.
(() => {
    'use strict';
    const root = document.querySelector('[data-pk]');
    if (!root) return;
    const { el, icon, button, iconButton, field, input, select, check, finds, copy } = window.bastionDom;
    const Page = '/patch-management/packages', kit = window.bastionPatchKit(Page), { get, post, act, quietly, raw, link, cell, when, swatch, menu, errorLine, say } = kit;
    const page = kit.page(root), { $, all, manage, asked, has, filters, search, countFilters, fill, names, pairs, empty, table } = page;
    const { source, label: Label, many: Many } = root.dataset, System = root.dataset.system === '1', AsUser = root.dataset.user === '1', Windows = root.dataset.windows === '1', Brew = root.dataset.latest === '1', Own = source === 'own', mayInstall = root.dataset.install === '1';
    const Icons = {
        pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', plus: 'M12 5v14M5 12h14', close: 'M6 6l12 12M18 6L6 18', tick: 'M5 13l4 4L19 7', load: 'M12 3v11M7 10l5 5 5-5M4 20h16', pc: 'M4 5h16v11H4zM9 20h6M12 16v4',
        cube: 'M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9', glass: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500', ban: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM5.700 5.700l12.600 12.600', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6', again: 'M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5',
        power: 'M12 3v9M6.300 6.300a8 8 0 1 0 11.400 0', copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
    };
    const Accounts = { system: ['System (Dienstkonto)', 'Mit allen Rechten, auch wenn niemand angemeldet ist. Passt für die meisten Pakete.'], user: ['Angemeldeter Benutzer (mit erhöhten Rechten)', 'Für Pakete, die sich nur im Profil eines Benutzers installieren lassen. Ist niemand angemeldet, wartet Bastion bis zum nächsten Termin.'] };
    /** Was die Paketverwaltung ohnehin bekommt oder an Parametern annimmt. */
    const Given = source === 'winget' ? 'Schon gesetzt sind --silent, --accept-source-agreements, --accept-package-agreements und --disable-interactivity, für System (Dienstkonto) auch --scope machine.' : root.dataset.allowed ? `${bastionSay('Erlaubt sind:')} ${root.dataset.allowed}` : '';
    const withIcon = (b, d) => { b.prepend(icon(d)); return b; };
    /** Name, darunter klein die Kennung. */
    const named = (name, id) => el('td', 'pkg-name', raw('strong', null, name), raw('small', 'muted mono pm-under', id));
    const finder = placeholder => { const q = input('', { type: 'search', placeholder }), box = el('label', 'dev-search', icon(Icons.glass), q); box.dataset.noDraft = box.dataset.noDirty = ''; q.dataset.noDraft = q.dataset.noDirty = ''; q.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); }); return { box, q }; };
    /** Springt in die History und sucht dort. */
    const past = q => { location.href = `${Page}?source=${encodeURIComponent(source)}&tab=history&q=${encodeURIComponent(q)}`; };
    const later = (run, ms = 300) => { let t = 0; return () => { clearTimeout(t); t = setTimeout(run, typeof ms === 'function' ? ms() : ms); }; };
    /** Ohne Katalog geht jede Suche über ein Gerät, und manche Quelle erlaubt nur wenige Abfragen. */
    const Slow = 800;
    const count = n => n.toLocaleString(bastionLang.numbers);
    /** „Ausführen als“ mit Erklärung. Pakete des Systems laufen immer mit root-Rechten. */
    function account(value) {
        if (!AsUser) return { box: el('p', 'muted fine', System ? 'Läuft immer mit root-Rechten.' : source === 'brew' ? 'Läuft als der Benutzer, dem Homebrew gehört.' : Brew ? 'Gilt für alle Benutzer des Geräts.' : Accounts.system[1]), value: 'system' };
        const s = select(Object.entries(Accounts).map(([k, [t]]) => [k, t]), value), hint = el('small', 'muted'), draw = () => { hint.textContent = Accounts[s.value][1]; };
        s.addEventListener('change', draw); draw();
        return { box: el('label', 'field', el('span', null, 'Ausführen als'), s, hint), get value() { return s.value; } };
    }
    /** Fenster mit Suche und Tabelle zum Ankreuzen. chosen = Map aus Kennung und Eintrag. */
    function chooser(title, { cols, chosen, ok, cols: heads, name }) {
        const f = bastionDialog(title, 'pm-dialog pkg-wide'), every = el('input'), body = el('tbody'), t = el('table', 'devices pm-table', el('thead', null, el('tr', null, el('th', 'sel', every), ...heads.map(h => el('th', h.cls, h.text)))), body), error = errorLine();
        every.type = 'checkbox'; every.setAttribute('aria-label', 'Alle markieren'); t.dataset.cols = name;
        f.d.dataset.noDraft = ''; f.ok.type = 'submit';
        const boxes = () => [...body.querySelectorAll('input[type=checkbox]')].filter(b => !b.disabled && !b.closest('.cf-out, [hidden]'));
        const sync = () => { const b = boxes(), on = b.filter(x => x.checked).length; every.disabled = !b.length; every.checked = on > 0 && on === b.length; every.indeterminate = on > 0 && on < b.length; f.ok.textContent = `${bastionSay(ok)} (${chosen.size})`; };
        every.addEventListener('change', () => { const on = every.checked; for (const b of boxes()) if (b.checked !== on) { b.checked = on; b.dispatchEvent(new Event('change', { bubbles: true })); } });
        const row = (key, item, cells, disabled) => {
            const b = el('input'), tr = el('tr', disabled ? 'faded' : null, el('td', 'sel', b), ...cells);
            Object.assign(b, { type: 'checkbox', checked: chosen.has(key), disabled: !!disabled }); b.setAttribute('aria-label', 'Auswählen');
            b.addEventListener('change', () => { if (b.checked) chosen.set(key, item); else chosen.delete(key); sync(); });
            tr.addEventListener('click', e => { if (!b.disabled && !e.target.closest('input, a, button, select')) { b.checked = !b.checked; b.dispatchEvent(new Event('change', { bubbles: true })); } });
            return tr;
        };
        const show = (rows, none) => { body.replaceChildren(...rows); if (!rows.length) { const td = el('td', 'empty-row', none); td.colSpan = heads.length + 1; body.append(el('tr', null, td)); } sync(); };
        const scroll = el('div', 'table-scroll', t); scroll.dataset.noFit = '';
        return { f, scroll, error, row, show, sync };
    }

    // ---------- Pakete aussuchen ----------
    /**
     * Fenster mit dem Katalog. Es bleibt offen, bis alles beisammen ist: Jede Zeile hat ihren eigenen Knopf und zeigt danach, dass das Paket dabei ist.
     * there = Kennungen, die es in der Liste schon gibt. add und remove bekommen ein Paket { id, name, package, versions }.
     */
    function pick(title, [verb, done], there, add, remove, assignments = null) {
        if (Own) { own.pick(title, [verb, done], there, add, remove, assignments); return; }
        const f = bastionDialog(title, 'pm-dialog pkg-wide'), body = el('tbody'), t = el('table', 'devices pm-table pkg-pick', el('thead', null, el('tr', null, ...['Paket', System ? 'Verfügbar für' : Brew ? 'Beschreibung' : 'Hersteller', 'Neueste Version', 'Auswahl'].map(h => el('th', null, h)))), body), scroll = el('div', 'table-scroll', t), fresh = new Set();
        const within = select(JSON.parse(root.dataset.within), 'all'), { box, q } = finder('Suchen …'), info = el('p', 'muted fine');
        within.setAttribute('aria-label', 'Suchen in'); within.dataset.noDraft = within.dataset.noDirty = ''; t.dataset.cols = 'packages-pick'; scroll.dataset.noFit = ''; t.dataset.filter = 'own'; f.d.dataset.noDraft = '';
        f.content.append(el('div', 'pkg-bar', within, box), scroll, info);
        const foot = bastionPaging.footerAfter(scroll, 'packages-pick', () => load());
        f.ok.textContent = 'Fertig'; f.ok.type = 'submit'; f.cancel.remove();
        let last = 0, slow = false;
        async function load() {
            const mine = ++last, r = await get('Catalog', { source, q: q.value.trim(), within: within.value, page: foot.page, size: foot.size });
            if (!r || mine !== last) return;
            foot.show(r.total); slow = !r.state.count;
            info.textContent = r.problem ?? ''; info.hidden = !r.problem;
            body.replaceChildren(...r.rows.map(p => {
                const what = System ? p.systems.join(', ') : Brew ? p.description : p.publisher, b = button('', 'small', () => {
                    if (fresh.has(p.id)) { fresh.delete(p.id); there.delete(p.id); remove(p); } else { fresh.add(p.id); there.add(p.id); add(p); }
                    draw();
                });
                const draw = () => {
                    const on = there.has(p.id);
                    b.className = 'button small pkg-assign' + (on ? ' on' : ''); b.replaceChildren(icon(on ? Icons.tick : Icons.plus), el('span', null, on ? done : verb));
                    b.disabled = on && !fresh.has(p.id); b.dataset.tip = !on ? '' : fresh.has(p.id) ? 'Noch einmal klicken nimmt das Paket wieder heraus.' : 'Das Paket war schon in der Liste.';
                };
                draw();
                return el('tr', null, named(p.name, p.package), cell('pm-wide', what && raw('span', null, what)), cell('nowrap', p.versions[0] && raw('span', null, p.versions[0])), el('td', null, b));
            }));
            if (!r.rows.length) { const td = el('td', 'empty-row', 'Nichts passt zur Suche.'); td.colSpan = 4; body.append(el('tr', null, td)); }
        }
        const again = () => { foot.reset(); load(); };
        q.addEventListener('input', later(again, () => slow ? Slow : 300)); within.addEventListener('change', () => { if (q.value.trim()) again(); }); load(); q.focus();
        f.d.querySelector('form').addEventListener('submit', () => f.d.close());
    }
    /** Pakete, für die Geräte gerade ein Update melden. */
    async function reported(there, done) {
        const r = await get('Reported', { source });
        if (!r) return;
        const chosen = new Map(), c = chooser('Von Geräten gemeldet', { ok: 'Übernehmen', chosen, name: 'packages-reported', cols: [{ text: 'Paket' }, { text: 'Geräte', cls: 'num' }] }), { box, q } = finder('Paket suchen …');
        c.f.content.append(el('p', 'muted', 'Pakete, für die Geräte gerade ein Update melden, auch wenn sie nicht im Katalog stehen.'), box, c.scroll, c.error);
        const draw = () => c.show(r.rows.filter(p => finds(`${p.name}\n${p.package}`, q.value)).map(p => c.row(p.id, p, [named(p.name, p.package), el('td', 'num', String(p.devices))], there.has(p.id))), r.rows.length ? 'Nichts passt zur Suche.' : 'Kein Gerät meldet gerade ein Update.');
        q.addEventListener('input', draw); draw();
        c.f.d.querySelector('form').addEventListener('submit', () => { if (!chosen.size) { say(c.error, 'Bitte mindestens ein Paket auswählen.'); return; } c.f.d.close(); done([...chosen.values()]); });
    }
    /** Lädt alle Versionen eines Pakets in eine Auswahl, sobald jemand darauf zeigt. */
    function versionsOf(s, id, first) {
        let asked = false;
        const load = async () => {
            if (asked) return;
            asked = true;
            // Nicht über quietly(): Das holt nichts, solange jemand gerade klickt oder ein Fenster offen ist.
            const r = await window.bastionDom.call(kit.url('Versions', { package: id })).catch(() => null);
            if (!r?.versions?.length) { asked = false; return; }
            const old = s.value, there = new Set([...s.options].map(o => o.value));
            for (const v of r.versions) if (!there.has(v)) s.add(new Option(v, v));
            if (first) first(r.versions);
            s.value = old;
        };
        s.translate = false;
        return load;
    }

    // ---------- Ausnahme ----------
    /** e = vorhandene Ausnahme oder Vorgabe mit packages: [{ id, name }]. */
    async function exception(e = {}, done) {
        const o = await get('Exceptions', { source });
        if (!o) return;
        const f = bastionDialog(e.id ? 'Ausnahme bearbeiten' : 'Ausnahme hinzufügen', 'pm-dialog'), error = errorLine(), chosen = new Map((e.packages ?? []).map(p => [p.id, p])), chips = el('div', 'pkg-devs');
        const reason = input(e.reason ?? '', { lines: 2, max: 1000 }), scope = select([['global', 'Global (alle Geräte)'], ['customer', 'Bestimmter Kunde'], ['assignment', 'Bestimmte Zuweisung']], e.scope ?? 'global');
        const customer = select([['', 'Kunde wählen …'], ...o.customers.map(c => [c.id, c.name])], e.customerId ?? ''), target = select([['', 'Zuweisung wählen …'], ...o.targets.map(t => [t.id, t.name + (t.active ? '' : ` (${bastionSay('inaktiv')})`)])], e.assignmentId ?? '');
        for (const s of [customer, target]) { s.dataset.search = ''; s.translate = false; }
        reason.translate = false;
        const customerField = field('Kunde', customer), targetField = field('Zuweisung', target), add = list => { for (const p of list) chosen.set(p.id, p); draw(); };
        const from = [withIcon(button(Own ? 'Pakete wählen' : 'Aus dem Katalog', 'secondary small', () => pick('Pakete auswählen', ['Auswählen', 'Ausgewählt'], new Set(chosen.keys()), p => add([p]), p => { chosen.delete(p.id); draw(); })), Icons.cube), !Own && withIcon(button('Von Geräten gemeldet', 'secondary small', () => reported(new Set(chosen.keys()), add)), Icons.pc)];
        f.content.append(el('div', 'notice info-box', 'Bastion installiert und aktualisiert diese Pakete nicht mehr, auch nicht von Hand oder im Kiosk. Sie zählen nicht als ausstehend.'), el('div', 'field', el('span', null, 'Pakete'), !e.id && el('div', 'pkg-bar', ...from), chips), field('Grund (optional)', reason), field('Geltungsbereich', scope), customerField, targetField, error);
        f.ok.textContent = e.id ? 'Speichern' : 'Hinzufügen'; f.ok.type = 'submit';
        function draw() {
            chips.replaceChildren(...[...chosen.values()].map(p => chip(p.name, e.id ? null : () => { chosen.delete(p.id); draw(); }, p.id)));
            if (!chosen.size) chips.append(el('span', 'muted fine', 'Noch kein Paket ausgewählt.'));
            customerField.hidden = scope.value !== 'customer'; targetField.hidden = scope.value !== 'assignment';
            f.ok.disabled = !chosen.size || scope.value === 'customer' && !customer.value || scope.value === 'assignment' && !target.value;
        }
        f.d.addEventListener('change', draw); draw();
        f.d.querySelector('form').addEventListener('submit', async () => {
            f.ok.disabled = true;
            const r = await post('SaveException', { exception: e.id, items: e.id ? null : JSON.stringify([...chosen.values()].map(p => ({ id: p.id, name: p.name }))), reason: reason.value, scope: scope.value, target: scope.value === 'customer' ? customer.value : scope.value === 'assignment' ? target.value : null });
            draw();
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
    }
    function chip(text, remove, tip) {
        const c = el('span', 'chip', raw('span', null, text));
        if (tip) c.title = tip;
        if (remove) { const b = el('button', null, icon(Icons.close)); b.type = 'button'; b.setAttribute('aria-label', 'Entfernen'); b.addEventListener('click', remove); c.append(b); }
        return c;
    }

    // ---------- Katalog ----------
    function catalog() {
        const refresh = document.querySelectorAll('[data-pk-refresh]'); let soon = 0;
        const Key = 'bastion.pk.devices.' + source, MaxChips = 8, bar = $('[data-pk-devices]'), where = $('[data-pk-in]'), state = $('[data-pk-state]'), t = $('table.pm-table'), body = t.tBodies[0], picked = new Map();
        let devices = null, rows = null, total = 0, sort = '', problem = null, feed = null, last = 0;
        const cols = {};

        // ---- Geräte ----
        /** Warum sich das Gerät nicht wählen lässt. Fehlt die Paketverwaltung nur, richtet der Agent sie vor der Installation ein. */
        const barred = d => !d.canInstall ? 'Keine Berechtigung' : d.has === false && !d.setup ? d.note : '';
        const keep = () => { try { sessionStorage.setItem(Key, [...picked.keys()].join(',')); } catch { /* dann gilt die Auswahl nur auf dieser Seite */ } };
        async function loadDevices() {
            const r = await get('Devices', { source });
            if (!r) return;
            const first = devices === null; devices = r.rows;
            let ids = [...picked.keys()];
            if (first) { ids = (asked.get('device') ?? '').split(',').filter(Boolean); if (!ids.length) try { ids = (sessionStorage.getItem(Key) ?? '').split(',').filter(Boolean); } catch { /* siehe oben */ } }
            picked.clear();
            for (const d of devices) if (ids.includes(d.id) && !barred(d)) picked.set(d.id, d);
            drawDevices();
        }
        function drawDevices() {
            if (!bar) return;
            const list = [...picked.values()], n = list.length;
            bar.replaceChildren(...[el('span', 'pkg-cap', 'Geräte'),
                ...n ? list.slice(0, MaxChips).map(d => { const drop = () => { picked.delete(d.id); changed(); }, c = chip(d.name, drop); menu(c, d.name, () => [[[Icons.pc, 'Gerät öffnen', () => { location.href = `/devices/${d.id}`; }]], [[Icons.close, 'Aus der Auswahl entfernen', drop]]]); return c; }) : [el('span', 'muted', devices && !devices.length ? 'Noch kein Gerät mit dieser Paketverwaltung.' : 'Noch keins gewählt. Zum Installieren zuerst Geräte auswählen.')],
                n > MaxChips && el('span', 'muted fine', `und ${n - MaxChips} weitere`), withIcon(button('Geräte wählen', (n ? 'secondary ' : '') + 'small', chooseDevices), Icons.pc), n > 0 && live, el('span', 'remote-spacer'), n > 0 && el('span', 'badge ok', n === 1 ? '1 Gerät ausgewählt' : `${n} Geräte ausgewählt`)].filter(Boolean));
            if (devices && !devices.length) bar.querySelector('.button').disabled = true;
        }
        const changed = () => { keep(); drawDevices(); draw(); load(); };
        /** Fragt die gewählten Geräte jetzt, was installiert ist. Die Antwort ersetzt den gespeicherten Stand. */
        const live = withIcon(button('Live abfragen', 'secondary small', async () => {
            live.disabled = true;
            try { if (await act('Live', { source, devices: [...picked.keys()].join(',') })) load(); } finally { live.disabled = false; }
        }), Icons.again);
        live.dataset.tip = 'Fragt die gewählten Geräte jetzt, was installiert ist. Sonst gilt der Stand aus dem Inventar.';
        function chooseDevices() {
            const chosen = new Map(picked), c = chooser('Geräte wählen', { ok: 'Übernehmen', chosen, name: 'packages-devices', cols: [{ text: 'Gerät' }, { text: 'Kunde' }, { text: 'System' }, { text: 'Status' }] }), { box, q } = finder('Gerät oder Kunde suchen …');
            const customer = select([['', 'Alle Kunden'], ...pairs((devices ?? []).map(d => [d.customerId, d.customer]))], ''); customer.setAttribute('aria-label', 'Kunde');
            c.f.content.append(el('div', 'pkg-bar', box, customer), c.scroll, c.error);
            const draw = () => c.show((devices ?? []).filter(d => (!customer.value || d.customerId === customer.value) && finds(`${d.name}\n${d.customer ?? ''}\n${d.os ?? ''}`, q.value)).map(d => {
                const why = barred(d), note = why || d.note;
                return c.row(d.id, d, [el('td', 'host', raw('strong', null, d.name)), cell(null, d.customer && raw('span', null, d.customer)), cell(null, d.os && raw('span', null, d.os)), el('td', null, el('span', 'badge ' + (d.online ? 'ok' : 'outline'), d.online ? 'Online' : 'Offline'), note && el('small', 'muted pm-under', note))], why);
            }), 'Nichts passt zur Suche.');
            q.addEventListener('input', draw); customer.addEventListener('change', draw); draw(); q.focus();
            c.f.d.querySelector('form').addEventListener('submit', () => { picked.clear(); for (const [k, d] of chosen) picked.set(k, d); c.f.d.close(); changed(); });
        }

        // ---- Liste ----
        const joined = (...lists) => lists.flat().filter(Boolean).join('\n');
        const query = () => ({ source, q: search.value.trim(), within: where.value, publisher: joined(filters.publisher?.value, cols.publisher), system: joined(filters.system?.value, cols.system), name: joined(cols.name), package: joined(cols.package), stand: filters.stand.value, config: filters.config.value, exception: filters.exception.value, devices: [...picked.keys()].join(',') });
        const foot = bastionPaging.footerAfter(t.closest('.table-scroll'), 'packages-catalog', () => load());
        const restart = () => { foot.reset(); load(); };
        const sorting = window.bastionSort.list({ get: () => ({ key: sort.replace('-', ''), dir: sort.startsWith('-') ? -1 : 1 }), set: (key, dir) => { sort = key ? (dir < 0 ? '-' : '') + key : ''; restart(); }, kind: () => 'text' });
        const heads = bastionFilter.columns({ table: t, cols: () => cols, label: k => t.querySelector(`[data-pk-col="${k}"]`).dataset.label, change: restart, prefix: 'pk', sort: k => k === 'system' ? undefined : sorting.menu(k === 'package' ? 'id' : k), load: async k => (await window.bastionDom.call(kit.url('Values', { ...query(), col: k }))) });
        for (const th of t.tHead.querySelectorAll('[data-pk-col]')) {
            const key = th.dataset.pkCol, text = th.textContent; th.dataset.label = text; th.dataset.col = th.dataset.sort === 'off' ? '' : th.dataset.sort;
            th.replaceChildren(th.dataset.sort === 'off' ? el('span', null, text) : sorting.button(th.dataset.sort, text), heads.button(key)); delete th.dataset.sort;
        }
        async function load() {
            const silent = kit.silent(), mine = ++last;
            if (!silent) t.classList.add('pkg-loading');
            const r = await get('Catalog', { ...query(), sort, page: foot.page, size: foot.size });
            if (mine !== last) return;
            t.classList.remove('pkg-loading');
            if (!r) return;
            ({ rows, total, problem } = r); feed = r.state; draw();
        }
        /** Solange ein Abruf läuft, zählt nur der Stand. Die Liste kommt erst danach neu, sonst springen offene Auswahlfelder. */
        async function watch() { const r = await get('Catalog', { source, size: 1 }); if (r?.state.busy) soon = setTimeout(watch, 2000); else load(); }
        function draw() {
            foot.show(total); heads.draw(rows?.length ?? 0, null); sorting.mark(t.tHead.rows[0]); countFilters();
            const none = !rows ? 'Lade …' : problem ?? (feed.count || search.value.trim() ? 'Nichts passt zur Suche.' : System ? 'Noch kein Katalog da. Er kommt von den Geräten, sobald eines mit Agent 0.96.0 oder neuer online ist.' : feed.busy ? 'Der Katalog wird gerade geladen.' : 'Hier gibt es keinen fertigen Katalog. Gib oben einen Namen ein, dann sucht Bastion über ein Gerät.');
            body.replaceChildren(...(rows ?? []).map(row));
            if (!rows?.length) body.append(empty(t, none));
            state.textContent = !feed ? '' : feed.busy ? `Der Katalog wird gerade aktualisiert: ${feed.busy}` : feed.error && feed.fetched ? `Stand vom ${when(feed.fetched)}. Der letzte Abruf hat nicht geklappt: ${feed.error}` : feed.error ? `Der Katalog ließ sich nicht laden, die Suche geht über ein Gerät. Grund: ${feed.error}` : feed.fetched ? total === 1 ? `1 Paket, Stand vom ${when(feed.fetched)}. Die Spalte „Auf den Geräten“ zählt nur die gewählten.` : `${count(total)} Pakete, Stand vom ${when(feed.fetched)}. Die Spalte „Auf den Geräten“ zählt nur die gewählten.` : '';
            for (const b of refresh) b.disabled = !!feed?.busy;
            // Das Ende eines Abrufs soll gleich zu sehen sein.
            clearTimeout(soon); if (feed?.busy) soon = setTimeout(watch, 2000);
        }
        function row(p) {
            const version = select(p.versions.length ? p.versions.map((v, i) => [i ? v : '', v]) : [['', 'Neueste']], ''), n = picked.size;
            version.setAttribute('aria-label', 'Version'); version.translate = false;
            const vcell = el('td', null, version);
            if (Windows && p.versions.length < 2) vcell.addEventListener('pointerenter', versionsOf(version, p.id, vs => { if (!p.versions.length) p.versions = vs; for (const o of [...version.options]) if (o.value === vs[0]) o.remove(); }), { once: true });
            const there = !n ? cell(null) : el('td', null, p.updates ? el('span', 'badge warn', n === 1 ? 'Update verfügbar' : p.updates === 1 ? 'Update auf 1 Gerät' : `Update auf ${p.updates} Geräten`) : null, p.updates ? ' ' : null, p.installed ? el('span', 'badge ok', n === 1 ? 'Installiert' : `Auf ${p.installed} von ${n}`) : el('span', 'muted', 'Nicht installiert'));
            const first = el('td', 'host', raw('strong', null, p.name)), marks = [p.excepted && el('span', 'badge outline', 'Ausnahme'), ...p.configs.map(c => { const b = raw('span', 'badge outline', c); b.dataset.tip = 'Steht in dieser Konfiguration'; return b; })].filter(Boolean);
            if (p.classic) { const b = el('span', 'badge warn', 'Ohne Abschottung'); b.dataset.tip = 'Dieser Snap hat vollen Zugriff auf das System. Trag beim Installieren den Parameter --classic ein.'; marks.push(b); }
            if (marks.length) first.append(el('div', 'pkg-marks', ...marks));
            const go = withIcon(button('Installieren', 'secondary small', () => install(p, version.value, version.selectedOptions[0]?.text)), Icons.load);
            if (p.excepted) { go.disabled = true; go.dataset.tip = 'Das Paket steht auf der Liste der Ausnahmen.'; } else if (!n) { go.disabled = true; go.dataset.tip = 'Zuerst oben Geräte auswählen.'; }
            const tr = el('tr', null, first, ...System ? [cell('pm-wide', p.description && raw('span', null, p.description)), cell('pm-wide', p.systems.length && raw('span', null, p.systems.join(', ')), p.origin && raw('small', 'muted pm-under', p.origin))] : Brew ? [cell('pm-wide', p.description && raw('span', null, p.description))] : [raw('td', 'mono muted', p.package), cell(null, p.publisher && raw('span', null, p.publisher))],
                Brew ? cell('nowrap', p.versions[0] && raw('span', null, p.versions[0])) : vcell, there, mayInstall && el('td', null, go));
            menu(tr, p.name, () => [[mayInstall && [Icons.load, 'Installieren', () => go.click(), go.disabled ? go.dataset.tip : ''], manage && [Icons.ban, 'Ausnahme anlegen', () => exception({ packages: [p] }, load), p.excepted ? 'Das Paket steht schon auf der Liste der Ausnahmen.' : '']],
                [[Icons.open, 'In der History ansehen', () => past(p.package)], [Icons.copy, 'Paket-ID kopieren', () => copy(p.package)]]]);
            return tr;
        }

        // ---- Installieren ----
        function install(p, version, text) {
            const list = [...picked.values()], f = bastionDialog('Paket installieren', 'pm-dialog'), error = errorLine(), who = account('system'), extra = input('', { mono: true, max: 300, placeholder: Windows ? '--locale de-DE' : '--no-install-recommends', label: 'Zusätzliche Parameter' });
            const more = el('details', 'pkg-more', el('summary', null, 'Zusätzliche Parameter'), el('div', 'field', extra), el('small', 'muted', 'Gehen unverändert an die Paketverwaltung. Bastion hebt sie nicht auf und schreibt sie in kein Protokoll.'), Given && el('small', 'muted', Given));
            const targets = el('fieldset', 'pm-group pkg-targets', el('legend', null, `Zielgeräte (${list.length})`), el('div', 'pkg-list', ...list.map(d => el('div', 'pkg-target', el('span', null, raw('strong', null, d.name), d.customer && raw('span', 'muted', ` · ${d.customer}`)), el('span', 'badge ' + (d.online ? 'ok' : 'outline'), d.online ? 'Online' : 'Offline')))), list.some(d => !d.online) && el('small', 'muted', 'Offline-Geräte installieren, sobald sie wieder da sind.'));
            f.content.append(el('div', 'pkg-what', raw('strong', null, p.name), raw('span', 'muted mono', p.package), el('span', null, 'Version: ', raw('strong', null, version || p.versions[0] || text))), el('p', null, list.length === 1 ? 'Wird auf diesem Gerät installiert:' : 'Wird auf den folgenden Geräten installiert:'), targets, who.box, root.dataset.parameters === '1' && more, error);
            f.d.dataset.noDraft = ''; f.ok.type = 'submit'; f.ok.replaceChildren(icon(Icons.load), 'Installieren');
            f.d.querySelector('form').addEventListener('submit', async () => {
                f.ok.disabled = true;
                const r = await post('Install', { package: p.id, name: p.name, devices: list.map(d => d.id).join(','), version: version || null, runAs: who.value, parameters: extra.value.trim() || null });
                f.ok.disabled = false;
                if (!r.ok) { say(error, r.message); return; }
                f.d.close(); bastionToast(r.message, 'ok', 8000);
            });
        }

        async function choices() {
            const r = await get('Choices', { source });
            if (!r) return;
            if (filters.publisher) fill('publisher', r.publishers.map(p => [p, p]));
            if (filters.system) fill('system', r.systems.map(s => [s, s]));
            fill('config', [['none', bastionSay('In keiner Konfiguration')], ...r.configs.map(c => [c.id, c.name])]);
        }
        search.addEventListener('input', later(restart, () => feed && !feed.count ? Slow : 300)); where.addEventListener('change', () => { if (search.value.trim()) restart(); });
        for (const s of Object.values(filters)) s.addEventListener('change', restart);
        $('[data-pm-reload]').addEventListener('click', () => { choices(); load(); });
        for (const b of refresh) b.addEventListener('click', async () => { b.closest('details')?.removeAttribute('open'); b.disabled = true; await act('Refresh', { source }); load(); });
        draw(); drawDevices();
        loadDevices().then(() => { choices(); load(); });
        bastionFresh.every(() => quietly(load)); bastionFresh.every(() => quietly(loadDevices), { seconds: 60 });
    }

    // ---------- Konfiguration ----------
    const Fresh = { id: '', name: '', enabled: true, auto: true, kiosk: false, kioskRemove: false, runAs: 'system', what: 'keep', tags: [], schedule: 'timed', times: ['12:00'], every: 240, fromBoot: false, once: null, missed: 'next', atBoot: false, repeat: 'daily', days: 127, day: 1, week: 0, packages: [], assignments: [] };
    const What = [['keep', 'Installieren und aktuell halten', 'Fehlt ein Paket, wird es installiert.'], ['update', 'Nur Updates', 'Aktualisiert die Pakete nur dort, wo sie schon installiert sind.'], ['all', `Alle ${Many} aktualisieren`, 'Alles, was auf dem Gerät über diese Quelle aktualisierbar ist. Ausnahmen bleiben stehen.']].filter(([v]) => !Own || v !== 'all');
    function configs() {
        const list = $('[data-pm-policies]'), form = $('[data-pm-form]');
        let rows = [], targets = [], mayParameters = false, current = null, dirty = false, draft = null, read = null, bar = () => { };
        const by = id => rows.find(c => c.id === id);
        /** Parameter können einen Lizenzschlüssel enthalten und kommen deshalb nie in den Zwischenspeicher des Browsers. */
        const safe = v => ({ ...v, packages: v.packages.map(({ parameters, ...p }) => p) });
        async function leave() {
            if (!dirty) return true;
            if (!await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) return false;
            draft?.saved(); dirty = false; return true;
        }
        async function load(open) {
            const silent = kit.silent(), was = JSON.stringify(by(current)), r = await get('Configs', { source });
            if (!r) return;
            rows = r.rows; targets = r.targets; mayParameters = r.parameters; draw();
            // Wer gerade etwas ändert, behält seine Eingaben, und eine unveränderte Konfiguration bleibt einfach stehen.
            if (silent && (dirty || current === '' || current && JSON.stringify(by(current)) === was)) return;
            const c = by(open) ?? by(current) ?? rows[0];
            if (c) show(c); else { current = null; form.replaceChildren(el('p', 'muted', manage ? 'Noch keine Konfiguration angelegt. Mit „Neue Konfiguration“ geht es los.' : 'Noch keine Konfiguration angelegt.')); }
        }
        function draw() {
            const hits = rows.filter(c => !search.value.trim() || finds([c.name, ...c.tags, ...c.assignments.map(a => a.name)].join('\n'), search.value));
            list.replaceChildren(...hits.map(c => {
                const name = raw('button', 'pm-item-name', c.name); name.type = 'button';
                const toggle = swatch(c.enabled, manage && (async on => { if (current === c.id && !await leave()) return false; const ok = await act('ToggleConfig', { config: c.id, on }); if (ok) load(current); return ok; }), 'Konfiguration aktiv');
                const under = el('div', 'pm-item-under', ...c.assignments.map(a => a.href ? link(a.href, a.name, 'plain fine') : raw('span', 'fine', a.name)));
                if (!c.assignments.length) under.append(el('span', 'muted fine', 'Keine Zuweisung'));
                const off = c.assignments.length > 0 && c.assignments.every(a => !a.active);
                const item = el('div', 'pm-item' + (c.id === current ? ' active' : '') + (c.enabled ? '' : ' off'), el('div', 'pm-item-top', name, toggle), under, el('small', 'muted', c.text), el('div', 'pm-item-marks', ...c.tags.map(x => raw('span', 'tag', x)), ...c.extras.map(x => el('span', 'badge outline', x.text)), el('span', 'badge outline', !c.enabled ? 'Ausgeschaltet' : c.devices === 1 ? 'gilt für 1 Gerät' : `gilt für ${c.devices} Geräte`), off && el('span', 'badge warn', 'Regel inaktiv')));
                item.addEventListener('click', async e => { if (!e.target.closest('a, label, input') && c.id !== current && await leave()) show(c); });
                if (!Own) item.dataset.share = 'programs:' + c.id;
                menu(item, c.name, () => [[[Icons.pen, manage ? 'Bearbeiten' : 'Ansehen', async () => { if (c.id !== current && await leave()) show(c); }], [Icons.open, 'In der History ansehen', () => { location.href = `${Page}?source=${encodeURIComponent(source)}&tab=history&config=${c.id}`; }]],
                    [manage && [Icons.power, c.enabled ? 'Ausschalten' : 'Einschalten', () => toggle.input.click()], manage && [Icons.copy, 'Duplizieren', async () => { if (await leave()) show({ ...structuredClone(c), id: '', enabled: false, name: `${c.name} (${bastionSay('Kopie')})`.slice(0, 100) }); }]],
                    [manage && [Icons.bin, 'Löschen', () => removeConfig(c), '', true]]]);
                return item;
            }));
            if (!hits.length) list.append(el('p', 'muted', rows.length ? 'Nichts passt zur Suche.' : 'Noch keine Konfiguration angelegt.'));
        }
        const group = (title, ...kids) => el('fieldset', 'pm-group', el('legend', null, title), ...kids);

        async function removeConfig(c) {
            if (!await bastionConfirm((c.devices === 1 ? 'Sie gilt zurzeit für 1 Gerät. ' : `Sie gilt zurzeit für ${c.devices} Geräte. `) + 'Installierte Programme bleiben dort, Bastion hält sie aber nicht mehr aktuell.', { title: `Konfiguration „${c.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
            const open = c.id === current;
            if (open) { draft?.saved(); dirty = false; }
            if (!await act('DeleteConfig', { config: c.id })) return;
            if (open) { current = null; window.history.replaceState(null, '', `${Page}?source=${encodeURIComponent(source)}&tab=configs`); load(); } else { rows.splice(rows.indexOf(c), 1); draw(); }
        }

        function show(c) {
            current = c.id; dirty = false; draw();
            window.history.replaceState(null, '', `${Page}?source=${encodeURIComponent(source)}&tab=configs${c.id ? `&open=${c.id}` : ''}`);
            build(c);
            const base = safe(read());
            draft = manage ? window.bastionDraft({ key: `${Page}#${source}#${c.id || 'neu'}`, base, isDirty: () => dirty, read: () => safe(read()), before: form.firstChild, apply(d) { build({ ...c, ...d, packages: d.packages.map(p => ({ ...p, parameters: c.packages.find(x => x.id === p.id)?.parameters ?? '' })) }); dirty = true; bar(); } }) : null;
            draft?.offer();
        }

        function build(c) {
            let start = '';
            const change = () => { dirty = JSON.stringify(read()) !== start; draft?.changed(); sync(); bar(); };
            const on = swatch(c.enabled, () => true, 'Konfiguration aktiv'), name = input(c.name, { max: 100 }); name.translate = false; name.required = true;

            // ---- Zuweisungen ----
            const chosen = c.assignments.map(a => ({ ...a })), chips = el('div', 'pm-assignments'), add = select([]);
            add.dataset.search = ''; add.setAttribute('aria-label', 'Zuweisung hinzufügen');
            function drawChips() {
                chips.replaceChildren(...chosen.map(a => el('div', 'pm-assignment', a.href ? link(a.href, a.name) : raw('span', null, a.name), !a.active && el('span', 'badge warn', 'Regel inaktiv'), manage && iconButton(Icons.close, 'Entfernen', () => { chosen.splice(chosen.indexOf(a), 1); drawChips(); change(); }))));
                if (!chosen.length) chips.append(el('p', 'muted fine', 'Noch keine Zuweisung. Ohne gilt die Konfiguration für kein Gerät.'));
                add.replaceChildren(new Option(bastionSay('Zuweisung hinzufügen …'), ''), ...targets.filter(t => !chosen.some(a => a.id === t.id)).map(t => new Option([t.name, !t.active && `(${bastionSay('inaktiv')})`].filter(Boolean).join(' '), t.id)));
                add.value = '';
            }
            add.addEventListener('change', e => { e.stopPropagation(); const t = targets.find(x => x.id === add.value); if (!t) return; chosen.push({ ...t }); drawChips(); change(); });
            const make = el('a', 'button secondary small', 'Neue Zuweisung anlegen'); make.href = '/assignments?new=1';

            // ---- Verteilung ----
            const auto = check('Automatisch verteilen', c.auto, null, 'Bastion installiert nach dem Zeitplan darunter.'), kiosk = check('Im Kiosk anbieten', c.kiosk, null, 'Benutzer installieren die Pakete selbst im Agent-Fenster, ohne Administrator-Rechte.'), remove = check('Deinstallieren erlauben', c.kioskRemove, null, 'Benutzer dürfen die Pakete im Kiosk auch wieder entfernen.');
            const removeBox = el('div', 'pm-sub', remove), who = account(c.runAs);
            const schedule = bastionSchedule(c, { kinds: ['timed', 'every', 'once', 'none'], hints: { none: 'Dann läuft die Konfiguration nur beim Systemstart.' }, maxTimes: 12, readOnly: !manage, change, boot: { hint: 'Zusätzlich zum Zeitplan, etwa fünf Minuten nach dem Hochfahren.' }, late: { hint: 'War das Gerät aus, läuft die Konfiguration, sobald es wieder da ist.' } });
            const plan = group('Zeitplan', schedule.box);

            // ---- Pakete ----
            const what = el('div', 'pm-choices', ...What.map(([v, t, h]) => { const r = el('input'); Object.assign(r, { type: 'radio', name: 'what', value: v, checked: v === c.what }); return el('label', 'pm-choice', r, el('span', null, el('strong', null, t), el('small', 'muted', h))); }));
            const modes = Brew ? null : el('div', 'pm-choices pkg-modes', ...[['latest', 'Immer neueste Version', Own ? 'Bastion nimmt die neueste freigegebene Version.' : 'Bastion nimmt, was die Paketquelle gerade anbietet.'], ['fixed', 'Ausgewählte Version', 'Die Version steht je Paket in der Liste. Bastion geht nicht darüber hinaus.']].map(([v, t, h]) => { const r = el('input'); Object.assign(r, { type: 'radio', name: 'mode', value: v, checked: (v === 'fixed') === c.packages.some(p => p.version) }); return el('label', 'pm-choice', r, el('span', null, el('strong', null, t), el('small', 'muted', h))); }));
            const fixed = () => modes?.querySelector('input:checked').value === 'fixed';
            modes?.addEventListener('change', () => { if (fixed()) for (const p of items.filter(p => !isSet(p))) p.version ||= p.versions?.[0] ?? ''; drawPackages(); });
            const kind = () => what.querySelector('input:checked').value, items = c.packages.map(p => ({ ...p })), { box: findBox, q } = finder('Pakete durchsuchen …');
            const body = el('tbody'), t = el('table', 'devices pm-table pkg-table', el('thead', null, el('tr', null, manage && el('th', 'sel'), el('th', null, 'Paket'), !Brew && el('th', null, 'Version'), el('th', null, 'Parameter'), Windows && el('th', null, 'Installiert als'), manage && el('th'))), body), scroll = el('div', 'table-scroll', t);
            t.dataset.cols = 'packages-config' + (Windows ? '' : Brew ? '-brew' : '-system'); scroll.dataset.noFit = ''; if (manage) t.tHead.rows[0].lastChild.dataset.filter = 'off';
            const more = withIcon(button('Pakete zuweisen', 'secondary', () => pick('Pakete zuweisen', ['Zuweisen', 'Zugewiesen'], new Set(items.map(p => p.id)), p => { items.push({ id: p.id, package: p.package, name: p.name, version: fixed() ? p.versions[0] ?? '' : '', parameters: '', installedAs: '', versions: p.versions }); drawPackages(); change(); }, p => { items.splice(items.findIndex(x => x.id === p.id), 1); drawPackages(); change(); }, chosen.map(a => a.id))), Icons.plus);
            const bulk = manage ? bastionBulk(t, { one: 'Paket', many: 'Pakete', take: true, final: false, text: () => 'Auf den Geräten bleiben die Programme installiert. Die Änderung gilt erst nach dem Speichern.', remove: async p => { items.splice(items.indexOf(p), 1); return { ok: true, message: 'Entfernt.' }; }, done: () => { drawPackages(); change(); } }) : null;
            // Mehrere Programme auf einmal. Welche davon über diese Quelle gehen, steht dabei.
            const isSet = p => p.id.startsWith('set:');
            const addSet = manage && button('Softwarepaket hinzufügen', 'secondary', e => {
                const at = e.currentTarget.getBoundingClientRect(), free = (known.sets ?? []).filter(s => !items.some(p => p.id === s.id));
                if (!free.length) { bastionToast(known.sets?.length ? 'Alle Softwarepakete sind schon dabei.' : 'Es gibt noch kein Softwarepaket. Anlegen kannst du es links unter „Softwarepakete“.', 'warn'); return; }
                const { item } = window.bastionMenu;
                window.bastionMenu(at.left, at.bottom + 4, 'Softwarepaket hinzufügen', [free.map(s => item(s.id, Icons.cube, s.name)).join('')], id => { const s = free.find(x => x.id === id); items.push({ id: s.id, name: s.name, package: s.package, version: '', parameters: '', installedAs: '' }); drawPackages(); change(); });
            });
            const drop = p => { items.splice(items.indexOf(p), 1); drawPackages(); change(); };
            function drawPackages() {
                body.replaceChildren(...items.map(p => {
                    if (isSet(p)) {
                        const wide = el('td', 'muted', 'Neueste Version, ohne Parameter'), href = `/patch-management/software-sets?open=${p.id.slice(4)}`;
                        wide.colSpan = t.tHead.rows[0].cells.length - 1 - (manage ? 2 : 0);
                        const tr = el('tr', null, bulk && bulk.cell(p.id, p.name, p), named(p.name, p.package), wide, manage && el('td', 'asg-actions', iconButton(Icons.bin, 'Entfernen', () => drop(p), 'danger')));
                        menu(tr, p.name, () => [[[Icons.cube, 'Softwarepaket ansehen', async () => { if (await leave()) location.href = href; }]], [manage && [Icons.bin, 'Entfernen', () => drop(p), '', true]]]);
                        tr.hidden = !!q.value.trim() && !finds(p.name, q.value);
                        return tr;
                    }
                    const version = select([['', 'Neueste'], ...[...new Set([...(p.versions ?? []), p.version].filter(Boolean))].map(v => [v, v])], p.version), vcell = el('td', null, fixed() ? version : el('span', 'muted', 'Immer neueste')), extra = input(p.parameters, { mono: true, max: Own ? 4000 : 300, placeholder: bastionSay(Own ? 'wie im Paket' : 'optional'), label: 'Parameter' }), as = input(p.installedAs, { max: 200, placeholder: bastionSay(Own ? 'wie im Paket' : 'wie Paketname'), label: 'Installiert als' });
                    version.setAttribute('aria-label', 'Version');
                    if (!(p.versions?.length > 1)) {
                        const fetch = versionsOf(version, p.id, vs => { p.versions = vs; });
                        // Wer auf eine feste Version umstellt, sieht gleich die neueste ausgewählt.
                        if (fixed() && !p.version) fetch().then(() => { if (!p.version && p.versions?.length && fixed()) { p.version = version.value = p.versions[0]; change(); } }); else vcell.addEventListener('pointerenter', fetch, { once: true });
                    }
                    version.addEventListener('change', () => { p.version = version.value; }); extra.addEventListener('input', () => { p.parameters = extra.value; }); as.addEventListener('input', () => { p.installedAs = as.value; });
                    extra.translate = as.translate = false; extra.disabled = !manage || !mayParameters; extra.dataset.noDraft = '';
                    if (!mayParameters) extra.dataset.tip = 'Parameter ändern darf nur, wer auch die Remote-Shell öffnen darf.';
                    as.dataset.tip = 'Ist das Programm schon auf anderem Weg da, erkennt Bastion es an diesem Namen und installiert es nicht doppelt. Sterne stehen für beliebigen Text.';
                    const tr = el('tr', null, bulk && bulk.cell(p.id, p.name, p), named(p.name, p.package), !Brew && vcell, el('td', null, extra), Windows && el('td', null, as), manage && el('td', 'asg-actions', iconButton(Icons.bin, 'Entfernen', () => drop(p), 'danger')));
                    menu(tr, p.name, () => [[[Icons.open, 'In der History ansehen', async () => { if (await leave()) past(Own ? p.name : p.package); }], Own ? [Icons.cube, 'Paket ansehen', async () => { if (await leave()) location.href = `${Page}?source=own&open=${encodeURIComponent(p.id)}`; }] : [Icons.copy, 'Paket-ID kopieren', () => copy(p.package)]], [manage && [Icons.bin, 'Entfernen', () => drop(p), '', true]]]);
                    tr.hidden = !!q.value.trim() && !finds(`${p.name}\n${p.package}`, q.value);
                    return tr;
                }));
                if (!items.length) { const td = el('td', 'empty-row', 'Noch kein Paket. Mit „Pakete zuweisen“ geht es los.'); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
                bulk?.sync();
            }
            q.addEventListener('input', e => { e.stopPropagation(); drawPackages(); }); findBox.addEventListener('change', e => e.stopPropagation());
            const packagesBox = el('div', 'pm-stack', modes, el('div', 'pkg-bar', findBox, manage && more, addSet), scroll, el('small', 'muted', Own ? '„Neueste“ ist immer die neueste freigegebene Version. Eigene Parameter ersetzen hier die aus dem Paket, Platzhalter für eigene Felder gehen auch hier.' : 'Parameter gehen unverändert an die Paketverwaltung. Bastion schreibt sie in kein Protokoll und merkt sich ungespeicherte nicht im Browser.'), Given && el('small', 'muted', Given));

            const allBox = what.querySelector('[value=all]');
            function sync() {
                plan.hidden = !auto.input.checked; removeBox.hidden = !kiosk.input.checked; packagesBox.hidden = kind() === 'all';
                // Im Kiosk stehen einzelne Programme, „alle“ gibt es dort nicht. Ohne Verteilen geht es nur um den Kiosk.
                what.hidden = !auto.input.checked; if (allBox) allBox.disabled = !manage || kiosk.input.checked;
                if (kind() === 'all' && kiosk.input.checked) { what.querySelector('[value=update]').checked = true; packagesBox.hidden = false; }
                kiosk.input.disabled = !manage; schedule.sync();
            }
            read = () => ({ enabled: on.input.checked, name: name.value, assignments: chosen.map(a => ({ ...a })), auto: auto.input.checked, kiosk: kiosk.input.checked, kioskRemove: kiosk.input.checked && remove.input.checked, runAs: who.value, what: kind(), tags: [...tags], ...schedule.read(), packages: items.map(p => ({ id: p.id, package: p.package, name: p.name, version: fixed() ? p.version : '', parameters: p.parameters, installedAs: p.installedAs })) });

            // ---- Tags ----
            const tags = [...c.tags], tagChips = el('div', 'pkg-devs'), tagInput = input('', { max: 40, placeholder: 'Tag eingeben, Enter zum Hinzufügen', label: 'Neues Tag' });
            const drawTags = () => { tagChips.replaceChildren(...tags.map(x => { const b = chip(x, manage ? () => { tags.splice(tags.indexOf(x), 1); drawTags(); change(); } : null); b.classList.add('tag'); return b; })); tagChips.hidden = !tags.length; };
            const addTags = () => { const found = tagInput.value.split(/[,;]/).map(x => x.trim()).filter(x => x && !tags.some(y => y.toLowerCase() === x.toLowerCase())); tagInput.value = ''; if (!found.length) return; tags.push(...new Set(found)); drawTags(); change(); };
            tagInput.translate = false; tagInput.dataset.noDraft = '';
            tagInput.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); addTags(); } }); tagInput.addEventListener('change', e => e.stopPropagation()); tagInput.addEventListener('blur', addTags); drawTags();
            window.bastionTags.suggest(tagInput, { taken: () => tags, pick: x => { tagInput.value = x; addTags(); tagInput.focus(); } });
            const error = errorLine(), save = button('Speichern', '', send), undo = button('Verwerfen', 'secondary', async () => { if (await leave()) { if (c.id) show(by(c.id)); else { current = null; load(); } } }), gone = c.id && button('Löschen', 'secondary danger-text', () => removeConfig(c));
            async function send() {
                const bad = [...form.querySelectorAll('input')].find(i => !i.closest('[hidden]') && !i.checkValidity());
                if (bad) { bad.reportValidity(); return; }
                const v = read();
                save.disabled = true;
                const r = await post('SaveConfig', { config: c.id || null, source, ...v, assignments: v.assignments.map(a => a.id).join(',') || 'none', times: v.times.join(','), tags: v.tags.join(',') || 'none', packages: v.what === 'all' ? '[]' : JSON.stringify(v.packages) });
                save.disabled = false;
                if (!r.ok) { say(error, r.message); return; }
                draft?.saved(); dirty = false; bastionToast(r.message, 'ok'); load(r.id);
            }
            const main = el('div', 'pm-body',
                el('div', 'pm-active', on, el('span', null, el('strong', null, 'Konfiguration aktiv'), el('small', 'muted', 'Treffen mehrere Konfigurationen ein Gerät, gelten alle zusammen.'))), field('Name', name, 'Mit diesem Namen steht die Gruppe auch im Kiosk.'),
                (manage || c.assignments.some(a => a.name)) && el('div', 'field', el('span', null, 'Zuweisungen'), chips, manage && el('div', 'pm-add', add, make)),
                group('Verteilung', el('div', 'pkg-two', auto, el('div', 'pm-stack', kiosk, removeBox)), who.box), plan, group('Programmpakete', what, packagesBox), (manage || tags.length > 0) && group('Tags', tagChips, manage && tagInput, manage && el('small', 'muted', 'Zum Ordnen und Suchen. Für welche Geräte die Konfiguration gilt, sagen nur die Zuweisungen.')), error);
            form.replaceChildren(main);
            if (manage) form.append(el('div', 'pm-foot', gone, el('span', 'remote-spacer'), undo, save));
            drawChips(); drawPackages(); sync();
            if (!manage) for (const x of main.querySelectorAll('input, select, button')) x.disabled = true;
            start = JSON.stringify(read());
            bar = () => { undo.hidden = !dirty && !!c.id; save.disabled = !dirty && !!c.id; };
            main.addEventListener('input', change); main.addEventListener('change', change);
            bar();
        }
        search.addEventListener('input', draw);
        $('[data-pm-new]')?.addEventListener('click', async () => { if (!await leave()) return; show(structuredClone(Fresh)); form.querySelector('.field input')?.focus(); });
        load(asked.get('open'));
        bastionFresh.every(() => quietly(load));
    }

    // ---------- Ausnahmen ----------
    function exceptions() {
        const bulk = manage ? bastionBulk($('table.pm-table'), { one: 'Ausnahme', many: 'Ausnahmen', text: () => 'Danach gelten für diese Pakete wieder die Konfigurationen.', done: () => t.reload(), remove: e => post('DeleteException', { exception: e.id }) }) : null;
        async function remove(e) {
            if (await bastionConfirm('Danach gelten für das Paket wieder die Konfigurationen.', { title: `Ausnahme für „${e.name}“ löschen?`, ok: 'Löschen', danger: true }) && await act('DeleteException', { exception: e.id })) t.reload();
        }
        const edit = e => exception({ ...e, packages: [{ id: e.package, name: e.name }] }, t.reload);
        const t = table('packages-exceptions', {
            none: 'Noch keine Ausnahme angelegt.', match: e => !search.value.trim() || finds(`${e.name}\n${e.bare}\n${e.reason}\n${e.for}`, search.value),
            load: async () => (await get('Exceptions', { source }))?.rows ?? null,
            row(e) {
                const name = manage ? raw('button', 'link-button pm-name', e.name) : raw('strong', null, e.name);
                if (manage) { name.type = 'button'; name.addEventListener('click', () => edit(e)); }
                const at = el('td', 'nowrap', when(e.created).split(',')[0]); at.dataset.sort = e.created;
                const tr = el('tr', null, bulk && bulk.cell(e.id, e.name, e), el('td', 'host', name), raw('td', 'mono muted', e.bare), el('td', null, el('span', 'badge outline', e.scopeText), e.for && raw('small', 'muted pm-under', e.for)), cell('pm-wide', e.reason && raw('span', null, e.reason)), raw('td', null, e.createdBy), at,
                    manage && el('td', 'asg-actions', iconButton(Icons.pen, 'Bearbeiten', () => edit(e)), iconButton(Icons.bin, 'Löschen', () => remove(e), 'danger')));
                menu(tr, e.name, () => [[manage && [Icons.pen, 'Bearbeiten', () => edit(e)]], [[Icons.open, 'In der History ansehen', () => past(e.bare)], [Icons.copy, 'Paket-ID kopieren', () => copy(e.bare)]], [manage && [Icons.bin, 'Löschen', () => remove(e), '', true]]]);
                if (manage) { tr.dataset.rowDetails = ''; tr.addEventListener('click', x => { if (!x.target.closest('a, button, input, label')) edit(e); }); }
                return tr;
            },
            after: () => bulk?.sync(),
        });
        $('[data-pm-new]')?.addEventListener('click', () => exception({}, t.reload));
    }

    // ---------- History ----------
    function history() {
        const from = $('[data-pm-from]'), to = $('[data-pm-to]'), skipped = $('[data-pk-skipped]'), within = $('[data-pk-in]'), Cls = { ok: 'ok', reboot: 'warn', failed: 'bad', running: 'info', waiting: 'outline', undelivered: 'warn', skipped: 'outline', blocked: 'bad' };
        const day = back => { const d = new Date(Date.now() - back * 864e5); return new Date(d.getTime() - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 10); };
        from.value = day(30); to.value = day(0);
        for (const k of ['state', 'config', 'kind']) if (asked.get(k)) filters[k].value = asked.get(k);
        if (asked.get('q')) search.value = asked.get('q');
        const open = asked.get('device');
        let more = false, shown = null;
        const t = table('packages-history', {
            none: 'In diesem Zeitraum ist nichts passiert.',
            match: r => has(filters.customer.value, r.customerId ?? '') && has(filters.type.value, r.type) && has(filters.customerTag.value, r.customerTags.length ? r.customerTags : ['']) && has(filters.config.value, r.config ?? '') && has(filters.state.value, r.state) && has(filters.action.value, r.action) && has(filters.kind.value, r.kind)
                && (!search.value.trim() || finds((within.value ? [within.value === 'by' && r.kind !== 'config' ? '' : r[within.value]] : [r.name, r.bare, r.device, r.customer, r.by, r.code, r.text && bastionSay(r.text)]).filter(Boolean).join('\n'), search.value)),
            async load() {
                const range = { source, from: from.value, to: to.value, skipped: skipped.checked }, r = await get('History', { ...range, device: open });
                $('[data-pm-export]').href = kit.url('Export', range);
                if (!r) return null;
                more = r.more; $('[data-pk-skipped-text]').textContent = `Übersprungene anzeigen (${count(r.skipped)})`;
                fill('customer', pairs(r.rows.map(x => [x.customerId, x.customer]))); fill('customerTag', names(r.rows.flatMap(x => x.customerTags))); fill('type', names(r.rows.map(x => x.type)).map(([v]) => [v, bastionSay(v)])); fill('config', pairs(r.rows.filter(x => x.config).map(x => [x.config, x.by])));
                return r.rows;
            },
            row(r) {
                const at = el('td', 'nowrap', when(r.at)); at.dataset.sort = r.at;
                let what = null;
                if (r.state === 'failed' || r.state === 'blocked') { what = raw('button', 'link-button pm-cause', bastionSay(r.text ?? r.stateText)); what.type = 'button'; what.dataset.tip = r.state === 'blocked' ? 'Was fehlt und wo es hingehört' : 'Ursache und Protokoll'; what.addEventListener('click', e => { e.stopPropagation(); details(r); }); } else if (r.text) what = el('span', null, r.text);
                const by = r.kind === 'config' ? window.bastionMay('updates.view.catalog') ? link(`${Page}?source=${encodeURIComponent(source)}&tab=configs&open=${r.config}`, r.by) : raw('span', null, r.by) : raw('span', null, r.by), name = named(r.name, r.bare); name.dataset.filter = r.name;
                const tr = el('tr', r.state === 'skipped' ? 'faded' : null, at, cell(null, r.customer && raw('span', null, r.customer)), el('td', 'host', link(`/devices/${r.agent}?tab=updates`, r.device, 'host-link'), el('small', 'muted pm-under', r.type)), el('td', null, by, r.occasion && el('small', 'muted pm-under', r.occasion)), name, cell('nowrap', r.version && raw('span', null, r.version)),
                    el('td', null, el('span', 'badge ' + Cls[r.state], r.stateText)), cell('pm-wide', what, r.code && raw('small', 'muted mono pm-under', r.code)), r.state === 'skipped' ? cell(null) : el('td', null, r.actionText));
                tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) details(r); });
                menu(tr, r.name, () => [[[Icons.glass, 'Einzelheiten', () => details(r)], [Icons.pc, 'Gerät öffnen', () => { location.href = `/devices/${r.agent}?tab=updates`; }], window.bastionMay('updates.view.catalog') && r.config && [Icons.pen, 'Konfiguration öffnen', () => { location.href = `${Page}?source=${encodeURIComponent(source)}&tab=configs&open=${r.config}`; }]],
                    [r.again && r.canInstall && [Icons.again, 'Jetzt noch einmal', async () => { if (await act('Again', { job: r.id })) t.reload(); }], r.state === 'waiting' && r.canInstall && [Icons.close, 'Absagen', async () => { if (await act('Cancel', { job: r.id })) t.reload(); }], manage && r.action !== 'uninstall' && [Icons.ban, 'Ausnahme anlegen', () => exception({ packages: [{ id: r.package, name: r.name }] }, t.reload)]],
                    [[Icons.copy, 'Paket-ID kopieren', () => copy(r.bare)]]]);
                return tr;
            },
            after(hits, _, rows) {
                $('[data-pm-count]').textContent = (hits.length === 1 ? '1 Eintrag' : `${count(hits.length)} Einträge`) + (more ? bastionSay(' (nur die neuesten, bitte den Zeitraum eingrenzen)') : '');
                const job = !shown && asked.get('job'), r = job && rows.find(x => x.id === job); if (r) { shown = true; details(r); }
            },
        });
        /** Welche Felder leer sind, wo sie hingehören und wann es der Zeitplan wieder versucht. */
        async function blocked(r, box, fact, foot) {
            const m = await get('OwnMissing', { job: r.id });
            if (!m || !box.isConnected) return;
            const names = m.fields.map(f => `„${f.name}“`).join(', '), fix = m.fields.find(f => f.fix)?.fix, unknown = m.fields.filter(f => !f.known);
            box.lastChild.textContent = !m.fields.length ? 'Inzwischen sind alle Felder ausgefüllt.' : unknown.length ? `Ein eigenes Feld „${unknown[0].name}“ gibt es nicht. Bitte die Parameter am Paket prüfen.` : m.fields.length === 1 ? `Das Paket braucht das Feld ${names}. Es ist weder am Gerät noch am Standort oder beim Kunden ausgefüllt.` : `Das Paket braucht die Felder ${names}. Sie sind weder am Gerät noch am Standort oder beim Kunden ausgefüllt.`;
            if (m.fields.length) fact(m.fields.length === 1 ? 'Fehlendes Feld' : 'Fehlende Felder', raw('span', null, m.fields.map(f => f.name).join(', ')));
            if (m.next) fact('Nächster Termin', el('span', null, when(m.next)));
            if (fix) { const a = link(fix.href, bastionSay(fix.text), 'button secondary'); foot.querySelector('.remote-spacer').after(a); }
        }
        async function details(r) {
            const box = el('dialog', 'modal pm-dialog pkg-wide'), close = () => box.close(), device = link(`/devices/${r.agent}?tab=updates`, r.device), facts = el('div', 'pkg-facts');
            const fact = (name, ...value) => { if (value.some(Boolean)) facts.append(el('span', 'muted', name), el('span', null, ...value)); };
            fact('Status', el('span', 'badge ' + Cls[r.state], r.stateText)); fact('Aktion', r.actionText); fact('Paket-ID', raw('span', 'mono', r.bare));
            fact('Fehlercode', r.code && raw('span', 'mono', r.code)); fact('Version', raw('span', null, r.from && r.version ? `${r.from} → ${r.version}` : r.version ?? r.from ?? ''));
            fact(r.kind === 'config' ? 'Konfiguration' : 'Angestoßen von', r.kind === 'config' && window.bastionMay('updates.view.catalog') ? link(`${Page}?source=${encodeURIComponent(source)}&tab=configs&open=${r.config}`, r.by) : raw('span', null, r.by)); fact('Anlass', r.occasion && el('span', null, r.occasion));
            fact('Ausgeführt als', r.state !== 'skipped' && el('span', null, r.runAsText)); fact('Parameter', r.custom && el('span', null, 'Ja, der Inhalt steht nicht im Protokoll')); fact('Zeitpunkt', el('span', null, when(r.at)));
            const missing = el('div', 'notice error-box', el('strong', null, 'Ein Wert fehlt, deshalb hat Bastion nichts gestartet.'), ' ', el('span', null, r.text ? bastionSay(r.text) + '.' : ''));
            const log = el('div', 'pkg-log'), body = el('div', 'modal-body', el('div', 'modal-head', el('div', null, el('h2', null, raw('span', null, r.name)), el('small', 'muted', device, r.customer ? raw('span', null, ` · ${r.customer}`) : '')), iconButton(Icons.close, 'Schließen', close)),
                el('div', 'vuln-form', r.state === 'blocked' ? missing : r.state === 'failed' ? el('div', 'notice error-box', el('strong', null, r.text ?? 'Die Ursache ist nicht bekannt.')) : r.text && el('div', 'notice info-box', r.text), r.advice && el('p', null, el('strong', null, 'Was hilft: '), el('span', null, r.advice)), facts, log));
            const actions = [manage && r.state !== 'skipped' && r.action !== 'uninstall' && button('Ausnahme anlegen', 'secondary', () => { close(); exception({ packages: [{ id: r.package, name: r.name }] }, t.reload); }), el('span', 'remote-spacer'), button('Alles kopieren', 'secondary', () => window.bastionDom.copy([`${r.name} (${r.device})`, r.text && bastionSay(r.text), ...[...facts.children].map((c, i) => i % 2 ? c.textContent + '\n' : c.textContent + ': ').join('').split('\n'), log.dataset.text].filter(Boolean).join('\n'))),
                r.state === 'waiting' && r.canInstall && button('Absagen', 'secondary danger-text', async () => { if (await act('Cancel', { job: r.id })) { close(); t.reload(); } }), r.again && r.canInstall && withIcon(button('Jetzt noch einmal', '', async b => { b.disabled = true; if (await act('Again', { job: r.id })) { close(); t.reload(); } b.disabled = false; }), Icons.again), !(r.again && r.canInstall) && button('Schließen', 'secondary', close)];
            const foot = el('div', 'modal-actions', ...actions.filter(Boolean)); body.append(foot); box.append(body); box.dataset.noDraft = '';
            box.addEventListener('close', () => box.remove()); document.body.append(box); box.showModal(); document.activeElement?.blur();
            if (r.state === 'blocked') blocked(r, missing, fact, foot);
            if (!r.logs) return;
            log.append(el('p', 'muted fine', 'Protokoll wird geladen …'));
            const found = await window.bastionInstallError.load({ agent: r.agent, job: r.error }).catch(() => null);
            log.dataset.text = found?.output ?? '';
            log.replaceChildren(...found?.output ? [el('details', 'pkg-more', el('summary', null, 'Protokoll vom Gerät'), window.bastionInstallError.logView(found.output), el('small', 'muted', 'Kennwörter und Lizenzschlüssel, die Bastion erkennt, sind ausgeblendet.'))] : [el('p', 'muted fine', 'Das Gerät hat dazu kein Protokoll geschickt.')]);
            if (found?.output) log.firstChild.open = true;
        }
        for (const x of [from, to, skipped]) x.addEventListener('change', t.reload);
        within.addEventListener('change', () => search.dispatchEvent(new Event('input')));
        for (const b of all('[data-pm-preset]')) b.addEventListener('click', () => {
            const p = b.dataset.pmPreset;
            from.value = day(p === 'today' ? 0 : p === 'week' ? 6 : 30); to.value = day(0); filters.state.value = p === 'failed' ? p : ''; filters.kind.value = p === 'kiosk' ? p : '';
            b.closest('details').open = false; t.reload();
        });
    }

    const own = Own ? window.bastionOwnPackages({ kit, page, Icons, withIcon, named, finder, chooser, exception, account, past, later, count }) : null;
    ({ catalog: own?.catalog ?? catalog, configs, exceptions, history })[root.dataset.pk]();
})();
