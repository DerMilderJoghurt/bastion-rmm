// Eigene Felder an Kunde, Standort und Gerät (ab 0.29.0): Anzeige, Bearbeiten pro Zeile, Ja/Nein als Schalter,
// Passwörter verdeckt mit Auge zum Einblenden (ab 0.30.0).
(() => {
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const I = {
        edit: 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        ok: 'M5 12l5 5L20 7', cancel: 'M6 6l12 12M18 6L6 18',
        eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z',
        eyeOff: 'M3 3l18 18M10.6 6.1A10 10 0 0 1 12 6c6 0 10 6 10 6a17 17 0 0 1-3.2 3.7M6.6 6.6C3.9 8.3 2 12 2 12s4 6 10 6a9.7 9.7 0 0 0 4.4-1M9.9 9.9a3 3 0 0 0 4.2 4.2',
    };
    const toast = (t, k) => window.bastionToast ? window.bastionToast(t, k) : console.log(t);
    const fmt = iso => iso ? new Date(iso).toLocaleString('de-DE', { dateStyle: 'medium', timeStyle: 'medium' }) : '';
    const Dots = '••••••••';

    document.querySelectorAll('[data-cf-panel]:not([data-cf-bound])').forEach(panel => {
        panel.dataset.cfBound = '1';
        const dataEl = panel.querySelector('[data-cf-rows]');
        if (!dataEl) return;
        const rows = JSON.parse(dataEl.textContent);
        const body = panel.querySelector('[data-cf-body]');
        const canEdit = !!panel.dataset.canEdit;
        const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const editing = new Set();

        async function call(handler, data) {
            const res = await fetch('/custom-field-value' + (handler ? '?handler=' + handler : ''), {
                method: 'POST', headers: { RequestVerificationToken: token, Accept: 'application/json' }, body: new URLSearchParams(data),
            }).catch(() => null);
            if (!res) return { ok: false, message: 'Keine Verbindung zum Server.' };
            return res.ok ? res.json() : { ok: false, message: 'Fehler ' + res.status };
        }

        function valueView(r) {
            if (r.ownSet) {
                if (r.type === 'bool') return `<span class="badge cf-bool ${r.own === 'true' ? 'yes' : 'no'}">${r.own === 'true' ? 'Ja' : 'Nein'}</span>`;
                if (r.type === 'password') return `<span class="cf-secret" data-secret>${Dots}</span> <button type="button" class="icon-button cf-eye" data-reveal="own" data-tip="Einblenden">${ico(I.eye)}</button>`;
                return `<span class="cf-text">${esc(r.display)}</span>`;
            }
            if (r.inherited == null) return '<span class="muted">–</span>';
            const eye = r.type === 'password' && r.inheritedTarget ? ` <button type="button" class="icon-button cf-eye" data-reveal="inherited" data-tip="Einblenden">${ico(I.eye)}</button>` : '';
            const val = r.type === 'bool' ? `<span class="badge cf-bool ${r.inherited === 'Ja' ? 'yes' : 'no'} faded">${esc(r.inherited)}</span>`
                : r.type === 'password' ? `<span class="cf-secret muted" data-secret>${Dots}</span>` : `<span class="muted">${esc(r.inherited)}</span>`;
            return `${val}${eye} <span class="badge cf-from" data-tip="Kein eigener Wert, es gilt der Wert von hier">${esc(r.inheritedFrom)}</span>`;
        }

        function valueEdit(r) {
            const v = esc(r.own);
            switch (r.type) {
                case 'bool':
                    return `<label class="asg-switch cf-switch"><input type="checkbox" role="switch" data-cf-input ${r.own === 'true' ? 'checked' : ''} /><span class="asg-switch-track"></span><span data-cf-switch-label>${r.own === 'true' ? 'Ja' : 'Nein'}</span></label>`;
                case 'list':
                    return `<select class="select" data-cf-input><option value="">Bitte wählen</option>${r.options.map(o => `<option ${o === r.own ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
                case 'date':
                    return `<input type="date" value="${v}" data-cf-input />`;
                case 'password':
                    return `<span class="cf-pass"><input type="password" autocomplete="new-password" maxlength="500" placeholder="${r.ownSet ? 'Neues Passwort' : 'Passwort'}" data-cf-input />
                        <button type="button" class="icon-button" data-toggle-pass data-tip="Einblenden">${ico(I.eye)}</button></span>`;
                default:
                    return `<input type="text" inputmode="${r.type === 'number' ? 'decimal' : 'text'}" maxlength="2000" value="${r.type === 'number' && r.ownSet ? esc(r.display) : v}" data-cf-input autocomplete="off" />`;
            }
        }

        function rowHtml(r) {
            const ed = editing.has(r.id);
            const actions = !canEdit ? '' : ed
                ? `<button type="button" class="icon-button cf-save" data-act="save" data-tip="Speichern (Enter)">${ico(I.ok)}</button>
                   <button type="button" class="icon-button" data-act="cancel" data-tip="Abbrechen (Esc)">${ico(I.cancel)}</button>`
                : `<button type="button" class="icon-button" data-act="edit" data-tip="Bearbeiten">${ico(I.edit)}</button>
                   ${r.ownSet ? `<button type="button" class="icon-button danger" data-act="clear" data-tip="Eigenen Wert entfernen">${ico(I.trash)}</button>` : ''}`;
            return `<tr data-field="${r.id}" class="${ed ? 'editing' : ''}">
                <td class="cf-name">${esc(r.name)}${r.description ? `<div class="muted fine">${esc(r.description)}</div>` : ''}</td>
                <td><span class="badge cf-type">${esc(r.typeLabel)}</span></td>
                <td class="cf-value">${ed ? valueEdit(r) : valueView(r)}</td>
                <td class="muted fine cf-when">${r.ownSet && !ed ? esc(fmt(r.updated)) : ''}</td>
                <td class="cf-actions">${actions}</td>
            </tr>`;
        }
        const draw = () => { body.innerHTML = rows.map(rowHtml).join(''); };
        const rowOf = el => rows.find(r => r.id === el.closest('tr').dataset.field);
        draw();

        async function save(r, value) {
            const res = await call('', { scope: panel.dataset.scope, targetId: panel.dataset.target, fieldId: r.id, value });
            if (!res.ok) { toast(res.message, 'error'); body.querySelector(`tr[data-field="${r.id}"] [data-cf-input]`)?.classList.add('invalid'); return; }
            r.ownSet = !!res.updated;
            r.own = r.type === 'password' ? '' : res.value;
            r.display = res.display;
            r.updated = res.updated;
            editing.delete(r.id);
            draw();
            toast(res.message, 'ok');
        }
        function startEdit(r) {
            editing.add(r.id);
            draw();
            const input = body.querySelector(`tr[data-field="${r.id}"] [data-cf-input]`);
            input?.focus();
        }

        body.addEventListener('click', async e => {
            const btn = e.target.closest('[data-act], [data-reveal], [data-toggle-pass]');
            if (!btn) return;
            const r = rowOf(btn);
            if (btn.dataset.togglePass !== undefined) {
                const input = btn.parentElement.querySelector('input');
                input.type = input.type === 'password' ? 'text' : 'password';
                btn.innerHTML = ico(input.type === 'password' ? I.eye : I.eyeOff);
                return;
            }
            if (btn.dataset.reveal) {
                const span = btn.closest('td').querySelector('[data-secret]');
                if (span.dataset.shown) { span.textContent = Dots; delete span.dataset.shown; btn.innerHTML = ico(I.eye); return; }
                const own = btn.dataset.reveal === 'own';
                const res = await call('Reveal', own
                    ? { scope: panel.dataset.scope, targetId: panel.dataset.target, fieldId: r.id }
                    : { scope: r.inheritedScope, targetId: r.inheritedTarget, fieldId: r.id });
                if (!res.ok) { toast(res.message, 'error'); return; }
                span.textContent = res.value;
                span.dataset.shown = '1';
                btn.innerHTML = ico(I.eyeOff);
                // Nach 30 Sekunden wieder verdecken.
                setTimeout(() => { if (span.isConnected && span.dataset.shown) { span.textContent = Dots; delete span.dataset.shown; btn.innerHTML = ico(I.eye); } }, 30000);
                return;
            }
            switch (btn.dataset.act) {
                case 'edit': startEdit(r); break;
                case 'cancel': editing.delete(r.id); draw(); break;
                case 'clear':
                    if (window.bastionConfirm && !await window.bastionConfirm(`Eigenen Wert von „${r.name}“ entfernen? Danach gilt wieder der geerbte Wert.`, { title: 'Wert entfernen', ok: 'Entfernen' })) return;
                    save(r, '');
                    break;
                case 'save': {
                    const input = btn.closest('tr').querySelector('[data-cf-input]');
                    if (r.type === 'password' && input.value === '') { editing.delete(r.id); draw(); return; }
                    save(r, r.type === 'bool' ? (input.checked ? 'true' : 'false') : input.value);
                    break;
                }
            }
        });
        body.addEventListener('change', e => {
            if (e.target.matches('.cf-switch input')) e.target.closest('label').querySelector('[data-cf-switch-label]').textContent = e.target.checked ? 'Ja' : 'Nein';
        });
        body.addEventListener('keydown', e => {
            if (!e.target.closest('[data-cf-input]')) return;
            const tr = e.target.closest('tr');
            if (e.key === 'Enter') { e.preventDefault(); tr.querySelector('[data-act="save"]')?.click(); }
            else if (e.key === 'Escape') { e.preventDefault(); tr.querySelector('[data-act="cancel"]')?.click(); }
        });
        // Doppelklick auf eine Zeile bearbeitet sie.
        if (canEdit) body.addEventListener('dblclick', e => {
            const tr = e.target.closest('tr[data-field]');
            if (tr && !tr.classList.contains('editing') && !e.target.closest('button')) startEdit(rowOf(tr));
        });
    });
})();
