// Was der angemeldete Benutzer nicht darf (ab 0.107.0). Die Liste kommt aus RightsView, geprüft wird immer auf dem Server.
//   data-need="Recht"      Element verschwindet, wenn das Recht fehlt, auch in HTML, das ein Skript erst später zeichnet
//   data-link-need="Recht" Link in einem Satz wird zu gewöhnlichem Text, wenn das Recht fehlt
//   data-lock="Recht"      Feld oder Schalter bleibt zu sehen, ist aber gesperrt
//   bastionMay('Recht')    dasselbe für Skripte
//   bastionNeed('Recht', e) schreibt data-need an ein Element und gibt es zurück
//   bastionGone(e)         gehört das Element zu etwas, das hier verborgen ist? Für Menüs, die Knöpfe einer Zeile sammeln
//   bastionDenied()        Meldung zur letzten Ablehnung mit dem Namen des Rechts
(() => {
    'use strict';
    const missing = new Set([...(document.getElementById('rights')?.textContent ?? '').matchAll(/~="([^"]+)"/g)].map(m => m[1]));
    window.bastionMay = (...rights) => rights.every(r => !missing.has(r));
    window.bastionNeed = (right, element) => { element.dataset.need = [element.dataset.need, right].filter(Boolean).join(' '); return element; };
    const needs = e => !window.bastionMay(...e.dataset.need.split(' '));
    window.bastionGone = e => { for (let n = e.closest('[data-need]'); n; n = n.parentElement?.closest('[data-need]')) if (needs(n)) return true; return false; };

    let denied = '';
    window.bastionDenied = () => denied || 'Dafür fehlt dir das Recht.';
    const send = window.fetch;
    window.fetch = async (...args) => {
        const r = await send(...args);
        if (r.status === 403) denied = decodeURIComponent(r.headers.get('X-Bastion-Denied') || '');
        return r;
    };

    // Ein Menü, in dem nichts übrig bleibt, verschwindet ganz. Untermenüs zählen ihre Einträge (site.css), deshalb fliegen verborgene dort heraus.
    const tidy = () => {
        const left = list => [...list.querySelectorAll('.menu-item:not(.has-sub)')].some(i => !i.hidden && !i.closest('[hidden]') && !window.bastionGone(i));
        for (const list of document.querySelectorAll('.menu-sub-list')) {
            for (const e of [...list.children]) if (e.matches('.menu-item') ? e.hidden || window.bastionGone(e) : !left(e)) e.remove();
            if (!list.children.length) list.parentElement.hidden = true;
        }
        for (const list of document.querySelectorAll('details.menu > .menu-list')) if (list.querySelector('[data-need]') && !left(list)) list.parentElement.hidden = true;
    };
    if (missing.size) document.addEventListener('DOMContentLoaded', () => setTimeout(tidy));

    // Seiten, die alles auf einmal speichern: Formulare, deren Handler gesperrt ist, sind nur zum Ansehen.
    const closed = (document.documentElement.dataset.readOnly || '').toLowerCase().split(' ').filter(Boolean);
    if (!closed.length && !missing.size) return;
    const blocked = name => closed.includes(name.toLowerCase()) || closed.includes('*') && !closed.includes('+' + name.toLowerCase());
    const handlerOf = e => new URL(e.getAttribute('formaction') || e.form?.getAttribute('action') || e.getAttribute('action') || location.href, location.href).searchParams.get('handler') || '-';
    const lock = form => {
        if (form.dataset.locked || (form.getAttribute('method') || '').toLowerCase() !== 'post' || new URL(form.getAttribute('action') || location.href, location.href).pathname !== location.pathname) return;
        const sends = [...form.elements].filter(e => e.matches('button[type="submit"], button:not([type]), input[type="submit"]')), name = handlerOf(form);
        const open = blocked(name) ? sends.filter(b => b.hasAttribute('formaction') && !blocked(handlerOf(b))) : sends.filter(b => !b.hasAttribute('formaction') || !blocked(handlerOf(b)));
        for (const b of sends) if (!open.includes(b)) b.hidden = true;
        if (!blocked(name)) return;
        form.dataset.locked = '1';
        for (const e of form.elements) if (!open.includes(e) && e.type !== 'hidden') e.disabled = true;
    };
    const off = e => { if (!window.bastionMay(...e.dataset.lock.split(' '))) e.disabled = true; };
    const plain = a => { if (!window.bastionMay(...a.dataset.linkNeed.split(' '))) a.replaceWith(...a.childNodes); };
    const all = root => {
        if (closed.length) { if (root.matches?.('form')) lock(root); root.querySelectorAll?.('form').forEach(lock); }
        if (root.matches?.('[data-lock]')) off(root);
        root.querySelectorAll?.('[data-lock]').forEach(off);
        if (root.matches?.('[data-link-need]')) plain(root);
        root.querySelectorAll?.('[data-link-need]').forEach(plain);
    };
    new MutationObserver(list => { for (const m of list) for (const n of m.addedNodes) if (n.nodeType === 1) all(n); }).observe(document.documentElement, { childList: true, subtree: true });
    document.addEventListener('DOMContentLoaded', () => all(document));
    // Was ein Skript selbst abschickt, kommt hier nicht vorbei. Das sagt dann der Server.
})();
