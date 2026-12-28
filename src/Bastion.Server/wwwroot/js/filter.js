// Filter im Spaltenkopf (ab 0.68.8), überall gleich: Trichter anklicken, Werte einschließen oder ausschließen (Auswahl in pick.js). Jede Tabelle der Klasse „devices“ bekommt ihn von selbst,
// auch in Dialogen und wenn ein Skript sie erst später baut. Lädt eine Liste nur einen Teil ihrer Zeilen ins Fenster, meldet sie sich mit
// bastionFilter.attach an, dann gilt der Filter für alle Einträge. Kommen die Zeilen seitenweise vom Server, fragt sie ihn selbst und nutzt nur popup.
//   data-filter="off" am th          Spalte ohne Filter
//   data-filter="own" an der table   die Liste hat ihre eigenen Knöpfe
//   data-filter="…" an der Zelle     Wert zum Filtern statt des Textes (mehrere durch Zeilenumbruch getrennt)
// Dieselben Tabellen lassen sich am Spaltennamen sortieren (ab 0.80.0), siehe sort.js.
(() => {
    'use strict';
    const Empty = '(leer)';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const Funnel = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16l-6 7v6l-4 2v-8z" /></svg>';
    const Sort = window.bastionSort;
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
    /** Wert einer Zelle zum Sortieren, mit Uhrzeit und allem, was der Filter weglässt. */
    function sortOf(td) {
        if (!td) return '';
        const own = td.dataset.sort ?? td.dataset.value ?? td.querySelector('time[datetime]')?.getAttribute('datetime') ?? td.querySelector(':scope [data-sort-value]')?.dataset.sortValue;
        if (own != null) return own !== '' && !Number.isNaN(Number(own)) ? Number(own) : own;
        const text = textOf(td.querySelector(Main) ?? td).trim();
        return text || (valuesOf(td)[0] === Empty ? '' : valuesOf(td)[0]);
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
    // Gewählt ist überall { in, out }: eingeschlossene und ausgeschlossene Werte (ab 0.76.0). In der Adresse, in Vorlagen und beim Server steht ein
    // ausgeschlossener Wert mit „!“ davor. Alte Vorlagen ohne Ausschlüsse gelten damit unverändert.
    const none = () => ({ in: new Set(), out: new Set() });
    const size = c => c ? c.in.size + c.out.size : 0;
    const same = v => v;
    /** Aus Texten wird die Auswahl, open() macht aus einem gespeicherten Wert den angezeigten. */
    function parse(list, open = same) {
        const c = none();
        for (const v of list || []) if (v.startsWith('!')) c.out.add(open(v.slice(1))); else c.in.add(open(v));
        return c;
    }
    const build = (c, keep = same) => [...[...c.in].map(keep), ...[...c.out].map(v => '!' + keep(v))];
    /** Passt, was mindestens einen eingeschlossenen und keinen ausgeschlossenen Wert hat. */
    const fits = (c, values, test = (set, v) => set.has(v)) => (!c.in.size || values.some(v => test(c.in, v))) && !(c.out.size && values.some(v => test(c.out, v)));
    /** Öffnet die Werte einer Spalte unter dem Knopf, ein zweiter Klick schließt sie. load() liefert [Wert, Anzahl, Beschriftung], auch als Promise. */
    const popup = (button, o) => window.bastionPick.open(button, { ...o, order: o.range ? (a, b) => order(a[0], b[0]) : (a, b) => order(a[2] ?? a[0], b[2] ?? b[0]) });

    /** Knopf mit dem Trichter für einen Spaltenkopf. mark(chosen) zeigt, wie viele Werte ein- und ausgeschlossen sind. */
    function button(label, click) {
        const b = el('button', 'th-filter');
        b.type = 'button'; b.innerHTML = Funnel; b.setAttribute('aria-haspopup', 'dialog'); b.setAttribute('aria-expanded', 'false');
        b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); click(b); });
        b.addEventListener('dblclick', e => e.stopPropagation());
        const plus = el('span', 'th-filter-n'), minus = el('span', 'th-filter-n out'); b.append(plus, minus);
        const set = (node, text) => { if (node.textContent !== text) node.textContent = text; };
        b.mark = chosen => {
            const i = chosen?.in.size ?? 0, o = chosen?.out.size ?? 0;
            set(plus, i ? String(i) : ''); set(minus, o ? '−' + o : '');
            const th = b.closest('th');
            th?.classList.toggle('filtered', i + o > 0); th?.classList.toggle('filtered-out', !i && o > 0);
            const parts = [i && `${i} ${bastionSay('eingeschlossen')}`, o && `${o} ${bastionSay('ausgeschlossen')}`].filter(Boolean).join(', ');
            const text = `${label} filtern` + (parts && ': ' + parts);
            if (b.getAttribute('aria-label') !== text) { b.setAttribute('aria-label', text); b.dataset.tip = parts || 'Filtern'; }
        };
        b.mark(null);
        return b;
    }

    // Gewählte Werte stehen in der Adresse und in Vorlagen auf Deutsch. „=“ davor heißt: ein Name, der nur zufällig wie ein Text oder ein Ausschluss aussieht.
    const pack = v => /^[=!]/.test(v) || bastionGerman(v) === v && bastionSay(v) !== v ? '=' + v : bastionGerman(v);
    const unpack = v => v.startsWith('=') ? v.slice(1) : bastionSay(v);

    // Beim Server bleibt ein Wert, wie er ist, nur ein echtes „!“ am Anfang braucht ein „=“ davor (Recent/Picked.cs liest es genauso).
    const guard = v => /^(!|=[=!])/.test(v) ? '=' + v : v, unguard = v => /^=(!|=[=!])/.test(v) ? v.slice(1) : v;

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
     * sort(key) = { kind(), get(), set(richtung) } für die drei Möglichkeiten oben im Menü, siehe sort.js.
     * cols() = gewählte Werte je Spalte { key: [werte] }, items() = Einträge nach allen übrigen Filtern, value(eintrag, key) = Text oder mehrere.
     */
    function columns({ table, cols, items, value, label, change, load, range, name, sort, prefix = 'f' }) {
        const buttons = new Map(), show = bar(table);
        // Kommen die Werte vom Server, bleiben sie so, wie er sie kennt.
        const [keep, open] = load ? [guard, unguard] : [pack, unpack];
        const known = new WeakMap();
        /** Auswahl einer Spalte, einmal gelesen je gespeicherter Liste. */
        const chosenOf = k => { const list = cols()[k]; if (!list?.length) return null; let c = known.get(list); if (!c) known.set(list, c = parse(list, v => clean(open(v)))); return c; };
        const values = (item, k) => [value(item, k)].flat().map(clean);
        const within = (set, v) => [...set].some(x => covers(v, x));
        const pass = (item, except) => Object.keys(cols()).every(k => { const c = k === except ? null : chosenOf(k); return !c || fits(c, values(item, k), range?.(k) ? within : undefined); });
        const set = (k, chosen) => { if (size(chosen)) cols()[k] = build(chosen, keep); else delete cols()[k]; change(); };
        return {
            pass,
            button(k) {
                const b = button(label(k), btn => {
                    const chosen = parse(cols()[k], v => clean(open(v)));
                    popup(btn, {
                        label: label(k), chosen, change: () => set(k, chosen), range: !!range?.(k), sort: sort?.(k),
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
                for (const [k, b] of buttons) b.mark(chosenOf(k));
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
            if (!label || th.colSpan > 1 || th.matches('.sel, .rd-check, .live-actions, .inf-act, .ck-acts, .take-actions')) continue;
            const name = th.dataset.col || slug(bastionGerman(label));
            let key = name;
            for (let n = 2; seen.has(key); n++) key = `${name}-${n}`;
            seen.add(key);
            out.push({ th, col, label, key, filter: th.dataset.filter !== 'off', sort: th.dataset.sort !== 'off' && bastionGerman(label) !== 'Aktionen' });
        }
        out.width = at;
        return out;
    }
    /** Hat columns.js die Zellen umgehängt, kennt jede ihre ursprüngliche Stelle. */
    function cellAt(tr, col) { let at = 0; for (const td of tr.cells) if (td.colAt === col) return td; for (const td of tr.cells) { if (col < at + td.colSpan) return td; at += td.colSpan; } return null; }

    function create(table, source = null) {
        const inside = source?.url === false || !!table.closest('dialog, tr'), prefix = inside ? null : table.dataset.filterKey || (numbered++ ? `f${numbered}` : 'f');
        const state = new Map(Object.entries(prefix ? url.read(prefix) : {}).map(([k, v]) => [k, parse(v, unpack)]));
        const show = bar(table);
        const sortName = prefix && prefix + 'sort';
        let sort = null, moved = false;
        const wanted = sortName && new URLSearchParams(location.search).get(sortName);
        if (wanted) sort = wanted.startsWith('-') ? { key: wanted.slice(1), dir: -1 } : { key: wanted, dir: 1 };
        let built = new WeakMap();
        const active = () => [...state.values()].some(size);
        /** Gefilterte Spalten, die gerade ausgeblendet sind. */
        const unseen = () => t.heads.filter(h => size(state.get(h.key)) && h.th.classList.contains('col-off')).map(h => h.label);
        const rowOf = item => { if (!source) return item; let tr = built.get(item); if (!tr) built.set(item, tr = item instanceof HTMLTableRowElement ? item : source.row(item)); return tr; };
        const passes = (item, except) => {
            const cols = t.heads;
            return cols.every(h => h.key === except || !size(state.get(h.key)) || fits(state.get(h.key), valuesOf(cellAt(rowOf(item), h.col))));
        };
        /** Zeilen mit Daten. Eine Zeile über die ganze Breite ist ein Hinweis oder gehört zur Zeile darüber. */
        const wide = tr => tr.cells.length === 1 && t.heads.width > 1 && tr.cells[0].colSpan > 1;
        const dataRows = () => [...table.tBodies].flatMap(b => [...b.rows]).filter(tr => !wide(tr));
        // Die Liste kann schon selbst gefiltert haben, etwa über ihr Suchfeld. Diese Zeilen zählen nicht mit.
        const items = () => source ? source.items() : dataRows().filter(tr => !tr.hidden);

        // ---- Sortieren ----
        const seat = new WeakMap(); // Platz jeder Zeile in der normalen Reihenfolge
        const sorted = () => sort && t.heads.find(h => h.key === sort.key && h.sort) || null;
        /** Wert eines Eintrags: aus den Daten der Liste, aus dem data-Attribut der Zeile oder aus der Zelle. */
        function valueOf(item, h) {
            const key = h.th.dataset.sort, given = Sort.of(table), data = item instanceof HTMLTableRowElement ? item.sortItem : item;
            if (key && data && given) { const v = given.of(data, key); if (v !== undefined) return v; }
            if (key && item instanceof HTMLTableRowElement && item.dataset[key] !== undefined) return item.dataset[key];
            return sortOf(cellAt(rowOf(item), h.col));
        }
        const kindOf = h => Sort.of(table)?.kinds[h.th.dataset.sort] ?? h.th.dataset.sortKind;
        function inOrder(list) {
            const h = sorted(), rows = list[0] instanceof HTMLTableRowElement && table.contains(list[0]);
            // Stehen die Zeilen schon in der Tabelle, zählt ihr gemerkter Platz, denn sie sind vielleicht gerade umgehängt.
            if (rows) list = [...list].sort((a, b) => seat.get(a) - seat.get(b));
            const out = pick(h, list);
            if (rows && (h || moved)) {
                const body = list[0].parentElement, all = [...body.rows], shown = new Set(out), next = [...out, ...all.filter(r => !shown.has(r)).sort((a, b) => seat.get(a) - seat.get(b))];
                if (next.some((r, i) => r !== all[i])) body.append(...next);
                moved = !!h;
            }
            return out;
        }
        /** Merkt sich die normale Reihenfolge, solange nicht sortiert ist. Neue Zeilen kommen ans Ende. */
        function seats() {
            for (const body of table.tBodies) {
                const rows = [...body.rows];
                if (!moved || rows.every(tr => !seat.has(tr))) { rows.forEach((tr, i) => seat.set(tr, i)); continue; }
                // Der Server weiß, wo eine neue Zeile hingehört, auch wenn hier gerade anders sortiert ist.
                const given = window.bastionFresh?.order(body).filter(tr => tr?.parentNode === body) ?? [];
                if (given.length && rows.some(tr => !seat.has(tr))) given.forEach((tr, i) => seat.set(tr, i));
                let last = Math.max(0, ...rows.map(tr => seat.get(tr) ?? 0));
                for (const tr of rows) if (!seat.has(tr)) seat.set(tr, ++last);
            }
        }
        function pick(h, list) {
            return h ? Sort.order(list, i => valueOf(i, h), sort.dir, { label: h.label, kind: kindOf(h), before: source?.before }) : list;
        }
        /** Hängt die Zeilen um. Eine Zeile über die ganze Breite und eine mit data-part bleibt bei der darüber, Überschriften (cf-group) sind sortiert ausgeblendet. */
        function moveRows() {
            const h = sorted();
            seats();
            if (!h && !moved) return;
            for (const body of table.tBodies) {
                const rows = [...body.rows];
                // Wer gerade in eine Zeile tippt, soll sie nicht verlieren.
                if (body.contains(document.activeElement) && document.activeElement.matches('input:not([type="checkbox"], [type="radio"]), select, textarea')) continue;
                const groups = [];
                for (const tr of [...rows].sort((a, b) => seat.get(a) - seat.get(b))) if (groups.length && !tr.matches('.cf-group') && (wide(tr) || 'part' in tr.dataset)) groups.at(-1).push(tr); else groups.push([tr]);
                const out = (h ? Sort.order(groups, g => wide(g[0]) ? null : valueOf(g[0], h), sort.dir, { label: h.label, kind: kindOf(h) }) : groups).flat();
                if (out.some((tr, i) => tr !== rows[i])) body.append(...out);
            }
            moved = !!h;
        }
        function sortBy(next) {
            sort = next;
            if (sortName) {
                const u = new URL(location.href);
                if (sort) u.searchParams.set(sortName, (sort.dir < 0 ? '-' : '') + sort.key); else u.searchParams.delete(sortName);
                if (u.href !== location.href) history.replaceState(history.state, '', u);
            }
            sync();
            if (source) source.change(); else { moveRows(); filterRows(); }
            table.dispatchEvent(new CustomEvent('bastion:sort', { bubbles: true }));
        }
        /** Was das Menü einer Spalte zum Sortieren braucht. */
        const sorting = h => h.sort && {
            kind: () => Sort.keys(items().slice(0, 500).map(i => valueOf(i, h)), h.label, kindOf(h)).kind,
            get: () => !sorted() ? 0 : sort.key === h.key ? sort.dir : null,
            set: dir => sortBy(dir ? { key: h.key, dir } : null),
        };

        const t = {
            heads: [], source,
            /** Klick auf den Namen einer Spalte. */
            turn(th) { sync(); const h = t.heads.find(x => x.th === th && x.sort); if (h) sortBy(Sort.next(sort, h.key)); return !!h; },
            /** Sortiert, falls gewählt, sonst bleibt die Liste, wie sie ist. */
            order: list => inOrder(list),
            get sorted() { return !!sorted(); },
            moveRows,
            pass: item => !active() || passes(item),
            /** Für Listen mit eigener Seitenzahl: filtert alle Einträge und zeigt die Anzahl über der Tabelle. */
            apply(list) {
                sync(); seats();
                if (!active()) { show(0, 0, false); return inOrder(list); }
                const hits = inOrder(list.filter(i => passes(i)));
                show(hits.length, list.length, true, reset, undefined, unseen());
                return hits;
            },
            /** Einträge haben sich geändert, ohne neu zu sein. */
            refresh() { built = new WeakMap(); },
            /** Die Liste zeigt etwas anderes, etwa einen anderen Ordner. */
            /** Auswahl als { spalte: [werte] }, etwa für eine Vorlage. */
            read: () => Object.fromEntries([...state].filter(([, s]) => size(s)).map(([k, s]) => [k, build(s, pack)])),
            write(cols) { state.clear(); for (const [k, v] of Object.entries(cols || {})) state.set(k, parse(v, unpack)); changed(); },
            clear() { if (active()) { state.clear(); if (prefix) url.write({}, prefix); sync(); } },
            sync,
        };
        function reset() { state.clear(); changed(); }
        function changed() {
            if (prefix) url.write(t.read(), prefix);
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
            table.classList.toggle('is-sorted', !!sorted());
            for (const h of t.heads) {
                if (h.sort) {
                    h.th.classList.add('can-sort');
                    if (!h.th.hasAttribute('tabindex')) h.th.tabIndex = 0;
                    Sort.mark(h.th, sort?.key === h.key ? sort.dir : 0);
                }
                if (!h.filter) continue;
                let b = [...h.th.children].find(c => c.matches('.th-filter'));
                if (!b) {
                    b = button(h.label, btn => {
                        const now = t.heads.find(x => x.th === btn.closest('th'));
                        if (!now) return;
                        if (!state.has(now.key)) state.set(now.key, none());
                        popup(btn, { label: now.label, load: () => counts(now), chosen: state.get(now.key), change: changed, sort: sorting(now) });
                    });
                    h.th.append(b);
                }
                b.mark(state.get(h.key));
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
            t.sync();
            if (!t.source) t.moveRows();
            t.filterRows();
        }
    }
    // Ein Klick auf den Kopf sortiert, außer er gilt etwas darin: Trichter, Kästchen, Breite.
    const headOf = target => {
        const th = target.closest?.('thead th.can-sort');
        return th && !target.closest('button, input, select, a, label, .cw-grip') && tables.get(th.closest('table')) ? th : null;
    };
    document.addEventListener('click', e => { const th = headOf(e.target); if (th) tables.get(th.closest('table')).turn(th); });
    document.addEventListener('keydown', e => {
        if (e.key !== 'Enter' && e.key !== ' ' || !e.target.matches?.('thead th.can-sort') || !headOf(e.target)) return;
        e.preventDefault(); tables.get(e.target.closest('table')).turn(e.target);
    });
    window.bastionFilter = {
        popup, button, url, bar, columns, shared, clean, Empty, none, size, fits,
        /** Auswahl aus Texten und zurück, in der Schreibweise des Servers. */
        parse: list => parse(list, unguard), build: chosen => build(chosen, guard),
        /** items() = alle Einträge nach den übrigen Filtern der Liste, row(eintrag) = Zeile dazu, change() = Liste neu zeichnen, ab Seite 1.
            before(a, b) = Vorrang beim Sortieren, etwa Ordner vor Dateien.
            url: false = nicht in der Adresse. Sind die Einträge schon Zeilen, braucht es row nicht. */
        attach: (table, source) => create(table, source),
        of: table => tables.get(table) ?? create(table),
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
        // Neue Werte in vorhandenen Zeilen (fresh.js) ändern vielleicht, was passt und wo es steht.
        document.addEventListener('bastion:fresh', scan);
        // Blendet die Liste selbst Zeilen ein oder aus, stimmt die Anzahl darüber nicht mehr.
        new MutationObserver(list => { for (const table of new Set(list.map(m => m.target.closest('table')))) { const t = tables.get(table); if (t && !t.source) t.filterRows(); } })
            .observe(document.body, { subtree: true, attributes: true, attributeFilter: ['hidden'] });
    };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
