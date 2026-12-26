// Regelmäßige Wartungsfenster (ab 0.83.0). Ein Knopf mit data-maint-windows="device:<Kennung>" öffnet die Liste.
(() => {
    'use strict';
    const { el, button, iconButton, call, field, input, select, check } = window.bastionDom;
    const Pen = 'M4 20h4L19 9l-4-4L4 16z', Bin = 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13';
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'];
    const Lengths = [[15, '15 Minuten'], [30, '30 Minuten'], [60, '1 Stunde'], [120, '2 Stunden'], [180, '3 Stunden'], [240, '4 Stunden'], [480, '8 Stunden'], [720, '12 Stunden'], [1440, '24 Stunden']];

    async function open(kind, id) {
        const url = handler => `/maintenance-windows?${handler ? `handler=${handler}&` : ''}kind=${kind}&id=${id}`;
        let data;
        try { data = await call(url()); } catch (e) { bastionToast(e.message, 'error'); return; }
        const box = bastionDialog('Regelmäßige Wartungsfenster', 'wide');
        box.cancel.textContent = 'Schließen';
        box.ok.textContent = 'Neues Fenster';
        box.ok.addEventListener('click', () => edit());
        const send = async (handler, values) => {
            try {
                const r = await call(url(handler), values);
                if (!r.ok) { bastionToast(r.message, 'error'); return false; }
                data = r; draw(); if (r.message) bastionToast(r.message, 'ok');
                return true;
            } catch (e) { bastionToast(e.message, 'error'); return false; }
        };

        function draw() {
            const note = el('p', 'muted', 'Zu diesen Zeiten geht der Wartungsmodus von selbst an und wieder aus. In dieser Zeit gibt es keine Alarme, zum Beispiel bei einem geplanten Neustart.');
            const list = el('div', 'mw-list');
            for (const w of data.rows) {
                const says = [w.text, w.running ? 'läuft gerade' : w.next ? `nächstes Mal ${w.next}` : 'ausgeschaltet', w.from && `gilt über ${w.from}`].filter(Boolean).map(t => bastionSay(t)).join(' · ');
                const name = el('strong', null, w.name); name.translate = false;
                const row = el('div', 'mw-row', el('span', null, name, el('small', 'muted', says)));
                if (!w.from) {
                    const on = el('label', 'asg-switch', el('input'), el('span', 'asg-switch-track')), tick = on.firstChild;
                    tick.type = 'checkbox'; tick.checked = w.enabled; tick.setAttribute('aria-label', 'Eingeschaltet');
                    tick.addEventListener('change', async () => { if (!await send('Toggle', { window: w.id, on: tick.checked })) tick.checked = !tick.checked; });
                    row.append(on, iconButton(Pen, 'Bearbeiten', () => edit(w)), iconButton(Bin, 'Löschen', async () => {
                        if (await bastionConfirm('Der Wartungsmodus geht dann nicht mehr von selbst an.', { title: `„${w.name}“ löschen?`, ok: 'Löschen', danger: true })) send('Delete', { window: w.id });
                    }, 'danger'));
                }
                list.append(row);
            }
            if (!data.rows.length) list.append(el('p', 'empty flat', 'Noch kein Wartungsfenster.'));
            box.content.replaceChildren(note, list, el('p', 'muted fine', `Uhrzeiten gelten in der Zeitzone ${data.zone}.`));
        }

        function edit(w) {
            const f = bastionDialog(w ? 'Wartungsfenster ändern' : 'Neues Wartungsfenster');
            const name = input(w?.name ?? '', { placeholder: 'z. B. Nächtlicher Neustart' }), start = input(w?.start ?? '03:00', { type: 'time' });
            name.maxLength = 100; name.required = start.required = true;
            const lengths = Lengths.some(([m]) => m === (w?.minutes ?? 60)) ? Lengths : [...Lengths, [w.minutes, `${w.minutes} Minuten`]].sort((a, b) => a[0] - b[0]);
            const length = select(lengths, w?.minutes ?? 60), days = el('div', 'mw-days');
            const ticks = Days.map((d, i) => { const c = check(d, ((w?.days ?? 127) & 1 << i) !== 0); days.append(c); return c.input; });
            f.content.append(field('Name', name), field('Beginn', start, `Zeitzone ${data.zone}`), field('Dauer', length), el('div', 'field', el('span', null, 'Wochentage'), days));
            f.ok.textContent = 'Speichern'; f.ok.type = 'submit';
            f.d.querySelector('form').addEventListener('submit', async () => {
                f.ok.disabled = true;
                const ok = await send('Save', { window: w?.id, name: name.value, start: start.value, minutes: length.value, days: ticks.reduce((n, t, i) => n | (t.checked ? 1 << i : 0), 0) });
                f.ok.disabled = false;
                if (ok) f.d.close();
            });
            name.focus();
        }
        draw();
    }

    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-maint-windows]');
        if (!b) return;
        b.closest('dialog')?.close();
        const [kind, id] = b.dataset.maintWindows.split(':');
        open(kind, id);
    });
})();
