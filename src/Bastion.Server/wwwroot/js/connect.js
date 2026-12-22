// SSH, RDP und VPN vom eigenen PC aus (ab 0.49.0). Aufgebaut wird die Verbindung vom Agent auf dem eigenen PC oder,
// wenn dort keiner ist, vom Programm „Bastion Connect“. Womit, merkt sich der Browser: Er steht ja auf diesem PC.
(() => {
    'use strict';
    const Labels = { ssh: 'SSH', rdp: 'RDP', device: 'VPN zum Gerät', network: 'VPN ins Agent-Netzwerk' };
    const WayKey = 'bastion-connect-way', SshKey = 'bastion-connect-ssh-';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const button = (text, cls, onClick) => { const b = el('button', 'button' + (cls ? ' ' + cls : ''), text); b.type = 'button'; b.addEventListener('click', onClick); return b; };
    const read = key => { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } };
    const store = (key, value) => { try { value == null ? localStorage.removeItem(key) : localStorage.setItem(key, JSON.stringify(value)); } catch { /* privates Fenster */ } };
    const getJson = async url => { const r = await fetch(url, { cache: 'no-store' }); if (!r.ok || r.redirected) throw new Error(`Fehler ${r.status}`); return r.json(); };
    const stop = id => fetch(`/api/connect/${id}/stop`, { method: 'POST' });

    let dialog, body, actions, title, job = 0;
    function build() {
        dialog = el('dialog', 'modal connect-modal');
        const inner = el('div', 'modal-body'), head = el('div', 'modal-head');
        title = el('h2'); head.append(title);
        body = el('div', 'connect-body'); body.setAttribute('aria-live', 'polite');
        actions = el('div', 'modal-actions');
        inner.append(head, body, actions); dialog.append(inner);
        dialog.addEventListener('close', () => { job++; });
        document.body.append(dialog);
    }
    /** Inhalt austauschen. Liefert eine Nummer; ist sie veraltet, gehört eine Antwort nicht mehr zu dieser Ansicht. */
    function show(heading, content, buttons) {
        if (!dialog) build();
        title.textContent = heading;
        body.replaceChildren(...content); actions.replaceChildren(...buttons);
        if (!dialog.open) dialog.showModal();
        return ++job;
    }
    const text = (t, cls) => el('p', cls, t);
    const busy = t => { const p = el('p', 'connect-busy'); p.append(el('span', 'connect-spinner'), t); return p; };
    const setupLink = (cls = '') => { const a = el('a', 'button ' + cls, 'Setup herunterladen'); a.href = '/api/connect/setup'; a.setAttribute('download', ''); return a; };
    const cancel = (label = 'Abbrechen') => button(label, 'secondary', () => dialog.close());

    async function start(id, name, mode, options = {}) {
        if (!await window.bastionPopup.ready(id, name)) return;
        if (mode === 'ssh') askSsh({ id, name, mode }); else choose({ id, name, mode, ...options });
    }

    function askSsh(target) {
        const saved = read(SshKey + target.id) || {};
        const form = el('form', 'connect-form');
        const field = (label, attrs) => { const l = el('label', 'field', label), i = el('input'); Object.assign(i, attrs); l.append(i); form.append(l); return i; };
        const user = field('Benutzer', { value: saved.user || '', required: true, maxLength: 64, autocomplete: 'off', spellcheck: false, pattern: '[A-Za-z0-9_][A-Za-z0-9._@\\\\\\-]*' });
        const port = field('Port', { type: 'number', value: saved.port || 22, min: 1, max: 65535, required: true });
        form.id = 'connect-ssh';
        form.addEventListener('submit', e => {
            e.preventDefault();
            const values = { user: user.value.trim(), port: +port.value };
            store(SshKey + target.id, values);
            choose({ ...target, ...values });
        });
        const ok = el('button', 'button', 'Verbinden'); ok.type = 'submit'; ok.setAttribute('form', form.id);
        show(`SSH zu ${target.name}`, [form, text('Kennwort oder Schlüssel fragt danach das SSH-Fenster auf deinem PC ab.')], [cancel(), ok]);
        user.focus();
    }

    // ---- Womit verbinden? ----
    function choose(target) {
        const way = read(WayKey);
        if (way) connect(target, way); else pickWay(target);
    }
    async function pickWay(target, note) {
        const heading = target ? 'Von welchem PC aus?' : 'Bastion Connect';
        const mine = show(heading, [busy('Lade deine PCs …')], [cancel()]);
        let list;
        try { list = await getJson('/api/connect/computers'); }
        catch (e) { if (mine === job) show(heading, [text(e.message, 'error')], [cancel('Schließen')]); return; }
        if (mine !== job) return;
        const use = way => { store(WayKey, way); updateWayLabels(); if (target) connect(target, way); else dialog.close(); };
        const content = [];
        if (note) content.push(text(note, 'error'));
        content.push(text('Wähle den PC, an dem du gerade sitzt. Dieser Browser merkt sich die Auswahl.'));
        const rows = el('div', 'connect-pcs');
        const row = (c, act) => {
            const r = el('div', 'connect-pc'), info = el('div');
            info.append(el('strong', '', c.name), el('small', '', [c.customer, c.linked ? c.account : c.user, c.near && !c.linked ? 'gleicher Anschluss wie du' : null].filter(Boolean).join(' · ')));
            r.append(info, ...act); return r;
        };
        const linked = list.computers.filter(c => c.linked), others = list.computers.filter(c => !c.linked && c.id !== target?.id);
        for (const c of linked) {
            const pick = button(c.online ? 'Verwenden' : 'Offline', 'small', () => use({ agent: c.id, name: c.name })); pick.disabled = !c.online;
            rows.append(row(c, [button('Verknüpfung aufheben', 'secondary small', async () => {
                await fetch(`/api/connect/computers/${c.id}/unlink`, { method: 'POST' });
                if (read(WayKey)?.agent === c.id) { store(WayKey, null); updateWayLabels(); }
                pickWay(target);
            }), pick]));
        }
        const extra = all => {
            const near = others.filter(c => c.near), shown = all || !near.length ? others : near;
            const nodes = shown.map(c => row(c, [button('Das ist mein PC', 'small', () => link(target, c, use))]));
            if (shown.length < others.length) nodes.push(button('Weitere PCs zeigen', 'secondary small', e => { e.target.remove(); rows.querySelectorAll('[data-other]').forEach(n => n.remove()); add(true); }));
            return nodes;
        };
        const add = all => rows.append(...extra(all).map(n => { n.dataset.other = ''; return n; }));
        add(false);
        if (rows.childElementCount) content.push(rows);
        else content.push(text('Bisher ist kein passender Windows-PC mit aktuellem Agent online.', 'muted'));
        const program = el('div', 'connect-program');
        program.append(el('strong', '', 'Kein Agent auf deinem PC?'), text('Dann übernimmt das kleine Programm „Bastion Connect“ für Windows die Verbindung.'));
        const choices = el('div', 'connect-choices');
        if (list.setup) choices.append(setupLink('secondary small'));
        if (target || !read(WayKey)?.program) choices.append(button(target ? 'Ist installiert, verwenden' : 'Ist installiert, ab jetzt verwenden', 'secondary small', () => use({ program: true })));
        program.append(choices);
        if (!list.setup) program.append(text('Das Setup fehlt in diesem Server-Image.', 'muted'));
        content.push(program);
        show(heading, content, [cancel(target ? 'Abbrechen' : 'Schließen')]);
    }
    async function link(target, computer, use) {
        const code = String(crypto.getRandomValues(new Uint32Array(1))[0] % 10000).padStart(4, '0');
        const mine = show(`${computer.name} verknüpfen`, [
            text('Auf dem PC erscheint jetzt eine Rückfrage. Bestätige sie dort mit „Ja“, wenn derselbe Code angezeigt wird. Das ist nur einmal nötig.'),
            el('div', 'connect-code', code), busy('Warte auf deine Bestätigung am PC …')], [cancel()]);
        let r;
        try {
            const res = await fetch(`/api/connect/computers/${computer.id}/link`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ code }) });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        if (mine !== job) return;
        if (r.ok) use({ agent: computer.id, name: computer.name }); else pickWay(target, r.message);
    }

    // ---- Verbinden ----
    async function connect(target, way) {
        const heading = `${Labels[target.mode]}${target.mode === 'network' ? ' über' : target.mode === 'device' ? '' : ' zu'} ${target.name}`.replace('zum Gerät ', 'zu ');
        const other = () => button(way.agent ? 'Anderer PC' : 'Anderer Weg', 'secondary', () => pickWay(target));
        const mine = show(heading, [busy(way.agent ? `Der Agent auf ${way.name} baut die Verbindung auf …` : 'Bastion Connect wird geöffnet …')], [cancel()]);
        const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const fields = new URLSearchParams({ mode: target.mode, __RequestVerificationToken: token });
        if (target.user) fields.set('user', target.user);
        if (target.port) fields.set('port', target.port);
        if (way.agent) fields.set('via', way.agent);
        let r;
        try {
            const res = await fetch(`/devices/${target.id}?handler=Connect`, { method: 'POST', body: fields });
            r = res.ok && !res.redirected ? await res.json() : { ok: false, message: res.ok || res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        if (mine !== job) { if (r.ok) stop(r.id); return; }
        const retry = () => button('Noch einmal', '', () => connect(target, way));
        if (!r.ok) {
            if (r.choose) { store(WayKey, null); updateWayLabels(); pickWay(target, r.message); return; }
            show(heading, [text(r.message, 'error')], [other(), cancel('Schließen')]); return;
        }
        if (r.url) location.href = r.url;
        const began = Date.now();
        let offered = false, shown = '', view = mine;
        const render = (key, content, buttons) => { if (key !== shown) { shown = key; view = show(heading, content, buttons); } };
        while (view === job) {
            await new Promise(ok => setTimeout(ok, 700));
            let s;
            try { s = await getJson(`/api/connect/${r.id}`); } catch { continue; }
            if (view !== job) break;
            if (s.state === 'connected') { refresh(); render('connected', connected(s), [button('Trennen', 'secondary', async () => { await stop(r.id); dialog.close(); refresh(); }), cancel('Schließen')]); }
            else if (s.state === 'error') { render('error', [text(s.message || 'Die Verbindung ist fehlgeschlagen.', 'error')], [other(), retry(), cancel('Schließen')]); return; }
            else if (s.state === 'ended') { refresh(); render('ended', [text(s.message || 'Getrennt.')], [retry(), cancel('Schließen')]); return; }
            else if (s.state === 'waiting' && !way.agent && !offered && Date.now() - began > 6000) {
                offered = true;
                render('setup', [text('Hat sich nichts geöffnet? Dann fehlt Bastion Connect auf diesem PC.'),
                    text('Lade das Setup herunter und führe es aus. Es fragt einmal nach Administratorrechten. Das Programm ist noch nicht signiert, deshalb zeigt Windows eine Warnung: „Weitere Informationen“, dann „Trotzdem ausführen“.', 'muted')],
                    [other(), setupLink(), retry()]);
            }
        }
        // Dialog vorher geschlossen: Was noch nicht steht, wird abgebrochen. Eine stehende Verbindung läuft weiter.
        if (shown !== 'connected') stop(r.id);
    }
    function connected(s) {
        const out = [];
        const ok = el('p', 'connect-ok'); ok.append(el('span', 'status online', 'Verbunden')); out.push(ok);
        if (s.mode === 'ssh' || s.mode === 'rdp') { out.push(text('Das Fenster ist auf deinem PC geöffnet. Schließt du es dort, endet auch die Verbindung.')); return out; }
        if (s.address) {
            const a = el('p', 'connect-address'); a.append(`${s.device} erreichst du unter `, copy(s.address)); out.push(a);
        }
        if (s.routes.length) {
            const t = el('table', 'connect-routes'), h = el('tr'); h.append(el('th', '', 'Netz beim Agent'), el('th', '', 'Von deinem PC aus')); t.append(h);
            for (const r of s.routes) { const tr = el('tr'), local = el('td'); local.append(copy(r.local)); tr.append(el('td', 'mono', r.remote), local); t.append(tr); }
            out.push(t);
            const moved = s.routes.find(r => r.remote !== r.local);
            if (moved) out.push(text(`Achtung: ${moved.remote} überschneidet sich mit einem Netz, in dem dein PC schon hängt. Damit nichts verwechselt wird, gilt dort die Ersatzadresse. Der hintere Teil der Adresse bleibt gleich.`, 'connect-warn'));
        }
        if (s.skipped.length) out.push(text('Nicht eingebunden: ' + s.skipped.join(', '), 'muted'));
        out.push(text('Du kannst dieses Fenster schließen, das VPN bleibt aktiv. Trennen kannst du es jederzeit oben in der Leiste.', 'muted'));
        return out;
    }
    function copy(value) {
        const b = el('button', 'connect-copy mono', value); b.type = 'button'; b.dataset.tip = 'Kopieren';
        b.addEventListener('click', async () => { try { await navigator.clipboard.writeText(value); window.bastionToast?.('Kopiert.', 'ok', 2000); } catch { /* ohne HTTPS nicht möglich */ } });
        return b;
    }

    // ---- Aktive Verbindungen oben in der Leiste ----
    const bar = document.querySelector('[data-connect-bar]');
    let known = false;
    async function refresh() {
        if (!bar) return;
        let list = [];
        try { list = (await getJson('/api/connect/')).filter(s => s.state === 'connected'); } catch { return; }
        known = list.length > 0;
        bar.hidden = !known;
        bar.querySelector('[data-connect-count]').textContent = list.length === 1 ? `${list[0].mode === 'ssh' || list[0].mode === 'rdp' ? list[0].mode.toUpperCase() : 'VPN'} ${list[0].device}` : `${list.length} Verbindungen`;
        bar.querySelector('[data-connect-list]').replaceChildren(...list.map(s => {
            const row = el('div', 'connect-row'), info = el('div');
            info.append(el('strong', '', s.device), el('small', '', [s.label, s.mode === 'device' || s.mode === 'network' ? s.address : null].filter(Boolean).join(' · ')));
            row.append(info, button('Trennen', 'secondary small', async e => { e.target.disabled = true; await stop(s.id); refresh(); }));
            return row;
        }));
    }
    if (bar) { refresh(); setInterval(() => { if (!document.hidden) refresh(); }, 15000); document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); }); }

    const updateWayLabels = () => {
        const way = read(WayKey);
        document.querySelectorAll('[data-connect-way]').forEach(n => { n.textContent = way?.agent ? `Von ${way.name} aus` : way ? 'Mit Bastion Connect' : 'Eigenen PC wählen'; });
    };
    updateWayLabels();
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-connect], [data-connect-pick]');
        if (!b || b.disabled) return;
        b.closest('details.menu')?.removeAttribute('open');
        if (b.matches('[data-connect-pick]')) { pickWay(null); return; }
        const d = b.closest('[data-popup-device]').dataset;
        start(d.popupDevice, d.popupName, b.dataset.connect);
    });
    window.bastionConnect = start;
})();
