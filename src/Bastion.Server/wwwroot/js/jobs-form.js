// Formular für einen Job (ab 0.100.0), auf der Seite „Jobs“ und als Fenster am Gerät.
//   const f = bastionJobForm(job, auswahl, { device, change })   job = Angaben wie JobInput in C#, null = neu. auswahl = Antwort von „Choices“
//   f.box = Element, f.read() = Angaben zum Speichern, f.valid() zeigt die erste falsche Eingabe, await f.sure() fragt bei Eingriffen nach, f.say(text) zeigt einen Fehler
// device = { id, name }: Der Job läuft nur dort, Zuweisungen und Vorschau fehlen dann.
(() => {
    'use strict';
    const { el, icon, button, iconButton, field, input, select, check, finds } = window.bastionDom, J = window.bastionJobs, { Icons, raw, link } = J;
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], LongDays = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'], EveryDay = 127;
    const Months = ['Januar', 'Februar', 'März', 'April', 'Mai', 'Juni', 'Juli', 'August', 'September', 'Oktober', 'November', 'Dezember'];
    const today = (plus = 0) => new Date(Date.now() + plus * 864e5 - new Date().getTimezoneOffset() * 6e4).toISOString().slice(0, 10);
    let count = 0;

    // ---------- Bausteine ----------
    const group = (title, ...kids) => el('fieldset', 'pm-group', el('legend', null, title), ...kids);
    const block = (title, ...kids) => el('div', 'field', el('span', null, title), ...kids);
    const hint = text => el('small', 'muted', text);
    /** Untereinander, mit Erklärung. off = { schlüssel: true } sperrt einzelne. */
    const radios = (entries, value) => {
        const box = el('div', 'pm-choices'), name = `jobs-${++count}`;
        for (const [key, label, text] of entries) { const r = el('input'); Object.assign(r, { type: 'radio', name, value: key, checked: key === value }); box.append(el('label', 'pm-choice', r, el('span', null, el('strong', null, label), text && hint(text)))); }
        return { box, get value() { return box.querySelector('input:checked')?.value; } };
    };
    /** Knöpfe nebeneinander, einer ist gedrückt. */
    const segment = (entries, value, label) => {
        const box = el('div', 'fw-dir');
        box.setAttribute('role', 'group'); box.setAttribute('aria-label', label);
        const set = v => { value = v; for (const b of box.children) b.setAttribute('aria-pressed', b.dataset.value === v); };
        box.append(...entries.map(([v, text]) => { const b = el('button', null, text); b.type = 'button'; b.dataset.value = v; b.addEventListener('click', () => { set(v); box.dispatchEvent(new Event('change', { bubbles: true })); }); return b; }));
        set(value);
        return { box, get value() { return value; } };
    };
    /** Dauer mit „Benutzerdefiniert …“, unit wie in duration.js. */
    const duration = (unit, entries, value, min, max) => {
        const s = select(entries.map(([v, t]) => [String(v), t])), box = el('span', 'jb-duration', s);
        Object.assign(s.dataset, { duration: unit, min, max, value });
        window.bastionDuration.enhance(s);
        return { box, get value() { return Number(s.value); } };
    };
    /** Einträge als Plättchen, jeder lässt sich herausnehmen. */
    const chips = (items, text, change) => {
        const box = el('div', 'jb-chips');
        const draw = () => box.replaceChildren(...items.map(i => { const x = iconButton(Icons.close, 'Entfernen', () => { items.splice(items.indexOf(i), 1); draw(); change(); }), [name, more] = text(i); return el('span', 'chip', raw('span', null, name), more && el('small', 'muted', more), x); }));
        draw();
        return { box, draw };
    };
    /** Suchfeld mit Vorschlägen vom Server darunter. own = auch das nehmen, was dasteht. */
    function finder(placeholder, load, pick, own) {
        const q = input('', { type: 'search', placeholder, label: placeholder }), list = el('div', 'jb-hits'), box = el('div', 'jb-find', q, list);
        q.dataset.noDraft = q.dataset.noDirty = ''; list.hidden = true;
        let asked = 0, timer = null;
        const close = () => { list.hidden = true; }, take = row => { pick(row); q.value = ''; close(); };
        async function show() {
            const mine = ++asked, r = await load(q.value.trim());
            if (mine !== asked || !r || document.activeElement !== q) return;
            const text = q.value.trim(), rows = r.rows.map(h => { const b = el('button', null, el('span', null, raw('strong', null, h.label), h.under && h.under !== h.label && raw('small', 'muted', h.under)), el('small', 'muted', h.devices === 1 ? 'auf 1 Gerät' : `auf ${h.devices} Geräten`)); b.type = 'button'; b.addEventListener('click', () => take(h)); return b; });
            if (own && text && !r.rows.some(h => h.key.toLowerCase() === text.toLowerCase())) { const b = el('button', null, el('span', null, el('strong', null, `„${text}“ verwenden`), el('small', 'muted', own))); b.type = 'button'; b.addEventListener('click', () => take({ key: text, label: text, under: '', devices: 0 })); rows.push(b); }
            list.replaceChildren(...rows.length ? rows : [el('p', 'muted', 'Nichts gefunden.')]); list.hidden = false;
        }
        q.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(show, 250); });
        q.addEventListener('focus', show);
        q.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); list.querySelector('button')?.click(); } else if (e.key === 'Escape' && !list.hidden) { e.preventDefault(); e.stopPropagation(); close(); } });
        box.addEventListener('focusout', e => { if (!box.contains(e.relatedTarget)) close(); });
        for (const n of ['input', 'change']) box.addEventListener(n, e => e.stopPropagation());
        return box;
    }

    /** Fenster „Geräte wählen“. */
    function pickDevices(devices, chosen, done) {
        const f = bastionDialog('Geräte wählen', 'pm-dialog'), picked = new Set(chosen), search = input('', { type: 'search', placeholder: 'Gerät, Kunde oder Standort suchen …' }), list = el('div', 'jb-pick-list'), Most = 200, more = el('p', 'muted fine');
        const free = devices.filter(d => d.manage || picked.has(d.id));
        function draw() {
            const hits = free.filter(d => finds(`${d.name}\n${d.customer}\n${d.site}\n${d.type}`, search.value));
            list.replaceChildren(...hits.slice(0, Most).map(d => { const c = check('', picked.has(d.id), on => { if (on) picked.add(d.id); else picked.delete(d.id); label(); }); c.querySelector('span').replaceChildren(raw('span', null, d.name), raw('small', 'muted', ` ${[d.customer, d.site].filter(Boolean).join(' · ')}`)); return c; }));
            more.hidden = hits.length <= Most; more.textContent = `${hits.length - Most} weitere, bitte genauer suchen.`;
            if (!hits.length) list.append(el('p', 'muted', free.length ? 'Nichts passt zur Suche.' : 'Hier ist kein Gerät, für das du Jobs verwalten darfst.'));
        }
        const label = () => { f.ok.textContent = picked.size === 1 ? '1 Gerät übernehmen' : `${picked.size} Geräte übernehmen`; };
        search.addEventListener('input', draw);
        f.content.append(search, list, more); draw(); label();
        f.d.dataset.noDirty = '';
        f.ok.addEventListener('click', () => { f.d.close(); done([...picked]); });
        search.focus();
    }

    // ---------- Was der Job tut ----------
    const Minutes = [[0, 'Sofort'], [1, '1 Minute'], [5, '5 Minuten'], [10, '10 Minuten'], [15, '15 Minuten'], [30, '30 Minuten'], [60, '1 Stunde']];
    const Kinds = {
        cmd(o, c) {
            const seconds = duration('seconds', [[60, '1 Minute'], [300, '5 Minuten'], [900, '15 Minuten'], [1800, '30 Minuten'], [3600, '1 Stunde']], o.seconds ?? 300, 10, 3600), script = input(o.script, { lines: 4, mono: true, label: 'Befehl', placeholder: 'ipconfig /flushdns' });
            const templates = select([['', 'Vorlage wählen …'], ...c.templates.map((t, i) => [String(i), t.label])], '');
            script.required = true; script.spellcheck = false; script.classList.add('jb-code'); templates.dataset.noDraft = templates.dataset.noDirty = '';
            templates.addEventListener('change', async e => {
                e.stopPropagation();
                const t = c.templates[templates.value];
                if (!t) return;
                if (script.value.trim() && script.value !== t.script && !await bastionConfirm('Der Befehl, der jetzt dasteht, wird ersetzt.', { title: 'Vorlage übernehmen?', ok: 'Übernehmen' })) { templates.value = ''; window.bastionCombo?.(templates)?.sync?.(); return; }
                script.value = t.script; seconds.box.querySelector('select').bastionSet(t.seconds); script.dispatchEvent(new Event('input', { bubbles: true }));
            });
            return {
                box: group('CMD-Befehl', field('Vorlage (optional)', templates, 'Füllt den Befehl aus, ändern kannst du ihn danach.'), block('Befehl', script, hint('Mehrere Zeilen laufen nacheinander. Nur unter Windows, ausgeführt als SYSTEM. Kennwörter gehören hier nicht hinein, der Befehl steht lesbar im Job.')), field('Höchstdauer', seconds.box, 'Danach bricht Bastion den Befehl ab.')),
                read: () => ({ script: script.value, seconds: seconds.value }),
            };
        },
        script(o, c, change) {
            const part = window.bastionScripts.chooser('job', { script: o.scriptId, values: o.values ?? {} }, change);
            return { box: group('Skript aus der Bibliothek', part.box), missing: () => part.problem() ?? '', read: () => { const { script, values } = part.read(); return { scriptId: script, values }; } };
        },
        power(o) {
            const op = segment([['restart', 'Neu starten'], ['shutdown', 'Herunterfahren']], o.op ?? 'restart', 'Was tun');
            const users = radios([['ask', 'Fragen', 'Dasselbe Fenster wie bei den Windows-Updates, mit Verschieben. Danach geht es ohne weitere Frage los.'], ['warn', 'Nur vorwarnen', 'Der Benutzer sieht eine Meldung, verschieben kann er nicht.'], ['skip', 'Überspringen, solange jemand angemeldet ist', 'Der Job läuft dann erst beim nächsten Termin.']], o.users ?? 'ask');
            const warn = duration('minutes', Minutes, o.warn ?? 5, 0, 1440), asks = select([['0', 'Nein'], ['1', '1 Mal'], ['2', '2 Mal'], ['3', '3 Mal']], String(o.asks ?? 3)), every = duration('minutes', [[15, '15 Minuten'], [30, '30 Minuten'], [60, '1 Stunde'], [120, '2 Stunden'], [240, '4 Stunden']], o.askEvery ?? 60, 5, 1440);
            const when = select([['always', 'Immer'], ['needed', 'Ein Neustart nötig ist'], ['uptime', 'Das Gerät lange nicht neu gestartet hat']], o.when ?? 'always'), days = input(o.days ?? 7, { type: 'number' }), force = check('Programme zwangsweise schließen', o.force, null, 'Nicht gespeicherte Arbeit geht dabei verloren. Ohne den Haken kann ein offenes Programm den Neustart verhindern.');
            Object.assign(days, { min: 1, max: 365, required: true });
            const warnField = field('Vorwarnzeit', warn.box), asksField = field('Verschieben erlauben', asks), everyField = field('Jedes Mal verschieben um', every.box), daysField = field('Seit mindestens so vielen Tagen', days);
            return {
                box: group('Neustarten oder herunterfahren', op.box, block('Angemeldete Benutzer', users.box), el('div', 'form-row', warnField, asksField), everyField, el('div', 'form-row', field('Nur ausführen, wenn', when), daysField), force),
                sync() { warnField.hidden = users.value === 'skip'; asksField.hidden = users.value !== 'ask'; everyField.hidden = users.value !== 'ask' || asks.value === '0'; daysField.hidden = when.value !== 'uptime'; },
                read: () => ({ op: op.value, users: users.value, warn: warn.value, asks: Number(asks.value), askEvery: every.value, when: when.value, days: when.value === 'uptime' ? Number(days.value) : null, force: force.input.checked }),
            };
        },
        service(o, c, change) {
            const op = segment([['restart', 'Neu starten'], ['start', 'Starten'], ['stop', 'Beenden']], o.op ?? 'restart', 'Was tun'), list = [...o.services ?? []], shown = chips(list, s => [s.label && s.label !== s.name ? `${s.label} (${s.name})` : s.name], change);
            const only = check('Dienste überspringen, die gerade nicht laufen', o.onlyRunning ?? true, null, 'Sonst startet der Job auch einen Dienst, den jemand absichtlich beendet hat.');
            const search = finder('Dienst suchen oder Namen eintippen …', q => J.get('Find', { what: 'services', q }, 'find'), r => { if (!list.some(s => s.name.toLowerCase() === r.key.toLowerCase())) list.push({ name: r.key, label: r.label }); shown.draw(); change(); }, 'Der kurze Name des Dienstes, zum Beispiel Spooler');
            return {
                box: group('Dienste steuern', op.box, block('Dienste', shown.box, search, hint('Vorschläge kommen aus dem Inventar. Fehlt ein Dienst auf einem Gerät, steht das beim Lauf als Warnung.')), only),
                sync() { only.hidden = op.value !== 'restart'; }, missing: () => list.length ? '' : 'Bitte mindestens einen Dienst wählen.',
                read: () => ({ op: op.value, services: list.map(s => ({ ...s })), onlyRunning: op.value === 'restart' ? only.input.checked : null }),
            };
        },
        uninstall(o, c, change) {
            const list = [...o.programs ?? []], shown = chips(list, p => [p.name, p.id !== p.name && p.id], change), source = select(c.sources.map(s => [s.key, s.label]), o.source ?? 'windows'), which = select([['all', 'Alle Versionen'], ['below', 'Nur ältere als …']], o.below ? 'below' : 'all'), below = input(o.below, { max: 64, placeholder: 'z. B. 12.4' }), belowField = field('Ältere als Version', below);
            below.required = true;
            source.addEventListener('change', () => { list.length = 0; shown.draw(); });
            const search = finder('Programm oder Hersteller suchen …', q => J.get('Find', { what: 'programs', source: source.value, q }, 'find'), r => { if (!list.some(p => p.id.toLowerCase() === r.key.toLowerCase())) list.push({ id: r.key, name: r.label }); shown.draw(); change(); });
            return {
                box: group('Software deinstallieren', el('div', 'form-row', field('Quelle', source), field('Versionen', which)), belowField, block('Programme', shown.box, search), el('p', 'muted fine', 'Bastion deinstalliert immer ohne Fenster auf dem Gerät. Ist dafür kein Weg bekannt, bricht der Job ab und sagt es.')),
                sync() { belowField.hidden = which.value !== 'below'; }, missing: () => list.length ? '' : 'Bitte mindestens ein Programm wählen.',
                read: () => ({ source: source.value, programs: list.map(p => ({ ...p })), below: which.value === 'below' ? below.value : null }),
            };
        },
        wol(o, c, change, device) {
            const where = segment([['own', device ? 'Dieses Gerät' : 'Geräte aus dem Job'], ['mac', 'Andere MAC-Adressen']], o.macs?.length ? 'mac' : 'own', 'Wen wecken'), macs = input((o.macs ?? []).join('\n'), { lines: 3, mono: true, label: 'MAC-Adressen', placeholder: '00:11:22:AA:BB:CC' }), macField = block('MAC-Adressen', macs, hint('Eine je Zeile. Das Weckpaket sendet das Gerät, auf dem der Job läuft, in sein eigenes Netz.'));
            const about = el('p', 'muted fine', 'Bastion kennt die MAC-Adressen aus dem Inventar. Das Weckpaket sendet ein Gerät am selben Standort, das gerade online ist. Geräte, die schon laufen, überspringt der Job.'), verify = check('Prüfen, ob das Gerät wach wird', o.verify ?? true, null, 'Meldet es sich nicht innerhalb von 10 Minuten, gilt der Lauf als fehlgeschlagen.');
            macs.required = true;
            const lines = () => macs.value.split(/[\n,;]+/).map(m => m.trim()).filter(Boolean);
            return {
                box: group('Wake-on-LAN', where.box, about, verify, macField), sync() { about.hidden = verify.hidden = where.value !== 'own'; macField.hidden = where.value === 'own'; },
                missing: () => where.value === 'mac' && lines().find(m => m.replace(/[^0-9a-f]/gi, '').length !== 12) ? `„${lines().find(m => m.replace(/[^0-9a-f]/gi, '').length !== 12)}“ ist keine MAC-Adresse.` : '',
                read: () => ({ macs: where.value === 'mac' ? lines() : null, verify: verify.input.checked }),
            };
        },
        notice(o) {
            const Max = 1000, title = input(o.title, { max: 100 }), text = input(o.text, { lines: 4, max: Max, label: 'Nachricht' }), left = hint(''), reply = check('Antworten erlauben', o.reply ?? true, null, 'Die Antwort erscheint als Chat mit diesem Benutzer.');
            const hours = duration('hours', [[1, '1 Stunde'], [4, '4 Stunden'], [8, '8 Stunden'], [24, '24 Stunden'], [48, '48 Stunden'], [72, '72 Stunden'], [168, '7 Tage']], o.hours ?? 4, 1, 168), close = duration('seconds', [[0, 'Nie (bis OK geklickt wird)'], [60, '1 Minute'], [300, '5 Minuten'], [3600, '1 Stunde']], o.close ?? 0, 0, 86400);
            text.required = true;
            return {
                box: group('Nachricht an Benutzer', field('Titel (optional)', title), block('Nachricht', text, left), el('div', 'form-row', field('Gültig für', hours.box, 'Wer bis dahin offline war, bekommt sie nicht mehr.'), field('Automatisch schließen nach', close.box)), reply),
                sync() { left.textContent = `${text.value.length} von ${Max.toLocaleString(bastionLang.numbers)} Zeichen`; }, read: () => ({ title: title.value, text: text.value, hours: hours.value, close: close.value, reply: reply.input.checked }),
            };
        },
        maintenance(o) {
            const title = input(o.title, { max: 100, placeholder: 'z. B. Monatsabschluss' }), minutes = duration('minutes', [[30, '30 Minuten'], [60, '1 Stunde'], [120, '2 Stunden'], [240, '4 Stunden'], [480, '8 Stunden'], [1440, '1 Tag']], o.minutes ?? 240, 5, 44640), quiet = check('Nur Alarme unterdrücken', o.quiet ?? true, null, 'Die Checks messen weiter. Ohne den Haken pausieren sie bis zum Ende der Wartung.');
            title.required = true;
            return { box: group('Wartungsmodus setzen', field('Name der Wartung', title, 'So steht sie unter „Wartungen“, mit der Herkunft „Job“.'), field('Dauer', minutes.box, 'Höchstens 31 Tage.'), quiet), read: () => ({ title: title.value, minutes: minutes.value, quiet: quiet.input.checked }) };
        },
        scan(o) {
            const files = check('Auch Programme ohne Installation und alte Setup-Dateien suchen', o.files, null, 'Dauert auf Geräten mit vielen Dateien deutlich länger.');
            return { box: group('Schwachstellen-Scan', el('p', 'muted fine', 'Sucht auf den Geräten nach bekannten Schwachstellen, wie „Jetzt scannen“ unter „Sicherheit“. Neue Funde stehen dort und am Gerät.'), files), read: () => ({ files: files.input.checked }) };
        },
    };

    Object.assign(Kinds, {
        install(o, c, change) {
            const pick = window.bastionPackagePick(c.packageSources, (o.programs ?? []).map(p => ({ ...p })), { many: true, source: o.source, change }), upgrade = check('Vorhandenes aktualisieren', o.upgrade, null, 'Ist ein Programm schon da, bringt der Job es auf die neueste Version. Ohne den Haken bleibt es, wie es ist.');
            const who = select([['system', 'SYSTEM'], ['user', 'Angemeldeter Benutzer']], o.runAs ?? 'system'), whoField = field('Installieren als', who, 'Manche Programme gibt es nur für einzelne Benutzer. Dann muss jemand angemeldet sein.');
            return {
                box: group('Software installieren', pick.box, upgrade, whoField), missing: pick.problem, sync() { whoField.hidden = !pick.source()?.asUser; },
                read: () => { const s = pick.source(); return { source: s?.key ?? o.source ?? 'winget', programs: pick.items(), upgrade: upgrade.input.checked, runAs: s?.asUser ? who.value : 'system' }; },
            };
        },
        block(o, c, change) {
            const b = c.blocks.find(x => x.key === o.block), part = window.bastionScripts.mask(b.ask, { sources: [], values: o.values ?? {}, change });
            return {
                box: group(b.label, el('p', 'muted fine', b.text), part.box, b.disturbs && el('div', 'notice warn-box', 'Diese Aktion greift spürbar ins Gerät ein. Probier sie erst an einem einzelnen Gerät aus.')),
                missing: () => part.problem() ?? '', read: () => ({ block: b.key, values: part.read() }),
            };
        },
    });
    /** Kurz gesagt, was jede Art tut, für die Kacheln „Was soll passieren?“. */
    const About = {
        script: ['Programme und Befehle', 'Ein eigenes oder übernommenes Skript, mit Eingaben.'], cmd: ['Programme und Befehle', 'Ein paar Zeilen für die Eingabeaufforderung von Windows.'], install: ['Programme und Befehle', 'Aus jeder eingerichteten Paketquelle oder als eigenes Paket.'], uninstall: ['Programme und Befehle', 'Ohne Fenster auf dem Gerät.'],
        power: ['Gerät', 'Mit Vorwarnung oder Rückfrage beim Benutzer.'], service: ['Gerät', 'Dienste starten, beenden oder neu starten.'], wol: ['Gerät', 'Weckt Geräte über das Netzwerk.'], notice: ['Gerät', 'Zeigt eine Nachricht, auf Wunsch mit Antwort.'], maintenance: ['Gerät', 'Hält Alarme oder Checks für eine Weile an.'], scan: ['Gerät', 'Sucht nach bekannten Schwachstellen.'],
    };
    const tilesOf = c => [
        ...c.kinds.filter(k => k.key !== 'block').map(k => ({ key: k.key, label: k.label, text: About[k.key]?.[1] ?? '', group: About[k.key]?.[0] ?? 'Gerät', icon: J.KindIcons[k.key], disturbs: k.key === 'power' || k.key === 'uninstall', allowed: k.allowed, needs: k.needs })),
        ...c.blocks.map(b => ({ ...b, key: `block:${b.key}` })),
    ];

    // ---------- Zeitplan ----------
    function plan(p, c, device, touched) {
        const kind = radios([['timed', 'Feste Uhrzeiten', 'Eine oder mehrere Uhrzeiten, täglich bis jährlich.'], ['every', 'In festem Abstand', 'Jede Stunde, alle paar Stunden oder ein eigener Abstand.'], ['once', 'Einmalig', 'Zu einem einzigen Termin.'], ...device ? [] : [['device', 'Einmal je Gerät', 'Auch auf Geräten, die später dazukommen.']], ['none', 'Kein Zeitplan', 'Nur von Hand oder beim Systemstart.']], p.schedule);
        const times = [], clocks = el('div', 'pm-times'), tell = () => clocks.dispatchEvent(new Event('change', { bubbles: true }));
        function clock(value) {
            const t = input(value, { type: 'time', label: 'Uhrzeit' }), line = el('div', 'pm-time', t, iconButton(Icons.bin, 'Uhrzeit entfernen', () => { times.splice(times.indexOf(t), 1); line.remove(); tell(); }, 'danger'));
            t.required = true; times.push(t); clocks.append(line);
        }
        (p.times?.length ? p.times : ['03:00']).forEach(clock);
        const more = button('Weitere Uhrzeit', 'secondary small', () => { const [h, m] = (times.at(-1).value || '03:00').split(':').map(Number); clock(`${String((h + 2) % 24).padStart(2, '0')}:${String(m).padStart(2, '0')}`); tell(); }); more.prepend(icon(Icons.plus));
        const repeat = select([['daily', 'Täglich'], ['weekly', 'Wöchentlich'], ['monthly', 'Monatlich'], ['quarterly', 'Vierteljährlich'], ['yearly', 'Jährlich']], p.repeat || 'weekly'), within = ['monthly', 'quarterly', 'yearly'], single = within.includes(p.repeat) && p.schedule === 'timed';
        const month = select(Months.map((m, i) => [String(i + 1), m]), String(p.month || 1)), quarter = select([['1', 'Erster (Jan, Apr, Jul, Okt)'], ['2', 'Zweiter (Feb, Mai, Aug, Nov)'], ['3', 'Dritter (Mär, Jun, Sep, Dez)']], String(Math.min(3, p.month || 1))), monthField = field('Monat', month), quarterField = field('Monat im Quartal', quarter);
        const nth = segment([['day', 'Am Tag'], ['week', 'Am Wochentag']], p.week ? 'week' : 'day', 'Tag im Monat'), day = input(p.day || 1, { type: 'number' }), dayField = field('Tag im Monat', day, 'Gibt es den Tag nicht, zählt der letzte des Monats.'); Object.assign(day, { min: 1, max: 31, required: true });
        const week = select([['1', 'Erster'], ['2', 'Zweiter'], ['3', 'Dritter'], ['4', 'Vierter'], ['5', 'Letzter']], String(p.week || 1)), weekday = select(LongDays.map((d, i) => [String(1 << i), d]), single && p.week ? String(p.days) : '1'), weekRow = el('div', 'form-row', field('Welcher im Monat', week), field('Wochentag', weekday));
        const ticks = Days.map((d, i) => { const t = el('input'); Object.assign(t, { type: 'checkbox', checked: single ? i < 5 : ((p.days ?? EveryDay) & 1 << i) !== 0 }); t.setAttribute('aria-label', LongDays[i]); return t; }), weekdays = block('Wochentage', el('div', 'mt-days', ...ticks.map((t, i) => el('label', 'mt-day', t, el('span', null, Days[i])))));
        const timed = [block('Uhrzeiten (Ortszeit des Geräts)', clocks), el('div', 'pm-more', more), field('Wiederholen', repeat)];

        const gap = duration('minutes', [[60, 'Jede Stunde'], [120, 'Alle 2 Stunden'], [240, 'Alle 4 Stunden'], [360, 'Alle 6 Stunden'], [480, 'Alle 8 Stunden'], [720, 'Alle 12 Stunden']], p.every || 240, 15, 44640), fromBoot = check('Ab Systemstart', p.fromBoot, null, 'Der Abstand zählt ab dem Hochfahren des Geräts. Ohne den Haken gelten feste Zeiten über den Tag.');
        const spaced = [field('Ausführen', gap.box, 'Mindestens 15 Minuten.'), fromBoot];

        const [date0, time0] = (p.at ?? '').split('T'), date = input(date0 || today(1), { type: 'date' }), at = input((time0 || '03:00').slice(0, 5), { type: 'time' }), once = [el('div', 'form-row', field('Datum', date), field('Uhrzeit (Ortszeit des Geräts)', at))];
        date.required = at.required = true;

        const first = input((p.first ?? '').slice(0, 10), { type: 'date' }), from = input(p.from, { type: 'time' }), to = input(p.to, { type: 'time' }), each = [el('div', 'form-row', field('Frühestens ab (optional)', first), block('Nur zwischen (optional)', el('div', 'jb-window', from, el('span', 'muted', 'und'), to)))];
        from.setAttribute('aria-label', 'Von'); to.setAttribute('aria-label', 'Bis');

        const boot = check('Beim Systemstart durchführen', p.atBoot, null, 'Zusätzlich zum Zeitplan.'), delay = select([['', 'Standard'], ['own', 'Eigene Angabe']], p.bootDelay == null ? '' : 'own'), bootHint = boot.querySelector('small');
        const own = duration('seconds', [[0, 'Sofort'], [30, '30 Sekunden'], [60, '1 Minute'], [120, '2 Minuten'], [300, '5 Minuten'], [600, '10 Minuten'], [900, '15 Minuten']], p.bootDelay ?? c.defaults.bootDelay, 0, 86400), ownField = field('So lange nach dem Start', own.box), bootMore = el('div', 'pm-sub form-row', field('Verzögerung nach dem Start', delay), ownField);
        delay.options[0].text = `${bastionSay('Standard')} (${bastionSay(c.defaults.bootText)})`; delay.translate = false;
        const late = check('Verpassten Lauf nachholen', (p.catchUp ?? 0) > 0, null, 'War das Gerät aus, läuft der Job, sobald es wieder da ist.'), lateHint = late.querySelector('small'), catchUp = duration('minutes', [[240, '4 Stunden lang'], [1440, '1 Tag lang'], [4320, '3 Tage lang'], [10080, '7 Tage lang']], p.catchUp || c.defaults.catchUp, 5, 44640), lateMore = el('div', 'pm-sub', field('Höchstens nachholen', catchUp.box, 'Danach verfällt der Lauf.'));
        const next = el('div', 'notice info-box jb-next'), extras = el('div', 'pm-stack pm-extras', boot, bootMore, late, lateMore);
        next.hidden = true;
        const box = group('Zeitplan', kind.box, el('div', 'pm-stack', ...timed, ...spaced, ...once, ...each, monthField, quarterField, nth.box, dayField, weekRow, weekdays, next, extras));
        // Ein neuer Abstand gilt erst einmal jeden Tag.
        kind.box.addEventListener('change', () => { if (kind.value === 'every' && p.schedule !== 'every' && !box.dataset.spaced) { box.dataset.spaced = '1'; for (const t of ticks) t.checked = true; } });
        let power = null, lateTouched = p.known;
        late.input.addEventListener('change', () => { lateTouched = true; });
        return {
            box, next,
            sync(what) {
                const k = kind.value, r = repeat.value, inMonth = k === 'timed' && within.includes(r), restarts = what === 'power';
                for (const [list, on] of [[timed, 'timed'], [spaced, 'every'], [once, 'once'], [each, 'device']]) for (const x of list) x.hidden = k !== on;
                monthField.hidden = !(inMonth && r === 'yearly'); quarterField.hidden = !(inMonth && r === 'quarterly'); nth.box.hidden = !inMonth; dayField.hidden = !inMonth || nth.value !== 'day'; weekRow.hidden = !inMonth || nth.value !== 'week'; weekdays.hidden = !(k === 'every' || k === 'timed' && r === 'weekly');
                for (const b of clocks.querySelectorAll('.icon-button')) b.hidden = times.length < 2;
                more.disabled = times.length >= 24;
                if (power !== restarts) {
                    // Wer den Haken schon selbst gesetzt hat, behält ihn.
                    if (!lateTouched) late.input.checked = !restarts;
                    power = restarts;
                }
                if (restarts) boot.input.checked = false;
                boot.input.disabled = restarts; boot.hidden = k === 'device';
                bootHint.textContent = restarts ? 'Gibt es hier nicht: Das Gerät würde nach jedem Start wieder neu starten.' : k === 'none' ? 'Ohne diesen Haken läuft der Job nur von Hand.' : 'Zusätzlich zum Zeitplan.';
                bootMore.hidden = boot.hidden || !boot.input.checked; ownField.hidden = delay.value !== 'own';
                late.hidden = k === 'none' || k === 'device'; lateMore.hidden = late.hidden || !late.input.checked;
                lateHint.textContent = restarts ? 'War das Gerät aus, startet es sonst neu, sobald jemand es einschaltet. Deshalb hier ab Werk aus.' : k === 'every' ? 'War das Gerät aus, läuft der Job einmal, sobald es wieder da ist.' : 'War das Gerät aus, läuft der Job, sobald es wieder da ist.';
            },
            read() {
                const k = kind.value, r = repeat.value, inMonth = k === 'timed' && within.includes(r);
                return {
                    schedule: k, times: times.map(t => t.value), repeat: r, days: inMonth ? Number(weekday.value) : ticks.reduce((n, t, i) => n | (t.checked ? 1 << i : 0), 0), day: Number(day.value || 0), week: inMonth && nth.value === 'week' ? Number(week.value) : 0, month: r === 'yearly' ? Number(month.value) : r === 'quarterly' ? Number(quarter.value) : 1,
                    every: gap.value, fromBoot: k === 'every' && fromBoot.input.checked, at: k === 'once' && date.value && at.value ? `${date.value}T${at.value}:00` : null, first: k === 'device' && first.value ? `${first.value}T00:00:00` : null, from: k === 'device' ? from.value : null, to: k === 'device' ? to.value : null,
                    atBoot: boot.input.checked, bootDelay: boot.input.checked && delay.value === 'own' ? own.value : null, catchUp: late.hidden || !late.input.checked ? 0 : catchUp.value,
                };
            },
        };
    }

    /** „Trifft 14 Geräte, 2 davon Server.“ */
    const hitsText = r => { const n = r.devices.length, all = bastionSay(n === 1 ? 'Trifft 1 Gerät' : `Trifft ${n} Geräte`); return `${all}${r.servers ? `, ${bastionSay(r.servers === 1 ? '1 davon Server' : `${r.servers} davon Server`)}` : ''}.`; };

    // ---------- Das ganze Formular ----------
    window.bastionJobForm = (job, c, { device, change } = {}) => {
        const v = job ?? { enabled: true, name: '', description: '', kind: null, options: {}, assignments: [], devices: device ? [device.id] : [], plan: { schedule: device ? 'once' : 'timed', repeat: 'weekly', days: 64 }, alarm: c.defaults.alarm, warnAlarm: c.defaults.warnAlarm, retry: 0 };
        const on = J.swatch(v.enabled, () => true, 'Job aktiv'), name = input(v.name, { max: 100 }), about = input(v.description, { max: 1000 });
        name.required = true; name.translate = about.translate = false;
        // ---- Was passieren soll: „power“ oder „block:files“ ----
        const all = tilesOf(c), first = v.kind === 'block' ? `block:${v.options?.block}` : v.kind, kind = { key: first ?? '', get value() { return this.key.split(':')[0]; } };
        const parts = new Map(), slot = el('div', 'jb-slot'), error = J.errorLine(), what = el('div', 'jb-what');
        const part = () => {
            if (!parts.has(kind.key)) parts.set(kind.key, Kinds[kind.value](kind.key === first ? v.options ?? {} : { block: kind.key.split(':')[1] }, c, touched, device));
            return parts.get(kind.key);
        };
        function drawWhat(choose) {
            const t = all.find(x => x.key === kind.key);
            if (choose || !t) { what.replaceChildren(el('h3', null, 'Was soll passieren?'), window.bastionBlocks.tiles(all, kind.key, key => { kind.key = key; drawWhat(false); touched(); if (!name.value.trim()) name.focus({ preventScroll: true }); })); return; }
            what.replaceChildren(el('div', 'bs-what', el('span', 'bk-icon', icon(t.icon)), el('span', null, el('strong', null, t.label), el('small', 'muted', t.text)), J.action(Icons.pen, 'Ändern', 'secondary small', () => drawWhat(true))));
        }

        // ---- Wo er läuft ----
        const rules = [...v.assignments ?? []], devices = [...v.devices ?? []], rows = el('div', 'pm-assignments'), add = select([]), byId = new Map(c.devices.map(d => [d.id, d]));
        add.dataset.search = ''; add.setAttribute('aria-label', 'Zuweisung hinzufügen');
        function drawRules() {
            rows.replaceChildren(...rules.map(id => { const t = c.targets.find(x => x.id === id); return el('div', 'pm-assignment', t ? link(t.href, t.name) : el('span', 'muted', 'Gelöschte Zuweisung'), t && !t.active && el('span', 'badge warn', 'Regel inaktiv'), iconButton(Icons.close, 'Entfernen', () => { rules.splice(rules.indexOf(id), 1); drawRules(); touched(); })); }));
            add.replaceChildren(new Option(bastionSay(rules.length ? 'Weitere Zuweisung hinzufügen …' : 'Zuweisung hinzufügen …'), ''), ...c.targets.filter(t => !rules.includes(t.id)).map(t => new Option(t.active ? t.name : `${t.name} (${bastionSay('inaktiv')})`, t.id)));
            add.value = '';
        }
        add.addEventListener('change', e => { e.stopPropagation(); if (!add.value) return; rules.push(add.value); drawRules(); touched(); });
        const single = chips(devices, id => [byId.get(id)?.name ?? bastionSay('Gelöschtes Gerät'), byId.get(id)?.customer], touched), choose = J.action(Icons.pc, 'Geräte wählen', 'secondary small', () => pickDevices(c.devices, devices, list => { devices.splice(0, devices.length, ...list); single.draw(); touched(); }));
        const make = el('a', 'button secondary small', 'Neue Zuweisung anlegen'); make.href = '/assignments?new=1';
        const where = device ? null : el('div', 'pm-stack', c.all && block('Zuweisungen', rows, el('div', 'pm-add', add, make), hint('Der Job läuft auf allen Geräten, die passen. Passt eins zu mehreren Zuweisungen, läuft er dort trotzdem nur einmal.')), block(c.all ? 'Einzelne Geräte (optional)' : 'Geräte', single.box, el('div', 'jb-line', choose), !c.all && hint('Zuweisungen gelten für alle Kunden. Dafür brauchst du „Jobs verwalten“ ohne Beschränkung auf einzelne Kunden.')));

        // ---- Vorschau ----
        const hits = el('div', 'jb-prev-list'), total = el('span', 'badge info'), find = input('', { type: 'search', placeholder: 'In den Treffern suchen …', label: 'In den Treffern suchen' }), info = el('p', 'muted fine'), again = J.action('M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5', 'Neu berechnen', 'secondary small', () => preview(true)), prev = el('div', 'jb-prev', el('div', 'jb-prev-head', el('strong', null, 'Vorschau'), total, el('span', 'remote-spacer'), again), find, hits, info);
        find.dataset.noDraft = find.dataset.noDirty = '';
        let found = [], page = 1, asked = 0, timer = null;
        const Per = 5, back = iconButton('M15 6l-6 6 6 6', 'Vorherige Seite', () => { page--; drawHits(); }), forth = iconButton('M9 6l6 6-6 6', 'Nächste Seite', () => { page++; drawHits(); }), num = el('span', 'pager-num'), pager = el('div', 'pager', back, num, forth);
        prev.append(pager);
        function drawHits() {
            const list = found.filter(d => finds(`${d.name}\n${d.customer}\n${d.site}\n${d.type}`, find.value)), pages = Math.max(1, Math.ceil(list.length / Per));
            page = Math.min(Math.max(1, page), pages);
            hits.replaceChildren(...list.slice((page - 1) * Per, page * Per).map(d => el('div', null, el('i', 'pm-dot' + (d.online ? ' on' : '')), link(`/devices/${d.id}`, d.name), raw('span', 'muted', [d.customer, d.site].filter(Boolean).join(' · ')), raw('span', 'badge outline', d.type))));
            if (!list.length) hits.append(el('p', 'muted', found.length ? 'Nichts passt zur Suche.' : 'Zurzeit passt kein Gerät.'));
            pager.hidden = pages < 2; num.textContent = `${page} / ${pages}`; back.disabled = page <= 1; forth.disabled = page >= pages; find.hidden = found.length <= Per;
        }
        find.addEventListener('input', e => { e.stopPropagation(); page = 1; drawHits(); });
        async function preview() {
            const mine = ++asked, r = await J.send('Preview', read());
            if (mine !== asked) return;
            const n = time.next;
            if (!r.ok) { n.hidden = true; info.textContent = r.message; return; }
            found = r.devices; total.textContent = `${found.length} von ${r.total} Geräten`; if (r.servers) total.textContent = `${bastionSay(total.textContent)}, ${bastionSay(r.servers === 1 ? '1 davon Server' : `${r.servers} davon Server`)}`; total.translate = !r.servers; total.className = 'badge ' + (found.length ? 'info' : 'warn');
            info.hidden = !r.unfit; info.textContent = r.unfit ? `${r.unfit === 1 ? '1 weiteres Gerät passt zur Auswahl, dort geht diese Art nicht.' : `${r.unfit} weitere Geräte passen zur Auswahl, dort geht diese Art nicht.`} ${r.unfitText ?? ''}` : '';
            drawHits();
            const day = ms => J.when(ms, r.zone, { weekday: 'short' });
            n.hidden = !r.next.length && !(r.problem || r.text && time.read().fromBoot);
            n.classList.toggle('warn-box', !!r.problem); n.classList.toggle('info-box', !r.problem);
            n.textContent = r.problem ? r.problem : r.next.length ? `${bastionSay(r.next.length === 1 ? 'Nächster Lauf' : 'Nächste Läufe')}: ${r.next.map(day).join('; ')}${r.zones > 1 ? `. ${bastionSay('Jedes Gerät nimmt seine eigene Ortszeit.')}` : ''}` : `${bastionSay(r.text)}. ${bastionSay('Wann genau, hängt vom Start des Geräts ab.')}`;
        }

        // ---- Zeitplan und danach ----
        const time = plan({ ...v.plan, known: !!job, catchUp: job ? v.plan.catchUp : v.kind === 'power' ? 0 : c.defaults.catchUp }, c, device, touched);
        const alarm = select([['none', 'Nein'], ['warn', 'Als Warnung'], ['bad', 'Als kritisch']], v.alarm), warnAlarm = select([['none', 'Nein'], ['warn', 'Als Warnung'], ['bad', 'Als kritisch']], v.warnAlarm ?? 'warn'), retry = duration('minutes', [[0, 'Nein'], [15, 'Nach 15 Minuten'], [60, 'Nach 1 Stunde']], v.retry ?? 0, 0, 1440);
        const after = group('Nach dem Lauf', el('div', 'form-row', field('Alarm bei einem Fehler', alarm, 'Steht unter „Alarme“. Der nächste erfolgreiche Lauf schließt ihn.'), field('Alarm bei einer Warnung', warnAlarm, 'Skripte und Befehle enden mit Exit-Code 0 = OK, 1 = Fehler, 2 = Warnung.')), field('Bei einem Fehler noch einmal versuchen', retry.box));

        // ---- Wellen, Feiertage, Absichern ----
        const w = v.waves ?? { devices: [], first: 5, percent: 10, pause: 60, stop: 20 }, testers = [...w.devices ?? []], tester = chips(testers, id => [byId.get(id)?.name ?? bastionSay('Gelöschtes Gerät'), byId.get(id)?.customer], touched);
        const inWaves = check('In Wellen verteilen', !!v.inWaves, null, 'Erst wenige Geräte, dann ein Teil, dann der Rest. Geht zu viel schief, hält Bastion an.'), firstBy = segment([['count', 'Irgendwelche'], ['pick', 'Bestimmte Testgeräte']], testers.length ? 'pick' : 'count', 'Womit es beginnt');
        const number = (value, min, max) => { const i = input(String(value), { type: 'number' }); Object.assign(i, { min, max, required: true }); return i; };
        const firstN = number(w.first ?? 5, 1, 1000), percent = number(w.percent ?? 10, 0, 90), stopAt = number(w.stop ?? 20, 1, 100), pause = duration('minutes', [[0, 'Sofort'], [60, '1 Stunde'], [240, '4 Stunden'], [1440, '1 Tag'], [4320, '3 Tage'], [10080, '7 Tage']], w.pause ?? 60, 0, 43200);
        const firstField = field('Geräte in der ersten Welle', firstN, 'Bastion nimmt zuerst Geräte, die gerade online sind.'), testField = block('Testgeräte', tester.box, el('div', 'jb-line', J.action(Icons.pc, 'Geräte wählen', 'secondary small', () => pickDevices(c.devices, testers, list => { testers.splice(0, testers.length, ...list); tester.draw(); touched(); }))));
        const waveMore = el('div', 'pm-sub pm-stack', firstBy.box, firstField, testField, el('div', 'form-row', field('Zweite Welle in Prozent', percent, '0 = gleich der Rest.'), field('Pause zwischen den Wellen', pause.box)), field('Anhalten ab so viel Prozent Fehlern', stopAt));
        const holidays = select(c.holidays.map(h => [h.key, h.label]), v.holidays ?? ''), secure = select(c.secures.map(s => [s.key, s.label]), v.secure ?? ''), noDays = el('p', 'fine muted');
        noDays.append(el('span', null, 'Es sind noch keine Feiertage eingerichtet.'), ' ', window.bastionMay('settings.jobs.view') ? link('/settings/jobs', bastionSay('Feiertage einrichten')) : '');
        const holidayField = field('Feiertage', holidays), secureField = field('Vorher absichern', secure, 'Geht das nicht, läuft der Job auf diesem Gerät nicht.'), careful = group('Vorsicht und Ausnahmen', !device && inWaves, !device && waveMore, el('div', 'form-row', holidayField, secureField), noDays);
        const Unsafe = ['wol', 'notice', 'maintenance', 'scan'];

        const rest = el('div', 'jb-rest', el('div', 'pm-active', on, el('span', null, el('strong', null, 'Job aktiv'), hint('Ausgeschaltet läuft er nicht nach Plan, von Hand geht es weiter.'))), el('div', 'form-row', field('Name', name), field('Beschreibung (optional)', about)), slot, where, where && prev, time.box, careful, after);
        const box = el('div', 'pm-body jb-form', device && el('div', 'notice info-box jb-only', el('span', null, 'Läuft nur auf diesem Gerät:'), ' ', raw('strong', null, device.name), '. ', el('span', null, 'Für mehrere Geräte leg den Job unter „Jobs“ an.')),
            what, rest, error);
        function sync() {
            rest.hidden = !kind.key;
            if (!kind.key) return;
            const p = part(); if (slot.firstChild !== p.box) slot.replaceChildren(p.box); p.sync?.(); time.sync(kind.value);
            waveMore.hidden = !inWaves.input.checked; firstField.hidden = firstBy.value !== 'count'; testField.hidden = firstBy.value !== 'pick'; secureField.hidden = Unsafe.includes(kind.value); noDays.hidden = !holidays.value || c.hasHolidays;
        }
        function read() {
            return { job: job?.job ?? null, enabled: on.input.checked, name: name.value, description: about.value, kind: kind.value || null, options: kind.key ? part().read() : {}, assignments: [...rules], devices: [...devices], plan: time.read(), alarm: alarm.value, warnAlarm: warnAlarm.value, retry: retry.value,
                holidays: holidays.value, secure: secureField.hidden ? '' : secure.value, inWaves: !device && inWaves.input.checked, waves: !device && inWaves.input.checked ? { devices: firstBy.value === 'pick' ? [...testers] : [], first: Number(firstN.value), percent: Number(percent.value), pause: pause.value, stop: Number(stopAt.value) } : null };
        }
        let seen = '';
        function touched() {
            sync(); J.say(error, ''); change?.();
            const { name: _, description: __, enabled: ___, alarm: ____, warnAlarm: ______, retry: _____, ...rest } = read(), now = JSON.stringify({ k: rest.kind, s: rest.options.source ?? rest.options.scriptId ?? rest.options.block, w: rest.options.values?.was, a: rest.assignments, d: rest.devices, p: rest.plan, h: rest.holidays });
            if (now === seen || !kind.key) return;
            seen = now; clearTimeout(timer); timer = setTimeout(preview, 400);
        }
        drawWhat(false); drawRules(); sync(); drawHits();
        for (const n of ['input', 'change']) box.addEventListener(n, touched);
        seen = ''; if (kind.key) timer = setTimeout(preview, 0);
        return {
            box, read, say: text => J.say(error, text), name,
            valid() {
                if (!kind.key) { J.say(error, 'Bitte wählen, was passieren soll.'); return false; }
                const bad = [...box.querySelectorAll('input, textarea, select')].find(i => !i.closest('[hidden]') && !i.checkValidity());
                if (bad) { bad.scrollIntoView({ block: 'center' }); bad.reportValidity(); return false; }
                const missing = !device && !rules.length && !devices.length ? 'Bitte mindestens eine Zuweisung oder ein Gerät wählen.' : part().missing?.() || (inWaves.input.checked && firstBy.value === 'pick' && !testers.length && !device ? 'Bitte mindestens ein Testgerät wählen.' : '');
                if (missing) { J.say(error, missing); return false; }
                return true;
            },
            /** Fragt bei Eingriffen auf mehreren Geräten noch einmal nach und nennt, wen es trifft. */
            async sure() {
                if (device || !on.input.checked) return true;
                const r = await J.send('Preview', read());
                if (!r.ok || !r.disturbs || r.devices.length < 2) return true;
                return bastionConfirm(`${hitsText(r)} ${bastionSay('Der Job greift dort spürbar ein.')}`, { title: 'Job so speichern?', ok: 'Speichern', danger: true });
            },
        };
    };
})();
