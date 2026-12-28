// Ausstehende Software-Updates (ab 0.42.0): links Programme, rechts betroffene Geräte mit „Aktualisieren“.
(() => {
    const root = document.querySelector('[data-swu]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    let programs = JSON.parse(document.getElementById('swu-data').textContent || '[]');
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const single = root.dataset.state === 'customer';
    const StateKey = 'bastion.swu.state' + (single ? '.' + location.pathname : '');
    let state = { customer: '', q: '', source: '', online: false, selected: '' };
    try { Object.assign(state, JSON.parse(sessionStorage.getItem(StateKey) || '{}')); } catch { }
    const checked = new Set();
    const runs = state.runs = state.runs || {}; // laufende und fertige Aktualisierungen je Paket (ab 0.58.0)
    const Final = ['ok', 'failed'];
    const el = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; };
    const save = () => { try { sessionStorage.setItem(StateKey, JSON.stringify(state, (k, v) => k === 'output' ? undefined : v)); } catch { } };

    const visibleDevices = p => p.devices.filter(d => window.bastionPick.has(state.customer, d.customerId || '') && (!state.online || d.online));
    const customersOf = list => new Set(list.map(d => d.customerId).filter(Boolean)).size;

    function renderList() {
        const list = $('[data-swu-list]');
        list.textContent = '';
        const q = state.q.trim().toLowerCase();
        const rows = programs
            .filter(p => window.bastionPick.has(state.source, p.kind) && (!q || p.name.toLowerCase().includes(q) || p.id.toLowerCase().includes(q)))
            .map(p => ({ p, devs: visibleDevices(p) }))
            .filter(x => x.devs.length > 0 || runs[x.p.package])
            .sort((a, b) => b.devs.length - a.devs.length || a.p.name.localeCompare(b.p.name, bastionLang.numbers));
        for (const { p, devs } of rows) {
            const b = el('button', 'swu-item' + (p.package === state.selected ? ' active' : ''));
            b.type = 'button'; b.setAttribute('role', 'option'); b.setAttribute('aria-selected', p.package === state.selected);
            b.append(el('span', 'swu-name', p.name), el('span', 'swu-id mono', p.id));
            const meta = el('span', 'swu-meta');
            meta.append(el('span', 'badge swu-src', p.source.toUpperCase()),
                el('span', 'muted', `${devs.length} ${devs.length === 1 ? 'Gerät' : 'Geräte'}` + (single ? '' : ` · ${customersOf(devs)} ${customersOf(devs) === 1 ? 'Kunde' : 'Kunden'}`)));
            const run = runs[p.package];
            if (run) { const c = counts(run); meta.append(el('span', 'badge swu-run ' + (c.done < c.total ? 'info' : c.failed ? 'bad' : 'ok'), `${c.done} / ${c.total}`)); }
            b.append(meta);
            b.addEventListener('click', () => { state.selected = p.package; if (runs[p.package]) runs[p.package].hidden = false; checked.clear(); window.bastionFilter.url.write({}); save(); renderList(); renderMain(); });
            window.bastionRowMenu(b, () => [{ label: 'Betroffene Geräte anzeigen', icon: 'M3 4h18v12H3zM8 20h8M12 16v4', run: () => b.click() },
                { label: 'Name kopieren', icon: 'M9 9h11v11H9zM5 15H4V4h11v1', run: () => window.bastionDom.copy(p.name) }, { label: 'Paket-ID kopieren', icon: 'M9 9h11v11H9zM5 15H4V4h11v1', run: () => window.bastionDom.copy(p.id) }], p.name);
            list.append(b);
        }
        if (!rows.length) list.append(el('p', 'muted swu-none', programs.length ? 'Keine Treffer für diese Filter.' : 'Keine ausstehenden Software-Updates. Die Geräte suchen alle 12 Stunden und melden das Ergebnis gleich danach.'));
    }

    /** Neuer Stand vom Server: Haken und laufende Aktualisierungen bleiben. */
    bastionFresh.data('#swu-data', list => {
        const pick = () => JSON.stringify(programs.find(p => p.package === state.selected)), before = pick(), run = runs[state.selected];
        // Was hier noch läuft oder gerade fertig wurde, behält seinen Eintrag, bis jemand zurückgeht.
        programs = [...(list || []), ...programs.filter(p => runs[p.package] && !list?.some(x => x.package === p.package))];
        renderList();
        if (pick() !== before && (!run || run.hidden)) renderMain();
    });

    function renderMain() {
        const main = $('[data-swu-main]');
        main.textContent = '';
        const p = programs.find(x => x.package === state.selected);
        if (p && runs[p.package] && !runs[p.package].hidden) { renderRun(main, p, runs[p.package]); return; }
        const devs = p ? visibleDevices(p) : [];
        if (!p || !devs.length) { main.append(el('p', 'muted swu-empty', 'Software links auswählen, um die betroffenen Geräte zu sehen.')); return; }
        const head = el('div', 'swu-head');
        const title = el('div');
        title.append(el('h2', null, p.name));
        const sub = el('div', 'muted fine');
        sub.append(el('span', 'mono', p.id), document.createTextNode(` · ${p.source} · ${devs.length} ${devs.length === 1 ? 'Gerät' : 'Geräte'}`));
        title.append(sub);
        const run = el('button', 'button'), again = el('button', 'button secondary', 'Neu installieren …'); run.type = again.type = 'button';
        const Again = window.bastionReinstall, canAgain = Again.can(p.package);
        const acts = el('div', 'swu-acts'); acts.append(...(canAgain ? [again] : []), run);
        head.append(title, acts);
        main.append(head);

        const installable = devs.filter(d => d.canInstall);
        const wrap = el('div', 'table-scroll');
        const table = el('table', 'devices live-table');
        table.dataset.filterKey = 'f'; table.dataset.cols = 'software-devices';
        const thead = el('thead'); const hr = el('tr');
        const all = el('input'); all.type = 'checkbox'; all.setAttribute('aria-label', 'Alle auswählbaren Geräte wählen');
        const th0 = el('th', 'sel'); th0.append(all); hr.append(th0);
        for (const t of ['Gerät', ...(single ? [] : ['Kunde']), 'Standort', 'Installiert', 'Verfügbar', 'Status']) hr.append(el('th', null, t));
        thead.append(hr); table.append(thead);
        const tbody = el('tbody');
        const boxes = [];
        for (const d of devs) {
            const tr = el('tr'); tr.dataset.href = '/devices/' + d.id + '?tab=software';
            const td0 = el('td', 'sel');
            const cb = el('input'); cb.type = 'checkbox'; cb.disabled = !d.canInstall; cb.checked = checked.has(d.id);
            cb.setAttribute('aria-label', d.name + ' auswählen');
            if (!d.canInstall) cb.title = 'Keine Berechtigung zum Installieren'; else if (!d.online) cb.title = 'Gerät ist offline, das Update wird vorgemerkt';
            cb.addEventListener('change', () => { cb.checked ? checked.add(d.id) : checked.delete(d.id); sync(); });
            td0.append(cb); boxes.push([cb, d]);
            const host = el('td', 'host'); const a = el('a', null, d.name); a.href = '/devices/' + d.id; host.append(a);
            const status = el('td'); status.append(el('span', 'status ' + (d.online ? 'online' : 'offline'), d.online ? 'Online' : 'Offline'));
            tr.append(td0, host, ...(single ? [] : [el('td', null, d.customer || 'Nicht zugeordnet')]), el('td', 'muted', d.site || '–'),
                el('td', 'mono fine', d.version || '–'), el('td', 'mono fine swu-new', d.available), status);
            tbody.append(tr);
        }
        table.append(tbody); wrap.append(table); main.append(wrap);
        if (!installable.length) main.append(el('p', 'muted fine swu-note', 'Aktualisieren geht nur auf Geräten, für die du „Software installieren“ darfst.'));

        // Was der Filter in den Spaltenköpfen ausblendet, zählt nicht mit.
        const shown = () => boxes.filter(([cb]) => !cb.disabled && !cb.closest('tr').classList.contains('cf-out'));
        table.addEventListener('bastion:filter', () => sync());
        function sync() {
            const n = installable.filter(d => checked.has(d.id)).length;
            run.textContent = n ? `${n} ${n === 1 ? 'Gerät' : 'Geräte'} aktualisieren` : 'Geräte auswählen';
            run.disabled = again.disabled = n === 0;
            const free = shown().length;
            all.checked = n > 0 && n === free; all.indeterminate = n > 0 && n < free;
            all.disabled = free === 0;
        }
        all.addEventListener('change', () => {
            for (const [cb, d] of shown()) { all.checked ? checked.add(d.id) : checked.delete(d.id); cb.checked = all.checked; }
            sync();
        });
        again.addEventListener('click', async () => {
            const list = installable.filter(d => checked.has(d.id));
            const done = await Again.open(list.map(d => ({ agent: d.id, device: d.name, package: p.package, name: p.name })), { from: 'updates' });
            if (!done) return;
            checked.clear();
            track(done.filter(x => !x.queued).map(x => ({ id: x.agent, name: x.device, ok: x.ok, message: x.message, job: x.job })));
        });
        /** Zeigt statt der Auswahl den Fortschritt auf den Geräten. */
        function track(list) {
            if (!list.length) { renderMain(); return; }
            const versions = [...new Set(devs.filter(d => list.some(x => x.id === d.id)).map(d => d.available))];
            runs[p.package] = {
                version: versions.length === 1 ? versions[0] : '',
                devices: list.map(x => ({ id: x.id, name: x.name, customer: devs.find(d => d.id === x.id)?.customer || '', job: x.job || '', status: x.ok ? 'queued' : 'failed', message: x.ok ? '' : x.message, since: Date.now() }))
            };
            save(); renderList(); renderMain(); poll();
        }
        run.addEventListener('click', async () => {
            const ids = installable.filter(d => checked.has(d.id)).map(d => d.id);
            if (!ids.length) return;
            if (!await window.bastionConfirm(`„${p.name}“ auf ${ids.length} ${ids.length === 1 ? 'Gerät' : 'Geräten'} auf die neueste Version aktualisieren?`, { ok: 'Aktualisieren' })) return;
            run.disabled = true;
            try {
                const r = await fetch('/software-updates?handler=Upgrade', {
                    method: 'POST', headers: { RequestVerificationToken: token },
                    body: new URLSearchParams({ package: p.package, name: p.name, ids: ids.join(',') })
                });
                if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
                const res = await r.json();
                if (res.denied) window.bastionToast(`${res.denied} ${res.denied === 1 ? 'Gerät' : 'Geräte'} übersprungen (keine Berechtigung).`, 'warn');
                if (res.waiting) window.bastionToast(`${res.waiting} ${res.waiting === 1 ? 'Gerät ist' : 'Geräte sind'} offline, das Update ist dort vorgemerkt.`, 'info', 7000);
                checked.clear();
                if (res.runs.length) { track(res.runs); return; }
                for (const [cb] of boxes) cb.checked = false;
            } catch (e) {
                window.bastionToast(e.message || 'Aktualisierung fehlgeschlagen.', 'error');
            }
            sync();
        });
        sync();
    }

    // ---- Fortschritt (ab 0.58.0): Balken über alle Geräte, darunter je Gerät Status und Konsolenausgabe ----
    const StatusText = { queued: 'Wartet', running: 'Läuft', ok: 'Erfolgreich', failed: 'Fehlgeschlagen', offline: 'Nicht erreichbar', unknown: 'Keine Rückmeldung' };
    const StatusStyle = { queued: '', running: 'info', ok: 'ok', failed: 'bad', offline: 'warn', unknown: 'warn' };
    const ended = d => Final.includes(d.status) || d.lost;
    const counts = run => ({ total: run.devices.length, done: run.devices.filter(ended).length, ok: run.devices.filter(d => d.status === 'ok').length, failed: run.devices.filter(d => ended(d) && d.status !== 'ok').length });

    function renderRun(main, p, run) {
        const head = el('div', 'swu-run-head'), badges = el('div', 'swu-run-badges');
        head.append(el('h2', null, p.name));
        badges.append(el('span', 'badge brand', p.source.toUpperCase()));
        if (run.version) badges.append(el('span', 'badge outline mono', run.version));
        const id = el('span', 'swu-run-id'), copy = el('button', 'copy-mini');
        copy.type = 'button'; copy.setAttribute('aria-label', 'Paket-ID kopieren'); copy.dataset.tip = 'Kopieren';
        copy.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 9h11v11H9zM5 15H4V4h11v1"/></svg>';
        copy.addEventListener('click', async () => {
            try { await navigator.clipboard.writeText(p.id); window.bastionToast('Kopiert.', 'ok'); } catch { window.bastionToast('Kopieren geht nur über HTTPS.', 'error'); }
        });
        id.append(el('span', 'muted', 'Paket-ID'), el('span', 'mono', p.id), copy);
        badges.append(id); head.append(badges);
        const line = el('div', 'swu-run-line'), bar = el('div', 'swu-bar');
        line.append(el('strong', null, ''), el('span', 'mono', ''));
        bar.setAttribute('role', 'progressbar'); bar.setAttribute('aria-label', 'Fortschritt der Aktualisierung');
        bar.append(el('span', 'ok'), el('span', 'bad'));
        const list = el('div', 'swu-run-list');
        for (const d of run.devices) {
            const row = el('details', 'swu-run-row'); row.dataset.id = d.id;
            const sum = el('summary'), name = el('a', 'swu-run-name', d.name);
            name.href = '/devices/' + d.id + '?tab=software';
            sum.append(name, ...(single || !d.customer ? [] : [el('span', 'muted fine', d.customer)]), el('span', 'remote-spacer'), el('span', 'muted fine swu-run-time'), el('span', 'badge'));
            row.append(sum, el('div', 'apps-output'));
            sum.addEventListener('click', e => { if (!e.target.closest('a')) d.toggled = true; });
            list.append(row);
        }
        const foot = el('div', 'swu-run-foot'), back = el('button', 'button secondary', 'Zurück zur Auswahl');
        back.type = 'button'; foot.append(back);
        back.addEventListener('click', () => {
            const c = counts(run);
            if (c.done < c.total) run.hidden = true;
            else {
                // Aktualisierte Geräte gleich aus der Liste nehmen; das nächste Inventar bestätigt es.
                const ok = new Set(run.devices.filter(d => d.status === 'ok').map(d => d.id));
                p.devices = p.devices.filter(d => !ok.has(d.id));
                delete runs[p.package];
            }
            save(); renderList(); renderMain();
        });
        main.append(head, line, bar, list, foot);
        updateRun(run);
    }

    function updateRun(run) {
        const main = $('[data-swu-main]'), line = main.querySelector('.swu-run-line');
        if (!line) return;
        const c = counts(run), all = c.done === c.total, bar = main.querySelector('.swu-bar');
        line.firstChild.textContent = !all ? 'Wird aktualisiert …' : c.failed ? (c.ok ? 'Fertig, nicht überall erfolgreich' : 'Fehlgeschlagen') : 'Fertig';
        line.lastChild.textContent = `${c.done} / ${c.total}`;
        bar.classList.toggle('active', !all);
        bar.setAttribute('aria-valuemax', c.total); bar.setAttribute('aria-valuenow', c.done);
        bar.children[0].style.width = c.ok / c.total * 100 + '%'; bar.children[1].style.width = c.failed / c.total * 100 + '%';
        for (const d of run.devices) {
            const row = main.querySelector(`.swu-run-row[data-id="${d.id}"]`);
            const badge = row.querySelector('.badge');
            badge.className = 'badge ' + (StatusStyle[d.status] || ''); badge.textContent = StatusText[d.status] || d.status;
            row.querySelector('.swu-run-time').textContent = d.seconds != null ? (d.seconds < 60 ? `${d.seconds} s` : `${Math.floor(d.seconds / 60)} min ${d.seconds % 60} s`) : '';
            const empty = d.message || (d.status === 'queued' ? 'Wartet, bis das Gerät mit dem Auftrag beginnt …' : d.status === 'offline' ? 'Das Gerät ist gerade nicht erreichbar. Der Auftrag läuft dort weiter, das Ergebnis kommt nach dem Verbinden.' : d.status === 'unknown' ? 'Das Gerät kennt den Auftrag nicht mehr, vermutlich wurde der Agent neu gestartet.' : 'Noch keine Ausgabe.');
            window.bastionOutput.show(row.querySelector('.apps-output'), d.output, { running: d.status === 'running', empty });
            // Was gerade läuft oder fehlgeschlagen ist, zeigt die Ausgabe von selbst (ab 0.64.0). Danach gilt, was der Benutzer wählt.
            if (d.status === 'failed' && d.job && !row.querySelector('.ie-open')) { const box = el('div', 'ie-open'); box.append(window.bastionInstallError.button({ agent: d.id, job: d.job, wait: true }));
                const pkg = state.selected;
                if (window.bastionReinstall.can(pkg)) box.append(window.bastionReinstall.button([{ agent: d.id, device: d.name, package: pkg, name: programs.find(x => x.package === pkg)?.name || pkg }], { failed: true, from: 'updates', done: r => {
                    const x = r?.[0];
                    if (!x?.ok || x.queued) return;
                    Object.assign(d, { job: x.job || '', status: 'queued', message: '', output: undefined, seconds: undefined, since: Date.now(), lost: false, toggled: false });
                    box.remove(); save(); renderList(); updateRun(run); poll();
                } }));
                row.append(box); }
            if (!d.toggled) row.open = run.devices.length === 1 || d.status === 'running' || d.status === 'failed';
        }
    }

    let polling = false;
    async function poll() {
        if (polling) return;
        polling = true;
        try {
            for (;;) {
                const open = Object.entries(runs).filter(([, r]) => r.devices.some(d => !ended(d) || (Final.includes(d.status) && d.job && d.output === undefined)));
                if (!open.length) break;
                await Promise.all(open.map(([pkg, run]) => pollRun(pkg, run)));
                save();
                if (open.some(([, r]) => r.devices.some(d => !ended(d)))) await new Promise(ok => setTimeout(ok, 2000));
            }
        } finally { polling = false; }
    }
    async function pollRun(pkg, run) {
        const ask = run.devices.filter(d => !ended(d) || (Final.includes(d.status) && d.job && d.output === undefined));
        let list = [];
        try {
            const r = await fetch('/software-updates?' + new URLSearchParams({ handler: 'Progress', package: pkg, jobs: ask.map(d => d.id + ':' + d.job).join(',') }), { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (r.ok) list = await r.json();
        } catch { /* Nächster Versuch in zwei Sekunden */ }
        const before = counts(run);
        for (const d of ask) {
            const now = list.find(x => x.id === d.id);
            if (!now) { if (Final.includes(d.status)) d.output = ''; continue; }
            if (Final.includes(d.status) && !Final.includes(now.status)) { d.output = ''; continue; }
            // Der Auftrag taucht nicht auf: nach zwei Minuten aufgeben. Offline-Geräte bekommen eine Stunde.
            if (now.status !== 'unknown' && now.status !== 'offline') d.since = Date.now();
            else if (Date.now() - d.since > (now.status === 'unknown' ? 120000 : 3600000)) d.lost = true;
            if (now.status !== 'unknown' || d.lost) d.status = now.status;
            d.message = now.message || ''; d.output = now.output ?? (Final.includes(now.status) ? '' : d.output);
            if (now.startedUtc && now.status !== 'queued') d.seconds = Math.max(0, Math.round((Date.parse(now.finishedUtc || new Date()) - Date.parse(now.startedUtc)) / 1000));
        }
        const after = counts(run), p = programs.find(x => x.package === pkg);
        if (after.done !== before.done) {
            renderList();
            if (after.done === after.total) window.bastionToast(after.failed ? `${p?.name || pkg}: ${after.ok} von ${after.total} Geräten aktualisiert.` : `${p?.name || pkg} ist auf ${after.total === 1 ? 'dem Gerät' : `allen ${after.total} Geräten`} aktualisiert.`, after.failed ? 'error' : 'ok', 7000);
        }
        if (state.selected === pkg && !run.hidden) updateRun(run);
    }

    const cust = $('[data-swu-customer]'), search = $('[data-swu-search]'), source = $('[data-swu-source]'), online = $('[data-swu-online]');
    if (!cust) state.customer = '';
    if (cust) cust.value = state.customer;
    search.value = state.q; source.value = state.source; online.checked = state.online;
    cust?.addEventListener('change', () => { state.customer = cust.value; save(); renderList(); renderMain(); });
    source.addEventListener('change', () => { state.source = source.value; save(); renderList(); });
    search.addEventListener('input', () => { state.q = search.value; save(); renderList(); });
    online.addEventListener('change', () => { state.online = online.checked; save(); renderList(); renderMain(); });
    // Programme, die es nach dem Neuladen nicht mehr in der Liste gibt, sind überall aktuell.
    for (const key of Object.keys(runs)) if (!programs.some(p => p.package === key)) delete runs[key];
    renderList(); renderMain(); save(); poll();
})();
