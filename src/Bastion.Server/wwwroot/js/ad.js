// „Active Directory“ im Reiter „Serverrollen“ (ab 0.103.0): Übersicht, Verzeichnis mit Baum wie bei Microsoft, Konten prüfen, Replikation, Richtlinien, Papierkorb.
// Alles kommt aus dem gespeicherten Stand und lässt sich live abfragen. Geändert wird immer auf dem Domänencontroller, danach liest der Agent den betroffenen Teil neu.
(() => {
    'use strict';
    const root = document.querySelector('[data-ad]');
    if (!root) return;
    const Page = root.dataset.base, Rights = new Set(root.dataset.can.split(' ')), { el, icon, button, iconButton, input, select, field, call, copy } = window.bastionDom;
    /** Was der Benutzer darf (ab 0.107.0 je Aufgabe). edit fragt nach der Art des Objekts, wie AdChanges.Rights am Server. */
    const may = right => window.bastionMay('ad.' + right), Of = { user: 'users', mail: 'users', msa: 'users', group: 'groups', pc: 'computers', domain: 'folders', ou: 'folders', dir: 'folders' };
    const can = {
        logoff: Rights.has('logoff'), unlock: may('password.unlock'), reset: may('password.reset'), join: may('manage.members'), move: may('manage.folders'), toggle: may('manage.switch'), leave: may('manage.leave'), sync: may('manage.sync'), policies: may('manage.policies'),
        remove: may('delete.objects'), restore: may('delete.restore'), admin: may('admin.accounts'), rules: may('admin.passwordrules'), roles: may('admin.roles'), bin: may('admin.bin'), edit: kind => Of[kind] ? may('manage.' + Of[kind]) : false,
    };
    can.create = ['user', 'group', 'pc', 'mail', 'ou'].some(can.edit);
    const kit = window.bastionAdKit(Page), { I, raw, act, badge, sign, name, link, when, facts, card, notice, blank, swatch, grid, item } = kit;
    const main = root.querySelector('[data-ad-main]'), nav = root.querySelector('[data-ad-nav]'), off = window.bastionMenu.off, Offline = 'Dafür muss der Domänencontroller online sein';
    const num = n => n.toLocaleString(bastionLang.numbers), day = iso => iso ? new Date(iso).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }) : '';
    let online = root.dataset.online === '1', info = null, st = {};

    // ---- Adresse ----
    const Keys = ['ad', 'folder', 'query', 'q', 'scope', 'all', 'look', 'policy', 'part'];
    const read = () => { const u = new URLSearchParams(location.search); return Object.fromEntries(Keys.map(k => [k, u.get(k) ?? '']).filter(([, v]) => v)); };
    const href = s => `${Page}?${new URLSearchParams({ tab: 'ad', ...Object.fromEntries(Object.entries(s).filter(([, v]) => v)) })}`;
    const itemHref = r => ops.folder(r) ? href({ ad: 'dir', folder: r.id }) : href({ ad: 'dir', folder: r.id, item: r.id });
    function go(next, { replace, keep } = {}) {
        st = keep ? { ...st, ...next } : next;
        for (const k of Object.keys(st)) if (!st[k]) delete st[k];
        const url = new URL(href(st), location.origin);
        history[replace ? 'replaceState' : 'pushState'](null, '', url);
        paint();
    }
    addEventListener('popstate', () => { if (new URLSearchParams(location.search).get('tab') !== 'ad') return; st = read(); paint(); });

    // ---- Laden ----
    const views = {}, Tabs = ['ov', 'dir', 'acc', 'rep', 'pol', 'bin'];
    const tab = () => Tabs.includes(st.ad) ? st.ad : 'ov', view = () => views[tab()] ??= build[tab()]();
    let turn = 0;
    const stand = window.bastionStand({ root, setState: (text, kind) => { const s = root.querySelector('[data-live-state]'); s.textContent = text; s.className = 'status ' + (kind || ''); }, load });
    async function load(live, chosen) {
        const v = view(), mine = ++turn;
        if (live) {
            const parts = await Promise.all(v.kinds.map(kind => kit.post('AdLive', { kind })));
            const wrong = parts.filter(p => !p.ok);
            if (wrong.length) window.bastionToast(wrong[0].message, 'error', 9000);
        }
        const r = await v.load();
        // Inzwischen steht etwas anderes da, oder jemand hat gerade ein Menü offen.
        if (mine !== turn || !live && !chosen && r.ok && v.done && window.bastionFresh.busy()) return;
        if (!r.ok && !r.empty) { if (live || chosen || !v.done) { window.bastionToast(r.message, 'error'); if (!v.done) v.box.replaceChildren(blank('warn', 'Das ließ sich nicht laden', r.message)); } return; }
        online = r.online !== false;
        for (const b of root.querySelectorAll('[data-need-online]')) { b.disabled = !online; if (online) delete b.dataset.tip; else b.dataset.tip = Offline; }
        const show = stand.show(live && r.ok ? { ...r, live: true } : r);
        if (!r.ok) {
            v.done = false; v.box.replaceChildren(blank('dom', 'Noch keine Daten', r.message, online ? act('again', 'Jetzt live abfragen', '', () => root.querySelector('[data-live-refresh]').click()) : null));
            return;
        }
        if (!show && !chosen && v.done) return;
        if (!v.done) { v.box.replaceChildren(...v.parts); v.done = true; }
        v.draw(r.data);
        const warn = v.box.querySelector(':scope > .ad-stale');
        const text = !online ? notice('warn', `${root.dataset.name} ist gerade offline.`, `Du siehst den Stand vom ${when(r.at)}. Ändern kannst du erst wieder, wenn der Server da ist, oder über einen anderen Domänencontroller mit Agent.`) : r.error ? notice('warn', 'Der letzte Abruf hat nicht geklappt.', r.error) : null;
        if (warn) warn.remove();
        if (text) { text.classList.add('ad-stale'); v.box.prepend(text); }
        if (r.data.tabs) badges(r.data.tabs);
    }
    function badges(t) {
        const set = (key, n, tone) => { const a = nav.querySelector(`[data-ad-tab="${key}"]`); a.querySelector('.count-badge')?.remove(); if (n) a.append(el('span', 'count-badge ' + tone, num(n))); };
        set('acc', t.accounts, 'warn'); set('rep', t.replication, 'bad');
    }
    function paint() {
        for (const a of nav.querySelectorAll('[data-ad-tab]')) { const on = a.dataset.adTab === tab(); a.classList.toggle('active', on); if (on) { a.setAttribute('aria-current', 'page'); if (nav.scrollWidth > nav.clientWidth) nav.scrollLeft = a.offsetLeft - 40; } else a.removeAttribute('aria-current'); }
        const v = view();
        if (main.firstChild !== v.box) main.replaceChildren(v.box);
        if (!v.done) v.box.replaceChildren(el('section', 'card ad-empty', el('p', 'muted', 'Lade …')));
        load(false, true);
    }
    const get = (handler, args) => kit.ask(handler, args);
    /** Nach einer Änderung: warten, bis der Agent den Teil neu gelesen hat, dann neu zeichnen. */
    let after = 0;
    async function changed(...kinds) {
        const mine = ++after;
        root.querySelector('[data-live-state]').textContent = 'Wird aktualisiert …';
        await kit.ask('AdWait');
        if (mine !== after) return;
        for (const v of Object.values(views)) if (v !== view()) v.done = false;
        load(false, true);
    }
    const A = { can, online: () => online, info: () => info ?? { folders: [], suffixes: [] }, after: changed };
    const ops = window.bastionAdObjects(kit, A), props = window.bastionAdProps(kit, ops, A);
    /** Fenster brauchen den Ordnerbaum und die Regel der Domäne, auch wenn „Verzeichnis“ noch nicht offen war. */
    async function ready() { if (info) return true; const r = await get('AdTree', {}); if (r.ok) info = r.data; else window.bastionToast(r.message, 'error'); return !!info; }
    const withInfo = fn => async (...a) => { if (await ready()) return fn(...a); };
    const openProps = withInfo((id, t) => props.open(id, t));
    /** Knopf, der den Domänencontroller braucht. */
    const need = b => { b.dataset.needOnline = ''; if (!online) { b.disabled = true; b.dataset.tip = Offline; } return b; };

    // ---- Rechtsklick auf Objekte ----
    function objectMenu(rows, x, y) {
        const one = rows.length === 1 ? rows[0] : null, all = fn => rows.every(fn), some = fn => rows.some(fn), wait = online ? '' : Offline, folders = some(ops.folder), title = one ? one.name : `${ops.amount(rows)} ausgewählt`;
        const fixed = some(r => r.system) ? 'Das gehört zur Domäne selbst und bleibt, wie es ist' : wait, usable = all(r => r.kind !== 'foreign');
        const locked = rows.filter(r => kit.has(r, 'locked')), offRows = rows.filter(r => kit.has(r, 'off'));
        const groups = [];
        if (one && ops.folder(one)) groups.push(item('enter', I.go, 'Öffnen') + item('tab', I.tab, 'In neuem Tab öffnen'));
        if (one?.device) groups.push(item('device', I.pc, 'Gerät öffnen') + item('tab', I.tab, 'Gerät in neuem Tab öffnen'));
        else if (one?.kind === 'pc' && !one.device && install) groups.push(item('install', I.get, 'Agent installieren …'));
        if ((can.unlock || can.reset) && all(ops.user)) groups.push((locked.length && can.unlock ? item('unlock', I.open, one ? 'Konto entsperren' : 'Konten entsperren', off(wait)) : '') + (one && can.reset ? item('password', I.key, 'Kennwort zurücksetzen …', off(wait)) : '') + (can.reset ? item('must', I.key, 'Kennwort bei der nächsten Anmeldung ändern', off(wait)) : ''));
        if (usable) {
            if (can.create && one && ops.folder(one) && one.kind !== 'dir') groups.push(createItems(wait));
            groups.push((folders || !can.join ? '' : item('join', I.group, 'Einer Gruppe hinzufügen …', off(wait))) + (!can.move || some(r => r.kind === 'domain') ? '' : item('move', I.move, 'Verschieben …', off(fixed))) + (one && ops.user(one) && can.edit('user') ? item('copy', I.copy, 'Kopieren …', off(wait)) : '') + (one && can.edit(one.kind) && !['pc', 'domain', 'msa'].includes(one.kind) ? item('rename', I.pen, 'Umbenennen …', off(fixed)) : ''));
            if (all(ops.account)) groups.push((offRows.length && can.toggle ? item('enable', I.on, one ? 'Konto aktivieren' : 'Konten aktivieren', off(wait)) : '') + (offRows.length < rows.length && can.toggle ? item('disable', I.off, one ? 'Konto deaktivieren …' : 'Konten deaktivieren …', off(fixed && some(r => r.system && r.kind === 'pc') ? fixed : wait)) : '') + (one && ops.user(one) && can.leave ? item('leave', I.exit, 'Mitarbeiter ausscheiden lassen …', off(fixed)) : ''));
        }
        if (can.remove && usable && !some(r => r.kind === 'domain')) groups.push(item('delete', I.bin, 'Löschen …', off(fixed), 'danger'));
        if (one) groups.push((one.placeId && (st.q || st.query || tab() !== 'dir') ? item('place', I.dir, 'Ordner öffnen') : '') + item('sam', I.copy, one.sam ? 'Anmeldenamen kopieren' : 'Namen kopieren') + item('props', I.set, 'Eigenschaften'));
        else groups.push(item('names', I.copy, 'Namen kopieren'));
        window.bastionMenu(x, y, title, groups, withInfo(a => run(a, rows)));
    }
    const createItems = wait => [['user', I.user, 'Neuer Benutzer …'], ['group', I.group, 'Neue Gruppe …'], ['pc', I.pc, 'Neuer Computer …'], ['mail', I.mail, 'Neuer Kontakt …'], ['ou', I.ou, 'Neue Organisationseinheit …']].filter(([k]) => can.edit(k)).map(([k, i, t]) => item('new:' + k, i, t, off(wait))).join('');
    const install = document.querySelector('.side-install') && root.querySelector('[data-install-open]');
    function run(a, rows) {
        const one = rows[0], only = fn => rows.filter(fn);
        if (a.startsWith('new:')) return ops.create(a.slice(4), one);
        switch (a) {
            case 'enter': return go({ ad: 'dir', folder: one.id });
            case 'place': return go({ ad: 'dir', folder: one.placeId });
            case 'tab': return open(one.device ? `/devices/${one.device.id}` : itemHref(one), '_blank', 'noopener');
            case 'device': return location.assign(`/devices/${one.device.id}`);
            case 'install': return install.click();
            case 'unlock': return ops.unlock(only(r => kit.has(r, 'locked')));
            case 'password': return ops.password(one);
            case 'must': return ops.mustChange(rows);
            case 'join': return ops.join(rows);
            case 'move': return ops.move(rows);
            case 'copy': return ops.create('user', info.folders.find(f => f.id === one.placeId) ?? info.folders[0], one);
            case 'rename': return ops.rename(one);
            case 'enable': return ops.enable(only(r => kit.has(r, 'off')), true);
            case 'disable': return ops.enable(only(r => !kit.has(r, 'off')), false);
            case 'leave': return ops.leave(one);
            case 'delete': return ops.remove(rows);
            case 'sam': return copy(one.sam || one.name);
            case 'names': return copy(rows.map(r => r.name).join('\n'));
            default: return props.open(one.id);
        }
    }
    const openRow = r => ops.folder(r) ? go({ ad: 'dir', folder: r.id }) : openProps(r.id);
    /** Knöpfe über der Liste, sobald etwas markiert ist. */
    const bulk = () => [
        can.unlock && { label: 'Entsperren', run: withInfo(r => ops.unlock(r.filter(x => kit.has(x, 'locked')))), when: r => r.some(x => kit.has(x, 'locked')) },
        can.join && { label: 'Zu Gruppe hinzufügen …', run: withInfo(r => ops.join(r)), when: r => !r.some(ops.folder) }, can.move && { label: 'Verschieben …', run: withInfo(r => ops.move(r)), when: r => !r.some(x => x.system) },
        can.reset && { label: 'Kennwort beim nächsten Anmelden ändern', run: withInfo(r => ops.mustChange(r)), when: r => r.every(ops.user) },
        can.toggle && { label: 'Aktivieren', run: r => ops.enable(r, true), when: r => r.every(x => kit.has(x, 'off')) }, can.toggle && { label: 'Deaktivieren …', run: r => ops.enable(r.filter(x => !kit.has(x, 'off')), false), when: r => r.every(ops.account) && r.some(x => !kit.has(x, 'off')) },
        can.remove && { label: 'Löschen …', run: withInfo(r => ops.remove(r)), when: r => !r.some(x => x.system || ops.folder(x)) },
    ].filter(Boolean).map(b => ({ ...b, run: r => online ? b.run(r) : window.bastionToast(Offline, 'error') }));
    const nameCol = { t: 'Name', k: 'name', v: r => r.name, c: r => name(r.kind, r.name, r.kind === 'group' && r.members !== null && !r.sub ? null : r.sub, { row: r, href: itemHref(r) }) };
    const deviceCell = r => r.device ? [link(`/devices/${r.device.id}`, r.device.name), ' ', el('span', 'status ' + (r.device.online ? 'online' : ''), r.device.online ? 'Online' : 'Offline')] : r.kind !== 'pc' ? null : kit.has(r, 'off') ? el('span', 'muted', 'Konto ist deaktiviert') : [badge({ tone: 'warn', text: 'Ohne Agent' }), install && [' ', button('Installieren …', 'secondary small', () => install.click())]].flat();
    const folderLink = r => r.placeId ? link(href({ ad: 'dir', folder: r.placeId }), r.place.split('/').slice(1).join(' › ') || r.place) : null;

    const goTo = to => { const [t, x] = to.split(':'); go(t === 'acc' ? { ad: 'acc', look: x } : t === 'dir' ? ['locked', 'soon', 'noagent'].includes(x) ? { ad: 'dir', query: x } : { ad: 'dir', folder: x, item: x } : { ad: t }); if (t === 'dir' && /^[0-9a-f]{32}$/.test(x ?? '')) openProps(x); };
    root.addEventListener('click', e => {
        const a = e.target.closest('a[href]');
        if (!a || e.defaultPrevented || e.button || e.ctrlKey || e.metaKey || e.shiftKey) return;
        const u = new URL(a.href, location.origin);
        if (u.pathname !== Page || u.searchParams.get('tab') !== 'ad') return;
        e.preventDefault();
        go(Object.fromEntries(Keys.map(k => [k, u.searchParams.get(k)]).filter(([, v]) => v)));
        if (u.searchParams.get('item')) openProps(u.searchParams.get('item'));
    });

    const build = {
        // ---- Übersicht ----
        ov() {
            const head = el('article', 'card ad-prod'), list = el('div');
            return {
                kinds: ['ad.base', 'ad.objects', 'ad.repl', 'ad.gpos', 'ad.deleted'], box: el('div', 'ad-view'), parts: [head, list], load: () => get('AdOverview'),
                draw(d) {
                    head.className = `card ad-prod ${d.state.tone}`;
                    const n = (v, one, many) => v === null ? null : ops.count(v, one, many), go1 = (to, text) => link(href(to), text);
                    head.replaceChildren(el('div', 'ad-top1', el('span', 'ad-i ' + d.state.tone, icon(I.dom)), el('div', 'ad-h', el('h3', null, raw('span', null, d.domain), badge(d.state)), el('p', 'muted', raw('span', null, d.netbios), ' · Gesamtstruktur ', raw('span', null, d.forest))),
                        el('div', 'ad-r', d.readOnly ? badge({ tone: 'outline', text: 'Schreibgeschützter Domänencontroller' }) : d.pdc ? badge({ tone: 'ok', text: 'Dieser Server ist PDC' }) : null, d.place && el('small', 'muted', 'Standort ', raw('span', null, d.place)))),
                    facts([['Domänencontroller', raw('span', null, d.controllers.join(', '))], ['Funktionsebene', d.level], d.users !== null && ['Benutzer', d.usersOff ? `${num(d.users)}, davon ${num(d.usersOff)} deaktiviert` : num(d.users)], d.users !== null && ['Computer', ...d.noAgent ? [`${num(d.computers)}, davon `, go1({ ad: 'dir', query: 'noagent' }, `${num(d.noAgent)} ohne Bastion-Agent`)] : [num(d.computers)]], d.users !== null && ['Gruppen', num(d.groups)],
                        ['Papierkorb', d.bin === null ? 'Nicht bekannt' : d.bin ? d.keepDays ? `An, ${d.keepDays} Tage` : 'An' : 'Aus'], d.entra && ['Entra Connect', link(`/devices/${d.entra.id}?tab=entra`, d.entra.name), d.entra.last ? `, zuletzt am ${when(d.entra.last)}` : '', ' ', d.entra.mark.tone === 'ok' ? null : badge(d.entra.mark)], ['Dienste', d.services.length ? d.servicesOk ? `${d.services.join(', ')} laufen` : 'Nicht alle laufen, siehe unten' : 'Nicht bekannt']]));
                    list.replaceChildren(d.issues.length ? card('Auffälligkeiten', 'Was du dir ansehen solltest, das Wichtigste oben.', kit.issues(d.issues, goTo)) : card('Auffälligkeiten', null, el('p', 'ad-fine', icon(I.check), 'Alles in Ordnung. Bastion hat nichts gefunden.')));
                },
            };
        },

        // ---- Verzeichnis ----
        dir() {
            const q = kit.finder('Name, Anmeldename oder E-Mail …', () => { clearTimeout(timer); timer = setTimeout(() => go({ ...st, q: q.input.value.trim(), query: '' }, { replace: true }), 250); }), scope = select([['one', 'Dieser Ordner'], ['sub', 'Mit Unterordnern'], ['', 'Ganze Domäne']], '');
            let timer = 0, data = null;
            scope.setAttribute('aria-label', 'Wo suchen?'); scope.dataset.noDraft = ''; q.input.name = 'ad-q';
            const fold = act('ou', 'Ordner', 'secondary ad-fold', () => box.classList.toggle('fold')), own = act('set', 'Ordner-Eigenschaften', 'secondary ad-hm', () => { if (data) openProps(here().id); });
            const fresh = need(act('plus', 'Neu', '', withInfo(() => kit.under(fresh, `In „${here().name}“ anlegen`, [createItems('')], a => ops.create(a.slice(4), here())))));
            fresh.append(icon(I.down));
            const bar = el('div', 'ad-bar ad-dirbar', fold, q, scope, el('span', 'remote-spacer'), own, can.create && fresh);
            const store = `bastion.ad.${root.dataset.id}`, title = raw('strong', null, ''), eye = iconButton(I.eye, 'Erweiterte Ansicht: auch Systemordner zeigen', () => go({ ...st, all: st.all ? '' : '1' }, { replace: true }));
            const t = kit.tree({ store, start: n => n.fold || n.folder && (n.folder.parent < 0 || n.folder.parent === 0 && n.folder.kind === 'ou' && !n.folder.system), href: n => n.query ? href({ ad: 'dir', query: n.query }) : href({ ad: 'dir', folder: n.id }), pick: n => { box.classList.remove('fold'); go(n.query ? { ad: 'dir', query: n.query, all: st.all } : { ad: 'dir', folder: n.id, all: st.all, scope: st.scope }); },
                menu: (n, x, y) => { if (n.query || n.fold) return; objectMenu([{ ...n.folder, marks: [], admin: false, placeId: info.folders[n.folder.parent]?.id }], x, y); } });
            const side = el('aside', 'card ad-tree', el('div', 'ad-th', title, eye), t.box), path = el('div', 'ad-path'), total = el('span', 'muted'), hold = el('div'), list = el('section', 'card ad-list', el('div', 'ad-lh', path, total), hold);
            scope.addEventListener('change', () => go({ ...st, scope: scope.value, query: '' }, { replace: true }));
            const here = () => { const p = data?.list.path.at(-1), f = p && info?.folders.find(x => x.id === p.id); return f ?? info?.folders[0] ?? { id: '', name: '' }; };
            const status = { t: 'Status', k: 'state', c: r => r.marks.map(badge) }, last = { t: 'Letzte Anmeldung', k: 'last', v: r => r.last ?? '', c: r => when(r.last), kind: 'date' }, about = { t: 'Beschreibung', k: 'note', v: r => r.note, c: r => r.note && raw('span', null, r.note) }, type = { t: 'Typ', k: 'type', v: r => r.type, c: r => r.type }, where = { t: 'Ordner', k: 'place', v: r => r.place, c: folderLink };
            const ends = { t: 'Kennwort läuft ab', k: 'ends', v: r => r.ends ?? '', kind: 'date', c: r => !r.ends ? null : new Date(r.ends) < new Date() ? el('span', 'ad-warn', day(r.ends)) : day(r.ends) };
            const members = { t: 'Mitglieder', k: 'members', v: r => r.members ?? -1, kind: 'num', cls: 'num', c: r => r.members === null ? null : num(r.members) }, sys = { t: 'Betriebssystem', k: 'os', v: r => r.os, c: r => r.os && raw('span', null, r.os) };
            const sets = {
                list: [nameCol, type, status, about, last, { ...ends, hide: true }, { ...members, hide: true }, { ...sys, hide: true }, { ...where, hide: true }], find: [nameCol, type, status, where, { ...about, hide: true }, { ...last, hide: true }],
                grp: [nameCol, type, members, about, { ...where, hide: true }], comp: [nameCol, { t: 'Gerät in Bastion', k: 'device', v: r => r.device?.name ?? '', f: r => r.device ? [r.device.online ? 'Online' : 'Offline'] : kit.has(r, 'off') ? 'Deaktiviert' : 'Ohne Agent', c: deviceCell }, sys, status, last, { t: 'BitLocker', k: 'key', v: r => r.bitlocker ? 1 : 0, c: r => r.bitlocker ? 'Schlüssel im AD' : null }, { ...about, hide: true }, { ...where, hide: true }],
            }, made = {};
            const table = k => made[k] ??= grid('dir-' + k, { cols: sets[k], id: r => r.kind === 'domain' ? null : r.id, title: r => r.name, open: openRow, href: itemHref, menu: objectMenu, one: 'Objekt', many: 'Objekte', none: 'Der Ordner ist leer.', bulk: bulk().length ? bulk() : null, cls: r => r.id === data?.list.focus ? 'ad-focus' : null });
            const box = el('div', 'ad-view');
            box.addEventListener('contextmenu', e => {
                // Freie Fläche unter der Liste: neu anlegen, wie bei Microsoft.
                if (e.defaultPrevented || e.shiftKey || !e.target.closest('.ad-list') || e.target.closest('a, button, input, tr') || !data || st.query) return;
                e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, here().name, [...can.create ? [createItems(online ? '' : Offline)] : [], item('props', I.set, 'Ordner-Eigenschaften')], withInfo(a => a === 'props' ? props.open(here().id) : ops.create(a.slice(4), here())));
            });
            return {
                kinds: ['ad.objects', 'ad.base'], box, parts: [bar, el('div', 'ad-two', side, list)],
                async load() {
                    const [a, b] = await Promise.all([get('AdTree', { all: st.all ? 'true' : '' }), get('AdList', { folder: st.folder, scope: st.scope || (st.q ? 'all' : ''), q: st.q, query: st.query, all: st.all ? 'true' : '' })]);
                    return !a.ok ? a : !b.ok ? b : { ...b, at: a.at < b.at ? a.at : b.at, error: b.error ?? a.error, data: { tree: a.data, list: b.data } };
                },
                draw(d) {
                    data = d; info = d.tree;
                    if (document.activeElement !== q.input) q.input.value = st.q ?? '';
                    if (scope.value !== (st.scope ?? '')) scope.value = st.scope ?? '';
                    title.textContent = d.tree.domain ?? ''; eye.classList.toggle('on', !!st.all);
                    const qs = d.tree.queries, saved = { id: '#q', name: 'Gespeicherte Abfragen', say: true, sign: 'star', fold: true, kids: [['locked', 'Gesperrte Konten', 'w'], ['soon', 'Kennwort läuft bald ab'], ['noagent', 'Computer ohne Agent', 'w']].map(([k, n, tone]) => ({ id: '#' + k, query: k, name: n, say: true, sign: 'star', count: qs[k], tone, kids: [] })) };
                    if (d.list.gone) { window.bastionToast('Diesen Ordner gibt es nicht mehr.', 'error'); go({ ad: 'dir' }, { replace: true }); return; }
                    const at = d.list.path.at(-1), searching = !!st.q;
                    t.show([saved, ...kit.nest(d.tree.folders)], st.query ? '#' + st.query : searching && !st.scope ? d.tree.folders[0]?.id : at?.id);
                    path.replaceChildren(...st.query ? [el('strong', null, saved.kids.find(k => k.query === st.query)?.name ?? '')] : (searching && !st.scope ? d.list.path.slice(0, 1) : d.list.path).flatMap((p, i, l) => [i ? el('i', null, '›') : '', i < l.length - 1 || searching ? link(href({ ad: 'dir', folder: p.id }), p.name) : raw('strong', null, p.name)]), ...searching ? [el('i', null, '›'), el('strong', null, `Suche nach „${st.q}“`)] : []);
                    const rows = d.list.rows, n = d.list.total;
                    total.textContent = searching ? st.scope ? ops.count(n, 'Treffer', 'Treffer') : n === 1 ? '1 Treffer in der ganzen Domäne' : `${num(n)} Treffer in der ganzen Domäne` : n > rows.length ? `${num(rows.length)} von ${num(n)} Objekten` : ops.count(n, 'Objekt', 'Objekte');
                    // Reine Gruppen- und Computerordner bekommen die Spalten, die dort zählen.
                    const real = rows.filter(r => !ops.folder(r)), k = st.query === 'noagent' ? 'comp' : searching || st.query ? 'find' : real.length && real.every(r => r.kind === 'group') ? 'grp' : real.length && real.every(r => r.kind === 'pc') ? 'comp' : 'list', g = table(k);
                    if (hold.firstChild !== g.box) hold.replaceChildren(g.box);
                    g.set(rows, { text: searching ? 'Nichts gefunden.' : st.query ? 'Zurzeit keine, das ist gut.' : 'Der Ordner ist leer.', fresh: st.last !== at?.id });
                    own.hidden = fresh.hidden = !!st.query;
                },
            };
        },

        // ---- Konten prüfen ----
        acc() {
            const Look = [['', 'Alles Auffällige'], ['locked', 'Gesperrt'], ['expired', 'Kennwort abgelaufen'], ['ended', 'Konto abgelaufen'], ['soon', 'Läuft bald ab'], ['stale', 'Lange nicht angemeldet'], ['aes', 'Keine AES-Schlüssel'], ['nopass', 'Kein Kennwort nötig'], ['never', 'Kennwort läuft nie ab'], ['admin', 'Mit Admin-Rechten']];
            const chips = el('div', 'ad-chips'), Standard = ['30', '90', '180'], days = select([...Standard.map(d => [d, `Seit über ${d} Tagen`]), ['own', 'Benutzerdefiniert …']], '90');
            days.setAttribute('aria-label', 'Ab wann gilt ein Konto als lange nicht angemeldet?'); days.dataset.noDraft = '';
            let limit = '90', rows = [], text = '';
            try { limit = localStorage.getItem('bastion.ad.days') || '90'; } catch { }
            const showDays = () => { if (![...days.options].some(o => o.value === limit)) days.insertBefore(new Option(`Seit über ${limit} Tagen`, limit), days.lastChild); days.value = limit; };
            showDays();
            days.addEventListener('change', async () => {
                let v = days.value;
                if (v === 'own') { v = await window.bastionPrompt('Ab so vielen Tagen ohne Anmeldung fällt ein Konto auf.', limit, { title: 'Lange nicht angemeldet', label: 'Tage', maxLength: 4 }); if (!/^\d+$/.test(v ?? '') || +v < 1 || +v > 3650) { if (v !== null) window.bastionToast('Bitte eine Zahl zwischen 1 und 3650 eingeben.', 'error'); showDays(); return; } v = String(+v); }
                limit = v; try { localStorage.setItem('bastion.ad.days', v); } catch { }
                showDays(); load(false, true);
            });
            const Do = { unlock: ['Entsperren', 'open', 'unlock'], password: ['Kennwort …', 'key', 'reset'], disable: ['Deaktivieren …', 'off', 'toggle'], delete: ['Löschen …', 'bin', 'remove'] };
            const g = grid('accounts', {
                cols: [{ t: 'Konto', k: 'name', v: a => a.row.name, c: a => name(a.row.kind, a.row.name, a.row.sub, { row: a.row, href: itemHref(a.row) }) }, { t: 'Was auffällt', k: 'why', c: a => el('span', 'ad-marks', ...a.why.map(badge)), f: a => a.why.map(m => m.text) }, { t: 'Seit', k: 'since', v: a => a.sort, kind: 'num', c: a => a.since }, { t: 'Ordner', k: 'place', v: a => a.row.place, c: a => folderLink(a.row), hide: false },
                    { t: 'Empfehlung', k: 'advice', v: a => a.advice, c: a => a.from ? [a.advice, ' ', a.from.id.startsWith('00000000') ? raw('strong', null, a.from.name) : link(`/devices/${a.from.id}`, a.from.name)] : a.advice },
                    { act: true, c: a => { const d = Do[a.do]; if (!d || !can[d[2]]) return null; const b = need(act(d[1], d[0], 'secondary small', withInfo(() => a.do === 'unlock' ? ops.unlock([a.row]) : a.do === 'password' ? ops.password(a.row) : a.do === 'disable' ? ops.enable([a.row], false) : ops.remove([a.row])))); return b; } }],
                id: a => a.row.id, title: a => a.row.name, open: a => openProps(a.row.id, a.row.kind === 'user' ? 'acc' : undefined), href: a => itemHref(a.row), menu: (l, x, y) => objectMenu(l.map(a => a.row), x, y), one: 'Konto', many: 'Konten', none: 'Hier fällt nichts auf.',
                bulk: bulk().length ? bulk().map(b => ({ ...b, run: l => b.run(l.map(a => a.row)), when: l => !b.when || b.when(l.map(a => a.row)) })) : null,
            });
            const q = kit.finder('Konto suchen …', v => { text = v.trim(); where(); });
            const where = () => g.where(a => (!st.look || a.why.some(m => m.key === st.look)) && (!text || window.bastionDom.finds(`${a.row.name} ${a.row.sam ?? ''} ${a.row.note ?? ''}`, text)));
            return {
                kinds: ['ad.objects', 'ad.base'], box: el('div', 'ad-view'), parts: [chips, el('div', 'ad-bar', q, el('span', 'remote-spacer'), days), el('section', 'card ad-list', g.box)], load: () => get('AdAccounts', { days: limit }),
                draw(d) {
                    rows = d.rows;
                    chips.replaceChildren(...Look.map(([k, t]) => [k, t, k ? rows.filter(a => a.why.some(m => m.key === k)).length : rows.length]).filter(([k, , n]) => !k || n || k === st.look).map(([k, t, n]) => { const b = button('', '', () => go({ ad: 'acc', look: k })); b.className = k === (st.look ?? '') ? 'on' : ''; b.append(el('span', null, t), ' ', el('b', null, num(n))); b.setAttribute('aria-pressed', k === (st.look ?? '')); return b; }));
                    g.set(rows, { text: rows.length ? 'Dazu fällt nichts auf.' : 'Alles in Ordnung, hier fällt nichts auf.' }); where();
                },
            };
        },

        // ---- Replikation ----
        rep() {
            const notes = el('div'), Ok = code => code ? badge({ tone: 'bad', text: String(code) }) : badge({ tone: 'ok', text: 'In Ordnung' });
            let data = null;
            const serverMenu = ([c], x, y) => window.bastionMenu(x, y, c.name, [c.device ? item('open', I.pc, 'Gerät öffnen') + item('tab', I.tab, 'In neuem Tab öffnen') + item('ad', I.dom, 'Active Directory dort öffnen') : '', can.roles && c.device?.online && !c.readOnly ? item('roles', I.move, 'Betriebsmasterrollen hierher verschieben …') : '', item('name', I.copy, 'Namen kopieren') + (c.address ? item('ip', I.copy, 'IP-Adresse kopieren') : '')], a => { const to = c.device && `/devices/${c.device.id}`; if (a === 'open') location.assign(to); else if (a === 'tab') open(to, '_blank', 'noopener'); else if (a === 'ad') location.assign(to + '?tab=ad'); else if (a === 'roles') roles(c.full); else copy(a === 'ip' ? c.address : c.full); });
            const dcs = grid('controllers', { small: true, id: c => c.full, title: c => c.name, menu: serverMenu, none: 'Keine Domänencontroller gefunden.', cols: [{ t: 'Server', k: 'name', v: c => c.name, c: c => name('srv', c.name, c.mine ? 'Dieser Server' : null, { say: false }) }, { t: 'Gerät in Bastion', k: 'device', v: c => c.device?.name ?? '', c: c => c.device ? [link(`/devices/${c.device.id}`, c.device.name), ' ', el('span', 'status ' + (c.device.online ? 'online' : ''), c.device.online ? 'Online' : 'Offline')] : badge({ tone: 'warn', text: 'Ohne Agent' }) }, { t: 'Standort', k: 'place', v: c => c.place, c: c => c.place && raw('span', null, c.place) }, { t: 'Betriebssystem', k: 'os', v: c => c.os, c: c => c.os && raw('span', null, c.os) }, { t: 'Rollen', k: 'roles', c: c => c.roles.length === 5 ? 'Alle fünf Betriebsmasterrollen' : c.roles.join(', ') }, { t: 'Globaler Katalog', k: 'gc', v: c => c.catalog ? 1 : 0, c: c => c.catalog ? 'Ja' : 'Nein' }, { t: 'IP-Adresse', k: 'ip', v: c => c.address, c: c => c.address && raw('span', 'mono', c.address), hide: true }, { t: 'Stand', k: 'state', c: c => badge(c.mark) }] });
            const linkMenu = ([l], x, y) => window.bastionMenu(x, y, `${l.from} → ${l.to}`, [(can.sync ? item('sync', I.sync, 'Jetzt abgleichen', off(online ? '' : Offline)) : '') + (l.code ? item('code', I.copy, 'Fehlernummer kopieren') : '') + item('names', I.copy, 'Namen kopieren')], a => a === 'sync' ? sync() : copy(a === 'code' ? String(l.code) : `${l.from} → ${l.to}`));
            const links = grid('links', { small: true, id: l => `${l.from}|${l.to}|${l.partition}`, title: l => l.partition, menu: linkMenu, dots: false, none: 'Es gibt nur einen Domänencontroller, abgleichen muss sich nichts.', cols: [{ t: 'Von', k: 'from', v: l => l.from, c: l => raw('span', null, l.from) }, { t: 'Nach', k: 'to', v: l => l.to, c: l => raw('span', null, l.to) }, { t: 'Bereich', k: 'part', v: l => l.partition, c: l => l.partition }, { t: 'Letzter Erfolg', k: 'ok', v: l => l.lastSuccess ?? '', kind: 'date', c: l => when(l.lastSuccess) }, { t: 'Letzter Versuch', k: 'try', v: l => l.lastAttempt ?? '', kind: 'date', c: l => when(l.lastAttempt) }, { t: 'Ergebnis', k: 'code', v: l => l.failures, kind: 'num', f: l => l.code ? `Fehler ${l.code}` : 'In Ordnung', c: l => [Ok(l.code), l.failures > 0 && ` ${num(l.failures)} Mal fehlgeschlagen`] }] });
            const fsmo = grid('roles', { small: true, id: r => r.key, title: r => r.title, dots: false, menu: can.roles ? (l, x, y) => window.bastionMenu(x, y, l[0].title, [item('move', I.move, 'Verschieben …')], () => roles(null, l[0].key)) : null, cols: [{ t: 'Rolle', k: 'title', v: r => r.title, c: r => r.title }, { t: 'Server', k: 'server', v: r => r.server, c: r => raw('span', null, r.server) }, { t: 'Wofür', k: 'for', c: r => r.purpose }] });
            async function sync() { if (await window.bastionConfirm('Alle Domänencontroller tauschen ihre Änderungen sofort aus, statt auf den nächsten Termin zu warten.', { title: 'Jetzt abgleichen?', ok: 'Abgleichen' })) ops.send('sync', []); }
            /** Die Rolle holt sich immer der neue Server, deshalb geht der Auftrag an dessen Agent. */
            function roles(target, only) {
                const w = ops.dialog('Betriebsmasterrollen verschieben'), able = data.controllers.filter(c => c.device?.online && !c.readOnly);
                w.d.dataset.noDirty = '';
                if (able.length < 1 || able.length === 1 && data.roles.every(r => r.server === able[0].name)) { w.content.append(el('p', null, 'Dafür braucht es einen zweiten Domänencontroller mit Bastion-Agent, der gerade online ist.')); w.ok.remove(); w.cancel.textContent = 'Schließen'; return; }
                const to = select(able.map(c => [c.full, c.name]), target ?? (able.find(c => !c.mine) ?? able[0]).full), boxes = el('div', 'ad-sws');
                const list = () => { const n = able.find(c => c.full === to.value).name; boxes.replaceChildren(...data.roles.map(r => { const s = swatch(r.title, r.server === n ? 'Hat dieser Server schon' : `Jetzt auf ${r.server}. ${r.purpose}`, r.server !== n && (!only || only === r.key)); s.input.disabled = r.server === n; s.input.value = r.key; return s; })); };
                to.addEventListener('change', list); list();
                w.content.append(field('Neuer Server', to), boxes, notice('info', null, 'Das geht nur, solange der bisherige Server läuft. Eine Rolle gewaltsam übernehmen kann Bastion nicht, das würde die Domäne beschädigen, falls der alte Server zurückkommt.'));
                ops.submit(w, 'Verschieben', 'move', () => {
                    const keys = [...boxes.querySelectorAll('input:checked:not(:disabled)')].map(i => i.value), c = able.find(x => x.full === to.value);
                    return keys.length ? ops.send('roles', [], { roles: keys }, { page: `/devices/${c.device.id}` }) : 'Bitte mindestens eine Rolle auswählen.';
                });
            }
            const syncNow = need(act('sync', 'Jetzt abgleichen', '', sync));
            return {
                kinds: ['ad.repl', 'ad.base'], box: el('div', 'ad-view'), load: () => get('AdReplication'),
                parts: [notes, card('Domänencontroller', null, dcs.box, can.sync && syncNow), card('Abgleich je Bereich', null, links.box), card('Betriebsmasterrollen', 'Verschieben geht nur, solange beide Server laufen.', fsmo.box, can.roles && act('move', 'Verschieben …', 'secondary small', () => roles()))],
                draw(d) {
                    data = d; syncNow.hidden = d.controllers.length < 2;
                    notes.replaceChildren(...d.notices.map(n => notice('error', n.since ? `${n.server} gleicht sich seit dem ${when(n.since)} nicht mehr ab.` : `${n.server} gleicht sich nicht ab.`, n.what, ' ', n.help, n.left !== null && n.left <= 0 ? ' Er war zu lange weg und darf nicht mehr abgleichen. Setze ihn neu auf.' : n.left !== null ? ` Dauert es noch ${num(n.left)} Tage, darf er nicht mehr abgleichen und muss neu aufgesetzt werden.` : null)), ...d.error ? [notice('warn', 'Die Replikation lässt sich nicht prüfen.', d.error)] : []);
                    dcs.set(d.controllers); links.set(d.links); fsmo.set(d.roles);
                },
            };
        },

        // ---- Richtlinien ----
        pol() {
            let data = null, one = null, content = {}, last = null;
            const pane = el('div', 'ad-pane'), box = el('div', 'ad-view'), fold = act('ou', 'Richtlinie wählen', 'secondary ad-fold', () => box.classList.toggle('fold'));
            const t = kit.tree({ store: `bastion.ad.pol.${root.dataset.id}`, start: () => true, href: n => href({ ad: 'pol', policy: n.policy }), pick: n => { box.classList.remove('fold'); if (n.policy === undefined) return; go({ ad: 'pol', policy: n.policy }); }, menu: (n, x, y) => { if (n.gpo) gpoMenu([n.gpo], x, y); else if (n.folder) window.bastionMenu(x, y, n.name, [item('open', I.go, 'Im Verzeichnis öffnen')], () => go({ ad: 'dir', folder: n.id.slice(1) })); } });
            const nowOnline = () => online ? '' : Offline;
            const gpoMenu = ([p], x, y) => window.bastionMenu(x, y, p.name, [item('open', I.go, 'Öffnen') + item('tab', I.tab, 'In neuem Tab öffnen'), item('part', I.doc, 'Einstellungen ansehen', off(nowOnline())) + item('for', I.group, 'Für wen sie gilt'), can.policies ? item('again', I.again, 'Auf Geräten neu laden …') : '', item('name', I.copy, 'Namen kopieren') + item('id', I.copy, 'GUID kopieren')], a => { const to = { ad: 'pol', policy: p.id }; if (a === 'open') go(to); else if (a === 'tab') open(href(to), '_blank', 'noopener'); else if (a === 'part') go({ ...to, part: 'set' }); else if (a === 'for') go({ ...to, part: 'for' }); else if (a === 'again') reload(p); else copy(a === 'id' ? `{${p.id.toUpperCase()}}` : p.name); });
            const all = grid('policies', { id: p => p.id, title: p => p.name, menu: gpoMenu, open: p => go({ ad: 'pol', policy: p.id }), href: p => href({ ad: 'pol', policy: p.id }), one: 'Richtlinie', many: 'Richtlinien', none: 'Es gibt keine Gruppenrichtlinien.', cols: [{ t: 'Richtlinie', k: 'name', v: p => p.name, c: p => name('doc', p.name, null, { href: href({ ad: 'pol', policy: p.id }) }) }, { t: 'Verknüpft mit', k: 'places', c: p => p.places.length ? raw('span', null, p.places.join(', ')) : el('span', 'muted', 'Nirgends') }, { t: 'Angekommen auf', k: 'reached', v: p => p.of ? p.ok / p.of : -1, kind: 'num', c: p => p.reached }, { t: 'Was auffällt', k: 'marks', c: p => p.marks.length ? el('span', 'ad-marks', ...p.marks.map(badge)) : null, f: p => p.marks.map(m => m.text) }, { t: 'Geändert', k: 'changed', v: p => p.changed ?? '', kind: 'date', c: p => day(p.changed) }] });
            const rulesGrid = grid('rules', { small: true, id: r => r.id || 'domain', title: r => r.name, dots: false, menu: can.rules ? ([r], x, y) => window.bastionMenu(x, y, r.name || bastionSay('Regel der Domäne'), [item('edit', I.pen, 'Ändern …', off(nowOnline())), r.id ? item('delete', I.bin, 'Löschen …', off(nowOnline()), 'danger') : ''], withInfo(a => a === 'edit' ? rule(r) : dropRule(r))) : null, open: can.rules ? withInfo(r => rule(r)) : null,
                cols: [{ t: 'Regel', k: 'name', v: r => r.name, c: r => r.id ? raw('strong', null, r.name) : el('strong', null, 'Regel der Domäne') }, { t: 'Gilt für', k: 'for', c: r => r.id ? raw('span', null, (r.forNames ?? []).join(', ') || Dash()) : 'Alle' }, { t: 'Mindestlänge', k: 'min', v: r => r.minLength, kind: 'num', c: r => `${r.minLength} Zeichen` }, { t: 'Komplex', k: 'complex', c: r => r.complex ? 'Ja' : 'Nein' }, { t: 'Wechsel', k: 'max', v: r => r.maxDays || 1e9, kind: 'num', c: r => r.maxDays ? r.maxDays === 1 ? 'Jeden Tag' : `Alle ${r.maxDays} Tage` : 'Nie' }, { t: 'Sperre nach', k: 'lock', v: r => r.lockAfter || 1e9, kind: 'num', c: r => r.lockAfter ? r.lockAfter === 1 ? '1 Versuch' : `${r.lockAfter} Versuchen` : 'Nie' }, { t: 'Sperrdauer', k: 'dur', v: r => r.lockAfter ? r.lockMinutes || 1e9 : -1, kind: 'num', c: r => !r.lockAfter ? null : r.lockMinutes ? r.lockMinutes === 1 ? '1 Minute' : `${num(r.lockMinutes)} Minuten` : 'Bis zum Entsperren' }, { t: 'Alte Kennwörter', k: 'hist', v: r => r.history, kind: 'num', c: r => r.history ? `Die letzten ${r.history} sind gesperrt` : null, hide: true }, { t: 'Rang', k: 'order', v: r => r.order ?? 0, kind: 'num', c: r => r.order ? String(r.order) : null, hide: true },
                    { act: true, c: r => can.rules ? [need(iconButton(I.pen, 'Ändern', withInfo(() => rule(r)))), r.id && need(iconButton(I.bin, 'Löschen', () => dropRule(r), 'danger'))] : null }] });
            const Dash = () => kit.Dash;
            async function dropRule(r) { if (await window.bastionConfirm('Für die betroffenen Gruppen gilt danach wieder die nächste passende Regel, sonst die Regel der Domäne.', { title: `Kennwortregel „${r.name}“ löschen?`, ok: 'Löschen', danger: true })) ops.send('ruledelete', [r.id]); }
            function rule(r) {
                const own = !r || r.id, w = ops.dialog(!r ? 'Neue Kennwortregel' : r.id ? `Kennwortregel „${r.name}“ ändern` : 'Regel der Domäne ändern'), base = r ?? { ...data.rules[0], id: 'new', name: '', order: Math.max(0, ...data.rules.map(x => x.order ?? 0)) + 1, for: [], forNames: [] };
                const n = (key, value, min, max) => { const i = input(value, { type: 'number' }); i.name = key; i.min = min; i.max = max; return i; }, f = { name: input(base.name, { max: 64 }), minLength: n('minLength', base.minLength, 0, 127), history: n('history', base.history, 0, 24), minDays: n('minDays', base.minDays, 0, 998), maxDays: n('maxDays', base.maxDays, 0, 999), lockAfter: n('lockAfter', base.lockAfter, 0, 999), lockMinutes: n('lockMinutes', base.lockMinutes, 0, 99999), windowMinutes: n('windowMinutes', base.windowMinutes || 30, 1, 99999), order: n('order', base.order ?? 1, 1, 9999) };
                f.name.name = 'name';
                const complex = swatch('Kennwörter müssen komplex sein', 'Drei von vier Arten: große und kleine Buchstaben, Zahlen, Sonderzeichen', base.complex);
                let forWhom = (base.for ?? []).map((id, i) => ({ id, name: base.forNames?.[i] ?? id }));
                const who = el('div', 'ad-chosen'), drawWho = () => who.replaceChildren(...forWhom.map(g => { const b = button('', 'secondary small', () => { forWhom = forWhom.filter(x => x !== g); drawWho(); }); b.append(raw('span', null, g.name), icon(I.x)); b.setAttribute('aria-label', `${g.name} entfernen`); return b; }), button('Hinzufügen …', 'secondary small', async () => { const l = await ops.choose({ title: 'Für wen gilt die Regel?', kinds: 'global,user', ok: 'Hinzufügen', skip: forWhom.map(g => g.id) }); forWhom.push(...l ?? []); drawWho(); }));
                drawWho();
                w.content.append(...own ? [field('Name', f.name), el('div', 'field', el('span', null, 'Gilt für'), who, el('small', 'muted', 'Windows nimmt nur globale Gruppen und einzelne Benutzer. Ordner gehen nicht.'))] : [notice('warn', 'Diese Regel gilt für alle Benutzer der Domäne.', 'Vorhandene Kennwörter bleiben gültig, bis sie das nächste Mal geändert werden.')],
                    el('div', 'ad-form', field('Mindestlänge', f.minLength, 'Zeichen'), field('Alte Kennwörter merken', f.history, 'So viele lassen sich nicht wieder benutzen'), field('Wechsel nach', f.maxDays, 'Tagen, 0 heißt nie'), field('Frühestens ändern nach', f.minDays, 'Tagen'), field('Sperren nach', f.lockAfter, 'falschen Versuchen, 0 heißt nie'), field('Sperrdauer', f.lockMinutes, 'Minuten, 0 heißt bis zum Entsperren'), field('Versuche zählen über', f.windowMinutes, 'Minuten'), own && field('Rang', f.order, 'Passen mehrere Regeln, gewinnt die kleinste Zahl')), el('div', 'ad-sws', complex));
                if (own) w.content.append(el('p', 'muted fine', 'Eigene Regeln gehen ab der Funktionsebene Windows Server 2008.'));
                ops.submit(w, 'Speichern', 'check', () => {
                    const v = Object.fromEntries(Object.entries(f).filter(([k]) => k !== 'name').map(([k, i]) => [k, Number(i.value)]));
                    if (Object.values(v).some(x => !Number.isInteger(x) || x < 0)) return 'Bitte überall ganze Zahlen eingeben.';
                    if (own && !f.name.value.trim()) return 'Bitte einen Namen eingeben.';
                    return ops.send('rule', [], { rule: { id: base.id, name: own ? f.name.value.trim() : '', ...v, order: own ? v.order : undefined, complex: complex.input.checked, for: own ? forWhom.map(g => g.id) : undefined } });
                });
            }
            async function reload(p) {
                const text = p ? `Betroffen sind alle Geräte, die gerade online sind und für die „${p.name}“ gilt.` : 'Betroffen sind alle Geräte dieser Domäne, die gerade online sind.';
                if (!await window.bastionConfirm(`${text} Sie holen sich ihre Richtlinien sofort neu, statt auf den nächsten Termin zu warten. Benutzer merken davon nichts.`, { title: 'Richtlinien auf Geräten neu laden?', ok: 'Neu laden' })) return;
                let devices = '';
                if (p) { const r = await get('AdPolicy', { policy: p.id }); if (!r.ok) { window.bastionToast(r.message, 'error'); return; } devices = [...new Set(r.data.targets.filter(x => x.device?.online).map(x => x.device.id))].join(','); if (!devices) { window.bastionToast('Keins dieser Geräte ist gerade online.', 'error'); return; } }
                kit.run('AdGpoRefresh', { devices });
            }
            const joinMissing = can.join ? (group, obj) => ops.join([{ ...obj, kind: 'pc' }], group) : null, whyOf = x => kit.why(Page, one.id, x.objectId, joinMissing);
            const targets = grid('targets', { small: true, id: x => `${x.kind}|${x.objectId}`, title: x => x.name, none: 'Für niemanden gilt diese Richtlinie gerade.', dots: false, open: x => x.objectId && whyOf(x), menu: ([x], px, py) => window.bastionMenu(px, py, x.name, [item('why', I.info, x.state === 'ok' ? 'Prüfen …' : 'Warum? …'), x.device ? item('open', I.pc, 'Gerät öffnen') + item('tab', I.tab, 'Gerät in neuem Tab öffnen') : '', (can.policies && x.device ? item('again', I.again, 'Richtlinien neu laden', off(x.device.online ? '' : 'Das Gerät ist offline')) : '') + item('props', I.set, 'Eigenschaften im Verzeichnis')], a => { if (a === 'why') whyOf(x); else if (a === 'open') location.assign(`/devices/${x.device.id}?tab=system`); else if (a === 'tab') open(`/devices/${x.device.id}?tab=system`, '_blank', 'noopener'); else if (a === 'again') kit.run('AdGpoRefresh', { devices: x.device.id }); else openProps(x.objectId); }),
                cols: [{ t: 'Name', k: 'name', v: x => x.name, c: x => name(x.kind, x.name, x.sub) }, { t: 'Gerät', k: 'device', v: x => x.device?.name ?? '', c: x => x.device && [link(`/devices/${x.device.id}`, x.device.name), ' ', el('span', 'status ' + (x.device.online ? 'online' : ''), x.device.online ? 'Online' : 'Offline')] }, { t: 'Stand', k: 'state', c: x => badge(x) }, { t: 'Warum', k: 'why', c: x => x.why && el('span', 'ad-why-cell', x.why) }, { t: 'Zuletzt verarbeitet', k: 'at', v: x => x.at ?? '', kind: 'date', c: x => when(x.at) }, { act: true, c: x => x.objectId ? iconButton(I.info, x.state === 'ok' ? 'Ansehen' : 'Warum?', () => whyOf(x)) : null }] });
            const places = grid('places', { small: true, id: p => p.path, title: p => p.name, dots: false, none: 'Sie ist nirgends verknüpft und wirkt deshalb nicht.', menu: ([p], x, y) => window.bastionMenu(x, y, p.name, [item('dn', I.copy, 'Weg kopieren')], () => copy(p.path)), cols: [{ t: 'Verknüpft mit', k: 'name', v: p => p.name, c: p => name(p.site ? 'srv' : p.path.toUpperCase().startsWith('DC=') ? 'domain' : 'ou', p.name) }, { t: 'Verknüpfung', k: 'on', c: p => p.enabled ? badge({ tone: 'ok', text: 'An' }) : badge({ tone: 'outline', text: 'Aus' }) }, { t: 'Erzwungen', k: 'force', c: p => p.enforced ? 'Ja' : 'Nein' }, { t: 'Reihenfolge', k: 'order', v: p => p.order, kind: 'num', c: p => `${p.order} von ${p.of}` }, { t: 'Vererbung', k: 'inherit', c: p => p.site ? 'Gilt für den ganzen Standort' : p.blocks ? 'Übernimmt nichts von oben' : 'Übernimmt alles von oben' }] });
            const settings = el('div', 'ad-gs');
            async function showContent(id) {
                if (content[id]) { drawContent(content[id]); return; }
                if (!online) { settings.replaceChildren(el('p', 'muted', 'Was in einer Richtlinie steht, holt Bastion live. Dafür muss der Domänencontroller online sein.')); return; }
                settings.replaceChildren(el('p', 'muted', 'Lade …'));
                const r = await get('AdPolicyContent', { policy: id });
                if (one?.id !== id) return;
                if (r.ok && r.data && !r.data.error) content[id] = r.data;
                if (!r.ok || !r.data || r.data.error) { settings.replaceChildren(notice('error', null, r.data?.error ?? r.message)); return; }
                drawContent(r.data);
            }
            function drawContent(c) {
                const part = (title, list) => list.length ? list.flatMap(s => [el('h4', null, title, ' › ', raw('span', null, s.title)), grid('settings', { small: true, id: x => x.name, title: x => x.name, dots: false, menu: ([x], px, py) => window.bastionMenu(px, py, x.name, [item('v', I.copy, 'Wert kopieren') + item('n', I.copy, 'Namen kopieren')], a => copy(a === 'v' ? x.value : x.name)), cols: [{ t: 'Einstellung', k: 'n', v: x => x.name, c: x => raw('span', null, x.name) }, { t: 'Wert', k: 'v', v: x => x.value, c: x => [raw('span', 'ad-val', x.value), x.note && raw('small', 'muted', x.note)] }] })].map(g => { if (g.set) { g.set(s.settings); return g.box; } return g; })) : [el('h4', null, title), el('p', 'muted', 'Keine Einstellungen.')];
                settings.replaceChildren(...part('Computer', c.computer), ...part('Benutzer', c.user));
            }
            const overview = card('Alle Gruppenrichtlinien', 'Den Inhalt änderst du wie bisher in der Gruppenrichtlinienverwaltung, zum Beispiel über die Fernwartung.', all.box, can.policies && act('again', 'Auf Geräten neu laden …', 'secondary small', () => reload()));
            const rulesCard = card('Kennwortregeln', 'Die erste gilt für alle, weitere nur für die genannten Gruppen.', rulesGrid.box, can.rules && need(act('plus', 'Neue Regel …', '', withInfo(() => rule()))));
            const Parts = [['', 'Geräte'], ['for', 'Gilt für'], ['set', 'Einstellungen']], head = el('div', 'ad-gh'), tabs = el('nav', 'tabs ad-gt'), body = el('div'), single = el('section', 'card ad-list', head, tabs, body);
            function drawOne() {
                const p = one, part = st.part ?? '', users = !p.computerVersion && p.userVersion;
                head.replaceChildren(el('span', 'ad-i', icon(I.doc)), el('div', null, el('h3', null, raw('span', null, p.name), ...(p.row?.marks ?? []).map(badge)), el('p', 'muted', p.changed ? p.same ? `Geändert am ${when(p.changed)} · Version ${p.version & 65535 || p.version >> 16}, im Verzeichnis und auf dem Server gleich` : `Geändert am ${when(p.changed)} · Die Dateien auf dem Server haben einen anderen Stand als das Verzeichnis` : null), p.notes && raw('p', 'muted', p.notes)), el('span', 'remote-spacer'), can.policies && act('again', 'Auf Geräten neu laden …', 'secondary small', () => reload(p)));
                tabs.replaceChildren(...Parts.map(([k, t1]) => { const a = el('a', k === part ? 'active' : null, k === '' && users ? 'Benutzer' : t1); a.href = href({ ad: 'pol', policy: p.id, part: k }); return a; }));
                if (part === 'set') { if (body.firstChild !== settings || last !== p.id) { body.replaceChildren(settings); showContent(p.id); } } else if (part === 'for') {
                    places.set(p.places);
                    body.replaceChildren(places.box, el('div', 'ad-kvp', facts([[p.only ? 'Nur für diese' : 'Gilt für', p.only ? raw('span', null, p.only.join(', ') || kit.Dash) : 'Alle'], p.denied.length && ['Ausdrücklich nicht für', raw('span', null, p.denied.join(', '))], ['WMI-Filter', p.filter ? raw('span', null, p.filter) : 'Keiner'], p.wql && ['Abfrage des Filters', raw('span', 'mono', p.wql)], ['Computerteil', !p.computerOn ? 'Ausgeschaltet' : p.computerVersion ? 'An' : 'Leer'], ['Benutzerteil', !p.userOn ? 'Ausgeschaltet' : p.userVersion ? 'An' : 'Leer'], p.behind.length && ['Alter Stand auf', raw('span', null, p.behind.join(', '))], ['Angelegt', when(p.created)]])));
                } else { targets.set(p.targets); body.replaceChildren(targets.box); }
                last = p.id;
            }
            return {
                kinds: ['ad.gpos', 'ad.objects', 'ad.base'], box, parts: [el('div', 'ad-bar ad-polbar', fold), el('div', 'ad-two', el('aside', 'card ad-tree', t.box), pane)],
                async load() {
                    const id = /^[0-9a-f-]{36}$/.test(st.policy ?? '') ? st.policy : '', [a, b] = await Promise.all([get('AdPolicies'), id ? get('AdPolicy', { policy: id }) : null]);
                    // Die Richtlinie wurde inzwischen gelöscht.
                    return !a.ok ? a : { ...a, data: { all: a.data, one: b?.ok ? b.data : null, gone: b && !b.ok } };
                },
                draw(d) {
                    data = d.all; one = d.one; info ??= null;
                    if (d.gone) { window.bastionToast('Diese Gruppenrichtlinie gibt es nicht mehr.', 'error'); go({ ad: 'pol' }, { replace: true }); return; }
                    const by = new Map(data.rows.map(r => [r.id, r])), leaf = (id, folder) => ({ id: `${folder}/${id}`, policy: id, gpo: by.get(id) ?? { id, name: data.names[id] ?? id }, name: data.names[id] ?? id, sign: 'doc', kids: [] });
                    const roots = kit.nest(data.folders, f => ({ id: '@' + f.id, count: 0, fold: true, kids: (f.policies ?? []).map(id => leaf(id, f.id)) }));
                    const linked = new Set(data.folders.flatMap(f => f.policies ?? [])), loose = data.rows.filter(r => !linked.has(r.id));
                    const nodes = [{ id: 'rules', policy: 'rules', name: 'Kennwortregeln', say: true, sign: 'key' }, { id: 'all', policy: '', name: 'Alle Gruppenrichtlinien', say: true, sign: 'doc' }, '-', ...roots, ...loose.length ? ['-', { id: '#loose', name: 'Nirgends verknüpft', say: true, sign: 'dir', fold: true, kids: loose.map(r => leaf(r.id, '#loose')) }] : []];
                    const first = one && [...data.folders.filter(f => f.policies?.includes(one.id)).map(f => f.id), '#loose'][0];
                    t.show(nodes, one ? t.selected?.endsWith('/' + one.id) ? t.selected : `${first}/${one.id}` : st.policy === 'rules' ? 'rules' : 'all');
                    if (one) { drawOne(); if (pane.firstChild !== single) pane.replaceChildren(single); }
                    else if (st.policy === 'rules') { rulesGrid.set(data.rules); if (pane.firstChild !== rulesCard) pane.replaceChildren(rulesCard); }
                    else { all.set(data.rows); if (pane.firstChild !== overview) pane.replaceChildren(overview); }
                },
            };
        },

        // ---- Papierkorb ----
        bin() {
            let data = null;
            const g = grid('bin', {
                id: r => can.restore ? r.id : null, title: r => r.name, one: 'Objekt', many: 'Objekte', none: 'Der Papierkorb ist leer.', dots: false,
                cols: [{ t: 'Name', k: 'name', v: r => r.name, c: r => name(r.kind, r.name, r.user) }, { t: 'Typ', k: 'type', v: r => r.type, c: r => r.type }, { t: 'Gelöscht', k: 'at', v: r => r.at ?? '', kind: 'date', c: r => when(r.at) }, { t: 'Noch', k: 'left', v: r => r.left ?? 1e9, kind: 'num', c: r => r.left === null ? null : r.left === 1 ? '1 Tag' : `${num(r.left)} Tage` }, { t: 'Vorher in', k: 'path', v: r => r.path, c: r => r.path ? [raw('span', null, r.folder ?? r.path), r.gone && [' ', badge({ tone: 'warn', text: 'Ordner gelöscht' })]].flat() : null }, { act: true, c: r => can.restore ? need(act('back', 'Wiederherstellen …', 'secondary small', withInfo(() => restore([r])))) : null }],
                bulk: can.restore ? [{ label: 'Wiederherstellen …', run: withInfo(l => online ? restore(l) : window.bastionToast(Offline, 'error')) }] : null,
                menu: (l, x, y) => window.bastionMenu(x, y, l.length === 1 ? l[0].name : `${ops.amount(l)} ausgewählt`, [can.restore ? item('back', I.back, 'Wiederherstellen …', off(online ? '' : Offline)) : '', item('copy', I.copy, 'Namen kopieren')], withInfo(a => a === 'back' ? restore(l) : copy(l.map(r => r.name).join('\n')))),
            });
            function restore(rows) {
                const gone = rows.filter(r => r.gone), w = ops.dialog(rows.length === 1 ? `„${rows[0].name}“ wiederherstellen` : `${ops.amount(rows)} wiederherstellen`), f = ops.folders(null, () => { w.ok.disabled = false; });
                w.d.dataset.noDirty = '';
                const other = swatch('In einen anderen Ordner', gone.length ? 'Den Ordner von damals gibt es nicht mehr' : null, gone.length > 0, on => { f.box.hidden = !on; w.ok.disabled = on && !f.value; });
                if (gone.length) other.input.disabled = true;
                f.box.hidden = !gone.length;
                w.content.append(el('p', null, rows.length === 1 ? 'Es kommt mit allen Angaben und Gruppen zurück, die es vorher hatte.' : 'Alles kommt mit den Angaben und Gruppen zurück, die es vorher hatte.'), el('div', 'ad-sws', other), f.box);
                ops.submit(w, 'Wiederherstellen', 'back', () => other.input.checked && !f.value ? 'Bitte einen Ordner wählen.' : ops.send('restore', rows.map(r => r.id), { target: other.input.checked ? f.value : undefined }));
                w.ok.disabled = gone.length > 0;
            }
            function turnOn() {
                const w = ops.dialog('Papierkorb einschalten?'), sure = swatch('Verstanden: Ausschalten geht danach nie wieder', null, false, on => { w.ok.disabled = !on; });
                w.d.dataset.noDirty = '';
                w.content.append(el('p', null, 'Danach hebt Windows gelöschte Konten, Gruppen und Computer auf, samt ihren Mitgliedschaften. Zurückholen kannst du sie hier mit einem Klick.'), notice('warn', 'Das gilt für die ganze Gesamtstruktur und lässt sich nicht zurücknehmen.', 'Was vorher gelöscht wurde, kommt dadurch nicht zurück und lässt sich danach auch mit Spezialwerkzeugen nicht mehr retten.'), el('div', 'ad-sws', sure));
                ops.submit(w, 'Einschalten', 'check', () => ops.send('bin', []));
                w.ok.disabled = true;
            }
            const q = kit.finder('Gelöschtes Objekt suchen …', v => g.where(v.trim() ? r => window.bastionDom.finds(`${r.name} ${r.user ?? ''}`, v) : null)), keep = el('span', 'muted fine'), list = el('div', 'ad-view', el('div', 'ad-bar', q, el('span', 'remote-spacer'), keep), el('section', 'card ad-list', g.box)), hold = el('div');
            return {
                kinds: ['ad.deleted', 'ad.base'], box: el('div', 'ad-view'), parts: [hold], load: () => get('AdBin'),
                draw(d) {
                    data = d;
                    if (d.on === false) { hold.replaceChildren(blank('bin', 'Der Papierkorb ist aus', 'Gelöschte Konten sind damit endgültig weg. Eingeschaltet hebt Windows sie 180 Tage auf, samt Gruppen. Ausschalten lässt er sich danach nie wieder, und was vorher gelöscht wurde, kommt nicht zurück.', can.bin && need(act('check', 'Einschalten …', '', turnOn)))); return; }
                    if (hold.firstChild !== list) hold.replaceChildren(list);
                    keep.textContent = d.days ? `Windows hebt Gelöschtes hier ${d.days} Tage auf.` + (d.total > d.rows.length ? ` Zu sehen sind die neuesten ${num(d.rows.length)} von ${num(d.total)}.` : '') : '';
                    g.set(d.rows);
                },
            };
        },
    };

    st = read();
    const wanted = new URLSearchParams(location.search).get('item');
    // Eine schnelle Antwort will schon etwas melden, toast.js lädt erst am Ende der Seite.
    if (window.bastionToast) paint(); else addEventListener('DOMContentLoaded', () => paint());
    if (wanted && /^[0-9a-f-]{32,36}$/i.test(wanted)) openProps(wanted);
    // Die Zahlen an den Unterreitern kommen mit der Übersicht. Startet jemand woanders, holt Bastion sie still nach.
    if (tab() !== 'ov') get('AdOverview').then(r => { if (r.ok) badges(r.data.tabs); });
})();
