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
    // Je Zeile einmal fragen, warum jemand das Kennwort braucht (ab 0.70.1).
    async function reason(tr) {
        if (!root.dataset.askReason || tr._reason) return true;
        const text = await window.bastionPrompt('Warum brauchst du das Kennwort? Der Grund steht im Activity Feed.', '', { title: 'Grund angeben', ok: 'Weiter' });
        if (text === null) return false;
        if (!text.trim()) { toast('Nenne einen Grund, warum du das Kennwort brauchst.', 'error'); return false; }
        tr._reason = text.trim();
        return true;
    }
    // Mehrere auf einmal löschen (ab 0.70.4). Ohne Löschrecht bleibt die Spalte weg.
    const cellsOf = tr => [...tr.cells].filter(c => !c.matches('.sel')).sort((a, b) => (a.colAt ?? 0) - (b.colAt ?? 0)).map(c => c.dataset.filter || c.textContent.trim());
    const table = root.querySelector('table'), deletable = [...table.querySelectorAll('tr[data-id]')].filter(tr => tr.querySelector('[data-delete]'));
    if (!deletable.length) table.classList.add('bulk-none');
    else {
        const bulk = window.bastionBulk(table, {
            one: password ? 'Kennwort' : 'Schlüssel', many: password ? 'Kennwörter' : 'Schlüssel',
            text: password ? 'Holst du ein Gerät aus einer Sicherung zurück, kommst du mit diesen Kennwörtern dann nicht mehr hinein.' : 'Ohne diese Schlüssel lassen sich die Daten auf den Laufwerken unter Umständen nie wieder lesen.',
            remove: id => post('Delete', { id }).catch(x => ({ ok: false, message: x.message })), reload: true,
        });
        for (const tr of deletable) {
            const cells = cellsOf(tr), name = `${cells[0]}, ${password ? 'Konto' : 'Laufwerk'} ${cells[2]}`;
            tr.querySelector('.sel').replaceChildren(...bulk.cell(tr.dataset.id, name, tr.dataset.id).childNodes);
        }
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
                if (!await reason(tr)) return;
                button.disabled = true;
                text.textContent = (await post('Key', { id, copy: false, reason: tr._reason || '' })).key;
                text.dataset.shown = '1'; tip(Thing + ' verbergen');
                tr._timer = setTimeout(hide, 60000);
            } else if (button.matches('[data-copy]')) {
                if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
                if (!await reason(tr)) return;
                button.disabled = true;
                await navigator.clipboard.writeText((await post('Key', { id, copy: true, reason: tr._reason || '' })).key);
                toast(Thing + ' kopiert.', 'ok');
            } else if (button.matches('[data-delete]')) {
                const cells = cellsOf(tr);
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
