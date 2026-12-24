// Globale Suche (ab 0.25.0): Strg+K bzw. Cmd+K oder die Lupe oben rechts.
(() => {
    const dialog = document.querySelector('[data-search]');
    if (!dialog) return;
    const input = dialog.querySelector('[data-search-input]');
    const results = dialog.querySelector('[data-search-results]');
    const jumpHtml = results.innerHTML;
    const Kinds = { device: 'Geräte', customer: 'Kunden', site: 'Standorte', user: 'Benutzer', role: 'Rollen', assignment: 'Zuweisungen', page: 'Bereiche', contact: 'Ansprechpartner', setting: 'Einstellungen', permission: 'Rechte', vulnerability: 'Schwachstellen', affected: 'Betroffene Geräte', action: 'Aktionen' };
    const Icons = {
        device: 'M3 4h18v12H3zM8 20h8M12 16v4',
        customer: 'M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16',
        site: 'M12 21s-7-6.2-7-12a7 7 0 0 1 14 0c0 5.8-7 12-7 12zM12 11a2 2 0 1 0 0-4 2 2 0 0 0 0 4z',
        user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0',
        role: 'M9 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21a7 7 0 0 1 14 0M16 4a4 4 0 0 1 0 8M22 21a7 7 0 0 0-4-6.3',
    };
    const Shield = 'M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z';
    Object.assign(Icons, { assignment: 'M4 6h10M4 12h16M4 18h7M17 4l3 2-3 2', contact: Icons.user, affected: Icons.device, setting: 'M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0M14 4v4M8 10v4M16 16v4', permission: Shield, vulnerability: Shield, action: Shield });
    const LinkIcons = { phone: 'M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a1 1 0 0 1-1 1A15 15 0 0 1 4 5a1 1 0 0 1 1-1z', mail: 'M4 6h16v12H4zM4 7l8 6 8-6' };
    const pages = [...results.querySelectorAll('[data-search-jump]')].map(a => ({ kind: 'page', title: a.textContent.trim(), href: a.getAttribute('href'), svg: a.querySelector('svg')?.outerHTML || '' }));
    let timer = 0, seq = 0, active = -1;

    function open() {
        if (dialog.open) { input.select(); return; }
        input.value = '';
        results.innerHTML = jumpHtml;
        select(0);
        dialog.showModal();
        input.focus();
    }
    function items() { return [...results.querySelectorAll('.search-item')]; }
    function select(i) {
        const list = items();
        if (!list.length) { active = -1; return; }
        active = (i + list.length) % list.length;
        list.forEach((el, n) => el.classList.toggle('active', n === active));
        list[active].scrollIntoView({ block: 'nearest' });
    }
    function icon(d) { return `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; }
    function render(hits, text) {
        results.textContent = '';
        const t = text.toLowerCase();
        const all = [...hits, ...pages.filter(p => t.split(/\s+/).every(w => p.title.toLowerCase().includes(w)))];
        if (!all.length) {
            const e = document.createElement('div'); e.className = 'search-empty'; e.textContent = `Keine Treffer für „${text}“.`;
            results.append(e); active = -1; return;
        }
        let last = '';
        for (const h of all) {
            if (h.kind !== last) {
                const head = document.createElement('div'); head.className = 'search-head'; head.textContent = Kinds[h.kind] || h.kind;
                results.append(head); last = h.kind;
            }
            const a = document.createElement('a');
            a.className = 'search-item'; a.href = h.href;
            if (h.look) a.append(bastionKind(h.look)); else a.innerHTML = h.svg || icon(Icons[h.kind] || Icons.device);
            const title = document.createElement('span'); title.className = 'search-title'; const name = document.createElement('span'); name.textContent = h.title; title.append(name); a.append(title);
            if (h.online != null) { const dot = document.createElement('span'); dot.className = 'search-dot ' + (h.online ? 'on' : 'off'); dot.title = h.online ? 'Online' : 'Offline'; title.prepend(dot); }
            for (const b of h.badges || []) { const badge = document.createElement('span'); badge.className = 'search-badge ' + b.tone; badge.textContent = b.text; title.append(badge); }
            if (h.sub) { const sub = document.createElement('span'); sub.className = 'search-sub'; sub.textContent = h.sub; const phone = h.links?.find(l => l.kind === 'phone'); if (phone) { const n = document.createElement('span'); n.className = 'search-phone'; n.textContent = ' · ' + phone.text; sub.append(n); } a.append(sub); }
            results.append(a);
            if (h.links?.length) {
                const row = document.createElement('div'); row.className = 'search-links';
                for (const l of h.links) { const b = document.createElement('a'); b.href = l.href; b.innerHTML = icon(LinkIcons[l.kind] || LinkIcons.mail); b.append(l.text); row.append(b); }
                results.append(row);
            }
        }
        select(0);
    }
    async function search() {
        const text = input.value.trim();
        const mine = ++seq;
        if (!text) { results.innerHTML = jumpHtml; select(0); return; }
        try {
            const r = await fetch('/api/search?q=' + encodeURIComponent(text), { headers: { Accept: 'application/json' } });
            const hits = r.ok ? await r.json() : [];
            if (mine === seq) render(hits, text);
        } catch { if (mine === seq) render([], text); }
    }

    input.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(search, 160); });
    input.addEventListener('keydown', e => {
        if (e.key === 'ArrowDown') { e.preventDefault(); select(active + 1); }
        else if (e.key === 'ArrowUp') { e.preventDefault(); select(active - 1); }
        else if (e.key === 'Enter') { e.preventDefault(); const a = items()[active]; if (a) { if (e.ctrlKey || e.metaKey) window.open(a.href, '_blank'); else { dialog.close(); location.href = a.href; } } }
    });
    results.addEventListener('mousemove', e => { const a = e.target.closest('.search-item'); if (a) { const i = items().indexOf(a); if (i !== active) select(i); } });
    dialog.addEventListener('click', e => { if (e.target.closest('.search-item') && !e.ctrlKey && !e.metaKey) dialog.close(); });
    document.querySelectorAll('[data-search-open]').forEach(b => b.addEventListener('click', open));
    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') { e.preventDefault(); open(); }
    });
})();

// Sprung aus der Suche direkt zu einem Schalter (ab 0.70.0): #find=<Name des Felds oder Überschrift>
(() => {
    function find() {
        const m = /^#find=(.+)$/.exec(location.hash);
        if (!m) return;
        const key = decodeURIComponent(m[1]), main = document.querySelector('.admin-main') || document;
        const usable = e => e.type !== 'hidden' && !e.closest('dialog');
        const field = [...main.querySelectorAll('[name]')].find(e => e.getAttribute('name') === key && usable(e));
        const head = field ? null : [...main.querySelectorAll('h1, h2, h3')].find(e => e.textContent.trim().startsWith(key) && usable(e));
        const spot = field ? field.closest('.ui-switch, .field, .ui-area, label') || field : head?.closest('.panel, .card, section, .page-head') || head;
        if (!spot) return;
        for (let d = spot.closest('details'); d; d = d.parentElement.closest('details')) d.open = true;
        spot.scrollIntoView({ block: 'center' });
        spot.classList.remove('found'); void spot.offsetWidth; spot.classList.add('found');
        setTimeout(() => spot.classList.remove('found'), 4000);
        field?.focus({ preventScroll: true });
    }
    window.addEventListener('hashchange', find);
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', find); else find();
})();
