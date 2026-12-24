// Öffentliche Demo (ab 0.72.0): Zurücksetzen und Hinweise, wenn etwas gesperrt ist.
(() => {
    // Der Server hat ein Formular abgelehnt und hierher zurückgeleitet (DemoGuard).
    if (/(^|; )bastion\.demo=1/.test(document.cookie)) {
        document.cookie = 'bastion.demo=; Max-Age=0; path=/';
        window.bastionToast('In der Demo ist das ausgeschaltet.', 'info', 6000, { title: 'Demo' });
    }

    const button = document.querySelector('[data-demo-reset]');
    button?.addEventListener('click', async () => {
        if (!await window.bastionConfirm(`Demo zurücksetzen? Alle Änderungen aller Besucher verschwinden, und alle werden abgemeldet. Das dauert etwa eine Minute. Von selbst geschieht das jede Nacht um ${button.dataset.demoReset} Uhr.`)) return;
        let answer;
        try { answer = await (await fetch('/api/demo/reset', { method: 'POST', headers: { RequestVerificationToken: button.dataset.token } })).json(); }
        catch { answer = { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
        window.bastionToast(answer.message, answer.ok ? 'ok' : 'info', answer.ok ? 60000 : 8000, { title: 'Demo' });
        if (!answer.ok) return;
        button.disabled = true;
        // Erst warten, bis der alte Server weg ist, dann auf den neuen.
        let gone = false;
        for (let i = 0; i < 150; i++) {
            await new Promise(r => setTimeout(r, 2000));
            const up = await fetch('/healthz', { cache: 'no-store' }).then(r => r.ok, () => false);
            if (up && (gone || i > 20)) { location.href = '/login'; return; }
            if (!up) gone = true;
        }
    });
})();
