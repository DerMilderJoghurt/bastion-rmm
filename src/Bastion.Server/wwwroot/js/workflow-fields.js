// Workflows: Eingabefelder für Auslöser und Schritte. Welche Felder es gibt, steht im WorkflowCatalog auf dem Server.
//   bastionWorkflowFields(data, { places, hook }) → { form(kind, with), picker(kinds, titel), text(wert) }
//   form liefert { box, read(), problem() }, places() die Platzhalter, die an dieser Stelle gehen
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, field, input, select, check, finds } = window.bastionDom, K = window.bastionScripts, { raw, badge, when, withIcon } = K, W = window.bastionWorkflows, { Icons } = W;
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'];

    window.bastionWorkflowFields = (data, { places, me }) => {
        const Lists = new Set(['job', 'field', 'script', 'site', 'role', 'user', 'workflow', 'block', 'assignment', 'controller', 'operation', 'model']);
        const Empty = { model: 'Das erste aus den Einstellungen', job: 'Job wählen …', field: 'Feld wählen …', site: 'Standort wählen …', role: 'Rolle wählen …', user: 'Benutzer wählen …', workflow: 'Workflow wählen …', block: 'Baustein wählen …', assignment: 'Zuweisung wählen …', controller: 'Domänencontroller wählen …', operation: 'Funktion wählen …' };

        /** Text mit einem Knopf für Platzhalter. */
        function text(value, { lines, placeholder, max = 4000 } = {}) {
            const i = input(value, { lines, max, placeholder }), pick = iconButton(Icons.plus, 'Platzhalter einfügen', () => {
                const all = places(), r = pick.getBoundingClientRect(), box = el('div', 'wf-places'), q = input('', { type: 'search', placeholder: 'Platzhalter suchen …' }), list = el('div', 'wf-placelist'), host = pick.closest('dialog') || document.body;
                const close = () => { box.remove(); document.removeEventListener('mousedown', away, true); }, away = e => { if (!box.contains(e.target)) close(); };
                const draw = () => list.replaceChildren(...all.filter(p => finds(`${p.key} ${p.text}`, q.value)).map(p => { const b = el('button', null, raw('code', null, `{${p.key}}`), p.raw ? raw('small', null, p.text) : el('small', null, p.text)); b.type = 'button'; b.addEventListener('click', () => { const at = i.selectionStart ?? i.value.length, to = i.selectionEnd ?? at; i.setRangeText(`{${p.key}}`, at, to, 'end'); i.dispatchEvent(new Event('input', { bubbles: true })); close(); i.focus(); }); return b; }));
                q.dataset.noDirty = ''; q.addEventListener('input', draw); q.addEventListener('keydown', e => { if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); i.focus(); } else if (e.key === 'Enter') { e.preventDefault(); list.querySelector('button')?.click(); } });
                draw(); box.append(q, list); host.append(box); box.style.top = `${Math.min(r.bottom + 4, innerHeight - box.offsetHeight - 8)}px`; box.style.left = `${Math.max(8, Math.min(r.right - box.offsetWidth, innerWidth - box.offsetWidth - 8))}px`; q.focus(); setTimeout(() => document.addEventListener('mousedown', away, true));
            }, 'small');
            return { box: el('div', 'wf-fill' + (lines ? ' area' : ''), i, pick), input: i };
        }

        function schedule(value) {
            let p; try { p = JSON.parse(value || 'null'); } catch { p = null; } p ??= { mode: 'every', minutes: 360, times: ['07:00'], days: 127, day: 1 };
            const units = [[1440, 'Tage'], [60, 'Stunden'], [1, 'Minuten']], fit = units.find(([n]) => p.minutes % n === 0) ?? units[2];
            const mode = select([['every', 'Immer wieder'], ['times', 'An Wochentagen'], ['month', 'Einmal im Monat']], p.mode), n = input(String(p.minutes / fit[0]), { type: 'number' }), unit = select(units.map(([v, t]) => [String(v), t]), String(fit[0]));
            const times = input((p.times ?? ['07:00']).join(', '), { placeholder: '07:00, 19:00' }), day = input(String(p.day ?? 1), { type: 'number' }); n.min = 1; day.min = 1; day.max = 28; let days = p.days ?? 127;
            const week = el('div', 'asg-days', ...Days.map((d, i) => { const b = el('button', null, d); b.type = 'button'; const paint = () => { b.classList.toggle('on', !!(days >> i & 1)); b.setAttribute('aria-pressed', !!(days >> i & 1)); }; b.addEventListener('click', () => { days ^= 1 << i; paint(); b.dispatchEvent(new Event('change', { bubbles: true })); }); paint(); return b; }));
            const every = el('div', 'wf-row', el('span', null, 'Alle'), n, unit), clock = field('Uhrzeiten', times, `Mehrere mit Komma trennen. Es gilt die Zeitzone des Servers (${data.zone}).`), month = el('div', 'wf-row', el('span', null, 'Am'), day, el('span', null, '. Tag des Monats')), box = el('div', 'wf-plan', mode, every, week, month, clock);
            const show = () => { every.hidden = mode.value !== 'every'; week.hidden = mode.value !== 'times'; month.hidden = mode.value !== 'month'; clock.hidden = mode.value === 'every'; }; mode.addEventListener('change', show); show();
            return { box, read: () => JSON.stringify(mode.value === 'every' ? { mode: 'every', minutes: Math.round(Number(n.value) * Number(unit.value)) || 0 } : { mode: mode.value, times: times.value.split(/[,;\s]+/).filter(Boolean).map(t => t.length === 4 ? '0' + t : t), days, day: Number(day.value) || 1 }) };
        }

        /** Paket suchen, je Paketquelle ein Reiter. */
        function pack(value) {
            const p = window.bastionPackagePick(data.packageSources, value ? [{ id: value, name: '' }] : []);
            return { box: p.box, read: () => p.items()[0]?.id ?? '' };
        }

        function tag(value) {
            const i = input(value, { max: 40, placeholder: 'Tag' }), box = el('div', null, i);
            window.bastionTags.suggest(i, { extra: data.tags });
            return { box, read: () => i.value.trim() };
        }

        function control(f, value, all, kind) {
            switch (f.type) {
                case 'choice': { const s = select(f.choices, value || f.usual); return { node: s, read: () => s.value }; }
                case 'number': { const i = input(value || f.usual, { type: 'number' }); i.min = 0; return { node: i, read: () => i.value }; }
                case 'area': case 'text': { const t = text(value, { lines: f.type === 'area' ? 4 : 0, placeholder: '' }); return { node: t.box, input: t.input, read: () => t.input.value }; }
                case 'secret': { const i = input('', { type: 'password', placeholder: value ? 'Gespeichert, zum Ändern neu eingeben' : '' }); i.autocomplete = 'new-password'; const drop = check('Entfernen', false); drop.hidden = !value; return { node: el('div', null, i, drop), read: () => i.value || (drop.input.checked ? '' : value) }; }
                case 'tag': { const t = tag(value); return { node: t.box, read: t.read }; }
                case 'schedule': { const s = schedule(value); return { node: s.box, read: s.read, wide: true }; }
                case 'package': { const p = pack(value); return { node: p.box, read: p.read, wide: true }; }
                case 'script': {
                    let had = {}; try { had = JSON.parse(all.values || '{}'); } catch { }
                    // Der Baustein für Jobs, hier zusätzlich mit Platzhaltern je Eingabe.
                    const c = K.chooser('workflow', { script: value || null, values: had }, () => c.box.dispatchEvent(new Event('input', { bubbles: true })), { fill: v => text(v) });
                    return { node: c.box, own: true, wide: true, read: () => c.read().script ?? '', more: () => ({ values: JSON.stringify(c.read().values ?? {}) }), problem: c.problem };
                }
                case 'values': {
                    if (!kind.asking) return null;
                    // Eingaben einer fertigen Aktion (ab 0.113.0)
                    let had = {}; try { had = JSON.parse(value || '{}'); } catch { }
                    const m = K.mask(kind.asking, { sources: [], values: had, fill: v => text(v) });
                    return { node: m.box, own: true, wide: true, read: () => JSON.stringify(m.read()), problem: m.problem };
                }
                default: {
                    if (!Lists.has(f.type)) return null;
                    const list = data.lists[f.type] ?? [], s = select([['', bastionSay(Empty[f.type])], ...list.map(x => [x.id, x.name])], value); s.dataset.search = ''; s.translate = false;
                    if (value && !list.some(x => x.id === value)) { s.add(new Option(bastionSay('(gelöscht)'), value)); s.value = value; }
                    return { node: s, read: () => s.value };
                }
            }
        }

        function form(kind, given) {
            const box = el('div', 'wf-form'), rows = [];
            const values = () => Object.fromEntries(rows.map(r => [r.f.key, r.c.read()]));
            for (const f of kind.fields) {
                const c = control(f, given[f.key] ?? f.usual ?? '', given, kind); if (!c) continue;
                let row;
                if (f.type === 'switch') { const on = check(f.label, (given[f.key] ?? f.usual) === 'true', null, f.hint); row = on; c.read = () => on.input.checked ? 'true' : 'false'; }
                else if (c.own) row = c.node;
                else row = el(c.wide ? 'div' : 'label', 'field' + (c.wide || f.type === 'area' ? ' wide' : ''), el('span', null, f.label, f.required && f.type !== 'choice' && el('span', 'lb-must', ' *')), c.node, f.hint && el('small', 'muted', f.hint));
                rows.push({ f, c, row }); box.append(row);
            }
            // Fester Wert für ein Auswahlfeld: Vorschläge aus dem Feld.
            const show = () => {
                const v = values();
                for (const r of rows) { const [key, list] = (r.f.if || '').split('='); r.row.hidden = !!r.f.if && !list.split(',').includes(v[key]); }
            };
            box.addEventListener('change', show); show();
            if (!kind.fields.length) box.append(el('p', 'muted', 'Hier gibt es nichts einzustellen.'));
            return {
                box, get empty() { return !kind.fields.length; },
                read() { const v = values(); for (const r of rows) { if (r.row.hidden) delete v[r.f.key]; else if (r.c.more) Object.assign(v, r.c.more()); } return Object.fromEntries(Object.entries(v).filter(([, x]) => x !== '')); },
                problem() { for (const r of rows) { if (r.row.hidden) continue; const p = r.c.problem?.(); if (p) return p; if (r.f.required && !r.c.read()) return `„${bastionSay(r.f.label)}“ fehlt.`; } return null; },
            };
        }

        /** Fenster mit allen Auslösern oder Schritten in Gruppen und einer Suche. */
        function picker(kinds, title, color, done, extra) {
            const f = K.dialog(title, 'wf-wide'), q = input('', { type: 'search', placeholder: 'Suchen …' }), box = el('div', 'wf-groups'); q.dataset.noDirty = ''; f.content.classList.add('wf'); f.ok.hidden = true;
            const draw = () => {
                const hits = kinds.filter(k => finds(`${k.label} ${k.text} ${k.group}`, q.value));
                box.replaceChildren(...[...new Set(hits.map(k => k.group))].flatMap(g => [el('h4', null, g), el('div', 'wf-pick', ...hits.filter(k => k.group === g).map(k => {
                    const b = el('button', null, icon(k.icon), el('div', null, el('b', null, k.label), el('small', null, k.text), k.locked ? el('small', 'r', `Dafür fehlt dir das Recht „${k.locked}“.`) : k.missing && raw('small', 'r', k.missing))); b.type = 'button'; b.disabled = !!(k.locked || k.missing); b.addEventListener('click', () => { f.d.close(); done(k); }); return b;
                }))]), ...(hits.length ? [] : [el('p', 'muted', 'Nichts passt zur Suche.')]));
                box.style.setProperty('--c', color);
            };
            q.addEventListener('input', draw); q.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); const all = [...box.querySelectorAll('button:not(:disabled)')]; (all.find(b => finds(b.querySelector('b').textContent, q.value)) ?? all[0])?.click(); } }); draw();
            if (extra) f.left(extra(f)); f.content.append(q, box); q.focus();
        }
        return { form, picker, text, me };
    };
})();
