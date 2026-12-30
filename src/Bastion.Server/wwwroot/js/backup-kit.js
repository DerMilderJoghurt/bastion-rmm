// Bastion RMM – Bausteine für Sicherungen (ab 0.102.0), gemeinsam für den Eintrag „Backup“ unter „Serverrollen“ (backup-tab.js), die Seite „Backups“ (backups.js) und das Inventar (area-backup.js).
//   ctx = { id, name, online, can(op), done(id), runs(job) }   das Gerät, bei dem ein Auftrag steht. done läuft nach jedem Auftrag, runs zeigt alle Läufe eines Auftrags
//   Ein Auftrag kann auf einem anderen Gerät laufen (job.on): Proxmox VE sichert auf einen Proxmox Backup Server.
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, copy, field, input } = window.bastionDom, { send, notice, size } = window.bastionAreas, menuItem = window.bastionMenu.item;
    const Area = 'sys.backup', Day = 864e5;
    const Icon = {
        play: 'M8 5v14l11-7z', stop: 'M7 7h10v10H7z', dots: 'M5 12h.01M12 12h.01M19 12h.01', list: 'M8 6h12M8 12h12M8 18h12M4 6h.01M4 12h.01M4 18h.01', warn: 'M12 3l10 18H2zM12 10v5M12 18h.01', copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
        go: 'M5 12h14M13 6l6 6-6 6', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', live: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', full: 'M4 6h16v5H4zM4 13h16v5H4zM8 8.5h.01M8 15.5h.01', off: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12', load: 'M12 4v11M7 11l5 5 5-5M5 20h14',
    };
    /** Zustand eines Auftrags oder Servers: Farbe, Text und Reihenfolge, das Schlimmste zuerst. */
    const States = { bad: ['bad', 'Fehlgeschlagen'], old: ['bad', 'Zu alt'], warn: ['warn', 'Mit Warnung'], new: ['outline', 'Noch kein Lauf'], run: ['info', 'Läuft'], unknown: ['outline', 'Unbekannt'], ok: ['ok', 'Erfolgreich'], off: ['outline', 'Ausgeschaltet'] };
    const Results = { ok: ['ok', 'Erfolgreich'], warn: ['warn', 'Mit Warnung'], bad: ['bad', 'Fehlgeschlagen'], run: ['info', 'Läuft'] };
    const Order = Object.keys(States), rank = s => { const i = Order.indexOf(s); return i < 0 ? Order.length : i; };
    const Modes = {
        normal: ['Normale Sicherung', 'Wie nach Zeitplan, meist nur die Änderungen.'],
        full: ['Aktives Vollbackup', 'Liest alles neu und beginnt eine neue Kette. Dauert länger und braucht mehr Platz am Ziel.'],
        standalone: ['Eigenständiges Vollbackup', 'Eine vollständige Sicherung neben der Kette, der Zeitplan läuft davon unberührt weiter.'],
    };
    const Tasks = ['prune', 'verify', 'gc', 'sync'], Offline = 'Das Gerät ist offline.';
    const Heavy = 'Die Sicherung läuft auf dem Gerät weiter, auch wenn du diese Seite schließt. Sie kann Gerät und Netz spürbar auslasten.';

    // ---------------- Texte ----------------
    const say = t => t ? window.bastionSay(t) : '';
    /** Text aus einem Programm oder von einem Gerät, den der Browser nicht übersetzt. */
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const clock = ms => new Date(ms).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });
    const dateOf = ms => new Date(ms).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    function dayOf(ms) {
        const days = Math.round((new Date(ms).setHours(0, 0, 0, 0) - new Date().setHours(0, 0, 0, 0)) / Day);
        return days === 0 ? say('Heute') : days === -1 ? say('Gestern') : days === 1 ? say('Morgen') : dateOf(ms);
    }
    const when = ms => ms ? `${dayOf(ms)}, ${clock(ms)}` : '';
    const span = ms => { const m = Math.max(0, Math.round(ms / 6e4)), h = Math.floor(m / 60), d = Math.floor(h / 24); return d > 1 ? `${d} Tage` : h ? `${h} Std. ${m % 60} Min.` : `${m} Min.`; };
    const length = s => s >= 3600 ? `${Math.floor(s / 3600)} Std. ${Math.floor(s % 3600 / 60)} Min.` : s >= 60 ? `${Math.floor(s / 60)} Min.` : `${s} Sek.`;
    const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;
    const badge = (cls, text) => el('span', 'badge nowrap ' + cls, text);

    // ---------------- Zellen ----------------
    const under = text => text && el('small', 'muted bk-under', text);
    const cell = (cls, value, filter, ...kids) => { const td = el('td', cls, ...kids); if (value !== undefined) td.dataset.sort = value ?? ''; if (filter !== undefined) td.dataset.filter = filter ?? ''; return td; };
    const none = () => el('span', 'muted', '—');
    const date = (ms, second, cls) => cell('nowrap', ms ?? 0, ms ? dayOf(ms) : '', ms ? el('span', cls, when(ms)) : none(), under(second));
    const amount = n => cell('nowrap', n ?? 0, n ? size(n) : '', n ? size(n) : none());
    function progress(job) {
        const known = job.percent !== null && job.percent !== undefined, bar = el('span', 'bk-bar' + (known ? '' : ' busy'), el('i'));
        if (known) bar.firstChild.style.width = `${job.percent}%`;
        return [badge('info', known ? `Läuft, ${job.percent} %` : 'Läuft'), bar];
    }
    const state = job => { const [cls, text] = States[job.state] ?? States.unknown; return cell('bk-state', rank(job.state), say(text), ...(job.state === 'run' ? progress(job) : [badge(cls, text)])); };
    /** Ein Balken je Lauf oder Tag, der neueste rechts. Leere stehen links, damit die Balken aller Zeilen untereinander enden. */
    function strip(marks, open, tip) {
        const box = el('span', 'bk-strip');
        for (let i = marks.length; i < 14; i++) box.append(el('i'));
        for (const m of marks) {
            if (!m) { box.append(el('i')); continue; }
            const b = el(open ? 'button' : 'i', m.tone);
            b.dataset.tip = tip ? tip(m) : [`${when(m.start)}: ${say(Results[m.tone]?.[1] ?? 'Unbekannt')}`, say(m.mode), say(m.duration), m.size && size(m.size), say(m.why), open && say('Klicken zeigt alle Einzelheiten.')].filter(Boolean).join('\n');
            if (open) { b.type = 'button'; b.setAttribute('aria-label', b.dataset.tip); b.addEventListener('click', e => { e.stopPropagation(); open(m); }); }
            box.append(b);
        }
        return box;
    }

    // ---------------- Was geht mit einem Auftrag ----------------
    const hostOf = (job, ctx) => job.on ?? ctx;
    /** Warum er sich nicht starten lässt. Leer = es geht. null = der Benutzer darf es nicht. */
    function locked(job, ctx) {
        if (!ctx.can(job.type === 'prune' ? 'prune' : 'start')) return null;
        if (job.locked) return job.locked;
        if (!job.modes) return 'Dieser Job lässt sich nur in seinem eigenen Programm starten.';
        return hostOf(job, ctx).online ? '' : Offline;
    }
    const stoppable = (job, ctx) => job.running && !!job.stops && ctx.can('stop');
    /** Aufträge ohne Sicherung oder mit einem Fehler. Nur bei Proxmox VE lassen sich einzelne Gäste nachholen. */
    const only = job => job.type === 'vzdump' && job.failed?.length ? job.failed : null;
    const about = (job, ctx) => { const host = hostOf(job, ctx); return el('p', 'muted', job.on ? 'Startet auf ' : `${job.product} auf `, raw('strong', null, host.name), job.target && ', Ziel: ', job.target && raw('span', null, job.target)); };
    const order = (job, more) => ({ product: job.product, id: job.id || null, name: job.title, type: job.type || null, ...more });

    /** Fenster mit Überschrift, in das auch ein eigener Kopf unter die Überschrift passt. */
    function dialog(title, cls = '') { const w = window.bastionDialog(title, 'bk-dialog ' + cls); w.d.dataset.noDraft = ''; w.content.dataset.noDirty = ''; return w; }
    function choices(list, value) {
        const box = el('div', 'ask-choices bk-choices');
        for (const [key, title, hint] of list) {
            const r = el('input'); r.type = 'radio'; r.name = 'bk-choice'; r.value = key; r.checked = key === value;
            box.append(el('label', 'ask-choice', r, el('span', null, el('strong', null, title), hint && el('span', 'muted fine', hint))));
        }
        return { box, get value() { return box.querySelector('input:checked').value; } };
    }
    async function run(w, ctx, host, op, data, text) {
        const old = w.ok.textContent;
        w.ok.disabled = true; w.ok.textContent = text;
        const r = await send({ id: host.id }, Area, op, data, { quiet: true });
        // Der Auftrag kann auf einem anderen Gerät laufen als dem, dessen Seite offen ist.
        window.bastionToast(r.message, r.ok ? r.queued ? 'info' : 'ok' : 'error', 5000, { title: host.name });
        w.ok.disabled = false; w.ok.textContent = old;
        if (r.ok) { w.d.close(); ctx.done?.(host.id, op, data); }
        return r;
    }

    function start(job, ctx, { mode = 'normal', failed = false } = {}) {
        if (job.type === 'prune') return prune(job, ctx);
        const w = dialog(`„${job.title}“ jetzt starten`), host = hostOf(job, ctx), modes = job.modes.split(' ').filter(m => Modes[m]), some = only(job);
        const pick = modes.length > 1 ? choices(modes.map(m => [m, ...Modes[m]]), modes.includes(mode) ? mode : modes[0]) : null;
        const who = some && choices([['all', 'Alle Maschinen dieses Jobs', 'Mit den Einstellungen des Jobs in Proxmox VE.'], ['failed', 'Nur die fehlgeschlagenen', some.map(g => g.name).join(', ')]], failed ? 'failed' : 'all');
        // Beim Veeam Agent steht die Kennung nicht immer im Protokoll.
        const id = job.product === 'Veeam Agent' && !job.id && job.note?.includes('Job-ID') ? input('', { mono: true, max: 40, placeholder: '00000000-0000-0000-0000-000000000000' }) : null;
        w.content.append(...[about(job, ctx), pick?.box, who?.box, id && field('Job-ID', id, 'Steht im Veeam Agent im letzten Schritt des Auftrags. Bei nur einem Auftrag kann das Feld leer bleiben.'),
            notice('info-box', Tasks.includes(job.type) ? 'Die Aufgabe läuft auf dem Server weiter, auch wenn du diese Seite schließt.' : Heavy)].filter(Boolean));
        w.ok.textContent = 'Jetzt starten';
        w.ok.addEventListener('click', () => run(w, ctx, host, 'start', order(job, { id: id?.value.trim() || job.id || null, mode: pick?.value ?? (modes[0] || 'normal'), only: who?.value === 'failed' ? some.map(g => g.id).join(',') : null }), 'Wird gestartet …'));
    }
    function stop(job, ctx) {
        const w = dialog(`„${job.title}“ abbrechen?`), host = hostOf(job, ctx), ways = job.stops.split(' ');
        const all = [['soft', 'Nach der aktuellen Maschine anhalten', 'Was schon fertig ist, bleibt gesichert.'], ['now', 'Sofort abbrechen', 'Die Maschine, die gerade läuft, hat für diesen Lauf keine Sicherung.']].filter(([k]) => ways.includes(k));
        const pick = all.length > 1 ? choices(all, all[0][0]) : null, facts = [job.percent != null && `Der Lauf ist bei ${job.percent} %.`, job.begun && `Er läuft seit ${span(Date.now() - job.begun)}.`].filter(Boolean);
        w.content.append(...[...facts.length ? [el('p', null, facts.map(say).join(' '))] : [], pick?.box ?? el('p', 'muted', all[0]?.[2] ?? ''),
            job.product === 'Cove Data Protection' && notice('warn-box', 'Cove kann nur alles auf einmal abbrechen: Alle laufenden Sicherungen dieses Geräts enden.'),
            job.next && notice('info-box', `Der nächste Termin bleibt: ${when(job.next)} Uhr.`)].filter(Boolean));
        w.cancel.textContent = 'Weiterlaufen lassen'; w.ok.textContent = 'Lauf abbrechen'; w.ok.classList.add('danger-solid');
        w.ok.addEventListener('click', () => run(w, ctx, host, 'stop', order(job, { mode: pick?.value ?? all[0]?.[0] ?? 'now' }), 'Wird abgebrochen …'));
    }
    /** Aufräumen löscht Sicherungen. Vorher rechnet der Server aus, welche. */
    async function prune(job, ctx) {
        const w = dialog(`„${job.title}“ jetzt starten`), host = hostOf(job, ctx), box = el('div', 'bk-stack', el('p', 'muted', 'Bastion prüft, welche Sicherungen wegfallen würden …'));
        w.content.append(about(job, ctx), box); w.ok.textContent = 'Jetzt löschen'; w.ok.classList.add('danger-solid'); w.ok.disabled = true;
        const r = await send({ id: host.id }, Area, 'preview', order(job, { mode: 'normal' }), { quiet: true });
        if (!w.d.isConnected) return;
        const p = r.data;
        if (!r.ok || !p) { box.replaceChildren(notice('error-box', el('strong', null, 'Die Vorschau hat nicht geklappt.'), el('p', null, r.message || 'Der Server hat nicht geantwortet.'), el('p', null, 'Ohne Vorschau startet Bastion das Aufräumen nicht.'))); return; }
        if (!p.remove && !p.partial) { box.replaceChildren(notice('info-box', `Gerade gibt es nichts aufzuräumen, alle ${p.total} Sicherungen bleiben.`), p.keep && el('p', 'muted fine', `Regeln des Jobs: ${p.keep}`)); w.ok.hidden = true; w.cancel.textContent = 'Schließen'; return; }
        const list = raw('pre', 'logs-view bk-log', p.items.join('\n')); list.hidden = true;
        box.replaceChildren(...[
            notice('warn-box', el('strong', null, `${p.partial ? 'Mindestens ' : ''}${count(p.remove, 'alte Sicherung wird gelöscht.', 'alte Sicherungen werden gelöscht.')}`), el('p', null, 'Das lässt sich nicht rückgängig machen.')),
            facts([['Gelöscht werden', `${p.remove} von ${p.total} Sicherungen`], ['Betroffen', count(p.groups, 'Gruppe', 'Gruppen')], p.guarded && ['Geschützt', `${p.guarded}, bleiben erhalten`], p.keep && ['Regeln des Jobs', p.keep]]),
            p.partial && el('p', 'muted fine', 'Die Zeit reichte nicht für alle Gruppen, es können also mehr sein.'), p.items.length && button('Liste ansehen', 'secondary small', b => { list.hidden = !list.hidden; b.textContent = list.hidden ? 'Liste ansehen' : 'Liste ausblenden'; }), list].filter(Boolean));
        w.ok.textContent = p.partial ? 'Jetzt löschen' : `${p.remove} löschen`; w.ok.disabled = false;
        w.ok.addEventListener('click', () => run(w, ctx, host, 'prune', order(job, { mode: 'normal' }), 'Wird gestartet …'));
    }
    /** Anmeldung für ein Programm, das ohne nichts verrät. Bastion speichert sie nicht, sie bleibt verschlüsselt auf dem Gerät. */
    function login(product, ctx) {
        const w = dialog(`Anmeldung für ${product}`), user = input('', { max: 200 }), pass = input('', { type: 'password', max: 200 });
        pass.autocomplete = 'new-password';
        w.content.append(field('Benutzer', user), field('Kennwort', pass), notice('info-box', 'Die Anmeldung bleibt verschlüsselt auf dem Gerät. Bastion speichert sie nicht und schreibt sie in kein Protokoll.'));
        w.actions.prepend(button('Anmeldung entfernen', 'secondary danger-text', async () => { if (await window.bastionConfirm(`Die Anmeldung für ${product} auf ${ctx.name} entfernen? Bastion kann das Programm danach nicht mehr abfragen.`, { ok: 'Entfernen', danger: true })) run(w, ctx, ctx, 'login', { product, user: null, password: null }, 'Wird ausgeführt …'); }), el('span', 'remote-spacer'));
        w.ok.textContent = 'Speichern';
        w.ok.addEventListener('click', () => { if (!user.value.trim() || !pass.value) { window.bastionToast('Benutzer und Kennwort dürfen nicht leer sein.', 'error'); (user.value.trim() ? pass : user).focus(); return; } run(w, ctx, ctx, 'login', { product, user: user.value.trim(), password: pass.value }, 'Wird gespeichert …'); });
    }

    // ---------------- Ein Lauf ausführlich ----------------
    function facts(rows) {
        const dl = el('dl', 'bk-facts');
        for (const [name, value, own] of rows.filter(Boolean)) dl.append(el('dt', null, name), el('dd', own || null, value));
        if (dl.lastChild) for (const dd of dl.querySelectorAll('dd.mono')) dd.translate = false;
        return dl;
    }
    const helpBox = (help, tone) => help?.cause || help?.text ? notice(tone === 'warn' ? 'warn-box' : 'error-box', help.cause && el('strong', null, help.cause), help.text && el('p', null, help.text), help.steps?.length && el('p', null, el('b', null, 'Was hilft:')), help.steps?.length && el('ol', null, ...help.steps.map(s => el('li', null, s)))) : null;
    const Broken = /\b(error|failed|failure|fatal|fehler|fehlgeschlagen)\b/i, Shaky = /\b(warn|warning|warnung)\b/i;
    function logView(text) {
        const pre = raw('pre', 'logs-view bk-log');
        for (const line of text.split('\n')) pre.append(Broken.test(line) ? el('span', 'bad', line) : Shaky.test(line) ? el('span', 'warn', line) : line, '\n');
        return pre;
    }
    function save(name, text) {
        const a = el('a'); a.href = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' })); a.download = name.replace(/[^\p{L}\p{N}._ -]/gu, '_') + '.txt';
        a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    }
    /** run = { title, product, start }, den Rest holt der Klick. device = Gerät, bei dem der Lauf gespeichert ist. */
    async function details(item, device, ctx, job) {
        let d;
        try { d = await call(`/devices/${device.id}?handler=BackupRun&${new URLSearchParams({ product: item.product, title: item.title, start: item.start, job: item.id ?? '' })}`); }
        catch { window.bastionToast('Die Einzelheiten konnten nicht geladen werden.', 'error'); return; }
        const r = d.run, w = window.bastionDialog(`${job?.title ?? item.title}, ${when(r.start)}`, 'wide bk-dialog bk-run'), [cls, text] = Results[r.tone] ?? ['outline', r.state || 'Unbekannt'];
        w.d.dataset.noDraft = '';
        const objects = (d.objects || '').split('\n').filter(Boolean).map(line => { const [name, tone, processed, read, sent, seconds, note] = line.split('\t'); return { name, tone, processed: +processed, read: +read, sent: +sent, seconds: +seconds, note }; });
        const panes = [['Übersicht', el('div', 'bk-stack', ...[
            r.tone === 'bad' || r.tone === 'warn' ? helpBox(d.help, r.tone) ?? (r.note ? null : notice(r.tone === 'warn' ? 'warn-box' : 'error-box', 'Das Programm nennt keinen Grund. Mehr steht dort in seinem eigenen Protokoll.')) : null,
            facts([['Ergebnis', badge(cls, text)], ['Beginn', `${when(r.start)} Uhr`], r.duration && ['Dauer', [say(r.duration), r.end && `${say('bis')} ${clock(r.end)}`].filter(Boolean).join(', ')], r.mode && ['Art', r.mode], r.size && ['Menge', size(r.size)],
                r.processed && ['Verarbeitet', size(r.processed)], r.read && ['Gelesen', size(r.read)], r.sent && ['Übertragen', size(r.sent)], r.speed && ['Tempo', `${size(r.speed)}/s`], r.neck && ['Engpass', r.neck], r.target && ['Ziel', r.target, 'mono'], ['Programm', r.product],
                d.good && ['Letzter guter Lauf', `${when(d.good)} Uhr`], r.note && [`Meldung von ${r.product}`, r.note, 'mono bk-lines']]),
        ].filter(Boolean))]];
        if (objects.length) panes.push([`Maschinen (${objects.length})`, el('div', 'bk-machines', ...objects.map(o => el('div', 'bk-machine', el('span', null, raw('strong', null, o.name), el('small', 'muted', [o.processed && `${say('Verarbeitet')}: ${size(o.processed)}`, o.sent && `${say('Übertragen')}: ${size(o.sent)}`, o.seconds && say(length(o.seconds))].filter(Boolean).join(' · ')), o.note && el('small', 'bk-why ' + (o.tone === 'bad' ? 'bad' : o.tone === 'warn' ? 'warn' : ''), say(o.note))), Results[o.tone] && badge(...Results[o.tone]))))]);
        if (d.log) panes.push(['Protokoll', logView(d.log)]);
        if (panes.length > 1) {
            const nav = el('nav', 'tabs bk-tabs');
            panes.forEach(([name, pane], i) => { const a = button(name, '', () => show(i)); a.className = ''; pane.hidden = i > 0; nav.append(a); });
            const show = i => panes.forEach(([, pane], n) => { pane.hidden = n !== i; nav.children[n].classList.toggle('active', n === i); nav.children[n].setAttribute('aria-pressed', n === i); });
            show(0); w.content.append(nav);
        }
        w.content.append(...panes.map(p => p[1]));
        const all = [`${item.title}, ${device.name}`, `${say('Beginn')}: ${when(r.start)}`, `${say('Ergebnis')}: ${say(text)}`, r.target && `${say('Ziel')}: ${r.target}`, r.note && '\n' + r.note, objects.length && '\n' + objects.map(o => [o.name, say(Results[o.tone]?.[1]), o.note].filter(Boolean).join(': ')).join('\n')].filter(Boolean).join('\n');
        w.ok.remove(); w.cancel.textContent = 'Schließen';
        w.actions.prepend(...[button('Meldung kopieren', 'secondary', () => copy(all)), d.log && button('Protokoll speichern', 'secondary', () => save(`${item.title} ${new Date(r.start).toISOString().slice(0, 16).replace(/[T:]/g, '-')}`, `${all}\n\n${d.log}`)), el('span', 'remote-spacer')].filter(Boolean));
        if (job && !job.running && locked(job, ctx) === '') w.actions.append(button(r.tone === 'bad' ? 'Noch einmal starten …' : 'Jetzt starten …', '', () => { w.d.close(); start(job, ctx, { failed: r.tone === 'bad' && !!only(job) }); }));
    }
    const mark = (job, ctx) => m => details({ title: job.title, product: job.product, start: m.start, id: job.id }, hostOf(job, ctx), ctx, job);

    // ---------------- Menü und Zeile ----------------
    /** Was sich mit einem Auftrag machen lässt, für den Rechtsklick und die drei Punkte. */
    function actions(job, ctx) {
        const why = locked(job, ctx), off = why === null ? 'Dafür fehlt dir das Recht.' : job.running ? 'Der Job läuft gerade.' : why, last = job.marks?.at(-1), bad = job.marks?.findLast(m => m.tone === 'bad'), list = [], host = hostOf(job, ctx);
        list.push({ key: 'start', icon: Icon.play, label: 'Jetzt starten …', off, run: () => start(job, ctx) });
        if (only(job)) list.push({ key: 'failed', icon: Icon.play, label: 'Nur die fehlgeschlagenen starten …', off, run: () => start(job, ctx, { failed: true }) });
        if (job.modes.split(' ').includes('full')) list.push({ key: 'full', icon: Icon.full, label: 'Aktives Vollbackup …', off, run: () => start(job, ctx, { mode: 'full' }) });
        if (job.running) list.push({ key: 'stop', icon: Icon.stop, label: 'Abbrechen …', danger: true, off: !ctx.can('stop') ? 'Dafür fehlt dir das Recht.' : !job.stops ? 'Dieser Lauf lässt sich von hier aus nicht abbrechen.' : host.online ? '' : Offline, run: () => stop(job, ctx) });
        list.push({ group: 1, key: 'last', icon: Icon.list, label: 'Letzten Lauf ansehen', off: last ? '' : 'Es gibt noch keinen Lauf.', run: () => mark(job, ctx)(last) });
        if (bad) list.push({ group: 1, key: 'error', icon: Icon.warn, label: 'Letzten Fehler ansehen', run: () => mark(job, ctx)(bad) });
        if (ctx.runs) list.push({ group: 1, key: 'runs', icon: Icon.list, label: 'Alle Läufe dieses Jobs', run: () => ctx.runs(job) });
        if (job.why || job.note) list.push({ group: 2, key: 'copy', icon: Icon.copy, label: 'Meldung kopieren', run: () => copy([`${job.title}, ${host.name}`, say(job.why), job.note !== job.why && job.note].filter(Boolean).join('\n')) });
        if (job.on) list.push({ group: 2, key: 'host', icon: Icon.go, label: `${host.name} öffnen`, run: () => { location.href = `/devices/${host.id}?tab=backup`; } });
        return list;
    }
    function menu(x, y, title, list) {
        const groups = new Map();
        for (const a of list) { const g = a.group ?? 0; if (!groups.has(g)) groups.set(g, []); groups.get(g).push(menuItem(a.key, a.icon, a.label, window.bastionMenu.off(a.off), a.danger ? 'danger-text' : '')); }
        window.bastionMenu(x, y, title, [...groups].sort((a, b) => a[0] - b[0]).map(([, items]) => items.join('')), key => list.find(a => a.key === key)?.run());
    }
    /** Rechtsklick und drei Punkte an einer Zeile. */
    function wire(tr, title, list) {
        tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('a[href]')) return; e.preventDefault(); menu(e.clientX, e.clientY, title, list()); });
        return iconButton(Icon.dots, 'Mehr', b => { const r = b.getBoundingClientRect(); menu(r.right - 240, r.bottom + 4, title, list()); });
    }
    function playButton(job, ctx) {
        if (job.running) { if (!stoppable(job, ctx)) return null; const b = iconButton(Icon.stop, hostOf(job, ctx).online ? 'Abbrechen …' : Offline, () => stop(job, ctx)); b.disabled = !hostOf(job, ctx).online; return b; }
        const why = locked(job, ctx);
        if (why === null) return null;
        const b = iconButton(Icon.play, why || 'Jetzt starten …', () => start(job, ctx)); b.disabled = !!why;
        return disabled(b);
    }
    /** Ein gesperrter Knopf nimmt keine Maus an, den Grund zeigt deshalb seine Hülle. */
    function disabled(b) { if (!b.disabled) return b; const box = el('span', 'bk-off', b); box.dataset.tip = b.dataset.tip; delete b.dataset.tip; return box; }

    const Heads = ['Job', 'Status', 'Letzter Lauf', 'Letzte 14 Läufe', 'Menge', 'Nächster Lauf', 'Ziel', ''];
    function heads(names) { return el('tr', null, ...names.map(n => { const th = el('th', n ? null : 'live-actions', n); if (!n || n.startsWith('Letzte 14')) { th.dataset.filter = 'off'; th.dataset.sort = 'off'; } return th; })); }
    /** Eine Zeile je Auftrag. place steht unter dem Namen, auf der Seite „Backups“ der Server. */
    function row(job, ctx, place) {
        const tr = el('tr'), last = job.running && job.begun ? job.begun : job.marks?.at(-1)?.start ?? job.last, tone = job.state === 'bad' || job.state === 'old' ? 'bad' : 'warn';
        const late = job.state === 'old' && job.good ? `Letzte gute Sicherung: ${when(job.good)}` : null;
        const name = cell('bk-job', job.title, job.title, raw('strong', null, job.title), place ? place() : under(job.category ?? job.product), !job.running && ['bad', 'warn', 'old'].includes(job.state) && (job.why || late) && el('small', 'bk-why ' + tone, late ?? job.why));
        tr.append(name, state(job), date(last, job.running ? job.begun && `läuft seit ${span(Date.now() - job.begun)}` : job.duration), cell('bk-runs', undefined, undefined, strip(job.marks ?? [], mark(job, ctx))), amount(job.size),
            job.next ? date(job.next, job.plan) : cell('bk-plan', 0, say(job.plan), job.plan || none()), cell('bk-target', undefined, job.target ?? '', job.target ? raw('span', null, job.target) : none()));
        const more = wire(tr, job.title, () => actions(job, ctx));
        tr.append(el('td', 'live-actions', playButton(job, ctx), more));
        if (job.marks?.length) { tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) mark(job, ctx)(job.marks.at(-1)); }); }
        return tr;
    }

    // ---------------- Fortschritt ----------------
    const plain = t => (t || '').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '_');
    // Im Namen des Protokolls ersetzt Veeam Leer- und Sonderzeichen.
    const same = (p, job) => p.product === job.product && (p.id && job.id ? p.id.toLowerCase() === job.id.toLowerCase() : plain(p.name) === plain(job.title));
    /** Fragt ein Gerät, was gerade läuft. null = keine brauchbare Antwort. */
    async function ask(id) {
        const r = await send({ id }, Area, 'progress', {}, { quiet: true });
        return r.ok && r.data && !(r.data.loading && !r.data.jobs.length) ? r.data : null;
    }
    /** Trägt die Antwort in die Aufträge ein. Liefert { changed, ended }: ended = etwas ist fertig oder neu, der Stand muss neu gelesen werden. */
    function apply(jobs, live) {
        let changed = false, ended = live.jobs.some(p => !jobs.some(j => same(p, j)));
        for (const job of jobs) {
            const now = live.jobs.find(p => same(p, job));
            if (now) {
                if (!job.running) { job.running = true; job.begun = null; job.state = 'run'; changed = true; }
                if (job.percent !== now.percent) { job.percent = now.percent; changed = true; }
            } else if (job.running && !live.loading) { ended = changed = true; job.running = false; job.percent = null; job.state = 'unknown'; }
        }
        return { changed, ended: ended && !live.loading };
    }

    window.bastionBackups = { Icon, States, Results, Tasks, Heads, Offline, rank, say, raw, when, dayOf, span, size, count, badge, under, cell, none, date, amount, state, progress, strip, heads, row, wire, menu, actions, start, stop, prune, login, details, helpBox, locked, only, hostOf, order, dialog, disabled, ask, apply };
})();
