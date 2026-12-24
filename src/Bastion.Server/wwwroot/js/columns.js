// Spalten jeder Tabelle (ab 0.70.1): ein- und ausblenden und die Reihenfolge ändern im Fenster „Spalten anpassen“, die Breite am Rand im Spaltenkopf
// (colwidth.js). Gilt je Benutzer auf jedem Rechner.
//   data-cols="name" an der table   Name, unter dem Auswahl und Breiten im Profil stehen. Tabellen mit demselben Namen teilen sie sich.
//   data-cols="off"                 kleine Tabelle, bei der das nichts bringt
//   data-cols="own"                 die Liste baut ihre Spalten selbst und nutzt nur bastionColumns.button und bastionColumns.dialog
// Kopf und Zeilen schreibt jede Seite in ihrer eigenen Reihenfolge. Hier werden die fertigen Zellen umgehängt, noch bevor sie zu sehen sind.
// th.colAt und td.colAt merken sich die ursprüngliche Stelle, bastionFilter findet die Zellen darüber.
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const Up = 'M12 19V5M5.5 11.5L12 5l6.5 6.5', Down = 'M12 5v14M5.5 12.5L12 19l6.5-6.5', Handle = 'M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01', Icon = 'M4 5h16v14H4zM9.5 5v14M14.5 5v14';
    let stored = {}, token = '';
    const tables = new Map();

    // ---- Fenster „Spalten anpassen“ ----
    /**
     * cols = [{ key, label, group, target }], fixed = Titel der Spalten, die immer da sind, draft = sichtbare Schlüssel, defaults = ab Werk.
     * apply(draft, sizes) übernimmt und speichert, ein Fehler lässt das Fenster offen.
     */
    function dialog({ cols, fixed, draft, defaults, widths, intro, note, apply }) {
        const box = el('dialog', 'modal cols-modal'), body = el('div', 'modal-body'), head = el('div', 'modal-head'), title = el('h2', null, 'Spalten anpassen'), x = el('button', 'icon-button');
        const list = el('div', 'cols-body'), search = el('label', 'tokens-search'), q = el('input'), options = el('div'), actions = el('div', 'modal-actions cols-actions');
        const byKey = new Map(cols.map(c => [c.key, c])), sizes = { auto: widths.auto, any: Object.keys(widths.state.widths).length > 0 };
        draft = draft.filter(k => byKey.has(k));
        const button = (cls, text, click) => { const b = el('button', cls, text); b.type = 'button'; b.addEventListener('click', click); return b; };
        const close = () => box.close();
        x.type = 'button'; x.setAttribute('aria-label', 'Schließen'); x.innerHTML = ico('M6 6l12 12M18 6L6 18'); x.addEventListener('click', close);
        box.setAttribute('aria-label', 'Spalten anpassen');
        q.type = 'search'; q.placeholder = 'Spalte suchen …'; q.setAttribute('aria-label', 'Spalte suchen'); q.addEventListener('input', () => render());
        search.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="7" /><path d="M20 20l-3.5-3.5" /></svg>'; search.append(q);
        search.hidden = cols.length < 9;
        window.bastionWidths.options(options, sizes);
        const reset = button('button ghost', null, () => { draft = [...defaults]; render(); });
        reset.innerHTML = ico('M3 12a9 9 0 1 0 3-6.7M3 4v5h5') + ' Standard wiederherstellen';
        const save = button('button', 'Übernehmen', async () => {
            save.disabled = true;
            try { await apply([...draft], sizes); close(); window.bastionToast('Spalten übernommen.', 'ok'); }
            catch { save.disabled = false; window.bastionToast('Spalten konnten nicht gespeichert werden.', 'error'); }
        });
        actions.append(reset, el('span', 'remote-spacer'), button('button secondary', 'Abbrechen', close), save);
        head.append(title, x);
        body.append(head, el('p', 'fine', intro || 'Wähle, welche Spalten die Tabelle zeigt und in welcher Reihenfolge. Die Auswahl gilt für dich auf jedem Rechner.'), search, options, list, actions);
        box.append(body); document.body.append(box);
        box.addEventListener('close', () => box.remove());
        box.addEventListener('click', e => { if (e.target === box) close(); });

        const match = c => { const t = q.value.trim().toLowerCase(); return !t || c.label.toLowerCase().includes(t) || (c.group || '').toLowerCase().includes(t); };
        function line(tag, label, checked, change) {
            const l = el(tag, 'cols-line'), cb = el('input');
            cb.type = 'checkbox'; cb.checked = checked;
            if (change) { cb.setAttribute('aria-label', `${label} ${checked ? 'ausblenden' : 'einblenden'}`); cb.addEventListener('change', () => { change(); render(); }); } else cb.disabled = true;
            l.append(cb, el('span', null, label));
            return l;
        }
        /** focus = [Schlüssel, Richtung]: Nach einem Klick auf einen Pfeil bleibt er unter der Tastatur. */
        function render(focus) {
            const at = list.scrollTop, seen = el('div', 'cols-list'), groups = new Map();
            for (const f of fixed) { const l = line('div', f, true); l.classList.add('fixed'); l.append(el('span', 'muted fine', 'immer sichtbar')); seen.append(l); }
            draft.forEach((k, i) => {
                const c = byKey.get(k);
                if (!match(c)) return;
                const l = line('div', c.label, true, () => draft.splice(draft.indexOf(k), 1));
                l.dataset.key = k;
                if (c.target) l.append(el('span', 'badge cols-target', c.target));
                const move = (to, d, text) => {
                    const b = button('icon-button cols-move', null, () => { [draft[i], draft[to]] = [draft[to], draft[i]]; render([k, text]); });
                    b.innerHTML = ico(d); b.disabled = to < 0 || to >= draft.length; b.dataset.move = text; b.setAttribute('aria-label', `${c.label} ${text}`);
                    return b;
                };
                l.append(el('span', 'remote-spacer'), move(i - 1, Up, 'nach oben'), move(i + 1, Down, 'nach unten'));
                // In einer gesuchten Liste fehlen Zeilen, dort wäre das Ziel beim Ziehen nicht eindeutig.
                if (!q.value.trim()) { const g = el('span', 'cols-handle'); g.innerHTML = ico(Handle); g.dataset.tip = 'Ziehen zum Verschieben'; l.prepend(g); drag(g, l, seen); }
                seen.append(l);
            });
            for (const c of cols) if (!draft.includes(c.key) && match(c)) { const g = c.group || 'Ausgeblendete Spalten'; if (!groups.has(g)) groups.set(g, []); groups.get(g).push(c); }
            list.replaceChildren(el('h3', null, `Sichtbare Spalten (${draft.length + fixed.length}) in dieser Reihenfolge`), seen, ...[...groups].flatMap(([g, items]) => {
                const l = el('div', 'cols-list');
                for (const c of items) { const x = line('label', c.label, false, () => draft.push(c.key)); if (c.target) x.append(el('span', 'badge cols-target', c.target)); l.append(x); }
                return [el('h3', null, g), l];
            }));
            if (note && !q.value.trim()) list.append(el('p', 'muted fine', note));
            list.scrollTop = at;
            if (focus) {
                const moves = [...seen.children].find(l => l.dataset.key === focus[0])?.querySelectorAll('.cols-move') ?? [];
                ([...moves].find(b => b.dataset.move === focus[1] && !b.disabled) || [...moves].find(b => !b.disabled))?.focus({ preventScroll: true });
            }
        }
        function drag(grip, line, seen) {
            grip.addEventListener('pointerdown', e => {
                if (e.button) return;
                e.preventDefault();
                try { grip.setPointerCapture(e.pointerId); } catch { }
                line.classList.add('dragging');
                let y = e.clientY, frame = 0;
                const step = () => {
                    const r = list.getBoundingClientRect();
                    if (y < r.top + 28) list.scrollTop -= 8; else if (y > r.bottom - 28) list.scrollTop += 8;
                    const rest = [...seen.children].filter(l => l.dataset.key && l !== line);
                    const next = rest.find(l => { const b = l.getBoundingClientRect(); return y < b.top + b.height / 2; }) ?? null;
                    if (line.nextElementSibling !== next) seen.insertBefore(line, next);
                    frame = requestAnimationFrame(step);
                };
                const move = m => { y = m.clientY; };
                const end = () => {
                    cancelAnimationFrame(frame);
                    grip.removeEventListener('pointermove', move);
                    for (const kind of ['pointerup', 'pointercancel', 'lostpointercapture']) grip.removeEventListener(kind, end);
                    draft = [...seen.children].map(l => l.dataset.key).filter(Boolean);
                    render();
                };
                frame = requestAnimationFrame(step);
                grip.addEventListener('pointermove', move);
                for (const kind of ['pointerup', 'pointercancel', 'lostpointercapture']) grip.addEventListener(kind, end);
            });
        }
        render();
        box.showModal();
    }

    // ---- Knopf rechts im Spaltenkopf ----
    /** Bleibt beim Scrollen stehen, in beide Richtungen. */
    function button(table, open) {
        const wrap = table.closest('.table-scroll'), inside = wrap?.contains(table) && table.parentElement === wrap;
        let bar = inside ? [...wrap.children].find(c => c.matches('.cols-bar')) : table.previousElementSibling?.matches('.cols-bar') ? table.previousElementSibling : null;
        if (!bar) {
            bar = el('div', 'cols-bar');
            const b = el('button', 'icon-button cols-open'); b.type = 'button'; b.innerHTML = ico(Icon); b.dataset.tip = 'Spalten anpassen'; b.setAttribute('aria-label', 'Spalten anpassen');
            b.addEventListener('click', e => { e.stopPropagation(); bar.open(); });
            bar.append(b);
            if (inside) wrap.prepend(bar); else table.before(bar);
        }
        bar.open = open;
        bar.hidden = table.hidden;
        table.classList.add('has-cols');
    }

    // ---- Tabellen, deren Zeilen die Seite selbst schreibt ----
    const slug = text => text.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 40) || 'x';
    function labelOf(th) {
        if (th.matches('.sel, .rd-check, .live-actions, .inf-act, .inf-caret')) return '';
        const copy = th.cloneNode(true);
        copy.querySelectorAll('.th-filter, .cw-grip, svg, input, select, .icon-button').forEach(x => x.remove());
        return (th.dataset.filterLabel ?? copy.textContent).replace(/\s+/g, ' ').trim();
    }
    /** Stellen für Zellen ohne Merker: der Reihe nach die, die noch frei sind. */
    function mark(cells, places) {
        if (cells.every(c => c.colAt != null)) return;
        const free = places.filter(p => !cells.some(c => c.colAt === p));
        for (const c of cells) c.colAt ??= free.shift();
    }

    function create(table) {
        const name = table.dataset.cols;
        const own = () => stored[name] || {};
        let columns = [], order = null, touched = false;
        const t = { name };

        function read() {
            const ths = [...table.tHead.rows[table.tHead.rows.length - 1].cells], seen = new Set();
            mark(ths, ths.map((_, i) => i));
            columns = [];
            for (const th of [...ths].sort((a, b) => a.colAt - b.colAt)) {
                th.colLabel ??= labelOf(th);
                let key = th.dataset.col || (th.colLabel ? slug(th.colLabel) : '');
                if (key && !th.dataset.col) { const base = key; for (let n = 2; seen.has(key); n++) key = `${base}-${n}`; th.dataset.col = key; }
                seen.add(key);
                columns.push({ th, at: th.colAt, key, label: th.colLabel, gone: th.hidden });
            }
            // Alles bis zur ersten benannten Spalte bleibt vorn, Aktionen bleiben hinten.
            const main = columns.findIndex(c => c.label && !c.gone);
            columns.forEach((c, i) => { c.fixed = i <= main || !c.label; c.front = i <= main; });
            columns.main = columns[main];
        }
        const movable = () => columns.filter(c => !c.fixed && !c.gone);
        /** Sichtbare Schlüssel. Eine Spalte, die es beim Speichern noch nicht gab, steht hinter ihrer Nachbarin. */
        function visible() {
            const all = movable().map(c => c.key), hidden = new Set(own().hidden || []), list = (own().columns || []).filter(k => all.includes(k) && !hidden.has(k));
            all.forEach((k, i) => { if (!hidden.has(k) && !list.includes(k)) list.splice(i ? list.indexOf(all.slice(0, i).findLast(x => list.includes(x))) + 1 : 0, 0, k); });
            return list;
        }
        function row(cells, tr, on) {
            const sorted = order.map(at => cells.find(c => c.colAt === at)).filter(Boolean);
            for (const c of cells) if (!sorted.includes(c)) sorted.push(c);
            if (sorted.some((c, i) => c !== tr.cells[i])) tr.append(...sorted);
            for (const c of cells) if (c.classList.contains('col-off') === on.has(c.colAt)) c.classList.toggle('col-off', !on.has(c.colAt));
        }
        function arrange() {
            read();
            const list = visible(), all = movable().map(c => c.key);
            const plain = list.length === all.length && list.every((k, i) => k === all[i]);
            if (!plain || touched) {
                touched = true;
                const byKey = new Map(columns.map(c => [c.key, c])), show = list.map(k => byKey.get(k).at);
                order = [...columns.filter(c => c.front).map(c => c.at), ...show, ...columns.filter(c => !c.front && !c.fixed && !show.includes(c.at)).map(c => c.at), ...columns.filter(c => !c.front && c.fixed).map(c => c.at)];
                const on = new Set([...show, ...columns.filter(c => c.fixed || c.gone).map(c => c.at)]);
                const places = columns.map(c => c.at), present = columns.filter(c => !c.gone).map(c => c.at), width = columns.filter(c => !c.gone && on.has(c.at)).length;
                row(columns.map(c => c.th), table.tHead.rows[table.tHead.rows.length - 1], on);
                for (const tr of [...table.tBodies].flatMap(b => [...b.rows])) {
                    const cells = [...tr.cells];
                    if (cells.length === 1 && columns.length > 1) { const td = cells[0]; if (td.colSpan > 1) { td.colWide ??= td.colSpan; const span = Math.max(2, Math.min(td.colWide, width)); if (td.colSpan !== span) td.colSpan = span; } continue; }
                    if (cells.length !== places.length && cells.length !== present.length) continue;
                    mark(cells, cells.length === places.length ? places : present);
                    row(cells, tr, on);
                }
            }
            sizes();
        }
        let shape = '';
        function sizes() {
            t.widths ??= window.bastionWidths({ table, label: k => columns.find(c => c.key === k)?.label || k, layout: own(), change: w => save({ ...own(), ...w }).catch(() => window.bastionToast('Die Spaltenbreiten konnten nicht gespeichert werden.', 'error')) });
            const now = columns.filter(c => !c.gone && !c.th.classList.contains('col-off')).map(c => c.th.cellIndex + c.key).join();
            if (now !== shape || columns.some(c => c.key && !c.th.querySelector(':scope > .cw-grip'))) { shape = now; t.widths.head(); }
            const last = [...table.tHead.rows[table.tHead.rows.length - 1].cells].filter(c => !c.hidden && !c.classList.contains('col-off')).at(-1);
            for (const c of columns) if (c.th.classList.contains('cols-last') !== (c.th === last)) c.th.classList.toggle('cols-last', c.th === last);
        }
        async function save(next) {
            const before = stored[name];
            stored[name] = next;
            for (const x of tables.values()) if (x.name === name && x !== t) x.reload();
            const r = await fetch('/api/me/table-columns', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify({ table: name, layout: next }) }).catch(() => null);
            if (!r?.ok) { stored[name] = before; throw new Error(); }
        }
        t.scan = () => {
            arrange();
            if (movable().length) button(table, open);
        };
        t.reload = () => { arrange(); t.widths.restore({ widths: own().widths || {}, auto: own().auto !== false }); };
        function open() {
            read();
            const cols = movable().map(c => ({ key: c.key, label: c.label })), all = cols.map(c => c.key);
            dialog({
                cols, fixed: columns.main ? [columns.main.label] : [], draft: visible(), defaults: all, widths: t.widths,
                async apply(list, sizes) {
                    const old = own(), was = t.widths.state;
                    // Spalten, die es hier gerade nicht gibt (etwa auf einem anderen System), behalten ihre Einstellung.
                    const other = k => !all.includes(k), hidden = [...all.filter(k => !list.includes(k)), ...(old.hidden || []).filter(other)];
                    const same = list.length === all.length && list.every((k, i) => k === all[i]) && !(old.columns || []).some(other);
                    const next = { columns: same ? null : [...list, ...(old.columns || []).filter(other)], hidden: hidden.length ? hidden : null };
                    stored[name] = { ...old, ...next };
                    arrange(); t.widths.use(sizes);
                    try { await save({ ...next, ...t.widths.state }); }
                    catch (e) { stored[name] = old; arrange(); t.widths.restore(was); throw e; }
                    finally { table.dispatchEvent(new CustomEvent('bastion:columns', { bubbles: true })); }
                },
            });
        }
        tables.set(table, t);
        return t;
    }

    function scan() {
        for (const table of tables.keys()) if (!table.isConnected) tables.delete(table);
        for (const table of document.querySelectorAll('table.devices[data-cols]')) {
            if (['off', 'own', ''].includes(table.dataset.cols) || !table.tHead?.rows.length || !table.tHead.rows[0].cells.length) continue;
            (tables.get(table) ?? create(table)).scan();
        }
    }
    window.bastionColumns = { dialog, button };
    const start = () => {
        const host = document.getElementById('table-layouts');
        if (!host) return;
        stored = JSON.parse(host.textContent); token = host.dataset.token;
        scan();
        const table = n => n.nodeType === Node.ELEMENT_NODE && (n.matches('table') || n.querySelector('table'));
        new MutationObserver(list => { if (list.some(m => m.target.closest?.('table[data-cols]') || [...m.addedNodes].some(table))) scan(); }).observe(document.body, { childList: true, subtree: true });
        // Blendet eine Seite Spalten oder die ganze Tabelle selbst ein oder aus, ändert sich die Aufteilung.
        new MutationObserver(list => { if (list.some(m => m.target.matches('th, table'))) scan(); }).observe(document.body, { subtree: true, attributes: true, attributeFilter: ['hidden'] });
    };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
