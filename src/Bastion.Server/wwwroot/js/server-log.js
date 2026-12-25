// Protokolle von Bastion und PostgreSQL (ab 0.76.1): läuft live mit, hält beim Hochscrollen an und lädt dort Älteres nach.
(() => {
    'use strict';
    const root = document.querySelector('[data-slog]');
    if (!root) return;
    const $ = name => root.querySelector(`[data-slog-${name}]`), view = $('view'), search = $('search'), level = $('level'), day = $('day'), pause = $('pause'), state = $('state');
    const tabs = [...document.querySelectorAll('[data-slog-source]')], file = document.querySelector('[data-slog-file]');
    /** So viele Zeilen bleiben beim Mitlaufen stehen, ältere kommen beim Hochscrollen wieder. */
    const Keep = 5000;
    let source = tabs.find(t => t.classList.contains('on')).dataset.slogSource;
    let before = null, after = null, end = true, live = true, byHand = false, busy = false, ticket = 0, timer = 0;

    const icon = path => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), p = document.createElementNS(s.namespaceURI, 'path'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); p.setAttribute('d', path); s.append(p); return s; };
    const row = ([text, style, at]) => { const s = document.createElement('span'); if (style) s.className = style; if (at) s.dataset.at = at; s.textContent = text + '\n'; return s; };
    const rows = () => [...view.querySelectorAll('span')];
    const bottom = () => view.scrollHeight - view.scrollTop - view.clientHeight < 40;
    const down = () => { view.scrollTop = view.scrollHeight; };

    function show() {
        state.textContent = live ? 'Live' : 'Angehalten';
        state.classList.toggle('on', live);
        pause.replaceChildren(icon(live ? 'M8 5v14M16 5v14' : 'M7 4l13 8-13 8z'), ` ${bastionSay(live ? 'Pause' : 'Weiter')}`);
        pause.dataset.tip = live ? 'Die Ansicht hält auch an, wenn du nach oben scrollst.' : 'Zurück ans Ende und wieder mitlaufen';
    }
    async function get(more) {
        const q = new URLSearchParams({ handler: 'Lines', src: source, level: level.value, q: search.value.trim(), ...more });
        const r = await fetch('?' + q, { headers: { Accept: 'application/json' }, cache: 'no-store' });
        if (!r.ok || r.redirected) throw new Error();
        const page = await r.json();
        $('off').hidden = !page.off;
        $('problem').hidden = !page.problem; $('problem').textContent = page.problem || '';
        return page;
    }
    const lost = () => window.bastionToast?.('Der Server ist nicht erreichbar.', 'error', 3500);
    function empty() { if (!view.firstChild) { const s = document.createElement('em'); s.className = 'muted'; s.textContent = search.value.trim() || level.value !== 'info' ? 'Nichts gefunden.' : 'Noch keine Einträge.'; view.append(s); } }
    const clear = () => view.querySelector('em')?.remove();

    /** Alles neu: am Ende und live, oder ab einem Tag und angehalten. */
    async function start(from) {
        const mine = ++ticket;
        clearTimeout(timer); busy = true; live = !from; byHand = !!from; show();
        try {
            let page = await get(from ? { day: from } : {});
            if (mine !== ticket) return;
            view.replaceChildren(...page.lines.map(row));
            before = from ? page.lines.length || !page.end ? page.before : null : page.before; after = page.after; end = page.end;
            busy = false;
            // Mit Suche oder Filter kann ein großes Stück ohne Treffer sein.
            if (!from) { down(); while (before && view.scrollHeight <= view.clientHeight && mine === ticket) await older(); down(); }
            else { view.scrollTop = 0; while (!end && view.scrollHeight <= view.clientHeight && mine === ticket) await newer(); }
            if (mine === ticket) empty();
        } catch { if (mine === ticket) lost(); }
        finally { if (mine === ticket) { busy = false; if (live) next(); } }
    }
    async function older() {
        if (busy || !before) return;
        const mine = ticket;
        busy = true;
        try {
            const page = await get({ before });
            if (mine !== ticket) return;
            const height = view.scrollHeight, top = view.scrollTop;
            clear(); view.prepend(...page.lines.map(row));
            before = page.before;
            view.scrollTop = top + view.scrollHeight - height; // die gerade gelesene Stelle bleibt stehen
        } catch { if (mine === ticket) { before = null; lost(); } }
        finally { if (mine === ticket) busy = false; }
    }
    async function newer() {
        if (busy) return;
        const mine = ticket;
        busy = true;
        try {
            const page = await get({ after });
            if (mine !== ticket) return;
            const stick = live;
            if (page.lines.length) { clear(); view.append(...page.lines.map(row)); }
            after = page.after; end = page.end;
            if (stick) { trim(); down(); }
        } finally { if (mine === ticket) busy = false; }
    }
    function trim() {
        const all = rows();
        if (all.length <= Keep + 500) return;
        let cut = all.length - Keep;
        while (cut < all.length && !all[cut].dataset.at) cut++;
        if (cut === all.length) return;
        before = all[cut].dataset.at;
        all.slice(0, cut).forEach(r => r.remove());
    }
    function next() { clearTimeout(timer); timer = setTimeout(tick, document.hidden ? 15000 : 2000); }
    async function tick() {
        if (!live) return;
        try { await newer(); } catch { /* beim nächsten Mal wieder, zum Beispiel nach einem Neustart */ }
        if (live) next();
    }
    function stop(hand) { live = false; byHand = hand; clearTimeout(timer); show(); }
    async function go() {
        live = true; byHand = false; day.value = ''; show();
        try { await newer(); } catch { lost(); }
        // Zu viel verpasst: gleich ans Ende, dazwischen lädt das Hochscrollen nach.
        if (!end) { start(); return; }
        down(); next();
    }

    let last = 0;
    view.addEventListener('scroll', () => {
        const up = view.scrollTop < last;
        last = view.scrollTop;
        if (live && up && !bottom()) stop(false);
        else if (!live && !byHand && !up && bottom() && end) go();
        if (view.scrollTop < 300) older();
        else if (!live && !end && view.scrollHeight - view.scrollTop - view.clientHeight < 300) newer().catch(lost);
    });
    pause.addEventListener('click', () => { if (live) stop(true); else go(); });
    level.addEventListener('change', () => start(day.value));
    day.addEventListener('change', () => start(day.value));
    let typing = 0;
    search.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => start(day.value), 350); });
    tabs.forEach(t => t.addEventListener('click', () => {
        source = t.dataset.slogSource;
        for (const o of tabs) { o.classList.toggle('on', o === t); o.setAttribute('aria-selected', String(o === t)); }
        file.href = `?handler=File&src=${source}`;
        history.replaceState(null, '', `?src=${source}`);
        start(day.value);
    }));
    document.querySelector('[data-slog-copy]').addEventListener('click', async () => {
        let ok = false;
        try { await navigator.clipboard.writeText(rows().map(r => r.textContent).join('')); ok = true; }
        catch { getSelection().selectAllChildren(view); ok = document.execCommand('copy'); getSelection().removeAllRanges(); } // ohne HTTPS: über die Markierung
        window.bastionToast?.(ok ? 'Die angezeigten Zeilen sind kopiert.' : 'Kopieren hat nicht geklappt.', ok ? 'ok' : 'error', 3500);
    });
    document.addEventListener('visibilitychange', () => { if (!document.hidden && live) tick(); });
    start();
})();
