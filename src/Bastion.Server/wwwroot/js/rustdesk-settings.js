// Bastion RMM – Einstellungen „RustDesk“ (ab 0.62.0): Schalter, Kundenliste mit Dialog, Geräteliste mit Mehrfachauswahl.
(() => {
    'use strict';
    // Die Angaben bleiben gespeichert, auch wenn RustDesk aus ist oder der offizielle Server gewählt ist.
    function refresh(form) {
        form.querySelector('[data-rd-rest]').classList.toggle('ui-off', !form.elements.enabled.checked);
        const official = form.elements.server.value === 'official';
        form.querySelectorAll('[data-rd-own]').forEach(r => { r.hidden = official; });
        for (const name of ['host', 'key']) form.elements[name].required = form.elements.enabled.checked && !official;
    }
    document.querySelectorAll('[data-rd-form]').forEach(f => { f.addEventListener('change', () => refresh(f)); refresh(f); });
    // „Zugriff wie bei der Fernwartung“ gilt erst nach dem Speichern, die Felder zeigen es gleich.
    document.querySelector('[data-rd-sync]')?.addEventListener('change', e => {
        const f = e.target.form;
        f.querySelectorAll('[data-rd-synced]').forEach(s => { s.disabled = e.target.checked; s.dispatchEvent(new Event('change', { bubbles: true })); });
        f.querySelector('[data-rd-synced-hint]').hidden = !e.target.checked;
    });

    // Der Schlüssel steht verdeckt da, bis jemand ihn sehen will.
    function reveal(box, on) {
        const b = box.querySelector('[data-secret-show]'), label = on ? 'Schlüssel verstecken' : 'Schlüssel anzeigen';
        box.querySelector('[data-secret-input]').classList.toggle('secret-mask', !on);
        b.setAttribute('aria-pressed', on); b.setAttribute('aria-label', label); b.dataset.tip = label;
    }
    document.querySelectorAll('.secret-field').forEach(box => {
        const input = box.querySelector('[data-secret-input]');
        box.querySelector('[data-secret-show]').addEventListener('click', e => reveal(box, e.currentTarget.getAttribute('aria-pressed') !== 'true'));
        box.querySelector('[data-secret-copy]').addEventListener('click', async () => {
            if (!input.value) return;
            try { await navigator.clipboard.writeText(input.value); window.bastionToast('Kopiert.', 'ok'); } catch { window.bastionToast('Kopieren hat nicht geklappt.', 'error'); }
        });
    });

    // Ausschalten entfernt RustDesk von Geräten, das soll nicht aus Versehen passieren.
    document.querySelectorAll('[data-rd-form]').forEach(f => {
        const ask = async () => {
            const own = f.elements.own && f.elements.own.value !== 'true';
            return own || f.elements.enabled.checked || !f.dataset.wasOn || await window.bastionConfirm('RustDesk wird auf allen Geräten entfernt, für die diese Regel gilt und auf denen Bastion es installiert hat. Beim Wiedereinschalten musst du es dort neu installieren.', { title: 'RustDesk ausschalten?', ok: 'Ausschalten', danger: true });
        };
        // Der globale Standard geht über die Speicherleiste, das Fenster hat seinen eigenen Knopf.
        if (f.matches('[data-draft]')) f.bastionAsk = ask;
        else f.addEventListener('submit', async e => { e.preventDefault(); if (await ask()) { window.bastionKeepTab?.(); f.submit(); } });
    });

    function filterable(root, selectBox, values, after) {
        const only = root.querySelector('[data-rd-own-only]');
        const rows = [...root.querySelectorAll('[data-rd-row]')], search = root.querySelector('[data-rd-search]');
        const run = () => {
            const q = search.value.trim().toLowerCase();
            let shown = 0;
            rows.forEach(tr => {
                tr.hidden = !((!q || tr.dataset.search.toLowerCase().includes(q)) && window.bastionPick.has(selectBox.value, values(tr)) && (!only?.checked || tr.dataset.own));
                if (!tr.hidden) shown++;
            });
            root.querySelector('[data-rd-empty]').hidden = shown > 0;
            after?.();
        };
        search.addEventListener('input', run);
        selectBox.addEventListener('change', run);
        only?.addEventListener('change', run);
        return rows;
    }

    const customers = document.querySelector('[data-rd-customers]'), dialog = document.querySelector('[data-rd-dialog]');
    const form = dialog.querySelector('form');
    const mode = () => {
        const own = form.elements.own.value === 'true', fields = form.querySelector('[data-rd-fields]');
        fields.disabled = !own;
        fields.classList.toggle('ui-off', !own);
    };
    [...form.elements.own].forEach(r => r.addEventListener('change', mode));
    filterable(customers, customers.querySelector('[data-rd-tag]'), tr => tr.dataset.tags.split('\n'))
        .forEach(tr => {
            const open = fresh => {
                const rule = JSON.parse(tr.dataset.rule), e = form.elements;
                e.id.value = tr.dataset.rdRow;
                form.querySelector('[data-rd-name]').textContent = tr.dataset.name;
                e.own.value = fresh || tr.dataset.own ? 'true' : 'false';
                e.enabled.checked = rule.enabled;
                form.dataset.wasOn = rule.enabled ? '1' : '';
                e.server.value = rule.official ? 'official' : 'own';
                e.server.dispatchEvent(new Event('change', { bubbles: true }));
                e.host.value = rule.host;
                e.key.value = rule.key;
                reveal(form.querySelector('.secret-field'), false);
                for (const name of ['access', 'serverAccess']) { e[name].value = rule[name]; e[name].dispatchEvent(new Event('change', { bubbles: true })); }
                refresh(form);
                mode();
                dialog.showModal();
            };
            tr.querySelectorAll('[data-rd-edit]').forEach(b => b.addEventListener('click', () => open(false)));
            tr.addEventListener('bastion:own-rule', () => open(true));
        });
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));

    const devices = document.querySelector('[data-rd-devices]'), bulk = devices.querySelector('[data-rd-bulk]');
    if (!bulk) return;
    const picks = [...bulk.querySelectorAll('[data-rd-pick]')], all = bulk.querySelector('[data-rd-all]'), buttons = [...bulk.querySelectorAll('[data-rd-choice]')];
    const visible = () => picks.filter(p => !p.closest('tr').matches('[hidden], .cf-out'));
    function update() {
        // Ausgeblendete Zeilen sollen nicht unbemerkt mitgehen.
        picks.forEach(p => { if (p.closest('tr').hidden) p.checked = false; });
        const count = picks.filter(p => p.checked).length, shown = visible().length;
        buttons.forEach(b => { b.disabled = count === 0; });
        all.checked = count > 0 && count === shown;
        all.indeterminate = count > 0 && count < shown;
    }
    filterable(devices, devices.querySelector('[data-rd-state]'), tr => tr.dataset.label, update);
    all.addEventListener('change', () => { visible().forEach(p => { p.checked = all.checked; }); update(); });
    picks.forEach(p => p.addEventListener('change', update));
    buttons.forEach(b => b.addEventListener('click', async () => {
        const count = picks.filter(p => p.checked).length, where = count === 1 ? 'auf einem Gerät' : `auf ${count} Geräten`;
        if (b.dataset.rdChoice === 'takeover' && !await window.bastionConfirm(`Bastion trägt ${where} deinen RustDesk-Server und ein neues Passwort ein. Wer bisher über das alte Passwort oder einen anderen Server zugegriffen hat, kommt nicht mehr darauf.`,
            { title: 'Vorhandenes RustDesk übernehmen?', ok: 'Übernehmen', danger: true })) return;
        bulk.elements.choice.value = b.dataset.rdChoice;
        window.bastionKeepTab?.(); bulk.submit();
    }));
})();
