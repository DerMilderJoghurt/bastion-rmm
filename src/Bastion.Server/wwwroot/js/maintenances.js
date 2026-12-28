// Wartungen (ab 0.97.2): die Seite „Wartungen“, der Reiter am Gerät und das Fenster „Wartungsmodus setzen“, überall dasselbe.
//   data-maint-new="device:<Kennung>"   Knopf, der eine Wartung für ein Gerät (device), Netzwerkgerät (network), einen Standort (site) oder Kunden (customer) anlegt. Leer = Auswahl im Fenster
//   data-maint-open="<Kennung>"         Knopf, der ein Fenster öffnet
//   data-maint-list="device:<Kennung>"  Bereich mit der Tabelle, leer = alle
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, field, input, select, check, finds } = window.bastionDom;
    const Page = '/maintenance-windows', Offline = 'Der Server ist nicht erreichbar.';
    const Icons = {
        pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', leave: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM8 12h8', join: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM8 12h8M12 8v8',
        devices: 'M3 4h18v12H3zM8 20h8M12 16v4', power: 'M12 4v8M7.5 7a7 7 0 1 0 9 0', close: 'M6 6l12 12M18 6L6 18', link: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6',
    };
    const Kinds = [['once', 'Einmalig'], ['daily', 'Täglich'], ['weekly', 'Wöchentlich'], ['monthly', 'Monatlich'], ['standby', 'Hot Standby (bis Gerät wieder online)']], Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'];
    const StateCls = { active: 'maint', standby: 'standby', recurring: 'again', planned: 'planned', ended: 'over', off: 'over' }, PartCls = { active: 'maint', released: 'online', ended: 'over', skipped: 'over', waiting: 'planned' };
    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...args })}`;
    const place = target => { const [kind, id] = (target || '').split(':'); return id ? { kind, id } : {}; };
    /** Text eines Benutzers, den der Browser nicht übersetzt. */
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const status = (cls, text) => el('span', 'status ' + cls, text);

    async function get(handler, args, quiet) { try { return await call(url(handler, args)); } catch (e) { if (!quiet) bastionToast(e.message, 'error'); return null; } }
    async function post(handler, values) { try { return await call(url(handler), values); } catch (e) { return { ok: false, message: e.message || Offline }; } }
    /** Am Gerät, Standort und Kunden steht der Wartungsmodus auch im Kopf, deshalb lädt dort die ganze Seite neu. */
    function done(message) {
        if (lists.some(l => l.whole)) { lists.forEach(l => l.load()); bastionToast(message, 'ok'); return; }
        try { sessionStorage.setItem('bastion.bulk.done', JSON.stringify([[message, 'ok']])); } catch { }
        location.reload();
    }
    async function act(handler, values) {
        const r = await post(handler, values);
        if (r.ok) done(r.message); else bastionToast(r.message, 'error');
        return r.ok;
    }

    // ---------- Formular ----------
    const plus = (local, minutes) => new Date(new Date(local + 'Z').getTime() + minutes * 6e4).toISOString().slice(0, 16);

    /** Name, Beschreibung, Zeitraum und was mit den Checks passiert. w = vorhandenes Fenster. */
    function fields(w, { zone, now }) {
        const name = input(w?.name ?? '', { max: 100, placeholder: 'z. B. Wöchentliche Server-Wartung' }), about = input(w?.description ?? '', { lines: 2, max: 1000 });
        name.name = 'name'; about.name = 'description'; name.required = true; name.translate = about.translate = false;
        // Ein Hot Standby bleibt einer, ein Update-Neustart ist immer einmalig.
        const allows = k => window.bastionMay(k === 'once' ? 'devices.maintenance.switch' : 'devices.maintenance.edit'), kinds = el('div', 'mt-kinds'), locked = k => !!w && (w.origin === 'update' ? k !== 'once' : (w.type === 'standby') !== (k === 'standby'));
        for (const [key, label] of Kinds) {
            const r = el('input'); Object.assign(r, { type: 'radio', name: 'type', value: key, checked: key === (w?.type ?? (allows('once') ? 'once' : Kinds.map(([k]) => k).find(k => k !== 'once'))), disabled: locked(key) || !w && !allows(key) });
            const l = el('label', 'mt-kind', r, el('span', null, label));
            if (r.disabled) l.dataset.tip = !w ? 'Dafür fehlt dir das Recht.' : w.origin === 'update' ? 'Ein Update-Neustart ist immer einmalig.' : 'Von und zu Hot Standby lässt sich eine Wartung nicht umstellen. Lege dafür eine neue an.';
            kinds.append(l);
        }
        const from = input(w?.from ?? now, { type: 'datetime-local' }), to = input(w?.type === 'once' && !w.to ? '' : w?.to ?? plus(now, 60), { type: 'datetime-local' }), open = check('Ohne Ende, bis auf Weiteres', w?.type === 'once' && !w.to);
        from.name = 'from'; to.name = 'to'; open.input.name = 'open';
        const start = input(w?.time ?? '22:00', { type: 'time' }), minutes = input(w?.minutes ?? 60, { type: 'number' }), day = input(w?.day ?? 1, { type: 'number' });
        Object.assign(start, { name: 'start' }); Object.assign(minutes, { name: 'minutes', min: 5, max: 1440 }); Object.assign(day, { name: 'day', min: 1, max: 28 });
        const chosen = w?.type === 'weekly' ? w.days : 31;
        const ticks = Days.map((d, i) => { const t = el('input'); Object.assign(t, { type: 'checkbox', name: 'day' + i, checked: (chosen & 1 << i) !== 0 }); return t; });
        const pick = days => () => ticks.forEach((t, i) => { const on = (days & 1 << i) !== 0; if (t.checked !== on) t.click(); });
        const alarms = check('Nur Alarme unterdrücken, Checks weiter ausführen', w?.onlyAlarms ?? true, null, 'Wenn ausgeschaltet, pausieren die Checks bis zum Ende des Fensters.');
        alarms.input.name = 'onlyAlarms';

        const zoneText = el('small', 'muted mt-zone'), box = el('div', 'mt-when');
        const once = el('div', 'mt-part', el('div', 'form-row', field('Beginn', from), field('Ende', to)), open, zoneText);
        const weekdays = el('div', 'field mt-part', el('span', null, 'Wochentage'), el('div', 'mt-days', ...ticks.map((t, i) => el('label', 'mt-day', t, el('span', null, Days[i])))), el('div', 'mt-quick', button('Alle', 'secondary small', pick(127)), button('Nur Werktage', 'secondary small', pick(31))));
        const monthday = field('Tag im Monat (1–28)', day), hint = el('small', 'muted mt-zone');
        const again = el('div', 'mt-part', weekdays, monthday, el('div', 'form-row', field('Uhrzeit (Ortszeit des Geräts)', start), field('Dauer (Minuten)', minutes)), hint);
        const standby = el('div', 'notice info-box', 'Die Wartung hat kein Ende. Sobald ein Gerät nach einer Abwesenheit wieder online ist, verlässt es die Wartung automatisch, jedes Gerät einzeln. Ein kurzer Neustart beendet sie nicht.');
        box.append(once, again, standby);

        const type = () => kinds.querySelector('input:checked')?.value ?? 'once';
        function draw() {
            const t = type();
            once.hidden = t !== 'once'; standby.hidden = t !== 'standby'; again.hidden = t === 'once' || t === 'standby';
            weekdays.hidden = t !== 'weekly'; monthday.hidden = t !== 'monthly';
            to.disabled = open.input.checked;
        }
        const zoned = z => { zoneText.textContent = `Zeitzone: ${z}`; hint.textContent = `Beginn an jedem dieser Tage, zum Beispiel 22:00. Es gilt ${z}, einzelne Geräte können abweichen.`; };
        kinds.addEventListener('change', draw); open.input.addEventListener('change', () => { draw(); if (!open.input.checked && !to.value) to.value = plus(from.value || now, 60); });
        // Das Ende wandert mit, solange es sonst vor dem Beginn läge.
        from.addEventListener('change', () => { if (from.value && to.value && to.value <= from.value) to.value = plus(from.value, 60); });
        zoned(zone); draw();
        return {
            nodes: [field('Name', name), field('Beschreibung', about), el('div', 'field', el('span', null, 'Zeitraum'), kinds), box, alarms], name, zoned,
            /** Uhr des neu gewählten Kunden, solange niemand die Zeiten angefasst hat. */
            clock(z, at) { zoned(z); if (from.value === now && to.value === plus(now, 60)) { now = at; from.value = at; to.value = plus(at, 60); } },
            values() {
                const t = type(), v = { name: name.value, description: about.value, type: t, onlyAlarms: alarms.input.checked };
                if (t === 'once') Object.assign(v, { from: from.value || null, to: open.input.checked ? null : to.value || null });
                else if (t !== 'standby') Object.assign(v, { start: start.value, minutes: minutes.value });
                if (t === 'weekly') v.days = ticks.reduce((n, x, i) => n | (x.checked ? 1 << i : 0), 0);
                if (t === 'monthly') v.day = day.value;
                return v;
            },
            problem: () => type() === 'once' && !open.input.checked && !to.value ? 'Bitte ein Ende angeben oder „Ohne Ende“ ankreuzen.' : null,
        };
    }

    /** Fehler stehen im Fenster und nicht nur kurz unten rechts. */
    function saving(f, error, send) {
        f.ok.textContent = 'Speichern'; f.ok.type = 'submit';
        f.d.querySelector('form').addEventListener('submit', async () => {
            const why = f.problem?.();
            error.hidden = !why; error.textContent = why || '';
            if (why) return;
            f.ok.disabled = true;
            const r = await send();
            f.ok.disabled = false;
            if (r.ok) { f.d.close(); done(r.message); } else { error.hidden = false; error.textContent = r.message; error.scrollIntoView({ block: 'nearest' }); }
        });
    }
    const errorLine = () => Object.assign(el('p', 'error mt-error'), { hidden: true });

    // ---------- Anlegen ----------
    const Whole = { customer: 'Betrifft alle Geräte dieses Kunden, auch später hinzugefügte:', site: 'Betrifft alle Geräte an diesem Standort, auch später hinzugefügte:' };
    async function create(target) {
        const at = place(target), o = await get('Options', at);
        if (!o) return;
        if (!at.id && !o.customers.length) { bastionToast('Es gibt noch keinen Kunden.', 'error'); return; }
        const f = bastionDialog('Wartungsmodus setzen', 'mt-dialog'), error = errorLine();
        let whom = null;
        if (at.id) f.content.append(el('p', 'muted mt-for', el('span', null, Whole[at.kind] ?? 'Betrifft'), ' ', raw('strong', null, o.name)));
        const form = fields(null, at.id ? o : o.customers[0]);
        if (!at.id) { whom = chooser(o, form); f.content.append(...whom.nodes); }
        f.content.append(...form.nodes, error);
        f.problem = () => whom?.problem() ?? form.problem();
        saving(f, error, () => post('Create', { ...(whom ? whom.values() : at), ...form.values() }));
        if (at.id) form.name.focus();
    }

    /** Kunde und Geräte. Alle Geräte des Kunden, ein Standort oder einzelne. */
    function chooser(o, form) {
        const customer = select([['', 'Kunde wählen …'], ...o.customers.map(c => [c.id, c.name])], o.customers.length === 1 ? o.customers[0].id : ''), site = select([]), chosen = new Map();
        customer.name = 'customer'; customer.dataset.search = ''; site.name = 'site'; site.setAttribute('aria-label', 'Standort');
        const Modes = [['all', ''], ['site', 'Alle Geräte an einem Standort'], ['some', 'Bestimmte Geräte']], radios = new Map(), box = el('div', 'mt-kinds column');
        for (const [key, label] of Modes) { const r = el('input'), text = el('span', null, label); Object.assign(r, { type: 'radio', name: 'whom', value: key, checked: key === 'all' }); radios.set(key, { r, text, row: el('label', 'mt-kind', r, text) }); box.append(radios.get(key).row); }
        const chips = el('div', 'asg-chips mt-chips'), find = el('input', 'asg-chip-input'), later = el('small', 'muted', 'Später hinzugefügte Geräte sind von selbst dabei.');
        find.type = 'text'; find.placeholder = 'Geräte suchen …'; find.setAttribute('aria-label', 'Geräte suchen'); find.dataset.noDirty = find.dataset.noDraft = '';
        chips.append(find);
        const siteBox = el('div', 'mt-under', site), someBox = el('div', 'mt-under', chips), devices = field('Kunde', customer), whom = el('div', 'field', el('span', null, 'Geräte'), box, siteBox, someBox, later);
        const of = () => o.devices.filter(d => d.customer === customer.value), mode = () => box.querySelector('input:checked').value;
        function drawChips() {
            for (const c of chips.querySelectorAll('.mt-chip')) c.remove();
            for (const d of [...chosen.values()].reverse()) chips.prepend(el('span', 'mt-chip', raw('span', null, d.name), iconButton(Icons.close, 'Entfernen', () => { chosen.delete(d.id); drawChips(); clock(); })));
        }
        function clock() {
            const c = o.customers.find(x => x.id === customer.value); if (!c) return;
            const own = mode() === 'some' ? [...new Set([...chosen.values()].map(d => d.zone))] : [];
            form.clock(own.length === 1 ? own[0] : c.zone, c.now);
        }
        function draw() {
            const list = of(), sites = [...new Map(list.filter(d => d.siteId).map(d => [d.siteId, d.site]))];
            radios.get('all').text.textContent = `Alle Geräte des Kunden (${list.length === 1 ? '1 Gerät' : `${list.length} Geräte`})`;
            // Bei nur einem Standort ist das dasselbe wie der ganze Kunde.
            radios.get('site').row.hidden = sites.length < 2;
            if (sites.length < 2 && radios.get('site').r.checked) radios.get('all').r.checked = true;
            whom.hidden = !customer.value; siteBox.hidden = mode() !== 'site'; someBox.hidden = mode() !== 'some'; later.hidden = mode() === 'some';
            clock();
        }
        customer.addEventListener('change', () => {
            chosen.clear(); drawChips();
            site.replaceChildren(...[...new Map(of().filter(d => d.siteId).map(d => [d.siteId, d.site]))].map(([v, t]) => new Option(t, v)));
            draw();
        });
        box.addEventListener('change', draw);
        chips.addEventListener('click', e => { if (e.target === chips) find.focus(); });
        window.bastionSuggest(find, { items: q => of().filter(d => !chosen.has(d.id) && finds(`${d.name} ${d.site}`, q)).map(d => ({ label: d.name, hint: d.site, value: d })), pick(d) { chosen.set(d.id, d); drawChips(); clock(); find.focus(); } });
        customer.dispatchEvent(new Event('change'));
        return {
            nodes: [devices, whom],
            values: () => mode() === 'all' ? { kind: 'customer', id: customer.value } : mode() === 'site' ? { kind: 'site', id: site.value } : { devices: [...chosen.keys()].join(',') },
            problem: () => !customer.value ? 'Bitte einen Kunden wählen.' : mode() === 'some' && !chosen.size ? 'Bitte mindestens ein Gerät auswählen.' : null,
        };
    }

    // ---------- Bearbeiten ----------
    async function edit(id) {
        const o = await get('One', { window: id });
        if (!o) return;
        const w = o.window, f = bastionDialog(w.canEdit ? 'Wartungsfenster bearbeiten' : 'Wartungsfenster', 'mt-dialog'), error = errorLine(), form = fields(w, { zone: w.zone, now: w.from ?? localNow() });
        const inner = el('fieldset', 'mt-fields', ...form.nodes);
        inner.disabled = !w.canEdit;
        if (!w.canEdit) f.content.append(el('div', 'notice info-box', w.origin === 'rule' ? 'Dieses Fenster kommt aus einer Zuweisung und wird dort geändert.' : 'Ändern darf es nur, wer alle Geräte darin in Wartung setzen darf.'));
        f.content.append(inner);

        const list = el('div', 'mt-devices');
        for (const p of o.devices) {
            const a = raw('a', 'plain', p.name); a.href = p.href;
            const acts = p.canLeave ? iconButton(Icons.leave, 'Gerät aus Fenster entfernen', async () => { if (await move(w, p, true)) f.d.close(); }, 'warn') : p.canJoin ? iconButton(Icons.join, 'Gerät wieder aufnehmen', async () => { if (await move(w, p, false)) f.d.close(); }) : null;
            const badge = status(PartCls[p.state], p.stateText); if (p.note) badge.dataset.tip = p.note;
            list.append(el('div', 'mt-device', el('span', null, a, p.customer && raw('small', 'muted', p.customer)), badge, acts));
        }
        if (!o.devices.length) list.append(el('p', 'muted', 'Zurzeit gehört kein Gerät dazu.'));
        if (o.hidden) list.append(el('p', 'muted', o.hidden === 1 ? 'Dazu kommt ein Gerät, das du nicht sehen darfst.' : `Dazu kommen ${o.hidden} Geräte, die du nicht sehen darfst.`));
        f.content.append(el('div', 'field', el('span', null, `Betroffene Geräte (${o.devices.length + o.hidden})`), list));

        const on = el('input'); Object.assign(on, { type: 'checkbox', name: 'enabled', checked: w.enabled, disabled: !w.canEdit }); on.setAttribute('role', 'switch');
        f.content.append(el('label', 'mt-active', el('span', null, el('strong', null, 'Aktiv'), el('small', 'muted', 'Ausgeschaltet wirkt das Fenster nicht mehr: Checks laufen normal, Alarme kommen wieder. Der Eintrag bleibt erhalten.')), el('span', 'asg-switch', on, el('span', 'asg-switch-track'))), error);
        f.content.append(el('p', 'muted fine', `Angelegt am ${w.created}`));
        if (w.assignment) { const go = el('a', 'button', 'Zur Zuweisung'); go.href = w.assignment; f.actions.append(go); }
        if (!w.canEdit) { f.ok.remove(); f.cancel.textContent = 'Schließen'; return; }
        f.problem = form.problem;
        saving(f, error, () => post('Save', { window: w.id, ...form.values(), enabled: on.checked }));
        f.ok.textContent = 'Änderungen speichern';
    }
    const localNow = () => { const d = new Date(); return new Date(d.getTime() - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 16); };

    // ---------- Geräte ----------
    async function move(w, p, leave) {
        if (leave && !await bastionConfirm(w.type === 'once' || w.type === 'standby' ? 'Für dieses Gerät ist die Wartung damit vorbei. Es löst sofort wieder Alarme aus.' : 'Für dieses Gerät gilt das Fenster dann auch in Zukunft nicht mehr. Du kannst es wieder aufnehmen.', { title: `„${p.name}“ aus dem Fenster entfernen?`, ok: 'Entfernen', danger: true })) return false;
        return act(leave ? 'Leave' : 'Join', { window: w.id, device: p.id });
    }
    async function popover(b, w) {
        const o = await get('One', { window: w.id });
        if (!o) return;
        const pop = el('div', 'mt-pop', el('p', 'mt-pop-title', `Geräte in „${w.name}“`)), list = el('div', 'mt-pop-list');
        for (const p of o.devices) { const a = raw('a', 'plain', p.name); a.href = p.href; list.append(el('div', null, a, p.customer && raw('small', 'muted', p.customer), p.state === 'released' && el('small', 'muted', p.note))); }
        if (!o.devices.length) list.append(el('p', 'muted', 'Zurzeit gehört kein Gerät dazu.'));
        pop.append(list); pop.popover = 'auto';
        pop.addEventListener('toggle', e => { if (e.newState === 'closed') pop.remove(); });
        document.body.append(pop); pop.showPopover();
        const r = b.getBoundingClientRect();
        pop.style.left = Math.max(8, Math.min(r.left, innerWidth - pop.offsetWidth - 8)) + 'px';
        pop.style.top = (r.bottom + pop.offsetHeight + 12 <= innerHeight || r.top < pop.offsetHeight + 12 ? r.bottom + 6 : r.top - pop.offsetHeight - 6) + 'px';
    }

    // ---------- Löschen und schalten ----------
    const gone = (items, here) => [items.some(w => w.running) && 'Die Geräte sind danach sofort nicht mehr in Wartung und lösen wieder Alarme aus.', here && items.some(w => w.devices > 1 || w.kind !== 'devices') && 'Das Fenster gilt auch für andere Geräte, nicht nur für dieses.'].filter(Boolean).map(t => bastionSay(t)).join(' ');
    async function remove(w, here) {
        if (await bastionConfirm(gone([w], here) || 'Der Eintrag verschwindet aus der Liste.', { title: `„${w.name}“ löschen?`, ok: 'Löschen', danger: true })) await act('Delete', { window: w.id });
    }

    // ---------- Tabelle ----------
    const lists = [];
    function table(root) {
        const target = root.dataset.maintList, device = root.dataset.maintMode === 'device', at = place(target), t = root.querySelector('table'), body = t.tBodies[0], $ = s => root.querySelector(s) ?? document.querySelector(s);
        const search = $('[data-maint-q]'), state = $('[data-maint-state]'), origin = $('[data-maint-origin]');
        let rows = null;
        const foot = bastionPaging.footerAfter(t.closest('.table-scroll'), device ? 'device-maintenances' : 'maintenances', draw), filter = bastionFilter.attach(t, { items: found, row, change: () => { foot.reset(); draw(); } });
        const bulk = !device && bastionBulk(t, {
            one: 'Wartungsfenster', many: 'Wartungsfenster', text: items => gone(items), done: load, need: 'devices.maintenance.delete', remove: w => post('Delete', { window: w.id }),
            actions: [{ label: 'Einschalten', when: items => items.some(w => !w.enabled && w.canEdit), run: items => toggle(items, true) }, { label: 'Ausschalten', when: items => items.some(w => w.enabled && w.canEdit && w.state !== 'ended'), run: items => toggle(items, false) }],
        });
        async function toggle(items, on) {
            const failed = [];
            for (const w of items.filter(w => w.enabled !== on && w.canEdit)) { const r = await post('Toggle', { window: w.id, on }); if (!r.ok) failed.push(`${w.name}: ${r.message}`); }
            if (failed.length) { bastionToast(failed.join('\n'), 'error'); load(); } else done(on ? 'Eingeschaltet.' : 'Ausgeschaltet.');
        }
        function found() {
            const q = search?.value.trim() ?? '', has = window.bastionPick?.has;
            return (rows ?? []).filter(w => (!q || finds([w.name, w.description, ...w.customers, w.site].filter(Boolean).join('\n'), q)) && (!state?.value || has(state.value, w.state)) && (!origin?.value || has(origin.value, w.origin)));
        }
        const when = (text, at) => { const td = el('td', 'nowrap', text ?? el('span', 'muted', '–')); td.dataset.sort = at ?? ''; return td; };
        function row(w) {
            const own = w.own, name = el('button', 'link-button mt-name', w.name), first = el('td', 'host', name, w.description && raw('small', 'muted mt-about', w.description)), acts = el('td', 'asg-actions');
            name.type = 'button'; name.translate = w.origin === 'update'; name.addEventListener('click', () => edit(w.id));
            first.dataset.filter = first.dataset.sort = w.name;
            const type = el('td', null, el('span', 'badge outline mt-badge', w.typeText)), from = el('td', null, el('span', 'badge mt-badge mt-' + w.origin, w.originText));
            if (w.type !== 'once') type.firstChild.dataset.tip = w.text;
            const badge = own && own.state !== 'waiting' ? status(PartCls[own.state], own.stateText) : status(StateCls[w.state], w.stateText), st = el('td', null, badge, own?.note && el('small', 'muted mt-under-line', own.note));
            st.dataset.filter = st.dataset.sort = badge.textContent;
            const bin = w.canDelete ? iconButton(Icons.bin, device ? 'Wartungsfenster löschen' : 'Löschen', () => remove(w, device), 'danger') : w.assignment ? (() => { const a = el('a', 'icon-button', icon(Icons.link)); a.href = w.assignment; a.dataset.tip = 'Kommt aus einer Zuweisung und wird dort geändert.'; a.setAttribute('aria-label', 'Zur Zuweisung'); return a; })() : null;
            let tr;
            if (device) {
                const move1 = own.canJoin ? iconButton(Icons.join, 'Gerät wieder aufnehmen', () => move(w, own, false)) : iconButton(Icons.leave, own.canLeave ? 'Gerät aus Fenster entfernen' : own.why ?? '', () => move(w, own, true), 'warn');
                move1.disabled = !own.canJoin && !own.canLeave;
                if (root.dataset.maintEdit === '1') acts.append(window.bastionNeed('devices.maintenance.exempt', move1), bin ?? '');
                tr = el('tr', null, first, type, from, when(w.start, w.startAt), when(w.end ?? (w.start && 'bis auf Weiteres'), w.endAt), st, acts);
            } else {
                const customers = el('td', null, w.customers.length ? raw('span', null, w.customers.slice(0, 2).join(', ') + (w.customers.length > 2 ? ` +${w.customers.length - 2}` : '')) : el('span', 'muted', '–'), w.site && raw('small', 'muted mt-under-line', w.site));
                customers.dataset.filter = w.customers.join('\n');
                const count = el('button', 'count-badge mt-count', String(w.devices)); count.type = 'button'; count.dataset.tip = 'Geräte anzeigen'; count.addEventListener('click', () => popover(count, w));
                acts.append(bin ?? '');
                const next = when(w.next ?? w.start, w.nextAt ?? w.startAt); if (w.next || w.start) next.append(el('small', 'muted mt-under-line', w.zone));
                const cell = el('td', 'num', count); cell.dataset.sort = w.devices; cell.dataset.filter = w.devices;
                tr = el('tr', null, w.canEdit || w.canDelete ? bulk.cell(w.id, w.name, w) : bulk.cell(), first, customers, type, from, next, cell, st, acts);
            }
            tr.dataset.rowDetails = '';
            tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) edit(w.id); });
            tr.addEventListener('contextmenu', e => {
                if (e.shiftKey || e.target.closest('a')) return;
                e.preventDefault();
                const { item } = window.bastionMenu;
                window.bastionMenu(e.clientX, e.clientY, w.name, [item('open', w.canEdit ? Icons.pen : Icons.link, w.canEdit ? 'Bearbeiten' : 'Ansehen'), w.canEdit && item('toggle', Icons.power, w.enabled ? 'Ausschalten' : 'Einschalten'), own?.canLeave && item('leave', Icons.leave, 'Gerät aus Fenster entfernen'), w.canDelete && item('delete', Icons.bin, device ? 'Wartungsfenster löschen' : 'Löschen', '', 'danger')],
                    what => ({ open: () => edit(w.id), toggle: () => toggle([w], !w.enabled), leave: () => move(w, own, true), delete: () => remove(w, device) })[what]());
            });
            return tr;
        }
        function draw() {
            const hits = foot.slice(filter.apply(found()));
            body.replaceChildren(...hits.map(row));
            if (!hits.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : device ? 'Für dieses Gerät gibt es noch keine Wartung.' : 'Noch keine Wartung angelegt.'); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            if (bulk) bulk.sync();
        }
        async function load(quiet) {
            const own = quiet === true, r = await get('List', at, own);
            if (!r) return false;
            if (own && bastionFresh.busy() || bastionFresh.same(root, r) && own) return;
            rows = r.rows;
            for (const z of root.querySelectorAll('[data-maint-zone]')) z.textContent = r.zone;
            filter.refresh(); draw();
        }
        for (const x of [search, state, origin]) x?.addEventListener(x === search ? 'input' : 'change', () => { foot.reset(); draw(); });
        $('[data-maint-reload]')?.addEventListener('click', load);
        lists.push({ load, whole: !device });
        draw(); load();
        // Beginn und Ende kommen von selbst, die Liste soll das zeigen.
        bastionFresh.every(() => load(true));
    }

    /** Dasselbe Fenster aus dem Rechtsklickmenü (device-menu.js). */
    window.bastionMaintain = create;
    document.addEventListener('click', e => {
        const add = e.target.closest?.('[data-maint-new]'), open = e.target.closest?.('[data-maint-open]');
        if (!add && !open) return;
        e.preventDefault();
        (add ?? open).closest('details.menu')?.removeAttribute('open');
        if (add) create(add.dataset.maintNew); else edit(open.dataset.maintOpen);
    });
    const start = () => { for (const root of document.querySelectorAll('[data-maint-list]')) table(root); const q = new URLSearchParams(location.search); if (location.pathname === Page && q.has('open')) edit(q.get('open')); };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
