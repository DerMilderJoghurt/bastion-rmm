// Felder für einen Speicherort (ab 0.108.0), gemeinsam für den Paketspeicher, die Sicherungen von Bastion und das Einspielen.
//   const form = bastionStoreForm(gespeicherter Ort oder null, angaben)
//   form.box        Element mit den Feldern, form.draw(art) zeichnet sie neu, form.result = Ergebnis eines Tests darunter
//   form.values()   alle Eingaben samt Fingerabdruck, so wie sie der Server erwartet
//   form.show(test, noch einmal)   zeigt das Ergebnis. Einem unbekannten Zertifikat kann der Admin hier ausdrücklich vertrauen
// Angaben: what = 'packages' oder 'backups', touched() nach dem Erlauben eines Zertifikats.
// Zugangsdaten kommen nie vom Server zurück und landen nicht im Zwischenspeicher des Browsers, deshalb tragen die Fenster data-no-draft.
(() => {
    'use strict';
    const { el, button, iconButton, field, input, select, check, copy } = window.bastionDom;
    const CopyIcon = 'M9 9h11v11H9zM5 15H4V4h11v1', Hidden = 'Hinterlegt, leer lassen zum Behalten';
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const bytes = n => { let i = 0; while (n >= 1024 && i < 4) { n /= 1024; i++; } return `${n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: n < 10 && i > 1 ? 1 : 0 })} ${['B', 'KB', 'MB', 'GB', 'TB'][i]}`; };
    const password = hint => { const p = window.bastionField.input({ type: 'password' }, '', { placeholder: hint || ' ' }); p.el.querySelector('input').dataset.secret = ''; return p; };
    const code = text => el('div', 'pst-code', raw('pre', 'mono pst-yml', text), iconButton(CopyIcon, 'Kopieren', () => copy(text)));
    const row = (cls, ...fields) => el('div', 'form-row ' + cls, ...fields);
    const strong = (text, rest) => [el('strong', null, text), ' ', el('span', null, rest)];
    // Beispiele in den Feldern, je nachdem, was dort liegen soll.
    const Places = {
        packages: { host: 'pakete', nfs: '/speicher/nfs', bucket: 'bastion-pakete', share: '\\\\nas.beispiel.example\\pakete', sftp: '/srv/pakete', ftps: '/pakete', dav: '/Pakete' },
        backups: { host: 'sicherungen', nfs: '/speicher/sicherungen', bucket: 'bastion-backup', share: '\\\\nas.beispiel.example\\sicherungen', sftp: '/srv/sicherungen', ftps: '/sicherungen', dav: '/Sicherungen' },
    };

    window.bastionStoreForm = (s, o = {}) => {
        const v = s ?? {}, place = Places[o.what ?? 'packages'], backups = o.what === 'backups', parts = {}, read = {}, box = el('div', 'pm-stack'), result = el('div', 'notice');
        let print = v.fingerprint ?? null, kind = s?.kind ?? null;
        result.hidden = true;
        const text = (value, placeholder = '', max = 500) => { const i = input(value ?? '', { placeholder }); i.maxLength = max; return i; };
        const add = (key, node, get = () => node.value.trim()) => { read[key] = get; return node; };
        const folder = (label, placeholder, value = v.folder) => field(label, add('folder', text(value, placeholder)));

        function local() {
            const own = code(`services:\n  server:\n    volumes:\n      - ./${place.host}:/${place.host}`), other = el('p', null, el('span', null, 'Einen anderen Ordner auf dem Host trägst du links vom Doppelpunkt ein, zum Beispiel'), ' ', raw('span', 'mono', `/mnt/daten/${place.host}`), '.');
            if (backups) return [
                el('p', null, 'Die Sicherungen liegen in einem Ordner auf dem Host. Trag das in deine compose-Datei ein und starte den Container neu:'), own, other,
                el('p', null, el('span', null, 'Der Ordner muss dem Benutzer des Containers gehören:'), ' ', raw('span', 'mono', `chown -R ${s?.owner ?? 1654} ./${place.host}`)),
                el('div', 'notice warn-box', 'Liegt der Ordner auf demselben Server, ist er bei einem Ausfall mit weg. Nimm am besten eine eigene Festplatte oder einen anderen Speicherort.')];
            return [
                el('p', null, 'Die Pakete liegen in einem Ordner auf dem Host. In der compose-Datei steht dafür:'), own, other,
                s?.locked ? el('div', 'notice error-box', ...strong('Kein Schreibrecht.', 'Der Ordner ist eingebunden, gehört auf dem Host aber einem anderen Benutzer. So lange liegen die Pakete im Datenordner von Bastion. Führe auf dem Host aus:'), ' ', raw('span', 'mono', `chown -R ${s.owner} ./pakete`)) : s?.mounted ? el('div', 'notice ok-box', ...strong('Ordner eingebunden.', s.free ? `Noch ${bytes(s.free)} frei.` : '')) : el('div', 'notice', ...strong('Ordner nicht eingebunden.', 'Die Pakete liegen gerade im Datenordner von Bastion.')),
                s?.mounted ? el('p', 'muted fine', 'Fehlt die Zeile, legt Bastion die Pakete in seinen Datenordner. So geht beim Neustart des Containers nichts verloren.')
                    : el('p', 'muted fine', 'Die Zeile oben ist freiwillig. Bindest du den Ordner später ein, bleiben die vorhandenen Pakete erreichbar und neue landen dort.')];
        }
        function body() {
            const pw = kind === 'local' || kind === 'nfs' ? null : password(s?.hasSecret ? Hidden : '');
            if (pw) read.password = () => pw.get();
            switch (kind) {
                case 'local': return local();
                case 'nfs': return [
                    el('p', null, 'NFS bindet Docker ein, nicht Bastion. Trag das in deine compose-Datei ein und starte den Container neu:'),
                    code(`services:\n  server:\n    volumes:\n      - ${place.host}-nfs:${place.nfs}\nvolumes:\n  ${place.host}-nfs:\n    driver_opts:\n      type: nfs\n      o: addr=nfs.beispiel.example,rw\n      device: ":/export/${place.host}"`),
                    folder('Ordner im Container', place.nfs, v.folder ?? place.nfs)];
                case 's3': {
                    const direct = !backups && check('Geräte laden direkt vom Speicher', v.direct, null, 'Schont die Leitung deines Servers. Jedes Gerät bekommt dafür einen Link, der nur kurz und nur für diese eine Datei gilt.');
                    if (direct) read.direct = () => direct.input.checked;
                    return [field('Adresse', add('address', text(v.address, 'https://s3.beispiel.example')), 'Für AWS leer lassen.'),
                        row('', field('Region', add('region', text(v.region, 'eu-central-1'))), field('Bucket', add('share', text(v.share, place.bucket)), 'Muss es schon geben.')),
                        folder('Ordner im Bucket (optional)', 'ganzer Bucket'), row('', field('Access-Key', add('user', text(v.user))), field('Secret-Key', pw.el)), ...direct ? [direct] : []];
                }
                case 'smb': return [
                    field('Freigabe', add('address', text(s?.server ? `\\\\${v.server}\\${v.share}` : v.address, place.share))), folder('Ordner in der Freigabe (optional)', 'ganze Freigabe'),
                    row('', field('Benutzer', add('user', text(v.user))), field('Kennwort', pw.el)), field('Domäne (optional)', add('domain', text(v.domain, 'keine'))),
                    el('div', 'notice info-box', 'Bastion verbindet sich nur mit SMB 2 oder neuer. Das alte SMB 1 bleibt gesperrt.')];
                case 'sftp': {
                    const by = select([['', 'Kennwort'], ['1', 'Schlüssel']], v.byKey ? '1' : ''), key = input('', { lines: 5, mono: true, placeholder: '-----BEGIN OPENSSH PRIVATE KEY-----' }), phrase = password(), change = button('Ersetzen', 'secondary small', () => { kept.hidden = true; fresh.hidden = false; key.focus(); });
                    const kept = el('div', 'ow-args pst-key', el('span', null, 'Hinterlegt'), change), fresh = el('div', 'pm-stack', key, field('Kennwort des Schlüssels (optional)', phrase.el)), keyBox = el('div', 'field', el('span', null, 'Privater Schlüssel'), kept, fresh), pass = field('Kennwort', pw.el);
                    key.dataset.secret = '';
                    kept.hidden = !(s?.hasSecret && v.byKey); fresh.hidden = !kept.hidden;
                    const show = () => { keyBox.hidden = !by.value; pass.hidden = !!by.value; }; by.addEventListener('change', show); show();
                    read.byKey = () => !!by.value; read.key = () => by.value ? key.value.trim() : ''; read.passphrase = () => by.value ? phrase.get() : ''; read.password = () => by.value ? '' : pw.get();
                    const seen = raw('div', 'ow-args mono', ''); parts.print = el('div', 'field', el('span', null, 'Fingerabdruck des Servers'), seen, el('small', 'muted', 'Beim ersten Test gemerkt. Ändert er sich, überträgt Bastion nichts und meldet es.')); parts.seen = seen;
                    return [row('pst-port', field('Server', add('server', text(v.server, 'archiv.beispiel.example'))), field('Port', add('port', text(v.port ?? 22, '22', 5)))), row('', field('Benutzer', add('user', text(v.user))), field('Anmelden mit', by)), pass, keyBox, folder('Ordner', place.sftp), parts.print];
                }
                case 'ftps': {
                    const port = text(v.port ?? 21, '21', 5), mode = select([['', 'Explizit (üblich, Port 21)'], ['1', 'Implizit (Port 990)']], v.implicit ? '1' : '');
                    // Wer den üblichen Port nicht geändert hat, soll ihn auch nicht umstellen müssen.
                    mode.addEventListener('change', () => { if (['21', '990', ''].includes(port.value.trim())) port.value = mode.value ? 990 : 21; });
                    read.implicit = () => !!mode.value;
                    return [row('pst-port', field('Server', add('server', text(v.server, 'ftp.beispiel.example'))), field('Port', add('port', port))), field('Verschlüsselung', mode), row('', field('Benutzer', add('user', text(v.user))), field('Kennwort', pw.el)), folder('Ordner', place.ftps)];
                }
                case 'webdav': return [field('Adresse', add('address', text(v.address, 'https://cloud.beispiel.example/remote.php/dav/files/bastion'))),
                    row('', field('Benutzer', add('user', text(v.user))), field('Kennwort', pw.el, 'Bei Nextcloud ein App-Passwort.')), folder('Ordner', place.dav)];
            }
            return [];
        }
        const showPrint = () => { if (parts.print) { parts.print.hidden = !print; parts.seen.textContent = print ?? ''; } };
        const notice = (cls, ...content) => { result.hidden = false; result.className = 'notice ' + cls; result.replaceChildren(...content); };
        return {
            box, result, notice,
            get kind() { return kind; },
            /** Ein Server wird beim ersten Mal gemerkt, der nächste Aufruf schickt seinen Fingerabdruck mit. */
            remember(fingerprint) { if (fingerprint) { print = fingerprint; showPrint(); } },
            draw(next) {
                if (next && next !== kind) { kind = next; if (!s) print = null; }
                for (const k of Object.keys(read)) delete read[k];
                parts.print = parts.seen = null; result.hidden = true;
                box.replaceChildren(...body()); showPrint();
            },
            values: () => ({ kind, fingerprint: print, ...Object.fromEntries(Object.entries(read).map(([k, get]) => [k, get()])) }),
            show(t, again) {
                const rest = t.ok ? (kind === 'local' || kind === 'nfs' ? 'Er ist eingebunden und beschreibbar.' : 'Eine Testdatei ließ sich schreiben, lesen und löschen.') : t.help ?? '';
                notice(t.ok ? 'ok-box' : 'error-box', ...strong(t.message, kind === 'local' && t.ok && !backups && !s?.mounted ? '' : rest), ...t.ok && t.free ? [' ', el('span', null, `Noch ${bytes(t.free)} frei.`)] : []);
                if (t.ok && t.fingerprint) { print = t.fingerprint; showPrint(); }
                if (t.trust) result.append(el('div', 'pst-trust', raw('span', 'mono', t.fingerprint), button(kind === 'sftp' ? 'Neuen Fingerabdruck erlauben' : 'Zertifikat erlauben', 'secondary small', () => { print = t.fingerprint; o.touched?.(); showPrint(); again(); })));
                result.scrollIntoView({ block: 'nearest' });
            },
        };
    };

    /**
     * Fenster zum Anlegen und Ändern eines Speicherorts, auch dafür gemeinsam.
     * s = Speicherort oder null, o = { what, kind, kinds: [[art, name]], names: { art: Beispiel }, post(handler, werte), test, save, done() }
     */
    window.bastionStoreDialog = (s, o) => {
        const f = bastionDialog('Neuer Speicherort', 'pm-dialog pst-d'), error = Object.assign(el('p', 'error mt-error'), { hidden: true });
        const say = text => { error.hidden = !text; error.textContent = text || ''; if (text) error.scrollIntoView({ block: 'nearest' }); };
        let touched = false, kind = o.kind;
        f.d.dataset.noDraft = '';
        f.head.parentElement.append(iconButton('M6 6l12 12M18 6L6 18', 'Schließen', () => f.cancel.click()));
        if (s) { f.head.translate = false; f.head.textContent = bastionSay(`${s.name} ändern`); }
        // Fragt nach, bevor Eingaben verloren gehen.
        const leave = async () => { if (!touched || await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) f.d.close(); };
        const cancel = button('Abbrechen', 'secondary', leave);
        f.cancel.replaceWith(cancel); f.cancel = cancel;
        f.d.addEventListener('cancel', e => { if (e.target === f.d && touched) { e.preventDefault(); leave(); } });

        const form = window.bastionStoreForm(s, { what: o.what, touched: () => { touched = true; } }), name = input(s?.name ?? '', { placeholder: o.names[kind] }), kinds = select(o.kinds, kind);
        name.maxLength = 60; kinds.disabled = !!s;
        const values = () => ({ ...form.values(), id: s?.id, kind, name: name.value.trim() });
        async function run() {
            test.disabled = f.ok.disabled = true; say('');
            form.notice('info-box', 'Verbindung wird getestet …');
            const t = await o.post(o.test, values());
            test.disabled = f.ok.disabled = false;
            if (f.d.open) form.show(t, run);
        }
        async function save() {
            test.disabled = f.ok.disabled = true; say('');
            const r = await o.post(o.save, values());
            test.disabled = f.ok.disabled = false;
            if (!r.ok) { form.result.hidden = true; return say(r.message); }
            o.done();
            if (!r.test.ok) {
                // Gespeichert ist er schon. Das Fenster bleibt offen, damit man es gleich richten kann.
                s = { ...values(), id: r.id }; touched = false; kinds.disabled = true;
                bastionToast(r.message, 'error'); return form.show(r.test, run);
            }
            touched = false; f.d.close(); bastionToast(r.message, 'ok');
        }
        const test = button('Verbindung testen', 'secondary', run);
        f.actions.prepend(test, el('span', 'remote-spacer'));
        f.ok.textContent = 'Speichern'; f.ok.type = 'submit'; f.d.querySelector('form').addEventListener('submit', save);
        kinds.addEventListener('change', () => { kind = kinds.value; name.placeholder = o.names[kind]; say(''); form.draw(kind); });
        f.content.append(row('', field('Name', name), field('Art', kinds)), form.box, form.result, error);
        f.content.addEventListener('input', () => { touched = true; }); f.content.addEventListener('change', () => { touched = true; });
        form.draw(kind);
        if (!s) name.focus();
        if (s?.error) form.notice('error-box', s.error);
        return f;
    };

    /** Fenster „Neuer Speicherort“: zuerst die Art. taken(art) = schon eingerichtet. */
    window.bastionStoreKinds = (kinds, taken, next) => {
        const f = bastionDialog('Neuer Speicherort', 'pm-dialog'), box = el('div', 'pst-arts');
        f.d.dataset.noDraft = ''; f.head.parentElement.append(iconButton('M6 6l12 12M18 6L6 18', 'Schließen', () => f.cancel.click()));
        let kind = null;
        const go = () => { f.d.close(); next(kind); };
        for (const k of kinds) {
            const b = el('button', '', el('span', 'pst-ic', window.bastionDom.icon(k.icon)), el('span', null, el('strong', null, k.label), el('small', 'muted', taken(k.key) ? 'Schon eingerichtet' : k.hint)));
            b.type = 'button'; b.disabled = taken(k.key); b.dataset.kind = k.key;
            b.addEventListener('click', () => { kind = k.key; box.querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b)); f.ok.disabled = false; });
            b.addEventListener('dblclick', go);
            box.append(b);
        }
        f.content.append(box); f.ok.textContent = 'Weiter'; f.ok.disabled = true; f.ok.addEventListener('click', go);
    };
})();
