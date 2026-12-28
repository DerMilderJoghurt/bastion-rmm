// Einträge pro Seite (ab 0.45.0): Der Standard kommt aus dem Profil (body[data-page-size]) und gilt für alle Listen.
// Wer in einer Liste etwas anderes wählt, behält das in diesem Browser, bis sich der Standard im Profil ändert.
(() => {
    'use strict';
    const Sizes = [25, 50, 100, 250];
    const standard = () => Number(document.body.dataset.pageSize) || Sizes[0];
    const storeKey = list => 'bastion.per.' + list;
    function size(list) {
        try {
            const own = JSON.parse(localStorage.getItem(storeKey(list)) || 'null');
            if (own && own.standard === standard() && Sizes.includes(own.size)) return own.size;
        } catch { }
        return standard();
    }
    function setSize(list, n) {
        try {
            if (n === standard()) localStorage.removeItem(storeKey(list));
            else localStorage.setItem(storeKey(list), JSON.stringify({ size: n, standard: standard() }));
        } catch { }
    }
    // Vorhandenes Auswahlfeld „pro Seite“ füllen und mit der Einstellung verbinden.
    function bindSelect(select, list, onChange) {
        select.replaceChildren(...Sizes.map(n => new Option(String(n), String(n))));
        select.value = String(size(list));
        select.addEventListener('change', () => { setSize(list, Number(select.value)); onChange(); });
    }
    // Fußzeile mit „pro Seite“, Bereich und Blättern. Liefert slice(liste) = Einträge der aktuellen Seite.
    // Bei wenigen Einträgen (höchstens die kleinste Seitengröße) bleibt die Fußzeile ausgeblendet.
    function footer(host, list, onChange) {
        host.classList.add('dev-foot');
        host.innerHTML = `<label class="dev-per">pro Seite <select class="select"></select></label><span class="muted" data-range></span>
            <div class="pager"><button type="button" class="icon-button" data-go="first" aria-label="Erste Seite">«</button><button type="button" class="icon-button" data-go="prev" aria-label="Vorherige Seite">‹</button>
            <span class="pager-num"></span><button type="button" class="icon-button" data-go="next" aria-label="Nächste Seite">›</button><button type="button" class="icon-button" data-go="last" aria-label="Letzte Seite">»</button></div>`;
        let page = 1, pages = 1;
        const select = host.querySelector('select');
        bindSelect(select, list, () => { page = 1; onChange(); });
        host.querySelectorAll('[data-go]').forEach(b => b.addEventListener('click', () => {
            page = { first: 1, prev: page - 1, next: page + 1, last: pages }[b.dataset.go];
            onChange();
        }));
        return {
            reset() { page = 1; },
            slice(items) {
                const per = Number(select.value);
                pages = Math.max(1, Math.ceil(items.length / per));
                page = Math.min(Math.max(1, page), pages);
                const from = (page - 1) * per, part = items.slice(from, from + per);
                host.hidden = items.length <= Sizes[0];
                host.querySelector('[data-range]').textContent = items.length ? `${from + 1}–${from + part.length} von ${items.length}` : '0 von 0';
                host.querySelector('.pager-num').textContent = `${page} / ${pages}`;
                host.querySelector('[data-go="first"]').disabled = host.querySelector('[data-go="prev"]').disabled = page <= 1;
                host.querySelector('[data-go="last"]').disabled = host.querySelector('[data-go="next"]').disabled = page >= pages;
                return part;
            },
        };
    }
    // Fußzeile hinter ein Element setzen.
    function footerAfter(el, list, onChange) {
        const host = document.createElement('div');
        el.after(host);
        return footer(host, list, onChange);
    }
    window.bastionPaging = { size, bindSelect, footerAfter };

    // Einfache Tabellen ohne eigenes Skript: <table data-paged="name">.
    document.addEventListener('DOMContentLoaded', () => document.querySelectorAll('table[data-paged]').forEach(table => {
        // Bei jedem Zeichnen neu gelesen, die Reihenfolge merkt sich der Filter. Ein Hinweis über die ganze Breite ist kein Eintrag.
        const rows = () => [...table.tBodies[0].rows].filter(r => r.cells.length > 1);
        const filter = window.bastionFilter.attach(table, { items: rows, change: () => { foot.reset(); render(); } });
        const render = () => { const part = new Set(foot.slice(filter.apply(rows()))); rows().forEach(r => r.hidden = !part.has(r)); };
        const foot = footerAfter(table.closest('.table-scroll') || table, table.dataset.paged, render);
        render();
        window.bastionFresh?.on('table[data-paged]', t => { if (t === table) { filter.refresh(); render(); } });
    }));
})();
