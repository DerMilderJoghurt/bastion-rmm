// Kundenseite: Dialoge, Tags, einfache Gerätetabellen (Suche + Sortierung).
(() => {
    document.querySelectorAll('[data-open-dialog]').forEach(b => b.addEventListener('click', () => {
        const d = document.getElementById(b.dataset.openDialog);
        if (d) { d.showModal(); d.querySelector('input:not([type=hidden]),textarea')?.focus(); }
    }));
    document.querySelectorAll('dialog [data-close-dialog]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));

    // Dialoge für Anlegen und Bearbeiten: data-values (JSON, Feldname → Wert) füllt das Formular, ohne Werte ist es leer.
    document.querySelectorAll('[data-edit-dialog]').forEach(b => b.addEventListener('click', () => {
        const d = document.getElementById(b.dataset.editDialog), form = d?.querySelector('form');
        if (!form) return;
        form.reset();
        form.querySelectorAll('input[type=hidden]:not([name="__RequestVerificationToken"])').forEach(i => i.value = '');
        for (const [name, value] of Object.entries(JSON.parse(b.dataset.values || '{}'))) {
            const field = form.elements[name];
            if (!field) continue;
            if (field.type === 'checkbox') field.checked = value === true; else field.value = value ?? '';
        }
        d.querySelector('[data-dialog-title]').textContent = b.dataset.title;
        d.showModal();
        form.querySelector('input:not([type=hidden])')?.focus();
    }));

    // Werte kopieren
    document.querySelectorAll('[data-copy]').forEach(b => b.addEventListener('click', async () => {
        try { await navigator.clipboard.writeText(b.dataset.copy); window.bastionToast?.('Kopiert.', 'ok'); }
        catch { window.bastionToast?.('Kopieren geht nur über HTTPS.', 'error'); }
    }));

    // Standort-Blöcke: zugeklappte merken
    document.querySelectorAll('[data-site-block]').forEach(block => {
        const d = block.querySelector('[data-site-details]'), key = 'bastion.site.closed.' + block.dataset.siteBlock;
        try { if (localStorage.getItem(key)) d.open = false; } catch { }
        d.addEventListener('toggle', () => { try { d.open ? localStorage.removeItem(key) : localStorage.setItem(key, '1'); } catch { } });
    });

    // Logo: wird sofort gespeichert, unabhängig vom restlichen Formular.
    const logo = document.querySelector('[data-logo]');
    const pick = logo?.querySelector('[data-logo-pick]');
    if (pick) {
        const file = logo.querySelector('[data-logo-file]'), img = logo.querySelector('[data-logo-img]'), remove = logo.querySelector('[data-logo-remove]');
        const csrf = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
        const send = async (handler, body) => {
            try {
                const r = await fetch(`${logo.dataset.url}?handler=${handler}`, { method: 'POST', headers: { RequestVerificationToken: csrf }, body });
                if (!r.ok) throw new Error(String(r.status));
                const j = await r.json();
                window.bastionToast?.(j.message, j.ok ? 'ok' : 'error');
                return j.ok;
            } catch {
                window.bastionToast?.('Das Logo konnte nicht gespeichert werden.', 'error');
                return false;
            }
        };
        const show = has => {
            if (has) img.src = `${logo.dataset.url}?handler=Logo&v=${Date.now()}`; else img.removeAttribute('src');
            img.hidden = remove.hidden = !has;
            logo.querySelector('[data-logo-none]').hidden = has;
        };
        pick.addEventListener('click', () => file.click());
        file.addEventListener('change', async () => {
            const f = file.files[0];
            file.value = '';
            if (!f) return;
            if (f.size > 2 * 1024 * 1024) { window.bastionToast?.('Das Logo ist zu groß (höchstens 2 MB).', 'error'); return; }
            const body = new FormData();
            body.append('logo', f);
            if (await send('Logo', body)) show(true);
        });
        remove.addEventListener('click', async () => {
            if (await window.bastionConfirm('Logo entfernen?') && await send('DeleteLogo', new URLSearchParams())) show(false);
        });
    }

    // Grundfarbe: Farbwähler und Textfeld gleich halten
    const color = document.querySelector('[data-color]');
    if (color) {
        const p = color.querySelector('[data-color-pick]'), t = color.querySelector('[data-color-text]');
        p.addEventListener('input', () => t.value = p.value);
        t.addEventListener('input', () => { if (/^#[0-9a-f]{6}$/i.test(t.value)) p.value = t.value; });
    }

    // Freitexte: Knöpfe fügen Markdown an der Schreibmarke ein
    document.querySelectorAll('[data-md]').forEach(box => {
        const area = box.querySelector('textarea');
        const Wrap = { bold: '**', italic: '*', strike: '~~' }, Prefix = { h1: '# ', h2: '## ', h3: '### ', ul: '- ', ol: '1. ', quote: '> ' };
        // execCommand statt value: so bleibt Rückgängig (Strg+Z) erhalten.
        const insert = (start, end, text, selStart, selEnd) => {
            area.focus();
            area.setSelectionRange(start, end);
            if (!document.execCommand('insertText', false, text)) area.setRangeText(text, start, end, 'end');
            area.setSelectionRange(selStart, selEnd);
        };
        box.querySelectorAll('[data-md-cmd]').forEach(b => b.addEventListener('click', () => {
            const cmd = b.dataset.mdCmd, v = area.value, s = area.selectionStart, e = area.selectionEnd;
            if (Wrap[cmd]) {
                const w = Wrap[cmd], text = v.slice(s, e) || 'Text';
                insert(s, e, w + text + w, s + w.length, s + w.length + text.length);
            } else if (cmd === 'link') {
                const text = v.slice(s, e) || 'Text';
                insert(s, e, `[${text}](https://)`, s + text.length + 11, s + text.length + 11);
            } else {
                const from = v.lastIndexOf('\n', s - 1) + 1, next = v.indexOf('\n', e), to = next < 0 ? v.length : next;
                const text = v.slice(from, to).split('\n').map((l, i) => (cmd === 'ol' ? `${i + 1}. ` : Prefix[cmd]) + l.replace(/^(#{1,3} |- |\d+\. |> )/, '')).join('\n');
                insert(from, to, text, from + text.length, from + text.length);
            }
        }));
    });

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
        const foot = window.bastionPaging.footerAfter(wrap.querySelector('.table-scroll'), 'customer-devices', () => apply());
        const matches = () => { const q = (search?.value ?? '').trim().toLowerCase(); return rows.filter(r => !q || r.textContent.toLowerCase().includes(q)); };
        const cf = window.bastionFilter.attach(wrap.querySelector('table'), { items: matches, change: () => { foot.reset(); apply(); } });
        const apply = () => {
            const hits = new Set(cf.apply(matches()));
            const sorted = [...rows].sort((a, b) => {
                const x = a.dataset[key] ?? '', y = b.dataset[key] ?? '';
                if (!x !== !y) return x ? -1 : 1;
                return x.localeCompare(y, 'de', { numeric: true, sensitivity: 'base' }) * dir;
            });
            const page = new Set(foot.slice(sorted.filter(r => hits.has(r))));
            for (const r of sorted) {
                r.hidden = !page.has(r);
                body.append(r);
            }
            wrap.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === key ? (dir > 0 ? 'asc' : 'desc') : '');
        };
        wrap.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
            if (key === th.dataset.sort) dir = -dir; else { key = th.dataset.sort; dir = 1; }
            foot.reset(); apply();
        }));
        search?.addEventListener('input', () => { foot.reset(); apply(); });
        apply();
    });
})();
