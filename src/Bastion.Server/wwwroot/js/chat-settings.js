// Einstellungen „Chat“ (ab 0.70.0): fragt nach, wenn eine kürzere Aufbewahrung Nachrichten löschen würde.
(() => {
    'use strict';
    document.querySelectorAll('[data-chat-form]').forEach(form => {
        async function ask() {
            const days = form.querySelector('[name="days"]'), q = new URLSearchParams({ handler: 'Preview', days: days.value });
            const customer = form.elements.id?.value;
            if (customer) q.set('customer', customer);
            const r = await fetch('?' + q, { cache: 'no-store' });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const { count } = await r.json();
            return !count || await window.bastionConfirm(`Mit ${days.selectedOptions[0].text} Aufbewahrung ${count === 1 ? 'wird eine Nachricht' : `werden ${count.toLocaleString(bastionLang.numbers)} Nachrichten`} gelöscht. Das lässt sich nicht rückgängig machen.`, { title: 'Alte Nachrichten löschen?', ok: 'Speichern und löschen', danger: true });
        }
        // Der globale Standard geht über die Speicherleiste, das Fenster hat seinen eigenen Knopf.
        if (form.matches('[data-draft]')) { form.bastionAsk = ask; return; }
        let sure = false;
        form.addEventListener('submit', async e => {
            if (sure) return;
            e.preventDefault();
            e.stopImmediatePropagation();
            try { if (await ask()) { sure = true; form.requestSubmit(); } } catch (x) { window.bastionToast(x.message, 'error'); }
        });
    });
})();
