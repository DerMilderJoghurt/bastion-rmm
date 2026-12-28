// Bastion RMM – Reiter „System“ auf der Geräteseite (ab 0.70.4). „Live abfragen“ holt nur den gezeigten Bereich und legt ihn im Inventar ab.
// Links stehen die Bereiche nach Gruppen (ab 0.71.0). Die meisten beschreibt der Server als Liste von Spalten, eigene Knöpfe kommen aus area-actions.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-system]');
    if (!root) return;
    const { el, button, iconButton, call } = window.bastionDom, A = window.bastionAreas;
    const $ = s => root.querySelector(s), $$ = s => [...root.querySelectorAll(s)];
    // Das Inventar ist auf Deutsch gespeichert, übersetzt wird erst die Zelle.
    const td = (text, cls) => el('td', cls, text === null || text === undefined || text === '' ? '—' : /\bmono\b/.test(cls) ? text : bastionSay(text));
    const badge = (text, cls) => el('td', null, el('span', 'badge ' + (cls || ''), bastionSay(text)));
    const stamp = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
    const day = v => new Date(v).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const stateEl = $('[data-live-state]'), filter = $('[data-sys-filter]'), empty = $('[data-sys-empty]'), failed = $('[data-sys-error]'), pane = $('[data-sys-pane]'), tools = $('[data-sys-tools]'), refreshButton = $('[data-live-refresh]');
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const defs = new Map(JSON.parse($('[data-sys-defs]').textContent).map(d => [d.kind, d])), allowed = new Set(root.dataset.ops.split(' ').filter(Boolean));
    const areas = {}, errors = {}, views = new Map();
    let shown = null, online = root.dataset.online === '1';
    const Pen = 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Dots = 'M5 12h.01M12 12h.01M19 12h.01';

    const ctx = kind => ({
        id: root.dataset.id, name: root.dataset.name, platform: root.dataset.platform, online, can: op => allowed.has(`${kind}:${op}`),
        done(state, at) { areas[kind] = { at, live: true, data: state }; delete errors[kind]; count(); if (shown === kind) render(); }, reload: () => load(true), area: other => areas[other]?.data, columns: other => defs.get(other)?.columns || [],
    });

    // ---- Bereiche mit eigener Form ----
    /** Nur Windows, und nur was nachweislich niemand benutzt. Der Agent prüft es vorher noch einmal. */
    const loose = (c, x) => x.platform === 'windows' && x.can('delete') && !!c.uses && !c.uses.length && !c.ca, cert = c => ({ thumbprint: c.thumbprint, store: c.store, subject: c.subject });
    A.add('sys.certs', {
        row: (c, x) => loose(c, x) ? [{ key: 'delete', label: 'Vom Gerät löschen …', danger: true, run: async () => { if (await window.bastionConfirm(`„${c.subject}“ von ${x.name} löschen?\n${bastionSay('Der Agent prüft vorher, ob es doch jemand benutzt. Programme, die Bastion nicht kennt, sieht er dabei nicht. Zurückholen lässt es sich nur aus einer Sicherung oder mit der ursprünglichen Datei.')}`, { danger: true, ok: 'Löschen' })) await A.send(x, 'sys.certs', 'delete', cert(c)); } }] : [],
        bulk: x => x.platform === 'windows' && x.can('delete') ? { one: 'Zertifikat', many: 'Zertifikate', text: () => 'Der Agent prüft vorher, ob es doch jemand benutzt.', name: c => c.subject, locked: c => !loose(c, x), send: c => A.send(x, 'sys.certs', 'delete', cert(c), { quiet: true }) } : null,
    });
    const Severity = { critical: ['Kritisch', 'bad'], error: ['Fehler', 'bad'], warning: ['Warnung', 'warn'] };
    const name = (text, ...more) => el('td', null, el('span', 'sw-name', text), ...more.filter(Boolean).flatMap(m => [' ', m]));
    const left = c => Math.floor((new Date(c.to) - Date.now()) / 86400000), limits = JSON.parse(root.dataset.certRules);
    /** Rest der Laufzeit, gefärbt wie auf der Seite „Zertifikate“ (CertificateRules.Judge). */
    const days = c => { const n = left(c), idle = c.uses && !c.uses.length && !c.ca && !limits.unused, tone = n < 0 || n < limits.bad ? 'bad' : n < (c.ca ? Math.max(limits.warn, limits.caWarn) : limits.warn) ? 'warn' : 'ok'; return [n < 0 ? 'Abgelaufen' : n === 1 ? '1 Tag' : `${n} Tage`, n >= 0 && c.renew === 'auto' && limits.renewOnly ? 'ok' : c.renew === 'failed' && tone === 'ok' ? 'warn' : idle && tone !== 'ok' ? '' : tone]; };
    const usedBy = c => c.uses?.length ? c.uses.join('\n') : c.uses ? c.ca ? 'Eigene Zertifizierungsstelle' : 'Niemand' : '';
    const printerTone = s => /offline|fehler|stau/i.test(s) ? 'bad' : /^(bereit|druckt)$/i.test(s) ? 'ok' : 'warn', yes = b => b ? 'Ja' : 'Nein';
    const fact = (n, value, mono, badge) => ({ name: n, value: value === null || value === undefined ? '' : String(value), mono: !!mono, badge: badge || '' });
    const Own = {
        'sys.security': { heads: ['Punkt', 'Stand'], row: f => [td(f.name), f.level ? badge(f.value, f.level) : td(f.value)] },
        'sys.ports': { heads: ['#Port', 'Protokoll', 'Programm', 'Adresse', 'Erreichbar'], row: p => [td(String(p.port), 'num mono'), td(p.protocol), td(p.process), td(p.address, 'mono fine'), p.local ? badge('Nur vom Gerät selbst') : badge('Im Netzwerk', 'info')] },
        'sys.shares': {
            heads: ['Name', 'Ordner', 'Art', 'Beschreibung'], title: s => s.name,
            row: s => [name(s.name, s.hidden && el('span', 'badge', 'Versteckt')), td(s.path, 'mono fine'), td(s.type), td(s.description, 'muted')],
            facts: s => [fact('Freigabe', s.name), fact('Netzwerkpfad', s.type === 'SMB' ? `\\\\${root.dataset.computer}\\${s.name}` : '', 1), fact('Ordner', s.path, 1), fact('Art', s.type), fact('Versteckt', yes(s.hidden)), fact('Beschreibung', s.description)],
        },
        'sys.printers': {
            heads: ['Drucker', 'Treiber', 'Anschluss', 'Freigegeben', 'Status', '#Aufträge'], title: p => p.name,
            row: p => [name(p.name, p.default && el('span', 'badge info', 'Standard')), td(p.driver), td(p.address || p.port, 'mono fine'), td(p.shared ? p.shareName || 'Ja' : 'Nein'), p.status ? badge(p.status, printerTone(p.status)) : td(null), td(p.jobs === null || p.jobs === undefined ? null : String(p.jobs), 'num')],
            facts: p => [fact('Drucker', p.name), fact('Treiber', p.driver), fact('Adresse', p.address, 1), fact('Anschluss', p.port, 1), fact('Standarddrucker', p.defaultFor ? `Ja, für ${p.defaultFor}` : yes(p.default)), fact('Freigegeben', p.shared ? p.shareName ? `Ja, als ${p.shareName}` : 'Ja' : 'Nein'),
                fact('Status', p.status, 0, p.status && printerTone(p.status)), fact('Aufträge', p.jobs), fact('Standort', p.location), fact('Kommentar', p.comment), fact('Änderbar', p.locked && `Nein. ${p.locked}`)],
        },
        'sys.drivers': { heads: ['Gerät', 'Art', 'Hersteller', 'Version', 'Datum'], row: d => [td(d.name), td(d.class), td(d.provider), td(d.version, 'mono fine'), td(d.date)] },
        'sys.certs': {
            heads: ['Ausgestellt für', 'Läuft ab', 'Rest', 'Benutzt von', 'Aussteller', 'Speicherort', 'Schlüssel', 'Fingerabdruck'], title: c => c.subject,
            row: c => [el('td', null, el('span', 'sw-name', c.subject), c.names && el('span', 'muted fine block', c.names)), td(day(c.to)), badge(...days(c)), td(usedBy(c), 'cert-uses'),
                td(c.issuer === c.subject ? 'Selbst ausgestellt' : c.issuer), td(c.store, 'fine'), td(c.hasKey === true ? 'Vorhanden' : c.hasKey === false ? 'Nein' : null), td(c.thumbprint, 'mono fine')],
            facts: c => [fact('Ausgestellt für', c.subject), fact('Weitere Namen', c.names), fact('Aussteller', c.issuer), fact('Gültig ab', stamp(c.from)), fact('Läuft ab', stamp(c.to)), fact('Rest', days(c)[0], 0, days(c)[1] || 'plain'), fact('Benutzt von', usedBy(c)), fact('Erneuerung', c.renewNote || (c.renew === 'auto' ? 'Erneuert sich selbst' : '')), fact('Schlüssel', c.key), fact('Privater Schlüssel', c.hasKey === true ? 'Liegt auf dem Gerät' : c.hasKey === false ? 'Nein' : ''), fact('Fingerabdruck', c.thumbprint, 1), fact('Speicherort', c.store, 1)],
        },
        'sys.events': {
            heads: ['Zuletzt', 'Stufe', '#Anzahl', 'Quelle', 'Meldung', 'Protokoll', 'ID'], title: e => e.source,
            row: e => [td(stamp(e.last)), badge(...(Severity[e.level] || [e.level, ''])), td(String(e.count), 'num'), td(e.source), td(e.message, 'sys-message'), td(e.log), td(e.id, 'mono fine')],
        },
    };
    /** Überschriften, Zellen und Einzelheiten eines Bereichs, gleich ob eigen oder vom Server beschrieben. */
    function shape(def) {
        if (def.columns) {
            const cols = def.columns.filter(c => c.type !== 'hidden' && !c.detail);
            return { heads: cols.map(c => (c.type === 'num' || c.type === 'bytes' ? '#' : '') + c.title), row: r => cols.map((c, i) => { const t = A.cell(c, r); if (!i) t.classList.add('sys-first'); return t; }), title: r => A.format(def.columns[0].type, r[def.columns[0].key]) || def.title, facts: r => A.facts(def.columns, r) };
        }
        const own = Own[def.kind];
        return { ...own, title: own.title || (r => r.name || def.title), facts: own.facts || (r => { const cells = own.row(r); return own.heads.map((h, i) => fact(h.replace('#', ''), cells[i].textContent === '—' ? '' : cells[i].textContent, cells[i].classList.contains('mono'))); }) };
    }

    // ---- Tabelle ----
    const words = () => filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const matches = x => { const text = Object.values(x).filter(v => typeof v === 'string' || typeof v === 'number').flatMap(v => [v, bastionSay(v)]).join(' ').toLowerCase(); return words().every(w => text.includes(w)); };
    function table(key, heads, row, { bulk, act } = {}) {
        const t = el('table', 'devices live-table'), body = el('tbody'), head = el('tr'), wrap = el('div', 'table-scroll', t);
        t.dataset.cols = 'sys-' + key;
        if (bulk) head.append(Object.assign(el('th', 'sel'), {}));
        head.append(...heads.map(h => el('th', h[0] === '#' ? 'num' : null, bastionSay(h.replace('#', '')))));
        if (act) { const th = el('th', 'live-actions'); th.dataset.filter = 'off'; head.append(th); }
        t.append(el('thead', null, head), body);
        const box = el('div', null, wrap);
        let items = [], picks = null;
        const foot = window.bastionPaging.footerAfter(wrap, 'sys-' + key, () => draw());
        const line = x => { const tr = el('tr', null, ...(bulk ? [bulk.locked(x) ? picks.cell() : picks.cell(bulk.name(x) + '\n' + (x.path || x.port || x.id || x.thumbprint || ''), bulk.name(x), x)] : []), ...row(x, act)); return tr; };
        const cf = window.bastionFilter.attach(t, { items: () => items, row: line, change: () => { foot.reset(); draw(); } });
        if (bulk) picks = window.bastionBulk(t, { one: bulk.one, many: bulk.many, take: bulk.take, final: bulk.final, text: bulk.text, remove: bulk.send, done: () => load(true) });
        function draw() {
            const list = foot.slice(cf.apply(items));
            body.replaceChildren(...list.map(line));
            if (!list.length) { const none = el('td', 'empty-row', 'Nichts passt zum Filter.'); none.colSpan = head.children.length; body.append(el('tr', null, none)); }
        }
        return { box, set(next) { items = next; draw(); } };
    }
    /** Ein Bereich als Tabelle, mit Einzelheiten beim Klick und dem Menü rechts. */
    function list(def) {
        const s = shape(def), c = ctx(def.kind), bulk = A.bulk(def.kind, c), actions = r => A.row(def.kind, r, c), acts = !!A.find(def.kind)?.row && [...allowed].some(a => a.startsWith(def.kind + ':'));
        const menu = (r, x, y) => { const all = actions(r); if (all.length) window.bastionMenu(x, y, s.title(r), [all.filter(a => !a.danger), all.filter(a => a.danger)].filter(g => g.length).map(g => g.map(a => window.bastionMenu.item(a.key, a.key === 'edit' ? Pen : a.danger ? Trash : a.icon || '', a.label, '', a.danger ? 'danger-text' : '')).join('')), key => all.find(a => a.key === key)?.run()); return all.length > 0; };
        return table(def.key, s.heads, r => {
            const cells = s.row(r);
            if (acts) {
                const all = actions(r), edit = all.find(a => a.key === 'edit'), drop = all.find(a => a.key === 'delete'), rest = all.filter(a => a !== edit && a !== drop);
                cells.push(el('td', 'live-actions', edit && iconButton(Pen, edit.label.replace(' …', ''), edit.run), rest.length > 0 && iconButton(Dots, 'Weitere Aktionen', b => { const q = b.getBoundingClientRect(); menu(r, q.left, q.bottom + 4); }), drop && iconButton(Trash, drop.label.replace(' …', ''), drop.run, 'danger')));
            }
            queueMicrotask(() => {
                const tr = cells[0]?.parentElement;
                if (!tr || tr.dataset.rowDetails !== undefined) return;
                tr.dataset.rowDetails = '';
                tr.addEventListener('click', async e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) window.bastionDetails(s.title(r), def.columns ? await A.blocks(def.kind, def.columns, r, root.dataset.id) : [{ title: '', facts: s.facts(r).filter(f => f.value) }], { under: `${def.title} auf ${root.dataset.name}`, actions: actions(r) }); });
                if (acts) tr.addEventListener('contextmenu', e => { if (!e.shiftKey && menu(r, e.clientX, e.clientY)) e.preventDefault(); });
            });
            return cells;
        }, { bulk, act: acts });
    }
    function network() {
        const facts = el('dl', 'facts sys-facts'), box = el('div', null, facts), parts = {};
        for (const [part, title, heads, row] of [['routes', 'Routen', ['Ziel', 'Gateway', 'Netzwerkkarte', '#Metrik'], r => [td(r.target, 'mono'), td(r.gateway, 'mono'), td(r.interface), td(r.metric == null ? null : String(r.metric), 'num')]],
            ['hosts', 'Eigene Einträge in der hosts-Datei', ['Adresse', 'Namen'], h => [td(h.address, 'mono'), td(h.names, 'mono')]]]) {
            const head = el('h3', 'sys-title', title), t = table(part, heads, row);
            parts[part] = { head, t }; box.append(head, t.box);
        }
        return { box, set(n) {
            facts.replaceChildren(...[['DNS-Server', n.dns.join(', ')], ['DNS-Suffixe', n.suffixes.join(', ')], ['Proxy', n.proxy || 'Keiner']].flatMap(([k, v]) => [el('dt', null, k), el('dd', null, v || '—')]));
            for (const [part, p] of Object.entries(parts)) { const l = n[part].filter(matches); p.head.hidden = p.t.box.hidden = !n[part].length; if (n[part].length) p.t.set(l); }
        } };
    }

    function render() {
        const def = defs.get(shown), area = areas[shown], error = errors[shown], actions = A.find(shown), c = ctx(shown);
        $$('[data-area]').forEach(b => b.setAttribute('aria-current', String(b.dataset.area === shown)));
        const pick = $('[data-sys-pick]'); if (pick.value !== shown) pick.value = shown;
        $('[data-sys-name]').textContent = def.title; $('[data-sys-text]').textContent = def.text || '';
        failed.hidden = !error;
        if (error) failed.textContent = `Bei der letzten Inventarisierung konnte das Gerät diesen Bereich nicht lesen. ${bastionSay(error)}`;
        const create = area && actions?.create?.(c), extra = area && actions?.extra?.(c) || [];
        tools.replaceChildren(...extra.map(x => button(x.label, 'secondary small', () => x.run())), ...(create ? [button(create.label, 'small', () => create.run())] : []));
        if (!area) { pane.replaceChildren(); filter.hidden = true; empty.hidden = !!error; empty.textContent = 'Dazu ist noch nichts gespeichert.'; setState(online ? 'Noch kein Stand' : 'Gerät offline'); return; }
        setState(area.live ? `Live, Stand ${new Date(area.at).toLocaleTimeString(bastionLang.dates)}` : `${online ? '' : 'Gerät offline, '}Stand der Inventarisierung ${stamp(area.at)}`, area.live ? 'online' : '');
        const plain = Array.isArray(area.data), none = plain && !area.data.length;
        filter.hidden = none || !!actions?.view;
        empty.hidden = !none; empty.textContent = def.none;
        if (none) { pane.replaceChildren(); return; }
        let view = views.get(shown);
        if (!view) views.set(shown, view = actions?.view ? actions.view(ctx(shown), def) : shown === 'sys.network' ? network() : list(def));
        if (view.box.parentElement !== pane) pane.replaceChildren(view.box);
        view.set(plain && !actions?.view ? area.data.filter(matches) : area.data, c);
    }
    function count() {
        const any = Object.keys(areas).length > 0;
        for (const b of $$('[data-area]')) {
            const area = areas[b.dataset.area], n = area && Array.isArray(area.data) && b.dataset.area !== 'sys.security' && !A.find(b.dataset.area)?.view ? area.data.length : null;
            b.querySelector('.sys-count').textContent = n === null ? '' : n.toLocaleString(bastionLang.numbers);
            b.classList.toggle('sys-failed', !!errors[b.dataset.area]);
            // Treiber gibt es z. B. unter Linux nicht. Ist sonst etwas da, fehlt der Bereich also zu Recht.
            b.hidden = !area && !errors[b.dataset.area] && any;
        }
        for (const g of $$('[data-sys-group]')) g.hidden = !g.querySelector('[data-area]:not([hidden])');
        $('[data-sys-pick]').replaceChildren(...$$('[data-sys-group]:not([hidden])').map(g => { const o = document.createElement('optgroup'); o.label = g.dataset.sysGroup; o.append(...[...g.querySelectorAll('[data-area]:not([hidden])')].map(b => new Option(defs.get(b.dataset.area).title, b.dataset.area))); return o; }));
    }
    async function load(refresh = false, quiet = false) {
        if (refresh) { refreshButton.disabled = true; setState('Wird live abgefragt …', 'maint'); }
        const asked = shown;
        if (refresh) await A.find(asked)?.live?.(ctx(asked));
        let r;
        try { r = await call(`${root.dataset.base}?handler=System${refresh ? `&refresh=true&kind=${asked}` : ''}`); } catch (e) { r = { ok: false, message: e.message, online }; }
        if (!refresh && bastionFresh.same(root, r) && quiet) return;
        const was = online;
        online = r.online !== false;
        if (was !== online) views.clear();
        refreshButton.disabled = !online;
        if (!online) refreshButton.dataset.tip = 'Das Gerät ist offline, eine Live-Abfrage geht erst wieder, wenn es online ist'; else delete refreshButton.dataset.tip;
        if (!r.ok) {
            if (refresh) { render(); window.bastionToast(r.message, 'error'); return; }
            setState(r.message);
            return;
        }
        if (refresh) delete errors[asked];
        else { for (const k of Object.keys(errors)) delete errors[k]; Object.assign(errors, r.errors); }
        Object.assign(areas, r.areas);
        count();
        if (!areas[shown] && !errors[shown]) shown = $$('[data-area]').find(b => areas[b.dataset.area])?.dataset.area ?? shown;
        render();
    }
    function show(kind) {
        shown = kind; filter.value = '';
        history.replaceState(null, '', `#${defs.get(kind).key}`);
        render(); window.dispatchEvent(new Event('resize'));
    }
    // Die Ausnahmen von Defender stehen seit 0.100.0 im Reiter „Virenscanner“, alte Links führen dorthin.
    const moved = kind => kind === 'sys.defender' && root.dataset.antivirus ? (location.replace(root.dataset.antivirus), true) : false;
    $$('[data-area]').forEach(b => b.addEventListener('click', () => { if (!moved(b.dataset.area)) show(b.dataset.area); }));
    $('[data-sys-pick]').addEventListener('change', e => { if (!moved(e.target.value)) show(e.target.value); });
    filter.addEventListener('input', render);
    refreshButton.addEventListener('click', () => load(true));
    document.addEventListener('bastion:inventory', e => { e.preventDefault(); if (!e.detail.done) setState(e.detail.state === 'running' ? 'Wird inventarisiert …' : 'Inventarisierung angefordert …', 'maint'); else load(); });
    const fromHash = () => [...defs.values()].find(d => d.key === location.hash.slice(1))?.kind;
    window.addEventListener('hashchange', () => { const kind = fromHash(); if (kind && kind !== shown && !moved(kind)) show(kind); });
    moved(fromHash());
    shown = fromHash() ?? $('[data-area]').dataset.area;
    load();
    bastionFresh.every(() => load(false, true), { seconds: 30, busy: () => refreshButton.disabled && online });
})();
