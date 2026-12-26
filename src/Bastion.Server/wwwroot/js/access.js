// Seite „Zugriff“ (ab 0.89.0): Länder wählen, Zeilen in die Erlaubt-Liste setzen, Zeitplan der Länder-Datenbank.
(() => {
    'use strict';
    const form = document.querySelector('[data-access]'), $ = s => form.querySelector(s), all = s => [...form.querySelectorAll(s)];
    const mode = $('[data-country-mode]'), box = $('[data-country-box]'), picked = $('[data-land-picked]'), search = $('[data-land-search]'), lands = all('.land');
    const input = land => land.querySelector('input'), name = land => land.querySelector('span').textContent;

    function show() {
        box.hidden = mode.value === 'off';
        const chosen = lands.filter(l => input(l).checked);
        picked.replaceChildren(...(chosen.length ? chosen.map(l => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'chip active'; b.textContent = `${name(l)} ×`; b.setAttribute('aria-label', `${name(l)} entfernen`);
            b.addEventListener('click', () => { input(l).checked = false; changed(l); });
            return b;
        }) : [Object.assign(document.createElement('span'), { className: 'muted', textContent: 'Noch kein Land gewählt' })]));
        for (const g of all('[data-land-group]')) g.classList.toggle('active', codes(g).every(c => input(byCode.get(c)).checked));
    }
    const byCode = new Map(lands.map(l => [input(l).value, l])), codes = g => g.dataset.landGroup.split(' ');
    const changed = l => input(l).dispatchEvent(new Event('change', { bubbles: true }));
    const set = (some, on) => { for (const l of some) if (input(l).checked !== on) input(l).checked = on; changed(some[0]); };

    form.addEventListener('change', show);
    // Verworfene oder wiederhergestellte Eingaben setzen die Kästchen ohne „change“.
    form.addEventListener('reset', () => setTimeout(show));
    for (const g of all('[data-land-group]')) g.addEventListener('click', () => set(codes(g).map(c => byCode.get(c)), !g.classList.contains('active')));
    $('[data-land-none]').addEventListener('click', () => set(lands, false));
    search.addEventListener('input', () => { const q = search.value.trim().toLocaleLowerCase(); for (const l of lands) l.hidden = !!q && !name(l).toLocaleLowerCase().includes(q) && input(l).value.toLowerCase() !== q; });
    search.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); const first = lands.find(l => !l.hidden); if (first && search.value.trim()) { set([first], true); search.value = ''; search.dispatchEvent(new Event('input')); } } });

    const list = $('[data-allow-list]');
    for (const b of all('[data-add-lines]')) b.addEventListener('click', () => {
        const there = new Set(list.value.split('\n').map(l => l.split('#')[0].trim()));
        const fresh = b.dataset.addLines.split('\n').filter(l => l && !there.has(l));
        if (fresh.length) { list.value = [list.value.trimEnd(), ...fresh].filter(Boolean).join('\n') + '\n'; list.dispatchEvent(new Event('input', { bubbles: true })); list.dispatchEvent(new Event('change', { bubbles: true })); }
        list.focus();
    });
    show();

    // ---- Zeitplan ----
    const timing = document.querySelector('[data-geo-timing]'), auto = timing.elements.auto, when = timing.elements.mode;
    const plan = () => {
        timing.querySelector('[data-geo-when]').hidden = !auto.checked;
        for (const e of timing.querySelectorAll('[data-geo-every]')) e.hidden = when.value === 'fixed';
        for (const e of timing.querySelectorAll('[data-geo-fixed]')) e.hidden = when.value !== 'fixed';
    };
    timing.addEventListener('change', plan);
    timing.addEventListener('reset', () => setTimeout(plan));
    plan();

    // Solange die Datenbank lädt, den Zustand nachziehen.
    const find = d => d.querySelector('[data-geo]');
    const again = async () => {
        try {
            const next = find(new DOMParser().parseFromString(await (await fetch(location.pathname)).text(), 'text/html'));
            if (!next) return;
            find(document).querySelector('[data-geo-state]').replaceWith(next.querySelector('[data-geo-state]'));
            if (next.dataset.running) setTimeout(again, 3000);
        } catch { }
    };
    if (find(document).dataset.running || document.querySelector('[data-toast="ok"]')) setTimeout(again, 2000);
})();
