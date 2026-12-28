// Kleiner Knopf zum Live-Abfragen an einzelnen Karten der Geräteseite (ab 0.80.0). Fragt nur die Daten dieser Karte ab und tauscht danach nur sie aus.
(() => {
    'use strict';
    const cards = name => document.querySelector(`[data-live-card="${name}"]`);

    async function refresh(button) {
        const name = button.dataset.liveSection, card = button.closest('[data-live-card]');
        if (button.disabled) return;
        button.disabled = true;
        card.classList.add('live-busy');
        card.setAttribute('aria-busy', 'true');
        let r;
        try {
            const res = await fetch(`${location.pathname}?handler=LiveSection`, { method: 'POST', headers: { RequestVerificationToken: window.bastionDom.token() }, body: new URLSearchParams({ section: name }) });
            r = res.ok && !res.redirected ? await res.json() : { ok: false, message: res.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${res.status}` };
            if (r.ok) {
                const page = await fetch(location.pathname + location.search, { cache: 'no-store' });
                const one = `[data-live-card="${name}"]`, next = page.ok && !page.redirected ? new DOMParser().parseFromString(await page.text(), 'text/html') : null;
                // Ist die Karte jetzt leer, zum Beispiel ohne Bildschirm, braucht es die ganze Seite neu.
                if (!next?.querySelector(one)) { location.reload(); return; }
                bastionFresh.apply(next, one);
                cards(name)?.querySelector('[data-live-section]')?.focus({ preventScroll: true });
            }
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        button.disabled = false;
        card.classList.remove('live-busy');
        card.removeAttribute('aria-busy');
        if (!r.ok) window.bastionToast(r.message, 'error');
    }
    document.addEventListener('click', e => { const b = e.target.closest?.('[data-live-section]'); if (b) refresh(b); });
})();
