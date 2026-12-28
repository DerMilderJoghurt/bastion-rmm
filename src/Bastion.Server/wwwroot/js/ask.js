// Rückfragen im Bastion-Design statt Browserdialog (ab 0.25.0).
// bastionConfirm(text, opts) → Promise<bool>, bastionPrompt(text, value, opts) → Promise<string|null>, bastionAlert(text, opts) → Promise.
// opts.items = Zeilen einer Liste unter dem Text, bei allen Arten.
// Formulare mit data-ask="Frage" fragen vor dem Absenden nach.
(() => {
    // Die Wörter stehen auch in der Sprachdatei. Auf Deutsch steht das Verb am Ende der Frage, auf Englisch am Anfang.
    const Harm = ['löschen', 'entfernen', 'widerrufen', 'deinstallieren', 'beenden', 'ausschalten', 'stoppen', 'zurücksetzen', 'überschreiben', 'deaktivieren', 'entziehen', 'stilllegen'];
    const Danger = new RegExp(`(?<!\\p{L})(?:${Harm.join('|')})(?!\\p{L})`, 'iu');
    const Verbs = ['löschen', 'entfernen', 'widerrufen', 'deinstallieren', 'beenden', 'ausschalten', 'stoppen', 'zurücksetzen', 'überschreiben', 'deaktivieren', 'herunterfahren', 'neu starten', 'aktualisieren', 'installieren', 'erzeugen', 'einrichten', 'anhalten', 'speichern', 'wiederherstellen', 'scharfschalten', 'stilllegen'];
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
        const verb = Verbs.find(v => t.endsWith(v) || t.startsWith(v + ' '));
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
        let choice = job.value;
        if (job.opts.items?.length) {
            const ul = document.createElement('ul'); ul.className = 'ask-items'; ul.tabIndex = 0;
            for (const text of job.opts.items) { const li = document.createElement('li'); li.textContent = text; ul.append(li); }
            actions.before(ul);
        }
        if (job.kind === 'choose') {
            d.classList.add('ask-choose');
            const set = document.createElement('fieldset'); set.className = 'ask-choices';
            if (job.opts.legend) { const l = document.createElement('legend'); l.textContent = job.opts.legend; set.append(l); }
            for (const c of job.opts.choices) {
                const label = document.createElement('label'), radio = document.createElement('input'), box = document.createElement('span'), strong = document.createElement('strong'), hint = document.createElement('span');
                label.className = 'ask-choice' + (c.danger ? ' danger' : '');
                radio.type = 'radio'; radio.name = 'ask-choice'; radio.checked = c.value === choice;
                radio.addEventListener('change', () => { choice = c.value; ok.classList.toggle('danger-solid', !!c.danger); });
                strong.textContent = c.label; hint.className = 'muted fine'; hint.textContent = c.hint || '';
                box.append(strong, hint); label.append(radio, box); set.append(label);
            }
            actions.before(set);
        }
        let tick = null;
        if (job.opts.check) {
            const label = document.createElement('label'), box = document.createElement('span'), strong = document.createElement('strong'), hint = document.createElement('span');
            tick = document.createElement('input'); tick.type = 'checkbox'; label.className = 'ask-choice ask-check';
            strong.textContent = job.opts.check.label; hint.className = 'muted fine'; hint.textContent = job.opts.check.hint || '';
            box.append(strong, hint); label.append(tick, box); actions.before(label);
        }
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
            job.resolve(job.kind === 'confirm' ? (tick ? yes && { checked: tick.checked } : yes) : job.kind === 'choose' ? (yes ? choice : null) : job.kind === 'prompt' ? (yes && !job.opts.readOnly ? input.value.trim() || (job.opts.empty ? '' : null) : null) : undefined);
            next();
        });
        // Fenster mit offenem Dialog (z. B. Installations-Dialog): neuen Dialog darüberlegen.
        document.body.append(d);
        d.showModal();
        if (job.kind === 'prompt') { input.focus(); input.select(); } else ok.focus();
    }

    /**
     * Rückfrage mit Auswahl (ab 0.70.1): opts.choices = [{ value, label, hint, danger }].
     * Ergibt den gewählten Wert oder null beim Abbrechen.
     */
    window.bastionChoose = (text, opts) => show('choose', text, opts.value ?? opts.choices[0].value, opts);
    /** Mit opts.check = { label, hint } steht ein Kästchen im Fenster (ab 0.106.0), das Ergebnis ist dann { checked } oder false. */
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
        if (await window.bastionConfirm(form.dataset.ask, { ok: form.dataset.askOk })) {
            form.dataset.asked = '1';
            form.requestSubmit(submitter && submitter.form === form ? submitter : undefined);
        }
    }, true);
})();
