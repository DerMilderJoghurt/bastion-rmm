// Weitere Netze für das VPN ins Agent-Netzwerk (ab 0.80.0): Fenster am Gerät, Standort und Kunden.
// Knopf: <button data-extra-networks="device" data-target="…">. Skript: bastionNetworks.open(scope, id, closed), .load(id), .check(id, nets).
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Icons = { edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', trash: 'M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13M10 11v5M14 11v5', close: 'M6 6l12 12M18 6L6 18' };
    const iconButton = (d, title, click, cls = '') => { const b = el('button', 'icon-button ' + cls, svg(d)); b.type = 'button'; b.dataset.tip = title; b.setAttribute('aria-label', title); b.addEventListener('click', click); return b; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; if (click) b.addEventListener('click', click); return b; };
    const toast = (text, kind) => window.bastionToast(text, kind);
    const failed = e => toast(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, 'error');

    async function call(url, body) {
        const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const r = await fetch(url, body ? { method: 'POST', body: JSON.stringify(body), headers: { 'Content-Type': 'application/json', RequestVerificationToken: token } } : { cache: 'no-store' });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : r.status === 404 ? 'Das gibt es nicht mehr.' : `Fehler ${r.status}`);
        return r.json();
    }
    const load = (id, scope = 'device') => call(`/api/networks/${scope}/${id}`);
    const check = (id, nets) => call(`/api/networks/device/${id}/check${nets ? '?nets=' + encodeURIComponent(nets.join(',')) : ''}`);

    const States = { ok: ['Erreichbar', 'ok'], unreachable: ['Nicht erreichbar', 'danger'], unknown: ['Nicht geprüft', ''] };
    /** Ergebnis der Prüfung als Schild. result fehlt: noch nicht geprüft. */
    function state(result, busy) {
        if (busy && !result) return el('span', 'connect-busy small', el('span', 'connect-spinner'));
        if (!result) return el('span', 'muted', '—');
        const [text, cls] = States[result.state] || States.unknown, b = el('span', 'badge ' + cls, text);
        b.dataset.tip = result.reason;
        return b;
    }
    const Where = { customer: 'vom Kunden', site: 'vom Standort' }, At = { customer: 'Beim Kunden', site: 'Am Standort', device: 'An diesem Gerät' };
    const origin = (n, scope) => n.from === scope ? 'eigenes' : `${Where[n.from]}${n.source ? ' ' + n.source : ''}`;

    async function open(scope, id, closed) {
        let info;
        try { info = await load(id, scope); } catch (e) { failed(e); return; }
        const d = el('dialog', 'modal wide net-dialog'), body = el('div', 'modal-body'), results = new Map();
        const text = el('textarea', 'mono'), area = el('div'), routes = el('div', 'net-routes'), from = el('select', 'select');
        let busy = false, changed = false, ways = [];
        const sub = { customer: `Gilt für alle Geräte von ${info.name}`, site: `Gilt für alle Geräte am Standort ${info.name}, ${info.customer}`, device: info.name }[scope];
        const shut = async () => { if (text.value.trim() && !await window.bastionConfirm('Die eingegebenen Netze sind noch nicht hinzugefügt. Trotzdem schließen?', { ok: 'Schließen' })) return; d.close(); };
        const close = iconButton(Icons.close, 'Schließen', shut); delete close.dataset.tip;
        const say = r => { toast(r.message, r.ok ? 'ok' : 'error'); return r.ok; };
        const act = async (path, data) => { try { if (say(await call(`/api/networks/${scope}/${id}/${path}`, data))) { changed = true; info = await load(id, scope); render(); return true; } } catch (e) { failed(e); } return false; };

        function row(n) {
            const own = n.from === scope, tr = el('tr', n.on ? '' : 'net-off'), last = el('td', 'live-actions');
            const place = el('td', own ? '' : 'muted', origin(n, scope));
            const off = el('span', 'badge', 'Ausgeschaltet'); off.dataset.tip = `${At[n.offAt]} ausgeschaltet`;
            if (info.canEdit && own) last.append(
                iconButton(Icons.edit, 'Beschreibung ändern', async () => { const t = await window.bastionPrompt(`Beschreibung für ${n.net}`, n.description, { empty: true, maxLength: 100 }); if (t != null && t !== n.description) act('add', { text: `${n.net} ${t.replace(/[\n;]/g, ' ')}`.trim() }); }),
                iconButton(Icons.trash, 'Entfernen', async () => { if (await window.bastionConfirm(`${n.net} entfernen?${scope === 'device' ? '' : ' Es gilt dann an keinem Gerät mehr, das es von hier hat.'}`, { ok: 'Entfernen', danger: true })) act('remove', { net: n.net }); }, 'danger'));
            else if (info.canEdit) {
                const sw = el('label', 'asg-switch'), i = el('input'); Object.assign(i, { type: 'checkbox', checked: n.on, disabled: !n.on && n.offAt !== scope }); i.setAttribute('role', 'switch'); i.setAttribute('aria-label', `${n.net} hier benutzen`);
                sw.dataset.tip = i.disabled ? 'Es ist am Standort ausgeschaltet.' : n.on ? 'Hier ausschalten, der Eintrag oben bleibt.' : 'Hier wieder einschalten';
                i.addEventListener('change', async () => { i.disabled = true; if (!await act('toggle', { net: n.net, on: i.checked })) { i.checked = !i.checked; i.disabled = false; } });
                sw.append(i, el('span', 'asg-switch-track')); last.append(sw);
            }
            tr.append(el('td', 'mono', n.net), el('td', '', n.description || '—'), place, el('td', '', n.on ? state(results.get(n.net), busy) : off), last);
            return tr;
        }
        function render() {
            const on = info.nets.filter(n => n.on).length;
            if (!info.nets.length) area.replaceChildren(el('p', 'net-empty muted', 'Noch keine weiteren Netze. Über das VPN ist bisher nur das Netz erreichbar, in dem das Gerät selbst hängt.'));
            else {
                const t = el('table', 'devices'); t.dataset.cols = 'off';
                t.innerHTML = '<thead><tr><th>Netz</th><th>Beschreibung</th><th>Herkunft</th><th>Erreichbar</th><th></th></tr></thead>';
                t.append(el('tbody', '', ...info.nets.map(row)));
                area.replaceChildren(t, el('p', 'fine muted', `${on} von höchstens ${info.max} Netzen`));
            }
            const free = ways.filter(w => !info.nets.some(n => n.net === w.net));
            routes.hidden = !free.length || !info.canEdit;
            routes.replaceChildren(el('span', 'fine muted', 'Aus der Routing-Tabelle des Geräts, zum Übernehmen anklicken:'), el('div', 'net-chips', ...free.map(w => {
                const b = button(w.net, ''), used = text.value.includes(w.net); b.className = 'chip mono' + (used ? ' active' : '');
                b.dataset.tip = [w.gateway && `über ${w.gateway}`, w.interface].filter(Boolean).join(', ') || 'Direkt angeschlossen';
                b.addEventListener('click', () => { text.value = used ? text.value.split('\n').filter(l => !l.trim().startsWith(w.net)).join('\n') : [text.value.trimEnd(), w.net].filter(Boolean).join('\n'); render(); });
                return b;
            })));
        }
        async function test() {
            const device = scope === 'device' ? id : from.value;
            if (!device) { toast('Zum Testen ist kein Gerät mit passendem Agent online.', 'warn'); return; }
            busy = true; results.clear(); run.disabled = true; render();
            try {
                const r = await check(device, scope === 'device' ? null : info.nets.filter(n => n.on).map(n => n.net));
                if (r.ok) { r.results.forEach(x => results.set(x.net, x)); if (scope === 'device') ways = r.routes; } else toast(r.message, 'error');
            } catch (e) { failed(e); }
            busy = false; run.disabled = false; render();
        }
        const run = button('Testen', 'secondary', test);
        run.dataset.tip = scope === 'device' ? 'Das Gerät spricht in jedem Netz ein paar übliche Adressen an.' : 'Das gewählte Gerät spricht in jedem Netz ein paar übliche Adressen an.';

        const content = [el('p', 'muted', 'Netze, die das Gerät erreicht, ohne selbst darin zu hängen. Sie gelten für das VPN ins Agent-Netzwerk, für SSH und RDP zu anderen Geräten und als Auswahl im Netzwerkscan.'), area];
        if (scope === 'device' && !info.supported) content.push(el('p', 'notice', `Weitere Netze brauchen Agent ${info.needs}, installiert ist ${info.version}. Eintragen geht schon, benutzt werden sie nach dem Update.`));
        if (info.canEdit) {
            text.rows = 3; text.id = 'net-new'; text.spellcheck = false; text.maxLength = 4000; text.placeholder = '10.20.0.0/24 Produktion\n10.30.0.0/24, 10.40.0.0/24';
            const label = el('label', '', 'Netze hinzufügen'); label.htmlFor = text.id;
            const form = el('form', 'net-form field', routes, label, text, el('p', 'fine muted', 'Eins je Zeile oder mit Komma getrennt, dahinter eine Beschreibung. Ein einzelnes Gerät mit /32. Möglich sind private Netze bis zur Größe /16.')), add = el('button', 'button', 'Hinzufügen');
            add.type = 'submit'; form.append(el('div', 'net-add', add)); content.push(form);
            text.addEventListener('input', render);
            form.addEventListener('submit', async e => { e.preventDefault(); if (!text.value.trim()) { text.focus(); return; } add.disabled = true; if (await act('add', { text: text.value })) { text.value = ''; render(); if (scope === 'device' && info.online && info.supported) test(); } add.disabled = false; });
        }
        const left = el('div', 'net-test', run);
        if (scope !== 'device') { from.setAttribute('aria-label', 'Testen von diesem Gerät aus'); left.append(el('span', 'fine muted', 'von'), from); }
        if (scope === 'device' && info.customerId && info.editCustomer) {
            const links = el('div', 'net-links fine'), jump = (label, s, target) => { const b = button(label, 'link'); b.className = 'link-button'; b.addEventListener('click', () => { d.close(); open(s, target, () => open(scope, id, closed)); }); return b; };
            links.append('Eintragen für ', jump(`den Kunden ${info.customer}`, 'customer', info.customerId), ' oder ', jump(`den Standort ${info.site}`, 'site', info.siteId)); content.push(links);
        }
        body.append(el('div', 'modal-head', el('div', null, el('h2', null, 'Weitere Netze'), el('small', 'muted', sub)), close), ...content, el('div', 'modal-actions net-actions', left, button('Schließen', 'secondary', shut)));
        d.append(body); d.addEventListener('cancel', e => { if (text.value.trim()) { e.preventDefault(); shut(); } });
        d.addEventListener('close', () => { d.remove(); closed?.(changed); });
        document.body.append(d); render(); d.showModal();
        if (scope === 'device') { if (info.online && info.supported) test(); else { run.disabled = true; run.dataset.tip = info.online ? `Dafür braucht das Gerät Agent ${info.needs}.` : 'Das Gerät ist offline.'; } }
        else try {
            const list = await call(`/api/networks/${scope}/${id}/devices`);
            from.replaceChildren(...(list.length ? list.map(x => new Option(scope === 'customer' ? `${x.name} (${x.site})` : x.name, x.id)) : [new Option('kein Gerät online', '')]));
            run.disabled = !list.length;
        } catch (e) { failed(e); }
    }

    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-extra-networks]');
        if (!b) return;
        b.closest('details')?.removeAttribute('open');
        open(b.dataset.extraNetworks, b.dataset.target);
    });
    window.bastionNetworks = { open, load, check, state, origin };
})();
