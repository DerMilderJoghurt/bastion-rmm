// Kundenseite: Dialoge, Tags, einfache Gerätetabellen (Suche + Sortierung).
(() => {
    document.querySelectorAll('[data-open-dialog]').forEach(b => b.addEventListener('click', () => {
        const d = document.getElementById(b.dataset.openDialog);
        if (d) { d.showModal(); d.querySelector('input:not([type=hidden]),textarea')?.focus(); }
    }));
    document.querySelectorAll('dialog [data-close-dialog]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));

    // Tags
    const box = document.querySelector('[data-cust-tags]');
    if (box) {
        const chips = box.querySelector('[data-chips-box]');
        const input = box.querySelector('[data-tag-input]');
        const token = box.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
        const current = () => [...chips.querySelectorAll('[data-tag]')].map(c => c.dataset.tag);
        const render = tags => {
            chips.querySelectorAll('[data-tag]').forEach(c => c.remove());
            for (const t of tags) {
                const s = document.createElement('span');
                s.className = 'cust-chip'; s.dataset.tag = t; s.textContent = t + ' ';
                if (input) {
                    const x = document.createElement('button');
                    x.type = 'button'; x.textContent = '×'; x.setAttribute('aria-label', t + ' entfernen');
                    s.append(x);
                }
                chips.insertBefore(s, input ?? null);
            }
        };
        const save = async tags => {
            try {
                const r = await fetch(box.dataset.url, {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'RequestVerificationToken': token },
                    body: new URLSearchParams({ tags: tags.join(','), __RequestVerificationToken: token })
                });
                if (!r.ok) throw new Error(String(r.status));
                const j = await r.json();
                render(j.tags);
                window.bastionToast?.('Tags gespeichert.', 'ok');
            } catch {
                window.bastionToast?.('Tags konnten nicht gespeichert werden.', 'error');
            }
        };
        chips.addEventListener('click', e => {
            const x = e.target.closest('.cust-chip button');
            if (x) save(current().filter(t => t !== x.parentElement.dataset.tag));
            else input?.focus();
        });
        input?.addEventListener('keydown', e => {
            if (e.key === 'Enter' || e.key === ',') {
                e.preventDefault();
                const v = input.value.trim();
                if (!v) return;
                input.value = '';
                if (!current().some(t => t.toLowerCase() === v.toLowerCase())) save([...current(), v]);
            } else if (e.key === 'Backspace' && !input.value) {
                const tags = current();
                if (tags.length) save(tags.slice(0, -1));
            }
        });
    }

    // Gerätetabellen
    document.querySelectorAll('[data-simple-table]').forEach(wrap => {
        const body = wrap.querySelector('[data-st-rows]');
        if (!body) return;
        const rows = [...body.querySelectorAll('tr[data-href]')];
        const search = wrap.querySelector('[data-st-search]');
        let key = 'name', dir = 1;
        const apply = () => {
            const q = (search?.value ?? '').trim().toLowerCase();
            const sorted = [...rows].sort((a, b) => {
                const x = a.dataset[key] ?? '', y = b.dataset[key] ?? '';
                if (!x !== !y) return x ? -1 : 1;
                return x.localeCompare(y, 'de', { numeric: true, sensitivity: 'base' }) * dir;
            });
            for (const r of sorted) {
                r.hidden = q.length > 0 && !r.textContent.toLowerCase().includes(q);
                body.append(r);
            }
            wrap.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === key ? (dir > 0 ? 'asc' : 'desc') : '');
        };
        wrap.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
            if (key === th.dataset.sort) dir = -dir; else { key = th.dataset.sort; dir = 1; }
            apply();
        }));
        search?.addEventListener('input', apply);
        if (rows.length) apply();
    });
})();
