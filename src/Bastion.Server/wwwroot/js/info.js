// Erklärung hinter einem „i“ (ab 0.97.2): <span class="explain">Text, auch mit Links</span>. Der Text steht auf der Seite, hier kommen nur Knopf und Kasten dazu.
(() => {
    'use strict';
    const Icon = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v5M12 8h.01" /></svg>';
    let pop = null, owner = null;
    function close() {
        pop?.remove(); pop = null;
        owner?.setAttribute('aria-expanded', 'false'); owner = null;
    }
    function open(button, text) {
        close();
        owner = button; button.setAttribute('aria-expanded', 'true');
        pop = document.createElement('div');
        pop.className = 'info-pop'; pop.setAttribute('popover', 'manual'); pop.setAttribute('role', 'note');
        pop.append(...[...text.childNodes].map(n => n.cloneNode(true)));
        // In einem Fenster ist alles außerhalb gesperrt, deshalb gehört der Kasten mit hinein.
        (button.closest('dialog') || document.body).append(pop);
        pop.showPopover();
        const at = button.getBoundingClientRect(), w = pop.offsetWidth, h = pop.offsetHeight;
        const beside = at.right + 6 + w <= innerWidth - 12;
        pop.style.left = `${Math.max(12, beside ? at.right + 6 : Math.min(at.left, innerWidth - w - 12))}px`;
        pop.style.top = `${Math.max(12, Math.min(beside ? at.top - 8 : at.bottom + 6, innerHeight - h - 12))}px`;
    }
    function enhance(text) {
        if (text.dataset.ready) return;
        text.dataset.ready = '1';
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'info-dot'; b.innerHTML = Icon;
        b.setAttribute('aria-label', 'Erklärung'); b.setAttribute('aria-expanded', 'false');
        b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); if (owner === b) close(); else open(b, text); });
        text.before(b);
    }
    const scan = root => { if (root.matches?.('.explain')) enhance(root); root.querySelectorAll?.('.explain').forEach(enhance); };
    scan(document);
    new MutationObserver(list => {
        for (const m of list) for (const n of m.addedNodes) if (n.nodeType === 1) scan(n);
        if (owner && !owner.isConnected) close();
    }).observe(document.body, { childList: true, subtree: true });
    document.addEventListener('pointerdown', e => { if (pop && !pop.contains(e.target) && !owner.contains(e.target)) close(); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && pop) { e.preventDefault(); e.stopPropagation(); const b = owner; close(); b.focus(); } }, true);
    addEventListener('scroll', e => { if (pop && !pop.contains(e.target)) close(); }, true);
    addEventListener('resize', close);
})();
