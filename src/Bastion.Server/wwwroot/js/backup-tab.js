// Bastion RMM – Eintrag „Backup“ unter „Serverrollen“ (ab 0.102.0): alle Sicherungsaufträge des Geräts und ihre letzten Läufe. Bausteine in backup-kit.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-backups]');
    if (!root) return;
    const { el, button, call, input, select } = window.bastionDom, B = window.bastionBackups, { notice } = window.bastionAreas, $ = s => root.querySelector(s);
    const base = root.dataset.base, Ve = 'Proxmox VE', Server = 'Proxmox Backup Server';
    const panes = { jobs: $('[data-bk-pane="jobs"]'), runs: $('[data-bk-pane="runs"]') }, links = [...root.querySelectorAll('[data-bk-view]')], stand = $('[data-live-state]'), refresh = $('[data-live-refresh]'), line = $('[data-bk-note]');
    const asked = new URLSearchParams(location.search);
    let data = null, view = asked.get('view') === 'runs' ? 'runs' : 'jobs', runs = null, wait = 0, timer = 0, late = false;
    const cards = new Map(), can = new Set();
    const keyOf = j => j.on ? `${j.on.id}:${j.id}` : j.id ?? '';
    const ctx = { id: root.dataset.id, name: root.dataset.name, online: false, can: op => can.has('sys.backup:' + op), runs: showRuns, done: after };

    // ---------------- Laden ----------------
    let reading = false;
    async function load(live = false) {
        if (reading) return false;
        reading = true;
        if (live) { refresh.disabled = true; setStand('Gerät wird abgefragt …', 'busy'); }
        try {
            const r = await call(`${base}?handler=Backups${live ? '&refresh=true' : ''}`);
            if (live && !r.ok) window.bastionToast(r.message, 'error');
            if (!live && data && window.bastionFresh.busy()) return true;
            if (live || !window.bastionFresh.same('backups', r)) { data = r; ctx.online = r.online; can.clear(); r.can.forEach(c => can.add(c)); draw(); }
            return true;
        } catch (e) { if (live || !data) window.bastionToast(e.message, 'error'); setStand(e.message, 'offline'); return false; }
        finally { reading = false; if (data) { refresh.disabled = !data.online; showStand(); } }
    }
    const setStand = (text, cls) => { stand.textContent = window.bastionSay(text); stand.className = 'status' + (cls ? ' ' + cls : ''); };
    function showStand() {
        const at = data.at && new Date(data.at).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
        setStand(!at ? 'Noch kein Stand' : data.online ? data.live ? `Live, ${at}` : `Stand ${at}` : `Offline, Stand ${at}`, data.live && data.online ? 'online' : '');
    }
    /** Nach Starten, Abbrechen und Aufräumen öfter nachsehen, nach einer neuen Anmeldung gleich neu abfragen. */
    function after(id, op) { if (op === 'login') { load(true); return; } wait = 12; late = true; watch(); }

    // ---------------- Karten mit Aufträgen ----------------
    const slug = t => t.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
    /** Je Programm eine Karte. Am Backup Server stehen die Aufträge der Proxmox VE für sich, ihre Sicherungen laufen dort und landen hier. */
    function groups() {
        const list = [], fromVe = j => !!j.on || j.product === Server && (j.type === 'guest');
        for (const p of data.programs) {
            const own = data.jobs.filter(j => j.product === p.product && !fromVe(j));
            if (p.product === Server) {
                const sent = data.jobs.filter(fromVe);
                if (sent.length) list.push({ key: 'sent', title: 'Sicherungen von Proxmox VE', about: 'Laufen auf dem PVE-Server, landen hier', jobs: sent });
                if (own.length || p.fault) list.push({ key: slug(p.product), title: 'Aufgaben auf diesem Server', about: [version(p), p.about], jobs: own, program: p });
            } else if (p.product === Ve) list.push({ key: slug(p.product), title: 'Sicherungsjobs', about: ['Aus „Rechenzentrum → Sicherung“ in Proxmox VE', p.version && `Version ${p.version}`, p.about], jobs: own, program: p });
            else list.push({ key: slug(p.product), title: p.product, own: true, about: [p.version && `Version ${p.version}`, summary(own), p.about], jobs: own, program: p });
        }
        return list;
    }
    const version = p => p.version ? `${p.product} ${p.version}` : p.product;
    function summary(jobs) {
        const n = s => jobs.filter(j => j.state === s).length;
        return !jobs.length ? null : [B.count(jobs.length, 'Job', 'Jobs'), n('run') && `${n('run')} läuft`, n('bad') && `${n('bad')} fehlgeschlagen`, n('old') && `${n('old')} zu alt`, n('warn') && `${n('warn')} mit Warnung`].filter(Boolean).map(window.bastionSay).join(', ');
    }
    function makeCard(g) {
        const title = el('h2'), about = el('span', 'muted bk-about'), tools = el('span', 'bk-tools'), body = el('tbody'), table = el('table', 'devices live-table bk-table', el('thead', null, B.heads(B.Heads)), body), wrap = el('div', 'table-scroll', table), box = el('div', 'bk-in');
        const pick = select([['', 'Alle'], ...['bad', 'old', 'warn', 'run', 'ok', 'off'].map(s => [s, B.States[s][1]])], ''), find = input('', { type: 'search', placeholder: 'Job suchen …' });
        table.dataset.cols = 'backup-' + g.key; pick.className = 'select live-select'; pick.dataset.pick = ''; pick.setAttribute('aria-label', 'Status'); find.className = 'live-filter'; find.dataset.noDirty = '';
        const card = el('section', 'card', el('div', 'card-head live-head', title, about, el('span', 'remote-spacer'), tools, pick, find), box, wrap);
        let jobs = [];
        const hits = () => jobs.filter(j => window.bastionPick.has(pick.value, j.state) && window.bastionDom.finds([j.title, j.category, j.target, j.why, j.note].filter(Boolean).join(' '), find.value));
        const filter = window.bastionFilter.attach(table, { items: hits, row: j => B.row(j, ctx), change: () => drawRows() });
        const foot = window.bastionPaging.footerAfter(wrap, 'backup-jobs', () => drawRows()), again = () => { foot.reset(); drawRows(); };
        pick.addEventListener('change', again); find.addEventListener('input', again);
        function drawRows() {
            const list = foot.slice(filter.apply(hits()));
            body.replaceChildren(...list.map(j => B.row(j, ctx)));
            if (!list.length) { const td = el('td', 'empty-row', 'Nichts passt zum Filter.'); td.colSpan = B.Heads.length; body.append(el('tr', null, td)); }
        }
        return { card, table, set(next) {
            jobs = next.jobs; title.textContent = next.title; title.translate = !next.own;
            about.textContent = [next.about].flat().filter(Boolean).map(window.bastionSay).join(' · ');
            const few = jobs.length < 4, fault = next.program?.fault;
            pick.closest('.asg-combo, .pk-field, span')?.classList.toggle('bk-few', few); pick.classList.toggle('bk-few', few); find.hidden = few;
            wrap.hidden = !jobs.length;
            tools.replaceChildren(...[next.program?.product === 'Veeam Agent' && data.space && button('Platzwarnungen …', 'secondary small', space), next.program?.product.startsWith('NAKIVO') && !fault && can.has('sys.backup:login') && button('Anmeldung ändern …', 'secondary small', () => B.login(next.program.product, ctx))].filter(Boolean));
            box.replaceChildren(...fault ? [problem(next.program)] : []);
            filter.refresh(); drawRows();
        } };
    }
    function problem(p) {
        const help = B.helpBox(p.fault.help, 'bad'), kids = [help];
        if (p.fault.note && p.fault.note !== p.fault.help?.cause) kids.push(el('p', 'muted fine bk-lines', p.fault.note));
        const b = p.fault.kind === 'pwsh' && root.dataset.install === '1' ? button('PowerShell 7 holen', '', shell) : p.fault.kind === 'login' && can.has('sys.backup:login') ? button('Anmeldung hinterlegen …', '', () => B.login(p.product, ctx)) : null;
        if (b) { b.disabled = !data.online; kids.push(b); }
        return el('div', 'bk-stack', ...kids.filter(Boolean));
    }
    async function shell(b) {
        if (!await window.bastionConfirm(`PowerShell 7 auf ${ctx.name} installieren? Bastion holt es über winget von Microsoft. Ein Neustart ist nicht nötig.`, { ok: 'Installieren' })) return;
        b.disabled = true;
        let r; try { r = await call(`${base}?handler=Apps`, { op: 'appinstall', package: 'winget:Microsoft.PowerShell', name: 'PowerShell 7' }); } catch (e) { r = { ok: false, message: e.message }; }
        window.bastionToast(r.ok ? 'PowerShell 7 wird installiert. Klicke danach auf „Live abfragen“.' : r.message, r.ok ? 'ok' : 'error', 9000);
        b.disabled = r.ok;
    }
    function space() {
        const own = { ...ctx, can: op => can.has('sys.veeam:' + op) }, tone = r => r.quiet === 1 || r.percent != null && r.percent <= 1 ? 'warn' : '';
        const edit = window.bastionAreas.row('sys.veeam', data.space, { ...own, done: () => load() });
        window.bastionDetails('Platzwarnungen des Veeam Agent', [{ title: 'Wann Veeam selbst vor wenig Platz warnt', facts: [{ name: 'Sicherungsziel fast voll', value: data.space.target, badge: tone({ percent: data.space.percent }) }, { name: 'Wenig Platz auf einem gesicherten Laufwerk', value: data.space.disks, badge: tone({ quiet: data.space.quiet }) }, data.space.note && { name: 'Hinweis', value: data.space.note }].filter(f => f?.value) }], { device: { id: ctx.id, name: ctx.name, place: '' }, actions: edit });
    }

    function draw() {
        const list = groups();
        for (const [key, c] of [...cards]) if (!list.some(g => g.key === key)) { c.card.remove(); cards.delete(key); }
        for (const g of list) {
            const card = cards.get(g.key) ?? cards.set(g.key, makeCard(g)).get(g.key);
            if (panes.jobs.children[list.indexOf(g)] !== card.card) panes.jobs.insertBefore(card.card, panes.jobs.children[list.indexOf(g)] ?? null);
            card.set(g);
        }
        if (!list.length) panes.jobs.replaceChildren(notice('info-box', data.message || (data.at ? 'Gerade ist auf diesem Gerät kein Auftrag eingerichtet.' : 'Noch nichts gespeichert, kommt mit der nächsten Inventarisierung')));
        else for (const n of panes.jobs.querySelectorAll(':scope > .notice')) n.remove();
        line.hidden = data.online; line.replaceChildren(notice('warn-box', 'Das Gerät ist offline. Du siehst den letzten Stand, starten geht erst wieder, wenn es online ist.'));
        const bad = data.runs.filter(r => r.tone === 'bad' && Date.now() - r.start < 7 * 864e5).length;
        badge(0, data.jobs.length, ''); badge(1, bad, 'bad', 'Fehlgeschlagene Läufe der letzten 7 Tage');
        drawRuns(); showStand();
        if (!timer) watch(true);
    }
    function badge(i, n, cls, tip) { const b = links[i].querySelector('.count-badge'); b.textContent = n; b.hidden = !n; b.className = 'count-badge ' + cls; if (tip) b.dataset.tip = tip; }

    // ---------------- Letzte Läufe ----------------
    const RunHeads = ['Beginn', 'Job', 'Ergebnis', 'Dauer', 'Menge', 'Was los war', ''];
    function makeRuns() {
        const body = el('tbody'), table = el('table', 'devices live-table bk-table bk-runs-table', el('thead', null, B.heads(RunHeads)), body), wrap = el('div', 'table-scroll', table);
        const tone = select([['', 'Alle Ergebnisse'], ['bad', 'Fehlgeschlagen'], ['warn', 'Mit Warnung'], ['ok', 'Erfolgreich']], ''), find = input('', { type: 'search', placeholder: 'Job, Maschine oder Meldung suchen …' }), one = el('button', 'button secondary small'), more = el('span', 'muted bk-about', 'Bastion hebt sie bis zu 400 Tage auf');
        table.dataset.cols = 'backup-runs'; tone.className = 'select live-select'; tone.dataset.pick = ''; tone.setAttribute('aria-label', 'Ergebnis'); find.className = 'live-filter'; find.dataset.noDirty = ''; one.type = 'button'; one.hidden = true;
        let job = null;
        // Zwei Aufträge können gleich heißen, deshalb zählt zuerst die Kennung.
        const mine = r => !job || (keyOf(job) && (r.owner ?? r.id) ? keyOf(job) === (r.owner ?? r.id) || !job.on && job.id === r.id : (r.job ?? r.title) === job.title || r.title === job.title);
        const hits = () => data.runs.filter(r => mine(r) && window.bastionPick.has(tone.value, r.tone) && window.bastionDom.finds([r.title, r.job, r.mode, r.target, r.why, r.note, r.product].filter(Boolean).join(' '), find.value));
        const filter = window.bastionFilter.attach(table, { items: hits, row, change: () => again() }), foot = window.bastionPaging.footerAfter(wrap, 'backup-runs', () => drawRows()), again = () => { foot.reset(); drawRows(); };
        tone.addEventListener('change', again); find.addEventListener('input', again); one.addEventListener('click', () => { job = null; showJob(); again(); });
        const showJob = () => { one.hidden = !job; one.textContent = job ? `Nur „${job.title}“ ✕` : ''; one.dataset.tip = 'Wieder alle Läufe zeigen'; };
        const jobOf = r => data.jobs.find(j => keyOf(j) && keyOf(j) === (r.owner ?? r.id)) ?? data.jobs.find(j => !r.id && j.title === (r.job ?? r.title) && (j.product === r.product || j.on));
        function row(r) {
            const tr = el('tr'), j = jobOf(r), open = () => B.details(r, ctx, ctx, j), [cls, text] = B.Results[r.tone] ?? ['outline', r.state || 'Unbekannt'];
            const name = B.cell('bk-job', r.job ?? r.title, r.job ?? r.title, B.raw('strong', null, r.job ?? r.title), B.under([r.job ? r.title : null, r.mode].filter(Boolean).map(window.bastionSay).join(' · ')));
            const more = B.wire(tr, r.job ?? r.title, () => [
                { key: 'open', icon: B.Icon.list, label: 'Einzelheiten ansehen', run: open },
                j && { key: 'start', icon: B.Icon.play, label: r.tone === 'bad' ? 'Noch einmal starten …' : 'Jetzt starten …', off: j.running ? 'Der Job läuft gerade.' : B.locked(j, ctx) === null ? 'Dafür fehlt dir das Recht.' : B.locked(j, ctx), run: () => B.start(j, ctx, { failed: r.tone === 'bad' && !!B.only(j) }) },
                { group: 1, key: 'runs', icon: B.Icon.list, label: 'Alle Läufe dieses Jobs', run: () => showRuns(j ?? { title: r.job ?? r.title, id: r.id }) },
                (r.why || r.note) && { group: 1, key: 'copy', icon: B.Icon.copy, label: 'Meldung kopieren', run: () => window.bastionDom.copy([`${r.job ?? r.title}, ${B.when(r.start)}`, B.say(r.why), r.note !== r.why && r.note].filter(Boolean).join('\n')) },
            ].filter(Boolean));
            tr.append(B.date(r.start), name, B.cell(null, B.rank(r.tone), window.bastionSay(text), B.badge(cls, text)), B.cell('nowrap', r.end ? r.end - r.start : 0, r.duration ? undefined : '', r.duration || B.none()), B.amount(r.size), el('td', 'bk-what ' + (r.tone === 'bad' ? 'bad' : r.tone === 'warn' ? 'warn' : ''), r.why || B.none()), el('td', 'live-actions', more));
            tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) open(); });
            return tr;
        }
        function drawRows() {
            const list = foot.slice(filter.apply(hits()));
            body.replaceChildren(...list.map(row));
            if (!list.length) { const td = el('td', 'empty-row', data.runs.length ? 'Nichts passt zum Filter.' : 'Noch kein Lauf bekannt.'); td.colSpan = RunHeads.length; body.append(el('tr', null, td)); }
        }
        panes.runs.replaceChildren(el('section', 'card', el('div', 'card-head live-head', el('h2', null, 'Letzte Läufe'), more, el('span', 'remote-spacer'), one, tone, find), wrap));
        return { draw() { filter.refresh(); drawRows(); }, only(j) { job = j; tone.value = ''; find.value = ''; showJob(); again(); } };
    }
    function drawRuns() { if (view !== 'runs') return; runs ??= makeRuns(); runs.draw(); }
    function showRuns(job) { show('runs', true); runs.only(job); }

    function show(next, push) {
        view = next;
        for (const a of links) { const on = a.dataset.bkView === view; a.classList.toggle('active', on); if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
        for (const [key, pane] of Object.entries(panes)) pane.hidden = key !== view;
        if (push) history.replaceState(history.state, '', links.find(a => a.dataset.bkView === view).href);
        if (data) drawRuns();
        dispatchEvent(new Event('resize'));
    }
    for (const a of links) a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey || e.button) return; e.preventDefault(); show(a.dataset.bkView, true); });

    // ---------------- Fortschritt ----------------
    /** Läuft etwas, alle fünf Sekunden, sonst jede halbe Minute, und nur solange jemand hinsieht. */
    async function watch(first) {
        clearTimeout(timer); timer = setTimeout(watch, 30000);
        const jobs = data?.jobs ?? [];
        if (!document.hidden && !document.querySelector('dialog[open]')) {
            const hosts = [...new Set([data.online && ctx.id, ...jobs.filter(j => j.on?.online).map(j => j.on.id)].filter(Boolean))];
            let changed = false, ended = false;
            await Promise.all(hosts.map(async id => {
                const live = await B.ask(id), own = data.jobs.filter(j => (j.on?.id ?? ctx.id) === id);
                if (!live) return;
                // Beim Proxmox VE läuft auch, was auf andere Ziele sichert. Das gehört nicht hierher.
                if (id !== ctx.id) live.jobs = live.jobs.filter(p => own.some(j => j.id === p.id));
                const r = B.apply(own, live);
                changed ||= r.changed; ended ||= r.ended && id === ctx.id;
            }));
            if (changed && !window.bastionFresh.busy()) draw();
            if (changed && jobs.some(j => j.running)) late = false;
            // Ein schneller Lauf ist schon vorbei, bevor ihn jemand laufen sieht.
            if (ended && !first || late && wait === 1) { wait = 0; late = false; await load(true); } else if (changed && jobs.some(j => j.on && !j.running && j.state === 'unknown')) await load();
        }
        if (wait) wait--;
        clearTimeout(timer); timer = setTimeout(watch, data?.jobs.some(j => j.running) || wait ? 5000 : 30000);
    }

    refresh.addEventListener('click', () => load(true));
    show(view); load().then(() => { if (data && view === 'runs' && asked.get('job')) showRuns(data.jobs.find(j => keyOf(j) && keyOf(j) === asked.get('jobid')) ?? { title: asked.get('job') }); });
    window.bastionFresh.every(() => load());
})();
