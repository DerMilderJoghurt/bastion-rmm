// Snapshots und Prüfpunkte als Baum, gemeinsam für Proxmox und Hyper-V. Der älteste steht oben, was darauf aufbaut, eingerückt darunter. Nach einem
// Zurücksetzen entsteht dadurch ein Zweig. „Jetzt“ steht unter dem Stand, auf dem die Maschine gerade weiterläuft.
//   rows(list, { id, parent, time })  Einträge in der Reihenfolge des Baums: { item, lines }. item ist null bei „Jetzt“.
//   cell(entry, text)                 erste Zelle der Zeile mit den Linien des Baums davor
//   count(value, open)                Zelle mit der Anzahl für die Liste, ein Klick öffnet die Snapshots
// Ist die Tabelle nach einer Spalte sortiert, blendet das CSS Linien und „Jetzt“ aus.
window.bastionSnaps = (() => {
    const MaxLines = 12;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    function rows(list, { id, parent, time }) {
        const known = new Map(list.map(s => [id(s), s])), below = new Map();
        const add = (key, entry) => below.set(key, [...(below.get(key) || []), entry]);
        [...list].sort((a, b) => (Date.parse(time(a)) || 0) - (Date.parse(time(b)) || 0)).forEach(s => add(known.has(parent(s)) && parent(s) !== id(s) ? parent(s) : null, s));
        // Ältere Agents sagen nicht, wo die Maschine gerade steht. Dann fehlt „Jetzt“, statt an der falschen Stelle zu stehen.
        if (list.some(s => s.current != null)) { const here = list.find(s => s.current); add(here ? id(here) : null, null); }
        const out = [], seen = new Set();
        const walk = (key, before) => (below.get(key) || []).forEach((s, i, all) => {
            if (s && seen.has(s)) return;
            seen.add(s);
            const last = i === all.length - 1;
            out.push({ item: s, lines: before === null ? [] : [...before, last ? 'end' : 'tee'] });
            if (s) walk(id(s), before === null ? [] : [...before, last ? 'gap' : 'line']);
        });
        walk(null, null);
        // Zeigen Einträge im Kreis aufeinander, hängen sie an keinem Anfang. Verschwinden dürfen sie trotzdem nicht.
        list.filter(s => !seen.has(s)).forEach(s => out.push({ item: s, lines: [] }));
        return out;
    }

    function cell(entry, text) {
        const td = el('td', 'snap-name'), box = el('span', 'snap-tree');
        const lines = entry.lines.slice(-MaxLines);
        lines.forEach(l => box.append(el('i', 'snap-line ' + l)));
        box.append(el('i', 'snap-dot' + (entry.item ? '' : ' now')), el('span', entry.item ? 'sw-name' : 'snap-now', text));
        if (!entry.item) box.append(el('span', 'badge brand', 'Sie sind hier'));
        td.append(box);
        return td;
    }

    /** Zeile für „Jetzt“ über die ganze Breite der Tabelle. */
    function now(entry, columns) {
        const tr = el('tr', 'snap-now-row'), first = cell(entry, 'Jetzt');
        tr.append(first);
        for (let i = 1; i < columns; i++) tr.append(el('td'));
        return tr;
    }

    function count(value, open, unknown) {
        const td = el('td', 'num');
        if (!value) { td.append(el('span', 'muted', '—')); if (value == null && unknown) td.dataset.tip = unknown; return td; }
        const b = el('button', 'snap-count', String(value));
        b.type = 'button';
        b.dataset.tip = 'Snapshots zeigen'; b.dataset.menu = 'Snapshots';
        b.addEventListener('click', e => { e.stopPropagation(); open(); });
        td.append(b);
        return td;
    }

    return { rows, cell, now, count };
})();
