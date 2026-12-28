// Bastion RMM – Einstellungen „Paketkataloge“ (ab 0.106.0): „Jetzt laden“ und der Stand, solange etwas lädt.
(() => {
    'use strict';
    const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
    const busy = () => document.querySelector('[data-pcat]').dataset.busy === '1';
    let timer = 0;
    // Sonst reicht der gewöhnliche Takt der Seite. Während eines Abrufs soll das Ende gleich zu sehen sein.
    async function follow() { clearTimeout(timer); await window.bastionFresh.now(); if (busy()) timer = setTimeout(follow, 2000); }
    document.addEventListener('click', async e => {
        const b = e.target.closest('[data-pcat-load]');
        if (!b) return;
        b.disabled = true;
        try {
            const r = await fetch('?handler=Load', { method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams({ source: b.dataset.pcatLoad }) });
            if (!r.ok || r.redirected) throw new Error(r.redirected ? 'Bitte neu anmelden.' : `Der Katalog ließ sich nicht laden (Fehler ${r.status}).`);
            const answer = await r.json();
            window.bastionToast(answer.message, answer.ok ? 'ok' : 'warn');
        } catch (x) { window.bastionToast(x.message, 'error'); }
        b.disabled = false;
        follow();
    });
    if (busy()) follow();
})();
