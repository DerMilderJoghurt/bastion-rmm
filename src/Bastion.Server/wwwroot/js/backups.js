// Bastion RMM – Seite „Backups“ (ab 0.102.0): Sicherungen aller Kunden nach Server und nach Job, dazu Server ohne Backup. Bausteine in backup-kit.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-backup-page]');
    if (!root) return;
    const { el, button, call, input, field, check } = window.bastionDom, B = window.bastionBackups, { notice, send } = window.bastionAreas, { item } = window.bastionMenu, $ = s => root.querySelector(s), all = s => [...root.querySelectorAll(s)];
    const Area = 'sys.backup', Fail = 7, Icon = B.Icon, Edit = 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4';
    const views = ['servers', 'jobs', 'none', 'vms'], links = all('[data-bk-view]'), panes = Object.fromEntries(all('[data-bk-pane]').map(p => [p.dataset.bkPane, p])), tiles = all('[data-bk-tile]');
    const search = $('[data-bk-q]'), filters = Object.fromEntries(all('[data-bk-f]').map(s => [s.dataset.bkF, s])), hidden = $('[data-bk-hidden]'), stand = $('[data-bk-stand]'), live = $('[data-bk-live]');
    const has = (f, v) => window.bastionPick.has(filters[f].value, v), finds = (...texts) => window.bastionDom.finds(texts.flat().filter(Boolean).join(' '), search.value);
    let data = null, view = new URLSearchParams(location.search).get('view'), asking = 0, wait = 0, timer = 0;
    /** Hier hat jemand gerade etwas gestartet oder abgebrochen, der gespeicherte Stand weiß davon noch nichts. */
    const touched = new Set();
    if (!views.includes(view)) view = 'servers';

    // ---------------- Laden ----------------
    let reading = false;
    async function load(quiet) {
        if (reading) return;
        reading = true;
        try {
            const r = await call('?handler=Data');
            if (quiet && (window.bastionFresh.busy() || window.bastionFresh.same('backups', r))) return;
            if (!quiet) window.bastionFresh.same('backups', r);
            data = r;
            for (const s of data.servers) s.jobs.forEach(j => { j.server = s; });
            fill(); draw();
        } catch (e) { if (!quiet || !data) { window.bastionToast(e.message, 'error'); stand.textContent = window.bastionSay(e.message); stand.className = 'status offline'; } }
        finally { reading = false; }
    }
    function fill() {
        const put = (key, values) => {
            const s = filters[key], old = s.value, names = [...new Set(values.filter(Boolean))].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { numeric: true }));
            if ([...s.options].slice(1).map(o => o.value).join('\n') === names.join('\n')) return;
            s.replaceChildren(s.options[0], ...names.map(n => { const o = new Option(n, n); o.translate = false; return o; })); s.value = old;
        };
        put('customer', [...data.servers, ...data.missing, ...data.vms].map(s => s.customer));
        put('program', data.servers.flatMap(s => s.jobs.filter(j => !j.on).map(j => j.product)));
    }
    /** Handgriffe an einem Server, wie sie die Bausteine brauchen. */
    const ctxOf = s => ({ id: s.id, name: s.name, online: s.online, can: op => ({ start: s.start, stop: s.stop, prune: s.prune })[op] ?? false, runs: job => { location.href = runsOf(s.id, job); }, done: id => after([id]) });
    function after(ids) { ids.forEach(id => touched.add(id)); wait = Fail; watch(); }
    const keyOf = j => j.on ? `${j.on.id}:${j.id}` : j.id ?? '';
    const home = id => `/devices/${id}?tab=backup`, runsOf = (id, job) => `${home(id)}&view=runs${job ? `&job=${encodeURIComponent(job.title)}&jobid=${encodeURIComponent(keyOf(job))}` : ''}`;

    // ---------------- Was die Filter übrig lassen ----------------
    const kind = s => filters.device.value === '' || (filters.device.value === 'server') === s.isServer;
    const inTile = (s, key) => s.state === key;
    const place = s => [s.customer, s.site].filter(Boolean).join(' · ');
    const common = s => kind(s) && has('customer', s.customer ?? '') && (!filters.program.value || has('program', s.jobs.filter(j => !j.on).map(j => j.product)));
    const wantedServers = () => (data?.servers ?? []).filter(s => common(s) && has('state', s.state) && finds(s.name, place(s), s.programs, B.say(s.why), s.jobs.flatMap(j => [j.title, B.say(j.why), j.note, j.target]))).sort((a, b) => B.rank(a.state) - B.rank(b.state) || a.name.localeCompare(b.name, bastionLang.numbers, { numeric: true }));
    // Was ein Proxmox VE auf einen Backup Server sichert, steht schon beim Proxmox VE.
    const jobsOf = () => (data?.servers ?? []).filter(s => kind(s) && has('customer', s.customer ?? '')).flatMap(s => s.jobs.filter(j => !j.on && !j.fault));
    const wantedJobs = () => jobsOf().filter(j => has('program', j.product) && has('state', j.state) && finds(j.title, j.category, j.server.name, place(j.server), j.target, B.say(j.why), j.note)).sort((a, b) => B.rank(a.state) - B.rank(b.state));
    const showHidden = () => hidden.querySelector('input').checked;
    const wantedMissing = () => (data?.missing ?? []).filter(s => (showHidden() || !s.reason) && has('customer', s.customer ?? '') && finds(s.name, place(s), B.say(s.why), s.system, s.reason));

    const vmOpen = v => !v.reason && (v.state === 'gone' || v.state === 'none');
    const wantedVms = () => (data?.vms ?? []).filter(v => (showHidden() || !v.reason) && has('customer', v.customer ?? '') && has('vm', v.state) && finds(v.name, v.host, v.customer, v.device, B.say(v.why), v.by, v.reason));

    // ---------------- Tabellen ----------------
    function list(pane, { items, row, none, key, bulk }) {
        const table = pane.querySelector('table'), body = table.tBodies[0], wrap = table.parentElement, picks = bulk && window.bastionBulk(table, bulk);
        const filter = window.bastionFilter.attach(table, { items, row: i => row(i, picks), change: () => again() }), foot = window.bastionPaging.footerAfter(wrap, key, () => draw()), again = () => { foot.reset(); draw(); };
        function draw() {
            const page = foot.slice(filter.apply(items()));
            body.replaceChildren(...page.map(i => row(i, picks)));
            if (!page.length) { const td = el('td', 'empty-row', !data ? 'Lade …' : none()); td.colSpan = table.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
        }
        return { draw() { filter.refresh(); draw(); }, again };
    }
    panes.jobs.querySelector('thead').append(B.heads(B.Heads));

    function counts(s) {
        const c = s.counts, n = s.jobs.length, text = c.bad ? `${c.bad} von ${n} fehlgeschlagen` : c.old ? `${c.old} von ${n} zu alt` : c.warn ? `${c.warn} von ${n} mit Warnung` : c.run ? `${c.run} von ${n} läuft` : c.ok === n ? n === 1 ? '1 Job, in Ordnung' : `${n} Jobs, alle in Ordnung` : B.count(n, 'Job', 'Jobs');
        return el('span', null, text);
    }
    const nameCell = s => {
        const a = B.raw('a', 'plain', s.name), dot = el('span', 'map-dot mta-dot' + (s.online ? ' on' : ''));
        a.href = home(s.id); dot.dataset.tip = s.online ? 'Online' : B.Offline;
        return B.cell('host bk-job', s.name, s.name, dot, ' ', el('strong', null, a), place(s) && B.raw('small', 'muted bk-under', place(s)));
    };
    function status(s) {
        const run = s.state === 'run' ? s.jobs.filter(j => j.running) : [];
        const td = run.length === 1 ? B.state({ ...run[0], state: 'run' }) : B.state({ state: s.state, percent: null });
        if (s.state === 'ok') { td.firstChild.textContent = 'In Ordnung'; td.dataset.filter = window.bastionSay('In Ordnung'); }
        if (s.at) td.dataset.tip = `${window.bastionSay('Stand')}: ${B.when(new Date(s.at).getTime())}`;
        return td;
    }
    function serverRow(s, picks) {
        const tr = el('tr'), bad = s.state === 'bad' || s.state === 'old';
        const more = B.wire(tr, s.name, () => serverMenu(s)), why = startable(s);
        const play = s.start ? B.disabled(Object.assign(window.bastionDom.iconButton(Icon.play, why || 'Jobs starten …', () => startMany([s], true)), { disabled: !!why })) : null;
        tr.append(picks.cell(s.id, s.name, s), nameCell(s), status(s), B.cell('bk-prog', s.programs.join(', '), s.programs.join('\n'), B.raw('span', null, s.programs.join(', '))), el('td', 'bk-jobs', counts(s)),
            B.date(s.good, null, s.late ? 'bk-late' : null), B.cell('bk-runs', undefined, undefined, B.strip(s.days, null, dayTip)),
            el('td', 'bk-what ' + (bad ? 'bad' : s.state === 'warn' ? 'warn' : ''), ...s.why ? [s.job && B.raw('span', null, `${s.job}: `), el('span', null, s.why)].filter(Boolean) : [B.none()]), el('td', 'live-actions', play, more));
        return tr;
    }
    const dayTip = m => [`${B.dayOf(m.start)}: ${B.say(B.Results[m.tone]?.[1] ?? 'Unbekannt')}`, B.say(m.why)].filter(Boolean).join('\n');
    const jobPlace = j => () => { const a = B.raw('a', 'plain', j.server.name); a.href = home(j.server.id); return el('small', 'muted bk-under', a, B.raw('span', null, ` · ${j.product}`)); };
    const jobRow = j => B.row(j, ctxOf(j.server), jobPlace(j));
    function missingRow(s, picks) {
        const tr = el('tr', s.reason ? 'bk-hidden' : null), more = B.wire(tr, s.name, () => missingMenu(s)), seen = s.lastSeen ? new Date(s.lastSeen).getTime() : null;
        const a = B.raw('a', 'plain', s.name); a.href = `/devices/${s.id}`;
        const why = s.reason ? el('td', 'bk-what', el('span', null, 'Braucht keins'), ': ', B.raw('span', null, s.reason), B.under(s.by && `${s.by}, ${B.when(new Date(s.atUtc).getTime())}`)) : el('td', 'bk-what', s.why);
        tr.append(s.change ? picks.cell(s.id, s.name, s) : picks.cell(), B.cell('host', s.name, s.name, el('span', 'map-dot mta-dot' + (s.online ? ' on' : '')), ' ', el('strong', null, a)), el('td', 'nowrap', s.customer ? B.raw('span', null, s.customer) : B.none(), s.site && B.raw('small', 'muted bk-under', s.site)), why,
            el('td', null, s.system ? B.raw('span', null, s.system) : B.none()), s.online ? B.cell('nowrap', Date.now(), window.bastionSay('Online'), 'Online') : B.date(seen), el('td', 'live-actions', s.change && (s.reason ? button('Wieder anzeigen', 'secondary small', () => exempt([s], null)) : button('Braucht keins …', 'secondary small', () => ask([s]))), more));
        return tr;
    }

    const VmState = { gone: ['bad', 'Nicht mehr gesichert'], none: ['warn', 'Ohne Backup'], new: ['info', 'Noch kein Lauf'], unknown: ['outline', 'Unbekannt'], ok: ['ok', 'Gesichert'] };
    function vmRow(v, picks) {
        const tr = el('tr', v.reason ? 'bk-hidden' : null), more = B.wire(tr, v.name, () => vmMenu(v)), [cls, label] = VmState[v.state];
        const name = B.raw('a', 'plain', v.name), host = B.raw('a', 'plain', v.host); name.href = v.deviceId ? `/devices/${v.deviceId}` : v.hostUrl; host.href = v.hostUrl;
        const dot = el('span', 'map-dot mta-dot' + (v.running ? ' on' : '')); dot.dataset.tip = v.running ? 'Eingeschaltet' : 'Ausgeschaltet';
        const badge = el('td', 'nowrap', v.reason ? B.badge('outline', 'Braucht keins') : B.badge(cls, label)); badge.dataset.filter = window.bastionSay(v.reason ? 'Braucht keins' : label);
        const why = v.reason ? el('td', 'bk-what', B.raw('span', null, v.reason), B.under(v.reasonBy && `${v.reasonBy}, ${B.when(new Date(v.reasonAt).getTime())}`))
            : el('td', 'bk-what ' + (v.state === 'gone' ? 'bad' : v.state === 'none' ? 'warn' : ''), el('span', null, v.why), v.by && B.raw('small', 'muted bk-under', v.by));
        tr.append(v.change ? picks.cell(v.key, v.name, v) : picks.cell(), B.cell('host', v.name, v.name, dot, ' ', el('strong', null, name), el('small', 'muted bk-under', v.type)), badge,
            B.cell('host', v.host, v.host, host, B.raw('small', 'muted bk-under', v.program)), el('td', 'nowrap', v.customer ? B.raw('span', null, v.customer) : B.none()), why, B.date(v.good, null, v.state === 'gone' ? 'bk-late' : null),
            el('td', 'live-actions', v.change && (v.reason ? button('Wieder anzeigen', 'secondary small', () => exempt([v], null)) : vmOpen(v) ? button('Braucht keins', 'secondary small', () => ask([v])) : null), more));
        return tr;
    }

    // ---------------- Menüs ----------------
    const open = (s, url) => [{ key: 'open', icon: Icon.go, label: 'Backups des Geräts öffnen', run: () => { location.href = url; } }, { key: 'tab', icon: Icon.tab, label: 'In neuem Tab öffnen', run: () => window.open(url, '_blank', 'noopener') }];
    function serverMenu(s) {
        const failed = s.jobs.filter(j => j.state === 'bad' && !j.on), off = !s.start ? 'Dafür fehlt dir das Recht.' : startable(s), worst = s.jobs.find(j => j.title === s.job && j.marks?.length), last = worst?.marks.findLast(m => m.tone === 'bad' || m.tone === 'warn');
        return [...open(s, home(s.id)),
            failed.length && { group: 1, key: 'failed', icon: Icon.play, label: 'Fehlgeschlagene starten …', off, run: () => startMany([s]) },
            { group: 1, key: 'start', icon: Icon.play, label: 'Jobs starten …', off, run: () => startMany([s], true) },
            { group: 1, key: 'live', icon: Icon.live, label: 'Live abfragen', off: s.online ? '' : B.Offline, run: () => refresh([s]) },
            last && { group: 2, key: 'error', icon: Icon.warn, label: 'Letzten Fehler ansehen', run: () => B.details({ title: worst.title, product: worst.product, start: last.start, id: worst.id }, B.hostOf(worst, ctxOf(s)), ctxOf(s), worst) },
            { group: 2, key: 'runs', icon: Icon.list, label: 'Letzte Läufe', run: () => { location.href = runsOf(s.id); } },
            s.why && { group: 2, key: 'copy', icon: Icon.copy, label: 'Meldung kopieren', run: () => window.bastionDom.copy([s.name, [s.job, B.say(s.why)].filter(Boolean).join(': '), worst?.note !== s.why && worst?.note].filter(Boolean).join('\n')) },
        ].filter(Boolean);
    }
    function missingMenu(s) {
        return [{ key: 'open', icon: Icon.go, label: 'Gerät öffnen', run: () => { location.href = `/devices/${s.id}`; } }, { key: 'tab', icon: Icon.tab, label: 'In neuem Tab öffnen', run: () => window.open(`/devices/${s.id}`, '_blank', 'noopener') },
            { group: 1, key: 'live', icon: Icon.live, label: 'Live abfragen', off: s.online ? '' : B.Offline, run: () => refresh([s]) },
            root.dataset.exempt === '1' && { group: 2, key: 'exempt', icon: s.reason ? Icon.live : Icon.off, label: s.reason ? 'Wieder anzeigen' : 'Braucht keins …', off: s.change ? '' : 'Dafür fehlt dir das Recht.', run: () => s.reason ? exempt([s], null) : ask([s]) },
            s.reason && { group: 2, key: 'reason', icon: Edit, label: 'Grund ändern …', off: s.change ? '' : 'Dafür fehlt dir das Recht.', run: () => ask([s]) }].filter(Boolean);
    }

    function vmMenu(v) {
        const go = (key, label, url) => ({ key, icon: Icon.go, label, run: () => { location.href = url; } });
        return [go('host', 'Host öffnen', v.hostUrl), v.deviceId && go('open', 'Gerät öffnen', `/devices/${v.deviceId}`), v.deviceId && go('backup', 'Backups des Geräts öffnen', home(v.deviceId)),
            root.dataset.exempt === '1' && { group: 2, key: 'exempt', icon: v.reason ? Icon.live : Icon.off, label: v.reason ? 'Wieder anzeigen' : 'Braucht keins …', off: v.change ? '' : v.fromDevice ? 'Das steht am Gerät. Ändern kannst du es unter „Ohne Backup“.' : 'Dafür fehlt dir das Recht.', run: () => v.reason ? exempt([v], null) : ask([v]) },
            v.reason && !v.fromDevice && { group: 2, key: 'reason', icon: Edit, label: 'Grund ändern …', off: v.change ? '' : 'Dafür fehlt dir das Recht.', run: () => ask([v]) }].filter(Boolean);
    }

    // ---------------- Live abfragen ----------------
    /** Fragt Geräte direkt, höchstens vier auf einmal. */
    async function refresh(list) {
        const left = list.filter(s => s.online), total = left.length, failed = [];
        if (!total) { window.bastionToast('Keins dieser Geräte ist online.', 'info'); return; }
        let done = 0;
        asking++; live.disabled = true;
        const show = () => { stand.className = 'status busy'; stand.textContent = window.bastionSay(total === 1 ? 'Gerät wird abgefragt …' : `${done} von ${total} abgefragt …`); };
        show();
        await Promise.all([0, 1, 2, 3].map(async () => {
            let s;
            while ((s = left.shift())) {
                let r; try { r = await call(`/devices/${s.id}?handler=Backups&refresh=true`); } catch (e) { r = { ok: false, message: e.message }; }
                if (!r.ok) failed.push(`${s.name}: ${window.bastionSay(r.message)}`);
                done++; show();
            }
        }));
        asking--;
        await load(); showStand();
        if (failed.length) window.bastionToast(failed.slice(0, 5).join('\n') + (failed.length > 5 ? '\n' + window.bastionSay(`und ${failed.length - 5} weitere`) : ''), 'error', 12000);
        else window.bastionToast(total === 1 ? 'Der Stand ist neu.' : `${total} Geräte abgefragt, der Stand ist neu.`, 'ok');
    }
    live.addEventListener('click', () => refresh(view === 'none' ? wantedMissing() : view === 'jobs' ? [...new Set(wantedJobs().map(j => j.server))] : wantedServers()));

    // ---------------- Mehrere starten ----------------
    /** Warum sich an diesem Server gerade nichts starten lässt. */
    function startable(s) {
        const ctx = ctxOf(s), why = s.jobs.filter(j => !j.on && !j.running && j.type !== 'prune').map(j => B.locked(j, ctx));
        return why.includes('') ? '' : why.find(Boolean) || (s.online ? 'Hier gibt es keinen Job zum Starten.' : B.Offline);
    }
    /** pick = der Benutzer wählt selbst aus allen Jobs, sonst gilt es für alle fehlgeschlagenen. */
    function startMany(servers, pick = false) {
        const rows = servers.flatMap(s => s.jobs.filter(j => !j.on && !j.fault && (pick ? j.state !== 'off' || j.modes : j.state === 'bad')).map(j => {
            const why = j.running ? 'Der Job läuft gerade.' : j.type === 'prune' ? 'Aufräumen startest du einzeln, damit du vorher siehst, was gelöscht wird.' : B.locked(j, ctxOf(s));
            return { s, j, why: why ?? 'Dafür fehlt dir das Recht.', some: j.state === 'bad' ? B.only(j) : null, on: pick ? j.state === 'bad' || j.state === 'old' : true };
        }));
        if (!rows.length) { window.bastionToast('Bei dieser Auswahl ist kein Job fehlgeschlagen.', 'info'); return; }
        const w = B.dialog(pick ? `Jobs auf ${servers[0].name} starten` : 'Fehlgeschlagene Jobs noch einmal starten?', 'wide'), box = el('ul', 'bk-list');
        for (const r of rows) {
            const text = el('span', null, B.raw('strong', null, r.j.title), r.some && el('span', null, ', nur '), r.some && B.raw('span', null, r.some.map(g => g.name).join(', ')), el('small', 'muted', B.raw('span', null, `${pick ? '' : r.s.name + ' · '}${r.j.product}`), r.why && ' · ', r.why && el('span', null, r.why)));
            if (r.why) { box.append(el('li', 'off', B.badge('outline', 'Geht nicht'), text)); continue; }
            r.box = el('input'); r.box.type = 'checkbox'; r.box.checked = r.on; r.box.addEventListener('change', sync);
            box.append(el('li', null, el('label', null, r.box, text)));
        }
        const chosen = () => rows.filter(r => r.box?.checked);
        function sync() { const n = chosen().length; w.ok.disabled = !n; w.ok.textContent = n ? n === 1 ? '1 Job starten' : `${n} Jobs starten` : 'Starten'; }
        w.content.append(...[!pick && el('p', 'muted', `Ausgewählt: ${B.count(servers.length, 'Server', 'Server')}, ${B.count(rows.length, 'fehlgeschlagener Job', 'fehlgeschlagene Jobs')}`), box, notice('info-box', 'Die Sicherungen laufen sofort los und können Server und Netz spürbar auslasten.')].filter(Boolean));
        sync();
        w.ok.addEventListener('click', async () => {
            const list = chosen(), failed = [], byHost = new Map();
            for (const r of list) { if (!byHost.has(r.s.id)) byHost.set(r.s.id, []); byHost.get(r.s.id).push(r); }
            w.ok.disabled = true; w.ok.textContent = 'Wird gestartet …';
            // Je Gerät nacheinander, die Geräte zugleich.
            await Promise.all([...byHost.values()].map(async mine => {
                for (const { s, j, some } of mine) {
                    const modes = j.modes.split(' '), r = await send({ id: s.id }, Area, 'start', B.order(j, { mode: modes.includes('normal') ? 'normal' : modes[0], only: some?.map(g => g.id).join(',') ?? null }), { quiet: true });
                    if (!r.ok) failed.push(`${s.name}, ${j.title}: ${window.bastionSay(r.message)}`);
                }
            }));
            w.d.close();
            const good = list.length - failed.length;
            if (good) window.bastionToast(good === 1 ? '1 Job gestartet.' : `${good} Jobs gestartet.`, 'ok');
            if (failed.length) window.bastionToast(failed.slice(0, 5).join('\n') + (failed.length > 5 ? '\n' + window.bastionSay(`und ${failed.length - 5} weitere`) : ''), 'error', 12000);
            after(byHost.keys());
        });
    }

    // ---------------- Braucht keins ----------------
    async function exempt(list, reason) {
        const r = await (list[0].key ? call('?handler=ExemptVms', { keys: list.map(v => v.key).join(','), reason: reason ?? '' }) : call('?handler=Exempt', { ids: list.map(s => s.id).join(','), reason: reason ?? '' })).catch(e => ({ ok: false, message: e.message }));
        window.bastionToast(r.message, r.ok ? 'ok' : 'error');
        if (r.ok) await load();
        return r.ok;
    }
    function ask(list) {
        const w = window.bastionDialog(list.length === 1 ? `${list[0].name} braucht kein Backup` : list[0].key ? `${list.length} VMs brauchen kein Backup` : `${list.length} Server brauchen kein Backup`), why = input(list.length === 1 ? list[0].reason ?? '' : '', { max: 300, placeholder: 'Zum Beispiel: Testserver ohne eigene Daten' });
        w.content.append(field('Grund', why), notice('info-box', list[0].key ? 'Die VM verschwindet aus der Liste. Über „Ausgeblendete zeigen“ holst du sie jederzeit zurück.' : 'Der Server verschwindet aus der Liste. Über „Ausgeblendete zeigen“ holst du ihn jederzeit zurück.'));
        w.ok.textContent = 'Ausblenden'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async e => {
            e.preventDefault();
            if (!why.value.trim()) { window.bastionToast('Bitte einen Grund angeben, damit später klar ist, warum.', 'error'); why.focus(); return; }
            w.ok.disabled = true;
            if (await exempt(list, why.value.trim())) w.d.close(); else w.ok.disabled = false;
        });
    }

    const lists = {
        servers: list(panes.servers, {
            items: wantedServers, row: serverRow, key: 'backups-servers', none: () => data.servers.length ? 'Nichts passt zum Filter.' : 'Noch kein Server mit einem bekannten Backup-Programm.',
            bulk: { one: 'Server', many: 'Server', actions: [...root.dataset.start === '1' ? [{ label: 'Fehlgeschlagene starten …', when: l => l.some(s => s.counts.bad), run: l => startMany(l) }] : [], { label: 'Live abfragen', run: l => refresh(l) }] },
        }),
        jobs: list(panes.jobs, { items: wantedJobs, row: jobRow, key: 'backups-jobs', none: () => 'Nichts passt zum Filter.' }),
        none: list(panes.none, {
            items: wantedMissing, row: missingRow, key: 'backups-missing', none: () => data.missing.some(s => !s.reason) ? 'Nichts passt zum Filter.' : 'Alle Server haben eine Sicherung.',
            bulk: { one: 'Server', many: 'Server', actions: root.dataset.exempt === '1' ? [{ label: 'Braucht keins …', when: l => l.every(s => !s.reason), run: l => ask(l) }, { label: 'Wieder anzeigen', when: l => l.every(s => s.reason), run: l => exempt(l, null) }] : [] },
        }),
    };

    lists.vms = list(panes.vms, {
        items: wantedVms, row: vmRow, key: 'backups-vms', none: () => data.vms.length ? 'Nichts passt zum Filter.' : 'Noch kein Host mit VMs bekannt.',
        bulk: { one: 'VM', many: 'VMs', actions: root.dataset.exempt === '1' ? [{ label: 'Braucht keins …', when: l => l.every(v => !v.reason), run: l => ask(l) }, { label: 'Wieder anzeigen', when: l => l.every(v => v.reason), run: l => exempt(l, null) }] : [] },
    });

    // ---------------- Kopf ----------------
    function draw() {
        if (!data) return;
        const seen = data.servers.filter(s => kind(s)), open = data.vms.filter(vmOpen).length, missing = data.missing.filter(s => !s.reason).length, unit = filters.device.value === 'server' ? 'Server' : 'Geräte';
        for (const t of tiles) {
            const key = t.dataset.bkTile;
            t.querySelector('b').textContent = key === 'none' ? missing : key === 'vms' ? open : seen.filter(s => inTile(s, key)).length;
            t.querySelector('small').textContent = key === 'none' ? 'Server' : key === 'vms' ? 'VMs' : unit;
            t.setAttribute('aria-pressed', key === 'none' || key === 'vms' ? view === key : view !== 'none' && view !== 'vms' && filters.state.value === key);
        }
        const put = (i, n, cls = '') => { const b = links[i].querySelector('.count-badge'); b.textContent = n; b.hidden = !n; b.className = 'count-badge ' + cls; };
        put(0, seen.length); put(1, jobsOf().length); put(2, missing, 'warn'); put(3, open, 'warn');
        hidden.hidden = !(view === 'none' ? data.missing : view === 'vms' ? data.vms : []).some(s => s.reason);
        for (const f of ['program', 'state', 'device']) boxOf(f).hidden = view === 'none' || view === 'vms';
        boxOf('vm').hidden = view !== 'vms'; live.hidden = view === 'vms';
        lists[view].draw(); showStand();
    }
    const boxOf = f => filters[f].closest('.pk-field, .asg-combo') ?? filters[f];
    function showStand() {
        if (asking || !data) return;
        const at = Math.max(0, ...data.servers.map(s => s.at ? new Date(s.at).getTime() : 0));
        stand.className = 'status'; stand.textContent = window.bastionSay(at ? `Neuester Stand: ${B.when(at)}` : 'Noch kein Stand'); live.disabled = false;
    }
    function show(next, push) {
        view = next;
        for (const a of links) { const on = a.dataset.bkView === view; a.classList.toggle('active', on); if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
        for (const [key, pane] of Object.entries(panes)) pane.hidden = key !== view;
        search.placeholder = window.bastionSay(view === 'jobs' ? 'Job, Server oder Meldung suchen …' : view === 'none' ? 'Server oder Kunde suchen …' : view === 'vms' ? 'VM, Host oder Kunde suchen …' : 'Server, Kunde, Job oder Meldung suchen …');
        if (push) history.replaceState(history.state, '', links.find(a => a.dataset.bkView === view).href);
        draw(); dispatchEvent(new Event('resize'));
    }
    const again = () => { draw(); lists[view].again(); };
    for (const a of links) a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey || e.button) return; e.preventDefault(); show(a.dataset.bkView, true); });
    for (const t of tiles) t.addEventListener('click', () => {
        const key = t.dataset.bkTile;
        if (key === 'none' || key === 'vms') { show(view === key ? 'servers' : key, true); return; }
        const same = filters.state.value === key && view !== 'none' && view !== 'vms';
        filters.state.value = same ? '' : key;
        filters.state.dispatchEvent(new Event('change', { bubbles: true }));
        if (view === 'none' || view === 'vms') show('servers', true);
    });
    search.addEventListener('input', again); hidden.querySelector('input').addEventListener('change', again);
    for (const s of Object.values(filters)) s.addEventListener('change', again);

    // ---------------- Fortschritt ----------------
    /** Fragt nur Geräte, auf denen etwas läuft oder gerade gestartet wurde. */
    async function watch() {
        clearTimeout(timer); timer = setTimeout(watch, 30000);
        if (data && !document.hidden && !asking && !document.querySelector('dialog[open]')) {
            const busy = data.servers.filter(s => s.online && (touched.has(s.id) || s.jobs.some(j => j.running && !j.on)));
            let changed = false, ended = false;
            await Promise.all(busy.slice(0, 20).map(async s => {
                const now = await B.ask(s.id);
                if (!now) return;
                const r = B.apply(s.jobs.filter(j => !j.on), now);
                changed ||= r.changed;
                // Ist etwas fertig, holt Bastion den neuen Stand gleich vom Gerät.
                if (s.jobs.some(j => j.running && !j.on)) touched.delete(s.id);
                if (r.ended || touched.has(s.id) && wait === 1) { ended = true; touched.delete(s.id); await call(`/devices/${s.id}?handler=Backups&refresh=true`).catch(() => null); }
            }));
            if (ended) await load(true); else if (changed && !window.bastionFresh.busy()) draw();
        }
        if (wait) wait--;
        clearTimeout(timer); timer = setTimeout(watch, wait || data?.servers.some(s => s.state === 'run') ? 5000 : 30000);
    }

    show(view); load().then(watch);
    window.bastionFresh.every(() => load(true));
})();
