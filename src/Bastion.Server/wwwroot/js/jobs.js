// Jobs (ab 0.100.0): was sich die Seite „Jobs“, der Reiter „Jobs“ am Gerät und der unter „Alarme“ teilen. Gezeichnet werden sie in jobs-page.js, jobs-device.js und jobs-alarms.js,
// das Formular steht in jobs-form.js.
//   bastionJobs.history(job, gerät, fertig)   Fenster „Verlauf“: alle Läufe eines Jobs auf einem Gerät
//   bastionJobs.log(lauf, fertig)             Fenster „Log“ zu einem Lauf
//   bastionJobs.settle(einträge, fertig)      Fenster „Als erledigt markieren“, einträge = [{ job, device, jobName, deviceName, slot, run }]
//   bastionJobs.menu(zeile, lauf, fertig, …)  Rechtsklick auf einen Lauf, überall gleich
//   bastionJobs.run(job, …), .remove, .toggle Rückfrage und Auftrag, fertig() läuft nur, wenn es geklappt hat
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, copy, field, input, check, token } = window.bastionDom;
    const Page = '/jobs', Dash = '–';
    const Icons = {
        job: 'M13 2L4 14h7l-1 8 9-12h-7z', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6', plus: 'M12 5v14M5 12h14', dots: 'M5 12h.01M12 12h.01M19 12h.01', run: 'M7 4l12 8-12 8z', pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        close: 'M6 6l12 12M18 6L6 18', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', log: 'M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6', load: 'M12 4v11M7 11l5 5 5-5M5 20h14', done: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8 12.500l2.700 2.700L16 9.800', stop: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12',
        hist: 'M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2', cal: 'M5 5h14v15H5zM5 10h14M9 3v4M15 3v4', list: 'M4 6h16M4 12h16M4 18h16', down: 'M6 9l6 6 6-6', pc: 'M4 5h16v11H4zM9 20h6M12 16v4', wrench: 'M14.700 6.300a4 4 0 0 0-5.400 5.400L3 18l3 3 6.300-6.300a4 4 0 0 0 5.400-5.400l-2.500 2.500-2.500-.500-.500-2.500z',
    };
    const KindIcons = {
        powershell: 'M4 5h16v14H4zM7 9l3 3-3 3M12 15h5', bash: 'M4 5h16v14H4zM7 9l3 3-3 3M12 15h5', cmd: 'M4 5h16v14H4zM7 9l3 3-3 3M12 15h5', power: 'M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5', service: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M4.900 4.900L7 7M17 17l2.100 2.100M2 12h3M19 12h3M4.900 19.100L7 17M17 7l2.100-2.100',
        script: 'M8 6l-5 6 5 6M16 6l5 6-5 6', block: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.500h7M16.500 13v7', install: 'M12 4v11M7 11l5 5 5-5M5 20h14',
        uninstall: 'M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9', wol: 'M5 12.500a10 10 0 0 1 14 0M8.500 16a5 5 0 0 1 7 0M12 19.500h.01', notice: 'M4 5h16v11H8l-4 4z', maintenance: Icons.wrench, scan: 'M12 3l8 4v5c0 5-3.500 8-8 9-4.500-1-8-4-8-9V7zM12 8v5M12 16.500h.01',
    };
    const Colors = { bad: 'bad', warn: 'warn', running: 'info', waiting: 'outline', ok: 'ok', expired: 'outline', cancelled: 'outline', skipped: 'outline', '': 'outline' };

    // ---------- Server ----------
    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    /** Im Hintergrund geholt (quietly): keine Meldung bei einem Fehler, und null heißt, dass es nichts Neues gibt. */
    let quiet = false;
    const quietly = load => { quiet = true; try { return load(); } finally { quiet = false; } };
    async function get(handler, args, key = handler) {
        const silent = quiet;
        try {
            const r = await call(url(handler, args));
            if (silent && bastionFresh.busy()) return null;
            const same = bastionFresh.same('jobs-' + key, r) && silent;
            if (r.ok === false && !silent) bastionToast(r.message, 'error');
            return same || r.ok === false ? null : r;
        } catch (e) { if (silent) throw e; bastionToast(e.message, 'error'); return null; }
    }
    async function post(handler, values) { try { return await call(url(handler), values); } catch (e) { return { ok: false, message: e.message }; } }
    async function act(handler, values) { const r = await post(handler, values); bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 8000); return r.ok; }
    /** Ein ganzer Job als JSON. */
    async function send(handler, body) {
        try {
            const r = await fetch(url(handler), { method: 'POST', headers: { RequestVerificationToken: token(), 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (r.status === 403 && r.headers.get('Content-Type')?.includes('json')) return await r.json();
            if (!r.ok || r.redirected) return { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
            return await r.json();
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }

    // ---------- Bausteine ----------
    /** Text eines Benutzers oder eines Geräts, den der Browser nicht übersetzt. */
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const link = (href, text, cls = 'plain') => { const a = raw('a', cls, text); a.href = href; return a; };
    const cell = (cls, ...kids) => el('td', cls, ...kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
    const under = text => el('small', 'muted pm-under', text);
    /** Zeitpunkt in der Ortszeit des Geräts, ohne Zone in der des Browsers. */
    function when(ms, zone, o = {}) {
        if (!ms) return '';
        const f = { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', ...o };
        try { return new Date(ms).toLocaleString(bastionLang.dates, zone ? { ...f, timeZone: zone } : f); } catch { return new Date(ms).toLocaleString(bastionLang.dates, f); }
    }
    const clock = (ms, zone) => when(ms, zone, { day: undefined, month: undefined, year: undefined });
    /** Nur die Uhrzeit, wenn beides am selben Tag liegt. */
    const until = (from, to, zone) => !to ? '' : when(from, zone).slice(0, 10) === when(to, zone).slice(0, 10) ? clock(to, zone) : when(to, zone);
    const badge = (state, text) => el('span', 'badge ' + (Colors[state] ?? 'outline'), text);
    /** Status eines Laufs samt „Erledigt“ und „Nachgeholt“. */
    const status = r => {
        const box = el('span', 'jb-states', badge(r?.state ?? '', r?.stateText ?? 'Noch nicht gelaufen'));
        if (r?.acked) { const b = el('span', 'badge outline', 'Erledigt'); b.dataset.tip = `${bastionSay('Von')} ${r.acked.by}, ${when(r.acked.at)}${r.acked.note ? `\n${r.acked.note}` : ''}`; box.append(b); }
        if (r?.exit != null) { const c = raw('span', 'badge outline', `Exit ${r.exit}`); c.dataset.tip = 'Exit-Code'; box.append(c); }
        if (r?.late && r.state === 'ok') box.append(el('span', 'badge warn', 'Nachgeholt'));
        return box;
    };
    /** Spalte „Ausgabe“: die erste Zeile, ein Klick zeigt die ganze. Sie kommt vom Gerät und wird nicht übersetzt. */
    const output = (r, open) => {
        const td = el('td', 'pm-wide');
        if (!r?.output) { td.append(el('span', 'muted', Dash)); return td; }
        const b = raw('button', 'link-button jb-res jb-out', r.output); b.type = 'button'; b.dataset.tip = 'Ganze Ausgabe zeigen'; b.addEventListener('click', e => { e.stopPropagation(); open(); }); td.append(b);
        return td;
    };
    /** Wann ein Job wieder läuft, als Text. */
    const next = (n, zone) => n.at ? when(n.at, zone) : bastionSay(n.text);
    const swatch = (on, change, label, text) => {
        const i = el('input'), l = el('label', 'asg-switch', i, el('span', 'asg-switch-track'), text);
        i.type = 'checkbox'; i.checked = on; i.setAttribute('role', 'switch'); if (!text) i.setAttribute('aria-label', label); i.disabled = !change;
        if (change) i.addEventListener('change', async () => { i.disabled = true; if (await change(i.checked) === false) i.checked = !i.checked; i.disabled = false; });
        l.input = i; l.addEventListener('click', e => e.stopPropagation());
        return l;
    };
    const action = (path, text, cls, click) => { const b = button('', cls, click); b.append(icon(path), ' ', el('span', null, text)); return b; };
    const errorLine = () => Object.assign(el('p', 'error mt-error'), { hidden: true });
    const say = (line, text) => { line.hidden = !text; line.textContent = text || ''; if (text) line.scrollIntoView({ block: 'nearest' }); };
    const span = seconds => bastionSay(seconds < 1 ? 'unter 1 Sekunde' : seconds === 1 ? '1 Sekunde' : seconds < 120 ? `${seconds} Sekunden` : seconds < 7200 ? `${Math.round(seconds / 60)} Minuten` : `${Math.round(seconds / 3600)} Stunden`);

    /** Fenster ohne Formular, mit Kreuz oben. */
    function sheet(title, cls) {
        const d = el('dialog', 'modal ' + cls), body = el('div', 'modal-body'), content = el('div', 'vl-content'), foot = el('div', 'vl-foot'), close = iconButton(Icons.close, 'Schließen', () => d.close());
        body.append(el('div', 'modal-head', el('h2', null, title), close), content, foot);
        d.append(body); d.dataset.noDraft = d.dataset.noDirty = '';
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal(); document.activeElement?.blur();
        return { d, content, foot, head: d.querySelector('h2') };
    }
    /** „Druckdienst neu starten auf PC-01“, beide Namen bleiben, wie sie sind. */
    const titled = (word, job, device) => { const h = el('span', null, el('span', null, word + ': '), raw('span', null, job)); if (device) h.append(' ', el('span', null, 'auf'), ' ', raw('span', null, device)); return h; };

    // ---------- Aufträge ----------
    const count = (n, one, many) => n === 1 ? one : many;
    /** Job sofort ausführen, devices = [{ id, online }] mit Auswahl im Fenster. */
    async function run(job, { devices, only, done } = {}) {
        if (only) {
            const ok = await bastionConfirm(job.kind === 'power' ? 'Der Zeitplan bleibt, wie er ist. Das Gerät startet neu oder fährt herunter, so wie es im Job eingestellt ist.' : 'Der Zeitplan bleibt, wie er ist.', { title: `„${job.name}“ jetzt auf ${only.name} ausführen?`, ok: 'Jetzt ausführen' });
            if (ok && await act('Run', { jobs: job.id, devices: only.id })) done?.();
            return;
        }
        const f = bastionDialog('Jetzt ausführen', 'pm-dialog'), error = errorLine(), off = devices.filter(d => !d.online).length, picked = new Set(), box = el('div', 'pm-choices'), list = el('div', 'jb-pick');
        const radio = (value, label, hint, on) => { const r = el('input'); Object.assign(r, { type: 'radio', name: 'where', value, checked: on }); return el('label', 'pm-choice', r, el('span', null, el('strong', null, label), hint && el('small', 'muted', hint))); };
        box.append(radio('all', devices.length === 1 ? 'Auf dem einen Gerät' : `Auf allen ${devices.length} Geräten`, !off ? null : off === 1 ? '1 davon ist offline und kommt dran, sobald es wieder da ist.' : `${off} davon sind offline und kommen dran, sobald sie wieder da sind.`, true), radio('some', 'Nur auf ausgewählten Geräten', null, false));
        const search = input('', { type: 'search', placeholder: 'Gerät oder Kunde suchen …' }), items = el('div', 'jb-pick-list');
        for (const d of devices) { const c = check('', false, on => { if (on) picked.add(d.id); else picked.delete(d.id); draw(); }); c.querySelector('span').replaceChildren(el('i', 'pm-dot' + (d.online ? ' on' : '')), raw('span', null, d.name), raw('small', 'muted', ` ${d.customer}`)); c.words = `${d.name}\n${d.customer}\n${d.site}`; items.append(c); }
        search.addEventListener('input', () => { for (const c of items.children) c.hidden = !bastionDom.finds(c.words, search.value); });
        list.append(search, items);
        f.content.append(el('p', null, 'Der Zeitplan bleibt, wie er ist.'), box, list);
        if (job.kind === 'power') f.content.append(el('div', 'notice warn-box', 'Die Geräte starten neu oder fahren herunter, so wie es im Job eingestellt ist.'));
        f.content.append(error);
        const some = () => box.querySelector('input:checked').value === 'some';
        function draw() { list.hidden = !some(); const n = some() ? picked.size : devices.length; f.ok.textContent = n === 1 ? 'Auf 1 Gerät ausführen' : `Auf ${n} Geräten ausführen`; f.ok.disabled = !n; }
        box.addEventListener('change', draw); draw();
        f.head.replaceChildren(titled('Jetzt ausführen', job.name));
        f.ok.addEventListener('click', async () => {
            f.ok.disabled = true;
            const r = await post('Run', { jobs: job.id, devices: some() ? [...picked].join(',') : null });
            f.ok.disabled = false;
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
    }

    /** Wie viele Geräte ein Job betrifft, für die Rückfragen. */
    const everywhere = job => job.single ? '' : job.counts?.total === 1 ? 'Der Job läuft auf 1 Gerät.' : `Das gilt für alle ${job.counts?.total ?? 0} Geräte dieses Jobs, nicht nur für eins.`;
    async function remove(job, done) {
        const text = [everywhere(job), 'Alle Läufe und offenen Alarme dieses Jobs verschwinden mit. Das lässt sich nicht rückgängig machen.'].filter(Boolean).join('\n\n');
        if (await bastionConfirm(text, { title: `Job „${job.name}“ löschen?`, ok: job.single ? 'Löschen' : 'Für alle Geräte löschen', danger: true }) && await act('Delete', { jobs: job.id })) done?.();
    }
    /** Ausschalten fragt bei mehreren Geräten nach, einschalten nicht. */
    async function toggle(job, on, ask) {
        if (!on && ask && !job.single && !await bastionConfirm(`${everywhere(job)}\n\nEs läuft kein weiterer Termin mehr, bis ihn jemand wieder einschaltet.`, { title: `Job „${job.name}“ ausschalten?`, ok: 'Für alle Geräte ausschalten', danger: true })) return false;
        return act('Toggle', { jobs: job.id, on });
    }
    /** Ein Job nur für ein Gerät: läuft danach nicht mehr, bleibt aber stehen. */
    async function cancel(job, deviceName, done) {
        const text = job.repeating ? `Zeitplan: ${job.plan}. Mit dem Abbrechen entfallen auch alle weiteren Termine.` : 'Er läuft dann nicht mehr.';
        if (await bastionConfirm(`${text}\n\nDer Eintrag bleibt mit seinem Verlauf stehen und heißt danach „Abgebrochen“.`, { title: `Job „${job.name}“ auf ${deviceName} abbrechen?`, ok: job.repeating ? 'Mit allen Terminen abbrechen' : 'Job abbrechen', cancel: 'Nicht abbrechen', danger: true }) && await act('Cancel', { job: job.id })) done?.();
    }

    // ---------- Erledigt ----------
    /** older = so viele ältere, noch offene Fehler gibt es davor. */
    function settle(items, done, older) {
        const one = items.length === 1 ? items[0] : null, f = bastionDialog('Als erledigt markieren', 'pm-dialog vl-small'), note = input('', { lines: 3, max: 500, placeholder: 'z. B. Neustart war schon von Hand erledigt' }), error = errorLine();
        const more = check(older === 1 ? 'Auch den älteren Fehler dieses Jobs auf diesem Gerät' : one && older ? `Auch die ${older} älteren Fehler dieses Jobs auf diesem Gerät` : 'Auch die älteren Fehler dieses Jobs auf diesem Gerät', true);
        more.hidden = one != null && older === 0;
        f.content.append(one ? el('p', null, raw('strong', null, one.jobName), ' ', el('span', null, 'auf'), ' ', raw('strong', null, one.deviceName), one.slot ? `, ${when(one.slot, one.zone)}` : '') : el('p', null, `${items.length} Einträge`),
            el('p', 'muted', 'Der Lauf bleibt „Fehlgeschlagen“ und bekommt zusätzlich „Erledigt“. Der Alarm dazu wird geschlossen. Scheitert der Job wieder, kommt ein neuer.'), field('Kommentar (freiwillig)', note), more, error);
        f.ok.textContent = 'Erledigt'; f.ok.prepend(icon(Icons.done), ' ');
        f.ok.addEventListener('click', async () => {
            f.ok.disabled = true;
            const r = await post('Acknowledge', { items: items.map(i => `${i.job}:${i.device}`).join(','), run: one?.run, older: more.input.checked, note: note.value });
            f.ok.disabled = false;
            if (!r.ok) { say(error, r.message); return; }
            f.d.close(); bastionToast(r.message, 'ok'); done?.();
        });
        note.focus();
    }
    const asItem = r => ({ job: r.job, device: r.device, jobName: r.jobName, deviceName: r.deviceName, slot: r.slot, zone: r.zone, run: r.id });

    // ---------- Log ----------
    async function log(id, done) {
        const s = sheet('Log', 'vl');
        let open = false, last = '';
        s.content.append(el('p', 'muted', 'Lade …'));
        const block = (title, text, open = true) => {
            if (!text) return null;
            const b = action(Icons.copy, 'Kopieren', 'secondary small', () => copy(text));
            return el('section', 'vl-block', el('div', 'vl-b', el('strong', null, title), b), raw('pre', null, text));
        };
        /** Eine Zeile aus dem Ergebnis einer fertigen Aktion. */
        const Said = { ok: ['Stimmt', 'ok'], changed: ['Geändert', 'info'], diff: ['Weicht ab', 'warn'], failed: ['Fehler', 'bad'] };
        const done1 = x => el('div', 'bs-row', el('span', 'badge ' + (Said[x.state]?.[1] ?? 'outline'), Said[x.state]?.[0] ?? x.state), raw('strong', null, x.name), raw('span', 'muted', x.text));
        const redo = () => { load(); done?.(); };
        async function load() {
            const r = await get('Run', { id }, 'run-' + id);
            if (r) draw(r); else if (!s.content.querySelector('.vl-chips')) s.d.close();
        }
        function draw(r) {
            open = ['running', 'waiting'].includes(r.run.state); last = JSON.stringify(r);
            const { run: x } = r, chip = t => el('span', 'badge outline', t);
            s.head.replaceChildren(titled('Log', x.jobName, x.deviceName));
            const chips = el('div', 'vl-chips', status(x), el('span', null, when(x.started ?? x.slot, x.zone, { second: '2-digit' })), r.code != null && chip(x.exit != null ? `Exit-Code ${r.code}` : `Fehlercode ${r.code}`), r.seconds != null && chip(`Laufzeit ${span(r.seconds)}`), chip(x.occasionText), x.by && raw('span', 'badge outline', x.by));
            const notes = [];
            if (r.cause) notes.push(el('div', 'notice ' + (x.state === 'bad' ? 'error-box' : 'warn-box'), el('strong', null, r.cause), r.hint && el('p', null, el('strong', null, 'Was hilft:'), ' ', el('span', null, r.hint))));
            if (r.alarm) notes.push(el('p', 'fine muted', `${bastionSay(r.alarm.level === 'bad' ? 'Alarm offen, kritisch, seit' : 'Alarm offen, Warnung, seit')} ${when(r.alarm.since, x.zone)}`));
            if (x.acked) notes.push(el('p', 'fine muted', el('span', null, 'Erledigt'), `: ${when(x.acked.at, x.zone)}, `, raw('span', null, x.acked.by + (x.acked.note ? `: ${x.acked.note}` : ''))));
            // Die Meldung ist ein Text von Bastion und wird übersetzt, die Ausgaben kommen vom Gerät.
            s.content.replaceChildren(chips, ...notes, ...[block('Meldung', bastionSay(x.message)), r.rows && el('section', 'vl-block', el('div', 'vl-b', el('strong', null, 'Im Einzelnen')), el('div', 'bs-rows', ...r.rows.map(done1))), block('Fehlerausgabe', r.errors), block('Ausgabe', r.output), block('Ablauf', r.log)].filter(Boolean));
            const text = el('a', 'button secondary', icon(Icons.load), ' ', el('span', null, 'Als Textdatei')); text.href = url('RunText', { id }); text.download = '';
            s.foot.replaceChildren(...[text, window.bastionAiAsk?.('job', id, 'button secondary'), el('span', 'remote-spacer'), r.cancel && action(Icons.stop, 'Lauf abbrechen', 'secondary danger-text', async () => { if (await bastionConfirm('Was das Gerät schon getan hat, bleibt.', { title: 'Diesen Lauf abbrechen?', ok: 'Lauf abbrechen', cancel: 'Nicht abbrechen', danger: true }) && await act('CancelRun', { run: id })) redo(); }),
                x.ack && action(Icons.done, 'Als erledigt markieren', 'secondary', () => settle([asItem(x)], redo, r.older)), x.run && !['running', 'waiting'].includes(x.state) && action(Icons.run, 'Noch einmal ausführen', '', () => run({ id: x.job, name: x.jobName, kind: x.kind }, { only: { id: x.device, name: x.deviceName }, done: () => { s.d.close(); done?.(); } }))].filter(Boolean));
        }
        await load();
        // Solange der Lauf wartet oder läuft, geht das Fenster mit. Ein offenes Fenster hält die Seite sonst an.
        const timer = bastionFresh.every(async () => { if (!s.d.isConnected) timer.stop(); else if (open) { const r = await call(url('Run', { id })); if (r.ok && JSON.stringify(r) !== last && s.d.isConnected) draw(r); } return true; }, { seconds: 5, always: true });
    }

    // ---------- Verlauf ----------
    async function history(job, device, done) {
        const s = sheet('Verlauf', 'vl');
        s.content.append(el('p', 'muted', 'Lade …'));
        let shown = 25;
        const redo = () => { load(); done?.(); };
        async function load() {
            const [j, h] = await Promise.all([get('Job', { id: job }, 'vj-' + job), get('Runs', { job, device }, `vr-${job}-${device}`)]);
            if (!j || !h) { if (!s.content.querySelector('.vl-top')) s.d.close(); return; }
            const d = j.devices.find(x => x.id === device) ?? { id: device, name: '', zone: null, run: false }, it = j.job, all = it.counts.total;
            s.head.replaceChildren(titled('Verlauf', it.name, d.name));
            const on = swatch(it.enabled, it.manage && window.bastionMay('jobs.manage.switch') && (async v => { const ok = await toggle(it, v, true); if (ok) redo(); return ok; }), 'Job aktiv', el('span', null, 'Job aktiv'));
            const edit = el('a', 'button secondary small', icon(Icons.pen), ' ', el('span', null, 'Bearbeiten')); edit.href = `${Page}?open=${job}&edit=1`;
            const top = el('div', 'vl-top', on, !it.single && el('span', 'muted fine', all === 1 ? 'gilt für 1 Gerät' : `gilt für alle ${all} Geräte`), el('span', 'remote-spacer'), d.run && action(Icons.run, 'Hier ausführen', 'secondary small', () => run(it, { only: d, done: redo })), it.manage && window.bastionMay('jobs.manage.edit') && edit,
                it.manage && window.bastionMay('jobs.manage.delete') && action(Icons.bin, 'Job löschen …', 'secondary small danger-text', () => remove(it, () => { s.d.close(); done?.(); })));
            const failed = h.rows.filter(r => r.state === 'bad').length, bars = el('div', 'vl-bars');
            for (const r of h.rows.slice(0, 60).reverse()) {
                const b = el('button', { bad: r.acked ? 'done' : 'bad', warn: 'warn', ok: 'ok', running: 'open', waiting: 'open' }[r.state] ?? 'gone'); b.type = 'button';
                b.dataset.tip = `${when(r.slot, r.zone)}\n${bastionSay(r.stateText)}${r.acked ? `, ${bastionSay('Erledigt')}` : ''}`; b.setAttribute('aria-label', b.dataset.tip); b.addEventListener('click', () => log(r.id, redo)); bars.append(b);
            }
            const rows = h.rows.slice(0, shown).map(r => {
                const acts = el('td', 'acts', iconButton(Icons.log, 'Log anzeigen', () => log(r.id, redo)));
                if (r.state === 'bad' || r.state === 'warn') { const t = el('a', 'icon-button', icon(Icons.load)); t.href = url('RunText', { id: r.id }); t.download = ''; t.dataset.tip = 'Fehlerdetails als Textdatei'; t.setAttribute('aria-label', 'Fehlerdetails als Textdatei'); acts.append(t); }
                if (r.ack) acts.append(iconButton(Icons.done, 'Als erledigt markieren', () => settle([asItem(r)], redo)));
                const message = el('td', null, el('span', null, r.message || Dash)); if (r.acked?.note) message.append(raw('small', null, `${r.acked.by}: ${r.acked.note}`));
                const cells = [el('td', null, status(r)), el('td', 'nowrap', when(r.slot, r.zone)), el('td', 'nowrap', until(r.slot, r.finished, r.zone) || Dash), message, output(r, () => log(r.id, redo)), acts];
                ['', 'Geplant für', 'Abgeschlossen', '', '', ''].forEach((t, i) => { if (t) cells[i].dataset.label = bastionSay(t); });
                return menu(el('tr', null, ...cells), r, redo, { history: false });
            });
            const table = el('table', 'devices vl-t'), body = el('tbody', null, ...rows); table.dataset.filter = 'own';
            table.append(el('thead', null, el('tr', null, ...['Status', 'Geplant für', 'Abgeschlossen', 'Meldung', 'Ausgabe', ''].map(t => el('th', null, t)))), body);
            if (!rows.length) body.append(el('tr', null, Object.assign(el('td', 'empty-row', 'Auf diesem Gerät noch nicht gelaufen.'), { colSpan: 6 })));
            s.content.replaceChildren(...[top, h.rows.length > 0 && bars, h.rows.length > 0 && el('div', 'vl-leg', el('span', null, 'Links der älteste, rechts der neueste Lauf'), el('span', null, `${h.rows.length === 1 ? '1 Lauf' : `${h.rows.length} Läufe`}, ${failed} fehlgeschlagen`)), el('div', 'vl-scroll', table),
                h.rows.length > shown && button(`Ältere zeigen (${h.rows.length - shown})`, 'secondary small', () => { shown += 50; load(); })].filter(Boolean));
            const every = el('a', 'button secondary', el('span', null, 'Alle Geräte dieses Jobs')); every.href = `${Page}?open=${job}&view=runs`;
            const go = el('a', 'button', icon(Icons.open), ' ', el('span', null, 'Im Gerät öffnen')); go.href = `/devices/${device}?tab=jobs`;
            s.foot.replaceChildren(every, el('span', 'remote-spacer'), go);
        }
        await load();
    }

    // ---------- Rechtsklick ----------
    /** history = false: Die Zeile steht schon im Verlauf. device: Punkt „Gerät öffnen“. first: weitere Punkte davor, [[Schlüssel, Symbol, Text, tun], …]. */
    function menu(tr, r, done, { history: past = true, device = true, first = [] } = {}) {
        tr.addEventListener('contextmenu', e => {
            if (e.shiftKey || e.target.closest('a')) return;
            e.preventDefault(); e.stopPropagation();
            const list = window.bastionMenu, open = ['running', 'waiting'].includes(r.state), bad = ['bad', 'warn'].includes(r.state);
            list(e.clientX, e.clientY, r.jobName, [
                first.map(([key, path, text]) => list.item(key, path, text)).join(''),
                list.item('log', Icons.log, 'Log anzeigen') + (past ? list.item('history', Icons.hist, 'Verlauf') : '') + (bad ? list.item('text', Icons.load, 'Fehlerdetails als Textdatei') : ''),
                (r.run && !open ? list.item('again', Icons.run, 'Noch einmal ausführen') : '') + (r.ack ? list.item('done', Icons.done, 'Als erledigt markieren') : ''),
                device ? list.item('device', Icons.open, 'Gerät öffnen') : '',
            ].filter(Boolean), what => (first.find(f => f[0] === what)?.[3] ?? {
                log: () => log(r.id, done), history: () => history(r.job, r.device, done), text: () => { location.href = url('RunText', { id: r.id }); }, device: () => { location.href = `/devices/${r.device}?tab=jobs`; },
                again: () => run({ id: r.job, name: r.jobName, kind: r.kind }, { only: { id: r.device, name: r.deviceName }, done }), done: () => settle([asItem(r)], done),
            }[what])?.());
        });
        return tr;
    }

    window.bastionJobs = { menu, Page, Icons, KindIcons, Colors, Dash, url, get, post, act, send, quietly, raw, link, cell, under, when, clock, until, badge, status, output, next, swatch, action, errorLine, say, sheet, run, remove, toggle, cancel, settle, asItem, log, history };
})();
