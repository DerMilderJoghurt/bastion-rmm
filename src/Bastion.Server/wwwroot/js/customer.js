// Kundenseite: Dialoge, Tags, einfache Gerätetabellen (Suche + Sortierung).
(() => {
    document.querySelectorAll('[data-open-dialog]').forEach(b => b.addEventListener('click', () => {
        const d = document.getElementById(b.dataset.openDialog);
        if (d) { d.showModal(); d.querySelector('input:not([type=hidden]),textarea')?.focus(); }
    }));
    document.querySelectorAll('dialog [data-close-dialog]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));

    // Werte kopieren
    document.querySelectorAll('[data-copy]').forEach(b => b.addEventListener('click', async () => {
        try { await navigator.clipboard.writeText(b.dataset.copy); window.bastionToast?.('Kopiert.', 'ok'); }
        catch { window.bastionToast?.('Kopieren geht nur über HTTPS.', 'error'); }
    }));

    // Standort-Blöcke: anfangs zugeklappt (ab 0.74.0), aufgeklappte merken
    document.querySelectorAll('[data-site-block]').forEach(block => {
        const d = block.querySelector('[data-site-details]'), key = 'bastion.site.open.' + block.dataset.siteBlock;
        try { if (localStorage.getItem(key)) d.open = true; } catch { }
        d.addEventListener('toggle', () => { try { d.open ? localStorage.setItem(key, '1') : localStorage.removeItem(key); } catch { } });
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

    // Gerätetabellen
    document.querySelectorAll('[data-simple-table]').forEach(wrap => {
        const body = wrap.querySelector('[data-st-rows]');
        if (!body) return;
        const rows = [...body.querySelectorAll('tr[data-href]')];
        const search = wrap.querySelector('[data-st-search]');
        let key = 'name', dir = 1;
        const foot = window.bastionPaging.footerAfter(wrap.querySelector('.table-scroll'), 'customer-devices', () => apply());
        const matches = () => { const q = (search?.value ?? '').trim().toLowerCase(); return rows.filter(r => !q || (r.textContent + ' ' + (r.dataset.computer ?? '')).toLowerCase().includes(q)); };
        const cf = window.bastionFilter.attach(wrap.querySelector('table'), { items: matches, change: () => { foot.reset(); apply(); } });
        const apply = () => {
            const hits = new Set(cf.apply(matches()));
            const sorted = [...rows].sort((a, b) => {
                const x = a.dataset[key] ?? '', y = b.dataset[key] ?? '';
                if (!x !== !y) return x ? -1 : 1;
                return x.localeCompare(y, bastionLang.numbers, { numeric: true, sensitivity: 'base' }) * dir;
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

// Standort anlegen: beliebig viele Ansprechpartner gleich mit (ab 0.76.0).
(() => {
    const list = document.querySelector('[data-site-contacts]'), template = document.querySelector('template[data-site-contact]');
    if (!list || !template) return;
    document.querySelector('[data-add-contact]').addEventListener('click', () => {
        list.append(template.content.cloneNode(true));
        list.lastElementChild.querySelector('input').focus();
    });
    list.addEventListener('click', e => e.target.closest('[data-remove-contact]')?.closest('.site-contact').remove());
    list.closest('form').addEventListener('reset', () => list.replaceChildren());
})();
