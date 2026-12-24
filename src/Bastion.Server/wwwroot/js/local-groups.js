// Lokale Gruppen (ab 0.70.1): Übersicht unter „Infrastruktur“, Karte am Gerät, Regeln je Ebene mit Vorschau vor dem Angleichen.
(() => {
    'use strict';
    const root = document.querySelector('[data-local-groups]');
    if (!root) return;
    const device = root.dataset.localGroups, body = root.querySelector('[data-lg-body]');
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const option = (value, text) => new Option(text, value);
    const many = (n, one, more) => `${n.toLocaleString('de-DE')} ${n === 1 ? one : more}`;
    const stamp = d => d ? new Date(d).toLocaleString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : 'noch nie';
    const failed = e => window.bastionToast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error');
    const Admins = 'S-1-5-32-544', Users = 'S-1-5-32-545';
    const Sources = { local: 'Lokales Konto', domain: 'Domäne', entra: 'Entra', system: 'Windows', unknown: 'Unbekannt' };
    const Marks = { allowed: 'ok', protected: 'outline', extra: 'warn', last: 'warn', unknown: 'warn', missing: 'warn', absent: 'outline' };

    async function call(handler, args = {}, post = false) {
        const values = new URLSearchParams();
        for (const [k, v] of Object.entries(args)) if (v != null && v !== '') values.set(k, v);
        const url = '/infrastructure/groups?handler=' + handler;
        const r = post
            ? await fetch(url, { method: 'POST', headers: { RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value }, body: values })
            : await fetch(`${url}&${values}`, { cache: 'no-store', headers: { Accept: 'application/json' } });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}`);
        return r.json();
    }

    function table(key, heads, items, row, empty) {
        const t = el('table', 'devices live-table'), rows = el('tbody'), wrap = el('div', 'table-scroll', t);
        t.dataset.cols = key;
        t.append(el('thead', null, el('tr', null, ...heads.map(h => { const th = el('th', null, h); if (!h) th.dataset.filter = 'off'; return th; }))), rows);
        const box = el('div', null, wrap), foot = window.bastionPaging.footerAfter(wrap, key, () => render());
        const cf = window.bastionFilter.attach(t, { items: () => items, row, change: () => { foot.reset(); render(); } });
        function render() {
            const shown = foot.slice(cf.apply(items)).map(row);
            if (!shown.length) { const td = el('td', 'muted', items.length ? 'Nichts passt zum Filter.' : empty); td.colSpan = heads.length; shown.push(el('tr', null, td)); }
            rows.replaceChildren(...shown);
        }
        render();
        return { box, set(next) { items = next; render(); } };
    }
    function dialog(title, cls = '') {
        const d = el('dialog', 'modal ' + cls), form = el('form', 'modal-body'), actions = el('div', 'modal-actions'), content = el('div');
        form.append(el('div', 'modal-head', el('h2', null, title)), content, actions);
        form.addEventListener('submit', e => e.preventDefault());
        const cancel = button('Abbrechen', 'secondary', () => d.close()), ok = button('', '', () => { });
        actions.append(cancel, ok); d.append(form);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, content, cancel, ok };
    }
    const member = m => el('span', 'badge ' + (Marks[m.verdict] || 'outline'), m.text);

    // ---- Stand ----
    const stateText = d => d.old || (d.state === 'dc' ? 'Domänencontroller, ausgenommen' : d.state === 'failed' ? d.message || 'Nicht lesbar' : !d.at ? d.online ? 'Wird gleich gelesen' : 'Noch nicht gelesen, offline' : null);
    // Vor der ersten Prüfung mit einer neuen Regel weiß Bastion nicht, ob alles passt.
    const waitText = d => d.waits ? d.online ? 'Wird gleich geprüft' : 'Regel noch nicht geprüft, offline' : null;
    function drift(d) {
        const text = stateText(d) || waitText(d);
        if (text) return [el('span', 'muted', text)];
        if (!d.on) return [el('span', 'muted', 'Keine Regel')];
        if (!d.drift.length) return [el('span', 'badge ok', 'Alles wie festgelegt')];
        return d.drift.map(x => el('div', 'lg-drift', el('span', 'badge warn', x.text), ` ${x.group}: ${x.name}`, x.error && el('div', 'muted fine', x.error)));
    }
    const names = (d, sid) => (d.groups.find(g => g.sid === sid)?.members || []).filter(m => m.source).map(m => m.name);
    function overview(data) {
        root.dataset.global = data.global ? '1' : '';
        const short = list => list.length ? list.slice(0, 4).join(', ') + (list.length > 4 ? ` und ${list.length - 4} weitere` : '') : '–';
        return table('local-groups', ['Gerät', 'Kunde', 'Regel', 'Abweichungen', 'Administratoren', 'Geprüft'], data.devices, d => {
            const a = el('a', null, d.name); a.href = `/devices/${encodeURIComponent(d.id)}?tab=users`; a.dataset.rowLink = '';
            const cell = (value, ...kids) => { const td = el('td', null, ...kids); td.dataset.filter = value; return td; };
            const host = cell(d.name, a); host.className = 'host';
            const admins = names(d, Admins), admin = cell(short(admins), short(admins)); admin.title = admins.join('\n'); admin.classList.add('lg-names');
            return el('tr', null, host, cell(d.customer || 'Nicht zugeordnet', d.customer || 'Nicht zugeordnet', d.site && el('span', 'inf-below', d.site)), cell(d.mode, d.mode, el('span', 'inf-below', d.from)),
                cell(stateText(d) || waitText(d) || (!d.on ? 'Keine Regel' : d.drift.length ? 'Weicht ab' : 'Alles wie festgelegt'), ...drift(d)), admin, el('td', 'nowrap', stamp(d.at)));
        }, 'Noch kein Windows-Gerät.').box;
    }
    function card(d) {
        const head = el('div', 'lg-head', el('div', null, el('h2', 'block-title', 'Lokale Gruppen'), el('p', 'muted fine', d.on ? `${d.mode}, ${d.from}. ${waitText(d) || `Geprüft: ${stamp(d.at)}`}` : `Keine Regel, Bastion ändert hier nichts. Gelesen: ${stamp(d.at)}`)),
            el('div', 'lg-actions', button(d.aligns ? 'Jetzt angleichen' : 'Jetzt prüfen', 'secondary small', async b => { b.disabled = true; try { const r = await call('Check', { device }, true); window.bastionToast(r.message, r.ok ? 'ok' : 'warn'); } catch (e) { failed(e); } load(); }), button('Regel …', 'secondary small', () => rules('device:' + device, d.name))));
        if (!d.online || d.old) head.querySelector('button').disabled = true;
        const text = stateText(d), groups = el('div', 'lg-groups');
        for (const g of text ? [] : d.groups) groups.append(el('div', 'lg-group', el('h3', null, g.title, !g.check && d.on && el('span', 'muted fine', ' wird nicht geprüft')), el('ul', null, ...g.members.map(m => {
            const li = el('li', null, el('span', 'lg-name', m.name, el('small', 'muted', [Sources[m.source], m.kind === 'group' && 'Gruppe', !m.enabled && 'abgeschaltet', m.why, m.error].filter(Boolean).join(' · '))), m.text && member(m));
            return li;
        }))));
        return el('div', null, head, text && el('p', 'muted', text), groups);
    }
    let timer = 0;
    async function load() {
        clearTimeout(timer);
        try {
            const data = await call('Data', { device });
            root.hidden = false;
            body.replaceChildren(device ? card(data.devices[0]) : overview(data));
            // Nach einer neuen Regel fragt Bastion die Geräte gleich, das dauert ein paar Sekunden.
            if (data.devices.some(d => d.online && !d.old && (!d.at || d.waits))) timer = setTimeout(load, 5000);
        } catch (e) { body.replaceChildren(el('p', 'muted lg-pad', e.message)); root.hidden = false; }
    }

    // ---- Regeln ----
    async function rules(wanted = '', name = '') {
        const { d, content, ok } = dialog('Lokale Gruppen: Regel', 'wide lg-dialog');
        ok.textContent = 'Speichern';
        const scope = el('select', 'select'), box = el('div');
        try {
            const t = await call('Targets'), own = m => m ? ` · ${m}` : '';
            if (t.all) scope.append(option('all:', `Alle Kunden · ${t.allMode}`));
            const group = (label, list) => { if (!list.length) return; const g = el('optgroup'); g.label = label; g.append(...list); scope.append(g); };
            t.customers.forEach(c => group(c.name, [option('customer:' + c.id, `${c.name}, alle Standorte${own(c.mode)}`), ...c.sites.map(s => option('site:' + s.id, s.name + own(s.mode)))]));
            group('Zuweisungen', t.rules.map(r => option('rule:' + r.id, r.name + own(r.mode))));
            group('Geräte', t.devices.map(x => option('device:' + x.id, x.name + own(x.mode))));
            if (wanted && ![...scope.options].some(o => o.value === wanted)) scope.append(option(wanted, name));
            if (wanted) scope.value = wanted;
        } catch (e) { d.close(); failed(e); return; }
        content.append(el('label', 'field', el('span', null, 'Gilt für'), scope), box);
        const at = () => { const [level, target] = scope.value.split(':'); return { level, target }; };
        let read = () => null;
        async function show() {
            ok.disabled = true;
            let r;
            try { r = await call('Rule', at()); } catch (e) { box.replaceChildren(el('p', 'muted', e.message)); return; }
            const start = r.rule || r.inherited?.rule || { mode: 'off', admins: true, users: false, adminList: [], userList: [] };
            const modes = [...(r.inherited ? [['', 'Wie die Ebene darüber', `${r.inherited.text}, ${r.inherited.from}`]] : []), ['off', 'Aus', 'Bastion prüft und ändert nichts.'], ['report', 'Nur melden', 'Abweichungen stehen am Gerät, in der Übersicht und im Activity Feed.'],
                ['align', 'Automatisch angleichen', 'Bastion entfernt, wer nicht erlaubt ist, und nimmt auf, wer fehlt. Konten löscht es nie. Vorher siehst du, was sich ändert.']];
            const chosen = r.rule || !r.inherited ? start.mode : '';
            const pick = el('div', 'bl-choice', ...modes.map(([value, title, text]) => { const i = el('input'); i.type = 'radio'; i.name = 'lg-mode'; i.value = value; i.checked = value === chosen; return el('label', null, i, el('span', null, el('strong', null, title), el('small', null, text))); }));
            const mode = () => pick.querySelector('input:checked')?.value ?? '';
            const editors = [[Admins, 'Administratoren', 'admins', 'adminList', 'Immer bleiben: der eingebaute Administrator, das von Bastion verwaltete Admin-Konto, Domänen-Admins und die Rollen, die Entra einträgt. Den letzten nutzbaren Administrator entfernt Bastion nie.'],
                [Users, 'Benutzer', 'users', 'userList', 'Immer bleiben: Domänen-Benutzer und die Einträge, die Windows selbst anlegt. Über sie dürfen sich meist weiter alle Benutzer anmelden.']].map(([sid, title, flag, list, note]) => {
                const on = el('input'), entries = start[list].slice(), chips = el('ul', 'lg-entries'), input = el('input'), part = el('div', 'lg-part');
                on.type = 'checkbox'; on.checked = start[flag];
                input.type = 'text'; input.maxLength = 256; input.spellcheck = false; input.placeholder = 'Name, FIRMA\\Name, FIRMA\\Gruppe oder AzureAD\\Name'; input.setAttribute('aria-label', title + ': Konto oder Gruppe');
                const same = (a, b) => a.sid && b.sid ? a.sid === b.sid : a.name.replace(/^\.\\/, '').toLowerCase() === b.name.replace(/^\.\\/, '').toLowerCase();
                const add = e => { if (entries.some(x => same(x, e))) window.bastionToast('Das steht schon in der Liste.', 'warn'); else { entries.push(e); draw(); } };
                const type = () => { const value = input.value.trim(); if (!value) { input.focus(); return; } add({ name: value }); input.value = ''; };
                input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); type(); } });
                const found = r.found.filter(f => f.group === sid);
                const seen = table('local-groups-found', ['Name', 'Art', 'Geräte', ''], found, f => {
                    const has = entries.some(x => same(x, f)), td = el('td', 'right', has ? el('span', 'badge ok', 'Erlaubt') : button('Erlauben', 'small secondary', () => add({ name: f.name, sid: f.sid })));
                    return el('tr', null, el('td', null, f.name), el('td', null, Sources[f.source]), el('td', null, f.devices), td);
                }, r.read ? 'Außer den Mitgliedern, die immer bleiben, steht hier niemand drin.' : 'Noch kein Gerät dieser Ebene wurde gelesen.');
                const draw = () => {
                    chips.replaceChildren(...entries.map(e => { const x = button('Entfernen', 'small ghost', () => { entries.splice(entries.indexOf(e), 1); draw(); }); x.setAttribute('aria-label', e.name + ' entfernen'); return el('li', null, el('span', null, e.name), x); }));
                    if (!entries.length) chips.append(el('li', 'muted', 'Niemand zusätzlich erlaubt.'));
                    seen.set(found);
                };
                draw();
                part.append(el('p', 'muted fine', note), el('h4', null, 'Erlaubt'), chips, el('div', 'vuln-add', input, button('Hinzufügen', '', type)), el('h4', null, 'Auf den Geräten gefunden'), seen.box);
                const sync = () => { part.hidden = !on.checked; };
                on.addEventListener('change', sync); sync();
                return { node: el('section', 'lg-edit', el('label', 'check lg-check', on, ` ${title} festlegen`), part), values: () => { if (input.value.trim()) type(); return { [flag]: on.checked, [list]: entries }; } };
            });
            const rest = el('div', null, ...editors.map(e => e.node), el('p', 'muted fine', 'Ein Name ohne Domäne meint das lokale Konto auf jedem Gerät. Wer gerade angemeldet ist, behält seine Rechte, bis er sich abmeldet. Domänencontroller nimmt Bastion immer aus.'));
            const sync = () => { rest.hidden = mode() === '' || mode() === 'off'; };
            pick.addEventListener('change', sync); sync();
            read = () => mode() === '' ? null : Object.assign({ mode: mode() }, ...editors.map(e => e.values()));
            box.replaceChildren(pick, rest);
            ok.disabled = false;
        }
        scope.addEventListener('change', show);
        async function save(seen) {
            const rule = read();
            const r = await call('Save', { ...at(), rule: rule && JSON.stringify(rule), seen }, true);
            if (r.preview) return preview(r.preview, () => save(r.seen));
            window.bastionToast(r.message, r.ok ? 'ok' : 'warn');
            if (r.ok) { d.close(); load(); setTimeout(load, 4000); }
        }
        ok.onclick = async () => { ok.disabled = true; try { await save(); } catch (e) { failed(e); } ok.disabled = false; };
        show();
    }

    /** Was sich auf welchem Gerät ändert. Erst danach speichert Bastion. */
    function preview(rows, confirm) {
        const { d, content, ok, cancel } = dialog('Das ändert sich auf den Geräten', 'wide vuln-wide');
        const remove = rows.reduce((n, r) => n + r.remove.length, 0), added = rows.reduce((n, r) => n + r.add.length, 0), open = rows.filter(r => r.note).length;
        const lines = list => list.length ? list.map(x => el('div', null, x)) : [el('span', 'muted', '–')];
        content.append(el('p', null, rows.length ? `Bastion entfernt ${many(remove, 'Mitglied', 'Mitglieder')} und nimmt ${added.toLocaleString('de-DE')} auf. Die Änderungen beginnen gleich nach dem Speichern, bei Geräten, die offline sind, sobald sie sich melden.` : 'Auf den Geräten ist schon alles so, wie es die Regel vorsieht. Bastion ändert jetzt nichts und gleicht künftige Abweichungen an.'));
        if (open) content.append(el('div', 'notice', `Von ${many(open, 'Gerät', 'Geräten')} kennt Bastion den Stand noch nicht. Dort gilt dieselbe Regel, wer entfernt wird, steht danach im Activity Feed.`));
        if (rows.length) content.append(table('local-groups-preview', ['Gerät', 'Kunde', 'Wird entfernt', 'Wird aufgenommen', 'Bleibt trotzdem'], rows, r => el('tr', null, el('td', null, r.name, r.note && el('span', 'inf-below', r.note)), el('td', null, r.customer || 'Nicht zugeordnet'), el('td', 'lg-out', ...lines(r.remove)), el('td', null, ...lines(r.add)), el('td', null, ...lines(r.stay.map(s => s + ' (letzter Administrator)')))), '').box);
        cancel.textContent = 'Zurück';
        ok.textContent = remove ? `Speichern und ${many(remove, 'Mitglied', 'Mitglieder')} entfernen` : 'Speichern';
        if (remove) ok.classList.add('danger-solid');
        ok.onclick = async () => { ok.disabled = true; d.close(); try { await confirm(); } catch (e) { failed(e); } };
    }

    document.querySelector('[data-lg-rules]')?.addEventListener('click', () => rules());
    // Aus der Suche: gleich mit dem Fenster öffnen.
    const jump = () => { if (location.hash === '#regeln' && document.querySelector('[data-lg-rules]')) { history.replaceState(null, '', location.pathname + location.search); rules(); } };
    window.addEventListener('hashchange', jump);
    jump();
    load();
    if (new URLSearchParams(location.search).has('rule')) rules();
})();
