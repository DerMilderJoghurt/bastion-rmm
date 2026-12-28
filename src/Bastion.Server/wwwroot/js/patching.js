// Patchmanagement (ab 0.98.0): die Seite mit ihren Reitern und die Karte „Geltende Patch-Regeln“ am Gerät.
//   data-pm="Reiter" an der Seite, data-pm-device="Kennung" an der Karte.
//   bastionPatching.plan(zeilen, …)   Fenster „Updates einplanen“, zeilen = [{ device, id }]
//   bastionPatching.block(vorgabe)    Fenster „Neue Sperr-Regel“
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, field, input, select, check, finds } = window.bastionDom;
    const Page = '/patch-management', Offline = 'Der Server ist nicht erreichbar.', Dash = '–';
    const Icons = {
        pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', plus: 'M12 5v14M5 12h14', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6', close: 'M6 6l12 12M18 6L6 18',
        clock: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2', ban: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM5.700 5.700l12.600 12.600', load: 'M12 3v11M7 10l5 5 5-5M4 20h16', power: 'M12 4v8M7.500 7a7 7 0 1 0 9 0',
    };
    const Severities = [['critical', 'Kritisch', 'bad'], ['important', 'Wichtig', 'warn'], ['moderate', 'Mäßig', 'info'], ['low', 'Niedrig', ''], ['other', 'Andere', '']];
    const Rank = { critical: 5, important: 4, moderate: 3, low: 2, other: 1 };
    const Actions = [['allow', 'Erlauben'], ['manual', 'Manuell'], ['ignore', 'Ignorieren']];
    const Effects = [['block', 'Nicht installieren'], ['manual', 'Nur von Hand'], ['allow', 'Sofort erlauben']];
    const Decisions = { allow: 'Automatisch', manual: 'Manuell', ignore: 'Ignoriert', blocked: 'Gesperrt', none: '' };
    const OptionalTip = 'Windows bietet dieses Update nur zur Auswahl an. Es zählt nicht als ausstehend. Ob es von selbst kommt, bestimmen seine Kategorie und die Richtlinie.';
    const PlanModes = { now: 'Von Hand: sofort', policy: 'Von Hand: wie Richtlinie', time: 'Von Hand: eigener Termin' };

    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    /** Im Hintergrund geholt (quietly): keine Meldung bei einem Fehler, und null heißt, dass es nichts Neues gibt. */
    let quiet = false;
    const quietly = load => { quiet = true; try { return load(); } finally { quiet = false; } };
    async function get(handler, args) {
        const silent = quiet;
        try {
            const r = await call(url(handler, args));
            if (silent && bastionFresh.busy()) return null;
            return bastionFresh.same('patch-' + handler, r) && silent ? null : r;
        } catch (e) { if (silent) throw e; bastionToast(e.message, 'error'); return null; }
    }
    async function post(handler, values) { try { return await call(url(handler), values); } catch (e) { return { ok: false, message: e.message || Offline }; } }
    async function act(handler, values) { const r = await post(handler, values); bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; }
    /** Text eines Benutzers oder eines Geräts, den der Browser nicht übersetzt. */
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const link = (href, text, cls = 'plain') => { const a = raw('a', cls, text); a.href = href; return a; };
    const cell = (cls, ...kids) => el('td', cls, ...kids.length && kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
    const note = text => el('small', 'muted pm-under', text);
    /** Zeitpunkt in der Ortszeit des Geräts, ohne Zone in der des Browsers. */
    function when(ms, zone) {
        if (!ms) return '';
        const o = { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' };
        try { return new Date(ms).toLocaleString(bastionLang.dates, zone ? { ...o, timeZone: zone } : o); } catch { return new Date(ms).toLocaleString(bastionLang.dates, o); }
    }
    function bytes(n) {
        if (!(n > 0)) return '';
        const units = ['B', 'KB', 'MB', 'GB'];
        let i = 0;
        while (n >= 1024 && i < 3) { n /= 1024; i++; }
        return n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: n < 10 && i > 1 ? 1 : 0 }) + ' ' + units[i];
    }
    const severity = u => { const s = Severities.find(x => x[0] === u.severity) ?? Severities[4]; return el('span', 'badge ' + (s[2] || 'outline'), s[1]); };
    const swatch = (on, change, label) => {
        const i = el('input'), l = el('label', 'asg-switch', i, el('span', 'asg-switch-track'));
        i.type = 'checkbox'; i.checked = on; i.setAttribute('role', 'switch'); i.setAttribute('aria-label', label); i.disabled = !change;
        if (change) i.addEventListener('change', async () => { i.disabled = true; if (!await change(i.checked)) i.checked = !i.checked; i.disabled = false; });
        l.input = i; l.addEventListener('click', e => e.stopPropagation());
        return l;
    };
    const errorLine = () => Object.assign(el('p', 'error mt-error'), { hidden: true });
    const say = (line, text) => { line.hidden = !text; line.textContent = text || ''; if (text) line.scrollIntoView({ block: 'nearest' }); };

    // ---------- Updates einplanen ----------
    /**
     * rows = Updates aus der Liste, je mit device und id. canRestart = der Benutzer darf alle diese Geräte neu starten.
     * done() läuft, wenn etwas eingeplant wurde.
     */
    function plan(rows, { choices = [], canRestart = true, done }) {
        const devices = new Set(rows.map(r => r.device)).size, f = bastionDialog('Updates einplanen', 'pm-dialog'), error = errorLine();
        const Modes = [['now', 'Sofort', 'Gleich nach dem Bestätigen. Ist ein Gerät offline, geht es dort los, sobald es wieder da ist.'], ['policy', 'Gleich wie Richtlinie', 'Zum nächsten Termin der Richtlinie, die du auswählst, mit dem Neustart, der dort eingestellt ist.'], ['time', 'Eigener Zeitpunkt', 'Ein eigener Termin nur für diese Updates.']];
        const kinds = el('div', 'pm-choices'), radio = (name, [value, label, hint], on) => {
            const r = el('input'); Object.assign(r, { type: 'radio', name, value, checked: on });
            return el('label', 'pm-choice', r, el('span', null, el('strong', null, label), el('small', 'muted', hint)));
        };
        kinds.append(...Modes.map(m => radio('mode', m, m[0] === 'now')));
        const policy = select([['', 'Richtlinie wählen …'], ...choices.map(c => [c.id, [c.name, c.assignments.join(', ')].filter(Boolean).join(' · ')])], choices.length === 1 ? choices[0].id : ''), schedule = el('small', 'muted');
        policy.dataset.search = ''; policy.translate = false;
        const policyBox = el('div', 'pm-sub', field('Richtlinie', policy), schedule);
        const soon = new Date(Date.now() + 36e5 - new Date().getTimezoneOffset() * 6e4).toISOString().slice(0, 16), at = input(soon, { type: 'datetime-local' }), timeBox = el('div', 'pm-sub', field('Zeitpunkt (Ortszeit des Geräts)', at, '18:00 heißt 18:00 dort, wo das Gerät steht.'));
        const again = check('Nach Update neu starten', false), how = el('div', 'pm-choices', radio('restart', ['needed', 'Nur wenn Windows es verlangt', 'Auch, wenn der Neustart schon vorher ausstand. Eine neue Virensignatur allein löst keinen aus.'], true), radio('restart', ['always', 'Immer neu starten', 'Sobald etwas installiert ist, auch wenn kein Update es verlangt.'], false));
        const warn = el('div', 'notice warn', 'Zwei Minuten nach einer Warnung am Bildschirm startet das Gerät neu. Mehr als sechs Stunden nach Beginn der Installation startet Bastion es nicht mehr.');
        const restartBox = el('div', 'pm-restart', again, how, warn);
        if (!canRestart) { again.input.disabled = true; again.dataset.tip = 'Für den Neustart fehlt das Recht, diese Geräte neu zu starten.'; }
        f.content.append(el('p', 'muted', rows.length === 1 ? '1 Update auf 1 Gerät einplanen.' : devices === 1 ? `${rows.length} Updates auf 1 Gerät einplanen.` : `${rows.length} Updates auf ${devices} Geräten einplanen.`), el('div', 'field', el('span', null, 'Planung'), kinds), policyBox, timeBox, restartBox, error);
        f.ok.textContent = `Einplanen (${rows.length})`; f.ok.type = 'submit';
        const mode = () => kinds.querySelector('input:checked').value;
        function draw() {
            const m = mode(), p = choices.find(c => c.id === policy.value);
            policyBox.hidden = m !== 'policy'; timeBox.hidden = m !== 'time'; restartBox.hidden = m === 'policy'; how.hidden = warn.hidden = !again.input.checked;
            schedule.textContent = p?.schedule ?? (choices.length ? '' : 'Es gibt noch keine aktive Richtlinie, die Updates installiert.');
        }
        f.d.addEventListener('change', draw); draw();
        f.d.querySelector('form').addEventListener('submit', async () => {
            const m = mode();
            const why = m === 'policy' && !policy.value ? 'Bitte eine Richtlinie wählen.' : m === 'time' && !at.value ? 'Bitte einen Zeitpunkt angeben.' : '';
            say(error, why);
            if (why) return;
            f.ok.disabled = true;
            const r = await post('Plan', { items: rows.map(x => `${x.device}:${x.id}`).join(','), mode: m, policy: m === 'policy' ? policy.value : null, at: m === 'time' ? at.value : null, restart: m !== 'policy' && again.input.checked ? how.querySelector('input:checked').value : 'never' });
            f.ok.disabled = false;
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok', 7000); done?.();
        });
    }

    // ---------- Sperr-Regel ----------
    const ValueLabel = { kb: 'KB-Nummer (z. B. KB5031234)', id: 'Update-ID (steht in den Einzelheiten zum Update)', title: 'Text, der im Titel vorkommt', category: 'Kategorie' };
    /** b = vorhandene Regel oder Vorgabe ohne id. */
    async function block(b = {}, done) {
        const o = await get('Blocks');
        if (!o) return;
        const f = bastionDialog(b.id ? 'Sperr-Regel bearbeiten' : 'Neue Sperr-Regel', 'pm-dialog'), error = errorLine();
        const name = input(b.name ?? '', { max: 100 }), criterion = select([['kb', 'KB-Nummer'], ['id', 'Update-ID'], ['title', 'Titel enthält'], ['category', 'Kategorie']], b.criterion ?? 'kb');
        const value = input(b.criterion === 'category' ? '' : b.value ?? '', { max: 300 }), category = select([['', 'Kategorie wählen …'], ...o.categories.map(c => [c.name, c.text])], b.criterion === 'category' ? b.value : '');
        const scope = select([['global', 'Global (alle Geräte)'], ['customer', 'Bestimmter Kunde'], ['assignment', 'Bestimmte Zuweisung']], b.scope ?? 'global');
        const customer = select([['', 'Kunde wählen …'], ...o.customers.map(c => [c.id, c.name])], b.customerId ?? ''), target = select([['', 'Zuweisung wählen …'], ...o.targets.map(t => [t.id, t.name + (t.active ? '' : ` (${bastionSay('inaktiv')})`)])], b.assignmentId ?? '');
        for (const s of [category, customer, target]) { s.dataset.search = ''; s.translate = false; }
        name.translate = value.translate = false; name.required = true;
        const effect = select(Effects, b.effect ?? 'block'), comment = input(b.comment ?? '', { lines: 2, max: 1000 }), active = swatch(b.active ?? true, () => true, 'Aktiv');
        comment.translate = false;
        const label = el('span'), valueField = el('label', 'field', label, value, category), customerField = field('Kunde', customer), targetField = field('Zuweisung', target), hint = el('small', 'muted');
        f.content.append(el('div', 'notice info-box', 'Diese Regeln gelten nur für Windows-Updates.'), field('Name', name), field('Kriterium', criterion), valueField, field('Geltungsbereich', scope), customerField, targetField, el('label', 'field', el('span', null, 'Wirkung'), effect, hint), field('Kommentar', comment), el('div', 'pm-active', active, el('span', null, 'Aktiv')), error);
        f.ok.textContent = 'Speichern'; f.ok.type = 'submit';
        const Hints = { block: 'Bastion installiert das Update gar nicht, auch nicht von Hand. Es zählt nicht mehr als ausstehend.', manual: 'Keine Richtlinie installiert das Update, von Hand geht es weiter.', allow: 'Richtlinien installieren das Update zum nächsten Termin, ohne Verzögerung und egal, wie wichtig es ist.' };
        const content = () => criterion.value === 'category' ? category.value : value.value.trim();
        function draw() {
            const c = criterion.value;
            label.textContent = ValueLabel[c]; value.hidden = c === 'category'; category.hidden = c !== 'category';
            const box = category.closest('.asg-combo'); if (box) box.hidden = c !== 'category';
            customerField.hidden = scope.value !== 'customer'; targetField.hidden = scope.value !== 'assignment'; hint.textContent = Hints[effect.value];
            const kb = /^\s*(?:KB)?\s*\d{5,9}\s*$/i.test(value.value);
            f.ok.disabled = !name.value.trim() || !content() || c === 'kb' && !kb || scope.value === 'customer' && !customer.value || scope.value === 'assignment' && !target.value;
        }
        f.d.addEventListener('input', draw); f.d.addEventListener('change', draw); draw();
        f.d.querySelector('form').addEventListener('submit', async () => {
            f.ok.disabled = true;
            const r = await post('SaveBlock', { block: b.id, name: name.value, criterion: criterion.value, value: content(), scope: scope.value, target: scope.value === 'customer' ? customer.value : scope.value === 'assignment' ? target.value : null, effect: effect.value, comment: comment.value, active: active.input.checked });
            draw();
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
        name.focus();
    }
    const blockFrom = u => u.kb ? { name: u.kb, criterion: 'kb', value: u.kb } : { name: u.title.slice(0, 100), criterion: 'id', value: u.id };
    window.bastionPatching = { plan, block, blockFrom };

    // ---------- Karte am Gerät ----------
    const card = document.querySelector('[data-pm-device]');
    if (card) {
        const State = { wins: 'ok', loses: 'outline', off: 'outline', none: 'outline' }, Who = { policy: ['ok', 'Per Richtlinie gesteuert'], paused: ['warn', 'Pausiert'], windows: ['info', 'Von Windows aktualisiert'], none: ['bad', 'Ohne Updates'] };
        const load = async () => {
            const silent = quiet, r = await get('Device', { device: card.dataset.pmDevice });
            if (!r) { if (!silent) card.hidden = true; return; }
            const line = (cls, ...cells) => el('tr', cls, ...cells);
            const rows = r.rules.map(p => line(p.status === 'wins' ? null : 'faded',
                cell('host', p.assignment && (p.href ? link(p.href, p.assignment, 'host-link') : raw('strong', null, p.assignment)), p.priority !== null && el('small', 'muted pm-under', `Priorität ${p.priority}`)),
                cell(null, p.id && link(`${Page}?tab=policies&open=${p.id}`, p.name), p.schedule && note(p.schedule), ...p.extras.map(x => note(x.text))), el('td', null, el('span', 'badge ' + State[p.status], p.text))));
            if (!rows.length) rows.push(line(null, Object.assign(el('td', 'empty-row', 'Keine Zuweisung trifft dieses Gerät.'), { colSpan: 3 })));
            const t = el('table', 'devices', el('thead', null, el('tr', null, el('th', null, 'Zuweisung'), el('th', null, 'Richtlinie'), el('th', null, 'Status'))), el('tbody', null, ...rows));
            t.dataset.cols = 'patch-device';
            const blocks = r.blocks.map(b => el('div', 'pm-rule', el('span', 'badge ' + (b.effect === 'block' ? 'bad' : b.effect === 'allow' ? 'ok' : 'warn'), Effects.find(e => e[0] === b.effect)[1]), el('span', 'pm-rule-text', link(`${Page}?tab=blocks&open=${b.id}`, b.name), el('small', 'muted', b.text)), el('span', 'badge outline', b.scope)));
            card.querySelector('[data-pm-rules]').replaceChildren(...[
                r.state === 'none' ? el('div', 'notice error-box pm-none', el('strong', null, 'Dieses Gerät bekommt keine Windows-Updates.'), el('span', null, r.reason), el('span', null, r.advice), Object.assign(el('a', null, 'Alle Geräte ohne Updates anzeigen'), { href: `${Page}?tab=control&state=none` }))
                    : el('div', 'pm-who', el('span', 'badge ' + Who[r.state][0], Who[r.state][1]), el('span', null, r.reason), r.pausedUntil && el('span', 'muted', `Pausiert bis ${when(r.pausedUntil)}`), r.next && el('span', 'muted', `Nächster Termin: ${when(r.next, r.zone)}`)),
                el('div', 'table-scroll', t), blocks.length && el('div', 'pm-rules', el('strong', 'fine', 'Sperr-Regeln für dieses Gerät'), ...blocks)].filter(Boolean));
            // Die Liste der Updates zeigt dieselben Entscheidungen.
            window.bastionPatching.device = r;
            document.dispatchEvent(new CustomEvent('bastion:patching', { detail: r }));
        };
        window.bastionPatching.reload = load;
        load();
        bastionFresh.every(() => quietly(load));
    }

    const root = document.querySelector('[data-pm]');
    if (!root) return;
    const $ = s => root.querySelector(s), all = s => [...root.querySelectorAll(s)], manage = root.dataset.manage === '1', asked = new URLSearchParams(location.search);
    const has = (value, values) => window.bastionPick.has(value, values);
    const filters = Object.fromEntries(all('[data-pm-f]').map(s => [s.dataset.pmF, s])), search = $('[data-pm-q]');
    /** Die Auswahlfelder stehen hinter dem Knopf „Filter“. Er zeigt, wie viele davon gerade etwas wegfiltern. */
    const moreFilters = $('[data-pm-filters]'), filterRow = $('[data-pm-more]');
    function countFilters() {
        if (!moreFilters) return;
        const n = Object.values(filters).filter(f => f.value).length;
        moreFilters.querySelector('span').textContent = n ? `Filter (${n})` : 'Filter';
        moreFilters.classList.toggle('on', n > 0);
    }
    function showFilters(open) {
        filterRow.hidden = !open; moreFilters.setAttribute('aria-expanded', open);
        try { sessionStorage.setItem('bastion.pm.filters', open ? '1' : ''); } catch { /* ohne Speicher bleibt die Zeile einfach zu */ }
        dispatchEvent(new Event('resize'));
    }
    if (moreFilters) {
        moreFilters.addEventListener('click', () => showFilters(filterRow.hidden));
        try { if (sessionStorage.getItem('bastion.pm.filters')) showFilters(true); } catch { /* siehe oben */ }
    }
    /** Füllt ein Filterfeld. Was schon gewählt ist, bleibt. */
    function fill(key, entries) {
        const s = filters[key], old = s.value, first = s.options[0];
        if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
        s.replaceChildren(first, ...entries.map(([v, t]) => new Option(t, v)));
        s.value = old;
    }
    const names = values => [...new Set(values.filter(Boolean))].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { numeric: true })).map(v => [v, v]);
    const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => String(a[1]).localeCompare(String(b[1]), bastionLang.numbers, { numeric: true }));
    const empty = (t, text) => { const td = el('td', 'empty-row', text); td.colSpan = t.tHead.rows[0].cells.length; return el('tr', null, td); };
    /** Seite mit einer Tabelle: rows() liefert alle Zeilen, match filtert, row zeichnet eine. */
    function table(key, { match, row, none, load, sorts, after }) {
        const t = $('table.pm-table'), body = t.tBodies[0];
        let rows = null;
        if (sorts) window.bastionSort.values(t, sorts.value, sorts.kinds);
        const foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw()), restart = () => { foot.reset(); draw(); };
        const found = () => (rows ?? []).filter(match), filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const hits = filter.apply(found()), page = foot.slice(hits);
            body.replaceChildren(...page.map(row));
            if (!page.length) body.append(empty(t, !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none));
            countFilters();
            after?.(hits, page, rows ?? []);
        }
        async function reload() { const r = await load(); if (!r) return; rows = r; filter.refresh(); draw(); }
        search.addEventListener('input', restart);
        for (const s of Object.values(filters)) s.addEventListener('change', restart);
        $('[data-pm-reload]')?.addEventListener('click', reload);
        draw(); reload();
        // Der Stand ändert sich von selbst, sobald ein Gerät fertig ist.
        bastionFresh.every(() => quietly(reload));
        return { draw, reload, restart };
    }

    // ---------- Kategorie ----------
    function categories() {
        const t = table('patch-categories', {
            none: 'Noch keine Kategorie bekannt. Sie kommen mit den ersten ausstehenden Updates.',
            match: c => (!search.value.trim() || finds(`${c.name}\n${c.description}`, search.value)) && has(filters.kind.value, c.kind),
            async load() { const r = await get('Categories'); if (!r) return null; fill('kind', pairs(r.rows.map(c => [c.kind, bastionSay(c.kindText)]))); return r.rows; },
            row(c) {
                const s = select([...c.own ? [] : [['auto', 'Wie Microsoft']], ...Severities.map(x => [x[0], x[1]])], c.severity), d = input(c.days, { type: 'number' });
                const under = el('small', 'muted pm-under', `${bastionSay('ohne Angabe')}: ${c.fallbackText}`), mark = () => { under.hidden = s.value !== 'auto'; };
                Object.assign(d, { min: 0, max: 365, className: 'pm-days' }); s.disabled = d.disabled = !manage;
                s.setAttribute('aria-label', 'Schweregrad'); d.setAttribute('aria-label', 'Verzögerung in Tagen');
                const save = async (values, back) => { if (!d.reportValidity()) return; if (await act('Category', { category: c.id, ...values })) Object.assign(c, values); else back(); };
                s.addEventListener('change', () => { mark(); save({ severity: s.value }, () => { s.value = c.severity; mark(); }); }); mark();
                d.addEventListener('change', () => save({ days: Number(d.value || 0) }, () => { d.value = c.days; }));
                const first = cell('host', raw('strong', null, c.name)), about = cell('pm-wide', c.description && raw('span', 'muted', c.description)), sev = cell(null, s, under), days = cell(null, d);
                sev.dataset.filter = bastionSay(c.severityText); sev.dataset.sort = Rank[c.severity] ?? -1; days.dataset.filter = days.dataset.sort = c.days;
                return el('tr', null, first, about, cell(null, c.kindText), el('td', 'num', String(c.updates)), sev, days);
            },
        });
        return t;
    }

    // ---------- Ausstehende Updates und Manuelle Installation ----------
    function updates(now) {
        const checked = new Set(), planButton = $('[data-pm-plan]'), nowButton = $('[data-pm-now]'), cancel = $('[data-pm-unplan]'), every = $('[data-pm-all]'), blocked = $('[data-pm-blocked]');
        let devices = new Map(), policies = new Map(), rules = new Map(), choices = [], list = [], shown = [], page = [];
        const key = u => u.device + ':' + u.id, of = u => devices.get(u.device), free = u => of(u).canPlan && u.effect !== 'blocked' && !u.running;
        const rule = asked.get('rule');
        if (rule) blocked.checked = true;
        /** Text der Spalte „Regel“, danach wird auch gefiltert. */
        function config(u) {
            const box = el('div', 'pm-config'), p = policies.get(u.policy), r = rules.get(u.rule);
            const chip = (cls, text, tip, go, own) => { const b = el('button', 'badge ' + cls, text); b.type = 'button'; if (own) b.translate = false; if (tip) b.dataset.tip = tip; b.addEventListener('click', e => { e.stopPropagation(); go(); }); return b; };
            if (u.effect === 'blocked') box.append(chip('bad', 'Gesperrt', `${bastionSay('Sperr-Regel')}: ${r?.name ?? ''}\n${r?.text ?? ''}\n${bastionSay('Geltungsbereich')}: ${r?.scope ?? ''}`, () => { location.href = `${Page}?tab=blocks&open=${u.rule}`; }));
            if (u.running) box.append(el('span', 'badge info', 'Wird installiert'));
            else if (u.plan) box.append(chip('dark', PlanModes[u.plan.mode], `${bastionSay('Eingeplant von')} ${u.plan.by}, ${when(u.plan.created)}`, () => details(u)));
            if (p && u.effect !== 'blocked') {
                const c = p.mode !== 'patch' ? 'outline' : { allow: 'ok', manual: 'warn', ignore: 'outline', none: 'outline' }[u.effect];
                box.append(chip(c, p.name, p.schedule, () => { location.href = `${Page}?tab=policies&open=${p.id}`; }, true));
                const text = p.mode === 'windows' ? 'Windows macht es selbst' : p.mode === 'pause' ? 'Pausiert' : u.effect === 'allow' && u.from > Date.now() ? 'Verzögert' : Decisions[u.effect];
                if (text) box.append(el('small', 'muted', text));
            }
            if (!box.childNodes.length) box.append(el('em', 'muted', 'Nicht konfiguriert'));
            return box;
        }
        const planned = u => u.running ? 'läuft gerade' : u.waiting ? 'fällig, wartet auf Gerät' : u.planned ? when(u.planned, of(u).zone) : u.plan?.mode === 'policy' ? 'wartet auf die Richtlinie' : '';
        function match(u) {
            const d = of(u), q = search.value.trim(), f = filters;
            return (rule ? u.rule === rule : blocked.checked || u.effect !== 'blocked') && has(f.customer.value, d.customerId ?? '') && has(f.customerTag.value, d.customerTags.length ? d.customerTags : ['']) && has(f.tag.value, d.tags.length ? d.tags : ['']) && has(f.type.value, d.type)
                && has(f.device.value, d.id) && has(f.category.value, u.categories.length ? u.categories : ['']) && has(f.policy.value, u.policy ?? 'none') && (!q || finds(`${u.title}\n${u.kb ?? ''}\n${d.name}`, q));
        }
        function row(u) {
            const d = of(u), tr = el('tr'), sel = el('td', 'sel'), box = el('input');
            tr.sortItem = u;
            if (every) {
                Object.assign(box, { type: 'checkbox', checked: checked.has(key(u)), disabled: !free(u) });
                box.setAttribute('aria-label', 'Update markieren');
                if (box.disabled) sel.dataset.tip = u.effect === 'blocked' ? 'Das Update ist gesperrt.' : u.running ? 'Das Update wird gerade installiert.' : 'Keine Berechtigung.';
                box.addEventListener('change', () => { if (box.checked) checked.add(key(u)); else checked.delete(key(u)); sync(); });
                sel.addEventListener('click', e => e.stopPropagation()); sel.append(box); tr.append(sel);
            }
            const host = link(`/devices/${d.id}?tab=updates`, d.name, 'host-link'), title = raw('td', 'pm-title', u.title), conf = cell(null, config(u)), date = cell('nowrap', planned(u));
            title.title = u.title;
            if (u.optional) { const o = el('span', 'badge outline', 'Optional'); o.dataset.tip = OptionalTip; title.append(' ', o); }
            conf.dataset.filter = u.effect === 'blocked' ? bastionSay('Gesperrt') : policies.get(u.policy)?.name ?? bastionSay('Nicht konfiguriert');
            const dot = el('span', 'pm-dot' + (d.online ? ' on' : '')); dot.dataset.tip = d.online ? 'Online' : 'Offline';
            const cats = cell('pm-cats', u.categories.length && raw('span', null, u.categories.join(', '))); cats.dataset.filter = u.categories.join('\n');
            tr.append(el('td', 'host', dot, host), el('td', null, d.type), cell(null, d.customer && raw('span', null, d.customer)), title, cell('mono', u.kb && raw('span', null, u.kb)), el('td', null, severity(u)), cats,
                cell('num', u.size > 0 && `max. ${bytes(u.size)}`), cell(null, u.reboot && el('span', 'badge warn', 'Möglich')), conf, date);
            tr.dataset.rowDetails = '';
            tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) details(u); });
            tr.addEventListener('contextmenu', e => {
                if (e.shiftKey || e.target.closest('a')) return;
                e.preventDefault();
                const { item } = window.bastionMenu;
                window.bastionMenu(e.clientX, e.clientY, u.title, [item('open', Icons.open, 'Einzelheiten'), free(u) && item('now', Icons.load, 'Jetzt installieren'), free(u) && item('plan', Icons.clock, 'Einplanen'), u.plan?.state === 'planned' && d.canPlan && item('cancel', Icons.close, 'Plan absagen'), manage && u.effect !== 'blocked' && item('block', Icons.ban, 'Update sperren')].filter(Boolean),
                    what => ({ open: () => details(u), now: () => install([u]), plan: () => open([u]), cancel: () => unplan([u]), block: () => block(blockFrom(u), t.reload) })[what]());
            });
            return tr;
        }
        function details(u) {
            const d = of(u), p = policies.get(u.policy), r = rules.get(u.rule), facts = [
                { name: 'KB-Nummer', value: u.kb, mono: true }, { name: 'Update-ID', value: u.id, mono: true }, { name: 'Schweregrad', value: `${bastionSay(u.severityText)} (${bastionSay(u.severityFrom)})` }, { name: 'Kategorien', value: u.categories.join(', '), mono: true }, { name: 'Erschienen', value: when(u.date).split(',')[0] },
                { name: 'Größe', value: u.size > 0 ? `max. ${bytes(u.size)}` : '' }, { name: 'Neustart', value: u.reboot ? 'Möglich' : 'Nicht nötig' }, { name: 'Angebot von Windows', value: u.optional ? 'Optional' : '' }, { name: 'Treiberklasse', value: u.driverClass, mono: true }];
            const conf = [
                { name: 'Entscheidung', value: Decisions[u.effect] || 'Nicht konfiguriert' }, { name: 'Richtlinie', value: p?.name, mono: true }, { name: 'Zeitplan', value: p?.schedule }, { name: 'Freigegeben ab', value: u.from ? when(u.from, d.zone) : '' }, { name: 'Sperr-Regel', value: r && `${r.name} (${r.text})`, mono: true },
                { name: 'Geplant für', value: planned(u) }, { name: 'Eingeplant von', value: u.plan?.by, mono: true }, { name: 'Neustart danach', value: u.plan && u.plan.mode !== 'policy' ? { needed: 'Nur wenn Windows es verlangt', always: 'Immer' }[u.plan.restart] ?? 'Nein' : '' }];
            const actions = [free(u) && { label: 'Jetzt installieren', run: () => install([u]) }, free(u) && { label: 'Einplanen', run: () => open([u]) }, u.plan?.state === 'planned' && d.canPlan && { label: 'Plan absagen', run: () => unplan([u]) }, manage && u.effect !== 'blocked' && { label: 'Sperren', run: () => block(blockFrom(u), t.reload), danger: true }].filter(Boolean);
            bastionDetails(u.title, [{ title: 'Update', facts: facts.filter(f => f.value) }, { title: 'Geltende Regel', facts: conf.filter(f => f.value) }], { device: { id: d.id, name: d.name, place: d.customer ?? '' }, actions });
        }
        const picked = () => list.filter(u => checked.has(key(u)) && free(u));
        const open = rows => plan(rows, { choices, canRestart: rows.every(u => of(u).canRestart), done: () => { checked.clear(); t.reload(); } });
        async function install(rows) {
            const n = new Set(rows.map(u => u.device)).size;
            if (!await bastionConfirm('Die Geräte starten danach nicht von selbst neu. Ist ein Gerät offline, geht es dort los, sobald es wieder da ist.', { title: rows.length === 1 ? '1 Update jetzt installieren?' : n === 1 ? `${rows.length} Updates auf 1 Gerät jetzt installieren?` : `${rows.length} Updates auf ${n} Geräten jetzt installieren?`, ok: 'Installieren' })) return;
            if (await act('Plan', { items: rows.map(key).join(','), mode: 'now', restart: 'never' })) { checked.clear(); t.reload(); }
        }
        async function unplan(rows) {
            if (!await bastionConfirm('Danach gilt für diese Updates wieder nur die Richtlinie.', { title: rows.length === 1 ? 'Plan absagen?' : `${rows.length} Pläne absagen?`, ok: 'Absagen', danger: true })) return;
            if (await act('Unplan', { ids: rows.map(u => u.plan.id).join(',') })) { checked.clear(); t.reload(); }
        }
        function sync() {
            const rows = picked(), withPlan = rows.filter(u => u.plan?.state === 'planned'), usable = page.filter(free), on = usable.filter(u => checked.has(key(u))).length;
            if (every) { every.disabled = !usable.length; every.checked = on > 0 && on === usable.length; every.indeterminate = on > 0 && on < usable.length; }
            if (planButton) { planButton.disabled = !rows.length; planButton.querySelector('span').textContent = now ? `Einplanen (${rows.length})` : `Ausgewählte planen (${rows.length})`; }
            if (nowButton) { nowButton.disabled = !rows.length; nowButton.querySelector('span').textContent = `Jetzt installieren (${rows.length})`; }
            if (cancel) { cancel.hidden = !withPlan.length; cancel.querySelector('span').textContent = `Plan absagen (${withPlan.length})`; }
        }
        const t = table(now ? 'patch-manual' : 'patch-pending', {
            match, row, none: 'Auf keinem Gerät fehlt ein Windows-Update.',
            sorts: { value: (u, k) => ({ device: () => of(u).name, type: () => of(u).type, customer: () => of(u).customer ?? '', title: () => u.title, kb: () => u.kb ?? '', rank: () => Rank[u.severity], categories: () => u.categories.join(', '), size: () => u.size ?? 0, reboot: () => u.reboot ? 1 : 0, config: () => u.effect === 'blocked' ? '' : policies.get(u.policy)?.name ?? '', planned: () => u.running ? 0 : u.planned ?? '' })[k]?.(), kinds: { rank: 'rank' } },
            async load() {
                const r = await get('Updates');
                if (!r) return null;
                devices = new Map(r.devices.map(d => [d.id, d])); policies = new Map(r.policies.map(p => [p.id, p])); rules = new Map(r.rules.map(x => [x.id, x])); choices = r.choices;
                list = r.updates.sort((a, b) => Rank[b.severity] - Rank[a.severity] || of(a).name.localeCompare(of(b).name, bastionLang.numbers, { numeric: true }) || a.title.localeCompare(b.title));
                const d = r.devices;
                fill('customer', pairs(d.map(x => [x.customerId, x.customer]))); fill('customerTag', names(d.flatMap(x => x.customerTags))); fill('tag', names(d.flatMap(x => x.tags))); fill('type', names(d.map(x => x.type)).map(([v]) => [v, bastionSay(v)])); fill('device', pairs(d.map(x => [x.id, x.name])));
                fill('category', names(list.flatMap(u => u.categories))); fill('policy', [['none', bastionSay('Nicht konfiguriert')], ...pairs(r.policies.map(p => [p.id, p.name]))]);
                const there = new Set(list.map(key)); for (const k of [...checked]) if (!there.has(k)) checked.delete(k);
                return list;
            },
            after(hits, on, rows) {
                shown = hits; page = on;
                const open = shown.filter(u => u.effect !== 'blocked' && !u.optional).length, extra = shown.filter(u => u.effect !== 'blocked' && u.optional).length, n = rows.filter(u => u.effect === 'blocked').length;
                $('[data-pm-count]').textContent = open === 1 ? '1 ausstehendes Update' : `${open.toLocaleString(bastionLang.numbers)} ausstehende Updates`;
                const more = $('[data-pm-optional]'); more.hidden = !extra; more.textContent = `${extra} optional`;
                $('[data-pm-blocked-text]').textContent = `Gesperrte anzeigen (${n})`;
                sync();
            },
        });
        blocked.addEventListener('change', () => { if (rule && !blocked.checked) { location.href = `${Page}?tab=pending`; return; } t.restart(); });
        every?.addEventListener('change', () => { for (const u of page.filter(free)) if (every.checked) checked.add(key(u)); else checked.delete(key(u)); t.draw(); });
        planButton?.addEventListener('click', () => open(picked()));
        nowButton?.addEventListener('click', () => install(picked()));
        cancel?.addEventListener('click', () => unplan(picked().filter(u => u.plan?.state === 'planned')));
    }

    // ---------- Updates sperren ----------
    function blocks() {
        const t0 = $('table.pm-table');
        const bulk = manage ? bastionBulk(t0, { one: 'Sperr-Regel', many: 'Sperr-Regeln', text: () => 'Danach gilt für die Updates wieder die Richtlinie.', done: () => t.reload(), remove: b => post('DeleteBlock', { block: b.id }) }) : null;
        async function remove(b) {
            if (await bastionConfirm('Danach gilt für die Updates wieder die Richtlinie.', { title: `Sperr-Regel „${b.name}“ löschen?`, ok: 'Löschen', danger: true }) && await act('DeleteBlock', { block: b.id })) t.reload();
        }
        let first = asked.get('open');
        const t = table('patch-blocks', {
            none: 'Noch keine Sperr-Regel angelegt.', match: b => !search.value.trim() || finds(`${b.name}\n${b.value}\n${b.for}\n${b.comment}`, search.value),
            async load() {
                const r = await get('Blocks');
                if (!r) return null;
                const b = first && r.rows.find(x => x.id === first); first = null;
                if (b && manage) block(b, () => t.reload());
                return r.rows;
            },
            row(b) {
                const name = manage ? el('button', 'link-button pm-name', b.name) : el('strong', null, b.name); name.translate = false;
                if (manage) { name.type = 'button'; name.addEventListener('click', () => block(b, t.reload)); }
                const scope = el('td', null, el('span', 'badge outline', b.scopeText), b.for && raw('small', 'muted pm-under', b.for)), on = cell(null, swatch(b.active, manage && (async v => { const ok = await act('ToggleBlock', { block: b.id, on: v }); if (ok) t.reload(); return ok; }), 'Aktiv'));
                on.dataset.filter = bastionSay(b.active ? 'Ja' : 'Nein'); on.dataset.sort = b.active ? 1 : 0;
                const count = b.updates ? link(`${Page}?tab=pending&rule=${b.id}`, String(b.updates)) : '0';
                const tr = el('tr', b.active ? null : 'faded', bulk && bulk.cell(b.id, b.name, b), el('td', 'host', name), el('td', null, b.text), el('td', null, el('span', 'badge ' + { block: 'bad', manual: 'warn', allow: 'ok' }[b.effect], b.effectText)), scope, el('td', 'num', count), on, cell('pm-wide', b.comment && raw('span', null, b.comment)),
                    el('td', 'asg-actions', manage && iconButton(Icons.pen, 'Bearbeiten', () => block(b, t.reload)), manage && iconButton(Icons.bin, 'Löschen', () => remove(b), 'danger')));
                if (manage) { tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) block(b, t.reload); }); }
                return tr;
            },
            after: () => bulk?.sync(),
        });
        $('[data-pm-new]')?.addEventListener('click', () => block({}, t.reload));
    }

    // ---------- History ----------
    function history() {
        const from = $('[data-pm-from]'), to = $('[data-pm-to]'), minor = $('[data-pm-minor]'), Cls = { ok: 'ok', partial: 'warn', failed: 'bad', running: 'info', undelivered: 'warn', gone: 'outline', again: 'warn' };
        const day = back => { const d = new Date(Date.now() - back * 864e5); return new Date(d.getTime() - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 10); };
        from.value = day(30); to.value = day(0);
        if (asked.get('state')) filters.state.value = asked.get('state');
        let more = false;
        const error = r => r.job ? { agent: r.agent, job: r.job } : { agent: r.agent, key: r.updateId };
        const t = table('patch-history', {
            none: 'In diesem Zeitraum wurde nichts installiert.',
            match: r => has(filters.customer.value, r.customerId ?? '') && has(filters.customerTag.value, r.customerTags.length ? r.customerTags : ['']) && has(filters.type.value, r.type) && has(filters.state.value, r.state) && has(filters.kind.value, r.kind) && has(filters.trigger.value, r.trigger)
                && (!search.value.trim() || finds([r.title, r.kb, r.device, r.customer, r.policy, r.code, r.cause && bastionSay(r.cause)].filter(Boolean).join('\n'), search.value)),
            async load() {
                const range = { from: from.value, to: to.value, minor: minor.checked }, r = await get('History', range);
                const file = $('[data-pm-export]'); if (file) file.href = url('Export', { what: 'history', ...range });
                if (!r) return null;
                more = r.more;
                fill('customer', pairs(r.rows.map(x => [x.customerId, x.customer]))); fill('customerTag', names(r.rows.flatMap(x => x.customerTags))); fill('type', names(r.rows.map(x => x.type)).map(([v]) => [v, bastionSay(v)]));
                return r.rows;
            },
            row(r) {
                const at = el('td', 'nowrap', when(r.at)); at.dataset.sort = r.at;
                const who = el('span', 'badge outline', r.triggerText); if (r.client) who.dataset.tip = r.client;
                let what = null;
                if (['failed', 'partial', 'again'].includes(r.state)) { what = el('button', 'link-button pm-cause', r.cause); what.type = 'button'; what.dataset.tip = r.state === 'failed' ? 'Ursache und Protokoll' : 'Einzelheiten'; what.addEventListener('click', e => { e.stopPropagation(); details(r); }); } else if (r.cause || r.restart) what = el('span', null, r.cause ?? r.restart);
                const tr = el('tr', null, at, cell(null, r.customer && raw('span', null, r.customer)), el('td', null, r.type), el('td', 'host', link(`/devices/${r.agent}?tab=updates`, r.device, 'host-link')), cell(null, r.policy && raw('span', null, r.policy)), raw('td', 'pm-title', r.title), cell('mono', r.kb && raw('span', null, r.kb)),
                    el('td', null, el('span', 'badge ' + Cls[r.state], r.stateText)), el('td', null, who), cell('pm-wide', what, r.code && raw('small', 'muted mono pm-under', r.code)), cell(null, r.kindText, r.occasion && el('small', 'muted pm-under', r.occasion)));
                tr.dataset.rowDetails = '';
                tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) details(r); });
                return tr;
            },
            after(hits) { $('[data-pm-count]').textContent = (hits.length === 1 ? '1 Eintrag' : `${hits.length.toLocaleString(bastionLang.numbers)} Einträge`) + (more ? bastionSay(' (nur die neuesten, bitte den Zeitraum eingrenzen)') : ''); },
        });
        function details(r) {
            const facts = [
                { name: 'Status', value: r.stateText, badge: Cls[r.state] }, { name: 'Zeitpunkt', value: when(r.at) }, { name: 'KB-Nummer', value: r.kb, mono: true }, { name: 'Update-ID', value: r.updateId, mono: true }, { name: 'Art der Installation', value: r.occasion ? `${bastionSay(r.kindText)}, ${bastionSay(r.occasion)}` : r.kindText }, { name: 'Richtlinie', value: r.policy, mono: true },
                { name: 'Auslöser', value: r.triggerText }, { name: r.kind === 'manual' && r.job !== undefined && r.trigger === 'bastion' ? 'Angestoßen von' : 'So nennt es Windows', value: r.client, mono: true }, { name: 'Durchgang', value: r.runText, badge: Cls[r.run] }, { name: 'Neustart', value: r.restart }];
            const why = [{ name: 'Ursache', value: r.cause }, { name: 'Was hilft', value: r.advice }, { name: 'Fehlercode', value: r.code, mono: true }];
            bastionDetails(r.title, [{ title: '', facts: facts.filter(f => f.value) }, ...(r.cause ? [{ title: 'Ursache', facts: why.filter(f => f.value) }] : [])], { device: { id: r.agent, name: r.device, place: r.customer ?? '' }, actions: r.state === 'failed' && r.trigger === 'bastion' ? [{ label: 'Protokoll öffnen', run: () => window.bastionInstallError.open(error(r)) }] : [] });
        }
        for (const x of [from, to, minor]) x.addEventListener('change', t.reload);
        for (const b of all('[data-pm-preset]')) b.addEventListener('click', () => {
            const p = b.dataset.pmPreset;
            from.value = day(p === 'today' ? 0 : p === 'week' ? 6 : 30); to.value = day(0); filters.state.value = ['failed', 'partial', 'again', 'undelivered'].includes(p) ? p : '';
            b.closest('details').open = false; t.reload();
        });
    }

    // ---------- Update-Steuerung ----------
    function control() {
        const Look = { policy: ['ok', 'Per Richtlinie'], paused: ['warn', 'Pausiert'], windows: ['info', 'Windows'], none: ['bad', 'Ohne Updates'] }, buttons = all('[data-pm-state] [data-state]');
        let state = ['none', 'paused', 'policy', 'windows'].includes(asked.get('state')) ? asked.get('state') : '';
        const show = s => { state = s; for (const b of buttons) b.setAttribute('aria-pressed', b.dataset.state === s); };
        show(state);
        const t = table('patch-control', {
            none: 'Noch kein Windows-Gerät.',
            match: r => (!state || r.state === state) && has(filters.customer.value, r.customerId ?? '') && has(filters.type.value, r.type) && has(filters.customerTag.value, r.customerTags.length ? r.customerTags : ['']) && (!search.value.trim() || finds(`${r.device}\n${r.customer ?? ''}\n${bastionSay(r.reason)}\n${r.policy ?? ''}`, search.value)),
            async load() {
                const r = await get('Control');
                if (!r) return null;
                const n = s => r.rows.filter(x => x.state === s).length, none = r.rows.filter(x => x.state === 'none'), servers = none.filter(x => x.server).length, tiles = $('[data-pm-tiles]'), warn = $('[data-pm-warn]');
                const tile = (label, value, cls, s) => { const b = el('button', 'card pm-tile ' + cls, el('strong', null, String(value)), el('span', null, label)); b.type = 'button'; b.addEventListener('click', () => { show(s); t.restart(); }); return b; };
                tiles.replaceChildren(tile('Ohne Updates', none.length, none.length ? 'bad' : '', 'none'), tile('Davon Server', servers, servers ? 'bad' : '', 'none'), ...n('paused') ? [tile('Pausiert', n('paused'), 'warn', 'paused')] : [], tile('Per Richtlinie gesteuert', n('policy'), 'ok', 'policy'), tile('Von Windows aktualisiert', n('windows'), 'info', 'windows')); tiles.hidden = false;
                warn.hidden = !none.length; warn.textContent = none.length === 1 ? '1 Gerät bekommt zurzeit keine Windows-Updates. Weise ihm eine Patch-Richtlinie zu oder schalte die automatischen Updates am Gerät wieder ein.' : `${none.length} Geräte bekommen zurzeit keine Windows-Updates. Weise ihnen eine Patch-Richtlinie zu oder schalte die automatischen Updates an den Geräten wieder ein.`;
                fill('customer', pairs(r.rows.map(x => [x.customerId, x.customer]))); fill('customerTag', names(r.rows.flatMap(x => x.customerTags))); fill('type', names(r.rows.map(x => x.type)).map(([v]) => [v, bastionSay(v)]));
                return r.rows;
            },
            row(r) {
                const seen = el('td', 'nowrap', r.online ? el('span', 'status online', 'Online') : when(r.lastSeen)); seen.dataset.sort = r.online ? Date.now() : r.lastSeen ?? 0;
                const tr = el('tr', null, el('td', 'host', link(`/devices/${r.id}?tab=updates`, r.device, 'host-link')), cell(null, r.customer && raw('span', null, r.customer)), el('td', null, r.type), el('td', null, el('span', 'badge ' + Look[r.state][0], Look[r.state][1]), r.wsus && el('span', 'badge outline pm-wsus', 'WSUS')), el('td', 'pm-wide', el('span', null, r.reason), r.pausedUntil && note(`Pausiert bis ${when(r.pausedUntil)}`)), cell(null, r.policy && link(`${Page}?tab=policies&open=${r.policyId}`, r.policy)), seen);
                tr.dataset.href = `/devices/${r.id}?tab=updates`;
                return tr;
            },
        });
        for (const b of buttons) b.addEventListener('click', () => { show(b.dataset.state); t.restart(); });
    }

    // ---------- Richtlinien ----------
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], LongDays = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'];
    const Settings = [['patch', 'Aktiv', 'Bastion installiert die Updates nach den Freigaben und dem Zeitplan darunter, auch für andere Microsoft-Produkte wie SQL Server. Windows installiert auf diesen Geräten nichts mehr von selbst. Wer am Gerät selbst nach Updates sucht, sieht dort weiter alle.'], ['pause', 'Windows-Updates pausieren', 'Vorübergehend installiert weder Bastion noch Windows etwas von selbst. Von Hand geht es in Bastion weiter.'], ['windows', 'Windows macht es selbst', 'Bastion installiert nichts und stellt die automatischen Updates wieder ein wie vorher. Windows holt sich die Updates dann wieder selbst, auch für andere Microsoft-Produkte.'],
        ['off', 'Richtlinie deaktiviert', 'Dasselbe wie der Schalter oben: Die Richtlinie zählt nicht. Für ihre Geräte gilt die nächste passende, sonst installiert Windows wieder selbst.']];
    const Restarts = [['never', 'Nie', 'Bastion startet nichts neu.'], ['ask', 'Mit Rückfrage beim Benutzer', 'Wenn Windows einen Neustart braucht. Ist niemand angemeldet, startet das Gerät gleich neu.'], ['needed', 'Bei Bedarf neu starten', 'Nur wenn Windows es verlangt, zwei Minuten nach einer Warnung.'], ['neededoff', 'Bei Bedarf herunterfahren', 'Nur wenn Windows einen Neustart verlangt. Das Gerät bleibt danach aus.'],
        ['always', 'Immer neu starten', 'Zu jedem Termin, auch wenn es nichts zu installieren gab.'], ['alwaysoff', 'Immer herunterfahren', 'Zu jedem Termin, auch wenn es nichts zu installieren gab. Das Gerät bleibt danach aus.'], ['installed', 'Nach Installation neu starten', 'Sobald mindestens ein Update installiert ist, auch wenn Windows es nicht verlangt.']];
    const Fresh = { id: '', name: '', enabled: false, priority: 0, mode: 'patch', office: false, schedule: 'timed', times: ['02:00'], missed: 'skip', atBoot: false, repeat: 'weekly', days: 31, day: 1, week: 0, restart: 'never', postpone: true, asks: 3, askEvery: 60, warnings: [30, 15, 5, 1], assignments: [],
        approvals: [['other', 'manual', null], ['low', 'allow', null], ['moderate', 'allow', null], ['important', 'allow', null], ['critical', 'allow', null]].map(([severity, action, days]) => ({ severity, action, days })) };
    function policies() {
        const list = $('[data-pm-policies]'), form = $('[data-pm-form]');
        let rows = [], targets = [], current = null, dirty = false, draft = null, read = null;
        const by = id => rows.find(p => p.id === id);
        async function leave() {
            if (!dirty) return true;
            if (!await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) return false;
            draft?.saved(); dirty = false; return true;
        }
        async function load(open) {
            const silent = quiet, was = JSON.stringify(by(current)), r = await get('Policies');
            if (!r) return;
            rows = r.rows; targets = r.targets; draw();
            // Wer gerade etwas ändert, behält seine Eingaben, und eine unveränderte Richtlinie bleibt einfach stehen.
            if (silent && (dirty || current && JSON.stringify(by(current)) === was)) return;
            const p = by(open) ?? by(current) ?? rows[0];
            if (p) show(p); else if (manage) form.replaceChildren(el('p', 'muted', 'Noch keine Richtlinie angelegt. Mit „Neue Richtlinie“ geht es los.')); else form.replaceChildren(el('p', 'muted', 'Noch keine Richtlinie angelegt.'));
        }
        function draw() {
            const hits = rows.filter(p => !search.value.trim() || finds([p.name, ...p.assignments.map(a => a.name)].join('\n'), search.value));
            list.replaceChildren(...hits.map(p => {
                const name = el('button', 'pm-item-name', p.name); name.type = 'button'; name.translate = false;
                const toggle = swatch(p.enabled, manage && (async on => { if (current === p.id && !await leave()) return false; const ok = await act('TogglePolicy', { policy: p.id, on }); if (ok) load(current); return ok; }), 'Richtlinie aktiv');
                const under = el('div', 'pm-item-under', ...p.assignments.map(a => a.href ? link(a.href, a.name, 'plain fine') : raw('span', 'fine', a.name)));
                if (!p.assignments.length) under.append(el('span', 'muted fine', 'Keine Zuweisung'));
                const off = p.assignments.length > 0 && p.assignments.every(a => !a.active);
                const item = el('div', 'pm-item' + (p.id === current ? ' active' : '') + (p.enabled ? '' : ' off'), el('div', 'pm-item-top', name, toggle), under, el('small', 'muted', p.pausedUntil ? `Pausiert bis ${when(p.pausedUntil)}` : p.text), el('div', 'pm-item-marks', ...p.extras.map(x => el('span', 'badge outline', x.text)), !p.enabled ? el('span', 'badge outline', 'Ausgeschaltet') : el('span', 'badge outline', p.devices === 1 ? 'gilt für 1 Gerät' : `gilt für ${p.devices} Geräte`), p.enabled && p.beaten > 0 && el('span', 'badge outline', p.beaten === 1 ? 'auf 1 Gerät überstimmt' : `auf ${p.beaten} Geräten überstimmt`), off && el('span', 'badge warn', 'Regel inaktiv')));
                item.addEventListener('click', async e => { if (!e.target.closest('a, label, input') && p.id !== current && await leave()) show(p); });
                return item;
            }));
            if (!hits.length) list.append(el('p', 'muted', rows.length ? 'Nichts passt zur Suche.' : 'Noch keine Richtlinie angelegt.'));
        }
        const group = (title, ...kids) => el('fieldset', 'pm-group', el('legend', null, title), ...kids);
        const options = (name, entries, value, change) => {
            const box = el('div', 'pm-choices');
            for (const [v, label, hint] of entries) { const r = el('input'); Object.assign(r, { type: 'radio', name, value: v, checked: v === value }); r.addEventListener('change', change); box.append(el('label', 'pm-choice', r, el('span', null, el('strong', null, label), hint && el('small', 'muted', hint)))); }
            return { box, get value() { return box.querySelector('input[type=radio]:checked')?.value; } };
        };

        /** Auswahlmenü, darunter die Erklärung zum gewählten Eintrag. */
        const choice = (label, entries, value, title) => {
            const list = select(entries.map(([v, text]) => [v, text]), value), hint = el('small', 'muted');
            list.setAttribute('aria-label', label);
            return { list, box: title ? el('div', 'field', el('span', null, label), list, hint) : el('div', 'pm-pick', list, hint), get value() { return list.value; }, explain() { hint.textContent = entries.find(e => e[0] === list.value)?.[2] ?? ''; } };
        };

        function show(p) {
            current = p.id; dirty = false; draw();
            if (p.id) window.history.replaceState(null, '', `${Page}?tab=policies&open=${p.id}`);
            build(p);
            const base = read();
            draft = manage ? window.bastionDraft({ key: `${Page}#${p.id || 'neu'}`, base, isDirty: () => dirty, read: () => read(), before: form.firstChild, apply(d) { build({ ...p, ...d }); dirty = true; bar(); } }) : null;
            draft?.offer();
        }
        let bar = () => { };
        function build(p) {
            const change = () => { dirty = JSON.stringify(read()) !== start; draft?.changed(); bar(); sync(); };
            const on = swatch(p.enabled, () => true, 'Richtlinie aktiv'), name = input(p.name, { max: 100 }), priority = input(p.priority, { type: 'number' });
            name.translate = false; Object.assign(priority, { min: -1000, max: 1000 });

            // ---- Zuweisungen ----
            const chosen = p.assignments.map(a => ({ ...a })), chips = el('div', 'pm-assignments'), add = select([]);
            add.dataset.search = ''; add.setAttribute('aria-label', 'Zuweisung hinzufügen');
            function drawChips() {
                chips.replaceChildren(...chosen.map(a => {
                    const label = a.href ? link(a.href, a.name) : raw('span', null, a.name);
                    return el('div', 'pm-assignment', label, !a.active && el('span', 'badge warn', 'Regel inaktiv'), manage && iconButton(Icons.close, 'Entfernen', () => { chosen.splice(chosen.indexOf(a), 1); drawChips(); change(); }));
                }));
                if (!chosen.length) chips.append(el('p', 'muted fine', 'Noch keine Zuweisung. Ohne gilt die Richtlinie für kein Gerät.'));
                const free = targets.filter(t => !chosen.some(a => a.id === t.id));
                add.replaceChildren(new Option(bastionSay('Zuweisung hinzufügen …'), ''), ...free.map(t => {
                    const taken = t.used && t.used !== p.id && by(t.used), o = new Option([t.name, !t.active && `(${bastionSay('inaktiv')})`, taken && `(${bastionSay(`gehört schon zu „${taken.name}“`)})`].filter(Boolean).join(' '), t.id);
                    o.disabled = !!taken; return o;
                }));
                add.value = '';
            }
            add.addEventListener('change', e => { e.stopPropagation(); const t = targets.find(x => x.id === add.value); if (!t) return; chosen.push({ ...t }); drawChips(); change(); });
            const make = el('a', 'button secondary small', 'Neue Zuweisung anlegen'); make.href = '/assignments?new=1';

            // ---- Einstellung und Freigaben ----
            // „Richtlinie deaktiviert“ im Menü und der Schalter oben sind dasselbe. Was sonst eingestellt ist, bleibt dabei erhalten.
            let set = p.mode;
            const mode = choice('Einstellung', Settings, p.enabled ? set : 'off', true), approvals = new Map();
            const local = t => new Date(t - new Date(t).getTimezoneOffset() * 6e4).toISOString().slice(0, 16), until = input(p.pausedUntil ? local(new Date(p.pausedUntil).getTime()) : '', { type: 'datetime-local' });
            until.min = local(Date.now());
            mode.list.addEventListener('change', () => { on.input.checked = mode.value !== 'off'; if (on.input.checked) set = mode.value; });
            on.input.addEventListener('change', () => { mode.list.value = on.input.checked ? set : 'off'; });
            const pause = el('div', null, field('Pausieren bis (optional)', until, 'Danach installiert die Richtlinie von selbst wieder. Ohne Angabe bleibt sie pausiert, bis du sie auf „Aktiv“ stellst. Termine aus der Pause holt sie nicht nach.'));
            const grid = el('div', 'pm-approvals', el('span', 'muted', 'Schweregrad'), el('span', 'muted', 'Aktion'), el('span', 'muted', 'Verzögerung in Tagen'));
            for (const [key, label, cls] of Severities) {
                const a = p.approvals.find(x => x.severity === key), what = select(Actions, a.action), days = input(a.days ?? '', { type: 'number', placeholder: 'wie Kategorie' });
                Object.assign(days, { min: 0, max: 365 }); what.setAttribute('aria-label', label); days.setAttribute('aria-label', `${bastionSay('Verzögerung in Tagen')}: ${bastionSay(label)}`);
                approvals.set(key, { what, days }); grid.append(el('span', 'badge ' + (cls || 'outline'), label), what, days);
            }
            const nothing = el('p', 'notice warn-box', 'Alles steht auf „Ignorieren“: Bastion installiert keine Windows-Updates und stellt die automatischen Updates wieder ein wie vorher. Windows holt sich die Updates dann wieder selbst. Soll nur kommen, was du von Hand freigibst, nimm „Manuell“.');
            const office = check('Auch Microsoft 365 und Office (Klick-und-Los) aktualisieren', p.office, null, 'Gilt für Office, das sich selbst aktualisiert. Es kommt ohne Verzögerung dran.');

            // ---- Zeitplan ----
            const schedule = options('schedule', [['now', 'Sofortige Installation', 'Sobald ein Update freigegeben ist, auch tagsüber.'], ['timed', 'Zeitabhängige Installation', 'Nur zu festen Uhrzeiten.']], p.schedule, change);
            const clocks = el('div', 'pm-times'), atBoot = check('Beim Neustart installieren', p.atBoot, null, 'Zusätzlich zu den Uhrzeiten: Etwa fünf Minuten nach jedem Neustart des Geräts kommt dran, was die Richtlinie erlaubt. Dasselbe Update versucht Bastion dabei nur einmal in 24 Stunden.');
            const missed = select([['day', 'Nur am selben Tag'], ['next', 'Bis zum nächsten Termin']], p.missed === 'day' ? 'day' : 'next'), late = check('Verpassten Zeitpunkt nachholen', p.missed !== 'skip', null, 'War das Gerät zur Uhrzeit aus, installiert es, sobald es wieder da ist. Sonst wartet es bis zum nächsten Termin.');
            const lateMore = el('div', 'pm-sub', field('So lange nachholen', missed)), calm = el('p', 'muted fine', 'Beim Nachholen und nach einem Neustart arbeitet vielleicht gerade jemand am Gerät. Dann startet Bastion es nur neu, wenn Windows das braucht, und fährt es nie herunter.');
            const more = button('Weitere Uhrzeit', 'secondary small', () => { const last = times.at(-1).value || '02:00', [h, m] = last.split(':').map(Number); clock(`${String((h + 2) % 24).padStart(2, '0')}:${String(m).padStart(2, '0')}`); change(); }); more.prepend(icon(Icons.plus));
            const times = [];
            function clock(value) {
                const t = input(value, { type: 'time' }), bin = iconButton(Icons.bin, 'Uhrzeit entfernen', () => { times.splice(times.indexOf(t), 1); line.remove(); change(); }, 'danger'), line = el('div', 'pm-time', t, bin);
                t.required = true; times.push(t); clocks.append(line);
            }
            p.times.forEach(clock);
            const repeat = select([['daily', 'Täglich'], ['weekly', 'Wöchentlich'], ['monthly', 'Monatlich']], p.repeat), day = input(p.day || 1, { type: 'number' }); Object.assign(day, { min: 1, max: 28 });
            const ticks = Days.map((d, i) => { const t = el('input'); Object.assign(t, { type: 'checkbox', checked: p.repeat === 'weekly' ? (p.days & 1 << i) !== 0 : i < 5 }); return t; });
            const weekdays = el('div', 'field', el('span', null, 'Wochentage'), el('div', 'mt-days', ...ticks.map((t, i) => el('label', 'mt-day', t, el('span', null, Days[i])))));
            const on2 = options('monthly', [['day', 'An einem Tag im Monat'], ['week', 'An einem Wochentag im Monat']], p.week ? 'week' : 'day', change);
            const week = select([['1', 'ersten'], ['2', 'zweiten'], ['3', 'dritten'], ['4', 'vierten'], ['5', 'letzten']], String(p.week || 2)), weekday = select(LongDays.map((d, i) => [String(1 << i), d]), p.week ? String(p.days) : '2');
            const dayField = field('Tag im Monat (1–28)', day), weekField = el('div', 'pm-nth', el('span', null, 'Am'), week, weekday), monthly = el('div', 'pm-monthly', on2.box, dayField, weekField);
            const timed = el('div', 'pm-stack', el('div', 'field', el('span', null, 'Uhrzeiten (Ortszeit des Geräts)'), clocks), el('div', 'pm-more', more, el('small', 'muted', 'Jede Uhrzeit ist ein eigener Durchgang mit eigenem Neustart. So kommen auch Updates mit, die Windows erst nach dem Neustart anbietet. Höchstens vier Uhrzeiten, mindestens zwei Stunden Abstand.')), field('Wiederholen', repeat), weekdays, monthly, el('div', 'pm-stack pm-extras', atBoot, late, lateMore, calm));

            // ---- Neustart ----
            const restart = choice('Neustart-Verhalten', Restarts, p.restart), postpone = check('Benutzer darf den Neustart verschieben', p.postpone), asks = input(p.asks, { type: 'number' }), every = select([['15', '15 Minuten'], ['30', '30 Minuten'], ['60', '1 Stunde'], ['120', '2 Stunden'], ['240', '4 Stunden'], ['360', '6 Stunden'], ['480', '8 Stunden']], String(p.askEvery));
            Object.assign(asks, { min: 1, max: 20 });
            const askMore = el('div', 'form-row', field('Neustart erzwingen nach (Anfragen)', asks), field('Verzögerung pro Anfrage', every)), warns = el('div', 'pm-times'), warnings = [];
            const moreWarnings = button('Weitere Vorwarnung', 'secondary small', () => { warning([30, 15, 5, 1, 60, 10, 2].find(m => !warnings.some(w => Number(w.value) === m)) ?? ''); change(); }); moreWarnings.type = 'button'; moreWarnings.prepend(icon(Icons.plus));
            function warning(value) {
                const m = input(value, { type: 'number' }), bin = iconButton(Icons.bin, 'Vorwarnung entfernen', () => { warnings.splice(warnings.indexOf(m), 1); line.remove(); change(); }, 'danger'), line = el('div', 'pm-time pm-warning', m, el('span'), bin);
                Object.assign(m, { min: 1, max: 240, required: true, ariaLabel: 'Minuten vor dem Neustart' }); warnings.push(m); warns.append(line);
            }
            (p.warnings ?? Fresh.warnings).forEach(warning);
            const ask = el('div', 'pm-stack', postpone, askMore, el('div', 'field', el('span', null, 'Vorwarnungen vor dem Neustart'), warns), el('div', 'pm-more', moreWarnings, el('small', 'muted', 'Lässt sich der Neustart nicht mehr verschieben, warnt Bastion den Benutzer so viele Minuten vorher. Jede Meldung kommt, auch wenn er die vorige geschlossen hat. Die höchste Zahl bestimmt, wie viel Zeit ihm bleibt.')));

            const groups = {
                approvals: group('Automatische Freigabe', el('p', 'muted fine', 'Der Schweregrad kommt von Microsoft oder aus der Kategorie, wenn du dort einen eingestellt hast. Steht hier eine Verzögerung, gilt sie statt der in der Kategorie.'), grid, el('p', 'muted fine', 'Zu „Andere“ gehören ab Werk auch Treiber, Firmware, optionale Updates und Funktionsupdates wie eine neue Windows-Version. Ihren Schweregrad und ihre Verzögerung stellst du unter „Kategorie“ ein.'), nothing, office),
                schedule: group('Zeitplan', schedule.box, timed), restart: group('Neustart-Verhalten', restart.box, ask),
            };
            function sync() {
                const isTimed = schedule.value === 'timed';
                for (const g of Object.values(groups)) g.hidden = set === 'windows';
                timed.hidden = !isTimed; lateMore.hidden = !late.input.checked; calm.hidden = !late.input.checked && !atBoot.input.checked; weekdays.hidden = repeat.value !== 'weekly'; monthly.hidden = repeat.value !== 'monthly'; dayField.hidden = on2.value !== 'day'; weekField.hidden = on2.value !== 'week';
                nothing.hidden = [...approvals.values()].some(a => a.what.value !== 'ignore');
                askMore.hidden = !postpone.input.checked; more.disabled = times.length >= 4 || !manage;
                for (const b of clocks.querySelectorAll('.icon-button')) b.hidden = times.length < 2;
                for (const w of warnings) w.nextElementSibling.textContent = Number(w.value) === 1 ? 'Minute' : 'Minuten';
                moreWarnings.disabled = warnings.length >= 6 || !manage;
                for (const b of warns.querySelectorAll('.icon-button')) b.hidden = warnings.length < 2;
                for (const { what, days } of approvals.values()) days.disabled = what.value !== 'allow' || !manage;
                // „Immer“ braucht einen Termin.
                for (const o of restart.list.options) o.disabled = !isTimed && o.value.startsWith('always');
                if (restart.list.selectedOptions[0]?.disabled) restart.list.value = 'needed';
                pause.hidden = mode.value !== 'pause'; ask.hidden = restart.value !== 'ask';
                mode.explain(); restart.explain();
            }
            read = () => ({
                enabled: on.input.checked, name: name.value, assignments: chosen.map(a => ({ ...a })), priority: Number(priority.value || 0), mode: set, pausedUntil: set === 'pause' && until.value ? new Date(until.value).toISOString() : null, approvals: [...approvals].map(([s, a]) => ({ severity: s, action: a.what.value, days: a.days.value === '' ? null : Number(a.days.value) })), office: office.input.checked,
                schedule: schedule.value, times: times.map(t => t.value), missed: late.input.checked ? missed.value : 'skip', atBoot: atBoot.input.checked, repeat: repeat.value, days: repeat.value === 'monthly' ? Number(weekday.value) : ticks.reduce((n, t, i) => n | (t.checked ? 1 << i : 0), 0), day: Number(day.value || 0), week: repeat.value === 'monthly' && on2.value === 'week' ? Number(week.value) : 0,
                restart: restart.value, postpone: postpone.input.checked, asks: Number(asks.value || 0), askEvery: Number(every.value), warnings: warnings.map(w => Number(w.value || 0)),
            });
            const error = errorLine(), save = button('Speichern', '', send), drop = button('Verwerfen', 'secondary', async () => { if (await leave()) { if (p.id) show(by(p.id)); else load(); } }), gone = p.id && button('Löschen', 'secondary danger-text', remove);
            async function send() {
                const bad = [...form.querySelectorAll('input')].find(i => !i.closest('[hidden]') && !i.checkValidity());
                if (bad) { bad.reportValidity(); return; }
                const v = read(), flat = Object.fromEntries(v.approvals.flatMap(a => [[a.severity, a.action], [a.severity + 'Days', a.days ?? -1]]));
                save.disabled = true;
                const r = await post('SavePolicy', { policy: p.id || null, ...v, ...flat, approvals: null, pausedUntil: v.pausedUntil ?? 'none', assignments: v.assignments.map(a => a.id).join(',') || 'none', times: v.times.join(','), warnings: v.warnings.join(',') });
                save.disabled = false;
                if (!r.ok) { say(error, r.message); return; }
                draft?.saved(); dirty = false; bastionToast(r.message, 'ok'); load(r.id);
            }
            async function remove() {
                if (!await bastionConfirm(p.devices === 1 ? 'Sie gilt zurzeit für 1 Gerät. Dort gilt danach die nächste passende Richtlinie, sonst installiert Windows wieder selbst.' : p.devices ? `Sie gilt zurzeit für ${p.devices} Geräte. Dort gilt danach die nächste passende Richtlinie, sonst installiert Windows wieder selbst.` : 'Sie gilt zurzeit für kein Gerät.', { title: `Richtlinie „${p.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
                draft?.saved(); dirty = false;
                if (await act('DeletePolicy', { policy: p.id })) { current = null; window.history.replaceState(null, '', `${Page}?tab=policies`); load(); }
            }
            const body = el('div', 'pm-body',
                el('div', 'pm-active', on, el('span', null, el('strong', null, 'Richtlinie aktiv'), el('small', 'muted', 'Ausgeschaltet zählt sie nicht. Für ihre Geräte gilt dann die nächste passende Richtlinie.'))),
                el('div', 'pm-first', field('Name', name), field('Priorität', priority, 'Treffen mehrere Richtlinien ein Gerät, gewinnt die höhere Zahl.')),
                (manage || p.assignments.some(a => a.name)) && el('div', 'field', el('span', null, 'Zuweisungen'), chips, manage && el('div', 'pm-add', add, make)),
                mode.box, pause, groups.approvals, groups.schedule, groups.restart, error);
            form.replaceChildren(body);
            if (manage) form.append(el('div', 'pm-foot', gone, el('span', 'remote-spacer'), drop, save)); else for (const x of body.querySelectorAll('input, select, button')) x.disabled = true;
            drawChips(); sync();
            const start = JSON.stringify(p.id ? (dirty ? null : read()) : read());
            bar = () => { drop.hidden = !dirty; save.disabled = !dirty && !!p.id; };
            body.addEventListener('input', change); body.addEventListener('change', change);
            bar();
        }
        search.addEventListener('input', draw);
        $('[data-pm-new]')?.addEventListener('click', async () => { if (!await leave()) return; show({ ...structuredClone(Fresh), priority: 0 }); form.querySelector('.pm-first input')?.focus(); });
        load(asked.get('open'));
        bastionFresh.every(() => quietly(load));
    }

    ({ categories, pending: () => updates(false), policies, manual: () => updates(true), blocks, history, control })[root.dataset.pm]();
})();
