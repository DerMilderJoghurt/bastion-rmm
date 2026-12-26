// Seite eines Netzwerkgeräts (ab 0.66.0): Werte nachladen und „Jetzt aktualisieren“.
(() => {
    'use strict';
    const page = document.querySelector('[data-net-page]');
    if (!page) return;
    const $ = s => page.querySelector(s), base = location.pathname;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    // ---- Werte alle 30 Sekunden erneuern, ohne die Seite neu zu laden ----
    async function reload() {
        try {
            const r = await fetch(`${base}?live=true`, { cache: 'no-store' });
            if (!r.ok || r.redirected) return;
            const fresh = new DOMParser().parseFromString(await r.text(), 'text/html');
            const parts = [...page.querySelectorAll('[data-live]')], next = name => fresh.querySelector(`[data-live="${name}"]`);
            // Mit den ersten Daten kommen ganze Bereiche dazu, dafür braucht es die Seite neu.
            if (fresh.querySelectorAll('[data-live]').length !== parts.length || (fresh.querySelector('[data-net-traffic]')?.hidden === false && $('[data-net-traffic]')?.hidden)) { location.reload(); return; }
            for (const part of parts) { const n = next(part.dataset.live); if (part.innerHTML !== n.innerHTML) part.innerHTML = n.innerHTML; }
        } catch { /* nächster Versuch in 30 Sekunden */ }
    }
    const busy = () => document.hidden || running || document.querySelector('dialog[open], details.menu[open]') || $('[data-notes-form]')?.hidden === false || document.activeElement?.matches('input, textarea');
    setInterval(() => { if (!busy()) { reload(); window.bastionTraffic?.(); } }, 30000);

    document.querySelectorAll('[data-open-dialog]').forEach(b => b.addEventListener('click', () => document.getElementById(b.dataset.openDialog)?.showModal()));

    $('[data-net-refresh]').addEventListener('click', async e => {
        const b = e.currentTarget, body = new URLSearchParams({ __RequestVerificationToken: $('input[name="__RequestVerificationToken"]').value });
        b.disabled = true;
        b.classList.add('busy');
        let r;
        try {
            const res = await fetch(`${base}?handler=Refresh`, { method: 'POST', body });
            r = res.ok && !res.redirected ? await res.json() : { ok: false, message: `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        window.bastionToast(r.message, r.ok ? 'ok' : 'error');
        await reload();
        await window.bastionTraffic?.();
        b.disabled = false;
        b.classList.remove('busy');
    });

    // ---- Router steuern (ab 0.66.0) ----
    const token = () => $('input[name="__RequestVerificationToken"]').value;
    async function send(handler, values) {
        const body = new URLSearchParams({ __RequestVerificationToken: token() });
        for (const [k, v] of Object.entries(values)) if (v != null) body.set(k, v);
        try {
            const r = await fetch(`${base}?handler=${handler}`, { method: 'POST', body });
            if (!r.ok || r.redirected) return { state: 'failed', message: r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}` };
            if (!r.headers.get('content-type')?.includes('octet-stream')) return await r.json();
            const a = el('a');
            a.href = URL.createObjectURL(await r.blob());
            a.download = /filename="?([^";]+)"?/.exec(r.headers.get('content-disposition') ?? '')?.[1] ?? 'router.export';
            a.click();
            setTimeout(() => URL.revokeObjectURL(a.href), 60000);
            return { state: 'done', message: 'Die Sicherung ist heruntergeladen.' };
        } catch { return { state: 'failed', message: 'Bastion ist nicht erreichbar.' }; }
    }
    /** Wartet, bis jemand am Router bestätigt, abbricht oder die Zeit abläuft. */
    async function confirmed(first) {
        const box = $('[data-router-confirm]'), stop = box.querySelector('[data-router-cancel]');
        box.querySelector('[data-router-methods]').replaceChildren(...(first.methods ?? []).map(m => el('li', null, m.startsWith('dtmf;')
            ? `An einem Telefon am Router ${m.slice(5)} wählen` : 'Eine beliebige Taste am Router drücken')));
        let cancel = false, wake = () => {};
        const abort = e => { e.preventDefault(); cancel = true; stop.disabled = true; wake(); };
        stop.disabled = false;
        stop.addEventListener('click', abort);
        box.addEventListener('cancel', abort);
        box.showModal();
        let r;
        do {
            if (!cancel) await new Promise(done => { wake = done; setTimeout(done, 3000); });
            r = await send('Confirm', { pending: first.pending, cancel });
        } while (r.state === 'waiting');
        stop.removeEventListener('click', abort);
        box.removeEventListener('cancel', abort);
        box.close();
        return r;
    }
    let running = false;
    async function control(values, button) {
        if (running) { window.bastionToast('Es läuft noch eine Aktion.', 'error'); return; }
        running = true;
        button.disabled = true;
        button.classList.add('busy');
        try {
            let r = await send('Control', values);
            if (r.state === 'confirm') r = await confirmed(r);
            window.bastionToast(r.message, r.state === 'done' ? 'ok' : 'error');
            await reload();
        } finally {
            running = false;
            button.disabled = false;
            button.classList.remove('busy');
        }
    }
    page.addEventListener('click', async e => {
        const act = e.target.closest('[data-router-act]'), open = e.target.closest('[data-router-dialog]');
        if (open) { const d = $(`[data-router-form="${open.dataset.routerDialog}"]`); d.querySelector('form').reset(); d.querySelector('[data-router-error]').hidden = true; target(); d.showModal(); }
        if (!act) return;
        const { routerAsk, routerDanger } = act.dataset;
        if (routerAsk && !await window.bastionConfirm(routerAsk, { danger: !!routerDanger, ok: act.textContent })) return;
        await control(JSON.parse(act.dataset.routerAct), act);
    });
    /** Das Feld für die Adresse gibt es nur bei „Andere IP-Adresse …“. */
    function target() {
        const select = $('[data-forward-target]'), box = $('[data-forward-ip]');
        if (!select) return;
        box.hidden = select.value !== 'other';
        box.querySelector('input').disabled = box.hidden;
    }
    $('[data-forward-target]')?.addEventListener('change', () => { target(); if (!$('[data-forward-ip]').hidden) $('[data-forward-ip] input').focus(); });
    page.querySelectorAll('[data-router-form]').forEach(d => {
        d.querySelectorAll('[data-net-close]').forEach(b => b.addEventListener('click', () => d.close()));
        d.querySelector('form').addEventListener('submit', e => {
            e.preventDefault();
            const values = Object.fromEntries(new FormData(e.target)), error = d.querySelector('[data-router-error]');
            if (values.repeat != null && values.repeat !== values.password) { error.textContent = 'Die Kennwörter sind nicht gleich.'; error.hidden = false; return; }
            delete values.repeat;
            if (values.client === 'other') values.client = values.address;
            delete values.address;
            const kind = d.dataset.routerForm;
            e.target.reset();
            d.close();
            control({ action: kind === 'backup' ? 'backup' : 'forward.add', ...values }, $(`[data-router-dialog="${kind}"]`));
        });
    });

    // ---- Notizen und Entfernen ----
    const view = $('[data-notes-view]'), notes = $('[data-notes-form]');
    const editNotes = () => { view.hidden = true; notes.hidden = false; notes.querySelector('textarea').focus(); };
    $('[data-edit-notes]')?.addEventListener('click', editNotes);
    notes.addEventListener('bastion:restored', editNotes);
    $('[data-cancel-notes]').addEventListener('click', () => { notes.reset(); notes.hidden = true; view.hidden = false; });
    const dialog = $('[data-net-remove-dialog]');
    if (dialog) {
        const word = dialog.querySelector('[data-net-word]');
        $('[data-net-remove]').addEventListener('click', () => dialog.showModal());
        dialog.querySelectorAll('[data-net-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
        word.addEventListener('input', () => { dialog.querySelector('[type=submit]').disabled = word.value.trim().toLowerCase() !== word.dataset.netWord.toLowerCase(); });
    }

    // Frisch angelegt läuft die erste Abfrage noch: nicht erst nach 30 Sekunden nachsehen.
    if ($('[data-live="status"] .status.unknown')) for (const s of [4, 12]) setTimeout(() => { if (!busy()) reload(); }, s * 1000);
})();
