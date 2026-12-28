// Seite „Installationsfehler“ (ab 0.76.1): fehlgeschlagene Installationen, Updates und Deinstallationen nach Programm, Ursache oder Gerät.
(() => {
    'use strict';
    const root = document.querySelector('[data-ie]');
    if (!root) return;
    const { el, button, call } = window.bastionDom, $ = s => root.querySelector(s), Pick = window.bastionPick, Show = window.bastionInstallError;
    const search = $('[data-ie-search]'), customer = $('[data-ie-customer]'), action = $('[data-ie-action]'), fixed = $('[data-ie-fixed]');
    const Key = 'bastion.ie.state', PerGroup = 20;
    let view = JSON.parse(document.getElementById('ie-data').textContent), by = 'program';
    const expanded = new Set(), all = new Set();
    /** Laufende neue Versuche: Gerät, Aktion und Paket → seit wann. */
    const running = new Map();

    const linked = new URLSearchParams(location.search);
    try { const s = JSON.parse(sessionStorage.getItem(Key) || '{}'); if (['program', 'cause', 'device'].includes(s.by)) by = s.by; fixed.checked = !!s.fixed; } catch { }
    if (linked.get('device')) { by = 'device'; expanded.add('device\n' + linked.get('device')); }
    const save = () => { try { sessionStorage.setItem(Key, JSON.stringify({ by, fixed: fixed.checked })); } catch { } };

    const when = at => new Date(at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    const step = r => [r.agent, r.action === 'uninstall' ? 'uninstall' : 'install', r.key.toLowerCase()].join('\n');
    const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;
    /** Dasselbe Programm heißt je Gerät mal mit, mal ohne Version. Die Kennung ist verlässlicher, nur Einträge aus der Registrierung tragen je Gerät eine eigene. */
    const program = r => r.key.includes('|') ? 'n:' + r.title.toLowerCase() : 'k:' + r.key.toLowerCase();
    const Groups = {
        program: { id: program, title: r => r.title, other: rows => count(new Set(rows.map(r => r.agent)).size, 'Gerät', 'Geräte'), info: common, below: rows => [...new Set(rows.map(r => r.sourceName))].join(', ') },
        cause: { id: r => r.causeKey, title: r => r.cause, other: rows => count(new Set(rows.map(r => r.agent)).size, 'Gerät', 'Geräte'), info: rows => list([...new Map(rows.map(r => [program(r), r.title])).values()]), below: rows => rows[0].advice || '' },
        device: { id: r => r.agent, title: r => r.device, other: rows => count(new Set(rows.map(program)).size, 'Programm', 'Programme'), info: common, below: rows => [rows[0].customer || 'Nicht zugeordnet', rows[0].site].filter(Boolean).join(' · ') },
    };
    const list = names => names.slice(0, 3).join(', ') + (names.length > 3 ? ` und ${names.length - 3} weitere` : '');
    function common(rows) {
        const n = new Map();
        for (const r of rows) n.set(r.cause, (n.get(r.cause) || 0) + 1);
        return [...n].sort((a, b) => b[1] - a[1])[0][0];
    }

    function matches() {
        const q = search.value.trim().toLowerCase();
        return view.rows.filter(r => (fixed.checked || !r.fixed) && Pick.has(customer.value, r.customerId || '') && Pick.has(action.value, r.action)
            && (!q || [r.title, r.key, r.device, r.customer, r.site, r.code, r.inner, r.cause, r.detail, r.version].some(v => v && v.toLowerCase().includes(q))));
    }
    function groups() {
        const g = Groups[by], map = new Map();
        for (const r of matches()) { const id = g.id(r); if (!map.has(id)) map.set(id, []); map.get(id).push(r); }
        return [...map].map(([id, rows]) => ({ id: by + '\n' + id, rows, open: rows.filter(r => !r.fixed).length })).sort((a, b) => b.open - a.open || b.rows.length - a.rows.length || b.rows[0].at.localeCompare(a.rows[0].at));
    }
    /** Je Gerät und Programm reicht der letzte Fehlschlag, auch wenn es mehrere gab. */
    const retryable = rows => { const seen = new Set(); return rows.filter(r => r.retry && !r.queue && !running.has(step(r)) && !seen.has(step(r)) && seen.add(step(r))); };

    const Again = window.bastionReinstall;
    /** Fehler, die zu einem einzelnen Paket gehören, das sich neu installieren lässt. */
    const again = rows => rows.filter(r => r.package && Again.can(r.package)).map(r => ({ agent: r.agent, device: r.device, package: r.package, name: r.title }));
    function started(results) {
        for (const x of (results || []).filter(x => x.ok && !x.queued)) running.set([x.agent, 'install', x.package.toLowerCase()].join('\n'), Date.now());
        if (results) refresh();
    }

    const tables = {};
    for (const t of root.querySelectorAll('[data-ie-table]')) {
        const table = t.querySelector('table');
        tables[t.dataset.ieTable] = { host: t, body: table.tBodies[0], filter: window.bastionFilter.attach(table, { items: () => by === t.dataset.ieTable ? groups() : [], row: line, change: () => render() }) };
    }

    function render() {
        const t = tables[by];
        for (const [name, x] of Object.entries(tables)) x.host.hidden = name !== by;
        for (const b of root.querySelectorAll('[data-ie-by]')) b.setAttribute('aria-pressed', b.dataset.ieBy === by);
        $('[data-ie-more]').hidden = !view.more;
        const found = groups();
        t.filter.refresh();
        const shown = t.filter.apply(found), top = t.host.scrollTop;
        t.body.replaceChildren(...shown.flatMap(g => expanded.has(g.id) ? [line(g), detail(g)] : [line(g)]));
        if (!shown.length) {
            const td = el('td', 'muted', view.rows.some(r => !r.fixed) ? 'Keine Treffer für diese Filter.' : view.rows.length ? 'Alles behoben. Frühere Fehler zeigt „Behobene zeigen“.' : 'Noch keine Fehler. Hier steht, was ab jetzt über Bastion schiefgeht. Dafür brauchen die Geräte Agent 0.82.0.');
            td.colSpan = 6; t.body.append(el('tr', null, td));
        }
        t.host.scrollTop = top;
    }

    function line(g) {
        const kind = Groups[by], r = g.rows[0], unfold = button('', '', () => { if (!expanded.delete(g.id)) expanded.add(g.id); render(); });
        unfold.className = 'link-button take-toggle'; unfold.dataset.rowToggle = ''; unfold.setAttribute('aria-expanded', expanded.has(g.id));
        unfold.append(el('span', 'take-arrow'), el('strong', null, kind.title(r)));
        const name = el('td', 'host', unfold, el('span', 'muted fine take-package', kind.below(g.rows))), done = g.rows.length - g.open;
        name.dataset.filter = kind.title(r);
        const errors = el('td', null, g.open ? el('span', 'badge bad', String(g.open)) : null, done ? el('span', 'badge ok ie-done', `${done} behoben`) : null);
        errors.dataset.filter = String(g.rows.length);
        const info = el('td', null, kind.info(g.rows)), last = el('td', 'muted', when(g.rows[0].at)), act = el('td', 'take-actions'), can = retryable(g.rows);
        if (by === 'cause') info.dataset.filter = [...new Set(g.rows.map(x => x.title))].join('\n');
        const fresh = again(can);
        if (fresh.length) act.append(Again.button(fresh, { failed: true, from: 'errors', done: started }, 'secondary small', fresh.length === 1 ? 'Neu installieren' : `Alle ${fresh.length} neu installieren`));
        if (can.length) act.append(button(can.length === 1 ? 'Erneut versuchen' : `Alle ${can.length} erneut versuchen`, 'secondary small', () => retry(can)));
        return el('tr', null, name, errors, el('td', null, kind.other(g.rows)), info, last, act);
    }

    function detail(g) {
        const ul = el('ul'), shown = all.has(g.id) ? g.rows : g.rows.slice(0, PerGroup), latest = new Set(retryable(g.rows).map(r => r.id));
        for (const r of shown) {
            const link = el('a', null, r.device); link.href = '/devices/' + r.agent;
            const head = el('span', 'take-device');
            if (by === 'device') head.append(el('strong', null, r.title)); else head.append(link, el('span', 'muted fine', [r.customer || 'Nicht zugeordnet', r.site].filter(Boolean).join(' · ')));
            if (by === 'cause') head.append(el('span', null, r.title));
            const info = el('span', 'take-info', el('span', 'badge outline', Show.Action[r.action]), r.version && el('span', 'mono fine', r.version), (r.inner || r.code) && el('span', 'badge ie-code mono', `Code ${r.inner || r.code}`), el('span', 'muted fine', when(r.at)));
            if (r.fixed) { const b = el('span', 'badge ok', 'Behoben'); b.dataset.tip = `Später gelungen oder nicht mehr offen, ${when(r.fixed)}`; info.append(b); }
            else if (r.queue) { const b = el('span', 'badge info', r.queue.startsWith('Wartet.') ? 'Wartet' : r.queue); if (r.queue.startsWith('Wartet.')) b.dataset.tip = r.queue; info.append(b); }
            else if (running.has(step(r))) info.append(el('span', 'badge info', 'Neuer Versuch läuft'));
            info.append(Show.button({ id: r.id }));
            if (latest.has(r.id) && again([r]).length) info.append(Again.button(again([r]), { failed: true, from: 'errors', done: started }));
            if (latest.has(r.id)) info.append(button('Erneut versuchen', 'secondary small', () => retry([r])));
            else if (!r.fixed && !r.retry && !r.queue) { const a = el('a', 'button ghost small', 'Zum Gerät'); a.href = `/devices/${r.agent}?tab=${r.action === 'upgrade' ? 'updates' : 'software'}`; info.append(a); }
            ul.append(el('li', null, head, info, el('p', 'muted', by === 'cause' ? r.detail || r.message || r.cause : r.cause + (r.detail ? ' ' : ''), by !== 'cause' && r.detail ? el('span', 'mono fine', r.detail) : null)));
        }
        if (g.rows.length > shown.length) ul.append(el('li', null, button(`${g.rows.length - shown.length} weitere zeigen`, 'ghost small', () => { all.add(g.id); render(); })));
        const td = el('td', null, ul); td.colSpan = 6;
        return el('tr', 'take-detail', td);
    }

    async function retry(rows) {
        const one = rows[0], names = [...new Set(rows.map(r => `${r.title}: ${Show.Action[r.action]}`))], devices = new Set(rows.map(r => r.agent)).size;
        const text = rows.length === 1 ? `${Show.Action[one.action]} von „${one.title}“ auf ${one.device} erneut versuchen?` : `${rows.length} fehlgeschlagene Schritte auf ${count(devices, 'Gerät', 'Geräten')} erneut versuchen?`;
        if (!await window.bastionConfirm(text, { ok: 'Erneut versuchen', items: rows.length > 1 ? names : undefined, danger: rows.some(r => r.action === 'uninstall') })) return;
        for (const r of rows) running.set(step(r), Date.now());
        render();
        try {
            const answer = await call('?handler=Retry', { ids: rows.map(r => r.id).join(',') });
            for (const x of answer.results.filter(x => !x.ok || x.queued)) running.delete(step(rows.find(r => r.id === x.id)));
            const bad = answer.results.filter(x => !x.ok), queued = answer.results.filter(x => x.queued).length;
            for (const x of bad.slice(0, 3)) window.bastionToast(`${x.device}: ${x.message}`, 'error', 8000);
            if (queued) window.bastionToast(`${count(queued, 'Gerät ist', 'Geräte sind')} offline, der Auftrag ist dort vorgemerkt.`, 'info', 7000);
            if (answer.results.length > bad.length + queued) window.bastionToast('Neuer Versuch gestartet.', 'ok');
            if (answer.denied) window.bastionToast(`${answer.denied} übersprungen, dafür fehlt die Berechtigung.`, 'warn');
        } catch (e) { for (const r of rows) running.delete(step(r)); window.bastionToast(e.message, 'error'); }
        refresh();
    }

    async function refresh(quiet) {
        let next;
        try { next = await call('?handler=Data'); } catch { return false; }
        const own = quiet === true, before = running.size;
        if (own && bastionFresh.busy()) return;
        view = next;
        // Fertig ist ein neuer Versuch, wenn der alte Fehler behoben ist oder ein neuer dazukam.
        for (const [key, since] of running) {
            const rows = view.rows.filter(r => step(r) === key);
            if (!rows.some(r => !r.fixed) || rows.some(r => !r.fixed && new Date(r.at) > since) || Date.now() - since > 30 * 60000) running.delete(key);
        }
        if (!bastionFresh.same('install-errors', next) || !own || running.size !== before) render();
    }

    customer.append(...view.customers.map(c => new Option(c.name, c.id)));
    for (const b of root.querySelectorAll('[data-ie-by]')) b.addEventListener('click', () => { by = b.dataset.ieBy; save(); render(); });
    for (const f of [customer, action]) f.addEventListener('change', render);
    fixed.addEventListener('change', () => { save(); render(); });
    search.addEventListener('input', render);
    render();
    bastionFresh.every(() => refresh(true), { seconds: () => running.size || view.rows.some(r => r.queue) ? 5 : 15, busy: () => root.querySelector('.th-filter[aria-expanded="true"]') });
})();
