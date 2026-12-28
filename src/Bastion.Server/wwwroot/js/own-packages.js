// Eigene Pakete im Patchmanagement (ab 0.101.0): Liste, Upload, Versionen mit Test und Freigabe, Platzhalter und Vorschau.
//   bastionOwnPackages(tools) bekommt die Bausteine aus packages.js und liefert { catalog, pick }: den Reiter „Pakete“ und das Fenster „Pakete zuweisen“.
// Parameter können einen Lizenzschlüssel enthalten, deshalb landet kein Fenster von hier im Zwischenspeicher des Browsers.
window.bastionOwnPackages = tools => {
    'use strict';
    const { el, call, icon, button, iconButton, field, input, select, check, finds, copy, token } = window.bastionDom;
    const { kit, page, Icons, withIcon, named, finder, chooser, exception, account, past, later, count } = tools, { get, post, act, raw, link, cell, when, bytes, menu, errorLine, say, url } = kit;
    const { $, has, filters, search, fill, pairs, asked } = page, home = document.querySelector('[data-pk]').dataset, manage = home.own === '1', mayInstall = home.install === '1', mayExcept = window.bastionMay('patching.manage.exceptions'), mayEdit = manage && window.bastionMay('packages.manage.edit'), mayTest = manage && window.bastionMay('packages.manage.test'), mayRelease = manage && window.bastionMay('packages.manage.release'), mayDelete = manage && window.bastionMay('packages.manage.delete');
    const Own = { up: 'M12 20V8M7 12l5-5 5 5M5 4h14', file: 'M6 3h8l4 4v14H6zM14 3v5h4', folder: 'M4 6h6l2 2h8v11H4z', tag: 'M4 4h8l8 8-8 8-8-8zM8.500 8.500h.01', key: 'M14 10a4.500 4.500 0 1 0-4 4l-1 1v2H7v2H4v-3l6-6M15.500 8.500h.01', seen: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM8 12l3 3 5-6', flask: 'M9 3h6M10 3v6l-5 9a2 2 0 0 0 2 3h10a2 2 0 0 0 2-3l-5-9V3M7.500 15h9' };
    const Cls = { test: 'warn', released: 'ok', old: 'outline' }, Jobs = { ok: 'ok', reboot: 'warn', failed: 'bad', running: 'info', waiting: 'outline', undelivered: 'warn', blocked: 'bad' }, Scopes = { customer: 'vom Kunden', site: 'vom Standort', device: 'vom Gerät', default: 'Vorgabe des Felds' };
    let meta = null, devices = null, fields = null;
    const kindOf = key => meta.kinds.find(k => k.key === key), day = ms => when(ms).split(',')[0];
    const list = async () => { const r = await get('OwnList'); if (r) meta = r; return r; };
    const loadDevices = async () => devices ??= (await get('Devices', { source: 'own' }))?.rows ?? null;
    /** Fenster, das keine Eingaben im Browser ablegt, mit einem Kreuz oben rechts. */
    function dialog(title, cls = '') {
        const f = bastionDialog(title, 'pm-dialog ' + cls);
        f.d.dataset.noDraft = ''; f.head.parentElement.append(iconButton(Icons.close, 'Schließen', () => f.d.close()));
        f.submit = run => f.d.querySelector('form').addEventListener('submit', run); f.ok.type = 'submit';
        return f;
    }
    // „EXE (Inno Setup)“ in zwei Zeilen, damit die Tabelle ins Bild passt.
    const kindCell = p => { const m = /^(\S+) \((.+)\)$/.exec(p.kindText), td = m ? cell(null, el('span', null, m[1]), el('small', 'muted pm-under', m[2])) : el('td', null, p.kindText); td.dataset.filter = p.kindText; return td; };
    const forWhom = p => p.customerId ? cell(null, el('span', 'badge outline', 'Nur ein Kunde'), raw('small', 'muted pm-under', p.customer)) : el('td', null, 'Alle Kunden');

    // ---------- Upload ----------
    /** Schickt eine Datei in Stücken. Reißt die Verbindung ab, kommt nur das letzte Stück noch einmal. on(Anteil) läuft nach jedem Stück. */
    function send(file, first, store, on) {
        const stop = new AbortController();
        let id = null;
        const wait = ms => new Promise(r => setTimeout(r, ms));
        const run = (async () => {
            const begun = await post('OwnUpload', { name: file.name, size: file.size, first, store: store || null });
            if (!begun.ok) throw new Error(begun.message);
            id = begun.upload;
            for (let at = 0, tries = 0; ;) {
                if (stop.signal.aborted) throw new Error('');
                let r;
                try {
                    const a = await fetch(url('OwnPiece', { upload: id, offset: at }), { method: 'POST', body: file.slice(at, at + begun.piece), signal: stop.signal, headers: { RequestVerificationToken: token(), 'Content-Type': 'application/octet-stream' } });
                    if (a.status === 413) throw Object.assign(new Error('Der Reverse Proxy vor Bastion lässt so große Anfragen nicht durch. Er muss mindestens 9 MB erlauben.'), { final: true });
                    if (!a.ok) throw new Error(`Fehler ${a.status}`);
                    r = await a.json();
                } catch (e) {
                    if (stop.signal.aborted || e.final || ++tries > 5) throw e.final || stop.signal.aborted ? e : new Error('Die Verbindung zum Server ist abgerissen. Bitte noch einmal hochladen.');
                    await wait(tries * 1500);
                    continue;
                }
                if (!r.ok) throw new Error(r.message);
                at = r.done; tries = 0; on(at / file.size);
                if (at >= file.size) return r.facts ?? null;
            }
        })();
        return { run, get id() { return id; }, drop() { stop.abort(); if (id) post('OwnDrop', { upload: id }); } };
    }
    /** Ablagefläche mit Dateiauswahl. */
    function dropzone(small, accept, many, take) {
        const pick = el('input'), choose = el('button', 'link-button', small ? 'auswählen' : 'vom Computer auswählen');
        Object.assign(pick, { type: 'file', multiple: many, accept, hidden: true }); choose.type = 'button';
        choose.addEventListener('click', () => pick.click()); pick.addEventListener('change', () => { if (pick.files.length) take([...pick.files]); pick.value = ''; });
        const zone = el('div', 'ow-drop' + (small ? ' sm' : ''), icon(Own.up), ...small ? [el('span', null, 'Weitere Dateien hierher ziehen oder ', choose)] : [el('strong', null, 'MSI- oder EXE-Datei hierher ziehen'), el('span', null, 'oder ', choose), el('small', 'muted', 'Name, Version und Installer-Typ füllt Bastion danach selbst aus, soweit die Datei sie verrät.')], pick);
        let deep = 0;
        const files = e => e.dataTransfer?.types.includes('Files');
        zone.addEventListener('dragenter', e => { if (files(e)) { e.preventDefault(); deep++; zone.classList.add('on'); } });
        zone.addEventListener('dragover', e => { if (files(e)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; } });
        zone.addEventListener('dragleave', () => { if (--deep <= 0) { deep = 0; zone.classList.remove('on'); } });
        zone.addEventListener('drop', e => { if (!files(e)) return; e.preventDefault(); deep = 0; zone.classList.remove('on'); const all = [...e.dataTransfer.files]; if (all.length) take(many ? all : all.slice(0, 1)); });
        return zone;
    }
    const bar = () => { const i = el('i'), b = el('span', 'ow-bar', i); b.set = part => { i.style.width = `${Math.round(part * 100)}%`; }; return b; };

    // ---------- Platzhalter ----------
    const secret = tech => fields?.rows.find(f => f.tech === tech)?.secret;
    /** Mehrzeiliges Feld für Parameter, Platzhalter sind farbig hinterlegt. */
    function parameters(label, value, change) {
        const area = input(value, { lines: 1, mono: true, max: 4000, label }), back = raw('div', 'mono', ''), box = el('div', 'ow-args', back, area);
        const draw = () => {
            back.replaceChildren(...area.value.split(/(\{\{[^{}]*\}\})/).map(part => {
                const name = part.match(/^\{\{\s*(.*?)\s*\}\}$/)?.[1];
                if (name === undefined) return document.createTextNode(part);
                return el('span', 'ow-ph' + (name.toLowerCase() === 'paketordner' ? '' : secret(name.toLowerCase()) ? ' s' : fields && !fields.rows.some(f => f.tech === name.toLowerCase()) ? ' bad' : ''), part);
            }), '\u200b');
        };
        const typed = () => { if (/[\r\n]/.test(area.value)) area.value = area.value.replace(/\s*[\r\n]+\s*/g, ' '); draw(); change(); };
        area.translate = false; back.setAttribute('aria-hidden', 'true'); area.dataset.noDraft = '';
        area.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); }); area.addEventListener('input', typed);
        const insert = text => {
            // Direkt hinter einem Schalter fehlt sonst das Leerzeichen.
            if (/[\w}]$/.test(area.value.slice(0, area.selectionStart))) text = ' ' + text;
            area.setRangeText(text, area.selectionStart, area.selectionEnd, 'end'); typed(); area.focus(); };
        const buttons = el('div', 'ow-ins', withIcon(button('Paketordner einfügen', 'secondary small', () => insert(`{{${fields?.folder ?? 'Paketordner'}}}`)), Own.folder), withIcon(button('Eigenes Feld einfügen', 'secondary small', () => chooseField(insert)), Own.tag)), note = el('small', 'muted');
        draw();
        return { box: el('div', 'field', el('span', null, label), box, buttons, note), note, draw, get value() { return area.value; }, set value(v) { area.value = v; draw(); } };
    }
    async function chooseField(done) {
        fields = await get('OwnFields') ?? fields;
        if (!fields) return;
        const f = dialog('Eigenes Feld einfügen'), { box, q } = finder('Name oder Platzhalter suchen …'), rows = el('div', 'ow-fields'), tabs = el('div', 'ow-seg');
        let where = 'all', chosen = null;
        const names = { customer: 'Kunde', site: 'Standort', device: 'Gerät' };
        tabs.append(...Object.entries({ all: 'Alle', ...names }).map(([k, t]) => { const b = el('button', k === 'all' ? 'on' : null, t); b.type = 'button'; b.addEventListener('click', () => { where = k; for (const x of tabs.children) x.classList.toggle('on', x === b); draw(); }); return b; }));
        const take = () => { if (!chosen) return; f.d.close(); done(`{{${chosen.tech}}}`); };
        function draw() {
            const hits = fields.rows.filter(x => (where === 'all' || x[where]) && finds(`${x.name}\n${x.tech}\n${x.description}`, q.value));
            if (!hits.includes(chosen)) chosen = null;
            rows.replaceChildren(...hits.map(x => {
                const b = el('button', x === chosen ? 'on' : null, icon(x.secret ? Own.key : Own.tag), el('span', null, raw('strong', null, x.name), raw('small', 'muted mono', `{{${x.tech}}}`)), el('span', 'ow-lv', ...Object.entries(names).filter(([k]) => x[k]).map(([, t]) => el('span', 'badge outline', t)), x.secret && el('span', 'badge warn', 'Geheim')));
                b.type = 'button'; if (x.description) b.title = x.description;
                b.addEventListener('click', () => { chosen = x; draw(); rows.querySelector('.on')?.focus(); }); b.addEventListener('dblclick', take);
                return b;
            }));
            rows.hidden = !hits.length; none.hidden = !!hits.length; none.textContent = fields.rows.length ? 'Nichts passt zur Suche.' : 'Es gibt noch keine eigenen Felder für Kunden, Standorte oder Windows-Geräte.';
            f.ok.disabled = !chosen;
        }
        const none = el('p', 'muted');
        f.content.append(box, tabs, rows, none, el('div', 'notice info-box', 'Ist ein Feld mehrfach ausgefüllt, zählt der Wert am Gerät vor dem vom Standort und der vor dem vom Kunden.'));
        if (fields.canCreate) { const make = el('a', 'button secondary', 'Neues Feld anlegen'); make.href = '/settings/fields'; make.target = '_blank'; f.actions.prepend(make, el('span', 'remote-spacer')); }
        f.ok.textContent = 'Einfügen'; f.submit(take); q.addEventListener('input', draw); draw(); q.focus();
    }

    // ---------- Vorschau ----------
    /** read() liefert { line, file, kind, customer }. */
    function preview(read) {
        const customer = select([]), device = select([]), out = el('div', 'ow-prev'), box = el('fieldset', 'pm-group', el('legend', null, 'Vorschau'), el('div', 'form-row', field('Kunde', customer), field('Gerät', device)), out), Key = 'bastion.own.preview';
        for (const s of [customer, device]) { s.dataset.search = ''; s.translate = false; }
        let last = 0;
        const none = '-';
        function choose(keep) {
            const only = read().customer, all = pairs((devices ?? []).map(d => [d.customerId ?? none, d.customer ?? bastionSay('Ohne Kunde')])).filter(([id]) => !only || id === only);
            const old = keep ?? { customer: customer.value, device: device.value };
            customer.replaceChildren(...all.map(([v, t]) => new Option(t, v)));
            if (all.some(([v]) => v === old.customer)) customer.value = old.customer;
            customer.disabled = !!only; fillDevices(old.device);
        }
        function fillDevices(old) {
            const mine = (devices ?? []).filter(d => (d.customerId ?? none) === customer.value);
            device.replaceChildren(...mine.map(d => new Option(d.name, d.id)));
            if (mine.some(d => d.id === old)) device.value = old;
        }
        async function draw() {
            const { line, file, kind } = read(), mine = ++last;
            if (!device.value) { out.replaceChildren(el('p', 'muted', 'Hier gibt es noch kein Windows-Gerät für die Vorschau.')); return; }
            const r = await post('OwnPreview', { line, file, kind, device: device.value });
            if (mine !== last) return;
            if (!r.ok) { out.replaceChildren(el('p', 'muted', r.message)); return; }
            const text = raw('pre', 'ow-args mono ow-line', r.program + ' ');
            for (const p of r.parts) text.append(p.kind === 'text' ? p.text : el('b', p.kind === 'missing' ? 'miss' : null, p.text));
            const open = r.sources.filter(s => !s.scope), dev = r.device;
            const state = r.problem ? el('div', 'notice error-box', r.problem) : !open.length ? el('div', 'notice ok-box', el('strong', null, r.sources.length ? 'Alle Felder sind ausgefüllt.' : 'Die Zeile ist vollständig.'), ' ', el('span', null, `So kann ${dev} das Paket installieren.`))
                : el('div', 'notice', el('strong', null, `Auf ${dev} würde nichts installiert.`), ' ', ...open.flatMap(s => { const a = s.fix && link(s.fix.href, bastionSay(s.fix.text), null); if (a) a.target = '_blank'; return [el('span', null, s.known ? `Das Feld „${s.label}“ ist weder am Gerät noch am Standort oder beim Kunden ausgefüllt.` : `Ein eigenes Feld „${s.name}“ gibt es nicht.`), ' ', a, ' ']; }).filter(Boolean));
            const from = r.sources.length > 0 && el('div', 'pkg-facts ow-from', ...r.sources.flatMap(s => [raw('span', 'muted mono', s.name), s.scope ? el('span', null, el('span', null, Scopes[s.scope]), ' ', raw('span', null, s.where), s.secret && el('span', null, ', geheim')) : el('span', 'warn-text', 'kein Wert')]));
            out.replaceChildren(el('div', 'field', el('span', null, 'Diese Zeile läuft am Gerät'), text), state, ...from ? [from] : []);
        }
        const soon = later(draw, 350), kept = () => { try { sessionStorage.setItem(Key, JSON.stringify({ customer: customer.value, device: device.value })); } catch { /* dann beginnt die Vorschau beim ersten Gerät */ } };
        customer.addEventListener('change', () => { fillDevices(); kept(); draw(); }); device.addEventListener('change', () => { kept(); draw(); });
        loadDevices().then(() => { let old = null; try { old = JSON.parse(sessionStorage.getItem(Key)); } catch { /* siehe oben */ } choose(old ?? undefined); draw(); });
        return { box, soon, customers() { choose(); draw(); } };
    }

    // ---------- Neues Paket, neue Version, ändern ----------
    /** p = Paket aus OwnPackage oder null, v = Version, die geändert wird, oder null für eine neue. */
    async function edit(p, v, done) {
        if (!meta && !await list()) return;
        fields ??= await get('OwnFields');
        const first = p?.versions[0], base = v ?? first, f = dialog(!p ? 'Neues Paket' : v ? 'Paket bearbeiten' : 'Neue Version', 'pkg-wide ow-w'), error = errorLine(), running = new Set();
        let upload = null, facts = null, fileName = v?.files[0].name ?? '', saved = false, dirty = false;
        const under = p && raw('small', 'muted', v ? `${p.name} ${v.version}` : p.name); if (under) f.head.after(under);

        // ---- Installationsdatei ----
        const stores = select(meta.stores.map(s => [s.id, s.name + (s.standard ? ` (${bastionSay('Standard')})` : '')]), meta.stores.find(s => s.standard)?.id); stores.translate = false;
        const main = el('div', 'pm-stack'), rest = el('div', 'pm-stack'), storeField = meta.stores.length > 1 && field('Speicherort', stores);
        const fileCard = (name, text, ...more) => { const small = el('small', 'muted', text); return Object.assign(el('div', 'ow-file', el('span', 'ow-fi', icon(Own.file)), el('span', null, raw('strong', null, name), small), ...more), { note: small }); };
        const zone = () => dropzone(false, '.msi,.exe', false, ([file]) => takeMain(file));
        const other = () => button('Andere Datei', 'secondary small', () => { upload?.drop(); upload = null; showZone(); });
        function showZone() { main.replaceChildren(zone(), ...v ? [el('div', null, button('Bei der bisherigen Datei bleiben', 'secondary small', showOld))] : []); rest.hidden = !v; ready(); }
        function showOld() { upload = facts = null; fileName = v.files[0].name; main.replaceChildren(el('div', 'field', el('span', null, 'Installationsdatei'), fileCard(fileName, [bytes(v.files[0].size), v.signer ? `${bastionSay('Signiert von')} ${v.signer}` : ''].filter(Boolean).join(' · '), other())), ...seen(v.mark || v.arch ? { short: kindOf(v.kind)?.short, mark: v.mark, arch: v.arch, file: fileName.split('.').pop().toUpperCase(), kind: v.kind } : null)); rest.hidden = false; ready(); }
        const seen = x => !x ? [] : [el('div', 'notice info-box ow-erk', icon(Own.seen), el('div', null, el('strong', null, x.kind === 'exe' ? 'Nicht erkannt:' : 'Erkannt:'), ' ', x.kind !== 'exe' && el('span', 'badge ok', x.short), ' ', el('span', 'badge outline', x.file), ' ', x.arch && el('span', 'badge outline', x.arch === 'arm64' ? 'ARM64' : `${x.arch} Bit`), el('small', 'muted block', x.mark ? el('span', null, `Merkmal in der Datei: „${x.mark}“`) : kindOf(x.kind)?.hint ?? '')))].filter(Boolean);
        async function takeMain(file) {
            if (!/\.(msi|exe)$/i.test(file.name)) { say(error, 'Bitte eine MSI- oder EXE-Datei auswählen.'); return; }
            if (file.size > meta.maxFile) { say(error, `Eine Datei darf höchstens ${bytes(meta.maxFile)} groß sein. Die Grenze steht unter Einstellungen, Paketspeicher.`); return; }
            say(error, ''); dirty = true;
            const line = bar(), stop = button('Abbrechen', 'secondary small', () => { upload?.drop(); upload = null; showZone(); }), card = fileCard(file.name, `0 % von ${bytes(file.size)}`, stop);
            card.append(line); main.replaceChildren(el('div', 'field', el('span', null, 'Installationsdatei'), card));
            const mine = upload = send(file, true, stores.value, part => { line.set(part); card.note.textContent = part < 1 ? `${Math.floor(part * 100)} % von ${bytes(file.size)}` : 'Wird geprüft …'; });
            ready();
            let got;
            try { got = await mine.run; } catch (e) { if (mine !== upload) return; upload = null; showZone(); say(error, e.message); return; }
            if (mine !== upload) return;
            if (!got) { mine.drop(); upload = null; showZone(); say(error, 'Das ist kein Installationsprogramm für Windows. Es gehen MSI- und EXE-Dateien.'); return; }
            facts = got; fileName = file.name; mine.done = true;
            const signed = got.signer ? `${bastionSay('Signiert von')} ${got.signer}` : bastionSay('Nicht signiert');
            main.replaceChildren(el('div', 'field', el('span', null, 'Installationsdatei'), fileCard(file.name, `${bytes(file.size)}, ${bastionSay('vollständig hochgeladen')} · ${signed}`, other())), ...seen(got));
            if (!p && !name.value) { name.value = got.name; nameNote.textContent = got.name ? got.nameRead ? 'Aus der Datei gelesen.' : 'Aus dem Dateinamen, bitte prüfen.' : ''; }
            version.value = got.version; versionNote.textContent = got.version ? got.versionRead ? 'Aus der Datei gelesen.' : 'Aus dem Dateinamen, bitte prüfen.' : 'Die Datei nennt keine Version, bitte eintragen.';
            kind.value = got.kind; kind.dispatchEvent(new Event('change', { bubbles: true }));
            rest.hidden = false; ready();
        }

        // ---- Angaben ----
        const name = input(p?.name ?? '', { max: 200 }), nameNote = el('small', 'muted'), version = input(v?.version ?? '', { max: 64 }), versionNote = el('small', 'muted'), about = input(p?.description ?? '', { max: 500 }), kind = select(meta.kinds.map(k => [k.key, k.label]), base?.kind ?? 'exe'), kindNote = el('small', 'muted'), as = input(p?.installedAs ?? '', { max: 200, placeholder: bastionSay('wie Paketname') });
        for (const x of [name, version, about, as]) x.translate = false;
        name.required = version.required = true;
        const live = () => { dirty = true; view.soon(); }, install = parameters('Parameter für die Installation', base?.install ?? '', () => { live(); notes(); }), uninstall = parameters('Parameter für die Deinstallation', base?.uninstall ?? '', () => { dirty = true; notes(); });
        // Eigene Schalter bleiben stehen, ersetzt wird nur, was Bastion selbst eingetragen hat.
        let given = kindOf(kind.value);
        function notes() {
            for (const [box, key] of [[install, 'install'], [uninstall, 'uninstall']]) {
                const k = kindOf(kind.value), want = k[key];
                box.note.replaceChildren(...!want ? [key === 'uninstall' ? el('span', null, k.key === 'exe' ? 'Leer nimmt Bastion den Befehl aus der Programmliste von Windows.' : 'Leer deinstalliert Bastion über die Kennung von Windows Installer.') : el('span', null, k.hint ?? '')] : box.value.trim() === want ? [el('span', null, `Für ${k.short} eingetragen.`)]
                    : [el('span', null, box.value.startsWith(want) ? `${want} hat Bastion für ${k.short} eingetragen.` : `Üblich für ${k.short} ist ${want}.`), ' ', Object.assign(el('button', 'link-button', 'Auf Vorgabe zurück'), { type: 'button', onclick: () => { box.value = want; notes(); live(); } })]);
            }
            kindNote.textContent = kindOf(kind.value).hint ?? ''; kindNote.hidden = !kindNote.textContent || !kindOf(kind.value).install;
        }
        kind.addEventListener('change', () => {
            const k = kindOf(kind.value);
            for (const [box, key] of [[install, 'install'], [uninstall, 'uninstall']]) if (!box.value.trim() || box.value.trim() === given[key]) box.value = k[key];
            given = k; notes(); live();
        });

        // ---- Zusatzdateien ----
        const extras = (base?.files.slice(1) ?? []).map(x => ({ name: x.name, size: x.size, sha: x.sha })), extraBox = el('div', 'ow-extra'), extraTitle = el('span'), extraZone = dropzone(true, '', true, all => all.forEach(addExtra));
        function drawExtras() {
            extraTitle.textContent = `Zusatzdateien (${extras.length} von ${meta.maxExtra})`;
            extraBox.replaceChildren(...extras.map(x => { const row = el('div', null, el('span', 'ow-fi', icon(Own.file)), raw('span', 'mono', x.name), x.note ??= el('small', 'muted', bytes(x.size)), iconButton(Icons.bin, 'Entfernen', () => { x.job?.drop(); extras.splice(extras.indexOf(x), 1); dirty = true; drawExtras(); }, 'danger')); if (x.line) row.append(x.line); return row; }), extraZone);
            extraZone.hidden = extras.length >= meta.maxExtra; ready();
        }
        async function addExtra(file) {
            if (extras.length >= meta.maxExtra) { say(error, `Es gehen höchstens ${meta.maxExtra} Zusatzdateien.`); return; }
            if (file.size > meta.maxFile) { say(error, `Eine Datei darf höchstens ${bytes(meta.maxFile)} groß sein. Die Grenze steht unter Einstellungen, Paketspeicher.`); return; }
            const same = extras.findIndex(x => x.name.toLowerCase() === file.name.toLowerCase());
            if (same >= 0) { extras[same].job?.drop(); extras.splice(same, 1); }
            const x = { name: file.name, size: file.size, line: bar(), busy: true }; x.note = el('small', 'muted', '0 %');
            say(error, ''); dirty = true;
            x.job = send(file, false, stores.value, part => { x.line.set(part); x.note.textContent = `${Math.floor(part * 100)} %`; });
            extras.push(x); drawExtras();
            try { await x.job.run; x.busy = false; x.note.textContent = bytes(x.size); x.line = null; } catch (e) { const i = extras.indexOf(x); if (i >= 0) { extras.splice(i, 1); say(error, `${x.name}: ${bastionSay(e.message)}`); } }
            if (f.d.isConnected) drawExtras();
        }

        // ---- Kunde und weitere Einstellungen ----
        const only = check('Nur für einen Kunden', !!p?.customerId, () => { sync(); view.customers(); }, 'Andere Kunden sehen das Paket nicht und können es nicht zuweisen.'), customer = select([['', bastionSay('Kunde wählen …')], ...meta.customers.map(c => [c.id, c.name])], p?.customerId ?? ''), customerField = field('Kunde', customer);
        customer.dataset.search = ''; customer.translate = false; customer.addEventListener('change', () => view.customers());
        const sync = () => { customerField.hidden = !only.input.checked; ready(); };
        const timeout = input(String(base?.timeout ?? 60), { type: 'number', label: 'Zeitgrenze in Minuten' }), ok = input(base?.okCodes ?? '', { max: 200, placeholder: '0' }), reboot = input(base?.rebootCodes ?? '', { max: 200, placeholder: '3010, 1641' }), unlisted = check('Kein Eintrag in der Programmliste', !!p?.unlisted, null, 'Für Vorlagen, Schriften und Skripte. Bastion merkt sich dann selbst, welche Version es installiert hat.');
        timeout.min = 1; timeout.max = 600;
        const more = el('details', 'pkg-more', el('summary', null, 'Weitere Einstellungen'), el('div', 'form-row', field('Zeitgrenze (Minuten)', timeout, 'Danach bricht Bastion die Installation ab.')), el('div', 'form-row', field('Weitere Codes für Erfolg', ok, 'Zahlen, mit Komma getrennt. 0 gilt immer.'), field('Weitere Codes für Neustart nötig', reboot, '3010 und 1641 gelten immer.')), unlisted);
        more.open = !!p && (p.unlisted || !!base?.okCodes || !!base?.rebootCodes);

        const view = preview(() => ({ line: install.value, file: fileName, kind: kind.value, customer: only.input.checked ? customer.value : '' }));
        rest.append(el('div', 'form-row', field('Name', el('span', 'ow-two', name, nameNote)), field('Version', el('span', 'ow-two', version, versionNote))), field('Beschreibung (optional)', about), el('div', 'form-row', field('Installer-Typ', el('span', 'ow-two', kind, kindNote)), field('Installiert als (optional)', as, 'Name in der Programmliste von Windows.')), install.box, uninstall.box,
            el('div', 'field', extraTitle, extraBox, el('small', 'muted', 'Jeder Dateityp, zum Beispiel XML oder Lizenzdateien. Sie liegen am Gerät neben der Installationsdatei.')), ...storeField ? [storeField] : [], view.box, only, customerField, more);
        as.dataset.tip = 'Nur nötig, wenn das Programm dort anders heißt als das Paket. Sterne stehen für beliebigen Text.';
        f.content.append(main, rest, error);
        f.ok.textContent = v ? 'Speichern' : p ? 'Version speichern' : 'Paket speichern';
        function ready() { f.ok.disabled = !v && !upload || upload && !upload.done || extras.some(x => x.busy) || only.input.checked && !customer.value; }
        customer.addEventListener('change', ready); f.d.addEventListener('input', () => { dirty = true; }); 
        if (v) showOld(); else showZone();
        drawExtras(); notes(); sync(); dirty = false;
        // Was schon hochgeladen ist, soll niemand mit einem Tastendruck verlieren.
        const ask = async () => !dirty || await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true });
        const shut = async e => { e?.preventDefault(); if (await ask()) f.d.close(); };
        f.d.addEventListener('cancel', e => { if (e.target === f.d) shut(e); });
        for (const b of [f.cancel, f.head.parentElement.querySelector('.icon-button')]) b.addEventListener('click', e => { if (dirty) { e.stopImmediatePropagation(); shut(e); } }, true);
        f.d.addEventListener('close', () => { if (saved) return; upload?.drop(); for (const x of extras) x.job?.drop(); });
        f.submit(async () => {
            f.ok.disabled = true;
            const r = await post('OwnSave', { package: p?.id, versionId: v?.id, upload: upload?.id, extras: extras.map(x => x.sha ?? x.job.id).join(',') || 'none', name: name.value, version: version.value, description: about.value, kind: kind.value, installedAs: as.value, install: install.value, uninstall: uninstall.value, customer: only.input.checked ? customer.value : null, store: stores.value || null, timeout: timeout.value, okCodes: ok.value, rebootCodes: reboot.value, unlisted: unlisted.input.checked });
            ready();
            if (!r.ok) { say(error, r.message); return; }
            saved = true; f.d.close(); bastionToast(r.message, 'ok', 7000); done?.(r);
        });
    }

    // ---------- Installieren und Testen ----------
    const fits = (p, d) => !p.customerId || d.customerId === p.customerId;
    const why = (p, d) => !d.canInstall ? 'Keine Berechtigung' : d.has === false ? 'Der Agent ist zu alt, er braucht ein Update.' : !fits(p, d) ? 'Das Paket gilt für einen anderen Kunden.' : '';
    const online = d => el('span', 'badge ' + (d.online ? 'ok' : 'outline'), d.online ? 'Online' : 'Offline');
    /** Erst die Geräte, dann Version und Konto in einem Fenster. */
    async function install(p, wanted) {
        devices = null;
        if (!await loadDevices()) return;
        const chosen = new Map(), c = chooser('Paket installieren', { ok: 'Installieren', chosen, name: 'own-install', cols: [{ text: 'Gerät' }, { text: 'Kunde' }, { text: 'Status' }] }), { box, q } = finder('Gerät oder Kunde suchen …'), who = account('system'), version = select([['', `${bastionSay('Neueste')} (${p.released})`], ...p.list.filter(x => x !== p.released).map(x => [x, x])], wanted ?? '');
        const customer = select([['', bastionSay('Alle Kunden')], ...pairs(devices.map(d => [d.customerId, d.customer]))], p.customerId ?? ''); customer.setAttribute('aria-label', 'Kunde'); version.translate = customer.translate = false;
        c.f.content.append(el('div', 'pkg-what', raw('strong', null, p.name)), el('div', 'pkg-two', field('Version', version), who.box), el('div', 'pkg-bar', box, customer), c.scroll, el('small', 'muted', 'Offline-Geräte installieren, sobald sie wieder da sind.'), c.error);
        const draw = () => c.show(devices.filter(d => (!customer.value || d.customerId === customer.value) && finds(`${d.name}\n${d.customer ?? ''}`, q.value)).map(d => { const no = why(p, d); return c.row(d.id, d, [el('td', 'host', raw('strong', null, d.name)), cell(null, d.customer && raw('span', null, d.customer)), el('td', null, online(d), no && el('small', 'muted pm-under', no))], no); }), 'Nichts passt zur Suche.');
        q.addEventListener('input', draw); customer.addEventListener('change', draw); draw(); q.focus();
        c.f.d.querySelector('form').addEventListener('submit', async () => {
            if (!chosen.size) { say(c.error, 'Bitte mindestens ein Gerät auswählen.'); return; }
            c.f.ok.disabled = true;
            const r = await post('Install', { package: p.package, name: p.name, devices: [...chosen.keys()].join(','), version: version.value || null, runAs: who.value });
            c.f.ok.disabled = false;
            if (!r.ok) { say(c.error, r.message); return; }
            c.f.d.close(); bastionToast(r.message, 'ok', 8000);
        });
    }
    async function test(p, v, done) {
        devices = null;
        if (!await loadDevices()) return;
        const f = dialog('Testlauf'), error = errorLine(), who = account(v.kind === 'squirrel' ? 'user' : 'system'), fit = devices.filter(d => !why(p, d)), device = select([['', bastionSay('Gerät wählen …')], ...fit.map(d => [d.id, [d.name, d.customer, d.online ? '' : bastionSay('Offline')].filter(Boolean).join(' · ')])], fit.some(d => d.id === v.test?.agent) ? v.test.agent : '');
        device.dataset.search = ''; device.translate = false;
        f.content.append(el('div', 'pkg-what', raw('strong', null, p.name), el('span', null, 'Version: ', raw('strong', null, v.version))), el('p', null, 'Bastion installiert die Version auf diesem Gerät und merkt sich, unter welchem Namen sie danach in der Programmliste steht.'), field('Gerät', device), who.box, el('small', 'muted', 'Der Test ist freiwillig. Freigeben geht auch ohne.'), error);
        f.ok.textContent = 'Test starten'; const sync = () => { f.ok.disabled = !device.value; }; device.addEventListener('change', sync); sync();
        f.submit(async () => { f.ok.disabled = true; const r = await post('OwnTest', { version: v.id, device: device.value, runAs: who.value }); sync(); if (!r.ok) { say(error, r.message); return; } f.d.close(); bastionToast(r.message, 'ok', 7000); done?.(); });
    }

    // ---------- Alte Versionen löschen (ab 0.106.0) ----------
    const lastText = n => n === 1 ? 'Nur die neueste' : `Die letzten ${n}`, daysText = n => n === 0 ? 'Nie' : n % 365 === 0 ? n === 365 ? 'Nach 1 Jahr' : `Nach ${n / 365} Jahren` : n === 1 ? 'Nach 1 Tag' : `Nach ${n} Tagen`;
    const keepText = (days, versions) => days === 0 ? 'Nie' : `${bastionSay(daysText(days))}, ${bastionSay(versions === 1 ? 'nur die neueste bleibt' : `die letzten ${versions} bleiben`)}`;
    function keeping(p, done) {
        const f = dialog('Alte Versionen löschen'), error = errorLine(), out = el('div', 'notice info-box'), k = p.keep, all = bastionSay('Wie in den Einstellungen');
        const days = select([['', `${all} (${bastionSay(daysText(k.allDays))})`], ...[30, 90, 180, 365, 0].map(n => [n, daysText(n)])]), last = select([['', `${all} (${bastionSay(lastText(k.allVersions))})`], ...[1, 3, 5, 10, 20, 50].map(n => [n, lastText(n)])]);
        Object.assign(days.dataset, { duration: 'days', min: 1, max: 3650, value: k.days ?? '' }); Object.assign(last.dataset, { duration: 'versions', min: 1, max: 100, value: k.versions ?? '' });
        f.content.append(el('div', 'pkg-what', raw('strong', null, p.name)), field('Zeitraum', days, 'Erst wenn eine Version so alt ist, kommt sie infrage.'), field('Letzte Versionen behalten', last, 'Sie bleiben, egal wie alt sie sind.'), out, error);
        const wanted = () => ({ package: p.id, days: days.value, versions: last.value });
        let turn = 0;
        async function show() {
            if ([days, last].some(s => s.value === 'custom')) return;
            const mine = ++turn, never = (days.value === '' ? k.allDays : Number(days.value)) === 0, r = never ? { ok: true, due: [] } : await call(kit.url('OwnKeep', wanted())).catch(e => ({ ok: false, message: e.message }));
            if (mine !== turn) return;
            out.className = 'notice ' + (r.ok && r.due.length ? 'warn-box' : 'info-box');
            out.replaceChildren(el('strong', null, !r.ok ? r.message : r.due.length ? `Im Moment würde Bastion hier löschen: ${r.due.join(', ')}` : 'Im Moment würde Bastion hier nichts löschen.'), ' ', el('span', null, 'Die neueste freigegebene Version und jede, die eine Konfiguration benutzt, bleiben immer.'));
        }
        for (const s of [days, last]) s.addEventListener('change', show);
        f.ok.textContent = 'Speichern';
        f.submit(async () => {
            f.ok.disabled = true;
            const r = await post('OwnKeep', wanted());
            f.ok.disabled = false;
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
        show();
    }

    // ---------- Versionen ----------
    async function versions(id, changed) {
        let p = await get('OwnPackage', { package: id });
        if (!p) return;
        const f = dialog(p.name, 'pkg-wide ow-w'), body = el('tbody'), top = el('div'), under = el('div', 'pm-stack'), t = el('table', 'devices pm-table', el('thead', null, el('tr', null, mayDelete && el('th', 'sel'), ...['Version', 'Stand', 'Größe', 'Installiert', 'Hochgeladen von', 'Hochgeladen am'].map(x => el('th', x.startsWith('Hoch') && 'head-wrap', x)), el('th', null, ''))), body), scroll = el('div', 'table-scroll', t);
        f.head.translate = false; t.dataset.cols = 'own-versions'; scroll.dataset.noFit = ''; t.tHead.rows[0].lastChild.dataset.filter = 'off';
        f.content.append(top, scroll, under); f.ok.remove(); f.cancel.remove();
        // quietly() holt nichts, solange ein Fenster offen ist, und dieses hier ist eins.
        const fetchIt = () => call(kit.url('OwnPackage', { package: id })).then(r => r.ok ? r : null, () => null), reload = async () => { const r = await fetchIt(); if (r) { p = r; draw(); } }, again = () => { reload(); changed(); };
        const bulk = mayDelete ? bastionBulk(t, { one: 'Version', many: 'Versionen', text: () => 'Auf den Geräten bleibt das Programm installiert.', remove: v => post('OwnDeleteVersion', { version: v.id }), done: () => after() }) : null;
        async function after() { const r = await fetchIt(); changed(); if (!r || !r.versions?.length) { f.d.close(); return; } p = r; draw(); }
        const remove = async v => {
            const last = p.versions.length === 1;
            if (last) { if (await drop(p)) { f.d.close(); changed(); } return; }
            if (await bastionConfirm('Auf den Geräten bleibt das Programm installiert.', { title: `Version ${v.version} löschen?`, ok: 'Löschen', danger: true }) && await act('OwnDeleteVersion', { version: v.id })) after();
        };
        const release = async (v, on) => { if (!on && !await bastionConfirm('Die Konfigurationen verteilen dann wieder die Version davor. Installierte Programme bleiben, wie sie sind.', { title: `Freigabe von ${v.version} zurücknehmen?`, ok: 'Zurücknehmen' })) return; const go = f.actions.querySelectorAll('button'); go.forEach(b => { b.disabled = true; }); if (await act('OwnRelease', { version: v.id, release: on })) again(); else go.forEach(b => { b.disabled = false; }); };
        const change = v => edit(p, v, again);
        function draw() {
            const newest = p.versions[0], pending = mayRelease && newest.state === 'test' ? newest : null;
            top.replaceChildren(...pending ? [el('div', 'notice', el('strong', null, `Version ${pending.version} ist noch im Test.`), ' ', el('span', null, p.released ? `Die Konfigurationen verteilen bis zur Freigabe weiter ${p.released}.` : 'Verteilt wird sie erst nach der Freigabe.'))] : []);
            body.replaceChildren(...p.versions.map(v => {
                const by = raw('td', null, v.createdBy), at = cell('nowrap', el('span', null, day(v.created))), state = el('td', null, el('span', 'badge ' + Cls[v.state], v.stateText), v.files.some(x => x.error) && el('small', 'bad-text pm-under', 'Die Datei fehlt am Speicherort.')); at.dataset.sort = v.created;
                if (v.releasedAt) state.title = `${when(v.releasedAt)}, ${v.releasedBy}`;
                const size = el('td', 'nowrap', bytes(v.size)), there = el('td', null, count(v.installed)); size.dataset.sort = v.size;
                const tr = el('tr', null, bulk && bulk.cell(v.id, v.version, v), el('td', 'nowrap', raw('strong', null, v.version)), state, size, there, by, at, el('td', 'asg-actions', mayEdit && iconButton(Icons.pen, 'Bearbeiten', () => change(v)), mayDelete && iconButton(Icons.bin, 'Löschen', () => remove(v), 'danger')));
                menu(tr, `${p.name} ${v.version}`, () => [[v.state === 'test' ? mayRelease && [Icons.tick, 'Freigeben', () => release(v, true)] : mayInstall && [Icons.load, 'Installieren', () => install({ ...p, list: p.versions.filter(x => x.state !== 'test').map(x => x.version) }, v.version === p.released ? '' : v.version)], mayTest && mayInstall && [Own.flask, 'Testen', () => test(p, v, again)], mayRelease && v.state !== 'test' && [Icons.ban, 'Freigabe zurücknehmen', () => release(v, false)]],
                    [mayEdit && [Icons.pen, 'Bearbeiten', () => change(v)], [Icons.copy, 'Prüfsumme kopieren', () => copy(v.files[0].sha)]], [mayDelete && [Icons.bin, 'Löschen', () => remove(v), '', true]]]);
                return tr;
            }));
            bulk?.sync();
            const tested = p.versions.find(v => v.test), job = tested?.test, shown = p.found.length ? p.found : [];
            const keep = p.keep, rule = keep && [keep.days ?? keep.allDays, keep.versions ?? keep.allVersions], mine = keep && (keep.days !== null || keep.versions !== null);
            const old = keep && el('fieldset', 'pm-group', el('legend', null, 'Alte Versionen löschen'), el('div', 'pkg-target', el('span', null, el('span', null, keepText(...rule)), ' ', el('span', 'badge outline', mine ? 'Nur dieses Paket' : 'Wie in den Einstellungen')), mayDelete && button('Ändern', 'secondary small', () => keeping(p, again))),
                rule[0] > 0 && el('p', 'muted fine', keep.due.length ? `Beim nächsten Aufräumen löscht Bastion hier: ${keep.due.join(', ')}` : 'Beim nächsten Aufräumen löscht Bastion hier nichts.'));
            under.replaceChildren(...[old, job && el('fieldset', 'pm-group', el('legend', null, `Testlauf von ${tested.version}`), el('div', 'pkg-target', el('span', null, link(`/devices/${job.agent}?tab=updates`, job.device), ' ', el('span', 'muted', '· ' + when(job.at)), job.from && job.from !== tested.version && el('span', 'muted', `, von ${job.from} aktualisiert`)), el('span', 'badge ' + (Jobs[job.state] ?? 'outline'), job.stateText)),
                job.message && el('p', 'muted fine', job.message), job.state === 'failed' || job.state === 'blocked' ? el('p', 'fine', link(`${location.pathname}?source=own&tab=history&job=${job.job}`, bastionSay('Ursache und Protokoll ansehen'))) : shown.length > 0 && el('p', 'muted fine', `Danach steht „${shown.at(-1)}“ in der Programmliste. Damit erkennt Bastion das Paket auf allen Geräten.`)),
                p.configs.length > 0 && el('div', 'pkg-marks', el('span', 'muted fine', 'Steht in diesen Konfigurationen:'), ...p.configs.map(c => raw('span', 'badge outline', c)))].filter(Boolean));
            f.actions.replaceChildren(...p.manage ? [mayEdit && withIcon(button('Neue Version', 'secondary', () => edit(p, null, again)), Own.up), el('span', 'remote-spacer'), mayTest && mayInstall && withIcon(button(newest.test ? 'Noch einmal testen' : 'Testen', 'secondary', () => test(p, newest, again)), Own.flask), pending ? button(`${pending.version} freigeben`, '', () => release(pending, true)) : button('Schließen', 'secondary', () => f.d.close())].filter(Boolean) : [button('Schließen', 'secondary', () => f.d.close())]);
        }
        draw();
        // Ein Testlauf meldet sich, während das Fenster offen ist.
        const watch = bastionFresh.every(() => { if (!f.d.isConnected) watch.stop(); else if (p.versions.some(v => ['running', 'waiting'].includes(v.test?.state))) return reload(); }, { seconds: 5, always: true });
    }
    const open = async (p, v, done) => { const all = await get('OwnPackage', { package: p.id }); if (all) edit(all, v ? all.versions[0] : null, done); };
    async function drop(p) {
        return await bastionConfirm('Alle Versionen und Dateien verschwinden vom Speicherort. Auf den Geräten bleibt das Programm installiert.', { title: `Paket „${p.name}“ löschen?`, ok: 'Löschen', danger: true }) && await act('OwnDelete', { package: p.id });
    }

    // ---------- Reiter „Pakete“ ----------
    function catalog() {
        const state = $('[data-pk-state]'), bulk = mayDelete ? bastionBulk($('table.pm-table'), { one: 'Paket', many: 'Pakete', text: () => 'Alle Versionen und Dateien verschwinden vom Speicherort. Auf den Geräten bleiben die Programme installiert.', done: () => t.reload(), remove: p => post('OwnDelete', { package: p.id }) }) : null;
        let shown = false;
        const t = page.table('packages-own', {
            none: mayEdit ? 'Noch kein eigenes Paket. Mit „Neues Paket“ geht es los.' : 'Noch kein eigenes Paket.',
            match: p => has(filters.state.value, p.state) && has(filters.kind.value, p.kind) && has(filters.customer.value, p.customerId ?? 'all') && (!search.value.trim() || finds(`${p.name}\n${p.description}\n${p.customer}\n${p.version}`, search.value)),
            async load() {
                const r = await list();
                if (!r) return null;
                fill('kind', r.kinds.filter(k => r.rows.some(p => p.kind === k.key)).map(k => [k.key, k.label])); fill('customer', [['all', bastionSay('Für alle Kunden')], ...pairs(r.rows.map(p => [p.customerId, p.customer]))]);
                return r.rows;
            },
            row(p) {
                const name = el('td', 'pkg-name', raw('strong', null, p.name), p.description && raw('small', 'muted pm-under', p.description)), size = el('td', 'nowrap', bytes(p.size)), by = raw('td', null, p.by), at = cell('nowrap', el('span', null, day(p.at))), whom = forWhom(p); name.dataset.filter = p.name; size.dataset.sort = p.size; at.dataset.sort = p.at; at.firstChild.dataset.tip = when(p.at); whom.dataset.filter = p.customerId ? p.customer : bastionSay('Alle Kunden');
                const no = !p.released ? 'Noch keine Version ist freigegeben.' : '', go = mayInstall && iconButton(Icons.load, 'Installieren', () => install(p));
                if (go && no) { go.disabled = true; go.dataset.tip = no; }
                const next = () => open(p, false, t.reload), change = () => open(p, true, t.reload), remove = async () => { if (await drop(p)) t.reload(); }, look = () => versions(p.id, t.reload);
                const tr = el('tr', null, bulk && bulk.cell(p.id, p.name, p), name, raw('td', 'nowrap', p.version), el('td', null, String(p.versions)), kindCell(p), size, whom, el('td', null, el('span', 'badge ' + Cls[p.state], p.stateText), p.error && el('small', 'bad-text pm-under', 'Die Datei fehlt am Speicherort.')), by, at,
                    (mayInstall || manage) && el('td', 'asg-actions', go, mayEdit && iconButton(Own.up, 'Neue Version hochladen', next), mayEdit && iconButton(Icons.pen, 'Bearbeiten', change), mayDelete && iconButton(Icons.bin, 'Löschen', remove, 'danger')));
                tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) look(); });
                menu(tr, p.name, () => [[[Icons.glass, 'Versionen ansehen', look], mayInstall && [Icons.load, 'Installieren', () => install(p), no]], [mayEdit && [Own.up, 'Neue Version hochladen', next], mayEdit && [Icons.pen, 'Bearbeiten', change], mayExcept && [Icons.ban, 'Ausnahme anlegen', () => exception({ packages: [{ id: p.package, name: p.name }] }, t.reload)]],
                    [[Icons.open, 'In der History ansehen', () => past(p.name)]], [mayDelete && [Icons.bin, 'Löschen', remove, '', true]]]);
                return tr;
            },
            after(_, __, rows) {
                bulk?.sync();
                state.hidden = !rows.length;
                if (rows.length) state.textContent = [rows.length === 1 ? '1 Paket' : `${count(rows.length)} Pakete`, meta.count === 1 ? 'mit 1 Version' : `mit ${count(meta.count)} Versionen`].map(x => bastionSay(x)).join(' ') + (manage ? `, ${bastionSay('zusammen rund')} ${bytes(meta.total)}.` + (meta.free ? ` ${bastionSay(`Am Speicherort „${meta.store}“ sind noch ${bytes(meta.free)} frei.`)}` : '') : '.');
                const p = !shown && rows.length && asked.get('open') && rows.find(x => x.id === asked.get('open') || x.package === asked.get('open')); if (p) { shown = true; versions(p.id, t.reload); }
            },
        });
        $('[data-pm-new]')?.addEventListener('click', () => edit(null, null, t.reload));
        $('[data-ow-live]')?.addEventListener('click', async e => {
            e.target.closest('details').open = false; devices = null;
            if (!await loadDevices()) return;
            const on = devices.filter(d => d.online).slice(0, 500);
            if (!on.length) { bastionToast('Gerade ist kein Windows-Gerät online.', 'error'); return; }
            bastionToast(on.length === 1 ? 'Bastion fragt 1 Gerät.' : `Bastion fragt ${on.length} Geräte.`, 'info');
            if (await act('Live', { source: 'own', devices: on.map(d => d.id).join(',') })) t.reload();
        });
    }

    // ---------- Pakete zuweisen ----------
    /** Wie das Fenster „Pakete zuweisen“ der anderen Quellen, dazu Typ und Kunde. assignments = Kennungen, für die die Konfiguration gilt, oder null in anderen Fenstern. */
    async function pick(title, [verb, done], there, add, remove, assignments) {
        const [r, reach] = await Promise.all([list(), assignments ? get('OwnReach', { assignments: assignments.join(',') }) : null]);
        if (!r) return;
        const f = dialog(title, 'pkg-wide'), body = el('tbody'), t = el('table', 'devices pm-table pkg-pick', el('thead', null, el('tr', null, ...['Name', 'Neueste Version', 'Typ', 'Gültig für', assignments ? 'Zuweisung' : 'Auswahl'].map(h => el('th', null, h)))), body), scroll = el('div', 'table-scroll', t), fresh = new Set(), { box, q } = finder('Eigene Pakete suchen …');
        const within = select([['all', 'Überall'], ['name', 'Name'], ['description', 'Beschreibung'], ['kindText', 'Typ']], 'all'); within.setAttribute('aria-label', 'Suchen in'); t.dataset.cols = 'packages-pick-own'; scroll.dataset.noFit = ''; t.tHead.rows[0].lastChild.dataset.filter = 'off';
        const alone = p => !p.customerId || !assignments || assignments.length > 0 && !!reach && reach.customers.every(c => c === p.customerId);
        function draw() {
            const hits = r.rows.filter(p => finds(within.value === 'all' ? `${p.name}\n${p.description}\n${bastionSay(p.kindText)}\n${p.customer}` : bastionSay(p[within.value]), q.value));
            body.replaceChildren(...hits.map(p => {
                const on = there.has(p.package), item = { id: p.package, name: p.name, package: p.kindText, versions: p.list, own: p }, b = button('', 'small', () => { if (fresh.has(p.package)) { fresh.delete(p.package); there.delete(p.package); remove(item); } else { fresh.add(p.package); there.add(p.package); add(item); } draw(); });
                b.className = 'button small pkg-assign' + (on ? ' on' : ''); b.replaceChildren(icon(on ? Icons.tick : Icons.plus), el('span', null, on ? done : verb));
                const no = on ? fresh.has(p.package) ? '' : 'Das Paket war schon in der Liste.' : !alone(p) ? 'Das Paket gilt nur für einen Kunden, die Konfiguration nicht.' : '';
                b.disabled = !!no; if (no) b.dataset.tip = no;
                return el('tr', null, el('td', 'pkg-name', raw('strong', null, p.name), p.description && raw('small', 'muted pm-under', p.description)), cell('nowrap', p.released ? raw('span', null, p.released) : el('span', 'badge warn', 'Im Test')), el('td', 'nowrap', p.kindText), p.customerId ? raw('td', null, p.customer) : el('td', null, 'Alle Kunden'), el('td', null, b));
            }));
            if (!hits.length) { const td = el('td', 'empty-row', r.rows.length ? 'Nichts passt zur Suche.' : 'Noch kein eigenes Paket. Lade im Reiter „Pakete“ eins hoch.'); td.colSpan = 5; body.append(el('tr', null, td)); }
        }
        f.content.append(el('div', 'pkg-bar', within, box), scroll, ...assignments ? [el('small', 'muted', 'Pakete für einen einzelnen Kunden gehen nur in Konfigurationen, die allein für diesen Kunden gelten.')] : []);
        f.cancel.remove(); f.ok.textContent = assignments ? 'Schließen' : 'Fertig'; f.submit(() => f.d.close());
        q.addEventListener('input', draw); within.addEventListener('change', draw); draw(); q.focus();
    }
    return { catalog, pick, list };
};
