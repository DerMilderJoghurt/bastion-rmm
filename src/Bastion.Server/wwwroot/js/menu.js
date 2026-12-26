// Rechtsklickmenü, überall gleich (bis 0.70.4 Teil von device-menu.js): bastionMenu(x, y, Titel, Blöcke, Auswahl) mit bastionMenu.item und bastionMenu.sub.
(() => {
    'use strict';
    const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ctx = el('div', 'ctx-menu');
    ctx.hidden = true;
    ctx.setAttribute('role', 'menu');
    const svg = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    /** Menüeintrag, icon ist ein Pfad für das Symbol. */
    const item = (act, icon, label, attrs = '', cls = '') => `<button type="button" class="menu-item ${cls}" data-ctx="${act}" ${attrs}>${svg(icon)}${esc(label)}</button>`;
    let pick = null;
    /** Rechtsklickmenü an der Stelle x, y. sections = Blöcke aus item(), dazwischen steht eine Linie. run(act) bekommt den gewählten Eintrag. */
    function show(x, y, title, sections, run) {
        if (!ctx.isConnected) document.body.append(ctx, fly);
        ctx.innerHTML = `<div class="ctx-title">${esc(title)}</div>` + sections.filter(Boolean).join('<div class="menu-sep"></div>');
        pick = run; shut();
        ctx.hidden = false;
        // Im Fenster halten.
        ctx.style.left = Math.max(4, Math.min(x, window.innerWidth - ctx.offsetWidth - 4)) + 'px';
        ctx.style.top = Math.max(4, Math.min(y, window.innerHeight - ctx.offsetHeight - 4)) + 'px';
        ctx.querySelector('.menu-item:not([disabled])')?.focus();
    }
    // Untermenü: klappt beim Darüberfahren, per Klick oder mit der Pfeiltaste nach rechts daneben auf.
    const fly = el('div', 'ctx-menu ctx-fly');
    fly.hidden = true; fly.setAttribute('role', 'menu');
    let owner = null, flyTimer = 0;
    const sub = (icon, label, items, attrs = '') => `<button type="button" class="menu-item has-sub" aria-haspopup="true" data-sub="${esc(items)}" ${attrs}>${svg(icon)}<span>${esc(label)}</span><span class="sub-arrow" aria-hidden="true">▸</span></button>`;
    const shut = () => { fly.hidden = true; owner?.classList.remove('open'); owner = null; };
    function unfold(b, focus) {
        if (owner !== b) {
            shut(); owner = b; b.classList.add('open');
            fly.innerHTML = b.dataset.sub; fly.hidden = false;
            const r = b.getBoundingClientRect(), right = r.right + 2;
            fly.style.left = Math.max(4, right + fly.offsetWidth > window.innerWidth - 4 ? r.left - fly.offsetWidth - 2 : right) + 'px';
            fly.style.top = Math.max(4, Math.min(r.top - 6, window.innerHeight - fly.offsetHeight - 4)) + 'px';
        }
        if (focus) fly.querySelector('.menu-item:not([disabled])')?.focus();
    }
    ctx.addEventListener('mouseover', e => {
        const b = e.target.closest('.menu-item'); if (!b) return;
        clearTimeout(flyTimer);
        // Kurz warten, sonst klappt das Untermenü auf dem schrägen Weg dorthin wieder zu.
        flyTimer = setTimeout(() => b.dataset.sub && !b.disabled ? unfold(b) : shut(), 140);
    });
    fly.addEventListener('mouseover', () => clearTimeout(flyTimer));
    /** Für attrs: Eintrag gesperrt, mit dem Grund als Hinweis. */
    const off = why => why ? `disabled data-tip="${esc(bastionSay(why))}"` : '';
    window.bastionMenu = Object.assign(show, { item, sub, off });

    const closeMenu = () => { ctx.hidden = true; clearTimeout(flyTimer); shut(); };
    const clicked = e => {
        const more = e.target.closest('[data-sub]');
        if (more && !more.disabled) { unfold(more, e.detail === 0); return; }
        const b = e.target.closest('[data-ctx]');
        if (!b || b.disabled) return;
        closeMenu();
        pick(b.dataset.ctx);
    };
    ctx.addEventListener('click', clicked); fly.addEventListener('click', clicked);
    document.addEventListener('mousedown', e => { if (!ctx.hidden && !ctx.contains(e.target) && !fly.contains(e.target)) closeMenu(); });
    document.addEventListener('keydown', e => {
        if (ctx.hidden) return;
        const inFly = fly.contains(document.activeElement);
        if (e.key === 'Escape') closeMenu();
        else if (e.key === 'ArrowRight' && document.activeElement?.dataset?.sub) { e.preventDefault(); unfold(document.activeElement, true); }
        else if (e.key === 'ArrowLeft' && inFly) { e.preventDefault(); const b = owner; shut(); b?.focus(); }
        else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const items = [...(inFly ? fly : ctx).querySelectorAll('.menu-item:not([disabled])')];
            const i = items.indexOf(document.activeElement);
            items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]?.focus();
        }
    });
    window.addEventListener('scroll', closeMenu, true);
    window.addEventListener('blur', closeMenu);
})();
