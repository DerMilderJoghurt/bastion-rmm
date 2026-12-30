// Die Seite „Jobs“ (ab 0.100.0): Liste mit Einzelheiten und Formular, alle Ausführungen und Neustarts. Fenster und Aufträge stehen in jobs.js, das Formular in jobs-form.js.
//   /jobs?open=Kennung            diesen Job zeigen, dazu &view=runs = seine Geräte, &view=compare = Vergleich, &edit=1 = Formular
//   /jobs?new=1                   neuer Job
(() => {
    'use strict';
    const root = document.querySelector('[data-jb]');
    if (!root) return;
    const { el, icon, button, iconButton, field, input, select, check, finds } = window.bastionDom, J = window.bastionJobs, { Icons, KindIcons, Dash, raw, link, cell, under, when, badge, status, action } = J;
    const $ = s => root.querySelector(s), search = $('[data-jb-q]'), filters = Object.fromEntries([...root.querySelectorAll('[data-jb-f]')].map(s => [s.dataset.jbF, s])), asked = new URLSearchParams(location.search);
    const has = (value, values) => window.bastionPick.has(value, values);
    const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => String(a[1]).localeCompare(String(b[1]), bastionLang.numbers, { numeric: true }));
    /** Füllt ein Filterfeld. Was schon gewählt ist, bleibt. */
    function fill(key, entries) {
        const s = filters[key], old = s.value, first = s.options[0];
        if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
        s.replaceChildren(first, ...entries.map(([v, t]) => new Option(t, v)));
        s.value = old;
    }
    const full = (t, text) => { const td = el('td', 'empty-row', text); td.colSpan = t.tHead.rows[0].cells.length; return el('tr', null, td); };
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const kindIcon = kind => el('span', 'jb-i', icon(KindIcons[kind] ?? Icons.job));
    /** Umschalter mit Anzahl. entries = [[schlüssel, text, passt(zeile)]] */
    function chipRow(entries, change) {
        const on = new Set(), box = $('[data-jb-chips]'), list = entries.map(([key, text, fits]) => { const n = el('span'), b = el('button', 'chip', text, ' ', n); b.type = 'button'; n.dataset.count = ''; b.setAttribute('aria-pressed', 'false'); b.addEventListener('click', () => { if (!on.delete(key)) on.add(key); draw(); change(); }); return { key, fits, b, n }; });
        const draw = () => { for (const c of list) { c.b.classList.toggle('active', on.has(c.key)); c.b.setAttribute('aria-pressed', on.has(c.key)); } };
        box.prepend(...list.map(c => c.b));
        return { on, count(rows) { for (const c of list) c.n.textContent = `(${rows.filter(c.fits).length})`; }, set(key) { on.add(key); draw(); } };
    }

    // ---------- Liste und Einzelheiten ----------
    function jobs() {
        const list = $('[data-jb-list]'), detail = $('[data-jb-detail]'), sort = $('[data-jb-sort]');
        const Numbers = [['total', 'Gesamt', ''], ['open', 'Ausstehend', 'info'], ['ok', 'Erfolgreich', 'ok'], ['warn', 'Warnung', 'warn'], ['bad', 'Fehlgeschlagen', 'bad'], ['expired', 'Verfallen', ''], ['cancelled', 'Abgebrochen', ''], ['skipped', 'Übersprungen', '']];
        const StateOf = { open: ['waiting', 'running'], ok: ['ok'], warn: ['warn'], bad: ['bad'], expired: ['expired'], cancelled: ['cancelled'], skipped: ['skipped'] };
        const one = root.dataset.jb === 'single';
        let rows = [], elsewhere = 0, loaded = null, current = asked.get('open'), view = ['runs', 'compare'].includes(asked.get('view')) ? asked.get('view') : 'info', choices = null, form = null, dirty = false, draft = null, may = { manage: false, run: false };
        // Filter unter „Ausführungen“ eines Jobs, gelten beim Wechsel zum nächsten nicht weiter.
        let sub = { q: '', state: '', flat: false, gone: false, closed: new Set(), open: new Map() };
        const by = id => rows.find(j => j.id === id), stuck = j => j.enabled && !j.next.at && ['missed', 'empty', 'done'].includes(j.next.state);
        const chips = chipRow([['bad', 'Mit Fehlern', j => j.failed > 0], ['stuck', 'Kein Termin geplant', stuck]], () => refilter());
        const foot = bastionPaging.footerAfter(list, 'jobs', () => draw()), bulk = bastionBulk(list, {
            one: 'Job', many: 'Jobs', text: 'Alle Läufe und offenen Alarme dieser Jobs verschwinden mit, auf allen Geräten.', remove: j => J.post('Delete', { jobs: j.id }), done: () => { if (!by(current)) current = null; load(); },
            actions: [
                { label: 'Ausführen', when: items => items.every(j => j.run), async run(items) { const n = items.reduce((s, j) => s + j.counts.total, 0); if (await bastionConfirm(n === 1 ? 'Sie laufen sofort auf 1 Gerät. Die Zeitpläne bleiben, wie sie sind.' : `Sie laufen sofort auf allen Geräten, für die sie gelten, zusammen ${n} Läufe. Die Zeitpläne bleiben, wie sie sind.`, { title: items.length === 1 ? '1 Job jetzt ausführen?' : `${items.length} Jobs jetzt ausführen?`, ok: 'Jetzt ausführen', items: items.map(j => j.name) }) && await J.act('Run', { jobs: ids(items) })) load(); } },
                { label: 'Einschalten', need: 'jobs.manage.switch', when: items => items.some(j => !j.enabled), async run(items) { if (await J.act('Toggle', { jobs: ids(items.filter(j => !j.enabled)), on: true })) load(); } },
                { label: 'Ausschalten', need: 'jobs.manage.switch', when: items => items.some(j => j.enabled), async run(items) { const on = items.filter(j => j.enabled); if (await bastionConfirm('Das gilt für alle Geräte dieser Jobs. Es läuft kein weiterer Termin mehr, bis sie jemand wieder einschaltet.', { title: on.length === 1 ? '1 Job ausschalten?' : `${on.length} Jobs ausschalten?`, ok: 'Ausschalten', danger: true, items: on.map(j => j.name) }) && await J.act('Toggle', { jobs: ids(on), on: false })) load(); } },
            ],
        });
        const ids = items => items.map(j => j.id).join(',');
        const place = () => { const q = new URLSearchParams(); if (one) q.set('tab', 'single'); if (current) q.set('open', current); if (view !== 'info') q.set('view', view); window.history.replaceState(null, '', q.size ? `/jobs?${q}` : '/jobs'); };

        async function leave() {
            if (!form) return true;
            if (dirty && !await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) return false;
            draft?.saved(); form = null; dirty = false; draft = null;
            return true;
        }

        async function load(open) {
            const r = await J.get('Jobs');
            if (r) {
                rows = r.rows.filter(j => j.single === one); elsewhere = r.rows.length - rows.length; may = r;
                // Ein Job kann den Reiter wechseln, zum Beispiel wenn er ein zweites Gerät bekommt.
                const wanted = open ?? current;
                if (!form && !by(wanted) && r.rows.some(j => j.id === wanted)) { location.replace(`/jobs?open=${wanted}${view === 'info' ? '' : `&view=${view}`}`); return; }
                for (const [key, n] of [['single', one ? rows.length : elsewhere], ['jobs', one ? elsewhere : rows.length]]) { const b = root.querySelector(`[data-jb-n="${key}"]`); if (b) b.textContent = n; }
                fill('kind', r.kinds.filter(k => rows.some(j => j.kind === k.key)).map(k => [k.key, bastionSay(k.label)]));
                draw();
            } else if (r === null && !loaded && !rows.length) { /* unverändert oder Fehler */ }
            if (form) return;
            if (open) current = open;
            if (!by(current)) { current = matches()[0]?.id ?? null; loaded = null; draw(); }
            if (current) await show(); else nothing();
        }
        function nothing() {
            const box = el('div', 'jb-start', el('span', 'asg-icon', icon(Icons.job)), el('h2', null, rows.length ? 'Kein Job passt zum Filter' : one ? 'Noch kein Job nur für ein Gerät' : elsewhere ? 'Noch kein globaler Job' : 'Noch kein Job'), !rows.length && el('p', 'muted', 'Jobs starten Geräte neu, steuern Dienste, wecken Geräte, schicken Nachrichten und mehr, nach Plan oder von Hand.'));
            if (!rows.length && elsewhere) box.append(link(one ? '/jobs' : '/jobs?tab=single', bastionSay(one ? 'Zu den globalen Jobs' : 'Zu den Jobs für einzelne Geräte')));
            if (!rows.length && may.manage) box.append(action(Icons.plus, elsewhere ? 'Neuer Job' : 'Ersten Job anlegen', '', () => edit(null)));
            detail.replaceChildren(box);
        }

        // ---- Liste ----
        const Sorts = { name: () => 0, next: (a, b) => (a.next.at ?? Infinity) - (b.next.at ?? Infinity) || 0, last: (a, b) => (b.last ?? 0) - (a.last ?? 0), bad: (a, b) => b.failed - a.failed };
        const matches = () => rows.filter(j => (!chips.on.has('bad') || j.failed > 0) && (!chips.on.has('stuck') || stuck(j)) && has(filters.kind.value, j.kind)
            && (!search.value.trim() || finds([j.name, j.description, bastionSay(j.kindText), j.device ?? '', ...j.assignments.map(a => a.name)].join('\n'), search.value))).sort(Sorts[sort.value]);
        const where = j => j.single ? j.device : [...j.assignments.map(a => a.name), j.extra ? bastionSay(j.extra === 1 ? '1 einzelnes Gerät' : `${j.extra} einzelne Geräte`) : ''].filter(Boolean).join(', ') || bastionSay('Keine Zuweisung');
        const summary = j => { const c = j.counts, ran = c.ok + c.warn + c.bad + c.open + c.expired + c.cancelled + c.skipped; return !ran ? badge('', 'Noch nie gelaufen') : badge(c.bad ? 'bad' : c.warn ? 'warn' : c.open ? 'running' : 'ok', `${c.ok + c.warn} von ${c.total} erfolgreich`); };
        function draw() {
            const hits = matches(), page = foot.slice(hits);
            chips.count(rows);
            list.replaceChildren(...page.map(j => {
                const name = raw('button', 'pm-item-name', j.name); name.type = 'button';
                const on = J.swatch(j.enabled, j.manage && window.bastionMay('jobs.manage.switch') && (async v => { if (current === j.id && !await leave()) return false; const ok = await J.toggle(j, v, true); if (ok) load(); return ok; }), 'Job aktiv');
                const n = j.failed > 0 && el('span', 'jb-err', String(j.failed)); if (n) n.dataset.tip = j.failed === 1 ? 'Auf 1 Gerät fehlgeschlagen' : `Auf ${j.failed} Geräten fehlgeschlagen`;
                const next = el('span', 'badge ' + (['missed', 'empty'].includes(j.next.state) ? 'warn' : 'outline'), j.next.at ? `${bastionSay('Nächster Lauf')} ${when(j.next.at)}` : j.next.text);
                const more = iconButton(Icons.dots, 'Weitere Aktionen', b => { const r = more.getBoundingClientRect(); menu(j, r.left, r.bottom); });
                const top = el('div', 'pm-item-top', bulk.cell(j.manage ? j.id : null, j.name, j, 'span'), kindIcon(j.kind), name, window.bastionFavorite.button('job', j.id), n, on, more);
                const item = el('div', 'pm-item' + (j.id === current ? ' active' : '') + (j.enabled ? '' : ' off'), top, el('div', 'pm-item-under', el('span', 'fine muted', el('span', null, j.kindText), ' · ', raw('span', null, where(j)))), el('small', 'muted', j.plan), el('div', 'pm-item-marks', summary(j), next));
                item.dataset.key = j.id;
                item.addEventListener('click', async e => { if (e.target.closest('a, label, input, .icon-button') || j.id === current && !form || !await leave()) return; if (j.id !== current) reset(); current = j.id; place(); draw(); await show(true); if (matchMedia('(max-width: 900px)').matches) detail.scrollIntoView({ behavior: 'smooth', block: 'start' }); else if (detail.getBoundingClientRect().top < 0) scrollTo({ top: 0, behavior: 'smooth' }); });
                item.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(j, e.clientX, e.clientY); });
                return item;
            }));
            if (!page.length) list.append(el('p', 'muted', rows.length ? 'Nichts passt zum Filter.' : 'Noch kein Job angelegt.'));
            bulk.sync();
        }
        /** Nach jeder Änderung am Filter. Ist rechts noch nichts offen, kommt der erste passende Job dorthin. */
        async function refilter() {
            foot.reset(); draw();
            if (form || by(current)) return;
            current = matches()[0]?.id ?? null;
            if (current) { reset(); draw(); await show(true); } else nothing();
        }
        function reset() { sub = { q: '', state: '', flat: false, gone: false, closed: new Set(), open: new Map() }; loaded = null; }
        function menu(j, x, y) {
            const { item } = window.bastionMenu;
            window.bastionMenu(x, y, j.name, [
                (j.run ? item('run', Icons.run, 'Jetzt ausführen') : '') + item('runs', Icons.hist, 'Ausführungen') + window.bastionFavorite.item('job', j.id),
                j.manage && (window.bastionMay('jobs.manage.edit') ? item('edit', Icons.pen, 'Bearbeiten') + item('copy', Icons.copy, 'Duplizieren') : '') + (window.bastionMay('jobs.manage.switch') ? item('toggle', j.enabled ? Icons.stop : Icons.done, j.enabled ? 'Ausschalten' : 'Einschalten') : '') + (j.single ? '' : window.bastionShare.item()),
                j.manage && window.bastionMay('jobs.manage.delete') && item('delete', Icons.bin, 'Löschen', '', 'danger'),
            ], async what => {
                if (what === 'favorite') { window.bastionFavorite.toggle('job', j.id); return; }
                if (what === 'community') { window.bastionShare('job', j.id, j.name); return; }
                if (what !== 'run' && !await leave()) return;
                if (current !== j.id && what !== 'run' && what !== 'delete' && what !== 'toggle') { reset(); current = j.id; }
                ({ run: () => runNow(j.id), runs: () => { view = 'runs'; place(); draw(); show(true); }, edit: () => edit(j.id), copy: () => edit(j.id, true), toggle: async () => { if (await J.toggle(j, !j.enabled, true)) load(); }, delete: () => J.remove(j, () => { if (current === j.id) { current = null; reset(); } load(); }) })[what]?.();
            });
        }
        async function runNow(id) {
            const r = await J.get('Job', { id }, 'run-now');
            if (!r) return;
            const devices = r.devices.filter(d => d.assigned && d.run);
            if (devices.length) J.run(r.job, { devices, done: () => load() }); else bastionToast('Der Job trifft gerade kein Gerät.', 'error');
        }

        // ---- Einzelheiten ----
        async function show(fresh) {
            if (fresh) detail.setAttribute('aria-busy', 'true');
            const id = current, r = await J.get('Job', { id }, 'job-' + id);
            detail.removeAttribute('aria-busy');
            if (id !== current || form) return;
            if (r) loaded = r;
            // Der Vergleich bleibt stehen, solange jemand darin liest.
            if (loaded?.job.id === id && (r || fresh) && (fresh || view !== 'compare' || detail.querySelector('.jb-in-tabs')?.dataset.job !== id)) paint();
        }
        function paint() {
            const { job: j } = loaded, tabs = el('nav', 'tabs jb-in-tabs'), stats = el('div', 'jb-stats'), body = el('div', 'jb-body');
            tabs.dataset.job = j.id; tabs.setAttribute('aria-label', 'Ansicht');
            for (const [key, text, path] of [['info', 'Übersicht', Icons.list], ['runs', 'Ausführungen', Icons.hist], ['compare', 'Vergleich', Icons.list]]) { const a = el('a', view === key ? 'active' : null, icon(path), ' ', el('span', null, text)); a.href = `/jobs?open=${j.id}${key === 'info' ? '' : `&view=${key}`}`; a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey) return; e.preventDefault(); view = key; place(); paint(); }); tabs.append(a); }
            for (const [key, text, cls] of Numbers) {
                const n = j.counts[key];
                if (key === 'skipped' && !n) continue;
                const b = el('button', `${n && cls ? cls : ''}${n ? '' : ' nil'}`, el('strong', null, String(n)), el('span', null, text)); b.type = 'button';
                b.addEventListener('click', () => { view = 'runs'; sub.state = key === 'total' ? '' : key; place(); paint(); });
                stats.append(b);
            }
            const more = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = more.getBoundingClientRect(); menu(by(j.id) ?? j, r.left, r.bottom); });
            const plan = el('p', 'muted', el('span', null, j.kindText), ' · ', el('span', null, j.plan));
            if (j.single) plan.append(' · ', raw('span', null, j.device));
            detail.replaceChildren(el('div', 'jb-head', el('span', 'asg-icon', icon(KindIcons[j.kind] ?? Icons.job)), el('div', 'jb-h', el('div', 'jb-name', raw('h2', null, j.name), window.bastionFavorite.button('job', j.id)), plan), j.run && action(Icons.run, 'Jetzt ausführen', 'secondary', () => runNow(j.id)), j.manage && window.bastionMay('jobs.manage.edit') && action(Icons.pen, 'Bearbeiten', 'secondary', () => edit(j.id)), more), stats, tabs, body);
            if (view === 'runs') devices(body); else if (view === 'compare') compare(body, j); else info(body);
        }
        function info(body) {
            const r = loaded, { job: j } = r, facts = el('dl', 'jb-kv'), put = (name, ...value) => { if (value.some(v => v)) facts.append(el('dt', null, name), el('dd', null, ...value)); };
            if (r.notice) body.append(el('div', 'notice warn-box jb-no', el('div', null, el('strong', null, r.notice.title), el('p', null, r.notice.text)), j.manage && window.bastionMay('jobs.manage.edit') && action(Icons.cal, r.notice.action, 'small', () => edit(j.id))));
            if (!j.enabled) body.append(el('div', 'notice jb-no', el('div', null, el('strong', null, r.cancelled ? 'Der Job ist abgebrochen.' : 'Der Job ist ausgeschaltet.'), el('p', null, r.cancelled && el('span', null, raw('span', null, `${when(r.cancelled)}, ${r.cancelledBy ?? ''}. `)), 'Nach Plan läuft er nicht mehr, von Hand geht es weiter.')), j.manage && window.bastionMay('jobs.manage.switch') && button('Einschalten', 'small', async () => { if (await J.toggle(j, true)) load(); })));
            put('Nächster Lauf', j.next.at ? el('strong', null, when(j.next.at, null, { weekday: 'short' })) : el('span', 'muted', j.next.text));
            put('Letzter Lauf', j.last ? when(j.last, null, { weekday: 'short' }) : el('span', 'muted', 'Noch nie gelaufen'));
            put('Erster Lauf', r.first && r.first !== j.last && when(r.first, null, { weekday: 'short' }));
            put('Wiederholung', el('span', null, j.plan), j.repeating && el('span', 'muted', ' (Ortszeit des Geräts)'));
            put('Beim Systemstart', el('span', null, r.boot)); put('Verpasste Läufe', r.catchUp && el('span', null, r.catchUp));
            const places = [...j.assignments.map(a => el('span', 'jb-place', a.href ? link(a.href, a.name) : raw('span', null, a.name || bastionSay('Zuweisung')), !a.active && el('span', 'badge warn', 'Regel inaktiv'))), j.extra > 0 && !j.single && el('span', 'jb-place', el('span', null, j.extra === 1 ? '1 einzelnes Gerät' : `${j.extra} einzelne Geräte`)), j.single && el('span', 'jb-place', j.deviceId ? link(`/devices/${j.deviceId}?tab=jobs`, j.device) : raw('span', null, j.device))].filter(Boolean);
            put(j.single ? 'Nur für dieses Gerät' : 'Zuweisungen', ...places);
            const reach = el('button', 'link-button', r.hits === 1 ? '1 Gerät' : `${r.hits} Geräte`); reach.type = 'button'; reach.addEventListener('click', () => { view = 'runs'; sub.state = ''; place(); paint(); });
            put('Läuft auf', reach, r.unfit > 0 && el('small', 'muted pm-under', r.unfit === 1 ? '1 weiteres passt zur Auswahl, dort geht diese Art nicht.' : `${r.unfit} weitere passen zur Auswahl, dort geht diese Art nicht.`));
            put('Was er tut', el('span', null, r.what.text), r.what.script && raw('pre', 'jb-script', r.what.script));
            put('In Wellen', r.waves && el('span', null, r.waves)); put('Feiertage', r.holidays && el('span', null, r.holidays)); put('Vorher absichern', r.secure && el('span', null, r.secure));
            put('Bei einem Fehler', el('span', null, r.alarm)); put('Bei einer Warnung', el('span', null, r.warnAlarm));
            put('Angelegt', raw('span', null, `${when(r.created)}, ${r.createdBy}`)); put('Zuletzt geändert', r.updated !== r.created && raw('span', null, `${when(r.updated)}, ${r.updatedBy}`));
            put('Beschreibung', j.description && raw('span', 'jb-desc', j.description));
            body.append(facts);
        }

        /** Der letzte fertige Lauf je Gerät nebeneinander. Was von den meisten abweicht, ist hervorgehoben. */
        async function compare(body, j) {
            const wait = el('p', 'muted', 'Lade …'); body.append(wait);
            const r = await J.get('Compare', { id: j.id }, 'compare');
            wait.remove();
            if (!r || current !== j.id || view !== 'compare') return;
            if (!r.rows.length) { body.append(el('p', 'muted', 'Hier steht der Vergleich, sobald der Job auf einem Gerät gelaufen ist.')); return; }
            const q = input('', { type: 'search', placeholder: 'Gerät oder Wert suchen …', label: 'Gerät oder Wert suchen' }), other = J.swatch(false, () => { pager.reset(); fillRows(); }, '', el('span', null, 'Nur Abweichungen')), save = el('a', 'button secondary small', icon(Icons.load), ' ', el('span', null, 'Als Tabelle speichern'));
            q.dataset.noDraft = q.dataset.noDirty = ''; save.href = J.url('CompareFile', { id: j.id }); save.download = '';
            const plain = r.columns.length === 0, heads = ['Gerät', 'Status', 'Rückgabewert', ...plain ? ['Ausgabe'] : r.columns.map(c => c.label), 'Meldung', 'Abgeschlossen'];
            const t = el('table', 'devices dev-table pm-table jb-compare', el('thead', null, el('tr', null, ...heads.map((h, i) => { const th = el('th', null, h); if (!plain && i > 2 && i < 3 + r.columns.length) th.translate = false; return th; }))), el('tbody')), scroll = el('div', 'table-scroll', t);
            t.dataset.cols = `job-compare-${j.id}`; scroll.dataset.noFit = '';
            // Üblich ist ein Wert, den mehr als die Hälfte hat. Erst ab drei Geräten sagt das etwas aus.
            const usual = list => { const n = new Map(); for (const x of list) n.set(x ?? '', (n.get(x ?? '') ?? 0) + 1); const [v, c] = [...n].sort((a, b) => b[1] - a[1])[0] ?? []; return list.length > 2 && c * 2 > list.length ? v : null; };
            const cellsOf = x => plain ? [x.text] : x.values, most = (plain ? [0] : r.columns).map((_, i) => usual(r.rows.map(x => cellsOf(x)[i]))), odd = x => cellsOf(x).some((v, i) => most[i] !== null && (v ?? '') !== most[i]);
            const row = x => {
                const tr = el('tr', null, el('td', 'host', link(`/devices/${x.device}?tab=jobs`, x.name, 'host-link'), raw('small', 'muted pm-under', [x.customer, x.site].filter(Boolean).join(' · '))), el('td', null, status(x)), cell('nowrap', x.code === null ? null : raw('span', null, String(x.code))),
                    ...cellsOf(x).map((v, i) => { const strange = most[i] !== null && (v ?? '') !== most[i], td = cell('pm-wide' + (strange ? ' jb-odd' : ''), v && raw('span', null, v)); if (strange) td.dataset.tip = 'Anders als auf den meisten Geräten'; return td; }), cell('pm-wide', x.message && el('span', null, x.message)), mark(cell('nowrap', when(x.at, x.zone)), undefined, x.at));
                tr.sortItem = x; tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!e.target.closest('a, button')) J.log(x.run, load); });
                return tr;
            };
            const found = () => r.rows.filter(x => (!other.input.checked || odd(x)) && (!q.value.trim() || finds([x.name, x.customer, x.site, x.text, ...x.values].filter(Boolean).join('\n'), q.value)));
            body.append(el('div', 'jb-sub', el('label', 'dev-search', icon('M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5'), q), other, el('span', 'remote-spacer'), save), scroll);
            const pager = bastionPaging.footerAfter(scroll, 'job-compare', () => fillRows()), filter = bastionFilter.attach(t, { items: found, row, change: () => { pager.reset(); fillRows(); } });
            function fillRows() { const hits = filter.apply(found()), page = pager.slice(hits); t.tBodies[0].replaceChildren(...page.length ? page.map(row) : [full(t, 'Nichts passt zum Filter.')]); }
            q.addEventListener('input', () => { pager.reset(); fillRows(); });
            fillRows();
        }

        /** Alle Geräte des Jobs mit ihrem letzten Lauf, nach Kunde und Standort. */
        function devices(body) {
            const { job: j } = loaded, q = input(sub.q, { type: 'search', placeholder: 'Gerät, Kunde oder Standort suchen …', label: 'Gerät suchen' }), state = select([['', 'Jeder Status'], ...Numbers.slice(1).map(n => [n[0], n[1]]), ['never', 'Noch nicht gelaufen']], sub.state), flat = select([['', 'Nach Kunde und Standort'], ['1', 'Ohne Gruppen']], sub.flat ? '1' : '');
            const lost = loaded.devices.filter(d => !d.assigned).length, gone = J.swatch(sub.gone, () => { sub.gone = gone.input.checked; fillRows(); }, '', el('span', null, lost === 1 ? '1 nicht mehr zugewiesenes Gerät anzeigen' : `${lost} nicht mehr zugewiesene Geräte anzeigen`));
            const t = el('table', 'devices dev-table pm-table jb-runs', el('thead', null, el('tr', null, ...['Gerät', 'Status', 'Letzter Lauf', 'Meldung', 'Ausgabe', 'Läufe', ''].map((h, i) => { const th = el('th', null, h); if (i > 5) th.dataset.filter = 'off'; return th; }))), el('tbody'));
            for (const s of [q, state, flat]) s.dataset.noDraft = s.dataset.noDirty = '';
            t.dataset.cols = 'job-devices'; state.setAttribute('aria-label', 'Status'); flat.setAttribute('aria-label', 'Gruppen');
            const scroll = el('div', 'table-scroll', t), box = el('label', 'dev-search', icon('M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5'), q); scroll.dataset.noFit = '';
            body.append(el('div', 'jb-sub', box, state, flat, lost > 0 && gone), scroll);
            const pager = bastionPaging.footerAfter(scroll, 'job-devices', () => fillRows());
            const found = () => loaded.devices.filter(d => (sub.gone || d.assigned) && (!sub.state || (sub.state === 'never' ? !d.last : StateOf[sub.state].includes(d.last?.state))) && (!sub.q.trim() || finds(`${d.name}\n${d.customer}\n${d.site}`, sub.q)));
            const row = d => {
                const r = d.last, dot = el('span', 'pm-dot' + (d.online ? ' on' : '')), acts = el('td', 'asg-actions'), n = el('button', 'jb-n', String(d.runs), icon(Icons.down)); n.type = 'button'; n.disabled = !d.runs; dot.dataset.tip = d.online ? 'Online' : 'Offline';
                n.setAttribute('aria-expanded', sub.open.has(d.id)); n.dataset.tip = 'Alle Läufe dieses Geräts';
                n.addEventListener('click', async e => { e.stopPropagation(); if (sub.open.delete(d.id)) { fillRows(); return; } const h = await J.get('Runs', { job: j.id, device: d.id }, 'old'); if (h) { sub.open.set(d.id, h.rows); fillRows(); } });
                const message = r?.message ? el('button', 'link-button jb-res' + (r.state === 'bad' ? ' pm-cause' : ''), r.message) : null; if (message) { message.type = 'button'; message.addEventListener('click', e => { e.stopPropagation(); J.log(r.id, load); }); }
                acts.append(iconButton(Icons.hist, 'Verlauf', () => J.history(j.id, d.id, load))); if (d.run && d.assigned) acts.append(iconButton(Icons.run, 'Hier ausführen', () => J.run(j, { only: d, done: load })));
                const tr = el('tr', d.assigned ? null : 'faded', el('td', 'host', dot, link(`/devices/${d.id}?tab=jobs`, d.name, 'host-link'), !d.assigned && el('small', 'muted pm-under', 'Nicht mehr zugewiesen'), sub.flat && raw('small', 'muted pm-under', [d.customer, d.site].filter(Boolean).join(' · '))), mark(el('td', null, status(r)), bastionSay(r?.stateText ?? 'Noch nicht gelaufen')), mark(cell('nowrap', r && when(r.started ?? r.slot, d.zone)), undefined, r ? r.slot : 0), cell('pm-wide', message), J.output(r, () => J.log(r.id, load)), mark(el('td', null, n), undefined, d.runs), acts);
                tr.sortItem = d;
                tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label') && r) J.log(r.id, load); });
                const here = d.run && d.assigned && ['here', Icons.run, 'Hier ausführen', () => J.run(j, { only: d, done: load })];
                if (r) return J.menu(tr, { ...r, run: false }, load, { first: here ? [here] : [] });
                tr.addEventListener('contextmenu', e => {
                    if (e.shiftKey || e.target.closest('a')) return;
                    e.preventDefault();
                    const { item } = window.bastionMenu;
                    window.bastionMenu(e.clientX, e.clientY, d.name, [here && item(...here), item('device', Icons.open, 'Gerät öffnen')].filter(Boolean), what => what === 'here' ? here[3]() : location.assign(`/devices/${d.id}?tab=jobs`));
                });
                return tr;
            };
            const old = r => { const tr = el('tr', 'jb-old', el('td', 'nowrap', el('span', null, r.occasionText)), el('td', null, status(r)), el('td', 'nowrap', when(r.started ?? r.slot, r.zone)), el('td', 'pm-wide', r.message || Dash), J.output(r, () => J.log(r.id, load)), el('td'), el('td', 'asg-actions', iconButton(Icons.log, 'Log anzeigen', () => J.log(r.id, load)))); tr.dataset.part = ''; tr.addEventListener('click', e => { if (!e.target.closest('button')) J.log(r.id, load); }); return J.menu(tr, r, load); };
            const filter = bastionFilter.attach(t, { items: found, row, change: () => { pager.reset(); fillRows(); } });
            function fillRows() {
                const hits = filter.apply(found()), page = pager.slice(hits), out = [];
                let customer = null, site = null;
                for (const d of page) {
                    const c = d.customer || bastionSay('Ohne Kunde'), s = `${c}\n${d.site}`;
                    if (!sub.flat && c !== customer) { customer = c; site = null; out.push(head('jb-g1', c, c, hits.filter(x => (x.customer || bastionSay('Ohne Kunde')) === c).length)); }
                    if (!sub.flat && sub.closed.has(c)) continue;
                    if (!sub.flat && d.site && s !== site) { site = s; out.push(head('jb-g2', s, d.site)); }
                    if (!sub.flat && sub.closed.has(s)) continue;
                    out.push(row(d), ...(sub.open.get(d.id) ?? []).slice(0, 50).map(old));
                }
                t.classList.toggle('grouped', !sub.flat);
                t.tBodies[0].replaceChildren(...out.length ? out : [full(t, loaded.devices.some(d => d.assigned) ? 'Nichts passt zum Filter.' : 'Der Job trifft gerade kein Gerät.')]);
            }
            const head = (cls, key, text, n) => { const b = el('button', null, icon(Icons.down), raw('span', null, text), n !== undefined && el('span', 'count-badge', String(n))), td = el('td', null, b), tr = el('tr', cls + (sub.closed.has(key) ? ' shut' : ''), td); b.type = 'button'; td.colSpan = 6; b.setAttribute('aria-expanded', !sub.closed.has(key)); b.addEventListener('click', () => { if (!sub.closed.delete(key)) sub.closed.add(key); fillRows(); }); return tr; };
            q.addEventListener('input', () => { sub.q = q.value; pager.reset(); fillRows(); }); state.addEventListener('change', () => { sub.state = state.value; pager.reset(); fillRows(); }); flat.addEventListener('change', () => { sub.flat = flat.value === '1'; fillRows(); });
            fillRows();
        }

        // ---- Formular ----
        /** id = null: neuer Job. copy: die Angaben dieses Jobs für einen neuen nehmen. */
        async function edit(id, copy) {
            const [c, r] = await Promise.all([choices ?? J.get('Choices'), id ? J.get('Job', { id }, 'edit') : null]);
            if (!c || id && !r) return;
            choices = c;
            if (id && !r.form) { bastionToast('Dafür fehlt dir das Recht „Jobs: Jobs anlegen und ändern“.', 'error'); return; }
            const start = id ? copy ? { ...r.form, job: null, name: `${r.form.name} (${bastionSay('Kopie')})`.slice(0, 100) } : r.form : null;
            build(start, id, copy); place();
            detail.scrollIntoView({ block: 'nearest' });
        }
        function build(start, id, copy, restored) {
            const fresh = !id || copy, bar = el('div', 'pm-foot'), save = button('Speichern', '', store), back = button(fresh ? 'Abbrechen' : 'Verwerfen', 'secondary', async () => { if (await leave()) { if (current) show(true); else load(); } });
            let base = null;
            const f = form = window.bastionJobForm(restored ?? start, choices, { change: () => { if (form !== f) return; dirty = base !== null && JSON.stringify(f.read()) !== base; draft?.changed(); } });
            dirty = !!restored;
            bar.append(...[!fresh && button('Löschen', 'secondary danger-text', () => J.remove(by(id) ?? { id, name: start.name }, () => { draft?.saved(); form = null; dirty = false; current = null; reset(); load(); })), el('span', 'remote-spacer'), back, save].filter(Boolean));
            detail.replaceChildren(el('div', 'pm-form jb-edit' + (fresh ? ' jb-fresh' : ''), el('h2', 'jb-fh', fresh ? 'Neuer Job' : 'Job bearbeiten'), f.box, bar));
            base = JSON.stringify(f.read());
            if (restored) return;
            draft = bastionDraft({ key: `/jobs#${fresh ? 'neu' : id}`, base: f.read(), isDirty: () => dirty, read: () => form?.read() ?? null, before: detail.querySelector('.pm-body'), apply(d) { build(start, id, copy, d); } });
            draft.offer();
            if (fresh) f.name.focus({ preventScroll: true });
            async function store() {
                if (!f.valid() || !await f.sure()) return;
                save.disabled = back.disabled = true;
                const r = await J.send('Save', { ...form.read(), job: fresh ? null : id });
                save.disabled = back.disabled = false;
                if (!r.ok) { f.say(r.message); return; }
                draft?.saved(); form = null; dirty = false; draft = null;
                bastionToast(r.message, 'ok'); reset(); view = 'info'; current = r.id ?? id; place(); scrollTo({ top: 0 });
                load();
            }
        }
        addEventListener('beforeunload', () => { if (dirty) draft?.changed(); });
        document.querySelector('[data-jb-new]')?.addEventListener('click', async e => { if (e.ctrlKey || e.metaKey || e.shiftKey) return; e.preventDefault(); if (await leave()) edit(null); });

        const again = () => refilter();
        search.addEventListener('input', again); filters.kind.addEventListener('change', again); sort.addEventListener('change', again);
        (async () => {
            const target = current, start = asked.get('new') ? () => edit(null) : target && asked.get('edit') ? () => edit(target) : null;
            await load(target);
            if (target && !by(target)) bastionToast('Diesen Job gibt es nicht mehr.', 'error');
            if (start && may.manage) start();
        })();
        bastionFresh.every(() => J.quietly(() => load()));
    }

    /** Tabelle mit Suche und Filterfeldern. */
    function table(key, { match, row, none, load, sorts, select: bulk, after }) {
        const t = $('table.pm-table'), body = t.tBodies[0], foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw());
        let rows = null;
        if (sorts) window.bastionSort.values(t, sorts.value, sorts.kinds);
        const restart = () => { foot.reset(); draw(); }, found = () => (rows ?? []).filter(match), filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const hits = filter.apply(found()), page = foot.slice(hits);
            body.replaceChildren(...page.map(row));
            if (!page.length) body.append(full(t, !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none));
            bulk?.().sync(); after?.(rows ?? []);
        }
        async function reload() { const r = await load(); if (!r) return; rows = r; filter.refresh(); draw(); }
        search.addEventListener('input', restart);
        for (const s of Object.values(filters)) s.addEventListener('change', restart);
        $('[data-jb-reload]').addEventListener('click', reload);
        bastionFresh.every(() => J.quietly(reload));
        return { t, draw, restart, reload };
    }
    const host = (d, tab) => { const dot = el('span', 'pm-dot' + (d.online ? ' on' : '')); dot.dataset.tip = d.online ? 'Online' : 'Offline'; return el('td', 'host', d.online === undefined ? null : dot, link(`/devices/${d.id}?tab=${tab}`, d.name, 'host-link')); };

    // ---------- Alle Ausführungen ----------
    function runs() {
        const days = $('[data-jb-days]'), more = $('[data-jb-more]');
        const seconds = r => r.started && r.finished ? Math.round((r.finished - r.started) / 1000) : null;
        const short = s => s === null ? '' : s < 60 ? `${s} s` : s < 3600 ? `${Math.floor(s / 60)} min ${s % 60} s` : `${Math.floor(s / 3600)} h ${Math.floor(s % 3600 / 60)} min`;
        if (asked.get('q')) search.value = asked.get('q');
        const t = table('job-runs', {
            none: 'In diesem Zeitraum ist kein Job gelaufen.',
            match: r => has(filters.customer.value, r.customerId ?? '') && has(filters.state.value, r.state) && has(filters.kind.value, r.kind) && (!search.value.trim() || finds(`${r.jobName}\n${r.deviceName}\n${r.customer}\n${bastionSay(r.message)}`, search.value)),
            async load() {
                const r = await J.get('Runs', { days: days.value }, 'all-runs');
                if (!r) return null;
                fill('customer', pairs(r.rows.map(x => [x.customerId, x.customer]))); fill('state', pairs(r.rows.map(x => [x.state, bastionSay(x.stateName)]))); fill('kind', pairs(r.rows.map(x => [x.kind, bastionSay(x.kindText)])));
                more.hidden = !r.more; more.textContent = `Es gibt noch mehr Läufe, hier stehen die neuesten ${r.rows.length}. Wähle einen kürzeren Zeitraum oder sieh am Gerät nach.`;
                return r.rows;
            },
            row(r) {
                const s = seconds(r), log = () => J.log(r.id, t.reload), text = r.message && el('button', 'link-button jb-res' + (r.state === 'bad' ? ' pm-cause' : ''), r.message); if (text) { text.type = 'button'; text.addEventListener('click', e => { e.stopPropagation(); log(); }); }
                const by = el('td', null, el('span', null, r.occasionText), r.by && raw('small', 'muted pm-under', r.by));
                const tr = el('tr', null, mark(el('td', 'nowrap', when(r.started ?? r.slot, r.zone)), undefined, r.started ?? r.slot), host({ id: r.device, name: r.deviceName }, 'jobs'), cell(null, r.customer && raw('span', null, r.customer)), el('td', null, link(`/jobs?open=${r.job}`, r.jobName), under(r.kindText)), mark(el('td', null, status(r)), bastionSay(r.stateText)), mark(cell('nowrap', short(s)), undefined, s ?? -1), cell('pm-wide', text), J.output(r, log), by);
                tr.sortItem = r; tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!e.target.closest('a, button')) log(); });
                return J.menu(tr, r, t.reload);
            },
        });
        days.addEventListener('change', t.reload);
        t.draw(); t.reload();
    }

    // ---------- Neustarts ----------
    function restarts() {
        const age = r => r.boot && r.online ? Math.floor((Date.now() - r.boot) / 1000) : null, since = input('', { type: 'number' }), dayBox = el('label', 'jb-days', el('span', null, 'Seit mindestens'), since, el('span', null, 'Tagen ohne Neustart'));
        const long = s => { const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60); return bastionSay(d ? `${d === 1 ? '1 Tag' : `${d} Tage`}, ${h} Std.` : h ? `${h} Std., ${m} Min.` : `${m} Min.`); };
        Object.assign(since, { min: 1, max: 999, placeholder: '14' }); since.dataset.noDraft = since.dataset.noDirty = '';
        const chips = chipRow([['work', 'Nur Workstations', r => !/server/i.test(r.type)], ['server', 'Nur Server', r => /server/i.test(r.type)], ['online', 'Nur Online', r => r.online], ['needed', 'Neustart nötig', r => r.needed], ['planned', 'Neustart geplant', r => r.planned.length > 0 || r.open]], () => t.restart());
        $('[data-jb-chips]').append(dayBox);
        if (asked.get('needed')) chips.set('needed');
        const t0 = $('table.pm-table'), bulk = bastionBulk(t0, {
            one: 'Gerät', many: 'Geräte',
            actions: [
                { label: 'Neustart planen', when: items => items.every(r => r.power), run: items => plan(items) },
                { label: 'Neustart abbrechen', when: items => items.some(r => stoppable(r)), run: items => stop(items.filter(stoppable)) },
                { label: 'Job ausführen', when: items => items.every(r => r.run), run: items => pickJob(items) },
                { label: 'Wartungsmodus', when: items => items.every(r => r.maintain), run: items => maintain(items) },
                { label: 'Stand abfragen', when: items => items.some(r => r.fetch && r.online), run: items => ask(items) },
            ],
        });
        const stoppable = r => r.power && (r.open || r.planned.some(p => p.once));
        const names = items => items.length <= 3 ? items.map(r => r.name).join(', ') : `${items.slice(0, 3).map(r => r.name).join(', ')} …`, forWhom = items => el('p', null, el('span', null, items.length === 1 ? 'Für 1 Gerät' : `Für ${items.length} Geräte`), ': ', raw('span', null, names(items)));

        /** Fragt die Geräte jetzt, statt auf das nächste Inventar zu warten. Was sich geändert hat, steht danach überall. */
        async function ask(items) {
            const list = items.filter(r => r.fetch && r.online);
            let r; try { r = await bastionDom.call('/devices?handler=Bulk', { op: 'inventory', ids: list.map(i => i.id).join(',') }); } catch (e) { r = { ok: false, message: e.message }; }
            bastionToast(r.ok ? list.length === 1 ? 'Das Gerät meldet gleich seinen aktuellen Stand.' : `${list.length} Geräte melden gleich ihren aktuellen Stand.` : r.message, r.ok ? 'ok' : 'error');
            if (r.ok) for (const s of [8, 25, 60]) setTimeout(() => J.quietly(t.reload), s * 1000);
        }

        function plan(items) {
            const f = bastionDialog('Neustart planen', 'pm-dialog'), error = J.errorLine(), box = el('div', 'pm-choices'), radio = (value, label, hint, on) => { const r = el('input'); Object.assign(r, { type: 'radio', name: 'when', value, checked: on }); return el('label', 'pm-choice', r, el('span', null, el('strong', null, label), hint && el('small', 'muted', hint))); };
            box.append(radio('now', 'Sofort', 'Ist ein Gerät offline, startet es neu, sobald es wieder da ist, höchstens einen Tag lang.', true), radio('at', 'Zu einem Zeitpunkt'));
            const tomorrow = new Date(Date.now() + 864e5 - new Date().getTimezoneOffset() * 6e4).toISOString().slice(0, 10), date = input(tomorrow, { type: 'date' }), at = input('03:00', { type: 'time' }), row = el('div', 'form-row', field('Datum', date), field('Uhrzeit (Ortszeit des Geräts)', at));
            const users = select([['ask', 'Fragen, bis zu 3 Mal verschieben'], ['warn', 'Nur vorwarnen'], ['skip', 'Überspringen, solange jemand angemeldet ist']], 'ask'), warn = select([['5', '5 Minuten'], ['1', '1 Minute'], ['15', '15 Minuten'], ['30', '30 Minuten']], '5'), warnField = field('Vorwarnzeit', warn), force = check('Programme zwangsweise schließen', false, null, 'Nicht gespeicherte Arbeit geht dabei verloren.'), late = check('Verpassten Neustart nachholen', false, null, 'War das Gerät aus, startet es sonst neu, sobald jemand es einschaltet. Deshalb ab Werk aus.');
            f.content.append(forWhom(items), box, row, field('Angemeldete Benutzer', users), warnField, force, late, el('p', 'muted fine', 'Bastion legt dafür einen einmaligen Job an. Dort steht hinterher auch, ob es geklappt hat.'), error);
            const now = () => box.querySelector('input:checked').value === 'now', draw = () => { row.hidden = late.hidden = now(); warnField.hidden = users.value === 'skip'; f.ok.textContent = now() ? items.length === 1 ? 'Jetzt neu starten' : `${items.length} Geräte neu starten` : 'Neustart planen'; };
            f.d.addEventListener('change', draw); draw();
            f.ok.addEventListener('click', async () => {
                if (!now() && !(date.value && at.value)) { J.say(error, 'Bitte einen Zeitpunkt angeben.'); return; }
                f.ok.disabled = true;
                const r = await J.post('PlanRestart', { devices: items.map(i => i.id).join(','), at: now() ? null : `${date.value}T${at.value}`, users: users.value, warn: warn.value, asks: 3, force: force.input.checked, catchUp: !now() && late.input.checked ? 1440 : 0 });
                f.ok.disabled = false;
                if (!r.ok) { J.say(error, r.message); return; }
                f.d.close(); bastionToast(r.message, 'ok'); t.reload();
            });
        }
        async function stop(items) {
            if (await bastionConfirm('Neustarts aus wiederkehrenden Jobs bleiben, die änderst du am Job.', { title: items.length === 1 ? 'Geplanten Neustart abbrechen?' : `Geplante Neustarts auf ${items.length} Geräten abbrechen?`, ok: 'Neustart abbrechen', cancel: 'Nicht abbrechen', danger: true, items: items.map(r => r.name) }) && await J.act('CancelRestart', { devices: items.map(r => r.id).join(',') })) t.reload();
        }
        /** Nur Jobs, die mindestens eins der Geräte treffen. */
        async function pickJob(items) {
            const r = await J.get('Jobs', {}, 'pick-job'), all = r && await Promise.all(r.rows.filter(j => j.run && j.counts.total).map(j => J.get('Job', { id: j.id }, 'pick-' + j.id)));
            if (!all) return;
            const marked = new Set(items.map(i => i.id)), hits = all.filter(Boolean).map(x => ({ job: x.job, devices: x.devices.filter(d => d.assigned && d.run && marked.has(d.id)) })).filter(x => x.devices.length);
            if (!hits.length) { bastionToast('Kein Job gilt für diese Geräte.', 'error'); return; }
            const f = bastionDialog('Job ausführen', 'pm-dialog'), which = select(hits.map((h, i) => [String(i), `${h.job.name} (${bastionSay(h.job.kindText)})`]), '0'), info = el('p', 'muted'), error = J.errorLine();
            which.translate = false; which.dataset.search = '';
            const draw = () => { const n = hits[which.value].devices.length; info.textContent = n === items.length ? 'Er läuft sofort auf allen markierten Geräten. Der Zeitplan bleibt, wie er ist.' : `Er gilt für ${n} der ${items.length} markierten Geräte und läuft nur dort. Der Zeitplan bleibt, wie er ist.`; };
            f.content.append(forWhom(items), field('Job', which), info, error); f.ok.textContent = 'Jetzt ausführen'; f.d.dataset.noDirty = ''; which.addEventListener('change', draw); draw();
            f.ok.addEventListener('click', async () => { f.ok.disabled = true; const h = hits[which.value], a = await J.post('Run', { jobs: h.job.id, devices: h.devices.map(d => d.id).join(',') }); f.ok.disabled = false; if (!a.ok) { J.say(error, a.message); return; } f.d.close(); bastionToast(a.message, 'ok'); t.reload(); });
        }
        function maintain(items) {
            const f = bastionDialog('Wartungsmodus', 'pm-dialog'), hours = select([['1', '1 Stunde'], ['2', '2 Stunden'], ['4', '4 Stunden'], ['8', '8 Stunden'], ['24', '1 Tag'], ['-1', 'Bis auf Weiteres'], ['0', 'Wartung beenden']], '2'), note = input('', { max: 200 }), error = J.errorLine();
            f.content.append(forWhom(items), field('Dauer', hours), field('Notiz (optional)', note), error); f.ok.textContent = 'Übernehmen';
            f.ok.addEventListener('click', async () => {
                f.ok.disabled = true;
                let r; try { r = await bastionDom.call('/devices?handler=Bulk', { op: 'maintenance', ids: items.map(i => i.id).join(','), hours: hours.value, note: note.value }); } catch (e) { r = { ok: false, message: e.message }; }
                f.ok.disabled = false;
                if (r.ok === false) { J.say(error, r.message); return; }
                f.d.close(); bastionToast(r.message, 'ok'); t.reload();
            });
        }

        const Values = { uptime: r => age(r) ?? -1, planned: r => r.planned[0]?.at ?? (r.open ? 1 : null) };
        const t = table('job-restarts', {
            none: 'Noch keine Geräte.', select: () => bulk, sorts: { value: (r, key) => Values[key]?.(r), kinds: { uptime: 'dur', planned: 'date' } }, after: rows => chips.count(rows),
            match(r) {
                const on = chips.on, days = Number(since.value);
                return (on.has('work') === on.has('server') || on.has('server') === /server/i.test(r.type)) && (!on.has('online') || r.online) && (!on.has('needed') || r.needed) && (!on.has('planned') || r.planned.length > 0 || r.open) && (!days || (age(r) ?? 0) >= days * 86400)
                    && has(filters.customer.value, r.customer) && has(filters.customerTag.value, r.customerTags.length ? r.customerTags : ['']) && has(filters.tag.value, r.tags.length ? r.tags : ['']) && (!search.value.trim() || finds(`${r.name}\n${r.customer}\n${r.site}`, search.value));
            },
            async load() { const r = await J.get('Restarts'); if (!r) return null; const same = list => pairs(list.map(x => [x, x])); fill('customer', same(r.rows.map(x => x.customer))); fill('customerTag', same(r.rows.flatMap(x => x.customerTags))); fill('tag', same(r.rows.flatMap(x => x.tags))); return r.rows; },
            row(r) {
                const s = age(r), need = el('td', null, r.needed ? el('span', 'badge upd', 'Ja') : el('span', 'muted', 'Nein')), planned = el('td', 'nowrap'), first = r.planned[0];
                if (r.needed && r.reasons.length) need.append(el('small', 'muted pm-under', r.reasons.map(x => bastionSay(x)).join(', ')));
                if (r.open) { const b = el('button', 'badge info', r.open.state === 'waiting' ? 'Wartet' : 'Läuft gerade'); b.type = 'button'; b.dataset.tip = bastionSay(r.open.message); b.addEventListener('click', e => { e.stopPropagation(); J.log(r.open.id, t.reload); }); planned.append(b); }
                if (first) planned.append(r.open ? ' ' : '', when(first.at, r.zone, { weekday: 'short' }), el('small', 'muted pm-under', link(`/jobs?open=${first.job}`, first.name), r.planned.length > 1 && ` +${r.planned.length - 1}`));
                if (!r.open && !first) planned.append(el('span', 'muted', Dash));
                const up = mark(el('td', 'nowrap', s === null ? r.boot ? el('span', 'muted', 'Offline') : el('span', 'muted', Dash) : long(s)), undefined, s ?? -1); if (r.boot) up.dataset.tip = `${bastionSay('Gestartet am')} ${when(r.boot, r.zone)}`;
                const tr = el('tr', null, bulk.cell(r.power || r.run || r.maintain || r.fetch ? r.id : null, r.name, r), host(r, 'jobs'), cell(null, r.customer && raw('span', null, r.customer)), cell(null, r.site && raw('span', null, r.site)), el('td', null, r.type), el('td', 'nowrap', r.online ? 'Online' : el('span', 'muted', 'Offline')), up, mark(need, bastionSay(r.needed ? 'Ja' : 'Nein')), planned);
                tr.sortItem = r;
                tr.addEventListener('contextmenu', e => {
                    if (e.shiftKey || e.target.closest('a')) return;
                    e.preventDefault();
                    const { item } = window.bastionMenu;
                    window.bastionMenu(e.clientX, e.clientY, r.name, [item('open', Icons.open, 'Gerät öffnen'), r.power && item('plan', Icons.cal, 'Neustart planen') + (stoppable(r) ? item('stop', Icons.stop, 'Neustart abbrechen') : ''), (r.run ? item('job', Icons.job, 'Job ausführen') : '') + (r.maintain ? item('maintain', Icons.wrench, 'Wartungsmodus') : ''), r.fetch && item('ask', Icons.load, 'Stand abfragen', window.bastionMenu.off(!r.online && 'Das Gerät ist offline'))].filter(Boolean),
                        what => ({ ask: () => ask([r]), open: () => { location.href = `/devices/${r.id}?tab=jobs`; }, plan: () => plan([r]), stop: () => stop([r]), job: () => pickJob([r]), maintain: () => maintain([r]) })[what]?.());
                });
                return tr;
            },
        });
        since.addEventListener('input', t.restart);
        t.draw(); t.reload();
    }

    ({ jobs, single: jobs, runs, restarts })[root.dataset.jb]();
})();
