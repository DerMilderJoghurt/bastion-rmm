// Einstellungen mit Abweichungen je Kunde, Standort und Gerät (ab 0.70.2): Zeitzone für Zeitpläne und Verfügbarkeitsanzeige.
// Dazu die Liste der ausgenommenen Dienste. Einbinden, wo es einen Knopf mit data-schedule-zone gibt.
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Icons = { edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', trash: 'M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13M10 11v5M14 11v5', close: 'M6 6l12 12M18 6L6 18' };
    const iconButton = (d, title, click) => { const b = el('button', 'icon-button', svg(d)); b.type = 'button'; b.dataset.tip = title; b.setAttribute('aria-label', title); b.addEventListener('click', e => { e.stopPropagation(); click(); }); return b; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; if (click) b.addEventListener('click', click); return b; };
    const N = n => n.toLocaleString(bastionLang.numbers);
    const failed = e => window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error');
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]').value;

    async function call(url, options = {}) {
        const r = await fetch(url, { cache: 'no-store', ...options });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : r.status === 404 ? 'Das gibt es nicht mehr.' : `Fehler ${r.status}`);
        return r.json();
    }
    const post = (url, body) => call(url, { method: 'POST', body: JSON.stringify(body), headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() } });

    function dialog(title, sub, submit = 'Speichern') {
        const d = el('dialog', 'modal'), form = el('form', 'modal-body'), content = el('div', 'dc-form'), save = button(submit, '');
        const close = iconButton(Icons.close, 'Schließen', () => d.close()); delete close.dataset.tip;
        save.type = 'submit';
        form.append(el('div', 'modal-head', el('div', null, el('h2', null, title), sub && el('small', 'muted', sub)), close), content, el('div', 'modal-actions', button('Abbrechen', 'secondary', () => d.close()), save));
        d.append(form); d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, form, content, save };
    }
    /** Eine der Karten mit Punkt davor. */
    function choice(name, value, title, ...more) {
        const input = el('input'); input.type = 'radio'; input.name = name; input.value = value;
        return { input, box: el('label', null, input, el('span', null, el('strong', null, title), ...more)) };
    }
    const small = text => el('small', null, text);

    // ---- Zeitzone für Zeitpläne ----
    async function zoneDialog(scope, id, done) {
        let info;
        try { info = await call(`/api/scoped/zone/${scope}/${id}`); } catch (e) { failed(e); return; }
        const { d, form, content, save } = dialog('Zeitzone für Zeitpläne', info.name);
        const i = info.inherited, who = { customer: 'der Kunde', site: 'der Standort', device: 'das Gerät' }[scope];
        const inherit = choice('mode', 'inherit', 'Erben', small(i ? `${i.from}: ${i.zone}, dort ist es ${i.now} Uhr` : 'Vom Kunden: jedes Gerät nach der Zeitzone, die es meldet'));
        const device = choice('mode', 'device', scope === 'device' ? 'Zeitzone des Geräts' : 'Zeitzone der Geräte',
            small(scope !== 'device' ? 'Jedes Gerät nach der Zeitzone, die sein Agent meldet.' : info.device ? `Der Agent meldet ${info.device}, dort ist es ${info.deviceNow} Uhr. Sie zieht mit, wenn das Gerät umgestellt wird.`
                : info.reported ? `Der Agent meldet „${info.reported}“. Diese Zeitzone kennt Bastion nicht, deshalb gilt so lange die geerbte.` : 'Der Agent hat noch keine Zeitzone gemeldet. Bis dahin gilt die geerbte.'));
        const list = el('select', 'select', new Option('Zeitzone wählen', ''), ...info.zones.map(z => new Option(`${z.label} (${z.now} Uhr)`, z.id)));
        list.setAttribute('aria-label', 'Zeitzone'); list.value = info.zone ?? '';
        const fixed = choice('mode', 'fixed', 'Feste Zeitzone', el('span', 'sc-zone', list));
        const mode = () => form.elements.mode.value;
        const check = () => { save.disabled = mode() === 'fixed' && !list.value; };
        content.append(el('p', 'muted', `Danach richten sich eingegebene Uhrzeiten, zum Beispiel das Ende einer Wartung oder das Zeitfenster eines Scans. ${scope === 'device' ? 'Die Uhr des Geräts ändert' : 'Die Uhren der Geräte ändern'} sich dadurch nicht.`), el('div', 'bl-choice sc-choice', inherit.box, device.box, fixed.box));
        ({ inherit, device, fixed })[info.mode].input.checked = true;
        list.addEventListener('change', () => { if (list.value) fixed.input.checked = true; check(); });
        form.addEventListener('change', check); check();
        form.addEventListener('submit', async e => {
            e.preventDefault(); save.disabled = true;
            try {
                await post(`/api/scoped/zone/${scope}/${id}`, { mode: mode(), zone: mode() === 'fixed' ? list.value : null });
                d.close(); window.bastionToast(mode() === 'inherit' ? `Jetzt erbt ${who} die Zeitzone.` : 'Zeitzone gespeichert.', 'ok'); done?.();
            } catch (x) { failed(x); check(); }
        });
    }
    // Auf Geräte-, Kunden- und Standortseite stehen Uhrzeiten in den Dialogen, deshalb danach neu laden.
    document.addEventListener('click', e => {
        const b = e.target.closest('[data-schedule-zone]');
        if (!b) return;
        b.closest('details')?.removeAttribute('open');
        zoneDialog(b.dataset.scheduleZone, b.dataset.target, () => location.reload());
    });

    // ---- Ziel wählen ----
    let targets = null;
    /** Fragt nach Kunde, Standort oder Gerät. taken: schon belegte Ziele als „scope:id“. */
    async function pickTarget(title, taken, { servers = true, extra = [], ok = 'Weiter' } = {}) {
        try { targets ??= await call('/api/scoped/targets'); } catch (e) { failed(e); return null; }
        const { d, form, content, save } = dialog(title, null, ok), used = new Set(taken);
        const Levels = { customer: 'Kunde', site: 'Standort', device: 'Gerät' }, radios = Object.entries(Levels).map(([k, v]) => choice('scope', k, v));
        const slot = el('div', 'field'), select = () => slot.querySelector('select');
        const options = (group, items, scope) => { const g = el('optgroup'); g.label = group; g.append(...items.filter(x => !used.has(`${scope}:${x.id}`)).map(x => new Option(x.name, x.id))); return g.children.length ? g : null; };
        const fill = () => {
            const scope = form.elements.scope.value, s = el('select', 'select', new Option(`${Levels[scope]} wählen`, ''));
            if (scope === 'customer') s.append(...targets.customers.filter(c => !used.has('customer:' + c.id)).map(c => new Option(c.name, c.id)));
            else if (scope === 'site') s.append(...targets.customers.map(c => options(c.name, c.sites, scope)).filter(Boolean));
            else { const by = Map.groupBy(targets.devices.filter(x => servers || !x.server), x => x.customer || 'Nicht zugeordnet'); s.append(...[...by].map(([k, v]) => options(k, v, scope)).filter(Boolean)); }
            slot.replaceChildren(Levels[scope], s); s.addEventListener('change', () => { save.disabled = !s.value; }); save.disabled = true;
        };
        content.append(el('div', 'fw-choice', ...radios.map(r => r.box)), slot, ...extra);
        radios[0].input.checked = true; radios.forEach(r => r.input.addEventListener('change', fill)); fill();
        return new Promise(resolve => {
            let result = null;
            form.addEventListener('submit', e => { e.preventDefault(); result = { scope: form.elements.scope.value, id: select().value }; d.close(); });
            d.addEventListener('close', () => resolve(result));
        });
    }
    /** Tabelle mit Filter im Spaltenkopf. */
    function listOf(root, row, empty) {
        const table = root.querySelector('table'), body = table.querySelector('tbody'), columns = table.querySelectorAll('thead th').length;
        let items = [];
        const cf = window.bastionFilter.attach(table, { items: () => items, row, change: () => draw() });
        function draw() {
            const list = cf.apply(items);
            body.replaceChildren(...list.map(row));
            if (!list.length) { const td = el('td', 'empty-row', items.length ? 'Nichts passt zum Filter.' : empty); td.colSpan = columns; body.append(el('tr', null, td)); }
        }
        return { set(next) { items = next; draw(); }, get items() { return items; } };
    }
    const title = r => { const td = el('td', null, el('strong', null, r.name), el('div', 'muted fine', r.sub)); td.dataset.filter = r.name; return td; };
    const Scope = { customer: 'Kunde', site: 'Standort', device: 'Gerät' };

    const zones = document.querySelector('[data-zones]');
    if (zones) {
        const load = async () => { try { table.set(await call('/api/scoped/zones')); } catch (e) { failed(e); } };
        const table = listOf(zones, r => {
            const zone = el('td', null, r.zone ?? (r.fixedZone ? 'Unbekannt' : 'Je Gerät verschieden')); if (r.unknown) zone.append(el('div', 'muted fine', 'Der Agent meldet keine bekannte Zeitzone, es gilt die geerbte.'));
            return el('tr', null, title(r), zone, el('td', null, r.fixedZone ? 'Fest eingestellt' : 'Vom Gerät gemeldet'), el('td', 'nowrap', r.now ? r.now + ' Uhr' : '–'),
                el('td', 'live-actions', iconButton(Icons.edit, 'Bearbeiten', () => zoneDialog(r.scope, r.id, load)), iconButton(Icons.trash, 'Entfernen', async () => {
                    if (!await window.bastionConfirm(`Abweichende Zeitzone für „${r.name}“ entfernen? Danach gilt wieder die geerbte.`, { title: 'Zeitzone entfernen', ok: 'Entfernen' })) return;
                    try { await post(`/api/scoped/zone/${r.scope}/${r.id}`, { mode: 'inherit' }); await load(); } catch (e) { failed(e); }
                })));
        }, 'Noch keine Abweichung. Überall gilt die Zeitzone unter „Einstellungen“.');
        document.querySelector('[data-zone-add]').addEventListener('click', async () => { const t = await pickTarget('Abweichende Zeitzone', table.items.map(r => `${r.scope}:${r.id}`)); if (t) zoneDialog(t.scope, t.id, load); });
        load();
    }

    // ---- Verfügbarkeitsanzeige ----
    const avail = document.querySelector('[data-avail]');
    if (avail) {
        const global = document.querySelector('[data-avail-global]');
        let saved = null;
        const show = on => { saved = on; global.checked = on; global.disabled = false; global.closest('.ui-switch').classList.remove('chg'); document.dispatchEvent(new Event('bastion:dirty')); };
        const load = async () => { try { const r = await call('/api/scoped/availability'); if (saved === null) show(r.global); table.set(r.rows); } catch (e) { failed(e); } };
        const store = async (scope, id, show) => { try { await post('/api/scoped/availability', { scope, id, show }); await load(); return true; } catch (e) { failed(e); await load(); return false; } };
        const table = listOf(avail, r => {
            const input = el('input'); input.type = 'checkbox'; input.checked = r.show; input.setAttribute('role', 'switch'); input.setAttribute('aria-label', `Verfügbarkeit bei ${r.name} anzeigen`);
            input.addEventListener('change', () => store(r.scope, r.id, input.checked));
            const state = el('td', null, el('label', 'asg-switch', input, el('span', 'asg-switch-track'), ' ' + (r.show ? 'Anzeigen' : 'Ausblenden'))); state.dataset.filter = r.show ? 'Anzeigen' : 'Ausblenden';
            return el('tr', null, title(r), el('td', null, Scope[r.scope]), state, el('td', 'live-actions', iconButton(Icons.trash, 'Ausnahme entfernen', async () => { if (await window.bastionConfirm(`Ausnahme für „${r.name}“ entfernen? Danach gilt dort wieder die Vorgabe.`)) store(r.scope, r.id, null); })));
        }, 'Keine Ausnahme.');
        // Speichert mit der Leiste unten (set-page.js).
        const dirty = () => saved !== null && global.checked !== saved;
        global.addEventListener('change', () => { global.closest('.ui-switch').classList.toggle('chg', dirty()); document.dispatchEvent(new Event('bastion:dirty')); });
        (window.bastionSaves ||= []).push({
            count: () => dirty() ? 1 : 0, discard: () => show(saved),
            async save() {
                const on = global.checked;
                try { await post('/api/scoped/availability', { scope: 'global', id: null, show: on }); } catch (e) { failed(e); return null; }
                show(on);
                return { ok: true, text: on ? 'Der Verlauf ist bei Arbeitsplätzen wieder zu sehen.' : 'Der Verlauf ist bei Arbeitsplätzen ausgeblendet.', kind: 'ok' };
            },
        });
        avail.querySelector('[data-avail-add]').addEventListener('click', async () => {
            const on = choice('show', '1', 'Anzeigen'), hide = choice('show', '', 'Ausblenden');
            (global.checked ? hide : on).input.checked = true;
            const t = await pickTarget('Ausnahme hinzufügen', table.items.map(r => `${r.scope}:${r.id}`), { servers: false, ok: 'Hinzufügen', extra: [el('div', 'field', 'Verfügbarkeit', el('div', 'fw-choice', on.box, hide.box))] });
            if (t) store(t.scope, t.id, on.input.checked);
        });
        load();
    }

    // ---- Ausgenommene Dienste ----
    const form = document.querySelector('[data-svc-form]');
    if (form) {
        const text = form.elements.entries, card = document.querySelector('[data-svc-hits]'), sum = card.querySelector('[data-svc-sum]'), empty = card.querySelector('[data-svc-empty]');
        const handler = name => '/settings/monitoring?handler=' + name;
        const table = listOf(card, s => {
            const count = el('button', 'link-button', N(s.devices)); count.type = 'button'; count.setAttribute('aria-label', `${N(s.devices)} Geräte mit ${s.name} zeigen`); count.addEventListener('click', () => devices(s));
            return el('tr', null, el('td', null, el('strong', null, s.name)), el('td', null, s.title || '–'), el('td', 'mono fine', s.entry), el('td', 'num', count));
        }, 'Kein Dienst passt zu den Einträgen.');
        async function devices(s) {
            let list;
            try { list = await call(handler('ServiceDevices') + '&' + new URLSearchParams({ name: s.name, title: s.title })); } catch (e) { failed(e); return; }
            const { content, save, form: f, d } = dialog(s.title || s.name, `${N(list.length)} ${list.length === 1 ? 'Gerät' : 'Geräte'}`, 'Schließen');
            f.addEventListener('submit', e => { e.preventDefault(); d.close(); });
            save.previousElementSibling.remove();
            content.append(el('ul', 'sc-devices', ...list.map(x => { const a = el('a', null, x.name); a.href = `/devices/${x.id}?tab=services`; return el('li', null, a, el('span', 'muted fine', [x.customer || 'Nicht zugeordnet', x.site].filter(Boolean).join(' · '))); })));
        }
        let wait = 0, round = 0;
        async function preview() {
            const mine = ++round, body = new URLSearchParams({ entries: text.value });
            if (!text.value.trim()) { card.hidden = true; return; }
            try {
                const r = await call(handler('ServiceHits'), { method: 'POST', body, headers: { RequestVerificationToken: token() } });
                if (mine !== round) return;
                card.hidden = !!r.denied;
                if (r.denied) return;
                sum.textContent = `${N(r.services)} ${r.services === 1 ? 'Dienst' : 'Dienste'} auf ${N(r.devices)} ${r.devices === 1 ? 'Gerät' : 'Geräten'}`;
                table.set(r.rows);
                empty.hidden = !r.empty.length;
                empty.replaceChildren('Ohne Treffer: ', ...r.empty.flatMap((x, i) => [i ? ', ' : '', el('code', null, x)]));
            } catch (e) { if (mine === round) { card.hidden = true; if (!(e instanceof TypeError)) failed(e); } }
        }
        text.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(preview, 400); });
        let sure = false;
        form.addEventListener('submit', async e => {
            const all = text.value.split('\n').map(x => x.trim()).filter(x => x && /^[*%\s]+$/.test(x));
            if (sure || !all.length) return;
            e.preventDefault(); e.stopImmediatePropagation();
            if (!await window.bastionConfirm(`„${all[0]}“ trifft auf jeden Dienst zu. Der Dienste-Check prüft dann später gar nichts.`, { title: 'Alle Dienste ausnehmen?', ok: 'Trotzdem speichern' })) return;
            sure = true; form.requestSubmit();
        }, true);
        preview();
    }
})();
