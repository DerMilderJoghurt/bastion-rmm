// Rechtsklickmenü, überall gleich (bis 0.70.4 Teil von device-menu.js): bastionMenu(x, y, Titel, Blöcke, Auswahl) mit bastionMenu.item und bastionMenu.sub.
(() => {
    'use strict';
    const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ctx = el('div', 'ctx-menu');
    ctx.hidden = true;
    ctx.setAttribute('role', 'menu');
    const svg = d => d.startsWith('<') ? d : `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    /** Menüeintrag, icon ist ein Pfad für das Symbol oder ein fertiges <svg>. */
    const item = (act, icon, label, attrs = '', cls = '') => `<button type="button" class="menu-item ${cls}" data-ctx="${act}" ${attrs}>${svg(icon)}${esc(label)}</button>`;
    let pick = null;
    // Rechtsklick auf einen Link: Das Menü des Browsers fehlt dann, deshalb bietet jedes Menü den neuen Tab selbst an (ab 0.106.0).
    const TabText = 'In neuem Tab öffnen', TabIcon = 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5';
    let link = null;
    window.addEventListener('contextmenu', e => { link = e.target.closest?.('a[href]') ?? null; setTimeout(() => { link = null; }); }, true);
    /** Rechtsklickmenü an der Stelle x, y. sections = Blöcke aus item(), dazwischen steht eine Linie. run(act) bekommt den gewählten Eintrag. */
    function show(x, y, title, sections, run) {
        // Ein offenes Fenster (dialog) liegt über allem anderen, das Menü muss deshalb hinein.
        const home = [...document.querySelectorAll('dialog:modal')].at(-1) ?? document.body;
        if (ctx.parentNode !== home) home.append(ctx, fly);
        const to = link && /^https?:/.test(link.href) && !(link.matches('td.host a, a[data-row-link], a.topo-name') && sections.some(s => s && s.includes(TabText))) ? link.href : null;
        if (to) sections = [...sections, item('open-link', TabIcon, sections.some(s => s && s.includes(TabText)) ? 'Link in neuem Tab öffnen' : TabText)];
        ctx.innerHTML = `<div class="ctx-title">${esc(title)}</div>` + sections.filter(Boolean).join('<div class="menu-sep"></div>');
        pick = to ? act => act === 'open-link' ? window.open(to, '_blank', 'noopener') : run(act) : run; shut();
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
        if (e.key === 'Escape') { e.preventDefault(); closeMenu(); }
        else if (e.key === 'ArrowRight' && document.activeElement?.dataset?.sub) { e.preventDefault(); unfold(document.activeElement, true); }
        else if (e.key === 'ArrowLeft' && inFly) { e.preventDefault(); const b = owner; shut(); b?.focus(); }
        else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const items = [...(inFly ? fly : ctx).querySelectorAll('.menu-item:not([disabled])')];
            const i = items.indexOf(document.activeElement);
            items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]?.focus();
        }
    });
    // Zu geht es nur, wenn jemand selbst scrollt. Wird die Seite im Hintergrund aktualisiert, bleibt es offen, auch wenn sich dabei etwas verschiebt (ab 0.98.0).
    let turned = 0;
    for (const type of ['wheel', 'touchmove']) window.addEventListener(type, () => { turned = Date.now(); }, { capture: true, passive: true });
    window.addEventListener('scroll', () => { if (Date.now() - turned < 1000) closeMenu(); }, true);
    window.addEventListener('blur', closeMenu);
})();

// Untermenüs in den Menüs der Seiten (ab 0.98.0). Aufbau: .menu-sub mit einem Knopf data-menu-sub und der Liste .menu-sub-list, die Einträge sind ganz gewöhnliche.
// Neben dem Menü ist auf dem Handy kein Platz, dort klappt die Liste darunter auf (site.css).
(() => {
    'use strict';
    const narrow = matchMedia('(max-width: 720px)');
    let open = null, timer = 0;
    const listOf = b => b.parentElement.querySelector('.menu-sub-list'), usable = '.menu-item:not([disabled]):not(.disabled)';
    function shut() {
        clearTimeout(timer);
        if (!open) return;
        open.setAttribute('aria-expanded', 'false'); open.classList.remove('open');
        const list = listOf(open);
        list?.classList.remove('open'); list?.removeAttribute('style');
        open = null;
    }
    function unfold(b, focus) {
        if (open !== b) {
            shut(); open = b;
            const list = listOf(b);
            b.classList.add('open'); b.setAttribute('aria-expanded', 'true'); list.classList.add('open');
            if (!narrow.matches) {
                const r = b.getBoundingClientRect(), w = list.offsetWidth, h = list.offsetHeight, right = r.right + 8;
                list.style.left = `${Math.max(4, right + w > innerWidth - 4 ? r.left - w - 8 : right)}px`;
                list.style.top = `${Math.max(4, Math.min(r.top - 6, innerHeight - h - 4))}px`;
            }
        }
        if (focus) listOf(b).querySelector(usable)?.focus();
    }
    document.addEventListener('mouseover', e => {
        const menu = e.target.closest?.('details.menu[open]');
        if (!menu || narrow.matches || !menu.querySelector('[data-menu-sub]')) return;
        clearTimeout(timer);
        if (e.target.closest('.menu-sub-list')) return;
        const item = e.target.closest('.menu-item');
        // Kurz warten, sonst klappt das Untermenü auf dem schrägen Weg dorthin wieder zu.
        if (item) timer = setTimeout(() => item.matches('[data-menu-sub]') ? unfold(item) : shut(), 140);
    });
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-menu-sub]');
        if (b) { clearTimeout(timer); if (open === b && narrow.matches) shut(); else unfold(b, e.detail === 0); }
        else if (open && !e.target.closest?.('.menu-sub-list')) shut();
    });
    // Geht das Menü zu, geht auch sein Untermenü zu.
    // Ein Menü, dessen Knopf am Rand steht (am Handy oft), rückt so weit, dass es ganz im Fenster bleibt.
    document.addEventListener('toggle', e => {
        const list = e.target.matches?.('details.menu') && e.target.open && e.target.querySelector(':scope > .menu-list');
        if (!list) return;
        list.style.marginLeft = list.style.marginRight = '';
        const box = list.getBoundingClientRect(), wide = document.documentElement.clientWidth;
        const by = box.left < 8 ? 8 - box.left : box.right > wide - 8 ? Math.max(8 - box.left, wide - 8 - box.right) : 0;
        if (by) { list.style.marginLeft = `${Math.round(by)}px`; list.style.marginRight = `${-Math.round(by)}px`; }
    }, true);
    document.addEventListener('toggle', e => { if (open && e.target.matches?.('details.menu') && !e.target.open && e.target.contains(open)) shut(); }, true);
    document.addEventListener('scroll', e => { if (open && !narrow.matches && !listOf(open)?.contains(e.target)) shut(); }, true);
    addEventListener('resize', shut);
    document.addEventListener('keydown', e => {
        const at = document.activeElement, menu = at?.closest?.('details.menu[open]');
        if (!menu?.querySelector('[data-menu-sub]')) return;
        const list = at.closest('.menu-sub-list.open');
        if (e.key === 'ArrowRight' && at.matches('[data-menu-sub]')) { e.preventDefault(); unfold(at, true); }
        else if ((e.key === 'ArrowLeft' || e.key === 'Escape') && list && open) { e.preventDefault(); e.stopPropagation(); const b = open; shut(); b.focus(); }
        else if (e.key === 'Escape') { menu.open = false; menu.querySelector('summary').focus(); }
        else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const items = [...(list || menu).querySelectorAll(usable)].filter(i => i.offsetParent && (list || !i.closest('.menu-sub-list.open')));
            const i = items.indexOf(at), step = e.key === 'ArrowDown' ? 1 : -1;
            items[i < 0 ? 0 : (i + step + items.length) % items.length]?.focus();
        }
    }, true);
})();
