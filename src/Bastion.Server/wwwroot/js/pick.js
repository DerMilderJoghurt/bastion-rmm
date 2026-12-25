// Filter mit drei Zuständen (ab 0.76.0): Ein Klick schließt einen Eintrag ein (grün), der zweite schließt ihn aus (rot), der dritte hebt es auf. Ein Rechtsklick schließt gleich aus.
//   <select data-pick>                                               wird von selbst zu so einem Feld, value ist dann „a“, „!b“ oder mehreres mit Zeilenumbruch
//   bastionPick.has(value, wert)                                     passt ein Wert (oder einer von mehreren) dazu?
// sort = Sortieren oben im Menü einer Spalte, siehe sort.js.
//   bastionPick.field({ label, all, load, chosen, names, change })   Feld für eine Filterleiste, sync() zeichnet es neu
//   bastionPick.head({ label, load, chosen, change })                derselbe Filter als Trichter im Spaltenkopf
//   bastionPick.chips(knöpfe, { get, set })                          Schnellfilter als Knöpfe
// chosen = { in: Set, out: Set } gehört der Seite, change() läuft nach jeder Änderung daran. load() liefert [[Wert, Anzahl, Beschriftung], …], auch als Promise.
// names(wert) ergibt die Beschriftung, bevor die Liste einmal geladen war. range = Zahlenspalte, dazu gibt es Felder von/bis (Bereich als „2..5“).
(() => {
    'use strict';
    const { el, icon, input, button } = window.bastionDom, F = window.bastionFilter, MaxShown = 300, SearchFrom = 9, Range = /^(\d*)\.\.(\d*)$/;
    const Path = { funnel: 'M4 5h16l-6 7v6l-4 2v-8z', caret: 'M6 9l6 6 6-6', search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500', on: 'M5 13l4 4L19 7', off: 'M6 12h12' };
    let pop = null, anchor = null, settled = 0;
    function close(focus) {
        if (!pop) return;
        const from = anchor;
        pop.remove(); from.setAttribute('aria-expanded', 'false'); pop = anchor = null;
        if (focus) from.focus();
    }
    const state = (chosen, v) => chosen.in.has(v) ? 'in' : chosen.out.has(v) ? 'out' : '';
    const size = F.size;

    async function open(knob, o) {
        const again = anchor === knob;
        close();
        if (again) return;
        anchor = knob; knob.setAttribute('aria-expanded', 'true');
        const search = input('', { type: 'search', placeholder: 'Suchen' }), list = el('div', 'pk-list'), count = el('span', 'pk-count'), clear = button('Zurücksetzen', 'ghost small', () => { o.chosen.in.clear(); o.chosen.out.clear(); changed(); search.focus(); });
        const hits = button('Alle Treffer wählen', 'ghost small', () => { for (const [v] of found()) { o.chosen.out.delete(v); o.chosen.in.add(v); } changed(); search.focus(); });
        const box = pop = el('div', 'pk-pop', o.sort && window.bastionSort.menu(o.sort), el('p', 'pk-hint', 'Klick: einschließen, noch einmal: ausschließen, noch einmal: aus. Rechtsklick schließt gleich aus.'), el('label', 'tokens-search', icon(Path.search), search), list, o.range && between(), el('div', 'pk-foot', count, hits, clear));
        box.setAttribute('role', 'dialog'); box.setAttribute('aria-label', o.label);
        search.setAttribute('aria-label', 'Suchen');
        box.dataset.colFilter = ''; hits.hidden = true;
        list.append(el('p', 'muted pk-empty', 'Lade …'));
        // In einem Fenster liegt nur obenauf, was darin steht.
        (knob.closest('dialog') || document.body).append(box);
        let entries = null;
        function place() {
            const r = knob.getBoundingClientRect(), below = innerHeight - r.bottom - 12, up = below < 300 && r.top > below;
            box.style.minWidth = Math.max(280, Math.min(r.width, 420)) + 'px';
            box.style.maxHeight = Math.max(220, Math.min(460, up ? r.top - 12 : below)) + 'px';
            box.style.left = Math.max(6, Math.min(r.left, innerWidth - box.offsetWidth - 6)) + 'px';
            box.style.top = (up ? r.top - 6 - box.offsetHeight : r.bottom + 6) + 'px';
        }
        /** Von/bis für Zahlenspalten (ab 0.70.1). */
        function between() {
            const now = Range.exec([...o.chosen.in].find(v => Range.test(v)) || '..'), row = el('div', 'pk-range');
            const field = (text, value) => { const i = input(value, { type: 'number' }); i.min = 0; i.step = 1; i.setAttribute('aria-label', `${bastionSay(o.label)} ${bastionSay(text)}`); row.append(el('span', 'muted', text), i); i.addEventListener('input', set); return i; };
            const from = field('von', now[1]), to = field('bis', now[2]), n = i => /^\d{1,6}$/.test(i.value) ? String(+i.value) : '';
            function set() {
                for (const v of [...o.chosen.in]) if (Range.test(v)) o.chosen.in.delete(v);
                if (n(from) || n(to)) o.chosen.in.add(`${n(from)}..${n(to)}`);
                changed();
            }
            row.append(button('mind. 1', 'ghost small', () => { from.value = 1; to.value = ''; set(); }));
            clear.addEventListener('click', () => { from.value = to.value = ''; });
            return row;
        }
        const found = () => { const q = search.value.trim().toLowerCase(); return (entries || []).filter(([v, , t]) => !q || String(t ?? v).toLowerCase().includes(q)); };
        function marks() {
            const { in: plus, out: minus } = o.chosen;
            count.replaceChildren(...[[plus.size, 'in', 'eingeschlossen'], [minus.size, 'out', 'ausgeschlossen']].filter(([n]) => n).map(([n, k, t]) => el('span', 'pk-' + k, `${n} ${bastionSay(t)}`)));
            clear.disabled = !size(o.chosen);
            for (const b of list.querySelectorAll('.pk-item')) paint(b, b.value);
        }
        function paint(b, v) {
            const s = state(o.chosen, v);
            b.dataset.state = s; b.setAttribute('aria-checked', s === 'in' ? 'true' : s === 'out' ? 'mixed' : 'false');
            b.firstChild.replaceChildren(...(s ? [icon(s === 'in' ? Path.on : Path.off)] : []));
            b.title = s === 'in' ? bastionSay('Eingeschlossen') : s === 'out' ? bastionSay('Ausgeschlossen') : '';
        }
        function changed() { settled = performance.now() + 1500; marks(); o.change(); }
        function put(v, next) { o.chosen.in.delete(v); o.chosen.out.delete(v); if (next) o.chosen[next].add(v); changed(); }
        function draw() {
            const shown = found();
            hits.hidden = !search.value.trim() || !shown.length;
            list.replaceChildren(...shown.slice(0, MaxShown).map(([v, n, t]) => {
                const b = el('button', 'pk-item', el('i'), el('span', null, t ?? v), n != null && el('small', null, Number(n).toLocaleString(bastionLang.numbers)));
                b.type = 'button'; b.value = v; b.setAttribute('role', 'checkbox');
                b.addEventListener('click', () => put(v, { '': 'in', in: 'out', out: '' }[state(o.chosen, v)]));
                b.addEventListener('contextmenu', e => { e.preventDefault(); e.stopPropagation(); put(v, state(o.chosen, v) === 'out' ? '' : 'out'); });
                return b;
            }));
            if (!shown.length) list.append(el('p', 'muted pk-empty', entries.length ? 'Kein Eintrag passt zur Suche.' : 'Keine Einträge.'));
            else if (shown.length > MaxShown) list.append(el('p', 'muted pk-empty', `${(shown.length - MaxShown).toLocaleString(bastionLang.numbers)} weitere, bitte suchen.`));
            marks();
        }
        search.addEventListener('input', () => entries && draw());
        search.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); if (!hits.hidden) hits.click(); } });
        box.addEventListener('keydown', e => {
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(true); return; }
            if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
            e.preventDefault();
            const all = [search, ...list.querySelectorAll('.pk-item')], i = all.indexOf(document.activeElement);
            all[Math.max(0, Math.min(all.length - 1, i + (e.key === 'ArrowDown' ? 1 : -1)))].focus();
        });
        marks(); place(); search.focus();
        try { entries = [...await o.load()].map(e => [...e]); } catch { if (pop === box) list.replaceChildren(el('p', 'muted pk-empty', 'Die Werte konnten nicht geladen werden.')); return; }
        if (pop !== box) return;
        // Gewähltes bleibt sichtbar, auch wenn es gerade keinen Eintrag dazu gibt.
        const there = new Set(entries.map(e => e[0]));
        for (const v of [...o.chosen.in, ...o.chosen.out]) if (!there.has(v) && !(o.range && Range.test(v))) entries.push([v, 0, o.names?.(v) ?? v]);
        if (o.order) entries.sort((a, b) => !!state(o.chosen, b[0]) - !!state(o.chosen, a[0]) || o.order(a, b));
        search.closest('label').hidden = entries.length < SearchFrom;
        o.loaded?.(entries);
        draw(); place();
        if (entries.length < SearchFrom) list.querySelector('button')?.focus({ preventScroll: true });
    }
    document.addEventListener('pointerdown', e => { if (pop && !pop.contains(e.target) && !anchor.contains(e.target)) close(); }, true);
    window.addEventListener('resize', () => close());
    // Wird die Tabelle durch die Auswahl kürzer, rückt die Seite nach. Das Fenster bleibt dann, wo es ist, damit der nächste Klick denselben Eintrag trifft.
    document.addEventListener('scroll', e => { if (pop && !pop.contains(e.target) && performance.now() > settled) close(); }, true);

    /** Feld für eine Filterleiste. */
    function field(o) {
        const known = new Map(), text = el('span', 'pk-text'), marks = el('span', 'pk-marks'), knob = el('button', 'pk-field', icon(Path.funnel), marks, text, icon(Path.caret));
        knob.type = 'button'; knob.setAttribute('aria-haspopup', 'dialog'); knob.setAttribute('aria-expanded', 'false');
        const nameOf = v => known.get(v) ?? o.names?.(v) ?? v;
        function sync() {
            const { in: plus, out: minus } = o.chosen, all = [...[...plus].map(nameOf), ...[...minus].map(v => '−' + nameOf(v))];
            marks.replaceChildren(...[plus.size && el('b', 'pk-in', String(plus.size)), minus.size && el('b', 'pk-out', '−' + minus.size)].filter(Boolean));
            text.textContent = all.length ? all.join(', ') : bastionSay(o.all); text.classList.toggle('muted', !all.length);
            knob.title = all.length > 1 ? all.join('\n') : ''; knob.setAttribute('aria-label', `${bastionSay(o.label)}: ${text.textContent}`);
        }
        knob.addEventListener('click', () => open(knob, { ...o, loaded: list => { for (const [v, , t] of list) known.set(v, t); sync(); }, change: () => { sync(); o.change(); } }));
        sync();
        return { knob, sync };
    }

    const parsed = new Map();
    /** Der Text eines Filters als Auswahl. Dieselben paar Texte kommen je Zeile wieder, deshalb gemerkt. */
    function read(value) {
        let c = parsed.get(value);
        if (!c) { if (parsed.size > 200) parsed.clear(); parsed.set(value, c = F.parse(value ? String(value).split('\n') : [])); }
        return c;
    }

    /** Macht aus einer Auswahlliste einen Filter mit drei Zuständen. Die Liste bleibt unsichtbar im Baum und behält Name, Einträge und „change“. */
    function select(sel) {
        if (sel.dataset.combo) return;
        sel.dataset.combo = '1'; sel.tabIndex = -1;
        const chosen = F.none(), options = () => [...sel.options].filter(o => o.value !== '');
        const label = sel.getAttribute('aria-label') || sel.closest('label, .dev-field')?.firstChild?.textContent.trim() || '';
        const names = v => options().find(o => o.value === v)?.text ?? (/^([cs]:)?[0-9a-f-]{36}$/.test(v) ? bastionSay('Nicht mehr vorhanden') : undefined);
        const f = field({
            label, chosen, names, get all() { return [...sel.options].find(o => o.value === '')?.text || 'Alle'; },
            load: () => options().filter(o => !o.hidden).map(o => [o.value, null, o.text]),
            change: () => sel.dispatchEvent(new Event('change', { bubbles: true })),
        });
        const put = v => { const c = read(v ?? ''); chosen.in.clear(); chosen.out.clear(); c.in.forEach(x => chosen.in.add(x)); c.out.forEach(x => chosen.out.add(x)); f.sync(); };
        const start = sel.dataset.value ?? sel.value;
        Object.defineProperty(sel, 'value', { configurable: true, get: () => F.build(chosen).join('\n'), set: put });
        const box = el('span', 'pk-select'); sel.before(box); box.append(f.knob, sel);
        for (const a of ['tip', 'tipTitle']) if (sel.dataset[a]) { f.knob.dataset[a] = sel.dataset[a]; delete sel.dataset[a]; }
        sel.focus = () => f.knob.focus();
        const sync = () => { box.hidden = sel.hidden; f.knob.disabled = sel.disabled; f.sync(); };
        new MutationObserver(sync).observe(sel, { childList: true, attributes: true, attributeFilter: ['disabled', 'hidden'] });
        put(start); sync();
    }
    const enhance = root => { if (root.matches?.('select[data-pick]')) select(root); root.querySelectorAll?.('select[data-pick]').forEach(select); };
    // Schon beim Laden der Seite, damit die Skripte darin den Filter gleich so vorfinden. Einträge hinter dem Anfang der Liste liest er später selbst nach.
    new MutationObserver(list => { for (const m of list) for (const n of m.addedNodes) if (n.nodeType === 1 && n.isConnected) enhance(n); }).observe(document.documentElement, { childList: true, subtree: true });

    window.bastionPick = {
        open, field, select,
        has: (value, values) => !value || F.fits(read(value), [values].flat()),
        /** Schnellfilter: get() liefert die gewählten Schlüssel, ausgeschlossene mit „!“ davor, set(liste) übernimmt sie. sync() zeichnet neu. */
        chips(buttons, { key, get, set }) {
            const put = (b, next) => { const k = key(b); set([...get().filter(x => x !== k && x !== '!' + k), ...(next == null ? [] : [next + k])]); };
            const now = b => get().includes(key(b)) ? 'in' : get().includes('!' + key(b)) ? 'out' : '';
            for (const b of buttons) {
                b.addEventListener('click', () => put(b, { '': '', in: '!' }[now(b)]));
                b.addEventListener('contextmenu', e => { e.preventDefault(); e.stopPropagation(); put(b, now(b) === 'out' ? null : '!'); });
            }
            const sync = () => { for (const b of buttons) { const s = now(b); b.classList.toggle('active', s === 'in'); b.classList.toggle('out', s === 'out'); b.setAttribute('aria-pressed', s === 'in' ? 'true' : s === 'out' ? 'mixed' : 'false'); } };
            sync();
            return { sync };
        },
        head(o) {
            const knob = window.bastionFilter.button(o.label, () => open(knob, { ...o, change: () => { sync(); o.change(); } }));
            const sync = () => { knob.mark(o.chosen); };
            sync();
            return { knob, sync };
        },
    };
})();
