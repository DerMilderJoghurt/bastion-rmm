// Hardware-Reiter: Tabellen per Klick auf die Spaltenüberschrift sortieren (ab 0.21.0).
(() => {
    document.querySelectorAll('table[data-sortable]').forEach(table => {
        const body = table.tBodies[0];
        const heads = [...table.tHead.rows[0].cells];
        heads.forEach(th => {
            if (!th.hasAttribute('data-sort')) return;
            th.addEventListener('click', () => {
                const dir = th.dataset.dir === 'asc' ? -1 : 1;
                heads.forEach(h => h.dataset.dir = '');
                th.dataset.dir = dir > 0 ? 'asc' : 'desc';
                const num = th.hasAttribute('data-num');
                const at = th.cellIndex, val = r => { const c = r.cells[at]; return num ? Number(c.dataset.value ?? 0) : c.textContent.trim(); };
                [...body.rows].sort((a, b) => (num ? val(a) - val(b) : val(a).localeCompare(val(b), 'de', { numeric: true, sensitivity: 'base' })) * dir)
                    .forEach(r => body.append(r));
                table.dispatchEvent(new CustomEvent('bastion:sort'));
            });
        });
    });
})();
