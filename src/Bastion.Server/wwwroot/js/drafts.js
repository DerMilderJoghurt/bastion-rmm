// Ungespeicherte Änderungen (ab 0.65.0): Entwurf in diesem Browser und Rückfrage im Bastion-Design statt der Meldung des Browsers.
// bastionDraft({ key, base, isDirty, read, apply }) → { changed(), saved(), offer() }. Formulare: data-draft="schlüssel".
// Kennwörter, Schlüssel, versteckte Felder und alles mit data-no-draft kommen nie in den Entwurf.
(() => {
    'use strict';
    const Days = 30, prefix = 'bastion-draft:', mine = `${prefix}${document.body.dataset.user || ''}:`;
    const store = {
        get(k) { try { return JSON.parse(localStorage.getItem(k)); } catch { return null; } },
        set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); return true; } catch { return false; } },
        drop(k) { try { localStorage.removeItem(k); } catch { } },
    };
    try {
        for (const k of Object.keys(localStorage)) if (k.startsWith(prefix) && !(Date.now() - (store.get(k)?.at || 0) < Days * 864e5)) store.drop(k);
    } catch { }

    const guards = [];
    const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
    const when = at => {
        const d = new Date(at), today = new Date().toDateString() === d.toDateString();
        return (today ? '' : d.toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit' }) + ' um ') + d.toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' }) + ' Uhr';
    };

    window.bastionDraft = ({ key, base, isDirty, read, apply, before }) => {
        const k = mine + key;
        let timer = 0, waiting = store.get(k), bar = null;
        const write = () => {
            clearTimeout(timer); timer = 0;
            if (isDirty()) store.set(k, { at: Date.now(), base, data: read() });
            else if (!waiting) store.drop(k);
        };
        const guard = {
            dirty: isDirty,
            write() { if (timer) write(); },
            drop() { clearTimeout(timer); timer = 0; store.drop(k); },
        };
        guards.push(guard);
        const close = () => { waiting = null; bar?.remove(); bar = null; };
        return {
            /** Nach jeder Änderung aufrufen. Wer weiterarbeitet, statt den alten Entwurf zu holen, ersetzt ihn. */
            changed() { if (isDirty()) close(); clearTimeout(timer); timer = setTimeout(write, 300); },
            /** Sofort merken, bevor die Seite selbst etwas anderes zeigt (ab 0.100.0). */
            keep() { guard.write(); },
            saved(newBase) { close(); guard.drop(); if (newBase !== undefined) base = newBase; },
            offer(host) {
                if (!waiting || same(waiting.data, read())) { if (waiting) { store.drop(k); waiting = null; } return; }
                const draft = waiting;
                bar = document.createElement('div');
                bar.className = 'notice info-box draft-bar'; bar.setAttribute('role', 'status');
                const text = document.createElement('span');
                text.textContent = `Hier gibt es nicht gespeicherte Änderungen von ${when(draft.at)}.`
                    + (same(draft.base, base) ? '' : ' Seitdem wurde etwas anderes gespeichert, der Entwurf würde das ersetzen.');
                const button = (label, cls, act) => {
                    const b = document.createElement('button');
                    b.type = 'button'; b.className = 'button small ' + cls; b.textContent = label; b.addEventListener('click', act);
                    return b;
                };
                bar.append(text, button('Verwerfen', 'secondary', () => { store.drop(k); close(); }), button('Wiederherstellen', '', () => { close(); apply(draft.data); write(); }));
                if (before) before.before(bar); else host.prepend(bar);
            },
        };
    };

    // ---- Seite verlassen ----
    const flush = () => guards.forEach(g => g.write());
    addEventListener('pagehide', flush);
    document.addEventListener('visibilitychange', () => { if (document.hidden) flush(); });
    document.addEventListener('click', async e => {
        if (e.defaultPrevented || e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        const a = e.target.closest?.('a[href]');
        if (!a || (a.target && a.target !== '_self') || a.hasAttribute('download')) return;
        const url = new URL(a.href, location.href);
        if (!/^https?:$/.test(url.protocol) || (url.pathname === location.pathname && url.search === location.search && url.hash)) return;
        const dirty = guards.filter(g => g.dirty());
        if (!dirty.length) return;
        e.preventDefault();
        const discard = 'draftDiscard' in a.dataset;
        const go = discard
            ? await window.bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })
            : await window.bastionConfirm('Seite verlassen? Deine Änderungen sind noch nicht gespeichert. Bastion merkt sie sich in diesem Browser und bietet sie dir hier beim nächsten Mal wieder an.', { ok: 'Verlassen', cancel: 'Hier bleiben' });
        if (!go) return;
        if (discard) dirty.forEach(g => g.drop()); else flush();
        guards.length = 0;
        location.href = a.href;
    });

    // ---- Formulare ----
    const skip = f => !f.name || f.disabled || ['hidden', 'password', 'file', 'submit', 'button'].includes(f.type) || f.closest('[data-no-draft], .secret-field') || /one-time-code|password/.test(f.autocomplete || '');
    document.addEventListener('DOMContentLoaded', () => document.querySelectorAll('form[data-draft]').forEach(form => {
        const fields = () => [...form.elements].filter(f => !skip(f));
        const read = () => {
            const out = {};
            for (const f of fields()) {
                if (f.type === 'checkbox' || f.type === 'radio') (out[f.name] ??= []).push(...(f.checked ? [f.value] : []));
                else out[f.name] = f.value.trim();
            }
            return out;
        };
        let base = read(), sent = false;
        const draft = window.bastionDraft({
            key: `${location.pathname}#${form.dataset.draft}`, base, read, before: form,
            isDirty: () => !sent && !same(read(), base),
            apply(data) {
                for (const f of fields()) {
                    if (!(f.name in data)) continue;
                    if (f.type === 'checkbox' || f.type === 'radio') f.checked = Array.isArray(data[f.name]) && data[f.name].includes(f.value);
                    else if (f.bastionSet) f.bastionSet(data[f.name]);
                    else f.value = String(data[f.name]);
                    f.dispatchEvent(new Event('input', { bubbles: true }));
                    f.dispatchEvent(new Event('change', { bubbles: true }));
                }
                // Steht das Formular erst nach einem Klick da, etwa bei den Notizen, zeigt die Seite es jetzt.
                form.dispatchEvent(new CustomEvent('bastion:restored', { bubbles: true }));
            },
        });
        // Lehnt der Server die Angaben ab, zeigt er sie als Fehler an und der Entwurf wird wieder angeboten.
        const sentKey = `bastion-sent:${location.pathname}#${form.dataset.draft}`;
        try {
            if (sessionStorage.getItem(sentKey)) {
                sessionStorage.removeItem(sentKey);
                if (!document.querySelector('.error:not([hidden]):not(:empty), [data-toast="error"], .toast.error')) draft.saved();
            }
        } catch { }
        draft.offer();
        // Speicherleiste der Einstellungen (set-page.js): gespeichert oder verworfen, der Entwurf ist erledigt.
        form.bastionDone = () => { base = read(); draft.saved(base); };
        form.addEventListener('input', () => draft.changed());
        form.addEventListener('change', () => draft.changed());
        form.addEventListener('reset', () => setTimeout(() => draft.changed()));
        form.addEventListener('submit', e => {
            if (e.defaultPrevented) return;
            flush(); sent = true;
            try { sessionStorage.setItem(sentKey, '1'); } catch { }
        });
    }));
})();
