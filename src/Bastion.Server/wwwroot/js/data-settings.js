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

    const every = document.querySelector('select[name="every"]'), often = document.querySelector('[data-often]');
    const warn = () => { const n = Number(every.value); often.hidden = !(n > 0 && n < 3); };
    every.addEventListener('change', warn); warn();

    const token = () => document.querySelector('input[name="__RequestVerificationToken"]').value;
    const button = document.querySelector('[data-feeds-refresh]');
    const box = () => document.querySelector('[data-feeds]');
    let fast = 0;
    async function reload() {
        try {
            const r = await fetch('?handler=Feeds', { cache: 'no-store' });
            if (r.ok) { const t = document.createElement('template'); t.innerHTML = await r.text(); box().replaceWith(t.content.querySelector('[data-feeds]')); }
        } catch { }
        plan();
    }
    function plan() {
        const busy = box().dataset.running === '1' || fast-- > 0;
        button.disabled = box().dataset.running === '1';
        if (busy) setTimeout(reload, 2000);
    }
    button.addEventListener('click', async () => {
        button.disabled = true;
        try {
            const r = await fetch('?handler=Refresh', { method: 'POST', headers: { RequestVerificationToken: token() } });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const res = await r.json();
            window.bastionToast(res.message, res.ok ? 'ok' : 'warn');
            fast = 3;
        } catch (x) { window.bastionToast(x.message, 'error'); }
        reload();
    });
    plan();
})();
