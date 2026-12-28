// Zeitplan (ab 0.99.0): derselbe Baustein für alles, was nach Uhrzeit, in festem Abstand, einmalig oder beim Systemstart läuft. Er weiß nicht, was da läuft,
// und passt zu Patching/Timetable.cs. Auf der Seite braucht er nur dom.js.
//   const s = bastionSchedule(werte, { … })   s.box = Element, s.read() = Werte, s.kind = gewählte Art, s.sync() nach Änderungen von außen
// Werte, so heißen auch die Felder beim Speichern:
//   schedule   now | timed | every | once | none        times      ['02:00', …] Ortszeit des Geräts, nur timed
//   every      Abstand in Minuten, nur every             fromBoot   Abstand zählt ab dem Systemstart, nur every
//   once       '2027-01-04T20:00' Ortszeit, nur once     atBoot     zusätzlich nach jedem Systemstart
//   missed     skip | day | next                         repeat     daily | weekly | monthly, nur timed
//   days       Wochentage als Summe, Montag = 1          day, week  monatlich: Tag im Monat, oder der wievielte Wochentag (5 = letzter)
// Angaben:
//   kinds      welche Arten es gibt, in dieser Reihenfolge       hints      eigene Erklärung je Art, { now: '…' }
//   maxTimes   so viele Uhrzeiten am Tag, timesHint = Erklärung darunter
//   boot, late { label, hint } für „Beim Systemstart“ und „Verpasstes nachholen“
//   lateSteps  Auswahl, wie lange nachgeholt wird (sonst bis zum nächsten Termin)
//   change()   nach jeder Änderung                               readOnly   nur ansehen
(() => {
    'use strict';
    const { el, icon, button, iconButton, field, input, select, check } = window.bastionDom;
    const Bin = 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Plus = 'M12 5v14M5 12h14';
    const Kinds = {
        now: ['Sofort', ''], timed: ['Feste Uhrzeiten', 'Eine oder mehrere Uhrzeiten am Tag.'], every: ['In festem Abstand', 'Jede Stunde, alle paar Stunden oder ein eigener Abstand.'],
        once: ['Einmalig', 'Zu einem einzigen Termin.'], none: ['Kein Zeitplan', 'Dann läuft es nur beim Systemstart.'],
    };
    const Steps = [[60, 'Jede Stunde'], [120, 'Alle 2 Stunden'], [240, 'Alle 4 Stunden'], [360, 'Alle 6 Stunden'], [480, 'Alle 8 Stunden']];
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], LongDays = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'], EveryDay = 127, Week = 31, Day = 1440, MinEvery = 15, MaxEvery = 31 * Day;
    const clockOf = m => `${String(Math.floor(m / 60) % 24).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`;
    let count = 0;

    /** „11:40, 15:40 und 19:40“ */
    const listed = times => times.length < 2 ? times.join('') : `${times.slice(0, -1).join(', ')} ${bastionSay('und')} ${times.at(-1)}`;
    /** „alle 90 Minuten“, „alle 2 Tage“ */
    const gapText = m => bastionSay(m === 60 ? 'jede Stunde' : m === Day ? 'jeden Tag' : m % Day === 0 ? `alle ${m / Day} Tage` : m % 60 === 0 ? `alle ${m / 60} Stunden` : `alle ${m} Minuten`);
    /** Was der Abstand bedeutet, an einem Beispiel. */
    function example(every, fromBoot) {
        if (!(every >= MinEvery && every <= MaxEvery)) return '';
        if (fromBoot) {
            const start = 7 * 60 + 40, times = [];
            for (let m = start + every; m < Day && times.length < 3; m += every) times.push(clockOf(m));
            return times.length > 1 ? `Beispiel: Startet ein Gerät um ${clockOf(start)} Uhr, läuft es um ${listed(times)} Uhr.` : `Läuft nach dem Systemstart ${gapText(every)}.`;
        }
        if (every > Day) return `Läuft ${gapText(every)}, auf allen Geräten zur selben Zeit.`;
        if (every === Day) return 'Läuft jeden Tag um 00:00 Uhr (Ortszeit des Geräts).';
        const times = [];
        for (let m = 0; m < Day; m += every) times.push(clockOf(m));
        return times.length <= 8 ? `Läuft um ${listed(times)} Uhr (Ortszeit des Geräts).` : `Läuft um ${times.slice(0, 3).join(', ')} Uhr und so weiter, ${gapText(every)} (Ortszeit des Geräts).`;
    }

    window.bastionSchedule = (v, o = {}) => {
        const kinds = o.kinds ?? ['timed', 'every', 'once', 'none'], maxTimes = o.maxTimes ?? 12, name = `schedule-${++count}`, touched = () => { sync(); o.change?.(); };
        const radios = (group, entries, value) => {
            const box = el('div', 'pm-choices');
            for (const [key, label, hint] of entries) { const r = el('input'); Object.assign(r, { type: 'radio', name: `${name}-${group}`, value: key, checked: key === value }); box.append(el('label', 'pm-choice', r, el('span', null, el('strong', null, label), hint && el('small', 'muted', hint)))); }
            return { box, get value() { return box.querySelector('input:checked')?.value; } };
        };
        const kind = radios('kind', kinds.map(k => [k, o.labels?.[k] ?? Kinds[k][0], o.hints?.[k] ?? Kinds[k][1]]), kinds.includes(v.schedule) ? v.schedule : kinds[0]);

        // ---- Uhrzeiten ----
        const clocks = el('div', 'pm-times'), times = [];
        function clock(value) {
            const t = input(value, { type: 'time', label: 'Uhrzeit' }), line = el('div', 'pm-time', t, iconButton(Bin, 'Uhrzeit entfernen', () => { times.splice(times.indexOf(t), 1); line.remove(); touched(); }, 'danger'));
            t.required = true; times.push(t); clocks.append(line);
        }
        (v.times?.length ? v.times : ['02:00']).forEach(clock);
        const more = button('Weitere Uhrzeit', 'secondary small', () => { const [h, m] = (times.at(-1).value || '02:00').split(':').map(Number); clock(clockOf(((h + 2) % 24) * 60 + m)); touched(); }); more.prepend(icon(Plus));
        const repeat = select([['daily', 'Täglich'], ['weekly', 'Wöchentlich'], ['monthly', 'Monatlich']], v.repeat || 'daily'), day = input(v.day || 1, { type: 'number' }); Object.assign(day, { min: 1, max: 28 });
        const monthly = radios('monthly', [['day', 'An einem Tag im Monat'], ['week', 'An einem Wochentag im Monat']], v.week ? 'week' : 'day');
        const week = select([['1', 'ersten'], ['2', 'zweiten'], ['3', 'dritten'], ['4', 'vierten'], ['5', 'letzten']], String(v.week || 2)), weekday = select(LongDays.map((d, i) => [String(1 << i), d]), v.repeat === 'monthly' && v.week ? String(v.days) : '2');
        const dayField = field('Tag im Monat (1–28)', day), weekField = el('div', 'pm-nth', el('span', null, 'Am'), week, weekday), monthBox = el('div', 'pm-monthly', monthly.box, dayField, weekField);
        const timed = [el('div', 'field', el('span', null, 'Uhrzeiten (Ortszeit des Geräts)'), clocks), el('div', 'pm-more', more, el('small', 'muted', o.timesHint ?? `Bis zu ${maxTimes} Uhrzeiten am Tag.`)), field('Wiederholen', repeat)];

        // ---- Abstand ----
        const start = v.every || 240, known = Steps.some(s => s[0] === start), gap = select([...Steps.map(([m, t]) => [String(m), t]), ['own', 'Benutzerdefiniert']], known ? String(start) : 'own');
        const unit = select([['1', 'Minuten'], ['60', 'Stunden'], [String(Day), 'Tage']], start % Day === 0 ? String(Day) : start % 60 === 0 && !known ? '60' : known ? '60' : '1'), amount = input(start / Number(unit.value), { type: 'number', label: 'Eigener Abstand' });
        unit.setAttribute('aria-label', 'Einheit'); Object.assign(amount, { min: 1, step: 1, required: true });
        const ownField = el('div', 'field', el('span', null, 'Eigener Abstand'), el('div', 'sch-own', amount, unit), el('small', 'muted', 'Mindestens 15 Minuten.'));
        const fromBoot = check('Ab Systemstart', v.fromBoot, null, 'Der Abstand zählt ab dem Hochfahren des Geräts. Ohne den Haken gelten feste Zeiten über den Tag.'), shown = el('div', 'notice info-box');
        const spaced = [el('div', 'form-row', field('Ausführen', gap), ownField), fromBoot, shown];
        const every = () => gap.value === 'own' ? Math.round(Number(amount.value || 0) * Number(unit.value)) : Number(gap.value);

        // ---- Wochentage, für Uhrzeiten und für den Abstand ----
        const ticks = Days.map((d, i) => { const t = el('input'); Object.assign(t, { type: 'checkbox', checked: v.repeat === 'monthly' ? (v.schedule === 'every' || i < 5) : ((v.days ?? EveryDay) & 1 << i) !== 0 }); t.setAttribute('aria-label', LongDays[i]); return t; });
        const weekdays = el('div', 'field', el('span', null, 'Wochentage'), el('div', 'mt-days', ...ticks.map((t, i) => el('label', 'mt-day', t, el('span', null, Days[i])))));

        // ---- Einmalig ----
        const [date0, time0] = (v.once ?? '').split('T'), soon = new Date(Date.now() + 864e5 - new Date().getTimezoneOffset() * 6e4).toISOString().slice(0, 10), date = input(date0 || soon, { type: 'date' }), at = input((time0 || '20:00').slice(0, 5), { type: 'time' });
        date.required = at.required = true;
        const once = [el('div', 'form-row', field('Datum', date), field('Uhrzeit (Ortszeit des Geräts)', at))];

        // ---- Dazu ----
        const boot = check(o.boot?.label ?? 'Beim Systemstart durchführen', v.atBoot, null, o.boot?.hint ?? 'Zusätzlich zum Zeitplan, etwa fünf Minuten nach dem Hochfahren.'), late = check(o.late?.label ?? 'Verpassten Zeitpunkt nachholen', (v.missed ?? 'next') !== 'skip', null, o.late?.hint ?? 'War das Gerät aus, läuft es, sobald es wieder da ist.');
        const until = select([['day', 'Nur am selben Tag'], ['next', 'Bis zum nächsten Termin']], v.missed === 'day' ? 'day' : 'next'), lateMore = el('div', 'pm-sub', field('So lange nachholen', until)), extras = el('div', 'pm-stack pm-extras', boot, late, lateMore, ...o.after ?? []);

        const below = el('div', 'pm-stack', ...timed, ...spaced, ...once, weekdays, monthBox, extras), box = el('div', 'sch pm-stack', kind.box, below);
        function sync() {
            const k = kind.value;
            for (const x of timed) x.hidden = k !== 'timed';
            for (const x of spaced) x.hidden = k !== 'every';
            for (const x of once) x.hidden = k !== 'once';
            ownField.hidden = gap.value !== 'own';
            amount.min = unit.value === '1' ? MinEvery : 1; amount.max = MaxEvery / Number(unit.value);
            shown.textContent = example(every(), fromBoot.input.checked); shown.hidden = k !== 'every' || !shown.textContent;
            weekdays.hidden = !(k === 'every' || k === 'timed' && repeat.value === 'weekly'); monthBox.hidden = !(k === 'timed' && repeat.value === 'monthly');
            dayField.hidden = monthly.value !== 'day'; weekField.hidden = monthly.value !== 'week';
            // Ohne Zeitplan bleibt nur der Systemstart. Ein kurzer Abstand holt nichts nach, er kommt ja gleich wieder.
            if (k === 'none') boot.input.checked = true;
            boot.input.disabled = o.readOnly || k === 'none'; boot.hidden = k === 'now'; late.hidden = k !== 'timed' && k !== 'once'; lateMore.hidden = late.hidden || k !== 'timed' || !o.lateSteps || !late.input.checked; extras.hidden = k === 'now';
            more.disabled = times.length >= maxTimes || !!o.readOnly;
            for (const b of clocks.querySelectorAll('.icon-button')) b.hidden = times.length < 2 || !!o.readOnly;
            o.sync?.(k);
        }
        function read() {
            const k = kind.value, sum = ticks.reduce((n, t, i) => n | (t.checked ? 1 << i : 0), 0);
            return {
                schedule: k, times: times.map(t => t.value), every: every(), fromBoot: fromBoot.input.checked, once: k === 'once' ? `${date.value}T${at.value}` : null, atBoot: boot.input.checked, missed: !late.input.checked ? 'skip' : o.lateSteps ? until.value : 'next',
                repeat: repeat.value, days: k === 'timed' && repeat.value === 'monthly' ? Number(weekday.value) : sum, day: Number(day.value || 0), week: repeat.value === 'monthly' && monthly.value === 'week' ? Number(week.value) : 0,
            };
        }
        box.addEventListener('change', sync); box.addEventListener('input', sync);
        // Ein neuer Abstand gilt erst einmal jeden Tag, auch wenn vorher nur Werktage oder ein Tag im Monat gewählt waren.
        kind.box.addEventListener('change', () => { if (kind.value === 'every' && v.schedule !== 'every' && !box.dataset.spaced) { box.dataset.spaced = '1'; for (const t of ticks) t.checked = true; } });
        if (o.readOnly) for (const x of box.querySelectorAll('input, select, button')) x.disabled = true;
        sync();
        return { box, read, sync, get kind() { return kind.value; }, boot: boot.input, late: late.input };
    };
    window.bastionSchedule.example = example;
})();
