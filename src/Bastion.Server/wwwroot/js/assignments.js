// Zuweisungen (ab 0.28.0): Liste und alles, was mehrere Seiten brauchen, etwa Auswahlfelder, Ausnahmen und „Ausnehmen“. Der Editor steht in assignment-editor.js.
(() => {
    'use strict';
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const toast = (text, kind) => window.bastionToast(text, kind);
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const Icons = {
        caret: 'M6 9l6 6 6-6', check: 'M5 12l5 5L20 7', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', device: 'M3 4h18v12H3zM8 20h8M12 16v4',
        customer: 'M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16M8 10h4M8 14h4', site: 'M12 21s-7-6.2-7-12a7 7 0 0 1 14 0c0 5.8-7 12-7 12zM12 11a2 2 0 1 0 0-4 2 2 0 0 0 0 4z',
        tag: 'M3 12V4h8l10 10-8 8zM7.5 7.5h.01', rule: 'M4 6h10M4 12h16M4 18h7M17 4l3 2-3 2', out: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12',
        open: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', export: 'M12 4v11M7 10l5 5 5-5M5 20h14',
    };
    const MaxShown = 200, offline = { ok: false, message: 'Keine Verbindung zum Server.' };
    const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;

    /** json = Daten als JSON statt als Formular, type „text“ liefert den Text der Antwort. */
    async function post(handler, data, json = false, path = location.pathname, type = 'json') {
        const res = await fetch(path + '?handler=' + handler, {
            method: 'POST',
            headers: { Accept: type === 'text' ? 'text/html' : 'application/json', RequestVerificationToken: token, ...(json ? { 'Content-Type': 'application/json' } : {}) },
            body: json ? JSON.stringify(data) : data instanceof FormData ? data : new URLSearchParams(data),
        });
        if (res.status === 403) return { ok: false, message: window.bastionDenied() };
        if (res.redirected) return { ok: false, message: 'Du bist nicht mehr angemeldet. Bitte die Seite neu laden.' };
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return type === 'text' ? res.text() : res.json();
    }
    const get = url => fetch(url, { cache: 'no-store', headers: { Accept: 'application/json' } }).then(r => r.ok && !r.redirected ? r.json() : null, () => null);

    /** Dialog aus HTML, räumt sich beim Schließen selbst weg. */
    function dialog(html, cls = 'modal wide') {
        const d = document.createElement('dialog');
        d.className = cls;
        d.innerHTML = html;
        document.body.append(d);
        d.addEventListener('close', () => d.remove());
        d.addEventListener('click', e => { if (e.target.closest('[data-cancel]')) d.close(); });
        d.showModal();
        return d;
    }

    // --- Auswahl mit Chips, Suche direkt im Feld, Liste mit Haken, bleibt beim Auswählen offen ---
    function picker(box, items, selected, opts) {
        const chips = [...selected].map(id => items.find(i => i.id === id) || (opts.free ? { id, name: id } : null)).filter(Boolean);
        const off = !!opts.disabled;
        box.classList.toggle('disabled', off);
        box._q = box._q || '';
        const single = !!opts.single;
        box.innerHTML = `
            <div class="asg-picker-field">
                ${chips.map(c => `<span class="tag">${esc(c.name)}${off ? '' : `<button type="button" data-pick-remove="${esc(c.id)}" aria-label="${esc(c.name)} entfernen">×</button>`}</span>`).join('')}
                <input type="text" class="asg-picker-input" placeholder="${esc(chips.length ? '' : opts.placeholder)}" value="${esc(box._q)}" autocomplete="off" ${off ? 'disabled' : ''} />
                ${chips.length && !off ? `<button type="button" class="asg-picker-clear" data-clear aria-label="Auswahl leeren" data-tip="Auswahl leeren">×</button>` : ''}
                <span class="asg-picker-caret">${ico(Icons.caret)}</span>
            </div>
            <div class="asg-picker-menu" ${box._open && !off ? '' : 'hidden'} role="listbox"><div class="asg-picker-list"></div></div>`;
        if (off) { box._open = false; return; }
        const field = box.querySelector('.asg-picker-field');
        const input = field.querySelector('input');
        const menu = box.querySelector('.asg-picker-menu');
        const listEl = menu.querySelector('.asg-picker-list');
        let active = 0;
        function fill() {
            const t = box._q.trim().toLowerCase();
            const all = items.filter(i => !t || i.name.toLowerCase().includes(t) || (i.sub || '').toLowerCase().includes(t)), shown = all.slice(0, MaxShown);
            if (opts.free && t && !items.some(i => i.name.toLowerCase() === t)) shown.push({ id: box._q.trim(), name: `„${box._q.trim()}“ neu` });
            active = Math.min(active, Math.max(0, shown.length - 1));
            listEl.innerHTML = shown.length
                ? shown.map((i, n) => `<button type="button" class="asg-picker-opt ${selected.has(i.id) ? 'on' : ''} ${n === active ? 'active' : ''}" data-id="${esc(i.id)}" role="option">
                    <span class="asg-dd-check">${selected.has(i.id) ? ico(Icons.check) : ''}</span>${esc(i.name)}${i.sub ? ` <span class="muted fine">${esc(i.sub)}</span>` : ''}</button>`).join('') + (all.length > shown.length ? `<p class="muted fine">${all.length - shown.length} weitere, bitte tippen.</p>` : '')
                : `<p class="muted fine">${opts.free && !t ? 'Eintippen und mit Enter übernehmen.' : 'Nichts gefunden.'}</p>`;
            window.bastionFloat(menu, field);
        }
        const open = () => { box._open = true; menu.hidden = false; fill(); };
        if (box._open) fill();
        const toggle = id => {
            if (single) { selected.clear(); selected.add(id); box._open = false; box._q = ''; }
            else if (selected.has(id)) selected.delete(id); else { selected.add(id); if (opts.free) box._q = ''; }
            opts.onChange();
        };
        field.addEventListener('mousedown', e => {
            if (e.target.closest('[data-pick-remove], [data-clear]')) return;
            if (e.target !== input) e.preventDefault();
            input.focus();
            if (menu.hidden) open(); else if (e.target !== input) { box._open = false; menu.hidden = true; }
        });
        field.addEventListener('click', e => {
            const rm = e.target.closest('[data-pick-remove]');
            if (rm) { selected.delete(rm.dataset.pickRemove); opts.onChange(); return; }
            if (e.target.closest('[data-clear]')) { selected.clear(); box._q = ''; opts.onChange(); }
        });
        input.addEventListener('input', () => { box._q = input.value; active = 0; open(); });
        input.addEventListener('keydown', e => {
            const opts2 = [...listEl.querySelectorAll('[data-id]')];
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                if (menu.hidden) { open(); return; }
                active = (active + (e.key === 'ArrowDown' ? 1 : -1) + opts2.length) % Math.max(1, opts2.length);
                opts2.forEach((o, n) => o.classList.toggle('active', n === active));
                opts2[active]?.scrollIntoView({ block: 'nearest' });
            } else if (e.key === 'Enter') {
                e.preventDefault();
                if (opts2[active]) toggle(opts2[active].dataset.id);
            } else if (e.key === 'Escape') {
                box._open = false; menu.hidden = true;
            } else if (e.key === 'Backspace' && input.value === '' && selected.size) {
                selected.delete([...selected].pop()); opts.onChange();
            }
        });
        listEl.addEventListener('mousedown', e => e.preventDefault());
        listEl.addEventListener('click', e => { const o = e.target.closest('[data-id]'); if (o) toggle(o.dataset.id); });
    }
    document.addEventListener('mousedown', e => {
        document.querySelectorAll('.asg-picker').forEach(p => {
            if (p._open && !p.contains(e.target)) { p._open = false; p._q = ''; const m = p.querySelector('.asg-picker-menu'); if (m) m.hidden = true; const i = p.querySelector('.asg-picker-input'); if (i) i.value = ''; }
        });
    });
    // ---------------- Ausnahmen ----------------
    const Kinds = { device: ['Gerät', 'Gerät wählen …'], customer: ['Kunde', 'Kunden wählen …'], site: ['Standort', 'Standort wählen …'], tag: ['Tag', 'Tag wählen oder eintippen …'], rule: ['Zuweisung', 'Zuweisung wählen …'] };
    const keyOf = e => e.kind === 'tag' ? 'tag:' + e.tag.trim().toLowerCase() : `${e.kind}:${e.id}`;
    /**
     * Liste der Ausnahmen zum Bearbeiten, in der Zuweisung und in den Einstellungen. list wird direkt verändert, items = { device, customer, site, tag, rule } mit { id, name, sub }.
     * globals = Ausnahmen aus den Einstellungen, nur zum Ansehen. Auch für „Nur bei“ an eigenen Feldern: notes = false lässt Notiz und Namen weg, words ändert die Beschriftungen.
     * removeGlobal(e) = löscht eine globale Ausnahme, ohne die Angabe fehlt der Knopf.
     * switches = je Ausnahme und für alle markierten zwei Schalter, ob sie für Zuweisungen und für Check-Pakete gilt.
     */
    function exceptions(box, { list, items, globals = [], canEdit, onChange, empty = 'Noch keine Ausnahmen.', notes = true, words = {}, switches = false, removeGlobal }) {
        const W = { what: 'Was soll ausgenommen werden?', remove: 'Ausnahme entfernen', one: 'Ausnahme', many: 'Ausnahmen', off: 'Solange sie ausgeschaltet ist, nimmt sie nichts aus', ...words };
        const marked = new Set();
        const Scopes = { forRules: 'Zuweisungen', forPackages: 'Check-Pakete' }, on = (e, k) => e[k] !== false;
        const toggle = (attr, k, checked, label) => `<label class="asg-switch asg-ex-switch"><input type="checkbox" role="switch" ${attr}="${k}" ${checked ? 'checked' : ''} aria-label="${esc(label)}" /><span class="asg-switch-track"></span> ${Scopes[k]}</label>`;
        const set = (e, k, value) => { if (value) delete e[k]; else e[k] = false; };
        const reach = e => on(e, 'forRules') && on(e, 'forPackages') ? 'Gilt für alle Zuweisungen und Check-Pakete' : on(e, 'forRules') ? 'Gilt für alle Zuweisungen' : 'Gilt für alle Check-Pakete';
        box.innerHTML = (canEdit ? `<div class="asg-ex-bar" hidden><label class="check"><input type="checkbox" data-ex-all aria-label="Alle markieren" /> <span data-ex-count></span></label>${switches ? `<span class="asg-ex-many" hidden>${Object.keys(Scopes).map(k => toggle('data-ex-many', k, false, `${Scopes[k]} für alle markierten`)).join('')}</span>` : ''}<button type="button" class="button small danger" data-ex-del-marked hidden>${ico(Icons.trash)} <span></span></button></div>` : '') + '<ul class="asg-ex-list"></ul>' + (canEdit ? `<div class="asg-ex-new"><select class="select" aria-label="${W.what}">${Object.entries(Kinds).map(([k, [label]]) => `<option value="${k}">${label}</option>`).join('')}</select><div class="asg-picker"></div></div>` : '');
        const ul = box.querySelector('ul'), kind = box.querySelector('select'), add = box.querySelector('.asg-ex-new .asg-picker');
        const nameOf = e => e.kind === 'tag' ? e.tag : items[e.kind].find(x => x.id === e.id)?.name || '(gelöscht)';
        const sub = e => e.kind === 'rule' && items.rule.find(x => x.id === e.id)?.active === false ? `<span class="badge warn" data-tip="${W.off}">Inaktiv</span>` : esc(items[e.kind].find(x => x.id === e.id)?.sub || '');
        const line = (e, global) => `<li data-ex="${esc(keyOf(e))}" class="${global ? 'global' : ''}">${canEdit ? global ? '<span class="asg-ex-sel"></span>' : `<input type="checkbox" class="asg-ex-sel" data-ex-sel ${marked.has(keyOf(e)) ? 'checked' : ''} aria-label="${esc(nameOf(e))} markieren" />` : ''}<span class="asg-dev-ico" data-tip="${Kinds[e.kind][0]}">${ico(Icons[e.kind])}</span>
            <span class="asg-ex-name">${e.kind === 'tag' ? `<span class="tag tag-chip" data-tag-name="${esc(e.tag)}">${esc(e.tag)}</span>` : `<strong>${esc(nameOf(e))}</strong>`} <span class="muted fine">${[Kinds[e.kind][0], sub(e)].filter(Boolean).join(' · ')}</span>${switches ? ` <span class="badge warn" data-ex-idle data-tip="Beide Schalter sind aus, deshalb nimmt sie nichts aus" ${on(e, 'forRules') || on(e, 'forPackages') ? 'hidden' : ''}>Ohne Wirkung</span>` : ''}</span>
            ${global ? `<span class="muted asg-ex-note">${esc(e.note || '')}</span>${window.bastionMay('assignments.edit.exceptions') ? `<a class="badge brand" href="/assignments/exceptions" data-tip="${reach(e)}, ändern kannst du es unter „Globale Ausnahmen“">Global</a>` : `<span class="badge brand" data-tip="${reach(e)}">Global</span>`}${removeGlobal ? `<button type="button" class="icon-button danger" data-ex-del-global data-tip="Globale Ausnahme löschen">${ico(Icons.trash)}</button>` : ''}`
            : `${notes ? `<input type="text" class="asg-ex-note" maxlength="300" value="${esc(e.note || '')}" placeholder="Notiz, zum Beispiel warum" aria-label="Notiz" ${canEdit ? '' : 'disabled'} />
            ${switches ? `<span class="asg-ex-switches">${Object.keys(Scopes).map(k => toggle('data-ex-for', k, on(e, k), `${nameOf(e)}: ${Scopes[k]}`)).join('')}</span>` : ''}<span class="muted fine asg-ex-by">${e.by ? esc(`${e.by}${e.at ? ', ' + new Date(e.at).toLocaleDateString(bastionLang.dates) : ''}`) : 'neu'}</span>` : ''}
            ${canEdit ? `<button type="button" class="icon-button danger" data-ex-del data-tip="${W.remove}">${ico(Icons.trash)}</button>` : ''}`}</li>`;
        const bar = box.querySelector('.asg-ex-bar');
        function sync() {
            if (!bar) return;
            for (const k of [...marked]) if (!list.some(e => keyOf(e) === k)) marked.delete(k);
            const all = bar.querySelector('[data-ex-all]'), del = bar.querySelector('[data-ex-del-marked]');
            bar.hidden = !list.length;
            all.checked = marked.size > 0 && marked.size === list.length; all.indeterminate = marked.size > 0 && marked.size < list.length;
            bar.querySelector('[data-ex-count]').textContent = marked.size ? `${marked.size} von ${list.length} markiert` : 'Alle markieren';
            del.hidden = !marked.size; del.querySelector('span').textContent = `Entfernen (${marked.size})`;
            if (!switches) return;
            const chosen = list.filter(e => marked.has(keyOf(e)));
            bar.querySelector('.asg-ex-many').hidden = !chosen.length;
            for (const i of bar.querySelectorAll('[data-ex-many]')) {
                const active = chosen.filter(e => on(e, i.dataset.exMany)).length;
                i.checked = active > 0 && active === chosen.length; i.indeterminate = active > 0 && active < chosen.length;
            }
        }
        async function remove(gone) {
            const names = gone.map(e => `${Kinds[e.kind][0]}: ${nameOf(e)}`), what = gone.length === 1 ? `${W.one} „${nameOf(gone[0])}“` : `${gone.length} ${W.many}`;
            if (!await bastionConfirm('Das gilt, sobald du speicherst.', { title: `${what} entfernen?`, ok: 'Entfernen', danger: true, items: gone.length > 1 ? names : undefined })) return;
            for (const e of gone) list.splice(list.indexOf(e), 1);
            draw(); onChange(true);
        }
        function draw() {
            sync();
            ul.innerHTML = globals.map(e => line(e, true)).join('') + list.map(e => line(e, false)).join('') || `<li class="muted">${empty}</li>`;
            if (!add) return;
            const k = kind.value, taken = new Set(list.filter(e => e.kind === k).map(e => k === 'tag' ? e.tag.toLowerCase() : e.id)), chosen = new Set();
            picker(add, items[k].filter(x => !taken.has(k === 'tag' ? x.id.toLowerCase() : x.id)), chosen, {
                single: true, free: k === 'tag', placeholder: Kinds[k][1],
                onChange() {
                    const id = [...chosen][0];
                    if (!id || k === 'tag' && taken.has(id.toLowerCase())) return;
                    const e = k === 'tag' ? { kind: k, tag: id, note: '' } : { kind: k, id, note: '' };
                    list.push(e);
                    draw(); onChange(true);
                    (notes ? ul.querySelector(`[data-ex="${CSS.escape(keyOf(e))}"] input`) : add.querySelector('input'))?.focus();
                },
            });
        }
        kind?.addEventListener('change', () => { add._q = ''; draw(); });
        ul.addEventListener('change', e => {
            if (!e.target.matches('[data-ex-sel], [data-ex-for]')) return;
            const key = e.target.closest('[data-ex]').dataset.ex, scope = e.target.dataset.exFor;
            if (scope) {
                const x = list.find(i => keyOf(i) === key);
                set(x, scope, e.target.checked);
                e.target.closest('[data-ex]').querySelector('[data-ex-idle]').hidden = on(x, 'forRules') || on(x, 'forPackages');
                sync(); onChange(true);
                return;
            }
            e.target.checked ? marked.add(key) : marked.delete(key); sync();
        });
        bar?.addEventListener('change', e => {
            const scope = e.target.dataset.exMany;
            if (scope) { for (const x of list) if (marked.has(keyOf(x))) set(x, scope, e.target.checked); draw(); onChange(true); return; }
            if (e.target.checked) list.forEach(x => marked.add(keyOf(x))); else marked.clear(); draw();
        });
        bar?.querySelector('[data-ex-del-marked]').addEventListener('click', () => remove(list.filter(x => marked.has(keyOf(x)))));
        ul.addEventListener('input', e => { if (!e.target.matches('.asg-ex-note')) return; const row = e.target.closest('[data-ex]'); list.find(x => keyOf(x) === row.dataset.ex).note = e.target.value; onChange(false); });
        ul.addEventListener('click', e => {
            const key = e.target.closest('[data-ex]')?.dataset.ex;
            if (e.target.closest('[data-ex-del-global]')) { const x = globals.find(g => keyOf(g) === key); removeGlobal(x, nameOf(x)); return; }
            if (!e.target.closest('[data-ex-del]')) return;
            remove(list.filter(x => keyOf(x) === key));
        });
        draw();
    }

    /** Wo durch andere globale Ausnahmen Geräte dazukommen oder wegfallen. p = Antwort der Vorschau. */
    const changeList = p => {
        const part = r => [r.gone ? `${count(r.gone, 'Gerät fällt', 'Geräte fallen')} weg` : '', r.new ? `${count(r.new, 'Gerät kommt', 'Geräte kommen')} dazu` : ''].filter(Boolean).join(', ');
        return `<p>Das ändert etwas auf ${count(p.devices, 'Gerät', 'Geräten')}:</p>
            <ul class="asg-devlist asg-remove-list">${p.rules.map(r => `<li><a href="${esc(r.href)}">${esc(r.name)}</a> <span class="muted">${part(r)}</span></li>`).join('')}</ul>`;
    };
    /** Löscht eine globale Ausnahme überall, nach einer Warnung mit den Folgen. true = gelöscht. */
    async function removeGlobal(e, name) {
        const send = confirm => post('Remove', { kind: e.kind, id: e.id, tag: e.tag, confirm }, true, '/assignments/exceptions').catch(() => offline), p = await send(false);
        if (!p.ok) { toast(p.message, 'error'); return false; }
        const d = dialog(`<form method="dialog" class="modal-body"><div class="modal-head"><h2>Globale Ausnahme „${esc(name)}“ löschen?</h2></div>
            <p class="notice warn-box"><strong>Sie wird überall gelöscht, nicht nur hier.</strong> Das gilt sofort, auch ohne „Speichern“ auf dieser Seite.</p>
            ${p.rules.length ? changeList(p) : '<p>Zurzeit ändert sich dadurch auf keinem Gerät etwas.</p>'}
            <p class="muted">Soll sie nur hier nicht gelten, schalte stattdessen „Globale Ausnahmen anwenden“ aus. Das betrifft dann alle globalen Ausnahmen.</p>
            <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button danger" value="ok">Überall löschen</button></div></form>`, 'modal');
        d.querySelector('[data-cancel]').focus();
        await new Promise(done => d.addEventListener('close', done, { once: true }));
        if (d.returnValue !== 'ok') return false;
        const r = await send(true);
        toast(r.message, r.ok ? 'ok' : 'error');
        return r.ok;
    }

    /** „Ausnehmen“ ohne den Editor. options = [{ kind, id, label, count }], count = betroffene Geräte. true = gespeichert. */
    async function exempt(rule, name, options) {
        const d = dialog(`<form method="dialog" class="modal-body"><div class="modal-head"><h2>Aus „${esc(name)}“ ausnehmen</h2></div>
            ${options.length > 1 ? `<div class="bl-choice asg-exempt">${options.map((o, i) => `<label><input type="radio" name="what" value="${i}" ${i ? '' : 'checked'} /><span><strong>${esc(o.label)}</strong><small>${Kinds[o.kind][0]}${o.count == null ? '' : ` · betrifft ${count(o.count, 'Gerät', 'Geräte')}`}</small></span></label>`).join('')}</div>`
            : `<p><strong>${esc(options[0].label)}</strong>${options[0].count == null ? '' : `, betrifft ${count(options[0].count, 'Gerät', 'Geräte')}`}</p>`}
            <p class="muted">Die Zuweisung gilt dort dann nicht mehr, egal was ihre Regeln oder „Sonst“ sagen. Bei Kunden und Standorten auch für Geräte, die später dazukommen.</p>
            <label class="field">Notiz <input type="text" name="note" maxlength="300" placeholder="Zum Beispiel warum" /></label><p class="error" data-error hidden></p>
            <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button">Ausnehmen</button></div></form>`, 'modal');
        const f = d.querySelector('form'), error = d.querySelector('[data-error]');
        let saved = false;
        f.addEventListener('submit', async e => {
            e.preventDefault();
            const o = options[+(f.elements.what?.value ?? 0)], button = f.querySelector('[type=submit]');
            button.disabled = true;
            const r = await post('Exempt', { rule, kind: o.kind, id: o.id, note: f.elements.note.value }, true, '/assignments').catch(() => offline);
            button.disabled = false;
            if (!r.ok) { error.hidden = false; error.textContent = r.message; return; }
            toast(r.message, 'ok');
            saved = true;
            d.close();
        });
        await new Promise(done => d.addEventListener('close', done, { once: true }));
        return saved;
    }
    /** Ausnahme wieder aufheben. */
    async function include(rule, name, e) {
        if (!await bastionConfirm(`${e.name} wieder in „${name}“ aufnehmen? Die Zuweisung gilt dort dann wieder, sobald eine Regel zutrifft.`, { title: 'Ausnahme aufheben?', ok: 'Aufnehmen' })) return false;
        const r = await post('Exempt', { rule, kind: e.kind, id: e.id, tag: e.tag, remove: true }, true, '/assignments').catch(() => offline);
        toast(r.message, r.ok ? 'ok' : 'error');
        return r.ok;
    }

    /** Fenster mit allen betroffenen Geräten. canEdit = mit „Ausnehmen“, changed() kommt nach einer Änderung. */
    async function devices(id, name, canEdit, changed) {
        const d = dialog(`<div class="modal-body"><div class="modal-head"><h2>${esc(name)}</h2></div><p class="muted" data-sum>Betroffene Geräte werden geladen …</p>
            <div class="table-scroll asg-dev-table" hidden><table class="devices" data-cols="assignment-devices"><thead><tr><th>Gerätename</th><th>Kunde</th><th>Standort</th>${canEdit ? '<th data-filter="off" class="live-actions"></th>' : ''}</tr></thead><tbody></tbody></table></div>
            <div class="modal-actions"><a class="button ghost" href="/assignments/${esc(id)}">Zuweisung öffnen</a><span class="spacer"></span><button type="button" class="button secondary" data-cancel>Schließen</button></div></div>`);
        d.dataset.noDirty = '';
        let list = [];
        async function load() {
            list = await get('/assignments?handler=Devices&id=' + id);
            if (!list) { d.querySelector('[data-sum]').textContent = 'Die Liste ließ sich nicht laden.'; return; }
            d.querySelector('[data-sum]').textContent = list.length ? count(list.length, 'betroffenes Gerät', 'betroffene Geräte') : 'Zurzeit ist kein Gerät betroffen, das du sehen darfst.';
            d.querySelector('.table-scroll').hidden = !list.length;
            d.querySelector('tbody').innerHTML = list.map(x => `<tr data-id="${esc(x.id)}"><td class="host"><a href="${esc(x.href)}">${esc(x.name)}</a></td><td>${esc(x.customer || '–')}</td><td>${esc(x.site || '–')}</td>${canEdit ? '<td class="live-actions"><button type="button" class="button small ghost" data-out>Ausnehmen …</button></td>' : ''}</tr>`).join('');
        }
        d.addEventListener('click', async e => {
            const x = e.target.closest('[data-out]') && list.find(i => i.id === e.target.closest('tr').dataset.id);
            if (!x) return;
            const options = [{ kind: 'device', id: x.id, label: x.name }];
            if (x.siteId) options.push({ kind: 'site', id: x.siteId, label: x.site, count: list.filter(i => i.siteId === x.siteId).length });
            if (x.customerId) options.push({ kind: 'customer', id: x.customerId, label: x.customer, count: list.filter(i => i.customerId === x.customerId).length });
            if (await exempt(id, name, options)) { await load(); changed?.(); }
        });
        await load();
    }

    /** Dialog vor dem Löschen. Er zeigt, was mit wegfällt und wer die Zuweisungen noch verwendet. true = gelöscht. */
    async function remove(ids, name) {
        const uses = await get('/assignments?handler=Uses&ids=' + ids);
        if (!uses) { toast('Bastion konnte nicht prüfen, wo die Zuweisung verwendet wird. Bitte noch einmal versuchen.', 'error'); return false; }
        const one = !ids.includes(','), fixed = uses.filter(u => u.blocks), blocked = fixed.length > 0;
        const what = one ? `„${name}“` : name, loose = uses.filter(u => u.loose), gone = uses.filter(u => !u.blocks && !u.loose);
        const items = list => `<ul class="asg-devlist asg-refs asg-remove-list">${list.map(u => `<li>${u.href ? `<a href="${esc(u.href)}">${esc(u.name)}</a>` : `<strong>${esc(u.name)}</strong>`}
            <span class="muted">${esc(u.note)}${one ? '' : ` · bei „${esc(u.target)}“`}</span></li>`).join('')}</ul>`;
        const body = blocked ? `<p class="asg-remove-text">Diese Stellen würden sonst unbemerkt mehr oder weniger Geräte treffen. Nimm die Zuweisung zuerst dort heraus.</p>${items(fixed)}`
            : (gone.length ? `<p class="asg-remove-text">Das fällt mit weg:</p>${items(gone)}` : '')
            + (loose.length ? `<p class="asg-remove-text">Diese hängen von allen Zuweisungen ab und können danach andere Geräte treffen:</p>${items(loose)}` : '')
            + '<p class="asg-remove-text">Das Löschen lässt sich nicht rückgängig machen.</p>';
        const d = dialog(`<form method="dialog" class="modal-body">
            <div class="modal-head"><h2>${esc(blocked ? (one ? `${what} wird noch verwendet` : 'Markierte Zuweisungen werden noch verwendet') : `${what} löschen?`)}</h2></div>${body}
            <div class="modal-actions"><button type="submit" class="button secondary" value="">${blocked ? 'Schließen' : 'Abbrechen'}</button>
            ${blocked ? '' : '<button type="submit" class="button danger" value="ok">Löschen</button>'}</div></form>`);
        await new Promise(done => d.addEventListener('close', done, { once: true }));
        if (d.returnValue !== 'ok') return false;
        const r = await post('Delete', { ids, confirmed: uses.length > 0 }, false, '/assignments').catch(() => offline);
        if (!r.ok) toast(r.message, 'error');
        return r.ok;
    }

    /** Vorschau (_DevicePreview.cshtml): links die betroffenen Geräte, rechts in einem eigenen Bereich die wegfallenden. Eine Suche gilt für beide, blättern kann man in jedem.
     *  line(gerät) liefert eine Zeile, words(gerät) die Texte, in denen gesucht wird. */
    function split(line, words) {
        const PerPage = 50, root = document.querySelector('[data-pv]'), $ = name => root.querySelector(`[data-pv-${name}]`), boxes = [...root.querySelectorAll('[data-pv-side]')], pages = [0, 0], search = $('q');
        let devices = null, nothing = '';
        const none = text => `<ul class="asg-devlist asg-pv-list"><li class="muted">${text}</li></ul>`;
        function side(box, i) {
            const all = devices.filter(d => (d.change === 'gone') === !!i), t = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
            if (i) { const b = $('gone'); b.textContent = all.length; b.classList.toggle('bad', !!all.length); }
            const list = t.length ? all.filter(d => { const text = words(d).filter(Boolean).join(' ').toLowerCase(); return t.every(w => text.includes(w)); }) : all;
            if (!list.length) { box.innerHTML = none(all.length ? 'Kein Treffer passt zur Suche.' : i ? 'Beim Speichern fällt kein Gerät weg.' : nothing); return; }
            const last = Math.ceil(list.length / PerPage), from = (pages[i] = Math.min(pages[i], last - 1)) * PerPage;
            box.innerHTML = `<ul class="asg-devlist asg-pv-list">${list.slice(from, from + PerPage).map(line).join('')}</ul>` + (last < 2 ? '' : `<div class="dev-foot asg-pv-foot"><span class="muted">${from + 1}–${Math.min(list.length, from + PerPage)} von ${list.length}</span>
                <span class="pager"><button type="button" class="icon-button" data-pg="-1" ${pages[i] ? '' : 'disabled'} aria-label="Zurück">‹</button><span class="pager-num">${pages[i] + 1} / ${last}</span>
                <button type="button" class="icon-button" data-pg="1" ${pages[i] < last - 1 ? '' : 'disabled'} aria-label="Weiter">›</button></span></div>`);
        }
        boxes.forEach((box, i) => box.addEventListener('click', e => { const b = e.target.closest('[data-pg]'); if (b) { pages[i] += +b.dataset.pg; side(box, i); } }));
        search.addEventListener('input', () => { pages.fill(0); if (devices) boxes.forEach(side); });
        const count = text => { $('count').textContent = text; };
        return {
            root, run: $('run'),
            busy() { count('wird berechnet …'); },
            fail(message) { $('error').hidden = false; $('error').textContent = message; $('diff').hidden = true; count('–'); $('gone')?.replaceChildren('–'); devices = null; for (const box of boxes) box.replaceChildren(); },
            show(list, total, empty, diff) {
                $('error').hidden = true; $('diff').hidden = !diff; $('diff').textContent = diff ? `Nach dem Speichern: ${diff}.` : '';
                devices = list; nothing = empty; pages.fill(0); count(total); boxes.forEach(side);
            },
        };
    }

    window.bastionAssignments = { split, post, get, toast, esc, ico, count, dialog, picker, exceptions, changeList, removeGlobal, exempt, include, devices, remove };

    // ---------------- Liste ----------------
    const list = document.querySelector('[data-asg-list]');
    if (!list) return;
    const canEdit = list.dataset.canEdit === '1', may = what => canEdit && window.bastionMay('assignments.edit.' + what);
    /** Neu laden, danach die Meldung zeigen. */
    const reload = text => { if (text) try { sessionStorage.setItem('bastion.assignments.toast', text); } catch { } location.reload(); };
    try { const t = sessionStorage.getItem('bastion.assignments.toast'); sessionStorage.removeItem('bastion.assignments.toast'); if (t) addEventListener('load', () => toast(t, 'ok')); } catch { }

    document.querySelector('[data-asg-new]')?.addEventListener('click', () => {
        const d = document.querySelector('[data-asg-create]');
        d.showModal();
        d.querySelector('[name=name]').focus();
    });
    if (new URLSearchParams(location.search).get('new')) document.querySelector('[data-asg-new]')?.click();
    const create = document.querySelector('[data-asg-create]');
    create?.addEventListener('click', e => { if (e.target.closest('[data-close]')) create.close(); });
    // Die Vorlage schlägt einen Namen vor, solange keiner eingetippt ist.
    create?.addEventListener('change', e => { const n = create.querySelector('[name=name]'); if (e.target.name === 'template' && (!n.value || n.dataset.auto === n.value)) n.value = n.dataset.auto = e.target.value === e.currentTarget.querySelector('[name=template]').value ? '' : e.target.dataset.label; });
    create?.querySelector('form').addEventListener('submit', async e => {
        e.preventDefault();
        const r = await post('Create', new FormData(e.currentTarget)).catch(() => offline);
        if (r.ok) location.href = '/assignments/' + r.extra.id; else toast(r.message, 'error');
    });

    // --- Import ---
    const KindNames = { customer: 'Kunde', site: 'Standort', device: 'Gerät', rule: 'Zuweisung', field: 'Eigenes Feld', category: 'Gerätekategorie', source: 'Paketquelle' };
    const file = document.querySelector('[data-asg-file]');
    document.querySelector('[data-asg-import]')?.addEventListener('click', () => file.click());
    file?.addEventListener('change', async () => {
        const f = file.files[0];
        file.value = '';
        if (!f) return;
        if (f.size > 5e6) { toast('Die Datei ist zu groß.', 'error'); return; }
        const json = await f.text(), a = await post('Analyze', { json }, true).catch(() => offline);
        if (!a.ok) { toast(a.message, 'error'); return; }
        const { items, references, options } = a.extra, open = references.filter(r => !r.match).length;
        const d = dialog(`<form method="dialog" class="modal-body"><div class="modal-head"><h2>${items.length === 1 ? `„${esc(items[0].name)}“ importieren` : `${items.length} Zuweisungen importieren`}</h2></div>
            ${items.length > 1 ? `<ul class="asg-devlist asg-import-items">${items.map(i => `<li>${ico(Icons.rule)} ${esc(i.name)} <span class="muted">${count(i.rules, 'Regel', 'Regeln')}${i.other ? ' und „Sonst“' : ''}</span></li>`).join('')}</ul>` : ''}
            <p class="muted">Importierte Zuweisungen sind zuerst inaktiv. ${references.length ? open ? `${open === 1 ? 'Ein Name kommt' : `${open} Namen kommen`} hier nicht vor. Ordne ${open === 1 ? 'ihn' : 'sie'} zu oder lass ${open === 1 ? 'ihn' : 'sie'} weg.` : 'Alle Namen aus der Datei gibt es hier auch.' : ''}</p>
            ${references.length ? `<div class="table-scroll asg-import"><table class="devices" data-cols="off"><thead><tr><th>In der Datei</th><th>Art</th><th>Hier</th></tr></thead><tbody>${references.map((r, i) => `<tr><td>${esc(r.name)}</td><td>${KindNames[r.kind] || ''}</td><td>
                <select class="select" name="r${i}"><option value="">Weglassen</option>${options[r.kind].map(o => `<option value="${esc(o.value)}" ${o.value === r.match ? 'selected' : ''}>${esc(o.label)}</option>`).join('')}</select></td></tr>`).join('')}</tbody></table></div>` : ''}
            <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button">Importieren</button></div></form>`);
        const form = d.querySelector('form');
        form.addEventListener('submit', async e => {
            e.preventDefault();
            const map = Object.fromEntries(references.map((r, i) => [r.key, form.elements['r' + i].value]).filter(([, v]) => v));
            const r = await post('Import', { json, map }, true).catch(() => offline);
            if (!r.ok) { toast(r.message, 'error'); return; }
            d.close();
            if (r.extra.notes.length) await bastionAlert([r.message, ...r.extra.notes].join('\n'), { title: 'Importiert' });
            if (r.extra.id) location.href = '/assignments/' + r.extra.id; else reload(r.message);
        });
    });

    const table = document.querySelector('.asg-table');
    const rows = bastionFresh.list(table.tBodies[0], 'tr[data-id]', () => { cf.refresh?.(); apply(); });
    const q = list.querySelector('[data-asg-q]'), type = list.querySelector('[data-asg-type]'), empty = table.querySelector('[data-asg-empty]');
    const total = document.querySelector('[data-asg-count]'), all = table.querySelector('[data-asg-all]'), bulk = list.querySelector('[data-asg-bulk]');
    const key = 'bastion.assignments.list';
    try { const s = JSON.parse(sessionStorage.getItem(key) || '{}'); q.value = s.q || ''; type.value = s.type || ''; } catch { }

    const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'assignments', () => apply());
    const matches = () => {
        const text = q.value.trim().toLowerCase();
        return rows.filter(tr => (!text || `${tr.dataset.name}\n${tr.dataset.tags}`.toLowerCase().includes(text)) && (!type.value || tr.dataset.type === type.value));
    };
    const cf = window.bastionFilter.attach(table, { items: matches, change: () => { foot.reset(); apply(); } });
    function apply() {
        const hits = cf.apply(matches()), page = new Set(foot.slice(hits));
        for (const tr of rows) tr.hidden = !page.has(tr);
        if (empty && rows.length) empty.hidden = hits.length > 0;
        total.textContent = hits.length === rows.length ? count(rows.length, 'Zuweisung', 'Zuweisungen') : `${hits.length} von ${rows.length} Zuweisungen`;
        try { sessionStorage.setItem(key, JSON.stringify({ q: q.value, type: type.value })); } catch { }
        selection();
    }
    const selected = () => rows.filter(tr => !tr.hidden && tr.querySelector('[data-asg-sel]')?.checked);
    function selection() {
        if (!bulk) return;
        const s = selected();
        rows.forEach(tr => tr.classList.toggle('selected', !!tr.querySelector('[data-asg-sel]')?.checked));
        bulk.hidden = s.length === 0;
        bulk.querySelector('[data-asg-selcount]').textContent = `${s.length} markiert`;
        const visible = rows.filter(tr => !tr.hidden);
        if (all) { all.checked = s.length > 0 && s.length === visible.length; all.indeterminate = s.length > 0 && s.length < visible.length; }
    }
    q.addEventListener('input', apply);
    type.addEventListener('change', apply);
    list.querySelector('[data-asg-reload]').addEventListener('click', () => location.reload());
    all?.addEventListener('change', () => { rows.filter(tr => !tr.hidden).forEach(tr => { tr.querySelector('[data-asg-sel]').checked = all.checked; }); selection(); });
    table.addEventListener('change', e => { if (e.target.matches('[data-asg-sel]')) selection(); else if (e.target.matches('[data-asg-on]')) actions.active(e.target.closest('tr')); });

    const actions = {
        open: tr => { location.href = tr.dataset.href; },
        tab: tr => { window.open(tr.dataset.href, '_blank'); },
        devices: tr => devices(tr.dataset.id, tr.dataset.name, may('change'), () => reload()),
        export: tr => { location.href = '/assignments?handler=Export&ids=' + tr.dataset.id; },
        copy: async tr => { const r = await post('Duplicate', { id: tr.dataset.id }).catch(() => offline); if (r.ok) location.href = '/assignments/' + r.extra.id; else toast(r.message, 'error'); },
        active: async tr => {
            const r = await post('Active', { ids: tr.dataset.id, active: tr.dataset.active !== '1' }).catch(() => offline);
            if (r.ok) reload(r.message); else { toast(r.message, 'error'); tr.querySelector('[data-asg-on]').checked = tr.dataset.active === '1'; }
        },
        delete: async tr => { if (await remove(tr.dataset.id, tr.dataset.name)) reload(`„${tr.dataset.name}“ gelöscht.`); },
    };
    table.addEventListener('click', e => { const b = e.target.closest('[data-asg-act]'); if (b) actions[b.dataset.asgAct](b.closest('tr')); });
    table.addEventListener('contextmenu', e => {
        const tr = e.target.closest('tr[data-id]');
        if (!tr || e.shiftKey) return;
        e.preventDefault();
        const item = window.bastionMenu.item;
        window.bastionMenu(e.clientX, e.clientY, tr.dataset.name, [
            item('open', Icons.rule, 'Öffnen') + item('tab', Icons.open, 'In neuem Tab öffnen') + item('devices', Icons.device, 'Betroffene Geräte anzeigen') + window.bastionFavorite.item('assignment', tr.dataset.id),
            item('export', Icons.export, 'Als Datei exportieren') + (may('change') ? item('copy', Icons.copy, 'Duplizieren') : '') + (may('switch') ? item('active', Icons.out, tr.dataset.active === '1' ? 'Deaktivieren' : 'Aktivieren') : '') + window.bastionShare.item(),
            may('delete') ? item('delete', Icons.trash, 'Löschen', '', 'danger') : '',
        ], act => act === 'favorite' ? window.bastionFavorite.toggle('assignment', tr.dataset.id) : act === 'community' ? window.bastionShare('assignment', tr.dataset.id, tr.dataset.name) : actions[act](tr));
    });
    bulk?.addEventListener('click', async e => {
        const op = e.target.closest('[data-asg-bulk-op]')?.dataset.asgBulkOp;
        if (!op) return;
        const s = selected(), ids = s.map(tr => tr.dataset.id).join(',');
        if (op === 'export') location.href = '/assignments?handler=Export&ids=' + ids;
        else if (op === 'delete') { if (await remove(ids, s.length === 1 ? s[0].dataset.name : `${s.length} Zuweisungen`)) reload(s.length === 1 ? 'Gelöscht.' : `${s.length} Zuweisungen gelöscht.`); }
        else { const r = await post('Active', { ids, active: op === 'on' }).catch(() => offline); if (r.ok) reload(r.message); else toast(r.message, 'error'); }
    });
    apply();
})();
