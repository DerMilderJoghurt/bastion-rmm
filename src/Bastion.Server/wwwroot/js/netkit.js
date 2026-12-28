// Bastion RMM – was die Seiten für MikroTik und OPNsense gemeinsam haben (ab 0.85.0): Zahlen, Verkehr, Vergleich, Gutscheine, Aufträge in Wellen und Übersichten mit mehreren Tabellen.
(() => {
    'use strict';
    const { el, button, iconButton, call, copy, field, check, input, select, token } = window.bastionDom;
    const Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', Play = 'M8 5l11 7-11 7z';

    // Namen, Kommentare und Adressen kommen vom Gerät oder vom Benutzer und werden nie übersetzt.
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const stamp = v => v ? new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const num = (n, digits = 1) => n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: digits });
    const scale = units => n => { n = +n; if (!isFinite(n)) return '—'; let i = 0; while (n >= 1000 && i < units.length - 1) { n /= 1000; i++; } return `${num(n, i ? 1 : 0)} ${units[i]}`; };
    const bytes = scale(['B', 'KB', 'MB', 'GB', 'TB']), rate = scale(['bit/s', 'kbit/s', 'Mbit/s', 'Gbit/s']);
    const badge = (text, cls) => el('span', 'badge ' + (cls || ''), text);
    const cell = (text, cls) => text === null || text === undefined || text === '' ? el('td', 'muted', '—') : raw('td', cls, String(text));
    const time = v => { const t = el('td', v ? null : 'muted', stamp(v)); t.dataset.value = v ? Date.parse(v) / 1000 : 0; return t; };
    const form = values => new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined));
    const facts = list => el('dl', 'facts right', ...list.filter(([, v]) => v !== undefined && v !== null && v !== '').flatMap(([k, v]) => [el('dt', null, k), v instanceof Node ? el('dd', null, v) : raw('dd', null, String(v))]));
    const card = (title, content, ...actions) => el('section', 'mt-card', el('div', 'mt-card-head', el('h3', null, title), el('span', 'remote-spacer'), ...actions), content);
    /** Einträge, in denen alle Suchworte vorkommen. text liefert, worin gesucht wird. */
    const match = (list, search, text) => { const words = search.trim().toLowerCase().split(/\s+/).filter(Boolean); return words.length ? list.filter(x => { const t = text(x).toLowerCase(); return words.every(w => t.includes(w)); }) : list; };

    /** Schickt etwas an die Seite. Geht es schief, kommt dieselbe Form von Antwort zurück. */
    const poster = base => async (handler, body) => {
        const json = body !== undefined && !(body instanceof URLSearchParams), bad = message => ({ ok: false, state: 'failed', message });
        let r;
        try { r = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) }, body: json ? JSON.stringify(body) : body }); }
        catch { return bad('Bastion ist nicht erreichbar.'); }
        if (!r.ok || r.redirected) return bad(r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}`);
        return r.json();
    };
    /** Lädt eine Datei über ein Formular, damit der Browser sie speichert. */
    function download(url, values) {
        const f = el('form'); f.method = 'post'; f.action = url; f.hidden = true;
        for (const [k, v] of Object.entries({ ...values, __RequestVerificationToken: token() })) { const i = el('input'); i.name = k; i.value = v; f.append(i); }
        document.body.append(f); f.submit(); f.remove();
    }

    // ---- Verkehr je Gerät ----
    let hours = 24;
    /** o = { url, flow, toggle, self, none, wait }. toggle ist der Knopf zum Ein- und Ausschalten, self der Name für den Verkehr des Routers selbst. */
    async function traffic(box, o) {
        const head = el('div', 'mt-bar'), body = el('div'), pick = select([[1, 'Letzte Stunde'], [6, '6 Stunden'], [24, '24 Stunden'], [168, '7 Tage']].map(([v, t]) => [String(v), t]), String(hours));
        pick.addEventListener('change', () => { hours = +pick.value; traffic(box, o); });
        head.append(pick, el('span', 'remote-spacer')); if (o.toggle) head.append(o.toggle);
        box.replaceChildren(head, body);
        if (o.flow.problem) body.append(el('div', 'notice warn-box', o.flow.problem));
        let r;
        try { r = await call(`${o.url}?handler=Flow&hours=${hours}`); } catch (e) { body.append(el('p', 'sys-empty muted', e.message)); return; }
        if (!r.hosts.length) { body.append(el('p', 'sys-empty muted', o.flow.on ? o.wait : o.none)); return; }
        const list = (title, key, heads, data, line) => {
            const t = el('table', 'devices live-table'), b = el('tbody', null, ...data.map(line)); t.dataset.cols = 'mt-flow-' + key;
            t.append(el('thead', null, el('tr', null, ...heads.map((h, i) => el('th', i ? 'num' : null, h)))), b);
            return el('section', 'mt-flow', el('h3', null, title), el('div', 'table-scroll', t));
        };
        const n = v => { const t = el('td', 'num', bytes(v)); t.dataset.value = v; return t; };
        body.append(chart(r.line), el('div', 'mt-flows', list('Geräte', 'hosts', ['Gerät', 'Herunter', 'Hoch'], r.hosts, h => el('tr', null, el('td', null, h.ip === 'Router' ? el('span', null, o.self) : raw('span', null, h.name || h.ip), h.name && raw('small', 'muted block mono', h.ip)), n(h.down), n(h.up))),
            list('Womit', 'apps', ['Dienst', 'Daten'], r.apps, a => el('tr', null, el('td', null, bastionSay(a.name)), n(a.bytes))), list('Wohin', 'peers', ['Adresse', 'Daten'], r.peers, a => el('tr', null, raw('td', 'mono', a.name), n(a.bytes)))));
    }
    /** Verlauf, oben herunter und unten hoch. */
    function chart(line) {
        const W = 1000, H = 160, max = Math.max(1, ...line.flatMap(l => [l[1], l[2]])), x0 = line[0][0], x1 = Math.max(x0 + 1, line.at(-1)[0]);
        const X = t => (t - x0) / (x1 - x0) * W, path = i => 'M' + line.map(l => `${X(l[0]).toFixed(1)},${(H - 4 - l[i] / max * (H - 12)).toFixed(1)}`).join('L');
        const box = el('div', 'mt-chart');
        box.innerHTML = `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img"><path class="down" d="${path(1)}"/><path class="up" d="${path(2)}"/></svg>`;
        box.append(el('div', 'mt-legend', el('span', 'down', 'Herunter'), el('span', 'up', 'Hoch'), el('span', 'remote-spacer'), el('span', 'muted', `${bastionSay('Spitze')} ${rate(max)}`), el('span', 'muted', `${stamp(x0)} – ${stamp(x1)}`)));
        return box;
    }

    // ---- Vergleich zweier Sicherungen ----
    function diff(r) {
        const w = window.bastionDialog(`${bastionSay('Stand vom')} ${stamp(r.at)}`, 'wide'), text = r.lines.map(l => (l.kind || ' ') + ' ' + l.text).join('\n'), pre = raw('pre', 'mt-output mt-diff');
        w.content.append(el('p', 'muted', r.against ? `${bastionSay('Verglichen mit dem Stand vom')} ${stamp(r.against)}` : 'Davor gibt es keine Sicherung, darum steht hier alles.'));
        pre.append(...r.lines.map(l => el('span', l.kind === '+' ? 'add' : l.kind === '-' ? 'gone' : l.kind === '@' ? 'gap' : /^(\/| {2,4}<[^/>]+>$)/.test(l.text) ? 'path' : null, l.kind === '@' ? '⋯' : `${l.kind || ' '} ${l.text}`)));
        w.content.append(r.lines.length ? pre : el('p', null, 'Es gibt keine Unterschiede.'));
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Kopieren'; w.ok.addEventListener('click', () => copy(text));
    }

    // ---- Gutscheine ----
    /** Neue Codes zum Drucken. list = [{ code, secret }], ohne secret sind Name und Kennwort derselbe Code. */
    function codes(list, valid, hint) {
        const w = window.bastionDialog('Gutscheine', 'wide'); w.d.dataset.noDirty = '';
        const sheet = el('div', 'mt-vouchers', ...list.map(c => el('div', null, el('small', null, 'WLAN-Gutschein'), raw('strong', 'mono', c.code), c.secret && raw('strong', 'mono', c.secret), el('small', 'muted', `${bastionSay('Gültig')}: ${bastionSay(valid)}`))));
        w.content.append(el('p', 'muted', hint), sheet);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Drucken';
        w.actions.prepend(button('Kopieren', 'secondary', () => copy(list.map(c => c.secret ? `${c.code}\t${c.secret}` : c.code).join('\n'))));
        w.ok.addEventListener('click', () => { document.body.classList.add('mt-printing'); window.print(); document.body.classList.remove('mt-printing'); });
    }

    // ---- Aufträge an mehrere Geräte ----
    /** Felder für Wellen, Pause und Beginn. read() liefert die Werte für den Server. */
    function waves(total, label) {
        const first = input('1', { type: 'number' }), pause = input('10', { type: 'number' }), start = input('', { type: 'datetime-local' }), stop = check('Nach einem Fehler anhalten', true), text = el('p', 'muted fine');
        first.min = 1; first.max = total; pause.min = 0;
        const count = () => { let n = Math.max(1, +first.value || 1), left = total; const sizes = []; while (left > 0) { sizes.push(Math.min(n, left)); left -= n; n *= 3; } text.textContent = `${bastionSay('Wellen')}: ${sizes.join(' · ')}`; };
        first.addEventListener('input', count); count();
        return {
            nodes: [el('div', 'mt-form', field(label, first, 'Danach jeweils dreimal so viele'), field('Pause zwischen den Wellen in Minuten', pause, 'Danach prüft Bastion, ob die bisherigen noch da sind'), field('Beginn', start, 'Leer = sofort')), text, stop],
            read: () => ({ First: +first.value || 1, Pause: +pause.value || 0, Stop: stop.input.checked, Start: start.value ? new Date(start.value).toISOString() : null }),
        };
    }
    /** Eingaben für die Platzhalter einer Vorlage. */
    function asks(names) {
        const fields = new Map(names.map(n => { const secret = /kennwort|passwor|schlüssel|psk|secret/i.test(n), i = input('', secret ? { type: 'password' } : {}); if (secret) i.autocomplete = 'new-password'; return [n, i]; }));
        return { nodes: [...fields].map(([n, i]) => { const f = field(n, i); f.firstChild.translate = false; return f; }), read: () => Object.fromEntries([...fields].map(([n, i]) => [n, i.value])) };
    }

    // ---- Vorlagen: mitgelieferte und eigene (ab 0.97.2) ----
    const Copy = 'M9 9h11v11H9zM5 15H4V4h11v1', Back = 'M3.5 12a8.5 8.5 0 1 0 2.6-6.1M3.5 4v4.5H8', Pen = 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4';
    /** Zellen, die in beiden Listen gleich sind. o = { post, load, apply(t), edit(t, from) } */
    function shelf(o) {
        const say = r => { window.bastionToast(r.message, r.ok ? 'ok' : 'error'); if (r.ok) o.load(); };
        const origin = t => { const b = t.gone ? badge('Gelöscht') : !t.builtIn ? badge('Eigene', 'brand') : t.changed ? badge('Angepasst', 'warn') : badge('Mitgeliefert', 'ok'); if (t.changed) b.dataset.tip = 'Mitgeliefert, von euch angepasst. Updates von Bastion ändern daran nichts.'; return el('td', null, b); };
        const reset = async t => { if (t.gone || await window.bastionConfirm('Deine Änderungen an dieser Vorlage gehen verloren.', { title: `„${t.name}“ zurücksetzen?`, ok: 'Zurücksetzen', danger: true })) say(await o.post('TemplateReset', form({ id: t.id }))); };
        const gone = list => list.some(t => t.builtIn) ? 'Mitgelieferte Vorlagen lassen sich hier später wiederherstellen.' : '';
        const copyOf = t => ({ ...t, name: `${t.name} (${bastionSay('Kopie')})`.slice(0, 100) });
        return {
            origin,
            actions: t => el('td', 'live-actions', ...(t.gone ? [button('Wiederherstellen', 'secondary small', () => reset(t))] : [
                iconButton(Play, o.tip, () => o.apply(t)), iconButton(Pen, 'Ändern', () => o.edit(t)), iconButton(Copy, 'Duplizieren', () => o.edit(null, copyOf(t))),
                t.changed && iconButton(Back, 'Auf das Original zurücksetzen', () => reset(t)),
                iconButton(Trash, 'Löschen', async () => { if (await window.bastionConfirm(gone([t]), { title: `„${t.name}“ löschen?`, danger: true, ok: 'Löschen' })) say(await o.post('TemplateDelete', form({ id: t.id }))); }),
            ])),
            bulk: { one: 'Vorlage', many: 'Vorlagen', text: gone, final: false, remove: t => o.post('TemplateDelete', form({ id: t.id })), done: () => o.load() },
            /** Fenster „Neue Vorlage“: leer oder als Kopie einer vorhandenen. */
            start(list, about) {
                const w = window.bastionDialog('Neue Vorlage'); w.ok.remove(); w.d.dataset.noDirty = '';
                const choice = (name, text, from) => { const b = el('button', 'mta-sample', raw('strong', null, name), raw('small', 'muted', text ?? '')); b.type = 'button'; b.addEventListener('click', () => { w.d.close(); o.edit(null, from); }); return b; };
                const box = el('div', 'mta-samples', choice(bastionSay('Leer'), bastionSay(about), null), ...list.map(t => choice(t.name, t.description, copyOf(t)))), find = window.bastionDom.finder(box);
                w.content.append(el('p', 'muted', 'Fang leer an oder mit der Kopie einer Vorlage.'), find.box, box); find.box.control.focus();
            },
        };
    }

    const States = { waiting: ['Geplant', 'info'], running: ['Läuft', 'info'], paused: ['Angehalten', 'warn'], done: ['Fertig', 'ok'], failed: ['Mit Fehlern', 'bad'], stopped: ['Beendet', ''] };
    const Steps = { waiting: ['Wartet', ''], running: ['Läuft', 'info'], done: ['Fertig', 'ok'], failed: ['Fehler', 'bad'], skipped: ['Ausgelassen', ''] };
    const RunHeads = ['Auftrag', 'Zustand', 'Fortschritt', 'Erstellt', 'Von', 'Beginn', 'Ende', ''];
    /** Zeilen und Fenster zu Aufträgen. o = { runs, title, link, post, load, one, stop, hidden }. */
    function runs(o) {
        let open = null;
        const say = r => { window.bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; };
        async function turn(r, state) {
            if (state === 'stopped' && !await window.bastionConfirm(o.stop, { danger: true, ok: 'Beenden' })) return;
            if (say(await o.post('Switch', form({ id: r.id, state })))) o.load();
        }
        function row(r) {
            const done = r.items.filter(i => i.state === 'done').length, bad = r.items.filter(i => i.state === 'failed').length, all = r.items.length + r.hidden, acts = [];
            const progress = el('td', null, `${done} ${bastionSay('von')} ${all}`, bad > 0 && el('span', 'danger-text', `, ${bad} ${bastionSay('mit Fehler')}`)); progress.dataset.value = done / all;
            if (!r.ended && r.state === 'running') acts.push(button('Anhalten', 'secondary small', () => turn(r, 'paused')));
            if (!r.ended && r.state === 'paused') acts.push(button('Weiter', 'small', () => turn(r, 'running')));
            if (!r.ended) acts.push(button('Beenden', 'secondary small', () => turn(r, 'stopped'))); else acts.push(iconButton(Trash, 'Löschen', async () => { if (await window.bastionConfirm(bastionSay('Auftrag löschen?'), { danger: true, ok: 'Löschen' }) && say(await o.post('RunDelete', form({ id: r.id })))) o.load(); }));
            const tr = el('tr', null, el('td', 'host', o.title(r)), el('td', null, badge(...States[r.state])), progress, time(r.at), cell(r.by), time(r.start), time(r.ended), el('td', 'live-actions', ...acts));
            tr.dataset.rowDetails = '';
            tr.addEventListener('click', e => { if (!e.target.closest('button, a')) details(r.id); });
            return tr;
        }
        function details(id) {
            const w = window.bastionDialog('Auftrag', 'wide'), body = el('div'); w.ok.remove(); w.cancel.textContent = 'Schließen'; w.content.append(body); w.d.dataset.noDirty = '';
            open = () => {
                const r = o.runs().find(r => r.id === id); if (!r) { w.d.close(); return; }
                const t = el('table', 'devices live-table'), b = el('tbody'); t.dataset.cols = 'mt-run';
                t.append(el('thead', null, el('tr', null, ...['Welle', o.one, 'Zustand', 'Ergebnis', 'Zeit'].map(h => el('th', h === 'Welle' ? 'num' : null, h)))), b);
                for (const i of r.items) {
                    const what = el('td', null, i.from && i.to && i.from !== i.to && raw('div', null, `${i.from} → ${i.to}`), i.message && el('div', i.state === 'failed' ? 'danger-text' : null, i.message));
                    if (i.output) what.append(el('details', null, el('summary', null, 'Ausgabe'), raw('pre', 'mt-output', i.output)));
                    if (!what.childNodes.length) what.append(el('span', 'muted', '—'));
                    b.append(el('tr', null, el('td', 'num', String(i.wave)), el('td', 'host', o.link(i.id, i.name)), el('td', null, badge(...Steps[i.state])), what, time(i.at)));
                }
                const info = [r.next && r.state === 'running' && `${bastionSay('Nächste Welle')}: ${stamp(r.next)}`, r.hidden > 0 && `${r.hidden} ${bastionSay(o.hidden)}`].filter(Boolean);
                body.replaceChildren(el('h4', null, o.title(r)), el('p', null, badge(...States[r.state]), ' ', el('span', 'muted', info.join(' · '))), el('div', 'table-scroll', t));
            };
            open();
            w.d.addEventListener('close', () => { open = null; });
        }
        return { row, refresh: () => open?.() };
    }

    // ---- Übersicht mit mehreren Tabellen ----
    /**
     * o = { key, views, start, load, buttons, drawn }: key ist der Name der data-Attribute (data-<key>, data-<key>-pane …), load holt die Daten und sagt, ob sich bald wieder etwas ändert.
     * views = { name: { label, text, items, count, empty, heads, row, bulk, nums, dates } }
     */
    function pages(o) {
        const at = part => document.querySelector(`[data-${o.key}${part ? '-' + part : ''}]`), tabs = [...document.querySelectorAll(`button[data-${o.key}]`)], own = b => b.getAttribute(`data-${o.key}`);
        const pane = at('pane'), filter = at('filter'), tools = at('tools'), pick = at('pick'), built = new Map();
        let shown = o.start, ready = false;
        function build(key) {
            const v = o.views[key], t = el('table', 'devices live-table mt-table'), body = el('tbody'), head = el('tr'), wrap = el('div', 'table-scroll', t);
            t.dataset.cols = `${o.key}-${key}`;
            if (v.bulk) head.append(el('th', 'sel'));
            for (const h of v.heads) { const th = el('th', v.nums?.includes(h) ? 'num' : h === '' ? 'live-actions' : null, h); if (h === '') th.dataset.filter = 'off'; if (v.dates?.includes(h)) th.dataset.date = ''; head.append(th); }
            t.append(el('thead', null, head), body);
            const box = el('div', null, wrap), foot = window.bastionPaging.footerAfter(wrap, `${o.key}-${key}`, () => draw()), picks = v.bulk && window.bastionBulk(t, v.bulk);
            let items = [];
            const f = window.bastionFilter.attach(t, { items: () => items, row: x => v.row(x, picks), change: () => { foot.reset(); draw(); } });
            function draw() {
                items = v.items();
                const list = foot.slice(f.apply(match(items, filter.value, x => JSON.stringify(Object.values(x)))));
                body.replaceChildren(...list.map(x => v.row(x, picks)));
                if (!list.length) { const none = el('td', 'empty-row', items.length ? 'Nichts passt zum Filter.' : v.empty); none.colSpan = head.children.length; body.append(el('tr', null, none)); }
            }
            return { box, draw };
        }
        function render() {
            if (!ready) return;
            const v = o.views[shown];
            for (const b of tabs) { b.setAttribute('aria-current', String(own(b) === shown)); const v = o.views[own(b)]; b.querySelector('.sys-count').textContent = (v.count?.() ?? v.items().length) || ''; }
            at('title').textContent = v.label; at('text').textContent = v.text ?? ''; pick.value = shown;
            tools.replaceChildren(...(v.buttons?.() ?? []));
            if (!built.has(shown)) built.set(shown, build(shown));
            const b = built.get(shown);
            if (b.box.parentElement !== pane) pane.replaceChildren(b.box);
            b.draw(); o.drawn?.();
        }
        // Solange ein Auftrag läuft, geht es schneller. Neu gezeichnet wird nur, was sich geändert hat.
        let soon = false;
        async function load(quiet) {
            const own = quiet === true;
            try { soon = await o.load(); } catch (e) { if (own) return false; window.bastionToast(e.message, 'error'); return; }
            if (bastionFresh.same(o, Object.values(o.views).map(v => v.items())) && own) return;
            ready = true; render();
        }
        function show(key) { shown = key; filter.value = ''; history.replaceState(null, '', '#' + key); render(); window.dispatchEvent(new Event('resize')); }
        const there = key => o.views[key] && tabs.some(b => own(b) === key);
        pick.replaceChildren(...tabs.map(b => new Option(b.querySelector('span').textContent, own(b))));
        pick.addEventListener('change', e => show(e.target.value));
        tabs.forEach(b => b.addEventListener('click', () => show(own(b))));
        filter.addEventListener('input', render);
        const wanted = location.hash.slice(1); if (there(wanted)) shown = wanted;
        window.addEventListener('hashchange', () => { const a = location.hash.slice(1); if (a !== shown && there(a)) show(a); });
        load();
        bastionFresh.every(() => load(true), { seconds: () => soon ? 8 : 30 });
        return { load, show };
    }

    window.bastionNet = { raw, stamp, num, bytes, rate, badge, cell, time, form, facts, card, match, poster, download, traffic, diff, codes, waves, asks, shelf, runs, RunHeads, pages };
})();
