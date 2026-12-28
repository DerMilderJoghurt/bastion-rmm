// Reiterleiste bei Geräten und Kunden (ab 0.98.0, je Benutzer unter „Mein Konto“ → „Alle Reiter anzeigen“).
//   data-tab-row="all"   Alle Reiter. Passen sie nicht in eine Zeile, brechen sie um (site.css). Am Handy bleibt es bei einer Zeile, die sich schieben lässt, dafür kommen Pfeile an den Rand (_TabArrows am Ende).
//   data-tab-row="more"  So viele Reiter, wie passen, der offene immer. Der Rest steht als Link unter „Mehr“ (_TabMore am Ende).
(() => {
    'use strict';
    for (const nav of document.querySelectorAll('[data-tab-row="all"]')) {
        const back = nav.querySelector('.tab-arrow.back'), next = nav.querySelector('.tab-arrow.next');
        nav.prepend(back);
        const arrows = () => { back.hidden = nav.scrollLeft < 2; next.hidden = nav.scrollLeft + nav.clientWidth > nav.scrollWidth - 2; };
        // Der offene Reiter steht in der Mitte, damit seine Nachbarn mit zu sehen sind.
        const show = () => { const open = nav.querySelector(':scope > a.active'); if (open) nav.scrollLeft += open.getBoundingClientRect().left - nav.getBoundingClientRect().left - (nav.clientWidth - open.offsetWidth) / 2; arrows(); };
        for (const [arrow, way] of [[back, -1], [next, 1]]) arrow.firstElementChild.addEventListener('click', () => nav.scrollBy({ left: way * nav.clientWidth * .7, behavior: 'smooth' }));
        nav.addEventListener('scroll', arrows, { passive: true });
        let width = 0;
        new ResizeObserver(() => { if (nav.clientWidth !== width) { width = nav.clientWidth; show(); } }).observe(nav);
        show();
        document.fonts?.ready.then(show);
        document.addEventListener('bastion:fresh', arrows);
        document.addEventListener('bastion:checks', () => setTimeout(arrows));
    }
    for (const nav of document.querySelectorAll('[data-tab-row="more"]')) {
        const more = nav.querySelector('.tab-more'), list = more.querySelector('.menu-list'), number = more.querySelector('em'), dot = more.querySelector('.tab-dot');
        const tabs = () => [...nav.querySelectorAll(':scope > a')];
        function fit() {
            const all = tabs();
            for (const a of all) a.classList.remove('over');
            more.hidden = false; number.textContent = String(all.length);
            const style = getComputedStyle(nav), gap = parseFloat(style.columnGap) || 0;
            const room = nav.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight), wide = all.map(a => a.getBoundingClientRect().width + gap);
            let left = room + gap - wide.reduce((sum, w) => sum + w, 0);
            if (left >= 0) { more.hidden = true; more.open = false; list.replaceChildren(); return; }
            left = room - more.getBoundingClientRect().width;
            const open = all.findIndex(a => a.classList.contains('active'));
            if (open >= 0) left -= wide[open];
            let full = false;
            const over = all.filter((a, i) => { if (i === open) return false; full ||= wide[i] > left; if (!full) left -= wide[i]; return full; });
            for (const a of over) a.classList.add('over');
            number.textContent = String(over.length);
            // Ein offenes Menü bleibt, wie es ist.
            if (more.open) return;
            list.replaceChildren(...over.map(a => { const c = a.cloneNode(true); c.className = 'menu-item'; c.removeAttribute('data-tab-link'); return c; }));
            // Ein Punkt an einem versteckten Reiter soll trotzdem auffallen.
            const signs = over.flatMap(a => [...a.querySelectorAll('.tab-dot:not([hidden])')]);
            dot.hidden = signs.length === 0;
            dot.className = `tab-dot ${signs.some(s => s.classList.contains('bad')) ? 'bad' : signs.length ? 'warn' : ''}`;
        }
        let width = 0;
        new ResizeObserver(() => { if (nav.clientWidth !== width) { width = nav.clientWidth; fit(); } }).observe(nav);
        fit();
        document.fonts?.ready.then(fit);
        document.addEventListener('bastion:fresh', fit);
        document.addEventListener('bastion:checks', () => setTimeout(fit));
    }
})();
