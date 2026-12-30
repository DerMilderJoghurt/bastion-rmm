// Seite „Workflows“ (ab 0.111.0): Liste, Bausteine, Läufe und Auswertung. Den Editor zeichnet workflow-edit.js, Fenster für Läufe und Start stehen in workflow-kit.js.
//   /workflows?run=Kennung       öffnet diesen Lauf
//   /workflows?start=Kennung     öffnet das Fenster zum Starten
(() => {
    'use strict';
    const root = document.querySelector('[data-wf]');
    if (!root) return;
    const { el, icon, iconButton, button, check, finds } = window.bastionDom, W = window.bastionWorkflows, K = window.bastionScripts, { raw, badge, when, Dash } = K, { Icons, get, act, state } = W;
    const $ = s => root.querySelector(s), search = $('[data-wf-q]'), filters = Object.fromEntries([...root.querySelectorAll('[data-wf-f]')].map(s => [s.dataset.wfF, s])), chipBox = $('[data-wf-chips]'), asked = new URLSearchParams(location.search), tab = root.dataset.wf;
    const may = right => window.bastionMay('workflows.' + right), has = (value, values) => window.bastionPick.has(value, values), item = (...a) => window.bastionMenu.item(...a);
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const cell = (...kids) => el('td', null, ...kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
    const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => String(a[1]).localeCompare(String(b[1]), bastionLang.numbers, { numeric: true }));
    function fill(key, entries) {
        const s = filters[key]; if (!s) return; const old = s.value, first = s.options[0];
        if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
        s.replaceChildren(first, ...entries.map(([v, t]) => new Option(t, v))); s.value = old;
    }
    const still = (name, load) => async () => { const r = await load(); return r && !bastionFresh.same('workflows-' + name, r) ? r : null; };
    const menu = (tr, name, items, run) => tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('input')) return; e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, name, items(), run); });
    const dots = (name, items, run) => { const b = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = b.getBoundingClientRect(); window.bastionMenu(r.left, r.bottom, name, items(), run); }); return b; };
    /** Knöpfe über der Tabelle, die sich an- und ausschalten lassen. */
    function chips(list, changed) {
        const on = new Set(), all = list.map(([key, text, fits]) => {
            const n = el('span'), b = el('button', 'chip', text, ' ', n); b.type = 'button'; n.dataset.count = ''; b.setAttribute('aria-pressed', 'false');
            b.addEventListener('click', () => { if (on.has(key)) on.delete(key); else on.add(key); b.setAttribute('aria-pressed', on.has(key)); b.classList.toggle('active', on.has(key)); changed(); }); return { key, b, n, fits };
        });
        chipBox.append(...all.map(c => c.b));
        return { on, fits: r => all.every(c => !on.has(c.key) || c.fits(r)), count: rows => { for (const c of all) c.n.textContent = rows.filter(c.fits).length; }, press: key => all.find(c => c.key === key)?.b.click() };
    }
    function table({ key, match, row, none, load, sorts, after, bulk }) {
        const t = $('table.pm-table'), body = t.tBodies[0], foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw()); let rows = null;
        window.bastionSort.values(t, sorts.value, sorts.kinds);
        const restart = () => { foot.reset(); draw(); }, found = () => (rows ?? []).filter(match), filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const hits = filter.apply(found()), page = foot.slice(hits); body.replaceChildren(...page.map(row));
            if (!page.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            bulk?.()?.sync(); after?.(rows ?? []);
        }
        async function reload() { const r = await load(); if (r) { rows = r; filter.refresh(); draw(); } return rows; }
        search?.addEventListener('input', restart); for (const s of Object.values(filters)) s.addEventListener('change', restart);
        draw(); return { t, draw, restart, reload, get rows() { return rows ?? []; } };
    }

    // ---------- Not-Aus ----------
    const banner = $('[data-wf-stopped]'), stopButton = document.querySelector('[data-wf-act="stop"]');
    function stopped(s) {
        banner.hidden = !s; if (stopButton) stopButton.hidden = !!s || !may('stop'); if (!s) return;
        const b = button('Workflows wieder laufen lassen', 'small', async () => { if (await bastionConfirm('Alle eingeschalteten Workflows arbeiten danach wieder. Was in der Zwischenzeit passiert ist, holen sie nicht nach.', { title: 'Not-Aus aufheben?', ok: 'Aufheben' }) && (await act('Stop', { on: false })).ok) page.reload(); });
        banner.replaceChildren(el('span', null, el('strong', null, 'Not-Aus: Kein Workflow läuft.'), ' ', el('span', null, `Eingeschaltet von ${s.by}, ${when(s.at)}`)), may('stop') ? b : '');
    }
    stopButton?.addEventListener('click', async () => {
        if (await bastionConfirm('Kein Workflow startet mehr, und alles, was gerade wartet oder läuft, hält an. Was am Gerät schon begonnen hat, läuft dort zu Ende.', { title: 'Not-Aus einschalten?', ok: 'Alle anhalten', danger: true }) && (await act('Stop', { on: true })).ok) page.reload();
    });

    // ---------- Liste und Bausteine ----------
    let page = null;
    function list() {
        const blocks = tab === 'blocks', kind = blocks ? 'block' : 'workflow', open = r => { location.href = `/workflows/${r.id}`; };
        const failed = r => ['failed', 'partly'].includes(r.state) || r.problem;
        const chip = chips(blocks ? [['unused', 'Nirgends verwendet', r => !r.used.length]] : [['on', 'Aktiv', r => r.enabled], ['failed', 'Zuletzt Fehler', failed], ['approval', 'Wartet auf Freigabe', r => r.state === 'approval'], ['unchecked', 'Ungeprüft', r => r.unchecked]], () => page.restart());
        const match = r => chip.fits(r) && has(filters.tag.value, r.tags) && (blocks || has(filters.trigger.value, r.triggers.map(t => t.kind))) && (!search.value.trim() || finds([r.name, r.description, ...r.triggers.map(t => `${bastionSay(t.title)} ${bastionSay(t.more)}`), ...r.tags].join(' '), search.value));
        const reload = () => page.reload();
        const bulk = bastionBulk($('table.pm-table'), {
            need: 'workflows.delete', one: blocks ? 'Baustein' : 'Workflow', many: blocks ? 'Bausteine' : 'Workflows', text: 'Alle Fassungen verschwinden mit. Laufende Läufe halten an, der Verlauf bleibt.', remove: r => W.post('Delete', { ids: r.id }), done: reload,
            actions: [
                ...(blocks ? [] : [{ label: 'Einschalten', need: 'workflows.switch', run: rows => all(rows.filter(r => !r.enabled), true) }, { label: 'Ausschalten', need: 'workflows.switch', run: rows => all(rows.filter(r => r.enabled), false) }]),
                { label: 'Exportieren', run: rows => { location.href = W.url('Export', { ids: rows.map(r => r.id).join(',') }); } },
            ],
        });
        async function all(rows, on) {
            if (!rows.length) { bastionToast(on ? 'Alle gewählten sind schon an.' : 'Alle gewählten sind schon aus.', 'info'); return; }
            if (on && !await bastionConfirm(rows.length === 1 ? `„${rows[0].name}“ läuft danach mit deinen Rechten.` : `${rows.length} Workflows laufen danach mit deinen Rechten.`, { title: 'Einschalten?', ok: 'Einschalten' })) return;
            for (const r of rows) await act('Switch', { id: r.id, on }); reload();
        }
        async function toggle(r, on) {
            if (on && r.unchecked && !await bastionConfirm(`„${r.name}“ ${bastionSay(r.origin === 'ai' ? 'hat eine KI entworfen.' : 'kommt aus einem Import.')} ${bastionSay('Hast du alle Schritte angesehen? Er läuft danach mit deinen Rechten.')}`, { title: 'Ungeprüften Workflow einschalten?', ok: 'Geprüft, einschalten' })) { page.draw(); return; }
            await act('Switch', { id: r.id, on }); reload();
        }
        const items = r => [
            item('open', Icons.open, may('edit') ? 'Öffnen' : 'Ansehen') + (blocks || !may('run') ? '' : item('run', Icons.run, 'Jetzt ausführen …', r.unchecked ? `disabled data-tip="${bastionSay('Noch ungeprüft')}"` : '')) + (blocks ? '' : item('hist', Icons.hist, 'Verlauf')) + window.bastionFavorite.item('workflow', r.id),
            (may('edit') ? item('copy', Icons.copy, 'Duplizieren') : '') + item('export', Icons.down, 'Als Datei exportieren') + (window.bastionMay('community.share') ? item('share', Icons.share, 'Mit der Community teilen') : ''),
            may('delete') && item('delete', Icons.bin, 'Löschen', '', 'danger'),
        ].filter(Boolean);
        async function choose(r, key) {
            if (key === 'open') open(r); else if (key === 'run') W.start({ id: r.id, done: reload }); else if (key === 'hist') W.runs({ workflow: r.id, title: r.name }); else if (key === 'export') location.href = W.url('Export', { ids: r.id });
            else if (key === 'copy') { const a = await act('Copy', { id: r.id }); if (a.ok) location.href = `/workflows/${a.extra.id}`; } else if (key === 'share') window.bastionShare('workflow', r.id, r.name);
            else if (key === 'delete' && await bastionConfirm('Alle Fassungen verschwinden mit. Laufende Läufe halten an, der Verlauf bleibt.', { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true })) { await act('Delete', { ids: r.id }); reload(); }
        }
        const trigger = t => el('span', 'wf-trig', icon(t.icon ?? Icons.wf), ' ', el('span', null, t.title), t.more && el('small', 'muted', t.more));
        function row(r) {
            const link = raw('a', 'plain', r.name); link.href = `/workflows/${r.id}`;
            const name = mark(el('td', 'host fav-cell', el('div', 'lb-n', window.bastionFavorite.button('workflow', r.id), icon(blocks ? Icons.gear : Icons.wf), el('div', null, link, ' ', r.unchecked && badge('warn', r.origin === 'ai' ? 'Entwurf der KI' : 'Ungeprüft'), r.problem && badge('bad', 'Angehalten'), (r.problem || r.description) && raw('small', r.problem ? 'r' : null, r.problem ? bastionSay(r.problem) : r.description)))), r.name, r.name);
            const tags = mark(cell(...r.tags.flatMap((t, i) => [i ? ' ' : '', raw('span', 'badge outline', t)])), r.tags.join('\n')), changed = mark(cell(el('span', null, when(r.updated), raw('small', 'muted block', r.by))), when(r.updated, true), r.updated);
            const tr = el('tr');
            const actions = el('td', 'asg-actions', !blocks && may('run') ? iconButton(Icons.run, 'Jetzt ausführen', () => W.start({ id: r.id, done: reload })) : null, dots(r.name, () => items(r), k => choose(r, k)));
            if (blocks) tr.append(bulk.cell(r.id, r.name, r), name, mark(cell(String(r.steps)), String(r.steps), r.steps), mark(cell(...r.used.flatMap((u, i) => [i ? ', ' : '', raw('span', null, u)])), r.used.join('\n')), tags, changed, actions);
            else {
                const sw = check('', r.enabled, on => toggle(r, on)); sw.className = 'asg-switch small'; sw.input.setAttribute('role', 'switch'); sw.input.setAttribute('aria-label', 'Aktiv'); sw.lastChild.className = 'asg-switch-track'; sw.input.disabled = !may('switch');
                const result = r.last ? el('button', 'link-button', state(r.state)) : state(''); if (r.last) { result.type = 'button'; result.addEventListener('click', () => r.run ? W.run(r.run, reload) : W.runs({ workflow: r.id, title: r.name })); }
                tr.append(bulk.cell(r.id, r.name, r), name, mark(el('td', null, sw), r.enabled ? 'Ja' : 'Nein'), mark(cell(...r.triggers.map(trigger)), r.triggers.map(t => bastionSay(t.title)).join('\n')), mark(cell(r.last && when(r.last)), r.last ? when(r.last, true) : '', r.last ?? 0),
                    mark(el('td', null, result, r.devices > 0 && el('small', 'muted block', r.failed && r.devices > 1 ? `${r.devices} Geräte, ${r.failed} mit Fehler` : r.devices === 1 ? '1 Gerät' : `${r.devices} Geräte`)), bastionSay(W.States[r.state]?.[1] ?? 'Noch nie')), mark(cell(r.next && when(r.next)), r.next ? when(r.next, true) : '', r.next ?? 9e15), tags, changed, actions);
            }
            menu(tr, r.name, () => items(r), k => choose(r, k)); return tr;
        }
        page = table({
            key: 'workflows-' + tab, match, row, bulk: () => bulk, none: blocks ? 'Noch kein Baustein. Ein Baustein sind Schritte, die mehrere Workflows gemeinsam benutzen.' : 'Noch kein Workflow. Fang mit einer Vorlage an oder lege einen neuen an.',
            sorts: { value: (r, k) => ({ last: r.last ?? 0, next: r.next ?? 9e15, updated: r.updated, steps: r.steps })[k], kinds: { last: 'date', next: 'date', updated: 'date', steps: 'number' } },
            load: async () => { const r = await still(tab, () => get('List', { kind }))(); if (!r) return null; stopped(r.stopped); chip.count(r.workflows); fill('tag', pairs(r.workflows.flatMap(w => w.tags.map(t => [t, t])))); fill('trigger', pairs(r.workflows.flatMap(w => w.triggers.map(t => [t.kind, bastionSay(t.title)])))); return r.workflows; },
        });
        document.querySelector('[data-wf-act="template"]')?.addEventListener('click', templates);
        document.querySelector('[data-wf-act="import"]')?.addEventListener('click', () => importer(reload));
        if (asked.get('start')) W.start({ id: asked.get('start'), done: reload });
    }

    async function templates() {
        const r = await get('Templates'); if (!r) return;
        const f = K.dialog('Aus Vorlage', 'wf-wide'), grid = el('div', 'wf-tpl', ...r.templates.map(t => {
            const a = el('a', null, el('strong', null, icon(Icons[t.icon] ?? Icons.wf), ' ', el('span', null, t.name)), el('p', null, t.text), t.todo ? el('small', 'muted', t.todo) : el('small', 'g', 'Läuft sofort, ohne etwas auszufüllen.')); a.href = `/workflows/new?template=${t.key}`; return a;
        }));
        f.content.classList.add('wf'); f.content.append(window.bastionDom.finder(grid).box, grid); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
    }
    function importer(done) {
        const f = K.dialog('Workflows importieren', 'lb-m'), pick = el('input'), out = el('div'), info = el('p', 'muted', 'Eine Datei, die Bastion exportiert hat. Alles darin ist nach dem Import aus. Kunden, Jobs und Felder sucht Bastion hier nach ihrem Namen.');
        pick.type = 'file'; pick.accept = '.json,application/json'; f.content.classList.add('wf'); f.content.append(info, pick, out); f.ok.textContent = 'Importieren'; f.ok.disabled = true; let text = '';
        pick.addEventListener('change', async () => {
            const file = pick.files[0]; f.ok.disabled = true; out.replaceChildren(); f.say(''); if (!file) return; if (file.size > 5_000_000) { f.say('Die Datei ist zu groß.'); return; }
            text = await file.text(); const r = await W.post('Import', { text, check: true }, { json: true }); if (!r.ok) { f.say(r.message); return; }
            out.replaceChildren(...r.extra.workflows.map(w => el('div', 'wf-line', el('div', null, raw('strong', null, w.name), ' ', w.kind === 'block' && badge('outline', 'Baustein'), w.exists && el('small', 'muted block', 'Den Namen gibt es schon, er bekommt eine Zahl dahinter.'), w.description && raw('small', 'muted block', w.description), ...w.missing.map(m => el('small', 'r block', m))), badge(w.missing.length ? 'warn' : 'ok', w.missing.length ? 'Unvollständig' : 'Vollständig'))));
            f.ok.disabled = false;
        });
        f.ok.onclick = () => f.busy(async () => { const r = await W.post('Import', { text, check: false }, { json: true }); if (!r.ok) { f.say(r.message); return; } f.d.close(); bastionToast(r.message, 'ok'); if (r.extra.added.length === 1) location.href = `/workflows/${r.extra.added[0].id}`; else done(); });
    }

    // ---------- Läufe ----------
    function history() {
        const chip = chips([['open', 'Läuft gerade', r => W.open(r.state)], ['approval', 'Wartet auf Freigabe', r => r.state === 'approval'], ['failed', 'Fehler', r => ['failed', 'partly'].includes(r.state)]], () => page.restart());
        const all = check('Auch „Nichts zu tun“ zeigen', false, () => { last = ''; page.reload(); }); let last = ''; chipBox.append(all); if (asked.get('workflow')) last = '';
        const match = r => chip.fits(r) && has(filters.workflow.value, r.workflowId ?? '') && (!search.value.trim() || finds([r.name, r.device, r.place, bastionSay(r.reason), bastionSay(r.message)].join(' '), search.value));
        const reload = () => page.reload(), bulk = bastionBulk($('table.pm-table'), { actions: [{ label: 'Anhalten', need: 'workflows.run', run: async rows => { const live = rows.filter(r => W.open(r.state)); if (!live.length) { bastionToast('Hier läuft nichts mehr.', 'info'); return; } await act('Halt', { ids: live.map(r => r.id).join(',') }); reload(); } }] });
        function row(r) {
            const device = r.deviceId ? raw('a', 'plain', r.device) : r.device ? raw('span', null, r.device) : el('span', 'muted', 'Ohne Gerät'); if (r.deviceId) device.href = (r.cloud ? '/m365/' : r.network ? '/network-devices/' : '/devices/') + r.deviceId;
            const start = el('button', 'link-button', when(r.started)); start.type = 'button'; start.addEventListener('click', () => W.run(r.id, reload));
            const tr = el('tr'); tr.append(bulk.cell(r.id, r.name, r), mark(el('td', null, start), when(r.started, true), r.started), mark(cell(raw('span', null, r.name)), r.name), mark(cell(device, r.place && raw('small', 'muted block', r.place)), r.device), mark(cell(el('span', null, r.reason), r.by && raw('small', 'muted block', r.by)), bastionSay(r.reason)),
                mark(el('td', null, state(r.state)), bastionSay(W.States[r.state]?.[1] ?? '')), mark(cell(r.message && el('span', 'wf-msg', r.message)), bastionSay(r.message)), mark(cell(r.state !== 'nothing' && W.lasted(r)), '', (r.finished ?? Date.now()) - r.started), el('td', 'asg-actions', iconButton(Icons.eye, 'Verlauf ansehen', () => W.run(r.id, reload))));
            menu(tr, r.name, () => [item('open', Icons.eye, 'Verlauf ansehen') + (r.workflowId ? item('workflow', Icons.wf, 'Workflow öffnen') : ''), W.open(r.state) && may('run') && item('halt', Icons.halt, 'Anhalten')].filter(Boolean), async k => { if (k === 'open') W.run(r.id, reload); else if (k === 'workflow') location.href = `/workflows/${r.workflowId}`; else { await act('Halt', { ids: r.id }); reload(); } });
            return tr;
        }
        page = table({
            key: 'workflows-runs', match, row, bulk: () => bulk, none: 'Noch kein Lauf. Bastion hebt Läufe 90 Tage auf.', sorts: { value: (r, k) => k === 'started' ? r.started : (r.finished ?? Date.now()) - r.started, kinds: { started: 'date', lasted: 'number' } },
            load: async () => { const r = await still('runs' + all.input.checked, () => get('Runs', { nothing: all.input.checked }))(); if (!r) return null; chip.count(r.runs); fill('workflow', pairs(r.runs.map(x => [x.workflowId, x.name]))); return r.runs; },
        });
    }

    // ---------- Auswertung ----------
    function stats() {
        const hours = m => m < 60 ? `${m} min` : `${(m / 60).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} h`, tiles = $('[data-wf-tiles]');
        const tile = (n, text) => el('div', 'card', el('b', null, n), el('span', 'muted', text));
        page = table({
            key: 'workflows-stats', match: () => true, none: 'Noch kein Workflow.', sorts: { value: (r, k) => r[k], kinds: { ok: 'number', partly: 'number', failed: 'number', per: 'number', minutes: 'number' } },
            row: r => { const a = raw('a', 'plain', r.name); a.href = `/workflows/${r.id}`; const n = k => mark(cell(r[k] ? String(r[k]) : ''), String(r[k]), r[k]); return el('tr', null, mark(el('td', 'host', a, ' ', !r.enabled && badge('', 'Aus')), r.name), n('ok'), n('partly'), n('failed'), mark(cell(r.per ? String(r.per) : ''), String(r.per), r.per), mark(cell(r.minutes ? hours(r.minutes) : ''), String(r.minutes), r.minutes)); },
            load: async () => { const r = await still('stats' + filters.days.value, () => get('Stats', { days: filters.days.value }))(); if (!r) return null; tiles.replaceChildren(tile(hours(r.total.minutes), 'gespart'), tile(String(r.total.ok), 'erfolgreiche Läufe'), tile(String(r.total.partly), 'teilweise erfolgreich'), tile(String(r.total.failed), 'fehlgeschlagen')); return r.rows; },
        });
        filters.days.addEventListener('change', () => page.reload());
    }

    ({ workflows: list, blocks: list, runs: history, stats })[tab]();
    page.reload(); bastionFresh.every(() => page.reload(), { seconds: tab === 'stats' ? 60 : 10 });
    if (asked.get('run')) W.run(asked.get('run'), () => page.reload());
})();
