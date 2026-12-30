// „Microsoft 365“ in der Seitenleiste (ab 0.116.0): alle verbundenen Kunden im Vergleich. Von hier geht es zum einzelnen Microsoft 365 und zum Verbinden eines weiteren.
(() => {
    'use strict';
    const root = document.querySelector('[data-m365-all]');
    if (!root) return;
    const { el, button, input, field, copy, finds } = window.bastionDom, K = window.bastionScripts, { amount, when, status } = window.bastionM365;
    const kit = window.bastionAdKit('/m365'), { raw, badge, item, I } = kit, box = root.querySelector('[data-m365-table]'), Connect = root.dataset.connect === '1', Create = root.dataset.create === '1';
    const num = n => n === undefined || n === null ? null : n.toLocaleString(bastionLang.numbers), n = (r, key) => r.numbers[key], tab = (r, area, view) => `/m365/${r.id}?tab=${area}${view ? '&view=' + view : ''}`;
    let rows = null, turn = 0;

    // Unbekannt ist kein Null: Was Microsoft nicht herausgibt, bleibt leer und steht beim Sortieren hinten.
    const hot = (text, tone, href) => { const a = el('a', 'm3-num' + (tone ? ' ' + tone : ''), text); a.href = href; return a; };
    const count = (t, k, area, view, tone, more) => ({ t, k, v: r => n(r, k) ?? -1, kind: 'num', cls: 'num', c: r => n(r, k) === undefined ? null : hot(num(n(r, k)), tone?.(r) ?? '', tab(r, area, view)), ...more });
    const cols = [
        { t: 'Kunde', k: 'customer', v: r => r.customer, f: r => [r.customer], c: r => el('span', 'ad-two-lines', el('strong', null, raw('span', null, r.customer)), raw('small', 'muted', r.name === r.customer ? r.domain : [r.name, r.domain].filter(Boolean).join(' · '))) },
        { t: 'Stand', k: 'state', v: r => r.error ? 0 : r.read ? 2 : 1, kind: 'rank', f: r => r.error ? 'Verbindung gestört' : r.read ? 'Verbunden' : 'Noch nicht gelesen', c: r => status(r) },
        count('Benutzer', 'users', 'users'),
        count('Ohne Mehrfaktor', 'mfa', 'security', 'mfa', r => n(r, 'mfaAdmins') ? 'bad' : n(r, 'mfa') ? 'warn' : ''),
        { t: 'Sicherheitsbewertung', k: 'score', v: r => n(r, 'score') ?? -1, kind: 'num', cls: 'num', c: r => { const s = n(r, 'score'); return s === undefined ? null : hot(amount(s, '%'), s < 40 ? 'bad' : s < 60 ? 'warn' : '', tab(r, 'security', 'score')); } },
        { t: 'Lizenzen', k: 'used', v: r => n(r, 'used') ?? -1, kind: 'num', cls: 'num', c: r => n(r, 'used') === undefined ? null : hot(`${num(n(r, 'used'))} / ${num(n(r, 'bought'))}`, n(r, 'used') > n(r, 'bought') ? 'bad' : '', tab(r, 'licenses')) },
        count('Freie Lizenzen', 'free', 'licenses'),
        count('An gesperrten Konten', 'idle', 'licenses', 'idle', r => n(r, 'idle') ? 'warn' : ''),
        count('Volle Postfächer', 'full', 'mailboxes', 'boxes', r => n(r, 'full') ? 'warn' : ''),
        count('Weiterleitungen nach außen', 'forwards', 'mailboxes', 'forwards', r => n(r, 'forwards') ? 'warn' : ''),
        count('Defender', 'alerts', 'alerts', '', r => n(r, 'alertsHigh') ? 'bad' : n(r, 'alerts') ? 'warn' : ''),
        count('Störungen', 'outages', 'health', '', null, { hide: true }),
        count('Gäste', 'guests', 'users', '', null, { hide: true }),
        { t: 'Verwalten', k: 'manage', v: r => r.manage ? 0 : 1, kind: 'rank', f: r => r.manage ? 'An' : 'Nur lesen', c: r => r.manage ? badge({ text: 'An', tone: 'brand' }) : el('span', 'muted', 'Nur lesen') },
        { t: 'Zuletzt gelesen', k: 'read', v: r => r.read ? +new Date(r.read) : null, kind: 'date', c: r => r.read ? when(r.read) : null },
    ];
    const href = r => '/m365/' + r.id;
    function menu(list, x, y) {
        const r = list[0];
        window.bastionMenu(x, y, r.name, [item('open', I.go, 'Öffnen') + item('tab', I.tab, 'In neuem Tab öffnen'), item('customer', I.group, 'Kunden öffnen') + item('checks', I.check, 'Checks ansehen'), item('name', I.copy, 'Name kopieren') + item('id', I.copy, 'Verzeichnis-ID kopieren')],
            what => ({ open: () => { location.href = href(r); }, tab: () => window.open(href(r), '_blank'), customer: () => { location.href = `/customers/${r.customerId}?tab=m365`; }, checks: () => { location.href = href(r) + '?tab=checks'; }, name: () => copy(r.name), id: () => copy(r.directory) })[what]());
    }
    let grid = null, search = null;
    function draw() {
        if (!rows.length) {
            grid = null;
            box.replaceChildren(kit.blank('cloud', 'Noch kein Microsoft 365 verbunden', 'Verbinde das Microsoft 365 eines Kunden. Bastion zeigt dann Benutzer, Lizenzen, Sicherheit und Postfächer und meldet sich, wenn etwas auffällt.', Connect && button('Kunden hinzufügen', '', add)));
            return;
        }
        if (!grid) {
            grid = kit.grid('m365-all', { cols, id: r => r.id, title: r => r.name, open: r => { location.href = href(r); }, href, menu, one: 'Microsoft 365', many: 'Microsoft 365' });
            search = kit.finder('Suchen …', q => grid.where(q.trim() ? r => finds([r.customer, r.name, r.domain, r.organization].filter(Boolean).join(' '), q) : null));
            const sum = el('span', 'muted'); grid.sum = sum;
            box.replaceChildren(el('section', 'card ad-card', el('header', null, el('div', null, el('h2', null, 'Alle Kunden', ' ', sum), el('p', 'muted', 'Ein Klick auf eine Zahl öffnet, was dahintersteht. Leer heißt, dass Microsoft es hier nicht herausgibt.')), el('span', 'remote-spacer'), search), grid.box));
        }
        grid.sum.textContent = num(rows.length); grid.set(rows);
    }
    async function load(silent) {
        const mine = ++turn, r = await kit.ask('List'); if (mine !== turn) return;
        if (!r.ok) { if (!silent) box.replaceChildren(kit.blank('warn', 'Das ließ sich nicht laden', r.message)); return; }
        if (window.bastionFresh.same('m365all', r) && rows) return;
        rows = r.rows; draw();
    }

    // ---- Kunden hinzufügen ----
    async function add() {
        const f = K.dialog('Microsoft 365 hinzufügen', 'cm-connect'), list = el('div', 'm3-choose'); f.d.dataset.noDraft = f.d.dataset.noDirty = '';
        f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Weiter'; f.ok.disabled = true;
        const r = await kit.ask('Customers'); if (!f.d.isConnected) return;
        if (!r.ok) { f.content.replaceChildren(el('p', 'av-error', r.message)); return; }
        const name = input('', { max: 200, placeholder: 'Name des Kunden' }), start = r.rows.length ? 'known' : 'new';
        let mode = start, picked = null;
        const line = c => {
            const i = el('input'), l = el('label', 'm3-line', i, raw('span', null, c.name), c.count ? el('small', 'muted', c.count === 1 ? 'schon 1 verbunden' : `schon ${c.count} verbunden`) : null);
            i.type = 'radio'; i.name = 'm365-customer'; i.checked = picked === c.id; i.addEventListener('change', () => { picked = c.id; ready(); }); return l;
        };
        const show = q => { const hits = r.rows.filter(c => finds(c.name, q)); list.replaceChildren(...hits.length ? hits.map(line) : [el('p', 'muted', 'Nichts passt zur Suche.')]); };
        const find = kit.finder('Kunden suchen …', show), known = el('div', 'm3-side', find, list), fresh = el('div', 'm3-side', field('Name', name, 'Adresse, Kontakte und Standorte trägst du später beim Kunden ein.'));
        const ready = () => { f.ok.disabled = mode === 'known' ? !picked : !name.value.trim(); };
        const tabs = el('div', 'm3-modes');
        const turnTo = to => { mode = to; known.hidden = to !== 'known'; fresh.hidden = to !== 'new'; for (const b of tabs.children) b.setAttribute('aria-pressed', b.dataset.mode === to); ready(); if (to === 'new') name.focus(); };
        for (const [key, text] of [['known', 'Vorhandener Kunde'], ['new', 'Neuer Kunde']]) { const b = button(text, 'secondary small', () => turnTo(key)); b.dataset.mode = key; tabs.append(b); }
        name.addEventListener('input', ready); name.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); if (!f.ok.disabled) f.ok.click(); } });
        show(''); f.content.replaceChildren(...[r.rows.length && Create ? tabs : null, known, fresh].filter(Boolean));
        if (!r.rows.length && !Create) { f.content.replaceChildren(el('p', 'notice info-box', 'Es gibt noch keinen Kunden, bei dem du verbinden darfst.')); return; }
        turnTo(start);
        f.ok.onclick = () => f.busy(async () => {
            let id = picked;
            if (mode === 'new') { const made = await kit.post('Customer', { name: name.value.trim() }); if (!made.ok) { f.say(made.message); return; } id = made.id; }
            f.d.close(); window.bastionM365(id, 'connect read disconnect', () => load(true)).connect();
        });
    }
    document.querySelector('[data-m365-add]')?.addEventListener('click', add);
    load(); window.bastionFresh.every(() => load(true), { seconds: () => rows?.some(r => r.reading) ? 8 : 30 });
})();
