// RustDesk am Gerät (ab 0.62.0): Der Knopf, in Gerätelisten das Rechtsklickmenü, holt ID und Passwort, öffnet RustDesk auf dem eigenen PC und zeigt beides zum Kopieren.
(() => {
    'use strict';
    const toast = (m, k) => window.bastionToast?.(m, k);
    const button = document.querySelector('[data-rustdesk]'), dialog = document.querySelector('[data-rd-open-dialog]');
    let current = null;

    function open() {
        // Ein eigener Link statt location.href: So bleibt die Seite stehen, wenn kein Programm für rustdesk:// da ist.
        const a = document.createElement('a');
        a.href = current.link;
        a.click();
    }
    /** Verbindet mit dem Gerät. */
    async function start(id) {
        try {
            const body = new URLSearchParams({ __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value });
            const r = await fetch(`/devices/${id}?handler=RustDesk`, { method: 'POST', body });
            if (r.status === 403 || r.redirected) throw new Error('Dafür fehlt dir das Recht.');
            if (!r.ok) throw new Error('Das hat nicht geklappt. Lade die Seite neu und versuche es noch einmal.');
            const res = await r.json();
            if (!res.ok) throw new Error(res.message);
            current = res;
            dialog.querySelector('[data-rd-id]').textContent = res.id;
            dialog.querySelectorAll('[data-rd-pw]').forEach(e => { e.hidden = !res.password; });
            dialog.querySelector('[data-rd-hint]').textContent = res.ask ? 'Am Gerät erscheint jetzt eine Abfrage. Die Verbindung steht, sobald dort jemand zustimmt.'
                : res.password ? 'Die Verbindung wird ohne Rückfrage aufgebaut.' : 'Das Passwort kennt Bastion nicht, RustDesk fragt dich danach.';
            dialog.showModal();
            open();
        } catch (e) { toast(e.message, 'error'); }
    }
    button?.addEventListener('click', async () => { button.disabled = true; await start(button.dataset.rustdesk); button.disabled = false; });
    window.bastionRustDesk = start;
    dialog?.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    dialog?.querySelector('[data-rd-again]').addEventListener('click', open);
    dialog?.querySelectorAll('[data-rd-copy]').forEach(b => b.addEventListener('click', async () => {
        try { await navigator.clipboard.writeText(current[b.dataset.rdCopy]); toast('Kopiert.', 'ok'); }
        catch { toast('Kopieren geht nur über HTTPS.', 'error'); }
    }));
    dialog?.addEventListener('close', () => { current = null; });

    const remove = document.querySelector('[data-rd-remove]');
    remove?.addEventListener('submit', async e => {
        e.preventDefault();
        if (await window.bastionConfirm(remove.dataset.rdRemove
            ? 'Dieses RustDesk war schon vor Bastion auf dem Gerät. Wer es sonst noch benutzt, kommt danach nicht mehr darauf. Seine Einstellungen und sein Passwort lassen sich nicht wiederherstellen.'
            : 'RustDesk wird auf dem Gerät deinstalliert. Die Fernwartung von Bastion bleibt.', { title: 'RustDesk deinstallieren?', ok: 'Deinstallieren', danger: true })) remove.submit();
    });

    const form = document.querySelector('[data-rd-settings]');
    if (!form) return;
    const existing = form.querySelector('[data-rd-existing]');
    const refresh = () => { if (existing) existing.hidden = form.elements.choice.value !== 'existing'; };
    form.addEventListener('change', refresh);
    refresh();
    form.addEventListener('submit', async e => {
        if (form.elements.choice?.value !== 'takeover' || form.dataset.choice === 'takeover') return;
        e.preventDefault();
        if (await window.bastionConfirm('Bastion trägt deinen RustDesk-Server und ein neues Passwort ein. Wer bisher über das alte Passwort oder einen anderen Server zugegriffen hat, kommt nicht mehr darauf.',
            { title: 'Vorhandenes RustDesk übernehmen?', ok: 'Übernehmen', danger: true })) form.submit();
    });
})();
