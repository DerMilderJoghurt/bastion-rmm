// Bastion RMM – Platzwarnungen des Veeam Agent für Windows ansehen und ändern (ab 0.74.0), an einem Gerät oder für mehrere auf einmal aus dem Inventar.
(() => {
    'use strict';
    const { el, button, field, select, input } = window.bastionDom, { send, later, notice, each } = window.bastionAreas;
    const Area = 'sys.veeam', Keep = '', Default = 'default', Own = 'own', Off = 'off', Usual = 10;
    // Einen echten Schalter hat Veeam für das Ziel nicht, 1 % ist die kleinste Grenze.
    const target = r => r.percent === undefined || r.percent === null ? Default : r.percent <= 1 ? Off : Own;

    /** targets = [{ ctx, row }]. Bei mehreren Geräten steht überall „Nicht ändern“. */
    function dialog(targets, done) {
        const many = targets.length > 1, { ctx, row } = targets[0], keep = many ? [[Keep, 'Nicht ändern']] : [];
        const w = window.bastionDialog(many ? `Veeam-Platzwarnungen für ${targets.length} Geräte` : `Veeam-Platzwarnungen auf ${ctx.name}`, 'backup-dialog');
        const limit = select([...keep, [Default, `Vorgabe von Veeam (unter ${Usual} % frei)`], [Own, 'Eigene Grenze'], [Off, 'Praktisch aus (unter 1 % frei)']], many ? Keep : target(row));
        const percent = input(!many && target(row) === Own ? String(row.percent) : String(Usual), { max: 2 });
        const disks = select([...keep, ['on', 'An'], ['off', 'Aus']], many ? Keep : row.quiet === 1 ? 'off' : 'on');
        percent.type = 'number'; percent.min = 1; percent.max = 99; percent.step = 1;
        const share = field('Warnen, wenn weniger Prozent frei sind als', percent), hint = el('p', 'muted fine', 'Einen Ausschalter hat Veeam für diese Warnung nicht. Bei 1 % kommt sie erst, wenn das Ziel so gut wie voll ist.');
        const show = () => { share.hidden = limit.value !== Own; hint.hidden = limit.value !== Off; };
        limit.addEventListener('change', show); show();
        w.content.append(...[
            many && el('p', 'muted fine', targets.map(t => t.ctx.name).join(', ')),
            many ? notice('info-box', 'Bastion ändert nur, was du hier auswählst. Geräte, die offline sind, bekommen die Änderung beim nächsten Verbinden.') : !ctx.online && later(ctx),
            field('Sicherungsziel fast voll', limit), share, hint, field('Wenig Platz auf einem gesicherten Laufwerk', disks, 'Veeam warnt unter 2 GB. Ausgeschaltet steht es nur noch als Information im Protokoll. Reicht der Platz für die Schattenkopie nicht, schlägt die Sicherung trotzdem fehl.'),
            notice('info-box', 'Danach startet der Agent den Dienst von Veeam neu. Läuft gerade eine Sicherung, wartet er, bis sie fertig ist.'),
        ].filter(Boolean));
        w.ok.textContent = many ? 'Für alle ändern' : 'Speichern';
        w.ok.addEventListener('click', async () => {
            const value = limit.value === Own ? Number(percent.value) : limit.value === Off ? 1 : null;
            if (limit.value === Own && !(Number.isInteger(value) && value >= 1 && value <= 99)) { window.bastionToast('Möglich sind 1 bis 99 Prozent.', 'error'); percent.focus(); return; }
            const order = { target: limit.value !== Keep && (many || value !== (row.percent ?? null)), percent: value, disks: disks.value === Keep || !many && (disks.value === 'off') === (row.quiet === 1) ? null : disks.value === 'on' };
            if (!order.target && order.disks === null) { window.bastionToast('Du hast nichts geändert.', 'info'); return; }
            const text = w.ok.textContent;
            w.ok.disabled = true; w.ok.textContent = 'Wird ausgeführt …';
            if (many) { await each(targets, Area, order, n => { w.ok.textContent = `${n} von ${targets.length} …`; }); w.d.close(); done?.(); return; }
            const r = await send(ctx, Area, 'save', order);
            w.ok.disabled = false; w.ok.textContent = text;
            if (r.ok) w.d.close();
        });
    }

    function view() {
        const box = el('div', 'power-view');
        return { box, set(data, ctx) {
            const r = data[0], line = (name, hint, value, tone) => el('tr', null, el('th', null, name, el('small', 'muted', hint)), el('td', null, el('span', 'badge ' + tone, bastionSay(value))));
            box.replaceChildren(...[el('div', 'power-head', el('div', null, el('span', 'muted fine', 'Programm'), el('strong', null, [r.title, r.version].filter(Boolean).join(' '))),
                ctx.can('save') && el('div', 'power-buttons', button('Ändern …', 'small', () => dialog([{ ctx, row: r }])))),
            el('section', 'power-card', el('h3', null, 'Wann Veeam selbst vor wenig Platz warnt'), el('table', 'power-table veeam-table', el('tbody', null,
                line('Sicherungsziel fast voll', 'Platz auf dem Laufwerk oder der Freigabe, wohin gesichert wird', r.target, target(r) === Off ? 'warn' : ''),
                line('Wenig Platz auf einem gesicherten Laufwerk', 'Veeam warnt unter 2 GB', r.disks, r.quiet === 1 ? 'warn' : 'ok')))),
            r.note && notice('info-box', bastionSay(r.note))].filter(Boolean));
        } };
    }

    window.bastionAreas.add(Area, {
        view,
        row: (r, ctx) => ctx.can('save') ? [{ key: 'edit', label: 'Ändern …', run: () => dialog([{ ctx, row: r }]) }] : [],
        bulk: ctx => ctx.can('save') ? { one: 'Gerät', many: 'Geräte', name: r => r.title, locked: () => false, actions: [{ label: 'Platzwarnungen ändern …', run: (list, done) => dialog(list, done) }] } : null,
    });
})();
