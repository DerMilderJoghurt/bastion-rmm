// Seite „Topologie“ (ab 0.70.4): vom Internet bis zum Gerät. Daten von /api/topology (Topology/TopologyBuilder.cs).
// Aufbau: Kästen sind HTML in einer verschiebbaren Fläche, die Linien dazwischen ein SVG. Jeder Kasten hat einen festen Schlüssel, darunter merkt sich Bastion, wohin er gezogen wurde.
(async () => {
    'use strict';
    const root = document.querySelector('[data-topology]');
    if (!root) return;
    const $ = s => root.querySelector(s), stage = $('[data-topo]'), token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null)); return e; };
    const svg = (path, cls) => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); if (cls) s.setAttribute('class', cls); const p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); p.setAttribute('d', path); s.append(p); return s; };
    const Icon = {
        globe: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18', cloud: 'M7 18a4.5 4.5 0 0 1-.5-9A6 6 0 0 1 18 10.5a3.8 3.8 0 0 1-.5 7.5z',
        net: 'M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4', router: 'M3 13h18v7H3zM7 16.5h.01M11 16.5h.01M17 13V8M14.2 7.2a4 4 0 0 1 5.6 0M12 4.5a7 7 0 0 1 10 0',
        unknown: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM9.5 9.5a2.5 2.5 0 1 1 3.5 2.3c-.7.3-1 .8-1 1.7M12 16.5h.01', up: 'M6 15l6-6 6 6', down: 'M6 9l6 6 6-6',
        remote: 'M3 4h18v12H3zM8 20h8M12 16v4', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6',
    };
    const Copy = 'M9 9h11v11H9zM5 15H4V4h11v1';
    // Maße in Bildpunkten bei Größe 100 %.
    const Card = { w: 190, h: 60, x: 14, y: 15 }, Pill = { w: 296, h: 48 }, Router = { w: 248, h: 60 }, Line = { w: 220, h: 60 }, Top = { w: 196, h: 60 }, Small = { w: 176, h: 168 };
    const Pad = 20, Head = 46, Shown = 9;
    const Store = 'bastion.topology';
    const saved = (() => { try { return JSON.parse(localStorage.getItem(Store)) || {}; } catch { return {}; } })();
    const state = { customer: root.dataset.customer || (saved.customer ?? ''), q: '', offline: saved.offline !== false, net: saved.net !== false, virtual: !!saved.virtual, scans: !!saved.scans, open: new Map(), more: new Set(), sel: null };
    const select = $('[data-topo-customer]');
    if (state.customer && ![...select.options].some(o => o.value === state.customer)) state.customer = '';
    if (!state.customer && select.options.length === 2) state.customer = select.options[1].value;
    select.value = state.customer; select.bastionCombo?.sync?.();
    for (const k of ['offline', 'net', 'virtual', 'scans']) { const box = $(`[data-topo-${k}]`); box.checked = state[k]; box.addEventListener('change', () => { state[k] = box.checked; keep(); k === 'scans' ? load(true) : render(); }); }
    const keep = () => { try { localStorage.setItem(Store, JSON.stringify({ customer: state.customer, offline: state.offline, net: state.net, virtual: state.virtual, scans: state.scans })); } catch { } };

    const fitHeight = () => { stage.style.height = document.fullscreenElement === root ? '' : `${Math.max(420, innerHeight - (stage.getBoundingClientRect().top + scrollY) - 24)}px`; };
    fitHeight(); addEventListener('resize', fitHeight);

    let data = null, moves = {}, nodes = new Map(), size = { w: 0, h: 0 }, view = { x: 0, y: 0, k: 1 }, placed = false;
    const world = el('div', 'topo-world'), frames = el('div'), boxes = el('div'), links = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    links.setAttribute('class', 'topo-links'); links.setAttribute('aria-hidden', 'true');
    world.append(frames, links, boxes); stage.prepend(world);
    const dev = id => data.devices[id];

    // ---- Was zu sehen ist ----
    const words = () => state.q.toLowerCase().split(/\s+/).filter(Boolean);
    const shows = id => { const d = dev(id); return d && (state.offline || d.online) && (state.net || !d.net); };
    function hit(d, ip, site, customer) { const t = [d.name, d.os, d.mac, d.mac?.replaceAll(':', ''), ip, site, customer].join(' ').toLowerCase(); return words().every(w => t.includes(w)); }
    /** Alle Geräte eines Standorts, jedes einmal. */
    function members(site) {
        const ids = new Set(site.loose);
        site.routers.forEach(r => r.device && ids.add(r.device)); site.nets.forEach(n => n.devices.forEach(d => ids.add(d.device)));
        return [...ids].filter(shows);
    }
    const isOpen = (site, customer) => state.open.get(site.key) ?? (state.q ? members(site).some(id => hit(dev(id), addressOf(site, id), site.name, customer.name)) : !!state.customer);
    const addressOf = (site, id) => site.nets.flatMap(n => n.devices).find(d => d.device === id)?.ip ?? site.routers.find(r => r.device === id)?.ip ?? '';

    // ---- Bausteine ----
    const text = (title, sub) => el('span', 'topo-text', el('strong', '', title), el('small', '', sub));
    const dot = d => { const i = el('i', 'topo-dot' + (d.online ? ' on' : '')); i.dataset.tip = d.state; return i; };
    function button(cls, ...kids) { const b = el('button', 'topo-box ' + cls, ...kids); b.type = 'button'; return b; }
    function card(d, ip, cls = '') {
        const b = button('topo-card ' + cls + (d.online ? '' : ' off'), svg(d.look.icon), text(d.name, ip || 'Keine Adresse'), dot(d));
        b.title = ''; b.dataset.device = d.id;
        return b;
    }
    const found = f => button('topo-card find', svg(f.look ?? (f.kind ? Icon.net : Icon.unknown)), text(f.name || (f.kind ? f.kind + '?' : 'Unbekannt'), f.ip));

    // ---- Anordnen ----
    /** Ein Kasten: x und y zählen ab der linken oberen Ecke des Elternteils. */
    const box = (key, x, y, w, h, make, kids = []) => ({ key, x, y, w, h, make, kids });
    function netBox(site, net, q) {
        const all = [...net.devices.filter(d => shows(d.device)).map(d => ({ ...d, d: dev(d.device) })), ...(state.scans ? net.finds.map(f => ({ key: `${net.key}!${f.ip}`, find: f, ip: f.ip })) : [])];
        const mine = all.filter(x => x.d), off = mine.filter(x => !x.d.online).length;
        const order = n => n.split('.').reduce((a, b) => a * 256 + +b, 0);
        const rank = x => x.find ? 3 : q && hit(x.d, x.ip, site.name, '') ? 0 : x.d.look.icon.startsWith('M4 4h16v7') ? 1 : 2;
        all.sort((a, b) => rank(a) - rank(b) || order(a.ip) - order(b.ip));
        const open = state.open.get(net.key) ?? true, more = state.more.has(net.key), hidden = more || all.length <= Shown + 1 ? 0 : all.length - Shown;
        const list = !open ? [] : hidden ? all.slice(0, Shown) : all;
        const cols = !list.length ? 0 : list.length <= 3 && site.nets.length > 1 ? 1 : list.length <= 4 ? Math.min(2, list.length) : more && all.length > 24 ? Math.ceil(Math.sqrt(all.length * 1.1)) : 3;
        const cw = cols * (Card.w + Card.x) - (cols ? Card.x : 0), w = Math.max(Pill.w, cw), kids = [], left = (w - cw) / 2, top = Pill.h + 48;
        list.forEach((x, i) => kids.push({ ...box(x.key, left + i % cols * (Card.w + Card.x), top + Math.floor(i / cols) * (Card.h + Card.y), Card.w, Card.h, () => x.find ? found(x.find) : card(x.d, x.ip)), above: i >= cols ? list[i - cols].key : null, dashed: !x.solid, info: x, net }));
        const rows = Math.ceil(list.length / (cols || 1)), h = list.length ? top + rows * (Card.h + Card.y) - Card.y : Pill.h;
        if (open && (hidden || more && all.length > Shown + 1)) kids.push(box(net.key + '…', left, h + Card.y, cw, 40, () => { const b = button('topo-more', more ? 'Weniger anzeigen' : `${hidden} weitere Geräte anzeigen`); b.addEventListener('click', () => { more ? state.more.delete(net.key) : state.more.add(net.key); render(); }); return b; }));
        return {
            key: net.key, w, h: h + (kids.at(-1)?.h === 40 ? Card.y + 40 : 0), x: 0, y: 0, kids, net,
            pill: box(net.key, (w - Pill.w) / 2, 0, Pill.w, Pill.h, () => {
                const n = el('span', 'topo-net-count', `${mine.length}`, off ? ' · ' : null, off ? el('b', '', `${off} offline`) : null);
                const b = button('topo-net' + (net.guessed ? ' guess' : '') + (net.virtual ? ' virtual' : ''), svg(Icon.net), el('strong', '', net.name), net.note ? el('small', '', net.note) : null, n, svg(open ? Icon.up : Icon.down, 'topo-chev'));
                b.setAttribute('aria-expanded', open);
                b.dataset.tip = [net.virtual && 'Virtuelles Netz', net.guessed && 'Netzmaske nicht gemeldet, Bastion nimmt /24 an', open ? 'Zuklappen' : 'Aufklappen'].filter(Boolean).join('\n');
                const toggle = () => { state.open.set(net.key, !open); render(); };
                b.addEventListener('click', toggle); siteMenu(b, { name: net.name }, open ? 'Zuklappen' : 'Aufklappen', toggle);
                return b;
            }),
        };
    }
    /** Rechtsklick auf einen Standort oder ein Netz (ab 0.106.0). */
    const siteMenu = (b, site, label, toggle) => window.bastionRowMenu(b, () => [{ label, icon: label === 'Zuklappen' ? Icon.up : 'M6 9l6 6 6-6', run: toggle }, ...!site.id ? [] : [
        { label: 'Standort öffnen', icon: Icon.open, run: () => { location.href = `/sites/${site.id}`; } }, { label: 'In neuem Tab öffnen', icon: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', run: () => window.open(`/sites/${site.id}`, '_blank', 'noopener') },
        window.bastionMay('devices.view.reports') && { label: 'Ausfallbericht', icon: 'M3 12h4l3-8 4 16 3-8h4', run: () => { location.href = `/sites/${site.id}/outages`; } }]].filter(Boolean), site.name);
    const customerMenu = (a, c) => window.bastionRowMenu(a, () => [{ label: 'Kunde öffnen', icon: Icon.open, run: () => a.click() }, { label: 'In neuem Tab öffnen', icon: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', run: () => window.open(a.href, '_blank', 'noopener') },
        window.bastionFavorite && { html: window.bastionFavorite.item('customer', c.id), act: 'favorite', run: () => window.bastionFavorite.toggle('customer', c.id) }].filter(Boolean), c.name);
    /** Eine Adresse aus einem Netzwerkscan, die es in Bastion noch nicht gibt. */
    const findMenu = (e, n) => { const { find, router } = n.info, ip = find?.ip ?? router?.ip, mac = find?.mac ?? router?.mac; return window.bastionRowMenu(e, () => [{ label: 'Einzelheiten', icon: Icon.unknown, run: () => details(n) },
        ip && { label: 'IP-Adresse kopieren', icon: Copy, run: () => window.bastionDom.copy(ip) }, mac && { label: 'MAC-Adresse kopieren', icon: Copy, run: () => window.bastionDom.copy(mac) }].filter(Boolean), find?.name || ip); };
    function siteBox(site, customer) {
        const all = members(site), on = all.filter(id => dev(id).online).length, open = isOpen(site, customer);
        const toggle = () => { state.open.set(site.key, !open); render(); };
        if (!open) return {
            key: site.key, w: Small.w, h: Small.h, x: 0, y: 0, kids: [], links: [], site, open,
            frame: () => {
                const bar = el('span', 'topo-bar', el('i')); bar.firstChild.style.width = `${all.length ? 100 * on / all.length : 0}%`;
                const b = button('topo-site small' + (site.away ? ' away' : ''), el('span', 'topo-site-name', svg(Icon.router), el('strong', '', site.name)), el('span', 'topo-site-n', el('b', '', all.length), all.length === 1 ? ' Gerät' : ' Geräte'), bar, el('small', on < all.length ? 'bad' : '', on < all.length ? `${all.length - on} offline` : 'alle online'));
                b.dataset.tip = 'Aufklappen'; b.addEventListener('click', toggle); return siteMenu(b, site, 'Aufklappen', toggle);
            },
        };
        const q = !!state.q, nets = site.nets.filter(n => (state.virtual || !n.virtual) && (n.devices.some(d => shows(d.device)) || state.scans && n.finds.length || n.router && !n.virtual)).map(n => netBox(site, n, q));
        const loose = site.loose.filter(shows);
        if (loose.length) nets.push(netBox(site, { key: site.key + '/?', name: 'Netz unbekannt', guessed: false, virtual: false, router: null, note: null, devices: loose.map(id => ({ key: `${site.key}/?#${id}`, device: id, ip: '', solid: false })), finds: [] }, q));
        const kids = [], lines = [], top = Head, netTop = site.routers.length ? top + Router.h + 56 : top;
        let x = Pad;
        for (const n of nets) { n.x = x; n.y = netTop; x += n.w + 36; }
        const inner = Math.max(x - 36, Pad + Router.w) + Pad;
        // Der Router steht mittig über seinen Netzen.
        site.routers.forEach((r, i) => {
            const own = nets.filter(n => n.net.router === r.key), d = r.device && dev(r.device);
            const mid = own.length ? (own[0].x + own[0].w / 2 + own.at(-1).x + own.at(-1).w / 2) / 2 : Pad + Router.w / 2 + i * (Router.w + 20);
            kids.push({ ...box(r.key, mid - Router.w / 2, top, Router.w, Router.h, () => d ? card(d, r.ip, 'router') : button('topo-card router none', svg(Icon.router), text('Router', `${r.ip}, kein Eintrag`))), info: d ? { d, ip: r.ip } : { router: r }, router: true });
            own.forEach(n => lines.push([r.key, n.key, !d]));
        });
        for (const n of nets) {
            kids.push(n);
            for (const c of n.kids) if (c.info) lines.push([c.above && !moves[c.key] && !moves[c.above] ? c.above : n.key, c.key, c.dashed]);
            const last = n.kids.at(-1); if (last && !last.info && n.kids.length > 1) lines.push([n.key, last.key, false, true]);
        }
        const h = Math.max(...kids.map(k => k.y + k.h)) + Pad + (site.away ? 44 : 0);
        return {
            key: site.key, w: inner, h, x: 0, y: 0, kids, links: lines, site, open, note: site.away ? 44 : 0, first: site.routers.map(r => r.key).concat(nets.filter(n => !n.net.router && !n.net.virtual).map(n => n.key)),
            frame: () => {
                const b = el('button', 'topo-title', el('strong', '', site.name), el('span', 'muted', `${all.length} ${all.length === 1 ? 'Gerät' : 'Geräte'}`), svg(Icon.up, 'topo-chev')); b.type = 'button';
                b.dataset.tip = 'Zuklappen'; b.addEventListener('click', toggle); siteMenu(b, site, 'Zuklappen', toggle);
                return el('div', 'topo-frame topo-site' + (site.away ? ' away' : ''), b, site.away ? el('p', 'topo-note', 'Meldet sich über einen anderen Anschluss') : null);
            },
        };
    }
    function customerBox(c) {
        const sites = c.sites.filter(s => members(s).length).map(s => siteBox(s, c)), kids = [], lines = [];
        if (!sites.length) return null;
        // Standorte am selben Anschluss stehen nebeneinander unter ihm.
        const groups = new Map();
        for (const s of sites) { const k = s.site.line ?? ''; groups.has(k) ? groups.get(k).push(s) : groups.set(k, [s]); }
        let x = Pad;
        for (const [ip, list] of groups) {
            const w = Math.max(list.reduce((n, s) => n + s.w + 24, -24), Line.w), key = `${c.key}@${ip || '?'}`;
            let at = x + (w - list.reduce((n, s) => n + s.w + 24, -24)) / 2;
            for (const s of list) { s.x = at; s.y = Head + Line.h + 34; at += s.w + 24; kids.push(s); (s.open ? s.first : [s.key]).forEach(k => lines.push([key, k, true])); lines.push(...s.links); }
            kids.push({ ...box(key, x + (w - Line.w) / 2, Head, Line.w, Line.h, () => { const b = el('div', 'topo-box topo-line' + (ip ? '' : ' none'), svg(Icon.cloud), text(ip || 'Anschluss unbekannt', ip ? data.lines[ip] || list[0].site.name : 'Keine öffentliche IP gemeldet')); if (ip && data.lines[ip]) b.dataset.tip = 'Ort ungefähr, aus der IP-Adresse'; return b; }), line: ip });
            if (ip) lines.push(['i', key, false]);
            x += w + 24;
        }
        const total = sites.reduce((n, s) => n + members(s.site).length, 0);
        return { key: 'c' + c.key, w: x - 24 + Pad, h: Math.max(...kids.map(k => k.y + k.h)) + Pad, x: 0, y: 0, kids, links: lines, customer: c, frame: () => el('div', 'topo-frame topo-customer', c.id ? customerMenu(Object.assign(el('a', 'topo-name', c.name), { href: `/customers/${c.id}` }), c) : el('span', 'topo-name', c.name), el('span', 'muted', `${total} ${total === 1 ? 'Gerät' : 'Geräte'}`)) };
    }
    /** Alle Kästen mit fertigen Plätzen. Ein Rahmen wächst mit, wenn darin etwas nach außen gezogen wurde. */
    function place(n, ox, oy, out) {
        const m = moves[n.key] ?? [0, 0], x = ox + n.x + m[0], y = oy + n.y + m[1];
        n.at = { x, y, w: n.w, h: n.h };
        if (n.pill) { out.push(n); n.kids.forEach(k => place(k, x, y, out)); n.at = { x: x + n.pill.x, y, w: Pill.w, h: Pill.h }; return n.kids.reduce((b, k) => join(b, k.at), { ...n.at, x, w: n.w }); }
        if (!n.frame) { out.push(n); return n.at; }
        out.push(n);
        for (const k of n.kids) { const b = place(k, x, y, out); const pad = { x: b.x - Pad, y: b.y - Head, w: b.w + 2 * Pad, h: b.h + Head + Pad + (n.note ?? 0) }; if (Object.keys(moves).length) n.at = join(n.at, pad); }
        return n.at;
    }
    const join = (a, b) => { const x = Math.min(a.x, b.x), y = Math.min(a.y, b.y); return { x, y, w: Math.max(a.x + a.w, b.x + b.w) - x, h: Math.max(a.y + a.h, b.y + b.h) - y }; };

    // ---- Zeichnen ----
    let all = [], allLinks = [];
    function render() {
        if (!data) return;
        const list = data.customers.map(customerBox).filter(Boolean);
        // Viele Kunden kommen in mehrere Reihen, damit das Ganze ungefähr die Form der Fläche hat.
        const ratio = Math.max(1, stage.clientWidth / stage.clientHeight), widest = Math.max(1500, ...list.map(c => c.w), Math.sqrt(list.reduce((n, c) => n + (c.w + 24) * (c.h + 40), 0) * ratio));
        let x = 0, y = Top.h + 50, high = 0, width = 0, row = 0; const rows = [[]];
        for (const c of list) { if (x && x + c.w > widest) { rows.push([]); row++; x = 0; y += high + 44; high = 0; } c.x = x; c.y = y; c.row = row; rows[row].push(c); x += c.w + 24; high = Math.max(high, c.h); width = Math.max(width, x - 24); }
        for (const r of rows) { const w = r.reduce((n, c) => n + c.w + 24, -24); r.forEach(c => { c.x += (width - w) / 2; }); }
        const lines = new Set(list.flatMap(c => c.kids.filter(k => k.line).map(k => k.line)));
        const internet = box('i', width / 2 - Top.w / 2, 0, Top.w, Top.h, () => el('div', 'topo-box topo-internet', svg(Icon.globe), text('Internet', `${lines.size} ${lines.size === 1 ? 'Anschluss' : 'Anschlüsse'}`)));
        all = []; allLinks = [];
        if (list.length) place(internet, 0, 0, all);
        for (const c of list) { place(c, 0, 0, all); for (const l of c.links) allLinks.push([...l.slice(0, 3), l[3], l[0] === 'i' && c.row > 0]); }
        nodes = new Map(all.map(n => [n.key, n]));
        size = all.reduce((b, n) => b ? join(b, n.at) : n.at, null) ?? { x: 0, y: 0, w: 0, h: 0 };
        const q = !!state.q, inFrames = [], inBoxes = [];
        for (const n of all) {
            const e = n.pill ? n.pill.make() : (n.make ?? n.frame)();
            e.dataset.key = n.key; n.el = e;
            if (n.info) {
                if (n.info.d) { e.addEventListener('click', () => details(n)); e.addEventListener('contextmenu', ev => menu(ev, n.info.d)); e.classList.toggle('dim', q && !hit(n.info.d, n.info.ip, siteName(n), customerName(n))); }
                else { e.addEventListener('click', () => details(n)); findMenu(e, n); e.classList.toggle('dim', q); }
                e.classList.toggle('sel', state.sel === n.key);
            }
            (e.classList.contains('topo-frame') ? inFrames : inBoxes).push(e);
        }
        frames.replaceChildren(...inFrames); boxes.replaceChildren(...inBoxes);
        position(); stats();
        $('[data-topo-empty]').hidden = list.length > 0;
        if (!placed && list.length) { placed = true; fit(); }
    }
    const owner = (n, test) => all.filter(test).find(p => contains(p, n));
    const contains = (p, n) => p.kids?.some(k => k === n || contains(k, n));
    const siteName = n => owner(n, p => p.site)?.site.name ?? '', customerName = n => owner(n, p => p.customer)?.customer.name ?? '';
    function position() {
        for (const n of all) { const s = n.el.style; s.transform = `translate(${n.at.x}px, ${n.at.y}px)`; s.width = n.at.w + 'px'; s.height = n.at.h + 'px'; }
        links.replaceChildren(...allLinks.map(([a, b, dashed, , faint]) => {
            const p = document.createElementNS('http://www.w3.org/2000/svg', 'path'), from = nodes.get(a)?.at, to = nodes.get(b)?.at;
            if (!from || !to) return p;
            let x1 = from.x + from.w / 2, y1 = from.y + from.h, x2 = to.x + to.w / 2, y2 = to.y;
            if (y2 < y1 - 10) { y1 = from.y + from.h / 2; y2 = to.y + to.h / 2; }
            const mid = (y1 + y2) / 2;
            p.setAttribute('d', `M${x1} ${y1}C${x1} ${mid} ${x2} ${mid} ${x2} ${y2}`);
            p.setAttribute('class', (dashed ? 'dashed' : '') + (faint ? ' faint' : ''));
            return p;
        }));
    }
    function stats() {
        const seen = new Set(data.customers.flatMap(c => c.sites.flatMap(members))), on = [...seen].filter(id => dev(id).online).length;
        for (const [k, n] of Object.entries({ all: seen.size, on, off: seen.size - on })) $(`[data-stat="${k}"]`).textContent = n;
    }

    // ---- Ausschnitt ----
    const apply = () => { world.style.transform = `translate(${view.x}px, ${view.y}px) scale(${view.k})`; stage.style.setProperty('--k', view.k); stage.style.backgroundPosition = `${view.x}px ${view.y}px`; stage.style.backgroundSize = `${26 * view.k}px ${26 * view.k}px`; };
    const MinK = .12, MaxK = 2;
    function fit(area = size, most = 1) {
        const w = stage.clientWidth, h = stage.clientHeight;
        view.k = Math.max(MinK, Math.min(most, (w - 48) / area.w, (h - 76) / area.h));
        view.x = (w - area.w * view.k) / 2 - area.x * view.k; view.y = Math.max(24, (h - 52 - area.h * view.k) / 2) - area.y * view.k; apply();
    }
    function zoom(to, x = stage.clientWidth / 2, y = stage.clientHeight / 2) { const k = Math.max(MinK, Math.min(MaxK, to)); view.x = x - (x - view.x) * k / view.k; view.y = y - (y - view.y) * k / view.k; view.k = k; apply(); }
    window.bastionWheel(stage, (e, unit) => { const r = stage.getBoundingClientRect(); zoom(view.k * Math.exp(-e.deltaY * unit * .0015), e.clientX - r.left, e.clientY - r.top); });
    const steps = document.createElement('div'); stage.append(steps);
    window.bastionMapZoom(steps, { zoomIn: () => zoom(view.k * 1.3), zoomOut: () => zoom(view.k / 1.3) }, () => fit());

    // ---- Ziehen: Fläche verschieben oder einen Kasten umstellen ----
    let drag = null, dragged = false;
    stage.addEventListener('pointerdown', e => {
        if (e.button || e.target.closest('.map-zoom, .map-legend')) return;
        dragged = false;
        const target = e.target.closest('[data-key]'), key = target && !(target.classList.contains('topo-frame') && !e.target.closest('.topo-title, .topo-name')) ? target.dataset.key : null;
        drag = { id: e.pointerId, x: e.clientX, y: e.clientY, key, from: key ? moves[key] ?? [0, 0] : [view.x, view.y] };
    });
    addEventListener('pointermove', e => {
        if (!drag || e.pointerId !== drag.id) return;
        const dx = e.clientX - drag.x, dy = e.clientY - drag.y;
        if (!dragged) { if (Math.hypot(dx, dy) < 5) return; dragged = true; stage.classList.add('dragging'); }
        if (drag.key) { moves[drag.key] = [Math.round(drag.from[0] + dx / view.k), Math.round(drag.from[1] + dy / view.k)]; if (!drag.wait) drag.wait = requestAnimationFrame(() => { if (drag) drag.wait = 0; replace(); }); }
        else { view.x = drag.from[0] + dx; view.y = drag.from[1] + dy; apply(); }
    });
    const end = () => { if (drag?.key && dragged) { render(); store(); } drag = null; stage.classList.remove('dragging'); };
    addEventListener('pointerup', end); addEventListener('pointercancel', end);
    // Nach dem Ziehen soll das Loslassen nichts öffnen.
    stage.addEventListener('click', e => { if (dragged) { e.stopPropagation(); e.preventDefault(); dragged = false; } }, true);
    // Mit der Tabulatortaste erreichte Kästen in den Ausschnitt holen.
    stage.addEventListener('focusin', e => {
        const b = e.target.closest('[data-key]')?.getBoundingClientRect(), s = stage.getBoundingClientRect();
        if (!b || drag || b.left >= s.left && b.right <= s.right && b.top >= s.top && b.bottom <= s.bottom) return;
        view.x += (s.left + s.right - b.left - b.right) / 2; view.y += (s.top + s.bottom - b.top - b.bottom) / 2; apply();
    });
    stage.addEventListener('dragstart', e => e.preventDefault());
    /** Beim Ziehen nur neu rechnen, nicht neu bauen. */
    function replace() { const fresh = []; for (const n of all) if (n.key === 'i' || n.customer) place(n, 0, 0, fresh); size = fresh.reduce((b, n) => b ? join(b, n.at) : n.at, null) ?? size; position(); }
    async function store() {
        const r = await fetch('/api/me/topology', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify({ view: state.customer ? state.customer.replaceAll('-', '') : 'all', moves }) }).catch(() => null);
        if (!r?.ok) window.bastionToast('Die Anordnung ließ sich nicht speichern.', 'error');
    }

    // ---- Leiste rechts ----
    function menu(e, d) { if (e.shiftKey || !window.bastionDeviceMenu) return; e.preventDefault(); window.bastionDeviceMenu({ id: d.id, name: d.name, site: d.site, platform: d.platform, online: d.online, acts: d.acts, net: d.link }, e.clientX, e.clientY); }
    function adopt(customer, site, f, done) {
        window.bastionNetworkDevice({ customer: customer.id, site: site.id, monitorId: f.via, name: f.name || f.ip, host: f.ip, kind: f.deviceKind, webPort: f.webPort, webScheme: f.webScheme }, () => { done?.(); load(true); });
    }
    function details(n) {
        const customer = owner(n, p => p.customer).customer, site = owner(n, p => p.site).site, { d, find, router } = n.info;
        const drawer = el('dialog', 'vuln-drawer audit-drawer topo-drawer'), close = el('button', 'icon-button', '✕'), body = el('div', 'audit-more');
        close.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => drawer.close());
        const facts = list => el('dl', 'audit-facts', ...list.filter(f => f[1]).flatMap(([k, v]) => [el('dt', '', k), el('dd', '', v)]));
        const take = f => { const b = el('button', 'button secondary small', 'Aufnehmen'); b.type = 'button'; b.addEventListener('click', () => { drawer.close(); adopt(customer, site, f); }); return b; };
        const can = customer.canAdopt && customer.id;
        if (d) {
            const acts = el('div', 'audit-acts'), lock = d.acts.find(a => a.startsWith('remote='));
            if (d.acts.includes('remote')) { const b = el('button', 'button', svg(Icon.remote), ' Fernwartung'); b.type = 'button'; b.disabled = !d.online || !!lock; if (b.disabled) b.dataset.tip = lock ? lock.slice(7) : 'Gerät ist offline'; b.addEventListener('click', () => { bastionPopup.post(d.id, d.name, `/devices/${d.id}?handler=Remote`, 'bastion-remote-' + d.id.replace(/-/g, ''), 'max'); }); acts.append(b); }
            acts.append(Object.assign(el('a', 'button secondary', svg(Icon.open), d.net ? ' Öffnen' : ' Gerät öffnen'), { href: d.href }));
            body.append(el('div', 'audit-tags', el('span', 'badge ' + (d.online ? 'ok' : 'bad'), d.state)), facts(d.facts), acts);
        } else if (find) {
            body.append(el('div', 'audit-tags', el('span', 'badge warn', 'Nicht in Bastion')), facts([['Vermutlich', find.kind], ['Name', find.name], ['IP-Adresse', find.ip], ['MAC', find.mac], ['Hersteller', find.vendor], ['Gefunden von', dev(find.via)?.name]]));
        } else {
            body.append(el('p', 'muted', 'Die Geräte in diesem Netz nennen diese Adresse als Router. In Bastion gibt es dazu noch keinen Eintrag.'), facts([['IP-Adresse', router.ip]]));
            if (can && router.via) body.append(el('div', 'audit-acts', take({ ip: router.ip, name: 'Router', deviceKind: 'router', via: router.via })));
        }
        const finds = n.net?.finds ?? site.nets.filter(x => x.router === n.key).flatMap(x => x.finds);
        if (state.scans && finds.length) {
            const last = finds.map(f => f.via).filter((v, i, a) => a.indexOf(v) === i).map(v => `${new Date(data.scans[v]).toLocaleString(bastionLang.words, { dateStyle: 'medium', timeStyle: 'short' })}, über ${dev(v)?.name ?? 'ein Gerät'}`);
            body.append(el('h3', '', `Funde aus dem Netzwerkscan (${finds.length})`), el('p', 'muted fine', `Letzter Scan ${last.join(' und ')}`),
                el('ul', 'topo-finds', ...finds.map(f => el('li', f === find ? 'on' : '', el('span', '', el('strong', '', f.ip), el('small', 'muted', [f.name, f.kind ? f.kind + '?' : null, f.vendor].filter(Boolean).join(' · ') || 'Unbekannt')), can ? take(f) : null))));
        }
        drawer.append(el('header', '', el('div', '', el('strong', '', d ? d.name : find ? find.name || find.ip : 'Router'), el('div', 'muted fine', `${customer.name} · ${site.name}`)), close), body);
        drawer.dataset.noDraft = '';
        drawer.addEventListener('close', () => { drawer.remove(); state.sel = null; nodes.get(n.key)?.el?.classList.remove('sel'); });
        state.sel = n.key; n.el.classList.add('sel');
        document.body.append(drawer); drawer.showModal();
    }

    // ---- Bedienung ----
    let wait = 0;
    $('[data-topo-q]').addEventListener('input', e => { clearTimeout(wait); wait = setTimeout(() => {
        const before = state.q; state.q = e.target.value.trim();
        if (state.q && !before) { state.kept = new Map(state.open); state.open = new Map(); } else if (!state.q && state.kept) { state.open = state.kept; state.kept = null; }
        render();
        if (!data) return;
        const hits = state.q ? all.filter(n => n.info?.d && !n.el.classList.contains('dim')) : [];
        if (hits.length) fit(hits.reduce((b, n) => b ? join(b, n.at) : n.at, null)); else if (!state.q) fit();
    }, 200); });
    select.addEventListener('change', () => { state.customer = select.value; state.open.clear(); state.more.clear(); keep(); placed = false; load(true); });
    $('[data-topo-open]').addEventListener('click', () => { state.open = new Map(data.customers.flatMap(c => c.sites.flatMap(s => [[s.key, true], ...s.nets.map(n => [n.key, true])]))); render(); fit(); });
    $('[data-topo-close]').addEventListener('click', () => { state.open = new Map(data.customers.flatMap(c => c.sites.map(s => [s.key, false]))); state.more.clear(); render(); fit(); });
    $('[data-topo-tidy]').addEventListener('click', async () => {
        if (!Object.keys(moves).length) { fit(); return; }
        if (!await window.bastionConfirm('Alle Kästen, die du in dieser Ansicht verschoben hast, gehen an ihren ursprünglichen Platz zurück.', { title: 'Neu anordnen?', ok: 'Neu anordnen' })) return;
        moves = {}; render(); fit(); store();
    });
    $('[data-topo-full]').addEventListener('click', () => document.fullscreenElement ? document.exitFullscreen() : root.requestFullscreen?.());
    document.addEventListener('fullscreenchange', () => { fitHeight(); setTimeout(() => { fitHeight(); if (data) fit(); }, 60); });

    let turn = 0;
    async function load(force) {
        const mine = ++turn;
        try {
            const r = await fetch(`/api/topology?${new URLSearchParams({ ...(state.customer ? { customer: state.customer } : {}), scans: state.scans })}`, { cache: 'no-store' });
            if (!r.ok) throw new Error();
            const next = await r.json();
            if (mine !== turn || !force && (drag || bastionFresh.busy())) return;
            if (bastionFresh.same('topology', next) && !force) return;
            data = next; moves = { ...next.moves }; render();
            stage.classList.remove('loading');
        } catch { if (!data) { $('[data-topo-empty]').hidden = false; $('[data-topo-empty]').textContent = 'Die Daten ließen sich nicht laden.'; } return false; }
    }
    await load(true);
    if (root.dataset.site && data) {
        const n = nodes.get(root.dataset.site.replaceAll('-', ''));
        if (n) fit(n.at);
        history.replaceState(null, '', location.pathname);
    }
    bastionFresh.every(() => load(false), { seconds: 30, busy: () => drag });
})();
