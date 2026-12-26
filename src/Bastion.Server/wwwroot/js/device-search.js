// „In diesem Gerät suchen …“ auf der Geräteseite und das Markieren des Eintrags nach dem Sprung (ab 0.79.0). Gesucht wird im gespeicherten Stand, siehe Search/DeviceSearch.cs.
(() => {
    'use strict';
    const flat = text => text.replace(/\s+/g, ' ').trim().toLowerCase();

    // ---------- Den Eintrag markieren, zu dem ein Treffer führt: ?mark=Text, mehrere gehören zu derselben Zeile ----------
    function mark() {
        const url = new URL(location.href), raw = url.searchParams.get('mark') ?? '', marks = url.searchParams.getAll('mark').map(flat).filter(Boolean);
        if (!marks.length) return;
        url.searchParams.delete('mark');
        history.replaceState(history.state, '', url);
        const main = document.querySelector('main') || document.body, field = main.querySelector('[data-live-filter], [data-sys-filter], [data-fw-filter], [data-as-filter], [data-v-q]');
        const Rows = 'tbody tr, dd, .notes, .tag-chip, .wl-card, [data-v-row], li';
        const texts = row => [row, ...row.querySelectorAll('*')].map(e => flat(e.textContent)).filter(Boolean);
        const visible = e => e.getClientRects().length > 0 && !e.closest('dialog, [data-device-search]');
        /** Erst die Zeile, in der alles genau so steht, dann wenigstens der Titel, zuletzt einer, der ihn enthält. */
        function find() {
            const rows = [...main.querySelectorAll(Rows)].filter(visible).map(row => [row, texts(row)]);
            const best = test => rows.filter(([, t]) => test(t)).sort((a, b) => a[1][0].length - b[1][0].length)[0]?.[0];
            return best(t => marks.every(m => t.includes(m))) || best(t => t.includes(marks[0])) || best(t => t[0].includes(marks[0]));
        }
        let shown = null, filtered = false, quiet = 0, views = [...main.querySelectorAll('[data-upd-view][aria-selected="false"]')].reverse();
        const started = Date.now();
        const look = () => {
            const row = shown?.isConnected ? shown : find();
            if (row) {
                if (row !== shown) { const first = !shown; shown = row; row.classList.add('row-found'); if (first) row.scrollIntoView({ block: 'center' }); }
                return;
            }
            // Einträge des Systems blendet der Autostart aus. Lange Listen zeigen nur eine Seite. Steht der Eintrag nicht darauf, sucht ihn das Feld der Liste.
            const all = main.querySelector('[data-as-system]:not(:checked)');
            if (all && ++quiet > 3) { all.click(); quiet = 0; return; }
            // Bei den Updates steht der Eintrag vielleicht unter „Programme“, „Verlauf“, „Fehlgeschlagen“ oder „Weitere Quellen“.
            const next = views.find(b => visible(b)); if (next && ++quiet > 3) { views = views.filter(b => b !== next); next.click(); quiet = 0; return; }
            const filled = [...main.querySelectorAll('tbody')].some(b => b.rows.length > 1 && visible(b.rows[0]));
            if (!filtered && field && visible(field) && filled && ++quiet > 3) { filtered = true; field.value = raw; field.dispatchEvent(new Event('input', { bubbles: true })); }
        };
        const timer = setInterval(() => { look(); if (Date.now() - started > (shown ? 6000 : 12000)) stop(); }, 150);
        // Die Markierung bleibt, bis man woanders hinklickt.
        const stop = () => clearInterval(timer), clear = () => { stop(); shown?.classList.remove('row-found'); };
        setTimeout(() => document.addEventListener('pointerdown', clear, { once: true }), 300);
        look();
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', mark); else mark();

    // ---------- Das Suchfeld ----------
    const root = document.querySelector('[data-device-search]');
    if (!root) return;
    const { el } = window.bastionDom, input = root.querySelector('input'), list = root.querySelector('[data-ds-results]'), base = root.dataset.deviceSearch;
    let timer = 0, seq = 0, running = null, active = -1, only = null;

    const hrefOf = h => { const u = new URL(h.href, location.origin); for (const m of h.mark || []) if (m) u.searchParams.append('mark', m); return u.pathname + u.search + u.hash; };
    /** Die Reiter dieses Geräts kennt die Seite selbst. */
    function tabs(text) {
        const words = flat(text).split(' ');
        const hits = [...document.querySelectorAll('.tabs [data-tab-link]')].filter(a => { const t = flat(a.dataset.tabLink); return words.every(w => t.includes(w)); }).map(a => ({ title: a.dataset.tabLink, href: a.getAttribute('href') }));
        return hits.length ? [{ key: 'tabs', title: 'Reiter', icon: 'M4 6h16v13H4zM4 10h16M9 6v4', total: hits.length, hits }] : [];
    }
    async function ask(text, { area, signal } = {}) {
        if (text.length < 2) return [];
        const r = await fetch(`${base}?${new URLSearchParams({ handler: 'Search', q: text, ...(area ? { area } : {}) })}`, { headers: { Accept: 'application/json' }, signal });
        if (!r.ok) throw new Error();
        return [...(area ? [] : tabs(text)), ...(await r.json()).groups.map(g => ({ ...g, hits: g.hits.map(h => ({ ...h, href: hrefOf(h) })) }))];
    }
    window.bastionDeviceSearch = { ask };

    function lit(text, words) {
        const out = document.createDocumentFragment(), low = text.toLowerCase();
        for (let at = 0; at < text.length;) {
            const next = words.map(w => [low.indexOf(w, at), w.length]).filter(([i]) => i >= 0).sort((a, b) => a[0] - b[0] || b[1] - a[1])[0];
            if (!next) { out.append(text.slice(at)); break; }
            out.append(text.slice(at, next[0]), el('mark', null, text.slice(next[0], next[0] + next[1]))); at = next[0] + next[1];
        }
        return out;
    }
    const items = () => [...list.querySelectorAll('.search-item')];
    function select(i) {
        const all = items();
        active = all.length ? (i + all.length) % all.length : -1;
        all.forEach((e, n) => { e.classList.toggle('active', n === active); e.setAttribute('aria-selected', String(n === active)); });
        if (active >= 0) { all[active].scrollIntoView({ block: 'nearest' }); input.setAttribute('aria-activedescendant', all[active].id); } else input.removeAttribute('aria-activedescendant');
    }
    const show = on => { list.hidden = !on; input.setAttribute('aria-expanded', String(on)); };
    function icon(d) { const s = el('span'); s.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return s.firstChild; }
    function render(groups, text) {
        const words = text.toLowerCase().split(/\s+/).filter(Boolean);
        list.replaceChildren();
        for (const g of groups) {
            list.append(el('div', 'search-head', `${g.title} (${g.total.toLocaleString(bastionLang.numbers)})`));
            for (const h of g.hits) {
                const a = el('a', 'search-item', icon(g.icon)), title = el('span', 'search-title'), name = el('span');
                name.append(lit(h.title, words)); title.append(name); a.append(title); a.href = h.href; a.setAttribute('role', 'option'); a.id = `ds-${items().length}`;
                if (h.sub) { const sub = el('span', 'search-sub'); sub.append(lit(h.sub, words)); a.append(sub); }
                list.append(a);
            }
            if (g.total > g.hits.length && !only) {
                const more = el('button', 'search-item ds-more', el('span', 'search-title', `Mehr aus „${g.title}“ zeigen`)); more.type = 'button'; more.id = `ds-${items().length}`; more.setAttribute('role', 'option');
                more.addEventListener('click', () => { only = g.key; search(); input.focus(); });
                list.append(more);
            } else if (g.total > g.hits.length) list.append(el('div', 'search-more', `Die ersten ${g.hits.length}. Mit einem weiteren Wort werden es weniger.`));
        }
        if (!groups.length) list.append(el('div', 'search-empty', `An diesem Gerät ist nichts zu „${text}“ gespeichert.`));
        show(true); list.scrollTop = 0; select(0);
    }
    async function search() {
        const text = input.value.trim(), mine = ++seq;
        running?.abort();
        if (text.length < 2) { list.replaceChildren(); show(false); active = -1; return; }
        running = new AbortController();
        try { const groups = await ask(text, { area: only, signal: running.signal }); if (mine === seq) render(groups, text); }
        catch { if (mine === seq) { list.replaceChildren(el('div', 'search-empty', 'Die Suche hat nicht geklappt. Lade die Seite neu.')); show(true); } }
    }
    input.addEventListener('input', () => { only = null; clearTimeout(timer); timer = setTimeout(search, 160); });
    input.addEventListener('focus', () => { if (input.value.trim().length > 1 && list.hidden) { if (list.childElementCount) show(true); else search(); } });
    input.addEventListener('keydown', e => {
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); if (list.hidden) search(); else select(active + (e.key === 'ArrowDown' ? 1 : -1)); }
        else if (e.key === 'Escape') { e.stopPropagation(); if (list.hidden) { input.value = ''; input.blur(); } else { e.preventDefault(); show(false); } }
        else if (e.key === 'Enter') { e.preventDefault(); const at = items()[active]; if (list.hidden || !at) search(); else if ((e.ctrlKey || e.metaKey) && at.href) window.open(at.href, '_blank'); else at.click(); }
    });
    list.addEventListener('mousemove', e => { const at = e.target.closest('.search-item'), i = items().indexOf(at); if (at && i !== active) { items()[active]?.classList.remove('active'); active = i; at.classList.add('active'); } });
    // Derselbe Reiter mit einem anderen Ziel lädt die Seite neu, nur ein Sprung innerhalb der Adresse nicht.
    list.addEventListener('click', e => { const a = e.target.closest('a'); if (!a || e.ctrlKey || e.metaKey) return; show(false); if (a.pathname + a.search === location.pathname + location.search) { e.preventDefault(); location.hash = a.hash; } });
    document.addEventListener('pointerdown', e => { if (!root.contains(e.target)) show(false); });
    root.addEventListener('focusout', e => { if (e.relatedTarget && !root.contains(e.relatedTarget)) show(false); });
    // „F“ springt ins Feld, außer man tippt gerade woanders oder ein Fenster ist offen.
    document.addEventListener('keydown', e => {
        if (e.key.toLowerCase() !== 'f' || e.ctrlKey || e.metaKey || e.altKey || e.repeat || e.target.closest?.('input, textarea, select, [contenteditable]') || document.querySelector('dialog[open]')) return;
        e.preventDefault(); input.focus(); input.select(); root.scrollIntoView({ block: 'nearest' });
    });
})();
