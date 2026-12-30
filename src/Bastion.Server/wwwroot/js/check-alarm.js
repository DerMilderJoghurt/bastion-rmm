// Alarme von Checks (ab 0.76.0): Status mit Badges, bestätigen, zurückstellen und die Meldung nach einem Lauf von Hand. Teilen sich Geräteseite und Seite „Alarme“.
(() => {
    'use strict';
    const { el, button, field, input } = window.bastionDom, C = window.bastionChecks, { when } = C;
    const Path = {
        ack: 'M5 13l4 4L19 7', undo: 'M9 14l-5-5 5-5M4 9h9a6 6 0 0 1 0 12h-2', bell: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 12 0v5l1.500 2h-15z',
        snooze: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 9-5.200M18 10.500V16H9M4 4l16 16M4.500 16H6',
    };
    const Why = {
        'Einmaliger Aussetzer': 'Die letzte Messung ließ sich nicht bewerten. Erst wenn auch die nächste misslingt, gibt es einen Alarm.', 'In Wartung': 'Während der Wartung öffnen Checks keinen Alarm. Danach zählt die nächste Messung.',
        'Alarm ausgeschaltet': 'Der Check misst weiter, soll aber keinen Alarm auslösen.', 'Alarm geschlossen': 'Der Alarm wurde geschlossen, zum Beispiel weil der Check ausgeschaltet war. Die nächste schlechte Messung öffnet einen neuen.',
        'Kein Alarm': 'Das Ergebnis kam erst lange nach der Messung an oder die Frist läuft noch. Es zählt die nächste Messung.',
        'Das Gerät ist gerade erst gestartet': 'Viele Dienste brauchen nach dem Start etwas Zeit. Danach läuft der Check von selbst, von Hand geht es sofort.',
        Heruntergefahren: 'Das Gerät hat sich vorher abgemeldet.', 'Überwachung ausgeschaltet': 'Bei diesem Server ist die Überwachung ausgeschaltet, ob er offline geht.',
    };
    /** Zweites Badge neben dem Status: bestätigt oder zurückgestellt. */
    function mark(a) {
        const b = el('span', 'badge ck-status ' + (a.kind === 'ack' ? 'info' : 'al-later'), a.kind === 'ack' ? 'Bestätigt' : 'Zurückgestellt');
        b.dataset.tip = [a.kind === 'ack' ? null : `Zurückgestellt bis ${when(a.until, false)}`, `${a.by}, ${when(a.at, false)}`, a.note].filter(Boolean).join('\n');
        return b;
    }
    /** r = { status, reason, alarm } */
    function state(r) {
        const out = el('span', 'ck-state', C.badge(r.status));
        if (r.reason) { const s = el('small', 'muted', r.after ? `bis ${new Date(r.after).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' })}` : r.reason); if (Why[r.reason]) s.dataset.tip = Why[r.reason]; out.append(s); }
        if (r.alarm) out.append(mark(r.alarm));
        return out;
    }

    /** items = [{ check, device }] */
    async function send(handler, items, values, done) {
        const r = await C.post('/alarms?handler=' + handler, { items: items.map(i => `${i.check}:${i.device}`).join(','), ...values });
        if (r.message) window.bastionToast(r.message, r.ok ? 'ok' : 'error');
        await done?.();
        return r;
    }
    const local = t => new Date(t - new Date(t).getTimezoneOffset() * 6e4).toISOString().slice(0, 16);
    /** Fenster „Zurückstellen“. name = Text für einen einzelnen Alarm. */
    function snooze(items, name, done) {
        const until = input(local(Date.now() + 864e5), { type: 'datetime-local' }), note = input('', { lines: 3, max: 500, placeholder: 'zum Beispiel: bekannt, wird am Freitag behoben' }), error = el('p', 'error');
        until.min = local(Date.now()); until.required = true; error.hidden = true;
        const ok = button('Zurückstellen', 'ck-violet'); ok.type = 'submit';
        const cancel = button('Abbrechen', 'secondary', () => d.close());
        const body = el('form', 'al-later-form', el('p', 'muted', name && items[0].contact ? `Der Alarm „${name}“ zählt bis zu diesem Zeitpunkt nicht als offen. Meldet sich das Gerät wieder, schließt sich der Alarm von selbst.` : name ? `Der Alarm „${name}“ zählt bis zu diesem Zeitpunkt nicht als offen. Der Check misst weiter. Ist er wieder in Ordnung, schließt sich der Alarm von selbst.` : `${items.length} Alarme zählen bis zu diesem Zeitpunkt nicht als offen. Die Checks messen weiter. Ist einer wieder in Ordnung, schließt sich sein Alarm von selbst.`),
            field('Zurückstellen bis', until), field('Notiz (optional)', note, 'Steht am Alarm und im Activity Feed.'), error, el('div', 'modal-actions', cancel, ok));
        body.noValidate = true;
        body.addEventListener('submit', async e => {
            e.preventDefault();
            const at = new Date(until.value), wrong = !(at > new Date()) ? 'Der Zeitpunkt muss in der Zukunft liegen.' : '';
            error.textContent = wrong; error.hidden = !wrong;
            if (wrong) { until.focus(); return; }
            ok.disabled = true;
            const r = await send('Snooze', items, { until: at.toISOString(), note: note.value }, done);
            if (r.ok) d.close(); else { ok.disabled = false; error.textContent = r.message; error.hidden = false; }
        });
        const d = C.dialog('al-handle', C.head(items.length === 1 ? 'Alarm zurückstellen' : 'Alarme zurückstellen', () => d.close()), body);
        note.focus();
    }
    const alarm = { ack: (items, done) => send('Ack', items, {}, done), reopen: (items, done) => send('Reopen', items, {}, done), snooze, solve: (items, done, run) => window.bastionAlarm.finish(items, { run, done }) };

    /** Die beiden Einträge fürs Menü. handled = bestätigt oder zurückgestellt, hot = es gibt einen Alarm. */
    function menu(hot, handled) {
        if (!window.bastionMay('checks.edit.alarms')) return '';
        const { item } = window.bastionMenu, off = hot ? '' : `disabled data-tip="${bastionSay('Es gibt gerade keinen Alarm')}"`;
        return item('solve', window.bastionAlarm.Icons.bulb, 'Erledigen …', off) + (handled?.kind === 'ack' ? item('reopen', Path.undo, 'Bestätigung zurücknehmen') : item('ack', Path.ack, 'Bestätigen', off)) + (handled?.kind === 'snoozed' ? item('reopen', Path.bell, 'Zurückstellen aufheben') : item('snooze', Path.snooze, 'Zurückstellen', off));
    }
    /** Knöpfe für die Mehrfachauswahl. of(zeile) = { check, device, name, hot, handled } */
    function bulk(of, done) {
        const list = (items, fits) => items.map(of).filter(fits), hot = x => x.hot, is = kind => x => x.handled?.kind === kind;
        return [
            { label: 'Erledigen …', need: 'checks.edit.alarms', when: items => list(items, hot).length > 0, run: items => alarm.solve(list(items, hot), done) },
            { label: 'Bestätigen', need: 'checks.edit.alarms', when: items => list(items, x => x.hot && x.handled?.kind !== 'ack').length > 0, run: items => alarm.ack(list(items, x => x.hot && x.handled?.kind !== 'ack'), done) },
            { label: 'Zurückstellen', need: 'checks.edit.alarms', when: items => list(items, hot).length > 0, run: items => { const l = list(items, hot); snooze(l, l.length === 1 ? l[0].name : null, done); } },
            { label: 'Bestätigung zurücknehmen', need: 'checks.edit.alarms', when: items => list(items, is('ack')).length > 0, run: items => alarm.reopen(list(items, is('ack')), done) },
            { label: 'Zurückstellen aufheben', need: 'checks.edit.alarms', when: items => list(items, is('snoozed')).length > 0, run: items => alarm.reopen(list(items, is('snoozed')), done) },
        ];
    }

    /** Ergebnis eines Laufs von Hand. Wer das im Profil ausgeschaltet hat, erfährt nur noch, was nicht geklappt hat. */
    function ran(r, open) {
        if (!r.message || r.ok && document.body.dataset.quietRuns === '1') return;
        window.bastionToast(r.message, r.ok ? { bad: 'error', warn: 'warn', unknown: 'warn' }[r.extra?.status] || 'ok' : 'error', 8000, open && r.ok ? { action: { text: bastionSay('Verlauf öffnen'), run: open } } : {});
    }
    Object.assign(C, { state, alarm, alarmMenu: menu, alarmBulk: bulk, alarmMark: mark, ran, AlarmIcons: Path });
})();
