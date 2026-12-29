// Chat mit Benutzern (ab 0.70.0): Zähler, Leiste am Gerät, Fenster hinter dem Symbol oben (ab 0.70.1), die Seite „Chat“, die Leiste in der Fernwartung (ab 0.75.0) und „Neuer Chat“ (ab 0.98.0).
(() => {
    'use strict';
    const I = {
        x: 'M6 6l12 12M18 6L6 18', send: 'M21 3L10 14M21 3l-7 18-4-7-7-4z', gear: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M2 12h3M19 12h3', user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0',
        done: 'M5 12l5 5L20 7', back: 'M4 4v6h6M4.5 15a8 8 0 1 0 1.5-8.5L4 10', remote: 'M3 4h18v12H3zM8 20h8M12 16v4M10 8l4 2-4 2z', chat: 'M4 5h16v11H9l-5 4zM8 9h8M8 12.5h5', left: 'M15 5l-7 7 7 7', plus: 'M12 5v14M5 12h14', find: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5', phone: 'M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a1 1 0 0 1-1 1A16 16 0 0 1 4 5a1 1 0 0 1 1-1z',
        clip: 'M20 11.5l-8.2 8.2a5 5 0 0 1-7.1-7.1l8.5-8.5a3.3 3.3 0 0 1 4.7 4.7l-8.5 8.5a1.7 1.7 0 0 1-2.4-2.4l7.8-7.8', file: 'M14 3H6v18h12V7zM14 3v4h4', load: 'M12 4v11M7 11l5 5 5-5M5 20h14', trash: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
    };
    const Max = 2000;
    const icon = d => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); p.setAttribute('d', d); s.append(p); return s; };
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k !== null && k !== undefined && k !== false)); return e; };
    const button = (text, path, cls, click) => { const b = el('button', cls, path && icon(path), text); b.type = 'button'; b.addEventListener('click', click); return b; };
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const toast = (text, kind) => window.bastionToast(text, kind);
    const uuid = () => crypto.randomUUID ? crypto.randomUUID() : '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c => (+c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> +c / 4).toString(16));
    async function get(url) {
        const r = await fetch('/api/chat' + url, { cache: 'no-store' });
        if (!r.ok) throw Object.assign(new Error(r.status === 404 ? 'Die Unterhaltung gibt es nicht mehr.' : `Fehler ${r.status}`), { gone: r.status === 404 });
        return r.json();
    }
    async function post(url, body) {
        const r = await fetch('/api/chat' + url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify(body || {}) });
        if (!r.ok) throw new Error(r.status === 404 ? 'Das darfst du hier nicht, oder die Unterhaltung gibt es nicht mehr.' : `Fehler ${r.status}`);
        return r.json();
    }
    const day = d => { const x = new Date(d); x.setHours(0, 0, 0, 0); return x.getTime(); };
    const clock = at => new Date(at).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });
    function dayName(at) {
        const diff = Math.round((day(Date.now()) - day(at)) / 86400000);
        return diff === 0 ? 'Heute' : diff === 1 ? 'Gestern' : new Date(at).toLocaleDateString(bastionLang.words, { weekday: 'long', day: '2-digit', month: '2-digit', year: 'numeric' });
    }
    const short = at => day(at) === day(Date.now()) ? clock(at) : new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit' });
    const sizeText = n => n < 1024 ? `${n} B` : n < 1048576 ? `${Math.round(n / 1024)} KB` : `${(n / 1048576).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} MB`;
    /** Schickt eine Datei als Inhalt der Anfrage. fetch kennt keinen Fortschritt beim Hochladen. */
    const upload = (query, file, progress) => new Promise((ok, fail) => {
        const r = new XMLHttpRequest();
        r.open('POST', '/api/chat/file?' + new URLSearchParams(query));
        r.setRequestHeader('RequestVerificationToken', token());
        r.setRequestHeader('Content-Type', 'application/octet-stream');
        r.responseType = 'json';
        r.upload.addEventListener('progress', e => e.lengthComputable && progress(e.loaded / e.total));
        r.addEventListener('load', () => r.status === 200 && r.response ? ok(r.response) : fail(new Error(r.status === 413 ? 'Die Datei ist zu groß. Lässt ein Proxy vor Bastion nur kleinere Dateien durch?' : r.status === 404 ? 'Das darfst du hier nicht, oder die Unterhaltung gibt es nicht mehr.' : `Fehler ${r.status}`)));
        r.addEventListener('error', () => fail(new Error('Die Verbindung ist abgebrochen. Versuch es noch einmal.')));
        r.send(file);
    });

    // ---- Sofort Bescheid wissen ----
    /** Der Server meldet, wo sich etwas getan hat. Steht die Verbindung, wird nur noch zur Sicherheit nachgefragt, sonst wie früher regelmäßig. */
    const live = (() => {
        const hooks = new Set();
        let source = null, up = false, timer = 0;
        const stop = () => { clearTimeout(timer); source?.close(); source = null; up = false; };
        const start = () => {
            stop();
            source = new EventSource('/api/chat/events');
            source.addEventListener('message', e => { up = true; const m = JSON.parse(e.data); hooks.forEach(h => h(m)); });
            // Ein Abbruch wird vom Browser selbst behoben, eine Absage nicht.
            source.addEventListener('error', () => { up = false; if (source?.readyState === EventSource.CLOSED) { stop(); timer = setTimeout(() => !document.hidden && start(), 30000); } });
        };
        document.addEventListener('visibilitychange', () => document.hidden ? stop() : start());
        addEventListener('pagehide', stop);
        addEventListener('pageshow', e => e.persisted && start());
        if (!document.hidden && document.querySelector('[data-chat-count], [data-chat-device], [data-chat-inbox], [data-chat-remote]')) start();
        return { get up() { return up; }, on: h => { hooks.add(h); return () => hooks.delete(h); } };
    })();
    let active = Date.now();
    for (const kind of ['pointermove', 'pointerdown', 'keydown', 'wheel']) document.addEventListener(kind, () => { active = Date.now(); }, { capture: true, passive: true });
    /** Sitzt wirklich jemand davor? Eine über Nacht offene Seite soll die automatische Antwort nicht verhindern. */
    const present = () => !document.hidden && Date.now() - active < 300000;

    /** Wiederholt eine Abfrage, im Hintergrund seltener. Läuft nie doppelt. @param slow Abstand, solange der Server Änderungen von selbst meldet. */
    function every(ms, work, slow = ms) {
        let timer = 0, stopped = false, busy = false, again = false;
        const run = async () => {
            clearTimeout(timer);
            if (busy) { again = true; return; }
            busy = true;
            try { await work(); } finally { busy = false; }
            if (stopped) return;
            if (again) { again = false; run(); return; }
            timer = setTimeout(run, document.hidden ? Math.max(ms, 30000) : live.up ? slow : ms);
        };
        const wake = () => { if (!document.hidden && !stopped) run(); };
        document.addEventListener('visibilitychange', wake);
        run();
        return { now: run, stop: () => { stopped = true; clearTimeout(timer); document.removeEventListener('visibilitychange', wake); } };
    }

    // ---- Zähler oben ----
    const tops = [...document.querySelectorAll('[data-chat-count]')];
    function badge(unread) {
        for (const b of tops) {
            b.hidden = !unread;
            b.textContent = unread > 99 ? '99+' : unread;
            b.closest('a').setAttribute('aria-label', unread ? `Chat, ${unread} ungelesen` : 'Chat');
        }
    }
    // Bis die Antwort da ist, gilt die Zahl der Seite davor. Sonst verschwände das Schild bei jedem Seitenwechsel kurz.
    const countKey = 'bastion.chat.count:' + (document.body.dataset.user || '');
    try { const n = Number(sessionStorage.getItem(countKey)); if (tops.length && n > 0) badge(n); } catch { }
    const counter = tops.length && every(15000, async () => {
        try {
            const { unread } = await get('/count');
            badge(unread);
            sessionStorage.setItem(countKey, unread);
        } catch { }
    }, 60000);
    if (counter) live.on(m => !m.typing && counter.now());

    // ---- Eine Unterhaltung: Verlauf und Eingabe ----
    /** Merkt sich etwas für diesen Tab und diesen Benutzer, auch über einen Seitenwechsel hinweg. */
    const memory = (() => {
        const at = `bastion.chat:${document.body.dataset.user || ''}`;
        let all = {};
        try { all = JSON.parse(sessionStorage.getItem(at)) || {}; } catch { }
        return { get: k => all[k], set: (k, v) => { if (v === undefined) delete all[k]; else all[k] = v; try { sessionStorage.setItem(at, JSON.stringify(all)); } catch { } }, forget: () => { all = {}; try { sessionStorage.removeItem(at); } catch { } } };
    })();
    document.querySelector('form[action="/logout"]')?.addEventListener('submit', memory.forget);
    /** Angefangene Texte je Unterhaltung. Angehängte Dateien gelten nur, solange die Seite offen ist. */
    const drafts = { get: k => memory.get('text:' + k), set: (k, v) => memory.set('text:' + k, v || undefined), delete: k => memory.set('text:' + k, undefined) }, attached = new Map();
    /** @param on.send Ziel, solange es noch keine Unterhaltung gibt; on.sent bekommt ihre Kennung; on.change die geladenen Einzelheiten. */
    function conversation(on) {
        const body = el('div', 'cbody'), field = el('textarea'), note = el('div', 'cnote'), send = button('Senden', I.send, 'button', submit);
        const typing = el('div', 'ctyping'), tray = el('div', 'ctray'), picker = el('input'), clip = button('', I.clip, 'icon-button cclip', () => picker.click());
        const comp = el('div', 'ccomp', clip, picker, field, send), root = el('div', 'cconv', body, typing, note, tray, comp);
        const pictures = new Map();
        let maxMb = 25, pinned = true, told = 0;
        let id = null, key = '', data = null, older = [], more = false, sign = '', poll = null, sending = null, readUpTo = 0;
        body.tabIndex = 0; body.setAttribute('role', 'log'); body.setAttribute('aria-label', 'Nachrichten');
        field.maxLength = Max; field.rows = 1; field.setAttribute('aria-label', 'Nachricht');
        const size = () => { field.style.height = 'auto'; field.style.height = Math.min(field.scrollHeight + 2, 160) + 'px'; };
        field.addEventListener('input', () => { size(); drafts.set(key, field.value); types(field.value.trim() !== ''); });
        picker.type = 'file'; picker.multiple = true; picker.hidden = true;
        picker.addEventListener('change', () => { attach([...picker.files]); picker.value = ''; field.focus(); });
        window.bastionNeed('chat.write.files', clip).setAttribute('aria-label', 'Bilder oder Dateien anhängen'); clip.dataset.tip = 'Bilder oder Dateien anhängen. Hineinziehen und Einfügen mit Strg+V geht auch.';
        // Manche Programme legen Text und ein Bild davon zugleich in die Zwischenablage. Dann ist der Text gemeint.
        field.addEventListener('paste', e => { const files = [...e.clipboardData?.files || []]; if (files.length && window.bastionMay('chat.write.files') && !e.clipboardData.getData('text/plain')) { e.preventDefault(); attach(files); } });
        const carries = e => !comp.hidden && window.bastionMay('chat.write.files') && e.dataTransfer?.types.includes('Files');
        root.addEventListener('dragover', e => { if (carries(e)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; root.classList.add('cdrop'); } });
        root.addEventListener('dragleave', e => { if (!root.contains(e.relatedTarget)) root.classList.remove('cdrop'); });
        root.addEventListener('drop', e => { root.classList.remove('cdrop'); if (carries(e)) { e.preventDefault(); attach([...e.dataTransfer.files]); field.focus(); } });
        body.addEventListener('scroll', () => { pinned = atEnd(); });
        const off = live.on(m => m.chat && m.chat === id && poll?.now());

        /** Meldet dem Gegenüber, dass hier jemand schreibt. Nur das, nie den Text. */
        function types(on) {
            const now = Date.now();
            if (!id || !data?.canWrite || (on ? now - told < 3000 : !told)) return;
            told = on ? now : 0;
            post(`/${id}/typing`, { on }).catch(() => { });
        }
        function attach(files) {
            const list = attached.get(key) || [];
            for (const f of files) {
                if (f.size > maxMb * 1048576) toast(`„${f.name}“ ist zu groß. Erlaubt sind ${maxMb} MB.`, 'warn');
                else if (!f.size) toast(`„${f.name}“ ist leer oder ein Ordner.`, 'warn');
                else if (list.length >= 20) { toast('Mehr als 20 Dateien auf einmal gehen nicht.', 'warn'); break; }
                else list.push({ id: uuid(), file: f, url: /^image\/(png|jpeg|gif|webp)$/.test(f.type) ? URL.createObjectURL(f) : null });
            }
            attached.set(key, list);
            drawTray();
        }
        function drawTray() {
            const mine = key, list = attached.get(mine) || [];
            tray.hidden = comp.hidden || !list.length;
            tray.replaceChildren(...list.map(a => {
                const x = button('', I.x, 'icon-button', () => { attached.set(mine, list.filter(o => o !== a)); if (a.url) URL.revokeObjectURL(a.url); drawTray(); field.focus(); });
                x.setAttribute('aria-label', `„${a.file.name}“ entfernen`);
                const pic = a.url ? el('img') : icon(I.file);
                if (a.url) { pic.src = a.url; pic.alt = ''; }
                a.bar = el('i');
                return el('div', 'catt', pic, el('div', null, el('strong', null, a.file.name || 'Bild'), el('span', null, sizeText(a.file.size))), x, a.bar);
            }));
        }
        /** Vorschau eines Bildes. Das Element bleibt erhalten, sonst flackert es bei jeder neuen Nachricht. */
        function picture(m) {
            let b = pictures.get(m.file.id);
            if (b) return b;
            const img = el('img'), at = `/api/chat/file/${m.file.id}`;
            img.loading = 'lazy'; img.alt = m.text; img.src = at + '?view=true';
            img.addEventListener('load', () => { if (pinned) body.scrollTop = body.scrollHeight; });
            b = el('button', 'cpic', img); b.type = 'button';
            img.addEventListener('error', () => b.replaceWith(fileCard(m)));
            b.addEventListener('click', () => {
                const big = el('img'), d = el('dialog', 'cview'), load = el('a', 'button secondary', icon(I.load), 'Herunterladen');
                big.src = at + '?view=true'; big.alt = m.text; load.href = at; load.download = m.text;
                d.append(el('header', null, el('strong', null, m.text), load, button('Schließen', null, 'button', () => d.close())), big);
                d.addEventListener('close', () => { d.remove(); b.focus(); });
                document.body.append(d); d.showModal();
            });
            pictures.set(m.file.id, b);
            return b;
        }
        function fileCard(m) {
            const a = el('a', 'cfile', icon(I.file), el('div', null, el('strong', null, m.text), el('span', null, sizeText(m.file.size))), icon(I.load));
            a.href = `/api/chat/file/${m.file.id}`; a.download = m.text; a.setAttribute('aria-label', `„${m.text}“ herunterladen`);
            return a;
        }
        field.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); } });
        field.addEventListener('focus', seen);
        body.addEventListener('pointerdown', seen);
        const atEnd = () => body.scrollHeight - body.scrollTop - body.clientHeight < 60;
        const says = window.bastionMay('chat.write.send');
        function writable(text, hint) { const was = comp.hidden; comp.hidden = !text || !says && !window.bastionMay('chat.write.files'); field.disabled = !says; if (was !== comp.hidden) drawTray(); field.placeholder = text || ''; note.hidden = !hint; note.replaceChildren(...[].concat(hint || [])); }

        function show(next, target, text, hint) {
            poll?.stop(); poll = null;
            [id, key, data, older, more, sign, readUpTo] = [next, next || target?.key || '', null, [], false, '', 0];
            field.value = drafts.get(key) || ''; size();
            pinned = true; told = 0; typing.textContent = ''; pictures.clear(); maxMb = target?.fileMb || maxMb;
            drawTray();
            writable(text, hint);
            on.target = target;
            body.replaceChildren(el('div', 'cempty muted', next ? 'Lade …' : 'Noch keine Nachrichten. Schreibst du zuerst, öffnet sich der Chat beim Benutzer.'));
            if (next) poll = every(2000, load, 10000);
        }
        async function load() {
            const mine = id;
            try {
                const d = await get(`/${mine}?open=${present()}`);
                if (mine !== id) return;
                if (data && older.length === 0) more = d.more;
                if (!data) more = d.more;
                // Zwischen Nachgeladenem und Neuem darf nichts fehlen: Was aus der ersten Seite herausrutscht, bleibt stehen.
                if (data) { const first = d.messages[0]?.id ?? Infinity, firstEvent = d.events[0]?.id ?? Infinity; older.push(...data.messages.filter(m => m.id < first), ...data.events.filter(m => m.id < firstEvent && !d.events.some(x => x.id === m.id))); }
                data = d; maxMb = d.fileMb;
                on.change?.(d);
                writable(!d.canWrite || d.off ? null : d.owner || d.done ? `Nachricht an ${d.name} …` : 'Mit deiner Antwort übernimmst du die Unterhaltung …',
                    d.off || (!d.canWrite ? 'Du darfst hier mitlesen, aber nicht schreiben.' : d.owner && !d.mine ? `${d.owner} kümmert sich um diese Unterhaltung.` : null));
                draw();
                const who = [...d.typing, ...d.staffTyping];
                typing.textContent = !who.length ? '' : who.length === 1 ? `${who[0]} schreibt gerade …` : `${who.slice(0, -1).join(', ')} und ${who.at(-1)} schreiben gerade …`;
                if (document.hasFocus() && atEnd()) seen();
            } catch (x) {
                if (mine !== id) return;
                // Gelöscht, während sie offen war.
                if (x.gone && data) { data = null; older = []; sign = ''; drafts.delete(key); writable(null, null); on.gone?.(mine); }
                if (!data) body.replaceChildren(el('div', 'cempty muted', x.message));
            }
        }
        /** Gelesen ist erst, was auf einem Fenster im Vordergrund stand. */
        async function seen() {
            const last = data?.messages.filter(m => m.kind === 'user').at(-1)?.id ?? 0;
            if (!last || last <= readUpTo || !data.canWrite || document.hidden) return;
            readUpTo = last;
            try { await post(`/${id}/read`, { id: last }); counter?.now(); on.read?.(); } catch { readUpTo = 0; }
        }
        const state = m => m.id <= data.read ? 'gelesen' : m.id <= data.delivered ? 'zugestellt' : data.online ? 'gesendet' : 'gesendet, Gerät offline';
        function draw() {
            const lines = [...older, ...data.messages, ...data.events].sort((a, b) => a.at - b.at || a.id - b.id);
            const now = JSON.stringify([lines.length, lines.at(-1)?.id, lines.at(-1)?.kind, data.read, data.delivered, data.online, more, day(Date.now())]);
            if (now === sign) return;
            const stick = !sign || atEnd(), from = body.scrollHeight - body.scrollTop;
            const kids = [];
            if (more) kids.push(button('Ältere Nachrichten', null, 'button ghost cmore', earlier));
            let last = 0;
            for (const m of lines) {
                if (day(m.at) !== last) { last = day(m.at); kids.push(el('div', 'cday', dayName(m.at))); }
                if (m.kind === 'event') kids.push(el('div', 'cev', icon(I.gear), `${m.author}: ${m.text}, ${clock(m.at)} `, el('em', null, 'nur für dich sichtbar')));
                else if (m.kind === 'auto') kids.push(el('div', 'cev', `Automatische Antwort: „${m.text}“`));
                else kids.push(el('div', 'cm' + (m.kind === 'staff' ? ' me' : ''), m.file ? m.file.image ? picture(m) : fileCard(m) : el('div', 'cb', m.text), el('span', null, `${clock(m.at)} · ${m.author}${m.kind === 'staff' ? ', ' + state(m) : ''}`)));
            }
            sign = now;
            body.replaceChildren(...kids);
            body.scrollTop = stick ? body.scrollHeight : body.scrollHeight - from;
            pinned = stick;
        }
        async function earlier() {
            const first = Math.min(...[...older, ...data.messages].filter(m => m.kind !== 'event').map(m => m.id)), mine = id;
            try {
                const d = await get(`/${mine}?before=${first}`);
                if (mine !== id) return;
                const known = new Set([...older, ...data.events].filter(m => m.kind === 'event').map(m => m.id));
                older.unshift(...d.messages, ...d.events.filter(e => !known.has(e.id)));
                more = d.more;
                sign = sign || 'x';
                const from = body.scrollHeight - body.scrollTop;
                draw();
                body.scrollTop = body.scrollHeight - from;
            } catch (x) { toast(x.message, 'error'); }
        }
        async function submit() {
            const text = field.value.trim(), mine = key, files = attached.get(mine) || [];
            if (!text && !files.length || send.disabled) return;
            let chat = id;
            const to = () => chat ? { chat } : { device: on.target.device, account: on.target.account, name: on.target.name };
            send.disabled = clip.disabled = true;
            told = 0;
            try {
                if (text) {
                    // Geht die Antwort verloren, darf derselbe Text nicht zweimal ankommen. Die Kennung bleibt, bis er angekommen ist.
                    if (sending?.text !== text || sending.key !== mine) sending = { id: uuid(), text, key: mine };
                    const r = await post('/send', { ...to(), id: sending.id, text });
                    if (!r.ok) { toast(r.message, 'warn'); return; }
                    chat = r.chat;
                    sending = null;
                    drafts.delete(mine);
                    if (mine === key) { field.value = ''; size(); }
                }
                while (files.length) {
                    const a = files[0], chip = tray.children[0];
                    if (mine === key) chip?.classList.add('busy');
                    const r = await upload({ ...to(), id: a.id, file: a.file.name || 'Bild.png' }, a.file, part => { a.bar.style.width = part * 100 + '%'; });
                    if (!r.ok) { toast(`„${a.file.name}“: ${r.message}`, 'warn'); break; }
                    chat = r.chat;
                    if (a.url) URL.revokeObjectURL(a.url);
                    files.shift();
                    if (mine === key) drawTray();
                }
            } catch (x) { toast(x.message, 'error'); }
            finally {
                send.disabled = clip.disabled = false;
                if (mine === key) {
                    drawTray();
                    if (id) { sign = ''; await poll.now(); } else if (chat) { attached.set(chat, files); attached.delete(mine); on.sent(chat); }
                }
            }
        }
        return { root, show, say: writable, stop: () => poll?.stop(), end: () => { poll?.stop(); off(); types(false); }, focus: () => !comp.hidden && field.focus(), refresh: () => poll?.now(), get id() { return id; } };
    }
    /** „Erledigt“ oder „Wieder öffnen“ für eine Unterhaltung, überall gleich (Seite, Fenster hinter dem Symbol, Leiste am Gerät). */
    const change = (d, url, after, text) => async () => { try { await post(`/${d.id}/${url}`); if (text) toast(text, 'ok'); after(); } catch (x) { toast(x.message, 'error'); } };
    const doneButton = (d, after, cls = 'button secondary') => d.done ? button('Wieder öffnen', I.back, cls, change(d, 'reopen', after))
        : button('Erledigt', I.done, cls, change(d, 'done', after, 'Als erledigt abgelegt. Schreibt der Benutzer wieder, ist die Unterhaltung wieder offen.'));
    // Ganze Chats löschen (ab 0.111.0), hier und am Gerät.
    const Forget = 'Der Verlauf verschwindet in Bastion und im Fenster des Benutzers, samt Bildern und Dateien. Ist das Gerät aus, beim nächsten Verbinden. Schreibt der Benutzer wieder, beginnt ein neuer Chat.';
    const remove = async d => { try { await post(`/${d.id}/delete`); return { ok: true }; } catch (x) { return { ok: false, message: x.message }; } };
    const ask = (d, after) => async () => {
        if (!await window.bastionConfirm(`${Forget}\n\nDas lässt sich nicht rückgängig machen.`, { title: `Chat mit ${d.name} löschen?`, ok: 'Löschen', danger: true })) return;
        const r = await remove(d);
        toast(r.ok ? 'Der Chat ist gelöscht.' : r.message, r.ok ? 'ok' : 'error');
        if (r.ok) after();
    };
    const States = { active: 'angemeldet', locked: 'angemeldet, Bildschirm gesperrt', disconnected: 'Sitzung getrennt' };

    // ---- Leiste am Gerät ----
    let open = null, panel = null;
    bastionFresh.each('[data-chat-device]', b => b.addEventListener('click', () => { if (open) { open.close(); return; } panel?.close(false); open = drawer(b.dataset.chatDevice, b); }));
    /** @param host Steht die Leiste fest neben etwas anderem, bleibt sie beim Klick daneben und bei Esc offen. host.seen() ist der Benutzer, den man gerade vor sich hat. */
    function drawer(device, opener, host) {
        const title = el('strong', null, 'Chat'), sub = el('div', 'muted fine', 'Frage das Gerät …'), who = el('div', 'cuser'), select = el('select', 'select');
        const d = el('aside', 'chatd'), done = el('span', 'chat-done'), conv = conversation({ sent: chat => { pick.chat = chat; conv.show(chat); conv.focus(); }, change: finish });
        let finished = '';
        /** Der Knopf gehört zum gewählten Benutzer und wechselt mit, auch wenn jemand anderes die Unterhaltung erledigt. */
        function finish(c) {
            const now = c?.canWrite ? c.id + c.done : '';
            if (now === finished) return;
            const focus = done.contains(document.activeElement);
            finished = now;
            done.replaceChildren(...now && window.bastionMay('chat.write.take') ? [doneButton(c, () => conv.refresh(), 'button secondary small')] : []);
            if (focus) done.querySelector('button')?.focus();
        }
        let people = [], pick = null, timer = null, fileMb = 0;
        const close = () => { off(); conv.end(); timer?.stop(); forget(); d.remove(); document.removeEventListener('keydown', esc); opener.classList.remove('chat-on'); if (host) host.closed(); else { open = null; opener.focus(); } }, off = host ? () => { } : window.bastionAway(d, () => close());
        const esc = e => { if (e.key === 'Escape' && !document.querySelector('dialog[open]')) close(); };
        const x = button('', I.x, 'icon-button', close); x.setAttribute('aria-label', 'Chat schließen');
        d.setAttribute('aria-label', 'Chat');
        select.setAttribute('aria-label', 'Benutzer');
        who.append('Benutzer', select); who.hidden = true;
        d.append(el('header', null, el('div', null, title, sub), done, x), who, conv.root, el('div', 'cfoot', 'Jeder Benutzer sieht nur seinen eigenen Chat.'));
        conv.root.hidden = true;
        (host?.root || document.body).append(d); d.classList.toggle('docked', !!host); opener.classList.add('chat-on'); if (!host) document.addEventListener('keydown', esc);
        /** Der Benutzer der Sitzung im Bild. Der Agent nennt ihn mal mit, mal ohne Domäne. */
        const plain = a => (a || '').split('\\').at(-1).toLowerCase();
        const facing = () => host?.seen() && people.find(p => plain(p.account) === plain(host.seen()));
        const same = (a, b) => a.account.toLowerCase() === b.account.toLowerCase();
        function choose(p, write) {
            pick = p; finish(null);
            conv.show(p.chat, { key: device + p.account.toLowerCase(), device, account: p.account, name: p.name, fileMb }, write ? `Nachricht an ${p.name} …` : null, write ? null : 'Du darfst hier mitlesen, aber nicht schreiben.');
        }
        async function load() {
            let r;
            try { r = await get('/device/' + device); } catch (e) { if (!people.length) sub.textContent = e.message; return; }
            title.textContent = `Chat · ${r.hostname}`;
            people = r.people; fileMb = r.fileMb;
            const now = pick && people.find(p => same(p, pick));
            sub.textContent = !r.online ? 'Gerät offline. Deine Nachricht kommt an, sobald es wieder da ist.' : r.problem || (now || facing() || people[0] ? ((p) => `${p.name} (${p.account}) ist ${States[p.state] || 'gerade nicht angemeldet'}`)(now || facing() || people[0]) : 'Es ist niemand angemeldet.');
            if (r.off) {
                conv.root.hidden = false; who.hidden = true;
                if (pick) return;
                const link = el('a', null, 'Einstellungen › Chat'); link.href = '/settings/chat'; if (host) link.target = '_blank';
                const text = r.off === 'off' ? ['Der Chat ist für dieses Gerät ausgeschaltet.', ...(r.canSettings ? [' Einschalten: ', link] : [])] : [r.off];
                if (people[0]?.chat) { choose(people[0], false); return; }
                pick = { account: '' };
                conv.show(null, null, null, text);
                sub.textContent = '';
                return;
            }
            const label = p => `${p.name} · ${States[p.state] || 'nicht angemeldet'}`;
            const old = select.value;
            const keep = people.map(p => p.account + label(p)).join('\n');
            if (select.dataset.sign !== keep) {
                select.dataset.sign = keep;
                select.replaceChildren(...people.map(p => { const o = el('option', null, label(p)); o.value = p.account; return o; }));
                if (now) select.value = now.account; else if (people.some(p => p.account === old)) select.value = old;
            }
            who.hidden = people.length < 1;
            conv.root.hidden = !people.length;
            if (!people.length) { sub.textContent = r.problem || 'Es ist niemand angemeldet, und hier hat noch niemand gechattet.'; return; }
            if (!now) { const p = facing() || people[0]; choose(p, r.canWrite); select.value = p.account; conv.focus(); }
            // Hat der Benutzer inzwischen selbst geschrieben, gibt es jetzt eine Unterhaltung.
            else if (now.chat && !conv.id) choose(now, r.canWrite);
            select.onchange = () => { choose(people.find(p => p.account === select.value), r.canWrite); load(); conv.focus(); };
        }
        timer = every(10000, load);
        // Schreibt jemand am Gerät als Erster, entsteht die Unterhaltung gerade erst.
        const forget = live.on(m => m.device === device && !m.typing && !(people.length && people.some(p => p.chat === m.chat)) && timer.now());
        /** Im Bild ist jetzt eine andere Sitzung. */
        const follow = () => { const p = facing(); if (!p || pick && same(p, pick)) return; select.value = p.account; select.onchange?.(); };
        return { close, follow };
    }

    // ---- Leiste in der Fernwartung ----
    // Sie steht neben dem Bild. Was man hier tippt, geht nicht ans Gerät: Dessen Tasten nimmt nur das Bild an.
    const remote = document.querySelector('[data-chat-remote]');
    if (remote) {
        const device = remote.dataset.chatRemote, main = document.querySelector('.remote-main'), count = remote.querySelector('b'), hint = document.querySelector('[data-remote-chat-hint]');
        let side = null, user = '';
        const toggle = () => {
            if (side) { side.close(); return; }
            side = drawer(device, remote, { root: main, seen: () => user, closed() { side = null; document.querySelector('[data-remote-canvas]').focus({ preventScroll: true }); fresh.now(); } });
            remote.setAttribute('aria-expanded', 'true'); hint.hidden = true;
        };
        const fresh = every(20000, async () => {
            try {
                const { unread } = await get('/count?device=' + device);
                count.hidden = !unread; count.textContent = unread > 99 ? '99+' : unread;
                remote.setAttribute('aria-label', unread ? `Chat, ${unread} ungelesen` : 'Chat');
                remote.setAttribute('aria-expanded', side ? 'true' : 'false');
                hint.hidden = !unread || !!side;
                hint.lastChild.textContent = unread === 1 ? 'Neue Nachricht' : `${unread} neue Nachrichten`;
            } catch { }
        }, 60000);
        remote.addEventListener('click', toggle);
        hint.addEventListener('click', toggle);
        live.on(m => m.device === device && !m.typing && fresh.now());
        // remote.js meldet, wessen Sitzung im Bild ist.
        document.addEventListener('bastion:remote-user', e => { user = e.detail || ''; side?.follow(); });
    }

    // ---- Neuer Chat (ab 0.98.0) ----
    const initials = name => name.split(/[\s.]+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase();
    function since(at) {
        const m = Math.max(1, Math.round((Date.now() - at) / 60000)), h = Math.round(m / 60), d = Math.round(h / 24);
        return m < 60 ? `Offline seit ${m} Min.` : h < 24 ? `Offline seit ${h} Std.` : d === 1 ? 'Offline seit 1 Tag' : `Offline seit ${d} Tagen`;
    }
    /** Sucht jemanden an einem Gerät: nach Kunde, Standort, Gerät, Benutzer, Ansprechpartner oder Telefon.
     *  @param on.pick(row) Jemand wurde gewählt; on.close(toList) ohne Auswahl zurück. */
    function targets(on) {
        const field = el('input'), list = el('div', 'cnl'), here = button('Nur angemeldete', null, 'chip', () => { onlyHere = !onlyHere; paint(); again(); });
        const back = button('', I.left, 'icon-button iback', () => on.close(true)), x = button('', I.x, 'icon-button cn-close', () => on.close(false));
        const customer = place('Alle Kunden', () => { if (site.select.value && siteOf()?.customer !== customer.select.value) site.select.value = ''; sites(); again(); });
        const site = place('Alle Standorte', () => { const s = siteOf(); if (s && !customer.select.value) { customer.select.value = s.customer; sites(); } again(); });
        const root = el('div', 'cnew', el('header', null, back, el('strong', null, 'Neuer Chat'), x), el('label', 'tokens-search', icon(I.find), field), el('div', 'cnf', customer.root, site.root, here), list);
        let onlyHere = false, showOff = false, poll = null, wait = 0, data = null, asked = '', sign = '', act = -1, rows = [], places = null;
        back.setAttribute('aria-label', 'Zur Liste'); x.setAttribute('aria-label', 'Schließen');
        const id = 'cn' + uuid().slice(0, 8);
        list.id = id; list.setAttribute('role', 'listbox'); list.setAttribute('aria-label', 'Neuer Chat');
        for (const [k, v] of Object.entries({ type: 'search', maxLength: 100, autocomplete: 'off', placeholder: 'Kunde, Standort, Computername, Benutzer, Ansprechpartner oder Telefon' })) field[k] = v;
        for (const [k, v] of Object.entries({ role: 'combobox', 'aria-expanded': 'true', 'aria-controls': id, 'aria-label': 'Kunde, Standort, Computername, Benutzer, Ansprechpartner oder Telefon' })) field.setAttribute(k, v);

        function place(all, changed) {
            const select = el('select', 'select'), clear = button('', I.x, 'icon-button', () => { select.value = ''; paint(); changed(); select.focus(); }), box = el('span', 'cn-place', select, clear);
            select.setAttribute('aria-label', all); clear.setAttribute('aria-label', `${all} zeigen`);
            select.append(new Option(all, ''));
            select.addEventListener('change', () => { paint(); changed(); });
            return { root: box, select, clear, all };
        }
        const siteOf = () => places?.sites.find(s => s.id === site.select.value);
        function paint() {
            for (const p of [customer, site]) { p.root.classList.toggle('set', p.select.value !== ''); p.clear.hidden = !p.select.value; }
            here.classList.toggle('active', onlyHere); here.setAttribute('aria-pressed', onlyHere);
        }
        /** Nur Standorte des gewählten Kunden, ohne Auswahl alle nach Kunden geordnet. */
        function sites() {
            const keep = site.select.value, of = customer.select.value, all = places?.sites.filter(s => !of || s.customer === of) || [];
            const groups = new Map();
            for (const s of all) { const o = new Option(s.name, s.id); o.dataset.find = s.customerName; if (!groups.has(s.customer)) groups.set(s.customer, el('optgroup')); const g = groups.get(s.customer); g.label = s.customerName; g.append(o); }
            site.select.replaceChildren(new Option(site.all, ''), ...of ? [...groups.values()].flatMap(g => [...g.children]) : [...groups.values()].sort((a, b) => a.label.localeCompare(b.label, bastionLang.words)));
            site.select.value = all.some(s => s.id === keep) ? keep : '';
            paint();
        }
        const query = () => { const q = { q: field.value.trim(), customer: customer.select.value, site: site.select.value, online: onlyHere || '' }; return new URLSearchParams(Object.entries(q).filter(e => e[1])).toString(); };
        /** Neue Suche: Die Auswahl beginnt wieder oben. */
        function again() { showOff = false; act = -1; list.scrollTop = 0; poll?.now(); }

        async function load() {
            const now = query();
            let r;
            try { r = await get(`/targets?${now}${places ? '' : '&lists=true'}`); }
            catch (e) { if (!data) list.replaceChildren(el('p', 'muted iempty', e.message)); return; }
            if (r.customers) {
                places = { customers: r.customers, sites: r.sites };
                const keep = customer.select.value;
                customer.select.replaceChildren(new Option(customer.all, ''), ...r.customers.map(c => new Option(c.name, c.id)));
                customer.select.value = keep; sites();
            }
            if (now !== query()) return;
            if (asked !== now) { asked = now; act = now && r.rows.length ? 0 : -1; }
            data = r; draw();
        }
        /** Fundstellen hervorheben. */
        function hit(text) {
            const words = field.value.trim().toLowerCase().split(/\s+/).filter(Boolean), low = text.toLowerCase(), marks = new Array(text.length).fill(false);
            if (low.length === text.length) for (const w of words) for (let i = low.indexOf(w); i >= 0; i = low.indexOf(w, i + w.length)) marks.fill(true, i, i + w.length);
            const parts = [];
            for (let i = 0; i < text.length;) { let e = i; while (e < text.length && marks[e] === marks[i]) e++; parts.push(marks[i] ? el('mark', null, text.slice(i, e)) : text.slice(i, e)); i = e; }
            return parts;
        }
        /** Die Domäne steht bei allen davor und wird nicht hervorgehoben. */
        const account = a => { const at = a.lastIndexOf('\\') + 1; return [a.slice(0, at), ...hit(a.slice(at))]; };
        const pill = r => r.state === 'active' ? el('span', 'pill on', 'Angemeldet') : r.state === 'locked' ? el('span', 'pill warn', 'Bildschirm gesperrt') : r.state === 'disconnected' ? el('span', 'pill', 'Sitzung getrennt')
            : r.state === 'empty' ? el('span', 'pill', 'Niemand angemeldet') : r.state === 'online' ? el('span', 'pill', 'Online') : el('span', 'pill', r.since ? since(r.since) : 'Offline');
        const where = r => [r.customer, r.site].filter(Boolean).join(' · ');
        function row(r, n) {
            const gone = r.state === 'empty' || r.state === 'offline' || r.state === 'online';
            const b = el('button', 'cnr', el('span', 'avatar', initials(r.name) || '?'), el('span', 'n', el('strong', null, ...hit(r.name)), el('small', null, ...gone ? ['zuletzt angemeldet'] : account(r.account))),
                el('span', 'd', el('strong', null, ...hit(r.hostname)), el('small', null, ...hit(where(r))), r.why && el('small', 'why', ...hit(r.why))), el('span', 's', pill(r), r.running && el('small', 'why', 'Chat läuft schon')));
            b.type = 'button'; b.tabIndex = -1; b.id = id + '-' + n; b.setAttribute('role', 'option');
            b.addEventListener('click', () => on.pick(r));
            return b;
        }
        function draw() {
            const now = JSON.stringify([data, asked, showOff, Math.floor(Date.now() / 60000)]);
            if (now === sign) return;
            sign = now;
            // Ändert sich die Reihenfolge, bleibt derselbe Benutzer markiert.
            const was = rows[act], y = list.scrollTop, keyOf = r => r.device + r.account;
            rows = data.rows;
            if (was) { const at = rows.findIndex(r => keyOf(r) === keyOf(was)); act = at >= 0 ? at : Math.min(act, rows.length - 1); }
            const kids = data.contacts.map(c => {
                const tel = [c.phone, c.mobile].filter(Boolean).flatMap((t, i) => { const a = el('a', null, ...hit(t)); a.href = 'tel:' + t.replace(/\(0\)|[^\d+]/g, ''); return i ? [' · ', a] : [a]; }), at = where(c);
                return el('div', 'cnk', icon(I.phone), el('div', null, el('b', null, ...hit(c.name)), ' · ', el('span', null, 'Ansprechpartner'), ...c.position ? [', ', ...hit(c.position)] : [], el('small', null, at, at && tel.length ? ' · ' : '', ...tel)));
            });
            const texts = { here: ['Jetzt am Gerät', ''], away: ['Gerade nicht da', 'Deine Nachricht kommt an, sobald sich der Benutzer wieder anmeldet.'], more: [data.more, ''] };
            let group = '';
            rows.forEach((r, n) => {
                if (r.group !== group) { group = r.group; const t = texts[group]; kids.push(el('div', 'cng', el('b', null, t[0]), data.total > rows.length ? null : el('b', null, `(${rows.filter(x => x.group === group).length})`), t[1] && el('span', null, t[1]))); }
                kids.push(row(r, n));
            });
            if (data.total > rows.length) kids.push(el('p', 'cnx', `${rows.length} von ${data.total} Treffern. Grenze die Suche weiter ein.`));
            if (!rows.length) kids.push(el('p', 'cnx', onlyHere ? 'Hier ist gerade niemand angemeldet.' : data.offTotal ? 'Hier gibt es niemanden, mit dem ein Chat geht.' : 'Nichts gefunden.'));
            if (data.offTotal) {
                const more = button(showOff ? 'Ausblenden' : 'Anzeigen', null, 'link-button', () => { showOff = !showOff; draw(); list.querySelector('.link-button')?.focus({ preventScroll: true }); });
                more.setAttribute('aria-expanded', showOff);
                kids.push(el('p', 'cnx', el('span', null, data.offTotal === 1 ? 'An 1 Gerät geht kein Chat.' : `An ${data.offTotal} Geräten geht kein Chat.`), ' ', more));
                if (showOff) {
                    for (const o of data.off) kids.push(el('div', 'cno', el('span', 'd', el('strong', null, ...hit(o.hostname)), el('small', null, ...hit(where(o)))), el('span', 'r', o.reason)));
                    if (data.offTotal > data.off.length) kids.push(el('p', 'cnx', `${data.off.length} von ${data.offTotal} Geräten.`));
                    if (data.canSettings && data.off.some(o => o.disabled)) { const a = el('a', null, 'Einstellungen › Chat'); a.href = '/settings/chat'; kids.push(el('p', 'cnx', el('span', null, 'Chat für Geräte einschalten'), ': ', a)); }
                }
            }
            list.replaceChildren(...kids);
            list.scrollTop = y;
            mark(false);
        }
        function mark(scroll) {
            const all = [...list.querySelectorAll('.cnr')];
            all.forEach((b, i) => { b.classList.toggle('act', i === act); b.setAttribute('aria-selected', i === act); });
            if (all[act]) field.setAttribute('aria-activedescendant', all[act].id); else field.removeAttribute('aria-activedescendant');
            if (scroll) all[act]?.scrollIntoView({ block: 'nearest' });
        }
        field.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(again, 200); });
        field.addEventListener('keydown', e => {
            if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && rows.length) { e.preventDefault(); act = act < 0 ? 0 : Math.max(0, Math.min(rows.length - 1, act + (e.key === 'ArrowDown' ? 1 : -1))); mark(true); }
            else if (e.key === 'Enter' && !e.isComposing) { e.preventDefault(); if (asked === query() && rows[act]) on.pick(rows[act]); }
        });
        root.addEventListener('keydown', e => {
            if (e.key !== 'Escape' || e.defaultPrevented) return;
            // Steht etwas im Suchfeld, leert der Browser es zuerst.
            e.stopPropagation();
            if (e.target !== field || !field.value) { e.preventDefault(); on.close(false); }
        });
        paint();
        const pause = () => { clearTimeout(wait); poll?.stop(); poll = null; };
        return {
            root, stop: pause, focus: () => field.focus({ preventScroll: true }),
            /** @param fresh Von vorn, sonst steht die letzte Suche noch da. */
            start(fresh) {
                pause();
                if (fresh) { field.value = ''; customer.select.value = site.select.value = ''; onlyHere = showOff = false; act = -1; places = null; sites(); list.scrollTop = 0; }
                poll = every(15000, load);
            },
        };
    }

    // ---- Seite „Chat“ ----
    /** Liste und Unterhaltung, auf der Seite nebeneinander, im Fenster nacheinander. */
    function mount(inbox, page) {
        const list = inbox.querySelector('[data-chat-list]'), pane = inbox.querySelector('[data-chat-pane]'), search = inbox.querySelector('[data-chat-search]'), tabs = [...inbox.querySelectorAll('[data-tab]')];
        const query = page ? new URLSearchParams(location.search) : new URLSearchParams(memory.get('panel') || '');
        let tab = tabs.some(t => t.dataset.tab === query.get('tab')) ? query.get('tab') : 'open', chosen = query.get('id'), picking = query.get('new') === '1' && window.bastionMay('chat.write.send'), sign = '', first = true;
        const head = el('div', 'ih'), conv = conversation({ change: header, read: () => poll.now(), gone: id => { if (chosen === id) toList(); }, sent(id) { tab = 'open'; choose(id); conv.focus(); } });
        const finder = targets({ pick: start, close: leave });
        let before = null, asking = null;
        const fit = () => { const main = inbox.closest('main'), below = parseFloat(getComputedStyle(main).paddingBottom) || 0; inbox.style.height = Math.max(420, innerHeight - inbox.getBoundingClientRect().top - scrollY - below) + 'px'; };
        if (page) { addEventListener('resize', fit); fit(); }
        const keepUrl = () => { const q = new URLSearchParams(); if (tab !== 'open') q.set('tab', tab); if (picking) q.set('new', '1'); else if (chosen) q.set('id', chosen); if (page) history.replaceState(null, '', '/chat' + (q.size ? '?' + q : '')); else memory.set('panel', q.toString()); };

        let shown = '';
        function header(d) {
            const now = JSON.stringify([d.id, d.name, d.online, d.done, d.owner, d.mine, d.canWrite, d.site, d.customer]);
            if (now === shown) return;
            shown = now;
            const link = el('a', null, d.hostname); link.href = '/devices/' + d.device;
            const after = () => { shown = ''; conv.refresh(); poll.now(); };
            const back = button('', I.left, 'icon-button iback', toList); back.setAttribute('aria-label', 'Zur Liste');
            const remote = el('form', null, button('Fernwartung', I.remote, 'button secondary', () => remote.requestSubmit())), check = el('input');
            remote.method = 'post'; remote.action = `/devices/${d.device}?handler=Remote`; remote.target = 'bastion-remote-' + d.device.replaceAll('-', ''); remote.dataset.popup = 'max';
            check.type = 'hidden'; check.name = '__RequestVerificationToken'; check.value = token(); remote.append(check);
            head.replaceChildren(...[back, el('div', 'iwho', el('strong', null, d.name), el('div', 'muted fine', link, [d.customer, d.site].filter(Boolean).map(t => ' · ' + t).join(''), ` · ${d.account}`)),
                el('span', 'status ' + (d.online ? 'online' : 'offline'), d.online ? 'Online' : 'Offline'), el('span', 'remote-spacer'), d.canRemote && d.online && remote,
                window.bastionMay('chat.delete') && trash(d),
                ...(d.canWrite && window.bastionMay('chat.write.take') ? [doneButton(d, after),
                    !d.mine && !d.done && button('Übernehmen', I.user, 'button', change(d, 'take', after))] : [])].filter(Boolean));
        }
        function trash(d) { const b = button('', I.trash, 'icon-button danger-text', ask(d, toList)); b.setAttribute('aria-label', 'Chat löschen'); b.dataset.tip = 'Chat löschen'; return b; }
        const toList = () => { chosen = null; picking = false; keepUrl(); sign = ''; empty(); poll.now(); };
        /** Sucht jemanden für einen neuen Chat. @param fresh Mit leerer Suche. */
        function find(fresh) {
            if (!picking) before = chosen;
            conv.stop(); asking?.stop(); asking = null;
            chosen = null; picking = true; keepUrl(); shown = ''; sign = '';
            inbox.classList.add('has');
            pane.replaceChildren(finder.root);
            finder.start(fresh); finder.focus();
            poll?.now();
        }
        /** Ohne Auswahl zurück zu dem, was vorher da war. */
        function leave(list) { if (before && !list) choose(before); else toList(); }
        /** Der gewählte Benutzer: die Unterhaltung, die es schon gibt, oder eine leere. Angelegt wird sie erst mit der ersten Nachricht. */
        function start(r) {
            if (r.chat) { choose(r.chat); conv.focus(); return; }
            finder.stop();
            const link = el('a', null, r.hostname), back = button('', I.left, 'icon-button', () => find(false)), state = el('span'), same = p => p.account.toLowerCase() === r.account.toLowerCase();
            link.href = '/devices/' + r.device; back.setAttribute('aria-label', 'Zurück zur Auswahl');
            head.replaceChildren(back, el('div', 'iwho', el('strong', null, r.name), el('div', 'muted fine', link, [r.customer, r.site].filter(Boolean).map(t => ' · ' + t).join(''), ` · ${r.account}`)), state, el('span', 'remote-spacer'));
            pane.replaceChildren(head, conv.root);
            const text = `Nachricht an ${r.name} …`;
            const hint = (online, there) => !online ? `${r.hostname} ist offline. Deine Nachricht kommt an, sobald das Gerät wieder da ist und ${r.name} sich anmeldet.` : there ? null
                : `Gerade ist ${r.name} an ${r.hostname} nicht angemeldet. Deine Nachricht kommt bei der nächsten Anmeldung an.`;
            const show = online => { state.className = 'status ' + (online ? 'online' : 'offline'); state.textContent = online ? 'Online' : 'Offline'; };
            show(r.online);
            const target = { key: r.device + r.account.toLowerCase(), device: r.device, account: r.account, name: r.name, fileMb: r.fileMb };
            conv.show(null, target, text, hint(r.online, ['active', 'locked', 'disconnected'].includes(r.state)));
            conv.focus();
            // Die Auswahl zeigt den letzten Stand. Das Gerät weiß es genauer, und vielleicht schreibt der Benutzer selbst gerade als Erster.
            asking?.stop();
            const mine = asking = every(10000, async () => {
                let d;
                try { d = await get('/device/' + r.device); } catch { return; }
                if (asking !== mine || conv.id) return;
                const now = d.people.find(same);
                if (now?.chat) { choose(now.chat); conv.focus(); return; }
                show(d.online);
                // So nennt ihn das Gerät selbst.
                if (now?.name) target.name = now.name;
                if (d.off || !d.canWrite) conv.say(null, !d.off || d.off === 'off' ? d.off ? 'Der Chat ist für dieses Gerät ausgeschaltet.' : 'Du darfst hier mitlesen, aber nicht schreiben.' : d.off);
                else if (!d.problem) conv.say(text, hint(d.online, !!States[now?.state]));
            });
        }
        const empty = () => { conv.stop(); finder.stop(); asking?.stop(); asking = null; shown = ''; inbox.classList.remove('has'); pane.replaceChildren(el('div', 'inone muted', icon(I.chat), 'Wähle links eine Unterhaltung.')); };
        function choose(id) {
            finder.stop(); asking?.stop(); asking = null;
            chosen = id; picking = false; keepUrl(); shown = ''; sign = '';
            inbox.classList.add('has');
            head.replaceChildren(); pane.replaceChildren(head, conv.root);
            conv.show(id);
            poll?.now();
        }
        function row(r) {
            const b = el('button', 'ci' + (r.id === chosen ? ' act' : ''), el('span', 'avatar', initials(r.name)),
                el('div', null, el('div', 'ci1', el('strong', null, r.name), el('span', null, short(r.at))), el('div', 'ci2', [r.hostname, r.customer].filter(Boolean).join(' · ')),
                    el('div', 'ci3', el('span', null, r.preview), r.waiting ? el('span', 'badge warn', r.waiting) : r.owner && !r.mine && el('span', 'badge outline', r.owner), r.unread > 0 && el('b', null, String(r.unread)))));
            b.type = 'button';
            b.addEventListener('click', () => { choose(r.id); conv.focus(); });
            const after = () => { shown = ''; if (r.id === chosen) conv.refresh(); poll.now(); };
            return window.bastionRowMenu(b, () => [{ label: 'Unterhaltung öffnen', icon: 'M5 12h14M13 6l6 6-6 6', run: () => b.click() }, { label: 'Gerät öffnen', icon: 'M3 4h18v12H3zM8 20h8M12 16v4', run: () => { location.href = '/devices/' + r.device; } },
                ...!document.querySelector('[data-chat-write="true"]') || !window.bastionMay('chat.write.take') ? [] : tab === 'done' ? [{ label: 'Wieder öffnen', icon: I.back, run: change(r, 'reopen', after) }]
                    : [...r.mine ? [] : [{ label: 'Übernehmen', icon: I.user, run: change(r, 'take', after) }], { label: 'Erledigt', icon: I.done, run: change(r, 'done', after, 'Als erledigt abgelegt. Schreibt der Benutzer wieder, ist die Unterhaltung wieder offen.') }],
                ...window.bastionMay('chat.delete') ? [{ label: 'Löschen', icon: I.trash, danger: true, run: ask(r, () => { if (r.id === chosen) toList(); else { sign = ''; poll.now(); } }) }] : [],
            ], r.name);
        }
        const bulk = window.bastionMay('chat.delete') && window.bastionBulk(list, { one: 'Chat', many: 'Chats', text: Forget, remove, done: () => { sign = ''; counter?.now(); return poll.now(); } });
        const line = r => bulk ? el('div', 'cirow', bulk.cell(r.id, `${r.name} · ${r.hostname}`, r, 'span'), row(r)) : row(r);
        async function load() {
            const asked = tab + '\n' + search.value.trim();
            let r;
            try { r = await get('/list?' + new URLSearchParams({ tab, q: search.value.trim() })); } catch (x) { if (first) list.replaceChildren(el('p', 'muted iempty', x.message)); return; }
            if (asked !== tab + '\n' + search.value.trim()) return;
            tabs.forEach(t => { const on = t.dataset.tab === tab; t.classList.toggle('on', on); t.setAttribute('aria-selected', on); const n = t.dataset.tab === 'open' ? r.open : t.dataset.tab === 'mine' ? r.mine : null; if (n !== null) t.querySelector('span').textContent = `(${n})`; });
            const now = JSON.stringify([r.rows, chosen, asked, day(Date.now())]);
            if (now !== sign) {
                sign = now;
                const y = list.scrollTop, focus = list.contains(document.activeElement);
                list.replaceChildren(...r.rows.length ? r.rows.map(line) : [el('p', 'muted iempty', search.value.trim() ? 'Nichts gefunden.' : { open: 'Keine offenen Unterhaltungen.', mine: 'Du hast keine Unterhaltung übernommen.', done: 'Noch nichts erledigt.' }[tab])]);
                list.scrollTop = y;
                if (focus) list.querySelector('.act')?.focus({ preventScroll: true });
            }
            if (page && first && !chosen && !picking && r.rows.length && innerWidth > 900) { first = false; choose(r.rows[0].id); return; }
            first = false;
        }
        tabs.forEach(t => t.addEventListener('click', () => { tab = t.dataset.tab; sign = ''; keepUrl(); poll.now(); }));
        let typing = 0;
        search.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => poll.now(), 200); });
        let poll = null;
        if (picking) find(true); else if (chosen) choose(chosen); else empty();
        poll = every(5000, load, 20000);
        const off = live.on(m => !m.typing && poll.now());
        return { find: () => find(true), get id() { return chosen; }, get tab() { return tab; }, get picking() { return picking; }, end: () => { clearTimeout(typing); off(); poll.stop(); finder.stop(); asking?.stop(); conv.end(); } };
    }

    const inbox = document.querySelector('[data-chat-inbox]');
    if (inbox) {
        const view = mount(inbox, true);
        document.querySelector('[data-chat-new]')?.addEventListener('click', e => { if (e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return; e.preventDefault(); view.find(); });
    }

    // ---- Fenster hinter dem Symbol oben ----
    const opener = document.querySelector('[data-chat-toggle]');
    /** Seite mit derselben Unterhaltung. */
    const fullPage = box => { const q = new URLSearchParams(); if (box.tab !== 'open') q.set('tab', box.tab); if (box.picking) q.set('new', '1'); else if (box.id) q.set('id', box.id); return '/chat' + (q.size ? '?' + q : ''); };
    function openPanel(focus) {
        open?.close();
        const d = el('aside', 'chatd chat-panel'), title = el('strong', null, 'Chat'), full = el('a', 'button ghost small', 'Auf ganzer Seite öffnen');
        const box = document.createElement('section');
        box.className = 'inbox solo';
        // Derselbe Aufbau wie auf der Seite (Chat.cshtml).
        box.innerHTML = `<div class="il"><div class="ifl" role="tablist"><button type="button" role="tab" data-tab="open">Offen <span></span></button><button type="button" role="tab" data-tab="mine">Meine <span></span></button><button type="button" role="tab" data-tab="done">Erledigt</button></div>
            <label class="tokens-search"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="7" /><path d="M20 20l-3.5-3.5" /></svg><input type="search" placeholder="Name, Gerät, Kunde oder Text suchen" maxlength="100" autocomplete="off" aria-label="Unterhaltungen durchsuchen" data-chat-search /></label>
            <div class="ilist" data-chat-list></div></div><div class="ic" data-chat-pane></div>`;
        const x = button('', I.x, 'icon-button', () => close(true)); x.setAttribute('aria-label', 'Chat schließen');
        const esc = e => { if (e.key === 'Escape' && !document.querySelector('dialog[open], details.menu[open]')) close(true); };
        d.setAttribute('aria-label', 'Chat'); d.id = 'chat-panel';
        const add = window.bastionMay('chat.write.send') && el('a', 'button small', icon(I.plus), 'Neuer Chat');
        d.append(el('header', null, el('div', null, title), add, full, x), box);
        document.body.append(d);
        const view = mount(box, false);
        full.href = '/chat';
        // Mit Strg oder der mittleren Maustaste öffnet sich die Auswahl auf der ganzen Seite.
        if (add) { add.href = '/chat?new=1'; add.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return; e.preventDefault(); view.find(); }); }
        for (const kind of ['pointerdown', 'focus', 'auxclick']) full.addEventListener(kind, () => { full.href = fullPage(view); });
        // Auf der ganzen Seite geht es weiter, danach soll das Fenster nicht wieder dastehen.
        full.addEventListener('click', e => { if (!e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey) memory.set('open', undefined); });
        document.addEventListener('keydown', esc);
        opener.classList.add('active'); opener.setAttribute('aria-expanded', 'true');
        memory.set('open', true);
        /** @param back Den Fokus zurück auf das Symbol setzen. */
        function close(back) {
            off(); view.end(); d.remove(); document.removeEventListener('keydown', esc);
            panel = null; memory.set('open', undefined);
            opener.classList.remove('active'); opener.setAttribute('aria-expanded', 'false');
            if (back) opener.focus({ preventScroll: true });
        }
        const off = window.bastionAway(d, () => close(false));
        if (focus) (view.picking ? box.querySelector('.cnew input') : box.classList.contains('has') ? box.querySelector('textarea') : box.querySelector('[data-chat-search]'))?.focus({ preventScroll: true });
        return { close };
    }
    opener?.addEventListener('click', e => {
        // Neuer Tab und neues Fenster öffnen weiter die Seite.
        if (e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        e.preventDefault();
        if (inbox) {
            // Auf der ganzen Seite geht es dorthin zurück, wo man vorher war.
            const from = document.referrer && new URL(document.referrer);
            if (from && from.origin === location.origin && !['/chat', '/login', '/login/2fa'].includes(from.pathname) && history.length > 1) history.back();
            else location.href = '/';
        } else if (panel) panel.close(true);
        else panel = openPanel(true);
    });
    if (opener && !inbox && memory.get('open')) panel = openPanel(false);
})();
