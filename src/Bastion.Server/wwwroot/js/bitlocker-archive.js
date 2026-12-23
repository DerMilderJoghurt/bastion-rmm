// Archive entfernter Geräte: BitLocker-Schlüssel (ab 0.68.8) und Admin-Kennwörter (ab 0.70.0). Der Schlüssel kommt erst beim Klick, einzeln und protokolliert.
(() => {
    'use strict';
    const root = document.querySelector('[data-bl-archive]');
    if (!root) return;
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const toast = (m, k) => window.bastionToast(m, k), Dots = '••••••-••••••', password = root.dataset.blArchive === 'password', Thing = password ? 'Kennwort' : 'Schlüssel';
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
                const hide = () => { clearTimeout(tr._timer); text.textContent = Dots; delete text.dataset.shown; tip(Thing + ' anzeigen'); };
                if (text.dataset.shown) { hide(); return; }
                button.disabled = true;
                text.textContent = (await post('Key', { id, copy: false })).key;
                text.dataset.shown = '1'; tip(Thing + ' verbergen');
                tr._timer = setTimeout(hide, 60000);
            } else if (button.matches('[data-copy]')) {
                if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
                button.disabled = true;
                await navigator.clipboard.writeText((await post('Key', { id, copy: true })).key);
                toast(Thing + ' kopiert.', 'ok');
            } else if (button.matches('[data-delete]')) {
                const cells = [...tr.cells].map(c => c.dataset.filter || c.textContent.trim());
                const [question, text] = password ? ['Kennwort endgültig löschen?', `${cells[0]}, Konto ${cells[2]}\n\nHolst du das Gerät aus einer Sicherung zurück, kommst du mit diesem Kennwort dann nicht mehr hinein. Das Löschen lässt sich nicht rückgängig machen.`]
                    : ['Schlüssel endgültig löschen?', `${cells[0]}, Laufwerk ${cells[2]}\nSchlüssel-ID ${cells[3]}\n\nOhne diesen Schlüssel lassen sich die Daten auf dem Laufwerk unter Umständen nie wieder lesen. Das Löschen lässt sich nicht rückgängig machen.`];
                if (!await window.bastionConfirm(text, { title: question, ok: 'Löschen', danger: true })) return;
                button.disabled = true;
                const r = await post('Delete', { id });
                location.reload();
                toast(r.message, 'ok');
            }
        } catch (x) { toast(x instanceof TypeError ? 'Der Server ist nicht erreichbar.' : x.message, 'error'); }
        button.disabled = false;
    });
})();
