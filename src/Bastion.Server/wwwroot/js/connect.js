// SSH, RDP und VPN vom eigenen PC aus (ab 0.49.0). Aufgebaut wird die Verbindung vom Agent auf dem eigenen PC oder,
// wenn dort keiner ist, vom Programm „Bastion Connect“. Wer zuständig ist, zeigt ein Link: Er geht auf diesem PC auf.
(() => {
    'use strict';
    const Labels = { ssh: 'SSH', rdp: 'RDP', device: 'VPN zum Gerät', network: 'VPN ins Agent-Netzwerk' };
    const WayKey = 'bastion-connect-way', SshKey = 'bastion-connect-ssh-', InstalledKey = 'bastion-connect-installed';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const button = (text, cls, onClick) => { const b = el('button', 'button' + (cls ? ' ' + cls : ''), text); b.type = 'button'; b.addEventListener('click', onClick); return b; };
    const read = key => { try { return JSON.parse(localStorage.getItem(key)); } catch { return null; } };
    const store = (key, value) => { try { value == null ? localStorage.removeItem(key) : localStorage.setItem(key, JSON.stringify(value)); } catch { /* privates Fenster */ } };
    const getJson = async url => { const r = await fetch(url, { cache: 'no-store' }); if (!r.ok || r.redirected) throw new Error(r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}`); return r.json(); };
    /** DNS im VPN an oder aus. Mit id gilt es sofort für dieses VPN, sonst nur für die nächsten. */
    const setNames = async (on, id) => {
        const r = await fetch(`/api/connect/${id ? id + '/' : ''}names?on=${on}`, { method: 'POST' }).catch(() => null);
        if (!r?.ok) window.bastionToast?.('DNS ließ sich nicht umschalten.', 'error');
        else document.querySelectorAll('[data-connect-names]').forEach(i => { i.checked = on; });
        return r?.ok;
    };
    const namesSwitch = (s, label) => {
        const l = el('label', 'connect-names', label), sw = el('span', 'asg-switch'), i = el('input');
        Object.assign(i, { type: 'checkbox', checked: s.names }); i.setAttribute('role', 'switch');
        i.addEventListener('change', async () => { i.disabled = true; if (!await setNames(i.checked, s.id)) i.checked = !i.checked; i.disabled = false; refresh(); });
        sw.append(i, el('span', 'asg-switch-track')); l.append(sw);
        return l;
    };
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
    // ---- Setup passend zum Betriebssystem, auf dem der Browser läuft ----
    const Systems = { windows: 'Windows', linux: 'Linux', macos: 'Mac' };
    const agent = `${navigator.userAgentData?.platform || ''} ${navigator.platform || ''} ${navigator.userAgent}`;
    const system = /android|iphone|ipad/i.test(agent) ? null : /win/i.test(agent) && !/darwin/i.test(agent) ? 'windows' : /mac/i.test(agent) ? 'macos' : /linux|x11/i.test(agent) ? 'linux' : null;
    const download = (label, cls, query) => { const a = el('a', 'button ' + cls, label); a.href = '/api/connect/setup' + query; a.setAttribute('download', ''); return a; };
    /** Windows und Linux laden eine Datei. Für den Mac gibt es einen Befehl, weil macOS unsignierte Programme aus dem Browser sperrt. */
    function setupLink(cls = '', os = system || 'windows', label = null) {
        const link = setupFor(cls, os, label);
        if (os === system) link.addEventListener('click', () => { const i = read(InstalledKey); if (i) { store(InstalledKey, { ...i, loaded: latest }); showUpdate(); } });
        return link;
    }
    function setupFor(cls, os, label) {
        if (os === 'macos') return button(label ?? 'Installieren', cls, macSetup);
        if (os === 'linux') return download(label ?? 'Setup herunterladen', cls, `?os=linux&arch=${/aarch64|arm64/i.test(agent) ? 'arm64' : 'amd64'}`);
        return download(label ?? 'Setup herunterladen', cls, '');
    }
    // ---- Neuere Version (ab 0.66.0) ----
    // Das Programm nennt seine Version nur beim Verbinden. Der Browser auf demselben PC merkt sie sich, damit der Hinweis auch ohne Verbindung da ist.
    const pill = document.querySelector('[data-connect-update]'), latest = pill?.dataset.connectUpdate;
    const newer = (a, b) => { const x = a.split('.').map(Number), y = b.split('.').map(Number); for (let i = 0; i < 3; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0); return false; };
    /** Version auf diesem PC, wenn es eine neuere gibt. Mit Agent auf dem PC nie: Der lädt Bastion Connect selbst. */
    function outdated() {
        const i = read(InstalledKey);
        return latest && i?.version && !read(WayKey)?.agent && newer(latest, i.version) ? i : null;
    }
    function showUpdate() {
        if (!pill) return;
        const old = outdated();
        // Nach dem Herunterladen ist Ruhe. Meldet sich beim nächsten Verbinden noch die alte Version, kommt der Hinweis wieder.
        pill.hidden = !old || old.loaded === latest;
        pill.textContent = `Bastion Connect ${latest} verfügbar`;
        if (old) pill.dataset.tip = `Auf diesem PC ist ${old.version} installiert`;
    }
    function remember(s) {
        if (s.computer) store(InstalledKey, null); else if (s.client) store(InstalledKey, { version: s.client }); else return;
        showUpdate();
    }
    const versions = (old, fresh = latest) => { const p = el('p'); p.append('Auf diesem PC: ', el('strong', 'mono', old.version), ', neu: ', el('strong', 'mono', fresh)); return p; };
    pill?.addEventListener('click', () => {
        const old = outdated();
        if (old) show('Neue Version von Bastion Connect', [versions(old), text(Steps[system || 'windows'], 'muted'), text('Installiere sie einfach über die alte Version. Offene Verbindungen enden dabei.')], [cancel('Später'), setupLink()]);
    });
    // Ein anderer Tab hat gerade verbunden oder heruntergeladen.
    window.addEventListener('storage', e => { if (e.key === InstalledKey || e.key === WayKey) showUpdate(); });

    const Steps = {
        windows: 'Lade das Setup herunter und führe es aus. Es fragt einmal nach Administratorrechten. Das Programm ist noch nicht signiert, deshalb zeigt Windows eine Warnung: „Weitere Informationen“, dann „Trotzdem ausführen“.',
        linux: 'Lade das Paket für Debian und Ubuntu herunter und öffne es, oder installiere es im Terminal: sudo apt install ./bastion-connect_*.deb',
        macos: 'Die Installation läuft über einen Befehl im Terminal. Sie gilt für Macs mit Apple-Chip und Intel.',
    };
    const Shells = {
        windows: 'Als Administrator in PowerShell einfügen.',
        linux: 'Im Terminal einfügen, für Debian und Ubuntu.',
        macos: 'Im Terminal einfügen und mit deinem Kennwort bestätigen.',
    };
    /** Installation mit einem Befehl, je Betriebssystem einer. */
    function script(commands, offered) {
        const box = el('div', 'connect-program'), tabs = el('div', 'fw-dir'), command = el('div', 'connect-command'), hint = text('', 'muted fine');
        const pick = os => {
            for (const b of tabs.children) b.setAttribute('aria-pressed', b.dataset.os === os);
            command.replaceChildren(copy(commands[os]));
            hint.textContent = `${Shells[os]} Installiert ohne Rückfragen, ersetzt eine ältere Version und gilt 24 Stunden.`;
        };
        tabs.setAttribute('role', 'group'); tabs.setAttribute('aria-label', 'Betriebssystem');
        for (const os of offered) { const b = el('button', '', Systems[os]); b.type = 'button'; b.dataset.os = os; b.addEventListener('click', () => pick(os)); tabs.append(b); }
        const head = el('div', 'connect-script-head'); head.append(el('strong', '', 'Per Skript installieren'), tabs);
        const row = button('Befehl kopieren', 'secondary small', () => command.querySelector('.connect-copy').click());
        box.append(head, command, hint, row);
        pick(offered[0]);
        return box;
    }
    async function macSetup() {
        const mine = show('Bastion Connect für den Mac', [busy('Befehl wird erstellt …')], [cancel()]);
        let command;
        try { command = (await getJson('/api/connect/setup?os=macos')).command; }
        catch (e) { if (mine === job) show('Bastion Connect für den Mac', [text(e.message, 'error')], [cancel('Schließen')]); return; }
        if (mine !== job) return;
        const box = el('div', 'connect-command'); box.append(copy(command));
        show('Bastion Connect für den Mac', [text('Öffne auf deinem Mac das Programm „Terminal“, füge diesen Befehl ein und bestätige mit deinem Kennwort:'), box,
            text('Der Befehl gilt 24 Stunden. Danach klickst du hier im Menü „VPN“ noch einmal auf den gewünschten Punkt.', 'muted')], [cancel('Schließen'), button('Befehl kopieren', '', () => box.querySelector('.connect-copy').click())]);
    }
    const cancel = (label = 'Abbrechen') => button(label, 'secondary', () => dialog.close());

    /** options.host: SSH oder RDP zu einem anderen Gerät im Netz des Agents. options.web: Seite, die nach dem Aufbau des VPN zum Öffnen angeboten wird. */
    async function start(id, name, mode, options = {}) {
        if (!await window.bastionPopup.ready(id, options.host ? null : name)) return;
        if (mode === 'ssh') askSsh({ id, name, mode, ...options }); else if (mode === 'network' && window.bastionNetworks) askNetworks({ id, name, mode, ...options }); else choose({ id, name, mode, ...options });
    }

    // ---- Weitere Netze (ab 0.80.0): vor dem Verbinden auswählen ----
    const NetsKey = 'bastion-connect-nets-', OwnKey = 'bastion-connect-own-';
    /** Gibt es weitere Netze, zeigt das Fenster sie einzeln zum Abwählen. Das Gerät prüft sie dabei, warten muss darauf niemand. */
    async function askNetworks(target) {
        const heading = `VPN ins Agent-Netzwerk über ${target.name}`;
        const mine = show(heading, [busy('Lade die Netze …')], [cancel()]);
        let info;
        try { info = await window.bastionNetworks.load(target.id); } catch { if (mine === job) choose(target); return; }
        if (mine !== job) return;
        target = { ...target, canNetworks: info.canEdit };
        const extra = info.nets.filter(n => n.on);
        if (!extra.length && !info.picks) { choose(target); return; }
        // Firewalls und Router trennen Netze voneinander, dort ist keins von selbst dabei. Gemerkt wird, was zuletzt gewählt war.
        const wanted = new Set(info.picks && read(OwnKey + target.id) || []);
        const off = new Set(read(NetsKey + target.id) || []), touched = new Set(), rows = el('div', 'connect-nets'), boxes = new Map(), known = new Map();
        const line = (key, net, note, kind) => {
            const l = el('label', 'connect-net'), i = el('input'), st = el('span', 'connect-net-state');
            Object.assign(i, { type: 'checkbox', checked: !off.has(key), disabled: kind === 'extra' && !info.supported });
            if (i.disabled) i.checked = false;
            i.addEventListener('change', () => { touched.add(key); update(); });
            l.append(i, el('span', 'mono', net), el('span', 'muted', note), st); boxes.set(key, { i, st }); rows.append(l);
            return l;
        };
        const ok = button('Verbinden', '', () => {
            const picked = [...boxes].filter(([, b]) => b.i.checked).map(([k]) => k);
            // Gemerkt wird nur, was jemand selbst abgewählt hat, nicht was gerade nicht erreichbar war.
            const keep = [...boxes].filter(([k, b]) => !b.i.checked && (touched.has(k) || off.has(k) && !known.has(k))).map(([k]) => k);
            store(NetsKey + target.id, keep.length ? keep : null);
            if (info.picks) { const own = picked.filter(k => k[0] === '='); store(OwnKey + target.id, own.length ? own : null); }
            choose({ ...target, nets: info.supported ? picked.join(',') : null });
        });
        const usable = () => [...boxes].filter(([, b]) => !b.i.disabled), full = () => usable().every(([, b]) => b.i.checked);
        const all = button('Alle', 'secondary small', () => { const on = !full(); usable().forEach(([k, b]) => { if (b.i.checked !== on) { b.i.checked = on; touched.add(k); } }); update(); });
        const update = () => {
            ok.disabled = ![...boxes.values()].some(b => b.i.checked);
            all.hidden = usable().length < 2;
            all.textContent = full() ? 'Keine' : 'Alle';
        };
        const own = info.picks ? el('p', 'muted fine', 'Frage das Gerät nach seinen Netzen …') : line('=', 'Netz des Geräts', 'in dem es selbst hängt');
        if (info.picks) rows.append(own);
        extra.forEach(n => { line('+' + n.net, n.net, [n.description, window.bastionNetworks.origin(n, 'device')].filter(Boolean).join(' · '), 'extra').title = ''; });
        const notes = info.supported ? [] : [text(`Weitere Netze brauchen Agent ${info.needs}, installiert ist ${info.version}. Das Netz des Geräts geht schon.`, 'connect-warn')];
        const edit = button('Netze bearbeiten', 'secondary', () => { dialog.close(); window.bastionNetworks.open('device', target.id, () => askNetworks(target)); });
        if (info.picks) notes.push(text('Dieses Gerät trennt Netze voneinander. Das VPN verbindet deshalb nur, was du hier auswählst. Das Netz zum Internet steht nicht dabei.', 'muted'));
        const top = el('div', 'connect-nets-head');
        top.append(text('Welche Netze soll das VPN einbinden?'), all);
        const view = show(heading, [top, rows, ...notes], [...(info.canEdit ? [edit] : []), cancel(), ok]);
        update();
        if (!info.supported) return;
        extra.forEach(n => boxes.get('+' + n.net).st.replaceChildren(window.bastionNetworks.state(null, true)));
        let r;
        try { r = await window.bastionNetworks.check(target.id); } catch { r = { ok: false }; }
        if (view !== job) return;
        extra.forEach(n => {
            const key = '+' + n.net, b = boxes.get(key), found = r.ok ? r.results.find(x => x.net === n.net) : { state: 'unknown', reason: r.message || 'Die Prüfung ist fehlgeschlagen.' };
            b.st.replaceChildren(window.bastionNetworks.state(found));
            if (found?.state === 'unreachable') { known.set(key, found); if (!touched.has(key)) b.i.checked = false; }
        });
        if (info.picks) {
            for (const net of r.ok ? r.own : []) { const l = line('=' + net, net, 'Netz des Geräts'); boxes.get('=' + net).i.checked = wanted.has('=' + net); rows.insertBefore(l, own); }
            if (r.ok && r.own.length) own.remove(); else own.textContent = r.ok ? 'Das Gerät nennt keine eigenen Netze.' : r.message || 'Das Gerät hat nicht geantwortet.';
        } else if (r.ok && r.own.length) {
            // Hängt das Gerät in mehreren Netzen, lässt sich jedes einzeln abwählen.
            const whole = boxes.get('=').i.checked;
            boxes.delete('=');
            const before = rows.children[1];
            r.own.forEach(net => { const l = line('=' + net, net, 'Netz des Geräts'); if (!whole) boxes.get('=' + net).i.checked = false; rows.insertBefore(l, before); });
            own.remove();
        }
        update();
    }

    function askSsh(target) {
        const key = SshKey + target.id + (target.host ? '-' + target.host : ''), saved = read(key) || {};
        const form = el('form', 'connect-form');
        const field = (label, attrs) => { const l = el('label', 'field', label), i = el('input'); Object.assign(i, attrs); l.append(i); form.append(l); return i; };
        const user = field('Benutzer', { value: saved.user || '', required: true, maxLength: 64, autocomplete: 'off', spellcheck: false, pattern: '[A-Za-z0-9_][A-Za-z0-9._@\\\\\\-]*' });
        const port = field('Port', { type: 'number', value: saved.port || 22, min: 1, max: 65535, required: true });
        form.id = 'connect-ssh';
        form.addEventListener('submit', e => {
            e.preventDefault();
            const values = { user: user.value.trim(), port: +port.value };
            store(key, values);
            choose({ ...target, ...values });
        });
        const ok = el('button', 'button', 'Verbinden'); ok.type = 'submit'; ok.setAttribute('form', form.id);
        show(`SSH zu ${target.name}`, [form, text('Das Kennwort fragt danach das SSH-Fenster auf deinem PC ab, beim Tippen bleibt es unsichtbar.'),
            text('Viele Linux-Server lassen root nicht mit Kennwort zu. Nimm dann einen anderen Benutzer oder einen Schlüssel.')], [cancel(), ok]);
        user.focus();
    }

    // ---- Eigene PCs ----
    /** Welcher PC das ist, zeigt der Link: Er geht dort auf, wo der Browser läuft. Danach merkt sich der Browser den Agent. */
    const choose = target => connect(target, read(WayKey)?.agent ? read(WayKey) : null);
    async function manage(note) {
        const heading = 'Bastion Connect';
        const mine = show(heading, [busy('Lade deine PCs …')], [cancel()]);
        let list;
        try { list = await getJson('/api/connect/computers'); }
        catch (e) { if (mine === job) show(heading, [text(e.message, 'error')], [cancel('Schließen')]); return; }
        if (mine !== job) return;
        const content = [];
        if (note) content.push(text(note, 'error'));
        content.push(text('Mit Bastion Connect verbindest du dich von deinem eigenen PC aus mit einem Gerät: per VPN, SSH oder RDP, ohne im Router einen Port zu öffnen. Unter Windows schickt es in der Fernwartung auch Tasten wie die Windows-Taste an das Gerät.'));
        const need = el('div', 'notice info-box'); need.append(el('strong', '', 'Du brauchst es nur auf einem PC ohne Bastion-Agent.'), text('Ist der Agent auf deinem PC installiert, übernimmt er das alles selbst.')); content.push(need);
        if (list.demo) { content.push(text('In der Demo sind Download und Verbindungen ausgeschaltet, denn die Geräte sind erfunden.')); show(heading, content, [cancel('Schließen')]); return; }
        content.push(text('Klicke am Gerät im Menü „VPN“ auf den gewünschten Punkt. Bastion erkennt deinen PC dann von selbst. Beim ersten Mal fragt der PC einmal nach, ob du das warst.'));
        if (list.computers.length) {
            const rows = el('div', 'connect-pcs');
            for (const c of list.computers) {
                const r = el('div', 'connect-pc'), info = el('div');
                info.append(el('strong', '', c.name), el('small', '', [c.customer, c.account, c.online ? null : 'offline'].filter(Boolean).join(' · ')));
                r.append(info);
                if (c.version) {
                    const v = el('span', 'badge mono' + (c.latest ? ' warn' : ''), 'Agent ' + c.version);
                    v.dataset.tip = c.latest ? `Agent veraltet, freigegeben ist ${c.latest}` : 'Der Agent ist aktuell und hält Bastion Connect selbst auf dem neuesten Stand.';
                    r.append(v);
                }
                r.append(button('Entfernen', 'danger small', async () => {
                    if (!await window.bastionConfirm(`${c.name || 'Diesen PC'} entfernen? Verbindungen starten dort dann nicht mehr von selbst.`)) return;
                    const res = await fetch(`/api/connect/computers/${c.id}/unlink`, { method: 'POST' }).catch(() => null);
                    if (read(WayKey)?.agent === c.id) { store(WayKey, null); updateWayLabels(); }
                    manage(res?.ok ? null : 'Der PC ließ sich nicht entfernen.');
                }));
                rows.append(r);
            }
            content.push(el('strong', '', 'Deine PCs mit Agent'), rows);
        }
        const old = outdated();
        if (old) { const u = el('div', 'connect-program'); u.append(el('strong', '', `Bastion Connect ${latest} ist da`), versions(old), setupLink('secondary small')); content.push(u); }
        else if (read(InstalledKey)?.version) content.push(...edition(read(InstalledKey).version, !!latest));
        const program = el('div', 'connect-program');
        program.append(el('strong', '', 'Kein Agent auf deinem PC?'), text('Dann übernimmt das kleine Programm „Bastion Connect“ die Verbindung.'));
        const offered = Object.keys(Systems).filter(os => list.setups[os]).sort((a, b) => (b === system) - (a === system)); // der eigene PC zuerst
        const buttons = el('div', 'connect-setups');
        for (const os of offered) buttons.append(setupLink('secondary small', os, 'Für ' + Systems[os]));
        program.append(offered.length ? buttons : text('Das Setup fehlt in diesem Server-Image.', 'muted'));
        content.push(program);
        const commands = offered.filter(os => list.commands?.[os]);
        if (commands.length) content.push(script(list.commands, commands));
        show(heading, content, [cancel('Schließen')]);
        if (list.version) { const v = el('span', 'badge', 'Version ' + list.version); v.dataset.tip = 'Aktuelle Version von Bastion Connect auf diesem Server'; title.append(' ', v); }
    }

    // ---- Verbinden ----
    async function connect(target, way) {
        const heading = `${Labels[target.mode]}${target.mode === 'network' ? ' über' : target.mode === 'device' ? '' : ' zu'} ${target.name}`.replace('zum Gerät ', 'zu ');
        const mine = show(heading, [busy(way ? `Der Agent auf ${way.name} baut die Verbindung auf …` : 'Dein PC wird erkannt …'), ...(way ? [] : [text('Fragt der Browser nach, erlaube ihm, den Link zu öffnen.', 'muted')])], [cancel()]);
        const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const fields = new URLSearchParams({ mode: target.mode, __RequestVerificationToken: token });
        if (target.user) fields.set('user', target.user);
        if (target.port) fields.set('port', target.port);
        if (target.host) fields.set('host', target.host);
        if (target.nets) fields.set('nets', target.nets);
        if (way) fields.set('via', way.agent);
        let r;
        try {
            const res = await fetch(`/devices/${target.id}?handler=Connect`, { method: 'POST', body: fields });
            r = res.ok && !res.redirected ? await res.json() : { ok: false, message: res.ok || res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        if (mine !== job) { if (r.ok) stop(r.id); return; }
        const retry = (cls = '') => button('Noch einmal', cls, () => connect(target, null));
        if (!r.ok) {
            // PC nicht mehr verknüpft oder sein Agent offline: neu erkennen.
            if (r.choose && way) { store(WayKey, null); updateWayLabels(); connect(target, null); return; }
            show(heading, [text(r.message, 'error')], [cancel('Schließen')]); return;
        }
        if (r.url) location.href = r.url;
        const began = Date.now();
        let offered = false, shown = '', view = mine, told = '';
        const render = (key, content, buttons) => { if (key !== shown) { shown = key; view = show(heading, content, buttons); } };
        while (view === job) {
            await new Promise(ok => setTimeout(ok, 700));
            let s;
            try { s = await getJson(`/api/connect/${r.id}`); } catch { continue; }
            if (view !== job) break;
            if (s.computer?.allowed && s.computer.remember && !way) { way = { agent: s.computer.id, name: s.computer.name }; store(WayKey, way); updateWayLabels(); }
            const from = s.computer?.id ?? s.client;
            if (from && from !== told) { told = from; remember(s); }
            if (s.state === 'connected') { refresh(); render('connected' + s.names + s.domains + s.program, connected(s, target), [button('Trennen', 'secondary', async () => { await stop(r.id); dialog.close(); refresh(); }), cancel('Schließen')]); }
            else if (s.state === 'error') { render('error', [text(s.message || 'Die Verbindung ist fehlgeschlagen.', 'error'), ...updateHint(s)], [...(way ? [] : [setupLink('secondary')]), retry(), cancel('Schließen')]); return; }
            else if (s.state === 'ended') { refresh(); render('ended', [text(s.message || 'Getrennt.')], [retry(), cancel('Schließen')]); return; }
            else if (s.state === 'waiting' && s.computer && !s.computer.allowed)
                render('ask', [busy(`Bestätige die Rückfrage auf ${s.computer.name} …`), text('Sie erscheint gleich in einem eigenen Fenster. Das ist nur beim ersten Mal nötig.', 'muted')], [cancel()]);
            else if (s.state === 'waiting' && s.computer) render('agent', [busy(`Der Agent auf ${s.computer.name} baut die Verbindung auf …`)], [cancel()]);
            else if (s.state === 'connecting') render('connecting' + s.program, [busy('Verbindung wird aufgebaut …'), ...updateHint(s)], [cancel()]);
            else if (s.state === 'waiting' && !way && !offered && Date.now() - began > 8000) {
                offered = true;
                render('setup', [text('Hat sich nichts geöffnet? Dann gibt es auf diesem PC keinen aktuellen Agent und kein Bastion Connect.'),
                    text(Steps[system || 'windows'], 'muted')],
                    [cancel(), retry('secondary'), setupLink()]);
            }
        }
        // Dialog vorher geschlossen: Was noch nicht steht, wird abgebrochen. Eine stehende Verbindung läuft weiter.
        if (!shown.startsWith('connected')) stop(r.id);
    }
    /** Welche Version die Verbindung aufbaut, zum Beispiel „Bastion Connect 1.17.2, aktuell“. */
    function edition(version, current, agent) {
        if (!version) return [];
        const p = el('p', 'connect-version muted'), state = current ? 'aktuell' : current === false && agent ? 'der Agent bringt die neue Version selbst mit' : '';
        p.append(`Bastion Connect ${version}`, ...(state ? [', ', el('span', current ? 'connect-current' : '', state)] : []));
        return [p];
    }
    /** Version auf diesem PC. Gibt es eine neuere, steht das Setup dabei: einfach darüber installieren. */
    function updateHint(s) {
        if (!s.update) return edition(s.program, s.current, !s.client);
        const p = el('div', 'connect-program');
        p.append(el('strong', '', `Bastion Connect ${s.update} ist da`), versions({ version: s.program }, s.update), text('Installiere sie einfach über die alte Version. Offene Verbindungen enden dabei.'), setupLink('secondary small'));
        return [p];
    }
    const number = ip => ip.split('.').reduce((n, p) => n * 256 + +p, 0);
    /** Adresse aus dem Netz des Agents, wie sie von diesem PC aus gilt (Ersatzadresse, wenn sich Netze überschneiden). null = nicht im VPN. */
    function viaVpn(ip, routes) {
        for (const r of routes) {
            const [base, bits] = r.remote.split('/'), size = 2 ** (32 - bits), offset = number(ip) - number(base);
            if (offset < 0 || offset >= size) continue;
            const n = number(r.local.split('/')[0]) + offset;
            return [24, 16, 8, 0].map(shift => Math.floor(n / 2 ** shift) % 256).join('.');
        }
        return null;
    }
    function webLink(s, target) {
        const url = new URL(target.web), ip = /^[\d.]+$/.test(url.hostname) ? viaVpn(url.hostname, s.routes) : url.hostname;
        if (!ip) return [text(`${url.hostname} liegt in keinem Netz, das dieses VPN einbindet. Nimm stattdessen „URL im Agentennetz“.`, 'connect-warn')];
        url.hostname = ip;
        const a = el('a', 'button', `${target.webName} öffnen`), p = el('p', 'connect-web');
        Object.assign(a, { href: url.href, target: '_blank', rel: 'noopener noreferrer' });
        p.append(a, el('span', 'mono muted', url.href.replace(/\/$/, '')));
        return [p];
    }
    function connected(s, target) {
        const out = [];
        const ok = el('p', 'connect-ok'); ok.append(el('span', 'status online', 'Verbunden')); out.push(ok);
        if (s.mode === 'ssh' || s.mode === 'rdp') { out.push(text('Das Fenster ist auf deinem PC geöffnet. Schließt du es dort, endet auch die Verbindung.'), ...updateHint(s)); return out; }
        if (target.web) out.push(...webLink(s, target));
        if (s.address) {
            const a = el('p', 'connect-address'); a.append(`${s.device} erreichst du unter `, copy(s.address)); out.push(a);
            if (s.name) a.append(' oder ', copy(s.name));
        }
        if (s.routes.length) {
            const t = el('table', 'connect-routes'), h = el('tr'); h.append(el('th', '', 'Netz beim Agent'), el('th', '', 'Von deinem PC aus')); t.append(h);
            for (const r of s.routes) { const tr = el('tr'), local = el('td'); local.append(copy(r.local)); tr.append(el('td', 'mono', r.remote), local); t.append(tr); }
            out.push(t);
            const moved = s.routes.find(r => r.remote !== r.local);
            if (moved) out.push(text(`Achtung: ${moved.remote} überschneidet sich mit einem Netz, in dem dein PC schon hängt, oder mit einem anderen offenen VPN. Damit nichts verwechselt wird, gilt dort die Ersatzadresse. Der hintere Teil der Adresse bleibt gleich.`, 'connect-warn'));
        }
        if (s.names != null) out.push(namesSwitch(s, 'Namen beim Kunden nachschlagen (DNS)'));
        if (s.names && !s.domains.length) out.push(text('Auf diesem PC lassen sich keine Namen umleiten, die Adressen gehen trotzdem.', 'muted'));
        if (s.names && s.domains.length) {
            const d = el('p', 'connect-address'); d.append('Namen, die dein PC jetzt beim Kunden nachschlägt: ');
            s.domains.forEach((name, i) => d.append(i ? ', ' : '', el('span', 'mono', '*.' + name)));
            out.push(d);
        }
        if (s.skipped.length) out.push(text(`Nicht eingebunden: ${s.skipped.join(', ')}. Diese Netze überschneiden sich mit anderen, in denen dein PC schon hängt, und so große Netze haben nicht genug Ersatzadressen. Trenne andere VPNs oder wähle weniger Netze aus.`, 'connect-warn'));
        if (s.mode === 'network' && target.canNetworks) { const p = el('p', 'fine'), b = el('button', 'link-button', 'Netze bearbeiten'); b.type = 'button'; b.addEventListener('click', () => { dialog.close(); window.bastionNetworks.open('device', target.id); }); p.append(b); out.push(p); }
        out.push(text(`Du kannst dieses Fenster schließen, das VPN bleibt aktiv. Trennen kannst du es jederzeit oben in der Leiste oder am Symbol ${system === 'macos' ? 'in der Menüleiste' : 'neben der Uhr'}. Weitere VPNs kannst du dazu öffnen.`, 'muted'), ...updateHint(s));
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
            if (s.names != null) row.append(info, namesSwitch(s, 'DNS')); else row.append(info);
            row.append(button('Trennen', 'secondary small', async e => { e.target.disabled = true; await stop(s.id); refresh(); }));
            return row;
        }));
    }
    if (bar) { refresh(); setInterval(() => { if (!document.hidden) refresh(); }, 15000); document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); }); }

    const updateWayLabels = () => {
        const way = read(WayKey);
        document.querySelectorAll('[data-connect-way]').forEach(n => { n.textContent = way?.agent ? `Von ${way.name} aus` : 'Bastion Connect'; });
    };
    updateWayLabels();
    showUpdate();
    // Schalter im Menü „VPN“: gilt für das nächste VPN und für alle, die gerade offen sind.
    document.addEventListener('change', async e => {
        if (!e.target.matches?.('[data-connect-names]')) return;
        const on = e.target.checked;
        if (!await setNames(on)) { e.target.checked = !on; return; }
        try { for (const s of await getJson('/api/connect/')) if (s.names != null && s.names !== on) await setNames(on, s.id); } catch { /* keine offen */ }
        refresh();
    });
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-connect], [data-connect-pick]');
        if (!b || b.disabled) return;
        b.closest('details.menu')?.removeAttribute('open');
        if (b.matches('[data-connect-pick]')) { manage(); return; }
        const d = b.closest('[data-popup-device]').dataset;
        start(d.popupDevice, d.popupName, b.dataset.connect);
    });
    window.bastionConnect = start;
})();
