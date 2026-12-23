// Rückfragen im Bastion-Design statt Browserdialog (ab 0.25.0).
// bastionConfirm(text, opts) → Promise<bool>, bastionPrompt(text, value, opts) → Promise<string|null>, bastionAlert(text, opts) → Promise.
// Formulare mit data-ask="Frage" fragen vor dem Absenden nach.
(() => {
    const Danger = /(löschen|entfernen|widerrufen|deinstallieren|beenden|ausschalten|stoppen|zurücksetzen|überschreiben|deaktivieren|entziehen)\b/i;
    const Verbs = ['löschen', 'entfernen', 'widerrufen', 'deinstallieren', 'beenden', 'ausschalten', 'stoppen', 'zurücksetzen', 'überschreiben', 'deaktivieren', 'herunterfahren', 'neu starten', 'aktualisieren', 'installieren', 'erzeugen', 'einrichten', 'anhalten', 'speichern'];
    const queue = [];
    let busy = false;

    // "Token widerrufen? Skripte …" → Titel "Token widerrufen?", Text "Skripte …".
    function split(text) {
        const i = text.indexOf('? ');
        return i > 0 && i < 160 ? [text.slice(0, i + 1), text.slice(i + 2)] : [text, ''];
    }
    function okLabel(title, kind) {
        if (kind !== 'confirm') return 'OK';
        const t = title.replace(/\?$/, '').trim().toLowerCase();
        const verb = Verbs.find(v => t.endsWith(v));
        return verb ? verb[0].toUpperCase() + verb.slice(1) : 'Bestätigen';
    }

    function show(kind, text, value, opts) {
        return new Promise(resolve => { queue.push({ kind, text: String(text ?? ''), value, opts: opts || {}, resolve }); next(); });
    }
    function next() {
        if (busy || !queue.length) return;
        busy = true;
        const job = queue.shift();
        const [head, rest] = job.opts.title ? [job.opts.title, job.text] : split(job.text);
        const danger = job.opts.danger ?? (job.kind === 'confirm' && Danger.test(head));
        const d = document.createElement('dialog');
        d.className = 'modal ask-modal' + (danger ? ' danger' : '');
        d.innerHTML = '<form method="dialog" class="modal-body"><div class="modal-head"><h2></h2></div><p class="ask-text"></p><label class="field ask-field" hidden><input autocomplete="off" spellcheck="false" maxlength="260" /></label><div class="modal-actions"></div></form>';
        d.querySelector('h2').textContent = head;
        const p = d.querySelector('.ask-text');
        if (rest) p.textContent = rest; else p.remove();
        const input = d.querySelector('input');
        if (job.kind === 'prompt') {
            d.querySelector('.ask-field').hidden = false;
            input.value = job.value ?? '';
            if (job.opts.readOnly) input.readOnly = true;
            if (job.opts.placeholder) input.placeholder = job.opts.placeholder;
            if (job.opts.maxLength) input.maxLength = job.opts.maxLength;
            if (job.opts.label) {
                const l = document.createElement('span');
                l.className = 'ask-label';
                l.textContent = job.opts.label;
                input.before(l);
            }
        }
        const actions = d.querySelector('.modal-actions');
        if (job.kind !== 'alert' && !job.opts.readOnly) {
            const cancel = document.createElement('button');
            cancel.type = 'button'; cancel.className = 'button secondary'; cancel.textContent = job.opts.cancel || 'Abbrechen';
            cancel.addEventListener('click', () => d.close('cancel'));
            actions.append(cancel);
        }
        const ok = document.createElement('button');
        ok.type = 'submit'; ok.value = 'ok'; ok.className = 'button' + (danger ? ' danger-solid' : '');
        ok.textContent = job.opts.ok || (job.opts.readOnly ? 'Schließen' : okLabel(head, job.kind));
        actions.append(ok);
        d.addEventListener('close', () => {
            const yes = d.returnValue === 'ok';
            d.remove();
            busy = false;
            job.resolve(job.kind === 'confirm' ? yes : job.kind === 'prompt' ? (yes && !job.opts.readOnly ? input.value.trim() || null : null) : undefined);
            next();
        });
        // Fenster mit offenem Dialog (z. B. Installations-Dialog): neuen Dialog darüberlegen.
        document.body.append(d);
        d.showModal();
        if (job.kind === 'prompt') { input.focus(); input.select(); } else ok.focus();
    }

    window.bastionConfirm = (text, opts) => show('confirm', text, null, opts);
    window.bastionPrompt = (text, value = '', opts) => show('prompt', text, value, opts);
    window.bastionAlert = (text, opts) => show('alert', text, null, opts);

    document.addEventListener('submit', async e => {
        const form = e.target;
        if (!(form instanceof HTMLFormElement) || !form.dataset.ask) return;
        if (form.dataset.asked === '1') { delete form.dataset.asked; return; }
        e.preventDefault();
        e.stopImmediatePropagation();
        const submitter = e.submitter;
        if (await window.bastionConfirm(form.dataset.ask)) {
            form.dataset.asked = '1';
            form.requestSubmit(submitter && submitter.form === form ? submitter : undefined);
        }
    }, true);
})();
