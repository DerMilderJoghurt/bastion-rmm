// Nachricht an Benutzer (ab 0.70.1): Empfänger wählen, senden und sehen, wer sie bestätigt hat. Dazu die Kachel am Gerät.
(() => {
    'use strict';
    const dialog = document.getElementById('message-dialog');
    if (!dialog) return;
    const form = dialog.querySelector('[data-notice-form]'), many = dialog.dataset.notice === 'list', wide = many || dialog.dataset.notice === 'customer', base = `/api/notices/${dialog.dataset.notice}/${dialog.dataset.id}`;
    const people = dialog.querySelector('[data-notice-people]'), list = dialog.querySelector('[data-notice-list]'), count = dialog.querySelector('[data-notice-count]');
    const replyBox = form.elements.reply, replyHint = dialog.querySelector('[data-notice-reply]'), send = form.querySelector('[type=submit]');
    const card = document.querySelector('[data-notice-card]');
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const States = {
        sending: ['Wird gesendet …', 'maint'], waiting: ['Wartet', 'maint'], shown: ['Angezeigt', 'maint'], confirmed: ['Bestätigt', 'online'], closed: ['Nicht bestätigt', 'offline'],
        missed: ['Nicht bestätigt', 'offline'], sent: ['Gesendet', ''], queued: ['Vorgemerkt', 'maint'], failed: ['Nicht gesendet', 'offline'],
    };
    const Why = {
        waiting: 'Bildschirm gesperrt oder Sitzung getrennt. Sie erscheint, sobald der Benutzer wieder davor sitzt.', closed: 'Das Fenster hat sich nach der gewählten Zeit geschlossen.',
        queued: 'Das Gerät ist offline. Sie erscheint, sobald es sich meldet.', sent: 'Ob sie jemand gelesen hat, lässt sich hier nicht feststellen.',
    };
    const why = p => p.info || (p.state === 'missed' ? p.shown ? 'Abgemeldet, ohne OK zu klicken.' : 'Nicht angemeldet, die Nachricht wurde nicht gesehen.' : Why[p.state] || '');
    const time = at => { const d = new Date(at), today = d.toDateString() === new Date().toDateString(), t = d.toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' }); return today ? t : `${d.toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' })}, ${t}`; };
    const done = p => !['sending', 'waiting', 'shown', 'queued'].includes(p.state);
    const toast = (text, kind) => window.bastionToast(text, kind);
    async function get(url) { const r = await fetch(url, { cache: 'no-store' }); if (!r.ok) throw new Error(`Fehler ${r.status}`); return r.json(); }

    function state(p) {
        const [text, cls] = States[p.state] || [p.state, ''], hint = why(p), s = el('span', `status ${cls}`, text);
        if (hint) s.dataset.tip = hint;
        return s;
    }
    const chat = p => { if (!p.chat) return null; const a = el('a', 'status reply', 'Antwort im Chat'); a.href = `/chat?id=${p.chat}`; return a; };

    // ---- Gesendete ----
    let notices = [], openId = null, sign = '';
    const summary = n => {
        const ok = n.people.filter(p => p.state === 'confirmed').length, all = n.people.filter(p => p.state !== 'failed').length, off = n.people.length - all;
        const later = n.people.filter(p => p.state === 'queued').length;
        return n.people.some(p => p.state === 'sending') ? 'Wird gesendet …' : `${ok} von ${all} bestätigt${later ? `, ${later} vorgemerkt` : ''}${off ? `, ${off} nicht erreicht` : ''}`;
    };
    function table(n) {
        const head = el('tr', null, wide && el('th', null, 'Gerät'), el('th', null, 'Benutzer'), el('th', null, 'Stand'), el('th', null, 'Zeit'));
        const rows = n.people.map(p => {
            const device = el('a', 'host-link', p.device), name = el('td', null, p.name || '—'), at = el('td', 'muted', p.state === 'sending' ? '—' : time(p.at)), stand = el('td', null, state(p)), answer = chat(p);
            device.href = `/devices/${p.deviceId}`;
            stand.dataset.filter = (States[p.state] || [p.state])[0];
            if (answer) stand.append(' ', answer);
            if (p.account && p.account.toLowerCase() !== p.name.toLowerCase()) name.append(el('div', 'muted fine', p.account));
            if (wide || p.state === 'failed') { const text = why(p); if (text && p.state === 'failed') stand.append(el('div', 'muted fine', text)); }
            return el('tr', null, wide && el('td', null, device), name, stand, at);
        });
        const table = el('table', 'devices', el('thead', null, head), el('tbody', null, ...rows));
        table.dataset.cols = wide ? 'notices' : 'off';
        return el('div', 'table-scroll', table);
    }
    function draw() {
        count.hidden = !notices.length; count.textContent = notices.length;
        const now = JSON.stringify([notices, openId]);
        if (now === sign || document.querySelector('.pk-pop')) return; // ein offener Filter soll stehen bleiben
        sign = now;
        const top = list.scrollTop;
        list.replaceChildren(...(notices.length ? notices.map(n => {
            const d = el('details', 'notice-item', el('summary', null, el('strong', null, n.title), el('span', 'muted fine', `${time(n.at)} · ${n.author}`), el('span', 'fine notice-sum', summary(n))),
                el('p', 'notice-text', n.text), table(n));
            d.open = n.id === openId;
            d.addEventListener('toggle', () => { if (d.open) openId = n.id; else if (openId === n.id) openId = null; });
            return d;
        }) : [el('p', 'muted', many ? 'Noch keine Nachricht an Geräte.' : wide ? 'Noch keine Nachricht an alle Geräte dieses Kunden.' : 'Noch keine Nachricht an dieses Gerät.')]));
        list.scrollTop = top;
    }
    function drawCard() {
        if (!card) return;
        card.hidden = !notices.length;
        card.querySelector('[data-notice-recent]').replaceChildren(...notices.slice(0, 3).map(n => {
            const open = el('button', 'notice-recent', el('strong', null, n.title), el('span', 'muted fine', time(n.at)));
            open.type = 'button';
            open.addEventListener('click', () => { openId = n.id; show('sent'); });
            return el('div', 'notice-row', open, ...n.people.slice(0, 4).map(p => el('div', 'notice-person', el('span', null, p.name || p.device), state(p), p.state === 'confirmed' && el('span', 'muted fine', time(p.at)), chat(p))),
                n.people.length > 4 && el('span', 'muted fine', `und ${n.people.length - 4} weitere`));
        }));
    }
    let timer = 0;
    async function load() {
        clearTimeout(timer);
        try { notices = await get(base); draw(); drawCard(); } catch { /* beim nächsten Mal */ }
        if (!dialog.open && !card) return;
        // Solange jemand noch nicht bestätigt hat, tut sich vielleicht gleich etwas.
        const soon = notices.some(n => Date.now() - new Date(n.at) < 3600000 && n.people.some(p => !done(p)));
        timer = setTimeout(function again() { if (document.hidden) timer = setTimeout(again, 2000); else load(); }, dialog.open && soon ? 2000 : soon ? 5000 : 30000);
    }

    // ---- Empfänger ----
    const Present = { active: '', locked: 'Bildschirm gesperrt, erscheint nach dem Entsperren', disconnected: 'Sitzung getrennt, erscheint erst nach dem Wiederverbinden' };
    let wanted = null, chosenDevices = [];
    async function ask() {
        if (wide) return;
        const keep = el('legend', null, 'Empfänger'), note = text => people.replaceChildren(keep, el('p', 'muted fine', text));
        note('Frage das Gerät …');
        let r;
        try { r = await get(`${base}/people`); } catch { note('Das Gerät hat nicht geantwortet. Die Nachricht geht an alle angemeldeten Benutzer.'); return; }
        send.disabled = false;
        replyBox.disabled = !!r.noReply;
        if (r.noReply) replyBox.checked = false;
        replyHint.textContent = r.noReply || 'Die Antwort erscheint als Chat mit diesem Benutzer.';
        if (!r.online) return note('Das Gerät ist offline. Die Nachricht erscheint bei allen angemeldeten Benutzern, sobald es sich meldet.');
        if (!r.choose) return note('Alle angemeldeten Benutzer. Auswählen und sehen, wer bestätigt hat, geht nach dem nächsten Update des Agents.');
        if (r.problem) return note(`${r.problem} Die Nachricht geht an alle angemeldeten Benutzer.`);
        if (!r.people.length) { if (!r.linux) send.disabled = true; return note(r.linux ? 'Niemand ist am Bildschirm angemeldet. Die Nachricht erscheint in allen Terminals, eine Rückmeldung gibt es dort nicht.' : 'Gerade ist niemand angemeldet.'); }
        const line = p => el('span', null, p.name, p.account.toLowerCase() !== p.name.toLowerCase() && el('span', 'muted fine', ` ${p.account}`), Present[p.state] && el('span', 'muted fine notice-away', Present[p.state]));
        if (r.people.length === 1) { people.replaceChildren(keep, line(r.people[0])); return; }
        const boxes = r.people.map(p => { const box = el('input'); box.type = 'checkbox'; box.value = p.account; box.name = 'account'; box.checked = !wanted || wanted === p.account.toLowerCase(); return [box, el('label', 'check', box, line(p))]; });
        const all = el('input'), sync = () => { const n = boxes.filter(([b]) => b.checked).length; all.checked = n === boxes.length; all.indeterminate = n > 0 && n < boxes.length; send.disabled = n === 0; };
        all.type = 'checkbox';
        all.addEventListener('change', () => { boxes.forEach(([b]) => b.checked = all.checked); sync(); });
        boxes.forEach(([b]) => b.addEventListener('change', sync));
        people.replaceChildren(keep, el('label', 'check', all, el('strong', null, 'Alle angemeldeten Benutzer')), el('div', 'notice-people', ...boxes.map(([, l]) => l)));
        sync();
    }

    // ---- Fertige Texte ----
    const texts = dialog.querySelector('[data-notice-text]'), act = name => dialog.querySelector(`[data-notice-text-act="${name}"]`);
    let saved = [], mayTexts = false;
    const chosenText = () => saved.find(t => t.id === texts.value);
    const textTools = () => { const one = !!chosenText(); act('save').hidden = !mayTexts; act('delete').hidden = !mayTexts || !one; act('share').hidden = !one || !window.bastionMay('community.share'); };
    async function loadTexts(pick) {
        try { ({ texts: saved, edit: mayTexts } = await get('/api/notices/texts')); } catch { return; }
        const keep = pick ?? texts.value;
        texts.replaceChildren(new Option(bastionSay('Ohne Vorlage'), ''), ...saved.map(t => { const o = new Option(t.name, t.id); o.translate = false; return o; }));
        texts.value = saved.some(t => t.id === keep) ? keep : '';
        texts.dispatchEvent(new Event('bastion:options'));
        textTools();
    }
    const change = async (url, body) => {
        const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: form.elements.__RequestVerificationToken.value }, body: JSON.stringify(body) });
        const a = r.ok ? await r.json() : { ok: false, message: `Fehler ${r.status}` };
        if (!a.ok) toast(a.message, 'error');
        return a;
    };
    texts.addEventListener('change', () => { const t = chosenText(); if (t) { form.elements.title.value = t.title || form.elements.title.value; form.elements.text.value = t.text; } textTools(); });
    act('save').addEventListener('click', async () => {
        const now = chosenText(), name = (await window.bastionPrompt('Name der Vorlage. Mit demselben Namen änderst du die gewählte.', now?.name ?? '', { title: 'Als Vorlage speichern', ok: 'Speichern' }))?.trim();
        if (!name) return;
        const a = await change('/api/notices/texts', { id: now && now.name.toLowerCase() === name.toLowerCase() ? now.id : null, name, title: form.elements.title.value, text: form.elements.text.value });
        if (a.ok) { toast('Vorlage gespeichert.', 'ok'); await loadTexts(a.id); }
    });
    act('delete').addEventListener('click', async () => {
        const t = chosenText();
        if (t && await window.bastionConfirm('Schon gesendete Nachrichten bleiben, wie sie sind.', { title: `„${t.name}“ löschen?`, ok: 'Löschen', danger: true }) && (await change(`/api/notices/texts/${t.id}/delete`, {})).ok) await loadTexts('');
    });
    act('share').addEventListener('click', () => { const t = chosenText(); if (t) window.bastionShare('message', t.id, t.name); });

    // ---- Dialog ----
    function page(name) {
        dialog.querySelectorAll('[data-notice-tab]').forEach(t => { t.classList.toggle('active', t.dataset.noticeTab === name); t.setAttribute('aria-selected', t.dataset.noticeTab === name); });
        dialog.querySelectorAll('[data-notice-page]').forEach(p => p.hidden = p.dataset.noticePage !== name);
    }
    dialog.querySelectorAll('[data-notice-tab]').forEach(t => t.addEventListener('click', e => { e.preventDefault(); page(t.dataset.noticeTab); }));
    function show(name) {
        page(name);
        if (!dialog.open) dialog.showModal();
        load();
        ask();
        loadTexts();
        if (name === 'write') form.elements.text.focus();
    }
    // Der Knopf in der Liste der angemeldeten Benutzer wählt diesen einen vor.
    document.addEventListener('click', e => {
        const b = e.target.closest('[data-notice-open]');
        if (!b) return;
        wanted = b.dataset.noticeOpen ? b.dataset.noticeOpen.toLowerCase() : null;
        b.closest('details')?.removeAttribute('open');
        show(b.dataset.noticeSent != null ? 'sent' : 'write');
    });
    // Aus der Geräteliste: an alle markierten Geräte.
    if (many) window.bastionNotice = devices => {
        chosenDevices = devices.map(d => d.id);
        const off = devices.filter(d => !d.online).length, names = devices.slice(0, 6).map(d => d.name).join(', ');
        dialog.querySelector('[data-notice-chosen]').textContent = `${devices.length} ${devices.length === 1 ? 'Gerät' : 'Geräte'}: ${names}${devices.length > 6 ? ` und ${devices.length - 6} weitere` : ''}. Erscheint bei allen angemeldeten Benutzern.${off ? ` ${off} davon ${off === 1 ? 'ist' : 'sind'} gerade offline.` : ''}`;
        send.disabled = false;
        show('write');
    };
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const boxes = [...form.querySelectorAll('[name=account]')], chosen = boxes.filter(b => b.checked).map(b => b.value);
        send.disabled = true;
        try {
            const r = await fetch(base, {
                method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: form.elements.__RequestVerificationToken.value },
                body: JSON.stringify({
                    title: form.elements.title.value, text: form.elements.text.value, timeout: +form.elements.timeout.value, reply: replyBox.checked,
                    accounts: chosen.length === boxes.length ? [] : chosen, site: form.elements.site?.value || null, target: form.elements.target?.value || null, devices: many ? chosenDevices : null, later: !!form.elements.later?.checked, urgent: !!form.elements.urgent?.checked,
                }),
            });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const answer = await r.json();
            if (answer.id) {
                openId = answer.id;
                await load();
            }
            if (!answer.ok) { toast(answer.message, 'error'); return; }
            if (answer.message) toast(answer.message, 'info');
            form.elements.text.value = '';
            page('sent');
        } catch (x) { toast(`Die Nachricht wurde nicht gesendet. ${x.message}`, 'error'); }
        finally { send.disabled = false; }
    });
    if (card) load();
})();
