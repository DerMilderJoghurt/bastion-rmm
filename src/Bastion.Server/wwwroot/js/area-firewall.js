// Bastion RMM – gesicherte Einstellungen von OPNsense und pfSense (ab 0.81.0), im Bereich „Änderungen an der Konfiguration“.
(() => {
    'use strict';
    const { el, button, iconButton, call, check } = window.bastionDom, { notice, format } = window.bastionAreas;
    const Area = 'opn.backup', Down = 'M12 3v12M7 10l5 5 5-5M4 21h16', Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3';
    const what = r => `${r.title || 'Stand'} vom ${format('date', r.changed || r.at)}`;

    function dialog(ctx) {
        const base = `/devices/${ctx.id}?handler=ConfigBackup`;
        const w = window.bastionDialog(`Gesicherte Einstellungen von ${ctx.name}`, 'wide config-backups');
        const table = el('table', 'devices'), body = el('tbody'), note = el('p', 'muted fine'), none = el('p', 'muted', 'Noch nichts gesichert.');
        const heads = ['Änderung', 'Benutzer', 'Geändert', 'Gesichert', 'Gesichert von', 'Version', 'Größe'];
        table.dataset.cols = 'config-backups';
        table.append(el('thead', null, el('tr', null, el('th', 'sel'), ...heads.map((h, i) => el('th', i === 6 ? 'num' : null, bastionSay(h))), el('th', 'live-actions'))), body);
        table.tHead.rows[0].lastChild.dataset.filter = 'off';
        const wrap = el('div', 'table-scroll', table), automatic = check('Nach jeder Änderung von selbst sichern', true);
        let rows = [];
        const post = (what, values) => call(base + what, values).catch(e => ({ ok: false, message: e.message })), forget = r => post('Delete', { backup: r.id });
        const bulk = window.bastionBulk(table, { one: 'Sicherung', many: 'Sicherungen', text: 'Die Sicherungen sind danach endgültig weg.', remove: forget, done: () => load() });
        const line = r => el('tr', null, bulk.cell(r.id, what(r), r), el('td', null, r.title || '—'), el('td', null, r.account || '—'), el('td', 'nowrap', format('date', r.changed) || '—'), el('td', 'nowrap', format('date', r.at)),
            el('td', null, r.by || 'Bastion'), el('td', 'fine', r.version || '—'), el('td', 'num', format('bytes', r.size)),
            el('td', 'live-actions', iconButton(Down, 'Herunterladen', () => { location.href = `${base}File&backup=${r.id}`; }), iconButton(Trash, 'Löschen', async () => {
                if (!await window.bastionConfirm(`„${what(r)}“ löschen? Die Sicherung ist danach endgültig weg.`, { ok: 'Löschen', danger: true })) return;
                const a = await forget(r);
                if (a.ok) load(); else window.bastionToast(a.message, 'error');
            })));
        const filter = window.bastionFilter.attach(table, { items: () => rows, row: line, change: () => draw() });
        function draw() { body.replaceChildren(...filter.apply(rows).map(line)); wrap.hidden = !rows.length; none.hidden = !!rows.length; bulk.sync(); }
        async function load() {
            let r;
            try { r = await call(`${base}s`); } catch (e) { r = { ok: false, message: e.message }; }
            if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
            rows = r.rows; automatic.input.checked = r.automatic;
            note.textContent = `${bastionSay(`Bastion behält die letzten ${r.keep} Stände.`)} ${bastionSay(document.querySelector(`a[href="/devices/${ctx.id}/opnsense"]`) ? 'Vergleichen und zurückspielen kannst du sie auf der Seite „OPNsense“ dieser Firewall.' : 'Zurückspielen geht an der Firewall selbst unter „System“, „Konfiguration“, „Sicherungen“.')}`;
            draw();
        }
        automatic.input.addEventListener('change', async () => {
            const a = await post('Automatic', { on: automatic.input.checked });
            if (!a.ok) { automatic.input.checked = !automatic.input.checked; window.bastionToast(a.message, 'error'); }
        });
        w.content.append(notice('info-box', 'Die Dateien enthalten Kennwörter und private Schlüssel der Firewall. Bastion speichert sie verschlüsselt, heruntergeladen sind sie es nicht mehr.'), automatic, wrap, none, note);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Jetzt sichern';
        w.ok.disabled = !ctx.online; if (!ctx.online) w.ok.title = 'Das Gerät ist offline.';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true; w.ok.textContent = 'Wird gesichert …';
            const a = await post('', {});
            w.ok.disabled = false; w.ok.textContent = 'Jetzt sichern';
            window.bastionToast(a.message, a.ok ? 'ok' : 'error');
            if (a.ok) load();
        });
        load();
    }

    window.bastionAreas.add(Area, { extra: ctx => ctx.can('config') ? [{ label: 'Gesicherte Einstellungen …', run: () => dialog(ctx) }] : [] });
})();
