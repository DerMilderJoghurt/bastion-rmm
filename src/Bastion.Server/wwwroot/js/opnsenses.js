// Bastion RMM – alle OPNsense-Firewalls (ab 0.85.0): Übersicht, Updates in Wellen und Vorlagen.
(() => {
    'use strict';
    const root = document.querySelector('[data-opnsenses]');
    if (!root) return;
    const { el, button, iconButton, call, field, check, input, select } = window.bastionDom, { raw, cell, time, badge, form, poster, waves, asks, shelf, runs, RunHeads, pages } = window.bastionNet;
    const flag = k => root.dataset[k] === '1', post = poster('');
    const Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3';
    let data = null;

    const link = (id, name, hash = '') => { const a = raw('a', null, name); a.href = `/devices/${id}/opnsense${hash}`; return a; };
    const say = r => { window.bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; };
    const hinted = (text, cls, tip) => { const b = badge(text, cls); if (tip) b.dataset.tip = tip; return b; };

    const orders = runs({
        runs: () => data.runs, title: r => r.kind === 'update' ? el('span', null, r.title) : raw('span', null, r.title), link, post, load: () => load(), one: 'Firewall', hidden: 'weitere Firewalls darfst du nicht sehen',
        stop: 'Auftrag beenden? Firewalls, die noch warten, bleiben, wie sie sind. Was gerade läuft, läuft zu Ende.',
    });
    const usable = () => data.templates.filter(t => !t.gone), templates = shelf({ post, load: () => load(), tip: 'Auf Firewalls anwenden', apply: t => choose(t), edit: (t, from) => editTemplate(t, from) });
    const Views = {
        firewalls: { label: 'Firewalls', items: () => data.firewalls, empty: 'Noch keine Firewall. Installiere den Agent auf einer OPNsense ab Version 24.7.', heads: ['Name', 'Kunde', 'Version', 'Hinweise', 'Regeln', 'VPN', 'Gesichert', 'Gelesen'], nums: ['Regeln'], dates: ['Gesichert', 'Gelesen'], row: firewallRow, bulk: firewallBulk() },
        runs: { label: 'Aufträge', items: () => data.runs, empty: 'Noch keine Aufträge. Wähle unter „Firewalls“ mehrere aus und aktualisiere sie in Wellen oder wende eine Vorlage an.', heads: RunHeads, dates: ['Erstellt', 'Beginn', 'Ende'], row: orders.row },
        templates: { label: 'Vorlagen', items: () => data.templates, count: () => usable().length, text: 'Regeln, Aliase und andere Einträge, die du auf viele Firewalls anwendest. Gibt es einen Eintrag dort schon, wird er geändert statt doppelt angelegt.', empty: 'Noch keine Vorlagen. Leg unter „Neue Vorlage“ eine an, oder markiere bei einer Firewall Einträge und wähle „Als Vorlage speichern“.', heads: ['Name', 'Beschreibung', 'Einträge', 'Fragt nach', 'Herkunft', 'Geändert', 'Von', ''], nums: ['Einträge'], dates: ['Geändert'], buttons: () => [button('Neue Vorlage', 'small', () => templates.start(usable(), 'Eigene Einträge'))], row: templateRow, bulk: templates.bulk },
    };

    // ---- Firewalls ----
    function firewallRow(f, picks) {
        const notes = [];
        if (f.pending === 'waiting') notes.push(badge('Änderung wartet auf Bestätigung', 'warn'));
        if (f.pending === 'running') notes.push(badge('Wird geändert', 'info'));
        if (f.pending === 'undone') notes.push(badge('Änderung zurückgenommen', 'bad'));
        if (f.pending === 'broken') notes.push(badge('Änderung ging schief', 'bad'));
        if (f.down.length) notes.push(hinted('Gateway ausgefallen', 'bad', f.down.join(', ')));
        if (f.problem) notes.push(hinted('Lesen geht nicht', 'warn', f.problem));
        if (f.legacy) notes.push(hinted('Alte Regeln', '', `${f.legacy} ${bastionSay('stammen aus der alten Ansicht der OPNsense')}`));
        const version = el('td', null, raw('span', null, f.version || '—'), ' ', f.updates > 0 ? badge(`${f.updates} ${bastionSay('Updates')}`, 'warn') : f.updates === 0 && badge('Aktuell', 'ok'), f.major && ' ', f.major && badge(`${f.major} ${bastionSay('verfügbar')}`, 'info'));
        const host = el('td', 'host', el('span', 'map-dot mta-dot' + (f.online ? ' on' : '')), ' ', link(f.id, f.name)); host.firstChild.dataset.tip = f.online ? 'Online' : 'Offline';
        const rules = el('td', 'num', String(f.rules + f.legacy)); rules.dataset.value = f.rules + f.legacy;
        return el('tr', null, picks.cell(f.id, f.name, f), host, cell([f.customer, f.site].filter(Boolean).join(', ')), version, el('td', 'mta-notes', ...(notes.length ? notes : [el('span', 'muted', '—')])), rules, f.vpn ? el('td', null, `${f.connected} ${bastionSay('von')} ${f.vpn} ${bastionSay('verbunden')}`) : el('td', 'muted', '—'), f.backupOff && !f.backup ? el('td', 'muted', 'Aus') : time(f.backup), time(f.at));
    }
    function firewallBulk() {
        return {
            one: 'Firewall', many: 'Firewalls',
            actions: [
                ...(flag('update') ? [{ label: 'Aktualisieren', when: l => l.every(f => f.update), run: l => order('update', l) }] : []),
                ...(flag('manage') ? [{ label: 'Vorlage anwenden', when: l => l.every(f => f.manage), run: l => order('template', l) }] : []),
                ...(flag('backup') ? [{ label: 'Sichern', when: l => l.every(f => f.save), run: async l => { let bad = 0; for (const f of l) { const r = await call(`/devices/${f.id}?handler=ConfigBackup`, {}).catch(e => ({ ok: false, message: e.message })); if (!r.ok) { bad++; window.bastionToast(`${f.name}: ${r.message}`, 'error'); } } if (!bad) window.bastionToast('Gesichert.', 'ok'); load(); } }] : []),
            ],
        };
    }
    /** Auftrag an mehrere Firewalls. */
    function order(kind, list, template) {
        const update = kind === 'update', w = window.bastionDialog(update ? 'Firewalls aktualisieren' : 'Vorlage anwenden', 'wide'), plan = waves(list.length, 'Firewalls in der ersten Welle');
        const what = select([['', 'Alle Updates der jetzigen Hauptversion'], ['1', 'Nächste Hauptversion']], ''), box = el('div', 'mt-form'), pick = select(usable().map(t => [t.id, t.name]), template?.id ?? usable()[0]?.id), preview = el('div');
        let asked = null;
        pick.translate = false; pick.dataset.search = '';
        for (const [i, t] of usable().entries()) pick.options[i].dataset.find = t.description ?? '';
        w.content.append(raw('p', 'muted', list.map(f => f.name).join(', ')));
        if (update) w.content.append(field('Was', what, 'Die nächste Hauptversion geht erst, wenn alle Updates der jetzigen installiert sind'));
        else {
            if (!usable().length) { w.content.append(el('p', null, 'Lege zuerst unter „Vorlagen“ eine an.')); w.ok.remove(); w.cancel.textContent = 'Schließen'; return; }
            const draw = () => { const t = data.templates.find(t => t.id === pick.value); asked = asks(t.asked); box.replaceChildren(...asked.nodes); preview.replaceChildren(contents(t.items)); };
            pick.addEventListener('change', draw); draw();
            w.content.append(field('Vorlage', pick), box, preview);
        }
        w.content.append(...plan.nodes, el('p', 'muted fine', update ? 'Bastion sichert jede Firewall vorher. Beim Neustart ist alles dahinter ohne Netz, meist zwei bis fünf Minuten, bei einer Hauptversion länger. Danach prüft Bastion, ob die Updates wirklich installiert sind.' : 'Bastion sichert jede Firewall vorher. Lehnt sie einen Eintrag ab, gilt keiner. Ist sie danach nicht mehr erreichbar, nimmt sie alles von selbst zurück.'));
        w.ok.textContent = 'Starten'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true;
            const r = await post('Run', { Kind: kind, Ids: list.map(f => f.id), Template: update ? null : pick.value, Values: asked?.read() ?? {}, Major: what.value === '1', ...plan.read() });
            w.ok.disabled = false;
            if (say(r)) { w.d.close(); show('runs'); load(); }
        });
    }

    // ---- Vorlagen ----
    /** Was eine Vorlage anlegt, zum Lesen. */
    const contents = items => el('div', 'opn-items', ...items.map(i => el('details', null, el('summary', null, el('span', 'muted', i.label), ' ', raw('strong', null, i.name)), el('dl', 'facts right', ...i.values.flatMap(v => [el('dt', null, v.label), raw('dd', null, v.value.replaceAll('\n', ', '))])))));
    function templateRow(t, picks) {
        const count = el('td', 'num', String(t.items.length)); count.dataset.value = t.items.length; count.dataset.tip = t.items.map(i => i.name).join(', ');
        const tr = el('tr', t.gone ? 'mt-off' : null, t.gone ? picks.cell() : picks.cell(t.id, t.name, t), raw('td', 'host', t.name), cell(t.description, 'mt-cell'), count, cell(t.asked.join(', '), 'mt-cell'), templates.origin(t), time(t.at), cell(t.by), templates.actions(t));
        if (!t.gone && (!t.builtIn || t.changed)) { tr.dataset.share = 'opnsense:' + t.id; tr.dataset.name = t.name; }
        return tr;
    }
    function choose(t) {
        const list = data.firewalls.filter(f => f.manage), w = window.bastionDialog('Auf welche Firewalls?'), boxes = list.map(f => { const c = check(f.name, false); c.translate = false; return c; });
        w.content.append(check('Alle', false, on => boxes.forEach(b => { b.input.checked = on; })), el('div', 'mta-pick', ...boxes)); w.ok.textContent = 'Weiter'; w.ok.type = 'submit';
        w.ok.addEventListener('click', () => { const chosen = list.filter((_, i) => boxes[i].input.checked); if (!chosen.length) { window.bastionToast('Bitte mindestens eine Firewall wählen.', 'info'); return; } w.d.close(); order('template', chosen, t); });
    }
    /** Häufige Werte. Welche eine Firewall sonst kennt, meldet sie erst beim Anwenden. */
    const Common = { action: ['pass', 'block', 'reject'], direction: ['in', 'out', 'any'], ipprotocol: ['inet', 'inet6', 'inet46'], protocol: ['any', 'TCP', 'UDP', 'TCP/UDP', 'ICMP'], interface: ['wan', 'lan'], enabled: ['1', '0'], log: ['1', '0'], quick: ['1', '0'] };
    let lists = 0;
    function editTemplate(t, from) {
        const w = window.bastionDialog(t ? 'Vorlage ändern' : 'Neue Vorlage', 'wide'), start = t ?? from, name = input(start?.name ?? '', { max: 100 }), about = input(start?.description ?? '', { max: 500 }), box = el('div', 'opn-items'), items = [];
        const none = el('p', 'muted', 'Noch kein Eintrag. Wähle unten einen Bereich.'), sync = () => { none.hidden = items.length > 0; };
        /** fresh = gerade von Hand angelegt: Was leer bleibt, kommt nicht in die Vorlage. */
        function add(i, fresh) {
            const fields = i.values.map(v => {
                const c = input(v.value, v.value.includes('\n') || v.key === 'content' ? { lines: 4, mono: true } : {});
                if (fresh && Common[v.key] && c.matches('input')) { const l = el('datalist', null, ...Common[v.key].map(o => new Option(o, o))); l.id = `opn-common-${++lists}`; c.setAttribute('list', l.id); w.content.append(l); }
                return [v.key, v.label, c];
            });
            const one = { area: i.area, hidden: i.hidden, fields, fresh };
            const row = el('details', null, el('summary', null, el('span', 'muted', i.label), ' ', raw('strong', null, i.name), el('span', 'remote-spacer'), iconButton(Trash, 'Aus der Vorlage nehmen', () => { items.splice(items.indexOf(one), 1); row.remove(); sync(); }, 'small')), el('div', 'mt-form', ...fields.map(([, label, c]) => field(label, c))));
            items.push(one); box.append(row); sync();
            if (fresh) { row.open = true; row.scrollIntoView({ block: 'nearest' }); fields.find(([key]) => key !== 'enabled')?.[2].focus(); }
        }
        for (const i of start?.items ?? []) add(i, false);
        const area = select(data.areas.map(a => [a.key, `${bastionSay(a.group)}: ${bastionSay(a.label)}`]), 'rules');
        area.dataset.search = ''; area.translate = false; area.setAttribute('aria-label', 'Bereich'); area.dataset.noDraft = area.dataset.noDirty = '';
        const more = button('Eintrag hinzufügen', 'secondary', () => { const a = data.areas.find(a => a.key === area.value); add({ area: a.key, label: a.label, name: '', hidden: a.hidden, values: a.fields.map(f => ({ ...f, value: f.key === 'enabled' ? '1' : '' })) }, true); });
        const holders = el('p', 'muted fine', el('span', null, 'Trag Werte so ein, wie die OPNsense sie speichert, Ja und Nein sind 1 und 0. Leere Felder eines neuen Eintrags bleiben, wie die Firewall sie vorgibt.'), el('br'), el('span', null, 'Diese Platzhalter setzt Bastion je Firewall ein:'), ' ', raw('span', 'mono', data.holders.map(h => `{{${h}}}`).join(' ')), el('br'), el('span', null, 'Jeder andere Name, etwa {{WLAN-Netz}}, wird beim Anwenden abgefragt. So stehen keine Kennwörter in der Vorlage.'));
        w.content.append(field('Name', name), field('Beschreibung', about), el('h4', null, 'Einträge'), none, box, el('div', 'opn-add', area, more), holders); sync();
        w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const list = items.map(i => ({ Area: i.area, Values: { ...i.hidden, ...Object.fromEntries(i.fields.map(([key, , c]) => [key, c.value.trim()]).filter(([, v]) => v || !i.fresh)) }, filled: !i.fresh || i.fields.some(([key, , c]) => key !== 'enabled' && c.value.trim()) }));
            if (list.some(i => !i.filled)) { window.bastionToast('Ein neuer Eintrag ist noch leer. Füll ihn aus oder nimm ihn aus der Vorlage.', 'error'); return; }
            w.ok.disabled = true;
            const r = await post('Template', { Id: t?.id ?? null, Name: name.value, Description: about.value, Items: list.map(({ Area, Values }) => ({ Area, Values })) });
            w.ok.disabled = false; if (say(r)) { w.d.close(); load(); }
        });
    }

    // ---- Seite ----
    const { load, show } = pages({
        key: 'ops', views: Views, start: 'firewalls', drawn: orders.refresh,
        async load() { data = await call('?handler=Data'); return data.runs.some(r => ['running', 'waiting'].includes(r.state)); },
    });
})();
