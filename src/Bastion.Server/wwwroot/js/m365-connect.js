// Microsoft 365 eines Kunden (ab 0.115.0): verbinden, umbenennen, neu lesen und trennen, dazu die Liste beim Kunden. Was darin steht, zeigt m365.js.
//   const m = bastionM365(kunde, 'connect read disconnect', danach)   connect(tenant?), edit(tenant), read(tenant), remove(tenant), menu(tenant, x, y)
//   bastionM365.status(tenant)   Stand als Abzeichen
//   bastionM365.tile(kachel, adresse)   ein Bereich als Kachel
(() => {
    'use strict';
    const { el, icon, button, iconButton, check, input, select, field, copy } = window.bastionDom, K = window.bastionScripts, { raw } = K, { item } = window.bastionMenu;
    const Cloud = 'M7 18a4.5 4.5 0 0 1-.5-9A6 6 0 0 1 18 9.5a4.3 4.3 0 0 1-.5 8.5z', Off = 'M9 7V4M15 7V4M6 7h12v4a6 6 0 0 1-12 0zM12 17v4', Again = 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', Checks = 'M4 12l5 5L20 6';
    const rights = JSON.parse(document.querySelector('[data-m365-rights]').textContent);
    const when = v => { const at = new Date(v), today = at.toDateString() === new Date().toDateString(); return at.toLocaleString(bastionLang.dates, today ? { hour: '2-digit', minute: '2-digit' } : { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }); };
    function size(n) {
        if (n === null || n === undefined) return '';
        const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB']; let i = 0;
        while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
        return n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: n < 10 && i > 2 ? 1 : 0 }) + ' ' + units[i];
    }
    const amount = (n, unit) => unit === 'bytes' ? size(n) : n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 }) + (unit ? ' ' + unit : '');

    function status(t) {
        const s = t.reading ? el('span', 'status maint', el('span', null, 'Liest gerade'), ': ', el('span', null, t.reading)) : t.error ? el('span', 'status bad', 'Verbindung gestört') : t.read ? el('span', 'status online', 'Verbunden') : el('span', 'status', 'Noch nicht gelesen');
        if (t.error) { s.tabIndex = 0; s.dataset.tip = t.error; }
        return s;
    }
    function tile(k, href) {
        const a = el('a', 'card m3-tile ' + k.tone, el('span', 'muted', k.title), el('strong', null, k.number === null || k.number === undefined ? '–' : amount(k.number, k.unit)), el('small', k.tone === 'bad' || k.tone === 'warn' ? 'm3-hot' : 'muted', k.text));
        a.href = href;
        if (k.problem) { const p = el('small', 'm3-problem', 'Letztes Lesen nicht möglich'); p.dataset.tip = k.problem; a.append(p); }
        return a;
    }

    function make(customer, can, done = () => { }) {
        const kit = window.bastionPatchKit('/customers/' + customer), may = what => can.split(' ').includes(what);
        const Mail = 'Weiterleitungen aus Exchange mitlesen', MailHint = 'Dafür bekommt die App in deren Exchange die Rolle „Globaler Leser“. Ohne sie fehlen nur die Weiterleitungen, die am Postfach eingestellt sind.';

        // ---- Verbinden mit Anmeldung ----
        function connect(t) {
            const f = K.dialog(t ? `„${t.name}“ neu verbinden` : 'Microsoft 365 verbinden', 'cm-connect'), exchange = check(Mail, t ? t.exchange : true, null, MailHint); f.d.dataset.noDraft = f.d.dataset.noDirty = '';
            f.content.append(el('p', null, 'Bastion legt im Microsoft 365 des Kunden die App „Bastion RMM (nur lesen)“ an. Dafür meldet sich einmal ein Globaler Administrator des Kunden bei Microsoft an.'),
                el('ul', 'nt-list', el('li', null, 'Die App darf nur lesen. Inhalte von E-Mails und Dateien liest Bastion nicht.'), el('li', null, 'Microsoft fragt nach der Zustimmung für „Microsoft Graph Command Line Tools“. Das ist die App von Microsoft, mit der Bastion einrichtet.'),
                    el('li', null, 'Bastion sieht das Kennwort nicht und speichert die Anmeldung nicht. Angemeldet bleibt nur die neue App, mit einem eigenen Zertifikat.'), t && el('li', null, 'Alles Gelesene und die Checks bleiben. Die App bekommt ein neues Zertifikat.')), exchange);
            f.left(button('Von Hand verbinden', 'secondary', () => { f.d.close(); byHand(t); }));
            f.ok.textContent = 'Weiter'; f.ok.onclick = () => f.busy(async () => {
                const r = await kit.post('M365Connect', { tenant: t?.id, exchange: exchange.input.checked }); if (!r.ok) { f.say(r.message); return; } if (!f.d.isConnected) return;
                const open = el('a', 'button', 'Microsoft öffnen'), code = raw('strong', 'cm-code', r.code), state = el('p', 'muted', 'Bastion wartet auf die Anmeldung …'); open.href = r.address; open.target = '_blank'; open.rel = 'noopener noreferrer'; state.setAttribute('role', 'status');
                f.content.replaceChildren(el('ol', 'cm-steps', el('li', null, el('span', null, 'Kopiere diesen Code:'), el('div', 'cm-codeline', code, K.withIcon(K.Icons.copy, 'Kopieren', 'secondary small', () => copy(r.code)))), el('li', null, el('span', null, 'Öffne Microsoft, gib den Code ein und melde dich als Globaler Administrator des Kunden an.'), el('div', null, open)), el('li', null, 'Stimme den Rechten zu. Danach geht es hier von selbst weiter.')), state,
                    el('p', 'muted fine', 'Bist du in diesem Browser schon mit einem anderen Konto bei Microsoft angemeldet, öffne die Seite in einem privaten Fenster.'),
                    el('p', 'muted fine', 'Meldet Microsoft „Sie können von hier aus nicht darauf zugreifen“ oder eine gesperrte Anmeldung, verbietet der bedingte Zugriff des Kunden die Anmeldung mit Code. Dann nimm den Weg von Hand.'));
                f.ok.hidden = true; let over = false;
                // Der Weg von Hand bleibt offen, solange Bastion wartet.
                for (const b of f.actions.querySelectorAll('button')) b.disabled = false;
                f.d.addEventListener('close', () => { if (!over) kit.post('M365ConnectStop', {}); }, { once: true });
                while (f.d.isConnected) {
                    await new Promise(go => setTimeout(go, 3000)); if (!f.d.isConnected) return;
                    const a = await kit.post('M365Connected', {});
                    if (a.ok && a.waiting) continue;
                    over = true;
                    if (!a.ok) { state.className = 'av-error'; state.textContent = a.message; return; }
                    finish(f, a, !t); return;
                }
            });
        }
        function finish(f, a, fresh) {
            if (!f.d.isConnected) { window.bastionToast(a.message, 'ok'); done(); return; }
            f.content.replaceChildren(el('p', 'notice info-box', a.message), a.note ? el('p', 'notice warn-box', a.note) : '', a.account ? el('p', 'muted', el('span', null, 'Angemeldet war'), ' ', raw('strong', null, a.account)) : '', el('p', 'muted', 'Das erste Lesen dauert je nach Größe ein paar Minuten.'));
            f.ok.hidden = false; f.ok.textContent = fresh ? 'Öffnen' : 'Fertig'; f.cancel.hidden = !fresh; f.cancel.textContent = 'Schließen'; for (const b of f.actions.querySelectorAll('.secondary')) if (b !== f.cancel) b.remove();
            f.ok.disabled = false; f.ok.onclick = () => { if (fresh) location.href = '/m365/' + a.id; else f.d.close(); };
            done();
        }

        // ---- Von Hand ----
        function byHand(t) {
            const f = K.dialog(t ? `„${t.name}“ von Hand verbinden` : 'Microsoft 365 von Hand verbinden', 'cm-connect'); f.d.dataset.noDraft = '';
            const Id = '00000000-0000-0000-0000-000000000000', directory = input(t ? t.directory : '', { max: 100, mono: true, placeholder: Id }), app = input('', { max: 100, mono: true, placeholder: Id }), secret = input('', { type: 'password', max: 500 }), until = input('', { type: 'date' }), exchange = check(Mail, t ? t.exchange : true, null, MailHint);
            secret.autocomplete = 'new-password'; if (t) directory.readOnly = true;
            const list = names => raw('code', 'm3-rights', names.join('\n')), graph = rights.filter(r => !r.exchange).map(r => r.name), office = rights.filter(r => r.exchange).map(r => r.name);
            const help = el('details', 'm3-help', el('summary', null, 'So legst du die App an'), el('ol', 'cm-steps',
                el('li', null, 'Öffne im Entra Admin Center des Kunden „App-Registrierungen“ und lege eine neue an.'),
                el('li', null, el('span', null, 'Füge unter „API-Berechtigungen“ bei Microsoft Graph diese Anwendungsberechtigungen hinzu:'), list(graph), K.withIcon(K.Icons.copy, 'Kopieren', 'secondary small', () => copy(graph.join('\n')))),
                el('li', null, el('span', null, 'Für Weiterleitungen zusätzlich bei „Office 365 Exchange Online“ dieses Recht und der App die Rolle „Globaler Leser“:'), list(office)),
                el('li', null, 'Klicke auf „Administratorzustimmung erteilen“.'), el('li', null, 'Erstelle unter „Zertifikate & Geheimnisse“ ein Geheimnis und kopiere seinen Wert.')));
            f.content.append(help, field('Verzeichnis-ID (Mandant)', directory, 'Steht in der Übersicht der App.'), field('Anwendungs-ID (Client)', app), field('Geheimnis (Wert)', secret, 'Bastion speichert es verschlüsselt und zeigt es nicht mehr an.'), field('Geheimnis gültig bis', until, 'Damit dich der Check „Verbindung zu Microsoft 365“ rechtzeitig erinnert.'), exchange);
            f.ok.textContent = 'Verbinden'; f.ok.onclick = () => f.busy(async () => {
                if (!directory.value.trim() || !app.value.trim() || !secret.value) { f.say('Bitte Verzeichnis-ID, Anwendungs-ID und Geheimnis angeben.'); return; }
                const r = await kit.post('M365ByHand', { tenant: t?.id, directory: directory.value.trim(), app: app.value.trim(), secret: secret.value, until: until.value || null, exchange: exchange.input.checked });
                if (!r.ok) { f.say(r.message); return; }
                secret.value = ''; f.d.dataset.noDirty = ''; finish(f, r, !t);
            });
        }

        // ---- Ändern ----
        function edit(t) {
            const f = K.dialog('Microsoft 365 bearbeiten', 'cm-connect'), name = input(t.name, { max: 100 }), hours = select([1, 3, 6, 12, 24].map(h => [h, h === 1 ? 'Jede Stunde' : `Alle ${h} Stunden`]), t.intervalHours);
            f.content.append(field('Name', name, 'So heißt es in Bastion, zum Beispiel „Hauptfirma“ oder „Tochterfirma“.'), field('Neu lesen', hours, 'Nach jedem Lesen prüft Bastion auch die Checks.'));
            f.ok.textContent = 'Speichern'; f.ok.onclick = () => f.busy(async () => { const r = await kit.post('M365Edit', { tenant: t.id, name: name.value, hours: hours.value }); if (!r.ok) { f.say(r.message); return; } f.d.close(); window.bastionToast(r.message, 'ok'); done(); });
        }
        async function read(t) { if (await kit.act('M365Read', { tenant: t.id })) done(); }
        async function remove(t) {
            if (!await window.bastionConfirm(['Bastion löscht alles, was es daraus gelesen hat, samt den Checks und Alarmen dazu. Beim Kunden ändert sich nichts.', 'Die App „Bastion RMM (nur lesen)“ bleibt in seinem Entra stehen, weil Bastion dort nur lesen darf. Lösche sie dort unter „App-Registrierungen“ von Hand.'].map(bastionSay).join('\n\n'), { title: `„${t.name}“ trennen?`, ok: 'Trennen', danger: true })) return;
            if (await kit.act('M365Disconnect', { tenant: t.id })) done('gone');
        }
        const Demo = 'In der Demo geht das nicht';
        const groups = (t, open) => [(open ? item('open', K.Icons.open, 'Öffnen') : '') + (may('read') ? item('read', Again, 'Jetzt lesen', window.bastionMenu.off(t.reading ? 'Bastion liest gerade' : t.demo ? Demo : '')) : '') + item('checks', Checks, 'Checks ansehen'),
            may('connect') ? item('edit', K.Icons.pen, 'Bearbeiten …') + item('again', Off, 'Neu verbinden …', window.bastionMenu.off(t.demo ? Demo : '')) : '', item('copy', K.Icons.copy, 'Verzeichnis-ID kopieren'), may('disconnect') ? item('remove', K.Icons.bin, 'Trennen …', '', 'danger') : ''].filter(Boolean);
        const menu = (t, x, y, open) => window.bastionMenu(x, y, t.name, groups(t, open), what => ({ open: () => { location.href = '/m365/' + t.id; }, checks: () => { location.href = `/m365/${t.id}?tab=checks`; }, read: () => read(t), edit: () => edit(t), again: () => t.byHand ? byHand(t) : connect(t), copy: () => copy(t.directory), remove: () => remove(t) })[what]());
        return { kit, may, connect, byHand, edit, read, remove, menu };
    }
    window.bastionM365 = Object.assign(make, { status, tile, size, amount, when });

    // ---- Liste beim Kunden ----
    const root = document.querySelector('[data-m365-list]');
    if (!root) return;
    const box = root.querySelector('[data-m365-rows]'), m = make(root.dataset.customer, root.dataset.can, () => load());
    const add = (text, cls = '') => { const b = K.withIcon(K.Icons.plus, text, cls, () => m.connect()); return b; };
    let rows = null, turn = 0;
    function card({ tenant: t, tiles }) {
        const name = raw('a', 'plain', t.name), more = iconButton(K.Icons.dots, 'Weitere Aktionen', b => { const at = b.getBoundingClientRect(); m.menu(t, at.left, at.bottom + 4, true); });
        name.href = '/m365/' + t.id;
        const sub = el('p', 'muted', raw('span', null, t.domain || t.organization), t.read && ' · ', t.read && el('span', null, 'Stand', ' ', when(t.read)));
        const c = el('section', 'card m3-card', el('header', null, el('span', 'device-icon m3-icon', icon(Cloud)), el('div', null, el('h2', null, name, ' ', status(t)), sub), el('span', 'remote-spacer'), more), t.error && el('p', 'notice error-box', t.error), el('div', 'm3-tiles', ...tiles.map(k => tile(k, `/m365/${t.id}?tab=${k.key}`))));
        c.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('a')) return; e.preventDefault(); m.menu(t, e.clientX, e.clientY, true); });
        return c;
    }
    function draw() {
        if (!rows.length) {
            box.replaceChildren(el('section', 'card ad-empty', el('span', null, icon(Cloud)), el('h2', null, 'Noch kein Microsoft 365 verbunden'), el('p', 'muted', 'Bastion zeigt dann Benutzer, Sicherheit, Lizenzen, Postfächer, Speicher, Geräte, Apps, Störungen und Domains dieses Kunden und meldet sich mit Checks, wenn etwas auffällt. Es liest nur und ändert nichts.'), m.may('connect') && add('Microsoft 365 verbinden')));
            return;
        }
        box.replaceChildren(el('div', 'm3-bar', el('p', 'muted', 'Ein Kunde kann mehrere Microsoft 365 haben. Jedes hat eigene Angaben und eigene Checks.'), m.may('connect') && add('Weiteres verbinden', 'secondary small')), ...rows.map(card));
    }
    async function load() {
        const mine = ++turn, r = await m.kit.get('M365'); if (!r || mine !== turn) return;
        rows = r.rows; draw();
    }
    async function quiet() { const mine = ++turn, r = await window.bastionDom.call(`/customers/${root.dataset.customer}?handler=M365`); if (mine !== turn || window.bastionFresh.same('m365', r)) return; rows = r.rows; draw(); }
    load(); window.bastionFresh.every(quiet, { seconds: () => rows?.some(r => r.tenant.reading) ? 6 : 30 });
})();
