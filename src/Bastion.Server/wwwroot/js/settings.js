// Einstellungen (ab 0.97.0): Suchfeld oben, Auswahl der Seite am Handy und Sprungmarken aus der Zeit vor der neuen Gliederung.
(() => {
    'use strict';
    // Was umgezogen ist. Lesezeichen und gespeicherte Meldungen kennen noch die alte Stelle, die Sprungmarke sieht nur der Browser.
    const inventory = '/settings/inventory', scans = '/settings/vulnerabilities';
    const Moved = {
        '/settings': { '#find=Felder': '/settings/fields#find=Felder' },
        '/settings/language': { '#find=days': `${inventory}#find=days`, '#find=on': `${inventory}#find=${encodeURIComponent('Agent neu')}` },
        '/settings/monitoring': { '#find=minutes': `${inventory}#find=minutes`, '#find=full': `${inventory}#find=full`, '#find=on': `${inventory}#find=on` },
        '/settings/data': { '#schwachstellen': scans, ...Object.fromEntries(['on', 'hours', 'every', 'files', 'parallel'].map(n => ['#find=' + n, `${scans}#find=${n}`])) },
    };
    const moved = Moved[location.pathname.replace(/\/$/, '').toLowerCase()]?.[location.hash];
    if (moved) { location.replace(moved); return; }

    const pick = document.querySelector('[data-set-pick]');
    const current = pick.value;
    pick.addEventListener('change', () => { location.href = pick.value; });
    // Zurück im Browser oder „Hier bleiben“ bei ungespeicherten Änderungen: Das Feld zeigt wieder die offene Seite.
    addEventListener('pageshow', () => { pick.value = current; });
    pick.addEventListener('focus', () => { pick.value = current; });

    const box = document.querySelector('[data-set-search]'), input = box.querySelector('input'), clear = box.querySelector('button'), drop = box.querySelector('.set-drop');
    const Sliders = 'M4 7h9M17 7h3M4 17h3M11 17h9M15 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4zM9 15a2 2 0 1 0 0 4 2 2 0 0 0 0-4z';
    let timer = 0, running = null, active = -1;
    const items = () => [...drop.querySelectorAll('.search-item')];
    const make = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };

    function show(on) { drop.hidden = !on; input.setAttribute('aria-expanded', on); if (!on) input.removeAttribute('aria-activedescendant'); }
    function select(i, scroll = true) {
        const list = items();
        active = list.length ? (i + list.length) % list.length : -1;
        list.forEach((a, n) => { a.classList.toggle('active', n === active); a.setAttribute('aria-selected', n === active); });
        if (active < 0) return;
        input.setAttribute('aria-activedescendant', list[active].id);
        if (scroll) list[active].scrollIntoView({ block: 'nearest' });
    }
    /** Je Zeichen genau eins, damit die Stellen im Text gleich bleiben. */
    const flat = s => [...s.toLowerCase()].map(c => ({ ä: 'a', ö: 'o', ü: 'u' })[c] ?? c).join('');
    function marked(text, words) {
        const plain = flat(text), hit = new Array(text.length).fill(false), out = make('span');
        if (plain.length !== text.length) { out.textContent = text; return out; }
        for (const w of words) for (let i = plain.indexOf(w); i >= 0; i = plain.indexOf(w, i + w.length)) hit.fill(true, i, i + w.length);
        for (let i = 0; i < text.length;) {
            let j = i; while (j < text.length && hit[j] === hit[i]) j++;
            out.append(hit[i] ? make('mark', '', text.slice(i, j)) : text.slice(i, j));
            i = j;
        }
        return out;
    }
    function render(places, text) {
        const words = flat(text).split(/\s+/).filter(Boolean);
        drop.textContent = '';
        let n = 0;
        for (const p of places) {
            const group = make('div'); group.setAttribute('role', 'group'); group.setAttribute('aria-label', p.place);
            group.append(make('div', 'search-head', p.place));
            for (const h of p.hits) {
                const a = make('a', 'search-item'), title = make('span', 'search-title');
                a.href = h.href; a.id = `set-hit-${n++}`; a.setAttribute('role', 'option');
                a.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${Sliders}" /></svg>`;
                title.append(marked(h.title, words));
                if (h.state) title.append(make('span', 'search-badge ' + h.tone, h.state));
                a.append(title); group.append(a);
            }
            drop.append(group);
        }
        if (!places.length) drop.append(make('div', 'search-empty', `Keine Einstellung für „${text}“ gefunden.`));
        show(true); drop.scrollTop = 0; select(0, false);
    }
    async function search() {
        const text = input.value.trim();
        running?.abort();
        clear.hidden = !input.value;
        if (!text) { show(false); drop.textContent = ''; active = -1; return; }
        const mine = running = new AbortController();
        try {
            const r = await fetch('/api/search/settings?' + new URLSearchParams({ q: text }), { headers: { Accept: 'application/json' }, signal: mine.signal });
            if (!r.ok || r.redirected) throw new Error(`Fehler ${r.status}`);
            render(await r.json(), text);
        } catch (x) { if (x.name !== 'AbortError') { drop.textContent = ''; drop.append(make('div', 'search-empty', 'Die Suche hat nicht geklappt.')); active = -1; show(true); } }
    }
    function go(a, tab) {
        if (tab) { window.open(a.href, '_blank'); return; }
        show(false); location.href = a.href;
    }
    input.addEventListener('input', () => { clear.hidden = !input.value; clearTimeout(timer); timer = setTimeout(search, 140); });
    input.addEventListener('focus', () => { if (input.value.trim() && drop.childElementCount) show(true); });
    input.addEventListener('keydown', async e => {
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); if (!drop.hidden) select(active + (e.key === 'ArrowDown' ? 1 : -1)); }
        else if (e.key === 'Escape') { if (!drop.hidden) { e.preventDefault(); show(false); } else if (input.value) { e.preventDefault(); input.value = ''; search(); } }
        else if (e.key === 'Enter') {
            e.preventDefault();
            // Wer schnell tippt, drückt Enter, bevor die Treffer zur Eingabe passen.
            clearTimeout(timer); await search();
            const a = items()[active]; if (a) go(a, e.ctrlKey || e.metaKey);
        }
    });
    clear.addEventListener('click', () => { input.value = ''; search(); input.focus(); });
    drop.addEventListener('mousemove', e => { const a = e.target.closest('.search-item'); if (a) { const i = items().indexOf(a); if (i !== active) select(i, false); } });
    // Führt der Treffer auf dieselbe Seite, lädt sie nicht neu.
    drop.addEventListener('click', e => { if (e.target.closest('a') && !e.ctrlKey && !e.metaKey && !e.shiftKey) show(false); });
    document.addEventListener('pointerdown', e => { if (!box.contains(e.target)) show(false); });
    box.addEventListener('focusout', e => { if (e.relatedTarget && !box.contains(e.relatedTarget)) show(false); });
})();
