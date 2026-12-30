// Seite „Bibliothek“ (ab 0.111.0): Skripte mit Kategorien, Community und Quellen. Fenster zum Bearbeiten, Prüfen und Teilen stehen in library-edit.js, SNMP-Vorlagen in library-snmp.js.
//   /library?open=Kennung        öffnet dieses Skript
//   /library?review=Kennung      öffnet es zum Prüfen
(() => {
    'use strict';
    const root = document.querySelector('[data-lb]');
    if (!root) return;
    const { el, icon, button, iconButton, field, input, select, check, finds } = window.bastionDom, K = window.bastionScripts, E = window.bastionScriptEdit, { Icons, raw, badge, when, get, post, act, withIcon, Dash } = K;
    const $ = s => root.querySelector(s), search = $('[data-lb-q]'), filters = Object.fromEntries([...root.querySelectorAll('[data-lb-f]')].map(s => [s.dataset.lbF, s])), asked = new URLSearchParams(location.search);
    const may = right => window.bastionMay('library.' + right), has = (value, values) => window.bastionPick.has(value, values);
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const cell = (...kids) => el('td', null, ...kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
    const title = (d, name, about, click) => {
        const b = click ? raw('button', 'link-button', name) : raw('strong', null, name); if (click) { b.type = 'button'; b.addEventListener('click', click); }
        return el('td', 'host', el('div', 'lb-n', icon(d), el('div', null, b, about && raw('small', null, about))));
    };
    const uses = r => [r.checks && badge('mon', 'Monitoring'), ' ', r.jobs && badge('job', 'Job'), ' ', r.workflows && badge('flow', 'Workflow')];
    const useKeys = r => [r.checks && 'checks', r.jobs && 'jobs', r.workflows && 'workflows'].filter(Boolean), Systems = { windows: 'Windows', linux: 'Linux', macos: 'macOS' };
    const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => String(a[1]).localeCompare(String(b[1]), bastionLang.numbers, { numeric: true }));
    function fill(key, entries) {
        const s = filters[key], old = s.value, first = s.options[0];
        if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
        s.replaceChildren(first, ...entries.map(([v, t]) => new Option(t, v))); s.value = old;
    }
    /** Tabelle mit Filter, Sortieren und Blättern. load() liefert die Zeilen, null = nichts Neues. */
    function table(key, { match = () => true, row, none, load, sorts, bulk, after }) {
        const t = $('table.pm-table'), body = t.tBodies[0], foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw());
        let rows = null;
        if (sorts) window.bastionSort.values(t, sorts.value, sorts.kinds);
        const restart = () => { foot.reset(); draw(); }, found = () => (rows ?? []).filter(match), filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const hits = filter.apply(found()), page = foot.slice(hits);
            body.replaceChildren(...page.map(row));
            if (!page.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            bulk?.()?.sync(); after?.(rows ?? []);
        }
        async function reload() { const r = await load(); if (r) { rows = r; filter.refresh(); draw(); } return rows; }
        search?.addEventListener('input', restart);
        for (const s of Object.values(filters)) s.addEventListener('change', restart);
        draw();
        return { t, draw, restart, reload, get rows() { return rows ?? []; } };
    }
    /** Im Hintergrund still nachladen. */
    const still = (name, load) => async () => { const r = await load(); return r && !bastionFresh.same('library-' + name, r) ? r : null; };
    const every = reload => bastionFresh.every(reload, { seconds: 30 });
    const menu = (tr, name, items, run) => tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('a, input')) return; e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, name, items(), run); });
    const dots = (name, items, run) => { const b = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = b.getBoundingClientRect(); window.bastionMenu(r.left, r.bottom, name, items(), run); }); return b; };
    const item = (...a) => window.bastionMenu.item(...a);

    // ---------- Skripte ----------
    function scripts() {
        let categories = [], current = null, inside = null;
        const box = $('[data-lb-cats]'), chipBox = $('[data-lb-chips]');
        const used = r => r.usedJobs.length + r.usedChecks.length + r.usedHeals.length, nameOf = id => categories.find(c => c.id === id)?.name ?? '';
        const Chips = [['unchecked', 'Ungeprüft', r => r.state === 'unchecked'], ['newer', 'Neue Fassung', r => r.state === 'newer'], ['unused', 'Nirgends verwendet', r => !used(r)]], on = new Set();
        const chips = Chips.map(([key, text, fits]) => { const n = el('span'), b = el('button', 'chip', text, ' ', n); b.type = 'button'; n.dataset.count = ''; b.setAttribute('aria-pressed', 'false'); b.addEventListener('click', () => { if (on.has(key)) on.delete(key); else on.add(key); b.classList.toggle('active', on.has(key)); b.setAttribute('aria-pressed', on.has(key)); t.restart(); }); return { key, fits, b, n }; });
        chipBox.append(...chips.map(c => c.b));
        const inCategory = r => current === null || (current === '' ? !r.category : r.category === current);
        const rowsBut = r => (![...on].length || chips.filter(c => on.has(c.key)).every(c => c.fits(r))) && has(filters.use.value, useKeys(r).length ? useKeys(r) : ['none']) && has(filters.language.value, r.language) && has(filters.origin.value, originKey(r)) && (!search.value.trim() || finds(`${r.name}\n${r.description}\n${r.author}`, search.value) || inside?.q === search.value.trim() && inside.ids.has(r.id));
        const originKey = r => r.origin === 'own' ? 'own' : r.origin === 'community' ? 'community' : r.originName, originText = r => r.origin === 'own' ? 'Eigenes' : r.origin === 'community' ? 'Community' : r.originName;
        const usedIn = r => [[r.usedJobs, 'Job', 'Jobs'], [r.usedChecks, 'Check', 'Checks'], [r.usedHeals, 'Selbstheilung', 'Selbstheilungen']].filter(([l]) => l.length).map(([l, one, many]) => `${l.length} ${bastionSay(l.length === 1 ? one : many)}`).join(', ');
        const reload = () => t.reload(), openRow = r => r.state === 'unchecked' ? E.review(r.id, reload) : E.open(r.id, reload);
        let ids = 0;
        search.addEventListener('input', () => {
            clearTimeout(ids); const q = search.value.trim();
            if (q.length > 2) ids = setTimeout(async () => { const r = await get('Find', { q }); if (r && q === search.value.trim()) { inside = { q, ids: new Set(r.ids) }; t.draw(); } }, 350);
        });

        const bulk = bastionBulk($('table.pm-table'), {
            need: 'library.delete', one: 'Skript', many: 'Skripte', text: 'Alle Fassungen verschwinden mit. Skripte, die ein Job, ein Check oder eine Selbstheilung noch benutzt, lassen sich nicht löschen.', remove: async r => post('Delete', { ids: r.id }), done: reload,
            actions: [
                { label: 'Kategorie ändern', need: 'library.edit', run: arrange },
                { label: 'Einsatz ändern', need: 'library.edit', run: place },
            ],
        });
        async function arrange(items) {
            const f = K.dialog(items.length === 1 ? 'Kategorie ändern' : `Kategorie von ${items.length} Skripten ändern`, 'lb-s'), s = E.categorySelect(categories, items.length === 1 ? items[0].category : null);
            f.content.append(field('Kategorie', s)); f.ok.textContent = 'Speichern';
            f.ok.onclick = () => f.busy(async () => { const r = await post('Arrange', { ids: items.map(i => i.id).join(','), category: s.value || 'none' }); if (!r.ok) { f.say(r.message); return; } f.d.close(); bastionToast(r.message, 'ok'); bulk.clear?.(); reload(); });
        }
        async function place(items) {
            const f = K.dialog(items.length === 1 ? 'Einsatz ändern' : `Einsatz von ${items.length} Skripten ändern`, 'lb-s'), checks = check('Monitoring', items.every(i => i.checks), null, 'Läuft als Check oder zur Selbstheilung.'), jobs = check('Job', items.every(i => i.jobs), null, 'Läuft nach Plan, von Hand am Gerät oder zur Selbstheilung.'), flows = check('Workflow', items.every(i => i.workflows), null, 'Läuft als Schritt in einem Workflow.');
            f.content.append(checks, jobs, flows); f.ok.textContent = 'Speichern';
            f.ok.onclick = () => f.busy(async () => { const r = await post('Arrange', { ids: items.map(i => i.id).join(','), checks: checks.input.checked, jobs: jobs.input.checked, workflows: flows.input.checked }); if (!r.ok) { f.say(r.message); return; } f.d.close(); bastionToast(r.message, 'ok'); reload(); });
        }

        const items = r => [
            (r.state === 'unchecked' ? item('review', Icons.eye, may('release') ? 'Prüfen und freigeben' : 'Prüfen') : r.state === 'newer' ? item('review', Icons.eye, 'Neue Fassung vergleichen') : '') + item('open', Icons.pen, may('edit') ? 'Bearbeiten' : 'Ansehen') + (may('edit') ? item('copy', Icons.copy, 'Duplizieren') : '') + item('versions', Icons.hist, 'Frühere Fassungen'),
            (may('edit') ? item('category', Icons.folder, 'Kategorie ändern') + item('place', Icons.set, 'Einsatz ändern') : '') + (r.origin === 'own' && window.bastionMay('community.share') ? item('share', Icons.share, 'Mit der Community teilen') : '') + (r.state !== 'unchecked' && window.bastionMay('commands.manage.edit') ? item('command', Icons.keep, 'Als KI-Befehl speichern') : '') + (r.state !== 'unchecked' && may('release') ? item('lock', Icons.lock, 'Freigabe zurücknehmen') : ''),
            may('delete') && item('delete', Icons.bin, 'Löschen', '', 'danger'),
        ];
        const pick = r => what => ({
            open: () => E.open(r.id, reload), review: () => E.review(r.id, reload), copy: () => E.open(r.id, reload, { copy: true }), versions: () => E.versions(r.id, reload), category: () => arrange([r]), place: () => place([r]), share: () => window.bastionShare('script', r.id, r.name), command: () => window.bastionScripts.command(r.id),
            async lock() { if (await bastionConfirm(used(r) ? 'Jobs, Checks und Selbstheilungen mit diesem Skript laufen dann nicht mehr, bis es wieder jemand freigibt.' : 'Es läuft dann nirgends mehr, bis es wieder jemand freigibt.', { title: `Freigabe von „${r.name}“ zurücknehmen?`, ok: 'Zurücknehmen', danger: true }) && (await act('Lock', { id: r.id })).ok) reload(); },
            async delete() { if (await bastionConfirm('Alle Fassungen verschwinden mit.', { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true }) && (await act('Delete', { ids: r.id })).ok) reload(); },
        })[what]();
        const t = table('library', {
            none: 'Noch kein Skript. Zieh Dateien hierher, schreib ein neues oder sieh dich in der Community um.', bulk: () => bulk, sorts: { value: (r, key) => key === 'updated' ? r.updated : undefined, kinds: { updated: 'date' } },
            match: r => inCategory(r) && rowsBut(r),
            after(rows) { for (const c of chips) c.n.textContent = rows.filter(c.fits).length; drawCategories(rows); const n = root.querySelector('[data-lb-n="scripts"]'); if (n && rows.length) n.textContent = rows.length; },
            load: still('scripts', async () => {
                const r = await get('Scripts'); if (!r) return null;
                categories = r.categories; fill('language', pairs(r.scripts.map(s => [s.language, s.language]))); fill('origin', pairs(r.scripts.map(s => [originKey(s), bastionSay(originText(s))])));
                return r.scripts;
            }),
            row(r) {
                const state = el('span', 'jb-states', r.state === 'unchecked' ? badge('warn', 'Ungeprüft') : badge('ok', 'Freigegeben'), r.state === 'newer' && badge('info', 'Neue Fassung')), where = used(r) ? raw('span', null, usedIn(r)) : null;
                if (where) where.dataset.tip = [...r.usedJobs, ...r.usedChecks, ...r.usedHeals].slice(0, 12).join('\n');
                const first = r.state === 'unchecked' ? withIcon(Icons.eye, 'Prüfen', 'secondary small', () => E.review(r.id, reload)) : r.state === 'newer' ? withIcon(Icons.eye, 'Vergleichen', 'secondary small', () => E.review(r.id, reload)) : iconButton(may('edit') ? Icons.pen : Icons.eye, may('edit') ? 'Bearbeiten' : 'Ansehen', () => E.open(r.id, reload));
                const tr = el('tr', null, bulk.cell(r.id, r.name, r), title(Icons.code, r.name, r.description, () => openRow(r)), mark(cell(state), bastionSay(r.state === 'unchecked' ? 'Ungeprüft' : r.state === 'newer' ? 'Neue Fassung' : 'Freigegeben')), cell(r.category ? raw('span', null, nameOf(r.category)) : el('span', 'muted', 'Ohne Kategorie')), 
                    mark(cell(...(r.checks || r.jobs || r.workflows ? uses(r) : [el('span', 'muted', 'Nicht gewählt')])), [r.checks && bastionSay('Monitoring'), r.jobs && bastionSay('Job'), r.workflows && bastionSay('Workflow')].filter(Boolean).join(', ') || bastionSay('Nicht gewählt')), cell(badge('outline', r.language)),
                    mark(cell(el('span', 'lb-src', icon(r.origin === 'own' ? Icons.pen : r.origin === 'community' ? Icons.people : Icons.git), r.origin === 'own' || r.origin === 'community' ? el('span', null, originText(r)) : raw('span', null, r.originName))), bastionSay(originText(r))),
                    mark(cell(where), where ? usedIn(r) : Dash, used(r)), mark(cell(el('span', 'nowrap', when(r.updated)), raw('small', 'muted block', r.by)), undefined, r.updated),
                    el('td', 'asg-actions', first, dots(r.name, () => items(r), pick(r))));
                tr.sortItem = r; tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) openRow(r); });
                menu(tr, r.name, () => items(r), pick(r));
                return tr;
            },
        });

        // ---- Kategorien ----
        function drawCategories(rows) {
            const count = fits => rows.filter(rowsBut).filter(fits).length, edit = may('categories');
            const entry = (key, text, n, c) => {
                const b = el('button', 'lb-cat' + (current === key ? ' on' : ''), c ? raw('span', null, text) : el('span', null, text), el('b', null, n)); b.type = 'button'; b.setAttribute('aria-pressed', current === key);
                b.addEventListener('click', () => { current = key; t.restart(); });
                if (!c || !edit) return b;
                const line = el('div', 'lb-cat-line', b, el('span', 'lb-cat-tools', iconButton(Icons.pen, 'Kategorie umbenennen', () => rename(c), 'small'), iconButton(Icons.bin, 'Kategorie löschen', () => drop(c), 'small danger')));
                line.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, c.name, [item('edit', Icons.pen, 'Umbenennen'), item('delete', Icons.bin, 'Löschen', '', 'danger')], what => what === 'edit' ? rename(c) : drop(c)); });
                return line;
            };
            box.replaceChildren(el('h3', null, el('span', null, 'Kategorien'), edit && iconButton(Icons.plus, 'Neue Kategorie', () => rename(null))), entry(null, 'Alle', count(() => true)), ...categories.map(c => entry(c.id, c.name, count(r => r.category === c.id), c)), entry('', 'Ohne Kategorie', count(r => !r.category)));
        }
        async function rename(c) {
            const name = await bastionPrompt(c ? 'So heißt die Kategorie künftig.' : 'Unter diesem Namen ordnest du Skripte.', c?.name ?? '', { title: c ? 'Kategorie umbenennen' : 'Neue Kategorie', ok: 'Speichern' });
            if (name && name !== c?.name && (await act('Category', { id: c?.id, name })).ok) reload();
        }
        async function drop(c) { if (await bastionConfirm('Die Skripte darin bleiben und stehen danach unter „Ohne Kategorie“.', { title: `Kategorie „${c.name}“ löschen?`, ok: 'Löschen', danger: true }) && (await act('DeleteCategory', { id: c.id })).ok) { if (current === c.id) current = null; reload(); } }

        // ---- Öffnen und Hineinziehen ----
        Object.assign(actions, { new: () => E.open(null, reload, { category: current || null }), import: () => E.importer(reload, { files: () => E.drop([], reload, categories) }) });
        if (may('edit')) {
            let deep = 0; const shade = el('div', 'lb-drop', icon(Icons.down), el('strong', null, 'Skripte hier ablegen'), el('span', null, 'Bastion erkennt die Sprache von selbst.')); shade.hidden = true; document.body.append(shade);
            const files = e => [...e.dataTransfer?.types ?? []].includes('Files'), hide = () => { deep = 0; shade.hidden = true; };
            addEventListener('dragenter', e => { if (files(e)) { deep++; shade.hidden = !!document.querySelector('dialog:modal'); } });
            addEventListener('dragleave', e => { if (files(e) && --deep <= 0) hide(); });
            addEventListener('dragover', e => { if (files(e)) e.preventDefault(); });
            addEventListener('drop', e => { if (!files(e)) return; e.preventDefault(); hide(); if (!document.querySelector('dialog:modal')) E.drop([...e.dataTransfer.files], reload, categories, current || null); });
        }
        /** Ein Skript aus dem KI-Chat, siehe ai-chat.js. */
        function fromAi() {
            let preset = null;
            try { preset = JSON.parse(sessionStorage.getItem('bastion.library.new')); sessionStorage.removeItem('bastion.library.new'); } catch { /* dann eben leer */ }
            E.open(null, reload, { preset });
        }
        reload().then(() => {
            const id = asked.get('open'), look = asked.get('review');
            if (id || look) history.replaceState(null, '', location.pathname);
            if (look) E.review(look, reload); else if (id) E.open(id, reload); else if (asked.has('new') || asked.has('add')) { history.replaceState(null, '', location.pathname); if (asked.get('new') === 'ai') fromAi(); else if (asked.has('add')) E.drop([], reload, categories); else actions.new(); }
        });
        every(reload);
    }

    // ---------- Quellen ----------
    function sources() {
        const Types = { repo: ['GitHub-Repo', Icons.git], file: ['Einzelnes Skript', Icons.link], gist: ['Gist', Icons.link] };
        const reload = () => t.reload(), edit = may('sources');
        const bulk = bastionBulk($('table.pm-table'), { need: 'library.sources', take: true, one: 'Quelle', many: 'Quellen', text: 'Schon importierte Skripte bleiben, bekommen aber keine neuen Fassungen mehr.', remove: r => post('DeleteSource', { ids: r.id }), done: reload });
        const browse = r => E.browse(r.id, reload);
        const items = r => [item('browse', Icons.eye, 'Durchsuchen') + (may('import') ? item('check', Icons.again, 'Jetzt nachsehen') : '') + item('github', Icons.open, 'Auf GitHub ansehen'), edit && item('edit', Icons.pen, 'Bearbeiten') + item('delete', Icons.bin, 'Entfernen', '', 'danger')];
        const pick = r => async what => ({
            browse: () => browse(r), github: () => open(r.link, '_blank', 'noopener'), edit: () => E.source(r, reload), async check() { bastionToast('Bastion sieht nach …'); await act('Check', { source: r.id }); reload(); },
            async delete() { if (await bastionConfirm('Schon importierte Skripte bleiben, bekommen aber keine neuen Fassungen mehr.', { title: `„${r.name}“ entfernen?`, ok: 'Entfernen', danger: true }) && (await act('DeleteSource', { ids: r.id })).ok) reload(); },
        })[what]();
        const under = r => [r.link.replace(/^https:\/\//, ''), r.hasToken && bastionSay('Lese-Token hinterlegt')].filter(Boolean).join(' · ');
        const t = table('library-sources', {
            none: 'Noch keine Quelle.', bulk: () => bulk, sorts: { value: (r, key) => key === 'checked' ? r.checked ?? 0 : r[key], kinds: { checked: 'date' } },
            load: still('sources', async () => (await get('Sources'))?.sources),
            row(r) {
                const daily = check('', r.daily), box = el('label', 'asg-switch small', daily.input, el('span', 'asg-switch-track')); daily.input.setAttribute('role', 'switch'); daily.input.setAttribute('aria-label', 'Täglich nachsehen'); daily.input.disabled = !edit; daily.input.dataset.noDirty = '';
                daily.input.addEventListener('change', async () => { const a = await act('Source', { source: r.id, daily: daily.input.checked }); if (!a.ok) daily.input.checked = r.daily; reload(); });
                const seen = cell(r.checked ? when(r.checked) : el('span', 'muted', 'Noch nie'), r.error && el('small', 'av-error block', r.error)), name = title(Types[r.type][1], r.name, null, () => browse(r)); name.querySelector('.lb-n > div').append(raw('small', null, under(r)));
                const tr = el('tr', null, bulk.cell(edit ? r.id : null, r.name, r), name, cell(badge('outline', Types[r.type][0])), cell(r.license ? raw('span', null, r.license) : r.checked && badge('warn', 'Keine Angabe')), mark(cell(String(r.scripts)), undefined, r.scripts), mark(cell(r.imported ? String(r.imported) : ''), undefined, r.imported),
                    mark(cell(r.newer > 0 && badge('info', `${r.newer} neu`)), undefined, r.newer), mark(seen, undefined, r.checked ?? 0), mark(el('td', null, box), bastionSay(r.daily ? 'An' : 'Aus')), el('td', 'asg-actions', withIcon(Icons.eye, 'Durchsuchen', 'secondary small', () => browse(r)), dots(r.name, () => items(r), pick(r))));
                tr.sortItem = r; tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) browse(r); }); menu(tr, r.name, () => items(r), pick(r));
                return tr;
            },
        });
        actions.source = () => E.source(null, reload);
        reload(); every(reload);
    }

    const actions = {};
    document.addEventListener('click', e => { const b = e.target.closest('[data-lb-act]'); if (b) actions[b.dataset.lbAct]?.(); });
    window.bastionLibrary = { root, $, search, filters, table, cell, mark, title, still, every, menu, dots, item, fill, pairs, has, may, actions };
    ({ scripts, sources, snmp: () => { } })[root.dataset.lb]();
})();
