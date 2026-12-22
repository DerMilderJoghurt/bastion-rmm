// Bastion RMM – Hinweise beim Darüberfahren für Elemente mit data-tip.
// Erste Zeile fett, weitere Zeilen normal (Zeilen mit \n getrennt). Folgt der Maus waagerecht.
(() => {
    'use strict';
    const tip = document.createElement('div');
    tip.className = 'tip';
    tip.setAttribute('role', 'tooltip');
    tip.hidden = true;
    let target = null;

    function show(el, x) {
        const lines = (el.dataset.tip || '').split('\n');
        if (!lines[0]) return;
        // Im modalen Dialog (oberste Ebene) muss der Hinweis im Dialog liegen, sonst ist er verdeckt.
        const host = el.closest('dialog[open]') || document.body;
        if (tip.parentElement !== host) host.append(tip);
        const head = document.createElement('strong');
        head.textContent = lines[0];
        tip.replaceChildren(head, ...lines.slice(1).map(l => Object.assign(document.createElement('span'), { textContent: l })));
        tip.classList.toggle('multi', lines.length > 1);
        tip.hidden = false;
        target = el;
        place(x);
    }
    function place(x) {
        if (!target) return;
        const r = target.getBoundingClientRect();
        const w = tip.offsetWidth, h = tip.offsetHeight;
        const cx = Math.max(r.left, Math.min(r.right, x ?? (r.left + r.width / 2)));
        const left = Math.max(6, Math.min(window.innerWidth - w - 6, cx - w / 2));
        let top = r.top - h - 8;
        tip.classList.toggle('below', top < 4);
        if (top < 4) top = r.bottom + 8;
        tip.style.left = `${left}px`;
        tip.style.top = `${top}px`;
        tip.style.setProperty('--arrow', `${Math.max(10, Math.min(w - 10, cx - left))}px`);
    }
    function hide() { tip.hidden = true; target = null; }

    document.addEventListener('pointerover', ev => {
        const el = ev.target.closest?.('[data-tip]');
        if (el && el !== target) show(el, ev.clientX);
        else if (!el && target) hide();
    });
    document.addEventListener('pointermove', ev => { if (target) place(ev.clientX); });
    document.addEventListener('focusin', ev => { const el = ev.target.closest?.('[data-tip]'); if (el) show(el); });
    document.addEventListener('focusout', hide);
    document.addEventListener('scroll', hide, true);
    document.addEventListener('pointerdown', hide);
})();

// Einklappbare Karten (data-collapse="<name>"); der Zustand bleibt im Browser gespeichert.
(() => {
    document.querySelectorAll('[data-collapse]').forEach(card => {
        const key = 'bastion.collapse.' + card.dataset.collapse;
        const btn = card.querySelector('[data-collapse-toggle]');
        if (!btn) return;
        const apply = collapsed => {
            card.classList.toggle('collapsed', collapsed);
            btn.setAttribute('aria-expanded', String(!collapsed));
            const label = collapsed ? 'Ausklappen' : 'Einklappen';
            btn.dataset.tip = label; btn.setAttribute('aria-label', label);
        };
        apply(localStorage.getItem(key) === '1');
        btn.addEventListener('click', () => {
            const collapsed = !card.classList.contains('collapsed');
            localStorage.setItem(key, collapsed ? '1' : '0');
            apply(collapsed);
        });
    });
})();
