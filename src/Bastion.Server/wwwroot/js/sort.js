// Sortieren am Spaltenkopf (ab 0.80.0), überall gleich: Ein Klick auf den Namen der Spalte sortiert aufsteigend, der zweite absteigend, der dritte
// stellt die normale Reihenfolge wieder her. Dieselben drei Möglichkeiten stehen oben im Filtermenü der Spalte. Tabellen der Klasse „devices“ können das
// von selbst (filter.js), sortiert wird nach dem Wert: Zahlen, Größen, Dauer, Datum, Versionen und IP-Adressen nicht nach ihrer Schreibweise.
//   data-sort="wert" an der Zelle      Wert zum Sortieren statt des Textes, eine Zahl oder ein Datum als ISO-Text
//   data-sort="schlüssel" am th        Name der Spalte für bastionSort.values, bei fertigen Zeilen zugleich deren data-Attribut
//   data-sort="off" am th              Spalte ohne Sortieren
//   data-part an der Zeile             gehört zur Zeile darüber und wandert mit
//   bastionSort.values(tabelle, (eintrag, schlüssel) => wert, { schlüssel: art })   Werte aus den Daten der Liste. Baut ein Skript die Zeilen selbst,
//                                      hängt es den Eintrag als tr.sortItem an. undefined heißt: Text der Zelle nehmen
//   bastionSort.list({ get, set, kind }) für Listen mit eigenem Stand (Knöpfe im Kopf, Menü), siehe unten
(() => {
    'use strict';
    const Words = {
        text: ['A bis Z', 'Z bis A'], num: ['Kleinste zuerst', 'Größte zuerst'], date: ['Älteste zuerst', 'Neueste zuerst'],
        dur: ['Kürzeste zuerst', 'Längste zuerst'], ver: ['Niedrigste zuerst', 'Höchste zuerst'], rank: ['Aufsteigend', 'Absteigend'], severity: ['Schlimmste zuerst', 'Harmloseste zuerst'], weight: ['Harmloseste zuerst', 'Schlimmste zuerst'],
    };
    const { comma, numbers, dates } = window.bastionLang;
    const collator = new Intl.Collator(numbers, { numeric: true, sensitivity: 'base' });
    const Num = comma === ',' ? '\\d{1,3}(?:\\.\\d{3})+(?:,\\d+)?|\\d+(?:,\\d+)?|\\d+\\.\\d+' : '\\d{1,3}(?:,\\d{3})+(?:\\.\\d+)?|\\d+(?:\\.\\d+)?';
    const toNumber = s => {
        if (comma === ',') return Number(/^\d{1,3}(\.\d{3})+(,|$)/.test(s) ? s.replace(/\./g, '').replace(',', '.') : s.replace(',', '.'));
        return Number(s.replace(/,/g, ''));
    };
    const Scale = {
        b: 1, byte: 1, bytes: 1, kb: 2 ** 10, kib: 2 ** 10, mb: 2 ** 20, mib: 2 ** 20, gb: 2 ** 30, gib: 2 ** 30, tb: 2 ** 40, tib: 2 ** 40, pb: 2 ** 50,
        'b/s': 1, 'kb/s': 2 ** 10, 'mb/s': 2 ** 20, 'gb/s': 2 ** 30, 'bit/s': 1, 'kbit/s': 1e3, 'mbit/s': 1e6, 'gbit/s': 1e9, 'tbit/s': 1e12,
        hz: 1, khz: 1e3, mhz: 1e6, ghz: 1e9, 'mt/s': 1e6, '%': 1, '€': 1, '°c': 1, w: 1, v: 1, dbm: 1, '″': 1, '"': 1, zoll: 1,
    };
    const Span = { ms: .001, s: 1, sek: 1, sec: 1, sekunde: 1, sekunden: 1, second: 1, seconds: 1, m: 60, min: 60, minute: 60, minuten: 60, minutes: 60, h: 3600, std: 3600, stunde: 3600, stunden: 3600, hour: 3600, hours: 3600, hr: 3600, d: 86400, t: 86400, tag: 86400, tage: 86400, tagen: 86400, day: 86400, days: 86400, woche: 604800, wochen: 604800, week: 604800, weeks: 604800, monat: 2629800, monate: 2629800, monaten: 2629800, month: 2629800, months: 2629800, jahr: 31557600, jahre: 31557600, jahren: 31557600, year: 31557600, years: 31557600 };
    const Number1 = new RegExp(`^[<>≈~≥≤+]?\\s*([−-]?)\\s*(${Num})\\s*([^\\d\\s(,;·]+(?:/s)?)?(.*)$`);
    const Stamp = /^(\d{1,4})([./-])(\d{1,2})\2(\d{1,4})(?!\d)(?:,?\s*(?:um |at )?(\d{1,2}):(\d{2})(?::(\d{2}))?\s*([AP]M)?)?/i;
    const Ip = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![.\d])/;
    const Ago = /^(?:vor (\d+|einer|einem) (\p{L}+)|(\d+|an?) (\p{L}+) ago)/iu;

    function dateOf(s) {
        if (/^\d{4}-\d{2}-\d{2}(T|$)/.test(s)) { const t = Date.parse(s); return Number.isNaN(t) ? null : t; }
        const ago = Ago.exec(s);
        if (ago) { const n = ago[1] ?? ago[3], unit = Span[(ago[2] ?? ago[4]).toLowerCase()]; return unit ? Date.now() - (/\d/.test(n) ? +n : 1) * unit * 1000 : null; }
        if (/^(gerade eben|jetzt|just now|now)\b/i.test(s)) return Date.now();
        const m = Stamp.exec(s), rel = /^(heute|today|gestern|yesterday)(?:,?\s*(?:um |at )?(\d{1,2}):(\d{2}))?/i.exec(s);
        if (rel) { const d = new Date(); d.setHours(+(rel[2] ?? 0), +(rel[3] ?? 0), 0, 0); if (/gestern|yesterday/i.test(rel[1])) d.setDate(d.getDate() - 1); return d.getTime(); }
        if (!m) return null;
        let [y, mo, d] = m[1].length === 4 ? [m[1], m[3], m[4]] : dates === 'en-US' ? [m[4], m[1], m[3]] : [m[4], m[3], m[1]];
        if (y.length === 2) y = '20' + y;
        if (y.length !== 4 || +mo < 1 || +mo > 12 || +d < 1 || +d > 31) return null;
        let h = +(m[5] ?? 0);
        if (m[8]) h = h % 12 + (/p/i.test(m[8]) ? 12 : 0);
        return new Date(+y, +mo - 1, +d, h, +(m[6] ?? 0), +(m[7] ?? 0)).getTime();
    }
    function spanOf(s) {
        let sum = 0, rest = s.toLowerCase().replace(/^(seit|noch|since) /, ''), any = false;
        for (;;) {
            const m = new RegExp(`^(${Num})\\s*(\\p{L}+)\\.?[\\s,]*(?:und |and )?`, 'u').exec(rest);
            if (!m || !(m[2] in Span)) break;
            sum += toNumber(m[1]) * Span[m[2]]; rest = rest.slice(m[0].length); any = true;
        }
        return any && !rest.trim() ? sum : null;
    }
    /** Art und Wert eines Textes. rest = was hinter einer Zahl steht, damit „3 Geräte“ nur zusammen mit anderen Geräten eine Zahl ist. */
    function read(s) {
        const ip = Ip.exec(s);
        if (ip && ip.slice(1).every(x => +x < 256)) return { t: 'ip', v: ip.slice(1).reduce((n, x) => n * 256 + +x, 0) };
        const d = dateOf(s);
        if (d != null) return { t: 'date', v: d };
        const span = spanOf(s);
        if (span != null) return { t: 'dur', v: span };
        const m = Number1.exec(s);
        if (!m) return { t: 'text' };
        const unit = (m[3] ?? '').toLowerCase(), v = (m[1] ? -1 : 1) * toNumber(m[2]);
        if (unit in Scale) return { t: 'num', v: v * Scale[unit] };
        const rest = ((m[3] ?? '') + m[4]).trim();
        if (!rest || /^(von|of|\/)\s*\d/.test(rest)) return { t: 'num', v };
        return /^[\d.,]+\s+[\p{L}(]/u.test(s) ? { t: 'some', v, rest: rest.replace(/\d+/g, '#') } : { t: 'text' };
    }
    const none = v => v == null || v === '' || typeof v === 'number' && Number.isNaN(v);
    const blank = s => /^[–—-]?$/.test(s);

    /**
     * Macht aus den Werten einer Spalte Schlüssel zum Vergleichen. Entscheidend ist, was die meisten sind: Steht zwischen Datumsangaben ein „nie“,
     * kommt es hinter den Daten, Leeres immer ganz ans Ende.
     * @returns { kind, keys } keys = je Wert [Rang, Zahl oder Text]
     */
    function keys(values, label = '', kind = null) {
        const texts = values.map(v => typeof v === 'string' ? v.replace(/\s+/g, ' ').trim() : v instanceof Date ? v.getTime() : typeof v === 'boolean' ? (v ? 0 : 1) : v);
        const empty = texts.map(v => none(v) || typeof v === 'string' && blank(v));
        const raw = texts.filter((v, i) => !empty[i]);
        if (raw.length && raw.every(v => typeof v === 'number')) return { kind: kind ?? 'num', keys: texts.map((v, i) => empty[i] ? [2, 0] : [0, v]) };
        if (kind === 'text' || kind === 'ver' || !kind && /\b(version|versionen|build|release)\b/i.test(bastionGerman(label))) return { kind: kind ?? 'ver', keys: texts.map((v, i) => empty[i] ? [2, ''] : [0, String(v)]) };
        const seen = new Map(), parsed = texts.map((v, i) => {
            if (empty[i]) return null;
            if (typeof v === 'number') return { t: 'num', v };
            let p = seen.get(v); if (!p) seen.set(v, p = read(v)); return p;
        });
        const some = new Set(parsed.filter(p => p?.t === 'some').map(p => p.rest));
        for (const p of parsed) if (p?.t === 'some') p.t = some.size <= 4 ? 'num' : 'text';
        const count = new Map();
        for (const p of parsed) if (p) count.set(p.t, (count.get(p.t) || 0) + 1);
        const [top, n] = [...count].sort((a, b) => b[1] - a[1])[0] ?? ['text', 0];
        // Lauter Punkte und Zahlen („1.2.3“) vergleicht der Textvergleich schon richtig.
        if (top === 'text' || n < raw.length * .6) return { kind: kind ?? 'text', keys: texts.map((v, i) => empty[i] ? [2, ''] : [0, String(v)]) };
        return { kind: kind ?? (top === 'ip' ? 'num' : top), keys: parsed.map((p, i) => !p ? [2, 0] : p.t === top ? [0, p.v] : [1, String(texts[i])]) };
    }
    const compare = (a, b, dir) => a[0] !== b[0] ? a[0] - b[0] : a[0] === 2 ? 0 : (typeof a[1] === 'number' && typeof b[1] === 'number' ? a[1] - b[1] : collator.compare(a[1], b[1])) * dir;
    /** Sortiert, ohne die Liste zu ändern. of(eintrag) = Wert, before(a, b) = Vorrang wie „Ordner zuerst“, der in beide Richtungen gilt. */
    function order(list, of, dir, { label, kind, before } = {}) {
        const k = keys(list.map(of), label, kind).keys;
        return list.map((x, i) => [x, k[i], i]).sort((a, b) => before?.(a[0], b[0]) || compare(a[1], b[1], dir) || a[2] - b[2]).map(x => x[0]);
    }

    /** Klick: aufsteigend, absteigend, normal. stand = { key, dir } oder null. */
    const next = (now, key) => now?.key !== key ? { key, dir: 1 } : now.dir > 0 ? { key, dir: -1 } : null;
    const own = new WeakMap();

    /** Zeigt am Kopf, wonach sortiert ist. */
    function mark(th, dir) {
        const say = dir > 0 ? 'ascending' : dir < 0 ? 'descending' : 'none';
        if (th.getAttribute('aria-sort') !== say) th.setAttribute('aria-sort', say);
        th.classList.toggle('sorted', !!dir);
        const name = dir > 0 ? 'asc' : dir < 0 ? 'desc' : '';
        if ((th.dataset.dir ?? '') !== name) if (name) th.dataset.dir = name; else delete th.dataset.dir;
    }
    /** Die drei Möglichkeiten für das Filtermenü. o = { kind() → Art oder eigene Worte, get() → 1, -1, 0 (normal) oder null (nach einer anderen Spalte), set(dir) } */
    function menu(o) {
        const box = document.createElement('div'), kind = o.kind?.() ?? 'text', words = Array.isArray(kind) ? kind : Words[kind] ?? Words.text;
        const Icon = { 1: 'M7 4v15M3.500 15.500L7 19l3.500-3.500M13 6h8M13 12h6M13 18h4', '-1': 'M7 20V5M3.500 8.500L7 5l3.500 3.500M13 6h4M13 12h6M13 18h8', 0: 'M5 6h14M5 12h14M5 18h14' };
        box.className = 'pk-sort'; box.setAttribute('role', 'group'); box.setAttribute('aria-label', bastionSay('Sortieren'));
        const paint = () => { for (const b of box.children) b.setAttribute('aria-pressed', String(+b.value === o.get())); };
        for (const [dir, text] of [[1, words[0]], [-1, words[1]], [0, 'Normale Reihenfolge']]) {
            const b = document.createElement('button');
            b.type = 'button'; b.value = dir; b.className = 'pk-sort-item';
            b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${Icon[dir]}"/></svg>`;
            b.append(Object.assign(document.createElement('span'), { textContent: text }));
            b.addEventListener('click', () => { o.set(dir); paint(); });
            box.append(b);
        }
        paint();
        return box;
    }
    /**
     * Für Listen, die ihren Stand selbst halten. get() = { key, dir }, ohne key gilt die normale Reihenfolge. set(key, dir) zeichnet neu,
     * kind(key) = Art der Spalte oder ihre zwei Worte im Menü, etwa ['Online zuerst', 'Offline zuerst'].
     */
    function list({ get, set, kind }) {
        const now = () => { const s = get(); return s?.key ? s : null; };
        return {
            /** Name der Spalte als Knopf. */
            button(key, label) {
                const b = document.createElement('button');
                b.type = 'button'; b.className = 'th-sort';
                b.append(Object.assign(document.createElement('span'), { textContent: label }));
                b.insertAdjacentHTML('beforeend', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 10l4-4 4 4M8 14l4 4 4-4" /></svg>');
                b.addEventListener('click', () => { const n = next(now(), key); set(n?.key ?? '', n?.dir ?? 1); });
                return b;
            },
            menu: key => ({ kind: () => kind?.(key), get: () => { const s = now(); return !s ? 0 : s.key === key ? s.dir : null; }, set: dir => set(dir ? key : '', dir || 1) }),
            /** Nach jedem Zeichnen, name(th) = Schlüssel der Spalte. */
            mark(row, name = th => th.dataset.col) { const s = now(); for (const th of row.cells) if (name(th)) mark(th, s?.key === name(th) ? s.dir : 0); },
        };
    }
    window.bastionSort = { keys, order, next, mark, menu, list, Words, values(table, of, kinds = {}) { own.set(table, { of, kinds }); }, of: table => own.get(table) };
})();
