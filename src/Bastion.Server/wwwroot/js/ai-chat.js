// KI-Chat (ab 0.113.0). Die Antwort entsteht auf dem Server und läuft dort weiter, auch wenn niemand zusieht. Diese Seite liest nur mit.
// Adressen: /assistant#Kennung öffnet einen Chat, #Kennung:Nachricht springt darin an eine Stelle, #ask=art:Kennung fragt zu einem Gerät, Check oder Lauf.
(() => {
    'use strict';
    const root = document.querySelector('[data-ai-chat]');
    if (!root) return;
    const { el, icon, button, iconButton, token, copy, field, input, check } = window.bastionDom, { item } = window.bastionMenu;
    const $ = name => root.querySelector(`[data-ai-${name}]`);
    const [flow, list, title, model, form, text, send, where, side, find, bar, foot, chips, more, state, locked, usage] = ['flow', 'list', 'title', 'model', 'form', 'text', 'send', 'where', 'side', 'find', 'bar', 'foot', 'chips', 'more', 'state', 'locked', 'usage'].map($);
    const Paths = {
        keep: 'M12 3l1.8 4.7L18.5 9.5 13.8 11.3 12 16l-1.8-4.7L5.5 9.5l4.700-1.800zM19 15v6M16 18h6',
        up: 'M12 19V5M6 11l6-6 6 6', stop: 'M7 7h10v10H7z', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', dots: 'M5 12h.01M12 12h.01M19 12h.01',
        pin: 'M9 4h6l-1 6 4 3v2H6v-2l4-3zM12 15v6', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7-10-7-10-7zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z', lock: 'M6 11h12v9H6zM9 11V8a3 3 0 0 1 6 0v3', again: 'M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5', back: 'M9 7L4 12l5 5M4 12h11a5 5 0 0 1 0 10',
        load: 'M12 4v11M7 11l5 5 5-5M5 20h14', note: 'M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6', script: 'M8 6l-5 6 5 6M16 6l5 6-5 6', close: 'M6 6l12 12M18 6L6 18', list: 'M4 6h16M4 12h16M4 18h16', tick: 'M5 12l5 5 9-10',
    };
    const own = (node, words) => { node.translate = false; if (words !== undefined) node.textContent = words; return node; };
    const small = (path, label, click) => iconButton(path, label, click);
    const post = (url, body, signal) => fetch('/api/ai' + url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify(body || {}), signal });
    const get = async url => { const r = await fetch('/api/ai' + url, { cache: 'no-store' }); return r.ok ? r.json() : null; };
    const failed = async r => (await r.json().catch(() => null))?.error || (r.status === 404 ? 'Den Chat gibt es nicht mehr.' : r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
    /** Schickt etwas und sagt, wenn es nicht geklappt hat. */
    async function act(url, body) {
        const r = await post(url, body).catch(() => null);
        if (r?.ok) return r.status === 204 ? true : r.json();
        window.bastionToast(r ? await failed(r) : 'Bastion ist nicht erreichbar.', 'error');
        return null;
    }
    // Neben einer anderen Seite (ai-dock.js) bleiben die Chats in der Leiste, alles andere geht im großen Fenster auf.
    const Side = !!root.dataset.side, Here = '/assistant' + (Side ? '?side=1' : '');
    const tell = data => { if (Side && window.parent !== window) window.parent.postMessage(data, location.origin); };
    const at = id => { history.replaceState(null, '', Here + (id ? '#' + id : '')); tell({ bastionAi: 'chat', id: id || '' }); if (Side) $('big').href = '/assistant' + (id ? '#' + id : ''); };
    const Guid = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

    let chat = null, info = null, running = false, reader = null, tab = 'mine', rows = [], picking = null, names = {}, topic = null, redo = null, files = [], prompts = null;

    // ---- Verlauf ----
    const Names = { find_functions: 'Sucht Funktionen', describe_function: 'Sieht nach, was eine Funktion braucht', read: 'Liest', plan_change: 'Plant eine Änderung', change: 'Ändert', execute_change: 'Führt eine Änderung aus', run_command: 'Führt einen KI-Befehl aus', search: 'Sucht', list_customers: 'Liest die Kunden', list_devices: 'Liest die Geräte', get_device: 'Liest ein Gerät', list_checks: 'Liest die Checks', list_alarms: 'Liest die Alarme', list_software_updates: 'Liest die Updates', list_vulnerabilities: 'Liest die Schwachstellen', list_activity: 'Liest das Activity Feed', list_ai_commands: 'Liest die KI-Befehle' };
    const Decided = { yes: 'Ausgeführt', no: 'Abgelehnt', failed: 'Fehlgeschlagen', late: 'Abgelaufen', direct: 'Ohne Rückfrage ausgeführt' };
    const Tones = { yes: 'ok', failed: 'bad', direct: 'warn' };
    const near = () => flow.scrollHeight - flow.scrollTop - flow.clientHeight < 120;
    const down = () => { flow.scrollTop = flow.scrollHeight; };
    function add(node, id) { const stay = near(); if (id) node.dataset.message = id; flow.querySelector('.ai-hello')?.remove(); const wait = flow.querySelector(':scope > .ai-wait'); if (wait && !node.matches('.ai-wait')) wait.before(node); else flow.append(node); if (stay) down(); return node; }
    const has = id => id && flow.querySelector(`:scope > [data-message="${id}"]`);
    const size = n => n < 1024 * 1024 ? `${Math.max(1, Math.round(n / 1024))} KB` : `${(n / 1024 / 1024).toLocaleString(bastionLang.dates, { maximumFractionDigits: 1 })} MB`;

    function filed(f) {
        const a = own(el('a', 'ai-file'));
        a.href = '/api/ai/files/' + f.id;
        if (f.kind === 'image') { const i = el('img'); i.src = a.href; i.alt = f.name; i.loading = 'lazy'; a.target = '_blank'; a.rel = 'noopener'; a.classList.add('pic'); a.append(i); a.title = f.name; }
        else { a.download = f.name; a.append(icon(Paths.note), el('span', '', f.name), el('small', 'muted', size(f.size))); }
        return a;
    }
    function about(t) { const a = own(el('a', 'ai-topic', t.title)); a.href = t.href; return a; }
    function mine(m) {
        const box = el('div', 'ai-ask');
        if (m.topic) box.append(about(m.topic));
        if (m.files?.length) box.append(el('div', 'ai-files', ...m.files.map(filed)));
        if (m.text) box.append(own(el('div', 'ai-mine', m.text)));
        const tools = el('div', 'ai-do');
        tools.append(small(Paths.pen, 'Frage ändern', () => change(box, m)), small(Paths.copy, 'Kopieren', () => copy(m.text || '')));
        box.append(tools);
        return add(box, m.id);
    }
    const wrong = (words, id) => has(id) || add(el('p', 'notice warn-box', words), id);
    let steps = new Map();
    function step(call) {
        if (steps.has(call.id)) return;
        const last = [...flow.children].filter(c => !c.matches('.ai-wait')).at(-1);
        const box = last?.matches('.ai-steps') ? last : add(el('div', 'ai-steps'));
        const row = el('span', 'ai-step busy', el('b', '', Names[call.name] || call.name), call.about ? own(el('code', '', call.about)) : null);
        steps.set(call.id, row);
        box.append(row);
        if (near()) down();
    }
    function used(id, ok) { const row = steps.get(id); if (row) { row.classList.remove('busy'); row.classList.toggle('bad', !ok); } }
    function learn(more) { if (more) Object.assign(names, more); }
    function plan(p, id) {
        if (has(id)) return;
        const done = p.state === 'direct' || p.state === 'failed' && !p.until;
        const box = el('section', 'ai-plan' + (p.danger ? ' danger' : '') + (p.state === 'direct' ? ' direct' : ''), el('strong', '', done || p.state === 'direct' ? 'Das hat die KI geändert' : 'Soll Bastion das ausführen?'), own(el('pre', '', p.text)));
        if (p.script && !!root.dataset.commands) box.append(button('Als KI-Befehl speichern', 'secondary small ai-keep', () => keep(p.script)));
        if (p.state) box.append(el('span', 'badge ' + (Tones[p.state] || 'outline'), Decided[p.state]), back(p.state, p.text));
        else if (info && !info.mine) box.append(el('span', 'badge outline', 'Wartet auf den Besitzer'));
        else {
            const yes = button('Ausführen', 'small' + (p.danger ? ' danger' : ''), () => decide(id, true)), no = button('Ablehnen', 'secondary small', () => decide(id, false));
            box.append(el('div', 'ai-plan-do', yes, no, el('span', 'muted fine', 'Gilt bis ', new Date(p.until).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' }))));
        }
        add(box, id);
    }
    function settled(id, how) { const box = has(id); box?.querySelector('.ai-plan-do')?.replaceWith(el('span', 'badge ' + (Tones[how] || 'outline'), Decided[how]), back(how, box.querySelector('pre').textContent)); }
    /** „Rückgängig machen“ ist eine Frage an die KI wie jede andere. Ob und wie es geht, sieht sie sich erst an, und ändern darf sie auch dabei nur auf dem üblichen Weg. */
    function back(how, words) {
        if (how !== 'yes' && how !== 'direct' || info && (!info.mine || info.deleted)) return '';
        return button('Rückgängig machen', 'link-button ai-undo', () => {
            if (running) { window.bastionToast('Warte, bis die Antwort fertig ist.', 'warn'); return; }
            text.value = bastionSay('Mach diese Änderung rückgängig. Sieh erst nach, wie es jetzt ist, und sag mir, wenn es nicht geht:') + '\n\n' + words.trim().slice(0, 1500); grow(); form.requestSubmit();
        });
    }

    // ---- Eine Antwort und was sich damit machen lässt ----
    const Kinds = { powershell: 'ps1', ps1: 'ps1', posh: 'ps1', pwsh: 'ps1', bash: 'sh', sh: 'sh', shell: 'sh', zsh: 'sh', cmd: 'cmd', bat: 'cmd', batch: 'cmd', python: 'py', json: 'json', yaml: 'yml', yml: 'yml', xml: 'xml', csv: 'csv', sql: 'sql', ini: 'ini', html: 'html' };
    function save(words, name) {
        // Windows PowerShell und Excel lesen Umlaute nur mit BOM richtig, eine Shell unter Linux stolpert darüber.
        const windows = /\.(ps1|cmd|csv|txt)$/.test(name), a = el('a');
        a.href = URL.createObjectURL(new Blob([(/\.(ps1|csv|txt)$/.test(name) ? '\ufeff' : '') + words.replace(/\r?\n/g, windows ? '\r\n' : '\n')], { type: 'text/plain' })); a.download = name; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    }
    const stamp = () => new Date().toISOString().slice(0, 16).replace(/[T:]/g, '-');
    /** Öffnet auf der Seite „KI-Befehle“ einen neuen Befehl mit diesem Skript. Gespeichert und für die KI freigegeben wird er erst dort. */
    function keep(s) {
        sessionStorage.setItem('bastion.command.new', JSON.stringify({ name: (s.name || info?.title || '').slice(0, 100), windowsShell: s.shell === 'cmd' ? 'cmd' : 'powershell', [s.os]: s.script }));
        window.open('/ai-commands?new=ai', '_blank');
        sessionStorage.removeItem('bastion.command.new');
    }
    function tools(code, spoken) {
        const kind = Kinds[spoken], shell = { ps1: 'powershell', sh: 'bash', cmd: 'cmd' }[kind];
        return [
            shell && !!root.dataset.library ? small(Paths.script, 'In die Bibliothek übernehmen', () => {
                // Die Bibliothek öffnet damit ein neues Skript. Gespeichert und freigegeben wird es dort.
                sessionStorage.setItem('bastion.library.new', JSON.stringify({ name: info?.title?.slice(0, 100) || '', description: bastionSay('Aus dem KI-Chat'), jobs: true, definition: { shell, script: code, platforms: [shell === 'bash' ? 'linux' : 'windows'] } }));
                window.open('/library?new=ai', '_blank');
                sessionStorage.removeItem('bastion.library.new');
            }) : null,
            shell && !!root.dataset.commands ? small(Paths.keep, 'Als KI-Befehl speichern', () => keep({ shell, script: code, os: shell === 'bash' ? 'linux' : 'windows' })) : null,
            small(Paths.load, 'Als Datei speichern', () => save(code, `bastion-${stamp()}.${kind || 'txt'}`)), small(Paths.copy, 'Kopieren', () => copy(code)),
        ].filter(Boolean);
    }
    const draw = words => window.bastionAiLinks(window.bastionAiText(words, tools), names);
    function finish(box, m) {
        box.querySelector(':scope > .ai-do')?.remove();
        for (const grid of box.querySelectorAll('.ai-grid')) window.bastionAiTable(grid, words => save(words, `ki-chat-${stamp()}.csv`));
        const parts = [small(Paths.copy, 'Kopieren', () => copy(m.text)), small(Paths.load, 'Als Datei speichern', () => save(m.text, `ki-chat-${stamp()}.md`))];
        if (!!root.dataset.notes) parts.push(small(Paths.note, 'Als Notiz an ein Gerät', () => note(m.text)));
        parts.push(Object.assign(small(Paths.again, 'Neu antworten lassen', () => again(box)), { className: 'icon-button ai-again' }));
        const tokens = (m.input || 0) + (m.output || 0);
        box.append(el('div', 'ai-do', ...parts, own(el('small', 'muted', [m.model, tokens ? `${tokens.toLocaleString(bastionLang.dates)} Tokens` : ''].filter(Boolean).join(' · ')))));
    }
    function said(m) { const box = add(own(el('div', 'ai-said', draw(m.text))), m.id); finish(box, m); return box; }

    async function note(words) {
        const d = window.bastionDialog('Als Notiz an ein Gerät', 'ai-dialog'), q = input('', { type: 'search', placeholder: 'Gerät suchen …' }), hits = el('div', 'ai-hits'), body = input(words, { lines: 8 });
        let pick = null, wait = 0;
        const show = found => hits.replaceChildren(...found.map(h => { const l = el('label', 'ai-hit'), r = el('input'); r.type = 'radio'; r.name = 'device'; r.checked = pick === h.id; r.addEventListener('change', () => { pick = h.id; d.ok.disabled = false; }); l.append(r, own(el('span', '', el('strong', '', h.title), el('small', 'muted block', h.sub || '')))); return l; }));
        const look = async () => {
            const r = await fetch('/api/search?area=device&q=' + encodeURIComponent(q.value.trim()), { cache: 'no-store' }).catch(() => null);
            const found = r?.ok ? await r.json() : [];
            show((found.hits || found).filter(h => /^\/devices\/[0-9a-f-]{36}/.test(h.href)).slice(0, 8).map(h => ({ id: h.href.slice(9, 45), title: h.title, sub: h.sub })));
        };
        q.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(look, 250); });
        d.content.append(field('Gerät', q), hits, field('Notiz', body, 'Kommt unter das, was dort schon steht.'));
        d.ok.textContent = 'Hinzufügen'; d.ok.disabled = true;
        // Steht im Chat fest, um welches Gerät es geht, ist es schon ausgewählt.
        const at = [...Object.entries(names)].filter(([, href]) => href.startsWith('/devices/')).filter(([n]) => words.includes(n)).slice(0, 8);
        if (at.length) { pick = at.length === 1 ? at[0][1].slice(9, 45) : null; d.ok.disabled = !pick; show(at.map(([n, href]) => ({ id: href.slice(9, 45), title: n }))); } else look();
        d.ok.addEventListener('click', async () => { d.ok.disabled = true; if (await act('/note', { device: pick, text: body.value })) { d.d.close(); window.bastionToast('Notiz gespeichert.', 'ok', 5000, { link: { href: '/devices/' + pick } }); } else d.ok.disabled = false; });
    }

    function hello() {
        const tries = ['Welche Geräte sind gerade offline?', 'Welche Alarme sind offen, und was ist am dringendsten?', 'Auf welchen Geräten fehlen wichtige Updates?'];
        const one = (label, words, foreign) => { const b = button(label, 'secondary', () => { text.value = words; grow(); if (foreign) text.focus(); else form.requestSubmit(); }); if (foreign) b.translate = false; return b; };
        flow.replaceChildren(el('div', 'ai-hello', el('h2', '', 'Was möchtest du wissen?'), el('p', 'muted', !!root.dataset.direct ? 'Lesen und ändern darf die KI sofort, mit deinen Rechten und ohne Rückfrage.' : 'Lesen darf die KI sofort. Will sie etwas ändern, siehst du erst den Plan und entscheidest.'),
            el('div', 'ai-tries', ...(prompts?.prompts || []).slice(0, 8).map(p => one(p.title, p.text, true)), ...(prompts?.prompts.length > 3 || topic ? [] : tries.map(t => one(t, bastionSay(t)))))));
    }

    // ---- Mitlesen ----
    const Wait = () => flow.querySelector(':scope > .ai-wait') || add(el('p', 'ai-wait', 'Denkt nach'));
    /** Liest Zeile für Zeile, während die Antwort entsteht. Bricht das Lesen ab, läuft die Antwort trotzdem weiter. */
    async function follow(open, failedBack) {
        reader?.abort();
        const stop = reader = new AbortController();
        const here = () => reader === stop;
        busy(true);
        let answer = null, whole = '', over = false, lost = false;
        Wait();
        try {
            const r = await open(stop.signal);
            if (!r.ok) { const why = await failed(r); if (here()) { failedBack?.(); wrong(why); over = true; } return; }
            const lines = r.body.pipeThrough(new TextDecoderStream()).getReader();
            let rest = '';
            for (;;) {
                const { done, value } = await lines.read();
                if (done) break;
                if (!here()) return;
                const parts = (rest + value).split('\n');
                rest = parts.pop();
                for (const part of parts.filter(Boolean)) {
                    const e = JSON.parse(part);
                    if (e.t === 'chat') {
                        if (chat !== e.id) { chat = e.id; info = { mine: true, title: '' }; at(chat); headline(); }
                        const asked = [...flow.querySelectorAll(':scope > .ai-ask')].at(-1);
                        if (asked && !asked.dataset.message) { asked.dataset.message = e.message; asked.given.id = e.message; }
                        if (tab !== 'mine') pickTab('mine'); else chats();
                    }
                    else if (e.t === 'text') {
                        const stay = near();
                        if (!answer) { whole = ''; answer = add(own(el('div', 'ai-said'))); }
                        whole += e.d;
                        answer.replaceChildren(draw(whole));
                        if (stay) down();
                    }
                    else if (e.t === 'turn') { if (answer) { answer.dataset.message = e.id; finish(answer, { id: e.id, text: whole, model: e.model, input: e.input, output: e.output }); } answer = null; }
                    else if (e.t === 'tool') step(e);
                    else if (e.t === 'used') { learn(e.links); used(e.id, e.ok); }
                    else if (e.t === 'plan') plan(e, e.message);
                    else if (e.t === 'decided') settled(e.message, e.state);
                    else if (e.t === 'error') wrong(e.text, e.id);
                    else if (e.t === 'done') over = true;
                }
            }
            lost = !over;
        } catch (x) { if (x.name !== 'AbortError') lost = true; else return; }
        finally {
            if (here()) {
                reader = null;
                if (lost && chat) { const id = chat; setTimeout(() => { if (chat === id && !reader) load(id, null, true); }, 2000); }
                else {
                    if (lost) { failedBack?.(); wrong('Die Verbindung zu Bastion ist abgerissen.'); }
                    flow.querySelector(':scope > .ai-wait')?.remove();
                    for (const row of steps.values()) row.classList.remove('busy');
                    busy(false); spent();
                    missed = !visible();
                    // Erst gelesen, dann die Liste: Sonst holt sie noch die alte Zahl.
                    seen().then(chats);
                }
            }
        }
    }
    function busy(on) {
        running = on;
        send.replaceChildren(icon(on ? Paths.stop : Paths.up));
        send.setAttribute('aria-label', on ? 'Stopp' : 'Senden');
        root.classList.toggle('ai-busy', on);
        for (const b of flow.querySelectorAll('.ai-plan button')) b.disabled = on;
    }
    const decide = (message, yes) => { if (!running) follow(signal => post(`/chats/${chat}/decide`, { message, yes }, signal)); };
    /** Gesehen ist eine Antwort erst, wenn die Seite wirklich zu sehen ist. */
    async function seen() {
        if (!chat || !info?.mine || !visible()) return;
        try { await post(`/chats/${chat}/seen`); } catch { return; }
        window.bastionAiNews?.(); tell({ bastionAi: 'news' });
    }
    /** Der Chat an der Seite lebt weiter, wenn man ihn schließt. Zu sehen ist er dann nicht. */
    const visible = () => !document.hidden && !(Side && window.frameElement?.parentElement?.hidden);
    let missed = false;
    /** Wieder zu sehen: Was hier schon steht, ist jetzt gelesen. Kam die Antwort über ein anderes Gerät, wird sie erst geholt. */
    async function back() {
        if (running || !visible()) return;
        if (!missed) {
            await chats();
            const now = rows.find(c => c.id === chat);
            if (now?.mine && (now.unread || now.running) && !running && !redo) load(chat, null, true);
            return;
        }
        missed = false;
        await seen(); chats();
    }
    document.addEventListener('visibilitychange', back);
    window.bastionAiBack = back;
    window.bastionAiOpen = id => id === chat && visible();

    // ---- Schreiben ----
    const chosen = () => { const [provider, ...name] = model.value.split('|'); return { provider, model: name.join('|') }; };
    const after = box => { const all = [...flow.children]; return all.slice(all.indexOf(box) + 1); };
    async function dropAfter(box, question) {
        const later = after(box);
        if (!later.length) return true;
        const did = later.some(n => n.matches('.ai-plan') && n.querySelector('.badge.ok, .badge.warn'));
        return window.bastionConfirm(question + (did ? ' ' + bastionSay('Was dabei schon ausgeführt wurde, bleibt ausgeführt.') : ''), { ok: 'Weiter' });
    }
    function change(box, m) {
        if (running) return;
        redo = { box, id: box.dataset.message };
        text.value = m.text || ''; grow(); drawChips(); text.focus();
    }
    async function again(box) {
        if (running) return;
        const all = [...flow.children], ask = all.slice(0, all.indexOf(box)).reverse().find(n => n.matches('.ai-ask'));
        if (!ask?.dataset.message || !await dropAfter(ask, 'Neu antworten lassen? Diese Antwort und alles danach wird gelöscht.')) return;
        after(ask).forEach(n => n.remove());
        ask_({ redo: Number(ask.dataset.message), text: '' });
    }
    const ask_ = (body, back) => follow(signal => post('/ask', { chat, ...chosen(), ...body }, signal), back);

    form.addEventListener('submit', async e => {
        e.preventDefault();
        if (running) { post(`/chats/${chat}/stop`); return; }
        const words = text.value.trim(), ready = files.filter(f => f.id);
        if (files.some(f => !f.id)) { window.bastionToast('Die Datei lädt noch hoch.'); return; }
        if (!words && !ready.length) return;
        if (redo) {
            const { box, id } = redo;
            if (!words || !await dropAfter(box, 'Frage ändern? Die Antwort darauf und alles danach wird gelöscht.')) return;
            redo = null; text.value = ''; grow(); drawChips();
            after(box).forEach(n => n.remove());
            box.given.text = words;
            box.querySelector('.ai-mine')?.replaceChildren(words);
            ask_({ redo: Number(id), text: words });
            return;
        }
        if (ready.some(f => f.kind !== 'text')) {
            const can = await skills(), no = ready.find(f => can && !can[f.kind]);
            if (no) { window.bastionToast(no.kind === 'pdf' ? 'Dieses Modell kann keine PDF-Dateien lesen. Nimm ein anderes, zum Beispiel von Claude oder OpenAI.' : 'Dieses Modell kann keine Bilder sehen. Nimm ein anderes.', 'error'); return; }
        }
        const m = { text: words, topic, files: ready }, box = mine(m), kept = [topic, files];
        box.given = m;
        text.value = ''; topic = null; files = []; grow(); drawChips(); down();
        ask_({ text: words, files: ready.map(f => f.id), topic: m.topic ? { kind: m.topic.kind, id: m.topic.id } : null }, () => { box.remove(); text.value = words; [topic, files] = kept; grow(); drawChips(); });
    });
    const grow = () => { text.style.height = 'auto'; text.style.height = Math.min(text.scrollHeight, 220) + 'px'; };
    text.addEventListener('input', grow);
    text.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && !running) { e.preventDefault(); form.requestSubmit(); } else if (e.key === 'Escape' && redo) { redo = null; text.value = ''; grow(); drawChips(); } });

    // ---- Dateien ----
    function drawChips() {
        const chip = (cls, label, drop, node) => el('span', 'ai-chip ' + cls, node, own(el('span', '', label)), iconButton(Paths.close, 'Entfernen', drop));
        chips.replaceChildren(...[
            redo && el('span', 'ai-chip edit', icon(Paths.pen), 'Du änderst eine Frage', iconButton(Paths.close, 'Doch nicht', () => { redo = null; text.value = ''; grow(); drawChips(); })),
            topic && chip('topic', topic.title, () => { topic = null; drawChips(); }, icon(Paths.pin)),
            ...redo ? [] : files.map(f => { let pic = icon(Paths.note); if (f.url) { pic = el('img'); pic.src = f.url; pic.alt = ''; } const c = chip(f.id ? '' : 'busy', f.name, () => { files = files.filter(x => x !== f); if (f.id) post(`/files/${f.id}/delete`); drawChips(); }, pic); return c; }),
        ].filter(Boolean));
        chips.hidden = !chips.children.length;
        $('sends').hidden = !files.length || !where.querySelector('strong');
    }
    /** Fotos vom Handy sind größer, als ein Modell sie braucht. */
    async function shrink(file) {
        if (!/^image\/(png|jpeg|webp|bmp|gif|avif|heic)$/.test(file.type)) return file;
        const pic = await createImageBitmap(file).catch(() => null);
        if (!pic) return file;
        const most = 2000, by = Math.min(1, most / Math.max(pic.width, pic.height));
        if (by === 1 && file.size < 4 * 1024 * 1024 && /png|jpeg|webp|gif/.test(file.type)) return file;
        const c = el('canvas'); c.width = Math.round(pic.width * by); c.height = Math.round(pic.height * by);
        const g = c.getContext('2d'); g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height); g.drawImage(pic, 0, 0, c.width, c.height);
        const blob = await new Promise(done => c.toBlob(done, 'image/jpeg', .9));
        return blob ? new File([blob], file.name.replace(/\.\w+$/, '') + '.jpg', { type: 'image/jpeg' }) : file;
    }
    async function attach(list) {
        if (info && !info.mine || redo) return;
        for (const file of list) {
            if (files.length >= 10) { window.bastionToast('Mehr als 10 Dateien auf einmal gehen nicht.', 'error'); break; }
            const f = { name: file.name || 'Bild.png', url: file.type.startsWith('image/') ? URL.createObjectURL(file) : null };
            files.push(f); drawChips();
            const data = new FormData();
            const smaller = await shrink(file);
            data.append('file', smaller, smaller.name || f.name);
            const r = await fetch('/api/ai/files', { method: 'POST', headers: { RequestVerificationToken: token() }, body: data }).catch(() => null);
            if (r?.ok) Object.assign(f, await r.json());
            else { files = files.filter(x => x !== f); window.bastionToast(r ? r.status === 413 ? 'Die Datei ist zu groß. Bilder gehen bis 5 MB, PDF bis 20 MB, Text bis 2 MB.' : await failed(r) : 'Bastion ist nicht erreichbar.', 'error'); }
            drawChips();
        }
        text.focus();
    }
    const box = $('file');
    $('attach').addEventListener('click', () => box.click());
    box.addEventListener('change', () => { attach([...box.files]); box.value = ''; });
    text.addEventListener('paste', e => { const got = [...e.clipboardData?.files || []]; if (got.length) { e.preventDefault(); attach(got); } });
    const main = root.querySelector('.ai-main'), carries = e => [...e.dataTransfer?.types || []].includes('Files');
    main.addEventListener('dragover', e => { if (carries(e)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; main.classList.add('ai-drop'); } });
    main.addEventListener('dragleave', e => { if (!main.contains(e.relatedTarget)) main.classList.remove('ai-drop'); });
    main.addEventListener('drop', e => { main.classList.remove('ai-drop'); if (carries(e)) { e.preventDefault(); attach([...e.dataTransfer.files]); } });

    // ---- Modell ----
    const Kept = 'bastion.ai.model', known = new Map();
    async function skills() {
        const key = model.value;
        if (!known.has(key)) { const c = chosen(), can = await get(`/can?provider=${c.provider}&model=${encodeURIComponent(c.model)}`).catch(() => null); if (can) known.set(key, can); }
        return known.get(key);
    }
    function places() {
        const host = model.selectedOptions[0]?.dataset.where;
        where.replaceChildren(...(host ? ['Was die KI nachsieht, geht an ', own(el('strong', '', host)), model.selectedOptions[0].dataset.hide ? ', Kundennamen und Adressen nur als Platzhalter.' : '.'] : ['Bleibt im eigenen Netz.']));
        drawChips();
    }
    model.addEventListener('change', () => { try { localStorage.setItem(Kept, model.value); } catch { /* geht auch ohne */ } places(); });
    const choose = value => { if (value && [...model.options].some(o => o.value === value)) { model.value = value; model.dispatchEvent(new Event('bastion:set', { bubbles: true })); } places(); };

    // ---- Die Liste ----
    const day = at => new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    let asked = 0;
    async function chats() {
        const n = ++asked, q = find.value.trim();
        const r = await get(`/chats?tab=${tab}${q ? '&find=' + encodeURIComponent(q) : ''}`).catch(() => null);
        if (!r || n !== asked) return;
        rows = r.chats;
        const now = rows.find(c => c.id === chat);
        if (now && info) { info.title = now.title; info.public = now.public; info.pinned = now.pinned; headline(); }
        foot.querySelector('[data-ai-trash]').hidden = tab === 'trash' || !r.trash;
        foot.querySelector('[data-ai-trash] b').textContent = r.trash;
        const none = q ? 'Nichts gefunden.' : { mine: 'Noch kein Chat.', public: 'Noch niemand hat einen Chat öffentlich gemacht.', trash: 'Der Papierkorb ist leer.' }[tab];
        list.replaceChildren(...rows.length ? rows.map(line) : [el('p', 'muted fine ai-none', none)]);
        if (tab === 'trash') list.prepend(el('div', 'ai-bin', el('p', 'muted fine', `Nach ${r.days} Tagen sind sie endgültig weg, samt ihren Dateien.`), rows.length ? button('Papierkorb leeren', 'secondary small', empty) : null));
        pickBar();
    }
    function line(c) {
        const open = el('a', '', own(el('span', 'ai-name', c.title)));
        if (Side) open.target = '_self'; open.href = `${Here}#${c.id}${c.hit ? ':' + c.hit.message : ''}`;
        if (c.pinned) open.prepend(icon(Paths.pin));
        if (c.hit) open.append(own(el('small', 'muted', c.hit.text)));
        else if (c.owner && !c.mine) open.append(own(el('small', 'muted', c.owner)));
        else if (c.owner) open.append(el('small', 'muted', 'Von dir'));
        else if (c.until) open.append(el('small', 'muted', `Weg am ${day(c.until)}`));
        const row = el('div', 'ai-row' + (c.id === chat ? ' active' : '') + (c.running ? ' busy' : ''), picking && c.mine ? tick(c) : null, open, c.public && tab === 'mine' ? Object.assign(el('span', 'ai-seen', icon(Paths.eye)), { title: 'Öffentlich' }) : null, c.unread ? el('b', 'nav-count', String(c.unread)) : null, iconButton(Paths.dots, 'Mehr', e => { const at = row.lastElementChild.getBoundingClientRect(); menu(c, at.left, at.bottom + 4); }));
        row.addEventListener('contextmenu', e => { e.preventDefault(); menu(c, e.clientX, e.clientY); });
        return row;
    }
    function menu(c, x, y) {
        const sections = c.until || tab === 'trash' ? [item('restore', Paths.back, 'Wiederherstellen') + item('pick', Paths.tick, 'Mehrere auswählen'), item('purge', Paths.bin, 'Endgültig löschen', '', 'danger')]
            : c.mine ? [item('name', Paths.pen, 'Umbenennen') + item('pin', Paths.pin, c.pinned ? 'Nicht mehr anpinnen' : 'Anpinnen') + item('public', c.public ? Paths.lock : Paths.eye, c.public ? 'Wieder privat machen' : 'Öffentlich machen') + item('copy', Paths.copy, 'Kopie anlegen'), item('pick', Paths.tick, 'Mehrere auswählen') + item('delete', Paths.bin, 'Löschen', '', 'danger')]
                : [item('copy', Paths.copy, 'Als eigenen Chat weiterführen')];
        window.bastionMenu(x, y, c.title, sections, what => run(what, c));
    }
    async function run(what, c) {
        const at = `/chats/${c.id}`;
        if (what === 'name') { const name = await window.bastionPrompt('Name des Chats', c.title); if (name) await act(at + '/name', { title: name }); }
        else if (what === 'pin') await act(at + '/pin', { on: !c.pinned });
        else if (what === 'public') {
            if (!c.public && !await window.bastionConfirm('Chat öffentlich machen? Alle, die den KI-Chat benutzen dürfen, können ihn lesen, mit deinem Namen. Darin können Angaben zu Kunden und Dateien stehen, für die sie sonst kein Recht haben.', { ok: 'Öffentlich machen' })) return;
            if (await act(at + '/public', { on: !c.public })) window.bastionToast(c.public ? 'Der Chat ist wieder privat.' : 'Der Chat ist jetzt öffentlich.', 'ok');
        }
        else if (what === 'copy') { const r = await act(at + '/copy'); if (r) { tab = 'mine'; pickTab('mine'); location.hash = r.id; } return; }
        else if (what === 'delete') await remove([c]);
        else if (what === 'restore') { if (await act(at + '/restore')) { window.bastionToast('Wiederhergestellt.', 'ok'); if (c.id === chat) load(c.id); } }
        else if (what === 'purge') await purge([c]);
        else if (what === 'pick') picking = new Map([[c.id, c]]);
        chats();
    }
    async function remove(some) {
        if (!await window.bastionConfirm(some.length === 1 ? `Chat „${some[0].title}“ löschen? Er kommt in den Papierkorb.` : `${some.length} Chats löschen? Sie kommen in den Papierkorb.`, { ok: 'Löschen' })) return false;
        for (const c of some) if (!await act(`/chats/${c.id}/delete`)) break;
        if (some.some(c => c.id === chat)) fresh();
        window.bastionAiNews?.();
        return true;
    }
    async function purge(some) {
        if (!await window.bastionConfirm(some.length === 1 ? `Chat „${some[0].title}“ endgültig löschen? Das lässt sich nicht zurücknehmen.` : `${some.length} Chats endgültig löschen? Das lässt sich nicht zurücknehmen.`, { ok: 'Endgültig löschen', danger: true })) return false;
        for (const c of some) if (!await act(`/chats/${c.id}/purge`)) break;
        if (some.some(c => c.id === chat)) fresh();
        return true;
    }
    async function empty() {
        if (!await window.bastionConfirm(`Papierkorb leeren? Alle ${rows.length} Chats darin sind danach endgültig weg.`, { ok: 'Endgültig löschen', danger: true })) return;
        if (await act('/trash/empty')) { if (info?.deleted) fresh(); chats(); }
    }
    // Mehrere auf einmal
    function tick(c) { const i = el('input'); i.type = 'checkbox'; i.checked = picking.has(c.id); i.setAttribute('aria-label', c.title); i.addEventListener('change', () => { if (i.checked) picking.set(c.id, c); else picking.delete(c.id); pickBar(); }); return i; }
    function pickBar() {
        bar.hidden = !picking;
        if (!picking) return;
        const some = [...picking.values()], done = async work => { if (await work !== false) { picking = null; chats(); } };
        const first = tab === 'trash' ? [button('Wiederherstellen', 'secondary small', () => done((async () => { for (const c of some) await act(`/chats/${c.id}/restore`); })())), button('Endgültig löschen', 'danger small', () => done(purge(some)))] : [button('Löschen', 'danger small', () => done(remove(some)))];
        for (const b of first) b.disabled = !some.length;
        bar.replaceChildren(el('span', 'muted fine', `${some.length} ausgewählt`), button('Alle', 'secondary small', () => { picking = new Map(rows.filter(c => c.mine).map(c => [c.id, c])); chats(); }), ...first, button('Fertig', 'secondary small', () => { picking = null; chats(); }));
    }
    function pickTab(which) {
        tab = which; picking = null;
        for (const b of root.querySelectorAll('[data-ai-tab]')) { b.classList.toggle('active', b.dataset.aiTab === tab); b.setAttribute('aria-selected', b.dataset.aiTab === tab); }
        chats();
    }
    for (const b of root.querySelectorAll('[data-ai-tab]')) b.addEventListener('click', () => { find.value = ''; pickTab(b.dataset.aiTab); });
    foot.querySelector('[data-ai-trash]').addEventListener('click', () => { find.value = ''; pickTab('trash'); });
    let typed = 0;
    find.addEventListener('input', () => { clearTimeout(typed); typed = setTimeout(chats, 250); });

    // ---- Ein Chat ----
    function headline() {
        own(title, info?.title || 'KI-Chat'); title.translate = !info?.title;
        state.replaceChildren(...[info?.public && el('span', 'badge info', 'Öffentlich'), info?.deleted && el('span', 'badge warn', 'Im Papierkorb')].filter(Boolean));
        more.hidden = !chat;
        const read = info && (!info.mine || info.deleted);
        form.hidden = !!read; locked.hidden = !read; root.classList.toggle('ai-read', !!read);
        if (read) locked.replaceChildren(...(info.deleted ? [el('span', '', 'Dieser Chat liegt im Papierkorb.'), button('Wiederherstellen', 'small', () => run('restore', { id: chat, title: info.title }))]
            : [el('span', '', 'Diesen Chat führt ', own(el('strong', '', info.owner || '–')), '. Du liest mit.'), button('Als eigenen Chat weiterführen', 'small', () => run('copy', { id: chat, title: info.title }))]));
    }
    more.addEventListener('click', () => { const at = more.getBoundingClientRect(); if (chat) menu({ id: chat, title: info.title || '', mine: info.mine, public: info.public, pinned: info.pinned, until: info.deleted }, at.left, at.bottom + 4); });
    function clear() { reader?.abort(); reader = null; busy(false); steps = new Map(); names = {}; redo = null; flow.replaceChildren(); }
    function fresh() { clear(); chat = null; info = null; at(null); hello(); headline(); drawChips(); chats(); side.classList.remove('open'); text.focus(); }
    async function load(id, jump, quiet) {
        const r = await fetch('/api/ai/chats/' + id, { cache: 'no-store' }).catch(() => null);
        if (!r?.ok) {
            if (quiet && !r) { setTimeout(() => { if (chat === id && !reader) load(id, jump, true); }, 5000); return; }
            if (r) window.bastionToast(await failed(r), 'error');
            fresh(); return;
        }
        const c = await r.json();
        clear();
        chat = c.id; if (Side) at(chat); info = { mine: c.mine, title: c.title, owner: c.owner, public: c.public, deleted: c.deleted };
        for (const m of c.messages) learn(m.links);
        for (const m of c.messages) {
            if (m.role === 'user') { m.files ??= []; mine(m).given = m; }
            else if (m.role === 'assistant') { if (m.text) said(m); for (const call of m.calls || []) { step(call); if (!c.running) steps.get(call.id).classList.remove('busy'); } }
            else if (m.role === 'tool') { used(m.call, !m.failed); if (m.plan) plan(m.plan, m.id); }
            else if (m.role === 'error') wrong(m.text, m.id);
        }
        choose(c.provider + '|' + c.model);
        headline();
        side.classList.remove('open');
        missed = !visible();
        if (c.running) chats(); else seen().then(chats);
        const spot = jump && has(jump);
        if (spot) { spot.scrollIntoView({ block: 'center' }); spot.classList.add('ai-spot'); setTimeout(() => spot.classList.remove('ai-spot'), 2500); } else down();
        if (c.running) follow(signal => fetch(`/api/ai/chats/${id}/live?after=${c.messages.at(-1)?.id ?? 0}`, { cache: 'no-store', signal }));
    }
    $('fresh').addEventListener('click', () => { topic = null; fresh(); });
    $('menu').addEventListener('click', () => side.classList.toggle('open'));

    // ---- Verbrauch ----
    async function spent() {
        const u = await get('/usage').catch(() => null);
        if (!u) return;
        const euro = n => n.toLocaleString(bastionLang.dates, { style: 'currency', currency: 'EUR' });
        usage.textContent = u.cost > 0 || u.limit > 0 ? `Diesen Monat ${euro(u.cost)}${u.limit > 0 ? ' von ' + euro(u.limit) : ''}` : `Diesen Monat ${u.tokens.toLocaleString(bastionLang.dates)} Tokens`;
        usage.dataset.tip = `${u.questions} Fragen, ${u.tokens.toLocaleString(bastionLang.dates)} Tokens`;
    }

    // ---- Vorlagen und feste Anweisungen ----
    const reload = async () => { prompts = await get('/prompts').catch(() => null) ?? prompts; if (!chat && !running) hello(); };
    $('prompts').addEventListener('click', async () => {
        await reload();
        if (!prompts) return;
        const d = window.bastionDialog('Vorlagen und feste Anweisungen', 'ai-dialog wide');
        const box = el('div', 'ai-prompts');
        const edit = p => {
            const name = input(p?.title ?? '', { max: 80 }), words = input(p?.text ?? '', { lines: 5, max: 8000 }), all = check('Für alle Benutzer', p?.all, null), err = el('p', 'notice warn-box'); err.hidden = true;
            const e = window.bastionDialog(p ? 'Vorlage ändern' : 'Neue Vorlage', 'ai-dialog');
            e.content.append(field('Name', name), field('Frage', words, 'Ein Klick auf die Vorlage schreibt sie ins Eingabefeld.'), prompts.shared ? all : '', err);
            e.ok.textContent = 'Speichern';
            e.ok.addEventListener('click', async () => { if (await act('/prompts', { id: p?.id ?? null, kind: 'prompt', title: name.value, text: words.value, all: all.input.checked })) { e.d.close(); await reload(); show(); } });
        };
        const show = () => box.replaceChildren(...(prompts.prompts.length ? prompts.prompts.map(p => {
            const use = own(button(p.title, 'link-button', () => { d.d.close(); text.value = p.text; grow(); text.focus(); })), may = !p.all || prompts.shared;
            return el('div', 'ai-prompt', el('div', '', use, own(el('small', 'muted block', p.text))), p.all ? el('span', 'badge outline', 'Für alle') : null, may && iconButton(Paths.pen, 'Ändern', () => edit(p)), may && iconButton(Paths.bin, 'Löschen', async () => { if (await window.bastionConfirm(`Vorlage „${p.title}“ löschen?`, { ok: 'Löschen' }) && await act(`/prompts/${p.id}/delete`)) { await reload(); show(); } }));
        }) : [el('p', 'muted', 'Noch keine Vorlage. Leg eine an für Fragen, die du öfter stellst, zum Beispiel „Prüf diesen Server“.')]));
        show();
        const rule = input(prompts.ownRule, { lines: 3, max: 8000 }), all = input(prompts.allRule, { lines: 3, max: 8000 }); all.disabled = !prompts.shared;
        d.content.append(el('div', 'ai-prompts-head', el('h3', '', 'Vorlagen'), button('Neue Vorlage', 'secondary small', () => edit(null))), box, el('h3', '', 'Feste Anweisungen'),
            el('p', 'muted fine', 'Die KI bekommt sie bei jeder Frage mit, zum Beispiel „Antworte kurz“. Es sind nur Hinweise und kein Schutz: Was sie darf, bestimmen allein die Rechte.'), field('Nur für mich', rule), prompts.shared || prompts.allRule ? field('Für alle Benutzer', all) : '');
        d.ok.textContent = 'Speichern';
        d.ok.addEventListener('click', async () => {
            if (rule.value !== prompts.ownRule && !await act('/prompts', { kind: 'rule', text: rule.value })) return;
            if (prompts.shared && all.value !== prompts.allRule && !await act('/prompts', { kind: 'rule', text: all.value, all: true })) return;
            d.d.close(); await reload(); window.bastionToast('Gespeichert.', 'ok');
        });
    });

    // ---- Fragen nach Zeitplan ----
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'];
    const clock = minute => `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`;
    const moment = iso => new Date(iso).toLocaleString(bastionLang.dates, { weekday: 'short', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
    const when = s => `${s.days === 127 ? bastionSay('Täglich') : s.days === 31 ? bastionSay('Montag bis Freitag') : Days.filter((_, i) => s.days >> i & 1).map(d => bastionSay(d)).join(', ')}, ${clock(s.minute)}`;
    $('schedules').addEventListener('click', async () => {
        let all = await get('/schedules').catch(() => null);
        if (!all) return;
        const d = window.bastionDialog('Fragen nach Zeitplan', 'wide'), box = el('div', 'ai-prompts');
        const again = async () => { all = await get('/schedules').catch(() => null) ?? all; show(); };
        function edit(s) {
            const e = window.bastionDialog(s ? 'Frage nach Zeitplan ändern' : 'Neue Frage nach Zeitplan', 'wide'), err = el('p', 'form-error');
            const name = input(s?.title, { max: 80, placeholder: 'Zum Beispiel „Alarme der Nacht“' }), words = input(s?.text, { lines: 4, max: 8000, placeholder: 'Zum Beispiel „Welche Alarme kamen seit gestern dazu, und was ist am dringendsten?“' });
            const which = model.cloneNode(true); which.removeAttribute('data-ai-model'); which.value = s ? `${s.provider}|${s.model}` : model.value; if (!which.value) which.selectedIndex = 0;
            const time = el('input'); time.type = 'time'; time.required = true; time.value = clock(s?.minute ?? 450);
            const days = Days.map((label, i) => check(label, s ? !!(s.days >> i & 1) : i < 5)), mail = check('Per E-Mail an mich', s ? s.mail : !all.mail), telegram = check('Per Telegram an mich', s ? s.telegram : false), on = check('Eingeschaltet', s?.enabled ?? true);
            for (const [box, no] of [[mail, all.mail], [telegram, all.telegram]]) if (no) { if (!box.input.checked) box.input.disabled = true; box.append(' ', el('small', 'muted', no)); }
            if (!all.mail) mail.append(' ', own(el('small', 'muted', all.email)));
            err.hidden = true;
            e.content.append(field('Name', name), field('Frage', words, 'Die KI liest dafür nur und ändert nichts, auch wenn Änderungen ohne Rückfrage an sind.'), field('Modell', which),
                el('div', 'field', el('span', 'field-label', 'Tage'), el('div', 'ai-days', ...days)), field('Uhrzeit', time, `${bastionSay('Zeitzone des Servers')}: ${all.zone}`),
                el('div', 'field', el('span', 'field-label', 'Antwort schicken'), mail, telegram, el('small', 'muted', 'Als Chat liegt jede Antwort auch hier. Der Inhalt geht über den gewählten Weg nach draußen.')), on, err);
            e.ok.textContent = 'Speichern';
            e.ok.addEventListener('click', async () => {
                const [hour, minute] = time.value.split(':').map(Number), [provider, ...rest] = which.value.split('|');
                const r = await post('/schedules', { id: s?.id ?? null, title: name.value, text: words.value, provider, model: rest.join('|'), enabled: on.input.checked, days: days.reduce((sum, day, i) => sum + (day.input.checked ? 1 << i : 0), 0), minute: Number.isFinite(hour) ? hour * 60 + minute : -1, mail: mail.input.checked, telegram: telegram.input.checked }).catch(() => null);
                if (r?.ok) { e.d.close(); await again(); window.bastionToast('Gespeichert.', 'ok'); } else { err.textContent = r ? await failed(r) : 'Bastion ist nicht erreichbar.'; err.hidden = false; }
            });
        }
        const show = () => box.replaceChildren(...(all.list.length ? all.list.map(s => el('div', 'ai-prompt', el('div', '', own(button(s.title, 'link-button', () => edit(s))), el('small', 'muted block', own(el('span', '', when(s))), s.enabled && s.next ? own(el('span', '', ` · ${bastionSay('nächste')} ${moment(s.next)}`)) : ''), s.problem ? el('small', 'block ai-late', s.problem) : ''),
            s.enabled ? '' : el('span', 'badge outline', 'Aus'),
            s.chat ? iconButton(Paths.note, 'Letzte Antwort öffnen', () => { d.d.close(); tab = 'mine'; pickTab('mine'); location.hash = s.chat; }) : '',
            iconButton('M8 5v14l11-7z', 'Jetzt fragen', async () => { if (await act(`/schedules/${s.id}/run`)) { window.bastionToast('Die Frage läuft. Die Antwort kommt als neuer Chat.', 'ok'); d.d.close(); setTimeout(chats, 1500); } }),
            iconButton(Paths.pen, 'Ändern', () => edit(s)), iconButton(Paths.bin, 'Löschen', async () => { if (await window.bastionConfirm(`„${s.title}“ löschen? Die Antworten bleiben als Chats.`, { ok: 'Löschen', danger: true }) && await act(`/schedules/${s.id}/delete`)) again(); })))
            : [el('p', 'muted', 'Noch keine. Bastion stellt der KI dann zu festen Zeiten eine Frage und schickt dir die Antwort.')]));
        show();
        d.content.append(el('div', 'ai-prompts-head', el('p', 'muted', 'Sie laufen mit deinen Rechten und dürfen nur lesen.'), button('Neue Frage', 'secondary small', () => edit(null))), box);
        d.ok.remove(); d.cancel.textContent = 'Schließen';
    });

    // ---- Adresse ----
    async function go() {
        const hash = decodeURIComponent(location.hash.slice(1));
        if (hash.startsWith('ask=')) {
            const [kind, ...id] = hash.slice(4).split(':');
            fresh();
            const t = await get(`/topic?kind=${encodeURIComponent(kind)}&id=${encodeURIComponent(id.join(':'))}`).catch(() => null);
            if (!t) { window.bastionToast('Worum es gehen soll, gibt es nicht mehr, oder du darfst es nicht sehen.', 'error'); return; }
            topic = t; drawChips(); hello(); text.focus();
            return;
        }
        const [id, message] = hash.split(':');
        if (Guid.test(id)) { if (id !== chat || message) load(id, message); } else if (!chat) fresh();
    }
    window.addEventListener('hashchange', go);
    if (Side) {
        $('close').addEventListener('click', () => tell({ bastionAi: 'close' }));
        window.addEventListener('message', e => { if (e.origin === location.origin && e.source === window.parent && typeof e.data?.bastionAi === 'string') { history.replaceState(null, '', Here + e.data.bastionAi); go(); } });
        document.addEventListener('keydown', e => { if (e.key === 'Escape' && !document.querySelector('dialog[open]')) tell({ bastionAi: 'close' }); });
    }
    // Woanders weitergeschrieben oder fertig geworden: Die Liste zieht mit.
    window.bastionFresh.every(() => running || find.value || picking ? null : chats(), { seconds: 20 });
    let kept = null;
    try { kept = localStorage.getItem(Kept); } catch { /* geht auch ohne */ }
    choose(kept); busy(false); drawChips(); spent();
    reload().then(go);
})();
