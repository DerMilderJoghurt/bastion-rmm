// Einstellungen „Paketspeicher“ (ab 0.101.0): Speicherort anlegen, ändern und testen, Pakete umziehen.
// Zugangsdaten kommen nie vom Server zurück und landen nicht im Zwischenspeicher des Browsers, deshalb tragen die Fenster data-no-draft.
(() => {
    'use strict';
    const Kinds = JSON.parse(document.currentScript.dataset.kinds), { el, icon, button, iconButton, field, input, select, check, copy } = window.bastionDom;
    const kit = window.bastionPatchKit('/settings/package-storage'), { get, post, act, raw, menu, bytes, errorLine, say } = kit;
    const Close = 'M6 6l12 12M18 6L6 18', CopyIcon = 'M9 9h11v11H9zM5 15H4V4h11v1', Icons = { test: 'M5 12l5 5 9-10', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', standard: 'M12 4l2.400 5 5.600.800-4 3.900 1 5.500-5-2.700-5 2.700 1-5.500-4-3.900 5.600-.800z', move: 'M4 8h13M13 4l4 4-4 4M20 16H7M11 12l-4 4 4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const kindOf = key => Kinds.find(k => k.key === key), Hidden = 'Hinterlegt, leer lassen zum Behalten';
    const list = document.querySelector('.pst-list');

    function dialog(title, cls = '') {
        const f = bastionDialog(title, 'pm-dialog ' + cls);
        f.d.dataset.noDraft = ''; f.head.parentElement.append(iconButton(Close, 'Schließen', () => f.cancel.click()));
        return f;
    }
    /** Fragt nach, bevor Eingaben verloren gehen. */
    function careful(f, changed) {
        const leave = async () => { if (!changed() || await bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) f.d.close(); };
        const cancel = button('Abbrechen', 'secondary', leave);
        f.cancel.replaceWith(cancel); f.cancel = cancel;
        f.d.addEventListener('cancel', e => { if (e.target === f.d && changed()) { e.preventDefault(); leave(); } });
    }
    const password = hint => { const p = window.bastionField.input({ type: 'password' }, '', { placeholder: hint || ' ' }); p.el.querySelector('input').dataset.secret = ''; return p; };
    const code = text => el('div', 'pst-code', raw('pre', 'mono pst-yml', text), iconButton(CopyIcon, 'Kopieren', () => copy(text)));
    const row = (cls, ...fields) => el('div', 'form-row ' + cls, ...fields);
    const strong = (text, rest) => [el('strong', null, text), ' ', el('span', null, rest)];

    // ---------- Neuer Speicherort ----------
    function choose(stores) {
        const f = dialog('Neuer Speicherort'), box = el('div', 'pst-arts');
        let kind = null;
        const next = () => { f.d.close(); edit(null, kind, stores); };
        for (const k of Kinds) {
            const taken = k.key === 'local' && stores.some(s => s.kind === 'local');
            const b = el('button', '', el('span', 'pst-ic', icon(k.icon)), el('span', null, el('strong', null, k.label), el('small', 'muted', taken ? 'Schon eingerichtet' : k.hint)));
            b.type = 'button'; b.disabled = taken; b.dataset.kind = k.key;
            b.addEventListener('click', () => { kind = k.key; box.querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b)); f.ok.disabled = false; });
            b.addEventListener('dblclick', next);
            box.append(b);
        }
        f.content.append(box); f.ok.textContent = 'Weiter'; f.ok.disabled = true; f.ok.addEventListener('click', next);
    }

    // ---------- Formular je Art ----------
    /** s = Speicherort aus Stores oder null für einen neuen. */
    function edit(s, kind, stores) {
        const f = dialog('Neuer Speicherort', 'pst-d'), error = errorLine(), result = el('div', 'notice'), v = s ?? {};
        if (s) { f.head.translate = false; f.head.textContent = bastionSay(`${s.name} ändern`); }
        const text = (value, placeholder = '', max = 500) => { const i = input(value ?? '', { placeholder }); i.maxLength = max; return i; };
        const name = text(s?.name ?? '', { s3: 'Cloud-Speicher', smb: 'NAS Zentrale', nfs: 'NFS-Server', sftp: 'Archiv', ftps: 'Webspace', webdav: 'Nextcloud', local: 'Lokal' }[kind], 60);
        const kinds = select(Kinds.filter(k => k.key === kind || !s && !(k.key === 'local' && stores.some(x => x.kind === 'local'))).map(k => [k.key, k.label]), kind);
        kinds.disabled = !!s;
        let print = v.fingerprint ?? null, touched = false;
        const parts = {}, read = {};
        const add = (key, node, get = () => node.value.trim()) => { read[key] = get; return node; };
        const secret = () => password(s?.hasSecret ? Hidden : '');
        const folder = (label, placeholder, value = v.folder) => field(label, add('folder', text(value, placeholder)));

        function body() {
            const pw = kind === 'local' || kind === 'nfs' ? null : secret();
            if (pw) read.password = () => pw.get();
            switch (kind) {
                case 'local': return [
                    el('p', null, 'Die Pakete liegen in einem Ordner auf dem Host. In der compose-Datei steht dafür:'), code('services:\n  server:\n    volumes:\n      - ./pakete:/pakete'),
                    el('p', null, el('span', null, 'Einen anderen Ordner auf dem Host trägst du links vom Doppelpunkt ein, zum Beispiel'), ' ', raw('span', 'mono', '/mnt/daten/pakete'), '.'),
                    s?.locked ? el('div', 'notice error-box', ...strong('Kein Schreibrecht.', 'Der Ordner ist eingebunden, gehört auf dem Host aber einem anderen Benutzer. So lange liegen die Pakete im Datenordner von Bastion. Führe auf dem Host aus:'), ' ', raw('span', 'mono', `chown -R ${s.owner} ./pakete`)) : s?.mounted ? el('div', 'notice ok-box', ...strong('Ordner eingebunden.', s.free ? `Noch ${bytes(s.free)} frei.` : '')) : el('div', 'notice', ...strong('Ordner nicht eingebunden.', 'Die Pakete liegen gerade im Datenordner von Bastion.')),
                    s?.mounted ? el('p', 'muted fine', 'Fehlt die Zeile, legt Bastion die Pakete in seinen Datenordner. So geht beim Neustart des Containers nichts verloren.')
                        : el('p', 'muted fine', 'Die Zeile oben ist freiwillig. Bindest du den Ordner später ein, bleiben die vorhandenen Pakete erreichbar und neue landen dort.')];
                case 'nfs': return [
                    el('p', null, 'NFS bindet Docker ein, nicht Bastion. Trag das in deine compose-Datei ein und starte den Container neu:'),
                    code('services:\n  server:\n    volumes:\n      - pakete-nfs:/speicher/nfs\nvolumes:\n  pakete-nfs:\n    driver_opts:\n      type: nfs\n      o: addr=nfs.beispiel.example,rw\n      device: ":/export/pakete"'),
                    folder('Ordner im Container', '/speicher/nfs', v.folder ?? '/speicher/nfs')];
                case 's3': { const direct = check('Geräte laden direkt vom Speicher', v.direct, null, 'Schont die Leitung deines Servers. Jedes Gerät bekommt dafür einen Link, der nur kurz und nur für diese eine Datei gilt.'); read.direct = () => direct.input.checked; return [
                    field('Adresse', add('address', text(v.address, 'https://s3.beispiel.example')), 'Für AWS leer lassen.'),
                    row('', field('Region', add('region', text(v.region, 'eu-central-1'))), field('Bucket', add('share', text(v.share, 'bastion-pakete')), 'Muss es schon geben.')),
                    folder('Ordner im Bucket (optional)', 'ganzer Bucket'), row('', field('Access-Key', add('user', text(v.user))), field('Secret-Key', pw.el)), direct]; }
                case 'smb': return [
                    field('Freigabe', add('address', text(s ? `\\\\${v.server}\\${v.share}` : '', '\\\\nas.beispiel.example\\pakete'))), folder('Ordner in der Freigabe (optional)', 'ganze Freigabe'),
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
                    return [row('pst-port', field('Server', add('server', text(v.server, 'archiv.beispiel.example'))), field('Port', add('port', text(v.port ?? 22, '22', 5)))), row('', field('Benutzer', add('user', text(v.user))), field('Anmelden mit', by)), pass, keyBox, folder('Ordner', '/srv/pakete'), parts.print];
                }
                case 'ftps': {
                    const port = text(v.port ?? 21, '21', 5), mode = select([['', 'Explizit (üblich, Port 21)'], ['1', 'Implizit (Port 990)']], v.implicit ? '1' : '');
                    // Wer den üblichen Port nicht geändert hat, soll ihn auch nicht umstellen müssen.
                    mode.addEventListener('change', () => { if (['21', '990', ''].includes(port.value.trim())) port.value = mode.value ? 990 : 21; });
                    read.implicit = () => !!mode.value;
                    return [row('pst-port', field('Server', add('server', text(v.server, 'ftp.beispiel.example'))), field('Port', add('port', port))), field('Verschlüsselung', mode), row('', field('Benutzer', add('user', text(v.user))), field('Kennwort', pw.el)), folder('Ordner', '/pakete')];
                }
                case 'webdav': return [field('Adresse', add('address', text(v.address, 'https://cloud.beispiel.example/remote.php/dav/files/bastion'))),
                    row('', field('Benutzer', add('user', text(v.user))), field('Kennwort', pw.el, 'Bei Nextcloud ein App-Passwort.')), folder('Ordner', '/Pakete')];
            }
        }
        const main = el('div', 'pm-stack');
        function draw() {
            for (const k of Object.keys(read)) delete read[k];
            parts.print = parts.seen = null;
            result.hidden = true; say(error, '');
            main.replaceChildren(...body());
            showPrint();
        }
        function showPrint() { if (parts.print) { parts.print.hidden = !print; parts.seen.textContent = print ?? ''; } }
        const values = () => ({ id: s?.id, kind, name: name.value.trim(), fingerprint: print, ...Object.fromEntries(Object.entries(read).map(([k, get]) => [k, get()])) });

        /** Ergebnis eines Tests. Einem unbekannten Zertifikat kann der Admin hier ausdrücklich vertrauen. */
        function show(t) {
            result.hidden = false; result.className = 'notice ' + (t.ok ? 'ok-box' : 'error-box');
            const rest = t.ok ? (kind === 'local' || kind === 'nfs' ? 'Er ist eingebunden und beschreibbar.' : 'Eine Testdatei ließ sich schreiben, lesen und löschen.') : t.help ?? '';
            result.replaceChildren(...strong(t.message, kind === 'local' && t.ok && !s?.mounted ? '' : rest), ...t.ok && t.free ? [' ', el('span', null, `Noch ${bytes(t.free)} frei.`)] : []);
            if (t.ok && t.fingerprint) { print = t.fingerprint; showPrint(); }
            if (t.trust) result.append(el('div', 'pst-trust', raw('span', 'mono', t.fingerprint), button(kind === 'sftp' ? 'Neuen Fingerabdruck erlauben' : 'Zertifikat erlauben', 'secondary small', () => { print = t.fingerprint; touched = true; showPrint(); run(); })));
            result.scrollIntoView({ block: 'nearest' });
        }
        async function run() {
            test.disabled = f.ok.disabled = true; say(error, '');
            result.hidden = false; result.className = 'notice info-box'; result.textContent = 'Verbindung wird getestet …';
            const t = await post('Try', values());
            test.disabled = f.ok.disabled = false;
            if (f.d.open) show(t);
        }
        async function save() {
            test.disabled = f.ok.disabled = true; say(error, '');
            const r = await post('Save', values());
            test.disabled = f.ok.disabled = false;
            if (!r.ok) { result.hidden = true; return say(error, r.message); }
            bastionFresh.now();
            if (!r.test.ok) {
                // Gespeichert ist er schon. Das Fenster bleibt offen, damit man es gleich richten kann.
                s = { ...values(), id: r.id, name: name.value.trim(), hasSecret: true, kind }; touched = false; kinds.disabled = true;
                bastionToast(r.message, 'error'); return show(r.test);
            }
            touched = false; f.d.close(); bastionToast(r.message, 'ok');
        }
        const test = button('Verbindung testen', 'secondary', run);
        careful(f, () => touched);
        f.actions.prepend(test, el('span', 'remote-spacer'));
        f.ok.textContent = 'Speichern'; f.ok.type = 'submit'; f.d.querySelector('form').addEventListener('submit', save);
        kinds.addEventListener('change', () => { kind = kinds.value; print = null; draw(); });
        f.content.append(row('', field('Name', name), field('Art', kinds)), main, result, error);
        f.content.addEventListener('input', () => { touched = true; }); f.content.addEventListener('change', () => { touched = true; });
        draw();
        if (!s) name.focus();
        if (s?.error) { result.hidden = false; result.className = 'notice error-box'; result.textContent = s.error; }
    }

    // ---------- Pakete umziehen ----------
    async function move(from) {
        const all = (await get('Stores'))?.stores;
        if (!all) return;
        if (all.length < 2) return bastionToast('Dafür brauchst du einen zweiten Speicherort.', 'error');
        const f = dialog('Pakete umziehen', 'pkg-wide'), names = () => all.map(s => [s.id, `${s.name} (${kindOf(s.kind).label})`]), a = select(names(), from ?? all.find(s => s.files)?.id ?? all[0].id), b = select([]), error = errorLine();
        a.translate = b.translate = false;
        const table = el('table', 'devices pm-table'), body = el('tbody'), head = el('input'), picked = new Set(), started = new Map();
        head.type = 'checkbox'; head.setAttribute('aria-label', 'Alle markieren'); table.dataset.cols = 'package-move';
        table.append(el('thead', null, el('tr', null, el('th', 'sel', head), ...['Paket', 'Versionen', 'Größe', 'Stand'].map((t, i) => el('th', i === 1 || i === 2 ? 'num' : null, t)))), body);
        let packages = [], closed = false, first = true;
        function targets() { const old = b.value; b.replaceChildren(...names().filter(([id]) => id !== a.value).map(([v, t]) => new Option(t, v))); if ([...b.options].some(o => o.value === old)) b.value = old; else b.value = (all.find(s => s.standard && s.id !== a.value) ?? all.find(s => s.id !== a.value)).id; }
        const sum = files => files.reduce((n, x) => n + x.size, 0);
        /** Dateien am alten Ort, und was davon gerade zum neuen unterwegs ist. */
        const here = p => p.files.filter(x => x.store === a.value), going = p => here(p).filter(x => x.to === b.value);
        function draw() {
            const rows = packages.filter(p => here(p).length || started.has(p.id)), moving = packages.some(p => going(p).length);
            body.replaceChildren(...rows.map(p => {
                const c = el('input'), left = here(p), way = going(p), total = started.get(p.id) ?? sum(left), bad = way.find(x => x.error);
                c.type = 'checkbox'; c.checked = picked.has(p.id); c.disabled = !left.length || way.length > 0; c.setAttribute('aria-label', p.name);
                c.addEventListener('change', () => { if (c.checked) picked.add(p.id); else picked.delete(p.id); draw(); });
                const done = total ? Math.floor((total - way.reduce((n, x) => n + x.size * (1 - (x.percent ?? 0) / 100), 0) - (sum(left) - sum(way))) / total * 100) : 0;
                const state = !left.length ? el('span', 'badge ok', 'Umgezogen') : bad ? el('span', null, el('span', 'badge bad', 'Klappt gerade nicht'), el('small', 'muted pm-under', bad.error))
                    : way.length ? way.some(x => x.percent != null) || done > 0 ? el('span', 'badge warn', `Kopiert, ${Math.max(0, Math.min(99, done))} %`) : el('span', 'badge outline', 'Wartet') : el('span', 'muted', '–');
                const tr = el('tr', null, el('td', 'sel', c), el('td', null, raw('strong', null, p.name)), el('td', 'num', String(p.versions)), el('td', 'num nowrap', bytes(total)), el('td', null, state));
                tr.addEventListener('click', e => { if (!e.target.closest('input') && !c.disabled) c.click(); });
                menu(tr, p.name, () => [[[Icons.move, 'Dieses Paket umziehen', () => go([p.id]), !left.length ? 'Schon umgezogen.' : way.length ? 'Der Umzug läuft schon.' : null]]]);
                return tr;
            }), ...rows.length ? [] : [el('tr', null, Object.assign(el('td', 'empty-row', 'Hier liegen keine Pakete.'), { colSpan: 5 }))]);
            const free = rows.filter(p => here(p).length && !going(p).length), count = free.filter(p => picked.has(p.id)).length;
            head.checked = free.length > 0 && count === free.length; head.indeterminate = count > 0 && count < free.length; head.disabled = !free.length;
            stop.hidden = !moving; start.disabled = !count; start.textContent = count ? `Umziehen (${count})` : 'Umziehen'; a.disabled = b.disabled = moving;
        }
        async function load() {
            const r = await get('Packages');
            if (!r || closed) return;
            packages = r.packages;
            if (first) {
                first = false;
                // Läuft schon ein Umzug, zeigt das Fenster ihn.
                const way = packages.flatMap(p => p.files).find(x => x.store && x.to);
                if (way) { a.value = way.store; targets(); b.value = way.to; }
            }
            for (const p of packages) if (going(p).length && !started.has(p.id)) started.set(p.id, sum(here(p)));
            draw();
        }
        async function go(ids) {
            say(error, ''); start.disabled = true;
            for (const id of ids) started.set(id, sum(here(packages.find(p => p.id === id))));
            // Mehrere Werte unter demselben Namen kann der Baustein nicht, deshalb hier als eigene Anfrage.
            const q = new URLSearchParams([['from', a.value], ['to', b.value], ...ids.map(id => ['packages', id])]);
            let r;
            try { const x = await fetch(kit.url('Move'), { method: 'POST', headers: { RequestVerificationToken: window.bastionDom.token() }, body: q }); r = x.ok && !x.redirected ? await x.json() : { ok: false, message: `Fehler ${x.status}` }; } catch { r = { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
            if (!r.ok) { ids.forEach(id => started.delete(id)); say(error, r.message); }
            else ids.forEach(id => picked.delete(id));
            await load();
        }
        head.addEventListener('change', () => { for (const p of packages) if (here(p).length && !going(p).length) { if (head.checked) picked.add(p.id); else picked.delete(p.id); } draw(); });
        a.addEventListener('change', () => { targets(); picked.clear(); started.clear(); draw(); }); b.addEventListener('change', draw);
        const stop = button('Anhalten', 'secondary', async () => { stop.disabled = true; await act('Stop', {}); stop.disabled = false; await load(); }), start = f.ok;
        start.textContent = 'Umziehen'; start.addEventListener('click', () => go([...picked]));
        f.cancel.textContent = 'Schließen'; f.actions.prepend(stop, el('span', 'remote-spacer'));
        targets();
        f.content.append(row('', field('Von', a), field('Nach', b)), el('div', 'table-scroll', table), error, el('p', 'muted fine', 'Bastion kopiert, vergleicht die Prüfsumme und löscht erst danach am alten Ort. Installationen laufen währenddessen weiter.'));
        table.parentElement.dataset.noFit = '';
        await load();
        const watch = bastionFresh.every(load, { seconds: 1.5, always: true });
        f.d.addEventListener('close', () => { closed = true; watch.stop(); bastionFresh.now(); });
    }

    // ---------- Liste ----------
    const of = e => e.closest('li[data-store]');
    async function open(li) { const r = await get('Stores'), s = r?.stores.find(x => x.id === li.dataset.store); if (s) edit(s, s.kind, r.stores); else if (r) bastionToast('Diesen Speicherort gibt es nicht mehr.', 'error'); }
    async function test(li) {
        const b = li.querySelector('[data-pst-test]'); b.disabled = true;
        const t = await post('Test', { id: li.dataset.store });
        b.disabled = false;
        bastionToast(t.help ? `${t.message} ${t.help}` : t.message, t.ok ? 'ok' : 'error'); bastionFresh.now();
    }
    async function standard(li) { if (await act('Standard', { id: li.dataset.store })) bastionFresh.now(); }
    document.querySelector('[data-pst-new]').addEventListener('click', async () => { const r = await get('Stores'); if (r) choose(r.stores); });
    list.addEventListener('click', e => {
        const li = of(e.target), b = e.target.closest('button');
        if (!li || !b) return;
        const run = 'pstTest' in b.dataset ? test : 'pstEdit' in b.dataset ? open : 'pstStandard' in b.dataset ? standard : 'pstMove' in b.dataset ? x => move(x.dataset.store) : null;
        if (!run) return;
        b.closest('details')?.removeAttribute('open'); run(li);
    });
    bastionFresh.each('.pst-list > li', li => menu(li, li.dataset.name, () => {
        const files = Number(li.dataset.files), std = !!li.dataset.standard, alone = list.children.length < 2;
        return [[[Icons.test, 'Verbindung testen', () => test(li)], [Icons.edit, 'Ändern', () => open(li)]],
            [[Icons.standard, 'Als Standard setzen', () => standard(li), std ? 'Das ist schon der Standard.' : null], [Icons.move, 'Pakete umziehen', () => move(li.dataset.store), !files ? 'Hier liegen keine Pakete.' : alone ? 'Dafür brauchst du einen zweiten Speicherort.' : null]],
            [[Icons.bin, 'Löschen', () => li.querySelector('form[data-bulk-name]').requestSubmit(), std ? 'Der Standard lässt sich nicht löschen.' : files ? 'Hier liegen noch Pakete. Zieh sie zuerst um.' : null, true]]];
    }));
})();
