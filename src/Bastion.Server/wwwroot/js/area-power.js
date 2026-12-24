// Bastion RMM – Energieeinstellungen ansehen und ändern (ab 0.71.0), an einem Gerät oder für mehrere auf einmal aus dem Inventar.
(() => {
    'use strict';
    const { el, button, field, select } = window.bastionDom, { send, later, notice } = window.bastionAreas;
    const Area = 'sys.power', Keep = '';
    const Plans = { balanced: ['381b4222-f694-41f0-9685-ff5bb260df2e', 'Ausbalanciert'], high: ['8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c', 'Höchstleistung'], saver: ['a1841308-3541-4fab-bc81-f71556f20b4a', 'Energiesparmodus'], ultimate: ['e9a42b02-d5df-448d-aa00-03f14749eb61', 'Ultimative Leistung'] };
    const Times = [60, 120, 180, 300, 600, 900, 1200, 1500, 1800, 2700, 3600, 7200, 10800, 14400, 18000];
    const Groups = [
        ['Zeiten', [['screen', 'Bildschirm ausschalten nach', 'time'], ['sleep', 'Energie sparen nach', 'time'], ['hibernate', 'Ruhezustand nach', 'time']]],
        ['Tasten und Zuklappen', [['button', 'Beim Drücken des Netzschalters', 'action'], ['sleepbutton', 'Beim Drücken der Energiespartaste', 'action'], ['lid', 'Beim Zuklappen', 'action']]],
        ['Herunterfahren und Energiemenü', [['fast', 'Schnellstart', 'switch', 'Windows fährt schneller hoch, schließt beim Herunterfahren aber nicht alles. Updates und Treiber brauchen dann manchmal „Neu starten“.'], ['hibernation', 'Ruhezustand möglich', 'switch', 'Ohne ihn gibt es auch keinen Schnellstart. Die Datei hiberfil.sys belegt dafür einige GB.'],
            ['menusleep', '„Energie sparen“ im Energiemenü', 'switch'], ['menuhibernate', '„Ruhezustand“ im Energiemenü', 'switch'], ['menulock', '„Sperren“ im Profilmenü', 'switch']]],
    ];
    const Actions = platform => [[0, 'Nichts unternehmen'], [1, 'Energie sparen'], [2, 'Ruhezustand'], [3, 'Herunterfahren'], ...(platform === 'linux' ? [[5, 'Sperren']] : platform === 'windows' ? [[4, 'Bildschirm ausschalten']] : [])];
    const time = s => { if (!s) return 'Nie'; const h = Math.floor(s / 3600), m = Math.floor(s % 3600 / 60), r = s % 60; return [h && (h === 1 ? '1 Stunde' : `${h} Stunden`), m && (m === 1 ? '1 Minute' : `${m} Minuten`), r && `${r} Sekunden`].filter(Boolean).join(' '); };
    const show = (type, v) => type === 'time' ? time(v) : type === 'switch' ? v ? 'Ein' : 'Aus' : [...Actions('linux'), [4, 'Bildschirm ausschalten']].find(a => a[0] === v)?.[1] ?? 'Unbekannt';
    const plans = r => (r.plans || '').split('\n').filter(Boolean).map(l => l.split('|')), locked = r => new Set((r.locked || '').split(' ').filter(Boolean));
    const has = (r, key) => r[key] !== undefined && r[key] !== null, sides = type => type === 'switch' ? [''] : ['_ac', '_dc'];

    /** Auswahl der Zeit mit einem eigenen Wert am Ende. */
    function timeSelect(value, mixed) {
        const all = value > 0 && !Times.includes(value) ? [...Times, value].sort((a, b) => a - b) : Times;
        const s = select([...(mixed ? [[Keep, 'Nicht ändern']] : []), ...all.map(t => [t, time(t)]), [0, 'Nie'], ['own', 'Andere Zeit …']], mixed ? Keep : value);
        let last = s.value;
        s.addEventListener('change', async () => {
            if (s.value !== 'own') { last = s.value; return; }
            const text = await window.bastionPrompt('Nach wie vielen Minuten?', '', { title: 'Andere Zeit', label: 'Minuten', maxLength: 4, ok: 'Übernehmen' }), n = Math.round(Number(String(text ?? '').replace(',', '.')) * 60);
            if (text === null || text === undefined) s.value = last;
            else if (!(n >= 60 && n <= 86400)) { window.bastionToast('Möglich ist eine Minute bis 24 Stunden (1440 Minuten).', 'error'); s.value = last; }
            else { if (![...s.options].some(o => o.value === String(n))) s.insertBefore(new Option(time(n), n), [...s.options].find(o => o.value === '0' || Number(o.value) > n)); s.value = last = String(n); }
        });
        return s;
    }

    /** targets = [{ ctx, row }]. Bei mehreren Geräten steht überall „Nicht ändern“. */
    function dialog(targets, done) {
        const many = targets.length > 1, { ctx, row } = targets[0], rows = targets.map(t => t.row), mine = many ? new Set() : locked(row);
        const w = window.bastionDialog(many ? `Energieeinstellungen für ${targets.length} Geräte` : `Energieeinstellungen von ${ctx.name}`, 'wide power-dialog');
        const inputs = new Map(), battery = rows.some(r => r.battery === 1);
        const platforms = new Set(targets.map(t => t.ctx.platform)), windows = platforms.has('windows');
        // Pläne, die Windows mitbringt, lassen sich auch wählen, wenn sie auf dem Gerät gerade fehlen.
        const own = many ? [] : plans(row), offered = many ? Object.entries(Plans).map(([k, p]) => [k, p[1]]) : [...own, ...(ctx.platform === 'windows' ? Object.values(Plans).filter(p => !own.some(o => o[0].toLowerCase() === p[0])).map(p => [p[0], `${p[1]} (neu anlegen)`]) : [])];
        const plan = offered.length && (many ? rows.some(r => r.plan) : row.plan) ? select([...(many ? [[Keep, 'Nicht ändern']] : []), ...offered], many ? Keep : row.plan) : null;
        if (plan && mine.has('plan')) plan.disabled = true;
        const parts = [];
        if (!many && !ctx.online) parts.push(later(ctx));
        if (many) parts.push(el('p', 'muted fine', targets.map(t => t.ctx.name).join(', ')), notice('info-box', 'Bastion ändert nur, was du hier auswählst. Was es auf einem Gerät nicht gibt, lässt es dort aus. Geräte, die offline sind, bekommen die Änderung beim nächsten Verbinden.'));
        if (mine.size) parts.push(notice('info-box', 'Ausgegraute Einstellungen legt eine Gruppenrichtlinie fest. Sie lassen sich nur dort ändern.'));
        if (plan) parts.push(field('Energiesparplan', plan, !many && ctx.platform === 'windows' ? 'Die Zeiten und Tasten unten gelten für den gewählten Plan.' : null));
        for (const [title, list] of Groups) {
            const there = list.filter(([key, , type]) => sides(type).some(s => rows.some(r => has(r, key + s))));
            if (!there.length) continue;
            const split = there[0][2] !== 'switch' && battery, box = el('div', 'power-grid' + (split ? ' split' : ''));
            if (split) box.append(el('span'), el('strong', null, 'Netzbetrieb'), el('strong', null, 'Akku'));
            for (const [key, label, type, hint] of there) {
                box.append(el('span', 'power-label', label, hint && el('small', 'muted', hint)));
                for (const s of type === 'switch' ? [''] : split ? ['_ac', '_dc'] : ['_ac']) {
                    const k = key + s;
                    if (!rows.some(r => has(r, k))) { box.append(el('span', 'muted', '—')); continue; }
                    const value = row[k], input = type === 'time' ? timeSelect(value, many) : select([...(many ? [[Keep, 'Nicht ändern']] : []), ...(type === 'switch' ? [[1, 'Ein'], [0, 'Aus']] : Actions(platforms.size === 1 ? ctx.platform : '').filter(a => key !== 'lid' || a[0] !== 4))], many ? Keep : value);
                    input.setAttribute('aria-label', label + (split ? s === '_ac' ? ', Netzbetrieb' : ', Akku' : ''));
                    if (mine.has(k)) { input.disabled = true; input.dataset.tip = 'Festgelegt durch eine Gruppenrichtlinie'; }
                    inputs.set(k, input);
                    box.append(input);
                }
            }
            parts.push(el('h3', 'share-title', title), box);
        }
        if (row.note && !many) parts.push(el('p', 'muted fine', row.note));
        w.content.append(...parts);
        w.ok.textContent = many ? 'Für alle ändern' : 'Speichern';
        w.ok.addEventListener('click', async () => {
            const changed = plan && !plan.disabled && plan.value !== (many ? Keep : row.plan), values = {};
            // Wechselt der Plan, gelten die gezeigten Werte für den neuen. Ohne eigene Änderung behält er seine.
            for (const [k, i] of inputs) if (!i.disabled && i.value !== Keep && (many || Number(i.value) !== row[k])) values[k] = Number(i.value);
            if (!changed && !Object.keys(values).length) { window.bastionToast('Du hast nichts geändert.', 'info'); return; }
            const order = { plan: changed ? plan.value : null, reset: false, values, planName: changed ? plan.selectedOptions[0].text.replace(' (neu anlegen)', '') : null }, text = w.ok.textContent;
            w.ok.disabled = true; w.ok.textContent = 'Wird ausgeführt …';
            if (many) { await each(targets, order, n => { w.ok.textContent = `${n} von ${targets.length} …`; }); w.d.close(); done?.(); return; }
            const r = await send(ctx, Area, 'save', order);
            w.ok.disabled = false; w.ok.textContent = text;
            if (r.ok) w.d.close();
        });
    }
    /** Höchstens fünf Geräte gleichzeitig, danach eine Meldung für alle. */
    async function each(targets, order, step) {
        const queue = [...targets], failed = [];
        let good = 0, waiting = 0, n = 0;
        await Promise.all(Array.from({ length: 5 }, async () => {
            for (let t; t = queue.shift();) {
                const r = await send({ ...t.ctx, done: null }, Area, 'save', order, { quiet: true });
                if (!r.ok) failed.push(`${t.ctx.name}: ${r.message}`); else if (r.queued) waiting++; else good++;
                step(++n);
            }
        }));
        const said = [good && `${good} ${good === 1 ? 'Gerät' : 'Geräte'} geändert`, waiting && `${waiting} vorgemerkt`].filter(Boolean).join(', ');
        if (said) window.bastionToast(said + '.', 'ok');
        if (failed.length) window.bastionToast(failed.slice(0, 5).join('\n') + (failed.length > 5 ? `\nund ${failed.length - 5} weitere` : ''), 'error', 12000);
    }

    const reset = (r, ctx) => async () => { if (await window.bastionConfirm(`Alle Einstellungen des Plans „${r.title}“ auf ${ctx.name} auf die Vorgaben von Windows zurücksetzen? Auch Zeiten und Tasten, die hier nicht stehen.`, { title: 'Plan zurücksetzen', ok: 'Zurücksetzen', danger: true })) await send(ctx, Area, 'save', { plan: null, reset: true, values: {} }); };

    function view() {
        const box = el('div', 'power-view');
        return { box, set(data, ctx) {
            const r = data[0], fixed = locked(r), battery = r.battery === 1, lock = k => fixed.has(k) && el('span', 'badge info', 'Gruppenrichtlinie');
            const cards = Groups.map(([title, list]) => {
                const there = list.filter(([key, , type]) => sides(type).some(s => has(r, key + s)));
                if (!there.length) return null;
                const split = battery && there.some(([key]) => has(r, key + '_dc')), t = el('table', 'power-table'), body = el('tbody');
                if (split) t.append(el('thead', null, el('tr', null, el('th'), el('th', null, 'Netzbetrieb'), el('th', null, 'Akku'))));
                for (const [key, label, type] of there) body.append(el('tr', null, el('th', null, label), ...(type === 'switch' ? [''] : split ? ['_ac', '_dc'] : ['_ac']).map(s => el('td', null, has(r, key + s) ? type === 'switch' ? el('span', 'badge ' + (r[key] ? 'ok' : ''), show(type, r[key])) : show(type, r[key + s]) : '—', lock(key + s) && ' ', lock(key + s)))));
                t.append(body);
                return el('section', 'power-card', el('h3', null, title), t);
            }).filter(Boolean);
            box.replaceChildren(...[el('div', 'power-head', el('div', null, el('span', 'muted fine', 'Energiesparplan'), el('strong', null, r.title), lock('plan')),
                ctx.can('save') && el('div', 'power-buttons', r.reset === 1 && !fixed.has('plan') && button('Zurücksetzen …', 'secondary small', reset(r, ctx)), button('Ändern …', 'small', () => dialog([{ ctx, row: r }])))),
            el('div', 'power-cards', ...cards), r.note && el('p', 'muted fine', r.note)].filter(Boolean));
        } };
    }

    window.bastionAreas.add(Area, {
        view,
        row: (r, ctx) => ctx.can('save') ? [{ key: 'edit', label: 'Ändern …', run: () => dialog([{ ctx, row: r }]) }, r.reset === 1 && !locked(r).has('plan') && { key: 'reset', label: 'Plan zurücksetzen …', icon: 'M4 12a8 8 0 1 0 2.5-5.8M4 4v5h5', run: reset(r, ctx) }].filter(Boolean) : [],
        bulk: ctx => ctx.can('save') ? { one: 'Gerät', many: 'Geräte', name: r => r.title, locked: () => false, actions: [{ label: 'Energie ändern …', run: (list, done) => dialog(list, done) }] } : null,
    });
})();
