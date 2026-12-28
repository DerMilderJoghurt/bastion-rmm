// Bastion RMM – Aktionen in den Bereichen am Gerät und im Inventar (ab 0.71.0): Freigaben, Drucker und was sonst noch dazukommt.
// Ein Bereich meldet sich mit bastionAreas.add('sys.xyz', { create, bulk, row }) an, system.js und infrastructure.js fragen ihn dann:
//   ctx = { id, name, platform, online, computer, can(op), done(state, at) }
//   row(row, ctx) → [{ key, label, danger, run }]     create(ctx) → { label, run } oder null
//   more(row, Gerät) → Promise mit weiteren Blöcken für das Fenster mit den Einzelheiten, z. B. das Protokoll einer Sicherung
//   live(ctx) → Promise, läuft vor „Live abfragen“, wenn der Bereich noch etwas anderes braucht
//   bulk(ctx) → { one, many, verb, text(rows), name(row), locked(row), send(row) → Antwort } für mehrere auf einmal
(() => {
    'use strict';
    const { el, button, iconButton, call, field, check, input, select } = window.bastionDom;
    const areas = {}, Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3';
    const toast = (text, kind) => window.bastionToast(text, kind);
    const notice = (cls, ...kids) => el('div', 'notice ' + cls, ...kids);

    /** Auftrag an das Gerät. Mit quiet meldet sich nur die Seite selbst. */
    async function send(ctx, area, op, data = {}, { quiet = false } = {}) {
        let r;
        try { r = await call(`/devices/${ctx.id}?handler=SystemAct`, { area, op, data: JSON.stringify(data) }); } catch (e) { r = { ok: false, message: e.message }; }
        if (!quiet && (r.message || !r.ok)) toast(r.message, r.ok ? r.queued ? 'info' : 'ok' : 'error');
        if (r.ok && r.state) ctx.done?.(r.state, r.at);
        return r;
    }
    /**
     * Fragt das Gerät, während das Fenster w schon offen ist (ab 0.108.0): Unten steht so lange, worauf es wartet, und der Knopf zum Speichern ist gesperrt.
     * Kommt keine Antwort, steht dort der Grund mit „Erneut versuchen“. Ergibt null, wenn das Fenster inzwischen zu ist.
     */
    async function read(w, ctx, area, op, data, text = 'Angaben werden vom Gerät gelesen …') {
        w.ok.disabled = true;
        for (; ;) {
            const line = el('p', 'area-wait muted fine', el('span', 'connect-spinner'), el('span', null, text));
            line.setAttribute('role', 'status');
            w.content.append(line);
            const r = await send(ctx, area, op, data, { quiet: true });
            line.remove();
            if (!w.d.isConnected) return null;
            if (r.ok) { w.ok.disabled = false; return r.data; }
            await new Promise(again => { const box = notice('error-box area-wait', el('span', null, r.message), button('Erneut versuchen', 'secondary small', () => { box.remove(); again(); })); w.content.append(box); });
        }
    }
    /** Der Knopf im Fenster schickt den Auftrag und lässt das Fenster offen, wenn er nicht klappt. */
    function submit(w, ctx, area, op, data) {
        w.ok.addEventListener('click', async () => {
            const values = data();
            if (!values) return;
            const text = w.ok.textContent;
            w.ok.disabled = true; w.ok.textContent = 'Wird ausgeführt …';
            const r = await send(ctx, area, op, values);
            w.ok.disabled = false; w.ok.textContent = text;
            if (r.ok) w.d.close();
        });
    }
    /** Höchstens fünf Geräte gleichzeitig, danach eine Meldung für alle. */
    async function each(targets, area, order, step) {
        const queue = [...targets], failed = [];
        let good = 0, waiting = 0, n = 0;
        await Promise.all(Array.from({ length: 5 }, async () => {
            for (let t; t = queue.shift();) {
                const r = await send({ ...t.ctx, done: null }, area, 'save', order, { quiet: true });
                if (!r.ok) failed.push(`${t.ctx.name}: ${r.message}`); else if (r.queued) waiting++; else good++;
                step(++n);
            }
        }));
        const said = [good && `${good} ${good === 1 ? 'Gerät' : 'Geräte'} geändert`, waiting && `${waiting} vorgemerkt`].filter(Boolean).join(', ');
        if (said) window.bastionToast(said + '.', 'ok');
        if (failed.length) window.bastionToast(failed.slice(0, 5).join('\n') + (failed.length > 5 ? `\nund ${failed.length - 5} weitere` : ''), 'error', 12000);
    }
    const later = ctx => ctx.online ? null : notice('info-box', `${ctx.name} ist offline. Bastion merkt die Änderung vor und führt sie aus, sobald das Gerät wieder da ist.`);
    const confirmAnd = (ctx, area, op, text, options, data) => async () => { if (await window.bastionConfirm(text, options)) await send(ctx, area, op, data); };

    // ---------------- Werte aus der Beschreibung eines Bereichs (SystemAreas) ----------------
    const size = n => { const u = ['Byte', 'KB', 'MB', 'GB', 'TB']; let i = 0; while (n >= 1024 && i < 4) { n /= 1024; i++; } return `${n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: i < 2 || n >= 100 ? 0 : 1 })} ${u[i]}`; };
    const when = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }), day = v => new Date(v).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const format = (type, v) => v === undefined || v === null || v === '' ? '' : type === 'bytes' ? size(Number(v)) : type === 'rate' ? `${size(Number(v))}/s` : type === 'date' ? when(v) : type === 'day' ? day(v) : typeof v === 'number' ? v.toLocaleString(bastionLang.numbers) : String(v);
    /** Zelle einer Tabelle. Mehrere Zeilen stehen untereinander, höchstens drei, der Rest steht in den Einzelheiten. */
    function cell(c, row) {
        const v = format(c.type, row[c.key]), say = c.type === 'mono' || c.type === 'raw' ? t => t : bastionSay, td = el('td', !v ? 'muted' : c.type === 'mono' ? 'mono fine area-text' : c.type === 'num' || c.type === 'bytes' ? 'num' : c.type === 'date' || c.type === 'day' ? 'nowrap' : 'area-text');
        if (!v) td.append('—');
        else if (c.type === 'badge') td.append(el('span', 'badge ' + (v.length < 30 ? 'nowrap ' : '') + (row.tone || ''), say(v)));
        else if (c.type === 'lines') { const all = v.split('\n'); td.dataset.filter = all.map(say).join('\n'); td.append(...all.slice(0, 3).map(l => el('span', 'line-row', say(l))), ...(all.length > 3 ? [el('span', 'muted fine line-row', `und ${all.length - 3} weitere`)] : [])); }
        else td.append(say(v));
        return td;
    }
    const facts = (columns, row) => columns.filter(c => c.type !== 'hidden').map(c => ({ name: c.title, value: format(c.type, row[c.key]), mono: c.type === 'mono', badge: c.type === 'badge' ? row.tone || 'plain' : '' })).filter(f => f.value);

    /** Einzelheiten zu einer Zeile. Manche Bereiche holen dafür mehr, als in der Liste steht. */
    const blocks = async (kind, columns, row, device) => [{ title: '', facts: facts(columns, row) }, ...await areas[kind]?.more?.(row, device) ?? []];

    window.bastionAreas = {
        blocks, format, cell, facts, size,
        add(kind, def) { areas[kind] = def; },
        find: kind => areas[kind],
        row: (kind, row, ctx) => areas[kind]?.row?.(row, ctx) ?? [],
        create: (kind, ctx) => areas[kind]?.create?.(ctx) ?? null,
        bulk: (kind, ctx) => areas[kind]?.bulk?.(ctx) ?? null,
        send, read, submit, later, notice, confirmAnd, each,
    };

    // ---------------- Freigaben ----------------
    const Shares = 'sys.shares';
    const RightText = { read: 'Lesen', change: 'Ändern', full: 'Vollzugriff', special: 'Besondere Rechte' };
    const builtIn = (s, windows) => windows ? /^([a-z]|admin|ipc|print|fax)\$$/i.test(s.name) || /^(sysvol|netlogon)$/i.test(s.name) : /^(global|homes|printers|print\$|ipc\$|sysvol|netlogon)$/i.test(s.name);
    const shareLocked = (s, ctx) => builtIn(s, ctx.platform === 'windows') || !!s.type && s.type !== 'SMB';

    async function shareDialog(ctx, old) {
        const windows = ctx.platform === 'windows', mac = ctx.platform === 'macos';
        const w = window.bastionDialog(old ? `Freigabe „${old.name}“ bearbeiten` : `Neue Freigabe auf ${ctx.name}`, 'wide share-dialog');
        const path = input(old?.path, { mono: true, max: 1000, placeholder: windows ? 'D:\\Daten\\Projekte' : '/srv/daten' }), name = input(old?.name, { max: 80 }), text = input(old?.description, { max: 256 });
        const browse = button('Durchsuchen …', 'secondary', pickFolder), info = el('div', 'share-info'), rightsBox = el('div', 'share-rights');
        const plain = n => windows && /\$$/.test(n) ? n.slice(0, -1) : n;
        const hidden = check('Versteckt', old?.hidden, null, 'Taucht nicht in der Liste des Geräts auf. Wer den Namen kennt, kommt trotzdem darauf.');
        const create = check('Ordner anlegen, es gibt ihn noch nicht', true);
        const open = check('Freigabe selbst auf „Jeder: Vollzugriff“', !old, null, 'So gelten nur die Rechte am Ordner unten. Sonst zählt immer die strengere von beiden Stellen.');
        const inherit = check('Rechte vom übergeordneten Ordner übernehmen', true, on => { if (!on) rights = rights.map(r => ({ ...r, inherited: false })); draw(); });
        let detail = null, rights = [], touched = false, named = !!old, asked = 0, before = '';
        if (old) { path.readOnly = true; browse.hidden = true; }
        create.hidden = true;
        const same = () => JSON.stringify([inherit.input.checked, rights.filter(r => !r.inherited)]);

        function pickFolder() {
            window.bastionFolder({
                devices: [{ id: ctx.id, name: ctx.name, platform: ctx.platform }], start: path.value, title: `Ordner auf ${ctx.name} auswählen`,
                list: async (id, to) => { const r = await call(`/devices/${id}?handler=Folders`, { path: to }).catch(e => ({ ok: false, message: e.message })); return { ok: r.ok, message: r.message, list: r.data }; },
                pick(p) { path.value = p; suggest(); inspect(); },
            });
        }
        function suggest() { if (!named) name.value = path.value.replace(/[\\/]+$/, '').split(/[\\/]/).pop().replace(/[^\p{L}\p{N} ._-]/gu, '').slice(0, 80); }
        async function inspect() {
            if (!ctx.online || !path.value.trim() && !old) return;
            const mine = ++asked;
            rightsBox.replaceChildren(el('p', 'muted fine', 'Rechte werden gelesen …'));
            const r = await send(ctx, Shares, 'inspect', { name: old?.name ?? null, path: path.value.trim() || null }, { quiet: true });
            if (mine !== asked || !w.d.isConnected) return;
            if (!r.ok) { rightsBox.replaceChildren(notice('error-box', r.message)); detail = null; w.ok.disabled = !!old; return; }
            detail = r.data; rights = detail.rights.map(x => ({ ...x })); touched = false;
            // Ohne Angabe nimmt Samba alle Benutzer. Eine neue Freigabe soll nicht von selbst für alle offen sein.
            inherit.input.checked = detail.inherit || !detail.exists;
            if (old) open.input.checked = detail.open;
            before = same();
            w.ok.disabled = !!detail.locked;
            draw();
        }
        const accounts = () => (detail?.accounts || []).filter(a => !rights.some(r => r.id === a.id && !r.inherited));
        function draw() {
            if (!detail) return;
            create.hidden = detail.exists || !!old;
            info.replaceChildren(...[detail.locked && notice('error-box', detail.locked), !detail.exists && old && notice('warn-box', 'Den Ordner gibt es auf dem Gerät nicht mehr.'), detail.risk && notice('warn-box', el('strong', null, 'Achtung: '), detail.risk)].filter(Boolean));
            const rows = el('div', 'share-list'), canRights = !detail.noRights && !mac && ctx.can('rights');
            const broad = rights.filter(r => r.everyone && !r.fixed && !r.deny);
            for (const r of rights) {
                const level = r.fixed || r.inherited || r.rights === 'special' || !canRights ? el('span', 'muted', (r.deny ? 'Verweigert: ' : '') + (RightText[r.rights] || r.rights)) : select(Object.entries(RightText).filter(([k]) => k !== 'special' && (windows || k !== 'full')), r.rights);
                if (level.matches('select')) level.addEventListener('change', () => { r.rights = level.value; touched = true; });
                const where = r.fixed ? 'bleibt immer' : r.inherited ? 'vom übergeordneten Ordner' : r.kind === 'group' ? 'Gruppe' : '';
                rows.append(el('div', 'share-right' + (r.fixed || r.inherited ? ' off' : ''), el('span', 'share-who', r.name, where && el('small', 'muted', where)), r.everyone && !r.fixed && el('span', 'badge warn', 'Sehr viele'), level,
                    canRights && !r.fixed && !r.inherited ? iconButton(Trash, `${r.name} entfernen`, () => { rights = rights.filter(x => x !== r); touched = true; draw(); }, 'small danger') : el('span', 'share-gap')));
            }
            if (!rights.length) rows.append(el('p', 'muted fine', 'Noch niemand eingetragen.'));
            const add = input('', { placeholder: windows ? 'Benutzer oder Gruppe suchen, auch FIRMA\\Name' : 'Benutzer oder Gruppe suchen', label: 'Benutzer oder Gruppe hinzufügen', max: 256 });
            add.dataset.noDirty = '';
            window.bastionSuggest(add, {
                items: q => { const list = accounts().filter(a => q.split(/\s+/).every(p => `${a.name}`.toLowerCase().includes(p))).map(a => ({ label: a.name, hint: a.kind === 'group' ? 'Gruppe' : 'Benutzer', value: a })); return q && windows && !list.some(a => a.label.toLowerCase() === q) ? [...list, { label: `„${add.value.trim()}“ eintragen`, hint: 'Konto aus Domäne oder Entra, das Gerät sucht es beim Speichern', value: { id: '', name: add.value.trim(), kind: 'user' } }] : list; },
                pick(a) { rights.push({ id: a.id, name: a.name, kind: a.kind, rights: 'read', inherited: false, everyone: !!a.everyone, fixed: false, deny: false }); touched = true; draw(); rightsBox.querySelector('input[type=text]')?.focus(); },
            });
            rightsBox.replaceChildren(...[
                detail.shareRights && el('div', null, open, !open.input.checked && old && el('p', 'muted fine share-now', 'Zurzeit an der Freigabe: ' + (detail.shareRights.map(r => `${r.name} ${RightText[r.rights]}`).join(', ') || 'niemand'))),
                el('h3', 'share-title', windows ? 'Rechte am Ordner (NTFS)' : 'Wer darf zugreifen'),
                detail.noRights && notice('info-box', detail.noRights),
                windows && canRights && inherit,
                rows,
                canRights && add,
                broad.length && canRights && notice('warn-box share-broad', el('span', null, `${broad.map(r => `„${r.name}“`).join(', ')} ${broad.length === 1 ? 'hat' : 'haben'} noch Zugriff. Damit kommen sehr viele Benutzer an den Ordner, auch wenn du nur einzelne einträgst.`),
                    button('Entfernen', 'danger small', () => { if (broad.some(r => r.inherited)) { inherit.input.checked = false; rights = rights.map(r => ({ ...r, inherited: false })); } rights = rights.filter(r => !r.everyone || r.fixed || r.deny); touched = true; draw(); })),
                detail.hint && el('p', 'muted fine', detail.hint),
            ].filter(Boolean));
        }
        path.addEventListener('change', () => { suggest(); inspect(); });
        name.addEventListener('input', () => { named = true; });
        w.content.append(...[later(ctx), el('div', 'field', el('span', null, 'Ordner'), el('div', 'share-path', path, ctx.online && browse)), create, info, field('Name der Freigabe', name), field('Beschreibung', text), !mac && hidden,
            ctx.online ? rightsBox : el('p', 'muted fine', 'Die Rechte lassen sich nur bearbeiten, solange das Gerät online ist. Sie bleiben, wie sie sind.')].filter(Boolean));
        w.ok.textContent = old ? 'Speichern' : 'Freigeben';
        submit(w, ctx, Shares, 'save', () => {
            const n = plain(name.value.trim());
            if (!path.value.trim() || !n) { toast(path.value.trim() ? 'Der Name fehlt.' : 'Der Ordner fehlt.', 'error'); return null; }
            const changed = detail && !detail.noRights && !mac && ctx.can('rights') && (touched || same() !== before);
            return {
                old: old?.name ?? null, name: windows && hidden.input.checked ? n + '$' : windows ? n : name.value.trim(), path: path.value.trim(), description: text.value.trim(), hidden: hidden.input.checked,
                create: !create.hidden && create.input.checked, open: !!detail?.shareRights && open.input.checked || !old && windows, inherit: inherit.input.checked, rights: changed ? rights : null,
            };
        });
        if (old) inspect(); else if (!ctx.online) rightsBox.remove(); else { rightsBox.append(el('p', 'muted fine', 'Nach der Wahl des Ordners stehen hier die Rechte.')); path.focus(); }
    }
    async function shareBackups(ctx) {
        const w = window.bastionDialog(`Sicherungen auf ${ctx.name}`, 'wide'); w.ok.remove(); w.cancel.textContent = 'Schließen';
        w.d.dataset.noDraft = '';
        w.content.append(el('p', 'muted', 'Vor jeder Änderung an Rechten und vor dem Entfernen einer Freigabe hebt der Agent den alten Stand auf dem Gerät auf.'));
        const list = await read(w, ctx, Shares, 'backups', {}, 'Sicherungen werden vom Gerät gelesen …');
        if (!list) return;
        if (!list.length) w.content.append(el('p', 'muted', 'Noch keine Sicherung.'));
        const rows = el('div', 'share-list');
        for (const b of list) rows.append(el('div', 'share-right', el('span', 'share-who', b.what === 'share' ? `Freigabe „${b.name}“` : `Rechte${b.name ? ` von „${b.name}“` : ''}`, el('small', 'muted mono', b.path), el('small', 'muted', `${new Date(b.utc).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' })} · ${b.by}`)),
            button('Wiederherstellen', 'secondary small', async () => {
                if (!await window.bastionConfirm(b.what === 'share' ? `Freigabe „${b.name}“ mit dem Ordner ${b.path} wieder anlegen?` : `Die Rechte von ${b.path} auf den Stand vom ${new Date(b.utc).toLocaleString(bastionLang.dates)} zurücksetzen? Der jetzige Stand wird vorher gesichert.`, { ok: 'Wiederherstellen' })) return;
                if ((await send(ctx, Shares, 'restore', { id: b.id, name: b.name || b.path })).ok) w.d.close();
            })));
        w.content.append(rows);
    }
    const shareGone = 'Der Ordner und alle Dateien darin bleiben liegen. Wer gerade über das Netzwerk darin arbeitet, verliert den Zugriff.';
    window.bastionAreas.add(Shares, {
        create: ctx => ctx.can('save') ? { label: 'Neue Freigabe …', run: () => shareDialog(ctx, null) } : null,
        extra: ctx => ctx.can('restore') && ctx.online ? [{ label: 'Sicherungen …', run: () => shareBackups(ctx) }] : [],
        row: (s, ctx) => shareLocked(s, ctx) ? [] : [
            ctx.can('save') && { key: 'edit', label: 'Bearbeiten …', run: () => shareDialog(ctx, s) },
            ctx.can('delete') && { key: 'delete', label: 'Freigabe entfernen …', danger: true, run: confirmAnd(ctx, Shares, 'delete', `Freigabe „${s.name}“ auf ${ctx.name} entfernen? ${shareGone}`, { ok: 'Entfernen', danger: true, items: [`${s.name}: ${s.path || ''}`] }, { name: s.name, path: s.path }) },
        ].filter(Boolean),
        bulk: ctx => ctx.can('delete') ? { one: 'Freigabe', many: 'Freigaben', take: true, text: () => shareGone, name: s => s.name, locked: s => shareLocked(s, ctx), send: s => send(ctx, Shares, 'delete', { name: s.name, path: s.path }, { quiet: true }) } : null,
    });

    // ---------------- Drucker ----------------
    const Printers = 'sys.printers';
    /** Öffnet sofort mit dem Stand aus dem Inventar. Treiber und der aktuelle Stand kommen vom Gerät nach, was schon jemand eingetippt hat, bleibt dabei stehen. */
    async function printerDialog(ctx, p) {
        const windows = ctx.platform === 'windows', w = window.bastionDialog(`Drucker „${p.name}“ bearbeiten`, 'wide');
        const shareOf = x => x.shareName || x.name.replace(/[^\p{L}\p{N} ._-]/gu, '').slice(0, 80);
        const name = input(p.name, { max: 220 }), share = input(shareOf(p), { max: 80 }), place = input(p.location, { max: 255 }), note = input(p.comment, { max: 255 }), address = input(p.address, { mono: true, max: 253, placeholder: '192.0.2.40' });
        const shareField = field('Freigabename', share), shared = check('Freigegeben', p.shared, () => sync(), windows ? 'Andere Geräte im Netzwerk können ihn dann verbinden.' : 'Andere Geräte im Netzwerk sehen ihn dann über CUPS.');
        const sync = () => { shareField.hidden = !shared.input.checked || !windows; };
        const addressField = others => field('IP-Adresse oder Name im Netz', address, windows ? `Bastion legt dafür einen neuen TCP/IP-Anschluss an und hängt den Drucker um.${others.length ? ` ${others.map(o => `„${o}“`).join(', ')} ${others.length === 1 ? 'bleibt' : 'bleiben'} am alten Anschluss.` : ' Den alten Anschluss entfernt Bastion, wenn ihn sonst niemand benutzt.'}` : null);
        const driverField = names => { driver = select([...new Set(names.filter(Boolean))].map(x => [x, x]), p.driver); return field('Treiber', driver, 'Zur Auswahl stehen die Treiber, die auf dem Gerät schon da sind.'); };
        let driver, at = addressField([]), drivers = driverField([p.driver]);
        const had = p.address ?? '';
        at.hidden = !had; drivers.hidden = !windows || !ctx.online; driver.disabled = true;
        name.disabled = !windows;
        sync();
        w.content.append(...[later(ctx), field('Name', name), shared, shareField, at, drivers, field('Standort', place), field('Kommentar', note)].filter(Boolean));
        w.ok.textContent = 'Speichern';
        let now = had;
        submit(w, ctx, Printers, 'save', () => ({
            old: p.name, name: name.value.trim(), port: p.port, shared: shared.input.checked, shareName: windows && shared.input.checked ? share.value.trim() : null,
            address: !at.hidden && address.value.trim() !== now ? address.value.trim() : null, driver: !drivers.hidden && driver.value !== p.driver ? driver.value : null, location: place.value.trim(), comment: note.value.trim(),
        }));
        if (!ctx.online) return;
        const d = await read(w, ctx, Printers, 'inspect', { name: p.name }, windows ? 'Treiber und Anschluss werden vom Gerät gelesen …' : undefined);
        if (!d) return;
        const old = p;
        p = { ...p, ...d.printer };
        const fresh = (i, was, is) => { if (i.value === (was ?? '')) i.value = is ?? ''; };
        fresh(name, old.name, p.name); fresh(share, shareOf(old), shareOf(p)); fresh(place, old.location, p.location); fresh(note, old.comment, p.comment);
        now = d.address ?? p.address ?? ''; fresh(address, had, now);
        if (shared.input.checked === !!old.shared) { shared.input.checked = !!p.shared; sync(); }
        name.disabled = !d.canRename;
        const typing = document.activeElement === address, next = addressField(d.otherOnPort || []);
        next.hidden = !now; at.replaceWith(next); at = next;
        if (typing) address.focus();
        const list = driverField([p.driver, ...d.drivers || []]);
        list.hidden = !(d.drivers?.length > 1); drivers.replaceWith(list); drivers = list;
        if (d.hint) w.content.append(el('p', 'muted fine', d.hint));
    }
    window.bastionAreas.add(Printers, {
        row: (p, ctx) => {
            if (p.locked) return [];
            const now = (key, op, label, text, ok) => ctx.can(op) && (ctx.online || op === 'pause' || op === 'resume') && { key, label, run: text ? confirmAnd(ctx, Printers, op, text, { ok }, { name: p.name }) : () => send(ctx, Printers, op, { name: p.name }) };
            return [
                ctx.can('save') && { key: 'edit', label: 'Bearbeiten …', run: () => printerDialog(ctx, p) },
                now('test', 'test', 'Testseite drucken'),
                !p.default && now('default', 'default', 'Als Standarddrucker festlegen', ctx.platform === 'windows' ? `„${p.name}“ für alle angemeldeten Benutzer von ${ctx.name} zum Standarddrucker machen? Windows merkt sich das je Benutzer.` : null, 'Festlegen'),
                p.paused ? now('resume', 'resume', 'Fortsetzen') : now('pause', 'pause', 'Anhalten'),
                now('purge', 'purge', 'Warteschlange leeren …', `Alle wartenden Aufträge von „${p.name}“ löschen?${p.jobs ? ` Zurzeit ${p.jobs === 1 ? 'wartet 1 Auftrag' : `warten ${p.jobs} Aufträge`}.` : ''}`, 'Leeren'),
                ctx.can('delete') && { key: 'delete', label: 'Drucker löschen …', danger: true, run: confirmAnd(ctx, Printers, 'delete', `Drucker „${p.name}“ von ${ctx.name} löschen? Der Treiber bleibt auf dem Gerät. Wartende Aufträge gehen verloren.`, { ok: 'Löschen', danger: true, items: [p.name] }, { name: p.name, port: p.port }) },
            ].filter(Boolean);
        },
        bulk: ctx => ctx.can('delete') ? { one: 'Drucker', many: 'Drucker', text: () => 'Die Treiber bleiben auf dem Gerät. Wartende Aufträge gehen verloren.', name: p => p.name, locked: p => !!p.locked, send: p => send(ctx, Printers, 'delete', { name: p.name, port: p.port }, { quiet: true }) } : null,
    });
})();
