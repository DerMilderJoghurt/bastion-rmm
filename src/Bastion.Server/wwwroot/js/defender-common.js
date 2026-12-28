// Bastion RMM – Bausteine für Virenscanner und Windows Defender (ab 0.100.0), am Gerät (antivirus.js) und unter „Sicherheit“ (defender.js) gleich.
// Die Seite liefert den Katalog der Einstellungen in <script type="application/json" data-av-catalog>.
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, field, input, select } = window.bastionDom;
    const Area = 'sys.antivirus';
    const catalog = JSON.parse(document.querySelector('[data-av-catalog]')?.textContent || '{"groups":[],"settings":[]}'), byKey = new Map(catalog.settings.map(s => [s.key, s]));
    const I = {
        bug: 'M8 9a4 4 0 0 1 8 0M7 9h10v5a5 5 0 0 1-10 0zM12 9v10M3 8l4 2M21 8l-4 2M3 13h4M17 13h4M4 20l4-3M20 20l-4-3', ok: 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM8.5 12l2.5 2.5 4.5-5', no: 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM9.5 9.5l5 5M14.5 9.5l-5 5',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1', glass: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5', again: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', plus: 'M12 5v14M5 12h14', dots: 'M5 12h.01M12 12h.01M19 12h.01', play: 'M7 4l12 8-12 8z', stop: 'M6 6h12v12H6z', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        undo: 'M9 14L4 9l5-5M4 9h10a6 6 0 0 1 0 12h-3', down: 'M6 9l6 6 6-6', lock: 'M6 11h12v9H6zM8.5 11V8a3.5 3.5 0 0 1 7 0v3', info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v5M12 8h.01', folder: 'M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', power: 'M12 3v9M6.3 7a8 8 0 1 0 11.4 0', check: 'M5 13l4 4L19 7', link: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', set: 'M4 7h10M18 7h2M4 17h2M10 17h10M14 7a2 2 0 1 0 4 0 2 2 0 0 0-4 0zM6 17a2 2 0 1 0 4 0 2 2 0 0 0-4 0z',
    };
    const many = (n, one, more) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : more}`;
    const stamp = d => d ? new Date(d).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '–';
    const clock = d => { const x = new Date(d), today = x.toDateString() === new Date().toDateString(), t = x.toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' }); return today ? t : stamp(d); };
    /** „vor 3 Stunden“ */
    const ago = d => {
        if (!d) return '–';
        const m = Math.round((Date.now() - new Date(d)) / 60000);
        return m < 2 ? 'gerade eben' : m < 90 ? `vor ${m} Minuten` : m < 36 * 60 ? `vor ${Math.round(m / 60)} Stunden` : `vor ${Math.round(m / 1440)} Tagen`;
    };
    const badge = (tone, text, cls = '') => el('span', `badge ${tone || 'outline'} ${cls}`.trim(), text);
    const btn = (path, text, cls, click) => { const b = button(text, cls, click); if (path) b.prepend(icon(path), ' '); return b; };
    const notice = (cls, ...kids) => el('div', `notice ${cls} vir-note`, ...kids);
    /** Pfad, der hinter einem Schrägstrich umbricht statt mitten im Namen. */
    const parts = text => String(text ?? '–').split(/(?<=[\\/:])/).flatMap((x, i) => i ? [el('wbr'), x] : [x]), path = text => el('span', 'mono vir-path', ...parts(text)), label = text => el('strong', 'vir-name', ...parts(text));
    /** Einschätzung einer Ausnahme: „Prüfen: Benutzer können dort schreiben“ als Wort mit Erklärung darunter. */
    const rating = (tone, text) => { const [word, ...rest] = bastionSay(text || '–').split(': '); return [badge(tone, word), rest.length > 0 && el('small', 'pm-under muted', rest.join(': '))]; };
    const failed = e => { window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error'); return null; };
    const cell = (value, ...kids) => { const td = el('td', null, ...kids); td.dataset.filter = value ?? ''; return td; };

    /**
     * Tabelle mit Filter, Blättern und auf Wunsch Kästchen. heads = Spaltennamen, '' = ohne Filter (Aktionen).
     * row(item, bulk) liefert die Zeile. bulk = Angaben für bastionBulk, dann gehört bulk.cell() an den Anfang der Zeile.
     */
    function table(key, heads, items, row, empty, o = {}) {
        const t = el('table', 'devices dev-table vir-table'), rows = el('tbody'), wrap = el('div', 'table-scroll', t), none = el('p', 'muted vir-none');
        t.dataset.cols = key;
        t.append(el('thead', null, el('tr', null, o.bulk && el('th', 'sel'), ...heads.map((h, i) => { const th = el('th', h ? i ? null : 'vir-main' : 'live-actions', h); if (!h) th.dataset.filter = 'off'; return th; }))), rows);
        const box = el('div', null, wrap, none), foot = window.bastionPaging.footerAfter(wrap, key, () => render());
        const bulk = o.bulk ? window.bastionBulk(t, o.bulk) : null, make = i => row(i, bulk);
        const cf = window.bastionFilter.attach(t, { items: () => items, row: make, change: () => { foot.reset(); render(); }, url: false });
        function render() {
            const found = cf.apply(items), shown = foot.slice(found).map(make);
            none.hidden = shown.length > 0; none.textContent = items.length || o.filtered?.() ? 'Nichts passt zum Filter.' : empty;
            rows.replaceChildren(...shown);
        }
        rightClick(rows, e => e.target.closest('tr')?.querySelector('.live-actions button'));
        render();
        return { box, set(next) { items = next; cf.refresh?.(); render(); }, shown: () => cf.apply(items) };
    }

    /** Auftrag an ein Gerät, mit Recht, Activity Feed und Vormerken wie im Reiter „System“. */
    async function act(device, op, data = {}, { quiet, area = Area } = {}) {
        try {
            const r = await call(`/devices/${device}?handler=SystemAct`, { area, op, data: JSON.stringify(data) });
            if (!quiet) window.bastionToast(r.message || (r.ok ? 'Erledigt.' : 'Das hat nicht geklappt.'), r.ok ? 'ok' : 'error', r.ok ? 5000 : 10000);
            return r;
        } catch (e) { if (!quiet) failed(e); return { ok: false, message: e.message }; }
    }
    /** Nacheinander auf mehreren Geräten, am Ende eine Meldung. */
    async function each(devices, op, data, done) {
        const bad = []; let good = 0, queued = 0;
        window.bastionToast(`Wird auf ${many(devices.length, 'Gerät', 'Geräten')} angestoßen …`, 'info', 4000);
        const list = [...devices];
        await Promise.all(Array.from({ length: 4 }, async () => { for (let d; (d = list.shift());) { const r = await act(d.id, op, data, { quiet: true }); if (r.ok) { good++; if (r.queued) queued++; } else bad.push(`${d.name}: ${bastionSay(r.message)}`); } }));
        if (good) window.bastionToast(`${done}: ${many(good, 'Gerät', 'Geräte')}${queued ? `, davon ${queued} vorgemerkt` : ''}.`, 'ok');
        if (bad.length) window.bastionToast(bad.slice(0, 5).join('\n') + (bad.length > 5 ? `\nund ${bad.length - 5} weitere` : ''), 'error', 12000);
    }
    /** Fenster mit Grund und auf Wunsch weiteren Feldern, ergibt den Grund oder null. */
    function reason(title, ok, ...kids) {
        return new Promise(done => {
            const w = window.bastionDialog(title, 'vir-dlg'), why = input('', { max: 300, placeholder: 'Zum Beispiel: Test mit dem Hersteller' });
            let answer = null;
            w.content.append(...kids.filter(Boolean), field('Grund (steht im Activity Feed)', why));
            w.ok.textContent = ok; w.ok.classList.add('danger-solid'); w.ok.type = 'submit'; w.ok.disabled = true;
            why.addEventListener('input', () => { w.ok.disabled = !why.value.trim(); });
            w.ok.addEventListener('click', () => { answer = why.value.trim(); if (answer) w.d.close(); });
            w.d.addEventListener('close', () => done(answer || null));
            why.focus();
        });
    }

    // ---- Funde ----
    const Severity = { 5: ['bad', 'Schwerwiegend'], 4: ['bad', 'Hoch'], 2: ['warn', 'Mittel'], 1: ['warn', 'Niedrig'], 0: ['outline', 'Unbekannt'] };
    const Found = { open: ['bad', 'Offen'], quarantine: ['info', 'In Quarantäne'], removed: ['ok', 'Entfernt'], cleaned: ['ok', 'Bereinigt'], blocked: ['ok', 'Blockiert'], gone: ['ok', 'Nicht mehr aktiv'], allowed: ['warn', 'Zugelassen'] };
    // Eingetragen heißt noch nicht, dass Defender sich daran hält (ab 0.106.0).
    const Allow = { listed: ['warn', 'Zugelassen'], ignored: ['bad', 'Zulassen wirkt nicht'] };
    const states = t => [Found[t.state] ?? ['outline', t.state], ...t.state !== 'allowed' && Allow[t.allow] ? [Allow[t.allow]] : []], isAllowed = t => t.state === 'allowed' || t.allow in Allow;
    const severity = t => badge(...(Severity[t.severity] ?? Severity[0])), found = t => { const all = states(t).map(s => badge(...s)); return all.length > 1 ? el('span', 'jb-states', ...all) : all[0]; };
    /** Passt der Fund zu diesem Stand? „Zugelassen“ findet auch, was noch in Quarantäne liegt. */
    const isState = (t, state) => t.state === state || state === 'allowed' && isAllowed(t);
    /** Was mit einem Fund geht. ctx = { id, name, online, scan, weaken, done } */
    function threatActions(t, ctx) {
        const order = { id: t.id, threat: t.threat, file: t.files[0], name: t.name }, run = async (op, data) => { if ((await act(ctx.id, op, data)).ok) ctx.done?.(); };
        return [
            ctx.scan && window.bastionMay('antivirus.scan.clean') && t.state === 'open' && { key: 'remove', icon: I.bin, label: 'Entfernen …', danger: true, run: () => removeThreats([{ ...ctx, threat: t }]) },
            ctx.weaken && t.state === 'quarantine' && t.files.length && { key: 'restore', icon: I.undo, label: 'Wiederherstellen …', run: async () => {
                const why = await reason('Datei aus der Quarantäne holen?', 'Wiederherstellen', el('p', null, `${t.name} liegt danach wieder auf ${ctx.name}. Stellst du etwas Schädliches wieder her, ist das Gerät in Gefahr.`), el('p', null, path(t.files[0])));
                if (why) run('restore', { ...order, reason: why });
            } },
            ctx.weaken && !isAllowed(t) && { key: 'allow', icon: I.check, label: 'Zulassen …', danger: true, run: async () => {
                const why = await reason('Diesen Fund zulassen?', 'Zulassen', el('p', null, `Bastion trägt „${t.name}“ auf ${ctx.name} bei Defender als zugelassen ein. Das gilt für alle Dateien mit dieser Bedrohung.`),
                    el('p', 'muted', 'Meldet Defender dieselbe Datei unter einem anderen Namen, lass auch diesen zu oder trag eine Ausnahme für die Datei oder den Ordner ein.'));
                if (why) run('allow', { ...order, reason: why });
            } },
            ctx.scan && window.bastionMay('antivirus.scan.clean') && isAllowed(t) && { key: 'unallow', icon: I.no, label: 'Nicht mehr zulassen', run: () => run('unallow', order) },
            t.files.length && copy(t.files[0], 'Pfad kopieren'), { key: 'read', icon: I.link, label: 'Beim Hersteller nachlesen', run: () => window.open(`https://www.microsoft.com/wdsi/threats/malware-encyclopedia-description?threatid=${encodeURIComponent(t.threat)}`, '_blank', 'noopener') },
        ].filter(Boolean);
    }
    /** Defender kann nur alle offenen Funde eines Geräts zugleich entfernen. list = [{ id, name, done }] */
    async function removeThreats(list) {
        const devices = [...new Map(list.map(d => [d.id, d])).values()];
        if (!await window.bastionConfirm(`Defender entfernt immer alle offenen Funde eines Geräts zusammen, einzeln geht es nicht.${devices.some(d => !d.online) ? ' Geräte, die offline sind, machen das beim nächsten Verbinden.' : ''}`,
            { title: devices.length === 1 ? `Offene Funde auf ${devices[0].name} entfernen?` : `Offene Funde auf ${devices.length} Geräten entfernen?`, ok: 'Entfernen', danger: true, items: devices.length > 1 ? devices.map(d => d.name) : undefined })) return;
        if (devices.length === 1) await act(devices[0].id, 'remove', { name: list.map(d => d.threat?.name).filter(Boolean).join(', ') || 'Alle offenen Funde' });
        else await each(devices, 'remove', { name: 'Alle offenen Funde' }, 'Entfernt');
        devices[0].done?.();
    }
    const Errors = { '0x80508023': 'Defender hat die Datei nicht mehr gefunden.', '0x80508022': 'Das Gerät braucht einen Neustart, um den Fund ganz zu entfernen.', '0x80508025': 'Danach ist eine vollständige Prüfung nötig.', '0x80508026': 'Das lässt sich nur mit der Prüfung beim Neustart entfernen.', '0x80070005': 'Defender durfte nicht auf die Datei zugreifen.', '0x80070020': 'Die Datei war gerade geöffnet. Schließ das Programm und entferne den Fund noch einmal.' };
    function threatDetails(t, ctx) {
        const code = t.error?.toLowerCase(), facts = [
            { name: 'Stand', value: (Found[t.state] ?? [0, t.state])[1], badge: (Found[t.state] ?? ['outline'])[0] }, { name: 'Gefahr', value: (Severity[t.severity] ?? Severity[0])[1], badge: (Severity[t.severity] ?? Severity[0])[0] },
            t.state !== 'allowed' && t.allow === 'listed' && { name: 'Zulassen', value: 'Bei Defender eingetragen. Es gilt nur für diese Bedrohung, nicht für andere Namen derselben Datei.' }, t.allow === 'ignored' && { name: 'Zulassen', value: 'Eingetragen, aber Defender hat die Datei danach trotzdem gesperrt. Sicher wirkt nur eine Ausnahme für die Datei oder den Ordner.' },
            t.error && { name: 'Warum nicht entfernt', value: Errors[code] ?? 'Defender nennt nur einen Fehlercode.' }, t.error && { name: 'Fehlercode', value: t.error, mono: true },
            ...t.files.map((f, i) => ({ name: i ? 'Weitere Datei' : 'Datei', value: f, mono: true })), t.origin && { name: 'Heruntergeladen von', value: t.origin, mono: true }, { name: 'Gefunden', value: stamp(t.foundUtc) }, t.by && { name: 'Gefunden durch', value: t.by }, t.user && { name: 'Benutzer', value: t.user, mono: true }, t.process && { name: 'Programm', value: t.process, mono: true },
            t.changedUtc && { name: 'Zuletzt geändert', value: stamp(t.changedUtc) }, { name: 'Nummer bei Microsoft', value: t.threat, mono: true },
        ].filter(Boolean);
        window.bastionDetails(t.name, [{ title: '', facts }], { device: ctx.place === undefined ? undefined : { id: ctx.id, name: ctx.name, place: ctx.place }, actions: threatActions(t, ctx).filter(a => a.key !== 'copy') });
    }
    let spot = null;
    /** Rechtsklick öffnet dasselbe Menü an der Maus. button(e) liefert den Knopf mit dem Menü. Links, Eingabefelder und Umschalt + Rechtsklick behalten das Menü des Browsers. */
    function rightClick(node, button) {
        node.addEventListener('contextmenu', e => {
            const b = !e.shiftKey && !e.target.closest('a, input:not([type="checkbox"]), textarea, .button') && button(e);
            if (!b || b.disabled) return;
            e.preventDefault(); spot = [e.clientX, e.clientY];
            try { b.click(); } finally { spot = null; }
        });
    }
    /** Menü „Weitere Aktionen“ an einem Knopf, items = [{ key, icon, label, danger, off, run }] oder null als Trennlinie. */
    function menu(b, title, items) {
        const blocks = [[]], M = window.bastionMenu, r = b.getBoundingClientRect(), [x, y] = spot ?? [r.right - 230, r.bottom + 4];
        for (const i of items) if (i) blocks.at(-1).push(M.item(i.key, i.icon, bastionSay(i.label), i.off ? M.off(i.off) : '', i.danger ? 'danger' : '')); else if (blocks.at(-1).length) blocks.push([]);
        M(x, y, title, blocks.filter(x => x.length).map(x => x.join('')), key => items.find(i => i?.key === key)?.run());
    }

    const copy = (text, label = 'Kopieren') => ({ key: 'copy', icon: I.copy, label, run: () => window.bastionDom.copy(text) });

    // ---- Prüfung starten ----
    /** Fenster für „Ordner oder Datei prüfen“. */
    function scanPath(device, product, done) {
        const w = window.bastionDialog(`Ordner oder Datei auf ${device.name} prüfen`, 'vir-dlg'), path = input('', { mono: true, max: 1000, placeholder: device.windows ? 'D:\\Daten' : '/srv/daten' });
        const browse = btn(I.folder, 'Durchsuchen …', 'secondary', () => pickFolder(device, path.value, p => { path.value = p; path.focus(); }));
        browse.hidden = !device.online;
        w.content.append(el('div', 'field', el('span', null, 'Ordner oder Datei'), el('div', 'share-path', path, browse)), !device.online ? el('p', 'muted fine', 'Das Gerät ist offline, die Prüfung startet beim nächsten Verbinden.') : '');
        path.setAttribute('aria-label', 'Ordner oder Datei'); w.ok.textContent = 'Prüfen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            if (!path.value.trim()) { window.bastionToast('Die Angabe fehlt.', 'error'); path.focus(); return; }
            w.ok.disabled = true;
            const r = await act(device.id, 'scan', { kind: 'path', path: path.value.trim(), product: product?.id, name: product?.name });
            w.ok.disabled = false;
            if (r.ok) { w.d.close(); done?.(); }
        });
        path.focus();
    }
    const pickFolder = (device, start, pick) => window.bastionFolder({
        devices: [{ id: device.id, name: device.name, platform: device.windows === false ? 'linux' : 'windows' }], start, title: `Ordner auf ${device.name} auswählen`, pick,
        list: async (id, to) => { const r = await call(`/devices/${id}?handler=Folders`, { path: to }).catch(e => ({ ok: false, message: e.message })); return { ok: r.ok, message: r.message, list: r.data }; },
    });

    // ---- Ausnahmen ----
    const Hints = { path: 'Bei einem Ordner gilt die Ausnahme auch für alles darin. Platzhalter wie * und ? gehen, höchstens sechs.', extension: 'Gilt für jede Datei mit dieser Endung, auf allen Laufwerken.', process: 'Defender prüft dann keine Dateien, die dieses Programm öffnet. Das Programm selbst prüft er weiter.' };
    const Examples = { path: 'D:\\Datenbank', extension: 'bak', process: 'C:\\Beispiel\\programm.exe' };
    /** Neue Ausnahme oder vorhandene ändern. o = { title, top: Element über den Feldern, old, device (für „Durchsuchen“), note: Notiz möglich, count(): betroffene Geräte, save(values) → true schließt } */
    function exclusion(o) {
        const w = window.bastionDialog(o.title, 'wide vir-dlg'), kind = select([['path', 'Ordner oder Datei'], ['extension', 'Dateiendung'], ['process', 'Programm']], o.old?.kind ?? 'path'), value = input(o.old?.value ?? '', { mono: true, max: 1000 }), note = input(o.old?.note ?? '', { max: 200, placeholder: 'Zum Beispiel: Wunsch des Herstellers' }), hint = el('p', 'muted fine'), risk = el('div');
        const browse = btn(I.folder, 'Durchsuchen …', 'secondary', () => pickFolder(o.device, value.value, p => { value.value = p; check(); }));
        let turn = 0, state = null, wait;
        async function check() {
            const mine = ++turn, text = value.value.trim();
            if (!text) { state = null; risk.replaceChildren(); return null; }
            const r = await call(`/api/defender?kind=${kind.value}&value=${encodeURIComponent(text)}`).catch(e => ({ error: e.message }));
            if (mine !== turn) return null;
            state = { ...r, for: kind.value + '|' + text };
            risk.replaceChildren(...[r.error ? el('span', 'field-error', r.error) : r.tone && el('div', 'notice ' + (r.tone === 'bad' ? 'error-box' : 'warn-box'), el('strong', null, r.text), r.tone === 'bad' && el('p', null, 'Schadsoftware bleibt dort unbemerkt. Nimm lieber einen einzelnen Ordner oder ein Programm mit ganzem Pfad.'))].filter(Boolean));
            return state;
        }
        const show = () => { hint.textContent = Hints[kind.value]; value.placeholder = Examples[kind.value]; browse.hidden = kind.value !== 'path' || !o.device?.online || !window.bastionFolder; check(); };
        value.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(check, 250); }); kind.addEventListener('change', show);
        w.content.append(...[o.top, field('Was soll Defender nicht prüfen?', kind), el('div', 'field', el('span', null, 'Ausgenommen'), el('div', 'share-path', value, browse)), hint, risk, o.note && field('Notiz', note)].filter(Boolean));
        value.setAttribute('aria-label', 'Ausgenommen'); w.ok.textContent = o.old ? 'Speichern' : 'Anlegen'; w.ok.type = 'submit';
        w.ok.addEventListener('click', async () => {
            const text = value.value.trim();
            if (!text) { window.bastionToast('Die Angabe fehlt.', 'error'); value.focus(); return; }
            const s = state?.for === kind.value + '|' + text ? state : await check();
            if (!s) return;
            if (s.error) { window.bastionToast(s.error, 'error'); value.focus(); return; }
            const n = o.count?.() ?? 1;
            if ((s.tone === 'bad' || n > 1) && !await window.bastionConfirm([s.tone === 'bad' && 'Diese Ausnahme öffnet Schadsoftware ein großes Tor.', n > 1 && `Sie gilt für ${n} Geräte. Defender prüft dort dann nichts mehr davon.`].filter(Boolean).join(' '), { title: s.tone === 'bad' ? 'Riskante Ausnahme' : `Ausnahme für ${n} Geräte?`, ok: s.tone === 'bad' ? 'Trotzdem anlegen' : 'Ausnahme anlegen', danger: s.tone === 'bad', items: [s.value] })) return;
            const label = w.ok.textContent; w.ok.disabled = true; w.ok.textContent = 'Wird ausgeführt …';
            const ok = await o.save({ kind: kind.value, value: s.value, note: note.value.trim() });
            w.ok.disabled = false; w.ok.textContent = label;
            if (ok) w.d.close();
        });
        show(); value.focus();
        return { check };
    }

    // ---- Einstellungen ----
    /** Der Wert in Worten, wie DefenderSetting.Say. */
    function say(s, v) {
        if (v === null || v === undefined) return 'nicht vorgegeben';
        if (s.type === 'switch') return v === '1' ? 'An' : 'Aus';
        if (s.type === 'choice') return s.choices.find(c => c.value === v)?.label ?? `Anderer Wert (${v})`;
        if (s.type === 'number') return s.unit ? `${v} ${s.unit}` : v;
        if (s.type === 'list') return v ? many(v.split('\n').length, 'Eintrag', 'Einträge') : 'Keine';
        return v || 'Nichts eingetragen';
    }
    const Lock = { policy: 'Gruppenrichtlinie', intune: 'Intune', tamper: 'Manipulationsschutz' };
    const Why = {
        tamper: 'Der Manipulationsschutz von Windows hat die Änderung verhindert. Ausschalten lässt er sich nur in der Windows-Sicherheit am Gerät oder über Intune.', policy: 'Eine Gruppenrichtlinie gibt den Wert vor. Ändern lässt er sich nur dort.', intune: 'Intune gibt den Wert vor. Ändern lässt er sich nur dort.',
        missing: 'Das gibt es in dieser Windows-Version nicht.', ignored: 'Defender hat den Wert angenommen, aber nicht übernommen.', paused: 'Der Echtzeitschutz ist gerade auf Zeit aus.', wait: 'Wird noch gesetzt.',
    };
    const why = w => Why[w] ?? w;
    const rank = (s, v) => s.strength ? s.strength.indexOf(v) : -1;
    /**
     * Alle Einstellungen als Abschnitte.
     * o = { device: true am Gerät (zeigt den Wert, der dort gilt), all: oberste Ebene, own, above: { key: { value, from } }, now, locks, gaps: { key: Grund }, server, change, weaken, changed() }
     * edits: Schlüssel → Wert oder null (zurücksetzen).
     */
    function settings(o) {
        const edits = new Map(), rows = [], node = el('div', 'vir-set');
        const own = k => o.own[k] ?? null, wanted = k => edits.has(k) ? edits.get(k) : own(k), above = k => o.above[k]?.value ?? null;
        const now = s => o.now?.[s.key] ?? s.default;
        /** Was am Gerät dasteht: die Änderung, sonst der gemeldete Wert. Zurückgesetzt gilt wieder die Ebene darüber. */
        const shown = s => edits.has(s.key) ? edits.get(s.key) ?? above(s.key) ?? now(s) : now(s);
        function set(s, v) {
            if (o.device ? v === now(s) && own(s.key) === null || v !== null && v === own(s.key) : v === own(s.key)) edits.delete(s.key);
            else edits.set(s.key, v);
            sync(); o.changed?.();
        }
        function control(s, locked) {
            const off = !o.change || !!locked;
            if (s.type === 'switch' && o.device) {
                const i = el('input'); i.type = 'checkbox'; i.setAttribute('role', 'switch');
                i.addEventListener('change', () => set(s, i.checked ? '1' : '0'));
                return { node: el('span', 'asg-switch', i, el('span', 'asg-switch-track')), label: true, focus: i, sync() { i.checked = shown(s) === '1'; i.disabled = off || o.locks?.[s.key] === 'tamper' && now(s) === '1' && i.checked; } };
            }
            if (s.type === 'switch' || s.type === 'choice') {
                const c = select([...(o.device ? [] : [['', '']]), ...(s.type === 'switch' ? [['1', 'An'], ['0', 'Aus']] : s.choices.map(x => [x.value, x.label]))]), first = o.device ? null : c.options[0];
                c.disabled = off; c.addEventListener('change', () => set(s, c.value === '' && first ? null : c.value));
                return { node: c, focus: c, sync() {
                    const v = o.device ? shown(s) : wanted(s.key);
                    if (first) first.textContent = above(s.key) !== null ? `Erbt: ${bastionSay(say(s, above(s.key)))}` : o.all ? 'Nicht vorgeben' : 'Erbt: nicht vorgegeben';
                    if (v !== null && ![...c.options].some(x => x.value === v)) c.append(new Option(say(s, v), v));
                    if (o.device && o.locks?.[s.key] === 'tamper') for (const x of c.options) x.disabled = rank(s, x.value) < rank(s, now(s));
                    c.value = v ?? ''; c.classList.toggle('df-none', v === null);
                } };
            }
            if (s.type === 'number' || s.type === 'time') {
                const i = input('', { type: s.type }), box = el('span', 'set-ctl', i, s.unit && el('span', 'set-unit', s.unit));
                if (s.type === 'number') { i.min = s.min; i.max = s.max; i.step = 1; i.inputMode = 'numeric'; }
                i.disabled = off;
                i.addEventListener('change', () => { if (i.checkValidity()) set(s, i.value === '' ? o.device ? own(s.key) : null : i.value); else i.reportValidity(); });
                return { node: box, focus: i, sync() { const v = o.device ? shown(s) : wanted(s.key); i.value = v ?? ''; i.placeholder = above(s.key) ?? '–'; box.classList.toggle('df-none', v === null); } };
            }
            const b = button('', 'secondary small df-edit', () => write(s));
            b.disabled = !o.change && !o.device || !!locked && !shown(s);
            return { node: b, focus: b, sync() { const v = o.device ? shown(s) : wanted(s.key); b.textContent = v === null ? above(s.key) !== null ? `Erbt: ${bastionSay(say(s, above(s.key)))}` : 'Nicht vorgegeben' : s.type === 'text' && v.length > 26 ? v.slice(0, 25) + '…' : bastionSay(say(s, v)); b.classList.toggle('df-none', v === null); } };
        }
        /** Freier Text oder Liste in einem eigenen Fenster. */
        function write(s) {
            const v = o.device ? shown(s) : wanted(s.key) ?? above(s.key) ?? '', w = window.bastionDialog(s.title, 'vir-dlg'), text = input(v, { lines: s.type === 'list' ? 8 : 0, mono: true, max: s.type === 'list' ? 100000 : 1000, label: s.title }), locked = !o.change || ['policy', 'intune'].includes(o.locks?.[s.key]);
            w.content.append(s.hint ? el('p', 'muted', s.hint) : '', el('div', 'field', text));
            text.readOnly = locked; w.ok.hidden = locked; if (locked) w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Übernehmen'; if (s.type !== 'list') w.ok.type = 'submit';
            w.ok.addEventListener('click', () => { set(s, s.type === 'list' ? text.value.split('\n').map(x => x.trim()).filter(Boolean).join('\n') : text.value.trim()); w.d.close(); });
            text.focus();
        }
        function build(s) {
            const lock = o.device ? o.locks?.[s.key] : null, locked = lock === 'policy' || lock === 'intune' ? lock : null, c = control(s, locked);
            const from = el('span', 'muted fine df-from'), mine = badge('info', 'Eigener Wert', 'df-mine'), back = window.bastionLabelButton('icon-button df-back');
            back.append(icon(I.undo)); back.dataset.tip = o.all ? 'Zurücksetzen, dann gibt Bastion hier nichts mehr vor' : 'Zurücksetzen, dann gilt wieder die Ebene darüber'; back.setAttribute('aria-label', `${s.title}: ${back.dataset.tip}`);
            back.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); if (edits.has(s.key) && own(s.key) === null) edits.delete(s.key); else edits.set(s.key, null); sync(); o.changed?.(); c.focus.focus({ preventScroll: true }); });
            const row = el(c.label ? 'label' : 'div', 'limit-row', el('span', null, el('strong', null, s.title), mine, lock && el('span', 'badge outline vir-lock', icon(I.lock), ' ', Lock[lock]), s.server && !o.device && badge('outline', 'Nur Windows Server', 'vir-lock'), s.hint && el('span', 'muted fine', s.hint), from), el('span', 'df-ctl', back, c.node));
            rightClick(row, () => !back.hidden && { click: () => menu(row, s.title, [{ key: 'back', icon: I.undo, label: 'Zurücksetzen', run: () => back.click() }]) });
            row.dataset.key = s.key; if (!c.label) c.focus.setAttribute('aria-label', s.title);
            return { s, row, sync() {
                const v = wanted(s.key), up = o.above[s.key], gap = !edits.has(s.key) && o.gaps?.[s.key];
                c.sync();
                row.classList.toggle('chg', edits.has(s.key)); row.classList.toggle('df-own', v !== null); mine.hidden = v === null || o.all;
                back.hidden = !o.change || v === null || !!locked;
                from.replaceChildren(...[o.all ? '' : v !== null ? up ? `${up.from} wäre: ${bastionSay(say(s, up.value))}` : o.device ? 'Gilt nur für dieses Gerät' : 'Darüber nicht vorgegeben' : up ? `Von ${up.from}${o.device && gap ? `: ${bastionSay(say(s, up.value))}` : ''}` : o.device ? '' : 'Jedes Gerät behält seinen Wert', gap && el('span', 'df-gap', (up || v !== null ? ' · ' : '') + bastionSay(why(gap)))].filter(Boolean));
                from.hidden = !from.childNodes.length;
            } };
        }
        const sync = () => rows.forEach(r => r.sync());
        for (const g of catalog.groups) {
            const list = catalog.settings.filter(s => s.group === g.key && (!o.device || !(s.server && !o.server) && (o.now && s.key in o.now)));
            if (!list.length) continue;
            const sec = el('section', 'card set-sec', el('header', null, el('div', null, el('h2', null, g.title), el('p', null, g.text)))), rest = el('div', 'vir-rest');
            for (const s of list) {
                const r = build(s); rows.push(r);
                // Was festgelegt ist, soll man sehen, ohne erst alles aufzuklappen.
                (s.more && own(s.key) === null && !o.above[s.key] ? rest : sec).append(r.row);
            }
            if (rest.childNodes.length) {
                const n = rest.childNodes.length, more = btn(I.down, g.key === 'asr' ? many(n, 'weitere Regel', 'weitere Regeln') : many(n, 'weitere Einstellung', 'weitere Einstellungen'), 'secondary small', () => { rest.hidden = false; foot.remove(); }), foot = el('div', 'vir-more', more);
                rest.hidden = true; sec.append(rest, foot);
            }
            node.append(sec);
        }
        sync();
        return {
            node, edits, values: () => Object.fromEntries(edits),
            /** Alle eigenen Werte dieser Ebene zurücksetzen. */
            clear() { for (const k of Object.keys(o.own)) edits.set(k, null); sync(); o.changed?.(); },
            load(values) { edits.clear(); for (const [k, v] of Object.entries(values)) if (byKey.has(k)) edits.set(k, v); sync(); o.changed?.(); },
            drop(key) { edits.delete(key); },
            valid() { for (const i of node.querySelectorAll('input')) if (!i.disabled && !i.checkValidity()) { i.closest('.vir-rest')?.removeAttribute('hidden'); i.reportValidity(); return false; } return true; },
        };
    }
    /** Speicherleiste unten, wie in den Einstellungen. */
    function saveBar(host, save, discard) {
        const text = el('span'), drop = button('Verwerfen', 'secondary', async () => { if (await window.bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) discard(); }), ok = button('Speichern', '', async () => { ok.disabled = drop.disabled = true; try { await save(); } finally { ok.disabled = drop.disabled = false; } });
        const bar = el('div', 'set-bar', text, drop, ok), place = () => { const r = host.getBoundingClientRect(); bar.style.left = `${r.left}px`; bar.style.width = `${r.width}px`; };
        bar.hidden = true; bar.setAttribute('role', 'region'); bar.setAttribute('aria-label', 'Nicht gespeicherte Änderungen'); text.setAttribute('role', 'status');
        host.append(bar); new ResizeObserver(place).observe(host); addEventListener('resize', place); place();
        return n => { bar.hidden = !n; host.classList.toggle('vir-saving', n > 0); text.replaceChildren(Object.assign(el('b'), { innerHTML: n === 1 ? '1 Änderung<u> noch nicht gespeichert</u>' : `${n} Änderungen<u> noch nicht gespeichert</u>` })); };
    }
    /** Speichert Werte einer Ebene. Schwächt das den Schutz, nennt der Server die Zahl der Geräte und will einen Grund. Ergibt die Antwort oder null. */
    async function saveRule(level, target, values, { name, reason: given } = {}) {
        const send = async reason => call('/security/defender?handler=Rule', { level, target, values: JSON.stringify(values), reason });
        try {
            let r = await send(given);
            if (r.impact) {
                const i = r.impact, one = level === 'device', list = el('ul', 'vir-hit'), toggle = button('Geräte ansehen', 'ghost small vir-look', () => { list.hidden = !list.hidden; });
                list.hidden = true; list.append(...i.devices.map(d => { const a = el('a', 'plain', d.name); a.href = `/devices/${d.id}?tab=antivirus`; a.target = '_blank'; a.rel = 'noopener'; return el('li', null, a, d.customer && el('span', 'muted', ` · ${d.customer}`)); }));
                const facts = el('dl', 'vir-dl'), add = (k, ...v) => facts.append(el('dt', null, k), el('dd', null, ...v));
                add('Schwächer danach', i.settings.join(', '));
                if (!one) add('Betroffen', el('strong', null, many(i.weaker, 'Gerät', 'Geräte')), i.weaker ? ` bei ${many(i.customers, 'Kunde', 'Kunden')}` : '');
                if (i.kept) add('Bleibt, wie es ist', one ? 'Manipulationsschutz oder Richtlinie halten den Wert fest' : `${many(i.kept, 'Gerät', 'Geräte')}, dort halten Manipulationsschutz oder Richtlinie den Wert fest`);
                if (i.skipped && !one) add('Ausgelassen', `${many(i.skipped, 'Gerät', 'Geräte')} mit anderem Virenscanner`);
                if (i.unknown) add('Noch kein Stand', one ? 'Das Gerät hat noch nichts gemeldet' : many(i.unknown, 'Gerät', 'Geräte'));
                const why = await reason(one ? `Schutz auf ${name} abschwächen?` : 'Schutz als Vorgabe abschwächen?', one || !i.weaker ? 'Abschwächen' : `Auf ${many(i.weaker, 'Gerät', 'Geräten')} abschwächen`, el('p', null, one ? 'Das gilt für dieses Gerät, bis du es wieder änderst.' : 'Als Vorgabe gilt das dauerhaft. Nur für kurze Zeit geht es am einzelnen Gerät, dort schaltet sich der Schutz von selbst wieder ein.'), facts, !one && i.weaker ? toggle : '', list);
                if (!why) return null;
                r = await send(why);
            }
            if (!r.ok) { window.bastionToast(r.message, 'error', 10000); return null; }
            results(r, new Set(Object.keys(values)));
            return r;
        } catch (e) { return failed(e); }
    }
    /** Meldung nach dem Speichern, am Gerät mit allem, was nicht gegriffen hat. */
    function results(r, asked) {
        const list = (r.results ?? []).filter(x => !x.ok || asked?.has(x.key)), bad = list.filter(x => !x.ok).length;
        if (!bad) { window.bastionToast(r.message, r.saved && !r.results?.length ? 'info' : 'ok', 7000); return; }
        const w = window.bastionDialog(`${list.length - bad} von ${many(list.length, 'Änderung', 'Änderungen')} übernommen`, 'vir-dlg');
        w.content.append(el('ul', 'vir-res', ...list.map(x => el('li', null, badge(x.ok ? 'ok' : 'bad', x.ok ? 'Übernommen' : 'Nicht übernommen'), el('div', null, el('strong', null, x.value ? `${x.title}: ${bastionSay(x.value)}` : x.title), !x.ok && el('p', 'muted', why(x.why) || 'Windows hat keinen Grund genannt.'))))),
            el('p', 'muted fine', 'Bastion hat die Werte nach dem Speichern vom Gerät zurückgelesen. Die Vorgabe bleibt gespeichert.'));
        w.ok.remove(); w.cancel.textContent = 'Schließen';
    }
    /** Reiter als Links mit Anker. list = [[anker, titel, symbol]] */
    function tabs(list, change, cls) {
        const nav = el('nav', cls), links = new Map(list.map(([key, title, path]) => { const a = el('a', null, path && icon(path), path ? ' ' : null, title, el('span', 'count-badge')); a.href = '#' + key; a.lastChild.hidden = true; return [key, a]; }));
        nav.append(...links.values());
        return { nav, links, open(key) { for (const [k, a] of links) { a.classList.toggle('active', k === key); if (k === key) { a.setAttribute('aria-current', 'page'); requestAnimationFrame(() => { nav.scrollLeft = a.offsetLeft - (nav.clientWidth - a.offsetWidth) / 2; }); } else a.removeAttribute('aria-current'); } }, count(key, n, tone = '') { const b = links.get(key).lastChild; b.hidden = !n; b.textContent = n ?? ''; b.className = `count-badge ${tone}`; } };
    }

    window.bastionAv = { I, Area, catalog, byKey, many, stamp, clock, ago, badge, btn, notice, failed, cell, table, act, each, reason, severity, found, Found, states, isState, threatActions, threatDetails, removeThreats, menu, rightClick, copy, path, label, rating, scanPath, exclusion, say, why, settings, saveBar, saveRule, results, tabs };
})();
