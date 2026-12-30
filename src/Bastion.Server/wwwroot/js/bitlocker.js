// BitLocker am Gerät: Wiederherstellungsschlüssel (ab 0.55.0) und Steuerung je Laufwerk (ab 0.57.0).
// Die Liste kommt ohne Schlüssel, erst ein Klick auf Auge oder Kopieren holt den einen. Den Stand meldet das Gerät selbst.
(() => {
    const dialog = document.getElementById('bitlocker-dialog');
    if (!dialog) return;
    const list = dialog.querySelector('[data-bl-list]');
    const can = { keys: dialog.dataset.keys === '1', manage: dialog.dataset.manage === '1' }; const may = what => window.bastionMay('bitlocker.manage.' + what);
    let online = dialog.dataset.online === '1', changed = false;
    const Poll = 5000;
    const Dots = '••••••-••••••-••••••-••••••';
    const I = {
        eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z', off: 'M3 3l18 18M10.6 5.1A10 10 0 0 1 12 5c6 0 10 7 10 7a17 17 0 0 1-3 3.6M6.2 6.2C3.6 8 2 12 2 12s4 7 10 7a9.6 9.6 0 0 0 4-.9M9.9 9.9a3 3 0 0 0 4.2 4.2',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
    };
    const States = {
        off: ['Nicht verschlüsselt', 'warn'], on: ['Schutz an', 'ok'], suspended: ['Schutz angehalten', 'bad'], encrypting: ['Wird verschlüsselt', 'info'], decrypting: ['Wird entschlüsselt', 'warn'],
        encryptpaused: ['Verschlüsselung unterbrochen', 'warn'], decryptpaused: ['Entschlüsselung unterbrochen', 'warn'], waiting: ['Wartet auf Aktivierung', 'warn'], testpending: ['Startet nach Neustart', 'info'], locked: ['Gesperrt', ''],
    };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const date = v => new Date(v).toLocaleString(bastionLang.words, { dateStyle: 'medium', timeStyle: 'short' });
    const toast = (m, k) => window.bastionToast?.(m, k);
    let cards = new Map(), run = 0, timer = 0, busy = false, home = false;

    async function post(handler, values) {
        const body = new URLSearchParams({ ...values, __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value });
        const r = await fetch(`${dialog.dataset.base}?handler=${handler}`, { method: 'POST', body });
        if (r.status === 403 || r.redirected) throw new Error(window.bastionDenied());
        if (!r.ok) throw new Error('Das hat nicht geklappt. Lade die Seite neu und versuche es noch einmal.');
        const res = await r.json();
        if (!res.ok) throw new Error(res.message);
        return res;
    }
    function fact(name, value) { const d = el('div'); d.append(el('dt', null, name), typeof value === 'string' ? el('dd', null, value) : value); return d; }

    // ---- Schlüssel ----
    function keyLine(v, from = { handler: 'BitLockerKey', values: {}, seen: 'Zuletzt gemeldet' }) {
        const box = el('div', 'bl-keybox'), facts = el('dl', 'bl-facts'), id = el('dd');
        id.append(el('code', null, v.keyId));
        facts.append(fact('Schlüssel-ID', id), v.seen ? fact(from.seen, date(v.seen)) : '');
        const line = el('div', 'bl-key'), text = el('code', 'bl-secret', Dots);
        const eye = el('button', 'icon-button'), copy = el('button', 'icon-button');
        eye.type = copy.type = 'button'; eye.innerHTML = ico(I.eye); copy.innerHTML = ico(I.copy);
        let hideTimer = 0;
        const label = (b, t) => { b.setAttribute('aria-label', t); b.dataset.tip = t; };
        const hide = () => { clearTimeout(hideTimer); text.textContent = Dots; delete text.dataset.shown; eye.innerHTML = ico(I.eye); label(eye, 'Schlüssel anzeigen'); };
        label(eye, 'Schlüssel anzeigen'); label(copy, 'Schlüssel kopieren');
        eye.addEventListener('click', async () => {
            if (text.dataset.shown) { hide(); return; }
            eye.disabled = true;
            try {
                const { key } = await post(from.handler, { ...from.values, key: v.id, copy: 'false' });
                if (!dialog.open || !text.isConnected) return;
                text.textContent = key; text.dataset.shown = '1'; eye.innerHTML = ico(I.off); label(eye, 'Schlüssel verbergen');
                hideTimer = setTimeout(hide, 60000); // nach einer Minute wieder verdecken, zum Abtippen reicht das
            } catch (e) { toast(e.message, 'error'); } finally { eye.disabled = false; }
        });
        copy.addEventListener('click', async () => {
            if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
            copy.disabled = true;
            try { await navigator.clipboard.writeText((await post(from.handler, { ...from.values, key: v.id, copy: 'true' })).key); toast('Schlüssel kopiert.', 'ok'); }
            catch (e) { toast(e.name === 'NotAllowedError' ? 'Der Browser hat das Kopieren nicht erlaubt.' : e.message, 'error'); } finally { copy.disabled = false; }
        });
        line.append(text, eye, copy); box.append(facts, line);
        return box;
    }
    /** Schlüssel, die nur in Entra liegen. Gefragt wird Microsoft erst nach einem Klick, denn auch dort steht jeder Abruf im Protokoll. */
    function entra() {
        const d = el('details', 'bl-old'), box = el('div'); d.dataset.part = 'entra'; d.append(el('summary', null, 'Schlüssel aus Microsoft 365'), box); let asked = false;
        const Kinds = { operatingSystemVolume: 'Windows-Laufwerk', fixedDataVolume: 'Datenlaufwerk', removableDataVolume: 'Wechseldatenträger' };
        d.addEventListener('toggle', async () => {
            if (!d.open || asked) return; asked = true; box.replaceChildren(el('p', 'muted', 'Wird geladen …'));
            let r; try { r = await json('BitLockerEntra'); } catch { r = { ok: false, message: 'Microsoft hat nicht geantwortet.' }; }
            if (!r.ok) { asked = false; box.replaceChildren(el('p', 'notice', r.message)); return; }
            box.replaceChildren(...r.keys.length ? r.keys.map(k => { const s = el('section', 'bl-volume'), head = el('div', 'bl-head'); head.append(el('strong', null, Kinds[k.volume] ?? 'Laufwerk'), el('span', 'badge outline', 'Aus Entra')); s.append(head, keyLine({ id: k.id, keyId: k.id, seen: k.at }, { handler: 'BitLockerEntraKey', values: { tenant: k.tenant }, seen: 'Hinterlegt am' })); return s; }) : [el('p', 'muted', 'In Entra liegt zu diesem Gerät kein Schlüssel.')]);
        });
        return d;
    }
    const oldKey = v => {
        const box = el('section', 'bl-volume'), head = el('div', 'bl-head');
        head.append(el('strong', null, v.drive), el('span', 'muted', v.label || ''), el('span', 'badge', 'Früherer Schlüssel'));
        if (can.manage && may('forget')) {
            const b = el('button', 'button ghost small danger', 'Löschen'); b.type = 'button';
            b.addEventListener('click', async () => {
                if (!await window.bastionConfirm(`Laufwerk ${v.drive}, Schlüssel-ID ${v.keyId}. Lässt sich mit diesem Schlüssel noch etwas entsperren, zum Beispiel ein altes Image oder eine ausgebaute Festplatte, ist das danach nicht mehr möglich. Das Löschen lässt sich nicht rückgängig machen.`, { title: 'Früheren Schlüssel löschen?', ok: 'Löschen', danger: true })) return;
                try { toast((await post('BitLockerForget', { key: v.id })).message, 'ok'); await stored(run); } catch (e) { toast(e.message, 'error'); }
            });
            head.append(b);
        }
        box.append(head, keyLine(v));
        return box;
    };

    // ---- Verlauf ----
    // Nennt nur die Kennung, nie den Schlüssel.
    function history(items) {
        const Kinds = { add: ['Neu', 'ok'], remove: ['Entfernt', 'bad'], change: ['Geändert', 'info'] };
        const wrap = el('div', 'table-scroll bl-history'), table = el('table', 'devices live-table'), head = el('tr'), body = el('tbody'), thead = el('thead');
        head.append(...['Bemerkt', 'Was', 'Laufwerk', 'Vorher', 'Nachher'].map(t => el('th', null, t)));
        for (const h of items) {
            const tr = el('tr'), what = el('td'), [label, tone] = Kinds[h.kind] ?? [h.kind, ''];
            what.append(el('span', 'badge ' + tone, label));
            tr.append(el('td', 'nowrap', date(h.at)), what, el('td', null, h.name.replace(/^Laufwerk /, '')), el('td', 'muted mono fine', h.before || '–'), el('td', 'mono fine', h.after || '–'));
            body.append(tr);
        }
        thead.append(head); table.append(thead, body); wrap.append(table);
        return wrap;
    }

    // ---- Laufwerk ----
    // Schlüssel, Stand und Rückfrage sind getrennte Teile: Die laufende Abfrage erneuert nur den Stand.
    function card(drive) {
        const box = el('section', 'bl-volume'), state = el('div'), keys = el('div'), panel = el('div', 'bl-panel'), actions = el('div', 'bl-actions');
        panel.hidden = true;
        box.append(state, keys, panel, actions);
        list.append(box);
        const c = { box, drive, rows: [], live: null, sign: '' };

        c.setKeys = rows => {
            c.rows = rows;
            keys.replaceChildren(...(can.keys ? rows.filter(r => r.hasKey).map(keyLine) : []));
        };
        c.show = live => {
            c.live = live;
            const last = c.rows[0] ?? {};
            const name = live?.state ?? last.state ?? (last.protected === true ? 'on' : last.method === '' ? 'off' : null);
            const [label, tone] = States[name] ?? (last.protected === false ? ['Schutz aus', 'warn'] : ['Schutz unbekannt', '']);
            const head = el('div', 'bl-head'), facts = el('dl', 'bl-facts'), method = live ? live.method : last.method;
            head.append(el('strong', null, drive), el('span', 'muted', live?.label || last.label || ''));
            if (live?.kind === 'os') head.append(el('span', 'badge outline', 'Windows'));
            if (live?.kind === 'removable') head.append(el('span', 'badge outline', 'Wechseldatenträger'));
            head.append(el('span', 'badge bl-state ' + tone, label));
            facts.append(fact('Verschlüsselung', method == null ? 'unbekannt' : method || 'nicht verschlüsselt'));
            if (live?.kind === 'data' && live.state !== 'off') facts.append(fact('Automatisch entsperren', live.autoUnlock ? 'Ja' : 'Nein'));
            if (live?.state === 'suspended') facts.append(fact('Läuft weiter', live.restarts == null ? 'unbekannt' : live.restarts === 0 ? 'erst, wenn jemand fortsetzt' : live.restarts === 1 ? 'nach dem nächsten Neustart' : `nach ${live.restarts} Neustarts`));
            state.replaceChildren(head, facts);
            if (live && ['encrypting', 'decrypting', 'encryptpaused', 'decryptpaused'].includes(live.state)) {
                const line = el('div', 'bl-progress'), bar = el('div', 'bl-bar'), fill = el('span');
                // Beim Entschlüsseln zählt Windows rückwärts, der Balken zeigt trotzdem den Fortschritt.
                const done = live.state.startsWith('decrypt') ? 100 - live.percent : live.percent;
                bar.setAttribute('role', 'progressbar'); bar.setAttribute('aria-valuenow', done); bar.setAttribute('aria-valuemin', 0); bar.setAttribute('aria-valuemax', 100); bar.setAttribute('aria-label', `${label} (${drive})`);
                fill.style.width = done + '%'; bar.append(fill); line.append(bar, el('strong', null, done + ' %'));
                state.append(line);
            }
            if (live?.notice) state.append(el('p', 'bl-hint warn', live.notice));
            if (name === 'suspended') state.append(el('p', 'bl-hint warn', 'Solange der Schutz angehalten ist, lässt sich das Laufwerk ohne Schlüssel lesen.'));
            if (name === 'waiting') state.append(el('p', 'bl-hint', 'Windows hat das Laufwerk schon verschlüsselt, aber noch nicht geschützt. „Schutz einschalten“ sichert den Schlüssel und schaltet ihn ein.'));
            if (can.keys && name && !['off', 'locked'].includes(name) && !c.rows.some(r => r.hasKey)) state.append(el('p', 'bl-hint', 'In Bastion liegt noch kein Wiederherstellungsschlüssel für dieses Laufwerk.'));
            const sign = JSON.stringify(live && [live.state, live.kind, live.encryptIssue, live.decryptIssue, live.storedUnlockKeys]);
            if (sign !== c.sign) { c.sign = sign; close(); renderActions(); }
        };
        const close = () => { panel.hidden = true; panel.replaceChildren(); actions.hidden = false; };

        function renderActions() {
            actions.replaceChildren();
            const d = c.live;
            if (!can.manage || !d || d.kind === 'removable') return;
            const add = (text, open, issue, cls = 'secondary', need = 'encrypt') => {
                if (!may(need)) return;
                const b = el('button', 'button ' + cls, text); b.type = 'button';
                if (issue) b.disabled = true; else b.addEventListener('click', open);
                actions.append(b);
                if (issue) actions.append(el('p', 'bl-hint', issue));
            };
            if (d.state === 'off') add('Verschlüsseln …', start, d.encryptIssue, '');
            if (d.state === 'testpending') add('Sofort verschlüsseln …', start, d.encryptIssue);
            if (d.state === 'waiting') add('Schutz einschalten', () => act('encrypt'), d.encryptIssue, '');
            if (d.state === 'encryptpaused') add('Verschlüsselung fortsetzen', () => act('encrypt'), d.encryptIssue, '');
            if (d.state === 'suspended') add('Schutz fortsetzen', () => act('resume'), null, '', 'suspend');
            if (d.state === 'on') add('Schutz anhalten …', suspend, null, 'secondary', 'suspend');
            if (['on', 'suspended', 'waiting', 'encrypting', 'encryptpaused', 'decryptpaused'].includes(d.state)) add(d.state === 'decryptpaused' ? 'Entschlüsselung fortsetzen …' : 'Entschlüsseln …', decrypt, d.decryptIssue, 'danger', 'decrypt');
        }

        // ---- Rückfragen ----
        function ask(title, parts, ok, cls, go) {
            const buttons = el('div', 'bl-buttons'), yes = el('button', 'button ' + cls, ok), no = el('button', 'button secondary', 'Abbrechen');
            yes.type = no.type = 'button';
            no.addEventListener('click', close); yes.addEventListener('click', go);
            buttons.append(no, yes);
            panel.replaceChildren(el('strong', 'bl-title', title), ...parts, buttons);
            panel.hidden = false; actions.hidden = true;
            panel.scrollIntoView({ block: 'nearest' });
            return yes;
        }
        function choice(name, options) {
            const set = el('div', 'bl-choice'); set.setAttribute('role', 'radiogroup');
            options.forEach(([value, title, text], i) => {
                const l = el('label'), input = el('input'), t = el('span');
                input.type = 'radio'; input.name = `bl-${name}-${drive[0]}`; input.value = value; input.checked = i === 0;
                t.append(el('strong', null, title), el('small', null, text)); l.append(input, t); set.append(l);
            });
            set.value = () => set.querySelector('input:checked').value;
            return set;
        }
        function start() {
            const os = c.live.kind === 'os', now = c.live.state === 'testpending';
            const space = choice('space', [['used', 'Nur belegter Speicher', 'Schnell. Richtig für neue oder frisch installierte Geräte.'], ['full', 'Ganzes Laufwerk', 'Dauert länger. Erfasst auch Reste gelöschter Dateien auf schon länger genutzten Geräten.']]);
            const when = os && !now ? choice('when', [['now', 'Sofort beginnen', 'Das Gerät lässt sich dabei weiter benutzen.'], ['test', 'Nach Neustart mit Hardwaretest', 'Windows prüft beim nächsten Neustart zuerst, ob der TPM-Chip das Laufwerk entsperren kann.']]) : null;
            const info = el('p', 'fine', os ? 'Entsperrt wird beim Start automatisch über den TPM-Chip, ohne PIN.' : 'Entsperrt wird nach dem Start automatisch, solange das Systemlaufwerk verschlüsselt ist.');
            info.append(' Bastion sichert zuerst den Wiederherstellungsschlüssel. Klappt das nicht, bleibt das Laufwerk unverändert.');
            const unofficial = home ? el('p', 'bl-hint warn', 'Auf diesem Gerät läuft Windows Home. Microsoft bietet BitLocker dort nicht offiziell an. Bastion versucht es trotzdem und zeigt dir, was Windows dazu meldet. Am Laufwerk ändert sich nur etwas, wenn der Schlüssel vorher gesichert ist.') : null;
            ask(`${drive} verschlüsseln?`, [...(unofficial ? [unofficial] : []), space, ...(when ? [when] : []), info], 'Verschlüsseln', '', () => act('encrypt', { full: space.value() === 'full', test: when?.value() === 'test' }));
        }
        function suspend() {
            const os = c.live.kind === 'os', field = el('label', 'field', 'Anhalten'), select = el('select', 'select');
            const options = os ? [[1, 'bis zum nächsten Neustart'], ...Array.from({ length: 14 }, (_, i) => [i + 2, `für ${i + 2} Neustarts`]), [0, 'bis jemand den Schutz fortsetzt']] : [[0, 'bis jemand den Schutz fortsetzt']];
            select.append(...options.map(([v, t]) => new Option(t, v))); field.append(select);
            ask(`Schutz von ${drive} anhalten?`, [el('p', 'fine', 'Das Laufwerk bleibt verschlüsselt, lässt sich in dieser Zeit aber ohne Schlüssel lesen. Sinnvoll zum Beispiel vor einem BIOS-Update.'), field], 'Anhalten', '', () => act('suspend', { restarts: select.value }));
        }
        function decrypt() {
            const parts = [el('p', 'fine', 'Danach sind die Daten auf dem Laufwerk ungeschützt. Der Schutz ist sofort aus, das Entschlüsseln läuft im Hintergrund weiter. Gespeicherte Wiederherstellungsschlüssel bleiben in Bastion.')];
            let check = null;
            if (c.live.storedUnlockKeys) {
                const l = el('label', 'check'); check = el('input'); check.type = 'checkbox';
                l.append(check, el('span', null, `Auf ${drive} liegen noch Schlüssel zum automatischen Entsperren von Laufwerken, die gerade nicht angeschlossen sind. Diese Schlüssel löschen.`));
                parts.push(l);
            }
            const yes = ask(`${drive} dauerhaft entschlüsseln?`, parts, 'Entschlüsseln', 'danger-solid', () => act('decrypt', { clear: !!check?.checked }));
            if (check) { yes.disabled = true; check.addEventListener('change', () => { yes.disabled = !check.checked; }); }
        }
        async function act(op, values = {}) {
            if (busy) return;
            busy = true;
            let failed = '';
            const mine = run, buttons = box.querySelectorAll('.bl-actions button, .bl-panel button');
            const locked = [...buttons].filter(b => !b.disabled);
            locked.forEach(b => { b.disabled = true; });
            try { toast((await post('BitLockerAction', { op, drive, ...values })).message, 'ok'); }
            catch (e) { failed = e.message; toast(e.message, 'error'); }
            finally { busy = false; locked.forEach(b => { b.disabled = false; }); }
            if (mine !== run || !dialog.open) return;
            changed = true; close();
            await stored(mine); await live(mine);
            // Die Meldung oben rechts ist schnell weg, der Grund bleibt am Laufwerk stehen.
            if (failed && mine === run) state.append(el('p', 'bl-hint warn', failed));
        }
        return c;
    }
    const cardOf = drive => { let c = cards.get(drive); if (!c) cards.set(drive, c = card(drive)); return c; };

    // ---- Laden ----
    const top = el('div'), list0 = () => list.replaceChildren(top);
    const say = (text, cls = 'notice', ...more) => top.replaceChildren(...(text ? [el('p', cls, text), ...more] : []));
    const Missing = 'Für dieses Gerät liegen noch keine BitLocker-Daten vor.';
    /** Was der Agent beim letzten Inventar gemeldet hat, zum Beispiel ein fehlendes Feature. */
    const sayIssue = issue => say(`${issue.text} Stand: ${date(issue.at)}.${cards.size ? ' Angezeigt wird, was vorher gemeldet war.' : ''}`, 'notice', ...(issue.kind === 'feature' ? [rolesLink()] : []));
    function rolesLink() {
        const a = el('a', 'button secondary small', 'Rollen und Features öffnen');
        a.href = `${dialog.dataset.base}?tab=roles`;
        return a;
    }
    function inventoryButton() {
        const b = window.bastionNeed('devices.inventory.full', el('button', 'button small', 'Jetzt inventarisieren')), mine = run;
        b.type = 'button';
        b.addEventListener('click', async () => {
            b.disabled = true; b.textContent = 'Inventarisierung angefordert …';
            try {
                const started = await post('Inventory', {});
                if (started.waiting) throw new Error(started.message);
                if (await window.bastionAwaitInventory(`${dialog.dataset.base}?handler=InventoryState`, started.at, state => { b.textContent = state === 'running' ? 'Inventarisierung läuft …' : 'Inventarisierung angefordert …'; }, () => mine === run)) load();
            } catch (e) { toast(e.message, 'error'); if (b.isConnected) { b.disabled = false; b.textContent = 'Jetzt inventarisieren'; } }
        });
        return b;
    }

    async function json(handler) {
        const r = await fetch(`${dialog.dataset.base}?handler=${handler}`, { cache: 'no-store' });
        if (!r.ok || r.redirected) throw new Error();
        return r.json();
    }
    async function stored(mine) {
        const data = await json('BitLocker');
        if (mine !== run) return null;
        const byDrive = new Map();
        for (const v of data.volumes) if (v.current) byDrive.set(v.drive, [...(byDrive.get(v.drive) ?? []), v]);
        for (const [drive, rows] of byDrive) {
            const c = cardOf(drive), before = JSON.stringify(c.rows.map(r => [r.id, r.hasKey]));
            // Unverändert stehen lassen, damit ein gerade angezeigter Schlüssel nicht verschwindet.
            if (before !== JSON.stringify(rows.map(r => [r.id, r.hasKey])) || !c.rows.length) c.setKeys(rows);
            c.show(c.live);
        }
        const opened = [...list.querySelectorAll('.bl-old[open]')].map(d => d.dataset.part);
        const cloud = list.querySelector('[data-part=entra]'); list.querySelectorAll('.bl-old').forEach(d => d.remove());
        const old = can.keys ? data.volumes.filter(v => !v.current && v.hasKey) : [];
        if (old.length) { const d = el('details', 'bl-old'); d.dataset.part = 'keys'; d.open = opened.includes('keys'); d.append(el('summary', null, `Frühere Schlüssel (${old.length})`), ...old.map(oldKey)); list.append(d); }
        if (can.keys && data.entra) list.append(cloud ?? entra());
        if (data.history.length) { const d = el('details', 'bl-old'); d.dataset.part = 'history'; d.open = opened.includes('history'); d.append(el('summary', null, `Verlauf (${data.history.length})`), history(data.history)); list.append(d); }
        return data;
    }
    async function live(mine) {
        clearTimeout(timer);
        let r;
        try { r = await json('BitLockerStatus'); } catch { r = { ok: false, message: 'Der aktuelle Stand konnte nicht geladen werden.' }; }
        if (mine !== run || !dialog.open) return;
        if (!r.ok || r.issue) {
            const known = [...cards.values()].some(c => c.rows.length);
            say((r.issue ?? r.message) + (known ? ' Angezeigt wird der letzte gemeldete Stand.' : ''), 'notice', ...(r.reason === 'feature' ? [rolesLink()] : []));
            for (const c of cards.values()) c.show(null);
        } else {
            home = !!r.home;
            say(r.drives.length ? '' : 'Windows meldet kein Laufwerk für BitLocker.', 'muted');
            for (const d of r.drives) cardOf(d.drive).show(d);
            for (const [drive, c] of cards) if (!r.drives.some(d => d.drive === drive)) c.show(null);
            list.append(...list.querySelectorAll('.bl-old'));
        }
        if (r.ok && r.drives?.some(d => ['encrypting', 'decrypting'].includes(d.state))) timer = setTimeout(() => live(mine), Poll);
    }
    async function load() {
        const mine = ++run;
        clearTimeout(timer); cards = new Map(); home = false; list0(); say('Wird geladen …', 'muted');
        let data;
        try { data = await stored(mine); } catch { if (mine === run) say('Die Laufwerke konnten nicht geladen werden.'); return; }
        if (!data) return;
        if (data.minVersion) say(`Der Agent auf diesem Gerät ist zu alt. Schlüssel meldet er ab Version ${data.minVersion}.`);
        else if (data.controlMinVersion) say(can.manage ? `Steuern lässt sich BitLocker ab Agent ${data.controlMinVersion}. Angezeigt wird der letzte gemeldete Stand.` : '');
        else if (online) { say('Aktueller Stand wird abgefragt …', 'muted'); await live(mine); }
        else if (data.issue) sayIssue(data.issue);
        else if (cards.size) say('Das Gerät ist offline. Angezeigt wird der letzte gemeldete Stand.');
        else say(`${Missing} Das Gerät ist offline. Sobald es sich wieder meldet, kommen sie mit dem Inventar.`);
        if (mine === run && !cards.size && !top.childElementCount) {
            if (data.issue) sayIssue(data.issue);
            else say(Missing + (data.inventory ? ' Starte eine Inventarisierung, um sie jetzt abzurufen.' : ' Sie kommen mit dem nächsten Inventar.'), 'notice', ...(data.inventory ? [inventoryButton()] : []));
        }
    }
    bastionFresh.each('[data-open-dialog="bitlocker-dialog"]', b => b.addEventListener('click', load));
    // Inventar (ab 0.58.0): derselbe Dialog für die angeklickte Zeile. onChange läuft beim Schließen, wenn jemand etwas geändert hat.
    let onChange = null;
    window.bastionBitLocker = {
        open(device, done) {
            can.keys = device.keys; can.manage = device.manage; online = device.online; changed = false; onChange = done;
            dialog.dataset.base = '/devices/' + device.id;
            dialog.querySelector('#bitlocker-title').textContent = `BitLocker · ${device.name}`;
            const name = dialog.querySelector('[data-bl-name]'), link = dialog.querySelector('[data-bl-device]');
            if (name) name.textContent = device.name;
            if (link) link.href = '/devices/' + device.id;
            dialog.showModal();
            load();
        }
    };
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    // Beim Schließen bleibt kein Schlüssel in der Seite stehen.
    dialog.addEventListener('close', () => { if (changed) onChange?.(); run++; clearTimeout(timer); cards = new Map(); list.replaceChildren(); });
})();
