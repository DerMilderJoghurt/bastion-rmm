// Lange Listen enden am unteren Rand des Fensters (ab 0.68.2): Die Seite selbst scrollt dann nicht mehr, nur die Liste.
// Gilt von selbst für jede .table-scroll im Seiteninhalt. Ausgenommen sind Dialoge und data-no-fit.
(() => {
    'use strict';
    const main = document.querySelector('main.content');
    if (!main) return;
    /** Bleibt je Liste weniger Platz, scrollt nur die Seite und die Listen zeigen alles. Zwei Scrollbereiche hintereinander gibt es so nie. */
    const Min = 180;
    const lists = () => [...main.querySelectorAll('.table-scroll:not([data-no-fit])')].filter(l => !l.closest('dialog') && l.offsetParent && l.offsetHeight);

    function fit() {
        const all = lists();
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
