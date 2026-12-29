// Checks (ab 0.76.0): was Geräteseite und Check-Pakete gemeinsam haben, also Status, Auswahl des Sensors und der Dialog zum Einstellen.
// Felder, Grenzwerte und Texte kommen aus der Beschreibung des Sensors. Ein neuer Sensor braucht hier deshalb keine Änderung.
(() => {
    'use strict';
    const { el, icon, button, iconButton, input, token, finds } = window.bastionDom;
    const Icons = {
        close: 'M6 6l12 12M18 6L6 18', play: 'M7 5l11 7-11 7z', search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5', check: 'M3 12l4 4L15 8M12 15l1 1 8-8', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01',
        edit: 'M4 20h4L19 9l-4-4L4 16z', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', link: 'M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.700l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.700l1-1',
        unlink: 'M18.8 13.200l1.2-1.200a4 4 0 0 0-5.7-5.700l-1.2 1.200M5.2 10.800L4 12a4 4 0 0 0 5.7 5.700l1.2-1.200M8 3v3M3 8h3M16 21v-3M21 16h-3', more: 'M5 12h.01M12 12h.01M19 12h.01', box: 'M12 3l8 4.500v9L12 21l-8-4.500v-9zM12 12l8-4.500M12 12v9M12 12L4 7.5',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1', plus: 'M12 5v14M5 12h14', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7-10-7-10-7zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
    };
    const Status = { ok: ['OK', 'ok'], warn: ['Warnung', 'warn'], bad: ['Kritisch', 'bad'], unknown: ['Unbekannt', ''], pending: ['Ausstehend', 'info'], na: ['Nicht verfügbar', 'off'], off: ['Deaktiviert', 'outline'], unchecked: ['Nicht geprüft', 'outline'], quiet: ['Ohne Alarm', 'outline'], held: ['Pausiert', 'off'], starting: ['Wartet nach Start', 'info'], setup: ['In Einrichtung', 'warn'] };
    const badge = status => el('span', 'badge ck-status ' + (Status[status] || Status.unknown)[1], (Status[status] || Status.unknown)[0]);
    const Offline = { ok: false, message: 'Keine Verbindung zum Server.' };
    /** Schickt JSON oder Formularfelder an einen Handler dieser Seite. */
    async function post(url, body, json = false) {
        try {
            const r = await fetch(url, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) }, body: json ? JSON.stringify(body) : new URLSearchParams(body) });
            if (r.status === 403) return { ok: false, message: window.bastionDenied() };
            if (r.redirected) return { ok: false, message: 'Du bist nicht mehr angemeldet. Bitte die Seite neu laden.' };
            return r.ok ? await r.json() : { ok: false, message: `Fehler ${r.status}` };
        } catch { return Offline; }
    }
    async function get(url) {
        try { const r = await fetch(url, { headers: { Accept: 'application/json' }, cache: 'no-store' }); return r.ok && !r.redirected ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` }; }
        catch { return Offline; }
    }
    /** „Als Vorlage speichern“ an einer Zuweisung oder einem Paket (ab 0.83.0). */
    window.bastionSaveTemplate = async (kind, id, name, dirty = false) => {
        const wanted = await bastionPrompt('Wem es zugewiesen ist und was ausgenommen ist, kommt nicht mit.' + (dirty ? ' Gespeichert wird der Stand, den du zuletzt gespeichert hast.' : ''), name, { title: 'Als Vorlage speichern', ok: 'Speichern' });
        if (wanted == null) return;
        const r = await post('/templates?handler=From', { kind, id, name: wanted });
        bastionToast(r.ok ? 'Gespeichert. Die Vorlage steht unter „Vorlagen“.' : r.message, r.ok ? 'ok' : 'error');
    };
    const number = (n, digits = 0) => n == null ? '–' : Number(n).toLocaleString(bastionLang.numbers, { minimumFractionDigits: digits, maximumFractionDigits: digits });
    const when = (at, seconds = true) => new Date(at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', ...(seconds ? { second: '2-digit' } : {}) });
    const sensorIcon = (sensor, big) => el('span', 'ck-ico' + (big ? ' big' : ''), icon(sensor?.icon || Icons.check));

    /** Steht in jeder Rückfrage zum Löschen (ab 0.79.0). */
    const Trashed = 'Gelöschte Checks bleiben mit ihren Einstellungen im Papierkorb, bis du sie dort endgültig löschst. Solange messen sie nichts und lösen keinen Alarm aus.';

    /** Fenster, das sich beim Schließen selbst wegräumt. */
    function dialog(cls, ...kids) {
        const d = el('dialog', 'modal ' + cls), body = el('div', 'modal-body', ...kids);
        d.append(body);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return Object.assign(d, { body });
    }
    const head = (title, close, ...extra) => el('div', 'modal-head', el('h2', null, title), ...extra, iconButton(Icons.close, 'Schließen', close));

    /**
     * Sensor auswählen. „Vorschau“ zeigt, was noch kommt.
     * plans = [{ title, category, text, inProgress, icon }]
     */
    function pick(sensors, plans, done) {
        const search = input('', { type: 'search' }), chips = el('div', 'ck-chips'), list = el('div', 'ck-groups');
        search.placeholder = 'Sensor oder Kategorie suchen …';
        // „Geplant“ heißt bei Neustarts auf Englisch etwas anderes.
        const planned = bastionSay('Geplant (Sensor)').replace(' (Sensor)', '');
        let category = null, ahead = false;
        const tab = (text, on) => { const b = el('button', null, text); b.type = 'button'; b.addEventListener('click', () => { ahead = on; category = null; draw(); }); return b; };
        const now = tab('Verfügbar', false), later = tab('Vorschau', true), note = el('p', 'muted fine', 'Diese Sensoren sind geplant oder in Entwicklung und lassen sich noch nicht auswählen.');
        const d = dialog('ck-pick', head('Neuer Check', () => d.close()), el('div', 'ck-pick-bar', el('label', 'tokens-search', icon(Icons.search), search), el('div', 'al-views', now, later)), note, chips, list);
        function card(s) {
            const off = ahead || !s.runs, b = el('button', 'ck-card' + (ahead ? ' ahead' : ''), el('span', 'ck-card-title', sensorIcon(s), el('strong', null, s.title)), el('span', 'muted', s.text), ahead && el('span', 'badge ' + (s.inProgress ? 'info' : 'outline'), s.inProgress ? 'In Entwicklung' : planned), !ahead && !s.runs && el('span', 'muted fine', 'Läuft auf diesem Betriebssystem nicht'));
            b.type = 'button'; b.disabled = off;
            b.addEventListener('click', () => { d.close(); done(s); });
            return b;
        }
        function draw() {
            const from = ahead ? plans : sensors, hits = from.filter(s => finds([s.title, s.category, s.text, ...(s.tags || [])].join('\n'), search.value));
            now.classList.toggle('on', !ahead); later.classList.toggle('on', ahead); now.setAttribute('aria-pressed', String(!ahead)); later.setAttribute('aria-pressed', String(ahead));
            const groups = [...new Set(from.map(s => s.category))].sort((a, b) => a.localeCompare(b));
            chips.hidden = !from.length; note.hidden = !ahead || !from.length;
            chips.replaceChildren(...[null, ...groups].map(g => { const b = el('button', category === g ? 'on' : null, g ? g : 'Alle', ` · ${hits.filter(s => !g || s.category === g).length}`); b.type = 'button'; b.addEventListener('click', () => { category = g; draw(); }); return b; }));
            list.replaceChildren(...groups.filter(g => !category || g === category).map(g => [g, hits.filter(s => s.category === g)]).filter(([, l]) => l.length)
                .map(([g, l]) => el('section', null, el('h3', null, g, el('span', 'muted', l.length)), el('div', 'ck-cards', ...l.map(card)))));
            if (!list.children.length) list.append(el('p', 'muted ck-none', from.length ? 'Kein Sensor passt zur Suche.' : 'Zurzeit ist nichts angekündigt. Neue Sensoren stehen hier, sobald sie geplant oder in Entwicklung sind.'));
        }
        search.addEventListener('input', draw);
        draw(); search.focus();
    }

    const Steps = [[60, 'alle 1 min'], [300, 'alle 5 min'], [600, 'alle 10 min'], [900, 'alle 15 min'], [1800, 'alle 30 min'], [2700, 'alle 45 min'], [3600, 'stündlich'], [7200, 'alle 2 h'], [10800, 'alle 3 h'], [14400, 'alle 4 h'], [21600, 'alle 6 h'], [43200, 'alle 12 h']];
    const clock = minutes => `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
    /** Takt in Worten, für Listen im Browser. */
    const rhythm = (c, all) => c.live ? 'Live' : c.dailyAt ? c.dailyAt.length > 2 && !all ? `${c.dailyAt.length}× täglich` : `täglich um ${c.dailyAt.map(clock).join(', ')}` : Steps.find(s => s[0] === c.intervalSeconds)?.[1] || (c.intervalSeconds % 86400 === 0 ? c.intervalSeconds === 86400 ? 'alle 24 h' : `alle ${c.intervalSeconds / 86400} Tage` : c.intervalSeconds % 3600 === 0 ? `alle ${c.intervalSeconds / 3600} h` : c.intervalSeconds % 60 === 0 ? `alle ${c.intervalSeconds / 60} min` : `alle ${c.intervalSeconds} s`);
    const hintOf = text => { const h = el('span', 'hint', 'i'); h.dataset.tip = text; h.tabIndex = 0; return h; };
    const label = (text, required, hint) => el('span', 'ck-label', text, required && el('b', 'ck-must', ' *'), hint && hintOf(hint));
    /** Kennwort: Auge zum Nachlesen beim Eintippen, und bei einem gespeicherten ein Kreuz, um es zu entfernen. */
    function secretBox(field, forget) {
        const eye = iconButton(Icons.eye, 'Anzeigen', () => { field.type = field.type === 'password' ? 'text' : 'password'; eye.classList.toggle('on', field.type === 'text'); }), box = el('span', 'ck-secret', field, eye);
        if (forget) { const x = iconButton(Icons.close, 'Gespeichertes entfernen', () => { forget(); x.remove(); field.focus(); }); box.append(x); }
        return box;
    }
    const switcher = (on, name) => { const i = el('input'); i.type = 'checkbox'; i.checked = on; i.setAttribute('role', 'switch'); i.setAttribute('aria-label', name); return el('label', 'asg-switch small', i, el('span', 'asg-switch-track')); };

    /**
     * Dialog zum Anlegen und Ändern.
     * o = { title, sensor, check, note: Element über den Feldern, ok, save(angaben), test(angaben), done(antwort), preset, fixed }. check = null legt einen neuen an.
     * Ein neuer beginnt mit den Standardwerten des Sensors (Einstellungen, Sensoren). Mit defaults: true ändert der Dialog genau die, reset() stellt die Vorgabe wieder her.
     * preset = Vorschläge dafür: { name, settings }. fixed = Felder, die sich hier nicht ändern lassen, mit dem Grund: { address: '…' }.
     */
    function form(o) {
        const s = o.sensor, c = o.check, fresh = !c, b = c ?? s.start, readers = [], limits = new Map();
        const name = input(c?.name ?? o.preset?.name ?? '', { max: 100 }); name.name = 'name'; name.required = !o.defaults; name.placeholder = `zum Beispiel ${s.title} Router`;
        const every = el('select', 'select'); every.name = 'interval';
        const group = (text, ...options) => { const g = el('optgroup'); g.label = text; g.append(...options); return g; };
        every.append(group('Wiederkehrend', ...Steps.map(([v, t]) => new Option(t, v))), group('Täglich um Uhrzeit', new Option('einmal täglich', 'daily'), new Option('mehrmals täglich', 'times')), group('Durchgehend', new Option('Live', 'live')));
        Object.assign(every.dataset, { duration: 'seconds', min: 60, max: 604800, value: b.live ? 'live' : b.dailyAt ? b.dailyAt.length > 1 ? 'times' : 'daily' : b.intervalSeconds });
        const moments = el('div', 'ck-times'), more = button('', 'small secondary', () => { moment(Math.min(1439, minutesOf(moments.lastElementChild.querySelector('input').value || '02:00') + 60)).focus(); follow(); });
        const minutesOf = text => text.split(':').reduce((h, m) => h * 60 + Number(m), 0);
        more.append(icon(Icons.plus), ' Uhrzeit hinzufügen');
        function moment(minutes) {
            const i = input(clock(minutes), { type: 'time' }), x = el('span', 'ck-time', i, iconButton(Icons.close, 'Uhrzeit entfernen', () => { x.remove(); follow(); }));
            i.name = 'dailyAt'; i.required = true; i.setAttribute('aria-label', 'Uhrzeit'); moments.append(x);
            return i;
        }
        for (const m of b.dailyAt || [180]) moment(m);
        const times = () => [...moments.querySelectorAll('input')], again = switcher(b.catchUp ?? true, 'Verpassten Lauf beim Hochfahren nachholen');
        const daily = el('div', 'ck-daily', el('div', 'field', label(o.zone ? `Uhrzeit (${o.zone})` : 'Uhrzeit', true, o.zone ? 'In der Zeitzone, die für dieses Gerät gilt.' : 'In der Zeitzone, die für das jeweilige Gerät gilt.'), el('div', 'ck-moments', moments, more)),
            el('div', 'ck-again', again, label('Verpassten Lauf beim Hochfahren nachholen', false, 'War das Gerät zur Uhrzeit aus, misst es kurz nach dem nächsten Hochfahren, höchstens einmal.')));
        const live = el('p', 'muted fine ck-live-note', `Das Gerät misst ständig, etwa alle ${s.live} Sekunden, und die Ansicht läuft mit. Im Verlauf steht ein Ergebnis je Minute. Einen Alarm gibt es erst, wenn mehrere Messungen in Folge schlecht sind.`);
        const first = el('div', 'ck-page'), second = el('div', 'ck-page'); second.hidden = true;

        // „Skript“ fragt nach dem, was das gewählte Skript braucht. Die Werte stehen als ein Feld im Check.
        let chosen = null;
        if (s.id === 'script') {
            const had = c?.settings ?? o.preset?.settings ?? {}; let values = {};
            try { values = JSON.parse(had.values || '{}'); } catch { /* Alte oder kaputte Werte: neu eingeben. */ }
            chosen = window.bastionScripts.chooser('check', { script: had.script, values }, () => { if (!name.value && chosen.name) name.value = chosen.name; follow(); });
            if (!o.defaults) first.append(chosen.box);
            readers.push(['script', () => chosen.read().script ?? ''], ['values', () => { const v = chosen.read().values; return Object.keys(v).length ? JSON.stringify(v) : ''; }]);
        }
        // „SNMP“ wählt eine Vorlage aus der Bibliothek und auf Wunsch nur einige ihrer Werte.
        if (s.id === 'snmp' && !o.defaults) {
            const had = c?.settings ?? o.preset?.settings ?? {}, picker = window.bastionScripts.templates({ template: had.template, only: had.only }, () => { if (!name.value && picker.name) name.value = picker.name; follow(); });
            picker.box.dataset.key = 'template'; first.append(picker.box);
            readers.push(['template', () => picker.read().template], ['only', () => picker.read().only]);
        }
        for (const f of s.fields) {
            if (chosen) break;
            if (s.id === 'snmp' && (f.key === 'template' || f.key === 'only')) continue;
            if (o.defaults && (f.key === s.subject || f.secret)) continue;
            const value = c ? c.settings[f.key] ?? (f.choices ? f.usual : null) ?? '' : o.preset?.settings?.[f.key] ?? b.settings[f.key] ?? f.usual ?? '', locked = o.fixed?.[f.key];
            let field, kept = '';
            if (f.type === 'choice') { field = el('select', 'select'); field.append(...(f.choices || []).map(x => new Option(x.label, x.value))); field.value = value; }
            else if (f.type === 'switch') { field = el('input'); field.type = 'checkbox'; field.checked = value === 'true'; }
            else if (f.secret) {
                // Vom gespeicherten Kennwort kennt der Browser nur die verschlüsselte Fassung. Bleibt das Feld leer, geht sie unverändert zurück.
                kept = value; field = input('', { max: 200, type: 'password' }); field.autocomplete = 'new-password'; field.spellcheck = false;
                field.placeholder = kept ? 'Gespeichert. Leer lassen, um es zu behalten.' : f.placeholder || '';
            }
            else { field = input(value, { max: 500 }); if (f.type === 'number') { field.inputMode = 'decimal'; field.value = String(value).replace('.', bastionLang.comma); } if (f.placeholder) field.placeholder = f.placeholder; field.spellcheck = false; }
            field.name = f.key; field.required = f.required && !o.defaults; if (locked) field.disabled = true;
            readers.push([f.key, () => f.type === 'switch' ? String(field.checked) : f.secret ? field.value || kept : f.type === 'number' ? field.value.trim().replace(',', '.') : field.value.trim()]);
            const shown = (f.type === 'switch' ? el('label', 'check', field, label(f.label, false, f.hint))
                : el('label', 'field' + (f.type === 'number' ? ' half' : ''), label(f.label, field.required && !locked, locked || f.hint), f.unit ? el('span', 'ck-unit', field, el('em', null, f.unit)) : f.secret ? secretBox(field, kept && (() => { kept = ''; field.placeholder = ''; })) : field));
            shown.dataset.key = f.key; first.append(shown);
        }
        for (const v of s.values.filter(v => s.limits.some(l => l.value === v.key))) {
            const row = el('div', 'ck-limits', el('strong', null, v.label));
            for (const l of s.limits.filter(l => l.value === v.key)) {
                const set = b.limits[l.key], on = set != null, at = input(on ? String(set).replace('.', bastionLang.comma) : '', { max: 12 }), sw = switcher(on, l.label), box = sw.querySelector('input');
                at.inputMode = 'decimal'; at.name = l.key; at.disabled = !on; at.setAttribute('aria-label', l.label); box.name = 'on-' + l.key;
                box.addEventListener('change', () => { at.disabled = !box.checked; if (box.checked) { if (!at.value && l.usual != null) at.value = l.usual; at.focus(); } });
                limits.set(l.key, () => box.checked ? at.value.trim().replace(',', '.') : null);
                row.append(el('div', 'ck-limit ' + l.level, sw, el('span', null, l.level === 'error' ? l.below ? 'Kritisch bis' : 'Kritisch ab' : l.below ? 'Warnung bis' : 'Warnung ab'), el('span', 'ck-unit', at, v.unit && el('em', null, v.unit))));
            }
            second.append(row);
        }
        const confirm = el('select', 'select'); confirm.name = 'confirm';
        confirm.append(...[1, 2, 3, 4, 5, 10].concat(b.confirm ?? 1).filter((v, i, a) => a.indexOf(v) === i).sort((a, b) => a - b).map(n => new Option(n === 1 ? 'Sofort, nach der ersten Messung' : `Nach ${n} Messungen in Folge`, n)));
        confirm.value = b.confirm ?? 1;
        second.append(el('label', 'field', label('Erst melden', false, 'Der Status wird erst schlecht, wenn so viele Messungen hintereinander schlecht waren. Gut wird er sofort wieder. Ließ sich eine Messung nur nicht auswerten, wartet Bastion ohnehin die nächste ab, bevor es einen Alarm gibt.'), confirm));
        const loud = el('input'); loud.type = 'checkbox'; loud.name = 'loud'; loud.checked = !b.silent;
        second.append(el('label', 'check', loud, label('Alarm auslösen', false, 'Ohne Haken misst der Check weiter. Statt Warnung oder Kritisch steht dann „Ohne Alarm“, und der Punkt am Reiter bleibt aus.')));

        const tab = (text, page) => { const b = el('button', page === first ? 'on' : null, text); b.type = 'button'; b.addEventListener('click', () => show(page)); return b; };
        const tabs = el('div', 'ck-tabs', tab('Einstellungen', first), tab('Alarme', second));
        const show = page => { first.hidden = page !== first; second.hidden = page !== second; [...tabs.children].forEach((b, i) => b.classList.toggle('on', (i === 0) === (page === first))); };
        const error = el('div', 'notice error-box'); error.hidden = true; error.setAttribute('role', 'alert');
        const outcome = el('div', 'ck-test'); outcome.hidden = true;
        const lacking = el('div', 'notice warn-box ck-lacking'); lacking.setAttribute('role', 'status');
        const ok = button(o.ok || (fresh ? 'Check anlegen' : 'Speichern'), o.okClass || ''), cancel = button('Abbrechen', 'secondary', () => d.close()), test = o.test && button('', 'secondary', tryOut);
        ok.type = 'submit';
        if (test) test.append(icon(Icons.play), ' Jetzt testen');
        const d = el('dialog', 'modal ck-form'), body = el('form', 'modal-body', head(o.title, () => d.close()), o.note, el('div', 'ck-about', sensorIcon(s, true), el('p', null, s.text)), error,
            el('div', 'ck-two', !o.defaults && el('label', 'field', label('Name', true), name), el('label', 'field', label('Ausführungs-Takt', false, 'So oft misst das Gerät. Es misst auch weiter, wenn es Bastion gerade nicht erreicht, und meldet die Ergebnisse später.'), every)),
            daily, live, tabs, first, second, lacking, outcome, el('div', 'modal-actions', test, o.reset && button('Auf Vorgabe zurücksetzen', 'secondary', async () => { if (await o.reset()) d.close(); }), el('span', 'remote-spacer'), cancel, ok));
        body.noValidate = true; d.append(body);
        /** Was zum gewählten Takt gehört, und welche Pflichtfelder noch leer sind. */
        function follow() {
            const several = every.value === 'times';
            daily.hidden = !several && every.value !== 'daily'; daily.classList.toggle('several', several); more.hidden = !several || times().length >= 24;
            times().forEach((t, i) => { t.disabled = daily.hidden || !several && i > 0; t.parentElement.hidden = !several && i > 0; t.nextElementSibling.hidden = !several || times().length < 2; }); live.hidden = every.value !== 'live';
            for (const x of first.children) {
                const only = s.fields.find(f => f.key === x.dataset.key)?.when;
                x.hidden = !live.hidden && x.dataset.key in (s.liveSettings || {}) || !!only && Object.entries(only).some(([key, values]) => !values.includes(body.elements[key]?.value));
            }
            const empty = [...body.querySelectorAll('input[required], select[required]')].filter(f => !f.disabled && !f.closest('[hidden]:not(.ck-page)') && !f.value.trim());
            lacking.hidden = !empty.length;
            const names = [...new Set(empty.map(f => bastionSay(f === name ? 'Name' : times().includes(f) ? 'Uhrzeit' : s.fields.find(x => x.key === f.name)?.label || 'Ausführungs-Takt')))];
            lacking.replaceChildren(icon(Icons.warn), el('span', null, `Pflichtfelder fehlen: ${names.join(', ')}`));
            ready = !empty.length; if (!working) ok.disabled = !ready;
        }
        let ready = true, working = false;
        // „Mehrmals“ beginnt gleich mit einer zweiten Uhrzeit.
        every.addEventListener('change', () => { if (every.value === 'times' && times().length < 2) moment((minutesOf(times()[0].value || '03:00') + 720) % 1440); });
        body.addEventListener('input', follow); body.addEventListener('change', follow);
        const fail = text => { error.textContent = text; error.hidden = !text; if (text) error.scrollIntoView({ block: 'nearest' }); };
        /** Angaben für den Server oder null, wenn etwas fehlt. */
        function read(needName) {
            fail('');
            const bad = [...body.querySelectorAll('input, select')].find(f => (needName || f !== name) && !f.disabled && !f.checkValidity());
            if (bad) {
                if (first.contains(bad)) show(first); else if (second.contains(bad)) show(second);
                fail(bad.validity.valueMissing ? 'Bitte alle Felder mit * ausfüllen.' : bad.validationMessage); bad.focus(); return null;
            }
            const wrong = !o.defaults && chosen?.problem();
            if (wrong) { show(first); fail(wrong); return null; }
            const set = {};
            for (const [key, value] of limits) {
                const v = value();
                if (v === null) continue;
                if (v === '' || !Number.isFinite(Number(v))) { show(second); fail('Bitte zu jedem eingeschalteten Grenzwert eine Zahl angeben.'); body.elements[key].focus(); return null; }
                set[key] = Number(v);
            }
            return { id: c?.id ?? null, sensor: s.id, name: name.value.trim(), ...takt(), settings: Object.fromEntries(readers.map(([k, r]) => [k, r()])), limits: set, confirm: Number(confirm.value), enabled: c?.enabled ?? true, silent: !loud.checked, branch: c?.branch ?? null };
        }
        const takt = () => every.value === 'live' ? { intervalSeconds: 60, live: true } : ['daily', 'times'].includes(every.value) ? { intervalSeconds: 86400, dailyAt: times().filter(t => !t.disabled).map(t => minutesOf(t.value)), catchUp: again.querySelector('input').checked } : { intervalSeconds: Number(every.value) };
        const busy = on => { working = on; ok.disabled = on || !ready; if (test) test.disabled = on; };
        async function tryOut() {
            const values = read(false);
            if (!values) return;
            busy(true);
            outcome.hidden = false; outcome.replaceChildren(el('span', 'muted', 'Das Gerät misst gerade …'));
            const r = await o.test(values);
            busy(false);
            if (!r.ok) outcome.replaceChildren(badge('unknown'), el('span', null, r.message));
            else outcome.replaceChildren(badge(r.extra.status), el('span', null, r.extra.message), el('span', 'muted fine nowrap', `${number(r.extra.duration)} ms`));
        }
        body.addEventListener('submit', async e => {
            e.preventDefault();
            const values = read(true);
            if (!values) return;
            busy(true);
            const r = await o.save(values);
            busy(false);
            if (!r.ok) { fail(r.message); return; }
            window.bastionDialogSaved?.(d);
            d.close();
            if (r.message) window.bastionToast(r.message, 'ok');
            o.done?.(r);
        });
        d.addEventListener('close', () => d.remove());
        document.body.append(d); follow(); d.showModal();
        (fresh && !o.defaults ? name : cancel).focus();
        return d;
    }

    /**
     * Fenster „Check bearbeiten“ für einen Check aus der Liste eines Geräts, auf der Geräteseite und in jeder Liste über mehrere Geräte dasselbe.
     * o = { zone, url(handler): Adresse am Gerät, link: Knopf „Wieder mit Paket verknüpfen“, done(antwort) }. Aus einem Paket wird erst mit dem Speichern abgekoppelt, die Antwort nennt dann den neuen Check.
     */
    function edit(r, sensor, o) {
        const send = (handler, more) => values => post(o.url(handler), { ...values, ...more }, true), origin = (...parts) => el('div', 'ck-origin', ...parts);
        const own = { sensor, zone: o.zone, title: `Check bearbeiten: ${r.name}`, test: send('CheckTest'), done: o.done };
        if (r.package) return form({
            ...own, check: { ...r.edit, enabled: r.enabled, silent: r.silent }, ok: 'Speichern und abkoppeln', save: send('CheckSave', { detach: true }),
            note: origin(el('span', null, `Mit dem Speichern wird der Check an diesem Gerät vom Paket „${r.package.name}“ abgekoppelt. Änderungen am Paket gelten hier dann nicht mehr.`)),
        });
        return form({
            ...own, check: r.edit, save: send('CheckSave'), note: r.detached && origin(el('span', null, `Dieser Check kam ursprünglich aus dem Paket „${r.detached.name}“.`), o.link),
            fixed: r.auto && { [sensor.subject]: 'Kommt vom Netzwerkgerät. Ändert sich dort die Adresse, prüft der Check die neue.' },
        });
    }

    window.bastionChecks = { Trashed, Icons, hintOf, badge, post, get, number, when, sensorIcon, dialog, head, pick, form, edit, switcher, rhythm };
})();
