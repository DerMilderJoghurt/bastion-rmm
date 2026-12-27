// Globale Suche (ab 0.25.0): Strg+K bzw. Cmd+K oder die Lupe oben rechts.
// „/“ zeigt die Bereiche (ab 0.76.1), danach sucht sie nur in dem gewählten. Welche es gibt, sagt der Server (Search/SearchAreas.cs).
(() => {
    const dialog = document.querySelector('[data-search]');
    if (!dialog) return;
    const input = dialog.querySelector('[data-search-input]'), chip = dialog.querySelector('[data-search-scope]');
    const results = dialog.querySelector('[data-search-results]');
    const jumpHtml = results.innerHTML, placeholder = input.placeholder;
    const Shield = 'M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z', Waves = [1, 2, 3];
    const Star = 'M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6-4.5-4.2 6.1-.7z';
    /** Überschriften und Symbole, zu denen es keinen eigenen Bereich gibt. */
    const Extra = { affected: { label: 'Betroffene Geräte', icon: 'M3 4h18v12H3zM8 20h8M12 16v4' }, action: { label: 'Aktionen', icon: Shield } };
    const LinkIcons = { phone: 'M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a1 1 0 0 1-1 1A15 15 0 0 1 4 5a1 1 0 0 1 1-1z', mail: 'M4 6h16v12H4zM4 7l8 6 8-6' };
    const pages = [...results.querySelectorAll('[data-search-jump]')].map(a => ({ kind: 'page', title: a.textContent.trim(), href: a.getAttribute('href'), svg: a.querySelector('svg')?.outerHTML || '' }));
    let timer = 0, seq = 0, active = -1, moved = false, scope = null, areas = [], known = null, running = null;

    /** Auf einer Geräteseite gibt es zusätzlich „/diesesgerät“ (ab 0.79.0), es sucht wie das Feld neben den Reitern. */
    const Here = { key: 'here', label: 'Dieses Gerät', slug: bastionSay('diesesgerät'), icon: 'M3 4h18v12H3zM8 20h8M12 16v4', hint: 'Durchsucht alles, was zu diesem Gerät gespeichert ist: Software, Dienste, Hardware, Updates, Benutzer, Netzwerk und mehr.', menu: true, normal: false };
    const here = () => window.bastionDeviceSearch && Here;
    const loadAreas = () => known ??= fetch('/api/search/areas', { headers: { Accept: 'application/json' } }).then(r => r.ok ? r.json() : []).catch(() => { known = null; return []; }).then(list => areas = here() ? [here(), ...list] : list);
    const kindOf = kind => Extra[kind] || areas.find(a => a.key === kind) || { label: kind, icon: Extra.affected.icon };
    /** Damit auch „geraete“ und „gerate“ „geräte“ finden. */
    const long = s => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss');
    const plain = s => s.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');
    const starts = (slug, typed) => [long, plain].some(f => [f(slug), ...f(slug).split('-').slice(1)].some(w => w.startsWith(f(typed))));
    const matching = typed => areas.filter(a => a.menu && starts(a.slug, typed));

    function open() {
        if (dialog.open) { input.select(); return; }
        loadAreas();
        input.value = '';
        setScope(null);
        jump();
        dialog.showModal();
        input.focus();
    }
    function jump() { results.innerHTML = jumpHtml; moved = false; select(0); }
    function items() { return [...results.querySelectorAll('.search-item')]; }
    function select(i, scroll = true) {
        const list = items();
        if (!list.length) { active = -1; return; }
        active = (i + list.length) % list.length;
        list.forEach((el, n) => el.classList.toggle('active', n === active));
        if (scroll) list[active].scrollIntoView({ block: 'nearest' });
    }
    function icon(d) { return `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; }
    function line(cls, text) { const e = document.createElement('div'); e.className = cls; e.textContent = text; results.append(e); return e; }

    // ---- Bereich wählen ----
    function setScope(area) {
        scope = area;
        chip.hidden = !area;
        if (area) { chip.querySelector('svg').innerHTML = `<path d="${area.icon}" />`; chip.querySelector('b').textContent = area.label; }
        input.placeholder = area ? bastionSay(`Nur in „${area.label}“ suchen`) : placeholder;
    }
    function pick(area, rest = '') { setScope(area); input.value = rest; input.focus(); search(); }
    function leave() { setScope(null); input.focus(); search(); }
    async function menu(typed) {
        const mine = ++seq;
        running?.abort();
        await loadAreas();
        if (mine !== seq) return;
        results.textContent = '';
        const list = matching(typed);
        if (!list.length) { line('search-empty', `Keinen Bereich „/${typed}“ gefunden.`); active = -1; return; }
        line('search-head', 'Nur suchen in');
        for (const area of list) {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'search-item search-area'; b.innerHTML = icon(area.icon);
            const title = document.createElement('span'), slug = document.createElement('span');
            title.className = 'search-title'; title.textContent = area.label; slug.className = 'search-slug'; slug.textContent = '/' + area.slug;
            title.append(slug); b.append(title);
            b.addEventListener('click', () => pick(area));
            results.append(b);
        }
        results.dataset.menu = typed;
        moved = false; select(0);
    }

    // ---- Treffer ----
    function row(h) {
        const a = document.createElement('a');
        a.className = 'search-item'; a.href = h.href;
        if (h.look) a.append(bastionKind(h.look)); else a.innerHTML = h.svg || icon(kindOf(h.kind).icon);
        const title = document.createElement('span'); title.className = 'search-title'; const name = document.createElement('span'); name.textContent = h.title; title.append(name); a.append(title);
        if (h.online != null) { const dot = document.createElement('span'); dot.className = 'search-dot ' + (h.online ? 'on' : 'off'); dot.title = h.online ? 'Online' : 'Offline'; title.prepend(dot); }
        if (h.star) { const star = document.createElement('span'); star.className = 'search-star'; star.title = 'Favorit'; star.innerHTML = icon(Star); title.append(star); }
        for (const b of h.badges || []) { const badge = document.createElement('span'); badge.className = 'search-badge ' + b.tone; badge.textContent = b.text; title.append(badge); }
        if (h.sub) { const sub = document.createElement('span'); sub.className = 'search-sub'; sub.textContent = h.sub; const phone = h.links?.find(l => l.kind === 'phone'); if (phone) { const n = document.createElement('span'); n.className = 'search-phone'; n.textContent = ' · ' + phone.text; sub.append(n); } a.append(sub); }
        results.append(a);
        if (h.links?.length) {
            const links = document.createElement('div'); links.className = 'search-links';
            for (const l of h.links) { const b = document.createElement('a'); b.href = l.href; b.innerHTML = icon(LinkIcons[l.kind] || LinkIcons.mail); b.append(l.text); links.append(b); }
            results.append(links);
        }
    }
    function render(hits, text, done) {
        // Kommt eine spätere Welle dazu, bleibt die Auswahl, wo der Benutzer sie hingesetzt hat.
        const before = moved ? items()[active]?.getAttribute('href') : null, top = results.scrollTop;
        results.textContent = '';
        let last = '';
        for (const h of hits) {
            if (h.kind !== last) { line('search-head', kindOf(h.kind).label); last = h.kind; }
            row(h);
        }
        if (!done) line('search-more', 'Sucht weiter …');
        else if (!hits.length) line('search-empty', text ? `Keine Treffer für „${text}“.` : 'Hier gibt es noch nichts.');
        const at = before ? items().findIndex(i => i.getAttribute('href') === before) : 0;
        if (at < 0) moved = false;
        results.scrollTop = moved ? top : 0;
        select(Math.max(0, at), false);
    }
    const pagesFor = text => pages.filter(p => text.toLowerCase().split(/\s+/).every(w => p.title.toLowerCase().includes(w)));
    async function search() {
        const raw = input.value, text = raw.trim();
        if (raw.startsWith('/')) {
            // „/geräte kasse“: Mit dem Leerzeichen steht der Bereich fest.
            const typed = /^\/(\S+)\s+(.*)$/.exec(raw);
            if (typed) { await loadAreas(); const area = areas.find(a => a.menu && [long, plain].some(f => f(a.slug) === f(typed[1]))); if (area) { pick(area, typed[2]); return; } }
            menu(raw.slice(1).trim());
            return;
        }
        const mine = ++seq, area = scope;
        delete results.dataset.menu;
        running?.abort();
        running = new AbortController();
        moved = false;
        if (!area && !text) { jump(); return; }
        if (area?.hint && text.length < 2) { results.textContent = ''; line('search-empty', area.hint); active = -1; return; }
        await loadAreas();
        if (mine !== seq) return;
        if (area === Here) {
            let hits = [];
            try { hits = (await window.bastionDeviceSearch.ask(text, { signal: running.signal })).flatMap(g => { Extra['here-' + g.key] = { label: `${g.title} (${g.total.toLocaleString(bastionLang.numbers)})`, icon: g.icon }; return g.hits.map(h => ({ ...h, kind: 'here-' + g.key })); }); } catch { }
            if (mine === seq) render(hits, text, true);
            return;
        }
        if (area?.key === 'page') { render(pagesFor(text), text, true); return; }
        const found = {}, signal = running.signal, own = !area && areas.find(a => a.key === 'page')?.normal ? pagesFor(text) : [];
        let open = area ? 1 : Waves.length;
        const ask = async wave => {
            let hits = [];
            try {
                const r = await fetch('/api/search?' + new URLSearchParams(area ? { q: text, area: area.key } : { q: text, stage: wave }), { headers: { Accept: 'application/json' }, signal });
                if (r.ok) hits = await r.json();
            } catch { }
            if (mine !== seq) return;
            found[wave] = hits; open--;
            // Die erste Welle steht oben. Bis sie da ist, bliebe sonst nichts an seinem Platz.
            if (found[Waves[0]]) render([...found[1], ...own, ...(found[2] || []), ...(found[3] || [])], text, open === 0);
        };
        (area ? [1] : Waves).forEach(ask);
    }

    input.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(search, input.value.startsWith('/') ? 0 : 160); });
    input.addEventListener('keydown', e => {
        if (e.key === 'ArrowDown') { e.preventDefault(); moved = true; select(active + 1); }
        else if (e.key === 'ArrowUp') { e.preventDefault(); moved = true; select(active - 1); }
        else if (e.key === 'Backspace' && scope && !input.value) { e.preventDefault(); leave(); }
        else if (input.value.startsWith('/') && (e.key === 'Enter' || e.key === 'Tab')) {
            e.preventDefault(); clearTimeout(timer);
            // Wer schnell tippt, drückt Enter, bevor das Menü zur Eingabe passt.
            const typed = input.value.slice(1).trim();
            if (results.dataset.menu === typed) items()[active]?.click();
            else loadAreas().then(() => { const area = matching(typed)[0]; if (area) pick(area); });
        }
        else if (e.key === 'Enter') { e.preventDefault(); const a = items()[active]; if (a) { if (e.ctrlKey || e.metaKey) window.open(a.href, '_blank'); else { dialog.close(); location.href = a.href; } } }
    });
    chip.querySelector('button').addEventListener('click', leave);
    dialog.querySelector('[data-search-slash]').addEventListener('click', () => { setScope(null); input.value = '/'; input.focus(); search(); });
    results.addEventListener('mousemove', e => { const a = e.target.closest('.search-item'); if (a) { const i = items().indexOf(a); if (i !== active) { moved = true; select(i, false); } } });
    dialog.addEventListener('click', e => { if (e.target.closest('a.search-item') && !e.ctrlKey && !e.metaKey) dialog.close(); });
    document.querySelectorAll('[data-search-open]').forEach(b => b.addEventListener('click', open));
    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') { e.preventDefault(); open(); }
    });
})();

// Sprung aus der Suche direkt zu einem Schalter (ab 0.70.0): #find=<Name des Felds oder Überschrift>
(() => {
    function find() {
        const m = /^#find=(.+)$/.exec(location.hash);
        if (!m) return;
        const key = decodeURIComponent(m[1]), main = document.querySelector('.admin-main') || document;
        const usable = e => e.type !== 'hidden' && !e.closest('dialog');
        const field = [...main.querySelectorAll('[name]')].find(e => e.getAttribute('name') === key && usable(e));
        const head = field ? null : [...main.querySelectorAll('h1, h2, h3')].find(e => e.textContent.trim().startsWith(key) && usable(e));
        const spot = field ? field.closest('.limit-row, .ui-switch, .field, .ui-area, label, .set-sec > header') || field : head?.closest('.set-sec, .panel, .card, section, .page-head') || head;
        if (!spot) return;
        window.bastionReveal?.(spot);
        for (let d = spot.closest('details'); d; d = d.parentElement.closest('details')) d.open = true;
        spot.scrollIntoView({ block: 'center' });
        spot.classList.remove('found'); void spot.offsetWidth; spot.classList.add('found');
        setTimeout(() => spot.classList.remove('found'), 4000);
        field?.focus({ preventScroll: true });
    }
    window.addEventListener('hashchange', find);
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', find); else find();
})();
