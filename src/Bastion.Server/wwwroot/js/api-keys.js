// API-Keys (ab 0.93.0): anlegen, bearbeiten und nach Bestätigung anzeigen.
(() => {
    'use strict';
    const root = document.querySelector('[data-api-keys]');
    if (!root) return;
    const { el, iconButton, copy, token } = window.bastionDom;
    let keys = JSON.parse(document.getElementById('api-keys-data').textContent || '[]');
    bastionFresh.data('#api-keys-data', next => { keys = next; });
    const dialog = document.getElementById('api-key-dialog'), form = dialog.querySelector('form'), f = form.elements, d = s => dialog.querySelector(s);
    const show = document.getElementById('api-show-dialog'), s = q => show.querySelector(q);
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], Trash = 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3';
    let editing = null, created = false;

    async function post(handler, id, body, more) {
        const q = new URLSearchParams({ handler, ...more });
        if (id) q.set('id', id);
        let r;
        try { r = await fetch('?' + q, { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json', RequestVerificationToken: token() }, body: JSON.stringify(body) }); }
        catch { throw new Error('Der Server ist nicht erreichbar.'); }
        if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : r.status === 404 ? 'Den Eintrag gibt es nicht mehr.' : `Fehler ${r.status}`);
        const answer = await r.json();
        if (!answer.ok) throw new Error(answer.error);
        return answer;
    }
    const fail = (box, text) => { box.textContent = text; box.hidden = !text; };

    bastionFresh.each('[data-copy-value]', b => b.addEventListener('click', () => copy(b.dataset.copyValue)));
    bastionFresh.each('[data-key-close]', b => b.addEventListener('click', () => b.closest('dialog').close()));

    // ---- Verbundene Programme umbenennen (ab 0.95.2) ----
    const program = document.getElementById('program-dialog'), pf = program.querySelector('form'), wrong = program.querySelector('[data-program-error]');
    bastionFresh.each('[data-program-edit]', b => b.addEventListener('click', () => {
        pf.reset(); fail(wrong, '');
        program.dataset.id = b.dataset.programEdit;
        pf.elements.name.value = b.dataset.programName;
        program.showModal(); pf.elements.name.select();
    }));
    pf.addEventListener('submit', async e => {
        e.preventDefault();
        const save = pf.querySelector('[type="submit"]');
        if (save.disabled) return;
        save.disabled = true; fail(wrong, '');
        try {
            await post('Rename', program.dataset.id, { name: pf.elements.name.value });
            window.bastionDialogSaved?.(program);
            location.reload();
        } catch (x) { fail(wrong, x.message); save.disabled = false; }
    });

    // ---- Anlegen und bearbeiten ----
    const role = window.bastionCombo(f.role, { placeholder: true });
    function addWindow(w = { days: [1, 2, 3, 4, 5], from: '08:00', to: '18:00' }) {
        const picks = el('div', 'day-picks');
        Days.forEach((name, i) => {
            const box = el('input'), pick = el('label', 'day-pick', box, el('span', null, name));
            box.type = 'checkbox'; box.value = i + 1; box.checked = w.days.includes(i + 1);
            picks.append(pick);
        });
        const time = (name, label, value) => { const i = el('input'); i.type = 'time'; i.required = true; i.value = value; i.dataset.at = name; i.setAttribute('aria-label', label); return i; };
        const row = el('div', 'api-key-window', picks, time('from', 'Von', w.from), el('span', 'muted', 'bis'), time('to', 'Bis', w.to), iconButton(Trash, 'Zeitfenster entfernen', () => row.remove(), 'danger'));
        d('[data-key-windows]').append(row);
    }
    const windows = () => [...dialog.querySelectorAll('.api-key-window')].map(r => ({
        days: [...r.querySelectorAll('.day-pick input:checked')].map(b => Number(b.value)), from: r.querySelector('[data-at="from"]').value, to: r.querySelector('[data-at="to"]').value,
    }));
    d('[data-key-window-add]').addEventListener('click', () => addWindow());

    function open(key) {
        editing = key; created = false;
        form.reset(); fail(d('[data-key-error]'), '');
        delete dialog.dataset.once;
        d('#api-key-title').textContent = key ? 'API-Key bearbeiten' : 'API-Key anlegen';
        d('[data-key-save]').textContent = key ? 'Speichern' : 'Anlegen';
        d('[data-key-save]').hidden = d('[data-key-save]').disabled = false;
        d('[data-key-cancel]').textContent = 'Abbrechen';
        d('[data-key-fields]').hidden = false; d('[data-key-result]').hidden = true;
        d('[data-key-windows]').replaceChildren();
        if (key) {
            for (const n of ['name', 'role', 'expires', 'ips', 'language', 'pauseFrom', 'pauseUntil']) f[n].value = key[n] ?? '';
            f.disabled.checked = key.disabled; f.direct.checked = key.direct;
            key.windows.forEach(addWindow);
        }
        d('[data-key-more]').open = !!key && (key.disabled || !!key.pauseFrom || !!key.pauseUntil || !!key.language || key.direct || key.windows.length > 0);
        role.sync();
        dialog.showModal();
        if (!key) f.name.focus();
    }
    document.querySelector('[data-key-new]').addEventListener('click', () => open(null));
    bastionFresh.each(root, '[data-key-edit]', b => b.addEventListener('click', () => open(keys.find(k => k.id === b.dataset.keyEdit))));
    dialog.addEventListener('close', () => { if (created) location.reload(); });

    form.addEventListener('submit', async e => {
        e.preventDefault();
        const save = d('[data-key-save]');
        if (save.disabled || created) return;
        save.disabled = true; fail(d('[data-key-error]'), '');
        try {
            const answer = await post(editing ? 'Update' : 'Create', editing?.id, {
                name: f.name.value, role: f.role.value || null, expires: f.expires.value || null, ips: f.ips.value, language: f.language.value || null, disabled: f.disabled.checked,
                pauseFrom: f.pauseFrom.value || null, pauseUntil: f.pauseUntil.value || null, windows: windows(),
            }, { direct: f.direct.checked });
            window.bastionDialogSaved?.(dialog);
            if (editing) { location.reload(); return; }
            created = true;
            dialog.dataset.once = 'Hast du den Key schon kopiert? Danach siehst du ihn nur noch nach erneuter Bestätigung.';
            d('[data-key-fields]').hidden = true; save.hidden = true;
            d('[data-key-cancel]').textContent = 'Fertig';
            d('#api-key-title').textContent = answer.name;
            d('[data-key-result-title]').textContent = 'API-Key angelegt';
            d('[data-key-result-text]').textContent = 'Kopiere ihn jetzt. Später zeigt Bastion ihn nur nach Bestätigung mit deinem Passwort und dem zweiten Faktor. Gespeichert ist er verschlüsselt.';
            d('[data-key-secret]').textContent = answer.secret;
            d('[data-key-curl]').textContent = `curl -H "Authorization: Bearer ${answer.secret.slice(0, 12)}…" ${d('[data-key-curl]').dataset.address}/me`;
            d('[data-key-result]').hidden = false;
        } catch (x) { fail(d('[data-key-error]'), x.message); save.disabled = false; }
    });
    d('[data-key-copy]').addEventListener('click', () => copy(d('[data-key-secret]').textContent));

    // ---- Anzeigen ----
    let shown = null, timer = 0;
    bastionFresh.each(root, '[data-key-show]', b => b.addEventListener('click', () => {
        shown = b.dataset.keyShow;
        show.querySelector('form').reset(); fail(s('[data-show-error]'), '');
        s('#api-show-title').textContent = b.dataset.keyName;
        s('[data-show-fields]').hidden = false; s('[data-show-result]').hidden = true;
        if (s('[data-show-save]')) s('[data-show-save]').hidden = false;
        s('[data-show-cancel]').textContent = 'Abbrechen';
        show.showModal();
    }));
    show.addEventListener('close', () => { clearTimeout(timer); s('[data-show-secret]').textContent = ''; });
    function reveal(answer) {
        s('[data-show-secret]').textContent = answer.secret;
        s('[data-show-fields]').hidden = true; s('[data-show-result]').hidden = false;
        if (s('[data-show-save]')) s('[data-show-save]').hidden = true;
        s('[data-show-cancel]').textContent = 'Schließen';
        fail(s('[data-show-error]'), '');
        timer = setTimeout(() => show.close(), 60000);
    }
    show.querySelector('form').addEventListener('submit', async e => {
        e.preventDefault();
        const g = e.target.elements;
        try { reveal(await post('Reveal', shown, { password: g.password?.value, code: g.code?.value })); }
        catch (x) { fail(s('[data-show-error]'), x.message); }
        if (g.password) g.password.value = '';
        if (g.code) g.code.value = '';
    });
    s('[data-show-passkey]')?.addEventListener('click', async () => {
        try {
            const answer = await window.BastionWebAuthn.login('?handler=PasskeyOptions', `?handler=Passkey&id=${shown}`, null);
            if (!answer.ok) throw new Error(answer.error);
            reveal(answer);
        } catch (x) { fail(s('[data-show-error]'), window.BastionWebAuthn.message(x)); }
    });
    s('[data-show-copy]').addEventListener('click', () => copy(s('[data-show-secret]').textContent));
})();
