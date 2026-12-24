// Reihenfolge einer senkrechten Liste mit der Maus oder dem Finger ändern (ab 0.70.2). Die gegriffene Zeile folgt dem Zeiger, die anderen rutschen zur Seite,
// an der Zielstelle bleibt eine Lücke. Umgehängt wird erst beim Loslassen, Esc bricht ab.
(() => {
    'use strict';
    /**
     * start = pointerdown am Griff, item = Zeile, items = alle verschiebbaren Zeilen in ihrer Reihenfolge, scroll = Kasten mit dem Bildlauf.
     * done(moved) kommt immer genau einmal; nach moved = true steht die Zeile schon an der neuen Stelle.
     */
    window.bastionSortDrag = ({ start, item, items, scroll, done }) => {
        const from = items.indexOf(item), grip = start.target;
        if (from < 0 || start.button) return;
        start.preventDefault();
        try { grip.setPointerCapture(start.pointerId); } catch { }
        const top = scroll?.scrollTop ?? 0, tops = items.map(i => i.getBoundingClientRect().top), own = item.getBoundingClientRect().height;
        const bottoms = items.map((i, n) => tops[n] + i.getBoundingClientRect().height), gap = items.length > 1 ? Math.max(0, tops[1] - bottoms[0]) : 0;
        const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
        let y = start.clientY, to = from, frame = 0, over = false;
        item.classList.add('sort-item'); item.parentElement.classList.add('sort-active');
        /** Oberkante der Zeile, wenn sie an Stelle n landet. */
        const landing = n => n > from ? bottoms[n] - own : tops[n];
        function step() {
            const r = scroll?.getBoundingClientRect();
            if (r) { if (y < r.top + 32) scroll.scrollTop -= 9; else if (y > r.bottom - 32) scroll.scrollTop += 9; }
            // Nicht über die Liste hinaus: Darüber und darunter gibt es kein Ziel.
            const at = Math.min(Math.max(tops[from] + y - start.clientY + (scroll?.scrollTop ?? 0) - top, tops[0]), bottoms.at(-1) - own);
            to = from;
            // Platz macht eine Zeile, sobald die gezogene ihre Mitte erreicht. So sind auch der erste und der letzte Platz erreichbar.
            while (to > 0 && at < (tops[to - 1] + bottoms[to - 1]) / 2) to--;
            while (to < items.length - 1 && at + own > (tops[to + 1] + bottoms[to + 1]) / 2) to++;
            item.style.transform = `translateY(${at - tops[from]}px)`;
            items.forEach((other, n) => {
                if (other === item) return;
                const shift = n > from && n <= to ? -own - gap : n < from && n >= to ? own + gap : 0;
                other.style.transform = shift ? `translateY(${shift}px)` : '';
            });
            frame = requestAnimationFrame(step);
        }
        const move = e => { y = e.clientY; };
        const key = e => { if (e.key !== 'Escape') return; e.preventDefault(); e.stopImmediatePropagation(); end(false); };
        const drop = () => end(true), stop = () => end(false);
        function end(keep) {
            if (over) return;
            over = true;
            cancelAnimationFrame(frame);
            for (const [kind, fn] of [['pointermove', move], ['pointerup', drop], ['pointercancel', stop], ['lostpointercapture', stop]]) grip.removeEventListener(kind, fn);
            document.removeEventListener('keydown', key, true);
            if (!keep) to = from;
            // Die Zeile gleitet in die Lücke, dann steht alles ohne Versatz an seinem Platz.
            item.classList.add('sort-settle');
            item.style.transform = to === from ? '' : `translateY(${landing(to) - tops[from]}px)`;
            if (to === from) for (const i of items) if (i !== item) i.style.transform = '';
            setTimeout(() => {
                item.parentElement?.classList.remove('sort-active');
                for (const i of items) i.style.transform = '';
                item.classList.remove('sort-item', 'sort-settle');
                if (to > from) items[to].after(item); else if (to < from) items[to].before(item);
                done(to !== from);
            }, calm ? 0 : 140);
        }
        for (const [kind, fn] of [['pointermove', move], ['pointerup', drop], ['pointercancel', stop], ['lostpointercapture', stop]]) grip.addEventListener(kind, fn);
        document.addEventListener('keydown', key, true);
        frame = requestAnimationFrame(step);
    };
})();
