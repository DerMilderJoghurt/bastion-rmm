// Bibliothek (ab 0.111.0): Prüfen und Freigeben, neue Fassung vergleichen, Importieren, Quellen, Teilen, Melden, Dateien hinzufügen und Testen am Gerät.
(() => {
    'use strict';
    const { el, icon, iconButton, field, input, select, check, finds, copy } = window.bastionDom, K = window.bastionScripts, E = window.bastionScriptEdit, { Icons, Stars, Dash, raw, badge, when, get, post, act, withIcon } = K;
    const may = right => window.bastionMay('library.' + right), Systems = { windows: 'Windows', linux: 'Linux', macos: 'macOS' };
    const kv = rows => el('div', 'lb-kv', ...rows.filter(r => r && r[1]).flatMap(([k, v]) => [el('span', null, k), v instanceof Node ? el('div', null, v) : raw('div', null, String(v))]));
    const short = hash => hash ? hash.slice(0, 7) : '', origin = r => r.origin === 'own' ? bastionSay('Eigenes') : r.origin === 'community' ? bastionSay('Community') : r.originName;
    const quiet = f => { f.d.dataset.noDraft = f.d.dataset.noDirty = ''; return f; };
    const github = link => { const a = el('a', 'button secondary small', icon(Icons.open), ' ', el('span', null, 'Auf GitHub ansehen')); a.href = link; a.target = '_blank'; a.rel = 'noopener noreferrer'; return a; };

    /** Hinweise zum Lesen. Ein Klick auf die Zeile springt im Quelltext dorthin. */
    function hintsBox(hints, box, none = 'Nichts Auffälliges gefunden') {
        const rows = hints.map(h => { const b = el('button', 'link-button', `Zeile ${h.line}`); b.type = 'button'; b.addEventListener('click', () => K.jump(box, h.line)); return el('div', 'lb-hit', icon(Icons.warn), el('div', null, b, ' ', el('span', null, h.text), h.more && raw('small', null, h.more))); });
        return el('div', 'lb-box', el('h3', null, 'Darauf achten'), ...rows, !rows.length && el('div', 'lb-hit g', icon(Icons.ok), el('div', null, none)), el('small', 'muted', 'Die Hinweise sind eine Lesehilfe und ersetzen das Lesen nicht.'));
    }
    const marks = hints => Object.fromEntries(hints.map(h => [h.line, 'w']));
    const setup = d => [['Sprache', E.languageOf(d)], ['System', d.platforms.map(p => Systems[p]).join(', ')], ['Läuft als', bastionSay(d.user ? 'Angemeldeter Benutzer' : 'SYSTEM')], ['Eingaben', d.inputs.map(i => i.label + (i.default ? ` (${i.type === 'password' ? Stars : i.default})` : '')).join(', ')], ['Rückgaben', d.outputs.map(o => o.label).join(', ')], ['Selbstheilung', d.heal?.enabled ? bastionSay('Startet ein zweites Skript') : '']];
    /** Das zweite Skript einer Selbstheilung läuft mit, also gehört es zum Lesen dazu. */
    const healCode = d => d.heal?.enabled && d.heal.code ? el('div', null, el('h3', null, 'Skript der Selbstheilung'), K.code(d.heal.code, { shell: d.heal.shell })) : null;
    const read = (text, f, more = () => true) => { const c = check(text, false, on => { f.ok.disabled = !on || !more(); }); f.ok.disabled = true; return c; };

    // ---------- Prüfen, vergleichen und freigeben ----------
    async function review(id, done) {
        const r = await get('Review', { id }); if (!r) return;
        const d = r.definition, isNew = !!r.diff, f = quiet(K.dialog(isNew ? 'Neue Fassung vergleichen' : 'Prüfen und freigeben', 'lb-edit')); f.head.after(raw('small', 'muted', r.name));
        const text = isNew ? K.code('', { rows: r.diff, shell: d.shell }) : K.code(d.script, { shell: d.shell, marks: marks(r.hints) }), side = el('div', 'lb-side');
        if (isNew) {
            const plus = r.diff.filter(x => x.kind === 'add').length, minus = r.diff.filter(x => x.kind === 'del').length;
            f.content.append(el('p', 'notice info-box', el('strong', null, `Auf deinen Geräten läuft weiter die Fassung vom ${when(r.release.committed ?? r.release.created, true)}.`), ' ', el('span', null, r.places.length ? 'Erst mit der Freigabe wechseln sie zur neuen.' : 'Benutzt wird das Skript gerade nirgends.')));
            side.append(el('div', 'lb-box', el('h3', null, 'Was sich ändert'), kv([
                ['Bisher', `${short(r.release.commit) || `${bastionSay('Fassung')} ${r.release.number}`}, ${when(r.release.committed ?? r.release.created, true)}`], ['Freigegeben von', r.release.releasedBy], ['Neu', `${short(r.current.commit) || `${bastionSay('Fassung')} ${r.current.number}`}, ${when(r.current.committed ?? r.current.created, true)}`],
                ['Zeilen', el('span', null, el('span', 'lb-plus', `${plus} neu`), ', ', el('span', 'lb-minus', `${minus} entfernt`))], ['Verwendet in', r.places.join(', ')],
            ]), ...r.other.map(t => el('div', 'lb-hit', icon(Icons.warn), el('div', null, t))), !plus && !minus && el('p', 'muted', 'Der Quelltext ist gleich.'), r.link && github(r.link)));
        } else side.append(el('div', 'lb-box', el('h3', null, 'Herkunft'), kv([['Quelle', origin(r)], ['Autor', r.author], ['Datei', r.path], ['Fassung', [short(r.current.commit), when(r.current.committed ?? r.current.created, true)].filter(Boolean).join(', ')], ['Lizenz', r.origin === 'own' ? '' : r.license || bastionSay('Keine Angabe')], ...setup(d)]), r.link && github(r.link)));
        side.append(hintsBox(r.hints, text, isNew ? 'Nichts Auffälliges in den neuen Zeilen' : undefined));
        if (r.mayRelease) { const tried = el('div', 'lb-box'); testPanel(tried, () => ({ script: id, definition: null, platforms: d.platforms, asking: { inputs: d.inputs, mask: d.mask }, view: d.view })); side.append(tried); }
        f.content.append(...[r.description && raw('p', 'muted', r.description), el('div', 'lb-rev', el('div', 'lb-side', text, healCode(d)), side)].filter(Boolean));
        f.cancel.textContent = 'Später'; f.ok.textContent = isNew ? 'Neue Fassung freigeben' : 'Freigeben';
        if (r.mayRelease) f.content.append(read(isNew ? 'Ich habe die Änderungen gelesen. Die neue Fassung darf auf Geräten laufen.' : 'Ich habe das Skript gelesen. Es darf auf Geräten mit vollen Rechten laufen.', f), el('p', 'muted fine', 'Freigeben braucht ein eigenes Recht und geht nur hier in der Oberfläche, nicht über API oder MCP. Bastion merkt sich, wer welche Fassung wann freigegeben hat.'));
        else { f.ok.hidden = true; f.cancel.textContent = 'Schließen'; f.content.append(el('p', 'notice info-box', 'Freigeben darf nur, wer das Recht dafür hat.')); }
        f.left(!isNew && may('delete') && withIcon(Icons.bin, 'Skript verwerfen', 'secondary danger-text', async () => { if (await bastionConfirm('Es verschwindet aus der Bibliothek.', { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true }) && (await act('Delete', { ids: id })).ok) { f.d.close(); done?.(); } }),
            isNew && r.mayRelease && withIcon(Icons.skip, 'Diese Fassung überspringen', 'secondary', async () => { if (await bastionConfirm('Es bleibt bei der freigegebenen Fassung. Kommt später eine weitere, meldet Bastion sich wieder.', { title: 'Diese Fassung überspringen?', ok: 'Überspringen' }) && (await act('Skip', { id })).ok) { f.d.close(); done?.(); } }),
            isNew && withIcon(Icons.hist, 'Frühere Fassungen', 'secondary', () => E.versions(id, () => { f.d.close(); done?.(); })), !isNew && may('edit') && withIcon(Icons.pen, 'Bearbeiten', 'secondary', () => { f.d.close(); E.open(id, done); }));
        f.ok.onclick = () => f.busy(async () => { const a = await post('Release', { id, version: r.current.id }); if (!a.ok) { f.say(a.message); return; } f.d.close(); bastionToast(a.message, 'ok'); done?.(); });
    }

    // ---------- Auf einem Gerät testen ----------
    let devices = null, last = '';
    /** what() liefert { script, name, definition, asking, view } im Augenblick des Starts. */
    async function testPanel(box, what, take) {
        box.append(el('h3', null, 'Erst ausprobieren'));
        devices ??= get('Devices'); const every = (await devices)?.devices; if (!every) { devices = null; return; }
        const systems = what().platforms ?? [], list = every.filter(d => d.online && (!systems.length || systems.includes(d.platform)));
        const pick = select([['', 'Gerät wählen …'], ...list.map(d => [d.id, d.customer ? `${d.hostname} (${d.customer})` : d.hostname])], list.some(d => d.id === last) ? last : ''); pick.dataset.search = ''; for (const o of [...pick.options].slice(1)) o.translate = false;
        const first = what(), m = K.mask(first.asking), out = el('div', 'lb-side'), say = el('p', 'av-error'); out.hidden = say.hidden = true;
        const go = withIcon(Icons.run, 'Auf diesem Gerät testen', 'secondary small', async () => {
            const wrong = !pick.value ? 'Wähle ein Gerät.' : m.problem(); say.hidden = !wrong; say.textContent = wrong ?? ''; if (wrong) return;
            last = pick.value; go.disabled = true; const now = what();
            await K.follow(out, () => post('Test', { agent: pick.value, script: now.script, name: now.name, definition: now.definition, values: m.read() }, true), now.view, take); go.disabled = false;
        });
        if (!list.length) { box.append(el('p', 'muted', 'Gerade ist kein passendes Gerät verbunden.')); return; }
        box.append(pick, ...(m.count ? [m.box] : []), el('div', null, go), say, el('small', 'muted', 'Läuft einmal, mit vollen Rechten. Die Ausgabe erscheint hier.'), out);
    }
    function test({ script, name, definition, take }) {
        const f = quiet(K.dialog('Auf Gerät testen', 'lb-m')), box = el('div', 'lb-side lb-test'); f.head.after(raw('small', 'muted', name || bastionSay('Neues Skript'))); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
        f.content.append(el('p', 'muted', 'Es läuft, was gerade im Editor steht, auch ohne Speichern.'), box);
        testPanel(box, () => ({ script, name, definition, platforms: definition.platforms, asking: { inputs: definition.inputs, mask: definition.mask }, view: definition.view }), take);
    }

    // ---------- Ansehen und importieren ----------
    async function preview(source, path, done) {
        bastionToast('Wird geladen …'); const r = await get('File', { source: source.id, path }); if (!r) return;
        const d = r.definition, f = quiet(K.dialog(r.name, 'lb-edit')); f.head.translate = false;
        const text = K.code(d.script, { shell: d.shell, marks: marks(r.hints) });
        const uses = el('span', null, r.checks && badge('mon', 'Monitoring'), ' ', r.jobs && badge('job', 'Job'), ' ', r.workflows && badge('flow', 'Workflow'));
        f.content.append(el('p', 'notice warn-box', el('strong', null, 'Ungeprüft, von GitHub.'), ' ', el('span', null, 'Vor dem Import siehst du hier den ganzen Code. Bastion übernimmt genau diese Fassung.')), ...[r.description && raw('p', 'muted', r.description)].filter(Boolean),
            el('div', 'lb-rev', el('div', 'lb-side', text, healCode(d)), el('div', 'lb-side', el('div', 'lb-box', el('h3', null, 'Angaben'), kv([['Autor', r.author], ['Datei', r.path], ['Lizenz', r.license || bastionSay('Keine Angabe')], ['Einsatz', (r.checks || r.jobs) && uses], ...setup(d), ['Erstellt', when(Date.parse(r.created) || null, true)], ['Geändert', when(Date.parse(r.changed) || r.committed, true)], ['Fassung', short(r.commit)]]), r.link && github(r.link)), hintsBox(r.hints, text))));
        f.cancel.textContent = 'Schließen'; 
        const take = async release => f.busy(async () => {
            const a = await post('Import', { source: source.id, paths: path, category: null }); if (!a.ok) { f.say(a.message); return; }
            const id = a.extra.id;
            if (release && id) {
                // Zwischen Ansehen und Importieren kann auf GitHub etwas Neues stehen. Freigegeben wird nur, was hier zu lesen war.
                const now = await get('Review', { id });
                if (!now || now.definition.script !== d.script || JSON.stringify(now.definition.heal) !== JSON.stringify(d.heal)) { f.d.close(); done?.(); bastionToast('Inzwischen gibt es eine neuere Fassung. Bitte lies sie noch einmal.', 'error', 8000); review(id, done); return; }
                const ok = await post('Release', { id, version: now.current.id }); if (!ok.ok) { f.say(ok.message); done?.(); return; }
                bastionToast('Importiert und freigegeben.', 'ok');
            } else bastionToast(a.message, 'ok', 8000);
            f.d.close(); done?.();
        });
        f.ok.hidden = true;
        if (r.known) { f.actions.append(withIcon(Icons.open, 'In der Bibliothek öffnen', '', () => { f.d.close(); E.open(r.known, done); })); return; }
        if (!may('import')) return;
        const plain = withIcon(Icons.down, r.mayRelease ? 'Nur importieren' : 'Importieren', r.mayRelease ? 'secondary' : '', () => take(false)); f.ok.before(plain);
        if (r.mayRelease) { f.ok.hidden = false; f.ok.textContent = 'Importieren und freigeben'; f.ok.onclick = () => take(true); f.content.append(read('Ich habe das Skript gelesen. Es darf auf Geräten mit vollen Rechten laufen.', f)); }
    }
    /** Mehrere auf einmal: Kategorie und Einsatz gelten für alle. */
    async function take(source, files, done) {
        const choices = await get('Choices'); if (!choices) return;
        const own = files.some(x => x.category || x.checks || x.jobs), f = quiet(K.dialog(files.length === 1 ? 'Skript importieren' : `${files.length} Skripte importieren`, 'lb-m')), group = E.categorySelect(choices.categories, ''), checks = check('Monitoring', false), jobs = check('Job', false), flows = check('Workflow', false), keep = E.toggle('Kategorie und Einsatz aus den Angaben übernehmen', own, on => { bySelf.hidden = on; });
        if (own) group.options[0].textContent = 'Ohne Kategorie';
        const bySelf = el('div', 'lb-2', field('Kategorie', group), el('div', 'field', el('span', null, 'Einsatz'), el('div', 'lb-checks', checks, jobs, flows))); bySelf.hidden = own;
        f.content.append(...[files.length <= 12 && raw('p', 'muted', files.map(x => x.title).join(', ')), own && keep, bySelf, el('p', 'notice warn-box', el('strong', null, 'Importierte Skripte sind erst gesperrt.'), ' ', el('span', null, 'Sie stehen danach als „Ungeprüft“ in der Bibliothek und lassen sich weder in Jobs noch in Checks auswählen, bis du sie gelesen und freigegeben hast.'))].filter(Boolean));
        f.ok.textContent = 'Importieren';
        f.ok.onclick = () => f.busy(async () => {
            const r = await post('Import', { source: source.id, paths: files.map(x => x.path).join('\n'), ...(own && keep.input.checked ? {} : { category: group.value || null, checks: checks.input.checked, jobs: jobs.input.checked, workflows: flows.input.checked }) });
            if (!r.ok) { f.say([r.message, ...r.extra?.problems ?? []].join(' ')); return; }
            f.d.close(); bastionToast(r.message, 'ok', 8000); if (r.extra.problems.length) bastionToast(r.extra.problems.join('\n'), 'error', 12000); done?.();
        });
    }

    // ---------- Aus einer Quelle auswählen ----------
    async function browse(id, done) {
        const f = quiet(K.dialog('Aus GitHub importieren', 'lb-edit')); f.content.append(el('p', 'muted ac-wait', 'Die Liste wird geladen …')); f.ok.textContent = 'Importieren'; f.ok.disabled = true;
        let r = await get('Files', { source: id }); if (r && !r.checked) { await post('Check', { source: id }); r = await get('Files', { source: id }); }
        if (!r || !f.d.isConnected) { f.d.close(); return; }
        const picked = new Set(), search = input('', { type: 'search', placeholder: 'Skript suchen …', label: 'Skript suchen' }), language = select([['', 'Alle Sprachen'], ...[...new Set(r.files.map(x => x.language).filter(Boolean))].sort().map(l => [l, l])], ''), fresh = check('Nur neue', false, () => draw()), body = el('tbody'), more = el('p', 'muted fine'), Most = 200;
        const all = input('', { type: 'checkbox' }); all.setAttribute('aria-label', 'Alle auswählen');
        const hits = () => r.files.filter(x => finds(`${x.path}\n${x.title}\n${x.description}`, search.value) && (!language.value || x.language === language.value) && (!fresh.input.checked || !x.known));
        const count = () => { f.ok.disabled = !picked.size; f.ok.textContent = picked.size === 1 ? 'Ein Skript importieren' : picked.size ? `${picked.size} Skripte importieren` : 'Importieren'; const open = hits().filter(x => !x.known); all.checked = open.length > 0 && open.every(x => picked.has(x)); all.indeterminate = !all.checked && open.some(x => picked.has(x)); };
        const look = x => x.newer ? review(x.known, again) : preview(r, x.path, again), again = async () => { const now = await get('Files', { source: id }); if (now) { const had = new Set([...picked].map(x => x.path)); r = now; picked.clear(); for (const x of r.files) if (had.has(x.path) && !x.known) picked.add(x); draw(); } done?.(); };
        function draw() {
            const list = hits();
            body.replaceChildren(...list.slice(0, Most).map(x => {
                const c = input('', { type: 'checkbox' }); c.checked = picked.has(x); c.disabled = !!x.known || !may('import'); c.setAttribute('aria-label', x.path); c.addEventListener('change', () => { if (c.checked) picked.add(x); else picked.delete(x); count(); });
                const b = raw('button', 'link-button mono', x.path); b.type = 'button'; b.addEventListener('click', () => look(x));
                const tr = el('tr', null, el('td', 'sel', c), el('td', null, b), el('td', null, x.description ? raw('span', null, x.description) : raw('span', 'muted', x.title)), el('td', null, x.language), el('td', null, x.newer ? badge('info', 'Neue Fassung') : x.known && badge('ok', 'Schon importiert')));
                tr.addEventListener('click', e => { if (!e.target.closest('button, input') && !c.disabled) c.click(); }); return tr;
            }));
            if (!list.length) body.append(el('tr', null, Object.assign(el('td', 'empty-row', r.files.length ? 'Nichts passt zum Filter.' : 'Hier liegen keine Skripte.'), { colSpan: 5 })));
            more.textContent = list.length > Most ? `Gezeigt werden die ersten ${Most} von ${list.length}. Such nach einem Namen, um den Rest zu sehen.` : ''; count();
        }
        all.addEventListener('change', () => { for (const x of hits()) if (!x.known) { if (all.checked) picked.add(x); else picked.delete(x); } draw(); }); all.disabled = !may('import');
        search.addEventListener('input', draw); language.addEventListener('change', draw);
        f.head.after(raw('small', 'muted', [r.name, r.folder, r.license ? `${bastionSay('Lizenz')} ${r.license}` : '', r.committed ? `${bastionSay('Stand')} ${when(r.committed, true)}` : ''].filter(Boolean).join(' · ')));
        f.content.replaceChildren(...[r.error && el('p', 'av-error', r.error), !r.license && el('p', 'notice info-box', 'Bei dieser Quelle steht keine Lizenz. Ob du die Skripte benutzen darfst, musst du selbst klären.'), el('div', 'dev-row lb-line', el('label', 'dev-search', icon(Icons.search), search), language, fresh),
            el('div', 'table-scroll lb-files', el('table', 'devices lb-table lb-plain', el('thead', null, el('tr', null, el('th', 'sel', all), el('th', null, 'Datei'), el('th', null, 'Beschreibung aus dem Skript'), el('th', null, 'Sprache'), el('th', null, 'Status'))), body)), more].filter(Boolean));
        if (!may('import')) f.ok.hidden = true; f.left(github(r.link));
        f.ok.onclick = () => take(r, [...picked], () => { picked.clear(); f.d.close(); done?.(); }); draw(); search.focus();
    }

    // ---------- Quelle anlegen und ändern ----------
    function source(s, done) {
        const f = K.dialog(s ? 'Quelle bearbeiten' : 'Quelle hinzufügen', 'lb-m'), address = input(s ? s.type === 'repo' ? s.repository : s.link : '', { max: 500, placeholder: 'https://github.com/fleschutz/PowerShell' }), name = input(s?.name ?? '', { max: 100 }), branch = input(s?.branch ?? '', { max: 100, placeholder: 'Hauptzweig' }), folder = input(s?.type === 'repo' ? s.path : '', { max: 300, placeholder: 'Ganzes Repo' }), secret = input('', { type: 'password', max: 300, placeholder: s?.hasToken ? 'Gespeichert, zum Ändern neu eingeben' : 'Leer = öffentlich' }), drop = check('Hinterlegtes Token löschen', false), daily = E.toggle('Einmal am Tag nach neuen Fassungen sehen', s?.daily ?? true); secret.autocomplete = 'new-password';
        f.content.append(field('Adresse', address, 'Ein Repo, ein Ordner darin, eine einzelne Datei oder ein Gist auf github.com.'), ...(s ? [field('Name', name)] : []), el('div', 'lb-2', field('Zweig', branch), field('Ordner', folder)), field('Lese-Token (nur für private Repos)', secret, 'Wird verschlüsselt gespeichert und nie wieder angezeigt.'), ...(s?.hasToken ? [drop] : []), daily, el('p', 'muted fine', 'Name und Beschreibung liest Bastion aus dem Kommentar am Anfang jedes Skripts. Angaben für Bastion braucht das Repo nicht.'));
        f.ok.textContent = s ? 'Speichern' : 'Hinzufügen und durchsuchen';
        f.ok.onclick = () => f.busy(async () => {
            if (!address.value.trim()) { f.say('Trage eine Adresse von GitHub ein.'); return; }
            const r = await post('Source', { source: s?.id, name: s ? name.value : null, address: address.value.trim(), branch: branch.value.trim(), folder: folder.value.trim(), token: secret.value, removeToken: drop.input.checked, daily: daily.input.checked });
            if (!r.ok) { f.say(r.message); return; }
            bastionDialogSaved(f.d); f.d.close(); done?.();
            if (s) bastionToast(r.message, 'ok'); else browse(r.extra.id, done);
        });
        if (!s) address.focus();
    }
    /** „Importieren“: Dateien vom Computer, Community oder GitHub. */
    async function importer(done, { files } = {}) {
        const f = quiet(K.dialog('Skripte importieren', 'lb-m')), list = el('div', 'lb-picks'); f.ok.hidden = true; f.content.append(list);
        const way = (d, title, text, run) => { const b = el('button', 'lb-pick', icon(d), el('span', null, el('strong', null, title), el('small', 'muted', text))); b.type = 'button'; b.addEventListener('click', () => { f.d.close(); run(); }); return b; };
        if (may('edit')) list.append(way(Icons.file, 'Dateien vom Computer', 'Oder zieh sie einfach auf die Seite „Bibliothek“.', files ?? (() => { location.href = '/library?add=1'; })));
        if (window.bastionMay('community.view')) list.append(way(Icons.people, 'Aus der Community', 'Skripte von anderen Bastion-Benutzern.', () => { location.href = '/community?kind=script'; }));
        if (may('sources')) list.append(way(Icons.git, 'Von einer neuen Adresse auf GitHub', 'Repo, Ordner, einzelne Datei oder Gist.', () => source(null, done)));
        const all = (await get('Sources'))?.sources ?? [];
        if (all.length) list.append(el('h3', null, 'Deine Quellen'), ...all.map(s => { const b = way(Icons.git, s.name, `${s.scripts} Skripte`, () => browse(s.id, done)); b.querySelector('strong').translate = false; return b; }));
    }

    // ---------- Dateien hinzufügen ----------
    async function drop(files, done, categories, category) {
        const f = quiet(K.dialog('Skripte hinzufügen', 'lb-edit')), body = el('tbody'), pick = input('', { type: 'file' }), zone = el('button', 'lb-zone', icon(Icons.down), el('strong', null, 'Dateien hierher ziehen'), el('span', 'muted', 'oder klicken und auswählen, auch mehrere auf einmal')), wait = el('p', 'muted ac-wait', 'Bastion liest die Dateien …'); pick.multiple = true; pick.hidden = wait.hidden = true; zone.type = 'button';
        f.d.classList.add('lb-dropping'); f.d.addEventListener('dragover', e => { if ([...e.dataTransfer?.types ?? []].includes('Files')) { e.preventDefault(); zone.classList.add('over'); } }); f.d.addEventListener('dragleave', e => { if (!f.d.contains(e.relatedTarget)) zone.classList.remove('over'); });
        f.d.addEventListener('drop', e => { if (!e.dataTransfer?.files.length) return; e.preventDefault(); e.stopPropagation(); zone.classList.remove('over'); add([...e.dataTransfer.files]); });
        zone.addEventListener('click', () => pick.click()); pick.addEventListener('change', () => { const l = [...pick.files]; pick.value = ''; add(l); });
        const table = el('div', 'table-scroll', el('table', 'devices lb-table lb-plain', el('thead', null, el('tr', null, ...['Skript', 'Sprache', 'Erkannt an', 'Aus dem Skript gelesen', 'Kategorie', 'Einsatz', ''].map(h => el('th', null, h)))), body));
        f.content.append(zone, pick, wait, table, el('p', 'muted fine', 'Name, Beschreibung und Eingaben kommen aus der Kommentar-Hilfe und dem param-Block. Alles lässt sich danach im Editor ändern.'));
        let rows = [];
        const Languages = [['powershell|7|64', 'PowerShell 7'], ['powershell|5|64', 'PowerShell 5.1'], ['powershell|7|32', 'PowerShell 7 (32 Bit)'], ['powershell|5|32', 'PowerShell 5.1 (32 Bit)'], ['cmd', 'CMD'], ['bash', 'Bash']], langKey = d => d.shell === 'powershell' ? `powershell|${d.edition}|${d.bits}` : d.shell;
        const count = () => { const n = rows.filter(r => !r.problem).length; f.ok.disabled = !n; f.ok.textContent = n === 1 ? 'Ein Skript anlegen' : n ? `${n} Skripte anlegen` : 'Anlegen'; table.hidden = !rows.length; };
        async function readAll(list) { const r = await post('Read', list.map(x => ({ name: x.name, data: x.data, shell: x.shell })), true); if (!r.ok) { f.say(r.message); return null; } return r.files; }
        async function add(list) {
            if (!list.length) return; f.say('');
            const big = list.filter(x => x.size > 1_000_000); list = list.filter(x => x.size <= 1_000_000).slice(0, 100 - rows.length); if (big.length) f.say(`Zu groß für ein Skript: ${big.map(x => x.name).join(', ')}`);
            wait.hidden = false;
            try { const raws = await Promise.all(list.map(async x => ({ name: x.name, data: await E.base64(x) }))), got = raws.length ? await readAll(raws) : []; got?.forEach((r, i) => rows.push({ ...r, raw: raws[i], group: r.category ?? category ?? '', checks: r.checks ?? false, jobs: r.jobs ?? false, workflows: r.workflows ?? r.jobs ?? false })); } catch { f.say('Die Datei lässt sich nicht lesen.'); }
            wait.hidden = true; draw();
        }
        function draw() {
            body.replaceChildren(...rows.map(r => {
                const away = el('td', 'asg-actions', iconButton(Icons.bin, 'Entfernen', () => { rows = rows.filter(x => x !== r); draw(); }, 'danger'));
                if (r.problem) return el('tr', null, el('td', null, raw('strong', null, r.file)), Object.assign(el('td', 'av-error', r.problem), { colSpan: 5 }), away);
                const name = input(r.name, { max: 100, label: 'Name' }), language = select(Languages, langKey(r.definition)), group = E.categorySelect(categories, r.group), checks = check('Monitoring', r.checks, on => { r.checks = on; }), jobs = check('Job', r.jobs, on => { r.jobs = on; }), flows = check('Workflow', r.workflows, on => { r.workflows = on; }), d = r.definition;
                name.addEventListener('input', () => { r.name = name.value; }); group.addEventListener('change', () => { r.group = group.value; });
                language.addEventListener('change', async () => {
                    const [shell, edition, bits] = language.value.split('|');
                    if (shell !== d.shell) { const again = (await readAll([{ ...r.raw, shell }]))?.[0]; if (again && !again.problem) Object.assign(r, { definition: again.definition, sure: true, how: again.how, first: null, description: again.description }); }
                    if (shell === 'powershell') { r.definition.edition = edition; r.definition.bits = Number(bits); if (edition === '5' || bits === '32') r.definition.platforms = ['windows']; }
                    draw();
                });
                const found = [d.inputs.length && K.inputsText(d.inputs.length), r.description && 'Beschreibung', d.outputs.length && (d.outputs.length === 1 ? '1 Rückgabe' : `${d.outputs.length} Rückgaben`)].filter(Boolean);
                return el('tr', null, el('td', null, name, raw('small', 'muted block mono', r.file), r.known && el('small', 'muted block', 'Das Skript gibt es schon, daraus wird eine neue Fassung: ', raw('span', null, r.knownName))), el('td', null, language), el('td', null, r.sure ? el('span', null, r.how) : badge('warn', r.how), r.first && raw('small', 'muted block mono', r.first)),
                    el('td', null, found.length ? el('span', null, ...found.flatMap((t, i) => [i ? ', ' : '', el('span', null, t)])) : el('span', 'muted', 'Nichts, bitte ergänzen')), el('td', null, group), el('td', null, el('div', 'lb-checks', checks, jobs, flows)), away);
            }));
            count();
        }
        f.ok.onclick = () => f.busy(async () => {
            const list = rows.filter(r => !r.problem), nameless = list.find(r => !r.name.trim()); if (nameless) { f.say(`Gib „${nameless.file}“ einen Namen.`); return; }
            const r = await post('Add', list.map(x => ({ script: x.known ?? null, name: x.name, description: x.description, category: x.group, checks: x.checks, jobs: x.jobs, workflows: x.workflows, definition: x.definition, identity: x.identity })), true), bad = r.extra?.problems ?? [];
            if (r.ok) { bastionToast(r.message, 'ok', 8000); done?.(); }
            if (!bad.length) { if (r.ok) f.d.close(); else f.say(r.message); return; }
            // Stehen bleibt nur, was nicht ging.
            rows = bad.map(b => list[b.index]); draw(); f.say(bad.map(b => `${list[b.index].name}: ${b.text}`).join('\n'));
        }).then(count);
        count(); await add(files);
    }

    Object.assign(E, { review, preview, take, importer, browse, source, drop, test });
})();
