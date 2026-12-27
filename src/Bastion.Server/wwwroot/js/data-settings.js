// Einstellungen „Daten & Aufbewahrung“ (ab 0.69.0): fragt vor dem Speichern nach, wenn eine kürzere Frist etwas löscht.
(() => {
    'use strict';
    const form = document.querySelector('[data-retention]');
    form.bastionAsk = async () => {
        const q = new URLSearchParams({ handler: 'Preview' });
        form.querySelectorAll('select').forEach(s => { if (s.name) q.set(s.name, s.value); });
        const r = await fetch('?' + q, { cache: 'no-store' });
        if (!r.ok) throw new Error(`Fehler ${r.status}`);
        const list = await r.json();
        if (!list.length) return true;
        const text = list.map(x => `${x.label} auf ${x.to}: ${x.count ? `${x.count.toLocaleString(bastionLang.numbers)} Einträge werden gelöscht` : 'im Moment nichts zu löschen'}.`).join(' ');
        return await window.bastionConfirm(text + ' Das lässt sich nicht rückgängig machen.', { title: 'Aufbewahrung kürzen?', ok: 'Kürzen und löschen', danger: true });
    };
})();
