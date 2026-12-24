// Über einer Leiste oder einem Dialog bewegt das Mausrad nur, was darin steht, nie die Seite dahinter (ab 0.70.1).
// overscroll-behavior allein reicht nicht: Es wirkt nur, wenn der Bereich überhaupt etwas zu scrollen hat.
(() => {
    'use strict';
    const Boxes = '.chatd, dialog[open], .files-context, div.col-filter[data-col-filter], .ctx-menu';
    const moves = (n, dx, dy) => {
        const s = getComputedStyle(n), can = v => v === 'auto' || v === 'scroll';
        return dy && can(s.overflowY) && (dy < 0 ? n.scrollTop > 0 : n.scrollTop + n.clientHeight < n.scrollHeight - 1)
            || dx && can(s.overflowX) && (dx < 0 ? n.scrollLeft > 0 : n.scrollLeft + n.clientWidth < n.scrollWidth - 1);
    };
    const hold = (e, dx, dy) => {
        const box = e.target.closest?.(Boxes);
        if (!box || !e.cancelable) return;
        for (let n = e.target; n; n = n.parentElement) { if (moves(n, dx, dy)) return; if (n === box) break; }
        e.preventDefault();
    };
    document.addEventListener('wheel', e => { if (!e.ctrlKey) hold(e, e.shiftKey ? e.deltaY || e.deltaX : e.deltaX, e.shiftKey ? 0 : e.deltaY); }, { passive: false });
    let x = 0, y = 0;
    document.addEventListener('touchstart', e => { [x, y] = [e.touches[0].clientX, e.touches[0].clientY]; }, { passive: true });
    document.addEventListener('touchmove', e => {
        if (e.touches.length !== 1) return;
        const dx = x - e.touches[0].clientX, dy = y - e.touches[0].clientY;
        if (dx || dy) hold(e, Math.abs(dx) > Math.abs(dy) ? dx : 0, Math.abs(dy) >= Math.abs(dx) ? dy : 0);
    }, { passive: false });
})();
