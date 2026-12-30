// Workflow-Editor (ab 0.111.0): Auslöser, Bedingungen und Schritte als Blöcke Wann, Wenn, Dann und Sonst. Felder: workflow-fields.js, Testlauf und Fassungen: workflow-tools.js.
(() => {
    'use strict';
    const page = document.querySelector('[data-we]'); if (!page) return;
    const $ = s => page.querySelector(s), { el, icon, button, iconButton, field, input, select, check } = window.bastionDom, K = window.bastionScripts, { raw, badge, when, withIcon } = K, W = window.bastionWorkflows, { Icons } = W;
    const data = JSON.parse($('[data-we-data]').textContent), { canEdit, block } = data, flow = $('[data-we-flow]'), side = $('[data-we-side]'), notes = $('[data-we-notes]'), Path = location.pathname;
    const Colors = { when: '#60a5fa', if: '#c084fc', then: '#34d399', else: '#fbbf24' }, Clip = 'bastion-workflow-step';
    const kindOf = { trigger: k => data.triggers.find(x => x.key === k), step: k => data.steps.find(x => x.key === k) };
    let def = {}, meta = {}, root = null, dirty = false, draft = null, view = null, texts = {}, timer = 0, turn = 0, saving = false;
    const newId = () => Array.from(crypto.getRandomValues(new Uint8Array(6)), b => b.toString(16).padStart(2, '0')).join('');
    const every = list => (list ?? []).flatMap(s => [s, ...every(s.then), ...every(s.else), ...every(s.failed)]), steps = () => [...every(def.then), ...every(def.else)];

    // ---------- Stand ----------
    const ifArea = el('div', 'asg-rule wf-cond'), ifBody = el('div', 'asg-rule-body'); ifArea.append(ifBody);
    const conds = block ? null : window.bastionConditions({ waits: false, area: ifArea, data, canEdit, emptyText: 'Keine Bedingung: Der Workflow gilt für jedes Gerät, das der Auslöser meldet.', roots: () => [root], render: drawIf, changed });
    const Empty = { op: 'and', items: [] };
    function load(s) {
        def = { triggers: [], then: [], else: [], variables: [], questions: [], maxDevices: 25, pauseMinutes: 60, onError: 'stop', reportErrors: true, ...structuredClone(s.definition ?? {}) };
        meta = { name: s.name ?? '', description: s.description ?? '', tags: [...(s.tags ?? [])], minutes: s.minutes ?? 0 };
        for (const x of [...def.triggers, ...steps()]) { x.id ||= newId(); x.with ??= {}; }
        if (conds) root = conds.prepare(conds.known(def.if?.items ? def.if : structuredClone(Empty)));
    }
    const payload = () => ({ ...meta, kind: block ? 'block' : 'workflow', definition: { ...structuredClone(def), if: conds ? conds.strip(root) : null } });
    /** Für den Entwurf im Browser: ohne Geheimes. */
    function safe() {
        const p = payload(), scripts = new Map(data.lists.script.map(s => [s.id, s.secrets]));
        for (const s of [...every(p.definition.then), ...every(p.definition.else)]) {
            for (const f of kindOf.step(s.kind)?.fields ?? []) if (f.type === 'secret' && s.with[f.key] !== '***') delete s.with[f.key];
            const hide = scripts.get(s.with.script) ?? (kindOf.step(s.kind)?.asking?.inputs ?? []).filter(i => i.type === 'password').map(i => i.name); if (!hide.length || !s.with.values) continue;
            try { const v = JSON.parse(s.with.values); for (const k of hide) delete v[k]; s.with.values = JSON.stringify(v); } catch { delete s.with.values; }
        }
        return p;
    }
    function changed(look = true) { dirty = true; paintHead(); draft?.changed(); if (look !== false) schedulePreview(); }
    function touched() { drawFlow(); changed(); }

    // ---------- Vorschau ----------
    function schedulePreview() { clearTimeout(timer); timer = setTimeout(preview, 350); }
    async function preview() {
        const mine = ++turn, r = await W.post('Preview', payload(), { page: Path, json: true }); if (mine !== turn) return;
        view = r;
        if (r.ok) { def.triggers.forEach((t, i) => { texts[t.id] = r.triggers[i]; }); for (const s of r.steps) texts[s.id] = s.item; }
        paintTexts(); drawWords();
    }
    function paintTexts() {
        for (const n of flow.querySelectorAll('[data-item]')) {
            const t = texts[n.dataset.item]; if (!t) continue;
            n.querySelector('[data-t]').textContent = t.title; n.querySelector('[data-m]').textContent = t.more ?? '';
        }
    }

    // ---------- Blöcke ----------
    const F = window.bastionWorkflowFields(data, { places });
    function places() {
        const out = [...data.placeholders]; if (block) return out;
        out.push(...def.questions.map(q => ({ key: `Eingabe.${q.key}`, text: q.label, raw: true })), ...def.variables.map(v => ({ key: `Variable.${v.name}`, text: bastionSay('Variable') })), ...data.customFields.map(f => ({ key: `Feld.${f.name}`, text: bastionSay('Eigenes Feld') })));
        for (const s of steps().filter(x => x.save)) {
            out.push({ key: `Ergebnis.${s.save}`, text: bastionSay(kindOf.step(s.kind)?.label ?? '') });
            if (s.kind !== 'script' && !s.kind.startsWith('do.')) continue;
            for (const [k, t] of [['status', 'Status'], ['meldung', 'Meldung'], ['ausgabe', 'Ausgabe']]) out.push({ key: `Ergebnis.${s.save}.${k}`, text: bastionSay(t) });
            for (const o of data.lists.script.find(x => x.id === s.with.script)?.outputs ?? []) out.push({ key: `Ergebnis.${s.save}.${o.name}`, text: o.label || o.name, raw: true });
        }
        return out;
    }
    const card = (cls, color, kind, title, sub, ...body) => { const c = el('section', `card wf-block ${cls}`, el('header', null, el('span', 'wf-kind', kind), el('h2', null, title), el('small', null, sub)), el('div', 'wf-body', ...body.filter(Boolean))); c.style.setProperty('--c', color); return c; };
    const link = () => el('div', 'wf-link');

    function drawIf() { ifBody.innerHTML = conds.renderGroup(root, true); conds.enhance(); }
    const Whens = { window: 'Erst im Wartungsfenster', strict: 'Nur in einer Wartung' };

    /** Zeile eines Auslösers oder Schritts mit Griff, Text und Knöpfen. */
    function line(x, kind, number, list, i, edit) {
        const g = icon(Icons.grip), grip = el('span', 'wf-grip', g), t = texts[x.id] ?? { title: kind?.label ?? x.kind, more: '' };
        const title = el('span', null, t.title), more = el('small', null, t.more ?? ''); title.dataset.t = more.dataset.m = ''; title.translate = more.translate = false;
        const tags = [x.save && raw('span', 'badge outline', `{Ergebnis.${x.save}}`), Whens[x.when] && badge('outline', Whens[x.when]), x.retries > 0 && badge('outline', x.retries === 1 ? 'Einmal wiederholen' : `${x.retries}-mal wiederholen`), x.onError === 'continue' && badge('outline', 'Bei Fehler weiter')].filter(Boolean);
        const text = el('div', null, title, more, tags.length > 0 && el('div', 'wf-badges', ...tags)), dots = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = dots.getBoundingClientRect(); menu(r.left, r.bottom, list, i, edit, kind); });
        const row = el('div', 'wf-step' + (['wait', 'approve'].includes(x.kind) ? ' wait' : ''), canEdit && grip, number && el('b', 'n', number), el('span', 'i', icon(kind?.icon ?? Icons.warn)), text, x.kind === 'hook' && data.id && data.may.hook && button('Webadresse', 'secondary small', tools.hook), canEdit && iconButton(Icons.pen, 'Bearbeiten', edit), canEdit && dots);
        row.dataset.item = x.id;
        if (canEdit) { row.addEventListener('dblclick', e => { if (!e.target.closest('button')) edit(); }); row.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); e.stopPropagation(); menu(e.clientX, e.clientY, list, i, edit, kind); }); }
        return { row, grip };
    }
    const copied = () => { try { return JSON.parse(sessionStorage.getItem(Clip)); } catch { return null; } };
    const fresh = s => { const c = structuredClone(s); for (const x of every([c])) x.id = newId(); return c; };
    function menu(x, y, list, i, edit, kind) {
        const m = window.bastionMenu, own = list[i], isStep = list !== def.triggers, can = why => why ? m.off(why) : '';
        m(x, y, kind?.label ?? own.kind, [[m.item('edit', Icons.pen, 'Bearbeiten')], [m.item('up', Icons.up, 'Nach oben', can(!i && 'Steht schon ganz oben.')), m.item('down', Icons.arrowDown, 'Nach unten', can(i === list.length - 1 && 'Steht schon ganz unten.')), m.item('twice', Icons.copy, 'Duplizieren')],
            ...(isStep ? [[m.item('copy', Icons.copy, 'Kopieren'), m.item('paste', Icons.plus, 'Darunter einfügen', can(!copied() && 'Kopiere zuerst einen Schritt.'))]] : []), [m.item('del', Icons.bin, 'Entfernen', '', 'danger')]], async key => {
            if (key === 'edit') { edit(); return; }
            if (key === 'up' || key === 'down') { const to = i + (key === 'up' ? -1 : 1); [list[i], list[to]] = [list[to], list[i]]; }
            else if (key === 'twice') { const c = fresh(own); for (const s of every([c])) s.save = ''; list.splice(i + 1, 0, c); }
            else if (key === 'copy') {
                const c = structuredClone(own); for (const s of every([c])) for (const f of kindOf.step(s.kind)?.fields ?? []) if (f.type === 'secret') delete s.with[f.key];
                sessionStorage.setItem(Clip, JSON.stringify(c)); bastionToast('Kopiert. Einfügen geht auch in anderen Workflows, Geheimes kommt nicht mit.', 'ok'); return;
            } else if (key === 'paste') list.splice(i + 1, 0, fresh(copied()));
            else if (key === 'del') { const inside = every([own]).length - 1; if (!await bastionConfirm(inside ? `Mit ihm fallen ${inside === 1 ? 'ein Schritt' : `${inside} Schritte`} darin weg. Es gilt, sobald du speicherst.` : 'Es gilt, sobald du speicherst.', { title: isStep ? 'Schritt entfernen?' : 'Auslöser entfernen?', ok: 'Entfernen', danger: true })) return; list.splice(i, 1); }
            touched();
        });
    }
    function sortable(box, list, rows) {
        rows.forEach(({ outer, grip }) => grip.addEventListener('pointerdown', e => window.bastionSortDrag({ start: e, item: outer, items: rows.map(r => r.outer), scroll: document.scrollingElement, done(moved) {
            if (!moved) return; const order = [...box.children].map(c => rows.findIndex(r => r.outer === c)).filter(n => n >= 0).map(n => list[n]); list.splice(0, list.length, ...order); touched();
        } })));
    }
    /** Schritte untereinander, bei Verzweigungen eingerückt. */
    function stepList(list, prefix, color, add) {
        const box = el('div', 'wf-list'), rows = [];
        list.forEach((s, i) => {
            const kind = kindOf.step(s.kind), n = `${prefix}${i + 1}`, { row, grip } = line(s, kind, n, list, i, () => stepDialog(s, kind, () => touched()));
            const sub = (title, cls, inner, p) => { const d = el('div', `wf-sub ${cls}`, el('h4', null, title), stepList(inner, p, color, 'Schritt hinzufügen')); return d; };
            const outer = el('div', 'wf-item', row,
                s.kind === 'branch' && sub('Trifft zu', 'yes', s.then ??= [], n + '.'), s.kind === 'branch' && sub('Sonst', 'no', s.else ??= [], n + 'b.'),
                s.kind === 'each' && sub('Für jedes dieser Geräte', 'yes', s.then ??= [], n + '.'), s.onError === 'steps' && sub('Wenn der Schritt fehlschlägt', 'bad', s.failed ??= [], n + 'f.'));
            rows.push({ outer, grip }); box.append(outer);
        });
        if (canEdit) sortable(box, list, rows);
        const wrap = el('div', 'wf-nest', box, !list.length && !canEdit && el('p', 'muted', 'Nichts'));
        if (canEdit) wrap.append(el('div', 'wf-add', withIcon(Icons.plus, add, 'secondary small', () => pickStep(list, prefix)), copied() && prefix === '' && withIcon(Icons.copy, 'Kopierten Schritt einfügen', 'secondary small', () => { list.push(fresh(copied())); touched(); })));
        return wrap;
    }
    function pickStep(list, prefix) {
        F.picker(data.steps.filter(k => prefix === '' || k.key !== 'each'), 'Schritt hinzufügen', Colors.then, k => {
            const s = { id: newId(), kind: k.key, with: {}, retries: 0, retryMinutes: 5, onError: '', when: 'now', save: '', confirmed: false };
            stepDialog(s, k, () => { list.push(s); touched(); }, true);
        });
    }
    function pickTrigger() { F.picker(data.triggers, 'Auslöser hinzufügen', Colors.when, k => { const t = { id: newId(), kind: k.key, with: {} }; triggerDialog(t, k, () => { def.triggers.push(t); touched(); }, true); }); }

    /** Auslöser, die auf etwas am Gerät warten. Alle anderen starten immer für sich. */
    const events = () => def.triggers.filter(t => !data.direct.includes(t.kind)).length;
    function together() {
        if (events() < 2) return null;
        const how = select([['one', 'Eines der Ereignisse genügt'], ['all', 'Alle müssen am selben Gerät zusammenkommen']], def.together > 0 ? 'all' : 'one'), n = input(String(def.together || 60), { type: 'number' }), within = el('span', 'wf-row', el('span', null, 'innerhalb von'), n, el('span', null, 'Minuten'));
        n.min = 1; n.max = 1440; n.setAttribute('aria-label', 'Minuten'); within.hidden = !def.together; how.disabled = n.disabled = !canEdit;
        const take = () => { def.together = how.value === 'all' ? Math.min(1440, Math.max(1, Math.round(Number(n.value)) || 60)) : 0; touched(); };
        how.addEventListener('change', take); n.addEventListener('change', take);
        return el('div', 'wf-row wf-together', how, within);
    }

    function drawFlow() {
        const parts = [];
        if (!block) {
            const box = el('div', 'wf-list'), rows = def.triggers.map((t, i) => { const kind = kindOf.trigger(t.kind), { row, grip } = line(t, kind, null, def.triggers, i, () => triggerDialog(t, kind, touched)); box.append(row); return { outer: row, grip }; });
            if (canEdit) sortable(box, def.triggers, rows);
            parts.push(card('', Colors.when, 'WANN', 'Auslöser', def.together > 0 && events() > 1 ? 'Alle zusammen' : 'Einer davon genügt', box, together(), !def.triggers.length && !canEdit && el('p', 'muted', 'Kein Auslöser'), canEdit && el('div', 'wf-add', withIcon(Icons.plus, 'Auslöser hinzufügen', 'secondary small', pickTrigger))), link(),
                card('if', Colors.if, 'WENN', 'Bedingungen', 'Dieselben Filter wie bei den Zuweisungen', ifArea), link());
        }
        parts.push(card('then', Colors.then, block ? 'BAUSTEIN' : 'DANN', 'Schritte', block ? 'Sie laufen dort, wo ein Workflow den Baustein benutzt' : 'Der Reihe nach, wenn alles zutrifft', stepList(def.then, '', Colors.then, 'Schritt hinzufügen')));
        if (!block) parts.push(link(), card('else', Colors.else, 'SONST', 'Schritte', 'Wenn die Bedingungen nicht zutreffen', stepList(def.else, '', Colors.else, 'Schritt hinzufügen')), extras());
        flow.replaceChildren(...parts);
    }

    // ---------- Formular und Variablen ----------
    const QuestionTypes = [['text', 'Text'], ['number', 'Zahl'], ['choice', 'Auswahl'], ['switch', 'Ja oder nein'], ['date', 'Datum'], ['password', 'Kennwort']];
    const Name = /^\p{L}[\p{L}\p{N}_]{0,39}$/u, BadName = 'Erlaubt sind Buchstaben, Ziffern und _, vorn steht ein Buchstabe. Höchstens 40 Zeichen.';
    function extras() {
        const lines = (list, text, edit, what) => el('div', 'wf-list', ...list.map((x, i) => {
            const [a, b] = text(x), row = el('div', 'wf-step', el('div', null, raw('span', null, a), raw('small', null, b)), canEdit && iconButton(Icons.pen, 'Bearbeiten', () => edit(x)), canEdit && i > 0 && iconButton(Icons.up, 'Nach oben', () => { [list[i - 1], list[i]] = [list[i], list[i - 1]]; touched(); }),
                canEdit && iconButton(Icons.bin, 'Entfernen', async () => { if (await bastionConfirm('Schritte, die den Wert benutzen, finden ihn danach nicht mehr. Es gilt, sobald du speicherst.', { title: what, ok: 'Entfernen', danger: true })) { list.splice(i, 1); touched(); } }, 'danger')); return row;
        }));
        const fold = (key, title, sub, count, ...body) => { const d = el('details', 'card wf-fold', el('summary', null, el('strong', null, title), count > 0 && badge('outline', String(count)), el('small', 'muted', sub)), el('div', 'wf-body', ...body.filter(Boolean))); d.open = open.has(key) || count > 0; d.addEventListener('toggle', () => d.open ? open.add(key) : open.delete(key)); return d; };
        const type = Object.fromEntries(QuestionTypes);
        return el('div', 'wf-extras',
            fold('q', 'Formular beim Start', 'Was Bastion beim Start von Hand und am Knopf im Agent-Fenster fragt', def.questions.length, lines(def.questions, q => [q.label || q.key, `{Eingabe.${q.key}} · ${bastionSay(type[q.type])}${q.required ? '' : ` · ${bastionSay('freiwillig')}`}`], q => questionDialog(q), 'Eingabe entfernen?'), canEdit && el('div', 'wf-add', withIcon(Icons.plus, 'Eingabe hinzufügen', 'secondary small', () => questionDialog(null)))),
            fold('v', 'Variablen', 'Werte für mehrere Schritte, auf Wunsch je Kunde anders', def.variables.length, lines(def.variables, v => { const n = Object.keys(v.customers ?? {}).length; return [`{Variable.${v.name}}`, [v.value || bastionSay('(leer)'), n && bastionSay(n === 1 ? 'bei einem Kunden anders' : `bei ${n} Kunden anders`)].filter(Boolean).join(' · ')]; }, v => variableDialog(v), 'Variable entfernen?'), canEdit && el('div', 'wf-add', withIcon(Icons.plus, 'Variable hinzufügen', 'secondary small', () => variableDialog(null)))));
    }
    const open = new Set();
    function questionDialog(q) {
        const f = K.dialog(q ? 'Eingabe bearbeiten' : 'Eingabe hinzufügen', 'lb-m'), x = q ?? { type: 'text', required: true, choices: [] }; f.content.classList.add('wf');
        const label = input(x.label ?? '', { max: 120, placeholder: 'Wie heißt der neue Mitarbeiter?' }), key = input(x.key ?? '', { max: 40, mono: true, placeholder: 'name' }), type = select(QuestionTypes, x.type), choices = input((x.choices ?? []).join('\n'), { lines: 5 }), usual = input(x.usual ?? '', { max: 500 }), must = check('Pflichtfeld', x.required !== false);
        const c = field('Auswahl, eine je Zeile', choices), u = field('Vorgabe', usual, 'Bei „Ja oder nein“ heißt es ja oder nein.'), show = () => { c.hidden = type.value !== 'choice'; u.hidden = type.value === 'password'; }; type.addEventListener('change', show); show();
        f.content.append(field('Frage', label), field('Name für die Schritte', key, 'In den Schritten steht die Antwort als {Eingabe.name}.'), field('Art', type), c, u, must); f.ok.textContent = 'Übernehmen'; label.focus();
        f.ok.onclick = () => {
            const k = key.value.trim(); if (!Name.test(k)) { f.say(BadName); return; } if (def.questions.some(o => o !== q && o.key.toLowerCase() === k.toLowerCase())) { f.say('Diesen Namen gibt es schon.'); return; }
            const next = { key: k, label: label.value.trim() || k, type: type.value, choices: type.value === 'choice' ? choices.value.split('\n').map(s => s.trim()).filter(Boolean) : [], usual: type.value === 'password' ? '' : usual.value, required: must.input.checked };
            if (next.type === 'choice' && !next.choices.length) { f.say('Trage mindestens eine Auswahl ein.'); return; }
            if (q) Object.assign(q, next); else def.questions.push(next); f.d.close(); touched();
        };
    }
    function variableDialog(v) {
        const f = K.dialog(v ? 'Variable bearbeiten' : 'Variable hinzufügen', 'lb-m'), name = input(v?.name ?? '', { max: 40, mono: true, placeholder: 'ansprechpartner' }), value = input(v?.value ?? '', { max: 4000 }), rows = el('div', 'wf-own'); f.content.classList.add('wf');
        const add = (id, text) => { const s = select([['', bastionSay('Kunde wählen …')], ...data.customers.map(c => [c.id, c.name])], id ?? ''), i = input(text ?? '', { max: 4000 }), row = el('div', 'wf-ownrow', s, i, iconButton(Icons.close, 'Entfernen', () => row.remove())); s.translate = false; s.dataset.search = ''; row.read = () => [s.value, i.value]; rows.append(row); };
        Object.entries(v?.customers ?? {}).forEach(([id, t]) => add(id, t));
        f.content.append(el('p', 'notice', 'Keine Kennwörter eintragen: Variablen stehen offen im Workflow und im Verlauf.'), field('Name', name, 'In den Schritten als {Variable.name}.'), field('Wert für alle', value), el('h4', null, 'Bei diesen Kunden anders'), rows, el('div', 'wf-add', withIcon(Icons.plus, 'Kunde hinzufügen', 'secondary small', () => add())));
        f.ok.textContent = 'Übernehmen'; name.focus();
        f.ok.onclick = () => {
            const n = name.value.trim(); if (!Name.test(n)) { f.say(BadName); return; } if (def.variables.some(o => o !== v && o.name.toLowerCase() === n.toLowerCase())) { f.say('Diesen Namen gibt es schon.'); return; }
            const own = [...rows.children].map(r => r.read()).filter(([id, t]) => id && t); if (new Set(own.map(([id]) => id)).size < own.length) { f.say('Ein Kunde steht zweimal in der Liste.'); return; }
            const next = { name: n, value: value.value, customers: Object.fromEntries(own) }; if (v) Object.assign(v, next); else def.variables.push(next); f.d.close(); touched();
        };
    }

    // ---------- Fenster für Auslöser und Schritt ----------
    function triggerDialog(t, kind, done, isNew) {
        if (!kind) { bastionToast('Diesen Auslöser gibt es in dieser Bastion-Version nicht.', 'error'); return; }
        const form = F.form(kind, t.with); if (isNew && form.empty) { done(); return; }
        const f = K.dialog(kind.label, 'lb-m'); f.content.classList.add('wf'); f.content.append(el('p', 'muted', kind.text), form.box); f.ok.textContent = isNew ? 'Hinzufügen' : 'Übernehmen';
        if (kind.key === 'hook') f.content.append(el('p', 'notice', data.id ? 'Die Adresse erstellst du am Auslöser mit dem Knopf „Webadresse“.' : 'Die Adresse erstellst du nach dem Speichern am Auslöser.'));
        f.ok.onclick = () => { const p = form.problem(); if (p) { f.say(p); return; } t.with = form.read(); f.d.close(); done(); };
    }
    const onlyLooks = w => { try { return JSON.parse(w.values || '{}').was?.value === 'check'; } catch { return false; } };
    const disturbs = (kind, w) => kind.key === 'power' ? w.op !== 'wake' : kind.key === 'service' ? w.op !== 'start' : kind.key === 'any' ? !!data.lists.operation.find(o => o.id === w.operation)?.danger : kind.disturbs && !(kind.asking && onlyLooks(w));
    function stepDialog(s, kind, done, isNew) {
        if (!kind) { bastionToast('Diesen Schritt gibt es in dieser Bastion-Version nicht.', 'error'); return; }
        const f = K.dialog(kind.label, 'lb-m wf-stepdialog'), form = F.form(kind, s.with), flowing = ['branch', 'block', 'end'].includes(kind.key); f.content.classList.add('wf'); f.ok.textContent = isNew ? 'Hinzufügen' : 'Übernehmen';
        f.content.append(el('p', 'muted', kind.text), form.box);
        let c = null;
        if (kind.key === 'branch' || kind.key === 'each') {
            const area = el('div', 'asg-rule wf-cond'), body = el('div', 'asg-rule-body'), title = el('h4', null, kind.key === 'each' ? 'Für welche Geräte?' : 'Bedingungen am Gerät'), wrap = el('div', null, title, area); area.append(body); let r;
            const inst = window.bastionConditions({ waits: false, area, data, canEdit: true, emptyText: kind.key === 'each' ? 'Ohne Bedingung sind es alle Geräte. Läuft der Workflow für ein bestimmtes Gerät, nur die desselben Kunden.' : 'Füge mindestens eine Bedingung hinzu.', roots: () => [r], render: draw, changed() { }, host: f.d });
            r = inst.prepare(inst.known(structuredClone(s.if?.items ? s.if : Empty))); function draw() { body.innerHTML = inst.renderGroup(r, true); inst.enhance(); }
            f.content.append(wrap); draw(); c = { read: () => inst.strip(r) }; const show = () => { wrap.hidden = kind.key === 'branch' && form.read().by === 'value'; }; form.box.addEventListener('change', show); show();
        }
        const sure = check('Ja, der Schritt darf das', s.confirmed), warn = el('div', 'notice warn-box', el('strong', null, 'Dieser Schritt stört Geräte oder löscht etwas.'), ' ', el('span', null, 'Er läuft später ohne weitere Rückfrage.'), sure);
        const save = input(s.save ?? '', { max: 40, mono: true, placeholder: 'platz' }), onError = select([['', 'Wie beim Workflow eingestellt'], ['stop', 'Anhalten'], ['continue', 'Trotzdem weitermachen'], ['steps', 'Andere Schritte ausführen']], s.onError ?? ''), retries = input(String(s.retries ?? 0), { type: 'number' }), pause = input(String(s.retryMinutes ?? 5), { type: 'number' }), time = select([['now', 'Sofort'], ['window', 'Erst im Wartungsfenster des Geräts, ohne Fenster sofort'], ['strict', 'Nur in einer Wartung, sonst warten']], s.when ?? 'now');
        retries.min = 0; retries.max = 10; pause.min = 1; pause.max = 1440;
        const again = el('div', 'wf-row', retries, el('span', null, 'Mal, im Abstand von'), pause, el('span', null, 'Minuten')), more = el('details', 'wf-options', el('summary', null, 'Weitere Einstellungen'), el('div', 'wf-form',
            field('Ergebnis merken als', save, 'Spätere Schritte benutzen es als {Ergebnis.name}.'), kind.device !== false && kind.device && field('Wann', time, 'Ein Wartungsfenster beginnt mit dem Wartungsmodus oder der Wartungszeit der Updates.'), field('Schlägt der Schritt fehl', onError), el('div', 'field', el('span', null, 'Vorher noch einmal versuchen'), again)));
        more.open = !!(s.save || s.onError || s.retries || (s.when && s.when !== 'now'));
        if (!flowing) f.content.append(more);
        f.content.append(warn);
        const watch = () => { warn.hidden = !disturbs(kind, form.read()); }; form.box.addEventListener('change', watch); form.box.addEventListener('input', watch); watch();
        f.ok.onclick = () => {
            const p = form.problem(); if (p) { f.say(p); return; }
            const w = form.read(), name = save.value.trim();
            if (!warn.hidden && !sure.input.checked) { f.say('Bestätige, dass der Schritt Geräte stören oder etwas löschen darf.'); return; }
            if (name && !Name.test(name)) { more.open = true; f.say(BadName); return; }
            if (name && steps().some(o => o !== s && o.save?.toLowerCase() === name.toLowerCase())) { more.open = true; f.say('Ein anderer Schritt merkt sich schon ein Ergebnis unter diesem Namen.'); return; }
            const rule = c?.read(); if (kind.key === 'branch' && w.by !== 'value' && !rule.items.length) { f.say('Füge mindestens eine Bedingung hinzu.'); return; }
            const asked = onError.value === 'steps' && s.onError !== 'steps';
            Object.assign(s, { with: w, save: name, onError: onError.value, retries: Math.min(10, Math.max(0, Number(retries.value) || 0)), retryMinutes: Math.min(1440, Math.max(1, Number(pause.value) || 5)), when: time.value, confirmed: !warn.hidden && sure.input.checked, if: rule ?? null });
            f.d.close(); done(); if (asked) bastionToast('Unter dem Schritt steht jetzt, was bei einem Fehler geschieht. Füge dort Schritte hinzu.', 'info', 7000);
        };
    }

    // ---------- Seite rechts ----------
    const words = el('section', 'card'), limits = el('section', 'card'), about = el('section', 'card'), rights = el('section', 'card');
    function drawAbout() {
        const name = input(meta.name, { max: 120, placeholder: block ? 'Name des Bausteins' : 'Name des Workflows' }), text = input(meta.description, { lines: 2, max: 1000 }), tags = el('div', 'wf-tags'), next = input('', { max: 40, placeholder: 'Tag hinzufügen' }), minutes = input(String(meta.minutes || ''), { type: 'number', placeholder: '0' });
        minutes.min = 0; name.dataset.weName = '';
        for (const i of [name, text, next, minutes]) i.disabled = !canEdit;
        name.addEventListener('input', () => { meta.name = name.value; changed(false); }); text.addEventListener('input', () => { meta.description = text.value; changed(false); }); minutes.addEventListener('input', () => { meta.minutes = Math.max(0, Number(minutes.value) || 0); changed(false); });
        const draw = () => tags.replaceChildren(...meta.tags.map(t => { const b = raw('span', 'badge outline', t); if (canEdit) { const x = el('button', 'wf-x', '×'); x.type = 'button'; x.setAttribute('aria-label', bastionSay('Entfernen')); x.addEventListener('click', () => { meta.tags = meta.tags.filter(o => o !== t); draw(); changed(false); }); b.append(x); } return b; }));
        const add = () => { const t = next.value.trim(); next.value = ''; if (t && !meta.tags.some(o => o.toLowerCase() === t.toLowerCase())) { meta.tags.push(t); draw(); changed(false); } };
        next.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); add(); } }); next.addEventListener('blur', add); draw();
        window.bastionTags.suggest(next, { extra: data.ownTags, taken: () => meta.tags, pick: t => { next.value = t; add(); next.focus(); } });
        about.replaceChildren(...[el('h3', null, 'Angaben'), field('Name', name), field('Beschreibung', text), el('div', 'field', el('span', null, 'Tags'), tags, canEdit && next), !block && field('Gesparte Minuten je Gerät', minutes, 'Für die Auswertung: So lange hättest du von Hand gebraucht.')].filter(Boolean));
    }
    const Pauses = [[0, 'Sofort, ohne Pause'], [15, '15 Minuten'], [60, '1 Stunde'], [240, '4 Stunden'], [1440, '1 Tag'], [10080, '1 Woche'], [43200, '30 Tage']];
    function drawLimits() {
        const max = input(String(def.maxDevices), { type: 'number' }), list = Pauses.some(([n]) => n === def.pauseMinutes) ? Pauses : [...Pauses, [def.pauseMinutes, `${def.pauseMinutes} Minuten`]], pause = select(list.map(([n, t]) => [String(n), t]), String(def.pauseMinutes)), wrong = select([['stop', 'Anhalten'], ['continue', 'Trotzdem weitermachen']], def.onError), report = check('Bei Fehlern melden', def.reportErrors !== false);
        max.min = 1; max.max = 5000; for (const i of [max, pause, wrong, report.input]) i.disabled = !canEdit;
        max.addEventListener('input', () => { def.maxDevices = Math.max(1, Number(max.value) || 1); changed(false); }); pause.addEventListener('change', () => { def.pauseMinutes = Number(pause.value); changed(false); }); wrong.addEventListener('change', () => { def.onError = wrong.value; changed(); }); report.input.addEventListener('change', () => { def.reportErrors = report.input.checked; changed(false); });
        limits.replaceChildren(el('h3', null, 'Grenzen'), field('Höchstens so viele Geräte je Auslöser', max), field('Dasselbe Gerät frühestens wieder nach', pause), field('Schlägt ein Schritt fehl', wrong), report, el('span', 'muted', 'Sind es mehr Geräte, läuft nichts und du bekommst eine Meldung. Löst ein Workflow sich selbst oder einen anderen im Kreis aus, stoppt Bastion ihn.'));
    }
    function drawWords() {
        const v = view, list = (title, cls, items) => items.length > 0 && el('div', `notice ${cls}`, el('strong', null, title), el('ul', null, ...items));
        words.replaceChildren(...[el('h3', null, 'In Worten'), !v ? el('p', 'muted', 'Wird geladen …') : !v.ok ? el('p', 'av-error', v.message) : el('p', null, v.words),
            v?.ok && v.hits != null && el('span', 'muted', el('span', null, v.hits === 1 ? 'Trifft gerade auf ein Gerät zu.' : `Trifft gerade auf ${v.hits} von ${v.total} Geräten zu.`), ' ', canEdit && (() => { const b = el('button', 'link-button', 'Ansehen'); b.type = 'button'; b.addEventListener('click', tools.test); return b; })()),
            v?.ok && v.next && el('span', 'muted', `Nächster Lauf nach Zeitplan: ${when(v.next)}`), v?.ok && list('Das fehlt noch', 'warn-box', v.missing.map(t => el('li', null, t))),
            v?.ok && list('Widerspruch', 'warn-box', v.conflicts.map(c => { const a = el('a', 'plain', c.text); a.href = `/workflows/${c.id}`; return el('li', null, a); }))].filter(Boolean));
        const s = data.state;
        rights.replaceChildren(...[el('h3', null, 'Rechte'), el('span', 'muted', s.owner && !dirty ? `Läuft mit den Rechten von ${s.owner}, zuletzt geändert am ${when(s.updated)}. Fehlt eines davon später, hält der Workflow an und sagt, welches.` : 'Läuft mit den Rechten dessen, der ihn speichert. Fehlt eines davon später, hält der Workflow an und sagt, welches.'),
            v?.ok && v.rights.length > 0 && el('div', 'wf-tags', ...[...new Set(v.rights)].map(r => badge(v.lacks.includes(r) ? 'bad' : 'outline', r))), v?.ok && v.lacks.length > 0 && el('p', 'av-error', 'Die roten Rechte fehlen dir. Entferne die Schritte dazu oder bitte jemanden mit diesen Rechten, den Workflow zu speichern.')].filter(Boolean));
    }

    // ---------- Kopf ----------
    const tools = window.bastionWorkflowTools({ page: Path, payload, data, isDirty: () => dirty, load: () => { dirty = false; draft?.saved(); location.reload(); } });
    const save = canEdit && withIcon(Icons.ok, 'Speichern', '', () => store()), sw = el('label', 'asg-switch'), active = el('input'); active.type = 'checkbox'; active.setAttribute('role', 'switch'); sw.append(active, el('span', 'asg-switch-track'), ' ', el('span', null, 'Aktiv'));
    function paintHead() {
        $('[data-we-title]').textContent = meta.name || bastionSay(block ? 'Neuer Baustein' : 'Neuer Workflow'); $('[data-we-title]').translate = false; $('[data-we-crumb]').textContent = meta.name || ''; $('[data-we-about]').textContent = meta.description;
        active.checked = data.state.enabled; active.disabled = !data.may.switch || (!canEdit && !data.id); if (save) save.disabled = saving || !dirty;
    }
    function drawNotes() {
        const s = data.state;
        notes.replaceChildren(...[
            s.unchecked && el('div', 'notice warn-box', el('strong', null, 'Ungeprüft.'), ' ', el('span', null, s.origin === 'ai' ? 'Diesen Workflow hat eine KI entworfen. Sieh dir jeden Schritt an, bevor du ihn einschaltest.' : 'Dieser Workflow kommt von außen. Sieh dir jeden Schritt an, bevor du ihn einschaltest.'), s.todo?.length > 0 && el('ul', null, ...s.todo.map(t => el('li', null, t)))),
            s.problem && el('div', 'notice warn-box', el('strong', null, 'Angehalten.'), ' ', el('span', null, s.problem)),
        ].filter(Boolean));
    }
    async function store(enable) {
        if (saving) return; if (!meta.name.trim()) { bastionToast('Gib zuerst einen Namen ein.', 'error'); about.querySelector('[data-we-name]').focus(); active.checked = data.state.enabled; return; }
        saving = true; paintHead();
        const body = payload(), r = await W.post('Save', body, { page: Path, json: true, args: { enable } }); saving = false;
        if (!r.extra) { bastionToast(r.message, 'error', 9000); paintHead(); return; }
        dirty = false; draft?.saved(safe()); try { if (r.message) sessionStorage.setItem('bastion-we', JSON.stringify({ text: r.message, ok: r.ok })); } catch { }
        if (!data.id) { location.replace(`/workflows/${r.extra.id}`); return; }
        sessionStorage.removeItem('bastion-we'); bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 9000);
        const e = r.extra; Object.assign(data.state, { definition: e.definition, enabled: e.enabled, number: e.number, updated: e.updated, by: e.by, owner: e.by, problem: null, unchecked: data.state.unchecked && !e.enabled }); draw({ ...meta, definition: e.definition });
        draft?.saved(safe());
    }
    active.addEventListener('change', async () => {
        const on = active.checked; if (dirty || !data.id) { store(on); return; }
        const r = await W.act('Switch', { id: data.id, on }); if (r.ok) { data.state.enabled = on; if (on) { data.state.unchecked = false; data.state.problem = null; } } paintHead(); drawNotes();
    });
    const more = iconButton(Icons.dots, 'Weitere Aktionen', () => {
        const m = window.bastionMenu, r = more.getBoundingClientRect(), may = window.bastionMay;
        m(r.left, r.bottom, meta.name, [[!block && data.may.run && m.item('run', Icons.run, 'Jetzt ausführen'), m.item('versions', Icons.hist, 'Fassungen')].filter(Boolean), [canEdit && m.item('copy', Icons.copy, 'Duplizieren'), m.item('export', Icons.down, 'Exportieren'), window.bastionShare && may('workflows.share') && m.item('share', Icons.share ?? Icons.web, 'Mit der Community teilen')].filter(Boolean),
            may('workflows.delete') ? [m.item('del', Icons.bin, 'Löschen', '', 'danger')] : []].filter(g => g.length), async key => {
            if (key === 'versions') tools.versions(); else if (key === 'export') location.href = W.url('Export', { ids: data.id });
            else if (key === 'run') { if (dirty) bastionToast('Speichere zuerst, ausgeführt wird immer die gespeicherte Fassung.', 'info'); else W.start({ id: data.id }); }
            else if (key === 'share') window.bastionShare('workflow', data.id, meta.name);
            else if (key === 'copy') { if (dirty && !await bastionConfirm('Kopiert wird der gespeicherte Stand.', { title: 'Ohne deine Änderungen duplizieren?', ok: 'Duplizieren' })) return; const a = await W.act('Copy', { id: data.id }); if (a.ok) location.href = `/workflows/${a.extra.id}`; }
            else if (key === 'del' && await bastionConfirm('Alle Fassungen verschwinden mit. Laufende Läufe halten an, der Verlauf bleibt.', { title: `„${meta.name}“ löschen?`, ok: 'Löschen', danger: true })) { const a = await W.act('Delete', { ids: data.id }); if (a.ok) { dirty = false; draft?.saved(); location.replace('/workflows' + (block ? '?tab=blocks' : '')); } }
        });
    });
    function draw(s) { load(s); drawFlow(); if (!block) { drawIf(); drawLimits(); } drawAbout(); drawWords(); drawNotes(); paintHead(); preview(); }

    $('[data-we-actions]').append(...[!block && sw, !block && canEdit && withIcon(Icons.flask, 'Testlauf', 'secondary', tools.test), !block && data.id && withIcon(Icons.hist, 'Verlauf', 'secondary', () => W.runs({ workflow: data.id, title: meta.name })), save, data.id && more].filter(Boolean));
    side.append(...[words, about, !block && limits, rights].filter(Boolean));
    document.addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && e.key === 's' && save && !document.querySelector('dialog[open]')) { e.preventDefault(); if (!save.disabled) store(); } });
    draw(data.state);
    if (canEdit) {
        // Eine Vorlage ist schon etwas, das sich speichern lässt.
        if (!data.id && data.state.name) { dirty = true; paintHead(); }
        draft = window.bastionDraft({ key: Path + location.search, base: safe(), isDirty: () => dirty, read: safe, before: notes, apply(d) { draw(d); changed(); } }); draft.offer();
    }
    try { const m = JSON.parse(sessionStorage.getItem('bastion-we')); sessionStorage.removeItem('bastion-we'); if (m) addEventListener('load', () => bastionToast(m.text, m.ok ? 'ok' : 'error', m.ok ? undefined : 9000)); } catch { }
})();
