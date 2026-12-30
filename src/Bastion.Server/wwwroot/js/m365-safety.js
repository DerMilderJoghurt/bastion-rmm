// Sicherheit und Alltag in Microsoft 365 (ab 0.116.0): Konto gehackt, Regeln im Posteingang, Notfall-Admin, Sollzustand, Nachverfolgung und Backup. Gehört zu m365.js, die Bausteine kommen aus m365-manage.js.
(() => {
    'use strict';
    const { el, icon, button, check, input, select, field, copy } = window.bastionDom;
    const Does = { purge: 'Löscht endgültig', delete: 'Löscht', hide: 'Verschiebt', read: 'Markiert als gelesen', out: 'Leitet nach außen' };
    const Why = { everything: 'Gilt für alle E-Mails', words: 'Sucht nach Rechnung, Zahlung oder Kennwort', name: 'Hat keinen richtigen Namen', folder: 'Legt sie dorthin, wo niemand nachsieht', away: 'Leitet weiter und versteckt die E-Mail' };
    const Weights = { 2: ['Verdächtig', 'bad'], 1: ['Auffällig', 'warn'], 0: ['Nach außen', 'outline'] };
    const Traces = {
        failed: ['Nicht zugestellt', 'bad'], quarantined: ['In Quarantäne', 'warn'], filteredAsSpam: ['Im Spam', 'warn'], pending: ['Wartet', 'warn'], gettingStatus: ['Wird ermittelt', 'outline'],
        expanded: ['An Verteiler aufgeteilt', 'outline'], delivered: ['Zugestellt', 'ok'],
    };
    const Backups = { microsoft: ['Microsoft 365 Backup', 'ok'], noted: ['Eingetragen', 'ok'], app: ['Programm verbunden', 'outline'], none: ['Kein Backup', 'warn'] };

    window.bastionM365Safety = ({ kit, can, demo, dialog, send, sure, secret, block, pass, Demo }) => {
        const { raw, badge, swatch, notice, I, blank } = kit, tag = (text, tone) => badge({ text, tone }), { when, size } = window.bastionM365;
        const place = s => [s.city, s.country].filter(Boolean).join(', ');

        // ---- Regeln ----
        const words = r => r.does.map(d => bastionSay(Does[d])).join(', ') + (r.folder ? ` (${r.folder})` : ''), why = r => r.why.map(w => bastionSay(Why[w])).join(', ');
        const nameOf = r => r.title?.trim() || bastionSay('Ohne Namen');
        async function ruleOff(rows) { if (await sure(rows.length === 1 ? `Regel „${nameOf(rows[0])}“ ausschalten?` : `${rows.length} Regeln ausschalten?`, 'Neue E-Mails kommen dann wieder normal an. Schon verschobene oder gelöschte holt das nicht zurück.', 'Ausschalten', rows.map(r => ({ name: `${r.name}: ${nameOf(r)}` })))) send('MailRule', { rules: rows.map(r => `${r.user}:${r.id}`).join(','), delete: false }); }
        async function ruleDelete(rows) { if (await sure(rows.length === 1 ? `Regel „${nameOf(rows[0])}“ löschen?` : `${rows.length} Regeln löschen?`, 'Willst du sie später noch untersuchen, schalte sie nur aus.', 'Löschen', rows.map(r => ({ name: `${r.name}: ${nameOf(r)}` })))) send('MailRule', { rules: rows.map(r => `${r.user}:${r.id}`).join(','), delete: true }); }

        // ---- Konto gehackt ----
        async function hacked(u) {
            const f = dialog(`Konto gehackt: „${u.name}“`, 'm3-hacked'); f.content.append(el('p', 'muted', 'Bastion sieht nach, was am Konto verändert wurde …')); f.ok.textContent = 'Konto sichern'; f.ok.classList.add('danger'); f.ok.disabled = true;
            const [r, links] = await Promise.all([kit.ask('Hacked', { user: u.id }), u.synced ? kit.ask('Links', { user: u.id }) : null]); if (!f.d.isConnected) return;
            if (!r.ok) { f.content.replaceChildren(el('p', 'av-error', r.message)); return; }
            const a = r.account, ad = links?.ad, inAd = ad?.server.online ? ad.can : {}, all = [];
            const stop = swatch('Anmeldung sperren', a.synced ? null : 'Bis du sicher bist, dass alles sauber ist.', true), there = a.synced && swatch('Auch im Active Directory sperren', inAd.toggle ? null : 'Das geht hier nicht. Sperre es dort von Hand, sonst gibt der nächste Abgleich es wieder frei.', inAd.toggle); if (there && !inAd.toggle) there.input.disabled = true;
            const out = swatch('Überall abmelden', 'Wer gerade angemeldet ist, fliegt hinaus.', true), p = secret(), must = swatch('Bei der nächsten Anmeldung ändern', null, true), mayPw = can.passwords && (!a.synced || inAd.password);
            const pwBox = el('div', 'm3-inner', p.box, el('div', 'ad-sws', must)), fresh = swatch('Neues Kennwort', a.synced ? inAd.password ? 'Bastion ändert es im Active Directory.' : 'Das geht hier nicht. Ändere es im Active Directory von Hand.' : null, mayPw, on => { pwBox.hidden = !on; }); pwBox.hidden = !mayPw; if (!mayPw) fresh.input.disabled = true;
            const mfa = swatch('Mehrfaktor zurücksetzen', 'Angreifer tragen oft ihr eigenes Telefon ein. Danach richtet der Benutzer alles neu ein.', can.passwords); if (!can.passwords) mfa.input.disabled = true;
            const marks = (a.rules ?? []).map(x => { const l = check('', x.enabled && x.weight > 0, null); l.classList.add('m3-line', 'm3-rule'); l.lastElementChild.replaceChildren(el('span', null, raw('strong', null, nameOf(x)), ' ', tag(...Weights[x.weight]), !x.enabled && ' ', !x.enabled && tag('Aus', 'outline'), raw('small', 'muted block', [words(x), x.to.join(', ')].filter(Boolean).join(': ')), x.why.length > 0 && raw('small', 'muted block', why(x)))); if (!x.enabled || !can.mailboxes) { l.input.checked = false; l.input.disabled = true; } l.rule = x; return l; });
            const end = a.forward && can.mailboxes && swatch('Weiterleitung beenden', null, a.forward.external);
            const rulesText = a.rules === null || a.rules === undefined ? 'Die Regeln ließen sich nicht lesen.' : marks.length ? null : a.harmless ? `${a.harmless} Regeln gibt es, keine davon ist verdächtig.` : 'Es gibt keine Regeln.';
            all.push(a.admin && notice('error', 'Dieses Konto hat eine Admin-Rolle', 'Solche Konten ändert Bastion nicht. Sperre es sofort im Entra Admin Center mit einem anderen Administrator.'));
            all.push(el('p', 'muted', 'Bastion macht alles Markierte in einem Durchgang und zeigt danach, was geklappt hat. Prüfe unten, was der Angreifer hinterlassen hat.'), el('div', 'ad-sws', stop, there, fresh), pwBox, el('div', 'ad-sws', mfa, out));
            all.push(block('Regeln im Posteingang', rulesText && el('p', 'muted', rulesText), ...marks.length ? [el('p', 'muted fine', 'Markierte Regeln schaltet Bastion aus.'), el('div', 'm3-choose', ...marks)] : []));
            all.push(block('Weiterleitung', a.forward ? el('p', null, 'Neue E-Mails gehen an ', raw('strong', null, a.forward.to), ' ', a.forward.external ? tag('Nach außen', 'warn') : tag('Intern', 'outline')) : el('p', 'muted', 'Am Postfach ist keine eingestellt.'), end && el('div', 'ad-sws', end)));
            all.push(block('Anmeldungen der letzten 7 Tage', !a.signIns ? el('p', 'muted', 'Die zeigt Microsoft hier nicht. Dafür braucht es Entra ID P1.') : a.signIns.length ? list(a.signIns.slice(0, 15).map(s => [raw('strong', null, [place(s), s.ip].filter(Boolean).join(' · ')), el('small', 'muted', when(s.at), ' · ', raw('span', null, s.app ?? '')), s.ok ? tag('Angemeldet', 'ok') : tag('Abgewiesen', 'outline')])) : el('p', 'muted', 'Es gab keine.')));
            all.push(block('Mehrfaktor', !a.methods ? el('p', 'muted', 'Das ließ sich nicht lesen.') : a.methods.some(x => x.type !== 'password') ? list(a.methods.filter(x => x.type !== 'password').map(x => [el('strong', null, Ways[x.type] ?? raw('span', null, x.type)), el('small', 'muted', raw('span', null, x.note ?? ''), x.at && el('span', null, ` seit ${when(x.at)}`)), x.kept && tag('Bleibt', 'outline')])) : el('p', 'muted', 'Es ist nichts eingerichtet.')));
            all.push(block('Apps mit Zugriff auf dieses Konto', !a.apps ? el('p', 'muted', 'Das ließ sich nicht lesen.') : a.apps.length ? list(a.apps.map(x => [raw('strong', null, x.name), raw('small', 'muted', x.rights.join(', '))])) : el('p', 'muted', 'Der Benutzer hat keiner App selbst zugestimmt.'), a.apps?.length > 0 && el('p', 'muted fine', 'Kennst du eine davon nicht, entziehe ihr den Zugriff im Entra Admin Center unter „Unternehmensanwendungen“. Bastion kann das nicht.')));
            f.content.replaceChildren(...all.filter(Boolean)); f.ok.disabled = a.admin; if (a.admin) for (const i of f.content.querySelectorAll('input, button')) i.disabled = true;
            f.ok.onclick = () => f.busy(async () => {
                const pw = mayPw && fresh.input.checked ? p.input.value : ''; if (pw && p.wrong) { f.say(p.wrong); return; }
                await send('UserHacked', { user: u.id, block: stop.input.checked, signOut: out.input.checked, password: pw, must: must.input.checked, mfa: mfa.input.checked, rules: marks.filter(l => l.input.checked).map(l => l.rule.id).join(','), forward: !!end && end.input.checked, directory: !!there && there.input.checked }, f, pw ? pass(u.upn, pw) : null);
            });
        }
        const list = rows => el('div', 'm3-rows', ...rows.map(kids => el('div', 'm3-row m3-seen', ...kids)));
        const Ways = { phone: 'Telefon', microsoftAuthenticator: 'Authenticator', softwareOath: 'Code aus einer App', email: 'E-Mail', fido2: 'Sicherheitsschlüssel', windowsHelloForBusiness: 'Windows Hello', temporaryAccessPass: 'Befristeter Zugangscode', platformCredential: 'Mac Secure Enclave' };

        // ---- Aufräumen ----
        async function remove(rows) {
            if (await sure(rows.length === 1 ? `„${rows[0].name}“ löschen?` : `${rows.length} Konten löschen?`, 'Gelöschte Konten stellt Microsoft 30 Tage lang wieder her, im Entra Admin Center unter „Gelöschte Benutzer“. Bastion löscht nur Gäste und gesperrte Konten ohne Postfach.', 'Löschen', rows)) send('UserDelete', { users: rows.map(r => r.id).join(',') });
        }

        // ---- Notfall-Admin ----
        async function emergency(r, on) {
            if (on && !await sure(`„${r.name}“ als Notfall-Admin markieren?`, 'Dieses Konto benutzt normalerweise niemand. Meldet sich jemand damit an, schlägt Bastion Alarm. Lege sein Kennwort sicher ab. Die Anmeldungen zeigt Microsoft nur mit Entra ID P1.', 'Markieren')) return false;
            if (!on && !await sure(`„${r.name}“ ist kein Notfall-Admin mehr?`, 'Bastion schlägt dann bei einer Anmeldung keinen Alarm mehr. Am Konto ändert sich nichts.', 'Aufheben')) return false;
            return kit.run('Emergency', { user: r.id, on });
        }

        // ---- Sollzustand ----
        const Marks = { bad: ['Weicht ab', 'warn'], ok: ['In Ordnung', 'ok'], unknown: ['Nicht bekannt', 'outline'], off: ['Zählt hier nicht', 'outline'] };
        function target(r, reload) {
            const order = ['bad', 'unknown', 'ok', 'off'], rows = r.items.toSorted((a, b) => order.indexOf(a.state) - order.indexOf(b.state)), open = rows.filter(x => x.state === 'bad').length;
            const line = x => el('li', x.state, el('span', 'm3-sign', icon({ bad: I.warn, ok: I.check, unknown: I.info, off: I.off }[x.state])), el('div', null, el('strong', null, x.title, ' ', tag(...Marks[x.state])), el('span', null, x.found), x.who.length > 0 && raw('small', 'muted', x.who.join(', ')), x.state !== 'ok' && x.state !== 'off' && el('small', 'muted', x.hint), x.state === 'bad' && el('small', 'muted', el('span', null, 'Dort stellst du es ein:'), ' ', el('span', null, x.where))));
            return el('section', 'card ad-card', el('header', null, el('div', null, el('h2', null, 'Sollzustand ', el('span', 'muted', open === 1 ? '1 Abweichung' : `${open} Abweichungen`)), el('p', 'muted', 'So sollte ein Microsoft 365 eingestellt sein. Bastion prüft das nach jedem Lesen, ändern musst du es bei Microsoft.')), el('span', 'remote-spacer'), can.protect && !demo() && button('Anpassen …', 'secondary small', () => adjust(r, reload))), el('ul', 'm3-steps m3-target', ...rows.map(line)));
        }
        function adjust(r, reload) {
            const f = dialog('Sollzustand anpassen'), min = input(r.min, { type: 'number' }), max = input(r.max, { type: 'number' }), all = r.items.map(x => { const s = swatch(x.title, x.hint, x.state !== 'off'); s.key = x.key; return s; });
            for (const i of [min, max]) { i.min = 1; i.max = 50; }
            f.content.append(el('p', 'muted', 'Was du ausschaltest, zählt bei diesem Microsoft 365 nicht als Abweichung.'), el('div', 'ad-sws', ...all), block('Globale Administratoren', el('div', 'm3-two', field('Mindestens', min), field('Höchstens', max))));
            f.ok.textContent = 'Speichern'; f.ok.onclick = () => f.busy(async () => {
                const a = await kit.post('TargetSave', { off: all.filter(s => !s.input.checked).map(s => s.key).join(','), min: min.value, max: max.value }); if (!a.ok) { f.say(a.message); return; }
                f.d.dataset.noDirty = ''; f.d.close(); window.bastionToast(a.message, 'ok'); reload();
            });
        }

        // ---- Backup ----
        function backup(b, reload) {
            const f = dialog('Backup der Postfächer'), note = input(b?.note ?? '', { max: 200, placeholder: 'Zum Beispiel „Veeam auf dem NAS“' });
            f.content.append(el('p', null, 'Sicher weiß Bastion es nur bei „Microsoft 365 Backup“, dort je Postfach. Von anderen Programmen sieht es nur, dass sie verbunden sind.'), b?.apps?.length ? el('p', null, 'Verbunden: ', raw('strong', null, b.apps.join(', '))) : el('p', 'muted', 'Ein bekanntes Backup-Programm ist hier nicht verbunden.'), field('Gesichert mit', note, 'Trag es ein, wenn die Postfächer woanders gesichert werden. Dann warnt Bastion nicht mehr.'));
            f.ok.textContent = 'Speichern'; f.ok.onclick = () => f.busy(async () => { const a = await kit.post('BackupNote', { note: note.value }); if (!a.ok) { f.say(a.message); return; } f.d.dataset.noDirty = ''; f.d.close(); window.bastionToast(a.message, 'ok'); reload(); });
        }

        // ---- Nachverfolgung ----
        let trace_ = null;
        function trace() {
            if (trace_) return trace_;
            const sender = input('', { type: 'email', max: 254, placeholder: 'absender@firma.de' }), recipient = input('', { type: 'email', max: 254, placeholder: 'empfaenger@firma.de' }), span = select([[1, 'Letzte 24 Stunden'], [2, 'Letzte 2 Tage'], [7, 'Letzte 7 Tage'], [10, 'Letzte 10 Tage'], ['own', 'Anderer Zeitraum']], 2), iso = d => new Date(d - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 10), from = input(iso(new Date(Date.now() - 20 * 864e5)), { type: 'date' }), until = input(iso(new Date(Date.now() - 10 * 864e5)), { type: 'date' });
            const own = el('div', 'm3-two', field('Von', from), field('Bis', until, 'Höchstens 10 Tage auf einmal, 90 Tage zurück.')), said = el('div'), go = button('Suchen', '', () => find()), box = el('div'); own.hidden = true; span.addEventListener('change', () => { own.hidden = span.value !== 'own'; });
            const time = v => v ? +new Date(v) : null, grid = kit.grid('m365-trace', {
                cols: [{ t: 'Zeit', k: 'at', v: m => time(m.at), kind: 'date', c: m => m.at ? when(m.at) : null }, { t: 'Von', k: 'from', v: m => m.sender, c: m => raw('span', null, m.sender) }, { t: 'An', k: 'to', v: m => m.recipient, c: m => raw('span', null, m.recipient) }, { t: 'Ergebnis', k: 'state', v: m => Object.keys(Traces).indexOf(m.state), kind: 'rank', c: m => Traces[m.state] ? tag(...Traces[m.state]) : raw('span', null, m.state) }, { t: 'Größe', k: 'size', v: m => m.size, kind: 'num', cls: 'num', c: m => size(m.size) }, { t: 'Von IP-Adresse', k: 'ip', v: m => m.fromIp, c: m => m.fromIp ? raw('span', null, m.fromIp) : null, hide: true }],
                id: m => `${m.id}|${m.recipient}`, title: m => m.sender, open: steps, one: 'E-Mail', many: 'E-Mails', none: 'In diesem Zeitraum gibt es keine passende E-Mail. Stimmt die Adresse, kam sie nie bei Microsoft an.',
                menu: (rows, x, y) => window.bastionMenu(x, y, rows[0].sender, [kit.item('open', I.eye, 'Weg ansehen'), kit.item('from', I.copy, 'Absender kopieren') + kit.item('to', I.copy, 'Empfänger kopieren')], what => what === 'open' ? steps(rows[0]) : copy(what === 'from' ? rows[0].sender : rows[0].recipient)),
            });
            async function find() {
                const mine = span.value === 'own', v = { sender: sender.value.trim(), recipient: recipient.value.trim(), from: mine ? new Date(from.value + 'T00:00').toISOString() : new Date(Date.now() - span.value * 864e5).toISOString(), until: mine ? new Date(+new Date(until.value + 'T00:00') + 864e5).toISOString() : null };
                go.disabled = true; said.replaceChildren(el('p', 'muted', 'Microsoft sucht …'));
                const r = await kit.ask('Trace', v.until ? v : { sender: v.sender, recipient: v.recipient, from: v.from }); go.disabled = false;
                if (!r.ok) { said.replaceChildren(el('p', 'notice error-box', r.message)); box.replaceChildren(); return; }
                said.replaceChildren(...r.more ? [el('p', 'notice info-box', 'Es gibt noch mehr. Wähle einen kürzeren Zeitraum oder beide Adressen.')] : []); box.replaceChildren(grid.box); grid.set(r.rows, { fresh: true });
            }
            for (const i of [sender, recipient]) i.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); find(); } });
            if (demo()) { go.disabled = true; go.dataset.tip = Demo; }
            const search = el('div', 'm3-trace', el('div', 'm3-two', field('Absender', sender), field('Empfänger', recipient), field('Zeitraum', span)), own, el('p', null, go), said); search.dataset.noDraft = search.dataset.noDirty = '';
            return trace_ = el('section', 'card ad-card', el('header', null, el('div', null, el('h2', null, 'E-Mail nicht angekommen?'), el('p', 'muted', 'Gib Absender, Empfänger oder beide an. Bastion zeigt, was Microsoft mit der E-Mail gemacht hat und warum. Betreff und Inhalt zeigt es nicht. Ganz neue E-Mails erscheinen erst nach einigen Minuten.'))), search, box);
        }
        async function steps(m) {
            const f = dialog('Weg der E-Mail'); f.d.dataset.noDirty = ''; f.cancel.remove(); f.ok.textContent = 'Schließen'; f.ok.onclick = () => f.d.close(); const top = el('p', null, raw('strong', null, m.sender), ' → ', raw('strong', null, m.recipient), ' ', Traces[m.state] ? tag(...Traces[m.state]) : raw('span', null, m.state)); f.content.append(top, el('p', 'muted', 'Lade …'));
            const r = await kit.ask('TraceSteps', { message: m.id, recipient: m.recipient }); if (!f.d.isConnected) return;
            f.content.replaceChildren(top, ...!r.ok ? [el('p', 'av-error', r.message)] : [r.reason && notice('warn', 'Grund:', el('span', null, r.reason), raw('span', 'muted', ` (${r.code})`)), r.steps.length ? el('ul', 'm3-steps', ...r.steps.map(s => el('li', null, el('span', 'm3-sign', icon(I.go)), el('div', null, el('span', null, raw('strong', null, s.what), s.at && el('span', 'muted', ` ${when(s.at)}`)), s.action && raw('span', null, s.action), s.text && raw('small', 'muted', s.text))))) : el('p', 'muted', 'Microsoft nennt dazu keine Einzelheiten.')].filter(Boolean));
        }
        return { ruleOff, ruleDelete, words, why, nameOf, Weights, Backups, hacked, remove, emergency, target, backup, trace, blank };
    };
})();
