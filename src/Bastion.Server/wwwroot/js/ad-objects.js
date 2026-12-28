// Fenster und Aktionen zu Objekten im Active Directory (ab 0.103.0): Eigenschaften, Kennwort, anlegen, verschieben, Gruppen, ausscheiden, löschen.
// Kennwörter stehen nur im Fenster und in der einen Anfrage. Sie landen weder im Entwurf noch in Bastion.
(() => {
    'use strict';
    const { el, icon, button, iconButton, input, select, field, copy } = window.bastionDom;
    // Kurze, bekannte Wörter ohne Umlaute, damit sich ein Kennwort am Telefon durchsagen lässt.
    const Words = ('Abend Acker Adler Ampel Anker Apfel Arena Asche Atlas Bach Balken Ballon Banane Becher Berg Besen Biber Biene Birke Birne Blatt Blume Boden Bogen Bohne Boje Boot Brett Brille Brot Bude Bus Dach Dampf Daumen Deckel Delfin Dose Drachen Echo Efeu Eiche Eimer Elch '
        + 'Engel Ente Erbse Esel Eule Fackel Faden Falke Farbe Farn Fass Feder Feld Fels Ferse Feuer Fink Fisch Flagge Flasche Floh Fluss Forelle Fuchs Funke Gabel Garten Geige Gepard Gipfel Giraffe Glas Glocke Gold Gras Grille Gurke Hafen Hagel Hahn Halle Hammer Hase Hecht Hecke '
        + 'Hafer Helm Herbst Hirsch Hobel Honig Horn Hose Hotel Hummel Hut Igel Insel Jacke Jaguar Kabel Kachel Kaktus Kamel Kamin Kanne Kante Karte Kasse Kegel Keks Kelle Kerze Kette Kiefer Kiesel Kirsche Kiste Klee Knopf Koala Koffer Kohle Komet Korb Kork Krabbe Kranich Kreide Krone '
        + 'Kugel Kupfer Lager Lampe Laterne Laub Leiter Lerche Licht Linde Linse Luchs Lupe Magnet Mandel Mantel Marder Markt Mast Mauer Meise Melone Messing Minze Mitte Mohn Mond Moos Motor Muschel Nadel Nagel Nebel Nest Nuss Ofen Olive Orgel Otter Palme Panda Papier Paprika Pfanne Pfau '
        + 'Pfeffer Pilz Pinsel Planet Pudding Quelle Rabe Radar Rampe Regal Regen Reh Reis Ring Robbe Rose Rubin Ruder Sack Saft Salat Salz Sand Sattel Schaf Schal Schiff Schilf Schlitten Schnee Schule Segel Seife Seil Sieb Silber Sofa Sonne Spaten Specht Spiegel Stein Stern Stift Storch '
        + 'Strand Stuhl Sturm Tafel Tasse Taube Teller Tiger Tinte Tisch Tomate Topf Torte Traube Trommel Tulpe Turm Ufer Vase Vogel Waage Wabe Wagen Wal Wald Wanne Weide Welle Wiese Winter Wolf Wolke Wurzel Zange Zebra Zelt Ziege Zimt Zucker Zweig Zwiebel').split(' ');
    const under = n => { const limit = 2 ** 32 - 2 ** 32 % n, b = new Uint32Array(1); do crypto.getRandomValues(b); while (b[0] >= limit); return b[0] % n; };
    /** Vier Teile, mindestens so lang wie verlangt, mit großen und kleinen Buchstaben, Zahl und Sonderzeichen. */
    function invent(length) {
        const parts = [Words[under(Words.length)], Words[under(Words.length)], Words[under(Words.length)]], n = String(10 + under(90));
        while ([...parts, n].join('-').length < Math.max(length, 16)) parts.push(Words[under(Words.length)]);
        parts.splice(1 + under(parts.length), 0, n);
        return parts.join('-');
    }
    /** Was am Kennwort nicht zur Regel passt, sonst ''. Windows prüft danach selbst noch einmal, auch die alten Kennwörter. */
    function weak(text, rule, names) {
        const min = rule?.minLength ?? 7;
        if (text.length < min) return `Zu kurz: Die Regel „${rule?.name || 'Regel der Domäne'}“ verlangt mindestens ${min} Zeichen.`;
        if (rule?.complex === false) return '';
        if ([/\p{Lu}/u, /\p{Ll}/u, /\d/, /[^\p{L}\d]/u].filter(r => r.test(text)).length < 3) return 'Zu einfach: Nötig sind drei von vier Arten, also große und kleine Buchstaben, Zahlen und Sonderzeichen.';
        return names.some(n => n && n.length > 2 && text.toLowerCase().includes(n.toLowerCase())) ? 'Der Name darf nicht darin vorkommen.' : '';
    }

    window.bastionAdObjects = (kit, A) => {
        const { I, raw, act, sign, name, when, notice, swatch, badge, facts, grid } = kit, { can } = A;
        const user = r => r.kind === 'user', folder = r => ['ou', 'dir', 'domain'].includes(r.kind), account = r => ['user', 'pc', 'msa'].includes(r.kind);
        const count = (n, one, many) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : many}`;
        const Kind = { user: ['Benutzer', 'Benutzer'], group: ['Gruppe', 'Gruppen'], pc: ['Computer', 'Computer'], mail: ['Kontakt', 'Kontakte'], ou: ['Organisationseinheit', 'Organisationseinheiten'], dir: ['Ordner', 'Ordner'], msa: ['Dienstkonto', 'Dienstkonten'], foreign: ['Verweis', 'Verweise'] };
        const amount = rows => { const kinds = new Set(rows.map(r => r.kind)); return kinds.size === 1 && Kind[rows[0].kind] ? count(rows.length, ...Kind[rows[0].kind]) : count(rows.length, 'Objekt', 'Objekte'); };
        const list = rows => { const out = []; rows.slice(0, 5).forEach((r, i) => { if (i) out.push(i === rows.length - 1 ? ' und ' : ', '); out.push(raw('strong', null, r.name)); }); if (rows.length > 5) out.push(` und ${rows.length - 5} weitere`); return out; };
        const dialog = (title, cls = 'wide') => window.bastionDialog(title, cls + ' ad-dialog');

        // ---- Auftrag schicken ----
        /** Wer Macht über die ganze Domäne hat, braucht ein eigenes Recht. Das erklärt Bastion, statt nur „geht nicht“ zu sagen. */
        function refused(text) {
            const w = dialog('Dafür fehlt dir ein Recht');
            w.d.dataset.noDirty = '';
            w.content.append(notice('error', null, text), el('p', null, 'Wer so ein Konto ändern kann, kann alles in der Domäne. Deshalb hat dieses Recht nach dem Update nur der Vollzugriff.'));
            w.cancel.remove(); w.ok.textContent = 'Schließen'; w.ok.addEventListener('click', () => w.d.close());
        }
        const guarded = rows => {
            const hit = !can.admin && rows.find(r => r.admin);
            if (hit) refused(`„${hit.name}“ hat Macht über die ganze Domäne. Dafür fehlt dir das Recht „Geschützte Bereiche der Domäne: Admin-Konten ändern“.`);
            return !!hit;
        };
        async function send(op, ids, data = {}, { password, logoff, page } = {}) {
            const r = await (page ? window.bastionAdKit(page) : kit).post('Ad', { op, ids: ids.join(','), data: JSON.stringify(data), password, logoff: logoff ? 'true' : undefined });
            if (r.admin) { refused(r.message); return r; }
            const wrong = (r.items ?? []).filter(i => i.error);
            if (r.items?.length > 1 && wrong.length) window.bastionAlert(r.message, { title: r.items.length === wrong.length ? 'Das hat nicht geklappt' : `${r.items.length - wrong.length} von ${r.items.length} erledigt`, items: wrong.map(i => i.name ? `${i.name}: ${i.error}` : i.error) });
            else window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 12000);
            if (r.ok || (r.items ?? []).length > wrong.length) A.after();
            return r;
        }
        /** Fenster mit Knopf: Er sperrt sich, solange der Server arbeitet, und das Fenster geht nur zu, wenn es geklappt hat. */
        function submit(w, text, sign, run, cls = '') {
            const line = kit.errorLine();
            w.content.append(line);
            w.ok.className = 'button ' + cls; w.ok.type = 'submit'; w.ok.replaceChildren(icon(I[sign]), el('span', null, text));
            let busy = false;
            w.d.querySelector('form').addEventListener('submit', async () => {
                if (busy || w.ok.disabled) return;
                busy = true; kit.say(line, ''); w.ok.disabled = true; w.ok.lastChild.textContent = 'Wird geändert …';
                let r;
                try { r = await run(); } finally { busy = false; w.ok.disabled = false; w.ok.lastChild.textContent = text; }
                if (r === false) return;
                if (typeof r === 'string') kit.say(line, r); else if (r?.admin || r?.ok || (r?.items ?? []).some(i => !i.error)) w.d.close(); else kit.say(line, r?.message ?? 'Das hat nicht geklappt.');
            });
            return line;
        }

        // ---- Auswählen ----
        /** Objekte suchen und auswählen, z. B. Gruppen oder einen Vorgesetzten. Ergibt eine Liste oder null. */
        function choose({ title, kinds, many = true, ok = 'Übernehmen', text, skip = [] }) {
            return new Promise(done => {
                const w = dialog(title), picked = new Map(), results = el('ul', 'ad-pick'), chips = el('div', 'ad-chosen'), out = new Set(skip);
                w.d.dataset.noDirty = '';
                let turn = 0, timer = 0, result = null;
                const q = kit.finder('Name suchen …', () => { clearTimeout(timer); timer = setTimeout(find, 180); });
                function mark() {
                    chips.replaceChildren(...[...picked.values()].map(p => { const b = button('', 'secondary small', () => { picked.delete(p.id); mark(); for (const i of results.querySelectorAll('input')) i.checked = picked.has(i.value); }); b.append(raw('span', null, p.name), icon(I.x)); b.setAttribute('aria-label', `${p.name} entfernen`); return b; }));
                    chips.hidden = !many || !picked.size; w.ok.disabled = !picked.size;
                }
                async function find() {
                    const mine = ++turn;
                    let r;
                    try { r = await window.bastionDom.call(kit.url('AdPick', { q: q.input.value.trim(), kinds })); } catch (e) { r = { ok: false, message: e.message }; }
                    if (mine !== turn || !w.d.isConnected) return;
                    const hits = (r.ok ? r.data : []).filter(h => !out.has(h.id));
                    results.replaceChildren(...hits.map(h => {
                        const i = el('input'); i.type = many ? 'checkbox' : 'radio'; i.name = 'ad-pick'; i.value = h.id; i.checked = picked.has(h.id); i.dataset.noDraft = '';
                        i.addEventListener('change', () => { if (!many) picked.clear(); if (i.checked) picked.set(h.id, h); else picked.delete(h.id); mark(); });
                        const sub = [h.kind === 'group' ? h.type : h.user, h.path].filter(Boolean).join(' · ');
                        return el('li', null, el('label', null, i, name(h.kind, h.name, sub), h.admin && badge({ tone: 'info', text: 'Domänen-Admin' })));
                    }), ...hits.length ? [] : [el('li', 'muted', r.ok ? 'Nichts gefunden.' : r.message)]);
                }
                w.content.append(...text ? [el('p', null, text)] : [], q, chips, results);
                w.ok.textContent = ok; w.ok.type = 'submit';
                w.d.querySelector('form').addEventListener('submit', () => { if (!picked.size) return; result = [...picked.values()]; w.d.close(); });
                w.d.addEventListener('close', () => done(result));
                mark(); find(); q.input.focus();
            });
        }
        /** Ordnerbaum zum Auswählen. change(ordner) nach jeder Wahl. */
        function folders(value, change) {
            const t = kit.tree({ start: n => n.folder.parent < 0 || n.kids.some(k => k.sign === 'ou'), pick: n => { t.show(roots, n.id); change(n); } }), box = el('div', 'ad-tree ad-folders', t.box);
            const roots = kit.nest(A.info().folders, () => ({ count: 0, note: null }));
            t.show(roots, value);
            return { box, get value() { return t.selected; }, find: t.find };
        }
        function chooseFolder(title, value, ok = 'Übernehmen') {
            return new Promise(done => {
                const w = dialog(title); w.d.dataset.noDirty = '';
                let picked = null, result = null;
                const f = folders(value, n => { picked = n; w.ok.disabled = false; });
                w.content.append(f.box); w.ok.textContent = ok; w.ok.disabled = true;
                w.ok.addEventListener('click', () => { result = picked; w.d.close(); });
                w.d.addEventListener('close', () => done(result));
            });
        }

        // ---- Kennwort ----
        /** Feld für ein neues Kennwort. rule() liefert die Regel, names() was nicht darin vorkommen darf. */
        function secret(rule, names) {
            const i = input('', { type: 'password', max: 256 }), hint = el('small', 'muted'), eye = iconButton(I.eye, 'Verbergen', () => { i.type = i.type === 'password' ? 'text' : 'password'; show(); });
            i.autocomplete = 'new-password'; i.name = 'new-password'; i.dataset.noDraft = i.dataset.noDirty = i.dataset.secret = '';
            const show = () => { const open = i.type === 'text'; eye.dataset.tip = open ? 'Verbergen' : 'Anzeigen'; eye.setAttribute('aria-label', eye.dataset.tip); eye.classList.toggle('on', open); };
            const check = () => { const wrong = i.value ? weak(i.value, rule(), names()) : 'Bitte ein Kennwort eingeben.', r = rule(); hint.className = wrong ? 'ad-bad' : 'muted'; hint.textContent = wrong || (r?.complex === false ? `Erfüllt die Regel „${r.name || 'Regel der Domäne'}“.` : `Erfüllt die Regel „${r?.name || 'Regel der Domäne'}“: mindestens ${r?.minLength ?? 7} Zeichen, 3 Zeichenarten.`); return wrong; };
            const fresh = () => { i.value = invent(rule()?.minLength ?? 12); i.type = 'text'; show(); check(); };
            i.addEventListener('input', check);
            const box = el('div', 'field secret-field', el('span', null, 'Kennwort'), el('span', 'ad-pw', i, eye, iconButton(I.copy, 'Kopieren', () => copy(i.value, 'Kennwort kopiert.')), iconButton(I.again, 'Neu erzeugen', fresh)), hint);
            i.setAttribute('aria-label', 'Kennwort'); show(); fresh();
            return { box, input: i, check, get value() { return i.value; } };
        }
        async function password(row) {
            if (guarded([row])) return;
            const w = dialog('Kennwort zurücksetzen'), locked = kit.has(row, 'locked');
            let rule = A.info()?.rule;
            const p = secret(() => rule, () => [row.sam]), must = swatch('Bei der nächsten Anmeldung ändern', null, true), free = locked && swatch('Konto entsperren', 'Es ist gerade gesperrt', true);
            const phone = el('p', null, 'Neues Kennwort für ', raw('strong', null, row.name), row.sam ? raw('span', 'muted', ` (${row.sam})`) : null, '.');
            w.content.append(phone, p.box, el('div', 'ad-sws', must, free), notice('info', null, 'Notebooks unterwegs melden sich bis zur nächsten Verbindung mit der Domäne weiter mit dem alten Kennwort an. Bastion speichert das neue Kennwort nicht.'));
            submit(w, 'Zurücksetzen', 'key', () => p.check() || send('password', [row.id], { mustChange: must.input.checked, unlock: free ? free.input.checked : undefined }, { password: p.value }));
            const r = await kit.get('AdObject', { item: row.id });
            if (r?.ok) {
                const o = r.data;
                if (o.rule) { rule = o.rule; p.check(); }
                if (o.neverExpires && must.isConnected) { must.input.checked = false; must.input.disabled = true; must.hint ?? must.firstChild.append(el('span', 'muted fine', 'Das Kennwort dieses Kontos läuft nie ab. Beides zusammen geht nicht.')); }
            }
        }

        // ---- Einfache Aktionen ----
        const ids = rows => rows.map(r => r.id);
        const unlock = rows => guarded(rows) || send('unlock', ids(rows));
        async function mustChange(rows) {
            if (guarded(rows)) return;
            if (rows.length > 1 && !await window.bastionConfirm('Bei der nächsten Anmeldung müssen sie ein neues Kennwort wählen.', { title: `Kennwort von ${count(rows.length, 'Benutzer', 'Benutzern')} ändern lassen?`, ok: 'Ändern lassen', items: rows.map(r => r.name) })) return;
            send('mustchange', ids(rows));
        }
        async function enable(rows, on) {
            if (guarded(rows)) return;
            const what = rows.length === 1 ? `„${rows[0].name}“` : amount(rows), pcs = rows.some(r => r.kind === 'pc');
            if (!on && !await window.bastionConfirm(pcs ? 'An deaktivierten Computern kann sich niemand mehr an der Domäne anmelden.' : 'Mit einem deaktivierten Konto kann sich niemand mehr anmelden. Wer schon angemeldet ist, bleibt es bis zum Abmelden.', { title: rows.length === 1 ? `„${rows[0].name}“ deaktivieren?` : `${what} deaktivieren?`, ok: 'Deaktivieren', danger: true, items: rows.length > 1 ? rows.map(r => r.name) : [] })) return;
            send(on ? 'enable' : 'disable', ids(rows));
        }
        async function join(rows, group) {
            if (guarded(rows.filter(r => r.kind === 'group'))) return;
            const groups = group ? [group] : await choose({ title: rows.length === 1 ? `„${rows[0].name}“ in Gruppen aufnehmen` : `${amount(rows)} in Gruppen aufnehmen`, kinds: 'group', ok: 'Aufnehmen' });
            if (!groups || guarded(groups)) return;
            if (group && !await window.bastionConfirm(`„${rows[0].name}“ kommt in die Gruppe „${group.name}“.`, { title: 'In die Gruppe aufnehmen?', ok: 'Aufnehmen' })) return;
            send('join', ids(rows), { groups: ids(groups) });
        }
        async function rename(row) {
            if (guarded([row])) return;
            const w = dialog(`${Kind[row.kind]?.[0] ?? 'Objekt'} umbenennen`), n = input(row.name, { max: 64 }), info = A.info();
            n.name = 'name';
            const r = user(row) || row.kind === 'group' ? await kit.get('AdObject', { item: row.id }) : null, o = r?.data, extra = [];
            const [local, suffix] = (o?.upn ?? '').split('@'), upn = input(local, { max: 64 }), ends = select([...new Set([suffix, ...info.suffixes, info.domain].filter(Boolean))].map(s => [s, '@' + s]), suffix), sam = input(row.sam ?? '', { max: 256 }), show = input(o?.display ?? '', { max: 256 });
            upn.name = 'upn'; ends.name = 'suffix'; sam.name = 'sam'; show.name = 'display';
            if (user(row)) extra.push(field('Anzeigename', show), field('Anmeldename', el('span', 'ad-upn', upn, ends)), field('Anmeldename vor Windows 2000', sam));
            else if (row.kind === 'group') extra.push(field('Gruppenname vor Windows 2000', sam));
            // Wer den Namen ändert, meint fast immer auch den Anzeigenamen. Wer ihn selbst anfasst, behält seinen Text.
            let same = show.value === row.name;
            show.addEventListener('input', () => { same = false; });
            n.addEventListener('input', () => { if (same) show.value = n.value; });
            w.content.append(field('Name', n), ...extra, ...user(row) ? [notice('info', null, 'Mit einem neuen Anmeldenamen ändert sich auch, womit sich der Benutzer anmeldet. Der Ordner C:\\Users behält den alten Namen.')] : []);
            submit(w, 'Umbenennen', 'pen', () => {
                if (!n.value.trim()) return 'Bitte einen Namen eingeben.';
                const d = { name: n.value.trim() };
                if (extra.length) {
                    if (sam.value.trim() && sam.value.trim() !== row.sam) d.sam = sam.value.trim();
                    const full = upn.value.trim() ? `${upn.value.trim()}@${ends.value}` : '';
                    if (user(row) && full !== (o?.upn ?? '')) d.upn = full;
                    if (user(row) && show.value.trim() !== (o?.display ?? '')) d.fields = { displayName: show.value.trim() ? [show.value.trim()] : [] };
                }
                return send('rename', [row.id], d);
            });
            n.select();
        }
        function move(rows) {
            if (guarded(rows)) return;
            const w = dialog(rows.length === 1 ? `„${rows[0].name}“ verschieben` : `${amount(rows)} verschieben`), note = el('div');
            let to = null, turn = 0;
            const f = folders(rows[0].placeId, async n => {
                to = n; w.ok.disabled = rows.every(r => r.placeId === n.id) || rows.some(r => r.id === n.id);
                const mine = ++turn, r = await kit.ask('AdMove', { ids: ids(rows.slice(0, 200)).join(','), target: n.id });
                if (mine !== turn || !r?.ok) return;
                const { added, dropped } = r.data, names = l => l.map(x => `„${x}“`).join(', ');
                note.replaceChildren(...added.length || dropped.length ? [notice('warn', 'Dort gelten andere Gruppenrichtlinien.', [added.length ? `Neu dazu kommt: ${names(added)}.` : '', dropped.length ? `Weg fällt: ${names(dropped)}.` : ''].filter(Boolean).join(' '))] : []);
            });
            w.d.dataset.noDirty = '';
            w.content.append(el('p', null, 'Neuer Ordner für ', ...list(rows)), f.box, note);
            submit(w, 'Hierher verschieben', 'move', () => send('move', ids(rows), { target: to.id }));
            w.ok.disabled = true;
        }
        async function remove(rows) {
            if (guarded(rows)) return;
            const info = A.info(), back = info.bin ? `Es kommt in den Papierkorb und lässt sich ${info.days ?? 180} Tage lang wiederherstellen.` : 'Der Papierkorb der Domäne ist aus. Was du hier löschst, ist endgültig weg.';
            if (rows.length === 1 && folder(rows[0])) {
                const row = rows[0], r = await kit.get('AdObject', { item: row.id });
                if (!r) return;
                if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
                const inside = r.data.content ?? [], total = inside.reduce((n, c) => n + c.count, 0), text = inside.map(c => count(c.count, ...(Kind[c.kind] ?? ['Objekt', 'Objekte']))).join(', ');
                const w = dialog(`Ordner „${row.name}“ löschen?`), n = input('', { max: 64 });
                n.name = 'confirm'; n.dataset.noDraft = '';
                w.d.dataset.noDirty = '';
                w.content.append(total ? notice('error', 'Damit löschst du auch alles darin:', `${text}.`, ' ', info.bin ? `Sie kommen in den Papierkorb und lassen sich ${info.days ?? 180} Tage lang wiederherstellen.` : 'Der Papierkorb der Domäne ist aus. Was du hier löschst, ist endgültig weg.') : el('p', null, `Der Ordner ist leer. ${back}`),
                    el('p', 'muted', 'Ist der Ordner gegen versehentliches Löschen geschützt, hebt Bastion den Schutz dafür auf.'), field('Zum Bestätigen den Namen eintippen', n));
                submit(w, total ? `Ordner und ${count(total, 'Objekt', 'Objekte')} löschen` : 'Ordner löschen', 'bin', () => send('delete', [row.id], { expect: total }), 'danger');
                w.ok.disabled = true;
                n.addEventListener('input', () => { w.ok.disabled = n.value.trim() !== row.name; });
                n.focus();
                return;
            }
            if (rows.some(folder)) { window.bastionToast('Ordner lassen sich nur einzeln löschen.', 'error'); return; }
            const what = rows.length === 1 ? `„${rows[0].name}“` : amount(rows), text = [rows.some(r => r.kind === 'group') ? 'Mit einer Gruppe verlieren ihre Mitglieder alle Rechte, die sie darüber hatten.' : '', rows.length === 1 ? back : info.bin ? `Alles kommt in den Papierkorb und lässt sich ${info.days ?? 180} Tage lang wiederherstellen.` : back].filter(Boolean).join('\n\n');
            if (await window.bastionConfirm(text, { title: rows.length === 1 ? `„${rows[0].name}“ löschen?` : `${what} löschen?`, ok: 'Löschen', danger: true, items: rows.length > 1 ? rows.map(r => r.name) : [] })) send('delete', ids(rows));
        }

        // ---- Ausscheiden ----
        async function leave(row) {
            if (guarded([row])) return;
            const r = await kit.get('AdObject', { item: row.id });
            if (!r?.ok) { if (r) window.bastionToast(r.message, 'error'); return; }
            const o = r.data, groups = o.groups.filter(g => g.direct && !g.primary), w = dialog(`„${row.name}“ ausscheiden lassen`), all = A.info().folders;
            let to = all.find(f => f.kind === 'ou' && /ausgeschieden|ehemalig|deaktiviert|inaktiv|former|leaver|disabled/i.test(f.name) && f.id !== row.placeId) ?? null;
            const off = swatch('Konto deaktivieren', null, true), mix = swatch('Kennwort durch ein zufälliges ersetzen', 'Niemand kennt es, auch Bastion nicht', true), out = swatch('Aus allen Gruppen entfernen', groups.length ? `${count(groups.length, 'Gruppe', 'Gruppen')}, sie stehen danach im Protokoll` : 'Es ist in keiner Gruppe', groups.length > 0);
            const place = swatch(to ? `In den Ordner „${to.name}“ verschieben` : 'In einen anderen Ordner verschieben', to ? null : 'Noch kein Ordner gewählt', !!to), other = button('Anderer Ordner …', 'secondary small', async () => { const f = await chooseFolder('Wohin verschieben?', to?.id ?? row.placeId); if (!f) return; to = f; place.querySelector('strong').textContent = `In den Ordner „${f.name}“ verschieben`; place.hint?.remove(); place.input.checked = true; });
            const where = o.online.map(d => d.name).join(', '), logoff = can.logoff && swatch('An allen Geräten abmelden', where ? `Gerade angemeldet an ${where}` : 'Gerade ist der Benutzer nirgends angemeldet', false);
            if (logoff && !where) logoff.input.disabled = true;
            const today = new Date().toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }), note = input(`Ausgeschieden zum ${today}`, { max: 1000 });
            note.name = 'note';
            w.content.append(el('p', null, 'Bastion erledigt das in einem Schritt. Was nicht passen soll, schaltest du ab.'), el('div', 'ad-sws', off, mix, out, place, logoff), el('div', 'ad-more', other), field('Notiz (steht in der Beschreibung)', note));
            submit(w, 'Ausscheiden lassen', 'exit', () => {
                if (place.input.checked && !to) return 'Bitte erst einen Ordner wählen oder das Verschieben ausschalten.';
                const d = { enabled: off.input.checked ? false : undefined, scramble: mix.input.checked, quitAll: out.input.checked, target: place.input.checked ? to.id : undefined, note: note.value.trim() || undefined };
                if (d.enabled === undefined && !d.scramble && !d.quitAll && !d.target && !logoff?.input?.checked) return 'Es ist alles ausgeschaltet.';
                return send('leave', [row.id], d, { logoff: logoff?.input?.checked });
            }, 'danger');
        }

        // ---- Anlegen ----
        const ascii = s => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').normalize('NFD').replace(/[^a-z0-9._-]/g, '');
        /** Anlegen in einem Ordner. like = vorhandener Benutzer, von dem Gruppen und Angaben kommen. */
        function create(kind, target, like) {
            const info = A.info(), w = dialog({ user: 'Neuer Benutzer', group: 'Neue Gruppe', pc: 'Neuer Computer', mail: 'Neuer Kontakt', ou: 'Neue Organisationseinheit' }[kind]);
            const place = el('p', null, 'In ', raw('strong', null, target.name)), change = button('Anderer Ordner …', 'link-button', async () => { const f = await chooseFolder('Wo anlegen?', target.id); if (f) { target = f; place.querySelector('strong').textContent = f.name; } });
            change.className = 'link-button'; place.append(' · ', change);
            const f = (n, o = {}) => { const i = input(o.value ?? '', { max: 256, ...o }); i.name = n; return i; }, wide = x => { x.classList.add('w2'); return x; };
            const text = i => i.value.trim() ? [i.value.trim()] : undefined, some = o => Object.fromEntries(Object.entries(o).filter(([, v]) => v));
            if (kind === 'user') {
                const first = f('first'), last = f('last'), login = f('login', { max: 64 }), ends = select([...new Set([info.domain, ...info.suffixes].filter(Boolean))].map(s => [s, '@' + s]), info.domain), free = el('small', 'muted', 'Vorschlag aus Vor- und Nachname.');
                ends.name = 'suffix';
                let typed = false, timer = 0, model = null;
                const p = secret(() => info.rule, () => [login.value, first.value, last.value]), must = swatch('Bei der nächsten Anmeldung ändern', null, true), on = swatch('Konto ist aktiv', null, true);
                const sam = () => login.value.trim().slice(0, 20);
                async function look() {
                    if (!login.value.trim()) { free.className = 'muted'; free.textContent = 'Vorschlag aus Vor- und Nachname.'; return; }
                    const at = login.value, r = await kit.ask('AdFree', { sam: sam(), upn: `${at.trim()}@${ends.value}` });
                    if (at !== login.value || !r?.ok) return;
                    const ok = r.data.sam && r.data.upn; free.className = ok ? 'muted' : 'ad-bad'; free.textContent = ok ? sam().length < at.trim().length ? `Noch frei. Vor Windows 2000 gilt die kurze Form „${sam()}“.` : 'Noch frei.' : 'Diesen Anmeldenamen gibt es schon.';
                }
                const plan = () => { clearTimeout(timer); timer = setTimeout(look, 250); };
                for (const i of [first, last]) i.addEventListener('input', () => { if (!typed) login.value = [ascii(first.value), ascii(last.value)].filter(Boolean).join('.'); plan(); p.check(); });
                login.addEventListener('input', () => { typed = true; plan(); }); ends.addEventListener('change', look);
                const whom = el('span', 'ad-like'), hint = el('small', 'muted', 'Übernimmt Gruppen, Abteilung, Büro und Anmeldeskript von einem vorhandenen Benutzer.');
                async function take(u) {
                    model = null; whom.replaceChildren(u ? raw('strong', null, u.name) : el('span', 'muted', 'Niemandem'), button(u ? 'Ändern …' : 'Auswählen …', 'secondary small', async () => { const [x] = await choose({ title: 'Wie bei welchem Benutzer?', kinds: 'user', many: false }) ?? []; if (x) take(x); }), ...u ? [iconButton(I.x, 'Doch niemandem', () => take(null))] : []);
                    if (!u) { hint.textContent = 'Übernimmt Gruppen, Abteilung, Büro und Anmeldeskript von einem vorhandenen Benutzer.'; return; }
                    hint.textContent = 'Lade …';
                    const [o, d] = await Promise.all([kit.get('AdObject', { item: u.id }), kit.ask('AdDetail', { item: u.id })]);
                    if (!o?.ok) { hint.textContent = o?.message ?? 'Das ließ sich nicht laden.'; return; }
                    const all = o.data.groups.filter(g => g.direct && !g.primary), groups = can.join ? all.filter(g => can.admin || !g.admin) : [], values = new Map((d?.data?.attributes ?? []).map(a => [a.name.toLowerCase(), a.values]));
                    const own = o.data.row.sam ?? '', swap = v => own ? v.replaceAll(new RegExp(own.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi'), sam()) : v;
                    model = { groups, fields: () => some(Object.fromEntries(['department', 'company', 'title', 'physicalDeliveryOfficeName', 'scriptPath', 'profilePath', 'homeDrive', 'homeDirectory', 'streetAddress', 'postalCode', 'l', 'st'].map(k => [k, values.get(k.toLowerCase())?.[0]]).filter(([, v]) => v).map(([k, v]) => [k, [swap(v)]]))) };
                    hint.replaceChildren(groups.length === 0 ? 'Er ist in keiner Gruppe.' : groups.length === 1 ? 'Übernimmt 1 Gruppe: ' : `Übernimmt ${groups.length} Gruppen: `, ...groups.length ? [raw('span', null, groups.map(g => g.name).join(', '))] : [], ...all.length > groups.length ? [can.join ? ' Ohne die Admin-Gruppen, dafür fehlt dir das Recht.' : ' Ohne die Gruppen, dafür fehlt dir das Recht.'] : []);
                }
                w.content.append(place, el('div', 'ad-form', field('Vorname', first), field('Nachname', last), el('label', 'field', el('span', null, 'Anmeldename'), login, free), field('Endung', ends), wide(el('div', 'field', el('span', null, 'Wie bei (Gruppen, Abteilung, Profil)'), whom, hint)), wide(p.box)), el('div', 'ad-sws', must, on));
                submit(w, 'Anlegen', 'plus', () => {
                    const full = [first.value.trim(), last.value.trim()].filter(Boolean).join(' ');
                    if (!full) return 'Bitte einen Namen eingeben.';
                    if (!login.value.trim()) return 'Bitte einen Anmeldenamen eingeben.';
                    return p.check() || send('create', [], { kind, target: target.id, name: full, sam: sam(), upn: `${login.value.trim()}@${ends.value}`, enabled: on.input.checked, mustChange: must.input.checked, groups: model?.groups.map(g => g.id), fields: { displayName: [full], ...some({ givenName: text(first), sn: text(last) }), ...model?.fields() } }, { password: p.value });
                });
                take(like ?? null); first.focus();
                return;
            }
            const n = f('name', { max: kind === 'pc' ? 15 : 64 }), about = f('about', { max: 1000 });
            const main = [field({ group: 'Name der Gruppe', pc: 'Name des Computers', mail: 'Name', ou: 'Name' }[kind], n)];
            let more = () => ({}), extra = {};
            if (kind === 'group') {
                const scope = select([['global', 'Global'], ['local', 'Lokal in der Domäne'], ['universal', 'Universal']], 'global'), type = select([['', 'Sicherheitsgruppe'], ['1', 'Verteilergruppe']], ''), mail = f('mail', { type: 'email' });
                scope.name = 'scope'; type.name = 'type';
                main.push(field('Art', type, 'Rechte vergeben geht nur mit einer Sicherheitsgruppe.'), field('Bereich', scope, 'Global für Benutzer, lokal für Rechte an Freigaben.'), field('E-Mail', mail));
                more = () => ({ sam: n.value.trim(), scope: scope.value, distribution: type.value === '1' }); extra = { mail };
            } else if (kind === 'pc') { more = () => ({ name: n.value.trim().toUpperCase(), sam: n.value.trim().toUpperCase() + '$' }); w.content.append(notice('info', null, 'Damit legst du nur das Konto an. Der Computer tritt der Domäne danach von sich aus bei, oder jemand verbindet ihn in Windows.')); }
            else if (kind === 'mail') { const first = f('first'), last = f('last'), mail = f('mail', { type: 'email' }), phone = f('phone'); main.push(field('E-Mail', mail), field('Vorname', first), field('Nachname', last), field('Rufnummer', phone)); extra = { mail, givenName: first, sn: last, telephoneNumber: phone }; }
            const guard = kind === 'ou' && swatch('Gegen versehentliches Löschen schützen', null, true);
            w.content.prepend(place);
            w.content.append(el('div', 'ad-form', ...main, wide(field('Beschreibung', about))), ...guard ? [el('div', 'ad-sws', guard)] : []);
            submit(w, 'Anlegen', 'plus', () => !n.value.trim() ? 'Bitte einen Namen eingeben.' : send('create', [], { kind, target: target.id, name: n.value.trim(), protected: guard ? guard.input.checked : undefined, fields: some({ description: text(about), ...Object.fromEntries(Object.entries(extra).map(([k, i]) => [k, text(i)])) }), ...more() }));
            n.focus();
        }

        return { user, folder, account, amount, count, Kind, list, dialog, send, submit, choose, chooseFolder, folders, guarded, refused, password, unlock, mustChange, enable, join, rename, move, remove, leave, create };
    };
})();
