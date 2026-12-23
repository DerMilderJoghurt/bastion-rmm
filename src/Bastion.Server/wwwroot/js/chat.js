// Chat mit Benutzern (ab 0.70.0): Zähler oben, Leiste am Gerät und die Seite „Chat“.
(() => {
    'use strict';
    const I = {
        x: 'M6 6l12 12M18 6L6 18', send: 'M21 3L10 14M21 3l-7 18-4-7-7-4z', gear: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M2 12h3M19 12h3', user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0',
        done: 'M5 12l5 5L20 7', back: 'M4 4v6h6M4.5 15a8 8 0 1 0 1.5-8.5L4 10', remote: 'M3 4h18v12H3zM8 20h8M12 16v4M10 8l4 2-4 2z', chat: 'M4 5h16v11H9l-5 4zM8 9h8M8 12.5h5', left: 'M15 5l-7 7 7 7',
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
        if (!r.ok) throw new Error(r.status === 404 ? 'Die Unterhaltung gibt es nicht mehr.' : `Fehler ${r.status}`);
        return r.json();
    }
    async function post(url, body) {
        const r = await fetch('/api/chat' + url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify(body || {}) });
        if (!r.ok) throw new Error(r.status === 404 ? 'Das darfst du hier nicht, oder die Unterhaltung gibt es nicht mehr.' : `Fehler ${r.status}`);
        return r.json();
    }
    const day = d => { const x = new Date(d); x.setHours(0, 0, 0, 0); return x.getTime(); };
    const clock = at => new Date(at).toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' });
    function dayName(at) {
        const diff = Math.round((day(Date.now()) - day(at)) / 86400000);
        return diff === 0 ? 'Heute' : diff === 1 ? 'Gestern' : new Date(at).toLocaleDateString('de-DE', { weekday: 'long', day: '2-digit', month: '2-digit', year: 'numeric' });
    }
    const short = at => day(at) === day(Date.now()) ? clock(at) : new Date(at).toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit' });
    /** Wiederholt eine Abfrage, im Hintergrund seltener. Läuft nie doppelt. */
    function every(ms, work) {
        let timer = 0, stopped = false, busy = false, again = false;
        const run = async () => {
            clearTimeout(timer);
            if (busy) { again = true; return; }
            busy = true;
            try { await work(); } finally { busy = false; }
            if (stopped) return;
            if (again) { again = false; run(); return; }
            timer = setTimeout(run, document.hidden ? Math.max(ms, 30000) : ms);
        };
        const wake = () => { if (!document.hidden && !stopped) run(); };
        document.addEventListener('visibilitychange', wake);
        run();
        return { now: run, stop: () => { stopped = true; clearTimeout(timer); document.removeEventListener('visibilitychange', wake); } };
    }

    // ---- Zähler oben ----
    const top = document.querySelector('[data-chat-count]');
    const counter = top && every(15000, async () => {
        try {
            const { unread } = await get('/count'), b = top.querySelector('b');
            b.hidden = !unread;
            b.textContent = unread > 99 ? '99+' : unread;
            top.setAttribute('aria-label', unread ? `Chat, ${unread} ungelesen` : 'Chat');
        } catch { }
    });

    // ---- Eine Unterhaltung: Verlauf und Eingabe ----
    /** Angefangene Texte je Unterhaltung, nur solange die Seite offen ist. */
    const drafts = new Map();
    /** @param on.send Ziel, solange es noch keine Unterhaltung gibt; on.sent bekommt ihre Kennung; on.change die geladenen Einzelheiten. */
    function conversation(on) {
        const body = el('div', 'cbody'), field = el('textarea'), note = el('div', 'cnote'), send = button('Senden', I.send, 'button', submit);
        const comp = el('div', 'ccomp', field, send), root = el('div', 'cconv', body, note, comp);
        let id = null, key = '', data = null, older = [], more = false, sign = '', poll = null, sending = null, readUpTo = 0;
        body.tabIndex = 0; body.setAttribute('role', 'log'); body.setAttribute('aria-label', 'Nachrichten');
        field.maxLength = Max; field.rows = 1; field.setAttribute('aria-label', 'Nachricht');
        const size = () => { field.style.height = 'auto'; field.style.height = Math.min(field.scrollHeight + 2, 160) + 'px'; };
        field.addEventListener('input', () => { size(); drafts.set(key, field.value); });
        field.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); } });
        field.addEventListener('focus', seen);
        body.addEventListener('pointerdown', seen);
        const atEnd = () => body.scrollHeight - body.scrollTop - body.clientHeight < 60;
        function writable(text, hint) { comp.hidden = !text; field.placeholder = text || ''; note.hidden = !hint; note.replaceChildren(...[].concat(hint || [])); }

        function show(next, target, text, hint) {
            poll?.stop(); poll = null;
            [id, key, data, older, more, sign, readUpTo] = [next, next || target?.key || '', null, [], false, '', 0];
            field.value = drafts.get(key) || ''; size();
            writable(text, hint);
            on.target = target;
            body.replaceChildren(el('div', 'cempty muted', next ? 'Lade …' : 'Noch keine Nachrichten. Schreibst du zuerst, öffnet sich der Chat beim Benutzer.'));
            if (next) poll = every(2000, load);
        }
        async function load() {
            const mine = id;
            try {
                const d = await get('/' + mine);
                if (mine !== id) return;
                if (data && older.length === 0) more = d.more;
                if (!data) more = d.more;
                // Zwischen Nachgeladenem und Neuem darf nichts fehlen: Was aus der ersten Seite herausrutscht, bleibt stehen.
                if (data) { const first = d.messages[0]?.id ?? Infinity, firstEvent = d.events[0]?.id ?? Infinity; older.push(...data.messages.filter(m => m.id < first), ...data.events.filter(m => m.id < firstEvent && !d.events.some(x => x.id === m.id))); }
                data = d;
                on.change?.(d);
                writable(!d.canWrite || d.off ? null : d.owner || d.done ? `Nachricht an ${d.name} …` : 'Mit deiner Antwort übernimmst du die Unterhaltung …',
                    d.off || (!d.canWrite ? 'Du darfst hier mitlesen, aber nicht schreiben.' : d.owner && !d.mine ? `${d.owner} kümmert sich um diese Unterhaltung.` : null));
                draw();
                if (document.hasFocus() && atEnd()) seen();
            } catch (x) {
                if (mine !== id) return;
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
                else kids.push(el('div', 'cm' + (m.kind === 'staff' ? ' me' : ''), el('div', 'cb', m.text), el('span', null, `${clock(m.at)} · ${m.author}${m.kind === 'staff' ? ', ' + state(m) : ''}`)));
            }
            sign = now;
            body.replaceChildren(...kids);
            body.scrollTop = stick ? body.scrollHeight : body.scrollHeight - from;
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
            const text = field.value.trim();
            if (!text || send.disabled) return;
            // Geht die Antwort verloren, darf derselbe Text nicht zweimal ankommen. Die Kennung bleibt, bis er angekommen ist.
            if (sending?.text !== text || sending.key !== key) sending = { id: uuid(), text, key };
            const mine = key;
            send.disabled = true;
            try {
                const r = await post('/send', id ? { chat: id, id: sending.id, text } : { device: on.target.device, account: on.target.account, name: on.target.name, id: sending.id, text });
                if (!r.ok) { toast(r.message, 'warn'); return; }
                sending = null;
                drafts.delete(mine);
                if (mine !== key) return;
                field.value = ''; size();
                if (id) { sign = ''; await poll.now(); } else on.sent(r.chat);
            } catch (x) { toast(x.message, 'error'); }
            finally { send.disabled = false; }
        }
        return { root, show, stop: () => poll?.stop(), focus: () => !comp.hidden && field.focus(), refresh: () => poll?.now(), get id() { return id; } };
    }
    const States = { active: 'angemeldet', locked: 'angemeldet, Bildschirm gesperrt', disconnected: 'Sitzung getrennt' };

    // ---- Leiste am Gerät ----
    let open = null;
    document.querySelectorAll('[data-chat-device]').forEach(b => b.addEventListener('click', () => open ? open.close() : (open = drawer(b.dataset.chatDevice, b))));
    function drawer(device, opener) {
        const title = el('strong', null, 'Chat'), sub = el('div', 'muted fine', 'Frage das Gerät …'), who = el('div', 'cuser'), select = el('select', 'select');
        const d = el('aside', 'chatd'), conv = conversation({ sent: chat => { pick.chat = chat; conv.show(chat); conv.focus(); } });
        let people = [], pick = null, timer = null;
        const close = () => { conv.stop(); timer?.stop(); d.remove(); document.removeEventListener('keydown', esc); open = null; opener.classList.remove('chat-on'); opener.focus(); };
        const esc = e => { if (e.key === 'Escape' && !document.querySelector('dialog[open]')) close(); };
        const x = button('', I.x, 'icon-button', close); x.setAttribute('aria-label', 'Chat schließen');
        d.setAttribute('aria-label', 'Chat');
        select.setAttribute('aria-label', 'Benutzer');
        who.append('Benutzer', select); who.hidden = true;
        d.append(el('header', null, el('div', null, title, sub), x), who, conv.root, el('div', 'cfoot', 'Jeder Benutzer sieht nur seinen eigenen Chat, auch wenn sich mehrere das Gerät teilen.'));
        conv.root.hidden = true;
        document.body.append(d); opener.classList.add('chat-on'); document.addEventListener('keydown', esc);
        const same = (a, b) => a.account.toLowerCase() === b.account.toLowerCase();
        function choose(p, write) {
            pick = p;
            conv.show(p.chat, { key: device + p.account.toLowerCase(), device, account: p.account, name: p.name }, write ? `Nachricht an ${p.name} …` : null, write ? null : 'Du darfst hier mitlesen, aber nicht schreiben.');
        }
        async function load() {
            let r;
            try { r = await get('/device/' + device); } catch (e) { if (!people.length) sub.textContent = e.message; return; }
            title.textContent = `Chat · ${r.hostname}`;
            people = r.people;
            const now = pick && people.find(p => same(p, pick));
            sub.textContent = !r.online ? 'Gerät offline. Deine Nachricht kommt an, sobald es wieder da ist.' : r.problem || (now || people[0] ? ((p) => `${p.name} (${p.account}) ist ${States[p.state] || 'gerade nicht angemeldet'}`)(now || people[0]) : 'Es ist niemand angemeldet.');
            if (r.off) {
                conv.root.hidden = false; who.hidden = true;
                if (pick) return;
                const link = el('a', null, 'Einstellungen › Chat'); link.href = '/settings/chat';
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
            if (!now) { choose(people[0], r.canWrite); select.value = people[0].account; conv.focus(); }
            // Hat der Benutzer inzwischen selbst geschrieben, gibt es jetzt eine Unterhaltung.
            else if (now.chat && !conv.id) choose(now, r.canWrite);
            select.onchange = () => { choose(people.find(p => p.account === select.value), r.canWrite); load(); conv.focus(); };
        }
        timer = every(10000, load);
        return { close };
    }

    // ---- Seite „Chat“ ----
    const inbox = document.querySelector('[data-chat-inbox]');
    if (!inbox) return;
    const list = inbox.querySelector('[data-chat-list]'), pane = inbox.querySelector('[data-chat-pane]'), search = inbox.querySelector('[data-chat-search]'), tabs = [...inbox.querySelectorAll('[data-tab]')];
    const query = new URLSearchParams(location.search);
    let tab = tabs.some(t => t.dataset.tab === query.get('tab')) ? query.get('tab') : 'open', chosen = query.get('id'), sign = '', first = true;
    const head = el('div', 'ih'), conv = conversation({ change: header, read: () => poll.now() });
    const fit = () => { const main = inbox.closest('main'), below = parseFloat(getComputedStyle(main).paddingBottom) || 0; inbox.style.height = Math.max(420, innerHeight - inbox.getBoundingClientRect().top - scrollY - below) + 'px'; };
    addEventListener('resize', fit); fit();
    const keepUrl = () => { const q = new URLSearchParams(); if (tab !== 'open') q.set('tab', tab); if (chosen) q.set('id', chosen); history.replaceState(null, '', '/chat' + (q.size ? '?' + q : '')); };

    let shown = '';
    function header(d) {
        const now = JSON.stringify([d.id, d.name, d.online, d.done, d.owner, d.mine, d.canWrite, d.site, d.customer]);
        if (now === shown) return;
        shown = now;
        const link = el('a', null, d.hostname); link.href = '/devices/' + d.device;
        const act = (url, text) => async () => { try { await post(`/${d.id}/${url}`); if (text) toast(text, 'ok'); shown = ''; conv.refresh(); poll.now(); } catch (x) { toast(x.message, 'error'); } };
        const back = button('', I.left, 'icon-button iback', () => { chosen = null; keepUrl(); sign = ''; empty(); poll.now(); }); back.setAttribute('aria-label', 'Zur Liste');
        const remote = el('form', null, button('Fernwartung', I.remote, 'button secondary', () => remote.requestSubmit())), check = el('input');
        remote.method = 'post'; remote.action = `/devices/${d.device}?handler=Remote`; remote.target = 'bastion-remote-' + d.device.replaceAll('-', ''); remote.dataset.popup = 'max';
        check.type = 'hidden'; check.name = '__RequestVerificationToken'; check.value = token(); remote.append(check);
        head.replaceChildren(...[back, el('div', 'iwho', el('strong', null, d.name), el('div', 'muted fine', link, [d.customer, d.site].filter(Boolean).map(t => ' · ' + t).join(''), ` · ${d.account}`)),
            el('span', 'status ' + (d.online ? 'online' : 'offline'), d.online ? 'Online' : 'Offline'), el('span', 'remote-spacer'), d.canRemote && d.online && remote,
            ...(d.canWrite ? [d.done ? button('Wieder öffnen', I.back, 'button secondary', act('reopen')) : button('Erledigt', I.done, 'button secondary', act('done', 'Als erledigt abgelegt. Schreibt der Benutzer wieder, ist die Unterhaltung wieder offen.')),
                !d.mine && !d.done && button('Übernehmen', I.user, 'button', act('take'))] : [])].filter(Boolean));
    }
    const empty = () => { conv.stop(); shown = ''; inbox.classList.remove('has'); pane.replaceChildren(el('div', 'inone muted', icon(I.chat), 'Wähle links eine Unterhaltung.')); };
    function choose(id) {
        chosen = id; keepUrl(); shown = ''; sign = '';
        inbox.classList.add('has');
        head.replaceChildren(); pane.replaceChildren(head, conv.root);
        conv.show(id);
        poll?.now();
    }
    function row(r) {
        const b = el('button', 'ci' + (r.id === chosen ? ' act' : ''), el('span', 'avatar', r.name.split(/[\s.]+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase()),
            el('div', null, el('div', 'ci1', el('strong', null, r.name), el('span', null, short(r.at))), el('div', 'ci2', [r.hostname, r.customer].filter(Boolean).join(' · ')),
                el('div', 'ci3', el('span', null, r.preview), r.waiting ? el('span', 'badge warn', r.waiting) : r.owner && !r.mine && el('span', 'badge outline', r.owner), r.unread > 0 && el('b', null, String(r.unread)))));
        b.type = 'button';
        b.addEventListener('click', () => { choose(r.id); conv.focus(); });
        return b;
    }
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
            list.replaceChildren(...r.rows.length ? r.rows.map(row) : [el('p', 'muted iempty', search.value.trim() ? 'Nichts gefunden.' : { open: 'Keine offenen Unterhaltungen.', mine: 'Du hast keine Unterhaltung übernommen.', done: 'Noch nichts erledigt.' }[tab])]);
            list.scrollTop = y;
            if (focus) list.querySelector('.act')?.focus({ preventScroll: true });
        }
        if (first && !chosen && r.rows.length && innerWidth > 900) { first = false; choose(r.rows[0].id); return; }
        first = false;
    }
    tabs.forEach(t => t.addEventListener('click', () => { tab = t.dataset.tab; sign = ''; keepUrl(); poll.now(); }));
    let typing = 0;
    search.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => poll.now(), 200); });
    let poll = null;
    if (chosen) choose(chosen); else empty();
    poll = every(5000, load);
})();
