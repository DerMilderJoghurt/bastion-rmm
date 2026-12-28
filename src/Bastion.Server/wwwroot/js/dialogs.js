// Klick in den leeren Bereich schließt jedes Fenster (ab 0.70.2). Gilt von selbst für jedes <dialog>, das mit showModal() aufgeht.
// Ungespeicherte Eingaben bleiben dabei als Entwurf in diesem Browser und stehen beim nächsten Öffnen wieder da, ohne Kennwörter und Dateien.
//   data-once="Text"   zeigt etwas, das es kein zweites Mal gibt, etwa ein neues Token: Vor dem Schließen kommt eine Rückfrage mit diesem Text
//   data-no-dirty      am Fenster, Formular oder Feld: Eingaben hier sind kein Entwurf wert
//   dialog.bastionState = { dirty(), read(), apply(data) }   Stand, der in keinem Feld steht (Reihenfolge, Auswahl per Knopf)
// Der Klick wirkt sonst wie Esc: erst „cancel“, dann „close“.
(() => {
    'use strict';
    const Fields = 'input, textarea, select', Save = 'button[type=submit], .modal-actions .button:not(.secondary):not(.ghost)';
    const Popups = ':popover-open, .pk-pop, .asg-picker-menu:not([hidden]), .asg-suggest:not([hidden]), .asg-dd-menu:not([hidden]), .ctx-menu:not([hidden]), dialog details.menu[open]';
    const prefix = `bastion-draft:${document.body.dataset.user || ''}:dialog:`;
    const value = f => f.type === 'checkbox' || f.type === 'radio' ? f.checked : f.value;
    const counts = f => !f.disabled && !['search', 'hidden', 'submit', 'button', 'password', 'file'].includes(f.type) && !/one-time-code|password/.test(f.autocomplete || '')
        && !f.closest('[data-no-dirty], [data-no-draft], .secret-field, [data-col-filter], .asg-combo, .asg-picker, .pk-pop');
    const first = new WeakMap(), touched = new WeakMap(), kept = new WeakSet();
    const dialogOf = e => e.target instanceof Element ? e.target.closest('dialog') : null;
    const store = {
        get(k) { try { return JSON.parse(localStorage.getItem(k)); } catch { return null; } },
        set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch { } },
        drop(k) { try { localStorage.removeItem(k); } catch { } },
    };

    // Was vor der ersten Eingabe in den Feldern stand
    const note = d => { for (const f of d.querySelectorAll(Fields)) if (!first.has(f)) first.set(f, value(f)); };
    const touch = (d, f) => (touched.get(d) ?? touched.set(d, new Set()).get(d)).add(f);
    for (const kind of ['focusin', 'pointerdown']) document.addEventListener(kind, e => { const d = dialogOf(e); if (d) note(d); }, true);
    for (const kind of ['input', 'change']) document.addEventListener(kind, e => {
        const d = dialogOf(e);
        // Auswahllisten meldet combo.js selbst, sonst zählt nur, was jemand wirklich eingegeben hat.
        if (d && e.target.matches(Fields) && (e.isTrusted || e.target.matches('select'))) touch(d, e.target);
    }, true);
    function forget(d) {
        touched.delete(d);
        d.querySelectorAll(Fields).forEach(f => first.delete(f));
    }

    // ---- Entwurf ----
    /** Dasselbe Fenster für dasselbe Gerät, denselben Kunden usw.: Seite, Name des Fensters und Überschrift. */
    const keyOf = d => `${prefix}${location.pathname}#${d.id || d.className.replace(/\s+/g, '.')}#${d.querySelector('h2')?.textContent.trim().slice(0, 120) || ''}`;
    /** Felder mit einem Namen, der beim nächsten Öffnen derselbe ist. */
    function named(d) {
        const seen = new Map(), out = new Map();
        for (const f of d.querySelectorAll(Fields)) {
            if (!counts(f)) continue;
            const name = f.name || f.id || Object.keys(f.dataset).join('.') || f.placeholder || f.type, n = seen.get(name) || 0;
            seen.set(name, n + 1);
            out.set(`${name}~${n}`, f);
        }
        return out;
    }
    const useful = d => !d.matches('.ask-modal, [data-no-dirty], [data-once]') && !!d.querySelector(Save);
    function changes(d) {
        const own = touched.get(d) ?? new Set();
        return [...named(d)].filter(([, f]) => own.has(f) && first.has(f) && value(f) !== first.get(f)).map(([k, f]) => [k, first.get(f), value(f)]);
    }
    function keep(d) {
        if (!useful(d)) return;
        const fields = changes(d), state = d.bastionState?.dirty() ? d.bastionState.read() : undefined;
        if (!fields.length && state === undefined) return;
        store.set(keyOf(d), { at: Date.now(), fields, state });
        kept.add(d);
        window.bastionToast?.('Deine Eingaben sind noch nicht gespeichert. Sie stehen wieder da, wenn du das Fenster öffnest.', 'info');
    }
    function put(f, v) {
        if (f.type === 'checkbox' || f.type === 'radio') f.checked = v; else if (f.bastionSet) f.bastionSet(v); else f.value = v;
        if (f.type === 'radio' && !v) return;
        f.dispatchEvent(new Event('input', { bubbles: true }));
        f.dispatchEvent(new Event('change', { bubbles: true }));
    }
    async function restore(d) {
        const key = keyOf(d), draft = useful(d) && store.get(key);
        if (!draft) return;
        // Manche Fenster füllen sich erst nach dem Öffnen. Steht dort inzwischen etwas anderes, passt der Entwurf nicht mehr.
        const every = pick => { const now = named(d); return draft.fields.every(([k, was, v]) => now.has(k) && value(now.get(k)) === pick(was, v)); };
        // Bleibt das Fenster in der Seite, stehen die Eingaben sogar noch in den Feldern.
        const there = () => draft.fields.length > 0 && every((was, v) => v), fits = () => every(was => was);
        for (const wait of [0, 200, 800, 2000]) {
            if (wait) await new Promise(done => setTimeout(done, wait));
            // Wartet das Fenster noch auf Angaben vom Gerät, kommen manche Felder erst danach.
            while (d.open && d.querySelector('.area-wait')) await new Promise(done => setTimeout(done, 200));
            if (!d.open || touched.get(d)?.size || keyOf(d) !== key) return;
            const same = there();
            if (!same && !fits()) continue;
            note(d);
            if (same) for (const [k, was] of draft.fields) { const f = named(d).get(k); first.set(f, was); touch(d, f); }
            else for (const [k, , v] of draft.fields) { const f = named(d).get(k); if (f) { touch(d, f); put(f, v); } }
            if (draft.state !== undefined) d.bastionState?.apply(draft.state);
            const bar = document.createElement('div'), text = document.createElement('span'), undo = document.createElement('button');
            bar.className = 'notice info-box draft-bar'; bar.setAttribute('role', 'status');
            text.textContent = 'Deine nicht gespeicherten Eingaben vom letzten Mal sind wieder da.';
            undo.type = 'button'; undo.className = 'button small secondary'; undo.textContent = 'Verwerfen';
            undo.addEventListener('click', () => {
                store.drop(key); bar.remove();
                for (const [k, was] of draft.fields) { const f = named(d).get(k); if (f) put(f, was); }
                forget(d);
                if (draft.state !== undefined) d.close();
            });
            bar.append(text, undo);
            const head = d.querySelector('.modal-head');
            if (head) head.after(bar); else d.prepend(bar);
            d.addEventListener('close', () => bar.remove(), { once: true });
            return;
        }
        store.drop(key);
    }
    new MutationObserver(list => {
        for (const m of list) if (m.target instanceof HTMLDialogElement && m.target.open && m.target.matches(':modal')) restore(m.target);
    }).observe(document.documentElement, { subtree: true, attributeFilter: ['open'] });
    // „close“ und „cancel“ gehen nicht nach oben, beim Einfangen kommen sie trotzdem hier vorbei.
    document.addEventListener('cancel', e => { if (e.isTrusted && e.target instanceof HTMLDialogElement) keep(e.target); }, true);
    document.addEventListener('close', e => {
        const d = e.target;
        if (!(d instanceof HTMLDialogElement)) return;
        // Gespeichert oder abgebrochen: Dann ist auch der Entwurf erledigt.
        if (!kept.delete(d) && useful(d)) store.drop(keyOf(d));
        forget(d);
    }, true);

    // ---- Klick daneben ----
    async function leave(d) {
        if (d.dataset.once && !await window.bastionConfirm(d.dataset.once, { title: 'Fenster schließen?', ok: 'Schließen', cancel: 'Offen lassen' })) return;
        if (!d.open) return;
        keep(d);
        if (d.dispatchEvent(new Event('cancel', { cancelable: true }))) d.close();
    }
    const beside = (d, e) => { const r = d.getBoundingClientRect(); return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom; };
    // Nur ein Klick, der auch neben dem Fenster begonnen hat: Beim Markieren von Text endet die Maus oft dort.
    // Eine offene Auswahlliste geht zuerst zu, das Fenster erst beim nächsten Klick.
    let from = null;
    window.addEventListener('pointerdown', e => { from = !e.button && e.target instanceof HTMLDialogElement && beside(e.target, e) && !document.querySelector(Popups) ? e.target : null; }, true);
    document.addEventListener('click', e => {
        const d = from; from = null;
        if (d && e.target === d && d.open && d.matches(':modal') && beside(d, e)) leave(d);
    });
    /** Für Leisten am Rand, die kein <dialog> sind: Klick in den leeren Bereich der Seite schließt sie. Knöpfe und Links dort tun weiter ihre Arbeit. Ergebnis: Funktion zum Abmelden. */
    window.bastionAway = (box, close) => {
        let start = null;
        const free = t => t instanceof Element && t.isConnected && !box.contains(t) && !t.closest('dialog, .toast, .overlay, a, button, input, select, textarea, label, summary, [role="button"], tr[data-href], .row-link') && !document.querySelector('dialog:modal, ' + Popups);
        const down = e => { start = !e.button && free(e.target) ? e.target : null; }, click = e => { if (start && free(e.target)) close(); start = null; };
        window.addEventListener('pointerdown', down, true); document.addEventListener('click', click, true);
        return () => { window.removeEventListener('pointerdown', down, true); document.removeEventListener('click', click, true); };
    };
    // Dialoge für Anlegen und Bearbeiten: data-values (JSON, Feldname → Wert) füllt das Formular, ohne Werte ist es leer.
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-edit-dialog]'), d = b && document.getElementById(b.dataset.editDialog), form = d?.querySelector('form');
        if (!form) return;
        form.reset();
        form.querySelectorAll('input[type=hidden]:not([name="__RequestVerificationToken"])').forEach(i => i.value = '');
        for (const [name, value] of Object.entries(JSON.parse(b.dataset.values || '{}'))) {
            const field = form.elements[name];
            if (!field) continue;
            if (field.type === 'checkbox') field.checked = value === true; else field.value = value ?? '';
        }
        d.querySelector('[data-dialog-title]').textContent = b.dataset.title;
        d.onclick = x => { if (x.target.closest('[data-close-dialog]') && d.open) d.close(); };
        d.showModal();
        form.querySelector('input:not([type=hidden])')?.focus();
    });
    /** Nach dem Speichern, wenn das Fenster offen bleibt. */
    window.bastionDialogSaved = d => { forget(d); store.drop(keyOf(d)); };
})();
