// Lange Listen enden am unteren Rand des Fensters (ab 0.68.2): Die Seite selbst scrollt dann nicht mehr, nur die Liste.
// Gilt von selbst für jede .table-scroll im Seiteninhalt. Ausgenommen sind Dialoge und data-no-fit.
// Wer im Profil „Volle Länge“ gewählt hat (ab 0.79.0, body[data-long-tables]), bekommt alle Einträge der Seite untereinander und scrollt nur die Seite.
(() => {
    'use strict';
    const main = document.querySelector('main.content');
    if (!main) return;
    /** Bleibt je Liste weniger Platz, scrollt nur die Seite und die Listen zeigen alles. Zwei Scrollbereiche hintereinander gibt es so nie. */
    const Min = 180;
    const lists = () => [...main.querySelectorAll('.table-scroll:not([data-no-fit])')].filter(l => !l.closest('dialog') && l.offsetParent && l.offsetHeight);

    const long = document.body.dataset.longTables === '1';

    function fit() {
        const all = lists();
        if (long) return stretch(all);
        for (const l of main.querySelectorAll('.table-scroll.fit')) if (!all.includes(l)) set(l, 0);
        const heights = share(all);
        all.forEach((l, i) => set(l, heights[i]));
    }
    /** Höhe je Liste, 0 = ohne Grenze. Stehen mehrere untereinander, bekommt eine kurze nur, was sie braucht, und der Rest gehört den langen. */
    function share(all) {
        const none = all.map(() => 0);
        if (!all.length) return none;
        const boxes = all.map(l => l.getBoundingClientRect());
        if (boxes.some((b, i) => i && b.top < boxes[i - 1].bottom)) return none; // nebeneinander
        let left = room(all[0]) + boxes.slice(1).reduce((sum, b) => sum + b.height, 0);
        const wanted = all.map(l => l.scrollHeight + l.offsetHeight - l.clientHeight), heights = [...none];
        const order = all.map((_, i) => i).sort((a, b) => wanted[a] - wanted[b]);
        for (const [n, i] of order.entries()) {
            const part = Math.floor(left / (all.length - n));
            if (part < Min && part < wanted[i]) return none;
            heights[i] = n === all.length - 1 ? left : Math.min(part, wanted[i]);
            left -= heights[i];
        }
        return heights;
    }
    /** Fensterhöhe ohne alles, was über und unter der Liste steht. */
    function room(list) {
        const box = list.getBoundingClientRect();
        let below = parseFloat(getComputedStyle(main).paddingBottom) || 0;
        for (let e = list; e !== main; e = e.parentElement) {
            const s = getComputedStyle(e.parentElement);
            let end = e.getBoundingClientRect().bottom;
            for (let n = e.nextElementSibling; n; n = n.nextElementSibling) {
                const r = n.getBoundingClientRect(), p = getComputedStyle(n).position;
                if (r.height && p !== 'absolute' && p !== 'fixed' && r.top >= end - 1) { below += r.bottom - end + (parseFloat(getComputedStyle(n).marginBottom) || 0); end = r.bottom; }
            }
            if (e.parentElement !== main) below += (parseFloat(s.paddingBottom) || 0) + (parseFloat(s.borderBottomWidth) || 0);
        }
        return Math.floor(document.documentElement.clientHeight - (box.top + scrollY) - below);
    }
    function set(list, height) {
        list.classList.toggle('fit', height > 0);
        const value = height > 0 ? `${height}px` : 'none';
        if (list.style.maxHeight !== value) list.style.maxHeight = value;
    }

    // ---- Volle Länge ----
    // Die Spaltenköpfe wandern beim Scrollen mit. position: sticky geht dafür nicht, weil die Liste selbst seitlich scrollt. Wo der Browser es kann, hängt die Bewegung
    // als Animation direkt am Scrollen (site.css), sonst setzt sie das Skript. Breite Tabellen bekommen unten im Fenster einen eigenen Balken zum seitlichen Scrollen.
    const linked = CSS.supports('animation-timeline: scroll(root)'), bars = new Map();
    function stretch(all) {
        const top = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--topbar')) || document.querySelector('.topbar')?.offsetHeight || 0;
        for (const [l, bar] of bars) if (!l.isConnected) { bar.remove(); bars.delete(l); }
        for (const l of main.querySelectorAll('.table-scroll.long')) if (!all.includes(l)) l.classList.remove('long');
        for (const l of all) {
            const head = l.querySelector(':scope > table > thead');
            if (!head) { l.style.maxHeight = 'none'; continue; }
            if (!l.classList.contains('long')) {
                l.classList.add('long');
                // Ein Rahmen, der abschneidet, wäre sonst selbst der Bezug für den Balken unten.
                for (let e = l.parentElement; e !== main; e = e.parentElement) if (getComputedStyle(e).overflowY === 'hidden') e.classList.add('long-box');
            }
            if (l.style.maxHeight !== 'none') l.style.maxHeight = 'none';
            const from = Math.round(l.getBoundingClientRect().top + scrollY - top), run = Math.max(1, Math.round(l.clientHeight - head.offsetHeight));
            put(l, '--long-from', `${from}px`); put(l, '--long-to', `${from + run}px`); put(l, '--long-run', `${run}px`);
            l.longRange = [from, run];
            wide(l);
        }
        for (const [l, bar] of bars) if (!all.includes(l)) bar.hidden = true;
        follow();
    }
    const put = (l, name, value) => { if (l.style.getPropertyValue(name) !== value) l.style.setProperty(name, value); };
    function follow() {
        if (linked) return;
        for (const l of main.querySelectorAll('.table-scroll.long')) if (l.longRange) put(l, '--long-y', `${Math.min(l.longRange[1], Math.max(0, scrollY - l.longRange[0]))}px`);
    }
    function wide(l) {
        let bar = bars.get(l);
        const needed = l.scrollWidth > l.clientWidth + 1;
        if (!bar) {
            if (!needed) return;
            bar = Object.assign(document.createElement('div'), { className: 'long-bar' });
            bar.setAttribute('aria-hidden', 'true');
            bar.append(document.createElement('i'));
            bar.addEventListener('scroll', () => { if (l.scrollLeft !== bar.scrollLeft) l.scrollLeft = bar.scrollLeft; });
            l.addEventListener('scroll', () => { if (l.scrollLeft !== bar.scrollLeft) bar.scrollLeft = l.scrollLeft; });
            l.after(bar); bars.set(l, bar);
        }
        if (bar.hidden === needed) bar.hidden = !needed;
        const width = `${l.scrollWidth}px`;
        if (bar.firstChild.style.width !== width) bar.firstChild.style.width = width;
    }
    if (long && !linked) addEventListener('scroll', follow, { passive: true });
    // Die nächste Seite einer Liste fängt oben an, nicht dort, wo der Knopf zum Blättern stand. Vor dem Klick geprüft, weil manche Listen ihre Knöpfe dabei neu bauen.
    if (long) main.addEventListener('click', e => {
        const pager = e.target.closest('button, a') && e.target.closest('.pager');
        const list = pager && lists().findLast(l => l.longRange && l.compareDocumentPosition(pager) & Node.DOCUMENT_POSITION_FOLLOWING);
        if (list && scrollY > list.longRange[0]) requestAnimationFrame(() => scrollTo({ top: list.longRange[0], behavior: 'instant' }));
    }, true);

    let planned = 0;
    const plan = () => { planned ||= requestAnimationFrame(() => { planned = 0; fit(); }); };
    fit();
    addEventListener('resize', plan);
    document.fonts?.ready.then(plan);
    // Reiter, Hinweise, Filter und nachgeladene Zeilen ändern den Platz.
    new MutationObserver(plan).observe(main, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden', 'open', 'class'] });
    const sizes = new ResizeObserver(plan);
    sizes.observe(main);
    for (const c of main.children) sizes.observe(c);
})();
