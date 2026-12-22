// BitLocker-Wiederherstellungsschlüssel (ab 0.55.0). Die Liste kommt ohne Schlüssel, erst ein Klick auf Auge oder Kopieren holt den einen.
(() => {
    const dialog = document.getElementById('bitlocker-dialog');
    if (!dialog) return;
    const list = dialog.querySelector('[data-bl-list]');
    const Dots = '••••••-••••••-••••••-••••••';
    const I = {
        eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z', off: 'M3 3l18 18M10.6 5.1A10 10 0 0 1 12 5c6 0 10 7 10 7a17 17 0 0 1-3 3.6M6.2 6.2C3.6 8 2 12 2 12s4 7 10 7a9.6 9.6 0 0 0 4-.9M9.9 9.9a3 3 0 0 0 4.2 4.2',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
    };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const date = v => new Date(v).toLocaleString('de-DE', { dateStyle: 'medium', timeStyle: 'short' });
    const toast = (m, k) => window.bastionToast?.(m, k);

    async function key(id, copy) {
        const body = new URLSearchParams({ key: id, copy: String(copy), __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value });
        const r = await fetch(location.pathname + '?handler=BitLockerKey', { method: 'POST', body });
        if (!r.ok) throw new Error(r.status === 403 ? 'Dafür fehlt dir das Recht.' : 'Der Schlüssel konnte nicht geladen werden.');
        const res = await r.json();
        if (!res.ok) throw new Error(res.message);
        return res.key;
    }
    function fact(name, value) { const d = el('div'); d.append(el('dt', null, name), typeof value === 'string' ? el('dd', null, value) : value); return d; }
    function volume(v) {
        const box = el('section', 'bl-volume' + (v.current ? '' : ' old'));
        const head = el('div', 'bl-head');
        head.append(el('strong', null, v.drive), el('span', 'muted', v.label || ''));
        head.append(v.current ? el('span', 'badge ' + (v.protected === true ? 'ok' : v.protected === false ? 'warn' : ''), v.protected === true ? 'Schutz an' : v.protected === false ? 'Schutz aus' : 'Schutz unbekannt')
            : el('span', 'badge', 'Älterer Schlüssel'));
        const facts = el('dl', 'bl-facts');
        facts.append(fact('Verschlüsselung', v.method === null ? 'unbekannt' : v.method || 'nicht verschlüsselt'));
        if (v.keyId) { const id = el('dd'); id.append(el('code', null, v.keyId.replace(/[{}]/g, '').toUpperCase())); facts.append(fact('Schlüssel-ID', id)); }
        facts.append(fact('Zuletzt gemeldet', date(v.seen)));
        box.append(head, facts);
        if (!v.hasKey) { box.append(el('p', 'fine muted', v.method === '' ? 'Das Laufwerk ist nicht verschlüsselt, es gibt keinen Schlüssel.' : 'Für dieses Laufwerk ist kein Wiederherstellungsschlüssel eingerichtet.')); return box; }
        const line = el('div', 'bl-key'), text = el('code', 'bl-secret', Dots);
        const eye = el('button', 'icon-button'), copy = el('button', 'icon-button');
        eye.type = copy.type = 'button'; eye.innerHTML = ico(I.eye); copy.innerHTML = ico(I.copy);
        let timer = 0;
        const label = (b, t) => { b.setAttribute('aria-label', t); b.dataset.tip = t; };
        const hide = () => { clearTimeout(timer); text.textContent = Dots; delete text.dataset.shown; eye.innerHTML = ico(I.eye); label(eye, 'Schlüssel anzeigen'); };
        label(eye, 'Schlüssel anzeigen'); label(copy, 'Schlüssel kopieren');
        eye.addEventListener('click', async () => {
            if (text.dataset.shown) { hide(); return; }
            eye.disabled = true;
            try {
                const plain = await key(v.id, false);
                if (!dialog.open || !text.isConnected) return;
                text.textContent = plain; text.dataset.shown = '1'; eye.innerHTML = ico(I.off); label(eye, 'Schlüssel verbergen');
                timer = setTimeout(hide, 60000); // nach einer Minute wieder verdecken, zum Abtippen reicht das
            } catch (e) { toast(e.message, 'error'); } finally { eye.disabled = false; }
        });
        copy.addEventListener('click', async () => {
            if (!navigator.clipboard) { toast('Kopieren geht nur über HTTPS.', 'error'); return; }
            copy.disabled = true;
            try { await navigator.clipboard.writeText(await key(v.id, true)); toast('Schlüssel kopiert.', 'ok'); }
            catch (e) { toast(e.name === 'NotAllowedError' ? 'Der Browser hat das Kopieren nicht erlaubt.' : e.message, 'error'); } finally { copy.disabled = false; }
        });
        line.append(text, eye, copy); box.append(line);
        return box;
    }
    async function load() {
        list.replaceChildren(el('p', 'muted', 'Wird geladen …'));
        try {
            const r = await fetch(location.pathname + '?handler=BitLocker', { cache: 'no-store' });
            if (!r.ok || r.redirected) throw new Error();
            const data = await r.json(), old = data.volumes.filter(v => !v.current);
            list.replaceChildren();
            if (data.minVersion) list.append(el('p', 'notice', `Der Agent auf diesem Gerät ist zu alt. Schlüssel meldet er ab Version ${data.minVersion}.`));
            else if (!data.volumes.length) list.append(el('p', 'muted', 'Noch nichts gemeldet. Die Schlüssel kommen mit dem nächsten Inventar, oder es gibt auf dem Gerät kein BitLocker.'));
            data.volumes.filter(v => v.current).forEach(v => list.append(volume(v)));
            if (old.length) { const d = el('details', 'bl-old'); d.append(el('summary', null, `Ältere Schlüssel (${old.length})`), ...old.map(volume)); list.append(d); }
        } catch { list.replaceChildren(el('p', 'notice', 'Die Laufwerke konnten nicht geladen werden.')); }
    }
    document.querySelectorAll('[data-open-dialog="bitlocker-dialog"]').forEach(b => b.addEventListener('click', load));
    // Beim Schließen bleibt kein Schlüssel in der Seite stehen.
    dialog.addEventListener('close', () => list.replaceChildren());
})();
