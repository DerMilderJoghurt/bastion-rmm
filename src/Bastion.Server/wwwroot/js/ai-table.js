// Tabellen aus dem KI-Chat (ab 0.113.0): sortieren und filtern wie überall (sort.js, filter.js), dazu „Als CSV speichern“ und ein Balkendiagramm, wenn eine Spalte Zahlen hat.
// bastionAiTable(tabelle, speichern) rüstet eine fertige Tabelle auf, bastionAiTable.csv und .number sind dieselben Bausteine ohne Seite.
(() => {
    'use strict';
    const { el, button, select } = window.bastionDom;
    const Scale = { b: 1, kb: 1e3, mb: 1e6, gb: 1e9, tb: 1e12, kib: 1024, mib: 1024 ** 2, gib: 1024 ** 3, tib: 1024 ** 4 };
    const german = () => !/^en/i.test(document.documentElement.lang || 'de');
    /** Der Wert einer Zelle, auch mit Einheit und deutsch oder englisch geschrieben. Datum, Version und IP-Adresse sind keine Zahl: null. */
    function number(words) {
        const m = /^[^\d\-+]{0,3}([-+]?\d[\d.,\u00a0' ]*)\s*([a-zµ%€$°]{0,6}(?:\/[a-z]{1,3})?)$/i.exec(words.trim());
        if (!m) return null;
        let n = m[1].replace(/[\u00a0' ]/g, '');
        const [comma, dot] = [n.lastIndexOf(','), n.lastIndexOf('.')];
        if (comma >= 0 && dot >= 0) n = comma > dot ? n.replace(/\./g, '').replace(',', '.') : n.replace(/,/g, '');
        else if (comma >= 0) n = /^[-+]?\d{1,3}(,\d{3})+$/.test(n) && !german() ? n.replace(/,/g, '') : n.replace(',', '.');
        else if (/^[-+]?\d{1,3}(\.\d{3})+$/.test(n) && (german() || n.split('.').length > 2)) n = n.replace(/\./g, '');
        const value = Number(n);
        return n === '' || !Number.isFinite(value) ? null : value * (Scale[m[2].toLowerCase()] || 1);
    }
    /** Excel führt Zellen aus, die mit = + - @ beginnen. Ein Hochkomma davor macht sie zu Text, echte Zahlen bleiben. */
    const safe = words => /^[=+\-@\t\r]/.test(words) && number(words) === null ? "'" + words : words;
    const csv = rows => { const by = german() ? ';' : ','; return rows.map(r => r.map(c => { const w = safe(c); return new RegExp(`["\\n\\r${by}]`).test(w) || w !== w.trim() ? '"' + w.replace(/"/g, '""') + '"' : w; }).join(by)).join('\n'); };

    function upgrade(table, save) {
        const wrap = table.closest('.ai-table');
        if (!wrap || wrap.dataset.tools !== undefined) return;
        const heads = [...table.tHead.rows[0].cells].map(c => c.textContent.trim()), read = () => [...table.tBodies[0].rows].map(r => heads.map((_, i) => r.cells[i]?.textContent.trim() || ''));
        const rows = read();
        if (rows.length < 2) return;
        wrap.dataset.tools = '';
        table.classList.add('devices');
        // Eine Spalte zählt als Zahl, wenn höchstens leere Zellen und Striche dazwischen sind. Die erste ist die Beschriftung.
        const blank = w => /^[–—-]?$/.test(w), numeric = heads.map((_, i) => i).filter(i => i > 0 && rows.some(r => !blank(r[i])) && rows.every(r => blank(r[i]) || number(r[i]) !== null));
        const bar = el('div', 'ai-table-do', button('Als CSV speichern', 'link-button', () => save(csv([heads, ...read()]))));
        if (numeric.length && rows.length <= 60) {
            let chart = null;
            const show = button('Als Diagramm', 'link-button', () => {
                if (chart) { chart.remove(); chart = null; show.textContent = 'Als Diagramm'; show.translate = true; return; }
                const bars = el('div', 'ai-bars');
                const draw = i => {
                    // Nur, was der Filter der Tabelle übrig lässt, in ihrer Reihenfolge.
                    const shown = [...table.tBodies[0].rows].filter(r => !r.hidden && r.style.display !== 'none').map(r => [r.cells[0]?.textContent.trim() || '–', r.cells[i]?.textContent.trim() || '–']);
                    const most = Math.max(...shown.map(r => Math.abs(number(r[1]) ?? 0)), 0) || 1;
                    bars.replaceChildren(...shown.map(([name, words]) => { const value = number(words) ?? 0, fill = el('i', value < 0 ? 'minus' : ''); fill.style.width = Math.abs(value) / most * 100 + '%'; return el('div', '', el('span', '', name), el('div', '', fill), el('b', '', words)); }));
                };
                chart = el('figure', 'ai-chart', numeric.length > 1 ? (() => { const s = select(numeric.map(i => [String(i), heads[i]]), String(numeric[0])); s.setAttribute('aria-label', 'Spalte'); s.addEventListener('change', () => draw(Number(s.value))); return s; })() : el('figcaption', '', heads[numeric[0]]), bars);
                draw(numeric[0]);
                wrap.after(chart); show.textContent = 'Diagramm ausblenden';
            });
            bar.append(show);
        }
        bar.translate = true;
        wrap.before(bar);
    }
    window.bastionAiTable = Object.assign(upgrade, { csv, number });
})();
