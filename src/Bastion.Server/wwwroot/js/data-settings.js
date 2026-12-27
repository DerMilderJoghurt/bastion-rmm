// Einstellungen „Daten & Aufbewahrung“ (ab 0.69.0).
(() => {
    'use strict';
    const form = document.querySelector('[data-retention]');
    let sure = false;
    form.addEventListener('submit', async e => {
        if (sure) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        try {
            const q = new URLSearchParams({ handler: 'Preview' });
            form.querySelectorAll('select').forEach(s => q.set(s.name, s.value));
            const r = await fetch('?' + q, { cache: 'no-store' });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const list = await r.json();
            if (list.length) {
                const text = list.map(x => `${x.label} auf ${x.to}: ${x.count ? `${x.count.toLocaleString(bastionLang.numbers)} Einträge werden gelöscht` : 'im Moment nichts zu löschen'}.`).join(' ');
                if (!await window.bastionConfirm(text + ' Das lässt sich nicht rückgängig machen.', { title: 'Aufbewahrung kürzen?', ok: 'Kürzen und löschen', danger: true })) return;
            }
            sure = true;
            form.requestSubmit();
        } catch (x) { window.bastionToast(x.message, 'error'); }
    });
})();
