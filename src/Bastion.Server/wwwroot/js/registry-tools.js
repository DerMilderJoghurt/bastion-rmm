// Bastion RMM – Suche, Export und Berechtigungen im Registrierungs-Editor (ab 0.71.0). Suche und Export laufen am Gerät, hier kommt der Stand in Teilen an.
(() => {
    'use strict';
    const { el, button, iconButton, field, check, input, select, copy } = window.bastionDom;
    const num = n => Number(n || 0).toLocaleString(bastionLang.numbers);
    const wait = ms => new Promise(r => setTimeout(r, ms));
    const What = { key: 'Schlüssel', name: 'Wertname', data: 'Daten' };
    const Goto = 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', Copy = 'M9 9h11v11H9zM5 15H4V4h11v1';
    const Types = ['REG_SZ', 'REG_EXPAND_SZ', 'REG_MULTI_SZ', 'REG_DWORD', 'REG_QWORD', 'REG_BINARY'];
    const stamp = () => { const d = new Date(), p = n => String(n).padStart(2, '0'); return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`; };
    function save(blob, name) {
        const a = el('a'); a.href = URL.createObjectURL(blob); a.download = name; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 5000);
    }

    /** page = { call, open(path, value), user(), userName(sid), device, state(text, kind) } */
    window.bastionRegistryTools = page => {
        // ---- Export ----
        async function download(start, name) {
            const d = window.bastionDialog('Exportieren'), info = el('p', 'muted', 'Das Gerät liest den Schlüssel …');
            const bar = el('div', 'scan-progress busy', el('span'));
            d.content.append(info, bar); d.ok.hidden = true;
            let id = null, closed = false;
            d.d.addEventListener('close', () => { closed = true; if (id) page.call('Stop', { job: id }, true).catch(() => { }); });
            try {
                id = (await page.call('Export', start, true)).data.id;
                const parts = [];
                for (let from = 0, first = true; ;) {
                    if (closed) return;
                    if (!first) await wait(parts.length ? 0 : 500);
                    first = false;
                    const s = (await page.call('Job', { job: id, from })).data;
                    if (s.error) throw new Error(s.error);
                    if (s.text) parts.push(s.text);
                    from = s.next;
                    info.textContent = `${num(s.keys)} Schlüssel und ${num(s.values)} Werte${parts.length ? ', wird übertragen …' : ' gelesen …'}`;
                    if (!s.done) continue;
                    id = null;
                    // regedit schreibt UTF-16 mit Kennung am Anfang, alles andere liest es bei Umlauten falsch.
                    const text = '\ufeff' + parts.join(''), units = new Uint16Array(text.length);
                    for (let i = 0; i < text.length; i++) units[i] = text.charCodeAt(i);
                    save(new Blob([units]), name);
                    window.bastionToast(s.capped ? 'Exportiert. Einige Unterschlüssel fehlen, weil Windows sie auch für SYSTEM sperrt.' : 'Exportiert.', s.capped ? 'warn' : 'ok');
                    d.d.close();
                    return;
                }
            } catch (e) { bar.remove(); info.textContent = e.message; info.className = 'form-error'; d.cancel.textContent = 'Schließen'; id = null; }
        }
        const fileName = text => `${page.device}-${text}`.replace(/[^\p{L}\p{N}._-]+/gu, '-').slice(0, 120) + '.reg';

        // ---- Berechtigungen ----
        async function permissions(path) {
            let a;
            try { a = (await page.call('Permissions', { path })).data; } catch (e) { window.bastionToast(e.message, 'error'); return; }
            const d = window.bastionDialog('Berechtigungen', 'wide reg-access'), table = el('table', 'devices'), body = el('tbody');
            table.dataset.cols = 'registry-access';
            const head = el('tr'); head.append(...['Konto', 'Art', 'Rechte', 'Gilt für', 'Herkunft'].map(t => el('th', null, t)));
            for (const r of a.rules) body.append(el('tr', null, el('td', null, r.account), el('td', null, el('span', 'badge ' + (r.allow ? 'ok' : 'bad'), r.allow ? 'Zulassen' : 'Verweigern')), el('td', null, r.rights), el('td', null, r.scope), el('td', 'muted', r.inherited ? 'Geerbt' : 'Hier gesetzt')));
            if (!a.rules.length) { const td = el('td', 'empty', 'Keine Einträge. Dann hat niemand Zugriff.'); td.colSpan = 5; body.append(el('tr', null, td)); }
            table.append(el('thead', null, head), body);
            d.content.append(el('p', 'mono reg-path', a.path), el('p', null, 'Besitzer: ', el('strong', null, a.owner || 'unbekannt'), a.protected && el('span', 'muted', ' · übernimmt keine Rechte vom übergeordneten Schlüssel')),
                el('div', 'table-scroll', table), el('p', 'muted fine', 'Nur zum Ansehen: Ein falsches Recht an einem Systemschlüssel sperrt auch Windows und den Agent aus und lässt sich von hier nicht mehr zurücknehmen.'));
            d.ok.hidden = true; d.cancel.textContent = 'Schließen';
        }

        // ---- Suche ----
        const Branches = [['HKEY_LOCAL_MACHINE', 'HKEY_LOCAL_MACHINE', 'Gerät und Programme'], ['HKEY_USERS', 'HKEY_USERS', 'SYSTEM und alle angemeldeten Benutzer']];
        let hits = [], job = null, last = null, box = null, running = false, jump = null;
        function build() {
            const F = {
                text: input('', { max: 1000, label: 'Suchtext', placeholder: 'Suchtext, z. B. Muster GmbH' }), mode: select([['contains', 'Enthält'], ['exact', 'Ist genau'], ['wildcard', 'Platzhalter * und ?']], 'contains'),
                keys: check('Schlüsselnamen', true), names: check('Wertnamen', true), data: check('Daten', true), exact: check('Groß- und Kleinschreibung beachten', false),
                where: select([['all', 'Ganze Registrierung'], ['here', 'Nur ab dem gewählten Schlüssel'], ['own', 'Zweige auswählen']], 'all'),
                time: select([['', 'Jederzeit'], ['1', 'Letzte Stunde'], ['24', 'Letzte 24 Stunden'], ['168', 'Letzte 7 Tage'], ['720', 'Letzte 30 Tage'], ['own', 'Zeitraum …']], ''),
                after: input('', { type: 'datetime-local', label: 'Von' }), before: input('', { type: 'datetime-local', label: 'Bis' }),
            };
            const start = button('Suchen', '', () => running ? stop() : run()), here = el('p', 'muted fine mono reg-path');
            const branches = [...Branches, ['HKEY_CURRENT_USER', 'HKEY_CURRENT_USER', 'nur der gewählte Benutzer, wenn er angemeldet ist'], ['HKEY_CLASSES_ROOT', 'HKEY_CLASSES_ROOT', 'Dateitypen und COM, steckt schon in HKEY_LOCAL_MACHINE'], ['HKEY_CURRENT_CONFIG', 'HKEY_CURRENT_CONFIG', 'Hardwareprofil']]
                .map(([v, t, hint]) => { const c = check(t, v === 'HKEY_LOCAL_MACHINE' || v === 'HKEY_USERS', null, hint); c.value = v; return c; });
            const types = Types.map(t => { const c = check(t, true); c.value = t; return c; });
            const own = el('div', 'reg-find-checks', ...branches), range = el('div', 'form-row', field('Von', F.after), field('Bis', F.before));
            const more = el('details', 'reg-find-more', el('summary', null, 'Mehr Filter'),
                el('div', 'reg-find-grid', field('Geändert', F.time, 'Windows merkt sich die letzte Änderung je Schlüssel, nicht je Wert.'), field('Art der Suche', F.mode)), range,
                el('fieldset', 'checks reg-find-types', el('legend', null, 'Werttypen'), ...types), F.exact);
            const status = el('p', 'muted reg-find-status'), bar = el('div', 'scan-progress busy', el('span')); bar.hidden = true;
            const table = el('table', 'devices tool-table'), head = el('tr'), body = el('tbody');
            table.dataset.cols = 'registry-search';
            head.append(...['Schlüssel', 'Treffer in', 'Name', 'Typ', 'Daten', 'Geändert'].map(t => el('th', null, t)), el('th'));
            table.append(el('thead', null, head), body);
            const scroll = el('div', 'table-scroll reg-find-list', table);
            const d = window.bastionDialog('Registrierung durchsuchen', 'wide reg-find');
            d.d.dataset.noDraft = '';
            const csv = button('Als CSV', 'secondary', exportCsv), reg = button('Als .reg', 'secondary', () => download({ search: job }, fileName('Treffer')));
            csv.disabled = reg.disabled = true;
            d.content.append(el('div', 'reg-find-line', el('label', 'field', F.text), start), el('div', 'reg-find-line', F.keys, F.names, F.data, el('span', 'remote-spacer'), F.where), here, own, more, status, bar, scroll);
            d.cancel.textContent = 'Schließen'; d.ok.remove(); d.actions.prepend(csv, reg, el('span', 'remote-spacer'));

            const show = () => {
                own.hidden = F.where.value !== 'own'; range.hidden = F.time.value !== 'own';
                here.hidden = F.where.value !== 'here'; here.textContent = page.path();
            };
            F.where.addEventListener('change', show); F.time.addEventListener('change', show);
            F.text.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); if (!running) run(); } });
            const row = h => {
                const tr = el('tr', null, el('td', 'mono reg-find-path', ...h.path.split('\\').flatMap((t, i) => i ? ['\\', el('wbr'), t] : [t])), el('td', null, What[h.what]), el('td', 'mono', h.name === null || h.name === undefined ? '–' : h.name || '(Standard)'), el('td', null, h.type || '–'), el('td', 'mono reg-data', h.display || '–'), el('td', null, h.changed ? new Date(h.changed).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '–'),
                    el('td', 'files-actions', iconButton(Copy, 'Pfad kopieren', () => copy(h.path, 'Pfad kopiert.')), iconButton(Goto, 'Im Editor zeigen', () => go(h))));
                tr.children[0].title = h.path; if (h.display) tr.children[4].title = h.display;
                tr.addEventListener('click', e => { if (!e.target.closest('button') && !String(getSelection())) go(h); });
                return tr;
            };
            const filter = window.bastionFilter.attach(table, { items: () => hits, row, change: () => { foot.reset(); draw(); } });
            const foot = window.bastionPaging.footerAfter(scroll, 'registry-search', () => draw());
            function draw() {
                const part = foot.slice(filter.apply(hits));
                if (part.length) { body.replaceChildren(...part.map(row)); return; }
                const td = el('td', 'empty', running ? 'Noch keine Treffer.' : last ? 'Nichts gefunden.' : 'Die Suche läuft am Gerät mit niedriger Priorität und zeigt Treffer, sobald sie da sind.'); td.colSpan = 7;
                body.replaceChildren(el('tr', null, td));
            }
            async function go(h) { d.d.close(); await page.open(h.path, h.name); }
            function query() {
                const hours = Number(F.time.value), date = i => i.value ? new Date(i.value).toISOString() : null, chosen = types.filter(c => c.input.checked);
                return {
                    text: F.text.value, mode: F.mode.value, keys: F.keys.input.checked, names: F.names.input.checked, data: F.data.input.checked, matchCase: F.exact.input.checked,
                    types: chosen.length === types.length ? [] : chosen.map(c => c.value), after: F.time.value === 'own' ? date(F.after) : hours ? new Date(Date.now() - hours * 3600e3).toISOString() : null, before: F.time.value === 'own' ? date(F.before) : null,
                    roots: F.where.value === 'here' ? [page.path()] : F.where.value === 'own' ? branches.filter(c => c.input.checked).map(c => c.value) : Branches.map(b => b[0]), user: page.user() || null,
                };
            }
            const say = (text, bad) => { status.textContent = text; status.className = (bad ? 'form-error' : 'muted') + ' reg-find-status'; };
            const buttons = () => { start.textContent = running ? 'Abbrechen' : 'Suchen'; start.classList.toggle('secondary', running); bar.hidden = !running; csv.disabled = reg.disabled = running || !hits.length; };
            async function stop() { if (job) await page.call('Stop', { job }, true).catch(() => { }); }
            async function run() {
                if (!types.some(c => c.input.checked)) { say('Bitte mindestens einen Werttyp ankreuzen.', true); return; }
                hits = []; foot.reset(); running = true; last = null; say('Suche beginnt …'); buttons(); draw();
                try {
                    job = (await page.call('Search', { query: JSON.stringify(query()) }, true)).data.id;
                    const mine = job;
                    for (let from = 0, misses = 0; mine === job;) {
                        let s;
                        // Ein kurzer Aussetzer der Verbindung beendet die Suche am Gerät nicht.
                        try { s = (await page.call('Job', { job, from })).data; misses = 0; } catch (e) { if (++misses > 4) throw e; await wait(1500); continue; }
                        from = s.next; last = s;
                        if (s.hits?.length) { hits.push(...s.hits); draw(); }
                        const seen = `${num(s.keys)} Schlüssel und ${num(s.values)} Werte durchsucht`;
                        if (!s.done) { say(`${num(hits.length)} Treffer · ${seen}${s.current ? ` · ${s.current}` : ''}`); status.title = s.current || ''; if ((s.hits?.length ?? 0) < 200) await wait(700); continue; }
                        const denied = s.denied ? ` · ${num(s.denied)} Schlüssel sperrt Windows auch für SYSTEM` : '';
                        say(s.error === 'Abgebrochen.' ? `Abgebrochen. ${num(hits.length)} Treffer bis dahin · ${seen}` : s.error ? bastionSay(s.error) : s.capped ? `Mehr als ${num(hits.length)} Treffer, die Suche hat hier aufgehört. Bitte genauer suchen.` : `${num(hits.length)} Treffer · ${seen}${denied}`, s.error && s.error !== 'Abgebrochen.');
                        break;
                    }
                } catch (e) { last = {}; say(e.message, true); }
                running = false; buttons(); draw();
            }
            function exportCsv() {
                const rows = filter.apply(hits);
                // Zellen, die eine Tabellenkalkulation als Formel lesen würde, bekommen einen Apostroph davor.
                const cell = v => { let t = String(v ?? '').replace(/\r?\n/g, ' '); if (/^[=+\-@\t]/.test(t) && !/^-?\d+([.,]\d+)?$/.test(t)) t = "'" + t; return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
                const lines = [['Schlüssel', 'Treffer in', 'Name', 'Typ', 'Daten', 'Geändert'], ...rows.map(h => [h.path, What[h.what], h.name === '' ? '(Standard)' : h.name, h.type, h.display, h.changed ? new Date(h.changed).toLocaleString(bastionLang.dates) : ''])];
                save(new Blob(['\ufeff' + lines.map(l => l.map(cell).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }), `${page.device}-registrierung-${stamp()}.csv`);
                window.bastionToast(`${num(rows.length)} Treffer exportiert.`, 'ok');
            }
            jump = where => { F.where.value = where; show(); F.text.focus(); F.text.select(); };
            draw(); buttons(); show();
            return d.d;
        }
        /** where = all oder here. Das Fenster behält Suche und Treffer, wenn man zwischendurch einen Treffer ansieht. */
        function search(where = 'all') {
            if (!box) {
                box = build();
                // bastionDialog räumt sich beim Schließen selbst weg, dieses Fenster soll wiederkommen.
                box.addEventListener('close', () => document.body.append(box));
            } else if (!box.open) box.showModal();
            if (!running) jump(where);
        }

        return { search, permissions, exportKey: path => download({ path }, fileName(path.split('\\').pop())) };
    };
})();
