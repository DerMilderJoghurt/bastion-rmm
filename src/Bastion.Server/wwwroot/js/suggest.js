// Bastion RMM – Vorschläge unter einem freien Textfeld (ab 0.71.0). Das Feld bleibt frei, ein Klick auf einen Vorschlag ruft pick(value) auf.
//   bastionSuggest(input, { items: suchtext => [{ label, hint, value }], pick(value) })
(() => {
    'use strict';
    const { el } = window.bastionDom;
    window.bastionSuggest = (input, { items, pick }) => {
        const menu = el('div', 'asg-suggest'), wrap = el('span', 'suggest-box');
        let shown = [], active = -1;
        menu.setAttribute('role', 'listbox'); menu.popover = 'manual';
        queueMicrotask(() => { if (input.parentElement && !wrap.isConnected) { input.before(wrap); wrap.append(input, menu); } });
        const isOpen = () => menu.matches(':popover-open');
        function draw() {
            shown = items(input.value.trim().toLocaleLowerCase('de')).slice(0, 60);
            if (!shown.length) { close(); return; }
            active = Math.min(active, shown.length - 1);
            menu.replaceChildren(...shown.map((s, i) => { const b = el('button', i === active ? 'active' : null, s.label, s.hint && el('small', null, s.hint)); b.type = 'button'; b.tabIndex = -1; b.setAttribute('role', 'option'); b.addEventListener('click', () => choose(i)); return b; }));
            if (!isOpen()) { menu.showPopover(); addEventListener('scroll', moved, true); addEventListener('resize', close); }
            place();
        }
        function place() {
            const r = input.getBoundingClientRect(), h = menu.offsetHeight;
            menu.style.minWidth = r.width + 'px'; menu.style.left = r.left + 'px';
            menu.style.top = (r.bottom + h + 8 <= innerHeight || r.top < h ? r.bottom + 4 : r.top - h - 4) + 'px';
        }
        const moved = e => { if (e.target !== menu) input.isConnected ? place() : close(); };
        function close() { if (isOpen()) menu.hidePopover(); active = -1; removeEventListener('scroll', moved, true); removeEventListener('resize', close); }
        function choose(i) { const s = shown[i]; close(); input.value = ''; if (s) pick(s.value); }
        // Nur Klick, Pfeil nach unten und Tippen öffnen, der Fokus allein nicht.
        input.addEventListener('click', () => isOpen() ? close() : draw());
        input.addEventListener('input', () => { active = input.value.trim() ? 0 : -1; draw(); });
        input.addEventListener('blur', () => setTimeout(() => { if (document.activeElement !== input) close(); }, 150));
        menu.addEventListener('mousedown', e => e.preventDefault());
        input.addEventListener('keydown', e => {
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); if (!isOpen()) { active = 0; draw(); return; } active = (active + (e.key === 'ArrowDown' ? 1 : -1) + shown.length) % shown.length; draw(); menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' }); }
            else if (e.key === 'Enter') { e.preventDefault(); if (isOpen() && active >= 0) choose(active); }
            else if (e.key === 'Escape' && isOpen()) { e.preventDefault(); e.stopPropagation(); close(); }
        });
    };
})();
