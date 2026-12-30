// Vorgaben (ab 0.113.0): die Seite „Vorgaben“ mit Liste und Bericht und die Übersicht am Gerät im Reiter „Jobs“.
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, field, input, check, token, finds, select } = window.bastionDom;
    const Page = '/baselines', Levels = [['report', 'Nur melden', 'Bastion sieht nach und meldet, was abweicht. Es ändert nichts. Damit fängst du am besten an.'], ['enforce', 'Durchsetzen', 'Bastion stellt richtig, was abweicht, und merkt sich vorher den alten Wert.'], ['off', 'Aus', 'Nichts passiert. Was Bastion schon geändert hat, stellt es zurück.']];
    const Colors = { ok: 'ok', diff: 'warn', failed: 'bad', waiting: 'outline', beaten: 'outline' }, Marks = { ok: 'ok', changed: 'info', diff: 'warn', failed: 'bad' }, Said = { ok: 'Stimmt', changed: 'Geändert', diff: 'Weicht ab', failed: 'Fehler' };
    const Icons = { dots: 'M5 12h.01M12 12h.01M19 12h.01', pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', look: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500', list: 'M4 6h16M4 12h16M4 18h16', close: 'M6 6l12 12M18 6L6 18', load: 'M12 4v11M7 11l5 5 5-5M5 20h14' };
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const link = (href, text) => { const a = raw('a', 'plain', text); a.href = href; return a; };
    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    const get = async (handler, args) => { const r = await call(url(handler, args)); if (r.ok === false) throw new Error(r.message); return r; };
    const say = e => bastionToast(e.message, 'error');
    async function act(handler, values) { let r; try { r = await call(url(handler), values); } catch (e) { r = { ok: false, message: e.message }; } bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; }
    async function save(body) {
        try {
            const r = await fetch(url('Save'), { method: 'POST', headers: { RequestVerificationToken: token(), 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            return r.headers.get('Content-Type')?.includes('json') ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    const badge = (state, text) => el('span', 'badge ' + (Colors[state] ?? 'outline'), text);
    const ago = ms => ms ? new Date(ms).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '–';
    /** Was im Einzelnen stimmt oder abweicht. */
    const details = s => el('div', 'bs-rows', s.message && raw('p', 'muted', s.message), ...s.rows.map(r => el('div', 'bs-row', el('span', 'badge ' + (Marks[r.state] ?? 'outline'), Said[r.state] ?? r.state), raw('strong', null, r.name), raw('span', 'muted', r.text))));

    // ---------- Formular ----------
    async function edit(id, start, done) {
        let c, one = null;
        try { [c, one] = await Promise.all([get('Choices'), id ? get('One', { id }) : null]); } catch (e) { say(e); return; }
        const v = one?.form ?? { name: '', description: '', level: 'report', values: {}, assignments: [], block: start ?? null };
        const f = bastionDialog(id ? 'Vorgabe bearbeiten' : 'Neue Vorgabe', 'pm-dialog bs-dialog'), error = el('p', 'av-error');
        let block = c.blocks.find(b => b.key === v.block), mask = null; error.hidden = true;
        const name = input(v.name, { max: 100 }), about = input(v.description, { max: 1000 }), slot = el('div', 'pm-stack'), rules = [...v.assignments], rows = el('div', 'pm-assignments'), add = select([]);
        name.required = true; name.translate = about.translate = false; add.dataset.search = ''; add.setAttribute('aria-label', 'Zuweisung hinzufügen');
        const levels = el('div', 'pm-choices'), group = `bs-${Date.now()}`;
        for (const [key, label, text] of Levels) { const r = el('input'); Object.assign(r, { type: 'radio', name: group, value: key, checked: key === v.level }); levels.append(el('label', 'pm-choice', r, el('span', null, el('strong', null, label), el('small', 'muted', text)))); }
        const drawRules = () => {
            rows.replaceChildren(...rules.map(r => { const t = c.targets.find(x => x.id === r); return el('div', 'pm-assignment', t ? link(t.href, t.name) : el('span', 'muted', 'Gelöschte Zuweisung'), t && !t.active && el('span', 'badge warn', 'Regel inaktiv'), iconButton(Icons.close, 'Entfernen', () => { rules.splice(rules.indexOf(r), 1); drawRules(); })); }));
            add.replaceChildren(new Option(bastionSay(rules.length ? 'Weitere Zuweisung hinzufügen …' : 'Zuweisung hinzufügen …'), ''), ...c.targets.filter(t => !rules.includes(t.id)).map(t => new Option(t.active ? t.name : `${t.name} (${bastionSay('inaktiv')})`, t.id)));
        };
        add.addEventListener('change', () => { if (add.value) { rules.push(add.value); drawRules(); } });
        function draw() {
            f.ok.hidden = !block;
            if (!block) { slot.replaceChildren(el('h3', null, 'Was soll gelten?'), window.bastionBlocks.tiles(c.blocks, null, k => { block = c.blocks.find(b => b.key === k); if (!name.value) name.value = block.label; draw(); })); return; }
            mask = window.bastionScripts.mask(block.ask, { sources: [], values: v.values });
            const other = !id && button('Etwas anderes', 'secondary small', () => { if (name.value === block.label) name.value = ''; block = null; draw(); });
            slot.replaceChildren(el('div', 'bs-what', el('span', 'bk-icon', icon(block.icon)), el('span', null, el('strong', null, block.label), el('small', 'muted', block.text)), other),
                el('p', 'muted fine', el('span', null, 'Gilt für'), ': ', raw('span', null, block.platforms.map(p => ({ windows: 'Windows', linux: 'Linux', macos: 'macOS' }[p])).join(', ')), '. ', el('span', null, block.adds ? 'Treffen mehrere Vorgaben dieser Art ein Gerät, gelten alle.' : 'Treffen mehrere Vorgaben dieser Art ein Gerät, gilt die der Zuweisung mit der höheren Priorität.')),
                el('div', 'form-row', field('Name', name), field('Beschreibung (optional)', about)), el('fieldset', 'pm-group', el('legend', null, 'Werte'), mask.box),
                el('fieldset', 'pm-group', el('legend', null, 'Stufe'), levels), el('fieldset', 'pm-group', el('legend', null, 'Zuweisungen'), rows, el('div', 'pm-add', add)));
        }
        drawRules(); draw(); f.ok.textContent = 'Speichern'; f.content.append(slot, error);
        f.ok.addEventListener('click', async () => {
            const bad = [...f.content.querySelectorAll('input, textarea, select')].find(i => !i.closest('[hidden]') && !i.checkValidity());
            if (bad) { bad.reportValidity(); return; }
            const wrong = mask.problem(), level = levels.querySelector('input:checked').value;
            if (wrong) { error.textContent = wrong; error.hidden = false; return; }
            if (level === 'enforce' && v.level !== 'enforce' && block.disturbs && !await bastionConfirm('Diese Vorgabe greift spürbar in Geräte ein. Lass sie am besten erst eine Weile nur melden.', { title: 'Wirklich durchsetzen?', ok: 'Durchsetzen' })) return;
            f.ok.disabled = true;
            const r = await save({ baseline: id ?? null, name: name.value, description: about.value, block: block.key, level, values: mask.read(), assignments: rules });
            f.ok.disabled = false;
            if (!r.ok) { error.textContent = r.message; error.hidden = false; return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
    }

    /** Fenster „Geräte“ zu einer Vorgabe. */
    async function devices(row, may) {
        const f = bastionDialog(row.name, 'pm-dialog bs-dialog'), list = el('div', 'bs-list'), q = input('', { type: 'search', placeholder: 'Gerät, Kunde oder Stand suchen …' });
        f.d.querySelector('h2').translate = false; f.d.dataset.noDirty = ''; f.ok.textContent = 'Jetzt nachsehen'; f.ok.hidden = !may; f.content.append(q, list);
        let all = [];
        const draw = () => {
            const hits = all.filter(d => finds([d.name, d.customer, d.site, d.status.text].join('\n'), q.value)), open = new Set([...list.querySelectorAll('details[open]')].map(x => x.dataset.id));
            list.replaceChildren(...hits.slice(0, 300).map(d => { const x = el('details', 'bs-device', el('summary', null, el('i', 'pm-dot' + (d.online ? ' on' : '')), link(`/devices/${d.id}?tab=jobs`, d.name), raw('span', 'muted', [d.customer, d.site].filter(Boolean).join(' · ')), el('span', 'remote-spacer'), badge(d.status.state, d.status.text), el('small', 'muted', ago(d.status.at))), details(d.status)); x.dataset.id = d.id; x.open = open.has(d.id); return x; }));
            if (!hits.length) list.append(el('p', 'muted', all.length ? 'Nichts passt zur Suche.' : 'Diese Vorgabe trifft kein Gerät.'));
        };
        const load = async () => { try { all = (await get('One', { id: row.id })).devices; draw(); } catch (e) { say(e); } };
        q.addEventListener('input', draw); f.ok.addEventListener('click', () => act('Check', { ids: row.id })); await load();
        const watch = bastionFresh.every(() => { if (!f.d.isConnected) watch.stop(); else return load(); }, { seconds: 10, always: true });
    }

    // ---------- Liste ----------
    const page = document.querySelector('[data-bs]');
    if (page?.dataset.bs === 'list') {
        const body = page.querySelector('tbody'), q = page.querySelector('[data-bs-q]');
        let rows = [], may = false, empty = null;
        const load = async () => { const r = await get('List'); if (bastionFresh.busy() && rows.length || bastionFresh.same('baselines', r) && rows.length) return; rows = r.rows; may = r.edit; if (empty !== !rows.length) page.querySelector('[data-bs-help]').open = empty = !rows.length; draw(); };
        const remove = async list => { if (await bastionConfirm(list.length === 1 ? `Die Vorgabe „${list[0].name}“ wird gelöscht. Bastion stellt auf den Geräten zurück, was es geändert hat.` : `${list.length} Vorgaben werden gelöscht. Bastion stellt auf den Geräten zurück, was es geändert hat.`, { title: 'Vorgabe löschen?', ok: 'Löschen', danger: true }) && await act('Delete', { ids: list.map(r => r.id).join(',') })) { rows = []; load(); } };
        const chosen = () => rows.filter(r => body.querySelector(`tr[data-id="${r.id}"] .sel input`)?.checked);
        async function level(list, to) {
            if (to === 'enforce' && !await bastionConfirm(list.length === 1 ? `Bastion stellt ab jetzt auf ${list[0].devices} Geräten richtig, was von „${list[0].name}“ abweicht.` : `Bastion stellt ab jetzt richtig, was von ${list.length} Vorgaben abweicht.`, { title: 'Vorgabe durchsetzen?', ok: 'Durchsetzen' })) { draw(); return; }
            await act('Level', { ids: list.map(r => r.id).join(','), level: to }); rows = []; load();
        }
        function menu(r, x, y) {
            const { item } = window.bastionMenu;
            window.bastionMenu(x, y, r.name, [item('devices', Icons.list, 'Geräte ansehen'), r.change && item('edit', Icons.pen, 'Bearbeiten') + item('check', Icons.look, 'Jetzt nachsehen'), r.change && item('delete', Icons.bin, 'Löschen', '', 'danger')],
                what => ({ devices: () => devices(r, r.change), edit: () => edit(r.id, null, () => { rows = []; load(); }), check: () => act('Check', { ids: r.id }), delete: () => remove([r]) })[what]?.());
        }
        const bar = page.querySelector('[data-bs-bulk]');
        const mark = () => { const n = chosen().length; bar.hidden = !n; bar.querySelector('span').textContent = n === 1 ? '1 ausgewählt' : `${n} ausgewählt`; };
        function draw() {
            const hits = rows.filter(r => finds([r.name, r.description, r.blockLabel, ...r.assignments.map(a => a.name)].join('\n'), q.value));
            body.replaceChildren(...hits.map(r => {
                const tick = el('input'), lvl = select(Levels.map(([k, t]) => [k, t]), r.level), dots = iconButton(Icons.dots, 'Weitere Aktionen', b => { const at = b.getBoundingClientRect(); menu(r, at.left, at.bottom); });
                tick.type = 'checkbox'; tick.disabled = !r.change; tick.setAttribute('aria-label', r.name); tick.addEventListener('change', mark); lvl.disabled = !r.change; lvl.dataset.noDirty = lvl.dataset.noDraft = ''; lvl.setAttribute('aria-label', bastionSay('Stufe'));
                lvl.addEventListener('change', () => level([r], lvl.value));
                const name = raw('button', 'pm-item-name', r.name); name.type = 'button'; name.addEventListener('click', () => r.change ? edit(r.id, null, () => { rows = []; load(); }) : devices(r, false));
                const states = el('button', 'bs-states', r.devices === r.beaten && el('span', 'muted', r.devices ? 'Überall überstimmt' : 'Kein Gerät'), r.right > 0 && badge('ok', `${r.right} stimmen`), r.differs > 0 && badge('diff', `${r.differs} weichen ab`), r.failed > 0 && badge('failed', r.failed === 1 ? '1 Fehler' : `${r.failed} Fehler`), r.waiting > 0 && badge('waiting', `${r.waiting} offen`));
                states.type = 'button'; states.addEventListener('click', () => devices(r, r.change));
                const tr = el('tr', r.level === 'off' ? 'off' : '', el('td', 'sel', tick), el('td', null, el('span', 'bs-name', icon(r.icon), name), r.description && raw('small', 'muted block', r.description)), el('td', null, r.blockLabel), el('td', null, lvl),
                    el('td', null, ...(r.assignments.length ? r.assignments.flatMap((a, i) => [i > 0 && ', ', link(a.href, a.name)]) : [el('span', 'muted', 'Keine Zuweisung')])), el('td', null, String(r.devices)), el('td', null, states), el('td', 'live-actions', dots));
                tr.dataset.id = r.id; tr.children[3].dataset.value = bastionSay(Levels.find(l => l[0] === r.level)[1]);
                tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(r, e.clientX, e.clientY); });
                return tr;
            }));
            if (!hits.length) { const td = el('td', 'empty-row', rows.length ? 'Nichts passt zur Suche.' : 'Noch keine Vorgabe angelegt.'); td.colSpan = 8; body.append(el('tr', null, td)); }
            mark();
        }
        q.addEventListener('input', draw);
        bar.addEventListener('click', e => { const what = e.target.closest('[data-bs-do]')?.dataset.bsDo, list = chosen(); if (!what || !list.length) return; if (what === 'delete') remove(list); else level(list, what); });
        document.querySelector('[data-bs-new]')?.addEventListener('click', () => edit(null, null, () => { rows = []; load(); }));
        const open = new URLSearchParams(location.search).get('open');
        load().then(() => { const r = rows.find(x => x.id === open); if (r) r.change ? edit(r.id, null, () => { rows = []; load(); }) : devices(r, false); }).catch(say);
        bastionFresh.every(load, { seconds: 15 });
    }

    // ---------- Bericht ----------
    if (page?.dataset.bs === 'report') {
        const [per, off] = page.querySelectorAll('tbody'), pick = page.querySelector('[data-bs-customer]');
        const empty = (body, n, text) => { const td = el('td', 'empty-row', text); td.colSpan = n; body.replaceChildren(el('tr', null, td)); };
        let first = true;
        const load = async () => {
            const r = await get('Report');
            if (!first && (bastionFresh.busy() || bastionFresh.same('baseline-report', r))) return;
            first = false;
            const was = pick.value; pick.replaceChildren(new Option(bastionSay('Alle Kunden'), ''), ...r.customers.map(c => new Option(c.name, c.id ?? ''))); pick.value = was;
            const mine = r.customers.filter(c => !pick.value || c.id === pick.value), name = r.customers.find(c => c.id === pick.value)?.name;
            per.replaceChildren(...mine.map(c => { const m = el('meter'); Object.assign(m, { min: 0, max: 100, value: c.percent ?? 0 }); const tr = el('tr', null, el('td', null, c.id ? link(`/customers/${c.id}`, c.name) : el('span', 'muted', 'Ohne Kunde')), el('td', null, String(c.devices)), el('td', null, el('span', 'bs-percent', m, el('strong', null, c.percent === null ? '–' : `${c.percent} %`))), el('td', null, String(c.right)), el('td', null, String(c.differs)), el('td', null, String(c.failed)), el('td', null, String(c.waiting))); tr.children[2].dataset.value = c.percent ?? -1; return tr; }));
            if (!mine.length) empty(per, 7, 'Es gilt noch keine Vorgabe.');
            const bad = r.rows.filter(x => !name || x.customer === name);
            off.replaceChildren(...bad.map(x => { const tr = el('tr', null, el('td', null, link(`/devices/${x.device}?tab=jobs`, x.name)), raw('td', null, x.customer), el('td', null, link(`/baselines?open=${x.baseline}`, x.baselineName)), el('td', null, badge(x.state, x.stateText)), el('td', null, x.message), el('td', null, ago(x.since))); tr.children[5].dataset.value = x.since ?? 0; return tr; }));
            if (!bad.length) empty(off, 6, 'Keine Abweichung.');
        };
        pick.addEventListener('change', () => { first = true; load().catch(say); });
        page.querySelector('[data-bs-file]').addEventListener('click', () => { location.href = url('ReportFile', { customer: pick.value }); });
        load().catch(say);
        bastionFresh.every(load, { seconds: 30 });
    }

    // ---------- Am Gerät ----------
    const box = document.querySelector('[data-bs-device]');
    if (box) {
        const id = box.dataset.bsDevice, body = box.querySelector('tbody'), note = box.querySelector('[data-bs-leaving]'), look = box.querySelector('[data-bs-check]');
        const load = async () => {
            if (!box.parentElement.offsetParent) return;
            const r = await get('Device', { device: id });
            if (bastionFresh.same('baselines-device', r)) return;
            look.hidden = !r.check || !r.rows.length;
            // Wo nichts gilt, stört der Bereich nur.
            box.hidden = !r.rows.length && !r.leaving.length;
            if (!box.hidden) document.querySelector('[data-jd-nothing]')?.setAttribute('hidden', '');
            note.hidden = !r.leaving.length; note.replaceChildren(el('span', null, 'Bastion stellt gerade zurück'), ': ', raw('strong', null, r.leaving.map(l => l.message ? `${l.name} (${l.message})` : l.name).join(', ')));
            body.replaceChildren(...r.rows.flatMap(x => {
                const more = el('td', null, details(x.status)), under = el('tr', 'bs-under', more), tr = el('tr', x.status.state === 'beaten' ? 'off' : '', el('td', null, link(`/baselines?open=${x.id}`, x.name)), el('td', null, x.kind), el('td', null, x.levelText), el('td', null, link(x.href, x.assignment), raw('small', 'muted', ` ${bastionSay('Priorität')} ${x.priority}`)), el('td', null, badge(x.status.state, x.status.text), x.status.state === 'beaten' && raw('small', 'muted block', x.status.message)), el('td', null, ago(x.status.at)));
                more.colSpan = 6; under.hidden = true; tr.children[5].dataset.value = x.status.at ?? 0;
                if (x.status.rows.length || x.status.message) { tr.classList.add('clickable'); tr.addEventListener('click', e => { if (!e.target.closest('a')) under.hidden = !under.hidden; }); }
                return [tr, under];
            }));
            if (!r.rows.length) { const td = el('td', 'empty-row', 'Für dieses Gerät gilt keine Vorgabe.'); td.colSpan = 6; body.replaceChildren(el('tr', null, td)); }
        };
        look.addEventListener('click', () => act('Check', { device: id }));
        load().catch(() => { });
        bastionFresh.every(load, { seconds: 10 });
    }
})();
