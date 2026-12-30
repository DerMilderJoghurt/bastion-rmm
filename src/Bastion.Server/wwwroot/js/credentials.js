// Gespeicherte Zugänge für SSH und RDP (ab 0.113.0): Liste an Kunde, Standort, Gerät und über alle Kunden, Anlegen, Ändern, Testen.
//   bastionCredentials.edit({ scope, place, kind }, fertig)   Fenster zum Anlegen, auch aus der Auswahl beim Verbinden (connect.js)
//   bastionCredentials.given(ask)                             fragt nach dem Code oder dem Kennwort für Bastion, null = abgebrochen
// Kennwörter und Schlüssel kommen nie vom Server zurück. Beim Ändern bleiben leere Felder ohne Wirkung.
(() => {
    'use strict';
    const Page = '/credentials', { el, icon, button, iconButton, field, input, select, check, call, finds } = window.bastionDom;
    const P = { pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', test: 'M5 13l4 4L19 7', key: 'M8 15a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 11h9v4M17 11v3', hide: 'M3 3l18 18M10 6.200A9 9 0 0 1 12 6c5 0 8 4 9 6a14 14 0 0 1-2.5 3.300M6.5 7.700A14 14 0 0 0 3 12c1 2 4 6 9 6a9 9 0 0 0 4-.9', show: 'M3 12c1-2 4-6 9-6s8 4 9 6c-1 2-4 6-9 6s-8-4-9-6zM12 9.500a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5z', devices: 'M3 4h18v12H3zM8 20h8M12 16v4' };
    const Kinds = { ssh: 'SSH', rdp: 'RDP' }, Ports = { ssh: 22, rdp: 3389 };
    const Applies = [['all', 'Alle Geräte'], ['domain', 'Nur Geräte in der Domäne'], ['local', 'Nur Geräte ohne Domäne']];
    const Scopes = { customer: 'Kunde', site: 'Standort', device: 'Gerät' };
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...args })}`;
    const post = async (handler, values) => { try { return await call(url(handler), values); } catch (e) { return { ok: false, message: e.message }; } };
    const say = r => window.bastionToast(r.message, r.ok ? 'ok' : 'error');
    const count = n => n === 1 ? '1 Gerät' : `${n} Geräte`;
    const day = d => { const [y, m, t] = d.split('-').map(Number); return new Date(y, m - 1, t).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }); };
    const moment = ms => new Date(ms).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    const account = c => c.domain ? `${c.domain}\\${c.user}` : c.user;
    const later = days => days < 0 ? 'abgelaufen' : days === 0 ? 'läuft heute ab' : days === 1 ? 'läuft morgen ab' : `läuft in ${days} Tagen ab`;

    /** Kennwort eines Zugangs: Der Browser soll es weder merken noch vorschlagen. */
    const secret = (placeholder = '') => { const i = input('', { type: 'password', placeholder }); i.autocomplete = 'new-password'; i.maxLength = 512; i.dataset.noDraft = ''; return i; };

    function given(ask) {
        return new Promise(done => {
            const f = window.bastionDialog('Bestätige, dass du es bist'), i = input('', { type: ask === 'code' ? 'text' : 'password' });
            i.autocomplete = ask === 'code' ? 'one-time-code' : 'current-password'; i.dataset.noDraft = i.dataset.noDirty = '';
            if (ask === 'code') { i.inputMode = 'numeric'; i.maxLength = 8; }
            f.content.append(el('p', 'muted', 'Dieser Zugang verlangt vor jedem Verbinden eine Bestätigung.'), field(ask === 'code' ? 'Code aus deiner Authenticator-App' : 'Dein Kennwort für Bastion', i));
            let value = null;
            const go = () => { if (i.value) { value = i.value; f.d.close(); } else i.focus(); };
            f.ok.textContent = 'Weiter'; f.ok.addEventListener('click', go);
            i.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); go(); } });
            f.d.addEventListener('close', () => done(value));
            i.focus();
        });
    }

    /** Ein einziger Anmeldeversuch an einem Gerät. */
    async function test(c, device) {
        window.bastionToast('Der Zugang wird getestet …', 'info');
        let r = await post('Test', { credential: c.id, device });
        if (r.ask) { const g = await given(r.ask); if (g === null) return; r = await post('Test', { credential: c.id, device, given: g }); }
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 4000 : 9000);
    }

    /** Geräte, für die der Zugang gilt. Mit pick lässt sich eins zum Testen wählen. */
    async function devices(c, pick) {
        const f = window.bastionDialog(pick ? 'An welchem Gerät testen?' : 'Gilt für diese Geräte'), q = input('', { type: 'search', placeholder: 'Name oder Standort suchen …' }), list = el('div', 'cred-devices', el('p', 'muted', 'Lade …'));
        f.head.after(raw('small', 'muted', c.title)); f.cancel.textContent = 'Schließen'; f.ok.remove(); q.dataset.noDraft = q.dataset.noDirty = '';
        if (pick) f.content.append(el('p', 'muted', 'Bastion meldet sich dort genau einmal an, damit kein Konto gesperrt wird.'));
        f.content.append(q, list);
        let all;
        try { all = (await call(url('Devices', { credential: c.id }))).devices; } catch (e) { list.replaceChildren(el('p', 'av-error', e.message)); return; }
        const draw = () => {
            const hits = all.filter(d => finds(`${d.name} ${d.site}`, q.value));
            list.replaceChildren(...hits.slice(0, 200).map(d => {
                const name = raw('strong', '', d.name), dot = el('span', 'connect-dot' + (d.online ? ' on' : '')), info = el('div', '', name, raw('small', 'muted block', d.site));
                const row = el('div', 'cred-device', dot, info);
                if (pick) { const b = button('Testen', 'secondary small', () => { f.d.close(); test(c, d.id); }); b.disabled = !d.online; if (!d.online) b.dataset.tip = 'Das Gerät ist offline.'; row.append(b); }
                else { const a = el('a', 'plain', 'Öffnen'); a.href = `/devices/${d.id}?tab=credentials`; row.append(a); }
                return row;
            }), ...(hits.length ? [] : [el('p', 'muted', all.length ? 'Nichts gefunden.' : 'Für kein Gerät.')]));
        };
        q.addEventListener('input', draw); draw();
    }

    /** Nur das Kennwort oder den Schlüssel tauschen, an einer Stelle für alle Geräte. */
    function replace(c, done) {
        const f = window.bastionDialog('Kennwort ersetzen'), one = secret(), error = el('p', 'av-error'); error.hidden = true;
        f.head.after(raw('small', 'muted', c.title));
        f.content.append(el('p', '', c.devices === 1 ? 'Das neue Kennwort gilt sofort beim Verbinden mit 1 Gerät.' : `Das neue Kennwort gilt sofort beim Verbinden mit ${c.devices} Geräten.`),
            el('p', 'muted', 'Bastion ändert dabei nur den gespeicherten Zugang. Das Kennwort des Kontos selbst änderst du in Windows, in der Domäne oder auf dem Server.'), field('Neues Kennwort', one), error);
        f.ok.textContent = 'Ersetzen';
        f.ok.addEventListener('click', async () => {
            if (!one.value) { one.focus(); return; }
            f.ok.disabled = true;
            const r = await post('Save', { credential: c.id, password: one.value });
            f.ok.disabled = false;
            if (r.ok) { f.d.close(); say(r); done(); } else { error.textContent = r.message; error.hidden = false; }
        });
        one.focus();
    }

    /** at = { scope, place, kind?, ips?, domain?, name? } beim Anlegen, c = Zugang beim Ändern. */
    async function edit(at, done, c) {
        const f = window.bastionDialog(c ? 'Zugang bearbeiten' : 'Zugang hinzufügen', 'cred-dialog'), error = el('p', 'av-error'); error.hidden = true;
        let places = { customers: [], users: [] };
        f.ok.textContent = 'Speichern'; f.ok.disabled = true;
        try { places = await call(url('Places')); } catch (e) { error.textContent = e.message; error.hidden = false; f.content.append(error); return; }
        if (!f.d.isConnected) return;
        f.ok.disabled = false;
        const here = c ? c.from : at.scope, onDevice = here === 'device';
        if (c) f.head.after(el('small', 'muted', `${Scopes[c.from]}: `, raw('span', '', c.source)));

        // Wo: nur in der Übersicht wählbar.
        const customer = select([['', 'Kunde wählen'], ...places.customers.map(x => [x.id, x.name])], ''), site = select([['', 'Alle Standorte']], '');
        customer.translate = false;
        customer.addEventListener('change', () => { site.replaceChildren(new Option('Alle Standorte', ''), ...(places.customers.find(x => x.id === customer.value)?.sites ?? []).map(s => { const o = new Option(s.name, s.id); o.translate = false; return o; })); });
        const where = !c && !at.place ? el('div', 'cred-two', field('Kunde', customer), field('Standort', site)) : null;

        const kind = select([['rdp', 'RDP (Windows-Oberfläche)'], ['ssh', 'SSH (Befehlszeile)']], c?.kind ?? at.kind ?? 'rdp');
        const port = input(String(c?.port ?? Ports[kind.value]), { type: 'number' }); port.min = 1; port.max = 65535;
        const name = input(c?.name ?? (onDevice && !c ? at.name ?? '' : ''), { max: 100, placeholder: 'Zum Beispiel Domänen-Administrator' });
        const user = input(c?.user ?? '', { max: 104 }), domain = input(c?.domain ?? '', { max: 255, placeholder: 'Leer = lokales Konto' });
        const password = secret(c?.hasPassword ? 'Gespeichert, leer lassen = bleibt' : ''), key = input('', { lines: 4, mono: true, placeholder: c?.hasKey ? 'Gespeichert, leer lassen = bleibt' : '-----BEGIN OPENSSH PRIVATE KEY-----' }), phrase = secret();
        key.dataset.noDraft = ''; key.autocomplete = 'off';
        const file = el('input'); file.type = 'file'; file.hidden = true;
        file.addEventListener('change', async () => { const x = file.files[0]; if (!x) return; if (x.size > 20000) { window.bastionToast('Das ist keine Schlüsseldatei.', 'error'); return; } key.value = await x.text(); file.value = ''; });
        const noPassword = check('Gespeichertes Kennwort löschen', false), noKey = check('Gespeicherten Schlüssel löschen', false);
        const keyBox = el('div', '', field('Privater SSH-Schlüssel', key, 'Statt eines Kennworts. Ein Schlüssel von PuTTY geht auch.'), el('div', 'cred-file', button('Aus Datei laden', 'secondary small', () => file.click()), file), field('Kennwort des Schlüssels', phrase, 'Nur wenn der Schlüssel mit einem Kennwort geschützt ist.'), c?.hasKey && noKey);

        // Ziel: folgt dem Inventar, bis jemand eine Adresse einträgt.
        const ips = at.ips ?? [], host = input((c ?? at).host ?? '', { max: 45, mono: true, placeholder: '192.168.1.10' });
        const target = select([['', onDevice && ips.length ? `Automatisch, gerade ${ips[0]}` : 'Automatisch aus dem Inventar'], ...ips.map(ip => [ip, ip]), ['own', 'Andere Adresse …']], !(c ?? at).host ? '' : ips.includes((c ?? at).host) ? (c ?? at).host : 'own');
        const targetHint = el('small', 'muted'), targetField = field('IP-Adresse', target); targetField.append(targetHint);
        const hostField = field('Feste Adresse', host);

        const applies = select(Applies, c?.applies ?? 'all'); let chosen = !!c;
        applies.addEventListener('change', () => { chosen = true; });
        const appliesField = field('Gilt für', applies, 'Ob ein Gerät in einer Domäne ist, steht im Inventar. Backup-Server und Hyper-V-Hosts sind es oft nicht.');

        const who = select([['all', 'Alle mit dem Recht „Zugänge benutzen“'], ['some', 'Nur bestimmte Benutzer']], c?.users.length ? 'some' : 'all'), mine = new Set(c?.users.map(u => u.id));
        const people = el('div', 'cred-people', ...places.users.map(u => { const k = check(u.name, mine.has(u.id), on => { if (on) mine.add(u.id); else mine.delete(u.id); }); k.lastChild.translate = false; return k; }));
        const confirm = check('Vor jedem Verbinden bestätigen lassen', c?.confirm, null, 'Mit dem Code der Authenticator-App oder, ohne sie, mit dem Kennwort für Bastion.');
        const ends = input(c?.expires ?? '', { type: 'date' }), remind = select([[7, '7 Tage vorher'], [14, '14 Tage vorher'], [30, '30 Tage vorher'], [60, '60 Tage vorher'], [90, '90 Tage vorher']], String(c?.remind ?? 14));
        const remindField = field('Erinnern', remind), note = input(c?.note ?? '', { lines: 2, max: 1000 });

        function sync() {
            const rdp = kind.value === 'rdp', all = here !== 'device';
            domainField.hidden = !rdp; keyBox.hidden = rdp;
            hostField.hidden = target.value !== 'own'; people.hidden = who.value !== 'some'; remindField.hidden = !ends.value;
            appliesField.hidden = !all || target.value !== '';
            targetHint.textContent = target.value === '' ? (all ? 'Bei jedem Gerät die Adresse, die gerade im Inventar steht.' : 'Ändert sich die Adresse im Inventar, gilt die neue.')
                : target.value === 'own' ? 'Für ein Gerät ohne Agent im selben Netz, zum Beispiel einen Switch. Die Verbindung läuft über ein Gerät mit Agent, das online ist.' : 'Diese Adresse bleibt fest, auch wenn sich das Inventar ändert.';
            if (!chosen && all) applies.value = rdp && domain.value.trim() ? 'domain' : 'all';
        }
        const domainField = field('Domäne', domain);
        let port0 = Ports[kind.value];
        kind.addEventListener('change', () => { if (+port.value === port0) port.value = Ports[kind.value]; port0 = Ports[kind.value]; sync(); });
        for (const x of [target, who, ends]) x.addEventListener('change', sync);
        domain.addEventListener('input', sync);
        if (onDevice && !c && at.domain) domain.value = at.domain;
        for (const x of [name, user, domain, note]) x.translate = false;

        f.content.append(...[where, el('div', 'cred-two', field('Art', kind), field('Port', port)), field('Servername', name, 'Freiwillig. So heißt der Zugang in der Auswahl.'),
            el('div', 'cred-two', field('Benutzer', user), domainField), field('Kennwort', password, 'Bastion speichert es verschlüsselt und zeigt es nie wieder an.'), c?.hasPassword && noPassword, keyBox,
            targetField, hostField, appliesField, field('Wer darf ihn benutzen?', who), people, confirm, el('div', 'cred-two', field('Läuft ab am', ends, 'Freiwillig, zum Beispiel wenn das Kennwort regelmäßig gewechselt wird.'), remindField), field('Notiz', note), error].filter(Boolean));
        sync();
        const fail = t => { error.textContent = t; error.hidden = false; error.scrollIntoView({ block: 'nearest' }); };
        f.ok.addEventListener('click', async () => {
            error.hidden = true;
            const scope = c ? null : at.place ? at.scope : site.value ? 'site' : 'customer', place = c ? null : at.place || site.value || customer.value;
            if (!c && !place) return fail('Bitte einen Kunden wählen.');
            if (!user.value.trim()) { user.focus(); return fail('Bitte einen Benutzer angeben.'); }
            if (target.value === 'own' && !host.value.trim()) { host.focus(); return fail('Bitte die Adresse angeben.'); }
            if (who.value === 'some' && !mine.size) return fail('Bitte mindestens einen Benutzer wählen.');
            const fresh = password.value || key.value.trim();
            if (c && fresh && c.devices > 1 && !await window.bastionConfirm(`Die neuen Zugangsdaten gelten sofort beim Verbinden mit ${c.devices} Geräten.`, { ok: 'Speichern', title: 'Zugangsdaten ersetzen?' })) return;
            f.ok.disabled = true;
            const r = await post('Save', {
                credential: c?.id, scope, place, kind: kind.value, name: name.value, host: target.value === 'own' ? host.value.trim() : target.value || 'auto', port: port.value, user: user.value, domain: domain.value.trim() || '-',
                password: password.value || null, key: key.value.trim() || null, passphrase: phrase.value || null, clear: noPassword.input.checked ? 'password' : noKey.input.checked ? 'key' : null, note: note.value, applies: applies.value,
                users: who.value === 'some' ? [...mine].join(',') : 'all', confirm: confirm.input.checked, expires: ends.value || '-', remind: remind.value,
            });
            f.ok.disabled = false;
            if (!r.ok) return fail(r.message);
            f.d.close(); say(r); done?.(r.id);
        });
        (where ? customer : c ? name : user).focus();
    }

    // ---- Liste ----
    function list(root) {
        const { scope, place } = root.dataset, table = root.querySelector('table'), body = table.tBodies[0], q = root.querySelector('[data-cred-search]'), add = root.querySelector('[data-cred-new]'), all = !place, wide = table.tHead.rows[0].cells.length;
        let at = { scope, place }, rows = [];
        const bulk = window.bastionBulk(table, { one: 'Zugang', many: 'Zugänge', need: 'credentials.delete', remove: c => post('Delete', { credential: c.id }), done: () => load(), text: items => { const n = Math.max(...items.map(c => c.devices)); return n > 1 ? `Danach fehlen sie beim Verbinden, einer davon an ${n} Geräten.` : 'Danach fehlen sie beim Verbinden.'; } });

        async function load(silent) {
            let r;
            try { r = await call(url('List', all ? {} : { scope, place })); } catch (e) { if (silent) throw e; body.replaceChildren(el('tr', '', Object.assign(el('td', 'empty-row', e.message), { colSpan: wide }))); return; }
            if (silent && (window.bastionFresh.busy() || window.bastionFresh.same('credentials' + place, r))) return;
            window.bastionFresh.same('credentials' + place, r);
            at = { scope, place, ips: r.ips, domain: r.domain, name: r.name, online: r.online }; rows = r.rows; add.hidden = !r.add; draw();
        }
        async function remove(c) {
            const text = c.devices > 1 ? `Der Zugang „${c.title}“ wird gelöscht und fehlt dann beim Verbinden mit ${c.devices} Geräten.` : `Der Zugang „${c.title}“ wird gelöscht.`;
            if (await window.bastionConfirm(text, { ok: 'Löschen', danger: true })) { say(await post('Delete', { credential: c.id })); load(); }
        }
        const hide = async (c, on) => { say(await post('Hide', { credential: c.id, scope, place, hide: on })); load(); };
        /** Geerbtes ändert man dort, wo es steht. */
        const origin = c => { location.href = c.from === 'customer' ? `/customers/${c.placeId}?tab=credentials` : c.from === 'site' ? `/sites/${c.placeId}#credentials` : `/devices/${c.placeId}?tab=credentials`; };
        const change = c => c.inherited ? origin(c) : edit(at, () => load(), c);
        const tryIt = c => scope === 'device' ? test(c, place) : c.from === 'device' ? test(c, c.placeId) : devices(c, true);

        function draw() {
            const hits = rows.filter(c => finds(`${c.title} ${account(c)} ${c.host ?? ''} ${c.note} ${c.customer} ${c.source} ${Kinds[c.kind]}`, q.value));
            body.replaceChildren(...hits.map(c => {
                const name = raw('button', 'link-button', c.name || account(c)); name.type = 'button'; name.addEventListener('click', () => c.edit || c.inherited ? change(c) : devices(c));
                const where = all ? el('td', '', raw('span', '', c.customer), c.from !== 'customer' && el('small', 'muted block', `${Scopes[c.from]}: `, raw('span', '', c.source))) : el('td', '', raw('span', '', c.source), el('small', 'muted block', Scopes[c.from]));
                const target = c.host ? raw('td', 'mono', c.host + (c.port === Ports[c.kind] ? '' : ':' + c.port)) : el('td', '', scope === 'device' && at.ips?.length ? raw('span', 'mono', at.ips[0]) : el('span', '', 'Automatisch'), c.port !== Ports[c.kind] && el('small', 'muted block', `Port ${c.port}`));
                const n = el('button', 'link-button', count(c.devices)); n.type = 'button'; n.addEventListener('click', () => devices(c));
                const secretText = c.hasKey ? 'mit Schlüssel' : c.hasPassword ? 'mit Kennwort' : 'ohne Kennwort';
                const canTest = c.use && (c.hasPassword || c.hasKey) && !c.hiddenAt, away = scope === 'device' && !at.online;
                const tr = el('tr', c.hiddenAt ? 'cred-off' : '', c.delete && !c.inherited ? bulk.cell(c.id, c.title, c) : bulk.cell(),
                    el('td', '', name, c.confirm && el('small', 'muted block', 'mit Bestätigung'), c.note && raw('small', 'muted block', c.note)), el('td', '', el('span', 'badge', Kinds[c.kind])),
                    el('td', '', raw('span', 'mono', account(c)), el('small', c.hasPassword || c.hasKey ? 'muted block' : 'block cred-warn', secretText)), target, where,
                    el('td', '', c.hiddenAt ? el('span', 'badge warn', c.hiddenAt === 'site' && scope === 'device' ? 'Am Standort ausgeblendet' : 'Ausgeblendet') : n, c.from !== 'device' && !c.host && c.applies !== 'all' && el('small', 'muted block', Applies.find(a => a[0] === c.applies)[1]), c.users.length > 0 && el('small', 'muted block', c.users.length === 1 ? 'nur für 1 Benutzer' : `nur für ${c.users.length} Benutzer`)),
                    c.expires ? el('td', 'nowrap', day(c.expires), c.days <= c.remind && el('small', 'block cred-warn', later(c.days))) : el('td', '', el('span', 'muted', '–')),
                    c.used ? el('td', 'nowrap', moment(c.used), raw('small', 'muted block', [c.usedBy, scope !== 'device' && c.usedOn].filter(Boolean).join(' · '))) : el('td', '', el('span', 'muted', 'nie benutzt')),
                    el('td', 'live-actions', canTest && Object.assign(iconButton(P.test, away ? 'Das Gerät ist offline.' : 'Zugang testen', () => tryIt(c)), { disabled: away }), c.edit && !c.inherited && iconButton(P.key, 'Kennwort ersetzen', () => replace(c, () => load())),
                        c.edit && iconButton(P.pen, c.inherited ? 'Dort bearbeiten, wo er angelegt ist' : 'Bearbeiten', () => change(c)), c.inherited && add.hidden === false && !(c.hiddenAt === 'site' && scope === 'device') && iconButton(c.hiddenAt ? P.show : P.hide, c.hiddenAt ? 'Hier wieder einblenden' : 'Hier ausblenden', () => hide(c, !c.hiddenAt)),
                        c.delete && !c.inherited && iconButton(P.bin, 'Löschen', () => remove(c), 'danger')));
                return tr;
            }), ...(hits.length ? [] : [el('tr', '', Object.assign(el('td', 'empty-row', rows.length ? 'Nichts gefunden.' : 'Noch kein Zugang gespeichert.'), { colSpan: wide }))]));
            bulk.sync?.();
        }
        q.addEventListener('input', draw);
        add.addEventListener('click', () => edit(at, () => load()));
        load();
        window.bastionFresh.every(() => load(true), { seconds: 60 });
    }

    window.bastionCredentials = { edit, given, url, later, icon: () => icon(P.key) };
    document.addEventListener('DOMContentLoaded', () => document.querySelectorAll('[data-credentials]').forEach(list));
})();
