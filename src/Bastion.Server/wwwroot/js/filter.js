// Filter im Spaltenkopf (ab 0.68.8), überall gleich: Trichter anklicken, Werte ankreuzen. Jede Tabelle der Klasse „devices“ bekommt ihn von selbst,
// auch in Dialogen und wenn ein Skript sie erst später baut. Lädt eine Liste nur einen Teil ihrer Zeilen ins Fenster, meldet sie sich mit
// bastionFilter.attach an, dann gilt der Filter für alle Einträge. Kommen die Zeilen seitenweise vom Server, fragt sie ihn selbst und nutzt nur popup.
//   data-filter="off" am th          Spalte ohne Filter
//   data-filter="own" an der table   die Liste hat ihre eigenen Knöpfe
//   data-filter="…" an der Zelle     Wert zum Filtern statt des Textes (mehrere durch Zeilenumbruch getrennt)
(() => {
    'use strict';
    const Empty = '(leer)', MaxShown = 300;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const Funnel = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16l-6 7v6l-4 2v-8z" /></svg>';
    const slug = text => text.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '') || 'x';

    // ---- Werte ----
    /** Zeitpunkte zählen nach Tagen, sonst hätte fast jede Zeile einen eigenen Wert. */
    const day = text => text.replace(/^(\d{1,4}[./-]\d{1,2}[./-]\d{1,4}),? (?:um )?\d{1,2}:\d{2}(?::\d{2})?(?: Uhr| [AP]M)?$/, '$1');
    const clean = text => { const t = day(String(text ?? '').replace(/\s+/g, ' ').trim()); return t === '' || t === '–' || t === '—' || t === '-' ? Empty : t; };
    const Main = '.sw-name, .host-link, .inf-title, .user-name', Chips = '.badge, .status, .tag-badge, .user-badge, .count-badge';
    function textOf(node) {
        let out = '';
        for (const n of node.childNodes) {
            if (n.nodeType === Node.TEXT_NODE) out += n.nodeValue;
            else if (n.nodeType === Node.ELEMENT_NODE && !n.matches('svg, script, style, template, select, input, textarea, .icon-button, .th-filter, dialog')) out += ' ' + textOf(n) + ' ';
        }
        return out;
    }
    /** Werte einer Zelle. Stehen nur Abzeichen darin, zählt jedes für sich. */
    function valuesOf(td) {
        if (!td) return [Empty];
        if (td.dataset.filter != null) return td.dataset.filter.split('\n').map(clean);
        const main = td.querySelector(Main);
        if (main) return [clean(textOf(main))];
        const text = clean(textOf(td));
        if (text === Empty) {
            const input = td.querySelector('select, input');
            if (input?.matches('select')) return [clean(input.selectedOptions[0]?.textContent)];
            if (input) return [/checkbox|radio/.test(input.type) ? input.checked ? 'An' : 'Aus' : clean(input.type === 'password' ? '' : input.value)];
            return [Empty];
        }
        const chips = [...td.querySelectorAll(Chips)].filter(c => !c.parentElement.closest(Chips)).map(c => clean(textOf(c)));
        return chips.length > 1 && clean(chips.join(' ')) === text ? [...new Set(chips)] : [text];
    }
    const Day = /^(\d{1,4})[./-](\d{1,2})[./-](\d{1,4})$/;
    /** Tag als Zahl zum Sortieren. Je nach Schreibweise steht vorn der Tag, der Monat oder das Jahr. */
    const stamp = m => { const [y, mo, d] = bastionLang.dates === 'sv-SE' ? [m[1], m[2], m[3]] : bastionLang.dates === 'en-US' ? [m[3], m[1], m[2]] : [m[3], m[2], m[1]]; return (y.length === 2 ? '20' + y : y) + mo.padStart(2, '0') + d.padStart(2, '0'); };
    /** Nach dem Alphabet und nach Zahlen, das Neueste zuerst, Leeres am Ende. */
    function order(a, b) {
        if (a === Empty || b === Empty) return (a === Empty) - (b === Empty);
        const x = Day.exec(a), y = Day.exec(b);
        return x && y ? stamp(y).localeCompare(stamp(x)) : a.localeCompare(b, bastionLang.numbers, { numeric: true, sensitivity: 'base' });
    }

    // ---- Zahlen von/bis ----
    /** „1..“, „..5“ und „2..5“ sind Bereiche einer Zahlenspalte (ab 0.70.1). */
    const Range = /^(\d*)\.\.(\d*)$/;
    function covers(value, wanted) {
        const r = Range.exec(wanted);
        if (!r) return clean(wanted) === value;
        return /^\d+$/.test(value) && +value >= +(r[1] || 0) && +value <= (r[2] ? +r[2] : Infinity);
    }

    // ---- Auswahl ----
    let pop = null, anchor = null;
    function close() { pop?.remove(); if (anchor) anchor.setAttribute('aria-expanded', 'false'); pop = anchor = null; }
    /**
     * Öffnet die Werte einer Spalte unter dem Knopf, ein zweiter Klick schließt sie.
     * load() liefert Einträge [Wert, Anzahl, Beschriftung], auch als Promise. change() läuft nach jeder Änderung an chosen.
     * range = Zahlenspalte: dazu Felder von/bis, gewählt steht der Bereich als „2..5“ in chosen.
     */
    async function popup(button, { label, load, chosen, change, range = false }) {
        const again = anchor === button;
        close();
        if (again) return;
        anchor = button; button.setAttribute('aria-expanded', 'true');
        const box = pop = el('div', 'col-filter'), search = el('input', 'col-filter-q'), list = el('div', 'col-filter-list'), foot = el('div', 'col-filter-foot');
        box.dataset.colFilter = ''; box.setAttribute('role', 'dialog'); box.setAttribute('aria-label', `${label} filtern`);
        search.type = 'search'; search.placeholder = 'Werte suchen …'; search.setAttribute('aria-label', 'Werte suchen');
        list.append(el('p', 'muted fine', 'Wird geladen …'));
        const small = (text, run) => { const b = el('button', 'button ghost small', text); b.type = 'button'; b.addEventListener('click', run); foot.append(b); return b; };
        const hits = small('Alle Treffer wählen', () => { for (const [v] of found()) chosen.add(v); change(); draw(); }), reset = small('Zurücksetzen', () => { chosen.clear(); change(); close(); });
        box.append(search, list);
        const between = range ? spans() : null;
        if (between) box.append(between.row);
        box.append(foot);
        (button.closest('dialog') || document.body).append(box);
        place(box, button);
        search.focus({ preventScroll: true });
        let values;
        try { values = [...await load()]; } catch { values = null; }
        if (pop !== box) return;
        if (!values) { list.replaceChildren(el('p', 'muted fine', 'Die Werte konnten nicht geladen werden.')); return; }
        // Gewählte Werte, die es unter den übrigen Filtern gerade nicht gibt, müssen sich trotzdem abwählen lassen.
        for (const v of chosen) if (!values.some(x => x[0] === v) && !(range && Range.test(v))) values.push([v, 0]);
        const name = v => v[2] ?? v[0];
        values.sort((a, b) => chosen.has(b[0]) - chosen.has(a[0]) || (range ? order(a[0], b[0]) : order(name(a), name(b))));
        function spans() {
            const now = Range.exec([...chosen].find(v => Range.test(v)) || '..'), row = el('div', 'col-filter-range');
            const field = (text, value) => { const i = el('input'); i.type = 'number'; i.min = 0; i.step = 1; i.value = value; i.setAttribute('aria-label', `${label} ${text}`); row.append(el('span', 'muted', text), i); return i; };
            const from = field('von', now[1]), to = field('bis', now[2]);
            const set = () => {
                for (const v of [...chosen]) if (Range.test(v)) chosen.delete(v);
                const n = i => /^\d{1,6}$/.test(i.value) ? String(+i.value) : '';
                if (n(from) || n(to)) chosen.add(`${n(from)}..${n(to)}`);
                reset.disabled = !chosen.size; change();
            };
            from.addEventListener('input', set); to.addEventListener('input', set);
            const some = el('button', 'button ghost small', 'mind. 1'); some.type = 'button';
            some.addEventListener('click', () => { from.value = 1; to.value = ''; set(); });
            row.append(some);
            return { row };
        }
        function found() { const q = search.value.trim().toLowerCase(); return values.filter(v => name(v).toLowerCase().includes(q)); }
        function draw() {
            const list0 = found();
            hits.hidden = !search.value.trim() || !list0.length;
            reset.disabled = !chosen.size;
            list.replaceChildren(...list0.slice(0, MaxShown).map(v => {
                const l = el('label', 'check'), cb = el('input'), t = el('span', '', name(v));
                cb.type = 'checkbox'; cb.checked = chosen.has(v[0]); t.title = name(v);
                cb.addEventListener('change', () => { cb.checked ? chosen.add(v[0]) : chosen.delete(v[0]); reset.disabled = !chosen.size; change(); });
                l.append(cb, t, el('span', 'muted', v[1].toLocaleString(bastionLang.numbers)));
                return l;
            }));
            if (list0.length > MaxShown) list.append(el('p', 'muted fine', `${(list0.length - MaxShown).toLocaleString(bastionLang.numbers)} weitere Werte, bitte suchen.`));
            if (!list0.length) list.append(el('p', 'muted fine', values.length ? 'Kein Wert passt zur Suche.' : 'Keine Werte.'));
        }
        search.addEventListener('input', draw);
        search.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); if (!hits.hidden) hits.click(); } });
        draw();
        place(box, button);
    }
    function place(box, button) {
        const r = button.getBoundingClientRect(), w = box.offsetWidth, h = box.offsetHeight;
        const below = innerHeight - r.bottom - 12;
        box.style.left = Math.max(8, Math.min(r.left - 8, innerWidth - w - 8)) + 'px';
        box.style.top = (h <= below || below > r.top ? r.bottom + 4 : Math.max(8, r.top - h - 4)) + 'px';
    }
    document.addEventListener('pointerdown', e => { if (pop && !pop.contains(e.target) && !anchor.contains(e.target)) close(); }, true);
    // Esc schließt nur die Auswahl, nicht den Dialog darunter.
    document.addEventListener('keydown', e => { if (pop && e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); const b = anchor; close(); b.focus(); } }, true);
    addEventListener('resize', close);
    document.addEventListener('scroll', e => { if (pop && !pop.contains(e.target)) close(); }, true);

    /** Knopf mit dem Trichter für einen Spaltenkopf. mark(n) zeigt, wie viele Werte aktiv sind. */
    function button(label, click) {
        const b = el('button', 'th-filter');
        b.type = 'button'; b.innerHTML = Funnel; b.setAttribute('aria-haspopup', 'dialog'); b.setAttribute('aria-expanded', 'false');
        b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); click(b); });
        b.addEventListener('dblclick', e => e.stopPropagation());
        const count = el('span', 'th-filter-n'); b.append(count);
        b.mark = n => {
            if (count.textContent !== (n ? String(n) : '')) count.textContent = n || '';
            b.closest('th')?.classList.toggle('filtered', n > 0);
            const text = `${label} filtern${n ? `, ${n} ${n === 1 ? 'Wert' : 'Werte'} aktiv` : ''}`;
            if (b.getAttribute('aria-label') !== text) { b.setAttribute('aria-label', text); b.dataset.tip = n ? `${n} ${n === 1 ? 'Wert' : 'Werte'} gewählt` : 'Filtern'; }
        };
        b.mark(0);
        return b;
    }

    // Gewählte Werte stehen in der Adresse und in Vorlagen auf Deutsch. „=“ davor heißt: ein Name, der nur zufällig wie ein Text aussieht.
    const pack = v => v.startsWith('=') || bastionGerman(v) === v && bastionSay(v) !== v ? '=' + v : bastionGerman(v);
    const unpack = v => v.startsWith('=') ? v.slice(1) : bastionSay(v);

    // ---- Adresse ----
    // So lässt sich eine gefilterte Liste neu laden, als Lesezeichen ablegen und weitergeben.
    const url = {
        read(prefix = 'f') {
            const cols = {};
            for (const [k, v] of new URLSearchParams(location.search)) if (k.startsWith(prefix + '.')) (cols[k.slice(prefix.length + 1)] ??= []).push(v);
            return cols;
        },
        write(cols, prefix = 'f') {
            const u = new URL(location.href);
            for (const k of [...u.searchParams.keys()]) if (k.startsWith(prefix + '.')) u.searchParams.delete(k);
            for (const [k, values] of Object.entries(cols)) for (const v of values) u.searchParams.append(`${prefix}.${k}`, v);
            // Hunderte gewählte Werte sprengen die Adresse, dann bleibt sie lieber ohne Filter.
            if (u.href.length > 4000) for (const k of [...u.searchParams.keys()]) if (k.startsWith(prefix + '.')) u.searchParams.delete(k);
            if (u.href !== location.href) history.replaceState(history.state, '', u);
        },
    };

    // ---- Zeile über der Tabelle ----
    function bar(table) {
        const host = table.closest('.table-scroll') || table;
        let box = null;
        return (shown, total, active, reset, word = 'Einträgen', unseen = []) => {
            if (!active) { box?.remove(); box = null; return; }
            if (!box?.isConnected) {
                box?.remove();
                box = el('div', 'filter-bar');
                const b = el('button', 'button ghost small', 'Filter zurücksetzen'); b.type = 'button'; b.addEventListener('click', () => box._reset());
                box.append(el('span'), b);
                host.before(box);
            }
            box._reset = reset;
            const text = (total == null ? `${shown.toLocaleString(bastionLang.numbers)} ${shown === 1 ? 'Eintrag passt' : 'Einträge passen'} zum Filter` : shown ? `${shown.toLocaleString(bastionLang.numbers)} von ${total.toLocaleString(bastionLang.numbers)} ${word}` : `Nichts passt zum Filter (${total.toLocaleString(bastionLang.numbers)} ${total === 1 ? 'Eintrag' : 'Einträge'})`)
                + (unseen.length ? `, auch nach ${unseen.length === 1 ? 'der ausgeblendeten Spalte' : 'den ausgeblendeten Spalten'} ${unseen.map(x => `„${x}“`).join(', ')}` : '');
            if (box.firstChild.textContent !== text) box.firstChild.textContent = text;
        };
    }

    // ---- Listen mit eigenem Stand ----
    /**
     * Für Listen, die ihre Einträge und Filter selbst halten: { table, cols, items, value, label, change }.
     * Kommen die Einträge seitenweise vom Server, liefert load(key) statt items und value die Werte mit Anzahl.
     * range(key) = Zahlenspalte mit von/bis, name(key, wert) = Beschriftung eines Werts in der Auswahl.
     * cols() = gewählte Werte je Spalte { key: [werte] }, items() = Einträge nach allen übrigen Filtern, value(eintrag, key) = Text oder mehrere.
     */
    function columns({ table, cols, items, value, label, change, load, range, name, prefix = 'f' }) {
        const buttons = new Map(), show = bar(table);
        // Kommen die Werte vom Server, bleiben sie so, wie er sie kennt.
        const [keep, open] = load ? [v => v, v => v] : [pack, unpack];
        const values = (item, k) => [value(item, k)].flat().map(clean);
        const pass = (item, except) => Object.entries(cols()).every(([k, list]) => k === except || !list?.length || values(item, k).some(v => list.some(x => range?.(k) ? covers(v, x) : clean(open(x)) === v)));
        const set = (k, chosen) => { if (chosen.size) cols()[k] = [...chosen].map(keep); else delete cols()[k]; change(); };
        return {
            pass,
            button(k) {
                const b = button(label(k), btn => {
                    const chosen = new Set((cols()[k] || []).map(v => clean(open(v))));
                    popup(btn, {
                        label: label(k), chosen, change: () => set(k, chosen), range: !!range?.(k),
                        load() {
                            if (load) return load(k);
                            const map = new Map();
                            for (const i of items()) if (pass(i, k)) for (const v of new Set(values(i, k))) map.set(v, (map.get(v) || 0) + 1);
                            return name ? [...map].map(([v, n]) => [v, n, name(k, v)]) : map;
                        },
                    });
                });
                buttons.set(k, b);
                return b;
            },
            /** Nach jedem Zeichnen: Zahlen an den Köpfen, Zeile über der Tabelle, Adresse. */
            draw(shown, total) {
                const now = Object.fromEntries(Object.entries(cols()).filter(([, v]) => v?.length));
                for (const [k, b] of buttons) b.mark(now[k]?.length || 0);
                show(shown, total, Object.keys(now).length > 0, () => { for (const k of Object.keys(cols())) delete cols()[k]; change(); }, undefined, Object.keys(now).filter(k => !buttons.get(k)?.closest('th')?.isConnected || buttons.get(k).closest('.col-off')).map(label));
                url.write(now, prefix);
            },
        };
    }
    /** Filter aus der Adresse, null ohne. Weichen sie von den gespeicherten ab, kam der Link von woanders und gilt allein. */
    function shared(stored, prefix = 'f') {
        const cols = url.read(prefix), same = a => JSON.stringify(Object.entries(a || {}).filter(([, v]) => v?.length).map(([k, v]) => [k, [...v].sort()]).sort((x, y) => x[0] < y[0] ? -1 : 1));
        return Object.keys(cols).length && same(cols) !== same(stored) ? cols : null;
    }

    // ---- Tabellen ----
    const tables = new Map();
    let numbered = 0;
    /** Titel der Spalten mit ihrer Stelle, verbundene Köpfe zählen mit ihrer Breite. */
    function heads(table) {
        const out = [], seen = new Set();
        let at = 0;
        for (const th of table.tHead?.rows[table.tHead.rows.length - 1]?.cells ?? []) {
            const col = th.colAt ?? at, label = (th.dataset.filterLabel ?? textOf(th).replace(/\s+/g, ' ')).trim();
            at += th.colSpan;
            if (!label || th.colSpan > 1 || th.dataset.filter === 'off' || th.matches('.sel, .rd-check, .live-actions, .inf-act')) continue;
            const name = th.dataset.col || slug(bastionGerman(label));
            let key = name;
            for (let n = 2; seen.has(key); n++) key = `${name}-${n}`;
            seen.add(key);
            out.push({ th, col, label, key });
        }
        out.width = at;
        return out;
    }
    /** Hat columns.js die Zellen umgehängt, kennt jede ihre ursprüngliche Stelle. */
    function cellAt(tr, col) { let at = 0; for (const td of tr.cells) if (td.colAt === col) return td; for (const td of tr.cells) { if (col < at + td.colSpan) return td; at += td.colSpan; } return null; }

    function create(table, source = null) {
        const inside = source?.url === false || !!table.closest('dialog, tr'), prefix = inside ? null : table.dataset.filterKey || (numbered++ ? `f${numbered}` : 'f');
        const state = new Map(Object.entries(prefix ? url.read(prefix) : {}).map(([k, v]) => [k, new Set(v.map(unpack))]));
        const show = bar(table);
        let built = new WeakMap();
        const active = () => [...state.values()].some(s => s.size);
        /** Gefilterte Spalten, die gerade ausgeblendet sind. */
        const unseen = () => t.heads.filter(h => state.get(h.key)?.size && h.th.classList.contains('col-off')).map(h => h.label);
        const rowOf = item => { if (!source) return item; let tr = built.get(item); if (!tr) built.set(item, tr = item instanceof HTMLTableRowElement ? item : source.row(item)); return tr; };
        const passes = (item, except) => {
            const cols = t.heads;
            return cols.every(h => h.key === except || !state.get(h.key)?.size || valuesOf(cellAt(rowOf(item), h.col)).some(v => state.get(h.key).has(v)));
        };
        /** Zeilen mit Daten. Eine Zeile über die ganze Breite ist ein Hinweis oder gehört zur Zeile darüber. */
        const wide = tr => tr.cells.length === 1 && t.heads.width > 1 && tr.cells[0].colSpan > 1;
        const dataRows = () => [...table.tBodies].flatMap(b => [...b.rows]).filter(tr => !wide(tr));
        // Die Liste kann schon selbst gefiltert haben, etwa über ihr Suchfeld. Diese Zeilen zählen nicht mit.
        const items = () => source ? source.items() : dataRows().filter(tr => !tr.hidden);

        const t = {
            heads: [], source,
            pass: item => !active() || passes(item),
            /** Für Listen mit eigener Seitenzahl: filtert alle Einträge und zeigt die Anzahl über der Tabelle. */
            apply(list) {
                sync();
                if (!active()) { show(0, 0, false); return list; }
                const hits = list.filter(i => passes(i));
                show(hits.length, list.length, true, reset, undefined, unseen());
                return hits;
            },
            /** Einträge haben sich geändert, ohne neu zu sein. */
            refresh() { built = new WeakMap(); },
            /** Die Liste zeigt etwas anderes, etwa einen anderen Ordner. */
            clear() { if (active()) { state.clear(); if (prefix) url.write({}, prefix); sync(); } },
            sync,
        };
        function reset() { state.clear(); changed(); }
        function changed() {
            if (prefix) url.write(Object.fromEntries([...state].filter(([, s]) => s.size).map(([k, s]) => [k, [...s].map(pack)])), prefix);
            sync();
            if (source) source.change(); else filterRows();
            table.dispatchEvent(new CustomEvent('bastion:filter', { bubbles: true }));
        }
        function counts(h) {
            const map = new Map();
            for (const i of items()) if (passes(i, h.key)) for (const v of new Set(valuesOf(cellAt(rowOf(i), h.col)))) map.set(v, (map.get(v) || 0) + 1);
            return map;
        }
        function sync() {
            t.heads = heads(table);
            for (const h of t.heads) {
                let b = [...h.th.children].find(c => c.matches('.th-filter'));
                if (!b) {
                    b = button(h.label, btn => {
                        const now = t.heads.find(x => x.th === btn.closest('th'));
                        if (!now) return;
                        if (!state.has(now.key)) state.set(now.key, new Set());
                        popup(btn, { label: now.label, load: () => counts(now), chosen: state.get(now.key), change: changed });
                    });
                    h.th.append(b);
                }
                b.mark(state.get(h.key)?.size || 0);
            }
        }
        function filterRows() {
            if (source) return;
            const on = active();
            let keep = true, shown = 0, total = 0;
            for (const tr of [...table.tBodies].flatMap(b => [...b.rows])) {
                if (!wide(tr)) { keep = !on || passes(tr); if (!tr.hidden) { total++; if (keep) shown++; } }
                if (tr.classList.contains('cf-out') === keep) tr.classList.toggle('cf-out', !keep);
            }
            show(shown, total, on && total > 0, reset, table.dataset.filterWord, unseen());
            if (on) uncheck();
        }
        /** Was der Filter ausblendet, darf nicht ausgewählt bleiben: Aktionen gelten nur für das, was man sieht. */
        function uncheck() {
            for (let left = 2000; left > 0; left--) {
                const box = table.querySelector('tr.cf-out > :is(td.sel, td.rd-check) input[type="checkbox"]:checked:not(:disabled)');
                if (!box) return;
                box.checked = false;
                box.dispatchEvent(new Event('change', { bubbles: true }));
            }
        }
        t.filterRows = filterRows;
        tables.set(table, t);
        sync();
        return t;
    }

    function scan() {
        for (const [table, t] of tables) if (!table.isConnected && !t.source) tables.delete(table);
        for (const table of document.querySelectorAll('table.devices')) {
            if (!table.tHead || table.dataset.filter === 'off' || table.dataset.filter === 'own') continue;
            const t = tables.get(table) ?? create(table);
            t.sync(); t.filterRows();
        }
    }
    window.bastionFilter = {
        popup, button, url, bar, columns, shared, clean, Empty,
        /** items() = alle Einträge nach den übrigen Filtern der Liste, row(eintrag) = Zeile dazu, change() = Liste neu zeichnen, ab Seite 1.
            url: false = nicht in der Adresse. Sind die Einträge schon Zeilen, braucht es row nicht. */
        attach: (table, source) => create(table, source),
    };
    document.addEventListener('change', e => {
        const table = e.target.closest?.('thead') && e.target.closest('table'), t = table && tables.get(table);
        if (t && !t.source) setTimeout(t.filterRows);
        // Schalter und Auswahlfelder in einer Zelle ändern deren Wert erst nach dem Filtern, die Zeile bleibt deshalb bis zur nächsten Änderung stehen.
    });
    // Nach dem Ein- oder Ausblenden stimmt der Hinweis über der Tabelle nicht mehr.
    document.addEventListener('bastion:columns', e => { const t = tables.get(e.target); if (t) t.source ? t.source.change() : t.filterRows(); });
    const start = () => {
        scan();
        // Zeilen und Köpfe, die Skripte neu zeichnen, bekommen Knöpfe und Filter, noch bevor sie zu sehen sind.
        new MutationObserver(list => { if (list.some(m => m.target.nodeType === Node.ELEMENT_NODE && (m.target.closest('table') || [...m.addedNodes].some(n => n.nodeType === Node.ELEMENT_NODE && (n.matches('table') || n.querySelector('table')))))) scan(); })
            .observe(document.body, { childList: true, subtree: true });
        // Blendet die Liste selbst Zeilen ein oder aus, stimmt die Anzahl darüber nicht mehr.
        new MutationObserver(list => { for (const table of new Set(list.map(m => m.target.closest('table')))) { const t = tables.get(table); if (t && !t.source) t.filterRows(); } })
            .observe(document.body, { subtree: true, attributes: true, attributeFilter: ['hidden'] });
    };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
