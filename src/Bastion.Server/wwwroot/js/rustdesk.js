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

    // ---- Zugangsdaten anzeigen (ab 0.70.2) ----
    // Beides ist erst verdeckt. Das Passwort kommt einzeln beim Einblenden oder Kopieren, der Server hält es im Activity Feed fest.
    const Icons = { eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z', off: 'M3 3l18 18M10.6 5.1A10.6 10.6 0 0 1 12 5c6 0 10 7 10 7a17 17 0 0 1-3.2 3.9M6.6 6.6A17 17 0 0 0 2 12s4 7 10 7a10 10 0 0 0 5.4-1.6M9.9 9.9a3 3 0 0 0 4.2 4.2', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', close: 'M6 6l12 12M18 6L6 18' };
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids); return e; };
    const paint = (b, icon, label) => { b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${Icons[icon]}" /></svg>`; b.setAttribute('aria-label', b.dataset.tip = label); return b; };
    const small = (icon, label, click) => { const b = paint(el('button', 'icon-button'), icon, label); b.type = 'button'; b.addEventListener('click', click); return b; };
    const reason = e => e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message;
    async function ask(url, options) {
        const r = await fetch(url, { cache: 'no-store', ...options });
        if (r.status === 403 || r.redirected) throw new Error('Dafür fehlt dir das Recht.');
        if (r.status === 404) throw new Error('Bastion kennt auf diesem Gerät kein RustDesk.');
        if (!r.ok) throw new Error('Das hat nicht geklappt. Lade die Seite neu und versuche es noch einmal.');
        return r.json();
    }
    /** Eine Zeile mit Auge und Kopierknopf. fetchValue(copy) holt den Wert. */
    function hidden(label, fetchValue) {
        const dots = '••••••••••', shown = el('code', null, dots);
        let value = null, timer = 0;
        const hide = () => { clearTimeout(timer); value = null; shown.textContent = dots; paint(eye, 'eye', `${label} anzeigen`); };
        const eye = small('eye', `${label} anzeigen`, async () => {
            if (value !== null) { hide(); return; }
            eye.disabled = true;
            try { value = await fetchValue(false); shown.textContent = value; paint(eye, 'off', `${label} verbergen`); timer = setTimeout(hide, 60000); } catch (e) { toast(reason(e), 'error'); }
            eye.disabled = false;
        });
        const copy = small('copy', `${label} kopieren`, async () => {
            if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
            try { await navigator.clipboard.writeText(value ?? await fetchValue(true)); toast(`${label} kopiert.`, 'ok'); } catch (e) { toast(e instanceof DOMException ? 'Kopieren hat nicht geklappt.' : reason(e), 'error'); }
        });
        return { box: el('div', 'rd-secret', shown, eye, copy), hide };
    }
    window.bastionRustDeskSecret = async id => {
        let info;
        try { info = await ask(`/infrastructure/rustdesk?handler=RustDeskInfo&id=${id}`); } catch (e) { toast(reason(e), 'error'); return; }
        const d = el('dialog', 'modal'), close = small('close', 'Schließen', () => d.close()), done = el('button', 'button secondary', 'Schließen'), facts = el('div', 'rd-secrets');
        delete close.dataset.tip; done.type = 'button'; done.addEventListener('click', () => d.close());
        const rows = [];
        const add = (label, row) => { rows.push(row); facts.append(el('span', 'muted', label), row.box); };
        if (info.id) add('ID', hidden('RustDesk-ID', async () => info.id)); else facts.append(el('span', 'muted', 'ID'), el('span', null, 'Das Gerät hat noch keine gemeldet.'));
        if (info.password) add('Passwort', hidden('Passwort', async copy => {
            const r = await ask('/infrastructure/rustdesk?handler=RustDeskPassword', { method: 'POST', body: new URLSearchParams({ id, copy, __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value }) });
            if (!r.ok) throw new Error(r.message);
            return r.password;
        }));
        else facts.append(el('span', 'muted', 'Passwort'), el('span', null, info.why));
        d.append(el('div', 'modal-body', el('div', 'modal-head', el('div', null, el('h2', null, 'RustDesk-Zugangsdaten'), el('small', 'muted', info.name)), close), facts,
            ...(info.password ? [el('p', 'muted fine', 'Wer das Passwort anzeigt oder kopiert, steht danach mit Namen im Activity Feed.')] : []), el('div', 'modal-actions', done)));
        d.addEventListener('close', () => { rows.forEach(r => r.hide()); d.remove(); });
        document.body.append(d); d.showModal();
    };
    document.addEventListener('click', e => { const b = e.target.closest('[data-rd-secret]'); if (b) { b.closest('details')?.removeAttribute('open'); window.bastionRustDeskSecret(b.dataset.rdSecret); } });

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
