// Bastion RMM – Datensicherung (ab 0.71.0): Aufträge mit letztem Lauf, Fortschritt live, Verlauf als Kästchen und „Jetzt sichern“. Den Start kennt auch das Inventar.
(() => {
    'use strict';
    const { el, call, button, field, select, input } = window.bastionDom, { send, notice, format } = window.bastionAreas;
    const Area = 'sys.backup', Agent = 'Veeam Agent';
    const Modes = { normal: ['Normale Sicherung', 'Wie nach Zeitplan, meist inkrementell.'], full: ['Aktives Vollbackup', 'Liest alle Daten neu und beginnt eine neue Kette. Dauert länger und braucht Platz am Ziel.'], standalone: ['Eigenständiges Vollbackup', 'Eine vollständige Sicherung neben der Kette, der Zeitplan läuft davon unberührt weiter.'] };
    const Tone = { Erfolgreich: 'ok', 'Mit Warnung': 'warn', Fehlgeschlagen: 'bad' };
    const say = t => t ? bastionSay(t) : t;
    const same = (p, r) => p.product === r.product && (p.id && r.id ? p.id.toLowerCase() === r.id.toLowerCase() : plain(p.name) === plain(r.title));
    // Im Namen des Protokolls ersetzt Veeam Leer- und Sonderzeichen.
    const plain = t => (t || '').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '_');

    function start(r, ctx, started) {
        const w = window.bastionDialog(`„${r.title}“ jetzt sichern`, 'backup-dialog'), modes = r.modes.split(' ').filter(m => Modes[m]);
        const mode = select(modes.map(m => [m, Modes[m][0]]), 'normal'), hint = el('p', 'muted fine'), draw = () => { hint.textContent = Modes[mode.value][1]; };
        const id = r.product === Agent && !r.id && r.note?.includes('Job-ID') ? input('', { mono: true, max: 40, placeholder: '00000000-0000-0000-0000-000000000000' }) : null;
        mode.addEventListener('change', draw); draw();
        w.content.append(...[el('p', null, `${r.product} auf ${ctx.name}`), modes.length > 1 ? field('Art', mode) : null, hint, id && field('Job-ID', id, 'Steht im Veeam Agent im letzten Schritt des Auftrags. Bei nur einem Auftrag kann das Feld leer bleiben.'), notice('info-box', 'Die Sicherung läuft auf dem Gerät weiter, auch wenn du diese Seite schließt. Sie kann das Gerät und das Netz spürbar auslasten.')].filter(Boolean));
        w.ok.textContent = 'Sicherung starten';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true; w.ok.textContent = 'Wird gestartet …';
            const a = await send(ctx, Area, 'start', { product: r.product, id: id?.value.trim() || r.id || null, name: r.title, mode: mode.value, type: r.type || null });
            w.ok.disabled = false; w.ok.textContent = 'Sicherung starten';
            if (a.ok) { w.d.close(); started?.(); }
        });
    }
    const startable = (r, ctx) => ctx.can('start') && ctx.online && r.modes && r.running !== 1;

    // ---- Ein Lauf ausführlich (ab 0.74.0) ----
    const Runs = 'sys.backupruns', Results = { ok: 'Erfolgreich', warn: 'Mit Warnung', bad: 'Fehlgeschlagen' };
    const length = s => s >= 3600 ? `${Math.floor(s / 3600)} Std. ${Math.floor(s % 3600 / 60)} Min.` : s >= 60 ? `${Math.floor(s / 60)} Min.` : `${s} Sek.`;
    /** Maschinen und Protokoll holt erst der Klick. */
    async function more(r, device) {
        if (!r.more) return [];
        let d;
        try { d = await call(`/devices/${device}?handler=BackupRun&${new URLSearchParams({ product: r.product, title: r.title, start: r.start })}`); }
        catch { window.bastionToast('Die Einzelheiten konnten nicht geladen werden.', 'error'); return []; }
        const objects = (d.objects || '').split('\n').filter(Boolean).map(line => {
            const [name, result, processed, read, sent, seconds, note] = line.split('\t'), size = (label, n) => n && `${label}: ${format('bytes', n)}`;
            return { name, value: [Results[result], size('Verarbeitet', processed), size('Gelesen', read), size('Übertragen', sent), seconds && `Dauer: ${length(+seconds)}`].filter(Boolean).map(say).join(' · ') + (note ? '\n' + say(note) : '') || '—', mono: false };
        });
        return [objects.length && { title: 'Gesicherte Systeme', facts: objects }, d.log && { title: 'Protokoll', facts: [{ name: 'Einträge', value: d.log, mono: true, long: true }] }].filter(Boolean);
    }
    async function open(r, ctx) {
        const columns = ctx.columns(Runs);
        window.bastionDetails(`${r.title}, ${format('date', r.start)}`, await window.bastionAreas.blocks(Runs, columns, r, ctx.id), { under: `Sicherungsverlauf auf ${ctx.name}` });
    }

    function view(ctx) {
        const box = el('div', 'backup-view');
        let data = [], live = null, error = null, timer = 0, busy = false, wait = 0;
        const running = r => live ? live.find(p => same(p, r)) : r.running === 1 ? { percent: r.percent ?? null } : null;

        function strip(r) {
            const runs = (ctx.area('sys.backupruns') || []).filter(x => x.product === r.product && x.title === r.title).slice(0, 30).reverse();
            if (!runs.length) return null;
            const line = el('div', 'backup-strip');
            for (const x of runs) { const s = el('button', Tone[x.state] || ''); s.type = 'button'; s.setAttribute('aria-label', `${format('date', x.start)}: ${say(x.state)}`); s.addEventListener('click', () => open(x, ctx)); s.dataset.tip = [`${format('date', x.start)}: ${say(x.state)}`, say(x.mode), say(x.duration), x.size && format('bytes', x.size), say(x.note), say('Klicken zeigt alle Einzelheiten.')].filter(Boolean).join('\n'); line.append(s); }
            return el('div', 'backup-history', el('span', 'muted fine', runs.length === 1 ? 'Der letzte Lauf' : `Die letzten ${runs.length} Läufe`), line);
        }
        function card(r) {
            const now = running(r), fact = (n, v) => v && el('div', null, el('dt', null, n), el('dd', null, v));
            const bar = now && el('div', 'scan-progress' + (now.percent === null || now.percent === undefined ? ' busy' : ''), el('span'));
            if (bar && !bar.classList.contains('busy')) bar.firstChild.style.width = `${now.percent}%`;
            return el('section', 'backup-card',
                el('header', null, el('div', null, el('strong', null, r.title), el('span', 'muted fine', [say(r.product), say(r.kind)].filter(Boolean).join(' · '))),
                    el('span', 'badge ' + (now ? 'info' : live && r.running === 1 ? '' : r.tone || ''), now ? now.percent === null || now.percent === undefined ? 'Läuft, wird vorbereitet' : `Läuft, ${now.percent} %` : live && r.running === 1 ? 'Gerade beendet' : say(r.state)),
                    startable({ ...r, running: now ? 1 : 0 }, ctx) && button('Jetzt sichern …', 'small', () => start(r, ctx, () => { wait = 12; ask(); }))),
                bar, el('dl', 'backup-facts', fact('Letzter Lauf', r.last && format('date', r.last)), fact('Dauer', say(r.duration)), fact('Größe', r.size && format('bytes', r.size)), fact('Art', say(r.mode)), fact('Nächster Lauf', say(r.plan) || r.next && format('date', r.next)), fact('Ziel', r.target)),
                r.note && el('p', 'backup-note ' + (r.tone === 'bad' && !now ? 'bad' : 'muted'), say(r.note)), strip(r));
        }
        const draw = () => box.replaceChildren(...[error && notice('warn-box', 'Der Fortschritt lässt sich nicht lesen. ' + error), ...data.map(card)].filter(Boolean));

        /** Läuft etwas, alle fünf Sekunden, sonst jede halbe Minute, und nur solange jemand hinsieht. */
        async function ask() {
            clearTimeout(timer);
            if (!box.isConnected || !ctx.online) return;
            if (!document.hidden && !busy) {
                busy = true;
                const r = await send({ ...ctx, done: null }, Area, 'progress', {}, { quiet: true });
                busy = false;
                if (r.ok && r.data && !(r.data.loading && !r.data.jobs.length)) {
                    const ended = data.some(x => running(x) && !r.data.jobs.some(p => same(p, x))), fresh = r.data.jobs.some(p => !data.some(x => same(p, x)));
                    live = r.data.jobs; error = r.data.error;
                    if (live.length) wait = 0;
                    draw();
                    // Fertig: Ergebnis und Verlauf gleich neu lesen, damit sie im Inventar stehen.
                    if ((ended || fresh) && !r.data.loading) { live = null; ctx.reload(); }
                }
            }
            if (wait) wait--;
            timer = setTimeout(ask, live?.length || wait ? 5000 : 30000);
        }
        return { box, set(rows, c) { ctx = c; data = rows; draw(); if (!timer) setTimeout(ask); } };
    }

    window.bastionAreas.add(Area, { view, row: (r, ctx) => startable(r, ctx) ? [{ key: 'start', label: 'Jetzt sichern …', icon: 'M8 5v14l11-7z', run: () => start(r, ctx) }] : [] });
    window.bastionAreas.add(Runs, { more });
})();
