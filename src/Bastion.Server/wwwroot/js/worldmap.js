// Seite „Weltkarte“ (ab 0.70.4), Daten von /api/map (Geo/DeviceMap.cs).
(async () => {
    'use strict';
    const root = document.querySelector('[data-worldmap]');
    if (!root) return;
    const $ = s => root.querySelector(s), stage = $('[data-map]'), token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const svg = path => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}" /></svg>`;
    const Pin = 'M12 21s7-6.2 7-11.5a7 7 0 1 0-14 0C5 14.8 12 21 12 21zM12 12a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z', Tree = 'M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4', Close = 'M6 6l12 12M18 6L6 18';
    const How = { manual: ['Von Hand gesetzt', 'ok'], address: ['Adresse', 'brand'], ip: ['IP, ungefähr', 'warn'] };
    const Kinds = { away: 'Unterwegs', device: 'Eigener Ort' };
    /** So weit kann der Ort einer IP leicht danebenliegen, in Kilometern. */
    const Rough = 30;
    const Store = 'bastion.map';
    const saved = (() => { try { return JSON.parse(localStorage.getItem(Store)) || {}; } catch { return {}; } })();
    const state = { q: '', customer: '', status: '', net: saved.net !== false, sel: null };
    const country = new Map((() => { try { const n = new Intl.DisplayNames(bastionLang.numbers, { type: 'region' }); return [['of', c => { try { return n.of(c); } catch { return c; } }]]; } catch { return [['of', c => c]]; } })()).get('of');
    let places = [], shown = [], clusters = [], loaded = false;

    // Die Karte reicht bis zum unteren Rand, gescrollt wird nur die Liste daneben.
    const grid = $('[data-map-grid]');
    const fit = () => { const top = grid.getBoundingClientRect().top + scrollY, narrow = matchMedia('(max-width: 900px)').matches; grid.style.height = narrow ? '' : `${Math.max(420, innerHeight - top - 24)}px`; };
    fit(); addEventListener('resize', fit);

    let view;
    try { view = await window.bastionMap(stage, { streets: root.dataset.streets === '1', avoid: () => clusters.map(c => ({ x: c.x - 26, y: c.y - 24, w: Math.max(52, c.label.length * 7.5 + 8), h: 66 })) }); }
    catch { stage.replaceChildren(el('p', 'map-none', 'Die Karte ließ sich nicht laden.')); return; }
    const { map } = view;
    // Der Kartenausschnitt bleibt beim nächsten Öffnen derselbe.
    if (Array.isArray(saved.at)) map.setView([saved.at[0], saved.at[1]], saved.at[2], { animate: false });
    const markers = L.layerGroup().addTo(map), pop = el('div', 'map-pop card');
    pop.hidden = true; pop.setAttribute('role', 'dialog'); stage.append(pop);
    for (const kind of ['mousedown', 'dblclick', 'click', 'wheel', 'touchstart', 'pointerdown']) pop.addEventListener(kind, e => e.stopPropagation(), { passive: true });
    const keep = () => { const c = map.getCenter(); try { localStorage.setItem(Store, JSON.stringify({ net: state.net, at: [+c.lat.toFixed(4), +c.lng.toFixed(4), map.getZoom()] })); } catch { } };
    const all = () => { const at = shown.filter(p => p.lat != null); if (at.length) map.fitBounds(L.latLngBounds(at.map(p => [p.lat, p.lon])).pad(.12), { maxZoom: 9, paddingTopLeft: [20, 30], paddingBottomRight: [20, 60] }); };
    window.bastionMapZoom(stage, map, () => { close(); all(); });

    // ---- Filter ----
    const words = () => state.q.toLowerCase().split(/\s+/).filter(Boolean);
    function filter() {
        const q = words(), has = (text, w) => (text || '').toLowerCase().includes(w);
        shown = places.filter(p => window.bastionPick.has(state.customer, p.customerId)).map(p => {
            let devices = p.devices.filter(d => (state.net || !d.net) && window.bastionPick.has(state.status, d.online ? 'on' : 'off'));
            // Wörter, die nicht auf den Ort selbst passen, müssen auf ein Gerät passen.
            const rest = q.filter(w => ![p.name, p.customer, p.place, p.country && country(p.country)].some(t => has(t, w)));
            if (rest.length) devices = devices.filter(d => rest.every(w => has(d.name, w) || has(d.os, w) || has(d.search, w)));
            return { ...p, devices, all: p.devices.length, on: devices.filter(d => d.online).length };
        }).filter(p => p.devices.length);
    }

    // ---- Marker ----
    function cluster() {
        clusters = [];
        const near = [];
        for (const p of shown.filter(p => p.lat != null).sort((a, b) => b.devices.length - a.devices.length)) {
            const at = map.latLngToContainerPoint([p.lat, p.lon]);
            const c = near.find(c => Math.hypot(c.x - at.x, c.y - at.y) < 36);
            if (c) c.places.push(p); else near.push({ x: at.x, y: at.y, lat: p.lat, lon: p.lon, places: [p] });
        }
        clusters = near.map(c => ({ ...c, on: c.places.reduce((n, p) => n + p.on, 0), total: c.places.reduce((n, p) => n + p.devices.length, 0), label: c.places.length > 1 ? `${c.places.length} Orte` : c.places[0].name }));
    }
    function draw() {
        cluster();
        markers.clearLayers();
        const pixel = lat => 40075016.686 * Math.cos(lat * Math.PI / 180) / 2 ** (map.getZoom() + 8);
        for (const c of clusters) {
            const size = c.total > 9 ? 40 : 34, one = c.places.length === 1 ? c.places[0] : null, off = 100 * (c.total - c.on) / c.total;
            const box = el('div', 'map-mark' + (c.places.some(p => p.key === state.sel) ? ' on' : ''));
            box.style.setProperty('--off', off + '%'); box.style.setProperty('--size', size + 'px');
            if (one?.how === 'ip') { const r = el('i', 'map-rough'), w = Math.max(size + 18, 2 * Rough * 1000 / pixel(c.lat)); r.style.width = r.style.height = w + 'px'; if (w < 900) box.append(r); }
            box.append(el('b', null, c.total), el('span', null, c.label));
            const m = L.marker([c.lat, c.lon], { icon: L.divIcon({ html: box, className: 'map-icon', iconSize: [size, size] }), keyboard: true, title: '', alt: `${c.label}: ${c.on} von ${c.total} online`, riseOnHover: true });
            m.on('click', () => open(c));
            markers.addLayer(m);
        }
    }
    function open(c) {
        const spread = L.latLngBounds(c.places.map(p => [p.lat, p.lon]));
        if (c.places.length > 1 && map.getZoom() < map.getMaxZoom() - 1 && spread.getNorthWest().distanceTo(spread.getSouthEast()) > 1500) { close(); map.fitBounds(spread.pad(.3), { maxZoom: map.getMaxZoom() - 1, padding: [60, 60] }); return; }
        if (c.places.length > 1) return show({ lat: c.lat, lon: c.lon }, many(c.places), c.places[0].key);
        select(c.places[0], false);
    }

    // ---- Kasten am Marker ----
    let anchor = null;
    function place() {
        if (pop.hidden || !anchor) return;
        const at = map.latLngToContainerPoint([anchor.lat, anchor.lon]), w = pop.offsetWidth, h = pop.offsetHeight, W = stage.clientWidth, H = stage.clientHeight;
        const x = at.x + 32 + w < W ? at.x + 32 : at.x - 32 - w > 0 ? at.x - 32 - w : Math.max(8, Math.min(W - w - 8, at.x - w / 2));
        pop.style.transform = `translate(${Math.round(x)}px, ${Math.round(Math.max(8, Math.min(H - h - 8, at.y - h / 2)))}px)`;
        pop.classList.toggle('away', at.x < -40 || at.y < -40 || at.x > W + 40 || at.y > H + 40);
    }
    function show(at, content, key) { anchor = at; state.sel = key; pop.replaceChildren(...content); pop.hidden = false; place(); draw(); list(); }
    function close() { if (pop.hidden) return; pop.hidden = true; anchor = null; state.sel = null; draw(); list(); }
    const head = (title, sub) => { const h = el('div', 'map-pop-head'), t = el('div'), x = el('button', 'icon-button'); t.append(el('strong', null, title), el('span', 'muted fine', sub)); x.type = 'button'; x.innerHTML = svg(Close); x.setAttribute('aria-label', 'Schließen'); x.addEventListener('click', close); h.append(t, x); return h; };
    const badge = p => { const [text, cls] = p.kind in Kinds && p.how !== 'manual' ? [Kinds[p.kind], 'warn'] : How[p.how] ?? ['Ohne Ort', '']; return el('span', 'badge ' + cls, text); };
    const where = p => [p.place, p.country && country(p.country)].filter(Boolean).join(', ');
    function many(list) {
        const ul = el('ul', 'map-pop-list');
        for (const p of list) { const li = el('li'), b = el('button', 'map-pop-place'); b.type = 'button'; b.append(el('strong', null, p.name), el('span', 'muted fine', [p.customer, where(p)].filter(Boolean).join(' · ')), count(p)); b.addEventListener('click', () => select(p, false)); li.append(b); ul.append(li); }
        return [head(`${list.length} Orte`, 'liegen hier dicht beieinander'), ul];
    }
    function details(p) {
        const how = el('div', 'map-pop-how'), ul = el('ul', 'map-pop-list'), actions = el('div', 'map-pop-actions');
        how.append(badge(p));
        if (p.how === 'ip') how.append(el('span', 'muted fine', 'Kann weit danebenliegen'));
        for (const d of p.devices) {
            const li = el('li'), a = el('a'), text = el('span');
            a.href = d.href; text.append(el('strong', null, d.name), el('small', 'muted', d.os));
            const dot = el('i', 'map-dot' + (d.online ? ' on' : '')); dot.dataset.tip = d.state;
            a.append(dot, window.bastionKind(d.look), text); li.append(a);
            if (p.canSetDevices) { const b = el('button', 'icon-button'); b.type = 'button'; b.innerHTML = svg(Pin); b.dataset.tip = 'Nur für dieses Gerät einen Ort festlegen'; b.setAttribute('aria-label', `Ort für ${d.name} festlegen`); b.addEventListener('click', () => locate({ ...p, target: 'device', targetId: d.id, name: d.name, how: null, auto: p.lat == null ? null : { lat: p.lat, lon: p.lon, place: p.place, how: p.how } })); li.append(b); }
            ul.append(li);
        }
        if (p.canSet && p.target) { const b = el('button', 'button'); b.type = 'button'; b.innerHTML = svg(Pin); b.append(' Ort festlegen'); b.addEventListener('click', () => locate(p)); actions.append(b); }
        if (p.siteId) { const a = el('a', 'button secondary'); a.href = `/topology?site=${p.siteId}`; a.innerHTML = svg(Tree); a.append(' Topologie'); actions.append(a); }
        return [head(p.name, [p.customer, where(p)].filter(Boolean).join(' · ')), how, ul, ...(actions.childElementCount ? [actions] : [])];
    }
    function select(p, move = true) {
        // Steckt der Ort in „n Orte“, so weit hinein, bis er für sich steht.
        const group = move && clusters.find(c => c.places.length > 1 && c.places.some(o => o.key === p.key));
        if (group) { const far = Math.min(...group.places.filter(o => o.key !== p.key).map(o => Math.hypot(...['x', 'y'].map(k => map.latLngToContainerPoint([p.lat, p.lon])[k] - map.latLngToContainerPoint([o.lat, o.lon])[k])))); if (far > .5) map.setView([p.lat, p.lon], Math.min(map.getMaxZoom() - 1, map.getZoom() + Math.log2(48 / far)), { animate: false }); }
        else if (move) { const c = map.latLngToContainerPoint([p.lat, p.lon]), size = map.getSize(); if (map.getZoom() < 6 || c.x < 40 || c.y < 40 || c.x > size.x - 40 || c.y > size.y - 40) map.setView([p.lat, p.lon], Math.max(map.getZoom(), 7)); }
        show(p, details(p), p.key);
    }

    // ---- Liste ----
    const count = p => { const s = el('span', 'map-count'); if (p.on) s.append(el('b', 'on', p.on)); if (p.on && p.on < p.devices.length) s.append(' · '); if (p.on < p.devices.length) s.append(el('b', 'off', p.devices.length - p.on)); s.dataset.tip = `${p.on} online, ${p.devices.length - p.on} offline`; return s; };
    function list() {
        const at = shown.filter(p => p.lat != null), none = shown.filter(p => p.lat == null), rows = $('[data-map-rows]'), scroll = rows.scrollTop;
        $('[data-map-title]').textContent = `Orte (${at.length})`;
        rows.replaceChildren(...at.map(p => {
            const b = el('button', 'map-row' + (p.key === state.sel ? ' on' : '')), left = el('span'), right = el('span', 'map-row-end');
            b.type = 'button'; left.append(el('strong', null, p.name), el('span', 'muted fine', [p.customer, p.place].filter(Boolean).join(' · ')));
            right.append(badge(p), count(p)); b.append(left, right); b.addEventListener('click', () => select(p));
            return window.bastionRowMenu(b, () => [
                { label: 'Auf der Karte zeigen', icon: Pin, run: () => select(p) },
                p.siteId && { label: 'Standort öffnen', icon: 'M5 12h14M13 6l6 6-6 6', run: () => { location.href = `/sites/${p.siteId}`; } },
                p.siteId && { label: 'Topologie', icon: Tree, run: () => { location.href = `/topology?site=${p.siteId}`; } },
                p.canSet && p.target && { label: 'Ort festlegen', icon: Pin, run: () => locate(p) },
            ].filter(Boolean), p.name);
        }));
        if (!at.length) rows.append(el('p', 'muted map-empty', !loaded ? 'Lädt …' : !places.length ? 'Noch keine Geräte.' : at.length + none.length ? 'Noch kein Ort bekannt.' : 'Nichts für diese Filter.'));
        if (none.length) {
            const box = el('div', 'map-missing');
            box.append(el('strong', null, `Ohne Ort (${none.length})`), el('span', 'muted fine', root.dataset.busy === '1' ? 'Bastion lädt gerade die Ortsdaten.' : 'Keine Adresse und keine öffentliche IP, zu der ein Ort bekannt ist'));
            for (const p of none) {
                const row = el('div', 'map-missing-row'), text = el('span');
                text.append(el('strong', null, p.name), el('span', 'muted fine', [p.customer, `${p.devices.length} ${p.devices.length === 1 ? 'Gerät' : 'Geräte'}`].filter(Boolean).join(' · ')));
                row.append(text);
                if (p.canSet && p.target) { const b = el('button', 'link-button', 'Ort festlegen'); b.type = 'button'; b.addEventListener('click', () => locate(p)); row.append(b); }
                box.append(row);
            }
            rows.append(box);
        }
        rows.scrollTop = scroll;
    }
    function stats() {
        const devices = shown.flatMap(p => p.devices), on = devices.filter(d => d.online).length, lands = new Set(shown.filter(p => p.lat != null).map(p => p.country || view.countryAt(p.lat, p.lon)).filter(Boolean)), none = shown.filter(p => p.lat == null).length;
        for (const [key, n] of Object.entries({ all: devices.length, on, off: devices.length - on, lands: lands.size, none })) $(`[data-stat="${key}"]`).textContent = n;
        $('[data-stat="lands"]').nextElementSibling.textContent = lands.size === 1 ? 'Land' : 'Länder';
        $('[data-stat="lands"]').parentElement.dataset.tip = [...lands].map(c => c.length === 2 ? country(c) : c).sort().join('\n');
        $('[data-stat="none"]').parentElement.hidden = !none;
    }
    function render() { filter(); stats(); draw(); list(); view.redraw(); if (!pop.hidden) { const p = shown.find(p => p.key === state.sel); if (p && p.lat != null) { if (!pop.querySelector('.map-pop-place')) { const at = pop.querySelector('ul')?.scrollTop ?? 0; pop.replaceChildren(...details(p)); anchor = p; const ul = pop.querySelector('ul'); if (ul) ul.scrollTop = at; place(); } } else close(); } }
    map.on('zoomend', () => { draw(); place(); });
    map.on('move', place);
    map.on('moveend', keep);
    map.on('click', close);
    stage.addEventListener('keydown', e => { if (e.key === 'Escape') close(); });

    // ---- Ort festlegen ----
    const dialog = document.getElementById('map-dialog'), D = s => dialog.querySelector(s);
    let mini, needle, circle, chosen, subject, turn = 0;
    function put(lat, lon, name, land, zoom) {
        chosen = { lat, lon, place: name, country: land };
        needle.setLatLng([lat, lon]);
        if (!mini.map.hasLayer(needle)) needle.addTo(mini.map);
        if (zoom) mini.map.setView([lat, lon], Math.max(mini.map.getZoom(), zoom));
        D('[data-loc-save]').disabled = false;
    }
    async function byHand(at) {
        at = at.wrap();
        const mine = ++turn;
        put(at.lat, at.lng, '', null);
        try { const r = await fetch(`/api/map/near?lat=${at.lat}&lon=${at.lng}`); const hit = r.ok ? await r.json() : null; if (mine === turn) results(hit ? [hit] : [], true); } catch { }
    }
    function results(hits, only) {
        D('[data-loc-hits]').replaceChildren(...hits.map((h, i) => {
            const b = el('button', 'map-hit' + (only ? ' on' : '')); b.type = 'button'; b.innerHTML = svg(Pin); b.append(el('strong', null, h.label), el('span', 'muted fine', h.sub));
            if (!only) b.addEventListener('click', () => { turn++; put(h.lat, h.lon, h.place, h.country, 10); results([h], true); });
            return b;
        }));
        if (only && hits[0]) Object.assign(chosen ?? {}, { place: hits[0].place, country: hits[0].country });
    }
    async function locate(p) {
        subject = p; chosen = null; turn++;
        D('[data-loc-title]').textContent = `Ort festlegen · ${p.name}`;
        D('[data-loc-q]').value = ''; results([]);
        D('[data-loc-save]').disabled = true;
        D('[data-loc-auto]').hidden = p.how !== 'manual';
        D('[data-loc-what]').textContent = p.target === 'site' ? 'Der Ort gilt für alle Geräte des Standorts und hat Vorrang vor Adresse und IP.' : 'Der Ort gilt nur für dieses Gerät und hat Vorrang vor allem anderen.';
        D('[data-loc-circle]').hidden = p.auto?.how !== 'ip';
        dialog.showModal();
        if (!mini) {
            mini = await window.bastionMap(D('[data-loc-map]'), { streets: root.dataset.streets === '1' });
            window.bastionMapZoom(D('[data-loc-map]'), mini.map, () => mini.map.setView([51.1, 10.4], 5));
            needle = L.marker([0, 0], { draggable: true, icon: L.divIcon({ className: 'map-needle', html: svg(Pin), iconSize: [36, 36], iconAnchor: [18, 33] }) });
            needle.on('dragend', () => byHand(needle.getLatLng()));
            mini.map.on('click', e => byHand(e.latlng));
        }
        if (subject !== p) return;
        mini.map.invalidateSize();
        circle?.remove(); circle = null; needle.remove();
        if (p.auto?.how === 'ip') circle = L.circle([p.auto.lat, p.auto.lon], { radius: Rough * 1000, interactive: false, color: getComputedStyle(dialog).getPropertyValue('--warn').trim(), weight: 1.5, dashArray: '5 5', fillOpacity: .1 }).addTo(mini.map);
        const at = p.lat != null ? p : p.auto;
        mini.map.setView(at ? [at.lat, at.lon] : [51.1, 10.4], at ? p.how === 'manual' ? 9.5 : 8 : 5.5, { animate: false });
        if (p.how === 'manual') { needle.setLatLng([p.lat, p.lon]).addTo(mini.map); }
        D('[data-loc-q]').focus();
    }
    let typing = 0;
    D('[data-loc-q]').addEventListener('input', e => {
        clearTimeout(typing);
        const q = e.target.value.trim(), mine = ++turn;
        if (q.length < 2) return results([]);
        typing = setTimeout(async () => {
            try {
                const r = await fetch('/api/map/search?q=' + encodeURIComponent(q)), hits = r.ok ? await r.json() : [];
                if (mine !== turn) return;
                results(hits);
                if (!hits.length) D('[data-loc-hits]').append(el('p', 'muted fine', 'Nichts gefunden. Du kannst den Ort auch auf der Karte anklicken.'));
            } catch { }
        }, 200);
    });
    D('[data-loc-q]').addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); D('.map-hit:not(.on)')?.click(); } });
    dialog.querySelectorAll('[data-loc-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
    async function store(body, done) {
        const r = await fetch('/api/map/pin', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify({ scope: subject.target, id: subject.targetId, ...body }) }).catch(() => null);
        if (!r?.ok) return window.bastionToast(r?.status === 403 ? window.bastionDenied() : 'Der Ort ließ sich nicht speichern.', 'error');
        dialog.close(); close();
        window.bastionToast(done, 'ok');
        await load();
        const now = shown.find(p => p.target === subject.target && p.targetId === subject.targetId && p.lat != null);
        if (now) select(now);
    }
    D('[data-loc-save]').addEventListener('click', () => chosen && store(chosen, `${subject.name}: Ort gespeichert.`));
    D('[data-loc-auto]').addEventListener('click', () => store({ lat: null, lon: null }, `${subject.name}: Der Ort wird wieder automatisch bestimmt.`));

    // ---- Bedienung ----
    let wait = 0;
    $('[data-map-q]').addEventListener('input', e => { clearTimeout(wait); wait = setTimeout(() => { state.q = e.target.value; render(); }, 150); });
    $('[data-map-customer]').addEventListener('change', e => { state.customer = e.target.value; render(); all(); });
    $('[data-map-status]').addEventListener('change', e => { state.status = e.target.value; render(); });
    $('[data-map-net]').checked = state.net;
    $('[data-map-net]').addEventListener('change', e => { state.net = e.target.checked; keep(); render(); });

    async function load(quiet) {
        try {
            const r = await fetch('/api/map', { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (!r.ok) throw new Error();
            const d = await r.json();
            if (bastionFresh.same('map', d) && quiet) return;
            places = d.places; loaded = true; root.dataset.busy = d.loading ? '1' : '';
            const note = $('[data-map-note]');
            note.hidden = !d.error; if (d.error) note.textContent = `Die Ortsdatenbank fehlt noch: ${d.error}`;
            render();
        } catch { if (!loaded) $('[data-map-rows]').replaceChildren(el('p', 'muted map-empty', 'Die Daten ließen sich nicht laden.')); return false; }
    }
    await load();
    const url = new URLSearchParams(location.search), wanted = url.get('site'), pin = url.get('pin')?.split(':');
    if (wanted || pin) history.replaceState(null, '', location.pathname);
    if (wanted) { const p = shown.find(p => p.siteId === wanted && p.lat != null); if (p) select(p); }
    else if (!saved.at) all();
    if (pin) {
        const own = places.find(p => p.target === pin[0] && p.targetId === pin[1]), site = own ? null : places.find(p => p.devices.some(d => d.id === pin[1]));
        if (own) locate(own);
        else if (site) locate({ ...site, target: 'device', targetId: pin[1], name: site.devices.find(d => d.id === pin[1]).name, how: null, auto: site.lat == null ? null : { lat: site.lat, lon: site.lon, place: site.place, how: site.how } });
        else window.bastionToast('An diesem Standort gibt es noch keine Geräte. Den Ort kannst du festlegen, sobald eines da ist.', 'info');
    }
    bastionFresh.every(() => load(true), { seconds: 30 });
})();
