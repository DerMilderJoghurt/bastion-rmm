// Workflows (ab 0.111.0): was Liste, Editor, Gerät und jede Seite gemeinsam brauchen.
//   bastionWorkflows.start({ id, devices })   Fenster „Workflow starten“, devices = [{ id, name }] oder leer zum Aussuchen
//   bastionWorkflows.run(kennung)             Fenster mit dem Verlauf eines Laufs, Schritt für Schritt
//   bastionWorkflows.runs(filter)             Fenster mit den letzten Läufen eines Workflows oder Geräts
//   bastionWorkflows.device(gerät, name)      Fenster „Workflows an diesem Gerät“
// Dazu die Glocke oben auf jeder Seite.
(() => {
    'use strict';
    if (!window.bastionScripts) return;
    const { el, icon, button, iconButton, call, field, input, select, check, token } = window.bastionDom, K = window.bastionScripts, { raw, badge, when, withIcon, Dash } = K;
    const Page = '/workflows';
    const Icons = {
        ...K.Icons, wf: 'M4 4h6v6H4zM14 14h6v6h-6zM7 10v4a3 3 0 0 0 3 3h4', clock: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16zM12 8v4l3 2', pc: 'M4 5h16v11H4zM9 20h6M12 16v4', bell: 'M6 16V11a6 6 0 0 1 12 0v5l2 2H4zM10 20h4', tag: 'M4 4h8l8 8-8 8-8-8zM8 8h.01',
        hand: 'M8 12V6a1.500 1.500 0 0 1 3 0v5V4.500a1.500 1.500 0 0 1 3 0V11V6a1.500 1.500 0 0 1 3 0v8a6 6 0 0 1-6 6c-3 0-4-2-7-7 1-1.500 3-1 4 1', web: 'M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1', field: 'M4 7h16v10H4zM8 10v4',
        job: 'M13 2L4 14h7l-1 8 9-12h-7z', shield: 'M12 3l8 4v5c0 5-3.500 8-8 9-4.500-1-8-4-8-9V7zM12 8v5M12 16.500h.01', user: 'M12 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM4 21c0-4 4-6 8-6s8 2 8 6', cal: 'M5 5h14v15H5zM5 10h14M9 3v4M15 3v4', net: 'M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4',
        gear: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M4.900 4.900L7 7M17 17l2.100 2.100M2 12h3M19 12h3M4.900 19.100L7 17M17 7l2.100-2.100', wait: 'M7 3h10M7 21h10M8 3c0 5 8 6 8 9s-8 4-8 9M16 3c0 5-8 6-8 9s8 4 8 9', stop: 'M8 3h8l5 5v8l-5 5H8l-5-5V8zM12 8v5M12 16h.01',
        flask: 'M9 3h6M10 3v6l-5 9a2 2 0 0 0 2 3h10a2 2 0 0 0 2-3l-5-9V3', tpl: 'M5 4h14v16H5zM9 8h6M9 12h6M9 16h3', halt: 'M6 6h12v12H6z', up: 'M12 19V5M6 11l6-6 6 6', arrowDown: 'M12 5v14M6 13l6 6 6-6',
    };
    const States = { waiting: ['info', 'Wartet'], running: ['info', 'Läuft'], approval: ['warn', 'Wartet auf Freigabe'], ok: ['ok', 'Erfolgreich'], partly: ['warn', 'Teilweise'], failed: ['bad', 'Fehlgeschlagen'], stopped: ['', 'Angehalten'], nothing: ['outline', 'Nichts zu tun'] };
    const state = s => badge(...(States[s] ?? ['outline', 'Noch nie'])), open = s => ['waiting', 'running', 'approval'].includes(s);
    const Branches = { then: 'Dann', else: 'Sonst' };

    // ---------- Server ----------
    const url = (handler, args = {}, page = Page) => `${page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    async function get(handler, args, quiet) { try { const r = await call(url(handler, args)); if (r.ok === false) { if (!quiet) bastionToast(r.message, 'error', 8000); return null; } return r; } catch (e) { if (!quiet) bastionToast(e.message, 'error'); return null; } }
    async function post(handler, values, { json = false, page = Page, args } = {}) {
        try {
            const r = await fetch(url(handler, args, page), {
                method: 'POST', headers: { RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) },
                body: json ? JSON.stringify(values) : new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined)),
            });
            const a = r.headers.get('Content-Type')?.includes('json') ? await r.json() : null;
            return a && (r.ok || a.message) ? a : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    async function act(handler, values, o) { const r = await post(handler, values, o); if (r.message) bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 9000); return r; }

    const lasted = r => {
        const s = Math.max(0, Math.round(((r.finished ?? Date.now()) - r.started) / 1000));
        return s < 60 ? `${s} s` : s < 3600 ? `${Math.floor(s / 60)} min ${s % 60} s` : `${Math.floor(s / 3600)} h ${Math.floor(s % 3600 / 60)} min`;
    };
    const clock = at => new Date(at).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit', second: '2-digit' });

    // ---------- Ein Lauf ----------
    const LogIcon = { note: ['y', Icons.warn], ok: ['g', Icons.ok], done: ['g', Icons.ok], failed: ['r', Icons.close], warn: ['y', Icons.warn], skipped: ['', Icons.skip], running: ['y', Icons.wait], waiting: ['y', Icons.wait] };
    function run(id, changed) {
        const f = K.dialog('Verlauf', 'lb-m'), head = el('div', 'wf-row'), ask = el('div', 'notice warn-box wf-ask'), log = el('div', 'wf-log'), more = el('div', 'wf-more'); ask.hidden = true;
        f.content.classList.add('wf'); f.content.append(head, ask, log, more); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
        const halt = withIcon(Icons.halt, 'Anhalten', 'secondary', async () => { const r = await act('Halt', { ids: id }); if (r.ok) { load(); changed?.(); } }); halt.hidden = true; f.left(halt);
        let last = '', timer = 0;
        async function load() {
            clearTimeout(timer);
            const r = await get('Run', { id }); if (!r) { if (!last) f.d.close(); return; }
            const print = JSON.stringify(r);
            if (print !== last) { last = print; draw(r); }
            if (f.d.open && open(r.run.state)) timer = setTimeout(load, 2500);
        }
        function draw(r) {
            const x = r.run;
            f.head.textContent = bastionSay(`Lauf vom ${when(x.started)}`);
            head.replaceChildren(state(x.state), ' ', raw('b', null, x.name), el('span', 'muted', x.reason), x.device && raw('span', 'muted', x.place ? `${x.device} (${x.place})` : x.device), x.branch && el('span', 'muted', `Zweig „${bastionSay(Branches[x.branch])}“`), el('span', 'muted', lasted(x)), x.by && el('span', 'muted', `Gestartet von ${x.by}`));
            ask.hidden = !(x.state === 'approval');
            if (!ask.hidden) {
                const yes = button('Zustimmen', '', () => decide(true)), no = button('Ablehnen', 'secondary', () => decide(false));
                ask.replaceChildren(el('strong', null, 'Dieser Lauf wartet auf eine Freigabe.'), ' ', raw('span', null, r.asks ?? ''), r.mayApprove ? el('div', 'wf-row', no, yes) : el('p', 'muted', 'Zustimmen darf hier jemand mit dem passenden Recht oder der passenden Rolle.'));
            }
            log.replaceChildren(...r.log.map(l => {
                const [cls, d] = LogIcon[l.state] ?? ['', Icons.skip];
                return el('div', null, el('span', cls, icon(d)), el('div', null, el('span', null, l.number ? `${l.number}. ` : '', el('span', null, l.title)), l.more && el('small', null, l.more), l.message && el('small', l.state === 'failed' ? 'r' : null, l.message)), el('time', null, clock(l.at)));
            }));
            if (x.wake && x.state === 'waiting' && x.wake > Date.now()) log.append(el('div', null, el('span', 'y', icon(Icons.wait)), el('div', null, el('span', null, `Weiter geht es um ${when(x.wake)}.`)), el('span')));
            if (x.message && !open(x.state)) log.append(el('div', null, el('span', x.state === 'ok' ? 'g' : x.state === 'failed' ? 'r' : 'y', icon(x.state === 'ok' ? Icons.ok : Icons.warn)), el('div', null, el('b', null, x.message)), el('time', null, x.finished ? clock(x.finished) : '')));
            if (!log.children.length) log.append(el('p', 'muted', 'Noch kein Schritt gelaufen.'));
            const pairs = (title, list) => list.length && el('details', 'wf-values', el('summary', null, title), el('dl', null, ...list.flatMap(i => [raw('dt', null, i.key), raw('dd', null, i.value || Dash)])));
            more.replaceChildren(...[
                r.children.length && el('div', null, el('h4', null, `Einzelne Geräte (${r.children.length})`), el('div', 'wf-kids', ...r.children.map(c => { const b = el('button', 'wf-kid', state(c.state), raw('span', null, c.device || c.name), c.message && el('small', 'muted', c.message)); b.type = 'button'; b.addEventListener('click', () => run(c.id, changed)); return b; }))),
                pairs('Eingaben', r.input), pairs('Ergebnisse', r.results),
                r.record && Object.assign(el('a', 'button secondary small', icon(Icons.down), ' ', 'Festgehaltenen Stand herunterladen'), { href: url('Record', { id: r.record.id }) }),
            ].filter(Boolean));
            halt.hidden = !(open(x.state) && window.bastionMay('workflows.run'));
        }
        async function decide(yes) {
            if (yes && !await bastionConfirm('Danach geht der Lauf sofort weiter.', { title: 'Zustimmen?', ok: 'Zustimmen' })) return;
            const r = await act('Approve', { id, yes }); if (r.ok) { load(); changed?.(); }
        }
        f.d.addEventListener('close', () => clearTimeout(timer));
        load();
    }

    /** Zeile eines Laufs für Listen in Fenstern. */
    function runLine(r, changed, withName) {
        const b = el('button', 'wf-kid', state(r.state), raw('span', null, (withName ? r.name : r.device) || r.name), el('small', 'muted', [when(r.started), r.reason, r.message].filter(Boolean).map(t => bastionSay(t)).join(' · '))); b.type = 'button';
        b.addEventListener('click', () => run(r.id, changed)); return b;
    }
    function runs({ workflow, device, title }) {
        const f = K.dialog(title ?? 'Verlauf', 'lb-m'), list = el('div', 'wf-kids'), nothing = check('Auch Läufe, bei denen nichts zu tun war', false, load);
        f.content.classList.add('wf'); f.content.append(nothing, list); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
        async function load() {
            const r = await get('Runs', { workflow, device, nothing: nothing.input.checked }); if (!r) return;
            list.replaceChildren(...(r.runs.length ? r.runs.map(x => runLine(x, load, !!device)) : [el('p', 'muted', 'Noch kein Lauf. Bastion hebt Läufe 90 Tage auf.')]));
        }
        load();
    }

    // ---------- Starten ----------
    function question(q) {
        const type = { number: 'text', date: 'date', password: 'password' }[q.type] ?? 'text';
        let read, node;
        if (q.type === 'switch') { const c = check('', q.usual === 'ja' || q.usual === 'true'); c.lastChild.append(raw('span', null, q.label)); node = c; read = () => c.input.checked ? 'ja' : 'nein'; }
        else {
            const i = q.type === 'choice' ? select([['', bastionSay('Bitte wählen')], ...q.choices.map(c => [c, c])], q.usual || '') : input(q.usual || '', { type }); i.translate = false; if (q.type === 'password') i.autocomplete = 'new-password';
            node = field('', i); node.firstChild.append(raw('span', null, q.label), q.required ? el('span', 'lb-must', ' *') : ''); read = () => i.value;
        }
        return { key: q.key, node, read };
    }
    /** Geräte suchen und ankreuzen. */
    function devicePick(chosen, changed) {
        const q = input('', { type: 'search', placeholder: 'Gerät, Kunde oder Standort suchen …' }), list = el('div', 'wf-devs'), note = el('small', 'muted'); let timer = 0;
        const paint = () => { note.textContent = bastionSay(chosen.size === 1 ? '1 Gerät gewählt' : `${chosen.size} Geräte gewählt`); changed?.(); };
        async function load() {
            const r = await get('Devices', { q: q.value }); if (!r) return;
            list.replaceChildren(...r.devices.map(d => { const c = check('', chosen.has(d.id), on => { if (on) chosen.set(d.id, d); else chosen.delete(d.id); paint(); }); c.lastChild.append(raw('strong', null, d.name), ' ', raw('small', 'muted', d.place), ...(d.online ? [] : [' ', badge('', 'Offline')])); return c; }));
            if (r.total > r.devices.length) list.append(el('p', 'muted', `Und ${r.total - r.devices.length} weitere. Grenze die Suche ein.`)); if (!r.total) list.append(el('p', 'muted', 'Kein Gerät gefunden.'));
        }
        q.dataset.noDirty = ''; q.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(load, 200); });
        paint(); load();
        return el('div', 'wf-devpick', q, list, note);
    }
    async function start({ id, devices = [], done } = {}) {
        const data = await get('Start', { id, device: !id }); if (!data) return;
        if (!data.workflows.length) { bastionToast('Noch kein Workflow startet von Hand. Gib einem den Auslöser „Von Hand“.', 'info', 8000); return; }
        const f = K.dialog('Workflow starten', 'lb-m'), chosen = new Map(devices.map(d => [d.id, d])), body = el('div', 'wf-startbody'), choice = select(data.workflows.map(w => [w.id, w.name]), data.workflows[0].id); choice.translate = false;
        let asks = [];
        f.content.classList.add('wf'); f.ok.textContent = 'Starten';
        if (data.stopped) f.content.append(el('p', 'notice warn-box', el('strong', null, 'Der Not-Aus ist an.'), ' Gerade läuft kein Workflow.'));
        if (data.workflows.length > 1) f.content.append(field('Workflow', choice));
        const w = () => data.workflows.find(x => x.id === choice.value);
        function draw() {
            const x = w(); asks = x.questions.map(question);
            body.replaceChildren(...[data.workflows.length === 1 && raw('strong', null, x.name), x.description && raw('p', 'muted', x.description),
                devices.length ? el('p', null, devices.length === 1 ? raw('span', null, devices[0].name) : `Für ${devices.length} Geräte`) : el('div', null, el('h4', null, x.needsDevice ? 'Für welche Geräte?' : 'Für welche Geräte? Ohne Auswahl läuft er einmal ohne Gerät.'), devicePick(chosen)),
                ...asks.map(a => a.node)].filter(Boolean));
        }
        choice.addEventListener('change', draw); draw(); f.content.append(body); f.ok.disabled = data.stopped;
        f.ok.onclick = () => f.busy(async () => {
            const x = w(); if (x.needsDevice && !chosen.size) { f.say('Wähle mindestens ein Gerät.'); return; }
            if (chosen.size > 1 && !await bastionConfirm(`„${x.name}“ läuft sofort auf ${chosen.size} Geräten.`, { title: 'Workflow starten?', ok: 'Starten' })) return;
            const r = await post('Run', { id: x.id, devices: [...chosen.keys()], input: Object.fromEntries(asks.map(a => [a.key, a.read()])) }, { json: true });
            if (!r.ok) { f.say(r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.(); if (r.extra?.runs.length === 1) run(r.extra.runs[0], done);
        });
    }

    // ---------- Am Gerät ----------
    function device(id, name) {
        const f = K.dialog('Workflows an diesem Gerät', 'lb-m'), list = el('div', 'wf-kids wf-atdevice'); f.content.classList.add('wf'); f.content.append(list); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
        f.left(withIcon(Icons.hist, 'Alle Läufe', 'secondary', () => runs({ device: id })));
        async function load() {
            const r = await get('Device', { device: id }); if (!r) { f.d.close(); return; }
            if (r.mayRun && r.workflows.some(w => w.hand)) { f.ok.hidden = false; f.ok.textContent = 'Workflow starten'; f.ok.onclick = () => start({ devices: [{ id, name }], done: load }); }
            list.replaceChildren(...(r.workflows.length ? r.workflows.map(w => {
                const a = raw('a', 'plain', w.name); a.href = `${Page}/${w.id}`;
                const says = w.applies === 'then' ? ['ok', 'Trifft zu'] : w.applies === 'else' ? ['warn', 'Zweig „Sonst“'] : ['outline', 'Trifft nicht zu'];
                const last = w.last && el('button', 'link-button', state(w.last.state), ' ', when(w.last.started)); if (last) { last.type = 'button'; last.addEventListener('click', () => run(w.last.id, load)); }
                return el('div', 'wf-line', el('div', null, a, ' ', !w.enabled && badge('', 'Aus'), el('small', 'muted block', w.triggers.map(t => bastionSay(t)).join(', '))), badge(...says), last || el('span', 'muted', 'Noch kein Lauf'));
            }) : [el('p', 'muted', 'Kein Workflow ist an.')]));
        }
        load();
    }

    document.addEventListener('click', e => { const b = e.target.closest('[data-workflows]'); if (b) { b.closest('details')?.removeAttribute('open'); device(b.dataset.workflows, b.dataset.name); } });

    window.bastionWorkflows = { Page, Icons, States, state, open, url, get, post, act, run, runs, runLine, start, device, devicePick, lasted, question };

    // ---------- Glocke ----------
    // Das Skript steht im Kopf der Seite, die Glocke kommt erst danach.
    function ring() {
        const bell = document.querySelector('[data-wf-bell]');
        if (!bell) return;
        const count = bell.querySelector('[data-wf-unread]'), box = bell.querySelector('[data-wf-notices]');
        let items = [];
        async function pull() {
            const r = await fetch('/api/workflow-notices', { headers: { Accept: 'application/json' }, cache: 'no-store' }).catch(() => null); if (!r?.ok || r.redirected) return;
            const d = await r.json(); items = d.items; count.textContent = d.unread > 99 ? '99+' : d.unread; count.hidden = !d.unread; bell.hidden = !items.length;
            for (const b of document.querySelectorAll('[data-wf-approvals]')) { b.textContent = d.approvals > 99 ? '99+' : d.approvals; b.hidden = !d.approvals; }
            if (!bastionFresh.same('wf-bell', d)) draw();
        }
        const read = id => fetch('/api/workflow-notices/read' + (id ? `?id=${id}` : ''), { method: 'POST', headers: { RequestVerificationToken: token() } }).then(pull, () => {});
        function draw() {
            const all = button('Alle gelesen', 'link-button', () => read()); all.className = 'link-button';
            box.replaceChildren(el('div', 'menu-head wf-bellhead', el('span', null, 'Meldungen'), items.some(i => !i.read) && all), ...items.map(i => {
                const a = el(i.link ? 'a' : 'div', 'wf-notice' + (i.read ? '' : ' new'), el('strong', null, i.title), i.text && el('span', null, i.text), el('small', 'muted', when(i.at))); a.translate = false; if (i.link) a.href = i.link;
                a.addEventListener('click', () => { if (!i.read) read(i.id); }); return a;
            }));
        }
        bastionFresh.every(pull, { seconds: 30 }); pull();
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', ring); else ring();
})();
