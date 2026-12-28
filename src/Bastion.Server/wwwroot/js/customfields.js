// Eigene Felder an Kunde, Standort und Gerät (ab 0.29.0): Anzeige, Bearbeiten pro Zeile, Passwörter verdeckt mit Auge zum Einblenden (ab 0.30.0),
// Verlauf und Werte vom Skript (ab 0.70.2). Eingabe und Anzeige je Typ stehen in fieldinput.js.
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Icons = {
        edit: 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', ok: 'M5 12l5 5L20 7', cancel: 'M6 6l12 12M18 6L6 18',
        history: 'M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5M12 7v5l3 2',
        eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z',
        eyeOff: 'M3 3l18 18M10.6 6.1A10 10 0 0 1 12 6c6 0 10 6 10 6a17 17 0 0 1-3.2 3.7M6.6 6.6C3.9 8.3 2 12 2 12s4 6 10 6a9.7 9.7 0 0 0 4.4-1M9.9 9.9a3 3 0 0 0 4.2 4.2',
    };
    const iconButton = (d, title, click, cls = '') => { const b = el('button', 'icon-button ' + cls, svg(d)); b.type = 'button'; b.dataset.tip = title; b.setAttribute('aria-label', title); b.addEventListener('click', () => click(b)); return b; };
    const when = iso => new Date(iso).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    const Dots = '••••••••';

    bastionFresh.each('[data-cf-panel]', panel => {
        if (panel.dataset.cfBound) return;
        panel.dataset.cfBound = '1';
        const source = panel.querySelector('[data-cf-rows]');
        if (!source) return;
        let { rows, users } = JSON.parse(source.textContent);
        const body = panel.querySelector('[data-cf-body]'), table = body.closest('table');
        const canEdit = !!panel.dataset.canEdit, { scope, target } = panel.dataset, own = 'Eingetragen';
        const editing = new Map();
        const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        let grouped = rows.some(r => r.category);
        // Ein gerade gezeigtes Kennwort bleibt stehen, bis es wieder verdeckt ist.
        const redraw = () => { if (body.querySelector('[data-shown]')) setTimeout(redraw, 2000); else draw(); };
        bastionFresh.data('[data-cf-rows]', (d, e) => { if (e !== source) return; ({ rows, users } = d); grouped = rows.some(r => r.category); redraw(); });
        // Angefangene Werte als Entwurf (ab 0.70.4), Kennwörter nie.
        const open = () => [...editing].filter(([, e]) => !e.secret), typed = () => Object.fromEntries(open().map(([id, e]) => [id, e.get()]));
        const draft = !canEdit ? null : window.bastionDraft?.({
            key: `${location.pathname}#felder`, base: Object.fromEntries(rows.filter(r => r.type !== 'password').map(r => [r.id, r.own?.value ?? null])), before: table.closest('.table-scroll') || table,
            isDirty: () => open().some(([, e]) => e.get() !== e.before), read: typed,
            apply(d) { for (const r of rows) if (r.canSet && r.type !== 'password' && r.id in d) start(r, d[r.id]); },
        });
        body.addEventListener('input', () => draft?.changed());
        body.addEventListener('change', () => draft?.changed());
        const list = window.bastionFilter.attach(table, { items: () => rows, row: r => row(r), change: () => draw() });

        async function call(handler, data) {
            const res = await fetch('/custom-field-value' + (handler ? '?handler=' + handler : ''), {
                method: 'POST', headers: { RequestVerificationToken: token(), Accept: 'application/json' }, body: new URLSearchParams(data),
            }).catch(() => null);
            if (!res) return { ok: false, message: 'Keine Verbindung zum Server.' };
            return res.ok ? res.json() : { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        }

        function secret(at, targetId) {
            const span = el('span', 'cf-secret', Dots);
            if (!canEdit || !targetId) return span;
            const eye = iconButton(Icons.eye, 'Einblenden', async b => {
                const hide = () => { span.textContent = Dots; delete span.dataset.shown; b.replaceChildren(svg(Icons.eye)); };
                if (span.dataset.shown) return hide();
                const res = await call('Reveal', { scope: at, targetId, fieldId: eye.closest('tr').dataset.field });
                if (!res.ok) return window.bastionToast(res.message, 'error');
                span.textContent = res.value; span.dataset.shown = '1'; b.replaceChildren(svg(Icons.eyeOff));
                // Nach 30 Sekunden wieder verdecken.
                setTimeout(() => { if (span.isConnected && span.dataset.shown) hide(); }, 30000);
            }, 'cf-eye');
            return el('span', null, span, ' ', eye);
        }
        function value(r) {
            const v = r.own ?? r.inherited ?? r.standard;
            if (!v) return r.needed ? el('span', 'badge warn', 'Pflichtfeld, noch leer') : el('span', 'muted', '–');
            if (r.type === 'password') return r.own ? secret(scope, target) : secret(r.inherited.scope, r.inherited.id);
            const e = window.bastionField.view(r, v.value, v.text);
            if (!r.own) e.classList.add('cf-faded');
            return e;
        }
        function origin(r) {
            if (r.own) return el('span', 'badge' + (r.own.scripted ? ' info' : ''), r.own.scripted ? 'Skript' : own);
            if (r.inherited) { const from = el('span', 'cf-inherited', `Vererbt von ${r.inherited.scope === 'site' ? 'Standort' : 'Kunde'} „`, el('a', null, r.inherited.name), '“'); from.querySelector('a').href = `/${r.inherited.scope}s/${r.inherited.id}`; return from; }
            return r.standard ? el('span', 'badge cf-from', 'Standardwert') : el('span', 'muted', '–');
        }
        function changed(r) {
            const td = el('td', 'muted fine cf-when');
            if (r.own) { td.append(when(r.own.updated)); if (r.own.by && !r.own.scripted) td.append(el('div', 'fine', r.own.by)); }
            // Ein von Hand gesetzter Wert geht vor, dann läuft auch das Skript nicht mehr.
            if (r.script && !(r.own && !r.own.scripted)) {
                if (r.run?.error) { const e = el('div', 'cf-run bad', 'Skript: ' + r.run.error); e.title = `Letzter Lauf ${when(r.run.at)}`; td.append(e); }
                else td.append(el('div', 'fine', r.run ? `Skript zuletzt ${when(r.run.at)}` : 'Skript läuft beim nächsten Inventar'));
            }
            if (!td.childNodes.length) td.textContent = '–';
            return td;
        }
        function row(r) {
            const edit = editing.get(r.id), tr = el('tr', edit ? 'editing' : ''), cell = el('td', 'cf-value', edit ? edit.el : value(r));
            const name = el('td', 'cf-name', el('span', 'inf-title', r.name), r.required && el('span', 'cf-star', ' *'), r.description && el('div', 'muted fine', r.description));
            name.dataset.filter = r.name; if (r.required) name.title = 'Pflichtfeld';
            if (r.type === 'list') cell.dataset.filter = (r.own ?? r.inherited ?? r.standard)?.value ?? ''; else if (edit) cell.dataset.filter = (r.own ?? r.inherited ?? r.standard)?.text ?? '';
            const actions = el('td', 'live-actions cf-actions');
            if (edit) actions.append(iconButton(Icons.ok, 'Speichern (Enter)', () => save(r, edit.get()), 'cf-save'), iconButton(Icons.cancel, 'Abbrechen (Esc)', () => stop(r)));
            else {
                if (r.canSet) actions.append(iconButton(Icons.history, 'Verlauf', () => history(r)));
                if (canEdit && r.canSet) actions.append(iconButton(Icons.edit, r.own || !r.inherited ? 'Bearbeiten' : 'Hier einen eigenen Wert festlegen', () => start(r)));
                if (canEdit && r.own) actions.append(iconButton(Icons.trash, 'Eigenen Wert entfernen', () => clear(r), 'danger'));
            }
            tr.dataset.field = r.id;
            tr.append(name, el('td', 'muted', r.category || 'Ohne Kategorie'), cell, el('td', null, origin(r)), changed(r), actions);
            return tr;
        }
        function draw() {
            list.refresh();
            const shown = list.apply(rows), out = [];
            let last;
            for (const r of shown) {
                if (grouped && !list.sorted && shown.length === rows.length && r.category !== last) { last = r.category; const td = el('td', null, r.category || 'Ohne Kategorie'); td.colSpan = 6; out.push(el('tr', 'cf-group', td)); }
                out.push(row(r));
            }
            if (!shown.length) { const td = el('td', 'empty-row', 'Nichts passt zum Filter.'); td.colSpan = 6; out.push(el('tr', null, td)); }
            body.replaceChildren(...out);
        }
        const stop = r => { editing.delete(r.id); draw(); draft?.changed(); };
        function start(r, text) {
            const make = v => window.bastionField.input(r, v, { users, placeholder: r.type === 'password' && r.own ? 'Neues Passwort' : '' });
            const before = r.own?.value ?? (r.type === 'password' ? '' : (r.inherited ?? r.standard)?.value ?? ''), input = make(text ?? before);
            input.secret = r.type === 'password'; input.before = text === undefined ? input.get() : make(before).get();
            editing.set(r.id, input); draw(); input.focus();
        }
        async function save(r, text) {
            if (r.saving) return;
            r.saving = true;
            const res = await call('', { scope, targetId: target, fieldId: r.id, value: text });
            r.saving = false;
            if (!res.ok) { window.bastionToast(res.message, 'error'); editing.get(r.id)?.el.classList.add('invalid'); return; }
            r.own = res.updated ? { value: r.type === 'password' ? '' : res.value, text: res.display, updated: res.updated, by: res.by, scripted: false } : null;
            stop(r);
            window.bastionToast(res.message, 'ok');
        }
        async function clear(r) {
            const next = r.script ? 'Danach füllt das Skript das Feld wieder.' : r.inherited ? `Danach gilt wieder der Wert von „${r.inherited.name}“.` : r.standard ? 'Danach gilt wieder der Standardwert.' : 'Danach ist das Feld hier leer.';
            if (await window.bastionConfirm(`Eigenen Wert von „${r.name}“ entfernen? ${next}`)) await save(r, '');
        }
        async function history(r) {
            const res = await fetch(`/custom-field-value?handler=History&scope=${scope}&targetId=${target}&fieldId=${r.id}`, { headers: { Accept: 'application/json' } }).catch(() => null);
            if (!res?.ok) return window.bastionToast('Der Verlauf ließ sich nicht laden.', 'error');
            const changes = (await res.json()).rows, d = el('dialog', 'modal cf-history'), tbody = el('tbody');
            const show = v => v == null ? el('span', 'muted', 'leer') : r.type === 'password' ? el('span', 'muted', 'Passwort') : el('span', 'cf-text cf-lines', v);
            for (const c of changes) tbody.append(el('tr', null, el('td', 'muted cf-when', when(c.at)), el('td', null, c.by || '–'), el('td', null, show(c.before)), el('td', null, c.after != null && r.type === 'password' ? el('span', 'muted', 'geändert') : show(c.after))));
            if (!changes.length) { const td = el('td', 'empty-row', 'Noch keine Änderungen. Der Verlauf beginnt mit Bastion 0.70.2.'); td.colSpan = 4; tbody.append(el('tr', null, td)); }
            const t = el('table', 'devices', el('thead', null, el('tr', null, ...['Zeit', 'Wer', 'Vorher', 'Nachher'].map(h => el('th', null, h)))), tbody);
            t.dataset.cols = 'field-history';
            d.append(el('div', 'modal-body', el('div', 'modal-head', el('h2', null, `Verlauf von „${r.name}“`), iconButton(Icons.cancel, 'Schließen', () => d.close())), el('div', 'table-scroll cf-usage-scroll', t)));
            d.addEventListener('close', () => d.remove());
            document.body.append(d); d.showModal();
        }

        body.addEventListener('dblclick', e => {
            const r = rows.find(x => x.id === e.target.closest('tr[data-field]')?.dataset.field);
            if (canEdit && r?.canSet && !editing.has(r.id) && !e.target.closest('button, a, .cf-secret')) start(r);
        });
        body.addEventListener('keydown', e => {
            const r = rows.find(x => x.id === e.target.closest('tr[data-field]')?.dataset.field);
            // Eine offene Auswahlliste nimmt Enter und Esc für sich.
            if (!r || !editing.has(r.id) || e.defaultPrevented) return;
            if (e.key === 'Escape') { e.preventDefault(); stop(r); }
            // Im mehrzeiligen Text macht Enter eine neue Zeile, Strg+Enter speichert.
            else if (e.key === 'Enter' && !e.target.closest('button') && (r.type !== 'multiline' || e.ctrlKey || e.metaKey)) { e.preventDefault(); save(r, editing.get(r.id).get()); }
        });
        draw();
        draft?.offer();
    });
})();
