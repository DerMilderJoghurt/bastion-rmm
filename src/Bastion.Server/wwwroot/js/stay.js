// Nach dem Absenden an derselben Stelle bleiben (ab 0.113.0).
//   <form method="post" data-stay>   läuft im Hintergrund, nur was sich geändert hat, wird neu gezeichnet. Für kleine Änderungen wie Tags
// Alle übrigen Formulare laden die Seite wie bisher neu und stehen danach wieder dort, wo sie waren.
// Beides kommt nach ask.js an die Reihe: Eine Rückfrage ist dann schon beantwortet.
(() => {
    'use strict';
    const Key = 'bastion.stay', MaxAge = 20000;
    async function send(form, submitter) {
        if (form.dataset.sending) return;
        form.dataset.sending = '1';
        const data = new FormData(form, submitter), field = form.querySelector('input:not([type=hidden])');
        try {
            const r = await fetch(form.action, { method: 'POST', body: data });
            if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            const page = new DOMParser().parseFromString(await r.text(), 'text/html');
            // Abgemeldet oder die Seite gibt es nicht mehr.
            if (!page.querySelector('main.content') || new URL(r.url).pathname !== location.pathname) { location.reload(); return; }
            if (field) field.value = '';
            const said = page.querySelector('[data-toast]');
            if (said) window.bastionToast(said.textContent.trim(), said.dataset.toast === 'error' ? 'error' : 'ok');
            window.bastionFresh.apply(page);
            field?.isConnected && field.focus({ preventScroll: true });
        } catch (x) { window.bastionToast(x instanceof TypeError ? 'Der Server antwortet nicht.' : x.message, 'error', 8000); }
        finally { delete form.dataset.sending; }
    }
    window.addEventListener('submit', e => {
        const form = e.target;
        if (e.defaultPrevented || !(form instanceof HTMLFormElement) || form.method !== 'post') return;
        if (form.matches('[data-stay]')) { e.preventDefault(); send(form, e.submitter); return; }
        if (form.target && form.target !== '_self') return;
        try { sessionStorage.setItem(Key, JSON.stringify({ path: location.pathname, y: Math.round(scrollY), at: Date.now() })); } catch { }
    });
    let was = null;
    try { was = JSON.parse(sessionStorage.getItem(Key)); sessionStorage.removeItem(Key); } catch { }
    if (!was?.y || was.path !== location.pathname || location.hash || Date.now() - was.at > MaxAge) return;
    // Steht oben ein Fehler, soll man ihn sehen.
    const back = () => { if (!document.querySelector('main .error:not([hidden]):not(:empty), main .notice.error')) scrollTo({ top: was.y, behavior: 'instant' }); };
    let moved = false;
    for (const type of ['wheel', 'touchstart', 'keydown', 'pointerdown']) addEventListener(type, () => { moved = true; }, { once: true, passive: true });
    back();
    // Manche Seiten sind erst dann so lang wie vorher, wenn ihre Skripte gelaufen sind.
    addEventListener('load', () => { if (!moved && Math.abs(scrollY - was.y) > 2) back(); });
})();
