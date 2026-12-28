// Inventar (ab 0.56.0). Zwei Arten von Listen: Programme, Dienste und Rollen kommen seitenweise vom Server und klappen
// ihre Geräte auf; Hardware, BitLocker und Netzwerk haben eine Zeile je Gerät und werden hier gefiltert, sortiert und geblättert.
(() => {
    'use strict';
    const root = document.querySelector('[data-infra]');
    if (!root) return;
    const $ = s => document.querySelector(s);
    const section = root.dataset.infra, grouped = root.dataset.grouped === '1';
    const token = $('input[name="__RequestVerificationToken"]').value;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const button = (cls, text, click) => { const b = el('button', cls, text); b.type = 'button'; b.addEventListener('click', click); return b; };
    const count = (n, one, many) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : many}`;
    const place = d => [d.customer || 'Nicht zugeordnet', d.site].filter(Boolean).join(' · ');
    const day = v => v ? new Date(v + 'T00:00:00').toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }) : '–';
    const Pc = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8 20h8M12 16v4" /></svg>';
    const Srv = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="4" y="4" width="16" height="7" rx="1.5" /><rect x="4" y="13" width="16" height="7" rx="1.5" /></svg>';

    // ---- Spalten ----
    const bytes = n => { const g = n / 1073741824; return g >= 1000 ? `${(g / 1024).toFixed(1).replace('.', bastionLang.comma)} TB` : `${g.toFixed(g >= 10 ? 0 : 1).replace('.', bastionLang.comma)} GB`; };
    const KindText = { role: 'Rolle', roleservice: 'Rollendienst', feature: 'Feature' };
    const Group = {
        software: [['title', 'Software'], ['sub', 'Publisher'], ['extra', 'Versionen'], ['devices', 'Geräte']],
        services: [['title', 'Dienst'], ['extra', 'Läuft auf'], ['devices', 'Geräte']],
        roles: [['title', 'Rolle / Feature'], ['kind', 'Art'], ['sub', 'Gehört zu'], ['devices', 'Server']],
    }[section];
    const Names = { software: ['Programm', 'Programme'], services: ['Dienst', 'Dienste'], roles: ['Eintrag', 'Einträge'] }[section] || ['Zeile', 'Zeilen'];
    // Bereiche aus SystemAreas (ab 0.71.0) beschreibt der Server, die Knöpfe an den Zeilen kommen aus area-actions.js.
    const area = JSON.parse($('#inf-area')?.textContent || 'null'), kind = area?.kind || { shares: 'sys.shares', printers: 'sys.printers' }[section], A = kind && window.bastionAreas, acts = A?.find(kind);
    // key, Titel, Filter in der Spalte, Art der Werte, zweite Zeile
    const Defs = {
        hardware: [
            ['customer', 'Kunde', true, 'customer'], ['os', 'Betriebssystem', true], ['osFeature', 'Funktionsupdate', true], ['osBuild', 'Build', true, 'build'], ['ram', 'RAM', false, 'bytes'], ['storage', 'Speicher', false, 'bytes'],
            ['cpu', 'CPU', false, 'cpu', r => r.values.cores ? count(r.values.cores, 'Kern', 'Kerne') + (r.values.threads > r.values.cores ? ` · ${r.values.threads} Threads` : '') : ''],
            ['gpu', 'Grafikkarte', false, 'gpu'], ['maker', 'Hersteller / Modell', true, 'maker'], ['seen', 'Zuletzt gesehen', false, 'seen'],
            ['site', 'Standort', true], ['cores', 'CPU-Kerne', true, 'number'], ['manufacturer', 'Hersteller', true], ['serial', 'Seriennummer', false, 'serial'],
            ['laptop', 'Notebook', true], ['class', 'Geräteklasse', true], ['virtual', 'Virtualisierung', true],
        ],
        bitlocker: [
            ['customer', 'Kunde', true, 'customer'], ['drive', 'Laufwerke', false, 'drives'], ['protection', 'Schutz', true, 'badge', r => r.values.note], ['method', 'Verschlüsselung', true],
            ['key', 'Schlüssel', true, 'badge'], ['seen', 'Stand vom', false, 'date'],
        ],
        passwords: [
            ['customer', 'Kunde', true, 'customer'], ['account', 'Konto', true], ['state', 'Zustand', true, 'badge', r => r.values.note], ['changed', 'Letzter Wechsel', false, 'date'], ['viewed', 'Zuletzt angesehen', false, 'viewed'],
        ],
        network: [
            ['customer', 'Kunde', true, 'customer'], ['ip', 'IP-Adresse', false, 'ip'], ['mac', 'MAC-Adresse', false, 'mono'], ['gateway', 'Gateway', true, 'ip'], ['dns', 'DNS-Server', true],
            ['publicIp', 'Öffentliche IP', true, 'ip'], ['domain', 'Domäne', true],
        ],
        age: [
            ['customer', 'Kunde', true, 'customer'], ['state', 'Einschätzung', true, 'badge'], ['age', 'Alter in Jahren', true, 'number'], ['year', 'Baujahr um', true, 'year'], ['cpu', 'Prozessor', false, 'cpu'], ['model', 'Modell', true],
            ['bios', 'BIOS-Datum', false, 'dayOnly'], ['source', 'Geschätzt aus', true],
        ],
        support: [
            ['customer', 'Kunde', true, 'customer'], ['os', 'Betriebssystem', true, 'text', r => r.values.release === r.values.os ? '' : r.values.release], ['state', 'Updates', true, 'badge', r => r.values.note], ['end', 'Ende', false, 'dayOnly'], ['newer', 'Neue Version', true],
        ],
        certificates: [
            ['customer', 'Kunde', true, 'customer'], ['subject', 'Ausgestellt für', true, 'text', r => r.values.names], ['expires', 'Läuft ab', false, 'date'], ['state', 'Zustand', true, 'badge', r => r.values.note],
            ['issuer', 'Aussteller', true], ['store', 'Speicherort', true], ['key', 'Schlüssel', true],
        ],
        shares: [['customer', 'Kunde', true, 'customer'], ['share', 'Freigabe', true], ['path', 'Ordner', false, 'mono'], ['type', 'Art', true], ['hidden', 'Versteckt', true], ['description', 'Beschreibung', true]],
        printers: [['customer', 'Kunde', true, 'customer'], ['printer', 'Drucker', true], ['driver', 'Treiber', true], ['port', 'Anschluss', true], ['standard', 'Standard', true], ['shared', 'Freigegeben', true], ['status', 'Status', true, 'badge']],
        rustdesk: [
            ['customer', 'Kunde', true, 'customer'], ['site', 'Standort', true], ['id', 'RustDesk-ID', false, 'copy'], ['password', 'Passwort', true, 'secret'],
            ['access', 'Zugriff', true], ['state', 'Stand', true, 'badge'], ['version', 'Version', true],
        ],
    }[section] || (area ? [['customer', 'Kunde', true, 'customer'], ...area.columns.filter(c => c.type !== 'hidden' && !c.detail).map(c => [c.key, c.title, c.type !== 'bytes', c.type === 'num' ? 'number' : c.type === 'bytes' ? 'size' : c.type === 'badge' ? 'tone' : c.type])] : []);
    const Cols = new Map([['name', { key: 'name', label: 'Gerät' }]]);
    for (const [key, label, filter, type, below] of Defs) Cols.set(key, { key, label, filter, type, below, group: 'Standard' });
    const DefaultCols = Defs.slice(0, section === 'hardware' ? 10 : Defs.length).map(d => d[0]);
    const saved = section === 'hardware' ? JSON.parse($('#inf-columns').textContent || 'null') || {} : null;
    let columns = DefaultCols;

    const raw = (r, k) => k === 'name' ? r.name : k === 'customer' ? r.customer : k === 'site' ? r.site
        : k === 'maker' ? [r.values.manufacturer, r.values.model].filter(Boolean).join(' ') : r.values[k];
    const onlyDay = v => new Date(v).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const when = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
    function text(r, k) {
        const v = raw(r, k), type = Cols.get(k)?.type;
        if (type === 'seen' && r.online) return 'Online';
        if (v == null || v === '') return k === 'customer' ? 'Nicht zugeordnet' : type === 'seen' ? 'nie' : '–';
        return type === 'size' ? A.size(v) : type === 'day' ? A.format('day', v) : type === 'dayOnly' ? onlyDay(v) : type === 'bytes' ? bytes(v) : type === 'seen' || type === 'date' || type === 'viewed' ? when(v) : String(v);
    }
    /** Wie text, aber in der Sprache der Weboberfläche. Verglichen, gefiltert und gemerkt wird immer der gespeicherte, deutsche Wert. */
    const Names0 = new Set(['name', 'customer', 'site', 'account', 'share', 'printer', 'subject', 'id']);
    // Ein Konto kann auch „Alle Benutzer“ heißen, das steht so in der Sprachdatei.
    const Accounts = { 'Dieses Gerät': 'Dieses Gerät', 'Ganzes Gerät': 'Ganzes Gerät', 'Alle Benutzer': 'Alle Benutzer' };
    const shown = (k, v) => k === 'account' ? Accounts[v] ?? v : Names0.has(k) || k.startsWith('cf:') || /^(mono|ip|copy|serial)$/.test(Cols.get(k)?.type) ? v : v.split('\n').map(bastionSay).join('\n');
    /** Verbundene Geräte zählen als zuletzt gesehen. */
    const sortValue = (r, k) => Cols.get(k)?.type === 'seen' && r.online ? Infinity : raw(r, k) ?? null;

    // Kurze Namen, damit Zeilen niedrig bleiben. Hinweis, Suche, Filter und Export behalten den vollen Namen.
    const shortCpu = v => v.replace(/\((R|TM|C)\)/gi, '').replace(/\s@.*$/, '').replace(/\bwith Radeon.*$/i, '').replace(/\b(\d+|Dual|Quad|Six|Eight|Twelve|Sixteen)-Core\b/gi, '')
        .replace(/\b(CPU|Processor)\b/gi, '').replace(/^\d+th Gen /i, '').replace(/\s+/g, ' ').trim() || v;
    const shortGpu = v => v.replace(/ von QEMU\/Bochs.*$/, ' (QEMU)').replace(/\((R|TM)\)/gi, '').replace(/^Advanced Micro Devices, Inc\.\s*(\[AMD\/ATI\]\s*)?/i, 'AMD ').replace(/^(Intel|NVIDIA) Corporation\b/i, '$1')
        // lspci: „Rembrandt [Radeon 680M]“, der Name steht in der Klammer.
        .replace(/^(AMD|NVIDIA)\s.*\[([^\]]+)\].*$/i, '$1 $2').replace(/\s+/g, ' ').trim() || v;

    // ---- Zustand ----
    const StateKey = 'bastion.infra.' + section;
    const Default = () => ({ f: {}, sort: '', desc: false, cols: {} });
    // Die normale Reihenfolge: nach dem Namen, Programme nach der Zahl der Geräte.
    const Normal = grouped ? section === 'software' ? { sort: 'devices', desc: true } : { sort: 'title', desc: false } : { sort: 'name', desc: false };
    const order = () => state.sort ? { sort: state.sort, desc: !!state.desc } : Normal;
    let state = Default(), page = 1, rows = [], open = new Set();
    /** Bis 0.70.0 gab es „OS-Release“ mit Funktionsupdate und Build in einem, und der Name des Systems enthielt die Version. */
    function upgrade(s) {
        if (section !== 'hardware' || !s) return s;
        const next = { ...s, cols: { ...s.cols } }, old = next.cols.osRelease;
        if (next.sort === 'osRelease') next.sort = 'osFeature';
        if (Array.isArray(old)) {
            delete next.cols.osRelease;
            const builds = old.map(v => /(?:^|\s)(\d{4,}\.\d+|\d+[A-Z]\d+\w*)$/.exec(v)?.[1]).filter(Boolean);
            if (builds.length) next.cols.osBuild ??= builds;
        }
        if (Array.isArray(next.cols.os)) next.cols.os = [...new Set(next.cols.os.map(v => String(v).startsWith('Windows') ? v.replace(/ (\d\dH\d|\d{4})$/, (m, d) => /^Windows Server \d{4}$/.test(v) ? m : '') : v.replace(/ \d.*$/, '')))];
        return next;
    }
    function take(s) {
        const next = Default();
        if (s && typeof s === 'object') s = upgrade(s);
        if (s && typeof s === 'object') {
            if (s.f && typeof s.f === 'object') next.f = { ...s.f };
            if (typeof s.sort === 'string' && (grouped ? Group.some(g => g[0] === s.sort) : Cols.has(s.sort) || s.sort.startsWith('cf:'))) { next.sort = s.sort; next.desc = !!s.desc; }
            if (s.cols && typeof s.cols === 'object') for (const [k, v] of Object.entries(s.cols)) if (Array.isArray(v) && v.length) { if (!grouped || Group.some(g => g[0] === k)) next.cols[k] = v; }
        }
        state = next;
    }
    try { take(JSON.parse(localStorage.getItem(StateKey))); } catch { }
    const link = bastionFilter.shared(state.cols);
    if (link) take({ cols: link });
    // Aus der Suche über das ganze Inventar: nur nach diesem Wort suchen, ohne die gemerkten Filter.
    const asked = new URLSearchParams(location.search).get('q');
    if (asked) take({ f: { q: asked.slice(0, 200) } });
    let views = null;
    const save = () => { views?.sync(); try { localStorage.setItem(StateKey, JSON.stringify(state)); } catch { } };
    const fields = [...root.querySelectorAll('[data-f]')];
    function fillForm() {
        for (const i of fields) i.value = state.f[i.dataset.f] || '';
    }
    const f = k => state.f[k] || '';
    const query = extra => new URLSearchParams(Object.entries({ customer: f('customer'), tag: f('tag'), ...(grouped ? { platform: f('platform') } : {}), ...extra }).filter(([, v]) => v !== '' && v != null));
    const get = async (handler, params) => {
        // Viele gewählte Werte passen nicht in eine Adresse.
        const long = String(params).length > 2000, headers = { Accept: 'application/json' };
        const r = await fetch(`/infrastructure/${section}?handler=${handler}${long ? '' : '&' + params}`, long ? { method: 'POST', headers: { ...headers, RequestVerificationToken: token }, body: params } : { headers });
        if (!r.ok) throw new Error(String(r.status));
        return r.json();
    };

    // ---- Tabelle ----
    const head = $('[data-inf-head]'), body = $('[data-inf-rows]');
    const colFilter = bastionFilter.columns({
        table: head.closest('table'), cols: () => state.cols, items: () => rows.filter(matches), label: k => grouped ? Group.find(g => g[0] === k)[1] : Cols.get(k).label,
        value: text, name: shown, sort: k => sorting.menu(k), change: () => { page = 1; save(); grouped ? load() : render(); },
        load: grouped ? async k => (await get('Values', groupQuery({ col: k }))).map(([v, n]) => [v === '' ? bastionFilter.Empty : v, n, k === 'kind' ? KindText[v] || v : k === 'extra' ? bastionSay(v) : undefined]) : null,
    });
    const SortKinds = { size: 'num', number: 'num', bytes: 'num', day: 'date', dayOnly: 'date', date: 'date', viewed: 'date', seen: 'date', num: 'num' };
    const kindOf = k => grouped ? { devices: 'num', extra: 'num' }[k] ?? 'text' : k === 'name' ? 'text' : SortKinds[Cols.get(k)?.type] ?? window.bastionSort.keys(rows.slice(0, 500).map(r => raw(r, k)), Cols.get(k)?.label).kind;
    const sorting = window.bastionSort.list({
        get: () => ({ key: state.sort, dir: state.desc ? -1 : 1 }), kind: kindOf,
        set: (key, dir) => { state.sort = key; state.desc = dir < 0; page = 1; save(); grouped ? load() : render(); },
    });
    const saveLayout = next => fetch('/api/me/hardware-columns', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(next) }).then(r => { if (!r.ok) throw new Error(); });
    const chosenCols = () => columns.join() === DefaultCols.join() ? null : columns;
    const widths = saved && bastionWidths({
        table: head.closest('table'), label: k => Cols.get(k).label, layout: saved,
        change: w => saveLayout({ columns: chosenCols(), ...w }).catch(() => window.bastionToast('Die Spaltenbreiten konnten nicht gespeichert werden.', 'error')),
    });
    const scroller = $('[data-inf-scroll]');
    scroller.addEventListener('scroll', () => scroller.classList.toggle('scrolled-x', scroller.scrollLeft > 0), { passive: true });
    const width = () => head.children.length;
    function buildHead() {
        head.textContent = '';
        if (grouped) head.append(el('th', 'inf-caret'));
        if (canDrop()) head.append(el('th', 'sel'));
        for (const [k, label] of grouped ? Group : ['name', ...columns].map(k => [k, Cols.get(k).label])) {
            const th = el('th'); th.dataset.col = k;
            th.append(sorting.button(k, label));
            th.append(colFilter.button(k));
            head.append(th);
        }
        if (section === 'bitlocker' || section === 'passwords' || acts?.row) head.append(el('th', 'inf-act'));
        widths?.head();
    }
    /** Kästchen gibt es, wenn sich etwas entfernen lässt, zumindest bei einem Kunden. */
    const canDrop = () => !!acts?.bulk && rows.some(r => acts.bulk(ctx(r)));
    let bulk = null;
    /** Gerät einer Zeile, wie es area-actions.js braucht. Nach einer Änderung liegt der neue Stand schon beim Server. */
    const ctx = r => ({ id: r.id, name: r.name, platform: r.platform, computer: r.computer || r.name, online: r.online, can: op => (r.ops || []).includes(op), done: () => load(), reload: () => load() });
    const item = r => { const v = r.values; return section === 'shares' ? { ...v, name: v.share, hidden: v.hidden === 'Ja' } : section === 'printers' ? { ...v, name: v.printer, default: v.standard === 'Ja', shared: v.shared === 'Ja', paused: v.paused === 'Ja' } : v; };
    const actionsOf = r => acts?.row?.(item(r), ctx(r)) || [];
    const Icons = { edit: 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', drop: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const iconOf = a => a.key === 'edit' ? Icons.edit : a.danger ? Icons.drop : a.icon || '';
    function openMenu(r, x, y) {
        const all = actionsOf(r);
        window.bastionMenu(x, y, r.name, [all.filter(a => !a.danger), all.filter(a => a.danger)].filter(g => g.length).map(g => g.map(a => window.bastionMenu.item(a.key, iconOf(a), a.label, '', a.danger ? 'danger-text' : '')).join('')), key => all.find(a => a.key === key)?.run());
    }
    /** „Neue Freigabe …“ und Ähnliches: erst das Gerät, dann dasselbe Fenster wie dort. */
    async function setupCreate() {
        const box = $('[data-inf-create]');
        if (!acts?.create || !box) return;
        const offer = acts.create({ can: () => true });
        let devices;
        try { devices = await get('AreaDevices', new URLSearchParams()); } catch { return; }
        box.hidden = !devices.length;
        if (!devices.length) return;
        box.replaceChildren(button('button', offer.label, () => {
            // Lässt sich etwas auf mehreren Geräten anlegen, gibt es Kästchen, sonst öffnet der Klick gleich das Fenster.
            const picked = acts.createMany ? new Set() : null, go = list => { w.d.close(); list.length > 1 ? acts.createMany(list.map(ctx)) : acts.create(ctx(list[0])).run(); };
            const w = window.bastionDialog(offer.label.replace(' …', ''), 'lg-pick'), search = window.bastionDom.input('', { placeholder: 'Gerät suchen', label: 'Gerät suchen' }), list = el('div', 'browse-list');
            w.d.dataset.noDraft = '';
            if (picked) { w.ok.addEventListener('click', () => go(devices.filter(d => picked.has(d.id)))); w.d.classList.add('many'); } else w.ok.remove();
            const count = () => { if (picked) { w.ok.disabled = !picked.size; w.ok.textContent = picked.size > 1 ? `Weiter mit ${picked.size} Geräten` : 'Weiter'; } };
            const draw = () => {
                const q = search.value.toLowerCase().split(/\s+/).filter(Boolean), hits = devices.filter(d => q.every(x => `${d.name} ${d.customer || ''} ${d.site || ''}`.toLowerCase().includes(x)));
                list.replaceChildren(...hits.slice(0, 200).map(d => { const b = el(picked ? 'label' : 'button', 'browse-row area-device', null); if (!picked) b.type = 'button'; const n = el('span', null, d.name); n.append(el('small', 'muted block', place(d))); if (picked) { const box = el('input'); box.type = 'checkbox'; box.checked = picked.has(d.id); box.addEventListener('change', () => { box.checked ? picked.add(d.id) : picked.delete(d.id); count(); }); b.append(box); } b.append(n, el('span', 'status' + (d.online ? ' online' : ''), d.online ? 'Online' : 'Offline')); if (!picked) b.addEventListener('click', () => go([d])); return b; }));
                if (!hits.length) list.append(el('p', 'muted browse-empty', 'Kein Gerät passt zur Suche.'));
            };
            search.addEventListener('input', draw); draw(); count();
            w.content.append(window.bastionDom.field(picked ? 'Auf welchen Geräten?' : 'Auf welchem Gerät?', search), list); search.focus();
        }));
    }
    const marks = () => sorting.mark(head);
    function message(t) { const tr = el('tr'), td = el('td', 'empty-row', t); td.colSpan = width(); tr.append(td); body.replaceChildren(tr); }
    const per = $('[data-inf-per]');
    window.bastionPaging.bindSelect(per, 'infra-' + section, () => { page = 1; grouped ? load() : render(); });
    function footer(total, shown) {
        const size = Number(per.value), pages = Math.max(1, Math.ceil(total / size)), from = (page - 1) * size;
        $('[data-inf-range]').textContent = total ? `${(from + 1).toLocaleString(bastionLang.numbers)}–${(from + shown).toLocaleString(bastionLang.numbers)} von ${total.toLocaleString(bastionLang.numbers)}` : '0 von 0';
        const p = $('[data-inf-pager]'); p.textContent = '';
        const add = (label, to, off, aria) => { const b = button('icon-button', label, () => { page = to; grouped ? load() : render(); }); b.disabled = off; b.setAttribute('aria-label', aria); p.append(b); };
        add('«', 1, page === 1, 'Erste Seite'); add('‹', page - 1, page === 1, 'Vorherige Seite');
        p.append(el('span', 'pager-num', `${page} / ${pages}`));
        add('›', page + 1, page >= pages, 'Nächste Seite'); add('»', pages, page >= pages, 'Letzte Seite');
    }

    // ---- Programme, Dienste, Rollen ----
    const groupQuery = extra => query({ q: f('q'), sub: f('sub'), ...order(), cols: Object.keys(state.cols).length ? JSON.stringify(state.cols) : '', ...extra });
    const idOf = g => (g.key + '\n' + (section === 'software' ? g.sub : '')).toLowerCase();
    let run = 0;
    async function load(silent) {
        const mine = ++run, quiet = silent === true;
        if (!quiet) {
            marks();
            if (!body.children.length) message('Wird geladen …');
            body.classList.add('inf-busy');
        }
        let data;
        try {
            if (!grouped) {
                data = await get('Rows', query({}));
                if (mine !== run || quiet && (bastionFresh.busy() || bastionFresh.same(root, data))) return;
                if (!quiet) bastionFresh.same(root, data);
                rows = data.rows; custom(data.custom);
                if (!bulk && canDrop()) {
                    if (!head.querySelector('th.sel')) buildHead();
                    const b = acts.bulk(ctx(rows.find(r => acts.bulk(ctx(r)))));
                    bulk = window.bastionBulk(head.closest('table'), { one: b.one, many: b.many, take: b.take, final: b.final, text: list => b.text(list.map(item)), remove: b.send && (r => acts.bulk(ctx(r)).send(item(r))), done: load,
                        actions: b.actions?.map(a => ({ label: a.label, run: list => a.run(list.map(r => ({ ctx: ctx(r), row: item(r) })), load) })) });
                }
                render(); missing(data.missing); return;
            }
            data = await get('Groups', groupQuery({ p: page, per: per.value }));
            if (mine !== run || quiet && bastionFresh.busy()) return;
            const same = bastionFresh.same(root, data);
            // Aufgeklappte Einträge bleiben stehen, bis ihre Geräte neu da sind.
            if (quiet) for (const more of body.querySelectorAll('.inf-more:not([hidden])')) { if (same) details(more.group, more.firstChild, true); else kept.set(idOf(more.group), more.firstChild); }
            if (same && quiet) return;
            if (!data.items.length && page > 1) { page = 1; return load(); }
        } catch { if (quiet) return false; if (mine === run) { message('Die Liste konnte nicht geladen werden.'); footer(0, 0); } return; }
        finally { if (mine === run) body.classList.remove('inf-busy'); }
        if (!data.items.length) message(f('q') || f('sub') || f('customer') || f('tag') || f('platform') || Object.keys(state.cols).length ? 'Nichts gefunden für diese Filter.' : 'Noch nichts im Inventar.');
        else body.replaceChildren(...data.items.flatMap(groupRow));
        kept.clear();
        footer(data.total, data.items.length);
        colFilter.draw(data.total, null);
    }
    const kept = new Map();
    // ---- Geräte, die zu einem Bereich nichts gemeldet haben (ab 0.71.0) ----
    function missing(list) {
        const box = $('[data-inf-missing]');
        box.hidden = !list?.length;
        if (box.hidden) return;
        const show = button('button secondary small notice-action', 'Anzeigen', () => {
            const d = el('dialog', 'modal inf-missing'), inner = el('div', 'modal-body'), head = el('div', 'modal-head'), close = button('icon-button', null, () => d.close()), scroll = el('div', 'table-scroll');
            const table = el('table', 'devices'), top = el('tr'), rows = el('tbody'), actions = el('div', 'modal-actions');
            close.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg>'; close.setAttribute('aria-label', 'Schließen');
            head.append(el('h2', null, 'Geräte ohne aktuellen Stand'), close);
            table.dataset.cols = table.dataset.filterKey = 'infra-missing';
            top.append(...['Gerät', 'Kunde', 'Verbindung', 'Grund'].map(t => el('th', null, t)));
            for (const m of list) {
                const tr = el('tr'), name = el('td', 'host'), a = el('a', 'host-link'), link = el('td'), why = el('td', null, m.reason);
                a.href = `/devices/${m.id}`; a.innerHTML = m.server ? Srv : Pc; a.append(m.name); name.append(a); link.append(el('span', 'status' + (m.online ? ' online' : ''), m.online ? 'Online' : 'Offline'));
                tr.append(name, el('td', null, place(m)), link, why); rows.append(tr);
            }
            const thead = el('thead'); thead.append(top); table.append(thead, rows); scroll.append(table);
            actions.append(button('button secondary', 'Schließen', () => d.close()));
            inner.append(head, el('p', 'muted', 'Zu alte Agents aktualisiert Bastion unter Einstellungen → „Agent-Version“. Bei den übrigen holt „Jetzt inventarisieren“ am Gerät den Stand sofort.'), scroll, actions);
            d.append(inner); d.addEventListener('close', () => d.remove());
            document.body.append(d); d.showModal();
        });
        box.replaceChildren(show, `${count(list.length, 'Gerät hat', 'Geräte haben')} zu diesem Bereich noch nichts oder nichts Aktuelles gemeldet.`);
    }
    function groupRow(g) {
        const tr = el('tr', 'inf-group'), id = idOf(g);
        const caret = button('icon-button small', null, () => { });
        caret.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6" /></svg>';
        caret.setAttribute('aria-label', `Geräte mit ${g.title}`);
        const first = el('td', 'inf-caret'); first.append(caret); tr.append(first);
        for (const [k] of Group) {
            const td = el('td');
            if (k === 'title') { td.append(el('span', 'inf-title', g.title)); if (section !== 'software' && g.key !== g.title) td.append(el('span', 'inf-below mono', g.key)); }
            else if (k === 'kind') td.append(el('span', 'badge' + (g.kind === 'role' ? ' brand' : ''), KindText[g.kind] || g.kind));
            else if (k === 'sub') { td.textContent = g.sub || '–'; if (!g.sub) td.className = 'muted'; }
            else td.append(el('span', 'count-badge inf-count' + (k === 'devices' ? ' brand' : ''), g[k].toLocaleString(bastionLang.numbers)));
            tr.append(td);
        }
        const more = el('tr', 'inf-more'), old = kept.get(id), cell = old ?? el('td'); cell.colSpan = width(); more.append(cell); more.group = g;
        const show = on => {
            more.hidden = !on; tr.classList.toggle('open', on); caret.setAttribute('aria-expanded', String(on));
            on ? open.add(id) : open.delete(id);
            if (on && !cell.children.length) details(g, cell); else if (old && on) details(g, cell, true);
        };
        tr.addEventListener('click', e => { if (!e.target.closest('a') && !String(getSelection())) show(more.hidden); });
        show(open.has(id));
        return [tr, more];
    }
    async function details(g, cell, quiet) {
        if (!quiet) cell.replaceChildren(el('p', 'muted fine', 'Wird geladen …'));
        let list;
        try { list = await get('Devices', query({ key: g.key, sub: section === 'software' ? g.sub : '' })); }
        catch { if (!quiet) cell.replaceChildren(el('p', 'muted fine', 'Die Geräte konnten nicht geladen werden.')); return; }
        if (bastionFresh.same(cell, list) && quiet) return;
        const box = el('div', 'inf-detail'), table = el('table', 'devices inf-sub'), tbody = el('tbody');
        table.dataset.cols = 'infra-devices-' + section;
        let version = null;
        if (section === 'software') {
            const versions = new Map();
            for (const d of list) versions.set(d.text, (versions.get(d.text) || 0) + 1);
            const chips = el('div', 'dev-chips');
            const names = [...versions.keys()].sort((a, b) => b.localeCompare(a, bastionLang.numbers, { numeric: true }));
            const chip = (label, n, v) => { const b = button('chip', label + ' ', () => { version = v; chips.querySelectorAll('.chip').forEach(c => c.classList.toggle('active', c === b)); foot.reset(); render(); }); b.append(el('span', 'muted', `(${n})`)); chips.append(b); return b; };
            chip('Alle Versionen', list.length, null).classList.add('active');
            if (names.length > 1) for (const v of names) chip(v || 'ohne Version', versions.get(v), v);
            box.append(chips);
        }
        const StatusText = { running: 'Läuft', stopped: 'Gestoppt', starting: 'Startet', stopping: 'Wird gestoppt', paused: 'Angehalten', failed: 'Fehlgeschlagen' };
        const StartText = { auto: 'Automatisch', delayed: 'Automatisch (verzögert)', manual: 'Manuell', disabled: 'Deaktiviert', boot: 'Boot', system: 'System' };
        const titles = { software: ['Gerät', 'Kunde', 'Standort', 'Version', 'Installiert am'], services: ['Gerät', 'Kunde · Standort', 'Status', 'Starttyp'], roles: ['Server', 'Kunde · Standort'] }[section];
        const thead = el('thead'), hr = el('tr'); hr.append(...titles.map(t => el('th', null, t))); thead.append(hr);
        table.append(thead, tbody); box.append(table); cell.replaceChildren(box);
        const foot = window.bastionPaging.footerAfter(table, 'infra-devices', () => render());
        const cf = window.bastionFilter.attach(table, { items: () => version == null ? list : list.filter(d => d.text === version), row: line, change: () => { foot.reset(); render(); } });
        function render() { tbody.replaceChildren(...foot.slice(cf.apply(version == null ? list : list.filter(d => d.text === version))).map(line)); }
        function line(d) {
            const tr = el('tr'), a = el('a', 'plain', d.name), first = el('td'); a.href = `/devices/${d.id}`; first.append(a); tr.append(first);
            onRow(tr, () => fromServer(d, g.title, { key: g.key, sub: section === 'software' ? g.sub : '', text: section === 'software' ? d.text : '' }));
            if (section === 'software') tr.append(el('td', d.customer ? '' : 'muted', d.customer || 'Nicht zugeordnet'), el('td', d.site ? '' : 'muted', d.site || '–'), el('td', 'mono', d.text || '–'), el('td', d.more ? '' : 'muted', day(d.more)));
            else tr.append(el('td', null, place(d)));
            if (section === 'services') {
                const st = el('td'); st.append(el('span', 'badge ' + ({ running: 'ok', failed: 'bad' }[d.text] || ''), StatusText[d.text] || d.text || '–'));
                tr.append(st, el('td', null, StartText[d.more] || d.more || '–'));
            }
            return tr;
        }
        render();
    }

    // ---- Fenster mit Einzelheiten (ab 0.71.0): Der Klick auf die Zeile zeigt mehr, zum Gerät führt nur der Name ----
    function onRow(tr, show) {
        tr.dataset.rowDetails = '';
        tr.addEventListener('click', e => { if (e.button === 0 && !String(getSelection()) && !e.target.closest('a, button, input, label')) show(); });
    }
    const showDetails = (d, title, blocks, actions) => window.bastionDetails(title, blocks.map(b => ({ ...b, facts: b.facts.map(f => ({ ...f, badge: f.badge ? area ? f.badge : Tone[f.badge] || 'plain' : '' })) })), { device: { ...d, place: place(d) }, actions });
    async function fromServer(d, title, extra) {
        let blocks;
        try { blocks = await get('Detail', new URLSearchParams({ id: d.id, ...extra })); } catch { window.bastionToast('Die Einzelheiten konnten nicht geladen werden.', 'error'); return; }
        showDetails(d, title, blocks);
    }
    /** Zertifikate, Freigaben, Drucker und Konten ohne Kennwort: Alles Bekannte steht schon in der Zeile. */
    async function rowDetails(r) {
        if (area) { showDetails(r, A.format(area.columns[0].type, r.values[area.columns[0].key]) || r.name, await A.blocks(kind, area.columns, r.values, r.id), actionsOf(r)); return; }
        const v = r.values, date = n => n == null ? null : when(n);
        const facts = {
            certificates: [['Ausgestellt für', v.subject], ['Weitere Namen', v.names], ['Aussteller', v.issuer], ['Gültig ab', date(v.from)], ['Läuft ab', date(v.expires)], ['Zustand', v.state && [v.state, v.note].filter(Boolean).join(', '), 0, v.state],
                ['Privater Schlüssel', v.key === 'Vorhanden' ? 'Liegt auf dem Gerät' : v.key], ['Fingerabdruck', v.thumbprint, 1], ['Speicherort', v.store, 1]],
            age: [['Einschätzung', v.state, 0, v.state], ['Alter in Jahren', v.age], ['Baujahr um', v.year], ['Geschätzt aus', v.source], ['Prozessor', v.cpu], ['Modell', v.model], ['BIOS-Datum', v.bios && onlyDay(v.bios)], ['Seriennummer', v.serial, 1]],
            support: [['Betriebssystem', v.os], ['Ausgabe', v.release], ['Updates', v.state && [v.state, v.note].filter(Boolean).join(', '), 0, v.state], ['Ende', v.end && onlyDay(v.end)], ['Neue Version', v.newer], ['Hinweis', v.text]],
            shares: [['Freigabe', v.share], ['Netzwerkpfad', v.type === 'SMB' && (r.computer || r.name) ? `\\\\${r.computer || r.name}\\${v.share}` : null, 1], ['Ordner', v.path, 1], ['Art', v.type], ['Versteckt', v.hidden], ['Beschreibung', v.description]],
            printers: [['Drucker', v.printer], ['Treiber', v.driver], ['Adresse', v.address, 1], ['Anschluss', v.port, 1], ['Standarddrucker', v.standard], ['Freigegeben', v.shareName ? `Ja, als ${v.shareName}` : v.shared], ['Status', v.status, 0, v.status], ['Aufträge', v.jobs], ['Standort', v.location], ['Kommentar', v.comment]],
            passwords: [['Konto', v.account], ['Zustand', v.state, 0, v.state], ['Hinweis', v.note], ['Letzter Wechsel', date(v.changed)], ['Zuletzt angesehen', date(v.viewed) && [date(v.viewed), v.viewedBy].filter(Boolean).join(', ')]],
        }[section].filter(x => x[1] != null && x[1] !== '' && x[1] !== false).map(([name, value, mono, badge]) => ({ name, value: String(value), mono: !!mono, badge }));
        showDetails(r, { certificates: v.subject, shares: v.share, printers: v.printer, support: 'Support-Ende', age: 'Gerätealter' }[section] || 'Admin-Konto', [{ title: '', facts }], actionsOf(r));
    }

    // ---- Hardware, BitLocker, Netzwerk ----
    const TargetLabel = { customer: 'Kunde', site: 'Standort', device: 'Gerät' };
    let known = false;
    function custom(list) {
        if (known) return;
        known = true;
        for (const c of list) Cols.set(c.key, { key: c.key, label: c.name, filter: true, group: 'Eigene Felder · ' + c.category, target: TargetLabel[c.target] || '' });
        columns = (saved?.columns || DefaultCols).filter(k => k !== 'name' && Cols.has(k));
        if (!columns.length) columns = [...DefaultCols];
        if (state.sort && !Cols.has(state.sort)) state.sort = '';
        buildHead();
    }
    const picked = window.bastionPick.has;
    const has = (value, q) => String(value ?? '').toLowerCase().includes(q.trim().toLowerCase());
    function matches(r) {
        const v = r.values;
        if (f('q') && ![r.name, r.computer, ...(section === 'hardware' ? [v.serial] : section === 'network' ? [v.ip, v.mac, v.publicIp] : kind || section === 'certificates' || section === 'support' || section === 'age' ? Object.values(v).filter(x => typeof x === 'string').flatMap(x => [x, bastionSay(x)]) : section === 'rustdesk' ? [v.id, String(v.id ?? '').replace(/\s/g, '')] : [])].some(x => has(x, f('q')))) return false;
        if (f('ram')) {
            // Ein Teil des Speichers ist oft reserviert, 16 GB melden sich dann als 15,8 oder 15,3.
            const fits = ['0-8', '8-16', '16-32', '32-64', '64-'].filter(x => { const [from, to] = x.split('-').map(n => n ? Number(n) * 0.9 * 1073741824 : Infinity); return v.ram >= from && v.ram < to; });
            if (!picked(f('ram'), fits)) return false;
        }
        if (f('gpu') && !has(v.gpu, f('gpu'))) return false;
        for (const k of ['manufacturer', 'machine', 'protection', 'key', 'access', 'password', 'state']) if (!picked(f(k), v[k] ?? '')) return false;
        if (!picked(f('class'), [v.class, r.laptop && 'Laptop'])) return false;
        return true;
    }
    function filtered() {
        const { sort, desc } = order(), type = SortKinds[Cols.get(sort)?.type];
        const list = rows.filter(r => matches(r) && colFilter.pass(r)).sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers, { numeric: true, sensitivity: 'base' }) || String(a.values.drive ?? '').localeCompare(b.values.drive ?? ''));
        // Fehlende Angaben stehen immer unten.
        return window.bastionSort.order(list, r => sortValue(r, sort), desc ? -1 : 1, { label: Cols.get(sort)?.label, kind: sort === 'name' ? 'text' : type });
    }
    function render() {
        if (!known) return;
        const maker = fields.find(i => i.dataset.f === 'manufacturer');
        if (maker) {
            const names = [...new Set(rows.map(r => r.values.manufacturer).filter(Boolean))].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { sensitivity: 'base' }));
            maker.replaceChildren(new Option('Alle Hersteller', ''), ...names.map(n => new Option(n, n)));
            maker.value = f('manufacturer');
        }
        marks();
        passwordStats();
        // Spalten, die gerade nicht zu sehen sind, filtern auch nicht.
        for (const k of Object.keys(state.cols)) if (k !== 'name' && !columns.includes(k)) delete state.cols[k];
        const list = filtered(), size = Number(per.value);
        colFilter.draw(list.length, rows.filter(matches).length);
        page = Math.min(page, Math.max(1, Math.ceil(list.length / size)));
        const part = list.slice((page - 1) * size, page * size);
        if (!part.length) message(rows.length ? 'Keine Geräte für diese Filter.' : section === 'bitlocker' ? 'Keine Windows-Geräte.' : section === 'rustdesk' ? 'Auf keinem Gerät ist RustDesk installiert.' : section === 'passwords' ? 'Bastion verwaltet noch kein Admin-Konto. Einschalten kannst du das unter Einstellungen → Admin-Kennwörter.' : 'Keine Geräte.');
        else body.replaceChildren(...part.map(row));
        widths?.apply();
        footer(list.length, part.length);
    }
    const Tone = { 'Austauschen': 'bad', 'Bald austauschen': 'warn', 'In Ordnung': 'ok', 'Abgelaufen': 'bad', 'Endet bald': 'warn', 'Unterstützt': 'ok', 'Läuft bald ab': 'warn', 'Gültig': 'ok', 'Druckt': 'ok', 'Offline': 'bad', 'Angehalten': 'bad', 'Geschützt': 'ok', 'Nicht geschützt': 'warn', 'Teilweise geschützt': 'info', 'Wird verschlüsselt': 'info', 'Wird entschlüsselt': 'warn', 'Hinterlegt': 'ok', 'Fehlt': 'bad', 'Bereit': 'ok', 'Fehler': 'bad', 'Nicht entschieden': 'warn', 'Wartet': 'info', 'Wird installiert': 'info', 'Wird deinstalliert': 'warn',
        'Aktuell': 'ok', 'Wechsel offen': 'warn', 'Wechsel vorgemerkt': 'info', 'Wartet auf Abmeldung': 'info', 'Fehlgeschlagen': 'bad', 'Agent zu alt': 'warn', 'Noch kein Kennwort': 'info', 'Domänencontroller': 'outline', 'Windows LAPS': 'outline', 'Nicht mehr verwaltet': 'outline' };

    // ---- Admin-Kennwörter (ab 0.70.0) ----
    function passwordStats() {
        const box = $('[data-kw-stats]');
        if (!box) return;
        const n = (...states) => rows.filter(r => states.includes(r.values.state)).length;
        box.replaceChildren(...[['Aktuell', n('Aktuell', 'Wechsel vorgemerkt', 'Wartet auf Abmeldung'), 'ok'], ['Wechsel offen', n('Wechsel offen'), 'warn'], ['Fehlgeschlagen', n('Fehlgeschlagen', 'Agent zu alt'), 'bad'], ['Ausgenommen', n('Domänencontroller', 'Windows LAPS'), 'off']].map(([label, value, tone]) => {
            const s = el('div', 'stat' + (value ? ' ' + tone : '')); s.append(el('div', 'stat-label', label), el('div', 'stat-value', String(value))); return s;
        }));
    }
    function passwordActions(r) {
        const kw = window.bastionAdminPassword, act = el('td', 'inf-act'), tip = (b, d, t) => { b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; b.setAttribute('aria-label', b.dataset.tip = t); act.append(b); };
        if (r.manage && r.values.managed) { const b = button('icon-button small', null, () => kw.rotate({ id: r.id, name: r.name, account: r.values.account, online: r.online }, b, load)); tip(b, kw.icons.turn, 'Jetzt wechseln'); }
        if (r.values.has) tip(button('icon-button small', null, () => kw.open(r.id, load)), kw.icons.eye, 'Kennwort ansehen');
        return act;
    }

    // ---- RustDesk-Passwörter ----
    // Kommen erst beim Klick, einzeln und protokolliert. Sie stehen nur in der Zelle, nie in rows, also auch nicht in Filter oder Export.
    const Eye = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12z" /><circle cx="12" cy="12" r="3" /></svg>';
    const Copy = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 9h11v11H9zM5 15H4V4h11v1" /></svg>';
    async function secret(id, copy) {
        const r = await fetch(`/infrastructure/${section}?handler=RustDeskPassword`, { method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams({ id, copy }) });
        const d = r.ok ? await r.json() : { message: 'Das Passwort ließ sich nicht laden.' };
        if (!d.ok) throw new Error(d.message);
        return d.password;
    }
    async function toClipboard(text, done) {
        if (!navigator.clipboard) { window.bastionToast('Kopieren geht nur über HTTPS.', 'error'); return; }
        try { await navigator.clipboard.writeText(text); window.bastionToast(done, 'ok'); } catch { window.bastionToast('Kopieren hat nicht geklappt.', 'error'); }
    }
    function copyCell(v, td, what = 'RustDesk-ID') {
        const box = el('div', 'inf-copy'), copy = button('icon-button small', null, () => toClipboard(v, what + ' kopiert.'));
        copy.innerHTML = Copy; copy.setAttribute('aria-label', copy.dataset.tip = what + ' kopieren');
        box.append(el('span', 'mono cut', v), copy); td.append(box);
    }
    function secretCell(r, td) {
        const dots = '••••••••••', box = el('div', 'inf-secret'), shown = el('span', 'mono', dots);
        let timer = 0, value = null;
        const hide = () => { clearTimeout(timer); value = null; shown.textContent = dots; eye.setAttribute('aria-label', eye.dataset.tip = 'Passwort anzeigen'); };
        const fail = e => window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error');
        const eye = button('icon-button small', null, async () => {
            if (value !== null) { hide(); return; }
            eye.disabled = true;
            try { value = await secret(r.id, false); shown.textContent = value; eye.setAttribute('aria-label', eye.dataset.tip = 'Passwort verbergen'); timer = setTimeout(hide, 60000); }
            catch (e) { fail(e); }
            eye.disabled = false;
        });
        const copy = button('icon-button small', null, async () => {
            if (!navigator.clipboard) { window.bastionToast('Kopieren geht nur über HTTPS.', 'error'); return; }
            let text = value;
            try { text ??= await secret(r.id, true); } catch (e) { fail(e); return; }
            await toClipboard(text, 'Passwort kopiert.');
        });
        eye.innerHTML = Eye; copy.innerHTML = Copy;
        eye.setAttribute('aria-label', eye.dataset.tip = 'Passwort anzeigen'); copy.setAttribute('aria-label', copy.dataset.tip = 'Passwort kopieren');
        box.append(shown, eye, copy); td.className = ''; td.append(box);
    }
    // Sicherungen stehen am Gerät unter „Serverrollen“.
    const Backups = { backup: 'backup', backupruns: 'backup&view=runs', veeam: 'backup' };
    function row(r) {
        const tr = el('tr'), name = el('td', 'host'), a = el('a', 'host-link');
        const at = area ? section : { certificates: 'certs', shares: 'shares', printers: 'printers' }[section];
        a.href = Backups[at] ? `/devices/${r.id}?tab=${Backups[at]}` : at ? `/devices/${r.id}?tab=system#${at}` : section === 'passwords' ? `/devices/${r.id}?tab=users` : ['bitlocker', 'network', 'rustdesk'].includes(section) ? `/devices/${r.id}` : `/devices/${r.id}?tab=hardware`;
        a.innerHTML = r.server ? Srv : Pc; a.append(r.name); if (r.computer) a.dataset.tip = `Computername: ${r.computer}`; name.append(a);
        if (r.laptop) name.append(' ', el('span', 'badge outline inf-laptop', 'Notebook'));
        if (bulk) { const b = acts.bulk(ctx(r)), x = item(r); tr.append(b && !b.locked(x) ? bulk.cell(`${r.id}|${b.name(x)}|${x.path || x.port || x.id || ''}`, `${r.name}: ${b.name(x)}`, r) : bulk.cell()); }
        tr.append(name);
        for (const k of columns) {
            const c = Cols.get(k), v = text(r, k), say = shown(k, v), td = el('td', v === '–' ? 'muted' : c.type === 'mono' || c.type === 'ip' || k === 'serial' ? 'mono' : k === 'account' ? 'nowrap' : k === 'note' ? 'inf-note' : '');
            if (c.type === 'drives' && r.values.drives) {
                const box = el('div', 'inf-drives');
                for (const d of r.values.drives) { const b = el('span', 'badge ' + (Tone[d.protection] || ''), d.drive); b.title = [d.label, bastionSay(d.protection)].filter(Boolean).join(' · '); box.append(b); }
                td.append(box);
            }
            else if (c.type === 'copy' && v !== '–') copyCell(v, td);
            else if (c.type === 'serial' && v !== '–') { td.className = ''; td.dataset.full = v; copyCell(v, td, 'Seriennummer'); }
            else if (c.type === 'cpu' && v !== '–') { const s = el('span', 'cut', shortCpu(v)), b = c.below?.(r); if (s.textContent !== v) s.dataset.tip = v; td.dataset.full = v; td.append(s); if (b) td.append(el('span', 'inf-below', b)); }
            else if (c.type === 'gpu' && v !== '–') { td.dataset.full = (r.values.gpus || [v]).join('\n'); for (const g of r.values.gpus || [v]) { const s = el('span', 'cut', shortGpu(g)); if (s.textContent !== g) s.dataset.tip = g; td.append(s); } }
            else if (c.type === 'secret') { if (v === 'Hinterlegt' || v === 'Eingetragen') secretCell(r, td); else { td.className = 'muted'; td.textContent = say; } }
            else if (c.type === 'tone' && v !== '–') td.append(el('span', 'badge nowrap ' + (r.values.tone || ''), say));
            else if (c.type === 'lines' && v !== '–') { const all = say.split('\n'); td.className = 'lines'; td.dataset.filter = say; td.append(...all.slice(0, 3).map(l => el('span', 'line-row', l))); if (all.length > 3) td.append(el('span', 'inf-below', `und ${all.length - 3} weitere`)); }
            else if (c.type === 'badge') { td.append(el('span', 'badge nowrap ' + (Tone[v] || ''), say)); const b = c.below?.(r); if (b) td.append(el('span', 'inf-below', bastionSay(b))); }
            else if (c.type === 'viewed' && v !== '–') { td.textContent = v; if (r.values.viewedBy) td.append(el('span', 'inf-below', r.values.viewedBy)); }
            else if (c.type === 'customer') { if (r.customerId) td.append(Object.assign(el('a', 'plain', v), { href: `/customers/${r.customerId}` })); else td.append(el('span', 'unassigned', 'nicht zugeordnet')); if (r.site && !columns.includes('site')) td.append(el('span', 'inf-below', r.site)); }
            else if (c.type === 'maker') { td.textContent = r.values.manufacturer || v; if (r.values.manufacturer && r.values.model) td.append(el('span', 'inf-below', r.values.model)); }
            else if (c.type === 'seen' && r.online) td.append(el('span', 'status online', 'Online'));
            else { td.textContent = say; const b = v !== '–' && c.below?.(r); if (b) td.append(el('span', 'inf-below', bastionSay(b))); }
            tr.append(td);
        }
        if (section === 'passwords') tr.append(passwordActions(r));
        if (section === 'bitlocker') {
            // Dieselben Aktionen wie am Gerät, ohne die Liste zu verlassen (ab 0.58.0).
            const show = () => window.bastionBitLocker.open({ id: r.id, name: r.name, keys: true, manage: r.manage, online: r.online }, () => setTimeout(load, 1500));
            const act = el('td', 'inf-act'); const keys = button('button small secondary', 'Anzeigen', show); keys.dataset.menu = 'BitLocker-Schlüssel anzeigen'; act.append(keys); tr.append(act);
            onRow(tr, show);
        }
        else if (section === 'rustdesk') onRow(tr, () => window.bastionRustDeskSecret(r.id));
        else if (section === 'passwords' && r.values.has) onRow(tr, () => window.bastionAdminPassword.open(r.id, load));
        else if (section === 'hardware' || section === 'network') onRow(tr, () => fromServer(r, r.name, {}));
        else onRow(tr, () => rowDetails(r));
        if (acts?.row) {
            const act = el('td', 'inf-act');
            if (actionsOf(r).length) {
                const more = window.bastionDom.iconButton('M5 12h.01M12 12h.01M19 12h.01', 'Aktionen', b => { const q = b.getBoundingClientRect(); openMenu(r, q.left, q.bottom + 4); }, 'small');
                more.dataset.menu = 'off';
                act.append(more);
                window.bastionRowMenu(tr, () => actionsOf(r).map(a => ({ label: a.label, icon: iconOf(a), danger: a.danger, run: a.run })), r.name);
            }
            tr.append(act);
        }
        return tr;
    }
    // ---- Filter und Vorlagen ----
    // Kunde und Tag schränkt immer der Server ein, alles andere bei Hardware, BitLocker und Netzwerk der Browser.
    const changed = k => { page = 1; save(); grouped || k === 'customer' || k === 'tag' ? load() : render(); };
    for (const i of fields) {
        const set = () => { if (i.value.trim()) state.f[i.dataset.f] = i.value.trim(); else delete state.f[i.dataset.f]; changed(i.dataset.f); };
        let timer = 0;
        if (i.tagName === 'SELECT') i.addEventListener('change', set);
        else i.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(set, grouped ? 300 : 120); });
    }
    const apply = s => { take(s); fillForm(); open.clear(); page = 1; save(); load(); };
    $('[data-inf-reset]').addEventListener('click', () => apply(null));
    $('[data-inf-refresh]').addEventListener('click', () => load());
    const menu = $('[data-inf-views]');
    views = window.bastionViews({ menu, listEl: menu.querySelector('[data-inf-views-list]'), list: JSON.parse($('#inf-views').textContent || '[]'), url: '/api/me/infrastructure-views/' + section, token, kept: true, scope: () => section, state: () => state, full: s => Object.assign(Default(), upgrade(s)), apply });

    // ---- Export ----
    $('[data-inf-export]').addEventListener('click', async () => {
        $('[data-inf-more]').open = false;
        let lines;
        if (grouped) {
            const items = [];
            try {
                for (let p = 1; ; p++) { const d = await get('Groups', groupQuery({ p, per: 10000 })); items.push(...d.items); if (!d.items.length || items.length >= d.total) break; }
            } catch { window.bastionToast('Der Export hat nicht geklappt.', 'error'); return; }
            const keys = section === 'services' ? [Group[0], ['key', 'Dienstname'], ...Group.slice(1)] : Group;
            lines = [keys.map(k => k[1]), ...items.map(g => keys.map(([k]) => k === 'kind' ? KindText[g.kind] || g.kind : g[k]))];
        } else {
            const cols = ['name', ...columns];
            lines = [cols.map(k => Cols.get(k).label), ...filtered().map(r => cols.map(k => { const v = text(r, k); return v === '–' ? '' : shown(k, v); }))];
        }
        // Zellen, die eine Tabellenkalkulation als Formel lesen würde, bekommen einen Apostroph davor.
        const cell = v => { let t = String(v ?? '').replace(/\r?\n/g, ' '); if (typeof v === 'string' && /^[=+\-@\t]/.test(t)) t = "'" + t; return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
        const a = el('a');
        a.href = URL.createObjectURL(new Blob(['\ufeff' + lines.map(l => l.map(cell).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
        a.download = `${{ services: 'dienste', network: 'netzwerk', roles: 'rollen' }[section] || section}-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 2000);
        window.bastionToast(`${count(lines.length - 1, ...Names)} exportiert.`, 'ok');
    });

    // ---- Spalten anpassen (Hardware) ----
    if (section === 'hardware') {
        const openColumns = () => {
            $('[data-inf-more]').open = false;
            bastionColumns.dialog({
                cols: [...Cols.values()].filter(c => c.key !== 'name'), fixed: ['Gerät'], draft: columns, defaults: DefaultCols, widths,
                intro: 'Wähle, welche Spalten die Tabelle zeigt und in welcher Reihenfolge, auch eigene Felder. Die Auswahl gilt für dich auf jedem Rechner. Der CSV-Export übernimmt genau diese Spalten.',
                async apply(draft, sizes) {
                    const before = columns, was = widths.state;
                    columns = draft.length ? draft : [...DefaultCols];
                    buildHead(); widths.use(sizes);
                    try { await saveLayout({ columns: chosenCols(), ...widths.state }); }
                    catch (e) { columns = before; buildHead(); widths.restore(was); render(); throw e; }
                    if (!['name', ...columns].includes(state.sort)) state.sort = '';
                    // Ein Filter auf einer ausgeblendeten Spalte wäre nicht mehr zu sehen.
                    for (const k of Object.keys(state.cols)) if (!columns.includes(k)) delete state.cols[k];
                    save(); render();
                },
            });
        };
        $('[data-inf-columns]').addEventListener('click', openColumns);
        bastionColumns.button(head.closest('table'), openColumns);
    }

    fillForm();
    setupCreate();
    buildHead();
    load();
    bastionFresh.every(() => load(true), { seconds: 30 });
})();
