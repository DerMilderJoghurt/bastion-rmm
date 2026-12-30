// Fenster „Skript ausführen“ (ab 0.111.0), seit 0.117.0 auch mit selbst eingegebenem Skript und für mehrere Geräte zugleich.
//   bastionScripts.run(gerät, name, fertig)     ein Gerät, die Ausgabe steht gleich im Fenster
//   bastionScripts.runMany([{ id, name, net }]) mehrere Geräte, vor dem Start steht da, wo es läuft und wo nicht
//   bastionScripts.batches()                    frühere Starts auf mehreren Geräten
//   bastionScripts.keep(skript, name)           selbst eingegebenes Skript in der Bibliothek speichern
// Selbst eingeben darf nur, wer am Gerät auch die Shell benutzen darf. Das entscheidet der Server.
(() => {
    'use strict';
    const { el, icon, iconButton, button, field, input, select, finds } = window.bastionDom, K = window.bastionScripts, { raw, badge, Icons, States } = K;
    const Endings = { powershell: 'ps1', cmd: 'cmd', bash: 'sh' }, Waiting = ['info', 'Startet'], Skipped = ['outline', 'Übersprungen'];
    const stateOf = s => s === 'waiting' ? Waiting : s === 'skipped' ? Skipped : States[s] ?? States.unknown;
    const devicesText = n => n === 1 ? '1 Gerät' : `${n} Geräte`;

    // ---------- Selbst eingeben ----------
    /** Erkennt die Sprache an dem, was eindeutig ist. null = unklar. */
    function guess(text, file = '') {
        const end = /\.(ps1|psm1|cmd|bat|sh|bash|zsh)$/i.exec(file)?.[1].toLowerCase(), first = text.trimStart().split('\n', 1)[0];
        if (/^#!.*\bpwsh\b/.test(first)) return ['powershell', '7'];
        if (/^#!/.test(first) || end && /sh$/.test(end)) return ['bash'];
        if (end === 'cmd' || end === 'bat' || /^\s*(@echo\s+off|setlocal\b|rem\s|::)/im.test(text)) return ['cmd'];
        if (end || /(^|\n)\s*(\$\w+\s*=|param\s*\(|\[CmdletBinding)|\b(Get|Set|New|Remove|Start|Stop|Restart|Write|Test|Add|Invoke|Import)-[A-Z]\w+/.test(text)) return ['powershell'];
        return null;
    }
    /** platforms = Betriebssysteme der Geräte. read() liefert, was der Server braucht. */
    function own(platforms) {
        const windows = platforms.includes('windows'), unix = platforms.some(p => p !== 'windows'), most = platforms.filter(p => p === 'windows').length * 2 >= platforms.length;
        const shell = select([['powershell', 'PowerShell'], ...(windows ? [['cmd', 'CMD']] : []), ...(unix ? [['bash', 'Bash']] : [])], most ? 'powershell' : 'bash');
        const edition = select([...(windows ? [['5', 'Windows PowerShell 5.1']] : []), ['7', 'PowerShell 7']], windows ? '5' : '7'), bits = select([['64', '64 Bit'], ['32', '32 Bit']], '64');
        const time = input('5', { type: 'number' }), unit = select([['60', 'Minuten'], ['1', 'Sekunden']], '60'), user = select([['', windows ? 'SYSTEM' : 'root'], ['1', 'Angemeldeter Benutzer']], ''), name = input('', { max: 100, placeholder: bastionSay('Eigenes Skript') });
        time.min = 1;
        const editionField = field('PowerShell-Version', edition), bitsField = field('Architektur', bits), note = el('p', 'muted fine'), set = (s, v) => { if (s.bastionSet) s.bastionSet(v); else s.value = v; };
        let chosen = false, ran = '';
        const code = K.editor('', shell.value, () => { if (!chosen) take(guess(code.value)); }), file = input('', { type: 'file' }); file.hidden = true; file.accept = '.ps1,.psm1,.cmd,.bat,.sh,.bash,.txt'; file.setAttribute('aria-label', 'Datei auswählen');
        code.area.setAttribute('aria-label', 'Dein Skript'); code.area.placeholder = bastionSay('Skript hier eintippen oder einfügen …'); code.box.classList.add('lb-own');
        function take(found) {
            if (!found || ![...shell.options].some(o => o.value === found[0])) return;
            if (shell.value !== found[0]) set(shell, found[0]);
            if (found[1] && edition.value !== found[1]) set(edition, found[1]);
            fits();
        }
        function fits() {
            const s = shell.value, ps = s === 'powershell'; editionField.hidden = !ps; bitsField.hidden = s === 'bash' || !windows;
            note.textContent = windows && unix ? s === 'bash' ? 'Bash läuft unter Linux und macOS. Windows-Geräte werden übersprungen.' : s === 'cmd' ? 'CMD läuft nur unter Windows. Andere Geräte werden übersprungen.' : edition.value === '5' || bits.value === '32' ? 'Das läuft nur unter Windows. Andere Geräte werden übersprungen.' : 'PowerShell 7 muss auf den Geräten installiert sein. Fehlt es, sagt Bastion, was zu tun ist.'
                : ps && edition.value === '7' ? 'PowerShell 7 muss auf dem Gerät installiert sein. Fehlt es, sagt Bastion, was zu tun ist.' : '';
            note.hidden = !note.textContent; code.shell(s);
        }
        shell.addEventListener('change', () => { chosen = true; fits(); }); edition.addEventListener('change', fits); bits.addEventListener('change', fits);
        async function load(got) {
            if (!got) return;
            if (got.size > 400_000) { bastionToast('Die Datei ist zu groß für ein Skript.', 'error'); return; }
            const text = new TextDecoder().decode(await got.arrayBuffer());
            if (text.includes('\0')) { bastionToast('Das ist keine Textdatei.', 'error'); return; }
            if (code.value.trim() && !await bastionConfirm('Der jetzige Text im Editor wird ersetzt.', { title: 'Datei laden?', ok: 'Ersetzen' })) return;
            code.value = text.replace(/\r\n?/g, '\n'); chosen = false; take(guess(code.value, got.name)); if (!name.value.trim()) name.value = got.name.replace(/\.\w+$/, '').slice(0, 100);
        }
        file.addEventListener('change', () => { const got = file.files[0]; file.value = ''; load(got); });
        const box = el('div', 'lb-side', el('div', 'lb-3', field('Sprache', shell), editionField, bitsField), code.box, file,
            el('div', 'lb-line', el('span', 'muted fine', 'Schreib keine Kennwörter hinein: Bastion hebt den Text beim Lauf auf.'), el('span', 'lb-sp'), K.withIcon(Icons.file, 'Aus Datei laden', 'secondary small', () => file.click())), note,
            el('div', 'lb-3', field('Name im Verlauf', name), el('div', 'field', el('span', null, 'Höchstdauer'), el('div', 'lb-pair', time, unit)), field('Läuft als', user, windows && unix ? 'SYSTEM heißt unter Linux und macOS root.' : '')));
        for (const kind of ['dragover', 'drop']) box.addEventListener(kind, e => { if (![...e.dataTransfer.types].includes('Files')) return; e.preventDefault(); if (kind === 'drop') load(e.dataTransfer.files[0]); });
        fits();
        return {
            box, focus: () => code.focus(), title: () => name.value.trim() || bastionSay('Eigenes Skript'),
            read: () => ({ name: name.value.trim(), shell: shell.value, edition: edition.value, bits: +bits.value, user: !!user.value, seconds: Math.round((+time.value || 0) * +unit.value), script: code.value }),
            problem: () => code.value.trim() ? '' : 'Gib zuerst ein Skript ein.',
            /** Noch nicht gelaufener Text ginge beim Schließen verloren. */
            dirty: () => !!code.value.trim() && code.value !== ran, ran: () => { ran = code.value; },
        };
    }

    // ---------- In der Bibliothek speichern ----------
    async function keep(script, name) {
        const choices = await K.get('Choices'); if (!choices) return;
        const f = K.dialog('In der Bibliothek speichern', 'lb-s'), title = input(name && name !== bastionSay('Eigenes Skript') ? name : '', { max: 100 }), about = input('', { max: 1000, lines: 2 }), group = select([['', 'Ohne Kategorie'], ...choices.categories.map(c => [c.id, c.name])], '');
        for (const o of [...group.options].slice(1)) o.translate = false;
        f.d.dataset.noDraft = '';
        f.content.append(field('Name', title), field('Beschreibung', about), field('Kategorie', group), el('p', 'muted fine', 'Danach lässt es sich am Gerät, in Jobs und in Workflows verwenden. Eingaben, Rückgaben und Anzeige legst du in der Bibliothek fest.'));
        f.ok.textContent = 'Speichern'; title.focus();
        f.ok.addEventListener('click', () => f.busy(async () => {
            if (!title.value.trim()) { f.say('Bitte einen Namen angeben.'); return; }
            // Was das Skript als Eingabe erwartet, liest der Server aus dem Text.
            const read = await K.post('Read', [{ name: 'skript.' + Endings[script.shell], text: script.script, shell: script.shell }], true), found = read.files?.[0];
            if (!read.ok || found?.problem) { f.say(found?.problem ?? read.message); return; }
            const { shell, edition, bits, user, seconds } = script, definition = { ...found.definition, shell, edition, bits, user, seconds, script: script.script };
            definition.platforms = shell === 'bash' ? ['linux', 'macos'] : shell === 'powershell' && edition === '7' && bits === 64 ? ['windows', 'linux', 'macos'] : ['windows'];
            const r = await K.post('Save', { name: title.value, description: about.value, category: group.value || null, checks: false, jobs: true, workflows: true, definition }, true);
            if (!r.ok) { f.say(r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok', 7000);
        }));
    }

    // ---------- Ergebnis je Gerät ----------
    /** Zeichnet den Stand eines Starts in box und bleibt dran, bis alle fertig sind. */
    async function follow(id, box, extra = []) {
        const rows = new Map(), counts = el('div', 'lb-counts'), list = el('div', 'lb-devs'), q = input('', { type: 'search', placeholder: 'Gerät suchen …', label: 'Gerät suchen' }), none = el('p', 'muted', 'Kein Gerät passt zur Auswahl.');
        let only = '', now = null;
        const later = extra.map(x => ({ id: x.id, hostname: x.name, customer: '', state: 'skipped', problem: 'Netzwerkgerät ohne Agent', summary: '' }));
        function row(d) {
            const mark = el('span'), side = raw('span', 'muted lb-dev-text', ''), under = el('div', 'lb-dev-in'), box = el('details', 'lb-dev', el('summary', null, el('span', 'lb-dev-name', raw('strong', null, d.hostname), d.customer && raw('small', 'muted', d.customer)), side, mark), under);
            const r = { box, d: null, shown: '', set(next) {
                r.d = next; const [cls, text] = stateOf(next.state); mark.replaceChildren(badge(cls, text));
                side.textContent = next.problem ? bastionSay(next.problem) : next.summary || (next.finished ? K.seconds(next.milliseconds) : ''); fill();
            } };
            function fill() {
                if (!box.open) return;
                const key = r.d.run ?? r.d.state + (r.d.problem ?? ''); if (r.shown === key) return; r.shown = key;
                if (r.d.run) { const inner = el('div', 'lb-run'); under.replaceChildren(inner); K.output(r.d.run, inner); }
                else under.replaceChildren(el('p', 'muted', r.d.problem ?? (r.d.state === 'waiting' ? 'Das Skript startet gleich.' : 'Diesen Lauf gibt es nicht mehr.')));
            }
            box.addEventListener('toggle', fill);
            return r;
        }
        function draw() {
            const all = [...now.devices, ...later].sort((a, b) => (a.state === 'skipped') - (b.state === 'skipped')), groups = new Map();
            for (const d of all) { const k = stateOf(d.state); groups.set(k[1], { cls: k[0], n: (groups.get(k[1])?.n ?? 0) + 1 }); }
            if (only && !groups.has(only)) only = '';
            counts.replaceChildren(...[...groups].map(([text, g]) => { const b = el('button', 'lb-count' + (only === text ? ' on' : ''), badge(g.cls, text), raw('b', null, String(g.n))); b.type = 'button'; b.setAttribute('aria-pressed', only === text); b.addEventListener('click', () => { only = only === text ? '' : text; draw(); }); return b; }));
            let n = 0;
            for (const d of all) {
                let r = rows.get(d.id); if (!r) { rows.set(d.id, r = row(d)); list.append(r.box); }
                r.set(d); r.box.style.order = d.state === 'skipped' ? 1 : 0; r.box.hidden = only && stateOf(d.state)[1] !== only || !finds(`${d.hostname}\n${d.customer}\n${d.summary}`, q.value); if (!r.box.hidden) n++;
            }
            none.hidden = n > 0;
        }
        q.addEventListener('input', () => now && draw());
        for (let bad = 0; ;) {
            let r;
            try { r = await window.bastionDom.call(K.url('Batch', { id })); bad = 0; }
            catch (e) { if (++bad > 5) { if (!now) box.replaceChildren(el('p', 'muted', e.message)); return null; } await new Promise(next => setTimeout(next, 2000 * bad)); if (!box.isConnected) return null; continue; }
            if (r.ok === false) { box.replaceChildren(el('p', 'av-error', r.message)); return null; }
            if (!now) box.replaceChildren(counts, r.devices.length + later.length > 8 ? el('label', 'dev-search', icon(Icons.search), q) : '', list, none);
            now = r; draw();
            if (r.done) return r;
            await new Promise(next => setTimeout(next, 1500));
            if (!box.isConnected) return null;
        }
    }
    async function batches() {
        const r = await K.get('Batches'); if (!r) return;
        const f = K.dialog('Läufe auf mehreren Geräten', 'lb-m lb-wide'); f.d.dataset.noDraft = f.d.dataset.noDirty = ''; f.ok.hidden = true; f.cancel.textContent = bastionSay('Schließen');
        const back = button('Zurück', 'secondary', () => list()); f.left(back);
        function list() {
            back.hidden = true; f.head.translate = true; f.head.textContent = bastionSay('Läufe auf mehreren Geräten');
            f.content.replaceChildren(r.batches.length ? el('div', 'lb-picks', ...r.batches.map(b => {
                const e = el('button', 'lb-pick', el('span', null, raw('strong', null, b.name), raw('small', 'muted', `${K.when(b.started)} · ${b.by}`)), el('span', 'ac-tags', b.own && badge('info', 'Selbst eingegeben'), badge('outline', devicesText(b.devices)), b.skipped > 0 && badge('outline', `${b.skipped} übersprungen`)));
                e.type = 'button'; e.addEventListener('click', () => { back.hidden = false; f.head.replaceChildren(raw('span', null, b.name)); const box = el('div', 'lb-side'); f.content.replaceChildren(raw('p', 'muted fine', `${K.when(b.started)} · ${b.by}`), box); follow(b.id, box); }); return e;
            })) : el('p', 'muted', 'Noch kein Skript lief auf mehreren Geräten zugleich. Markiere dafür Geräte in der Geräteliste und wähle „Ausführen“, „Skript ausführen“.'));
        }
        list();
    }

    // ---------- Das Fenster ----------
    /** one = { id, name } für ein Gerät, sonst many = [{ id, name, net }]. */
    async function open(one, many, done) {
        const devices = many?.filter(d => !d.net) ?? [], nets = many?.filter(d => d.net) ?? [], ids = devices.map(d => d.id);
        const data = one ? await K.get('Device', { agent: one.id }) : await K.post('Selection', ids, true);
        if (!data) return;
        if (data.ok === false) { bastionToast(data.message, 'error', 8000); return; }
        const f = K.dialog('Skript ausführen', 'lb-m lb-wide'), title = text => { f.head.replaceChildren(raw('span', null, text)); };
        f.d.dataset.noDraft = f.d.dataset.noDirty = ''; f.head.after(one ? raw('small', 'muted', one.name || data.hostname) : el('small', 'muted', devicesText(many.length)));
        const back = button('Zurück', 'secondary', () => step.back?.()), save = K.withIcon(Icons.lib, 'In der Bibliothek speichern …', 'secondary', () => { const w = mine.problem(); f.say(w); if (!w) keep(mine.read(), mine.title()); }), before = one ? null : button('Frühere Läufe', 'secondary', batches); f.left(back, save, before);
        const mine = data.own ? own(one ? [data.platform] : data.devices.map(d => d.platform)) : null, step = {}, head = data.own && K.segment([['lib', 'Aus der Bibliothek'], ['own', 'Selbst eingeben']], 'lib', v => choose(v), 'Woher das Skript kommt');
        let picked = null, from = data.own && !data.scripts.length ? 'own' : 'lib';
        const missing = many && devices.length > data.devices.length ? devices.length - data.devices.length : 0;

        // Eingetippter Text soll nicht mit einem falschen Klick weg sein.
        const leave = async () => { if (await bastionConfirm('Dein eingegebenes Skript ist noch nicht gelaufen und nirgends gespeichert.', { title: 'Fenster schließen?', ok: 'Verwerfen', danger: true })) { mine.ran(); f.d.close(); } };
        f.d.addEventListener('click', e => { const b = e.target.closest?.('button'); if (b && (b === f.cancel || b.matches('.modal-head > .icon-button')) && mine?.dirty()) { e.stopImmediatePropagation(); e.preventDefault(); leave(); } }, true);
        f.d.addEventListener('cancel', e => { if (e.target === f.d && mine?.dirty()) { e.preventDefault(); leave(); } });

        function frame({ text, no, ok, disabled, run, back: to }) {
            title(bastionSay(text)); f.cancel.textContent = bastionSay(no); f.ok.hidden = !ok; if (ok) f.ok.textContent = bastionSay(ok); f.ok.disabled = !!disabled; f.ok.onclick = run; step.back = to; back.hidden = !to; back.disabled = false; f.say('');
            save.hidden = true; if (before) before.hidden = true;
        }
        const offline = () => { if (one && !data.online) f.say('Das Gerät ist gerade nicht verbunden.'); };

        // ---- Auswählen oder eingeben ----
        function choose(where = from) {
            from = where; if (head) head.set(from);
            if (before) before.hidden = false;
            if (from === 'own') {
                const result = el('div', 'lb-box'); result.hidden = true;
                frame({ text: 'Skript ausführen', no: 'Abbrechen', ok: one ? 'Ausführen' : 'Weiter', disabled: one && !data.online, run: () => { const w = mine.problem(); f.say(w); if (w) return; if (one) go(result, 'Own', { agents: [one.id], ...mine.read() }, true); else check('Own', mine.read(), () => choose('own')); } });
                save.hidden = !window.bastionMay('library.edit'); if (before) before.hidden = false;
                f.content.replaceChildren(head, mine.box, result); mine.focus(); offline(); return;
            }
            frame({ text: 'Skript ausführen', no: 'Abbrechen', ok: data.scripts.length ? 'Weiter' : null, disabled: !picked, run: () => fill(picked) }); if (before) before.hidden = false;
            const right = !data.own && el('p', 'muted fine', 'Ein eigenes Skript kann hier eingeben, wer auch die Shell am Gerät benutzen darf.');
            if (!data.scripts.length) { f.content.replaceChildren(...[head, el('p', 'muted', one ? 'Für dieses Betriebssystem gibt es noch kein freigegebenes Skript mit Einsatz „Job“.' : 'Für diese Geräte gibt es noch kein freigegebenes Skript mit Einsatz „Job“.'), Object.assign(el('a', null, 'Zur Bibliothek'), { href: K.Page }), right].filter(Boolean)); return; }
            const q = input('', { type: 'search', placeholder: 'Skript suchen …', label: 'Skript suchen' }), list = el('div', 'lb-picks'), none = el('p', 'muted', 'Kein Skript passt zur Suche.');
            const cards = data.scripts.map(s => {
                const b = el('button', 'lb-pick', el('span', null, raw('strong', null, s.name), s.description && raw('small', 'muted', s.description)), el('span', 'ac-tags', badge('outline', s.language), s.asking.inputs.length > 0 && badge('info', K.inputsText(s.asking.inputs.length)), many && s.fits < devices.length && badge('warn', `Passt auf ${s.fits} von ${devices.length}`)));
                b.type = 'button'; b.disabled = !!s.problem; if (s.problem) b.dataset.tip = s.problem;
                const on = () => { picked = s; f.ok.disabled = false; for (const c of cards) c.b.classList.toggle('on', c.s === s); };
                b.addEventListener('click', on); b.addEventListener('dblclick', () => fill(s)); b.classList.toggle('on', picked === s);
                return { b, s };
            });
            const draw = () => { let n = 0; for (const c of cards) { c.b.hidden = !finds(`${c.s.name}\n${c.s.description}\n${c.s.category}\n${c.s.language}`, q.value); if (!c.b.hidden) n++; } none.hidden = n > 0; };
            q.addEventListener('input', draw); list.append(...cards.map(c => c.b), none); draw();
            f.content.replaceChildren(...[head, el('label', 'dev-search', icon(Icons.search), q), list, el('p', 'muted fine', one ? 'Hier stehen freigegebene Skripte mit Einsatz „Job“, die zum Betriebssystem passen.' : 'Hier stehen freigegebene Skripte mit Einsatz „Job“, die auf mindestens eines der Geräte passen.'), right].filter(Boolean));
            q.focus();
        }
        // ---- Werte für ein Skript der Bibliothek ----
        function fill(s) {
            const m = K.mask(s.asking), result = el('div', 'lb-box'), show = () => {
                frame({ text: s.name, no: one ? 'Schließen' : 'Abbrechen', ok: one ? 'Ausführen' : 'Weiter', disabled: one && !data.online, back: () => choose('lib'), run: () => {
                    const w = m.problem(); f.say(w); if (w) return;
                    if (one) go(result, 'Run', { agent: one.id, script: s.id, values: JSON.stringify(m.read()), wait: 0 }); else check('Many', { script: s.id, values: m.read() }, show);
                } });
                title(s.name); offline();
                f.content.replaceChildren(...[s.description && raw('p', 'muted', s.description), m.count > 0 && m.box, many && m.count > 0 && el('p', 'muted fine', 'Die Werte gelten für alle Geräte. Was leer bleibt, kommt je Gerät aus dem eigenen Feld oder der Vorgabe.'),
                    el('p', 'muted fine', s.user ? `Läuft als angemeldeter Benutzer, höchstens ${s.seconds} Sekunden.` : `Läuft mit vollen Rechten, höchstens ${s.seconds} Sekunden.`), result].filter(Boolean));
            };
            result.hidden = true; show();
        }
        // ---- Ein Gerät ----
        async function go(box, handler, values, json) {
            f.ok.disabled = back.disabled = true; if (json) mine.ran(); setTimeout(() => box.scrollIntoView({ block: 'nearest', behavior: 'smooth' }), 50);
            const end = await K.follow(box, () => K.post(handler, values, json)); box.scrollIntoView({ block: 'start', behavior: 'smooth' });
            f.ok.disabled = back.disabled = false; f.ok.textContent = bastionSay('Noch einmal ausführen'); f.cancel.textContent = bastionSay('Schließen'); if (end) done?.(); document.dispatchEvent(new CustomEvent('bastion:script', { detail: one.id }));
        }
        // ---- Mehrere Geräte: erst zeigen, wo es läuft ----
        const group = (text, list, open) => { const d = el('details', 'lb-hits', el('summary', null, el('strong', null, text)), el('ul', 'lb-hit-list', ...list.map(x => el('li', null, raw('span', null, x.customer ? `${x.hostname} · ${x.customer}` : x.hostname), x.problem && el('small', 'muted block', x.problem))))); d.open = open; return d; };
        async function check(handler, values, to) {
            const r = await f.busy(() => K.post(handler, { ...values, agents: ids, check: true }, true)); if (!r.ok) { f.say(r.message); return; }
            const skipped = [...r.skipped, ...nets.map(n => ({ hostname: n.name, customer: '', problem: 'Netzwerkgerät ohne Agent' }))];
            frame({ text: 'Auf diesen Geräten ausführen?', no: 'Abbrechen', ok: r.count === 1 ? 'Auf 1 Gerät ausführen' : `Auf ${r.count} Geräten ausführen`, disabled: !r.count, back: to, run: () => start(handler, values, to) });
            const text = handler === 'Own' ? mine.title() : picked.name;
            f.content.replaceChildren(...[el('p', null, 'Skript: ', raw('strong', null, text)), r.count ? group(r.count === 1 ? 'Läuft auf 1 Gerät' : `Läuft auf ${r.count} Geräten`, r.devices, r.count <= 12) : el('p', 'notice warn-box', 'Auf keinem der Geräte kann das Skript gerade laufen.'),
                skipped.length > 0 && group(`Übersprungen: ${skipped.length}`, skipped, true), missing > 0 && el('p', 'muted fine', 'Geräte, die du nicht sehen darfst, fehlen hier.')].filter(Boolean));
        }
        async function start(handler, values, to) {
            const r = await f.busy(() => K.post(handler, { ...values, agents: ids }, true)); if (!r.ok) { f.say(r.message); return; }
            if (handler === 'Own') mine.ran();
            const box = el('div', 'lb-side'), note = el('p', 'muted fine', 'Du kannst das Fenster schließen, die Skripte laufen weiter. Die Ergebnisse stehen danach unter „Frühere Läufe“ und am Gerät im Reiter „Jobs“.');
            frame({ text: handler === 'Own' ? 'Skript ausführen' : picked.name, no: 'Schließen', back: to }); title(handler === 'Own' ? mine.title() : picked.name);
            f.content.replaceChildren(box, note);
            if (await follow(r.batch, box, nets)) note.hidden = true;
            done?.();
        }
        choose();
    }
    const run = (device, name, done) => open({ id: device, name }, null, done);
    function runMany(list, done) {
        const devices = list.filter(d => !d.net);
        if (!devices.length) { window.bastionAlert('Keines der markierten Geräte hat einen Agent.', { title: 'Skript ausführen' }); return; }
        if (devices.length > 1) return open(null, list, done);
        if (list.length > 1) bastionToast('Netzwerkgeräte haben keinen Agent und werden übersprungen.');
        return run(devices[0].id, devices[0].name, done);
    }
    document.addEventListener('click', e => {
        const b = e.target.closest('[data-script-run]'); if (b) { b.closest('details')?.removeAttribute('open'); run(b.dataset.scriptRun, b.dataset.name); }
        if (e.target.closest('[data-script-batches]')) batches();
    });
    Object.assign(K, { run, runMany, batches, keep });
})();
