// Verknüpfungen (_Links.cshtml, ab 0.70.2): Anlegen, Ändern und Löschen ohne Neuladen. Die Liste und die Anzahl im Reiter kommen aus der
// Antwort, die der Browser sonst als neue Seite zeigen würde. Läuft nach ask.js (defer), die Rückfrage vor dem Löschen ist hier schon beantwortet.
(() => {
    const Tab = 'nav.tabs a[href*="tab=links"]';
    document.addEventListener('submit', async e => {
        const form = e.target, dialog = form.closest('#link-edit');
        if (!dialog && !form.closest('[data-links]')) return;
        e.preventDefault();
        const button = form.querySelector('button[type=submit]');
        if (button.disabled) return;
        button.disabled = true;
        try {
            const res = await fetch(form.action, { method: 'POST', body: new FormData(form) });
            if (!res.ok) throw new Error(res.status === 404 ? 'Diese Verknüpfung gibt es nicht mehr.' : res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            const page = new DOMParser().parseFromString(await res.text(), 'text/html'), fresh = page.querySelector('[data-links]');
            if (!fresh) { location.reload(); return; } // abgemeldet
            const said = page.querySelector('[data-toast]'), failed = said?.dataset.toast === 'error';
            if (said) window.bastionToast(said.textContent.trim(), failed ? 'error' : 'ok', failed ? 8000 : 5000);
            if (failed) return;
            document.querySelector('[data-links]').replaceWith(document.adoptNode(fresh));
            const tab = document.querySelector(Tab), now = page.querySelector(Tab);
            if (tab && now) tab.replaceWith(document.adoptNode(now));
            if (dialog?.open) dialog.close();
        } catch (x) { window.bastionToast(x instanceof TypeError ? 'Der Server antwortet nicht.' : x.message, 'error', 8000); }
        finally { button.disabled = false; }
    });
})();
