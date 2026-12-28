// Bastion RMM – ein Dienst im Reiter „Serverrollen“ (ab 0.105.0): DHCP, DNS, Dateiserver und alle weiteren aus ServerServices.
// Was es gibt, steht in der Beschreibung des Dienstes (ServiceDefs). Daraus entstehen Unterreiter, Tabellen, Menüs und Fenster, hier steht nichts zu einem einzelnen Dienst.
// Eine Seite kann mehr dazulegen: window.bastionServiceExtra[Dienst] = api => ({ rows, bar, note, ops }), siehe vmware.js.
// Ausnahme: Freigaben und Drucker bearbeitet dasselbe Fenster wie unter „System“ (area-actions.js).
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, copy, field, check, input, select, finds } = window.bastionDom, A = window.bastionAreas, { item, off } = window.bastionMenu;
    const I = {
        warn: 'M12 4l9 16H3zM12 10v4M12 17h.01', info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v5M12 8h.01', dots: 'M5 12h.01M12 12h.01M19 12h.01', glass: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5',
        load: 'M12 4v11M7 11l5 5 5-5M5 20h14', page: 'M6 3h9l4 4v14H6zM14 3v5h5', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', device: 'M3 4h18v12H3zM8 20h8M12 16v4', pen: 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
    };
    const Every = 30, Running = 10;
    /** Diese Tabellen bearbeitet ein Bereich aus „System“. Er kennt die Zeile unter anderen Namen. */
    const Borrowed = {
        'files:shares': { area: 'sys.shares', row: r => ({ name: r.title, path: r.path, hidden: !!r.hidden, type: 'SMB', description: r.description || '' }) },
        'print:printers': { area: 'sys.printers', only: ['edit', 'default'], row: r => ({ name: r.title, driver: r.driver, port: r.port, address: r.address, shared: !!r.shared, shareName: r.share, location: r.place, comment: r.comment, locked: r.locked }) },
    };

    const num = n => Number(n).toLocaleString(bastionLang.numbers), stamp = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
    const plain = title => title.replace(/\s*…$/, '');
    const toast = (text, kind, ms) => text && window.bastionToast(text, kind, ms);
    /** Speichert Text als Datei. */
    function save(name, text, type = 'text/plain;charset=utf-8') {
        const a = el('a'); a.href = URL.createObjectURL(new Blob([text], { type })); a.download = name.replace(/[\\/:*?"<>|]/g, '_');
        a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    }
    const percentTone = n => n >= 90 ? 'bad' : n >= 80 ? 'warn' : '';

    /** Passt die Zeile zur Bedingung einer Aktion? Gleiche Regel wie ServiceRules.Fits. */
    const fits = (when, row) => !row || (when || '').split(';').filter(Boolean).every(part => {
        const not = part.includes('!='), [key, wanted] = part.split(not ? '!=' : '='), value = row[key] === true ? '1' : row[key] === false ? '0' : String(row[key] ?? '');
        return wanted.split('|').includes(value) !== not;
    });

    function meter(value, neutral) {
        const n = Math.max(0, Math.min(100, Number(value))), bar = el('span', 'sv-meter ' + (neutral ? '' : percentTone(n)), el('i'));
        bar.firstChild.style.width = `${Math.max(n, n > 0 ? 2 : 0)}%`;
        return el('span', 'sv-percent', bar, el('span', null, `${n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} %`));
    }
    /** Farbe eines Schilds. Der Ton der Zeile gehört zum Zustand, „Läuft“ soll nicht rot werden, nur weil etwas anderes klemmt. */
    const badgeTone = (key, row) => key === 'accessText' ? { manage: 'ok', view: 'info' }[row.access] || 'warn' : key === 'config' ? row.problem ? 'bad' : 'ok' : key === 'on' ? '' : key === 'state' && String(row.run) === '1' && row.state === 'Läuft' ? 'ok' : row.tone || '';
    /** Zellen, die es nur hier gibt. Alles andere zeichnet bastionAreas. */
    function cell(c, row) {
        const v = row[c.key], some = v !== null && v !== undefined && v !== '';
        if (c.type === 'percent' || c.type === 'progress') { const td = el('td', some ? 'nowrap' : 'muted', some ? meter(v, c.type === 'progress') : '—'); if (some) td.dataset.sort = v; return td; }
        if (c.type === 'device') {
            if (!some) return el('td', 'muted', 'Keins');
            if (!row.deviceUrl) return el('td', 'area-text', v);
            const a = el('a', 'host-link', v); a.href = row.deviceUrl;
            return el('td', null, a);
        }
        if (c.type === 'links' && some) {
            const all = String(v).split('\n'), td = el('td', 'area-text');
            td.dataset.filter = all.join('\n');
            // „*“ steht für jede Adresse, dahin führt kein Link.
            td.append(...all.slice(0, 3).map(l => { if (!/^https?:\/\/[^\s*]+$/i.test(l)) return el('span', 'line-row', l); const a = el('a', null, l); a.href = l; a.target = '_blank'; a.rel = 'noopener noreferrer'; return el('span', 'line-row', a); }),
                ...(all.length > 3 ? [el('span', 'muted fine line-row', `und ${all.length - 3} weitere`)] : []));
            return td;
        }
        if (c.type === 'date' || c.type === 'day') { const td = A.cell(c, row); if (some) td.dataset.sort = Number(new Date(v)); return td; }
        if (c.type === 'bytes' || c.type === 'num') { const td = A.cell(c, row); if (some) td.dataset.sort = v; return td; }
        return A.cell(c, c.type === 'badge' ? { ...row, tone: badgeTone(c.key, row) } : row);
    }
    const textOf = (c, row) => c.type === 'percent' || c.type === 'progress' ? row[c.key] === null || row[c.key] === undefined ? '' : `${num(row[c.key])} %` : c.type === 'device' || c.type === 'sub' ? String(row[c.key] ?? '') : A.format(c.type, row[c.key]);
    const factsOf = (columns, row) => columns.filter(c => c.type !== 'hidden').map(c => ({ name: c.title, value: textOf(c, row), mono: c.type === 'mono', badge: c.type === 'badge' ? badgeTone(c.key, row) || 'plain' : '' })).filter(f => f.value);

    for (const root of document.querySelectorAll('[data-service]')) start(root);

    function start(root) {
        const $ = s => root.querySelector(s), def = JSON.parse($('[data-service-def]').textContent), key = root.dataset.service, id = root.dataset.id, name = root.dataset.name;
        const stateEl = $('[data-live-state]'), refreshButton = $('[data-live-refresh]'), tabs = $('[data-service-tabs]'), body = $('[data-service-body]'), tools = $('[data-service-tools]'), pick = $('[data-service-instance]'), lamp = $('[data-service-state]');
        const tables = new Map(def.tables.map(t => [t.key, t])), ops = new Map(def.ops.map(o => [o.key, o])), shownTables = def.tables.filter(t => t.key !== 'services' && t.key !== 'runs');
        // Ein ESXi-Host hat keinen Agent: eigene Seite, eigene Worte dafür, dass gerade niemand fragen kann.
        const base = root.dataset.base || `/devices/${id}`, NeedsOnline = root.dataset.offline || 'Dafür muss das Gerät online sein', away = () => root.dataset.away || `${name} ist offline.`;
        const views = new Map(), allowed = new Set((root.dataset.canSystem || '').split(' ').filter(Boolean));
        let state = null, problem = '', online = root.dataset.online === '1', busy = 0, instance = '', shown = '', polling = 0;

        const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
        const rowsOf = table => {
            const all = state?.tables?.[table] || [];
            return !instance || table === def.instances ? all : all.filter(r => !r.instance || r.instance === instance);
        };
        const nameOf = (table, row) => { const c = tables.get(table)?.columns[0]; return c && textOf(c, row) || String(row.title ?? row.id); }, titleOf = (table, row) => bastionSay(nameOf(table, row));
        const opsOf = table => def.ops.filter(o => o.table === table && !o.create && !o.inner), mine = x => !x.instance || !instance || x.instance === instance;
        /** Eine Tabelle mit einer einzigen Zeile braucht keinen Unterreiter, ihre Aktionen stehen oben. Etwa der Host auf seiner eigenen Seite. */
        const lonely = table => table === def.alone && !state?.facts?.several && (state?.tables?.[table] || []).length <= 1;
        const extra = window.bastionServiceExtra?.[key]?.({ root, id, name, base, call, toast, run, op: k => ops.get(k), rowsOf, titleOf, show: (k, text) => { show(k); if (text) views.get(k)?.find(text); }, load: () => load(true), get state() { return state; }, get online() { return online; } }) || {};
        const many = () => def.instances && (state?.tables?.[def.instances] || []).length > 1;
        /** Aktionen zur ganzen Instanz beziehen sich in der Leiste oben auf die gewählte. */
        const chosen = op => op.table && op.table === def.instances && !op.create ? (state?.tables?.[def.instances] || []).find(r => !instance || r.id === instance) : op.table && !op.create && lonely(op.table) ? state?.tables?.[op.table]?.[0] : undefined;

        // ---- Aufträge ----
        /** Warum eine Aktion gerade nicht geht, leer = sie geht. null = sie gehört nicht zu dieser Zeile. */
        function blocked(op, row) {
            if (!fits(op.when, row || (op.table ? null : state?.facts) || null)) return op.why || null;
            if (row && row.locked && !op.query) return bastionSay(String(row.locked));
            return online || op.later ? '' : NeedsOnline;
        }
        async function send(op, rows, values) {
            busy++; setState(op.query ? 'Wird abgefragt …' : 'Wird ausgeführt …', 'maint');
            let r;
            try { r = await call(`${base}?handler=ServerService`, { service: key, op: op.key, rows: rows.map(x => x.id).join('\n'), values: JSON.stringify(values) }); }
            catch (e) { r = { ok: false, message: e.message, online }; }
            busy--;
            if (r.online !== undefined) online = r.online;
            if (r.state) take(r.state);
            head();
            return r;
        }
        /** Meldung nach einer Änderung, bei mehreren Zeilen mit den Gründen, warum es bei einzelnen nicht ging. */
        function report(r, table) {
            const failed = Object.entries(r.failed || {}).filter(([k]) => k);
            const lines = failed.slice(0, 5).map(([k, why]) => { const row = (state?.tables?.[table] || []).find(x => x.id === k); return `${row ? titleOf(table, row) : k}: ${why}`; });
            toast([r.message, ...(failed.length > 1 || !r.message ? lines : []), failed.length > 5 && `und ${failed.length - 5} weitere`].filter(Boolean).join('\n') || (r.ok ? 'Erledigt.' : 'Das hat nicht geklappt.'), r.ok ? r.queued ? 'info' : 'ok' : 'error', r.ok ? 5000 : 12000);
        }
        /** Führt eine Aktion aus oder öffnet ihr Fenster. preset sind Werte für Felder, die sich nicht aus der Zeile ergeben. */
        async function run(op, rows = [], preset = {}) {
            const fixed = {};
            if (instance && op.fields.some(f => f.key === 'instance')) fixed.instance = instance;
            if (!rows.length && chosen(op)) rows = [chosen(op)];
            if (op.opens || op.query) { windowOf(op, rows, { ...preset, ...fixed }, fixed); return; }
            const r = await send(op, rows, { ...preset, ...fixed });
            report(r, op.table);
            if (r.ok) views.get(op.table)?.picks?.clear();
        }

        // ---- Fenster ----
        function control(f, start) {
            const mono = ['ip', 'ips', 'mac', 'host', 'path', 'unc', 'file'].includes(f.type);
            let box, read;
            if (f.type === 'bool') { box = check(f.title, start === '1' || start === 'true', null, f.hint); box.input.name = f.key; read = () => box.input.checked ? '1' : '0'; return { box, read, wide: true, node: box.input }; }
            let node;
            if (f.type === 'choice') node = select([...(f.required ? [] : f.choices.some(c => !c.key) || f.default ? [] : [['', '—']]), ...f.choices.map(c => [c.key, c.title])], start || f.default || (f.required ? f.choices[0].key : ''));
            else if (f.type === 'id' && f.rows) {
                node = select([['', f.required ? 'Bitte wählen …' : '—'], ...rowsOf(f.rows).filter(r => !r.locked || f.rows === 'drivers').map(r => [r.id, titleOf(f.rows, r)])], start || '');
                if (!node.value) node.value = rowsOf(f.rows).length === 1 && f.required ? rowsOf(f.rows)[0].id : '';
            }
            else if (f.type === 'lines') node = input(start, { lines: 4, mono: false, max: 4000 });
            else if (f.type === 'secret') { node = input('', { type: 'password' }); node.autocomplete = 'new-password'; node.dataset.noDraft = ''; }
            else if (f.type === 'time') node = input(start, { type: 'time' });
            else if (f.type === 'int') { node = input(start, { type: 'number' }); node.min = f.min; node.max = f.max; node.inputMode = 'numeric'; }
            else node = input(start, { max: f.max || 255, mono });
            node.name = f.key; if (f.required) node.required = true;
            read = () => f.type === 'secret' ? node.value : node.value.trim();
            const browse = f.type === 'path' && root.dataset.platform === 'windows' && online && allowed.has('sys.shares:save') && button('Durchsuchen …', 'secondary', () => window.bastionFolder({
                devices: [{ id, name, platform: root.dataset.platform }], start: node.value, title: `Ordner auf ${name} auswählen`,
                list: async (d, to) => { const r = await call(`/devices/${d}?handler=Folders`, { path: to }).catch(e => ({ ok: false, message: e.message })); return { ok: r.ok, message: r.message, list: r.data }; },
                pick(p) { node.value = p; node.dispatchEvent(new Event('input', { bubbles: true })); },
            }));
            box = browse ? el('div', 'field', el('span', null, f.title), el('div', 'share-path', node, browse), f.hint && el('small', 'muted', f.hint)) : field(f.title, node, f.hint);
            return { box, read, node, wide: f.type === 'lines' || f.type === 'path' || f.type === 'unc' || f.type === 'file' || f.type === 'text' && f.max > 255 };
        }
        function windowOf(op, rows, preset, fixed) {
            const one = rows.length === 1 ? rows[0] : null, title = plain(op.title) + (one ? `: ${titleOf(op.table, one)}` : rows.length > 1 ? ` (${num(rows.length)})` : '');
            const fields = op.fields.filter(f => !(f.key in fixed)), w = window.bastionDialog(title, 'sv-window' + (op.query && op.columns.length || ops.get(op.check)?.columns.length > 2 || fields.length > 4 ? ' wide' : ''));
            const result = el('div', 'sv-result'), grid = el('div', 'sv-fields'), parts = new Map(), tester = ops.get(op.check);
            if (op.query) w.d.dataset.noDirty = '';
            const say = (cls, text) => text && el('div', 'notice ' + cls, text);
            for (const f of fields) {
                const own = one && f.from ? one[f.from] : undefined, start = own ?? preset[f.key] ?? f.default ?? '';
                const c = control(f, start === true ? '1' : start === false ? '0' : String(start));
                c.box.classList.toggle('wide', !!c.wide || fields.length === 1);
                parts.set(f.key, { f, ...c }); grid.append(c.box);
            }
            const values = () => { const out = { ...fixed }; for (const [k, p] of parts) if (!p.box.hidden) out[k] = p.read(); return out; };
            function sync() {
                for (const p of parts.values()) {
                    if (!p.f.when) continue;
                    const [k, wanted] = p.f.when.split('='), from = parts.get(k);
                    p.box.hidden = !!from && (from.box.hidden || !wanted.split('|').includes(from.read()));
                    p.node.disabled = p.box.hidden;
                }
            }
            grid.addEventListener('input', sync); grid.addEventListener('change', sync); sync();
            const list = rows.length > 1 && el('ul', 'ask-items', ...rows.slice(0, 200).map(r => el('li', null, titleOf(op.table, r))));
            const waits = !online && op.later && say('info-box', `${bastionSay(away())} Bastion merkt die Änderung vor und führt sie aus, sobald das Gerät wieder da ist.`);
            w.content.append(...[op.text && el('p', 'sv-text', op.text), list, waits, fields.length > 0 && grid, op.warn && say('warn-box', op.warn), result].filter(Boolean));
            w.ok.textContent = op.ok || (op.query && !fields.length ? 'Neu abfragen' : plain(op.title));
            if (op.danger) w.ok.classList.add('danger-solid');
            if (!online && !op.later) { w.ok.disabled = true; result.append(say('error-box', `${bastionSay(away())} ${bastionSay(NeedsOnline)}.`)); }

            /** Schickt die Angaben. Bei einer Prüfung bleibt das Fenster offen und zeigt die Antwort. */
            async function go(which, btn) {
                for (const p of parts.values()) if (!p.box.hidden && !p.node.reportValidity()) return;
                const text = btn.textContent, all = values(), wanted = which === op ? all : Object.fromEntries(which.fields.filter(f => f.key in all).map(f => [f.key, all[f.key]]));
                w.ok.disabled = btn.disabled = true; btn.textContent = which.query ? 'Wird geprüft …' : 'Wird ausgeführt …';
                result.replaceChildren();
                const r = await send(which, which.create || !which.table ? [] : rows, wanted);
                btn.textContent = text; w.ok.disabled = btn.disabled = false;
                if (!w.d.isConnected) { if (!which.query) report(r, op.table); return; }
                if (!r.ok) { result.replaceChildren(say('error-box', r.message || 'Das hat nicht geklappt.')); if (Object.keys(r.failed || {}).length > 1) report(r, op.table); return; }
                if (which.query) { answer(which, r); return; }
                report(r, op.table); views.get(op.table)?.picks?.clear();
                w.d.close();
            }
            function answer(which, r) {
                const { file, content, ...facts } = r.facts || {}, shownFacts = Object.entries(facts).filter(([, v]) => v !== null && v !== ''), found = r.rows || [];
                const out = [r.message && say(found.length && which === tester ? 'warn-box' : 'info-box', r.message)];
                if (shownFacts.length) out.push(el('dl', 'sv-facts', ...shownFacts.map(([k, v]) => String(v).includes('\n')
                    ? el('div', 'wide', el('dt', null, bastionSay(k), iconButton(I.copy, 'Kopieren', () => copy(String(v)))), el('dd', null, el('pre', 'mono sv-command', String(v))))
                    : el('div', null, el('dt', null, bastionSay(k)), el('dd', null, bastionSay(String(v)))))));
                // Eine Datei als Antwort, zum Beispiel das Zertifikat einer Zertifizierungsstelle.
                if (file && content) out.push(el('div', 'sv-row', button('Herunterladen', 'secondary', () => save(file, content))));
                if (which.columns.length && found.length) {
                    const cols = which.columns.filter(c => c.type !== 'hidden'), t = el('table', 'devices live-table');
                    t.dataset.cols = `srv-${key}-${which.key}`;
                    t.append(el('thead', null, el('tr', null, ...cols.map(c => el('th', c.type === 'num' || c.type === 'bytes' ? 'num' : null, c.title)))), el('tbody', null, ...found.map(x => el('tr', null, ...cols.map(c => cell(c, x))))));
                    out.push(el('div', 'table-scroll sv-found', t));
                }
                if (!out.filter(Boolean).length) out.push(el('p', 'muted', 'Nichts gefunden.'));
                result.replaceChildren(...out.filter(Boolean));
            }
            w.d.querySelector('form').addEventListener('submit', () => { if (!w.ok.disabled) go(op, w.ok); });
            w.ok.type = 'submit';
            if (tester && online) { const b = button(plain(tester.title), 'secondary sv-left', () => go(tester, b)); w.actions.prepend(b); }
            // Ohne Angaben gibt es nichts auszufüllen, die Abfrage läuft gleich los.
            if (op.query && !fields.length && online) go(op, w.ok);
            else (w.content.querySelector('input:not([type=checkbox]):not(:disabled), textarea, select') ?? w.ok).focus();
        }

        // ---- Menüs ----
        const borrowed = table => Borrowed[`${key}:${table}`];
        const ctx = area => ({ id, name, platform: root.dataset.platform, computer: root.dataset.computer, online, can: op => allowed.has(`${area}:${op}`), done: () => load(true) });
        /** Aktionen eines Bereichs aus „System“, die es hier auch gibt. */
        function lent(table, row) {
            const b = borrowed(table);
            return b && A.find(b.area) ? A.row(b.area, b.row(row), ctx(b.area)).filter(a => !b.only || b.only.includes(a.key)) : [];
        }
        /** Alles, was mit diesen Zeilen geht: { key, label, icon, danger, off, run }. */
        function actions(table, rows) {
            const out = [];
            if (rows.length === 1) for (const a of lent(table, rows[0])) out.push({ key: 'area-' + a.key, label: a.label, icon: a.key === 'edit' ? I.pen : a.danger ? I.bin : a.icon || I.page, danger: a.danger, quick: a.key === 'edit', off: online ? '' : NeedsOnline, run: a.run });
            for (const a of extra.rows?.(table, rows) || []) out.push(a);
            for (const op of opsOf(table)) {
                if (rows.length > 1 && !op.many) continue;
                const why = rows.map(r => blocked(op, r)), good = rows.filter((_, i) => why[i] === '');
                // Passt keine der Zeilen und gibt es keinen Grund dazu, hat die Aktion hier nichts zu suchen.
                if (!good.length && why.every(x => x === null)) continue;
                const left = good.length && good.length < rows.length ? ` (${good.length} von ${rows.length})` : '';
                out.push({ key: op.key, label: op.title + left, icon: op.icon, danger: op.danger, quick: op.quick, off: good.length ? '' : why.find(Boolean), run: () => run(op, good) });
            }
            return out;
        }
        function details(table, row) {
            const t = tables.get(table), all = actions(table, [row]).filter(a => !a.off);
            window.bastionDetails(titleOf(table, row), [{ title: '', facts: [...factsOf(t.columns, row), ...(row.locked ? [{ name: 'Gesperrt', value: String(row.locked) }] : [])] }], { under: `${t.title} auf ${name}`, actions: all.slice(0, 5).map(a => ({ label: a.label, danger: a.danger, run: a.run })) });
        }
        /** Rechtsklick und „…“: Ist die Zeile mit anderen markiert, gilt es für alle markierten. */
        function menu(table, row, x, y) {
            const picked = views.get(table)?.picks?.picked() || [], rows = picked.length > 1 && picked.some(p => p.id === row.id) ? picked : [row], all = actions(table, rows), single = rows.length === 1;
            const line = a => item(a.key, a.icon, a.label, off(a.off), a.danger ? 'danger-text' : '');
            const general = [single && item('open', I.page, 'Einzelheiten'), single && row.deviceUrl && item('device', I.device, 'Gerät öffnen'), item('copy', I.copy, single ? 'Name kopieren' : 'Namen kopieren')].filter(Boolean).join('');
            window.bastionMenu(x, y, single ? titleOf(table, row) : `${num(rows.length)} ausgewählt`, [general, all.filter(a => !a.danger).map(line).join(''), all.filter(a => a.danger).map(line).join('')].filter(Boolean), act => {
                if (act === 'open') details(table, row);
                else if (act === 'device') location.href = row.deviceUrl;
                else if (act === 'copy') copy(rows.map(r => nameOf(table, r)).join('\n'));
                else all.find(a => a.key === act)?.run();
            });
        }
        const under = (b, open) => { const q = b.getBoundingClientRect(); open(q.left, q.bottom + 4); };

        // ---- Tabelle ----
        function tableView(t) {
            const cols = t.columns.filter(c => c.type !== 'hidden' && c.type !== 'sub' && !c.detail), subs = t.columns.filter(c => c.type === 'sub'), own = opsOf(t.key), bulk = own.filter(o => o.many);
            const listKey = `srv-${key}-${t.key}`, table = el('table', 'devices live-table sv-table'), tbody = el('tbody'), headRow = el('tr'), wrap = el('div', 'table-scroll', table), card = el('section', 'card sv-list', wrap);
            const query = input('', { type: 'search', placeholder: 'Suchen …', label: 'Suchen' }), search = el('label', 'dev-search', icon(I.glass), query), note = el('div', 'sv-note'), chooser = new Map();
            query.setAttribute('aria-label', 'Suchen'); search.dataset.noDraft = search.dataset.noDirty = '';
            table.dataset.cols = listKey;
            if (bulk.length) headRow.append(el('th', 'sel'));
            headRow.append(...cols.map(c => el('th', ['num', 'bytes'].includes(c.type) ? 'num' : null, c.title)));
            const last = el('th', 'live-actions'); last.dataset.filter = 'off'; headRow.append(last);
            table.append(el('thead', null, headRow), tbody);
            let items = [], picks = null;
            const foot = window.bastionPaging.footerAfter(wrap, listKey, () => draw());
            const cf = window.bastionFilter.attach(table, { items: () => items, row: line, change: () => { foot.reset(); draw(); } });
            if (bulk.length) picks = window.bastionBulk(table, { one: 'Eintrag', many: 'Einträge', actions: bulk.length > 4 ? [{ label: 'Aktionen …', run: rows => under(document.activeElement?.closest('button') ?? table, (x, y) => menu(t.key, rows[0], x, y)) }]
                : bulk.map(o => ({ label: o.title, run: rows => { const good = rows.filter(r => blocked(o, r) === ''); if (good.length) run(o, good); }, when: rows => rows.some(r => blocked(o, r) === '') })) });
            const make = def.ops.filter(o => o.table === t.key && o.create && !(o.query && def.ops.some(x => x.check === o.key)));
            const bar = el('div', 'sv-toolbar', search);
            for (const k of t.filter) {
                const c = t.columns.find(x => x.key === k), s = select([['', '']], '');
                s.setAttribute('aria-label', c.title); s.dataset.noDirty = '';
                s.addEventListener('change', () => { foot.reset(); refill(); });
                chooser.set(k, { c, s }); bar.append(s);
            }
            bar.append(el('span', 'remote-spacer'), iconButton(I.load, 'Als CSV speichern', csv, 'sv-csv'));
            const lend = () => { const b = borrowed(t.key); return b && !b.only ? A.create(b.area, ctx(b.area)) : null; };
            const makers = el('span', 'sv-makers'); bar.append(makers);
            query.addEventListener('input', () => { foot.reset(); refill(); });

            function line(row) {
                const cells = cols.map(c => cell(c, row)), first = cells[0];
                // Der Name steht fett da, Zusätzliches klein darunter.
                if (cols[0].type !== 'mono') first.replaceChildren(el('span', 'sw-name', ...first.childNodes));
                first.classList.remove('area-text'); first.classList.add('sys-first');
                for (const s of subs) if (row[s.key]) first.append(el('small', 'muted sv-sub', bastionSay(textOf(s, row))));
                const all = actions(t.key, [row]), quick = all.filter(a => a.quick && !a.off).slice(0, 2);
                const acts = el('td', 'live-actions', ...quick.map(a => iconButton(a.icon, plain(a.label), a.run, 'sv-quick' + (a.danger ? ' danger' : ''))), iconButton(I.dots, 'Weitere Aktionen', b => under(b, (x, y) => menu(t.key, row, x, y))));
                const tr = el('tr', 'clickable', ...(picks ? [picks.off ? '' : picks.cell(row.id, titleOf(t.key, row), row)] : []), ...cells, acts);
                tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) details(t.key, row); });
                tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(t.key, row, e.clientX, e.clientY); });
                return tr;
            }
            const matches = row => (!query.value.trim() || finds(t.columns.filter(c => c.type !== 'hidden').flatMap(c => { const v = textOf(c, row); return [v, bastionSay(v)]; }).join(' '), query.value)) && [...chooser].every(([k, { s }]) => !s.value || String(row[k] ?? '') === s.value);
            function draw() {
                const list = foot.slice(cf.apply(items));
                tbody.replaceChildren(...list.map(line));
                if (!list.length) {
                    const all = rowsOf(t.key).length, none = el('td', 'empty-row', all ? 'Nichts passt zum Filter.' : state?.errors?.[t.key] ? 'Dazu gibt es noch keinen Stand.' : t.none);
                    none.colSpan = headRow.children.length; tbody.append(el('tr', null, none));
                }
            }
            function refill() {
                items = rowsOf(t.key).filter(matches);
                for (const [k, { c, s }] of chooser) {
                    const now = s.value, there = [...new Set(rowsOf(t.key).map(r => String(r[k] ?? '')).filter(Boolean))].sort((a, b) => a.localeCompare(b));
                    s.replaceChildren(new Option(`${c.title}: ${bastionSay('Alle')}`, ''), ...there.map(v => new Option(bastionSay(v), v)));
                    s.value = there.includes(now) ? now : ''; s.hidden = there.length < 2 && !s.value;
                }
                draw();
            }
            function csv() {
                const all = t.columns.filter(c => c.type !== 'hidden'), q = v => { let s = String(v ?? '').replace(/\r?\n/g, ', '); if (/^[=+\-@\t]/.test(s)) s = "'" + s; return `"${s.replace(/"/g, '""')}"`; };
                const rows = [all.map(c => c.title), ...cf.apply(items).map(r => all.map(c => c.type === 'raw' ? textOf(c, r) : bastionSay(textOf(c, r))))];
                save(`${name}-${key}-${t.key}.csv`, '\ufeff' + rows.map(l => l.map(q).join(';')).join('\r\n'), 'text/csv;charset=utf-8');
            }
            function set() {
                const error = state?.errors?.[t.key], cut = state?.cut?.[t.key], there = rowsOf(t.key).length;
                note.replaceChildren(...[extra.note?.(t.key) && el('div', 'notice info-box', extra.note(t.key)), error && el('div', 'notice warn-box', `${bastionSay('Das Gerät konnte das beim letzten Mal nicht lesen.')} ${bastionSay(error)}`), cut > there && el('div', 'notice info-box', `Es sind ${num(cut)} Einträge, Bastion zeigt davon ${num(there)}.`)].filter(Boolean));
                note.hidden = !note.children.length;
                const l = lend();
                makers.replaceChildren(...(extra.bar?.(t.key) || []), ...(l && online ? [button(l.label, 'small', () => l.run())] : []), ...make.map((o, i) => { const b = button(o.title, i || l || o.query ? 'secondary small' : 'small', () => run(o)), why = blocked(o); b.disabled = !!why; if (why) b.dataset.tip = why; return b; }));
                refill();
            }
            return { box: el('div', 'sv-pane', bar, note, card), set, picks, find(text) { query.value = text; for (const { s } of chooser.values()) s.value = ''; foot.reset(); refill(); } };
        }

        // ---- Übersicht ----
        function overview() {
            const box = el('div', 'sv-pane');
            const go = h => {
                const op = ops.get(h.op), row = (state.tables[h.table] || []).find(r => r.id === h.id);
                // null = die Aktion passt gerade nicht zu dieser Zeile, dann führt der Hinweis nur dorthin.
                const why = op && (row || !op.table || op.create) ? blocked(op, row) : null;
                if (why !== null) return { text: op.title, run: () => run(op, row && !op.create ? [row] : []), off: why };
                return tables.has(h.table) && h.table !== 'services' && h.table !== 'runs' ? { text: 'Ansehen', run: () => { show(h.table); if (row) views.get(h.table).find(titleOf(h.table, row)); } } : null;
            };
            function hint(h) {
                const act = go(h), b = act && button(act.text, 'secondary small', act.run);
                if (act?.off) { b.disabled = true; b.dataset.tip = act.off; }
                return el('div', 'sv-hint', el('span', 'sv-dot ' + h.tone, icon(h.tone === 'info' ? I.info : I.warn)), el('div', null, el('strong', null, h.title), h.text && el('p', 'muted', h.text)), b);
            }
            const badge = (tone, text) => el('span', 'badge ' + (tone || ''), text);
            function factCard(c) {
                const op = ops.get(c.op), why = op && blocked(op), b = op ? button(op.title, 'secondary small', () => run(op, [], c.values || {})) : extra.ops?.(c.op);
                if (why) { b.disabled = true; b.dataset.tip = why; }
                return el('section', 'card sv-card', el('header', null, el('h3', null, c.title), b), el('dl', 'sv-facts', ...c.facts.map(f => el('div', null, el('dt', null, f.title),
                    el('dd', f.type === 'mono' ? 'mono' : null, f.type === 'badge' ? badge(f.tone, f.value) : f.type === 'percent' ? meter(f.value) : f.value)))));
            }
            /** Kleine Liste mit Knöpfen am Ende der Zeile, für Windows-Dienste und Läufe. */
            function small(table, title, rows, line) {
                return el('section', 'card sv-card', el('header', null, el('h3', null, title)), ...rows.map(r => {
                    const all = actions(table, [r]), tr = el('div', 'sv-line', line(r), badge(r.tone, bastionSay(r.state)), ...all.map(a => { const b = iconButton(a.icon, a.off || plain(a.label), a.run); b.disabled = !!a.off; return b; }));
                    tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(table, r, e.clientX, e.clientY); });
                    return tr;
                }));
            }
            return { box, set() {
                const hints = state.hints.filter(mine), tiles = state.tiles.filter(mine), cards = state.cards.filter(mine), services = rowsOf('services'), runs = rowsOf('runs').slice().sort((a, b) => Number(new Date(b.start || 0)) - Number(new Date(a.start || 0))).slice(0, 8), urgent = hints.filter(h => h.tone !== 'info').length;
                box.replaceChildren(...[
                    hints.length > 0 && el('section', 'card sv-hints', el('h3', null, urgent ? 'Das braucht Aufmerksamkeit' : 'Hinweise', urgent > 0 && el('span', 'count-badge ' + (hints.some(h => h.tone === 'bad') ? 'bad' : 'warn'), num(urgent))), ...hints.map(hint)),
                    tiles.length > 0 && el('div', 'sv-tiles', ...tiles.map(t => {
                        const open = shownTables.some(x => x.key === t.table), inner = [el('span', 'muted', t.title), el('strong', null, t.value), t.text && el('small', 'muted', t.text)], b = el(open ? 'button' : 'div', `card sv-tile ${t.tone || ''}`, ...inner);
                        if (open) { b.type = 'button'; b.addEventListener('click', () => show(t.table)); }
                        return b;
                    })),
                    el('div', 'sv-cards', ...cards.map(factCard),
                        runs.length > 0 && small('runs', 'Läufe', runs, r => el('div', null, el('strong', null, bastionSay(r.title)), el('small', 'muted', [r.start && stamp(r.start), r.end && `${bastionSay('fertig')} ${stamp(r.end)}`, r.message && bastionSay(r.message)].filter(Boolean).join(' · ')))),
                        services.length > 0 && small('services', 'Dienste', services, r => el('div', null, el('strong', null, bastionSay(r.title)), el('small', 'muted mono', r.name)))),
                ].filter(Boolean));
            } };
        }

        // ---- Seite ----
        function head() {
            refreshButton.disabled = !online || busy > 0;
            refreshButton.dataset.tip = online ? 'Aktuellen Stand direkt beim Gerät abfragen' : root.dataset.offline || 'Das Gerät ist offline, eine Live-Abfrage geht erst wieder, wenn es online ist';
            const main = (state?.tables?.services || [])[0];
            lamp.replaceChildren(...(main ? [el('span', 'badge ' + (main.tone || ''), bastionSay(main.state))] : []));
            if (!busy) setState(!state ? problem || (online ? 'Noch kein Stand' : root.dataset.away || 'Gerät offline') : state.live ? `Live, Stand ${new Date(state.at).toLocaleTimeString(bastionLang.dates)}` : `${online || root.dataset.away ? '' : 'Gerät offline, '}Stand der Inventarisierung ${stamp(state.at)}`, state?.live ? 'online' : '');
            const loose = def.ops.filter(o => state && !o.inner && (!o.table || o.table === def.instances && !o.create && shown !== def.instances || !o.create && lonely(o.table)) && !def.ops.some(x => x.check === o.key) && !state.cards.some(c => c.op === o.key) && blocked(o, chosen(o)) !== null);
            const entry = o => ({ o, why: blocked(o, chosen(o)) });
            if (loose.length <= 2) tools.replaceChildren(...loose.map(entry).map(({ o, why }) => { const b = button(o.title, 'secondary small', () => run(o)); b.disabled = !!why; if (why) b.dataset.tip = why; return b; }));
            else tools.replaceChildren(button('Aktionen …', 'secondary small', b => under(b, (x, y) => window.bastionMenu(x, y, def.title, [false, true].map(red => loose.filter(o => !!o.danger === red).map(o => item(o.key, o.icon, o.title, off(blocked(o, chosen(o))), red ? 'danger-text' : '')).join('')).filter(Boolean), k => run(ops.get(k))))));
        }
        function tabsNow() {
            const make = (k, title, n, tone, tip) => {
                const a = el('a', k === shown ? 'active' : null, title, n !== null && el('span', 'count-badge ' + tone, num(n)));
                a.href = `#${k || 'uebersicht'}`; if (k === shown) a.setAttribute('aria-current', 'page'); if (tip) a.dataset.tip = tip;
                a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.button) return; e.preventDefault(); show(k); });
                return a;
            };
            // Eine einzelne Instanz steht schon ganz in der Übersicht. Fehlt eine Tabelle ganz, gibt es so etwas auf diesem Gerät nicht.
            const known = t => !state || !!state.tables?.[t.key] || !!state.errors?.[t.key];
            tabs.replaceChildren(make('', 'Übersicht', null, ''), ...shownTables.filter(t => !lonely(t.key) && (t.key === def.instances ? many() : known(t)) || t.key === shown).map(t => {
                const rows = rowsOf(t.key), bad = rows.filter(r => r.tone === 'bad').length, warn = rows.filter(r => r.tone === 'warn').length, all = !instance && state?.cut?.[t.key] || rows.length, trouble = bad + warn;
                return make(t.key, t.title, !state ? null : state.errors?.[t.key] && !rows.length ? null : trouble || all, bad ? 'bad' : warn ? 'warn' : '', trouble ? `${num(trouble)} von ${num(all)} mit Problemen` : '');
            }));
            const on = tabs.querySelector('.active');
            if (on && tabs.scrollWidth > tabs.clientWidth) { const a = on.getBoundingClientRect(), b = tabs.getBoundingClientRect(); tabs.scrollLeft += a.left - b.left - (b.width - a.width) / 2; }
        }
        function chooseInstance() {
            const all = state?.tables?.[def.instances] || [], several = many();
            pick.hidden = !several;
            if (!several) { instance = all.length === 1 ? all[0].id : ''; return; }
            if (!all.some(r => r.id === instance)) { let last = ''; try { last = sessionStorage.getItem(`bastion.srv.${id}.${key}`) || ''; } catch { } instance = all.some(r => r.id === last) ? last : all[0].id; }
            pick.replaceChildren(...all.map(r => new Option(titleOf(def.instances, r), r.id))); pick.value = instance;
        }
        function render() {
            chooseInstance(); head(); tabsNow();
            if (!state) { body.replaceChildren(el('section', 'card sv-empty', el('p', 'muted', bastionSay(problem || 'Dazu ist noch nichts gespeichert.')))); return; }
            let view = views.get(shown);
            if (!view) views.set(shown, view = shown ? tableView(tables.get(shown)) : overview());
            if (body.firstChild !== view.box) body.replaceChildren(view.box);
            view.set();
            watch();
        }
        function show(k) {
            shown = shownTables.some(t => t.key === k) ? k : '';
            history.replaceState(history.state, '', shown ? `#${shown}` : location.pathname + location.search);
            render(); window.dispatchEvent(new Event('resize'));
        }
        function take(next) { state = next; problem = ''; bastionFresh.same(root, null); render(); }
        /** Läuft auf dem Gerät noch etwas, zeigt die Seite von selbst, wie weit es ist. */
        function watch() {
            clearTimeout(polling); polling = 0;
            if (online && (state?.tables?.runs || []).some(r => r.run)) polling = setTimeout(() => { if (document.hidden || busy || document.querySelector('dialog:modal')) watch(); else load(true, true); }, Running * 1000);
        }
        async function load(refresh = false, quiet = false) {
            if (refresh) { busy++; refreshButton.disabled = true; if (!quiet) setState('Wird live abgefragt …', 'maint'); }
            let r;
            try { r = await call(`${base}?handler=ServerService&service=${key}${refresh ? '&refresh=true' : ''}`); } catch (e) { r = { ok: false, message: e.message, online }; }
            if (refresh) busy--;
            const was = online; online = r.online !== false;
            if (!r.ok) {
                if (refresh && !quiet) toast(r.message, 'error');
                if (!state) problem = r.message;
                if (!state || was !== online || refresh) render();
                return;
            }
            if (!refresh && quiet && was === online && bastionFresh.same(root, r)) return;
            // Ein älterer gespeicherter Stand ersetzt keinen neueren vom Gerät.
            if (!refresh && state?.live && new Date(r.state.at) <= new Date(state.at)) { if (was !== online) render(); return; }
            state = r.state; problem = '';
            render();
        }
        refreshButton.addEventListener('click', () => load(true));
        pick.addEventListener('change', () => { instance = pick.value; try { sessionStorage.setItem(`bastion.srv.${id}.${key}`, instance); } catch { } render(); });
        document.addEventListener('bastion:inventory', e => { e.preventDefault(); if (!e.detail.done) setState(e.detail.state === 'running' ? 'Wird inventarisiert …' : 'Inventarisierung angefordert …', 'maint'); else load(); });
        const fromHash = () => { const k = location.hash.slice(1); return shownTables.some(t => t.key === k) ? k : k === 'uebersicht' ? '' : null; };
        window.addEventListener('hashchange', () => { const k = fromHash(); if (k !== null && k !== shown) show(k); });
        shown = fromHash() ?? '';
        tabsNow(); head(); setState('Lade …');
        load();
        bastionFresh.every(() => load(false, true), { seconds: Every, busy: () => busy > 0 });
    }
})();
