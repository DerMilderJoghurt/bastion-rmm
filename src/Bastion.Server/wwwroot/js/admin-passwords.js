// Verwaltetes Admin-Konto (ab 0.70.0): Karte im Reiter „Benutzer“, Dialog mit früheren Kennwörtern. Jedes Kennwort kommt erst beim Klick, einzeln
// und protokolliert, und verschwindet nach einer Minute wieder.
(() => {
    'use strict';
    if (window.bastionAdminPassword) return;
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const Icons = {
        key: 'M15 7a4 4 0 1 1-3.9 4.9L4 19v2h3v-2h2v-2h2l1.1-1.1A4 4 0 0 1 15 7zM16 9h.01', turn: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', eye: 'M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1', close: 'M6 6l12 12M18 6L6 18', clock: 'M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z',
    };
    const icon = d => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); const p = document.createElementNS(s.namespaceURI, 'path'); p.setAttribute('d', d); s.append(p); return s; };
    const button = (cls, label, d, click) => { const b = el('button', cls, d ? icon(d) : null, label ? ' ' + label : null); b.type = 'button'; b.addEventListener('click', () => click(b)); return b; };
    const iconButton = (tip, d, click) => { const b = button('icon-button small', null, d, click); b.setAttribute('aria-label', tip); b.dataset.tip = tip; return b; };
    const toast = (m, ok) => window.bastionToast(m, ok ? 'ok' : 'error');
    const Dots = '••••-••••-••••-••••-••••', Shown = 60;

    const clock = t => new Date(t).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });
    const midnight = t => new Date(t).setHours(0, 0, 0, 0);
    const days = t => Math.round((midnight(t) - midnight(Date.now())) / 864e5);
    const dayText = t => ({ '-1': 'gestern', 0: 'heute', 1: 'morgen' })[days(t)] || new Date(t).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const when = t => t ? `${dayText(t)}, ${clock(t)}` : '–';
    const upper = s => s.charAt(0).toUpperCase() + s.slice(1);

    async function call(handler, values, post) {
        const query = new URLSearchParams(values), url = `/infrastructure/passwords?handler=${handler}`;
        const r = post
            ? await fetch(url, { method: 'POST', headers: { RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value }, body: query })
            : await fetch(`${url}&${query}`, { cache: 'no-store' });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? 'Dafür fehlt dir das Recht.' : 'Das hat nicht geklappt. Lade die Seite neu und versuche es noch einmal.');
        return r.json();
    }
    const fail = e => toast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, false);

    /** Ein Kennwort mit Auge und Kopieren. hint: Text darunter, solange es verdeckt ist. ask: angegebener Grund und Kennung des Fensters. */
    function secret(device, entry, hint, ask, seen) {
        const text = el('code', 'bl-secret kwp', Dots), note = el('p', 'bl-hint', hint);
        let value = null, timer = 0;
        const hide = () => { clearInterval(timer); value = null; text.textContent = Dots; note.textContent = hint; eye.setAttribute('aria-label', eye.dataset.tip = 'Anzeigen'); };
        async function show() {
            if (value) return;
            eye.disabled = true;
            try {
                const r = await call('PasswordShow', { id: device, password: entry.id, copy: false, ...ask() }, true);
                if (!r.ok) throw new Error(r.message);
                value = r.password;
                text.textContent = value;
                eye.setAttribute('aria-label', eye.dataset.tip = 'Verdecken');
                const until = Date.now() + Shown * 1000;
                const tick = () => { const left = Math.ceil((until - Date.now()) / 1000); if (left <= 0 || !text.isConnected) hide(); else note.textContent = `Wird in ${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')} wieder verdeckt. ${hint}`; };
                tick(); timer = setInterval(tick, 1000);
                seen?.();
            } catch (e) { fail(e); }
            eye.disabled = false;
        }
        const eye = iconButton('Anzeigen', Icons.eye, () => value ? hide() : show());
        const copy = iconButton('Kopieren', Icons.copy, async () => {
            if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', false); return; }
            try {
                const r = await call('PasswordShow', { id: device, password: entry.id, copy: true, ...ask() }, true);
                if (!r.ok) throw new Error(r.message);
                await navigator.clipboard.writeText(r.password);
                toast('Kennwort kopiert.', true);
                seen?.();
            } catch (e) { fail(e); }
        });
        return { nodes: [el('div', 'bl-key', text, eye, copy), note], show, hide };
    }
    const login = d => d.windows ? `.\\${d.account}` : d.account;

    const OpenText = () => el('div', 'notice kw-note', el('strong', null, 'Eines der beiden Kennwörter gilt.'), ' Die Verbindung brach mitten im Wechsel ab. Sobald das Gerät wieder antwortet, schließt Bastion den Wechsel mit demselben neuen Kennwort ab.');
    /** Neues und bisheriges Kennwort nebeneinander, solange der Wechsel offen ist. */
    function both(d, ask, seen) {
        const boxes = [], box = el('div', 'kw-two');
        for (const [title, entry, hint] of [
            ['Zuerst versuchen: neues Kennwort', d.pending, `${upper(when(d.pending.created))} an das Gerät geschickt, noch nicht bestätigt.`],
            ['Sonst: bisheriges Kennwort', d.current, d.current && `Galt sicher bis ${when(d.pending.created)}.`],
        ]) {
            if (!entry) continue;
            const s = secret(d.id, entry, hint, ask, seen);
            boxes.push(s);
            box.append(el('div', 'bl-volume', el('div', 'bl-head', el('strong', null, title)), ...s.nodes));
        }
        return { box, show: () => boxes.forEach(b => b.show()) };
    }

    async function rotate(d, b, done) {
        if (!await window.bastionConfirm(d.online ? `Bastion setzt für „${d.account}“ auf ${d.name} jetzt ein neues Kennwort. Ist gerade jemand damit angemeldet, bleibt die Sitzung offen.`
            : `${d.name} ist offline. Bastion wechselt das Kennwort, sobald das Gerät wieder da ist.`, { title: 'Kennwort jetzt wechseln?', ok: d.online ? 'Jetzt wechseln' : 'Vormerken' })) return;
        b.disabled = true;
        try { const r = await call('PasswordRotate', { id: d.id }, true); toast(r.message, r.ok); } catch (e) { fail(e); }
        b.disabled = false;
        await done();
    }

    function nextText(d) {
        if (d.nextHint === 'requested') return ['Vorgemerkt', 'Sobald das Gerät wieder online ist.'];
        if (!d.next) return ['Nicht geplant', 'Es gibt weder einen regelmäßigen Wechsel noch einen nach dem Ansehen.'];
        const late = d.next < Date.now();
        if (d.nextHint === 'viewed' && d.hours < 0) return ['Sofort nach dem Ansehen', d.access?.until ? `Nach dem Ende der Freigabe um ${clock(d.access.until)}. Ist das Konto dann noch angemeldet, wartet der Wechsel bis zur Abmeldung.` : 'Ist das Konto dann noch angemeldet, wartet der Wechsel bis zur Abmeldung.'];
        if (d.nextHint === 'viewed') return [late ? 'Sobald möglich' : `${upper(dayText(d.next))} gegen ${clock(d.next)}`, `${d.hours === 1 ? '1 Stunde' : d.hours + ' Stunden'} nach dem Ansehen. Ist das Konto dann noch angemeldet, wartet der Wechsel bis zur Abmeldung.`];
        return [late ? 'Sobald das Gerät online ist' : `${upper(dayText(d.next))}, nachts`, 'Regelmäßiger Wechsel. Nach dem Ansehen wechselt Bastion früher, wenn die Regel das vorsieht.'];
    }
    const viewedText = d => d.viewed ? `${d.viewedBy}, ${when(d.viewed)}` : 'Noch nie';

    // ---- Freigabe des Kontos (ab 0.70.1) ----
    const span = m => m === 60 ? '1 Stunde' : m > 60 ? `${m / 60} Stunden` : `${m} Minuten`;
    const locked = a => a.onDemand ? 'abgeschaltet' : 'ausgeblendet';
    /** Stand in einem Satz, für Karte und Dialog. */
    function accessText(d) {
        const a = d.access;
        if (!a.supported) return ['Immer benutzbar', 'Ausblenden und „nur bei Bedarf aktiv“ braucht einen neueren Agent.'];
        const alone = a.offline ? `Erreicht das Gerät Bastion ${span(a.offline)} lang nicht, gibt der Agent das Konto selbst frei. Es gilt weiter das hier gespeicherte Kennwort.` : 'Ohne Verbindung zu Bastion bleibt das Konto zu, der Notfallweg ist ausgeschaltet.';
        if (!d.online) return ['Gerät offline', alone];
        if (a.problem) return ['Nicht umgestellt', a.problem];
        if (a.closing) return ['Noch benutzbar', 'Die Zeit ist um, aber es ist noch jemand angemeldet. Nach der Abmeldung sperrt der Agent das Konto.'];
        if (a.open) return [a.until ? `Benutzbar bis ${clock(a.until)}` : 'Benutzbar', 'Danach sperrt der Agent es wieder.'];
        return [a.onDemand ? 'Abgeschaltet' : 'Ausgeblendet', `Wer das Kennwort ansieht, gibt es frei. ${alone}`];
    }
    /** So meldet man sich damit an. */
    function howTo(d) {
        const box = el('details', 'kw-how', el('summary', null, 'So meldest du dich damit an')), name = login(d), list = el('ol');
        const code = t => el('code', null, t), step = (...k) => list.append(el('li', null, ...k));
        if (d.windows) {
            step('Am Anmeldebildschirm unten links das Konto ', code(d.account), ' anklicken. Steht dort „Anderer Benutzer“, gib ', code(name), ' als Benutzernamen ein.');
            step('Fragt Windows bei einer Änderung nach einem Administrator, wähle ', code(d.account), ' oder gib ', code(name), ' ein.');
            step('Das Kennwort mit den Strichen eingeben.');
            if (d.access?.supported) step('Fehlt das Konto noch, sperre den Bildschirm einmal mit Windows+L oder starte das Gerät neu.');
        } else {
            step('Bei der Anmeldung am Gerät ', code(name), ' als Benutzernamen eingeben, im Terminal ', code(`su - ${name}`), '.');
            step('Das Kennwort mit den Strichen eingeben. Für Befehle als Administrator steht ', code('sudo'), ' davor.');
        }
        box.append(list);
        return box;
    }

    // ---- Dialog ----
    async function open(id, done) {
        let d;
        try { d = await call('PasswordState', { id }); } catch (e) { fail(e); return; }
        const dialog = el('dialog', 'modal wide kw-dialog'), body = el('div', 'modal-body');
        // Bei „Sofort“ wechselt das Kennwort, sobald der Server hört, dass dieses Fenster zu ist, sonst nach 15 Minuten.
        const view = crypto.randomUUID?.() || '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c => (+c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> +c / 4).toString(16));
        let reason = '', held = false;
        const ask = () => ({ reason, view }), needsReason = d.askReason, gated = d.access?.supported && d.canView && !!(d.current || d.pending);
        const close = () => dialog.close();
        dialog.append(body); document.body.append(dialog);
        const hold = open => call('PasswordHold', { id, view, open }, true).catch(() => { });
        const beat = setInterval(() => { if (held) hold(true); }, 60000);
        const gone = () => {
            if (!held) return;
            held = false;
            const form = new FormData();
            for (const [k, v] of Object.entries({ id, view, open: false, __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value })) form.append(k, v);
            navigator.sendBeacon('/infrastructure/passwords?handler=PasswordHold', form);
        };
        addEventListener('pagehide', gone);
        dialog.addEventListener('close', () => { gone(); clearInterval(beat); clearInterval(look); removeEventListener('pagehide', gone); dialog.remove(); done?.(); });
        const timer = el('div', 'kw-timer'), access = el('div', 'kw-timer');
        function drawTimer() {
            const [title, text] = nextText(d), now = d.hours < 0 && d.nextHint === 'viewed', until = d.access?.until;
            const line = now ? until ? `Bastion wechselt es gegen ${clock(until)}, wenn die Freigabe endet` : 'Bastion wechselt es, sobald du dieses Fenster schließt'
                : d.nextHint === 'viewed' && d.next > Date.now() ? `Bastion wechselt es ${dayText(d.next)} gegen ${clock(d.next)}` : `Nächster Wechsel: ${title}`;
            const more = now ? `${until ? 'Ist dieses Fenster dann noch offen, wartet der Wechsel, bis du es schließt.' : 'Lass es offen, solange du das Kennwort brauchst.'} Ist das Konto noch angemeldet, wartet er bis zur Abmeldung.` : text;
            timer.replaceChildren(icon(Icons.clock), el('div', null, el('strong', null, line), el('span', 'muted fine', more)), ...(d.canRotate ? [button('button secondary', 'Jetzt wechseln', Icons.turn, b => rotate(d, b, () => reload(true)))] : []));
        }
        function drawAccess() {
            if (!d.access) return;
            const [title, text] = accessText(d);
            access.replaceChildren(icon(Icons.key), el('div', null, el('strong', null, `Konto: ${title}`), el('span', 'muted fine', text)),
                ...(gated && d.online ? [button('button secondary', d.access.until ? 'Verlängern' : 'Freigeben', null, () => { before(true); })] : []));
        }
        const refresh = async () => { try { d = await call('PasswordState', { id }); drawTimer(); drawAccess(); } catch { /* der alte Stand bleibt stehen */ } };
        const look = setInterval(() => { if (held && !document.hidden) refresh(); }, 20000);
        const seen = () => { held = true; refresh(); };
        async function reload(all) { await refresh(); if (all) draw(false); }
        const head = () => el('div', 'modal-head', el('h2', null, `Admin-Kennwort · ${d.name}`), iconButton('Schließen', Icons.close, close));

        /** Vor dem Kennwort: warum, und wie lange das Konto benutzbar sein soll. */
        function before(again) {
            const why = el('input'), time = el('select', 'select'), form = el('form', 'kw-before'), submit = el('button', 'button', again ? 'Freigeben' : 'Kennwort anzeigen');
            why.type = 'text'; why.maxLength = 200; why.value = reason; why.required = needsReason; why.placeholder = 'z. B. Drucker einrichten, Ticket 1234'; submit.type = 'submit';
            if (gated) {
                time.append(...d.access.choices.map(m => new Option(span(m), m, m === d.access.minutes, m === d.access.minutes)));
                if (!again) time.append(new Option('Nicht freigeben, nur ansehen', 0));
            }
            form.append(...[needsReason && el('label', 'field', 'Wofür brauchst du das Kennwort? ', why, el('small', 'muted', 'Steht mit deinem Namen im Activity Feed und beim Kennwort.')),
                gated && el('label', 'field', 'Konto freigeben für ', time, el('small', 'muted', d.online ? `Gerade ist es ${d.access.open ? 'benutzbar' : locked(d.access)}. Nach der Zeit sperrt der Agent es wieder.`
                    : `Das Gerät ist offline, freigeben geht erst, wenn es wieder da ist. ${accessText(d)[1]}`)),
                el('div', 'modal-actions', button('button secondary', again ? 'Zurück' : 'Abbrechen', null, () => again ? draw(false) : close()), submit)].filter(Boolean));
            form.addEventListener('submit', async e => {
                e.preventDefault();
                reason = why.value.trim();
                if (needsReason && !reason) { toast('Nenne einen Grund, warum du das Kennwort brauchst.', false); return; }
                const minutes = gated ? +time.value : 0;
                submit.disabled = true;
                if (!again) draw(true);
                if (minutes) {
                    if (!again) access.replaceChildren(icon(Icons.key), el('div', null, el('strong', null, 'Konto wird freigegeben …'), el('span', 'muted fine', 'Das dauert ein paar Sekunden.')));
                    try {
                        const r = await call('PasswordOpen', { id, minutes, reason }, true);
                        if (!r.ok) toast(r.message, false);
                    } catch (x) { fail(x); }
                    await refresh();
                }
                if (again) draw(false);
            });
            body.replaceChildren(head(), form);
            (needsReason ? why : time).focus();
        }
        /** Wer das Kennwort schon angesehen hat. */
        function history(entry) {
            if (!entry?.views.length) return null;
            const rows = entry.views.map(v => el('tr', null, el('td', 'nowrap', upper(when(v.at))), el('td', null, v.by), el('td', null, v.copied ? 'Kopiert' : 'Angezeigt'), el('td', 'muted', v.reason || '–')));
            return el('details', 'kw-how', el('summary', null, `Verlauf: ${entry.views.length === 1 ? 'einmal' : `${entry.views.length}-mal`} angesehen`),
                el('div', 'table-scroll kw-old-scroll', el('table', 'devices live-table kw-old', el('thead', null, el('tr', null, el('th', null, 'Wann'), el('th', null, 'Wer'), el('th', null, 'Was'), el('th', null, 'Grund'))), el('tbody', null, ...rows))));
        }
        function draw(show) {
            const parts = [head(),
                el('div', 'notice kw-note', el('strong', null, 'Vertraulich.'), ' Mit diesem Konto lässt sich alles auf dem Gerät ändern. Ansehen und Kopieren stehen mit deinem Namen im Activity Feed.')];
            let start;
            if (d.pending) { const b = both(d, ask, seen); parts.push(OpenText(), b.box); start = b.show; }
            else if (d.current) {
                const s = secret(d.id, d.current, `Gesetzt am ${new Date(d.current.from).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' })}, ${clock(d.current.from)}.`, ask, seen);
                parts.push(el('div', 'bl-volume', el('div', 'bl-head', el('strong', null, login(d)), el('span', 'badge ok', d.state === 'off' ? 'Zuletzt gesetzt' : 'Gilt jetzt')), ...s.nodes));
                start = s.show;
            } else parts.push(el('p', 'muted', d.message || 'Für dieses Gerät gibt es noch kein Kennwort.'));
            if (d.note) parts.push(el('div', 'notice kw-note info', d.note));
            if (d.access) { drawAccess(); parts.push(access); }
            if (d.current && d.state !== 'off') { drawTimer(); parts.push(timer); }
            if (d.current || d.pending) parts.push(howTo(d));
            const views = history(d.current);
            if (views) parts.push(views);
            if (d.old.length) {
                const rows = el('tbody');
                for (const o of d.old) {
                    const why = el('td', 'muted', o.reason);
                    let open = false;
                    // Das Kennwort erscheint in der Zeile selbst, so bleiben die Filter der Tabelle richtig.
                    const toggle = button('link-button', 'Anzeigen', null, () => {
                        open = !open; toggle.textContent = open ? 'Schließen' : 'Anzeigen';
                        if (!open) { why.replaceChildren(o.reason); return; }
                        const s = secret(d.id, o, `Konto ${o.account}`, ask), past = history(o);
                        why.replaceChildren(...s.nodes, ...(past ? [past] : [])); s.show();
                    });
                    why.dataset.filter = o.reason;
                    rows.append(el('tr', null, el('td', 'nowrap', upper(when(o.from))), el('td', 'nowrap', upper(when(o.to))), why, el('td', 'num', toggle)));
                }
                const table = el('table', 'devices live-table kw-old', el('thead', null, el('tr', null, el('th', null, 'Galt von'), el('th', null, 'Galt bis'), el('th', null, 'Grund des Wechsels'), el('th'))), rows);
                parts.push(el('div', null, el('div', 'kw-sub', 'Frühere Kennwörter'), el('p', 'muted fine', 'Nötig, wenn du das Gerät aus einer älteren Sicherung oder einem Snapshot wiederherstellst.'), el('div', 'table-scroll kw-old-scroll', table)));
            }
            parts.push(el('div', 'modal-actions', button('button secondary', 'Schließen', null, close)));
            body.replaceChildren(...parts);
            if (show) start?.();
        }
        dialog.showModal();
        if (needsReason || gated) before(false); else draw(true);
    }

    // ---- Karte am Gerät ----
    async function card(root) {
        const id = root.dataset.adminAccount;
        let d;
        try { d = (await call('PasswordState', { id })); } catch (e) { root.hidden = true; if (!(e instanceof TypeError)) console.warn(e.message); return; }
        root.hidden = false;
        window.bastionAdminAccount = d?.state === 'off' ? null : d?.account;
        document.dispatchEvent(new Event('bastion:admin-account'));
        // Die Regel gehört zu dem Reiter, in dem man ihre Wirkung sieht (ab 0.70.2).
        const from = root.dataset.ruleFrom, ruleDialog = document.getElementById('password-rule-dialog'), ruleButton = () => ruleDialog ? [button('button secondary', 'Regel …', null, () => ruleDialog.showModal())] : [];
        if (!d) {
            root.replaceChildren(el('div', 'kw-head', el('span', 'block-icon', icon(Icons.key)), el('div', null, el('h2', null, 'Verwaltetes Admin-Konto'),
                el('span', 'muted', `Bastion verwaltet hier kein Konto. Regel: ausgeschaltet (${from}).`)), el('span', 'remote-spacer'), ...ruleButton()));
            return;
        }
        const reload = () => card(root), fact = (t, v) => el('div', null, el('dt', null, t), el('dd', null, v));
        const excluded = d.state === 'dc' || d.state === 'laps', acts = [], extra = [];
        const head = el('div', 'kw-head', el('span', 'block-icon', icon(Icons.key)), el('div', null, el('h2', null, 'Verwaltetes Admin-Konto'),
            el('span', 'muted', excluded ? 'Ausgenommen' : `${d.account} · ${d.own ? 'von Bastion angelegt' : 'vorhandenes Konto'}`)), el('span', `badge ${d.tone}`, d.label), el('span', 'remote-spacer'));
        if (d.pending) {
            extra.push(OpenText());
            if (d.canView) acts.push(button('button', 'Kennwörter ansehen', Icons.eye, () => open(id, reload)));
        }
        if (d.canRotate && !d.pending) acts.push(button('button secondary', d.current ? 'Jetzt wechseln' : 'Jetzt setzen', Icons.turn, b => rotate(d, b, reload)));
        if (d.canView && !d.pending && (d.current || d.old.length)) acts.push(button('button', 'Kennwort ansehen', Icons.eye, () => open(id, reload)));
        if (d.message) extra.push(el('div', `notice kw-note${d.state === 'failed' ? ' error-box' : ' info'}`, d.message));
        if (d.note) extra.push(el('div', 'notice kw-note info', d.note));
        head.append(...ruleButton(), ...acts);
        const usable = d.access && !excluded ? [fact('Konto', accessText(d)[0])] : [];
        if (d.access && !excluded && (!d.online || d.access.problem || d.access.closing)) extra.push(el('div', `notice kw-note${d.access.problem ? ' error-box' : ' info'}`, accessText(d)[1]));
        const facts = excluded ? [] : d.pending
            ? [fact('Wechsel begonnen', upper(when(d.pending.created))), fact('Gerät zuletzt online', d.online ? 'Jetzt' : upper(when(d.lastSeen))), fact('Regel', d.rule), fact('Zuletzt angesehen', viewedText(d))]
            : [fact('Letzter Wechsel', d.current ? upper(when(d.current.from)) : 'Noch nie'), fact('Nächster Wechsel', d.current && d.state !== 'off' ? nextText(d)[0] : '–'), fact('Regel', d.state === 'off' ? 'Ausgeschaltet' : d.rule), fact('Zuletzt angesehen', viewedText(d))];
        root.replaceChildren(head, ...extra, ...(facts.length ? [el('dl', 'kw-facts', ...facts, ...usable)] : []));
    }

    window.bastionAdminPassword = { open, rotate: (d, b, done) => rotate(d, b, done), icons: Icons };
    document.querySelectorAll('[data-admin-account]').forEach(card);
})();
