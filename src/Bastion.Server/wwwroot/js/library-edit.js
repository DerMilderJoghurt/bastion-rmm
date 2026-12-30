// Skript bearbeiten (ab 0.111.0): Allgemein, Skript, Eingaben, Rückgaben, Selbstheilung und Anzeige in einem Fenster.
//   bastionScriptEdit.open(kennung | null, danach, { copy, category, preset })
// Die Anzeige steht in library-build.js, Prüfen, Importieren und Teilen in library-flow.js.
(() => {
    'use strict';
    const { el, icon, button, iconButton, field, input, select, check } = window.bastionDom, K = window.bastionScripts, { Icons, Stars, Dash, raw, badge, when, get, post, act, withIcon } = K;
    const may = right => window.bastionMay('library.' + right), E = window.bastionScriptEdit = {};
    const InputTypes = { text: 'Text', number: 'Zahl', date: 'Datum', bool: 'Ja/Nein', choice: 'Auswahl', password: 'Kennwort' }, OutputTypes = { text: 'Text', number: 'Zahl', date: 'Datum', bool: 'Ja/Nein' };
    const Shells = [['powershell', 'PowerShell'], ['cmd', 'CMD'], ['bash', 'Bash']], Systems = [['windows', 'Windows'], ['linux', 'Linux'], ['macos', 'macOS']], Endings = { powershell: 'ps1', cmd: 'cmd', bash: 'sh' };
    const Plain = { shell: 'powershell', edition: '5', bits: 64, seconds: 300, user: false, platforms: ['windows'], ok: 0, warning: 2, bad: 1, script: '', inputs: [], outputs: [], mask: [], view: [], heal: { enabled: false, script: null, shell: 'powershell', code: '', on: 'bad', max: 2, hours: 24, recheck: 2, alarmNow: false } };
    const languageOf = d => d.shell === 'bash' ? 'Bash' : d.shell === 'cmd' ? 'CMD' : (d.edition === '7' ? 'PowerShell 7' : 'PowerShell 5.1') + (d.bits === 32 ? ' (32 Bit)' : '');
    const Same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
    const set = (s, v) => { if (s.bastionSet) s.bastionSet(v); else s.value = v; };
    /** Schalter mit Text, die ganze Zeile zählt. */
    function toggle(text, on, change, hint) {
        const i = input('', { type: 'checkbox' }); i.checked = !!on; i.setAttribute('role', 'switch'); i.addEventListener('change', () => change?.(i.checked));
        const l = el('label', 'lb-toggle', el('span', 'asg-switch small', i, el('span', 'asg-switch-track')), el('span', null, text, hint && el('small', 'muted block', hint))); l.input = i; return l;
    }
    /** Knöpfe nebeneinander, von denen einer gilt. */
    function segment(options, value, change, label) {
        const box = el('div', 'lb-seg'); box.setAttribute('role', 'radiogroup'); if (label) box.setAttribute('aria-label', label);
        const draw = () => { for (const b of box.children) { const on = b.dataset.value === String(value); b.classList.toggle('on', on); b.setAttribute('aria-checked', on); } };
        for (const [v, t] of options) { const b = el('button', null, t); b.type = 'button'; b.dataset.value = v; b.setAttribute('role', 'radio'); b.addEventListener('click', () => { value = v; draw(); change(v); }); box.append(b); }
        draw(); box.set = v => { value = v; draw(); }; return box;
    }
    const categorySelect = (list, value) => { const s = select([['', 'Ohne Kategorie'], ...list.map(c => [c.id, c.name])], value ?? ''); s.dataset.search = ''; for (const o of [...s.options].slice(1)) o.translate = false; return s; };
    const card = (title, hint, on) => { const i = input('', { type: 'checkbox' }); i.checked = !!on; const l = el('label', 'ac-choice', i, el('span', null, el('strong', null, title), el('small', 'muted block', hint))); l.input = i; return l; };
    const numberField = (v, min, max) => { const i = input(v ?? '', { type: 'number' }); if (min != null) i.min = min; if (max != null) i.max = max; return i; };
    const table = (heads, rows, none) => {
        const t = el('table', 'devices lb-table lb-plain', el('thead', null, el('tr', null, ...heads.map(h => el('th', null, h)))), el('tbody', null, ...rows));
        if (!rows.length) t.tBodies[0].append(el('tr', null, Object.assign(el('td', 'muted empty-row', none), { colSpan: heads.length })));
        return el('div', 'table-scroll', t);
    };

    async function open(id, done, { copy, category, preset } = {}) {
        const [data, choices] = await Promise.all([id ? get('Script', { id }) : null, get('Choices')]);
        if (id && !data || !choices) return;
        const edit = may('edit'), fresh = !id || copy, from = data ?? preset ?? {}, name0 = copy ? `${from.name} (${bastionSay('Kopie')})` : from.name ?? '';
        const f = K.dialog(fresh ? 'Neues Skript' : from.name, 'lb-edit lb-editor'); if (!fresh) f.head.translate = false;
        f.content.dataset.noDirty = '';
        if (!fresh) f.head.after(el('span', 'jb-states', data.state === 'unchecked' ? badge('warn', 'Ungeprüft') : badge('ok', 'Freigegeben'), data.state === 'newer' && badge('info', 'Neue Fassung')));
        let def = structuredClone({ ...Plain, ...from.definition, heal: { ...Plain.heal, ...from.definition?.heal } }), started = null, tab = 'general';
        const changed = () => { counts(); };

        // ---- Allgemein ----
        const name = input(name0, { max: 100 }), group = categorySelect(choices.categories, fresh && !copy ? category ?? from.category : from.category), about = input(from.description ?? '', { max: 1000, lines: 2 });
        const checks = card('Monitoring', 'Läuft als Check oder zur Selbstheilung. Der Rückgabewert entscheidet über OK, Warnung oder Fehler.', from.checks), jobs = card('Job', 'Läuft nach Plan, von Hand am Gerät oder zur Selbstheilung.', from.jobs), flows = card('Workflow', 'Läuft als Schritt „Skript ausführen“ in einem Workflow.', from.workflows ?? from.jobs);
        const shell = select(Shells, def.shell), edition = select([['5', 'Windows PowerShell 5.1'], ['7', 'PowerShell 7']], def.edition), bits = select([['64', '64 Bit'], ['32', '32 Bit']], String(def.bits));
        const minutes = def.seconds % 60 === 0, time = numberField(minutes ? def.seconds / 60 : def.seconds, 1), unit = select([['60', 'Minuten'], ['1', 'Sekunden']], minutes ? '60' : '1'), user = select([['', 'SYSTEM'], ['1', 'Angemeldeter Benutzer']], def.user ? '1' : '');
        const systems = Systems.map(([k, t]) => { const c = check(t, def.platforms.includes(k), () => fits()); c.key = k; return c; }), ok = numberField(def.ok), warning = numberField(def.warning), bad = numberField(def.bad), identity = input(fresh ? '' : from.identity, { mono: true }); identity.readOnly = true;
        const renew = button('Neu erzeugen', 'secondary', () => { identity.value = crypto.randomUUID?.() ?? '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c => (+c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> +c / 4).toString(16)); identity.dispatchEvent(new Event('change', { bubbles: true })); renewed.hidden = false; }), renewed = el('div', 'notice warn', el('span', null, 'Gilt erst mit „Speichern“. Danach ist es für Bastion beim Import ein anderes Skript.'), data?.shared && el('span', null, ' Das Skript ist in der Community geteilt: Wer es dort schon übernommen hat, bekommt die nächste Fassung als zweites Skript.'), data?.origin && data?.origin !== 'own' && el('span', null, ' Das Skript wurde übernommen: Die nächste Fassung von dort kommt als zweites Skript, dieses hier bleibt, wie es ist.')); renewed.hidden = true;
        const editionField = field('PowerShell-Version', edition), bitsField = field('Architektur', bits), note = el('p', 'muted fine');
        /** Was sich ausschließt, lässt sich gar nicht erst wählen. */
        function fits() {
            const s = shell.value, ps = s === 'powershell'; editionField.hidden = !ps; bitsField.hidden = s === 'bash';
            const unix = s === 'bash' || ps && edition.value === '7' && bits.value === '64';
            for (const c of systems) { const can = c.key === 'windows' ? s !== 'bash' : unix; c.input.disabled = !can || !edit; if (!can) c.input.checked = false; }
            if (!systems.some(c => c.input.checked)) for (const c of systems) if (!c.input.disabled && (s === 'bash' ? c.key === 'linux' : c.key === 'windows')) c.input.checked = true;
            note.textContent = s === 'bash' ? 'Bash läuft unter Linux und macOS.' : s === 'cmd' ? 'CMD läuft nur unter Windows.' : edition.value === '7' ? bits.value === '32' ? 'PowerShell 7 in 32 Bit ist selten installiert. Fehlt es am Gerät, läuft das Skript dort nicht, und Bastion sagt, was zu tun ist.' : 'PowerShell 7 gehört nicht zu Windows. Fehlt es am Gerät, läuft das Skript dort nicht, und Bastion sagt, was zu tun ist.' : 'Windows PowerShell 5.1 gehört zu jedem Windows.';
            code?.shell(s); facts();
        }
        const general = el('div', 'lb-side',
            el('div', 'lb-2', field('Name', name), field('Kategorie', group)), field('Beschreibung', about),
            el('div', 'field', el('span', null, 'Einsatz'), el('div', 'lb-3', checks, jobs, flows)),
            el('div', 'lb-3', field('Sprache', shell), editionField, bitsField), note,
            el('div', 'lb-3', el('div', 'field', el('span', null, 'Höchstdauer'), el('div', 'lb-pair', time, unit), el('small', 'muted', 'Danach bricht der Agent ab.')), field('Läuft als', user, 'SYSTEM heißt unter Linux und macOS root.'), el('div', 'field', el('span', null, 'Betriebssystem'), el('div', 'lb-checks', ...systems))),
            el('div', 'lb-3', field('Rückgabewert für OK', ok), field('Rückgabewert für Warnung', warning), field('Rückgabewert für Fehler', bad, 'Alles andere zählt auch als Fehler.')),
            !fresh && field('Kennung für den Austausch', el('div', 'lb-renew', identity, renew), 'Daran erkennt Bastion dasselbe Skript beim Import wieder und legt es nicht doppelt an.'), !fresh && renewed,
            !fresh && data.origin !== 'own' && el('p', 'muted fine', 'Herkunft: ', raw('span', null, `${data.originName}${data.path ? ` / ${data.path}` : ''}${data.license ? ` · ${data.license}` : ''}`)),
            !fresh && data.places.length > 0 && el('p', 'muted fine', 'Verwendet in: ', raw('span', null, data.places.slice(0, 20).join(', '))));

        // ---- Skript ----
        const factLine = raw('span', 'muted', ''), code = K.editor(def.script, def.shell, () => { facts(); }, !edit), file = input('', { type: 'file' }); file.hidden = true; file.accept = '.ps1,.psm1,.cmd,.bat,.sh,.bash,.txt';
        function facts() { if (code) factLine.textContent = `${languageOf(readGeneral())} · ${code.value ? code.value.split('\n').length : 0} ${bastionSay('Zeilen')}`; }
        const insertButton = withIcon(Icons.into, 'Eingabe einfügen', 'secondary small', b => {
            if (!def.inputs.length) { bastionToast('Lege zuerst im Reiter „Eingaben“ eine an.'); return; }
            const r = b.getBoundingClientRect(); bastionMenu(r.left, r.bottom, bastionSay('Eingabe einfügen'), [def.inputs.map(i => bastionMenu.item(i.name, Icons.into, i.label)).join('')], n => code.insert(shell.value === 'powershell' ? `$${n}` : shell.value === 'bash' ? `"$${n}"` : `%${n}%`));
        });
        file.addEventListener('change', async () => {
            const got = file.files[0]; file.value = ''; if (!got) return;
            const r = await post('Read', [{ name: got.name, data: await base64(got) }], true), one = r.files?.[0];
            if (!one || one.problem) { bastionToast(one?.problem ?? r.message, 'error'); return; }
            if (code.value.trim() && !await bastionConfirm('Der jetzige Text im Editor wird ersetzt. Gespeichert ist erst, wenn du auf „Speichern“ klickst.', { title: 'Datei laden?', ok: 'Ersetzen' })) return;
            code.value = one.definition.script; set(shell, one.definition.shell); if (!name.value.trim()) name.value = one.name; if (!about.value.trim()) about.value = one.description;
            merge(one.definition.inputs); fits(); changed();
        });
        const codeTab = el('div', 'lb-side', el('div', 'lb-line', factLine, el('span', 'lb-sp'), withIcon(Icons.search, 'Suchen', 'secondary small', () => code.find()), edit && insertButton, edit && withIcon(Icons.file, 'Aus Datei laden', 'secondary small', () => file.click()), !fresh && withIcon(Icons.hist, 'Frühere Fassungen', 'secondary small', () => versions(id, () => { f.d.close(); done?.(); open(id, done); }, data)), file), code.box,
            el('p', 'muted fine', 'Schreib keine Kennwörter ins Skript. Dafür gibt es Eingaben vom Typ „Kennwort“.'));

        // ---- Eingaben ----
        const inputBox = el('div', 'lb-side'), outputBox = el('div', 'lb-side');
        const variable = n => shell.value === 'cmd' ? `%${n}%` : `$${n}`, fieldName = key => choices.fields.find(x => x.key.toLowerCase() === key.toLowerCase())?.name ?? key;
        function merge(found) {
            const now = new Set(def.inputs.map(i => i.name.toLowerCase())), add = (found ?? []).filter(i => !now.has(i.name.toLowerCase()));
            def.inputs = [...def.inputs, ...add]; drawInputs(); return add.length;
        }
        const tools = (change, remove) => el('td', 'asg-actions', iconButton(Icons.pen, 'Bearbeiten', change), iconButton(Icons.bin, 'Löschen', remove, 'danger'));
        function drawInputs() {
            inputBox.replaceChildren(el('div', 'lb-line', el('p', 'muted', 'Was das Skript wissen muss. Im Skript heißt der Wert wie der technische Name.'), el('span', 'lb-sp'), edit && withIcon(Icons.into, 'Aus dem Skript lesen', 'secondary small', async b => {
                b.disabled = true; const r = await post('Read', [{ name: 'skript.' + Endings[shell.value], text: code.value, shell: shell.value }], true); b.disabled = false;
                const one = r.files?.[0]; if (!one || one.problem) { bastionToast(one?.problem ?? r.message, 'error'); return; }
                const n = merge(one.definition.inputs); changed(); bastionToast(n === 0 ? 'Im Skript steht keine neue Eingabe.' : n === 1 ? 'Eine Eingabe übernommen.' : `${n} Eingaben übernommen.`, n ? 'ok' : undefined);
            }), edit && withIcon(Icons.plus, 'Eingabe', 'small', () => editInput(null))),
            table(['Name', 'Typ', 'Vorgabe', 'Wert kommt aus', 'Pflicht', ''], def.inputs.map(i => el('tr', null,
                el('td', null, raw('strong', null, i.label), raw('small', 'muted block mono', variable(i.name))), el('td', null, badge('outline', InputTypes[i.type])), el('td', null, i.default === '' ? el('span', 'muted', Dash) : i.type === 'password' ? Stars : i.type === 'bool' ? i.default === 'true' ? 'Ja' : 'Nein' : raw('span', null, i.default)),
                el('td', null, i.field ? el('span', null, 'Eigenes Feld ', raw('span', null, `„${fieldName(i.field)}“`)) : el('span', 'muted', Dash)), el('td', null, i.required && badge('info', 'Pflicht')), edit ? tools(() => editInput(i), async () => { if (await bastionConfirm('Jobs und Checks geben diesen Wert dann nicht mehr mit.', { title: `Eingabe „${i.label}“ löschen?`, ok: 'Löschen', danger: true })) { def.inputs = def.inputs.filter(x => x !== i); drawInputs(); changed(); } }) : el('td')))
                , 'Noch keine Eingabe.'));
        }
        function editInput(i) {
            const g = K.dialog(i ? 'Eingabe bearbeiten' : 'Neue Eingabe', 'lb-m'), tech = input(i?.name ?? '', { max: 64, mono: true }), label = input(i?.label ?? '', { max: 100 }), type = select(Object.entries(InputTypes), i?.type ?? 'text'), options = input((i?.options ?? []).join('\n'), { lines: 4 }), source = fieldSelect(choices.fields, i?.field, 'Kein Feld'), hint = input(i?.hint ?? '', { max: 300 }), required = toggle('Pflicht', i?.required), slot = el('div'); g.d.dataset.noDraft = '';
            let first = i?.default ?? '', given = null;
            const optionsField = field('Einträge der Auswahl', options, 'Je Zeile einer.'), listed = () => options.value.split('\n').map(o => o.trim()).filter(Boolean);
            const draw = () => {
                const t = type.value, old = given && !(t === 'password') ? given.value : first; optionsField.hidden = t !== 'choice';
                given = t === 'bool' ? select([['', 'Keine'], ['true', 'Ja'], ['false', 'Nein']], old) : t === 'choice' ? select([['', 'Keine'], ...listed().map(o => [o, o])], old) : input(t === 'password' ? '' : old, { type: t === 'password' ? 'password' : t === 'date' ? 'date' : t === 'number' ? 'number' : 'text', max: t === 'number' || t === 'date' ? 0 : 2000 });
                if (t === 'number') given.step = 'any'; if (t === 'password') { given.autocomplete = 'new-password'; if (i?.type === 'password' && i.default) given.placeholder = 'Gespeichert, zum Ändern neu eingeben'; }
                slot.replaceChildren(field('Vorgabe', given, t === 'password' ? 'Kennwörter speichert Bastion verschlüsselt und gibt sie dem Skript nur beim Lauf mit. In Ausgabe, Log, API und MCP steht dafür ***.' : 'Gilt, wenn niemand etwas anderes einträgt.'));
            };
            type.addEventListener('change', draw); options.addEventListener('change', draw); draw();
            g.content.append(el('div', 'lb-2', field('Technischer Name', tech, 'So heißt der Wert im Skript, ohne $.'), field('Anzeigename', label)), field('Typ', type), optionsField, slot, field('Eigenes Feld (optional)', source, 'Hat das Feld am Gerät, Standort oder Kunden einen Wert, gilt er vor der Vorgabe.'), field('Hinweis', hint, 'Steht klein unter dem Feld.'), required);
            g.ok.textContent = 'Übernehmen';
            g.ok.onclick = () => {
                const n = tech.value.trim().replace(/^\$/, '');
                if (!/^[A-Za-z_]\w{0,63}$/.test(n)) { g.say('Als technischer Name gehen Buchstaben ohne Umlaute, Ziffern und „_“, nicht am Anfang eine Ziffer.'); return; }
                if (def.inputs.some(x => x !== i && x.name.toLowerCase() === n.toLowerCase())) { g.say(`Die Eingabe „${n}“ gibt es schon.`); return; }
                if (type.value === 'choice' && !listed().length) { g.say('Trage mindestens einen Eintrag für die Auswahl ein.'); return; }
                if (given.validity?.badInput) { g.say('Die Vorgabe muss eine Zahl sein.'); return; }
                const next = { name: n, label: label.value.trim() || n, type: type.value, default: type.value === 'password' && !given.value && i?.type === 'password' ? i.default : given.value, required: required.input.checked, field: source.value, hint: hint.value.trim(), options: type.value === 'choice' ? listed() : [] };
                // Heißt die Eingabe jetzt anders, zieht ihr Feld in der Eingabemaske mit um.
                if (i && i.name !== n) def.mask = def.mask.map(m => m.input.toLowerCase() === i.name.toLowerCase() ? { ...m, input: n } : m);
                def.inputs = i ? def.inputs.map(x => x === i ? next : x) : [...def.inputs, next]; g.d.close(); drawInputs(); changed();
            };
        }

        // ---- Rückgaben ----
        function drawOutputs() {
            const sample = Object.fromEntries(def.outputs.slice(0, 4).map(o => [o.name.split('.')[0], { number: 8.4, bool: true, date: '2026-12-31' }[o.type] ?? 'Text']));
            const example = raw('pre', 'ac-code', JSON.stringify({ status: 'ok', summary: bastionSay('Alles in Ordnung'), output: Object.keys(sample).length ? sample : { frei_gb: 8.4 } }, null, 2));
            const simple = shell.value === 'bash' ? 'knr="00123"' : shell.value === 'cmd' ? 'set "knr=00123"' : '$knr = "00123"';
            const power = '@{ status = "ok"; summary = "Alles in Ordnung"; output = @{ frei_gb = 8.4 } } | ConvertTo-Json -Depth 6 -Compress', other = shell.value === 'bash' ? 'echo \'{"status":"ok","summary":"Alles in Ordnung","output":{"frei_gb":8.4}}\'' : shell.value === 'cmd' ? 'echo {"status":"ok","summary":"Alles in Ordnung","output":{"frei_gb":8.4}}' : power;
            outputBox.replaceChildren(el('div', 'lb-line', el('p', 'muted', 'Was das Skript zurückgibt. Es genügt, im Skript die Variable mit diesem Namen zu setzen, Bastion liest sie danach aus.'), el('span', 'lb-sp'), edit && withIcon(Icons.plus, 'Rückgabe', 'small', () => editOutput(null))),
                table(['Name', 'Typ', 'Wenn leer', 'Ziel', ''], def.outputs.map(o => el('tr', null, el('td', null, raw('strong', null, o.label), raw('small', 'muted block mono', o.name)), el('td', null, badge('outline', OutputTypes[o.type])), el('td', null, o.empty ? raw('span', null, o.empty) : el('span', 'muted', Dash)),
                    el('td', null, o.field ? el('span', null, 'Eigenes Feld ', raw('span', null, `„${fieldName(o.field)}“`)) : 'Nur im Ergebnis zeigen'), edit ? tools(() => editOutput(o), async () => { if (await bastionConfirm('Das eigene Feld behält seinen letzten Wert.', { title: `Rückgabe „${o.label}“ löschen?`, ok: 'Löschen', danger: true })) { def.outputs = def.outputs.filter(x => x !== o); drawOutputs(); changed(); } }) : el('td'))), 'Noch keine Rückgabe.'),
                el('div', 'lb-box', el('h3', null, 'So geht es am einfachsten'), el('p', 'muted', 'Setze im Skript die Variable und trag hier ihren Namen ein. Oder klick auf „Auf Gerät testen“: Danach siehst du alle Variablen mit ihrem Wert und wählst, welche in ein eigenes Feld gehen.'), el('div', 'ac-code-box', raw('pre', 'ac-code', simple)),
                    el('small', 'muted', 'Das geht ab Agent 0.108.0, auch wenn das Skript mit „exit“ endet. Kennwörter überträgt Bastion dabei nicht.')),
                el('div', 'lb-box', el('h3', null, 'Oder das Skript gibt JSON aus'), el('p', 'muted', 'Am Ende darf das Skript ein JSON-Objekt schreiben. Was darin steht, geht vor. Text davor ist erlaubt. „status“ ist ok, warning oder error, „summary“ die kurze Meldung, in „output“ stehen die Werte, auch Listen für Tabellen.'), el('div', 'ac-code-box', example),
                    el('p', 'muted', 'Zum Beispiel so:'), el('div', 'ac-code-box', raw('pre', 'ac-code', other), iconButton(Icons.copy, 'Kopieren', () => window.bastionDom.copy(other))),
                    el('small', 'muted', 'Fehlt ein Wert oder passt er nicht zum Typ, bleibt das Feld, wie es war, und der Lauf nennt den Grund. Sagen „status“ und Rückgabewert etwas Verschiedenes, gilt das Schlechtere.')));
        }
        /** Aus dem Test: eine Variable wird zur Rückgabe. */
        const take = {
            known: n => { const o = def.outputs.find(x => x.name.toLowerCase() === n.toLowerCase()); return o && (o.field ? `→ ${fieldName(o.field)}` : null); },
            add: v => editOutput(def.outputs.find(x => x.name.toLowerCase() === v.name.toLowerCase()) ?? null, v),
        };
        const NewField = '+';
        async function newField(key, label, type) {
            const targets = { windows: ['server', 'client'], linux: ['linux'], macos: ['mac'] }, body = new URLSearchParams({ TechName: key, Name: label, Type: type });
            for (const t of systems.filter(c => c.input.checked).flatMap(c => targets[c.key] ?? [])) body.append('Targets', t);
            try {
                const r = await fetch('/settings/fields?handler=Save', { method: 'POST', body, headers: { RequestVerificationToken: K.token() } }), a = r.ok ? await r.json() : {};
                if (!a.error && !a.message) return 'Das Feld ließ sich nicht anlegen.'; if (a.error) return a.error;
            } catch { return 'Der Server ist nicht erreichbar.'; }
            choices.fields.push({ key, name: label, type, targets: [], fill: true }); return null;
        }
        function editOutput(o, seen) {
            const guess = seen && ({ number: 'number', bool: 'bool', date: 'date' }[seen.type] ?? 'text'), fill = choices.fields.filter(x => x.fill), own = seen && fill.find(x => x.key.toLowerCase() === seen.name.toLowerCase());
            const g = K.dialog(seen ? 'In eigenes Feld schreiben' : o ? 'Rückgabe bearbeiten' : 'Neue Rückgabe', 'lb-m'), tech = input(o?.name ?? seen?.name ?? '', { max: 200, mono: true }), label = input(o?.label ?? own?.name ?? seen?.name ?? '', { max: 100 }), type = select(Object.entries(OutputTypes), o?.type ?? guess ?? 'text'), empty = input(o?.empty ?? '', { max: 200 }), target = fieldSelect(fill, o?.field || own?.key, 'Nur im Ergebnis zeigen'); g.d.dataset.noDraft = '';
            const creates = window.bastionMay('customfields.manage.edit') && (!seen || !own); if (creates) target.add(new Option(bastionSay('Neues Feld anlegen'), NewField), 1);
            if (seen && creates && !o?.field) target.value = NewField;
            if (seen) g.content.append(el('p', 'muted', 'Wert beim Test: ', raw('strong', null, seen.value || Dash)));
            g.content.append(el('div', 'lb-2', field('Technischer Name', tech, 'So heißt die Variable im Skript, oder der Name in „output“ (dort mit Punkten auch darin: speicher.frei).'), field('Anzeigename', label)), el('div', 'lb-2', field('Typ', type, 'Bei Text bleiben führende Nullen stehen.'), field('Wenn leer', empty, 'Das trägt Bastion ein, wenn der Wert leer ist.')), field('Ziel', target, 'Zur Wahl stehen eigene Felder von Geräten.'));
            g.ok.textContent = 'Übernehmen'; if (seen) tech.readOnly = true;
            g.ok.onclick = () => g.busy(async () => {
                const n = tech.value.trim(), shown = label.value.trim() || n;
                if (!n) { g.say('Der technische Name fehlt.'); return; }
                if (def.outputs.some(x => x !== o && x.name.toLowerCase() === n.toLowerCase())) { g.say(`Die Rückgabe „${n}“ gibt es schon.`); return; }
                let into = target.value;
                if (into === NewField) { into = n.replace(/\W+/g, '_').replace(/^[^A-Za-z]+/, ''); const wrong = await newField(into, shown, type.value); if (wrong) { g.say(wrong); return; } }
                const next = { name: n, label: shown, type: type.value, empty: empty.value.trim(), field: into };
                def.outputs = o ? def.outputs.map(x => x === o ? next : x) : [...def.outputs, next]; g.d.close(); drawOutputs(); changed(); counts();
                if (seen) { take.again?.(); bastionToast('Die Rückgabe ist angelegt. Sie gilt, sobald du das Skript speicherst.', 'ok'); }
            });
        }

        // ---- Selbstheilung ----
        const healBox = el('div', 'lb-side'); let healCode = null, readHeal = () => def.heal;
        function drawHeal() {
            const h = def.heal, body = el('div', 'lb-side'), own = el('div', 'lb-side'), lib = el('div'); let mode = h.script || !h.code ? 'library' : 'own';
            const on = toggle(el('strong', null, 'Selbstheilung einschalten'), h.enabled, v => { body.hidden = !v; }); body.hidden = !h.enabled;
            const script = select([['', 'Bitte wählen …'], ...choices.heals.filter(x => x.id !== id).map(x => [x.id, `${x.name} (${x.language}, ${[x.checks && bastionSay('Monitoring'), x.jobs && bastionSay('Job')].filter(Boolean).join(' + ')})`])], h.script ?? ''); script.dataset.search = ''; script.translate = false;
            if (h.script && script.value !== h.script) { script.add(new Option(bastionSay('Nicht mehr verfügbar'), h.script)); script.value = h.script; }
            const kind = select(Shells, h.shell), when2 = select([['bad', 'Fehler'], ['warn', 'Warnung und Fehler']], h.on), max = numberField(h.max, 1, 100), hours = numberField(h.hours, 1, 720), recheck = numberField(h.recheck, 1, 1440), alarm = select([['', 'Erst, wenn die Heilung nicht hilft'], ['1', 'Sofort']], h.alarmNow ? '1' : '');
            healCode = K.editor(h.code, h.shell, null, !edit); kind.addEventListener('change', () => healCode.shell(kind.value));
            lib.append(field('Skript', script, 'Nur freigegebene Skripte mit Einsatz „Monitoring“ oder „Job“. Es läuft mit seinen eigenen Vorgaben.')); own.append(field('Sprache', kind), healCode.box);
            const show = () => { lib.hidden = mode !== 'library'; own.hidden = mode !== 'own'; }; show();
            body.append(segment([['library', 'Skript aus der Bibliothek'], ['own', 'Eigenes Skript']], mode, v => { mode = v; show(); }, 'Womit heilen?'), lib, own,
                el('div', 'lb-2', field('Starten bei', when2), field('Alarm', alarm)),
                el('div', 'lb-2', el('div', 'field', el('span', null, 'Höchstens'), el('div', 'lb-pair', max, el('span', 'muted', '-mal in'), hours, el('span', 'muted', 'Stunden')), el('small', 'muted', 'Danach kommt nur noch der Alarm.')), el('div', 'field', el('span', null, 'Danach neu prüfen'), el('div', 'lb-pair', el('span', 'muted', 'nach'), recheck, el('span', 'muted', 'Minuten')))),
                el('div', 'lb-box', el('h3', null, 'Ablauf'), el('p', 'muted', 'Der Check meldet einen Fehler, das zweite Skript startet, Bastion wartet und prüft neu. Ist dann alles in Ordnung, steht im Verlauf „Selbst geheilt“, sonst öffnet der Alarm.')));
            healBox.replaceChildren(el('p', 'muted', 'Meldet dieses Skript als Check einen Fehler, startet Bastion auf demselben Gerät ein zweites Skript. Ab Werk ist das aus.'), on, body);
            readHeal = () => ({ enabled: on.input.checked, script: mode === 'library' ? script.value || null : null, shell: kind.value, code: mode === 'own' ? healCode.value : '', on: when2.value, max: Number(max.value) || 0, hours: Number(hours.value) || 0, recheck: Number(recheck.value) || 0, alarmNow: !!alarm.value });
        }

        // ---- Anzeige ----
        const ui = E.builder(def, { changed, edit, name: () => name.value, last: fresh ? null : id });

        // ---- Zusammen ----
        const readGeneral = () => ({ shell: shell.value, edition: edition.value, bits: Number(bits.value), seconds: Math.round(Number(time.value) * Number(unit.value)) || 0, user: !!user.value, platforms: systems.filter(c => c.input.checked).map(c => c.key), ok: Number(ok.value) || 0, warning: Number(warning.value) || 0, bad: Number(bad.value) || 0 });
        const collect = () => ({ name: name.value.trim(), description: about.value.trim(), category: group.value, checks: checks.input.checked, jobs: jobs.input.checked, workflows: flows.input.checked, definition: { ...def, ...readGeneral(), script: code.value, heal: readHeal() } });
        const Tabs = { general: ['Allgemein', Icons.set, general], code: ['Skript', Icons.code, codeTab], inputs: ['Eingaben', Icons.into, inputBox, () => def.inputs.length], outputs: ['Rückgaben', Icons.out, outputBox, () => def.outputs.length], heal: ['Selbstheilung', Icons.heal, healBox], view: ['Anzeige', Icons.ui, ui.box] };
        const nav = el('nav', 'tabs wrap'), badges = {}; nav.setAttribute('aria-label', 'Bereich');
        const buttons = Object.fromEntries(Object.entries(Tabs).map(([key, [text, d, , n]]) => { const b = el('button', null, icon(d), ' ', el('span', null, text)); b.type = 'button'; if (n) b.append(' ', badges[key] = el('span', 'count-badge')); b.addEventListener('click', () => go(key)); return [key, b]; }));
        nav.append(...Object.values(buttons));
        function counts() { for (const [key, b] of Object.entries(badges)) { const n = Tabs[key][3](); b.textContent = n; b.hidden = !n; } }
        function go(key) {
            tab = key; for (const [k, b] of Object.entries(buttons)) { b.classList.toggle('active', k === key); b.setAttribute('aria-current', k === key ? 'page' : 'false'); Tabs[k][2].hidden = k !== key; }
            if (key === 'view') ui.draw(); if (key === 'outputs') drawOutputs(); if (key === 'inputs') drawInputs(); if (key === 'code') { facts(); code.shell(shell.value); }
        }
        for (const s of [shell, edition, bits]) s.addEventListener('change', fits);
        f.content.append(nav, ...Object.values(Tabs).map(t => t[2]));
        drawInputs(); drawOutputs(); drawHeal(); fits(); counts(); go('general');
        if (!edit) for (const x of [...general.querySelectorAll('input,select,textarea'), ...healBox.querySelectorAll('input,select,textarea')]) x.disabled = true;

        // Kennwörter gehören nicht in den Entwurf.
        const safe = s => ({ ...s, definition: { ...s.definition, inputs: s.definition.inputs.map(i => i.type === 'password' && i.default !== Stars ? { ...i, default: '' } : i) } });
        started = collect();
        f.d.bastionState = {
            dirty: () => edit && !Same(collect(), started), read: () => ({ ...safe(collect()), tab }),
            apply(s) {
                def = Object.assign(def, structuredClone(s.definition)); name.value = s.name; about.value = s.description; set(group, s.category); checks.input.checked = s.checks; jobs.input.checked = s.jobs; flows.input.checked = s.workflows ?? s.jobs;
                set(shell, def.shell); set(edition, def.edition); set(bits, String(def.bits)); const m = def.seconds % 60 === 0; time.value = m ? def.seconds / 60 : def.seconds; set(unit, m ? '60' : '1'); set(user, def.user ? '1' : ''); for (const c of systems) c.input.checked = def.platforms.includes(c.key);
                ok.value = def.ok; warning.value = def.warning; bad.value = def.bad; code.value = def.script; drawInputs(); drawOutputs(); drawHeal(); fits(); counts(); go(s.tab in Tabs ? s.tab : tab);
            },
        };

        // ---- Knöpfe ----
        const testing = may('release') && withIcon(Icons.run, 'Auf Gerät testen', 'secondary', () => { const now = collect(); E.test({ script: fresh ? null : id, name: now.name, definition: now.definition, take: edit && take }); });
        f.left(testing, !fresh && data.origin === 'own' && window.bastionMay('community.share') && withIcon(Icons.share, 'Teilen', 'secondary', () => window.bastionShare('script', id, data.name)), !fresh && data.state !== 'released' && withIcon(Icons.eye, data.state === 'newer' ? 'Neue Fassung vergleichen' : 'Prüfen', 'secondary', () => { f.d.close(); E.review(id, done); }));
        if (!edit) { f.ok.hidden = true; f.cancel.textContent = 'Schließen'; return f; }
        f.ok.textContent = 'Speichern';
        f.ok.onclick = () => f.busy(async () => {
            const now = collect();
            if (!now.name) { go('general'); f.say('Gib dem Skript einen Namen.'); name.focus(); return; }
            if (!now.definition.script.trim()) { go('code'); f.say('Das Skript ist noch leer.'); return; }
            const stray = ui.problem(); if (stray) { go('view'); f.say(stray); return; }
            const r = await post('Save', { script: fresh ? null : id, ...now, identity: fresh ? preset?.identity : identity.value }, true);
            if (!r.ok) { f.say(r.message); return; }
            bastionDialogSaved(f.d); f.d.close(); bastionToast(r.message, 'ok', r.extra?.state === 'released' ? undefined : 8000); done?.(r.extra);
        });
        if (fresh) name.focus();
        return f;
    }
    /** Eigenes Feld als Auswahl, bei Klick auf „leer“ bleibt es ohne. */
    function fieldSelect(fields, value, none) {
        const s = select([['', none], ...fields.map(x => [x.key, `${x.name} (${x.key})`])], ''); s.dataset.search = ''; for (const o of [...s.options].slice(1)) o.translate = false;
        const hit = value && fields.find(x => x.key.toLowerCase() === value.toLowerCase()); if (value && !hit) s.add(new Option(value, value)); s.value = hit ? hit.key : value || '';
        return s;
    }
    /** Datei als Base64, der Server erkennt daraus auch UTF-16 und alte Windows-Schriftsätze. */
    const base64 = file => new Promise((done, fail) => { const r = new FileReader(); r.onload = () => done(String(r.result).split(',')[1] ?? ''); r.onerror = fail; r.readAsDataURL(file); });

    // ---------- Frühere Fassungen ----------
    async function versions(id, done, known) {
        const data = known ?? await get('Script', { id }); if (!data) return;
        const f = K.dialog('Frühere Fassungen', 'lb-edit'), list = el('div', 'lb-picks'), side = el('div'); f.d.dataset.noDraft = f.d.dataset.noDirty = ''; f.head.after(raw('small', 'muted', data.name));
        let picked = null; f.cancel.textContent = 'Schließen'; f.ok.textContent = 'Diese Fassung zurückholen'; f.ok.disabled = true; f.ok.hidden = !may('edit');
        const cards = data.versions.map(v => {
            const b = el('button', 'lb-pick', el('span', null, el('strong', null, `Fassung ${v.number}`), el('small', 'muted', raw('span', null, `${when(v.created)}${v.by ? ` · ${v.by}` : ''}`)), v.note && raw('small', 'muted', v.note)), el('span', 'ac-tags', v.active && badge('ok', 'Läuft auf den Geräten'), v.current && !v.active && badge('info', 'Neueste')));
            b.type = 'button'; b.addEventListener('click', () => pick(v, b)); return b;
        });
        async function pick(v, b) {
            for (const c of cards) c.classList.toggle('on', c === b);
            const r = await get('Script', { id, version: v.id }); if (!r) return;
            picked = v; f.ok.disabled = v.current;
            side.replaceChildren(el('p', 'muted fine', v.released ? `Freigegeben am ${when(v.released)} von ${v.releasedBy || Dash}` : 'Nie freigegeben'), K.code(r.definition.script, { shell: r.definition.shell }));
        }
        list.append(...cards); f.content.append(el('div', 'lb-rev lb-old', side, el('div', 'lb-side', list)));
        f.ok.onclick = async () => { if (!await bastionConfirm('Sie wird zur neuesten Fassung. Die jetzige bleibt in der Liste.', { title: `Fassung ${picked.number} zurückholen?`, ok: 'Zurückholen' })) return; const r = await act('Restore', { id, version: picked.id }); if (r.ok) { f.d.close(); done?.(); } };
        if (cards.length) pick(data.versions[0], cards[0]);
    }

    Object.assign(E, { open, versions, categorySelect, toggle, segment, card, table, numberField, set, base64, languageOf, Shells, InputTypes });
})();
