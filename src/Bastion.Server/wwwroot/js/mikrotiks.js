// Bastion RMM – alle MikroTik-Router (ab 0.83.0): Übersicht, Aufträge in Wellen, Vorlagen, Funk und neue Geräte.
(() => {
    'use strict';
    const root = document.querySelector('[data-mikrotiks]');
    if (!root) return;
    const { el, button, iconButton, call, copy, field, check, input, select, finder } = window.bastionDom, { raw, cell, time, badge, form, poster, waves, asks, runs, RunHeads, pages } = window.bastionNet;
    const $ = s => document.querySelector(s), flag = k => root.dataset[k] === '1', post = poster(''), customers = JSON.parse($('[data-mta-customers]').textContent);
    const Pen = 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Play = 'M8 5l11 7-11 7z';
    let data = null;

    const link = (id, name, hash = '') => { const a = raw('a', null, name); a.href = `/network-devices/${id}/mikrotik${hash}`; return a; };
    const number = (v, text) => { const n = parseFloat(v), t = el('td', 'num', isNaN(n) ? '—' : text(n)); t.dataset.value = isNaN(n) ? '' : n; return t; };

    const say = r => { window.bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; };

    const orders = runs({
        runs: () => data.runs, title: r => r.kind === 'update' ? el('span', null, 'RouterOS aktualisieren') : raw('span', null, r.title), link, post, load: () => load(), one: 'Router', hidden: 'weitere Router darfst du nicht sehen',
        stop: 'Auftrag beenden? Router, die noch warten, bleiben, wie sie sind. Was gerade läuft, läuft zu Ende.',
    });
    const Views = {
        routers: { label: 'Router', items: () => data.routers, empty: 'Noch kein Router mit RouterOS. Lege ein Netzwerkgerät mit REST oder SSH an, oder richte einen neuen Router ein.', heads: ['Name', 'Kunde', 'RouterOS', 'Hinweise', 'Modell', 'Gesichert', 'CPU', 'Betriebszeit'], nums: ['CPU'], dates: ['Gesichert'], row: routerRow, bulk: routerBulk() },
        runs: { label: 'Aufträge', items: () => data.runs, empty: 'Noch keine Aufträge. Wähle unter „Router“ mehrere Geräte aus und aktualisiere sie in Wellen oder wende eine Vorlage an.', heads: RunHeads, dates: ['Erstellt', 'Beginn', 'Ende'], row: orders.row },
        templates: { label: 'Vorlagen', items: () => data.templates, empty: 'Noch keine Vorlagen. Eine Vorlage ist eine Liste von Befehlen mit Platzhaltern, die du auf viele Router anwendest.', heads: ['Name', 'Beschreibung', 'Fragt nach', 'Geändert', 'Von', ''], dates: ['Geändert'], buttons: () => [button('Neue Vorlage', 'small', newTemplate)], row: templateRow, bulk: { one: 'Vorlage', many: 'Vorlagen', remove: t => post('TemplateDelete', form({ id: t.id })), done: () => load() } },
        radio: { label: 'Funk', items: () => data.radios, text: 'Router am selben Standort, die auf demselben Kanal senden, bremsen sich gegenseitig aus.', empty: 'Keiner der Router hat WLAN.', heads: ['Router', 'Schnittstelle', 'SSID', 'Kanal', 'Breite', 'Sendeleistung', 'Rauschen', 'Geräte', 'Hinweise'], nums: ['Geräte'], row: radioRow },
        clients: { label: 'WLAN-Geräte', items: () => data.clients, empty: 'Gerade ist kein Gerät im WLAN angemeldet.', heads: ['Gerät', 'Adresse', 'MAC-Adresse', 'Router', 'Schnittstelle', 'Signal', 'Rate aus', 'Rate ein', 'Seit'], row: clientRow },
        found: { label: 'Neue Geräte', items: () => data.found, text: 'MikroTik-Geräte, die einer der Router in seinem Netz sieht und die noch nicht in Bastion stehen.', empty: 'Keine weiteren MikroTik-Geräte gefunden.', heads: ['Name', 'Modell', 'RouterOS', 'Adresse', 'MAC-Adresse', 'Gefunden von', 'Anschluss', ''], row: foundRow },
    };

    // ---- Router ----
    function routerRow(r, picks) {
        const notes = [];
        if (r.pending === 'waiting') notes.push(badge('Nach Änderung nicht erreichbar', 'bad'));
        if (r.pending === 'undone') notes.push(badge('Änderung zurückgenommen', 'bad'));
        if (r.open.length) { const b = badge('Unverschlüsselte Dienste', 'warn'); b.dataset.tip = r.open.join(', '); notes.push(b); }
        if (r.backupProblem) { const b = badge('Sicherung geht nicht', 'warn'); b.dataset.tip = r.backupProblem; notes.push(b); }
        const version = el('td', null, raw('span', null, r.version || '—'), ' ', r.outdated === true && badge(`${r.latest} verfügbar`, 'warn'), r.outdated === false && badge('Aktuell', 'ok'), r.firmware && ' ', r.firmware && badge('Firmware älter', 'warn'));
        const host = el('td', 'host', el('span', 'map-dot mta-dot' + (r.online ? ' on' : '')), ' ', link(r.id, r.name), raw('small', 'muted block mono', r.host));
        host.firstChild.dataset.tip = r.online ? 'Erreichbar' : 'Nicht erreichbar';
        const tr = el('tr', null, picks.cell(r.id, r.name, r), host, cell([r.customer, r.site].filter(Boolean).join(', ')), version, el('td', 'mta-notes', ...(notes.length ? notes : [el('span', 'muted', '—')])), cell(r.board, 'mt-cell'), r.backupOff ? el('td', 'muted', 'Aus') : time(r.backup), number(r.cpu, n => `${n} %`), cell(r.uptime));
        return tr;
    }
    function routerBulk() {
        return {
            one: 'Router', many: 'Router',
            actions: [
                ...(flag('manage') ? [{ label: 'RouterOS aktualisieren', when: l => l.every(r => r.manage), run: l => order('update', l) }] : []),
                ...(flag('command') ? [{ label: 'Vorlage anwenden', when: l => l.every(r => r.command), run: l => order('script', l) }] : []),
                ...(flag('backup') ? [{ label: 'Sichern', when: l => l.every(r => r.save), run: async l => { let bad = 0; for (const r of l) { const a = await post('Backup', form({ id: r.id })); if (!a.ok) { bad++; window.bastionToast(`${r.name}: ${a.message}`, 'error'); } } if (!bad) window.bastionToast('Gesichert.', 'ok'); load(); } }] : []),
            ],
        };
    }
    /** Auftrag an mehrere Router. */
    function order(kind, list, template) {
        const update = kind === 'update', w = window.bastionDialog(update ? 'RouterOS aktualisieren' : 'Vorlage anwenden', 'wide');
        const plan = waves(list.length, 'Router in der ersten Welle'), names = raw('p', 'muted', list.map(r => r.name).join(', '));
        const firmware = check('Danach auch die Firmware des Geräts aktualisieren', true, null, 'Braucht einen zweiten Neustart'), guard = check('Zurücknehmen, wenn ein Router danach nicht erreichbar ist', true, null, 'Er lädt dann nach 5 Minuten die Sicherung von vorher und startet neu.');
        const box = el('div', 'mt-form'), pick = select(data.templates.map(t => [t.id, t.name]), template?.id ?? data.templates[0]?.id), preview = raw('pre', 'mt-output mta-preview');
        let asked = null;
        pick.translate = false; pick.dataset.search = '';
        for (const [i, t] of data.templates.entries()) pick.options[i].dataset.find = t.description ?? '';
        w.content.append(names);
        if (!update) {
            if (!data.templates.length) { w.content.append(el('p', null, 'Lege zuerst unter „Vorlagen“ eine an.')); w.ok.remove(); w.cancel.textContent = 'Schließen'; return; }
            const draw = () => { const t = data.templates.find(t => t.id === pick.value); asked = asks(t.asked); box.replaceChildren(...asked.nodes); preview.textContent = t.script; };
            pick.addEventListener('change', draw); draw();
            w.content.append(field('Vorlage', pick), box, preview, guard);
        }
        w.content.append(...plan.nodes);
        if (update) w.content.append(firmware, el('p', 'muted fine', 'Bastion sichert jeden Router vorher vollständig. Während des Neustarts ist alles dahinter ohne Netz, meist zwei bis fünf Minuten.'));
        w.ok.textContent = 'Starten'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true;
            const r = await post('Run', { Kind: kind, Ids: list.map(r => r.id), Template: update ? null : pick.value, Values: asked?.read() ?? {}, Guard: guard.input.checked, Firmware: firmware.input.checked, ...plan.read() });
            w.ok.disabled = false;
            if (say(r)) { w.d.close(); show('runs'); load(); }
        });
    }

    // ---- Vorlagen ----
    function templateRow(t, picks) {
        const tr = el('tr', null, picks.cell(t.id, t.name, t), raw('td', 'host', t.name), cell(t.description, 'mt-cell'), cell(t.asked.join(', '), 'mt-cell'), time(t.at), cell(t.by),
            el('td', 'live-actions', iconButton(Play, 'Auf Router anwenden', () => choose(t)), iconButton(Pen, 'Ändern', () => editTemplate(t)), iconButton(Trash, 'Löschen', async () => { if (await window.bastionConfirm(`Vorlage „${t.name}“ löschen?`, { danger: true, ok: 'Löschen' }) && say(await post('TemplateDelete', form({ id: t.id })))) load(); })));
        return tr;
    }
    function choose(t) {
        const list = data.routers.filter(r => r.command), w = window.bastionDialog('Auf welche Router?'), boxes = list.map(r => { const c = check(r.name, false); c.translate = false; return c; });
        w.content.append(check('Alle', false, on => boxes.forEach(b => { b.input.checked = on; })), el('div', 'mta-pick', ...boxes)); w.ok.textContent = 'Weiter'; w.ok.type = 'submit';
        w.ok.addEventListener('click', () => { const chosen = list.filter((_, i) => boxes[i].input.checked); if (!chosen.length) { window.bastionToast('Bitte mindestens einen Router wählen.', 'info'); return; } w.d.close(); order('script', chosen, t); });
    }
    function editTemplate(t, from) {
        const w = window.bastionDialog(t ? 'Vorlage ändern' : 'Neue Vorlage', 'wide'), name = input(t?.name ?? from?.name ?? '', { max: 100 }), about = input(t?.description ?? from?.description ?? '', { max: 500 }), script = input(t?.script ?? from?.script ?? '', { lines: 14, mono: true });
        script.dataset.noDraft = '';
        const holders = el('p', 'muted fine', 'Platzhalter setzt Bastion je Router ein:', ' ', ...data.holders.flatMap(h => { const b = button(`{{${h}}}`, 'secondary small', () => { script.setRangeText(`{{${h}}}`, script.selectionStart, script.selectionEnd, 'end'); script.focus(); }); b.translate = false; return [b, ' ']; }), el('br'), 'Jeder andere Name, etwa {{WLAN-Kennwort}}, wird beim Anwenden abgefragt. So stehen keine Kennwörter in der Vorlage. Setze Platzhalter in Anführungszeichen.');
        w.content.append(field('Name', name), field('Beschreibung', about), field('Befehle', script, 'Wie in der Konsole von RouterOS'), holders);
        w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => { w.ok.disabled = true; const r = await post('Template', { Id: t?.id ?? null, Name: name.value, Description: about.value, Script: script.value }); w.ok.disabled = false; if (say(r)) { w.d.close(); load(); } });
    }
    function newTemplate() {
        const w = window.bastionDialog('Neue Vorlage'); w.ok.remove();
        const go = from => { w.d.close(); editTemplate(null, from); };
        const list = el('div', 'mta-samples', ...[{ name: 'Leer', description: 'Eigene Befehle' }, ...data.samples].map((s, i) => { const b = el('button', 'mta-sample', el('strong', null, bastionSay(s.name)), el('small', 'muted', bastionSay(s.description))); b.type = 'button'; b.addEventListener('click', () => go(i ? { ...s, name: bastionSay(s.name), description: bastionSay(s.description) } : null)); return b; })), find = finder(list);
        w.content.append(find.box, list); find.box.control.focus();
    }

    // ---- Funk ----
    const signalOf = v => parseInt(v, 10), first = c => parseInt(c, 10) || null;
    function radioRow(r) {
        const near = data.radios.filter(o => o !== r && !o.off && !r.off && r.site && o.site === r.site && o.id !== r.id && first(o.channel) && first(o.channel) === first(r.channel)), notes = [];
        if (near.length) { const b = badge('Gleicher Kanal', 'warn'); b.dataset.tip = [...new Set(near.map(o => o.router))].join(', '); notes.push(b); }
        const f = first(r.channel);
        if (f > 2400 && f < 2500 && ![2412, 2437, 2462].includes(f)) { const b = badge('Überlappender Kanal', 'warn'); b.dataset.tip = 'Bei 2,4 GHz überlappen sich nur die Kanäle 1, 6 und 11 nicht.'; notes.push(b); }
        if (parseInt(r.noise, 10) > -85) notes.push(badge('Starkes Rauschen', 'warn'));
        const weak = data.clients.filter(c => c.id === r.id && c.radio === r.name && signalOf(c.signal) < -75).length;
        if (weak) notes.push(badge(`${weak} ${bastionSay('mit schwachem Signal')}`, 'warn'));
        return el('tr', r.off ? 'mt-off' : null, el('td', 'host', link(r.id, r.router)), cell(r.name), cell(r.ssid), cell(r.channel), cell(r.width), cell(r.power), cell(r.noise), number(r.clients, n => String(n)), el('td', 'mta-notes', r.off ? badge('Aus') : null, ...notes, !r.off && !notes.length && el('span', 'muted', '—')));
    }
    function clientRow(c) {
        const s = signalOf(c.signal), signal = el('td', null, isNaN(s) ? '—' : badge(`${s} dBm`, s >= -65 ? 'ok' : s >= -75 ? '' : 'warn')); signal.dataset.value = isNaN(s) ? -999 : s;
        return el('tr', null, cell(c.name, 'host'), cell(c.ip, 'mono'), cell(c.mac, 'mono'), el('td', null, link(c.id, c.router)), cell(c.radio), signal, cell(c.down), cell(c.up), cell(c.since));
    }

    // ---- Neue Geräte ----
    function foundRow(n) { return el('tr', null, cell(n.name, 'host'), cell(n.board), cell(n.version), cell(n.address, 'mono'), cell(n.mac, 'mono'), el('td', null, link(n.id, n.over, '#neighbors')), cell(n.port), el('td', 'live-actions', flag('adopt') && button('Einrichten', 'small', () => adopt(n)))); }
    function adopt(n = {}) {
        if (!customers.length) { window.bastionToast('Lege zuerst einen Kunden an.', 'info'); return; }
        const w = window.bastionDialog('Router einrichten', 'wide'), host = input(n.address ?? '192.168.88.1'), user = input('admin'), password = input('', { type: 'password' }), port = input('22', { type: 'number' }), name = input(n.name && n.name !== 'MikroTik' ? n.name : '', { max: 100 });
        const customer = select(customers.map(c => [c.id, c.name]), n.customerId ?? customers[0].id), site = select([]), monitor = select([]), manage = check('Bastion darf auch ändern', true, null, 'Sonst bekommt der neue Benutzer am Router nur Leserechte.'), harden = check('Unsichere Dienste ausschalten', true, null, 'Telnet, FTP, die Weboberfläche ohne Verschlüsselung und die alte API. WinBox und SSH bleiben.'), rename = check('Diesen Namen auch am Router eintragen', true), error = el('p', 'connect-warn');
        for (const s of [customer, site, monitor]) s.translate = false; password.autocomplete = 'new-password'; error.hidden = true;
        const fill = () => { const c = customers.find(c => c.id === customer.value); site.replaceChildren(new Option('—', ''), ...c.sites.map(s => new Option(s.name, s.id))); monitor.replaceChildren(...c.monitors.map(m => new Option(`${m.name} (${m.site})${m.note ? `, ${bastionSay(m.note)}` : ''}`, m.id))); };
        customer.addEventListener('change', fill); fill();
        if (n.siteId) site.value = n.siteId; if (n.monitorId) monitor.value = n.monitorId;
        w.content.append(el('p', 'muted', 'Bastion meldet sich einmal mit dem bisherigen Benutzer an, legt am Router einen eigenen mit zufälligem Kennwort an, schaltet REST mit Zertifikat ein und nimmt das Gerät auf. Das bisherige Kennwort speichert Bastion nicht.'),
            el('div', 'mt-form', field('Name', name), field('Adresse', host), field('SSH-Port', port), field('Benutzer', user, 'Ab Werk „admin“'), field('Kennwort', password, 'Ab Werk leer oder auf dem Aufkleber'), field('Kunde', customer), field('Standort', site), field('Überwacht von', monitor, 'Ein Gerät im selben Netz')), manage, harden, rename, error);
        w.ok.textContent = 'Einrichten'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const missing = !name.value.trim() ? 'Bitte einen Namen angeben.' : !monitor.value ? 'Bitte ein Überwachungsgerät dieses Kunden wählen.' : null;
            if (missing) { error.hidden = false; error.textContent = missing; return; }
            w.ok.disabled = w.cancel.disabled = true; w.ok.textContent = 'Wird eingerichtet …'; error.hidden = true;
            const r = await post('Adopt', { Host: host.value, User: user.value, Password: password.value, Port: +port.value || 22, Customer: customer.value, Site: site.value || null, Monitor: monitor.value, Name: name.value.trim(), NewName: rename.input.checked ? name.value.trim() : null, Manage: manage.input.checked, Harden: harden.input.checked });
            w.ok.disabled = w.cancel.disabled = false; w.ok.textContent = 'Einrichten';
            if (r.ok) { w.d.close(); window.bastionToast(r.message, 'ok'); location.href = r.extra.href; } else { error.hidden = false; error.textContent = r.message; }
        });
    }
    /** Dieselbe Einrichtung zum Einfügen am Router, wenn Bastion noch nicht herankommt. */
    async function commands() {
        const w = window.bastionDialog('Befehle für einen eigenen Benutzer', 'wide'), pre = raw('pre', 'mt-output'), info = el('p', 'muted'), manage = check('Bastion darf auch ändern', true, () => draw()), harden = check('Unsichere Dienste ausschalten', false, () => draw());
        const draw = async () => { const r = await post('Commands', form({ manage: manage.input.checked, harden: harden.input.checked })); if (!r.ok) { say(r); return; } pre.textContent = r.text; info.replaceChildren(el('span', null, 'Benutzer:'), ' ', raw('strong', null, r.user), ' · ', el('span', null, 'Kennwort:'), ' ', raw('strong', 'mono', r.password), ' ', iconButton('M9 9h11v11H9zM5 15H4V4h11v1', 'Kennwort kopieren', () => copy(r.password), 'small')); };
        w.d.dataset.noDirty = '';
        w.content.append(el('p', null, 'Im Terminal von WinBox oder über SSH einfügen. Danach trägst du Benutzer und Kennwort beim Netzwerkgerät unter SSH und REST ein. Bastion speichert dieses Kennwort hier nicht.'), manage, harden, info, pre);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Kopieren'; w.ok.addEventListener('click', () => copy(pre.textContent));
        draw();
    }

    // ---- Seite ----
    const { load, show } = pages({
        key: 'mta', views: Views, start: 'routers', drawn: orders.refresh,
        async load() { data = await call('?handler=Data'); return data.runs.some(r => ['running', 'waiting'].includes(r.state)); },
    });
    if (flag('adopt')) $('[data-mta-head]').append(button('Befehle für den Router', 'secondary', commands), button('Router einrichten', '', () => adopt()));
})();
