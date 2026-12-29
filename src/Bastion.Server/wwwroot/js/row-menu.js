// Rechtsklickmenü für jede Tabellenzeile und jede Karte mit Knöpfen, die kein eigenes hat (ab 0.106.0). Damit haben auch künftige Listen von selbst eins.
// Hinein kommt, was die Zeile schon kann, mit denselben Rechten: ihr Eintrag, ihre Knöpfe, ihr Schalter und ihr Menü „…“. Dazu „Auswählen“ und Kopieren.
// Ein eigenes Menü geht vor: Wer contextmenu selbst behandelt und preventDefault() ruft, den lässt dieses hier in Ruhe.
//   bastionRowMenu(element, () => [{ label, icon, run, danger, off }], titel)   zusätzliche Einträge oder ein Menü für etwas, das keine Zeile ist. off = Grund, warum es gerade nicht geht
//   data-menu="off"       an Tabelle, Karte, Knopf oder Link: kein Menü bzw. kein Eintrag dafür
//   data-menu="Text"      am Knopf oder Link: so heißt er im Menü
(() => {
    'use strict';
    const Entries = 'table.devices > tbody > tr, [data-bulk-item], [data-bulk] > li, .pm-item, .vuln-card, .asg-rule-head, .asg-action, .map-missing-row, .map-pop-list > li, .cnk';
    /** Was man nicht kopiert: Kennwörter und Schlüssel haben dafür eigene Knöpfe, die es ins Protokoll schreiben. */
    const Secret = '.bl-secret, .cf-secret, .inf-secret, .rd-secret, .ck-secret, .api-key-secret, .kwp, [data-secret]';
    const Path = {
        open: 'M5 12h14M13 6l6 6-6 6', device: 'M3 4h18v12H3zM8 20h8M12 16v4', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
        details: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 11v5M12 8h.01', down: 'M6 9l6 6 6-6', up: 'M6 15l6-6 6 6', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', mark: 'M4 4h16v16H4zM8 12l3 3 5-6', power: 'M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0',
        mail: 'M4 6h16v12H4zM4 7l8 6 8-6', call: 'M5 4h4l2 5-2.500 1.500a11 11 0 0 0 5 5L15 13l5 2v4a1 1 0 0 1-1 1A15 15 0 0 1 4 5a1 1 0 0 1 1-1z',
    };
    const own = new WeakMap();
    window.bastionRowMenu = (element, items, title) => { own.set(element, { items, title }); return element; };

    const line = s => String(s ?? '').replace(/\s+/g, ' ').trim();
    const cut = s => s.length > 32 ? s.slice(0, 31) + '…' : s;
    const entryOf = e => { for (; e?.closest; e = e.parentElement) if (own.has(e) || e.matches(Entries)) return e; return null; };
    const shown = (e, entry) => { if (window.bastionGone(e)) return false; const h = e.closest('[hidden]'); return !h || !entry.contains(h); };

    function titleOf(entry) {
        const given = own.get(entry)?.title || entry.dataset.name;
        if (given) return given;
        const first = [...entry.cells ?? []].find(c => !c.matches('.sel, .live-actions, .inf-caret, .dc-grip-cell') && line(c.innerText));
        const at = entry.querySelector(':scope > td .sw-name, :scope > td .user-name') ?? (first ?? entry).querySelector('a[data-row-link], strong, .svc-name, .site-name, b, a') ?? first ?? entry;
        return cut(line((at.innerText || at.textContent).trim().split('\n')[0]));
    }
    /** Name eines Knopfs und, wenn er gerade nicht geht, der Grund. */
    function labelOf(b) {
        const tip = line(b.dataset.tip || b.title), aria = line(b.getAttribute('aria-label')), text = line(b.textContent), off = b.disabled || b.classList.contains('off') || b.classList.contains('disabled');
        const label = line(b.dataset.menu) || (/\p{L}/u.test(text) ? text : '') || (!off && tip && tip.length <= 40 ? tip : '') || aria || (tip.length <= 40 ? tip : '');
        return { label, off: off ? tip && tip !== label ? tip : ' ' : '' };
    }
    const kindOf = href => /^\/(network-)?devices\/[0-9a-f-]{36}/i.test(href) ? ['Gerät öffnen', Path.device] : /^\/customers\/[0-9a-f-]{36}/i.test(href) ? ['Kunde öffnen', Path.open] : /^\/sites\/[0-9a-f-]{36}/i.test(href) ? ['Standort öffnen', Path.open] : ['Öffnen', Path.open];

    /** Der Text unter dem Zeiger, ohne Schildchen und Unterzeilen daneben: „B-MAC-01“ statt „B-MAC-01 Notebook“. */
    function valueAt(cell, target) {
        const name = cell.querySelector('.user-name, .sw-name') ?? cell.querySelector('a, strong, b');
        const at = target !== cell && target.innerText?.trim() && !(name && target.matches('[class*="badge"], .avatar')) ? target : name ?? cell;
        return line((line(at.innerText) ? at : cell).innerText.trim().split('\n')[0]);
    }

    /** Alle Einträge für eine Zeile in Blöcken. target = das Element unter dem Zeiger. */
    function build(entry, target) {
        const cell = target.closest('td');
        const mine = e => entryOf(e) === entry && shown(e, entry), title = titleOf(entry), all = sel => [...entry.querySelectorAll(sel)].filter(mine);
        const go = [], acts = [], harm = [], rest = [];
        const row = entry.matches('tr'), extra = own.get(entry)?.items?.().filter(Boolean) ?? [], shared = entry.dataset.share?.match(/^(\w+):(.+)$/);
        if (shared && window.bastionMay('community.share')) extra.push({ label: 'Mit der Community teilen', icon: window.bastionShare.icon, run: () => window.bastionShare(shared[1], shared[2], title) });

        // ---- Wohin die Zeile führt ----
        const main = row ? entry.dataset.href ? null : entry.querySelector('a[data-row-link], td.host a[href]') : null, href = entry.dataset.href || main?.getAttribute('href');
        const fold = all('button[data-row-toggle], .inf-caret button, header[aria-expanded]')[0], known = new Set();
        if ('rowDetails' in entry.dataset) go.push({ label: 'Einzelheiten', icon: Path.details, run: () => entry.click() });
        if (fold) { const open = fold.getAttribute('aria-expanded') === 'true' || entry.classList.contains('open'); go.push({ label: open ? 'Zuklappen' : 'Aufklappen', icon: open ? Path.up : Path.down, run: () => fold.click() }); }
        const away = entry.dataset.newTab ?? href;
        if (href?.startsWith('/')) { const [label, icon] = kindOf(href); known.add(href); go.push({ label, icon, run: () => { if (main?.isConnected) main.click(); else location.href = href; } }); }
        if (away?.startsWith('/')) go.push({ label: 'In neuem Tab öffnen', icon: Path.tab, run: () => window.open(away, '_blank', 'noopener') });
        for (const a of all('a[href]')) {
            const to = a.getAttribute('href');
            if (known.has(to) || a === main || a.matches('.button, .icon-button, .menu-item') || known.size > 5) continue;
            const text = cut(line(a.querySelector('strong')?.textContent || a.textContent)), named = a.dataset.menu;
            if (href && text === title && !named) continue;
            if (to.startsWith('mailto:')) go.push({ label: 'E-Mail schreiben', icon: Path.mail, run: () => a.click() });
            else if (to.startsWith('tel:')) go.push({ label: `„${text}“ anrufen`, icon: Path.call, run: () => a.click() });
            else if (/^(\/|\?|https?:)/.test(to) && named !== 'off' && (named || /\p{L}/u.test(text))) go.push({ label: named || `„${text}“ öffnen`, icon: Path.open, run: () => a.click() });
            else continue;
            known.add(to);
        }

        // ---- Was die Zeile kann ----
        const star = all('[data-fav]')[0], names = new Set([...go, ...extra].map(x => x.label));
        if (star) { const [kind, id] = star.dataset.fav.split(':'); go.push({ html: window.bastionFavorite.item(kind, id), act: 'favorite', run: () => window.bastionFavorite.toggle(kind, id) }); }
        let named = null;
        for (const b of all('button, a.button, a.icon-button, a.menu-item')) {
            if (b === fold || b === star || b.dataset.menu === 'off' || b.matches('[data-menu-sub], .asg-grip, .cw-grip, .info-dot, .asg-fold')) continue;
            const { label, off } = labelOf(b);
            // Ein ganzer Satz ist ein Hinweis zum Aufklappen und keine Aktion.
            if (!/\p{L}/u.test(label) || label.length > 48 && !b.dataset.menu) continue;
            if (cut(label) === title && !b.dataset.menu) { named ??= b; continue; }
            // Der Knopf öffnet dasselbe wie die Zeile, oder dasselbe steht zweimal da (Knopf und Menü „…“).
            if (b.matches('a') && known.has(b.getAttribute('href')) || names.has(label)) continue;
            names.add(label);
            const danger = b.classList.contains('danger') || !!b.form?.matches('[data-ask], [data-place-delete]') && b.type === 'submit';
            (danger ? harm : acts).push({ label, off, danger, icon: b.querySelector('svg')?.outerHTML || '', run: () => b.click() });
        }
        const switches = all('input[role="switch"], .asg-switch input[type="checkbox"]');
        if (switches.length === 1) { const s = switches[0]; acts.unshift({ label: s.checked ? 'Ausschalten' : 'Einschalten', icon: Path.power, off: s.disabled ? line(s.closest('[data-tip]')?.dataset.tip) || ' ' : '', run: () => s.click() }); }
        if (named && !go.length && !acts.length) go.push({ label: 'Öffnen', icon: Path.open, run: () => named.click() });
        for (const x of extra) (x.danger ? harm : acts).push(x);

        // ---- Auswählen und kopieren ----
        const box = row || entry.matches('[data-bulk-item], li') ? all('.sel input[type="checkbox"]')[0] : null;
        if (box && !box.disabled) rest.push({ label: box.checked ? 'Auswahl aufheben' : 'Auswählen', icon: Path.mark, run: () => box.click() });
        const copy = text => window.bastionDom.copy(text), picked = String(getSelection() || '').trim();
        if (picked && getSelection().containsNode(entry, true)) rest.push({ label: 'Markierten Text kopieren', icon: Path.copy, run: () => copy(picked) });
        else if (row) {
            const open = c => !c.matches('.sel, .live-actions, .inf-act, .inf-caret, .dc-grip-cell') && !c.querySelector(Secret) && !c.matches(Secret) && !c.innerText.includes('••');
            // Das Kürzel im bunten Kreis gehört nicht zum Namen daneben.
            const text = c => { const all = line(c.innerText), short = line(c.querySelector('.avatar')?.innerText); return short && all.startsWith(short + ' ') ? all.slice(short.length + 1) : all; };
            const value = cell && entry.contains(cell) && open(cell) ? valueAt(cell, target) : '';
            if (value && !/^[–—-]$/.test(value)) rest.push({ label: `„${cut(value)}“ kopieren`, icon: Path.copy, run: () => copy(value) });
            // Eine Tabellenkalkulation soll nichts davon als Formel lesen.
            const cells = [...entry.cells].filter(c => c.offsetParent && open(c)).map(c => text(c).replace(/^(?=[=@]|[+-](?![\d\s(]))/, "'"));
            if (cells.filter(Boolean).length > 1) rest.push({ label: 'Ganze Zeile kopieren', icon: Path.copy, run: () => copy(cells.join('\t')) });
        }
        return { title, blocks: [go, acts, harm, rest].filter(b => b.length) };
    }

    // Am Fenster und damit nach allen eigenen Menüs, die am Dokument hängen.
    window.addEventListener('contextmenu', e => {
        // Umschalt + Rechtsklick = Browsermenü. In Eingabefeldern braucht man es zum Einfügen.
        if (e.defaultPrevented || e.shiftKey || !e.target.closest || e.target.closest('input:not([type="checkbox"], [type="radio"]), textarea, select, [contenteditable="true"]')) return;
        const entry = entryOf(e.target);
        if (!entry || entry.closest('[data-menu="off"]') || entry.cells?.length === 1 && !own.has(entry)) return;
        const { title, blocks } = build(entry, e.target), flat = blocks.flat(), { item, off } = window.bastionMenu;
        if (!flat.length) return;
        e.preventDefault();
        window.bastionMenu(e.clientX, e.clientY, title, blocks.map(b => b.map(x => x.html ?? item('r' + flat.indexOf(x), x.icon || '', x.label, x.off?.trim() ? off(x.off) : x.off ? 'disabled' : '', x.danger ? 'danger-text' : '')).join('')), act => {
            const x = act === 'favorite' ? flat.find(f => f.act === act) : flat[+act.slice(1)];
            // Erst wenn dieser Klick vorbei ist: Sonst schließt er ein Menü oder Fenster gleich wieder, das der Knopf öffnet.
            if (x) setTimeout(x.run);
        });
    });
})();
