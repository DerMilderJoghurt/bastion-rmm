// BitLocker-Archiv (ab 0.68.8): Schlüssel entfernter Geräte. Der Schlüssel kommt erst beim Klick, einzeln und protokolliert.
(() => {
    'use strict';
    const root = document.querySelector('[data-bl-archive]');
    if (!root) return;
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const toast = (m, k) => window.bastionToast(m, k), Dots = '••••••-••••••';
    async function post(handler, values) {
        const r = await fetch(`?handler=${handler}`, { method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams(values) });
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? 'Dafür fehlt dir das Recht.' : 'Das hat nicht geklappt. Lade die Seite neu und versuche es noch einmal.');
        const d = await r.json();
        if (!d.ok) throw new Error(d.message);
        return d;
    }
    root.addEventListener('click', async e => {
        const button = e.target.closest('button'), tr = button?.closest('tr[data-id]');
        if (!tr) return;
        const id = tr.dataset.id, text = tr.querySelector('[data-secret]');
        const tip = t => button.setAttribute('aria-label', button.dataset.tip = t);
        try {
            if (button.matches('[data-show]')) {
                const hide = () => { clearTimeout(tr._timer); text.textContent = Dots; delete text.dataset.shown; tip('Schlüssel anzeigen'); };
                if (text.dataset.shown) { hide(); return; }
                button.disabled = true;
                text.textContent = (await post('Key', { id, copy: false })).key;
                text.dataset.shown = '1'; tip('Schlüssel verbergen');
                tr._timer = setTimeout(hide, 60000);
            } else if (button.matches('[data-copy]')) {
                if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
                button.disabled = true;
                await navigator.clipboard.writeText((await post('Key', { id, copy: true })).key);
                toast('Schlüssel kopiert.', 'ok');
            } else if (button.matches('[data-delete]')) {
                const [device, , drive, key] = [...tr.cells].map(c => c.dataset.filter || c.textContent.trim());
                if (!await window.bastionConfirm(`${device}, Laufwerk ${drive}\nSchlüssel-ID ${key}\n\nOhne diesen Schlüssel lassen sich die Daten auf dem Laufwerk unter Umständen nie wieder lesen. Das Löschen lässt sich nicht rückgängig machen.`, { title: 'Schlüssel endgültig löschen?', ok: 'Löschen', danger: true })) return;
                button.disabled = true;
                const r = await post('Delete', { id });
                location.reload();
                toast(r.message, 'ok');
            }
        } catch (x) { toast(x instanceof TypeError ? 'Der Server ist nicht erreichbar.' : x.message, 'error'); }
        button.disabled = false;
    });
})();
