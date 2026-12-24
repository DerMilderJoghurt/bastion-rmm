// Agent-Log: suchen, ältere Zeilen nachladen, kopieren, speichern und „Ausführliches Log“ (nachladen und umschalten ab Agent 0.74.0).
(() => {
    const log = document.querySelector('[data-log]');
    if (!log) return;
    const search = document.querySelector('[data-log-search]'), count = document.querySelector('[data-log-count]'), whole = !!search.name;
    const rows = () => [...log.querySelectorAll('span')], number = n => n.toLocaleString(bastionLang.numbers);
    const toast = (text, kind) => window.bastionToast?.(text, kind, 3500);

    // ---- Suche: beim Tippen in den geladenen Zeilen, mit Enter im ganzen Log ----
    let searched = search.value.trim();
    function show() {
        const word = search.value.trim().toLowerCase(), all = rows();
        let hits = 0;
        for (const row of all) { row.hidden = !!word && word !== searched.toLowerCase() && !row.textContent.toLowerCase().includes(word); if (!row.hidden) hits++; }
        count.textContent = all.length === 0 ? '' : hits < all.length ? `${number(hits)} von ${number(all.length)} geladenen Zeilen.` : all.length === 1 ? '1 Zeile.' : `${number(all.length)} Zeilen${log.dataset.cursor ? ' geladen, weiter oben gibt es ältere' : ''}.`;
    }
    search.addEventListener('input', show);
    search.addEventListener('keydown', e => { if (e.key !== 'Enter') return; e.preventDefault(); if (whole) search.form.requestSubmit(); });

    // ---- Ältere Zeilen ----
    const older = document.createElement('button');
    older.type = 'button'; older.className = 'button ghost small log-older'; older.textContent = 'Ältere Zeilen laden';
    const span = ([text, style]) => { const s = document.createElement('span'); if (style) s.className = style; s.textContent = text + '\n'; return s; };
    async function load() {
        older.disabled = true; older.textContent = 'Lade …';
        try {
            const r = await fetch(`?handler=Older&${log.dataset.query}&cursor=${encodeURIComponent(log.dataset.cursor)}`, { headers: { Accept: 'application/json' } });
            const page = r.ok ? await r.json() : { ok: false, message: 'Das hat nicht geklappt. Bitte die Seite neu laden.' };
            if (!page.ok) { toast(page.message, 'error'); return; }
            const height = log.scrollHeight, top = log.scrollTop, part = document.createDocumentFragment();
            for (const line of page.lines) part.append(span(line));
            older.after(part);
            log.dataset.cursor = page.cursor || '';
            if (!page.cursor) older.remove();
            show();
            log.scrollTop = top + log.scrollHeight - height; // die gerade gelesene Stelle bleibt stehen
        } catch { toast('Der Server ist nicht erreichbar.', 'error'); }
        finally { older.disabled = false; older.textContent = 'Ältere Zeilen laden'; }
    }
    older.addEventListener('click', load);
    if (log.dataset.cursor) log.prepend(older);
    show();
    log.scrollTo(0, 1e9);

    // ---- Kopieren und Herunterladen: genau die angezeigten Zeilen ----
    const lines = () => rows().filter(r => !r.hidden).map(r => r.textContent).join('').trimEnd() + '\n';
    document.querySelector('[data-log-copy]')?.addEventListener('click', async () => {
        let ok = false;
        try { await navigator.clipboard.writeText(lines()); ok = true; }
        catch { // ohne HTTPS: über die Markierung
            getSelection().selectAllChildren(log); ok = document.execCommand('copy'); getSelection().removeAllRanges();
        }
        toast(ok ? 'Log kopiert.' : 'Kopieren hat nicht geklappt.', ok ? 'ok' : 'error');
    });
    const save = document.querySelector('[data-log-save]');
    save?.addEventListener('click', () => {
        const a = document.createElement('a');
        a.href = URL.createObjectURL(new Blob([lines().replace(/\n/g, '\r\n')], { type: 'text/plain;charset=utf-8' }));
        a.download = save.dataset.logSave; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    });

    // ---- Live: alle paar Sekunden die neuesten Zeilen vom Gerät (ab 0.74.0) ----
    const live = document.querySelector('[data-log-live]');
    let timer = 0;
    /** Hängt an, was hinter den letzten bekannten Zeilen kommt. Ein paar Zeilen am Stück müssen passen, einzelne kommen oft vor. */
    function append(lines) {
        const known = rows().slice(-4).map(r => r.textContent), at = i => known.every((text, k) => i - known.length + 1 + k >= 0 && lines[i - known.length + 1 + k][0] + '\n' === text);
        let start = 0;
        if (known.length) for (let i = lines.length - 1; i >= 0; i--) if (at(i)) { start = i + 1; break; }
        if (start >= lines.length) return;
        const bottom = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
        if (!known.length) log.replaceChildren();
        log.append(...lines.slice(start).map(span));
        show();
        if (bottom) log.scrollTo(0, 1e9); // wer weiter oben liest, bleibt dort
    }
    async function tick() {
        try {
            const r = await fetch(`?handler=New&${log.dataset.query}`, { headers: { Accept: 'application/json' }, cache: 'no-store' });
            const page = r.ok ? await r.json() : { ok: false, message: 'Das hat nicht geklappt. Bitte die Seite neu laden.' };
            if (!live.checked) return;
            if (!page.ok) { live.checked = false; toast(page.message, 'error'); return; }
            append(page.lines);
        } catch { live.checked = false; toast('Der Server ist nicht erreichbar.', 'error'); return; }
        timer = setTimeout(tick, document.hidden ? 15000 : 3000);
    }
    live?.addEventListener('change', () => { clearTimeout(timer); if (live.checked) { log.scrollTo(0, 1e9); tick(); } });

    // ---- Ausführliches Log ----
    const form = document.querySelector('[data-log-verbose]');
    if (!form) return;
    const box = form.querySelector('input[type=checkbox]'), until = form.querySelector('[data-log-until]');
    function state(at) {
        box.checked = !!at;
        until.textContent = at ? `an bis ${new Date(at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })} Uhr, dann schaltet es sich selbst aus. Die Einzelschritte stehen unter „Alles mit Einzelheiten“.`
            : 'Schreibt 24 Stunden lang für die Fehlersuche auch Einzelschritte mit. Kennwörter und Skripte stehen nie im Log.';
    }
    state(form.dataset.until);
    box.addEventListener('change', async () => {
        box.disabled = true;
        try {
            const r = await fetch('?handler=Verbose', { method: 'POST', headers: { Accept: 'application/json' }, body: new URLSearchParams({ on: box.checked, __RequestVerificationToken: form.querySelector('input[name="__RequestVerificationToken"]').value }) });
            const answer = r.ok ? await r.json() : { ok: false, message: 'Das hat nicht geklappt. Bitte die Seite neu laden.' };
            if (!answer.ok) { toast(answer.message, 'error'); box.checked = !box.checked; return; }
            state(answer.until);
            toast(answer.until ? 'Ausführliches Log ist an.' : 'Ausführliches Log ist aus.', 'ok');
        } catch { toast('Der Server ist nicht erreichbar.', 'error'); box.checked = !box.checked; }
        finally { box.disabled = false; }
    });
})();
