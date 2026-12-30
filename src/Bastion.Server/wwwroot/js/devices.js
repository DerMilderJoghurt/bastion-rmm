// Geräteübersicht (ab 0.26.0): Schnellfilter, Spaltenfilter, Suche, Sortierung, Seiten, Auswahl und Massenaktionen.
// Filter und Sortierung bleiben im Browser gespeichert, „Vorlagen“ speichern benannte Filter im Benutzerprofil (ab 0.41.0).
(() => {
    const root = document.querySelector('[data-devices]');
    if (!root) return;
    const $ = s => document.querySelector(s);
    const can = JSON.parse(root.dataset.can || '{}');
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const StateKey = 'bastion.devices.state', ViewsKey = 'bastion.devices.views';
    let rows = JSON.parse($('#devices-data').textContent || '[]');
    const selected = new Set();
    const Default = () => ({ quick: [], q: '', place: '', tag: '', sort: '', dir: 1, page: 1, cols: {} });
    let state = Object.assign(Default(), load(StateKey) || {});
    const link = bastionFilter.shared(state.cols);
    if (link) state = Object.assign(Default(), { cols: link });
    let tile = null; // Geräte hinter einer Kachel im Cockpit, siehe unten

    function load(key) { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } }
    // Mit einer Kachel aus dem Cockpit bleiben die eigenen Filter unberührt.
    function save() { if (tile) return; try { localStorage.setItem(StateKey, JSON.stringify({ ...state, page: 1 })); } catch { } }

    const S = window.bastionSessions;
    // Hinter der Zahl der Geräte kann die Seite einen Zusatz mitgeben.
    const summaryNote = $('[data-dev-summary]').textContent.trim().split(' · ').slice(1).join(' · ');
    const Yes = 'Ja';
    const statusOf = r => r.removing ? r.removal?.label ?? 'Wird entfernt' : r.maintenance ? 'Wartung' : r.state?.levelLabel ? `Offline (${r.state.levelLabel})` : r.state?.label ?? (r.online ? 'Online' : 'Offline');
    const text = {
        name: r => r.name, customer: r => r.customer || 'Nicht zugeordnet', site: r => r.site || '–', user: r => S.names(r.session), session: r => S.text(r.session),
        class: r => r.class || '–', status: statusOf, os: r => r.os || '–', ip: r => r.ip || r.publicIp || '–', agent: r => r.agent || '–', updates: r => r.updates == null ? '–' : String(r.updates),
        seen: r => r.seen ? new Date(r.seen).toLocaleString(bastionLang.dates) : 'nie',
    };
    // Checks je Zustand (ab 0.79.0). Bestätigte und zurückgestellte Alarme sind weder Alarm noch OK, sie stehen mit allem Übrigen in der grauen Zahl.
    const CheckStates = { bad: 'Kritisch', warn: 'Warnung', ok: 'OK', handled: 'Bestätigt oder zurückgestellt', silent: 'Ohne Alarm', never: 'Nicht gelaufen' }, Rest = ['handled', 'silent', 'never'];
    const checkCount = (r, k) => r.checks?.count[k] ?? 0, checkKeys = r => Object.keys(CheckStates).filter(k => checkCount(r, k));
    text.checks = r => checkKeys(r).map(k => `${checkCount(r, k)} ${bastionSay(CheckStates[k])}`).join(', ') || '–';
    const sortKey = {
        status: r => (r.online ? 0 : 1) + (r.removing ? 3 : 0),
        seen: r => r.seen ? Date.parse(r.seen) : null,
        customer: r => r.customer || null,
        updates: r => r.updates ?? null,
        // Am schlechtesten zuerst, Geräte ohne Checks am Ende.
        checks: r => r.checks ? -(checkCount(r, 'bad') * 1e8 + checkCount(r, 'warn') * 1e4 + checkCount(r, 'ok')) : null,
        user: r => r.session?.users[0]?.user ?? r.session?.last ?? null,
        session: r => r.session?.kind ? S.Order.indexOf(r.session.kind) : null,
    };
    const SortKinds = {
        name: 'text', customer: 'text', user: 'text', seen: 'date', agent: 'ver', updates: 'num',
        status: ['Online zuerst', 'Offline zuerst'], checks: ['Schlechteste zuerst', 'Beste zuerst'], session: ['Aktive zuerst', 'Aktive zuletzt'],
    };
    // Spalten (ab 0.43.0): Auswahl und Reihenfolge im Benutzerprofil, eigene Felder kommen dazu.
    const colData = JSON.parse($('#devices-columns')?.textContent || '{}');
    const Base = [
        ['customer', 'Kunde', true], ['site', 'Standort', true], ['user', 'Benutzer', true], ['session', 'Sitzung', true], ['class', 'Klasse', true],
        ['status', 'Status', true], ...(can.checks ? [['checks', 'Checks', true]] : []), ['os', 'Betriebssystem', true], ['ip', 'IP-Adresse', false], ['agent', 'Agent', true], ['updates', 'Updates', true], ['seen', 'Letzter Heartbeat', false],
    ];
    const Extra = [
        ['dns', 'DNS-Hostname', false], ['custNo', 'Kundennummer', true], ['contact', 'Ansprechpartner', true], ['manufacturer', 'Hersteller', true],
        ['kind', 'Kategorie', true], ['model', 'Modell', true], ['serial', 'Seriennummer', false], ['osVersion', 'OS-Version', true], ['osSupport', 'Ende der Unterstützung', true], ['cpu', 'CPU', true], ['ram', 'RAM', true, 'bytes'],
        ['mac', 'MAC-Adresse', false], ['domain', 'Domäne', true], ['provider', 'Internetanbieter', true], ['created', 'Angelegt am', false, 'date'], ['boot', 'Systemstartzeit', false, 'date'],
        ['uptime', 'Betriebszeit', false, 'uptime'], ['reboot', 'Neustart benötigt', true], ['schedRestart', 'Geplanter Neustart', false, 'date'],
        ['health', 'Agent-Zustand', true], ['tags', 'Tags', true], ['notes', 'Notizen', false],
    ];
    const Cols = new Map();
    for (const [key, label, filter] of Base) Cols.set(key, { key, label, filter, group: 'Standard', base: true });
    for (const [key, label, filter, type] of Extra) Cols.set(key, { key, label, filter, type, group: 'Standard' });
    for (const c of colData.custom || []) Cols.set(c.key, { key: c.key, label: c.name, filter: true, group: 'Eigene Felder · ' + c.category, target: c.target });
    const DefaultCols = Base.map(b => b[0]);
    const layout = colData.layout || {};
    let columns = (layout.columns || DefaultCols).filter(k => Cols.has(k));
    if (!columns.length) columns = [...DefaultCols];
    const fmtBytes = n => { const g = n / 1073741824; return g >= 1 ? `${g.toFixed(g >= 10 ? 0 : 1).replace('.', bastionLang.comma)} GB` : `${Math.round(n / 1048576)} MB`; };
    const fmtDate = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
    const uptimeOf = r => r.x?.boot && r.online ? Date.now() - Date.parse(r.x.boot) : null;
    const fmtUptime = ms => { const m = Math.floor(ms / 60000), d = Math.floor(m / 1440), h = Math.floor(m % 1440 / 60); return d ? `${d} T ${h} Std` : h ? `${h} Std ${m % 60} Min` : `${m % 60} Min`; };
    for (const c of Cols.values()) {
        if (c.base) continue;
        text[c.key] = c.type === 'date' ? (r => r.x?.[c.key] ? fmtDate(r.x[c.key]) : '–')
            : c.type === 'bytes' ? (r => r.x?.[c.key] ? fmtBytes(+r.x[c.key]) : '–')
            : c.type === 'uptime' ? (r => { const u = uptimeOf(r); return u == null ? '–' : fmtUptime(u); })
            : (r => r.x?.[c.key] ?? '–');
        if (c.type === 'date') sortKey[c.key] = r => r.x?.[c.key] ? Date.parse(r.x[c.key]) : null;
        if (c.type === 'bytes') sortKey[c.key] = r => r.x?.[c.key] ? +r.x[c.key] : null;
        if (c.type === 'uptime') sortKey[c.key] = r => uptimeOf(r) ?? null;
        if (['date', 'bytes', 'uptime'].includes(c.type)) SortKinds[c.key] = { date: 'date', bytes: 'num', uptime: 'dur' }[c.type];
    }
    const problem = r => r.outdated || r.problems > 0 || r.removing;
    const Quick = {
        workstation: r => r.class === 'Workstation', server: r => r.class === 'Server', network: r => r.class === 'Netzwerkgerät', netagent: r => r.class === 'Netzwerkgerät mit Agent', online: r => r.online,
        fault: r => !!r.state?.fault, warning: r => !!r.state?.warning, problems: problem, maintenance: r => r.maintenance, updates: r => r.updates > 0, offline: r => !r.online && r.state?.key !== 'unknown',
        checkbad: r => checkCount(r, 'bad') > 0, checkwarn: r => checkCount(r, 'warn') > 0, checkok: r => checkCount(r, 'ok') > 0,
    };
    // Ein eigenes Feld, das es nicht mehr gibt, darf nicht unsichtbar weiterfiltern.
    for (const k of Object.keys(state.cols)) if (!text[k]) delete state.cols[k];
    const Either = [['workstation', 'server', 'network', 'netagent'], ['checkbad', 'checkwarn', 'checkok']], InEither = new Set(Either.flat());
    // Sprung von anderen Seiten: /?quick=server,offline setzt nur diese Schnellfilter, /?customer=… und /?site=… nur diesen Ort, /?tag=… nur dieses Tag.
    const asked = new URLSearchParams(location.search);
    if (['quick', 'customer', 'site', 'tag'].some(k => asked.has(k))) {
        const site = asked.get('site'), customer = asked.get('customer');
        state = Object.assign(Default(), { quick: (asked.get('quick') || '').split(',').filter(q => Object.hasOwn(Quick, q.replace(/^!/, ''))), place: site === 'none' ? 'none' : site ? 's:' + site : customer ? 'c:' + customer : '', tag: asked.get('tag') || '' });
        save();
        for (const k of ['quick', 'customer', 'site', 'tag']) asked.delete(k);
        history.replaceState(null, '', location.pathname + (asked.size ? '?' + asked : ''));
    }

    // Kachel im Cockpit: /?tile=<Kachel> zeigt genau die Geräte dahinter. Gilt nur für diesen Aufruf, nicht für die gespeicherten Filter.
    const tileKey = new URLSearchParams(location.search).get('tile');
    if (tileKey) tile = { title: '', ids: new Set() };
    if (tile) state = Default();
    const dropTile = () => { tile = null; history.replaceState(null, '', location.pathname); };

    const colFilter = bastionFilter.columns({
        table: $('[data-dev-head]').closest('table'), cols: () => state.cols, items: () => rows.filter(matches), label: k => k === 'name' ? 'Name' : Cols.get(k).label,
        value: (r, k) => k === 'tags' ? r.tags.length ? r.tags : '' : k === 'checks' ? r.checks ? checkKeys(r).map(s => CheckStates[s]) : 'Keine Checks' : k === 'updates' && r.updates == null ? 'Unbekannt'
            : k === 'user' ? r.session?.users.length ? r.session.users.map(u => u.user) : r.session?.last || '–' : k === 'session' ? S.Labels[r.session?.kind] ?? '–' : text[k]?.(r),
        range: k => k === 'updates', name: (k, v) => k === 'updates' && v === '0' ? 'Keine' : undefined, sort: k => sorting.menu(k), change: () => { state.page = 1; save(); render(); },
    });
    const labelOf = k => k === 'name' ? 'Name' : Cols.get(k)?.label, sortValue = k => sortKey[k] ?? text[k];
    const sorting = window.bastionSort.list({
        get: () => ({ key: state.sort, dir: state.dir }), set: (key, dir) => { state.sort = key; state.dir = dir; save(); render(); },
        kind: k => SortKinds[k] ?? window.bastionSort.keys(rows.slice(0, 500).map(sortValue(k)), labelOf(k)).kind,
    });
    /** Alles außer den Filtern in den Spaltenköpfen. */
    function matches(r) {
        if (tile && !tile.ids.has(r.id)) return false;
        // Mehrere Klassen gelten zusammen als „eine davon“, ebenso mehrere Zustände der Checks. Alle anderen Filter müssen zutreffen, ausgeschlossene dürfen es nicht.
        for (const group of Either) {
            const picked = group.filter(q => state.quick.includes(q));
            if (picked.length && !picked.some(q => Quick[q](r))) return false;
        }
        for (const q of state.quick) {
            const not = q.startsWith('!'), k = not ? q.slice(1) : q;
            if (Object.hasOwn(Quick, k) && (not ? Quick[k](r) : !InEither.has(k) && !Quick[k](r))) return false;
        }
        if (!bastionPick.has(state.place, r.siteId ? ['s:' + r.siteId, 'c:' + r.customerId] : r.customerId ? 'c:' + r.customerId : 'none')) return false;
        if (!bastionPick.has(state.tag, r.tags)) return false;
        if (state.q) {
            const q = state.q.toLowerCase();
            const hay = [r.name, r.computer, ...r.tags, r.publicIp, r.net?.kind, ...(r.session?.users.map(u => u.user) ?? []), ...columns.map(k => k === 'updates' || k === 'checks' ? '' : text[k]?.(r))].filter(Boolean).join(' ').toLowerCase();
            if (!q.split(/\s+/).every(part => hay.includes(part))) return false;
        }
        return true;
    }
    function filtered() {
        // Normal stehen oben, wer gerade verbunden ist. Gleiches steht nach dem Namen, Unbekanntes immer am Ende.
        const k = state.sort && text[state.sort] ? state.sort : 'status', kind = SortKinds[k];
        const list = rows.filter(r => matches(r) && colFilter.pass(r)).sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers, { numeric: true, sensitivity: 'base' }));
        return window.bastionSort.order(list, sortValue(k), state.sort ? state.dir : 1, { label: labelOf(k), kind: Array.isArray(kind) ? 'rank' : kind });
    }

    function el(tag, cls, txt) { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; }
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

    const perPage = () => window.bastionPaging.size('devices');
    let views = null;
    function render() {
        views?.sync();
        $('[data-dbip]').hidden = !columns.includes('provider');
        const list = filtered();
        // Schnellfilter-Zähler: Anzahl unter den übrigen Filtern.
        document.querySelectorAll('[data-quick]').forEach(b => {
            const q = b.dataset.quick;
            const set = state.quick.includes(q) || state.quick.includes('!' + q);
            if (q === 'offline') b.hidden = !set;
            if (q === 'network') b.hidden = !set && !rows.some(Quick.network);
            if (q === 'netagent') b.hidden = !set && !rows.some(Quick.netagent);
            if (q === 'warning') b.hidden = !set && !rows.some(Quick.warning);
            b.querySelector('[data-count]').textContent = `(${rows.filter(Quick[q]).length})`;
        });
        const checkChips = $('[data-check-chips]');
        if (checkChips) checkChips.hidden = !rows.some(r => r.checks) && !Either[1].some(q => state.quick.includes(q) || state.quick.includes('!' + q));
        chips.sync();
        const chip = $('[data-tile-chip]');
        chip.hidden = !tile?.title;
        if (tile) { chip.querySelector('[data-tile-name]').textContent = tile.title; chip.querySelector('[data-tile-count]').textContent = `(${rows.filter(r => tile.ids.has(r.id)).length})`; }
        $('[data-dev-q]').value = state.q;
        $('[data-dev-tag]').value = state.tag; $('[data-dev-scope]').value = state.place;
        sorting.mark($('[data-dev-head]'));
        colFilter.draw(list.length, rows.filter(matches).length);
        const per = perPage();
        const pages = Math.max(1, Math.ceil(list.length / per));
        state.page = Math.min(Math.max(1, state.page), pages);
        const start = (state.page - 1) * per;
        const page = list.slice(start, start + per);
        const body = $('[data-dev-rows]');
        body.textContent = '';
        if (!page.length) {
            const tr = el('tr'); const td = el('td', 'empty-row', rows.length ? 'Keine Geräte für diese Filter.' : 'Noch keine Geräte registriert.');
            td.colSpan = columns.length + 2; tr.append(td); body.append(tr);
        }
        for (const r of page) body.append(row(r));
        widths.apply();
        $('[data-dev-range]').textContent = list.length ? `${start + 1}–${start + page.length} von ${list.length}` : '0 von 0';
        pager(pages);
        const all = $('[data-sel-all]');
        all.checked = page.length > 0 && page.every(r => selected.has(r.id));
        all.indeterminate = !all.checked && page.some(r => selected.has(r.id));
        // Nicht mehr vorhandene Geräte aus der Auswahl nehmen.
        for (const id of [...selected]) if (!rows.some(r => r.id === id)) selected.delete(id);
        actions();
        const on = rows.filter(r => r.online).length;
        $('[data-dev-summary]').textContent = `${on} von ${rows.length} online` + (list.length !== rows.length ? ` · ${list.length} angezeigt` : '') + (summaryNote ? ` · ${summaryNote}` : '');
        try { sessionStorage.setItem('bastion.devices.order', JSON.stringify(list.filter(r => !r.net).map(r => r.id).slice(0, 2000))); } catch { }
    }
    function row(r) {
        const tr = el('tr');
        tr.dataset.id = r.id;
        Object.assign(tr.dataset, { device: r.id, deviceName: r.name, deviceSite: r.site || '', devicePlatform: r.platform, deviceOnline: r.online ? '1' : '0', deviceActs: (r.acts || []).join('\n') });
        if (r.net) tr.dataset.deviceNet = JSON.stringify(r.net);
        if (selected.has(r.id)) tr.classList.add('selected');
        const sel = el('td', 'sel'); const cb = el('input'); cb.type = 'checkbox'; cb.checked = selected.has(r.id); cb.setAttribute('aria-label', `${r.name} markieren`);
        cb.addEventListener('change', () => { cb.checked ? selected.add(r.id) : selected.delete(r.id); tr.classList.toggle('selected', cb.checked); render(); });
        sel.append(cb); tr.append(sel);
        const name = el('td', 'host');
        const a = el('a', 'host-link'); a.href = r.net?.href ?? `/devices/${r.id}`;
        a.append(bastionKind(r.look), r.name); if (r.computer) a.dataset.tip = `Computername: ${r.computer}`; name.classList.add('fav-cell'); name.append(window.bastionFavorite.button(r.net ? 'network' : 'device', r.id), a);
        if (r.tags.length) { const tags = el('div', 'dev-tags'); for (const t of r.tags) { const from = r.tagFrom?.[t], b = el('button', from ? 'tag-badge inherited' : 'tag-badge', t); b.type = 'button'; b.dataset.tagName = t; b.dataset.tip = from ? `${bastionSay(from)}. Klick filtert danach.` : 'Nach diesem Tag filtern'; b.addEventListener('click', () => { state.tag = t; state.page = 1; save(); render(); }); tags.append(b); } name.append(tags); }
        // Hinter der Kachel „Neustart ausstehend“ gehört der Grund dazu, auch ohne die Spalte.
        if (tile && tileKey === 'reboot' && r.x?.rebootWhy) { const why = el('span', 'badge reboot-badge', 'Neustart'); why.dataset.tip = r.x.rebootWhy; name.append(why); }
        tr.append(name);
        for (const k of columns) tr.append(cell(k, r));
        return tr;
    }
    function cell(k, r) {
        switch (k) {
            case 'customer': { const td = el('td'); if (r.customerId) { const l = el('a', 'plain', r.customer); l.href = `/customers/${r.customerId}`; td.append(l); } else td.append(el('span', 'unassigned', 'nicht zugeordnet')); return td; }
            case 'site': { const td = el('td'); if (r.siteId) { const l = el('a', 'plain', r.site); l.href = `/sites/${r.siteId}`; td.append(l); } else td.append(el('span', 'muted', '–')); return td; }
            case 'user': case 'session': return S.cell(el('td', 'nowrap'), r.session, k);
            case 'class': if (r.class?.startsWith('Netzwerkgerät')) { const td = el('td', null, r.class); if (r.look.label !== r.class) td.append(el('small', 'dev-kind', r.look.label)); return td; } return el('td', r.class ? '' : 'muted', r.class || '–');
            case 'status': {
                const td = el('td', 'status-cell'), plain = r.removing || r.maintenance;
                const badge = el('span', 'status ' + (r.removing ? `removing ${r.removal?.key ?? ''}` : r.maintenance ? 'maint' : r.state?.key ?? (r.online ? 'online' : 'offline')), plain ? statusOf(r) : r.state?.label ?? statusOf(r));
                const tip = r.removing ? r.removal?.tip : plain ? null : r.state?.hint;
                if (tip) badge.dataset.tip = tip;
                td.append(badge);
                if (!plain && r.state?.levelLabel) td.append(el('span', 'status ' + (r.state.fault ? 'fault' : 'warning'), r.state.levelLabel));
                return td;
            }
            case 'os': return el('td', null, r.os || '–');
            case 'ip': { const td = el('td', 'mono', r.ip || r.publicIp || '–'); if (r.publicIp && r.ip) td.dataset.tip = `Öffentliche IP: ${r.publicIp}`; return td; }
            case 'agent': {
                if (r.net) { const td = el('td', 'muted', '–'); td.dataset.tip = r.net.monitorName ? `Ohne Agent, überwacht durch ${r.net.monitorName}` : 'Ohne Agent, wird nicht überwacht'; return td; }
                const td = el('td'); const av = el('span', 'badge mono' + (r.outdated ? ' warn' : ''), r.agent || '–');
                if (r.outdated) av.dataset.tip = 'Agent veraltet'; td.append(av);
                if (r.x?.updateStuck) { const s = el('span', 'badge bad', 'Update hängt'); s.dataset.tip = r.x.updateStuck; td.append(' ', s); }
                const problems = r.problems - (r.x?.updateStuck ? 1 : 0);
                if (problems > 0) { const p = el('span', 'badge bad', `${problems} Problem${problems === 1 ? '' : 'e'}`); p.dataset.tip = 'Wiederholte Fehler im Agent, Details auf der Geräteseite'; td.append(' ', p); }
                return td;
            }
            case 'updates': {
                if (r.updates == null) { const td = el('td', 'muted', '–'); td.dataset.tip = r.net ? 'Ohne Agent' : 'Noch nicht gemeldet'; return td; }
                const td = el('td'), u = el('a', 'badge mono upd-link' + (r.updates ? ' upd' : ''), r.updates.toLocaleString(bastionLang.numbers)), system = r.systemUpdates ?? 0;
                u.href = `/devices/${r.id}?tab=updates`;
                u.dataset.tip = r.updates ? `${r.updates} Update${r.updates === 1 ? '' : 's'} ausstehend\nSystem: ${system}\nAnwendungen: ${r.updates - system}` : 'Alles aktuell';
                u.setAttribute('aria-label', `${r.updates} Updates für ${r.name} ansehen`);
                td.append(u); return td;
            }
            case 'checks': {
                if (!r.checks) { const td = el('td', 'muted', '–'); td.dataset.tip = 'Keine Checks'; return td; }
                const td = el('td', 'nowrap'), href = `${r.net?.href ?? `/devices/${r.id}`}?tab=checks`;
                const lines = k => {
                    const n = checkCount(r, k), names = r.checks.names[k] ?? [], more = n - names.length;
                    return [`${n.toLocaleString(bastionLang.numbers)} × ${bastionSay(CheckStates[k])}`, ...(k === 'ok' ? [] : names), ...(k !== 'ok' && more > 0 ? [`und ${more} weitere`] : [])];
                };
                for (const [cls, keys] of [['bad', ['bad']], ['warn', ['warn']], ['ok', ['ok']], ['rest', Rest]]) {
                    const shown = keys.filter(k => checkCount(r, k));
                    if (!shown.length) continue;
                    const a = el('a', `check-num ${cls}`, shown.reduce((n, k) => n + checkCount(r, k), 0).toLocaleString(bastionLang.numbers));
                    a.href = href; a.dataset.tip = shown.flatMap(lines).join('\n');
                    a.setAttribute('aria-label', `${r.name}: ${shown.map(k => `${checkCount(r, k)} × ${bastionSay(CheckStates[k])}`).join(', ')}`);
                    td.append(a);
                }
                return td;
            }
            case 'reboot': {
                const v = text.reboot(r), yes = v === Yes, td = el('td', yes ? '' : 'muted', yes ? null : v);
                if (yes) td.append(el('span', 'badge reboot-badge', 'Ja'));
                if (r.x?.rebootWhy) (td.firstElementChild || td).dataset.tip = r.x.rebootWhy;
                return td;
            }
            case 'seen': return el('td', 'nowrap', text.seen(r));
            default: {
                const v = text[k] ? text[k](r) : '–';
                const c = Cols.get(k);
                const td = el('td', (v === '–' ? 'muted ' : '') + (['serial', 'mac', 'dns', 'custNo'].includes(k) ? 'mono' : k === 'notes' ? 'wrap' : 'nowrap'), v);
                if (c?.type === 'date' && r.x?.[k]) td.dataset.tip = new Date(r.x[k]).toLocaleString(bastionLang.dates);
                return td;
            }
        }
    }
    function pager(pages) {
        const p = $('[data-dev-pager]'); p.textContent = '';
        const btn = (label, page, disabled, aria) => { const b = el('button', 'icon-button', label); b.type = 'button'; b.disabled = disabled; b.setAttribute('aria-label', aria); b.addEventListener('click', () => { state.page = page; render(); }); p.append(b); };
        btn('«', 1, state.page === 1, 'Erste Seite'); btn('‹', state.page - 1, state.page === 1, 'Vorherige Seite');
        p.append(el('span', 'pager-num', `${state.page} / ${pages}`));
        btn('›', state.page + 1, state.page === pages, 'Nächste Seite'); btn('»', pages, state.page === pages, 'Letzte Seite');
    }
    function actions() {
        const n = selected.size;
        // Ohne Auswahl stehen dort die Schnellfilter (ab 0.73.0).
        $('[data-dev-picked]').hidden = !n;
        $('.dev-chips').classList.toggle('covered', !!n);
        $('[data-dev-picked-count]').textContent = `${n} markiert`;
        const map = { remove: 'remove', maintenance: 'maintenance', tags: 'tags', site: 'site' };
        document.querySelectorAll('[data-bulk]').forEach(b => {
            const allowed = can[map[b.dataset.bulk]];
            b.disabled = !n || !allowed;
            if (!allowed) b.dataset.tip = 'Dafür fehlt das Recht';
        });
        // Genau zwei Geräte lassen sich vergleichen (ab 0.78.0). Netzwerkgeräte haben kein Inventar.
        const two = n === 2 ? rows.filter(r => selected.has(r.id) && !r.net) : [];
        $('[data-dev-compare]').hidden = two.length !== 2 || !can.compare;
        const run = $('[data-bulk-run]');
        run.classList.toggle('disabled', !n);
        if (!n) run.open = false;
        run.querySelectorAll('[data-run]').forEach(b => b.disabled = !can[{ inventory: 'inventory', agentupdate: 'agentupdate', restart: 'restart', shutdown: 'shutdown', scan: 'scan', message: 'message', field: 'field', rdinstall: 'rustdesk', rdremove: 'rustdesk', workflow: 'workflow', script: 'script' }[b.dataset.run]]);
    }

    function buildHead() {
        const tr = $('[data-dev-head]');
        tr.querySelectorAll('th[data-col]').forEach(th => th.remove());
        for (const k of ['name', ...columns]) {
            const c = k === 'name' ? { label: 'Name' } : Cols.get(k);
            const th = el('th'); th.dataset.col = k;
            th.append(sorting.button(k, c.label));
            th.append(colFilter.button(k));
            tr.append(th);
        }
        widths.head();
    }
    // Breiten (ab 0.70.1), zusammen mit der Auswahl im Benutzerprofil.
    const saveLayout = next => fetch('/api/me/device-columns', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(next) }).then(r => { if (!r.ok) throw new Error(); });
    const isDefault = list => list.length === DefaultCols.length && list.every((k, i) => k === DefaultCols[i]);
    const widths = bastionWidths({
        table: $('[data-dev-head]').closest('table'), label: k => k === 'name' ? 'Name' : Cols.get(k).label, layout,
        change: w => saveLayout({ columns: isDefault(columns) ? null : columns, ...w }).catch(() => window.bastionToast('Die Spaltenbreiten konnten nicht gespeichert werden.', 'error')),
    });
    buildHead();

    const chips = bastionPick.chips([...document.querySelectorAll('[data-quick]')], { key: b => b.dataset.quick, get: () => state.quick, set: list => { state.quick = list; state.page = 1; save(); render(); } });
    $('[data-tile-chip]').addEventListener('click', () => { dropTile(); state = Object.assign(Default(), load(StateKey) || {}); render(); });
    if (tile) fetch(`/devices?handler=Tile&key=${encodeURIComponent(tileKey)}&extra=${encodeURIComponent(new URLSearchParams(location.search).get('extra') || '')}`).then(r => r.ok ? r.json() : Promise.reject()).then(t => { if (tile) { tile = { title: t.title, ids: new Set(t.ids) }; render(); } },
        () => { dropTile(); render(); window.bastionToast('Die Geräte zu dieser Kachel konnten nicht geladen werden.', 'error'); });
    let qt = 0;
    $('[data-dev-q]').addEventListener('input', e => { clearTimeout(qt); qt = setTimeout(() => { state.q = e.target.value.trim(); state.page = 1; save(); render(); }, 120); });
    $('[data-dev-unpick]').addEventListener('click', () => { selected.clear(); render(); });
    $('[data-dev-tag]').addEventListener('change', e => { state.tag = e.target.value; state.page = 1; save(); render(); });
    window.bastionPaging.bindSelect($('[data-dev-per]'), 'devices', () => { state.page = 1; render(); });
    $('[data-sel-all]').addEventListener('change', e => {
        const list = filtered(); const start = (state.page - 1) * perPage();
        for (const r of list.slice(start, start + perPage())) e.target.checked ? selected.add(r.id) : selected.delete(r.id);
        render();
    });
    // Ein neues Netzwerkgerät landet dort, wonach die Liste gerade gefiltert ist.
    $('[data-dev-add-network]')?.addEventListener('click', e => {
        const one = /^([cs]):([^\n]+)$/.exec(state.place);
        e.currentTarget.dataset.networkDevice = JSON.stringify(!one ? {} : one[1] === 'c' ? { customer: one[2] } : { site: one[2] });
    });
    $('[data-dev-scope]').addEventListener('change', e => { state.place = e.target.value; state.page = 1; save(); render(); });
    $('[data-dev-reset]').addEventListener('click', () => {
        dropTile(); state = Default(); save(); selected.clear(); render();
    });
    $('[data-dev-refresh]').addEventListener('click', () => refresh(true));

    // Vorlagen = gespeicherte Filter im Benutzerprofil (gleiche Liste auf jedem Rechner).
    views = window.bastionViews({
        menu: $('[data-dev-views]'), listEl: $('[data-dev-views-list]'), list: JSON.parse($('#devices-views')?.textContent || '[]'), url: '/api/me/device-views', token, kept: true,
        state: () => state, full: s => Object.assign(Default(), s), 
        // Bis 0.75 stand der Kunde oder Standort neben dem Filter, seitdem gehört er dazu.
        read: v => v.scope ? { ...v, state: { ...v.state, place: v.state?.place || v.scope }, scope: '' } : v,
        apply(s) { state = Object.assign(Default(), s); save(); render(); },
    });
    // Alte Vorlagen aus dem Browser einmalig ins Profil übernehmen (erst nach Erfolg im Browser löschen).
    (async () => {
        const legacy = load(ViewsKey);
        if (!Array.isArray(legacy)) return;
        if (!legacy.length || views.list.length) { try { localStorage.removeItem(ViewsKey); } catch { } return; }
        try {
            await views.api({ op: 'import', import: legacy.map(v => ({ name: String(v.name || ''), state: v.state || {}, scope: v.scope || '' })) });
            localStorage.removeItem(ViewsKey);
        } catch { }
    })();


    // Spalten anpassen und CSV-Export (ab 0.43.0).
    function openColumns() {
        $('[data-dev-more]').open = false;
        bastionColumns.dialog({
            cols: [...Cols.values()], fixed: ['Name'], draft: columns, defaults: DefaultCols, widths,
            intro: 'Wähle, welche Spalten die Tabelle zeigt und in welcher Reihenfolge, auch eigene Felder. Die Auswahl gilt für dich auf jedem Rechner. Der CSV-Export übernimmt genau diese Spalten.',
            note: (colData.custom || []).length ? '' : 'Eigene Felder erscheinen hier, sobald du unter Verwaltung › Eigene Felder welche anlegst.',
            async apply(draft, sizes) {
                const before = columns, was = widths.state;
                columns = draft;
                if (!['name', ...columns].includes(state.sort)) state.sort = '';
                buildHead(); widths.use(sizes);
                try { await saveLayout({ columns: isDefault(columns) ? null : columns, ...widths.state }); }
                catch (e) { columns = before; buildHead(); widths.restore(was); throw e; }
                finally { render(); }
            },
        });
    }
    $('[data-dev-columns-open]').addEventListener('click', openColumns);
    bastionColumns.button($('[data-dev-head]').closest('table'), openColumns);
    $('[data-dev-export]').addEventListener('click', () => {
        $('[data-dev-more]').open = false;
        const list = filtered();
        const q = v => { const t = String(v ?? '').replace(/\r?\n/g, ' '); return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
        const val = (k, r) => k === 'customer' ? (r.customer || '') : k === 'site' ? (r.site || '') : k === 'ip' ? (r.ip || r.publicIp || '')
            : k === 'seen' ? (r.seen ? new Date(r.seen).toLocaleString(bastionLang.dates) : '') : (text[k]?.(r) ?? '').replace(/^–$/, '');
        const lines = [['Name', ...columns.map(k => Cols.get(k).label)].map(q).join(';')];
        for (const r of list) lines.push([r.name, ...columns.map(k => val(k, r))].map(q).join(';'));
        const blob = new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' });
        const a = document.createElement('a'); a.href = URL.createObjectURL(blob);
        a.download = `geraete-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 2000);
        window.bastionToast(`${list.length} ${list.length === 1 ? 'Gerät' : 'Geräte'} exportiert.`, 'ok');
    });

    // Massenaktionen.
    async function bulk(op, params) {
        const body = new URLSearchParams({ op, ids: [...selected].join(','), ...params });
        const res = await fetch('/devices?handler=Bulk', { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body });
        const r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        const left = (r.rows || []).filter(x => !x.ok);
        if (left.length) window.bastionAlert(r.message, { title: r.ok ? 'Nicht bei allen Geräten ausgeführt' : 'Nicht ausgeführt', items: left.map(x => `${x.name}: ${x.text}`) });
        else window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, { title: 'Geräte' });
        if (r.ok && op === 'remove') selected.clear();
        await refresh(true);
        return r;
    }
    $('[data-dev-compare]').addEventListener('click', () => {
        const [a, b] = rows.filter(r => selected.has(r.id));
        location.href = '/devices/compare?' + new URLSearchParams({ a: a.id, b: b.id });
    });
    const dialogs = { maintenance: 'bulk-maint-dialog', tags: 'bulk-tags-dialog', remove: 'bulk-remove-dialog' };
    document.querySelectorAll('[data-bulk]').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.bulk === 'site') {
            window.bastionMove(rows.filter(r => selected.has(r.id)).map(r => ({ id: r.id, name: r.name, site: r.site })), async () => { selected.clear(); await refresh(true); });
            return;
        }
        const d = document.getElementById(dialogs[b.dataset.bulk]);
        const names = rows.filter(r => selected.has(r.id)).map(r => r.name);
        d.querySelector('[data-bulk-count]').textContent = `${names.length} ${names.length === 1 ? 'Gerät' : 'Geräte'}: ${names.slice(0, 6).join(', ')}${names.length > 6 ? ` und ${names.length - 6} weitere` : ''}`;
        d.querySelector('form').reset();
        d.querySelector('[data-remove-submit]')?.setAttribute('disabled', '');
        d.showModal();
    }));
    document.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));
    const word = document.querySelector('[data-confirm-word]');
    word?.addEventListener('input', () => { document.querySelector('[data-remove-submit]').disabled = word.value.trim().toLowerCase() !== word.dataset.confirmWord.toLowerCase(); });
    document.querySelectorAll('[data-bulk-form]').forEach(f => f.addEventListener('submit', async e => {
        e.preventDefault();
        const params = Object.fromEntries(new FormData(f).entries());
        if (f.dataset.bulkForm === 'remove' && !params.uninstall) params.uninstall = 'false';
        f.closest('dialog').close();
        await bulk(f.dataset.bulkForm, params);
    }));
    const bulkTags = document.querySelector('[data-bulk-form="tags"]');
    if (bulkTags) {
        const used = JSON.parse(bulkTags.querySelector('[data-bulk-tags]').textContent);
        window.bastionTags.suggest(bulkTags.elements.add, { several: true });
        window.bastionTags.suggest(bulkTags.elements.remove, { several: true, list: () => used });
    }
    // Neustart und Herunterfahren zeigen vorher, welche Geräte es trifft (ab 0.70.2).
    function power(op, chosen) {
        const d = document.getElementById('bulk-power-dialog'), form = d.querySelector('form'), restart = op === 'restart';
        const hit = chosen.filter(r => r.online && !r.net), left = chosen.length - hit.length;
        if (!hit.length) return window.bastionAlert('Keines der markierten Geräte ist online und hat einen Agent.', { title: restart ? 'Neu starten' : 'Herunterfahren' });
        form.reset(); form.dataset.bulkForm = op;
        d.querySelector('h2').textContent = d.querySelector('[data-power-go]').textContent = restart ? 'Neu starten' : 'Herunterfahren';
        d.querySelector('[data-power-lead]').textContent = `${hit.length} ${hit.length === 1 ? 'Gerät wird' : 'Geräte werden'} ${restart ? 'neu gestartet' : 'heruntergefahren'}. Nicht gespeicherte Arbeit angemeldeter Benutzer geht verloren.${restart ? '' : ' Danach sind sie offline, bis jemand sie einschaltet.'}${left ? ` ${left} ${left === 1 ? 'weiteres' : 'weitere'} ${left === 1 ? 'ist' : 'sind'} ${restart ? '' : 'offline oder '}ohne Agent und ${left === 1 ? 'bleibt' : 'bleiben'} unberührt.` : ''}`;
        d.querySelector('[data-power-list]').replaceChildren(...hit.map(r => el('li', null, [r.name, r.customer].filter(Boolean).join(' · '))));
        d.showModal();
    }
    document.querySelectorAll('[data-run]').forEach(b => b.addEventListener('click', async () => {
        $('[data-bulk-run]').open = false;
        const op = b.dataset.run, n = selected.size;
        const chosen = rows.filter(r => selected.has(r.id));
        if (op === 'message') return window.bastionNotice(chosen);
        if (op === 'script') return window.bastionScripts.runMany(chosen.map(r => ({ id: r.id, name: r.name, net: !!r.net })));
        if (op === 'workflow') return window.bastionWorkflows.start({ devices: chosen.map(r => ({ id: r.id, name: r.name })) });
        if (op === 'field') { if (await window.bastionFieldBulk(chosen.map(r => ({ id: r.id, name: r.name })))) await refresh(true); return; }
        if (op === 'restart' || op === 'shutdown') return power(op, chosen);
        const q = { rdinstall: `RustDesk auf ${n === 1 ? 'dem markierten Gerät' : `${n} markierten Geräten`} installieren?`,
            rdremove: `RustDesk von ${n === 1 ? 'dem markierten Gerät' : `${n} markierten Geräten`} deinstallieren? Das gilt auch, wo es schon vor Bastion da war: Wer es dort sonst noch benutzt, kommt danach nicht mehr darauf. Geräte mit „So lassen“ bleiben unberührt.` }[op];
        if (q && !await window.bastionConfirm(q, { danger: op !== 'rdinstall', ok: { rdinstall: 'Installieren', rdremove: 'Deinstallieren' }[op] })) return;
        await bulk(op, {});
    }));
    $('[data-bulk-run] summary').addEventListener('click', e => { if (!selected.size) e.preventDefault(); });

    // Neu gezeichnet wird nur, wenn sich etwas geändert hat (Takt in fresh.js).
    async function refresh(force) {
        try {
            const res = await fetch(location.pathname + (location.search ? location.search + '&' : '?') + 'handler=Rows', { headers: { Accept: 'application/json' } });
            if (!res.ok) return false;
            const next = await res.json();
            if (bastionFresh.same('devices', next) && !force) return true;
            rows = next; render();
            return true;
        } catch { return false; }
    }
    bastionFresh.same('devices', rows);
    bastionFresh.every(() => refresh(false), { busy: () => document.querySelector('main details[open]') });
    render();
})();
